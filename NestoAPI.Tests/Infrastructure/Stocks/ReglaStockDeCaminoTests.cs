using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Stocks
{
    /// <summary>NestoAPI#938 (novedad 1734): lo que hay en el almacén y lo que viene de camino en una reposición.</summary>
    [TestClass]
    public class ReglaStockDeCaminoTests
    {
        [DataTestMethod]
        // stock, pendiente de entregar, pendiente de reposición → en el almacén, de camino
        [DataRow(0, 0, 1, 0, 1, DisplayName = "Novedad 1734: nada en Algete y una de camino")]
        [DataRow(3, 1, 0, 2, 0, DisplayName = "Sin reposición: todo está ya")]
        [DataRow(2, 0, 1, 2, 1, DisplayName = "Dos en el almacén y una más de camino")]
        [DataRow(5, 6, 2, 0, 1, DisplayName = "Lo pendiente se lleva lo que hay y parte de lo que viene")]
        [DataRow(1, 1, 1, 0, 1, DisplayName = "La que hay está comprometida: la libre es la que viene")]
        [DataRow(3, 0, -1, 2, 0, DisplayName = "Una sale en una reposición: no está libre y no viene nada")]
        [DataRow(1, 0, -2, 0, 0, DisplayName = "Sale más de lo que hay: cero, nunca negativo")]
        [DataRow(0, 3, 1, 0, 0, DisplayName = "Lo que viene ya está comprometido entero")]
        [DataRow(-1, 0, 2, 0, 1, DisplayName = "Stock negativo: nada en el almacén y solo queda libre lo que cuenta el disponible")]
        public void Repartir_LasDosPartesSumanElDisponible(int stock, int pendiente, int reposicion, int enAlmacen, int deCamino)
        {
            var producto = new ProductoDTO.StockProducto { Stock = stock, PendienteEntregar = pendiente, PendienteReposicion = reposicion };

            DisponibleSegunDondeEsta resultado = ReglaStockDeCamino.Repartir(producto);

            Assert.AreEqual(enAlmacen, resultado.EnAlmacen, "En el almacén");
            Assert.AreEqual(deCamino, resultado.DeCamino, "De camino");
            Assert.AreEqual(producto.CantidadDisponible, resultado.EnAlmacen + resultado.DeCamino, "Suman el disponible de siempre");
        }

        [TestMethod]
        public void Repartir_SinDatos_CeroYCero()
        {
            DisponibleSegunDondeEsta resultado = ReglaStockDeCamino.Repartir(null);

            Assert.AreEqual(0, resultado.EnAlmacen);
            Assert.AreEqual(0, resultado.DeCamino);
        }
    }
}
