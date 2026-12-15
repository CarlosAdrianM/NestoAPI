using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Controllers;

namespace NestoAPI.Tests.Infrastructure.Seguridad
{
    /// <summary>
    /// NestoAPI#190 (01/12/26): con un token de cliente de la tienda (TNV, claim «cliente») PedidosVentaController solo deja
    /// pedir su pedido por número, su versión y el cálculo de portes; todo lo demás, 403. En PlantillaVentasController, la
    /// plantilla solo la de su cliente y las demás acciones con datos de un cliente por parámetro, 403. A empleados, vendedores
    /// y llamadas sin token no les cambia nada.
    /// </summary>
    [TestClass]
    public class CerradoAClientesTiendaTests
    {
        private const string CLIENTE = "15191";

        /// <summary>Lo que la app de clientes puede seguir pidiendo de PedidosVentaController.</summary>
        private static readonly string[] ABIERTAS_PEDIDOS_VENTA = { "GetPedidoVenta", "GetVersionPedido", "CalcularPortes" };

        private static readonly string[] CERRADAS_PLANTILLA = { "GetDireccionesEntrega", "GetUltimasVentasProductoCliente",
            "GetCargarPrecio", "GetPedidosPendientes", "GetPedidosPendientesDetalle" };

        private static IPrincipal ClienteTienda(string cliente = CLIENTE)
        {
            var identidad = new ClaimsIdentity("Bearer");
            identidad.AddClaim(new Claim(ClaimTypes.Name, "cliente@ejemplo.es"));
            identidad.AddClaim(new Claim("cliente", cliente));
            return new ClaimsPrincipal(identidad);
        }

        private static IPrincipal Empleado()
        {
            var identidad = new ClaimsIdentity("Bearer");
            identidad.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Carlos"));
            identidad.AddClaim(new Claim("IsEmployee", "true"));
            return new ClaimsPrincipal(identidad);
        }

        private static IPrincipal Vendedor()
        {
            var identidad = new ClaimsIdentity("Bearer");
            identidad.AddClaim(new Claim(ClaimTypes.Name, "vendedor@nuevavision.es"));
            identidad.AddClaim(new Claim("IsVendedor", "true"));
            identidad.AddClaim(new Claim("Vendedor", "PA"));
            return new ClaimsPrincipal(identidad);
        }

        private static IPrincipal Anonimo() => new ClaimsPrincipal(new ClaimsIdentity());

        /// <summary>Las acciones que Web API publica de un controlador (públicas de instancia, sin [NonAction]).</summary>
        private static List<MethodInfo> Acciones(Type controlador)
            => controlador.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && !m.GetCustomAttributes(typeof(NonActionAttribute), true).Any())
                .ToList();

        /// <summary>Pasa la petición por el filtro tal como lo hace el pipeline de Web API y devuelve la respuesta que pone (o null).</summary>
        private static HttpResponseMessage PasarPorElFiltro(Type controlador, MethodInfo accion, IPrincipal usuario)
        {
            var config = new HttpConfiguration();
            var request = new HttpRequestMessage(HttpMethod.Get, "https://api.nuevavision.es/api/PedidosVenta");
            request.SetConfiguration(config);
            var descriptorControlador = new HttpControllerDescriptor(config, controlador.Name.Replace("Controller", ""), controlador);
            var contextoControlador = new HttpControllerContext
            {
                Configuration = config,
                Request = request,
                RequestContext = new HttpRequestContext { Principal = usuario, Configuration = config },
                ControllerDescriptor = descriptorControlador
            };
            var contexto = new HttpActionContext(contextoControlador, new ReflectedHttpActionDescriptor(descriptorControlador, accion));
            new CerradoAClientesTiendaAttribute().OnAuthorization(contexto);
            return contexto.Response;
        }

        // ===== LA REGLA =====

        [TestMethod]
        public void SeCierra_ClienteTiendaEnAccionInterna_True()
        {
            Assert.IsTrue(CerradoAClientesTiendaAttribute.SeCierra(ClienteTienda(), accionAbiertaAClientesTienda: false));
        }

        [TestMethod]
        public void SeCierra_ClienteTiendaEnAccionAbierta_False()
        {
            Assert.IsFalse(CerradoAClientesTiendaAttribute.SeCierra(ClienteTienda(), accionAbiertaAClientesTienda: true));
        }

        [TestMethod]
        public void SeCierra_EmpleadoVendedorAnonimoONulo_NuncaSeCierra()
        {
            Assert.IsFalse(CerradoAClientesTiendaAttribute.SeCierra(Empleado(), false));
            Assert.IsFalse(CerradoAClientesTiendaAttribute.SeCierra(Vendedor(), false));
            Assert.IsFalse(CerradoAClientesTiendaAttribute.SeCierra(Anonimo(), false));
            Assert.IsFalse(CerradoAClientesTiendaAttribute.SeCierra(null, false));
        }

