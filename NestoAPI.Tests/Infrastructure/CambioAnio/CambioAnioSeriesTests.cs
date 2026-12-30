using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas.CambioAnio;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.CambioAnio
{
    [TestClass]
    public class CambioAnioSeriesTests
    {
        private static SerieFacturaFila S(string serie, string inicial, string contador = "2612345") =>
            new SerieFacturaFila { Empresa = "1", Serie = serie, FacturaInicial = inicial, Contador = contador };

        [TestMethod]
        public void FacturaInicial_LosDosDigitosDelAnioYCincoCeros()
        {
            Assert.AreEqual("2700000", ReglaCambioAnioSeries.FacturaInicial(2027));
            Assert.AreEqual("3000000", ReglaCambioAnioSeries.FacturaInicial(2030));
        }

        [TestMethod]
        public void Planificar_SoloLasQueEstanPorDebajo_NuncaBajaNiTocaLoQueNoSabeLeer()
        {
            ResultadoCambioAnioSeriesDTO p = ReglaCambioAnioSeries.Planificar(new[]
            {
                S("NV ", "2600000 "), S("CV", "2700000"), S("RV", "2800000"), S("ZZ", null), S("AA", "900"), S("XX", "A600000"), S("LL", "26000000")
            }, 2027);

            CollectionAssert.AreEqual(new[] { "NV", "ZZ", "AA" }, p.Cambios.Select(c => c.Serie).ToArray());
            Assert.IsTrue(p.Cambios.All(c => c.FacturaInicialNueva == "2700000"));
            Assert.AreEqual("2600000", p.Cambios[0].FacturaInicialAnterior);
            Assert.AreEqual(2, p.SeriesAlDia);
            Assert.AreEqual(2, p.Avisos.Count);
        }

        [TestMethod]
        public void Interruptor_SinFilaEncendido()
        {
            Assert.IsTrue(ReglaCambioAnioSeries.Encendido(null));
            Assert.IsTrue(ReglaCambioAnioSeries.Encendido("1"));
            Assert.IsFalse(ReglaCambioAnioSeries.Encendido(" 0 "));
            Assert.IsFalse(ReglaCambioAnioSeries.Encendido("apagado"));
        }

        // ---- el trabajo ----

        private readonly List<string> asuntos = new List<string>();
        private readonly List<string> cuerpos = new List<string>();
        private readonly List<string> destinos = new List<string>();
        private readonly List<Exception> elmah = new List<Exception>();
        private readonly IServicioCambioAnioSeries servicio = A.Fake<IServicioCambioAnioSeries>();

        private CambioAnioSeriesJobsService Trabajo(bool encendido = true)
        {
            var correo = A.Fake<IServicioCorreoElectronico>();
            _ = A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) =>
            {
                asuntos.Add(m.Subject);
                cuerpos.Add(m.Body);
                destinos.AddRange(m.To.Select(t => t.Address));
            }).Returns(true);
            return new CambioAnioSeriesJobsService(servicio, correo, () => encendido, () => new DateTime(2027, 1, 1, 0, 5, 0), elmah.Add);
        }

        [TestMethod]
        public async Task Trabajo_ConCambios_CorreoADireccionEInformatica()
        {
            ResultadoCambioAnioSeriesDTO r = ReglaCambioAnioSeries.Planificar(new[] { S("NV", "2600000") }, 2027);
            r.Cambios[0].ContadorNuevo = "2700000";
            _ = A.CallTo(() => servicio.Cambiar(2027, false, CambioAnioSeriesJobsService.USUARIO)).Returns(r);
            await Trabajo().EjecutarAsync();

            CollectionAssert.AreEquivalent(new[] { Constantes.Correos.CORREO_DIRECCION, Constantes.Correos.INFORMATICA }, destinos);
            StringAssert.Contains(cuerpos.Single(), "2600000");
            StringAssert.Contains(cuerpos.Single(), "2612345");
            StringAssert.Contains(cuerpos.Single(), "2700000");
            Assert.AreEqual(0, elmah.Count);
        }

        [TestMethod]
        public async Task Trabajo_SinNadaQueCambiarOApagado_NiCorreo()
        {
            _ = A.CallTo(() => servicio.Cambiar(A<int>._, A<bool>._, A<string>._)).Returns(new ResultadoCambioAnioSeriesDTO());
            await Trabajo().EjecutarAsync();
            Assert.AreEqual(0, asuntos.Count);

            Fake.ClearRecordedCalls(servicio);
            await Trabajo(false).EjecutarAsync();
            A.CallTo(servicio).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Trabajo_SiFalla_AvisaConElUpdateAManoYQuedaEnError()
        {
            _ = A.CallTo(() => servicio.Cambiar(A<int>._, A<bool>._, A<string>._)).Throws(new Exception("The UPDATE permission was denied"));
            _ = await Assert.ThrowsExceptionAsync<Exception>(() => Trabajo().EjecutarAsync());
            StringAssert.StartsWith(asuntos.Single(), "ATENCIÓN");
            StringAssert.Contains(cuerpos.Single(), "update series set [factura inicial] = '2700000'");
            StringAssert.Contains(cuerpos.Single(), "permission was denied");
            Assert.AreEqual(1, elmah.Count);
        }

        // ---- el controlador ----

        private SeriesFacturasController Controlador(params string[] roles) =>
            new SeriesFacturasController(servicio, () => new DateTime(2026, 12, 30), () => true)
            {
                User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), roles)
            };

        [TestMethod]
        public async Task Controlador_SoloDireccionEInformatica_EnsayoPorDefecto()
        {
            Assert.AreEqual(1, typeof(SeriesFacturasController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Length);
            _ = A.CallTo(() => servicio.Cambiar(A<int>._, A<bool>._, A<string>._)).Returns(new ResultadoCambioAnioSeriesDTO());

            var sinPermiso = (NegotiatedContentResult<string>)await Controlador("Almacén").PostCambioDeAnio();
            Assert.AreEqual(HttpStatusCode.Forbidden, sinPermiso.StatusCode);
            A.CallTo(servicio).MustNotHaveHappened();

            var ok = (OkNegotiatedContentResult<ResultadoCambioAnioSeriesDTO>)await Controlador(Constantes.GruposSeguridad.INFORMATICA).PostCambioDeAnio();
            Assert.IsTrue(ok.Content.Automatico);
            _ = A.CallTo(() => servicio.Cambiar(2026, true, "NUEVAVISION\\Carlos")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Controlador_ElAnioSiguienteSoloEnEnsayo()
        {
            _ = A.CallTo(() => servicio.Cambiar(A<int>._, A<bool>._, A<string>._)).Returns(new ResultadoCambioAnioSeriesDTO());
            SeriesFacturasController c = Controlador(Constantes.GruposSeguridad.DIRECCION);

            Assert.IsInstanceOfType(await c.PostCambioDeAnio(false, 2027), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await c.PostCambioDeAnio(true, 2028), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await c.PostCambioDeAnio(true, 2025), typeof(BadRequestErrorMessageResult));
            A.CallTo(servicio).MustNotHaveHappened();
            _ = await c.PostCambioDeAnio(true, 2027);
            _ = A.CallTo(() => servicio.Cambiar(2027, true, A<string>._)).MustHaveHappenedOnceExactly();
        }
    }
}
