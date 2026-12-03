using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Pedido 932041 (cliente 24236, «Tras reponer de tiendas», NO todo junto; prometido el jueves 03/12/26). Carlos (03/12/26): «ya tiene
    /// todo picking salvo una línea que tiene que venir del proveedor, o sea, que saldrá hoy y sí se cumplirá la fecha, ¿no? ¿por qué sale en
    /// este listado?». Jueves 03/12 a las 05:40: «Faltan 2 productos: 38409 viene de camino en la reposición 81764 de Reina (viernes 04/12) y
    /// 42276 del proveedor (lunes 21/12). Sin fecha segura (orientativo: martes 22/12).», con fecha nueva viernes 04/12 → correo de las 9:00;
    /// a las 9:05 se lee la caja de la 81764 y a las 9:06 «Vuelve a cumplir la fecha prometida». La fecha la retenía SOLO el 38409 (el modo 3
    /// espera a las tiendas, no al proveedor): el 42276 sale más tarde por su cuenta y no es culpable de la promesa. Con eso, lo único que
    /// faltaba era la reposición y se espera sin avisar (<see cref="ReglaEsperarReposicion"/>). El miércoles 02/12, igual (fila 365): el 38409
    /// venía de Reina el viernes (fecha 09/12) y el 42276 del proveedor; ese día SÍ se avisa (la reposición de Reina caía pasado mañana),
    /// pero solo por el 38409.
    /// </summary>
    [TestClass]
    public class PromesaRiesgoRetieneLaSalidaTests
    {
        private static readonly DateTime MIERCOLES_02 = new DateTime(2026, 12, 2);
        private static readonly DateTime JUEVES_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime VIERNES_04 = new DateTime(2026, 12, 4);
        private static readonly DateTime MIERCOLES_09 = new DateTime(2026, 12, 9);
        private static readonly DateTime LUNES_21 = new DateTime(2026, 12, 21);
        private static readonly DateTime MIERCOLES_02_0914 = new DateTime(2026, 12, 2, 9, 14, 0);
        private static readonly DateTime JUEVES_03_0540 = new DateTime(2026, 12, 3, 5, 40, 0);
        private static readonly DateTime JUEVES_03_0906 = new DateTime(2026, 12, 3, 9, 6, 46);
        private const int PEDIDO = 932041;

        private const string TEXTO_DIA_2 = "Falta 38409 (1 ud.): viene de camino en la reposición 81764 de Reina. Sale el viernes 04/12 (seguro). " +
            "Va aparte, más tarde, y no retrasa el pedido: 42276 (12 uds.) del proveedor (lunes 21/12).";

        // Supuesto (no comprobado en la BD): el lunes 07/12 (traslado de la Constitución en Madrid) y el martes 08/12 son festivos en
        // Algete; es lo que explica la fecha nueva del miércoles 09/12 que dio el motor el 02/12 con la reposición de Reina del viernes.
        private static bool EsFestivo(DateTime dia) => dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday
            || dia.Date == new DateTime(2026, 12, 7) || dia.Date == new DateTime(2026, 12, 8);

        private static bool EsFestivo(DateTime dia, string almacen) => EsFestivo(dia);

        /// <summary>Reina → Algete, llegando el día <paramref name="diaSemana"/> a las 13:30 (después del corte de las 11:00).</summary>
        private static List<ReposicionCalendario> CalendarioReina(byte diaSemana) => new List<ReposicionCalendario>
        {
            new ReposicionCalendario
            {
                Empresa = "1  ", AlmacenOrigen = "REI", AlmacenDestino = "ALG", DiaSemana = diaSemana,
                HoraCierre = new TimeSpan(10, 0, 0), HoraLlegadaHabitual = new TimeSpan(13, 30, 0), Activo = true
            }
        };

        /// <summary>Lo que está en Algete (el resto del pedido) y el 42276: 24 de 36 en Algete y 12 con el pedido al proveedor del lunes 21/12 (a más de 15 días).</summary>
        private static List<LineaFechaEntregaAgencia> LineasComunes() => new List<LineaFechaEntregaAgencia>
        {
            new LineaFechaEntregaAgencia { Producto = "11111", Cantidad = 6, BaseImponible = 60, EnAlgete = 6 },
            new LineaFechaEntregaAgencia
            {
                Producto = "42276", Cantidad = 36, BaseImponible = 200, EnAlgete = 24, FechaProveedorLejana = LUNES_21, PedidoProveedorLejano = 221100
            }
        };

        private static LineaFechaEntregaAgencia DeCamino38409() => new LineaFechaEntregaAgencia
        {
            Producto = "38409", Cantidad = 1, BaseImponible = 15, EnCaminoDeTiendas = 1,
            EnCaminoReposiciones = new List<ReposicionEnCaminoAlgete> { new ReposicionEnCaminoAlgete { Producto = "38409", Traspaso = 81764, Tienda = "REI", Unidades = 1 } }
        };

        private static LineaFechaEntregaAgencia DeReina38409() => new LineaFechaEntregaAgencia
        {
            Producto = "38409", Cantidad = 1, BaseImponible = 15, EnTiendas = new Dictionary<string, int> { ["REI"] = 1 }
        };

        private static FechaEntregaAgenciaDTO Motor(List<LineaFechaEntregaAgencia> lineas, DateTime ahora, byte modo, List<ReposicionCalendario> calendario = null)
        {
            ResultadoFechaEntregaAgencia r = new CalculadoraFechaEntregaAgencia(EsFestivo).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = lineas,
                ModoServicio = modo,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = ahora,
                HoraCorte = new TimeSpan(11, 0, 0),
                Calendario = calendario ?? CalendarioReina(5)
            });
            return new FechaEntregaAgenciaDTO
            {
                PrimeraEntrega = r.PrimeraEntrega,
                EntregaCompleta = r.EntregaCompleta,
                FechaEntregaAgencia = r.FechaQueAplica,
                Aplica = r.AplicaCompleta ? FechaEntregaAgenciaDTO.APLICA_COMPLETA : FechaEntregaAgenciaDTO.APLICA_PRIMERA,
                Motivo = r.Motivo,
                Desglose = r.Desglose
            };
        }

        /// <summary>Jueves 03/12 a las 05:40 (pasada nocturna): el 38409 viene de camino en la 81764; el 42276, del proveedor el 21/12.</summary>
        private static FechaEntregaAgenciaDTO Dia2(byte modo = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS) =>
            Motor(LineasComunes().Concat(new[] { DeCamino38409() }).ToList(), JUEVES_03_0540, modo);

        /// <summary>Miércoles 02/12 a las 09:14: el 38409 está en Reina (su reposición llega el viernes 04/12 a las 13:30).</summary>
        private static FechaEntregaAgenciaDTO Dia1() =>
            Motor(LineasComunes().Concat(new[] { DeReina38409() }).ToList(), MIERCOLES_02_0914, Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS);

        /// <summary>Jueves 03/12 a las 09:06: leída la caja de la 81764, el 38409 está en Algete.</summary>
        private static FechaEntregaAgenciaDTO TrasLeerLaCaja() =>
            Motor(LineasComunes().Concat(new[] { new LineaFechaEntregaAgencia { Producto = "38409", Cantidad = 1, BaseImponible = 15, EnAlgete = 1 } }).ToList(),
                JUEVES_03_0906, Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS);

        // ------------------------------------------------------------------ el motor: por qué daba el viernes 04/12

        [TestMethod]
        public void Caso932041_Dia2_ElMotorEsperaAlo38409YNoAlProveedor()
        {
            FechaEntregaAgenciaDTO calculo = Dia2();

            Assert.AreEqual(VIERNES_04, calculo.FechaEntregaAgencia, calculo.Motivo);
            Assert.AreEqual(FechaEntregaAgenciaDTO.APLICA_PRIMERA, calculo.Aplica);
            Assert.IsNull(calculo.EntregaCompleta, "el 42276 que falta no tiene fecha segura: la entrega completa tampoco");
            PartidaFechaEntregaAgenciaDTO proveedor = calculo.Desglose.Single(p => p.Producto == "42276" && p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK);
            Assert.AreEqual(12, proveedor.Unidades);
            Assert.IsNull(proveedor.PuedeSalirEl);
            Assert.AreEqual(new DateTime(2026, 12, 22), proveedor.FechaOrientativa);
        }

        // ------------------------------------------------------------------ culpables: solo lo que retiene la salida

        [TestMethod]
        public void Caso932041_Dia2_SoloEl38409EsCulpable_YEl42276VaAparte()
        {
            FechaEntregaAgenciaDTO calculo = Dia2();

            Assert.AreEqual("38409", TextosPromesaRiesgo.Culpables(JUEVES_03, calculo).Single().Producto);
            Assert.AreEqual("42276", TextosPromesaRiesgo.VanAparte(JUEVES_03, calculo).Single().Producto);
            Assert.AreEqual("38409", TextosPromesaRiesgo.Faltas(JUEVES_03, calculo, null).Single().Producto, "la causa original, solo lo que la retiene");
        }

        [TestMethod]
        public void Caso932041_Dia2_ElTextoNoMezclaDosFechas()
        {
            string motivo = TextosPromesaRiesgo.Motivo(JUEVES_03, Dia2(), null, JUEVES_03);

            Assert.AreEqual(TEXTO_DIA_2, motivo);
            Assert.IsFalse(motivo.Contains("Sin fecha segura"), motivo);
        }

        [TestMethod]
        public void Caso932041_Dia2_SoloFaltaLaReposicion_SeEspera()
        {
            FechaEntregaAgenciaDTO calculo = Dia2();

            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, JUEVES_03, EsFestivo));
            Assert.AreEqual(AccionPromesaRiesgo.EsperarReposicion,
                EvaluadorPromesaRiesgo.Decidir(JUEVES_03, calculo, true, null, soloFaltaReposicion: true).Accion);
        }

        [TestMethod]
        public void Caso932041_Dia1_SeAvisa_PeroSoloPorEl38409()
        {
            FechaEntregaAgenciaDTO calculo = Dia1();

            Assert.AreEqual(MIERCOLES_09, calculo.FechaEntregaAgencia, calculo.Motivo);
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, MIERCOLES_02, EsFestivo),
                "la reposición de Reina llega el viernes: pasado mañana no es «la siguiente», se avisa como siempre");
            Assert.IsTrue(EvaluadorPromesaRiesgo.MereceAviso(JUEVES_03, calculo));
            Assert.AreEqual("Falta 38409 (1 ud.): viene de Reina. Sale el miércoles 09/12 (seguro). " +
                "Va aparte, más tarde, y no retrasa el pedido: 42276 (12 uds.) del proveedor (lunes 21/12).",
                TextosPromesaRiesgo.Motivo(JUEVES_03, calculo, null, MIERCOLES_02));
        }

        // ------------------------------------------------------------------ variantes

        [TestMethod]
        public void TodoJunto_ConLoMismo_SigueAvisando_ConLosDosCulpables()
        {
            FechaEntregaAgenciaDTO calculo = Dia2(Constantes.Pedidos.ModosServicio.TODO_JUNTO);

            Assert.IsNull(calculo.FechaEntregaAgencia, "todo junto espera al 42276, que no tiene fecha segura");
            CollectionAssert.AreEquivalent(new[] { "38409", "42276" }, TextosPromesaRiesgo.Culpables(JUEVES_03, calculo).Select(p => p.Producto).ToList());
            Assert.AreEqual(0, TextosPromesaRiesgo.VanAparte(JUEVES_03, calculo).Count);
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, JUEVES_03, EsFestivo));
            Assert.AreEqual(AccionPromesaRiesgo.Registrar, EvaluadorPromesaRiesgo.Decidir(JUEVES_03, calculo, true, null, soloFaltaReposicion: false).Accion);
            string motivo = TextosPromesaRiesgo.Motivo(JUEVES_03, calculo, null, JUEVES_03);
            StringAssert.StartsWith(motivo, "Faltan 2 productos:");
            Assert.IsFalse(motivo.Contains("aparte"), motivo);
        }

        [TestMethod]
        public void TodoJunto_ConFecha_NadaVaAparte()
        {
            // El 42276 llega del proveedor el viernes 04/12 (sale el miércoles 09/12) y todo junto lo espera: es culpable, como siempre.
            List<LineaFechaEntregaAgencia> lineas = LineasComunes();
            lineas[1].FechaProveedorLejana = null;
            lineas[1].DelProveedor = 12;
            lineas[1].FechaProveedor = VIERNES_04;
            lineas.Add(DeCamino38409());
            FechaEntregaAgenciaDTO calculo = Motor(lineas, JUEVES_03_0540, Constantes.Pedidos.ModosServicio.TODO_JUNTO);

            Assert.AreEqual(MIERCOLES_09, calculo.FechaEntregaAgencia, calculo.Motivo);
            Assert.AreEqual(2, TextosPromesaRiesgo.Culpables(JUEVES_03, calculo).Count);
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, JUEVES_03, EsFestivo));
        }

        [TestMethod]
        public void NoTodoJunto_ConElRetenedorDelProveedor_Avisa()
        {
            // Sin nada en Algete («Según vaya entrando»): el 42276 llega del proveedor el jueves 03/12 → sale el viernes 04/12, el mismo
            // día que el 38409 de camino. Los dos retienen la primera entrega: falta algo del proveedor y se avisa.
            var lineas = new List<LineaFechaEntregaAgencia>
            {
                new LineaFechaEntregaAgencia { Producto = "42276", Cantidad = 12, BaseImponible = 200, DelProveedor = 12, FechaProveedor = JUEVES_03 },
                DeCamino38409()
            };
            FechaEntregaAgenciaDTO calculo = Motor(lineas, JUEVES_03_0540, Constantes.Pedidos.ModosServicio.SEGUN_VAYA_ENTRANDO);

            Assert.AreEqual(VIERNES_04, calculo.FechaEntregaAgencia, calculo.Motivo);
            CollectionAssert.AreEquivalent(new[] { "38409", "42276" }, TextosPromesaRiesgo.Culpables(JUEVES_03, calculo).Select(p => p.Producto).ToList());
            Assert.IsFalse(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, JUEVES_03, EsFestivo), "falta algo del proveedor: se avisa en el acto");
            Assert.AreEqual(AccionPromesaRiesgo.Registrar, EvaluadorPromesaRiesgo.Decidir(JUEVES_03, calculo, true, null).Accion);
        }

        [TestMethod]
        public void NoTodoJunto_SoloLaReposicionDeHoy_Calla_AunqueElProveedorVengaDespues()
        {
            // El 38409 sigue en Reina y su reposición llega HOY jueves a las 13:30 (después del corte): sale el viernes 04/12.
            FechaEntregaAgenciaDTO calculo = Motor(LineasComunes().Concat(new[] { DeReina38409() }).ToList(), JUEVES_03_0540,
                Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS, CalendarioReina(4));

            Assert.AreEqual(VIERNES_04, calculo.FechaEntregaAgencia, calculo.Motivo);
            Assert.IsTrue(ReglaEsperarReposicion.SoloFaltaLaReposicion(JUEVES_03, calculo, JUEVES_03, EsFestivo));
        }

        [TestMethod]
        public void SinFechaEnElPedido_TodoEsCulpable_ComoAntes()
        {
            var calculo = new FechaEntregaAgenciaDTO
            {
                Aplica = FechaEntregaAgenciaDTO.APLICA_PRIMERA,
                Desglose = new List<PartidaFechaEntregaAgenciaDTO>
                {
                    new PartidaFechaEntregaAgenciaDTO { Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK, Producto = "42276", Unidades = 12 }
                }
            };
            Assert.AreEqual(1, TextosPromesaRiesgo.Culpables(JUEVES_03, calculo).Count);
            Assert.AreEqual(0, TextosPromesaRiesgo.VanAparte(JUEVES_03, calculo).Count);
        }

        // ------------------------------------------------------------------ el servicio, con el caso real del día 2

        [TestMethod]
        public async Task Caso932041_Dia2_NoAvisaNiVaAlCorreo_YAlLeerLaCajaSeResuelveSinRuido()
        {
            var repositorio = new RepositorioPromesaRiesgoEnMemoria();
            repositorio.Pedidos[PEDIDO] = (JUEVES_03, new List<string> { "11111", "42276", "38409" });
            FechaEntregaAgenciaDTO calculoActual = Dia2();
            DateTime reloj = JUEVES_03_0540;
            IServicioFechaEntregaAgencia fechas = A.Fake<IServicioFechaEntregaAgencia>();
            A.CallTo(() => fechas.CalcularPedido(A<string>._, A<int>._)).ReturnsLazily(() => Task.FromResult(calculoActual));
            IAvisadorPromesaRiesgo avisador = A.Fake<IAvisadorPromesaRiesgo>();
            A.CallTo(() => avisador.Preparar(A<RiesgoPromesa>._, A<bool>._))
                .ReturnsLazily((RiesgoPromesa r, bool e) => new AvisoPromesaRiesgo { Riesgo = r, Empeora = e, Cliente = "24236" });
            ServicioPromesaRiesgo Servicio() => new ServicioPromesaRiesgo(repositorio, fechas, avisador, () => reloj,
                () => ModoAvisoPromesaRiesgo.Activo, _ => { }, EsFestivo, () => true);
            var evento = new EventoPromesaRiesgo { Empresa = "1", Descripcion = "reposición 81764", Productos = new List<string> { "38409" } };

            ResultadoPromesaRiesgo primero = await Servicio().ProcesarEvento(evento);

            Assert.AreEqual(1, primero.EsperandoReposicion);
            Assert.AreEqual(0, primero.Registrados);
            A.CallTo(() => avisador.AvisarCampana(A<AvisoPromesaRiesgo>._)).MustNotHaveHappened();
            RiesgoPromesa fila = repositorio.Filas.Single();
            Assert.AreEqual(VIERNES_04, fila.FechaNueva);
            Assert.AreEqual(TEXTO_DIA_2, fila.Motivo);
            Assert.AreEqual(0, (await repositorio.LeerSinCorreo("1")).Count, "no sale en el correo de las 9:00");

            reloj = JUEVES_03_0906;
            calculoActual = TrasLeerLaCaja();
            Assert.AreEqual(JUEVES_03, calculoActual.FechaEntregaAgencia, calculoActual.Motivo);
            ResultadoPromesaRiesgo despues = await Servicio().ProcesarEvento(evento);

            A.CallTo(() => avisador.AvisarCampana(A<AvisoPromesaRiesgo>._)).MustNotHaveHappened();
            Assert.AreEqual(0, despues.Resueltos);
            Assert.AreEqual(EvaluadorPromesaRiesgo.RESUELTO_CUMPLE, repositorio.Filas.Single().MotivoResolucion);
        }
    }
}
