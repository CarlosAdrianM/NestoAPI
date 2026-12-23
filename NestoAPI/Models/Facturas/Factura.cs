using System;
using System.Collections.Generic;
using System.Net.Mail;

namespace NestoAPI.Models.Facturas
{
    public class Factura
    {
        public string Cliente { get; set; }
        public string Comentarios { get; set; }
        public MailAddress CorreoDesde { get; set; }
        public string DatosRegistrales { get; set; }
        public string Delegacion { get; set; }
        public DateTime Fecha { get; set; }
        public decimal ImporteTotal { get; set; }
        public string Nif { get; set; }
        public string NumeroFactura { get; set; }
        public string Ruta { get; set; }
        public string Serie { get; set; }
        public string UrlLogo { get; set; }
        /// <summary>
        /// Verifactu #35: QR tributario en base64 (PNG que devuelve Verifacti al registrar la
        /// factura). Solo viene relleno si la factura tiene QR persistido Y la impresión está
        /// activada (Verifacti:MostrarQrEnPdf); si es null el PDF no cambia.
        /// </summary>
        public string VerifactuQrBase64 { get; set; }
        /// <summary>
        /// NestoAPI#522: la factura aún no está registrada en Verifactu (caída del proveedor o de la
        /// conexión) y el documento sale como JUSTIFICANTE PROVISIONAL, no como factura: cabecera
        /// «DOCUMENTO PROVISIONAL», aviso destacado y nota al pie con cómo obtener la factura. Solo
        /// se activa con Verifactu:JustificanteProvisionalDesde configurado (apagado en sombra).
        /// </summary>
        public bool EsDocumentoProvisional { get; set; }
        public bool UsaFormatoTicket { get; set; }
        public bool MostrarImagenes { get; set; }
        public string SuPedido { get; set; }
        public string TipoDocumento { get; set; }
        // NestoAPI#243: descuento por pronto pago (financiero) del documento, como fracción (0,03 = 3 %).
        // Si es > 0, el PDF QuestPDF muestra el comercial en las líneas y el pronto pago en el pie.
        public decimal DescuentoPP { get; set; }
        public List<DireccionFactura> Direcciones { get; set; }
        public List<LineaFactura> Lineas { get; set; }
        public List<NotaFactura> NotasAlPie { get; set; }
        public List<TotalFactura> Totales { get; set; }
        /// <summary>
        /// Suplidos (23/12/26): las líneas con tipo de IVA «SUP» sin IVA, que el PDF pinta en un bloque aparte de las bases. No van
        /// en <see cref="Totales"/>; sí en <see cref="ImporteTotal"/>. Null si la factura no tiene ninguno (el PDF sale como siempre).
        /// </summary>
        public List<SuplidoFactura> Suplidos { get; set; }
        /// <summary>Lo que suman <see cref="Suplidos"/> (0 sin suplidos).</summary>
        public decimal TotalSuplidos { get; set; }
        public List<VencimientoFactura> Vencimientos { get; set; }
        public List<VendedorFactura> Vendedores { get; set; }
        /// <summary>
        /// NestoAPI#758: los datos propios de una nota de entrega o de recogida (título, Code128 NE/NR, número de nota, bultos y
        /// teléfonos). Solo lo rellena ServicioDocumentoNotaEntrega; con él, el PDF QuestPDF sale con el formato de la nota.
        /// </summary>
        public DatosNotaEntregaFactura NotaEntrega { get; set; }

    }

    /// <summary>Suplidos (23/12/26): un importe pagado en nombre y por cuenta del cliente, fuera de la base imponible y sin IVA.</summary>
    public class SuplidoFactura
    {
        public string Descripcion { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>NestoAPI#758: lo que la nota de entrega añade al documento del pedido.</summary>
    public class DatosNotaEntregaFactura
    {
        /// <summary>«Entrega» o «Recogida».</summary>
        public string Tipo { get; set; }
        /// <summary>«NOTA DE ENTREGA» o «NOTA DE RECOGIDA».</summary>
        public string Titulo { get; set; }
        /// <summary>«NE{pedido}» o «NR{pedido}», en Code128.</summary>
        public string CodigoBarras { get; set; }
        /// <summary>NotasEntrega.Numero (null si la nota aún no se ha procesado).</summary>
        public int? NumeroNota { get; set; }
        /// <summary>Recogida: los de la nota. Entrega: los de su envío del packing (null si aún no tiene).</summary>
        public short? Bultos { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
    }
}
