using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    // Sugerencia 1775 (Carlos 23/12/26): autorizar cambios en un pedido que ha cambiado desde que se pidió, si no chocan con los de otros.
    [TestClass]
    public class FusionModificacionPedidoTests
    {
        private const int NUMERO = 933632;
        private const string VERSION_ANTES = "0123456789abcdef0123456789abcdef";
        private const string VERSION_AHORA = "fedcba9876543210fedcba9876543210";

        private static LineaPedidoVentaDTO Linea(int id, string producto, int cantidad, decimal descuento = 0, short estado = -1)
            => new LineaPedidoVentaDTO
            {
                id = id, Producto = producto, Cantidad = cantidad, PrecioUnitario = 10, DescuentoLinea = descuento, estado = estado, tipoLinea = 1,
                almacen = "ALG", iva = "G21", texto = "PRODUCTO " + producto, fechaEntrega = new DateTime(2026, 12, 23)
            };

        /// <summary>El pedido guardado al pedir la autorización: retenido (modo 5), dos líneas.</summary>
        private static PedidoVentaDTO Antes(Action<PedidoVentaDTO> cambiar = null)
        {
            var p = new PedidoVentaDTO
            {
                empresa = "1", numero = NUMERO, cliente = "15191", contacto = "0", fecha = new DateTime(2026, 12, 22), formaPago = "EFC", plazosPago = "CONTADO",
                iva = "G21", vendedor = "JE ", ruta = "FW ", serie = "NV", origen = "1", periodoFacturacion = "NRM", comentarios = "Llamar antes",
                modoServicio = 5, servirJunto = false, modoFacturacion = 1
            };
            p.Lineas.Add(Linea(1, "17404", 2));
            p.Lineas.Add(Linea(2, "20000", 1, 0.1m));
            p.VincularLineas();
            cambiar?.Invoke(p);
            return p;
        }

        /// <summary>Lo que se pide: la línea 2 con más descuento y una línea nueva (el cuerpo del PUT, con la Version de antes).</summary>
        private static PedidoVentaDTO Solicitado(Action<PedidoVentaDTO> cambiar = null) => Antes(p =>
        {
            p.vendedor = "JE"; // los clientes devuelven los textos recortados: no es un cambio
            p.Version = VERSION_ANTES;
            p.ConfirmarRepetidos = true;
            De(p, 2).DescuentoLinea = 0.3m;
            p.Lineas.Add(Linea(0, "30000", 4));
            cambiar?.Invoke(p);
        });

        private static LineaPedidoVentaDTO De(PedidoVentaDTO p, int id) => p.Lineas.Single(l => l.id == id);

        private static ResultadoFusionPedido Fusionar(PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
            => ReglaFusionModificacionPedido.Fusionar(antes, solicitado, ahora, VERSION_AHORA);

        private static void NoSePuede(ResultadoFusionPedido r, string contiene)
        {
            Assert.IsFalse(r.SePuede);
            Assert.IsNull(r.PedidoFusionado);
            StringAssert.StartsWith(r.MotivoNoSePuede, $"El pedido {NUMERO} ha cambiado desde que se pidió (");
            StringAssert.Contains(r.MotivoNoSePuede, contiene);
            StringAssert.EndsWith(r.MotivoNoSePuede, "): pida que lo vuelva a solicitar. Puede denegar la solicitud.");
        }

        private static string IdaYVuelta(PedidoVentaDTO p)
            => ServicioAutorizacionesPedido.SerializarPedido(JsonConvert.DeserializeObject<PedidoVentaDTO>(
                ServicioAutorizacionesPedido.SerializarPedido(p)));

        // ---------- la regla ----------

        [TestMethod]
        public void Fusion_SoloHaCambiadoLaVersion_EsLoSolicitadoConLaVersionDeAhora()
        {
            PedidoVentaDTO solicitado = Solicitado();
            ResultadoFusionPedido r = Fusionar(Antes(), solicitado, Antes());

            Assert.IsTrue(r.SePuede);
            Assert.AreEqual(0, r.CambiosDeOtros.Count);
            Assert.AreEqual(VERSION_AHORA, r.PedidoFusionado.Version);
            Assert.AreEqual(VERSION_ANTES, solicitado.Version, "la regla no toca lo que recibe");
            r.PedidoFusionado.Version = VERSION_ANTES;
            // Los dos una vez por JSON (los decimales calculados cambian de escala: 67,0 y 67,00)
            Assert.AreEqual(IdaYVuelta(solicitado), IdaYVuelta(r.PedidoFusionado));
            Assert.IsTrue(r.PedidoFusionado.Lineas.All(l => l.Pedido == r.PedidoFusionado));
        }

        [TestMethod]
        public void Sugerencia1775_Pedido933632_LoHanLiberadoTrasPedirla_SeAplicaSobreElDeAhora()
        {
            PedidoVentaDTO liberado = Antes(p => { p.modoServicio = 3; p.retencion = null; });

            ResultadoFusionPedido r = Fusionar(Antes(), Solicitado(), liberado);

            Assert.IsTrue(r.SePuede, r.MotivoNoSePuede);
            Assert.AreEqual((byte)3, r.PedidoFusionado.modoServicio, "sigue liberado: no se vuelve a retener");
            Assert.AreEqual(0.3m, De(r.PedidoFusionado, 2).DescuentoLinea, "lo solicitado");
            Assert.AreEqual("30000", r.PedidoFusionado.Lineas.Single(l => l.id == 0).Producto);
            Assert.AreEqual(true, r.PedidoFusionado.ConfirmarRepetidos);
            CollectionAssert.AreEqual(new[] { "Cabecera: modo de servicio «Retenido» → «Tras reponer de tiendas»" }, r.CambiosDeOtros);
        }

        [TestMethod]
        public void Fusion_CabeceraQueNoChoca_LoDeOtroYLoSolicitado()
        {
            ResultadoFusionPedido r = Fusionar(Antes(), Solicitado(p => p.comentarios = "Llamar por la tarde"), Antes(p => { p.formaPago = "TRN"; p.suPedido = "PO1"; }));

            Assert.IsTrue(r.SePuede);
            Assert.AreEqual("TRN", r.PedidoFusionado.formaPago);
            Assert.AreEqual("PO1", r.PedidoFusionado.suPedido);
            Assert.AreEqual("Llamar por la tarde", r.PedidoFusionado.comentarios);
            CollectionAssert.AreEqual(new[] { "Cabecera: forma de pago EFC → TRN", "Cabecera: su pedido (vacío) → PO1" }, r.CambiosDeOtros);
        }

        [TestMethod]
        public void Fusion_CabeceraQueChoca_NoSePuede_YAlMismoValorSi()
        {
            NoSePuede(Fusionar(Antes(), Solicitado(p => p.formaPago = "RCB"), Antes(p => p.formaPago = "TRN")),
                "forma de pago EFC → TRN, que la solicitud también cambia");
            Assert.IsTrue(Fusionar(Antes(), Solicitado(p => p.formaPago = "TRN"), Antes(p => p.formaPago = "TRN")).SePuede);
        }

        [TestMethod]
        public void Fusion_ClienteContactoEmpresaONotaDeEntregaCambiadosPorOtro_NoSePuede()
        {
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.contacto = "1")), "contacto 0 → 1");
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.cliente = "15000")), "cliente 15191 → 15000");
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.empresa = "3")), "empresa 1 → 3");
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.notaEntrega = true)), "nota de entrega no → sí");
        }

        [TestMethod]
        public void Fusion_ContenidoComercialCambiadoPorOtro_NoSePuede_AunqueLaSolicitudNoToqueEsaLinea()
        {
            var cambios = new Dictionary<string, Action<LineaPedidoVentaDTO>>
            {
                ["cantidad 2 → 3"] = l => l.Cantidad = 3,
                ["precio 10,00 → 9,50"] = l => l.PrecioUnitario = 9.5m,
                ["descuento 0 % → 5 %"] = l => l.DescuentoLinea = 0.05m,
                ["descuento del producto 0 % → 5 %"] = l => l.DescuentoProducto = 0.05m,
                ["descuento del cliente 0 % → 5 %"] = l => l.DescuentoEntidad = 0.05m,
                ["aplicar descuento sí → no"] = l => l.AplicarDescuento = false,
                ["producto 17404 → 17405"] = l => l.Producto = "17405",
                ["oferta 0 → 7"] = l => l.oferta = 7,
                ["IVA G21 → EX"] = l => l.iva = "EX",
                ["almacén ALG → REI"] = l => l.almacen = "REI",
                ["tipo de línea 1 → 2"] = l => l.tipoLinea = 2,
                ["estado pendiente → servida (2)"] = l => l.estado = 2,
                ["estado pendiente → presupuesto"] = l => l.estado = -3
            };
            foreach (KeyValuePair<string, Action<LineaPedidoVentaDTO>> c in cambios)
            {
                NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => c.Value(De(p, 1)))), "línea 1: " + c.Key);
            }
            Assert.AreEqual(ReglaFusionModificacionPedido.LineaComerciales.Count, cambios.Count - 1, "todos los comerciales probados (el estado, dos veces)");
        }

        [TestMethod]
        public void Fusion_LineaAnadidaOQuitadaPorOtro_NoSePuede()
        {
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.Lineas.Add(Linea(9, "50000", 1)))), "línea 9: añadida, producto 50000");
            NoSePuede(Fusionar(Antes(), Solicitado(), Antes(p => p.Lineas.Remove(De(p, 1)))), "línea 1: quitada, producto 17404");
        }

        [TestMethod]
        public void Fusion_NoComercialDeOtro_YCambioDeLaSolicitudEnLaMismaLinea_CampoACampo()
        {
            var jueves = new DateTime(2026, 12, 31);
            ResultadoFusionPedido r = Fusionar(Antes(), Solicitado(p => De(p, 2).texto = "OTRO TEXTO"),
                Antes(p => { De(p, 1).fechaEntrega = jueves; De(p, 2).fechaEntrega = jueves; De(p, 2).vistoBueno = true; De(p, 1).estado = 1; }));

            Assert.IsTrue(r.SePuede, r.MotivoNoSePuede);
            Assert.AreEqual(jueves, De(r.PedidoFusionado, 1).fechaEntrega, "la línea que no toca la solicitud, la de ahora");
            Assert.AreEqual(1, De(r.PedidoFusionado, 1).estado);
            LineaPedidoVentaDTO dos = De(r.PedidoFusionado, 2);
            Assert.AreEqual(jueves, dos.fechaEntrega);
            Assert.IsTrue(dos.vistoBueno);
            Assert.AreEqual("OTRO TEXTO", dos.texto);
            Assert.AreEqual(0.3m, dos.DescuentoLinea);
            CollectionAssert.AreEqual(new[]
            {
                "Línea 1: fecha de entrega 23/12/2026 → 31/12/2026",
                "Línea 2: fecha de entrega 23/12/2026 → 31/12/2026",
                "Línea 2: visto bueno no → sí"
            }, r.CambiosDeOtros);
        }

        [TestMethod]
        public void Fusion_ElMismoCampoDeLaLineaADistintoValor_NoSePuede()
        {
            NoSePuede(Fusionar(Antes(), Solicitado(p => De(p, 2).fechaEntrega = new DateTime(2026, 12, 30)), Antes(p => De(p, 2).fechaEntrega = new DateTime(2026, 12, 31))),
                "línea 2: fecha de entrega 23/12/2026 → 31/12/2026, que la solicitud también cambia");
        }

        [TestMethod]
        public void Fusion_LineaQueQuitaLaSolicitud_SigueQuitada()
        {
            ResultadoFusionPedido r = Fusionar(Antes(), Solicitado(p => p.Lineas.Remove(De(p, 1))), Antes(p => De(p, 1).fechaEntrega = new DateTime(2026, 12, 31)));
            Assert.IsTrue(r.SePuede);
            Assert.IsFalse(r.PedidoFusionado.Lineas.Any(l => l.id == 1));
        }

        // ---------- modos y ruta ----------

        [TestMethod]
        public void Fusion_ModoDeServicio_LosDosLoCambian_NoSePuede()
        {
            NoSePuede(Fusionar(Antes(p => p.modoServicio = 3), Solicitado(p => { p.modoServicio = 1; p.servirJunto = true; }), Antes()), "«Tras reponer de tiendas» → «Retenido»");
        }

        [TestMethod]
        public void Fusion_ClienteQueNoMandaLosModos_NoCuentaComoCambio_YSigueSinMandarlos()
        {
            ResultadoFusionPedido r = Fusionar(Antes(p => p.modoServicio = 3), Solicitado(p => { p.modoServicio = null; p.modoFacturacion = null; }),
                Antes(p => { p.modoServicio = 1; p.servirJunto = true; p.modoFacturacion = 2; p.mantenerJunto = true; }));
            Assert.IsTrue(r.SePuede, r.MotivoNoSePuede);
            Assert.IsNull(r.PedidoFusionado.modoServicio);
            Assert.IsTrue(r.PedidoFusionado.servirJunto, "sin modo, el PUT mira la casilla: la de ahora");
            Assert.IsNull(r.PedidoFusionado.modoFacturacion);
            Assert.IsTrue(r.PedidoFusionado.mantenerJunto);
        }

        [TestMethod]
        public void Fusion_OtroPasaElPedidoARecogerEnTienda_ElNoLeidoAntesNoLoDeshace()
        {
            // Nesto devuelve el «Recoge en tienda» que leyó: con la ruta de ahora, ese «no» haría que el PUT lo desmarcase
            PedidoVentaDTO solicitado = JsonConvert.DeserializeObject<PedidoVentaDTO>(JsonConvert.SerializeObject(Solicitado()));
            Assert.AreEqual(false, solicitado.RecogeEnTiendaRecibido);

            ResultadoFusionPedido r = Fusionar(Antes(), solicitado, Antes(p => p.ruta = "AM"));

            Assert.IsTrue(r.SePuede, r.MotivoNoSePuede);
            Assert.AreEqual("AM", r.PedidoFusionado.ruta);
            Assert.IsNull(r.PedidoFusionado.RecogeEnTiendaRecibido);

            solicitado.RecogeEnTienda = true;
            NoSePuede(Fusionar(Antes(), solicitado, Antes(p => p.ruta = "00")), "ruta FW → 00");
        }

        // ---------- sub-colecciones ----------

        private static PrepagoDTO Prepago(string concepto, decimal importe, int? id = null)
            => new PrepagoDTO { ConceptoAdicional = concepto, Importe = importe, CuentaContable = "57200013", Id = id };

        [TestMethod]
        public void Fusion_Prepagos_SoloOtro_LosDeAhora_SoloLaSolicitud_LosSuyos_LosDos_NoSePuede()
        {
            PedidoVentaDTO antes = Antes(p => p.Prepagos.Add(Prepago("A", 10, 1)));
            PedidoVentaDTO ahora = Antes(p => { p.Prepagos.Add(Prepago("A", 10, 1)); p.Prepagos.Add(Prepago("B", 5, 2)); });
            PedidoVentaDTO sinTocarlos = Solicitado(p => p.Prepagos.Add(Prepago("A ", 10))); // sin Id ni fecha: no es un cambio
            PedidoVentaDTO tocandolos = Solicitado(p => { p.Prepagos.Add(Prepago("A", 10)); p.Prepagos.Add(Prepago("C", 7)); });

            ResultadoFusionPedido r = Fusionar(antes, sinTocarlos, ahora);
            Assert.IsTrue(r.SePuede, r.MotivoNoSePuede);
            CollectionAssert.AreEqual(new[] { "A", "B" }, r.PedidoFusionado.Prepagos.Select(p => p.ConceptoAdicional).ToList());
            CollectionAssert.AreEqual(new[] { "Cabecera: prepagos" }, r.CambiosDeOtros);

            r = Fusionar(antes, tocandolos, antes);
            CollectionAssert.AreEqual(new[] { "A", "C" }, r.PedidoFusionado.Prepagos.Select(p => p.ConceptoAdicional).ToList());

            NoSePuede(Fusionar(antes, tocandolos, ahora), "prepagos, que la solicitud también cambia");
        }

        [TestMethod]
        public void Fusion_SolicitudSinVersionYSinPrepagos_NoLosPierde_AunqueElFusionadoLleveVersion()
        {
            // Sin Version (NestoApp) el PUT conserva los que no vienen; con ella los quitaría (NestoAPI#873)
            PedidoVentaDTO antes = Antes(p => p.Prepagos.Add(Prepago("A", 10, 1)));
            ResultadoFusionPedido r = Fusionar(antes, Solicitado(p => p.Version = null), antes);
            Assert.AreEqual("A", r.PedidoFusionado.Prepagos.Single().ConceptoAdicional);
            Assert.AreEqual(0, Fusionar(antes, Solicitado(), antes).PedidoFusionado.Prepagos.Count, "con Version, quitarlos es lo que se pide");
        }

        [TestMethod]
        public void Fusion_EfectosYVendedoresPorGrupo()
        {
            Action<PedidoVentaDTO> conEfecto = p =>
            {
                p.Efectos.Add(new EfectoPedidoVentaDTO { Id = 4, Importe = 20, FechaVencimiento = new DateTime(2027, 1, 20), FormaPago = "RCB" });
                p.crearEfectosManualmente = true;
            };
            ResultadoFusionPedido r = Fusionar(Antes(), Solicitado(), Antes(conEfecto));
            Assert.IsTrue(r.SePuede);
            Assert.IsTrue(r.PedidoFusionado.crearEfectosManualmente);
            Assert.AreEqual(4, r.PedidoFusionado.Efectos.Single().Id);
            NoSePuede(Fusionar(Antes(conEfecto), Solicitado(p => { conEfecto(p); p.Efectos.Single().Importe = 30; }), Antes()), "efectos, que la solicitud también cambia");

            Func<string, List<VendedorGrupoProductoDTO>> grupo = v => new List<VendedorGrupoProductoDTO> { new VendedorGrupoProductoDTO { grupoProducto = "PEL", vendedor = v } };
            r = Fusionar(Antes(p => p.VendedoresGrupoProducto = grupo("PA ")), Solicitado(p => p.VendedoresGrupoProducto = grupo("")), Antes(p => p.VendedoresGrupoProducto = grupo("DV")));
            Assert.IsTrue(r.SePuede, "un vendedor vacío no es un cambio (el PUT lo ignora)");
            Assert.AreEqual("DV", r.PedidoFusionado.VendedoresGrupoProducto.Single().vendedor);
        }

        [TestMethod]
        public void Fusion_CadaPropiedadDeLosDTOEstaDecidida()
        {
            // Si falla: hay una propiedad nueva en el DTO y hay que ponerla en una de las listas de ReglaFusionModificacionPedido
            ComprobarListas(typeof(PedidoVentaDTO), ReglaFusionModificacionPedido.CabeceraBloqueantes, ReglaFusionModificacionPedido.CabeceraComparados,
                ReglaFusionModificacionPedido.CabeceraConReglaPropia, ReglaFusionModificacionPedido.CabeceraColecciones,
                ReglaFusionModificacionPedido.CabeceraDeAhora, ReglaFusionModificacionPedido.CabeceraDeLaSolicitud);
            ComprobarListas(typeof(LineaPedidoVentaDTO), ReglaFusionModificacionPedido.LineaComerciales, ReglaFusionModificacionPedido.LineaNoComerciales,
                ReglaFusionModificacionPedido.LineaDelServidor, ReglaFusionModificacionPedido.LineaIgnorados);
        }

        private static void ComprobarListas(Type tipo, params IReadOnlyList<string>[] listas)
        {
            List<string> propiedades = tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Distinct().OrderBy(n => n).ToList();
            List<string> decididas = listas.SelectMany(l => l).OrderBy(n => n).ToList();
            Assert.AreEqual(string.Join(", ", propiedades), string.Join(", ", decididas));
        }

        // ---------- el servicio ----------

        private IRepositorioAutorizacionesPedido repositorio;
        private ILectorPedidoExistente lector;
        private EstadoPedidoExistente estado;
        private readonly DateTime cuando = new DateTime(2026, 12, 23, 10, 0, 0);

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioAutorizacionesPedido>();
            lector = A.Fake<ILectorPedidoExistente>();
            estado = new EstadoPedidoExistente { Empresa = "1", Numero = NUMERO, Version = VERSION_AHORA, Pedido = Antes(p => p.modoServicio = 3) };
            A.CallTo(() => lector.Leer(A<string>._, NUMERO)).ReturnsLazily(() => Task.FromResult(estado));
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.ColumnasModificacionExisten()).Returns(true);
            A.CallTo(() => repositorio.ColumnaPedidoAntesExiste()).Returns(true);
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Returns(12);
            A.CallTo(() => repositorio.BloquearParaAutorizar(A<int>._)).Returns(A.Fake<IDisposable>());
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).Returns(true);
        }

        private static IPrincipal Usuario(string nombre, params string[] grupos)
            => new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, nombre) }
                .Concat(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g))), "prueba"));

        private ServicioAutorizacionesPedido Servicio() => new ServicioAutorizacionesPedido(repositorio, A.Fake<IDestinatariosAutorizacionPedido>(),
            A.Fake<IAvisosAutorizacionPedido>(), null, (e, u, c) => null, (p, fallback) => p?.Identity?.Name ?? fallback, () => cuando, lector,
            (p, e) => Task.CompletedTask, (p, fecha, u) => new RespuestaValidacion { ValidacionSuperada = false, Motivos = new List<string> { "No se encuentra autorizado" } });

        private FilaAutorizacionPedido Fila(string pedidoAntes, PedidoVentaDTO solicitado = null) => new FilaAutorizacionPedido
        {
            Id = 12, Empresa = "1", Cliente = "15191", Contacto = "0", Solicitante = "NUEVAVISION\\Ana", FechaSolicitud = cuando.AddHours(-1),
            PedidoJson = ServicioAutorizacionesPedido.SerializarPedido(solicitado ?? Solicitado()), Estado = EstadosAutorizacionPedido.PENDIENTE,
            Almacenes = "ALG", NumeroLineas = 3, PedidoExistente = NUMERO, VersionPedido = VERSION_ANTES, PedidoAntes = pedidoAntes
        };

        private static string AntesJson() => ServicioAutorizacionesPedido.SerializarPedido(Antes());

        private Task<ResultadoAutorizacionPedido> Autorizar(Func<PedidoVentaDTO, string, Task<IHttpActionResult>> put)
            => Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12, new AutorizarPedidoRequest { ConfirmarModificacion = true }, (p, u) => null, put);

        private static Task<IHttpActionResult> Bien() => Task.FromResult<IHttpActionResult>(new OkResult(new FakeController()));

        [TestMethod]
        public async Task Sugerencia1775_Autorizar933632_FundeYLlamaAlPutConElFusionadoYLaVersionDeAhora()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            PedidoVentaDTO recibido = null;

            ResultadoAutorizacionPedido r = await Autorizar((p, u) => { recibido = p; return Bien(); });

            Assert.AreEqual(HttpStatusCode.OK, r.Codigo, r.Mensaje);
            Assert.AreEqual(VERSION_AHORA, recibido.Version);
            Assert.AreEqual((byte)3, recibido.modoServicio);
            Assert.AreEqual(0.3m, De(recibido, 2).DescuentoLinea);
            Assert.AreEqual(NUMERO, recibido.numero);
            Assert.AreEqual("NUEVAVISION\\Ana", recibido.Usuario);
            Assert.IsTrue(recibido.CreadoSinPasarValidacion);
            Assert.AreEqual("Carlos", recibido.AutorizadoPor);
            var cuerpo = (ResolucionAutorizacionPedidoDTO)r.Cuerpo;
            Assert.IsTrue(cuerpo.Fusionada);
            StringAssert.Contains(cuerpo.CambiosDeOtros.Single(), "modo de servicio");
            A.CallTo(() => repositorio.Rastro("PedidoAutorizacionFusionada", A<string>.That.Contains("\"Solicitud\":12"), A<string>.That.Contains("modo de servicio"),
                "NUEVAVISION\\Carlos")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Autorizar_SiNoHaCambiado_NoEsUnaFusion()
        {
            estado = new EstadoPedidoExistente { Empresa = "1", Numero = NUMERO, Version = VERSION_ANTES, Pedido = Antes() };
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            ResultadoAutorizacionPedido r = await Autorizar((p, u) => Bien());
            var cuerpo = (ResolucionAutorizacionPedidoDTO)r.Cuerpo;
            Assert.IsFalse(cuerpo.Fusionada);
            Assert.IsNull(cuerpo.CambiosDeOtros);
            A.CallTo(() => repositorio.Rastro("PedidoAutorizacionFusionada", A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Autorizar_SiChocan_409ConElMotivoDeLaRegla_YSiguePendiente()
        {
            De(estado.Pedido, 1).Cantidad = 9;
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            ResultadoAutorizacionPedido r = await Autorizar((p, u) => throw new AssertFailedException("no se guarda"));
            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
            Assert.AreEqual(TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO, r.CodigoApi);
            StringAssert.Contains(r.Mensaje, "línea 1: cantidad 2 → 9");
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Autorizar_SinPedidoAntesOIlegible_El409DeSiempre()
        {
            foreach (string antes in new[] { null, "", "{roto" })
            {
                A.CallTo(() => repositorio.Leer(12)).Returns(Fila(antes));
                ResultadoAutorizacionPedido r = await Autorizar((p, u) => throw new AssertFailedException("no se guarda"));
                Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
                Assert.AreEqual($"El pedido {NUMERO} ha cambiado desde que se pidió: pida que lo vuelva a solicitar.", r.Mensaje);
            }
        }

        [TestMethod]
        public async Task Autorizar_EnPreparacion_NoSeFunde()
        {
            De(estado.Pedido, 1).picking = 77;
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            ResultadoAutorizacionPedido r = await Autorizar((p, u) => throw new AssertFailedException("no se guarda"));
            StringAssert.Contains(r.Mensaje, "en preparación");
        }

        [TestMethod]
        public async Task Autorizar_ElPutNoLoGuarda_SinRastroDeFusion()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            var fallo = new BadRequestErrorMessageResult("No", new FakeController());
            ResultadoAutorizacionPedido r = await Autorizar((p, u) => Task.FromResult<IHttpActionResult>(fallo));
            Assert.AreSame(fallo, r.RespuestaAlta);
            A.CallTo(() => repositorio.Rastro(A<string>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Detalle_SiSePuedeFundir_TextoFusionYNoTextoNoAplicable()
        {
            A.CallTo(() => repositorio.Leer(12)).Returns(Fila(AntesJson()));
            var d = (AutorizacionPedidoDTO)(await Servicio().Leer(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12)).Cuerpo;
            Assert.IsNull(d.TextoNoAplicable);
            Assert.AreEqual("El pedido ha cambiado desde que se pidió (Cabecera: modo de servicio «Retenido» → «Tras reponer de tiendas»), pero no afecta a lo solicitado: " +
                "se puede autorizar.", d.TextoFusion);
            Assert.AreEqual("1 línea añadida y 1 cambiada.", d.Cambios.Resumen);

            De(estado.Pedido, 1).Cantidad = 9;
            d = (AutorizacionPedidoDTO)(await Servicio().Leer(Usuario("NUEVAVISION\\Carlos", "Dirección"), 12)).Cuerpo;
            Assert.IsNull(d.TextoFusion);
            StringAssert.Contains(d.TextoNoAplicable, "línea 1: cantidad 2 → 9");
        }

        [TestMethod]
        public async Task Pedir_GuardaElPedidoComoEstaba_TambienAlAmpliar_YSinLaColumnaNo()
        {
            estado.Version = VERSION_ANTES;
            FilaAutorizacionPedido guardada = null;
            A.CallTo(() => repositorio.Insertar(A<FilaAutorizacionPedido>._)).Invokes((FilaAutorizacionPedido f) => guardada = f).Returns(12);
            await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Solicitado() });
            PedidoVentaDTO antes = JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoAntes);
            Assert.AreEqual(2, antes.Lineas.Count);
            Assert.AreEqual(0.1m, De(antes, 2).DescuentoLinea);
            Assert.IsNull(antes.RecogeEnTiendaRecibido);

            // La ampliación se compone sobre el mismo objeto leído: el «antes» se guarda sin lo añadido
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 0, cliente = "15191", contacto = "0" };
            ampliacion.Lineas.Add(Linea(0, "30000", 4));
            await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = ampliacion, AmpliarPedido = NUMERO });
            Assert.AreEqual(2, JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoAntes).Lineas.Count);
            Assert.AreEqual(3, JsonConvert.DeserializeObject<PedidoVentaDTO>(guardada.PedidoJson).Lineas.Count);

            estado.Pedido = Antes();
            A.CallTo(() => repositorio.ColumnaPedidoAntesExiste()).Returns(false);
            await Servicio().Solicitar(Usuario("NUEVAVISION\\Ana"), new SolicitarAutorizacionPedidoRequest { Pedido = Solicitado() });
            Assert.IsNull(guardada.PedidoAntes);
        }

        [TestMethod]
        public void Repositorio_PedidoAntes_SoloSeLeeEnElDetalle_YSinLaColumnaNull()
        {
            string con = RepositorioAutorizacionesPedido.ConColumnasModificacion(RepositorioAutorizacionesPedido.SQL_LEER, true, true);
            string sin = RepositorioAutorizacionesPedido.ConColumnasModificacion(RepositorioAutorizacionesPedido.SQL_LEER, true, false);
            string lista = RepositorioAutorizacionesPedido.ConColumnasModificacion(RepositorioAutorizacionesPedido.SQL_LISTADO, true);
            StringAssert.Contains(con, ", a.PedidoAntes");
            StringAssert.Contains(sin, "CAST(NULL AS nvarchar(max)) AS PedidoAntes");
            Assert.IsFalse(sin.Contains("a.PedidoAntes"));
            Assert.IsFalse(lista.Contains("a.PedidoAntes"));
            StringAssert.Contains(RepositorioAutorizacionesPedido.SQL_INSERTAR_MODIFICACION_CON_ANTES, "PedidoExistente, VersionPedido, PedidoAntes) VALUES");
            StringAssert.Contains(RepositorioAutorizacionesPedido.SQL_INSERTAR_MODIFICACION_CON_ANTES, "@versionPedido, @pedidoAntes); SELECT");
        }

        private class FakeController : ApiController
        {
        }
    }
}
