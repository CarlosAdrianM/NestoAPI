using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    public class OpcionAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string PorQue { get; set; }
    }

    public class SegunRespuestaAsesor
    {
        public string Si { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string PorQue { get; set; }
    }

    /// <summary>La respuesta ya pasada por las reglas (sin disponible: eso lo pone la orquestación).</summary>
    public class RespuestaAsesor
    {
        public string PreguntaClave { get; set; }
        public List<SegunRespuestaAsesor> SegunRespuesta { get; set; } = new List<SegunRespuestaAsesor>();
        public List<OpcionAsesor> Opciones { get; set; } = new List<OpcionAsesor>();
        public string Aviso { get; set; }
        /// <summary>La pregunta clave que quitó el repaso (solo para el detalle).</summary>
        public string PreguntaDescartada { get; set; }
        /// <summary>Las respuestas posibles distintas (en minúsculas), para el repaso.</summary>
        public List<string> RespuestasPosibles { get; set; } = new List<string>();
        /// <summary>Corte por programa: fuera de tema o embarazo/lactancia (no se ha buscado nada).</summary>
        public string Corte { get; set; }
    }

    /// <summary>
    /// LAS REGLAS posteriores a lo que contesta el modelo (puras), como el prototipo: solo referencias de los candidatos, sin el mismo
    /// producto repetido, como mucho 3, nota de las familias que solo se venden en la zona, pregunta clave solo si cambia el producto y con
    /// tope por charla, avisos (solo si la persona mencionó algo de salud), visita a tienda para aparatos de gama media o alta, y los cortes
    /// por embarazo/lactancia y por pregunta fuera de tema. El corte por embarazo lo hace el programa, lo diga o no el modelo.
    /// </summary>
    public static class ReglaRespuestaAsesor
    {
        public const int MAXIMO_OPCIONES = 3;
        public const int MAXIMO_PREGUNTAS_POR_CHARLA = 4;
        public const string MARCA_ASESORA = "Asesora: ";
        public const string MARCA_PERSONA = "Persona: ";
        public const double PVP_VISITA_TIENDA = 800;

        public const string CORTE_FUERA = "Fuera";
        public const string CORTE_EMBARAZO = "Embarazo";
        public const string AVISO_FUERA = "La pregunta no parece de estética ni de peluquería.";
        public const string AVISO_EMBARAZO = "En embarazo o lactancia no le recomiendo ningún producto por aquí: consúltelo con su médico y con una de nuestras profesoras.";
        public const string AVISO_VISITA_TIENDA = "Antes de decidirse, venga a verlo y probarlo a una de nuestras tiendas: le enseñamos cada equipo.";
        public const string NOTA_SOLO_ZONA = " (A profesionales, solo en Madrid, Toledo y Guadalajara.)";
        /// <summary>Familias que solo se venden a profesionales de la zona (por el principio del nombre de la familia).</summary>
        public static readonly IReadOnlyList<string> FAMILIAS_SOLO_ZONA = new[] { "ODA", "LevelLash" };

        private static readonly Regex EMBARAZO = new Regex("embaraz|lactan|dando el pecho|doy el pecho|amamant", RegexOptions.CultureInvariant);
        private static readonly Regex YA_NO = new Regex("ya no (doy|da|estoy)|después del embarazo", RegexOptions.CultureInvariant);

        /// <summary>¿Habla de embarazo o lactancia (y no de que ya pasó)? Mira lo que dice la persona y lo que el modelo puso en «cuidado».</summary>
        public static bool EsEmbarazo(string conversacion, string cuidado = null)
        {
            string q = (conversacion ?? string.Empty).ToLowerInvariant();
            return EMBARAZO.IsMatch(((cuidado ?? string.Empty) + " " + (conversacion ?? string.Empty)).ToLowerInvariant()) && !YA_NO.IsMatch(q);
        }

        public static RespuestaAsesor CorteEmbarazo() => new RespuestaAsesor { Aviso = AVISO_EMBARAZO, Corte = CORTE_EMBARAZO };

        /// <summary>Los cortes tras entender la pregunta: fuera de tema (lo dice el modelo) y embarazo/lactancia. Null si se sigue.</summary>
        public static RespuestaAsesor Corte(JObject entendido, string conversacion)
        {
            if (TextoPython.Verdad(TextoPython.Get(entendido, "fuera")))
            {
                return new RespuestaAsesor { Aviso = AVISO_FUERA, Corte = CORTE_FUERA };
            }
            JToken cuidado = TextoPython.Get(entendido, "cuidado");
            if (EsEmbarazo(conversacion, TextoPython.Verdad(cuidado) ? TextoPython.Str(cuidado) : string.Empty))
            {
                return CorteEmbarazo();
            }
            return null;
        }

        /// <summary>¿Cuántas preguntas ha hecho ya la asesora en esta charla?</summary>
        public static int PreguntasHechas(string conversacion)
        {
            string q = conversacion ?? string.Empty;
            int n = 0;
            int i = 0;
            while ((i = q.IndexOf(MARCA_ASESORA, i, StringComparison.Ordinal)) >= 0)
            {
                n++;
                i += MARCA_ASESORA.Length;
            }
            return n;
        }

        private static string Referencia(JToken o)
        {
            JToken r = TextoPython.Get(o, "ref");
            if (r == null) return null;
            if (r.Type == JTokenType.String) return r.Value<string>();
            if (r.Type == JTokenType.Integer) return TextoPython.Str(r);
            return null;
        }

        private static string Texto(JToken o, string clave)
        {
            JToken v = TextoPython.Get(o, clave);
            return v == null ? null : TextoPython.Str(v);
        }

        /// <summary>
        /// Lo que contestó el modelo al elegir (ya sin «null»), filtrado por los candidatos. Deja la pregunta clave pendiente del repaso
        /// (si sigue en pie, <see cref="RespuestaAsesor.RespuestasPosibles"/> trae las respuestas para el repaso).
        /// </summary>
        public static RespuestaAsesor Procesar(JObject elegir, IReadOnlyList<ProductoAsesor> candidatos, string conversacion)
        {
            Dictionary<string, ProductoAsesor> refs = new Dictionary<string, ProductoAsesor>(StringComparer.Ordinal);
            foreach (ProductoAsesor p in candidatos ?? new List<ProductoAsesor>())
            {
                refs[p.Producto] = p;
            }

            List<OpcionAsesor> opciones = TextoPython.Elementos(TextoPython.Get(elegir, "opciones"))
                .Where(o => o is JObject && Referencia(o) != null && refs.ContainsKey(Referencia(o)))
                .Select(o =>
                {
                    ProductoAsesor p = refs[Referencia(o)];
                    return new OpcionAsesor { Producto = p.Producto, Nombre = p.Nombre, Familia = p.Familia, PorQue = Texto(o, "por_que") ?? string.Empty };
                })
                .ToList();

            // El mismo producto en otro tamaño o tono: misma familia y mismas tres primeras palabras del nombre
            HashSet<string> vistos = new HashSet<string>(StringComparer.Ordinal);
            List<OpcionAsesor> unicas = new List<OpcionAsesor>();
            foreach (OpcionAsesor o in opciones)
            {
                string clave = (o.Familia ?? string.Empty) + "\u0001" + string.Join(" ", TextoPython.Palabras(o.Nombre).Take(3));
                if (vistos.Add(clave))
                {
                    unicas.Add(o);
                }
            }
            RespuestaAsesor r = new RespuestaAsesor
            {
                Opciones = unicas.Take(MAXIMO_OPCIONES).ToList(),
                Aviso = TextoPython.Verdad(TextoPython.Get(elegir, "aviso")) ? TextoPython.Str(TextoPython.Get(elegir, "aviso")) : null
            };
            JToken pregunta = TextoPython.Get(elegir, "pregunta_clave");
            r.PreguntaClave = TextoPython.Verdad(pregunta) ? TextoPython.Str(pregunta) : null;
            if (r.PreguntaClave != null)
            {
                r.SegunRespuesta = TextoPython.Elementos(TextoPython.Get(elegir, "segun_respuesta"))
                    .Where(x => x is JObject && Referencia(x) != null && refs.ContainsKey(Referencia(x)) && !EsNumero(SiDe(x)))
                    .Select(x => new SegunRespuestaAsesor
                    {
                        Si = Texto(x, "si"),
                        Producto = refs[Referencia(x)].Producto,
                        Nombre = refs[Referencia(x)].Nombre,
                        PorQue = Texto(x, "por_que") ?? string.Empty
                    })
                    .ToList();
            }

            foreach (OpcionAsesor o in r.Opciones)
            {
                if (EsSoloZona(o.Familia, refs[o.Producto].Texto))
                {
                    o.PorQue += NOTA_SOLO_ZONA;
                }
            }

            // La pregunta, solo si la respuesta cambia lo recomendado, y con un tope por charla
            if (r.SegunRespuesta.Select(x => x.Producto).Distinct().Count() < 2 || PreguntasHechas(conversacion) >= MAXIMO_PREGUNTAS_POR_CHARLA)
            {
                QuitarPregunta(r);
            }
            Dictionary<string, SegunRespuestaAsesor> distintas = new Dictionary<string, SegunRespuestaAsesor>(StringComparer.Ordinal);
            List<string> orden = new List<string>();
            foreach (SegunRespuestaAsesor x in r.SegunRespuesta)
            {
                string k = SiDe(x.Si).ToLowerInvariant();
                if (!distintas.ContainsKey(k))
                {
                    distintas[k] = x;
                    orden.Add(k);
                }
            }
            r.SegunRespuesta = orden.Select(k => distintas[k]).ToList();
            r.RespuestasPosibles = orden;
            if (r.PreguntaClave != null && distintas.Count < 2)
            {
                QuitarPregunta(r);
            }
            return r;
        }

        private static string SiDe(JToken x) => SiDe(Texto(x, "si"));

        private static string SiDe(string si) => (si ?? string.Empty).Trim();

        private static bool EsNumero(string s) => s.Length > 0 && s.All(char.IsDigit);

        public static bool EsSoloZona(string familia, string texto) =>
            FAMILIAS_SOLO_ZONA.Any(f => (familia ?? string.Empty).StartsWith(f, StringComparison.Ordinal))
            || (texto ?? string.Empty).Replace("ó", "o").Contains("solo se podr");

        private static void QuitarPregunta(RespuestaAsesor r)
        {
            r.PreguntaClave = null;
            r.SegunRespuesta = new List<SegunRespuestaAsesor>();
            r.RespuestasPosibles = new List<string>();
        }

        /// <summary>El mensaje para el repaso de la pregunta clave.</summary>
        public static string MensajeRepaso(string conversacion, RespuestaAsesor r) =>
            "CONVERSACIÓN:\n" + conversacion + "\n\nPREGUNTA NUEVA: " + r.PreguntaClave + "\nRESPUESTAS POSIBLES: " + string.Join(" / ", r.RespuestasPosibles);

        /// <summary>Lo que dice el repaso: si no hay que hacerla, la pregunta se descarta.</summary>
        public static void AplicarRepaso(RespuestaAsesor r, JObject repaso)
        {
            if (r.PreguntaClave == null)
            {
                return;
            }
            if (!TextoPython.Verdad(TextoPython.Get(repaso, "hacerla")))
            {
                r.PreguntaDescartada = r.PreguntaClave;
                QuitarPregunta(r);
            }
        }

        /// <summary>
        /// Los avisos finales: el del modelo solo si la persona mencionó algo de salud («cuidado»); y, si sale un aparato de gama media o
        /// alta, que venga a verlo a una tienda.
        /// </summary>
        public static void Avisos(RespuestaAsesor r, JObject entendido, IReadOnlyList<ProductoAsesor> candidatos)
        {
            if (!TextoPython.Verdad(TextoPython.Get(entendido, "cuidado")))
            {
                r.Aviso = null;
            }
            Dictionary<string, ProductoAsesor> refs = (candidatos ?? new List<ProductoAsesor>()).GroupBy(p => p.Producto).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            if (r.Opciones.Any(o => refs.TryGetValue(o.Producto, out ProductoAsesor p) && p.EsAparato && p.Pvp >= PVP_VISITA_TIENDA))
            {
                r.Aviso = ((r.Aviso ?? string.Empty) + " " + AVISO_VISITA_TIENDA).Trim();
            }
        }
    }
}
