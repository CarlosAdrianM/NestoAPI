using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Picking.Tandas;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Picking «solo online», por tandas y «Sale hoy (urgente)» (30/12/26). Ver docs/claude/pedidos-venta.md.</summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PickingTandasController : ApiController
    {
        public const string SIN_PERMISO = "Solo Almacén puede marcar un pedido como «Sale hoy (urgente)». Pídaselo a ellos.";

        /// <summary>Sustituible en los tests.</summary>
        internal Func<ServicioPickingTandas> CrearServicio { get; set; } = () => new ServicioPickingTandas();

        /// <summary>
        /// GET api/Picking/SoloOnline: los pedidos de tienda online y Amazon, sin tope y con el horizonte del picking interactivo (antes del corte,
        /// hoy; después, el siguiente laborable). Funciona con el interruptor encendido o apagado.
        /// </summary>
        [HttpGet]
        [Route("api/Picking/SoloOnline")]
        [ResponseType(typeof(List<PedidoPicking>))]
        public async Task<IHttpActionResult> GetSoloOnline()
        {
            string usuario = User?.Identity?.Name;
            return Ok(await Task.Run(() => CrearServicio().SoloOnline(usuario)));
        }

        /// <summary>GET api/Picking/SiguienteTanda: saca la siguiente tanda de la lista de hoy. Sin nada pendiente, 200 con la lista vacía y su texto.</summary>
        [HttpGet]
        [Route("api/Picking/SiguienteTanda")]
        [ResponseType(typeof(ResultadoSiguienteTandaDTO))]
        public async Task<IHttpActionResult> GetSiguienteTanda()
        {
            if (!PickingTandas.Activo(DateTime.Today))
            {
                return Ok(new ResultadoSiguienteTandaDTO { Texto = ServicioPickingTandas.NADA_PENDIENTE });
            }
            string usuario = User?.Identity?.Name;
            return Ok(await Task.Run(() => CrearServicio().SiguienteTanda(usuario)));
        }

        /// <summary>
        /// GET api/Picking/ListaDia: cómo va la lista de hoy y qué ofrecer por defecto. No saca nada; si ya ha pasado el corte y el job de las 11 no la
        /// hizo, la hace.
        /// </summary>
        [HttpGet]
        [Route("api/Picking/ListaDia")]
        [ResponseType(typeof(ListaDiaPickingDTO))]
        public async Task<IHttpActionResult> GetListaDia()
        {
            string usuario = User?.Identity?.Name;
            return Ok(await Task.Run(() => CrearServicio().Lista(usuario)));
        }

        /// <summary>GET api/Picking/SaleHoy/PuedeMarcar: ¿enseñar «Sale hoy (urgente)»? Con el interruptor apagado, no.</summary>
        [HttpGet]
        [Route("api/Picking/SaleHoy/PuedeMarcar")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeMarcarSaleHoy() => Ok(PuedeMarcar(User) && PickingTandas.Activo(DateTime.Today));

        /// <summary>GET api/Picking/{empresa}/{pedido}/SaleHoy: qué avisar antes de marcarlo (el cliente ya tiene hoy un envío tramitado). No marca nada.</summary>
        [HttpGet]
        [Route("api/Picking/{empresa}/{pedido:int}/SaleHoy")]
        [ResponseType(typeof(PreguntaSaleHoyDTO))]
        public IHttpActionResult GetSaleHoy(string empresa, int pedido)
            => PuedeMarcar(User) ? Ok(CrearServicio().PreguntaSaleHoy(empresa, pedido)) : (IHttpActionResult)Content(HttpStatusCode.Forbidden, new { Message = SIN_PERMISO });

        /// <summary>POST api/Picking/{empresa}/{pedido}/SaleHoy: el pedido sale en la siguiente tanda de hoy. Solo Almacén, Dirección e Informática.</summary>
        [HttpPost]
        [Route("api/Picking/{empresa}/{pedido:int}/SaleHoy")]
        [ResponseType(typeof(ResultadoSaleHoyDTO))]
        public IHttpActionResult PostSaleHoy(string empresa, int pedido)
        {
            if (!PuedeMarcar(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = SIN_PERMISO });
            }
            return Ok(CrearServicio().SaleHoy(empresa, pedido, UsuarioAuditoriaHelper.Resolver(User, null)));
        }

        /// <summary>LA REGLA de «Sale hoy»: si pudieran todos, todo sería urgente (Carlos 30/12/26).</summary>
        internal static bool PuedeMarcar(IPrincipal usuario)
            => usuario != null && !ValidadorAccesoCliente.EsClienteTienda(usuario)
                && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN)
                    || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                    || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));
    }
}