        [TestMethod]
        public void PuedeVerDatosDeCliente_ClienteTienda_SoloElSuyo()
        {
            Assert.IsTrue(ValidadorAccesoCliente.PuedeVerDatosDeCliente(ClienteTienda(), CLIENTE));
            Assert.IsTrue(ValidadorAccesoCliente.PuedeVerDatosDeCliente(ClienteTienda(), CLIENTE + "   "), "Los códigos de la BD vienen con espacios");
            Assert.IsFalse(ValidadorAccesoCliente.PuedeVerDatosDeCliente(ClienteTienda(), "15192"));
            Assert.IsFalse(ValidadorAccesoCliente.PuedeVerDatosDeCliente(ClienteTienda(), null));
        }

        [TestMethod]
        public void PuedeVerDatosDeCliente_EmpleadoVendedorYAnonimo_ComoSiempre()
        {
            Assert.IsTrue(ValidadorAccesoCliente.PuedeVerDatosDeCliente(Empleado(), "15192"));
            Assert.IsTrue(ValidadorAccesoCliente.PuedeVerDatosDeCliente(Vendedor(), "15192"));
            Assert.IsTrue(ValidadorAccesoCliente.PuedeVerDatosDeCliente(Anonimo(), "15192"));
        }

        // ===== PedidosVentaController =====

