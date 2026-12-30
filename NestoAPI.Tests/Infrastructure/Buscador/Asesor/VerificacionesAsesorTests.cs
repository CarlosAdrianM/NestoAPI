using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Buscador.Asesor;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    internal static class DatosVerificaciones
    {
        public static readonly string[] DIRECTORAS = { "Pilar" };

        public static MensajeJuegoAsesor Duda(int id = 1, string usuario = "NUEVAVISION\\Lidia", string pregunta = "Se puede usar aceite corporal con la mesoterapia?",
            string respuesta = "No consta que se pueda usar.", string sabe = "no") => new MensajeJuegoAsesor
            {
                Id = id,
                Usuario = usuario,
                Pregunta = pregunta,
                Respuesta = JsonConvert.SerializeObject(new { Tipo = "duda", Respuesta = respuesta, Sabe = sabe }),
                Detalle = "{\"Corte\":null}"
            };

        public static VotoLeidoAsesor Voto(string usuario, string voto, string motivo = null) =>
            new VotoLeidoAsesor { Usuario = usuario, Voto = voto, Motivo = motivo, Fecha = new DateTime(2026, 12, 30), FechaModificacion = new DateTime(2026, 12, 30) };

        public static ParametrosVotacionAsesor Parametros() => new ParametrosVotacionAsesor { CuentasDePrueba = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Asesor" } };

        /// <summary>«ana:Si» «eva:No»…</summary>
        public static string Estado(bool seguridad, params string[] votos) =>
            ReglaVerificacionDuda.Decidir(votos.Select(v => Voto(v.Split(':')[0], v.Split(':')[1])), seguridad, Parametros(), DIRECTORAS).Estado;
    }

    [TestClass]
    public class ReglaVerificacionDudaTests
    {
        private static string Estado(params string[] votos) => DatosVerificaciones.Estado(false, votos);

        [TestMethod]
        public void Decidir_UnVotoNuncaBasta_YTresSiConVentajaLaVerifican()
        {
            Assert.AreEqual("SinVerificar", Estado());
            Assert.AreEqual("SinVerificar", Estado("ana:Si"));
            Assert.AreEqual("SinVerificar", Estado("ana:Si", "eva:Si"));
            Assert.AreEqual("VerificadaPorCompaneros", Estado("ana:Si", "eva:Si", "mar:Si"));
            Assert.AreEqual("VerificadaPorCompaneros", Estado("ana:Si", "eva:No", "mar:Si", "sol:Si"));
            Assert.AreEqual("SinVerificar", Estado("ana:Si", "eva:NoLoSe", "mar:NoLoSe", "sol:NoLoSe", "luz:NoLoSe", "paz:Si"), "«No lo sé» no cuenta para nada");
        }

        [TestMethod]
        public void Decidir_DosEnContraOElTope_ARevision_YNuncaIncorrectaPorVotos()
        {
            Assert.AreEqual("SinVerificar", Estado("ana:No"));
            Assert.AreEqual("EnRevision", Estado("ana:No", "eva:EnParte"));
            Assert.AreEqual("EnRevision", Estado("ana:Si", "eva:Si", "mar:EnParte", "sol:No"));
            Assert.AreEqual("EnRevision", Estado("ana:No", "eva:No", "mar:No", "sol:No"), "Que lo digan los compañeros no la hace incorrecta: la mira una formadora");
        }

        [TestMethod]
        public void Decidir_LaDirectoraTecnicaDecideSola()
        {
            Assert.AreEqual("Confirmada", Estado("Pilar:Si"));
            Assert.AreEqual("Confirmada", Estado("ana:No", "eva:No", "NUEVAVISION\\pilar:Si"));
            Assert.AreEqual("Incorrecta", Estado("ana:Si", "eva:Si", "mar:Si", "Pilar:EnParte"));
            Assert.AreEqual("Incorrecta", Estado("Pilar:No"));
            Assert.AreEqual("SinVerificar", Estado("Pilar:NoLoSe"));
        }

        [TestMethod]
        public void Decidir_NiCuentasDePruebaNiVotantesPocoFiables_YSeguridadSoloLaDirectora()
        {
            Assert.AreEqual("SinVerificar", Estado("ana:Si", "eva:Si", "Asesor:Si"));
            Assert.AreEqual("SinVerificar", ReglaVerificacionDuda.Decidir(new[] { DatosVerificaciones.Voto("ana", "Si"), DatosVerificaciones.Voto("eva", "Si"), DatosVerificaciones.Voto("mar", "Si") },
                false, DatosVerificaciones.Parametros(), DatosVerificaciones.DIRECTORAS, u => u != "mar").Estado);
            Assert.AreEqual("SinVerificar", DatosVerificaciones.Estado(true, "ana:Si", "eva:Si", "mar:Si", "sol:Si"));
            Assert.AreEqual("Confirmada", DatosVerificaciones.Estado(true, "Pilar:Si"));
        }

        [TestMethod]
        public void Decidir_NoHaceCasoDeLosVotosParaAceptarDeLosCriterios()
        {
            ParametrosVotacionAsesor p = DatosVerificaciones.Parametros();
            p.VotosParaAceptar = 1;
            Assert.AreEqual("SinVerificar", ReglaVerificacionDuda.Decidir(new[] { DatosVerificaciones.Voto("ana", "Si") }, false, p, DatosVerificaciones.DIRECTORAS).Estado);
        }

        private static PlanVerificacionAsesor Planificar(string estado, string usuario, string voto, bool seguridad, int noLoSeHoy, params VotoLeidoAsesor[] votos) =>
            ReglaVerificacionDuda.Planificar(7, new EstadoVerificacionAsesor { Estado = estado, Votos = votos.ToList(), NoLoSeHoy = noLoSeHoy },
                DatosVerificaciones.Voto(usuario, voto, "porque no es así del todo"), seguridad, DatosVerificaciones.Parametros(), DatosVerificaciones.DIRECTORAS);

        private static string Lineas(PlanVerificacionAsesor p) => string.Join(" ", p.Lineas.Select(l => l.Usuario + "=" + l.Clave + "=" + l.Puntos));

        [TestMethod]
        public void Planificar_PuntosAlVotarYAciertoAlDecidirse()
        {
            PlanVerificacionAsesor primero = Planificar(null, "ana", "Si", false, 0);
            Assert.AreEqual("ana=R7|Verificar=2", Lineas(primero));
            Assert.IsFalse(primero.CambiaEstado);

            PlanVerificacionAsesor tercero = Planificar("SinVerificar", "mar", "Si", false, 0, DatosVerificaciones.Voto("ana", "Si"), DatosVerificaciones.Voto("eva", "Si"));
            Assert.AreEqual("VerificadaPorCompaneros", tercero.Estado);
            Assert.AreEqual("mar=R7|Verificar=2 ana=R7|VerificarAcierto=3 eva=R7|VerificarAcierto=3 mar=R7|VerificarAcierto=3", Lineas(tercero));

            PlanVerificacionAsesor directora = Planificar("EnRevision", "Pilar", "No", false, 0, DatosVerificaciones.Voto("ana", "Si"), DatosVerificaciones.Voto("eva", "EnParte"), DatosVerificaciones.Voto("mar", "No"));
            Assert.AreEqual("Incorrecta", directora.Estado);
            Assert.AreEqual("DirectoraTecnica:Pilar", directora.DecididaPor);
            Assert.AreEqual("porque no es así del todo", directora.MotivoDecision);
            Assert.AreEqual("Pilar=R7|Verificar=2 eva=R7|VerificarAcierto=3 mar=R7|VerificarAcierto=3", Lineas(directora));
            Assert.IsFalse(directora.Lineas.Any(l => l.Puntos < 0));
        }

        [TestMethod]
        public void Planificar_NoLoSe_PuntuaHastaElTopeDelDia_YNoCambiaNada()
        {
            Assert.AreEqual("ana=R7|VerificarNoLoSe=2", Lineas(Planificar(null, "ana", "NoLoSe", false, 2)));
            Assert.AreEqual(string.Empty, Lineas(Planificar(null, "ana", "NoLoSe", false, 3)));
            PlanVerificacionAsesor p = Planificar("VerificadaPorCompaneros", "Pilar", "NoLoSe", false, 0);
            Assert.IsFalse(p.CambiaEstado);
            Assert.AreEqual("VerificadaPorCompaneros", p.Estado);
        }

        [TestMethod]
        public void Planificar_NuncaDosVecesNiCerrada()
        {
            Assert.AreEqual("VERIFICACION_YA_VOTADA", Assert.ThrowsException<AsesorConflictoException>(() =>
                Planificar("SinVerificar", "ANA", "Si", false, 0, DatosVerificaciones.Voto("ana", "NoLoSe"))).Codigo);
            foreach (string estado in new[] { "VerificadaPorCompaneros", "EnRevision", "Confirmada", "Incorrecta" })
            {
                Assert.AreEqual("VERIFICACION_CERRADA", Assert.ThrowsException<AsesorConflictoException>(() => Planificar(estado, "ana", "Si", false, 0)).Codigo, estado);
            }
            Assert.AreEqual("VERIFICACION_CERRADA", Assert.ThrowsException<AsesorConflictoException>(() => Planificar("Confirmada", "Pilar", "No", false, 0)).Codigo);
            Assert.AreEqual("Confirmada", Planificar("VerificadaPorCompaneros", "Pilar", "Si", false, 0).Estado);
        }

        [TestMethod]
        public void MotivoNoVerificable_LaDeLaMesoterapiaSi_LasCortadasRetiradasOPrivadasNo()
        {
            Assert.IsNull(ReglaVerificacionDuda.MotivoNoVerificable(DatosVerificaciones.Duda()));
            MensajeJuegoAsesor m = DatosVerificaciones.Duda();
            m.EsContinuacion = true;
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(m));
            m = DatosVerificaciones.Duda();
            m.Cliente = "15191";
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(m));
            m = DatosVerificaciones.Duda();
            m.AptoForzado = false;
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(m));
            m = DatosVerificaciones.Duda();
            m.Detalle = "{\"Corte\":\"Medicacion\"}";
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(m));
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(DatosVerificaciones.Duda(pregunta: "¿La clienta 15191 puede usar aceite?")));
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(DatosVerificaciones.Duda(respuesta: " ")));
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(DatosJuegoAsesor.Mensaje(1)), "Una recomendación se juega en los retos");
            Assert.IsNotNull(ReglaVerificacionDuda.MotivoNoVerificable(null));
        }

        [TestMethod]
        public void ConLosTextosDeAhora_SoloMiraLosQueRedactanLaDuda()
        {
            const string ahora = "CLASE:2;DUDA:3;DUDA_REPASO:1;JUEZ:1;ELEGIR:9";
            Assert.IsTrue(ReglaVerificacionDuda.ConLosTextosDeAhora("CLASE:1;DUDA:3;DUDA_REPASO:1;ELEGIR:2;JUEZ:1", ahora));
            Assert.IsFalse(ReglaVerificacionDuda.ConLosTextosDeAhora("CLASE:2;DUDA:2;DUDA_REPASO:1;JUEZ:1", ahora));
            Assert.IsFalse(ReglaVerificacionDuda.ConLosTextosDeAhora(null, ahora));
            Assert.IsFalse(ReglaVerificacionDuda.ConLosTextosDeAhora(null, null));
        }

        [TestMethod]
        public void Elegir_NuncaLaSuya_LaMasCercaDeDecidirse_YSeguridadORevisionSoloALaDirectora()
        {
            const string v = "DUDA:1;DUDA_REPASO:1;JUEZ:1";
            CandidataVerificacionAsesor C(int id, string estado = null, int votos = 0, string usuario = "otra", string pregunta = "Se puede usar aceite corporal con la mesoterapia?", string versiones = v) =>
                new CandidataVerificacionAsesor { Mensaje = DatosVerificaciones.Duda(id, usuario, pregunta), Estado = estado, Votos = votos, VersionesTextos = versiones };
            List<CandidataVerificacionAsesor> todas = new List<CandidataVerificacionAsesor>
            {
                C(1), C(2), C(3, "SinVerificar", 2), C(4, "SinVerificar", 2, "NUEVAVISION\\ana"), C(5, "EnRevision", 2),
                C(6, pregunta: "¿Este aceite se puede usar en el embarazo?"), C(7, "SinVerificar", 4, versiones: "DUDA:0;DUDA_REPASO:1;JUEZ:1")
            };
            int? Toca(string usuario, bool directora, int? salvo = null) => ReglaVerificacionDuda.Elegir(todas, usuario, directora, salvo, v, null)?.Mensaje.Id;
            Assert.AreEqual(3, Toca("ana", false));
            Assert.AreEqual(1, Toca("ana", false, 3));
            Assert.AreEqual(4, Toca("eva", false, 3));
            Assert.AreEqual(5, Toca("Pilar", true));
            Assert.AreEqual(6, Toca("Pilar", true, 5));
            Assert.IsNull(ReglaVerificacionDuda.Elegir(todas, "ana", false, null, null, null), "Sin catálogo no se sabe con qué textos se contestaría hoy");
        }

        [TestMethod]
        public void LeTocaEntreLosRetos_UnaDeCadaTres_YEsperaAQueSeConteste()
        {
            CollectionAssert.AreEqual(new[] { false, false, true, false, false, true }, new[] { 0, 1, 2, 3, 4, 5 }.Select(n => ReglaVerificacionDuda.LeTocaEntreLosRetos(n, 0)).ToArray());
            Assert.IsFalse(ReglaVerificacionDuda.LeTocaEntreLosRetos(2, 1));
            Assert.IsTrue(ReglaVerificacionDuda.LeTocaEntreLosRetos(4, 1));
        }

        [TestMethod]
        public void Normalizar_Votos()
        {
            Assert.AreEqual("Si", VotosVerificacionAsesor.Normalizar(" sí "));
            Assert.AreEqual("EnParte", VotosVerificacionAsesor.Normalizar("en parte"));
            Assert.AreEqual("NoLoSe", VotosVerificacionAsesor.Normalizar("No lo sé"));
            Assert.IsNull(VotosVerificacionAsesor.Normalizar("quizá"));
            Assert.IsNull(VotosVerificacionAsesor.Normalizar(null));
        }

        [TestMethod]
        public void PorcentajeCorrectas_SoloEntreLasCerradas()
        {
            Assert.IsNull(ReglaVerificacionDuda.PorcentajeCorrectas(0, 0, 0));
            Assert.AreEqual(66.7m, ReglaVerificacionDuda.PorcentajeCorrectas(1, 1, 1));
        }
    }

    [TestClass]
    public class BuscadorAsesorVerificacionesControllerTests
    {
        private IParametrosAsesor parametros;
        private IRepositorioVerificacionesAsesor repo;
        private IProveedorCatalogoAsesor catalogo;
        private string versiones;

        [TestInitialize]
        public void Inicializar()
        {
            parametros = A.Fake<IParametrosAsesor>();
            repo = A.Fake<IRepositorioVerificacionesAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            CatalogoAsesor cat = DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema"));
            versiones = cat.Versiones;
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(cat);
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            A.CallTo(() => parametros.VerificacionesEncendidas()).Returns(true);
            A.CallTo(() => parametros.Votacion()).Returns(DatosVerificaciones.Parametros());
            A.CallTo(() => parametros.Dudas()).Returns(new ParametrosDudasAsesor { Formadoras = new HashSet<string> { "Eva" }, Decide = new HashSet<string> { "Pilar" } });
            A.CallTo(() => repo.LeerCandidatasAsync(A<string>._, A<bool>._)).Returns(new List<CandidataVerificacionAsesor>
            {
                new CandidataVerificacionAsesor { Mensaje = DatosVerificaciones.Duda(128), VersionesTextos = versiones }
            });
            A.CallTo(() => repo.LeerMensajeAsync(128)).Returns(DatosVerificaciones.Duda(128));
            A.CallTo(() => repo.LeerMensajeAsync(404)).Returns((MensajeJuegoAsesor)null);
            A.CallTo(() => repo.VotarAsync(A<int>._, A<string>._, A<DateTime>._, A<bool>._, A<string>._, A<Func<EstadoVerificacionAsesor, PlanVerificacionAsesor>>._))
                .ReturnsLazily((int m, string u, DateTime d, bool s, string x, Func<EstadoVerificacionAsesor, PlanVerificacionAsesor> f) =>
                    new ResultadoVerificacionAsesor { Plan = f(new EstadoVerificacionAsesor { Estado = "SinVerificar" }), TotalAntes = 10, TotalDespues = 12 });
        }

        private BuscadorAsesorController Controlador(IPrincipal usuario = null) => new BuscadorAsesorController(null, parametros)
        {
            Request = new HttpRequestMessage(),
            Configuration = new HttpConfiguration(),
            User = usuario ?? DatosPruebaAsesor.Empleado("Almacén"),
            Verificaciones = () => new ServicioVerificacionesAsesor(repo, catalogo, parametros, null, () => new DateTime(2026, 12, 30, 10, 0, 0))
        };

        private static async Task<HttpResponseMessage> Ejecutar(Task<IHttpActionResult> r) => await (await r).ExecuteAsync(CancellationToken.None);

        private Task<IHttpActionResult> Votar(string voto, string motivo = null, int mensaje = 128) =>
            Controlador().PostVerificacionVotar(mensaje, new PeticionVerificacionAsesorDTO { Voto = voto, Motivo = motivo });

        [TestMethod]
        public async Task Siguiente_LaCarta_SinQuienPregunto_Y204SiNoTocaONoHay()
        {
            CartaVerificacionAsesorDTO carta = ((OkNegotiatedContentResult<CartaVerificacionAsesorDTO>)await Controlador().GetVerificacionSiguiente()).Content;
            Assert.AreEqual(128, carta.Mensaje);
            Assert.AreEqual("¿Es correcta esta respuesta?", carta.Titulo);
            Assert.AreEqual("No consta que se pueda usar.", carta.Respuesta);
            Assert.AreEqual(5, carta.PuntosPosibles);
            Assert.IsFalse(carta.Decide);
            Assert.IsFalse(JsonConvert.SerializeObject(carta).Contains("Lidia"));

            Assert.AreEqual(HttpStatusCode.NoContent, (await Ejecutar(Controlador().GetVerificacionSiguiente(salvo: 128))).StatusCode);
            A.CallTo(() => repo.CartasDeHoyAsync("prueba", A<DateTime>._)).Returns(Tuple.Create(1, 0));
            Assert.AreEqual(HttpStatusCode.NoContent, (await Ejecutar(Controlador().GetVerificacionSiguiente(mezcla: true))).StatusCode);
            A.CallTo(() => repo.CartasDeHoyAsync("prueba", A<DateTime>._)).Returns(Tuple.Create(2, 0));
            Assert.AreEqual(HttpStatusCode.OK, (await Ejecutar(Controlador().GetVerificacionSiguiente(mezcla: true))).StatusCode);

            A.CallTo(() => parametros.VerificacionesEncendidas()).Returns(false);
            Assert.AreEqual(HttpStatusCode.NoContent, (await Ejecutar(Controlador().GetVerificacionSiguiente())).StatusCode);
        }

        [TestMethod]
        public async Task Votar_DevuelveEstadoPuntosYTexto()
        {
            RespuestaVerificacionAsesorDTO r = ((OkNegotiatedContentResult<RespuestaVerificacionAsesorDTO>)await Votar("sí")).Content;
            Assert.AreEqual("SinVerificar", r.Estado);
            Assert.AreEqual(2, r.Puntos.Ganados);
            Assert.AreEqual(12, r.Puntos.Total);
            Assert.AreEqual("Gracias. Tienen que verla más compañeros antes de darla por buena.", r.Texto);
        }

        [TestMethod]
        public async Task Votar_400SinVotoOSinMotivo_404SiNoSePuede_409Apagado()
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Votar("quizá"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador().PostVerificacionVotar(128, null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Votar("No"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Votar("EnParte", "no"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Votar("Si", new string('a', 501)))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await Ejecutar(Votar("EnParte", "Depende de la zona que se trate"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Ejecutar(Votar("Si", mensaje: 404))).StatusCode);
            A.CallTo(() => repo.LeerMensajeAsync(5)).Returns(DatosVerificaciones.Duda(5, "prueba"));
            Assert.AreEqual(HttpStatusCode.NotFound, (await Ejecutar(Votar("Si", mensaje: 5))).StatusCode, "La suya");
            A.CallTo(() => repo.LeerMensajeAsync(6)).Returns(DatosVerificaciones.Duda(6, pregunta: "¿Este aceite se puede usar en el embarazo?"));
            Assert.AreEqual(HttpStatusCode.NotFound, (await Ejecutar(Votar("Si", mensaje: 6))).StatusCode, "De seguridad: solo la directora técnica");
            A.CallTo(() => parametros.VerificacionesEncendidas()).Returns(false);
            HttpResponseMessage apagado = await Ejecutar(Votar("Si"));
            Assert.AreEqual(HttpStatusCode.Conflict, apagado.StatusCode);
            StringAssert.Contains(await apagado.Content.ReadAsStringAsync(), "VERIFICACIONES_APAGADAS");
        }

        [TestMethod]
        public async Task Resumen_SoloGestion_YCuenta()
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador().GetVerificacionesResumen())).StatusCode);
            A.CallTo(() => repo.ContarAsync()).Returns(new Dictionary<string, int> { ["SinVerificar"] = 9, ["VerificadaPorCompaneros"] = 2, ["Confirmada"] = 1, ["EnRevision"] = 4, ["Incorrecta"] = 1 });
            ResumenVerificacionesAsesorDTO r = ((OkNegotiatedContentResult<ResumenVerificacionesAsesorDTO>)await Controlador(DatosPruebaAsesor.Empleado("Informática")).GetVerificacionesResumen()).Content;
            Assert.AreEqual(1, r.SinVerificar, "Las que se pueden preguntar, no las filas de la tabla");
            Assert.AreEqual(9, r.Dudas);
            Assert.AreEqual(75m, r.PorcentajeCorrectas);
        }

        [TestMethod]
        public async Task EnRevision_GestionYFormadoras_ConLosMotivos()
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador().GetVerificacionesEnRevision())).StatusCode);
            A.CallTo(() => repo.LeerAsync("EnRevision", A<int>._)).Returns(new List<VerificacionLeidaAsesor>
            {
                new VerificacionLeidaAsesor { Mensaje = DatosVerificaciones.Duda(128), Estado = "EnRevision", Votos = new List<VotoLeidoAsesor> { DatosVerificaciones.Voto("ana", "No", "sí que se puede") } }
            });
            A.CallTo(() => parametros.Dudas()).Returns(new ParametrosDudasAsesor { Formadoras = new HashSet<string> { "prueba" } });
            List<VerificacionAsesorDTO> r = ((OkNegotiatedContentResult<List<VerificacionAsesorDTO>>)await Controlador().GetVerificacionesEnRevision()).Content;
            Assert.AreEqual("sí que se puede", r.Single().Votos.Single().Motivo);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador(DatosPruebaAsesor.Empleado("Dirección")).GetVerificacionesEnRevision("rara"))).StatusCode);
        }

        [TestMethod]
        public async Task SinTablas_503ConSuCodigo_YSinPermiso403()
        {
            A.CallTo(() => repo.LeerCandidatasAsync(A<string>._, A<bool>._)).Throws(new AsesorVerificacionesSinTablasException());
            HttpResponseMessage r = await Ejecutar(Controlador().GetVerificacionSiguiente());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "BUSCADOR_ASESOR_VERIFICACIONES_SIN_TABLAS");
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Gestion);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador().GetVerificacionSiguiente())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Votar("Si"))).StatusCode);
        }

        [TestMethod]
        public void Interruptor_SinFilaEncendido()
        {
            Assert.IsTrue(ReglaParametrosVotacionAsesor.Si(null));
            Assert.IsFalse(ReglaParametrosVotacionAsesor.Si("0"));
            Assert.AreEqual("Buscador.Asesor.Verificaciones", ReglaVerificacionDuda.CLAVE_ENCENDIDO);
        }
    }
}
