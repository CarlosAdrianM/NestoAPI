using NestoAPI.Models;
using System;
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

        // ----- Novedad 1811 (30/12/26): el límite de tiempo. Sin rellenar con el interruptor apagado. -----

        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>El mes que se cierra (yyyy-MM).</summary>
        public string Cierre { get; set; }
        /// <summary>El primer albarán sin facturar del pedido: desde su mes se cuenta.</summary>
        public DateTime? FechaPrimerAlbaran { get; set; }
        /// <summary>1 = el mes de ese primer albarán; 2 = el siguiente; 3 o más = se factura lo servido.</summary>
        public int? MesesSinCompletar { get; set; }
        /// <summary>«MesDelPedido», «NecesitaDecision» o «SeFacturaLoServido».</summary>
        public string Tramo { get; set; }
        /// <summary>Lo decidido en el segundo cierre (null = nada).</summary>
        public DecisionAlCompletar Decision { get; set; }
        public bool PendienteDeDecidir { get; set; }
        /// <summary>Se factura lo servido en este fin de mes (si AlCompletar.Aplica; si no, se facturaría).</summary>
        public bool SeFactura { get; set; }
        /// <summary>Tercer cierre o posterior: se factura aunque no esté en GruposConfirmados y no se puede validar.</summary>
        public bool Obligatorio { get; set; }
        /// <summary>Lo servido (en albarán hasta el corte) que se factura o se facturaría.</summary>
        public decimal BaseImponibleServida { get; set; }
        public decimal TotalServido { get; set; }
        /// <summary>La clave y la huella de su grupo propio, para GruposConfirmados (null en el primer cierre y si la regla no aplica).</summary>
        public string Clave { get; set; }
        public string Huella { get; set; }
        /// <summary>Su factura pasaría de los 60 días: para facturarlo por decisión, su Clave también en PlazoLegalAceptado.</summary>
        public bool SuperaPlazoLegal { get; set; }
        public string TextoPlazoLegal { get; set; }
        /// <summary>Otra regla del fin de mes lo aparta (retenido, excluido, sin IVA…), sea cual sea el tramo; null si ninguna.</summary>
        public string MotivoNoSeFactura { get; set; }
        /// <summary>Qué va a pasar (o, en Facturados, por qué se ha facturado), de usted.</summary>
        public string Texto { get; set; }
        /// <summary>Solo en Facturados.</summary>
        public string NumeroFactura { get; set; }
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
