using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModeloLlamadaPedido.Datos;
using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Reentrenamiento;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Modelos;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModeloContactoEntrada = ModeloLlamadaPedido.Features.ModeloContactoEntrada;

namespace NestoAPI.Tests.Infrastructure.Rapports
{
    /// <summary>
    /// NestoAPI#619: reentrenamiento mensual del modelo de llamadas como job de Hangfire. La puerta de calidad (función pura)
    /// se prueba en ModeloLlamadaPedido.Tests\PuertaCalidadTests.cs, junto al núcleo; aquí, lo que añade la API: cuándo toca,
    /// la promoción atómica con el anterior guardado, qué se hace y qué se avisa en cada caso, y que se puede entrenar de verdad
    /// dentro de un proceso .NET Framework con la librería nativa de LightGBM.
    /// </summary>
    [TestClass]
    public class ReentrenamientoModeloLlamadasTests
    {
        private string carpeta;
        private string rutaDeploy;
        private AlmacenModeloLlamadas almacen;
        private IEntrenadorModeloLlamadas entrenador;
        private IEvaluacionModeloLlamadas evaluacion;
        private IServicioNotificacionesPush notificaciones;
        private List<Exception> errores;
        private Dictionary<string, string> parametros;
        private List<FilaEntrenamientoModelo> registradas;
        private IRegistroEntrenamientosModelos registro;
        private static readonly DateTime Ahora = new DateTime(2026, 11, 7, 2, 30, 0); // primer sábado de noviembre

        [TestInitialize]
        public void Inicializar()
        {
            carpeta = Path.Combine(Path.GetTempPath(), "NestoAPI619_" + Guid.NewGuid().ToString("N"));
            string deploy = Path.Combine(Path.GetTempPath(), "NestoAPI619_deploy_" + Guid.NewGuid().ToString("N"));
            _ = Directory.CreateDirectory(deploy);
            rutaDeploy = Path.Combine(deploy, "modelo_llamadas.zip");
            File.WriteAllText(rutaDeploy, "deploy");
            almacen = new AlmacenModeloLlamadas(carpeta, rutaDeploy);
            entrenador = A.Fake<IEntrenadorModeloLlamadas>();
            evaluacion = A.Fake<IEvaluacionModeloLlamadas>();
            notificaciones = A.Fake<IServicioNotificacionesPush>();
            errores = new List<Exception>();
            parametros = new Dictionary<string, string>();
            registradas = new List<FilaEntrenamientoModelo>();
            registro = A.Fake<IRegistroEntrenamientosModelos>();
            _ = A.CallTo(() => registro.Apuntar(A<FilaEntrenamientoModelo>._)).Invokes((FilaEntrenamientoModelo f) => registradas.Add(f)).Returns(true);
            _ = A.CallTo(() => evaluacion.DatosSuficientes).Returns(true);
            _ = A.CallTo(() => evaluacion.Contactos).Returns(250000);
            _ = A.CallTo(() => evaluacion.Examen).Returns(new ResultadoExamen { K = 20, Decision = new DecisionExamen(TipoDecisionExamen.Gana, "gana") });
            _ = A.CallTo(() => entrenador.Evaluar(A<OpcionesReentrenamiento>._, A<DateTime>._)).Returns(evaluacion);
            // NestoAPI#618: tras el general se entrena el de subgrupo; aquí no pasa (sus casos, en ModeloSubgrupoTests).
            IEvaluacionModeloLlamadas subgrupo = A.Fake<IEvaluacionModeloLlamadas>();
            _ = A.CallTo(() => subgrupo.Decision).Returns(new DecisionPuerta(false, "subgrupo sin datos"));
            _ = A.CallTo(() => entrenador.EvaluarSubgrupo(A<OpcionesReentrenamiento>._, A<DateTime>._)).Returns(subgrupo);
            _ = A.CallTo(() => evaluacion.Comparacion).Returns("P@20 60,0 % → 62,0 %, AUC 0,740 → 0,750");
            _ = A.CallTo(() => evaluacion.Readme(A<string>._, A<string>._)).ReturnsLazily((string r, string res) => $"README {res}");
            _ = A.CallTo(() => evaluacion.Metadatos(A<DateTime>._, A<string>._)).ReturnsLazily((DateTime f, string o) =>
                new MetadatosModelo { Fecha = f, ContactosHasta = new DateTime(2026, 10, 30), Origen = o, Motivo = "pasa" });
            _ = A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).Invokes((string ruta) => File.WriteAllText(ruta, "nuevo"));
        }

