using System;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>
    /// Sugerencia 1714 (Laura, Carlos 17/12/26): en el Extracto de Cliente de Nesto, «Ver también los liquidados» para poder elegir un
    /// movimiento totalmente liquidado y desliquidarlo. GET api/ExtractosCliente?cliente=&amp;incluirLiquidados=true&amp;liquidadosDesde=: además
    /// de lo pendiente (lo de siempre), los movimientos con pendiente 0 desde esa fecha. Solo lectura y acotado. PURA.
    /// <list type="bullet">
    /// <item>Sin <c>liquidadosDesde</c>: los últimos <see cref="MESES_POR_DEFECTO"/> meses.</item>
    /// <item>Como mucho <see cref="MESES_MAXIMO"/> meses atrás (una fecha anterior se sube a ese límite) y nunca después de hoy.</item>
    /// <item>Como mucho <see cref="TOPE"/> movimientos liquidados, los más recientes (Nesto lo dice en pantalla si llega al tope).</item>
    /// </list>
    /// </summary>
    public static class ReglaExtractoLiquidados
    {
        public const int MESES_POR_DEFECTO = 3;
        public const int MESES_MAXIMO = 24;
        public const int TOPE = 500;

        /// <summary>Desde qué día se enseñan los liquidados.</summary>
        public static DateTime Desde(DateTime? pedido, DateTime hoy)
        {
            DateTime dia = hoy.Date;
            DateTime minimo = dia.AddMonths(-MESES_MAXIMO);
            DateTime desde = pedido?.Date ?? dia.AddMonths(-MESES_POR_DEFECTO);
            if (desde < minimo)
            {
                return minimo;
            }
            return desde > dia ? dia : desde;
        }
    }
}
