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
    /// <see cref="MESES_UMBRAL"/> meses.</para>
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
    /// Los pedidos de compra confirmados a mano (rastro <see cref="ReglaFechaRecepcionManual.TABLA_RASTRO"/> en Modificaciones), clave
    /// «empresa/pedido» → el día más reciente. PURA la lectura del rastro; con caché de 10 minutos la consulta (se olvida al poner una fecha a mano).
    /// </summary>
    public static class ConfirmacionesPedidoCompra
    {
        internal const string SQL_CONFIRMACIONES = @"
SELECT m.Nuevo, m.Fecha FROM dbo.Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @tabla AND m.Fecha >= @desde";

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
        /// Las confirmaciones de los últimos <see cref="ReglaPedidoCompraViejo.MESES_UMBRAL"/> meses (las anteriores ya no rehabilitan nada), con
        /// caché de 10 minutos. Si no se pueden leer: ELMAH y ninguna (el pedido viejo no se usa, que es lo prudente).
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
                        if (!lector.IsDBNull(0) && !lector.IsDBNull(1))
                        {
                            filas.Add(new KeyValuePair<string, DateTime>(lector.GetString(0), lector.GetDateTime(1)));
                        }
                    }
                }
            }
            return DesdeRastro(filas);
        }
    }

    /// <summary>La sección del correo de Compras (#865) con los pedidos viejos (de usted).</summary>
    public static class TextosPedidoCompraViejo
    {
        private static readonly CultureInfo es = new CultureInfo("es-ES");

        public static string Titulo => $"Pedidos de compra de más de {ReglaPedidoCompraViejo.MESES_UMBRAL} meses que siguen abiertos";

        public static string Explicacion =>
            "Ya no se usan para dar fechas a los clientes: lo que cubren se trata como si no estuviera pedido. Anúlelos o confirme la fecha: " +
            "si sí van a llegar, ponga la fecha de recepción a mano en el pedido de compra y volverá a contar durante " +
            $"{ReglaPedidoCompraViejo.MESES_UMBRAL} meses.";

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
