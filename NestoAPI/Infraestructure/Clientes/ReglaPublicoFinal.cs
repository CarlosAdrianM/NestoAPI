using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26): la regla ÚNICA de «el cliente es de público final». Es la misma que usa Nesto en
    /// Modulos/PlantillaVenta/Models/PrecioConIvaPublicoFinal.vb (sin su condición del IVA, que allí es solo para enseñar el precio con IVA):
    /// <list type="bullet">
    /// <item>el cliente especial de mostrador <see cref="Constantes.ClientesEspeciales.PUBLICO_FINAL"/> (10458, que está en estado 3), o</item>
    /// <item>una ficha en estado <see cref="Constantes.Clientes.Estados.PUBLICO_FINAL"/> (8).</item>
    /// </list>
    /// El cliente genérico de la tienda online (31517) NO es público final por esta regla: la web ya filtra las ofertas por su audiencia.
    /// Pura.
    /// </summary>
    public static class ReglaPublicoFinal
    {
        public static bool EsPublicoFinal(string cliente, short? estado)
        {
            return string.Equals(cliente?.Trim(), Constantes.ClientesEspeciales.PUBLICO_FINAL, System.StringComparison.Ordinal)
                || estado == Constantes.Clientes.Estados.PUBLICO_FINAL;
        }

        /// <summary>Sin necesidad de leer el estado: el 10458 lo es siempre.</summary>
        public static bool EsElClienteDeMostrador(string cliente)
            => string.Equals(cliente?.Trim(), Constantes.ClientesEspeciales.PUBLICO_FINAL, System.StringComparison.Ordinal);
    }
}
