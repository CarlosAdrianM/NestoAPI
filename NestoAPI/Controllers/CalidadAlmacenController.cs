using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Calidad.Almacen;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Linq;
using System.Net;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#914 (corte 2): indicadores del puesto de preparación (Almacén) por preparador, SOLO LECTURA y en sombra (Dirección e
    /// Informática, como el pedido perfecto). El preparador es el que registra Ariadna. Definiciones en docs/claude/calidad-kpi.md.
    /// </summary>
    [Authorize]
    public class CalidadAlmacenController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden ver los indicadores de Almacén.";
        public const string MENSAJE_NO_SE_PUEDE_LEER = "No se han podido calcular los indicadores de Almacén ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";
        /// <summary>Por defecto, los últimos 3 meses hasta ayer (hasta = hoy, que no entra). Ariadna no tiene rastro de antes del 30/09/26.</summary>
        public const int MESES_DESDE_POR_DEFECTO = 3;
        public const int MESES_MAXIMOS = 13;
        public const int TAMANO_POR_DEFECTO = 100;
        public const int TAMANO_MAXIMO = 1000;

        public const string MENSAJE_SIN_PERMISO_LECTURAS_DE_MAS = "Solo Dirección o Informática pueden ver y medir las lecturas de más.";
        public const string MENSAJE_LECTURAS_DE_MAS_NO_SE_PUEDE_LEER = "No se han podido leer las lecturas de más ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";
        /// <summary>Como mucho, 13 meses de una vez (la medición va por tandas de un mes).</summary>
        public const int MESES_MAXIMOS_LECTURAS_DE_MAS = 13;
        public const int DIAS_MAXIMOS_PROGRAMAR = 7;

        private readonly Func<IServicioCalidadAlmacen> servicio;
        private readonly Func<DateTime> hoyMadrid;
        private readonly Func<IServicioLecturasDeMas> lecturasDeMas;
        private readonly IProgramadorLecturasDeMas programador;
        private readonly Func<DateTime> ahoraMadrid;

        public CalidadAlmacenController() : this(null)
        {
        }

        internal CalidadAlmacenController(Func<IServicioCalidadAlmacen> servicio, Func<DateTime> hoyMadrid = null,
            Func<IServicioLecturasDeMas> lecturasDeMas = null, IProgramadorLecturasDeMas programador = null, Func<DateTime> ahoraMadrid = null)
        {
            this.servicio = servicio ?? (() => new ServicioCalidadAlmacen(ahora: () => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular())));
            this.hoyMadrid = hoyMadrid ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()).Date);
            this.ahoraMadrid = ahoraMadrid ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()));
            this.lecturasDeMas = lecturasDeMas ?? (() => new ServicioLecturasDeMas());
            this.programador = programador ?? new ProgramadorLecturasDeMasHangfire();
        }

        // GET api/Calidad/Almacen/LecturasDeMas?empresa=1&desde=2026-10-01&hasta=
        /// <summary>
        /// NestoAPI#914 (30/11/26): lo que ha medido el job nocturno de las lecturas de más (dos PDA que cogen las mismas unidades), por recogida y
        /// producto. Por defecto desde el 01/10/2026 hasta mañana. Dirección e Informática.
        /// </summary>
        [HttpGet]
        [Route("api/Calidad/Almacen/LecturasDeMas")]
        [ResponseType(typeof(LecturasDeMasMedidasDTO))]
        public IHttpActionResult GetLecturasDeMas(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, DateTime? desde = null, DateTime? hasta = null)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_LECTURAS_DE_MAS);
            }
            string error = PeriodoLecturasDeMas(desde, hasta, hoyMadrid(), out DateTime inicio, out DateTime fin);
            if (error != null)
            {
                return BadRequest(error);
            }
            try
            {
                return Ok(lecturasDeMas().Consultar(Empresa(empresa), inicio, fin));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Lecturas de más #914] " + ex.Message, ex));
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_LECTURAS_DE_MAS_NO_SE_PUEDE_LEER);
            }
        }

        // POST api/Calidad/Almacen/LecturasDeMas/Medir?empresa=1&desde=2026-10-01&hasta=&cuando=2026-11-30T22:00
        /// <summary>
        /// NestoAPI#914 (30/11/26): PROGRAMA en Hangfire la medición de las lecturas de más del periodo (202 con el JobId). Sin <paramref name="cuando"/>,
        /// la próxima franja fuera de horario: de lunes a viernes antes de las 22:00, las 22:00 de hoy; si no, ya. Con <paramref name="cuando"/>
        /// (hora de Madrid): no en horario (L-V 8-20), no en el pasado y como mucho dentro de 7 días.
        /// </summary>
        [HttpPost]
        [Route("api/Calidad/Almacen/LecturasDeMas/Medir")]
        [ResponseType(typeof(LanzamientoLecturasDeMasDTO))]
        public IHttpActionResult PostMedirLecturasDeMas(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, DateTime? desde = null, DateTime? hasta = null,
            DateTime? cuando = null)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_LECTURAS_DE_MAS);
            }
            string error = PeriodoLecturasDeMas(desde, hasta, hoyMadrid(), out DateTime inicio, out DateTime fin);
            if (error != null)
            {
                return BadRequest(error);
            }
            DateTime ahora = ahoraMadrid();
            DateTime arranque = cuando ?? LecturasDeMasJobsService.ProximaFranja(ahora);
            if (cuando.HasValue)
            {
                if (cuando.Value < ahora.AddMinutes(-1))
                {
                    return BadRequest("«cuando» no puede ser una hora pasada.");
                }
                if (cuando.Value > ahora.AddDays(DIAS_MAXIMOS_PROGRAMAR))
                {
                    return BadRequest($"«cuando» no puede ser dentro de más de {DIAS_MAXIMOS_PROGRAMAR} días.");
                }
                if (Infraestructure.PedidosCompra.CorreosSeguimiento.HorarioHistoricoCorreos.EnHorario(cuando.Value))
                {
                    return BadRequest("«cuando» cae en horario de trabajo (de lunes a viernes de 8 a 20): elija una hora fuera de horario, por ejemplo las 22:00.");
                }
            }
            string usuario = User?.Identity?.Name;
            string empresaLimpia = Empresa(empresa);
            bool ya = arranque <= ahora;
            string jobId = ya
                ? programador.Encolar(empresaLimpia, inicio, fin, usuario)
                : programador.Programar(arranque, empresaLimpia, inicio, fin, usuario);
            return Content(HttpStatusCode.Accepted, new LanzamientoLecturasDeMasDTO
            {
                JobId = jobId,
                Programado = ya ? ahora : arranque,
                Desde = inicio,
                Hasta = fin,
                Mensaje = ya
                    ? "Medición de las lecturas de más encolada: en unos minutos estará en GET api/Calidad/Almacen/LecturasDeMas."
                    : $"Medición de las lecturas de más programada para el {arranque:dd/MM/yyyy} a las {arranque:HH:mm} (hora de Madrid). " +
                      "Después estará en GET api/Calidad/Almacen/LecturasDeMas."
            });
        }

        /// <summary>Periodo de las lecturas de más: por defecto desde el 01/10/2026 hasta mañana. Null si vale; si no, el mensaje.</summary>
        internal static string PeriodoLecturasDeMas(DateTime? desde, DateTime? hasta, DateTime hoy, out DateTime inicio, out DateTime fin)
        {
            inicio = (desde ?? ServicioLecturasDeMas.DESDE_POR_DEFECTO).Date;
            fin = (hasta ?? hoy.AddDays(1)).Date;
            if (inicio >= fin)
            {
                return "La fecha «desde» tiene que ser anterior a «hasta».";
            }
            if (inicio < fin.AddMonths(-MESES_MAXIMOS_LECTURAS_DE_MAS))
            {
                return $"El periodo no puede pasar de {MESES_MAXIMOS_LECTURAS_DE_MAS} meses: acórtelo o pídalo por partes.";
            }
            if (fin > hoy.AddDays(1))
            {
                return "La fecha «hasta» no puede ser posterior a mañana.";
            }
            return null;
        }

        // GET api/Calidad/Almacen/Resumen?empresa=1&desde=2026-09-30&hasta=2026-11-27
        [HttpGet]
        [Route("api/Calidad/Almacen/Resumen")]
        [ResponseType(typeof(ResumenCalidadAlmacenDTO))]
        public IHttpActionResult GetResumen(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, DateTime? desde = null, DateTime? hasta = null)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string error = Periodo(desde, hasta, hoyMadrid(), out DateTime inicio, out DateTime fin);
            if (error != null)
            {
                return BadRequest(error);
            }
            return Calcular(() => Ok(servicio().Resumen(Empresa(empresa), inicio, fin)));
        }

        // GET api/Calidad/Almacen/Detalle?empresa=1&preparador=Andrey&desde=&hasta=&indicador=FaltaEnPacking&pagina=1&tamano=100
        [HttpGet]
        [Route("api/Calidad/Almacen/Detalle")]
        [ResponseType(typeof(DetalleCalidadAlmacenDTO))]
        public IHttpActionResult GetDetalle(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string preparador = null, DateTime? desde = null,
            DateTime? hasta = null, string indicador = null, int pagina = 1, int tamano = TAMANO_POR_DEFECTO)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string error = Periodo(desde, hasta, hoyMadrid(), out DateTime inicio, out DateTime fin);
            if (error != null)
            {
                return BadRequest(error);
            }
            IndicadorAlmacen? filtro = null;
            if (!string.IsNullOrWhiteSpace(indicador))
            {
                if (!Enum.TryParse(indicador.Trim(), true, out IndicadorAlmacen leido) || !Enum.IsDefined(typeof(IndicadorAlmacen), leido)
                    || int.TryParse(indicador.Trim(), out _))
                {
                    return BadRequest($"No existe el indicador «{indicador.Trim()}». Los indicadores son: " +
                        string.Join(", ", InfoIndicadoresAlmacen.Todos.Select(i => i.ToString())) + ".");
                }
                filtro = leido;
            }
            if (pagina < 1)
            {
                return BadRequest("La página tiene que ser 1 o más.");
            }
            if (tamano < 1 || tamano > TAMANO_MAXIMO)
            {
                return BadRequest($"El tamaño de la página tiene que estar entre 1 y {TAMANO_MAXIMO}.");
            }
            return Calcular(() => Ok(servicio().Detalle(Empresa(empresa), inicio, fin, string.IsNullOrWhiteSpace(preparador) ? null : preparador.Trim(),
                filtro, pagina, tamano)));
        }

        /// <summary>Valida y completa el periodo [desde, hasta). Null si vale; si no, el mensaje (de usted).</summary>
        internal static string Periodo(DateTime? desde, DateTime? hasta, DateTime hoy, out DateTime inicio, out DateTime fin)
        {
            fin = (hasta ?? hoy).Date;
            inicio = (desde ?? hoy.AddMonths(-MESES_DESDE_POR_DEFECTO)).Date;
            if (inicio >= fin)
            {
                return "La fecha «desde» tiene que ser anterior a «hasta».";
            }
            if (inicio < fin.AddMonths(-MESES_MAXIMOS))
            {
                return $"El periodo no puede pasar de {MESES_MAXIMOS} meses: acórtelo o pídalo por partes.";
            }
            if (fin > hoy.AddDays(1))
            {
                return "La fecha «hasta» no puede ser posterior a mañana.";
            }
            return null;
        }

        private static string Empresa(string empresa) =>
            string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        private IHttpActionResult Calcular(Func<IHttpActionResult> calculo)
        {
            try
            {
                return calculo();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Calidad almacén #914] " + ex.Message, ex));
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_NO_SE_PUEDE_LEER);
            }
        }
    }
}
