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
    /// Las dudas técnicas para formadoras (Carlos 29/12/26; docs/claude/buscador.md) y los apuntes del libro de puntos de quien pregunta. Crear
    /// y listar, Dirección e Informática; contestar, solo las formadoras (Buscador.Asesor.Dudas.Formadoras; sin fila, nadie). Cerrado a los
    /// clientes de la tienda por el filtro de la clase. Sin Scripts/BuscadorAsesorDudas.sql: 503 BUSCADOR_ASESOR_DUDAS_SIN_TABLAS.
    /// </summary>
    public partial class BuscadorAsesorController
    {
        public const string MENSAJE_SOLO_FORMADORAS = "Las dudas técnicas del asesor solo las contestan las formadoras.";

        /// <summary>El servicio de las dudas (sustituible en las pruebas).</summary>
        internal Func<ServicioDudasAsesor> Dudas { get; set; }

        private IHttpActionResult SoloFormadoras() => NoPuede()
            ?? ((parametros.Dudas()?.EsFormadora(Usuario) ?? false) ? null : Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_FORMADORAS));

        // POST api/Buscador/Asesor/Dudas {CriterioA, CriterioB?, Pregunta}
        [HttpPost]
        [Route("api/Buscador/Asesor/Dudas")]
        [ResponseType(typeof(ResultadoCrearDudaTecnicaDTO))]
        public async Task<IHttpActionResult> PostDuda([FromBody] PeticionCrearDudaTecnicaDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Dudas().CrearAsync(peticion, Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Dudas[?estado=Pendiente|Decidida|EnDesacuerdo|Todas]
        [HttpGet]
        [Route("api/Buscador/Asesor/Dudas")]
        [ResponseType(typeof(List<DudaTecnicaSupervisionDTO>))]
        public async Task<IHttpActionResult> GetDudas(string estado = null)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Dudas().ListaAsync(estado).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Dudas/SoyFormadora
        /// <summary>Para saber si se enseña la carta. Quien no es formadora recibe un 200 con EsFormadora false, no un 403.</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Dudas/SoyFormadora")]
        [ResponseType(typeof(SoyFormadoraAsesorDTO))]
        public async Task<IHttpActionResult> GetSoyFormadora()
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Dudas().SoyFormadoraAsync(Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Dudas/Pendientes
        [HttpGet]
        [Route("api/Buscador/Asesor/Dudas/Pendientes")]
        [ResponseType(typeof(List<CartaDudaTecnicaDTO>))]
        public async Task<IHttpActionResult> GetDudasPendientes()
        {
            IHttpActionResult no = SoloFormadoras();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Dudas().PendientesAsync(Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Dudas/{id}/Respuesta {Respuesta, Explicacion}
        [HttpPost]
        [Route("api/Buscador/Asesor/Dudas/{id:int}/Respuesta")]
        [ResponseType(typeof(ResultadoRespuestaDudaTecnicaDTO))]
        public async Task<IHttpActionResult> PostDudaRespuesta(int id, [FromBody] PeticionRespuestaDudaTecnicaDTO peticion)
        {
            IHttpActionResult no = SoloFormadoras();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Dudas().ContestarAsync(id, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Puntos/Mios
        /// <summary>Los últimos apuntes de quien pregunta, con el motivo de los de las dudas técnicas. Los negativos siempre salen.</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Puntos/Mios")]
        [ResponseType(typeof(List<ApuntePuntosAsesorDTO>))]
        public async Task<IHttpActionResult> GetPuntosMios()
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await juego().ApuntesAsync(Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }
    }
}
