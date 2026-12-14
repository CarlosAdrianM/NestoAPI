using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Rapports;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Results;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1610 (jefe de ventas; Carlos 04/12/26): al registrar un rapport nuevo, el contacto «de trabajo» del cliente. Calle
    /// (Vendedores.Estado 0) → contactos en estado 0; teléfono (Vendedores.Estado 9) → en estado 9; quien no es vendedor, nada.
    /// </summary>
    [TestClass]
    public class ContactoDeTrabajoTests
    {
        private const short CALLE = 0;
        private const short TELEFONO = 9;

        private static ContactoDeTrabajoDTO C(string contacto, short? estado, string nombre = null, string direccion = null)
            => new ContactoDeTrabajoDTO { Contacto = contacto, Estado = estado, Nombre = nombre ?? "Centro " + contacto, Direccion = direccion ?? "Calle " + contacto + ", Madrid", Vendedor = "DLO" };

        // El 39617 de la regresión: el rapport se empezó en el 1 (facturación, estado 7) y el de trabajo era el 0
        private static List<ContactoDeTrabajoDTO> Caso39617() => new List<ContactoDeTrabajoDTO>
        {
            C("0", 0, "CENTRO SOL", "Calle Mayor 1, Madrid"),
            C("1", 7, "CENTRO SOL FACTURACIÓN"),
        };

        // ---------- La regla ----------

        [TestMethod]
        public void Calle_UnSoloContactoDeTrabajo_DistintoDelActual_SePropone()
        {
            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "1", Caso39617());

            Assert.AreEqual(ReglaContactoDeTrabajo.PROPONER, r.Accion);
            Assert.AreEqual("0", r.Contactos.Single().Contacto);
            Assert.AreEqual((short)0, r.EstadoDeTrabajo);
            Assert.AreEqual("1", r.ContactoActual.Contacto);
            StringAssert.Contains(r.Mensaje, "Este rapport se va a registrar en el contacto 0 — CENTRO SOL, Calle Mayor 1, Madrid. ¿Es correcto?");
            StringAssert.Contains(r.Mensaje, "estado 0 (visita presencial)");
        }

        [TestMethod]
        public void Telefono_TrabajaConElEstado9()
        {
            var contactos = new List<ContactoDeTrabajoDTO> { C("0", 0), C("2", 9) };

            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("MJ", TELEFONO, "0", contactos);

            Assert.AreEqual(ReglaContactoDeTrabajo.PROPONER, r.Accion);
            Assert.AreEqual("2", r.Contactos.Single().Contacto);
            Assert.AreEqual((short)9, r.EstadoDeTrabajo);
            StringAssert.Contains(r.Mensaje, "estado 9 (visita telefónica)");
        }

        [DataTestMethod]
        [DataRow(null, (short)0, DisplayName = "Sin vendedor (Administración, Dirección…)")]
        [DataRow("", (short)0, DisplayName = "Vendedor vacío")]
        [DataRow("NV", (short)0, DisplayName = "El vendedor general")]
        [DataRow("PEL", (short)4, DisplayName = "Vendedor de peluquería")]
        [DataRow("MIN", (short)2, DisplayName = "Mini")]
        public void NoEsVendedorDeCalleNiDeTelefono_Nada(string vendedor, short estadoVendedor)
        {
            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir(vendedor, estadoVendedor, "1", Caso39617());

            Assert.AreEqual(ReglaContactoDeTrabajo.NADA, r.Accion);
            Assert.IsNull(r.Mensaje);
            Assert.AreEqual(0, r.Contactos.Count);
        }

        [TestMethod]
        public void VendedorQueNoEstaEnVendedores_Nada()
        {
            Assert.AreEqual(ReglaContactoDeTrabajo.NADA, ReglaContactoDeTrabajo.Decidir("XYZ", null, "1", Caso39617()).Accion);
        }

        [TestMethod]
        public void ElActualYaEsDeTrabajo_Nada_SinPreguntar()
        {
            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, " 0 ", Caso39617());

            Assert.AreEqual(ReglaContactoDeTrabajo.NADA, r.Accion);
            Assert.IsNull(r.Mensaje);
        }

        [TestMethod]
        public void ElActualEsUnoDeVarios_Nada()
        {
            var contactos = new List<ContactoDeTrabajoDTO> { C("0", 0), C("1", 7), C("2", 0) };

            Assert.AreEqual(ReglaContactoDeTrabajo.NADA, ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "2", contactos).Accion);
        }

        [TestMethod]
        public void Varios_SePregunta_EnOrdenDeContacto()
        {
            var contactos = new List<ContactoDeTrabajoDTO> { C("10", 0), C("1", 7), C("2", 0), C("0", 0) };

            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "1", contactos);

            Assert.AreEqual(ReglaContactoDeTrabajo.ELEGIR, r.Accion);
            CollectionAssert.AreEqual(new[] { "0", "2", "10" }, r.Contactos.Select(c => c.Contacto).ToArray());
            StringAssert.Contains(r.Mensaje, "Este cliente tiene 3 contactos en estado 0 (visita presencial)");
            StringAssert.Contains(r.Mensaje, "¿En cuál quiere registrar el rapport?");
        }

        [TestMethod]
        public void Ninguno_SeAvisa_YSePreguntaSiSeGuardaEnElActual()
        {
            var contactos = new List<ContactoDeTrabajoDTO> { C("0", 7), C("1", 5, "NUEVO") };

            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "1", contactos);

            Assert.AreEqual(ReglaContactoDeTrabajo.AVISAR, r.Accion);
            Assert.AreEqual(0, r.Contactos.Count);
            StringAssert.Contains(r.Mensaje, "Este cliente no tiene ningún contacto en estado 0 (visita presencial).");
            StringAssert.Contains(r.Mensaje, "¿Quiere registrar el rapport en el contacto 1 — NUEVO, Calle 1, Madrid (estado 5), desde el que ha empezado?");
        }

        [TestMethod]
        public void Anulados_NuncaSeOfrecen()
        {
            // Un estado negativo es una ficha anulada; tampoco cuenta como «ya es de trabajo»
            var contactos = new List<ContactoDeTrabajoDTO> { C("0", -1), C("1", 7), C("2", null) };

            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "1", contactos);

            Assert.AreEqual(ReglaContactoDeTrabajo.AVISAR, r.Accion);
            Assert.AreEqual(0, r.Contactos.Count);
        }

        [TestMethod]
        public void Anulado_EntreLosDeTrabajo_NoSeOfrece()
        {
            var contactos = new List<ContactoDeTrabajoDTO> { C("0", 0), C("1", 7), C("3", -1) };

            RespuestaContactoDeTrabajo r = ReglaContactoDeTrabajo.Decidir("DLO", CALLE, "1", contactos);

            Assert.AreEqual(ReglaContactoDeTrabajo.PROPONER, r.Accion);
            Assert.AreEqual("0", r.Contactos.Single().Contacto);
        }

        // ---------- El servicio: el usuario del token ----------

        private static UsuarioAccesoPedido Usuario(string vendedor, bool tienda = false)
            => new UsuarioAccesoPedido { Usuario = "dlopez", Vendedor = vendedor, EsClienteTienda = tienda };

        private static (ServicioContactoDeTrabajo servicio, List<string> lecturas) Servicio(UsuarioAccesoPedido usuario, short? estadoVendedor, List<ContactoDeTrabajoDTO> contactos)
        {
            var lecturas = new List<string>();
            var servicio = new ServicioContactoDeTrabajo(_ => Task.FromResult(usuario), (empresa, cliente, vendedor) =>
            {
                lecturas.Add($"{empresa}|{cliente}|{vendedor}");
                return Task.FromResult(new LecturaContactoDeTrabajo { EstadoVendedor = estadoVendedor, Contactos = contactos });
            });
            return (servicio, lecturas);
        }

        [TestMethod]
        public async Task Servicio_ConElVendedorDelToken_UnaLectura()
        {
            var (servicio, lecturas) = Servicio(Usuario("DLO"), CALLE, Caso39617());

            RespuestaContactoDeTrabajo r = await servicio.Calcular(null, "1", "39617", "1");

            Assert.AreEqual(ReglaContactoDeTrabajo.PROPONER, r.Accion);
            CollectionAssert.AreEqual(new[] { "1|39617|DLO" }, lecturas);
        }

        [DataTestMethod]
        [DataRow(null, false)]
        [DataRow("NV", false)]
        [DataRow("DLO", true)]
        public async Task Servicio_SinVendedor_OClienteDeLaTienda_NadaSinIrALaBD(string vendedor, bool tienda)
        {
            var (servicio, lecturas) = Servicio(Usuario(vendedor, tienda), CALLE, Caso39617());

            RespuestaContactoDeTrabajo r = await servicio.Calcular(null, "1", "39617", "1");

            Assert.AreEqual(ReglaContactoDeTrabajo.NADA, r.Accion);
            Assert.AreEqual(0, lecturas.Count);
        }

        [TestMethod]
        public async Task Servicio_ContactoQueNoExiste_Null()
        {
            var (servicio, _) = Servicio(Usuario("DLO"), CALLE, Caso39617());

            Assert.IsNull(await servicio.Calcular(null, "1", "39617", "9"));
        }

        [TestMethod]
        public async Task Servicio_ClienteQueNoExiste_Null()
        {
            var (servicio, _) = Servicio(Usuario("DLO"), null, new List<ContactoDeTrabajoDTO>());

            Assert.IsNull(await servicio.Calcular(null, "1", "99999", "0"));
        }

        // ---------- El controller ----------

        private static SeguimientosClientesController Controller(ServicioContactoDeTrabajo servicio)
            => new SeguimientosClientesController(A.Fake<IServicioCorreoElectronico>()) { ContactoDeTrabajo = servicio };

        [DataTestMethod]
        [DataRow(null, "39617", "1")]
        [DataRow("1", " ", "1")]
        [DataRow("1", "39617", null)]
        public async Task Controller_FaltaUnParametro_400(string empresa, string cliente, string contacto)
        {
            var (servicio, lecturas) = Servicio(Usuario("DLO"), CALLE, Caso39617());

            IHttpActionResult resultado = await Controller(servicio).GetContactoDeTrabajo(empresa, cliente, contacto);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(0, lecturas.Count);
        }

        [TestMethod]
        public async Task Controller_NoExiste_404_YLaRespuesta()
        {
            var (servicio, _) = Servicio(Usuario("DLO"), CALLE, Caso39617());
            SeguimientosClientesController controller = Controller(servicio);

            var noExiste = await controller.GetContactoDeTrabajo("1", "39617", "9") as NegotiatedContentResult<string>;
            var ok = await controller.GetContactoDeTrabajo("1 ", " 39617", " 1 ") as OkNegotiatedContentResult<RespuestaContactoDeTrabajo>;

            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
            Assert.AreEqual(ReglaContactoDeTrabajo.PROPONER, ok.Content.Accion);
            Assert.AreEqual("0", ok.Content.Contactos.Single().Contacto);
        }

        [TestMethod]
        public void Controller_ConToken_YSuRuta()
        {
            MethodInfo get = typeof(SeguimientosClientesController).GetMethod(nameof(SeguimientosClientesController.GetContactoDeTrabajo));
            Assert.IsNotNull(get.GetCustomAttribute<AuthorizeAttribute>());
            Assert.AreEqual("api/SeguimientosClientes/ContactoDeTrabajo", get.GetCustomAttribute<RouteAttribute>().Template);
        }

        [TestMethod]
        public void Enrutado_LaRutaNuevaVaASuAccion_YLasDeSiempreNoCambian()
        {
            var config = new HttpConfiguration();
            config.MapHttpAttributeRoutes();
            config.Routes.MapHttpRoute("DefaultApi", "api/{controller}/{id}", new { id = RouteParameter.Optional });
            config.EnsureInitialized();

            Assert.AreEqual("GetContactoDeTrabajo", Accion(config, "/ContactoDeTrabajo?empresa=1&cliente=39617&contacto=1").ActionName);
            Assert.AreEqual("GetSeguimientosClientes", Accion(config, "?empresa=1&cliente=39617&contacto=1").ActionName);
        }

        private static HttpActionDescriptor Accion(HttpConfiguration config, string consulta)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/SeguimientosClientes" + consulta);
            IHttpRouteData routeData = config.Routes.GetRouteData(request);
            request.SetConfiguration(config);
            request.SetRouteData(routeData);
            HttpControllerDescriptor descriptor = config.Services.GetHttpControllerSelector().SelectController(request);
            var contexto = new HttpControllerContext(config, routeData, request) { ControllerDescriptor = descriptor };
            return config.Services.GetActionSelector().SelectAction(contexto);
        }
    }
}
