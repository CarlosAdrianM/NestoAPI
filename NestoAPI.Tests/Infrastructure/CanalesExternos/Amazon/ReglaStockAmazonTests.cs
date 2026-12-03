using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 2: la regla de la cantidad y los días de cada SKU de Amazon (pura).</summary>
    [TestClass]
    public class ReglaStockAmazonTests
    {
        private static ProductoDTO.StockProducto S(string almacen, int stock, int pendiente = 0, int reposicion = 0)
            => new ProductoDTO.StockProducto { Almacen = almacen, Stock = stock, PendienteEntregar = pendiente, PendienteReposicion = reposicion };

        private static EntradaStockAmazon Entrada(string producto, IEnumerable<ProductoDTO.StockProducto> stocks, params string[] skus)
        {
            return new EntradaStockAmazon
            {
                Producto = producto,
                Estado = 0,
                Stocks = stocks.ToList(),
                Skus = skus.Select(s => InterpreteSkuAmazon.Interpretar(s)).ToList()
            };
        }

        private static CantidadSkuAmazon De(List<CantidadSkuAmazon> r, string sku) => r.Single(c => c.Sku == sku);

        // --- Intérprete de SKU ---

        [TestMethod]
        public void Sku_Base_Duplicado_Pack_Y_PackDuplicado()
        {
            SkuAmazon b = InterpreteSkuAmazon.Interpretar("32745");
            Assert.AreEqual(TipoSkuAmazon.Base, b.Tipo);
            Assert.AreEqual("32745", b.Producto);

            SkuAmazon d = InterpreteSkuAmazon.Interpretar("41677/2");
            Assert.AreEqual(TipoSkuAmazon.Duplicado, d.Tipo);
            Assert.AreEqual("41677", d.Producto);
            Assert.AreEqual(2, d.NumeroDuplicado);

            SkuAmazon p = InterpreteSkuAmazon.Interpretar("15477x9");
            Assert.AreEqual(TipoSkuAmazon.Pack, p.Tipo);
            Assert.AreEqual("15477", p.Producto);
            Assert.AreEqual(9, p.UnidadesPorPack);

            SkuAmazon pd = InterpreteSkuAmazon.Interpretar("15477X9/3");
            Assert.AreEqual(TipoSkuAmazon.Pack, pd.Tipo);
            Assert.AreEqual(9, pd.UnidadesPorPack);
            Assert.AreEqual(3, pd.NumeroDuplicado);

            Assert.AreEqual("45-02", InterpreteSkuAmazon.Interpretar("45-02").Producto, "los números con guion de la plantilla son base");
        }

        [TestMethod]
        public void Sku_Fba_PorElCanalOPorElNombre_NoSeToca()
        {
            Assert.AreEqual(TipoSkuAmazon.Fba, InterpreteSkuAmazon.Interpretar("41219FBA").Tipo);
            Assert.AreEqual("41219", InterpreteSkuAmazon.Interpretar("41219FBA").Producto);
            Assert.AreEqual(TipoSkuAmazon.Fba, InterpreteSkuAmazon.Interpretar("12289", canalFba: true).Tipo);
        }

        [TestMethod]
        public void Sku_QueNoSeEntiende_NoReconocido()
        {
            Assert.AreEqual(TipoSkuAmazon.NoReconocido, InterpreteSkuAmazon.Interpretar("12345/abc").Tipo);
            Assert.AreEqual(TipoSkuAmazon.NoReconocido, InterpreteSkuAmazon.Interpretar("").Tipo);
            Assert.IsNull(InterpreteSkuAmazon.Interpretar("12345/abc").Producto);
        }

        // --- Disponible del producto ---

        [TestMethod]
        public void Base_StockDeAlgeteMenosPendiente_UnDia()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 10, 3), S("REI", 5) }, "A"));

            Assert.AreEqual(7, De(r, "A").Cantidad, "10 − 3; lo de Reina no se suma mientras haya en Algete");
            Assert.AreEqual(1, De(r, "A").DiasTramitacion);
            Assert.AreEqual(OrigenStockAmazon.Algete, De(r, "A").Origen);
        }

        [TestMethod]
        public void Base_LoPendienteDeLasTiendasSinStock_NoSePasaDelDisponibleDeLaEmpresa()
        {
            // ALG 5 libres, pero Reina debe 3 que no tiene: la empresa solo tiene 2 para vender.
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 5), S("REI", 0, 3) }, "A"));

            Assert.AreEqual(2, De(r, "A").Cantidad);
        }

        [TestMethod]
        public void SinStockEnAlgete_ConStockEnTiendas_ElDeLasTiendasConTresDias()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 0), S("REI", 2), S("ALC", 3, 1) }, "A"));

            Assert.AreEqual(4, De(r, "A").Cantidad, "2 + 3 − 1");
            Assert.AreEqual(ReglaStockAmazon.DIAS_TRAMITACION_TIENDAS, De(r, "A").DiasTramitacion);
            Assert.AreEqual(OrigenStockAmazon.Tiendas, De(r, "A").Origen);
        }

        [TestMethod]
        public void AlgeteConStockTodoComprometido_TiraDeLasTiendas()
        {
            // La consulta de hoy solo mira las tiendas si el stock FÍSICO de Algete es 0; aquí cuenta el disponible.
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 2, 2), S("REI", 4) }, "A"));

            Assert.AreEqual(4, De(r, "A").Cantidad);
            Assert.AreEqual(3, De(r, "A").DiasTramitacion);
        }

        [TestMethod]
        public void NuncaMenosDeCero()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 1, 6), S("REI", -2) }, "A", "A/2", "Ax3"));

            Assert.IsTrue(r.All(c => c.Cantidad == 0));
            Assert.AreEqual(OrigenStockAmazon.SinStock, De(r, "A").Origen);
            Assert.AreEqual(1, De(r, "A").DiasTramitacion);
        }

        [TestMethod]
        public void LaReposicionPendiente_NoSeCuentaDosVeces()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 3, 0, 5) }, "A"));

            Assert.AreEqual(3, De(r, "A").Cantidad, "la reposición mueve stock entre almacenes, no lo crea (#818)");
        }

        [TestMethod]
        public void NuloFicticioOInexistente_ACero()
        {
            var regla = new ReglaStockAmazon();
            EntradaStockAmazon nulo = Entrada("A", new[] { S("ALG", 10) }, "A");
            nulo.Estado = -1;
            EntradaStockAmazon sinEstado = Entrada("A", new[] { S("ALG", 10) }, "A");
            sinEstado.Estado = null;
            EntradaStockAmazon ficticio = Entrada("A", new[] { S("ALG", 10) }, "A");
            ficticio.Ficticio = true;
            EntradaStockAmazon noExiste = Entrada("A", new[] { S("ALG", 10) }, "A");
            noExiste.Existe = false;

            Assert.AreEqual(0, De(regla.Calcular(nulo), "A").Cantidad);
            Assert.AreEqual(OrigenStockAmazon.NoVendible, De(regla.Calcular(nulo), "A").Origen);
            Assert.AreEqual(0, De(regla.Calcular(sinEstado), "A").Cantidad);
            Assert.AreEqual(0, De(regla.Calcular(ficticio), "A").Cantidad);
            Assert.AreEqual(OrigenStockAmazon.ProductoNoExiste, De(regla.Calcular(noExiste), "A").Origen);
        }

        // --- Kits ---

        [TestMethod]
        public void Kit_SumaLosQueSePuedenMontarConLoDisponibleEnAlgeteDeSusComponentes()
        {
            EntradaStockAmazon kit = Entrada("K", new[] { S("ALG", 1) }, "K");
            kit.Componentes = new List<ProductoKit>
            {
                new ProductoKit { ProductoId = "C1", Cantidad = 2 },
                new ProductoKit { ProductoId = "C2", Cantidad = 1 }
            };
            kit.DisponibleAlgeteComponentes["C1"] = 7; // 3 kits
            kit.DisponibleAlgeteComponentes["C2"] = 5; // 5 kits

            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(kit);

            Assert.AreEqual(4, De(r, "K").Cantidad, "1 montado + min(7/2, 5/1) = 1 + 3");
            Assert.AreEqual(1, De(r, "K").DiasTramitacion);
        }

        [TestMethod]
        public void Kit_ConUnComponenteSinStock_NoSeMontaNinguno()
        {
            EntradaStockAmazon kit = Entrada("K", new[] { S("ALG", 0) }, "K");
            kit.Componentes = new List<ProductoKit> { new ProductoKit { ProductoId = "C1", Cantidad = 1 }, new ProductoKit { ProductoId = "C2", Cantidad = 1 } };
            kit.DisponibleAlgeteComponentes["C1"] = 9;

            Assert.AreEqual(0, De(new ReglaStockAmazon().Calcular(kit), "K").Cantidad);
        }

        // --- Duplicados y packs (respuestas de Enrique, 03/12/26: «ante la duda, enseñar más stock») ---

        [TestMethod]
        public void Duplicados_Respuesta1_TodosEnsenanLaCantidadEntera()
        {
            // «Todos deben mostrar la cantidad entera… prefiero no poder servir un pedido que nos llegue que dejar de vender.»
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 7) }, "A/3", "A", "A/2"));

            Assert.AreEqual(7, De(r, "A").Cantidad);
            Assert.AreEqual(7, De(r, "A/2").Cantidad);
            Assert.AreEqual(7, De(r, "A/3").Cantidad);
            CollectionAssert.AreEqual(new[] { "A/3", "A", "A/2" }, r.Select(c => c.Sku).ToList(), "una fila por SKU, en el orden recibido");
            Assert.AreEqual("Compartida", new ReglaStockAmazon().Estrategia.Nombre);
        }

        [TestMethod]
        public void Duplicados_UnaUnidadYDosListados_LosDosEnsenanUna()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 1) }, "A", "A/2"));

            Assert.AreEqual(1, De(r, "A").Cantidad);
            Assert.AreEqual(1, De(r, "A/2").Cantidad);
        }

        [TestMethod]
        public void SufijoStaleks_SoloElSkuConSufijo_SeResuelveAlProductoYEnsenaElDisponibleEntero()
        {
            // Enrique pone a mano el stock de los SKU antiguos de Staleks («/2», «/3»…), aunque el base no esté en Amazon.
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("41677", new[] { S("ALG", 12, 2) }, "41677/2", "41677/3"));

            Assert.AreEqual("41677", De(r, "41677/2").Producto);
            Assert.AreEqual(TipoSkuAmazon.Duplicado, De(r, "41677/2").Tipo);
            Assert.AreEqual(10, De(r, "41677/2").Cantidad);
            Assert.AreEqual(10, De(r, "41677/3").Cantidad);
        }

        [TestMethod]
        public void Pack_Respuesta2_ElPackEnsenaLosPacksQueHayYElSueltoTodo()
        {
            // «Que muestre la cantidad total de packs que haya y toda la cantidad también en el producto suelto.»
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 20) }, "A", "Ax9"));

            Assert.AreEqual(20, De(r, "A").Cantidad, "el suelto, sin reservar nada para el pack");
            Assert.AreEqual(2, De(r, "Ax9").Cantidad, "20 / 9 = 2,2 → 2");
            Assert.AreEqual(9, De(r, "Ax9").UnidadesPorPack);
        }

        [TestMethod]
        public void Pack_ConDuplicado_LosDosEnsenanTodosLosPacks()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 30) }, "Ax9", "Ax9/2"));

            Assert.AreEqual(3, De(r, "Ax9").Cantidad, "30 / 9 = 3 packs");
            Assert.AreEqual(3, De(r, "Ax9/2").Cantidad);
        }

        [TestMethod]
        public void Kit_Respuesta4_KitYComponenteEnsenanCadaUnoSuDisponibleSinReservas()
        {
            // «Prefiero duplicar stocks que dejar de vender algo»: el kit cuenta los que se pueden montar y el componente no pierde esas unidades.
            EntradaStockAmazon kit = Entrada("K", new[] { S("ALG", 0) }, "K");
            kit.Componentes = new List<ProductoKit> { new ProductoKit { ProductoId = "C1", Cantidad = 1 } };
            kit.DisponibleAlgeteComponentes["C1"] = 5;
            EntradaStockAmazon componente = Entrada("C1", new[] { S("ALG", 5) }, "C1");

            Assert.AreEqual(5, De(new ReglaStockAmazon().Calcular(kit), "K").Cantidad);
            Assert.AreEqual(5, De(new ReglaStockAmazon().Calcular(componente), "C1").Cantidad);
        }

        [TestMethod]
        public void Pack_SinStockEnAlgete_TiraDeLasTiendasConTresDias()
        {
            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 0), S("REI", 10) }, "Ax3"));

            Assert.AreEqual(3, De(r, "Ax3").Cantidad);
            Assert.AreEqual(3, De(r, "Ax3").DiasTramitacion);
        }

        [TestMethod]
        public void Fba_NoSeToca_YNoQuitaUnidadesAlEnvioPropio()
        {
            EntradaStockAmazon e = Entrada("A", new[] { S("ALG", 4) }, "A");
            e.Skus.Add(InterpreteSkuAmazon.Interpretar("AFBA"));
            e.Skus.Add(InterpreteSkuAmazon.Interpretar("A/2", canalFba: true));

            List<CantidadSkuAmazon> r = new ReglaStockAmazon().Calcular(e);

            Assert.AreEqual(4, De(r, "A").Cantidad);
            Assert.IsNull(De(r, "AFBA").Cantidad);
            Assert.IsNull(De(r, "A/2").Cantidad);
            Assert.AreEqual(TipoSkuAmazon.Fba, De(r, "A/2").Tipo);
        }

        [TestMethod]
        public void Estrategia_ConCeroListadosOCantidadNegativa()
        {
            Assert.AreEqual(0, new DuplicadosCompartidos().Repartir(5, 0).Count);
            CollectionAssert.AreEqual(new[] { 0, 0 }, new DuplicadosCompartidos().Repartir(-3, 2).ToList());
        }

        // --- Informe de la sombra: los SKU con sufijo, cuadren o no ---

        [TestMethod]
        public void ConSufijo_ListaTodosLosDeEnvioPropioConBarra_CuadrenONo()
        {
            List<CantidadSkuAmazon> calculadas = new ReglaStockAmazon().Calcular(Entrada("A", new[] { S("ALG", 4) }, "A", "A/2", "A/3", "Ax2/2"));
            var listados = new List<ListadoAmazon>
            {
                new ListadoAmazon { Sku = "A", Cantidad = 4 },
                new ListadoAmazon { Sku = "A/2", Cantidad = 4 },
                new ListadoAmazon { Sku = "A/3", Cantidad = 0 },
                new ListadoAmazon { Sku = "Ax2/2", Cantidad = 2 }
            };

            List<DiferenciaStockAmazonDTO> conSufijo = ComparadorStockAmazon.ConSufijo(listados, calculadas);
            (ResumenStockAmazonDTO resumen, _) = ComparadorStockAmazon.Comparar(listados, calculadas);

            CollectionAssert.AreEqual(new[] { "A/2", "A/3", "Ax2/2" }, conSufijo.Select(d => d.Sku).ToList());
            Assert.IsNull(conSufijo.Single(d => d.Sku == "A/2").Motivo, "cuadra: sale igual");
            Assert.AreEqual("SufijoSinActualizar", conSufijo.Single(d => d.Sku == "A/3").Motivo);
            Assert.AreEqual(4, conSufijo.Single(d => d.Sku == "A/3").CantidadCalculada);
            Assert.AreEqual(3, resumen.ConSufijo);
            Assert.AreEqual(1, resumen.ConSufijoDiferencias);
        }
    }
}
