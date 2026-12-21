namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Factura CV2600877 (Carlos 21/12/26): la ficha PRINCIPAL de un cliente es la que da los datos fiscales de sus facturas
    /// (PersistirDatosFiscalesFactura) y sin nombre no se le puede facturar (Facturas.ReglaDatosFiscalesParaFacturar). El alta ya lo
    /// exige (GestorClientes.ValidarNombreFiscal); al modificar se dejaba vaciar. Las demás fichas (contactos de entrega) no cambian.
    /// Las 883 fichas principales antiguas sin nombre no se tocan: solo no se pueden guardar sin él.
    /// </summary>
    public static class ReglaNombreFichaPrincipal
    {
        /// <summary>Null si se puede guardar; si no, el motivo de usted. Pura.</summary>
        public static string MotivoModificar(bool esPrincipal, string nombreNuevo, string cliente, string contacto)
        {
            if (!esPrincipal || !string.IsNullOrWhiteSpace(nombreNuevo))
            {
                return null;
            }
            return $"El nombre de la ficha principal del cliente {cliente?.Trim()} (contacto {contacto?.Trim()}) no puede quedar vacío: " +
                "es el nombre fiscal con el que salen sus facturas. Escríbalo antes de guardar.";
        }
    }
}
