using System.Collections.Generic;
using System.Linq;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using M = NestoAPI.Models.Constantes.Pedidos.ModosServicio;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Caso 931728 (Carlos 30/11/26): un pedido de Algete que se RECOGE EN TIENDA (ruta AM, o la marca RecogeEnTienda si la ruta aún no
    /// se ha traducido) nace por defecto en «Según vaya entrando», para que el cliente pueda llevarse en cualquier momento lo que ya haya.
    /// Es el modo POR DEFECTO, no una restricción: los demás modos se siguen ofreciendo como hoy y el que se mande expresamente se respeta.
    /// En ningún caso de recogida sale por defecto «Tras reponer de tiendas».
    /// </summary>
    [TestClass]
    public class ModoServicioRecogidaTiendaTests
    {
        private static ResumenStocksProductos Resumen(params (string Producto, string Almacen, int Stock)[] stocks)
        {
            var r = new ResumenStocksProductos();
            foreach (var s in stocks)
            {
                ResumenStocksProductos.Sumar(r.StockAlmacen, ResumenStocksProductos.Clave(s.Producto, s.Almacen), s.Stock);
                ResumenStocksProductos.Sumar(r.StockSedes, ResumenStocksProductos.Clave(s.Producto), s.Stock);
            }
            return r;
        }

        private static PedidoVentaDTO Pedido(string ruta, string almacen, params (string Producto, int Cantidad)[] lineas)
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "15191", contacto = "0", ruta = ruta, Lineas = new List<LineaPedidoVentaDTO>() };
            int id = 1;
            foreach (var l in lineas)
            {
                pedido.Lineas.Add(new LineaPedidoVentaDTO { id = id++, Producto = l.Producto, Cantidad = l.Cantidad, PrecioUnitario = 10, almacen = almacen, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO });
            }
            return pedido;
        }

        private static SugeridorModoServicio.Sugerencia Sugerir(PedidoVentaDTO pedido, ResumenStocksProductos resumen)
            => SugeridorModoServicio.Sugerir(pedido, new GestorStocksSombra(resumen));

        private const string RUTA_AGENCIA = "FW";

        // ================================================================ el caso

        [TestMethod]
        public void Caso931728_RutaAM_LineaQueHayQueTraerDeTiendas_SegunVayaEntrando_NoTrasReponer()
        {
            // Una en Algete, otra entera en Reina y otra sin stock en ningún sitio: hoy «Tras reponer de tiendas»
            var resumen = Resumen(("V", "ALG", 1), ("R", "REI", 1));
            (string, int)[] lineas = { ("V", 1), ("R", 1), ("X", 1) };

            SugeridorModoServicio.Sugerencia porAgencia = Sugerir(Pedido(RUTA_AGENCIA, "ALG", lineas), resumen);
            SugeridorModoServicio.Sugerencia recogida = Sugerir(Pedido("AM", "ALG", lineas), resumen);

            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, porAgencia.Modo, "Por agencia, lo de siempre");
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, recogida.Modo);
            Assert.AreEqual(SugeridorModoServicio.MOTIVO_RECOGIDA, recogida.Motivo);
            Assert.AreEqual("El pedido se recoge en tienda: se sirve según vaya entrando, para que el cliente pueda llevarse en cualquier momento lo que ya haya.",
                recogida.Motivo);
            CollectionAssert.AreEquivalent(porAgencia.ModosPermitidos, recogida.ModosPermitidos, "Los mismos modos que hoy: no es una restricción");
        }

        [TestMethod]
        public void Caso931728_RutaAMConRelleno_TambienEsRecogida()
        {
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM ", "ALG", ("V", 1), ("R", 1), ("X", 1)), Resumen(("V", "ALG", 1), ("R", "REI", 1)));

            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
        }

        [TestMethod]
        public void SinRutaTraducida_ConLaMarcaRecogeEnTienda_SegunVayaEntrando()
        {
            // La plantilla de NestoApp o Nesto pregunta antes de guardar: la ruta todavía es la de la ficha
            PedidoVentaDTO pedido = Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1), ("X", 1));
            pedido.RecogeEnTienda = true;

            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, Sugerir(pedido, Resumen(("V", "ALG", 1), ("R", "REI", 1))).Modo);
        }

        [TestMethod]
        public void MarcaRecogeEnTiendaAFalse_ConRutaDeAgencia_LoDeSiempre()
        {
            PedidoVentaDTO pedido = Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1), ("X", 1));
            pedido.RecogeEnTienda = false;

            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, Sugerir(pedido, Resumen(("V", "ALG", 1), ("R", "REI", 1))).Modo);
        }

        // ================================================================ los casos (a)-(d)

        [TestMethod]
        public void A_TodoEnAlgete_SigueTodoJunto_ElUnicoQueSeOfrece()
        {
            var resumen = Resumen(("V", "ALG", 2), ("W", "ALG", 3));

            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("V", 2), ("W", 1)), resumen);

            Assert.AreEqual(M.TODO_JUNTO, s.Modo, "Mismo plan que «Según vaya entrando»: sale su equivalente ofrecido");
            CollectionAssert.AreEqual(new List<byte> { M.TODO_JUNTO }, s.ModosPermitidos);
            Assert.AreEqual(ModosServicioPermitidos.MOTIVO_TODO_VERDE, s.Motivo);
        }

        [TestMethod]
        public void B_ParteAhoraYParteDeTiendas_SegunVayaEntrando_YSeOfrece()
        {
            var resumen = Resumen(("V", "ALG", 5), ("R", "REI", 1));

            SugeridorModoServicio.Sugerencia agencia = Sugerir(Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1)), resumen);
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("V", 1), ("R", 1)), resumen);

            Assert.AreEqual(M.TODO_JUNTO, agencia.Modo, "Por agencia, lo de hoy (el 3 es lo mismo que el 1)");
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ }, agencia.ModosPermitidos);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ, M.SEGUN_VAYA_ENTRANDO }, s.ModosPermitidos,
                "El 2 se ofrece aunque haga lo mismo que el 4; los de hoy siguen");
        }

        [TestMethod]
        public void B_ParteAhoraParteDeTiendasYParteSinStock_PorAgenciaTres_RecogidaDos()
        {
            // El caso de la regresión: hoy «Tras reponer de tiendas»
            var resumen = Resumen(("V", "ALG", 1), ("R", "REI", 1));

            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, Sugerir(Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1), ("X", 1)), resumen).Modo);
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1)), resumen);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
            CollectionAssert.Contains(s.ModosPermitidos, M.TRAS_REPONER_DE_TIENDAS, "El 3 se sigue pudiendo elegir");
        }

        [TestMethod]
        public void C_NadaAhoraYTodoDeTiendas_SegunVayaEntrando()
        {
            var resumen = Resumen(("R", "REI", 1), ("R", "ALC", 1));

            SugeridorModoServicio.Sugerencia agencia = Sugerir(Pedido(RUTA_AGENCIA, "ALG", ("R", 2)), resumen);
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("R", 2)), resumen);

            Assert.AreEqual(M.TODO_JUNTO, agencia.Modo, "Por agencia, lo de hoy");
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
            CollectionAssert.IsSubsetOf(agencia.ModosPermitidos, s.ModosPermitidos);
            CollectionAssert.Contains(s.ModosPermitidos, M.SEGUN_VAYA_ENTRANDO);
        }

        [TestMethod]
        public void C_NadaAhoraUnaDeTiendasYElRestoSinStock_RecogidaDos()
        {
            // Una línea de 2, una en Reina y la otra sin stock (roja): por agencia «Todo junto» (#561), con el 3 entre los ofrecidos
            var resumen = Resumen(("B", "REI", 1));

            SugeridorModoServicio.Sugerencia agencia = Sugerir(Pedido(RUTA_AGENCIA, "ALG", ("B", 2)), resumen);
            Assert.AreEqual(M.TODO_JUNTO, agencia.Modo);
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.TRAS_REPONER_DE_TIENDAS }, agencia.ModosPermitidos);
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("B", 2)), resumen);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.TRAS_REPONER_DE_TIENDAS, M.SEGUN_VAYA_ENTRANDO }, s.ModosPermitidos);
        }

        [TestMethod]
        public void D_ParteAhoraYUnaUnidadSinStock_SegunVayaEntrando_YElCuatroSigue()
        {
            var resumen = Resumen(("V", "ALG", 1), ("X", "ALG", 1));

            SugeridorModoServicio.Sugerencia agencia = Sugerir(Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("X", 2)), resumen);
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("V", 1), ("X", 2)), resumen);

            Assert.AreEqual(M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ, agencia.Modo, "Por agencia, lo de hoy");
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ }, agencia.ModosPermitidos);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo);
            CollectionAssert.AreEquivalent(new List<byte> { M.TODO_JUNTO, M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ, M.SEGUN_VAYA_ENTRANDO }, s.ModosPermitidos);
        }

        [TestMethod]
        public void NadaEnNingunSitio_UnaLinea_SigueTodoJunto()
        {
            // #561: no hay nada que llevarse; «Según vaya entrando» no haría nada distinto
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("Y", 3)), Resumen());

            Assert.AreEqual(M.TODO_JUNTO, s.Modo);
            CollectionAssert.AreEqual(new List<byte> { M.TODO_JUNTO }, s.ModosPermitidos);
        }

        [TestMethod]
        public void Tabla_EnRecogidaNuncaSaleTrasReponer_YNoSeQuitaNingunModoDeHoy()
        {
            var sinCubrir = new List<int[]> { new int[0], new[] { 1 }, new[] { 2 }, new[] { 1, 1 }, new[] { 1, 3 } };
            foreach (int ahora in new[] { 0, 1, 2 })
            foreach (int tiendas in new[] { 0, 1, 2 })
            foreach (int[] p in sinCubrir)
            {
                var hechos = new HechosModoServicio { HayAlgoAhora = ahora > 0 };
                hechos.Lineas.Add(new HechosModoServicio.Linea { Producto = "A", Cantidad = ahora + tiendas, Ahora = ahora, DeTiendas = tiendas });
                for (int i = 0; i < p.Length; i++)
                {
                    hechos.Lineas.Add(new HechosModoServicio.Linea { Producto = "P" + i, Cantidad = p[i] });
                }
                string caso = $"ahora {ahora}, tiendas {tiendas}, sin cubrir [{string.Join(",", p)}]";
                List<ModoServicioPermitidoDTO> hoy = ModosServicioPermitidos.CalcularPorPlanes(ModosServicioPermitidos.TipoAlmacen.Central, hechos, true);
                List<ModoServicioPermitidoDTO> recogida = ModosServicioPermitidos.CalcularPorPlanes(ModosServicioPermitidos.TipoAlmacen.Central, hechos, true, recogeEnTienda: true);
                List<byte> ofrecidosHoy = ModosServicioPermitidos.Permitidos(hoy);
                List<byte> ofrecidos = ModosServicioPermitidos.Permitidos(recogida);

                CollectionAssert.IsSubsetOf(ofrecidosHoy, ofrecidos, "No es una restricción: " + caso);
                Assert.IsTrue(ofrecidos.Except(ofrecidosHoy).All(m => m == M.SEGUN_VAYA_ENTRANDO), "Solo se añade el 2: " + caso);
                byte sugerido = ModosServicioPermitidos.Ofrecido(M.SEGUN_VAYA_ENTRANDO, recogida, hechos);
                CollectionAssert.Contains(ofrecidos, sugerido, caso);
                Assert.AreNotEqual(M.TRAS_REPONER_DE_TIENDAS, sugerido, "Nunca espera a las tiendas por defecto: " + caso);
                bool algoQueLlevarseAntes = (ahora > 0 || tiendas > 0) && (tiendas > 0 || p.Length > 0);
                if (algoQueLlevarseAntes)
                {
                    Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, sugerido, caso);
                }
            }
        }

        // ================================================================ lo que no cambia

        [TestMethod]
        public void Tienda_ReinaYAlcobendas_SinCambios()
        {
            foreach (string almacen in new[] { "REI", "ALC" })
            {
                SugeridorModoServicio.Sugerencia s = Sugerir(Pedido(almacen, almacen, ("V", 2)), Resumen());

                Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo, almacen);
                CollectionAssert.AreEqual(new List<byte> { M.SEGUN_VAYA_ENTRANDO }, s.ModosPermitidos, almacen);
                StringAssert.StartsWith(s.Motivo, "Pedido de tienda", almacen);
            }
        }

        [TestMethod]
        public void OtroAlmacen_ConRutaDeRecogida_SinCambios()
        {
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "AMZ", ("V", 2)), Resumen());

            Assert.AreEqual(M.TODO_JUNTO, s.Modo);
        }

        [TestMethod]
        public void ElegidoExpresamente_EnRecogida_SeRespeta()
        {
            var resumen = Resumen(("V", "ALG", 1), ("R", "REI", 1));
            foreach (byte modo in new[] { M.TRAS_REPONER_DE_TIENDAS, M.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ, M.TODO_JUNTO, M.SEGUN_VAYA_ENTRANDO })
            {
                PedidoVentaDTO pedido = Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1));
                pedido.modoServicio = modo;

                Assert.IsNull(ValidadorModoServicio.ComprobarAlCrear(pedido, new GestorStocksSombra(resumen)), $"Modo {modo}");
            }
        }

        [TestMethod]
        public void ParametroForzado_SigueMandandoSobreLaSugerencia()
        {
            SugeridorModoServicio.Sugerencia s = Sugerir(Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1)), Resumen(("V", "ALG", 1), ("R", "REI", 1)));

            SugeridorModoServicio.Sugerencia forzada = SugeridorModoServicio.AplicarForzado(s, M.TRAS_REPONER_DE_TIENDAS);

            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, forzada.Modo);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, s.Modo, "La sugerencia de la caché no se toca");
        }

        [TestMethod]
        public void Controlador_PedidoSinModo_RecogidaNaceEnSegunVayaEntrando_YElParametroManda()
        {
            var resumen = Resumen(("V", "ALG", 1), ("R", "REI", 1));
            var sinParametro = new NestoAPI.Controllers.PedidosVentaController(A.Fake<NVEntities>())
            {
                LectorParametros = A.Fake<ILectorParametrosUsuario>(),
                Stocks = () => new GestorStocksSombra(resumen)
            };
            ILectorParametrosUsuario lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, A<string>._, Constantes.ParametrosUsuario.MODO_SERVICIO_POR_DEFECTO)).Returns("3");
            var conParametro = new NestoAPI.Controllers.PedidosVentaController(A.Fake<NVEntities>())
            {
                LectorParametros = lector,
                Stocks = () => new GestorStocksSombra(resumen)
            };

            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, sinParametro.ModoServicioAlCrear(Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1))));
            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, sinParametro.ModoServicioAlCrear(Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1), ("X", 1))));
            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, conParametro.ModoServicioAlCrear(Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1))));
        }

        // ================================================================ la caché por huella

        [TestMethod]
        public void Huella_DistintaSiSeRecoge_IgualEntreRutasQueNoSonDeRecogida()
        {
            PedidoVentaDTO agencia = Pedido(RUTA_AGENCIA, "ALG", ("V", 1));
            PedidoVentaDTO otraRuta = Pedido("16", "ALG", ("V", 1));
            PedidoVentaDTO am = Pedido("AM", "ALG", ("V", 1));
            PedidoVentaDTO marcado = Pedido(RUTA_AGENCIA, "ALG", ("V", 1));
            marcado.RecogeEnTienda = true;

            Assert.AreEqual(CachePorHuellaPedido.Huella(agencia), CachePorHuellaPedido.Huella(otraRuta), "La huella de los demás no cambia");
            Assert.AreNotEqual(CachePorHuellaPedido.Huella(agencia), CachePorHuellaPedido.Huella(am));
            Assert.AreNotEqual(CachePorHuellaPedido.Huella(agencia), CachePorHuellaPedido.Huella(marcado));
            Assert.AreEqual(CachePorHuellaPedido.Huella(am), CachePorHuellaPedido.Huella(marcado));
        }

        [TestMethod]
        public void Controlador_Plantilla_ElMismoPedidoConYSinRecogida_NoComparteSugerencia()
        {
            var resumen = Resumen(("V", "ALG", 1), ("R", "REI", 1));
            var controller = new NestoAPI.Controllers.PedidosVentaController(A.Fake<NVEntities>())
            {
                LectorParametros = A.Fake<ILectorParametrosUsuario>(),
                Stocks = () => new GestorStocksSombra(resumen)
            };
            PedidoVentaDTO agencia = Pedido(RUTA_AGENCIA, "ALG", ("V", 1), ("R", 1), ("X", 1));
            PedidoVentaDTO recogida = Pedido("AM", "ALG", ("V", 1), ("R", 1), ("X", 1));
            agencia.cliente = recogida.cliente = "REC931728"; // sin caché compartida con otros tests

            var primera = controller.PostModoServicioSugerido(agencia) as System.Web.Http.Results.OkNegotiatedContentResult<SugeridorModoServicio.Sugerencia>;
            var segunda = controller.PostModoServicioSugerido(recogida) as System.Web.Http.Results.OkNegotiatedContentResult<SugeridorModoServicio.Sugerencia>;

            Assert.AreEqual(M.TRAS_REPONER_DE_TIENDAS, primera.Content.Modo);
            Assert.AreEqual(M.SEGUN_VAYA_ENTRANDO, segunda.Content.Modo);
        }
    }
}
