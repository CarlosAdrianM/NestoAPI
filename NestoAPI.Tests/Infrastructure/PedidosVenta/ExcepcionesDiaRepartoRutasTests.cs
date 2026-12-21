using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Carlos 21/12/26: excepciones del día de reparto de nuestra ruta (dbo.RutasDiaRepartoExcepciones). Navidad 2026: la ruta del
    /// jueves 24/12 sale el miércoles 23/12, la del viernes 25/12 el lunes 28/12, la del jueves 31/12 el miércoles 30/12 y la del
    /// viernes 01/01/27 el lunes 04/01/27. Sin excepción, todo como antes.
    /// </summary>
    [TestClass]
    public class ExcepcionesDiaRepartoRutasTests
    {
        private static readonly TimeSpan CORTE = CalendarioRutasDia.HORA_CORTE;
        private const string CP_JUEVES = "28023";
        private const string CP_VIERNES = "28005";

        private static DateTime D(string valor) => DateTime.ParseExact(valor, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static DateTime Instante(string valor) => DateTime.ParseExact(valor, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        /// <summary>Sábados, domingos y los festivos de Navidad de Algete (24/12 y 31/12 no: el 31 se reparte si no hay excepción).</summary>
        private static Func<DateTime, bool> Festivos(params string[] mas)
        {
            HashSet<DateTime> lista = new HashSet<DateTime>(new[] { "2026-12-24", "2026-12-25", "2027-01-01", "2027-01-06" }.Concat(mas).Select(D));
            return f => f.DayOfWeek == DayOfWeek.Saturday || f.DayOfWeek == DayOfWeek.Sunday || lista.Contains(f.Date);
        }

        private static readonly Dictionary<DateTime, DateTime> NAVIDAD = new Dictionary<DateTime, DateTime>
        {
            [new DateTime(2026, 12, 24)] = new DateTime(2026, 12, 23),
            [new DateTime(2026, 12, 25)] = new DateTime(2026, 12, 28),
            [new DateTime(2026, 12, 31)] = new DateTime(2026, 12, 30),
            [new DateTime(2027, 1, 1)] = new DateTime(2027, 1, 4)
        };

        private static Func<DateTime, DateTime?> Excepciones(IDictionary<DateTime, DateTime> lista)
            => f => lista.TryGetValue(f.Date, out DateTime r) ? r : (DateTime?)null;

        private static readonly Func<DateTime, DateTime?> EN_NAVIDAD = Excepciones(NAVIDAD);

        [TestInitialize]
        public void Preparar()
        {
            RutasPropiasConfiguradas.Reiniciar(); // AT y 16
            DiasRepartoCodigosPostales.ConfigurarPara(new Dictionary<string, string> { [CP_JUEVES] = "04", [CP_VIERNES] = "05" });
            ExcepcionesDiaRepartoRutas.Reiniciar();
        }

        [TestCleanup]
        public void Limpiar()
        {
            RutasPropiasConfiguradas.Reiniciar();
            DiasRepartoCodigosPostales.Reiniciar();
            ExcepcionesDiaRepartoRutas.Reiniciar();
        }

        // ================================================================ LA REGLA: los cuatro casos de Navidad

        [DataTestMethod]
        [DataRow("2026-12-21", "2026-12-23")]
        [DataRow("2026-12-22", "2026-12-23")]
        [DataRow("2026-12-23", "2026-12-23")]
        [DataRow("2026-12-24", "2026-12-30")] // la de esa semana ya salió el 23: la siguiente, y nunca dos veces la misma
        [DataRow("2026-12-28", "2026-12-30")]
        [DataRow("2026-12-30", "2026-12-30")]
        [DataRow("2026-12-31", "2027-01-07")]
        public void Navidad_RutaDelJueves_SaleElMiercoles(string desde, string esperado)
        {
            Assert.AreEqual(D(esperado), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D(desde), Festivos(), EN_NAVIDAD));
        }

        [DataTestMethod]
        [DataRow("2026-12-21", "2026-12-28")]
        [DataRow("2026-12-22", "2026-12-28")]
        [DataRow("2026-12-28", "2026-12-28")]
        [DataRow("2026-12-29", "2027-01-04")]
        [DataRow("2027-01-04", "2027-01-04")]
        [DataRow("2027-01-05", "2027-01-08")]
        public void Navidad_RutaDelViernes_SaleElLunes(string desde, string esperado)
        {
            Assert.AreEqual(D(esperado), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Friday, D(desde), Festivos(), EN_NAVIDAD));
        }

        [TestMethod]
        public void Navidad_EsDiaDeReparto()
        {
            Func<DateTime, bool> festivos = Festivos();
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Thursday, D("2026-12-23"), festivos, EN_NAVIDAD));
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Thursday, D("2026-12-24"), festivos, EN_NAVIDAD));
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Thursday, D("2026-12-28"), festivos, EN_NAVIDAD), "Antes el 24 y el 25 festivos lo llevaban al lunes");
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Thursday, D("2026-12-30"), festivos, EN_NAVIDAD));
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Thursday, D("2026-12-31"), festivos, EN_NAVIDAD));
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Friday, D("2026-12-28"), festivos, EN_NAVIDAD));
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Friday, D("2027-01-04"), festivos, EN_NAVIDAD));
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Friday, D("2026-12-29"), festivos, EN_NAVIDAD));
            // El miércoles sigue siendo de los miércoles: dos rutas el mismo día
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Wednesday, D("2026-12-23"), festivos, EN_NAVIDAD));
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Monday, D("2026-12-28"), festivos, EN_NAVIDAD));
        }

        [TestMethod]
        public void Navidad_ConHoraDeCorte_ElMiercolesAntesDeLasNueveSaleEseDia()
        {
            Func<DateTime, bool> festivos = Festivos();
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-22"), Instante("2026-12-22 16:00"), CORTE, festivos, EN_NAVIDAD));
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-23"), Instante("2026-12-23 08:59"), CORTE, festivos, EN_NAVIDAD));
            Assert.AreEqual(D("2026-12-30"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-23"), Instante("2026-12-23 09:00"), CORTE, festivos, EN_NAVIDAD));
            // Una línea guardada antes con el jueves 24 (o con el lunes 28, como se calculaba sin la excepción) va con el reparto del 23
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-24"), Instante("2026-12-22 16:00"), CORTE, festivos, EN_NAVIDAD));
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-28"), Instante("2026-12-22 16:00"), CORTE, festivos, EN_NAVIDAD));
        }

        // ================================================================ adelanto y retraso de otra semana, y bordes

        [TestMethod]
        public void Retraso_LaRutaSaleDespues()
        {
            var retraso = Excepciones(new Dictionary<DateTime, DateTime> { [D("2026-12-25")] = D("2026-12-29") });
            Assert.AreEqual(D("2026-12-29"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Friday, D("2026-12-22"), Festivos(), retraso), "No el lunes 28");
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Friday, D("2026-12-28"), Festivos(), retraso));
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Friday, D("2026-12-29"), Festivos(), retraso));
            Assert.AreEqual(D("2027-01-04"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Friday, D("2026-12-30"), Festivos(), retraso));
        }

        [TestMethod]
        public void Adelanto_ALaSemanaAnterior_NiSeSaltaNiSeDuplica()
        {
            // La ruta del lunes 28/12 sale el miércoles 23/12 (de la semana anterior)
            var adelanto = Excepciones(new Dictionary<DateTime, DateTime> { [D("2026-12-28")] = D("2026-12-23") });
            Func<DateTime, bool> festivos = Festivos();
            Assert.AreEqual(D("2026-12-21"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Monday, D("2026-12-21"), festivos, adelanto));
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Monday, D("2026-12-22"), festivos, adelanto));
            Assert.AreEqual(D("2027-01-04"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Monday, D("2026-12-24"), festivos, adelanto));
            Assert.IsFalse(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Monday, D("2026-12-28"), festivos, adelanto));
            Assert.IsTrue(CalendarioRutasDia.EsDiaDeReparto(DayOfWeek.Monday, D("2026-12-23"), festivos, adelanto));
        }

        [TestMethod]
        public void DiaRepartoDeLaSemana_LaExcepcionMandaTalCual()
        {
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.DiaRepartoDeLaSemana(DayOfWeek.Thursday, D("2026-12-21"), Festivos(), EN_NAVIDAD));
            Assert.AreEqual(D("2026-12-28"), CalendarioRutasDia.DiaRepartoDeLaSemana(DayOfWeek.Thursday, D("2026-12-21"), Festivos(), null), "Sin excepción, el siguiente laborable");
        }

        // ================================================================ regresión: sin excepciones, nada cambia

        /// <summary>El algoritmo de antes del 21/12/26, copiado tal cual.</summary>
        private static DateTime ProximoDeAntes(DayOfWeek dia, DateTime desde, Func<DateTime, bool> esFestivo)
        {
            DateTime inicio = desde.Date;
            for (DateTime semana = inicio.AddDays(-(((int)inicio.DayOfWeek + 6) % 7)).AddDays(-7); ; semana = semana.AddDays(7))
            {
                DateTime nominal = semana.AddDays(((int)dia + 6) % 7);
                DateTime reparto = nominal;
                for (int i = 0; i < 366 && esFestivo(reparto); i++)
                {
                    reparto = reparto.AddDays(1);
                }
                if (reparto >= inicio)
                {
                    return reparto;
                }
            }
        }

        [TestMethod]
        public void SinExcepciones_TodoComoAntes_DosAniosDiaADia()
        {
            // Con puentes y semanas raras: Semana Santa, mayo, Navidad
            Func<DateTime, bool> festivos = Festivos("2026-04-02", "2026-04-03", "2026-04-06", "2026-05-01", "2026-05-15", "2026-11-02",
                "2026-12-07", "2026-12-08", "2027-03-25", "2027-03-26");
            DayOfWeek[] dias = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            for (DateTime f = D("2026-01-01"); f <= D("2027-12-31"); f = f.AddDays(1))
            {
                foreach (DayOfWeek dia in dias)
                {
                    DateTime antes = ProximoDeAntes(dia, f, festivos);
                    Assert.AreEqual(antes, CalendarioRutasDia.ProximoDiaReparto(dia, f, festivos, null), $"{dia} desde {f:dd/MM/yyyy}, sin excepciones");
                    Assert.AreEqual(antes, CalendarioRutasDia.ProximoDiaReparto(dia, f, festivos), $"{dia} desde {f:dd/MM/yyyy}, tabla sin lector");
                    Assert.AreEqual(f, CalendarioRutasDia.FechaQueCuenta(dia, f, festivos));
                }
            }
        }

        [TestMethod]
        public void SinExcepciones_FechaQueCuenta_DevuelveLaMismaConSuHora()
        {
            DateTime conHora = new DateTime(2026, 12, 24, 13, 45, 0);
            Assert.AreEqual(conHora, CalendarioRutasDia.FechaQueCuenta(DayOfWeek.Thursday, conHora, Festivos(), null));
            Assert.AreEqual(conHora, CalendarioRutasDia.FechaQueCuenta(DayOfWeek.Thursday, conHora, Festivos()));
        }

        // ================================================================ la fecha que cuenta de una línea ya guardada

        [DataTestMethod]
        [DataRow(DayOfWeek.Thursday, "2026-12-24", "2026-12-23")]
        [DataRow(DayOfWeek.Thursday, "2026-12-25", "2026-12-23")]
        [DataRow(DayOfWeek.Thursday, "2026-12-28", "2026-12-23")] // como se calculaba antes (24 y 25 festivos → lunes 28)
        [DataRow(DayOfWeek.Thursday, "2026-12-29", "2026-12-29")] // ya no es de esa semana
        [DataRow(DayOfWeek.Thursday, "2026-12-31", "2026-12-30")]
        [DataRow(DayOfWeek.Friday, "2026-12-25", "2026-12-28")]
        [DataRow(DayOfWeek.Friday, "2027-01-01", "2027-01-04")]
        [DataRow(DayOfWeek.Wednesday, "2026-12-24", "2026-12-24")] // el miércoles no tiene excepción
        [DataRow(DayOfWeek.Thursday, "2099-12-31", "2099-12-31")] // retenido: nunca
        public void FechaQueCuenta_DeUnaLineaGuardada(DayOfWeek dia, string fecha, string esperado)
        {
            Assert.AreEqual(D(esperado), CalendarioRutasDia.FechaQueCuenta(dia, D(fecha), Festivos(), EN_NAVIDAD));
        }

        // ================================================================ consumidores (con la caché de la tabla)

        private static PedidoPicking Pedido(int id, string ruta, string cp, params DateTime[] fechas) => new PedidoPicking
        {
            Id = id,
            Cliente = "15191",
            Ruta = ruta,
            CodigoPostal = cp,
            DiasEnServir = "11111",
            Lineas = fechas.Select((f, i) => new LineaPedidoPicking
            {
                Id = i + 1,
                TipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
                Cantidad = 1,
                CantidadReservada = 1,
                FechaEntrega = f
            }).ToList()
        };

        [TestMethod]
        public void Picking_ElMiercoles23_SacaLaRutaDelJueves_ConLaLineaDel24()
        {
            ExcepcionesDiaRepartoRutas.ConfigurarPara(NAVIDAD);
            DateTime miercoles = D("2026-12-23");
            PedidoPicking jueves = Pedido(1, "AT", CP_JUEVES, D("2026-12-22"), D("2026-12-24"), D("2026-12-31"));
            PedidoPicking agencia = Pedido(2, "FW", CP_JUEVES, D("2026-12-24"));
            var candidatos = new List<PedidoPicking> { jueves, agencia };

            GestorReservasStock.BorrarLineasQueNoDebenSalir(candidatos, miercoles);
            List<PedidoPicking> noLesToca = GestorRutaInternaPicking.Aplicar(candidatos, miercoles, Festivos(), true);

            Assert.AreEqual(0, noLesToca.Count);
            CollectionAssert.AreEquivalent(new[] { 1, 2 }, jueves.Lineas.Select(l => l.Id).ToList(), "La del 31 es de la semana que viene (sale el 30)");
            Assert.AreEqual(D("2026-12-31"), jueves.PrimeraEntregaFuturaQuitada);
            Assert.AreEqual(0, agencia.Lineas.Count, "Un pedido de agencia no cambia: su línea del 24 no entra el 23");
        }

        [TestMethod]
        public void Picking_ElMiercoles23_LaLineaGuardadaConElLunes28_TambienSale()
        {
            // Antes de la excepción, la ruta del jueves 24 (festivo, y el 25 también) se guardaba con el lunes 28
            ExcepcionesDiaRepartoRutas.ConfigurarPara(NAVIDAD);
            PedidoPicking jueves = Pedido(1, "AT", CP_JUEVES, D("2026-12-28"));

            List<PedidoPicking> noLesToca = GestorRutaInternaPicking.Aplicar(new List<PedidoPicking> { jueves }, D("2026-12-23"), Festivos(), true);

            Assert.AreEqual(0, noLesToca.Count);
            Assert.AreEqual(1, jueves.Lineas.Count);
        }

        [TestMethod]
        public void Picking_ElJueves31_NoLeTocaALaRutaDelJueves()
        {
            ExcepcionesDiaRepartoRutas.ConfigurarPara(NAVIDAD);
            PedidoPicking jueves = Pedido(1, "AT", CP_JUEVES, D("2026-12-30"));

            List<PedidoPicking> noLesToca = GestorRutaInternaPicking.Aplicar(new List<PedidoPicking> { jueves }, D("2026-12-31"), Festivos(), true);

            Assert.AreEqual(1, noLesToca.Count);
            Assert.AreEqual(D("2027-01-07"), jueves.PrimeraEntregaFuturaQuitada);
        }

        [TestMethod]
        public void Picking_SinExcepciones_ComoAntes()
        {
            PedidoPicking jueves = Pedido(1, "AT", CP_JUEVES, D("2026-12-22"), D("2026-12-28"));
            var candidatos = new List<PedidoPicking> { jueves };

            GestorReservasStock.BorrarLineasQueNoDebenSalir(candidatos, D("2026-12-23"));
            List<PedidoPicking> noLesToca = GestorRutaInternaPicking.Aplicar(candidatos, D("2026-12-23"), Festivos(), true);

            Assert.AreEqual(1, noLesToca.Count, "El miércoles no es de los jueves");
            Assert.AreEqual(D("2026-12-28"), jueves.PrimeraEntregaFuturaQuitada);
        }

        [TestMethod]
        public void FechaEntregaAlGuardar_RutaDelJueves_ElMartes22_SaleElMiercoles23()
        {
            ExcepcionesDiaRepartoRutas.ConfigurarPara(NAVIDAD);
            Func<DateTime, string, bool> festivos = (d, almacen) => Festivos()(d);

            DateTime fecha = GestorPedidosVenta.FechaEntregaAjustada(D("2026-12-22"), "AT", Constantes.Almacenes.ALGETE, Instante("2026-12-22 12:00"),
                new TimeSpan(11, 0, 0), festivos, DayOfWeek.Thursday, CORTE);
            Assert.AreEqual(D("2026-12-23"), fecha);

            DateTime viernes = GestorPedidosVenta.FechaEntregaAjustada(D("2026-12-29"), "AT", Constantes.Almacenes.ALGETE, Instante("2026-12-29 12:00"),
                new TimeSpan(11, 0, 0), festivos, DayOfWeek.Friday, CORTE);
            Assert.AreEqual(D("2027-01-04"), viernes);
        }

        [TestMethod]
        public void FechaRepartoPropio_PickingDelJueves24_SeRepartElMiercoles23()
        {
            ExcepcionesDiaRepartoRutas.ConfigurarPara(NAVIDAD);
            Assert.AreEqual(D("2026-12-23"), FechaRepartoPropio.Calcular(D("2026-12-24"), D("2026-12-23"), DayOfWeek.Thursday, Festivos()));
            Assert.AreEqual(D("2026-12-30"), FechaRepartoPropio.Calcular(D("2026-12-31"), D("2026-12-30"), DayOfWeek.Thursday, Festivos()));
            ExcepcionesDiaRepartoRutas.Reiniciar();
            Assert.AreEqual(D("2026-12-31"), FechaRepartoPropio.Calcular(D("2026-12-31"), D("2026-12-30"), DayOfWeek.Thursday, Festivos()), "Sin excepciones, como antes");
        }

        [TestMethod]
        public void Cache_SinLector_Ninguna_YConLector_LasDeLaTabla()
        {
            Assert.IsNull(ExcepcionesDiaRepartoRutas.FechaRepartoDe(D("2026-12-24")));
            int lecturas = 0;
            ExcepcionesDiaRepartoRutas.Configurar(() => { lecturas++; return NAVIDAD.ToList(); });
            Assert.AreEqual(D("2026-12-23"), ExcepcionesDiaRepartoRutas.FechaRepartoDe(new DateTime(2026, 12, 24, 17, 0, 0)));
            Assert.AreEqual(D("2026-12-23"), CalendarioRutasDia.ProximoDiaReparto(DayOfWeek.Thursday, D("2026-12-22"), Festivos()));
            Assert.AreEqual(1, lecturas, "En caché");
            ExcepcionesDiaRepartoRutas.Invalidar();
            _ = ExcepcionesDiaRepartoRutas.FechaRepartoDe(D("2026-12-24"));
            Assert.AreEqual(2, lecturas, "Invalidar vuelve a leer");
        }

        [TestMethod]
        public void Cache_SiFallaLaLectura_NoLanza()
        {
            Exception registrado = null;
            ExcepcionesDiaRepartoRutas.Configurar(() => throw new InvalidOperationException("sin BD"), ex => registrado = ex);
            Assert.IsNull(ExcepcionesDiaRepartoRutas.FechaRepartoDe(D("2026-12-24")));
            Assert.IsNotNull(registrado);
        }

        // ================================================================ validación al guardar

        [TestMethod]
        public void Validar_LasCuatroDeNavidad_Valen()
        {
            foreach (KeyValuePair<DateTime, DateTime> e in NAVIDAD)
            {
                Assert.IsNull(ReglaExcepcionDiaRepartoRuta.Validar(e.Key, e.Value, "Navidad", D("2026-12-21"), Festivos()), e.Key.ToString("dd/MM"));
            }
        }

        [DataTestMethod]
        [DataRow("2026-12-26", "2026-12-23", "fin de semana")] // nominal sábado
        [DataRow("2026-12-24", "2026-12-25", "festivo")]
        [DataRow("2026-12-24", "2026-12-26", "fin de semana")]
        [DataRow("2026-12-23", "2026-12-23", "la misma")]
        [DataRow("2026-12-24", "2027-01-05", "más de 7 días")]
        [DataRow("2026-12-18", "2026-12-22", "ya ha pasado")]
        [DataRow("2026-12-24", "2026-12-18", "ya ha pasado")]
        public void Validar_Errores(string nominal, string reparto, string contiene)
        {
            string error = ReglaExcepcionDiaRepartoRuta.Validar(D(nominal), D(reparto), "x", D("2026-12-21"), Festivos());
            Assert.IsNotNull(error);
            StringAssert.Contains(error, contiene);
        }

        [TestMethod]
        public void Validar_SinMotivo()
        {
            StringAssert.Contains(ReglaExcepcionDiaRepartoRuta.Validar(D("2026-12-24"), D("2026-12-23"), " ", D("2026-12-21"), Festivos()), "motivo");
        }

        // ================================================================ el controlador

        private ExcepcionesRutaInternaController Controlador(IRepositorioExcepcionesDiaRepartoRutas repositorio, params string[] roles)
            => new ExcepcionesRutaInternaController(repositorio)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles),
                Request = new HttpRequestMessage(),
                Hoy = () => D("2026-12-21"),
                EsFestivoRepartoPropio = Festivos()
            };

        private static PeticionExcepcionRutaInternaDTO Jueves24() => new PeticionExcepcionRutaInternaDTO
        {
            FechaNominal = D("2026-12-24"),
            FechaReparto = D("2026-12-23"),
            Motivo = "Nochebuena"
        };

        [TestMethod]
        public async Task Post_SinPermiso_403_YNoEscribe()
        {
            var repositorio = A.Fake<IRepositorioExcepcionesDiaRepartoRutas>();
            var resultado = await Controlador(repositorio, Constantes.GruposSeguridad.TIENDAS).PostExcepcion(Jueves24()) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            A.CallTo(() => repositorio.Guardar(A<ExcepcionDiaRepartoRutaDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [DataTestMethod]
        [DataRow(Constantes.GruposSeguridad.DIRECCION)]
        [DataRow(Constantes.GruposSeguridad.INFORMATICA)]
        [DataRow(Constantes.GruposSeguridad.ALMACEN)]
        [DataRow(Constantes.GruposSeguridad.ADMINISTRACION)]
        public async Task Post_ConPermiso_Guarda_EInvalidaLaCache(string rol)
        {
            var repositorio = A.Fake<IRepositorioExcepcionesDiaRepartoRutas>();
            A.CallTo(() => repositorio.Guardar(A<ExcepcionDiaRepartoRutaDTO>._, A<string>._)).Returns(ResultadoEscrituraExcepcionRuta.Hecho);
            int lecturas = 0;
            ExcepcionesDiaRepartoRutas.Configurar(() => { lecturas++; return NAVIDAD.ToList(); });
            _ = ExcepcionesDiaRepartoRutas.FechaRepartoDe(D("2026-12-24"));

            var resultado = await Controlador(repositorio, rol).PostExcepcion(Jueves24()) as OkNegotiatedContentResult<ExcepcionDiaRepartoRutaDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(D("2026-12-23"), resultado.Content.FechaReparto);
            StringAssert.Contains(resultado.Content.Texto, "jueves 24/12/2026 → miércoles 23/12/2026");
            A.CallTo(() => repositorio.Guardar(A<ExcepcionDiaRepartoRutaDTO>.That.Matches(e => e.FechaNominal == D("2026-12-24") && e.Motivo == "Nochebuena"),
                A<string>._)).MustHaveHappenedOnceExactly();
            _ = ExcepcionesDiaRepartoRutas.FechaRepartoDe(D("2026-12-24"));
            Assert.AreEqual(2, lecturas);
        }

        [TestMethod]
        public async Task Post_AUnFestivo_400()
        {
            var repositorio = A.Fake<IRepositorioExcepcionesDiaRepartoRutas>();
            PeticionExcepcionRutaInternaDTO peticion = Jueves24();
            peticion.FechaReparto = D("2026-12-25");

            Assert.IsInstanceOfType(await Controlador(repositorio, Constantes.GruposSeguridad.ALMACEN).PostExcepcion(peticion), typeof(BadRequestErrorMessageResult));
            A.CallTo(() => repositorio.Guardar(A<ExcepcionDiaRepartoRutaDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinTabla_503()
        {
            var repositorio = A.Fake<IRepositorioExcepcionesDiaRepartoRutas>();
            A.CallTo(() => repositorio.Leer(A<DateTime>._)).Returns(Task.FromResult<List<ExcepcionDiaRepartoRutaDTO>>(null));
            A.CallTo(() => repositorio.Guardar(A<ExcepcionDiaRepartoRutaDTO>._, A<string>._)).Returns(ResultadoEscrituraExcepcionRuta.SinTabla);
            A.CallTo(() => repositorio.Borrar(A<DateTime>._, A<string>._)).Returns(ResultadoEscrituraExcepcionRuta.SinTabla);
            ExcepcionesRutaInternaController controlador = Controlador(repositorio, Constantes.GruposSeguridad.DIRECCION);

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ((NegotiatedContentResult<string>)await controlador.GetExcepciones()).StatusCode);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ((NegotiatedContentResult<string>)await controlador.PostExcepcion(Jueves24())).StatusCode);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ((NegotiatedContentResult<string>)await controlador.DeleteExcepcion(D("2026-12-24"))).StatusCode);
        }

        [TestMethod]
        public async Task Delete_NoExiste_404_YPasada_400()
        {
            var repositorio = A.Fake<IRepositorioExcepcionesDiaRepartoRutas>();
            A.CallTo(() => repositorio.Borrar(A<DateTime>._, A<string>._)).Returns(ResultadoEscrituraExcepcionRuta.NoExiste);
            ExcepcionesRutaInternaController controlador = Controlador(repositorio, Constantes.GruposSeguridad.ALMACEN);

            Assert.IsInstanceOfType(await controlador.DeleteExcepcion(D("2026-12-24")), typeof(NotFoundResult));
            Assert.IsInstanceOfType(await controlador.DeleteExcepcion(D("2026-12-18")), typeof(BadRequestErrorMessageResult));
        }
    }
}
