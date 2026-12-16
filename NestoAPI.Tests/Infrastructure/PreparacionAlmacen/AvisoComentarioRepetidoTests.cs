using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models.Informes;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    /// <summary>
    /// Sugerencia 1696 (Manuel, 16/12/26): el comentario de picking se repite en cada entrega del pedido. Si ya hubo una entrega anterior,
    /// junto al comentario: «Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.» (papel y Ariadna, LA regla).
    /// </summary>
    [TestClass]
    public class AvisoComentarioRepetidoTests
    {
        private const string EMPRESA = "1";
        private const int PICKING = 100500;
        private const int PEDIDO = 931000;
        private const int OTRO_PEDIDO = 931001;

        // --- La regla ---

        [TestMethod]
        public void Texto_ConComentarioYEntregaAnterior_DiceLaFechaYQueSeCompruebe()
        {
            string aviso = ReglaAvisoComentarioRepetido.Texto("Meter catálogo", true, new DateTime(2026, 11, 25, 17, 3, 0));

            Assert.AreEqual("Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.", aviso);
        }

        [TestMethod]
        public void Texto_NoDiceQueSeIgnore()
        {
            string aviso = ReglaAvisoComentarioRepetido.Texto("Meter catálogo", true, new DateTime(2026, 11, 25));

            Assert.IsFalse(aviso.ToLowerInvariant().Contains("ignor"), "Puede que aquello no saliera la primera vez y haya que mandarlo ahora");
        }

        [TestMethod]
        public void Texto_SinComentario_Nada()
        {
            Assert.IsNull(ReglaAvisoComentarioRepetido.Texto(null, true, new DateTime(2026, 11, 25)));
            Assert.IsNull(ReglaAvisoComentarioRepetido.Texto("   ", true, new DateTime(2026, 11, 25)));
        }

        [TestMethod]
        public void Texto_SinEntregaAnterior_Nada()
        {
            Assert.IsNull(ReglaAvisoComentarioRepetido.Texto("Meter catálogo", false, null));
            Assert.IsNull(ReglaAvisoComentarioRepetido.Texto("Meter catálogo", PEDIDO, new Dictionary<int, DateTime?>()));
            Assert.IsNull(ReglaAvisoComentarioRepetido.Texto("Meter catálogo", PEDIDO, null));
        }

        [TestMethod]
        public void Texto_EntregaSinFecha_LoDiceSinFecha()
        {
            string aviso = ReglaAvisoComentarioRepetido.Texto("Meter catálogo", PEDIDO, new Dictionary<int, DateTime?> { [PEDIDO] = null });

            Assert.AreEqual("Este comentario ya salió en una entrega anterior. Compruebe si ya se envió.", aviso);
        }

        [TestMethod]
        public void EsLineaEntregada_SoloProductoConCantidadEnAlbaranOFactura()
        {
            Assert.IsTrue(ReglaEntregaAnterior.EsLineaEntregada(2, 1, 3));
            Assert.IsTrue(ReglaEntregaAnterior.EsLineaEntregada(4, 1, 1));
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(1, 1, 3), "En curso: es esta entrega");
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(-1, 1, 3), "Pendiente");
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(2, 2, 1), "Portes (cuenta contable)");
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(2, 0, 1), "Texto");
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(2, 1, -1), "Abono");
            Assert.IsFalse(ReglaEntregaAnterior.EsLineaEntregada(2, 1, null));
        }

        [TestMethod]
        public void SqlUltimasEntregas_ConNolockYFueraDeEstePicking()
        {
            StringAssert.Contains(ReglaEntregaAnterior.SQL_ULTIMAS_ENTREGAS, "WITH (NOLOCK)");
            StringAssert.Contains(ReglaEntregaAnterior.SQL_ULTIMAS_ENTREGAS, "ISNULL(l.Picking, 0) <> @picking", "Un packing reimpreso con su albarán no es «entrega anterior»");
            StringAssert.Contains(ReglaEntregaAnterior.SQL_ULTIMAS_ENTREGAS, ReglaEntregaAnterior.SQL_LINEA_ENTREGADA);
        }

        [TestMethod]
        public async Task LeerUltimasEntregas_SinPedidos_NoConsulta()
        {
            // Sin base de datos: si consultara, reventaría
            Dictionary<int, DateTime?> leidas = await ReglaEntregaAnterior.LeerUltimasEntregasAsync(null, PICKING, new int[0]);

            Assert.AreEqual(0, leidas.Count);
        }

        // --- Ariadna (PedidoPackingAlmacenDTO.AvisoComentario) ---

        private static FilaPackingAlmacen Fila(int pedido, string comentario) => new FilaPackingAlmacen
        {
            Pedido = pedido, Cliente = "20000", Contacto = "0", Nombre = "CLIENTE", LineaPedido = pedido * 10, Producto = "17404",
            Descripcion = "PRODUCTO", CodigoBarras = "8437020512176", Cantidad = 1, ComentarioPicking = comentario
        };

        [TestMethod]
        public void RepartirAvisosComentario_SoloLosPedidosConComentarioYEntregaAnterior()
        {
            PackingAlmacenDTO packing = ServicioPreparacionAlmacen.MontarPacking(EMPRESA, PICKING, new[]
            {
                Fila(PEDIDO, "Meter catálogo  "), Fila(OTRO_PEDIDO, "Regalo de bienvenida")
            });

            ServicioPreparacionAlmacen.RepartirAvisosComentario(packing, new Dictionary<int, DateTime?> { [PEDIDO] = new DateTime(2026, 11, 25) });

            List<PedidoPackingAlmacenDTO> pedidos = packing.Entregas.SelectMany(e => e.Pedidos).ToList();
            Assert.AreEqual("Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.", pedidos.Single(p => p.Pedido == PEDIDO).AvisoComentario);
            Assert.IsNull(pedidos.Single(p => p.Pedido == OTRO_PEDIDO).AvisoComentario, "Sin entrega anterior");
        }

        [TestMethod]
        public async Task LeerPacking_PideLasEntregasSoloDeLosPedidosConComentario()
        {
            IRepositorioPreparacionAlmacen repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            A.CallTo(() => repositorio.LeerLineasPacking(EMPRESA, PICKING, null))
                .Returns(new List<FilaPackingAlmacen> { Fila(PEDIDO, "Meter catálogo"), Fila(OTRO_PEDIDO, null) });
            A.CallTo(() => repositorio.LeerUltimasEntregasAnteriores(PICKING, A<IEnumerable<int>>.Ignored))
                .Returns(new Dictionary<int, DateTime?> { [PEDIDO] = new DateTime(2026, 11, 25) });
            var servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>());

            PackingAlmacenDTO packing = await servicio.LeerPacking(EMPRESA, PICKING);

            A.CallTo(() => repositorio.LeerUltimasEntregasAnteriores(PICKING,
                A<IEnumerable<int>>.That.Matches(p => p.SequenceEqual(new[] { PEDIDO })))).MustHaveHappenedOnceExactly();
            Assert.IsNotNull(packing.Entregas.SelectMany(e => e.Pedidos).Single(p => p.Pedido == PEDIDO).AvisoComentario);
        }

        [TestMethod]
        public async Task LeerPacking_SinComentarios_NoConsultaLasEntregas()
        {
            IRepositorioPreparacionAlmacen repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            A.CallTo(() => repositorio.LeerLineasPacking(EMPRESA, PICKING, null))
                .Returns(new List<FilaPackingAlmacen> { Fila(PEDIDO, null) });
            var servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>());

            _ = await servicio.LeerPacking(EMPRESA, PICKING);

            A.CallTo(() => repositorio.LeerUltimasEntregasAnteriores(A<int>.Ignored, A<IEnumerable<int>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task LeerPacking_SiFallaLaLecturaDeEntregas_ElPackingSaleSinAviso()
        {
            IRepositorioPreparacionAlmacen repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            A.CallTo(() => repositorio.LeerLineasPacking(EMPRESA, PICKING, null))
                .Returns(new List<FilaPackingAlmacen> { Fila(PEDIDO, "Meter catálogo") });
            A.CallTo(() => repositorio.LeerUltimasEntregasAnteriores(A<int>.Ignored, A<IEnumerable<int>>.Ignored))
                .Throws(new InvalidOperationException("sin conexión"));
            var servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>());

            PackingAlmacenDTO packing = await servicio.LeerPacking(EMPRESA, PICKING);

            PedidoPackingAlmacenDTO pedido = packing.Entregas.Single().Pedidos.Single();
            Assert.AreEqual("Meter catálogo", pedido.ComentarioPicking);
            Assert.IsNull(pedido.AvisoComentario);
        }

        // --- Papel (GeneradorPdfPacking) ---

        private static PackingDTO LineaPapel(int pedido, string comentario) => new PackingDTO
        {
            Número = pedido, NºCliente = "20000", Contacto = "0", Direccion = "C/ MAYOR 1", ComentarioPicking = comentario,
            NºProducto = "17404", Descripcion = "PRODUCTO", Cantidad = 1, Tipo = "Picking"
        };

        [TestMethod]
        public void Agrupar_ElAvisoVaConSuPedidoYSoloSiTieneComentario()
        {
            var avisos = new Dictionary<int, string>
            {
                [PEDIDO] = "Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.",
                [OTRO_PEDIDO] = "No debería salir: el pedido no tiene comentario"
            };

            List<BloqueClientePacking> bloques = GeneradorPdfPacking.Agrupar(new List<PackingDTO>
            {
                LineaPapel(PEDIDO, "Meter catálogo"), LineaPapel(OTRO_PEDIDO, null)
            }, avisos);

            List<GrupoPedidoPacking> pedidos = bloques.SelectMany(b => b.Pedidos).ToList();
            Assert.AreEqual(avisos[PEDIDO], pedidos.Single(p => p.Numero == PEDIDO).AvisoComentario);
            Assert.IsNull(pedidos.Single(p => p.Numero == OTRO_PEDIDO).AvisoComentario);
        }

        [TestMethod]
        public void Agrupar_SinAvisos_ComoAntes()
        {
            List<BloqueClientePacking> bloques = GeneradorPdfPacking.Agrupar(new List<PackingDTO> { LineaPapel(PEDIDO, "Meter catálogo") });

            Assert.IsNull(bloques.Single().Pedidos.Single().AvisoComentario);
        }

        [TestMethod]
        public void GenerarPdf_ConAviso_NoRompe()
        {
            var avisos = new Dictionary<int, string> { [PEDIDO] = "Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió." };

            System.Net.Http.ByteArrayContent pdf = new GeneradorPdfPacking().GenerarPdf(PICKING, new List<PackingDTO> { LineaPapel(PEDIDO, "Meter catálogo") }, avisos);

            Assert.IsTrue(pdf.ReadAsByteArrayAsync().Result.Length > 0);
        }
    }
}
