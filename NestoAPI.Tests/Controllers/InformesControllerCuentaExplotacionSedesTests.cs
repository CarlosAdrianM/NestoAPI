using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models.Informes;
using NestoAPI.Tests.Infraestructure.Informes;
using System;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>Carlos 02/12/26: GET api/Informes/CuentaExplotacionSedes (Dirección, Administración e Informática).</summary>
    [TestClass]
    public class InformesControllerCuentaExplotacionSedesTests
    {
        private static readonly DateTime DESDE = new DateTime(2026, 1, 1);
        private static readonly DateTime HASTA = new DateTime(2026, 10, 31);
        private ILectorCuentaExplotacionSedes lector;

        [TestInitialize]
        public void Setup()
        {
            lector = A.Fake<ILectorCuentaExplotacionSedes>();
            A.CallTo(() => lector.Leer(A<DateTime>._, A<DateTime>._, A<bool>._, A<string>._)).Returns(CuentaExplotacionSedesTests.Rejillas());
        }

        private InformesController Controller(IPrincipal usuario)
        {
            var controller = new InformesController(A.Fake<IInformesService>(), A.Fake<IServicioCorreoElectronico>())
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                CrearServicioCuentaExplotacionSedes = () => new ServicioCuentaExplotacionSedes(lector)
            };
            if (usuario != null)
            {
                controller.User = usuario;
            }
            return controller;
        }

        private InformesController Controller(string usuario, params string[] grupos) =>
            Controller(new GenericPrincipal(new GenericIdentity(usuario), grupos));

        private void NoSeHaLeido() =>
            A.CallTo(() => lector.Leer(A<DateTime>._, A<DateTime>._, A<bool>._, A<string>._)).MustNotHaveHappened();

        [DataTestMethod]
        [DataRow("NUEVAVISION\\Dirección")]
        [DataRow("NUEVAVISION\\Administración")]
        [DataRow("NUEVAVISION\\Informática")]
        [DataRow("NUEVAVISION\\Informatica")]
        public async Task Get_GruposConPermiso_200(string grupo)
        {
            IHttpActionResult r = await Controller("NUEVAVISION\\alguien", grupo).GetCuentaExplotacionSedes(DESDE, HASTA);

            CuentaExplotacionSedesDTO informe = ((OkNegotiatedContentResult<CuentaExplotacionSedesDTO>)r).Content;
            Assert.AreEqual(4, informe.Filas.Count);
            Assert.IsTrue(informe.SepararCursos);
            A.CallTo(() => lector.Leer(DESDE, HASTA, true, "74000005")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Get_SinSepararCursos_SeLoPasaAlSql()
        {
            _ = await Controller("NUEVAVISION\\Carlos", "NUEVAVISION\\Dirección").GetCuentaExplotacionSedes(DESDE, HASTA, separarCursos: false);

            A.CallTo(() => lector.Leer(DESDE, HASTA, false, "74000005")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Get_OtroGrupo_403SinLeer()
        {
            IHttpActionResult r = await Controller("NUEVAVISION\\paloma", "NUEVAVISION\\Tiendas").GetCuentaExplotacionSedes(DESDE, HASTA);

            var contenido = (NegotiatedContentResult<string>)r;
            Assert.AreEqual(HttpStatusCode.Forbidden, contenido.StatusCode);
            Assert.AreEqual(InformesController.MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES, contenido.Content);
            NoSeHaLeido();
        }

        [TestMethod]
        public async Task Get_ClienteDeLaTienda_403SinLeer()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", "15191") }, "Bearer");

            IHttpActionResult r = await Controller(new ClaimsPrincipal(identidad)).GetCuentaExplotacionSedes(DESDE, HASTA);

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
            NoSeHaLeido();
        }

        [TestMethod]
        public async Task Get_FechasQueNoValen_400SinLeer()
        {
            InformesController c = Controller("NUEVAVISION\\Carlos", "NUEVAVISION\\Dirección");

            Assert.IsInstanceOfType(await c.GetCuentaExplotacionSedes(null, HASTA), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await c.GetCuentaExplotacionSedes(DESDE, null), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await c.GetCuentaExplotacionSedes(HASTA, DESDE), typeof(BadRequestErrorMessageResult));
            var largo = (BadRequestErrorMessageResult)await c.GetCuentaExplotacionSedes(new DateTime(2020, 1, 1), HASTA);
            StringAssert.Contains(largo.Message, "3 años");
            NoSeHaLeido();
        }

        [DataTestMethod]
        [DataRow("NUEVAVISION\\Dirección")]
        [DataRow("NUEVAVISION\\Administración")]
        [DataRow("NUEVAVISION\\Informática")]
        public async Task GetPdf_GruposConPermiso_ApplicationPdf(string grupo)
        {
            IHttpActionResult r = await Controller("NUEVAVISION\\alguien", grupo).GetCuentaExplotacionSedesPdf(DESDE, HASTA);

            HttpResponseMessage respuesta = ((ResponseMessageResult)r).Response;
            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual("application/pdf", respuesta.Content.Headers.ContentType.MediaType);
            byte[] pdf = await respuesta.Content.ReadAsByteArrayAsync();
            Assert.AreEqual('%', (char)pdf[0]);
            A.CallTo(() => lector.Leer(DESDE, HASTA, true, "74000005")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPdf_SinSepararCursos_SeLoPasaAlSql()
        {
            _ = await Controller("NUEVAVISION\\Carlos", "NUEVAVISION\\Dirección").GetCuentaExplotacionSedesPdf(DESDE, HASTA, separarCursos: false);

            A.CallTo(() => lector.Leer(DESDE, HASTA, false, "74000005")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPdf_OtroGrupo_MismoPermisoQueElJson_403SinLeer()
        {
            IHttpActionResult r = await Controller("NUEVAVISION\\paloma", "NUEVAVISION\\Tiendas").GetCuentaExplotacionSedesPdf(DESDE, HASTA);

            var contenido = (NegotiatedContentResult<string>)r;
            Assert.AreEqual(HttpStatusCode.Forbidden, contenido.StatusCode);
            Assert.AreEqual(InformesController.MENSAJE_SIN_PERMISO_CUENTA_EXPLOTACION_SEDES, contenido.Content);
            NoSeHaLeido();
        }

        [TestMethod]
        public async Task GetPdf_ClienteDeLaTienda_403SinLeer()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", "15191") }, "Bearer");

            IHttpActionResult r = await Controller(new ClaimsPrincipal(identidad)).GetCuentaExplotacionSedesPdf(DESDE, HASTA);

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
            NoSeHaLeido();
        }

        [TestMethod]
        public async Task GetPdf_FechasQueNoValen_400SinLeer()
        {
            InformesController c = Controller("NUEVAVISION\\Carlos", "NUEVAVISION\\Dirección");

            Assert.IsInstanceOfType(await c.GetCuentaExplotacionSedesPdf(null, HASTA), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await c.GetCuentaExplotacionSedesPdf(HASTA, DESDE), typeof(BadRequestErrorMessageResult));
            var largo = (BadRequestErrorMessageResult)await c.GetCuentaExplotacionSedesPdf(new DateTime(2020, 1, 1), HASTA);
            StringAssert.Contains(largo.Message, "3 años");
            NoSeHaLeido();
        }

        [TestMethod]
        public async Task Get_NoCuadraYCuentasSinClasificar_Avisos()
        {
            A.CallTo(() => lector.Leer(A<DateTime>._, A<DateTime>._, A<bool>._, A<string>._))
                .Returns(CuentaExplotacionSedesTests.Rejillas(cuadra: false, sinClasificar: true));

            IHttpActionResult r = await Controller("NUEVAVISION\\Carlos", "NUEVAVISION\\Dirección").GetCuentaExplotacionSedes(DESDE, HASTA);

            CuentaExplotacionSedesDTO informe = ((OkNegotiatedContentResult<CuentaExplotacionSedesDTO>)r).Content;
            Assert.IsFalse(informe.Cuadre.Cuadra);
            Assert.AreEqual(2, informe.Avisos.Count);
            StringAssert.StartsWith(informe.Avisos[0], "El informe NO cuadra con la contabilidad");
            StringAssert.StartsWith(informe.Avisos[1], "Hay 2 cuentas con saldo sin clasificar");
        }
    }
}
