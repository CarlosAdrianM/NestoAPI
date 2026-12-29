using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// NestoAPI#936: invitados a una sugerencia privada. La ven, la comentan y reciben sus avisos; nadie más que su autor, ellos
    /// y Dirección / Informática. La lista solo la cambian el autor y Dirección / Informática. Sin la tabla, todo como antes.
    /// </summary>
    [TestClass]
    public class NovedadesInvitadosTests
    {
        private const int PRIVADA = 700;
        private const int PUBLICA = 701;
        private const string AUTOR = "NUEVAVISION\\Manuel";
        private const string INVITADA = "NUEVAVISION\\Laura";
        private const string OTRO = "NUEVAVISION\\Alfredo";
        private const string INFORMATICA = "NUEVAVISION\\Carlos";

        private IServicioNovedades servicio;
        private IServicioFeedbackNovedades feedback;
        private IServicioNotificacionesPush notificaciones;
        private IRepositorioInvitadosNovedades invitados;
        private ILectorParametrosUsuario lector;
        private NovedadesController controller;

        [TestInitialize]
        public void Setup()
        {
            servicio = A.Fake<IServicioNovedades>();
            feedback = A.Fake<IServicioFeedbackNovedades>();
            notificaciones = A.Fake<IServicioNotificacionesPush>();
            invitados = A.Fake<IRepositorioInvitadosNovedades>();
            lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => servicio.LeerPrivadas()).Returns(Privadas());
            A.CallTo(() => servicio.AdmitePrivadas()).Returns(true);
            A.CallTo(() => servicio.LeerSugerencias(A<bool>._)).Returns(new List<NovedadConSugerenciaFila> { Sugerencia(PRIVADA, AUTOR), Sugerencia(PUBLICA, OTRO) });
            A.CallTo(() => invitados.Disponible()).Returns(true);
            A.CallTo(() => invitados.Leer()).Returns(ConLaura());
            A.CallTo(() => feedback.ExisteNovedad(A<int>._)).Returns(true);
            A.CallTo(() => feedback.CrearComentario(A<ComentarioNovedadAGrabar>._)).Returns(60);
            A.CallTo(() => feedback.LeerAmbitoNovedad(A<int>._)).Returns("Nesto");
            A.CallTo(() => feedback.LeerTituloNovedad(A<int>._)).Returns("La privada");
            A.CallTo(() => feedback.LeerMencionables(false)).Returns(new[] { INFORMATICA, OTRO, AUTOR, INVITADA }.Select(Persona).ToList());
            A.CallTo(() => lector.LeerParametro(A<string>._, A<string>._, Constantes.ParametrosUsuario.AVISAR_ACTIVIDAD_NOVEDADES_A)).Returns(null);
            controller = new NovedadesController(servicio, feedback)
            {
                Request = new HttpRequestMessage(),
                Notificaciones = notificaciones,
                LectorParametros = lector,
                RepositorioInvitados = invitados,
                LectorMiembrosGrupo = grupo => grupo == Constantes.GruposSeguridad.DIRECCION ? new List<string> { "Carlos" } : new List<string>()
            };
        }

        private static List<SugerenciaPrivadaFila> Privadas() => new List<SugerenciaPrivadaFila>
        {
            new SugerenciaPrivadaFila { Id = PRIVADA, SugeridaPor = AUTOR, SugeridaNombre = "Manuel" }
        };

        private static MencionableDTO Persona(string clave) => new MencionableDTO { Nombre = clave.Substring(clave.IndexOf('\\') + 1), Clave = clave, Aplicacion = "Nesto" };

        private static InvitadoNovedadFila Invitacion(int novedadId, string clave, string aplicacion = "Nesto") =>
            new InvitadoNovedadFila { NovedadId = novedadId, Clave = clave, Nombre = clave.Substring(clave.IndexOf('\\') + 1), Aplicacion = aplicacion };

        private static List<InvitadoNovedadFila> ConLaura() => new List<InvitadoNovedadFila> { Invitacion(PRIVADA, INVITADA) };

        private static NovedadConSugerenciaFila Sugerencia(int id, string autor, string estado = "Pendiente") => new NovedadConSugerenciaFila
        {
            Id = id, Fecha = DateTime.Today, Categoria = "Nuevo", Titulo = "Sugerencia " + id, Ambito = "Nesto", TextoOriginal = "Texto",
            Estado = estado, SugeridaPor = autor, SugeridaNombre = autor.Substring(autor.IndexOf('\\') + 1), SugeridaFecha = DateTime.Today, FechaModificacion = DateTime.Now
        };

        private void Como(string usuario, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, usuario), new Claim(ClaimTypes.Name, usuario), new Claim(ClaimTypes.AuthenticationMethod, "Windows")
            };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            controller.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        /// <summary>NestoApp (o la tienda, con «cliente»): la clave es el Id de Identity y el nombre, el UserName.</summary>
        private void ComoUsuarioDeLaApp(string nombre, bool tienda = false)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.NameIdentifier, "5f1c-guid"), new Claim(ClaimTypes.Name, nombre) };
            if (tienda)
            {
                claims.Add(new Claim("cliente", "15191"));
            }
            controller.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private void ComoInformatica() => Como(INFORMATICA, "NUEVAVISION\\Informatica");

        private List<SugerenciaNovedadDTO> Sugerencias() => ((OkNegotiatedContentResult<List<SugerenciaNovedadDTO>>)controller.GetSugerencias()).Content;

        private void AvisadoUnaVez(string clave) =>
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(clave, "Nesto", A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();

        private void NoAvisado(string clave) =>
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(clave, A<string>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();

        // ---- Quién la ve y la comenta ----

        [TestMethod]
        public void GetSugerencias_LaInvitadaLaVeConSusInvitadosPeroNoLosCambia()
        {
            Como(INVITADA);

            SugerenciaNovedadDTO privada = Sugerencias().Single(s => s.Id == PRIVADA);

            Assert.IsTrue(privada.Privada);
            Assert.AreEqual(INVITADA, privada.Invitados.Single().Clave);
            Assert.IsFalse(privada.PuedeCambiarInvitados);
        }

        [TestMethod]
        public void GetSugerencias_QuienNoEstaInvitadoSigueSinVerla()
        {
            Como(OTRO);

            CollectionAssert.AreEqual(new[] { PUBLICA }, Sugerencias().Select(s => s.Id).ToArray());
        }

        [TestMethod]
        public void GetSugerencias_ElAutorEInformaticaPuedenCambiarLosInvitados()
        {
            Como(AUTOR);
            Assert.IsTrue(Sugerencias().Single(s => s.Id == PRIVADA).PuedeCambiarInvitados);
            Assert.IsNull(Sugerencias().Single(s => s.Id == PUBLICA).Invitados);
            Assert.IsFalse(Sugerencias().Single(s => s.Id == PUBLICA).PuedeCambiarInvitados);
            ComoInformatica();
            Assert.IsTrue(Sugerencias().Single(s => s.Id == PRIVADA).PuedeCambiarInvitados);
        }

        [TestMethod]
        public void GetSugerencias_LaDescartadaLaSigueViendoLaInvitadaParaLeerLaRespuesta()
        {
            A.CallTo(() => servicio.LeerSugerencias(A<bool>._)).Returns(new List<NovedadConSugerenciaFila> { Sugerencia(PRIVADA, AUTOR, "Descartada") });

            Como(INVITADA);
            Assert.AreEqual(1, Sugerencias().Count);
            Como(OTRO);
            Assert.AreEqual(0, Sugerencias().Count);
        }

        [TestMethod]
        public void GetComentarios_LaInvitadaEnLaAppPorSuNombreDeUsuario_SiPeroNoUnClienteDeLaTienda()
        {
            ComoUsuarioDeLaApp("laura");
            Assert.IsInstanceOfType(controller.GetComentarios(PRIVADA), typeof(OkNegotiatedContentResult<List<ComentarioNovedadDTO>>));
            ComoUsuarioDeLaApp("laura", tienda: true);
            Assert.IsInstanceOfType(controller.GetComentarios(PRIVADA), typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task PostComentario_LaInvitadaComentaYElOtroNo()
        {
            Como(INVITADA);
            Assert.IsInstanceOfType(await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "De acuerdo" }),
                typeof(OkNegotiatedContentResult<ComentarioNovedadDTO>));
            Como(OTRO);
            Assert.IsInstanceOfType(await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "Yo también" }), typeof(NotFoundResult));
        }

        [TestMethod]
        public void InvitadaAOtra_NoVeEsta()
        {
            A.CallTo(() => invitados.Leer()).Returns(new List<InvitadoNovedadFila> { Invitacion(999, INVITADA) });
            Como(INVITADA);

            Assert.IsInstanceOfType(controller.GetComentarios(PRIVADA), typeof(NotFoundResult));
        }

        [TestMethod]
        public void SinLaTabla_TodoComoAntes()
        {
            A.CallTo(() => invitados.Leer()).Returns(null);
            A.CallTo(() => invitados.Disponible()).Returns(false);

            Como(INVITADA);
            Assert.IsFalse(Sugerencias().Any(s => s.Id == PRIVADA));
            Assert.AreEqual(0, ((OkNegotiatedContentResult<List<MencionableDTO>>)controller.GetInvitables()).Content.Count);
            Como(AUTOR);
            SugerenciaNovedadDTO privada = Sugerencias().Single(s => s.Id == PRIVADA);
            Assert.AreEqual(0, privada.Invitados.Count);
            Assert.IsFalse(privada.PuedeCambiarInvitados);
        }

        [TestMethod]
        public void SiNoSePuedenLeerLosInvitados_SeCierraPeroElAutorYLoPublicoSiguenIgual()
        {
            A.CallTo(() => invitados.Leer()).Throws(new InvalidOperationException("Timeout"));

            Como(INVITADA);
            CollectionAssert.AreEqual(new[] { PUBLICA }, Sugerencias().Select(s => s.Id).ToArray());
            Como(AUTOR);
            Assert.AreEqual(2, Sugerencias().Count);
        }

        [TestMethod]
        public void SinNingunaPrivada_NiSePreguntaPorLosInvitados()
        {
            A.CallTo(() => servicio.LeerPrivadas()).Returns(new List<SugerenciaPrivadaFila>());
            Como(OTRO);

            _ = Sugerencias();

            A.CallTo(() => invitados.Leer()).MustNotHaveHappened();
        }

        // ---- Quién cambia la lista ----

        private Task<IHttpActionResult> Cambiar(int id, params string[] claves) =>
            controller.PutInvitados(id, new CambiarInvitadosNovedadDTO { Invitados = claves.ToList() });

        private void NoSeHaGuardadoNada() =>
            A.CallTo(() => invitados.Guardar(A<int>._, A<IReadOnlyList<MencionableDTO>>._, A<IReadOnlyList<MencionableDTO>>._, A<string>._)).MustNotHaveHappened();

        [TestMethod]
        public async Task PutInvitados_ElAutorAnadeYQuita_YSoloSeAvisaALosNuevos()
        {
            Como(AUTOR);

            var resultado = (OkNegotiatedContentResult<List<MencionableDTO>>)await Cambiar(PRIVADA, OTRO);

            Assert.AreEqual(OTRO, resultado.Content.Single().Clave);
            A.CallTo(() => invitados.Guardar(PRIVADA,
                A<IReadOnlyList<MencionableDTO>>.That.Matches(a => a.Count == 1 && a[0].Clave == OTRO),
                A<IReadOnlyList<MencionableDTO>>.That.Matches(b => b.Count == 1 && b[0].Clave == INVITADA), AUTOR)).MustHaveHappenedOnceExactly();
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(OTRO, "Nesto", A<NotificacionPushDTO>.That.Matches(
                n => n.Titulo.Contains("invitado") && n.Datos["novedadId"] == PRIVADA.ToString()))).MustHaveHappenedOnceExactly();
            NoAvisado(INVITADA);
        }

        [TestMethod]
        public async Task PutInvitados_InformaticaTambien_YLosQueYaEstabanNoSeAvisanOtraVez()
        {
            ComoInformatica();

            Assert.IsInstanceOfType(await Cambiar(PRIVADA, INVITADA, OTRO), typeof(OkNegotiatedContentResult<List<MencionableDTO>>));

            AvisadoUnaVez(OTRO);
            NoAvisado(INVITADA);
        }

        [TestMethod]
        public async Task PutInvitados_SinCambios_NoGuardaNiAvisa()
        {
            Como(AUTOR);

            _ = await Cambiar(PRIVADA, INVITADA);

            NoSeHaGuardadoNada();
            NoAvisado(INVITADA);
        }

        [TestMethod]
        public async Task PutInvitados_LaInvitada403YElOtro404()
        {
            Como(INVITADA);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)await Cambiar(PRIVADA, OTRO)).StatusCode);
            Como(OTRO);
            Assert.IsInstanceOfType(await Cambiar(PRIVADA, OTRO), typeof(NotFoundResult));
            NoSeHaGuardadoNada();
        }

        [TestMethod]
        public async Task PutInvitados_PublicaSinTablaSinListaODesconocido_400SinTocarNada()
        {
            Como(AUTOR);
            Assert.AreEqual(ReglasInvitadosNovedades.ERROR_SOLO_PRIVADAS, ((BadRequestErrorMessageResult)await Cambiar(PUBLICA, OTRO)).Message);
            Assert.AreEqual(ReglasInvitadosNovedades.ERROR_FALTA_LISTA,
                ((BadRequestErrorMessageResult)await controller.PutInvitados(PRIVADA, new CambiarInvitadosNovedadDTO())).Message);
            StringAssert.Contains(((BadRequestErrorMessageResult)await Cambiar(PRIVADA, "NUEVAVISION\\Nadie")).Message, "Nadie");
            A.CallTo(() => invitados.Leer()).Returns(null);
            ComoInformatica();
            Assert.AreEqual(ReglasInvitadosNovedades.ERROR_SIN_TABLA, ((BadRequestErrorMessageResult)await Cambiar(PRIVADA, OTRO)).Message);
            NoSeHaGuardadoNada();
        }

        [TestMethod]
        public async Task PutInvitados_SiNoSePudoLeerQuienEstaba_503SinTocarNada()
        {
            A.CallTo(() => invitados.Leer()).Throws(new InvalidOperationException("Timeout"));
            ComoInformatica();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ((NegotiatedContentResult<HttpError>)await Cambiar(PRIVADA, OTRO)).StatusCode);
            NoSeHaGuardadoNada();
        }

        [TestMethod]
        public void GetInvitables_LosMencionablesSinUnoMismo_YLaTiendaNo()
        {
            Como(AUTOR);
            List<MencionableDTO> lista = ((OkNegotiatedContentResult<List<MencionableDTO>>)controller.GetInvitables("Nesto")).Content;
            CollectionAssert.AreEquivalent(new[] { INFORMATICA, OTRO, INVITADA }, lista.Select(m => m.Clave).ToArray());
            ComoUsuarioDeLaApp("clienta", tienda: true);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)controller.GetInvitables()).StatusCode);
        }

        // ---- Al crearla ----

        [TestMethod]
        public async Task PostSugerencia_ConInvitados_SeCreaConEllosYSeLesAvisa()
        {
            A.CallTo(() => servicio.CrearSugerencia(A<SugerenciaNovedadAGrabar>._)).Returns(800);
            Como(AUTOR);

            var resultado = (OkNegotiatedContentResult<SugerenciaNovedadDTO>)await controller.PostSugerencia(
                new NuevaSugerenciaNovedadDTO { Texto = "Entre nosotros", Privada = true, Invitados = new List<string> { INVITADA, AUTOR } });

            Assert.AreEqual(INVITADA, resultado.Content.Invitados.Single().Clave, "El autor ya la ve: no es un invitado");
            Assert.IsTrue(resultado.Content.PuedeCambiarInvitados);
            A.CallTo(() => servicio.CrearSugerencia(A<SugerenciaNovedadAGrabar>.That.Matches(s => s.Privada && s.Invitados.Single().Clave == INVITADA))).MustHaveHappenedOnceExactly();
            AvisadoUnaVez(INVITADA);
            NoAvisado(OTRO);
        }

        [TestMethod]
        public async Task PostSugerencia_MencionaAUnaInvitada_UnSoloAviso()
        {
            A.CallTo(() => servicio.CrearSugerencia(A<SugerenciaNovedadAGrabar>._)).Returns(800);
            Como(AUTOR);

            _ = await controller.PostSugerencia(new NuevaSugerenciaNovedadDTO { Texto = "@Laura, ¿qué opina?", Privada = true, Invitados = new List<string> { INVITADA } });

            AvisadoUnaVez(INVITADA);
        }

        [TestMethod]
        public async Task PostSugerencia_ConInvitadosSiendoPublicaOSinTabla_NoSeCreaNada()
        {
            Como(AUTOR);
            var publica = await controller.PostSugerencia(new NuevaSugerenciaNovedadDTO { Texto = "Pública", Invitados = new List<string> { INVITADA } });
            A.CallTo(() => invitados.Disponible()).Returns(false);
            var sinTabla = await controller.PostSugerencia(new NuevaSugerenciaNovedadDTO { Texto = "Privada", Privada = true, Invitados = new List<string> { INVITADA } });

            Assert.AreEqual(ReglasInvitadosNovedades.ERROR_SOLO_PRIVADAS, ((BadRequestErrorMessageResult)publica).Message);
            Assert.AreEqual(ReglasInvitadosNovedades.ERROR_SIN_TABLA, ((BadRequestErrorMessageResult)sinTabla).Message);
            A.CallTo(() => servicio.CrearSugerencia(A<SugerenciaNovedadAGrabar>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PostSugerencia_PrivadaSinInvitadosYSinTabla_ComoSiempre()
        {
            A.CallTo(() => servicio.CrearSugerencia(A<SugerenciaNovedadAGrabar>._)).Returns(800);
            A.CallTo(() => invitados.Disponible()).Throws(new InvalidOperationException("Timeout"));
            Como(AUTOR);

            var resultado = (OkNegotiatedContentResult<SugerenciaNovedadDTO>)await controller.PostSugerencia(new NuevaSugerenciaNovedadDTO { Texto = "Privada", Privada = true });

            Assert.AreEqual(0, resultado.Content.Invitados.Count);
        }

        // ---- Avisos ----

        [TestMethod]
        public async Task PostComentario_DelAutor_LesLlegaALosInvitadosYAlSupervisorUnaVez_YANadieMas()
        {
            Como(AUTOR);

            _ = await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "He pensado otra cosa" });

            AvisadoUnaVez(INVITADA);
            AvisadoUnaVez(INFORMATICA);
            NoAvisado(OTRO);
            NoAvisado(AUTOR);
        }

        [TestMethod]
        public async Task PostComentario_DeLaInvitada_LeLlegaAlAutorYNoAEllaMisma()
        {
            Como(INVITADA);

            _ = await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "Me parece bien" });

            AvisadoUnaVez(AUTOR);
            NoAvisado(INVITADA);
            NoAvisado(OTRO);
        }

        [TestMethod]
        public async Task PostComentario_MencionALaInvitada_UnSoloAvisoComoMencion_YAlOtroNinguno()
        {
            Como(AUTOR);

            _ = await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "@Laura y @Alfredo, miren esto" });

            AvisadoUnaVez(INVITADA);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(INVITADA, "Nesto", A<NotificacionPushDTO>.That.Matches(n => n.Titulo.Contains("mencionado")))).MustHaveHappenedOnceExactly();
            NoAvisado(OTRO);
        }

        [TestMethod]
        public async Task PostComentario_SinInvitadosOEnUnaPublica_ComoSiempre()
        {
            Como(INVITADA);
            _ = await controller.PostComentario(PUBLICA, new NuevoComentarioNovedadDTO { Texto = "En la pública" });
            A.CallTo(() => invitados.Leer()).Returns(new List<InvitadoNovedadFila>());
            ComoInformatica();
            _ = await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "Sin invitados" });

            NoAvisado(OTRO);
            NoAvisado(AUTOR);
        }

        [TestMethod]
        public async Task PostComentarioAsistente_LesLlegaAlAutorYALaInvitada()
        {
            ComoInformatica();

            _ = await controller.PostComentarioAsistente(PRIVADA, new NuevoComentarioAsistenteDTO { Texto = "Queda para la próxima versión" });

            AvisadoUnaVez(AUTOR);
            AvisadoUnaVez(INVITADA);
            AvisadoUnaVez(INFORMATICA);
            NoAvisado(OTRO);
        }

        [TestMethod]
        public async Task PostComentario_InvitadoDeNestoApp_LeLlegaPorLaApp()
        {
            A.CallTo(() => invitados.Leer()).Returns(new List<InvitadoNovedadFila> { Invitacion(PRIVADA, "Laura", "NestoApp") });
            Como(AUTOR);

            _ = await controller.PostComentario(PRIVADA, new NuevoComentarioNovedadDTO { Texto = "Otra cosa" });

            A.CallTo(() => notificaciones.EnviarAUsuario("Laura", "NestoApp", A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
        }

        // ---- Recordatorios de respuesta ----

        private async Task<List<ResultadoRecordatorioRespuestaDTO>> Recordar(IRepositorioEsperaRespuestaNovedades espera, List<MencionableDTO> esperados,
            List<InvitadoNovedadFila> susInvitados, bool sinLeer = false, List<string> revisan = null, bool ensayo = false)
        {
            A.CallTo(() => espera.LeerEsperando()).Returns(new List<EsperaRespuestaNovedad>
            {
                new EsperaRespuestaNovedad
                {
                    Id = PRIVADA, Estado = "Pendiente", Categoria = "Nuevo", Ambito = "Nesto", Titulo = "La privada", SugeridaPor = AUTOR, SugeridaNombre = "Manuel",
                    EsperandoRespuestaDesde = new DateTime(2026, 10, 19), EsperandoRespuestaDe = ReglasEsperaRespuestaNovedades.SerializarEsperados(esperados)
                }
            });
            var motor = new RecordatoriosRespuestaNovedades(espera, feedback, notificaciones, () => new DateTime(2026, 10, 22), d => true, () => true,
                () => PrivacidadNovedades.Desde(Privadas(), null, false, susInvitados, null, sinLeer), () => revisan ?? new List<string> { "Carlos" });
            return await motor.Ejecutar(ensayo);
        }

        [TestMethod]
        public async Task Recordatorio_LeLlegaALaInvitadaYNoAQuienYaNoLoEsta()
        {
            var espera = A.Fake<IRepositorioEsperaRespuestaNovedades>();

            List<ResultadoRecordatorioRespuestaDTO> resultado = await Recordar(espera, new List<MencionableDTO> { Persona(INVITADA), Persona(OTRO) }, ConLaura());

            Assert.AreEqual("Laura", resultado.Single().Destinatarios);
            Assert.IsFalse(resultado.Single().Texto.Contains("Alfredo"));
            AvisadoUnaVez(INVITADA);
            NoAvisado(OTRO);
        }

        [TestMethod]
        public async Task Recordatorio_SiNoQuedaNadieQueLaVea_SeDejaDeEsperarSinComentarNiAvisar()
        {
            var espera = A.Fake<IRepositorioEsperaRespuestaNovedades>();

            List<ResultadoRecordatorioRespuestaDTO> ensayo = await Recordar(espera, new List<MencionableDTO> { Persona(OTRO) }, ConLaura(), ensayo: true);
            A.CallTo(() => espera.BorrarEspera(A<int>._, A<bool>._, A<string>._)).MustNotHaveHappened();
            _ = await Recordar(espera, new List<MencionableDTO> { Persona(OTRO) }, ConLaura());

            Assert.AreEqual(ReglasEsperaRespuestaNovedades.ACCION_DEJAR_DE_ESPERAR, ensayo.Single().Accion);
            A.CallTo(() => espera.BorrarEspera(PRIVADA, false, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => feedback.CrearComentario(A<ComentarioNovedadAGrabar>._)).MustNotHaveHappened();
            NoAvisado(OTRO);
            NoAvisado(AUTOR);
        }

        [TestMethod]
        public async Task Recordatorio_SiNoSeHaPodidoLeerQuienLaVe_NoSeTocaNada()
        {
            var espera = A.Fake<IRepositorioEsperaRespuestaNovedades>();

            int sinInvitados = (await Recordar(espera, new List<MencionableDTO> { Persona(INVITADA) }, null, sinLeer: true)).Count;
            int sinDominio = (await Recordar(espera, new List<MencionableDTO> { Persona(INFORMATICA) }, ConLaura(), revisan: new List<string>())).Count;

            Assert.AreEqual(0, sinInvitados + sinDominio);
            A.CallTo(() => espera.BorrarEspera(A<int>._, A<bool>._, A<string>._)).MustNotHaveHappened();
        }

        // ---- Reglas puras y SQL ----

        [TestMethod]
        public void Resolver_PorClaveONombreSinRepetir_YUnoQueYaEstabaAunqueYaNoSeaMencionable()
        {
            List<MencionableDTO> resultado = ReglasInvitadosNovedades.Resolver(new[] { "laura", INVITADA, "NUEVAVISION\\Antigua", " " },
                new[] { Persona(INVITADA) }, new[] { Persona("NUEVAVISION\\Antigua") }, new[] { AUTOR }, out string error);

            Assert.IsNull(error);
            CollectionAssert.AreEqual(new[] { INVITADA, "NUEVAVISION\\Antigua" }, resultado.Select(r => r.Clave).ToArray());
        }

        [TestMethod]
        public void Resolver_DemasiadosInvitados_Error()
        {
            List<MencionableDTO> muchos = Enumerable.Range(1, ReglasInvitadosNovedades.MAXIMO_INVITADOS + 1).Select(i => Persona("NUEVAVISION\\U" + i)).ToList();

            _ = ReglasInvitadosNovedades.Resolver(muchos.Select(m => m.Clave), muchos, null, null, out string error);

            Assert.IsNotNull(error);
        }

        [TestMethod]
        public void SqlAnadir_UnaSolaSentenciaYTodoPorParametros()
        {
            var parametros = new List<SqlParameter>();

            string sql = RepositorioInvitadosNovedadesSql.SqlAnadir(new List<MencionableDTO> { Persona(INVITADA), Persona(OTRO) }, AUTOR, parametros);

            Assert.AreEqual(1, sql.Split(new[] { "INSERT INTO" }, StringSplitOptions.None).Length - 1);
            Assert.IsFalse(sql.Contains("Laura"));
            Assert.AreEqual(7, parametros.Count);
            Assert.AreEqual(string.Empty, RepositorioInvitadosNovedadesSql.SqlAnadir(new List<MencionableDTO>(), AUTOR, parametros));
        }
    }
}
