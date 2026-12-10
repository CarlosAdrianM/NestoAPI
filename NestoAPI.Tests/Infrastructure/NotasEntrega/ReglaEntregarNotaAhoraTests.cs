using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.NotasEntrega;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.NotasEntrega
{
    /// <summary>
    /// Sugerencia 1608 (incidencia 1607, 04/12/26): «Entregar ahora» una nota de entrega que se da en mano. Caso real: NE931675, nota
    /// automática del pedido 931633 (lo pendiente ya facturado), almacén ALC, línea en curso sin picking y a 31/12/2099.
    /// </summary>
    [TestClass]
    public class ReglaEntregarNotaAhoraTests
    {
        private static EstadoNotaPacking Estado(bool nota = true, string tipo = null, bool enCurso = true, bool picking = false,
            bool envio = false, string ruta = "FW")
            => new EstadoNotaPacking
            {
                NotaEntrega = nota,
                Tipo = tipo,
                TieneLineasEnCurso = enCurso,
                TienePicking = picking,
                TieneEnvio = envio,
                Ruta = ruta
            };

        [TestMethod]
        public void Motivo_NotaDeEntregaEnCursoSinPickingNiEnvio_SePuede()
        {
            Assert.IsNull(ReglaEntregarNotaAhora.Motivo(Estado(), 931675));
            Assert.IsNull(ReglaEntregarNotaAhora.Motivo(Estado(tipo: "Entrega "), 931675), "Sin fila o con «Entrega» es de entrega");
        }

        [TestMethod]
        public void Motivo_NoExisteONoEsNota_LoDice()
        {
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(null, 1), "No existe el pedido 1");
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(nota: false), 931633), "no es una nota de entrega");
        }

        [TestMethod]
        public void Motivo_NotaDeRecogidaODeCobro_NoSeEntrega()
        {
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(tipo: "Recogida"), 929554), "es de recogida");
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(tipo: "cobro"), 929555), "es de cobro");
        }

        [TestMethod]
        public void Motivo_SinLineasEnCurso_NoHayNadaQueEntregar()
        {
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(enCurso: false), 931675), "no tiene nada en curso que entregar");
        }

        [TestMethod]
        public void Motivo_ConPicking_VaPorElPacking()
        {
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(picking: true), 931675), "ya tiene picking");
        }

        [TestMethod]
        public void Motivo_ConEnvioGrabado_SeEntregaConEseEnvio()
        {
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(envio: true), 931675), "ya tiene un envío grabado");
        }

        [TestMethod]
        public void Motivo_RutaDelRepartoPropio_LaEntregaElRepartidor()
        {
            // AT y 16 son las rutas propias por defecto: al procesarla, Facturar rutas le crearía la parada
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(ruta: "AT "), 931675), "reparto propio (ruta AT)");
            StringAssert.Contains(ReglaEntregarNotaAhora.Motivo(Estado(ruta: "16"), 931675), "la entrega el repartidor");
        }

        [TestMethod]
        public async Task MotivoNoEntregarAhora_LeeDelRepositorio()
        {
            var repositorio = A.Fake<IRepositorioEstadoNotaPacking>();
            A.CallTo(() => repositorio.Leer("1", 931675)).Returns(Estado(picking: true));

            string motivo = await new GuardiaNotaSinPacking(repositorio).MotivoNoEntregarAhora("1", 931675);

            StringAssert.Contains(motivo, "ya tiene picking");
        }

        [TestMethod]
        public void SqlEstado_LeeSiHayLineasEnCurso()
        {
            StringAssert.Contains(RepositorioEstadoNotaPacking.SQL_ESTADO, "AS TieneLineasEnCurso");
        }

        [TestMethod]
        public void Motivo_NotaQueSeQuedoAMedias_NoSeEntregaOtraVezYSeDiceQueAviseAInformatica()
        {
            // Incidencia 1629: la segunda llamada del caso respondió «no tiene nada en curso que entregar», que no explica nada
            EstadoNotaPacking estado = Estado(enCurso: false);
            estado.LineasAMedias = 3;

            Assert.AreEqual("La nota 931999 ya consta como entregada, pero la baja de stock de 3 líneas se quedó a medias. " +
                "No la vuelva a entregar: avise a Informática para terminarla.", ReglaEntregarNotaAhora.Motivo(estado, 931999));
        }

        [TestMethod]
        public void SqlEstado_CuentaLasLineasAMedias()
        {
            StringAssert.Contains(RepositorioEstadoNotaPacking.SQL_ESTADO, "AS LineasAMedias");
            StringAssert.Contains(RepositorioEstadoNotaPacking.SQL_ESTADO, "p.Diario = '_EntregFac'");
            StringAssert.Contains(RepositorioEstadoNotaPacking.SQL_ESTADO, "l.Estado = -2");
        }
    }
}
