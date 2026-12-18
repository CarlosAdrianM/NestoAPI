using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Cobros
{
    /// <summary>
    /// Pago de un efecto ya liquidado, corte A6 (Carlos 11/12/26): la vendedora manda un enlace de pago para el recibo NV2619417/1 que el
    /// cliente 39346 sabe que vendrá devuelto. El cobro va por EL núcleo de Cajas con la clave derivada del pago.
    /// </summary>
    [TestClass]
    public class EnlaceEfectoLiquidadoTests
    {
        private const string CUENTA = "57200013";

        private IContabilidadService contabilidad;
        private List<(CobroEfectoLiquidadoDTO Peticion, CajaCobroSenal Caja, string Usuario, bool AdmitirYaDevuelto)> llamadas;
        private List<Exception> elmah;
        private int encolados;

        private static PagoTPV Pago(int id = 8001, string orden = "A6B71C39346") => new PagoTPV
        {
            Id = id,
            Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL,
            Empresa = "1",
            Cliente = "39346",
            Contacto = "0",
            Importe = 124M,
            Descripcion = "Pago recibo NV2619417/1",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            NumeroOrden = orden,
            Usuario = "NUEVAVISION\\Vendedora",
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private ServicioPagos Servicio(int? efecto = 100, Func<CobroEfectoLiquidadoDTO, ResultadoCobroEfectoLiquidadoDTO> nucleo = null)
        {
            contabilidad = A.Fake<IContabilidadService>();
            ILectorParametrosUsuario lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", Parametros.Claves.CuentaBancoTarjeta)).Returns(CUENTA);
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", InterruptorCobroEnlaceAlPrepago.CLAVE)).Returns("0");
            var servicio = new ServicioPagos(A.Fake<IRedsysService>(), contabilidad, lector, A.Fake<IServicioCorreoElectronico>(), A.Fake<ILogService>(),
                A.Fake<ITarjetaClienteStore>());
            llamadas = new List<(CobroEfectoLiquidadoDTO, CajaCobroSenal, string, bool)>();
            elmah = new List<Exception>();
            encolados = 0;
            servicio.LeerEfectoLiquidadoEnlace = id => efecto;
            servicio.HayColumnaEfectoLiquidado = () => true;
            servicio.NucleoEfectoLiquidado = (p, caja, usuario, admitir) =>
            {
                llamadas.Add((p, caja, usuario, admitir));
                return Task.FromResult(nucleo != null ? nucleo(p)
                    : new ResultadoCobroEfectoLiquidadoDTO { Documento = "NV2619417", Efecto = "1", ReservaId = 5, Ensayo = p.Ensayo, Reservado = true });
            };
            servicio.EncolarLiquidacionReservas = () => encolados++;
            servicio.RegistrarEfectoLiquidadoEnlace = elmah.Add;
            servicio.LeerPedidoGuardadoEnlace = (id, empresa) => Task.FromResult<int?>(null);
            servicio.LeerEfectosFacturaPedido = (e, c, p) => Task.FromResult(new List<ExtractoCliente>());
            return servicio;
        }

        // ---------- El cobro (notificación y reintento: AplicarCobroSegunDestino) ----------

        [TestMethod]
        public async Task Cobro_ConEfectoLiquidado_PorElNucleo_ReservadoYNadaACuenta()
        {
            ServicioPagos servicio = Servicio();

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(Pago(), null);

            Assert.AreEqual(DondeContabilizadoCobro.ReservadoEfecto, r.Donde);
            Assert.AreEqual("NV2619417/1", r.EfectoReservado);
            Assert.AreEqual(1, llamadas.Count);
            CobroEfectoLiquidadoDTO p = llamadas[0].Peticion;
            Assert.AreEqual(100, p.NumOrdenEfecto);
            Assert.AreEqual(124M, p.Importe);
            Assert.AreEqual("39346", p.Cliente);
            Assert.IsFalse(p.Ensayo);
            Assert.IsTrue(p.Confirmar, "Redsys ya lo ha cobrado: no hay a quién preguntar");
            Assert.AreEqual(true, p.ConfirmarImporte, "al cobrar, el importe ya se confirmó al crear el enlace");
            Assert.AreEqual(ReglaEnlaceEfectoLiquidado.Clave(Pago()), p.Clave);
            Assert.AreEqual("TAR", p.FormaPago);
            Assert.AreEqual(CUENTA, llamadas[0].Caja.Cuenta);
            Assert.AreEqual("_CobrosTPV", llamadas[0].Caja.Diario);
            Assert.AreEqual("NUEVAVISION\\Vendedora", llamadas[0].Usuario);
            Assert.IsTrue(llamadas[0].AdmitirYaDevuelto);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
            Assert.AreEqual(0, encolados);
            StringAssert.StartsWith(ReglaTextoContabilizacionCobro.Texto(r, false, false), "En el extracto del cliente, reservado al recibo NV2619417/1 (ya liquidado");
        }

        [TestMethod]
        public void Clave_LaMismaParaElMismoPago_YDistintaParaOtro()
        {
            Assert.AreEqual(ReglaEnlaceEfectoLiquidado.Clave(Pago()), ReglaEnlaceEfectoLiquidado.Clave(Pago()));
            Assert.AreNotEqual(ReglaEnlaceEfectoLiquidado.Clave(Pago()), ReglaEnlaceEfectoLiquidado.Clave(Pago(8002, "A6B71D39346")));
            Assert.AreNotEqual(Guid.Empty, ReglaEnlaceEfectoLiquidado.Clave(Pago()));
        }

        [TestMethod]
        public async Task Cobro_ReciboYaDevuelto_SeReservaYSeEncolaLiquidarloConElImpagado()
        {
            ServicioPagos servicio = Servicio(nucleo: p => new ResultadoCobroEfectoLiquidadoDTO { Documento = "NV2619417", Efecto = "1", YaDevuelto = true, Reservado = true });

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(Pago(), null);

            Assert.AreEqual(DondeContabilizadoCobro.ReservadoEfecto, r.Donde);
            Assert.IsTrue(r.EfectoYaDevuelto);
            Assert.AreEqual(1, encolados);
            StringAssert.Contains(ReglaTextoContabilizacionCobro.Texto(r, false, false), "ya se había devuelto: se liquida con el impagado y sus gastos");
        }

        /// <summary>NestoAPI#937: el enlace de un efecto que no es un recibo girado (factura ya pagada): saldo a favor libre, sin reserva viva.</summary>
        [TestMethod]
        public async Task Cobro_EfectoQueNoEsReciboGirado_SaldoAFavorLibre_SinEncolarNiACuenta()
        {
            ServicioPagos servicio = Servicio(nucleo: p => new ResultadoCobroEfectoLiquidadoDTO
            {
                Documento = "NV2619500", Efecto = "1", Estrategia = "Defecto", ReservaId = 6, Reservado = false, YaDevuelto = true
            });

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(Pago(), null);

            Assert.AreEqual(DondeContabilizadoCobro.SaldoAFavorEfectoLiquidado, r.Donde);
            Assert.AreEqual("NV2619500/1", r.EfectoReservado);
            Assert.AreEqual(0, encolados, "sin reserva no hay nada que liquidar con un impagado");
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
            Assert.AreEqual("En el extracto del cliente, como saldo a favor libre (pagaba el NV2619500/1, que ya estaba liquidado y no es un recibo que pueda venir devuelto: no se reserva)",
                ReglaTextoContabilizacionCobro.Texto(r, false, false));
        }

        [TestMethod]
        public async Task Cobro_ElNucleoNoLoAdmite_ElmahYACuentaComoSiempre()
        {
            ServicioPagos servicio = Servicio(nucleo: p => throw ServicioCobroEfectoLiquidado.Conflicto("COBRO_YA_RESERVADO", "Ya tiene un cobro reservado.", false));

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(Pago(), null);

            Assert.AreEqual(DondeContabilizadoCobro.ExtractoACuenta, r.Donde);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, elmah.Count);
            StringAssert.StartsWith(elmah[0].Message, "[Cobros reservados] El enlace A6B71C39346");
        }

        [TestMethod]
        public async Task Cobro_FalloQueNoEsDeNegocio_Lanza_ParaElReintento()
        {
            ServicioPagos servicio = Servicio(nucleo: p => throw new InvalidOperationException("Interbloqueo"));
            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => servicio.AplicarCobroSegunDestino(Pago(), null));
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Cobro_SinEfectoLiquidado_ComoSiempre_NiSeLlamaAlNucleo()
        {
            ServicioPagos servicio = Servicio(efecto: null);
            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(Pago(), null);
            Assert.AreEqual(0, llamadas.Count);
            Assert.AreEqual(DondeContabilizadoCobro.ExtractoACuenta, r.Donde);
        }

        // ---------- Al crear el enlace ----------

        private static SolicitudPagoTPV Solicitud(int? efecto = 100) => new SolicitudPagoTPV
        {
            Empresa = "1",
            Cliente = "39346",
            Importe = 124M,
            Descripcion = "",
            EfectoLiquidado = efecto
        };

        [TestMethod]
        public async Task Crear_LoCompruebaElNucleoEnEnsayo_SinAdmitirElDevuelto()
        {
            ServicioPagos servicio = Servicio();
            ResultadoCobroEfectoLiquidadoDTO r = await servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(), new List<EfectoAPagar>());
            Assert.IsNotNull(r);
            Assert.IsTrue(llamadas[0].Peticion.Ensayo);
            Assert.IsFalse(llamadas[0].AdmitirYaDevuelto);
            Assert.AreEqual("Pago recibo NV2619417/1", ReglaEnlaceEfectoLiquidado.Descripcion(r));
        }

        /// <summary>Carlos 11/12/26: el importe de más ya no se crea sin preguntar.</summary>
        [TestMethod]
        public async Task Crear_SinConfirmar_ElNucleoCompruebaElImporteDeMas()
        {
            ServicioPagos servicio = Servicio();
            _ = await servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(), new List<EfectoAPagar>());
            Assert.AreEqual(false, llamadas[0].Peticion.ConfirmarImporte);
            Assert.IsTrue(llamadas[0].Peticion.Confirmar, "el COBRO_REPETIDO no aplica al enlace");
        }

        [TestMethod]
        public async Task Crear_ConConfirmar_ElImporteDeMasPasa()
        {
            ServicioPagos servicio = Servicio();
            SolicitudPagoTPV s = Solicitud();
            s.Confirmar = true;
            _ = await servicio.ComprobarEfectoLiquidadoDelEnlace(s, new List<EfectoAPagar>());
            Assert.AreEqual(true, llamadas[0].Peticion.ConfirmarImporte);
        }

        [TestMethod]
        public async Task Crear_ImporteDeMasSinConfirmar_409ConfirmableDelNucleo()
        {
            ServicioPagos servicio = Servicio(nucleo: p =>
            {
                ServicioCobroEfectoLiquidado.ComprobarImporte(new EfectoLiquidadoLeido { Documento = "NV2619417", Efecto = "1", Importe = 121M }, p.Importe,
                    ReglasEfectosLiquidados.GASTOS_DEVOLUCION_PREVISTOS, p.ConfirmarImporte ?? p.Confirmar);
                return new ResultadoCobroEfectoLiquidadoDTO { Documento = "NV2619417", Efecto = "1", Ensayo = true };
            });
            SolicitudPagoTPV s = Solicitud();
            s.Importe = 200M;
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ComprobarEfectoLiquidadoDelEnlace(s, new List<EfectoAPagar>()));
            Assert.AreEqual(CodigosCobroEfectoLiquidado.COBRO_IMPORTE_NO_CUADRA, ex.GetErrorCode());
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeConfirmar"]);
            Assert.AreEqual(200M, ex.Context.AdditionalData["importe"]);

            s.Confirmar = true;
            Assert.IsNotNull(await servicio.ComprobarEfectoLiquidadoDelEnlace(s, new List<EfectoAPagar>()));
        }

        [TestMethod]
        public async Task Crear_SinEfectoLiquidado_Null_YNiSeMira()
        {
            ServicioPagos servicio = Servicio();
            Assert.IsNull(await servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(null), new List<EfectoAPagar>()));
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task Crear_ConOtrosEfectos_400()
        {
            ServicioPagos servicio = Servicio();
            var efectos = new List<EfectoAPagar> { new EfectoAPagar { ExtractoClienteId = 7, Importe = 10M } };
            _ = await Assert.ThrowsExceptionAsync<ArgumentException>(() => servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(), efectos));
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task Crear_SinLaColumna_503()
        {
            ServicioPagos servicio = Servicio();
            servicio.HayColumnaEfectoLiquidado = () => false;
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(), new List<EfectoAPagar>()));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            Assert.AreEqual(ReglasEfectosLiquidados.CODIGO_SIN_TABLA, ex.GetErrorCode());
        }

        [TestMethod]
        public async Task Crear_ElNucleoDiceQueNo_SuMismo409()
        {
            ServicioPagos servicio = Servicio(nucleo: p => throw ServicioCobroEfectoLiquidado.Conflicto("EFECTO_YA_DEVUELTO", "Ya se ha devuelto.", false));
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ComprobarEfectoLiquidadoDelEnlace(Solicitud(), new List<EfectoAPagar>()));
            Assert.AreEqual("EFECTO_YA_DEVUELTO", ex.GetErrorCode());
        }

        [DataTestMethod]
        [DataRow(true, false, false, "app")]
        [DataRow(false, true, false, "ExtractoClienteId")]
        [DataRow(false, false, true, "sin cliente")]
        public void MotivoNoAdmitido_Casos(bool app, bool conExtractoClienteId, bool sinCliente, string caso)
        {
            SolicitudPagoTPV s = Solicitud();
            if (conExtractoClienteId) { s.ExtractoClienteId = 9; }
            if (sinCliente) { s.Cliente = " "; }
            Assert.IsNotNull(ReglaEnlaceEfectoLiquidado.MotivoNoAdmitido(s, new List<EfectoAPagar>(), app), caso);
            Assert.IsNull(ReglaEnlaceEfectoLiquidado.MotivoNoAdmitido(Solicitud(), new List<EfectoAPagar>(), false));
        }
    }
}
