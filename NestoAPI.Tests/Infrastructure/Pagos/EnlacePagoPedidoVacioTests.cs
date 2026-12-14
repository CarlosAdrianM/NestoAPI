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
    /// Carlos 14/12/26: que no vuelva a quedar un cobro colgado de un pedido vacío. Casos: 927599 y 927600 (vaciados con un PUT tras cobrar),
    /// 926042 (el enlace se creó nombrando un pedido cuyas líneas ya se habían pasado al 926037) y 931624 (vaciado fuera de la API).
    /// Aquí: (1) no se crea un enlace a nombre de un pedido sin líneas o que no existe y (4) el cobro que llega a un pedido vacío deja
    /// «[Cobro de pedido vacío]» en ELMAH sin cambiar la contabilización.
    /// </summary>
    [TestClass]
    public class EnlacePagoPedidoVacioTests
    {
        // ---------- (1) LA REGLA al crear el enlace ----------

        [TestMethod]
        public void Regla_PedidoSinLineas_400ConQueHacer()
        {
            Assert.AreEqual("El pedido 926042 no tiene líneas: no se puede crear un enlace de pago a su nombre. Compruebe si sus líneas se han pasado a otro pedido.",
                ReglaEnlacePedidoSinLineas.MotivoNoSePuedeCrear(926042, 0));
        }

        [TestMethod]
        public void Regla_PedidoQueNoExiste_400()
        {
            StringAssert.StartsWith(ReglaEnlacePedidoSinLineas.MotivoNoSePuedeCrear(999999, null), "El pedido 999999 no existe");
        }

        [TestMethod]
        public void Regla_PedidoConLineas_SePuedeCrear()
        {
            Assert.IsNull(ReglaEnlacePedidoSinLineas.MotivoNoSePuedeCrear(926037, 1));
            Assert.IsNull(ReglaEnlacePedidoSinLineas.MotivoNoSePuedeCrear(0, 0), "sin pedido no hay nada que comprobar");
        }

        private static (ServicioPagos Servicio, List<(string Empresa, int Pedido)> Leidos) ServicioCreacion(int? lineas)
            => ServicioCreacion(lineas, null, out _);

        /// <param name="lineasDelConcepto">Lo que devuelve la lectura del pedido del concepto (null = no existe o es de otro cliente).</param>
        private static (ServicioPagos Servicio, List<(string Empresa, int Pedido)> Leidos) ServicioCreacion(int? lineas, int? lineasDelConcepto,
            out List<(string Empresa, string Cliente, int Pedido)> leidosConcepto)
        {
            var redsys = A.Fake<IRedsysService>();
            // Si la comprobación deja pasar, el enlace seguiría a Redsys: aquí se para para no tocar la BD.
            A.CallTo(redsys).Where(c => c.Method.Name == nameof(IRedsysService.CrearParametrosTPVVirtual))
                .Throws(new InvalidOperationException("sigue a Redsys"));
            var servicio = new ServicioPagos(redsys, A.Fake<IContabilidadService>(), A.Fake<ILectorParametrosUsuario>(),
                A.Fake<IServicioCorreoElectronico>(), A.Fake<ILogService>(), A.Fake<ITarjetaClienteStore>());
            var leidos = new List<(string, int)>();
            servicio.LineasPedidoEnlace = (empresa, pedido) => { leidos.Add((empresa, pedido)); return Task.FromResult(lineas); };
            var concepto = new List<(string, string, int)>();
            servicio.LineasPedidoDelConceptoEnlace = (empresa, cliente, pedido) => { concepto.Add((empresa, cliente, pedido)); return Task.FromResult(lineasDelConcepto); };
            leidosConcepto = concepto;
            return (servicio, leidos);
        }

        private static SolicitudPagoTPV Enlace(int? pedidoRelacionado) => new SolicitudPagoTPV
        {
            Empresa = "1",
            Cliente = "40222",
            Importe = 95.59m,
            Descripcion = "Pago pedido 926042",
            PedidoRelacionado = pedidoRelacionado
        };

        [TestMethod]
        public async Task Crear_EnlaceConPedidoSinLineas_400AntesDeTocarNada()
        {
            (ServicioPagos servicio, List<(string Empresa, int Pedido)> leidos) = ServicioCreacion(0);

            ArgumentException ex = await Assert.ThrowsExceptionAsync<ArgumentException>(() => servicio.IniciarPago(Enlace(926042), "vendedora"));

            StringAssert.Contains(ex.Message, "El pedido 926042 no tiene líneas");
            Assert.AreEqual(("1", 926042), leidos[0]);
        }

        [TestMethod]
        public async Task Crear_EnlaceConPedidoQueNoExiste_400()
        {
            (ServicioPagos servicio, _) = ServicioCreacion(null);

            ArgumentException ex = await Assert.ThrowsExceptionAsync<ArgumentException>(() => servicio.IniciarPago(Enlace(926042), "vendedora"));

            StringAssert.Contains(ex.Message, "no existe");
        }

        [TestMethod]
        public async Task Crear_EnlaceConPedidoConLineas_SigueComoSiempre()
        {
            (ServicioPagos servicio, List<(string Empresa, int Pedido)> leidos) = ServicioCreacion(3);

            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(Enlace(926037), "vendedora"));

            Assert.AreEqual("sigue a Redsys", ex.Message);
            Assert.AreEqual(1, leidos.Count);
        }

        // ---------- Carlos 14/12/26: sin PedidoRelacionado, el pedido del concepto ----------

        [TestMethod]
        public void ReglaConcepto_ExisteDelClienteYVacio_400()
        {
            StringAssert.StartsWith(ReglaEnlacePedidoSinLineas.MotivoPedidoDelConcepto(926042, 0), "El pedido 926042 del concepto no tiene líneas");
        }

        [TestMethod]
        public void ReglaConcepto_ConLineasNoExisteODeOtroCliente_NoBloquea()
        {
            Assert.IsNull(ReglaEnlacePedidoSinLineas.MotivoPedidoDelConcepto(926037, 2), "con líneas");
            Assert.IsNull(ReglaEnlacePedidoSinLineas.MotivoPedidoDelConcepto(999999, null), "no existe o es de otro cliente: puede ser otro número del texto");
        }

        [TestMethod]
        public async Task Crear_SinPedidoRelacionado_PedidoDelConceptoDelClienteYVacio_400()
        {
            (ServicioPagos servicio, List<(string Empresa, int Pedido)> leidos) = ServicioCreacion(3, 0, out var concepto);

            ArgumentException ex = await Assert.ThrowsExceptionAsync<ArgumentException>(() => servicio.IniciarPago(Enlace(null), "vendedora"));

            StringAssert.Contains(ex.Message, "El pedido 926042 del concepto no tiene líneas");
            Assert.AreEqual(("1", "40222", 926042), concepto.Single());
            Assert.AreEqual(0, leidos.Count, "la lectura de PedidoRelacionado no se usa");
        }

        [TestMethod]
        public async Task Crear_SinPedidoRelacionado_PedidoDelConceptoConLineas_SigueComoSiempre()
        {
            (ServicioPagos servicio, _) = ServicioCreacion(null, 4, out var concepto);

            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(Enlace(null), "vendedora"));

            Assert.AreEqual("sigue a Redsys", ex.Message);
            Assert.AreEqual(1, concepto.Count);
        }

        [TestMethod]
        public async Task Crear_SinPedidoRelacionado_PedidoDelConceptoQueNoExisteODeOtroCliente_SigueComoSiempre()
        {
            // La lectura devuelve null tanto si no existe como si es de otro cliente: el número puede ser cualquier otro del texto.
            (ServicioPagos servicio, _) = ServicioCreacion(null, null, out var concepto);

            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(Enlace(null), "vendedora"));

            Assert.AreEqual("sigue a Redsys", ex.Message);
            Assert.AreEqual(1, concepto.Count);
        }

        [TestMethod]
        public async Task Crear_SinPedidoEnElConcepto_NoSeLeeNada()
        {
            (ServicioPagos servicio, List<(string Empresa, int Pedido)> leidos) = ServicioCreacion(0, 0, out var concepto);
            SolicitudPagoTPV sinPedido = Enlace(null);
            sinPedido.Descripcion = "Pago señal curso quiromasaje";

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(sinPedido, "vendedora"));

            Assert.AreEqual(0, leidos.Count);
            Assert.AreEqual(0, concepto.Count, "sin pedido deducible no cambia nada");
        }

        [TestMethod]
        public async Task Crear_ConPedidoRelacionado_NoMiraElConcepto()
        {
            (ServicioPagos servicio, _) = ServicioCreacion(3, 0, out var concepto);

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(Enlace(926037), "vendedora"));

            Assert.AreEqual(0, concepto.Count);
        }

        [TestMethod]
        public async Task Crear_CobroDeLaApp_NoMiraElConcepto()
        {
            (ServicioPagos servicio, _) = ServicioCreacion(0, 0, out var concepto);
            SolicitudPagoTPV app = Enlace(null);
            app.Pedido = 926042;

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(app, "tienda"));

            Assert.AreEqual(0, concepto.Count);
        }

        [TestMethod]
        public async Task Crear_CobroDeLaApp_NoSeComprueba()
        {
            (ServicioPagos servicio, List<(string Empresa, int Pedido)> leidos) = ServicioCreacion(0);
            SolicitudPagoTPV app = Enlace(926042);
            app.Pedido = 926042;

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.IniciarPago(app, "tienda"));

            Assert.AreEqual(0, leidos.Count);
        }

        // ---------- (4) El cobro que llega a un pedido vacío: aviso en ELMAH, misma contabilización ----------

        private static PagoTPV Pago931624() => new PagoTPV
        {
            Id = 8001,
            Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL,
            Empresa = "1",
            Cliente = "12345",
            Contacto = "0",
            Importe = 95.59m,
            Descripcion = "Pago pedido 931624",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            NumeroOrden = "A1B2C3D4E5F6",
            FechaCreacion = new DateTime(2026, 11, 25, 10, 0, 0),
            FechaActualizacion = new DateTime(2026, 11, 25, 10, 5, 0),
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private static DatosPedidoCobroEnlace Vacio() => new DatosPedidoCobroEnlace
        {
            Pedido = 931624,
            Empresa = "1",
            PedidoExiste = true,
            ClientePedido = "12345",
            EstadosLineas = new List<short>()
        };

        [TestMethod]
        public void ReglaCobro_PedidoQueExisteSinLineas_EsVacio_ConPedidoClienteImporteYOrden()
        {
            string texto = ReglaCobroPedidoVacio.Texto(Pago931624(), Vacio());

            StringAssert.StartsWith(texto, "[Cobro de pedido vacío]");
            StringAssert.Contains(texto, "931624");
            StringAssert.Contains(texto, "12345");
            StringAssert.Contains(texto, "95,59");
            StringAssert.Contains(texto, "A1B2C3D4E5F6");
        }

        [TestMethod]
        public void ReglaCobro_ConLineasSinPedidoONoExiste_NoEsVacio()
        {
            DatosPedidoCobroEnlace conLineas = Vacio();
            conLineas.EstadosLineas.Add(Constantes.EstadosLineaVenta.PENDIENTE);
            DatosPedidoCobroEnlace noExiste = Vacio();
            noExiste.PedidoExiste = false;

            Assert.IsNull(ReglaCobroPedidoVacio.Texto(Pago931624(), conLineas));
            Assert.IsNull(ReglaCobroPedidoVacio.Texto(Pago931624(), noExiste));
            Assert.IsNull(ReglaCobroPedidoVacio.Texto(Pago931624(), new DatosPedidoCobroEnlace()));
            Assert.IsNull(ReglaCobroPedidoVacio.Texto(Pago931624(), null));
        }

        private static (ServicioPagos Servicio, ILogService Log, IContabilidadService Contabilidad, List<Prepago> Prepagos) ServicioCobro(DatosPedidoCobroEnlace datos)
        {
            var log = A.Fake<ILogService>();
            var contabilidad = A.Fake<IContabilidadService>();
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", InterruptorCobroEnlaceAlPrepago.CLAVE)).Returns("1");
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", Parametros.Claves.CuentaBancoTarjeta)).Returns("57200013");
            var servicio = new ServicioPagos(A.Fake<IRedsysService>(), contabilidad, lector, A.Fake<IServicioCorreoElectronico>(), log,
                A.Fake<ITarjetaClienteStore>());
            var prepagos = new List<Prepago>();
            servicio.LeerPedidoCobroEnlace = (p, db) => Task.FromResult(datos);
            servicio.ApuntarPrepagoEnlace = (p, db, prepago, fecha) => { prepagos.Add(prepago); return Task.FromResult(true); };
            servicio.RastroCobroEnlace = (anterior, nuevo) => { };
            servicio.LeerPedidoGuardadoEnlace = (id, empresa) => Task.FromResult<int?>(datos?.Pedido);
            servicio.LeerEfectosFacturaPedido = (empresa, cliente, pedido) => Task.FromResult(new List<ExtractoCliente>());
            servicio.LeerEfectoLiquidadoEnlace = id => null;
            return (servicio, log, contabilidad, prepagos);
        }

        [TestMethod]
        public async Task Cobro_PedidoVacio_AvisaEnElmah_YSeContabilizaComoSiempre()
        {
            (ServicioPagos servicio, ILogService log, IContabilidadService contabilidad, List<Prepago> prepagos) = ServicioCobro(Vacio());

            await servicio.AplicarCobroSegunDestino(Pago931624(), null);

            A.CallTo(() => log.LogError(A<string>.That.StartsWith("[Cobro de pedido vacío]"), A<Exception>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, prepagos.Count, "no tiene nada por facturar: no va al prepago");
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Cobro_PedidoConLineas_SinAviso()
        {
            DatosPedidoCobroEnlace conLineas = Vacio();
            conLineas.EstadosLineas.Add(Constantes.EstadosLineaVenta.PENDIENTE);
            conLineas.TotalSinFacturar = 95.59m;
            (ServicioPagos servicio, ILogService log, _, List<Prepago> prepagos) = ServicioCobro(conLineas);

            await servicio.AplicarCobroSegunDestino(Pago931624(), null);

            A.CallTo(() => log.LogError(A<string>.That.StartsWith("[Cobro de pedido vacío]"), A<Exception>._)).MustNotHaveHappened();
            Assert.AreEqual(1, prepagos.Count);
        }

        [TestMethod]
        public void Aviso_SiFallaElLog_NoRompeElCobro()
        {
            (ServicioPagos servicio, ILogService log, _, _) = ServicioCobro(Vacio());
            A.CallTo(() => log.LogError(A<string>._, A<Exception>._)).Throws(new InvalidOperationException("ELMAH caído"));

            servicio.AvisarSiCobroDePedidoVacio(Pago931624(), Vacio()); // no lanza
        }
    }
}
