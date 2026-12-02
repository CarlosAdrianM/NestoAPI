using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>
    /// Carlos 02/12/26: la regla del cobro de las subvenciones de cursos de la Comunidad de Madrid (25 % anticipo, 35 % inicio, el final a
    /// mano), con los datos reales: expedientes 2026/9543 y 2026/9544 (MPE0210, 81.315,00 €; 25 % = 20.328,75), 2026/9545 (MPP0108,
    /// 45.954,00; 11.488,50) y 2026/9546 (MPP0208, 79.392,00; 19.848,00). Segundos pagos en el banco: 28.460,25 (9543), 16.083,90 (9545) y
    /// 27.787,20 (9546).
    /// </summary>
    [TestClass]
    public class SubvencionesCursoTests
    {
        private static int orden = 1;

        private static ApunteSubvencionCurso Concesion(string curso, decimal importe, int asiento) => new ApunteSubvencionCurso
        {
            NumOrden = orden++, Fecha = new DateTime(2026, 7, 15), Debe = importe, Documento = curso, Asiento = asiento, Delegacion = "ALG",
            Concepto = $"Subvención {curso} 2026 Compromiso contratación"
        };

        private static ApunteSubvencionCurso Pago(string expediente, string curso, decimal importe, int asiento, DateTime? fecha = null) => new ApunteSubvencionCurso
        {
            NumOrden = orden++, Fecha = fecha ?? new DateTime(2026, 8, 20), Haber = importe, Documento = expediente, Asiento = asiento, Delegacion = "ALC",
            Concepto = $"Pago 25% anticipo curso {curso} 2026"
        };

        /// <summary>Como está hoy la 47080001: las cuatro concesiones y los cuatro anticipos de agosto.</summary>
        private static List<ApunteSubvencionCurso> Hoy() => new List<ApunteSubvencionCurso>
        {
            Concesion("MPE0210", 81315.00M, 500),
            Concesion("MPE0210", 81315.00M, 501),
            Concesion("MPP0108", 45954.00M, 502),
            Concesion("MPP0208", 79392.00M, 503),
            Pago("2026/9543", "MPE0210", 20328.75M, 1001),
            Pago("2026/9544", "MPE0210", 20328.75M, 1002),
            Pago("2026/9545", "MPP0108", 11488.50M, 1003),
            Pago("2026/9546", "MPP0208", 19848.00M, 1004)
        };

        [DataTestMethod]
        [DataRow("2026/9543", 28460.25, "MPE0210", 81315.00, "Pago 35% inicio curso MPE0210 2026", 32526.00)]
        [DataRow("2026/9545", 16083.90, "MPP0108", 45954.00, "Pago 35% inicio curso MPP0108 2026", 18381.60)]
        [DataRow("2026/9546", 27787.20, "MPP0208", 79392.00, "Pago 35% inicio curso MPP0208 2026", 31756.80)]
        public void SegundoPago_DatosReales_35PorCientoContabilizable(string expediente, double importe, string curso, double subvencion, string concepto, double pendiente)
        {
            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir(expediente, (decimal)importe, Hoy());

            Assert.IsTrue(r.Contabilizable, r.MotivoNoContabilizable);
            Assert.IsTrue(r.Encontrado);
            Assert.AreEqual(expediente, r.Expediente);
            Assert.AreEqual(curso, r.Curso);
            Assert.AreEqual("47080001", r.CuentaSubvencion);
            Assert.AreEqual("ALC", r.Delegacion);
            Assert.AreEqual((decimal)subvencion, r.ImporteSubvencion);
            Assert.AreEqual(1, r.PagosAnteriores.Count);
            Assert.AreEqual(2, r.NumeroPago);
            Assert.AreEqual(0.35M, r.Porcentaje);
            Assert.AreEqual(concepto, r.ConceptoPropuesto);
            Assert.AreEqual((decimal)pendiente, r.PendienteExpediente);
            Assert.IsNull(r.MotivoNoContabilizable);
        }

        [TestMethod]
        public void SegundoPago_ToleranciaDeUnCentimo()
        {
            Assert.IsTrue(ReglaPagoSubvencionCurso.Decidir("2026/9543", 28460.26M, Hoy()).Contabilizable);
            Assert.IsTrue(ReglaPagoSubvencionCurso.Decidir("2026/9543", 28460.24M, Hoy()).Contabilizable);
            Assert.IsFalse(ReglaPagoSubvencionCurso.Decidir("2026/9543", 28460.27M, Hoy()).Contabilizable);
        }

        [TestMethod]
        public void PagoFinal_SiempreAMano()
        {
            // El 40 % menos descuentos: ni 25 % ni 35 %
            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9543", 31900.00M, Hoy());

            Assert.IsFalse(r.Contabilizable);
            Assert.IsNull(r.Porcentaje);
            Assert.IsNull(r.ConceptoPropuesto);
            Assert.AreEqual("El importe no es el 25 % ni el 35 % de la subvención (81.315,00 €): es el pago final o lleva descuentos; contabilícelo a mano.",
                r.MotivoNoContabilizable);
        }

        [TestMethod]
        public void PagoFinal_ConLosDosAnterioresYa_AMano()
        {
            List<ApunteSubvencionCurso> apuntes = Hoy();
            apuntes.Add(Pago("2026/9543", "MPE0210", 28460.25M, 1100, new DateTime(2026, 11, 28)));

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9543", 32526.00M, apuntes);

            Assert.IsFalse(r.Contabilizable);
            Assert.AreEqual(3, r.NumeroPago);
            Assert.AreEqual(2, r.PagosAnteriores.Count);
            Assert.AreEqual(0M, r.PendienteExpediente);
        }

        [TestMethod]
        public void YaContabilizado_DiceElAsiento()
        {
            List<ApunteSubvencionCurso> apuntes = Hoy();
            apuntes.Add(Pago("2026/9543", "MPE0210", 28460.25M, 1100, new DateTime(2026, 11, 28)));

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9543", 28460.25M, apuntes);

            Assert.IsFalse(r.Contabilizable);
            Assert.AreEqual("Ese importe ya está contabilizado en el asiento 1100.", r.MotivoNoContabilizable);
        }

        [TestMethod]
        public void ExpedienteSinPagos_YSinConcesionQueCase_AMano()
        {
            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9999", 28460.25M, Hoy());

            Assert.IsFalse(r.Encontrado);
            Assert.IsFalse(r.Contabilizable);
            Assert.AreEqual("No hay ningún pago anterior del expediente 2026/9999 en la cuenta 47080001: contabilícelo a mano.", r.MotivoNoContabilizable);
        }

        [TestMethod]
        public void PrimerPago_TodasLasConcesionesYaTienenPagos_AMano()
        {
            // 20.328,75 es el 25 % de las dos MPE0210, pero las dos ya tienen su anticipo (9543 y 9544)
            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9600", 20328.75M, Hoy());

            Assert.IsFalse(r.Contabilizable);
            StringAssert.StartsWith(r.MotivoNoContabilizable, "No hay ningún pago anterior del expediente 2026/9600");
        }

        [TestMethod]
        public void PrimerPago_UnaSolaConcesionLibre_SePropone()
        {
            List<ApunteSubvencionCurso> apuntes = Hoy().Where(a => a.Documento != "2026/9545").ToList(); // como antes del anticipo de la 9545

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9545", 11488.50M, apuntes);

            Assert.IsTrue(r.Contabilizable, r.MotivoNoContabilizable);
            Assert.AreEqual(1, r.NumeroPago);
            Assert.AreEqual(0.25M, r.Porcentaje);
            Assert.AreEqual("MPP0108", r.Curso);
            Assert.AreEqual(45954.00M, r.ImporteSubvencion);
            Assert.AreEqual("Pago 25% anticipo curso MPP0108 2026", r.ConceptoPropuesto);
            Assert.AreEqual("ALC", r.Delegacion);
            Assert.AreEqual(34465.50M, r.PendienteExpediente);
            Assert.AreEqual(502, r.Concesion.Asiento);
            StringAssert.Contains(r.Aviso, "la única sin pagos");
        }

        [TestMethod]
        public void PrimerPago_DosConcesionesIgualesLibres_EligeUnaYLoDice()
        {
            // Agosto: ni la 9543 ni la 9544 tenían todavía el anticipo (mismo curso e importe: son equivalentes)
            List<ApunteSubvencionCurso> apuntes = Hoy().Where(a => a.Documento != "2026/9543" && a.Documento != "2026/9544").ToList();

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9543", 20328.75M, apuntes);

            Assert.IsTrue(r.Contabilizable, r.MotivoNoContabilizable);
            Assert.AreEqual("MPE0210", r.Curso);
            Assert.AreEqual(81315.00M, r.ImporteSubvencion);
            Assert.AreEqual("Pago 25% anticipo curso MPE0210 2026", r.ConceptoPropuesto);
            StringAssert.Contains(r.Aviso, "hay 2 concesiones sin pagos del curso MPE0210 por 81.315,00 €, equivalentes");
        }

        [TestMethod]
        public void PrimerPago_UnaLibreDeDosIguales_LaQueQueda()
        {
            // Pagado ya el anticipo de la 9543: para la 9544 queda una de las dos MPE0210
            List<ApunteSubvencionCurso> apuntes = Hoy().Where(a => a.Documento != "2026/9544").ToList();

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9544", 20328.75M, apuntes);

            Assert.IsTrue(r.Contabilizable, r.MotivoNoContabilizable);
            Assert.AreEqual("MPE0210", r.Curso);
            Assert.AreEqual(501, r.Concesion.Asiento, "la segunda: la primera ya la ocupa la 9543");
        }

        [TestMethod]
        public void PrimerPago_ConcesionesDeCursosDistintosConElMismo25_AMano()
        {
            var apuntes = new List<ApunteSubvencionCurso> { Concesion("MPE0210", 80000M, 600), Concesion("MPP0108", 80000M, 601) };

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9700", 20000M, apuntes);

            Assert.IsFalse(r.Contabilizable);
            StringAssert.Contains(r.MotivoNoContabilizable, "concesiones de cursos distintos (MPE0210 por 80.000,00 €, MPP0108 por 80.000,00 €)");
        }

        [TestMethod]
        public void PrimerPago_Un35SinPagosAnteriores_AMano()
        {
            List<ApunteSubvencionCurso> apuntes = Hoy().Where(a => a.Documento != "2026/9546").ToList();

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9546", 27787.20M, apuntes);

            Assert.IsFalse(r.Contabilizable);
            Assert.AreEqual("No hay ningún pago anterior del expediente 2026/9546 en la cuenta 47080001: contabilícelo a mano.", r.MotivoNoContabilizable);
        }

        [TestMethod]
        public void ConcesionQueNoCasaConElAnticipo_AMano()
        {
            List<ApunteSubvencionCurso> apuntes = Hoy().Where(a => a.Documento != "MPP0208").ToList();
            apuntes.Add(Concesion("MPP0208", 70000M, 700));

            SubvencionExpedienteDTO r = ReglaPagoSubvencionCurso.Decidir("2026/9546", 27787.20M, apuntes);

            Assert.IsFalse(r.Contabilizable);
            StringAssert.Contains(r.MotivoNoContabilizable, "no coincide con la concesión del curso MPP0208 (70.000,00 €)");
        }

        [TestMethod]
        public void Textos_ExpedienteCursoYConcepto()
        {
            Assert.AreEqual("2026/9543", ReglaPagoSubvencionCurso.NormalizarExpediente("ADMÓN.COMUNIDAD DE MADRID EST FCCC/2026/9543 - L2 - NUEVA VISION, S.A."));
            Assert.AreEqual("2026/9543", ReglaPagoSubvencionCurso.NormalizarExpediente(" 2026 / 9543 "));
            Assert.IsNull(ReglaPagoSubvencionCurso.NormalizarExpediente("MPE0210"));
            Assert.AreEqual("MPE0210", ReglaPagoSubvencionCurso.CursoDelConcepto("Pago 25% anticipo curso MPE0210 2026"));
            Assert.AreEqual("MPE0210", ReglaPagoSubvencionCurso.CursoDelConcepto("PAGO ANTICIPO CURSO mpe 0210"));
            Assert.IsNull(ReglaPagoSubvencionCurso.CursoDelConcepto("Pago anticipo"));
            Assert.AreEqual("Pago 25% anticipo curso MPE0210 2026", ReglaPagoSubvencionCurso.Concepto(0.25M, "MPE0210", 2026));
            Assert.AreEqual("Pago 35% inicio curso MPE0210 2026", ReglaPagoSubvencionCurso.Concepto(0.35M, "MPE0210", 2026));
        }

        [TestMethod]
        public async Task Servicio_UnaLecturaConElAnnoDelExpediente()
        {
            ILectorSubvencionesCurso lector = A.Fake<ILectorSubvencionesCurso>();
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<string>._, A<DateTime>._)).Returns(Hoy());

            SubvencionExpedienteDTO r = await new ServicioSubvencionesCurso(lector).Leer("1", "FCCC/2026/9543", 28460.25M);

            Assert.IsTrue(r.Contabilizable);
            A.CallTo(() => lector.Leer("1", "47080001", "2026/9543", new DateTime(2026, 1, 1))).MustHaveHappenedOnceExactly();
            Assert.IsNull(await new ServicioSubvencionesCurso(lector).Leer("1", "MPE0210", 1M), "no es un expediente");
        }

        [TestMethod]
        public void LaConsulta_EsUnaYParametrizada()
        {
            StringAssert.Contains(LectorSubvencionesCursoSql.SQL, "@Empresa");
            StringAssert.Contains(LectorSubvencionesCursoSql.SQL, "@Cuenta");
            StringAssert.Contains(LectorSubvencionesCursoSql.SQL, "[Nº Documento] = @Expediente");
            Assert.AreEqual(1, LectorSubvencionesCursoSql.SQL.Split(new[] { "SELECT" }, StringSplitOptions.None).Length - 1);
        }

        [TestMethod]
        public async Task Endpoint_OkY400()
        {
            ILectorSubvencionesCurso lector = A.Fake<ILectorSubvencionesCurso>();
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<string>._, A<DateTime>._)).Returns(Hoy());
            var controller = new BancosController(A.Fake<NVEntities>()) { CrearServicioSubvenciones = () => new ServicioSubvencionesCurso(lector) };

            var ok = (OkNegotiatedContentResult<SubvencionExpedienteDTO>)await controller.GetSubvencionExpediente("2026/9543", 28460.25M, "1");
            Assert.AreEqual("Pago 35% inicio curso MPE0210 2026", ok.Content.ConceptoPropuesto);
            Assert.IsInstanceOfType(await controller.GetSubvencionExpediente("MPE0210", 28460.25M, "1"), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await controller.GetSubvencionExpediente("2026/9543", 0M, "1"), typeof(BadRequestErrorMessageResult));
        }
    }
}
