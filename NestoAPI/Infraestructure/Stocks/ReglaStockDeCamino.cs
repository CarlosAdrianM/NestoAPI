using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Stocks
{
    /// <summary>
    /// NestoAPI#938 (novedad 1734, Carlos 18/12/26): de las unidades disponibles de un producto en un almacén, cuántas están ya en él y
    /// cuántas tienen que llegar todavía en una reposición. La lista de Ganavisiones enseñaba «ALG:1» para un regalo que no estaba en la
    /// estantería: la unidad venía de Alcobendas en la reposición del día. Se sigue ofreciendo, pero distinguiéndolo.
    /// <para>Pura y sin consultas: parte del MISMO <see cref="ProductoDTO.StockProducto"/> del que sale el disponible
    /// (<c>ProductoService.CalcularStockBase</c>), así que las dos partes suman siempre <see cref="ProductoDTO.StockProducto.CantidadDisponible"/>.</para>
    /// <para>Lo pendiente de entregar se descuenta primero de lo que ya está: si con eso se agota, lo que queda libre es lo que viene.
    /// Una reposición que SALE del almacén (pendiente de reposición negativo) no trae nada: resta de lo que hay, como en el disponible.</para>
    /// </summary>
    public static class ReglaStockDeCamino
    {
        public static DisponibleSegunDondeEsta Repartir(ProductoDTO.StockProducto stock)
        {
            if (stock == null)
            {
                return new DisponibleSegunDondeEsta(0, 0);
            }
            int disponible = stock.CantidadDisponible;
            int libreEnElAlmacen = Math.Max(0, stock.Stock - stock.PendienteEntregar);
            int enAlmacen = Math.Min(disponible, libreEnElAlmacen);
            return new DisponibleSegunDondeEsta(enAlmacen, disponible - enAlmacen);
        }
    }

    /// <summary>NestoAPI#938: el disponible de un almacén en sus dos partes (<see cref="ReglaStockDeCamino"/>). Ninguna es negativa.</summary>
    public sealed class DisponibleSegunDondeEsta
    {
        public DisponibleSegunDondeEsta(int enAlmacen, int deCamino)
        {
            EnAlmacen = enAlmacen;
            DeCamino = deCamino;
        }

        public int EnAlmacen { get; }
        public int DeCamino { get; }
    }
}
