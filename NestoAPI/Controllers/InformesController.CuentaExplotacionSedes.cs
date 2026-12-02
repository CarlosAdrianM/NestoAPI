using System;
using System.Net;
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
        public const string MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES =
            "La cuenta de explotación por sedes solo la pueden ver Dirección, Administración e Informática.";

        /// <summary>Sustituible en tests: el servicio de la cuenta de explotación por sedes (por defecto, el SQL de verdad).</summary>
        internal Func<IServicioCuentaExplotacionSedes> CrearServicioCuentaExplotacionSedes { get; set; } =
            () => new ServicioCuentaExplotacionSedes(new LectorCuentaExplotacionSedesSql());

        /// <summary>
        /// Carlos 02/12/26: la cuenta de explotación por sedes (Algete, Reina, Alcobendas) del periodo, con el cuadre contra la contabilidad,
        /// las cuentas sin clasificar y las que cuentan dos veces. Ejecuta Infraestructure/Informes/CuentaExplotacionSedes.sql (la fuente de
        /// verdad) como un único lote. Fechas como el balance (desde/hasta); como mucho 3 años. Dirección, Administración e Informática.
        /// GET api/Informes/CuentaExplotacionSedes?desde=2026-01-01&amp;hasta=2026-10-31[&amp;separarCursos=false]
        /// </summary>
        [HttpGet]
        [Route("api/Informes/CuentaExplotacionSedes")]
        [CerradoAClientesTienda]
        [ResponseType(typeof(CuentaExplotacionSedesDTO))]
        public async Task<IHttpActionResult> GetCuentaExplotacionSedes(DateTime? desde = null, DateTime? hasta = null, bool separarCursos = true)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return Content(HttpStatusCode.Forbidden, ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA);
            }
            if (!PuedeVerCuentaExplotacionSedes())
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES);
            }
            string error = ServicioCuentaExplotacionSedes.Validar(desde, hasta);
            if (error != null)
            {
                return BadRequest(error);
            }
            CuentaExplotacionSedesDTO informe = await CrearServicioCuentaExplotacionSedes()
                .Leer(desde.Value.Date, hasta.Value.Date, separarCursos)
                .ConfigureAwait(false);
            return Ok(informe);
        }

        private bool PuedeVerCuentaExplotacionSedes()
        {
            return User != null && (User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                || User.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA));
        }
    }
}
