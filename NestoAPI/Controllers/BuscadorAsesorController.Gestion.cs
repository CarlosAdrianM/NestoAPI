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
    /// Las propuestas de criterio por votos, el trivial de la espera y la supervisión del asesor (18/12/26; docs/claude/buscador.md). Lo de
    /// los jugadores lo puede cualquier empleado que «Puede»; la supervisión, solo Dirección e Informática. Cerrado a los clientes de la
    /// tienda por el filtro de la clase. Sin Scripts/BuscadorAsesorGestion.sql: 503 BUSCADOR_ASESOR_GESTION_SIN_TABLAS (salvo
    /// FueraDelMarcador, que no lo necesita, y el trivial y el contador, que contestan «nada»).
    /// </summary>
    public partial class BuscadorAsesorController
    {
        public const int TAMANO_PROPUESTAS_MAXIMO = 200;
        public const int DIAS_PROPUESTAS_POR_DEFECTO = 90;

        /// <summary>El servicio de la gestión (sustituible en las pruebas); null = no disponible.</summary>
        internal Func<ServicioGestionAsesor> Gestion { get; set; }
        internal IProgramadorGestionAsesor ProgramadorGestion { get; set; }

        /// <summary>Tras una valoración del juego: el job que redacta sus propuestas. Nunca hace fallar la valoración.</summary>
        private void EncolarPropuestas(int mensaje)
        {
            try
            {
                ProgramadorGestion?.EncolarPropuestas(mensaje);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se ha podido encolar la redacción de propuestas: " + ex.Message, ex));
            }
        }

        private IHttpActionResult SoloGestion() => EsGestion ? null : Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);

        // ------------------------------------------------------------------------------------------------ Validar (jugadores)

        // GET api/Buscador/Asesor/Validaciones/Siguiente[?otra=true]
        /// <summary>La carta «¿Está de acuerdo con esta afirmación?» (neutra y anónima); 204 si no hay ninguna.</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Validaciones/Siguiente")]
        [ResponseType(typeof(CartaValidacionAsesorDTO))]
        public async Task<IHttpActionResult> GetValidacionSiguiente(bool otra = false)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () =>
            {
                CartaValidacionAsesorDTO carta = await Gestion().SiguienteAsync(Usuario, otra).ConfigureAwait(false);
                return carta == null ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : Ok(carta);
            }).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Validaciones/{id}/Voto {Voto, Motivo, Origen}
        [HttpPost]
        [Route("api/Buscador/Asesor/Validaciones/{id:int}/Voto")]
        [ResponseType(typeof(RespuestaVotoAsesorDTO))]
        public async Task<IHttpActionResult> PostValidacionVoto(int id, [FromBody] PeticionVotoAsesorDTO peticion)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().VotarAsync(id, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Validaciones/{id}/Saltar
        /// <summary>El trivial de esa afirmación se queda sin contestar (cuenta como saltado). 204.</summary>
        [HttpPost]
        [Route("api/Buscador/Asesor/Validaciones/{id:int}/Saltar")]
        public async Task<IHttpActionResult> PostValidacionSaltar(int id)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () =>
            {
                await Gestion().SaltarAsync(id, Usuario).ConfigureAwait(false);
                return StatusCode(HttpStatusCode.NoContent);
            }).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Validaciones/Pendientes/Cuantas
        [HttpGet]
        [Route("api/Buscador/Asesor/Validaciones/Pendientes/Cuantas")]
        [ResponseType(typeof(CuantasAsesorDTO))]
        public async Task<IHttpActionResult> GetValidacionesCuantas()
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().CuantasAsync(Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Trivial[?idPeticion=]
        /// <summary>El trivial de la espera: Nesto lo pide a la vez que pregunta. 204 si no toca (o falta el script).</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Trivial")]
        [ResponseType(typeof(TrivialAsesorDTO))]
        public async Task<IHttpActionResult> GetTrivial(string idPeticion = null)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () =>
            {
                TrivialAsesorDTO t = await Gestion().TrivialAsync(Usuario).ConfigureAwait(false);
                return t == null ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : Ok(t);
            }).ConfigureAwait(false);
        }

        // ------------------------------------------------------------------------------------------------ Supervisión (Dirección e Informática)

        // GET api/Buscador/Asesor/Propuestas?estado=&tipo=&seguridad=&desde=&hasta=&pagina=&tamano=
        [HttpGet]
        [Route("api/Buscador/Asesor/Propuestas")]
        [ResponseType(typeof(PaginaPropuestasAsesorDTO))]
        public async Task<IHttpActionResult> GetPropuestas(string estado = null, string tipo = null, bool? seguridad = null, DateTime? desde = null,
            DateTime? hasta = null, int pagina = 1, int tamano = 50)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            string e = null;
            if (!string.IsNullOrWhiteSpace(estado) && !string.Equals(estado.Trim(), "Todas", StringComparison.OrdinalIgnoreCase))
            {
                e = EstadosPropuestaAsesor.Normalizar(estado);
                if (e == null)
                {
                    return BadRequest("El estado tiene que ser EnVotacion, SinRedactar, Aceptada, Rechazada o Todas.");
                }
            }
            string t = null;
            if (!string.IsNullOrWhiteSpace(tipo))
            {
                t = TiposAportacionAsesor.Normalizar(tipo);
                if (t == null)
                {
                    return BadRequest("El tipo tiene que ser EchaEnFalta, NoEncaja, Recomendaria, FaltaPreguntar o Dano.");
                }
            }
            if (pagina < 1 || tamano < 1 || tamano > TAMANO_PROPUESTAS_MAXIMO)
            {
                return BadRequest($"La página empieza en 1 y el tamaño va de 1 a {TAMANO_PROPUESTAS_MAXIMO}.");
            }
            DateTime h = (hasta ?? DateTime.Today).Date.AddDays(1);
            DateTime d = (desde ?? h.AddDays(-DIAS_PROPUESTAS_POR_DEFECTO)).Date;
            if (d >= h)
            {
                return BadRequest("La fecha desde tiene que ser anterior a la fecha hasta.");
            }
            FiltroPropuestasAsesor f = new FiltroPropuestasAsesor { Estado = e, Tipo = t, Seguridad = seguridad, Desde = d, HastaExclusive = h, Pagina = pagina, Tamano = tamano };
            return await Atender(async () => Ok(await Gestion().PropuestasAsync(f).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Propuestas/{id}/Forzar {Decision, Motivo, Ensayo, Criterio?}
        [HttpPost]
        [Route("api/Buscador/Asesor/Propuestas/{id:int}/Forzar")]
        [ResponseType(typeof(ResultadoForzarAsesorDTO))]
        public async Task<IHttpActionResult> PostPropuestaForzar(int id, [FromBody] PeticionForzarAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            if (peticion == null)
            {
                return BadRequest("Falta la petición: Decision y Motivo.");
            }
            return await Atender(async () => Ok(await Gestion().ForzarAsync(id, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Propuestas/{id}/Redactar {Ensayo}
        [HttpPost]
        [Route("api/Buscador/Asesor/Propuestas/{id:int}/Redactar")]
        [ResponseType(typeof(ResultadoRedactarAsesorDTO))]
        public async Task<IHttpActionResult> PostPropuestaRedactar(int id, [FromBody] PeticionRedactarAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            bool ensayo = peticion?.Ensayo ?? true;
            return await Atender(async () => Ok(await Gestion().RedactarAsync(id, Usuario, ensayo, false).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // PUT api/Buscador/Asesor/Propuestas/{id}/Criterio {Pregunta, Texto, Productos, Seguridad, Aviso, Motivo}
        /// <summary>Corregir la redacción de una propuesta sin decidir (los votos se quedan). Devuelve la propuesta como en la lista.</summary>
        [HttpPut]
        [Route("api/Buscador/Asesor/Propuestas/{id:int}/Criterio")]
        [ResponseType(typeof(PropuestaSupervisionAsesorDTO))]
        public async Task<IHttpActionResult> PutPropuestaCriterio(int id, [FromBody] PeticionCorregirCriterioAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().CorregirPropuestaAsync(id, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Votantes
        [HttpGet]
        [Route("api/Buscador/Asesor/Votantes")]
        [ResponseType(typeof(List<VotanteAsesorDTO>))]
        public async Task<IHttpActionResult> GetVotantes()
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().VotantesAsync().ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Criterios?origen=Juego
        [HttpGet]
        [Route("api/Buscador/Asesor/Criterios")]
        [ResponseType(typeof(List<CriterioJuegoAsesorDTO>))]
        public async Task<IHttpActionResult> GetCriterios(string origen = null)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().CriteriosAsync(origen).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Criterios/{clave}/Activo {Activo, Motivo}
        [HttpPost]
        [Route("api/Buscador/Asesor/Criterios/{clave}/Activo")]
        [ResponseType(typeof(ResultadoCriterioAsesorDTO))]
        public async Task<IHttpActionResult> PostCriterioActivo(string clave, [FromBody] PeticionActivoCriterioAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().ActivoCriterioAsync(clave, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // PUT api/Buscador/Asesor/Criterios/{clave} {Pregunta, Texto, Productos, Seguridad, Aviso, Motivo}
        [HttpPut]
        [Route("api/Buscador/Asesor/Criterios/{clave}")]
        [ResponseType(typeof(ResultadoCriterioAsesorDTO))]
        public async Task<IHttpActionResult> PutCriterio(string clave, [FromBody] PeticionCorregirCriterioAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().CorregirCriterioAsync(clave, Usuario, peticion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Aportaciones/Probar {Mensaje}
        [HttpPost]
        [Route("api/Buscador/Asesor/Aportaciones/Probar")]
        [ResponseType(typeof(ResultadoProbarAsesorDTO))]
        public async Task<IHttpActionResult> PostProbar([FromBody] PeticionProbarAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            if (peticion == null || peticion.Mensaje <= 0)
            {
                return BadRequest("Diga qué mensaje quiere probar.");
            }
            return await Atender(async () => Ok(await Gestion().ProbarAsync(peticion.Mensaje, Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Retos?estado=Todos|Aptos|NoAptos|AMano&pagina=&tamano=
        [HttpGet]
        [Route("api/Buscador/Asesor/Retos")]
        [ResponseType(typeof(PaginaRetosAsesorDTO))]
        public async Task<IHttpActionResult> GetRetos(string estado = "Todos", int pagina = 1, int tamano = 50)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            if (pagina < 1 || tamano < 1 || tamano > TAMANO_PROPUESTAS_MAXIMO)
            {
                return BadRequest($"La página empieza en 1 y el tamaño va de 1 a {TAMANO_PROPUESTAS_MAXIMO}.");
            }
            return await Atender(async () => Ok(await Gestion().RetosAsync(estado, pagina, tamano).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Juego/FueraDelMarcador
        [HttpGet]
        [Route("api/Buscador/Asesor/Juego/FueraDelMarcador")]
        [ResponseType(typeof(FueraDelMarcadorAsesorDTO))]
        public IHttpActionResult GetFueraDelMarcador()
        {
            IHttpActionResult no = SoloGestion();
            return no ?? Ok(Gestion().FueraDelMarcador());
        }

        // PUT api/Buscador/Asesor/Juego/FueraDelMarcador {Usuarios, Motivo}
        [HttpPut]
        [Route("api/Buscador/Asesor/Juego/FueraDelMarcador")]
        [ResponseType(typeof(FueraDelMarcadorAsesorDTO))]
        public async Task<IHttpActionResult> PutFueraDelMarcador([FromBody] FueraDelMarcadorAsesorDTO peticion)
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().GuardarFueraDelMarcadorAsync(peticion, Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Gestion/Resumen
        [HttpGet]
        [Route("api/Buscador/Asesor/Gestion/Resumen")]
        [ResponseType(typeof(ResumenGestionAsesorDTO))]
        public async Task<IHttpActionResult> GetGestionResumen()
        {
            IHttpActionResult no = SoloGestion();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await Gestion().ResumenAsync().ConfigureAwait(false))).ConfigureAwait(false);
        }
    }
}
