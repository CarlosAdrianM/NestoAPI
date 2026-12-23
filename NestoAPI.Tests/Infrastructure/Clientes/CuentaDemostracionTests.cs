using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.Clientes.Demostracion;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Cuenta de demostración de la app de clientes para la revisión de Apple (15/12/26). Correo y código de PRUEBA (los de verdad están en
    /// secretos.config y no salen en ningún sitio del repositorio).
    /// </summary>
    [TestClass]
    public class CuentaDemostracionTests
    {
        internal const string CORREO = "revision@ejemplo.test";
        internal const string CODIGO = "246810";
        internal const string CLIENTE = "99999";

        internal static void Encender(bool interruptor = true, string correo = CORREO, string codigo = CODIGO)
        {
            CuentaDemostracion.InterruptorSustituto = () => interruptor;
            CuentaDemostracion.ConfiguracionSustituta = clave =>
                clave == CuentaDemostracion.CLAVE_CORREO ? correo : clave == CuentaDemostracion.CLAVE_CODIGO ? codigo : null;
        }

        internal static void Restaurar()
        {
            CuentaDemostracion.InterruptorSustituto = null;
            CuentaDemostracion.ConfiguracionSustituta = null;
            EjemplosCuentaDemostracion.ProductosSustitutos = null;
        }

        [TestCleanup]
        public void Limpiar() => Restaurar();

        // ----- Interruptor y configuración -----

        [TestMethod]
        public void Interruptor_SoloUnoEnciende_SinFilaApagado()
        {
            Assert.IsTrue(CuentaDemostracion.InterpretarInterruptor("1"));
            Assert.IsTrue(CuentaDemostracion.InterpretarInterruptor(" 1 "));
            foreach (string valor in new[] { null, "", "0", "2", "true", "Encendido" })
            {
                Assert.IsFalse(CuentaDemostracion.InterpretarInterruptor(valor), valor ?? "(sin fila)");
            }
        }

        [TestMethod]
        public void Codigo_SoloSeisCifras()
        {
            Assert.IsTrue(CuentaDemostracion.CodigoValido("012345"));
            foreach (string malo in new[] { null, "", "12345", "1234567", "12a456", " 12345" })
            {
                Assert.IsFalse(CuentaDemostracion.CodigoValido(malo), malo ?? "(null)");
            }
        }

        [TestMethod]
        public void Activa_FaltaCorreoOCodigoOInterruptor_Apagada()
        {
            Encender();
            Assert.IsTrue(CuentaDemostracion.Activa());
            Assert.IsTrue(CuentaDemostracion.EsCorreoActivo(" REVISION@ejemplo.test "));
            Assert.IsFalse(CuentaDemostracion.EsCorreoActivo("otra@ejemplo.test"));

            Encender(interruptor: false);
            Assert.IsFalse(CuentaDemostracion.Activa());
            Assert.IsFalse(CuentaDemostracion.EsCorreoActivo(CORREO));

            Encender(correo: null);
            Assert.IsFalse(CuentaDemostracion.Activa());

            Encender(codigo: "12345");
            Assert.IsFalse(CuentaDemostracion.Activa());
            Assert.IsNull(CuentaDemostracion.CodigoFijo());
        }

        [TestMethod]
        public void SinSustitutos_SinConfiguracion_Apagada()
        {
            Restaurar();
            Assert.IsFalse(CuentaDemostracion.Activa(), "sin las claves en la configuración de los tests, apagada sin leer el interruptor");
        }

        // ----- La lista cerrada -----

        private static readonly string[] LISTA_ESPERADA =
        {
            "Clientes.GetClientePorEmailNif", "PersonasContactoCliente.GetPersonasDelCentro", "PreferenciasCorreo.GetPreferenciasCorreo",
            "PreferenciasNotificaciones.GetPreferenciasNotificaciones", "Club.GetMiClub", "Club.GetMateriales", "Club.GetDescargarMaterial", "Club.GetMiniaturaMaterial", "Productos.GetProducto", "Videos.GetVideos",
            "Videos.GetVideoById", "Videos.Buscar", "Videos.GetVideosPorProducto", "OfertasCliente.GetOfertas", "OfertasCliente.GetTodas",
            "Ganavisiones.GetGruposBonificables", "Ganavisiones.GetProductosBonificables", "Eventos.GetEventos", "Eventos.GetInscripcionesCliente",
            "Cupones.GetCuponesCliente", "ChequesRegalo.GetChequeCliente", "PlazosPago.GetCondicionesPago", "Tarjetas.GetCapacidades",
            "Tarjetas.GetTarjetas", "PedidosCliente.PostPortesCliente", "PedidosCliente.PostGanavisionesCliente",
            "PedidosCliente.GetDireccionesCliente", "PedidosCliente.GetTiendasRecogida", "PedidosCliente.GetAplazameDisponible",
            "PedidosVenta.CalcularPortes", "PedidosCliente.PostPedidoCliente", "PedidosCliente.PostPagoCarrito", "PedidosCliente.PostCarritoAplazame",
            "PedidosCliente.GetCobroAplazame", "Tarjetas.PostAltaTarjeta", "Pagos.IniciarPago", "Eventos.PostPagoInscripcion",
            "PedidosCliente.GetPedidosCliente", "PedidosCliente.GetHabitualesCliente", "PagoAPlazos.GetParaElCliente",
            "ExtractosCliente.GetExtractosCliente", "ExtractosCliente.GetModelo347Pdf", "Facturas.GetFactura", "PlantillaVentas.GetPlantillaVentas",
            "Notificaciones.ObtenerBuzon", "Notificaciones.ContarNoLeidas", "Notificaciones.RegistrarDispositivo",
            "Notificaciones.DesregistrarDispositivo", "Notificaciones.DesregistrarMiDispositivo", "Notificaciones.MarcarLeida",
            "Notificaciones.MarcarTodasLeidas", "Notificaciones.EliminarDelBuzon", "OfertasCliente.PostEventos"
        };

        /// <summary>Todas las acciones de la API: controlador (sin «Controller») + nombre de la acción.</summary>
        internal static List<(string Controlador, string Accion, MethodInfo Metodo)> TodasLasAcciones()
        {
            return typeof(PedidosClienteController).Assembly.GetTypes()
                    .Where(t => typeof(ApiController).IsAssignableFrom(t) && !t.IsAbstract && t.Name.EndsWith("Controller"))
                    .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .Where(m => !m.IsSpecialName && typeof(ApiController).IsAssignableFrom(m.DeclaringType) && m.DeclaringType != typeof(ApiController)
                            && m.GetCustomAttribute<NonActionAttribute>() == null)
                        .Select(m => (t.Name.Substring(0, t.Name.Length - "Controller".Length), m.GetCustomAttribute<ActionNameAttribute>()?.Name ?? m.Name, m)))
                    .ToList();
        }

        [TestMethod]
        public void ListaCerrada_EsLaQueEs_YCadaEntradaExiste()
        {
            CollectionAssert.AreEquivalent(LISTA_ESPERADA, ReglaCuentaDemostracion.ACCIONES.Keys.ToArray(),
                "La lista de lo que puede hacer la cuenta de demostración ha cambiado: revisa que lo nuevo no escribe, no cobra y no lee otro cliente, y ponlo aquí.");
            HashSet<string> existentes = new HashSet<string>(TodasLasAcciones().Select(a => a.Controlador + "." + a.Accion), StringComparer.OrdinalIgnoreCase);
            foreach (string accion in LISTA_ESPERADA)
            {
                Assert.IsTrue(existentes.Contains(accion), accion + " no es una acción de la API");
            }
        }

        [TestMethod]
        public void CualquierOtraAccion_IncluidasLasNuevas_NaceCerrada()
        {
            int cerradas = 0;
            foreach ((string controlador, string accion, MethodInfo _) in TodasLasAcciones())
            {
                DecisionCuentaDemostracion decision = ReglaCuentaDemostracion.Decidir(controlador, accion, "GET");
                bool enLaLista = LISTA_ESPERADA.Contains(controlador + "." + accion, StringComparer.OrdinalIgnoreCase)
                    || controlador == "Auth" || controlador == "Errores";
                if (!enLaLista)
                {
                    Assert.AreEqual(TipoDecisionDemostracion.Cerrado, decision.Tipo, controlador + "." + accion);
                    Assert.AreEqual(CuentaDemostracion.MENSAJE_NO_SE_GUARDA, decision.Mensaje);
                    cerradas++;
                }
            }
            Assert.IsTrue(cerradas > 1000, "se esperaban todas las demás acciones de la API cerradas: " + cerradas);
            Assert.AreEqual(TipoDecisionDemostracion.Cerrado, ReglaCuentaDemostracion.Decidir("EndpointQueAunNoExiste", "GetAlgo", "GET").Tipo);
            Assert.AreEqual(TipoDecisionDemostracion.Cerrado, ReglaCuentaDemostracion.Decidir("PedidosCliente", "GetAlgoNuevo", "GET").Tipo);
            Assert.AreEqual(TipoDecisionDemostracion.Cerrado, ReglaCuentaDemostracion.Decidir(null, null, "GET").Tipo);
        }

        [TestMethod]
        public void Cobros_NoSeCobra()
        {
            foreach (string accion in new[] { "PedidosCliente.PostPagoCarrito", "PedidosCliente.PostCarritoAplazame", "Tarjetas.PostAltaTarjeta", "Pagos.IniciarPago" })
            {
                string[] partes = accion.Split('.');
                DecisionCuentaDemostracion decision = ReglaCuentaDemostracion.Decidir(partes[0], partes[1], "POST");
                Assert.AreEqual(TipoDecisionDemostracion.Cerrado, decision.Tipo, accion);
                Assert.AreEqual(CuentaDemostracion.MENSAJE_NO_SE_COBRA, decision.Mensaje, accion);
            }
        }

        [TestMethod]
        public void Real_OtroCliente_403_ElSuyo_Pasa()
        {
            DecisionCuentaDemostracion decision = ReglaCuentaDemostracion.Decidir("Cupones", "GetCuponesCliente", "GET");
            Assert.AreEqual(CuentaDemostracion.MENSAJE_OTRO_CLIENTE, ReglaCuentaDemostracion.ComprobarReal(decision, CLIENTE, "15191", null, _ => false));
            Assert.IsNull(ReglaCuentaDemostracion.ComprobarReal(decision, CLIENTE, " 99999 ", null, _ => false));
            Assert.IsNull(ReglaCuentaDemostracion.ComprobarReal(decision, CLIENTE, null, null, _ => false));

            DecisionCuentaDemostracion login = ReglaCuentaDemostracion.Decidir("Clientes", "GetClientePorEmailNif", "GET");
            Assert.AreEqual(CuentaDemostracion.MENSAJE_OTRO_CLIENTE, ReglaCuentaDemostracion.ComprobarReal(login, CLIENTE, null, "otra@x.es", e => e == CORREO));
            Assert.IsNull(ReglaCuentaDemostracion.ComprobarReal(login, CLIENTE, null, CORREO, e => e == CORREO));
        }

        [TestMethod]
        public void PideCobro()
        {
            Assert.IsFalse(ReglaCuentaDemostracion.PideCobro(new PedidoClienteRequest { FormaPago = "TRN" }, seCobraEnElMomento: false),
                "PagarConTarjeta viene a true por defecto: no cuenta solo");
            Assert.IsTrue(ReglaCuentaDemostracion.PideCobro(new PedidoClienteRequest(), seCobraEnElMomento: true));
            Assert.IsTrue(ReglaCuentaDemostracion.PideCobro(new PedidoClienteRequest { PagarConTarjetaGuardada = true }, false));
            Assert.IsTrue(ReglaCuentaDemostracion.PideCobro(new PedidoClienteRequest { IdPagoCarrito = 3 }, false));
        }

        // ----- El filtro global -----

        private static HttpActionContext Contexto(string metodoHttp, Type controlador, string metodo, string url, bool marca, string cliente = CLIENTE,
            IDictionary<string, object> ruta = null)
        {
            HttpConfiguration config = new HttpConfiguration();
            HttpRequestMessage peticion = new HttpRequestMessage(new HttpMethod(metodoHttp), url);
            peticion.SetConfiguration(config);
            List<Claim> claims = new List<Claim> { new Claim("cliente", cliente), new Claim(ClaimTypes.Email, CORREO) };
            if (marca)
            {
                claims.Add(CuentaDemostracion.Marca());
            }
            HttpControllerDescriptor descriptor = new HttpControllerDescriptor(config, controlador.Name.Replace("Controller", ""), controlador);
            MethodInfo info = controlador.GetMethods().First(m => m.Name == metodo);
            HttpRouteValueDictionary valores = new HttpRouteValueDictionary();
            foreach (KeyValuePair<string, object> par in ruta ?? new Dictionary<string, object>())
            {
                valores.Add(par.Key, par.Value);
            }
            HttpRouteData datosRuta = new HttpRouteData(new HttpRoute(), valores);
            HttpControllerContext contextoControlador = new HttpControllerContext
            {
                Configuration = config,
                Request = peticion,
                ControllerDescriptor = descriptor,
                RequestContext = new HttpRequestContext { Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "JWT")), RouteData = datosRuta }
            };
            return new HttpActionContext(contextoControlador, new ReflectedHttpActionDescriptor(descriptor, info));
        }

        private static async Task<string> Texto(HttpResponseMessage respuesta) => respuesta?.Content == null ? null : await respuesta.Content.ReadAsStringAsync();

        [TestMethod]
        public void Filtro_TokenSinMarca_NoCambiaNada()
        {
            Encender();
            HttpActionContext contexto = Contexto("POST", typeof(CuponesController), "PostCupon", "http://x/api/Cupones", marca: false);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.IsNull(contexto.Response);
        }

        [TestMethod]
        public async Task Filtro_EscrituraFueraDeLaLista_403DeTu()
        {
            Encender();
            HttpActionContext contexto = Contexto("POST", typeof(CuponesController), "PostCupon", "http://x/api/Cupones", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.AreEqual(HttpStatusCode.Forbidden, contexto.Response.StatusCode);
            StringAssert.Contains(await Texto(contexto.Response), "Estás en la cuenta de demostración: esto no se guarda.");
        }

        [TestMethod]
        public void Filtro_GetFueraDeLaLista_TambienCerrado()
        {
            Encender();
            HttpActionContext contexto = Contexto("GET", typeof(FacturasController), "EnviarFacturasDia", "http://x/api/Facturas/EnviarFacturasDia", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.AreEqual(HttpStatusCode.Forbidden, contexto.Response.StatusCode);
        }

        [TestMethod]
        public void Filtro_CuentaApagada_TokenConMarca_401()
        {
            Encender(interruptor: false);
            HttpActionContext contexto = Contexto("GET", typeof(VideosController), "GetVideos", "http://x/api/Videos", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.AreEqual(HttpStatusCode.Unauthorized, contexto.Response.StatusCode);
        }

        [TestMethod]
        public void Filtro_LecturaReal_Pasa_OtroClienteNo()
        {
            Encender();
            HttpActionContext suyo = Contexto("GET", typeof(CuponesController), "GetCuponesCliente", "http://x/api/Clientes/1/99999/Cupones", marca: true,
                ruta: new Dictionary<string, object> { ["empresa"] = "1", ["cliente"] = CLIENTE });
            new FiltroCuentaDemostracion().OnAuthorization(suyo);
            Assert.IsNull(suyo.Response, "lo suyo se lee de verdad");

            HttpActionContext otro = Contexto("GET", typeof(CuponesController), "GetCuponesCliente", "http://x/api/Clientes/1/15191/Cupones", marca: true,
                ruta: new Dictionary<string, object> { ["empresa"] = "1", ["cliente"] = "15191" });
            Assert.AreEqual("15191", new ContextoEjemploDemostracion(otro, DateTime.Now).Parametro("cliente"), "el cliente de la ruta");
            new FiltroCuentaDemostracion().OnAuthorization(otro);
            Assert.AreEqual(HttpStatusCode.Forbidden, otro.Response.StatusCode);

            HttpActionContext porConsulta = Contexto("GET", typeof(ProductosController), "GetProducto",
                "http://x/api/Productos?empresa=1&id=17404&cliente=15191&contacto=0&cantidad=1", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(porConsulta);
            Assert.AreEqual(HttpStatusCode.Forbidden, porConsulta.Response.StatusCode);

            HttpActionContext loginDeOtro = Contexto("GET", typeof(ClientesController), "GetClientePorEmailNif",
                "http://x/api/Clientes/GetClientePorEmailNif?email=otra@x.es&nif=B1", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(loginDeOtro);
            Assert.AreEqual(HttpStatusCode.Forbidden, loginDeOtro.Response.StatusCode);
        }

        [TestMethod]
        public async Task Filtro_Ejemplo_ContestaSinEjecutar_TresEstados()
        {
            Encender();
            EjemplosCuentaDemostracion.ProductosSustitutos = Productos;
            HttpActionContext contexto = Contexto("GET", typeof(PedidosClienteController), "GetPedidosCliente", "http://x/api/Pedidos/Cliente", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.AreEqual(HttpStatusCode.OK, contexto.Response.StatusCode);
            JArray pedidos = JArray.Parse(await Texto(contexto.Response));
            Assert.AreEqual(3, pedidos.Count);
        }

        [TestMethod]
        public async Task Filtro_Simulado_200SinEscribir()
        {
            Encender();
            HttpActionContext contexto = Contexto("POST", typeof(NotificacionesController), "RegistrarDispositivo", "http://x/api/Notificaciones/Dispositivos", marca: true);
            new FiltroCuentaDemostracion().OnAuthorization(contexto);
            Assert.AreEqual(HttpStatusCode.OK, contexto.Response.StatusCode);
            StringAssert.Contains(await Texto(contexto.Response), "Demostracion");
        }

        [TestMethod]
        public void Filtro_EstaRegistradoEnWebApiConfig()
        {
            HttpConfiguration config = new HttpConfiguration();
            WebApiConfig.Register(config);
            Assert.IsTrue(config.Filters.Any(f => f.Instance is FiltroCuentaDemostracion));
        }

        // ----- Ejemplos -----

        internal static IList<ProductoEjemploDemostracion> Productos() => Enumerable.Range(1, 6).Select(i => new ProductoEjemploDemostracion
        {
            Producto = "1700" + i,
            Nombre = "Producto real " + i,
            Familia = "Fam",
            Subgrupo = "COS",
            Grupo = "COS",
            Iva = "G21",
            Precio = 10m * i
        }).ToList();

        private static ContextoEjemploDemostracion Ejemplo(DateTime ahora, Dictionary<string, string> parametros = null)
            => new ContextoEjemploDemostracion(ahora, n => parametros != null && parametros.TryGetValue(n, out string v) ? v : null);

        [TestMethod]
        public void Pedidos_EntregadoEnviadoYEnPreparacion_ConFechasDeHoy()
        {
            EjemplosCuentaDemostracion.ProductosSustitutos = Productos;
            DateTime hoy = new DateTime(2026, 12, 15, 10, 0, 0);
            List<PedidoClienteResumenDTO> pedidos = (List<PedidoClienteResumenDTO>)EjemplosCuentaDemostracion.Pedidos(Ejemplo(hoy));
            CollectionAssert.AreEquivalent(new[] { EstadoPedidoCliente.Entregado, EstadoPedidoCliente.Enviado, EstadoPedidoCliente.EnPreparacion },
                pedidos.Select(p => p.Estado).ToArray());
            Assert.AreEqual(hoy.Date, pedidos.Single(p => p.Estado == EstadoPedidoCliente.EnPreparacion).Fecha);
            Assert.IsTrue(pedidos.All(p => p.Lineas.Any() && p.Total > 0 && !string.IsNullOrEmpty(p.EstadoTexto)));
            Assert.IsTrue(pedidos.SelectMany(p => p.Lineas).All(l => l.Producto.StartsWith("1700")), "productos del catálogo");
        }

        [TestMethod]
        public void Extracto_Pendiente_Facturas_Pagos()
        {
            EjemplosCuentaDemostracion.ProductosSustitutos = Productos;
            DateTime hoy = new DateTime(2026, 12, 15);
            List<ExtractoClienteDTO> pendiente = (List<ExtractoClienteDTO>)EjemplosCuentaDemostracion.Extracto(Ejemplo(hoy));
            Assert.AreEqual(1, pendiente.Count);
            Assert.AreEqual(EjemplosCuentaDemostracion.FACTURA_ENVIADO, pendiente[0].documento);

            Dictionary<string, string> facturas = new Dictionary<string, string> { ["tipoApunte"] = "1", ["fechaDesde"] = "2026-08-15", ["fechaHasta"] = "2026-12-15" };
            List<ExtractoClienteDTO> lista = (List<ExtractoClienteDTO>)EjemplosCuentaDemostracion.Extracto(Ejemplo(hoy, facturas));
            Assert.AreEqual(2, lista.Count);
            Assert.IsTrue(lista.All(m => m.documento != null && m.concepto != null));

            Dictionary<string, string> pagos = new Dictionary<string, string> { ["tipoApunte"] = "3", ["fechaDesde"] = "2026-08-15", ["fechaHasta"] = "2026-12-15" };
            Assert.AreEqual(1, ((List<ExtractoClienteDTO>)EjemplosCuentaDemostracion.Extracto(Ejemplo(hoy, pagos))).Count);
        }

        [TestMethod]
        public void FacturaPdf_LaDeEjemploSinValor_OtraNo()
        {
            EjemplosCuentaDemostracion.ProductosSustitutos = Productos;
            DateTime hoy = new DateTime(2026, 12, 15);
            HttpResponseMessage pdf = (HttpResponseMessage)EjemplosCuentaDemostracion.FacturaPdf(Ejemplo(hoy,
                new Dictionary<string, string> { ["numeroFactura"] = EjemplosCuentaDemostracion.FACTURA_ENTREGADO }));
            Assert.AreEqual("application/pdf", pdf.Content.Headers.ContentType.MediaType);
            byte[] bytes = pdf.Content.ReadAsByteArrayAsync().Result;
            Assert.AreEqual("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            StringAssert.Contains(System.Text.Encoding.GetEncoding("ISO-8859-1").GetString(bytes), "SIN VALOR", "el título del PDF lo lleva");

            RespuestaDemostracionException ex = Assert.ThrowsException<RespuestaDemostracionException>(() => EjemplosCuentaDemostracion.FacturaPdf(
                Ejemplo(hoy, new Dictionary<string, string> { ["numeroFactura"] = "NV26/000123" })));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.Estado);
        }

        // ----- Pedido -----

        [TestMethod]
        public void Pedido_RespuestaDeSiempre_NumeroDeEjemplo_SinPago_YLoDice()
        {
            PedidoVentaDTO pedido = new PedidoVentaDTO { empresa = "1", cliente = CLIENTE, contacto = "0" };
            PedidoClienteResponse respuesta = PedidosClienteController.ConstruirRespuestaDemostracion(
                new PedidoClienteRequest { PagarConTarjetaGuardada = true, TarjetaId = 1 }, pedido, "TAR", "CONTADO", sinPrecios: false);
            Assert.AreEqual(EjemplosCuentaDemostracion.NUMERO_PEDIDO_EJEMPLO, respuesta.Numero);
            Assert.IsFalse(respuesta.RequierePago);
            Assert.IsTrue(respuesta.Avisos.Contains(CuentaDemostracion.MENSAJE_NO_SE_COBRA));
            Assert.IsTrue(respuesta.Avisos.Contains(EjemplosCuentaDemostracion.AVISO_PEDIDO_NO_GUARDADO));
        }

        /// <summary>
        /// Trinquete sobre el código: en PostPedidoCliente el corte de la demostración está ANTES de cobrar (ReservarCobroCarrito, la pasarela)
        /// y de PostPedidoVenta (grabar, correo, cupón y cheque), y después de preparar y validar.
        /// </summary>
        [TestMethod]
        public void Pedido_ElCorteEstaAntesDeCobrarYDeGrabar()
        {
            string ruta = Path.Combine(RaizRepositorio(), "NestoAPI", "Controllers", "PedidosClienteController.cs");
            string codigo = File.ReadAllText(ruta);
            int inicio = codigo.IndexOf("public async Task<IHttpActionResult> PostPedidoCliente(", StringComparison.Ordinal);
            int fin = codigo.IndexOf("return Ok(respuesta);", inicio, StringComparison.Ordinal);
            string metodo = codigo.Substring(inicio, fin - inicio);
            int corte = metodo.IndexOf("CuentaDemostracion.EsTokenDemostracion(User)", StringComparison.Ordinal);
            Assert.IsTrue(corte > 0, "falta el corte de la cuenta de demostración");
            Assert.IsTrue(corte > metodo.IndexOf("PrepararPedido(", StringComparison.Ordinal), "se prepara y valida antes");
            foreach (string despues in new[] { "TarjetaGuardadaDe(", "ReservarCobroCarrito(", "CrearControllerPedidos()", "PostPedidoVenta(", "ArrancarPago(",
                "AplicarCobroDelCarrito(", "CorreoConfirmacionPedidoCliente.Encolar(", "RegistroOrigenPushPedido.Registrar(" })
            {
                Assert.IsTrue(metodo.IndexOf(despues, StringComparison.Ordinal) > corte, despues + " tiene que ir después del corte");
            }
        }

        internal static string RaizRepositorio()
        {
            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NestoAPI.sln")))
            {
                dir = dir.Parent;
            }
            Assert.IsNotNull(dir, "no se encuentra la raíz del repositorio");
            return dir.FullName;
        }
    }

    /// <summary>Cuenta de demostración: el inicio de sesión (AuthController) con el correo y el código fijo de PRUEBA.</summary>
    [TestClass]
    public class AuthControllerCuentaDemostracionTests
    {
        private const string SECRETO = "Y2xhdmVfZGVfcHJ1ZWJhX3BhcmFfbG9zX3Rlc3RzXzEyMzQ1Njc4OTA";
        private IGestorClientes gestor;
        private IServicioCorreoElectronico correo;
        private IServicioAccesoApp acceso;
        private List<MailMessage> enviados;

        [TestInitialize]
        public void Inicializar()
        {
            ConfigurationManager.AppSettings["as:AudienceSecret"] = SECRETO;
            ConfigurationManager.AppSettings["JwtIssuer"] = "carlos";
            ConfigurationManager.AppSettings["as:AudienceId"] = "12345678nuevavision0123456789012";
            LimitesAccesoApp.ReiniciarTodos();
            gestor = A.Fake<IGestorClientes>();
            correo = A.Fake<IServicioCorreoElectronico>();
            acceso = A.Fake<IServicioAccesoApp>();
            enviados = new List<MailMessage>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviados.Add(m)).Returns(true);
            A.CallTo(() => gestor.BuscarClientePorEmailNif(CuentaDemostracionTests.CORREO, "B00000000"))
                .Returns(new ClienteDTO { cliente = CuentaDemostracionTests.CLIENTE });
        }

        [TestCleanup]
        public void Limpiar()
        {
            LimitesAccesoApp.ReiniciarTodos();
            CuentaDemostracionTests.Restaurar();
        }

        private AuthController Controlador(string token = null)
        {
            HttpRequestMessage peticion = new HttpRequestMessage();
            if (token != null)
            {
                peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            return new AuthController(gestor, correo)
            {
                Request = peticion,
                Configuration = new HttpConfiguration(),
                ServicioAccesoApp = acceso,
                IpCliente = () => "1.2.3.4",
                ComprasRecientesAsync = _ => Task.FromResult(false),
                NivelPreciosAsync = (c, e) => Task.FromResult(PoliticaPreciosOcultos.NivelPrecios.Completo)
            };
        }

        private static async Task<(HttpStatusCode estado, JObject cuerpo)> Ejecutar(IHttpActionResult resultado)
        {
            HttpResponseMessage respuesta = await resultado.ExecuteAsync(CancellationToken.None);
            string texto = respuesta.Content == null ? null : await respuesta.Content.ReadAsStringAsync();
            return (respuesta.StatusCode, string.IsNullOrEmpty(texto) || !texto.StartsWith("{") ? null : JObject.Parse(texto));
        }

        private async Task<string> Entrar(string codigo, Action alConsultarCompras = null)
        {
            var (estado, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(
                new ClientValidationRequest { Email = CuentaDemostracionTests.CORREO, NIF = "B00000000" }));
            Assert.AreEqual(HttpStatusCode.OK, estado);
            AuthController validar = Controlador();
            validar.ComprasRecientesAsync = _ => { alConsultarCompras?.Invoke(); return Task.FromResult(false); };
            var (estadoV, cuerpoV) = await Ejecutar(await validar.ValidateCodeAsync(new CodigoValidacionModel
            {
                Email = CuentaDemostracionTests.CORREO, Token = (string)cuerpo["tokenForValidation"], Codigo = codigo
            }));
            return estadoV == HttpStatusCode.OK ? (string)cuerpoV["token"] : null;
        }

        [TestMethod]
        public async Task Encendida_SinCorreo_ElCodigoFijoEntra_YElTokenLlevaLaMarca()
        {
            CuentaDemostracionTests.Encender();

            string token = await Entrar(CuentaDemostracionTests.CODIGO);

            Assert.AreEqual(0, enviados.Count, "a la cuenta de demostración no se le manda ningún correo");
            Assert.IsNotNull(token);
            JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            Assert.AreEqual("1", jwt.Claims.Single(c => c.Type == CuentaDemostracion.CLAIM).Value);
        }

        [TestMethod]
        public async Task Encendida_OtroCodigo_NoEntra()
        {
            CuentaDemostracionTests.Encender();
            Assert.IsNull(await Entrar("135791"));
        }

        [TestMethod]
        public async Task Apagada_ComoCualquierOtro_CorreoConCodigo_YSinMarca()
        {
            CuentaDemostracionTests.Encender(interruptor: false);

            var (estado, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(
                new ClientValidationRequest { Email = CuentaDemostracionTests.CORREO, NIF = "B00000000" }));

            Assert.AreEqual(HttpStatusCode.OK, estado);
            string codigo = enviados.Single().Subject.Substring(0, 6);
            var (_, cuerpoV) = await Ejecutar(await Controlador().ValidateCodeAsync(new CodigoValidacionModel
            {
                Email = CuentaDemostracionTests.CORREO, Token = (string)cuerpo["tokenForValidation"], Codigo = codigo
            }));
            JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken((string)cuerpoV["token"]);
            Assert.IsFalse(jwt.Claims.Any(c => c.Type == CuentaDemostracion.CLAIM));
        }

        [TestMethod]
        public async Task CodigoMalConfigurado_ComoApagada()
        {
            CuentaDemostracionTests.Encender(codigo: "12345");
            var (estado, _) = await Ejecutar(await Controlador().RequestCodeAsync(
                new ClientValidationRequest { Email = CuentaDemostracionTests.CORREO, NIF = "B00000000" }));
            Assert.AreEqual(HttpStatusCode.OK, estado);
            Assert.AreEqual(1, enviados.Count);
        }

        [TestMethod]
        public async Task Pase_DelCorreoDeDemostracion_NoValido()
        {
            CuentaDemostracionTests.Encender();
            A.CallTo(() => acceso.CanjearPase("abc", "1.2.3.4")).Returns(new ResultadoCanjePase
            {
                Estado = EstadoPase.Valido, Email = CuentaDemostracionTests.CORREO, Nif = "B00000000", Cliente = CuentaDemostracionTests.CLIENTE
            });

            var (estado, _) = await Ejecutar(await Controlador().CanjearPaseAsync(new PaseAccesoRequest { Pase = "abc" }));

            Assert.AreEqual(HttpStatusCode.Unauthorized, estado);
        }

        [TestMethod]
        public async Task AyudaAcceso_DelCorreoDeDemostracion_NoAvisaANadie()
        {
            CuentaDemostracionTests.Encender();

            var (estado, _) = await Ejecutar(await Controlador().AyudaAccesoAsync(new SolicitudAyudaAccesoApp { Email = CuentaDemostracionTests.CORREO }));

            Assert.AreEqual(HttpStatusCode.OK, estado);
            A.CallTo(() => acceso.AyudaAcceso(A<SolicitudAyudaAccesoApp>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Refresco_ConMarca_Encendida_LaConserva_Apagada_401()
        {
            CuentaDemostracionTests.Encender();
            string token = await Entrar(CuentaDemostracionTests.CODIGO);

            IHttpActionResult renovado = await Controlador(token).RefreshToken();
            object contenido = renovado.GetType().GetProperty("Content")?.GetValue(renovado);
            Assert.IsNotNull(contenido, renovado.GetType().Name);
            string nuevo = (string)contenido.GetType().GetProperty("token").GetValue(contenido);
            Assert.IsTrue(new JwtSecurityTokenHandler().ReadJwtToken(nuevo).Claims.Any(c => c.Type == CuentaDemostracion.CLAIM));

            CuentaDemostracionTests.Encender(interruptor: false);
            Assert.IsInstanceOfType(await Controlador(token).RefreshToken(), typeof(System.Web.Http.Results.UnauthorizedResult));
        }

        [TestMethod]
        public async Task ConMarca_LlevaComprasRecientes_SinConsultarlas_YOtroClienteSinComprasNo()
        {
            CuentaDemostracionTests.Encender();
            int consultas = 0;
            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678")).Returns(new ClienteDTO { cliente = "15191" });

            string demo = await Entrar(CuentaDemostracionTests.CODIGO, () => consultas++);
            JwtSecurityToken jwtDemo = new JwtSecurityTokenHandler().ReadJwtToken(demo);
            Assert.AreEqual("true", jwtDemo.Claims.Single(c => c.Type == "HasRecentPurchases").Value, "el revisor ve los vídeos reales");
            Assert.AreEqual(0, consultas, "a la cuenta de demostración no se le consultan las compras");

            var (_, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = "ana@peluqueria.es", NIF = "B12345678" }));
            string codigo = enviados.Single().Subject.Substring(0, 6);
            AuthController otro = Controlador();
            otro.ComprasRecientesAsync = _ => { consultas++; return Task.FromResult(false); };
            var (_, cuerpoV) = await Ejecutar(await otro.ValidateCodeAsync(new CodigoValidacionModel
            {
                Email = "ana@peluqueria.es", Token = (string)cuerpo["tokenForValidation"], Codigo = codigo
            }));
            JwtSecurityToken jwtOtro = new JwtSecurityTokenHandler().ReadJwtToken((string)cuerpoV["token"]);
            Assert.IsFalse(jwtOtro.Claims.Any(c => c.Type == "HasRecentPurchases"), "otro cliente sin compras sigue sin él");
            Assert.IsFalse(jwtOtro.Claims.Any(c => c.Type == CuentaDemostracion.CLAIM));
            Assert.AreEqual(1, consultas);
        }
    }

    /// <summary>
    /// Cuenta de demostración: el filtro con un HttpServer en memoria y rutas por atributo (MS_SubRoutes), como en producción. Controladores de
    /// prueba con los MISMOS nombres de controlador y acción que los de verdad (el filtro decide por nombre), sin BD.
    /// </summary>
    [TestClass]
    public class FiltroCuentaDemostracionServidorTests
    {
        private sealed class SoloEstos : System.Web.Http.Dispatcher.IHttpControllerTypeResolver
        {
            public ICollection<Type> GetControllerTypes(System.Web.Http.Dispatcher.IAssembliesResolver assembliesResolver)
                => new[] { typeof(ServidorPrueba.CuponesController), typeof(ServidorPrueba.ProductosController) };
        }

        private sealed class PonerPrincipal : DelegatingHandler
        {
            private readonly ClaimsPrincipal principal;
            public PonerPrincipal(ClaimsPrincipal principal) { this.principal = principal; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (principal != null)
                {
                    request.GetRequestContext().Principal = principal;
                }
                return base.SendAsync(request, cancellationToken);
            }
        }

        [TestCleanup]
        public void Limpiar() => CuentaDemostracionTests.Restaurar();

        private static async Task<HttpResponseMessage> Pedir(HttpMethod metodo, string url, bool marca = true)
        {
            HttpConfiguration config = new HttpConfiguration();
            config.Services.Replace(typeof(System.Web.Http.Dispatcher.IHttpControllerTypeResolver), new SoloEstos());
            config.MapHttpAttributeRoutes();
            config.Filters.Add(new FiltroCuentaDemostracion());
            List<Claim> claims = new List<Claim> { new Claim("cliente", CuentaDemostracionTests.CLIENTE) };
            if (marca)
            {
                claims.Add(CuentaDemostracion.Marca());
            }
            config.MessageHandlers.Add(new PonerPrincipal(new ClaimsPrincipal(new ClaimsIdentity(claims, "JWT"))));
            config.EnsureInitialized();
            using (HttpServer servidor = new HttpServer(config))
            using (HttpClient cliente = new HttpClient(servidor))
            {
                return await cliente.SendAsync(new HttpRequestMessage(metodo, "http://localhost" + url));
            }
        }

        [TestMethod]
        public async Task LecturaReal_ConElClienteDelToken_NoLaCorta()
        {
            CuentaDemostracionTests.Encender();
            HttpResponseMessage r = await Pedir(HttpMethod.Get, "/api/Clientes/1/" + CuentaDemostracionTests.CLIENTE + "/Cupones");
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "accion real");

            HttpResponseMessage q = await Pedir(HttpMethod.Get, "/api/Productos?empresa=1&id=17404&cliente=" + CuentaDemostracionTests.CLIENTE);
            Assert.AreEqual(HttpStatusCode.OK, q.StatusCode);
        }

        [TestMethod]
        public async Task OtroClienteEnLaRuta_403()
        {
            CuentaDemostracionTests.Encender();
            HttpResponseMessage r = await Pedir(HttpMethod.Get, "/api/Clientes/1/15191/Cupones");
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "cuenta de demostración");
        }

        [TestMethod]
        public async Task OtroClienteEnLaConsulta_403()
        {
            CuentaDemostracionTests.Encender();
            HttpResponseMessage r = await Pedir(HttpMethod.Get, "/api/Productos?empresa=1&id=17404&cliente=15191");
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
        }

        [TestMethod]
        public async Task EscrituraNoListada_403()
        {
            CuentaDemostracionTests.Encender();
            HttpResponseMessage r = await Pedir(HttpMethod.Post, "/api/Cupones");
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "esto no se guarda");
        }

        [TestMethod]
        public async Task SinMarca_ElFiltroNoHaceNada()
        {
            CuentaDemostracionTests.Encender();
            HttpResponseMessage escritura = await Pedir(HttpMethod.Post, "/api/Cupones", marca: false);
            Assert.AreEqual(HttpStatusCode.OK, escritura.StatusCode);
            HttpResponseMessage otro = await Pedir(HttpMethod.Get, "/api/Clientes/1/15191/Cupones", marca: false);
            Assert.AreEqual(HttpStatusCode.OK, otro.StatusCode);
        }

        [TestMethod]
        public async Task Apagada_ConMarca_401()
        {
            CuentaDemostracionTests.Encender(interruptor: false);
            HttpResponseMessage r = await Pedir(HttpMethod.Get, "/api/Clientes/1/" + CuentaDemostracionTests.CLIENTE + "/Cupones");
            Assert.AreEqual(HttpStatusCode.Unauthorized, r.StatusCode);
        }
    }
}

namespace NestoAPI.Tests.Infrastructure.Clientes.ServidorPrueba
{
    /// <summary>De prueba: mismo nombre de controlador y acciones que el de verdad (Cupones.GetCuponesCliente es real; PostCupon no está en la lista).</summary>
    public class CuponesController : ApiController
    {
        [HttpGet]
        [Route("api/Clientes/{empresa}/{cliente}/Cupones")]
        public IHttpActionResult GetCuponesCliente(string empresa, string cliente) => Ok("accion real " + cliente);

        [HttpPost]
        [Route("api/Cupones")]
        public IHttpActionResult PostCupon() => Ok("escrito");
    }

    /// <summary>De prueba: Productos.GetProducto con el cliente en la consulta.</summary>
    public class ProductosController : ApiController
    {
        [HttpGet]
        [Route("api/Productos")]
        public IHttpActionResult GetProducto(string empresa, string id, string cliente) => Ok("accion real " + cliente);
    }
}
