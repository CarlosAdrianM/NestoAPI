using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Models;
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
        public string Documento { get; set; }
        public string FormaPago { get; set; }
        public string TipoApunte { get; set; }
        public decimal ImportePendiente { get; set; }
    }

    /// <summary>
    /// Pedido 934358 (Carlos 30/12/26): «No es culpa del cliente, no lo hemos girado nosotros. Ese recibo no tiene que contar como deuda
    /// vencida en ningún lado». LA REGLA (pura): un recibo bancario vencido que la remesa NO gira porque el envío de agencia de su pedido
    /// sigue sin confirmar la entrega (o incidentado) no cuenta como deuda VENCIDA. Sigue siendo dinero pendiente.
    /// <list type="bullet">
    /// <item>Solo recibos bancarios con número de factura: lo que no se gira (transferencia, efectivo, tarjeta) lo paga el cliente.</item>
    /// <item>Solo lo que en la remesa se puede forzar (<see cref="GatingEntregaFacturas.EsForzable"/>): el envío DEVUELTO sigue contando.</item>
    /// <item>Un impagado ya se giró: cuenta siempre. Un saldo a favor no es deuda: no se toca.</item>
    /// </list>
    /// Dos formas de usarla: en memoria (<see cref="RecibosRetenidosPorEntrega"/>, con el gating de la remesa) y dentro de una consulta a
    /// mano (<see cref="SqlReciboRetenidoPorEntrega"/>). ReciboRetenidoPorEntregaLocalDbTests comprueba que dan lo mismo.
    /// La tabla sitio → qué hace está en docs/claude/facturacion-contabilidad.md.
    /// </summary>
    public static class ReglaReciboRetenidoPorEntrega
    {
        /// <summary>Para las listas de lo pendiente que pueden decirlo.</summary>
        public const string TEXTO = "Retenido por la entrega del envío: no se ha girado todavía.";

        /// <summary>¿Merece la pena mirar sus envíos? (Es un recibo con factura, a deber y que no es un impagado.)</summary>
        public static bool PuedeEstarRetenido(EfectoVencido efecto)
            => efecto != null
                && efecto.ImportePendiente > 0
                && !string.IsNullOrWhiteSpace(efecto.Documento)
                && string.Equals(efecto.FormaPago?.Trim(), Constantes.FormasPago.RECIBO_BANCARIO, StringComparison.OrdinalIgnoreCase)
                && efecto.TipoApunte?.Trim() != Constantes.ExtractosCliente.TiposApunte.IMPAGADO;

        /// <param name="peorEstado">El peor estado de los envíos sin entregar de su factura (el gating de la remesa); null = no hay.</param>
        public static bool EstaRetenido(EfectoVencido efecto, short? peorEstado)
            => PuedeEstarRetenido(efecto) && peorEstado.HasValue && GatingEntregaFacturas.EsForzable(peorEstado.Value);
    }

    /// <summary>
    /// La regla en memoria, para los sitios que ya tienen los efectos vencidos: una lectura del gating por empresa y solo si hay algún recibo
    /// que mirar. Si la lectura falla, ELMAH y ninguno está retenido: un fallo nunca quita una deuda ni regala plazos.
    /// </summary>
    public class RecibosRetenidosPorEntrega
    {
        private readonly Func<string, IEnumerable<string>, IDictionary<string, short>> leerPeorEstado;

        /// <param name="leerPeorEstado">Empresa y facturas → peor estado de sus envíos sin entregar. Null = <see cref="GatingEntregaFacturas"/>.</param>
        public RecibosRetenidosPorEntrega(NVEntities db, Func<string, IEnumerable<string>, IDictionary<string, short>> leerPeorEstado = null)
        {
            // Task.Run: el gating es asíncrono y aquí se lee también desde métodos síncronos (fuera del contexto de ASP.NET no se bloquea)
            this.leerPeorEstado = leerPeorEstado ?? ((empresa, facturas) => Task.Run(() =>
                new GatingEntregaFacturas(db, () => AgenciasDelGatingDeEntrega.Leer(db)).PeorEstadoSinEntregarPorFactura(empresa, facturas))
                .GetAwaiter().GetResult());
        }

        /// <summary>De esos efectos VENCIDOS, los que no cuentan como deuda vencida.</summary>
        public HashSet<T> Retenidos<T>(IEnumerable<T> vencidos, Func<T, EfectoVencido> leer) where T : class
        {
            var retenidos = new HashSet<T>();
            var recibos = (vencidos ?? Enumerable.Empty<T>())
                .Select(v => new { Original = v, Efecto = leer(v) })
                .Where(v => ReglaReciboRetenidoPorEntrega.PuedeEstarRetenido(v.Efecto))
                .ToList();
            foreach (var porEmpresa in recibos.GroupBy(r => r.Efecto.Empresa?.Trim()))
            {
                IDictionary<string, short> peorEstado;
                try
                {
                    peorEstado = leerPeorEstado(porEmpresa.Key, porEmpresa.Select(r => r.Efecto.Documento.Trim()).Distinct().ToList());
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception("[Recibos retenidos por la entrega] No se han podido leer los envíos; " +
                        "los recibos cuentan como deuda vencida, como siempre: " + ex.Message, ex));
                    continue;
                }
                foreach (var recibo in porEmpresa)
                {
                    short? peor = peorEstado != null && peorEstado.TryGetValue(recibo.Efecto.Documento.Trim(), out short estado) ? estado : (short?)null;
                    if (ReglaReciboRetenidoPorEntrega.EstaRetenido(recibo.Efecto, peor))
                    {
                        _ = retenidos.Add(recibo.Original);
                    }
                }
            }
            return retenidos;
        }

        /// <summary>De esos apuntes VENCIDOS del extracto, los que sí cuentan como deuda vencida, en el mismo orden.</summary>
        public List<ExtractoCliente> SinRetenidos(IEnumerable<ExtractoCliente> vencidos)
        {
            List<ExtractoCliente> lista = (vencidos ?? Enumerable.Empty<ExtractoCliente>()).ToList();
            HashSet<ExtractoCliente> retenidos = Retenidos(lista, e => new EfectoVencido
            {
                Empresa = e.Empresa,
                Documento = e.Nº_Documento,
                FormaPago = e.FormaPago,
                TipoApunte = e.TipoApunte,
                ImportePendiente = e.ImportePdte
            });
            return retenidos.Count == 0 ? lista : lista.Where(e => !retenidos.Contains(e)).ToList();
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

        /// <summary>Condición «este efecto sí cuenta como vencido» (nunca NULL, se puede negar).</summary>
        public static readonly string CUENTA = $"ISNULL(retenido.PeorEstado, {Constantes.Agencias.ESTADO_DEVUELTO}) >= {Constantes.Agencias.ESTADO_DEVUELTO}";

        /// <param name="alias">El alias de ExtractoCliente en la consulta.</param>
        /// <param name="vencido">La condición de vencido de la consulta, con ese alias.</param>
        public static string Apply(string alias, string vencido) => $@"
OUTER APPLY (SELECT MAX(envRet.Estado) AS PeorEstado
    FROM LinPedidoVta linRet WITH (NOLOCK)
    INNER JOIN EnviosAgencia envRet WITH (NOLOCK) ON envRet.Pedido = linRet.[Número]
    WHERE {alias}.FormaPago = '{Constantes.FormasPago.RECIBO_BANCARIO}' AND {alias}.TipoApunte <> '{Constantes.ExtractosCliente.TiposApunte.IMPAGADO}'
        AND {alias}.ImportePdte > 0 AND {alias}.[Nº Documento] <> '' AND {vencido}
        AND linRet.Empresa = {alias}.Empresa AND linRet.[Nº Factura] = {alias}.[Nº Documento]
        AND envRet.Estado NOT IN ({Constantes.Agencias.ESTADO_ENTREGADO}, {Constantes.Agencias.ESTADO_CERRADO_A_MANO})
        AND envRet.Fecha >= {PARAMETRO_CORTE}
        AND CHARINDEX(',' + CAST(envRet.Agencia AS varchar(12)) + ',', {PARAMETRO_AGENCIAS}) > 0) retenido
";

        /// <summary>Las agencias con seguimiento (lista «,1,12,13,») y la fecha de corte del seguimiento, las mismas del gating.</summary>
        public static SqlParameter[] Parametros(IEnumerable<int> agenciasConSeguimiento) => new[]
        {
            new SqlParameter(PARAMETRO_AGENCIAS, SqlDbType.VarChar, 1000) { Value = "," + string.Join(",", agenciasConSeguimiento ?? Enumerable.Empty<int>()) + "," },
            new SqlParameter(PARAMETRO_CORTE, SqlDbType.Date) { Value = SeguimientoEnviosJobsService.FECHA_CORTE }
        };
    }

    /// <summary>
    /// Las agencias con seguimiento (<see cref="Agencias.FabricaAgenciasRemotas.AgenciasConSeguimiento"/>), recordadas unos minutos para no
    /// leerlas en cada pedido o cliente. Si no se pueden leer, ELMAH y ninguna: no se retiene nada y todo cuenta como siempre.
    /// </summary>
    internal static class AgenciasDelGatingDeEntrega
    {
        internal static readonly TimeSpan DURACION = TimeSpan.FromMinutes(10);
        private static volatile Tuple<DateTime, int[]> ultima;

        /// <param name="db">Null = un contexto propio (los repositorios a mano no tienen uno).</param>
        public static int[] Leer(NVEntities db = null)
        {
            Tuple<DateTime, int[]> guardada = ultima;
            if (guardada != null && DateTime.UtcNow - guardada.Item1 < DURACION)
            {
                return guardada.Item2;
            }
            NVEntities propio = null;
            try
            {
                int[] agencias = new Agencias.FabricaAgenciasRemotas(db ?? (propio = new NVEntities())).AgenciasConSeguimiento.ToArray();
                if (agencias.Length > 0)
                {
                    ultima = Tuple.Create(DateTime.UtcNow, agencias);
                }
                return agencias;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Recibos retenidos por la entrega] No se han podido leer las agencias con seguimiento; " +
                    "los recibos cuentan como deuda vencida, como siempre: " + ex.Message, ex));
                return new int[0];
            }
            finally
            {
                propio?.Dispose();
            }
        }
    }
}
