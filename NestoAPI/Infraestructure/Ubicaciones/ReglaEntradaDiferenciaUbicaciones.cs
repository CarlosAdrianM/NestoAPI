using System;

namespace NestoAPI.Infraestructure.Ubicaciones
{
    /// <summary>
    /// Producto 38139, reposición 81961 (Carlos 30/12/26): cuántas unidades de una ENTRADA por diferencia de reposición hay que meter en
    /// Ubicaciones. El ajuste al recibir bajó el stock de Algete sin quitar nada de los huecos (el producto estaba en dos y no se elige uno
    /// a ciegas) y, al deshacerlo, la vuelta metía la unidad otra vez: stock 6, ubicaciones 7. Solo entra lo que falta para llegar al
    /// stock que queda. Pura.
    /// </summary>
    public static class ReglaEntradaDiferenciaUbicaciones
    {
        /// <param name="cantidad">Lo que ha entrado de stock.</param>
        /// <param name="stockTrasElMovimiento">El stock del almacén (empresa y espejo) con la entrada ya contabilizada.</param>
        /// <param name="ubicado">Lo que suman sus ubicaciones vivas (empresa y espejo), antes de meter nada.</param>
        public static int UnidadesQueEntran(int cantidad, int stockTrasElMovimiento, int ubicado)
        {
            return cantidad <= 0 ? 0 : Math.Min(cantidad, Math.Max(0, stockTrasElMovimiento - ubicado));
        }
    }
}
