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
    /// Pedido 932043 (Carlos 30/11/26: «Sí, crea esa regla»): quien no puede suprimir los portes (todos menos Almacén y Compras)
    /// tampoco cambia su importe. Si deja la línea viva pero le baja el precio, le pone descuento o le cambia la cantidad, la API
    /// le devuelve en silencio los valores guardados; unos portes nuevos no valen menos que los que calcula la API.
    /// </summary>
    [TestClass]
    public class GestorPortesImporteProtegidoTests
    {
        private const string CUENTA_PORTES = "62400002";
        private const int ORDEN_PORTES = 500;

        private static LinPedidoVta PortesGuardados(decimal precio = 5, short cantidad = 1)
        {
            return new LinPedidoVta
            {
                Nº_Orden = ORDEN_PORTES,
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = CUENTA_PORTES,
                Texto = "Portes",
                Cantidad = cantidad,
                Precio = precio,
                Descuento = 0,
                DescuentoProducto = 0,
                Aplicar_Dto = true,
                Estado = Constantes.EstadosLineaVenta.PENDIENTE
            };
        }

        private static LineaPedidoVentaDTO PortesDto(int id = ORDEN_PORTES, decimal precio = 5, int cantidad = 1)
        {
            return new LineaPedidoVentaDTO
            {
                id = id,
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = CUENTA_PORTES,
                texto = "Portes",
                Cantidad = cantidad,
                PrecioUnitario = precio,
                estado = Constantes.EstadosLineaVenta.PENDIENTE
            };
        }

        private static ResultadoPortes ConPortes(decimal importe = 5)
            => new ResultadoPortes { ImportePortes = importe, PortesGratis = false, CuentaPortes = CUENTA_PORTES };

        // ---- Líneas de portes ya guardadas (PUT) ----

        [TestMethod]
        public void Restaurar_VendedorBajaElPrecioA0_VuelveElGuardado()
        {
            var dto = PortesDto(precio: 0);

            int restauradas = GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() });

            Assert.AreEqual(1, restauradas);
            Assert.AreEqual(5m, dto.PrecioUnitario);
            Assert.AreEqual(5m, dto.BaseImponible);
        }

        [TestMethod]
        public void Restaurar_VendedorPoneDescuentoDeLinea_SeQuita()
        {
            var dto = PortesDto();
            dto.DescuentoLinea = 1m;

            Assert.AreEqual(1, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
            Assert.AreEqual(0m, dto.DescuentoLinea);
        }

        [TestMethod]
        public void Restaurar_VendedorPoneDescuentoDeProductoYQuitaAplicarDto_VuelveElGuardado()
        {
            var dto = PortesDto();
            dto.DescuentoProducto = 0.5m;
            dto.AplicarDescuento = false;

            Assert.AreEqual(1, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
            Assert.AreEqual(0m, dto.DescuentoProducto);
            Assert.IsTrue(dto.AplicarDescuento);
        }

        [TestMethod]
        public void Restaurar_VendedorCambiaLaCantidadA2_VuelveA1()
        {
            var dto = PortesDto(cantidad: 2);

            Assert.AreEqual(1, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
            Assert.AreEqual(1, dto.Cantidad);
        }

        [TestMethod]
        public void Restaurar_VendedorSubeElPrecio_TambienVuelveElGuardado()
        {
            var dto = PortesDto(precio: 9);

            Assert.AreEqual(1, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
            Assert.AreEqual(5m, dto.PrecioUnitario);
        }

        [TestMethod]
        public void Restaurar_PortesVaciados_NoSeTocan_SonUnBorrado()
        {
            // Caso 932043: cantidad 0 = borrarlos; el PUT los borra y los repone si corresponden.
            var dto = PortesDto(cantidad: 0);

            Assert.AreEqual(0, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
            Assert.AreEqual(0, dto.Cantidad);
        }

        [TestMethod]
        public void Restaurar_PortesSinCambios_NoCuenta()
        {
            var dto = PortesDto();

            Assert.AreEqual(0, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { PortesGuardados() }));
        }

        [TestMethod]
        public void Restaurar_ComisionReembolso_NoSeToca()
        {
            var reembolsoBD = new LinPedidoVta
            {
                Nº_Orden = 600,
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL,
                Texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO,
                Cantidad = 1,
                Precio = 2,
                Estado = Constantes.EstadosLineaVenta.PENDIENTE,
                Aplicar_Dto = true
            };
            var reembolsoDto = new LineaPedidoVentaDTO
            {
                id = 600,
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL,
                texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO,
                Cantidad = 1,
                PrecioUnitario = 0
            };

            Assert.AreEqual(0, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { reembolsoDto }, new[] { reembolsoBD }));
            Assert.AreEqual(0m, reembolsoDto.PrecioUnitario);
        }

        [TestMethod]
        public void Restaurar_LineaDeProductoYPortesNuevos_NoSeTocan()
        {
            var producto = new LineaPedidoVentaDTO { id = 100, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Cantidad = 3, PrecioUnitario = 1, DescuentoLinea = 0.5m };
            var productoBD = new LinPedidoVta { Nº_Orden = 100, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Cantidad = 2, Precio = 10, Estado = Constantes.EstadosLineaVenta.PENDIENTE };
            var portesNuevos = PortesDto(id: 0, precio: 0);

            Assert.AreEqual(0, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { producto, portesNuevos }, new[] { productoBD, PortesGuardados() }));
            Assert.AreEqual(1m, producto.PrecioUnitario);
            Assert.AreEqual(0m, portesNuevos.PrecioUnitario);
        }

        [TestMethod]
        public void Restaurar_PortesYaEnAlbaran_NoSeTocan()
        {
            // Una línea ya servida la conserva tal cual el bucle de líneas protegidas, no esta regla.
            LinPedidoVta enAlbaran = PortesGuardados();
            enAlbaran.Estado = Constantes.EstadosLineaVenta.ALBARAN;
            var dto = PortesDto(precio: 0);

            Assert.AreEqual(0, GestorPortes.RestaurarImporteLineasPortesGuardadas(new[] { dto }, new[] { enAlbaran }));
        }

        // ---- Portes nuevos (id 0) ----

        [TestMethod]
        public void AplicarImporteApi_PortesNuevosA0_ValenLosDeLaApi()
        {
            var dto = PortesDto(id: 0, precio: 0);

            Assert.IsTrue(GestorPortes.AplicarImportePortesDeLaApi(dto, ConPortes(5)));
            Assert.AreEqual(5m, dto.PrecioUnitario);
            Assert.AreEqual(1, dto.Cantidad);
        }

        [TestMethod]
        public void AplicarImporteApi_PortesNuevosConDescuento_SinDescuento()
        {
            var dto = PortesDto(id: 0);
            dto.DescuentoLinea = 0.2m;

            Assert.IsTrue(GestorPortes.AplicarImportePortesDeLaApi(dto, ConPortes(5)));
            Assert.AreEqual(0m, dto.DescuentoLinea);
            Assert.AreEqual(5m, dto.BaseImponible);
        }

        [TestMethod]
        public void AplicarImporteApi_LaLineaQueCreaLaApi_NoSeToca()
        {
            // El carrito de la app de clientes (TNV#68) y el PUT crean la línea con el importe de la API: idempotente.
            var resultado = ConPortes(5);
            var deLaApi = GestorPortes.CrearLineaPortesPut(resultado,
                new[] { new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", Cantidad = 1, PrecioUnitario = 10, estado = Constantes.EstadosLineaVenta.PENDIENTE } },
                new List<LinPedidoVta>(), "G21");

            Assert.IsFalse(GestorPortes.AplicarImportePortesDeLaApi(deLaApi, resultado));
            Assert.AreEqual(5m, deLaApi.PrecioUnitario);
        }

        [TestMethod]
        public void AplicarImporteApi_PortesNuevosMasCaros_NoSeTocan()
        {
            var dto = PortesDto(id: 0, precio: 9);

            Assert.IsFalse(GestorPortes.AplicarImportePortesDeLaApi(dto, ConPortes(5)));
            Assert.AreEqual(9m, dto.PrecioUnitario);
        }

        [TestMethod]
        public void AplicarImporteApi_PedidoSinPortes_NoSeToca()
        {
            // La API decide que no lleva portes (llega al mínimo, recoge en tienda, Reina o Alcobendas...): no hay importe que imponer.
            var dto = PortesDto(id: 0, precio: 0);

            Assert.IsFalse(GestorPortes.AplicarImportePortesDeLaApi(dto, new ResultadoPortes { PortesGratis = true }));
            Assert.AreEqual(0m, dto.PrecioUnitario);
        }

        [TestMethod]
        public void AplicarImporteApi_ComisionReembolso_NoSeToca()
        {
            var reembolso = new LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL,
                texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO,
                Cantidad = 1,
                PrecioUnitario = 0
            };

            Assert.IsFalse(GestorPortes.AplicarImportePortesDeLaApi(reembolso, ConPortes(5)));
        }

        [TestMethod]
        public void CopiarImporteALinea_PasaPrecioCantidadYDescuentos()
        {
            var dto = PortesDto(id: 0, precio: 5);
            var fila = new LinPedidoVta { Precio = 0, Cantidad = 2, Descuento = 0.5m, DescuentoProducto = 0.1m, Aplicar_Dto = true };

            GestorPortes.CopiarImporteALinea(dto, fila);

            Assert.AreEqual(5m, fila.Precio);
            Assert.AreEqual((short)1, fila.Cantidad);
            Assert.AreEqual(0m, fila.Descuento);
            Assert.AreEqual(0m, fila.DescuentoProducto);
        }

        // ---- Quién y en qué pedidos ----

        [TestMethod]
        public void DebeProteger_Vendedor_Si()
        {
            Assert.IsTrue(PedidosVentaController.DebeProtegerImportePortes(false, Constantes.Almacenes.ALGETE, "FW", false));
        }

        [TestMethod]
        public void DebeProteger_AlmacenOCompras_No()
        {
            Assert.IsFalse(PedidosVentaController.DebeProtegerImportePortes(true, Constantes.Almacenes.ALGETE, "FW", false));
        }

        [TestMethod]
        public void DebeProteger_ReinaYAlcobendas_No()
        {
            Assert.IsFalse(PedidosVentaController.DebeProtegerImportePortes(false, Constantes.Almacenes.REINA, "FW", false));
            Assert.IsFalse(PedidosVentaController.DebeProtegerImportePortes(false, Constantes.Almacenes.ALCOBENDAS, "FW", false));
        }

        [TestMethod]
        public void DebeProteger_GlovoYCanalExterno_No()
        {
            Assert.IsFalse(PedidosVentaController.DebeProtegerImportePortes(false, Constantes.Almacenes.ALGETE, Constantes.Pedidos.RUTA_GLOVO, false));
            Assert.IsFalse(PedidosVentaController.DebeProtegerImportePortes(false, Constantes.Almacenes.ALGETE, "FW", true));
        }
    }
}
