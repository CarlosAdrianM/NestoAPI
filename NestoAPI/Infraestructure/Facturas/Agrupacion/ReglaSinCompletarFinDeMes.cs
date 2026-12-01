using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26 (Facturación): pedidos «Al completar el pedido» (MantenerJunto) a los que les queda algo sin albarán. El fin
    /// de mes factura lo servido (quita y repone MantenerJunto al destino); Facturación quiere verlos en la vista previa y decidir
    /// uno a uno. Pura: sin BD.
    /// </summary>
    public static class ReglaSinCompletarFinDeMes
    {
        /// <summary>Las líneas que quedan por servir: pendientes y en curso (estados -1..1, como la regla de la P.O. entera).</summary>
        public static int LineasPendientes(IEnumerable<LinPedidoVta> lineas)
            => (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Count(l => l != null && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado < Constantes.EstadosLineaVenta.ALBARAN);

        /// <summary>Los pedidos «Al completar» con líneas pendientes, con cuántas (ordenados por número).</summary>
        public static List<PedidoSinCompletarFinDeMes> PedidosSinCompletar(IEnumerable<CabPedidoVta> pedidos)
        {
            return (pedidos ?? Enumerable.Empty<CabPedidoVta>())
                .Where(p => p != null && p.MantenerJunto)
                .Select(p => new PedidoSinCompletarFinDeMes { Pedido = p.Número, LineasPendientes = LineasPendientes(p.LinPedidoVtas) })
                .Where(p => p.LineasPendientes > 0)
                .OrderBy(p => p.Pedido)
                .ToList();
        }
    }

    /// <summary>Carlos 01/12/26: un pedido «Al completar el pedido» del grupo al que le quedan líneas sin albarán.</summary>
    public class PedidoSinCompletarFinDeMes
    {
        public int Pedido { get; set; }
        public int LineasPendientes { get; set; }
    }

    /// <summary>Carlos 01/12/26: cuántos grupos de la vista previa tienen pedidos «Al completar» sin completar, y sus claves.</summary>
    public class ResumenGruposFinDeMes
    {
        public int Cantidad { get; set; }
        public IList<string> Claves { get; set; } = new List<string>();
    }

    /// <summary>Carlos 01/12/26: un albarán de la vista previa con su fecha.</summary>
    public class AlbaranPreviaFinDeMes
    {
        public int Numero { get; set; }
        public System.DateTime? Fecha { get; set; }
    }
}
