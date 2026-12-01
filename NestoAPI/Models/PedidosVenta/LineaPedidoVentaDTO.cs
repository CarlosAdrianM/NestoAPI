using NestoAPI.Models.PedidosBase;
using Newtonsoft.Json;
using System;

namespace NestoAPI.Models.PedidosVenta
{
    public class LineaPedidoVentaDTO : LineaPedidoBase
    {
        [JsonIgnore]
        public PedidoVentaDTO Pedido { get; set; }
        public int id { get; set; }
        public string almacen { get; set; }
        public string delegacion { get; set; }
        public short estado { get; set; }

        // Issue #299: estado del PRODUCTO (Productos.Estado / LinPedidoVta.EstadoProducto), distinto
        // del estado de la LÍNEA de venta (propiedad `estado`: -1 pendiente, 1 en curso...). Lo usa
        // GestorPortes para la regla de "sobre pedido" (#211). El servidor lo rellena en el GET y lo
        // recalcula en PUT/POST (RellenarEstadoProducto); si viene null se trata como no sobre pedido.
        public short? EstadoProducto { get; set; }
        public System.DateTime fechaEntrega { get; set; }
        public string formaVenta { get; set; }
        public string GrupoProducto { get; set; }
        public string iva { get; set; }
        public Nullable<int> oferta { get; set; }
        public int picking { get; set; }
        /// <summary>NestoAPI#542: unidades de la línea que NO se entregan con el albarán aunque se facturen
        /// (LinPedidoVta.Recoger). Solo lectura: lo escribe el picking (modo de facturación 3) o el Nesto viejo.</summary>
        public int recoger { get; set; }
        /// <summary>NestoAPI#542: la línea ya se facturó y lo que queda es entregarla (LinPedidoVta.YaFacturado).
        /// Solo lectura: lo escribe prdCrearAlbaránVta.</summary>
        public bool yaFacturado { get; set; }
        public string SubgrupoProducto { get; set; }
        public string texto { get; set; }
        public Nullable<byte> tipoLinea { get; set; }
        public string usuario { get; set; }
        public bool vistoBueno { get; set; }
        public decimal precioTarifa { get; set; }
        public int? Albaran { get; set; }
        public string Factura { get; set; }

        // Carlos 09/12/25: Issue #253/#52 - Indica si el producto es ficticio (cuenta contable, etc.)
        // Se usa para determinar si se puede cambiar el almacén de la línea
        public bool EsFicticio { get; set; }

        // Issue #279: regalo del sistema Ganavisiones, CONFIRMADO contra la tabla Ganavision al leer
        // el pedido (no la heurística de texto '(BONIFICADO)', que se trunca a 50 caracteres). Permite
        // a los clientes (Nesto#397) reconstruir en la plantilla qué líneas a 0€ son Ganavisiones y
        // cuáles MMP/regalos por importe. Solo se rellena en el GET; en escrituras se ignora (derivado).
        public bool EsBonificadoGanavisiones { get; set; }

        /// <summary>
        /// NestoAPI#593 (TNV): la línea es la del cheque regalo (la marca ReglasCanjeChequeRegalo.Normalizar). No va en el
        /// JSON: es derivada. La usa GestorPortes para que el cheque no baje la base de los portes ni del envío gratis.
        /// </summary>
        [JsonIgnore]
        public bool EsChequeRegalo { get; set; }

        /// <summary>
        /// NestoAPI#613: para aplicar un cupón de evento, la línea lleva su código (EV-2610-7K3Q); el producto, la cantidad (−1), el
        /// precio y el texto los pone el servidor. Al modificar el pedido no hace falta volver a mandarlo: el servidor sabe qué
        /// cupón tiene. Solo en escrituras.
        /// </summary>
        public string CodigoCupon { get; set; }

        /// <summary>
        /// NestoAPI#691 (Nesto#543): en una línea de curso vendida desde la plantilla, el evento al que se apunta la clienta. La API
        /// fija el precio con el importe de <see cref="ModalidadEvento"/> en ese evento, la saca a un pedido aparte (serie CV,
        /// prepago) y crea la inscripción. Null en el resto de líneas.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? EventoId { get; set; }

        /// <summary>NestoAPI#691: «Reembolsable», «NoReembolsable» o «Gratuita» (la que elige el vendedor). Null en el resto.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ModalidadEvento { get; set; }

        /// <summary>NestoAPI#613: la línea es la de un cupón (la marca ReglasCupon.Normalizar). Derivada: no va en el JSON.</summary>
        [JsonIgnore]
        public bool EsCupon { get; set; }

