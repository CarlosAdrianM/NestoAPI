using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Models.Picking
{
    /// <summary>
    /// Novedad 1747 (Laura, 21/12/26): nueve pedidos de prepago del 31517, pagados enteros, retenidos en el picking. La factura
    /// NV2620252 (97,97, del pedido 933261, contra reembolso) contaba entera como deuda vencida, y el cobro de −97,97
    /// «S/Pago pedido 933261 a ASM c/31517» que la paga estaba reservado al pedido 933261 por «lo pendiente de cobro de sus
    /// facturas» (novedad 1676): el mismo dinero pagaba la factura para la reserva y no la pagaba para la deuda.
    /// <para>LA REGLA (pura): la deuda vencida de las facturas de un pedido se compensa con el saldo a favor reservado a ese mismo
    /// pedido. Nunca por debajo de 0 ni por más de lo reservado; una factura nunca se compensa dos veces (si es de varios pedidos,
    /// su pendiente se reparte en orden de pedido); un cobro que nombra otro pedido no compensa nada. Lo compensado deja de contar
    /// como pagado del pedido nombrado (<see cref="ReservadoQueQuedaAlPedido"/>): el mismo dinero no paga dos veces.</para>
    /// </summary>
    public static class ReglaDeudaFacturasPedidoNombrado
    {
        /// <param name="extractos">Los apuntes válidos del cliente, ya clasificados (<see cref="ClasificadorSaldoAFavor"/>).</param>
        /// <param name="esDeudaQueCuenta">El mismo criterio de deuda vencida del picking (vencida, no un reembolso pendiente de entrega).</param>
        public static List<CompensacionDeudaPedido> Compensaciones(IEnumerable<ExtractoClienteDTO> extractos, Func<ExtractoClienteDTO, bool> esDeudaQueCuenta)
        {
            List<ExtractoClienteDTO> todos = (extractos ?? Enumerable.Empty<ExtractoClienteDTO>()).Where(e => e != null).ToList();
            var resultado = new List<CompensacionDeudaPedido>();
            if (esDeudaQueCuenta == null)
            {
                return resultado;
            }
            // Lo que queda por compensar de cada factura con deuda que cuenta (una factura nunca se compensa dos veces)
            var pendientePorFactura = todos
                .Where(e => e.importePendiente > 0 && !string.IsNullOrWhiteSpace(e.documento) && esDeudaQueCuenta(e))
                .GroupBy(e => e.documento.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.Sum(e => e.importePendiente));
            if (pendientePorFactura.Count == 0)
            {
                return resultado;
            }

            var reservadosPorPedido = todos
                .Where(e => e.importePendiente < 0 && e.PedidoReservado.HasValue && e.FacturasPedidoReservado != null && e.FacturasPedidoReservado.Count > 0)
                .GroupBy(e => e.PedidoReservado.Value)
                .OrderBy(g => g.Key);
            foreach (IGrouping<int, ExtractoClienteDTO> grupo in reservadosPorPedido)
            {
                decimal quedaReservado = grupo.Sum(ClasificadorSaldoAFavor.ParteReservada);
                if (quedaReservado <= 0)
                {
                    continue;
                }
                var compensacion = new CompensacionDeudaPedido { Pedido = grupo.Key };
                IEnumerable<string> facturas = grupo.SelectMany(e => e.FacturasPedidoReservado)
                    .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().ToUpperInvariant()).Distinct().OrderBy(f => f);
                foreach (string factura in facturas)
                {
                    if (quedaReservado <= 0)
                    {
                        break;
                    }
                    if (!pendientePorFactura.TryGetValue(factura, out decimal pendiente) || pendiente <= 0)
                    {
                        continue;
                    }
                    decimal importe = Math.Min(pendiente, quedaReservado);
                    pendientePorFactura[factura] = pendiente - importe;
                    quedaReservado -= importe;
                    compensacion.Facturas.Add(new KeyValuePair<string, decimal>(factura, importe));
                }
                if (compensacion.Importe > 0)
                {
                    resultado.Add(compensacion);
                }
            }
            return resultado;
        }

        /// <summary>Lo compensado con lo reservado a ese pedido (0 si nada).</summary>
        public static decimal CompensadoDelPedido(IEnumerable<CompensacionDeudaPedido> compensaciones, int pedido)
            => (compensaciones ?? Enumerable.Empty<CompensacionDeudaPedido>()).Where(c => c.Pedido == pedido).Sum(c => c.Importe);

        /// <summary>Lo reservado al pedido que sigue pagando el pedido: lo reservado menos lo que ya ha pagado sus facturas vencidas.</summary>
        public static decimal ReservadoQueQuedaAlPedido(IEnumerable<ExtractoClienteDTO> extractos, IEnumerable<CompensacionDeudaPedido> compensaciones, int pedido)
            => Math.Max(0, ClasificadorSaldoAFavor.ReservadoA(extractos, pedido) - CompensadoDelPedido(compensaciones, pedido));

        /// <summary>Para la traza del picking: « Deuda vencida compensada con el saldo reservado a su pedido: NV2620252 97,97 (pedido 933261).»</summary>
        public static string Texto(IEnumerable<CompensacionDeudaPedido> compensaciones)
        {
            List<string> partes = (compensaciones ?? Enumerable.Empty<CompensacionDeudaPedido>())
                .SelectMany(c => c.Facturas.Select(f => $"{f.Key} {f.Value:0.00} (pedido {c.Pedido})"))
                .ToList();
            return partes.Count == 0 ? string.Empty
                : " Deuda vencida compensada con el saldo reservado a su pedido (no cuenta como deuda): " + string.Join("; ", partes) + ".";
        }
    }

    /// <summary>Novedad 1747: lo que el saldo reservado a un pedido paga de la deuda vencida de sus facturas.</summary>
    public class CompensacionDeudaPedido
    {
        public int Pedido { get; set; }
        /// <summary>Factura → importe compensado.</summary>
        public List<KeyValuePair<string, decimal>> Facturas { get; } = new List<KeyValuePair<string, decimal>>();
        public decimal Importe => Facturas.Sum(f => f.Value);
    }
}
