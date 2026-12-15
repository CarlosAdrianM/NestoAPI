using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Lo que hay que pagar ya de un pedido (sugerencia 1686).</summary>
    public class EntradaPedido
    {
        /// <summary>true = el pedido se paga con una entrada y el resto después: <see cref="Importe"/> es solo la entrada.</summary>
        public bool TieneEntrada { get; set; }
        /// <summary>Lo que hay que pagar ya: la entrada si la hay; si no, el total.</summary>
        public decimal Importe { get; set; }
        public decimal ImporteTotal { get; set; }
        /// <summary>De dónde sale la entrada: «Plazos», «Efectos a mano» o null (sin entrada).</summary>
        public string Origen { get; set; }
    }

    /// <summary>
    /// Sugerencia 1686 (María José, pedido 933217: TRN con E1/30, 450 €; OK de Carlos 15/12/26): con plazos CON ENTRADA (más de un
    /// plazo y el primero a 0 días y 0 meses, o con «señal», que prdCrearFacturaVta vence en la propia fecha de la factura), lo que hay
    /// que pagar ya es la entrada, no el total. La entrada sale del MISMO reparto que hace la factura (prdCrearFacturaVta: cada plazo
    /// ROUND(total / nº de plazos, 2) y el último lo que queda; en C#, <see cref="GestorFacturas.CalcularVencimientos(decimal, PlazoPago, string, string, DateTime)"/>),
    /// con sus céntimos. Con efectos a mano (EfectosPedidoVenta) que suman el total, como el procedimiento, mandan ellos: la entrada
    /// es lo que vence hoy o antes. Cualquier forma de pago. Pura.
    /// </summary>
    public static class ReglaEntradaPedido
    {
        public const string ORIGEN_PLAZOS = "Plazos";
        public const string ORIGEN_EFECTOS_A_MANO = "Efectos a mano";

        /// <summary>Más de un plazo y el primero vence en la fecha de la factura (0 días y 0 meses, o con «señal»).</summary>
        public static bool PlazosConEntrada(PlazoPago plazos)
            => plazos != null && plazos.Nº_Plazos > 1 && ((plazos.DíasPrimerPlazo == 0 && plazos.MesesPrimerPlazo == 0) || plazos.Señal);

        public static EntradaPedido Calcular(decimal total, PlazoPago plazos, IEnumerable<EfectoPedidoVenta> efectosAMano, DateTime hoy)
        {
            var sinEntrada = new EntradaPedido { Importe = total, ImporteTotal = total };
            if (total <= 0)
            {
                return sinEntrada;
            }

            List<EfectoPedidoVenta> efectos = (efectosAMano ?? Enumerable.Empty<EfectoPedidoVenta>()).Where(e => e != null).ToList();
            // prdCrearFacturaVta: los efectos a mano solo se usan si suman el total; si no, reparte con los plazos.
            if (efectos.Any() && efectos.Sum(e => e.Importe) == total)
            {
                decimal yaVencido = efectos.Where(e => e.FechaVencimiento.Date <= hoy.Date).Sum(e => e.Importe);
                return efectos.Count > 1 && yaVencido > 0 && yaVencido < total
                    ? new EntradaPedido { TieneEntrada = true, Importe = yaVencido, ImporteTotal = total, Origen = ORIGEN_EFECTOS_A_MANO }
                    : sinEntrada;
            }

            if (!PlazosConEntrada(plazos))
            {
                return sinEntrada;
            }
            List<VencimientoFactura> vencimientos = GestorFacturas.CalcularVencimientos(total, plazos, null, null, hoy.Date);
            decimal entrada = vencimientos.First().Importe;
            return entrada > 0 && entrada < total
                ? new EntradaPedido { TieneEntrada = true, Importe = entrada, ImporteTotal = total, Origen = ORIGEN_PLAZOS }
                : sinEntrada;
        }
    }
}
