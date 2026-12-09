using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Linq;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    // NestoAPI#203: Prestashop aplica vouchers (cupones de descuento) que el módulo
    // CanalesExternos transforma en un descuento sobre la línea. Ese descuento ya viene
    // aplicado por el motor de la tienda online, así que lo aceptamos automáticamente
    // cuando TODAS las líneas del pedido son WEB y el descuento real es uno de los
    // valores autorizados. Cualquier otro descuento debe pasar por revisión manual (puede
    // ser un error o un caso fuera de política).
    //
    // Autorizados: SOLO el 5%, el 10% y el 15% EXACTOS (los vouchers concretos de Prestashop). No
    // es un tramo: un 3%, un 4% o un 12% van a revisión manual.
    // 09/12/26 (Carlos): se añade el 10% del cupón «Cumpleaños» (pedido web 21545 de la tienda,
    // parado al importarlo). Pendiente con #877: autorizar por el código del cupón y no por el porcentaje.
    public class ValidadorDescuentoTiendaOnline : IValidadorAceptacion
    {
        // Descuentos exactos de los vouchers de Prestashop que se autorizan automáticamente.
        public static readonly decimal[] DESCUENTOS_VOUCHER_AUTORIZADOS = { 0.05m, 0.10m, 0.15m };

        public RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, string numeroProducto, IServicioPrecios servicio)
        {
            RespuestaValidacion respuestaDenegada = new RespuestaValidacion
            {
                ValidacionSuperada = false,
                Motivo = "El producto " + numeroProducto + " no es elegible para el descuento por voucher de tienda online",
                ProductoId = numeroProducto
            };

            if (pedido?.Lineas == null || !pedido.Lineas.Any())
            {
                return respuestaDenegada;
            }

            // NestoAPI#435: solo WEB. La app (APP) NO entra: no tiene vouchers de Prestashop, asi
            // que cualquier descuento suyo debe pasar por revision manual como el de cualquiera.
            if (!pedido.Lineas.All(l => l.formaVenta == Constantes.FormasVenta.TIENDA_ONLINE))
            {
                return respuestaDenegada;
            }

            PrecioDescuentoProducto oferta = GestorOfertasPedido.MontarOfertaPedido(numeroProducto, pedido, servicio);
            if (oferta?.descuentoReal == null)
            {
                return respuestaDenegada;
            }

            decimal descuentoRedondeado = Math.Round(oferta.descuentoReal.Value, 3);
            if (!DESCUENTOS_VOUCHER_AUTORIZADOS.Contains(descuentoRedondeado))
            {
                return respuestaDenegada;
            }

            return new RespuestaValidacion
            {
                ValidacionSuperada = true,
                Motivo = "Descuento del " + descuentoRedondeado.ToString("P2") + " para el producto " + numeroProducto + " permitido por venir de tienda online (voucher Prestashop)",
                ProductoId = numeroProducto
            };
        }
    }
}
