using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1711 (pedido 933411 de la tienda de Reina, 17/12/26; Carlos: «hay que cambiar el mensaje, no puede dar esa fecha»). «Pagar todo
    /// y servir lo que falta» con «Recoge en tienda» prometía la siguiente reposición de Algete (18/12) también para el 43951, que no tenía
    /// stock en ningún almacén y solo estaba en pedidos de compra (24/12 y 27/12). Las cantidades y las compras son inventadas.
    /// </summary>
    [TestClass]
    public class LoQueFaltaEnAlgeteTests
    {
        private const int PEDIDO = 933411;
        private static readonly DateTime HOY = new DateTime(2026, 12, 17);
        private static readonly DateTime REPOSICION = new DateTime(2026, 12, 18);

        private static readonly ClaimsPrincipal TIENDAS = new ClaimsPrincipal(new ClaimsIdentity(new List<Claim>
        {
            new Claim(ClaimTypes.Name, "NUEVAVISION\\Prueba"),
            new Claim(ClaimTypes.Role, "NUEVAVISION\\" + Constantes.GruposSeguridad.TIENDAS)
        }, "prueba"));

        private IRepositorioRecogerTienda repo;
        private List<Exception> registradas;

        private static LineaRecogerTienda Linea(int orden, string producto, short cantidad) => new LineaRecogerTienda
        {
            NumeroOrden = orden, TipoLinea = 1, Producto = producto, Texto = "Producto " + producto, Cantidad = cantidad, Estado = 1,
            Picking = 0, Almacen = "REI"
        };

        private static Dictionary<string, StockTiendaProducto> Stocks(params (string producto, int stock, int pendientes)[] filas)
            => filas.ToDictionary(f => ReglaRecogerTienda.Clave(f.producto), f => new StockTiendaProducto { Stock = f.stock, PendientesAlmacen = f.pendientes });

        private static LineaCompraEnElAire Compra(int pedido, DateTime? llegada, int cantidad, DateTime? fechaPedido = null)
            => new LineaCompraEnElAire { Empresa = "1", Pedido = pedido, Proveedor = "P", FechaRecepcion = llegada, Cantidad = cantidad, FechaPedido = fechaPedido ?? new DateTime(2026, 12, 1) };

        [TestInitialize]
        public void Setup()
        {
            registradas = new List<Exception>();
            repo = A.Fake<IRepositorioRecogerTienda>();
            // En la tienda no hay nada de los tres: quedan todos
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns(new PedidoRecogerTienda
            {
                Empresa = "1", Numero = PEDIDO, Cliente = "99001", Contacto = "0", Ruta = "REI",
                Lineas = new List<LineaRecogerTienda> { Linea(1, "40000", 1), Linea(2, "43748", 2), Linea(3, "40400", 1), Linea(4, "43951", 3) }
            });
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "REI"))
                .Returns(Stocks(("40000", 5, 1), ("43748", 0, 2), ("40400", 0, 1), ("43951", 0, 3)));
            A.CallTo(() => repo.LeerProximaLlegada("ALG", "REI")).Returns(REPOSICION);
            // En Algete: los dos primeros sí; el 43951 en ningún almacén
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG"))
                .Returns(Stocks(("43748", 10, 3), ("40400", 4, 0), ("43951", 0, 0)));
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).Returns(new Dictionary<string, List<LineaCompraEnElAire>>
            {
                ["43951"] = new List<LineaCompraEnElAire> { Compra(221300, new DateTime(2026, 12, 27), 6), Compra(221250, new DateTime(2026, 12, 24), 6) }
            });
        }

        private ServicioPagarTodoYServirLoQueFalta Servicio() => new ServicioPagarTodoYServirLoQueFalta(repo, () => ModoNotaEntregaAutomatica.Encendido)
        {
            Hoy = () => HOY,
            Confirmaciones = () => new Dictionary<string, DateTime>(),
            Registrar = ex => registradas.Add(ex)
        };

        private async Task<ResultadoPagarTodoYServirLoQueFaltaDTO> Ensayo()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO,
                new PeticionPagarTodoYServirLoQueFaltaDTO { Entrega = "RecogeEnTienda" }, TIENDAS, "u");
            Assert.AreEqual(200, r.Estado, r.Motivo);
            return r.Datos;
        }

        [TestMethod]
        public async Task CasoReal933411_DosConStockEnAlgeteYUnoSoloConCompra_NoPrometeLaReposicionParaElDeCompra()
        {
            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje,
                "Lo que falta lo recogerá en la tienda de Reina:\r\n" +
                "  · 43748 y 40400: le llegarán en la siguiente reposición de Algete a Reina (prevista el 18/12/2026).\r\n" +
                "  · 43951: sin stock en Algete, pendiente de compra; llegada a Algete prevista hacia el 24/12/2026 (fecha aproximada) y, " +
                "después, a Reina en la siguiente reposición.\r\n");
            Assert.IsNull(r.LlegadaEstimada, "No se puede prometer el 18/12 si el 43951 no llega ese día");
            Assert.AreEqual(REPOSICION, r.ProximaReposicion);
            Assert.IsTrue(r.HayPendienteDeCompra);
            LineaPagarTodoYServirLoQueFaltaDTO l = r.Lineas.Single(x => x.Producto == "43951");
            Assert.AreEqual(false, l.EnAlgete);
            Assert.IsTrue(l.PendienteDeCompra);
            Assert.AreEqual(new DateTime(2026, 12, 24), l.LlegadaCompraAlgete);
            Assert.AreEqual(true, r.Lineas.Single(x => x.Producto == "43748").EnAlgete);
            Assert.IsNull(r.Lineas.Single(x => x.Producto == "40000").EnAlgete, "Se lo lleva: no aplica");
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>.That.Matches(p => p.SequenceEqual(new[] { "43951" }))))
                .MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public async Task CasoReal933411_DeVerdad_ElRastroGuardaLoPendienteDeCompraYElMensajeSeSepara()
        {
            string nuevo = null;
            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .Invokes((string e, int p, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> l, string u, string a, string n) => nuevo = n)
                .Returns(Task.CompletedTask);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO,
                new PeticionPagarTodoYServirLoQueFaltaDTO { Entrega = "RecogeEnTienda", Ensayo = false }, TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            StringAssert.Contains(r.Datos.Mensaje, "reposición.\r\nAhora cree el albarán");
            EntregaGuardadaRecogerTienda guardada = ReglaRecogerTienda.LeerEntregaGuardada(nuevo);
            Assert.AreEqual(true, guardada.AlgeteComprobado);
            Assert.AreEqual("43951", guardada.PendientesCompra.Single().Producto);
            Assert.AreEqual(new DateTime(2026, 12, 24), guardada.PendientesCompra.Single().LlegadaCompra);
            Assert.AreEqual(JTokenType.Null, JObject.Parse(nuevo)["LlegadaEstimada"].Type, "Sin la fecha de la reposición: no llega todo ese día");
        }

        [TestMethod]
        public async Task SinNingunaCompra_PendienteDeCompraSinFechaPrevista()
        {
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).Returns(new Dictionary<string, List<LineaCompraEnElAire>>());

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje, "  · 43951: sin stock en Algete, pendiente de compra y sin fecha prevista.");
            Assert.IsFalse(r.Mensaje.Contains("24/12"));
            Assert.IsNull(r.LlegadaEstimada);
        }

        [TestMethod]
        public async Task CompraDeMasDeSeisMeses_NoDaFecha()
        {
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).Returns(new Dictionary<string, List<LineaCompraEnElAire>>
            {
                ["43951"] = new List<LineaCompraEnElAire> { Compra(213727, new DateTime(2026, 12, 24), 6, fechaPedido: new DateTime(2024, 11, 5)) }
            });

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje, "  · 43951: sin stock en Algete, pendiente de compra y sin fecha prevista.");
            Assert.IsNull(r.Lineas.Single(x => x.Producto == "43951").LlegadaCompraAlgete);
        }

        [TestMethod]
        public async Task TodoConStockEnAlgete_ElMensajeEsExactamenteElDeAntes()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG"))
                .Returns(Stocks(("43748", 10, 3), ("40400", 4, 0), ("43951", 3, 0)));

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            Assert.AreEqual(
                "Se facturará y se cobrará todo el pedido 933411, pero hoy se entregan 1 unidades y quedan 6 por servir:\r\n" +
                "  · 40000: se lleva las 1.\r\n  · 43748: se lleva 0 de 2; quedan 2.\r\n  · 40400: se lleva 0 de 1; quedan 1.\r\n" +
                "  · 43951: se lleva 0 de 3; quedan 3.\r\n" +
                "Lo que falta lo recogerá en la tienda de Reina: le llegará en la siguiente reposición de Algete a Reina (prevista el 18/12/2026).\r\n" +
                "Al crear el albarán se hará la nota de entrega con lo que falta. ¿Continuar?", r.Mensaje);
            Assert.AreEqual(REPOSICION, r.LlegadaEstimada);
            Assert.IsFalse(r.HayPendienteDeCompra);
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task TodoConStockEnAlgete_DeVerdad_ElHechoEsElDeAntes()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG"))
                .Returns(Stocks(("43748", 10, 3), ("40400", 4, 0), ("43951", 3, 0)));

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO,
                new PeticionPagarTodoYServirLoQueFaltaDTO { Entrega = "RecogeEnTienda", Ensayo = false }, TIENDAS, "u");

            Assert.AreEqual("Hecho: en el pedido 933411 quedan 6 unidades por servir. Lo que falta lo recogerá en la tienda de Reina: le llegará en " +
                "la siguiente reposición de Algete a Reina (prevista el 18/12/2026). Ahora cree el albarán y la factura como siempre: se cobra todo " +
                "y se entrega lo que hay.", r.Datos.Mensaje);
        }

        [TestMethod]
        public async Task NadaConStockEnAlgete_TodoPendienteDeCompra()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG")).Returns(new Dictionary<string, StockTiendaProducto>());
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).Returns(new Dictionary<string, List<LineaCompraEnElAire>>
            {
                ["43748"] = new List<LineaCompraEnElAire> { Compra(221250, new DateTime(2026, 12, 24), 10) },
                ["43951"] = new List<LineaCompraEnElAire> { Compra(221250, new DateTime(2026, 12, 24), 6) }
            });

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje,
                "Lo que falta lo recogerá en la tienda de Reina:\r\n" +
                "  · 43748 y 43951: sin stock en Algete, pendientes de compra; llegada a Algete prevista hacia el 24/12/2026 (fecha aproximada) " +
                "y, después, a Reina en la siguiente reposición.\r\n" +
                "  · 40400: sin stock en Algete, pendiente de compra y sin fecha prevista.\r\n");
            Assert.IsFalse(r.Mensaje.Contains("18/12"), "Nada llega en la siguiente reposición");
            Assert.IsNull(r.LlegadaEstimada);
        }

        [TestMethod]
        public async Task FallaLaLecturaDelStockDeAlgete_NoPrometeFechaNiBloquea()
        {
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG")).Throws(new InvalidOperationException("sin BD"));

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje, "Lo que falta lo recogerá en la tienda de Reina: le llegará en una reposición de Algete a Reina, sin " +
                "fecha prevista (no se ha podido comprobar el stock de Algete).");
            Assert.IsFalse(r.Mensaje.Contains("18/12"));
            Assert.IsNull(r.LlegadaEstimada);
            Assert.AreEqual(REPOSICION, r.ProximaReposicion);
            CollectionAssert.Contains(r.Avisos, ReglaLoQueFaltaEnAlgete.AVISO_SIN_STOCK_ALGETE);
            Assert.AreEqual(1, registradas.Count);
            StringAssert.Contains(registradas[0].Message, "stock de Algete");
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FallaLaLecturaDeLasCompras_SinFechaParaLoDeCompraYLoDemasComoSiempre()
        {
            A.CallTo(() => repo.LeerComprasAlgete(A<IEnumerable<string>>._)).Throws(new InvalidOperationException("sin BD"));

            ResultadoPagarTodoYServirLoQueFaltaDTO r = await Ensayo();

            StringAssert.Contains(r.Mensaje, "  · 43748 y 40400: le llegarán en la siguiente reposición de Algete a Reina (prevista el 18/12/2026).");
            StringAssert.Contains(r.Mensaje, "  · 43951: sin stock en Algete, pendiente de compra y sin fecha prevista.");
            CollectionAssert.Contains(r.Avisos, ReglaLoQueFaltaEnAlgete.AVISO_SIN_COMPRAS);
            Assert.AreEqual(1, registradas.Count);
        }

        // ---------- La regla, pura ----------

        [TestMethod]
        public void LlegadaCompra_LaPrimeraFechaQueCubreLoQueFalta_SinLasPasadas()
        {
            var compras = new List<LineaCompraEnElAire>
            {
                Compra(1, new DateTime(2026, 12, 10), 50), // ya pasó: no se promete
                Compra(2, new DateTime(2026, 12, 24), 2),
                Compra(3, new DateTime(2026, 12, 27), 5),
                Compra(4, null, 50)
            };

            Assert.AreEqual(new DateTime(2026, 12, 24), ReglaLoQueFaltaEnAlgete.LlegadaCompra(compras, 2, HOY, null));
            Assert.AreEqual(new DateTime(2026, 12, 27), ReglaLoQueFaltaEnAlgete.LlegadaCompra(compras, 3, HOY, null), "Con 2 el 24 no llega");
            Assert.IsNull(ReglaLoQueFaltaEnAlgete.LlegadaCompra(compras, 8, HOY, null), "Lo que viene con fecha no cubre lo que falta");
        }

        [TestMethod]
        public void HayStockEnAlgete_ElCriterioDeColorStock()
        {
            Assert.IsTrue(ReglaLoQueFaltaEnAlgete.HayStockEnAlgete(new StockTiendaProducto { Stock = 10, PendientesAlmacen = 8 }, 2));
            Assert.IsFalse(ReglaLoQueFaltaEnAlgete.HayStockEnAlgete(new StockTiendaProducto { Stock = 10, PendientesAlmacen = 9 }, 2),
                "Lo pendiente de otros pedidos de Algete va antes");
            Assert.IsFalse(ReglaLoQueFaltaEnAlgete.HayStockEnAlgete(null, 1));
        }

        [TestMethod]
        public void AvisoNota_EleccionAnterior_ElDeSiempre()
        {
            var guardada = new EntregaGuardadaRecogerTienda { Entrega = EntregasLoQueFalta.RECOGE_EN_TIENDA, Almacen = "REI" };

            Assert.IsNull(ReglaLoQueFaltaEnAlgete.AvisoNota("REI", new[] { "43951" }, guardada, REPOSICION, "SIN FECHA"));
        }

        [TestMethod]
        public void AvisoNota_TodoConStock_ElDeSiempre()
        {
            var guardada = new EntregaGuardadaRecogerTienda { Entrega = EntregasLoQueFalta.RECOGE_EN_TIENDA, Almacen = "REI", AlgeteComprobado = true };

            Assert.IsNull(ReglaLoQueFaltaEnAlgete.AvisoNota("REI", new[] { "43748" }, guardada, REPOSICION, "SIN FECHA"));
        }

        [TestMethod]
        public void AvisoNota_CasoReal_SeparaLoDeCompra()
        {
            var guardada = new EntregaGuardadaRecogerTienda
            {
                Entrega = EntregasLoQueFalta.RECOGE_EN_TIENDA, Almacen = "REI", AlgeteComprobado = true,
                PendientesCompra = new List<PendienteCompraRecogerTienda> { new PendienteCompraRecogerTienda { Producto = "43951", LlegadaCompra = new DateTime(2026, 12, 24) } }
            };

            string aviso = ReglaLoQueFaltaEnAlgete.AvisoNota("REI", new[] { "43748 ", "40400", "43951" }, guardada, REPOSICION, "SIN FECHA");

            Assert.AreEqual("SE RECOGE EN LA TIENDA DE REINA: 43748 y 40400 llegan en la reposición de Algete del 18/12/2026 (prevista). " +
                "43951: NO HAY STOCK EN ALGETE, pendiente de compra (llegada a Algete hacia el 24/12/2026, aproximada); después irá a la tienda en " +
                "una reposición.", aviso);
        }

        [TestMethod]
        public void AvisoNota_SinComprobar_SinFechaPrevista()
        {
            var guardada = new EntregaGuardadaRecogerTienda { Entrega = EntregasLoQueFalta.RECOGE_EN_TIENDA, Almacen = "REI", AlgeteComprobado = false };

            string aviso = ReglaLoQueFaltaEnAlgete.AvisoNota("REI", new[] { "43951" }, guardada, REPOSICION, "SIN FECHA");

            Assert.AreEqual("SE RECOGE EN LA TIENDA DE REINA: llega en una reposición de Algete (no se pudo comprobar el stock de Algete: sin fecha " +
                "prevista).", aviso);
        }
    }
}
