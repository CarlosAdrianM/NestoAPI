using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using NestoAPI.Tests.Controllers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Novedad 1747 (Carlos 21/12/26): el reembolso de una agencia de fuera liquida primero la factura de SU pedido (cliente 31517,
    /// pedido 933261, factura NV2620252, 97,97 €), en las empresas de la deuda; sin factura pendiente, la elección de siempre; con la
    /// factura en otra empresa, como antes (no se liquida entre empresas).
    /// </summary>
    [TestClass]
    public class ReglaFacturaPedidoReembolsoTests
    {
        private const string CLIENTE = Constantes.ClientesEspeciales.TIENDA_ONLINE;   // 31517, el del caso
        private const string OTRO_CLIENTE = "15000";
        private const int PEDIDO = 933261;
        private static readonly DateTime HOY = new DateTime(2026, 12, 21);

        private static EnviosAgencia Envio(decimal reembolso = 97.97M, string empresa = "1", int? pedido = PEDIDO, string cliente = CLIENTE)
            => new EnviosAgencia
            {
                Numero = 252500,
                Empresa = empresa,
                Agencia = 1,
                Cliente = cliente,
                Contacto = "0",
                Pedido = pedido,
                Vendedor = "NV",
                Reembolso = reembolso,
                Estado = Constantes.Agencias.ESTADO_ENTREGADO,
                Fecha = new DateTime(2026, 12, 15),
                Empresa1 = new Empresa { Número = "1", FormaPagoEfectivo = "EFC", DelegaciónVarios = "ALG", FormaVentaVarios = "DIR" },
                AgenciasTransporte = new AgenciaTransporte { Numero = 1, Nombre = "ASM", CuentaReembolsos = "55500001" }
            };

        private static FacturaPedidoReparto Factura(string factura, string empresa = "1", int pedido = PEDIDO)
            => new FacturaPedidoReparto { Pedido = pedido, Empresa = empresa, Factura = factura };

        private static ExtractoCliente Pendiente(int orden, string documento, decimal pendiente, string empresa = "1", DateTime? fecha = null,
            string estado = "NRM", string cliente = CLIENTE)
            => new ExtractoCliente
            {
                Nº_Orden = orden,
                Empresa = empresa,
                Número = cliente,
                Contacto = "0",
                Nº_Documento = documento,
                Importe = pendiente,
                ImportePdte = pendiente,
                Estado = estado,
                Fecha = fecha ?? new DateTime(2026, 12, 15),
                FechaVto = fecha ?? new DateTime(2026, 12, 15),
                Delegación = "ALG",
                FormaVenta = "VAR",
                Efecto = "1"
            };

        // ===== La regla, pura =====

        [TestMethod]
        public void CasoExacto_31517_EligeLaFacturaDelPedidoYNoLaDeudaAntiguaDelMismoImporte()
        {
            ExtractoCliente nv2620252 = Pendiente(2002, "NV2620252", 97.97M);
            ExtractoCliente antigua = Pendiente(1001, "NV2610001", 97.97M, fecha: new DateTime(2026, 10, 1));

            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(),
                new[] { Factura("NV2620252"), Factura("NV2610001", pedido: 920000) },
                new[] { antigua, nv2620252 });

            Assert.AreEqual(DecisionFacturaReembolso.FacturaDelPedido, eleccion.Decision);
            Assert.AreSame(nv2620252, eleccion.Movimiento);
        }

        [TestMethod]
        public void PedidoSinFactura_SinFacturaPendiente()
        {
            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(), new FacturaPedidoReparto[0],
                new[] { Pendiente(1001, "NV2610001", 97.97M) });

            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, eleccion.Decision);
            Assert.IsNull(eleccion.Movimiento);
        }

        [TestMethod]
        public void FacturaYaLiquidada_SinFacturaPendiente()
        {
            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(), new[] { Factura("NV2620252") },
                new[] { Pendiente(1001, "NV2610001", 97.97M) });

            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, eleccion.Decision);
        }

        [TestMethod]
        public void FacturaEnLa3ConElEnvioEnLa1_FacturaEnOtraEmpresaSinMovimiento()
        {
            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(), new[] { Factura("GB2600050", "3") },
                new[] { Pendiente(3003, "GB2600050", 97.97M, "3"), Pendiente(1001, "NV2610001", 97.97M) });

            Assert.AreEqual(DecisionFacturaReembolso.FacturaEnOtraEmpresa, eleccion.Decision);
            Assert.IsNull(eleccion.Movimiento);
            Assert.AreEqual("3", eleccion.EmpresaFactura);
            Assert.AreEqual("GB2600050", eleccion.DocumentoFactura);
        }

        [TestMethod]
        public void FacturaEnLa4_NoCuentaComoDeuda_SinFacturaPendiente()
        {
            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(), new[] { Factura("XX2600001", "4") },
                new[] { Pendiente(4004, "XX2600001", 97.97M, "4") });

            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, eleccion.Decision);
        }

        [TestMethod]
        public void ImporteDistinto_LiquidaIgualLaFacturaDelPedido()
        {
            ExtractoCliente factura = Pendiente(2002, "NV2620252", 150M);

            EleccionFacturaReembolso eleccion = ReglaFacturaPedidoReembolso.Elegir(Envio(), new[] { Factura("NV2620252") },
                new[] { factura, Pendiente(1001, "NV2610001", 97.97M) });

            Assert.AreSame(factura, eleccion.Movimiento, "Parcial: la factura del pedido, aunque otra deuda cuadre por importe");
        }

        [TestMethod]
        public void VariasFacturasDelPedido_LaQueCuadraYSiNingunaLaDeMayorPendiente()
        {
            ExtractoCliente grande = Pendiente(2001, "NV2620250", 120M);
            ExtractoCliente exacta = Pendiente(2002, "NV2620252", 97.97M);
            FacturaPedidoReparto[] facturas = { Factura("NV2620250"), Factura("NV2620252") };

            Assert.AreSame(exacta, ReglaFacturaPedidoReembolso.Elegir(Envio(), facturas, new[] { grande, exacta }).Movimiento);
            Assert.AreSame(grande, ReglaFacturaPedidoReembolso.Elegir(Envio(50M), facturas, new[] { exacta, grande }).Movimiento);
        }

        [TestMethod]
        public void DevolucionCursosYEstadosNoNormales_NoSeEligen()
        {
            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, ReglaFacturaPedidoReembolso.Elegir(Envio(-97.97M),
                new[] { Factura("NV2620252") }, new[] { Pendiente(2002, "NV2620252", -97.97M) }).Decision, "Devolución: como siempre");
            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, ReglaFacturaPedidoReembolso.Elegir(Envio(),
                new[] { Factura("CV2600877") }, new[] { Pendiente(2002, "CV2600877", 97.97M) }).Decision, "Cursos: aparte");
            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, ReglaFacturaPedidoReembolso.Elegir(Envio(),
                new[] { Factura("NV2620252") }, new[] { Pendiente(2002, "NV2620252", 97.97M, estado: "RHS") }).Decision, "Estado no normal");
            Assert.AreEqual(DecisionFacturaReembolso.SinFacturaPendiente, ReglaFacturaPedidoReembolso.Elegir(Envio(pedido: null),
                new[] { Factura("NV2620252") }, new[] { Pendiente(2002, "NV2620252", 97.97M) }).Decision, "Sin pedido");
        }

        // ===== En el servicio: el apunte del reembolso =====

        private NVEntities db;
        private IContabilidadService contabilidad;
        private List<LinPedidoVta> lineas;
        private List<ExtractoCliente> extracto;
        private List<PreContabilidad> apuntes;

        private TramitacionEnviosService Servicio()
        {
            db = A.Fake<NVEntities>();
            contabilidad = A.Fake<IContabilidadService>();
            apuntes = new List<PreContabilidad>();
            A.CallTo(() => db.LinPedidoVtas).Returns(FakeDbSet(lineas));
            A.CallTo(() => db.ExtractosCliente).Returns(FakeDbSet(extracto));
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.Ignored))
                .Invokes((NVEntities d, List<PreContabilidad> l) => apuntes.AddRange(l)).Returns(Task.FromResult(1));
            A.CallTo(() => contabilidad.ContabilizarDiario(db, A<string>.Ignored, "_Reembolso", A<string>.Ignored)).Returns(Task.FromResult(1250001));
            return new TramitacionEnviosService(db, contabilidad, () => HOY, A.Fake<IProcedimientosExtractoCliente>(), null,
                A.Fake<IFabricaAgenciasRemotas>(), null, null);
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).ReturnsLazily(() => new TestAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestAsyncEnumerator<T>(datos.GetEnumerator()));
            return fakeSet;
        }

        private static LinPedidoVta Linea(string factura, string empresa = "1", int pedido = PEDIDO)
            => new LinPedidoVta { Empresa = empresa, Número = pedido, Nº_Factura = factura };

        [TestMethod]
        public async Task Servicio_CasoExacto_31517_ElApunteLiquidaLaNV2620252()
        {
            // Antes, al 31517 (tienda online) no se le liquidaba nada: apunte suelto con Nº Documento «933261» (lo que pasó). Y la
            // elección de siempre, si no lo excluyera, habría liquidado la antigua (dos que cuadran: la última).
            lineas = new List<LinPedidoVta> { Linea("NV2620252"), Linea("NV2620252"), Linea("NV2610001", pedido: 920000) };
            extracto = new List<ExtractoCliente>
            {
                Pendiente(2002, "NV2620252", 97.97M),
                Pendiente(1001, "NV2610001", 97.97M, fecha: new DateTime(2026, 10, 1))
            };
            Assert.AreEqual(1001, TramitacionEnviosService.ElegirMovimientoLiq(extracto, 97.97M, HOY).Nº_Orden, "Premisa: antes elegía la antigua");

            await Servicio().ContabilizarReembolsoAsync(Envio(), "SeguimientoEnvios");

            PreContabilidad apunte = apuntes.Single();
            Assert.AreEqual(2002, apunte.Liquidado);
            Assert.AreEqual("NV2620252", apunte.Nº_Documento);
            Assert.AreEqual("1", apunte.Empresa);
            Assert.AreEqual(97.97M, apunte.Haber);
        }

        [TestMethod]
        public async Task Servicio_PedidoSinFactura_ComoAntes()
        {
            // Regresión: sin factura del pedido, la elección de siempre (dos que cuadran: la última).
            lineas = new List<LinPedidoVta> { Linea(null), Linea("") };
            extracto = new List<ExtractoCliente>
            {
                Pendiente(1001, "NV2610001", 97.97M, cliente: OTRO_CLIENTE),
                Pendiente(1002, "NV2610002", 97.97M, cliente: OTRO_CLIENTE)
            };

            await Servicio().ContabilizarReembolsoAsync(Envio(cliente: OTRO_CLIENTE), "SeguimientoEnvios");

            Assert.AreEqual(1002, apuntes.Single().Liquidado);
            Assert.AreEqual("NV2610002", apuntes.Single().Nº_Documento);
        }

        [TestMethod]
        public async Task Servicio_TiendaOnlineSinFacturaDelPedido_ComoAntesSueltoAunqueOtraCuadre()
        {
            // Regresión: al 31517 la elección de siempre no le liquida nada (circuito de canales externos).
            lineas = new List<LinPedidoVta>();
            extracto = new List<ExtractoCliente> { Pendiente(1001, "NV2610001", 97.97M) };

            await Servicio().ContabilizarReembolsoAsync(Envio(), "SeguimientoEnvios");

            Assert.IsNull(apuntes.Single().Liquidado);
            Assert.AreEqual(PEDIDO.ToString(), apuntes.Single().Nº_Documento);
        }

        [TestMethod]
        public async Task Servicio_ClienteNormal_LaFacturaDelPedidoAntesQueLaQueCuadraPorImporte()
        {
            lineas = new List<LinPedidoVta> { Linea("NV2620252") };
            extracto = new List<ExtractoCliente>
            {
                Pendiente(2002, "NV2620252", 150M, cliente: OTRO_CLIENTE),
                Pendiente(1001, "NV2610001", 97.97M, cliente: OTRO_CLIENTE)
            };

            await Servicio().ContabilizarReembolsoAsync(Envio(cliente: OTRO_CLIENTE), "SeguimientoEnvios");

            Assert.AreEqual(2002, apuntes.Single().Liquidado, "Antes: la que cuadraba por importe (1001)");
        }

        [TestMethod]
        public async Task Servicio_SinNadaPendiente_ComoAntesSueltoContraElPedido()
        {
            lineas = new List<LinPedidoVta>();
            extracto = new List<ExtractoCliente>();

            await Servicio().ContabilizarReembolsoAsync(Envio(), "SeguimientoEnvios");

            Assert.IsNull(apuntes.Single().Liquidado);
            Assert.AreEqual(PEDIDO.ToString(), apuntes.Single().Nº_Documento);
        }

        [TestMethod]
        public async Task Servicio_FacturaEnLa3_ComoAntesEnLaEmpresaDelEnvio()
        {
            lineas = new List<LinPedidoVta> { Linea("GB2600050", "3") };
            extracto = new List<ExtractoCliente> { Pendiente(3003, "GB2600050", 97.97M, "3") };

            await Servicio().ContabilizarReembolsoAsync(Envio(), "SeguimientoEnvios");

            PreContabilidad apunte = apuntes.Single();
            Assert.AreEqual("1", apunte.Empresa, "No se liquida entre empresas: la cuenta de reembolsos y su pago van en la del envío");
            Assert.IsNull(apunte.Liquidado);
            Assert.AreEqual(PEDIDO.ToString(), apunte.Nº_Documento);
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", A<string>.Ignored)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Servicio_ConMovimientoExplicito_NoLeeLasFacturasDelPedido()
        {
            // El reparto propio (#807) trae su movimiento y su empresa: no cambia.
            lineas = new List<LinPedidoVta> { Linea("NV2620252") };
            extracto = new List<ExtractoCliente> { Pendiente(2002, "NV2620252", 97.97M) };
            ExtractoCliente elegido = Pendiente(5005, "NV2600999", 97.97M);
            TramitacionEnviosService servicio = Servicio();

            await servicio.ContabilizarReembolsoAsync(Envio(), "Miguel", null, "57000001", "1", elegido);

            Assert.AreEqual(5005, apuntes.Single().Liquidado);
            A.CallTo(() => db.LinPedidoVtas).MustNotHaveHappened();
        }
    }
}
