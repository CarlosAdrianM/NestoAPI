using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Reposiciones
{
    /// <summary>
    /// Sugerencia 1698 (Paloma, 16/12/26): en la reposición que sale de una TIENDA (origen sin control de ubicaciones) las líneas
    /// van por casa: el nombre visible de la familia (Familias.Descripción, el que pinta Ariadna), sin distinguir mayúsculas ni
    /// tildes, las que no tienen familia al final; dentro de cada casa, por subgrupo y producto como antes (lo que ordenaba la
    /// consulta). Desde Algete (con ubicaciones) manda el hueco y no se toca nada.
    /// </summary>
    public static class ReglaOrdenLineasReposicion
    {
        private static readonly CompareInfo COMPARADOR = CultureInfo.GetCultureInfo("es-ES").CompareInfo;
        private const CompareOptions SIN_MAYUSCULAS_NI_TILDES = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

        /// <summary>¿Se ordena por casa? Solo si el origen NO tiene control de ubicaciones (una tienda).</summary>
        public static bool OrdenaPorCasa(bool origenConUbicaciones)
        {
            return !origenConUbicaciones;
        }

        /// <summary>
        /// Las filas en el orden en que se enseñan. Con ubicaciones, tal cual llegan. No cambia la lista de entrada.
        /// </summary>
        public static List<FilaReposicionEnPreparacion> Ordenar(IEnumerable<FilaReposicionEnPreparacion> filas, bool origenConUbicaciones)
        {
            List<FilaReposicionEnPreparacion> lista = (filas ?? Enumerable.Empty<FilaReposicionEnPreparacion>()).Where(f => f != null).ToList();
            if (!OrdenaPorCasa(origenConUbicaciones))
            {
                return lista;
            }
            return lista
                .OrderBy(f => SinFamilia(f.Familia))
                .ThenBy(f => Limpio(f.Familia), Comparer<string>.Create(CompararFamilia))
                .ThenBy(f => Limpio(f.SubGrupo), Comparer<string>.Create(CompararCodigo))
                .ThenBy(f => Limpio(f.Producto), Comparer<string>.Create(CompararCodigo))
                .ToList();
        }

        /// <summary>Sin mayúsculas ni tildes: «eva visnú» = «Eva Visnu».</summary>
        internal static int CompararFamilia(string a, string b)
        {
            return COMPARADOR.Compare(a ?? string.Empty, b ?? string.Empty, SIN_MAYUSCULAS_NI_TILDES);
        }

        /// <summary>Como el ORDER BY de antes: los vacíos primero y sin distinguir mayúsculas.</summary>
        private static int CompararCodigo(string a, string b)
        {
            if (a == null || b == null)
            {
                return a == null ? (b == null ? 0 : -1) : 1;
            }
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SinFamilia(string familia)
        {
            return Limpio(familia) == null;
        }

        private static string Limpio(string texto)
        {
            return string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
        }
    }
}
