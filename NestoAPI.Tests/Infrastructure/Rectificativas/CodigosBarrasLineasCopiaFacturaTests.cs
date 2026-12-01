using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Models.PreparacionAlmacen;
using NestoAPI.Models.Rectificativas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Rectificativas
{
    /// <summary>
    /// NestoAPI#863: GET api/PedidosVenta/CopiarFactura/Lineas trae los códigos de barras de cada producto para marcar con la pistola las
    /// líneas que vuelven (caso del 13/11/26: factura de 13 líneas de la que volvieron 10). Aditivo y en UNA lectura para todas.
    /// </summary>
    [TestClass]
    public class CodigosBarrasLineasCopiaFacturaTests
    {
        private IGestorCopiaPedidos gestor;
        private IRepositorioCodigosBarras repositorio;

        [TestInitialize]
        public void Inicializar()
        {
            gestor = A.Fake<IGestorCopiaPedidos>();
            repositorio = A.Fake<IRepositorioCodigosBarras>();
            A.CallTo(() => gestor.LineasParaCopiar("1", "NV2616046")).Returns(new LineasFacturaParaCopiarDTO
            {
                Empresa = "1",
                Factura = "NV2616046",
                Lineas = new List<LineaFacturaParaCopiarDTO>
                {
                    new LineaFacturaParaCopiarDTO { NumeroOrden = 1, Producto = "17404", Cantidad = 5 },
                    new LineaFacturaParaCopiarDTO { NumeroOrden = 2, Producto = "17404", Cantidad = 1 },
                    new LineaFacturaParaCopiarDTO { NumeroOrden = 3, Producto = "38631", Cantidad = 2 },
                    new LineaFacturaParaCopiarDTO { NumeroOrden = 4, Producto = "62400003", Cantidad = 1, EsCuentaContable = true, EsGastosEnvio = true }
                }
            });
            A.CallTo(() => repositorio.CodigosActivos("1", A<IReadOnlyCollection<string>>._)).Returns(new Dictionary<string, List<string>>
            {
                ["17404"] = new List<string> { "8435119004588", "2900000000018", "123" }
            });
        }

        private CopiarFacturaLineasController Controlador(Func<string, IEnumerable<IConCodigosBarras>, Task> completar)
        {
            return new CopiarFacturaLineasController(gestor, completar)
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Alfredo") }, "prueba"))
            };
        }

        [TestMethod]
        public async Task GetLineas_CadaLineaConLosCodigosDeSuProducto_UnaSolaLectura_YLasDeCuentaContableSinCodigos()
        {
            var respuesta = await Controlador((e, l) => CompletadorCodigosBarras.Completar(repositorio, e, l)).GetLineas("1", "NV2616046")
                as OkNegotiatedContentResult<LineasFacturaParaCopiarDTO>;

            List<LineaFacturaParaCopiarDTO> lineas = respuesta.Content.Lineas;
            CollectionAssert.AreEqual(new[] { "8435119004588", "2900000000018" }, lineas[0].CodigosBarras); // solo GTIN válidos, el principal primero
            CollectionAssert.AreEqual(lineas[0].CodigosBarras, lineas[1].CodigosBarras);
            Assert.AreEqual(0, lineas[2].CodigosBarras.Count); // sin códigos
            Assert.AreEqual(0, lineas[3].CodigosBarras.Count); // portes: ni se busca
            A.CallTo(() => repositorio.CodigosActivos("1", A<IReadOnlyCollection<string>>.That.Matches(p =>
                p.Count == 2 && p.Contains("17404") && p.Contains("38631")))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetLineas_SiFallaLaLecturaDeCodigos_DevuelveLasLineasSinCodigos()
        {
            A.CallTo(() => repositorio.CodigosActivos(A<string>._, A<IReadOnlyCollection<string>>._)).Throws(new Exception("BD caída"));

            var respuesta = await Controlador((e, l) => CompletadorCodigosBarras.Completar(repositorio, e, l)).GetLineas("1", "NV2616046")
                as OkNegotiatedContentResult<LineasFacturaParaCopiarDTO>;

            Assert.IsNotNull(respuesta);
            Assert.IsTrue(respuesta.Content.Lineas.All(l => l.CodigosBarras != null && l.CodigosBarras.Count == 0));
        }

        [TestMethod]
        public void LineaParaCopiar_CodigosBarras_NuncaNula_YSinCampoCodigoBarrasEnElJson()
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new LineaFacturaParaCopiarDTO { Producto = "17404" });

            StringAssert.Contains(json, "\"CodigosBarras\":[]");
            Assert.IsFalse(json.Contains("\"CodigoBarras\""));
        }
    }
}
