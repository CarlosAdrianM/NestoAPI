using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Graph
{
    /// <summary>
    /// Las credenciales de una aplicación de Entra para Microsoft Graph con permisos de APLICACIÓN (client credentials). Hoy hay UNA
    /// aplicación, la del buzón de Compras (#857: claves ComprasBuzonTenant/ClientId/Secreto en secretos.config); los materiales del club
    /// (#918) pueden usar otra con sus propias claves o, si no las tienen, esa misma.
    /// </summary>
    public class CredencialesAppGraph
    {
        public string Tenant { get; set; }
        public string ClientId { get; set; }
        public string Secreto { get; set; }

        /// <summary>Null si falta alguna de las tres claves.</summary>
        public static CredencialesAppGraph Leer(Func<string, string> configuracion, string claveTenant, string claveClientId, string claveSecreto)
        {
            if (configuracion == null)
            {
                return null;
            }
            var credenciales = new CredencialesAppGraph
            {
                Tenant = configuracion(claveTenant)?.Trim(),
                ClientId = configuracion(claveClientId)?.Trim(),
                Secreto = configuracion(claveSecreto)?.Trim()
            };
            return string.IsNullOrEmpty(credenciales.Tenant) || string.IsNullOrEmpty(credenciales.ClientId) || string.IsNullOrEmpty(credenciales.Secreto)
                ? null
                : credenciales;
        }
    }

    /// <summary>
    /// EL núcleo de autenticación contra Microsoft Graph con permisos de aplicación (sacado del lector del buzón de Compras, #857, el
    /// 22/12/26 para los materiales del club, #918): pide el token a login.microsoftonline.com con client credentials y lo guarda hasta 5
    /// minutos antes de que caduque. Un 401 de Graph lo invalida (<see cref="Invalidar"/>). Lanza si Entra no da el token: quien llama lo
    /// convierte en su error.
    /// </summary>
    public class TokenAplicacionGraph
    {
        public const string URL_GRAPH = "https://graph.microsoft.com/v1.0";
        public const string SCOPE = "https://graph.microsoft.com/.default";

        private readonly CredencialesAppGraph credenciales;
        private readonly HttpClient http;
        private readonly Func<DateTime> ahoraUtc;
        private readonly SemaphoreSlim cerrojo = new SemaphoreSlim(1, 1);
        private string token;
        private DateTime caducaUtc;

        public TokenAplicacionGraph(CredencialesAppGraph credenciales, HttpClient http, Func<DateTime> ahoraUtc = null)
        {
            this.credenciales = credenciales ?? throw new ArgumentNullException(nameof(credenciales));
            this.http = http ?? throw new ArgumentNullException(nameof(http));
            this.ahoraUtc = ahoraUtc ?? (() => DateTime.UtcNow);
        }

        public string ClientId => credenciales.ClientId;

        /// <summary>Tras un 401 de Graph: el siguiente <see cref="Obtener"/> pide uno nuevo.</summary>
        public void Invalidar() => token = null;

        public async Task<string> Obtener()
        {
            string guardado = token;
            if (guardado != null && ahoraUtc() < caducaUtc)
            {
                return guardado;
            }
            await cerrojo.WaitAsync().ConfigureAwait(false);
            try
            {
                if (token != null && ahoraUtc() < caducaUtc)
                {
                    return token;
                }
                string url = $"https://login.microsoftonline.com/{Uri.EscapeDataString(credenciales.Tenant)}/oauth2/v2.0/token";
                using (var contenido = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = credenciales.ClientId,
                    ["client_secret"] = credenciales.Secreto,
                    ["scope"] = SCOPE,
                    ["grant_type"] = "client_credentials"
                }))
                using (HttpResponseMessage respuesta = await http.PostAsync(url, contenido).ConfigureAwait(false))
                {
                    string cuerpo = respuesta.Content == null ? null : await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!respuesta.IsSuccessStatusCode)
                    {
                        // El cuerpo de error de Entra no lleva el secreto (solo el código AADSTS y la descripción)
                        throw new InvalidOperationException($"{(int)respuesta.StatusCode} {Recortar(cuerpo, 300)}");
                    }
                    JObject json = JObject.Parse(cuerpo ?? "{}");
                    string nuevo = (string)json["access_token"];
                    if (string.IsNullOrEmpty(nuevo))
                    {
                        throw new InvalidOperationException("La respuesta no trae access_token.");
                    }
                    int segundos = (int?)json["expires_in"] ?? 3600;
                    caducaUtc = ahoraUtc().AddSeconds(Math.Max(60, segundos - 300));
                    token = nuevo;
                    return token;
                }
            }
            finally
            {
                cerrojo.Release();
            }
        }

        public static string Recortar(string texto, int maximo) =>
            string.IsNullOrEmpty(texto) ? string.Empty : texto.Length <= maximo ? texto : texto.Substring(0, maximo);
    }
}
