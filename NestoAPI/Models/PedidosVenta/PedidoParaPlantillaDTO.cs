using System;
using System.Collections.Generic;

namespace NestoAPI.Models.PedidosVenta
{
    /// <summary>
    /// Nesto#397: el pedido YA en forma de plantilla de venta. La inversión PedidoVentaDTO →
    /// plantilla (colapsar las 2 líneas de una oferta en una, clasificar los regalos Ganavisiones)
    /// vive en el backend (<see cref="Infraestructure.PedidosVenta.ConvertidorPedidoAPlantilla"/>)
    /// para que Nesto y NestoApp solo mapeen esta estructura a sus ViewModels, sin duplicarla.
    /// </summary>
    public class PedidoParaPlantillaDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        // Nº del pedido en edición: la plantilla en modo edición guarda con PUT sobre este número.
        public int NumeroPedido { get; set; }
        public bool EsPresupuesto { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public string ComentarioPicking { get; set; }
        // NestoAPI#337: sin esto, editar por plantilla perdía el flag (se guardaba en false).
        public bool AvisarConImporteAlCogerPicking { get; set; }
        public string Comentarios { get; set; }
        public string Ruta { get; set; }
        public bool ServirJunto { get; set; }
        // NestoAPI#482 / Nesto#476: el modo de servicio (1 todo junto, 2 según entre, 4 ahora lo que
        // hay y el resto de una vez). NULL en pedidos anteriores al modo: el cliente lo deriva de ServirJunto.
        public byte? ModoServicio { get; set; }
        public bool MantenerJunto { get; set; }
        /// <summary>NestoAPI#723 / Nesto#562: el P.O. («Su pedido») del pedido, para que «Modificar con plantilla» no lo pierda (con la marca de P.O. obligatorio el PUT daría 400).</summary>
        public string SuPedido { get; set; }
        /// <summary>NestoAPI#542: el modo de facturación que rige (siempre con valor), para que la plantilla lo enseñe al modificar.</summary>
        public byte? ModoFacturacion { get; set; }
        /// <summary>NestoAPI#925: el pedido es una nota de entrega.</summary>
        public bool NotaEntrega { get; set; }
        /// <summary>NestoAPI#925: «Entrega», «Recogida» o «Cobro» si es nota (la regla del detalle); null si no lo es.</summary>
        public string TipoNotaEntrega { get; set; }
        // De las líneas (la cabecera no las lleva): entrega mínima y almacén de la primera línea real.
        public DateTime? FechaEntrega { get; set; }
        public string Almacen { get; set; }
        public List<LineaParaPlantillaDTO> Lineas { get; set; } = new List<LineaParaPlantillaDTO>();
        public List<RegaloParaPlantillaDTO> Regalos { get; set; } = new List<RegaloParaPlantillaDTO>();
        // NestoAPI#303: nº de líneas ya en albarán/factura (estado >= 2) que NO se cargan en la
        // plantilla (no son modificables). El cliente lo usa para avisar al usuario; el PUT las
        // conserva sin tocar aunque no vengan en el payload.
        public int LineasEnAlbaranOFactura { get; set; }
    }

    /// <summary>
    /// Una línea de la plantilla: la parte de pago (Cantidad/Precio/Descuento) y, si la línea
    /// pertenece a una oferta, la parte de oferta colapsada (CantidadOferta y, si la oferta es
    /// personalizada tipo "2ª unidad al 50 %", PersonalizarOferta + PrecioOferta/DescuentoOferta).
    /// </summary>
    public class LineaParaPlantillaDTO
    {
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public decimal Precio { get; set; }
        /// <summary>El descuento de LÍNEA de la línea de pago (LinPedidoVta.Descuento), no el de producto.</summary>
        public decimal Descuento { get; set; }
        /// <summary>
        /// Incidencia 1504 (María José, pedido 931500, 27/11/26): el descuento de PRODUCTO grabado en la línea de pago
        /// (LinPedidoVta.DescuentoProducto), que es donde van los de campaña (Black Friday) y el 100 % de las muestras. Sin él, la
        /// plantilla pintaba 0 % y, al guardar, la línea perdía el descuento. Mismo nombre que espera Nesto
        /// (LineaParaPlantillaModel.DescuentoProducto): si llega, no hace la segunda lectura del pedido. Se manda tal cual está
        /// grabado aunque AplicarDescuento sea falso (el cliente lo compone con AplicarDescuento, como SumaDescuentos).
        /// </summary>
        public decimal DescuentoProducto { get; set; }
        public bool AplicarDescuento { get; set; }
        public int CantidadOferta { get; set; }
        public bool PersonalizarOferta { get; set; }
        public decimal PrecioOferta { get; set; }
        public decimal DescuentoOferta { get; set; }
        // Ids de LinPedidoVta originales, para que el PUT del modo edición actualice las líneas
        // existentes en vez de recrearlas (0/null = línea que no existía).
        public int IdLineaPago { get; set; }
        public int? IdLineaOferta { get; set; }
        // Las líneas con PICKING ya están preparadas en el almacén: no se pueden modificar ni
        // quitar desde la plantilla (el cliente lo valida antes del PUT con datos frescos).
        public bool PagoTienePicking { get; set; }
        public bool OfertaTienePicking { get; set; }
        /// <summary>
        /// Sugerencia 756 (Sancho, pedido 929207): el grupo del producto (COS, ACC, PEL…). Sin él, la plantilla en modo edición
        /// no contaba las líneas que ya tenía el pedido en la base bonificable de Ganavisiones (81,17 € en vez de 264,08 €).
        /// </summary>
        public string Grupo { get; set; }
    }

    /// <summary>Regalo Ganavisiones (confirmado contra la tabla Ganavision por el GET, #279).</summary>
    public class RegaloParaPlantillaDTO
    {
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public int IdLinea { get; set; }
        public bool TienePicking { get; set; }
        /// <summary>
        /// Novedades 1744/1746 (pedido 933707, 21/12/26), aditivo: el precio unitario y el IVA con los que está guardado el regalo,
        /// para que la plantilla lo conserve tal cual aunque hoy no salga en la lista de regalos (sin disponible, caducado…).
        /// </summary>
        public decimal Precio { get; set; }
        public string Iva { get; set; }
    }
}
