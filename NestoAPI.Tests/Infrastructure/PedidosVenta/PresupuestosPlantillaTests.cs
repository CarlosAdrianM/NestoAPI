using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 1693 (Marta, 15/12/26): «Ampliar en» de la plantilla no enseñaba los presupuestos y, al querer ampliar uno, se creaba
    /// otro. Decisión de Carlos: al crear un presupuesto se enseñan SOLO presupuestos y al crear un pedido SOLO pedidos
    /// (GET api/PlantillaVentas/PedidosPendientes[Detalle] con presupuestos=true), y ampliar un presupuesto con otro deja todo en presupuesto.
    /// </summary>
    [TestClass]
    public class PresupuestosPlantillaTests
    {
        private const short PRESUPUESTO = Constantes.EstadosLineaVenta.PRESUPUESTO;
        private const short PENDIENTE = Constantes.EstadosLineaVenta.PENDIENTE;
        private const short EN_CURSO = Constantes.EstadosLineaVenta.EN_CURSO;
        private const short ALBARAN = Constantes.EstadosLineaVenta.ALBARAN;

        #region La regla: presupuesto vivo para la plantilla

        [TestMethod]
        public void EsPresupuestoVivoParaPlantilla_CasosDeLaRegla()
        {
            Assert.IsTrue(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PRESUPUESTO), Linea(1, PRESUPUESTO) }));
            Assert.IsTrue(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PRESUPUESTO), Linea(1, ALBARAN) }),
                "lo ya servido no cuenta");
            Assert.IsFalse(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PENDIENTE) }), "un pedido");
            Assert.IsFalse(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PRESUPUESTO, picking: 7) }),
                "sin ninguna editable no es vivo (EsPresupuestoVivo)");
            Assert.IsFalse(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PRESUPUESTO), Linea(1, EN_CURSO, picking: 7) }),
                "vivo según EsPresupuestoVivo, pero ya sale en la lista de pedidos: no sale en las dos");
            Assert.IsTrue(TransicionPresupuesto.EsPresupuestoVivo(new[] { Linea(1, PRESUPUESTO), Linea(1, EN_CURSO, picking: 7) }));
            Assert.IsFalse(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(new[] { Linea(1, PRESUPUESTO), Linea(1, PENDIENTE) }),
                "una mezcla (datos viejos) no es presupuesto vivo");
            Assert.IsFalse(TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(null));
        }

        [TestMethod]
        public void LineasPresupuestosVivos_CoincideConLaReglaEnMemoria()
        {
            var documentos = new Dictionary<int, LinPedidoVta[]>
            {
                [1] = new[] { Linea(1, PRESUPUESTO), Linea(1, PRESUPUESTO) },
                [2] = new[] { Linea(2, PRESUPUESTO), Linea(2, ALBARAN) },
                [3] = new[] { Linea(3, PENDIENTE) },
                [4] = new[] { Linea(4, PRESUPUESTO, picking: 7) },
                [5] = new[] { Linea(5, PRESUPUESTO), Linea(5, EN_CURSO, picking: 7) },
                [6] = new[] { Linea(6, PRESUPUESTO), Linea(6, PENDIENTE) },
                [7] = new[] { Linea(7, PRESUPUESTO, picking: 7), Linea(7, PRESUPUESTO) },
                [8] = new[] { Linea(8, Constantes.EstadosLineaVenta.FACTURA) },
            };
            var todas = documentos.Values.SelectMany(l => l).Concat(new[] { Linea(9, PRESUPUESTO, cliente: "99999") }).ToList();

            List<int> porSql = TransicionPresupuesto.LineasPresupuestosVivos(todas.AsQueryable(), "1", "40535")
                .Select(l => l.Número).Distinct().OrderBy(n => n).ToList();
            List<int> enMemoria = documentos.Where(d => TransicionPresupuesto.EsPresupuestoVivoParaPlantilla(d.Value))
                .Select(d => d.Key).OrderBy(n => n).ToList();

            CollectionAssert.AreEqual(enMemoria, porSql);
            CollectionAssert.AreEqual(new[] { 1, 2, 7 }, porSql);
            Assert.IsTrue(TransicionPresupuesto.LineasPresupuestosVivos(todas.AsQueryable(), "1", "40535").All(l => l.Estado == PRESUPUESTO),
                "solo las líneas en presupuesto (no la del albarán del 2)");
        }

        #endregion

        #region Los dos GET

        [TestMethod]
        public void PedidosPendientesDetalle_ConPresupuestos_SoloPresupuestosVivosDelMasRecienteAlMasAntiguo()
        {
            var controller = Controller(
                new[] { Cabecera(930001), Cabecera(930002), Cabecera(930003), Cabecera(930004), Cabecera(930005) },
                new[]
                {
                    Linea(930001, PRESUPUESTO, baseImponible: 10M), Linea(930001, PRESUPUESTO, baseImponible: 5M), Linea(930001, ALBARAN, baseImponible: 99M),
                    Linea(930002, PENDIENTE, baseImponible: 20M),
                    Linea(930003, PRESUPUESTO, baseImponible: 30M),
                    Linea(930004, PRESUPUESTO, baseImponible: 40M), Linea(930004, EN_CURSO, picking: 7, baseImponible: 1M),
                    Linea(930005, PRESUPUESTO, picking: 7, baseImponible: 50M)
                });

            List<PedidoPendientePlantillaDTO> presupuestos = controller.GetPedidosPendientesDetalle("1", "40535", presupuestos: true);

            CollectionAssert.AreEqual(new[] { 930003, 930001 }, presupuestos.Select(p => p.Numero).ToList(), "del más reciente al más antiguo");
            Assert.IsTrue(presupuestos.All(p => p.EsPresupuesto));
            PedidoPendientePlantillaDTO primero = presupuestos.Single(p => p.Numero == 930001);
            Assert.AreEqual(2, primero.NumeroLineas, "solo sus líneas en presupuesto");
            Assert.AreEqual(15M, primero.BaseImponible);
            Assert.IsFalse(primero.TienePicking);
            CollectionAssert.AreEqual(new[] { 930003, 930001 }, controller.GetPedidosPendientes("1", "40535", presupuestos: true),
                "NestoApp: los mismos números y en el mismo orden");
        }

        [TestMethod]
        public void PedidosPendientesDetalle_SinElParametro_LoDeSiempreConEsPresupuestoAditivo()
        {
            var controller = Controller(
                new[] { Cabecera(930001), Cabecera(930002), Cabecera(930004) },
                new[]
                {
                    Linea(930001, PRESUPUESTO),
                    Linea(930002, PENDIENTE, baseImponible: 20M), Linea(930002, EN_CURSO, picking: 7, baseImponible: 2M),
                    Linea(930004, PRESUPUESTO, baseImponible: 40M), Linea(930004, EN_CURSO, picking: 7, baseImponible: 1M)
                });

            List<PedidoPendientePlantillaDTO> pedidos = controller.GetPedidosPendientesDetalle("1", "40535");

            CollectionAssert.AreEqual(new[] { 930002, 930004 }, pedidos.Select(p => p.Numero).ToList(), "por número, sin el presupuesto 930001");
            Assert.AreEqual(22M, pedidos[0].BaseImponible);
            Assert.IsFalse(pedidos[0].EsPresupuesto);
            Assert.IsTrue(pedidos[1].EsPresupuesto, "presupuesto vivo con líneas en picking: sale (como siempre) en la de pedidos, marcado");
            Assert.AreEqual(1, pedidos[1].NumeroLineas, "las líneas de la lista de siempre (-1..1)");
            CollectionAssert.AreEquivalent(new[] { 930002, 930004 }, controller.GetPedidosPendientes("1", "40535"));
            Assert.AreEqual(0, controller.GetPedidosPendientesDetalle("1", "40535", presupuestos: true).Count(p => p.Numero == 930004),
                "y no sale en las dos");
        }

        [TestMethod]
        public void PedidosPendientes_ConPresupuestos_ElTope()
        {
            var cabeceras = Enumerable.Range(1, TOPE + 5).Select(n => Cabecera(930000 + n)).ToArray();
            var lineas = Enumerable.Range(1, TOPE + 5).Select(n => Linea(930000 + n, PRESUPUESTO)).ToArray();
            var controller = Controller(cabeceras, lineas);

            List<int> numeros = controller.GetPedidosPendientes("1", "40535", presupuestos: true);

            Assert.AreEqual(TOPE, numeros.Count);
            Assert.AreEqual(930000 + TOPE + 5, numeros[0]);
            Assert.AreEqual(TOPE, controller.GetPedidosPendientesDetalle("1", "40535", presupuestos: true).Count);
        }

        private const int TOPE = PlantillaVentasController.MAXIMO_PRESUPUESTOS_PLANTILLA;

        #endregion

        #region Unir: ampliar un presupuesto

        [TestMethod]
        public void Unir_PresupuestoNuevoSobrePresupuesto_TodasLasLineasEnPresupuestoYSinPortesDeMas()
        {
            PedidoVentaDTO original = Dto(930001, true, LineaDto(1, PRESUPUESTO, "A"), PortesDto(2, PRESUPUESTO));
            PedidoVentaDTO ampliacion = Dto(0, true, LineaDto(0, PRESUPUESTO, "B"), LineaDto(0, PRESUPUESTO, "C"), PortesDto(0, PRESUPUESTO),
                ReembolsoDto(PRESUPUESTO));

            GestorPedidosVenta.ComprobarPresupuestoAlUnir(original, ampliacion);
            GestorPedidosVenta.MoverLineasAmpliacionAPedidoOriginal(original, ampliacion);

            CollectionAssert.AreEquivalent(new[] { "A", "62400005", "B", "C" }, original.Lineas.Select(l => l.Producto).ToList(),
                "las de la ampliación pasan; sus portes y su reembolso no (el PUT los calcula sobre el presupuesto que ya los cuenta)");
            Assert.IsTrue(original.Lineas.All(l => l.estado == PRESUPUESTO));
            Assert.IsTrue(original.EsPresupuesto, "el correo dice «Presupuesto» (GestorPresupuestos.TEXTO_PEDIDO)");
            Assert.AreEqual(0, ampliacion.Lineas.Count);

            // Lo que hará el PUT del original con lo que hay en la BD: ni acepta el presupuesto ni mezcla; las nuevas nacen en presupuesto
            var lineasBD = new List<LinPedidoVta> { LineaOrden(1, PRESUPUESTO), LineaOrden(2, PRESUPUESTO) };
            TransicionPresupuesto.Decision decision = TransicionPresupuesto.Decidir(lineasBD, original);
            Assert.IsFalse(decision.EsAceptarPresupuesto, "no se valida como pedido aceptado ni se le da fecha prometida");
            Assert.IsFalse(decision.EsPasarAPresupuesto);
            Assert.IsFalse(TransicionPresupuesto.HayMezclaEnLineasExistentesDelDto(original.Lineas));
            bool vivo = TransicionPresupuesto.EsPresupuestoVivo(lineasBD);
            foreach (LineaPedidoVentaDTO nueva in original.Lineas.Where(l => l.id == 0))
            {
                Assert.AreEqual(PRESUPUESTO, TransicionPresupuesto.EstadoLineaNueva(decision, vivo, nueva.estado));
                lineasBD.Add(LineaOrden(0, PRESUPUESTO));
            }
            Assert.IsFalse(TransicionPresupuesto.HayMezclaPresupuesto(lineasBD));
            Assert.IsTrue(original.Lineas.All(l => l.picking == 0), "sin picking");
        }

        [TestMethod]
        public void Unir_DosPresupuestosQueYaExisten_LasLineasPasanYLaAmpliacionSeGuardaVacia()
        {
            PedidoVentaDTO original = Dto(930001, true, LineaDto(1, PRESUPUESTO, "A"));
            PedidoVentaDTO ampliacion = Dto(930002, true, LineaDto(5, PRESUPUESTO, "B"));
            var guardados = new List<(int Numero, List<short> Estados, bool PermitirVacio, bool EsPresupuesto)>();
            Task<IHttpActionResult> Guardar(PedidoVentaDTO p)
            {
                guardados.Add((p.numero, p.Lineas.Select(l => l.estado).ToList(), p.PermitirQuedarSinLineas, p.EsPresupuesto));
                return Task.FromResult<IHttpActionResult>(new StatusCodeResult(System.Net.HttpStatusCode.NoContent, new ControllerDePrueba()));
            }

            GestorPedidosVenta.ComprobarPresupuestoAlUnir(original, ampliacion);
            GestorPedidosVenta.MoverLineasAmpliacionAPedidoOriginal(original, ampliacion);
            GestorPedidosVenta.PersistirUnionCon(Guardar, original, ampliacion).GetAwaiter().GetResult();

            Assert.AreEqual(2, guardados.Count);
            Assert.AreEqual(930002, guardados[0].Numero);
            Assert.AreEqual(0, guardados[0].Estados.Count, "la ampliación se queda sin líneas (antes no pasaba nada)");
            Assert.IsTrue(guardados[0].PermitirVacio);
            Assert.IsTrue(guardados[0].EsPresupuesto, "su PUT no lo toma por «aceptar presupuesto»");
            Assert.AreEqual(930001, guardados[1].Numero);
            CollectionAssert.AreEqual(new[] { PRESUPUESTO, PRESUPUESTO }, guardados[1].Estados);
            Assert.AreEqual(0, original.Lineas.Single(l => l.Producto == "B").id, "entra como línea nueva");
        }

        [TestMethod]
        public void Unir_PresupuestoSobrePedido_ErrorClaroAntesDeGuardarNada()
        {
            var gestor = new GestorQueNoDebeGuardar();
            PedidoVentaDTO original = Dto(930002, false, LineaDto(1, PENDIENTE, "A"));
            PedidoVentaDTO ampliacion = Dto(0, true, LineaDto(0, PRESUPUESTO, "B"));

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() =>
                gestor.UnirPedidos(original, ampliacion).GetAwaiter().GetResult());

            StringAssert.Contains(ex.Message, "930002");
            StringAssert.Contains(ex.Message, "no es un presupuesto");
            Assert.IsFalse(gestor.Guardado, "antes se daba por buena la unión y las líneas del presupuesto se perdían");
            Assert.AreEqual(1, original.Lineas.Count);
            Assert.AreEqual(1, ampliacion.Lineas.Count);
        }

        [TestMethod]
        public void Unir_PedidoSobrePresupuesto_ComoSiempre_PasaAPresupuesto()
        {
            PedidoVentaDTO original = Dto(930001, true, LineaDto(1, PRESUPUESTO, "A"));
            PedidoVentaDTO ampliacion = Dto(0, false, LineaDto(0, EN_CURSO, "B"));

            GestorPedidosVenta.ComprobarPresupuestoAlUnir(original, ampliacion);
            GestorPedidosVenta.MoverLineasAmpliacionAPedidoOriginal(original, ampliacion);

            Assert.AreEqual(PRESUPUESTO, original.Lineas.Single(l => l.Producto == "B").estado);
        }

        [TestMethod]
        public void Unir_PedidoSobrePedido_SinCambios()
        {
            PedidoVentaDTO original = Dto(930002, false, LineaDto(1, PENDIENTE, "A"));
            PedidoVentaDTO ampliacion = Dto(0, false, LineaDto(0, EN_CURSO, "B"), LineaDto(0, ALBARAN, "C"));

            GestorPedidosVenta.ComprobarPresupuestoAlUnir(original, ampliacion);
            GestorPedidosVenta.MoverLineasAmpliacionAPedidoOriginal(original, ampliacion);

            Assert.AreEqual(EN_CURSO, original.Lineas.Single(l => l.Producto == "B").estado);
            Assert.IsTrue(ampliacion.Lineas.Any(l => l.Producto == "C"), "lo servido no se mueve, como siempre");
        }

        private sealed class GestorQueNoDebeGuardar : GestorPedidosVenta
        {
            public GestorQueNoDebeGuardar() : base(A.Fake<IServicioPedidosVenta>()) { }

            public bool Guardado { get; private set; }

            protected override Task PersistirUnion(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
            {
                Guardado = true;
                return Task.CompletedTask;
            }
        }

        private sealed class ControllerDePrueba : ApiController
        {
        }

        #endregion

        #region Ayudas

        private static LinPedidoVta Linea(int numero, short estado, int? picking = null, decimal baseImponible = 1M, string cliente = "40535")
            => new LinPedidoVta
            {
                Empresa = "1",
                Número = numero,
                Nº_Cliente = cliente,
                Estado = estado,
                Picking = picking,
                Base_Imponible = baseImponible,
                Fecha_Entrega = new DateTime(2026, 12, 20)
            };

        private static LinPedidoVta LineaOrden(int orden, short estado)
            => new LinPedidoVta { Empresa = "1", Número = 930001, Nº_Orden = orden, Estado = estado, Picking = 0 };

        private static CabPedidoVta Cabecera(int numero)
            => new CabPedidoVta { Empresa = "1", Número = numero, Nº_Cliente = "40535", Fecha = new DateTime(2026, 12, 1) };

        private static LineaPedidoVentaDTO LineaDto(int id, short estado, string producto)
            => new LineaPedidoVentaDTO { id = id, estado = estado, Producto = producto, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO };

        private static LineaPedidoVentaDTO PortesDto(int id, short estado)
            => new LineaPedidoVentaDTO { id = id, estado = estado, Producto = "62400005", texto = "Portes", tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE };

        private static LineaPedidoVentaDTO ReembolsoDto(short estado)
            => new LineaPedidoVentaDTO { estado = estado, Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL, texto = "Comisión contra reembolso",
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE };

        private static PedidoVentaDTO Dto(int numero, bool esPresupuesto, params LineaPedidoVentaDTO[] lineas)
            => new PedidoVentaDTO { empresa = "1", numero = numero, EsPresupuesto = esPresupuesto, Lineas = new List<LineaPedidoVentaDTO>(lineas) };

        private static PlantillaVentasController Controller(CabPedidoVta[] cabeceras, LinPedidoVta[] lineas)
        {
            var db = A.Fake<NVEntities>();
            A.CallTo(() => db.CabPedidoVtas).Returns(FakeDbSet(cabeceras));
            A.CallTo(() => db.LinPedidoVtas).Returns(FakeDbSet(lineas));
            return new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db);
        }

        private static DbSet<T> FakeDbSet<T>(T[] filas) where T : class
        {
            IQueryable<T> datos = filas.AsQueryable();
            var dbSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)dbSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)dbSet).Provider).Returns(new TestDbAsyncQueryProvider<T>(datos.Provider));
            A.CallTo(() => ((IQueryable<T>)dbSet).Expression).Returns(datos.Expression);
            A.CallTo(() => ((IQueryable<T>)dbSet).ElementType).Returns(datos.ElementType);
            A.CallTo(() => ((IQueryable<T>)dbSet).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            return dbSet;
        }

        #endregion
    }
}
