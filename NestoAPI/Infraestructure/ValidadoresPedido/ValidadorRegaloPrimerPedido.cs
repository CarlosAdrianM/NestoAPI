using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models.PedidosVenta;
using System;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// NestoAPI#912 (Carlos 03/12/26): el regalo de bienvenida del primer pedido de un cliente (una unidad del producto del parámetro
    /// <see cref="RegaloPrimerPedido.CLAVE"/>, hoy el planning 39322, al 100 %) no da error de validación. Acepta SOLO si el pedido lleva
    /// exactamente UNA unidad de regalo de ese producto y es de verdad el primero del cliente (cualquier contacto y sus fichas
    /// equivalentes). Con dos unidades no acepta: la primera no cuenta para el 5 % de material promocional
    /// (<see cref="ValidadorMuestrasYMaterialPromocional"/> la descuenta) y la segunda cuenta como siempre.
    /// </summary>
    public class ValidadorRegaloPrimerPedido : IValidadorAceptacion
    {
        public RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, string numeroProducto, IServicioPrecios servicio)
        {
            var rechazo = new RespuestaValidacion
            {
                ValidacionSuperada = false,
                ProductoId = numeroProducto,
                Motivo = $"El producto {numeroProducto} no es el regalo de bienvenida del primer pedido"
            };
            string producto = numeroProducto?.Trim();
            if (string.IsNullOrEmpty(producto) || pedido?.Lineas == null)
            {
                return rechazo;
            }
            (string bienvenida, int exentas) = RegaloPrimerPedido.Exencion(pedido);
            if (exentas <= 0 || !string.Equals(bienvenida, producto, StringComparison.OrdinalIgnoreCase)
                || ReglaRegaloPrimerPedido.UnidadesDeRegalo(pedido, producto) != exentas)
            {
                return rechazo;
            }
            return new RespuestaValidacion
            {
                ValidacionSuperada = true,
                ProductoId = numeroProducto,
                Motivo = $"El producto {producto} va de regalo de bienvenida porque es el primer pedido del cliente"
            };
        }
    }
}
