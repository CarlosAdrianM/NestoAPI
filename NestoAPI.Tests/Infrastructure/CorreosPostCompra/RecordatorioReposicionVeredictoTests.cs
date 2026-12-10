using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.CorreosPostCompra
{
    /// <summary>
    /// Carlos 10/12/26: el veredicto de la conversión del recordatorio de reposición, los datos para un modelo propio, el aviso
    /// aparte sin repetir y el % del grupo de control por parámetro. Los p-valores de referencia están calculados aparte con la
    /// hipergeométrica exacta (mismo criterio bilateral que R, fisher.test).
    /// </summary>
    [TestClass]
    public class RecordatorioReposicionVeredictoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 10);

        #region Fisher

        [TestMethod]
        public void Fisher_13de64FrenteA1de13_BilateralCasi044()
        {
            ReglaVeredictoRecordatorioReposicion.FisherExacto(13, 64, 1, 13, out double bilateral, out double mayor);

            Assert.AreEqual(0.441849597451, bilateral, 1e-9);
            Assert.AreEqual(0.260284706812, mayor, 1e-9);
        }

        [TestMethod]
        public void Fisher_ValoresConocidos()
        {
            ReglaVeredictoRecordatorioReposicion.FisherExacto(30, 100, 15, 100, out double b1, out double m1);
            Assert.AreEqual(0.017149022768, b1, 1e-9);
            Assert.AreEqual(0.008574511384, m1, 1e-9);

            ReglaVeredictoRecordatorioReposicion.FisherExacto(10, 100, 30, 100, out double b2, out double m2);
            Assert.AreEqual(0.000650410708, b2, 1e-9);
            Assert.AreEqual(0.999922797138, m2, 1e-9);

            ReglaVeredictoRecordatorioReposicion.FisherExacto(3, 10, 1, 10, out double b3, out _);
            Assert.AreEqual(0.582043343653, b3, 1e-9);
        }

        [TestMethod]
        public void Fisher_TablaSimetrica_BilateralEsUno()
        {
            ReglaVeredictoRecordatorioReposicion.FisherExacto(8, 40, 8, 40, out double bilateral, out _);
            Assert.AreEqual(1.0, bilateral, 1e-9);

            ReglaVeredictoRecordatorioReposicion.FisherExacto(0, 30, 0, 30, out double ceros, out double mayor);
            Assert.AreEqual(1.0, ceros, 1e-9);
            Assert.AreEqual(1.0, mayor, 1e-9);
        }

        [TestMethod]
        public void Fisher_MuestrasGrandes_NoDesborda()
        {
            ReglaVeredictoRecordatorioReposicion.FisherExacto(90, 600, 90, 600, out double bilateral, out double mayor);

            Assert.AreEqual(1.0, bilateral, 1e-9);
            Assert.AreEqual(0.532206623773, mayor, 1e-8);
        }

        #endregion

        #region Veredicto

        [TestMethod]
        public void Veredicto_DatosDeHoy_SinDatosConTextoYFaltan()
        {
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(64, 13, 13, 1);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_DATOS, v.Estado);
            Assert.AreEqual(20.3m, v.EnviadoPorcentaje);
            Assert.AreEqual(7.7m, v.ControlPorcentaje);
            Assert.AreEqual(12.6m, v.DiferenciaPuntos);
            Assert.AreEqual(0.4418, v.PValorBilateral);
            Assert.AreEqual(0.2603, v.PValorUnilateral);
            Assert.AreEqual(31, v.FaltanControlParaConcluir);
            Assert.AreEqual("Todavía no se puede decir: el grupo de control tiene 13 productos y hacen falta al menos 30 en cada grupo. " +
                "Con correo 20,3 % (13 de 64 productos) frente a control 7,7 % (1 de 13): +12,6 puntos; p = 0,4418 (Fisher bilateral). " +
                "Si la diferencia se mantuviera, harían falta unos 31 productos más en el grupo de control para poder concluir (estimación gruesa).",
                v.Explicacion);
        }

        [TestMethod]
        public void Veredicto_ControlCon29_SinDatos_Con30_Ya()
        {
            Assert.AreEqual(EstadosVeredictoReposicion.SIN_DATOS, ReglaVeredictoRecordatorioReposicion.Evaluar(100, 20, 29, 6).Estado);
            Assert.AreNotEqual(EstadosVeredictoReposicion.SIN_DATOS, ReglaVeredictoRecordatorioReposicion.Evaluar(100, 20, 30, 6).Estado);
            VeredictoRecordatorioReposicionDTO pocosEnviados = ReglaVeredictoRecordatorioReposicion.Evaluar(29, 6, 100, 20);
            Assert.AreEqual(EstadosVeredictoReposicion.SIN_DATOS, pocosEnviados.Estado);
            StringAssert.Contains(pocosEnviados.Explicacion, "el grupo con correo tiene 29 productos");
        }

        [TestMethod]
        public void Veredicto_SinNada_SinDatosYSinPValor()
        {
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(0, 0, 0, 0);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_DATOS, v.Estado);
            Assert.IsNull(v.PValorBilateral);
            Assert.IsNull(v.DiferenciaPuntos);
            Assert.IsNull(v.FaltanControlParaConcluir);
        }

        [TestMethod]
        public void Veredicto_TendenciaPositiva_EnElBorde()
        {
            // 30 % frente a 17,5 %: unilateral 0,1467 (≤ 0,15) y +12,5 puntos
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(40, 12, 40, 7);

            Assert.AreEqual(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, v.Estado);
            Assert.AreEqual(0.1467, v.PValorUnilateral);
            Assert.AreEqual(50, v.FaltanControlParaConcluir);
            StringAssert.StartsWith(v.Explicacion, "Hay una tendencia positiva, todavía sin demostrar");
            StringAssert.Contains(v.Explicacion, "un cliente puede tener varios");
        }

        [TestMethod]
        public void Veredicto_UnilateralPorEncimaDe015_SinConcluir()
        {
            // 30 % frente a 20 %: +10 puntos pero unilateral 0,2527
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(40, 12, 30, 6);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_CONCLUIR, v.Estado);
            StringAssert.StartsWith(v.Explicacion, "Sin concluir: la diferencia de +10,0 puntos puede ser casualidad.");
        }

        [TestMethod]
        public void Veredicto_DiferenciaMenorDe5Puntos_NoEsTendenciaAunqueElPSeaBajo()
        {
            // 16 % frente a 12 %: unilateral 0,028, bilateral 0,055, intervalo hasta +7,9
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(600, 96, 600, 72);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_CONCLUIR, v.Estado);
            Assert.AreEqual(4.0m, v.DiferenciaPuntos);
        }

        [TestMethod]
        public void Veredicto_MejoraClara()
        {
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(100, 30, 100, 15);

            Assert.AreEqual(EstadosVeredictoReposicion.MEJORA_CLARA, v.Estado);
            Assert.AreEqual(0.0171, v.PValorBilateral);
            Assert.AreEqual(0, v.FaltanControlParaConcluir);
            Assert.AreEqual(3.4m, v.IntervaloInferiorPuntos);
            Assert.AreEqual(26.1m, v.IntervaloSuperiorPuntos);
            StringAssert.StartsWith(v.Explicacion, "El correo funciona");
        }

        [TestMethod]
        public void Veredicto_Contraproducente()
        {
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(100, 10, 100, 30);

            Assert.AreEqual(EstadosVeredictoReposicion.CONTRAPRODUCENTE, v.Estado);
            Assert.AreEqual(0.0007, v.PValorBilateral);
            StringAssert.StartsWith(v.Explicacion, "El correo parece contraproducente");
        }

        [TestMethod]
        public void Veredicto_SinEfecto_ConMuestraDeSobraYTechoPorDebajoDe5Puntos()
        {
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(600, 90, 600, 90);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_EFECTO, v.Estado);
            Assert.AreEqual(4.1m, v.IntervaloSuperiorPuntos);
            StringAssert.Contains(v.Explicacion, "como mucho, sería de +4,1 puntos");
        }

        [TestMethod]
        public void Veredicto_IgualesPeroPocaMuestra_SinConcluirNoSinEfecto()
        {
            // 150 en cada grupo, iguales, pero el techo es +9,1: no se puede decir que no hace nada
            VeredictoRecordatorioReposicionDTO v = ReglaVeredictoRecordatorioReposicion.Evaluar(150, 30, 150, 30);

            Assert.AreEqual(EstadosVeredictoReposicion.SIN_CONCLUIR, v.Estado);
            Assert.IsNull(v.FaltanControlParaConcluir, "Sin diferencia no hay «cuánto falta»");
        }

        #endregion

        #region Datos para el modelo

        [TestMethod]
        public void DatosModelo_DatosDeHoy_FaltaDeTodo()
        {
            DatosModeloReposicionDTO d = ReglaDatosParaModeloReposicion.Evaluar(64, 13, 13, 1);

            Assert.IsFalse(d.HayDatos);
            Assert.AreEqual(77, d.Filas);
            Assert.AreEqual(423, d.FaltanFilas);
            Assert.AreEqual(61, d.FaltanRecompras);
            Assert.AreEqual(87, d.FaltanControl);
            StringAssert.Contains(d.Explicacion, "Faltan 423 productos, 61 recompras, 87 productos de control");
        }

        [TestMethod]
        public void DatosModelo_JustoEnLosMinimos_HayDatos()
        {
            DatosModeloReposicionDTO d = ReglaDatosParaModeloReposicion.Evaluar(400, 60, 100, 15);

            Assert.IsTrue(d.HayDatos);
            Assert.AreEqual(0, d.FaltanFilas + d.FaltanRecompras + d.FaltanControl);
            StringAssert.StartsWith(d.Explicacion, "Ya hay datos para entrenar un modelo propio");
        }

        [TestMethod]
        public void DatosModelo_UnoMenosDeCadaCosa_NoHayDatos()
        {
            Assert.AreEqual(1, ReglaDatosParaModeloReposicion.Evaluar(399, 60, 100, 15).FaltanFilas);
            Assert.AreEqual(1, ReglaDatosParaModeloReposicion.Evaluar(400, 59, 100, 15).FaltanRecompras);
            DatosModeloReposicionDTO poco = ReglaDatosParaModeloReposicion.Evaluar(450, 70, 99, 15);
            Assert.AreEqual(1, poco.FaltanControl);
            Assert.AreEqual(0, poco.FaltanFilas, "450 + 99 = 549");
            Assert.IsFalse(poco.HayDatos);
        }

        #endregion

        #region Cuándo avisar

        private static ApunteAvisoReposicion Apunte(int haceDias, string clave, bool avisado)
            => new ApunteAvisoReposicion
            {
                Fecha = HOY.AddDays(-haceDias).AddHours(9),
                Clave = clave,
                Nuevo = avisado ? ReglaAvisosRecordatorioReposicion.NUEVO_AVISADO + "asunto" : ReglaAvisosRecordatorioReposicion.NUEVO_SIN_AVISO + "motivo"
            };

        [TestMethod]
        public void Avisar_PrimeraVezSinDatos_SoloApunta()
        {
            DecisionAvisoReposicionDTO d = ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.SIN_DATOS, null, HOY);

            Assert.IsTrue(d.Apuntar);
            Assert.IsFalse(d.Avisar);
            Assert.AreEqual("Veredicto SinDatos", d.Clave);
        }

        [TestMethod]
        public void Avisar_LlegaATendenciaPositiva_Avisa()
        {
            var rastro = new List<ApunteAvisoReposicion> { Apunte(7, "Veredicto SinDatos", false) };

            DecisionAvisoReposicionDTO d = ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, rastro, HOY);

            Assert.IsTrue(d.Apuntar);
            Assert.IsTrue(d.Avisar);
        }

        [TestMethod]
        public void Avisar_SigueEnTendenciaPositiva_NoHaceNada()
        {
            var rastro = new List<ApunteAvisoReposicion>
            {
                Apunte(70, "Veredicto SinDatos", false),
                Apunte(63, "Veredicto TendenciaPositiva", true)
            };

            DecisionAvisoReposicionDTO d = ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, rastro, HOY);

            Assert.IsFalse(d.Apuntar);
            Assert.IsFalse(d.Avisar);
        }

        [TestMethod]
        public void Avisar_VuelveAtrasYRegresaEnMenosDe30Dias_ApuntaSinAvisar()
        {
            var rastro = new List<ApunteAvisoReposicion>
            {
                Apunte(14, "Veredicto TendenciaPositiva", true),
                Apunte(7, "Veredicto SinConcluir", false)
            };

            DecisionAvisoReposicionDTO d = ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, rastro, HOY);

            Assert.IsTrue(d.Apuntar);
            Assert.IsFalse(d.Avisar);
            StringAssert.Contains(d.Motivo, "Ya se avisó de esto el");
        }

        [TestMethod]
        public void Avisar_VuelveAtrasYRegresaPasados30Dias_AvisaOtraVez()
        {
            var rastro = new List<ApunteAvisoReposicion>
            {
                Apunte(45, "Veredicto TendenciaPositiva", true),
                Apunte(7, "Veredicto SinConcluir", false)
            };

            Assert.IsTrue(ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, rastro, HOY).Avisar);
        }

        [TestMethod]
        public void Avisar_DeTendenciaAMejoraClara_AvisaDeLoNuevo()
        {
            var rastro = new List<ApunteAvisoReposicion> { Apunte(7, "Veredicto TendenciaPositiva", true) };

            Assert.IsTrue(ReglaAvisosRecordatorioReposicion.DecidirVeredicto(EstadosVeredictoReposicion.MEJORA_CLARA, rastro, HOY).Avisar);
        }

        [TestMethod]
        public void Avisar_Modelo_SoloAlPasarATrueYSinMezclarseConElVeredicto()
        {
            var rastro = new List<ApunteAvisoReposicion>
            {
                Apunte(30, "DatosModelo No", false),
                Apunte(2, "Veredicto SinConcluir", false)
            };

            DecisionAvisoReposicionDTO si = ReglaAvisosRecordatorioReposicion.DecidirModelo(true, rastro, HOY);
            DecisionAvisoReposicionDTO no = ReglaAvisosRecordatorioReposicion.DecidirModelo(false, rastro, HOY);

            Assert.IsTrue(si.Avisar);
            Assert.AreEqual("DatosModelo Si", si.Clave);
            Assert.IsFalse(no.Apuntar, "Sigue en No");
        }

        private static InformeConversionReposicionDTO Informe(int enviados, int enviadosRecomprados, int control, int controlRecomprados)
            => new InformeConversionReposicionDTO
            {
                Desde = HOY.AddMonths(-24),
                DiasVentana = 30,
                EnviosCerrados = enviados + control,
                Veredicto = ReglaVeredictoRecordatorioReposicion.Evaluar(enviados, enviadosRecomprados, control, controlRecomprados),
                DatosModelo = ReglaDatosParaModeloReposicion.Evaluar(enviados, enviadosRecomprados, control, controlRecomprados)
            };

        private static IServicioCorreoElectronico Correo(List<MailMessage> enviados, bool sale = true)
        {
            var correo = A.Fake<IServicioCorreoElectronico>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviados.Add(m)).Returns(sale);
            return correo;
        }

        [TestMethod]
        public async Task AvisarCorreo_TendenciaPositiva_UnCorreoYDosApuntes_YLaSemanaSiguienteNada()
        {
            var apuntes = new List<ApunteAvisoReposicion>();
            var rastro = A.Fake<IRastroAvisosRecordatorioReposicion>();
            A.CallTo(() => rastro.Leer(A<DateTime>._)).ReturnsLazily(() => Task.FromResult(apuntes.ToList()));
            A.CallTo(() => rastro.Apuntar(A<string>._, A<string>._))
                .Invokes((string clave, string nuevo) => apuntes.Add(new ApunteAvisoReposicion { Fecha = HOY.AddHours(9), Clave = clave, Nuevo = nuevo }))
                .Returns(Task.CompletedTask);
            var correos = new List<MailMessage>();
            var errores = new List<Exception>();

            List<string> primera = await AvisosRecordatorioReposicion.Avisar(Informe(40, 12, 40, 7), rastro, Correo(correos),
                "carlos@nuevavision.es", HOY, errores.Add);

            CollectionAssert.AreEqual(new[] { "Recordatorio de reposición: ya se ve una tendencia positiva" }, primera);
            Assert.AreEqual(1, correos.Count);
            Assert.AreEqual("carlos@nuevavision.es", correos[0].To.Single().Address);
            StringAssert.Contains(correos[0].Body, "Qué significa:");
            StringAssert.Contains(correos[0].Body, "0,1467");
            Assert.AreEqual(2, apuntes.Count);
            Assert.IsTrue(apuntes.Any(a => a.Clave == "Veredicto TendenciaPositiva" && ReglaAvisosRecordatorioReposicion.EsAvisado(a)));
            Assert.IsTrue(apuntes.Any(a => a.Clave == "DatosModelo No" && !ReglaAvisosRecordatorioReposicion.EsAvisado(a)));
            A.CallTo(() => rastro.Leer(HOY.AddDays(-ReglaAvisosRecordatorioReposicion.DIAS_RASTRO))).MustHaveHappened();

            List<string> segunda = await AvisosRecordatorioReposicion.Avisar(Informe(40, 12, 40, 7), rastro, Correo(correos),
                "carlos@nuevavision.es", HOY.AddDays(7), errores.Add);

            Assert.AreEqual(0, segunda.Count);
            Assert.AreEqual(1, correos.Count, "No se repite");
            Assert.AreEqual(2, apuntes.Count);
            Assert.AreEqual(0, errores.Count);
        }

        [TestMethod]
        public async Task AvisarCorreo_SiNoSale_NoSeApuntaYVaAElmah()
        {
            var rastro = A.Fake<IRastroAvisosRecordatorioReposicion>();
            A.CallTo(() => rastro.Leer(A<DateTime>._)).Returns(new List<ApunteAvisoReposicion> { Apunte(7, "DatosModelo No", false) });
            var errores = new List<Exception>();

            List<string> avisos = await AvisosRecordatorioReposicion.Avisar(Informe(100, 30, 100, 15), rastro,
                Correo(new List<MailMessage>(), sale: false), "carlos@nuevavision.es", HOY, errores.Add);

            Assert.AreEqual(0, avisos.Count);
            A.CallTo(() => rastro.Apuntar("Veredicto MejoraClara", A<string>._)).MustNotHaveHappened();
            Assert.IsTrue(errores.Any(e => e.Message.Contains("se intentará la semana que viene")));
        }

        [TestMethod]
        public async Task AvisarCorreo_SiFallaElRastro_NoLanza()
        {
            var rastro = A.Fake<IRastroAvisosRecordatorioReposicion>();
            A.CallTo(() => rastro.Leer(A<DateTime>._)).Throws(new InvalidOperationException("sin conexión"));
            var errores = new List<Exception>();

            List<string> avisos = await AvisosRecordatorioReposicion.Avisar(Informe(100, 30, 100, 15), rastro,
                Correo(new List<MailMessage>()), "carlos@nuevavision.es", HOY, errores.Add);

            Assert.AreEqual(0, avisos.Count);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public void SqlRastro_SoloModificacionesConSuTabla()
        {
            StringAssert.Contains(RastroAvisosRecordatorioReposicionSql.SQL_LEER, "m.Tabla = @Tabla AND m.Fecha >= @Desde");
            StringAssert.Contains(RastroAvisosRecordatorioReposicionSql.SQL_APUNTAR, "INSERT INTO dbo.Modificaciones");
            Assert.IsTrue(ReglaAvisosRecordatorioReposicion.TABLA_RASTRO.Length <= 50);
        }

        #endregion

        #region Dentro del job

        private static FilaConversionReposicion Fila(string grupo, bool recomprado, int i)
            => new FilaConversionReposicion
            {
                Fecha = HOY.AddDays(-40).AddHours(9),
                Cliente = "C" + i,
                Producto = "P" + i,
                Grupo = grupo,
                UltimaCompra = HOY.AddDays(-80),
                IntervaloDias = 30,
                Lineas = recomprado ? 1 : 0
            };

        private static List<FilaConversionReposicion> Filas(int enviados, int enviadosRecomprados, int control, int controlRecomprados)
            => Enumerable.Range(0, enviados).Select(i => Fila("Enviado", i < enviadosRecomprados, i))
                .Concat(Enumerable.Range(0, control).Select(i => Fila("Control", i < controlRecomprados, 1000 + i)))
                .ToList();

        private static DependenciasRecordatorioReposicion Dependencias(List<FilaConversionReposicion> filas, List<MailMessage> correos,
            IRastroAvisosRecordatorioReposicion rastro, List<Exception> errores)
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro("1", "(defecto)", Constantes.ParametrosUsuario.RECORDATORIO_REPOSICION)).Returns("Sombra");
            A.CallTo(() => lector.LeerParametro("1", "(defecto)", Constantes.ParametrosUsuario.RECORDATORIO_REPOSICION_PUERTA_MODELO)).Returns("Apagado");
            var repositorio = A.Fake<IRepositorioRecordatorioReposicion>();
            A.CallTo(() => repositorio.ExistenTablas()).Returns(true);
            A.CallTo(() => repositorio.LeerBajas("1")).Returns(new BajasCorreosPostCompra());
            A.CallTo(() => repositorio.LeerEnviosDesde("1", A<DateTime>._)).Returns(new List<EnvioPrevioReposicion>());
            A.CallTo(() => repositorio.LeerConversion("1", A<DateTime>._, A<DateTime>._, A<int>._)).Returns(filas);
            return new DependenciasRecordatorioReposicion
            {
                Lector = lector,
                Correo = Correo(correos),
                Calcular = (c, h) => Task.FromResult(new ResultadoRecordatorioReposicionDTO { Fecha = HOY, HistorialDesde = HOY.AddMonths(-24) }),
                Repositorio = repositorio,
                Destinatarios = "carlos@nuevavision.es",
                PausaEntreCorreos = TimeSpan.Zero,
                Hoy = HOY,
                RegistrarError = errores.Add,
                RastroAvisos = rastro
            };
        }

        [TestMethod]
        public async Task Job_ConTendenciaPositiva_ResumenConVeredictoYCorreoAparte()
        {
            var correos = new List<MailMessage>();
            var errores = new List<Exception>();
            var rastro = A.Fake<IRastroAvisosRecordatorioReposicion>();
            A.CallTo(() => rastro.Leer(A<DateTime>._)).Returns(new List<ApunteAvisoReposicion>());

            EjecucionRecordatorioReposicionDTO ejecucion = await RecordatorioReposicionJobsService.Procesar(
                Dependencias(Filas(40, 12, 40, 7), correos, rastro, errores));

            Assert.AreEqual(EstadosVeredictoReposicion.TENDENCIA_POSITIVA, ejecucion.Conversion.Veredicto.Estado);
            Assert.AreEqual(2, correos.Count, "El resumen y el aviso");
            StringAssert.Contains(correos[0].Body, "Veredicto (TendenciaPositiva)");
            StringAssert.Contains(correos[0].Body, "Modelo propio:");
            Assert.AreEqual("Recordatorio de reposición: ya se ve una tendencia positiva", correos[1].Subject);
            CollectionAssert.AreEqual(new[] { correos[1].Subject }, ejecucion.Avisos);
            A.CallTo(() => rastro.Apuntar("Veredicto TendenciaPositiva", A<string>.That.StartsWith("Avisado"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Job_SinRastro_ComoElEnvioDeSombraAMano_NoAvisa()
        {
            var correos = new List<MailMessage>();

            EjecucionRecordatorioReposicionDTO ejecucion = await RecordatorioReposicionJobsService.Procesar(
                Dependencias(Filas(40, 12, 40, 7), correos, null, new List<Exception>()));

            Assert.AreEqual(1, correos.Count, "Solo el resumen");
            Assert.AreEqual(0, ejecucion.Avisos.Count);
        }

        [TestMethod]
        public async Task Job_SinDatos_SoloResumen()
        {
            var correos = new List<MailMessage>();
            var rastro = A.Fake<IRastroAvisosRecordatorioReposicion>();
            A.CallTo(() => rastro.Leer(A<DateTime>._)).Returns(new List<ApunteAvisoReposicion>());

            EjecucionRecordatorioReposicionDTO ejecucion = await RecordatorioReposicionJobsService.Procesar(
                Dependencias(Filas(64, 13, 13, 1), correos, rastro, new List<Exception>()));

            Assert.AreEqual(1, correos.Count);
            StringAssert.Contains(correos[0].Body, "Veredicto (SinDatos)");
            A.CallTo(() => rastro.Apuntar("Veredicto SinDatos", A<string>.That.StartsWith("Sin aviso"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Job_LeeLaConversionDe24Meses()
        {
            var correos = new List<MailMessage>();
            DependenciasRecordatorioReposicion d = Dependencias(Filas(1, 0, 1, 0), correos, null, new List<Exception>());

            _ = await RecordatorioReposicionJobsService.Procesar(d);

            A.CallTo(() => d.Repositorio.LeerConversion("1", HOY.AddMonths(-24), HOY.AddDays(-29), 30)).MustHaveHappenedOnceExactly();
        }

        #endregion

        #region Porcentaje del grupo de control

        [TestMethod]
        public void PorcentajeControl_Interpretar()
        {
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl(null), "Sin fila: el de hoy");
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl(""));
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("abc"));
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("12,5"));
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("51"));
            Assert.AreEqual(10, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("-1"));
            Assert.AreEqual(15, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl(" 15 "));
            Assert.AreEqual(20, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("20 %"));
            Assert.AreEqual(0, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("0"));
            Assert.AreEqual(50, ParametrosRecordatorioReposicion.InterpretarPorcentajeControl("50"));
        }

        [TestMethod]
        public void PorcentajeControl_LeeDeDefectoYSiFallaElDeHoy()
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro("1", "(defecto)", "RecordatorioReposicionPorcentajeControl")).Returns("25");
            Assert.AreEqual(25, ParametrosRecordatorioReposicion.LeerPorcentajeControl(lector));

            var roto = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => roto.LeerParametro(A<string>._, A<string>._, A<string>._)).Throws(new InvalidOperationException());
            Assert.AreEqual(CalculadoraReposicion.PORCENTAJE_GRUPO_CONTROL, ParametrosRecordatorioReposicion.LeerPorcentajeControl(roto));
            Assert.AreEqual(10, CalculadoraReposicion.PORCENTAJE_GRUPO_CONTROL, "Carlos 10/12/26: no se cambia el valor");
        }

        [TestMethod]
        public void PorcentajeControl_AlSubirlo_NadieSaleDelControl()
        {
            int antes = 0;
            int despues = 0;
            foreach (string cliente in Enumerable.Range(10000, 5000).Select(i => i.ToString()))
            {
                bool en10 = CalculadoraReposicion.EsGrupoControl(cliente, 10);
                bool en20 = CalculadoraReposicion.EsGrupoControl(cliente, 20);
                if (en10)
                {
                    antes++;
                    Assert.IsTrue(en20, $"El cliente {cliente} estaba en el control y al subir al 20 % tiene que seguir");
                    Assert.AreEqual(en10, CalculadoraReposicion.EsGrupoControl(" " + cliente + " ", 10), "Estable");
                }
                if (en20)
                {
                    despues++;
                }
            }
            Assert.IsTrue(despues > antes);
        }

        [TestMethod]
        public void PorcentajeControl_ElResultadoDiceConCualSeHaCalculado()
        {
            ResultadoRecordatorioReposicionDTO resultado = CalculadoraReposicion.Agrupar(new List<CandidatoReposicionDTO>(),
                new Dictionary<string, ClienteReposicion>(), HOY, porcentajeGrupoControl: 20);

            Assert.AreEqual(20, resultado.PorcentajeGrupoControl);
            StringAssert.Contains(RecordatorioReposicionJobsService.GenerarHtmlSombra(new EjecucionRecordatorioReposicionDTO
            {
                Resultado = Resultado20ConControl()
            }), "Un 20 % de los clientes");
        }

        private static ResultadoRecordatorioReposicionDTO Resultado20ConControl()
        {
            var resultado = new ResultadoRecordatorioReposicionDTO { Fecha = HOY, HistorialDesde = HOY.AddMonths(-24), PorcentajeGrupoControl = 20 };
            resultado.GrupoControl.Add(new RecordatorioReposicionClienteDTO { Cliente = "1", Email = "x@x.es", GrupoControl = true });
            return resultado;
        }

        #endregion
    }
}
