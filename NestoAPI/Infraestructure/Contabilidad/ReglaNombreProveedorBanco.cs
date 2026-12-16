using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.Contabilidad
{
    /// <summary>Lo que hace falta de un proveedor para reconocerlo por el nombre que pone el banco.</summary>
    public class ProveedorPorNombre
    {
        public string Numero { get; set; }
        public string Nombre { get; set; }
        public short? Estado { get; set; }
    }

    /// <summary>
    /// Carlos 16/12/26: el banco escribe los nombres a su manera («DISENO» por «DISEÑO», «UPAMA SA» por «UPAMA S.A.», y a veces la Ñ llega
    /// ilegible, «DISE�O») y el pago no encontraba a su proveedor. La BD ya no distingue tildes, pero la Ñ es otra letra. Aquí se comparan solo
    /// letras y cifras, sin tildes y con la Ñ como N; un carácter ilegible vale por uno cualquiera. Solo si queda UN proveedor: ante la duda, ninguno.
    /// </summary>
    public static class ReglaNombreProveedorBanco
    {
        /// <summary>Con menos letras, un trozo de nombre casa con cualquiera.</summary>
        public const int MINIMO_LETRAS = 8;
        private const char ILEGIBLE = '�';

        public static string Buscar(string nombreBanco, IEnumerable<ProveedorPorNombre> proveedores)
        {
            string buscado = Normalizar(nombreBanco);
            if (buscado.Count(c => c != ILEGIBLE) < MINIMO_LETRAS)
            {
                return string.Empty;
            }
            List<KeyValuePair<string, ProveedorPorNombre>> casan = (proveedores ?? Enumerable.Empty<ProveedorPorNombre>())
                .Where(p => p != null)
                .Select(p => new KeyValuePair<string, ProveedorPorNombre>(Normalizar(p.Nombre), p))
                .Where(p => Contiene(p.Key, buscado))
                .ToList();
            return Unico(casan)
                ?? Unico(casan.Where(p => p.Key.Length == buscado.Length))
                ?? Unico(casan.Where(p => p.Value.Estado >= 0))
                ?? string.Empty;
        }

        private static string Unico(IEnumerable<KeyValuePair<string, ProveedorPorNombre>> casan)
        {
            List<string> numeros = casan.Select(p => p.Value.Numero?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct().Take(2).ToList();
            return numeros.Count == 1 ? numeros[0] : null;
        }

        internal static string Normalizar(string nombre)
        {
            var letras = new StringBuilder();
            foreach (char c in (nombre ?? string.Empty).ToUpperInvariant().Normalize(NormalizationForm.FormD))
            {
                if (c == ILEGIBLE || (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
                {
                    _ = letras.Append(c);
                }
            }
            return letras.ToString();
        }

        private static bool Contiene(string nombre, string buscado)
        {
            for (int i = 0; i + buscado.Length <= nombre.Length; i++)
            {
                int j = 0;
                while (j < buscado.Length && (buscado[j] == ILEGIBLE || buscado[j] == nombre[i + j]))
                {
                    j++;
                }
                if (j == buscado.Length)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
