using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Pedido 932043 (30/11/26): un vendedor modificó desde NestoApp un pedido que no llegaba al mínimo y la línea de portes
    /// llegó vaciada (tipo 2, producto vacío, texto «Portes», cantidad 0, 5 €) con AnadirPortes = true. La BD quedó bien (la
    /// vaciada borrada y unos portes nuevos 62400002, 1 × 5 €), pero el correo «Modificación Pedido» pintó las dos líneas.
    /// </summary>
    [TestClass]
    public class GestorPortesPortesVaciadosTests
    {
        private const string CUENTA_PORTES = "62400002";
        private const string ALG = "ALG";

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_Caso932043_ElCorreoSoloLlevaLosPortesRegenerados()
        {
            var producto = new LineaPedidoVentaDTO { id = 100, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Cantidad = 2, PrecioUnitario = 10 };
            var vaciada = new LineaPedidoVentaDTO { id = 200, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "", texto = "Portes", Cantidad = 0, PrecioUnitario = 5 };
            var regenerada = new LineaPedidoVentaDTO { id = 0, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = CUENTA_PORTES, texto = "Portes", Cantidad = 1, PrecioUnitario = 5 };
            var lineas = new List<LineaPedidoVentaDTO> { producto, vaciada, regenerada };

            // En la BD quedan el producto y los portes nuevos (con su Nº de orden nuevo); la 200 se ha borrado.
            int quitadas = GestorPortes.QuitarLineasPortesQueNoQuedan(lineas, new[] { 100, 300 });

            Assert.AreEqual(1, quitadas);
            CollectionAssert.AreEqual(new[] { producto, regenerada }, lineas);
            Assert.AreEqual(1, lineas.Count(GestorPortes.EsLineaPortesDto), "Una sola línea de portes en el correo");
        }

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_PortesConNumeroDeOrdenViejo_SeQuitan()
        {
            // Segundo PUT con la copia vieja: los portes con el Nº de orden que ya no existe.
            var vieja = new LineaPedidoVentaDTO { id = 200, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = CUENTA_PORTES, texto = "Portes", Cantidad = 1, PrecioUnitario = 5 };
            var lineas = new List<LineaPedidoVentaDTO> { vieja };

            Assert.AreEqual(1, GestorPortes.QuitarLineasPortesQueNoQuedan(lineas, new[] { 300 }));
            Assert.AreEqual(0, lineas.Count);
        }

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_PortesQueSiQuedan_NoSeTocan()
        {
            var portes = new LineaPedidoVentaDTO { id = 300, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = CUENTA_PORTES, texto = "Portes", Cantidad = 1, PrecioUnitario = 5 };
            var lineas = new List<LineaPedidoVentaDTO> { portes };

            Assert.AreEqual(0, GestorPortes.QuitarLineasPortesQueNoQuedan(lineas, new[] { 300 }));
            Assert.AreSame(portes, lineas.Single());
        }

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_ProductoBorrado_SeSigueEnsenandoAcero()
        {
            // Las líneas de producto borradas salen en el correo a 0 («ELIMINADAS»), a propósito: no se tocan.
            var borrada = new LineaPedidoVentaDTO { id = 101, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Cantidad = 0, PrecioUnitario = 10 };
            var lineas = new List<LineaPedidoVentaDTO> { borrada };

            Assert.AreEqual(0, GestorPortes.QuitarLineasPortesQueNoQuedan(lineas, new int[0]));
            Assert.AreEqual(1, lineas.Count);
        }

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_ComisionReembolsoYCuentaAjena_NoSonPortes()
        {
            var reembolso = new LineaPedidoVentaDTO { id = 201, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL, texto = "Comisión contra reembolso", Cantidad = 1 };
            var otraCuenta = new LineaPedidoVentaDTO { id = 202, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "70000000", texto = "Otra cuenta", Cantidad = 0 };
            var sinCuentaNiPortes = new LineaPedidoVentaDTO { id = 203, tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "", texto = "Texto suelto", Cantidad = 0 };
            var lineas = new List<LineaPedidoVentaDTO> { reembolso, otraCuenta, sinCuentaNiPortes };

            Assert.AreEqual(0, GestorPortes.QuitarLineasPortesQueNoQuedan(lineas, new int[0]));
            Assert.AreEqual(3, lineas.Count);
        }

        [TestMethod]
        public void QuitarLineasPortesQueNoQuedan_SinLineas_NoFalla()
        {
            Assert.AreEqual(0, GestorPortes.QuitarLineasPortesQueNoQuedan(null, new[] { 1 }));
            Assert.AreEqual(0, GestorPortes.QuitarLineasPortesQueNoQuedan(new List<LineaPedidoVentaDTO> { null }, null));
        }

        [TestMethod]
        public void EsLineaPortesDto_Caso932043_LaVaciadaSinCuentaEsPortes()
        {
            Assert.IsTrue(GestorPortes.EsLineaPortesDto(new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "", texto = "Portes", Cantidad = 0, PrecioUnitario = 5 }));
            Assert.IsTrue(GestorPortes.EsLineaPortesDto(new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = CUENTA_PORTES + "   ", texto = "Portes", Cantidad = 1 }));
            Assert.IsFalse(GestorPortes.EsLineaPortesDto(new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "", texto = "Portes" }));
        }

        [TestMethod]
        public void LlevaPortesVivos_Caso932043_LaLineaVaciadaYBorradaNoCuenta_ElPutReponeLosPortes()
        {
            // La línea de portes en BD que el bucle de líneas borra (llegó con cantidad 0): no puede contar como «ya lleva portes».
            var portesBD = new LinPedidoVta { Nº_Orden = 200, TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = CUENTA_PORTES, Texto = "Portes", Estado = Constantes.EstadosLineaVenta.PENDIENTE };
            var productoBD = new LinPedidoVta { Nº_Orden = 100, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Estado = Constantes.EstadosLineaVenta.PENDIENTE };
            var lineasBD = new[] { productoBD, portesBD };

            Assert.IsFalse(GestorPortes.LlevaPortesVivos(lineasBD, l => l == portesBD), "Borrada en este PUT: hay que reponerla");
            Assert.IsTrue(GestorPortes.LlevaPortesVivos(lineasBD, l => false), "Sin tocar: ya lleva portes, no se añaden otros");
            Assert.IsTrue(GestorPortes.LlevaPortesVivos(lineasBD, null));
            Assert.IsFalse(GestorPortes.LlevaPortesVivos(null, null));
        }

        [TestMethod]
        public void DebeAnadirPortes_Caso932043_UnVendedorNoQuitaLosPortesAunqueDesmarqueLaCasilla()
        {
            // La regla de siempre (solo Almacén y Compras pueden suprimirlos), con la que el PUT repone los portes borrados.
            Assert.IsTrue(PedidosVentaController.DebeAnadirPortes(puedeSuprimirPortes: false, anadirPortesSolicitado: true, almacen: ALG));
            Assert.IsTrue(PedidosVentaController.DebeAnadirPortes(puedeSuprimirPortes: false, anadirPortesSolicitado: false, almacen: ALG));
        }
    }
}
