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
    /// Carlos (01/12/26, «Esperar a la reposición»): la mitad de los avisos de la promesa en riesgo (NestoAPI#693) se resolvían solos en unas
    /// horas. Martes 01/12 a las 09:14, pedido 932144 (prometido el miércoles 02/12): «Faltan 2 productos: 37569 viene de Alcobendas
    /// (miércoles 02/12) y 37582 viene de Reina (miércoles 02/12). Sale el jueves 03/12 (seguro). Va todo junto.» → campana; a las 11:15
    /// «Vuelve a cumplir la fecha prometida». Pedido 932183 (09:15), igual con 1 de Alcobendas y 1 de Reina, resuelto a las 11:29 al
    /// contabilizarse la reposición 81742. Ahora, si TODO lo que falta viene en la reposición de hoy o del siguiente laborable, se espera
    /// (fila en observación, sin aviso) y solo se avisa si al recalcular ya no basta con ella.
    /// </summary>
    [TestClass]
    public class PromesaRiesgoEsperarReposicionTests
    {
        private static readonly DateTime MARTES_01 = new DateTime(2026, 12, 1);
        private static readonly DateTime MIERCOLES_02 = new DateTime(2026, 12, 2);
        private static readonly DateTime JUEVES_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime VIERNES_04 = new DateTime(2026, 12, 4);
        private static readonly DateTime LUNES_07 = new DateTime(2026, 12, 7);
        private static readonly DateTime A_LAS_0914 = new DateTime(2026, 12, 1, 9, 14, 0);
        private static readonly DateTime A_LAS_1115 = new DateTime(2026, 12, 1, 11, 15, 0);
        private const int PEDIDO = 932144;

        private RepositorioPromesaRiesgoEnMemoria repositorio;
        private IServicioFechaEntregaAgencia fechas;
        private IAvisadorPromesaRiesgo avisador;
        private FechaEntregaAgenciaDTO calculoActual;
        private DateTime reloj;
        private bool esperar;
        private readonly HashSet<DateTime> festivos = new HashSet<DateTime>();

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioPromesaRiesgoEnMemoria();
            repositorio.Pedidos[PEDIDO] = (MIERCOLES_02, new List<string> { "37569", "37582", "11111" });
            fechas = A.Fake<IServicioFechaEntregaAgencia>();
            A.CallTo(() => fechas.CalcularPedido(A<string>._, A<int>._)).ReturnsLazily(() => Task.FromResult(calculoActual));
            avisador = A.Fake<IAvisadorPromesaRiesgo>();
            A.CallTo(() => avisador.Preparar(A<RiesgoPromesa>._, A<bool>._))
                .ReturnsLazily((RiesgoPromesa r, bool e) => new AvisoPromesaRiesgo { Riesgo = r, Empeora = e, Cliente = "15191" });
            A.CallTo(() => avisador.AvisarCampana(A<AvisoPromesaRiesgo>._)).Returns(Task.FromResult(3));
            reloj = A_LAS_0914;
            esperar = true;
        }

        [TestCleanup]
        public void Limpiar() => InterruptorAvisoPromesaRiesgo.LeerAjuste = null;

        private bool EsFestivo(DateTime d) => d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday || festivos.Contains(d.Date);

        private ServicioPromesaRiesgo Servicio() => new ServicioPromesaRiesgo(repositorio, fechas, avisador, () => reloj,
            () => ModoAvisoPromesaRiesgo.Activo, _ => { }, EsFestivo, () => esperar);

        private static EventoPromesaRiesgo Evento(string descripcion) =>
            new EventoPromesaRiesgo { Empresa = "1", Descripcion = descripcion, Productos = new List<string> { "37569", "37582" } };

        // ------------------------------------------------------------------ cálculos del motor

        private static PartidaFechaEntregaAgenciaDTO Algete(DateTime sale) => new PartidaFechaEntregaAgenciaDTO
        { Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE, Producto = "11111", Unidades = 2, PuedeSalirEl = sale };

        private static PartidaFechaEntregaAgenciaDTO DeTienda(string producto, string tienda, DateTime llega, DateTime sale) => new PartidaFechaEntregaAgenciaDTO
        {
            Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, Producto = producto, Unidades = 1, Tienda = tienda,
            LlegaAAlgete = llega.Date.AddHours(13.5), PuedeSalirEl = sale
        };

        private static PartidaFechaEntregaAgenciaDTO DeCamino(string producto, int traspaso, DateTime sale) => new PartidaFechaEntregaAgenciaDTO
        {
            Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO, Producto = producto, Unidades = 1, TraspasoEnCamino = traspaso,
            TiendaEnCamino = "ALC", PuedeSalirEl = sale
        };

        private static FechaEntregaAgenciaDTO Calculo(DateTime? fecha, params PartidaFechaEntregaAgenciaDTO[] partidas) => new FechaEntregaAgenciaDTO
        {
            FechaEntregaAgencia = fecha,
            EntregaCompleta = fecha,
            Aplica = FechaEntregaAgenciaDTO.APLICA_COMPLETA,
            Motivo = "Modo de servicio «Todo junto».",
            Desglose = partidas.ToList()
        };

        /// <summary>Pedido 932144 a las 09:14: 37569 de Alcobendas y 37582 de Reina, las dos llegan el miércoles 02/12; sale el jueves 03/12.</summary>
        private static FechaEntregaAgenciaDTO Ejemplo932144() => Calculo(JUEVES_03,
            Algete(MARTES_01), DeTienda("37569", "ALC", MIERCOLES_02, JUEVES_03), DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03));

        private static FechaEntregaAgenciaDTO CumpleElMiercoles() => Calculo(MIERCOLES_02,
            Algete(MARTES_01), new PartidaFechaEntregaAgenciaDTO { Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE, Producto = "37569", Unidades = 1, PuedeSalirEl = MIERCOLES_02 },
            new PartidaFechaEntregaAgenciaDTO { Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE, Producto = "37582", Unidades = 1, PuedeSalirEl = MIERCOLES_02 });

        private void NoSeHaAvisadoANadie() => A.CallTo(() => avisador.AvisarCampana(A<AvisoPromesaRiesgo>._)).MustNotHaveHappened();

        // ------------------------------------------------------------------ la regla pura

        [TestMethod]
        public void Regla_Ejemplo932144_TodoDeTiendasManana_SoloFaltaLaReposicion()
        {
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, Ejemplo932144(), MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Regla_Ejemplo932183_UnaDeCaminoYOtraDeReina_SoloFaltaLaReposicion()
        {
            FechaEntregaAgenciaDTO calculo = Calculo(JUEVES_03, Algete(MARTES_01), DeCamino("37569", 81742, JUEVES_03),
                DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03));
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, calculo, MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Regla_ReposicionDeHoy_Vale_YLaDePasadoManana_No()
        {
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(MARTES_01,
                Calculo(MIERCOLES_02, DeTienda("37569", "ALC", MARTES_01, MIERCOLES_02)), MARTES_01, EsFestivo));
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02,
                Calculo(VIERNES_04, DeTienda("37569", "ALC", JUEVES_03, VIERNES_04)), MARTES_01, EsFestivo), "pasado mañana ya no es «la siguiente»");
        }

        [TestMethod]
        public void Regla_ElViernes_LaDelLunesEsLaSiguiente_YConElLunesFestivoLaDelMartes()
        {
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(VIERNES_04,
                Calculo(LUNES_07.AddDays(1), DeTienda("37569", "REI", LUNES_07, LUNES_07.AddDays(1))), VIERNES_04, EsFestivo));
            festivos.Add(LUNES_07);
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(VIERNES_04,
                Calculo(LUNES_07.AddDays(2), DeTienda("37569", "REI", LUNES_07.AddDays(1), LUNES_07.AddDays(2))), VIERNES_04, EsFestivo));
        }

        [TestMethod]
        public void Regla_FaltaAlgoDelProveedorAdemas_NoBastaConLaReposicion()
        {
            FechaEntregaAgenciaDTO calculo = Ejemplo932144();
            calculo.Desglose.Add(new PartidaFechaEntregaAgenciaDTO
            {
                Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR, Producto = "22222", Unidades = 1, PuedeSalirEl = JUEVES_03,
                FechaPrevistaProveedor = MIERCOLES_02
            });
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, calculo, MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Regla_ReposicionOrientativa_SinFechaOSinCalendario_NoVale()
        {
            // Orientativa: la tienda sin fecha de reposición, con una estimación que no es un compromiso
            FechaEntregaAgenciaDTO orientativa = Calculo(JUEVES_03, DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03),
                new PartidaFechaEntregaAgenciaDTO
                {
                    Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, Producto = "37569", Unidades = 1, Tienda = "ALC",
                    FechaOrientativa = MIERCOLES_02, Certeza = PartidaFechaEntregaAgenciaDTO.CERTEZA_ORIENTATIVA
                });
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, orientativa, MARTES_01, EsFestivo));
            // Pedido 932041 (03/12/26): si NO va todo junto y el pedido sale el jueves sin esperarla, la orientativa va aparte (no retiene
            // la salida): solo cuenta la de Reina, que llega mañana.
            orientativa.Aplica = FechaEntregaAgenciaDTO.APLICA_PRIMERA;
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, orientativa, MARTES_01, EsFestivo));
            // Aunque traiga fecha, si el motor la da por orientativa no calla el aviso
            FechaEntregaAgenciaDTO marcada = Ejemplo932144();
            marcada.Desglose[1].Certeza = PartidaFechaEntregaAgenciaDTO.CERTEZA_ORIENTATIVA;
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, marcada, MARTES_01, EsFestivo));
            // Sin fecha nueva
            FechaEntregaAgenciaDTO sinFecha = Ejemplo932144();
            sinFecha.FechaEntregaAgencia = null;
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, sinFecha, MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Regla_FechaDeEntregaPosterior_SeAvisaComoSiempre()
        {
            FechaEntregaAgenciaDTO calculo = Ejemplo932144();
            calculo.Motivo = "Tiene fecha de entrega el jueves 03/12/2026. Modo de servicio «Todo junto».";
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MIERCOLES_02, calculo, MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Regla_TodoEnAlgete_NoEsCosaDeLaReposicion()
        {
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(MARTES_01, Calculo(MIERCOLES_02, Algete(MIERCOLES_02)), MARTES_01, EsFestivo));
        }

        [TestMethod]
        public void Interruptor_EncendidoSinClave_YNoLoApaga()
        {
            Assert.IsTrue(InterruptorAvisoPromesaRiesgo.InterpretarEsperarReposicion(null));
            Assert.IsTrue(InterruptorAvisoPromesaRiesgo.InterpretarEsperarReposicion("Sí"));
            Assert.IsFalse(InterruptorAvisoPromesaRiesgo.InterpretarEsperarReposicion(" no "));
            Assert.IsFalse(InterruptorAvisoPromesaRiesgo.InterpretarEsperarReposicion("Apagado"));
            InterruptorAvisoPromesaRiesgo.LeerAjuste = clave => clave == InterruptorAvisoPromesaRiesgo.CLAVE_ESPERAR_REPOSICION ? "No" : null;
            Assert.IsFalse(InterruptorAvisoPromesaRiesgo.EsperarReposicion);
        }

        // ------------------------------------------------------------------ el servicio, con los casos reales

        [TestMethod]
        public async Task Ejemplo932144_NoAvisa_YSeResuelveSinRuido()
        {
            calculoActual = Ejemplo932144();
            ResultadoPromesaRiesgo primero = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));

            NoSeHaAvisadoANadie();
            Assert.AreEqual(1, primero.EsperandoReposicion);
            Assert.AreEqual(0, primero.Registrados);
            RiesgoPromesa fila = repositorio.Filas.Single();
            Assert.IsTrue(fila.EnObservacion);
            Assert.IsNull(fila.TodoListoDesde, "sin TodoListoDesde: espera la reposición, no es la observación de «todo en Algete»");
            Assert.AreEqual(JUEVES_03, fila.FechaNueva);
            StringAssert.Contains(fila.Motivo, "viene de Alcobendas", "guarda la frase de siempre, por si hay que avisar");
            Assert.AreEqual(0, (await repositorio.LeerSinCorreo("1")).Count, "no sale en el correo resumen");

            reloj = A_LAS_1115;
            calculoActual = CumpleElMiercoles();
            ResultadoPromesaRiesgo despues = await Servicio().ProcesarEvento(Evento("reposición terminada"));

            NoSeHaAvisadoANadie();
            Assert.AreEqual(0, despues.Resueltos, "se resuelve sin contarlo como un aviso resuelto");
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_CUMPLE, repositorio.Filas.Single().MotivoResolucion);
            Assert.AreEqual(0, (await repositorio.LeerYaSalenSinCorreo("1", MARTES_01)).Count, "ni buena noticia");
        }

        [TestMethod]
        public async Task Ejemplo932183_DeCaminoYDeReina_NoAvisa_YAlContabilizarLa81742SeResuelve()
        {
            calculoActual = Calculo(JUEVES_03, Algete(MARTES_01), DeTienda("37569", "ALC", MIERCOLES_02, JUEVES_03),
                DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03));
            _ = await Servicio().ProcesarEvento(Evento("pedido 932183 grabado"));
            // Se termina la 81742 de Alcobendas: ya viene de camino, la fecha no cambia
            reloj = new DateTime(2026, 12, 1, 10, 40, 0);
            calculoActual = Calculo(JUEVES_03, Algete(MARTES_01), DeCamino("37569", 81742, JUEVES_03), DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03));
            _ = await Servicio().ProcesarEvento(Evento("reposición 81742 de Alcobendas"));
            NoSeHaAvisadoANadie();
            Assert.IsTrue(repositorio.Filas.Single().EnObservacion);

            reloj = new DateTime(2026, 12, 1, 11, 29, 0);
            calculoActual = CumpleElMiercoles();
            _ = await Servicio().ProcesarEvento(Evento("contabilizada la reposición 81742"));
            NoSeHaAvisadoANadie();
            Assert.IsNotNull(repositorio.Filas.Single().Resuelto);
        }

        [TestMethod]
        public async Task MandanMenos_AlTerminarLaReposicion_SeAvisaConElTextoDeSiempre()
        {
            calculoActual = Ejemplo932144();
            _ = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));

            // Reina manda 0 de 1: la 37582 espera a la reposición del jueves y sale el viernes
            reloj = new DateTime(2026, 12, 2, 10, 5, 0);
            calculoActual = Calculo(VIERNES_04, Algete(MARTES_01), DeCamino("37569", 81742, JUEVES_03), DeTienda("37582", "REI", JUEVES_03, VIERNES_04));
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("reposición 81750 de Reina"));

            Assert.AreEqual(1, resultado.AvisadosCampana);
            RiesgoPromesa aviso = repositorio.Filas.Single(f => f.Resuelto == null);
            Assert.IsFalse(aviso.EnObservacion);
            Assert.AreEqual(VIERNES_04, aviso.FechaNueva);
            StringAssert.Contains(aviso.Motivo, "viene de Reina");
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_FIN_ESPERA_REPOSICION, repositorio.Filas.Single(f => f.Resuelto != null).MotivoResolucion);
            Assert.AreEqual(1, (await repositorio.LeerSinCorreo("1")).Count, "y va en el correo resumen");
        }

        [TestMethod]
        public async Task SigueIgualTrasOtroEvento_NoAvisa()
        {
            calculoActual = Ejemplo932144();
            _ = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            _ = await Servicio().ProcesarEvento(Evento("movimiento de stock"));
            _ = await Servicio().PasadaNocturna("1");
            NoSeHaAvisadoANadie();
            Assert.AreEqual(1, repositorio.Filas.Count);
        }

        [TestMethod]
        public async Task FaltaAlgoDelProveedorAdemas_AvisaEnElActo()
        {
            calculoActual = Ejemplo932144();
            calculoActual.Desglose.Add(new PartidaFechaEntregaAgenciaDTO
            {
                Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR, Producto = "37569", Unidades = 1, PuedeSalirEl = JUEVES_03,
                FechaPrevistaProveedor = MIERCOLES_02
            });
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            Assert.AreEqual(1, resultado.Registrados);
            Assert.AreEqual(1, resultado.AvisadosCampana);
            Assert.IsFalse(repositorio.Filas.Single().EnObservacion);
        }

        [TestMethod]
        public async Task ReposicionSoloOrientativa_AvisaEnElActo()
        {
            calculoActual = Ejemplo932144();
            calculoActual.Desglose[1].Certeza = PartidaFechaEntregaAgenciaDTO.CERTEZA_ORIENTATIVA;
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            Assert.AreEqual(1, resultado.AvisadosCampana);
        }

        [TestMethod]
        public async Task Empeora_ApareceUnCulpableNuevo_Avisa()
        {
            calculoActual = Ejemplo932144();
            _ = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));

            // Otro pedido se lleva el 11111 de Algete: también viene de Reina mañana (misma fecha, pero un culpable nuevo)
            calculoActual = Calculo(JUEVES_03, DeTienda("11111", "REI", MIERCOLES_02, JUEVES_03), DeTienda("37569", "ALC", MIERCOLES_02, JUEVES_03),
                DeTienda("37582", "REI", MIERCOLES_02, JUEVES_03));
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("pedido 932160 grabado"));
            Assert.AreEqual(1, resultado.AvisadosCampana);
        }

        [TestMethod]
        public void Evaluador_EsperandoReposicion_SoloAvisaSiEmpeoraONoBasta()
        {
            var fila = new RiesgoPromesa
            {
                Id = 1, Pedido = PEDIDO, FechaPrometida = MIERCOLES_02, FechaNueva = JUEVES_03, EnObservacion = true,
                CausaOriginal = CausaOriginalPromesaRiesgo.Serializar(new[]
                {
                    new FaltaPromesaRiesgo { Producto = "37569", Unidades = 1 }, new FaltaPromesaRiesgo { Producto = "37582", Unidades = 1 }
                })
            };
            Assert.AreEqual(AccionPromesaRiesgo.Actualizar,
                EvaluadorPromesaRiesgo.Decidir(MIERCOLES_02, Ejemplo932144(), true, fila, soloFaltaReposicion: true).Accion);
            // Más tarde que lo esperado
            FechaEntregaAgenciaDTO masTarde = Calculo(VIERNES_04, DeTienda("37569", "ALC", JUEVES_03, VIERNES_04));
            DecisionPromesaRiesgo tarde = EvaluadorPromesaRiesgo.Decidir(MIERCOLES_02, masTarde, true, fila, soloFaltaReposicion: true);
            Assert.AreEqual(AccionPromesaRiesgo.Resolver, tarde.Accion);
            Assert.AreEqual(AccionPromesaRiesgo.Registrar, tarde.AccionTrasRenegociar);
            // Ya no es solo la reposición
            DecisionPromesaRiesgo noBasta = EvaluadorPromesaRiesgo.Decidir(MIERCOLES_02, Ejemplo932144(), true, fila, soloFaltaReposicion: false);
            Assert.AreEqual(AccionPromesaRiesgo.Registrar, noBasta.AccionTrasRenegociar);
            // Llegó, todo en Algete, pero sigue tarde: la observación de siempre
            DecisionPromesaRiesgo llego = EvaluadorPromesaRiesgo.Decidir(MIERCOLES_02, Calculo(JUEVES_03, Algete(JUEVES_03)), true, fila);
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_LLEGO_REPOSICION, llego.MotivoResolucion);
            Assert.AreEqual(AccionPromesaRiesgo.Observar, llego.AccionTrasRenegociar);
        }

        [TestMethod]
        public async Task LlegaLaReposicionPeroSigueTarde_PasaALaObservacionDeSiempre_SinAviso()
        {
            calculoActual = Ejemplo932144();
            _ = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            reloj = new DateTime(2026, 12, 2, 14, 0, 0);
            calculoActual = Calculo(JUEVES_03, Algete(JUEVES_03));
            _ = await Servicio().ProcesarEvento(Evento("contabilizada la reposición"));
            NoSeHaAvisadoANadie();
            RiesgoPromesa observada = repositorio.Filas.Single(f => f.Resuelto == null);
            Assert.IsTrue(observada.EnObservacion);
            Assert.IsNotNull(observada.TodoListoDesde);
        }

        [TestMethod]
        public async Task InterruptorApagado_ComoHoy_AvisaEnElActo()
        {
            esperar = false;
            calculoActual = Ejemplo932144();
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            Assert.AreEqual(1, resultado.Registrados);
            Assert.AreEqual(1, resultado.AvisadosCampana);
            Assert.AreEqual(0, resultado.EsperandoReposicion);
            Assert.IsFalse(repositorio.Filas.Single().EnObservacion);
        }

        [TestMethod]
        public async Task InterruptorApagadoConUnaFilaEsperando_AvisaEnElSiguienteRecalculo()
        {
            calculoActual = Ejemplo932144();
            _ = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            esperar = false;
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("movimiento de stock"));
            Assert.AreEqual(1, resultado.AvisadosCampana);
        }

        [TestMethod]
        public async Task SinLasColumnasDeLaObservacion_AvisaComoAntes()
        {
            repositorio.ColumnaCausa = false;
            calculoActual = Ejemplo932144();
            ResultadoPromesaRiesgo resultado = await Servicio().ProcesarEvento(Evento("pedido 932150 grabado"));
            Assert.AreEqual(1, resultado.AvisadosCampana);
        }
    }
}
