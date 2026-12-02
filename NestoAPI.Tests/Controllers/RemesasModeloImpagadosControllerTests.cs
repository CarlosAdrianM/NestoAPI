using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#896: api/Remesas/ModeloImpagados (Comparacion y Entrenar), solo Dirección e Informática.</summary>
    [TestClass]
    public class RemesasModeloImpagadosControllerTests
    {
        private IRepositorioModeloImpagos repositorio;
        private IProgramadorModeloImpagos programador;
        private DateTime ahora;
        private string carpeta;
        private IRemesasService remesas;
        private IPredictorImpagos predictor;
        private int porcentajeControl;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = A.Fake<IRepositorioModeloImpagos>();
            A.CallTo(() => repositorio.TablaEntrenamientosExiste()).Returns(true);
            A.CallTo(() => repositorio.TablaPrediccionesExiste()).Returns(true);
            A.CallTo(() => repositorio.LeerCuentaSombra()).Returns(new CuentaSombraImpagos { Predicciones = 10, Pendientes = 10 });
            A.CallTo(() => repositorio.LeerResueltas(A<DateTime>._)).Returns(new List<PrediccionResueltaImpago>());
            programador = A.Fake<IProgramadorModeloImpagos>();
            A.CallTo(() => programador.Encolar(A<string>._)).Returns("81");
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).Returns("82");
            // Miércoles 25/11/2026 a las 10:00: horario de trabajo.
            ahora = new DateTime(2026, 11, 25, 10, 0, 0);
            carpeta = Path.Combine(Path.GetTempPath(), "impagos896c_" + Guid.NewGuid().ToString("N"));
            remesas = A.Fake<IRemesasService>();
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync(A<string>._, A<DateTime?>._)).Returns(Task.FromResult(new List<EfectoCandidatoDTO>
            {
                new EfectoCandidatoDTO { Id = 7, Cliente = "15191 ", Contacto = "0", Documento = "NV26001", Efecto = "1", ImportePendiente = 120m, Preseleccionado = true }
            }));
            predictor = A.Fake<IPredictorImpagos>();
            A.CallTo(() => predictor.HayAlgo).Returns(false);
            porcentajeControl = 0;
        }

        private RemesasModeloImpagadosController Controller(params string[] roles) =>
            new RemesasModeloImpagadosController(() => repositorio, programador, () => ahora, () => new AlmacenModeloImpagos(carpeta), () => false,
                () => remesas, a => predictor, () => porcentajeControl)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [TestMethod]
        public void Comparacion_SinGrupo_403DeUsted()
        {
            var resultado = (NegotiatedContentResult<string>)Controller("Administración").GetComparacion();

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO, resultado.Content);
            A.CallTo(() => repositorio.LeerResueltas(A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Comparacion_SinElScript_503()
        {
            A.CallTo(() => repositorio.TablaPrediccionesExiste()).Returns(false);

            var resultado = (NegotiatedContentResult<string>)Controller("Dirección").GetComparacion();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, resultado.StatusCode);
            StringAssert.Contains(resultado.Content, ModeloImpagosRemesasJobsService.SCRIPT);
        }

        [TestMethod]
        public void Comparacion_Informatica_200ConElUltimoEntrenamientoYLaSombra()
        {
            A.CallTo(() => repositorio.UltimoEntrenamiento()).Returns(new EntrenamientoModeloImpagos { Id = 3, AucModelo = 0.87, AucRegla = 0.85 });

            var resultado = Controller("Informática").GetComparacion(8) as OkNegotiatedContentResult<ComparacionModeloImpagosDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(8, resultado.Content.Semanas);
            Assert.AreEqual(3, resultado.Content.UltimoEntrenamiento.Id);
            Assert.AreEqual(10, resultado.Content.Sombra.Pendientes);
            Assert.IsFalse(resultado.Content.Fiable);
            Assert.IsFalse(resultado.Content.ModeloGuardado);
            Assert.IsFalse(resultado.Content.Ensenar);
            Assert.IsFalse(string.IsNullOrEmpty(resultado.Content.Veredicto));
        }

        [TestMethod]
        public async Task Candidatos_Vendedor_403DeUstedYNoLeeLosCandidatos()
        {
            var resultado = (NegotiatedContentResult<string>)await Controller("Vendedores", "Almacén").GetCandidatos("1");

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO_CANDIDATOS, resultado.Content);
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync(A<string>._, A<DateTime?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Candidatos_Administracion_LosVe_01dic26()
        {
            var resultado = await Controller("Administración").GetCandidatos("1") as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.IsNotNull(resultado);
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync("1", null)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Administracion_SigueSinVerComparacionNiEntrenar_01dic26()
        {
            var comparacion = (NegotiatedContentResult<string>)Controller("Administración").GetComparacion();
            var entrenar = (NegotiatedContentResult<string>)Controller("Administración").PostEntrenar();

            Assert.AreEqual(HttpStatusCode.Forbidden, comparacion.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO, comparacion.Content);
            Assert.AreEqual(HttpStatusCode.Forbidden, entrenar.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO_ENTRENAR, entrenar.Content);
            A.CallTo(() => programador.Encolar(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Candidatos_SinElScript_503()
        {
            A.CallTo(() => repositorio.TablaEntrenamientosExiste()).Returns(false);

            var resultado = (NegotiatedContentResult<string>)await Controller("Dirección").GetCandidatos("1");

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, resultado.StatusCode);
            Assert.AreEqual(ModeloImpagosRemesasJobsService.MENSAJE_SIN_TABLA, resultado.Content);
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync(A<string>._, A<DateTime?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Candidatos_Direccion_MismosParametrosQueEfectosCandidatos_SinModelo200YNoEscribe()
        {
            var hasta = new DateTime(2026, 11, 30);

            var resultado = await Controller("Dirección").GetCandidatos("1", hasta) as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.IsNotNull(resultado);
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync("1", hasta)).MustHaveHappenedOnceExactly();
            Assert.IsFalse(resultado.Content.ConModelo);
            Assert.AreEqual(CandidatosRiesgoImpagos.MENSAJE_SIN_MODELO, resultado.Content.Mensaje);
            Assert.AreEqual(ahora, resultado.Content.Fecha);
            Assert.AreEqual("15191", resultado.Content.Efectos.Single().Cliente);
            Assert.IsNull(resultado.Content.Efectos.Single().Probabilidad);
            A.CallTo(() => repositorio.GuardarPredicciones(A<IReadOnlyCollection<FilaPrediccionImpago>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Candidatos_Informatica_ConElInterruptorDeEnsenarApagado_TambienLosVe()
        {
            A.CallTo(() => predictor.HayAlgo).Returns(true);
            A.CallTo(() => predictor.Predecir(A<IList<RasgosImpago>>._)).ReturnsLazily((IList<RasgosImpago> r) =>
                r.Select(_ => new PrediccionRiesgoImpago { Probabilidad = 0.2, ProbabilidadRegla = 0.1, VersionModelo = "impagos-1" }).ToList());
            A.CallTo(() => repositorio.LeerEfectosCartera("1", A<IReadOnlyCollection<int>>._)).Returns(new List<ReciboGirado>());
            A.CallTo(() => repositorio.LeerHistorialClientes("1", A<IReadOnlyCollection<string>>._, A<DateTime>._)).Returns(new HistoricoImpagos());
            A.CallTo(() => repositorio.LeerNivelGeneral(A<DateTime>._)).Returns(new NivelGeneralImpagos(null, null));

            var resultado = await Controller("Informática").GetCandidatos("1") as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.IsTrue(resultado.Content.ConModelo);
            Assert.AreEqual("impagos-1", resultado.Content.VersionModelo);
            Assert.AreEqual("15-30 %", resultado.Content.Efectos.Single().Tramo);
            Assert.AreEqual(24m, resultado.Content.Total.ImporteEnRiesgo);
            Assert.AreEqual("WhatsApp", resultado.Content.Efectos.Single().Accion);
            Assert.AreEqual(24m, resultado.Content.Efectos.Single().ImporteEnRiesgo);
            Assert.AreEqual(1, resultado.Content.Total.WhatsApps);
            Assert.AreEqual(0, resultado.Content.Total.Llamadas);
            A.CallTo(() => remesas.LeerEfectosCandidatosSepaAsync("1", null)).MustHaveHappenedOnceExactly();
        }

        // 02/12/26, corte gestiones: la última gestión en Candidatos y POST …/Gestiones.

        [TestMethod]
        public async Task Candidatos_SinLaTablaDeGestiones_SigueIgualSinGestiones()
        {
            A.CallTo(() => repositorio.TablaGestionesExiste()).Returns(false);

            var resultado = await Controller("Administración").GetCandidatos("1") as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.IsNotNull(resultado);
            Assert.IsNull(resultado.Content.Efectos.Single().Gestion);
            Assert.AreEqual(0, resultado.Content.Efectos.Single().Gestiones);
            Assert.IsNotNull(resultado.Content.OpcionesGestion);
            A.CallTo(() => repositorio.LeerGestiones(A<string>._, A<IReadOnlyCollection<int>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Candidatos_ConLaTablaDeGestiones_LaUltimaDeCadaRecibo_UnaSolaLectura()
        {
            A.CallTo(() => repositorio.TablaGestionesExiste()).Returns(true);
            var ultima = new GestionImpagoDTO { Id = 4, NumOrden = 7, Canal = "WhatsApp", Resultado = "LeidoSinRespuesta", TextoResultado = "Leído, sin respuesta" };
            A.CallTo(() => repositorio.LeerGestiones("1", A<IReadOnlyCollection<int>>.That.IsSameSequenceAs(new[] { 7 })))
                .Returns(new Dictionary<int, ResumenGestionesImpago> { [7] = new ResumenGestionesImpago { Ultima = ultima, Numero = 2 } });

            var resultado = await Controller("Administración").GetCandidatos("1") as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.AreSame(ultima, resultado.Content.Efectos.Single().Gestion);
            Assert.AreEqual(2, resultado.Content.Efectos.Single().Gestiones);
            A.CallTo(() => repositorio.LeerGestiones(A<string>._, A<IReadOnlyCollection<int>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Candidatos_ElPorcentajeDeControlLlegaALosUmbrales()
        {
            porcentajeControl = 20;

            var resultado = await Controller("Dirección").GetCandidatos("1") as OkNegotiatedContentResult<CandidatosRiesgoImpagosDTO>;

            Assert.AreEqual(20, resultado.Content.Umbrales.ControlPorcentaje);
        }

        private static PeticionGestionImpagoDTO PeticionGestion() => new PeticionGestionImpagoDTO
        {
            Empresa = "1 ",
            Canal = "llamada",
            Resultado = "HabraSaldo",
            Nota = "  Dice que el lunes ingresa  ",
            VersionModelo = "impagos-1",
            Efectos = new List<EfectoGestionImpagoDTO>
            {
                new EfectoGestionImpagoDTO { NumOrden = 7, Cliente = "15191 ", Contacto = "0", Documento = "NV26001", Efecto = "1", Importe = 120m, Probabilidad = 0.35, AccionRecomendada = "Llamar" },
                new EfectoGestionImpagoDTO { NumOrden = 8, Cliente = "15191", Contacto = "0", Documento = "NV26002", Efecto = "1", Importe = 80m, Probabilidad = 0.2, AccionRecomendada = "whatsapp" }
            }
        };

        [TestMethod]
        public void Gestiones_SinGrupo_403YNoApunta()
        {
            var resultado = (NegotiatedContentResult<string>)Controller("Vendedores").PostGestiones(PeticionGestion());

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO_CANDIDATOS, resultado.Content);
            A.CallTo(() => repositorio.GuardarGestiones(A<IReadOnlyCollection<FilaGestionImpago>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Gestiones_QueNoValidan_400DeUsted()
        {
            A.CallTo(() => repositorio.TablaGestionesExiste()).Returns(true);
            PeticionGestionImpagoDTO otroSinNota = PeticionGestion();
            otroSinNota.Resultado = "Otro";
            otroSinNota.Nota = null;
            PeticionGestionImpagoDTO sinEfectos = PeticionGestion();
            sinEfectos.Efectos.Clear();
            PeticionGestionImpagoDTO leidoPorTelefono = PeticionGestion();
            leidoPorTelefono.Resultado = "LeidoSinRespuesta";

            var r1 = (NegotiatedContentResult<string>)Controller("Administración").PostGestiones(otroSinNota);
            var r2 = (NegotiatedContentResult<string>)Controller("Administración").PostGestiones(sinEfectos);
            var r3 = (NegotiatedContentResult<string>)Controller("Administración").PostGestiones(leidoPorTelefono);
            var r4 = (NegotiatedContentResult<string>)Controller("Administración").PostGestiones(null);

            Assert.AreEqual(HttpStatusCode.BadRequest, r1.StatusCode);
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_NOTA_OBLIGATORIA, r1.Content);
            Assert.AreEqual(HttpStatusCode.BadRequest, r2.StatusCode);
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_EFECTOS, r2.Content);
            Assert.AreEqual(HttpStatusCode.BadRequest, r3.StatusCode);
            StringAssert.Contains(r3.Content, "no vale para una gestión por Llamada");
            Assert.AreEqual(HttpStatusCode.BadRequest, r4.StatusCode);
            A.CallTo(() => repositorio.GuardarGestiones(A<IReadOnlyCollection<FilaGestionImpago>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Gestiones_SinElScript_503()
        {
            A.CallTo(() => repositorio.TablaGestionesExiste()).Returns(false);

            var resultado = (NegotiatedContentResult<string>)Controller("Administración").PostGestiones(PeticionGestion());

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, resultado.StatusCode);
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_TABLA, resultado.Content);
            StringAssert.Contains(resultado.Content, "Issue896g_GestionesImpago.sql");
            A.CallTo(() => repositorio.GuardarGestiones(A<IReadOnlyCollection<FilaGestionImpago>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Gestiones_Administracion_UnaFilaPorEfectoConLaMismaFechaYElUsuarioSinDominio()
        {
            A.CallTo(() => repositorio.TablaGestionesExiste()).Returns(true);
            List<FilaGestionImpago> filas = null;
            var creadas = new List<GestionImpagoDTO> { new GestionImpagoDTO { Id = 1, NumOrden = 7 }, new GestionImpagoDTO { Id = 2, NumOrden = 8 } };
            A.CallTo(() => repositorio.GuardarGestiones(A<IReadOnlyCollection<FilaGestionImpago>>._))
                .ReturnsLazily((IReadOnlyCollection<FilaGestionImpago> f) => { filas = f.ToList(); return creadas; });

            var resultado = Controller("Administración").PostGestiones(PeticionGestion()) as OkNegotiatedContentResult<List<GestionImpagoDTO>>;

            Assert.IsNotNull(resultado);
            Assert.AreSame(creadas, resultado.Content);
            Assert.AreEqual(2, filas.Count);
            Assert.IsTrue(filas.All(f => f.Fecha == ahora && f.Usuario == "Prueba" && f.Empresa == "1" && f.Canal == "Llamada"
                && f.Resultado == "HabraSaldo" && f.Nota == "Dice que el lunes ingresa" && f.VersionModelo == "impagos-1" && !f.GrupoControl));
            Assert.AreEqual("15191", filas[0].Cliente);
            Assert.AreEqual(120m, filas[0].Importe);
            Assert.AreEqual(0.35, filas[0].Probabilidad);
            Assert.AreEqual("Llamar", filas[0].AccionRecomendada);
            Assert.AreEqual("WhatsApp", filas[1].AccionRecomendada);
            Assert.AreEqual(8, filas[1].NumOrden);
        }

        [TestMethod]
        public void Entrenar_SinGrupo_403YNoEncola()
        {
            var resultado = (NegotiatedContentResult<string>)Controller("Administración", "Almacén").PostEntrenar();

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            Assert.AreEqual(RemesasModeloImpagadosController.MENSAJE_SIN_PERMISO_ENTRENAR, resultado.Content);
            A.CallTo(() => programador.Encolar(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Entrenar_SinElScript_503()
        {
            A.CallTo(() => repositorio.TablaEntrenamientosExiste()).Returns(false);

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ((NegotiatedContentResult<string>)Controller("Dirección").PostEntrenar()).StatusCode);
            A.CallTo(() => programador.Encolar(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Entrenar_EnHorario_SeProgramaParaLasNueveDeLaNoche()
        {
            var resultado = Controller("Dirección").PostEntrenar() as NegotiatedContentResult<LanzamientoModeloImpagosDTO>;

            Assert.AreEqual(HttpStatusCode.Accepted, resultado.StatusCode);
            Assert.IsTrue(resultado.Content.Programado);
            Assert.AreEqual("82", resultado.Content.JobId);
            StringAssert.Contains(resultado.Content.Mensaje, "21:00");
            A.CallTo(() => programador.Programar(new DateTime(2026, 11, 25, 21, 0, 0), @"NUEVAVISION\Prueba")).MustHaveHappenedOnceExactly();
            A.CallTo(() => programador.Encolar(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Entrenar_EnHorarioConAhora_SeEncola()
        {
            var resultado = Controller("Informática").PostEntrenar(ahora: true) as NegotiatedContentResult<LanzamientoModeloImpagosDTO>;

            Assert.AreEqual(HttpStatusCode.Accepted, resultado.StatusCode);
            Assert.IsFalse(resultado.Content.Programado);
            Assert.AreEqual("81", resultado.Content.JobId);
        }

        [TestMethod]
        public void Entrenar_FueraDeHorario_SeEncola()
        {
            ahora = new DateTime(2026, 11, 25, 22, 30, 0);

            var resultado = Controller("Dirección").PostEntrenar() as NegotiatedContentResult<LanzamientoModeloImpagosDTO>;

            Assert.IsFalse(resultado.Content.Programado);
            A.CallTo(() => programador.Encolar(@"NUEVAVISION\Prueba")).MustHaveHappenedOnceExactly();
        }
    }
}
