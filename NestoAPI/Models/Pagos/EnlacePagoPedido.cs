using System;

namespace NestoAPI.Models.Pagos
{
    /// <summary>
    /// NestoAPI#679: un enlace de pago (PagosTPV de tipo TPV virtual) de un pedido. El enlace no guarda el pedido en
    /// ninguna columna: se sabe por el concepto («Pago pedido 928521 de Nueva Visión» desde Nesto, «Pedido 928521» desde
    /// NestoApp). Ver <see cref="Infraestructure.Pagos.EnlacesPagoPedido"/>.
    /// </summary>
    public class EnlacePagoPedido
    {
        public int Id { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Uno de <see cref="Constantes.EstadosPagoTPV"/> (aquí solo llegan Pendiente y Autorizado).</summary>
        public string Estado { get; set; }
        public DateTime FechaCreacion { get; set; }
        public DateTime? FechaActualizacion { get; set; }
        public string Usuario { get; set; }
        /// <summary>NestoAPI#734: el concepto del enlace («Pago pedido 928521 de Nueva Visión»), para que Administración sepa de qué es.</summary>
        public string Descripcion { get; set; }
        /// <summary>
        /// NestoAPI#824 (929852, 05/11/26): el pedido del enlace (por el concepto). La propuesta de envío también mira los enlaces de
        /// los OTROS pedidos del mismo cliente y contacto (su mercancía puede ir «con este pedido»), y el aviso dice de cuál es cada uno.
        /// </summary>
        public int? Pedido { get; set; }
        /// <summary>
        /// 09/11/26 (930167): el pedido del enlace ya está facturado entero y sus facturas no deben nada (se cobró por reembolso u
        /// otro lado). Lo pone <c>LectorEnlacesPagoPedido.LeerDeOtrosPedidosDelCliente</c>; un enlace así no cuenta como pendiente
        /// (<c>EnlacesPagoPedido.PendientesDelPedidoYDelCliente</c>).
        /// </summary>
        public bool PedidoPagado { get; set; }
    }

    /// <summary>NestoAPI#679: un aviso al crear un enlace de pago (no bloquea: el enlace ya está creado).</summary>
    public class AvisoEnlacePago
    {
        /// <summary>Uno de <see cref="CodigosAvisoEnlacePago"/>.</summary>
        public string Codigo { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>NestoAPI#679: los códigos de <see cref="AvisoEnlacePago"/>.</summary>
    public static class CodigosAvisoEnlacePago
    {
        /// <summary>El pedido va contra reembolso y aún no ha salido: se recomienda pasarlo a tarjeta prepago.</summary>
        public const string PEDIDO_CONTRA_REEMBOLSO = "PedidoContraReembolso";
        /// <summary>El pedido ya va en camino con un reembolso: si paga por enlace, la agencia intentará cobrarle otra vez.</summary>
        public const string ENVIO_EN_CAMINO_CON_REEMBOLSO = "EnvioEnCaminoConReembolso";
        /// <summary>NestoAPI#849: el PedidoRelacionado de la solicitud no se ha guardado (no existe o es de otro cliente).</summary>
        public const string PEDIDO_NO_GUARDADO = "PedidoNoGuardado";
    }
}