        [TestCleanup]
        public void Limpiar()
        {
            foreach (string c in new[] { carpeta, Path.GetDirectoryName(rutaDeploy) })
            {
                try
                {
                    if (Directory.Exists(c))
                    {
                        Directory.Delete(c, recursive: true);
                    }
                }
                catch (IOException)
                {
                }
            }
        }

        private ReentrenamientoModeloLlamadasJobsService Servicio(Action asegurarNativo = null)
            => new ReentrenamientoModeloLlamadasJobsService(entrenador, almacen, notificaciones, () => Ahora,
                clave => parametros.TryGetValue(clave, out string v) ? v : null, asegurarNativo ?? (() => { }), errores.Add, registro: registro);

        private void Decide(bool promover, string motivo = "P@20 60,0 % → 62,0 %, AUC 0,740 → 0,750")
            => A.CallTo(() => evaluacion.Decision).Returns(new DecisionPuerta(promover, motivo));

        private void ComprobarAviso(string contiene)
            => A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Carlos", Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Titulo == ReentrenamientoModeloLlamadasJobsService.TITULO_AVISO
                    && n.Cuerpo.Contains(contiene) && n.Datos["tipo"] == NotificacionesController.TIPO_AVISO_NESTO)))
                .MustHaveHappenedOnceExactly();

        // Cuándo toca

        [TestMethod]
        public void TocaReentrenar_TodosLosSabadosDeMadrugada()
        {
            // Carlos, 10/11/26: cada semana (era solo el primer sábado del mes), para que el modelo mejore de continuo
            Assert.AreEqual(DayOfWeek.Saturday, new DateTime(2026, 10, 3).DayOfWeek);
            Assert.IsTrue(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 3, 2, 30, 0)));
            Assert.IsTrue(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 11, 7, 2, 30, 0)));
            Assert.IsTrue(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 10, 2, 30, 0)), "segundo sábado");
            Assert.IsTrue(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 31, 2, 30, 0)), "último sábado");
            Assert.IsFalse(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 4, 2, 30, 0)), "domingo: precios medios");
            Assert.IsFalse(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 2, 2, 30, 0)), "viernes");
            Assert.IsFalse(ReentrenamientoModeloLlamadasJobsService.TocaReentrenar(new DateTime(2026, 10, 3, 9, 0, 0)), "arrancado tarde: sería en horario");
        }

        [TestMethod]
        public void Cron_TodosLosSabadosALasDosYMedia()
        {
            Assert.AreEqual("30 2 * * 6", ReentrenamientoModeloLlamadasJobsService.CRON);
            Assert.AreEqual("entrenamiento", ReentrenamientoModeloLlamadasJobsService.COLA);
        }

        // Promoción atómica

        [TestMethod]
        public void Promover_PrimeraVez_ElDelDeployQuedaComoAnterior()
        {
            Assert.AreEqual(rutaDeploy, almacen.RutaModeloActivo, "sin modelo en la carpeta, manda el del deploy");
            string temporal = almacen.NuevaRutaTemporal();
            File.WriteAllText(temporal, "nuevo");

            almacen.Promover(temporal, new MetadatosModelo { ContactosHasta = new DateTime(2026, 10, 30) }, "readme");

            Assert.AreEqual(almacen.RutaModelo, almacen.RutaModeloActivo);
            Assert.AreEqual("nuevo", File.ReadAllText(almacen.RutaModelo));
            Assert.AreEqual("deploy", File.ReadAllText(almacen.RutaAnterior));
            Assert.AreEqual("deploy", File.ReadAllText(rutaDeploy), "el del deploy no se toca");
            Assert.IsFalse(File.Exists(temporal));
            Assert.AreEqual("readme", File.ReadAllText(almacen.RutaReadme));
            Assert.AreEqual(new DateTime(2026, 10, 30), JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatos)).ContactosHasta);
            Assert.AreEqual(0, Directory.GetFiles(carpeta, "*.tmp").Length, "no quedan temporales");
        }

        [TestMethod]
        public void Promover_ConModeloPrevio_LoCambiaYGuardaElAnteriorConSusMetadatos()
        {
            string t1 = almacen.NuevaRutaTemporal();
            File.WriteAllText(t1, "octubre");
            almacen.Promover(t1, new MetadatosModelo { ContactosHasta = new DateTime(2026, 9, 26) }, "r1");
            File.WriteAllText(almacen.RutaAnterior, "viejo que se pisa");
            DateTime antes = File.GetLastWriteTimeUtc(almacen.RutaModelo);
            System.Threading.Thread.Sleep(20);

            string t2 = almacen.NuevaRutaTemporal();
            File.WriteAllText(t2, "noviembre");
            almacen.Promover(t2, new MetadatosModelo { ContactosHasta = new DateTime(2026, 10, 30) }, "r2");

            Assert.AreEqual("noviembre", File.ReadAllText(almacen.RutaModelo));
            Assert.AreEqual("octubre", File.ReadAllText(almacen.RutaAnterior));
            Assert.IsTrue(File.GetLastWriteTimeUtc(almacen.RutaModelo) > antes, "la API recarga por la fecha del fichero");
            Assert.AreEqual(new DateTime(2026, 10, 30), almacen.LeerMetadatos().ContactosHasta);
            Assert.AreEqual(new DateTime(2026, 9, 26), JsonConvert.DeserializeObject<MetadatosModelo>(File.ReadAllText(almacen.RutaMetadatosAnterior)).ContactosHasta);
            Assert.AreEqual("r2", File.ReadAllText(almacen.RutaReadme));
            Assert.AreEqual(0, Directory.GetFiles(carpeta, "*.tmp").Length);
        }

        [TestMethod]
        public void Promover_SinTemporal_NoTocaNada()
        {
            string t1 = almacen.NuevaRutaTemporal();
            File.WriteAllText(t1, "octubre");
            almacen.Promover(t1, new MetadatosModelo(), "r1");

            _ = Assert.ThrowsException<FileNotFoundException>(() => almacen.Promover(Path.Combine(carpeta, "no-existe.tmp"), new MetadatosModelo(), "r2"));

            Assert.AreEqual("octubre", File.ReadAllText(almacen.RutaModelo));
            Assert.AreEqual("r1", File.ReadAllText(almacen.RutaReadme));
        }

        [TestMethod]
        public void CorteModeloActivo_DeLosMetadatosOdeLaFechaDelFicheroMenosOchoDias()
        {
            File.SetLastWriteTime(rutaDeploy, new DateTime(2026, 10, 7, 18, 0, 0));
            Assert.AreEqual(new DateTime(2026, 9, 29), almacen.CorteModeloActivo(), "el del deploy no tiene metadatos: fecha − 8 días");

            string t = almacen.NuevaRutaTemporal();
            File.WriteAllText(t, "nuevo");
            almacen.Promover(t, new MetadatosModelo { ContactosHasta = new DateTime(2026, 10, 30) }, "r");
            Assert.AreEqual(new DateTime(2026, 10, 30), almacen.CorteModeloActivo());

            Assert.IsNull(new AlmacenModeloLlamadas(carpeta + "_vacia", Path.Combine(carpeta, "no-existe.zip")).CorteModeloActivo());
        }

        [TestMethod]
        public void CarpetaConfigurada_PorDefectoFueraDeLaWeb()
        {
            Assert.AreEqual(@"C:\NestoAPI\ModelosIA", AlmacenModeloLlamadas.CarpetaConfigurada(_ => null));
            Assert.AreEqual(@"D:\Modelos", AlmacenModeloLlamadas.CarpetaConfigurada(_ => @" D:\Modelos "));
        }

        // El job

        [TestMethod]
        public void Ejecutar_PasaLaPuerta_PromueveYAvisa()
        {
            Decide(true);

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: false, "job mensual");

            Assert.AreEqual(EstadoReentrenamiento.Promovido, estado);
            Assert.AreEqual("nuevo", File.ReadAllText(almacen.RutaModelo));
            Assert.AreEqual("deploy", File.ReadAllText(almacen.RutaAnterior));
            Assert.AreEqual("job mensual", almacen.LeerMetadatos().Origen);
            Assert.IsTrue(File.Exists(almacen.RutaUltimoInforme));
            ComprobarAviso("Modelo de llamadas: promovido: P@20 60,0 % → 62,0 %, AUC 0,740 → 0,750");
            FilaEntrenamientoModelo fila = registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS);
            Assert.AreEqual(ResultadosEntrenamiento.PROMOVIDO, fila.Resultado);
            Assert.IsTrue(fila.ModeloActivo);
            Assert.AreEqual("job mensual", fila.Origen);
            Assert.AreEqual(250000, fila.EjemplosEntrenamiento);
            Assert.AreEqual(0, errores.Count);
            Assert.AreEqual(0, Directory.GetFiles(carpeta, "*.tmp").Length);
        }

        [TestMethod]
        public void Ejecutar_NoPasaLaPuerta_NoTocaNadaYAvisaDelMotivo()
        {
            Decide(false, "la P@20 baja 3,0 puntos (máximo permitido: 1,0); P@20 60,0 % → 57,0 %, AUC 0,740 → 0,750");

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: false, "job mensual");

            Assert.AreEqual(EstadoReentrenamiento.NoPromovido, estado);
            Assert.IsFalse(File.Exists(almacen.RutaModelo));
            Assert.AreEqual(rutaDeploy, almacen.RutaModeloActivo);
            A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).MustNotHaveHappened();
            Assert.AreEqual("README no pasa", File.ReadAllText(almacen.RutaUltimoInforme));
            ComprobarAviso("Modelo de llamadas: no promovido: la P@20 baja 3,0 puntos");
            Assert.AreEqual(ResultadosEntrenamiento.NO_PROMOVIDO, registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS).Resultado);
            Assert.IsFalse(registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS).ModeloActivo);
            ComprobarAviso("El de producción no se toca");
            Assert.AreEqual(0, errores.Count);
        }

        [TestMethod]
        public void Ejecutar_SimulacionQuePasaria_NoPromueveYLoDice()
        {
            Decide(true);

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: true, "a mano (NUEVAVISION\\Carlos)");

            Assert.AreEqual(EstadoReentrenamiento.Pasaria, estado);
            Assert.IsFalse(File.Exists(almacen.RutaModelo));
            A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).MustNotHaveHappened();
            ComprobarAviso("Modelo de llamadas: simulación, pasaría la puerta");
            Assert.AreEqual(0, registradas.Count, "las simulaciones no se apuntan en el registro");
        }

        [TestMethod]
        public void Ejecutar_SimulacionQueNoPasa_LoDice()
        {
            Decide(false, "el AUC baja; P@20 60,0 % → 60,0 %, AUC 0,740 → 0,700");

            Assert.AreEqual(EstadoReentrenamiento.NoPromovido, Servicio().Ejecutar(simular: true, "a mano"));

            ComprobarAviso("Modelo de llamadas: simulación, no promovido: el AUC baja");
        }

        [TestMethod]
        public void Ejecutar_ErrorAlEntrenar_ElmahYAvisoDeError_SinTocarNada()
        {
            _ = A.CallTo(() => entrenador.Evaluar(A<OpcionesReentrenamiento>._, A<DateTime>._)).Throws(new TimeoutException("tiempo de espera agotado"));

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: false, "job mensual");

            Assert.AreEqual(EstadoReentrenamiento.Error, estado);
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "tiempo de espera agotado");
            ComprobarAviso("Modelo de llamadas: error (tiempo de espera agotado)");
            Assert.IsFalse(File.Exists(almacen.RutaModelo));
            Assert.AreEqual(ResultadosEntrenamiento.ERROR, registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS).Resultado);
        }

        [TestMethod]
        public void Ejecutar_SinExamenSuficiente_SeQuedaElQueEstabaYLoApuntaComoSinExamen()
        {
            // Carlos, 14/12/26: con un activo de hace una semana todavía no hay examen
            string motivo = "todavía no hay examen suficiente: 1.500 contactos (60 positivos) desde el 04/12/2026, que el modelo activo no vio; " +
                "hacen falta 28 días (14 para aprender y 14 para examinar): faltan 21 días";
            _ = A.CallTo(() => evaluacion.Examen).Returns(new ResultadoExamen { K = 20, Decision = new DecisionExamen(TipoDecisionExamen.SinExamen, motivo) });
            Decide(false, motivo);

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: false, "job semanal");

            Assert.AreEqual(EstadoReentrenamiento.SinExamen, estado);
            Assert.IsFalse(File.Exists(almacen.RutaModelo));
            A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).MustNotHaveHappened();
            ComprobarAviso("Modelo de llamadas: se queda el que estaba: todavía no hay examen suficiente");
            ComprobarAviso("faltan 21 días");
            FilaEntrenamientoModelo fila = registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS);
            Assert.AreEqual(ResultadosEntrenamiento.SIN_EXAMEN, fila.Resultado);
            Assert.AreEqual(motivo, fila.Motivo);
            Assert.IsFalse(fila.ModeloActivo);
        }

        [TestMethod]
        public void Ejecutar_SinDatos_LoApuntaComoDatosInsuficientes()
        {
            _ = A.CallTo(() => evaluacion.DatosSuficientes).Returns(false);
            Decide(false, "no hay datos suficientes para entrenar y validar");

            Assert.AreEqual(EstadoReentrenamiento.DatosInsuficientes, Servicio().Ejecutar(simular: false, "job semanal"));
            ComprobarAviso("Modelo de llamadas: no hay datos suficientes para entrenar y validar (no hay datos");
            Assert.AreEqual(ResultadosEntrenamiento.DATOS_INSUFICIENTES, registradas.Single(f => f.Modelo == ClavesModelos.LLAMADAS).Resultado);
        }

        [TestMethod]
        public void FilaRegistro_ConExamen_LlevaLosCortesYLasDosMetricas()
        {
            var periodo = new PeriodoExamen(new DateTime(2026, 12, 4), new DateTime(2026, 12, 18), new DateTime(2027, 1, 1));
            var examen = new ResultadoExamen
            {
                Periodo = periodo,
                Examen = new ConteoExamen(1200, 55),
                K = 20,
                Activo = new MetricasPuerta(0.457, 0.717),
                Candidato = new MetricasPuerta(0.467, 0.714),
                Decision = new DecisionExamen(TipoDecisionExamen.EmpateRefresco, "empatan")
            };
            _ = A.CallTo(() => evaluacion.Examen).Returns(examen);

            FilaEntrenamientoModelo fila = ReentrenamientoModeloLlamadasJobsService.FilaRegistro(ClavesModelos.LLAMADAS, "job semanal",
                EstadoReentrenamiento.Promovido, "empatan", true, evaluacion, new OpcionesReentrenamiento { DiasRefresco = 28 }, Ahora, 3600, "ruta");

            Assert.AreEqual(new DateTime(2026, 12, 4), fila.CorteActivo);
            Assert.AreEqual(new DateTime(2026, 12, 18), fila.CorteExamen);
            Assert.AreEqual(1200, fila.EjemplosExamen);
            Assert.AreEqual(55, fila.PositivosExamen);
            Assert.AreEqual("AUC", fila.MetricaPrincipal);
            Assert.AreEqual(0.717, fila.ValorActivo.Value, 1e-9);
            Assert.AreEqual(0.714, fila.ValorCandidato.Value, 1e-9);
            Assert.AreEqual("P@20", fila.MetricaSecundaria);
            Assert.AreEqual(0.467, fila.ValorCandidato2.Value, 1e-9);
            Assert.AreEqual(3600, fila.Segundos);
            StringAssert.Contains(fila.Detalle, "EmpateRefresco");
        }

        [TestMethod]
        public void Ejecutar_FallaElModeloFinal_NoPromueveNiDejaTemporales()
        {
            Decide(true);
            _ = A.CallTo(() => evaluacion.EntrenarFinalYGuardar(A<string>._)).Invokes((string ruta) =>
            {
                File.WriteAllText(ruta, "a medias");
                throw new InvalidOperationException("no puntúa bien en la ida y vuelta");
            });

            EstadoReentrenamiento estado = Servicio().Ejecutar(simular: false, "job mensual");

            Assert.AreEqual(EstadoReentrenamiento.Error, estado);
            Assert.IsFalse(File.Exists(almacen.RutaModelo));
            Assert.AreEqual(0, Directory.GetFiles(carpeta, "*.tmp").Length);
            ComprobarAviso("error (no puntúa bien en la ida y vuelta)");
        }

        [TestMethod]
        public void Ejecutar_SinLibreriaNativa_ErrorSinEntrenar()
        {
            EstadoReentrenamiento estado = Servicio(() => throw new FileNotFoundException("no está lib_lightgbm.dll")).Ejecutar(false, "job mensual");

            Assert.AreEqual(EstadoReentrenamiento.Error, estado);
            A.CallTo(() => entrenador.Evaluar(A<OpcionesReentrenamiento>._, A<DateTime>._)).MustNotHaveHappened();
            ComprobarAviso("lib_lightgbm.dll");
        }

        [TestMethod]
        public void Ejecutar_FallaElAviso_VaAElmahYElResultadoNoCambia()
        {
            Decide(true);
            _ = A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._))
                .Throws(new Exception("SignalR caído"));

            Assert.AreEqual(EstadoReentrenamiento.Promovido, Servicio().Ejecutar(simular: false, "job mensual"));
            Assert.AreEqual(2, errores.Count, "el aviso del general y el del de subgrupo (NestoAPI#618)");
            StringAssert.Contains(errores[0].Message, "promovido");
            Assert.IsTrue(errores.All(e => e.Message.Contains("No se pudo avisar")));
        }

        [TestMethod]
        public void Opciones_TresAnnosContraElActivoYUmbralesDelWebConfigOPorDefecto()
        {
            OpcionesReentrenamiento porDefecto = Servicio().Opciones();
            Assert.IsTrue(porDefecto.Completo);
            Assert.IsFalse(porDefecto.EvaluarAlternativas);
            Assert.AreEqual(rutaDeploy, porDefecto.ModeloActual);
            Assert.AreEqual(PuertaCalidad.MAX_BAJADA_PRECISION_POR_DEFECTO, porDefecto.MaxBajadaPrecision, 1e-9);
            Assert.AreEqual(PuertaCalidad.MAX_BAJADA_AUC_POR_DEFECTO, porDefecto.MaxBajadaAuc, 1e-9);
            Assert.AreEqual(PuertaExamen.MIN_CONTACTOS_POR_DEFECTO, porDefecto.MinContactosExamen);
            Assert.AreEqual(PuertaExamen.MIN_POSITIVOS_POR_DEFECTO, porDefecto.MinPositivosExamen);
            Assert.AreEqual(PuertaExamen.DIAS_REFRESCO_POR_DEFECTO, porDefecto.DiasRefresco);
            Assert.IsNotNull(porDefecto.FechaActivo, "el del deploy: la fecha del fichero");

            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_MAX_BAJADA_PRECISION] = "2,5";
            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_MAX_BAJADA_AUC] = "0.005";
            OpcionesReentrenamiento configuradas = Servicio().Opciones();
            Assert.AreEqual(0.025, configuradas.MaxBajadaPrecision, 1e-9);
            Assert.AreEqual(0.005, configuradas.MaxBajadaAuc, 1e-9);
            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_MIN_CONTACTOS] = "500";
            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_MIN_POSITIVOS] = " 40 ";
            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_DIAS_REFRESCO] = "nunca";
            OpcionesReentrenamiento examen = Servicio().Opciones();
            Assert.AreEqual(500, examen.MinContactosExamen);
            Assert.AreEqual(40, examen.MinPositivosExamen);
            Assert.AreEqual(PuertaExamen.DIAS_REFRESCO_POR_DEFECTO, examen.DiasRefresco, "un valor que no es número: el de por defecto");

            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_MAX_BAJADA_PRECISION] = "mucho";
            Assert.AreEqual(PuertaCalidad.MAX_BAJADA_PRECISION_POR_DEFECTO, Servicio().Opciones().MaxBajadaPrecision, 1e-9);
        }

        [TestMethod]
        public void Destinatarios_CarlosPorDefectoOLosDelWebConfig()
        {
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos" }, Servicio().Destinatarios());
            parametros[ReentrenamientoModeloLlamadasJobsService.CLAVE_USUARIOS_AVISO] = "Carlos; NUEVAVISION\\Laura,carlos";
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos", "NUEVAVISION\\Laura" }, Servicio().Destinatarios());
        }

        // Entrenar de verdad en .NET Framework

        [TestMethod]
        public void EntrenarEnNet48_ConLightGbmNativo_GuardaUnZipQueLaApiPuntua()
        {
            if (!Environment.Is64BitProcess)
            {
                Assert.Inconclusive("LightGBM solo funciona en 64 bits y el proceso de los tests es de 32");
            }
            string cargada = CargadorLightGbmNativo.Asegurar();
            StringAssert.EndsWith(cargada, "lib_lightgbm.dll");

            DateTime hoy = new DateTime(2026, 10, 9);
            DatosCrudos datos = DatosSinteticos(hoy);
            var opciones = new OpcionesReentrenamiento { Completo = false, Vendedor = "MPP", Meses = 8, EvaluarAlternativas = false };

            ProcesoReentrenamiento proceso = ProcesoReentrenamiento.Evaluar(datos, opciones, hoy);

            Assert.IsTrue(proceso.DatosSuficientes);
            Assert.IsFalse(proceso.Decision.Promover, "sin modelo actual no se promueve nunca");
            Assert.AreEqual(TipoDecisionExamen.SinModeloActivo, proceso.Examen.Decision.Tipo);
            Assert.IsFalse(double.IsNaN(proceso.Nuevo.Auc));

            string ruta = Path.Combine(Path.GetTempPath(), "NestoAPI619_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                List<float> prueba = proceso.EntrenarFinalYGuardar(ruta);
                Assert.IsTrue(prueba.All(p => p >= 0 && p <= 1));

                List<float> probabilidades = ModeloContacto.Puntuar(new List<ModeloContactoEntrada>
                {
                    new ModeloContactoEntrada { ClienteId = "C0/0", TipoInteraccion = "Llamada", Mes = "10", DiaSemana = "5", GrupoSubgrupoMasVendido = "NADA",
                        Pedidos12Meses = 30, Importe12Meses = 3000, DiasDesdeUltimoPedido = 10, DiasEntrePedidos = 12, ImporteMedioPedido = 100,
                        TasaConversionCliente = 0.8f, ContactosPrevios = 20 },
                    new ModeloContactoEntrada { ClienteId = "C1/0", TipoInteraccion = "Llamada", Mes = "10", DiaSemana = "5", GrupoSubgrupoMasVendido = "NADA",
                        DiasDesdeUltimoPedido = 1000, DiasEntrePedidos = 1000, TasaConversionCliente = 0.05f, ContactosPrevios = 20, SinHistorial = 1 }
                }, ruta);
                Assert.AreEqual(2, probabilidades.Count);
                Assert.IsTrue(probabilidades[0] > probabilidades[1], $"el que compra cada 12 días ({probabilidades[0]}) antes que el que nunca compra ({probabilidades[1]})");
            }
            finally
            {
                try { File.Delete(ruta); } catch (IOException) { }
            }
        }

        /// <summary>80 clientes de MPP llamados cada 10 días durante 2 años; uno de cada tres compra cada 12 días, el resto nunca.</summary>
        private static DatosCrudos DatosSinteticos(DateTime hoy)
        {
            var datos = new DatosCrudos();
            DateTime inicio = hoy.AddMonths(-24);
            for (int i = 0; i < 80; i++)
            {
                string id = $"C{i}/0";
                bool comprador = i % 3 == 0;
                for (DateTime d = inicio.AddDays(i % 10); d < hoy; d = d.AddDays(10))
                {
                    datos.Rapports.Add(new RapportCrudo(id, d.AddHours(10 + i % 8), "T", false, "MPP"));
                }
                if (comprador)
                {
                    for (DateTime d = inicio.AddDays(i % 12); d < hoy; d = d.AddDays(12))
                    {
                        datos.Pedidos.Add(new PedidoDia(id, d, 100 + i));
                    }
                }
            }
            return datos;
        }
    }
}