        /// <summary>
        /// Incidencia 1537 (Carlos 01/12/26): el cupón de esta línea SÍ reduce la base de los portes (Cupones.ReduceBasePortes; por
        /// defecto no). Lo pone el servidor al normalizar la línea del cupón (<c>ServicioCanjeCupones.NormalizarLineas</c>). Derivada:
        /// no va en el JSON. Decide <see cref="Infraestructure.PedidosVenta.ReglaBasePortes"/>.
        /// </summary>
        [JsonIgnore]
        public bool CuponReduceBasePortes { get; set; }

        // Carlos 23/10/25: para controlar en modificaciones qué líneas son nuevas o tienen cantidad modificada
        [JsonIgnore]
        public int? CantidadAnterior { get; set; }
        [JsonIgnore]
        public string ProductoAnterior { get; set; }
        [JsonIgnore]
        public bool EsLineaNueva => id == 0;

        /// <summary>
        /// NestoAPI#889: una línea NUEVA (id 0) copia de esta (mismo producto, texto, almacén, fecha de entrega, IVA…) para partirla;
        /// sin picking, albarán, factura ni lo que traía de antes.
        /// </summary>
        public LineaPedidoVentaDTO CopiaParaPartir()
        {
            var copia = (LineaPedidoVentaDTO)MemberwiseClone();
            copia.id = 0;
            copia.picking = 0;
            copia.Albaran = null;
            copia.Factura = null;
            copia.yaFacturado = false;
            copia.CantidadAnterior = null;
            copia.ProductoAnterior = null;
            copia.NoRevalidarDescuento = false;
            copia.SituacionGuardada = null;
            return copia;
        }
        /// <summary>
        /// Pedido 929421 (27/11/26): cómo está la línea en la BD tras guardar la modificación (estado, albarán y factura con sus
        /// fechas), para que el correo diga si ya está entregada o facturada sin fiarse de lo que mandó el cliente. Solo la rellena
        /// el PUT; null = se usa lo del DTO (estado, Albaran, Factura). No va en el JSON.
        /// </summary>
        [JsonIgnore]
        public Infraestructure.PedidosVenta.SituacionGuardadaLinea SituacionGuardada { get; set; }

        [JsonIgnore]
        public bool CambioProducto => !EsLineaNueva && ProductoAnterior != null && ProductoAnterior.Trim() != Producto?.Trim();

        // NestoAPI#528: la línea pasa de presupuesto a pedido. Aunque ya estuviera guardada, su stock
        // no estaba reservado (un presupuesto no cuenta como pendiente de entregar): sus unidades son
        // nuevas a efectos de regalos y Ganavisiones. Lo marca el PUT al aceptar el presupuesto.
        [JsonIgnore]
        public bool VieneDePresupuesto { get; set; }

        // Issue #237: una línea preexistente que NO se toca (misma cantidad y precio que en BD) y que
        // no pertenece a una oferta no debe re-validar su descuento al modificar/unir el pedido: una
        // subida de tarifa posterior la bloquearía sin haberla tocado. Lo marca el controller; el
        // validador de descuentos omite el producto solo si TODAS sus líneas están marcadas.
        [JsonIgnore]
        public bool NoRevalidarDescuento { get; set; }

        /// <summary>
        /// Issue #237: la línea es preexistente, no se ha tocado (misma cantidad y precio que en BD) y
        /// no pertenece a una oferta. En ese caso su descuento no debe re-validarse (era correcto al
        /// crearse; una subida de tarifa posterior no debe bloquearla). Si cambia cantidad/precio, es
        /// nueva, o tiene oferta, devuelve false → se valida con normalidad.
        /// </summary>
        public bool EsIntactaParaDescuento(int cantidadBD, decimal precioBD)
            => !EsLineaNueva && oferta == null && Cantidad == cantidadBD && PrecioUnitario == precioBD;

        public override decimal SumaDescuentos
        {
            get
            {
                decimal descuentoPP = Pedido == null ? 0 : Pedido.DescuentoPP;
                return AplicarDescuento ? 1 - ((1 - DescuentoEntidad) * (1 - DescuentoProducto) * (1 - DescuentoLinea) * (1 - descuentoPP)) : 1 - ((1 - DescuentoLinea) * (1 - descuentoPP));
            }
        }

        /// <summary>
        /// Suma de los descuentos de línea SIN el descuento pronto pago.
        /// Se usa para mostrar en el correo de pedidos, donde el PP se muestra aparte.
        /// </summary>
        public decimal SumaDescuentosSinPP => AplicarDescuento
            ? 1 - ((1 - DescuentoEntidad) * (1 - DescuentoProducto) * (1 - DescuentoLinea))
            : DescuentoLinea;
    }

}