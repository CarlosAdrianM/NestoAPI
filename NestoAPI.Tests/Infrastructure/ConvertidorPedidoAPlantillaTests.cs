using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Nesto#397: inversión PedidoVentaDTO → forma de plantilla. Casos exigidos por la issue:
    /// oferta 6+1, oferta personalizada "2ª unidad al 50 %" (Nesto#371) y regalos Ganavisiones
    /// SIN depender del texto '(BONIFICADO)' (que se trunca y varía por cliente).
    /// </summary>
    [TestClass]
    public class ConvertidorPedidoAPlantillaTests
    {
        private static PedidoVentaDTO Pedido(params LineaPedidoVentaDTO[] lineas)
        {
            var pedido = new PedidoVentaDTO
            {
                empresa = "1  ",
                cliente = "15191",
                contacto = "0 ",
                numero = 921838,
                formaPago = "RCB",
                plazosPago = "CONTADO"
            };
            foreach (LineaPedidoVentaDTO linea in lineas)
            {
                pedido.Lineas.Add(linea);
            }
            return pedido;
        }

        private static LineaPedidoVentaDTO Linea(int id, string producto, int cantidad, decimal precio,
            decimal descuento = 0, int? oferta = null, bool ganavisiones = false, byte tipoLinea = 1, bool esFicticio = false)
        {
            return new LineaPedidoVentaDTO
            {
                id = id,
                Producto = producto,
                texto = "PRODUCTO DE PRUEBA CON NOMBRE MUY LARGO QUE SE TRUNCARIA (BONIF",
                Cantidad = cantidad,
                PrecioUnitario = precio,
                DescuentoLinea = descuento,
                oferta = oferta,
                EsBonificadoGanavisiones = ganavisiones,
                tipoLinea = tipoLinea,
                EsFicticio = esFicticio,
                fechaEntrega = new System.DateTime(2026, 7, 14),
                almacen = "ALG"
            };
        }

        // Incidencia 1504 (María José, pedido 931500, 27/11/26): «Modificar con plantilla» pintaba 0 % y totales sin descontar
        // porque ParaPlantilla solo mandaba el descuento de línea; los de campaña y el 100 % de las muestras van en DescuentoProducto.
        [TestMethod]
        public void Convertir_LineaConDescuentoDeCampana_LlevaElDescuentoProducto()
        {
            LineaPedidoVentaDTO linea = Linea(1, "41938", 2, 20M);
            linea.DescuentoProducto = .30M;
            linea.AplicarDescuento = true;

            LineaParaPlantillaDTO resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(linea)).Lineas.Single();

            Assert.AreEqual(0M, resultado.Descuento, "Descuento sigue siendo el de línea");
            Assert.AreEqual(.30M, resultado.DescuentoProducto);
            Assert.IsTrue(resultado.AplicarDescuento);
        }

        [TestMethod]
        public void Convertir_Muestra_LlevaElDescuentoProductoDel100()
        {
            LineaPedidoVentaDTO muestra = Linea(1, "44206", 4, .25M);
            muestra.DescuentoProducto = 1M;
            muestra.AplicarDescuento = true;

            LineaParaPlantillaDTO resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(muestra)).Lineas.Single();

            Assert.AreEqual(0M, resultado.Descuento);
            Assert.AreEqual(1M, resultado.DescuentoProducto);
            Assert.IsTrue(resultado.AplicarDescuento);
            Assert.AreEqual(.25M, resultado.Precio);
        }

        [TestMethod]
        public void Convertir_LineaSinAplicarDescuento_LlevaElDeLineaYElDeProductoGrabado()
        {
            LineaPedidoVentaDTO linea = Linea(1, "38697", 6, 10M, descuento: .10M);
            linea.DescuentoProducto = 0M;
            linea.AplicarDescuento = false;

            LineaParaPlantillaDTO resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(linea)).Lineas.Single();

            Assert.AreEqual(.10M, resultado.Descuento);
            Assert.AreEqual(0M, resultado.DescuentoProducto);
            Assert.IsFalse(resultado.AplicarDescuento);
        }

        [TestMethod]
        public void Convertir_LineaConOferta_LlevaElDescuentoProductoDeLaLineaDePago()
        {
            LineaPedidoVentaDTO pago = Linea(2, "42276", 6, 6.40M, oferta: 7);
            pago.DescuentoProducto = .15M;
            pago.AplicarDescuento = true;
            LineaPedidoVentaDTO gratis = Linea(3, "42276", 1, 6.40M, descuento: 1, oferta: 7);
            gratis.DescuentoProducto = 0M;
            gratis.AplicarDescuento = true;

            LineaParaPlantillaDTO resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(pago, gratis)).Lineas.Single();

            Assert.AreEqual(2, resultado.IdLineaPago);
            Assert.AreEqual(6, resultado.Cantidad);
            Assert.AreEqual(1, resultado.CantidadOferta);
            Assert.AreEqual(0M, resultado.Descuento);
            Assert.AreEqual(.15M, resultado.DescuentoProducto);
            Assert.IsTrue(resultado.AplicarDescuento);
        }

        // Sugerencia 756 (Sancho, pedido 929207, 23/10/26): al modificar con la plantilla, las líneas que ya tenía el pedido llegaban
        // sin grupo y no contaban en la base bonificable de Ganavisiones (81,17 € en vez de 264,08 €: «ha superado los Ganavisiones»).
        [TestMethod]
        public void Convertir_LasLineasLlevanSuGrupo_ConYSinOferta()
        {
            LineaPedidoVentaDTO normal = Linea(1, "41938", 1, 89.95M);
            normal.GrupoProducto = "COS ";
            LineaPedidoVentaDTO pago = Linea(2, "42276", 3, 6.40M, oferta: 7);
            pago.GrupoProducto = "ACC";
            LineaPedidoVentaDTO gratis = Linea(3, "42276", 1, 6.40M, descuento: 1, oferta: 7);
            gratis.GrupoProducto = "ACC";

            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(normal, pago, gratis));

            Assert.AreEqual("COS", resultado.Lineas.Single(l => l.Producto == "41938").Grupo);
            Assert.AreEqual("ACC", resultado.Lineas.Single(l => l.Producto == "42276").Grupo);
        }

        // Nesto#476: "Modificar con plantilla" (Nesto#397) tiene que conservar el modo de servicio
        // del pedido (NestoAPI#482), no solo el bool ServirJunto del que deriva.

        [TestMethod]
        public void Convertir_LlevaElModoDeServicioDelPedido()
        {
            PedidoVentaDTO pedido = Pedido(Linea(1, "38697", 6, 10m));
            pedido.modoServicio = 4;
            pedido.servirJunto = false;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(pedido);

            Assert.AreEqual((byte)4, resultado.ModoServicio);
            Assert.IsFalse(resultado.ServirJunto);
        }

        [TestMethod]
        public void Convertir_LlevaElModoDeFacturacionDelPedido()
        {
            // NestoAPI#542 / Nesto#493: al modificar con plantilla, el combo «Facturación» tiene que enseñar el modo real
            PedidoVentaDTO pedido = Pedido(Linea(1, "38697", 6, 10m));
            pedido.modoFacturacion = 3;
            pedido.mantenerJunto = false;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(pedido);

            Assert.AreEqual((byte)3, resultado.ModoFacturacion);
            Assert.IsFalse(resultado.MantenerJunto);
        }

        [TestMethod]
        public void Convertir_PedidoAnteriorAlModo_ElModoViajaNuloYServirJuntoManda()
        {
            PedidoVentaDTO pedido = Pedido(Linea(1, "38697", 6, 10m));
            pedido.modoServicio = null;
            pedido.servirJunto = true;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(pedido);

            Assert.IsNull(resultado.ModoServicio);
            Assert.IsTrue(resultado.ServirJunto);
        }

        // NestoAPI#303: las líneas ya en albarán/factura (estado >= 2) no son modificables y no
        // se cargan en la plantilla; se cuentan para que el cliente avise al usuario.

        [TestMethod]
        public void Convertir_PedidoMixto_LasLineasEnAlbaranNoSeCarganYSeCuentan()
        {
            LineaPedidoVentaDTO pendiente = Linea(101, "38697", 2, 10m);
            pendiente.estado = Constantes.EstadosLineaVenta.PENDIENTE;
            LineaPedidoVentaDTO enAlbaran = Linea(102, "44444", 1, 5m);
            enAlbaran.estado = Constantes.EstadosLineaVenta.ALBARAN;
            LineaPedidoVentaDTO facturada = Linea(103, "55555", 3, 7m);
            facturada.estado = Constantes.EstadosLineaVenta.FACTURA;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(pendiente, enAlbaran, facturada));

            Assert.AreEqual(1, resultado.Lineas.Count);
            Assert.AreEqual("38697", resultado.Lineas.Single().Producto);
            Assert.AreEqual(2, resultado.LineasEnAlbaranOFactura);
        }

        [TestMethod]
        public void Convertir_SinLineasEnAlbaran_ElContadorQuedaACero()
        {
            LineaPedidoVentaDTO pendiente = Linea(101, "38697", 2, 10m);
            pendiente.estado = Constantes.EstadosLineaVenta.PENDIENTE;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(pendiente));

            Assert.AreEqual(1, resultado.Lineas.Count);
            Assert.AreEqual(0, resultado.LineasEnAlbaranOFactura);
        }

        [TestMethod]
        public void Convertir_RegaloGanavisionesEnAlbaran_TampocoSeCarga()
        {
            LineaPedidoVentaDTO regaloAlbaran = Linea(102, "44444", 1, 0m, ganavisiones: true);
            regaloAlbaran.estado = Constantes.EstadosLineaVenta.ALBARAN;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(regaloAlbaran));

            Assert.AreEqual(0, resultado.Regalos.Count);
            Assert.AreEqual(1, resultado.LineasEnAlbaranOFactura);
        }

        [TestMethod]
        public void Convertir_Oferta6Mas1_ColapsaEnUnaLineaConCantidadOferta()
        {
            // 2 líneas enlazadas por oferta=77: 6 de pago a 10€ y 1 gratis (base 0).
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(101, "38697", 6, 10m, oferta: 77),
                Linea(102, "38697", 1, 0m, oferta: 77)));

            Assert.AreEqual(1, resultado.Lineas.Count);
            LineaParaPlantillaDTO linea = resultado.Lineas.Single();
            Assert.AreEqual(6, linea.Cantidad);
            Assert.AreEqual(10m, linea.Precio);
            Assert.AreEqual(1, linea.CantidadOferta);
            Assert.IsFalse(linea.PersonalizarOferta, "Oferta gratis: no es personalizada");
            Assert.AreEqual(101, linea.IdLineaPago);
            Assert.AreEqual(102, linea.IdLineaOferta);
        }

        [TestMethod]
        public void Convertir_SegundaUnidadAl50_MarcaPersonalizarOferta()
        {
            // Nesto#371: 1 de pago a 20€ + 1 "de oferta" al 50% (base > 0), mismo nº de oferta.
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(201, "44707", 1, 20m, oferta: 88),
                Linea(202, "44707", 1, 20m, descuento: 0.5m, oferta: 88)));

            LineaParaPlantillaDTO linea = resultado.Lineas.Single();
            Assert.AreEqual(1, linea.Cantidad);
            Assert.AreEqual(20m, linea.Precio);
            Assert.AreEqual(0m, linea.Descuento, "La línea de pago va sin descuento");
            Assert.AreEqual(1, linea.CantidadOferta);
            Assert.IsTrue(linea.PersonalizarOferta);
            Assert.AreEqual(20m, linea.PrecioOferta);
            Assert.AreEqual(0.5m, linea.DescuentoOferta);
        }

        [TestMethod]
        public void Convertir_GanavisionesPorFlag_VaARegalosAunqueElTextoEsteTruncado()
        {
            // La clasificación viene del flag del GET (#279), NUNCA del texto (el helper Linea
            // pone a propósito un texto con '(BONIF' truncado en TODAS las líneas).
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(301, "12345", 2, 15m),
                Linea(302, "45473", 1, 0m, descuento: 1m, ganavisiones: true)));

            Assert.AreEqual(1, resultado.Lineas.Count);
            Assert.AreEqual(1, resultado.Regalos.Count);
            RegaloParaPlantillaDTO regalo = resultado.Regalos.Single();
            Assert.AreEqual("45473", regalo.Producto);
            Assert.AreEqual(302, regalo.IdLinea);
        }

        [TestMethod]
        public void Convertir_LineaACeroSinFlag_EsLineaNormalNoRegalo()
        {
            // MMP/regalo por importe: base 0 sin flag → línea normal (round-trip-safe), NO regalo.
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(401, "36031", 1, 10m, descuento: 1m)));

            Assert.AreEqual(1, resultado.Lineas.Count);
            Assert.AreEqual(0, resultado.Regalos.Count);
            Assert.AreEqual(1m, resultado.Lineas.Single().Descuento);
        }

        [TestMethod]
        public void Convertir_LineasDeSistema_SeDescartan()
        {
            // Portes/reembolso (tipoLinea = CUENTA_CONTABLE) y ficticios no van a la plantilla.
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(501, "38697", 1, 10m),
                Linea(502, "62400003", 1, 4.3m, tipoLinea: (byte)Constantes.TiposLineaVenta.CUENTA_CONTABLE),
                Linea(503, "PORTES", 1, 0m, esFicticio: true)));

            Assert.AreEqual(1, resultado.Lineas.Count);
            Assert.AreEqual("38697", resultado.Lineas.Single().Producto);
        }

        [TestMethod]
        public void Convertir_GrupoDeOfertaConSoloLaLineaGratis_CantidadCeroYCantidadOferta()
        {
            // Caso borde de la issue: del grupo solo queda la parte regalada (base 0).
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(601, "38697", 1, 0m, oferta: 99)));

            LineaParaPlantillaDTO linea = resultado.Lineas.Single();
            Assert.AreEqual(0, linea.Cantidad);
            Assert.AreEqual(1, linea.CantidadOferta);
            Assert.AreEqual(601, linea.IdLineaOferta);
        }

        [TestMethod]
        public void Convertir_LineasConPicking_LlevanElFlagParaBloquearlasEnLaPlantilla()
        {
            // Las líneas con picking ya están preparadas en el almacén: la plantilla no debe
            // permitir modificarlas ni quitarlas (lo valida el cliente antes del PUT).
            var lineaConPicking = Linea(801, "38697", 2, 15m);
            lineaConPicking.picking = 98900;
            var regaloConPicking = Linea(802, "45473", 1, 0m, descuento: 1m, ganavisiones: true);
            regaloConPicking.picking = 98900;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                lineaConPicking,
                Linea(803, "12345", 1, 10m),
                regaloConPicking));

            Assert.IsTrue(resultado.Lineas.Single(l => l.Producto == "38697").PagoTienePicking);
            Assert.IsFalse(resultado.Lineas.Single(l => l.Producto == "12345").PagoTienePicking);
            Assert.IsTrue(resultado.Regalos.Single().TienePicking);
        }

        // Novedades 1744/1746 (Sancho, pedido 933707, 21/12/26): el regalo con picking (43222) se caía de la plantilla porque
        // hoy no salía en la lista de regalos; para conservarlo tal cual, ParaPlantilla manda también su precio y su IVA.
        [TestMethod]
        public void Convertir_Regalo_LlevaSuPrecioYSuIva()
        {
            var regalo = Linea(331568500, "43222", 1, 12.5m, descuento: 1m, ganavisiones: true);
            regalo.iva = "G21 ";
            regalo.picking = 100408;

            RegaloParaPlantillaDTO resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(regalo)).Regalos.Single();

            Assert.AreEqual(12.5m, resultado.Precio);
            Assert.AreEqual("G21", resultado.Iva);
            Assert.AreEqual(331568500, resultado.IdLinea);
        }

        [TestMethod]
        public void Convertir_Cabecera_MapeaIdentidadYEntrega()
        {
            var resultado = ConvertidorPedidoAPlantilla.Convertir(Pedido(
                Linea(701, "38697", 1, 10m)));

            Assert.AreEqual("1", resultado.Empresa);
            Assert.AreEqual("15191", resultado.Cliente);
            Assert.AreEqual("0", resultado.Contacto);
            Assert.AreEqual(921838, resultado.NumeroPedido);
            Assert.AreEqual("RCB", resultado.FormaPago);
            Assert.AreEqual(new System.DateTime(2026, 7, 14), resultado.FechaEntrega);
            Assert.AreEqual("ALG", resultado.Almacen);
        }

        [TestMethod]
        public void Convertir_AvisarConImporteAlCogerPicking_ViajaEnElDto()
        {
            // NestoAPI#337: sin esto, editar por plantilla perdía el flag (se guardaba en false).
            var pedido = Pedido(Linea(701, "38697", 1, 10m));
            pedido.avisarConImporteAlCogerPicking = true;

            var resultado = ConvertidorPedidoAPlantilla.Convertir(pedido);

            Assert.IsTrue(resultado.AvisarConImporteAlCogerPicking);
        }
        // NestoAPI#723 / Nesto#562: la plantilla recibe el P.O. para no perderlo al modificar
        [TestMethod]
        public void Convertir_ConservaElSuPedido()
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "27593", contacto = "0", numero = 1, suPedido = "PO00474329 ", Lineas = new System.Collections.Generic.List<LineaPedidoVentaDTO>() };
            Assert.AreEqual("PO00474329", ConvertidorPedidoAPlantilla.Convertir(pedido).SuPedido);
            pedido.suPedido = null;
            Assert.IsNull(ConvertidorPedidoAPlantilla.Convertir(pedido).SuPedido);
        }

    }
}
