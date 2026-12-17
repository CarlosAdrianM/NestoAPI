using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Lo que deciden los filtros v4 antes de buscar.</summary>
    public class FiltroAsesor
    {
        /// <summary>Lo que la persona no quiere que lleve (como lo dijo el modelo).</summary>
        public List<string> Sin { get; set; } = new List<string>();
        /// <summary>Pide un producto (no un aparato): los aparatos (grupo APA) no compiten.</summary>
        public bool BuscaProducto { get; set; }
        /// <summary>Por producto del catálogo, si sigue en la búsqueda; null si no se ha quitado ninguno.</summary>
        public bool[] Dentro { get; set; }
        public int Quitados { get; set; }
    }

    /// <summary>
    /// Los filtros v4 del asesor, POR PROGRAMA y sin depender de que el modelo haga caso (puros):
    /// <list type="bullet">
    /// <item>«sin X»: fuera los productos cuya ficha dice que llevan X o algo de su familia (las familias son un dato importable,
    /// <see cref="TextosAsesor.FAMILIAS_INGREDIENTES"/>); no cuenta lo que va detrás de «sin», «libre de», «no contiene», «0 %»…</item>
    /// <item>si busca un producto, los aparatos (grupo APA) fuera; si además lo va a usar con un aparato que ya tiene, el uso es cabina.</item>
    /// <item>después de elegir: si la ficha de una opción no confirma que no lo lleva, se quita la frase que lo afirma y se avisa; y si la
    /// persona mencionó algo de salud, se quita lo que el porqué diga sobre enfermedades.</item>
    /// </list>
    /// </summary>
    public static class ReglaFiltrosAsesor
    {
        public const string GRUPO_APARATOS = "APA";
        public const string BUSCA_PRODUCTO = "producto";
        public const string USO_CABINA = "cabina";
        public const string AVISO_SIN_CONFIRMAR = " (Su ficha no confirma que no lleve {0}: mire la composición en el envase.)";
        public const string POR_QUE_NEUTRO = "Encaja con lo que pide por el tipo de producto y su indicación.";
        public const int LARGO_MINIMO_INGREDIENTE = 3;
        public const int LARGO_MINIMO_FRASE = 25;
        public const int MIRADO_ANTES = 70;

        private const string NEGACION = @"\b(sin|libres? de|no (contiene|lleva|incluye)|0 ?%|exent[oa]s? de)\b";
        /// <summary>Lo que el porqué no puede decir de la salud de la persona (se quita esa parte de la frase).</summary>
        public const string SALUD = @"\b(tiroid|diabet|hipertens|medicaci|enfermed|alergi|marcapasos|epilep|problemas? (de|del|con)|herida)";

        private static readonly Regex NEGACION_RE = new Regex(NEGACION, RegexOptions.CultureInvariant);
        private static readonly Regex PLURAL = new Regex("(es|s)$", RegexOptions.CultureInvariant);
        private static readonly Regex CORTE_ANTES = new Regex(@"[.;:\n]", RegexOptions.CultureInvariant);
        private static readonly Regex FRASES = new Regex(@"(?<=[.;])\s+", RegexOptions.CultureInvariant);
        private static readonly Regex COMAS = new Regex(@",\s*", RegexOptions.CultureInvariant);
        private static readonly Regex SALUD_RE = new Regex(SALUD, RegexOptions.CultureInvariant);
        private static readonly ConcurrentDictionary<string, Regex> EXPRESIONES = new ConcurrentDictionary<string, Regex>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, List<string>>> FAMILIAS = new ConcurrentDictionary<string, IReadOnlyDictionary<string, List<string>>>(StringComparer.Ordinal);

        private static Regex Expresion(string patron) => EXPRESIONES.GetOrAdd(patron, p => new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

        /// <summary><c>plano()</c>: minúsculas y sin tildes (NFD sin marcas).</summary>
        public static string Plano(string t)
        {
            string d = (t ?? string.Empty).ToLowerInvariant().Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(d.Length);
            foreach (char c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>Sin el plural final («es» o «s»), como <c>re.sub(r'(es|s)$','',x)</c>.</summary>
        public static string Raiz(string x) => PLURAL.Replace(x ?? string.Empty, string.Empty);

        /// <summary>El largo de Python (puntos de código).</summary>
        private static int Largo(string s)
        {
            int n = 0;
            foreach (char c in s)
            {
                if (!char.IsLowSurrogate(c)) n++;
            }
            return n;
        }

        public static string TextoLleva(ProductoAsesor p)
        {
            IEnumerable<string> activos = TextoPython.Elementos(TextoPython.Get(p?.Resumen, "activos")).Select(TextoPython.Str);
            return Plano((p?.Nombre ?? string.Empty) + ". " + (p?.Texto ?? string.Empty) + ". " + string.Join(", ", activos));
        }

        public static string TextoConfirma(ProductoAsesor p) => Plano((p?.Nombre ?? string.Empty) + ". " + (p?.Texto ?? string.Empty));

        /// <summary>
        /// Las familias de ingredientes (texto FAMILIAS_INGREDIENTES: un objeto JSON «ingrediente» → [los de su familia]); lanza
        /// <see cref="ArgumentException"/> si no lo es.
        /// </summary>
        public static IReadOnlyDictionary<string, List<string>> Familias(string json) => FAMILIAS.GetOrAdd(json ?? string.Empty, j =>
        {
            Dictionary<string, List<string>> d = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(j))
            {
                return d;
            }
            JObject o;
            try
            {
                o = TextoPython.Leer(j) as JObject;
            }
            catch (Exception ex)
            {
                throw new ArgumentException("Las familias de ingredientes no son JSON: " + ex.Message, ex);
            }
            if (o == null)
            {
                throw new ArgumentException("Las familias de ingredientes tienen que ser un objeto JSON.");
            }
            foreach (JProperty x in o.Properties())
            {
                if (!(x.Value is JArray a) || a.Any(e => e.Type != JTokenType.String))
                {
                    throw new ArgumentException($"La familia de «{x.Name}» tiene que ser una lista de textos.");
                }
                d[x.Name] = a.Select(e => e.Value<string>()).ToList();
            }
            return d;
        });

        /// <summary><c>familia()</c>: los ingredientes que hay que evitar con x (él solo si no tiene familia).</summary>
        public static List<string> Familia(string x, IReadOnlyDictionary<string, List<string>> familias)
        {
            string plano = Plano(x).Trim();
            if (familias != null && (familias.TryGetValue(Raiz(plano), out List<string> f) || familias.TryGetValue(plano, out f)))
            {
                return f;
            }
            return new List<string> { x };
        }

        /// <summary><c>lleva()</c>: si la ficha (ya «plana», <see cref="TextoLleva"/>) dice que lleva x; no cuenta «sin x», «libre de x», «no contiene x»…</summary>
        public static bool Lleva(string textoPlano, string x)
        {
            string y = Raiz(Plano(x).Trim());
            string t = textoPlano ?? string.Empty;
            if (Largo(y) < LARGO_MINIMO_INGREDIENTE || t.IndexOf(y, StringComparison.Ordinal) < 0)
            {
                return false;
            }
            foreach (Match m in Expresion(@"\b" + Regex.Escape(y)).Matches(t))
            {
                int desde = Math.Max(0, m.Index - MIRADO_ANTES);
                string[] trozos = CORTE_ANTES.Split(t.Substring(desde, m.Index - desde));
                if (!NEGACION_RE.IsMatch(trozos[trozos.Length - 1]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary><c>confirma()</c>: si la ficha (<see cref="TextoConfirma"/>) dice expresamente que NO lleva x.</summary>
        public static bool Confirma(string textoPlano, string x)
        {
            string y = Raiz(Plano(x).Trim());
            return Expresion(NEGACION + @"[^.;:\n]{0,60}\b" + Regex.Escape(y)).IsMatch(textoPlano ?? string.Empty);
        }

        /// <summary>
        /// <c>sin_frases()</c>: quita el trozo de frase (entre comas) que dice lo que no se puede decir; si de la frase queda muy poco, la
        /// frase entera; y si no queda nada, un porqué neutro.
        /// </summary>
        public static string SinFrases(string t, Regex patron)
        {
            List<string> salida = new List<string>();
            foreach (string trozo in FRASES.Split(t ?? string.Empty))
            {
                string fr = trozo;
                if (patron.IsMatch(Plano(fr)))
                {
                    IEnumerable<string> quedan = COMAS.Split(fr.TrimEnd('.', ';')).Where(x => !patron.IsMatch(Plano(x)));
                    fr = string.Join(", ", quedan).Trim();
                    if (Largo(fr) < LARGO_MINIMO_FRASE)
                    {
                        continue;
                    }
                    fr = fr.TrimEnd(' ', ',') + ".";
                }
                if (fr.Length == 0)
                {
                    continue;
                }
                int primero = char.IsHighSurrogate(fr[0]) && fr.Length > 1 ? 2 : 1;
                salida.Add(fr.Substring(0, primero).ToUpperInvariant() + fr.Substring(primero));
            }
            string r = string.Join(" ", salida);
            return r.Length > 0 ? r : POR_QUE_NEUTRO;
        }

        /// <summary>La expresión de lo que afirma que no lleva lo que falta por confirmar.</summary>
        public static Regex PatronFalta(IEnumerable<string> falta) =>
            Expresion(@"\b(sin|no contiene|no lleva|libre de)\b[^.]*\b(" + string.Join("|", falta.Select(x => Regex.Escape(Raiz(Plano(x))))) + ")");

        public static string SinFrasesSalud(string t) => SinFrases(t, SALUD_RE);

        /// <summary>Lo que no quiere que lleve, como lo dice ENTENDER («sin»): los que no son vacíos.</summary>
        public static List<string> Sin(JObject entendido) =>
            TextoPython.Elementos(TextoPython.Get(entendido, "sin")).Where(TextoPython.Verdad).Select(TextoPython.Str).ToList();

        /// <summary>
        /// Antes de buscar: qué productos siguen y, si pide un producto para un aparato que ya tiene, el uso pasa a cabina (cambia
        /// <paramref name="entendido"/>, como el prototipo, y así sale en el mensaje de ELEGIR).
        /// </summary>
        public static FiltroAsesor Preparar(CatalogoAsesor catalogo, JObject entendido, IReadOnlyDictionary<string, List<string>> familias)
        {
            FiltroAsesor f = new FiltroAsesor
            {
                Sin = Sin(entendido),
                BuscaProducto = TextoPython.Cadena(TextoPython.Get(entendido, "busca")) == BUSCA_PRODUCTO
            };
            if (f.BuscaProducto && TextoPython.Verdad(TextoPython.Get(entendido, "con_aparato")) && entendido != null)
            {
                entendido["uso"] = USO_CABINA;
            }
            List<string> evitar = f.Sin.SelectMany(x => Familia(x, familias)).ToList();
            if (!f.BuscaProducto && evitar.Count == 0)
            {
                return f;
            }
            int n = catalogo.Productos.Count;
            bool[] dentro = new bool[n];
            for (int i = 0; i < n; i++)
            {
                dentro[i] = !(f.BuscaProducto && catalogo.Productos[i].Grupo == GRUPO_APARATOS)
                    && !evitar.Any(y => Lleva(catalogo.PlanosLleva[i], y));
            }
            f.Quitados = dentro.Count(d => !d);
            f.Dentro = f.Quitados == 0 ? null : dentro;
            return f;
        }

        /// <summary>El mensaje de ELEGIR con la nota de «sin X» al final (si la pide).</summary>
        public static string MensajeElegir(string mensaje, FiltroAsesor filtro, string textoNota)
        {
            if (filtro == null || filtro.Sin.Count == 0 || string.IsNullOrEmpty(textoNota))
            {
                return mensaje;
            }
            return mensaje + "\n\n" + textoNota.Replace(TextosAsesor.MARCADOR_NOTA_SIN, string.Join(", ", filtro.Sin));
        }

        /// <summary>Después de elegir (y de <see cref="ReglaRespuestaAsesor.Final"/>): lo de «sin X» que la ficha no confirma y la salud.</summary>
        public static void Aplicar(RespuestaAsesor r, JObject entendido, FiltroAsesor filtro, CatalogoAsesor catalogo)
        {
            List<string> sin = filtro?.Sin ?? new List<string>();
            Dictionary<string, int> porRef = null;
            if (sin.Count > 0)
            {
                porRef = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < catalogo.Productos.Count; i++)
                {
                    if (!porRef.ContainsKey(catalogo.Productos[i].Producto)) porRef[catalogo.Productos[i].Producto] = i;
                }
            }
            bool salud = TextoPython.Verdad(TextoPython.Get(entendido, "cuidado"));
            string Cambiar(string producto, string porQue)
            {
                if (porRef != null && producto != null && porRef.TryGetValue(producto, out int i))
                {
                    List<string> falta = sin.Where(x => !Confirma(catalogo.PlanosConfirma[i], x)).ToList();
                    if (falta.Count > 0)
                    {
                        porQue = SinFrases(porQue, PatronFalta(falta)).Trim() + string.Format(AVISO_SIN_CONFIRMAR, string.Join(" ni ", falta));
                    }
                }
                return porQue;
            }
            foreach (OpcionAsesor o in r.Opciones) o.PorQue = Cambiar(o.Producto, o.PorQue);
            foreach (SegunRespuestaAsesor x in r.SegunRespuesta) x.PorQue = Cambiar(x.Producto, x.PorQue);
            if (salud)
            {
                foreach (OpcionAsesor o in r.Opciones) o.PorQue = SinFrasesSalud(o.PorQue);
                foreach (SegunRespuestaAsesor x in r.SegunRespuesta) x.PorQue = SinFrasesSalud(x.PorQue);
            }
        }
    }
}
