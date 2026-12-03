using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.Tablero;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>Mediana del resto en la evolución del tablero de KPI (Carlos 03/12/26).</summary>
    [TestClass]
    public class ReglaMedianaRestoTableroTests
    {
        private static readonly DateTime SEMANA = new DateTime(2026, 11, 16);
        private static readonly KpiDePrueba KPI = new KpiDePrueba("A", 0, TipoDuenoKpi.Vendedor);

        private static SemanaKpiGuardada Fila(string dueno, decimal? valor, TipoDuenoKpi tipo = TipoDuenoKpi.Vendedor, string kpi = "A", DateTime? semana = null) =>
            new SemanaKpiGuardada { Kpi = kpi, TipoDueno = tipo, Dueno = dueno, Semana = semana ?? SEMANA, Valor = valor };

        private static MedianaRestoKpi Calcular(string dueno, params SemanaKpiGuardada[] filas) =>
            ReglaMedianaResto.Calcular(KPI, filas, TipoDuenoKpi.Vendedor, dueno, SEMANA);

        [TestMethod]
        public void Impar_ElCentral()
        {
            MedianaRestoKpi m = Calcular("IA", Fila("IA", 100), Fila("JE", 30), Fila("PA", 10), Fila("NV", 20));

            Assert.AreEqual(20m, m.Mediana);
            Assert.AreEqual(3, m.Duenos);
        }

        [TestMethod]
        public void Par_LaMediaDeLosDosCentrales_SinRedondear()
        {
            MedianaRestoKpi m = Calcular("IA", Fila("IA", 0), Fila("JE", 10), Fila("PA", 1), Fila("NV", 2), Fila("CL", 1000));

            Assert.AreEqual(6m, m.Mediana, "Centrales 2 y 10");
            Assert.AreEqual(4, m.Duenos);
            Assert.AreEqual(0.335m, ReglaMedianaResto.Mediana(new[] { 0.33m, 0.34m }));
        }

        [TestMethod]
        public void ExcluyeAlPropio_ConOtroRellenoYMayusculas()
        {
            MedianaRestoKpi m = Calcular(" ia ", Fila("IA  ", 1000), Fila("je", 10), Fila("PA", 20));

            Assert.AreEqual(15m, m.Mediana);
            Assert.AreEqual(2, m.Duenos);
        }

        [TestMethod]
        public void SinValor_NoCuenta()
        {
            MedianaRestoKpi m = Calcular("IA", Fila("JE", null), Fila("PA", 20), Fila("NV", 40), Fila("CL", null));

            Assert.AreEqual(30m, m.Mediana);
            Assert.AreEqual(2, m.Duenos);
        }

        [TestMethod]
        public void UnoONingunoDeLosDemas_SinMediana_PeroConSuNumero()
        {
            MedianaRestoKpi uno = Calcular("IA", Fila("IA", 50), Fila("JE", 10));
            MedianaRestoKpi ninguno = Calcular("IA", Fila("IA", 50), Fila("JE", null));

            Assert.IsNull(uno.Mediana, "Con uno solo sería el dato de un compañero");
            Assert.AreEqual(1, uno.Duenos);
            Assert.IsNull(ninguno.Mediana);
            Assert.AreEqual(0, ninguno.Duenos);
            Assert.AreEqual(2, ReglaMedianaResto.MINIMO_DUENOS_RESTO);
        }

        [TestMethod]
        public void DuenoNulo_ConTodos()
        {
            MedianaRestoKpi m = Calcular(null, Fila("IA", 50), Fila("JE", 10), Fila("PA", 20));

            Assert.AreEqual(20m, m.Mediana);
            Assert.AreEqual(3, m.Duenos);
        }

        [TestMethod]
        public void OtroTipoOtroKpiOUnTipoQueYaNoEsDelKpi_Fuera()
        {
            var kpi = new KpiDePrueba("A", 0, TipoDuenoKpi.Vendedor, TipoDuenoKpi.Empresa);
            var filas = new[]
            {
                Fila("JE", 10), Fila("PA", 20),
                Fila("1", 999, TipoDuenoKpi.Empresa),
                Fila("ALG", 999, TipoDuenoKpi.Almacen),
                Fila("NV", 999, kpi: "B")
            };

            MedianaRestoKpi vendedores = ReglaMedianaResto.Calcular(kpi, filas, TipoDuenoKpi.Vendedor, "IA", SEMANA);
            MedianaRestoKpi almacen = ReglaMedianaResto.Calcular(kpi, filas.Concat(new[] { Fila("REI", 1, TipoDuenoKpi.Almacen) }), TipoDuenoKpi.Almacen, "X", SEMANA);

            Assert.AreEqual(15m, vendedores.Mediana);
            Assert.AreEqual(2, vendedores.Duenos);
            Assert.AreEqual(0, almacen.Duenos, "Almacén ya no es un tipo de este KPI (FilasKpi.EsDeSuTipo)");
            Assert.IsNull(almacen.Mediana);
        }

        [TestMethod]
        public void PorSemana_CadaSemanaConLasSuyas()
        {
            DateTime otra = SEMANA.AddDays(-7);
            var filas = new List<SemanaKpiGuardada>
            {
                Fila("JE", 10), Fila("PA", 20), Fila("NV", 30),
                Fila("JE", 1, semana: otra), Fila("PA", 3, semana: otra), Fila("IA", 100, semana: otra)
            };

            Dictionary<DateTime, MedianaRestoKpi> r = ReglaMedianaResto.PorSemana(KPI, filas, TipoDuenoKpi.Vendedor, "IA");

            Assert.AreEqual(20m, r[SEMANA].Mediana);
            Assert.AreEqual(3, r[SEMANA].Duenos);
            Assert.AreEqual(2m, r[otra].Mediana);
            Assert.AreEqual(2, r[otra].Duenos);
            Assert.AreEqual(2, r.Count);
            Assert.IsNull(ReglaMedianaResto.Mediana(Enumerable.Empty<decimal>()));
        }
    }
}
