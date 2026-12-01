using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Medida 2 de los prepagos (Carlos, Dirección, 01/12/26): los prepagos huérfanos a demanda, SOLO LECTURA (Administración, Dirección e
    /// Informática). Lo mismo que avisa el job diario <see cref="VigilantePrepagosHuerfanosJobsService"/>, pero todos, avisados o no.
    /// </summary>
    [Authorize]
    public class PrepagosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Administración, Dirección o Informática pueden ver los prepagos huérfanos.";
        public const string MENSAJE_NO_SE_PUEDE_LEER = "No se han podido leer los prepagos huérfanos ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";

        private readonly Func<ConsultaPrepagosHuerfanos> consulta;

        public PrepagosController() : this(null)
        {
        }

        internal PrepagosController(Func<ConsultaPrepagosHuerfanos> consulta)
        {
            this.consulta = consulta;
        }

        internal static bool PuedeVer(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        // GET api/Prepagos/Huerfanos
        [HttpGet]
        [Route("api/Prepagos/Huerfanos")]
        [ResponseType(typeof(List<PrepagoHuerfanoDTO>))]
        public IHttpActionResult GetHuerfanos()
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            try
            {
                if (consulta != null)
                {
                    return Ok(consulta().Huerfanos(DateTime.Now));
                }
                using (var db = new NVEntities())
                {
                    return Ok(new ConsultaPrepagosHuerfanos(new LectorPrepagosHuerfanosSql(db)).Huerfanos(DateTime.Now));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos huérfanos] GET api/Prepagos/Huerfanos: {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError, MENSAJE_NO_SE_PUEDE_LEER);
            }
        }
    }
}
