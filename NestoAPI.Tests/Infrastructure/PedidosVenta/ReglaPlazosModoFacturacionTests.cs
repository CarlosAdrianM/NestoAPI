using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using M = NestoAPI.Models.Constantes.Pedidos.ModosFacturacion;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#926 (incidencia 1685, pedido 933207): el PUT ya no manda PlazosPago en el SET si no cambian, y lo que hacía el disparador
    /// trgCabPedidoVtaUpd con los plazos lo decide la API.
    /// </summary>
    [TestClass]
    public class ReglaPlazosModoFacturacionTests
    {
        private static DecisionPlazosModoFacturacion Decidir(string antes, string despues, bool ficha, bool informado, byte modo,
            string periodo = "NRM", Func<bool> fichaFunc = null) =>
            ReglaPlazosModoFacturacion.Decidir(antes, despues, periodo, informado, modo, M.EsAlCompletar(modo), fichaFunc ?? (() => ficha));

        // ---- ¿cambian los plazos? ----

        [TestMethod]
        public void PlazosCambian_IgualesConEspacios_NoCambian()
        {
            Assert.IsFalse(ReglaPlazosModoFacturacion.PlazosCambian("1/30      ", "1/30"));
            Assert.IsFalse(ReglaPlazosModoFacturacion.PlazosCambian(" 1/30", "1/30 "));
            Assert.IsFalse(ReglaPlazosModoFacturacion.PlazosCambian(null, ""));
            Assert.IsFalse(ReglaPlazosModoFacturacion.PlazosCambian(null, "   "));
        }

        [TestMethod]
        public void PlazosCambian_Distintos_Cambian()
        {
            Assert.IsTrue(ReglaPlazosModoFacturacion.PlazosCambian("1/30      ", "30/60"));
            Assert.IsTrue(ReglaPlazosModoFacturacion.PlazosCambian(null, "1/30"));
            Assert.IsTrue(ReglaPlazosModoFacturacion.PlazosCambian("CONTADO", "contado"), "Un cambio de mayúsculas se escribe");
        }

        // ---- el caso de la incidencia: plazos de la ficha, sin cambios, «al completar» ----

        [TestMethod]
        public void Pedido933207_PlazosDeLaFichaSinCambiar_AlCompletar_FueraDelSetYSinReescribir()
        {
            DecisionPlazosModoFacturacion d = Decidir("1/30      ", "1/30", ficha: true, informado: true, modo: M.AL_COMPLETAR);

            Assert.IsFalse(d.PlazosCambian, "PlazosPago no va en el SET: el disparador no actúa");
            Assert.AreEqual(M.AL_COMPLETAR, d.ModoFacturacion);
            Assert.IsTrue(d.MantenerJunto);
            Assert.IsFalse(d.ModoCorregido);
            Assert.IsFalse(d.ReescribirModoTrasGuardar);
        }

        [TestMethod]
        public void PlazosCambianAUnosDeLaFicha_AlCompletar_SeReescribeTrasGuardar()
        {
            DecisionPlazosModoFacturacion d = Decidir("30/60", "1/30", ficha: true, informado: true, modo: M.AL_COMPLETAR);

            Assert.IsTrue(d.PlazosCambian);
            Assert.IsTrue(d.ReescribirModoTrasGuardar);
            Assert.AreEqual(M.AL_COMPLETAR, d.ModoFacturacion);
        }

        [TestMethod]
        public void PlazosCambianAUnosDeLaFicha_PorEntregasOTodoAhora_NoHaceFaltaReescribir()
        {
            Assert.IsFalse(Decidir("30/60", "1/30", ficha: true, informado: true, modo: M.POR_ENTREGAS).ReescribirModoTrasGuardar);
            Assert.IsFalse(Decidir("30/60", "1/30", ficha: true, informado: true, modo: M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES).ReescribirModoTrasGuardar);
        }

        [TestMethod]
        public void PlazosCambianAUnosQueNoSonDeLaFicha_AlCompletar_NoSeReescribe()
        {
            // El disparador pone MantenerJunto = 1, que ya lo es
            DecisionPlazosModoFacturacion d = Decidir("1/30", "30/60/90", ficha: false, informado: true, modo: M.AL_COMPLETAR);
            Assert.IsTrue(d.PlazosCambian);
            Assert.IsFalse(d.ReescribirModoTrasGuardar);
        }

        // ---- la protección contraria: plazos que no son de la ficha → una sola factura ----

        [TestMethod]
        public void SinInformar_PorEntregas_PlazosQueNoSonDeLaFicha_PasaAAlCompletar()
        {
            DecisionPlazosModoFacturacion d = Decidir("30/60/90", "30/60/90", ficha: false, informado: false, modo: M.POR_ENTREGAS);

            Assert.AreEqual(M.AL_COMPLETAR, d.ModoFacturacion);
            Assert.IsTrue(d.MantenerJunto);
            Assert.IsTrue(d.ModoCorregido);
            Assert.IsFalse(d.PlazosCambian);
        }

        [TestMethod]
        public void SinInformar_PorEntregas_PlazosCambiadosQueNoSonDeLaFicha_PasaAAlCompletar()
        {
            DecisionPlazosModoFacturacion d = Decidir("1/30", "30/60/90", ficha: false, informado: false, modo: M.POR_ENTREGAS);
            Assert.AreEqual(M.AL_COMPLETAR, d.ModoFacturacion);
            Assert.IsTrue(d.ModoCorregido);
            Assert.IsFalse(d.ReescribirModoTrasGuardar, "No son de la ficha: el disparador deja MantenerJunto = 1");
        }

        [TestMethod]
        public void SinInformar_PorEntregas_PlazosDeLaFicha_SeQuedaPorEntregas()
        {
            DecisionPlazosModoFacturacion d = Decidir("1/30", "1/30", ficha: true, informado: false, modo: M.POR_ENTREGAS);
            Assert.AreEqual(M.POR_ENTREGAS, d.ModoFacturacion);
            Assert.IsFalse(d.MantenerJunto);
            Assert.IsFalse(d.ModoCorregido);
        }

        [TestMethod]
        public void SinInformar_PorEntregas_ContadoCrOFinDeMes_SeQuedaPorEntregasSinPreguntarALaFicha()
        {
            int preguntas = 0;
            bool Ficha() { preguntas++; return false; }

            Assert.AreEqual(M.POR_ENTREGAS, Decidir("CONTADO", "CONTADO   ", false, informado: false, modo: M.POR_ENTREGAS, fichaFunc: Ficha).ModoFacturacion);
            Assert.AreEqual(M.POR_ENTREGAS, Decidir("CR", "CR", false, informado: false, modo: M.POR_ENTREGAS, fichaFunc: Ficha).ModoFacturacion);
            Assert.AreEqual(M.POR_ENTREGAS, Decidir("30/60", "30/60", false, informado: false, modo: M.POR_ENTREGAS, periodo: "FDM", fichaFunc: Ficha).ModoFacturacion);
            Assert.AreEqual(0, preguntas, "Contado, CR y fin de mes no necesitan ir a la BD");
        }

        [TestMethod]
        public void SinInformar_TodoAhora_PlazosQueNoSonDeLaFicha_SeRespeta()
        {
            // El disparador también lo respetaba (trgCabPedidoVtaModoFacturacion devuelve MantenerJunto a 0 con el 3)
            DecisionPlazosModoFacturacion d = Decidir("30/60/90", "30/60/90", ficha: false, informado: false, modo: M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES);
            Assert.AreEqual(M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, d.ModoFacturacion);
            Assert.IsFalse(d.MantenerJunto);
            Assert.IsFalse(d.ModoCorregido);
        }

        [TestMethod]
        public void Informado_NoSeCorrige()
        {
            // Informado, ya lo ha validado NormalizarModoFacturacion → MotivoRechazo; si los plazos cambian después, va en el SET y actúa el disparador
            DecisionPlazosModoFacturacion d = Decidir("1/30", "30/60/90", ficha: false, informado: true, modo: M.POR_ENTREGAS);
            Assert.AreEqual(M.POR_ENTREGAS, d.ModoFacturacion);
            Assert.IsFalse(d.ModoCorregido);
            Assert.IsTrue(d.PlazosCambian);
        }

        [TestMethod]
        public void LaFichaSoloSePreguntaSiHaceFalta()
        {
            int preguntas = 0;
            bool Ficha() { preguntas++; return true; }

            _ = Decidir("1/30", "1/30", true, informado: true, modo: M.AL_COMPLETAR, fichaFunc: Ficha);
            _ = Decidir("1/30", "30/60", true, informado: true, modo: M.POR_ENTREGAS, fichaFunc: Ficha);
            Assert.AreEqual(0, preguntas);

            _ = Decidir("1/30", "30/60", true, informado: true, modo: M.AL_COMPLETAR, fichaFunc: Ficha);
            Assert.AreEqual(1, preguntas);
        }

        // ---- el aviso cuando la API cambia el modo ----

        [TestMethod]
        public void MensajeModoCorregido_CambiaRespectoALoGuardado_DiceQueQuedaYPorQue()
        {
            DecisionPlazosModoFacturacion d = Decidir("30/60/90", "30/60/90", ficha: false, informado: false, modo: M.POR_ENTREGAS);

            string mensaje = ReglaPlazosModoFacturacion.MensajeModoCorregido(d, M.POR_ENTREGAS);

            Assert.AreEqual("La facturación del pedido ha quedado en «Al completar el pedido» y no en «Por entregas»: los plazos de pago no son " +
                "los de la ficha del cliente, así que el pedido se factura de una vez.", mensaje);
        }

        [TestMethod]
        public void MensajeModoCorregido_YaEstabaAsiGuardado_NoSeRepite()
        {
            DecisionPlazosModoFacturacion d = Decidir("30/60/90", "30/60/90", ficha: false, informado: false, modo: M.POR_ENTREGAS);
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoCorregido(d, M.AL_COMPLETAR));
        }

        [TestMethod]
        public void MensajeModoCorregido_SinCorregir_Null()
        {
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoCorregido(Decidir("1/30", "1/30", true, true, M.AL_COMPLETAR), M.POR_ENTREGAS));
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoCorregido(null, M.POR_ENTREGAS));
        }

        // ---- la red de seguridad tras guardar ----

        [TestMethod]
        public void MensajeModoNoGuardado_Coincide_Null()
        {
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.AL_COMPLETAR, true, M.AL_COMPLETAR, true));
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.POR_ENTREGAS, true, M.POR_ENTREGAS, false));
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, true, M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false));
            // Lo que cuenta es el efectivo: MantenerJunto marcado es «al completar» aunque la columna diga otra cosa
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.AL_COMPLETAR, true, M.POR_ENTREGAS, true));
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.POR_ENTREGAS, true, null, false));
        }

        [TestMethod]
        public void MensajeModoNoGuardado_SinFila_Null()
        {
            Assert.IsNull(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.AL_COMPLETAR, false, null, false));
        }

        [TestMethod]
        public void MensajeModoNoGuardado_LoQueHaciaElDisparador_AvisaConLosDosNombres()
        {
            string mensaje = ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.AL_COMPLETAR, true, M.POR_ENTREGAS, false);

            Assert.AreEqual("La facturación del pedido ha quedado en «Por entregas», no en «Al completar el pedido» como se pidió. " +
                "Revísela y, si se repite, avise a Informática.", mensaje);
        }

        [TestMethod]
        public void MensajeModoNoGuardado_TodoAhoraQueQuedaPorEntregas_Avisa()
        {
            StringAssert.Contains(ReglaPlazosModoFacturacion.MensajeModoNoGuardado(M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, true, M.POR_ENTREGAS, false),
                "ha quedado en «Por entregas», no en «Todo ahora, lo pendiente se entrega después»");
        }

        // ---- la comprobación nunca rompe el PUT ----

        [TestMethod]
        public async Task Comprobar_SiNoSePuedeLeer_DevuelveNullYLoRegistra()
        {
            var registradas = new List<Exception>();
            ComprobacionModoFacturacionGuardado.Registrador = e => registradas.Add(e);
            try
            {
                NVEntities db = A.Fake<NVEntities>();
                A.CallTo(() => db.CabPedidoVtas).Throws(new InvalidOperationException("caída"));

                AvisoPedidoDTO aviso = await ComprobacionModoFacturacionGuardado.Comprobar(db, "1", 933207, M.AL_COMPLETAR, "1/30", "NUEVAVISION\\Marta");

                Assert.IsNull(aviso);
                Assert.AreEqual(1, registradas.Count);
                StringAssert.Contains(registradas[0].Message, "933207");
            }
            finally
            {
                ComprobacionModoFacturacionGuardado.Registrador = null;
            }
        }

        [TestMethod]
        public void TrasGuardar_SinReescribir_Null()
        {
            Assert.IsNull(GuardadoPlazosModoFacturacion.TrasGuardar(null, "1", 1, Decidir("1/30", "1/30", true, true, M.AL_COMPLETAR)));
            Assert.IsNull(GuardadoPlazosModoFacturacion.TrasGuardar(null, "1", 1, null));
            PasoTrasGuardarPedido paso = GuardadoPlazosModoFacturacion.TrasGuardar(null, "1", 933207, Decidir("30/60", "1/30", true, true, M.AL_COMPLETAR));
            Assert.IsNotNull(paso);
            Assert.AreEqual("Guardar el pedido 933207 con su modo de facturación", paso.Operacion);
        }

        [TestMethod]
        public void SqlReescribir_LlevaLasDosColumnasYNoLlevaPlazos()
        {
            StringAssert.Contains(GuardadoPlazosModoFacturacion.SQL_REESCRIBIR_MODO, "MantenerJunto = @p0, ModoFacturacion = @p1");
            Assert.IsFalse(GuardadoPlazosModoFacturacion.SQL_REESCRIBIR_MODO.Contains("PlazosPago"));
        }
    }
}
