using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#917 corte 2: GET api/CanalesExternos/Amazon/Stock/Sombra (solo lectura).</summary>
    [TestClass]
    public class StockAmazonSombraControllerTests
    {
        private static ResultadoStockAmazonSombra Resultado()
        {
            return new ResultadoStockAmazonSombra
            {
                Calculado = new DateTime(2026, 12, 3, 6, 40, 0),
                InformeAmazon = "R1",
                EstrategiaDuplicados = "Compartida",
                Resumen = new ResumenStockAmazonDTO { Listados = 4, EnvioPropio = 4, Diferencias = 4 },
                Diferencias = new List<DiferenciaStockAmazonDTO>
                {
                    new DiferenciaStockAmazonDTO { Sku = "A/2", Producto = "A", Motivo = "SufijoSinActualizar" },
                    new DiferenciaStockAmazonDTO { Sku = "B", Producto = "B", Motivo = "ACeroConStock" },
                    new DiferenciaStockAmazonDTO { Sku = "C", Producto = "C", Motivo = "ACeroConStock" },
                    new DiferenciaStockAmazonDTO { Sku = "Dx9", Producto = "D", Motivo = "SufijoSinActualizar" }
                },
                ConSufijo = new List<DiferenciaStockAmazonDTO>
                {
                    new DiferenciaStockAmazonDTO { Sku = "A/2", Producto = "A", Motivo = "SufijoSinActualizar" },
                    new DiferenciaStockAmazonDTO { Sku = "41677/2", Producto = "41677", Motivo = null }
                }
            };
        }

        private static StockAmazonSombraController Controlador(bool encendido = true, IPrincipal usuario = null, List<bool> llamadas = null)
        {
            return new StockAmazonSombraController(recalcular =>
            {
                llamadas?.Add(recalcular);
                return Task.FromResult(Resultado());
            }, () => encendido)
            {
                User = usuario ?? new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Enrique"), new string[0])
            };
        }

        [TestMethod]
        public void ElEndpoint_LlevaAuthorizeYSuRuta()
        {
            var metodo = typeof(StockAmazonSombraController).GetMethod(nameof(StockAmazonSombraController.GetSombra));
            Assert.IsTrue(metodo.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            var ruta = (RouteAttribute)metodo.GetCustomAttributes(typeof(RouteAttribute), true).Single();
            Assert.AreEqual("api/CanalesExternos/Amazon/Stock/Sombra", ruta.Template);
            Assert.IsTrue(metodo.GetCustomAttributes(typeof(HttpGetAttribute), true).Any(), "solo GET: no escribe nada");
        }

        [TestMethod]
        public async Task SinFiltros_TodoElResumenYLaPrimeraPagina()
        {
            var llamadas = new List<bool>();

            var r = await Controlador(llamadas: llamadas).GetSombra() as OkNegotiatedContentResult<StockAmazonSombraDTO>;

            Assert.IsNotNull(r);
            Assert.AreEqual(4, r.Content.TotalFiltradas);
            Assert.AreEqual(4, r.Content.Diferencias.Count);
            Assert.AreEqual("R1", r.Content.InformeAmazon);
            Assert.AreEqual(StockAmazonSombraController.LIMITE_POR_DEFECTO, r.Content.Limite);
            CollectionAssert.AreEqual(new[] { false }, llamadas, "sin recalcular, la pasada guardada");
        }

        [TestMethod]
        public async Task ConSufijo_TodosSinPaginarYConElFiltroDeSku()
        {
            var todos = await Controlador().GetSombra(motivo: "ACeroConStock", limite: 1) as OkNegotiatedContentResult<StockAmazonSombraDTO>;
            var deStaleks = await Controlador().GetSombra(sku: "41677") as OkNegotiatedContentResult<StockAmazonSombraDTO>;

            Assert.AreEqual(2, todos.Content.ConSufijo.Count, "el motivo y la página no los recortan (Enrique 03/12/26)");
            Assert.AreEqual("41677/2", deStaleks.Content.ConSufijo.Single().Sku);
            Assert.IsNull(deStaleks.Content.ConSufijo.Single().Motivo, "cuadra, y sale igual");
        }

        [TestMethod]
        public async Task FiltraPorMotivoYPagina()
        {
            var r = await Controlador().GetSombra(motivo: "acerocONSTOCK", desde: 1, limite: 1) as OkNegotiatedContentResult<StockAmazonSombraDTO>;

            Assert.AreEqual(2, r.Content.TotalFiltradas);
            Assert.AreEqual("C", r.Content.Diferencias.Single().Sku);
        }

        [TestMethod]
        public async Task FiltraPorSkuOProducto()
        {
            var r = await Controlador().GetSombra(sku: "D") as OkNegotiatedContentResult<StockAmazonSombraDTO>;

            Assert.AreEqual("Dx9", r.Content.Diferencias.Single().Sku);
        }

        [TestMethod]
        public async Task LimiteDeMas_SeCapa()
        {
            var r = await Controlador().GetSombra(limite: 999999) as OkNegotiatedContentResult<StockAmazonSombraDTO>;

            Assert.AreEqual(StockAmazonSombraController.LIMITE_MAXIMO, r.Content.Limite);
        }

        [TestMethod]
        public async Task Recalcular_LoPasaAlServicio()
        {
            var llamadas = new List<bool>();

            await Controlador(llamadas: llamadas).GetSombra(recalcular: true);

            CollectionAssert.AreEqual(new[] { true }, llamadas);
        }

        [TestMethod]
        public async Task MotivoQueNoExiste_400()
        {
            Assert.IsInstanceOfType(await Controlador().GetSombra(motivo: "Inventado"), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Apagado_503_SinCalcular()
        {
            var llamadas = new List<bool>();

            var r = await Controlador(encendido: false, llamadas: llamadas).GetSombra() as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task ClienteDeLaTienda_403()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer");

            var r = await Controlador(usuario: new ClaimsPrincipal(identidad)).GetSombra() as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
        }
    }
}
