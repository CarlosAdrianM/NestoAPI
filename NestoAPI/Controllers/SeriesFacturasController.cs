using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico;
using NestoAPI.Infraestructure.Facturas.CambioAnio;
using System;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Carlos 30/12/26: el cambio de año de las series de facturas. Dirección e Informática. Ver docs/claude/facturacion-contabilidad.md.</summary>
    [Authorize]
    public class SeriesFacturasController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden cambiar las series de facturas.";
        public const string MENSAJE_FALLO = "No se han podido cambiar las series de facturas y no se ha guardado nada. Hágalo a mano o avise a Informática antes de la primera factura del año.";

        private readonly IServicioCambioAnioSeries servicio;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Func<bool> automatico;

        public SeriesFacturasController() : this(null)
        {
        }

        internal SeriesFacturasController(IServicioCambioAnioSeries servicio, Func<DateTime> ahoraMadrid = null, Func<bool> automatico = null)
        {
            this.servicio = servicio ?? new ServicioCambioAnioSeries();
            this.ahoraMadrid = ahoraMadrid ?? MedicionConsultasJobsService.AhoraMadrid;
            this.automatico = automatico ?? CambioAnioSeriesJobsService.LeerEncendido;
        }

        // POST api/Facturas/Series/CambioDeAnio?ensayo=true&anio=2027
        /// <summary>
        /// Lo mismo que hace solo el trabajo del 1 de enero. Ensayo por defecto. <paramref name="anio"/> es solo para ensayar el siguiente antes de que
        /// llegue: de verdad, únicamente el año en curso.
        /// </summary>
        [HttpPost]
        [Route("api/Facturas/Series/CambioDeAnio")]
        [ResponseType(typeof(ResultadoCambioAnioSeriesDTO))]
        public async Task<IHttpActionResult> PostCambioDeAnio(bool ensayo = true, int? anio = null)
        {
            if (!CalidadPedidoPerfectoController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            int enCurso = ahoraMadrid().Year;
            int elegido = anio ?? enCurso;
            if (elegido != enCurso && !(ensayo && elegido == enCurso + 1))
            {
                return BadRequest($"Solo se puede cambiar al año en curso ({enCurso}). El siguiente ({enCurso + 1}) se puede ver en ensayo.");
            }
            try
            {
                ResultadoCambioAnioSeriesDTO r = await servicio.Cambiar(elegido, ensayo, User?.Identity?.Name).ConfigureAwait(false);
                r.Automatico = automatico();
                return Ok(r);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{CambioAnioSeriesJobsService.PREFIJO} A mano, a {elegido}: {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError, MENSAJE_FALLO);
            }
        }
    }
}
