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

        /// <summary>
        /// Pago de un efecto ya liquidado, corte A6 (Carlos 11/12/26): el nº de orden (ExtractoCliente.Nº Orden) de un recibo YA LIQUIDADO
        /// (girado en remesa) que el cliente paga porque sabe que vendrá devuelto. Opcional y aditivo. Con él, el cobro NO va a cuenta:
        /// se reserva a ese recibo con el mismo núcleo que Cajas (POST api/Cobros/EfectoLiquidado) y, si cuando paga ya ha llegado la
        /// devolución, se liquida con el impagado y sus gastos. No se combina con Efectos ni ExtractoClienteId (400).
        /// </summary>
        public int? EfectoLiquidado { get; set; }

        /// <summary>
        /// Carlos 11/12/26, aditivo y solo con <see cref="EfectoLiquidado"/>: confirma un importe por encima del recibo más los gastos previstos
        /// de la devolución. Sin él (false), ese caso da 409 COBRO_IMPORTE_NO_CUADRA con details.puedeConfirmar = true y el desglose
        /// (importeRecibo, gastosPrevistos, importe, maximo); se repite el POST con Confirmar = true. El mismo nombre que el núcleo de Cajas
        /// (POST api/Cobros/EfectoLiquidado). Por debajo del recibo no es confirmable. En los demás enlaces no hace nada.
        /// </summary>
        public bool Confirmar { get; set; }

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
