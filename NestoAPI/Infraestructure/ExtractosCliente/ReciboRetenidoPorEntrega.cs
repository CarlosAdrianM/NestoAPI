using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>Lo que la regla necesita saber de un efecto pendiente del extracto que ya ha vencido.</summary>
    public class EfectoVencido
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Documento { get; set; }
        public string FormaPago { get; set; }
        public string TipoApunte { get; set; }
        public decimal ImportePendiente { get; set; }
        public DateTime? Vencimiento { get; set; }
    }

    /// <summary>
    /// Pedido 934358 (Carlos 30/12/26): «No es culpa del cliente, no lo hemos girado nosotros. Ese recibo no tiene que contar como deuda
    /// vencida en ningún lado». LA REGLA (pura): un recibo bancario vencido que la remesa NO gira por el envío de su pedido no cuenta como
    /// deuda VENCIDA. Sigue siendo dinero pendiente. Dos motivos, los dos de la remesa (el nombre «PorEntrega» se queda corto, no se renombra):
    /// <list type="bullet">
    /// <item>La ENTREGA sin confirmar o incidentada (<see cref="GatingEntregaFacturas"/>, lo que se puede forzar): el DEVUELTO sigue contando.</item>
    /// <item>El RETORNO pendiente del pedido (<see cref="GatingRetornoFacturas"/>, #550), hasta que la remesa lo suelta.</item>
    /// </list>
    /// Solo recibos bancarios con número de factura: lo que no se gira (transferencia, efectivo, tarjeta) lo paga el cliente. Un impagado ya se
    /// giró: cuenta siempre. Un saldo a favor no es deuda. El recibo que no se gira porque la ficha no tiene CCC sigue contando (Carlos).
    /// Dos formas de usarla: en memoria (<see cref="RecibosRetenidosPorEntrega"/>, con los gatings de la remesa) y dentro de una consulta a
    /// mano (<see cref="SqlReciboRetenidoPorEntrega"/>). ReciboRetenidoPorEntregaLocalDbTests comprueba que dan lo mismo.
    /// La tabla sitio → qué hace está en docs/claude/facturacion-contabilidad.md.
    /// </summary>
    public static class ReglaReciboRetenidoPorEntrega
    {
        /// <summary>Para las listas de lo pendiente que pueden decirlo.</summary>
        public const string TEXTO = "Retenido por la entrega del envío: no se ha girado todavía.";
        public const string TEXTO_RETORNO = "Retenido por el retorno pendiente del pedido: no se ha girado todavía.";

        /// <summary>¿Merece la pena mirar sus envíos? (Es un recibo con factura, a deber y que no es un impagado.)</summary>
        public static bool PuedeEstarRetenido(EfectoVencido efecto)
            => efecto != null
                && efecto.ImportePendiente > 0
                && !string.IsNullOrWhiteSpace(efecto.Documento)
                && string.Equals(efecto.FormaPago?.Trim(), Constantes.FormasPago.RECIBO_BANCARIO, StringComparison.OrdinalIgnoreCase)
                && efecto.TipoApunte?.Trim() != Constantes.ExtractosCliente.TiposApunte.IMPAGADO;

        /// <summary>El motivo por el que no cuenta como vencido, o null si cuenta. La entrega manda, como en la remesa.</summary>
        /// <param name="peorEstado">El peor estado de los envíos sin entregar de su factura (el gating de la remesa); null = no hay.</param>
        /// <param name="retornoPendiente">El gating de retorno de la remesa lo retiene.</param>
        public static string Motivo(EfectoVencido efecto, short? peorEstado, bool retornoPendiente)
        {
            if (!PuedeEstarRetenido(efecto))
            {
                return null;
            }
            if (peorEstado.HasValue)
            {
                return GatingEntregaFacturas.EsForzable(peorEstado.Value) ? TEXTO : null;
            }
            return retornoPendiente ? TEXTO_RETORNO : null;
        }
    }

    /// <summary>
    /// La regla en memoria, para los sitios que ya tienen los efectos vencidos: una lectura de cada gating por empresa y solo si hay algún
    /// recibo que mirar. Si una lectura falla, ELMAH y ese motivo no retiene: un fallo nunca quita una deuda ni regala plazos.
    /// </summary>
    public class RecibosRetenidosPorEntrega
    {
        private readonly Func<string, IEnumerable<string>, IDictionary<string, short>> leerPeorEstado;
        private readonly Func<string, IEnumerable<string>, IDictionary<string, DateTime?>> leerRetornos;
        private readonly Func<string, IEnumerable<string>, ICollection<string>> leerClientesConNegativos;
        private readonly Func<CondicionesRetencionRemesa> leerCondiciones;
        private readonly Func<DateTime> hoy;

        /// <param name="leerPeorEstado">Empresa y facturas → peor estado de sus envíos sin entregar. Null = <see cref="GatingEntregaFacturas"/>.</param>
        /// <param name="leerRetornos">Empresa y facturas → retorno recibido (null = no ha llegado). Null = <see cref="GatingRetornoFacturas"/>.</param>
        /// <param name="leerClientesConNegativos">Empresa y clientes → los que tienen algo negativo que no está reservado. Null = como la remesa.</param>
        internal RecibosRetenidosPorEntrega(NVEntities db, Func<string, IEnumerable<string>, IDictionary<string, short>> leerPeorEstado = null,
            Func<string, IEnumerable<string>, IDictionary<string, DateTime?>> leerRetornos = null,
            Func<string, IEnumerable<string>, ICollection<string>> leerClientesConNegativos = null,
            Func<CondicionesRetencionRemesa> leerCondiciones = null, Func<DateTime> hoy = null)
        {
            this.leerCondiciones = leerCondiciones ?? (() => CondicionesRetencionRemesa.Leer(db));
            this.hoy = hoy ?? (() => DateTime.Today);
            // Task.Run: los gatings son asíncronos y aquí se leen también desde métodos síncronos (fuera del contexto de ASP.NET no se bloquea)
            this.leerPeorEstado = leerPeorEstado ?? ((empresa, facturas) => Task.Run(() =>
                new GatingEntregaFacturas(db, () => this.leerCondiciones().AgenciasConSeguimiento).PeorEstadoSinEntregarPorFactura(empresa, facturas))
                .GetAwaiter().GetResult());
            this.leerRetornos = leerRetornos ?? ((empresa, facturas) => Task.Run(() =>
                new GatingRetornoFacturas(db).RetornosPorFactura(empresa, facturas)).GetAwaiter().GetResult());
            this.leerClientesConNegativos = leerClientesConNegativos ?? ((empresa, clientes) => ClientesConNegativos(db, empresa, clientes));
        }

        /// <summary>De esos efectos VENCIDOS, los que no cuentan como deuda vencida, cada uno con su motivo (los textos de la regla).</summary>
        public Dictionary<T, string> Retenidos<T>(IEnumerable<T> vencidos, Func<T, EfectoVencido> leer) where T : class
        {
            var retenidos = new Dictionary<T, string>();
            var recibos = (vencidos ?? Enumerable.Empty<T>())
                .Select(v => new { Original = v, Efecto = leer(v) })
                .Where(v => ReglaReciboRetenidoPorEntrega.PuedeEstarRetenido(v.Efecto))
                .ToList();
            foreach (var porEmpresa in recibos.GroupBy(r => r.Efecto.Empresa?.Trim()))
            {
                List<EfectoVencido> efectos = porEmpresa.Select(r => r.Efecto).ToList();
                IDictionary<string, short> peorEstado = SinFallar("los envíos", () => leerPeorEstado(porEmpresa.Key, Documentos(efectos)))
                    ?? new Dictionary<string, short>();
                // La entrega manda: el retorno solo se mira en lo que la entrega deja pasar
                HashSet<EfectoVencido> conRetorno = SinFallar("los retornos", () => ConRetornoPendiente(porEmpresa.Key,
                    efectos.Where(e => !peorEstado.ContainsKey(e.Documento.Trim())).ToList())) ?? new HashSet<EfectoVencido>();
                foreach (var recibo in porEmpresa)
                {
                    short? peor = peorEstado.TryGetValue(recibo.Efecto.Documento.Trim(), out short estado) ? estado : (short?)null;
                    string motivo = ReglaReciboRetenidoPorEntrega.Motivo(recibo.Efecto, peor, conRetorno.Contains(recibo.Efecto));
                    if (motivo != null)
                    {
                        retenidos[recibo.Original] = motivo;
                    }
                }
            }
            return retenidos;
        }

        private HashSet<EfectoVencido> ConRetornoPendiente(string empresa, List<EfectoVencido> efectos)
        {
            efectos = efectos.Where(e => e.Vencimiento.HasValue).ToList();
            IDictionary<string, DateTime?> retornos = efectos.Count == 0 ? null : leerRetornos(empresa, Documentos(efectos));
            if (retornos == null || retornos.Count == 0)
            {
                return null;
            }
            efectos = efectos.Where(e => retornos.ContainsKey(e.Documento.Trim())).ToList();
            CondicionesRetencionRemesa condiciones = leerCondiciones();
            var conNegativos = new HashSet<string>(leerClientesConNegativos(empresa,
                efectos.Select(e => e.Cliente?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList()), StringComparer.OrdinalIgnoreCase);
            return new HashSet<EfectoVencido>(efectos.Where(e => GatingRetornoFacturas.MotivoRetencion(retornos[e.Documento.Trim()], e.Vencimiento.Value,
                hoy(), conNegativos.Contains(e.Cliente?.Trim() ?? string.Empty), condiciones.DiasLaborablesTrasRetorno, condiciones.DiasTopeTrasVencimiento) != null));
        }

        /// <summary>La puerta de neteo de la remesa: con la rectificativa ya hecha el retorno no retiene. Un cobro reservado no es un negativo.</summary>
        private static ICollection<string> ClientesConNegativos(NVEntities db, string empresa, IEnumerable<string> clientes)
        {
            List<string> lista = clientes.ToList();
            List<KeyValuePair<string, int>> negativos = db.ExtractosCliente
                .Where(e => e.Empresa == empresa && lista.Contains(e.Número) && e.ImportePdte < 0)
                .Select(e => new { e.Número, e.Nº_Orden })
                .ToList()
                .Select(n => new KeyValuePair<string, int>(n.Número?.Trim(), n.Nº_Orden))
                .ToList();
            return new SelectorEfectosCobrables(db).ClientesConNegativos(empresa, negativos);
        }

        private static List<string> Documentos(IEnumerable<EfectoVencido> efectos) => efectos.Select(e => e.Documento.Trim()).Distinct().ToList();

        private static T SinFallar<T>(string que, Func<T> leer) where T : class
        {
            try
            {
                return leer();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Recibos retenidos por la entrega] No se han podido leer {que}; " +
                    "los recibos cuentan como deuda vencida, como siempre: " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>De esos apuntes VENCIDOS del extracto, los que sí cuentan como deuda vencida, en el mismo orden.</summary>
        public List<ExtractoCliente> SinRetenidos(IEnumerable<ExtractoCliente> vencidos)
        {
            List<ExtractoCliente> lista = (vencidos ?? Enumerable.Empty<ExtractoCliente>()).ToList();
            Dictionary<ExtractoCliente, string> retenidos = Retenidos(lista, e => new EfectoVencido
            {
                Empresa = e.Empresa,
                Cliente = e.Número,
                Documento = e.Nº_Documento,
                FormaPago = e.FormaPago,
                TipoApunte = e.TipoApunte,
                ImportePendiente = e.ImportePdte,
                Vencimiento = e.FechaVto
            });
            return retenidos.Count == 0 ? lista : lista.Where(e => !retenidos.ContainsKey(e)).ToList();
        }
    }

    /// <summary>
    /// La misma regla dentro de una consulta a mano, para no añadir una lectura por cliente ni por fila:
    /// <c>FROM ExtractoCliente e " + Apply("e", "e.FechaVto &lt; @hoy") + " WHERE …</c> y, donde se suma lo vencido, <c>AND " + CUENTA</c>.
    /// La subconsulta solo se evalúa para los recibos vencidos a deber. Los parámetros, con <see cref="Parametros"/>.
    /// </summary>
    public static class SqlReciboRetenidoPorEntrega
    {
        public const string PARAMETRO_AGENCIAS = "@agenciasConSeguimiento";
        public const string PARAMETRO_CORTE = "@corteSeguimiento";
        public const string PARAMETRO_RETORNO_RECIBIDO = "@retornoRecibidoDesde";
        public const string PARAMETRO_RETORNO_VENCE = "@retornoVenceDesde";
        public const string PARAMETRO_RESERVAS = "@cobrosReservadosVivos";

        /// <summary>Condición «este efecto sí cuenta como vencido» (nunca NULL, se puede negar). La entrega manda, como en la remesa.</summary>
        public static readonly string CUENTA =
            $"ISNULL(retenido.PeorEstado, CASE WHEN retenido.RetornoPendiente = 1 THEN {Constantes.Agencias.ESTADO_EN_CURSO} ELSE {Constantes.Agencias.ESTADO_DEVUELTO} END) >= {Constantes.Agencias.ESTADO_DEVUELTO}";

        /// <summary>De lo que NO cuenta, lo que es por el retorno (lo demás es por la entrega).</summary>
        public const string ES_POR_RETORNO = "retenido.PeorEstado IS NULL";

        /// <param name="alias">El alias de ExtractoCliente en la consulta.</param>
        /// <param name="vencido">La condición de vencido de la consulta, con ese alias.</param>
        public static string Apply(string alias, string vencido) => $@"
OUTER APPLY (SELECT
        MAX(CASE WHEN envRet.Estado NOT IN ({Constantes.Agencias.ESTADO_ENTREGADO}, {Constantes.Agencias.ESTADO_CERRADO_A_MANO})
            AND envRet.Fecha >= {PARAMETRO_CORTE}
            AND CHARINDEX(',' + CAST(envRet.Agencia AS varchar(12)) + ',', {PARAMETRO_AGENCIAS}) > 0 THEN envRet.Estado END) AS PeorEstado,
        CASE WHEN {alias}.FechaVto >= {PARAMETRO_RETORNO_VENCE}
            AND MAX(CASE WHEN envRet.Retorno <> 0 AND envRet.Estado >= {Constantes.Agencias.ESTADO_TRAMITADO}
                AND (envRet.FechaRetornoRecibido IS NULL OR envRet.FechaRetornoRecibido >= {PARAMETRO_RETORNO_RECIBIDO}) THEN 1 ELSE 0 END) = 1
            AND NOT EXISTS (SELECT 1 FROM ExtractoCliente negRet WITH (NOLOCK)
                WHERE negRet.Empresa = {alias}.Empresa AND negRet.[Número] = {alias}.[Número] AND negRet.ImportePdte < 0
                    AND CHARINDEX(',' + RTRIM(negRet.Empresa) + '|' + CAST(negRet.[Nº Orden] AS varchar(12)) + ',', {PARAMETRO_RESERVAS}) = 0)
            THEN 1 ELSE 0 END AS RetornoPendiente
    FROM LinPedidoVta linRet WITH (NOLOCK)
    INNER JOIN EnviosAgencia envRet WITH (NOLOCK) ON envRet.Pedido = linRet.[Número]
    WHERE {alias}.FormaPago = '{Constantes.FormasPago.RECIBO_BANCARIO}' AND {alias}.TipoApunte <> '{Constantes.ExtractosCliente.TiposApunte.IMPAGADO}'
        AND {alias}.ImportePdte > 0 AND {alias}.[Nº Documento] <> '' AND {vencido}
        AND linRet.Empresa = {alias}.Empresa AND linRet.[Nº Factura] = {alias}.[Nº Documento]) retenido
";

        /// <summary>Las condiciones de los dos gatings de la remesa, a fecha de <paramref name="hoy"/>.</summary>
        internal static SqlParameter[] Parametros(CondicionesRetencionRemesa condiciones, DateTime hoy) => new[]
        {
            new SqlParameter(PARAMETRO_AGENCIAS, SqlDbType.VarChar, 1000) { Value = "," + string.Join(",", condiciones.AgenciasConSeguimiento) + "," },
            new SqlParameter(PARAMETRO_CORTE, SqlDbType.Date) { Value = SeguimientoEnviosJobsService.FECHA_CORTE },
            new SqlParameter(PARAMETRO_RETORNO_RECIBIDO, SqlDbType.DateTime) { Value = GatingRetornoFacturas.RetieneSiRecibidoDesde(hoy, condiciones.DiasLaborablesTrasRetorno) },
            new SqlParameter(PARAMETRO_RETORNO_VENCE, SqlDbType.DateTime) { Value = GatingRetornoFacturas.RetieneSiVenceDesde(hoy, condiciones.DiasTopeTrasVencimiento) },
            new SqlParameter(PARAMETRO_RESERVAS, SqlDbType.VarChar, -1) { Value = "," + string.Join(",", condiciones.CobrosReservadosVivos) + "," }
        };
    }

    /// <summary>
    /// Lo que los gatings de la remesa leen aparte: las agencias con seguimiento, los días del retorno y los cobros reservados vivos. Se
    /// recuerda unos minutos para no leerlo en cada pedido o cliente. Si las agencias no se pueden leer, ELMAH y ninguna: la entrega no
    /// retiene nada y todo cuenta como siempre.
    /// </summary>
    internal class CondicionesRetencionRemesa
    {
        internal static readonly TimeSpan DURACION = TimeSpan.FromMinutes(10);
        private static volatile Tuple<DateTime, CondicionesRetencionRemesa> ultima;

        public int[] AgenciasConSeguimiento { get; set; } = new int[0];
        public int DiasLaborablesTrasRetorno { get; set; } = GatingRetornoFacturas.DIAS_LABORABLES_TRAS_RETORNO_POR_DEFECTO;
        public int DiasTopeTrasVencimiento { get; set; } = GatingRetornoFacturas.DIAS_TOPE_TRAS_VENCIMIENTO_POR_DEFECTO;
        /// <summary>«empresa|Nº Orden» de cada cobro con reserva viva: en las consultas a mano no es un negativo (en memoria se leen al momento).</summary>
        public List<string> CobrosReservadosVivos { get; set; } = new List<string>();

        /// <param name="db">Null = un contexto propio (los repositorios a mano no tienen uno).</param>
        public static CondicionesRetencionRemesa Leer(NVEntities db = null)
        {
            Tuple<DateTime, CondicionesRetencionRemesa> guardada = ultima;
            if (guardada != null && DateTime.UtcNow - guardada.Item1 < DURACION)
            {
                return guardada.Item2;
            }
            var condiciones = new CondicionesRetencionRemesa();
            NVEntities propio = null;
            try
            {
                NVEntities contexto = db ?? (propio = new NVEntities());
                bool completas = Intentar("las agencias con seguimiento", () =>
                    condiciones.AgenciasConSeguimiento = new Agencias.FabricaAgenciasRemotas(contexto).AgenciasConSeguimiento.ToArray());
                completas &= Intentar("los días del retorno", () =>
                {
                    condiciones.DiasLaborablesTrasRetorno = GatingRetornoFacturas.Dias(
                        Parametro(contexto, Constantes.ParametrosUsuario.REMESA_RETORNO_DIAS_LABORABLES), condiciones.DiasLaborablesTrasRetorno);
                    condiciones.DiasTopeTrasVencimiento = GatingRetornoFacturas.Dias(
                        Parametro(contexto, Constantes.ParametrosUsuario.REMESA_RETORNO_DIAS_TOPE), condiciones.DiasTopeTrasVencimiento);
                });
                completas &= Intentar("los cobros reservados", () =>
                    condiciones.CobrosReservadosVivos = contexto.Database.SqlQuery<CobroReservadoSaldo>(LectorCobrosReservadosSaldo.SQL_VIVAS).ToList()
                        .Select(r => $"{r.Empresa?.Trim()}|{r.NumOrdenCobro}").ToList());
                if (completas && condiciones.AgenciasConSeguimiento.Length > 0)
                {
                    ultima = Tuple.Create(DateTime.UtcNow, condiciones);
                }
                return condiciones;
            }
            finally
            {
                propio?.Dispose();
            }
        }

        private static string Parametro(NVEntities db, string clave)
            => db.ParametrosUsuario
                .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO && p.Clave == clave)
                .Select(p => p.Valor)
                .ToList()
                .FirstOrDefault();

        private static bool Intentar(string que, Action leer)
        {
            try
            {
                leer();
                return true;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Recibos retenidos por la entrega] No se han podido leer {que}: {ex.Message}", ex));
                return false;
            }
        }
    }
}
