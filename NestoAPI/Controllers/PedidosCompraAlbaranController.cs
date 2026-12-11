using NestoAPI.Infraestructure;
using NestoAPI.Infrastructure;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using System;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Carlos 11/12/26 (pedido 221022): crear SOLO el albarán de un pedido de compra que ya existe, desde Nesto. Hasta ahora la API solo
    /// creaba albarán y factura a la vez (api/PedidosCompra/CrearAlbaranYFactura, que además crea el pedido) o el albarán de «Terminar
    /// recepción» de Ariadna. Aparte de PedidosCompraController para poder probarlo sin BD. Los errores de negocio (400/404/409 con código
    /// y detalle) los da el filtro global con la NestoBusinessException del servicio.
    /// </summary>
    public class PedidosCompraAlbaranController : ApiController
    {
        public const string MENSAJE_SIN_SESION = "Inicie sesión para crear el albarán de un pedido de compra.";

        /// <summary>Null = el de verdad, con su contexto (los tests ponen uno sin BD).</summary>
        private readonly Func<ServicioAlbaranCompra> crearServicio;

        public PedidosCompraAlbaranController()
        {
        }

        internal PedidosCompraAlbaranController(Func<ServicioAlbaranCompra> crearServicio)
        {
            this.crearServicio = crearServicio ?? throw new ArgumentNullException(nameof(crearServicio));
        }

        public const string MENSAJE_SIN_PERMISO = "El albarán de un pedido de compra solo lo pueden crear Compras, Administración y Dirección.";

        /// <summary>Estar identificado (si no, 401).</summary>
        internal static bool EstaIdentificado(System.Security.Principal.IPrincipal usuario) => usuario?.Identity?.IsAuthenticated == true;

        /// <summary>
        /// Carlos 11/12/26: crear el albarán (ensayo y real) solo Compras, Administración, Dirección e Informática. Los demás, 403 con
        /// <see cref="MENSAJE_SIN_PERMISO"/>. La recepción de Ariadna y CrearAlbaranYFactura no cambian.
        /// </summary>
        internal static bool PuedeCrear(System.Security.Principal.IPrincipal usuario) =>
            EstaIdentificado(usuario)
            && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        // GET api/PedidosCompra/Albaran/PuedeCrear
        /// <summary>Para que Nesto oculte o deshabilite el botón «Crear albarán»: true si quien llama puede crearlo.</summary>
        [HttpGet]
        [Authorize]
        [Route("api/PedidosCompra/Albaran/PuedeCrear")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeCrear() => Ok(PuedeCrear(User));

        // POST api/PedidosCompra/1/221022/Albaran   { "Ensayo": true, "Lineas": [123, 124], "Fecha": "2026-12-11", "NumeroDocumentoProv": "A-77" }
        /// <summary>
        /// Albarán de las líneas pendientes del pedido (las de <c>Lineas</c>, o todas). Con <c>Ensayo</c> (por defecto) dice qué entraría, los
        /// importes y los avisos de stock de las devoluciones sin escribir nada. 404 si el pedido no existe; 409 PEDIDO_SIN_LINEAS_PENDIENTES si
        /// no hay nada que albaranar; 400 LINEAS_NO_ALBARANABLES si se pide una línea que no se puede; 409 STOCK_INSUFICIENTE_DEVOLUCION (con
        /// el detalle por línea en error.details.lineas) si una devolución dejaría el stock en negativo. Todo o nada.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Albaran")]
        [ResponseType(typeof(ResultadoAlbaranCompraDTO))]
        public async Task<IHttpActionResult> PostAlbaran(string empresa, int pedido, [FromBody] PeticionAlbaranCompraDTO peticion)
        {
            if (!EstaIdentificado(User))
            {
                return Content(HttpStatusCode.Unauthorized, MENSAJE_SIN_SESION);
            }
            if (!PuedeCrear(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            if (crearServicio != null)
            {
                return Ok(await crearServicio().Crear(empresa, pedido, peticion, usuario).ConfigureAwait(false));
            }
            using (var db = new NVEntities())
            {
                var servicio = new ServicioAlbaranCompra(new RepositorioAlbaranCompraSql(db, new PedidosCompraService()));
                return Ok(await servicio.Crear(empresa, pedido, peticion, usuario).ConfigureAwait(false));
            }
        }
    }
}
