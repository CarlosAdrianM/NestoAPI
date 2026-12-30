using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico;
using NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias;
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
    /// Carlos 01/12/26: medir de noche, en el servidor y por Hangfire, las consultas nuevas que no se han podido medir contra datos
    /// reales en horario. Dirección e Informática. Ver docs/claude/plataforma-avisos.md.
    /// </summary>
    [Authorize]
    public class DiagnosticoController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden medir las consultas.";
        public const string MENSAJE_SIN_MEDICION = "Todavía no hay ninguna medición de consultas guardada (de los últimos 30 días).";
        public const string MENSAJE_NO_SE_PUEDE_LEER = "No se ha podido leer la última medición ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";
        public const int HORA_POR_DEFECTO = 22;
        public const int MINUTO_POR_DEFECTO = 30;
        /// <summary>Si las 22:30 de hoy ya han pasado, a los 5 minutos.</summary>
        public const int MINUTOS_SI_YA_HA_PASADO = 5;
        public const int DIAS_MAXIMOS_PROGRAMAR = 7;

        private readonly IProgramadorMedicionConsultas programador;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Func<DateTime, List<ConsultaAMedir>> catalogo;
        private readonly Func<MedicionConsultasDTO> ultima;
        private readonly ILectorEscriturasAMedias lectorEscrituras;

        public const string MENSAJE_SIN_PERMISO_ESCRITURAS = "Solo Dirección o Informática pueden ver las escrituras a medias.";
        public const string MENSAJE_NO_SE_PUEDEN_LEER_ESCRITURAS = "No se han podido leer las escrituras a medias ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";
        public const int DIAS_MAXIMOS_ESCRITURAS = 31;
        public const int MAXIMO_ESCRITURAS = 200;

        public DiagnosticoController() : this(null)
        {
        }

        internal DiagnosticoController(IProgramadorMedicionConsultas programador, Func<DateTime> ahoraMadrid = null,
            Func<DateTime, List<ConsultaAMedir>> catalogo = null, Func<MedicionConsultasDTO> ultima = null,
            ILectorEscriturasAMedias lectorEscrituras = null)
        {
            this.lectorEscrituras = lectorEscrituras ?? new LectorEscriturasAMediasSql();
            this.programador = programador ?? new ProgramadorMedicionConsultasHangfire();
            this.ahoraMadrid = ahoraMadrid ?? MedicionConsultasJobsService.AhoraMadrid;
            this.catalogo = catalogo ?? CatalogoMedicionConsultas.Crear;
            this.ultima = ultima ?? MedicionConsultasJobsService.LeerUltima;
        }

        // POST api/Diagnostico/MedirConsultas?hora=2026-12-01T22:30&ensayo=false
        /// <summary>
        /// PROGRAMA en Hangfire (un solo trabajo, sin reintentos) la medición de las consultas de solo lectura del día (202 con el JobId).
        /// Sin <paramref name="hora"/>, las 22:30 de hoy (hora de Madrid) y, si ya han pasado, a los 5 minutos. Con <paramref name="hora"/>:
        /// no en horario (L-V 8-20), no en el pasado y como mucho dentro de 7 días. Con <paramref name="ensayo"/> no programa nada y
        /// devuelve (200) la lista de consultas que mediría y cuándo.
        /// </summary>
        [HttpPost]
        [Route("api/Diagnostico/MedirConsultas")]
        [ResponseType(typeof(LanzamientoMedicionConsultasDTO))]
        public IHttpActionResult PostMedirConsultas(DateTime? hora = null, bool ensayo = false)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            DateTime ahora = ahoraMadrid();
            DateTime arranque;
            if (hora.HasValue)
            {
                arranque = hora.Value;
                if (arranque < ahora.AddMinutes(-1))
                {
                    return BadRequest("«hora» no puede ser una hora pasada.");
                }
                if (arranque > ahora.AddDays(DIAS_MAXIMOS_PROGRAMAR))
                {
                    return BadRequest($"«hora» no puede ser dentro de más de {DIAS_MAXIMOS_PROGRAMAR} días.");
                }
                if (HorarioHistoricoCorreos.EnHorario(arranque))
                {
                    return BadRequest("«hora» cae en horario de trabajo (de lunes a viernes de 8 a 20): elija una hora fuera de horario, por ejemplo las 22:30.");
                }
            }
            else
            {
                arranque = HoraPorDefecto(ahora);
            }

            List<string> consultas = catalogo(arranque).Select(c => $"{c.Nombre} — {c.Camino}").ToList();
            if (ensayo)
            {
                return Ok(new LanzamientoMedicionConsultasDTO
                {
                    Ensayo = true,
                    Programado = arranque,
                    Consultas = consultas,
                    Mensaje = $"Ensayo: no se ha programado nada. Se medirían {consultas.Count} consultas el {arranque:dd/MM/yyyy} a las {arranque:HH:mm} (hora de Madrid)."
                });
            }

            string jobId = programador.Programar(arranque, User?.Identity?.Name);
            return Content(HttpStatusCode.Accepted, new LanzamientoMedicionConsultasDTO
            {
                JobId = jobId,
                Programado = arranque,
                Consultas = consultas,
                Mensaje = $"Medición de {consultas.Count} consultas programada para el {arranque:dd/MM/yyyy} a las {arranque:HH:mm} (hora de Madrid). " +
                    $"El resultado quedará en ELMAH («{MedidorConsultas.Prefijo(arranque)}») y en GET api/Diagnostico/MedirConsultas/Ultima."
            });
        }

        // GET api/Diagnostico/MedirConsultas/Ultima
        /// <summary>La última medición guardada (Modificaciones, Tabla «MedicionConsultas»). 404 si no hay ninguna.</summary>
        [HttpGet]
        [Route("api/Diagnostico/MedirConsultas/Ultima")]
        [ResponseType(typeof(MedicionConsultasDTO))]
        public IHttpActionResult GetUltimaMedicion()
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            try
            {
                MedicionConsultasDTO medicion = ultima();
                return medicion == null ? (IHttpActionResult)Content(HttpStatusCode.NotFound, MENSAJE_SIN_MEDICION) : Ok(medicion);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{MedidorConsultas.Prefijo(ahoraMadrid())} No se ha podido leer la última medición: {ex.Message}", ex));
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_NO_SE_PUEDE_LEER);
            }
        }

        // GET api/Diagnostico/EscriturasAMedias?dias=7
        /// <summary>
        /// Incidencia 1629: las entradas «[Escritura a medias]» de ELMAH de los últimos <paramref name="dias"/> días (1 a 31; las 200 más
        /// recientes), sin el detalle: se abre en ELMAH por su ErrorId. Dirección e Informática. Solo lectura.
        /// </summary>
        [HttpGet]
        [Route("api/Diagnostico/EscriturasAMedias")]
        [ResponseType(typeof(List<EscrituraAMediasDTO>))]
        public IHttpActionResult GetEscriturasAMedias(int dias = 7)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ESCRITURAS);
            }
            if (dias < 1 || dias > DIAS_MAXIMOS_ESCRITURAS)
            {
                return BadRequest($"«dias» tiene que estar entre 1 y {DIAS_MAXIMOS_ESCRITURAS}.");
            }
            try
            {
                return Ok(lectorEscrituras.Leer(DateTime.UtcNow.AddDays(-dias), MAXIMO_ESCRITURAS));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ReglaEscrituraAMedias.PREFIJO} No se han podido leer: {ex.Message}", ex));
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_NO_SE_PUEDEN_LEER_ESCRITURAS);
            }
        }

        /// <summary>Las 22:30 de hoy; si ya han pasado, dentro de 5 minutos.</summary>
        internal static DateTime HoraPorDefecto(DateTime ahora)
        {
            DateTime estaNoche = ahora.Date.AddHours(HORA_POR_DEFECTO).AddMinutes(MINUTO_POR_DEFECTO);
            return ahora < estaNoche ? estaNoche : ahora.AddMinutes(MINUTOS_SI_YA_HA_PASADO);
        }
    }
}
