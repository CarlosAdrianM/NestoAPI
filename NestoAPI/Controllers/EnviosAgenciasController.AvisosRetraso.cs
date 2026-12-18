using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.AvisosRetraso;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Avisos al cliente de envíos retrasados, EN SOMBRA (18/12/26): ver lo que se habría avisado y ensayar el cálculo de hoy. Nada de esto
    /// manda correos, push ni campana. Dirección, Informática y quien puede abonar un envío (<see cref="PermisosDevueltos.PuedeAbonarEnvio"/>);
    /// el resto, 403. Cerrado a los clientes de la tienda.
    /// </summary>
    public partial class EnviosAgenciasController
    {
        internal const string MENSAJE_SIN_PERMISO_AVISOS_RETRASO =
            "Los avisos de retraso solo los pueden ver Dirección, Informática y quien puede abonar envíos.";
        internal const int DIAS_MAXIMO_LISTA_AVISOS_RETRASO = 92;

        private ServicioAvisosRetrasoSombra servicioAvisosRetraso;

        /// <summary>Perezoso e inyectable para los tests.</summary>
        internal ServicioAvisosRetrasoSombra ServicioAvisosRetraso
        {
            get => servicioAvisosRetraso ?? (servicioAvisosRetraso = new ServicioAvisosRetrasoSombra(new DatosAvisosRetrasoSql(db),
                new RepositorioAvisosRetrasoSombra(db), JobsFestivos.EsFestivoAlgete, () => DateTime.Now));
            set => servicioAvisosRetraso = value;
        }

        internal static bool PuedeVerAvisosRetraso(IPrincipal usuario)
            => usuario?.Identity?.IsAuthenticated == true
               && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                   || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                   || PermisosDevueltos.PuedeAbonarEnvio(usuario));

        /// <summary>
        /// Lo apuntado en la sombra entre dos días (por defecto, los últimos 7; como mucho 92): el modo del interruptor (y si «Encendido» se
        /// trata como Sombra), resumen por día y agencia (con los de la tienda online aparte) y cada aviso con su texto.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/AvisosRetraso/Sombra")]
        [ResponseType(typeof(AvisosRetrasoSombraDTO))]
        public async Task<IHttpActionResult> GetAvisosRetrasoSombra(DateTime? desde = null, DateTime? hasta = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PuedeVerAvisosRetraso(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = MENSAJE_SIN_PERMISO_AVISOS_RETRASO });
            }
            DateTime fin = (hasta ?? DateTime.Today).Date;
            DateTime inicio = (desde ?? fin.AddDays(-6)).Date;
            if (inicio > fin)
            {
                return BadRequest("La fecha «desde» no puede ser posterior a «hasta».");
            }
            if ((fin - inicio).TotalDays > DIAS_MAXIMO_LISTA_AVISOS_RETRASO)
            {
                return BadRequest($"Pida como mucho {DIAS_MAXIMO_LISTA_AVISOS_RETRASO} días de una vez.");
            }
            return Ok(await ServicioAvisosRetraso.ListarAsync(inicio, fin, InterruptorAvisoRetraso.Modo()));
        }

        /// <summary>
        /// Calcula los avisos de hoy. <c>ensayo</c> (por defecto true) solo dice lo que se apuntaría, con los que quedan fuera y su motivo; sin
        /// ensayo, los apunta en la tabla de la sombra como el job (nunca manda nada). Con el interruptor «Apagado», solo el ensayo.
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/AvisosRetraso/Sombra/Calcular")]
        [ResponseType(typeof(ResultadoCalculoAvisosRetrasoDTO))]
        public async Task<IHttpActionResult> PostCalcularAvisosRetrasoSombra(bool ensayo = true)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PuedeVerAvisosRetraso(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = MENSAJE_SIN_PERMISO_AVISOS_RETRASO });
            }
            return Ok(await ServicioAvisosRetraso.CalcularAsync(ensayo, InterruptorAvisoRetraso.Modo(),
                UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }
    }
}
