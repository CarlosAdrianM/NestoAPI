using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>
    /// Carlos 21/12/26: el embargo de nómina que el banco carga desde noviembre de 2026 como un tributo municipal (17/016, «01600054DIS /
    /// TRIBUTOS»). Caso real: cargo de 11,69 € el 26/11/2026 y en la 46500004 «Embargo Miguel (Ayto. Torrejón)», Haber 11,69, NOMINA, 26/11/2026.
    /// </summary>
    [TestClass]
    public class EmbargoNominaPendienteTests
    {
        private static readonly DateTime CARGO = new DateTime(2026, 11, 26);
        private const string MIGUEL = "Embargo Miguel (Ayto. Torrejón)";
        private static int orden = 1;

        private static ApunteEmbargoNomina Nomina(decimal haber, DateTime fecha, string concepto = MIGUEL) => new ApunteEmbargoNomina
        {
            NumOrden = orden++, Fecha = fecha, Haber = haber, Documento = "NOMINA", Concepto = concepto, Asiento = 1200000 + orden
        };

        private static ApunteEmbargoNomina Saldo(decimal debe, DateTime fecha, string concepto) => new ApunteEmbargoNomina
        {
            NumOrden = orden++, Fecha = fecha, Debe = debe, Documento = "1234567890", Concepto = concepto, Asiento = 1200000 + orden
        };

        [TestMethod]
        public void CasoReal_EmbargoPendiente_EsElEmbargoConSuConcepto()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                // Octubre, ya saldado por la regla del formato antiguo (concepto del banco, distinto)
                Nomina(11.69m, new DateTime(2026, 10, 27)),
                Saldo(11.69m, new DateTime(2026, 10, 28), "Embargo Juzgado 1ª Instancia Torrejon"),
                Nomina(11.69m, CARGO)
            });

            Assert.IsTrue(r.Encontrado, r.Mensaje);
            Assert.IsFalse(r.Dudoso);
            Assert.AreEqual(MIGUEL, r.Concepto);
            Assert.AreEqual("NOMINA", r.Documento);
            Assert.AreEqual(CARGO, r.FechaNomina);
            Assert.AreEqual(11.69m, r.Importe);
            Assert.AreEqual(1, r.Pendientes);
            Assert.AreEqual("46500004", r.Cuenta);
        }

        [TestMethod]
        public void DatosRealesDeLaCuenta_NominasConOtroTextoYaSaldadas_SoloQuedaLaDeNoviembre()
        {
            // Lo que hay en la 46500004 el 21/12/26: las de septiembre y octubre dicen «Embargo Miguel» y se saldaron con el formato antiguo;
            // la de noviembre dice «Embargo Miguel (Ayto. Torrejón)». No son empleados distintos: no puede salir Dudoso.
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                Nomina(11.69m, new DateTime(2026, 9, 28), "Embargo Miguel"),
                Saldo(11.69m, new DateTime(2026, 9, 28), "Embargo Sotillos Bugidos Victor Miguel"),
                Nomina(11.69m, new DateTime(2026, 10, 26), "Embargo Miguel"),
                Saldo(11.69m, new DateTime(2026, 10, 26), "Embargo Sotillos Bugidos Victor Miguel"),
                Nomina(11.69m, CARGO)
            });

            Assert.IsTrue(r.Encontrado, r.Mensaje);
            Assert.IsFalse(r.Dudoso);
            Assert.AreEqual(MIGUEL, r.Concepto);
            Assert.AreEqual(CARGO, r.FechaNomina);
        }

        [TestMethod]
        public void SinApunteDeNomina_NoEsEmbargo()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new ApunteEmbargoNomina[0]);

            Assert.IsFalse(r.Encontrado);
            Assert.IsFalse(r.Dudoso);
            Assert.IsNull(r.Concepto);
            StringAssert.Contains(r.Mensaje, "a mano");
        }

        [TestMethod]
        public void YaSaldado_NoEsContabilizable()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                Nomina(11.69m, CARGO),
                Saldo(11.69m, CARGO, MIGUEL)
            });

            Assert.IsFalse(r.Encontrado);
            Assert.AreEqual(0, r.Pendientes);
            StringAssert.Contains(r.Mensaje, "saldados");
        }

        [TestMethod]
        public void ImporteDistinto_NoEsEmbargo()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.70m, CARGO, new[] { Nomina(11.69m, CARGO) });

            Assert.IsFalse(r.Encontrado);
        }

        [TestMethod]
        public void HaberQueNoEsEmbargo_NoCuenta()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[] { Nomina(11.69m, CARGO, "Retención judicial Miguel") });

            Assert.IsFalse(r.Encontrado);
        }

        [TestMethod]
        public void DosEmpleadosConElMismoImporte_Dudoso()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                Nomina(11.69m, CARGO),
                Nomina(11.69m, CARGO, "Embargo Lucía (Ayto. Madrid)")
            });

            Assert.IsFalse(r.Encontrado);
            Assert.IsTrue(r.Dudoso);
            Assert.AreEqual(2, r.Candidatos.Count);
            StringAssert.Contains(r.Mensaje, "Lucía");
        }

        [TestMethod]
        public void DosEmpleados_UnoYaSaldadoConSuConcepto_SeEligeElOtro()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                Nomina(11.69m, CARGO),
                Nomina(11.69m, CARGO, "Embargo Lucía (Ayto. Madrid)"),
                Saldo(11.69m, CARGO, "EMBARGO LUCÍA  (AYTO. MADRID)")
            });

            Assert.IsTrue(r.Encontrado, r.Mensaje);
            Assert.AreEqual(MIGUEL, r.Concepto);
        }

        [TestMethod]
        public void DosEmpleados_UnSaldoQueNoSeSabeDeCual_Dudoso()
        {
            EmbargoNominaPendienteDTO r = ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[]
            {
                Nomina(11.69m, CARGO),
                Nomina(11.69m, CARGO, "Embargo Lucía (Ayto. Madrid)"),
                Saldo(11.69m, CARGO, "Embargo a mano")
            });

            Assert.IsFalse(r.Encontrado);
            Assert.IsTrue(r.Dudoso);
        }

        [TestMethod]
        public void Ventana_SesentaDiasAntesYCincoDespues()
        {
            Assert.AreEqual(new DateTime(2026, 9, 27), ReglaEmbargoNominaPendiente.Desde(CARGO));
            Assert.AreEqual(new DateTime(2026, 12, 1), ReglaEmbargoNominaPendiente.Hasta(CARGO));

            Assert.IsTrue(ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[] { Nomina(11.69m, new DateTime(2026, 12, 1)) }).Encontrado,
                "la nómina contabilizada unos días después del cargo");
            Assert.IsFalse(ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[] { Nomina(11.69m, new DateTime(2026, 12, 2)) }).Encontrado);
            Assert.IsFalse(ReglaEmbargoNominaPendiente.Decidir("1", -11.69m, CARGO, new[] { Nomina(11.69m, new DateTime(2026, 9, 26)) }).Encontrado);
        }

        [TestMethod]
        public async Task Servicio_UnaLecturaConLaVentanaYElImporteEnPositivo()
        {
            ILectorEmbargoNomina lector = A.Fake<ILectorEmbargoNomina>();
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<decimal>._, A<DateTime>._, A<DateTime>._))
                .Returns(new List<ApunteEmbargoNomina> { Nomina(11.69m, CARGO) });

            EmbargoNominaPendienteDTO r = await new ServicioEmbargoNominaPendiente(lector).Buscar("1", -11.69m, CARGO);

            Assert.IsTrue(r.Encontrado);
            A.CallTo(() => lector.Leer("1", "46500004", 11.69m, new DateTime(2026, 9, 27), new DateTime(2026, 12, 1))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void LaConsulta_EsUnaYParametrizada()
        {
            StringAssert.Contains(LectorEmbargoNominaSql.SQL, "@Empresa");
            StringAssert.Contains(LectorEmbargoNominaSql.SQL, "[Nº Cuenta] = @Cuenta");
            StringAssert.Contains(LectorEmbargoNominaSql.SQL, "c.Debe = @Importe OR c.Haber = @Importe");
            Assert.AreEqual(1, LectorEmbargoNominaSql.SQL.Split(new[] { "SELECT" }, StringSplitOptions.None).Length - 1);
        }

        [TestMethod]
        public async Task Endpoint_OkY400()
        {
            ILectorEmbargoNomina lector = A.Fake<ILectorEmbargoNomina>();
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<decimal>._, A<DateTime>._, A<DateTime>._))
                .Returns(new List<ApunteEmbargoNomina> { Nomina(11.69m, CARGO) });
            var controller = new BancosController(A.Fake<NVEntities>()) { CrearServicioEmbargoNomina = () => new ServicioEmbargoNominaPendiente(lector) };

            var ok = (OkNegotiatedContentResult<EmbargoNominaPendienteDTO>)await controller.GetEmbargoNominaPendiente(-11.69m, CARGO, "1");
            Assert.AreEqual(MIGUEL, ok.Content.Concepto);
            Assert.IsInstanceOfType(await controller.GetEmbargoNominaPendiente(0m, CARGO, "1"), typeof(BadRequestErrorMessageResult));
        }
    }
}
