using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Carlos 11/12/26: PUT con líneas nuevas de productos que el pedido ya tenía → 409 PRODUCTOS_REPETIDOS confirmable, solo si el cliente
    /// manda AvisaRepetidos = true. Ofertas, regalos y El Edén no preguntan.
    /// </summary>
    [TestClass]
    public class ProductosRepetidosTests
    {
        private const int PEDIDO = 932950;

        private static LinPedidoVta Grabada(int orden, string producto, short cantidad = 2, short estado = -1, int tipo = 1, string texto = "CHAMPU REPARADOR 250 ML   ") =>
            new LinPedidoVta { Empresa = "1", Número = PEDIDO, Nº_Orden = orden, Producto = producto + "     ", Cantidad = cantidad, Estado = estado, TipoLinea = (byte)tipo, Texto = texto };

        private static LineaPedidoVentaDTO Dto(LinPedidoVta l) => new LineaPedidoVentaDTO
        {
            id = l.Nº_Orden, Producto = l.Producto.Trim(), Cantidad = l.Cantidad ?? 0, estado = l.Estado, tipoLinea = l.TipoLinea, texto = l.Texto, PrecioUnitario = 10M
        };

        private static LineaPedidoVentaDTO Nueva(string producto, int cantidad = 1, decimal precio = 10M, decimal descuento = 0, int? oferta = null, byte tipo = 1) =>
            new LineaPedidoVentaDTO { id = 0, Producto = producto, Cantidad = cantidad, PrecioUnitario = precio, DescuentoLinea = descuento, oferta = oferta, tipoLinea = tipo, estado = -1 };

        private static PedidoVentaDTO Put(string cliente, bool? avisa, bool? confirmar, params LineaPedidoVentaDTO[] lineas) => new PedidoVentaDTO
        {
            empresa = "1", numero = PEDIDO, cliente = cliente, contacto = "0", AvisaRepetidos = avisa, ConfirmarRepetidos = confirmar, Lineas = lineas.ToList()
        };

        private static readonly List<LinPedidoVta> GRABADAS = new List<LinPedidoVta> { Grabada(1, "17404") };

        [TestMethod]
        public void ConAvisa_ProductoQueYaTenia_409ConLosDetalles()
        {
            var ex = Assert.ThrowsException<NestoBusinessException>(() =>
                ReglaProductosRepetidos.Comprobar(Put("40483", true, null, Dto(GRABADAS[0]), Nueva("17404", 3)), GRABADAS));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("PRODUCTOS_REPETIDOS", ex.GetErrorCode());
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeConfirmar"]);
            var repetidos = (List<ProductoRepetidoDTO>)ex.Context.AdditionalData["repetidos"];
            Assert.AreEqual(1, repetidos.Count);
            Assert.AreEqual("17404", repetidos[0].Producto);
            Assert.AreEqual("CHAMPU REPARADOR 250 ML", repetidos[0].Nombre);
            Assert.AreEqual(2, repetidos[0].CantidadQueYaTenia);
            Assert.AreEqual(3, repetidos[0].CantidadQueSeAnade);
            Assert.AreEqual($"El pedido {PEDIDO} ya tenía el producto 17404 (CHAMPU REPARADOR 250 ML): tenía 2 unidades y se añaden 3 unidades. ¿Lo añade igualmente en otra línea?", ex.Message);
        }

        [TestMethod]
        public void Detalles_EnElJsonConLosNombresDelContrato()
        {
            string json = JsonConvert.SerializeObject(new ProductoRepetidoDTO { Producto = "17404", Nombre = "X", CantidadQueYaTenia = 2, CantidadQueSeAnade = 1 });
            Assert.AreEqual("{\"producto\":\"17404\",\"nombre\":\"X\",\"cantidadQueYaTenia\":2,\"cantidadQueSeAnade\":1}", json);
        }

        [DataTestMethod]
        [DataRow(null, null, DisplayName = "sin el campo (NestoApp, Nesto viejo): como hoy")]
        [DataRow(false, null, DisplayName = "AvisaRepetidos = false: como hoy")]
        [DataRow(true, true, DisplayName = "confirmado: como hoy")]
        public void SinAvisarOConfirmado_SeGuardaComoHoy(bool? avisa, bool? confirmar)
        {
            ReglaProductosRepetidos.Comprobar(Put("40483", avisa, confirmar, Dto(GRABADAS[0]), Nueva("17404")), GRABADAS);
        }

        [TestMethod]
        public void ElEden_NoPregunta()
        {
            ReglaProductosRepetidos.Comprobar(Put(Constantes.ClientesEspeciales.EL_EDEN + "  ", true, null, Dto(GRABADAS[0]), Nueva("17404")), GRABADAS);
        }

        [TestMethod]
        public void OfertasYRegalos_NoCuentan()
        {
            PedidoVentaDTO put = Put("40483", true, null, Dto(GRABADAS[0]),
                Nueva("17404", 1, oferta: 77),                 // parte de un N+M (o el mismo producto a otro precio en la oferta)
                Nueva("17404", 1, precio: 0),                  // regalo a precio 0
                Nueva("17404", 1, descuento: 1M),              // regalo con el 100 %
                Nueva("17404", 1, tipo: Constantes.TiposLineaVenta.CUENTA_CONTABLE));
            Assert.AreEqual(0, ReglaProductosRepetidos.Repetidos(put, GRABADAS).Count);
            ReglaProductosRepetidos.Comprobar(put, GRABADAS);
        }

        [TestMethod]
        public void ProductoNuevo_OLineaExistenteConOtraCantidad_NoPregunta()
        {
            LineaPedidoVentaDTO cambiada = Dto(GRABADAS[0]);
            cambiada.Cantidad = 5;
            ReglaProductosRepetidos.Comprobar(Put("40483", true, null, cambiada, Nueva("17405")), GRABADAS);
        }

        [TestMethod]
        public void LaLineaQueTeniaSeBorraEnElMismoPut_NoEsRepetido()
        {
            LineaPedidoVentaDTO borrada = Dto(GRABADAS[0]);
            borrada.Cantidad = 0;
            Assert.AreEqual(0, ReglaProductosRepetidos.Repetidos(Put("40483", true, null, borrada, Nueva("17404")), GRABADAS).Count);
            // y si no viene (pendiente), también se borra
            Assert.AreEqual(0, ReglaProductosRepetidos.Repetidos(Put("40483", true, null, Nueva("17404")), GRABADAS).Count);
        }

        [TestMethod]
        public void LaDeAlbaranQueNoViene_SeQueda_YCuenta()
        {
            var grabadas = new List<LinPedidoVta> { Grabada(1, "17404", 4, Constantes.EstadosLineaVenta.ALBARAN) };
            List<ProductoRepetidoDTO> r = ReglaProductosRepetidos.Repetidos(Put("40483", true, null, Nueva("17404"), Nueva("17404", 2)), grabadas);
            Assert.AreEqual(1, r.Count);
            Assert.AreEqual(4, r[0].CantidadQueYaTenia);
            Assert.AreEqual(3, r[0].CantidadQueSeAnade, "las dos líneas nuevas del mismo producto, juntas");
        }

        [TestMethod]
        public void VariosRepetidos_UnMensajeConLaLista()
        {
            var grabadas = new List<LinPedidoVta> { Grabada(1, "17404", texto: null), Grabada(2, "41899", 1, texto: "LIMA") };
            var ex = Assert.ThrowsException<NestoBusinessException>(() => ReglaProductosRepetidos.Comprobar(
                Put("40483", true, false, Dto(grabadas[0]), Dto(grabadas[1]), Nueva("41899"), Nueva("17404")), grabadas));
            Assert.AreEqual($"El pedido {PEDIDO} ya tenía estos productos y se vuelven a añadir: 41899 (LIMA): tenía 1 unidad y se añaden 1 unidad; " +
                "17404: tenía 2 unidades y se añaden 1 unidad. ¿Los añade igualmente en otra línea?", ex.Message);
        }

        [TestMethod]
        public void Put_LaComprobacionVaAntesDeTocarLasLineas()
        {
            string codigo = System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs")));
            int put = codigo.IndexOf("public async Task<IHttpActionResult> PutPedidoVenta(", StringComparison.Ordinal);
            int comprobar = codigo.IndexOf("ReglaProductosRepetidos.Comprobar(pedido, cabPedidoVta.LinPedidoVtas)", put, StringComparison.Ordinal);
            int bucleLineas = codigo.IndexOf("foreach (LinPedidoVta linea in cabPedidoVta.LinPedidoVtas.ToList())", put, StringComparison.Ordinal);
            Assert.IsTrue(comprobar > put && comprobar < bucleLineas, "en el PUT y antes de tocar ninguna línea");
        }
    }
}
