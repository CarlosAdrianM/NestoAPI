using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Incidencia 1537 (pedido 931694, cliente 34893 de Murcia, ruta 00; Carlos 01/12/26): 101,39 € de productos y la línea del cupón
    /// de evento (CUPONEVENTO, −1, base −82,64). El guardado no puso portes; el detalle del pedido decía «faltan 81,25 €» y 7 € de
    /// portes, y el picking los añadía. Ahora las tres cosas usan la misma regla: el cupón no resta de la base de los portes salvo
    /// que su tipo diga lo contrario (Cupones.ReduceBasePortes).
    /// </summary>
    [TestClass]
    public class ReglaBasePortesTests
    {
        private const decimal PRODUCTOS = 101.39M;
        private const decimal CUPON = -82.64M;
        private const string CP_MURCIA = "30001";
        private const string CHEQUE = "CHEQUE50";

        private static List<LineaPedidoVentaDTO> LineasDto(bool marcarCupon, bool cuponReduce = false) => new List<LineaPedidoVentaDTO>
        {
            new LineaPedidoVentaDTO { id = 1, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "12345", Cantidad = 1, PrecioUnitario = PRODUCTOS, AplicarDescuento = false },
            new LineaPedidoVentaDTO
            {
                id = 2, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO, Cantidad = -1,
                PrecioUnitario = -CUPON, AplicarDescuento = false, EsCupon = marcarCupon, CuponReduceBasePortes = cuponReduce
            }
        };

        private static ResultadoPortes Portes(decimal baseProductos) => GestorPortes.CalcularPortes(new PedidoPortesInput
        {
            CodigoPostal = CP_MURCIA,
            Ruta = "00",
            FormaPago = "EFC",
            Iva = Constantes.Empresas.IVA_POR_DEFECTO,
            BaseImponibleProductos = baseProductos
        });

        #region La regla

        [TestMethod]
        public void Cuenta_ProductosYCuentasQueNoSonPortes_Si_PortesReembolsoCuponYCheque_No()
        {
            Assert.IsTrue(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.PRODUCTO, "12345", false, false, false));
            Assert.IsTrue(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.CUENTA_CONTABLE, "70000000", false, false, false));
            Assert.IsFalse(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.CUENTA_CONTABLE, "62400002", false, false, false));
            Assert.IsFalse(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.CUENTA_CONTABLE, Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL, false, false, false));
            Assert.IsFalse(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.TEXTO, null, false, false, false));
            Assert.IsFalse(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.PRODUCTO, ReglasCupon.PRODUCTO_POR_DEFECTO, true, false, false), "El cupón, por defecto, no");
            Assert.IsTrue(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.PRODUCTO, ReglasCupon.PRODUCTO_POR_DEFECTO, true, true, false), "El cupón que reduce, sí");
            Assert.IsFalse(ReglaBasePortes.Cuenta(Constantes.TiposLineaVenta.PRODUCTO, CHEQUE, false, true, true), "El cheque regalo, nunca");
        }

        #endregion

        #region Guardado (DTO)

        [TestMethod]
        public void Guardado_Pedido931694_ElCuponNoRestaYNoHayPortes()
        {
            decimal baseProductos = GestorPortes.CalcularBaseImponibleProductos(LineasDto(marcarCupon: true));

            Assert.AreEqual(PRODUCTOS, baseProductos);
            Assert.AreEqual(0, Portes(baseProductos).ImportePortes);
        }

        [TestMethod]
        public void Guardado_LaLineaDelCuponSinMarcar_SeReconocePorElProducto()
        {
            Assert.AreEqual(PRODUCTOS, GestorPortes.CalcularBaseImponibleProductos(LineasDto(marcarCupon: false)));
        }

        [TestMethod]
        public void Guardado_CuponQueReduceLaBase_RestaYHayPortes()
        {
            decimal baseProductos = GestorPortes.CalcularBaseImponibleProductos(LineasDto(marcarCupon: true, cuponReduce: true));

            Assert.AreEqual(PRODUCTOS + CUPON, baseProductos);
            Assert.IsTrue(Portes(baseProductos).ImportePortes > 0);
        }

        #endregion

        #region Detalle del pedido (GET api/PedidosVenta/CalcularPortes, líneas guardadas)

        private static List<LinPedidoVta> LineasGuardadas(params LinPedidoVta[] mas)
        {
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "12345   ", Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                    EstadoProducto = Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO, Base_Imponible = PRODUCTOS },
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO + "   ",
                    Estado = Constantes.EstadosLineaVenta.EN_CURSO, EstadoProducto = Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO, Base_Imponible = CUPON }
            };
            lineas.AddRange(mas);
            return lineas;
        }

        [TestMethod]
        public void Detalle_Pedido931694_ElCuponNoRestaYNoHayPortes()
        {
            decimal baseProductos = GestorPortes.BaseImponibleProductosGuardado(LineasGuardadas(), ReglasCupon.PRODUCTO_POR_DEFECTO,
                new List<string>(), cuponReduceBasePortes: false);

            Assert.AreEqual(PRODUCTOS, baseProductos, "Antes daba 18,75 («faltan 81,25 €»)");
            ResultadoPortes portes = Portes(baseProductos);
            Assert.AreEqual(0, portes.ImportePortes);
            Assert.AreEqual(0, portes.ImporteFaltaParaPortesGratis);
        }

        [TestMethod]
        public void Detalle_CuponQueReduceLaBase_Resta()
        {
            Assert.AreEqual(PRODUCTOS + CUPON, GestorPortes.BaseImponibleProductosGuardado(LineasGuardadas(), ReglasCupon.PRODUCTO_POR_DEFECTO,
                new List<string>(), cuponReduceBasePortes: true));
        }

        [TestMethod]
        public void Detalle_ChequeRegaloYPortesGuardados_NoCuentan()
        {
            List<LinPedidoVta> lineas = LineasGuardadas(
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = CHEQUE, Estado = Constantes.EstadosLineaVenta.PENDIENTE,
                    EstadoProducto = Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO, Base_Imponible = -41.32M },
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "62400002", Estado = Constantes.EstadosLineaVenta.PENDIENTE,
                    EstadoProducto = Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO, Base_Imponible = 7 });

            Assert.AreEqual(PRODUCTOS, GestorPortes.BaseImponibleProductosGuardado(lineas, ReglasCupon.PRODUCTO_POR_DEFECTO,
                new List<string> { CHEQUE }, cuponReduceBasePortes: false));
        }

        [TestMethod]
        public void Detalle_LineasServidasOSobrePedido_NoCuentanComoAntes()
        {
            List<LinPedidoVta> lineas = LineasGuardadas(
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "SERVIDA", Estado = Constantes.EstadosLineaVenta.ALBARAN,
                    EstadoProducto = Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO, Base_Imponible = 500 },
                new LinPedidoVta { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "SOBREPED", Estado = Constantes.EstadosLineaVenta.PENDIENTE,
                    EstadoProducto = 1, Base_Imponible = 500 });

            Assert.AreEqual(PRODUCTOS, GestorPortes.BaseImponibleProductosGuardado(lineas, ReglasCupon.PRODUCTO_POR_DEFECTO,
                new List<string>(), cuponReduceBasePortes: false));
        }

        #endregion

        #region El tipo del cupón llega a la línea (ServicioCanjeCupones.NormalizarLineas)

        private static (ServicioCanjeCupones canje, IRepositorioCupones repositorio) Canje(CuponLeido porCodigo, CuponLeido delPedido)
        {
            IRepositorioCupones repositorio = A.Fake<IRepositorioCupones>();
            A.CallTo(() => repositorio.LeerProductos(A<string>._, A<IEnumerable<string>>._))
                .Returns(System.Threading.Tasks.Task.FromResult(new Dictionary<string, ProductoParaCupon>()));
            A.CallTo(() => repositorio.LeerPorCodigo(A<string>._)).Returns(System.Threading.Tasks.Task.FromResult(porCodigo));
            A.CallTo(() => repositorio.LeerDelPedido(A<int>._)).Returns(System.Threading.Tasks.Task.FromResult(delPedido));
            return (new ServicioCanjeCupones(repositorio, () => new System.DateTime(2026, 12, 1), ReglasCupon.PRODUCTO_POR_DEFECTO), repositorio);
        }

        private static CuponLeido CuponLeido(bool reduce) => new CuponLeido
        {
            Codigo = "EV-2611-WGMB", Cliente = "34893", Importe = 100, Origen = OrigenesCupon.EVENTO, Estado = EstadosCupon.ACTIVO,
            ValidoDesde = new System.DateTime(2026, 11, 1), Caducidad = new System.DateTime(2027, 5, 1), ReduceBasePortes = reduce
        };

        [TestMethod]
        public async System.Threading.Tasks.Task Normalizar_ConCodigo_LaLineaLlevaSiElCuponReduceLaBase()
        {
            var (canje, _) = Canje(CuponLeido(reduce: true), null);
            var linea = new LineaPedidoVentaDTO { CodigoCupon = "EV-2611-WGMB" };

            await canje.NormalizarLineas(new PedidoVentaDTO { empresa = "1", cliente = "34893", Lineas = new List<LineaPedidoVentaDTO> { linea } });

            Assert.IsTrue(linea.EsCupon);
            Assert.IsTrue(linea.CuponReduceBasePortes);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Normalizar_SinCodigoEnUnPedidoGuardado_ElDelPedido_YSinCuponNoReduce()
        {
            var (canje, _) = Canje(null, CuponLeido(reduce: true));
            var linea = new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO, Cantidad = -1, PrecioUnitario = 82.64M };
            await canje.NormalizarLineas(new PedidoVentaDTO { empresa = "1", numero = 931694, Lineas = new List<LineaPedidoVentaDTO> { linea } });
            Assert.IsTrue(linea.CuponReduceBasePortes);

            var (canjeSinCupon, _) = Canje(null, null);
            var otra = new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO, Cantidad = -1, PrecioUnitario = 82.64M };
            await canjeSinCupon.NormalizarLineas(new PedidoVentaDTO { empresa = "1", numero = 931694, Lineas = new List<LineaPedidoVentaDTO> { otra } });
            Assert.IsFalse(otra.CuponReduceBasePortes, "Por defecto, el cupón no reduce la base de los portes");
        }

        #endregion

        #region Picking

        private static PedidoPicking PedidoPickingConCupon(bool cuponReduce)
        {
            var pedido = new PedidoPicking
            {
                Id = 931694,
                ServirJunto = false,
                Ruta = "00",
                Iva = Constantes.Empresas.IVA_POR_DEFECTO,
                Cupon = new CuponPicking { PedidoMinimo = 100, ReduceBasePortes = cuponReduce },
                Lineas = new List<LineaPedidoPicking>
                {
                    new LineaPedidoPicking { Id = 1, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "12345", Cantidad = 1,
                        CantidadReservada = 1, BaseImponible = PRODUCTOS, EsSobrePedido = false },
                    new LineaPedidoPicking { Id = 2, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO,
                        Cantidad = -1, CantidadReservada = -1, BaseImponible = CUPON, EsSobrePedido = false, EsCupon = true }
                },
                LineasOriginalesPortes = new List<LineaOriginalPortes>
                {
                    new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "12345", BaseImponible = PRODUCTOS },
                    new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = ReglasCupon.PRODUCTO_POR_DEFECTO, BaseImponible = CUPON }
                }
            };
            RellenadorPickingService.RellenarImportesOriginales(new List<PedidoPicking> { pedido }, new List<string>());
            return pedido;
        }

        [TestMethod]
        public void Picking_Pedido931694_ElCuponNoRestaYNoSeSumanPortes()
        {
            PedidoPicking pedido = PedidoPickingConCupon(cuponReduce: false);

            Assert.AreEqual(PRODUCTOS, pedido.ImporteOriginalNoSobrePedido, "Antes 18,75");
            Assert.AreEqual(PRODUCTOS, new GestorImportesMinimos(pedido).ImporteEntrega(), "Antes 18,75");
            Assert.IsFalse(pedido.hayQueSumarPortes(), "Antes el picking añadía los portes");
        }

        [TestMethod]
        public void Picking_CuponQueReduceLaBase_SeSumanPortes()
        {
            PedidoPicking pedido = PedidoPickingConCupon(cuponReduce: true);

            Assert.AreEqual(PRODUCTOS + CUPON, pedido.ImporteOriginalNoSobrePedido);
            Assert.IsTrue(pedido.hayQueSumarPortes());
        }

        [TestMethod]
        public void Picking_LaLineaDelCuponSinMarcar_SeReconocePorElProducto()
        {
            PedidoPicking pedido = PedidoPickingConCupon(cuponReduce: false);
            pedido.Cupon = null;
            pedido.Lineas.Single(l => l.Id == 2).EsCupon = false;

            Assert.AreEqual(PRODUCTOS, new GestorImportesMinimos(pedido).ImporteEntrega());
        }

        [TestMethod]
        public void Picking_ImportesOriginales_SinChequeNiPortesYPartidosComoSiempre()
        {
            (decimal sobre, decimal noSobre) = ReglaBasePortes.ImportesOriginales(new List<LineaOriginalPortes>
            {
                new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "A", BaseImponible = 60, EsSobrePedido = true },
                new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "B", BaseImponible = 40 },
                new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = CHEQUE, BaseImponible = -41.32M },
                new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "62400002", BaseImponible = 7 },
                new LineaOriginalPortes { TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "70500000", BaseImponible = 10 }
            }, ReglasCupon.PRODUCTO_POR_DEFECTO, new List<string> { CHEQUE }, cuponReduceBasePortes: false);

            Assert.AreEqual(60, sobre);
            Assert.AreEqual(50, noSobre);
        }

        #endregion
    }
}
