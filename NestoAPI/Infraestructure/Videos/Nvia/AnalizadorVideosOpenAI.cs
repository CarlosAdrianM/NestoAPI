using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    public class ProductoAnalizado
    {
        public string NombreProducto { get; set; }
        public string Referencia { get; set; }
        public string EnlaceTienda { get; set; }
        public string EnlaceVideo { get; set; }
        public string TiempoAparicion { get; set; }
    }

    public class AnalisisVideo
    {
        public bool EsUnProtocolo { get; set; }
        public string Protocolo { get; set; }
        public List<ProductoAnalizado> Productos { get; set; } = new List<ProductoAnalizado>();
    }

    public interface IAnalizadorVideos
    {
        Task<AnalisisVideo> Analizar(VideoYouTube video, string subtitulos);
    }

    /// <summary>
    /// Protocolo y productos de un vídeo con OpenAI. El prompt, los modelos y los límites son los de NVIA. No usa ServicioOpenAI
    /// porque ese devuelve null ante cualquier error, y aquí hay que distinguir «no cabe» o «modelo retirado» (se prueba el
    /// siguiente modelo) del resto (el vídeo no se guarda y se reintenta en la pasada siguiente).
    /// </summary>
    public class AnalizadorVideosOpenAI : IAnalizadorVideos
    {
        internal static readonly string[] MODELOS = { "gpt-4o", "gpt-4o-mini", "gpt-4.1-mini" };
        internal const string PROTOCOLO_ILEGIBLE = "Error en la creación del protocolo";
        private const string ENDPOINT = "https://api.openai.com/v1/chat/completions";
        private const double TEMPERATURA = 0.7;
        private const int MAXIMO_TOKENS = 3000;

        // OpenAI puede tardar con transcripciones largas.
        private static readonly HttpClient CLIENTE = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        private readonly Action<Exception> registrar;
        private readonly Func<string, string, Task<RespuestaOpenAI>> llamar;

        public AnalizadorVideosOpenAI(Action<Exception> registrar) : this(registrar, Llamar)
        {
        }

        /// <param name="registrar">Dónde se deja constancia de una respuesta ilegible.</param>
        /// <param name="llamar">(modelo, prompt) → respuesta HTTP.</param>
        internal AnalizadorVideosOpenAI(Action<Exception> registrar, Func<string, string, Task<RespuestaOpenAI>> llamar)
        {
            this.registrar = registrar;
            this.llamar = llamar;
        }

        internal class RespuestaOpenAI
        {
            public HttpStatusCode Estado { get; set; }
            public string Contenido { get; set; }
        }

        public async Task<AnalisisVideo> Analizar(VideoYouTube video, string subtitulos)
        {
            string prompt = CrearPrompt(video, subtitulos);
            for (int i = 0; ; i++)
            {
                RespuestaOpenAI respuesta = await llamar(MODELOS[i], prompt).ConfigureAwait(false);
                if (respuesta.Estado == HttpStatusCode.OK)
                {
                    return Interpretar(respuesta.Contenido, video);
                }
                if (i == MODELOS.Length - 1 || !HayQueProbarOtroModelo(respuesta))
                {
                    throw new HttpRequestException($"OpenAI ({MODELOS[i]}) ha respondido {(int)respuesta.Estado}: {respuesta.Contenido}");
                }
            }
        }

        /// <summary>No cabe en el límite por minuto o en el contexto del modelo, o OpenAI lo ha retirado.</summary>
        private static bool HayQueProbarOtroModelo(RespuestaOpenAI respuesta)
        {
            string texto = respuesta.Contenido ?? string.Empty;
            return ((int)respuesta.Estado == 429 && texto.Contains("TPM") && texto.Contains("Requested"))
                || (respuesta.Estado == HttpStatusCode.BadRequest && texto.Contains("context_length_exceeded"))
                || (respuesta.Estado == HttpStatusCode.NotFound && texto.Contains("model_not_found"));
        }

        private AnalisisVideo Interpretar(string respuesta, VideoYouTube video)
        {
            string contenido = (string)JObject.Parse(respuesta).SelectToken("choices[0].message.content") ?? string.Empty;
            int inicio = contenido.IndexOf('{');
            int fin = contenido.LastIndexOf('}');
            try
            {
                if (inicio < 0 || fin <= inicio)
                {
                    throw new JsonException("la respuesta no trae un JSON");
                }
                AnalisisVideo analisis = JsonConvert.DeserializeObject<AnalisisVideo>(contenido.Substring(inicio, fin - inicio + 1));
                analisis.Productos = analisis.Productos ?? new List<ProductoAnalizado>();
                _ = analisis.Productos.RemoveAll(p => p == null);
                return analisis;
            }
            catch (JsonException ex)
            {
                // Como en NVIA, el vídeo se guarda sin protocolo (no se repite el gasto cada día), pero ahora queda constancia.
                registrar(new Exception($"{ProcesadorVideosYouTube.ETIQUETA} OpenAI no ha devuelto un JSON válido para {video.VideoId} "
                    + $"«{video.Titulo}»: se guarda sin protocolo. Para rehacerlo, borrar el vídeo y esperar a la pasada siguiente. ({ex.Message})", ex));
                return new AnalisisVideo { EsUnProtocolo = false, Protocolo = PROTOCOLO_ILEGIBLE };
            }
        }

        private static async Task<RespuestaOpenAI> Llamar(string modelo, string prompt)
        {
            string clave = ConfigurationManager.AppSettings["OpenAIKey"];
            if (string.IsNullOrWhiteSpace(clave))
            {
                throw new InvalidOperationException("Falta la clave «OpenAIKey» en secretos.config.");
            }
            using (var peticion = new HttpRequestMessage(HttpMethod.Post, ENDPOINT))
            {
                peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", clave);
                peticion.Content = new StringContent(JsonConvert.SerializeObject(new
                {
                    model = modelo,
                    messages = new[]
                    {
                        new { role = "system", content = "Eres un asistente especializado en análisis de contenido de videos de estética para profesionales." },
                        new { role = "user", content = prompt }
                    },
                    temperature = TEMPERATURA,
                    max_tokens = MAXIMO_TOKENS
                }), Encoding.UTF8, "application/json");
                using (HttpResponseMessage respuesta = await CLIENTE.SendAsync(peticion).ConfigureAwait(false))
                {
                    return new RespuestaOpenAI
                    {
                        Estado = respuesta.StatusCode,
                        Contenido = await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        /// <summary>«0:01:30.500,0:01:33.000» → la marca ts con seconds="90s", que es lo que el prompt anuncia al modelo.</summary>
        internal static string MarcarTiempos(string subtitulos) =>
            Regex.Replace(subtitulos, @"(\d+):(\d{2}):(\d{2})\.\d+,\s*\d+:\d{2}:\d{2}\.\d+", m =>
                $"<ts seconds=\"{(int.Parse(m.Groups[1].Value) * 3600) + (int.Parse(m.Groups[2].Value) * 60) + int.Parse(m.Groups[3].Value)}s\"/>");

        internal static string CrearPrompt(VideoYouTube video, string subtitulos) => $@"
Eres un experto en estética profesional y creación de contenidos didácticos.

Observa que en la TRANSCRIPCIÓN, las marcas de tiempo ya han sido preprocesadas y vienen en el siguiente formato:
    <ts seconds=""{{seconds}}s""/>
donde {{seconds}} es el valor exacto en segundos obtenido previamente.

Tu tarea es generar dos secciones a partir de la información suministrada, usando dos fuentes distintas:

A) Protocolo Profesional de Tratamiento Estético
    (Utiliza **únicamente** la TRANSCRIPCIÓN y la URL VIDEO; ignora completamente la DESCRIPCIÓN para calcular tiempos).

    1. La TRANSCRIPCIÓN contiene texto intercalado con marcas de tiempo en el formato:
                <ts seconds=""{{seconds}}s""/>
        Cada una de estas marcas representa el inicio de un paso o segmento del tratamiento.
    2. Si el valor indicado en la marca (en segundos) es mayor o igual a la duración real del vídeo (por ejemplo, ≥ 4007 s), descarta esa marca y no generes enlace para ese paso.
    3. Genera un **Protocolo Profesional** en HTML que incluya títulos, subtítulos y listas. Cada paso del protocolo debe describir de forma detallada y enriquecida la metodología (diagnóstico, preparación, higiene, exfoliación, aplicación de productos, uso de tecnologías – mesoterapia virtual, radiofrecuencia, electrolifting, presoterapia, etc.– y finalización del tratamiento). Deberás incorporar en cada paso, cuando corresponda, un enlace al vídeo.
    4. Para cada paso donde resulte pertinente, añade un enlace al vídeo usando la URL VIDEO, concatenando al final la cadena:
                ""&t="" + (el valor en segundos extraído de la marca) + ""s""
        Ejemplo: si la marca es <ts seconds=""180s""/>, el enlace debe quedar como:
                ""https://www.youtube.com/watch?v=XXXX&t=180s""
    5. Asegúrate de que para cada paso se utilice únicamente una marca de la TRANSCRIPCIÓN y que se filtren aquellas marcas cuyo tiempo exceda la duración real del vídeo.
    6. No copies literalmente la TRANSCRIPCIÓN; genera un protocolo con explicaciones claras y detalladas de cada paso.

B) Productos
    (Para calcular los tiempos y enlaces en productos, utiliza **únicamente** la TRANSCRIPCIÓN; ignora la DESCRIPCIÓN para obtener datos numéricos de tiempo).

    1. Para cada producto, extrae de la TRANSCRIPCIÓN su tiempo de aparición utilizando el valor contenido en la marca <ts seconds=""{{seconds}}s""/> (sin necesidad de conversión adicional).
    2. Si el tiempo indicado es mayor o igual a la duración real del vídeo, descarta ese producto o no incluyas su enlace al vídeo.
    3. Genera para cada producto un objeto que contenga:
                - ""NombreProducto"": <nombre del producto>.
                - ""TiempoAparicion"": el tiempo en segundos exactamente igual al indicado en la TRANSCRIPCIÓN.
                - ""EnlaceVideo"": la URL VIDEO a la que se le añade ""&t="" seguido del número exacto de segundos (extraído de la marca) y la letra ""s"".
                - ""EnlaceTienda"": extraído **únicamente** de la DESCRIPCIÓN. Busca en la DESCRIPCIÓN el enlace a la tienda online asociado al producto; si no se encuentra, déjalo vacío.
    4. Es crucial que, para cada producto, se utilice exclusivamente el tiempo que aparece en la TRANSCRIPCIÓN y se descarten aquellos cuyo valor sea superior o igual a la duración real del vídeo.

Formato de salida:
La respuesta final debe ser un JSON **válido** con la siguiente estructura, sin notas adicionales antes o después:
{{
    ""esUnProtocolo"": true/false,
    ""protocolo"": ""HTML detallado con enlaces a los pasos"",
    ""productos"": [
        {{
            ""NombreProducto"": <nombre del producto>,
            ""TiempoAparicion"": en segundos pero entrecomillas para que sea un string,
            ""EnlaceTienda"": <enlace obtenido de la DESCRIPCIÓN o vacío>,
            ""EnlaceVideo"": <URL VIDEO con &t= (valor en segundos) s>
        }},
        ... (otros productos)
    ]
}}

IMPORTANTE:
- La TRANSCRIPCIÓN y la URL VIDEO se utilizarán **únicamente** para extraer los tiempos y generar los enlaces al vídeo.
- La DESCRIPCIÓN se utilizará **únicamente** para extraer los enlaces a la tienda online; no debe influir en el cálculo de los tiempos.
- No inventes marcas ni tiempos adicionales; utiliza únicamente los datos explícitos de la TRANSCRIPCIÓN (en el formato <ts seconds=""{{seconds}}s""/>).
- Amplía la descripción de cada paso en el protocolo para que no resulte breve ni escueto.

ENTRADA:
DESCRIPCIÓN:
{video.Descripcion}

TRANSCRIPCIÓN:
{MarcarTiempos(subtitulos)}

URL VIDEO:
https://www.youtube.com/watch?v={video.VideoId}
";
    }
}
