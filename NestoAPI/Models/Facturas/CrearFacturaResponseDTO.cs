using System.Collections.Generic;

namespace NestoAPI.Models.Facturas
{
    /// <summary>
    /// DTO de respuesta para la creación de facturas
    /// Incluye el número de factura y la empresa donde se facturó
    /// (que puede ser diferente a la empresa original si hubo traspaso)
    /// </summary>
    public class CrearFacturaResponseDTO
    {
        /// <summary>
        /// Número de la factura creada
        /// </summary>
        public string NumeroFactura { get; set; }

        /// <summary>
        /// Empresa donde se facturó el pedido
        /// Puede ser diferente a la empresa original si hubo traspaso a empresa espejo
        /// </summary>
        public string Empresa { get; set; }

        /// <summary>
        /// Número del pedido facturado
        /// </summary>
        public int NumeroPedido { get; set; }

        /// <summary>
        /// NestoAPI#327: avisos operativos de la facturación (p. ej. NIF no registrado en la
        /// AEAT durante el periodo de gracia hasta el 01/12/2026). La factura SE HA creado;
        /// el cliente debe mostrarlos a quien factura.
        /// </summary>
        public List<string> Avisos { get; set; } = new List<string>();

        /// <summary>
        /// NestoAPI#806: la factura en papel («Factura física»… en los comentarios o en el de picking), con la misma regla que
        /// Facturar rutas (copias y bandeja). Solo la rellena «Crear factura» del detalle del pedido (api/Facturas/CrearFactura);
        /// null = no lleva papel. Con el interruptor Facturacion:ImprimirDocumentosEnServidor ya va impresa (ImpresoEnServidor).
        /// </summary>
        public DocumentoParaImprimir DatosImpresion { get; set; }

        /// <summary>
        /// NestoAPI#838: las cartas en papel de los cheques regalo que ha generado esta factura (una por cheque; vacía si no
        /// generó ninguno). Las imprime el servidor después de la factura, con el mismo interruptor y la misma impresora.
        /// </summary>
        public List<CartaChequeRegaloDTO> CartasChequeRegalo { get; set; } = new List<CartaChequeRegaloDTO>();

        /// <summary>
        /// Carlos 01/12/26 (Ley 3/2004): si la factura vence a más de 60 días de la entrega más antigua, el bloque del plazo legal
        /// (Calculable, Supera, Dias, DiasDeExceso, AlbaranMasAntiguo, FechaEntregaMasAntigua, UltimoVencimiento, Vencimientos, FormaPago,
        /// PlazosPago, Texto); null si no supera o no se ha comprobado. El texto va también en <see cref="Avisos"/>.
        /// </summary>
        public Infraestructure.Facturas.PlazoLegalPago PlazoLegal { get; set; }

        /// <summary>
        /// Carlos 15/12/26 (aditivo): la factura se ha hecho al contado porque lo que le quedaba por facturar al pedido «Por entregas» no
        /// llegaba al mínimo que la ficha exige para sus plazos partidos, y estaba aceptado (Pedido, PlazosPedido, PlazosFactura,
        /// ImporteMinimo, ImporteQueQuedaba, AceptadoPor, AceptadoEl, Texto). Null si la factura sale con los plazos del pedido. El texto va
        /// también en <see cref="Avisos"/>.
        /// </summary>
        public Infraestructure.Facturas.RestoAlContado.RestoAlContadoFactura RestoAlContado { get; set; }

        /// <summary>
        /// Carlos 15/12/26: los avisos del resto al contado (también en <see cref="Avisos"/>), para los procesos que no enseñan los avisos de
        /// cada factura (el fin de mes). Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal List<string> AvisosRestoAlContado { get; } = new List<string>();
    }
}
