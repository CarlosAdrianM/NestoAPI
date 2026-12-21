using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.CorreosPostCompra
{
    /// <summary>
    /// Correo post-compra (Carlos 21/12/26, «No tiene sentido para cursos, esto debería ser solo para productos»): una clienta recibió
    /// «Productos que compraste: 11/01/27. CURSO DE ESPECIALIZACIÓN EN PLASMA» con su vídeo y recomendados (producto 90054, grupo CUR,
    /// ficticio). El correo es de PRODUCTOS: un curso (grupo <see cref="Constantes.Productos.GRUPO_CURSOS"/>) o cualquier ficticio
    /// (cursos, cheques, servicios: no se usan ni se reponen) no sale como comprado, no sirve de base para recomendar y no se recomienda.
    /// Es LA regla: la usan la elección de lo comprado y la de los recomendados; lo que no sale ahí tampoco llega al registro de
    /// recomendaciones ni al grupo de control, que se construyen con el correo ya elegido.
    /// </summary>
    public static class ReglaProductoPostCompra
    {
        /// <param name="grupoProducto">El grupo de la ficha del producto (Productos.Grupo).</param>
        /// <param name="ficticio">Productos.Ficticio; null = no se sabe (no excluye por sí solo).</param>
        /// <param name="grupoLinea">El grupo de la línea del pedido (LinPedidoVta.Grupo), si se tiene: basta con que uno de los dos sea de cursos.</param>
        public static bool EsProductoParaCorreo(string grupoProducto, bool? ficticio, string grupoLinea = null)
        {
            if (ficticio == true)
            {
                return false;
            }
            return !EsCurso(grupoProducto) && !EsCurso(grupoLinea);
        }

        private static bool EsCurso(string grupo)
            => string.Equals(grupo?.Trim(), Constantes.Productos.GRUPO_CURSOS, StringComparison.OrdinalIgnoreCase);
    }
}
