using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Pedido 932041 (Bellsur, Carlos 03/12/26: «Sí, corregir»): la reposición terminada antes de hoy y aún sin recibir llega HOY con el viaje
    /// del calendario; la terminada hoy, como siempre (el laborable siguiente). La 81764 de Reina, terminada el miércoles 02/12, daba el viernes
    /// 04/12 en la pasada del jueves 03/12 a las 05:40 y la caja se leyó a las 9:05 del jueves.
    /// </summary>
    [TestClass]
    public class ReglaReposicionDeCaminoTests
    {
        private static readonly TimeSpan CORTE = new TimeSpan(11, 0, 0);
        private static readonly TimeSpan NUEVE = new TimeSpan(9, 0, 0);
        private static readonly DateTime LUNES_30_11 = new DateTime(2026, 11, 30);
        private static readonly DateTime MARTES_01 = new DateTime(2026, 12, 1);
        private static readonly DateTime MIERCOLES_02 = new DateTime(2026, 12, 2);
        private static readonly DateTime JUEVES_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime VIERNES_04 = new DateTime(2026, 12, 4);
        private static readonly DateTime LUNES_07 = new DateTime(2026, 12, 7);
        private static readonly DateTime MIERCOLES_09 = new DateTime(2026, 12, 9);
        private static readonly DateTime VIERNES_11 = new DateTime(2026, 12, 11);
        private static readonly DateTime LUNES_14 = new DateTime(2026, 12, 14);

        private static bool SoloFinDeSemana(DateTime dia) => dia.DayOfWeek != DayOfWeek.Saturday && dia.DayOfWeek != DayOfWeek.Sunday;

        // Supuesto, como en PromesaRiesgoRetieneLaSalidaTests: lunes 07/12 y martes 08/12 festivos en Algete.
        private static bool ConPuente(DateTime dia) => SoloFinDeSemana(dia) && dia.Date != LUNES_07 && dia.Date != new DateTime(2026, 12, 8);

        private static TimeSpan? ViajeA(DateTime dia, TimeSpan hora) => dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday ? (TimeSpan?)null : hora;

        // ------------------------------------------------------------------ la regla pura

        [TestMethod]
        public void Caso932041_TerminadaAyer_LlegaHoyAntesDelCorte_SaleHoy()
        {
            DateTime sale = ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(5).AddMinutes(40), MIERCOLES_02.AddHours(17), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana);

            Assert.AreEqual(JUEVES_03, sale, "antes daba el viernes 04/12");
        }

        [TestMethod]
        public void TerminadaHoy_ComoSiempre_ElLaborableSiguiente()
        {
            DateTime sale = ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(10), JUEVES_03.AddHours(8), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana);

            Assert.AreEqual(VIERNES_04, sale);
        }

        [TestMethod]
        public void SinFechaDeTerminacion_ComoSiempre()
        {
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(6), null, d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana));
        }

        [TestMethod]
        public void TerminadaAyer_ElViajeDeHoyLlegaALaHoraDelCorteODespues_ElLaborableSiguiente()
        {
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(6), MIERCOLES_02.AddHours(17), d => ViajeA(d, new TimeSpan(13, 30, 0)), CORTE, SoloFinDeSemana));
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(6), MIERCOLES_02.AddHours(17), d => ViajeA(d, CORTE), CORTE, SoloFinDeSemana),
                "justo a la hora del corte, como el calendario: el laborable siguiente");
        }

        [TestMethod]
        public void TerminadaAyer_HoyNoHayViajeDeEsaRuta_ComoSiempre()
        {
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(6), MIERCOLES_02.AddHours(17), d => null, CORTE, SoloFinDeSemana));
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(6), MIERCOLES_02.AddHours(17), null, CORTE, SoloFinDeSemana));
        }

        [TestMethod]
        public void FinDeSemana_TerminadaElViernes_ElLunesLlegaElLunes()
        {
            Assert.AreEqual(LUNES_14, ReglaReposicionDeCamino.SaleEl(LUNES_14.AddHours(5), VIERNES_11.AddHours(18), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana),
                "antes daba el martes 15/12");
            Assert.AreEqual(1, ReglaReposicionDeCamino.LaborablesDeCamino(VIERNES_11, LUNES_14, SoloFinDeSemana));
        }

        [TestMethod]
        public void FinDeSemana_ElSabado_ElLunes_IgualQueAntes()
        {
            DateTime sabado = VIERNES_11.AddDays(1);

            Assert.AreEqual(LUNES_14, ReglaReposicionDeCamino.SaleEl(sabado.AddHours(5), VIERNES_11.AddHours(18), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana));
            Assert.AreEqual(LUNES_14, ReglaReposicionDeCamino.SaleEl(sabado.AddHours(5), VIERNES_11.AddHours(18), d => ViajeA(d, new TimeSpan(13, 0, 0)), CORTE, SoloFinDeSemana),
                "nunca más tarde que antes");
        }

        [TestMethod]
        public void Festivos_TerminadaElViernesAntesDelPuente_ElMiercolesLlegaElMiercoles()
        {
            Assert.AreEqual(1, ReglaReposicionDeCamino.LaborablesDeCamino(VIERNES_04, MIERCOLES_09, ConPuente));
            Assert.AreEqual(MIERCOLES_09, ReglaReposicionDeCamino.SaleEl(MIERCOLES_09.AddHours(6), VIERNES_04.AddHours(17), d => ViajeA(d, NUEVE), CORTE, ConPuente),
                "antes daba el jueves 10/12");
        }

        [TestMethod]
        public void TresLaborablesDeCamino_AunLlegaHoy()
        {
            Assert.AreEqual(3, ReglaReposicionDeCamino.LaborablesDeCamino(MARTES_01, VIERNES_04, SoloFinDeSemana));
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(VIERNES_04.AddHours(6), MARTES_01.AddHours(17), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana));
        }

        [TestMethod]
        public void MasDeTresLaborablesDeCamino_NoSeDaPorLlegadaHoy_ComoSiempre()
        {
            Assert.AreEqual(4, ReglaReposicionDeCamino.LaborablesDeCamino(LUNES_30_11, VIERNES_04, SoloFinDeSemana));
            Assert.AreEqual(LUNES_07, ReglaReposicionDeCamino.SaleEl(VIERNES_04.AddHours(6), LUNES_30_11.AddHours(17), d => ViajeA(d, NUEVE), CORTE, SoloFinDeSemana),
                "algo pasa con la caja: la fecha se sigue corriendo y la promesa en riesgo acaba avisando");
        }

        // ------------------------------------------------------------------ con el motor de verdad (#606)

        private static List<ReposicionCalendario> CalendarioReina() => new List<ReposicionCalendario>
        {
            // Supuesto (no comprobado en la BD): Reina → Algete también el jueves, llegando a las 9:00 (la caja se leyó a las 9:05)
            new ReposicionCalendario { Empresa = "1  ", AlmacenOrigen = "REI", AlmacenDestino = "ALG", DiaSemana = 4,
                HoraCierre = new TimeSpan(8, 0, 0), HoraLlegadaHabitual = NUEVE, Activo = true },
            new ReposicionCalendario { Empresa = "1  ", AlmacenOrigen = "REI", AlmacenDestino = "ALG", DiaSemana = 5,
                HoraCierre = new TimeSpan(10, 0, 0), HoraLlegadaHabitual = new TimeSpan(13, 30, 0), Activo = true }
        };

        private static ResultadoFechaEntregaAgencia Motor(DateTime ahora, DateTime? terminada, string tienda = "REI")
        {
            return new CalculadoraFechaEntregaAgencia((d, a) => !SoloFinDeSemana(d)).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = new List<LineaFechaEntregaAgencia>
                {
                    new LineaFechaEntregaAgencia { Producto = "11111", Cantidad = 6, BaseImponible = 60, EnAlgete = 6 },
                    new LineaFechaEntregaAgencia
                    {
                        Producto = "38409", Cantidad = 1, BaseImponible = 15, EnCaminoDeTiendas = 1,
                        EnCaminoReposiciones = new List<ReposicionEnCaminoAlgete>
                        {
                            new ReposicionEnCaminoAlgete { Producto = "38409", Traspaso = 81764, Tienda = tienda, Unidades = 1, Terminada = terminada }
                        }
                    }
                },
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = ahora,
                HoraCorte = CORTE,
                Calendario = CalendarioReina()
            });
        }

        [TestMethod]
        public void Motor_Caso932041_LaPasadaDelJueves_DaElJueves()
        {
            ResultadoFechaEntregaAgencia r = Motor(JUEVES_03.AddHours(5).AddMinutes(40), MIERCOLES_02.AddHours(17).AddMinutes(12));

            Assert.AreEqual(JUEVES_03, r.FechaQueAplica, r.Motivo);
            PartidaFechaEntregaAgenciaDTO deCamino = r.Desglose.Single(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO);
            Assert.AreEqual(JUEVES_03, deCamino.PuedeSalirEl);
            Assert.AreEqual(81764, deCamino.TraspasoEnCamino);
        }

        [TestMethod]
        public void Motor_SinFechaDeTerminacion_ComoAntes_ElViernes()
        {
            Assert.AreEqual(VIERNES_04, Motor(JUEVES_03.AddHours(5).AddMinutes(40), null).FechaQueAplica);
        }

        [TestMethod]
        public void Motor_PasadoElCorteYSinLeer_ElLaborableSiguiente()
        {
            Assert.AreEqual(VIERNES_04, Motor(JUEVES_03.AddHours(12), MIERCOLES_02.AddHours(17)).FechaQueAplica,
                "pasado el corte de hoy la línea ya no entra en el picking de hoy");
        }

        [TestMethod]
        public void Motor_SinTienda_ComoAntes()
        {
            Assert.AreEqual(VIERNES_04, Motor(JUEVES_03.AddHours(5).AddMinutes(40), MIERCOLES_02.AddHours(17), tienda: null).FechaQueAplica);
        }

        [TestMethod]
        public void Motor_ElViernesElViajeLlegaDespuesDelCorte_ElLunes()
        {
            Assert.AreEqual(LUNES_07, Motor(VIERNES_04.AddHours(6), JUEVES_03.AddHours(17)).FechaQueAplica);
        }

        [TestMethod]
        public void Motor_TerminadaHoy_ElLaborableSiguiente()
        {
            Assert.AreEqual(VIERNES_04, Motor(JUEVES_03.AddHours(10), JUEVES_03.AddHours(8)).FechaQueAplica);
        }

        // ------------------------------------------------------------------ sugerencia 1760 (Carlos, 22/12/26): la puntual de un día sin viaje

        private static readonly ReglaReposicionDeCamino.HoraPuntual PUNTUAL_A_LAS_NUEVE =
            new ReglaReposicionDeCamino.HoraPuntual { MismoDia = NUEVE, DiaPosterior = NUEVE };

        // Viaje de la ruta solo los jueves (el miércoles no hay)
        private static TimeSpan? SoloJueves(DateTime dia) => dia.DayOfWeek == DayOfWeek.Thursday ? (TimeSpan?)NUEVE : null;

        [TestMethod]
        public void Puntual_TerminadaHoySinViaje_LlegaHoyAntesDelCorte_SaleHoy()
        {
            Assert.AreEqual(MIERCOLES_02, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(8).AddMinutes(30), MIERCOLES_02.AddHours(8), SoloJueves, CORTE,
                SoloFinDeSemana, PUNTUAL_A_LAS_NUEVE));
            Assert.AreEqual(JUEVES_03, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(8).AddMinutes(30), MIERCOLES_02.AddHours(8), SoloJueves, CORTE,
                SoloFinDeSemana), "sin ser puntual, como siempre");
        }

        [TestMethod]
        public void Puntual_TerminadaHoySinViaje_LlegaDespuesDelCorte_ComoSiempre()
        {
            var tarde = new ReglaReposicionDeCamino.HoraPuntual { MismoDia = new TimeSpan(15, 0, 0), DiaPosterior = NUEVE };
            Assert.AreEqual(JUEVES_03, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(8), MIERCOLES_02.AddHours(8), SoloJueves, CORTE, SoloFinDeSemana, tarde));
            Assert.AreEqual(JUEVES_03, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(8), MIERCOLES_02.AddHours(8), SoloJueves, CORTE, SoloFinDeSemana,
                new ReglaReposicionDeCamino.HoraPuntual()), "sin hora de su ruta, como siempre");
        }

        [TestMethod]
        public void Puntual_TerminadaHoyConViajeDelCalendario_ComoSiempre()
        {
            Assert.AreEqual(VIERNES_04, ReglaReposicionDeCamino.SaleEl(JUEVES_03.AddHours(8).AddMinutes(30), JUEVES_03.AddHours(8), SoloJueves, CORTE,
                SoloFinDeSemana, PUNTUAL_A_LAS_NUEVE), "el día con viaje no cambia nada");
        }

        [TestMethod]
        public void Puntual_TerminadaAyerSinViajeHoy_LlegaHoyConLaHoraDeSuRuta()
        {
            // Martes 01/12 puntual sin viaje, sin leer; miércoles 02/12 tampoco hay viaje: ya salió de la tienda
            Assert.AreEqual(MIERCOLES_02, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(6), MARTES_01.AddHours(17), SoloJueves, CORTE,
                SoloFinDeSemana, PUNTUAL_A_LAS_NUEVE));
            Assert.AreEqual(JUEVES_03, ReglaReposicionDeCamino.SaleEl(MIERCOLES_02.AddHours(6), MARTES_01.AddHours(17), SoloJueves, CORTE, SoloFinDeSemana),
                "sin ser puntual, como siempre");
        }

        [TestMethod]
        public void Puntual_SabadoODomingo_ComoSiempre()
        {
            DateTime sabado = new DateTime(2026, 12, 5);
            Assert.AreEqual(LUNES_07, ReglaReposicionDeCamino.SaleEl(sabado.AddHours(10), sabado.AddHours(9), d => null, CORTE, SoloFinDeSemana, PUNTUAL_A_LAS_NUEVE));
        }

        private static ResultadoFechaEntregaAgencia MotorPuntual(DateTime ahora, DateTime? terminada, bool puntual,
            NestoAPI.Infraestructure.Reposiciones.HorasLlegadaReposiciones horas = null)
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
                            new ReposicionEnCaminoAlgete { Producto = "38409", Traspaso = 81990, Tienda = "REI", Unidades = 1, Terminada = terminada, Puntual = puntual }
                        }
                    }
                },
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = ahora,
                HoraCorte = CORTE,
                // Reina → Algete solo el jueves, a las 9:00
                Calendario = CalendarioReina().Where(f => f.DiaSemana == 4).ToList(),
                HorasLlegada = horas
            });
        }

        [TestMethod]
        public void Motor_PuntualDelMiercolesSinViaje_SaleElMiercoles_YLaDeSiempreElJueves()
        {
            Assert.AreEqual(MIERCOLES_02, MotorPuntual(MIERCOLES_02.AddHours(8).AddMinutes(30), MIERCOLES_02.AddHours(8), puntual: true).FechaQueAplica);
            Assert.AreEqual(JUEVES_03, MotorPuntual(MIERCOLES_02.AddHours(8).AddMinutes(30), MIERCOLES_02.AddHours(8), puntual: false).FechaQueAplica);
        }

        [TestMethod]
        public void Motor_PuntualConHoraAprendidaDespuesDelCorte_ComoSiempre()
        {
            var horas = new NestoAPI.Infraestructure.Reposiciones.HorasLlegadaReposiciones(new[]
            {
                new NestoAPI.Infraestructure.Reposiciones.HoraAprendidaRuta { Origen = "REI", Destino = "ALG", MismoDia = new TimeSpan(9, 45, 0) }
            });
            // La (a) aprendida, 9:45, con sus límites (nunca más de 1 hora antes del calendario): antes del corte de las 11:00
            Assert.AreEqual(MIERCOLES_02, MotorPuntual(MIERCOLES_02.AddHours(8), MIERCOLES_02.AddHours(8), true, horas).FechaQueAplica);

            var tarde = new NestoAPI.Infraestructure.Reposiciones.HorasLlegadaReposiciones(new[]
            {
                new NestoAPI.Infraestructure.Reposiciones.HoraAprendidaRuta { Origen = "REI", Destino = "ALG", MismoDia = new TimeSpan(15, 0, 0) }
            });
            Assert.AreEqual(JUEVES_03, MotorPuntual(MIERCOLES_02.AddHours(8), MIERCOLES_02.AddHours(8), true, tarde).FechaQueAplica);
        }

        [TestMethod]
        public void HoraPuntual_LaMasTardiaDelCalendarioDeSuRuta_YSinFilasNull()
        {
            var entrada = new EntradaFechaEntregaAgencia { Empresa = "1", Calendario = CalendarioReina() };

            ReglaReposicionDeCamino.HoraPuntual hora = CalculadoraFechaEntregaAgencia.HoraPuntual("REI", "1", entrada);

            Assert.AreEqual(new TimeSpan(13, 30, 0), hora.MismoDia);
            Assert.AreEqual(new TimeSpan(13, 30, 0), hora.DiaPosterior);
            Assert.IsNull(CalculadoraFechaEntregaAgencia.HoraPuntual("ALC", "1", entrada));
            Assert.IsNull(CalculadoraFechaEntregaAgencia.HoraPuntual(null, "1", entrada));
        }

        [TestMethod]
        public void LecturaEnCamino_LaPuntualLlegaAlMotor()
        {
            var datos = new DatosSombraModoServicio();
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "38409", 81990, "REI", 1, MIERCOLES_02, "ALG", puntual: true);
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "38409", 81991, "REI", 1, MIERCOLES_02, "ALG");

            Assert.IsTrue(datos.EnCaminoAAlgete.Single(r => r.Traspaso == 81990).Puntual);
            Assert.IsFalse(datos.EnCaminoAAlgete.Single(r => r.Traspaso == 81991).Puntual);
            StringAssert.Contains(RepositorioSombraModoServicioSql.SQL_EN_CAMINO_A_ALGETE, "t.Herramienta = 'Puntual'");
            StringAssert.Contains(RepositorioSombraModoServicioSql.SQL_EN_CAMINO_A_ALGETE, "HAVING SUM(CAST(p.Cantidad AS int)) > 0");
        }
    }
}
