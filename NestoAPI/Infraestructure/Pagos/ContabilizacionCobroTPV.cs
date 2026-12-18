using System.Globalization;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>Carlos 02/12/26: dónde ha quedado apuntado el dinero de un cobro autorizado.</summary>
    public enum DondeContabilizadoCobro
    {
        /// <summary>No había dinero que apuntar (alta de tarjeta) o lo apunta otro proceso (carrito sin pedido todavía).</summary>
        NoAplica,
        /// <summary>No se ha apuntado nada (cobro sin cliente o sin la cuenta de banco de la tarjeta en los parámetros).</summary>
        SinContabilizar,
        /// <summary>En el extracto del cliente, como cobro a cuenta (ContabilizarCobro sin efectos que liquidar).</summary>
        ExtractoACuenta,
        /// <summary>En el extracto del cliente, liquidando efectos (los del enlace o los de la factura del pedido, #824).</summary>
        ExtractoLiquidandoEfectos,
        /// <summary>Como prepago de un pedido (el de la app, #436, o el del enlace de un pedido sin facturar, #849).</summary>
        PrepagoPedido,
        /// <summary>A6 (11/12/26): en el extracto del cliente, reservado a un recibo ya liquidado (dbo.CobrosReservados).</summary>
        ReservadoEfecto,
        /// <summary>
        /// NestoAPI#937 (18/12/26): en el extracto del cliente, como saldo a favor libre: pagaba un efecto ya liquidado que no es un recibo
        /// girado (nada que esperar), así que no se reserva.
        /// </summary>
        SaldoAFavorEfectoLiquidado
    }

    /// <summary>
    /// Carlos 02/12/26: lo que el propio proceso del cobro sabe de cómo lo ha contabilizado (sin consultas nuevas). Lo devuelve
    /// <see cref="ServicioPagos.AplicarCobroSegunDestino"/>, lo usan la notificación de Redsys y, si algún día se decide, el reintento.
    /// </summary>
    public class ResultadoContabilizacionCobro
    {
        public DondeContabilizadoCobro Donde { get; set; } = DondeContabilizadoCobro.NoAplica;
        /// <summary>El pedido a cuyo prepago ha ido (con <see cref="DondeContabilizadoCobro.PrepagoPedido"/>).</summary>
        public int? PedidoPrepago { get; set; }
        /// <summary>El pedido relacionado con el enlace (el guardado, PedidoRelacionado, o el del concepto en los enlaces antiguos), si se conoce.</summary>
        public int? PedidoRelacionado { get; set; }
        /// <summary>
        /// A6: el recibo («NV2619417/1») al que ha quedado reservado (con <see cref="DondeContabilizadoCobro.ReservadoEfecto"/>) o el efecto
        /// que pagaba (con <see cref="DondeContabilizadoCobro.SaldoAFavorEfectoLiquidado"/>).
        /// </summary>
        public string EfectoReservado { get; set; }
        /// <summary>A6: el recibo ya se había devuelto al cobrar: se liquida con el impagado y sus gastos (Hangfire).</summary>
        public bool EfectoYaDevuelto { get; set; }
    }

    /// <summary>
    /// Carlos 02/12/26 («sería bueno indicar si la contabilización ha sido en el extracto del cliente o como prepago del pedido»): LA REGLA
    /// (pura) del texto de la fila «Contabilizado» del correo interno «Cobro NestoPago realizado» que recibe Administración.
    /// </summary>
    public static class ReglaTextoContabilizacionCobro
    {
        public const string EXTRACTO_A_CUENTA = "En el extracto del cliente, como cobro a cuenta";
        public const string EXTRACTO_LIQUIDANDO = "En el extracto del cliente, liquidando los efectos cobrados";
        public const string PREPAGO_PEDIDO = "Como prepago del pedido";
        public const string RESERVADO_EFECTO = "En el extracto del cliente, reservado al recibo";
        public const string SALDO_A_FAVOR_EFECTO = "En el extracto del cliente, como saldo a favor libre";
        public const string REINTENTO_PROGRAMADO = "Todavía sin contabilizar: se reintentará automáticamente (a los 5, 15 y 60 minutos)";
        public const string REVISAR_A_MANO = "Sin contabilizar: revíselo a mano";

        /// <param name="resultado">Lo que ha hecho la contabilización (null si ha fallado o no se sabe).</param>
        /// <param name="haFallado">La contabilización ha lanzado una excepción.</param>
        /// <param name="reintentoProgramado">Tras el fallo, ha quedado programado el reintento por Hangfire.</param>
        /// <returns>El texto de la fila, o null si no hay nada que decir (no había dinero que apuntar).</returns>
        public static string Texto(ResultadoContabilizacionCobro resultado, bool haFallado, bool reintentoProgramado)
        {
            if (haFallado)
            {
                return reintentoProgramado ? REINTENTO_PROGRAMADO : REVISAR_A_MANO;
            }
            if (resultado == null)
            {
                return REVISAR_A_MANO;
            }
            switch (resultado.Donde)
            {
                case DondeContabilizadoCobro.PrepagoPedido:
                    return resultado.PedidoPrepago.HasValue
                        ? $"{PREPAGO_PEDIDO} {resultado.PedidoPrepago.Value.ToString(CultureInfo.InvariantCulture)}"
                        : REVISAR_A_MANO;
                case DondeContabilizadoCobro.ExtractoACuenta:
                    return resultado.PedidoRelacionado.HasValue && resultado.PedidoRelacionado.Value > 0
                        ? $"{EXTRACTO_A_CUENTA} (a cuenta del pedido {resultado.PedidoRelacionado.Value.ToString(CultureInfo.InvariantCulture)})"
                        : EXTRACTO_A_CUENTA;
                case DondeContabilizadoCobro.ExtractoLiquidandoEfectos:
                    return EXTRACTO_LIQUIDANDO;
                case DondeContabilizadoCobro.ReservadoEfecto:
                    return resultado.EfectoYaDevuelto
                        ? $"{RESERVADO_EFECTO} {resultado.EfectoReservado}, que ya se había devuelto: se liquida con el impagado y sus gastos"
                        : $"{RESERVADO_EFECTO} {resultado.EfectoReservado} (ya liquidado; se liquidará cuando llegue su devolución)";
                case DondeContabilizadoCobro.SaldoAFavorEfectoLiquidado:
                    return $"{SALDO_A_FAVOR_EFECTO} (pagaba el {resultado.EfectoReservado}, que ya estaba liquidado y no es un recibo que pueda venir devuelto: no se reserva)";
                case DondeContabilizadoCobro.SinContabilizar:
                    return REVISAR_A_MANO;
                default:
                    return null;
            }
        }
    }
}
