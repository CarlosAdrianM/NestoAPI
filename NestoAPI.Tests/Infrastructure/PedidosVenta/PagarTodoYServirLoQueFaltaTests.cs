using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1564 (Carlos 10/12/26): en la tienda de Alcobendas una clienta compra 41 unidades y solo hay 12. Se factura y se cobra todo,
    /// se lleva 12 y las 29 que faltan se le sirven cuando haya (por ruta desde Algete o recogiéndolas en la tienda). La API calcula el
    /// Recoger de cada línea; el cliente no manda números. Datos inventados.
    /// </summary>
    [TestClass]
    public class PagarTodoYServirLoQueFaltaTests
    {
        private const int PEDIDO = 900001;

        private static ClaimsPrincipal Usuario(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Prueba") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static readonly ClaimsPrincipal TIENDAS = Usuario(Constantes.GruposSeguridad.TIENDAS);
        private static readonly ClaimsPrincipal VENDEDOR = Usuario(Constantes.GruposSeguridad.VENDEDORES);

        private static LineaRecogerTienda Linea(int orden, string producto, short cantidad, string almacen = "ALC", short estado = 1,
            int? picking = 0, int? albaran = null, bool yaFacturado = false, int recoger = 0, byte? tipo = 1)
            => new LineaRecogerTienda
            {
                NumeroOrden = orden, TipoLinea = tipo, Producto = producto, Texto = "Producto " + producto, Cantidad = cantidad, Estado = estado,
                Picking = picking, Albaran = albaran, YaFacturado = yaFacturado, Almacen = almacen, Recoger = recoger
            };

        private static PedidoRecogerTienda Pedido(params LineaRecogerTienda[] lineas) => new PedidoRecogerTienda
        {
            Empresa = "1", Numero = PEDIDO, Cliente = "99001", Contacto = "0", Ruta = "ALC", Lineas = lineas.ToList()
        };

        private static Dictionary<string, StockTiendaProducto> Stocks(params (string producto, int stock, int pendientes)[] filas)
            => filas.ToDictionary(f => ReglaRecogerTienda.Clave(f.producto), f => new StockTiendaProducto { Stock = f.stock, PendientesAlmacen = f.pendientes });

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_CasoDeLaNovedad_41PedidasY12EnTienda_SeLleva12YQuedan29()
        {
            // Las 41 del propio pedido están en los pendientes del almacén: no se restan dos veces
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41)), Stocks(("P1", 12, 41)));

            Assert.AreEqual(200, d.Estado);
            Assert.AreEqual("ALC", d.Almacen);
            LineaPagarTodoYServirLoQueFaltaDTO l = d.Lineas.Single();
            Assert.AreEqual(12, l.SeLleva);
            Assert.AreEqual(29, l.Queda);
            Assert.AreEqual(12, d.UnidadesSeLleva);
            Assert.AreEqual(29, d.UnidadesQuedan);
        }

        [TestMethod]
        public void Regla_LoQueEsperanOtrosPedidosDeLaTienda_NoSeLoLleva()
        {
            // 12 en la tienda, pero otra nota de entrega espera 5: a esta clienta le quedan 7
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41)), Stocks(("P1", 12, 46)));

            Assert.AreEqual(7, d.Lineas.Single().SeLleva);
            Assert.AreEqual(34, d.Lineas.Single().Queda);
        }

        [TestMethod]
        public void Regla_HayStockParaTodo_400ConElMensajeDeUsted()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 3), Linea(2, "P2", 1)), Stocks(("P1", 10, 3), ("P2", 1, 1)));

            Assert.AreEqual(400, d.Estado);
            Assert.AreEqual("Hay stock en la tienda para todo el pedido. Si hay que enviarlo por ruta, hágalo como un pedido del almacén de Algete.", d.Motivo);
        }

        [TestMethod]
        public void Regla_SinStockNingunoNiFila_QuedaTodo()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 4)), new Dictionary<string, StockTiendaProducto>());

            Assert.AreEqual(0, d.Lineas.Single().SeLleva);
            Assert.AreEqual(4, d.Lineas.Single().Queda);
        }

        [TestMethod]
        public void Regla_StockNegativo_NoDejaLlevarseNadaNiQuedarMasDeLaCantidad()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 4)), Stocks(("P1", -3, 4)));

            Assert.AreEqual(0, d.Lineas.Single().SeLleva);
            Assert.AreEqual(4, d.Lineas.Single().Queda);
        }

        [TestMethod]
        public void Regla_MismoProductoEnDosLineas_ElDisponibleLoGastanPorOrden()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(2, "P1", 5), Linea(1, "P1", 3)), Stocks(("P1", 4, 8)));

            Assert.AreEqual(3, d.Lineas.Single(l => l.NumeroOrden == 1).SeLleva, "La de antes, primero");
            Assert.AreEqual(1, d.Lineas.Single(l => l.NumeroOrden == 2).SeLleva);
            Assert.AreEqual(4, d.Lineas.Single(l => l.NumeroOrden == 2).Queda);
            CollectionAssert.AreEqual(new[] { 1, 2 }, d.Lineas.Select(l => l.NumeroOrden).ToArray());
        }

        [TestMethod]
        public void Regla_LineasQueNoCuentan_NiSeTocan()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(
                Linea(1, "P1", 41),
                Linea(2, "TXT", 1, tipo: 0),                       // texto
                Linea(3, "62400019", 1, tipo: 2),                  // portes
                Linea(4, "P2", 2, estado: 2, albaran: 700001),     // ya albaranada
                Linea(5, "P3", 2, yaFacturado: true),              // ya facturada
                Linea(6, "P4", -1)),                               // abono
                Stocks(("P1", 12, 41)));

            CollectionAssert.AreEqual(new[] { 1 }, d.Lineas.Select(l => l.NumeroOrden).ToArray());
        }

        [TestMethod]
        public void Regla_RecalculaElRecogerQueYaTenia_YLoDice()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41, recoger: 41)), Stocks(("P1", 12, 41)));

            Assert.AreEqual(41, d.Lineas.Single().RecogerAntes);
            Assert.AreEqual(29, d.Lineas.Single().Queda, "Nunca se deja a recoger lo que hay en la tienda");
        }

        [TestMethod]
        public void Regla_LineaPendiente_CuentaPeroAvisa()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41, estado: -1)), Stocks(("P1", 12, 41)));

            Assert.AreEqual(200, d.Estado);
            StringAssert.Contains(d.Avisos.Single(), "no entrará en el albarán");
        }

        [TestMethod]
        public void Regla_PedidoDeAlgete_400()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41, almacen: "ALG")), Stocks(("P1", 12, 41)));

            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "solo se puede hacer en un pedido de tienda");
        }

        [TestMethod]
        public void Regla_LineasDeDosTiendas_400()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41), Linea(2, "P2", 1, almacen: "REI")), Stocks());

            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "ALC, REI");
        }

        [TestMethod]
        public void Regla_NotaDeEntrega_400()
        {
            PedidoRecogerTienda nota = Pedido(Linea(1, "P1", 41));
            nota.NotaEntrega = true;

            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(nota, Stocks());

            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "nota de entrega");
        }

        [TestMethod]
        public void Regla_Presupuesto_400()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41, estado: -3)), Stocks());

            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "presupuesto");
        }

        [TestMethod]
        public void Regla_TodoConPickingOAlbaran_400SinLineas()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41, picking: 123)), Stocks());

            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "no tiene líneas de producto pendientes");
        }

        [TestMethod]
        public void Regla_SinPedido_404()
        {
            Assert.AreEqual(404, ReglaRecogerTienda.Decidir(null, Stocks()).Estado);
        }

        [TestMethod]
        public void Regla_LineaPropiaConPicking_GastaPrimeroElDisponible()
        {
            // 10 en la tienda; el propio pedido tiene 4 del mismo producto ya con picking: a la viva le quedan 6
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 4, picking: 77), Linea(2, "P1", 8)), Stocks(("P1", 10, 12)));

            Assert.AreEqual(6, d.Lineas.Single().SeLleva);
            Assert.AreEqual(2, d.Lineas.Single().Queda);
        }

        [TestMethod]
        public void Regla_MotivoRutaNota()
        {
            Assert.IsNull(ReglaRecogerTienda.MotivoRutaNota("16"));
            StringAssert.Contains(ReglaRecogerTienda.MotivoRutaNota(null), "no tiene ruta");
            StringAssert.Contains(ReglaRecogerTienda.MotivoRutaNota("ALC "), "recogida en tienda");
            StringAssert.Contains(ReglaRecogerTienda.MotivoRutaNota("AM"), "recogida en tienda");
        }

        [TestMethod]
        public void Regla_RecogerTrasCambiarCantidad_NuncaMasQueLaCantidad()
        {
            Assert.AreEqual(20, ReglaRecogerTienda.RecogerTrasCambiarCantidad(29, 20, yaFacturado: false), "Baja la cantidad por debajo");
            Assert.AreEqual(29, ReglaRecogerTienda.RecogerTrasCambiarCantidad(29, 50, yaFacturado: false), "Sube la cantidad: no se toca");
            Assert.AreEqual(0, ReglaRecogerTienda.RecogerTrasCambiarCantidad(29, 0, yaFacturado: false));
            Assert.AreEqual(0, ReglaRecogerTienda.RecogerTrasCambiarCantidad(0, 20, yaFacturado: false));
            Assert.AreEqual(29, ReglaRecogerTienda.RecogerTrasCambiarCantidad(29, 20, yaFacturado: true), "Ya facturada: no se toca");
        }

        [TestMethod]
        public void Regla_EntregaGuardada_SeLeeDelRastro()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "P1", 41)), Stocks(("P1", 12, 41)));
            string json = ReglaRecogerTienda.RastroNuevo(d, EntregasLoQueFalta.RUTA, "16", null);

            EntregaGuardadaRecogerTienda leida = ReglaRecogerTienda.LeerEntregaGuardada(json);

            Assert.AreEqual(EntregasLoQueFalta.RUTA, leida.Entrega);
            Assert.AreEqual("16", leida.RutaNota);
            Assert.AreEqual("ALC", leida.Almacen);
            Assert.AreEqual(29, (int)JObject.Parse(json)["UnidadesQuedan"]);
            Assert.IsNull(ReglaRecogerTienda.LeerEntregaGuardada("no es json"));
            Assert.IsNull(ReglaRecogerTienda.LeerEntregaGuardada("{\"Entrega\":\"Otra\"}"));
        }

        [TestMethod]
        public void Normalizar_Entrega()
        {
            Assert.AreEqual(EntregasLoQueFalta.RUTA, EntregasLoQueFalta.Normalizar(" ruta "));
            Assert.AreEqual(EntregasLoQueFalta.RECOGE_EN_TIENDA, EntregasLoQueFalta.Normalizar("recogeentienda"));
            Assert.IsNull(EntregasLoQueFalta.Normalizar("Agencia"));
        }

        // ---------- El servicio ----------

        private IRepositorioRecogerTienda repo;
        private ModoNotaEntregaAutomatica modo;

        [TestInitialize]
        public void Setup()
        {
            repo = A.Fake<IRepositorioRecogerTienda>();
            modo = ModoNotaEntregaAutomatica.Encendido;
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns(Pedido(Linea(1, "P1", 41), Linea(2, "P2", 2)));
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALC")).Returns(Stocks(("P1", 12, 41), ("P2", 5, 2)));
            A.CallTo(() => repo.LeerRutaFicha("1", "99001", "0")).Returns("16");
            A.CallTo(() => repo.LeerProximaLlegada("ALG", "ALC")).Returns(new DateTime(2026, 12, 14));
            // Novedad 1711: lo que falta (29 de P1) está en Algete: la siguiente reposición, como siempre
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG")).Returns(Stocks(("P1", 100, 10)));
        }

        private ServicioPagarTodoYServirLoQueFalta Servicio() => new ServicioPagarTodoYServirLoQueFalta(repo, () => modo);

        private static PeticionPagarTodoYServirLoQueFaltaDTO Peticion(string entrega, bool? ensayo = null)
            => new PeticionPagarTodoYServirLoQueFaltaDTO { Entrega = entrega, Ensayo = ensayo };

        [TestMethod]
        public async Task Servicio_EnsayoPorDefecto_NoEscribe_YDiceQueSeLlevaYQueQueda()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda"), TIENDAS, "NUEVAVISION\\Prueba");

            Assert.AreEqual(200, r.Estado);
            Assert.IsTrue(r.Datos.Ensayo);
            Assert.AreEqual("Alcobendas", r.Datos.Tienda);
            Assert.AreEqual(new DateTime(2026, 12, 14), r.Datos.LlegadaEstimada);
            Assert.AreEqual(14, r.Datos.UnidadesSeLleva);
            Assert.AreEqual(29, r.Datos.UnidadesQuedan);
            StringAssert.Contains(r.Datos.Mensaje, "Se facturará y se cobrará todo el pedido 900001");
            StringAssert.Contains(r.Datos.Mensaje, "P1: se lleva 12 de 41; quedan 29.");
            StringAssert.Contains(r.Datos.Mensaje, "P2: se lleva las 2.");
            StringAssert.Contains(r.Datos.Mensaje, "lo recogerá en la tienda de Alcobendas");
            StringAssert.Contains(r.Datos.Mensaje, "14/12/2026");
            StringAssert.Contains(r.Datos.Mensaje, "¿Continuar?");
            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
            A.CallTo(() => repo.LeerRutaFicha(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_DeVerdadRecogeEnTienda_EscribeLasLineasYElRastroConLaEntrega()
        {
            string nuevo = null;
            List<LineaPagarTodoYServirLoQueFaltaDTO> escritas = null;
            A.CallTo(() => repo.Guardar("1", PEDIDO, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, "NUEVAVISION\\Prueba",
                    "Empresa 1 · pedido 900001", A<string>._))
                .Invokes((string e, int p, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> l, string u, string a, string n) => { escritas = l.ToList(); nuevo = n; })
                .Returns(Task.CompletedTask);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", false), TIENDAS, "NUEVAVISION\\Prueba");

            Assert.AreEqual(200, r.Estado);
            Assert.IsFalse(r.Datos.Ensayo);
            StringAssert.StartsWith(r.Datos.Mensaje, "Hecho:");
            Assert.AreEqual(2, escritas.Count, "Todas las vivas: la que se lleva entera queda con Recoger 0");
            Assert.AreEqual(29, escritas.Single(l => l.NumeroOrden == 1).Queda);
            Assert.AreEqual(0, escritas.Single(l => l.NumeroOrden == 2).Queda);
            EntregaGuardadaRecogerTienda guardada = ReglaRecogerTienda.LeerEntregaGuardada(nuevo);
            Assert.AreEqual(EntregasLoQueFalta.RECOGE_EN_TIENDA, guardada.Entrega);
            Assert.AreEqual("ALC", guardada.Almacen);
        }

        [TestMethod]
        public async Task Servicio_PorRuta_ConLaRutaDeLaFicha()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta"), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            Assert.AreEqual("16", r.Datos.RutaNota);
            Assert.IsNull(r.Datos.LlegadaEstimada);
            StringAssert.Contains(r.Datos.Mensaje, "se le enviará por ruta (16) desde Algete en cuanto haya stock de todo");
            A.CallTo(() => repo.LeerProximaLlegada(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_PorRuta_FichaConRutaDeRecogida_400()
        {
            A.CallTo(() => repo.LeerRutaFicha("1", "99001", "0")).Returns("ALC");

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta", false), TIENDAS, "u");

            Assert.AreEqual(400, r.Estado);
            StringAssert.Contains(r.Motivo, "recogida en tienda");
            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_RecogeEnTiendaSinCalendario_AvisaQueNaceSinFecha()
        {
            A.CallTo(() => repo.LeerProximaLlegada("ALG", "ALC")).Returns((DateTime?)null);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda"), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            StringAssert.Contains(r.Datos.Avisos.Single(), "sin fecha");
        }

        [TestMethod]
        public async Task Servicio_HayStockParaTodo_400()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALC")).Returns(Stocks(("P1", 50, 41), ("P2", 5, 2)));

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta", false), TIENDAS, "u");

            Assert.AreEqual(400, r.Estado);
            Assert.AreEqual(ReglaRecogerTienda.MENSAJE_HAY_STOCK, r.Motivo);
        }

        [TestMethod]
        public async Task Servicio_SinPermiso_403_SinLeerNada()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta"), VENDEDOR, "u");

            Assert.AreEqual(403, r.Estado);
            A.CallTo(() => repo.LeerPedido(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_SinEntrega_400()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Agencia"), TIENDAS, "u");

            Assert.AreEqual(400, r.Estado);
            Assert.AreEqual(ReglaRecogerTienda.MOTIVO_ENTREGA, r.Motivo);
        }

        [TestMethod]
        public async Task Servicio_NotaAutomaticaApagadaOEnSombra_400()
        {
            modo = ModoNotaEntregaAutomatica.Sombra;

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta"), TIENDAS, "u");

            Assert.AreEqual(400, r.Estado);
            Assert.AreEqual(ReglaRecogerTienda.MOTIVO_NOTA_APAGADA, r.Motivo);
        }

        [TestMethod]
        public async Task Servicio_PedidoQueNoExiste_404()
        {
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns((PedidoRecogerTienda)null);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta"), TIENDAS, "u");

            Assert.AreEqual(404, r.Estado);
        }

        [TestMethod]
        public async Task Servicio_LaLineaCambiaAlEscribir_409PedidoCambiado()
        {
            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .Throws(new PedidoRecogerTiendaCambiadoException("La línea 1 del pedido 900001 ha cambiado mientras tanto."));

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", false), TIENDAS, "u");

            Assert.AreEqual(409, r.Estado);
            Assert.AreEqual(ServicioPagarTodoYServirLoQueFalta.CODIGO_PEDIDO_CAMBIADO, r.Codigo);
        }

        // ---------- El controlador ----------

        private PedidosVentaRecogerTiendaController Controlador(ClaimsPrincipal usuario) => new PedidosVentaRecogerTiendaController
        {
            Repositorio = repo,
            ModoNotaEntrega = () => modo,
            User = usuario
        };

        private static HttpStatusCode Estado(IHttpActionResult r)
        {
            if (r is OkNegotiatedContentResult<ResultadoPagarTodoYServirLoQueFaltaDTO>)
            {
                return HttpStatusCode.OK;
            }
            return (HttpStatusCode)r.GetType().GetProperty("StatusCode").GetValue(r);
        }

        [TestMethod]
        public async Task Controlador_SinEnsayo_EsEnsayo()
        {
            IHttpActionResult r = await Controlador(TIENDAS).PostPagarTodoYServirLoQueFalta("1", PEDIDO, Peticion("RecogeEnTienda"));

            var ok = (OkNegotiatedContentResult<ResultadoPagarTodoYServirLoQueFaltaDTO>)r;
            Assert.IsTrue(ok.Content.Ensayo);
            Assert.AreEqual(29, ok.Content.Lineas.Single(l => l.NumeroOrden == 1).Queda);
        }

        [TestMethod]
        public async Task Controlador_HayStockParaTodo_400()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALC")).Returns(Stocks(("P1", 50, 41), ("P2", 5, 2)));

            IHttpActionResult r = await Controlador(TIENDAS).PostPagarTodoYServirLoQueFalta("1", PEDIDO, Peticion("Ruta"));

            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(r));
        }

        [TestMethod]
        public async Task Controlador_Vendedor_403_YConflicto_409()
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await Controlador(VENDEDOR).PostPagarTodoYServirLoQueFalta("1", PEDIDO, Peticion("Ruta"))));

            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .Throws(new PedidoRecogerTiendaCambiadoException("cambiado"));
            Assert.AreEqual(HttpStatusCode.Conflict,
                Estado(await Controlador(TIENDAS).PostPagarTodoYServirLoQueFalta("1", PEDIDO, Peticion("RecogeEnTienda", false))));
        }

        [TestMethod]
        public async Task Controlador_RegistroNestoViejo_SoloDireccionEInformatica()
        {
            var controlador = Controlador(TIENDAS);
            controlador.LeerRecogerNestoViejo = dias => Task.FromResult(new List<RecogerNestoViejoDTO>());
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await controlador.GetRecogerNestoViejo()));

            int pedidos = 0;
            var direccion = Controlador(Usuario(Constantes.GruposSeguridad.DIRECCION));
            direccion.LeerRecogerNestoViejo = dias =>
            {
                pedidos = dias;
                return Task.FromResult(new List<RecogerNestoViejoDTO> { new RecogerNestoViejoDTO { Resultado = "Sombra" } });
            };
            var ok = (OkNegotiatedContentResult<List<RecogerNestoViejoDTO>>)await direccion.GetRecogerNestoViejo(9999);
            Assert.AreEqual(1, ok.Content.Count);
            Assert.AreEqual(365, pedidos, "Como mucho un año");
        }

        [TestMethod]
        public void Controlador_Rutas()
        {
            var metodo = typeof(PedidosVentaRecogerTiendaController).GetMethod(nameof(PedidosVentaRecogerTiendaController.PostPagarTodoYServirLoQueFalta));
            var ruta = (RouteAttribute)metodo.GetCustomAttributes(typeof(RouteAttribute), false).Single();
            var prefijo = (RoutePrefixAttribute)typeof(PedidosVentaRecogerTiendaController).GetCustomAttributes(typeof(RoutePrefixAttribute), false).Single();
            Assert.AreEqual("api/PedidosVenta/{empresa}/{pedido:int}/PagarTodoYServirLoQueFalta", prefijo.Prefix + "/" + ruta.Template);
            Assert.IsTrue(typeof(PedidosVentaRecogerTiendaController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Any());
        }
    }
}
