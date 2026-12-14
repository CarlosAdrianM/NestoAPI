using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Modelos;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Net;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Carlos, 14/12/26: el estado de los modelos de IA en un sitio (el mismo contenido que el boletín de los lunes). Solo Dirección e
    /// Informática. Detalle en docs/claude/modelos-ia.md.
    /// </summary>
    [Authorize]
    public class ModelosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden ver el estado de los modelos.";
        public const string MENSAJE_CORREO_ENSAYO = "El correo del ensayo tiene que ser una dirección @nuevavision.es.";

        private readonly Func<IServicioBoletinModelos> servicio;

        public ModelosController() : this(null)
        {
        }

        internal ModelosController(Func<IServicioBoletinModelos> servicio)
        {
            this.servicio = servicio ?? (() => new ServicioBoletinModelos());
        }

        internal static bool PuedeVer(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        // GET api/Modelos/Resumen
        [HttpGet]
        [Route("api/Modelos/Resumen")]
        [ResponseType(typeof(BoletinModelosDTO))]
        public IHttpActionResult GetResumen()
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            return Ok(servicio().Resumen());
        }

        // POST api/Modelos/Boletin/Ensayo?correo=carlosadrian@nuevavision.es
        /// <summary>El boletín solo a quien lo pide: a su campana y, si lo da, a un correo @nuevavision.es. No cuenta como el de la semana.</summary>
        [HttpPost]
        [Route("api/Modelos/Boletin/Ensayo")]
        [ResponseType(typeof(ResultadoEnvioBoletinDTO))]
        public IHttpActionResult PostBoletinEnsayo(string correo = null)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            if (!string.IsNullOrWhiteSpace(correo) && ServicioBoletinModelos.DireccionEnsayo(correo) == null)
            {
                return BadRequest(MENSAJE_CORREO_ENSAYO);
            }
            return Ok(servicio().Ensayo(User.Identity?.Name, correo));
        }
    }
}
