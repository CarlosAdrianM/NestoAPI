using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Cobros;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.Cobros;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 396 de Novedades: datos de transferencia de un pedido prepago (IBAN y beneficiario
    /// del mismo sitio que el aviso de facturas vencidas, concepto con cliente y pedido, e importe).
    /// </summary>
    [TestClass]
    public class ServicioDatosTransferenciaPedidoTests
    {
        private const string IBAN = "ES91 2100 0418 4502 0005 1332";
        private const string TITULAR = "NUEVA VISION, S.A.";

        private NVEntities db;
        private DbSet<CabPedidoVta> fakeCabeceras;
        private DbSet<LinPedidoVta> fakeLineas;
        private DbSet<Banco> fakeBancos;
        private DbSet<Empresa> fakeEmpresas;
        private DbSet<PlazoPago> fakePlazos;
        private DbSet<EfectoPedidoVenta> fakeEfectos;
        private ILectorDatosPagoEmpresa lector;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeCabeceras = FakeDbSet<CabPedidoVta>();
            fakeLineas = FakeDbSet<LinPedidoVta>();
            fakeBancos = FakeDbSet<Banco>();
            fakeEmpresas = FakeDbSet<Empresa>();
            A.CallTo(() => db.CabPedidoVtas).Returns(fakeCabeceras);
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);
            A.CallTo(() => db.Bancos).Returns(fakeBancos);
            A.CallTo(() => db.Empresas).Returns(fakeEmpresas);
            ConfigurarFakeDbSet(fakeCabeceras, new List<CabPedidoVta>());
            ConfigurarFakeDbSet(fakeLineas, new List<LinPedidoVta>());
            ConfigurarFakeDbSet(fakeBancos, new List<Banco>());
            ConfigurarFakeDbSet(fakeEmpresas, new List<Empresa>());
            fakePlazos = FakeDbSet<PlazoPago>();
            fakeEfectos = FakeDbSet<EfectoPedidoVenta>();
            A.CallTo(() => db.PlazosPago).Returns(fakePlazos);
            A.CallTo(() => db.EfectosPedidosVentas).Returns(fakeEfectos);
            ConfigurarFakeDbSet(fakePlazos, new List<PlazoPago>
            {
                Plazos("PRE", 1, 0, 0),
                Plazos("CONTADO", 1, 0, 0),
                Plazos("E1/30", 2, 0, 30)
            });
            ConfigurarFakeDbSet(fakeEfectos, new List<EfectoPedidoVenta>());

            lector = A.Fake<ILectorDatosPagoEmpresa>();
            A.CallTo(() => lector.Leer(A<string>._)).Returns(new DatosPagoAviso { Iban = IBAN, Titular = TITULAR });
        }

        [TestMethod]
        public async Task Leer_PedidoQueNoExiste_DevuelveNull()
        {
            var servicio = new ServicioDatosTransferenciaPedido(db, lector);

            Assert.IsNull(await servicio.Leer("1", 927160));
        }

        [TestMethod]
        public async Task Leer_PedidoPrepago_DevuelveIbanTitularConceptoEImporteDelPedido()
        {
            ConfigurarPedido("29606     ", 100.10M, 21.02M, 999M);
            var servicio = new ServicioDatosTransferenciaPedido(db, lector);

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.AreEqual("29606", datos.Cliente);
            Assert.AreEqual(927160, datos.Pedido);
            Assert.AreEqual(IBAN, datos.Iban);
            Assert.AreEqual(TITULAR, datos.Titular);
            Assert.AreEqual("Cliente 29606 - Pedido 927160", datos.Concepto);
            Assert.AreEqual(121.12M, datos.Importe, "Las líneas con estado -99 no cuentan, como en el pedido de Nesto");
            A.CallTo(() => lector.Leer("1")).MustHaveHappened();
        }

        [TestMethod]
        public async Task Leer_TextoParaCopiar_UnaLineaPorDato()
        {
            ConfigurarPedido("29606", 1234.5M);
            var servicio = new ServicioDatosTransferenciaPedido(db, lector);

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.AreEqual(
                "IBAN: " + IBAN + Environment.NewLine +
                "Beneficiario: " + TITULAR + Environment.NewLine +
                "Concepto: Cliente 29606 - Pedido 927160" + Environment.NewLine +
                "Importe: 1.234,50 €",
                datos.Texto);
        }

        [TestMethod]
        public void Texto_SinImporteNiTitular_NoSacaEsasLineas()
        {
            string texto = ServicioDatosTransferenciaPedido.Texto(new DatosTransferenciaPedidoDTO
            {
                Iban = IBAN,
                Concepto = ServicioDatosTransferenciaPedido.Concepto("29606", 927160),
                Importe = 0
            });

            Assert.AreEqual("IBAN: " + IBAN + Environment.NewLine + "Concepto: Cliente 29606 - Pedido 927160", texto);
        }

        [TestMethod]
        public async Task Leer_SinCuentaBancaria_IbanNull()
        {
            ConfigurarPedido("29606", 10M);
            A.CallTo(() => lector.Leer(A<string>._)).Returns(new DatosPagoAviso { Iban = "  ", Titular = TITULAR });
            var servicio = new ServicioDatosTransferenciaPedido(db, lector);

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.IsNull(datos.Iban);
            Assert.IsFalse(datos.Texto.Contains("IBAN"));
        }

        [TestMethod]
        public void LectorDatosPagoEmpresa_LeeElIbanDeBancosYElTitularDeEmpresas()
        {
            ConfigurarFakeDbSet(fakeBancos, new List<Banco>
            {
                new Banco { Empresa = "1", Número = "1", Pais = "ES", DC_IBAN = "91", Entidad = "2100", Sucursal = "0418", DC = "45", Nº_Cuenta = "0200051332" }
            });
            ConfigurarFakeDbSet(fakeEmpresas, new List<Empresa>
            {
                new Empresa { Número = "1", Nombre = TITULAR + "     " }
            });

            DatosPagoAviso datos = new LectorDatosPagoEmpresa(db).Leer("1");

            Assert.AreEqual(IBAN, datos.Iban);
            Assert.AreEqual(TITULAR, datos.Titular);
        }

        // ----- Sugerencia 1686: plazos con entrada (María José, pedido 933217: TRN con E1/30, 450 €) -----

        private static readonly DateTime HOY = new DateTime(2026, 12, 15);

        private static PlazoPago Plazos(string numero, byte plazos, byte diasPrimero, byte diasEntre, byte mesesPrimero = 0, bool senal = false)
            => new PlazoPago { Empresa = "1", Número = numero.PadRight(10), Nº_Plazos = plazos, DíasPrimerPlazo = diasPrimero, DíasEntrePlazos = diasEntre, MesesPrimerPlazo = mesesPrimero, Señal = senal };

        [TestMethod]
        public async Task Leer_PlazosConEntrada_ImporteEsLaEntradaYTotalAparte_Sugerencia1686()
        {
            ConfigurarPedido("29606", "E1/30", 450M);
            var servicio = new ServicioDatosTransferenciaPedido(db, lector) { Hoy = () => HOY };

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.IsTrue(datos.TieneEntrada);
            Assert.AreEqual(225M, datos.Importe);
            Assert.AreEqual(450M, datos.ImporteTotal);
            StringAssert.Contains(datos.Texto, "Importe: 225,00 € (entrada)");
            StringAssert.Contains(datos.Texto, "Total del pedido: 450,00 €");
        }

        [TestMethod]
        public async Task Leer_Prepago_SinEntrada_ImporteYTotalIguales()
        {
            ConfigurarPedido("29606", 1234.5M);
            var servicio = new ServicioDatosTransferenciaPedido(db, lector) { Hoy = () => HOY };

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.IsFalse(datos.TieneEntrada);
            Assert.AreEqual(1234.5M, datos.Importe);
            Assert.AreEqual(1234.5M, datos.ImporteTotal);
            Assert.IsFalse(datos.Texto.Contains("Total del pedido"));
        }

        [TestMethod]
        public async Task Leer_EfectosAMano_QueSumanElTotal_LaEntradaEsLoQueVenceHoy()
        {
            ConfigurarPedido("29606", "E1/30", 300M);
            ConfigurarFakeDbSet(fakeEfectos, new List<EfectoPedidoVenta>
            {
                new EfectoPedidoVenta { Empresa = "1", Pedido = 927160, FechaVencimiento = HOY, Importe = 100M },
                new EfectoPedidoVenta { Empresa = "1", Pedido = 927160, FechaVencimiento = HOY.AddDays(30), Importe = 200M },
                new EfectoPedidoVenta { Empresa = "1", Pedido = 111111, FechaVencimiento = HOY, Importe = 999M }
            });
            var servicio = new ServicioDatosTransferenciaPedido(db, lector) { Hoy = () => HOY };

            DatosTransferenciaPedidoDTO datos = await servicio.Leer("1", 927160);

            Assert.IsTrue(datos.TieneEntrada);
            Assert.AreEqual(100M, datos.Importe, "manda el efecto a mano, no la mitad de E1/30");
            Assert.AreEqual(300M, datos.ImporteTotal);
        }

        [TestMethod]
        public void Regla_UnPlazo_NuncaHayEntrada()
        {
            EntradaPedido contado = ReglaEntradaPedido.Calcular(450M, Plazos("CONTADO", 1, 0, 0), null, HOY);
            EntradaPedido pre = ReglaEntradaPedido.Calcular(450M, Plazos("PRE", 1, 0, 0), null, HOY);
            EntradaPedido a30 = ReglaEntradaPedido.Calcular(450M, Plazos("1/30", 1, 30, 0), null, HOY);

            foreach (EntradaPedido e in new[] { contado, pre, a30 })
            {
                Assert.IsFalse(e.TieneEntrada);
                Assert.AreEqual(450M, e.Importe);
                Assert.AreEqual(450M, e.ImporteTotal);
            }
        }

        [TestMethod]
        public void Regla_DosPlazosSinEntrada_2a30y60_PagaElTotal()
        {
            EntradaPedido e = ReglaEntradaPedido.Calcular(450M, Plazos("2/30", 2, 30, 30), null, HOY);

            Assert.IsFalse(e.TieneEntrada);
            Assert.AreEqual(450M, e.Importe);
        }

        [TestMethod]
        public void Regla_PrimerPlazoAUnMes_NoEsEntrada()
        {
            Assert.IsFalse(ReglaEntradaPedido.Calcular(450M, Plazos("2M", 2, 0, 0, mesesPrimero: 1), null, HOY).TieneEntrada);
        }

        [TestMethod]
        public void Regla_DosPlazosConEntrada_LaMitad()
        {
            EntradaPedido e = ReglaEntradaPedido.Calcular(450M, Plazos("E1/30", 2, 0, 30), null, HOY);

            Assert.IsTrue(e.TieneEntrada);
            Assert.AreEqual(225M, e.Importe);
            Assert.AreEqual(ReglaEntradaPedido.ORIGEN_PLAZOS, e.Origen);
        }

        [TestMethod]
        public void Regla_TresPlazosConEntrada_UnTercioYElCentimoEnElUltimo()
        {
            EntradaPedido e = ReglaEntradaPedido.Calcular(100M, Plazos("E2/30", 3, 0, 30), null, HOY);

            Assert.IsTrue(e.TieneEntrada);
            Assert.AreEqual(33.33M, e.Importe, "como prdCrearFacturaVta: ROUND(100 / 3, 2) y el último 33,34");
        }

        [TestMethod]
        public void Regla_CentimosQueNoSeReparten_SeRedondeaComoLaFactura()
        {
            // 100,01 / 2 = 50,005 → 50,01 (AwayFromZero, como ROUND de SQL) y el último 50,00.
            Assert.AreEqual(50.01M, ReglaEntradaPedido.Calcular(100.01M, Plazos("E1/30", 2, 0, 30), null, HOY).Importe);
            // 450,05 / 3 = 150,0166… → 150,02.
            Assert.AreEqual(150.02M, ReglaEntradaPedido.Calcular(450.05M, Plazos("E2/30", 3, 0, 30), null, HOY).Importe);
        }

        [TestMethod]
        public void Regla_ConSenal_ElPrimeroVenceEnLaFechaDeLaFactura_EsEntrada()
        {
            EntradaPedido e = ReglaEntradaPedido.Calcular(300M, Plazos("S30", 2, 30, 30, senal: true), null, HOY);

            Assert.IsTrue(e.TieneEntrada);
            Assert.AreEqual(150M, e.Importe);
        }

        [TestMethod]
        public void Regla_EfectosAManoQueNoSumanElTotal_SeIgnoranComoEnLaFactura()
        {
            var efectos = new List<EfectoPedidoVenta> { new EfectoPedidoVenta { FechaVencimiento = HOY, Importe = 100M } };

            EntradaPedido e = ReglaEntradaPedido.Calcular(450M, Plazos("E1/30", 2, 0, 30), efectos, HOY);

            Assert.AreEqual(225M, e.Importe);
            Assert.AreEqual(ReglaEntradaPedido.ORIGEN_PLAZOS, e.Origen);
        }

        [TestMethod]
        public void Regla_EfectosAManoSinNadaQueVenzaHoy_PagaElTotal()
        {
            var efectos = new List<EfectoPedidoVenta>
            {
                new EfectoPedidoVenta { FechaVencimiento = HOY.AddDays(10), Importe = 100M },
                new EfectoPedidoVenta { FechaVencimiento = HOY.AddDays(40), Importe = 350M }
            };

            EntradaPedido e = ReglaEntradaPedido.Calcular(450M, Plazos("E1/30", 2, 0, 30), efectos, HOY);

            Assert.IsFalse(e.TieneEntrada);
            Assert.AreEqual(450M, e.Importe);
        }

        [TestMethod]
        public void Regla_TotalCeroONegativo_SinEntrada()
        {
            Assert.IsFalse(ReglaEntradaPedido.Calcular(0M, Plazos("E1/30", 2, 0, 30), null, HOY).TieneEntrada);
            Assert.IsFalse(ReglaEntradaPedido.Calcular(-50M, Plazos("E1/30", 2, 0, 30), null, HOY).TieneEntrada);
        }

        private void ConfigurarPedido(string cliente, params decimal[] totalesLineas) => ConfigurarPedido(cliente, "PRE", totalesLineas);

        private void ConfigurarPedido(string cliente, string plazosPago, params decimal[] totalesLineas)
        {
            ConfigurarFakeDbSet(fakeCabeceras, new List<CabPedidoVta>
            {
                new CabPedidoVta { Empresa = "1", Número = 927160, Nº_Cliente = cliente, Forma_Pago = "TRN", PlazosPago = plazosPago.PadRight(10) }
            });
            List<LinPedidoVta> lineas = new List<LinPedidoVta>();
            for (int i = 0; i < totalesLineas.Length; i++)
            {
                lineas.Add(new LinPedidoVta
                {
                    Empresa = "1",
                    Número = 927160,
                    Nº_Orden = i + 1,
                    Total = totalesLineas[i],
                    // La tercera línea, si la hay, está anulada (-99) y no cuenta
                    Estado = (short)(i == 2 ? -99 : -1)
                });
            }
            lineas.Add(new LinPedidoVta { Empresa = "1", Número = 111111, Nº_Orden = 99, Total = 5000M, Estado = -1 }); // otro pedido
            ConfigurarFakeDbSet(fakeLineas, lineas);
        }

        private static DbSet<T> FakeDbSet<T>() where T : class
            => A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());

        private static void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, List<T> lista) where T : class
        {
            IQueryable<T> data = lista.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
        }
    }
}
