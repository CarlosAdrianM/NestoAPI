using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Los tipos de pregunta: que le recomienden algo o una duda (cómo se usa, si es compatible, si es normal…).</summary>
    public static class TiposPreguntaAsesor
    {
        public const string RECOMENDAR = "recomendar";
        public const string DUDA = "duda";
        /// <summary>No es una pregunta sino un número o una referencia (<see cref="ReglaCodigoAsesor"/>): sin modelo y sin mensaje (30/12/26).</summary>
        public const string NO_ES_PREGUNTA = "noEsPregunta";

        /// <summary>Lo que dice CLASE: «duda» solo si lo dice tal cual; cualquier otra cosa, recomendar (lo de siempre).</summary>
        public static string De(JObject clase) => TextoPython.Cadena(TextoPython.Get(clase, "tipo")) == DUDA ? DUDA : RECOMENDAR;
    }

    /// <summary>Lo que se manda al modelo para contestar una duda y de dónde sale.</summary>
    public class ResultadoDudaAsesor
    {
        /// <summary>Índices de las fichas (productos) que se mandan: primero las que la pregunta nombra por su referencia.</summary>
        public List<int> Fichas { get; set; } = new List<int>();
        /// <summary>Índices de los criterios de LO QUE SABEMOS, en el orden en que se numeran (0, 1, 2…).</summary>
        public List<int> LoQueSabemos { get; set; } = new List<int>();
        /// <summary>Índices de los avisos que no estaban ya en LO QUE SABEMOS.</summary>
        public List<int> Avisos { get; set; } = new List<int>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// EL núcleo de la respuesta directa (puro), como <c>duda.contestar()</c> del prototipo: dos vectores (la pregunta y «producto + pregunta»),
    /// 8 fichas por parecido + léxico (0,2) detrás de las que se nombran por referencia, 22 criterios y hasta 6 avisos de entre los 250 más
    /// parecidos que no estén ya entre esos 22.
    /// </summary>
    public static class DudaAsesor
    {
        public const int FICHAS = 8;
        public const int LO_QUE_SABEMOS = 22;
        public const int AVISOS = 6;
        public const int AVISOS_MIRADOS = 250;
        public const int LARGO_FICHA = 1300;
        public const double PESO_LEXICO = .2;

        private static readonly Regex REFERENCIA = new Regex(@"\b\d{5}\b", RegexOptions.CultureInvariant);

        /// <summary>El producto que nombra la pregunta según CLASE, o vacío.</summary>
        public static string Producto(JObject clase)
        {
            JToken p = TextoPython.Get(clase, "producto");
            return TextoPython.Verdad(p) ? TextoPython.Str(p) : string.Empty;
        }

        /// <summary>Los dos textos de los que se sacan los vectores de una duda.</summary>
        public static string[] TextosVectores(string pregunta, JObject clase) => new[] { pregunta ?? string.Empty, Producto(clase) + " " + (pregunta ?? string.Empty) };

        public static ResultadoDudaAsesor Preparar(CatalogoAsesor catalogo, string pregunta, JObject clase, float[] vectorPregunta, float[] vectorProducto)
        {
            if (catalogo == null) throw new ArgumentNullException(nameof(catalogo));
            if (vectorPregunta == null || vectorProducto == null) throw new ArgumentNullException(nameof(vectorPregunta));
            string q = pregunta ?? string.Empty;
            IReadOnlyList<ProductoAsesor> P = catalogo.Productos;

            double[] lexico = catalogo.Lexico.Puntuar(q + " " + Producto(clase));
            double[] sp = new double[P.Count];
            for (int i = 0; i < sp.Length; i++)
            {
                float a = BuscadorAsesor.Escalar(catalogo.VectoresProductos[i], vectorPregunta);
                float b = BuscadorAsesor.Escalar(catalogo.VectoresProductos[i], vectorProducto);
                sp[i] = (float)((float)(a + b) / 2f) + PESO_LEXICO * lexico[i];
            }
            HashSet<string> refs = new HashSet<string>(REFERENCIA.Matches(q).Cast<Match>().Select(m => m.Value), StringComparer.Ordinal);
            List<int> fichas = Enumerable.Range(0, P.Count).Where(i => refs.Contains(P[i].Producto)).ToList();
            List<int> ya = new List<int>(fichas);
            fichas.AddRange(Enumerable.Range(0, P.Count).OrderByDescending(i => sp[i]).Take(FICHAS).Where(i => !ya.Contains(i)));

            float[] sc = new float[catalogo.Criterios.Count];
            for (int i = 0; i < sc.Length; i++)
            {
                float a = BuscadorAsesor.Escalar(catalogo.VectoresCriterios[i], vectorPregunta);
                float b = BuscadorAsesor.Escalar(catalogo.VectoresCriterios[i], vectorProducto);
                sc[i] = (float)(a + b) / 2f;
            }
            List<int> orden = Enumerable.Range(0, sc.Length).OrderByDescending(i => sc[i]).Take(AVISOS_MIRADOS).ToList();
            List<int> sabemos = orden.Take(LO_QUE_SABEMOS).ToList();
            List<int> avisos = orden.Where(i => catalogo.Criterios[i].EsAviso && !sabemos.Contains(i)).Take(AVISOS).ToList();

            string mensaje = "PREGUNTA: " + q + "\n\nAVISOS:\n"
                + string.Join("\n", avisos.Select(i => "- " + BuscadorAsesor.TextoCriterio(catalogo.Criterios[i].Datos)))
                + "\n\nLO QUE SABEMOS:\n"
                + string.Join("\n", sabemos.Select((i, n) => n + ". " + BuscadorAsesor.TextoCriterio(catalogo.Criterios[i].Datos)))
                + "\n\nFICHAS:\n"
                + string.Join("\n", fichas.Select(i => ("[" + P[i].Producto + "] " + P[i].Nombre + " (" + P[i].Familia + "): " + TextoPython.Cortar(P[i].Texto, LARGO_FICHA)).Replace("\n", " ")));

            return new ResultadoDudaAsesor { Fichas = fichas, LoQueSabemos = sabemos, Avisos = avisos, Mensaje = mensaje };
        }
    }

    public class NombradoAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
    }

    /// <summary>La respuesta a una duda ya pasada por las reglas.</summary>
    public class RespuestaDudaAsesor
    {
        /// <summary>«si», «parte» o «no» (lo que dijo el modelo; si el juez la corrigió, «parte» o «no»).</summary>
        public string Sabe { get; set; }
        public string Respuesta { get; set; }
        /// <summary>Índices (en el catálogo) de los criterios en los que dice apoyarse.</summary>
        public List<int> Criterios { get; set; } = new List<int>();
        /// <summary>Los productos que nombra, en el orden del catálogo.</summary>
        public List<NombradoAsesor> Nombrados { get; set; } = new List<NombradoAsesor>();
        /// <summary>La primera respuesta, si el juez la corrigió (solo para el detalle).</summary>
        public string Corregida { get; set; }
        public string Cita { get; set; }
        public JObject Juez { get; set; }
    }

    /// <summary>
    /// LAS REGLAS de la respuesta directa (puras): cuándo actúa el juez (solo si el modelo dice que sabe «si» y la pregunta es de «¿se
    /// puede?»), el mensaje del juez y el del repaso, la corrección («no» si lo dice, si no «parte»), sin promesas de seguridad, y los
    /// criterios y productos en los que se apoya.
    /// </summary>
    public static class ReglaDudaAsesor
    {
        public const int TOKENS_CLASE = 80;
        public const int TOKENS_DUDA = 700;
        public const int TOKENS_JUEZ = 80;

        private static readonly Regex SOLO_CIFRAS = new Regex("^[0-9]+$", RegexOptions.CultureInvariant);

        public static bool HayQueJuzgar(JObject duda, JObject clase) =>
            TextoPython.Cadena(TextoPython.Get(duda, "sabe")) == "si" && TextoPython.Verdad(TextoPython.Get(clase, "se_puede"));

        public static string MensajeJuez(string pregunta, JObject duda) =>
            "PREGUNTA: " + (pregunta ?? string.Empty) + "\nFRASE: " + TextoPython.Str(TextoPython.Get(duda, "cita"));

        /// <summary>¿El juez dice que la frase NO responde a lo que se pregunta?</summary>
        public static bool HayQueCorregir(JObject juez) => !TextoPython.Verdad(TextoPython.Get(juez, "la_frase_lo_dice"));

        /// <summary>El mensaje de la duda con el repaso detrás (el texto DUDA_REPASO, con lo que se pregunta en lugar de «{0}»).</summary>
        public static string MensajeRepaso(string mensajeDuda, string textoRepaso, JObject juez) =>
            (mensajeDuda ?? string.Empty) + "\n\n" + (textoRepaso ?? string.Empty).Replace(TextosAsesor.MARCADOR_DUDA_REPASO, TextoPython.Str(TextoPython.Get(juez, "que_se_pregunta")));

        private static string Texto(JObject o, string clave)
        {
            JToken t = TextoPython.Get(o, clave);
            return TextoPython.EsNulo(t) ? null : TextoPython.Str(t);
        }

        /// <summary>
        /// La respuesta final. <paramref name="primera"/> es lo que contestó la duda; si el juez la corrigió, <paramref name="corregida"/> es
        /// la segunda (si no, null).
        /// </summary>
        public static RespuestaDudaAsesor Procesar(JObject primera, JObject juez, JObject corregida, CatalogoAsesor catalogo, ResultadoDudaAsesor duda)
        {
            JObject r = corregida ?? primera ?? new JObject();
            RespuestaDudaAsesor x = new RespuestaDudaAsesor
            {
                Sabe = Texto(r, "sabe"),
                Cita = Texto(r, "cita"),
                Juez = juez
            };
            if (corregida != null)
            {
                x.Sabe = Texto(corregida, "sabe") == "no" ? "no" : "parte";
                x.Corregida = Texto(primera, "respuesta");
                x.Cita = Texto(primera, "cita");
            }
            JToken respuesta = TextoPython.Get(r, "respuesta");
            x.Respuesta = ReglaNombresInternosAsesor.Quitar(ReglaRespuestaAsesor.Limpiar(TextoPython.Verdad(respuesta) ? TextoPython.Str(respuesta) : string.Empty));

            foreach (JToken a in TextoPython.Elementos(TextoPython.Get(r, "se_apoya_en")))
            {
                string s = TextoPython.Str(a);
                if (SOLO_CIFRAS.IsMatch(s) && int.TryParse(s, out int n) && n < duda.LoQueSabemos.Count)
                {
                    x.Criterios.Add(duda.LoQueSabemos[n]);
                }
            }
            JToken refs = TextoPython.Get(r, "refs");
            foreach (ProductoAsesor p in catalogo.Productos)
            {
                if (Contiene(refs, p.Producto))
                {
                    x.Nombrados.Add(new NombradoAsesor { Producto = p.Producto, Nombre = p.Nombre });
                }
            }
            return x;
        }

        /// <summary><c>valor in refs</c> de Python: en una lista, un elemento igual (una cadena); en una cadena, que esté dentro.</summary>
        private static bool Contiene(JToken refs, string valor)
        {
            if (!TextoPython.Verdad(refs))
            {
                return false;
            }
            if (refs.Type == JTokenType.String)
            {
                return refs.Value<string>().Contains(valor);
            }
            if (refs is JArray a)
            {
                return a.Any(e => e.Type == JTokenType.String && e.Value<string>() == valor);
            }
            return false;
        }
    }
}
