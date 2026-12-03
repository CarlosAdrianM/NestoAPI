using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>
    /// Decisión de Carlos (03/12/26, caso del pedido de venta 931890): «No fiarse y avisar a Compras». Las líneas de un pedido de compra de MÁS
    /// DE <see cref="MESES_UMBRAL"/> MESES (por la fecha de su cabecera) cuentan como «sin pedido» para las fechas que se dan a los clientes: el
    /// 213727 (05/11/2024), abierto con 15 líneas y con la fecha de recepción corrida hasta el 07/01/2027, hacía que lo «pedido» saliera DESPUÉS
    /// de lo no pedido. Compras recibe la lista para anularlos o confirmarlos. PURA.
    /// <para>Confirmar: poner a mano la fecha de recepción (PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion, rastro
    /// <see cref="ReglaFechaRecepcionManual.TABLA_RASTRO"/>): la edad se cuenta desde la última vez que se hizo, así que vuelve a contar otros
    /// <see cref="MESES_UMBRAL"/> meses. Carlos 03/12/26: también un correo de seguimiento del proveedor o de la agencia (#857) aplicado a ese
    /// pedido en los últimos <see cref="MESES_UMBRAL"/> meses (<see cref="ConfirmacionesPedidoCompra"/>): la edad se cuenta desde ese día.</para>
    /// <para>Solo afecta a la fecha prometida o estimada (motor #606 y lo que lee sus datos, próxima entrada #869, avisos de vencidas): nunca a lo
    /// pendiente de recibir, al cálculo de compras ni a la recepción.</para>
    /// </summary>
    public static class ReglaPedidoCompraViejo
    {
        public const int MESES_UMBRAL = 6;

        /// <summary>El primer día que NO es viejo: lo anterior a él es de hace más de <see cref="MESES_UMBRAL"/> meses.</summary>
        public static DateTime Limite(DateTime hoy) => hoy.Date.AddMonths(-MESES_UMBRAL);

        /// <summary>
        /// ¿Es viejo el pedido? Su edad se cuenta desde lo más reciente entre la fecha de la cabecera y su última confirmación a mano. Sin fecha
        /// de cabecera, no (no hay con qué decirlo: se fía, como antes).
        /// </summary>
        public static bool EsViejo(DateTime? fechaPedido, DateTime? confirmadoEl, DateTime hoy)
        {
            if (!fechaPedido.HasValue)
            {
                return false;
            }
            DateTime referencia = confirmadoEl.HasValue && confirmadoEl.Value > fechaPedido.Value ? confirmadoEl.Value : fechaPedido.Value;
            return referencia.Date < Limite(hoy);
        }

        /// <summary>La clave de un pedido de compra en las confirmaciones: «1/213727».</summary>
        public static string Clave(string empresa, int pedido) => $"{empresa?.Trim()}/{pedido}";

        /// <summary>
        /// ¿Cuenta el pedido para dar fechas? Las confirmaciones (<paramref name="confirmaciones"/>, clave <see cref="Clave"/> → día) solo se
        /// leen si el pedido es viejo por su fecha (casi nunca: así el cálculo de cada pedido de venta no lee nada de más).
        /// </summary>
        public static bool CuentaParaFechas(string empresa, int pedido, DateTime? fechaPedido, DateTime hoy,
            Func<IReadOnlyDictionary<string, DateTime>> confirmaciones)
        {
            if (!EsViejo(fechaPedido, null, hoy))
            {
                return true;
            }
            IReadOnlyDictionary<string, DateTime> leidas = confirmaciones?.Invoke();
            DateTime? confirmado = leidas != null && leidas.TryGetValue(Clave(empresa, pedido), out DateTime dia) ? dia : (DateTime?)null;
            return !EsViejo(fechaPedido, confirmado, hoy);
        }
    }

    /// <summary>Un pedido de compra viejo que sigue abierto (enviado y con líneas sin recibir), para el aviso a Compras.</summary>
    public class PedidoCompraViejo
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public string NombreProveedor { get; set; }
        /// <summary>La fecha de la cabecera (CabPedidoCmp.Fecha o, sin ella, [Fecha Modificación]).</summary>
        public DateTime FechaPedido { get; set; }
        /// <summary>Líneas de producto enviadas y sin recibir.</summary>
        public int Lineas { get; set; }
        public int Unidades { get; set; }
        public DateTime? PrimeraFechaRecepcion { get; set; }
        public DateTime? UltimaFechaRecepcion { get; set; }

        public string Clave => ReglaPedidoCompraViejo.Clave(Empresa, Pedido);
    }

    /// <summary>
    /// Los pedidos de compra que siguen «vivos» aunque sean viejos, clave «empresa/pedido» → el día más reciente de:
    /// <list type="bullet">
    /// <item>su confirmación a mano (rastro <see cref="ReglaFechaRecepcionManual.TABLA_RASTRO"/> en Modificaciones);</item>
    /// <item>Carlos 03/12/26: un correo de seguimiento del proveedor o de la agencia (#857) aplicado a ese pedido (la marca del propio correo en
    /// dbo.ComprasCorreosSeguimiento: EmpresaAplicada, PedidoAplicado, AplicadoEl; la pone el job y la asignación a mano, cambie o no la
    /// fecha). «Reciente» = de los últimos <see cref="ReglaPedidoCompraViejo.MESES_UMBRAL"/> meses, el mismo umbral que la confirmación a mano
    /// (la edad se cuenta desde ese día). No se usa el rastro «CompraFechaPorCorreo» de Modificaciones: solo se escribe si cambia alguna fecha
    /// y se queda aunque el correo se reasigne a otro pedido; la marca del correo dice a qué pedido está aplicado HOY.</item>
    /// </list>
    /// PURAS la lectura del rastro y la unión; UNA sola consulta (las dos fuentes con UNION ALL, sin N+1) con caché de 10 minutos (se olvida
    /// al poner una fecha a mano o aplicar un correo).
    /// </summary>
    public static class ConfirmacionesPedidoCompra
    {
        /// <summary>
        /// Una consulta: el rastro a mano (Nuevo en JSON) y, si existen las columnas de la fase 3 de #857, los correos aplicados (empresa y pedido
        /// en columnas). Sin el script de #857, solo lo de a mano, como antes.
        /// </summary>
        internal const string SQL_CONFIRMACIONES = @"
DECLARE @sql nvarchar(max) = N'SELECT CAST(m.Nuevo AS nvarchar(max)) AS Nuevo, m.Fecha, CAST(NULL AS varchar(3)) AS Empresa, CAST(NULL AS int) AS Pedido
FROM dbo.Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @tabla AND m.Fecha >= @desde';
IF COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'PedidoAplicado') IS NOT NULL AND COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EmpresaAplicada') IS NOT NULL
   AND COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AplicadoEl') IS NOT NULL
    SET @sql = @sql + N'
