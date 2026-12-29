using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Issue Nesto#372: changelog de novedades en lenguaje de usuario. Nesto lo consulta al
    /// arrancar tras una actualización y desde el menú Ayuda → Novedades. En el futuro lo
    /// podrán consumir también NestoApp y TiendasNuevaVision.
    /// </summary>
    public class NovedadesController : ApiController
    {
        private readonly IServicioNovedades servicio;
        // NestoAPI#520: votos y comentarios. null = sin feedback (las Novedades salen como siempre).
        private readonly IServicioFeedbackNovedades feedback;

        public NovedadesController() : this(new ServicioNovedades(), new ServicioFeedbackNovedades())
        {
            Notificaciones = new Infraestructure.Notificaciones.ServicioNotificacionesPush();
            LectorParametros = new LectorParametrosUsuario();
            Adjuntos = new ServicioAdjuntosNovedades();
            Videos = new ServicioVideosNovedades();
            AlmacenVideos = new AlmacenVideosNovedadesAzure();
            Capturas = new ServicioCapturasNovedades();
            AlmacenCapturas = new AlmacenCapturasNovedadesAzure();
            EsperaRespuesta = new RepositorioEsperaRespuestaNovedadesSql();
            LectorMiembrosGrupo = Infraestructure.Verifactu.MiembrosGrupoDominio.Leer;
            RepositorioInvitados = new RepositorioInvitadosNovedadesSql();
        }

        /// <summary>NestoAPI#936: los invitados a las sugerencias privadas. null = no hay ninguno ni se puede invitar.</summary>
        internal IRepositorioInvitadosNovedades RepositorioInvitados { get; set; }

        /// <summary>
        /// NestoAPI#650: los miembros (sin dominio) de un grupo del dominio, para saber a quién se puede avisar de
        /// una sugerencia privada (Dirección / Informática). null = nadie (los tests que no lo necesitan).
        /// </summary>
        internal Func<string, List<string>> LectorMiembrosGrupo { get; set; }

        /// <summary>
        /// Recordatorios de respuesta (16/10/26): la espera de respuesta del autor en sugerencias e incidencias.
        /// null = sin esperas (los tests que no lo necesitan).
        /// </summary>
        internal IRepositorioEsperaRespuestaNovedades EsperaRespuesta { get; set; }

        /// <summary>NestoAPI#616: los PDF e imágenes de las novedades. null = sin adjuntos (listas vacías).</summary>
        internal IServicioAdjuntosNovedades Adjuntos { get; set; }

        /// <summary>NestoAPI#711: el vídeo de las novedades (la columna y las reproducciones). null = ninguna tiene vídeo.</summary>
        internal IServicioVideosNovedades Videos { get; set; }

        /// <summary>NestoAPI#711: dónde están los MP4 (Azure). null = no se pueden subir ni servir.</summary>
        internal IAlmacenVideosNovedades AlmacenVideos { get; set; }

        /// <summary>
        /// NestoAPI#754 (sugerencia 900): la tabla de las capturas (varias por sugerencia y por comentario). null = como
        /// antes: una sola imagen en la columna Imagen.
        /// </summary>
        internal IServicioCapturasNovedades Capturas { get; set; }

        /// <summary>NestoAPI#754: dónde están las capturas (Azure, contenedor privado). null = como antes.</summary>
        internal IAlmacenCapturasNovedades AlmacenCapturas { get; set; }

        /// <summary>
        /// Carlos, 28/09/26: de dónde se lee a quién avisar de la actividad de Novedades. null = no se
        /// avisa a nadie (los tests que no lo necesitan).
        /// </summary>
        internal ILectorParametrosUsuario LectorParametros { get; set; }

        /// <summary>
        /// Nesto#477: con quién se avisa al autor cuando el asistente le contesta. null = no se avisa
        /// (los tests que no lo necesitan).
        /// </summary>
        internal Infraestructure.Notificaciones.IServicioNotificacionesPush Notificaciones { get; set; }

        public NovedadesController(IServicioNovedades servicio) : this(servicio, null) { }

        public NovedadesController(IServicioNovedades servicio, IServicioFeedbackNovedades feedback)
        {
            this.servicio = servicio;
            this.feedback = feedback;
        }

        // GET api/Novedades
        // GET api/Novedades?desdeVersion=1.10.5.3 (solo novedades de versiones POSTERIORES a la indicada)
        // GET api/Novedades?ambito=NestoApp (NestoAPI#489: solo las de ese producto; sin él, las del
        //     escritorio: Nesto y NestoAPI, que es lo que pide el Nesto publicado, que no manda ámbito)
        internal const string AMBITO_NESTOAPP = "NestoApp";
        /// <summary>NestoAPI#575: la app del almacén. Se pide siempre con ?ambito=Ariadna.</summary>
        internal const string AMBITO_ARIADNA = "Ariadna";

        internal static bool EsLlamadaDesdeNavegador(HttpRequestMessage request)
        {
            string userAgent = request?.Headers?.UserAgent?.ToString();
            return !string.IsNullOrEmpty(userAgent)
                && userAgent.IndexOf("Mozilla", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // GET api/Novedades?todas=true (sugerencia 551: sin él, solo las de los perfiles de quien pregunta;
        //     ver ReglasPerfilesNovedades. Dirección, Informática y quien no tiene perfil conocido ven todas)
        [ResponseType(typeof(List<NovedadDTO>))]
        // GET api/Novedades?ambitos=NestoApp,NestoAPI&desdeId=123 (NestoAPI#495: varios ámbitos y corte por Id: las
        //     novedades con Id MAYOR que la última vista. Así una novedad de NestoAPI se anuncia sin publicar los clientes)
        public IHttpActionResult GetNovedades(string desdeVersion = null, string ambito = null, bool todas = false,
            string ambitos = null, int? desdeId = null)
        {
            List<NovedadDTO> novedades = servicio.LeerNovedadesPublicadas();
            // NestoAPI#650: una privada implementada sigue siendo solo de su autor y de Dirección / Informática
            PrivacidadNovedades privacidad = Privacidad();
            if (privacidad.HayQueMirar)
            {
                novedades = novedades.Where(n => privacidad.PuedeVerEnLista(n.Id, n.Version, null)).ToList();
            }

            // NestoAPI#489: el ámbito se filtra ANTES que la versión. Nesto (1.10.x) y NestoApp (2.x)
            // tienen espacios de versiones distintos: comparar desdeVersion sin acotar el producto
            // descartaría o colaría entradas del otro.
            List<string> variosAmbitos = SepararAmbitos(ambitos);
            if (variosAmbitos.Count > 0)
            {
                // NestoAPI#495: «ambitos» manda sobre «ambito». Con ámbitos explícitos no se mira la numeración de la versión.
                novedades = novedades.Where(n => variosAmbitos.Any(a => EsDelAmbito(n.Ambito, a))).ToList();
            }
            else
            {
                string ambitoEfectivo = AmbitoEfectivo(ambito);
                novedades = novedades.Where(n => EsVisibleEnElAmbito(n.Ambito, n.Version, ambitoEfectivo)).ToList();
            }

            // NestoAPI#495: solo las posteriores a la última que vio (por Id, que no depende de la versión de cada producto)
            if (desdeId.HasValue)
            {
                novedades = novedades.Where(n => n.Id > desdeId.Value).ToList();
            }

            // Sugerencia 551: a quién afecta cada una y, salvo que pida todas, solo las suyas. El popup de
            // arranque (desdeVersion) y la campana cuentan así solo las de su perfil.
            RellenarPerfiles(novedades);
            if (!todas)
            {
                PerfilesUsuarioNovedades perfilesUsuario = ReglasPerfilesNovedades.DeducirPerfiles(User);
                novedades = novedades.Where(n => ReglasPerfilesNovedades.EsParaElUsuario(n.Perfiles, perfilesUsuario)).ToList();
            }

            if (Version.TryParse(desdeVersion, out Version versionVista))
            {
                // Las entradas con versión no parseable no se filtran: mejor enseñarlas de más
                // que perder una novedad por un dato mal grabado.
                // 28/10/26: una versión menor nueva (1.10.51.1) saca también las de su versión mayor (1.10.51.0).
                novedades = ReglasVersionesNovedades.DesdeVersionVista(novedades, versionVista, n => n.Version);
            }

            List<NovedadDTO> ordenadas = novedades
                .OrderByDescending(n => Version.TryParse(n.Version, out Version v) ? v : new Version(0, 0))
                .ThenBy(n => n.Id)
                .ToList();

            List<NovedadDTO> resultado = OrdenarPorReacciones(ConFeedback(ordenadas));
            RellenarAdjuntos(resultado);
            RellenarVideos(resultado); // NestoAPI#711
            return Ok(resultado);
        }

        /// <summary>NestoAPI#495: «NestoApp, NestoAPI» → los ámbitos pedidos, sin vacíos ni repetidos.</summary>
        internal static List<string> SepararAmbitos(string ambitos)
        {
            return (ambitos ?? string.Empty)
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim())
                .Where(a => a.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// NestoAPI#535: dentro de cada versión, lo que más gusta arriba (👍 − 👎); a igualdad (o sin
        /// feedback), el orden de siempre. Las versiones no se mueven: de la más nueva a la más antigua.
        /// </summary>
        internal static List<NovedadDTO> OrdenarPorReacciones(List<NovedadDTO> novedades)
        {
            return novedades
                .Select((n, posicion) => new { Novedad = n, Posicion = posicion })
                .OrderByDescending(x => Version.TryParse(x.Novedad.Version, out Version v) ? v : new Version(0, 0))
                .ThenByDescending(x => x.Novedad is NovedadConFeedbackDTO f ? (f.VotosPositivos ?? 0) - (f.VotosNegativos ?? 0) : 0)
                .ThenBy(x => x.Posicion)
                .Select(x => x.Novedad)
                .ToList();
        }

        /// <summary>
        /// APAÑO TEMPORAL (23/09/26, NestoApp#186): la NestoApp publicada (2.20.5) pide sin ámbito y
        /// filtra en cliente, así que desde f167cd3e (sin ámbito = escritorio) no le llega ninguna
        /// novedad suya. Nesto llama con HttpClient de .NET (sin User-Agent de navegador); la app
        /// llama desde el WebView del móvil (User-Agent «Mozilla/...»). Se retira cuando todas las
        /// NestoApp en uso manden ?ambito=NestoApp.
        /// </summary>
        private string AmbitoEfectivo(string ambito) =>
            string.IsNullOrWhiteSpace(ambito) && EsLlamadaDesdeNavegador(Request) ? AMBITO_NESTOAPP : ambito;

        /// <summary>
        /// Con ámbito, solo las de ese producto. Sin ámbito (Nesto de escritorio, que solo manda
        /// desdeVersion=1.10.x): todo MENOS las de las apps (NestoApp y, desde NestoAPI#575, Ariadna).
        /// El 17/09/26 se colaron las 2.20.x de NestoApp en el popup de Nesto porque 2.20 > 1.10.
        /// </summary>
        internal static bool EsDelAmbito(string ambitoNovedad, string ambito)
        {
            return !string.IsNullOrWhiteSpace(ambito)
                ? string.Equals(ambitoNovedad?.Trim(), ambito.Trim(), StringComparison.OrdinalIgnoreCase)
                : !string.Equals(ambitoNovedad?.Trim(), AMBITO_NESTOAPP, StringComparison.OrdinalIgnoreCase)
                  && !string.Equals(ambitoNovedad?.Trim(), AMBITO_ARIADNA, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// NestoAPI#703: <see cref="EsDelAmbito"/> y, además, sin ámbito (Nesto de escritorio) solo versiones 1.x:
        /// una novedad mal etiquetada (la 753, de ámbito Nesto pero implementada en Ariadna 2.17) tapaba la página de
        /// la 1.10.48 porque 2.17 > 1.10.48. Misma defensa que la del 17/09/26 con NestoApp. Las sugerencias (sin
        /// versión) y las versiones no parseables pasan.
        /// </summary>
        internal static bool EsVisibleEnElAmbito(string ambitoNovedad, string version, string ambito)
        {
            return EsDelAmbito(ambitoNovedad, ambito)
                && (!string.IsNullOrWhiteSpace(ambito) || ReglasSugerenciasNovedades.EsVersionDelEscritorio(version));
        }

        /// <summary>El ámbito de lo que se crea desde cada programa.</summary>
        internal static string AmbitoDelCliente(string cliente)
        {
            if (cliente == ReglasFeedbackNovedades.CLIENTE_NESTOAPP)
            {
                return AMBITO_NESTOAPP;
            }
            return cliente == ReglasFeedbackNovedades.CLIENTE_ARIADNA ? AMBITO_ARIADNA : "Nesto";
        }

        #region Sugerencia 551: novedades por perfil (a quién afecta cada una)

        private static int perfilesFalloRegistrado;

        /// <summary>
        /// Sugerencia 551: los perfiles de cada novedad, con UNA consulta para todas. Si falla (p. ej. la columna aún
        /// no existe), las novedades salen sin perfiles, es decir, para todos, y el fallo va a ELMAH una sola vez.
        /// </summary>
        internal void RellenarPerfiles<T>(List<T> novedades) where T : NovedadDTO
        {
            if (novedades == null || novedades.Count == 0)
            {
                return;
            }
            Dictionary<int, string> perfiles;
            try
            {
                perfiles = servicio.LeerPerfiles() ?? new Dictionary<int, string>();
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref perfilesFalloRegistrado, 1) == 0)
                {
                    RegistrarSinRomper(new Exception("Novedades (sugerencia 551): no se pudieron leer los perfiles; se enseñan todas a todos. " + ex.Message, ex));
                }
                return;
            }
            foreach (T novedad in novedades)
            {
                novedad.Perfiles = perfiles.TryGetValue(novedad.Id, out string columna)
                    ? ReglasPerfilesNovedades.Parsear(columna)
                    : null;
            }
        }

        // GET api/Novedades/MisPerfiles  → { "Perfiles": ["Almacén"], "VeTodas": false, "PuedeEditar": false,
        //                                    "Disponibles": ["Vendedores", "Almacén", "Tiendas", "Administración"] }
        // Con qué perfiles se filtran por defecto las novedades de quien pregunta (para decírselo y ofrecer «Ver todas»).
        [HttpGet]
        [Route("api/Novedades/MisPerfiles")]
        [ResponseType(typeof(PerfilesUsuarioNovedades))]
        public IHttpActionResult GetMisPerfiles()
        {
            PerfilesUsuarioNovedades perfiles = ReglasPerfilesNovedades.DeducirPerfiles(User);
            perfiles.PuedeEditar = ReglasPerfilesNovedades.EsDireccionOInformatica(User);
            return Ok(perfiles);
        }

        // PUT api/Novedades/7/Perfiles  { "Perfiles": ["Almacén", "Tiendas"] }   ([] o ["Todos"] = para todos)
        // Dirección / Informática: a quién afecta una novedad ya publicada.
        [HttpPut]
        [Authorize]
        [Route("api/Novedades/{id:int}/Perfiles")]
        public IHttpActionResult PutPerfiles(int id, [FromBody] PerfilesNovedadDTO cambios)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string columna = ReglasPerfilesNovedades.ValorColumna(cambios?.Perfiles, out string error);
            if (error != null)
            {
                return BadRequest(error);
            }
            return servicio.GuardarPerfiles(id, columna, User?.Identity?.Name)
                ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent)
                : NotFound();
        }

        #endregion

        #region NestoAPI#526/#527: sugerencias de los usuarios y buscador

        // GET api/Novedades/Sugerencias?ambito=NestoApp&incluirCerradas=false
        // Las que salen por delante de la versión actual: sin versión, abiertas, las más votadas arriba.
        [HttpGet]
        [Route("api/Novedades/Sugerencias")]
        [ResponseType(typeof(List<SugerenciaNovedadDTO>))]
        public IHttpActionResult GetSugerencias(string ambito = null, bool incluirCerradas = false)
        {
            string ambitoEfectivo = AmbitoEfectivo(ambito);
            // NestoAPI#575 (Ariadna) y quick win de Nesto/NestoApp: quien sugirió algo sigue viendo su
            // sugerencia descartada (y la respuesta de por qué) 30 días desde la última actividad.
            string usuario = incluirCerradas ? null : ReglasFeedbackNovedades.ClaveUsuario(User);
            bool descartadasDelAutor = usuario != null;
            DateTime ahora = DateTime.Now;
            PrivacidadNovedades privacidad = Privacidad();
            // Carlos 09/11/26: las Cerradas, su autor y Dirección / Informática las ven 14 días desde el cierre
            bool veCerradasDeTodos = ReglasPerfilesNovedades.EsDireccionOInformatica(User);
            List<SugerenciaNovedadDTO> sugerencias = servicio.LeerSugerencias(incluirCerradas || descartadasDelAutor)
                .Where(s => EsDelAmbito(s.Ambito, ambitoEfectivo))
                .Where(s => incluirCerradas || ReglasSugerenciasNovedades.SeVeEnLaLista(s, usuario, ahora, veCerradasDeTodos, privacidad.EstoyInvitado(s.Id)))
                // NestoAPI#650: las privadas, solo para su autor y Dirección / Informática
                .Where(s => privacidad.PuedeVerEnLista(s.Id, s.Version, s.SugeridaPor))
                .Select(s => s.ADto())
                .ToList();
            MarcarPrivadas(sugerencias, privacidad);
            OcultarContextoSiNoRevisa(sugerencias);
            _ = RellenarFeedback(sugerencias);
            RellenarAdjuntos(sugerencias);
            RellenarVideos(sugerencias); // NestoAPI#711
            RellenarCapturasSugerencias(sugerencias); // NestoAPI#754
            return Ok(sugerencias
                // NestoAPI#650: las privadas tienen menos prioridad: detrás de las públicas
                .OrderBy(s => s.Privada ? 1 : 0)
                .ThenByDescending(s => (s.VotosPositivos ?? 0) - (s.VotosNegativos ?? 0))
                .ThenByDescending(s => s.SugeridaFecha)
                .ToList());
        }

        // GET api/Novedades/1053  (NestoAPI#822, para Nesto#623)
        // Una novedad o sugerencia por su id, sea del ámbito que sea (Nesto, NestoApp, Ariadna) y esté como esté (las cerradas
        // también): la campana es una sola por persona y un aviso puede ser de una sugerencia de otra aplicación. Mismo DTO
        // que las listas: NovedadConFeedbackDTO si es del changelog (con versión) y SugerenciaNovedadDTO si es una sugerencia;
        // «Ambito» dice de qué aplicación es y «EsSugerencia» cuál de las dos. 404 si no existe o, si es privada, no la puede ver.
        [HttpGet]
        [Route("api/Novedades/{id:int}")]
        [Authorize]
        [ResponseType(typeof(NovedadDTO))]
        public IHttpActionResult GetNovedad(int id)
        {
            if (!PuedeVerNovedad(id))
            {
                return NotFound();
            }

            // Punto 1 (20/11/26): solo esa fila (antes se leían todas para quedarse con una)
            NovedadDTO novedad = servicio.LeerNovedadPublicada(id);
            if (novedad != null)
            {
                var una = new List<NovedadDTO> { novedad };
                RellenarPerfiles(una);
                List<NovedadDTO> resultado = ConFeedback(una);
                RellenarAdjuntos(resultado);
                RellenarVideos(resultado);
                return Ok(resultado[0]);
            }

            NovedadConSugerenciaFila fila = servicio.LeerSugerencia(id);
            if (fila == null)
            {
                return NotFound();
            }
            var sugerencias = new List<SugerenciaNovedadDTO> { fila.ADto() };
            MarcarPrivadas(sugerencias, Privacidad());
            OcultarContextoSiNoRevisa(sugerencias);
            _ = RellenarFeedback(sugerencias);
            RellenarAdjuntos(sugerencias);
            RellenarVideos(sugerencias);
            RellenarCapturasSugerencias(sugerencias);
            return Ok(sugerencias[0]);
        }

        #region NestoAPI#650: sugerencias privadas

        private static int privadasFalloRegistrado;
        private static int invitadosFalloRegistrado;
        private PrivacidadNovedades privacidadPeticion;
        private System.Security.Principal.IPrincipal privacidadDe;
        private List<string> quienesRevisan;

        /// <summary>
        /// NestoAPI#650: cuáles son privadas y quién pregunta, una vez por petición. Si no se puede leer (fallo de la
        /// BD), se cierra por seguridad (ver <see cref="PrivacidadNovedades"/>) y el fallo va a ELMAH una sola vez.
        /// Si la columna aún no existe no es un fallo: no hay ninguna privada.
        /// </summary>
        internal PrivacidadNovedades Privacidad()
        {
            if (privacidadPeticion != null && ReferenceEquals(privacidadDe, User))
            {
                return privacidadPeticion;
            }
            privacidadDe = User;
            string usuario = ReglasFeedbackNovedades.ClaveUsuario(User);
            bool revisa = PuedeRevisarFeedback();
            // NestoAPI#936: al invitado se le reconoce por su clave o por su nombre de usuario (en las apps la clave es el Id de
            // Identity). Un cliente de la tienda nunca es un invitado, se llame como se llame su usuario.
            string[] identidades = usuario == null || ReglasFeedbackNovedades.Cliente(User) == ReglasFeedbackNovedades.CLIENTE_TIENDA
                ? new string[0]
                : new[] { usuario, User.Identity.Name };
            privacidadPeticion = LectorPrivacidadNovedades.Leer(servicio, RepositorioInvitados, usuario, revisa, identidades,
                ex =>
                {
                    if (Interlocked.Exchange(ref privadasFalloRegistrado, 1) == 0)
                    {
                        RegistrarSinRomper(new Exception("Novedades (NestoAPI#650): no se pudieron leer las sugerencias privadas; " +
                            "a quien no es de Dirección / Informática solo se le enseñan las novedades y sus sugerencias. " + ex.Message, ex));
                    }
                },
                RegistrarFalloInvitados);
            return privacidadPeticion;
        }

        private static void RegistrarFalloInvitados(Exception ex)
        {
            if (Interlocked.Exchange(ref invitadosFalloRegistrado, 1) == 0)
            {
                RegistrarSinRomper(new Exception("Novedades (NestoAPI#936): no se pudieron leer los invitados a las sugerencias privadas; " +
                    "de momento solo las ven su autor y Dirección / Informática. " + ex.Message, ex));
            }
        }

        private static void MarcarPrivadas(IEnumerable<SugerenciaNovedadDTO> sugerencias, PrivacidadNovedades privacidad)
        {
            foreach (SugerenciaNovedadDTO s in sugerencias)
            {
                s.Privada = privacidad.EsPrivada(s.Id);
                s.Invitados = s.Privada ? privacidad.Invitados(s.Id) : null; // NestoAPI#936
                s.PuedeCambiarInvitados = privacidad.PuedeCambiarInvitados(s.Id);
            }
        }

        /// <summary>Los de Dirección e Informática (sin dominio), leídos del dominio solo si hace falta y una vez por petición.</summary>
        private IEnumerable<string> QuienesRevisan()
        {
            if (quienesRevisan == null)
            {
                quienesRevisan = new List<string>();
                if (LectorMiembrosGrupo != null)
                {
                    foreach (string grupo in new[] { Constantes.GruposSeguridad.DIRECCION, GRUPO_INFORMATICA })
                    {
                        try
                        {
                            quienesRevisan.AddRange(LectorMiembrosGrupo(grupo) ?? new List<string>());
                        }
                        catch (Exception ex)
                        {
                            RegistrarSinRomper(new Exception($"Novedades (NestoAPI#650): no se pudieron leer los miembros de «{grupo}». " + ex.Message, ex));
                        }
                    }
                }
            }
            return quienesRevisan;
        }

        /// <summary>NestoAPI#650: si se le puede avisar de esta novedad (de una privada, solo a su autor, a sus invitados y a Dirección / Informática).</summary>
        internal bool PuedeRecibirAviso(int novedadId, string clave) =>
            Privacidad().PuedeRecibirAviso(novedadId, clave, QuienesRevisan);

        /// <summary>NestoAPI#650: lo que se pide por el id de la novedad. false = para quien pregunta no existe (404).</summary>
        private bool PuedeVerNovedad(int novedadId) => Privacidad().PuedeVer(novedadId);

        /// <summary>NestoAPI#650: lo de un comentario (su imagen) se ve si se ve su novedad. Sin privadas, ni se mira.</summary>
        private bool PuedeVerComentario(int comentarioId)
        {
            PrivacidadNovedades privacidad = Privacidad();
            if (privacidad.Revisa || !privacidad.HayQueMirar)
            {
                return true;
            }
            AutorComentarioNovedad comentario = feedback.LeerAutores(new[] { comentarioId })?.FirstOrDefault();
            return comentario != null && privacidad.PuedeVer(comentario.NovedadId);
        }

        #endregion

        #region NestoAPI#936: invitados a una sugerencia privada

        /// <summary>Si existe la tabla de invitados. Nunca lanza: si no se puede saber, no se puede invitar.</summary>
        private bool SePuedeInvitar()
        {
            try
            {
                return RepositorioInvitados?.Disponible() == true;
            }
            catch (Exception ex)
            {
                RegistrarFalloInvitados(ex);
                return false;
            }
        }

        // GET api/Novedades/Invitables?ambito=Nesto  → [{ Nombre, Clave, Aplicacion }]
        // A quién puede invitar quien pregunta: los mencionables del ámbito, sin él mismo. Vacía si todavía no se puede invitar
        // (sin la tabla): el cliente no enseña el selector.
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Invitables")]
        [ResponseType(typeof(List<MencionableDTO>))]
        public IHttpActionResult GetInvitables(string ambito = null)
        {
            if (ReglasFeedbackNovedades.Cliente(User) == ReglasFeedbackNovedades.CLIENTE_TIENDA)
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (feedback == null || !SePuedeInvitar())
            {
                return Ok(new List<MencionableDTO>());
            }
            return Ok((feedback.LeerMencionables(EsDeNestoApp(AmbitoEfectivo(ambito))) ?? new List<MencionableDTO>())
                .Where(m => !PrivacidadNovedades.EsLaMismaPersona(m.Clave, User?.Identity?.Name))
                .ToList());
        }

        // PUT api/Novedades/7/Invitados  { "Invitados": ["NUEVAVISION\\Alfredo"] }  → 200 con los que quedan
        // La lista completa: quien no está, deja de verla. Solo el autor de la privada y Dirección / Informática. A los nuevos les
        // llega el aviso. 404 si quien pregunta no la ve; 403 si la ve pero no puede cambiarlos; 400 si no es privada o aún no
        // existe la tabla; 503 si no se ha podido leer quién estaba (no se toca nada a ciegas).
        [HttpPut]
        [Authorize]
        [Route("api/Novedades/{id:int}/Invitados")]
        [ResponseType(typeof(List<MencionableDTO>))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PutInvitados(int id, [FromBody] CambiarInvitadosNovedadDTO cambios)
        {
            if (ReglasFeedbackNovedades.ClaveUsuario(User) == null)
            {
                return Unauthorized();
            }
            if (cambios?.Invitados == null)
            {
                return BadRequest(ReglasInvitadosNovedades.ERROR_FALTA_LISTA);
            }
            PrivacidadNovedades privacidad = Privacidad();
            if (privacidad.NoSeHaPodidoLeer || privacidad.InvitadosSinLeer)
            {
                return Content(HttpStatusCode.ServiceUnavailable, new HttpError(ReglasInvitadosNovedades.ERROR_NO_LEIDOS));
            }
            if (!privacidad.PuedeVer(id))
            {
                return NotFound();
            }
            if (!privacidad.EsPrivada(id))
            {
                return BadRequest(ReglasInvitadosNovedades.ERROR_SOLO_PRIVADAS);
            }
            if (!privacidad.InvitadosDisponibles)
            {
                return BadRequest(ReglasInvitadosNovedades.ERROR_SIN_TABLA);
            }
            if (!privacidad.PuedeCambiarInvitados(id))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError(ReglasInvitadosNovedades.ERROR_SIN_PERMISO));
            }
            List<MencionableDTO> actuales = privacidad.Invitados(id);
            SugerenciaPrivadaFila autor = privacidad.Autor(id);
            List<MencionableDTO> quedan = ReglasInvitadosNovedades.Resolver(cambios.Invitados,
                feedback.LeerMencionables(EsDeNestoApp(feedback.LeerAmbitoNovedad(id))), actuales,
                new[] { autor.SugeridaPor, autor.SugeridaNombre }, out string error);
            if (error != null)
            {
                return BadRequest(error);
            }
            List<MencionableDTO> altas = ReglasInvitadosNovedades.QueNoEstan(quedan, actuales);
            List<MencionableDTO> bajas = ReglasInvitadosNovedades.QueNoEstan(actuales, quedan);
            if (altas.Count > 0 || bajas.Count > 0)
            {
                RepositorioInvitados.Guardar(id, altas, bajas, User?.Identity?.Name);
                privacidadPeticion = null; // la lista ha cambiado
            }
            await AvisarInvitacion(id, altas, feedback.LeerTituloNovedad(id), null).ConfigureAwait(false);
            return Ok(quedan.OrderBy(i => i.Nombre, StringComparer.OrdinalIgnoreCase).ToList());
        }

        /// <summary>A los recién invitados: sin este aviso no sabrían que tienen la conversación. Nunca rompe la acción.</summary>
        private System.Threading.Tasks.Task AvisarInvitacion(int novedadId, List<MencionableDTO> nuevos, string texto, IEnumerable<string> yaAvisados) =>
            AvisarAInvitados(novedadId, 0, $"{ReglasFeedbackNovedades.NombreVisible(User)} le ha invitado a una sugerencia privada en Novedades",
                texto, nuevos, avisarAlAutor: false, excluidos: (yaAvisados ?? Enumerable.Empty<string>()).Concat(new[] { User?.Identity?.Name }));

        /// <summary>
        /// Cada comentario de una privada CON invitados les llega a los demás que están en ella (invitados y autor), menos a
        /// quien escribe y a quien ya se ha avisado de ese comentario por otra vía. Sin invitados, como siempre.
        /// </summary>
        private System.Threading.Tasks.Task AvisarALaConversacion(int novedadId, int comentarioId, string titulo, string texto, IEnumerable<string> excluidos)
        {
            List<MencionableDTO> invitados = Privacidad().Invitados(novedadId);
            return invitados.Count == 0
                ? System.Threading.Tasks.Task.CompletedTask
                : AvisarAInvitados(novedadId, comentarioId, titulo, texto, invitados, avisarAlAutor: true, excluidos: excluidos);
        }

        private async System.Threading.Tasks.Task AvisarAInvitados(int novedadId, int comentarioId, string titulo, string texto,
            List<MencionableDTO> invitados, bool avisarAlAutor, IEnumerable<string> excluidos)
        {
            if (Notificaciones == null || invitados == null || invitados.Count == 0)
            {
                return;
            }
            try
            {
                List<string> fuera = excluidos.Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
                bool EstaFuera(string clave) => fuera.Any(f => PrivacidadNovedades.EsLaMismaPersona(f, clave));
                texto = texto ?? string.Empty;
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = titulo,
                    Cuerpo = texto.Length > 200 ? texto.Substring(0, 197) + "…" : texto,
                    Tipo = TIPO_NOTIFICACION_RESPUESTA,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION_RESPUESTA,
                        ["novedadId"] = novedadId.ToString()
                    }
                };
                if (comentarioId > 0)
                {
                    notificacion.Datos["comentarioId"] = comentarioId.ToString();
                }
                foreach (MencionableDTO invitado in invitados.Where(i => !EstaFuera(i.Clave)))
                {
                    await EnvioAvisosNovedades.AMencionable(Notificaciones, invitado, notificacion).ConfigureAwait(false);
                }
                SugerenciaPrivadaFila autor = avisarAlAutor ? Privacidad().Autor(novedadId) : null;
                if (autor != null && !EstaFuera(autor.SugeridaPor) && !EstaFuera(autor.SugeridaNombre))
                {
                    await EnvioAvisosNovedades.AlAutor(Notificaciones, feedback.LeerAmbitoNovedad(novedadId), autor.SugeridaPor, autor.SugeridaNombre, notificacion).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception($"Novedades (NestoAPI#936): no se pudo avisar a los invitados de la {novedadId}. " + ex.Message, ex));
            }
        }

        #endregion

        // POST api/Novedades/Sugerencias  { "Texto": "Aquí iría bien un botón...", "ImagenBase64": "...", "VersionCliente": "1.10.31.0" }
        // NestoAPI#558: «Algo no funciona» es el mismo POST con "EsIncidencia": true (y, desde Nesto,
        // "Pantalla": "PlantillaVenta"): se guarda con categoría Incidencia y con el contexto automático.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/Sugerencias")]
        [ResponseType(typeof(SugerenciaNovedadDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostSugerencia([FromBody] NuevaSugerenciaNovedadDTO sugerencia)
        {
            string usuario = ReglasFeedbackNovedades.ClaveUsuario(User);
            if (usuario == null)
            {
                return Unauthorized();
            }
            string cliente = ReglasFeedbackNovedades.Cliente(User);
            if (cliente == ReglasFeedbackNovedades.CLIENTE_TIENDA)
            {
                // Las sugerencias son de Nesto y de NestoApp; la tienda no tiene Novedades.
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string error = ReglasFeedbackNovedades.Validar(sugerencia, out List<CapturaValidada> capturasValidadas);
            if (error != null)
            {
                return BadRequest(error);
            }
            // NestoAPI#650: mientras no se lance el script no se puede guardar privada; mejor decirlo que publicarla
            if (sugerencia.Privada && !servicio.AdmitePrivadas())
            {
                return BadRequest(PrivacidadNovedades.ERROR_SIN_COLUMNA);
            }
            // NestoAPI#936: a quién se invita, comprobado antes de crear nada
            List<string> pedidos = sugerencia.Invitados?.Where(i => !string.IsNullOrWhiteSpace(i)).ToList() ?? new List<string>();
            if (pedidos.Count > 0 && !sugerencia.Privada)
            {
                return BadRequest(ReglasInvitadosNovedades.ERROR_SOLO_PRIVADAS);
            }
            bool sePuedeInvitar = sugerencia.Privada && SePuedeInvitar();
            List<MencionableDTO> invitados = new List<MencionableDTO>();
            if (pedidos.Count > 0)
            {
                if (!sePuedeInvitar)
                {
                    return BadRequest(ReglasInvitadosNovedades.ERROR_SIN_TABLA);
                }
                invitados = ReglasInvitadosNovedades.Resolver(pedidos, feedback.LeerMencionables(EsDeNestoApp(AmbitoDelCliente(cliente))), null,
                    new[] { usuario, User?.Identity?.Name }, out error);
                if (error != null)
                {
                    return BadRequest(error);
                }
            }
            // NestoAPI#754: las capturas se suben ANTES de grabar; si no se pueden guardar, no se crea nada a medias
            CapturasPreparadas capturas = await PrepararCapturas(capturasValidadas).ConfigureAwait(false);
            if (capturas.Error != null)
            {
                return ErrorCapturas(capturas);
            }
            var aGrabar = new SugerenciaNovedadAGrabar
            {
                Privada = sugerencia.Privada,
                Invitados = invitados,
                Ambito = AmbitoDelCliente(cliente),
                Titulo = ReglasSugerenciasNovedades.TituloDesde(sugerencia.Texto),
                TextoOriginal = sugerencia.Texto.Trim(),
                Imagen = capturas.Imagen,
                ImagenTipo = capturas.ImagenTipo,
                SugeridaPor = usuario,
                SugeridaNombre = ReglasFeedbackNovedades.NombreVisible(User),
                Categoria = sugerencia.EsIncidencia ? ReglasSugerenciasNovedades.CATEGORIA_INCIDENCIA : ReglasSugerenciasNovedades.CATEGORIA_SUGERENCIA,
                Contexto = sugerencia.EsIncidencia ? ContextoIncidencia(sugerencia) : null
            };
            int id = servicio.CrearSugerencia(aGrabar);
            List<CapturaNovedadDTO> capturasGrabadas = RegistrarCapturas(id, null, capturas, usuario);
            if (aGrabar.Privada)
            {
                // NestoAPI#650: los avisos de abajo ya la tratan como privada (sin volver a leer de la BD)
                privacidadPeticion = Privacidad().ConOtraPrivada(new SugerenciaPrivadaFila
                {
                    Id = id,
                    SugeridaPor = aGrabar.SugeridaPor,
                    SugeridaNombre = aGrabar.SugeridaNombre
                }, sePuedeInvitar ? invitados : null);
            }
            // NestoAPI#537: también se puede mencionar a alguien al sugerir (el aviso lleva a la sugerencia)
            List<string> avisados = await AvisarMencionesEnSugerencia(id, aGrabar.TextoOriginal, aGrabar.SugeridaNombre, User?.Identity?.Name).ConfigureAwait(false);
            string tituloAviso = sugerencia.EsIncidencia
                ? $"{aGrabar.SugeridaNombre} ha avisado de algo que no funciona"
                : $"{aGrabar.SugeridaNombre} ha hecho una sugerencia";
            avisados.Add(await AvisarActividad(id, 0, tituloAviso, aGrabar.TextoOriginal, aGrabar.TextoOriginal).ConfigureAwait(false));
            await AvisarInvitacion(id, invitados, aGrabar.TextoOriginal, avisados).ConfigureAwait(false);
            return Ok(new SugerenciaNovedadDTO
            {
                Id = id,
                Fecha = DateTime.Today,
                Categoria = aGrabar.Categoria,
                EsIncidencia = sugerencia.EsIncidencia,
                Titulo = aGrabar.Titulo,
                Ambito = aGrabar.Ambito,
                TextoOriginal = aGrabar.TextoOriginal,
                SugeridaNombre = aGrabar.SugeridaNombre,
                SugeridaFecha = DateTime.Now,
                Estado = ReglasSugerenciasNovedades.ESTADO_PENDIENTE,
                TieneImagen = capturas.Imagen != null || capturasGrabadas.Count > 0,
                Capturas = capturasGrabadas,
                Privada = aGrabar.Privada,
                Invitados = aGrabar.Privada ? Privacidad().Invitados(id) : null,
                PuedeCambiarInvitados = Privacidad().PuedeCambiarInvitados(id),
                VotosPositivos = 0,
                VotosNegativos = 0,
                NumeroComentarios = 0
            });
        }

        /// <summary>
        /// NestoAPI#558: versión, pantalla y errores de ELMAH del usuario de la última hora. Nunca rompe el
        /// aviso: si ELMAH no se puede leer, se guarda lo demás y el fallo va a ELMAH.
        /// </summary>
        internal string ContextoIncidencia(NuevaSugerenciaNovedadDTO incidencia)
        {
            List<ErrorElmahResumen> errores = null;
            try
            {
                List<string> usuarios = ReglasSugerenciasNovedades.UsuariosElmah(User?.Identity?.Name, DOMINIO);
                errores = servicio.LeerErroresElmah(usuarios,
                    DateTime.UtcNow.AddMinutes(-ReglasSugerenciasNovedades.MINUTOS_ERRORES_ELMAH),
                    ReglasSugerenciasNovedades.MAXIMO_ERRORES_ELMAH) ?? new List<ErrorElmahResumen>();
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception("Novedades (NestoAPI#558): no se pudieron leer los errores de ELMAH para la incidencia. " + ex.Message, ex));
            }
            try
            {
                return ReglasSugerenciasNovedades.ComponerContexto(incidencia.VersionCliente, incidencia.Pantalla, errores);
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception("Novedades (NestoAPI#558): no se pudo componer el contexto de la incidencia. " + ex.Message, ex));
                return null;
            }
        }

        private static void RegistrarSinRomper(Exception ex)
        {
            try
            {
                ElmahHelper.Log(ex);
            }
            catch
            {
                // El diagnóstico nunca rompe el aviso del usuario.
            }
        }

        /// <summary>
        /// NestoAPI#558: el contexto de las incidencias (errores de ELMAH de un usuario) solo lo ven
        /// Dirección / Informática.
        /// </summary>
        private void OcultarContextoSiNoRevisa(IEnumerable<SugerenciaNovedadDTO> sugerencias)
        {
            if (PuedeRevisarFeedback())
            {
                return;
            }
            foreach (SugerenciaNovedadDTO s in sugerencias)
            {
                s.Contexto = null;
            }
        }

        // GET api/Novedades/7/Imagen  -> la captura de la sugerencia con su content-type
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/{id:int}/Imagen")]
        public async System.Threading.Tasks.Task<HttpResponseMessage> GetImagenNovedad(int id)
        {
            if (!PuedeVerNovedad(id))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            // NestoAPI#754: la de antes (columna) o, si ya está en el blob, la primera captura
            ImagenComentarioNovedad imagen = servicio.LeerImagen(id)
                ?? await LeerPrimeraCaptura(() => Capturas.LeerDeNovedades(new[] { id })).ConfigureAwait(false);
            return RespuestaImagen(imagen);
        }

        // PUT api/Novedades/Sugerencias/7  { "Titulo": "...", "Descripcion": "...", "Estado": "Aceptada", "Version": "1.10.31.0", "Ambito": "Ariadna" }
        // Desarrollo (Dirección / Informática): el texto claro, el estado y, al implementarla, la versión (y el ámbito,
        // que si no se dice se deduce de la versión: NestoAPI#703).
        [HttpPut]
        [Authorize]
        [Route("api/Novedades/Sugerencias/{id:int}")]
        public IHttpActionResult PutSugerencia(int id, [FromBody] ActualizarSugerenciaNovedadDTO cambios)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string error = ReglasSugerenciasNovedades.Normalizar(cambios);
            if (error != null)
            {
                return BadRequest(error);
            }
            // Sugerencia 551: al implementarla se puede decir ya a quién afecta la novedad en que se convierte.
            string perfiles = null;
            if (cambios.Perfiles != null)
            {
                perfiles = ReglasPerfilesNovedades.ValorColumna(cambios.Perfiles, out error);
                if (error != null)
                {
                    return BadRequest(error);
                }
            }
            // NestoAPI#650: pasarla a privada necesita la columna; a pública sin columna no hay nada que hacer
            if (cambios.Privada == true && !servicio.AdmitePrivadas())
            {
                return BadRequest(PrivacidadNovedades.ERROR_SIN_COLUMNA);
            }
            // NestoAPI#703: al implementarla, el ámbito tiene que ser el del programa de esa versión (o el que se
            // pida expresamente); si no se puede deducir, 400 antes de tocar nada.
            if (cambios.Version != null || !string.IsNullOrWhiteSpace(cambios.Ambito))
            {
                cambios.Ambito = ReglasSugerenciasNovedades.AmbitoAlImplementar(
                    servicio.LeerAmbitoSugerencia(id), cambios.Version, cambios.Ambito, out error);
                if (error != null)
                {
                    return BadRequest(error);
                }
            }
            else
            {
                cambios.Ambito = null;
            }
            if (!servicio.ActualizarSugerencia(id, cambios, User?.Identity?.Name))
            {
                return NotFound();
            }
            if (cambios.Privada.HasValue)
            {
                _ = servicio.GuardarPrivada(id, cambios.Privada.Value, User?.Identity?.Name);
            }
            if (cambios.Perfiles != null)
            {
                _ = servicio.GuardarPerfiles(id, perfiles, User?.Identity?.Name);
            }
            return StatusCode(HttpStatusCode.NoContent);
        }

        // GET api/Novedades/Buscar?texto=reembolso envío&ambito=NestoApp
        // Novedades y sugerencias que contienen todas las palabras, sin distinguir tildes. Cada una
        // dice su versión (null = sugerencia) para que el cliente salte a ella y se pueda comentar.
        [HttpGet]
        [Route("api/Novedades/Buscar")]
        [ResponseType(typeof(List<SugerenciaNovedadDTO>))]
        public IHttpActionResult GetBuscar(string texto, string ambito = null)
        {
            List<string> palabras = ReglasSugerenciasNovedades.Palabras(texto);
            if (palabras.Count == 0)
            {
                return BadRequest($"Escribe al menos una palabra de {ReglasSugerenciasNovedades.LONGITUD_MINIMA_PALABRA} letras");
            }
            string ambitoEfectivo = AmbitoEfectivo(ambito);
            PrivacidadNovedades privacidad = Privacidad();
            List<SugerenciaNovedadDTO> encontradas = servicio.Buscar(palabras)
                .Where(n => EsVisibleEnElAmbito(n.Ambito, n.Version, ambitoEfectivo)) // NestoAPI#703
                .Where(n => privacidad.PuedeVerEnLista(n.Id, n.Version, n.SugeridaPor)) // NestoAPI#650
                .Select(n => n.ADto())
                .ToList();
            MarcarPrivadas(encontradas, privacidad);
            OcultarContextoSiNoRevisa(encontradas);
            _ = RellenarFeedback(encontradas);
            RellenarAdjuntos(encontradas);
            RellenarVideos(encontradas); // NestoAPI#711
            RellenarCapturasSugerencias(encontradas); // NestoAPI#754
            return Ok(encontradas);
        }

        #endregion

        #region NestoAPI#754 (sugerencia 900): varias capturas, en Azure Blob privado

        private static int capturasFalloRegistrado;

        /// <summary>Lo que hay que grabar de las capturas que han llegado: en la columna (como antes) o ya subidas al blob.</summary>
        internal class CapturasPreparadas
        {
            /// <summary>Solo sin tabla o sin almacenamiento (o si el blob falla con una sola captura): la de siempre.</summary>
            public byte[] Imagen { get; set; }
            public string ImagenTipo { get; set; }
            public List<CapturaSubida> Subidas { get; } = new List<CapturaSubida>();
            /// <summary>null si todo bien.</summary>
            public string Error { get; set; }
            /// <summary>El error es del almacenamiento (503), no de la petición (400).</summary>
            public bool FalloAlmacen { get; set; }
        }

        /// <summary>Hay tabla y almacenamiento: las capturas nuevas van al blob. Si falla la consulta, como antes.</summary>
        internal bool BlobCapturasDisponible()
        {
            if (Capturas == null || AlmacenCapturas?.Configurado != true)
            {
                return false;
            }
            try
            {
                return Capturas.Disponible();
            }
            catch (Exception ex)
            {
                RegistrarFalloCapturas("no se pudo comprobar si existe la tabla NovedadesCapturas; se guarda como antes", ex);
                return false;
            }
        }

        /// <summary>
        /// Sube las capturas al blob ANTES de grabar la sugerencia o el comentario. Sin tabla o sin almacenamiento, la
        /// única captura va a la columna como siempre (y con varias, error). Si Azure falla con una sola, también a la
        /// columna (no se pierde); con varias, error para que el usuario lo intente de nuevo sin perder el texto.
        /// </summary>
        internal async System.Threading.Tasks.Task<CapturasPreparadas> PrepararCapturas(List<CapturaValidada> capturas)
        {
            var preparadas = new CapturasPreparadas();
            capturas = capturas ?? new List<CapturaValidada>();
            switch (ReglasCapturasNovedades.Destino(capturas.Count, BlobCapturasDisponible()))
            {
                case DestinoCapturasNovedad.Ninguna:
                    return preparadas;
                case DestinoCapturasNovedad.NoDisponible:
                    preparadas.Error = ReglasCapturasNovedades.ERROR_VARIAS_NO_DISPONIBLE;
                    return preparadas;
                case DestinoCapturasNovedad.Columna:
                    preparadas.Imagen = capturas[0].Contenido;
                    preparadas.ImagenTipo = capturas[0].Tipo;
                    return preparadas;
            }
            try
            {
                DateTime ahora = DateTime.Now;
                foreach (CapturaValidada captura in capturas)
                {
                    string ruta = ReglasCapturasNovedades.RutaNueva(ahora, Guid.NewGuid(), captura.Tipo);
                    await AlmacenCapturas.Subir(ruta, captura.Contenido, captura.Tipo).ConfigureAwait(false);
                    preparadas.Subidas.Add(new CapturaSubida { Ruta = ruta, Tipo = captura.Tipo, Bytes = captura.Contenido.Length });
                }
            }
            catch (Exception ex)
            {
                RegistrarFalloCapturas($"no se pudieron subir {capturas.Count} captura(s) al contenedor {AlmacenCapturas.Contenedor}", ex, siempre: true);
                preparadas.Subidas.Clear();
                if (capturas.Count == 1)
                {
                    preparadas.Imagen = capturas[0].Contenido;
                    preparadas.ImagenTipo = capturas[0].Tipo;
                }
                else
                {
                    preparadas.Error = ReglasCapturasNovedades.ERROR_NO_SE_HAN_GUARDADO;
                    preparadas.FalloAlmacen = true;
                }
            }
            return preparadas;
        }

        private IHttpActionResult ErrorCapturas(CapturasPreparadas capturas) => capturas.FalloAlmacen
            ? Content(HttpStatusCode.ServiceUnavailable, new HttpError(capturas.Error))
            : (IHttpActionResult)BadRequest(capturas.Error);

        /// <summary>
        /// Apunta en la tabla las capturas ya subidas. Nunca rompe la sugerencia o el comentario, que ya están grabados:
        /// si falla, va a ELMAH con las rutas (los blobs están) para poder recuperarlas.
        /// </summary>
        internal List<CapturaNovedadDTO> RegistrarCapturas(int novedadId, int? comentarioId, CapturasPreparadas capturas, string usuario)
        {
            if (capturas == null || capturas.Subidas.Count == 0)
            {
                return new List<CapturaNovedadDTO>();
            }
            try
            {
                return (Capturas.Crear(novedadId, comentarioId, capturas.Subidas, usuario) ?? new List<CapturaNovedadFila>())
                    .Select(f => f.ADto()).ToList();
            }
            catch (Exception ex)
            {
                RegistrarFalloCapturas($"no se pudieron apuntar las capturas de la novedad {novedadId}" +
                    (comentarioId.HasValue ? $", comentario {comentarioId}" : string.Empty) +
                    $"; están en el blob: {string.Join(", ", capturas.Subidas.Select(c => c.Ruta))}", ex, siempre: true);
                return new List<CapturaNovedadDTO>();
            }
        }

        /// <summary>Las capturas de cada sugerencia, en UNA consulta. Si falla, salen sin ellas (como antes).</summary>
        internal void RellenarCapturasSugerencias(List<SugerenciaNovedadDTO> sugerencias)
        {
            if (sugerencias == null || sugerencias.Count == 0 || Capturas == null)
            {
                return;
            }
            Dictionary<int, List<CapturaNovedadDTO>> porNovedad = LeerCapturasSinRomper(
                () => Capturas.LeerDeNovedades(sugerencias.Select(s => s.Id)), f => f.NovedadId);
            foreach (SugerenciaNovedadDTO sugerencia in sugerencias)
            {
                if (porNovedad.TryGetValue(sugerencia.Id, out List<CapturaNovedadDTO> capturas))
                {
                    sugerencia.Capturas = capturas;
                    sugerencia.TieneImagen = true;
                }
            }
        }

        /// <summary>Las capturas de cada comentario, en UNA consulta. Si falla, salen sin ellas (como antes).</summary>
        internal void RellenarCapturasComentarios(List<ComentarioNovedadDTO> comentarios)
        {
            if (comentarios == null || comentarios.Count == 0 || Capturas == null)
            {
                return;
            }
            Dictionary<int, List<CapturaNovedadDTO>> porComentario = LeerCapturasSinRomper(
                () => Capturas.LeerDeComentarios(comentarios.Select(c => c.Id)), f => f.ComentarioId ?? 0);
            foreach (ComentarioNovedadDTO comentario in comentarios)
            {
                if (porComentario.TryGetValue(comentario.Id, out List<CapturaNovedadDTO> capturas))
                {
                    comentario.Capturas = capturas;
                    comentario.TieneImagen = true;
                }
            }
        }

        /// <summary>Lo mismo para el feedback del asistente (GET api/Novedades/Feedback).</summary>
        internal void RellenarCapturasComentarios(List<ComentarioFeedbackDTO> comentarios)
        {
            if (comentarios == null || comentarios.Count == 0 || Capturas == null)
            {
                return;
            }
            Dictionary<int, List<CapturaNovedadDTO>> porComentario = LeerCapturasSinRomper(
                () => Capturas.LeerDeComentarios(comentarios.Select(c => c.Id)), f => f.ComentarioId ?? 0);
            foreach (ComentarioFeedbackDTO comentario in comentarios)
            {
                if (porComentario.TryGetValue(comentario.Id, out List<CapturaNovedadDTO> capturas))
                {
                    comentario.Capturas = capturas;
                    comentario.TieneImagen = true;
                }
            }
        }

        private static Dictionary<int, List<CapturaNovedadDTO>> LeerCapturasSinRomper(Func<List<CapturaNovedadFila>> leer, Func<CapturaNovedadFila, int> clave)
        {
            try
            {
                return ReglasCapturasNovedades.Agrupar(leer(), clave);
            }
            catch (Exception ex)
            {
                RegistrarFalloCapturas("no se pudieron leer las capturas; se sirven sin ellas", ex);
                return new Dictionary<int, List<CapturaNovedadDTO>>();
            }
        }

        /// <summary>La primera captura del blob (para GET .../Imagen de los clientes de una sola imagen), o null.</summary>
        private async System.Threading.Tasks.Task<ImagenComentarioNovedad> LeerPrimeraCaptura(Func<List<CapturaNovedadFila>> leer)
        {
            if (Capturas == null || AlmacenCapturas?.Configurado != true)
            {
                return null;
            }
            CapturaNovedadFila primera;
            try
            {
                primera = (leer() ?? new List<CapturaNovedadFila>()).OrderBy(f => f.Orden).ThenBy(f => f.Id).FirstOrDefault();
            }
            catch (Exception ex)
            {
                RegistrarFalloCapturas("no se pudo leer la primera captura", ex);
                return null;
            }
            if (primera == null)
            {
                return null;
            }
            byte[] contenido = await AlmacenCapturas.Descargar(primera.Ruta).ConfigureAwait(false);
            return contenido == null ? null : new ImagenComentarioNovedad { Imagen = contenido, ImagenTipo = primera.Tipo };
        }

        private HttpResponseMessage RespuestaImagen(ImagenComentarioNovedad imagen)
        {
            if (imagen?.Imagen == null)
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(imagen.Imagen)
            };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(imagen.ImagenTipo) ? ReglasFeedbackNovedades.TIPO_PNG : imagen.ImagenTipo.Trim());
            return respuesta;
        }

        // GET api/Novedades/Capturas/7  → la captura con su content-type. Se ve si se ve su novedad (privadas, #650).
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Capturas/{id:int}")]
        public async System.Threading.Tasks.Task<HttpResponseMessage> GetCaptura(int id)
        {
            if (Capturas == null || AlmacenCapturas?.Configurado != true)
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            CapturaNovedadFila captura = Capturas.Leer(id);
            if (captura == null || !PuedeVerNovedad(captura.NovedadId))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            byte[] contenido = await AlmacenCapturas.Descargar(captura.Ruta).ConfigureAwait(false);
            HttpResponseMessage respuesta = RespuestaImagen(contenido == null ? null
                : new ImagenComentarioNovedad { Imagen = contenido, ImagenTipo = captura.Tipo });
            if (respuesta.IsSuccessStatusCode)
            {
                // Una captura no cambia nunca; privada: que no la guarde ningún proxy
                respuesta.Headers.CacheControl = new CacheControlHeaderValue { Private = true, MaxAge = TimeSpan.FromHours(1) };
            }
            return respuesta;
        }

        // POST api/Novedades/Capturas/Migrar?aplicar=false&maximo=25  (Dirección / Informática; fuera de horario)
        // Pasa las imágenes de antes (varbinary) al blob, de una en una: sube, comprueba que lo subido es idéntico y
        // solo entonces apunta la captura y vacía la columna. Idempotente: se puede lanzar tantas veces como haga falta
        // (ruta fija por imagen). Sin aplicar, solo mira: cuántas quedan y si están la tabla y el contenedor.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/Capturas/Migrar")]
        [ResponseType(typeof(MigracionCapturasDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostMigrarCapturas(bool aplicar = false, int? maximo = null)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (Capturas == null || AlmacenCapturas == null)
            {
                return StatusCode(HttpStatusCode.NotImplemented);
            }
            var resultado = new MigracionCapturasDTO
            {
                Aplicar = aplicar,
                AlmacenConfigurado = AlmacenCapturas.Configurado,
                Contenedor = AlmacenCapturas.Contenedor,
                TablaDisponible = Capturas.Disponible(),
                PendientesAntes = Capturas.ContarPendientes()
            };
            if (resultado.AlmacenConfigurado)
            {
                try
                {
                    resultado.ContenedorExiste = await AlmacenCapturas.ExisteContenedor().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    resultado.Errores.Add(ex.Message);
                }
            }
            if (!resultado.TablaDisponible || !resultado.AlmacenConfigurado || resultado.ContenedorExiste != true)
            {
                resultado.Mensaje = !resultado.TablaDisponible ? "Falta lanzar Scripts/NovedadesCapturasABlob.sql."
                    : !resultado.AlmacenConfigurado ? $"Falta la cadena de conexión {Infraestructure.PreparacionAlmacen.AlmacenFotosBultosAzure.CLAVE_CONEXION}."
                    : $"Falta crear el contenedor privado «{resultado.Contenedor}» en la cuenta de almacenamiento (o no se ha podido comprobar).";
                return Ok(resultado);
            }
            if (!aplicar)
            {
                resultado.Mensaje = "Modo mirar: no se ha tocado nada. Repita con aplicar=true para migrar.";
                return Ok(resultado);
            }
            foreach (ImagenPendienteMigrar imagen in Capturas.LeerPendientes(ReglasCapturasNovedades.PorPasada(maximo)) ?? new List<ImagenPendienteMigrar>())
            {
                string referencia = $"{imagen.Origen} {imagen.Id}";
                try
                {
                    string tipo = ReglasCapturasNovedades.TipoDeImagenGuardada(imagen.Imagen, imagen.ImagenTipo);
                    var subida = new CapturaSubida
                    {
                        Ruta = ReglasCapturasNovedades.RutaMigrada(imagen.Origen, imagen.Id, tipo),
                        Tipo = tipo,
                        Bytes = imagen.Imagen.Length
                    };
                    await AlmacenCapturas.Subir(subida.Ruta, imagen.Imagen, tipo).ConfigureAwait(false);
                    // Primero el blob, comprobado byte a byte; solo entonces se vacía la columna
                    byte[] comprobacion = await AlmacenCapturas.Descargar(subida.Ruta).ConfigureAwait(false);
                    if (comprobacion == null || !comprobacion.SequenceEqual(imagen.Imagen))
                    {
                        resultado.Errores.Add($"{referencia}: lo leído del blob no coincide con lo subido; no se vacía la columna.");
                        continue;
                    }
                    if (Capturas.RegistrarMigrada(imagen, subida))
                    {
                        resultado.Migradas.Add(new CapturaMigradaDTO { Origen = imagen.Origen, Id = imagen.Id, Ruta = subida.Ruta, Bytes = subida.Bytes });
                    }
                }
                catch (Exception ex)
                {
                    resultado.Errores.Add($"{referencia}: {ex.Message}");
                }
            }
            resultado.PendientesDespues = Capturas.ContarPendientes();
            int quedan = (resultado.PendientesDespues?.Novedades ?? 0) + (resultado.PendientesDespues?.Comentarios ?? 0);
            resultado.Mensaje = $"Migradas {resultado.Migradas.Count}; quedan {quedan}.";
            return Ok(resultado);
        }

        private static void RegistrarFalloCapturas(string que, Exception ex, bool siempre = false)
        {
            if (siempre || Interlocked.Exchange(ref capturasFalloRegistrado, 1) == 0)
            {
                RegistrarSinRomper(new Exception("Novedades (NestoAPI#754): " + que + ". " + ex.Message, ex));
            }
        }

        #endregion

        #region NestoAPI#616: adjuntos (PDF e imágenes)

        private static int adjuntosFalloRegistrado;

        /// <summary>
        /// NestoAPI#616: la lista de adjuntos (sin contenido) de cada novedad, con UNA consulta para todas.
        /// Si falla, las novedades salen igual con la lista vacía y el fallo va a ELMAH una sola vez.
        /// </summary>
        internal void RellenarAdjuntos<T>(List<T> novedades) where T : NovedadDTO
        {
            if (novedades == null || novedades.Count == 0)
            {
                return;
            }
            foreach (T novedad in novedades)
            {
                novedad.Adjuntos = new List<AdjuntoNovedadResumenDTO>();
            }
            if (Adjuntos == null)
            {
                return;
            }
            List<AdjuntoNovedadFila> filas;
            try
            {
                filas = Adjuntos.LeerResumen(novedades.Select(n => n.Id)) ?? new List<AdjuntoNovedadFila>();
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref adjuntosFalloRegistrado, 1) == 0)
                {
                    RegistrarSinRomper(new Exception("Novedades (#616): no se pudieron leer los adjuntos; se sirven sin ellos. " + ex.Message, ex));
                }
                return;
            }
            Dictionary<int, List<AdjuntoNovedadResumenDTO>> porNovedad = filas
                .GroupBy(f => f.NovedadId)
                .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Orden).ThenBy(f => f.Id).Select(f => f.AResumen()).ToList());
            foreach (T novedad in novedades)
            {
                if (porNovedad.TryGetValue(novedad.Id, out List<AdjuntoNovedadResumenDTO> adjuntos))
                {
                    novedad.Adjuntos = adjuntos;
                }
            }
        }

        // GET api/Novedades/5/Adjuntos  → [{ Id, Nombre, Tipo, Tamano, Orden }] (sin el contenido)
        // Misma autorización que leer las novedades.
        [HttpGet]
        [Route("api/Novedades/{id:int}/Adjuntos")]
        [ResponseType(typeof(List<AdjuntoNovedadDTO>))]
        public IHttpActionResult GetAdjuntos(int id)
        {
            if (!PuedeVerNovedad(id))
            {
                return NotFound(); // NestoAPI#650
            }
            if (Adjuntos == null)
            {
                return Ok(new List<AdjuntoNovedadDTO>());
            }
            return Ok((Adjuntos.LeerResumen(new[] { id }) ?? new List<AdjuntoNovedadFila>())
                .Where(f => f.NovedadId == id)
                .OrderBy(f => f.Orden).ThenBy(f => f.Id)
                .Select(f => f.ADto())
                .ToList());
        }

        // GET api/Novedades/Adjuntos/7  → el fichero, para guardarlo o abrirlo con el visor del sistema
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Adjuntos/{id:int}")]
        public HttpResponseMessage GetAdjunto(int id)
        {
            AdjuntoNovedadContenido adjunto = Adjuntos?.Leer(id);
            if (adjunto?.Contenido == null || !PuedeVerNovedad(adjunto.NovedadId))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(adjunto.Contenido)
            };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(adjunto.Tipo) ? "application/octet-stream" : adjunto.Tipo.Trim());
            string nombre = string.IsNullOrWhiteSpace(adjunto.Nombre) ? "adjunto" : adjunto.Nombre.Trim();
            // filename="..." en ASCII (sin tildes) para los clientes viejos y filename* (RFC 5987, UTF-8)
            // con el nombre tal cual: «Normas cupón.pdf» llega con su tilde.
            respuesta.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"" + ReglasAdjuntosNovedades.NombreAscii(nombre) + "\"",
                FileNameStar = nombre
            };
            respuesta.Content.Headers.ContentLength = adjunto.Contenido.Length;
            return respuesta;
        }

        // POST api/Novedades/5/Adjuntos  multipart/form-data, el fichero en el campo «fichero» (uno o varios)
        // → 201 con los adjuntos creados. Solo Dirección / Informática.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/{id:int}/Adjuntos")]
        [ResponseType(typeof(List<AdjuntoNovedadDTO>))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostAdjuntos(int id)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (Request.Content == null || !Request.Content.IsMimeMultipartContent())
            {
                return Content(HttpStatusCode.UnsupportedMediaType, new HttpError(
                    $"Envía los ficheros como multipart/form-data en el campo «{ReglasAdjuntosNovedades.CAMPO_FICHERO}»."));
            }
            if (!Adjuntos.ExisteNovedad(id))
            {
                return NotFound();
            }
            MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (!string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    continue; // otros campos del formulario
                }
                byte[] contenido = await parte.ReadAsByteArrayAsync().ConfigureAwait(false);
                ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, contenido));
            }
            ValidacionAdjuntosNovedad validacion = ReglasAdjuntosNovedades.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.TipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(validacion.Error))
                    : (IHttpActionResult)BadRequest(validacion.Error);
            }
            List<AdjuntoNovedadDTO> creados = Adjuntos.Crear(id, validacion.Adjuntos, User?.Identity?.Name);
            return Content(HttpStatusCode.Created, creados);
        }

        // DELETE api/Novedades/Adjuntos/7  → 204. Solo Dirección / Informática.
        [HttpDelete]
        [Authorize]
        [Route("api/Novedades/Adjuntos/{id:int}")]
        public IHttpActionResult DeleteAdjunto(int id)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            return Adjuntos.Borrar(id) ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : NotFound();
        }

        #endregion

        #region NestoAPI#711: vídeo de la novedad (como mucho uno por versión)

        private static int videosFalloRegistrado;

        /// <summary>
        /// NestoAPI#711: TieneVideo de cada novedad, con UNA consulta para todas. Si falla (o la columna aún no existe),
        /// las novedades salen igual sin vídeo y el fallo va a ELMAH una sola vez.
        /// </summary>
        internal void RellenarVideos<T>(List<T> novedades) where T : NovedadDTO
        {
            if (novedades == null || novedades.Count == 0 || Videos == null)
            {
                return;
            }
            Dictionary<int, int?> conVideo;
            try
            {
                conVideo = Videos.LeerConVideo() ?? new Dictionary<int, int?>();
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref videosFalloRegistrado, 1) == 0)
                {
                    RegistrarSinRomper(new Exception("Novedades (#711): no se pudo leer qué novedades tienen vídeo; se sirven sin él. " + ex.Message, ex));
                }
                return;
            }
            foreach (T novedad in novedades)
            {
                novedad.TieneVideo = conVideo.TryGetValue(novedad.Id, out int? tamano);
                novedad.VideoTamano = novedad.TieneVideo ? tamano : null;
            }
        }

        // GET api/Novedades/5/Video  → el MP4 (video/mp4). Con «Range: bytes=…» contesta 206 con ese trozo, para que el
        // reproductor pueda saltar adelante y atrás; 416 si el trozo empieza después del final. Misma autorización que
        // la imagen de la novedad. No cuenta como reproducción: eso es POST .../Video/Reproduccion (el reproductor
        // pide el vídeo a trozos muchas veces).
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/{id:int}/Video")]
        public async System.Threading.Tasks.Task<HttpResponseMessage> GetVideo(int id)
        {
            if (Videos == null || AlmacenVideos == null || !PuedeVerNovedad(id))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            VideoNovedadFila novedad = Videos.Leer(id);
            if (novedad == null || !novedad.Publicada || string.IsNullOrWhiteSpace(novedad.Video))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            if (!AlmacenVideos.Configurado)
            {
                return Request.CreateErrorResponse(HttpStatusCode.ServiceUnavailable, "El almacenamiento de los vídeos no está configurado.");
            }
            byte[] contenido = await AlmacenVideos.Descargar(novedad.Video.Trim()).ConfigureAwait(false);
            if (contenido == null)
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            return RespuestaConRango(Request, contenido, ReglasVideoNovedades.TIPO_MP4);
        }

        /// <summary>
        /// NestoAPI#711: el 200 (entero), 206 (el trozo pedido) o 416 según la cabecera Range. Siempre con
        /// Accept-Ranges: bytes, para que el reproductor sepa que puede pedir trozos.
        /// </summary>
        internal static HttpResponseMessage RespuestaConRango(HttpRequestMessage request, byte[] contenido, string tipo)
        {
            string cabecera = request?.Headers?.Range?.ToString();
            ResultadoRango rango = RangoBytesHttp.Calcular(cabecera, contenido.Length);
            HttpResponseMessage respuesta;
            switch (rango.Tipo)
            {
                case TipoRespuestaRango.NoSatisfacible:
                    respuesta = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        Content = new ByteArrayContent(new byte[0])
                    };
                    respuesta.Content.Headers.ContentRange = new ContentRangeHeaderValue(contenido.Length);
                    break;
                case TipoRespuestaRango.Parcial:
                    respuesta = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(contenido, (int)rango.Desde, (int)rango.Longitud)
                    };
                    respuesta.Content.Headers.ContentRange = new ContentRangeHeaderValue(rango.Desde, rango.Hasta, contenido.Length);
                    respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                    respuesta.Content.Headers.ContentLength = rango.Longitud;
                    break;
                default:
                    respuesta = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(contenido)
                    };
                    respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                    respuesta.Content.Headers.ContentLength = contenido.Length;
                    break;
            }
            respuesta.Headers.AcceptRanges.Add("bytes");
            return respuesta;
        }

        // POST api/Novedades/5/Video  → 200 { NovedadId, TieneVideo: true, VideoTamano }. Solo Dirección / Informática.
        // El MP4 en multipart/form-data (campo «fichero») o en el cuerpo tal cual con Content-Type: video/mp4.
        // Máximo 10 MB. 409 si otra novedad de la misma versión y ámbito ya tiene vídeo (como mucho uno por versión);
        // volver a subirlo a la misma novedad lo sustituye.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/{id:int}/Video")]
        [ResponseType(typeof(VideoNovedadDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostVideo(int id)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (Videos == null || AlmacenVideos == null)
            {
                return Content(HttpStatusCode.ServiceUnavailable, new HttpError("Los vídeos de las novedades no están disponibles."));
            }
            if (Request.Content == null)
            {
                return BadRequest("No ha llegado ningún vídeo.");
            }

            (string nombre, string tipo, byte[] contenido) = await LeerVideoDeLaPeticion().ConfigureAwait(false);
            (string error, bool tipoNoPermitido) = ReglasVideoNovedades.Validar(nombre, tipo, contenido);
            if (error != null)
            {
                return tipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(error))
                    : (IHttpActionResult)BadRequest(error);
            }

            if (!Videos.AdmiteVideos())
            {
                return BadRequest(ReglasVideoNovedades.MENSAJE_SIN_COLUMNA);
            }
            VideoNovedadFila novedad = Videos.Leer(id);
            if (novedad == null)
            {
                return NotFound();
            }
            if (string.IsNullOrWhiteSpace(novedad.Version))
            {
                return BadRequest(ReglasVideoNovedades.MENSAJE_SIN_VERSION);
            }
            if (!AlmacenVideos.Configurado)
            {
                return Content(HttpStatusCode.ServiceUnavailable, new HttpError("El almacenamiento de los vídeos no está configurado."));
            }

            // Primero el blob y después la columna: una columna sin blob diría que hay un vídeo que no existe
            string ruta = ReglasVideoNovedades.RutaDelBlob(id, Guid.NewGuid());
            await AlmacenVideos.Subir(ruta, contenido, ReglasVideoNovedades.TIPO_MP4).ConfigureAwait(false);

            ResultadoGuardarVideoNovedad resultado = Videos.GuardarVideo(id, ruta, contenido.Length, User?.Identity?.Name);
            if (resultado == null || !resultado.Guardado)
            {
                await BorrarBlobSinRomper(ruta).ConfigureAwait(false);
                if (resultado?.OtraNovedadId != null)
                {
                    return Content(HttpStatusCode.Conflict, new HttpError(
                        ReglasVideoNovedades.MensajeYaHayVideo(resultado.Version ?? novedad.Version, resultado.OtraNovedadId.Value, resultado.OtroTitulo)));
                }
                return BadRequest(ReglasVideoNovedades.MENSAJE_SIN_COLUMNA);
            }
            if (!string.IsNullOrWhiteSpace(resultado.RutaAnterior) && resultado.RutaAnterior.Trim() != ruta)
            {
                await BorrarBlobSinRomper(resultado.RutaAnterior.Trim()).ConfigureAwait(false);
            }
            return Ok(new VideoNovedadDTO { NovedadId = id, TieneVideo = true, VideoTamano = contenido.Length });
        }

        /// <summary>El vídeo del multipart (campo «fichero» o la primera parte con fichero) o, si no, el cuerpo tal cual.</summary>
        private async System.Threading.Tasks.Task<(string Nombre, string Tipo, byte[] Contenido)> LeerVideoDeLaPeticion()
        {
            if (Request.Content.IsMimeMultipartContent())
            {
                MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
                foreach (HttpContent parte in partes.Contents)
                {
                    ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                    string campo = disposicion?.Name?.Trim('"');
                    string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                    if (!string.Equals(campo, ReglasVideoNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                    {
                        continue; // otros campos del formulario
                    }
                    return (nombre, parte.Headers.ContentType?.MediaType, await parte.ReadAsByteArrayAsync().ConfigureAwait(false));
                }
                return (null, null, null);
            }
            string nombreCuerpo = Request.Content.Headers.ContentDisposition?.FileNameStar
                ?? Request.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            return (nombreCuerpo, Request.Content.Headers.ContentType?.MediaType, await Request.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
        }

        // DELETE api/Novedades/5/Video  → 204 (404 si no tenía). Solo Dirección / Informática.
        [HttpDelete]
        [Authorize]
        [Route("api/Novedades/{id:int}/Video")]
        public async System.Threading.Tasks.Task<IHttpActionResult> DeleteVideo(int id)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (Videos == null)
            {
                return NotFound();
            }
            string ruta = Videos.QuitarVideo(id, User?.Identity?.Name);
            if (string.IsNullOrWhiteSpace(ruta))
            {
                return NotFound();
            }
            await BorrarBlobSinRomper(ruta.Trim()).ConfigureAwait(false);
            return StatusCode(HttpStatusCode.NoContent);
        }

        // POST api/Novedades/5/Video/Reproduccion  → 204. Lo llama el cliente al empezar a reproducir: quién y cuándo
        // (para saber si se ven). Si no se puede apuntar, contesta 204 igual: contar nunca estorba al que lo está viendo.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/{id:int}/Video/Reproduccion")]
        public IHttpActionResult PostReproduccionVideo(int id)
        {
            if (!PuedeVerNovedad(id))
            {
                return NotFound();
            }
            try
            {
                Videos?.RegistrarReproduccion(id, ReglasFeedbackNovedades.ClaveUsuario(User), ReglasFeedbackNovedades.Cliente(User));
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception($"Novedades (#711): no se pudo apuntar la reproducción del vídeo de la novedad {id}. " + ex.Message, ex));
            }
            return StatusCode(HttpStatusCode.NoContent);
        }

        /// <summary>Un blob que sobra (el anterior o uno que no se ha llegado a usar). Si falla, solo queda huérfano: a ELMAH.</summary>
        private async System.Threading.Tasks.Task BorrarBlobSinRomper(string ruta)
        {
            if (AlmacenVideos == null)
            {
                return;
            }
            try
            {
                await AlmacenVideos.Borrar(ruta).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception($"Novedades (#711): no se pudo borrar el vídeo «{ruta}»; queda huérfano en el almacenamiento. " + ex.Message, ex));
            }
        }

        #endregion

        #region NestoAPI#520: feedback de los usuarios (votos y comentarios)

        // Quién puede leer el feedback de todos para el desarrollo (revisión diaria, como ELMAH).
        internal const string GRUPO_INFORMATICA = "Informatica";
        private static int feedbackFalloRegistrado;

        /// <summary>
        /// Añade a cada novedad sus votos, el voto de quien pregunta y el nº de comentarios, con UNA
        /// consulta para todas (nada de una por novedad). Si el feedback falla (p. ej. tablas aún no
        /// creadas), las Novedades salen igual y el fallo se registra en ELMAH una sola vez.
        /// </summary>
        internal List<NovedadDTO> ConFeedback(List<NovedadDTO> novedades)
        {
            if (feedback == null || novedades.Count == 0)
            {
                return novedades;
            }
            List<NovedadConFeedbackDTO> conFeedback = novedades.Select(NovedadConFeedbackDTO.Desde).ToList();
            return RellenarFeedback(conFeedback) ? conFeedback.Cast<NovedadDTO>().ToList() : novedades;
        }

        /// <summary>
        /// Rellena en su sitio votos, voto propio y nº de comentarios. False si no se ha podido (sin
        /// feedback o fallo de las tablas): quien llama sirve las novedades sin él.
        /// </summary>
        internal bool RellenarFeedback<T>(List<T> novedades) where T : NovedadConFeedbackDTO
        {
            if (feedback == null || novedades.Count == 0)
            {
                return false;
            }
            List<ResumenFeedbackNovedad> resumen;
            try
            {
                resumen = feedback.LeerResumen(novedades.Select(n => n.Id), ReglasFeedbackNovedades.ClaveUsuario(User))
                    ?? new List<ResumenFeedbackNovedad>();
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref feedbackFalloRegistrado, 1) == 0)
                {
                    try
                    {
                        ElmahHelper.Log(new Exception("Novedades (#520): no se pudo leer el feedback; se sirven sin votos ni comentarios. " + ex.Message, ex));
                    }
                    catch
                    {
                        // El diagnóstico nunca rompe las Novedades.
                    }
                }
                return false;
            }
            Dictionary<int, ResumenFeedbackNovedad> porNovedad = resumen.GroupBy(r => r.NovedadId).ToDictionary(g => g.Key, g => g.First());
            foreach (T novedad in novedades)
            {
                porNovedad.TryGetValue(novedad.Id, out ResumenFeedbackNovedad r);
                novedad.VotosPositivos = r?.Positivos ?? 0;
                novedad.VotosNegativos = r?.Negativos ?? 0;
                novedad.MiVoto = r?.MiVoto;
                novedad.NumeroComentarios = r?.Comentarios ?? 0;
            }
            return true;
        }

        // PUT api/Novedades/5/Voto  { "Voto": 1 | -1 | 0 }   (0 = quitar el voto)
        [HttpPut]
        [Authorize]
        [Route("api/Novedades/{id:int}/Voto")]
        public async System.Threading.Tasks.Task<IHttpActionResult> PutVoto(int id, [FromBody] VotoNovedadDTO voto)
        {
            string usuario = ReglasFeedbackNovedades.ClaveUsuario(User);
            if (usuario == null)
            {
                return Unauthorized();
            }
            if (voto == null || !ReglasFeedbackNovedades.EsVotoValido(voto.Voto))
            {
                return BadRequest("El voto debe ser 1 (me gusta), -1 (no me gusta) o 0 (quitar el voto).");
            }
            if (!PuedeVerNovedad(id) || !feedback.ExisteNovedad(id))
            {
                return NotFound();
            }
            // NestoAPI#650: una privada no se vota (quitar un voto de cuando era pública, sí)
            if (voto.Voto != 0 && Privacidad().EsPrivada(id))
            {
                return BadRequest(PrivacidadNovedades.ERROR_VOTO_PRIVADA);
            }
            feedback.Votar(id, usuario, ReglasFeedbackNovedades.Cliente(User), voto.Voto);
            if (voto.Voto != 0)
            {
                string titulo = feedback.LeerTituloNovedad(id);
                _ = await AvisarActividad(id, 0,
                    $"{ReglasFeedbackNovedades.NombreVisible(User)} ha votado {(voto.Voto > 0 ? "👍" : "👎")} en Novedades",
                    string.IsNullOrWhiteSpace(titulo) ? $"Novedad {id}" : titulo, null).ConfigureAwait(false);
            }
            return StatusCode(HttpStatusCode.NoContent);
        }

        // GET api/Novedades/5/Comentarios
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/{id:int}/Comentarios")]
        [ResponseType(typeof(List<ComentarioNovedadDTO>))]
        public IHttpActionResult GetComentarios(int id)
        {
            if (!PuedeVerNovedad(id))
            {
                return NotFound(); // NestoAPI#650
            }
            List<ComentarioNovedadDTO> comentarios = feedback.LeerComentarios(id, ReglasFeedbackNovedades.ClaveUsuario(User));
            RellenarCapturasComentarios(comentarios); // NestoAPI#754
            return Ok(comentarios);
        }

        // POST api/Novedades/5/Comentarios  { "Texto": "...", "ImagenBase64": "...", "VersionCliente": "1.10.29.1" }
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/{id:int}/Comentarios")]
        [ResponseType(typeof(ComentarioNovedadDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostComentario(int id, [FromBody] NuevoComentarioNovedadDTO comentario)
        {
            string usuario = ReglasFeedbackNovedades.ClaveUsuario(User);
            if (usuario == null)
            {
                return Unauthorized();
            }
            string error = ReglasFeedbackNovedades.Validar(comentario, out List<CapturaValidada> capturasValidadas);
            if (error != null)
            {
                return BadRequest(error);
            }
            if (!PuedeVerNovedad(id) || !feedback.ExisteNovedad(id))
            {
                return NotFound();
            }
            CapturasPreparadas capturas = await PrepararCapturas(capturasValidadas).ConfigureAwait(false); // NestoAPI#754
            if (capturas.Error != null)
            {
                return ErrorCapturas(capturas);
            }
            var aGrabar = new ComentarioNovedadAGrabar
            {
                NovedadId = id,
                Usuario = usuario,
                NombreVisible = ReglasFeedbackNovedades.NombreVisible(User),
                Cliente = ReglasFeedbackNovedades.Cliente(User),
                VersionCliente = string.IsNullOrWhiteSpace(comentario.VersionCliente) ? null
                    : comentario.VersionCliente.Trim().Substring(0, Math.Min(30, comentario.VersionCliente.Trim().Length)),
                Texto = comentario.Texto.Trim(),
                Imagen = capturas.Imagen,
                ImagenTipo = capturas.ImagenTipo
            };
            int nuevoId = feedback.CrearComentario(aGrabar);
            List<CapturaNovedadDTO> capturasGrabadas = RegistrarCapturas(id, nuevoId, capturas, usuario);
            // Recordatorios de respuesta: si es el esperado, ya ha contestado; si estaba Cerrada, se reabre (Carlos 09/11/26: comente quien comente)
            bool reabierta = AlComentarQuitarEspera(id, usuario);
            // NestoAPI#537: a quien se mencione con @ le llega el aviso
            List<string> avisados = await AvisarMenciones(id, nuevoId, aGrabar.Texto, aGrabar.NombreVisible, User?.Identity?.Name, null).ConfigureAwait(false);
            string tituloComentado = feedback.LeerTituloNovedad(id);
            string tituloAviso = reabierta
                ? (string.IsNullOrWhiteSpace(tituloComentado) ? $"{aGrabar.NombreVisible} ha reabierto su sugerencia en Novedades"
                    : $"{aGrabar.NombreVisible} ha reabierto «{tituloComentado}»")
                : (string.IsNullOrWhiteSpace(tituloComentado) ? $"{aGrabar.NombreVisible} ha comentado en Novedades"
                    : $"{aGrabar.NombreVisible} ha comentado «{tituloComentado}»");
            avisados.Add(await AvisarActividad(id, nuevoId, tituloAviso, aGrabar.Texto, aGrabar.Texto).ConfigureAwait(false));
            // NestoAPI#936: en una privada con invitados, a los demás que están en ella
            await AvisarALaConversacion(id, nuevoId, tituloAviso, aGrabar.Texto, avisados.Concat(new[] { usuario, User?.Identity?.Name })).ConfigureAwait(false);
            return Ok(new ComentarioNovedadDTO
            {
                Id = nuevoId,
                NovedadId = id,
                NombreVisible = aGrabar.NombreVisible,
                Cliente = aGrabar.Cliente,
                VersionCliente = aGrabar.VersionCliente,
                Texto = aGrabar.Texto,
                Fecha = DateTime.Now,
                TieneImagen = capturas.Imagen != null || capturasGrabadas.Count > 0,
                Capturas = capturasGrabadas,
                EsMio = true
            });
        }

        // POST api/Novedades/5/Comentarios/Asistente  { "Texto": "...", "ComentariosContestados": [1] }
        // NestoAPI#531: el asistente IA contesta como él mismo (solo Dirección / Informática, que
        // es desde donde se lanza). Lo contestado queda revisado.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/{id:int}/Comentarios/Asistente")]
        [ResponseType(typeof(ComentarioNovedadDTO))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostComentarioAsistente(int id, [FromBody] NuevoComentarioAsistenteDTO comentario)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string error = ReglasFeedbackNovedades.Validar(comentario, out List<CapturaValidada> capturasValidadas);
            if (error != null)
            {
                return BadRequest(error);
            }
            if (!feedback.ExisteNovedad(id))
            {
                return NotFound();
            }
            CapturasPreparadas capturas = await PrepararCapturas(capturasValidadas).ConfigureAwait(false); // NestoAPI#754
            if (capturas.Error != null)
            {
                return ErrorCapturas(capturas);
            }
            var aGrabar = new ComentarioNovedadAGrabar
            {
                NovedadId = id,
                Usuario = ReglasFeedbackNovedades.USUARIO_ASISTENTE,
                NombreVisible = ReglasFeedbackNovedades.NOMBRE_ASISTENTE,
                Cliente = ReglasFeedbackNovedades.CLIENTE_ASISTENTE,
                Texto = comentario.Texto.Trim(),
                Imagen = capturas.Imagen,
                ImagenTipo = capturas.ImagenTipo
            };
            int nuevoId = feedback.CrearComentario(aGrabar);
            List<CapturaNovedadDTO> capturasGrabadas = RegistrarCapturas(id, nuevoId, capturas, ReglasFeedbackNovedades.USUARIO_ASISTENTE);
            if (comentario.EsperaRespuesta)
            {
                MarcarEsperaRespuesta(id, aGrabar.Texto);
            }
            List<int> contestados = (comentario.ComentariosContestados ?? new List<int>()).Distinct().ToList();
            foreach (int contestado in contestados)
            {
                _ = feedback.MarcarRevisado(contestado);
            }
            List<string> avisados = await AvisarALosContestados(id, nuevoId, aGrabar.Texto, contestados).ConfigureAwait(false);
            List<string> mencionados = await AvisarMenciones(id, nuevoId, aGrabar.Texto, aGrabar.NombreVisible, ReglasFeedbackNovedades.USUARIO_ASISTENTE, avisados).ConfigureAwait(false);
            string supervisorAvisado = await AvisarAlSupervisorDeLaRespuestaDelAsistente(id, nuevoId, aGrabar.Texto, avisados).ConfigureAwait(false);
            await AvisarALaConversacion(id, nuevoId, ReglasFeedbackNovedades.NOMBRE_ASISTENTE + " ha contestado en Novedades", aGrabar.Texto,
                avisados.Concat(mencionados).Concat(new[] { supervisorAvisado })).ConfigureAwait(false); // NestoAPI#936
            return Ok(new ComentarioNovedadDTO
            {
                Id = nuevoId,
                NovedadId = id,
                NombreVisible = aGrabar.NombreVisible,
                Cliente = aGrabar.Cliente,
                Texto = aGrabar.Texto,
                Fecha = DateTime.Now,
                TieneImagen = capturas.Imagen != null || capturasGrabadas.Count > 0,
                Capturas = capturasGrabadas,
                EsMio = false
            });
        }

        #region Recordatorios de respuesta (16/10/26)

        private static int esperaFalloRegistrado;

        /// <summary>
        /// El asistente ha preguntado algo: desde ahora se espera la respuesta (fecha de hoy, 0 recordatorios).
        /// NestoAPI#783: de los @mencionados en la pregunta (resueltos como en las menciones); sin ninguno, del
        /// autor. Nunca rompe la respuesta del asistente (p. ej. si aún no se ha lanzado el script).
        /// </summary>
        private void MarcarEsperaRespuesta(int novedadId, string texto)
        {
            if (EsperaRespuesta == null)
            {
                return;
            }
            try
            {
                _ = EsperaRespuesta.MarcarEspera(novedadId, DateTime.Now,
                    ReglasEsperaRespuestaNovedades.SerializarEsperados(MencionadosQuePuedenContestar(novedadId, texto)));
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception($"Novedades (recordatorios de respuesta): no se pudo marcar la espera de la {novedadId}. " + ex.Message, ex));
            }
        }

        /// <summary>
        /// NestoAPI#783: los @mencionados en <paramref name="texto"/> que existen en el ámbito de la novedad y pueden
        /// verla (lo mismo que recibe el aviso de la mención). Si algo falla, ninguno (se espera al autor).
        /// </summary>
        private List<MencionableDTO> MencionadosQuePuedenContestar(int novedadId, string texto)
        {
            List<string> menciones = ReglasMenciones.Extraer(texto);
            if (feedback == null || menciones.Count == 0)
            {
                return new List<MencionableDTO>();
            }
            try
            {
                bool deNestoApp = EsDeNestoApp(feedback.LeerAmbitoNovedad(novedadId));
                return ReglasMenciones.Resolver(menciones, feedback.LeerMencionables(deNestoApp), ReglasFeedbackNovedades.USUARIO_ASISTENTE)
                    .Where(m => PuedeRecibirAviso(novedadId, m.Clave))
                    .ToList();
            }
            catch (Exception ex)
            {
                RegistrarSinRomper(new Exception($"Novedades (recordatorios de respuesta): no se pudieron leer los mencionados de la {novedadId}. " + ex.Message, ex));
                return new List<MencionableDTO>();
            }
        }

        /// <summary>
        /// NestoAPI#783: si comenta la persona a la que se espera (la @mencionada en la pregunta o, sin mención,
        /// el autor de la sugerencia), deja de esperarse su respuesta. Si estaba Cerrada, comente quien comente (menos el
        /// asistente) vuelve a Pendiente (devuelve true; Carlos 09/11/26). Nunca rompe el comentario.
        /// </summary>
        internal bool AlComentarQuitarEspera(int novedadId, string usuario)
        {
            if (EsperaRespuesta == null)
            {
                return false;
            }
            try
            {
                // En las apps la clave es el Id de Identity y el mencionable va por el UserName: se comparan los dos
                DecisionAlComentar decision = ReglasEsperaRespuestaNovedades.AlComentar(EsperaRespuesta.Leer(novedadId), usuario, User?.Identity?.Name);
                if (!decision.BorrarEspera)
                {
                    return false;
                }
                EsperaRespuesta.BorrarEspera(novedadId, decision.Reabrir, User?.Identity?.Name);
                return decision.Reabrir;
            }
            catch (Exception ex)
            {
                // Una sola vez por proceso: si faltan las columnas, fallaría en cada comentario.
                if (Interlocked.Exchange(ref esperaFalloRegistrado, 1) == 0)
                {
                    RegistrarSinRomper(new Exception($"Novedades (recordatorios de respuesta): no se pudo quitar la espera de la {novedadId}. " + ex.Message, ex));
                }
                return false;
            }
        }

        // POST api/Novedades/RecordatoriosRespuesta?ensayo=true  (Dirección / Informática)
        // Lo que haría hoy el job de las 9:00 (ensayo, por defecto) o, con ensayo=false, hacerlo ya (solo si el
        // interruptor Novedades:RecordatoriosRespuesta está a true).
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/RecordatoriosRespuesta")]
        [ResponseType(typeof(List<ResultadoRecordatorioRespuestaDTO>))]
        public async System.Threading.Tasks.Task<IHttpActionResult> PostRecordatoriosRespuesta(bool ensayo = true)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            var recordatorios = new RecordatoriosRespuestaNovedades(EsperaRespuesta, feedback, Notificaciones,
                () => DateTime.Now, RecordatoriosRespuestaNovedades.EsLaborableOficina, RecordatoriosRespuestaNovedadesJobsService.Activo,
                Privacidad, QuienesRevisan);
            return Ok(await recordatorios.Ejecutar(ensayo).ConfigureAwait(false));
        }

        #endregion

        internal const string TIPO_NOTIFICACION_RESPUESTA = "NovedadComentario";

        /// <summary>Sugerencia 1183: Datos["mencion"] = "1" en el aviso al @mencionado (la campana de Nesto lo distingue).</summary>
        internal const string DATO_MENCION = "mencion";

        internal const string SUPERVISOR_ACTIVIDAD_POR_DEFECTO = "Carlos";
        private const string DOMINIO = "NUEVAVISION\\";

        /// <summary>
        /// Carlos, 28/09/26: a quién avisar de la actividad de los usuarios (parámetro
        /// AvisarActividadNovedadesA de «(defecto)»; sin fila, Carlos; "0" o vacío, a nadie).
        /// </summary>
        internal string SupervisorActividad()
        {
            if (LectorParametros == null)
            {
                return null;
            }
            string valor = LectorParametros.LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, Constantes.ParametrosUsuario.AVISAR_ACTIVIDAD_NOVEDADES_A);
            if (valor == null)
            {
                return SUPERVISOR_ACTIVIDAD_POR_DEFECTO;
            }
            valor = SinDominio(valor);
            return valor.Length == 0 || valor == "0" ? null : valor;
        }

        private static string SinDominio(string usuario) => usuario.Substring(usuario.IndexOf('\\') + 1).Trim();

        /// <summary>
        /// Carlos, 28/09/26: cada comentario, voto o sugerencia de un usuario le llega al supervisor
        /// (Carlos) por el programa donde se ha hecho: desde Nesto, a su campana (buzón + SignalR); desde
        /// NestoApp, push a su móvil. No se avisa de lo que hace él mismo, ni si ya le llega como @mención
        /// en el mismo texto. Nunca rompe la acción del usuario. Devuelve a quién se ha avisado (null = a nadie).
        /// </summary>
        private async System.Threading.Tasks.Task<string> AvisarActividad(int novedadId, int comentarioId, string titulo, string cuerpo, string textoConMenciones)
        {
            if (Notificaciones == null)
            {
                return null;
            }
            try
            {
                string supervisor = SupervisorActividad();
                if (supervisor == null || EsElMismoUsuario(User?.Identity?.Name, supervisor)
                    || !PuedeRecibirAviso(novedadId, supervisor)) // NestoAPI#650
                {
                    return null;
                }
                if (!string.IsNullOrEmpty(textoConMenciones) && ReglasMenciones.Resolver(ReglasMenciones.Extraer(textoConMenciones),
                        new List<MencionableDTO> { new MencionableDTO { Nombre = supervisor, Clave = supervisor } }, null).Any())
                {
                    return null;
                }
                cuerpo = cuerpo ?? string.Empty;
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = titulo,
                    Cuerpo = cuerpo.Length > 200 ? cuerpo.Substring(0, 197) + "…" : cuerpo,
                    Tipo = TIPO_NOTIFICACION_RESPUESTA,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION_RESPUESTA,
                        ["novedadId"] = novedadId.ToString()
                    }
                };
                if (comentarioId > 0)
                {
                    notificacion.Datos["comentarioId"] = comentarioId.ToString();
                }
                if (ReglasFeedbackNovedades.Cliente(User) == ReglasFeedbackNovedades.CLIENTE_NESTOAPP)
                {
                    _ = await Notificaciones.EnviarAUsuario(supervisor, Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
                }
                else
                {
                    await Notificaciones.GuardarEnBuzonDeUsuario(DOMINIO + supervisor, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                }
                return supervisor;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("Novedades: no se pudo avisar de la actividad al supervisor. " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>
        /// Carlos, 30/09/26: el asistente contestó a Laura y a Enrique y al supervisor no le llegó
        /// nada (AvisarActividad no avisa de lo que hace uno mismo, y el asistente contesta con su
        /// usuario). Lo que dice el asistente a los usuarios le llega también a su campana de Nesto,
        /// salvo que ya le haya llegado como autor contestado o como @mención. Nunca rompe la respuesta.
        /// </summary>
        private async System.Threading.Tasks.Task<string> AvisarAlSupervisorDeLaRespuestaDelAsistente(int novedadId, int comentarioId, string texto, List<string> yaAvisados)
        {
            if (Notificaciones == null)
            {
                return null;
            }
            try
            {
                string supervisor = SupervisorActividad();
                if (supervisor == null
                    || !PuedeRecibirAviso(novedadId, supervisor) // NestoAPI#650
                    || (yaAvisados ?? new List<string>()).Any(a => EsElMismoUsuario(a, supervisor))
                    || ReglasMenciones.Resolver(ReglasMenciones.Extraer(texto),
                        new List<MencionableDTO> { new MencionableDTO { Nombre = supervisor, Clave = supervisor } }, null).Any())
                {
                    return null;
                }
                await Notificaciones.GuardarEnBuzonDeUsuario(DOMINIO + supervisor, Constantes.Aplicaciones.NESTO, new NotificacionPushDTO
                {
                    Titulo = ReglasFeedbackNovedades.NOMBRE_ASISTENTE + " ha contestado en Novedades",
                    Cuerpo = texto.Length > 200 ? texto.Substring(0, 197) + "…" : texto,
                    Tipo = TIPO_NOTIFICACION_RESPUESTA,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION_RESPUESTA,
                        ["novedadId"] = novedadId.ToString(),
                        ["comentarioId"] = comentarioId.ToString()
                    }
                }).ConfigureAwait(false);
                return supervisor;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("Novedades: no se pudo avisar al supervisor de la respuesta del asistente. " + ex.Message, ex));
                return null;
            }
        }

        internal static bool EsElMismoUsuario(string nombreIdentidad, string usuario)
            => !string.IsNullOrWhiteSpace(nombreIdentidad)
               && string.Equals(SinDominio(nombreIdentidad), usuario, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Nesto#477: quien comentó se entera de que le hemos contestado. En Nesto (sin push) queda en
        /// su buzón, la campana de la barra; en NestoApp, push + buzón. Al pulsarla se abre la novedad
        /// en el comentario (Datos: novedadId, comentarioId). Nunca rompe la respuesta.
        /// </summary>
        private async System.Threading.Tasks.Task<List<string>> AvisarALosContestados(int novedadId, int respuestaId, string texto, List<int> contestados)
        {
            var avisados = new List<string>();
            if (Notificaciones == null || contestados.Count == 0)
            {
                return avisados;
            }
            try
            {
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = "Te han contestado en Novedades",
                    Cuerpo = ReglasFeedbackNovedades.NOMBRE_ASISTENTE + ": " + (texto.Length > 200 ? texto.Substring(0, 197) + "…" : texto),
                    Tipo = TIPO_NOTIFICACION_RESPUESTA,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION_RESPUESTA,
                        ["novedadId"] = novedadId.ToString(),
                        ["comentarioId"] = respuestaId.ToString()
                    }
                };
                IEnumerable<AutorComentarioNovedad> autores = feedback.LeerAutores(contestados)
                    .Where(a => !string.Equals(a.Usuario?.Trim(), ReglasFeedbackNovedades.USUARIO_ASISTENTE, StringComparison.OrdinalIgnoreCase))
                    // NestoAPI#650: si la han pasado a privada, solo a quien todavía puede verla
                    .Where(a => PuedeRecibirAviso(novedadId, a.Usuario) || PuedeRecibirAviso(novedadId, a.NombreVisible))
                    .GroupBy(a => a.Usuario?.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First());
                foreach (AutorComentarioNovedad autor in autores)
                {
                    if (autor.Cliente == ReglasFeedbackNovedades.CLIENTE_NESTOAPP)
                    {
                        // En la app los dispositivos van por el UserName, que es el nombre visible
                        _ = await Notificaciones.EnviarAUsuario(autor.NombreVisible, Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
                        avisados.Add(autor.NombreVisible);
                    }
                    else if (autor.Cliente == ReglasFeedbackNovedades.CLIENTE_NESTO)
                    {
                        await Notificaciones.GuardarEnBuzonDeUsuario(autor.Usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                        avisados.Add(autor.Usuario);
                    }
                    else if (autor.Cliente == ReglasFeedbackNovedades.CLIENTE_ARIADNA)
                    {
                        // NestoAPI#575: a la campana de Ariadna (sin push). El buzón va por el UserName.
                        await Notificaciones.GuardarEnBuzonDeUsuario(autor.NombreVisible, Constantes.Aplicaciones.ARIADNA, notificacion).ConfigureAwait(false);
                        avisados.Add(autor.NombreVisible);
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("Novedades (Nesto#477): no se pudo avisar de la respuesta al autor. " + ex.Message, ex));
            }
            return avisados;
        }

        // GET api/Novedades/Mencionables?ambito=NestoApp  → para el autocompletado al escribir @
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Mencionables")]
        [ResponseType(typeof(List<MencionableDTO>))]
        public IHttpActionResult GetMencionables(string ambito = null)
        {
            if (feedback == null)
            {
                return Ok(new List<MencionableDTO>());
            }
            return Ok(feedback.LeerMencionables(EsDeNestoApp(AmbitoEfectivo(ambito))));
        }

        /// <summary>NestoAPI#537: la mención en una sugerencia lleva a la sugerencia (sin comentario).</summary>
        private System.Threading.Tasks.Task<List<string>> AvisarMencionesEnSugerencia(int novedadId, string texto, string nombreAutor, string claveAutor)
        {
            return AvisarMenciones(novedadId, 0, texto, nombreAutor, claveAutor, null);
        }

        private static bool EsDeNestoApp(string ambito) =>
            string.Equals(ambito?.Trim(), AMBITO_NESTOAPP, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// NestoAPI#537: a cada @mencionado le llega «X le ha mencionado en Novedades», con el mismo
        /// salto al comentario que la respuesta. Se busca entre los usuarios del ámbito de la novedad
        /// (Nesto: buzón; NestoApp: push + buzón). Ni a quien escribe ni a quien ya se ha avisado por
        /// otra vía (el autor contestado). Nunca rompe el comentario. Devuelve las claves de los avisados.
        /// </summary>
        private async System.Threading.Tasks.Task<List<string>> AvisarMenciones(int novedadId, int comentarioId, string texto, string nombreAutor,
            string claveAutor, IEnumerable<string> yaAvisados)
        {
            var avisadosAhora = new List<string>();
            List<string> menciones = ReglasMenciones.Extraer(texto);
            if (Notificaciones == null || feedback == null || menciones.Count == 0)
            {
                return avisadosAhora;
            }
            try
            {
                bool deNestoApp = EsDeNestoApp(feedback.LeerAmbitoNovedad(novedadId));
                List<string> excluidos = (yaAvisados ?? Enumerable.Empty<string>()).Where(x => x != null).ToList();
                IEnumerable<MencionableDTO> mencionados = ReglasMenciones.Resolver(menciones, feedback.LeerMencionables(deNestoApp), claveAutor)
                    .Where(m => !excluidos.Contains(m.Clave, StringComparer.OrdinalIgnoreCase))
                    // NestoAPI#650: en una privada, solo a quien puede verla (su autor, sus invitados y Dirección / Informática)
                    .Where(m => PuedeRecibirAviso(novedadId, m.Clave));
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = $"{nombreAutor} le ha mencionado en Novedades",
                    Cuerpo = texto.Length > 200 ? texto.Substring(0, 197) + "…" : texto,
                    Tipo = TIPO_NOTIFICACION_RESPUESTA,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION_RESPUESTA,
                        ["novedadId"] = novedadId.ToString(),
                        // Sugerencia 1183 (Laura Magán, 11/11/26): Nesto distingue la mención en la campana (color y
                        // halo) y, si el usuario lo pide, la avisa con una ventanita. Las de antes, sin el dato, se ven como siempre.
                        [DATO_MENCION] = "1"
                    }
                };
                if (comentarioId > 0)
                {
                    // Sin comentario (mención al sugerir): el aviso lleva a la sugerencia
                    notificacion.Datos["comentarioId"] = comentarioId.ToString();
                }
                foreach (MencionableDTO mencionado in mencionados)
                {
                    await EnvioAvisosNovedades.AMencionable(Notificaciones, mencionado, notificacion).ConfigureAwait(false);
                    avisadosAhora.Add(mencionado.Clave);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("Novedades (NestoAPI#537): no se pudo avisar a los mencionados. " + ex.Message, ex));
            }
            return avisadosAhora;
        }

        // GET api/Novedades/Comentarios/7/Imagen  → la captura con su content-type
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Comentarios/{id:int}/Imagen")]
        public async System.Threading.Tasks.Task<HttpResponseMessage> GetImagenComentario(int id)
        {
            // NestoAPI#754: la de antes (columna) o, si ya está en el blob, la primera captura del comentario
            ImagenComentarioNovedad imagen = feedback.LeerImagen(id)
                ?? await LeerPrimeraCaptura(() => Capturas.LeerDeComentarios(new[] { id })).ConfigureAwait(false);
            if (imagen?.Imagen == null || !PuedeVerComentario(id))
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            return RespuestaImagen(imagen);
        }

        // DELETE api/Novedades/Comentarios/7  → solo su autor
        [HttpDelete]
        [Authorize]
        [Route("api/Novedades/Comentarios/{id:int}")]
        public IHttpActionResult DeleteComentario(int id)
        {
            string usuario = ReglasFeedbackNovedades.ClaveUsuario(User);
            if (usuario == null)
            {
                return Unauthorized();
            }
            string autor = feedback.LeerAutorComentario(id);
            if (autor == null)
            {
                return NotFound();
            }
            if (!string.Equals(autor.Trim(), usuario, StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            feedback.BorrarComentario(id);
            return StatusCode(HttpStatusCode.NoContent);
        }

        // GET api/Novedades/Feedback?desde=2026-09-22&soloNoRevisados=true  (desarrollo: Dirección / Informática)
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Feedback")]
        [ResponseType(typeof(FeedbackNovedadesDTO))]
        public IHttpActionResult GetFeedback(DateTime? desde = null, bool soloNoRevisados = true)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            FeedbackNovedadesDTO resultado = feedback.LeerFeedback(desde ?? DateTime.Today.AddDays(-7), soloNoRevisados);
            RellenarCapturasComentarios(resultado?.Comentarios); // NestoAPI#754
            return Ok(resultado);
        }

        // POST api/Novedades/Comentarios/7/Revisado  (desarrollo: Dirección / Informática)
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/Comentarios/{id:int}/Revisado")]
        public IHttpActionResult PostRevisado(int id)
        {
            if (!PuedeRevisarFeedback())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            return feedback.MarcarRevisado(id) ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : NotFound();
        }

        private bool PuedeRevisarFeedback() =>
            User != null && (User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) || User.IsInRoleSinDominio(GRUPO_INFORMATICA)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        #endregion

        #region NestoAPI#890: cargar, cambiar y borrar las novedades de una versión (sin scripts de sa)

        private ServicioNovedadesVersion novedadesVersion;

        /// <summary>NestoAPI#890: el núcleo de la carga por versión. Los tests lo inyectan; si no, el de SQL.</summary>
        internal ServicioNovedadesVersion NovedadesVersion
        {
            get => novedadesVersion ?? (novedadesVersion = new ServicioNovedadesVersion(RepositorioNovedadesVersionSql.DesdeConfiguracion(), servicio));
            set => novedadesVersion = value;
        }

        private IHttpActionResult EjecutarNovedadesVersion(Func<IHttpActionResult> accion)
        {
            if (!PuedeRevisarFeedback())
            {
                return Content(HttpStatusCode.Forbidden, "Solo Dirección o Informática pueden cargar, cambiar o borrar las novedades de una versión.");
            }
            try
            {
                return accion();
            }
            catch (ErrorNovedadesVersion ex)
            {
                return Content(ex.Estado, new { Message = ex.Message });
            }
        }

        // POST api/Novedades/Version?ensayo=true  { Version, Fecha?, Ambito, Novedades: [{ Categoria, Titulo, Descripcion, Perfiles?, SugerenciaId? }] }
        // Crea las que falten (idempotente por Versión + Ámbito + Título); con SugerenciaId, esa sugerencia pasa a Implementada en esta
        // versión en vez de crear otra. Con ensayo=true no escribe nada y dice lo que haría.
        [HttpPost]
        [Authorize]
        [Route("api/Novedades/Version")]
        [ResponseType(typeof(ResultadoCargaNovedadesDTO))]
        public IHttpActionResult PostNovedadesVersion([FromBody] CargaNovedadesVersionDTO carga, bool ensayo = false) =>
            EjecutarNovedadesVersion(() => Ok(NovedadesVersion.Cargar(carga, ensayo, User?.Identity?.Name)));

        // GET api/Novedades/Version?version=1.10.67.0&ambito=Nesto   (la versión va en la consulta: con puntos en la ruta IIS no la sirve)
        [HttpGet]
        [Authorize]
        [Route("api/Novedades/Version")]
        [ResponseType(typeof(List<NovedadVersionLeidaDTO>))]
        public IHttpActionResult GetNovedadesVersion(string version, string ambito = null) =>
            EjecutarNovedadesVersion(() => Ok(NovedadesVersion.Leer(version, ambito)));

        // PUT api/Novedades/7  { Titulo?, Descripcion?, Categoria?, Perfiles?, Publicada? }  (null = no tocar)
        [HttpPut]
        [Authorize]
        [Route("api/Novedades/{id:int}")]
        [ResponseType(typeof(NovedadVersionLeidaDTO))]
        public IHttpActionResult PutNovedadVersion(int id, [FromBody] CambioNovedadVersionDTO cambio) =>
            EjecutarNovedadesVersion(() => Ok(NovedadesVersion.Cambiar(id, cambio, User?.Identity?.Name)));

        // DELETE api/Novedades/7   (solo novedades de versión sin comentarios ni votos; las sugerencias nunca: 409)
        [HttpDelete]
        [Authorize]
        [Route("api/Novedades/{id:int}")]
        public IHttpActionResult DeleteNovedadVersion(int id) =>
            EjecutarNovedadesVersion(() =>
            {
                NovedadesVersion.Borrar(id, User?.Identity?.Name);
                return StatusCode(HttpStatusCode.NoContent);
            });

        #endregion
    }
}
