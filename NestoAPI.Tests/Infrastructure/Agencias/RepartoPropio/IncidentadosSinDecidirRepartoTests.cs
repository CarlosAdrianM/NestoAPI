using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Sugerencia 1701, corte 2: aviso a Almacén de los incidentados de la 14 que llevan 2 días laborables sin decidir y con todos sus bultos
    /// de vuelta. Uno por envío y nunca repetido, todos en un aviso.
    /// </summary>
    [TestClass]
    public class IncidentadosSinDecidirRepartoTests
    {
        // Miércoles 16/12/26 a las 9:25
        private static readonly DateTime AHORA = new DateTime(2026, 12, 16, 9, 25, 0);
        private static readonly DateTime LUNES = new DateTime(2026, 12, 14, 18, 30, 0);
        private static readonly Func<DateTime, bool> SIN_FESTIVOS = _ => false;

        private static IncidentadoRepartoLeido Leido(int numero, DateTime desde, short bultos = 1, int envioNuevo = 0)
            => new IncidentadoRepartoLeido { Numero = numero, Empresa = "1", Pedido = 931000 + numero % 100, Bultos = bultos, Nombre = "Peluquería Ana  ", Desde = desde, TieneEnvioNuevo = envioNuevo };

        private static BultoCierreReparto Bulto(int envio, int n, string situacion)
            => new BultoCierreReparto { Codigo = CodigoBultoFurgoneta.CodigoRp(envio, n), Bulto = n, Situacion = situacion, Texto = "x" };

        private static CandidatoAvisoIncidentado Candidato(int numero, DateTime desde, params string[] situaciones)
            => new CandidatoAvisoIncidentado
            {
                Envio = Leido(numero, desde, (short)situaciones.Length),
                Bultos = situaciones.Select((s, i) => Bulto(numero, i + 1, s)).ToList()
            };

        // ================================================================ la regla

        [TestMethod]
        public void DiaDeAviso_DosLaborablesSinFinDeSemanaNiFestivos()
        {
            Assert.AreEqual(new DateTime(2026, 12, 16), ReglaIncidentadosSinDecidir.DiaDeAviso(LUNES, SIN_FESTIVOS));
            // Viernes → martes
            Assert.AreEqual(new DateTime(2026, 12, 15), ReglaIncidentadosSinDecidir.DiaDeAviso(new DateTime(2026, 12, 11, 12, 0, 0), SIN_FESTIVOS));
            // Con el martes festivo, el lunes → jueves
            Assert.AreEqual(new DateTime(2026, 12, 17), ReglaIncidentadosSinDecidir.DiaDeAviso(LUNES, d => d == new DateTime(2026, 12, 15)));
        }

        [TestMethod]
        public void ParaAvisar_ConLosDosLaborablesYTodoEnElAlmacen_Si()
        {
            List<CandidatoAvisoIncidentado> r = ReglaIncidentadosSinDecidir.ParaAvisar(new[] { Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN, SituacionesBultoCierre.EN_ALMACEN) },
                AHORA, SIN_FESTIVOS, new HashSet<string>());

            Assert.AreEqual(251500, r.Single().Envio.Numero);
        }

        [TestMethod]
        public void ParaAvisar_AntesDeLosDosLaborables_No()
        {
            Assert.AreEqual(0, ReglaIncidentadosSinDecidir.ParaAvisar(new[] { Candidato(251500, LUNES.AddDays(1), SituacionesBultoCierre.EN_ALMACEN) },
                AHORA, SIN_FESTIVOS, null).Count);
        }

        [TestMethod]
        public void ParaAvisar_UnBultoSinLocalizarOEnFurgoneta_No()
        {
            Assert.AreEqual(0, ReglaIncidentadosSinDecidir.ParaAvisar(new[]
            {
                Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN, SituacionesBultoCierre.SIN_LECTURAS),
                Candidato(251501, LUNES, SituacionesBultoCierre.EN_FURGONETA)
            }, AHORA, SIN_FESTIVOS, null).Count);
        }

        [TestMethod]
        public void ParaAvisar_ConDecisionONota_No()
        {
            CandidatoAvisoIncidentado conDecision = Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            conDecision.TieneDecision = true;
            CandidatoAvisoIncidentado recogida = Candidato(251502, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            recogida.TipoNota = TiposNotaEntrega.RECOGIDA;
            CandidatoAvisoIncidentado cobro = Candidato(251503, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            cobro.TipoNota = TiposNotaEntrega.COBRO;
            CandidatoAvisoIncidentado entrega = Candidato(251504, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            entrega.TipoNota = TiposNotaEntrega.ENTREGA;

            List<CandidatoAvisoIncidentado> r = ReglaIncidentadosSinDecidir.ParaAvisar(new[] { conDecision, recogida, cobro, entrega }, AHORA, SIN_FESTIVOS, null);

            Assert.AreEqual(251504, r.Single().Envio.Numero);
        }

        // Si el envío nuevo lo sustituyera sin dudas, el viejo ya no estaría incidentado: sin este aviso, el dudoso se quedaba ahí para siempre.
        [TestMethod]
        public void ParaAvisar_ConEnvioNuevoQueNoLoHaCerrado_SeAvisaYSeDice()
        {
            CandidatoAvisoIncidentado conNuevo = Candidato(251501, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            conNuevo.Envio.TieneEnvioNuevo = 1;

            List<CandidatoAvisoIncidentado> r = ReglaIncidentadosSinDecidir.ParaAvisar(new[] { conNuevo }, AHORA, SIN_FESTIVOS, null);

            Assert.AreEqual(251501, r.Single().Envio.Numero);
            StringAssert.Contains(ReglaIncidentadosSinDecidir.Cuerpo(r), "1 bulto, el pedido tiene otro envío posterior)");
        }

        [TestMethod]
        public void ParaAvisar_YaAvisado_NoSeRepite_PeroSiVuelveAEstarIncidentadoOtroDiaSi()
        {
            CandidatoAvisoIncidentado c = Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN);
            var avisados = new HashSet<string> { ReglaIncidentadosSinDecidir.Clave(c.Envio) };
            Assert.AreEqual("251500|202612141830", ReglaIncidentadosSinDecidir.Clave(c.Envio));

            Assert.AreEqual(0, ReglaIncidentadosSinDecidir.ParaAvisar(new[] { c }, AHORA, SIN_FESTIVOS, avisados).Count);

            c.Envio.Desde = LUNES.AddDays(-7);
            Assert.AreEqual(1, ReglaIncidentadosSinDecidir.ParaAvisar(new[] { c }, AHORA, SIN_FESTIVOS, avisados).Count);
        }

        [TestMethod]
        public void Notificacion_UnoOVarios_TextoDeUstedYLosEnvios()
        {
            NotificacionPushDTO uno = ReglaIncidentadosSinDecidir.Notificacion(new[] { Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN) });
            StringAssert.StartsWith(uno.Titulo, "Un envío del reparto propio");
            StringAssert.Contains(uno.Cuerpo, "251500 (pedido 931000, Peluquería Ana, incidentado el 14/12, 1 bulto)");
            StringAssert.Contains(uno.Cuerpo, "Decídalo en Agencias");
            Assert.AreEqual("251500", uno.Datos["envios"]);

            NotificacionPushDTO dos = ReglaIncidentadosSinDecidir.Notificacion(new[]
            {
                Candidato(251500, LUNES, SituacionesBultoCierre.EN_ALMACEN),
                Candidato(251501, LUNES, SituacionesBultoCierre.EN_ALMACEN, SituacionesBultoCierre.EN_ALMACEN)
            });
            StringAssert.StartsWith(dos.Titulo, "2 envíos");
            StringAssert.Contains(dos.Cuerpo, "2 bultos");
            Assert.AreEqual("251500,251501", dos.Datos["envios"]);
        }

        // ================================================================ el job

        private sealed class RepoFalso : IRepositorioIncidentadosSinDecidir
        {
            public string Interruptor { get; set; }
            public List<IncidentadoRepartoLeido> Incidentados { get; } = new List<IncidentadoRepartoLeido>();
            public HashSet<int> Decisiones { get; } = new HashSet<int>();
            public List<MovimientoBultoReparto> Historia { get; } = new List<MovimientoBultoReparto>();
            public HashSet<string> Avisados { get; } = new HashSet<string>();
            public bool SinTablas { get; set; }
            public bool BultosIlegibles { get; set; }
            public List<string> Marcados { get; } = new List<string>();

            public string LeerInterruptor() => Interruptor;
            public Task<List<IncidentadoRepartoLeido>> LeerIncidentados() => Task.FromResult(Incidentados.ToList());
            public Task<HashSet<int>> ConDecision(IReadOnlyCollection<int> envios) => Task.FromResult(new HashSet<int>(Decisiones.Where(envios.Contains)));

            public Task<LecturaBultosCierre> LeerBultos(IReadOnlyCollection<int> envios)
            {
                if (BultosIlegibles)
                {
                    throw new InvalidOperationException("Tiempo de espera agotado");
                }
                return Task.FromResult(SinTablas ? null : new LecturaBultosCierre { Historia = Historia.ToList(), Cargas = new List<CargaBultoReparto>() });
            }

            public Task<string> TipoNota(int pedido) => Task.FromResult<string>(null);
            public Task<HashSet<string>> YaAvisados(DateTime desde) => Task.FromResult(new HashSet<string>(Avisados));

            public Task MarcarAvisados(IEnumerable<string> claves, string texto)
            {
                Marcados.AddRange(claves);
                return Task.CompletedTask;
            }
        }

        private static void Descargado(RepoFalso repo, int envio, int bulto)
        {
            repo.Historia.Add(new MovimientoBultoReparto { Codigo = CodigoBultoFurgoneta.CodigoRp(envio, bulto), TipoCodigo = CodigoBultoFurgoneta.RP, EnvioId = envio, Bulto = bulto, Tipo = TiposMovimientoBulto.CARGADO, Usuario = "m", FechaHora = LUNES.AddHours(-9), FechaRegistro = LUNES.AddHours(-9) });
            repo.Historia.Add(new MovimientoBultoReparto { Codigo = CodigoBultoFurgoneta.CodigoRp(envio, bulto), TipoCodigo = CodigoBultoFurgoneta.RP, EnvioId = envio, Bulto = bulto, Tipo = TiposMovimientoBulto.DESCARGADO, Usuario = "m", FechaHora = LUNES, FechaRegistro = LUNES });
        }

        private static (AvisoIncidentadosSinDecidirJobsService Job, IServicioNotificacionesPush Push, List<Exception> Errores) Job(RepoFalso repo, List<string> almacen = null)
        {
            var push = A.Fake<IServicioNotificacionesPush>();
            var errores = new List<Exception>();
            return (new AvisoIncidentadosSinDecidirJobsService(repo, SIN_FESTIVOS, () => push, _ => almacen ?? new List<string> { "Andre", "Miguel" }, errores.Add), push, errores);
        }

        private static RepoFalso DosParaAvisarYUnoNo()
        {
            var repo = new RepoFalso();
            repo.Incidentados.Add(Leido(251500, LUNES));
            repo.Incidentados.Add(Leido(251501, LUNES.AddDays(-3), bultos: 2));
            repo.Incidentados.Add(Leido(251502, LUNES)); // con decisión
            repo.Decisiones.Add(251502);
            Descargado(repo, 251500, 1);
            Descargado(repo, 251501, 1);
            Descargado(repo, 251501, 2);
            Descargado(repo, 251502, 1);
            return repo;
        }

        [TestMethod]
        public async Task Job_UnSoloAvisoConTodosYApuntaCadaEnvio()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, _) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            Assert.IsTrue(r.Avisado);
            CollectionAssert.AreEqual(new List<int> { 251501, 251500 }, r.Envios); // el más antiguo primero
            Assert.AreEqual(2, r.Avisados);
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(A<string>._, Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Datos["envios"] == "251501,251500"))).MustHaveHappenedTwiceExactly();
            CollectionAssert.AreEquivalent(new[] { "251500|202612141830", "251501|202612111830" }, repo.Marcados);
        }

        [TestMethod]
        public async Task Job_YaAvisados_NoSeRepite()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            repo.Avisados.Add("251500|202612141830");
            repo.Avisados.Add("251501|202612111830");
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, _) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            Assert.IsFalse(r.Avisado);
            A.CallTo(push).MustNotHaveHappened();
            Assert.AreEqual(0, repo.Marcados.Count);
        }

        [TestMethod]
        public async Task Job_Apagado_NoLeeNada()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            repo.Interruptor = "0";
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, _) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            Assert.IsFalse(r.Avisado);
            StringAssert.Contains(r.Motivo, ReglaIncidentadosSinDecidir.PARAMETRO);
            A.CallTo(push).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_FinDeSemanaOFestivo_NoAvisa()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, _) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(new DateTime(2026, 12, 19, 9, 25, 0));

            Assert.IsFalse(r.Avisado);
            A.CallTo(push).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_FallaLaLecturaDeLosBultos_NoAvisaNiLanza()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            repo.BultosIlegibles = true;
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, List<Exception> errores) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            Assert.IsFalse(r.Avisado);
            Assert.AreEqual(1, errores.Count);
            A.CallTo(push).MustNotHaveHappened();
            Assert.AreEqual(0, repo.Marcados.Count);
        }

        [TestMethod]
        public async Task Job_SinTablasDeLaFurgoneta_NoAvisa()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            repo.SinTablas = true;
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, _) = Job(repo);

            Assert.IsFalse((await job.EjecutarAsync(AHORA)).Avisado);
            A.CallTo(push).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_NadieDeAlmacenRecibe_NoSeApuntaParaReintentarManana()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            (AvisoIncidentadosSinDecidirJobsService job, IServicioNotificacionesPush push, List<Exception> errores) = Job(repo);
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).Throws(new InvalidOperationException("sin buzón"));

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            Assert.IsFalse(r.Avisado);
            Assert.AreEqual(0, repo.Marcados.Count);
            Assert.AreEqual(2, errores.Count);
        }

        [TestMethod]
        public async Task Job_UnBultoQueNoHaVuelto_NoSeAvisaEseEnvio()
        {
            RepoFalso repo = DosParaAvisarYUnoNo();
            repo.Historia.RemoveAll(m => m.Codigo == "RP251501-2" && m.Tipo == TiposMovimientoBulto.DESCARGADO);
            (AvisoIncidentadosSinDecidirJobsService job, _, _) = Job(repo);

            ResultadoAvisoIncidentadosSinDecidir r = await job.EjecutarAsync(AHORA);

            CollectionAssert.AreEqual(new List<int> { 251500 }, r.Envios);
        }
    }
}
