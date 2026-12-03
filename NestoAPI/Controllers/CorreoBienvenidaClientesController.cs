using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes.Bienvenida;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>NestoAPI#911: el cuerpo del POST del ensayo.</summary>
    public class PeticionEnsayoCorreoBienvenidaDTO
    {
        /// <summary>La dirección de prueba (solo @nuevavision.es). El correo NUNCA va al cliente.</summary>
        public string Para { get; set; }
        public string Contacto { get; set; }
    }

    /// <summary>
    /// NestoAPI#911 (Carlos 03/12/26), SOLO ENSAYO: el correo de bienvenida que explica la app de clientes. Ver el HTML de un cliente y
    /// mandárselo a una dirección de prueba de la casa. Nunca va a un cliente: no hay job ni disparador. Solo Dirección e Informática.
    /// </summary>
    [Authorize]
    [Infraestructure.Seguridad.CerradoAClientesTienda]
    public class CorreoBienvenidaClientesController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección e Informática pueden ver y ensayar el correo de bienvenida.";
        public const string MENSAJE_NO_EXISTE = "No existe ese cliente.";

        private readonly ServicioCorreoBienvenida servicio;

        public CorreoBienvenidaClientesController()
            : this(new ServicioCorreoBienvenida(new RepositorioCorreoBienvenidaSql(), new ServicioCorreoElectronico()))
        {
        }

        internal CorreoBienvenidaClientesController(ServicioCorreoBienvenida servicio)
        {
            this.servicio = servicio;
        }

        internal static bool PuedeEnsayar(IPrincipal usuario)
            => usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        /// <summary>
        /// GET api/Clientes/{empresa}/{cliente}/CorreoBienvenida?contacto= : el HTML del correo (text/html), con el correo de la primera persona
        /// de contacto de la ficha. 403 sin permiso; 404 si no existe el cliente. Solo lectura.
        /// </summary>
        [HttpGet]
        [Route("api/Clientes/{empresa}/{cliente}/CorreoBienvenida")]
        public async Task<IHttpActionResult> GetCorreoBienvenida(string empresa, string cliente, string contacto = null)
        {
            if (!PuedeEnsayar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string html = await servicio.Html(empresa, cliente, contacto).ConfigureAwait(false);
            if (html == null)
            {
                return Content(HttpStatusCode.NotFound, MENSAJE_NO_EXISTE);
            }
            return ResponseMessage(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") });
        }

        /// <summary>
        /// POST api/Clientes/{empresa}/{cliente}/CorreoBienvenida/Ensayo {Para, Contacto}: monta el correo con los datos de ese cliente y lo manda
        /// SOLO a <c>Para</c> (una dirección @nuevavision.es), con «[ENSAYO]» en el asunto. Devuelve si se ha enviado y las comprobaciones
        /// informativas (si podría entrar en la app con su correo y NIF, si está de baja de todo, si acepta el boletín). 400 sin «Para» o
        /// con una dirección de fuera; 403 sin permiso; 404 si no existe el cliente.
        /// </summary>
        [HttpPost]
        [Route("api/Clientes/{empresa}/{cliente}/CorreoBienvenida/Ensayo")]
        [ResponseType(typeof(CorreoBienvenidaEnsayoDTO))]
        public async Task<IHttpActionResult> PostEnsayo(string empresa, string cliente, [FromBody] PeticionEnsayoCorreoBienvenidaDTO peticion)
        {
            if (!PuedeEnsayar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string motivo = ReglaDestinoEnsayoBienvenida.Motivo(peticion?.Para);
            if (motivo != null)
            {
                return BadRequest(motivo);
            }
            CorreoBienvenidaEnsayoDTO respuesta = await servicio.Ensayo(empresa, cliente, peticion.Contacto, peticion.Para, User?.Identity?.Name)
                .ConfigureAwait(false);
            return respuesta == null ? (IHttpActionResult)Content(HttpStatusCode.NotFound, MENSAJE_NO_EXISTE) : Ok(respuesta);
        }
    }
}