        [TestMethod]
        public void PedidosVenta_LlevaElFiltroEnLaClase()
        {
            Assert.IsTrue(typeof(PedidosVentaController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsTrue(typeof(PedidosVentaController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any(),
                "El [Authorize] de clase sigue como estaba");
        }

        [TestMethod]
        public void PedidosVenta_SoloSuPedidoSuVersionYLosPortesEstanAbiertos()
        {
            List<string> abiertas = Acciones(typeof(PedidosVentaController))
                .Where(m => m.GetCustomAttributes(typeof(AbiertoAClientesTiendaAttribute), false).Any())
                .Select(m => m.Name).Distinct().OrderBy(n => n).ToList();
            CollectionAssert.AreEqual(ABIERTAS_PEDIDOS_VENTA.OrderBy(n => n).ToList(), abiertas,
                "Abrir otra acción a los clientes de la tienda es una decisión: revisar NestoAPI#190 y docs/claude/plataforma-avisos.md");
        }

        [TestMethod]
        public void PedidosVenta_ClienteTienda_TodaAccionNoAbiertaContesta403DeUsted()
        {
            List<MethodInfo> cerradas = Acciones(typeof(PedidosVentaController))
                .Where(m => !ABIERTAS_PEDIDOS_VENTA.Contains(m.Name)).ToList();
            Assert.IsTrue(cerradas.Count > 40, $"Se esperaban todas las acciones del controlador y hay {cerradas.Count}");
            foreach (MethodInfo accion in cerradas)
            {
                HttpResponseMessage respuesta = PasarPorElFiltro(typeof(PedidosVentaController), accion, ClienteTienda());
                Assert.IsNotNull(respuesta, $"{accion.Name} debería cerrarse a un cliente de la tienda");
                Assert.AreEqual(HttpStatusCode.Forbidden, respuesta.StatusCode, accion.Name);
                HttpError error = respuesta.Content.ReadAsAsync<HttpError>().Result;
                Assert.AreEqual(ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA, error.Message, accion.Name);
            }
        }

        [TestMethod]
        public void PedidosVenta_ClienteTienda_SuPedidoSuVersionYPortesPasanElFiltro()
        {
            foreach (MethodInfo accion in Acciones(typeof(PedidosVentaController)).Where(m => ABIERTAS_PEDIDOS_VENTA.Contains(m.Name)))
            {
                Assert.IsNull(PasarPorElFiltro(typeof(PedidosVentaController), accion, ClienteTienda()), accion.Name);
            }
        }

        [TestMethod]
        public void PedidosVenta_EmpleadoVendedorYSinToken_ElFiltroNoTocaNinguna()
        {
            foreach (MethodInfo accion in Acciones(typeof(PedidosVentaController)))
            {
                Assert.IsNull(PasarPorElFiltro(typeof(PedidosVentaController), accion, Empleado()), $"Empleado: {accion.Name}");
                Assert.IsNull(PasarPorElFiltro(typeof(PedidosVentaController), accion, Vendedor()), $"Vendedor: {accion.Name}");
                Assert.IsNull(PasarPorElFiltro(typeof(PedidosVentaController), accion, Anonimo()), $"Sin token: {accion.Name}");
            }
        }

        [TestMethod]
        public void PedidosVenta_CalcularPortesPost_ClienteTienda_CalculaComoSiempre()
        {
            // Lo que pide TNV (PortesService): código postal y base imponible. No lee nada de ningún cliente.
            var controlador = new PedidosVentaController(A.Fake<NVEntities>());
            controlador.User = ClienteTienda();
            IHttpActionResult resultado = controlador.CalcularPortes(new PedidoPortesInput
            {
                CodigoPostal = "28001",
                BaseImponibleProductos = 50,
                AnadirPortes = true
            });
            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.OkNegotiatedContentResult<ResultadoPortes>));
        }

        // ===== PlantillaVentasController =====

        [TestMethod]
        public void PlantillaVentas_AccionesConDatosDeUnCliente_CerradasAlClienteTienda()
        {
            foreach (MethodInfo accion in Acciones(typeof(PlantillaVentasController)).Where(m => CERRADAS_PLANTILLA.Contains(m.Name)))
            {
                Assert.IsTrue(accion.GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), false).Any(), accion.Name);
                HttpResponseMessage respuesta = PasarPorElFiltro(typeof(PlantillaVentasController), accion, ClienteTienda());
                Assert.AreEqual(HttpStatusCode.Forbidden, respuesta?.StatusCode, accion.Name);
                Assert.IsNull(PasarPorElFiltro(typeof(PlantillaVentasController), accion, Empleado()), $"Empleado: {accion.Name}");
                Assert.IsNull(PasarPorElFiltro(typeof(PlantillaVentasController), accion, Vendedor()), $"Vendedor: {accion.Name}");
                Assert.IsNull(PasarPorElFiltro(typeof(PlantillaVentasController), accion, Anonimo()), $"Sin token: {accion.Name}");
            }
            Assert.AreEqual(6, Acciones(typeof(PlantillaVentasController)).Count(m => CERRADAS_PLANTILLA.Contains(m.Name)),
                "Cinco acciones, seis métodos (dos sobrecargas de direcciones)");
        }

        [TestMethod]
        public void PlantillaVentas_SinFiltroEnLaClase_ConAuthorize()
        {
            // Las búsquedas de productos, stock y condiciones no son de ningún cliente: sin filtro de la tienda en la clase. Desde el 15/12/26
            // (OK de Carlos) la clase exige token; los clientes de la tienda siguen con el 403 de cada acción.
            Assert.IsFalse(typeof(PlantillaVentasController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsTrue(typeof(PlantillaVentasController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
        }

        [TestMethod]
        public void GetPlantillaVentas_ClienteTiendaPideLaDeOtroCliente_403DeUsted()
        {
            var controlador = new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), A.Fake<NVEntities>())
            {
                Request = new HttpRequestMessage(HttpMethod.Get, "https://api.nuevavision.es/api/PlantillaVentas?empresa=1&cliente=15192"),
                User = ClienteTienda()
            };
            controlador.Request.SetConfiguration(new HttpConfiguration());

            HttpResponseException excepcion = null;
            try
            {
                _ = controlador.GetPlantillaVentas("1", "15192");
            }
            catch (HttpResponseException ex)
            {
                excepcion = ex;
            }

            Assert.IsNotNull(excepcion);
            Assert.AreEqual(HttpStatusCode.Forbidden, excepcion.Response.StatusCode);
            Assert.AreEqual(ValidadorAccesoCliente.MENSAJE_OTRO_CLIENTE, excepcion.Response.Content.ReadAsAsync<HttpError>().Result.Message);
        }

        [TestMethod]
        public void GetPlantillaVentas_ClienteTiendaPideLaSuya_NoSeLeCierra()
        {
            AssertNoSeCierraLaPlantilla(ClienteTienda(), CLIENTE + "  ");
        }

        [TestMethod]
        public void GetPlantillaVentas_EmpleadoVendedorYSinToken_NoSeLesCierraLaDeNadie()
        {
            AssertNoSeCierraLaPlantilla(Empleado(), "15192");
            AssertNoSeCierraLaPlantilla(Vendedor(), "15192");
            AssertNoSeCierraLaPlantilla(Anonimo(), "15192");
        }

        /// <summary>
        /// Pasa la comprobación de NestoAPI#190 y sigue a la consulta de siempre: con un contexto falso puede fallar más adelante,
        /// pero nunca con el 403.
        /// </summary>
        private static void AssertNoSeCierraLaPlantilla(IPrincipal usuario, string cliente)
        {
            var controlador = new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), A.Fake<NVEntities>())
            {
                Request = new HttpRequestMessage(HttpMethod.Get, "https://api.nuevavision.es/api/PlantillaVentas"),
                User = usuario
            };
            controlador.Request.SetConfiguration(new HttpConfiguration());
            try
            {
                _ = controlador.GetPlantillaVentas("1", cliente);
            }
            catch (HttpResponseException ex) when (ex.Response.StatusCode == HttpStatusCode.Forbidden)
            {
                Assert.Fail("No debería cerrarse: " + ex.Response.Content.ReadAsStringAsync().Result);
            }
            catch (Exception)
            {
                // La consulta de siempre contra un contexto falso: no es lo que se prueba aquí.
            }
        }
    }
}
