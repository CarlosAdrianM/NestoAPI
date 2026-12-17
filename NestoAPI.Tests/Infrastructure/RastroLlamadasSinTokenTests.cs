using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>26/11/26: rastro de quién llama sin token a los endpoints que aún no lo exigen (una vez al día por endpoint e IP).</summary>
    [TestClass]
    public class RastroLlamadasSinTokenTests
    {
        private const string RUTA = "PUT api/ParametrosUsuario";

        [TestMethod]
        public void DebeApuntar_LaPrimeraDelDia_SiYLasSiguientesNo()
        {
            var memoria = new MemoriaRastroSinToken();
            DateTime manana = new DateTime(2026, 11, 26, 9, 0, 0);

            Assert.IsTrue(memoria.DebeApuntar(RUTA, "10.0.0.5", manana));
            Assert.IsFalse(memoria.DebeApuntar(RUTA, "10.0.0.5", manana.AddHours(3)));
            Assert.IsFalse(memoria.DebeApuntar(RUTA, "10.0.0.5", manana.AddHours(14).AddMinutes(59)), "el mismo día, a las 23:59");
        }

        [TestMethod]
        public void DebeApuntar_OtroDia_OtraVez()
        {
            var memoria = new MemoriaRastroSinToken();
            DateTime dia = new DateTime(2026, 11, 26, 23, 59, 0);

            Assert.IsTrue(memoria.DebeApuntar(RUTA, "10.0.0.5", dia));
            Assert.IsTrue(memoria.DebeApuntar(RUTA, "10.0.0.5", dia.AddMinutes(2)), "pasada la medianoche");
        }

        [TestMethod]
        public void DebeApuntar_PorEndpointEIp()
        {
            var memoria = new MemoriaRastroSinToken();
            DateTime ahora = new DateTime(2026, 11, 26, 9, 0, 0);

            Assert.IsTrue(memoria.DebeApuntar(RUTA, "10.0.0.5", ahora));
            Assert.IsTrue(memoria.DebeApuntar(RUTA, "10.0.0.6", ahora), "otra IP");
            Assert.IsTrue(memoria.DebeApuntar("GET api/ExtractosCliente/EnviarCorreoDomiciliacionDia", "10.0.0.5", ahora), "otro endpoint");
            Assert.IsFalse(memoria.DebeApuntar(RUTA + " ", " 10.0.0.5", ahora), "sin relleno");
        }

        [TestMethod]
        public void Texto_ConYSinDatos()
        {
            Assert.AreEqual("[Sin token] PUT api/ParametrosUsuario desde 10.0.0.5, User-Agent Nesto/1.10",
                RastroLlamadasSinToken.Texto(RUTA, "10.0.0.5", "Nesto/1.10"));
            Assert.AreEqual("[Sin token] PUT api/ParametrosUsuario desde (IP desconocida), User-Agent (sin User-Agent)",
                RastroLlamadasSinToken.Texto(RUTA, null, " "));
        }

        // ---------------------------------------------------------------- 02/12/26: PlantillaVentasController entero

        [TestMethod]
        public void RastroSinToken_Ruta_PlantillaDeLaAccionYNombre()
        {
            Assert.AreEqual("GET api/PlantillaVentas/Buscar (GetBuscarProductoContextual)",
                RastroSinTokenAttribute.Ruta("get", "api/PlantillaVentas/Buscar", "PlantillaVentas", "GetBuscarProductoContextual"));
            Assert.AreEqual("GET api/PlantillaVentas/{id} (GetCargarPrecio)",
                RastroSinTokenAttribute.Ruta("GET", "api/{controller}/{id}", "PlantillaVentas", "GetCargarPrecio"));
            Assert.AreEqual("POST api/PlantillaVentas",
                RastroSinTokenAttribute.Ruta("POST", null, "PlantillaVentas", null));
        }

        /// <summary>15/12/26 (OK de Carlos): cerrado con token; el rastro ya no hace falta y ninguna acción se abre con [AllowAnonymous].</summary>
        [TestMethod]
        public void PlantillaVentasController_ExigeTokenYSinRastroNiAllowAnonymous()
        {
            Assert.IsNotNull(typeof(PlantillaVentasController).GetCustomAttribute<AuthorizeAttribute>());
            Assert.IsNull(typeof(PlantillaVentasController).GetCustomAttribute<RastroSinTokenAttribute>());
            Assert.IsFalse(typeof(PlantillaVentasController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Any(m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null));
        }

        private static HttpActionContext Contexto(IPrincipal principal, string plantilla)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/" + plantilla + "?q=crema");
            request.Headers.UserAgent.ParseAdd("Nesto/1.10");
            var config = new HttpConfiguration();
            var ruta = new HttpRouteData(new HttpRoute(plantilla));
            var controlador = new HttpControllerContext(config, ruta, request)
            {
                ControllerDescriptor = new HttpControllerDescriptor(config, "PlantillaVentas", typeof(PlantillaVentasController)),
                RequestContext = new HttpRequestContext { Principal = principal, RouteData = ruta }
            };
            HttpActionDescriptor accion = A.Fake<HttpActionDescriptor>();
            A.CallTo(() => accion.ActionName).Returns("GetBuscarProductoContextual");
            return new HttpActionContext(controlador, accion);
        }

        private static List<string> Capturar(Action accion)
        {
            var apuntados = new List<string>();
            Action<Exception> anterior = RastroLlamadasSinToken.Registrador;
            RastroLlamadasSinToken.Registrador = ex => apuntados.Add(ex.Message);
            try
            {
                accion();
            }
            finally
            {
                RastroLlamadasSinToken.Registrador = anterior;
            }
            return apuntados;
        }

        [TestMethod]
        public void RastroSinToken_SinToken_ApuntaUnaVezYNoTocaLaRespuesta()
        {
            string plantilla = "api/PlantillaVentas/Buscar" + Guid.NewGuid().ToString("N");
            HttpActionContext contexto = Contexto(null, plantilla);

            List<string> apuntados = Capturar(() =>
            {
                new RastroSinTokenAttribute().OnActionExecuting(contexto);
                new RastroSinTokenAttribute().OnActionExecuting(Contexto(null, plantilla));
            });

            Assert.AreEqual($"[Sin token] GET {plantilla} (GetBuscarProductoContextual) desde (IP desconocida), User-Agent Nesto/1.10", apuntados.Single(),
                "Una vez al día por endpoint e IP");
            Assert.IsNull(contexto.Response, "No contesta nada: la acción sigue como siempre");
        }

        [TestMethod]
        public void RastroSinToken_ConToken_NoApunta()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Carlos") }, "Bearer");

            List<string> apuntados = Capturar(() => new RastroSinTokenAttribute().OnActionExecuting(
                Contexto(new ClaimsPrincipal(identidad), "api/PlantillaVentas/Buscar" + Guid.NewGuid().ToString("N"))));

            Assert.AreEqual(0, apuntados.Count);
        }

        [TestMethod]
        public void RastroSinToken_NuncaLanza()
        {
            new RastroSinTokenAttribute().OnActionExecuting(null);
        }

        // ---------------------------------------------------------------- 17/12/26: GET de api/ExtractosCliente

        private static ClaimsPrincipal ClienteTienda(string cliente)
            => new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Email, "cliente@test.com"), new Claim("cliente", cliente) }, "JWT"));

        private static HttpRequestMessage Peticion()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/ExtractosCliente?cliente=2");
            request.Headers.UserAgent.ParseAdd("TiendasNuevaVision/75");
            return request;
        }

        [TestMethod]
        public void ApuntarSiOtroCliente_ClienteDeLaTiendaConOtroCliente_ApuntaUnaVezSinLosNumeros()
        {
            string ruta = "GET api/ExtractosCliente (GetExtractosCliente)" + Guid.NewGuid().ToString("N");

            List<string> apuntados = Capturar(() =>
            {
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), ClienteTienda("1111"), ruta, new[] { "2222" });
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), ClienteTienda("1111"), ruta, new[] { "3333" });
            });

            Assert.AreEqual($"[Otro cliente] {ruta} desde (IP desconocida), User-Agent TiendasNuevaVision/75", apuntados.Single(),
                "Una vez al día por endpoint e IP");
            Assert.IsFalse(apuntados.Single().Contains("1111") || apuntados.Single().Contains("2222"), "Sin números de cliente");
        }

        [TestMethod]
        public void ApuntarSiOtroCliente_ElSuyoEmpleadoOSinToken_NoApunta()
        {
            string ruta = "GET api/ExtractosCliente (GetExtractosCliente)" + Guid.NewGuid().ToString("N");
            var empleado = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Carlos"), new Claim("IsEmployee", "true") }, "Bearer"));

            List<string> apuntados = Capturar(() =>
            {
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), ClienteTienda("1111"), ruta, new[] { "1111  " });
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), ClienteTienda("1111"), ruta, new[] { "1111", null });
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), empleado, ruta, new[] { "2222" });
                RastroLlamadasSinToken.ApuntarSiOtroCliente(Peticion(), null, ruta, new[] { "2222" });
                RastroLlamadasSinToken.ApuntarSiOtroCliente(null, null, ruta, null);
            });

            Assert.AreEqual(0, apuntados.Count);
        }

        [TestMethod]
        public void RastroSinToken_ClienteDeLaTiendaPideOtroCliente_ApuntaSinTocarLaRespuesta()
        {
            string plantilla = "api/ExtractosCliente" + Guid.NewGuid().ToString("N");
            HttpActionContext contexto = Contexto(ClienteTienda("1111"), plantilla);
            contexto.ActionArguments["cliente"] = "2222";

            List<string> apuntados = Capturar(() => new RastroSinTokenAttribute().OnActionExecuting(contexto));

            StringAssert.StartsWith(apuntados.Single(), $"[Otro cliente] GET {plantilla}");
            Assert.IsNull(contexto.Response);
        }

        [TestMethod]
        public void ExtractosClienteController_LosGetSinAuthorizeLlevanElRastro()
        {
            // Registrar y luego cerrar (Carlos 17/12/26): mientras no lleven [Authorize], todos con [RastroSinToken]
            List<MethodInfo> sinAuthorize = typeof(ExtractosClienteController)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.Name.StartsWith("Get") && m.GetCustomAttribute<AuthorizeAttribute>() == null)
                .ToList();

            Assert.AreEqual(4, sinAuthorize.Count, string.Join(", ", sinAuthorize.Select(m => m.Name)));
            Assert.IsTrue(sinAuthorize.All(m => m.GetCustomAttribute<RastroSinTokenAttribute>() != null));
        }

        [TestMethod]
        public void Apuntar_NuncaLanza()
        {
            RastroLlamadasSinToken.Apuntar(null, null, RUTA);
            RastroLlamadasSinToken.Apuntar(new System.Net.Http.HttpRequestMessage(), null, RUTA);
        }
    }
}
