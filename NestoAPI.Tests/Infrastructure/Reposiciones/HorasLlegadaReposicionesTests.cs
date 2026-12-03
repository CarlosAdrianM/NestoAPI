using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Infrastructure.Stocks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Reposiciones
{
    /// <summary>Carlos (03/12/26): la hora de llegada de las reposiciones se aprende de las lecturas reales por ruta.</summary>
    [TestClass]
    public class HorasLlegadaReposicionesTests
    {
        private static readonly DateTime JUEVES_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime VIERNES_04 = new DateTime(2026, 12, 4);
        private static readonly DateTime LUNES_07 = new DateTime(2026, 12, 7);
        private static readonly TimeSpan CORTE = new TimeSpan(11, 0, 0);
        private static readonly TimeSpan TRECE_Y_MEDIA = new TimeSpan(13, 30, 0);

        private static TimeSpan H(int horas, int minutos, int segundos = 0) => new TimeSpan(horas, minutos, segundos);

        /// <summary>Lecturas de una ruta: leída el mismo día (mismoDia = true) o el siguiente, a las horas dadas, días antes de <see cref="JUEVES_03"/>.</summary>
        private static List<LecturaReposicion> Lecturas(string origen, string destino, bool mismoDia, params TimeSpan[] horas)
        {
            return horas.Select((h, i) =>
            {
                DateTime preparada = JUEVES_03.AddDays(-(i + 2)).AddHours(9);
                DateTime recibida = (mismoDia ? preparada.Date : preparada.Date.AddDays(1)) + h;
                return new LecturaReposicion { Origen = origen, Destino = destino, Preparada = preparada, Recibida = recibida };
            }).ToList();
        }

        [TestCleanup]
        public void Limpiar()
        {
            InterruptorHoraLlegadaAprendida.Sustituto = null;
            CacheLecturasReposicion.Sustituto = null;
        }

        // ------------------------------------------------------------------ percentil y redondeo

        [TestMethod]
        public void Percentil_Interpolado_ComoPercentileCont()
        {
            // 10 valores de 10:00 a 10:09: posición 0,8 × 9 = 7,2 → entre 10:07 y 10:08, a 10:07:12
            List<TimeSpan> valores = Enumerable.Range(0, 10).Select(m => H(10, m)).Reverse().ToList();

            Assert.AreEqual(H(10, 7, 12), ReglaHoraLlegadaReposicion.Percentil(valores, 0.80));
            Assert.IsNull(ReglaHoraLlegadaReposicion.Percentil(new List<TimeSpan>(), 0.80));
            Assert.AreEqual(H(9, 0), ReglaHoraLlegadaReposicion.Percentil(new[] { H(9, 0) }, 0.80));
        }

        [TestMethod]
        public void RedondearArribaCuarto_SiempreHaciaArriba()
        {
            Assert.AreEqual(H(14, 30), ReglaHoraLlegadaReposicion.RedondearArribaCuarto(H(14, 30)), "en punto se queda");
            Assert.AreEqual(H(14, 45), ReglaHoraLlegadaReposicion.RedondearArribaCuarto(H(14, 30, 1)), "un segundo más ya es el siguiente cuarto");
            Assert.AreEqual(H(14, 45), ReglaHoraLlegadaReposicion.RedondearArribaCuarto(H(14, 44)));
            Assert.AreEqual(H(15, 0), ReglaHoraLlegadaReposicion.RedondearArribaCuarto(H(14, 46)));
            Assert.AreEqual(TimeSpan.Zero, ReglaHoraLlegadaReposicion.RedondearArribaCuarto(TimeSpan.Zero));
        }

        [TestMethod]
        public void Aprender_ConMenosDeOchoLecturas_Null_ConOcho_ElPercentilRedondeado()
        {
            List<TimeSpan> siete = Enumerable.Range(0, 7).Select(i => H(14, i * 5)).ToList();
            Assert.IsNull(ReglaHoraLlegadaReposicion.Aprender(siete), "con pocas lecturas manda el calendario");

            // 14:00, 14:05 … 14:35: posición 0,8 × 7 = 5,6 → 14:28 → 14:30
            List<TimeSpan> ocho = Enumerable.Range(0, 8).Select(i => H(14, i * 5)).ToList();
            Assert.AreEqual(H(14, 30), ReglaHoraLlegadaReposicion.Aprender(ocho));
        }

        // ------------------------------------------------------------------ los dos grupos y la ventana

        [TestMethod]
        public void Aprender_SeparaMismoDiaYDiaPosterior_PorRuta()
        {
            var lecturas = Lecturas("ALC", "ALG", true, H(14, 0), H(14, 10), H(14, 20), H(14, 30), H(14, 40), H(14, 50), H(15, 0), H(15, 50))
                .Concat(Lecturas("alc ", " alg", false, H(8, 0), H(8, 10), H(8, 20), H(8, 24), H(8, 30), H(9, 0), H(9, 10), H(9, 40)))
                .ToList();

            HoraAprendidaRuta ruta = ReglaHoraLlegadaReposicion.Aprender(lecturas, JUEVES_03.AddHours(7)).Single();

            Assert.AreEqual("ALC", ruta.Origen);
            Assert.AreEqual("ALG", ruta.Destino);
            Assert.AreEqual(8, ruta.LecturasMismoDia);
            Assert.AreEqual(8, ruta.LecturasDiaPosterior);
            // mismo día: posición 5,6 entre 14:50 y 15:00 → 14:56 → 15:00
            Assert.AreEqual(H(15, 0), ruta.MismoDia);
            // día posterior: posición 5,6 entre 9:00 y 9:10 → 9:06 → 9:15
            Assert.AreEqual(H(9, 15), ruta.DiaPosterior);
        }

        [TestMethod]
        public void Aprender_SoloLosUltimos60Dias_YSinLecturasAntesDePrepararse()
        {
            var lecturas = Lecturas("REI", "ALG", true, H(15, 0), H(15, 0), H(15, 0), H(15, 0), H(15, 0), H(15, 0), H(15, 0));
            lecturas.Add(new LecturaReposicion { Origen = "REI", Destino = "ALG", Preparada = JUEVES_03.AddDays(-61), Recibida = JUEVES_03.AddDays(-61).AddHours(15) });
            lecturas.Add(new LecturaReposicion { Origen = "REI", Destino = "ALG", Preparada = JUEVES_03.AddDays(-3).AddHours(16), Recibida = JUEVES_03.AddDays(-3).AddHours(15) });

            HoraAprendidaRuta ruta = ReglaHoraLlegadaReposicion.Aprender(lecturas, JUEVES_03.AddHours(7)).Single();

            Assert.AreEqual(7, ruta.LecturasMismoDia, "la de hace 61 días y la leída antes de prepararse no cuentan");
            Assert.IsNull(ruta.MismoDia);
        }

        // ------------------------------------------------------------------ límites

        [TestMethod]
        public void EfectivaMismoDia_SinDatosElCalendario_YAcotada()
        {
            Assert.AreEqual(TRECE_Y_MEDIA, ReglaHoraLlegadaReposicion.EfectivaMismoDia(null, TRECE_Y_MEDIA));
            Assert.AreEqual(H(15, 45), ReglaHoraLlegadaReposicion.EfectivaMismoDia(H(15, 45), TRECE_Y_MEDIA));
            Assert.AreEqual(H(12, 30), ReglaHoraLlegadaReposicion.EfectivaMismoDia(H(10, 0), TRECE_Y_MEDIA), "nunca más de una hora antes que el calendario");
            Assert.AreEqual(H(19, 0), ReglaHoraLlegadaReposicion.EfectivaMismoDia(H(21, 15), TRECE_Y_MEDIA), "nunca después del cierre del almacén");
            Assert.AreEqual(H(20, 0), ReglaHoraLlegadaReposicion.EfectivaMismoDia(H(21, 15), H(20, 0)), "salvo que el calendario ya diga más tarde");
        }

        [TestMethod]
        public void EfectivaDiaPosterior_SinDatosElCalendario_SueloLaApertura()
        {
            Assert.AreEqual(TRECE_Y_MEDIA, ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(null, TRECE_Y_MEDIA));
            Assert.AreEqual(H(9, 15), ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(H(9, 15), TRECE_Y_MEDIA),
                "la lectura de la mañana no se ata a la hora de la tarde del calendario");
            Assert.AreEqual(H(8, 0), ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(H(6, 30), TRECE_Y_MEDIA), "nunca antes de abrir");
            Assert.AreEqual(H(19, 0), ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(H(22, 0), TRECE_Y_MEDIA));
        }

        // ------------------------------------------------------------------ el calendario con las horas aprendidas

        private static HorasLlegadaReposiciones Aprendidas(TimeSpan? mismoDia, TimeSpan? diaPosterior, string origen = "REI") =>
            new HorasLlegadaReposiciones(new[] { new HoraAprendidaRuta { Origen = origen, Destino = "ALG", MismoDia = mismoDia, DiaPosterior = diaPosterior } });

        [TestMethod]
        public void Aplicar_AntelacionCeroLaDelMismoDia_ConAntelacionLaDelDiaPosterior_SinTocarElOriginal()
        {
            var mismoDia = new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "REI ", AlmacenDestino = "ALG", DiaSemana = 5, HoraLlegadaHabitual = TRECE_Y_MEDIA, Activo = true };
            var conAntelacion = new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "REI", AlmacenDestino = "ALG", DiaSemana = 1, HoraLlegadaHabitual = TRECE_Y_MEDIA, LaborablesAntelacionCierre = 1, Activo = true };
            var otraRuta = new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "ALG", AlmacenDestino = "REI", DiaSemana = 2, HoraLlegadaHabitual = H(11, 0), Activo = true };

            List<ReposicionCalendario> resultado = Aprendidas(H(15, 15), H(9, 15)).Aplicar(new[] { mismoDia, conAntelacion, otraRuta });

            Assert.AreEqual(H(15, 15), resultado[0].HoraLlegadaHabitual);
            Assert.AreEqual(H(9, 15), resultado[1].HoraLlegadaHabitual);
            Assert.AreSame(otraRuta, resultado[2], "sin lecturas de su ruta, la fila tal cual");
            Assert.AreEqual(TRECE_Y_MEDIA, mismoDia.HoraLlegadaHabitual, "el calendario original no se toca");
            Assert.AreEqual(5, resultado[0].DiaSemana);
        }

        // ------------------------------------------------------------------ con el motor de fechas de entrega (#606)

        private static bool SoloFinDeSemana(DateTime d) => d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday;

        private static List<ReposicionCalendario> ReinaViernes(TimeSpan hora) => new List<ReposicionCalendario>
        {
            new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "REI", AlmacenDestino = "ALG", DiaSemana = 5,
                HoraCierre = H(10, 0), HoraLlegadaHabitual = hora, Activo = true }
        };

        private static ResultadoFechaEntregaAgencia DeCamino(DateTime ahora, DateTime terminada, HorasLlegadaReposiciones horas)
        {
            return new CalculadoraFechaEntregaAgencia((d, a) => !SoloFinDeSemana(d)).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = new List<LineaFechaEntregaAgencia>
                {
                    new LineaFechaEntregaAgencia
                    {
                        Producto = "38409", Cantidad = 1, BaseImponible = 15, EnCaminoDeTiendas = 1,
                        EnCaminoReposiciones = new List<ReposicionEnCaminoAlgete>
                        {
                            new ReposicionEnCaminoAlgete { Producto = "38409", Traspaso = 81764, Tienda = "REI", Unidades = 1, Terminada = terminada }
                        }
                    }
                },
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = ahora,
                HoraCorte = CORTE,
                Calendario = ReinaViernes(TRECE_Y_MEDIA),
                HorasLlegada = horas
            });
        }

        [TestMethod]
        public void Motor_TerminadaAntesDeHoy_ConLaHoraAprendidaDeLaManana_SaleHoy()
        {
            // Viernes 6:00, terminada el jueves: el calendario dice 13:30 (después del corte) pero de verdad se leen a las 9:15
            ResultadoFechaEntregaAgencia r = DeCamino(VIERNES_04.AddHours(6), JUEVES_03.AddHours(17), Aprendidas(null, H(9, 15)));

            Assert.AreEqual(VIERNES_04, r.FechaQueAplica, r.Motivo);
        }

        [TestMethod]
        public void Motor_TerminadaAntesDeHoy_SinDatosOSinHoras_ElCalendarioComoAntes()
        {
            Assert.AreEqual(LUNES_07, DeCamino(VIERNES_04.AddHours(6), JUEVES_03.AddHours(17), Aprendidas(null, null)).FechaQueAplica,
                "pocas lecturas: la del calendario (13:30, después del corte)");
            Assert.AreEqual(LUNES_07, DeCamino(VIERNES_04.AddHours(6), JUEVES_03.AddHours(17), null).FechaQueAplica, "interruptor apagado");
        }

        private static ResultadoFechaEntregaAgencia EnTienda(DateTime ahora, TimeSpan horaCalendario, HorasLlegadaReposiciones horas)
        {
            return new CalculadoraFechaEntregaAgencia((d, a) => !SoloFinDeSemana(d)).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = new List<LineaFechaEntregaAgencia>
                {
                    new LineaFechaEntregaAgencia { Producto = "38409", Cantidad = 1, BaseImponible = 15,
                        EnTiendas = new Dictionary<string, int> { { "REI", 1 } } }
                },
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = ahora,
                HoraCorte = CORTE,
                Calendario = ReinaViernes(horaCalendario),
                HorasLlegada = horas
            });
        }

        [TestMethod]
        public void Motor_EnTienda_LaHoraDelMismoDiaAprendida()
        {
            // El calendario dice 10:30 (antes del corte: saldría el viernes); de verdad se leen a las 11:15 → el lunes
            ResultadoFechaEntregaAgencia conCalendario = EnTienda(VIERNES_04.AddHours(7), H(10, 30), null);
            ResultadoFechaEntregaAgencia aprendida = EnTienda(VIERNES_04.AddHours(7), H(10, 30), Aprendidas(H(11, 15), null));

            Assert.AreEqual(VIERNES_04, conCalendario.FechaQueAplica, conCalendario.Motivo);
            Assert.AreEqual(LUNES_07, aprendida.FechaQueAplica, aprendida.Motivo);
            Assert.AreEqual(VIERNES_04 + H(11, 15),
                aprendida.Desglose.Single(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA).LlegaAAlgete);
        }

        // ------------------------------------------------------------------ interruptor, una lectura por cálculo y fallo de lectura

        [TestMethod]
        public void PorDefecto_InterruptorApagado_Null_YEncendidoConLasLecturas()
        {
            int lecturas = 0;
            CacheLecturasReposicion.Sustituto = _ => { lecturas++; return Lecturas("REI", "ALG", false, H(9, 0), H(9, 0), H(9, 0), H(9, 0), H(9, 0), H(9, 0), H(9, 0), H(9, 0)); };

            InterruptorHoraLlegadaAprendida.Sustituto = () => false;
            Assert.IsNull(HorasLlegadaReposiciones.PorDefecto(VIERNES_04.AddHours(6)));
            Assert.AreEqual(0, lecturas, "apagado no lee nada");

            InterruptorHoraLlegadaAprendida.Sustituto = () => true;
            HorasLlegadaReposiciones horas = HorasLlegadaReposiciones.PorDefecto(VIERNES_04.AddHours(6));
            Assert.AreEqual(H(9, 0), horas.DiaPosterior("REI", "ALG", TRECE_Y_MEDIA));
        }

        [TestMethod]
        public void PorDefecto_SiLaLecturaFalla_Null()
        {
            InterruptorHoraLlegadaAprendida.Sustituto = () => true;
            CacheLecturasReposicion.Sustituto = _ => throw new InvalidOperationException("sin BD");

            Assert.IsNull(HorasLlegadaReposiciones.PorDefecto(VIERNES_04.AddHours(6)), "el motor usa el calendario");
        }

        [TestMethod]
        public async Task Servicio_LeeLasHorasUnaVezPorCalculo_YSiFallanSigueConElCalendario()
        {
            var repositorio = A.Fake<IRepositorioFechaEntregaAgencia>();
            A.CallTo(() => repositorio.LeerCalendario(A<string>._)).Returns(Task.FromResult(ReinaViernes(TRECE_Y_MEDIA)));
            A.CallTo(() => repositorio.LeerHoraCorte(A<string>._)).Returns(CORTE);
            A.CallTo(() => repositorio.LeerStock(A<string>._, A<int?>._, A<IEnumerable<string>>._)).Returns(new DatosSombraModoServicio());
            A.CallTo(() => repositorio.LeerPedido("1", 927000)).Returns(Task.FromResult(new PedidoFechaEntregaAgencia
            {
                Empresa = "1", Numero = 927000, Ruta = "FW", ModoServicio = 1, ServirJunto = true,
                Lineas = new List<LineaPedidoFechaEntregaAgencia> { new LineaPedidoFechaEntregaAgencia { Producto = "A", Almacen = "ALG", Cantidad = 2, BaseImponible = 20 } }
            }));
            int llamadas = 0;
            var servicio = new ServicioFechaEntregaAgencia(repositorio, () => VIERNES_04.AddHours(6), (d, a) => !SoloFinDeSemana(d), _ => { },
                repartoStock: RepartoStockFalso.DesdeSombra(repositorio),
                horasLlegada: _ => { llamadas++; throw new InvalidOperationException("sin BD"); });

            FechaEntregaAgenciaDTO dto = await servicio.CalcularPedido("1", 927000);

            Assert.IsNotNull(dto);
            Assert.AreEqual(1, llamadas, "una lectura por cálculo, no una por línea ni por tienda");
        }

        // ------------------------------------------------------------------ el listado (GET api/Reposiciones/HorasLlegada)

        [TestMethod]
        public void Listar_HoraDelCalendarioYLasEfectivas_ConLecturasYDesde()
        {
            var calendario = new List<ReposicionCalendario>
            {
                new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "ALC", AlmacenDestino = "ALG", DiaSemana = 2, HoraLlegadaHabitual = TRECE_Y_MEDIA, Activo = true },
                new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "ALG", AlmacenDestino = "REI", DiaSemana = 3, HoraLlegadaHabitual = H(11, 0), Activo = true },
                new ReposicionCalendario { Empresa = "1", AlmacenOrigen = "XXX", AlmacenDestino = "ALG", DiaSemana = 3, HoraLlegadaHabitual = H(11, 0), Activo = false }
            };
            var aprendidas = new List<HoraAprendidaRuta>
            {
                new HoraAprendidaRuta { Origen = "ALC", Destino = "ALG", MismoDia = H(16, 0), DiaPosterior = null, LecturasMismoDia = 20, LecturasDiaPosterior = 3,
                    PrimeraLectura = new DateTime(2026, 10, 13, 14, 0, 0) }
            };

            List<HoraLlegadaRutaDTO> filas = ReglaHoraLlegadaReposicion.Listar(calendario, aprendidas, JUEVES_03.AddHours(9), true);

            Assert.AreEqual(2, filas.Count, "la ruta inactiva no sale");
            HoraLlegadaRutaDTO alc = filas.Single(f => f.Origen == "ALC");
            Assert.AreEqual(TRECE_Y_MEDIA, alc.HoraCalendario);
            Assert.AreEqual(H(16, 0), alc.HoraMismoDia);
            Assert.IsTrue(alc.MismoDiaAprendida);
            Assert.AreEqual(TRECE_Y_MEDIA, alc.HoraDiaPosterior, "con 3 lecturas, la del calendario");
            Assert.IsFalse(alc.DiaPosteriorAprendida);
            Assert.AreEqual(20, alc.LecturasMismoDia);
            Assert.AreEqual(JUEVES_03.AddDays(-60), alc.Desde);
            Assert.IsTrue(alc.Encendido);
            HoraLlegadaRutaDTO rei = filas.Single(f => f.Destino == "REI");
            Assert.AreEqual(H(11, 0), rei.HoraMismoDia);
            Assert.AreEqual(0, rei.LecturasMismoDia);
        }

        [TestMethod]
        public async Task Controlador_GetHorasLlegada_CerradoAClientesTienda_YDevuelveElListado()
        {
            MethodInfo metodo = typeof(ReposicionesController).GetMethod(nameof(ReposicionesController.GetHorasLlegada));
            Assert.IsNotNull(metodo.GetCustomAttribute<CerradoAClientesTiendaAttribute>());
            Assert.IsNotNull(typeof(ReposicionesController).GetCustomAttribute<AuthorizeAttribute>());

            InterruptorHoraLlegadaAprendida.Sustituto = () => false;
            CacheLecturasReposicion.Sustituto = _ => new List<LecturaReposicion>();
            var controlador = new ReposicionesController(A.Fake<NVEntities>(), A.Fake<IServicioPreparacionReposicion>())
            {
                LeerCalendarioActivo = _ => Task.FromResult(ReinaViernes(TRECE_Y_MEDIA))
            };

            var respuesta = await controlador.GetHorasLlegada() as OkNegotiatedContentResult<List<HoraLlegadaRutaDTO>>;

            Assert.IsNotNull(respuesta);
            HoraLlegadaRutaDTO fila = respuesta.Content.Single();
            Assert.AreEqual("REI", fila.Origen);
            Assert.AreEqual(TRECE_Y_MEDIA, fila.HoraMismoDia);
            Assert.IsFalse(fila.Encendido);
        }
    }
}
