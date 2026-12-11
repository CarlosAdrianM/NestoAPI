using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Abandono;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Calidad.Encuestas;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PedidosVenta.Anomalias;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Carlos 11/12/26: la deuda de un cliente se mira SOLO en las empresas 1 y 3, y la 3 cuenta como la 1 (EmpresasDeLaDeuda). En cada sitio,
    /// un apunte pendiente en la empresa 4 que NO cuenta y uno en la 3 que SÍ. (PlazosPago, ExtractosCliente, avisos de facturas vencidas y
    /// la guardia de anulación tienen los suyos en sus ficheros de tests.)
    /// </summary>
    [TestClass]
    public class EmpresasDeLaDeudaTests
    {
        private const string CLIENTE = "31517";

        private static ExtractoCliente Apunte(string empresa, decimal pendiente, string documento = "NV2600001", int orden = 1,
            string tipo = "2", string formaPago = "EFC", DateTime? fecha = null, DateTime? vencimiento = null, string contacto = "0")
            => new ExtractoCliente
            {
                Empresa = empresa,
                Número = CLIENTE,
                Contacto = contacto,
                Nº_Orden = orden,
                Nº_Documento = documento,
                ImportePdte = pendiente,
                Importe = pendiente,
                TipoApunte = tipo,
                FormaPago = formaPago,
                Fecha = fecha ?? new DateTime(2026, 11, 1),
                FechaVto = vencimiento ?? new DateTime(2026, 12, 1)
            };

        private static DbSet<T> FakeDbSet<T>(IEnumerable<T> datos) where T : class
        {
            IQueryable<T> data = datos.ToList().AsQueryable();
            DbSet<T> set = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)set).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)set).Provider).Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)set).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)set).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)set).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            A.CallTo(() => set.AsNoTracking()).Returns(set);
            return set;
        }

        // ----- La regla -----

        [TestMethod]
        public void Regla_Cuentan1Y3ConOSinRelleno_YNadaMas()
        {
            Assert.IsTrue(EmpresasDeLaDeuda.Cuenta("1"));
            Assert.IsTrue(EmpresasDeLaDeuda.Cuenta("3  "));
            Assert.IsFalse(EmpresasDeLaDeuda.Cuenta("4"));
            Assert.IsFalse(EmpresasDeLaDeuda.Cuenta("2"));
            Assert.IsFalse(EmpresasDeLaDeuda.Cuenta(null));
            CollectionAssert.AreEqual(new[] { "1", "3" }, EmpresasDeLaDeuda.Todas);
            Assert.AreEqual("'1', '3'", EmpresasDeLaDeuda.SQL_LISTA);
        }

        [TestMethod]
        public void Regla_QueCuentan_De1O3LasDos_DeOtraSoloEsa()
        {
            CollectionAssert.AreEqual(new[] { "1", "3" }, EmpresasDeLaDeuda.QueCuentan("1"));
            CollectionAssert.AreEqual(new[] { "1", "3" }, EmpresasDeLaDeuda.QueCuentan("3  "));
            CollectionAssert.AreEqual(new[] { "1", "3" }, EmpresasDeLaDeuda.QueCuentan(null));
            CollectionAssert.AreEqual(new[] { "4" }, EmpresasDeLaDeuda.QueCuentan("4 "));
        }

        // ----- Reparto propio: a qué empresa va el cobro (#807) y lo «a cuenta» (#801) -----

        private static EnviosAgencia Envio(decimal reembolso = 0m)
            => new EnviosAgencia { Numero = 250001, Empresa = "1", Pedido = 930001, Cliente = CLIENTE, Contacto = "0", Reembolso = reembolso };

        [TestMethod]
        public void CobroEnvio_FacturaPendienteEnLa4NoCuenta_YEnLa3Si()
        {
            var facturas = new[] { new FacturaPedidoReparto { Pedido = 930001, Empresa = "1", Factura = "GB2601741" } };

            CobroEnvioReparto solo4 = EmpresaDelCobroReparto.DeEnvio(Envio(50m), facturas, new[] { Apunte("4", 50m, "GB2601741", 4) }, "1");
            CobroEnvioReparto con3 = EmpresaDelCobroReparto.DeEnvio(Envio(50m), facturas,
                new[] { Apunte("4", 80m, "GB2601741", 4), Apunte("3", 50m, "GB2601741", 3) }, "1");

            Assert.IsNull(solo4.Movimiento, "El apunte de la 4 no se liquida");
            Assert.AreEqual("1", solo4.Empresa, "Sin pendiente que cuente, la empresa de la factura del pedido");
            Assert.AreEqual("3", con3.Empresa);
            Assert.AreEqual(3, con3.Movimiento.Nº_Orden, "El de la 3, aunque el de la 4 pendiente más");
        }

        [TestMethod]
        public void CobroEnvio_SinFacturar_PorImporteSoloEn1O3()
        {
            CobroEnvioReparto solo4 = EmpresaDelCobroReparto.DeEnvio(Envio(25m), null, new[] { Apunte("4", 25m, "NV1900001", 4) }, "1");
            CobroEnvioReparto con3 = EmpresaDelCobroReparto.DeEnvio(Envio(25m), null, new[] { Apunte("3", 25m, "GB2600001", 3) }, "1");

            Assert.IsNull(solo4.Movimiento);
            Assert.AreEqual("1", solo4.Empresa);
            Assert.AreEqual("3", con3.Empresa);
            Assert.AreEqual(3, con3.Movimiento.Nº_Orden);
        }

        [TestMethod]
        public void DeACuenta_UltimaPendienteDeLa4_VaALa1_YDeLa3ALa3()
        {
            Assert.AreEqual("1", EmpresaDelCobroReparto.DeACuenta(null, "4"));
            Assert.AreEqual("3", EmpresaDelCobroReparto.DeACuenta(null, "3  "));
        }

        [TestMethod]
        public async Task LeerEmpresaUltimaPendiente_LaDeLa4NoCuenta_AunqueSeaLaMasReciente()
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<ExtractoCliente> extracto = FakeDbSet(new[]
            {
                Apunte("3", 20m, "GB2600001", 3, fecha: new DateTime(2026, 10, 1)),
                Apunte("4", 14.40m, "NV1900001", 4, fecha: new DateTime(2026, 12, 1))
            });
            A.CallTo(() => db.ExtractosCliente).Returns(extracto);
            var repositorio = new RepositorioCobrosReparto(db, A.Fake<IContabilidadService>());

            Assert.AreEqual("3", await repositorio.LeerEmpresaUltimaPendiente(CLIENTE));
        }

        [TestMethod]
        public async Task LeerEmpresaUltimaPendiente_SoloLa4_NadaPendiente()
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<ExtractoCliente> extracto = FakeDbSet(new[] { Apunte("4", 14.40m, "NV1900001", 4) });
            A.CallTo(() => db.ExtractosCliente).Returns(extracto);
            var repositorio = new RepositorioCobrosReparto(db, A.Fake<IContabilidadService>());

            Assert.IsNull(await repositorio.LeerEmpresaUltimaPendiente(CLIENTE));
        }

        [TestMethod]
        public void ReembolsoDesfasado_PendienteEfectivo_SoloDe1Y3()
        {
            decimal pendiente = ReembolsoDesfasadoRepartoPropio.PendienteEfectivoDeLasFacturas(CLIENTE, new[] { "GB2601741" }, new[]
            {
                Apunte("3", 510.15m, "GB2601741", 3),
                Apunte("4", 99m, "GB2601741", 4)
            });

            Assert.AreEqual(510.15m, pendiente);
        }

        // ----- Rapports: nivel de riesgo de pagos -----

        [TestMethod]
        public void NivelRiesgoPagos_ImpagadoEnLa4NoCuenta_YEnLa3Si()
        {
            DateTime hoy = new DateTime(2026, 12, 11);
            IQueryable<ExtractoCliente> solo4 = new[] { Apunte("4", 50m, tipo: Constantes.TiposExtractoCliente.IMPAGADO, vencimiento: hoy.AddDays(-100)) }.AsQueryable();
            IQueryable<ExtractoCliente> con3 = new[]
            {
                Apunte("4", 50m, tipo: Constantes.TiposExtractoCliente.IMPAGADO, vencimiento: hoy.AddDays(-100)),
                Apunte("3", 30m, tipo: Constantes.TiposExtractoCliente.IMPAGADO, vencimiento: hoy.AddDays(-10))
            }.AsQueryable();

            Assert.AreEqual(Constantes.NivelRiesgoPagos.NO_TIENE_DEUDA, ServicioRapports.NivelRiesgoPagos(false, solo4, CLIENTE, "0", hoy));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_IMPAGADOS_PENDIENTES, ServicioRapports.NivelRiesgoPagos(false, con3, CLIENTE, "0", hoy));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.CONTADO_RIGUROSO, ServicioRapports.NivelRiesgoPagos(true, con3, CLIENTE, "0", hoy));
        }

        [TestMethod]
        public void NivelRiesgoPagos_DeudaVencidaYNoVencida_SoloDe1Y3()
        {
            DateTime hoy = new DateTime(2026, 12, 11);
            IQueryable<ExtractoCliente> vencida = new[]
            {
                Apunte("4", 50m, vencimiento: hoy.AddDays(-100)),
                Apunte("1", 30m, vencimiento: hoy.AddDays(20))
            }.AsQueryable();

            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_NO_VENCIDA, ServicioRapports.NivelRiesgoPagos(false, vencida, CLIENTE, "0", hoy));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA, ServicioRapports.NivelRiesgoPagos(false,
                new[] { Apunte("3", 50m, vencimiento: hoy.AddDays(-5)) }.AsQueryable(), CLIENTE, "0", hoy));
        }

        // ----- Las consultas SQL (no se ejecutan aquí: se comprueba que llevan la regla y no la empresa sola) -----

        [TestMethod]
        public void Sql_RiesgoAbandono_ImpagosYDeudaEn1Y3()
        {
            StringAssert.Contains(RepositorioRiesgoAbandonoSql.SQL_CARTERA, "e.Empresa IN ('1', '3') AND e.Fecha < @Manana");
            Assert.IsFalse(RepositorioRiesgoAbandonoSql.SQL_CARTERA.Contains("e.Empresa = '1' AND e.Fecha < @Manana"));
        }

        [TestMethod]
        public void Sql_Encuestas_ImpagoSinLiquidarEn1Y3()
        {
            StringAssert.Contains(LectorEncuestasSql.SQL_IMPAGOS, "e.Empresa IN ('1', '3') AND e.TipoApunte = '4'");
            Assert.IsFalse(LectorEncuestasSql.SQL_IMPAGOS.Contains("e.Empresa = @empresa"));
        }

        [TestMethod]
        public void Sql_AnomaliasPedido_DeudaEn1Y3AunqueElPedidoSeaDeLa3()
        {
            StringAssert.Contains(RepositorioAnomaliasPedidoSql.SQL_DEUDA, "e.Empresa IN ('1', '3') AND e.Número = @cliente");
            Assert.IsFalse(RepositorioAnomaliasPedidoSql.SQL_DEUDA.Contains("e.Empresa = @empresa"));
        }

        // ----- Enlaces de pago: ¿el pedido está pagado? (la factura GB de un pedido de la 1 está en la 3) -----

        private static NVEntities BdPedidoFacturado(params ExtractoCliente[] apuntes)
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<LinPedidoVta> lineas = FakeDbSet(new[]
            {
                new LinPedidoVta { Empresa = "1", Número = 930001, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "GB2601741" }
            });
            A.CallTo(() => db.LinPedidoVtas).Returns(lineas);
            DbSet<ExtractoCliente> extracto = FakeDbSet(apuntes);
            A.CallTo(() => db.ExtractosCliente).Returns(extracto);
            return db;
        }

        [TestMethod]
        public void PedidosPagados_FacturaPagadaEnLa3_Pagado_YLoDeLa4NoCuenta()
        {
            NVEntities conLa3 = BdPedidoFacturado(Apunte("3", 0m, "GB2601741", 3), Apunte("4", 50m, "GB2601741", 4));
            NVEntities soloLa4 = BdPedidoFacturado(Apunte("4", 0m, "GB2601741", 4));

            Assert.IsTrue(LectorEnlacesPagoPedido.PedidosPagados(conLa3, "1", CLIENTE, new List<int> { 930001 }).Contains(930001),
                "Su factura de la 3 no debe nada; el pendiente de la 4 no cuenta");
            Assert.IsFalse(LectorEnlacesPagoPedido.PedidosPagados(soloLa4, "1", CLIENTE, new List<int> { 930001 }).Contains(930001),
                "Sin apuntes en la 1 ni en la 3, no se sabe que esté pagado");
        }

        // ----- Reembolso pendiente de las facturas del pedido -----

        [TestMethod]
        public void PendienteEfectivoDeFacturas_En1Y3_LoDeLa4No()
        {
            IQueryable<ExtractoCliente> extracto = new[]
            {
                Apunte("3", 70m, "GB2601741  ", 3),
                Apunte("1", 30m, "NV2601000", 1),
                Apunte("4", 99m, "GB2601741", 4)
            }.AsQueryable();

            decimal pendiente = ServicioPedidosVenta.PendienteEfectivoDeFacturas(extracto, "1", CLIENTE, new List<string> { "GB2601741", "NV2601000" });

            Assert.AreEqual(100m, pendiente);
        }
    }
}
