using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// Novedades 1719 y 1720 (Andrey, reposición 81933 de Algete a Reina, 17/12/26; Carlos 18/12/26): desde una PDA se dio el 42952 por «No está»
    /// (la línea salió de la reposición) y, once minutos después, otra PDA que tenía la lista cargada leyó 3 unidades. La lectura se guardaba sin
    /// avisar y «Terminar» respondía 409 hablando de «picking» y de «pedido».
    /// <para>LA REGLA (pura), solo en las reposiciones (REPO): una lectura positiva de un producto que ya no está en la reposición (nada que
    /// sacar de él: sin paradas o todas a 0) se GUARDA igual (lo cogido ya está cogido y es la evidencia, como las lecturas de más de #914) y se
    /// AVISA en la respuesta como un exceso de TODA la lectura (<see cref="ExcesoEscaneoDTO.FueraDeLaRecogida"/> y su
    /// <see cref="ExcesoEscaneoDTO.Aviso"/>): las Ariadna que ya conocen los excesos ofrecen «Ya las he devuelto», que sube la lectura en negativo
    /// y deja la reposición lista para terminar. No se rechaza: rechazada, la PDA la seguiría contando y las unidades viajarían a la tienda sin
    /// estar en el traspaso.</para>
    /// <para>En los pickings no cambia nada (NestoAPI#590: lo leído de un pedido sacado del picking se aparta para ese pedido).</para>
    /// </summary>
    public static class ReglaLecturaFueraDeReposicion
    {
        /// <summary>Solo las reposiciones.</summary>
        public static bool Aplica(string tipo) =>
            string.Equals(CasadorEscaneos.NormalizarTipoOrigen(tipo), CasadorEscaneos.ORIGEN_REPOSICION, StringComparison.OrdinalIgnoreCase);

        internal static string Clave(string producto) => producto?.Trim().ToUpperInvariant() ?? string.Empty;

        /// <summary>Lo que se espera sacar del producto en el recorrido (la suma de sus paradas; 0 si ya no está).</summary>
        public static int Esperado(IEnumerable<LineaPickingAlmacenDTO> recorrido, string producto) =>
            (recorrido ?? Enumerable.Empty<LineaPickingAlmacenDTO>())
                .Where(p => p != null && Clave(p.Producto) == Clave(producto))
                .Sum(p => Math.Max(0, p.Cantidad));

        /// <summary>
        /// Los productos leídos (neto, sin faltas) que ya no están en la reposición, con lo leído y quién. Vacía si no hay ninguno. Para el GET de
        /// la recogida y para el 409 de Terminar.
        /// </summary>
        public static List<LecturaFueraRecogidaDTO> Fuera(int numero, IEnumerable<LineaPickingAlmacenDTO> recorrido, IEnumerable<LecturaPickingAlmacen> lecturas)
        {
            List<LineaPickingAlmacenDTO> paradas = (recorrido ?? Enumerable.Empty<LineaPickingAlmacenDTO>()).Where(p => p != null).ToList();
            var fuera = new List<LecturaFueraRecogidaDTO>();
            foreach (IGrouping<string, LecturaPickingAlmacen> producto in (lecturas ?? Enumerable.Empty<LecturaPickingAlmacen>())
                .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto)).GroupBy(l => Clave(l.Producto)))
            {
                int leido = producto.Sum(l => l.Unidades);
                if (leido <= 0 || Esperado(paradas, producto.Key) > 0)
                {
                    continue;
                }
                string codigo = producto.First().Producto.Trim();
                string descripcion = paradas.FirstOrDefault(p => Clave(p.Producto) == producto.Key && !string.IsNullOrWhiteSpace(p.Descripcion))?.Descripcion?.Trim();
                fuera.Add(new LecturaFueraRecogidaDTO
                {
                    Producto = codigo,
                    Descripcion = descripcion,
                    Unidades = leido,
                    Lectores = producto.GroupBy(l => ReglaLecturaDeMas.Persona(l.Usuario) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Key.Length > 0 && g.Sum(l => l.Unidades) > 0)
                        .Select(g => g.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                    Aviso = AvisoLectura(numero, codigo, descripcion, leido, null)
                });
            }
            return fuera.OrderBy(f => f.Producto, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// «VIALES (42952) ya no está en la reposición 81933 (se ha dado por «No está» o se ha quitado de ella): estas 3 unidades no salen.
        /// Devuélvalas a su hueco 001/002/003 y pulse «Ya las he devuelto».»
        /// </summary>
        public static string AvisoLectura(int numero, string producto, string descripcion, int unidades, string hueco)
        {
            bool una = unidades == 1;
            string que = string.IsNullOrWhiteSpace(descripcion) ? $"El producto {producto?.Trim()}" : $"{descripcion.Trim()} ({producto?.Trim()})";
            string cuantas = una ? "esta unidad no sale" : $"estas {unidades} unidades no salen";
            string donde = string.IsNullOrWhiteSpace(hueco) ? "a su hueco" : $"a su hueco {hueco.Trim()}";
            return $"{que} ya no está en la reposición {numero} (se ha dado por «No está» o se ha quitado de ella): {cuantas}. " +
                $"{(una ? "Devuélvala" : "Devuélvalas")} {donde} y pulse «Ya las he devuelto».";
        }

        /// <summary>
        /// El motivo del 409 de Terminar de una reposición con lecturas de productos que ya no están: qué productos, por qué y cómo quitarlas.
        /// </summary>
        public static string MotivoTerminar(IList<string> productos)
        {
            List<string> lista = (productos ?? new List<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (lista.Count == 0)
            {
                return null;
            }
            bool uno = lista.Count == 1;
            return $"Ha leído {string.Join(", ", lista)}, que ya no {(uno ? "está" : "están")} en esta reposición " +
                "(se ha dado por «No está» o se ha quitado de ella). Devuelva esas unidades a su hueco y quite su lectura: " +
                "pulse «Ya las he devuelto» en el aviso de unidades de más o, si no le aparece, avise a la oficina para que la quite.";
        }
    }
}
