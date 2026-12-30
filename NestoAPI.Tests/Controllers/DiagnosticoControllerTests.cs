using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Diagnostico;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>Carlos 01/12/26: POST api/Diagnostico/MedirConsultas y GET …/Ultima (Dirección e Informática).</summary>
    [TestClass]
    public class DiagnosticoControllerTests
    {
        private IProgramadorMedicionConsultas programador;
        private DateTime ahora;
        private MedicionConsultasDTO ultima;

        [TestInitialize]
        public void Preparar()
        {
            programador = A.Fake<IProgramadorMedicionConsultas>();
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).Returns("91");
            ahora = new DateTime(2026, 12, 1, 13, 0, 0); // martes, en horario
            ultima = null;
        }

        private static List<ConsultaAMedir> Catalogo(DateTime _) => new List<ConsultaAMedir>
        {
            new ConsultaAMedir { Nombre = "uno", Camino = "Lector.Uno", Ejecutar = () => Task.FromResult(new MedidaConsulta()) },
            new ConsultaAMedir { Nombre = "dos", Camino = "Lector.Dos", Ejecutar = () => Task.FromResult(new MedidaConsulta()) }
        };

        private DiagnosticoController Controller(params string[] roles) =>
            new DiagnosticoController(programador, () => ahora, Catalogo, () => ultima)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [DataTestMethod]
        [DataRow("Almacén")]
        [DataRow("Administración")]
        public void SinGrupo_403YNoSeProgramaNada(string rol)
        {
            var post = (NegotiatedContentResult<string>)Controller(rol).PostMedirConsultas();
            var get = (NegotiatedContentResult<string>)Controller(rol).GetUltimaMedicion();

            Assert.AreEqual(HttpStatusCode.Forbidden, post.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, get.StatusCode);
            Assert.AreEqual(DiagnosticoController.MENSAJE_SIN_PERMISO, post.Content);
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Ensayo_NoProgramaYDevuelveLaLista()
        {
            var r = (OkNegotiatedContentResult<LanzamientoMedicionConsultasDTO>)Controller("Informática").PostMedirConsultas(ensayo: true);

            Assert.IsTrue(r.Content.Ensayo);
            Assert.IsNull(r.Content.JobId);
            CollectionAssert.AreEqual(new[] { "uno — Lector.Uno", "dos — Lector.Dos" }, r.Content.Consultas);
            Assert.AreEqual(new DateTime(2026, 12, 1, 22, 30, 0), r.Content.Programado);
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinHora_SeProgramaALas2230DeHoy()
        {
            var r = (NegotiatedContentResult<LanzamientoMedicionConsultasDTO>)Controller("Dirección").PostMedirConsultas();

            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.AreEqual("91", r.Content.JobId);
            StringAssert.Contains(r.Content.Mensaje, "[Medición de consultas 01/12/26]");
            A.CallTo(() => programador.Programar(new DateTime(2026, 12, 1, 22, 30, 0), @"NUEVAVISION\Carlos")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void SinHora_SiYaHanPasadoLas2230_ALos5Minutos()
        {
            ahora = new DateTime(2026, 12, 1, 23, 0, 0);

            _ = Controller("Dirección").PostMedirConsultas();

            A.CallTo(() => programador.Programar(new DateTime(2026, 12, 1, 23, 5, 0), A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void ConHoraEnHorario_400()
        {
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirConsultas(new DateTime(2026, 12, 2, 10, 0, 0)), typeof(BadRequestErrorMessageResult));
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void ConHoraPasada_400()
        {
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirConsultas(new DateTime(2026, 11, 30, 22, 0, 0)), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public void Ultima_SinNinguna_404()
        {
            var r = (NegotiatedContentResult<string>)Controller("Dirección").GetUltimaMedicion();

            Assert.AreEqual(HttpStatusCode.NotFound, r.StatusCode);
        }

        [TestMethod]
        public void Ultima_LaDevuelve()
        {
            ultima = new MedicionConsultasDTO { Texto = "x" };

            var r = (OkNegotiatedContentResult<MedicionConsultasDTO>)Controller("Dirección").GetUltimaMedicion();

            Assert.AreSame(ultima, r.Content);
        }
    }
}
