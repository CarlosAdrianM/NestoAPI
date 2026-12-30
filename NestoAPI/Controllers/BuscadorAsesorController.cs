using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class PeticionVectoresAsesorDTO
    {
        public bool Ensayo { get; set; } = true;
    }

    /// <summary>
    /// El asesor del buscador («Modo IA»): contesta preguntas de producto con lo que dicen nuestras fichas y criterios (ver
    /// docs/claude/buscador.md). Es aparte de GET api/buscador (Lucene, público), que no cambia. Quién puede preguntar lo dice el
    /// interruptor Buscador.Asesor (<see cref="ReglaPermisosAsesor"/>); los clientes de la tienda, solo con el suyo propio
    /// (Buscador.Asesor.Clientes, sin fila = cerrado) y con los límites de su nivel del club (<see cref="ReglaLimitesClientesAsesor"/>). La gestión (importar, vectores,
    /// estado y mensajes) es de Dirección e Informática.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public partial class BuscadorAsesorController : ApiController
    {
        public const string MENSAJE_SOLO_GESTION = "Solo Dirección e Informática pueden hacer esto.";
        public const string MENSAJE_PREGUNTA = "Escriba una pregunta de 1.000 caracteres como mucho.";
        public const string MENSAJE_IA = "El asesor no está disponible en este momento. Inténtelo de nuevo en unos minutos.";
        public const string CODIGO_IA = "BUSCADOR_ASESOR_IA_NO_DISPONIBLE";
        public const int TAMANO_PAGINA_MAXIMO = 200;
        private static readonly string[] NOTAS = { "Bien", "Regular", "Mal" };

        private readonly Func<ServicioAsesorBuscador> servicio;
        private readonly IParametrosAsesor parametros;
        private readonly Func<IImportadorAsesor> importador;
        private readonly IProveedorCatalogoAsesor catalogo;
        private readonly Func<ServicioVectoresAsesor> vectores;
        private readonly IProgramadorAsesor programador;
        private readonly Action<Exception> registrar;
        private readonly Func<ServicioJuegoAsesor> juego;
        private readonly IAvisadorPasosAsesor pasos;

        public BuscadorAsesorController()
        {
            parametros = new ParametrosAsesorUsuario();
            catalogo = ProveedorCatalogoAsesor.Instancia;
            servicio = () => new ServicioAsesorBuscador(RepositorioAsesorSql.DesdeConfiguracion(), catalogo, new ClienteIaAsesorOpenAI(), parametros,
                () => LectorDisponiblesProductosSql.DesdeConfiguracion(), fotos: new FotosProductoAlmacen());
            juego = () => new ServicioJuegoAsesor(RepositorioAsesorSql.DesdeConfiguracion(), RepositorioJuegoAsesorSql.DesdeConfiguracion(), catalogo,
                new TarjetasAsesor(() => LectorDisponiblesProductosSql.DesdeConfiguracion(), new FotosProductoAlmacen(), ex => ElmahHelper.Log(ex, "Sistema (asesor)")),
                parametros);
            pasos = new AvisadorPasosAsesor();
            importador = () =>
            {
                NVEntities db = new NVEntities();
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return new ImportadorAsesorSql(db);
            };
            vectores = () => new ServicioVectoresAsesor(RepositorioAsesorSql.DesdeConfiguracion(), new ClienteIaAsesorOpenAI(), catalogo);
            programador = new ProgramadorAsesorHangfire();
            registrar = ex => ElmahHelper.Log(ex);
            ProgramadorGestion = new ProgramadorGestionAsesorHangfire();
            Gestion = () => new ServicioGestionAsesor(RepositorioAsesorSql.DesdeConfiguracion(), RepositorioJuegoAsesorSql.DesdeConfiguracion(),
                RepositorioGestionAsesorSql.DesdeConfiguracion(), catalogo, new ClienteIaAsesorOpenAI(), parametros,
                new TarjetasAsesor(() => LectorDisponiblesProductosSql.DesdeConfiguracion(), new FotosProductoAlmacen(), ex => ElmahHelper.Log(ex, "Sistema (asesor)")),
                new NestoAPI.Infraestructure.Clientes.Embudo.ParametrosEmbudoDiarioEF(), servicio, vectores, ProgramadorGestion);
            Dudas = () => new ServicioDudasAsesor(RepositorioDudasAsesorSql.DesdeConfiguracion(), RepositorioGestionAsesorSql.DesdeConfiguracion(), parametros,
                new ProgramadorDudasAsesorHangfire(), () => Gestion().TrasCambioCriterio());
            Verificaciones = () => new ServicioVerificacionesAsesor(RepositorioVerificacionesAsesorSql.DesdeConfiguracion(), catalogo, parametros,
                new TarjetasAsesor(() => LectorDisponiblesProductosSql.DesdeConfiguracion(), new FotosProductoAlmacen(), ex => ElmahHelper.Log(ex, "Sistema (asesor)")));
        }

        /// <param name="juego">Sin él (pruebas de antes del juego), la valoración va por el camino de siempre y sin puntos.</param>
        internal BuscadorAsesorController(Func<ServicioAsesorBuscador> servicio, IParametrosAsesor parametros, Func<IImportadorAsesor> importador = null,
            IProveedorCatalogoAsesor catalogo = null, Func<ServicioVectoresAsesor> vectores = null, IProgramadorAsesor programador = null,
            Action<Exception> registrar = null, Func<ServicioJuegoAsesor> juego = null, IAvisadorPasosAsesor pasos = null)
        {
            this.juego = juego;
            this.pasos = pasos;
            this.servicio = servicio;
            this.parametros = parametros;
            this.importador = importador;
            this.catalogo = catalogo;
            this.vectores = vectores;
            this.programador = programador;
            this.registrar = registrar ?? (_ => { });
        }

        private string Usuario => User?.Identity?.Name;
        private bool EsGestion => ReglaPermisosAsesor.EsGestion(User);
        private bool EsClienteTienda => ValidadorAccesoCliente.EsClienteTienda(User);
        /// <summary>El cliente del token (claim «cliente»): con un cliente de la tienda es SIEMPRE este, nunca uno que venga en la petición.</summary>
        private string ClienteDelToken => (User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("cliente")?.Value?.Trim();
        /// <summary>
        /// Un token de la tienda (AuthController: lleva «cliente» y «nif»), aunque el claim «cliente» venga vacío: entonces
        /// <see cref="ValidadorAccesoCliente.EsClienteTienda"/> diría que no y se le trataría como a un empleado.
        /// </summary>
        private bool EsTokenTienda
        {
            get
            {
                System.Security.Claims.ClaimsIdentity identidad = User?.Identity as System.Security.Claims.ClaimsIdentity;
                return EsClienteTienda || identidad?.FindFirst("cliente") != null || identidad?.FindFirst("nif") != null;
            }
        }

        /// <summary>
        /// Las acciones abiertas a los clientes de la tienda (Puede, Preguntar y Valoracion) siguen CERRADAS mientras su interruptor
        /// (Buscador.Asesor.Clientes, sin fila = cerrado) no esté encendido: el mismo 403 que pone <see cref="CerradoAClientesTiendaAttribute"/>.
        /// Y también si el token de un cliente de la tienda no trae el claim «cliente»: sin él se le trataría como a un empleado (su tope y
        /// su gasto). Null si se puede seguir.
        /// </summary>
        private IHttpActionResult CerradoAClientes()
        {
            if (!EsTokenTienda || ((parametros.Clientes()?.Abierto ?? false) && !string.IsNullOrWhiteSpace(ClienteDelToken)))
            {
                return null;
            }
            return Request != null
                ? ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Forbidden, ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA))
                : (IHttpActionResult)Content(HttpStatusCode.Forbidden, ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA);
        }

        /// <summary>EL ÚNICO sitio que decide por el modo (Preguntar, Puede, Valoracion, juego, trivial...); la lista solo se lee con «Usuarios».</summary>
        private PuedeAsesorDTO Puede()
        {
            ModoAsesor modo = parametros.Modo();
            return ReglaPermisosAsesor.Puede(modo, User, parametros.Clientes()?.Abierto ?? false,
                modo == ModoAsesor.Usuarios ? parametros.Usuarios() : null);
        }

        private IHttpActionResult Error(HttpStatusCode estado, string codigo, string mensaje) =>
            Content(estado, new Dictionary<string, object>
            {
                ["error"] = new Dictionary<string, object> { ["code"] = codigo, ["message"] = mensaje }
            });

        /// <summary>Lo que es de todos los endpoints: las excepciones del asesor a su código HTTP.</summary>
        private async Task<IHttpActionResult> Atender(Func<Task<IHttpActionResult>> accion)
        {
            try
            {
                return await accion().ConfigureAwait(false);
            }
            catch (AsesorSinTablasException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorSinTablasException.CODIGO, ex.Message);
            }
            catch (AsesorSinDatosException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorSinDatosException.CODIGO, ex.Message);
            }
            catch (AsesorIaException ex)
            {
                registrar(new Exception("[Buscador asesor] OpenAI: " + ex.Message, ex));
                return Error(HttpStatusCode.ServiceUnavailable, CODIGO_IA, MENSAJE_IA);
            }
            catch (AsesorTopeException ex)
            {
                return Error((HttpStatusCode)ex.Estado, ex.Codigo, ex.Message);
            }
            catch (AsesorNoEncontradoException ex)
            {
                return Content(HttpStatusCode.NotFound, ex.Message);
            }
            catch (AsesorJuegoSinTablasException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorJuegoSinTablasException.CODIGO, ex.Message);
            }
            catch (AsesorPeticionInvalidaException ex)
            {
                return Content(HttpStatusCode.BadRequest, ex.Motivo);
            }
            catch (AsesorGestionSinTablasException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorGestionSinTablasException.CODIGO, ex.Message);
            }
            catch (AsesorDudasSinTablasException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorDudasSinTablasException.CODIGO, ex.Message);
            }
            catch (AsesorVerificacionesSinTablasException ex)
            {
                return Error(HttpStatusCode.ServiceUnavailable, AsesorVerificacionesSinTablasException.CODIGO, ex.Message);
            }
            catch (AsesorConflictoException ex)
            {
                return Error(HttpStatusCode.Conflict, ex.Codigo, ex.Message);
            }
        }

        /// <summary>Lo del juego y las conversaciones (solo empleados: el filtro de la clase ya cierra a los clientes): 403 si no «Puede».</summary>
        private IHttpActionResult NoPuede()
        {
            PuedeAsesorDTO puede = Puede();
            return puede.Puede ? null : Content(HttpStatusCode.Forbidden, puede.Motivo);
        }

        // GET api/Buscador/Asesor/Puede
        [HttpGet]
        [Route("api/Buscador/Asesor/Puede")]
        [ResponseType(typeof(PuedeAsesorDTO))]
        [AbiertoAClientesTienda]
        public IHttpActionResult GetPuede()
        {
            IHttpActionResult cerrado = CerradoAClientes();
            if (cerrado != null)
            {
                return cerrado;
            }
            PuedeAsesorDTO puede = Puede();
            // 18/12/26, aditivo: quién ve «Asesor · Gestión» (nunca un cliente de la tienda)
            puede.EsGestor = EsTokenTienda ? (bool?)null : EsGestion;
            return Ok(puede);
        }

        // POST api/Buscador/Asesor/Preguntar {Charla?, Pregunta}
        [HttpPost]
        [Route("api/Buscador/Asesor/Preguntar")]
        [ResponseType(typeof(RespuestaPreguntarAsesorDTO))]
        [AbiertoAClientesTienda]
        public async Task<IHttpActionResult> PostPreguntar([FromBody] PreguntarAsesorDTO peticion)
        {
            IHttpActionResult cerrado = CerradoAClientes();
            if (cerrado != null)
            {
                return cerrado;
            }
            PuedeAsesorDTO puede = Puede();
            if (!puede.Puede)
            {
                return Content(HttpStatusCode.Forbidden, puede.Motivo);
            }
            string pregunta = peticion?.Pregunta?.Trim();
            if (string.IsNullOrEmpty(pregunta) || pregunta.Length > ServicioAsesorBuscador.LARGO_MAXIMO_PREGUNTA)
            {
                return BadRequest(MENSAJE_PREGUNTA);
            }
            // Los pasos en vivo y los puntos, solo a empleados (lo nuevo va cerrado a los clientes de la tienda)
            string idPeticion = EsTokenTienda ? null : PasosVivosAsesor.IdValido(peticion.IdPeticion);
            string usuario = Usuario;
            Action<string, string> alPaso = idPeticion == null || pasos == null
                ? (Action<string, string>)null
                : (paso, texto) => pasos.Avisar(usuario, new PasoVivoAsesorDTO { IdPeticion = idPeticion, Paso = paso, Texto = texto });
            return await Atender(async () =>
            {
                RespuestaPreguntarAsesorDTO r = await servicio().PreguntarAsync(peticion.Charla, pregunta, usuario, EsGestion && !EsClienteTienda,
                    EsClienteTienda ? ClienteDelToken : null, alPaso).ConfigureAwait(false);
                if (!EsTokenTienda && juego != null)
                {
                    r.Puntos = await juego().PuntuarPreguntaAsync(r, usuario).ConfigureAwait(false);
                }
                return Ok(r);
            }).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Mensajes/{id}/Valoracion
        [HttpPost]
        [Route("api/Buscador/Asesor/Mensajes/{id:int}/Valoracion")]
        [AbiertoAClientesTienda]
        public async Task<IHttpActionResult> PostValoracion(int id, [FromBody] ValoracionAsesorDTO valoracion)
        {
            IHttpActionResult cerrado = CerradoAClientes();
            if (cerrado != null)
            {
                return cerrado;
            }
            if (!EsGestion && !Puede().Puede)
            {
                return Content(HttpStatusCode.Forbidden, Puede().Motivo);
            }
            string nota = NOTAS.FirstOrDefault(n => string.Equals(n, valoracion?.Nota?.Trim(), StringComparison.OrdinalIgnoreCase));
            // 18/12/26: para los empleados la nota es opcional (si no viene, se deduce: ReglaNotaAsesor); los clientes, como siempre
            bool conJuego = !EsTokenTienda && juego != null;
            if (valoracion == null || (nota == null && (!conJuego || !string.IsNullOrWhiteSpace(valoracion.Nota))))
            {
                return BadRequest("Ponga una nota: Bien, Regular o Mal.");
            }
            if ((valoracion.ProductosOrden?.Count ?? 0) > 20 || (valoracion.ProductosEchaEnFalta?.Count ?? 0) > 20)
            {
                return BadRequest("Como mucho 20 productos en cada lista.");
            }
            valoracion.Nota = nota;
            if (conJuego)
            {
                return await Atender(async () =>
                {
                    RespuestaValoracionAsesorDTO r = await juego().ValorarAsync(id, Usuario, EsGestion, valoracion).ConfigureAwait(false);
                    EncolarPropuestas(id);
                    return Ok(r);
                }).ConfigureAwait(false);
            }
            return await Atender(async () =>
            {
                await servicio().ValorarAsync(id, Usuario, EsGestion && !EsClienteTienda, valoracion).ConfigureAwait(false);
                return Ok();
            }).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Reto[?otro=true]
        /// <summary>El reto de hoy (la pregunta de un compañero, sin decir de quién, con sus opciones barajadas); 204 si no hay ninguno.</summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Reto")]
        [ResponseType(typeof(RetoAsesorDTO))]
        public async Task<IHttpActionResult> GetReto(bool otro = false)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () =>
            {
                RetoAsesorDTO r = await juego().RetoAsync(Usuario, otro).ConfigureAwait(false);
                return r == null ? StatusCode(HttpStatusCode.NoContent) : (IHttpActionResult)Ok(r);
            }).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Mensajes/{id}/Reto {Apto: true|false|null}
        [HttpPost]
        [Route("api/Buscador/Asesor/Mensajes/{id:int}/Reto")]
        [ResponseType(typeof(ResultadoRetoAptoAsesorDTO))]
        public async Task<IHttpActionResult> PostReto(int id, [FromBody] PeticionRetoAptoAsesorDTO peticion)
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            return await Atender(async () => Ok(await juego().RetoAptoAsync(id, peticion?.Apto, Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Marcador
        [HttpGet]
        [Route("api/Buscador/Asesor/Marcador")]
        [ResponseType(typeof(MarcadorAsesorDTO))]
        public async Task<IHttpActionResult> GetMarcador()
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await juego().MarcadorAsync(Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Puntos {Usuario, Concepto: Criterio|Ajuste, Puntos?, Mensaje?, Motivo, Ensayo = true}
        [HttpPost]
        [Route("api/Buscador/Asesor/Puntos")]
        [ResponseType(typeof(ResultadoPuntosAsesorDTO))]
        public async Task<IHttpActionResult> PostPuntos([FromBody] PeticionPuntosAsesorDTO peticion)
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            if (peticion == null)
            {
                return BadRequest("Mande el usuario, el concepto, los puntos y el motivo.");
            }
            return await Atender(async () => Ok(await juego().PuntosAManoAsync(peticion, Usuario).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Charlas?pagina=1&tamano=20
        [HttpGet]
        [Route("api/Buscador/Asesor/Charlas")]
        [ResponseType(typeof(List<CharlaResumenAsesorDTO>))]
        public async Task<IHttpActionResult> GetCharlas(int pagina = 1, int tamano = 20)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await juego().CharlasAsync(Usuario, pagina, tamano).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Charlas/{charla}
        [HttpGet]
        [Route("api/Buscador/Asesor/Charlas/{charla:guid}")]
        [ResponseType(typeof(CharlaAsesorDTO))]
        public async Task<IHttpActionResult> GetCharla(Guid charla)
        {
            IHttpActionResult no = NoPuede();
            if (no != null)
            {
                return no;
            }
            return await Atender(async () => Ok(await juego().CharlaAsync(charla, Usuario, EsGestion).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Mensajes?desde=&hasta=&nota=&pagina=1&tamano=50
        [HttpGet]
        [Route("api/Buscador/Asesor/Mensajes")]
        [ResponseType(typeof(PaginaMensajesAsesorDTO))]
        public async Task<IHttpActionResult> GetMensajes(DateTime? desde = null, DateTime? hasta = null, string nota = null, int pagina = 1, int tamano = 50)
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            string n = null;
            if (!string.IsNullOrWhiteSpace(nota))
            {
                n = NOTAS.FirstOrDefault(x => string.Equals(x, nota.Trim(), StringComparison.OrdinalIgnoreCase));
                if (n == null)
                {
                    return BadRequest("La nota tiene que ser Bien, Regular o Mal.");
                }
            }
            DateTime d = (desde ?? DateTime.Today.AddDays(-7)).Date;
            DateTime h = (hasta ?? DateTime.Today).Date.AddDays(1);
            int p = Math.Max(1, pagina);
            int t = Math.Max(1, Math.Min(TAMANO_PAGINA_MAXIMO, tamano));
            return await Atender(async () => Ok(await servicio().MensajesAsync(d, h, n, p, t).ConfigureAwait(false))).ConfigureAwait(false);
        }

        // GET api/Buscador/Asesor/Estado
        [HttpGet]
        [Route("api/Buscador/Asesor/Estado")]
        [ResponseType(typeof(EstadoAsesorDTO))]
        public async Task<IHttpActionResult> GetEstado()
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            return await Atender(async () => Ok(await servicio().EstadoAsync().ConfigureAwait(false))).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Importar {Ensayo = true, Fichas?, Criterios?, Textos?, DesactivarLasQueNoVengan = false}
        /// <summary>
        /// Se lee el cuerpo tal cual (sin que el formateador convierta a fecha las cadenas que lo parecen). El límite de tamaño de esta ruta
        /// está en Web.config (16 MB); también se puede importar por partes.
        /// </summary>
        [HttpPost]
        [Route("api/Buscador/Asesor/Importar")]
        [ResponseType(typeof(ResultadoImportacionAsesorDTO))]
        public async Task<IHttpActionResult> PostImportar()
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            string cuerpo = Request?.Content == null ? null : await Request.Content.ReadAsStringAsync().ConfigureAwait(false);
            PeticionImportacionAsesor peticion;
            try
            {
                peticion = ReglaImportacionAsesor.Leer(cuerpo);
            }
            catch (JsonException)
            {
                return BadRequest("El cuerpo no es un JSON válido con Fichas, Criterios o Textos.");
            }
            List<string> errores = ReglaImportacionAsesor.Validar(peticion);
            if (errores.Count > 0)
            {
                return Content(HttpStatusCode.BadRequest, new { Message = "No se ha importado nada: corrija estos errores.", Errores = errores });
            }
            return await Atender(async () =>
            {
                IImportadorAsesor imp = importador();
                try
                {
                    ExistentesImportacionAsesor existentes = await imp.LeerExistentesAsync().ConfigureAwait(false);
                    PlanImportacionAsesor plan = ReglaImportacionAsesor.Comparar(peticion, existentes);
                    if (peticion.Ensayo)
                    {
                        plan.Resultado.Mensaje = "Ensayo: no se ha guardado nada.";
                        return Ok(plan.Resultado);
                    }
                    if (plan.HayCambios)
                    {
                        await imp.AplicarAsync(plan, Usuario).ConfigureAwait(false);
                        catalogo?.Invalidar();
                    }
                    plan.Resultado.Mensaje = plan.HayCambios ? "Importado. Si hay fichas o criterios nuevos o cambiados, recalcule los vectores." : "No había nada que cambiar.";
                    return Ok(plan.Resultado);
                }
                finally
                {
                    (imp as IDisposable)?.Dispose();
                }
            }).ConfigureAwait(false);
        }

        // POST api/Buscador/Asesor/Vectores/Recalcular {Ensayo = true}
        [HttpPost]
        [Route("api/Buscador/Asesor/Vectores/Recalcular")]
        [ResponseType(typeof(ResultadoVectoresAsesorDTO))]
        public async Task<IHttpActionResult> PostRecalcularVectores([FromBody] PeticionVectoresAsesorDTO peticion)
        {
            if (!EsGestion)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            bool ensayo = peticion?.Ensayo ?? true;
            return await Atender(async () =>
            {
                ResultadoVectoresAsesorDTO r = await vectores().CalcularPendientesAsync().ConfigureAwait(false);
                if (ensayo)
                {
                    r.Mensaje = "Ensayo: no se ha calculado nada.";
                    return Ok(r);
                }
                r.Ensayo = false;
                if (ServicioVectoresAsesor.EnMarcha)
                {
                    r.Mensaje = "Ya se están recalculando los vectores.";
                    return Content(HttpStatusCode.Conflict, r);
                }
                if (r.ProductosPendientes + r.CriteriosPendientes == 0)
                {
                    r.Mensaje = "No falta ningún vector.";
                    return Ok(r);
                }
                r.Trabajo = programador.EncolarVectores(Usuario);
                r.Mensaje = "Se están calculando por detrás; mire el estado en unos minutos.";
                return Content(HttpStatusCode.Accepted, r);
            }).ConfigureAwait(false);
        }
    }
}
