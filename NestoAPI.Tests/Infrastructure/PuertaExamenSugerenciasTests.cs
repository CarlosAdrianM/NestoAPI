using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModeloSugerenciasProductos.Entrenamiento;
using ModeloSugerenciasProductos.Evaluacion;
using NestoAPI.Infraestructure.SugerenciasProductos;
using System;
using System.Collections.Generic;
using Examen = ModeloLlamadaPedido.Evaluacion;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Carlos, 14/12/26: la puerta del modelo de sugerencias de productos, examen contra el modelo en uso con datos que ninguno de los dos vio.
    /// Cada decisión y la suficiencia, con números sintéticos.
    /// </summary>
    [TestClass]
    public class PuertaExamenSugerenciasTests
    {
        private static readonly DecisionPuerta GanaAReglas = new DecisionPuerta(true, "P@3 12,1 % (reglas-1) → 15,3 %");
        // Ventana de julio de 2027: validación 03-05/2027, el candidato de examen aprende hasta 01/2027
        private static readonly DateTime Corte = new DateTime(2027, 3, 1);
        private static readonly DateTime UltimaEntrenamiento = new DateTime(2027, 1, 1);
        // El modelo en uso del 12/12/26: instantáneas hasta 10/2026, no vio nada desde 12/2026
        private static readonly DateTime CorteActivo = new DateTime(2026, 12, 1);

        private static ResultadoRanking R(double p3, double ndcg, int sesiones = 2400)
            => new ResultadoRanking { Sesiones = sesiones, P3 = p3, Ndcg3 = ndcg };

        private static ExamenSugerencias Decidir(ResultadoRanking candidato, ResultadoRanking activo, int? dias = 30, DecisionPuerta reglas = null,
            bool hayActivo = true, DateTime? corteActivo = null, DateTime? corte = null, DateTime? ultima = null, OpcionesExamenSugerencias op = null,
            List<int> medidas = null)
            => PuertaExamenSugerencias.Decidir(reglas ?? GanaAReglas, candidato, hayActivo, "modelo_sugerencias_productos_20261212_0230.zip",
                corteActivo ?? (hayActivo ? CorteActivo : (DateTime?)null), corte ?? Corte, ultima ?? UltimaEntrenamiento,
                () => { medidas?.Add(1); return activo; }, 5000, dias, op ?? new OpcionesExamenSugerencias());

        [TestMethod]
        public void CondicionMinima_SiNoGanaAReglas_NuncaSePromueve_NiSeMideElActivo()
        {
            var medidas = new List<int>();
            ExamenSugerencias r = Decidir(R(0.2, 0.3), R(0.1, 0.1), reglas: new DecisionPuerta(false, "la P@3 no gana a reglas-1 por 2 puntos"), medidas: medidas);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, r.Estado);
            StringAssert.Contains(r.Motivo, "no gana a reglas-1");
            Assert.AreEqual(0, medidas.Count);
        }

        [TestMethod]
        public void SinModeloEnUso_ElPrimeroSoloTieneQueGanarAReglas()
        {
            ExamenSugerencias r = Decidir(R(0.2, 0.3), null, hayActivo: false);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, r.Estado);
            StringAssert.Contains(r.Motivo, "no hay modelo en uso");
            Assert.IsFalse(r.HuboExamen);
        }

        [TestMethod]
        public void SinCorteDelModeloEnUso_NoSePromueveACiegas()
        {
            ExamenSugerencias r = PuertaExamenSugerencias.Decidir(GanaAReglas, R(0.2, 0.3), true, "viejo.zip", null, Corte, UltimaEntrenamiento,
                () => R(0.1, 0.1), 5000, 30, new OpcionesExamenSugerencias());

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, r.Estado);
            StringAssert.Contains(r.Motivo, "a ciegas");
        }

        [TestMethod]
        public void SinExamen_ElModeloEnUsoYaVioLosMesesDelExamen()
        {
            // Ventana de febrero de 2027: validación 10-12/2026; el modelo en uso no vio nada desde 12/2026
            var medidas = new List<int>();
            ExamenSugerencias r = Decidir(R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2026, 10, 1), ultima: new DateTime(2026, 8, 1), medidas: medidas);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.SinExamen, r.Estado);
            StringAssert.Contains(r.Motivo, "ya vio los meses del examen");
            StringAssert.Contains(r.Motivo, "faltan 4 meses");
            Assert.AreEqual(0, medidas.Count, "sin examen no se carga el modelo en uso");
        }

        [TestMethod]
        public void SinExamen_ElCandidatoNoHaAprendidoNadaNuevo()
        {
            // Ventana de mayo de 2027: validación 01-03/2027 (no la vio el activo), pero el candidato aprende hasta 11/2026 (sí lo vio)
            ExamenSugerencias r = Decidir(R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2027, 1, 1), ultima: new DateTime(2026, 11, 1));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.SinExamen, r.Estado);
            StringAssert.Contains(r.Motivo, "solo ha aprendido 0 meses");
            StringAssert.Contains(r.Motivo, "faltan 1 mes ");
        }

        [TestMethod]
        public void Suficiencia_ElPrimerExamenDelActivoDel12DeDiciembre_EsEnJunio()
        {
            // Ventana del 12/06/27 (segundo sábado): Corte 02/2027 = 12/2026 + 2; el candidato aprende 12/2026
            ExamenSugerencias junio = Decidir(R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2027, 2, 1), ultima: new DateTime(2026, 12, 1));
            ExamenSugerencias mayo = Decidir(R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2027, 1, 1), ultima: new DateTime(2026, 11, 1));

            Assert.IsTrue(junio.HuboExamen);
            Assert.AreEqual(1, junio.MesesAprendizaje);
            Assert.AreEqual(EstadoEntrenamientoSugerencias.SinExamen, mayo.Estado);
        }

        [TestMethod]
        public void Suficiencia_SinMesesDeAprendizajeObligatorios_BastaConQueElExamenSeaNuevo()
        {
            ExamenSugerencias r = Decidir(R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2026, 12, 1), ultima: new DateTime(2026, 10, 1),
                op: new OpcionesExamenSugerencias { MinMesesAprendizaje = 0 });

            Assert.IsTrue(r.HuboExamen);
        }

        [TestMethod]
        public void SinExamen_PocasSesiones()
        {
            ExamenSugerencias r = Decidir(R(0.2, 0.3, sesiones: 800), R(0.1, 0.1));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.SinExamen, r.Estado);
            StringAssert.Contains(r.Motivo, "800 sesiones (5.000 positivos) desde el 01/03/2027 y hacen falta 1.000 sesiones");
        }

        [TestMethod]
        public void Gana_SubeLaP3YLaNdcgNoBajaMasDeLoTolerado()
        {
            ExamenSugerencias r = Decidir(R(0.160, 0.175), R(0.150, 0.180));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, r.Estado);
            Assert.AreEqual(Examen.TipoDecisionExamen.Gana, r.Tipo);
            StringAssert.Contains(r.Motivo, "sube la P@3 (P@3 +1,0 puntos) y la NDCG@3 no baja más de lo tolerado (NDCG@3 −0,005)");
            Assert.AreEqual("activo NDCG@3 0,180 · candidato 0,175; activo P@3 15,0 % · candidato 16,0 %; examen: 2.400 sesiones (5.000 positivos) desde el 01/03/2027",
                r.Comparacion);
        }

        [TestMethod]
        public void Empate_ConUnModeloEnUsoViejo_SeRefresca()
        {
            ExamenSugerencias r = Decidir(R(0.150, 0.181), R(0.150, 0.180), dias: 182);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, r.Estado);
            Assert.AreEqual(Examen.TipoDecisionExamen.EmpateRefresco, r.Tipo);
            StringAssert.Contains(r.Motivo, "dentro de la tolerancia de 0,5 puntos");
            StringAssert.Contains(r.Motivo, "182 días (más de 90)");
        }

        [TestMethod]
        public void Empate_ConUnModeloEnUsoReciente_SeQuedaElQueEsta()
        {
            ExamenSugerencias r = Decidir(R(0.148, 0.181), R(0.150, 0.180), dias: 60);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, r.Estado);
            Assert.AreEqual(Examen.TipoDecisionExamen.EmpateActivoReciente, r.Tipo);
        }

        [TestMethod]
        public void BajanLasDos_NuncaSePromueve_AunqueQuepanEnLasTolerancias()
        {
            ExamenSugerencias r = Decidir(R(0.149, 0.179), R(0.150, 0.180), dias: 365);

            Assert.AreEqual(Examen.TipoDecisionExamen.BajanLasDos, r.Tipo);
            Assert.IsFalse(r.Promover);
        }

        [TestMethod]
        public void BajaLaP3MasQueElEmpate_NoSePromueve()
        {
            ExamenSugerencias r = Decidir(R(0.140, 0.190), R(0.150, 0.180), dias: 365);

            Assert.AreEqual(Examen.TipoDecisionExamen.BajaAuc, r.Tipo);
            StringAssert.Contains(r.Motivo, "la P@3 del candidato baja 1,0 puntos, más que la tolerancia del empate (0,5 puntos");
        }

        [TestMethod]
        public void BajaLaNdcgMasDeLoTolerado_NoSePromueve()
        {
            ExamenSugerencias r = Decidir(R(0.170, 0.160), R(0.150, 0.180));

            Assert.AreEqual(Examen.TipoDecisionExamen.BajaPrecision, r.Tipo);
            StringAssert.Contains(r.Motivo, "la NDCG@3 del candidato baja 0,020 y solo se tolera 0,010");
        }

        [TestMethod]
        public void NoSePuedeMedirElModeloEnUso_NoSePromueveACiegas()
        {
            ExamenSugerencias r = PuertaExamenSugerencias.Decidir(GanaAReglas, R(0.2, 0.3), true, "a.zip", CorteActivo, Corte, UltimaEntrenamiento,
                () => throw new InvalidOperationException("columnas distintas"), 5000, 30, new OpcionesExamenSugerencias());

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, r.Estado);
            StringAssert.Contains(r.Motivo, "columnas distintas");
        }

        // ---------- Carlos 14/12/26: sin examen suficiente, decide la puerta anterior ----------

        private static readonly DecisionPuerta CumpleLaAnterior = new DecisionPuerta(true, "P@3 12,1 % (reglas-1) → 15,3 %, P@3 sin las features nuevas 14,9 %");
        private static readonly DecisionPuerta NoCumpleLaAnterior = new DecisionPuerta(false, "la P@3 es peor que la del modelo sin las features nuevas (16,0 %) por más de 0,5 puntos");

        private static ExamenSugerencias DecidirConAnterior(DecisionPuerta anterior, ResultadoRanking candidato, ResultadoRanking activo, DateTime? corte = null,
            DateTime? ultima = null, List<int> medidas = null, DecisionPuerta reglas = null, DateTime? corteActivo = null, bool sinCorte = false)
            => PuertaExamenSugerencias.Decidir(reglas ?? GanaAReglas, candidato, true, "modelo_sugerencias_productos_20261212_0230.zip",
                sinCorte ? (DateTime?)null : corteActivo ?? CorteActivo, corte ?? Corte, ultima ?? UltimaEntrenamiento,
                () => { medidas?.Add(1); return activo; }, 5000, 30, new OpcionesExamenSugerencias(), anterior);

        [TestMethod]
        public void SinExamenPorMeses_LaPuertaAnteriorLaCumple_SePromueveYLoDice()
        {
            var medidas = new List<int>();
            ExamenSugerencias r = DecidirConAnterior(CumpleLaAnterior, R(0.2, 0.3), R(0.1, 0.1), corte: new DateTime(2026, 10, 1), ultima: new DateTime(2026, 8, 1), medidas: medidas);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, r.Estado);
            Assert.IsTrue(r.Promover);
            Assert.IsTrue(r.PorPuertaAnterior);
            Assert.IsFalse(r.HuboExamen);
            Assert.AreEqual(ExamenSugerencias.PASO_PUERTA_ANTERIOR, r.Paso);
            Assert.AreEqual(ExamenSugerencias.TIPO_PUERTA_ANTERIOR, r.TipoDecision);
            StringAssert.StartsWith(r.Motivo, "se promueve por la puerta anterior, sin examen: todavía no hay examen suficiente");
            StringAssert.Contains(r.Motivo, "faltan 4 meses");
            StringAssert.Contains(r.Motivo, "que la cumple: P@3 12,1 %");
            StringAssert.Contains(r.MotivoSinExamen, "ya vio los meses del examen");
            Assert.AreEqual(0, medidas.Count, "sin examen no se carga el modelo en uso");
        }

        [TestMethod]
        public void SinExamenPorSesiones_LaPuertaAnteriorNoLaCumple_NoSePromueveYLoDice()
        {
            ExamenSugerencias r = DecidirConAnterior(NoCumpleLaAnterior, R(0.2, 0.3, sesiones: 800), R(0.1, 0.1));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, r.Estado);
            Assert.IsTrue(r.PorPuertaAnterior);
            StringAssert.StartsWith(r.Motivo, "no se promueve por la puerta anterior, sin examen");
            StringAssert.Contains(r.Motivo, "hacen falta 1.000 sesiones");
            StringAssert.Contains(r.Motivo, "que NO la cumple: la P@3 es peor que la del modelo sin las features nuevas");
        }

        [TestMethod]
        public void ConExamen_MandaElExamen_LaPuertaAnteriorNoCuenta()
        {
            ExamenSugerencias gana = DecidirConAnterior(NoCumpleLaAnterior, R(0.153, 0.18), R(0.140, 0.175));
            ExamenSugerencias bajanLasDos = DecidirConAnterior(CumpleLaAnterior, R(0.150, 0.18), R(0.155, 0.185));

            Assert.IsTrue(gana.HuboExamen);
            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, gana.Estado);
            Assert.IsFalse(gana.PorPuertaAnterior);
            Assert.AreEqual("Gana", gana.TipoDecision);
            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, bajanLasDos.Estado, "nunca si bajan las dos, aunque la anterior la cumpla");
            Assert.IsFalse(bajanLasDos.PorPuertaAnterior);
        }

        [TestMethod]
        public void LaPuertaAnteriorSoloCuentaSinExamen_NoSinCorteNiSinCondicionMinimaNiSinMedirElActivo()
        {
            ExamenSugerencias sinCorte = DecidirConAnterior(CumpleLaAnterior, R(0.2, 0.3), R(0.1, 0.1), sinCorte: true);
            ExamenSugerencias sinCondicion = DecidirConAnterior(CumpleLaAnterior, R(0.2, 0.3), R(0.1, 0.1), reglas: new DecisionPuerta(false, "no gana"),
                corte: new DateTime(2026, 10, 1), ultima: new DateTime(2026, 8, 1));
            ExamenSugerencias sinMedir = DecidirConAnterior(CumpleLaAnterior, R(0.2, 0.3), null);

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, sinCorte.Estado);
            Assert.IsFalse(sinCorte.PorPuertaAnterior);
            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, sinCondicion.Estado);
            Assert.IsFalse(sinCondicion.PorPuertaAnterior);
            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, sinMedir.Estado);
            StringAssert.Contains(sinMedir.Motivo, "a ciegas");
        }

        [TestMethod]
        public void PuertaAnterior_LaDeAntesDel14DeDiciembre()
        {
            ResultadoRanking modelo = R(0.153, 0.18);
            ResultadoRanking reglas = R(0.121, 0.15);
            var cumpleReglas = new DecisionPuerta(true, "gana a reglas-1");

            DecisionPuerta pasa = PuertaExamenSugerencias.PuertaAnterior(cumpleReglas, modelo, reglas, R(0.155, 0.17), 0.02);
            DecisionPuerta pierdeFrenteASinEstado = PuertaExamenSugerencias.PuertaAnterior(cumpleReglas, modelo, reglas, R(0.160, 0.17), 0.02);
            var sinHistorial = new DecisionPuerta(false, "sin el historial de estados del cliente");
            DecisionPuerta noCumpleReglas = PuertaExamenSugerencias.PuertaAnterior(sinHistorial, modelo, reglas, R(0.1, 0.1), 0.02);
            DecisionPuerta sinEstadoSinMedir = PuertaExamenSugerencias.PuertaAnterior(cumpleReglas, modelo, reglas, null, 0.02);

            Assert.IsTrue(pasa.Pasa, "pierde 0,2 puntos frente a «sin las features nuevas»: dentro del medio punto");
            Assert.IsFalse(pierdeFrenteASinEstado.Pasa);
            StringAssert.Contains(pierdeFrenteASinEstado.Motivo, "sin las features nuevas");
            Assert.AreSame(sinHistorial, noCumpleReglas, "la condición mínima con el historial de estados, tal cual");
            Assert.IsTrue(sinEstadoSinMedir.Pasa);
            Assert.IsFalse(PuertaExamenSugerencias.PuertaAnterior(cumpleReglas, null, reglas, null, 0.02).Pasa);
        }

        [TestMethod]
        public void CorteDe_UltimaInstantaneaMasDosMeses_OLaVentanaDeSuFecha()
        {
            Assert.AreEqual(new DateTime(2026, 12, 1), PuertaExamenSugerencias.CorteDe(new MetadatosModelo { UltimaInstantanea = new DateTime(2026, 10, 1) }));
            // Sin UltimaInstantanea: la ventana del día que se entrenó (12/12/26: última instantánea 10/2026 → corte 12/2026)
            Assert.AreEqual(new DateTime(2026, 12, 1), PuertaExamenSugerencias.CorteDe(new MetadatosModelo { DatosHasta = new DateTime(2026, 12, 12) }));
            Assert.IsNull(PuertaExamenSugerencias.CorteDe(new MetadatosModelo()));
            Assert.IsNull(PuertaExamenSugerencias.CorteDe(null));
        }

        [TestMethod]
        public void Opciones_PorDefectoYDelWebConfig()
        {
            OpcionesExamenSugerencias d = OpcionesExamenSugerencias.Leer(_ => null);
            Assert.AreEqual(1, d.MinMesesAprendizaje);
            Assert.AreEqual(1000, d.MinSesionesExamen);
            Assert.AreEqual(0.005, d.MaxBajadaP3);
            Assert.AreEqual(0.01, d.MaxBajadaNdcg);
            Assert.AreEqual(90, d.DiasRefresco);

            var valores = new Dictionary<string, string>
            {
                ["ModeloSugerencias:MinMesesAprendizaje"] = "2",
                ["ModeloSugerencias:MinSesionesExamen"] = "500",
                ["ModeloSugerencias:MaxBajadaP3"] = "0,01",
                ["ModeloSugerencias:MaxBajadaNdcg"] = "basura",
                ["ModeloSugerencias:DiasRefresco"] = "-3"
            };
            OpcionesExamenSugerencias c = OpcionesExamenSugerencias.Leer(k => valores.TryGetValue(k, out string v) ? v : null);
            Assert.AreEqual(2, c.MinMesesAprendizaje);
            Assert.AreEqual(500, c.MinSesionesExamen);
            Assert.AreEqual(0.01, c.MaxBajadaP3);
            Assert.AreEqual(0.01, c.MaxBajadaNdcg, "un valor que no se entiende, el de por defecto");
            Assert.AreEqual(90, c.DiasRefresco);
        }
    }
}
