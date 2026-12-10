using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>Incidencia 1629, capa 3 (Carlos 10/12/26): GET api/Diagnostico/Invariantes y POST …/Medir (Dirección e Informática).</summary>
    [TestClass]
    public class DiagnosticoInvariantesControllerTests
    {
        private IProgramadorInvariantes programador;
        private DateTime ahora;
        private List<PasadaInvariantesDTO> pasadas;

        [TestInitialize]
        public void Preparar()
        {
            programador = A.Fake<IProgramadorInvariantes>();
            A.CallTo(() => programador.Encolar(A<string>._, A<string>._)).Returns("77");
            ahora = new DateTime(2026, 12, 10, 22, 0, 0); // jueves, fuera de horario
            pasadas = new List<PasadaInvariantesDTO>
            {
                new PasadaInvariantesDTO
                {
                    Inicio = ahora.AddHours(-21),
                    Resultados = new List<ResultadoInvarianteDTO> { new ResultadoInvarianteDTO { Clave = "uno", Total = 4, Cuando = ahora.AddHours(-21) } }
                }
            };
        }

        private static List<Invariante> Catalogo() => new List<Invariante>
        {
            new Invariante { Clave = "uno", Nombre = "Uno", Area = AreasInvariante.STOCK, Sql = "SELECT 1", QueHacer = "q1" },
            new Invariante { Clave = "dos", Nombre = "Dos", Area = AreasInvariante.COBROS, Sql = "SELECT 2", QueHacer = "q2" }
        };

        private DiagnosticoInvariantesController Controller(params string[] roles) =>
            new DiagnosticoInvariantesController(programador, () => ahora, Catalogo, () => pasadas, () => ModoInvariantes.Sombra)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [DataTestMethod]
        [DataRow("Almacén")]
        [DataRow("Administración")]
        public void SinGrupo_403YNoSeEncolaNada(string rol)
        {
            var get = (NegotiatedContentResult<string>)Controller(rol).GetInvariantes();
            var post = (NegotiatedContentResult<string>)Controller(rol).PostMedir();

            Assert.AreEqual(HttpStatusCode.Forbidden, get.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, post.StatusCode);
            Assert.AreEqual(DiagnosticoInvariantesController.MENSAJE_SIN_PERMISO, post.Content);
            A.CallTo(() => programador.Encolar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Get_LoUltimoDeCadaUna()
        {
            var r = (OkNegotiatedContentResult<EstadoInvariantesDTO>)Controller("Informática").GetInvariantes();

            Assert.AreEqual("Sombra", r.Content.Modo);
            Assert.AreEqual(2, r.Content.Invariantes.Count);
            Assert.AreEqual(4, r.Content.Invariantes[0].Total);
            Assert.IsNull(r.Content.Invariantes[1].Total);
        }

        [TestMethod]
        public void Get_SiNoSePuedeLeer_503DeUsted()
        {
            var c = new DiagnosticoInvariantesController(programador, () => ahora, Catalogo, () => throw new Exception("sin BD"), () => ModoInvariantes.Sombra)
            {
                User = new GenericPrincipal(new GenericIdentity("Carlos", "Bearer"), new[] { "Dirección" }),
                Request = new HttpRequestMessage()
            };

            var r = (NegotiatedContentResult<string>)c.GetInvariantes();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.AreEqual(DiagnosticoInvariantesController.MENSAJE_NO_SE_PUEDE_LEER, r.Content);
        }

        [TestMethod]
        public void Post_Todas_SeEncolaYDa202()
        {
            var r = (NegotiatedContentResult<LanzamientoInvariantesDTO>)Controller("Dirección").PostMedir();

            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.AreEqual("77", r.Content.JobId);
            Assert.IsNull(r.Content.Clave);
            CollectionAssert.AreEqual(new[] { "uno", "dos" }, r.Content.Invariantes);
            StringAssert.Contains(r.Content.Mensaje, "[Invariantes 10/12/26]");
            A.CallTo(() => programador.Encolar(null, @"NUEVAVISION\Carlos")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Post_UnaPorClave_ConSuClaveDelCatalogo()
        {
            var r = (NegotiatedContentResult<LanzamientoInvariantesDTO>)Controller("Informática").PostMedir(" DOS ");

            Assert.AreEqual("dos", r.Content.Clave);
            A.CallTo(() => programador.Encolar("dos", A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Post_ClaveQueNoExiste_400ConLasQueHay()
        {
            var r = (BadRequestErrorMessageResult)Controller("Informática").PostMedir("tres");

            StringAssert.Contains(r.Message, "uno, dos");
            A.CallTo(() => programador.Encolar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Post_EnHorario_400SalvoQueSePidaExpresamente()
        {
            ahora = new DateTime(2026, 12, 10, 11, 0, 0);

            var r = (BadRequestErrorMessageResult)Controller("Informática").PostMedir();
            Assert.AreEqual(DiagnosticoInvariantesController.MENSAJE_EN_HORARIO, r.Message);
            A.CallTo(() => programador.Encolar(A<string>._, A<string>._)).MustNotHaveHappened();

            var forzado = (NegotiatedContentResult<LanzamientoInvariantesDTO>)Controller("Informática").PostMedir("uno", enHorario: true);
            Assert.AreEqual(HttpStatusCode.Accepted, forzado.StatusCode);
        }
    }
}
