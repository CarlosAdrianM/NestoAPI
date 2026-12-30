using FakeItEasy;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using System;
using System.Collections.Generic;
using System.Transactions;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Regresión del 29/12/26 (pedido 934283): un job encolado dentro del TransactionScope de «unir pedidos» (la sombra de la adjudicación
    /// por antigüedad) alistaba la conexión de Hangfire en la transacción, escalaba a MSDTC y el guardado entero fallaba. El filtro hace
    /// que Hangfire guarde el job fuera de la transacción ambiente y la deja como estaba al terminar.
    /// </summary>
    [TestClass]
    public class FiltroEncolarFueraDeTransaccionTests
    {
        private List<Exception> avisos;

        [TestInitialize]
        public void Preparar()
        {
            avisos = new List<Exception>();
            FiltroEncolarFueraDeTransaccion.Registrador = avisos.Add;
        }

        [TestCleanup]
        public void Limpiar() => FiltroEncolarFueraDeTransaccion.Registrador = null;

        public static void TrabajoDePrueba()
        {
        }

        private static CreatingContext Creando()
        {
            var contexto = new CreateContext(A.Fake<JobStorage>(), A.Fake<IStorageConnection>(), Job.FromExpression(() => TrabajoDePrueba()), new EnqueuedState());
            return new CreatingContext(contexto);
        }

        [TestMethod]
        public void DentroDeUnTransactionScope_ElJobSeGuardaSinTransaccionAmbiente_YAlTerminarVuelveLaDeAntes()
        {
            var filtro = new FiltroEncolarFueraDeTransaccion();
            using (var transaccion = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                Transaction deAntes = Transaction.Current;
                Assert.IsNotNull(deAntes);
                CreatingContext creando = Creando();

                filtro.OnCreating(creando);
                Assert.IsNull(Transaction.Current, "Mientras Hangfire guarda el job no puede haber transacción ambiente: su conexión se alistaría (MSDTC)");

                filtro.OnCreated(new CreatedContext(creando, null, false, null));
                Assert.AreSame(deAntes, Transaction.Current, "Al terminar, quien encola sigue en su transacción");
                Assert.AreEqual(TransactionStatus.Active, deAntes.TransactionInformation.Status);
                transaccion.Complete();
            }
            Assert.AreEqual(1, avisos.Count);
            StringAssert.StartsWith(avisos[0].Message, FiltroEncolarFueraDeTransaccion.PREFIJO);
            StringAssert.Contains(avisos[0].Message, "TrabajoDePrueba");
        }

        [TestMethod]
        public void SiCrearElJobFalla_LaTransaccionDeQuienEncolaTambienVuelve()
        {
            var filtro = new FiltroEncolarFueraDeTransaccion();
            using (new TransactionScope())
            {
                Transaction deAntes = Transaction.Current;
                CreatingContext creando = Creando();

                filtro.OnCreating(creando);
                filtro.OnCreated(new CreatedContext(creando, null, false, new InvalidOperationException("Hangfire no ha podido guardar")));

                Assert.AreSame(deAntes, Transaction.Current);
            }
        }

        [TestMethod]
        public void SinTransaccionAmbiente_NoHaceNadaNiAvisa()
        {
            var filtro = new FiltroEncolarFueraDeTransaccion();
            CreatingContext creando = Creando();

            filtro.OnCreating(creando);
            Assert.IsFalse(creando.Items.ContainsKey(FiltroEncolarFueraDeTransaccion.CLAVE));
            filtro.OnCreated(new CreatedContext(creando, null, false, null));

            Assert.IsNull(Transaction.Current);
            Assert.AreEqual(0, avisos.Count);
        }

        [TestMethod]
        public void NuncaLanza_AunqueNoLlegueContexto()
        {
            var filtro = new FiltroEncolarFueraDeTransaccion();
            using (new TransactionScope())
            {
                Transaction deAntes = Transaction.Current;
                filtro.OnCreating(null);
                filtro.OnCreated(null);
                Assert.AreSame(deAntes, Transaction.Current, "Sin contexto donde guardarla, la transacción no se aparta");
            }
        }
    }
}
