using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 1696 (Manuel, 16/12/26): LA regla de «el pedido ya tuvo una entrega anterior»: alguna línea de producto con cantidad
    /// positiva ya en albarán o factura (Estado ≥ 2), la misma definición que el pedido perfecto. La usan el aviso al coger picking de lo
    /// que quedaba pendiente (<see cref="Models.Picking.GestorAvisosPicking"/>, en memoria sobre las líneas que ya lee el picking) y el aviso
    /// del comentario de picking repetido en el packing de papel y de Ariadna (<see cref="LeerUltimasEntregasAsync"/>, una consulta corta
    /// por packing y solo de los pedidos con comentario).
    /// </summary>
    public static class ReglaEntregaAnterior
    {
        /// <summary>La misma condición, en SQL, sobre LinPedidoVta con el alias <c>l</c>.</summary>
        public const string SQL_LINEA_ENTREGADA = "l.TipoLinea = 1 AND l.Cantidad > 0 AND l.Estado >= 2";

        /// <summary>True si la línea cuenta como ya entregada (producto, cantidad positiva y en albarán o factura).</summary>
        public static bool EsLineaEntregada(short estado, byte? tipoLinea, short? cantidad)
            => estado >= Constantes.EstadosLineaVenta.ALBARAN && tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && (cantidad ?? 0) > 0;

        /// <summary>
        /// Las líneas de otros pickings: un packing que se reimprime con su albarán ya hecho no puede contar como «entrega anterior» lo
        /// que es él mismo. La fecha es la del albarán (o la de la factura si no la tiene).
        /// </summary>
        internal const string SQL_ULTIMAS_ENTREGAS = @"
SELECT l.[Número] AS Pedido, MAX(ISNULL(l.[Fecha Albarán], l.[Fecha Factura])) AS Fecha
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.[Número] IN ({0}) AND " + SQL_LINEA_ENTREGADA + @" AND ISNULL(l.Picking, 0) <> @picking
GROUP BY l.[Número]";

        /// <summary>Tope de pedidos por consulta (un packing nunca se acerca: es por seguridad del IN).</summary>
        internal const int MAXIMO_PEDIDOS = 500;

        /// <summary>Una fila de <see cref="SQL_ULTIMAS_ENTREGAS"/> (SqlQuery: una columna por propiedad).</summary>
        public class UltimaEntregaPedido
        {
            public int Pedido { get; set; }
            public DateTime? Fecha { get; set; }
        }

        /// <summary>
        /// La última entrega anterior de cada pedido (fuera de <paramref name="picking"/>): pedido → fecha (null si la línea no tiene
        /// fecha de albarán ni de factura). Los pedidos sin entrega anterior no están en el diccionario. Sin pedidos no consulta nada.
        /// Por número de pedido, sin empresa: el traspaso a la empresa espejo conserva el número (como el resto del picking).
        /// </summary>
        public static async Task<Dictionary<int, DateTime?>> LeerUltimasEntregasAsync(Database baseDeDatos, int picking, IEnumerable<int> pedidos)
        {
            List<int> lista = (pedidos ?? Enumerable.Empty<int>()).Where(p => p > 0).Distinct().Take(MAXIMO_PEDIDOS).ToList();
            if (lista.Count == 0 || baseDeDatos == null)
            {
                return new Dictionary<int, DateTime?>();
            }
            var parametros = new List<object> { new SqlParameter("@picking", picking) };
            var marcas = new List<string>();
            for (int i = 0; i < lista.Count; i++)
            {
                marcas.Add("@p" + i);
                parametros.Add(new SqlParameter("@p" + i, lista[i]));
            }
            List<UltimaEntregaPedido> filas = await baseDeDatos
                .SqlQuery<UltimaEntregaPedido>(string.Format(SQL_ULTIMAS_ENTREGAS, string.Join(", ", marcas)), parametros.ToArray())
                .ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.Pedido).ToDictionary(g => g.Key, g => g.Max(f => f.Fecha));
        }
    }
}
