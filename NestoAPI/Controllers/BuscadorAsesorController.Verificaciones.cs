using NestoAPI.Infraestructure.Buscador.Asesor;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Verificar jugando las respuestas a las dudas (Carlos 30/12/26; docs/claude/buscador.md). Jugar, cualquier empleado que «Puede»; el
    /// resumen, Dirección e Informática; las que están en revisión, además las formadoras. Cerrado a los clientes de la tienda por el filtro de la
    /// clase. Sin Scripts/BuscadorAsesorVerificaciones.sql: 503 BUSCADOR_ASESOR_VERIFICACIONES_SIN_TABLAS.
    /// </summary>
    public partial class BuscadorAsesorController
    {
        /// <summary>El servicio de las verificaciones (sustituible en las pruebas).</summary>
        internal Func<ServicioVerificacionesAsesor> Verificaciones { get; set; }

        // GET api/Buscador/Asesor/Verificaciones/Siguiente[?mezcla=true][&salvo=123]
        /// <summary>La carta «¿Es correcta esta respuesta?»; 204 si no hay ninguna (o, con mezcla, si ahora toca un reto).</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Verificaciones/Siguiente")]
        [ResponseType(typeof(CartaVerificacionAsesorDTO))]
        public async Task<IHttpActionResult> GetVerificacionSiguiente(bool mezcla = false, int? salvo = null)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () =>
            {
                CartaVerificacionAsesorDTO carta = await Verificaciones().SiguienteAsync(Usuario, mezcla, salvo).ConfigureAwait(false);
                return carta == null ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : Ok(carta);
            }).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Verificaciones/{mensaje}/Votar {Voto: Si|No|EnParte|NoLoSe, Motivo}
        [HttpPost]
        [Route("api/Buscador/Asesor/Verificaciones/{mensaje:int}/Votar")]
        [ResponseType(typeof(RespuestaVerificacionAsesorDTO))]
        public async Task<IHttpActionResult> PostVerificacionVotar(int mensaje, [FromBody] PeticionVerificacionAsesorDTO peticion)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Verificaciones().VotarAsync(mensaje, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Verificaciones/Resumen
        [HttpGet]
        [Route("api/Buscador/Asesor/Verificaciones/Resumen")]
        [ResponseType(typeof(ResumenVerificacionesAsesorDTO))]
        public async Task<IHttpActionResult> GetVerificacionesResumen()
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Verificaciones().ResumenAsync().ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Verificaciones/EnRevision[?estado=]
        /// <summary>Las respuestas en revisión (u otro estado) con los votos y sus motivos: Dirección, Informática y las formadoras.</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Verificaciones/EnRevision")]
        [ResponseType(typeof(List<VerificacionAsesorDTO>))]
        public async Task<IHttpActionResult> GetVerificacionesEnRevision(string estado = null)
        {
            IHttpActionResult no = EsGestion ? null : SoloFormadoras();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Verificaciones().ListaAsync(estado).ConfigureAwait(false))).ConfigureAwait(false);
        }
    }
}
