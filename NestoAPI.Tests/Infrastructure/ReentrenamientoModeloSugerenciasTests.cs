using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModeloSugerenciasProductos.Datos;
using ModeloSugerenciasProductos.Entrenamiento;
using ModeloSugerenciasProductos.Evaluacion;
using ModeloSugerenciasProductos.Features;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.SugerenciasProductos;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// NestoAPI#671 (corte 2d): entrenamiento mensual del modelo de sugerencias de productos como job de Hangfire. El núcleo
    /// (instantáneas, métricas, puerta) se prueba en ModeloSugerenciasProductos.Tests; aquí, lo que añade la API: cuándo toca,
    /// la guarda horaria, qué se guarda y qué se avisa en cada caso, el endpoint y que se puede entrenar de verdad dentro de un
    /// proceso .NET Framework con la librería nativa de LightGBM.
    /// </summary>
    [TestClass]
    public class ReentrenamientoModeloSugerenciasTests
    {
        private string carpeta;
        private AlmacenModeloSugerencias almacen;
        private IEntrenadorModeloSugerencias entrenador;
        private IEvaluacionModeloSugerencias evaluacion;
        private IServicioNotificacionesPush notificaciones;
        private List<Exception> errores;
        private Dictionary<string, string> parametros;
        private int memoriaLiberada;
        private NestoAPI.Infraestructure.Modelos.IRegistroEntrenamientosModelos registro;
        private DateTime ahora;
        private static readonly DateTime SegundoSabado = new DateTime(2026, 11, 14, 2, 30, 0);

        [TestInitialize]
        public void Inicializar()
        {
            carpeta = Path.Combine(Path.GetTempPath(), "NestoAPI671d_" + Guid.NewGuid().ToString("N"));
            almacen = new AlmacenModeloSugerencias(carpeta);
            entrenador = A.Fake<IEntrenadorModeloSugerencias>();
            evaluacion = A.Fake<IEvaluacionModeloSugerencias>();
            notificaciones = A.Fake<IServicioNotificacionesPush>();
            errores = new List<Exception>();
            parametros = new Dictionary<string, string>();
            memoriaLiberada = 0;
            ahora = SegundoSabado;
            _ = A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._)).Returns(evaluacion);
            _ = A.CallTo(() => evaluacion.DatosSuficientes).Returns(true);
            _ = A.CallTo(() => evaluacion.Modelo).Returns(new ResultadoRanking { Modelo = "m", Sesiones = 2400, P3 = 0.153, R3 = 0.21, Ndcg3 = 0.18, AlMenos1 = 0.35 });
            // Carlos 14/12/26: la ventana del 14/11/26 (validación 07-09/2026, el candidato aprende hasta 05/2026) y el tamaño del examen
            _ = A.CallTo(() => evaluacion.CorteValidacion).Returns(new DateTime(2026, 7, 1));
            _ = A.CallTo(() => evaluacion.UltimaInstantaneaEntrenamiento).Returns(new DateTime(2026, 5, 1));
            _ = A.CallTo(() => evaluacion.PositivosValidacion).Returns(5000);
            _ = A.CallTo(() => evaluacion.FijarDecision(A<DecisionPuerta>._)).Invokes((DecisionPuerta d) => A.CallTo(() => evaluacion.Decision).Returns(d));
            registro = A.Fake<NestoAPI.Infraestructure.Modelos.IRegistroEntrenamientosModelos>();
            _ = A.CallTo(() => evaluacion.Reglas).Returns(new ResultadoRanking { Modelo = "reglas-1", P3 = 0.121, Ndcg3 = 0.15 });
            _ = A.CallTo(() => evaluacion.InformeMetricas()).Returns("INFORME");
            _ = A.CallTo(() => evaluacion.Readme(A<string>._, A<string>._)).ReturnsLazily((string r, string c) => "README " + Path.GetFileName(r));
            _ = A.CallTo(() => evaluacion.Metadatos(A<DateTime>._, A<string>._, A<string>._)).ReturnsLazily((DateTime f, string o, string r) =>
                new MetadatosModelo { Fecha = f, Origen = o, Fichero = Path.GetFileName(r), PasaPuerta = true });
            _ = A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).Invokes((string ruta) => File.WriteAllText(ruta, "zip"));
        }

        [TestCleanup]
        public void Limpiar()
        {
            try
            {
                if (Directory.Exists(carpeta))
                {
                    Directory.Delete(carpeta, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }

        private ReentrenamientoModeloSugerenciasJobsService Servicio(Action asegurarNativo = null, IEntrenadorModeloSugerencias otro = null)
            => new ReentrenamientoModeloSugerenciasJobsService(otro ?? entrenador, almacen, notificaciones, () => ahora,
                clave => parametros.TryGetValue(clave, out string v) ? v : null, asegurarNativo ?? (() => { }), errores.Add,
                () => memoriaLiberada++, registro);

        /// <summary>La condición mínima frente a reglas-1 (la del proceso al evaluar: Decision y DecisionReglas).</summary>
        private void Decide(bool pasa, string motivo = "P@3 12,1 % → 15,3 % (+3,2 puntos), NDCG@3 no peor")
        {
            _ = A.CallTo(() => evaluacion.Decision).Returns(new DecisionPuerta(pasa, motivo));
            _ = A.CallTo(() => evaluacion.DecisionReglas).Returns(new DecisionPuerta(pasa, motivo));
        }

        /// <summary>Un modelo en uso en la carpeta (zip + json con PasaPuerta) entrenado con instantáneas hasta <paramref name="ultimaInstantanea"/>.</summary>
        private void ModeloEnUso(DateTime ultimaInstantanea, DateTime fecha, string sufijo = "20261020_2330")
        {
            _ = Directory.CreateDirectory(carpeta);
            File.WriteAllText(Path.Combine(carpeta, $"modelo_sugerencias_productos_{sufijo}.zip"), "zip");
            File.WriteAllText(Path.Combine(carpeta, $"modelo_sugerencias_productos_{sufijo}.json"), JsonConvert.SerializeObject(new MetadatosModelo
            {
                PasaPuerta = true, P3 = 0.261, P3Reglas = 0.12, Corte = ultimaInstantanea.AddMonths(-2), UltimaInstantanea = ultimaInstantanea, Fecha = fecha
            }));
        }

        private NestoAPI.Infraestructure.Modelos.FilaEntrenamientoModelo FilaApuntada()
            => (NestoAPI.Infraestructure.Modelos.FilaEntrenamientoModelo)Fake.GetCalls(registro).Single().Arguments[0];

        private void ComprobarAviso(params string[] contiene)
            => A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Carlos", Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Titulo == ReentrenamientoModeloSugerenciasJobsService.TITULO_AVISO
                    && contiene.All(c => n.Cuerpo.Contains(c)) && n.Datos["tipo"] == NotificacionesController.TIPO_AVISO_NESTO)))
                .MustHaveHappenedOnceExactly();

        // Cuándo toca

        [TestMethod]
        public void TocaEntrenar_SoloElSegundoSabadoDelMesDeMadrugada()
        {
            Assert.AreEqual(DayOfWeek.Saturday, new DateTime(2026, 10, 10).DayOfWeek);
            Assert.IsTrue(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 10, 10, 2, 30, 0)), "día 10: segundo sábado");
            Assert.IsTrue(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 11, 14, 2, 30, 0)), "día 14: aún es el segundo");
            Assert.IsTrue(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 8, 8, 2, 30, 0)), "día 8: ya es el segundo");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 10, 3, 2, 30, 0)), "primer sábado: el de llamadas");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 11, 7, 2, 30, 0)), "día 7: aún es el primero");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 10, 17, 2, 30, 0)), "tercer sábado");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 10, 11, 2, 30, 0)), "domingo");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.TocaEntrenar(new DateTime(2026, 10, 10, 9, 0, 0)), "arrancado tarde");
        }

        [TestMethod]
        public void Cron_TodosLosSabadosALasDosYMediaEnLaColaDeEntrenamiento()
        {
            Assert.AreEqual("30 2 * * 6", ReentrenamientoModeloSugerenciasJobsService.CRON);
            Assert.AreEqual("entrenamiento", ReentrenamientoModeloSugerenciasJobsService.COLA);
            Assert.AreEqual("entrenar-modelo-sugerencias", ReentrenamientoModeloSugerenciasJobsService.ID_JOB);
            foreach (string metodo in new[] { nameof(ReentrenamientoModeloSugerenciasJobsService.EntrenarProgramado), nameof(ReentrenamientoModeloSugerenciasJobsService.ReentrenarManual) })
            {
                System.Reflection.MethodInfo info = typeof(ReentrenamientoModeloSugerenciasJobsService).GetMethod(metodo);
                // Por nombre: el proyecto de tests no referencia Hangfire.
                object reintentos = info.GetCustomAttributes(false).Single(a => a.GetType().Name == "AutomaticRetryAttribute");
                object cola = info.GetCustomAttributes(false).Single(a => a.GetType().Name == "QueueAttribute");
                Assert.AreEqual(0, reintentos.GetType().GetProperty("Attempts").GetValue(reintentos), metodo + ": sin reintentos");
                Assert.AreEqual("entrenamiento", cola.GetType().GetProperty("Queue").GetValue(cola), metodo);
            }
        }

        // Guarda horaria

        [TestMethod]
        public void EnHorario_DeLunesAViernesDeSieteANueve()
        {
            Assert.IsTrue(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 20, 7, 0, 0)), "martes 7:00");
            Assert.IsTrue(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 23, 20, 59, 0)), "viernes 20:59");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 20, 6, 59, 0)), "martes 6:59");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 20, 21, 0, 0)), "martes 21:00");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 24, 12, 0, 0)), "sábado");
            Assert.IsFalse(ReentrenamientoModeloSugerenciasJobsService.EnHorario(new DateTime(2026, 10, 25, 12, 0, 0)), "domingo");
        }

        [TestMethod]
        public void Ejecutar_EnHorarioSinForzar_NoEntrenaLoApuntaYAvisa()
        {
            ahora = new DateTime(2026, 10, 20, 10, 15, 0); // martes

            EstadoEntrenamientoSugerencias estado = Servicio().Ejecutar(forzar: false, "a mano (Carlos)");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.EnHorario, estado);
            A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._)).MustNotHaveHappened();
            ComprobarAviso("no se ha entrenado", "10:15", "forzar=true");
            Assert.IsFalse(Directory.Exists(carpeta), "no se escribe nada");
            Assert.AreEqual(0, errores.Count);
        }

        [TestMethod]
        public void Ejecutar_EnHorarioForzado_Entrena()
        {
            ahora = new DateTime(2026, 10, 20, 10, 15, 0);
            Decide(false);

            EstadoEntrenamientoSugerencias estado = Servicio().Ejecutar(forzar: true, "a mano (Carlos)");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, estado);
            A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void ProximaFranja_LaborableEsperaALasOnceYMedia()
        {
            Assert.AreEqual(new DateTime(2026, 10, 20, 23, 30, 0), ReentrenamientoModeloSugerenciasJobsService.ProximaFranja(new DateTime(2026, 10, 20, 10, 15, 0)), "martes en horario");
            Assert.AreEqual(new DateTime(2026, 10, 20, 23, 30, 0), ReentrenamientoModeloSugerenciasJobsService.ProximaFranja(new DateTime(2026, 10, 20, 6, 0, 0)), "martes 6:00: no daría tiempo");
            Assert.AreEqual(new DateTime(2026, 10, 20, 22, 0, 0), ReentrenamientoModeloSugerenciasJobsService.ProximaFranja(new DateTime(2026, 10, 20, 22, 0, 0)), "martes 22:00: ya");
            Assert.AreEqual(new DateTime(2026, 10, 20, 1, 0, 0), ReentrenamientoModeloSugerenciasJobsService.ProximaFranja(new DateTime(2026, 10, 20, 1, 0, 0)), "martes 1:00: ya");
            Assert.AreEqual(new DateTime(2026, 10, 24, 12, 0, 0), ReentrenamientoModeloSugerenciasJobsService.ProximaFranja(new DateTime(2026, 10, 24, 12, 0, 0)), "sábado: ya");
        }

        // Qué hace el job

        [TestMethod]
        public void Ejecutar_Pasaria_EntrenaConLasOpcionesPorDefectoGuardaTodoConFechaYAvisaSinActivar()
        {
            Decide(true);

            EstadoEntrenamientoSugerencias estado = Servicio().Ejecutar(forzar: false, "job mensual");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, estado);
            A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>.That.Matches(o => o.Meses == 36 && o.MuestraClientes == 0 && o.Instantaneas == 18),
                SegundoSabado.Date, A<Action<string>>._)).MustHaveHappenedOnceExactly();
            string sufijo = "20261114_0230";
            Assert.AreEqual("zip", File.ReadAllText(almacen.RutaModelo(sufijo)));
            string informe = File.ReadAllText(almacen.RutaInforme(sufijo));
            StringAssert.StartsWith(informe, "INFORME");
            StringAssert.Contains(informe, "**Promovido** — se promueve: no hay modelo en uso");
            StringAssert.Contains(informe, "- Modelo en uso: ninguno.");
            Assert.AreEqual("README modelo_sugerencias_productos_20261114_0230.zip", File.ReadAllText(almacen.RutaReadme(sufijo)));
            MetadatosModelo meta = JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatos(sufijo)));
            Assert.AreEqual("job mensual", meta.Origen);
            Assert.IsTrue(File.Exists(almacen.RutaLog(sufijo)));
            Assert.AreEqual(5, Directory.GetFiles(carpeta, "*", SearchOption.AllDirectories).Length, "zip, json, README, informe y log; nada más (nada «activo»)");
            ComprobarAviso("promovido", "no hay modelo en uso", "Las sugerencias ya lo usan", "P@3 15,3 %", "reglas-1 12,1 %", "NDCG@3 0,180", almacen.RutaInforme(sufijo));
            Assert.IsTrue(meta.PasaPuerta);
            Assert.AreEqual(0, errores.Count);
            Assert.AreEqual(1, memoriaLiberada);
        }

        [TestMethod]
        public void Ejecutar_ConUnModeloAnterior_ElInformeLoCompara()
        {
            Decide(true);
            _ = Directory.CreateDirectory(carpeta);
            File.WriteAllText(Path.Combine(carpeta, "modelo_sugerencias_productos_20261020_2330.zip"), "zip");
            File.WriteAllText(Path.Combine(carpeta, "modelo_sugerencias_productos_20261020_2330.json"),
                "{\"PasaPuerta\": true, \"P3\": 0.261, \"P3Reglas\": 0.12, \"Corte\": \"2026-06-01T00:00:00\", \"UltimaInstantanea\": \"2026-08-01T00:00:00\"}");
            _ = A.CallTo(() => evaluacion.SinEstado).Returns(new ResultadoRanking { Modelo = "sin estado", P3 = 0.149, Ndcg3 = 0.17 });

            // Carlos 14/12/26: el modelo en uso vio hasta 08/2026 (no vio nada desde 10/2026) y el examen empieza en 07/2026: sin examen,
            // decide la puerta anterior (gana a reglas-1 y 15,3 % frente a 14,9 % sin las features nuevas): se promueve
            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, Servicio().Ejecutar(false, "job mensual"));

            string informe = File.ReadAllText(almacen.RutaInforme("20261114_0230"));
            StringAssert.StartsWith(informe, "INFORME");
            StringAssert.Contains(informe, "## Examen contra el modelo en uso");
            StringAssert.Contains(informe, "## Frente al modelo anterior (NestoAPI#683)");
            StringAssert.Contains(informe, "| Anterior: `modelo_sugerencias_productos_20261020_2330.zip` | 1 | 06/2026 – 08/2026 | con | 26,1 % | 12,0 %",
                "El json de antes no dice la diversidad: se midió con ella");
            StringAssert.Contains(informe, "| Este sin el estado (features v1, misma partición) | 1 | esta | sin | 14,9 %");
            StringAssert.Contains(informe, "se midieron con la diversidad (este, sin ella, como Calcular)");
            StringAssert.Contains(informe, "**Promovido por la puerta anterior, sin examen** — se promueve por la puerta anterior, sin examen");
            StringAssert.Contains(informe, "Mientras no haya examen suficiente, decide la puerta anterior");
            ComprobarAviso("promovido", "por la puerta anterior, sin examen", "ya vio los meses del examen", "faltan 5 meses", "que la cumple",
                "Las sugerencias ya lo usan");
            A.CallTo(() => evaluacion.MedirModeloGuardado(A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => evaluacion.FijarDecision(A<DecisionPuerta>.That.Matches(d => d.Pasa && d.Motivo.Contains("por la puerta anterior, sin examen"))))
                .MustHaveHappenedOnceExactly();
            MetadatosModelo meta = JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatos("20261114_0230")));
            Assert.IsTrue(File.Exists(almacen.RutaModelo("20261114_0230")), "se guarda para poder mirarlo");
            var fila = FilaApuntada();
            Assert.AreEqual(NestoAPI.Infraestructure.Modelos.ResultadosEntrenamiento.PROMOVIDO, fila.Resultado);
            Assert.IsTrue(fila.ModeloActivo);
            StringAssert.StartsWith(fila.Motivo, "se promueve por la puerta anterior, sin examen");
            StringAssert.Contains(fila.Detalle, "\"TipoDecision\":\"PuertaAnteriorSinExamen\"");
            StringAssert.Contains(fila.Detalle, "\"PorPuertaAnterior\":true");
            StringAssert.Contains(fila.Detalle, "\"Paso\":\"puerta anterior, sin examen\"");
            Assert.AreEqual(new DateTime(2026, 10, 1), fila.CorteActivo);
            Assert.AreEqual(new DateTime(2026, 7, 1), fila.CorteExamen);
            Assert.IsNull(fila.ValorActivo);
        }

        [TestMethod]
        public void Ejecutar_ConExamen_GanaElCandidato_SePromueveYLoDiceConLosDos()
        {
            Decide(true);
            ModeloEnUso(new DateTime(2026, 1, 1), new DateTime(2026, 3, 14)); // no vio nada desde 03/2026
            _ = A.CallTo(() => evaluacion.MedirModeloGuardado(A<string>._, A<string>._))
                .Returns(new ResultadoRanking { Modelo = "en uso", Sesiones = 2400, P3 = 0.140, Ndcg3 = 0.175 });

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, Servicio().Ejecutar(false, "job mensual"));

            A.CallTo(() => evaluacion.MedirModeloGuardado(Path.Combine(carpeta, "modelo_sugerencias_productos_20261020_2330.zip"), A<string>._))
                .MustHaveHappenedOnceExactly();
            ComprobarAviso("promovido", "GANA", "activo P@3 14,0 % · candidato 15,3 %", "activo NDCG@3 0,175 · candidato 0,180",
                "examen: 2.400 sesiones (5.000 positivos) desde el 01/07/2026");
            A.CallTo(() => evaluacion.FijarDecision(A<DecisionPuerta>.That.Matches(d => d.Pasa && d.Motivo.Contains("GANA")))).MustHaveHappenedOnceExactly();
            MetadatosModelo meta = JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatos("20261114_0230")));
            Assert.IsTrue(meta.PasaPuerta);
            var fila = FilaApuntada();
            Assert.AreEqual(NestoAPI.Infraestructure.Modelos.ResultadosEntrenamiento.PROMOVIDO, fila.Resultado);
            Assert.AreEqual(0.14, fila.ValorActivo);
            Assert.AreEqual(0.153, fila.ValorCandidato);
            Assert.AreEqual(0.175, fila.ValorActivo2);
            Assert.AreEqual(0.18, fila.ValorCandidato2);
            Assert.AreEqual(2400, fila.EjemplosExamen);
            Assert.AreEqual(5000, fila.PositivosExamen);
            Assert.AreEqual(new DateTime(2026, 3, 1), fila.CorteActivo);
            StringAssert.Contains(fila.Detalle, "\"TipoDecision\":\"Gana\"");
            StringAssert.Contains(fila.Detalle, "\"MesesAprendizaje\":3");
        }

        [TestMethod]
        public void Ejecutar_ConExamen_BajanLasDos_NoSePromueveYElJsonLoDice()
        {
            Decide(true);
            ModeloEnUso(new DateTime(2026, 1, 1), new DateTime(2026, 3, 14));
            _ = A.CallTo(() => evaluacion.MedirModeloGuardado(A<string>._, A<string>._))
                .Returns(new ResultadoRanking { Modelo = "en uso", Sesiones = 2400, P3 = 0.155, Ndcg3 = 0.185 });

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, Servicio().Ejecutar(false, "job mensual"));

            ComprobarAviso("no promovido", "baja en las dos métricas", "Las sugerencias siguen con el que estaba");
            A.CallTo(() => evaluacion.FijarDecision(A<DecisionPuerta>.That.Matches(d => !d.Pasa))).MustHaveHappenedOnceExactly();
            Assert.AreEqual(NestoAPI.Infraestructure.Modelos.ResultadosEntrenamiento.NO_PROMOVIDO, FilaApuntada().Resultado);
        }

        [TestMethod]
        public void Ejecutar_ConExamen_NoSePuedeMedirElModeloEnUso_NoSePromueveACiegas()
        {
            Decide(true);
            ModeloEnUso(new DateTime(2026, 1, 1), new DateTime(2026, 3, 14));
            _ = A.CallTo(() => evaluacion.MedirModeloGuardado(A<string>._, A<string>._)).Throws(new InvalidDataException("zip roto"));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, Servicio().Ejecutar(false, "job mensual"));

            ComprobarAviso("no promovido", "no se ha podido medir", "zip roto", "a ciegas");
            Assert.AreEqual(0, errores.Count, "no es un error del entrenamiento");
        }

        [TestMethod]
        public void Ejecutar_SinExamenPorSesiones_UmbralDelWebConfig_DecideLaPuertaAnterior()
        {
            Decide(true);
            ModeloEnUso(new DateTime(2026, 1, 1), new DateTime(2026, 3, 14));
            parametros[OpcionesExamenSugerencias.CLAVE_MIN_SESIONES_EXAMEN] = "3000";

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, Servicio().Ejecutar(false, "job mensual"));

            ComprobarAviso("promovido", "por la puerta anterior, sin examen", "2.400 sesiones (5.000 positivos)", "hacen falta 3.000 sesiones");
            A.CallTo(() => evaluacion.MedirModeloGuardado(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Ejecutar_SinExamen_LaPuertaAnteriorNoLaCumple_NoSePromueveYLoDiceEnTodasPartes()
        {
            Decide(true);
            ModeloEnUso(new DateTime(2026, 1, 1), new DateTime(2026, 3, 14));
            parametros[OpcionesExamenSugerencias.CLAVE_MIN_SESIONES_EXAMEN] = "3000";
            // Pierde 1 punto de P@3 frente al mismo modelo sin las features nuevas: la puerta de antes no lo dejaba pasar
            _ = A.CallTo(() => evaluacion.SinEstado).Returns(new ResultadoRanking { Modelo = "sin estado", P3 = 0.163, Ndcg3 = 0.17 });

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, Servicio().Ejecutar(false, "job mensual"));

            ComprobarAviso("no promovido", "no se promueve por la puerta anterior, sin examen", "que NO la cumple", "sin las features nuevas",
                "Las sugerencias siguen con el que estaba");
            A.CallTo(() => evaluacion.FijarDecision(A<DecisionPuerta>.That.Matches(d => !d.Pasa && d.Motivo.Contains("por la puerta anterior, sin examen"))))
                .MustHaveHappenedOnceExactly();
            string informe = File.ReadAllText(almacen.RutaInforme("20261114_0230"));
            StringAssert.Contains(informe, "**No promovido por la puerta anterior, sin examen**");
            var fila = FilaApuntada();
            Assert.AreEqual(NestoAPI.Infraestructure.Modelos.ResultadosEntrenamiento.NO_PROMOVIDO, fila.Resultado);
            StringAssert.Contains(fila.Detalle, "\"TipoDecision\":\"PuertaAnteriorSinExamen\"");
            StringAssert.Contains(fila.Detalle, "hacen falta 3.000 sesiones");
        }

        [TestMethod]
        public void Ejecutar_NoPasaria_GuardaIgualYLoDice()
        {
            Decide(false, "P@3 12,1 % → 12,5 % (+0,4 puntos; hacen falta 2)");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.NoPasaria, Servicio().Ejecutar(false, "job mensual"));

            Assert.IsTrue(File.Exists(almacen.RutaModelo("20261114_0230")), "se guarda para poder mirarlo");
            ComprobarAviso("no promovido", "no gana a reglas-1", "hacen falta 2");
        }

        [TestMethod]
        public void Ejecutar_DatosInsuficientes_SoloInformeYAviso()
        {
            _ = A.CallTo(() => evaluacion.DatosSuficientes).Returns(false);
            Decide(false, "no hay datos suficientes para entrenar y validar");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.DatosInsuficientes, Servicio().Ejecutar(false, "job mensual"));

            A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).MustNotHaveHappened();
            Assert.IsTrue(File.Exists(almacen.RutaInforme("20261114_0230")));
            ComprobarAviso("no hay datos suficientes");
        }

        [TestMethod]
        public void Ejecutar_FallaElEntrenamiento_VaAElmahAvisaYNoLanza()
        {
            _ = A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._))
                .Throws(new TimeoutException("Tiempo de espera agotado"));

            EstadoEntrenamientoSugerencias estado = Servicio().Ejecutar(false, "job mensual");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Error, estado);
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "Tiempo de espera agotado");
            ComprobarAviso("error", "Tiempo de espera agotado", "ELMAH");
            StringAssert.Contains(File.ReadAllText(almacen.RutaLog("20261114_0230")), "TimeoutException");
            Assert.AreEqual(1, memoriaLiberada, "la memoria se libera también si falla");
        }

        [TestMethod]
        public void Ejecutar_SinLibreriaNativa_ErrorSinLeerLaBd()
        {
            EstadoEntrenamientoSugerencias estado = Servicio(() => throw new FileNotFoundException("no está lib_lightgbm.dll")).Ejecutar(false, "job mensual");

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Error, estado);
            A.CallTo(() => entrenador.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._)).MustNotHaveHappened();
            ComprobarAviso("lib_lightgbm.dll");
        }

        [TestMethod]
        public void Ejecutar_FallaElAviso_VaAElmahYElResultadoNoCambia()
        {
            Decide(true);
            _ = A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._))
                .Throws(new Exception("SignalR caído"));

            Assert.AreEqual(EstadoEntrenamientoSugerencias.Pasaria, Servicio().Ejecutar(false, "job mensual"));
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "promovido");
        }

        [TestMethod]
        public void Destinatarios_YCarpeta_DelWebConfigOPorDefecto()
        {
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos" }, Servicio().Destinatarios());
            parametros[ReentrenamientoModeloSugerenciasJobsService.CLAVE_USUARIOS_AVISO] = "Carlos; NUEVAVISION\\Laura";
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos", "NUEVAVISION\\Laura" }, Servicio().Destinatarios());

            Assert.AreEqual(@"C:\NestoAPI\ModelosIA\Sugerencias", AlmacenModeloSugerencias.CarpetaConfigurada(_ => null));
            Assert.AreEqual(@"D:\Modelos", AlmacenModeloSugerencias.CarpetaConfigurada(c => c == "ModeloSugerencias:Carpeta" ? @" D:\Modelos " : null));
        }

        // Endpoint

        private List<(bool forzar, string usuario, DateTime cuando)> programados;

        private SugerenciasProductosController Controller(DateTime ahoraController, string grupo = "NUEVAVISION\\Dirección", Func<bool, string, DateTime, string> programar = null)
        {
            programados = new List<(bool, string, DateTime)>();
            var controller = new SugerenciasProductosController(null, programar ?? ((f, u, c) =>
            {
                programados.Add((f, u, c));
                return "77";
            }), () => ahoraController)
            {
                Request = new System.Net.Http.HttpRequestMessage(),
                Configuration = new HttpConfiguration()
            };
            if (grupo != null)
            {
                controller.User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), new[] { grupo });
            }
            return controller;
        }

        private static HttpStatusCode Codigo(IHttpActionResult resultado) => resultado.ExecuteAsync(default).Result.StatusCode;

        [TestMethod]
        public void ReentrenarModelo_SinSerDireccionNiInformatica_Forbidden()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0), "NUEVAVISION\\Vendedores");

            IHttpActionResult resultado = controller.PostReentrenarModelo();

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
            Assert.AreEqual(0, programados.Count);
        }

        [TestMethod]
        public void ReentrenarModelo_SinUsuario_Forbidden()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0), grupo: null);

            Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(controller.PostReentrenarModelo()));
            Assert.AreEqual(0, programados.Count);
        }

        [TestMethod]
        public void ReentrenarModelo_CuandoEnHorario_400ConElMotivo()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0));

            IHttpActionResult resultado = controller.PostReentrenarModelo(new DateTime(2026, 10, 21, 12, 0, 0));

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            StringAssert.Contains(((BadRequestErrorMessageResult)resultado).Message, "de lunes a viernes de 7:00 a 21:00");
            Assert.AreEqual(0, programados.Count);
        }

        [TestMethod]
        public void ReentrenarModelo_CuandoEnElPasado_400()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 22, 0, 0));

            Assert.IsInstanceOfType(controller.PostReentrenarModelo(new DateTime(2026, 10, 19, 23, 0, 0)), typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(0, programados.Count);
        }

        [TestMethod]
        public void ReentrenarModelo_SinCuandoEnHorario_SeProgramaParaLasOnceYMediaY202()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0), "NUEVAVISION\\Informatica");

            IHttpActionResult resultado = controller.PostReentrenarModelo();

            Assert.AreEqual(HttpStatusCode.Accepted, Codigo(resultado));
            Assert.AreEqual(1, programados.Count);
            Assert.AreEqual((false, "NUEVAVISION\\Carlos", new DateTime(2026, 10, 20, 23, 30, 0)), programados[0]);
            string cuerpo = resultado.ExecuteAsync(default).Result.Content.ReadAsStringAsync().Result;
            StringAssert.Contains(cuerpo, "\"JobId\":\"77\"");
            StringAssert.Contains(cuerpo, "2026-10-20T23:30:00");
        }

        [TestMethod]
        public void ReentrenarModelo_ConCuandoFueraDeHorario_SeProgramaAEsaHora()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0));

            Assert.AreEqual(HttpStatusCode.Accepted, Codigo(controller.PostReentrenarModelo(new DateTime(2026, 10, 24, 3, 0, 0))));
            Assert.AreEqual((false, "NUEVAVISION\\Carlos", new DateTime(2026, 10, 24, 3, 0, 0)), programados[0]);
        }

        [TestMethod]
        public void ReentrenarModelo_SinCuandoFueraDeHorario_Ya()
        {
            DateTime sabado = new DateTime(2026, 10, 24, 12, 0, 0);
            SugerenciasProductosController controller = Controller(sabado);

            Assert.AreEqual(HttpStatusCode.Accepted, Codigo(controller.PostReentrenarModelo()));
            Assert.AreEqual(sabado, programados[0].cuando);
        }

        [TestMethod]
        public void ReentrenarModelo_Forzar_YaYConElJobForzado()
        {
            DateTime martes = new DateTime(2026, 10, 20, 10, 0, 0);
            SugerenciasProductosController controller = Controller(martes);

            Assert.AreEqual(HttpStatusCode.Accepted, Codigo(controller.PostReentrenarModelo(forzar: true)));
            Assert.AreEqual((true, "NUEVAVISION\\Carlos", martes), programados[0]);
        }

        [TestMethod]
        public void ReentrenarModelo_SinHangfire_503()
        {
            SugerenciasProductosController controller = Controller(new DateTime(2026, 10, 20, 10, 0, 0),
                programar: (f, u, c) => throw new InvalidOperationException("JobStorage.Current property value has not been initialized"));

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Codigo(controller.PostReentrenarModelo()));
        }

        // Entrenar de verdad en .NET Framework

        [TestMethod]
        public void EntrenarEnNet48_ConLightGbmNativo_ElJobGuardaUnZipQueSeCarga()
        {
            if (!Environment.Is64BitProcess)
            {
                Assert.Inconclusive("LightGBM solo funciona en 64 bits y el proceso de los tests es de 32");
            }
            string cargada = CargadorLightGbmNativo.Asegurar();
            StringAssert.EndsWith(cargada, "lib_lightgbm.dll");

            var real = A.Fake<IEntrenadorModeloSugerencias>();
            IEvaluacionModeloSugerencias evaluada = null;
            _ = A.CallTo(() => real.Evaluar(A<OpcionesEntrenamiento>._, A<DateTime>._, A<Action<string>>._))
                .ReturnsLazily((OpcionesEntrenamiento op, DateTime hoy, Action<string> log) =>
                {
                    // Las opciones son las de producción; aquí, más ligeras para que el test tarde segundos.
                    Assert.AreEqual(36, op.Meses);
                    var ligeras = new OpcionesEntrenamiento { Iteraciones = 40, MinimoEjemplosPorHoja = 10, EvaluarLambdaRank = false };
                    VentanaEntrenamiento v = VentanaEntrenamiento.Calcular(hoy, ligeras);
                    evaluada = new EntrenadorModeloSugerencias.Evaluacion(ProcesoEntrenamiento.Evaluar(DatosSinteticos(v.DatosDesde, v.DatosHasta), ligeras, hoy, log));
                    return evaluada;
                });

            EstadoEntrenamientoSugerencias estado = Servicio(asegurarNativo: () => CargadorLightGbmNativo.Asegurar(), otro: real).Ejecutar(false, "test");

            Assert.IsTrue(estado == EstadoEntrenamientoSugerencias.Pasaria || estado == EstadoEntrenamientoSugerencias.NoPasaria,
                $"{estado}: {string.Join(" | ", errores.Select(e => e.ToString()))}");
            string sufijo = "20261114_0230";
            string zip = almacen.RutaModelo(sufijo);
            Assert.IsTrue(File.Exists(zip));
            // EntrenarFinalYGuardar ya lo ha cargado y puntuado (ida y vuelta) con ModeloSugerenciaEntrada; si no, habría lanzado.
            Assert.IsTrue(new FileInfo(zip).Length > 1000, "el zip tiene un modelo de verdad");
            MetadatosModelo meta = JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatos(sufijo)));
            Assert.AreEqual(Path.GetFileName(zip), meta.Fichero);
            Assert.IsTrue(meta.P3.HasValue);
            StringAssert.Contains(File.ReadAllText(almacen.RutaInforme(sufijo)), "| reglas-1 |");
            StringAssert.Contains(File.ReadAllText(almacen.RutaReadme(sufijo)), "entrenar-modelo-sugerencias");

            // Carlos 14/12/26: el examen carga un zip guardado y lo mide en la misma validación (aquí, el que se acaba de guardar)
            ResultadoRanking medido = evaluada.MedirModeloGuardado(zip, "Modelo en uso (prueba)");
            Assert.IsTrue(medido.Sesiones > 0 && !double.IsNaN(medido.P3) && !double.IsNaN(medido.Ndcg3), $"{medido.Sesiones} sesiones, P@3 {medido.P3}");
            Assert.AreEqual(evaluada.Modelo.Sesiones, medido.Sesiones, "las mismas sesiones que el candidato");
        }

        /// <summary>
        /// Lo mismo que DatosSinteticos de la consola: 60 clientes de 4 tipos que compran sobre todo su subgrupo, con pares.
        /// NestoAPI#683: con estados (C000, C010… distribuidores desde la mitad del periodo; antes, «0») y su historial.
        /// </summary>
        internal static DatosCrudos DatosSinteticos(DateTime desde, DateTime hasta, int clientes = 60, int productos = 48)
        {
            var datos = new DatosCrudos { HistorialEstados = true };
            DateTime mitad = desde.AddDays((hasta - desde).TotalDays / 2);
            for (int c = 0; c < clientes; c++)
            {
                string cliente = $"C{c:000}";
                datos.EstadosClientes[cliente] = c % 10 == 0 ? (short)6 : c % 10 == 1 ? (short)67 : c % 3 == 0 ? (short)9 : (short)0;
                if (c % 10 == 0)
                {
                    datos.CambiosEstado.Add(new CambioEstadoCliente { Cliente = cliente, Fecha = mitad, EstadoAnterior = 0, EstadoNuevo = 6 });
                }
            }
            for (int i = 0; i < productos; i++)
            {
                string p = $"P{i:00}";
                datos.Fichas[p] = new FichaProducto { Producto = p, Nombre = "Producto " + i, Grupo = "COS", SubGrupo = $"S{i % 4}", Familia = $"F{i % 6}" };
            }
            var azar = new Random(671);
            for (int c = 0; c < clientes; c++)
            {
                string cliente = $"C{c:000}";
                List<int> favoritos = Enumerable.Range(0, productos).Where(i => i % 4 == c % 4).ToList();
                int ritmo = 15 + (c % 5) * 7;
                DateTime dia = desde.AddDays(azar.Next(ritmo));
                while (dia < hasta)
                {
                    var cesta = new HashSet<string>();
                    int n = 2 + azar.Next(4);
                    for (int k = 0; k < n; k++)
                    {
                        int i = azar.NextDouble() < 0.8 ? favoritos[azar.Next(favoritos.Count)] : azar.Next(productos);
                        _ = cesta.Add($"P{i:00}");
                        if (i + 4 < productos && azar.NextDouble() < 0.6)
                        {
                            _ = cesta.Add($"P{i + 4:00}");
                        }
                    }
                    foreach (string p in cesta.OrderBy(x => x, StringComparer.Ordinal))
                    {
                        datos.Compras.Add(new Compra { Cliente = cliente, Producto = p, Dia = dia, BaseImponible = 10 + azar.Next(90), Cantidad = 1 + azar.Next(3) });
                    }
                    dia = dia.AddDays(Math.Max(1, ritmo + azar.Next(-5, 6)));
                }
            }
            return datos;
        }
    }
}
