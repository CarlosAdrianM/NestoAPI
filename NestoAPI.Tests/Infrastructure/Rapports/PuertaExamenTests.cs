using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Features;
using ModeloLlamadaPedido.Reentrenamiento;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Rapports
{
    /// <summary>
    /// Carlos, 14/12/26 («cada semana tenemos que conseguir mejores modelos, no peores»): la puerta del EXAMEN ACUMULADO del modelo de
    /// llamadas (general y por subgrupo). Funciones puras del núcleo y el reparto del periodo con filas sintéticas, sin entrenar nada.
    /// </summary>
    [TestClass]
    public class PuertaExamenTests
    {
        private static OpcionesPuertaExamen Op() => new OpcionesPuertaExamen { MaxBajadaPrecision = 0.01, MaxBajadaAuc = 0.005 };

        // Las decisiones con examen

        [TestMethod]
        public void Decidir_Gana_SubeElAucYLaPrecisionNoBaja()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.460, 0.725), 7, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.Gana, d.Tipo);
            Assert.IsTrue(d.Promover, "ganar promueve aunque el activo sea de hace una semana");
            StringAssert.Contains(d.Motivo, "GANA");
            StringAssert.Contains(d.Motivo, "AUC +0,008");
        }

        [TestMethod]
        public void Decidir_GanaElAucPeroLaPrecisionBajaDeMas_NoPromueve()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.430, 0.730), 60, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.BajaPrecision, d.Tipo);
            Assert.IsFalse(d.Promover);
            StringAssert.Contains(d.Motivo, "baja 2,7 puntos y solo se tolera 1,0");
        }

        [TestMethod]
        public void Decidir_EmpataConActivoViejo_SePromueveParaRefrescar()
        {
            // El ejemplo de Carlos: activo P@20 45,7 % · candidato 46,7 %; activo AUC 0,717 · candidato 0,714
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.467, 0.714), 35, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.EmpateRefresco, d.Tipo);
            Assert.IsTrue(d.Promover);
            StringAssert.Contains(d.Motivo, "REFRESCAR");
            StringAssert.Contains(d.Motivo, "35 días (más de 28)");
        }

        [TestMethod]
        public void Decidir_EmpataConActivoReciente_NoPromueve()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.467, 0.714), 28, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.EmpateActivoReciente, d.Tipo);
            Assert.IsFalse(d.Promover, "28 días no es MÁS de 28");
            StringAssert.Contains(d.Motivo, "solo tiene 28 días");
        }

        [TestMethod]
        public void Decidir_EmpateSinModeloPropio_ElPrimeroTieneQueGanar()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.467, 0.714), null, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.EmpateActivoReciente, d.Tipo);
            Assert.IsFalse(d.Promover);
            StringAssert.Contains(d.Motivo, "el primero tiene que ganar");
        }

        [TestMethod]
        public void Decidir_BajanLasDos_NuncaAunqueQuepanEnLasTolerancias()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.455, 0.716), 400, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.BajanLasDos, d.Tipo);
            Assert.IsFalse(d.Promover, "aunque el activo tenga más de un año");
            StringAssert.Contains(d.Motivo, "baja en las dos métricas a la vez");
        }

        [TestMethod]
        public void Decidir_ElAucBajaMasQueLaToleranciaDelEmpate_NoPromueve()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, 0.717), new MetricasPuerta(0.470, 0.700), 90, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.BajaAuc, d.Tipo);
            Assert.IsFalse(d.Promover);
            StringAssert.Contains(d.Motivo, "baja 0,017");
        }

        [TestMethod]
        public void Decidir_SinModeloActivo_NoSePromueveACiegas()
        {
            DecisionExamen d = PuertaExamen.Decidir(null, new MetricasPuerta(0.5, 0.8), 90, 20, Op());

            Assert.AreEqual(TipoDecisionExamen.SinModeloActivo, d.Tipo);
            Assert.IsFalse(d.Promover);
            Assert.IsFalse(d.HuboExamen);
        }

        [TestMethod]
        public void Decidir_MetricasSinCalcular_NoPromueve()
        {
            DecisionExamen d = PuertaExamen.Decidir(new MetricasPuerta(0.457, double.NaN), new MetricasPuerta(0.5, 0.8), 90, 20, Op());
            Assert.AreEqual(TipoDecisionExamen.SinMetricas, d.Tipo);
            Assert.IsFalse(d.Promover);
        }

        // Examen suficiente

        [TestMethod]
        public void Suficiencia_ConPocosDias_SinExamenYCuantoFalta()
        {
            // Activo promovido el 12/12/26 con contactos hasta el 04/12; el sábado 19/12 la ventana acaba el 11/12: 7 días sin ver
            PeriodoExamen p = PuertaExamen.Partir(new DateTime(2026, 12, 4), new DateTime(2026, 12, 11));

            DecisionExamen d = PuertaExamen.Suficiencia(p, new ConteoExamen(1500, 60), new ConteoExamen(800, 30), Op());

            Assert.AreEqual(TipoDecisionExamen.SinExamen, d.Tipo);
            Assert.IsFalse(d.Promover);
            Assert.AreEqual("todavía no hay examen suficiente: 1.500 contactos (60 positivos) desde el 04/12/2026, que el modelo activo no vio; " +
                "hacen falta 28 días (14 para aprender y 14 para examinar): faltan 21 días", d.Motivo);
        }

        [TestMethod]
        public void Suficiencia_ConPocosPositivos_SinExamen()
        {
            PeriodoExamen p = PuertaExamen.Partir(new DateTime(2026, 12, 4), new DateTime(2027, 1, 1));

            DecisionExamen d = PuertaExamen.Suficiencia(p, new ConteoExamen(3000, 100), new ConteoExamen(1200, 29), Op());

            Assert.AreEqual(TipoDecisionExamen.SinExamen, d.Tipo);
            StringAssert.Contains(d.Motivo, "1.200 contactos (29 positivos) desde el 18/12/2026");
            StringAssert.Contains(d.Motivo, "hacen falta 300 contactos y 30 positivos");
        }

        [TestMethod]
        public void Suficiencia_ConPocosContactos_SinExamen()
        {
            PeriodoExamen p = PuertaExamen.Partir(new DateTime(2026, 12, 4), new DateTime(2027, 1, 1));

            Assert.AreEqual(TipoDecisionExamen.SinExamen, PuertaExamen.Suficiencia(p, new ConteoExamen(500, 100), new ConteoExamen(299, 50), Op()).Tipo);
            Assert.IsNull(PuertaExamen.Suficiencia(p, new ConteoExamen(800, 100), new ConteoExamen(300, 30), Op()), "en el mínimo justo ya hay examen");
        }

        // El reparto del periodo

        [TestMethod]
        public void Partir_LaMitadDeMasVaAlExamen()
        {
            PeriodoExamen p = PuertaExamen.Partir(new DateTime(2026, 12, 4), new DateTime(2027, 1, 1));
            Assert.AreEqual(new DateTime(2026, 12, 18), p.Mitad);
            Assert.AreEqual(14, p.DiasAprendizaje);
            Assert.AreEqual(14, p.DiasExamen);

            PeriodoExamen impar = PuertaExamen.Partir(new DateTime(2026, 12, 4), new DateTime(2027, 1, 2));
            Assert.AreEqual(14, impar.DiasAprendizaje);
            Assert.AreEqual(15, impar.DiasExamen);

            PeriodoExamen vacio = PuertaExamen.Partir(new DateTime(2027, 1, 2), new DateTime(2027, 1, 1));
            Assert.AreEqual(0, vacio.DiasSinVer);
        }

        [TestMethod]
        public void Ejecutar_ElCandidatoNoVeElExamenYLosDosSeExaminanSoloConLoQueNingunoVio()
        {
            DateTime corte = new DateTime(2026, 9, 1);
            DateTime hasta = new DateTime(2026, 10, 1);
            List<Fila> filas = Filas(new DateTime(2026, 6, 1), hasta);
            List<Fila> vistasPorElCandidato = null;
            List<Fila> examinadas = null;

            ResultadoExamen r = ExamenAcumulado.Ejecutar(filas, hasta, corte, Opciones(), ExamenAcumulado.Contar,
                (ent, examen) => { vistasPorElCandidato = ent; examinadas = examen; return examen.Select(f => f.Label ? 0.9f : 0.1f).ToList(); },
                examen => examen.Select(f => f.Label ? 0.8f : 0.2f).ToList(), 60, "Candidato", "Activo", _ => { });

            Assert.AreEqual(new DateTime(2026, 9, 16), r.Periodo.Mitad);
            Assert.IsTrue(examinadas.All(f => f.Fecha >= r.Periodo.Mitad && f.Fecha < hasta), "el examen es [M, H)");
            Assert.IsTrue(vistasPorElCandidato.All(f => f.Fecha.AddDays(CalculadoraFeatures.VENTANA_POSITIVO_DIAS) < r.Periodo.Mitad),
                "el candidato no ve el examen ni las etiquetas que caen en él (hueco de 7 días)");
            Assert.IsTrue(vistasPorElCandidato.Any(f => f.Fecha >= corte), "sí ve lo que el activo no vio antes de M");
            Assert.AreEqual(examinadas.Count, r.FilasExamen);
            Assert.IsTrue(r.Decision.HuboExamen);
            Assert.AreEqual(TipoDecisionExamen.EmpateRefresco, r.Decision.Tipo, "los dos ordenan perfecto: empatan y el activo es viejo");
            StringAssert.StartsWith(r.Comparacion, "activo P@2 ");
            StringAssert.Contains(r.MotivoCompleto, "examen: ");
        }

        [TestMethod]
        public void Ejecutar_SinExamenSuficiente_NiEntrenaNiPuntua()
        {
            DateTime hasta = new DateTime(2026, 10, 1);
            bool entreno = false;

            ResultadoExamen r = ExamenAcumulado.Ejecutar(Filas(new DateTime(2026, 6, 1), hasta), hasta, new DateTime(2026, 9, 24), Opciones(),
                ExamenAcumulado.Contar, (a, b) => { entreno = true; return null; }, e => { entreno = true; return null; }, 60, "C", "A", _ => { });

            Assert.AreEqual(TipoDecisionExamen.SinExamen, r.Decision.Tipo);
            Assert.IsFalse(entreno, "sin examen no se gasta tiempo entrenando el candidato de examen");
            Assert.AreEqual("", r.Comparacion);
        }

        [TestMethod]
        public void Ejecutar_SinActivo_SinModeloActivo()
        {
            DateTime hasta = new DateTime(2026, 10, 1);
            ResultadoExamen r = ExamenAcumulado.Ejecutar(Filas(new DateTime(2026, 6, 1), hasta), hasta, null, Opciones(), ExamenAcumulado.Contar,
                (a, b) => null, null, null, "C", "A", _ => { });

            Assert.AreEqual(TipoDecisionExamen.SinModeloActivo, r.Decision.Tipo);
            Assert.IsFalse(r.Decision.Promover);
        }

        [TestMethod]
        public void Contar_ContactosDistintosPorClienteYDia()
        {
            var filas = new List<Fila>
            {
                new Fila("A", new DateTime(2026, 9, 1, 10, 0, 0), true),
                new Fila("A", new DateTime(2026, 9, 1, 12, 0, 0), false),
                new Fila("B", new DateTime(2026, 9, 1), true)
            };
            ConteoExamen c = ExamenAcumulado.Contar(filas);
            Assert.AreEqual(2, c.Contactos);
            Assert.AreEqual(2, c.Positivos);
        }

        private static OpcionesReentrenamiento Opciones()
            => new OpcionesReentrenamiento { K = 2, MinContactosExamen = 10, MinPositivosExamen = 3, MaxBajadaAuc = 0.005, MaxBajadaPrecision = 0.01 };

        /// <summary>Cuatro clientes de un vendedor contactados cada día; A y C compran.</summary>
        private static List<Fila> Filas(DateTime desde, DateTime hasta)
        {
            var filas = new List<Fila>();
            for (DateTime d = desde; d < hasta; d = d.AddDays(1))
            {
                foreach (string c in new[] { "A", "B", "C", "D" })
                {
                    filas.Add(new Fila(c, d, c == "A" || c == "C"));
                }
            }
            return filas;
        }

        private sealed class Fila : IFilaEvaluable
        {
            public Fila(string cliente, DateTime fecha, bool label)
            {
                ClienteId = cliente;
                Fecha = fecha;
                Label = label;
            }

            public string ClienteId { get; }
            public bool Label { get; }
            public string Vendedor => "MPP";
            public DateTime Fecha { get; }
            public int AnnoMes => Fecha.Year * 100 + Fecha.Month;
            public string Segmento => "";
        }
    }
}
