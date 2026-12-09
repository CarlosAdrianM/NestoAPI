using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1616 (María José, Carlos 09/12/26): pedido 932460, de prepago, prometido el jueves 03/12 y pagado por enlace el viernes 04/12 a
    /// las 14:05. La pasada del sábado 05/12 lo registró como «sigue sin salir… Es de prepago: compruebe que está pagado» y el miércoles 09/12
    /// (tras el puente), con todo ya en el picking de la mañana, el correo de las 10:00 se lo mandó a la vendedora. Ni lo uno ni lo otro.
    /// </summary>
    [TestClass]
    public class PromesaRiesgoEnPreparacionTests
    {
        private const int PEDIDO = 932460;
        private static readonly DateTime JUEVES_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime VIERNES_04 = new DateTime(2026, 12, 4);
        private static readonly DateTime MIERCOLES_09 = new DateTime(2026, 12, 9);

        private RepositorioPromesaRiesgoEnMemoria repositorio;
        private IServicioFechaEntregaAgencia fechas;
        private IAvisadorPromesaRiesgo avisador;
        private FechaEntregaAgenciaDTO calculoActual;
        private DateTime reloj;
        private readonly HashSet<DateTime> festivos = new HashSet<DateTime> { new DateTime(2026, 12, 7), new DateTime(2026, 12, 8) };

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioPromesaRiesgoEnMemoria();
            repositorio.Pedidos[PEDIDO] = (JUEVES_03, new List<string> { "42485" });
            fechas = A.Fake<IServicioFechaEntregaAgencia>();
            A.CallTo(() => fechas.CalcularPedido(A<string>._, A<int>._)).ReturnsLazily(() => Task.FromResult(calculoActual));
            avisador = A.Fake<IAvisadorPromesaRiesgo>();
            A.CallTo(() => avisador.Preparar(A<RiesgoPromesa>._, A<bool>._))
                .ReturnsLazily((RiesgoPromesa r, bool e) => new AvisoPromesaRiesgo { Riesgo = r, Empeora = e });
            A.CallTo(() => avisador.AvisarCampana(A<AvisoPromesaRiesgo>._)).Returns(Task.FromResult(1));
        }

        private bool EsFestivo(DateTime d) => d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday || festivos.Contains(d.Date);

        private ServicioPromesaRiesgo Servicio() => new ServicioPromesaRiesgo(repositorio, fechas, avisador, () => reloj,
            () => ModoAvisoPromesaRiesgo.Activo, _ => { }, EsFestivo, () => true);

        private static PartidaFechaEntregaAgenciaDTO Partida(string origen, string producto, DateTime sale) =>
            new PartidaFechaEntregaAgenciaDTO { Origen = origen, Producto = producto, Unidades = 1, PuedeSalirEl = sale };

        private static FechaEntregaAgenciaDTO TodoEnAlgete(DateTime sale) => new FechaEntregaAgenciaDTO
        {
            FechaEntregaAgencia = sale,
            Desglose = new List<PartidaFechaEntregaAgenciaDTO>
            {
                Partida(PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE, "42485", sale),
                Partida(PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE, "17404", sale)
            }
        };

        private static FechaEntregaAgenciaDTO TodoEnPicking(DateTime hoy) => new FechaEntregaAgenciaDTO
        {
            FechaEntregaAgencia = hoy,
            Motivo = "Lo que ya tiene picking sale hoy.",
            Desglose = new List<PartidaFechaEntregaAgenciaDTO>
            {
                Partida(PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING, "42485", hoy),
                Partida(PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING, "17404", hoy)
            }
        };

        private static TextosPromesaRiesgo.CausasSinSalir Pagado() => new TextosPromesaRiesgo.CausasSinSalir
        {
            Prepago = true,
            ImportePrepagos = 178.20M,
            ImportePendiente = 178.20M,
            PagadoEl = new DateTime(2026, 12, 4, 14, 5, 0)
        };

        // ------------------------------------------------------------------ (a) el prepago

        [TestMethod]
        public void PrepagoCubierto_ConLosPrepagosQueCubrenLoPendiente()
        {
            Assert.IsTrue(Pagado().PrepagoCubierto);
            Assert.IsTrue(new TextosPromesaRiesgo.CausasSinSalir { Prepago = true, ImportePrepagos = 178.00M, ImportePendiente = 178.20M }.PrepagoCubierto,
                "el mismo descuadre de 0,25 € que el picking");
            Assert.IsFalse(new TextosPromesaRiesgo.CausasSinSalir { Prepago = true, ImportePrepagos = 100M, ImportePendiente = 178.20M }.PrepagoCubierto);
            Assert.IsFalse(new TextosPromesaRiesgo.CausasSinSalir { Prepago = true, ImportePrepagos = 0M, ImportePendiente = 0M }.PrepagoCubierto,
                "sin prepagos no hay nada pagado");
            Assert.IsFalse(new TextosPromesaRiesgo.CausasSinSalir { Prepago = false, ImportePrepagos = 500M, ImportePendiente = 100M }.PrepagoCubierto,
                "no es de prepago");
        }

        [TestMethod]
        public void SigueSinSalir_PrepagoPagado_NoPideComprobarElPagoYDiceCuandoSePago()
        {
            string texto = TextosPromesaRiesgo.SigueSinSalir(JUEVES_03, TodoEnAlgete(MIERCOLES_09), Pagado(), new DateTime(2026, 12, 5));

            Console.WriteLine(texto);
            Assert.AreEqual("Está todo en Algete desde el jueves 03/12 y sigue sin salir. Está pagado (el viernes 04/12). " +
                "Revise el pedido (retenido, fecha de entrega…).", texto);
        }

        [TestMethod]
        public void SigueSinSalir_PrepagoSinCubrir_SiguePidiendoComprobarElPago()
        {
            var sinCubrir = new TextosPromesaRiesgo.CausasSinSalir { Prepago = true, ImportePrepagos = 50M, ImportePendiente = 178.20M };

            string texto = TextosPromesaRiesgo.SigueSinSalir(JUEVES_03, TodoEnAlgete(MIERCOLES_09), sinCubrir, new DateTime(2026, 12, 5));

            Assert.AreEqual("Está todo en Algete desde el jueves 03/12 y sigue sin salir. Es de prepago: compruebe que está pagado. Revise el pedido.", texto);
        }

        [TestMethod]
        public void SigueSinSalir_PagadoYRetenidoPorFalta_NombraLaFaltaYNoElPago()
        {
            TextosPromesaRiesgo.CausasSinSalir causas = Pagado();
            causas.RetenidoPorFalta = true;
            causas.PagadoEl = null;

            string texto = TextosPromesaRiesgo.SigueSinSalir(JUEVES_03, TodoEnAlgete(MIERCOLES_09), causas, new DateTime(2026, 12, 5));

            Assert.AreEqual("Está todo en Algete desde el jueves 03/12 y sigue sin salir. Está pagado. " +
                "Está retenido por una falta, esperando la decisión del vendedor. Revise el pedido.", texto);
        }

        [TestMethod]
        public void SqlCausasSinSalir_TraeLoQueHaceFaltaParaSaberSiEstaPagado()
        {
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_CAUSAS_SIN_SALIR, "AS ImportePrepagos");
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_CAUSAS_SIN_SALIR, "AS ImportePendiente");
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_CAUSAS_SIN_SALIR, "AS PagadoEl");
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_CAUSAS_SIN_SALIR, "Factura IS NULL");
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_CAUSAS_SIN_SALIR, "COL_LENGTH('dbo.Prepagos', 'FechaCobro')");
        }

        // ------------------------------------------------------------------ (b) en preparación

        [TestMethod]
        public void EnPreparacion_SoloSiTodoLoPendienteEstaEnElPicking()
        {
            Assert.IsTrue(ReglaPedidoEnPreparacion.EstaEnPreparacion(TodoEnPicking(MIERCOLES_09)));
            Assert.IsFalse(ReglaPedidoEnPreparacion.EstaEnPreparacion(TodoEnAlgete(MIERCOLES_09)));
            var aMedias = TodoEnPicking(MIERCOLES_09);
            aMedias.Desglose.Add(Partida(PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR, "38409", new DateTime(2026, 12, 21)));
            Assert.IsFalse(ReglaPedidoEnPreparacion.EstaEnPreparacion(aMedias), "queda algo sin picking (una falta): puede haber algo que hacer");
            Assert.IsFalse(ReglaPedidoEnPreparacion.EstaEnPreparacion(new FechaEntregaAgenciaDTO { FechaEntregaAgencia = MIERCOLES_09 }));
            Assert.IsFalse(ReglaPedidoEnPreparacion.EstaEnPreparacion(null));
        }

        [TestMethod]
        public void Evaluador_SinFilaYEnPreparacion_NoHaceNada()
        {
            Assert.AreEqual(AccionPromesaRiesgo.Nada, EvaluadorPromesaRiesgo.Decidir(JUEVES_03, TodoEnPicking(MIERCOLES_09), true, null).Accion);
        }

        [TestMethod]
        public void Evaluador_SigueSinSalirYEnPreparacion_SeResuelveSinRuido()
        {
            var registrado = new RiesgoPromesa { Id = 1, FechaPrometida = JUEVES_03, FechaNueva = VIERNES_04, TodoListoDesde = JUEVES_03 };

            DecisionPromesaRiesgo decision = EvaluadorPromesaRiesgo.Decidir(JUEVES_03, TodoEnPicking(MIERCOLES_09), true, registrado);

            Assert.AreEqual(AccionPromesaRiesgo.Resolver, decision.Accion);
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_EN_PREPARACION, decision.MotivoResolucion);
            Assert.AreEqual(AccionPromesaRiesgo.Nada, decision.AccionTrasRenegociar);
        }

        [TestMethod]
        public void Evaluador_RiesgoAvisadoQueLlegaYYaEstaEnElPicking_BuenaNoticiaSinObservar()
        {
            // El riesgo normal (faltaba algo) conserva su buena noticia; lo que cambia es que no se queda observando un pedido en el picking.
            var registrado = new RiesgoPromesa { Id = 1, FechaPrometida = JUEVES_03, FechaNueva = VIERNES_04, AvisadoCampana = JUEVES_03 };

            DecisionPromesaRiesgo decision = EvaluadorPromesaRiesgo.Decidir(JUEVES_03, TodoEnPicking(MIERCOLES_09), true, registrado);

            Assert.AreEqual(AccionPromesaRiesgo.YaLlego, decision.Accion);
            Assert.AreEqual(AccionPromesaRiesgo.Nada, decision.AccionTrasRenegociar);
        }

        [TestMethod]
        public void Evaluador_EnObservacionYEnPreparacion_SeResuelve()
        {
            var observado = new RiesgoPromesa { Id = 1, FechaPrometida = JUEVES_03, FechaNueva = VIERNES_04, TodoListoDesde = JUEVES_03, EnObservacion = true };

            DecisionPromesaRiesgo decision = EvaluadorPromesaRiesgo.Decidir(JUEVES_03, TodoEnPicking(MIERCOLES_09), true, observado, observacionVencida: true);

            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_EN_PREPARACION, decision.MotivoResolucion, "aunque haya vencido la observación");
        }

        [TestMethod]
        public async Task Pedido932460_PagadoYEnElPickingDelMiercoles_NoVaEnElCorreoDeLas10()
        {
            repositorio.CausasSinSalir = Pagado();
            // Jueves 03/12 por la tarde: todo en Algete, sale el viernes (va tarde): en observación.
            reloj = new DateTime(2026, 12, 3, 17, 0, 0);
            calculoActual = TodoEnAlgete(VIERNES_04);
            ResultadoPromesaRiesgo jueves = await Servicio().ProcesarEvento(new EventoPromesaRiesgo
            {
                Empresa = "1", Descripcion = "movimiento de stock", Productos = new List<string> { "42485" }
            });
            // Sábado 05/12, pasada nocturna: el viernes entero sin salir → «sigue sin salir», ya sin pedir que compruebe el pago.
            reloj = new DateTime(2026, 12, 5, 5, 40, 0);
            calculoActual = TodoEnAlgete(MIERCOLES_09);
            ResultadoPromesaRiesgo sabado = await Servicio().PasadaNocturna("1");
            string motivoSabado = repositorio.Filas.Single().Motivo;

            // Miércoles 09/12 a las 10:00 (tras el puente): Almacén ya sacó el picking por la mañana. Revisión y correo, como el job.
            reloj = new DateTime(2026, 12, 9, 10, 0, 0);
            calculoActual = TodoEnPicking(MIERCOLES_09);
            DateTime inicio = reloj;
            ResultadoPromesaRiesgo revision = await Servicio().RevisarAntesDelCorreo("1");
            int correo = await PromesaRiesgoJobsService.CorreoResumen(repositorio, avisador, () => reloj, () => ModoAvisoPromesaRiesgo.Activo, "1",
                r => ReglaCorreoPromesaRiesgo.PuedeIr(r, revision.PedidosRevisados, inicio));

            Console.WriteLine(motivoSabado);
            Assert.AreEqual(1, jueves.Observados);
            Assert.AreEqual(1, sabado.SiguenSinSalir);
            Assert.IsFalse(motivoSabado.Contains("compruebe que está pagado"), motivoSabado);
            StringAssert.Contains(motivoSabado, "Está pagado (el viernes 04/12).");
            Assert.AreEqual(0, correo, "en preparación: la vendedora no tiene nada que hacer");
            RiesgoPromesa fila = repositorio.Filas.Single();
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_EN_PREPARACION, fila.MotivoResolucion);
            A.CallTo(() => avisador.EnviarCorreos(A<IEnumerable<AvisoPromesaRiesgo>>._, A<bool>._)).MustNotHaveHappened();
        }
    }
}
