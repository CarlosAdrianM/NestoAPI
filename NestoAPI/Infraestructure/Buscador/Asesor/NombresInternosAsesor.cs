using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// Los nombres de los bloques del mensaje que se le manda al modelo («LO QUE SABEMOS», «AVISOS», «FICHAS»…) no son para quien pregunta. El
    /// modelo a veces los cita como fuente («en LO QUE SABEMOS se señala que se deben evitar aceites», 30/12/26): aquí se quita la cita y se deja lo
    /// que dice. Una negación nunca se pierde («los avisos no indican que…» → «no consta que…»). Pura, sin tocar los textos del modelo.
    /// Aparte de <see cref="ReglaRespuestaAsesor.Limpiar"/>, que es la del prototipo.
    /// </summary>
    public static class ReglaNombresInternosAsesor
    {
        private const RegexOptions OPCIONES = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        private const string CALIFICATIVO = @"(?:\s+(?:de\s+(?:la\s+)?que\s+(?:dispongo|disponemos)|que\s+tenemos|disponibles?|proporcionad[oa]s?|facilitad[oa]s?|suministrad[oa]s?|aportad[oa]s?))";

        /// <summary>El nombre inequívoco de un bloque (en mayúsculas) o algo «proporcionado»: solo puede ser lo que se le mandó al modelo.</summary>
        private const string FUENTE_SEGURA = @"(?:(?:la\s+sección|el\s+apartado|el\s+bloque)\s+(?:de\s+)?)?[«""']?(?:(?-i:LO\s+QUE\s+SABEMOS)|(?:los\s+)?(?-i:AVISOS)|(?:las\s+)?(?-i:FICHAS)"
            + @"|(?:los\s+avisos|las\s+fichas|la\s+información|los\s+datos|la\s+documentación)" + CALIFICATIVO + @")[»""']?";

        /// <summary>Además, dicho en minúsculas: solo se quita cuando la frase lo cita como fuente.</summary>
        private const string FUENTE = "(?:" + FUENTE_SEGURA + @"|lo\s+que\s+sabemos|(?:los|nuestros)\s+avisos|(?:las|nuestras)\s+fichas)";

        private const string VERBO = @"(?:señalan?|indican?|dicen?|mencionan?|recogen?|explican?|especifican?|advierten?|constan?|aparecen?|figuran?)";
        private const string PREPOSICION = @"(?:según|en|de\s+acuerdo\s+con|conforme\s+a|con|por)";

        private static readonly Regex ENTRE_PARENTESIS = new Regex(@"\s*[\(\[](?:según\s+|ver\s+)?" + FUENTE_SEGURA + @"(?:\s*(?:,|y|n\.?º)?\s*\d+)*[\)\]]", OPCIONES);
        private static readonly Regex NO_LO_DICE = new Regex(@"\b" + FUENTE + @"\s+no\s+" + VERBO + @"\s+que\s+", OPCIONES);
        private static readonly Regex LO_DICE = new Regex(@"(?<![\w«""'])(?:" + PREPOSICION + @"\s+)?" + FUENTE + @",?\s+(?:también\s+|además\s+)?(?:se\s+)?" + VERBO + @"\s+(?:también\s+|además\s+)?que\s+", OPCIONES);
        private static readonly Regex COMO_DICE = new Regex(@"(?<!\w)(?:tal\s+y\s+)?como\s+(?:se\s+)?" + VERBO + @"\s+(?:en\s+)?" + FUENTE + @"\s*,\s*", OPCIONES);
        private static readonly Regex INCISO = new Regex(@"\s*,\s*" + PREPOSICION + @"\s+" + FUENTE + @"\s*,", OPCIONES);
        private static readonly Regex SEGUN = new Regex(@"(?<!\w)" + PREPOSICION + @"\s+" + FUENTE + @"(?:\s*,\s*|\s+(?=(?:no|se|" + VERBO + @")\b))", OPCIONES);
        private static readonly Regex AL_FINAL = new Regex(@"(?<=\b" + VERBO + @"(?:\s+(?:nada|información))?)\s+en\s+" + FUENTE_SEGURA + @"(?=\s*[.;,!?]|\s*$)", OPCIONES);

        private static readonly Regex MARCA = new Regex("\u0001\\s*(\\p{L})?", RegexOptions.CultureInvariant);
        private static readonly Regex PRINCIPIO = new Regex(@"(?:^|[.!?\n]\s*)[¿¡«""\-•\s]*$", RegexOptions.CultureInvariant);

        /// <summary>El texto sin las citas a los bloques; si se quita el principio de una frase, lo que queda empieza en mayúscula.</summary>
        public static string Quitar(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return texto;
            }
            string s = ENTRE_PARENTESIS.Replace(texto, string.Empty);
            s = NO_LO_DICE.Replace(s, "\u0001no consta que ");
            s = LO_DICE.Replace(s, "\u0001");
            s = COMO_DICE.Replace(s, "\u0001");
            s = INCISO.Replace(s, string.Empty);
            s = SEGUN.Replace(s, "\u0001");
            s = AL_FINAL.Replace(s, string.Empty);
            // Lo que quede suelto: al menos, que no parezca una etiqueta
            s = Regex.Replace(s, @"\bLO\s+QUE\s+SABEMOS\b", "\u0001nuestra información");
            s = Regex.Replace(s, @"\b(?:AVISOS|FICHAS|PREGUNTA)\b", m => "\u0001" + m.Value.ToLowerInvariant());
            s = MARCA.Replace(s, m => PRINCIPIO.IsMatch(s.Substring(0, m.Index).Replace("\u0001", string.Empty)) ? m.Groups[1].Value.ToUpperInvariant() : m.Groups[1].Value);
            return s.Trim();
        }
    }
}
