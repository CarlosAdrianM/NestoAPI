using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Stocks
{
    /// <summary>Incidencia 1750, corte 0: el núcleo común del reparto por antigüedad.</summary>
    [TestClass]
    public class AdjudicacionPorAntiguedadTests
    {
        private static readonly DateTime LUNES = new DateTime(2026, 12, 21, 10, 0, 0);

        private static LineaPedidoPicking Linea(int id, int cantidad, DateTime modificacion, string producto = "A",
            byte tipo = Constantes.TiposLineaVenta.PRODUCTO)
        {
            return new LineaPedidoPicking { Id = id, Producto = producto, Cantidad = cantidad, FechaModificacion = modificacion, TipoLinea = tipo };
        }

        [TestMethod]
        public void Ordenar_PorFechaYLuegoPorNumeroDeOrden()
        {
            var lineas = new List<LineaPedidoPicking>
            {
                Linea(5, 1, LUNES.AddHours(1)),
                Linea(9, 1, LUNES),
                Linea(3, 1, LUNES)
            };

            CollectionAssert.AreEqual(new[] { 3, 9, 5 }, AdjudicacionPorAntiguedad.Ordenar(lineas).Select(l => l.Id).ToArray());
        }

        [TestMethod]
        public void EsAnterior_ElMismoOrdenQueOrdenar()
        {
            Assert.IsTrue(AdjudicacionPorAntiguedad.EsAnterior(Linea(9, 1, LUNES), Linea(1, 1, LUNES.AddMinutes(1))));
            Assert.IsTrue(AdjudicacionPorAntiguedad.EsAnterior(Linea(3, 1, LUNES), Linea(9, 1, LUNES)));
            Assert.IsFalse(AdjudicacionPorAntiguedad.EsAnterior(Linea(9, 1, LUNES), Linea(3, 1, LUNES)));
            Assert.IsFalse(AdjudicacionPorAntiguedad.EsAnterior(Linea(3, 1, LUNES), Linea(3, 1, LUNES)));
        }

        [TestMethod]
        public void Delante_SoloLasAnterioresDelMismoProductoConCantidadPositiva()
        {
            LineaPedidoPicking mia = Linea(10, 2, LUNES);
            var todas = new List<LineaPedidoPicking>
            {
                Linea(1, 3, LUNES.AddDays(-1)),                                      // cuenta
                Linea(2, 4, LUNES.AddDays(-1), producto: "B"),                       // otro producto
                Linea(3, -1, LUNES.AddDays(-1)),                                     // abono
                Linea(4, 5, LUNES.AddDays(-1), tipo: Constantes.TiposLineaVenta.TEXTO),
                Linea(5, 7, LUNES.AddDays(1)),                                       // posterior
                Linea(9, 1, LUNES),                                                  // misma fecha, Nº_Orden menor: cuenta
                mia
            };

            Assert.AreEqual(4, AdjudicacionPorAntiguedad.Delante(mia, todas));
        }

        [TestMethod]
        public void MeCorrespondeDelPool_LoQueQuedaTrasLasAnteriores()
        {
            Assert.AreEqual(1, AdjudicacionPorAntiguedad.MeCorrespondeDelPool(cantidad: 1, pool: 2, delante: 1));
            Assert.AreEqual(0, AdjudicacionPorAntiguedad.MeCorrespondeDelPool(cantidad: 1, pool: 1, delante: 1));
            Assert.AreEqual(2, AdjudicacionPorAntiguedad.MeCorrespondeDelPool(cantidad: 5, pool: 3, delante: 1));
            Assert.AreEqual(0, AdjudicacionPorAntiguedad.MeCorrespondeDelPool(cantidad: 5, pool: 1, delante: 3));
        }

        [TestMethod]
        public void Pool_AlgeteMasTiendasMasEnCamino()
        {
            Assert.AreEqual(6, AdjudicacionPorAntiguedad.Pool(new StockProducto { StockDisponible = 1, StockTienda = 2, EnCamino = 3 }));
            Assert.AreEqual(0, AdjudicacionPorAntiguedad.Pool(null));
        }
    }
}