UNION ALL
SELECT NULL, c.AplicadoEl, RTRIM(c.EmpresaAplicada), c.PedidoAplicado
FROM dbo.ComprasCorreosSeguimiento c WITH (NOLOCK) WHERE c.PedidoAplicado IS NOT NULL AND c.AplicadoEl >= @desde';
EXEC sp_executesql @sql, N'@tabla nvarchar(100), @desde datetime', @tabla = @tabla, @desde = @desde;";

        /// <summary>Un correo de seguimiento aplicado a un pedido de compra (Carlos 03/12/26).</summary>
        public class CorreoAplicado
        {
            public string Empresa { get; set; }
            public int Pedido { get; set; }
            public DateTime AplicadoEl { get; set; }
        }

        /// <summary>
        /// Lo confirmado a mano (<see cref="DesdeRastro"/>) junto con los correos aplicados: por pedido, el día más reciente de los dos. PURA.
        /// </summary>
        public static Dictionary<string, DateTime> Juntar(IEnumerable<KeyValuePair<string, DateTime>> rastroAMano, IEnumerable<CorreoAplicado> correos)
        {
            Dictionary<string, DateTime> resultado = DesdeRastro(rastroAMano);
            foreach (CorreoAplicado correo in correos ?? Enumerable.Empty<CorreoAplicado>())
            {
                if (correo == null || string.IsNullOrWhiteSpace(correo.Empresa))
                {
                    continue;
                }
                string clave = ReglaPedidoCompraViejo.Clave(correo.Empresa, correo.Pedido);
                if (!resultado.TryGetValue(clave, out DateTime ya) || correo.AplicadoEl > ya)
                {
                    resultado[clave] = correo.AplicadoEl;
                }
            }
            return resultado;
        }

        private static readonly TimeSpan DURACION = TimeSpan.FromMinutes(10);
        private static readonly object cerrojo = new object();
        private static IReadOnlyDictionary<string, DateTime> enCache;
        private static DateTime leidasUtc;

        /// <summary>Del JSON «Nuevo» del rastro a mano ({Empresa, Pedido, …}) y su fecha: la confirmación más reciente de cada pedido. Lo ilegible se salta.</summary>
        public static Dictionary<string, DateTime> DesdeRastro(IEnumerable<KeyValuePair<string, DateTime>> filas)
        {
            var resultado = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, DateTime> fila in filas ?? Enumerable.Empty<KeyValuePair<string, DateTime>>())
            {
                if (string.IsNullOrWhiteSpace(fila.Key))
                {
                    continue;
                }
                try
                {
                    JObject json = JObject.Parse(fila.Key);
                    string empresa = (string)json["Empresa"];
                    int? pedido = (int?)json["Pedido"];
                    if (string.IsNullOrWhiteSpace(empresa) || !pedido.HasValue)
                    {
                        continue;
                    }
                    string clave = ReglaPedidoCompraViejo.Clave(empresa, pedido.Value);
                    if (!resultado.TryGetValue(clave, out DateTime ya) || fila.Value > ya)
                    {
                        resultado[clave] = fila.Value;
                    }
                }
                catch (Exception)
                {
                    // Una fila que no se entiende no confirma nada
                }
            }
            return resultado;
        }

        /// <summary>
        /// Las confirmaciones a mano y los correos aplicados de los últimos <see cref="ReglaPedidoCompraViejo.MESES_UMBRAL"/> meses (los anteriores
        /// ya no rehabilitan nada), con caché de 10 minutos. Si no se pueden leer: ELMAH y ninguna (el pedido viejo no se usa, que es lo prudente).
        /// </summary>
        public static IReadOnlyDictionary<string, DateTime> Actuales()
        {
            lock (cerrojo)
            {
                if (enCache != null && DateTime.UtcNow - leidasUtc < DURACION)
                {
                    return enCache;
                }
            }
            IReadOnlyDictionary<string, DateTime> leidas;
            try
            {
                leidas = Leer(ReglaPedidoCompraViejo.Limite(DateTime.Today));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Pedido de compra viejo] No se han podido leer las confirmaciones a mano: " + ex.Message, ex));
                leidas = new Dictionary<string, DateTime>();
            }
            lock (cerrojo)
            {
                enCache = leidas;
                leidasUtc = DateTime.UtcNow;
            }
            return leidas;
        }

        /// <summary>Tras poner una fecha a mano: la siguiente lectura va a la BD.</summary>
        public static void Olvidar()
        {
            lock (cerrojo)
            {
                enCache = null;
            }
        }

        private static Dictionary<string, DateTime> Leer(DateTime desde)
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            string cadena = new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = "NestoAPI-PedidoCompraViejo", Enlist = false }.ConnectionString;
            var filas = new List<KeyValuePair<string, DateTime>>();
            var correos = new List<CorreoAplicado>();
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(SQL_CONFIRMACIONES, conexion) { CommandTimeout = 15 })
            {
                comando.Parameters.Add("@tabla", SqlDbType.NVarChar, 100).Value = ReglaFechaRecepcionManual.TABLA_RASTRO;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                conexion.Open();
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        if (lector.IsDBNull(1))
                        {
                            continue;
                        }
                        if (!lector.IsDBNull(0))
                        {
                            filas.Add(new KeyValuePair<string, DateTime>(lector.GetString(0), lector.GetDateTime(1)));
                        }
                        else if (!lector.IsDBNull(2) && !lector.IsDBNull(3))
                        {
                            correos.Add(new CorreoAplicado { Empresa = lector.GetString(2), Pedido = lector.GetInt32(3), AplicadoEl = lector.GetDateTime(1) });
                        }
                    }
                }
            }
            return Juntar(filas, correos);
        }
    }

    /// <summary>La sección del correo de Compras (#865) con los pedidos viejos (de usted).</summary>
    public static class TextosPedidoCompraViejo
    {
        private static readonly CultureInfo es = new CultureInfo("es-ES");

        public static string Titulo => $"Pedidos de compra de más de {ReglaPedidoCompraViejo.MESES_UMBRAL} meses que siguen abiertos";

        public static string Explicacion =>
            "Ya no se usan para dar fechas a los clientes: lo que cubren se trata como si no estuviera pedido. Anúlelos o confirme la fecha: " +
            "si sí van a llegar, ponga la fecha de recepción a mano en el pedido de compra (o asígnele el correo de seguimiento del proveedor o de " +
            $"la agencia) y volverá a contar durante {ReglaPedidoCompraViejo.MESES_UMBRAL} meses.";

        /// <summary>«de 15/12/2026» o «del 07/01/2027 al 15/01/2027».</summary>
        public static string FechasRecepcion(PedidoCompraViejo p)
        {
            if (p?.PrimeraFechaRecepcion == null)
            {
                return "sin fecha";
            }
            string primera = p.PrimeraFechaRecepcion.Value.ToString("dd/MM/yyyy", es);
            return p.UltimaFechaRecepcion.HasValue && p.UltimaFechaRecepcion.Value.Date != p.PrimeraFechaRecepcion.Value.Date
                ? $"del {primera} al {p.UltimaFechaRecepcion.Value.ToString("dd/MM/yyyy", es)}"
                : primera;
        }

        public static string Dia(DateTime dia) => dia.ToString("dd/MM/yyyy", es);
    }
}
