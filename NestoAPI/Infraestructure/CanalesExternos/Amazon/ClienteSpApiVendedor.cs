using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NestoAPI.Models.CanalesExternos;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon
{
    /// <summary>
    /// El NÚCLEO HTTP de las llamadas de negocio a la SP-API con el token del vendedor (grant refresh_token de la credencial
    /// centralizada de #225, cacheado 55 minutos; sin firma AWS). Sale de AmazonFeedsGateway (#366) para que lo usen también los
    /// informes (#917) sin repetir el token ni la descarga de documentos.
    /// </summary>
    public class ClienteSpApiVendedor
    {
        private static readonly HttpClient ClienteCompartido = new HttpClient();

        private readonly AmazonSpApiOpciones _opciones;
        private readonly IAmazonCredencialStore _credenciales;
        private readonly object _cerrojoToken = new object();

        private string _tokenCacheado;
        private DateTime _tokenCaducidad = DateTime.MinValue;

        public ClienteSpApiVendedor(IAmazonCredencialStore credenciales, AmazonSpApiOpciones opciones = null, HttpClient http = null)
        {
            _credenciales = credenciales ?? throw new ArgumentNullException(nameof(credenciales));
            _opciones = opciones ?? AmazonSpApiOpciones.DesdeConfiguracion();
            Http = http ?? ClienteCompartido;
        }

        /// <summary>El HttpClient (compartido salvo en las pruebas), para las URL presignadas que no llevan token.</summary>
        public HttpClient Http { get; }

        public async Task<JObject> LlamarAsync(HttpMethod metodo, string ruta, JObject cuerpo = null)
        {
            string token = await ObtenerTokenVendedorAsync().ConfigureAwait(false);
            using (var peticion = new HttpRequestMessage(metodo, _opciones.EuEndpoint + ruta))
            {
                peticion.Headers.Add("x-amz-access-token", token);
                if (cuerpo != null)
                {
                    peticion.Content = new StringContent(cuerpo.ToString(Formatting.None), Encoding.UTF8, "application/json");
                }
                using (HttpResponseMessage resp = await Http.SendAsync(peticion).ConfigureAwait(false))
                {
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException($"Error SP-API {metodo} {ruta} ({(int)resp.StatusCode}): {json}");
                    }
                    return string.IsNullOrWhiteSpace(json) ? new JObject() : JObject.Parse(json);
                }
            }
        }

        /// <summary>
        /// GET de la URL presignada de un documento (de un feed o de un informe), descomprimiendo GZIP si Amazon lo dice. El texto se lee
        /// con el juego de caracteres que diga la respuesta (los informes planos de Europa pueden venir en Cp1252); sin él, UTF-8.
        /// </summary>
        public async Task<string> DescargarDocumentoAsync(string url, string compressionAlgorithm)
        {
            using (HttpResponseMessage resp = await Http.GetAsync(url).ConfigureAwait(false))
            {
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"Error descargando un documento de Amazon ({(int)resp.StatusCode})");
                }
                Encoding codificacion = Codificacion(resp.Content.Headers.ContentType?.CharSet);
                bool esGzip = string.Equals(compressionAlgorithm, "GZIP", StringComparison.OrdinalIgnoreCase);
                return esGzip ? Descomprimir(bytes, codificacion) : codificacion.GetString(bytes);
            }
        }

        internal static Encoding Codificacion(string charset)
        {
            if (string.IsNullOrWhiteSpace(charset))
            {
                return Encoding.UTF8;
            }
            string limpio = charset.Trim().Trim('"');
            if (limpio.IndexOf("1252", StringComparison.Ordinal) >= 0)
            {
                return Encoding.GetEncoding(1252);
            }
            try
            {
                return Encoding.GetEncoding(limpio);
            }
            catch (ArgumentException)
            {
                return Encoding.UTF8;
            }
        }

        private static string Descomprimir(byte[] gzip, Encoding codificacion)
        {
            using (var origen = new MemoryStream(gzip))
            using (var descompresor = new GZipStream(origen, CompressionMode.Decompress))
            using (var lector = new StreamReader(descompresor, codificacion))
            {
                return lector.ReadToEnd();
            }
        }

        /// <summary>Token LWA del vendedor (grant refresh_token) con la credencial de #225; se cachea 55 minutos (Amazon lo emite con
        /// 1 hora de vida).</summary>
        private async Task<string> ObtenerTokenVendedorAsync()
        {
            lock (_cerrojoToken)
            {
                if (_tokenCacheado != null && DateTime.UtcNow < _tokenCaducidad)
                {
                    return _tokenCacheado;
                }
            }

            AmazonSpApiCredencial credencial = _credenciales.Obtener()
                ?? throw new InvalidOperationException("No hay credencial Amazon en dbo.AmazonSpApiCredencial (NestoAPI#225).");

            var contenido = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("refresh_token", credencial.RefreshToken?.Trim()),
                new KeyValuePair<string, string>("client_id", credencial.ClientId?.Trim()),
                new KeyValuePair<string, string>("client_secret", credencial.ClientSecret?.Trim())
            });
            using (HttpResponseMessage resp = await Http.PostAsync(_opciones.LwaTokenEndpoint, contenido).ConfigureAwait(false))
            {
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"Error obteniendo token LWA de vendedor ({(int)resp.StatusCode}): {json}");
                }
                JObject objeto = JObject.Parse(json);
                lock (_cerrojoToken)
                {
                    _tokenCacheado = (string)objeto["access_token"];
                    _tokenCaducidad = DateTime.UtcNow.AddMinutes(55);
                    return _tokenCacheado;
                }
            }
        }
    }
}
