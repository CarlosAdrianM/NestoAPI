using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models.Bancos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>
    /// Fichero de tarjetas repetido (04/12/26): el mismo fichero (FechaCaptura 03/12/26, primera operación 03/12/26 09:59)
    /// se cargó tres veces en 46 segundos porque el control comparaba FechaOperacion (con hora) con FechaCaptura.
    /// </summary>
    [TestClass]
    public class FicheroTarjetasRepetidoTests
    {
        private static readonly DateTime CAPTURA = new DateTime(2026, 12, 3);

        private static MovimientoTPVDTO Mov(DateTime captura, DateTime operacion, string terminal, decimal comision = 0.30M)
        {
            return new MovimientoTPVDTO
            {
                FechaCaptura = captura,
                FechaOperacion = operacion,
                Terminal = terminal,
                ImporteOperacion = 100M,
                ImporteComision = comision,
                Usuario = "NUEVAVISION\\Prueba"
            };
        }

        // El caso del 04/12/26: la primera operación lleva hora (y otra del día anterior), la captura no.
        private static List<MovimientoTPVDTO> FicheroDel3()
        {
            return new List<MovimientoTPVDTO>
            {
                Mov(CAPTURA, new DateTime(2026, 12, 3, 9, 59, 0), "00132951570"),
                Mov(CAPTURA, new DateTime(2026, 12, 2, 18, 12, 0), "91901505888"),
                Mov(CAPTURA, new DateTime(2026, 12, 3, 11, 4, 0), "00132951570"),
            };
        }

        [TestMethod]
        public void FechasCaptura_SinHoraYSinRepetir()
        {
            var fichero = FicheroDel3();
            fichero.Add(Mov(CAPTURA.AddHours(0), new DateTime(2026, 12, 3, 12, 0, 0), "00022126270"));

            CollectionAssert.AreEqual(new List<DateTime> { CAPTURA }, ReglaFicheroTarjetasRepetido.FechasCaptura(fichero));
        }

        [TestMethod]
        public void FechasYaCargadas_ElMismoFichero_EsRepetido()
        {
            List<MovimientoTPVDTO> guardados = FicheroDel3()
                .Select(m => new MovimientoTPVDTO { FechaCaptura = m.FechaCaptura, Terminal = m.Terminal + "   " })
                .ToList();

            CollectionAssert.AreEqual(new List<DateTime> { CAPTURA },
                ReglaFicheroTarjetasRepetido.FechasYaCargadas(FicheroDel3(), guardados));
        }

        [TestMethod]
        public void FechasYaCargadas_OtroDia_NoEsRepetido()
        {
            List<MovimientoTPVDTO> guardados = FicheroDel3();
            var ficheroDel4 = new List<MovimientoTPVDTO>
            {
                Mov(CAPTURA.AddDays(1), new DateTime(2026, 12, 4, 10, 0, 0), "00132951570"),
                Mov(CAPTURA.AddDays(1), new DateTime(2026, 12, 3, 20, 0, 0), "91901505888"),
            };

            Assert.AreEqual(0, ReglaFicheroTarjetasRepetido.FechasYaCargadas(ficheroDel4, guardados).Count);
        }

        [TestMethod]
        public void FechasYaCargadas_MismoDiaOtrosTerminales_NoEsRepetido()
        {
            // Otro comercio (otros terminales) del mismo día en un fichero aparte: no se bloquea.
            List<MovimientoTPVDTO> guardados = FicheroDel3();
            var otroComercio = new List<MovimientoTPVDTO> { Mov(CAPTURA, new DateTime(2026, 12, 3, 10, 0, 0), "26617120788") };

            Assert.AreEqual(0, ReglaFicheroTarjetasRepetido.FechasYaCargadas(otroComercio, guardados).Count);
        }

        [TestMethod]
        public void Mensaje_DeUstedConLaFechaDeCaptura()
        {
            Assert.AreEqual("El fichero de tarjetas del día 03/12/26 ya está cargado: no se vuelve a cargar ni a contabilizar.",
                ReglaFicheroTarjetasRepetido.Mensaje(new DateTime(2026, 12, 3, 9, 59, 0)));
        }

        [TestMethod]
        public async Task CargarMovimientosTPV_SegundaCargaDelMismoFichero_SeRechazaSinGuardarNiContabilizar()
        {
            IContabilidadService servicio = A.Fake<IContabilidadService>();
            var guardados = new List<MovimientoTPVDTO>();
            A.CallTo(() => servicio.BloquearYLeerMovimientosTPVCargados(A<List<DateTime>>._))
                .ReturnsLazily((List<DateTime> fechas) => Task.FromResult(
                    guardados.Where(g => fechas.Contains(g.FechaCaptura.Date)).ToList()));
            A.CallTo(() => servicio.PersistirMovimientosTPV(A<List<MovimientoTPVDTO>>._))
                .ReturnsLazily((List<MovimientoTPVDTO> movs) => { guardados.AddRange(movs); return Task.FromResult(true); });
            var gestor = new GestorContabilidad(servicio);

            await gestor.CargarMovimientosTPV(FicheroDel3());

            NestoBusinessException error = null;
            try
            {
                await gestor.CargarMovimientosTPV(FicheroDel3());
            }
            catch (NestoBusinessException ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error, "La segunda carga del mismo fichero debe rechazarse");
            StringAssert.Contains(error.Message, "03/12/26 ya está cargado");
            A.CallTo(() => servicio.PersistirMovimientosTPV(A<List<MovimientoTPVDTO>>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.ContabilizarComisionesTarjetas(A<List<MovimientoTPVDTO>>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(3, guardados.Count);
        }

        [TestMethod]
        public async Task CargarMovimientosTPV_FicheroDeOtroDia_EntraYContabiliza()
        {
            IContabilidadService servicio = A.Fake<IContabilidadService>();
            A.CallTo(() => servicio.BloquearYLeerMovimientosTPVCargados(A<List<DateTime>>._))
                .Returns(Task.FromResult(new List<MovimientoTPVDTO>()));
            var gestor = new GestorContabilidad(servicio);
            var ficheroDel4 = new List<MovimientoTPVDTO> { Mov(CAPTURA.AddDays(1), new DateTime(2026, 12, 4, 10, 0, 0), "00132951570") };

            await gestor.CargarMovimientosTPV(ficheroDel4);

            A.CallTo(() => servicio.BloquearYLeerMovimientosTPVCargados(
                A<List<DateTime>>.That.Matches(f => f.Count == 1 && f[0] == CAPTURA.AddDays(1)))).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.PersistirMovimientosTPV(ficheroDel4)).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.ContabilizarComisionesTarjetas(ficheroDel4)).MustHaveHappenedOnceExactly();
        }
    }
}
