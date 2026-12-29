using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Contabilidad.Diario;
using NestoAPI.Tests.Infrastructure.Contabilidad;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    [TestClass]
    public class DiarioContableControllerTests
    {
        private readonly IServicioDiarioContable servicio = A.Fake<IServicioDiarioContable>();

        private DiarioContableController Controller(bool permiso = true) => new DiarioContableController(servicio)
        {
            Request = new HttpRequestMessage(),
            Configuration = new HttpConfiguration(),
            User = ReglasDiarioContableTests.Usuario(@"NUEVAVISION\Carlos", "Dirección"),
            LeerParametroPropio = u => permiso && u == "Carlos" ? "1" : null
        };

        [TestMethod]
        public void PideIdentificarseYNoEsParaClientesDeLaTienda()
        {
            Assert.IsTrue(typeof(DiarioContableController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(typeof(DiarioContableController).GetCustomAttributes(true).Any(a => a.GetType().Name == "CerradoAClientesTiendaAttribute"));
        }

        [TestMethod]
        public async Task SinPermiso_403EnTodoYPuedeUsarFalse()
        {
            DiarioContableController c = Controller(permiso: false);
            Assert.IsFalse(((OkNegotiatedContentResult<bool>)c.GetPuedeUsar()).Content);
            var respuestas = new List<IHttpActionResult>
            {
                await c.GetDiarios("1"), await c.GetLineas("1", "Carlos"), await c.PostLinea(new LineaDiarioDTO()), await c.PutLinea(1, new LineaDiarioDTO()),
                await c.DeleteLinea(1, "1"), await c.PostCuentas(new PeticionCuentasDiario()), await c.PostContabilizar(new PeticionContabilizarDiario())
            };
            foreach (IHttpActionResult r in respuestas)
            {
                Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
            }
            Assert.AreEqual(0, Fake.GetCalls(servicio).Count());
        }

        [TestMethod]
        public async Task ConPermiso_Lee()
        {
            Assert.IsTrue(((OkNegotiatedContentResult<bool>)Controller().GetPuedeUsar()).Content);
            A.CallTo(() => servicio.LeerDiarios("1")).Returns(new List<DiarioContableDTO> { new DiarioContableDTO { Numero = "Carlos" } });
            var r = (OkNegotiatedContentResult<List<DiarioContableDTO>>)await Controller().GetDiarios("1");
            Assert.AreEqual("Carlos", r.Content.Single().Numero);
        }

        [TestMethod]
        public async Task Contabilizar_ElEnsayoConErroresEs200YDeVerdad409()
        {
            var peticion = new PeticionContabilizarDiario { Empresa = "1", Diario = "Carlos" };
            Assert.IsTrue(peticion.Ensayo, "Sin decir nada, no contabiliza");
            A.CallTo(() => servicio.Contabilizar(A<PeticionContabilizarDiario>._, A<string>._)).Returns(new ResultadoContabilizarDiario { Codigo = ReglasDiarioContable.CODIGO_CAMBIADO });
            Assert.IsInstanceOfType(await Controller().PostContabilizar(peticion), typeof(OkNegotiatedContentResult<ResultadoContabilizarDiario>));
            peticion.Ensayo = false;
            var r = (NegotiatedContentResult<ResultadoContabilizarDiario>)await Controller().PostContabilizar(peticion);
            Assert.AreEqual(HttpStatusCode.Conflict, r.StatusCode);
            Assert.AreEqual(ReglasDiarioContable.CODIGO_CAMBIADO, r.Content.Codigo);
        }

        [TestMethod]
        public async Task Contabilizar_SinDiario_400()
        {
            Assert.IsInstanceOfType(await Controller().PostContabilizar(null), typeof(BadRequestErrorMessageResult));
        }
    }
}
