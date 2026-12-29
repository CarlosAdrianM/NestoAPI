using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.CanalesExternos.Amazon;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Infraestructure.Productos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 2: lectura del informe de listados, comparación y servicio en sombra (sin BD ni Amazon).</summary>
    [TestClass]
    public class StockAmazonSombraTests
    {
        private static ListadoAmazon L(string sku, int? cantidad, string canal = "DEFAULT")
            => new ListadoAmazon { Sku = sku, Cantidad = cantidad, CanalLogistica = canal, Asin = "B0" + sku, Estado = "Active" };

        private static CantidadSkuAmazon C(string sku, string producto, int? cantidad, TipoSkuAmazon tipo = TipoSkuAmazon.Base,
            OrigenStockAmazon origen = OrigenStockAmazon.Algete, int dias = 1)
            => new CantidadSkuAmazon { Sku = sku, Producto = producto, Cantidad = cantidad, Tipo = tipo, Origen = origen, DiasTramitacion = dias };

        // --- Parser del informe ---

        [TestMethod]
        public void Parser_ColumnasPorNombre_YCantidadVaciaEsNull()
        {
            string texto = "item-name\tlisting-id\tseller-sku\tprice\tquantity\tasin1\tfulfillment-channel\tstatus\r\n"
                + "Crema\tX1\t32745\t9,95\t7\tB001\tDEFAULT\tActive\r\n"
                + "Algodón\tX2\t15477x9\t5\t\tB002\tAMAZON_EU\tActive\r\n"
                + "\r\n";

            List<ListadoAmazon> r = ParserListadosAmazon.Parsear(texto);

            Assert.AreEqual(2, r.Count);
            Assert.AreEqual("32745", r[0].Sku);
            Assert.AreEqual(7, r[0].Cantidad);
            Assert.AreEqual("B001", r[0].Asin);
            Assert.IsFalse(r[0].EsFba);
            Assert.IsNull(r[1].Cantidad);
            Assert.IsTrue(r[1].EsFba);
        }

        [TestMethod]
        [ExpectedException(typeof(FormatException))]
        public void Parser_SinColumnaSku_Falla()
        {
            ParserListadosAmazon.Parsear("a\tb\r\n1\t2");
        }

        [TestMethod]
        public void Documento_JuegoDeCaracteres_Cp1252OUtf8()
        {
            Assert.AreEqual(1252, ClienteSpApiVendedor.Codificacion("Cp1252").CodePage);
            Assert.AreEqual(1252, ClienteSpApiVendedor.Codificacion("windows-1252").CodePage);
            Assert.AreEqual(65001, ClienteSpApiVendedor.Codificacion(null).CodePage);
            Assert.AreEqual(65001, ClienteSpApiVendedor.Codificacion("inventado-99").CodePage);
        }

        // --- Lector de listados ---

        [TestMethod]
        public async Task Lector_ReutilizaUnInformeReciente_SinCrearOtro()
        {
            var gateway = A.Fake<IAmazonInformesGateway>();
            A.CallTo(() => gateway.BuscarInformeTerminadoAsync(ParserListadosAmazon.TIPO_INFORME, ParserListadosAmazon.MARKETPLACE_ES, A<DateTime>._))
                .Returns(new AmazonInformeEstado { ReportId = "R1", ProcessingStatus = "DONE", ReportDocumentId = "D1" });
            A.CallTo(() => gateway.DescargarDocumentoAsync("D1")).Returns("seller-sku\tquantity\r\nA\t3");

            InformeListadosAmazon r = await new LectorListadosAmazonSpApi(gateway, _ => Task.CompletedTask).LeerAsync(refrescar: false);

            Assert.AreEqual("R1", r.ReportId);
            Assert.AreEqual(3, r.Listados.Single().Cantidad);
            A.CallTo(() => gateway.CrearInformeAsync(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Lector_ConRefrescar_PideUnoYEsperaAQueTermine()
        {
            var gateway = A.Fake<IAmazonInformesGateway>();
            A.CallTo(() => gateway.CrearInformeAsync(A<string>._, A<string>._)).Returns("R2");
            A.CallTo(() => gateway.ObtenerInformeAsync("R2")).ReturnsNextFromSequence(
                new AmazonInformeEstado { ReportId = "R2", ProcessingStatus = "IN_PROGRESS" },
                new AmazonInformeEstado { ReportId = "R2", ProcessingStatus = "DONE", ReportDocumentId = "D2" });
            A.CallTo(() => gateway.DescargarDocumentoAsync("D2")).Returns("seller-sku\tquantity\r\nA\t1");
            int esperas = 0;

            InformeListadosAmazon r = await new LectorListadosAmazonSpApi(gateway, _ => { esperas++; return Task.CompletedTask; }).LeerAsync(refrescar: true);

            Assert.AreEqual("R2", r.ReportId);
            Assert.AreEqual(1, esperas);
            A.CallTo(() => gateway.BuscarInformeTerminadoAsync(A<string>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task Lector_InformeFallido_Lanza()
        {
            var gateway = A.Fake<IAmazonInformesGateway>();
            A.CallTo(() => gateway.CrearInformeAsync(A<string>._, A<string>._)).Returns("R3");
            A.CallTo(() => gateway.ObtenerInformeAsync("R3")).Returns(new AmazonInformeEstado { ReportId = "R3", ProcessingStatus = "FATAL" });

            await new LectorListadosAmazonSpApi(gateway, _ => Task.CompletedTask).LeerAsync(refrescar: true);
        }

        // --- Comparación ---

        [TestMethod]
        public void Comparar_Motivos()
        {
            var listados = new[]
            {
                L("A", 5), L("A/2", 9), L("B", 0), L("C", 8), L("D", 2), L("E", 4), L("??", 1), L("F", 3, "AMAZON_EU"), L("G", 0), L("H", 1)
            };
            var calculadas = new[]
            {
                C("A", "A", 5),
                C("A/2", "A", 0, TipoSkuAmazon.Duplicado),
                C("B", "B", 6),
                C("C", "C", 3),
                C("D", "D", 7),
                C("E", "E", 0, origen: OrigenStockAmazon.ProductoNoExiste),
                C("??", null, null, TipoSkuAmazon.NoReconocido),
                C("F", "F", null, TipoSkuAmazon.Fba),
                C("G", "G", 0, origen: OrigenStockAmazon.ProductoNoExiste),
                C("H", "H", 1, origen: OrigenStockAmazon.Tiendas, dias: 3)
            };

            (ResumenStockAmazonDTO resumen, List<DiferenciaStockAmazonDTO> dif) = ComparadorStockAmazon.Comparar(listados, calculadas);

            Assert.AreEqual(10, resumen.Listados);
            Assert.AreEqual(1, resumen.Fba);
            Assert.AreEqual(9, resumen.EnvioPropio);
            Assert.AreEqual(3, resumen.Coinciden, "A, G (no existe y a 0 en los dos) y H");
            Assert.AreEqual(6, resumen.Diferencias);
            Assert.AreEqual(1, resumen.ConTresDias);
            string M(string sku) => dif.Single(d => d.Sku == sku).Motivo;
            Assert.AreEqual("SufijoSinActualizar", M("A/2"));
            Assert.AreEqual("ACeroConStock", M("B"));
            Assert.AreEqual("MasEnAmazonQueEnAlmacen", M("C"));
            Assert.AreEqual("MenosEnAmazonQueEnAlmacen", M("D"));
            Assert.AreEqual("ProductoNoExiste", M("E"));
            Assert.AreEqual("SkuNoReconocido", M("??"));
            Assert.IsFalse(dif.Any(d => d.Sku == "F"), "FBA no se compara");
            Assert.AreEqual(1, resumen.PorMotivo["ACeroConStock"]);
            Assert.AreEqual("SkuNoReconocido", dif.First().Motivo, "ordenadas por motivo");
        }

        [TestMethod]
        public void Comparar_SinCantidadEnAmazonCuentaComoCero()
        {
            (ResumenStockAmazonDTO resumen, List<DiferenciaStockAmazonDTO> dif) = ComparadorStockAmazon.Comparar(new[] { L("A", null) }, new[] { C("A", "A", 2) });

            Assert.AreEqual("ACeroConStock", dif.Single().Motivo);
            Assert.IsNull(dif.Single().CantidadAmazon);
            Assert.AreEqual(2, dif.Single().CantidadCalculada);
        }

        // --- Servicio ---

        private static ILectorDatosStockAmazon Datos(List<FichaProductoAmazon> fichas, List<ComponenteKitAmazon> kits, List<CantidadesStockAlmacen> stocks)
        {
            var datos = A.Fake<ILectorDatosStockAmazon>();
            A.CallTo(() => datos.LeerFichas(A<IReadOnlyList<string>>._)).Returns(fichas);
            A.CallTo(() => datos.LeerComponentes(A<IReadOnlyList<string>>._)).Returns(kits);
            A.CallTo(() => datos.LeerStocks(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._)).Returns(stocks);
            return datos;
        }

        [TestMethod]
        public async Task Servicio_CruzaListadosConElStockDeNesto()
        {
            var listados = A.Fake<ILectorListadosAmazon>();
            A.CallTo(() => listados.LeerAsync(false)).Returns(new InformeListadosAmazon
            {
                ReportId = "R1",
                Listados = new List<ListadoAmazon> { L("A", 0), L("A/2", 6), L("Kx2", 0), L("K", 1), L("Z", 3), L("AFBA", 50, "AMAZON_EU") }
            });
            ILectorDatosStockAmazon datos = Datos(
                new List<FichaProductoAmazon>
                {
                    new FichaProductoAmazon { Producto = "A", Estado = 0 },
                    new FichaProductoAmazon { Producto = "K", Estado = 0 }
                },
                new List<ComponenteKitAmazon> { new ComponenteKitAmazon { Kit = "K", Componente = "C1", Cantidad = 2 } },
                new List<CantidadesStockAlmacen>
                {
                    new CantidadesStockAlmacen { Producto = "A", Almacen = "ALG", Stock = 5, PendienteEntregar = 1 },
                    new CantidadesStockAlmacen { Producto = "K", Almacen = "ALG", Stock = 0 },
                    new CantidadesStockAlmacen { Producto = "C1", Almacen = "ALG", Stock = 9, PendienteEntregar = 1 }
                });

            ResultadoStockAmazonSombra r = await new ServicioStockAmazonSombra(listados, datos, ahora: () => new DateTime(2026, 12, 3, 6, 40, 0))
                .CalcularAsync(refrescarInforme: false);

            Assert.AreEqual("R1", r.InformeAmazon);
            Assert.AreEqual("Compartida", r.EstrategiaDuplicados);
            Assert.AreEqual(1, r.Resumen.Fba);
            DiferenciaStockAmazonDTO a = r.Diferencias.Single(d => d.Sku == "A");
            Assert.AreEqual(4, a.CantidadCalculada, "Enrique 03/12/26: cada duplicado, los 4 disponibles enteros");
            Assert.AreEqual("ACeroConStock", a.Motivo);
            Assert.AreEqual(4, r.Diferencias.Single(d => d.Sku == "A/2").CantidadCalculada);
            Assert.AreEqual("A/2", r.ConSufijo.Single().Sku, "los «/N» salen aparte, cuadren o no");
            Assert.AreEqual(1, r.Resumen.ConSufijo);
            // K: 0 montados + (9 − 1) / 2 = 4 montables; K y Kx2 no son el mismo grupo: K = 4, Kx2 = 4 / 2 = 2.
            Assert.AreEqual(4, r.Diferencias.Single(d => d.Sku == "K").CantidadCalculada);
            Assert.AreEqual(2, r.Diferencias.Single(d => d.Sku == "Kx2").CantidadCalculada);
            Assert.AreEqual("ProductoNoExiste", r.Diferencias.Single(d => d.Sku == "Z").Motivo);
            Assert.IsFalse(r.Diferencias.Any(d => d.Sku == "AFBA"));
            A.CallTo(() => datos.LeerStocks(A<IReadOnlyList<string>>.That.Matches(l => l.Contains("C1") && l.Contains("A") && !l.Contains("Z")),
                A<IReadOnlyList<string>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Servicio_SumaLoDeDentroDeLosKitsMontados_SinMontablesNiKitsDeKits_YCalculaLosLotes()
        {
            var listados = A.Fake<ILectorListadosAmazon>();
            A.CallTo(() => listados.LeerAsync(false)).Returns(new InformeListadosAmazon
            {
                Listados = new List<ListadoAmazon> { L("43230", 0), L("43229", 0), L("43230+B", 0), L("43230+Z", 3), L("43230x100", 0) }
            });
            ILectorDatosStockAmazon datos = Datos(
                new List<FichaProductoAmazon>
                {
                    new FichaProductoAmazon { Producto = "43230", Estado = 0 },
                    new FichaProductoAmazon { Producto = "43229", Estado = 0 },
                    new FichaProductoAmazon { Producto = "B", Estado = 0 }
                },
                new List<ComponenteKitAmazon> { new ComponenteKitAmazon { Kit = "43229", Componente = "43230", Cantidad = 70 } },
                new List<CantidadesStockAlmacen>
                {
                    new CantidadesStockAlmacen { Producto = "43230", Almacen = "ALG", Stock = 151 },
                    new CantidadesStockAlmacen { Producto = "43229", Almacen = "ALG", Stock = 9 },
                    new CantidadesStockAlmacen { Producto = "CAJA", Almacen = "ALG", Stock = 2 },
                    new CantidadesStockAlmacen { Producto = "B", Almacen = "ALG", Stock = 4 }
                });
            // «CAJA» (un kit que no está en Amazon) lleva 5 kits 43229.
            A.CallTo(() => datos.LeerKitsQueContienen(A<IReadOnlyList<string>>._)).Returns(new List<ComponenteKitAmazon>
            {
                new ComponenteKitAmazon { Kit = "43229", Componente = "43230", Cantidad = 70 },
                new ComponenteKitAmazon { Kit = "CAJA", Componente = "43229", Cantidad = 5 }
            });

            ResultadoStockAmazonSombra r = await new ServicioStockAmazonSombra(listados, datos).CalcularAsync(refrescarInforme: false);

            DiferenciaStockAmazonDTO De(string sku) => r.Diferencias.Single(d => d.Sku == sku);
            Assert.AreEqual(151 + (9 * 70), De("43230").CantidadCalculada, "solo los 9 montados: ni los 2 montables ni los que van dentro de CAJA");
            Assert.AreEqual(630, De("43230").UnidadesEnKits);
            CollectionAssert.AreEqual(new[] { "43229" }, De("43230").KitsDesmontables);
            Assert.AreEqual(9 + (2 * 5) + 2, De("43229").CantidadCalculada, "los suyos, los de dentro de CAJA y 151 / 70 = 2 montables con lo suelto");
            Assert.AreEqual(7, De("43230x100").CantidadCalculada, "781 / 100");
            Assert.AreEqual(4, De("43230+B").CantidadCalculada);
            Assert.AreEqual("Lote", De("43230+B").Tipo);
            Assert.AreEqual("ACeroConStock", De("43230+B").Motivo);
            Assert.AreEqual("SkuNoReconocido", De("43230+Z").Motivo);
            Assert.IsNull(De("43230+Z").CantidadCalculada);
            A.CallTo(() => datos.LeerFichas(A<IReadOnlyList<string>>.That.Matches(l => l.Contains("B") && l.Contains("Z") && !l.Any(p => p.Contains("+")))))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => datos.LeerStocks(A<IReadOnlyList<string>>.That.Matches(l => l.Contains("CAJA") && !l.Contains("Z")), A<IReadOnlyList<string>>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void LectorSql_KitsQueContienen_PorElComponente_SinFicticios_YSinBloquear()
        {
            string sql = LectorDatosStockAmazonSql.ConstruirSql(LectorDatosStockAmazonSql.SQL_KITS_QUE_CONTIENEN, 2);

            StringAssert.Contains(sql, "k.[NúmeroAsociado] IN (@p0, @p1)");
            StringAssert.Contains(sql, "p.Ficticio = 0");
            Assert.AreEqual(2, sql.Split(new[] { "NOLOCK" }, StringSplitOptions.None).Length - 1);
        }

        [TestMethod]
        public async Task Servicio_SinListados_NoVaALaBaseDeDatos()
        {
            var listados = A.Fake<ILectorListadosAmazon>();
            A.CallTo(() => listados.LeerAsync(A<bool>._)).Returns(new InformeListadosAmazon());
            var datos = A.Fake<ILectorDatosStockAmazon>();

            ResultadoStockAmazonSombra r = await new ServicioStockAmazonSombra(listados, datos).CalcularAsync(true);

            Assert.AreEqual(0, r.Resumen.Listados);
            A.CallTo(datos).MustNotHaveHappened();
        }

        [TestMethod]
        public void LectorSql_TandasDe500_YUnParametroPorProducto()
        {
            List<string> productos = Enumerable.Range(0, 1201).Select(i => i.ToString()).ToList();

            List<List<string>> tandas = LectorDatosStockAmazonSql.Tandas(productos).ToList();

            CollectionAssert.AreEqual(new[] { 500, 500, 201 }, tandas.Select(t => t.Count).ToList());
            string sql = LectorDatosStockAmazonSql.ConstruirSql(LectorDatosStockAmazonSql.SQL_FICHAS, 3);
            StringAssert.Contains(sql, "IN (@p0, @p1, @p2)");
            StringAssert.Contains(sql, "NOLOCK");
        }

        // --- Caché y resumen del job ---

        [TestMethod]
        public async Task Cache_ReutilizaLaUltimaPasada_SalvoQueSePidaRecalcular()
        {
            CacheStockAmazonSombra.Vaciar();
            int calculos = 0;
            Func<Task<ResultadoStockAmazonSombra>> calcular = () =>
            {
                calculos++;
                return Task.FromResult(new ResultadoStockAmazonSombra { Calculado = new DateTime(2026, 12, 3, 6, 40, 0) });
            };
            DateTime ahora = new DateTime(2026, 12, 3, 9, 0, 0);

            await CacheStockAmazonSombra.ObtenerAsync(calcular, false, ahora);
            await CacheStockAmazonSombra.ObtenerAsync(calcular, false, ahora);
            Assert.AreEqual(1, calculos);
            await CacheStockAmazonSombra.ObtenerAsync(calcular, true, ahora);
            Assert.AreEqual(2, calculos);
            await CacheStockAmazonSombra.ObtenerAsync(calcular, false, ahora.AddHours(CacheStockAmazonSombra.HORAS_VALIDEZ));
            Assert.AreEqual(3, calculos, "pasada caducada");
            CacheStockAmazonSombra.Vaciar();
        }

        [TestMethod]
        public void Job_ResumenParaElmah_ConEtiquetaYPrimerasDiferencias()
        {
            var r = new ResultadoStockAmazonSombra
            {
                InformeAmazon = "R9",
                EstrategiaDuplicados = "Repartida",
                Resumen = new ResumenStockAmazonDTO { Listados = 3, EnvioPropio = 2, Fba = 1, Diferencias = 1, PorMotivo = { ["ACeroConStock"] = 1 } },
                Diferencias = { new DiferenciaStockAmazonDTO { Sku = "32745", CantidadAmazon = 0, CantidadCalculada = 7, Motivo = "ACeroConStock" } }
            };

            string texto = StockAmazonSombraJobsService.Resumen(r);

            StringAssert.StartsWith(texto, StockAmazonSombraJobsService.ETIQUETA);
            StringAssert.Contains(texto, "ACeroConStock 1");
            StringAssert.Contains(texto, "32745 Amazon 0 / NestoAPI 7");
        }
    }
}
