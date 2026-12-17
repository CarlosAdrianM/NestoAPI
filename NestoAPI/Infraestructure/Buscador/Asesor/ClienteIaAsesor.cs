using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>El modelo no ha contestado, o lo que ha contestado no vale: la petición termina en 503, nunca con una respuesta inventada.</summary>
    public class AsesorIaException : Exception
    {
        public int? Estado { get; }

        public AsesorIaException(string mensaje, int? estado = null, Exception interna = null) : base(mensaje, interna)
        {
            Estado = estado;
        }
    }

    public class RespuestaChatIa
    {
        public string Contenido { get; set; }
        public int TokensEntrada { get; set; }
        public int TokensSalida { get; set; }
        public long Milisegundos { get; set; }
    }

    public class RespuestaEmbeddingsIa
    {
        public List<float[]> Vectores { get; set; } = new List<float[]>();
        public int Tokens { get; set; }
        public long Milisegundos { get; set; }
    }

    /// <summary>
    /// El cliente del asesor con OpenAI (aparte de <c>ServicioOpenAI</c>, que usan otros): chat en JSON con temperatura 0 y embeddings.
    /// A OpenAI solo va la pregunta, los textos de producto y los criterios; nunca precios, márgenes ni el usuario.
    /// </summary>
    public interface IClienteIaAsesor
    {
        Task<RespuestaChatIa> ChatJsonAsync(string modelo, string sistema, string usuario, int maximoTokens);
        Task<RespuestaEmbeddingsIa> EmbeddingsAsync(string modelo, IList<string> textos);
    }

    /// <summary>Precios por millón de tokens, en dólares (para el gasto del día; si el modelo no está, el del prototipo).</summary>
    public static class PreciosIaAsesor
    {
        public const string MODELO_EMBEDDINGS = "text-embedding-3-large";
        private const decimal EMBEDDINGS_POR_MILLON = 0.13m;

        public static decimal Chat(string modelo, int entrada, int salida)
        {
            string m = (modelo ?? string.Empty).ToLowerInvariant();
            decimal e, s;
            if (m.StartsWith("gpt-4.1-nano")) { e = 0.10m; s = 0.40m; }
            else if (m.StartsWith("gpt-4.1-mini")) { e = 0.40m; s = 1.60m; }
            else if (m.StartsWith("gpt-4.1")) { e = 2.00m; s = 8.00m; }
            else if (m.StartsWith("gpt-4o-mini")) { e = 0.15m; s = 0.60m; }
            else if (m.Contains("4.1")) { e = 0.40m; s = 1.60m; }
            else { e = 0.15m; s = 0.60m; }
            return (entrada * e + salida * s) / 1000000m;
        }

        public static decimal Embeddings(int tokens) => tokens * EMBEDDINGS_POR_MILLON / 1000000m;
    }

    public class ClienteIaAsesorOpenAI : IClienteIaAsesor
    {
        private const string URL = "https://api.openai.com/v1/";
        internal const int REINTENTOS = 3;
        private static readonly HttpClient http;
        private readonly Func<string> clave;
        private readonly Func<int, Task> esperar;
        private readonly HttpClient cliente;

        static ClienteIaAsesorOpenAI()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) };
        }

        public ClienteIaAsesorOpenAI() : this(() => ConfigurationManager.AppSettings["OpenAIKey"], null)
        {
        }

        internal ClienteIaAsesorOpenAI(Func<string> clave, Func<int, Task> esperar, HttpMessageHandler manejador = null)
        {
            cliente = manejador == null ? http : new HttpClient(manejador) { Timeout = TimeSpan.FromSeconds(60) };
            this.clave = clave ?? throw new ArgumentNullException(nameof(clave));
            this.esperar = esperar ?? (intento => Task.Delay(TimeSpan.FromSeconds(2 * intento)));
        }

        public async Task<RespuestaChatIa> ChatJsonAsync(string modelo, string sistema, string usuario, int maximoTokens)
        {
            object cuerpo = new
            {
                model = modelo,
                temperature = 0,
                max_tokens = maximoTokens,
                response_format = new { type = "json_object" },
                messages = new[] { new { role = "system", content = sistema }, new { role = "user", content = usuario } }
            };
            Stopwatch reloj = Stopwatch.StartNew();
            JObject r = await Llamar("chat/completions", cuerpo).ConfigureAwait(false);
            string contenido = (string)r.SelectToken("choices[0].message.content");
            if (contenido == null)
            {
                throw new AsesorIaException("OpenAI no ha devuelto contenido.");
            }
            return new RespuestaChatIa
            {
                Contenido = contenido,
                TokensEntrada = (int?)r.SelectToken("usage.prompt_tokens") ?? 0,
                TokensSalida = (int?)r.SelectToken("usage.completion_tokens") ?? 0,
                Milisegundos = reloj.ElapsedMilliseconds
            };
        }

        public async Task<RespuestaEmbeddingsIa> EmbeddingsAsync(string modelo, IList<string> textos)
        {
            Stopwatch reloj = Stopwatch.StartNew();
            JObject r = await Llamar("embeddings", new { model = modelo, input = textos }).ConfigureAwait(false);
            JArray datos = r["data"] as JArray;
            if (datos == null || datos.Count != textos.Count)
            {
                throw new AsesorIaException("OpenAI no ha devuelto un vector por texto.");
            }
            List<float[]> vectores = datos.OrderBy(d => (int?)d["index"] ?? 0)
                .Select(d => (d["embedding"] as JArray)?.Select(x => (float)x.Value<double>()).ToArray())
                .ToList();
            if (vectores.Any(v => v == null || v.Length == 0))
            {
                throw new AsesorIaException("OpenAI ha devuelto un vector vacío.");
            }
            return new RespuestaEmbeddingsIa
            {
                Vectores = vectores,
                Tokens = (int?)r.SelectToken("usage.prompt_tokens") ?? 0,
                Milisegundos = reloj.ElapsedMilliseconds
            };
        }

        internal static bool SeReintenta(int estado) => estado == 429 || (estado >= 500 && estado <= 599);

        private async Task<JObject> Llamar(string ruta, object cuerpo)
        {
            string k = clave();
            if (string.IsNullOrWhiteSpace(k))
            {
                throw new AsesorIaException("Falta la clave OpenAIKey en la configuración.");
            }
            string json = JsonConvert.SerializeObject(cuerpo);
            for (int intento = 1; ; intento++)
            {
                HttpResponseMessage respuesta;
                string texto;
                try
                {
                    using (HttpRequestMessage peticion = new HttpRequestMessage(HttpMethod.Post, URL + ruta))
                    {
                        peticion.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", k);
                        peticion.Content = new StringContent(json, Encoding.UTF8, "application/json");
                        respuesta = await cliente.SendAsync(peticion).ConfigureAwait(false);
                        texto = await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
                catch (TaskCanceledException ex)
                {
                    throw new AsesorIaException("OpenAI no ha contestado en 60 segundos.", null, ex);
                }
                catch (HttpRequestException ex)
                {
                    throw new AsesorIaException("No se ha podido conectar con OpenAI: " + SinClave(ex.Message), null, ex);
                }
                int estado = (int)respuesta.StatusCode;
                if (respuesta.IsSuccessStatusCode)
                {
                    try
                    {
                        return JObject.Parse(texto);
                    }
                    catch (JsonException ex)
                    {
                        throw new AsesorIaException("OpenAI ha devuelto algo que no es JSON.", estado, ex);
                    }
                }
                if (!SeReintenta(estado) || intento >= REINTENTOS)
                {
                    throw new AsesorIaException($"OpenAI {estado}: {SinClave(Recortar(texto))}", estado);
                }
                await esperar(intento).ConfigureAwait(false);
            }
        }

        private static string Recortar(string s) => s == null ? string.Empty : s.Length > 300 ? s.Substring(0, 300) : s;

        /// <summary>Nunca se registra la clave, ni siquiera enmascarada como la devuelve OpenAI en un 401.</summary>
        internal static string SinClave(string s) => s == null ? null : Regex.Replace(s, @"sk-[A-Za-z0-9_\-\*\.]+", "sk-***");
    }
}
