namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Incidencia 1762 (Carlos 22/12/26): con qué país se trata el código postal al modificar una ficha. Manda el de la DIRECCIÓN si
    /// viene (el que se elige junto a ella en Nesto); si no, el de la ficha, como siempre. Devuelve el código sin espacios y en
    /// mayúsculas. PURA.
    /// </summary>
    public static class ReglaPaisDireccion
    {
        public static string Decidir(string paisDireccion, string paisFicha)
            => string.IsNullOrWhiteSpace(paisDireccion) ? paisFicha?.Trim() : paisDireccion.Trim().ToUpperInvariant();
    }
}
