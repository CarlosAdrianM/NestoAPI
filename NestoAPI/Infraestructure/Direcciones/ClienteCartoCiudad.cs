using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Direcciones
{
    /// <summary>
    /// El ÚNICO acceso a CartoCiudad (IGN/CNIG, gratis, sin clave): un solo cliente HTTP, un solo sitio para las URL y para el texto
    /// de búsqueda. Lo usan el resolvedor de códigos postales del alta (<see cref="FuenteCodigoPostalCartoCiudad"/>, incidencia 1540)
    /// y la geocodificación del reparto propio (GeocodificadorCartoCiudad, incidencia 1699). Cada llamada lleva SU tiempo máximo
    /// (el alta, 3 s; el job del reparto, más): el cliente no tiene uno propio que la limite.
    /// Sin resultado: 204 sin cuerpo (inversa) → null; [] (texto).
    /// </summary>
    internal static class ClienteCartoCiudad
    {
        internal const string URL_BASE = "https://www.cartociudad.es/geocoder/api/geocoder/";

        // Uno para toda la aplicación (no agotar sockets). El tiempo lo pone cada llamada.
        private static readonly HttpClient cliente = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>«dirección, población» (sin CP: con él CartoCiudad no encuentra nada).</summary>
        internal static string TextoBusqueda(string direccion, string poblacion)
        {
            string d = direccion?.Trim();
            if (string.IsNullOrEmpty(d))
            {
                return null;
            }
            string p = poblacion?.Trim();
            return string.IsNullOrEmpty(p) ? d : d + ", " + p;
        }

        internal static string UrlCandidatos(string texto, int limite)
            => URL_BASE + "candidates?q=" + Uri.EscapeDataString(texto) + "&limit=" + limite.ToString(CultureInfo.InvariantCulture);

        internal static string UrlInversa(double latitud, double longitud)
            => URL_BASE + "reverseGeocode?lon=" + longitud.ToString(CultureInfo.InvariantCulture) + "&lat=" + latitud.ToString(CultureInfo.InvariantCulture);

        /// <summary>La ficha de un candidato (con su geometría): para las vías, que en candidates vienen con lat/lng 0.</summary>
        internal static string UrlFicha(string id, string tipo)
            => URL_BASE + "find?id=" + Uri.EscapeDataString(id) + "&type=" + Uri.EscapeDataString(tipo);

        /// <summary>El cuerpo de la respuesta; null si es 204. Lanza si no contesta a tiempo o da error.</summary>
        internal static async Task<string> Leer(string url, TimeSpan tiempoMaximo)
        {
            using (var cancelar = new CancellationTokenSource(tiempoMaximo))
            using (HttpResponseMessage respuesta = await cliente.GetAsync(url, cancelar.Token).ConfigureAwait(false))
            {
                if (respuesta.StatusCode == HttpStatusCode.NoContent)
                {
                    return null;
                }
                _ = respuesta.EnsureSuccessStatusCode();
                return await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }
    }
}
