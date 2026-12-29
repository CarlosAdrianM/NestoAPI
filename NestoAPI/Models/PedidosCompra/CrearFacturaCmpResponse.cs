namespace NestoAPI.Models.PedidosCompra
{
    public class CrearFacturaCmpResponse
    {
        public int AsientoFactura { get; set; }
        public int AsientoPago { get; set; }
        public bool Exito { get; set; }
        public int ExtractoProveedorCarteraId { get; set; }
        public int Factura { get; set; }
        public decimal ImporteFactura { get; set; }
        public int Pedido { get; set; }
        /// <summary>NestoAPI#384: la factura del proveedor YA estaba contabilizada y no se ha
        /// creado nada (idempotencia: reintentar tras un error solo crea lo que falta).</summary>
        public bool YaExistia { get; set; }
        /// <summary>NestoAPI#930: true si es un ensayo (no se ha creado nada; Exito = false).</summary>
        public bool Ensayo { get; set; }
        /// <summary>NestoAPI#930/#929: solo en el ensayo, cómo quedaría la factura (líneas, IVA por tipo, total, vencimientos, asiento y avisos).</summary>
        public NestoAPI.Infraestructure.PedidosCompra.PrevisualizacionFacturaCompraDTO Previsualizacion { get; set; }
        /// <summary>NestoAPI#939: lo pagado por banco o liquidado (null si no se pidió; en el ensayo, en <c>Previsualizacion.Pago</c>).</summary>
        public NestoAPI.Infraestructure.PedidosCompra.PagoFacturaCompraDTO Pago { get; set; }
    }
}