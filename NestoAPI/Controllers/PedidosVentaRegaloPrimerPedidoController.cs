using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#912 (Carlos 03/12/26): el regalo de bienvenida del primer pedido de cada cliente. Es una PROPUESTA: Nesto (plantilla de
    /// venta y pedido nuevo) y NestoApp (plantilla) la leen de aquí y pintan la línea; el vendedor la ve y puede quitarla (y si la quita, no
    /// vuelve sola en ese pedido: eso lo lleva el cliente, que pregunta una vez). La API NO la añade al guardar, ni en la tienda online, la
    /// app de clientes o Amazon. Aparte de PedidosVentaController para no engordarlo.
    /// </summary>
    [Authorize]
    [Infraestructure.Seguridad.CerradoAClientesTienda]
    [RoutePrefix("api/PedidosVenta")]
    public class PedidosVentaRegaloPrimerPedidoController : ApiController
    {
        private readonly Func<IServicioPrecios> servicioPrecios;

        public PedidosVentaRegaloPrimerPedidoController() : this(null)
        {
        }

        internal PedidosVentaRegaloPrimerPedidoController(Func<IServicioPrecios> servicioPrecios)
        {
            this.servicioPrecios = servicioPrecios ?? (() => GestorPrecios.servicio);
        }

        /// <summary>
        /// GET api/PedidosVenta/RegaloPrimerPedido?empresa=1&amp;cliente=15191&amp;contacto=0&amp;almacen=ALG&amp;pedido=0 (solo lectura).
        /// 200 con la línea que proponer (<see cref="RegaloPrimerPedidoDTO"/>) o 204 si no aplica: función apagada (parámetro
        /// «PedidoVenta.ProductoBienvenida» vacío), producto nulo o no vendible, sin stock para regalar una unidad en <c>almacen</c> (Carlos
        /// 03/12/26: «como si no existiera»), o el cliente ya tiene alguna línea de producto que no es presupuesto (con cualquier contacto o en
        /// sus fichas equivalentes). <c>contacto</c> no cambia nada (cuenta el cliente entero); <c>almacen</c>: el del pedido (sin él, el stock de
        /// todas las sedes); <c>pedido</c> (opcional) al modificar un pedido ya guardado: cuentan solo los anteriores a él.
        /// </summary>
        [HttpGet]
        [Route("RegaloPrimerPedido")]
        [ResponseType(typeof(RegaloPrimerPedidoDTO))]
        public IHttpActionResult GetRegaloPrimerPedido(string empresa, string cliente, string contacto = null, string almacen = null, int pedido = 0)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Indique el cliente.");
            }
            RegaloPrimerPedidoDTO regalo = ServicioRegaloPrimerPedido.Consultar(empresa, cliente, pedido, almacen, servicioPrecios());
            return regalo == null ? (IHttpActionResult)StatusCode(System.Net.HttpStatusCode.NoContent) : Ok(regalo);
        }
    }
}
