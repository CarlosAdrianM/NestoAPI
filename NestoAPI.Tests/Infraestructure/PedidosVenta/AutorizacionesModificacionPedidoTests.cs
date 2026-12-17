using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    // Carlos 17/12/26: «Pedir autorización» también al MODIFICAR un pedido que ya existe (detalle, «Modificar con plantilla» y ampliar).
    [TestClass]
    public class AutorizacionesModificacionPedidoTests
    {
        private const int NUMERO = 931542;
        private const string VERSION = "0123456789abcdef0123456789abcdef";

        private IRepositorioAutorizacionesPedido repositorio;
        private IDestinatariosAutorizacionPedido destinatarios;
        private IAvisosAutorizacionPedido avisos;
        private ILectorPedidoExistente lector;
        private RespuestaValidacion validacion;
        private EstadoPedidoExistente estado;
        private DateTime? fechaValidada;
        private int permisosComprobados;
        private readonly DateTime ahora = new DateTime(2026, 12, 17, 10, 0, 0);

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private ServicioAutorizacionesPedido Servicio() => new ServicioAutorizacionesPedido(repositorio, destinatarios, avisos,
            (p, u) => throw new AssertFailedException("un cambio en un pedido se valida como el PUT, no como el alta"),
            (e, u, c) => null, (p, fallback) => p?.Identity?.Name ?? fallback, () => ahora,
            lector, (p, e) => { permisosComprobados++; return Task.CompletedTask; },
            (p, fecha, u) => { fechaValidada = fecha; return validacion; });

        private static LineaPedidoVentaDTO Linea(int id, string producto, int cantidad, decimal precio = 10, decimal descuento = 0,
            short estado = -1, int picking = 0)
            => new LineaPedidoVentaDTO
            {
                id = id, Producto = producto, Cantidad = cantidad, PrecioUnitario = precio, DescuentoLinea = descuento,
                estado = estado, picking = picking, tipoLinea = 1, almacen = "ALG", texto = "PRODUCTO " + producto
            };

        private static PedidoVentaDTO PedidoGuardado(params LineaPedidoVentaDTO[] lineas)
        {
            var p = new PedidoVentaDTO { empresa = "1", numero = NUMERO, cliente = "15191", contacto = "0", vendedor = "JE", fecha = new DateTime(2026, 12, 10) };
            foreach (LineaPedidoVentaDTO l in lineas)
            {
                p.Lineas.Add(l);
            }
            p.VincularLineas();
            return p;
        }

        /// <summary>Lo que manda el detalle de Nesto: el pedido entero con su número y su Version; la línea 2 con más descuento.</summary>
        private static PedidoVentaDTO Cambio(string version = VERSION)
        {
            PedidoVentaDTO p = PedidoGuardado(Linea(1, "17404", 2), Linea(2, "20000", 1, descuento: 0.3m), Linea(0, "30000", 4));
            p.Version = version;
            p.Usuario = "NUEVAVISION\\Ana";
            p.ConfirmarRepetidos = true; // una pregunta del PUT ya contestada: viaja con el pedido
            return p;
        }

        private static RespuestaValidacion NoPasa() => new RespuestaValidacion
        {
            ValidacionSuperada = false,
            Motivos = new List<string> { "No se encuentra autorizado el descuento del 30 % en el producto 20000" },
            Errores = new List<ErrorValidacion> { new ErrorValidacion { ProductoId = "20000", Motivo = "No se encuentra autorizado el descuento del 30 %" } }
        };

        private FilaAutorizacionPedido FilaCambio(int id = 12, string version = VERSION, string solicitante = "NUEVAVISION\\Ana")
        {
            PedidoVentaDTO pedido = Cambio();
            return new FilaAutorizacionPedido
            {
                Id = id, Empresa = "1", Cliente = "15191", Contacto = "0", Solicitante = solicitante, FechaSolicitud = ahora.AddHours(-1),
                PedidoJson = ServicioAutorizacionesPedido.SerializarPedido(pedido), Motivos = MotivosAutorizacionPedido.De(NoPasa()).AJson(),
                Estado = EstadosAutorizacionPedido.PENDIENTE, Almacenes = "ALG", Vendedor = "JE", Importe = 50, NumeroLineas = 3,
                PedidoExistente = NUMERO, VersionPedido = version
            };
        }

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioAutorizacionesPedido>();
            destinatarios = A.Fake<IDestinatariosAutorizacionPedido>();
            avisos = A.Fake<IAvisosAutorizacionPedido>();
            lector = A.Fake<ILectorPedidoExistente>();
            validacion = NoPasa();
            fechaValidada = null;
            permisosComprobados = 0;
            estado = new EstadoPedidoExistente
            {
                Empresa = "1", Numero = NUMERO, Version = VERSION,
                Pedido = PedidoGuardado(Linea(1, "17404", 2), Linea(2, "20000", 1, descuento: 0.1m), Linea(3, "40000", 1))
            };
            A.CallTo(() => lector.Leer(A<string>._, NUMERO)).ReturnsLazily(() => Task.FromResult(estado));
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.ColumnasModificacionExisten()).Returns(true);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Returns(12);
            A.CallTo(() => repositorio.BloquearParaAutorizar(A<int>._)).Returns(A.Fake<IDisposable>());
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).Returns(true);
            A.CallTo(() => destinatarios.Leer(A<string>._, A<IReadOnlyCollection<string>>._, A<string>._, A<string>._))
                .Returns(new List<string> { "NUEVAVISION\\Carlos", "NUEVAVISION\\Alfredo" });
        }

        // ---------- LA REGLA: ¿se puede pedir o aplicar? ----------

        [TestMethod]
        public void Regla_MismoPedidoYMismaVersion_SePuede()
        {
            Assert.IsNull(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, alPedir: false));
            Assert.IsNull(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, null, alPedir: true), "al pedirla sin Version (NestoApp), se toma la de ahora");
        }

        [TestMethod]
        public void Regla_HaCambiado_ElTextoDeLaPeticion()
        {
            string motivo = ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, "otra", alPedir: false);
            Assert.AreEqual($"El pedido {NUMERO} ha cambiado desde que se pidió: pida que lo vuelva a solicitar.", motivo);
            Assert.IsNotNull(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, null, alPedir: false), "al autorizar sin Version guardada no se aplica nada");
        }

        [TestMethod]
        public void Regla_EnPreparacion_ServidoOBorrado_NoSePuede()
        {
            estado.Pedido.Lineas.First().picking = 55;
            StringAssert.Contains(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, false), "en preparación");

            estado.Pedido = PedidoGuardado(Linea(1, "17404", 2, estado: 4, picking: 55));
            StringAssert.Contains(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, false), "servido o facturado");

            estado.Pedido = null;
            StringAssert.Contains(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, false), "ya no existe");
        }

        [TestMethod]
        public void Regla_ServidoEnParte_ConLoPendienteSinPicking_SePuede()
        {
            estado.Pedido = PedidoGuardado(Linea(1, "17404", 2, estado: 4, picking: 55), Linea(2, "20000", 1));
            Assert.IsNull(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, false));
        }

        [TestMethod]
        public void Regla_SinPoderLeerLaVersion_NoSeAplica()
        {
            estado.Version = null;
            Assert.IsNotNull(ReglaModificacionAutorizable.MotivoNoAplicable(NUMERO, estado, VERSION, false));
        }

        // ---------- qué cambia ----------

        [TestMethod]
        public void Cambios_AnadidasQuitadasYCambiadas()
        {
            CambiosPedidoDTO c = ReglaCambiosModificacionPedido.Calcular(estado.Pedido, Cambio());

            Assert.AreEqual("30000", c.Anadidas.Single().Producto);
            Assert.AreEqual(4, c.Anadidas.Single().CantidadDespues);
            Assert.AreEqual("40000", c.Quitadas.Single().Producto, "la línea 3 no viene: el PUT la quita");
            LineaCambioPedidoDTO cambiada = c.Cambiadas.Single();
            Assert.AreEqual(2, cambiada.NumeroOrden);
            Assert.AreEqual(0.1m, cambiada.DescuentoAntes);
            Assert.AreEqual(0.3m, cambiada.DescuentoDespues);
            Assert.AreEqual("Descuento 10 % → 30 %", cambiada.Texto);
            Assert.AreEqual("1 línea añadida, 1 quitada y 1 cambiada.", c.Resumen);
        }

        [TestMethod]
        public void Cambios_LoServidoQueNoViene_NoSeCuentaComoQuitado()
        {
            PedidoVentaDTO ahora = PedidoGuardado(Linea(1, "17404", 2, estado: 4), Linea(2, "20000", 1));
            PedidoVentaDTO pedido = PedidoGuardado(Linea(2, "20000", 3));
            CambiosPedidoDTO c = ReglaCambiosModificacionPedido.Calcular(ahora, pedido);
            Assert.AreEqual(0, c.Quitadas.Count);
            Assert.AreEqual("Cantidad 1 → 3", c.Cambiadas.Single().Texto);
        }

        [TestMethod]
        public void Cambios_CantidadACero_EsQuitarla()
        {
            PedidoVentaDTO pedido = PedidoGuardado(Linea(1, "17404", 2), Linea(2, "20000", 0, descuento: 0.1m), Linea(3, "40000", 1));
            CambiosPedidoDTO c = ReglaCambiosModificacionPedido.Calcular(estado.Pedido, pedido);
            Assert.AreEqual("20000", c.Quitadas.Single().Producto);
            Assert.AreEqual(0, c.Cambiadas.Count);
        }

        // ---------- huella y sustitución ----------

        [TestMethod]
        public void Huella_ConNumero_EsOtraQueLaDeUnPedidoNuevo_YSinNumeroLaDeSiempre()
        {
            PedidoVentaDTO nuevo = Cambio();
            nuevo.numero = 0;
            PedidoVentaDTO cambio = Cambio();
            PedidoVentaDTO otroPedido = Cambio();
            otroPedido.numero = NUMERO + 1;
            Assert.AreNotEqual(ReglasAutorizacionPedido.Huella(nuevo), ReglasAutorizacionPedido.Huella(cambio));
            Assert.AreNotEqual(ReglasAutorizacionPedido.Huella(cambio), ReglasAutorizacionPedido.Huella(otroPedido));
            Assert.AreEqual("38ff1e3bfa6f35c403d8b08ed0d0ca7a90d18ee9d0cfdcd94f8bfba1ad7a5c5b".Length, ReglasAutorizacionPedido.Huella(nuevo).Length);
        }

        [TestMethod]
        public void Sustitucion_SoloLasSuyasPendientesDelMismoPedido()
        {
            FilaAutorizacionPedido nueva = FilaCambio(20);
            var pendientes = new List<FilaAutorizacionPedido>
            {
                FilaCambio(12),
                FilaCambio(13, solicitante: "Ana"),
                FilaCambio(14, solicitante: "NUEVAVISION\\Pepa"),
                Otro(FilaCambio(15), f => f.PedidoExistente = NUMERO + 1),
                Otro(FilaCambio(16), f => f.PedidoExistente = null),
                Otro(FilaCambio(17), f => f.Estado = EstadosAutorizacionPedido.DENEGADA),
                nueva
            };
            CollectionAssert.AreEqual(new[] { 12, 13 }, ReglaSustitucionAutorizacionPedido.ASustituir(pendientes, nueva).Select(f => f.Id).ToList());
        }

        private static FilaAutorizacionPedido Otro(FilaAutorizacionPedido f, Action<FilaAutorizacionPedido> cambiar)
        {
            cambiar(f);
            return f;
        }

        // ---------- pedirla ----------

        [TestMethod]
        public async Task Pedir_GuardaElNumeroLaVersionYElPedidoConSusRespuestas()
        {
            FilaAutorizacionPedido guardada = null;
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Invokes((FilaAutorizacionPedido f) => guardada = f).Returns(12);

            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio() });

            Assert.AreEqual(HttpStatusCode.Created, r.Codigo);
            var creada = (SolicitudAutorizacionCreadaDTO)r.Cuerpo;
            Assert.AreEqual(NUMERO, creada.PedidoExistente);
            Assert.IsTrue(creada.EsModificacion);
            Assert.AreEqual(NUMERO, guardada.PedidoExistente);
            Assert.AreEqual(VERSION, guardada.VersionPedido);
            PedidoVentaDTO json = JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoJson);
            Assert.AreEqual(NUMERO, json.numero);
            Assert.AreEqual(VERSION, json.Version);
            Assert.AreEqual(true, json.ConfirmarRepetidos, "lo ya contestado a las preguntas del PUT se guarda con el pedido");
            Assert.AreEqual(new DateTime(2026, 12, 10), fechaValidada, "se valida como el PUT: con la fecha del pedido guardado");
            Assert.AreEqual(1, permisosComprobados, "PermisosModificar para quien lo pide");
            A.CallTo(() => avisos.Pedida(A<IReadOnlyCollection<string>>._, A<NotificacionPushDTO>.That.Matches(n =>
                n.Cuerpo.Contains($"cambios en el pedido {NUMERO}") && n.Datos["pedidoExistente"] == NUMERO.ToString()))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Pedir_SinLasColumnas_503YNoGuardaNada()
        {
            A.CallTo(() => repositorio.ColumnasModificacionExisten()).Returns(false);
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio() });
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.Codigo);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pedir_ConUnaVersionVieja_409SinGuardar()
        {
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio("vieja") });
            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
            Assert.AreEqual(TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO, r.CodigoApi);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pedir_DeOtroCliente_400()
        {
            estado.Pedido.cliente = "99999";
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio() });
            Assert.AreEqual(HttpStatusCode.BadRequest, r.Codigo);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pedir_AmpliacionEnPreparacion_400()
        {
            PedidoVentaDTO p = Cambio();
            p.AmpliacionEnPreparacion = "PedidoNuevo";
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = p });
            Assert.AreEqual(HttpStatusCode.BadRequest, r.Codigo);
        }

        [TestMethod]
        public async Task Pedir_SiPasaLaValidacionDelPut_400NoNecesita()
        {
            validacion = new RespuestaValidacion { ValidacionSuperada = true };
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio() });
            Assert.AreEqual(HttpStatusCode.BadRequest, r.Codigo);
            Assert.AreEqual(TextosAutorizacionPedido.ERROR_NO_NECESITA, r.Mensaje);
        }

        [TestMethod]
        public async Task Pedir_OtraVezElMismoPedido_SustituyeLaSuyaPendiente()
        {
            FilaAutorizacionPedido anterior = FilaCambio(9);
            A.CallTo(() => repositorio.Listado(A<DateTime>._, true)).Returns(new List<FilaAutorizacionPedido> { anterior });

            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Cambio() });

            CollectionAssert.AreEqual(new[] { 9 }, ((SolicitudAutorizacionCreadaDTO)r.Cuerpo).Sustituye);
            A.CallTo(() => repositorio.Resolver(9, EstadosAutorizacionPedido.ANULADA, "NUEVAVISION\\Ana", ahora, TextosModificacionAutorizacion.Sustituida(12), null))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => avisos.QuitarDeLosDemas(A<IReadOnlyCollection<string>>._, A<NotificacionResueltaDTO>.That.Matches(n => n.Referencia == "9")))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Pedir_UnPedidoNuevo_SigueComoSiempre_SinLeerNingunPedido()
        {
            PedidoVentaDTO nuevo = Cambio();
            nuevo.numero = 0;
            FilaAutorizacionPedido guardada = null;
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Invokes((FilaAutorizacionPedido f) => guardada = f).Returns(12);
            var servicio = new ServicioAutorizacionesPedido(repositorio, destinatarios, avisos, (p, u) => validacion,
                (e, u, c) => null, (p, fallback) => p?.Identity?.Name ?? fallback, () => ahora, lector);

            ResultadoAutorizacionPedido r = await servicio.Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = nuevo });

            Assert.AreEqual(HttpStatusCode.Created, r.Codigo);
            Assert.IsNull(guardada.PedidoExistente);
            A.CallTo(() => lector.Leer(A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.ColumnasModificacionExisten()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pedir_Ampliacion_GuardaElPedidoOriginalConLoAnadido()
        {
            FilaAutorizacionPedido guardada = null;
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Invokes((FilaAutorizacionPedido f) => guardada = f).Returns(12);
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 0, cliente = "15191", contacto = "0", Usuario = "NUEVAVISION\\Ana" };
            ampliacion.Lineas.Add(Linea(0, "30000", 4, descuento: 0.5m));

            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"),
                new SolicitarAutorizacionPedidoRequest { Pedido = ampliacion, AmpliarPedido = NUMERO });

            Assert.AreEqual(HttpStatusCode.Created, r.Codigo);
            Assert.AreEqual(NUMERO, guardada.PedidoExistente);
            PedidoVentaDTO json = JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoJson);
            Assert.AreEqual(NUMERO, json.numero);
            CollectionAssert.AreEquivalent(new[] { "17404", "20000", "40000", "30000" }, json.Lineas.Select(l => l.Producto).ToList(),
                "el pedido entero, como lo guardaría la unión");
            Assert.AreEqual("NUEVAVISION\\Ana", json.Usuario);
            Assert.AreEqual(4, guardada.NumeroLineas);
        }

        [TestMethod]
        public async Task Pedir_Ampliacion_ConElNumeroPuesto_SigueSiendoAmpliacion_NuncaQuitaLasDemas()
        {
            // Regresión: si la ampliación trae el número del pedido, tomarla por el pedido entero haría que el PUT quitase las demás líneas
            FilaAutorizacionPedido guardada = null;
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Invokes((FilaAutorizacionPedido f) => guardada = f).Returns(12);
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = NUMERO, cliente = "15191", contacto = "0", Usuario = "NUEVAVISION\\Ana" };
            ampliacion.Lineas.Add(Linea(0, "30000", 4, descuento: 0.5m));

            await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = ampliacion, AmpliarPedido = NUMERO });

            PedidoVentaDTO json = JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoJson);
            Assert.AreEqual(4, json.Lineas.Count);
        }

        [TestMethod]
        public async Task Pedir_Ampliacion_PresupuestoSobrePedido_400ConElMotivoDeLaUnion()
        {
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 0, cliente = "15191", contacto = "0" };
            ampliacion.Lineas.Add(Linea(0, "30000", 4, estado: -3));

            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"),
                new SolicitarAutorizacionPedidoRequest { Pedido = ampliacion, AmpliarPedido = NUMERO });

            Assert.AreEqual(HttpStatusCode.BadRequest, r.Codigo);
            Assert.AreEqual(string.Format(NestoAPI.Infraestructure.PedidosVenta.GestorPedidosVenta.MENSAJE_PRESUPUESTO_SOBRE_PEDIDO, NUMERO), r.Mensaje);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pedir_AmpliarOtroPedidoQueElDelNumero_400()
        {
            PedidoVentaDTO p = Cambio();
            ResultadoAutorizacionPedido r = await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = p, AmpliarPedido = NUMERO + 1 });
            Assert.AreEqual(HttpStatusCode.BadRequest, r.Codigo);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).MustNotHaveHappened();
        }

        // ---------- autorizarla ----------

        [TestMethod]
        public async Task Autorizar_SinConfirmarQueEsUnaModificacion_409YNoTocaNada()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            bool llamado = false;
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12, new AutorizarPedidoRequest(),
                (p, u) => { llamado = true; return null; }, (p, u) => { llamado = true; return null; });

            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
            Assert.AreEqual(TextosModificacionAutorizacion.CODIGO_ES_MODIFICACION, r.CodigoApi);
            Assert.IsFalse(llamado, "un Nesto o una NestoApp de antes lo verían como un pedido nuevo");
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Autorizar_PorElPutDeSiempre_ANombreDelSolicitante_SoloSiNoHaCambiado()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            PedidoVentaDTO recibido = null;
            string autorizadorRecibido = null;
            bool creado = false;
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12,
                new AutorizarPedidoRequest { Comentario = "Vale", ConfirmarModificacion = true },
                (p, u) => { creado = true; return null; },
                (p, u) => { recibido = p; autorizadorRecibido = u; return Task.FromResult<IHttpActionResult>(new OkResult(new FakeController())); });

            Assert.AreEqual(HttpStatusCode.OK, r.Codigo);
            Assert.IsFalse(creado, "nunca un pedido nuevo");
            Assert.AreEqual(NUMERO, recibido.numero);
            Assert.AreEqual("NUEVAVISION\\Ana", recibido.Usuario);
            Assert.IsTrue(recibido.CreadoSinPasarValidacion);
            Assert.AreEqual(VERSION, recibido.Version, "el PUT vuelve a comprobar la Version");
            Assert.AreEqual("NUEVAVISION\\Carlos", autorizadorRecibido);
            var resolucion = (ResolucionAutorizacionPedidoDTO)r.Cuerpo;
            Assert.AreEqual(NUMERO, resolucion.Pedido);
            Assert.AreEqual(true, resolucion.EraModificacion);
            A.CallTo(() => repositorio.Resolver(12, EstadosAutorizacionPedido.AUTORIZADA, "NUEVAVISION\\Carlos", ahora, "Vale", NUMERO)).MustHaveHappenedOnceExactly();
            A.CallTo(() => avisos.Resuelta("NUEVAVISION\\Ana", "1", "JE", A<NotificacionPushDTO>.That.Matches(n =>
                n.Titulo == $"Cambios en el pedido {NUMERO} autorizados" && n.Datos["pedido"] == NUMERO.ToString()))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Autorizar_ElPedidoHaCambiado_409DeUsted_SigueSiendoPendienteYNoSeGuardaNada()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            estado.Version = "fedcba9876543210fedcba9876543210";
            bool modificado = false;
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12,
                new AutorizarPedidoRequest { ConfirmarModificacion = true }, (p, u) => null, (p, u) => { modificado = true; return null; });

            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
            Assert.AreEqual($"El pedido {NUMERO} ha cambiado desde que se pidió: pida que lo vuelva a solicitar.", r.Mensaje);
            Assert.AreEqual(TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO, r.CodigoApi);
            Assert.IsFalse(modificado);
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Autorizar_EnPreparacion_409()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            estado.Pedido.Lineas.Last().picking = 77;
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12,
                new AutorizarPedidoRequest { ConfirmarModificacion = true }, (p, u) => null, (p, u) => throw new AssertFailedException("no se guarda"));
            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
        }

        [TestMethod]
        public async Task Autorizar_SiElPutNoLoGuarda_SuRespuestaTalCualYSiguePendiente()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            var fallo = new BadRequestErrorMessageResult("No se puede borrar la línea 3 porque ya tiene picking", new FakeController());
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12,
                new AutorizarPedidoRequest { ConfirmarModificacion = true }, (p, u) => null, (p, u) => Task.FromResult<IHttpActionResult>(fallo));
            Assert.AreSame(fallo, r.RespuestaAlta);
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Denegar_UnaDeCambios_SeDiceQueElPedidoSigueComoEstaba()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            ResultadoAutorizacionPedido r = await Servicio().Denegar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12, new DenegarPedidoRequest { Motivo = "No" });
            Assert.AreEqual(HttpStatusCode.OK, r.Codigo);
            A.CallTo(() => avisos.Resuelta("NUEVAVISION\\Ana", "1", "JE", A<NotificacionPushDTO>.That.Matches(n =>
                n.Cuerpo.Contains($"no ha autorizado los cambios en su pedido {NUMERO}") && n.Cuerpo.Contains("sigue como estaba")))).MustHaveHappenedOnceExactly();
        }

        // ---------- verla ----------

        [TestMethod]
        public async Task Detalle_DiceQueCambiaYSiSePuedeAplicar()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            var detalle = (AutorizacionPedidoDTO)(await Servicio().Leer(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12)).Cuerpo;

            Assert.AreEqual(NUMERO, detalle.PedidoExistente);
            Assert.IsTrue(detalle.EsModificacion);
            Assert.AreEqual($"Cambios en el pedido {NUMERO}", detalle.TextoPedidoExistente);
            Assert.AreEqual("1 línea añadida, 1 quitada y 1 cambiada.", detalle.Cambios.Resumen);
            Assert.IsNull(detalle.TextoNoAplicable);

            estado.Version = "otra0000000000000000000000000000";
            detalle = (AutorizacionPedidoDTO)(await Servicio().Leer(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12)).Cuerpo;
            StringAssert.Contains(detalle.TextoNoAplicable, "ha cambiado desde que se pidió");
        }

        [TestMethod]
        public async Task Listado_AvisaDeOtraPendienteDeCambiosEnElMismoPedido()
        {
            FilaAutorizacionPedido deAna = FilaCambio(12);
            FilaAutorizacionPedido dePepa = FilaCambio(14, solicitante: "NUEVAVISION\\Pepa");
            A.CallTo(() => repositorio.Listado(A<DateTime>._, true)).Returns(new List<FilaAutorizacionPedido> { deAna, dePepa });

            List<AutorizacionPedidoDTO> lista = await Servicio().Listado(Usuario("NUEVAVISION\\Carlos", "Dirección"), true, false);

            StringAssert.Contains(lista.Single(d => d.Id == 12).TextoOtraPendienteMismoPedido, "la 14, de Pepa");
            StringAssert.Contains(lista.Single(d => d.Id == 14).TextoOtraPendienteMismoPedido, "la 12, de Ana");
        }

        [TestMethod]
        public async Task Duplicadas_LasDeCambiosNoSonElPedidoDosVeces()
        {
            FilaAutorizacionPedido autorizada = FilaCambio(10);
            autorizada.Estado = EstadosAutorizacionPedido.AUTORIZADA;
            autorizada.PedidoCreado = NUMERO;
            A.CallTo(() => repositorio.Listado(A<DateTime>._, true)).Returns(new List<FilaAutorizacionPedido> { FilaCambio(12) });
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).Returns(new List<FilaAutorizacionPedido> { FilaCambio(12), autorizada });

            List<AutorizacionPedidoDTO> lista = await Servicio().Listado(Usuario("NUEVAVISION\\Carlos", "Dirección"), true, false);

            Assert.IsNull(lista.Single().PosibleDuplicadaDe);
        }

        // ---------- textos y controlador ----------

        [TestMethod]
        public void Textos_CampanaYRecordatorio_HablanDeLosCambios()
        {
            FilaAutorizacionPedido f = FilaCambio();
            StringAssert.Contains(TextosAutorizacionPedido.Recordatorio(f, ahora).Cuerpo, $"los cambios en el pedido {NUMERO} del cliente 15191");
            StringAssert.Contains(TextosAutorizacionPedido.RecordatorioAlSolicitante(f, ahora, true).Cuerpo, $"Sus cambios en el pedido {NUMERO}");
            f.Estado = EstadosAutorizacionPedido.AUTORIZADA;
            f.UsuarioResolucion = "NUEVAVISION\\Carlos";
            StringAssert.Contains(TextosAutorizacionPedido.CerradaParaLosDemas(f).Cuerpo, $"Los cambios en el pedido {NUMERO} del cliente 15191 que pedían autorización ya los ha autorizado Carlos");
            StringAssert.Contains(ReglasAutorizacionPedido.MotivoNoPendiente(f), $"los cambios ya están en el pedido {NUMERO}");
        }

        [TestMethod]
        public async Task Controlador_PedidoCambiado_409ConSuCodigo()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(FilaCambio());
            estado.Version = "fedcba9876543210fedcba9876543210";
            var c = new PedidosVentaAutorizacionesController
            {
                CrearServicio = Servicio,
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = Usuario("NUEVAVISION\\Carlos", "Dirección"),
                ModificarPedido = (p, u) => throw new AssertFailedException("no se guarda")
            };
            HttpResponseMessage m = await (await c.PostAutorizar(12, new AutorizarPedidoRequest { ConfirmarModificacion = true })).ExecuteAsync(default);
            Assert.AreEqual(HttpStatusCode.Conflict, m.StatusCode);
            string cuerpo = await m.Content.ReadAsStringAsync();
            StringAssert.Contains(cuerpo, TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO);
            StringAssert.Contains(cuerpo, "ha cambiado desde que se pidió");
        }

        [TestMethod]
        public void Repositorio_SinElScript_LasColumnasSeLeenNull()
        {
            string con = RepositorioAutorizacionesPedido.ConColumnasModificacion(RepositorioAutorizacionesPedido.SQL_LEER, true);
            string sin = RepositorioAutorizacionesPedido.ConColumnasModificacion(RepositorioAutorizacionesPedido.SQL_LEER, false);
            StringAssert.Contains(con, "a.PedidoExistente");
            StringAssert.Contains(sin, "CAST(NULL AS int) AS PedidoExistente");
            Assert.IsFalse(sin.Contains("a.PedidoExistente"));
        }

        private class FakeController : ApiController
        {
        }
    }
}
