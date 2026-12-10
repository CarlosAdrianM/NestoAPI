using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.NotasEntrega
{
    /// <summary>
    /// Incidencia 1629 (10/12/26): terminar una nota que se quedó A MEDIAS (líneas en −2 con su baja `_EntregFac` pendiente en
    /// PreExtrProducto y sin apunte en ExtractoProducto). Solo lo de ESA nota, nunca duplica, ensayo por defecto e idempotente.
    /// Datos inventados.
    /// </summary>
    [TestClass]
    public class TerminarNotaEntregaTests
    {
        private const int NOTA = 931999;
        private const int TRASPASO = 81234;

        private NVEntities db;
        private IRepositorioNotasAMedias repositorio;
        private IServicioExtractoProducto extractos;
        private IBdNotaEntrega bd;
        private IAmbitoTransaccionNota ambito;
        private List<Modificacion> modificaciones;
        private ServicioTerminarNotaEntrega servicio;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            modificaciones = new List<Modificacion>();
            var dbSetModificaciones = A.Fake<DbSet<Modificacion>>();
            A.CallTo(() => dbSetModificaciones.Add(A<Modificacion>._)).ReturnsLazily((Modificacion m) => { modificaciones.Add(m); return m; });
            A.CallTo(() => db.Modificaciones).Returns(dbSetModificaciones);
            repositorio = A.Fake<IRepositorioNotasAMedias>();
            extractos = A.Fake<IServicioExtractoProducto>();
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._)).Returns(Task.FromResult(1));
            ambito = A.Fake<IAmbitoTransaccionNota>();
            A.CallTo(() => ambito.EsPropia).Returns(true);
            bd = A.Fake<IBdNotaEntrega>();
            A.CallTo(() => bd.Abrir(A<NVEntities>._)).Returns(ambito);
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(Task.FromResult<int?>(4));
            servicio = new ServicioTerminarNotaEntrega(db, repositorio, extractos, bd);
        }

        // Las tres bajas de la nota del caso: líneas en −2, PreExtrProducto pendiente (estado 0) y sin apunte en el extracto
        private static List<LineaNotaAMedias> TresBajasPendientes() => new List<LineaNotaAMedias>
        {
            Fila(1, 101, "40001", -1),
            Fila(2, 102, "40002", -2),
            Fila(3, 103, "40003", -1)
        };

        private static LineaNotaAMedias Fila(int pre, int linea, string producto, int cantidad) => new LineaNotaAMedias
        {
            NumeroOrdenPre = pre,
            LinPedido = linea,
            Producto = producto,
            Descripcion = "PRODUCTO " + producto,
            Almacen = "ALC",
            Cantidad = cantidad,
            EstadoPre = 0,
            NumeroTraspaso = TRASPASO,
            EstadoLinea = Constantes.EstadosLineaVenta.NOTA_ENTREGA,
            YaEnExtracto = false,
            LineasDelTraspasoEnDiario = 3
        };

        private void Devolver(List<LineaNotaAMedias> filas)
            => A.CallTo(() => repositorio.Leer(db, "1", NOTA, true)).Returns(Task.FromResult(filas));

        [TestMethod]
        public async Task Terminar_PorDefectoEnsayo_DiceQueHariaYNoTocaNada()
        {
            Devolver(TresBajasPendientes());

            TerminarNotaEntregaDTO respuesta = await servicio.Terminar("1", NOTA, true, "NUEVAVISION\\Carlos");

            Assert.IsTrue(respuesta.Ensayo);
            Assert.IsFalse(respuesta.Terminada);
            Assert.AreEqual(3, respuesta.Lineas.Count);
            Assert.AreEqual(2, respuesta.Lineas.Single(l => l.LinPedido == 102).Unidades);
            Assert.AreEqual(4, respuesta.Stock.Single(s => s.Producto == "40001").Stock);
            StringAssert.StartsWith(respuesta.Mensaje, "Ensayo:");
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => ambito.Confirmar()).MustNotHaveHappened();
            A.CallTo(() => ambito.Deshacer()).MustHaveHappened();
        }

        [TestMethod]
        public async Task Terminar_DeVerdad_DaDeBajaSoloSuTraspaso_ConRastroYConfirma()
        {
            Devolver(TresBajasPendientes());

            TerminarNotaEntregaDTO respuesta = await servicio.Terminar("1", NOTA, false, "NUEVAVISION\\Carlos");

            Assert.IsTrue(respuesta.Terminada);
            Assert.AreEqual($"Nota {NOTA} terminada: se ha dado de baja del stock lo de 3 líneas que se había quedado pendiente.", respuesta.Mensaje);
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(db, "1", Constantes.DiariosProducto.ENTREGA_FACTURADA, TRASPASO, null))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => extractos.ContabilizarDiario(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(ServicioTerminarNotaEntrega.TABLA_MODIFICACIONES, modificaciones.Single().Tabla);
            StringAssert.Contains(modificaciones.Single().Nuevo, "línea 102, 40002 en ALC, 2 ud.");
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            A.CallTo(() => ambito.Confirmar()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Terminar_SegundaVez_NadaPendiente_NoHaceNada()
        {
            // Idempotente: lo contabilizado ya no está en PreExtrProducto (el procedimiento lo borra)
            Devolver(new List<LineaNotaAMedias>());

            TerminarNotaEntregaDTO respuesta = await servicio.Terminar("1", NOTA, false, "NUEVAVISION\\Carlos");

            Assert.IsTrue(respuesta.NadaPendiente);
            Assert.IsFalse(respuesta.Terminada);
            Assert.AreEqual($"La nota {NOTA} no tiene ninguna baja de stock pendiente: no hay nada que terminar.", respuesta.Mensaje);
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Terminar_UnaLineaYaTieneSuApunte_409YNoDuplica()
        {
            List<LineaNotaAMedias> filas = TresBajasPendientes();
            filas[1].YaEnExtracto = true;
            Devolver(filas);

            var error = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Terminar("1", NOTA, false, "NUEVAVISION\\Carlos"));

            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
            StringAssert.Contains(error.Message, "otra baja la duplicaría");
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => ambito.Deshacer()).MustHaveHappened();
        }

        [TestMethod]
        public async Task Terminar_SinStockTodavia_400ClaroSinTocarNada()
        {
            Devolver(TresBajasPendientes());
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, "1", "ALC", "40002")).Returns(Task.FromResult<int?>(1));

            var error = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Terminar("1", NOTA, false, "NUEVAVISION\\Carlos"));

            Assert.AreEqual(HttpStatusCode.BadRequest, error.StatusCode);
            StringAssert.Contains(error.Message, "en Alcobendas solo hay 1 unidad de PRODUCTO 40002 (40002) y hacen falta 2 unidades");
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Terminar_ElProcedimientoFalla_SeDeshaceYLoDiceDeUsted()
        {
            Devolver(TresBajasPendientes());
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._))
                .Throws(new Exception("Error al contabilizar el diario: Fecha no permitida"));

            var error = await Assert.ThrowsExceptionAsync<Exception>(() => servicio.Terminar("1", NOTA, false, "NUEVAVISION\\Carlos"));

            StringAssert.Contains(error.Message, $"No se ha podido dar de baja el stock de la nota {NOTA}");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => ambito.Confirmar()).MustNotHaveHappened();
            A.CallTo(() => ambito.Deshacer()).MustHaveHappened();
        }

        // ----- La regla -----

        [TestMethod]
        public void Motivo_TresBajasPendientesDeUnTraspaso_SePuede()
        {
            Assert.IsNull(ReglaTerminarNotaAMedias.Motivo(TresBajasPendientes(), NOTA));
        }

        [TestMethod]
        public void Motivo_LineaQueNoEstaEntregada_NoEsUnaNotaAMedias()
        {
            List<LineaNotaAMedias> filas = TresBajasPendientes();
            filas[0].EstadoLinea = Constantes.EstadosLineaVenta.EN_CURSO;

            StringAssert.Contains(ReglaTerminarNotaAMedias.Motivo(filas, NOTA), "no consta como entregada (estado 1)");
        }

        [TestMethod]
        public void Motivo_BajaApartada_SeRevisaAMano()
        {
            List<LineaNotaAMedias> filas = TresBajasPendientes();
            filas[2].EstadoPre = -1;

            StringAssert.Contains(ReglaTerminarNotaAMedias.Motivo(filas, NOTA), "está apartada (estado -1)");
        }

        [TestMethod]
        public void Motivo_VariosTraspasosOSinTraspaso_SeRevisaAMano()
        {
            List<LineaNotaAMedias> filas = TresBajasPendientes();
            filas[2].NumeroTraspaso = TRASPASO + 1;
            StringAssert.Contains(ReglaTerminarNotaAMedias.Motivo(filas, NOTA), "no llevan un único número de traspaso");

            filas = TresBajasPendientes();
            filas.ForEach(f => f.NumeroTraspaso = null);
            StringAssert.Contains(ReglaTerminarNotaAMedias.Motivo(filas, NOTA), "no llevan un único número de traspaso");
        }

        [TestMethod]
        public void Motivo_ElTraspasoTieneLineasDeOtraCosa_SeRevisaAMano()
        {
            List<LineaNotaAMedias> filas = TresBajasPendientes();
            filas.ForEach(f => f.LineasDelTraspasoEnDiario = 4);

            StringAssert.Contains(ReglaTerminarNotaAMedias.Motivo(filas, NOTA), "que no son de la nota");
        }

        [TestMethod]
        public void SqlLineasAMedias_MiraElExtractoYBloqueaSiSePide()
        {
            string sql = RepositorioNotasAMediasSql.SQL_LINEAS_A_MEDIAS;
            StringAssert.Contains(sql, "FROM ExtractoProducto e");
            StringAssert.Contains(sql, "e.LinPedido = p.LinPedido");
            StringAssert.Contains(sql, "e.Diario = p.Diario");
            StringAssert.Contains(sql, "p.Diario = @p2");
            StringAssert.Contains(sql, "l.[Número] = @p1");
            StringAssert.Contains(string.Format(sql, " WITH (UPDLOCK, HOLDLOCK)"), "FROM PreExtrProducto p WITH (UPDLOCK, HOLDLOCK)");
        }
    }
}
