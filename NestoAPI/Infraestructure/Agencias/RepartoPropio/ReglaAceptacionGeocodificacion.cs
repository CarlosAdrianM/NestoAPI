using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NestoAPI.Infraestructure.Direcciones;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Incidencia 1699: qué es lo que devuelve un buscador.</summary>
    public enum TipoCandidatoGeocodificacion
    {
        /// <summary>Un portal (CartoCiudad type=portal; Nominatim con house_number).</summary>
        Portal,
        /// <summary>La calle, sin portal (CartoCiudad callejero/carretera; Nominatim con road y sin número).</summary>
        Via,
        /// <summary>Cualquier otra cosa (municipio, código postal, topónimo…): no se acepta nunca como dirección.</summary>
        Otro
    }

    /// <summary>Incidencia 1699: un resultado de CartoCiudad o de Nominatim, en la forma común que juzga la regla.</summary>
    public class CandidatoGeocodificacion
    {
        /// <summary>Null (o 0,0) si el buscador no las da en la lista (las vías de CartoCiudad: hay que pedir su ficha).</summary>
        public decimal? Latitud { get; set; }
        public decimal? Longitud { get; set; }
        public string CodigoPostal { get; set; }
        /// <summary>Dos cifras; si no viene, las del <see cref="CodigoPostal"/>.</summary>
        public string CodigoProvincia { get; set; }
        /// <summary>Los nombres de municipio y población que da (CartoCiudad muni y poblacion; Nominatim city/town/village/municipality).</summary>
        public List<string> Municipios { get; set; } = new List<string>();
        /// <summary>El nombre de la calle tal como lo da (puede llevar el tipo de vía y el número: la regla los quita).</summary>
        public string Calle { get; set; }
        public TipoCandidatoGeocodificacion Tipo { get; set; }
        public int? Numero { get; set; }
        /// <summary>CartoCiudad: id y type para pedir la ficha con la geometría.</summary>
        public string Id { get; set; }
        public string TipoOrigen { get; set; }

        public bool TieneCoordenadas => CoordenadasGeo.Validas(Latitud, Longitud);
        internal string Provincia => !string.IsNullOrWhiteSpace(CodigoProvincia) ? CodigoProvincia.Trim() : ReglaCodigoPostalGoogle.CodigoProvincia(CodigoPostal);
    }

    /// <summary>Incidencia 1699: lo que se busca (la calle sin el número, el número, el CP y la población de la ficha).</summary>
    public class DireccionBuscada
    {
        public DireccionBuscada(string calle, int? numero, string codigoPostal, string poblacion)
        {
            Calle = calle?.Trim();
            Numero = numero;
            CodigoPostal = codigoPostal?.Trim();
            Poblacion = poblacion?.Trim();
        }

        public string Calle { get; }
        public int? Numero { get; }
        public string CodigoPostal { get; }
        public string Poblacion { get; }

        /// <summary>De la calle para buscar («Calle Marqués de la Valdavia 3»): el número es la última palabra si es un número.</summary>
        public static DireccionBuscada DesdeCalleParaBuscar(string calleParaBuscar, string codigoPostal, string poblacion)
        {
            string calle = calleParaBuscar?.Trim();
            int? numero = null;
            if (!string.IsNullOrEmpty(calle))
            {
                Match m = Regex.Match(calle, @"^(.*\D)\s+(\d{1,5})$");
                if (m.Success)
                {
                    calle = m.Groups[1].Value.Trim();
                    numero = int.Parse(m.Groups[2].Value);
                }
            }
            return new DireccionBuscada(calle, numero, codigoPostal, poblacion);
        }
    }

    /// <summary>
    /// Incidencia 1699 (Miguel: «C/ Marqués de la Valdavia, 3», 28012 Madrid, que Nominatim ponía en Collado Villalba). LA regla de
    /// aceptación, la misma para CartoCiudad y para Nominatim. Pura. Se acepta:
    /// <list type="number">
    /// <item>mismo CP y portal exacto;</item>
    /// <item>mismo CP y otro portal de la calle;</item>
    /// <item>mismo CP y la vía;</item>
    /// <item>otro CP del MISMO municipio (nombre sin tildes ni mayúsculas, «LAS ROZAS»/«Las Rozas de Madrid», «VILLALBA»/«Collado
    /// Villalba») y de la misma provincia, solo con el portal exacto (28110 de la ficha / 28119 oficial en Algete);</item>
    /// <item>lo mismo, si la ficha no lleva número, con la calle (por qué: sin número no hay portal que comparar).</item>
    /// </list>
    /// En todos, el nombre de la calle tiene que ser el mismo (sin tipo de vía, artículos ni tratamientos: «Marqués de la Valdavia»
    /// = «MARQUES DE VALDAVIA», «Rubens» = «PINTOR RUBENS»; «San José» ≠ «San José de Calasanz»). Cualquier otra cosa se rechaza:
    /// homónimos de otra provincia, otro municipio, centros comerciales y urbanizaciones sin calle.
    /// </summary>
    public static class ReglaAceptacionGeocodificacion
    {
        public enum Nivel
        {
            MismoCpPortalExacto = 1,
            MismoCpPortal = 2,
            MismoCpVia = 3,
            MismoMunicipioPortalExacto = 4,
            MismoMunicipioViaSinNumero = 5
        }

        private static readonly HashSet<string> TIPOS_VIA = new HashSet<string>
        {
            "CALLE", "CL", "C", "CALLEJON", "AVENIDA", "AVDA", "AVD", "AV", "PASEO", "PS", "PLAZA", "PZA", "PL", "CARRETERA", "CTRA", "CR",
            "RONDA", "RDA", "TRAVESIA", "TRV", "GLORIETA", "GTA", "CAMINO", "CM", "PASAJE", "PJ", "BULEVAR", "COSTANILLA", "CUESTA",
            "AUTOVIA", "VIA", "URBANIZACION", "URB", "POLIGONO", "POL", "SECTOR", "PARQUE", "PLAZUELA", "PLACETA", "PARTICULAR", "VEREDA"
        };

        private static readonly HashSet<string> ARTICULOS = new HashSet<string>
        {
            "DE", "DEL", "LA", "LAS", "LO", "LOS", "EL", "Y", "A", "AL", "D", "L"
        };

        // Tratamientos que una ficha pone y el callejero no (o al revés): «Rubens» / «Pintor Rubens».
        private static readonly HashSet<string> TRATAMIENTOS = new HashSet<string>
        {
            "SAN", "SANTA", "SANTO", "PINTOR", "DOCTOR", "DR", "DRA", "GENERAL", "GRAL", "MARQUES", "MARQUESA", "CONDE", "CONDESA", "DUQUE",
            "DUQUESA", "PADRE", "MAESTRO", "ESCRITOR", "POETA", "MUSICO", "ESCULTOR", "ARQUITECTO", "INFANTA", "INFANTE", "PRINCIPE",
            "PRINCESA", "REY", "REINA", "CAPITAN", "CORONEL", "ALCALDE", "PROFESOR", "NTRA", "NUESTRA", "SRA", "SENORA", "VIRGEN", "FRAY", "SOR",
            "HERMANOS", "HERMANAS", "DON", "DONA", "PRESIDENTE", "CARDENAL", "OBISPO", "MAESTRA", "INGENIERO", "COMANDANTE", "TENIENTE"
        };

        /// <summary>El nivel con el que se acepta el candidato; null si se rechaza.</summary>
        public static Nivel? Juzgar(DireccionBuscada buscada, CandidatoGeocodificacion candidato)
        {
            if (buscada == null || candidato == null || candidato.Tipo == TipoCandidatoGeocodificacion.Otro || string.IsNullOrWhiteSpace(buscada.Calle))
            {
                return null;
            }
            string provincia = ReglaCodigoPostalGoogle.CodigoProvincia(buscada.CodigoPostal);
            if (provincia == null || candidato.Provincia != provincia || !MismaCalle(buscada.Calle, candidato.Calle))
            {
                return null;
            }
            bool portal = candidato.Tipo == TipoCandidatoGeocodificacion.Portal;
            bool portalExacto = portal && buscada.Numero.HasValue && candidato.Numero == buscada.Numero;
            if (string.Equals(Limpio(candidato.CodigoPostal), buscada.CodigoPostal, StringComparison.Ordinal))
            {
                return portalExacto ? Nivel.MismoCpPortalExacto : portal ? Nivel.MismoCpPortal : Nivel.MismoCpVia;
            }
            if (!candidato.Municipios.Any(m => MismoMunicipio(buscada.Poblacion, m)))
            {
                return null;
            }
            if (portalExacto)
            {
                return Nivel.MismoMunicipioPortalExacto;
            }
            return buscada.Numero.HasValue ? (Nivel?)null : Nivel.MismoMunicipioViaSinNumero;
        }

        /// <summary>Los aceptados, del mejor al peor (a igual nivel, en el orden del buscador).</summary>
        public static List<(CandidatoGeocodificacion Candidato, Nivel Nivel)> Ordenar(DireccionBuscada buscada, IEnumerable<CandidatoGeocodificacion> candidatos)
        {
            return (candidatos ?? Enumerable.Empty<CandidatoGeocodificacion>())
                .Select((c, i) => (Candidato: c, Nivel: Juzgar(buscada, c), Orden: i))
                .Where(x => x.Nivel.HasValue)
                .OrderBy(x => x.Nivel.Value).ThenBy(x => x.Orden)
                .Select(x => (x.Candidato, x.Nivel.Value))
                .ToList();
        }

        /// <summary>El mejor aceptado que ya trae coordenadas; null si ninguno.</summary>
        public static CandidatoGeocodificacion Elegir(DireccionBuscada buscada, IEnumerable<CandidatoGeocodificacion> candidatos)
            => Ordenar(buscada, candidatos).Select(x => x.Candidato).FirstOrDefault(c => c.TieneCoordenadas);

        // ------------------------------------------------------------------ nombres

        /// <summary>
        /// ¿Es la misma calle? Las palabras significativas (sin tipo de vía, artículos ni números) tienen que ser las mismas, admitiendo
        /// una letra de diferencia en las de 5 o más; sin los tratamientos si así coinciden.
        /// </summary>
        internal static bool MismaCalle(string pedida, string candidata)
        {
            List<string> a = PalabrasCalle(pedida);
            List<string> b = PalabrasCalle(candidata);
            if (a.Count == 0 || b.Count == 0)
            {
                return false;
            }
            if (MismasPalabras(a, b))
            {
                return true;
            }
            List<string> a2 = a.Where(p => !TRATAMIENTOS.Contains(p)).ToList();
            List<string> b2 = b.Where(p => !TRATAMIENTOS.Contains(p)).ToList();
            return a2.Count > 0 && b2.Count > 0 && MismasPalabras(a2, b2);
        }

        internal static List<string> PalabrasCalle(string calle)
        {
            string texto = DireccionParada.Normalizar(calle);
            // CartoCiudad: «CALLE MAYOR 1 C, Madrid» / «CALLE RIO TIETAR (DEL), El Nogal (Algete)»: la calle es lo de antes de la coma.
            int coma = (calle ?? string.Empty).IndexOf(',');
            if (coma > 0)
            {
                texto = DireccionParada.Normalizar(calle.Substring(0, coma));
            }
            // «C.C.» / «CENTRO COMERCIAL» es una palabra que cuenta: «C.C. Plaza Norte» no es la «Calle Norte».
            texto = Regex.Replace(" " + texto + " ", @" (C C|CENTRO COMERCIAL) ", " CC ").Trim();
            List<string> palabras = texto.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p.Length > 1 && !p.All(char.IsDigit) && !ARTICULOS.Contains(p))
                .Distinct()
                .ToList();
            List<string> sinTipo = palabras.Where(p => !TIPOS_VIA.Contains(p)).ToList();
            // «Calle de la Vía», «Plaza del Parque»: el nombre es también un tipo de vía. Se quita solo el primero.
            return sinTipo.Count > 0 ? sinTipo : palabras.Skip(1).ToList();
        }

        private static bool MismasPalabras(List<string> a, List<string> b)
            => a.All(x => b.Any(y => Parecidas(x, y))) && b.All(y => a.Any(x => Parecidas(x, y)));

        private static bool Parecidas(string x, string y)
            => x == y || (x.Length >= 5 && y.Length >= 5 && Levenshtein(x, y) <= 1);

        /// <summary>
        /// ¿Es el mismo municipio? Igual sin tildes ni artículos; o uno es el otro sin su «DE …» final («LAS ROZAS» / «Las Rozas de
        /// Madrid»); o uno es la última parte del otro, cuando el otro no lleva «DE» («VILLALBA» / «Collado Villalba»). Así «MADRID»
        /// no es «Las Rozas de Madrid» ni «Torrejón de Ardoz» es «Torrejón de la Calzada».
        /// </summary>
        internal static bool MismoMunicipio(string a, string b)
        {
            string na = DireccionParada.Normalizar(a);
            string nb = DireccionParada.Normalizar(b);
            if (na.Length == 0 || nb.Length == 0)
            {
                return false;
            }
            string ca = SinArticulos(na);
            string cb = SinArticulos(nb);
            if (ca == cb)
            {
                return true;
            }
            if (ca == SinArticulos(AntesDeDe(nb)) || cb == SinArticulos(AntesDeDe(na)))
            {
                return true;
            }
            return SufijoSinDe(ca, nb) || SufijoSinDe(cb, na);
        }

        private static bool SufijoSinDe(string corto, string largoNormalizado)
        {
            if (corto.Length == 0 || (" " + largoNormalizado + " ").Contains(" DE "))
            {
                return false;
            }
            string largo = SinArticulos(largoNormalizado);
            return largo.Length > corto.Length && largo.EndsWith(" " + corto, StringComparison.Ordinal);
        }

        private static string AntesDeDe(string normalizado)
        {
            int i = normalizado.IndexOf(" DE ", StringComparison.Ordinal);
            return i > 0 ? normalizado.Substring(0, i) : normalizado;
        }

        private static string SinArticulos(string normalizado)
            => string.Join(" ", normalizado.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(p => !ARTICULOS.Contains(p)));

        private static string Limpio(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

        private static int Levenshtein(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++)
            {
                d[i, 0] = i;
            }
            for (int j = 0; j <= b.Length; j++)
            {
                d[0, j] = j;
            }
            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++)
                {
                    int coste = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + coste);
                }
            }
            return d[a.Length, b.Length];
        }
    }
}
