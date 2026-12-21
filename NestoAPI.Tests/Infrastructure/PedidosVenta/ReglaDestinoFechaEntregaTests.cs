using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models.PedidosVenta;
using System.Collections.Generic;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1745 (Alberto Sancho, 21/12/26): un pedido de Algete con «Recoge en tienda» marcada decía a la vez «Se entrega a
    /// la agencia hoy». A dónde va el pedido cuando sale.
    /// </summary>
    [TestClass]
    public class ReglaDestinoFechaEntregaTests
    {
        [TestMethod]
        public void Destino_RutaDeRecogida_EsRecogidaConSuAlmacen()
        {
            Assert.AreEqual(FechaEntregaAgenciaDTO.DESTINO_RECOGIDA, ReglaDestinoFechaEntrega.Destino("AM ", porNuestraRuta: false));
            Assert.AreEqual("ALG", ReglaDestinoFechaEntrega.AlmacenRecogida("AM "));
            Assert.AreEqual("REI", ReglaDestinoFechaEntrega.AlmacenRecogida("rei"));
            Assert.AreEqual("ALC", ReglaDestinoFechaEntrega.AlmacenRecogida("ALC"));
        }

        [TestMethod]
        public void Destino_RutaDeAgencia_EsAgenciaYSinAlmacen()
        {
            Assert.AreEqual(FechaEntregaAgenciaDTO.DESTINO_AGENCIA, ReglaDestinoFechaEntrega.Destino("FW", porNuestraRuta: false));
            Assert.IsNull(ReglaDestinoFechaEntrega.AlmacenRecogida("FW"));
            Assert.IsNull(ReglaDestinoFechaEntrega.AlmacenRecogida(null));
        }

        [TestMethod]
        public void Destino_NuestraRuta_EsNuestraRuta()
        {
            Assert.AreEqual(FechaEntregaAgenciaDTO.DESTINO_NUESTRA_RUTA, ReglaDestinoFechaEntrega.Destino("16", porNuestraRuta: true));
        }

        [TestMethod]
        public void RutaParaCalcular_ConLaCasillaMarcadaEnAlgete_EsLaDeRecogida()
        {
            var lineas = new List<LineaPedidoVentaDTO> { new LineaPedidoVentaDTO { almacen = "ALG", tipoLinea = 1, estado = 1, Producto = "A", Cantidad = 1 } };

            Assert.AreEqual("AM", ReglaDestinoFechaEntrega.RutaParaCalcular("FW", true, lineas));
            Assert.AreEqual("FW", ReglaDestinoFechaEntrega.RutaParaCalcular("FW", null, lineas), "Sin marca, la que trae");
            Assert.AreEqual("FW", ReglaDestinoFechaEntrega.RutaParaCalcular("FW", false, lineas));
        }

        [TestMethod]
        public void RutaParaCalcular_SinAlmacenQueSeaTienda_LaQueTrae()
        {
            var lineas = new List<LineaPedidoVentaDTO> { new LineaPedidoVentaDTO { almacen = "XYZ", tipoLinea = 1, estado = 1, Producto = "A", Cantidad = 1 } };

            Assert.AreEqual("FW", ReglaDestinoFechaEntrega.RutaParaCalcular("FW", true, lineas));
        }
    }
}
