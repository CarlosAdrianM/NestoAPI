using Hangfire;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Campanas.OfertasParaTi;
using NestoAPI.Models;
using System;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// «Ofertas para ti»: la push de campaña personalizable a los clientes de la app (<see cref="ServicioPushCampana"/>). Ensayo por
    /// DEFECTO (no envía ni escribe nada). Solo Dirección e Informática (403 de usted). Aparte de CampanasController, que es el
    /// mantenimiento de las filas.
    /// </summary>
    [Authorize]
    public class CampanasPushController : ApiController
    {
        private readonly NVEntities db;
        private readonly ServicioPushCampana servicio;
        private readonly Func<PeticionCampanaPushDTO, string, string> encolar;
        private readonly Func<PeticionCampanaPushDTO, string, DateTime, string> programar;

        /// <summary>Lo más lejos que se puede dejar programada una push (días).</summary>
        internal const int DIAS_MAXIMO_PROGRAMADA = 14;
        internal const string MENSAJE_CUANDO_PASADO = "La hora de «cuando» ya ha pasado. Indique una hora futura (hora peninsular, p. ej. 2026-11-30T18:00) o quite «cuando» para enviarla ahora.";
        internal const string MENSAJE_CUANDO_LEJOS = "No se puede dejar programada una push a más de 14 días vista.";

        public CampanasPushController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            servicio = ServicioPushCampana.Produccion(db);
            encolar = (peticion, usuario) => BackgroundJob.Enqueue(() => CampanaPushJobs.Enviar(peticion, usuario));
            // «cuando» es hora peninsular: Hangfire la guarda en UTC y la lanza el servidor, aunque no haya nadie conectado
            programar = (peticion, usuario, cuando) => BackgroundJob.Schedule(() => CampanaPushJobs.Enviar(peticion, usuario),
                new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(cuando, DateTimeKind.Unspecified), Startup.ZonaHorariaPeninsular()), TimeSpan.Zero));
        }

        /// <param name="encolar">(petición, usuario) → id del trabajo de Hangfire del envío de verdad.</param>
        /// <param name="programar">(petición, usuario, cuándo) → id del trabajo de Hangfire que lo enviará a esa hora.</param>
        internal CampanasPushController(ServicioPushCampana servicio, Func<PeticionCampanaPushDTO, string, string> encolar = null,
            Func<PeticionCampanaPushDTO, string, DateTime, string> programar = null)
        {
            this.servicio = servicio;
            this.encolar = encolar ?? ((p, u) => "0");
            this.programar = programar ?? ((p, u, c) => "0");
        }

        /// <summary>Ahora (sustituible en las pruebas).</summary>
        internal Func<DateTime> Ahora { get; set; } = () => DateTime.Now;

        // POST api/Campanas/Push?ensayo=true
        /// <summary>
        /// A cada cliente con la app (consejos encendidos y sin baja en «Avisos de reposición»), sus ofertas de la campaña y su push. En
        /// ensayo (por defecto), 200 con todo lo que se mandaría (síncrono, solo lee). De verdad, 202 con el id del trabajo: el envío va en
        /// segundo plano y el resultado queda en Modificaciones (Tabla CampanaPush). 400 con la petición mal, con el momento «Cierre» si la
        /// campaña no acaba hoy o mañana o, de verdad, fuera de 9:00 a 21:00; 403 sin permiso. <c>Momento</c>: Arranque (por defecto),
        /// Recordatorio o Cierre (<see cref="ReglaMomentoPushCampana"/>).
        /// Con <c>cuando</c> (hora peninsular futura, p. ej. 2026-11-30T18:00; como mucho a 14 días) la push no sale ahora: queda
        /// PROGRAMADA en Hangfire para esa hora y la lanza el servidor (Carlos 29/11/26: lo diferido, siempre por Hangfire; la del sábado
        /// 28/11 no salió porque dependía de que alguien la lanzara). El horario y el «Cierre» se validan contra esa hora, y el ensayo con
        /// <c>cuando</c> calcula lo que saldría entonces. 400 si <c>cuando</c> ya ha pasado.
        /// </summary>
        [HttpPost]
        [Route("api/Campanas/Push")]
        [ResponseType(typeof(RespuestaCampanaPushDTO))]
        public async Task<IHttpActionResult> PostPush([FromBody] PeticionCampanaPushDTO peticion, bool ensayo = true, DateTime? cuando = null)
        {
            if (!ReglaPushCampana.PuedeLanzar(User))
            {
                return Content(HttpStatusCode.Forbidden, ReglaPushCampana.MENSAJE_SIN_PERMISO);
            }
            DateTime ahora = Ahora();
            if (cuando.HasValue)
            {
                if (cuando.Value <= ahora)
                {
                    return BadRequest(MENSAJE_CUANDO_PASADO);
                }
                if (cuando.Value > ahora.AddDays(DIAS_MAXIMO_PROGRAMADA))
                {
                    return BadRequest(MENSAJE_CUANDO_LEJOS);
                }
            }
            // Todo se mira como estará a la hora del envío: el horario, el «Cierre» y, en el ensayo, lo que saldría
            DateTime momentoEnvio = cuando ?? ahora;
            if (!ensayo)
            {
                // La petición, el horario y, en el cierre, que la campaña acabe hoy o mañana: el 400 en el acto, antes de encolar
                string error = await servicio.ValidarAntesDeEncolar(peticion, momentoEnvio).ConfigureAwait(false);
                if (error != null)
                {
                    return BadRequest(error);
                }
                string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
                if (cuando.HasValue)
                {
                    return Content(HttpStatusCode.Accepted, new PushCampanaEncoladaDTO
                    {
                        JobId = programar(peticion, usuario, cuando.Value),
                        Campana = peticion.Campana.Trim(),
                        ProgramadaPara = cuando.Value.ToString("yyyy-MM-dd HH:mm"),
                        Mensaje = $"La push queda programada para el {cuando.Value:dd/MM/yyyy} a las {cuando.Value:HH:mm}. La enviará el servidor a esa hora y el resultado quedará en Modificaciones (Tabla CampanaPush)."
                    });
                }
                return Content(HttpStatusCode.Accepted, new PushCampanaEncoladaDTO
                {
                    JobId = encolar(peticion, usuario),
                    Campana = peticion.Campana.Trim(),
                    Mensaje = "La push se está enviando en segundo plano. El resultado quedará en Modificaciones (Tabla CampanaPush) en unos minutos."
                });
            }
            ResultadoPushCampana resultado = await servicio.Ejecutar(peticion, ensayo, momentoEnvio, UsuarioAuditoriaHelper.Resolver(User, null))
                .ConfigureAwait(false);
            return resultado.Estado == EstadoPushCampana.PeticionIncorrecta
                ? BadRequest(resultado.Mensaje)
                : (IHttpActionResult)Ok(resultado.Respuesta);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
