using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Incidencia 1629, capa 2 (Carlos 10/12/26): el núcleo «todo o nada», lo que se puede probar sin base de datos. Commit, rollback, unión a
    /// una transacción de fuera, procedimiento que hace ROLLBACK, postcondición y detach: contra SQL de verdad en UnidadDeTrabajoLocalDbTests.
    /// </summary>
    [TestClass]
    public class UnidadDeTrabajoTests
    {
        [TestMethod]
        public async Task SinContexto_SinNombreOSinCuerpo_ArgumentoInvalidoAntesDeTocarNada()
        {
            await Assert.ThrowsExceptionAsync<ArgumentNullException>(() => UnidadDeTrabajo.TodoONadaAsync(null, "x", _ => Task.CompletedTask));
            Assert.ThrowsException<ArgumentNullException>(() => UnidadDeTrabajo.TodoONada(null, "x", _ => { }));
            Assert.ThrowsException<ArgumentNullException>(() => UnidadDeTrabajo.TodoONada(null, "x", (Action<IUnidadDeTrabajo>)null));
        }

        [TestMethod]
        public void Postcondicion_MensajeDeUsted()
        {
            var ex = new PostcondicionIncumplidaException("Entregar la nota 931675", "Quedan líneas sin su baja de stock.");

            Assert.AreEqual("Entregar la nota 931675: Quedan líneas sin su baja de stock. No se ha guardado nada.", ex.Message);
            Assert.AreEqual("Quedan líneas sin su baja de stock.", ex.Motivo);
            Assert.IsInstanceOfType(ex, typeof(InvalidOperationException));
        }

        [TestMethod]
        public void TransaccionPerdida_DiceQueNoSeHaConfirmadoNada()
        {
            var ex = new TransaccionPerdidaException("Facturar el pedido 1", "@@TRANCOUNT = 0");

            StringAssert.Contains(ex.Message, "Facturar el pedido 1: la transacción se ha perdido antes de confirmar (@@TRANCOUNT = 0)");
            StringAssert.Contains(ex.Message, "no se ha confirmado nada");
        }

        [TestMethod]
        public void EfectosTrasConfirmar_UnoQueFallaNoParaALosDemasYVaAElmah()
        {
            var registradas = new List<Exception>();
            var hechos = new List<int>();
            UnidadDeTrabajo.Registrador = registradas.Add;
            try
            {
                EfectosTrasConfirmar.EjecutarBloqueando("Prueba", new List<Func<Task>>
                {
                    () => { hechos.Add(1); return Task.CompletedTask; },
                    () => throw new InvalidOperationException("SignalR caído"),
                    async () => { await Task.Yield(); hechos.Add(3); }
                });
            }
            finally
            {
                UnidadDeTrabajo.Registrador = null;
            }

            CollectionAssert.AreEqual(new[] { 1, 3 }, hechos);
            Assert.AreEqual(1, registradas.Count);
            Assert.AreEqual("[Todo o nada] Prueba: confirmado, pero ha fallado un efecto posterior: SignalR caído", registradas[0].Message);
        }
    }
}
