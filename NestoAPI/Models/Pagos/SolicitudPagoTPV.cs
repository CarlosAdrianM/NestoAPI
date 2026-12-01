using System.Collections.Generic;

namespace NestoAPI.Models.Pagos
{
    public class SolicitudPagoTPV
    {
        public string Empresa { get; set; } = Constantes.Empresas.EMPRESA_POR_DEFECTO;
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public decimal Importe { get; set; }
        public string Descripcion { get; set; }
        public string Correo { get; set; }
        public string UrlOk { get; set; }
        public string UrlKo { get; set; }
        /// <summary>
        /// NestoAPI#165: selector de método de pago para Redsys.
        /// "C" = solo tarjeta, "z" = solo Bizum, "xpay" = solo Apple Pay, "google" = solo
        /// Google Pay (#728), null = todos los métodos habilitados. Ver MetodosPagoRedsys.
        /// </summary>
        public string MetodoPago { get; set; }
        public List<EfectoAPagar> Efectos { get; set; }

        /// <summary>
        /// NestoAPI#436: numero del pedido que se esta cobrando (pedidos de la app). Cuando viene,
        /// el cobro NO se contabiliza como el enlace de pago: al confirmar Redsys entra como
        /// Prepago del pedido y se aplica al facturarlo.
        /// Lo pone el servidor a partir del pedido que acaba de crear, nunca el cliente: si no,
        /// podria pagar 1 EUR por un pedido de 100.
        /// </summary>
        public int? Pedido { get; set; }

        /// <summary>
        /// NestoAPI#849 (01/12/26): el pedido que paga un ENLACE de pago (TPV virtual), de la empresa de la solicitud. A diferencia de
        /// <see cref="Pedido"/>, NO convierte el enlace en un cobro de la app: sigue siendo un enlace (correo previo, reintentos…) y solo
        /// se guarda en PagosTPV.EmpresaPedido/Pedido, si el pedido existe y es del mismo cliente (si no, se ignora y la respuesta lo
        /// avisa). Opcional: sin él, el pedido se saca del concepto («Pago pedido N de Nueva Visión»), como siempre. Con él, el concepto
        /// puede ser libre («Pago Nueva Visión»).
        /// </summary>
        public int? PedidoRelacionado { get; set; }

        /// <summary>
        /// NestoAPI#178 (plan B): la tarjeta guardada con la que se pagará por redirección. La
        /// pone el servidor tras comprobar que es del cliente; NUNCA viene del cuerpo de la
        /// petición (JsonIgnore), para que nadie pueda pagar con la referencia de otro.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public TarjetaCliente TarjetaGuardada { get; set; }

        /// <summary>
        /// TNV#68: es el cobro de un CARRITO, o sea, de un pedido que todavia no existe. Se
        /// comporta como el de un pedido de la app (ni contabiliza contra el extracto, ni manda
        /// correo de enlace de pago, ni genera reintentos), con la unica diferencia de que no
        /// lleva Documento: se lo pone el pedido al crearse, y solo si el banco autoriza.
        ///
        /// <para>Lo pone el servidor con el importe que ha calculado el, igual que
        /// <see cref="Pedido"/>: si lo dijera el cliente, podria pagar 1 EUR por un carrito
        /// de 100.</para>
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool EsCarritoApp { get; set; }

        // Campos legacy para compatibilidad con pago individual sin Efectos
        public int? ExtractoClienteId { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public string Vendedor { get; set; }
        public string FormaVenta { get; set; }
        public string Delegacion { get; set; }
        public string TipoApunte { get; set; }
    }
}
