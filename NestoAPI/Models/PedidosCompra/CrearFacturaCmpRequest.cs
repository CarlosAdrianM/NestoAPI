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
        /// <summary>
        /// NestoAPI#939, opcional: el banco (Bancos.Número) por el que se paga la factura en este mismo paso, con <see cref="FechaApunte"/>. Sin él
        /// ni <see cref="LiquidarConOrden"/>, la factura queda como siempre. Excluyente con <see cref="LiquidarConOrden"/> y con <see cref="CrearPago"/>.
        /// </summary>
        public string Banco { get; set; }
        /// <summary>NestoAPI#939: la fecha del apunte del banco (obligatoria con <see cref="Banco"/>); puede no ser la de la factura.</summary>
        public DateTime? FechaApunte { get; set; }
        /// <summary>
        /// NestoAPI#939, opcional: nº de orden de un movimiento del extracto del proveedor con importe pendiente. No se contabiliza otro pago: se
        /// liquida la factura con él, hasta donde llegue.
        /// </summary>
        public int? LiquidarConOrden { get; set; }
    }
}