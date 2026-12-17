using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// El asesor del buscador se portó de un prototipo en Python y tiene que mandar al modelo EXACTAMENTE el mismo texto: aquí están los
    /// detalles de Python que cambian el resultado (str() de None, json.dumps con ensure_ascii=False, cortes por punto de código, la
    /// «verdad» de un valor y el tokenizador del léxico). Todo puro.
    /// </summary>
    public static class TextoPython
    {
        private static readonly JsonSerializerSettings LECTURA = new JsonSerializerSettings
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Double
        };

        /// <summary>Lee JSON sin convertir fechas ni tocar nada (las cadenas que parecen fechas se quedan como cadenas).</summary>
        public static JToken Leer(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            using (JsonTextReader lector = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double })
            {
                JToken token = JToken.Load(lector);
                // Nada detrás del JSON
                while (lector.Read())
                {
                    if (lector.TokenType != JsonToken.Comment)
                    {
                        throw new JsonReaderException("Hay texto después del JSON.");
                    }
                }
                return token;
            }
        }

        public static JsonSerializerSettings Lectura => LECTURA;

        /// <summary>JSON compacto para guardar en la BD (la comparación de «igual» se hace con <see cref="JToken.DeepEquals(JToken, JToken)"/>).</summary>
        public static string Guardar(JToken token) => token == null || token.Type == JTokenType.Null ? null : token.ToString(Formatting.None);

        public static bool EsNulo(JToken t) => t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined
            || (t is JValue v && v.Value == null);

        /// <summary>La «verdad» de Python: None, "", 0, False, [] y {} son falsos.</summary>
        public static bool Verdad(JToken t)
        {
            if (EsNulo(t))
            {
                return false;
            }
            switch (t.Type)
            {
                case JTokenType.Boolean: return t.Value<bool>();
                case JTokenType.Integer: return t.Value<long>() != 0;
                case JTokenType.Float: return t.Value<double>() != 0;
                case JTokenType.String: return t.Value<string>().Length > 0;
                case JTokenType.Array: return ((JArray)t).Count > 0;
                case JTokenType.Object: return ((JObject)t).Count > 0;
                default: return true;
            }
        }

        /// <summary><c>x.get(clave)</c> de un dict de Python: null si no es un objeto o no está.</summary>
        public static JToken Get(JToken objeto, string clave)
        {
            if (!(objeto is JObject o))
            {
                return null;
            }
            JToken v = o[clave];
            return EsNulo(v) ? null : v;
        }

        /// <summary><c>x.get(clave) or otro</c>.</summary>
        public static JToken GetO(JToken objeto, string clave, JToken otro) => Verdad(Get(objeto, clave)) ? Get(objeto, clave) : otro;

        /// <summary>El valor como cadena si es una cadena; null si no.</summary>
        public static string Cadena(JToken t) => t != null && t.Type == JTokenType.String ? t.Value<string>() : null;

        /// <summary>Los elementos de un iterable de Python (lista, o los caracteres de una cadena); vacío si es falso o no es iterable.</summary>
        public static List<JToken> Elementos(JToken t)
        {
            if (!Verdad(t))
            {
                return new List<JToken>();
            }
            if (t is JArray a)
            {
                return a.ToList();
            }
            if (t.Type == JTokenType.String)
            {
                return PuntosDeCodigo(t.Value<string>()).Select(c => (JToken)new JValue(c)).ToList();
            }
            if (t is JObject o)
            {
                return o.Properties().Select(p => (JToken)new JValue(p.Name)).ToList();
            }
            return new List<JToken>();
        }

        /// <summary><c>str(x)</c> de Python: None → «None», True → «True», listas y dicts con su repr.</summary>
        public static string Str(JToken t)
        {
            if (EsNulo(t))
            {
                return "None";
            }
            switch (t.Type)
            {
                case JTokenType.String: return t.Value<string>();
                default: return Repr(t);
            }
        }

        /// <summary><c>repr(x)</c> de Python (para lo que no es una cadena dentro de un str()).</summary>
        public static string Repr(JToken t)
        {
            if (EsNulo(t))
            {
                return "None";
            }
            switch (t.Type)
            {
                case JTokenType.Boolean: return t.Value<bool>() ? "True" : "False";
                case JTokenType.Integer: return Convert.ToString(((JValue)t).Value, CultureInfo.InvariantCulture);
                case JTokenType.Float: return Flotante(t.Value<double>());
                case JTokenType.String: return ReprCadena(t.Value<string>());
                case JTokenType.Array: return "[" + string.Join(", ", ((JArray)t).Select(Repr)) + "]";
                case JTokenType.Object: return "{" + string.Join(", ", ((JObject)t).Properties().Select(p => ReprCadena(p.Name) + ": " + Repr(p.Value))) + "}";
                default: return t.ToString();
            }
        }

        private static string ReprCadena(string s)
        {
            char comilla = s.Contains("'") && !s.Contains("\"") ? '"' : '\'';
            StringBuilder sb = new StringBuilder();
            sb.Append(comilla);
            foreach (char c in s)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == comilla) sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20 || c == 0x7f) sb.Append("\\x").Append(((int)c).ToString("x2"));
                else sb.Append(c);
            }
            sb.Append(comilla);
            return sb.ToString();
        }

        /// <summary><c>repr(float)</c> de Python: el más corto que vuelve al mismo número, siempre con «.0» si es entero.</summary>
        public static string Flotante(double d)
        {
            if (double.IsNaN(d)) return "NaN";
            if (double.IsPositiveInfinity(d)) return "Infinity";
            if (double.IsNegativeInfinity(d)) return "-Infinity";
            if (d == Math.Floor(d) && Math.Abs(d) < 1e16)
            {
                return d.ToString("0.0", CultureInfo.InvariantCulture);
            }
            string r = d.ToString("R", CultureInfo.InvariantCulture);
            int e = r.IndexOf('E');
            if (e < 0)
            {
                return r;
            }
            string mantisa = r.Substring(0, e);
            string exponente = r.Substring(e + 1);
            string signo = exponente.StartsWith("-") ? "-" : "+";
            exponente = exponente.TrimStart('+', '-').TrimStart('0');
            if (exponente.Length < 2) exponente = exponente.PadLeft(2, '0');
            return mantisa + "e" + signo + exponente;
        }

        /// <summary><c>json.dumps(x, ensure_ascii=False)</c> de Python: separadores «, » y «: », claves en su orden, sin escapar lo que no es ASCII.</summary>
        public static string Dumps(JToken t)
        {
            StringBuilder sb = new StringBuilder();
            Dumps(t, sb);
            return sb.ToString();
        }

        private static void Dumps(JToken t, StringBuilder sb)
        {
            if (EsNulo(t))
            {
                sb.Append("null");
                return;
            }
            switch (t.Type)
            {
                case JTokenType.Boolean: sb.Append(t.Value<bool>() ? "true" : "false"); break;
                case JTokenType.Integer: sb.Append(Convert.ToString(((JValue)t).Value, CultureInfo.InvariantCulture)); break;
                case JTokenType.Float: sb.Append(Flotante(t.Value<double>())); break;
                case JTokenType.String: CadenaJson(t.Value<string>(), sb); break;
                case JTokenType.Array:
                    sb.Append('[');
                    bool primero = true;
                    foreach (JToken x in (JArray)t)
                    {
                        if (!primero) sb.Append(", ");
                        Dumps(x, sb);
                        primero = false;
                    }
                    sb.Append(']');
                    break;
                case JTokenType.Object:
                    sb.Append('{');
                    bool primera = true;
                    foreach (JProperty p in ((JObject)t).Properties())
                    {
                        if (!primera) sb.Append(", ");
                        CadenaJson(p.Name, sb);
                        sb.Append(": ");
                        Dumps(p.Value, sb);
                        primera = false;
                    }
                    sb.Append('}');
                    break;
                default: CadenaJson(t.ToString(), sb); break;
            }
        }

        private static void CadenaJson(string s, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>
        /// El <c>sin_null</c> del prototipo sobre lo que contesta el modelo: las cadenas «null» y «» pasan a null, en todo el árbol. Devuelve
        /// una copia.
        /// </summary>
        public static JToken SinNull(JToken t)
        {
            if (t == null)
            {
                return null;
            }
            switch (t.Type)
            {
                case JTokenType.Object:
                    JObject o = new JObject();
                    foreach (JProperty p in ((JObject)t).Properties())
                    {
                        o.Add(p.Name, SinNull(p.Value) ?? JValue.CreateNull());
                    }
                    return o;
                case JTokenType.Array:
                    return new JArray(((JArray)t).Select(x => SinNull(x) ?? JValue.CreateNull()));
                case JTokenType.String:
                    string s = t.Value<string>();
                    return s == "null" || s == "" ? JValue.CreateNull() : t.DeepClone();
                default:
                    return t.DeepClone();
            }
        }

        /// <summary><c>s[:n]</c> de Python: corta por puntos de código (un emoji cuenta uno), no por caracteres UTF-16.</summary>
        public static string Cortar(string s, int n)
        {
            if (string.IsNullOrEmpty(s) || n <= 0)
            {
                return string.Empty;
            }
            if (s.Length <= n)
            {
                return s;
            }
            int puntos = 0;
            int i = 0;
            while (i < s.Length && puntos < n)
            {
                i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                puntos++;
            }
            return s.Substring(0, i);
        }

        private static IEnumerable<string> PuntosDeCodigo(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    yield return s.Substring(i, 2);
                    i++;
                }
                else
                {
                    yield return s[i].ToString();
                }
            }
        }

        /// <summary>Las palabras vacías del léxico (las del prototipo).</summary>
        public static readonly HashSet<string> VACIAS = new HashSet<string>(
            "que una uno los las del con para por como muy mas tengo clienta cliente tiene esta este casa cual recomiendo producto uso desde estoy lleva ella piel"
            .Split(' '), StringComparer.Ordinal);

        /// <summary>
        /// Las palabras del léxico, como <c>palabras()</c> del prototipo: minúsculas, NFD sin marcas (tildes fuera), trozos de [a-z0-9] de 3 o
        /// más, sin las vacías y sin el plural final («es» o «s»).
        /// </summary>
        public static List<string> Palabras(string texto)
        {
            List<string> palabras = new List<string>();
            if (string.IsNullOrEmpty(texto))
            {
                return palabras;
            }
            string t = texto.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            StringBuilder limpio = new StringBuilder(t.Length);
            foreach (char c in t)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    limpio.Append(c);
                }
            }
            string s = limpio.ToString();
            int i = 0;
            while (i < s.Length)
            {
                if (!EsAlfanumericoAscii(s[i]))
                {
                    i++;
                    continue;
                }
                int inicio = i;
                while (i < s.Length && EsAlfanumericoAscii(s[i]))
                {
                    i++;
                }
                if (i - inicio >= 3)
                {
                    string w = s.Substring(inicio, i - inicio);
                    if (!VACIAS.Contains(w))
                    {
                        palabras.Add(QuitarPlural(w));
                    }
                }
            }
            return palabras;
        }

        private static bool EsAlfanumericoAscii(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

        private static string QuitarPlural(string w)
        {
            if (w.EndsWith("es", StringComparison.Ordinal))
            {
                return w.Substring(0, w.Length - 2);
            }
            if (w.EndsWith("s", StringComparison.Ordinal))
            {
                return w.Substring(0, w.Length - 1);
            }
            return w;
        }
    }
}
