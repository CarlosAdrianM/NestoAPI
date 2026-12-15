namespace NestoAPI.Models.PedidosVenta
{
    /// <summary>
    /// Sugerencia 396 de Novedades: lo que necesita el cliente para pagar por transferencia un pedido
    /// prepago. GET api/PedidosVenta/{empresa}/{numero}/DatosTransferencia.
    /// </summary>
    public class DatosTransferenciaPedidoDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>Nº de cliente sin espacios.</summary>
        public string Cliente { get; set; }
        /// <summary>IBAN formateado de la empresa (si hay varias cuentas, «ES.. o ES..»). Null si no hay.</summary>
        public string Iban { get; set; }
        /// <summary>Beneficiario de la transferencia (Empresas.Nombre).</summary>
        public string Titular { get; set; }
        /// <summary>«Cliente 29606 - Pedido 927160».</summary>
        public string Concepto { get; set; }
        /// <summary>
        /// Lo que hay que pagar ya: el total del pedido con IVA (el mismo que enseña Nesto) o, con plazos con entrada, solo la entrada
        /// (sugerencia 1686; ver <see cref="TieneEntrada"/>). No descuenta los prepagos ya hechos.
        /// </summary>
        public decimal Importe { get; set; }
        /// <summary>Sugerencia 1686: true = <see cref="Importe"/> es la entrada (plazos con entrada o efectos a mano), no el total.</summary>
        public bool TieneEntrada { get; set; }
        /// <summary>Sugerencia 1686: el total del pedido con IVA, haya entrada o no.</summary>
        public decimal ImporteTotal { get; set; }
        /// <summary>Los datos listos para pegar en un correo o un WhatsApp, una línea por dato.</summary>
        public string Texto { get; set; }
    }
}
