using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Informes;

namespace NestoAPI.Controllers
{
    public partial class InformesController
    {
        /// <summary>Carlos 02/12/26: «los mismos permisos que el balance» (<see cref="PermisoVerContabilidad"/>).</summary>
        public const string MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES = PermisoVerContabilidad.MENSAJE_SIN_PERMISO;

        /// <summary>Sustituible en tests: ¿el usuario tiene su fila propia de Informes.VerContabilidad = «1»? (por defecto, ParametrosUsuario).</summary>
        internal Func<string, bool> TienePermisoVerContabilidad { get; set; } = PermisoVerContabilidad.TienePermisoPropio;

        /// <summary>Sustituible en tests: el servicio de la cuenta de explotación por sedes (por defecto, el SQL de verdad).</summary>
        internal Func<IServicioCuentaExplotacionSedes> CrearServicioCuentaExplotacionSedes { get; set; } =
            () => new ServicioCuentaExplotacionSedes(new LectorCuentaExplotacionSedesSql());

        /// <summary>
        /// Carlos 02/12/26: la cuenta de explotación por sedes (Algete, Reina, Alcobendas) del periodo, con el cuadre contra la contabilidad,
        /// las cuentas sin clasificar y las que cuentan dos veces. Ejecuta Infraestructure/Informes/CuentaExplotacionSedes.sql (la fuente de
        /// verdad) como un único lote. Fechas como el balance (desde/hasta); como mucho 3 años. Permiso: el del balance (Carlos 02/12/26:
        /// Dirección, Informática y quien tenga su fila propia de Informes.VerContabilidad = «1»; <see cref="PermisoVerContabilidad"/>).
        /// GET api/Informes/CuentaExplotacionSedes?desde=2026-01-01&amp;hasta=2026-10-31[&amp;separarCursos=false]
        /// </summary>
        [HttpGet]
        [Route("api/Informes/CuentaExplotacionSedes")]
        [CerradoAClientesTienda]
        [ResponseType(typeof(CuentaExplotacionSedesDTO))]
        public async Task<IHttpActionResult> GetCuentaExplotacionSedes(DateTime? desde = null, DateTime? hasta = null, bool separarCursos = true)
        {
            (IHttpActionResult error, CuentaExplotacionSedesDTO informe) = await LeerCuentaExplotacionSedes(desde, hasta, separarCursos)
                .ConfigureAwait(false);
            return error ?? Ok(informe);
        }

        /// <summary>
        /// Carlos 02/12/26: el mismo informe en PDF, para el botón de la cinta de Nesto (como Balance/Pdf). Mismo permiso, mismas fechas y
        /// mismos 400 que el JSON (los dos pasan por <see cref="LeerCuentaExplotacionSedes"/>).
        /// GET api/Informes/CuentaExplotacionSedes/Pdf?desde=2026-01-01&amp;hasta=2026-10-31[&amp;separarCursos=false]
        /// </summary>
        [HttpGet]
        [Route("api/Informes/CuentaExplotacionSedes/Pdf")]
        [CerradoAClientesTienda]
        public async Task<IHttpActionResult> GetCuentaExplotacionSedesPdf(DateTime? desde = null, DateTime? hasta = null, bool separarCursos = true)
        {
            (IHttpActionResult error, CuentaExplotacionSedesDTO informe) = await LeerCuentaExplotacionSedes(desde, hasta, separarCursos)
                .ConfigureAwait(false);
            if (error != null)
            {
                return error;
            }
            var result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneradorPdfCuentaExplotacionSedes().GenerarPdf(informe)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return ResponseMessage(result);
        }

        /// <summary>EL ÚNICO PUNTO del permiso y de las fechas, para el JSON y el PDF: o la respuesta de error (403/400) o el informe.</summary>
        private async Task<(IHttpActionResult Error, CuentaExplotacionSedesDTO Informe)> LeerCuentaExplotacionSedes(
            DateTime? desde, DateTime? hasta, bool separarCursos)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return (Content(HttpStatusCode.Forbidden, ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA), null);
            }
            if (!PuedeVerCuentaExplotacionSedes())
            {
                return (Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES), null);
            }
            string error = ServicioCuentaExplotacionSedes.Validar(desde, hasta);
            if (error != null)
            {
                return (BadRequest(error), null);
            }
            CuentaExplotacionSedesDTO informe = await CrearServicioCuentaExplotacionSedes()
                .Leer(desde.Value.Date, hasta.Value.Date, separarCursos)
                .ConfigureAwait(false);
            return (null, informe);
        }

        /// <summary>
        /// Carlos 02/12/26: si el usuario puede ver la cuenta de explotación por sedes, para que Nesto decida si enseña el botón. El mismo
        /// permiso que el JSON y el PDF (<see cref="PuedeVerCuentaExplotacionSedes"/>). Cliente de la tienda: false.
        /// GET api/Informes/CuentaExplotacionSedes/PuedeVer
        /// </summary>
        [HttpGet]
        [Route("api/Informes/CuentaExplotacionSedes/PuedeVer")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeVerCuentaExplotacionSedes()
        {
            return Ok(PuedeVerCuentaExplotacionSedes());
        }

        /// <summary>EL ÚNICO PUNTO del permiso (JSON, PDF y PuedeVer).</summary>
        private bool PuedeVerCuentaExplotacionSedes()
        {
            return PermisoVerContabilidad.PuedeVer(User, TienePermisoVerContabilidad);
        }
    }
}
