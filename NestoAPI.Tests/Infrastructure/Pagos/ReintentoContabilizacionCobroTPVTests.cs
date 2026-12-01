using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Pagos
{
    /// <summary>
    /// Carlos 01/12/26 (PagoTPV F32B71C40222, cliente 40222, 197,31 €, 30/11/26): el cobro autorizado que la notificación no pudo
    /// contabilizar (interbloqueo) se reintenta a los 5, 15 y 60 minutos, y NUNCA se apunta dos veces.
    /// </summary>
    [TestClass]
    public class ReintentoContabilizacionCobroTPVTests
    {
        private static readonly DateTime COBRO = new DateTime(2026, 11, 30, 17, 42, 0);

        private static PagoTPV Enlace(decimal importe = 197.31m) => new PagoTPV
        {
            Id = 77,
            NumeroOrden = "F32B71C40222",
            Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL,
            Empresa = "1",
            Cliente = "40222",
            Contacto = "0",
            Importe = importe,
            Descripcion = "Pago pedido 932185 de Nueva Visión",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            FechaCreacion = COBRO.AddMinutes(-10),
            FechaActualizacion = COBRO,
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private static PagoTPV PedidoApp() => new PagoTPV
        {
            Id = 78,
            NumeroOrden = "A0000932200",
            Tipo = Constantes.TiposPagoTPV.PEDIDO_APP,
            Empresa = "1",
            Cliente = "40222",
            Importe = 50m,
            Documento = "932200",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            FechaCreacion = COBRO,
            FechaActualizacion = COBRO,
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private static ApunteCobroTPV Apunte(DateTime fecha, decimal importe, string concepto, string documento = null)
            => new ApunteCobroTPV { NumeroOrden = 5000, Fecha = fecha, TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO, Importe = importe, Concepto = concepto, Documento = documento, Usuario = "NUEVAVISION\\Alfredo" };

        // ----- Regla pura -----

        [TestMethod]
        public void Espera_5_15_60_YLuegoNada()
        {
            Assert.AreEqual(TimeSpan.FromMinutes(5), ReglaReintentoCobroTPV.Espera(1));
            Assert.AreEqual(TimeSpan.FromMinutes(15), ReglaReintentoCobroTPV.Espera(2));
            Assert.AreEqual(TimeSpan.FromMinutes(60), ReglaReintentoCobroTPV.Espera(3));
            Assert.IsNull(ReglaReintentoCobroTPV.Espera(4));
            Assert.IsNull(ReglaReintentoCobroTPV.Espera(0));
        }

        [TestMethod]
        public void SoloReintentaLosCaminosQueApuntanDinero()
        {
            Assert.IsTrue(ReglaReintentoCobroTPV.HayQueReintentar(ServicioPagos.DestinoCobro.ContabilizarCobro));
            Assert.IsTrue(ReglaReintentoCobroTPV.HayQueReintentar(ServicioPagos.DestinoCobro.PrepagoPedido));
            Assert.IsFalse(ReglaReintentoCobroTPV.HayQueReintentar(ServicioPagos.DestinoCobro.Ninguno), "alta de tarjeta a 0 €");
            Assert.IsFalse(ReglaReintentoCobroTPV.HayQueReintentar(ServicioPagos.DestinoCobro.PendienteDeCrearPedido), "carrito sin pedido");
        }

        [TestMethod]
        public void Concepto_ElDeContabilizarCobro_Recortado()
        {
            Assert.AreEqual("Pago TPV Pago pedido 932185 de Nueva Visión", ReglaReintentoCobroTPV.ConceptoContabilizacion("Pago pedido 932185 de Nueva Visión"));
            Assert.AreEqual(50, ReglaReintentoCobroTPV.ConceptoContabilizacion(new string('x', 80)).Length);
        }

        [TestMethod]
        public void SinNadaApuntado_Pendiente()
        {
            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date, -197.31m, "Pago de otra cosa", "X") },
                Prepagos = { new PrepagoCobroTPV { Pedido = 1, Importe = 20m, Concepto = "otro", FechaModificacion = COBRO.AddHours(1) } }
            });

            Assert.IsFalse(r.Resuelto);
        }

        [TestMethod]
        public void YaApuntadoPorLaApi_MismoConceptoEImporte()
        {
            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date, -197.31m, "Pago TPV Pago pedido 932185 de Nueva Visión  ") }
            });

            Assert.IsTrue(r.Resuelto);
            Assert.IsTrue(r.PorLaApi);
        }

        [TestMethod]
        public void ApunteAMano_ConLaOrdenOElDocumento_PorElMismoImporte()
        {
            ResolucionCobroTPV porOrden = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date.AddDays(1), -197.31m, "Cobro tarjeta orden F32B71C40222") }
            });
            ResolucionCobroTPV porDocumento = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date, 197.31m, "Cobro", "2B71C40222") }
            });
            ResolucionCobroTPV otroImporte = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date, -100m, "Cobro tarjeta orden F32B71C40222") }
            });

            Assert.IsTrue(porOrden.Resuelto);
            Assert.IsFalse(porOrden.PorLaApi);
            Assert.IsTrue(porDocumento.Resuelto, "documento = los 10 últimos de la orden, como lo apunta ContabilizarCobro");
            Assert.IsFalse(otroImporte.Resuelto);
        }

        [TestMethod]
        public void ApunteDeAntesDelCobro_NoCuenta()
        {
            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Apuntes = { Apunte(COBRO.Date.AddDays(-1), -197.31m, "Pago TPV Pago pedido 932185 de Nueva Visión") }
            });

            Assert.IsFalse(r.Resuelto);
        }

        [TestMethod]
        public void CasoReal_PrepagoAManoEnElPedidoDespuesDelCobro_NoSeApunta()
        {
            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Prepagos = { new PrepagoCobroTPV { Pedido = 932185, Importe = 197.31m, Concepto = "por TARJETA pedido 932185", FechaModificacion = COBRO.AddHours(15), Usuario = "NUEVAVISION\\Laura" } }
            });

            Assert.IsTrue(r.Resuelto);
            Assert.IsFalse(r.PorLaApi);
            StringAssert.Contains(r.Motivo, "932185");
            StringAssert.Contains(r.Motivo, "por TARJETA pedido 932185");
        }

        [TestMethod]
        public void PrepagoDelMismoImporteAnteriorAlCobro_NoCuenta()
        {
            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(Enlace(), false, null, new DatosEstadoCobroTPV
            {
                Prepagos = { new PrepagoCobroTPV { Pedido = 932185, Importe = 197.31m, Concepto = "transferencia", FechaModificacion = COBRO.AddMinutes(-5) } }
            });

            Assert.IsFalse(r.Resuelto);
        }

        [TestMethod]
        public void EfectosYaLiquidados_Dudoso_NoSeApunta()
        {
            PagoTPV pago = Enlace();
            pago.ExtractoClienteId = 123;

            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(pago, false, null, new DatosEstadoCobroTPV
            {
                PendienteEfectos = new Dictionary<int, decimal> { [123] = 0m }
            });
            ResolucionCobroTPV conPendiente = ReglaReintentoCobroTPV.Resolver(pago, false, null, new DatosEstadoCobroTPV
            {
                PendienteEfectos = new Dictionary<int, decimal> { [123] = 197.31m }
            });

            Assert.IsTrue(r.Resuelto);
            Assert.IsFalse(conPendiente.Resuelto);
        }

        [TestMethod]
        public void PrepagoDelPedidoDeLaApp_ConSuConcepto_YaEstaba()
        {
            string concepto = ServicioPagos.ConstruirPrepago(PedidoApp(), 932200, "1").ConceptoAdicional;

            ResolucionCobroTPV r = ReglaReintentoCobroTPV.Resolver(PedidoApp(), true, concepto, new DatosEstadoCobroTPV
            {
                Prepagos = { new PrepagoCobroTPV { Pedido = 932200, Importe = 50m, Concepto = concepto, FechaModificacion = COBRO.AddMinutes(-1) } }
            });

            Assert.IsTrue(r.Resuelto);
            Assert.IsTrue(r.PorLaApi);
        }

        // ----- El job -----

        private sealed class Escenario
        {
            public PagoTPV Pago;
            public DatosEstadoCobroTPV Estado = new DatosEstadoCobroTPV();
            public int Aplicados;
            public Exception Fallo;
            public List<(int, int)> Encolados = new List<(int, int)>();
            public List<MailMessage> Correos = new List<MailMessage>();
            public List<string> Rastro = new List<string>();

            public ReintentoContabilizacionCobroTPV Crear()
            {
                ILectorEstadoCobroTPV lector = A.Fake<ILectorEstadoCobroTPV>();
                A.CallTo(() => lector.LeerPago(A<int>._)).ReturnsLazily(() => Task.FromResult(Pago));
                A.CallTo(() => lector.LeerEstado(A<PagoTPV>._)).ReturnsLazily(() => Task.FromResult(Estado));
                IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
                A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => Correos.Add(new MailMessage { Subject = m.Subject, Body = m.Body })).Returns(true);
                return new ReintentoContabilizacionCobroTPV(lector,
                    p => { Aplicados++; return Fallo == null ? Task.CompletedTask : Task.FromException(Fallo); },
                    (id, n) => Encolados.Add((id, n)), correo, (a, n) => Rastro.Add(n));
            }
        }

        [TestMethod]
        public async Task Job_YaResuelto_NoApunta_DejaRastroYAvisa()
        {
            var e = new Escenario { Pago = Enlace() };
            e.Estado.Prepagos.Add(new PrepagoCobroTPV { Pedido = 932185, Importe = 197.31m, Concepto = "por TARJETA pedido 932185", FechaModificacion = COBRO.AddHours(15) });

            ResultadoReintentoCobroTPV r = await e.Crear().EjecutarAsync(77, 1);

            Assert.AreEqual(ResultadoReintentoCobroTPV.YaResuelto, r);
            Assert.AreEqual(0, e.Aplicados);
            Assert.AreEqual(0, e.Encolados.Count);
            StringAssert.Contains(e.Correos.Single().Subject, "a mano");
            StringAssert.Contains(e.Rastro.Single(), "Ya resuelto");
        }

        [TestMethod]
        public async Task Job_FallaOtraVez_SeReprogramaElSiguiente()
        {
            var e = new Escenario { Pago = Enlace(), Fallo = new Exception("interbloqueo (1205)") };

            ResultadoReintentoCobroTPV r = await e.Crear().EjecutarAsync(77, 1);

            Assert.AreEqual(ResultadoReintentoCobroTPV.Reprogramado, r);
            CollectionAssert.AreEqual(new[] { (77, 2) }, e.Encolados);
            Assert.AreEqual(0, e.Correos.Count, "aún no se rinde");
        }

        [TestMethod]
        public async Task Job_ElTercero_SeRinde_ConCorreoClaro()
        {
            var e = new Escenario { Pago = Enlace(), Fallo = new Exception("interbloqueo (1205)") };

            ResultadoReintentoCobroTPV r = await e.Crear().EjecutarAsync(77, 3);

            Assert.AreEqual(ResultadoReintentoCobroTPV.Rendido, r);
            Assert.AreEqual(0, e.Encolados.Count);
            MailMessage correo = e.Correos.Single();
            StringAssert.Contains(correo.Subject, "SIN contabilizar");
            StringAssert.Contains(correo.Body, "tras 4 intentos");
            StringAssert.Contains(correo.Body, "galo a mano", "HtmlEncode codifica la tilde");
        }

        [TestMethod]
        public async Task Job_Contabiliza_YLoDice()
        {
            var e = new Escenario { Pago = Enlace() };

            ResultadoReintentoCobroTPV r = await e.Crear().EjecutarAsync(77, 2);

            Assert.AreEqual(ResultadoReintentoCobroTPV.Contabilizado, r);
            Assert.AreEqual(1, e.Aplicados);
            StringAssert.Contains(e.Correos.Single().Subject, "contabilizado en el reintento 2");
        }

        [TestMethod]
        public async Task Job_AltaDeTarjetaONoAutorizado_NoHaceNada()
        {
            PagoTPV alta = Enlace(0m);
            alta.Tipo = Constantes.TiposPagoTPV.ALTA_TARJETA;
            var e1 = new Escenario { Pago = alta };
            PagoTPV denegado = Enlace();
            denegado.Estado = Constantes.EstadosPagoTPV.DENEGADO;
            var e2 = new Escenario { Pago = denegado };

            Assert.AreEqual(ResultadoReintentoCobroTPV.NoAplica, await e1.Crear().EjecutarAsync(77, 1));
            Assert.AreEqual(ResultadoReintentoCobroTPV.NoAplica, await e2.Crear().EjecutarAsync(77, 1));
            Assert.AreEqual(0, e1.Aplicados + e2.Aplicados);
            Assert.AreEqual(0, e1.Correos.Count + e2.Correos.Count);
        }

        [TestMethod]
        public async Task Job_PedidoDeLaApp_ReintentaElPrepago()
        {
            var e = new Escenario { Pago = PedidoApp() };

            ResultadoReintentoCobroTPV r = await e.Crear().EjecutarAsync(78, 1);

            Assert.AreEqual(ResultadoReintentoCobroTPV.Contabilizado, r);
            Assert.AreEqual(1, e.Aplicados);
        }
    }
}
