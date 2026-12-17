using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// NestoAPI#904 (sugerencia 583 de Paloma; regla de Manuel, 24/11/26): un N+M mezclando productos de la misma familia con
    /// la misma oferta autorizada. Caso: 3+1 de Eva Visnú con el tónico 40396 y el gel 40400.
    /// </summary>
    [TestClass]
    public class OfertaMezcladaTests
    {
        private const string FAMILIA = "EVAVISNU";
        private const string TONICO = "40396";
        private const string GEL = "40400";
        private const string CREMA_6_2 = "40402";
        private const string OTRA_MARCA = "50000";
        private const string CLIENTE = "12345"; // no el 15191 (El Edén se salta todas las validaciones)

        private IServicioPrecios servicio;
        private IServicioPrecios servicioAnterior;

        [TestInitialize]
        public void Setup()
        {
            servicioAnterior = GestorPrecios.servicio;
            servicio = A.Fake<IServicioPrecios>();
            GestorPrecios.servicio = servicio;
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(A<string>._, A<string>._)).Returns(999);
            // Ningún otro validador de aceptación reconoce estos productos (el fake daría Ganavisiones a todos)
            _ = A.CallTo(() => servicio.BuscarGanavisionesProducto(A<string>._)).Returns(null);

            Producto(TONICO, "TONICO EVA VISNU", 10M, FAMILIA);
            Producto(GEL, "GEL EVA VISNU", 10M, FAMILIA);
            Producto(CREMA_6_2, "CREMA EVA VISNU", 10M, FAMILIA);
            Producto(OTRA_MARCA, "TONICO OTRA MARCA", 10M, "OTRA");

            Ofertas(TONICO, DeFamilia(FAMILIA, 3, 1));
            Ofertas(GEL, DeFamilia(FAMILIA, 3, 1));
            // Con oferta propia: la propia manda sobre la de la familia (como hoy)
            Ofertas(CREMA_6_2, DeFamilia(FAMILIA, 3, 1), Propia(CREMA_6_2, 6, 2));
            Ofertas(OTRA_MARCA, DeFamilia("OTRA", 3, 1));
        }

        [TestCleanup]
        public void Cleanup()
        {
            GestorPrecios.servicio = servicioAnterior;
        }

        private void Producto(string numero, string nombre, decimal pvp, string familia)
        {
            _ = A.CallTo(() => servicio.BuscarProducto(numero)).Returns(new Producto
            {
                Empresa = "1",
                Número = numero,
                Nombre = nombre,
                PVP = pvp,
                Familia = familia,
                Grupo = "COS",
                SubGrupo = "COS"
            });
        }

        private void Ofertas(string numero, params OfertaPermitida[] ofertas)
            => A.CallTo(() => servicio.BuscarOfertasPermitidas(numero)).Returns(ofertas.ToList());

        private static OfertaPermitida DeFamilia(string familia, int n, int m)
            => new OfertaPermitida { Empresa = "1", NºOrden = 100, Familia = familia, CantidadConPrecio = (short)n, CantidadRegalo = (short)m };

        private static OfertaPermitida Propia(string numero, int n, int m)
            => new OfertaPermitida { Empresa = "1", NºOrden = 200, Número = numero, CantidadConPrecio = (short)n, CantidadRegalo = (short)m };

        private static LineaPedidoVentaDTO Linea(string producto, int cantidad, decimal precio, decimal descuento = 0)
            => new LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
                Producto = producto,
                Cantidad = (short)cantidad,
                PrecioUnitario = precio,
                DescuentoLinea = descuento,
                AplicarDescuento = false,
                oferta = 1
            };

        private static PedidoVentaDTO Pedido(params LineaPedidoVentaDTO[] lineas)
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = CLIENTE, contacto = "0" };
            foreach (LineaPedidoVentaDTO linea in lineas)
            {
                pedido.Lineas.Add(linea);
            }
            return pedido;
        }

        private RespuestaValidacion Ofertas(PedidoVentaDTO pedido) => new ValidadorOfertasPermitidas().EsPedidoValido(pedido, servicio);
        private RespuestaValidacion Descuentos(PedidoVentaDTO pedido) => new ValidadorDescuentosPermitidos().EsPedidoValido(pedido, servicio);

        // ------------------------------------------------------------- El caso de Paloma

        [TestMethod]
        public void Mezclado_DosTonicosYUnGelCobradosYUnGelDeRegalo_Pasa()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);
            Assert.IsTrue(ofertas.ValidacionSuperada, ofertas.Motivo);
            StringAssert.Contains(ofertas.Motivo, "mezclando los productos 40396 y 40400");
            Assert.IsTrue(Descuentos(pedido).ValidacionSuperada);

            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);
            Assert.IsTrue(pedidoEntero.ValidacionSuperada, pedidoEntero.Motivo);
        }

        [TestMethod]
        public void Mezclado_RegaloConUnCienPorCienDeDescuento_Pasa()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 10M), Linea(GEL, 1, 10M, descuento: 1M));

            Assert.IsTrue(Ofertas(pedido).ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_ElRegaloEsDeUnProductoQueNoSeCobra_Pasa()
        {
            // 3 tónicos cobrados + 1 gel de regalo: el gel solo va de regalo y lo mira ValidadorDescuentosPermitidos
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 1, 0M));

            Assert.IsTrue(Ofertas(pedido).ValidacionSuperada);
            RespuestaValidacion descuentos = Descuentos(pedido);
            Assert.IsTrue(descuentos.ValidacionSuperada, descuentos.Motivo);
            Assert.IsTrue(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        // ------------------------------------------------------------- Se regala el de menor valor

        [TestMethod]
        public void Mezclado_SeRegalaElCaro_SeDeniegaDiciendoQueSeRegalaElDeMenorPrecio()
        {
            Producto(GEL, "GEL EVA VISNU", 12.5M, FAMILIA);
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);

            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo, "En una oferta mezclada se regala el producto de menor precio: el 40400 (12,50 €) vale más que el 40396 (10,00 €)");
            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);
            Assert.IsFalse(pedidoEntero.ValidacionSuperada);
            StringAssert.StartsWith(pedidoEntero.Motivo, "En una oferta mezclada se regala el producto de menor precio");
        }

        [TestMethod]
        public void Mezclado_SeRegalaElCaroQueTambienSeCobra_SeDeniega()
        {
            Producto(GEL, "GEL EVA VISNU", 12.5M, FAMILIA);
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 12.5M), Linea(GEL, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            StringAssert.StartsWith(ofertas.Motivo, "En una oferta mezclada se regala el producto de menor precio");
        }

        [TestMethod]
        public void Mezclado_SeRegalaElBarato_Pasa()
        {
            Producto(GEL, "GEL EVA VISNU", 12.5M, FAMILIA);
            PedidoVentaDTO pedido = Pedido(Linea(GEL, 2, 12.5M), Linea(TONICO, 1, 10M), Linea(TONICO, 1, 0M));

            Assert.IsTrue(Ofertas(pedido).ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        // ------------------------------------------------------------- Lo que no es un 3+1

        [TestMethod]
        public void Mezclado_UnaCobradaYUnRegalo_NoEsUnTresMasUno()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 1, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);

            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo, "No se encuentra autorizado el descuento del", "el motivo de siempre");
        }

        [TestMethod]
        public void Mezclado_DosCobradasYUnRegalo_SeDeniegaConElMotivoDeSiempre()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 1, 10M), Linea(GEL, 1, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("No se encuentra autorización para la oferta del producto 40400", ofertas.Motivo);
        }

        [TestMethod]
        public void Mezclado_FamiliasDistintas_NoSeMezclan()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(OTRA_MARCA, 1, 10M), Linea(OTRA_MARCA, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("No se encuentra autorización para la oferta del producto 50000", ofertas.Motivo);
        }

        [TestMethod]
        public void Mezclado_OfertaDistinta_NoSeMezcla()
        {
            // La crema tiene su propio 6+2 (manda sobre el 3+1 de la familia): no se mezcla con un 3+1
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(CREMA_6_2, 1, 10M), Linea(CREMA_6_2, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("La oferta máxima para el producto 40402 es el 6+2", ofertas.Motivo);
        }

        [TestMethod]
        public void Mezclado_DenegadaParaElProducto_NoSeMezcla()
        {
            Ofertas(GEL, DeFamilia(FAMILIA, 3, 1), new OfertaPermitida { Empresa = "1", NºOrden = 300, Número = GEL, CantidadConPrecio = 3, CantidadRegalo = 1, Denegar = true });
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 1, 0M));

            Assert.IsFalse(Descuentos(pedido).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_OfertaDeOtroCliente_NoSeMezcla()
        {
            OfertaPermitida deOtroCliente = DeFamilia(FAMILIA, 3, 1);
            deOtroCliente.Cliente = "99999";
            Ofertas(TONICO, deOtroCliente);
            Ofertas(GEL, deOtroCliente);
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 1, 0M));

            Assert.IsFalse(Descuentos(pedido).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_FamiliaSinNingunNMasMAutorizado_NoSeCuelaLaOferta()
        {
            // Dos productos de una familia que no tiene autorizado ningún N+M: mezclarlos no inventa la autorización
            Producto("60001", "CHAMPU SIN OFERTA", 10M, "SINOFERTA");
            Producto("60002", "MASCARILLA SIN OFERTA", 8M, "SINOFERTA");
            Ofertas("60001");
            Ofertas("60002");
            PedidoVentaDTO pedido = Pedido(Linea("60001", 3, 10M), Linea("60002", 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);

            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo, "No se encuentra autorizado el descuento del");
            Assert.IsFalse(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_SoloUnoTieneElNMasMAutorizado_NoSeMezcla()
        {
            // El gel no tiene el 3+1 (ni propio ni de familia, otra fila de su familia de otro cliente): solo el tónico lo tiene
            OfertaPermitida deOtroCliente = DeFamilia(FAMILIA, 3, 1);
            deOtroCliente.Cliente = "99999";
            Ofertas(GEL, deOtroCliente);
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 10M), Linea(TONICO, 1, 0M), Linea(GEL, 1, 0M));

            Assert.IsFalse(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_UnoConSuTresMasUnoPropioYOtroConElDeFamilia_SeMezclan()
        {
            // La propia del gel es el mismo 3+1 que la de familia del tónico: es la misma oferta
            Ofertas(GEL, Propia(GEL, 3, 1));
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);

            Assert.IsTrue(pedidoEntero.ValidacionSuperada, pedidoEntero.Motivo);
        }

        // ------------------------------------------------------------- Las cobradas, a precio de ficha y sin descuento

        [TestMethod]
        public void Mezclado_ElQueLlevaElRegaloCobradoConDescuento_SeDeniegaComoHoy()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(GEL, 1, 10M, descuento: 0.1M), Linea(GEL, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("Oferta no puede llevar descuento en el producto 40400", ofertas.Motivo);
        }

        [TestMethod]
        public void Mezclado_LasOtrasCobradasConDescuento_NoCuentanParaLaOferta()
        {
            // Los tónicos van con su 10 %: no son de la oferta y el gel 1+1 se queda solo
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M, descuento: 0.1M), Linea(GEL, 1, 10M), Linea(GEL, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("No se encuentra autorización para la oferta del producto 40400", ofertas.Motivo);
        }

        [TestMethod]
        public void Mezclado_CobradaPorDebajoDeFicha_SeDeniega()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 9M), Linea(GEL, 1, 0M));

            Assert.IsFalse(Descuentos(pedido).ValidacionSuperada);
        }

        // ------------------------------------------------------------- Múltiplos

        [TestMethod]
        public void Mezclado_SeisMasDos_SonDosTresMasUno()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 4, 10M), Linea(GEL, 2, 10M), Linea(GEL, 2, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);
            Assert.IsTrue(ofertas.ValidacionSuperada, ofertas.Motivo);
            StringAssert.Contains(ofertas.Motivo, "Se permite el 6+2");
        }

        [TestMethod]
        public void Mezclado_CincoMasDos_NoLlega()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 2, 10M), Linea(GEL, 2, 0M));

            Assert.IsFalse(Ofertas(pedido).ValidacionSuperada);
        }

        [TestMethod]
        public void Mezclado_MasCobradasDeLasQuePide_Pasa()
        {
            // Como producto a producto: 7+1 con un 6+1, aquí 4+1 con un 3+1
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(GEL, 1, 10M), Linea(GEL, 1, 0M));

            Assert.IsTrue(Ofertas(pedido).ValidacionSuperada);
        }

        // ------------------------------------------------------------- Regresión: producto a producto, igual que hoy

        [TestMethod]
        public void ProductoAProducto_TresMasUnoDelMismo_PasaConSuMotivoDeSiempre()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(TONICO, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsTrue(ofertas.ValidacionSuperada);
            Assert.AreEqual("Existe una oferta autorizada expresa de 3+1 del producto 40396", ofertas.Motivo);
        }

        [TestMethod]
        public void ProductoAProducto_DosMasUnoDelMismo_SeDeniegaComoHoy()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 2, 10M), Linea(TONICO, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsFalse(ofertas.ValidacionSuperada);
            Assert.AreEqual("No se encuentra autorización para la oferta del producto 40396", ofertas.Motivo);
        }

        [TestMethod]
        public void ProductoAProducto_ConOtroProductoDeLaFamiliaSinOferta_NoCambia()
        {
            // Un 3+1 del tónico y un gel cobrado aparte: pasa como hoy, el gel no estorba
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(TONICO, 1, 0M), Linea(GEL, 2, 10M));

            RespuestaValidacion ofertas = Ofertas(pedido);

            Assert.IsTrue(ofertas.ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void ProductoAProducto_DosTresMasUnoSeparados_SiguenPasando()
        {
            PedidoVentaDTO pedido = Pedido(Linea(TONICO, 3, 10M), Linea(TONICO, 1, 0M), Linea(GEL, 3, 10M), Linea(GEL, 1, 0M));

            Assert.IsTrue(Ofertas(pedido).ValidacionSuperada);
        }

        // ------------------------------------------------------------- Incidencia 1715: se apartan los N+M que se cumplen solos

        private const string BARATO_A = "40420"; // 19,95 €
        private const string BARATO_B = "40421"; // 19,95 €
        private const string CARO = "40422";     // 33,95 €
        private const string MEDIO = "40423";    // 30,95 €
        private const string MEDIO_2 = "40424";  // 30,95 €

        private void FamiliaIncidencia1715()
        {
            Producto(BARATO_A, "BARATO A", 19.95M, FAMILIA);
            Producto(BARATO_B, "BARATO B", 19.95M, FAMILIA);
            Producto(CARO, "CARO", 33.95M, FAMILIA);
            Producto(MEDIO, "MEDIO", 30.95M, FAMILIA);
            Producto(MEDIO_2, "MEDIO 2", 30.95M, FAMILIA);
            foreach (string numero in new[] { BARATO_A, BARATO_B, CARO, MEDIO, MEDIO_2 })
            {
                Ofertas(numero, DeFamilia(FAMILIA, 3, 1));
            }
        }

        [TestMethod]
        public void Incidencia1715_DosTresMasUnoCompletosYOtroMezcladoConElRegaloDelMismoPrecio_Pasa()
        {
            // El caso real: 3+1 del A, 3+1 del B y 2 caros + 1 medio cobrados con 1 medio de regalo
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 3, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(BARATO_B, 3, 19.95M), Linea(BARATO_B, 1, 0M),
                Linea(CARO, 2, 33.95M), Linea(MEDIO, 1, 30.95M), Linea(MEDIO, 1, 0M));

            RespuestaValidacion ofertas = Ofertas(pedido);
            Assert.IsTrue(ofertas.ValidacionSuperada, ofertas.Motivo);
            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);
            Assert.IsTrue(pedidoEntero.ValidacionSuperada, pedidoEntero.Motivo);
        }

        [TestMethod]
        public void Incidencia1715_ElRegaloEsDeOtroProductoQueSoloVaDeRegalo_Pasa()
        {
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 3, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(BARATO_B, 3, 19.95M), Linea(BARATO_B, 1, 0M),
                Linea(CARO, 2, 33.95M), Linea(MEDIO, 1, 30.95M), Linea(MEDIO_2, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);
            Assert.IsTrue(descuentos.ValidacionSuperada, descuentos.Motivo);
            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);
            Assert.IsTrue(pedidoEntero.ValidacionSuperada, pedidoEntero.Motivo);
        }

        [TestMethod]
        public void Incidencia1715_ElOrdenDeLasLineasNoCambiaNada()
        {
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(MEDIO, 1, 0M), Linea(CARO, 2, 33.95M), Linea(BARATO_B, 1, 0M), Linea(MEDIO, 1, 30.95M),
                Linea(BARATO_A, 1, 0M), Linea(BARATO_B, 3, 19.95M), Linea(BARATO_A, 3, 19.95M));

            RespuestaValidacion pedidoEntero = GestorPrecios.EsPedidoValido(pedido, servicio);
            Assert.IsTrue(pedidoEntero.ValidacionSuperada, pedidoEntero.Motivo);
        }

        [TestMethod]
        public void Incidencia1715_RegaloCaroConCobradosBaratosMezclados_SeSigueDenegando()
        {
            // Apartado el 3+1 del A, en el resto el regalo de 30,95 € va con los 3 del B a 19,95 €: se regala el caro
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 3, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(BARATO_B, 3, 19.95M), Linea(MEDIO, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);
            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo,
                "En una oferta mezclada se regala el producto de menor precio: el 40423 (30,95 €) vale más que el 40421 (19,95 €), que se cobra.");
            Assert.IsFalse(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Incidencia1715_LasCobradasQueSobranDelApartadoVuelvenAlResto()
        {
            // El A lleva 4 cobradas y 1 regalo: aparta 3+1 y la cobrada que sobra (19,95 €) vuelve al resto, con el regalo caro
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 4, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(CARO, 2, 33.95M), Linea(MEDIO, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);
            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo,
                "En una oferta mezclada se regala el producto de menor precio: el 40423 (30,95 €) vale más que el 40420 (19,95 €), que se cobra.");
        }

        [TestMethod]
        public void Incidencia1715_LaMismaCobradaNoSirveDosVeces_MasRegalosDeLosPermitidosNoPasa()
        {
            // 3+1 del A y 2 caros cobrados con 1 medio de regalo: 5 cobradas y 2 regalos no llegan a dos 3+1
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 3, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(CARO, 2, 33.95M), Linea(MEDIO, 1, 0M));

            RespuestaValidacion descuentos = Descuentos(pedido);
            Assert.IsFalse(descuentos.ValidacionSuperada);
            StringAssert.StartsWith(descuentos.Motivo, "No se encuentra autorizado el descuento del", "el motivo de siempre");
            Assert.IsFalse(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Incidencia1715_ApartarNoDejaRegalarDeMasEnElResto()
        {
            // Apartados los dos 3+1, el resto lleva 3 cobradas y 2 regalos: no es un 3+1
            FamiliaIncidencia1715();
            PedidoVentaDTO pedido = Pedido(
                Linea(BARATO_A, 3, 19.95M), Linea(BARATO_A, 1, 0M),
                Linea(BARATO_B, 3, 19.95M), Linea(BARATO_B, 1, 0M),
                Linea(CARO, 2, 33.95M), Linea(MEDIO, 1, 30.95M), Linea(MEDIO, 1, 0M), Linea(MEDIO_2, 1, 0M));

            Assert.IsFalse(GestorPrecios.EsPedidoValido(pedido, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Regla_Resto_AparteGruposCompletosConSusUnidades()
        {
            OfertaPermitida tresMasUno = DeFamilia(FAMILIA, 3, 1);
            var resto = ReglaOfertaMezclada.Resto(new[] { Datos(TONICO, 7, 1), Datos(GEL, 3, 3), Datos(CREMA_6_2, 2, 1) }, tresMasUno);

            Assert.AreEqual(4, resto[0].Cobradas, "7 cobradas y 1 regalo: aparta un 3+1 y vuelven 4");
            Assert.AreEqual(0, resto[0].Regaladas);
            Assert.AreEqual(0, resto[1].Cobradas, "3 cobradas y 3 regalos: aparta un 3+1 y quedan 2 regalos");
            Assert.AreEqual(2, resto[1].Regaladas);
            Assert.AreEqual(2, resto[2].Cobradas, "2+1 no es un grupo completo");
            Assert.AreEqual(1, resto[2].Regaladas);
        }

        // ------------------------------------------------------------- La regla pura

        private ProductoOfertaMezclada Datos(string numero, int cobradas, int regaladas, decimal precio = 10M, decimal descuento = 0, params OfertaPermitida[] ofertas)
            => new ProductoOfertaMezclada
            {
                Ficha = servicio.BuscarProducto(numero),
                Cobradas = cobradas,
                Regaladas = regaladas,
                PrecioCobrado = precio,
                DescuentoCobrado = descuento,
                Autorizaciones = ofertas.Any() ? ofertas.ToList() : new List<OfertaPermitida> { DeFamilia(FAMILIA, 3, 1) }
            };

        [TestMethod]
        public void Regla_UnSoloProducto_NoLaResuelve()
        {
            // Lo de un solo producto lo decide la validación de siempre
            var resultado = ReglaOfertaMezclada.Evaluar(TONICO, new[] { Datos(TONICO, 3, 1) });

            Assert.IsFalse(resultado.Admitida);
            Assert.IsNull(resultado.Motivo);
        }

        [TestMethod]
        public void Regla_PrecioEspecialAdmitido_CuentaComoTarifa()
        {
            // Novedades 1263: con el precio especial admitido para el tónico, sus cobradas a 8 € valen
            var productos = new[] { Datos(TONICO, 2, 0, precio: 8M), Datos(GEL, 1, 1) };

            Assert.IsFalse(ReglaOfertaMezclada.Evaluar(GEL, productos).Admitida, "Sin precio especial, los tónicos no son de la oferta");
            Assert.IsTrue(ReglaOfertaMezclada.Evaluar(GEL, productos, (p, o, c, r) => p.Numero == TONICO ? 8M : (decimal?)null).Admitida);
        }

        [TestMethod]
        public void Regla_CantidadNegativa_NoEntra()
        {
            ProductoOfertaMezclada tonico = Datos(TONICO, 2, 0);
            tonico.TieneCantidadNegativa = true;

            Assert.IsFalse(ReglaOfertaMezclada.Evaluar(GEL, new[] { tonico, Datos(GEL, 1, 1) }).Admitida);
        }
    }
}
