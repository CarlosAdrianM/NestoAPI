using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Picking
{
    public class RellenadorPrepagosService : IRellenadorPrepagosService
    {
        NVEntities db = new NVEntities();

        public string CorreoUsuario(string usuario)
        {
            if (usuario == null)
            {
                return String.Empty;
            }
            string usuarioSinDominio = usuario.Contains("\\") ? usuario.Substring(usuario.IndexOf("\\") + 1).Trim() : usuario;
            return db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == usuarioSinDominio && p.Clave == Parametros.Claves.CorreoDefecto)?.Valor;
        }

        public List<ExtractoClienteDTO> ExtractosPendientes(int pedido)
        {
            var cliente = db.CabPedidoVtas.First(p => p.Número == pedido).Nº_Cliente;
            // Novedades 1013 (Carlos, 18/11/26): solo cuenta lo pendiente del cliente en las empresas 1 y 3. El 930959 del 31517 se
            // quedó retenido, con su prepago entero, por una factura de 2019 de la empresa 4 (14,40 €) que contaba como deuda vencida.
            // Carlos 11/12/26: la regla común EmpresasDeLaDeuda (mismo resultado).
            List<ExtractoClienteDTO> extractos = LeerPendientes(db, cliente,
                CondicionesRetencionRemesa.Leer(db), DateTime.Today);
            MarcarReembolsosPendientes(extractos, PedidosConReembolsoPendiente(extractos));
            ClasificarSaldosAFavor(cliente, extractos);
            return extractos;
        }

        /// <summary>
        /// Lo pendiente del cliente. Pedido 934358 (Carlos 30/12/26): a mano para saber en la MISMA consulta qué recibos vencidos retiene la
        /// remesa por la entrega (no son deuda vencida, <see cref="SqlReciboRetenidoPorEntrega"/>): el picking la lanza por cada pedido.
        /// </summary>
        internal static readonly string SQL_PENDIENTES = @"
SELECT e.[Nº Orden] AS Id, e.ImportePdte AS ImportePendiente, e.Estado, e.FechaVto AS Vencimiento, e.[Nº Documento] AS Documento, e.Concepto,
       CAST(CASE WHEN " + SqlReciboRetenidoPorEntrega.CUENTA + @" THEN 0 ELSE 1 END AS bit) AS Retenido,
       CAST(CASE WHEN " + SqlReciboRetenidoPorEntrega.ES_POR_RETORNO + @" THEN 1 ELSE 0 END AS bit) AS PorRetorno
FROM ExtractoCliente e" + SqlReciboRetenidoPorEntrega.Apply("e", "e.FechaVto < @hoy") + @"
WHERE e.ImportePdte <> 0 AND e.[Número] = @cliente AND e.Empresa IN (" + EmpresasDeLaDeuda.SQL_LISTA + ")";

        internal static List<ExtractoClienteDTO> LeerPendientes(NVEntities db, string cliente, CondicionesRetencionRemesa condiciones, DateTime hoy)
        {
            var parametros = new List<object>(SqlReciboRetenidoPorEntrega.Parametros(condiciones, hoy))
            {
                new SqlParameter("@cliente", SqlDbType.Char, 10) { Value = (object)cliente ?? DBNull.Value },
                new SqlParameter("@hoy", SqlDbType.DateTime) { Value = hoy.Date }
            };
            return db.Database.SqlQuery<FilaPendiente>(SQL_PENDIENTES, parametros.ToArray()).ToList()
                .Select(f => new ExtractoClienteDTO
                {
                    id = f.Id,
                    importePendiente = f.ImportePendiente,
                    estado = f.Estado,
                    vencimiento = f.Vencimiento,
                    documento = f.Documento,
                    concepto = f.Concepto,
                    retenidoPorEntrega = !f.Retenido ? null
                        : f.PorRetorno ? ReglaReciboRetenidoPorEntrega.TEXTO_RETORNO : ReglaReciboRetenidoPorEntrega.TEXTO
                })
                .ToList();
        }

        private class FilaPendiente
        {
            public int Id { get; set; }
            public decimal ImportePendiente { get; set; }
            public string Estado { get; set; }
            public DateTime? Vencimiento { get; set; }
            public string Documento { get; set; }
            public string Concepto { get; set; }
            public bool Retenido { get; set; }
            public bool PorRetorno { get; set; }
        }

        /// <summary>
        /// Novedades 1302: de los números que nombran los saldos a favor, cuáles son pedidos y cuáles facturas de ESE cliente (una
        /// consulta para cada cosa, sea cual sea el número de apuntes), y la clasificación pura de <see cref="ClasificadorSaldoAFavor"/>.
        /// </summary>
        private void ClasificarSaldosAFavor(string cliente, List<ExtractoClienteDTO> extractos)
        {
            List<int> numeros = ClasificadorSaldoAFavor.PedidosCandidatos(extractos).ToList();
            List<string> referencias = ClasificadorSaldoAFavor.FacturasCandidatas(extractos).ToList();
            // Novedad 1658 (Carlos 11/12/26): en la misma consulta, el total de las líneas (con IVA) de cada pedido: es el tope de
            // lo que se le reserva. Una cabecera vacía (el 931624 del 39346) da 0 y su pago queda libre.
            // Novedad 1676 (Carlos 14/12/26): en esa misma consulta, lo sin facturar (Estado -1 a 2), los prepagos sin facturar de
            // esa cabecera y si tiene líneas facturadas: el tope es lo que le falta por cubrir, no el total de sus líneas.
            int pendiente = Constantes.EstadosLineaVenta.PENDIENTE;
            int albaran = Constantes.EstadosLineaVenta.ALBARAN;
            int factura = Constantes.EstadosLineaVenta.FACTURA;
            List<FilaCoberturaPedido> filas = numeros.Count == 0 ? new List<FilaCoberturaPedido>()
                : db.CabPedidoVtas.Where(c => c.Nº_Cliente == cliente && numeros.Contains(c.Número))
                    .Select(c => new FilaCoberturaPedido
                    {
                        Pedido = c.Número,
                        TotalLineas = db.LinPedidoVtas.Where(l => l.Empresa == c.Empresa && l.Número == c.Número).Sum(l => (decimal?)l.Total) ?? 0,
                        SinFacturar = db.LinPedidoVtas.Where(l => l.Empresa == c.Empresa && l.Número == c.Número && l.Estado >= pendiente && l.Estado <= albaran)
                            .Sum(l => (decimal?)l.Total) ?? 0,
                        PrepagosSinFacturar = db.Prepagos.Where(p => p.Empresa == c.Empresa && p.Pedido == c.Número && p.Factura == null)
                            .Sum(p => (decimal?)p.Importe) ?? 0,
                        TieneLineasFacturadas = db.LinPedidoVtas.Any(l => l.Empresa == c.Empresa && l.Número == c.Número && l.Estado >= factura)
                    })
                    .ToList();
            List<KeyValuePair<int, string>> facturasPorPedido = FacturasDeLosPedidos(cliente, filas);
            List<string> facturas = referencias.Count == 0 ? new List<string>()
                : db.CabsFacturasVtas.Where(f => f.Nº_Cliente == cliente && referencias.Contains(f.Número))
                    .Select(f => f.Número).Distinct().ToList();
            // Pago de un efecto liquidado, A5 (Carlos 11/12/26): los cobros reservados vivos del cliente, en UNA consulta (sin la tabla, ninguno)
            List<CobroReservadoSaldo> reservados = ClasificadorSaldoAFavor.SaldosAFavor(extractos).Any()
                ? Infraestructure.Cobros.EfectosLiquidados.LectorCobrosReservadosSaldo.Leer(db, new[] { cliente })
                : new List<CobroReservadoSaldo>();
            ClasificadorSaldoAFavor.Clasificar(extractos, ClasificadorSaldoAFavor.Coberturas(filas, facturasPorPedido), facturas, reservados);
        }

        /// <summary>
        /// Novedad 1676: las facturas de los pedidos nombrados que tienen líneas facturadas, en UNA lectura corta (ninguna si no hay).
        /// Lo pendiente de cobro de cada factura sale de los apuntes del cliente que ya están en memoria. Si la lectura falla, null:
        /// esos pedidos reservan hasta el total de sus líneas (lo conservador) y la traza lo dice; el fallo va a ELMAH.
        /// </summary>
        private List<KeyValuePair<int, string>> FacturasDeLosPedidos(string cliente, List<FilaCoberturaPedido> filas)
        {
            List<int> conFacturadas = filas.Where(f => f.TieneLineasFacturadas).Select(f => f.Pedido).Distinct().ToList();
            if (conFacturadas.Count == 0)
            {
                return new List<KeyValuePair<int, string>>();
            }
            int factura = Constantes.EstadosLineaVenta.FACTURA;
            try
            {
                return db.LinPedidoVtas
                    .Where(l => l.Nº_Cliente == cliente && conFacturadas.Contains(l.Número) && l.Estado >= factura && l.Nº_Factura != null)
                    .Select(l => new { l.Número, l.Nº_Factura })
                    .Distinct()
                    .ToList()
                    .Select(l => new KeyValuePair<int, string>(l.Número, l.Nº_Factura))
                    .ToList();
            }
            catch (Exception ex)
            {
                try
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"[Picking: saldo a favor] No se pudieron leer las facturas de los pedidos {string.Join(", ", conFacturadas)} del cliente {cliente?.Trim()}: se reserva hasta el total de sus líneas.", ex)));
                }
                catch
                {
                    // Sin ELMAH (tests o sin contexto): no se para el picking.
                }
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#815: de las facturas pendientes del cliente (las deudas), las que son de un pedido con un envío cuyo
        /// reembolso diferido (#742) sigue sin contabilizar, con su pedido. La regla vive en
        /// <see cref="FacturasConReembolsoPendienteDeEntrega"/> (la comparte la cartera vencida de PlazosPagoController).
        /// </summary>
        private IDictionary<string, int> PedidosConReembolsoPendiente(List<ExtractoClienteDTO> extractos)
        {
            IEnumerable<string> facturas = extractos
                .Where(e => e.importePendiente > 0)
                .Select(e => e.documento);
            return FacturasConReembolsoPendienteDeEntrega.Leer(db, facturas);
        }

        /// <summary>
        /// NestoAPI#815: marca como <see cref="ExtractoClienteDTO.ReembolsoPendienteDeEntrega"/> las deudas cuyo documento es
        /// una de esas facturas (el reembolso se contabilizará cuando la agencia entregue: no es deuda vencida).
        /// </summary>
        internal static void MarcarReembolsosPendientes(List<ExtractoClienteDTO> extractos, IDictionary<string, int> pedidoPorFactura)
        {
            if (extractos == null || pedidoPorFactura == null || pedidoPorFactura.Count == 0)
            {
                return;
            }
            foreach (ExtractoClienteDTO extracto in extractos.Where(e => e.importePendiente > 0 && !string.IsNullOrWhiteSpace(e.documento)))
            {
                if (pedidoPorFactura.TryGetValue(extracto.documento.Trim(), out int pedido))
                {
                    extracto.ReembolsoPendienteDeEntrega = true;
                    extracto.PedidoReembolsoPendiente = pedido;
                }
            }
        }

        /// <summary>
        /// Novedades 1302: los pedidos PRE del mismo cliente (distintos de este) con líneas en un picking anterior y sin
        /// facturar (Picking &gt; 0, Estado de -1 a 2). Una sola consulta: líneas agrupadas por pedido y sus prepagos sin
        /// factura en una subconsulta.
        /// </summary>
        public List<PedidoPrepagoEnPickingDTO> PedidosPrepagoEnPicking(int pedido)
        {
            string cliente = db.CabPedidoVtas.Where(p => p.Número == pedido).Select(p => p.Nº_Cliente).FirstOrDefault();
            if (cliente == null)
            {
                return new List<PedidoPrepagoEnPickingDTO>();
            }
            string prepago = Constantes.PlazosPago.PREPAGO;
            int pendiente = Constantes.EstadosLineaVenta.PENDIENTE;
            int factura = Constantes.EstadosLineaVenta.FACTURA;
            return (from l in db.LinPedidoVtas
                    join c in db.CabPedidoVtas on new { l.Empresa, l.Número } equals new { c.Empresa, c.Número }
                    where c.Nº_Cliente == cliente && c.PlazosPago == prepago && c.Número != pedido
                        && l.Picking > 0 && l.Estado >= pendiente && l.Estado < factura
                    group l by l.Número into g
                    select new PedidoPrepagoEnPickingDTO
                    {
                        Pedido = g.Key,
                        ImporteEnPicking = g.Sum(x => x.Total),
                        Prepagos = db.Prepagos.Where(p => p.Pedido == g.Key && p.Factura == null).Sum(p => (decimal?)p.Importe) ?? 0
                    })
                .ToList();
        }

        public List<PrepagoDTO> Prepagos(int pedido)
        {
            return db.Prepagos.Where(p => p.Pedido == pedido && p.Factura == null)
                .Select(p => new PrepagoDTO
                {
                    Importe = p.Importe
                })
                .ToList();
        }
    }
}