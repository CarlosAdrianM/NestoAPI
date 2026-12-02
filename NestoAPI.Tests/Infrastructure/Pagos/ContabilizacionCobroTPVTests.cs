using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Pagos
{
    /// <summary>
    /// Carlos 02/12/26: la fila «Contabilizado» del correo interno «Cobro NestoPago realizado» (extracto a cuenta, prepago del pedido o
    /// sin contabilizar), con el ejemplo del cobro E76208C40660 (cliente 40660, 233,55 €, «Pedido 932145 de Nueva Visión»), que con
    /// #849 en sombra fue al extracto como cobro a cuenta.
    /// </summary>
    [TestClass]
    public class ContabilizacionCobroTPVTests
    {
        private const string CUENTA = "57200013";

        private IContabilidadService contabilidad;
        private IServicioCorreoElectronico correo;
        private ILogService log;

        private static PagoTPV PagoE762() => new PagoTPV
        {
            Id = 8001,
            Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL,
            Empresa = "1",
            Cliente = "40660",
            Contacto = "0",
            Importe = 233.55m,
            Descripcion = "Pedido 932145 de Nueva Visión",
            Estado = Constantes.EstadosPagoTPV.AUTORIZADO,
            NumeroOrden = "E76208C40660",
            CodigoAutorizacion = "970031",
            FechaCreacion = new DateTime(2026, 12, 2, 10, 30, 0),
            FechaActualizacion = new DateTime(2026, 12, 2, 10, 37, 0),
            Usuario = "Inaki",
            PagosTPV_Efectos = new List<PagoTPV_Efecto>()
        };

        private static DatosPedidoCobroEnlace SinFacturar() => new DatosPedidoCobroEnlace
        {
            Pedido = 932145,
            Empresa = "1",
            PedidoExiste = true,
            ClientePedido = "40660",
            EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.PENDIENTE },
            TotalSinFacturar = 233.55m
        };

        private ServicioPagos Servicio(string modo, DatosPedidoCobroEnlace datos, int? guardado = 932145, string cuenta = CUENTA)
        {
            contabilidad = A.Fake<IContabilidadService>();
            correo = A.Fake<IServicioCorreoElectronico>();
            log = A.Fake<ILogService>();
            ILectorParametrosUsuario lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", InterruptorCobroEnlaceAlPrepago.CLAVE)).Returns(modo);
            A.CallTo(() => lector.LeerParametro(A<string>._, "(defecto)", Parametros.Claves.CuentaBancoTarjeta)).Returns(cuenta);
            var servicio = new ServicioPagos(A.Fake<IRedsysService>(), contabilidad, lector, correo, log, A.Fake<ITarjetaClienteStore>());
            servicio.LeerPedidoCobroEnlace = (p, db) => Task.FromResult(datos);
            servicio.ApuntarPrepagoEnlace = (p, db, prepago, fecha) => Task.FromResult(true);
            servicio.RastroCobroEnlace = (anterior, nuevo) => { };
            servicio.LeerPedidoGuardadoEnlace = (id, empresa) => Task.FromResult(guardado);
            servicio.LeerEfectosFacturaPedido = (empresa, cliente, pedido) => Task.FromResult(new List<ExtractoCliente>());
            return servicio;
        }

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_ExtractoACuenta_SinPedido()
        {
            Assert.AreEqual("En el extracto del cliente, como cobro a cuenta", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.ExtractoACuenta }, false, false));
        }

        [TestMethod]
        public void Regla_ExtractoACuenta_ConPedidoRelacionado_LoDice()
        {
            Assert.AreEqual("En el extracto del cliente, como cobro a cuenta (a cuenta del pedido 932145)", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.ExtractoACuenta, PedidoRelacionado = 932145 }, false, false));
        }

        [TestMethod]
        public void Regla_PrepagoDelPedido()
        {
            Assert.AreEqual("Como prepago del pedido 932145", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.PrepagoPedido, PedidoPrepago = 932145, PedidoRelacionado = 932145 }, false, false));
        }

        [TestMethod]
        public void Regla_LiquidandoEfectos()
        {
            Assert.AreEqual("En el extracto del cliente, liquidando los efectos cobrados", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.ExtractoLiquidandoEfectos, PedidoRelacionado = 932145 }, false, false));
        }

        [TestMethod]
        public void Regla_FalloConReintentoProgramado()
        {
            Assert.AreEqual("Todavía sin contabilizar: se reintentará automáticamente (a los 5, 15 y 60 minutos)",
                ReglaTextoContabilizacionCobro.Texto(null, true, true));
        }

        [TestMethod]
        public void Regla_FalloSinReintento_ONoSeSabe_RevisarAMano()
        {
            Assert.AreEqual("Sin contabilizar: revíselo a mano", ReglaTextoContabilizacionCobro.Texto(null, true, false));
            Assert.AreEqual("Sin contabilizar: revíselo a mano", ReglaTextoContabilizacionCobro.Texto(null, false, false), "sin resultado no se puede saber");
            Assert.AreEqual("Sin contabilizar: revíselo a mano", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.SinContabilizar }, false, false), "sin cliente o sin cuenta de banco");
            Assert.AreEqual("Sin contabilizar: revíselo a mano", ReglaTextoContabilizacionCobro.Texto(
                new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.PrepagoPedido }, false, false), "prepago sin pedido: no debería pasar");
        }

        [TestMethod]
        public void Regla_SinDineroQueApuntar_SinFila()
        {
            Assert.IsNull(ReglaTextoContabilizacionCobro.Texto(new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.NoAplica }, false, false));
        }

        // ---------- Lo que devuelve la contabilización (sin consultas nuevas) ----------

        [TestMethod]
        public async Task Sombra_ElEjemploDeCarlos_ExtractoACuentaDelPedido()
        {
            ServicioPagos servicio = Servicio(null, SinFacturar());

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(PagoE762(), null);

            Assert.AreEqual(DondeContabilizadoCobro.ExtractoACuenta, r.Donde);
            Assert.AreEqual(932145, r.PedidoRelacionado);
            Assert.AreEqual("En el extracto del cliente, como cobro a cuenta (a cuenta del pedido 932145)", ReglaTextoContabilizacionCobro.Texto(r, false, false));
        }

        [TestMethod]
        public async Task Activo_PedidoSinFacturar_ComoPrepago()
        {
            ServicioPagos servicio = Servicio("1", SinFacturar());

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(PagoE762(), null);

            Assert.AreEqual(DondeContabilizadoCobro.PrepagoPedido, r.Donde);
            Assert.AreEqual(932145, r.PedidoPrepago);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Apagado_ElPedidoSaleDeLaBusquedaDeLaFactura()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar());

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(PagoE762(), null);

            Assert.AreEqual(DondeContabilizadoCobro.ExtractoACuenta, r.Donde);
            Assert.AreEqual(932145, r.PedidoRelacionado);
        }

        [TestMethod]
        public async Task EnlaceSinPedido_ExtractoACuentaSinPedido()
        {
            PagoTPV pago = PagoE762();
            pago.Descripcion = "Pago Nueva Visión";
            ServicioPagos servicio = Servicio("1", new DatosPedidoCobroEnlace(), guardado: null);

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(pago, null);

            Assert.AreEqual(DondeContabilizadoCobro.ExtractoACuenta, r.Donde);
            Assert.IsNull(r.PedidoRelacionado);
        }

        [TestMethod]
        public async Task SinCuentaDeBanco_SinContabilizar()
        {
            ServicioPagos servicio = Servicio("0", SinFacturar(), cuenta: null);

            ResultadoContabilizacionCobro r = await servicio.AplicarCobroSegunDestino(PagoE762(), null);

            Assert.AreEqual(DondeContabilizadoCobro.SinContabilizar, r.Donde);
            Assert.AreEqual("Sin contabilizar: revíselo a mano", ReglaTextoContabilizacionCobro.Texto(r, false, false));
        }

        [TestMethod]
        public void TrasLaNotificacion_FalloYReintento()
        {
            ServicioPagos servicio = Servicio(null, SinFacturar());

            Assert.AreEqual(ReglaTextoContabilizacionCobro.REINTENTO_PROGRAMADO, servicio.TextoContabilizacionTrasNotificacion(null, "interbloqueo", true));
            Assert.AreEqual(ReglaTextoContabilizacionCobro.REVISAR_A_MANO, servicio.TextoContabilizacionTrasNotificacion(null, "interbloqueo", false));
        }

        // ---------- La fila en el correo ----------

        private string CuerpoDelCorreo(ServicioPagos servicio, string error, string texto)
        {
            string cuerpo = null;
            string asunto = null;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => { cuerpo = m.Body; asunto = m.Subject; });
            servicio.EnviarCorreoPostCobro(PagoE762(), error, texto);
            Assert.IsNotNull(asunto);
            StringAssert.Contains(asunto, "Cobro NestoPago:", "el asunto no cambia");
            return cuerpo;
        }

        [TestMethod]
        public void Correo_ConCadaTexto_LlevaLaFilaContabilizado()
        {
            var textos = new[]
            {
                "En el extracto del cliente, como cobro a cuenta (a cuenta del pedido 932145)",
                "Como prepago del pedido 932145",
                ReglaTextoContabilizacionCobro.REINTENTO_PROGRAMADO,
                ReglaTextoContabilizacionCobro.REVISAR_A_MANO
            };
            foreach (string texto in textos)
            {
                ServicioPagos servicio = Servicio(null, SinFacturar());
                string cuerpo = CuerpoDelCorreo(servicio, null, texto);
                StringAssert.Contains(cuerpo, ">Contabilizado</td>");
                StringAssert.Contains(cuerpo, System.Web.HttpUtility.HtmlEncode(texto));
                StringAssert.Contains(cuerpo, ">Usuario</td>", "las demás filas siguen");
            }
        }

        [TestMethod]
        public void Correo_ConErrorYReintento_LlevaElErrorYLaFila()
        {
            ServicioPagos servicio = Servicio(null, SinFacturar());

            string cuerpo = CuerpoDelCorreo(servicio, "interbloqueo", ReglaTextoContabilizacionCobro.REINTENTO_PROGRAMADO);

            StringAssert.Contains(cuerpo, "No se ha podido contabilizar");
            StringAssert.Contains(cuerpo, System.Web.HttpUtility.HtmlEncode(ReglaTextoContabilizacionCobro.REINTENTO_PROGRAMADO));
        }

        [TestMethod]
        public void Correo_SinTexto_SinFila()
        {
            ServicioPagos servicio = Servicio(null, SinFacturar());

            string cuerpo = CuerpoDelCorreo(servicio, null, null);

            Assert.IsFalse(cuerpo.Contains(">Contabilizado</td>"));
        }
    }
}
