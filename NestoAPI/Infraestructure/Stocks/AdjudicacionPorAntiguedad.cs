using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Stocks
{
    /// <summary>
    /// Incidencia 1750 (Lidia, Carlos 22/12/26), corte 0: EL núcleo puro de «a quién le toca cada unidad» por antigüedad. Antes estaba copiado
    /// en el picking (<see cref="GestorReservasStock"/>, <see cref="GestorReposicionTiendas"/>), en la lectura (<see cref="LectorRepartoStock"/>)
    /// y en el reparto de un solo pedido (<see cref="RepartoStockPorAntiguedad"/>); ahora todos usan este.
    /// <list type="bullet">
    /// <item><b>El orden</b>: por Fecha_Modificación y, a igualdad, por Nº_Orden (<see cref="Ordenar"/>, <see cref="EsAnterior"/>).</item>
    /// <item><b>Lo que le corresponde a una línea de un montón</b> (el «pool»: Algete + tiendas + en camino, antes de repartir) es lo que queda
    /// después de servir ENTERAS todas las líneas anteriores del mismo producto (<see cref="MeCorrespondeDelPool"/>); lo que esas líneas
    /// anteriores necesitan por encima del montón es la deuda que se llevan primero las entradas futuras (<see cref="DeudaAnteriores"/>).</item>
    /// </list>
    /// No toca nada: solo cuenta.
    /// </summary>
    public static class AdjudicacionPorAntiguedad
    {
        /// <summary>Las líneas en el orden en que se reparte el stock: Fecha_Modificación y luego Nº_Orden (Id). Orden estable.</summary>
        public static IOrderedEnumerable<LineaPedidoPicking> Ordenar(IEnumerable<LineaPedidoPicking> lineas)
            => (lineas ?? Enumerable.Empty<LineaPedidoPicking>()).OrderBy(l => l.FechaModificacion).ThenBy(l => l.Id);

        /// <summary>Si <paramref name="otra"/> va antes que <paramref name="linea"/> en el reparto (el mismo orden que <see cref="Ordenar"/>).</summary>
        public static bool EsAnterior(LineaPedidoPicking otra, LineaPedidoPicking linea)
        {
            return otra.FechaModificacion < linea.FechaModificacion
                || (otra.FechaModificacion == linea.FechaModificacion && otra.Id < linea.Id);
        }

        /// <summary>
        /// Lo pendiente que va delante de <paramref name="linea"/>: las líneas de producto del mismo producto, con cantidad positiva, anteriores a
        /// ella (de cualquier almacén y pedido, también del suyo). La propia línea no cuenta.
        /// </summary>
        public static int Delante(LineaPedidoPicking linea, IEnumerable<LineaPedidoPicking> todasLasLineas)
        {
            if (linea == null)
            {
                return 0;
            }
            return (todasLasLineas ?? Enumerable.Empty<LineaPedidoPicking>())
                .Where(o => o != null
                    && o.Producto == linea.Producto
                    && o.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                    && o.Cantidad > 0
                    && o.Id != linea.Id
                    && EsAnterior(o, linea))
                .Sum(o => o.Cantidad);
        }

        /// <summary>El montón del que se reparte: stock de Algete + de las tiendas + lo que viene de camino, ANTES de repartir.</summary>
        public static int Pool(StockProducto stock)
            => stock == null ? 0 : stock.StockDisponible + stock.StockTienda + stock.EnCamino;

        /// <summary>Lo que le corresponde a una línea del montón: min(cantidad, max(0, montón − lo que tiene delante)).</summary>
        public static int MeCorrespondeDelPool(int cantidad, int pool, int delante)
            => Math.Min(cantidad, Math.Max(0, pool - delante));

        /// <summary>
        /// Lo que las líneas anteriores necesitan por encima del montón: lo primero que llegue de fuera (un pedido a proveedor) es para ellas.
        /// </summary>
        public static int DeudaAnteriores(int pool, int delante)
            => Math.Max(0, delante - pool);
    }
}
