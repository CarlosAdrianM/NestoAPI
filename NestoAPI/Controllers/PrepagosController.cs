using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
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
    [Infraestructure.Seguridad.CerradoAClientesTienda] // NestoAPI#190: nada de esto es para los clientes de la tienda
    public class PrepagosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Administración, Dirección o Informática pueden ver los prepagos huérfanos.";
        public const string MENSAJE_NO_SE_PUEDE_LEER = "No se han podido leer los prepagos huérfanos ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";

        private readonly Func<ConsultaPrepagosHuerfanos> consulta;
        private readonly Func<ConsultaPrepagosCanalExterno> consultaCanalExterno;

        public PrepagosController() : this(null)
        {
        }

        internal PrepagosController(Func<ConsultaPrepagosHuerfanos> consulta, Func<ConsultaPrepagosCanalExterno> consultaCanalExterno = null)
        {
            this.consulta = consulta;
            this.consultaCanalExterno = consultaCanalExterno;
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

        public const string MENSAJE_SIN_PERMISO_CANAL_EXTERNO = "Solo Administración, Dirección o Informática pueden consultar los prepagos de los pedidos de Amazon.";
        public const string MENSAJE_NO_SE_PUEDE_LEER_CANAL_EXTERNO = "No se han podido leer los prepagos de los pedidos de Amazon ahora mismo. Inténtelo de nuevo en unos minutos y, si sigue, avise a Informática.";

        // POST api/Prepagos/CanalExterno/Buscar   { "Empresa": "1", "AmazonOrderIds": ["406-1234567-1234567", "FBA 171-…"], "Meses": 12 }
        /// <summary>
        /// Diferencia de cambio de Amazon (Carlos 03/12/26): SOLO LECTURA. El prepago en euros de cada AmazonOrderId (suma de los prepagos
        /// cuyo concepto contiene el OrderId, con o sin «FBA »), con los que no tienen ninguno y los que tienen más de uno. POST porque son
        /// cientos de ids (como mucho <see cref="ReglaPrepagosCanalExterno.MAXIMO_IDS"/>). Mismo permiso que el resto de Prepagos.
        /// </summary>
        [HttpPost]
        [Route("api/Prepagos/CanalExterno/Buscar")]
        [ResponseType(typeof(RespuestaPrepagosCanalExternoDTO))]
        public IHttpActionResult BuscarPrepagosCanalExterno([FromBody] PeticionPrepagosCanalExternoDTO peticion)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CANAL_EXTERNO);
            }
            try
            {
                if (consultaCanalExterno != null)
                {
                    return Responder(consultaCanalExterno(), peticion);
                }
                using (var db = new NVEntities())
                {
                    return Responder(new ConsultaPrepagosCanalExterno(new LectorPrepagosCanalExternoSql(db)), peticion);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos de canal externo] POST api/Prepagos/CanalExterno/Buscar " +
                    $"({peticion?.AmazonOrderIds?.Count ?? 0} ids): {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError, MENSAJE_NO_SE_PUEDE_LEER_CANAL_EXTERNO);
            }
        }

        public const string MENSAJE_ERROR_PASAR_AL_EXTRACTO = "No se ha podido pasar el prepago al extracto: no se ha contabilizado ni quitado nada.";

        /// <summary>Para los tests: el servicio (null = el de verdad con su contexto).</summary>
        internal Func<ServicioPrepagoAlExtracto> ServicioPasarAlExtracto { get; set; }

        // POST api/Prepagos/118555/PasarAlExtracto   { "Ensayo": true }
        /// <summary>
        /// Carlos 21/12/26: contabiliza un prepago sin facturar como cobro a cuenta del cliente (asiento en _CobrosTPV, cliente al Haber y
        /// la cuenta del prepago al Debe, «S/Pago pedido N …» con el pedido de documento: el saldo queda reservado a ese pedido) y lo quita
        /// del pedido, todo o nada. Ensayo por defecto (también sin cuerpo): dice lo que haría sin escribir nada.
        /// </summary>
        [HttpPost]
        [Route("api/Prepagos/{id:int}/PasarAlExtracto")]
        [ResponseType(typeof(ResultadoPrepagoAlExtractoDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PasarAlExtracto(int id, [FromBody] PeticionPrepagoAlExtractoDTO peticion)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, ReglaPrepagoAlExtracto.MENSAJE_SIN_PERMISO);
            }
            bool ensayo = peticion?.Ensayo ?? true;
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "API");
            NVEntities db = null;
            try
            {
                ServicioPrepagoAlExtracto servicio;
                if (ServicioPasarAlExtracto != null)
                {
                    servicio = ServicioPasarAlExtracto();
                }
                else
                {
                    db = new NVEntities();
                    db.Database.CommandTimeout = 120;
                    servicio = new ServicioPrepagoAlExtracto(new RepositorioPrepagoAlExtractoSql(db));
                }
                return Ok(await servicio.Pasar(id, ensayo, usuario).ConfigureAwait(true));
            }
            catch (PrepagoAlExtractoException no)
            {
                return Content(no.Estado, new { codigo = no.Codigo, mensaje = no.Message, Message = no.Message });
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepago al extracto] POST api/Prepagos/{id}/PasarAlExtracto (ensayo {ensayo}, {usuario}): " +
                    $"deshecho, ni asiento ni borrado: {ex.Message}", ex));
                // Lo útil de la cadena (p. ej. el periodo cerrado de prdContabilizar), sin el ruido de transacciones
                string detalle = string.Join(" ", Infraestructure.Exceptions.MensajesErrorSql.LineasUtiles(
                    Infraestructure.Exceptions.MensajesErrorSql.TextoDeLaCadena(ex)).Distinct());
                return Content(HttpStatusCode.BadRequest, new
                {
                    codigo = "PREPAGO_AL_EXTRACTO_ERROR",
                    mensaje = MENSAJE_ERROR_PASAR_AL_EXTRACTO + (string.IsNullOrWhiteSpace(detalle) ? string.Empty : " " + detalle),
                    Message = MENSAJE_ERROR_PASAR_AL_EXTRACTO + (string.IsNullOrWhiteSpace(detalle) ? string.Empty : " " + detalle)
                });
            }
            finally
            {
                db?.Dispose();
            }
        }

        private IHttpActionResult Responder(ConsultaPrepagosCanalExterno consulta, PeticionPrepagosCanalExternoDTO peticion)
        {
            RespuestaPrepagosCanalExternoDTO respuesta = consulta.Buscar(peticion, DateTime.Today, out string motivo);
            return motivo != null ? (IHttpActionResult)BadRequest(motivo) : Ok(respuesta);
        }
    }
}
