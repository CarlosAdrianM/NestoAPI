using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Sugerencia 1606 (Paloma, Carlos 04/12/26): «Solo mi cartera» en la lista de pedidos de Nesto. Desde el 02/12/26 la lista incluye
    /// los pedidos que CREÓ quien pide aunque el vendedor sea otro; con <c>soloCartera=true</c> salen solo los de su equipo. Sin el
    /// parámetro (NestoApp, TNV y Nesto con la casilla desmarcada), todo igual.
    /// </summary>
    [TestClass]
    public class PedidosVentaControllerSoloCarteraTests
    {
        // 1: de DV. 2: de LI, creado por quien pide. 3: de JE con DV de peluquería.
        private static IQueryable<CabPedidoVta> Cabeceras() => new List<CabPedidoVta>
        {
            new CabPedidoVta { Empresa = "1", Número = 1, Vendedor = "DV" },
            new CabPedidoVta { Empresa = "1", Número = 2, Vendedor = "LI" },
            new CabPedidoVta { Empresa = "1", Número = 3, Vendedor = "JE" }
        }.AsQueryable();

        private static IQueryable<VendedorPedidoGrupoProducto> Grupos() => new List<VendedorPedidoGrupoProducto>
        {
            new VendedorPedidoGrupoProducto { Empresa = "1", Pedido = 3, Vendedor = "DV" }
        }.AsQueryable();

        private static List<int> Lista(bool soloCartera, ref int lecturas)
        {
            int leidas = 0;
            List<int> creados = FiltroPedidosDelUsuario.CreadosSegunCartera(soloCartera, () => { leidas++; return new List<int> { 2 }; });
            lecturas = leidas;
            return FiltroPedidosDelUsuario.Aplicar(Cabeceras(), Grupos(), new List<string> { "DV" }, creados)
                .Select(c => c.Número).OrderBy(n => n).ToList();
        }

        [TestMethod]
        public void SoloCartera_QuitaLosQueSoloSalenPorHaberlosCreado_YNiLeeLaTabla()
        {
            int lecturas = 0;
            CollectionAssert.AreEqual(new[] { 1, 3 }, Lista(soloCartera: true, ref lecturas), "El 3 es de su cartera por el grupo de peluquería");
            Assert.AreEqual(0, lecturas);
        }

        [TestMethod]
        public void SinSoloCartera_ComoHastaAhora_ConLosCreados()
        {
            int lecturas = 0;
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Lista(soloCartera: false, ref lecturas));
            Assert.AreEqual(1, lecturas);
        }

        // ---------- Enrutado: los tres clientes que no mandan el parámetro siguen en la acción de siempre ----------

        private static HttpActionDescriptor AccionPara(string consulta)
        {
            var config = new HttpConfiguration();
            config.MapHttpAttributeRoutes();
            config.Routes.MapHttpRoute("DefaultApi", "api/{controller}/{id}", new { id = RouteParameter.Optional });
            config.EnsureInitialized();
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/PedidosVenta?" + consulta);
            IHttpRouteData routeData = config.Routes.GetRouteData(request);
            request.SetConfiguration(config);
            request.SetRouteData(routeData);
            HttpControllerDescriptor descriptor = config.Services.GetHttpControllerSelector().SelectController(request);
            var contexto = new HttpControllerContext(config, routeData, request) { ControllerDescriptor = descriptor };
            return config.Services.GetActionSelector().SelectAction(contexto);
        }

        private static string Firma(HttpActionDescriptor accion)
            => accion.ActionName + "(" + string.Join(",", accion.GetParameters().Select(p => p.ParameterName)) + ")";

        [DataTestMethod]
        [DataRow("vendedor=DV", "GetPedidosVenta(vendedor)")]
        [DataRow("vendedor=", "GetPedidosVenta(vendedor)")]
        [DataRow("vendedor=DV&estado=-3", "GetPedidosVenta(vendedor,estado)")]
        [DataRow("vendedor=DV&cliente=15191", "GetPedidosVenta(vendedor,cliente)")]
        [DataRow("empresa=1&numero=931675", "GetPedidoVenta(empresa,numero)")]
        [DataRow("vendedor=DV&soloCartera=true", "GetPedidosVenta(vendedor,soloCartera)")]
        [DataRow("vendedor=DV&estado=-3&soloCartera=true", "GetPedidosVenta(vendedor,estado,soloCartera)")]
        public void Enrutado_CadaConsultaVaASuAccion(string consulta, string firma)
        {
            Assert.AreEqual(firma, Firma(AccionPara(consulta)));
        }
    }
}
