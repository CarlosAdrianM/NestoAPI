namespace NestoAPI.Infraestructure
{
    #region Condiciones
    public class DuNoPuedeLlevarCualquierDescuento : ICondicionPrecioDescuento
    {
        public bool precioAceptado(PrecioDescuentoProducto precio)
        {
            // Los productos de la familia Du no pueden tener más de un 15% de descuento
            if (precio.producto.Familia.ToLower().Trim() == "du" && precio.descuentoReal > .15M)
            {
                precio.precioCalculado = (decimal)precio.producto.PVP;
                precio.descuentoCalculado = .15M;
                precio.motivo = "No se puede hacer un descuento superior al 15% en Du";
                return false;
            }
            else
            {
                return true;
            }
        }
    }
    #endregion
}
