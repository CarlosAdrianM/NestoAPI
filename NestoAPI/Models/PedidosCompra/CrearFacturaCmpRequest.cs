using System;

namespace NestoAPI.Models.PedidosCompra
{
    public class CrearFacturaCmpRequest
    {
        public PedidoCompraDTO Pedido { get; set; }
        public bool CrearPago { get; set; }
        public string ContraPartidaPago { get; set; }
        public string Documento { get; set; } // para poner datos que nos interese guardar
        /// <summary>
        /// NestoAPI#668: opcional. Si viene, el pedido, el albarán y la factura van con esta fecha y el pago
        /// se queda con la del pedido (la del movimiento del banco). Sin ella, todo como siempre.
        /// </summary>
        public DateTime? FechaFactura { get; set; }
        /// <summary>
        /// NestoAPI#930: opcional y por defecto FALSE (la conciliación del banco y las facturas de Amazon y de Meta no lo mandan y siguen
        /// igual). Con true no se escribe nada y se devuelve en <c>Previsualizacion</c> cómo quedaría la factura.
        /// </summary>
        public bool Ensayo { get; set; }
        /// <summary>NestoAPI#930: opcional, el total que espera quien llama (el del PDF). En el ensayo, aviso TOTAL_DISTINTO si no coincide.</summary>
        public decimal? TotalEsperado { get; set; }
    }
}