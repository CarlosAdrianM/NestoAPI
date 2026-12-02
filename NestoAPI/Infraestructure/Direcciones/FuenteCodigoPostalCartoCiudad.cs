using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Direcciones
{
    /// <summary>
    /// Incidencia 1540: la segunda fuente de códigos postales, para contrastar el de Google cuando no está en nuestra tabla.
    /// Puede lanzar (red, tiempo agotado): quien la usa (<see cref="ResolvedorCodigoPostal"/>) lo recoge.
    /// </summary>
    public interface IFuenteCodigoPostal
    {
        /// <summary>Nombre para el rastro («CartoCiudad»).</summary>
        string Nombre { get; }
        /// <summary>El CP del portal más cercano a esas coordenadas; null si no hay nada.</summary>
        Task<string> CodigoPostalPorCoordenadas(double latitud, double longitud);
        /// <summary>
        /// El CP de la dirección (calle y número, población); con <paramref name="codigoProvincia"/> (dos cifras) solo
        /// vale un resultado de esa provincia (la búsqueda por texto da calles homónimas de otras). null si no hay nada.
        /// </summary>
        Task<string> CodigoPostalPorDireccion(string direccion, string poblacion, string codigoProvincia);
    }

    /// <summary>
    /// Incidencia 1540: CartoCiudad (IGN/CNIG, Ministerio de Transportes), el geocodificador oficial y gratuito de España,
    /// sin clave, con los códigos postales de Correos (convenio IGN-Correos). Licencia CC BY 4.0 (catálogo datos.gob.es).
    /// Correos no tiene API pública gratuita de códigos postales. Comprobado el 02/12/26 con la avenida de Montecarmelo:
    /// reverseGeocode?lon=-3.697&amp;lat=40.507 → {"postalCode":"28049",…} y candidates?q=Avenida de Montecarmelo 1, Madrid →
    /// [{"postalCode":"28049","provinceCode":"28","type":"portal",…}]. Sin resultado: 204 sin cuerpo (inversa) o [] (texto).
    /// Ojo: el texto NO debe llevar el CP (con «28949 Madrid» da []).
    /// </summary>
    public class FuenteCodigoPostalCartoCiudad : IFuenteCodigoPostal
    {
        private const string URL_BASE = "https://www.cartociudad.es/geocoder/api/geocoder/";

        // Uno para toda la aplicación (no agotar sockets) y con un tiempo corto: el alta no puede quedarse esperando.
        private static readonly HttpClient cliente = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        public string Nombre => "CartoCiudad";

        public async Task<string> CodigoPostalPorCoordenadas(double latitud, double longitud)
        {
            string url = URL_BASE + "reverseGeocode?lon=" + longitud.ToString(CultureInfo.InvariantCulture) +
                "&lat=" + latitud.ToString(CultureInfo.InvariantCulture);
            string json = await Leer(url).ConfigureAwait(false);
            return ParsearInversa(json);
        }

        public async Task<string> CodigoPostalPorDireccion(string direccion, string poblacion, string codigoProvincia)
        {
            string texto = TextoBusqueda(direccion, poblacion);
            if (string.IsNullOrEmpty(texto))
            {
                return null;
            }
            string url = URL_BASE + "candidates?q=" + Uri.EscapeDataString(texto) + "&limit=10";
            string json = await Leer(url).ConfigureAwait(false);
            return ParsearCandidatos(json, codigoProvincia);
        }

        private static async Task<string> Leer(string url)
        {
            using (HttpResponseMessage respuesta = await cliente.GetAsync(url).ConfigureAwait(false))
            {
                if (respuesta.StatusCode == HttpStatusCode.NoContent)
                {
                    return null;
                }
                _ = respuesta.EnsureSuccessStatusCode();
                return await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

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

        internal static string ParsearInversa(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            JToken respuesta = JToken.Parse(json);
            return respuesta.Type == JTokenType.Object ? Limpio((string)respuesta["postalCode"]) : null;
        }

        internal static string ParsearCandidatos(string json, string codigoProvincia)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            JToken respuesta = JToken.Parse(json);
            if (respuesta.Type != JTokenType.Array)
            {
                return null;
            }
            return respuesta
                .Select(c => Limpio((string)c["postalCode"]))
                .FirstOrDefault(cp => cp != null &&
                    (string.IsNullOrEmpty(codigoProvincia) || ReglaCodigoPostalGoogle.CodigoProvincia(cp) == codigoProvincia));
        }

        private static string Limpio(string cp) => string.IsNullOrWhiteSpace(cp) ? null : cp.Trim();
    }
}
