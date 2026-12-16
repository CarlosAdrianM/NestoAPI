using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Models.Picking
{
    /// <summary>
    /// Sugerencia 1696 (Manuel, 16/12/26): el aviso al coger picking sale también SIN la casilla «Avisar con importe» cuando el pedido ya
    /// tuvo una entrega anterior y ahora coge picking lo que quedaba pendiente. Mismo núcleo y un solo aviso por pedido.
    /// </summary>
    [TestClass]
    public class AvisoPickingLoPendienteTests
    {
        private List<MailMessage> enviados;
        private List<Exception> fallos;
        private Action<MailMessage> enviarOriginal;
        private Action<Exception> registrarOriginal;

        [TestInitialize]
        public void Preparar()
        {
            enviados = new List<MailMessage>();
            fallos = new List<Exception>();
            enviarOriginal = GestorAvisosPicking.EnviarCorreo;
            registrarOriginal = GestorAvisosPicking.RegistrarFallo;
            GestorAvisosPicking.EnviarCorreo = m => enviados.Add(m);
            GestorAvisosPicking.RegistrarFallo = ex => fallos.Add(ex);
        }

        [TestCleanup]
        public void Limpiar()
        {
            GestorAvisosPicking.EnviarCorreo = enviarOriginal;
            GestorAvisosPicking.RegistrarFallo = registrarOriginal;
        }

        private static LineaPedidoPicking Producto(string producto, int reservada, decimal baseImponible = 100) => new LineaPedidoPicking
        {
            TipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
            Producto = producto,
            Texto = "CREMA " + producto,
            BaseImponible = baseImponible,
            Total = baseImponible * 1.21m,
            Cantidad = Math.Max(1, reservada),
            CantidadReservada = reservada
        };

        /// <summary>Un pedido de vendedor, sin la casilla, que ya tuvo una entrega anterior y ahora saca lo pendiente.</summary>
        private static PedidoPicking PedidoConEntregaAnterior(int id = 931500)
        {
            // Con el rellenador de prepagos falso: CorreoUsuarioPedido no va a la base de datos
            var pedido = new PedidoPicking(A.Fake<IRellenadorPrepagosService>())
            {
                Empresa = "1  ",
                Id = id,
                Cliente = "20000",
                Vendedor = "JE",
                Usuario = "NUEVAVISION\\Lidia",
                AvisarConImporteAlCogerPicking = false,
                TieneEntregaAnterior = true,
                Lineas = new List<LineaPedidoPicking> { Producto("17404", 2), Producto("43498", 0) }
            };
            return pedido;
        }

        // --- Quién se avisa ---

        [TestMethod]
        public void Preparar_SinCasillaConEntregaAnterior_SeAvisaDeLoPendiente()
        {
            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { PedidoConEntregaAnterior() }, () => true);

            Assert.AreEqual(MotivosAvisoPicking.LoPendiente, avisos.Single().Motivos);
        }

        [TestMethod]
        public void Preparar_SinCasillaSinEntregaAnterior_NoSeAvisa()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.TieneEntregaAnterior = false;
            bool leido = false;

            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { pedido }, () => { leido = true; return true; });

            Assert.AreEqual(0, avisos.Count);
            Assert.IsFalse(leido, "Sin ningún pedido que lo necesite, ni se lee el interruptor");
        }

        [TestMethod]
        public void Preparar_ConCasillaYEntregaAnterior_UnSoloAvisoConLosDosMotivos()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.AvisarConImporteAlCogerPicking = true;

            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { pedido, pedido }, () => true);

            Assert.AreEqual(1, avisos.Count, "Un solo aviso por pedido aunque venga dos veces");
            Assert.AreEqual(MotivosAvisoPicking.Importe | MotivosAvisoPicking.LoPendiente, avisos[0].Motivos);
        }

        [TestMethod]
        public void Preparar_CanalesExcluidos_NoSeAvisaDeLoPendiente()
        {
            PedidoPicking nota = PedidoConEntregaAnterior(1);
            nota.EsNotaEntrega = true;
            PedidoPicking tienda = PedidoConEntregaAnterior(2);
            tienda.EsTiendaOnline = true; // web, Amazon, Perfumes Club, Miravia y la app de clientes
            PedidoPicking eden = PedidoConEntregaAnterior(3);
            eden.Cliente = Constantes.ClientesEspeciales.EL_EDEN + "   ";

            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { nota, tienda, eden }, () => true);

            Assert.AreEqual(0, avisos.Count);
        }

        [TestMethod]
        public void Preparar_SinProductosQueSalgan_NoSeAvisaDeLoPendiente()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.Lineas = new List<LineaPedidoPicking>
            {
                Producto("17404", 0),
                new LineaPedidoPicking { TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "62400003", Cantidad = 1, CantidadReservada = 1, BaseImponible = 5 }
            };

            Assert.AreEqual(0, GestorAvisosPicking.Preparar(new[] { pedido }, () => true).Count);
        }

        [TestMethod]
        public void Preparar_InterruptorApagado_SoloLosDeLaCasilla()
        {
            PedidoPicking soloPendiente = PedidoConEntregaAnterior(1);
            PedidoPicking conCasilla = PedidoConEntregaAnterior(2);
            conCasilla.AvisarConImporteAlCogerPicking = true;

            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { soloPendiente, conCasilla }, () => false);

            Assert.AreEqual(2, avisos.Single().Pedido.Id);
            Assert.AreEqual(MotivosAvisoPicking.Importe, avisos.Single().Motivos);
        }

        [TestMethod]
        public void Preparar_SiFallaElInterruptor_NoRompeYSiguenLosDeLaCasilla()
        {
            PedidoPicking conCasilla = PedidoConEntregaAnterior(2);
            conCasilla.AvisarConImporteAlCogerPicking = true;

            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { PedidoConEntregaAnterior(1), conCasilla },
                () => throw new InvalidOperationException("sin conexión"));

            Assert.AreEqual(MotivosAvisoPicking.Importe, avisos.Single().Motivos);
            Assert.AreEqual(1, fallos.Count, "A ELMAH");
        }

        [TestMethod]
        public void InterpretarInterruptor_SinFilaEncendido_YSeApagaConCeroOApagado()
        {
            Assert.IsTrue(GestorAvisosPicking.InterpretarInterruptor(null));
            Assert.IsTrue(GestorAvisosPicking.InterpretarInterruptor(""));
            Assert.IsTrue(GestorAvisosPicking.InterpretarInterruptor("1"));
            Assert.IsFalse(GestorAvisosPicking.InterpretarInterruptor("0"));
            Assert.IsFalse(GestorAvisosPicking.InterpretarInterruptor(" Apagado "));
            Assert.IsFalse(GestorAvisosPicking.InterpretarInterruptor("false"));
        }

        // --- El texto ---

        [TestMethod]
        public void ComponerCorreo_SoloLoPendiente_DiceQueEsLoPendienteLosProductosYQueSeAviseAlCliente()
        {
            MailMessage mail = GestorAvisosPicking.ComponerCorreo(PedidoConEntregaAnterior(), MotivosAvisoPicking.LoPendiente,
                "vendedor@nv.es", "lidia@nv.es");

            Assert.AreEqual("Pedido 931500 - c/ 20000", mail.Subject, "Mismo asunto: misma conversación en Outlook");
            Assert.AreEqual(2, mail.To.Count);
            StringAssert.Contains(mail.Body, "lo que quedaba pendiente</b> de un pedido que ya se sirvió en parte");
            StringAssert.Contains(mail.Body, "Es el momento de avisar al cliente, por si quiere ampliar el pedido o quitar algo.");
            StringAssert.Contains(mail.Body, "Estos son los productos que van ahora:");
            StringAssert.Contains(mail.Body, "17404");
            StringAssert.Contains(mail.Body, "CREMA 17404");
            Assert.IsFalse(mail.Body.Contains("43498"), "Lo que no sale en esta tanda no se enseña");
            Assert.IsFalse(mail.Body.Contains("Total a cobrar"), "Sin la casilla no va el importe");
            StringAssert.Contains(mail.Body, "porque el pedido ya tuvo una entrega anterior");
        }

        [TestMethod]
        public void ComponerCorreo_LasDosCosas_UnCorreoConElImporteYElParrafoDeLoPendiente()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.AvisarConImporteAlCogerPicking = true;

            MailMessage mail = GestorAvisosPicking.ComponerCorreo(pedido, MotivosAvisoPicking.Importe | MotivosAvisoPicking.LoPendiente,
                "vendedor@nv.es", null);

            StringAssert.Contains(mail.Body, "Total a cobrar (IVA incluido)");
            StringAssert.Contains(mail.Body, GestorAvisosPicking.PARRAFO_LO_PENDIENTE);
            StringAssert.Contains(mail.Body, "tiene marcada la casilla \"Avisar con importe cuando coja picking\" y ya tuvo una entrega anterior");
        }

        [TestMethod]
        public void ComponerCorreo_DescripcionConSimbolos_SeEscapa()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.Lineas[0].Texto = "CHAMPÚ <A&B>";

            MailMessage mail = GestorAvisosPicking.ComponerCorreo(pedido, MotivosAvisoPicking.LoPendiente, "vendedor@nv.es", null);

            StringAssert.Contains(mail.Body, "CHAMPÚ &lt;A&amp;B&gt;");
        }

        [TestMethod]
        public void ComponerNotificacion_SoloLoPendiente()
        {
            NotificacionPushDTO n = GestorAvisosPicking.ComponerNotificacion(PedidoConEntregaAnterior(), MotivosAvisoPicking.LoPendiente);

            Assert.AreEqual("El pedido 931500 sale con lo que quedaba pendiente", n.Titulo);
            Assert.AreEqual("Cliente 20000: el pedido ya se sirvió en parte. Avise al cliente por si quiere ampliar o quitar algo.", n.Cuerpo);
            Assert.AreEqual(GestorAvisosPicking.TIPO_NOTIFICACION, n.Tipo, "Nesto y NestoApp ya abren el pedido con este tipo");
            Assert.AreEqual("1", n.Datos["empresa"]);
        }

        [TestMethod]
        public void ComponerNotificacion_LasDosCosas_ElImporteYLoPendiente()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.AvisarConImporteAlCogerPicking = true;

            NotificacionPushDTO n = GestorAvisosPicking.ComponerNotificacion(pedido, MotivosAvisoPicking.Importe | MotivosAvisoPicking.LoPendiente);

            Assert.AreEqual("El pedido 931500 ha cogido picking", n.Titulo);
            StringAssert.Contains(n.Cuerpo, "IVA incluido");
            StringAssert.Contains(n.Cuerpo, "Es lo que quedaba pendiente: avise al cliente por si quiere ampliar o quitar algo.");
        }

        // --- El envío: un solo aviso y nunca rompe ---

        [TestMethod]
        public async Task ConCasillaYEntregaAnterior_UnSoloCorreoYUnaSolaNotificacion()
        {
            PedidoPicking pedido = PedidoConEntregaAnterior();
            pedido.AvisarConImporteAlCogerPicking = true;
            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { pedido }, () => true);
            IServicioNotificacionesPush notificaciones = A.Fake<IServicioNotificacionesPush>();

            GestorAvisosPicking.EnviarCorreos(avisos, v => "vendedor@nv.es");
            await GestorAvisosPicking.AvisarEnAplicaciones(avisos, notificaciones);

            Assert.AreEqual(1, enviados.Count);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Lidia", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>.Ignored))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => notificaciones.EnviarAUsuario("Lidia", Constantes.Aplicaciones.NESTO_APP, A<NotificacionPushDTO>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void EnviarCorreos_SiFallaUno_SigueConElRestoYVaAElmah()
        {
            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { PedidoConEntregaAnterior(1), PedidoConEntregaAnterior(2) }, () => true);
            int llamadas = 0;
            GestorAvisosPicking.EnviarCorreo = m =>
            {
                llamadas++;
                if (llamadas == 1)
                {
                    throw new SmtpException("SMTP caído");
                }
                enviados.Add(m);
            };

            GestorAvisosPicking.EnviarCorreos(avisos, v => "vendedor@nv.es");

            Assert.AreEqual(1, enviados.Count);
            Assert.AreEqual(1, fallos.Count);
        }

        [TestMethod]
        public void EnviarCorreos_SiFallaLaBusquedaDelVendedor_NoRompe()
        {
            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(new[] { PedidoConEntregaAnterior() }, () => true);

            GestorAvisosPicking.EnviarCorreos(avisos, v => throw new InvalidOperationException("BD caída"));

            Assert.AreEqual(0, enviados.Count);
            Assert.AreEqual(1, fallos.Count);
        }

        [TestMethod]
        public async Task AvisarEnAplicaciones_SinAvisos_NoHaceNada()
        {
            IServicioNotificacionesPush notificaciones = A.Fake<IServicioNotificacionesPush>();

            await GestorAvisosPicking.AvisarEnAplicaciones(new List<AvisoPicking>(), notificaciones);
            await GestorAvisosPicking.AvisarEnAplicaciones(null, notificaciones);

            A.CallTo(notificaciones).MustNotHaveHappened();
        }
    }
}
