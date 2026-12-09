using NestoAPI.Infraestructure.Calidad.Encuestas;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#914 E2: la página PÚBLICA de una encuesta a clientes (<c>/encuesta/{enlace}</c>), anónima a propósito como /d/{token} (#737):
    /// lo único que la protege es el enlace firmado. Siempre devuelve una página de usted (nunca un error técnico), con tope por IP.
    /// </summary>
    [RoutePrefix(EnlaceEncuesta.RUTA)]
    [AllowAnonymous]
    public class EncuestaPublicaController : ApiController
    {
        private readonly Func<ServicioRespuestaEncuestas> servicio;

        public EncuestaPublicaController() : this(null)
        {
        }

        internal EncuestaPublicaController(Func<ServicioRespuestaEncuestas> servicio)
        {
            this.servicio = servicio ?? (() => new ServicioRespuestaEncuestas(ahora: () => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular())));
        }

        // GET encuesta/Xy3…   (la pregunta con los cuatro botones; no apunta nada)
        [HttpGet]
        [Route("{enlace}")]
        public HttpResponseMessage GetEncuesta(string enlace) => Pagina(servicio().Abrir(enlace, Ip()));

        // GET encuesta/Xy3…/4   (el botón del correo: apunta o cambia la nota; el mismo enlace nunca crea dos respuestas)
        [HttpGet]
        [Route("{enlace}/{nota}")]
        public HttpResponseMessage GetNota(string enlace, string nota)
            => Pagina(servicio().Responder(enlace, nota, Request?.Headers?.UserAgent?.ToString(), Ip()));

        // POST encuesta/Xy3…/comentario   (formulario: comentario=…)
        [HttpPost]
        [Route("{enlace}/comentario")]
        public async Task<HttpResponseMessage> PostComentario(string enlace)
        {
            string comentario = null;
            try
            {
                System.Collections.Specialized.NameValueCollection formulario = Request?.Content == null ? null : await Request.Content.ReadAsFormDataAsync().ConfigureAwait(false);
                comentario = formulario?["comentario"];
            }
            catch (Exception)
            {
                comentario = null; // un cuerpo raro: como si no hubiera escrito nada
            }
            return Pagina(servicio().Comentar(enlace, comentario, Ip()));
        }

        // POST encuesta/Xy3…/baja   (no quiere más encuestas)
        [HttpPost]
        [Route("{enlace}/baja")]
        public HttpResponseMessage PostBaja(string enlace) => Pagina(servicio().DarDeBaja(enlace, Ip()));

        private string Ip() => LimitesAccesoApp.Ip(Request);

        internal static HttpResponseMessage Pagina(PaginaEncuestaResultado pagina)
        {
            var respuesta = new HttpResponseMessage(pagina.Estado) { Content = new StringContent(pagina.Html, Encoding.UTF8, "text/html") };
            respuesta.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, Private = true };
            respuesta.Headers.Add("X-Robots-Tag", "noindex, nofollow");
            respuesta.Headers.Add("Referrer-Policy", "no-referrer");
            return respuesta;
        }
    }
}
