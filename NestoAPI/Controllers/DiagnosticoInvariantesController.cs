using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Incidencia 1629, capa 3 (Carlos 10/12/26): el vigilante nocturno de invariantes. Dirección e Informática. Solo lectura de la BD;
    /// el POST solo encola en Hangfire. Ver docs/claude/plataforma-avisos.md.
    /// </summary>
    [Authorize]
    public class DiagnosticoInvariantesController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden ver y lanzar el vigilante de invariantes.";
        public const string MENSAJE_NO_SE_PUEDE_LEER = "No se ha podido leer el estado de las invariantes ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";
        public const string MENSAJE_EN_HORARIO = "Ahora es horario de trabajo (de lunes a viernes de 8 a 20): las consultas recorren tablas grandes. " +
            "Láncelo fuera de horario o, si de verdad hace falta ahora, repita con enHorario=true.";

        private readonly IProgramadorInvariantes programador;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Func<List<Invariante>> catalogo;
        private readonly Func<List<PasadaInvariantesDTO>> pasadas;
        private readonly Func<ModoInvariantes> modo;

        public DiagnosticoInvariantesController() : this(null)
        {
        }

        internal DiagnosticoInvariantesController(IProgramadorInvariantes programador, Func<DateTime> ahoraMadrid = null,
            Func<List<Invariante>> catalogo = null, Func<List<PasadaInvariantesDTO>> pasadas = null, Func<ModoInvariantes> modo = null)
        {
            this.programador = programador ?? new ProgramadorInvariantesHangfire();
            this.ahoraMadrid = ahoraMadrid ?? MedicionConsultasJobsService.AhoraMadrid;
            this.catalogo = catalogo ?? CatalogoInvariantes.Crear;
            this.pasadas = pasadas ?? InvariantesJobsService.LeerPasadas;
            this.modo = modo ?? (() => ConfiguracionInvariantes.LeerModo());
        }

        // GET api/Diagnostico/Invariantes
        /// <summary>Por cada invariante del catálogo, lo último medido (recuento, ejemplos, cuándo y el error si no se pudo medir) y el modo actual.</summary>
        [HttpGet]
        [Route("api/Diagnostico/Invariantes")]
        [ResponseType(typeof(EstadoInvariantesDTO))]
        public IHttpActionResult GetInvariantes()
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            try
            {
                return Ok(InvariantesJobsService.Estado(catalogo(), pasadas(), modo()));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{MedidorInvariantes.Prefijo(DateTime.Now)} No se ha podido leer el estado: {ex.Message}", ex));
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_NO_SE_PUEDE_LEER);
            }
        }

        // POST api/Diagnostico/Invariantes/Medir?clave=&enHorario=false
        /// <summary>
        /// Encola YA en Hangfire la medición de una invariante (<paramref name="clave"/>) o de todas (sin clave), en sombra: deja el resumen en
        /// ELMAH y la pasada para el GET, nunca manda correo. En horario (L-V 8-20) pide <paramref name="enHorario"/> = true. 202 con el JobId.
        /// </summary>
        [HttpPost]
        [Route("api/Diagnostico/Invariantes/Medir")]
        [ResponseType(typeof(LanzamientoInvariantesDTO))]
        public IHttpActionResult PostMedir(string clave = null, bool enHorario = false)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            List<Invariante> todas = catalogo();
            List<Invariante> elegidas = InvariantesJobsService.Filtrar(todas, clave);
            if (!elegidas.Any())
            {
                return BadRequest($"No hay ninguna invariante «{clave}». Las que hay: {string.Join(", ", todas.Select(i => i.Clave))}.");
            }
            if (!enHorario && HorarioHistoricoCorreos.EnHorario(ahoraMadrid()))
            {
                return BadRequest(MENSAJE_EN_HORARIO);
            }
            string limpia = string.IsNullOrWhiteSpace(clave) ? null : elegidas[0].Clave;
            string jobId = programador.Encolar(limpia, User?.Identity?.Name);
            return Content(HttpStatusCode.Accepted, new LanzamientoInvariantesDTO
            {
                JobId = jobId,
                Clave = limpia,
                Invariantes = elegidas.Select(i => i.Clave).ToList(),
                Mensaje = $"Medición de {(limpia == null ? $"las {elegidas.Count} invariantes" : $"«{limpia}»")} encolada en Hangfire. El resumen quedará en ELMAH " +
                    $"(«{MedidorInvariantes.Prefijo(ahoraMadrid())}») y el resultado en GET api/Diagnostico/Invariantes."
            });
        }
    }
}
