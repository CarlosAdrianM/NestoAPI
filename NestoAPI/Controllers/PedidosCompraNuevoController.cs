using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Nesto#661 (épica Nesto#660, Carlos 17/12/26): un pedido de compra nuevo, en blanco, con la forma y los plazos de pago, el IVA y el primer
    /// vencimiento del proveedor como los pone prdCrearPedidoCmpAuto. No graba nada: se guarda por el POST de siempre (api/PedidosCompra) cuando
    /// tiene alguna línea. Los mismos que pueden crear pedidos de compra hoy: cualquier empleado identificado; los clientes de la tienda, 403.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PedidosCompraNuevoController : ApiController
    {
        /// <summary>Null = el de verdad, con su contexto (los tests ponen uno sin BD).</summary>
        internal Func<ServicioPedidoCompraNuevo> CrearServicio { get; set; }

        /// <summary>Para los tests: la fecha del pedido (null = hoy).</summary>
        internal Func<DateTime> Hoy { get; set; }

        // GET api/PedidosCompra/1/Nuevo?proveedor=1252&contacto=0
        /// <summary>
        /// El pedido en blanco (Id 0, sin líneas) del proveedor. <c>contacto</c> opcional: sin él, el principal. 400 sin proveedor; 404
        /// PROVEEDOR_NO_EXISTE; 409 PROVEEDOR_SIN_CONDICIONES_PAGO (no tiene fila en CondPagoProveedores con importe mínimo 0: no se inventan
        /// plazos) y PRIMER_VENCIMIENTO_NO_CALCULADO, por el filtro global { error: { code, message, details } }.
        /// <c>fecha</c> opcional (Nesto#660): la de la factura del proveedor, para que el primer vencimiento se cuente desde ella; sin ella, hoy.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/Nuevo")]
        [ResponseType(typeof(PedidoCompraDTO))]
        public async Task<IHttpActionResult> GetNuevo(string empresa, string proveedor = null, string contacto = null, DateTime? fecha = null)
        {
            DateTime fechaPedido = fecha?.Date ?? (Hoy ?? (() => DateTime.Today))();
            if (CrearServicio != null)
            {
                return Ok(await CrearServicio().Preparar(empresa, proveedor, contacto, fechaPedido).ConfigureAwait(false));
            }
            using (var db = new NVEntities())
            {
                var servicio = new ServicioPedidoCompraNuevo(new LectorPedidoCompraNuevoSql(db));
                return Ok(await servicio.Preparar(empresa, proveedor, contacto, fechaPedido).ConfigureAwait(false));
            }
        }
    }
}
