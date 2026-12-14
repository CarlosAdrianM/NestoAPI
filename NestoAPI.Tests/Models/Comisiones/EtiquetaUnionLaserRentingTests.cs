using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Models.Comisiones.Estetica;

namespace NestoAPI.Tests.Models.Comisiones
{
    /// <summary>
    /// Carlos 14/12/26: el abono de una factura de renting sumaba en la venta de Unión Láser en vez de restar
    /// (DV: Hidra 7 facturada en NV2602585, abonada en NV2603660 y vuelta a facturar en NV2603951: comisionó tres veces).
    /// </summary>
    [TestClass]
    public class EtiquetaUnionLaserRentingTests
    {
        [TestMethod]
        public void VentaRentingDeLaLinea_Venta_EsEl75PorCientoDeLaTarifa()
        {
            Assert.AreEqual(1233.75M, EtiquetaUnionLaser.VentaRentingDeLaLinea(1645M, 1));
        }

        [TestMethod]
        public void VentaRentingDeLaLinea_Abono_Resta()
        {
            Assert.AreEqual(-1233.75M, EtiquetaUnionLaser.VentaRentingDeLaLinea(1645M, -1));
        }

        [TestMethod]
        public void VentaRentingDeLaLinea_FacturadaAbonadaYRefacturada_ComisionaUnaVez()
        {
            decimal total = EtiquetaUnionLaser.VentaRentingDeLaLinea(1645M, 1)
                + EtiquetaUnionLaser.VentaRentingDeLaLinea(1645M, -1)
                + EtiquetaUnionLaser.VentaRentingDeLaLinea(1645M, 1);
            Assert.AreEqual(1233.75M, total);
        }

        [TestMethod]
        public void VentaRentingDeLaLinea_LineaDeTextoSinTarifa_NoAporta()
        {
            Assert.AreEqual(0M, EtiquetaUnionLaser.VentaRentingDeLaLinea(null, 1));
            Assert.AreEqual(0M, EtiquetaUnionLaser.VentaRentingDeLaLinea(0M, 0));
        }

        [TestMethod]
        public void VentaRentingDeLaLinea_LaCantidadSoloDaElSigno_NoMultiplica()
        {
            Assert.AreEqual(750M, EtiquetaUnionLaser.VentaRentingDeLaLinea(1000M, 3));
            Assert.AreEqual(750M, EtiquetaUnionLaser.VentaRentingDeLaLinea(1000M, null));
        }
    }
}
