using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Direcciones;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Incidencia 1699: CartoCiudad (IGN, el callejero oficial con los portales y los CP de Correos) como PRIMER buscador del reparto
    /// propio. Por el único acceso <see cref="ClienteCartoCiudad"/> (mismo cliente, misma URL y mismo texto «calle número, población»
    /// que el alta), con su tiempo máximo y una pausa educada entre llamadas para TODO el proceso (solo lo llaman los jobs de
    /// <see cref="GeocodificacionRepartoJobsService"/>). Lo que devuelve lo juzga <see cref="ReglaAceptacionGeocodificacion"/>; las
    /// vías vienen sin coordenadas en la lista y se pide su ficha (una llamada más) para tomar el punto central de su geometría.
    /// No busca el centro del CP (eso sigue siendo de Nominatim). Lanza si no responde.
    /// </summary>
    public class GeocodificadorCartoCiudad : IGeocodificador
    {
        public const string FUENTE = "CartoCiudad";
        internal static readonly TimeSpan TIEMPO_MAXIMO = TimeSpan.FromSeconds(10);
        internal static readonly TimeSpan ESPERA_MINIMA = TimeSpan.FromMilliseconds(500);
        internal const int LIMITE_CANDIDATOS = 10;
        private const int MAXIMO_FICHAS = 2;

        private static readonly SemaphoreSlim candado = new SemaphoreSlim(1, 1);
        private static DateTime ultimaPeticion = DateTime.MinValue;

        private readonly Func<string, Task<string>> pedir;

        /// <param name="pedir">Para los tests: url → json (null = 204). Por defecto, CartoCiudad con turno.</param>
        public GeocodificadorCartoCiudad(Func<string, Task<string>> pedir = null)
        {
            this.pedir = pedir ?? PedirConTurno;
        }

        public string Fuente => FUENTE;

        public async Task<ResultadoGeocodificacion> Buscar(string calle, string codigoPostal, string poblacion)
        {
            string texto = ClienteCartoCiudad.TextoBusqueda(calle, poblacion);
            if (texto == null)
            {
                return null;
            }
            DireccionBuscada buscada = DireccionBuscada.DesdeCalleParaBuscar(calle, codigoPostal, poblacion);
            List<CandidatoGeocodificacion> candidatos = LeerCandidatos(await pedir(ClienteCartoCiudad.UrlCandidatos(texto, LIMITE_CANDIDATOS)).ConfigureAwait(false));
            int fichas = 0;
            foreach ((CandidatoGeocodificacion candidato, ReglaAceptacionGeocodificacion.Nivel _) in ReglaAceptacionGeocodificacion.Ordenar(buscada, candidatos))
            {
                if (candidato.TieneCoordenadas)
                {
                    return Resultado(candidato.Latitud.Value, candidato.Longitud.Value);
                }
                if (string.IsNullOrWhiteSpace(candidato.Id) || string.IsNullOrWhiteSpace(candidato.TipoOrigen) || fichas >= MAXIMO_FICHAS)
                {
                    continue;
                }
                fichas++;
                CoordenadasGeo punto = LeerPuntoFicha(await pedir(ClienteCartoCiudad.UrlFicha(candidato.Id, candidato.TipoOrigen)).ConfigureAwait(false));
                if (punto != null)
                {
                    return Resultado(punto.Latitud, punto.Longitud);
                }
            }
            return null;
        }

        private static ResultadoGeocodificacion Resultado(decimal latitud, decimal longitud)
            => new ResultadoGeocodificacion { Latitud = Math.Round(latitud, 6), Longitud = Math.Round(longitud, 6) };

        private static async Task<string> PedirConTurno(string url)
        {
            await candado.WaitAsync().ConfigureAwait(false);
            try
            {
                TimeSpan falta = ESPERA_MINIMA - (DateTime.UtcNow - ultimaPeticion);
                if (falta > TimeSpan.Zero)
                {
                    await Task.Delay(falta).ConfigureAwait(false);
                }
                try
                {
                    return await ClienteCartoCiudad.Leer(url, TIEMPO_MAXIMO).ConfigureAwait(false);
                }
                finally
                {
                    ultimaPeticion = DateTime.UtcNow;
                }
            }
            finally
            {
                _ = candado.Release();
            }
        }

        /// <summary>Los candidatos de /candidates en la forma común.</summary>
        internal static List<CandidatoGeocodificacion> LeerCandidatos(string json)
        {
            var lista = new List<CandidatoGeocodificacion>();
            if (string.IsNullOrWhiteSpace(json))
            {
                return lista;
            }
            JToken respuesta = JToken.Parse(json);
            if (respuesta.Type != JTokenType.Array)
            {
                return lista;
            }
            foreach (JToken c in respuesta)
            {
                string tipo = ((string)c["type"])?.Trim();
                var candidato = new CandidatoGeocodificacion
                {
                    Latitud = Decimal(c["lat"]),
                    Longitud = Decimal(c["lng"]),
                    CodigoPostal = ((string)c["postalCode"])?.Trim(),
                    CodigoProvincia = ((string)c["provinceCode"])?.Trim(),
                    Calle = (string)c["address"],
                    Tipo = TipoDe(tipo),
                    Numero = Entero(c["portalNumber"]),
                    Id = ((string)c["id"])?.Trim(),
                    TipoOrigen = tipo
                };
                foreach (string nombre in new[] { (string)c["muni"], (string)c["poblacion"] })
                {
                    if (!string.IsNullOrWhiteSpace(nombre))
                    {
                        candidato.Municipios.Add(nombre.Trim());
                    }
                }
                lista.Add(candidato);
            }
            return lista;
        }

        private static TipoCandidatoGeocodificacion TipoDe(string tipo)
        {
            switch (tipo?.ToLowerInvariant())
            {
                case "portal": return TipoCandidatoGeocodificacion.Portal;
                case "callejero":
                case "carretera": return TipoCandidatoGeocodificacion.Via;
                default: return TipoCandidatoGeocodificacion.Otro;
            }
        }

        /// <summary>
        /// La ficha de /find: sus lat/lng si las trae; si no, el vértice central de su geometría («MULTILINESTRING((lon lat, …))»).
        /// </summary>
        internal static CoordenadasGeo LeerPuntoFicha(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            JToken ficha = JToken.Parse(json);
            if (ficha.Type != JTokenType.Object)
            {
                return null;
            }
            decimal? lat = Decimal(ficha["lat"]);
            decimal? lng = Decimal(ficha["lng"]);
            if (CoordenadasGeo.Validas(lat, lng))
            {
                return new CoordenadasGeo(lat.Value, lng.Value);
            }
            string geometria = (string)ficha["geom"];
            if (string.IsNullOrWhiteSpace(geometria))
            {
                return null;
            }
            List<Match> pares = Regex.Matches(geometria, @"(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)").Cast<Match>().ToList();
            if (pares.Count == 0)
            {
                return null;
            }
            Match medio = pares[pares.Count / 2];
            decimal lon = decimal.Parse(medio.Groups[1].Value, CultureInfo.InvariantCulture);
            decimal la = decimal.Parse(medio.Groups[2].Value, CultureInfo.InvariantCulture);
            return CoordenadasGeo.Validas(la, lon) ? new CoordenadasGeo(la, lon) : null;
        }

        private static decimal? Decimal(JToken valor)
        {
            if (valor == null || valor.Type == JTokenType.Null)
            {
                return null;
            }
            if (valor.Type == JTokenType.Float || valor.Type == JTokenType.Integer)
            {
                return (decimal)valor.Value<double>();
            }
            return decimal.TryParse((string)valor, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d) ? d : (decimal?)null;
        }

        private static int? Entero(JToken valor)
        {
            if (valor == null || valor.Type == JTokenType.Null)
            {
                return null;
            }
            if (valor.Type == JTokenType.Integer)
            {
                return (int)valor.Value<long>();
            }
            return int.TryParse((string)valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
        }
    }
}
