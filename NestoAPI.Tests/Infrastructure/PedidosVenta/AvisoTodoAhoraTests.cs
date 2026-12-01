using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System.Collections.Generic;
using F = NestoAPI.Models.Constantes.Pedidos.ModosFacturacion;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Carlos 01/12/26 (pedidos 931412, 931784 y 931867, 30/11/26): «Todo ahora» elegido en un pedido que ya tiene albarán y líneas
    /// pendientes sin picking. El modo 3 actúa en el picking: «Crear factura» solo factura lo que está en albarán. Se avisa (sin
    /// facturar lo pendiente fuera del picking: prdCrearAlbaránVta no deja albaranear líneas sin picking si el pedido tiene alguna con picking).
    /// </summary>
    [TestClass]
    public class AvisoTodoAhoraTests
    {
        private static LineaAvisoTodoAhora L(short estado, int? picking = null) => new LineaAvisoTodoAhora { Estado = estado, Picking = picking };

        [TestMethod]
        public void ConAlbaranYPendienteSinPicking_LoQueEstaEnAlbaranAhoraYLoPendienteEnElPicking()
        {
            string aviso = OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false, new List<LineaAvisoTodoAhora>
            {
                L(Constantes.EstadosLineaVenta.ALBARAN, 51234),
                L(Constantes.EstadosLineaVenta.PENDIENTE)
            });

            Assert.AreEqual("Lo que ya está en albarán se facturará ahora; lo pendiente se facturará cuando el pedido pase por el picking.", aviso);
        }

        [TestMethod]
        public void YaFacturadoYPendienteSinPicking_LoPendienteEnElPicking()
        {
            string aviso = OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false, new List<LineaAvisoTodoAhora>
            {
                L(Constantes.EstadosLineaVenta.FACTURA, 51234),
                L(Constantes.EstadosLineaVenta.EN_CURSO, 0)
            });

            Assert.AreEqual("Lo ya servido está facturado; lo pendiente se facturará cuando el pedido pase por el picking.", aviso);
        }

        [TestMethod]
        public void SinAviso_OtroModo_NotaDeEntrega_SinAlbaran_OLoPendienteYaEnPicking()
        {
            var conAlbaranYPendiente = new List<LineaAvisoTodoAhora> { L(Constantes.EstadosLineaVenta.ALBARAN, 1), L(Constantes.EstadosLineaVenta.PENDIENTE) };
            Assert.IsNull(OpcionesModosPedido.AvisoTodoAhora(F.AL_COMPLETAR, false, conAlbaranYPendiente));
            Assert.IsNull(OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, true, conAlbaranYPendiente));
            Assert.IsNull(OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false,
                new List<LineaAvisoTodoAhora> { L(Constantes.EstadosLineaVenta.PENDIENTE), L(Constantes.EstadosLineaVenta.EN_CURSO) }), "pedido nuevo: el picking lo hace todo");
            Assert.IsNull(OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false,
                new List<LineaAvisoTodoAhora> { L(Constantes.EstadosLineaVenta.ALBARAN, 1), L(Constantes.EstadosLineaVenta.EN_CURSO, 52000) }), "lo pendiente ya va en un picking");
            Assert.IsNull(OpcionesModosPedido.AvisoTodoAhora(F.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, false, null));
        }
    }
}
