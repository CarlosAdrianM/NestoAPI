using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Modos = NestoAPI.Models.Constantes.Pedidos.ModosServicio;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1711 (Carlos 17/12/26), pedido 933411 de Reina: el 33253 tenía stock en la tienda pero la clienta no se lo llevaba; tuvieron que
    /// escribir «recoger» a mano en Nesto viejo. «No se lo lleva hoy» en «Pagar todo y servir lo que falta». Datos inventados (salvo las
    /// referencias del caso).
    /// </summary>
    [TestClass]
    public class NoSeLlevaHoyTests
    {
        private const int PEDIDO = 933411;

        private static readonly ClaimsPrincipal TIENDAS = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "NUEVAVISION\\Prueba"), new Claim(ClaimTypes.Role, "NUEVAVISION\\" + Constantes.GruposSeguridad.TIENDAS)
        }, "prueba"));

        private static LineaRecogerTienda Linea(int orden, string producto, short cantidad, int? albaran = null)
            => new LineaRecogerTienda
            {
                NumeroOrden = orden, TipoLinea = 1, Producto = producto, Texto = "Producto " + producto, Cantidad = cantidad,
                Estado = (short)(albaran.HasValue ? 2 : 1), Picking = 0, Albaran = albaran, Almacen = "REI"
            };

        private static PedidoRecogerTienda Pedido(params LineaRecogerTienda[] lineas) => new PedidoRecogerTienda
        {
            Empresa = "1", Numero = PEDIDO, Cliente = "99001", Contacto = "0", Ruta = "REI", Lineas = lineas.ToList()
        };

        private static Dictionary<string, StockTiendaProducto> Stocks(params (string producto, int stock, int pendientes)[] filas)
            => filas.ToDictionary(f => ReglaRecogerTienda.Clave(f.producto), f => new StockTiendaProducto { Stock = f.stock, PendientesAlmacen = f.pendientes });

        private static List<LineaNoSeLlevaHoyDTO> No(params (int orden, int? unidades)[] filas)
            => filas.Select(f => new LineaNoSeLlevaHoyDTO { NumeroOrden = f.orden, Unidades = f.unidades }).ToList();

        // El caso: 33253 con stock (2 de 2) y 43951 sin stock (0 de 1)
        private static PedidoRecogerTienda Caso() => Pedido(Linea(1, "33253", 2), Linea(2, "43951", 1));
        private static Dictionary<string, StockTiendaProducto> StocksCaso() => Stocks(("33253", 5, 2), ("43951", 0, 1));

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_SinLaLista_ExactamenteLoDeAntes()
        {
            DecisionRecogerTienda antes = ReglaRecogerTienda.Decidir(Caso(), StocksCaso());
            DecisionRecogerTienda nula = ReglaRecogerTienda.Decidir(Caso(), StocksCaso(), null);
            DecisionRecogerTienda vacia = ReglaRecogerTienda.Decidir(Caso(), StocksCaso(), new List<LineaNoSeLlevaHoyDTO>());

            foreach (DecisionRecogerTienda d in new[] { nula, vacia })
            {
                CollectionAssert.AreEqual(antes.Lineas.Select(l => (l.NumeroOrden, l.SeLleva, l.Queda)).ToList(),
                    d.Lineas.Select(l => (l.NumeroOrden, l.SeLleva, l.Queda)).ToList());
                Assert.AreEqual(0, d.UnidadesNoSeLleva);
                Assert.IsTrue(d.Lineas.All(l => l.Falta == l.Queda));
                Assert.AreEqual(0, d.NoSeLlevaPedido.Count);
            }
            Assert.AreEqual(2, antes.Lineas.Single(l => l.NumeroOrden == 1).SeLleva);
        }

        [TestMethod]
        public void Regla_CasoDe933411_LaLineaEnteraSeQueda_YSeDistingueDeLoQueFalta()
        {
            DecisionRecogerTienda d = ReglaRecogerTienda.Decidir(Caso(), StocksCaso(), No((1, null)));

            Assert.AreEqual(200, d.Estado);
            LineaPagarTodoYServirLoQueFaltaDTO l1 = d.Lineas.Single(l => l.NumeroOrden == 1);
            Assert.AreEqual(0, l1.SeLleva);
            Assert.AreEqual(2, l1.Queda);
            Assert.AreEqual(2, l1.NoSeLleva, "Tenía stock: no se lo lleva");
            Assert.AreEqual(0, l1.Falta);
            LineaPagarTodoYServirLoQueFaltaDTO l2 = d.Lineas.Single(l => l.NumeroOrden == 2);
            Assert.AreEqual(1, l2.Falta);
            Assert.AreEqual(0, l2.NoSeLleva);
            Assert.AreEqual(2, d.NoSeLlevaPedido.Single().Unidades, "Sin unidades = la línea entera");
        }

        [TestMethod]
        public void Regla_Unidades_NoSeCuentaDosVeces_QuedaElMaximo()
        {
            // 5 pedidas, 2 en la tienda: faltan 3
            PedidoRecogerTienda p = Pedido(Linea(1, "P1", 5));
            Dictionary<string, StockTiendaProducto> s = Stocks(("P1", 2, 5));

            LineaPagarTodoYServirLoQueFaltaDTO cuatro = ReglaRecogerTienda.Decidir(p, s, No((1, 4))).Lineas.Single();
            Assert.AreEqual(4, cuatro.Queda);
            Assert.AreEqual(1, cuatro.NoSeLleva);
            Assert.AreEqual(3, cuatro.Falta);
            Assert.AreEqual(1, cuatro.SeLleva);

            LineaPagarTodoYServirLoQueFaltaDTO dos = ReglaRecogerTienda.Decidir(p, s, No((1, 2))).Lineas.Single();
            Assert.AreEqual(3, dos.Queda, "Las 2 que no se lleva ya están entre las 3 que faltan");
            Assert.AreEqual(0, dos.NoSeLleva);
        }

        [TestMethod]
        public void Regla_StockParaTodo_ConAlgoMarcado_NoDaEl400()
        {
            DecisionRecogerTienda sin = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "33253", 2)), Stocks(("33253", 5, 2)));
            DecisionRecogerTienda con = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "33253", 2)), Stocks(("33253", 5, 2)), No((1, 1)));

            Assert.AreEqual(400, sin.Estado);
            Assert.AreEqual(200, con.Estado);
            Assert.AreEqual(1, con.UnidadesNoSeLleva);
        }

        [TestMethod]
        public void Regla_Validacion_LineasYUnidades_400DeUsted()
        {
            PedidoRecogerTienda p = Pedido(Linea(1, "33253", 2), Linea(3, "P9", 1, albaran: 700001));

            Assert.AreEqual("La línea 7 no es una línea de producto pendiente de este pedido (sin picking ni albarán): no se puede marcar como " +
                "«No se lo lleva hoy». Recargue el pedido y vuelva a intentarlo.", ReglaRecogerTienda.Decidir(p, StocksCaso(), No((7, null))).Motivo);
            Assert.AreEqual(400, ReglaRecogerTienda.Decidir(p, StocksCaso(), No((3, null))).Estado, "Con albarán no es viva");
            Assert.AreEqual("En la línea 1 (33253) indique entre 1 y 2 unidades que no se lleva hoy.",
                ReglaRecogerTienda.Decidir(p, StocksCaso(), No((1, 3))).Motivo);
            Assert.AreEqual(400, ReglaRecogerTienda.Decidir(p, StocksCaso(), No((1, 0))).Estado);
            Assert.AreEqual("La línea 1 (33253) está dos veces en «No se lo lleva hoy».",
                ReglaRecogerTienda.Decidir(p, StocksCaso(), No((1, 1), (1, 1))).Motivo);
        }

        [TestMethod]
        public void Regla_NadaPorRuta_SoloSiHayStockDeTodo()
        {
            DecisionRecogerTienda todoConStock = ReglaRecogerTienda.Decidir(Pedido(Linea(1, "33253", 2)), Stocks(("33253", 5, 2)), No((1, null)));
            DecisionRecogerTienda conFalta = ReglaRecogerTienda.Decidir(Caso(), StocksCaso(), No((1, null)));

            Assert.AreEqual(ReglaRecogerTienda.MENSAJE_NADA_POR_RUTA, ReglaRecogerTienda.MotivoNadaPorRuta(todoConStock, EntregasLoQueFalta.RUTA));
            Assert.IsNull(ReglaRecogerTienda.MotivoNadaPorRuta(todoConStock, EntregasLoQueFalta.RECOGE_EN_TIENDA), "Recoger cuando quiera: sí");
            Assert.IsNull(ReglaRecogerTienda.MotivoNadaPorRuta(conFalta, EntregasLoQueFalta.RUTA), "Algo falta por stock: sale todo de Algete");
        }

        [TestMethod]
        public void Rastro_SinLaLista_SinCamposNuevos_ConLaLista_ConEllos()
        {
            JObject sin = JObject.Parse(ReglaRecogerTienda.RastroNuevo(ReglaRecogerTienda.Decidir(Caso(), StocksCaso()), EntregasLoQueFalta.RUTA, "16", null));
            JObject con = JObject.Parse(ReglaRecogerTienda.RastroNuevo(ReglaRecogerTienda.Decidir(Caso(), StocksCaso(), No((1, null))),
                EntregasLoQueFalta.RUTA, "16", null));

            Assert.IsNull(sin["NoSeLlevaHoy"]);
            Assert.IsNull(sin["NoSeLleva"]);
            Assert.AreEqual(1, (int)con["NoSeLlevaHoy"][0]["NumeroOrden"]);
            EntregaGuardadaRecogerTienda leida = ReglaRecogerTienda.LeerEntregaGuardada(con.ToString());
            Assert.AreEqual("33253", leida.NoSeLleva.Single().Producto);
            Assert.AreEqual(2, leida.NoSeLleva.Single().Unidades);
            Assert.AreEqual(0, leida.NoSeLleva.Single().Falta);
        }

        // ---------- EL SERVICIO ----------

        private IRepositorioRecogerTienda repo;
        private List<List<string>> algetePreguntado;

        [TestInitialize]
        public void Setup()
        {
            repo = A.Fake<IRepositorioRecogerTienda>();
            algetePreguntado = new List<List<string>>();
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns(Caso());
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "REI")).Returns(StocksCaso());
            A.CallTo(() => repo.LeerStocks(A<IEnumerable<string>>._, "ALG"))
                .Invokes((IEnumerable<string> p, string a) => algetePreguntado.Add(p.ToList()))
                .Returns(Stocks(("43951", 10, 0)));
            A.CallTo(() => repo.LeerRutaFicha("1", "99001", "0")).Returns("16");
            A.CallTo(() => repo.LeerProximaLlegada("ALG", "REI")).Returns(new DateTime(2026, 12, 18));
        }

        private ServicioPagarTodoYServirLoQueFalta Servicio()
            => new ServicioPagarTodoYServirLoQueFalta(repo, () => ModoNotaEntregaAutomatica.Encendido) { Hoy = () => new DateTime(2026, 12, 17) };

        private static PeticionPagarTodoYServirLoQueFaltaDTO Peticion(string entrega, List<LineaNoSeLlevaHoyDTO> no, bool? ensayo = null)
            => new PeticionPagarTodoYServirLoQueFaltaDTO { Entrega = entrega, Ensayo = ensayo, NoSeLlevaHoy = no };

        [TestMethod]
        public async Task Servicio_RecogeEnTienda_LoQueNoSeLleva_SeQuedaEnLaTienda_YAAlgeteSoloLoQueFalta()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", No((1, null))), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            StringAssert.Contains(r.Datos.Mensaje, "  · 33253: se lleva 0 de 2; quedan 2 (2 no se las lleva hoy aunque hay en la tienda).");
            StringAssert.Contains(r.Datos.Mensaje, "Lo que no se lleva hoy (33253) se queda en la tienda de Reina para cuando venga a recogerlo.");
            StringAssert.Contains(r.Datos.Mensaje, "Lo que falta lo recogerá en la tienda de Reina: le llegará en la siguiente reposición de Algete a " +
                "Reina (prevista el 18/12/2026).");
            CollectionAssert.AreEqual(new[] { "43951" }, algetePreguntado.Single(), "Lo que se queda en la tienda no se busca en Algete");
            Assert.AreEqual(new DateTime(2026, 12, 18), r.Datos.LlegadaEstimada);
        }

        [TestMethod]
        public async Task Servicio_RecogeEnTienda_SoloLoQueNoSeLleva_NiAlgeteNiReposicionPrometida_LlegadaHoy()
        {
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns(Pedido(Linea(1, "33253", 2)));

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", No((1, null))), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado, "Pagar todo e ir a recogerlo a la tienda cuando quiera: permitido");
            Assert.AreEqual(0, r.Datos.UnidadesSeLleva);
            StringAssert.Contains(r.Datos.Mensaje, "Lo que no se lleva hoy (33253) se queda en la tienda de Reina para cuando venga a recogerlo.");
            Assert.IsFalse(r.Datos.Mensaje.Contains("reposición"));
            Assert.AreEqual(0, algetePreguntado.Count);
            Assert.AreEqual(new DateTime(2026, 12, 17), r.Datos.LlegadaEstimada, "Ya está todo en la tienda");
        }

        [TestMethod]
        public async Task Servicio_Ruta_LoQueNoSeLleva_SaleDeAlgeteConLoDemasTodoJunto()
        {
            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta", No((1, null))), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            StringAssert.Contains(r.Datos.Mensaje, "Lo que no se lleva hoy (33253) no sale de la tienda: se le enviará por ruta (16) desde Algete con lo " +
                "que falta, todo junto, en cuanto haya stock de todo.");
        }

        [TestMethod]
        public async Task Servicio_Ruta_NoSeLlevaNadaYHayStockDeTodo_400()
        {
            A.CallTo(() => repo.LeerPedido("1", PEDIDO)).Returns(Pedido(Linea(1, "33253", 2)));

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("Ruta", No((1, null)), false), TIENDAS, "u");

            Assert.AreEqual(400, r.Estado);
            Assert.AreEqual(ReglaRecogerTienda.MENSAJE_NADA_POR_RUTA, r.Motivo);
            A.CallTo(() => repo.Guardar(A<string>._, A<int>._, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_DeVerdad_EscribeElRecogerConLoQueNoSeLleva_YLaListaVaEnElRastro()
        {
            List<LineaPagarTodoYServirLoQueFaltaDTO> escritas = null;
            string nuevo = null;
            A.CallTo(() => repo.Guardar("1", PEDIDO, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .Invokes((string e, int p, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> l, string u, string a, string n) => { escritas = l.ToList(); nuevo = n; })
                .Returns(Task.CompletedTask);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", No((1, 1)), false), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            Assert.AreEqual(1, escritas.Single(l => l.NumeroOrden == 1).Queda, "Recoger = lo que no se lleva");
            Assert.AreEqual(1, escritas.Single(l => l.NumeroOrden == 2).Queda);
            JObject rastro = JObject.Parse(nuevo);
            Assert.AreEqual(1, (int)rastro["NoSeLlevaHoy"][0]["Unidades"]);
            StringAssert.StartsWith(r.Datos.Mensaje, "Hecho:");
        }

        [TestMethod]
        public async Task Servicio_SinLaLista_ElRastroNoCambia()
        {
            string nuevo = null;
            A.CallTo(() => repo.Guardar("1", PEDIDO, A<IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO>>._, A<string>._, A<string>._, A<string>._))
                .Invokes((string e, int p, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> l, string u, string a, string n) => nuevo = n)
                .Returns(Task.CompletedTask);

            ResultadoServicioRecogerTienda r = await Servicio().Ejecutar("1", PEDIDO, Peticion("RecogeEnTienda", null, false), TIENDAS, "u");

            Assert.AreEqual(200, r.Estado);
            JObject rastro = JObject.Parse(nuevo);
            Assert.IsNull(rastro["NoSeLlevaHoy"]);
            Assert.IsNull(rastro["NoSeLleva"]);
            Assert.AreEqual(0, r.Datos.Lineas.Sum(l => l.NoSeLleva));
        }

        // ---------- LA NOTA «RUTA» TODO JUNTO ----------

        private static FilaRastroNotaRuta Fila(int id, string tabla, string anterior, string nuevo = null)
            => new FilaRastroNotaRuta { Id = id, Tabla = tabla, Anterior = anterior, Nuevo = nuevo };

        [TestMethod]
        public void NotaRuta_PorLaMarca_OPorLaUltimaEleccionDelOrigen()
        {
            string nota = ReglaNotaRutaTodoJunto.Clave("1", 933500);
            string origen = ReglaNotaRutaTodoJunto.Clave("1", PEDIDO);
            const string RUTA = "{\"Entrega\":\"Ruta\",\"Almacen\":\"REI\"}";
            const string TIENDA = "{\"Entrega\":\"RecogeEnTienda\",\"Almacen\":\"REI\"}";

            Assert.IsTrue(ReglaNotaRutaTodoJunto.EsNotaRuta(new[] { Fila(1, ReglaNotaRutaTodoJunto.TABLA_MARCA, nota) }, nota, origen));
            Assert.IsTrue(ReglaNotaRutaTodoJunto.EsNotaRuta(new[] { Fila(1, ReglaRecogerTienda.TABLA_MODIFICACIONES, origen, RUTA) }, nota, origen),
                "Nacida antes de la marca: por la elección del pedido de origen");
            Assert.IsFalse(ReglaNotaRutaTodoJunto.EsNotaRuta(new[]
            {
                Fila(1, ReglaRecogerTienda.TABLA_MODIFICACIONES, origen, RUTA), Fila(2, ReglaRecogerTienda.TABLA_MODIFICACIONES, origen, TIENDA)
            }, nota, origen), "Manda la última elección");
            Assert.IsFalse(ReglaNotaRutaTodoJunto.EsNotaRuta(new FilaRastroNotaRuta[0], nota, origen));
            Assert.IsFalse(ReglaNotaRutaTodoJunto.EsNotaRuta(new[] { Fila(1, ReglaRecogerTienda.TABLA_MODIFICACIONES, origen, RUTA) }, nota, null));
        }

        [TestMethod]
        public async Task GuardaPut_SoloConsultaSiEsNotaYElModoNuevoLaParte()
        {
            int consultas = 0;
            Func<string, int, int?, Task<bool>> esRuta = (e, n, o) => { consultas++; return Task.FromResult(true); };
            var pedido = new CabPedidoVta { Empresa = "1", Número = PEDIDO, NotaEntrega = false };
            var nota = new CabPedidoVta { Empresa = "1", Número = 933500, NotaEntrega = true, PedidoOrigen = PEDIDO };

            Assert.IsNull(await GuardaNotaRutaTodoJunto.MotivoCambioModo(pedido, Modos.TODO_JUNTO, Modos.SEGUN_VAYA_ENTRANDO, esRuta), "No es nota");
            Assert.IsNull(await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, Modos.TODO_JUNTO, Modos.TODO_JUNTO, esRuta), "No cambia");
            Assert.IsNull(await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, Modos.TODO_JUNTO, Modos.JUNTO_CON_LO_PENDIENTE, esRuta), "No la parte");
            Assert.IsNull(await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, Modos.TODO_JUNTO, Modos.RETENIDO, esRuta), "Retenida no sale");
            Assert.AreEqual(0, consultas);

            foreach (byte modo in new[] { Modos.SEGUN_VAYA_ENTRANDO, Modos.TRAS_REPONER_DE_TIENDAS, Modos.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ })
            {
                string motivo = await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, Modos.TODO_JUNTO, modo, esRuta);
                StringAssert.StartsWith(motivo, "La nota de entrega 933500 es lo que faltaba de un pedido pagado entero en la tienda y se envía por ruta " +
                    "desde Algete todo junto: no se puede pasar a «" + Modos.Nombre(modo) + "».");
            }
            Assert.AreEqual(3, consultas);
            Assert.IsNull(await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, Modos.TODO_JUNTO, Modos.SEGUN_VAYA_ENTRANDO,
                (e, n, o) => Task.FromResult(false)), "Otra nota: como siempre");
        }

        // ---------- LOS AVISOS DE LA NOTA ----------

        [TestMethod]
        public void AvisosNota_SinNoSeLleva_Null()
        {
            var guardada = new EntregaGuardadaRecogerTienda { Entrega = EntregasLoQueFalta.RECOGE_EN_TIENDA, Almacen = "REI" };

            Assert.IsNull(ReglaNoSeLlevaHoy.AvisoNotaRecogeEnTienda("REI", new[] { "33253" }, guardada, new DateTime(2026, 12, 18), "SIN FECHA", p => "x"));
            Assert.IsNull(ReglaNoSeLlevaHoy.AvisoNotaRuta("REI", guardada));
            Assert.IsNull(ReglaNoSeLlevaHoy.AvisoNotaRuta("REI", null));
        }
    }
}
