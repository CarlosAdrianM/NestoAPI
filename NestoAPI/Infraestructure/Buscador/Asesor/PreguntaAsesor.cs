using System.Linq;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// LA REGLA de «esto es un código, no una pregunta» (pura; Carlos 30/12/26, caso «24344»: un producto anulado que el buscador de productos
    /// no encuentra y que por eso acababa en el asesor). Un texto es un código si lleva alguna cifra y además:
    ///   - es UNA sola «palabra» (sin espacios dentro): «24344», «PQ-120», «¿39322?»; o
    ///   - no lleva ninguna letra: «24344 24345», «600 123 456».
    /// Una palabra sin cifras («cajas») no es un código: decide el asesor, como siempre.
    /// </summary>
    public static class ReglaCodigoAsesor
    {
        public const int LARGO_MAXIMO_REFERENCIA = 15;

        public static bool EsCodigo(string texto)
        {
            string t = (texto ?? string.Empty).Trim();
            return t.Any(char.IsDigit) && (!t.Any(char.IsWhiteSpace) || !t.Any(char.IsLetter));
        }

        /// <summary>La referencia que hay que buscar (sin los signos de los extremos); null si no puede ser la de un producto.</summary>
        public static string Referencia(string texto)
        {
            string t = (texto ?? string.Empty).Trim();
            int desde = 0;
            int hasta = t.Length;
            while (desde < hasta && !char.IsLetterOrDigit(t[desde]))
            {
                desde++;
            }
            while (hasta > desde && !char.IsLetterOrDigit(t[hasta - 1]))
            {
                hasta--;
            }
            string r = t.Substring(desde, hasta - desde);
            return r.Length == 0 || r.Length > LARGO_MAXIMO_REFERENCIA || r.Any(char.IsWhiteSpace) ? null : r;
        }
    }

    /// <summary>Lo que se contesta a un código, sin modelo (pura): el producto que es y si está anulado, o que escriba su duda con una frase.</summary>
    public static class ReglaNoEsPreguntaAsesor
    {
        public const string AVISO_ANULADO = "El producto {0} ({1}) está anulado.";
        public const string AVISO_PRODUCTO = "{0} es el producto {1}. Búsquelo como producto.";
        public const string AVISO_FRASE = "Esto es el asesor técnico: escriba su duda con una frase, por ejemplo \"¿Qué crema le doy a una clienta con rosácea?\".";

        public static string Aviso(ProductoLeidoAsesor p) =>
            string.IsNullOrWhiteSpace(p?.Producto) ? AVISO_FRASE : string.Format(p.Anulado ? AVISO_ANULADO : AVISO_PRODUCTO, p.Producto.Trim(), (p.Nombre ?? string.Empty).Trim());

        public static ProductoBuscadoAsesorDTO Producto(ProductoLeidoAsesor p) =>
            string.IsNullOrWhiteSpace(p?.Producto) ? null : new ProductoBuscadoAsesorDTO { Producto = p.Producto.Trim(), Nombre = p.Nombre?.Trim(), Anulado = p.Anulado };
    }
}
