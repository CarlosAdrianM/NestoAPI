using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Pagos
{
    /// <summary>
    /// NestoAPI#849 (01/12/26): el pedido que manda quien crea el enlace (PedidoRelacionado), las lecturas que miran primero el pedido
    /// guardado, y el corte 2: el cobro del enlace de un pedido sin facturar va al prepago de ese pedido (caso F32B71C40222: cliente 40222,
    /// 197,31 €, «Pago Nueva Visión», que Administración puso a mano como prepago del pedido 932185).
    /// </summary>
    [TestClass]
    public class CobroEnlaceAlPrepago849Tests
    {
        private const string TPV = Constantes.TiposPagoTPV.TPV_VIRTUAL;
        private const string CUENTA = "57200013";

        private ILogService log;
        private IContabilidadService contabilidad;
        private ILectorParametrosUsuario lector;
        private List<(PagoTPV Pago, Prepago Prepago, DateTime Fecha)> prepagos;
        private List<string> rastros;
        private List<int> pedidosLeidosFactura;
        private int lecturasPedido;

        private static PagoTPV PagoF32B() => new PagoTPV
        {
            Id = 7001,
            Tipo = TPV,
            Empresa = "1",
            Cliente = "40222",
            Contacto = "0",
            Importe = 197.31m,
            Descripcion = "Pago Nueva Visión",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            NumeroOrden = "F32B71C40222",
            FechaCreacion = new DateTime(2026, 11, 30, 10, 0, 0),
            FechaActualizacion = new DateTime(2026, 11, 30, 10, 5, 0),
            Usuario = "NUEVAVISION\\Vendedora",
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private static DatosPedidoCobroEnlace SinFacturar(decimal total = 197.31m, decimal prepagos = 0m, int pedido = 932185) => new DatosPedidoCobroEnlace
        {
            Pedido = pedido,
            Empresa = "1",
            PedidoExiste = true,
            ClientePedido = "40222",
            EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.PENDIENTE, Constantes.EstadosLineaVenta.EN_CURSO },
            TotalSinFacturar = total,
            Prepagos = prepagos
        };

        private ServicioPagos Servicio(string modo, DatosPedidoCobroEnlace datos, int? guardado = 932185)
        {
            log = A.Fake<ILogService>();
            contabilidad = A.Fake<IContabilidadService>();
            lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", InterruptorCobroEnlaceAlPrepago.CLAVE)).Returns(modo);
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", Parametros.Claves.CuentaBancoTarjeta)).Returns(CUENTA);
            var servicio = new ServicioPagos(A.Fake<IRedsysService>(), contabilidad, lector, A.Fake<IServicioCorreoElectronico>(), log,
                A.Fake<ITarjetaClienteStore>());
            prepagos = new List<(PagoTPV, Prepago, DateTime)>();
            rastros = new List<string>();
            pedidosLeidosFactura = new List<int>();
            lecturasPedido = 0;
            servicio.LeerPedidoCobroEnlace = (p, db) => { lecturasPedido++; return Task.FromResult(datos); };
            servicio.ApuntarPrepagoEnlace = (p, db, prepago, fecha) => { prepagos.Add((p, prepago, fecha)); return Task.FromResult(true); };
            servicio.RastroCobroEnlace = (anterior, nuevo) => rastros.Add(nuevo);
            servicio.LeerPedidoGuardadoEnlace = (id, empresa) => Task.FromResult(guardado);
            servicio.LeerEfectosFacturaPedido = (empresa, cliente, pedido) => { pedidosLeidosFactura.Add(pedido); return Task.FromResult(new List<ExtractoCliente>()); };
            return servicio;
        }

        private void NoSeContabilizaContraElExtracto()
            => A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();

        private void SeContabilizaContraElExtractoComoHoy()
            => A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustHaveHappenedOnceExactly();

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_EnlaceConPedidoGuardadoSinFacturar_AlPrepago()
        {
            DecisionCobroEnlace d = ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), SinFacturar());

            Assert.IsTrue(d.AlPrepago, d.Motivo);
            Assert.AreEqual(932185, d.Pedido);
        }

        [TestMethod]
        public void Regla_EnlaceSinPedidoGuardado_ComoSiempre()
        {
            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), new DatosPedidoCobroEnlace()).AlPrepago);
            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), null).AlPrepago);
        }

        [TestMethod]
        public void Regla_PedidoYaFacturado_EnteroOEnParte_ComoSiempre()
        {
            DatosPedidoCobroEnlace enParte = SinFacturar();
            enParte.EstadosLineas.Add(Constantes.EstadosLineaVenta.FACTURA);

            DecisionCobroEnlace d = ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), enParte);

            Assert.IsFalse(d.AlPrepago);
            StringAssert.Contains(d.Motivo, "ya está facturado");
        }

        [TestMethod]
        public void Regla_AlbaranSinFacturar_AlPrepago()
        {
            DatosPedidoCobroEnlace albaran = SinFacturar();
            albaran.EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.ALBARAN };

            Assert.IsTrue(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), albaran).AlPrepago);
        }

        [TestMethod]
        public void Regla_SoloPresupuesto_NadaPorFacturar_ComoSiempre()
        {
            DatosPedidoCobroEnlace presupuesto = SinFacturar();
            presupuesto.EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.PRESUPUESTO };

            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), presupuesto).AlPrepago);
        }

        [TestMethod]
        public void Regla_EnlaceQuePagaEfectos_ComoSiempre()
        {
            DatosPedidoCobroEnlace datos = SinFacturar();
            datos.PagaEfectos = true;

            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), datos).AlPrepago);
        }

        [TestMethod]
        public void Regla_PedidoBorradoODeOtroCliente_ComoSiempre()
        {
            DatosPedidoCobroEnlace borrado = SinFacturar();
            borrado.PedidoExiste = false;
            DatosPedidoCobroEnlace otro = SinFacturar();
            otro.ClientePedido = "15191";

            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), borrado).AlPrepago);
            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), otro).AlPrepago);
        }

        [TestMethod]
        public void Regla_CobroMayorQueLoQueQuedaPorPagar_ComoSiempre_ConMargenDeUnCentimo()
        {
            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), SinFacturar(total: 300m, prepagos: 150m)).AlPrepago, "quedan 150");
            Assert.IsTrue(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), SinFacturar(total: 197.30m)).AlPrepago, "un céntimo de redondeo");
            Assert.IsTrue(ReglaCobroEnlaceAlPrepago.Decidir(PagoF32B(), SinFacturar(total: 500m)).AlPrepago, "un pago a cuenta del pedido");
        }

        [TestMethod]
        public void Regla_SoloEnlacesDePago()
        {
            PagoTPV app = PagoF32B();
            app.Tipo = Constantes.TiposPagoTPV.PEDIDO_APP;

            Assert.IsFalse(ReglaCobroEnlaceAlPrepago.Decidir(app, SinFacturar()).AlPrepago);
        }

        [TestMethod]
        public void ConceptoPrepago_LlevaElPedidoYLaOrden_Y50Caracteres()
        {
            Assert.AreEqual("Enlace pago pedido 932185 F32B71C40222", ReglaCobroEnlaceAlPrepago.ConceptoPrepago(932185, "F32B71C40222 "));
            Assert.IsTrue(ReglaCobroEnlaceAlPrepago.ConceptoPrepago(932185, new string('X', 60)).Length <= 50);
        }

        [TestMethod]
        public void Interruptor_SinFilaSombra_UnoActivo_CeroApagado()
        {
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Sombra, InterruptorCobroEnlaceAlPrepago.Interpretar(null));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Sombra, InterruptorCobroEnlaceAlPrepago.Interpretar(""));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Sombra, InterruptorCobroEnlaceAlPrepago.Interpretar("Sombra"));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Activo, InterruptorCobroEnlaceAlPrepago.Interpretar(" 1 "));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Activo, InterruptorCobroEnlaceAlPrepago.Interpretar("Activo"));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Apagado, InterruptorCobroEnlaceAlPrepago.Interpretar("0"));
            Assert.AreEqual(ModoCobroEnlaceAlPrepago.Apagado, InterruptorCobroEnlaceAlPrepago.Interpretar("off"));
        }

        // ---------- El camino del dinero (AplicarCobroSegunDestino: notificación y reintento) ----------

        [TestMethod]
        public async Task Activo_PedidoSinFacturar_AlPrepagoConLaFechaDelCobro_YNoAlExtracto()
        {
            ServicioPagos servicio = Servicio("1", SinFacturar());

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            var apuntado = prepagos.Single();
            Assert.AreEqual(932185, apuntado.Prepago.Pedido);
            Assert.AreEqual("1", apuntado.Prepago.Empresa);
            Assert.AreEqual(197.31m, apuntado.Prepago.Importe);
            Assert.AreEqual(CUENTA, apuntado.Prepago.CuentaContable, "la misma cuenta en la que hoy se apunta el cobro del enlace");
            Assert.AreEqual("Enlace pago pedido 932185 F32B71C40222", apuntado.Prepago.ConceptoAdicional);
            Assert.AreEqual(new DateTime(2026, 11, 30), apuntado.Fecha, "la fecha real del cobro (#860)");
            NoSeContabilizaContraElExtracto();
            StringAssert.Contains(rastros.Single(), "Al prepago del pedido");
        }

        [TestMethod]
        public async Task Activo_PrepagoYaApuntado_NoSeDuplica_YLoDiceElRastro()
        {
            ServicioPagos servicio = Servicio("1", SinFacturar());
            servicio.ApuntarPrepagoEnlace = (p, db, prepago, fecha) => Task.FromResult(false); // ApuntarPrepago: ya tenía ese concepto

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            NoSeContabilizaContraElExtracto();
            StringAssert.Contains(rastros.Single(), "no se duplica");
        }

        [TestMethod]
        public async Task Activo_PedidoYaFacturado_ComoHoy_YLaFacturaSeBuscaPorElPedidoGuardado()
        {
            DatosPedidoCobroEnlace facturado = SinFacturar();
            facturado.EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.FACTURA };
            ServicioPagos servicio = Servicio("1", facturado);

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            Assert.AreEqual(0, prepagos.Count);
            SeContabilizaContraElExtractoComoHoy();
            CollectionAssert.AreEqual(new[] { 932185 }, pedidosLeidosFactura, "el concepto «Pago Nueva Visión» no lo dice: manda la columna (#824)");
        }

        [TestMethod]
        public async Task Activo_EnlaceSinPedido_ComoHoy()
        {
            ServicioPagos servicio = Servicio("1", new DatosPedidoCobroEnlace(), guardado: null);

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            Assert.AreEqual(0, prepagos.Count);
            Assert.AreEqual(0, rastros.Count);
            SeContabilizaContraElExtractoComoHoy();
            Assert.AreEqual(0, pedidosLeidosFactura.Count, "sin pedido ni en la columna ni en el concepto no se busca factura");
        }

        [TestMethod]
        public async Task Sombra_SoloDejaRastro_YElDineroVaComoHoy()
        {
            ServicioPagos servicio = Servicio(null, SinFacturar());

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            Assert.AreEqual(0, prepagos.Count);
            SeContabilizaContraElExtractoComoHoy();
            StringAssert.Contains(rastros.Single(), "Sombra");
            StringAssert.Contains(rastros.Single(), "932185");
        }

        [TestMethod]
        public async Task Apagado_NiLeeNiDejaRastro()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar());

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            Assert.AreEqual(0, lecturasPedido);
            Assert.AreEqual(0, rastros.Count);
            SeContabilizaContraElExtractoComoHoy();
        }

        [TestMethod]
        public async Task SiFallaLaLectura_ComoHoy_YAElmah()
        {
            ServicioPagos servicio = Servicio("1", SinFacturar());
            servicio.LeerPedidoCobroEnlace = (p, db) => throw new InvalidOperationException("interbloqueo");

            await servicio.AplicarCobroSegunDestino(PagoF32B(), null);

            Assert.AreEqual(0, prepagos.Count);
            SeContabilizaContraElExtractoComoHoy();
            A.CallTo(() => log.LogError(A<string>.That.Contains("#849"), A<Exception>._)).MustHaveHappenedOnceExactly();
        }

        // ---------- Un cobro nunca se apunta dos veces (reintento) ----------

        [TestMethod]
        public void Reintento_ElPrepagoDelEnlaceYaEsta_ResueltoPorLaApi()
        {
            var datos = new DatosEstadoCobroTPV
            {
                Prepagos = new List<PrepagoCobroTPV>
                {
                    new PrepagoCobroTPV { Pedido = 932185, Importe = 197.31m, Concepto = "Enlace pago pedido 932185 F32B71C40222", FechaModificacion = new DateTime(2026, 11, 30, 10, 5, 1), Usuario = "NestoAPI" }
                }
            };

            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(PagoF32B(), false, null, datos);

            Assert.IsTrue(r.Resuelto);
            Assert.IsTrue(r.PorLaApi);
            StringAssert.Contains(r.Motivo, "932185");
        }

        [TestMethod]
        public async Task Reintento_ConElPrepagoDelEnlaceYaApuntado_NoVuelveAAplicar()
        {
            var lectorEstado = A.Fake<ILectorEstadoCobroTPV>();
            A.CallTo(() => lectorEstado.LeerPago(7001)).Returns(PagoF32B());
            A.CallTo(() => lectorEstado.LeerEstado(A<PagoTPV>._)).Returns(new DatosEstadoCobroTPV
            {
                Prepagos = new List<PrepagoCobroTPV> { new PrepagoCobroTPV { Pedido = 932185, Importe = 197.31m, Concepto = "Enlace pago pedido 932185 F32B71C40222", FechaModificacion = DateTime.Now } }
            });
            int aplicados = 0;
            var reintento = new ReintentoContabilizacionCobroTPV(lectorEstado, p => { aplicados++; return Task.CompletedTask; }, (id, i) => { },
                A.Fake<IServicioCorreoElectronico>(), (a, n) => { });

            ResultadoReintentoCobroTPV resultado = await reintento.EjecutarAsync(7001, 1);

            Assert.AreEqual(ResultadoReintentoCobroTPV.YaResuelto, resultado);
            Assert.AreEqual(0, aplicados);
        }

        // ---------- Al crear el enlace: el pedido que manda quien lo crea ----------

        private static ServicioPagos ServicioCreacion(List<(int Id, string Empresa, int Pedido)> guardados, Func<int, bool> delCliente)
        {
            var servicio = new ServicioPagos(A.Fake<IRedsysService>(), A.Fake<IContabilidadService>(), A.Fake<ILectorParametrosUsuario>(),
                A.Fake<IServicioCorreoElectronico>(), A.Fake<ILogService>(), A.Fake<ITarjetaClienteStore>());
            servicio.PedidoEsDelCliente = (empresa, cliente, pedido) => Task.FromResult(cliente == "40222" && delCliente(pedido));
            servicio.GuardarPedidoEnlace = (id, empresa, pedido) => { guardados.Add((id, empresa, pedido)); return Task.FromResult(true); };
            return servicio;
        }

        [TestMethod]
        public async Task Crear_PedidoRelacionadoConConceptoLibre_SeGuardaYSigueSiendoEnlace()
        {
            var guardados = new List<(int, string, int)>();
            ServicioPagos servicio = ServicioCreacion(guardados, p => p == 932185);
            PagoTPV pago = PagoF32B();

            int? pedido = await servicio.GuardarPedidoDelEnlace(pago, new SolicitudPagoTPV { Descripcion = "Pago Nueva Visión", PedidoRelacionado = 932185 });

            Assert.AreEqual(932185, pedido);
            Assert.AreEqual((7001, "1", 932185), guardados.Single());
            Assert.AreEqual(TPV, pago.Tipo, "no se convierte en un cobro de la app");
            Assert.IsNull(ServicioPagos.AvisoPedidoRelacionadoNoGuardado(932185, pedido));
        }

        [TestMethod]
        public async Task Crear_PedidoRelacionadoDeOtroCliente_NoSeGuarda_NiSeCaeAlConcepto_YSeAvisa()
        {
            var guardados = new List<(int, string, int)>();
            ServicioPagos servicio = ServicioCreacion(guardados, p => p == 929559);

            int? pedido = await servicio.GuardarPedidoDelEnlace(PagoF32B(), new SolicitudPagoTPV { Descripcion = "Pago pedido 929559", PedidoRelacionado = 930361 });

            Assert.IsNull(pedido);
            Assert.AreEqual(0, guardados.Count);
            AvisoEnlacePago aviso = ServicioPagos.AvisoPedidoRelacionadoNoGuardado(930361, pedido);
            Assert.AreEqual(CodigosAvisoEnlacePago.PEDIDO_NO_GUARDADO, aviso.Codigo);
            StringAssert.Contains(aviso.Texto, "930361");
        }

        [TestMethod]
        public async Task Crear_EnlaceAntiguoSoloConConcepto_ComoHasta()
        {
            var guardados = new List<(int, string, int)>();
            ServicioPagos servicio = ServicioCreacion(guardados, p => p == 929559);

            Assert.AreEqual(929559, await servicio.GuardarPedidoDelEnlace(PagoF32B(), new SolicitudPagoTPV { Descripcion = "Pago pedido 929559 de Nueva Visión" }));
            Assert.IsNull(ServicioPagos.AvisoPedidoRelacionadoNoGuardado(null, 929559), "sin PedidoRelacionado no hay aviso");
        }

        // ---------- Las lecturas miran primero la columna ----------

        [TestMethod]
        public void AvisoDeReembolso_EnlaceConPedidoGuardadoYConceptoLibre_SeEncola()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar());
            var encolados = new List<int>();
            servicio.EncolarAvisoCobroConReembolso = encolados.Add;

            servicio.AvisarSiElEnvioVaContraReembolso(PagoF32B());

            CollectionAssert.AreEqual(new[] { 7001 }, encolados);
        }

        [TestMethod]
        public void AvisoDeReembolso_EnlaceSinPedidoNiEnColumnaNiEnConcepto_NoSeEncola()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar(), guardado: null);
            var encolados = new List<int>();
            servicio.EncolarAvisoCobroConReembolso = encolados.Add;

            servicio.AvisarSiElEnvioVaContraReembolso(PagoF32B());

            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public void Auditoria_ElPedidoGuardadoPrimero_ElConceptoDeRespaldo()
        {
            Assert.AreEqual(932185, ServicioPagos.PedidoAuditoria(TPV, "Pago Nueva Visión", 932185));
            Assert.AreEqual(929559, ServicioPagos.PedidoAuditoria(TPV, "Pago pedido 929559 de Nueva Visión", null));
            Assert.IsNull(ServicioPagos.PedidoAuditoria(TPV, "Pago Nueva Visión", null));
            Assert.IsNull(ServicioPagos.PedidoAuditoria("P2F", "Pago pedido 929559", null));
        }

        [TestMethod]
        public async Task AvisosAlGenerar_ConPedidoGuardado_LeenEsePedido()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar());
            int leido = 0;
            servicio.LeerDatosPedidoEnlace = (empresa, pedido) => { leido = pedido; return Task.FromResult(new DatosPedidoEnlacePago()); };

            _ = await servicio.AvisosAlGenerarEnlace("1", "Pago Nueva Visión", 932185);

            Assert.AreEqual(932185, leido);
        }
    }
}
