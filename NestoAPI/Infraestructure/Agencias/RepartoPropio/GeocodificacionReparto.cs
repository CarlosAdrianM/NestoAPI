using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>NestoAPI#767: un punto WGS84.</summary>
    public class CoordenadasGeo
    {
        public CoordenadasGeo(decimal latitud, decimal longitud)
        {
            Latitud = latitud;
            Longitud = longitud;
        }

        public decimal Latitud { get; }
        public decimal Longitud { get; }
        /// <summary>
        /// NestoAPI#881: es el centro del código postal (Nominatim no encontró la calle, o sale de dbo.CentrosCodigosPostales), no la
        /// dirección: el fin de ruta que lo use es aproximado.
        /// </summary>
        public bool PorCodigoPostal { get; set; }

        public static bool Validas(decimal? latitud, decimal? longitud)
            => latitud.HasValue && longitud.HasValue && latitud.Value >= -90m && latitud.Value <= 90m && longitud.Value >= -180m && longitud.Value <= 180m
                && !(latitud.Value == 0m && longitud.Value == 0m);

        public override string ToString() => Latitud.ToString(CultureInfo.InvariantCulture) + "," + Longitud.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// NestoAPI#767: las coordenadas FIJAS de las sedes (origen y vuelta del reparto, y las paradas de reposición). Sacadas el
    /// 30/10/26 de Nominatim con las direcciones de <see cref="PedidosVenta.TiendasRecogida"/> (las de la web):
    /// <list type="bullet">
    /// <item>Algete, C/ Río Tiétar 11 (28119): 40.598625, -3.521404 — Nominatim da la calle (no tiene el número): la nave está en
    /// ella, así que vale para ordenar paradas.</item>
    /// <item>Alcobendas, C/ La Granja 1 (28108): 40.526141, -3.660018 — el portal.</item>
    /// <item>Reina (Madrid centro), C/ Reina 5 (28004): 40.420467, -3.700505 — el portal.</item>
    /// </list>
    /// Son constantes y no un parámetro: no cambian, y un parámetro en el Web.config se pierde al publicar.
    /// </summary>
    public static class SedesReparto
    {
        public static readonly CoordenadasGeo ALGETE = new CoordenadasGeo(40.598625m, -3.521404m);
        public static readonly CoordenadasGeo ALCOBENDAS = new CoordenadasGeo(40.526141m, -3.660018m);
        public static readonly CoordenadasGeo REINA = new CoordenadasGeo(40.420467m, -3.700505m);

        /// <summary>Las del almacén (ALG, REI, ALC); null si no es una sede.</summary>
        public static CoordenadasGeo DeAlmacen(string almacen)
        {
            switch (almacen?.Trim().ToUpperInvariant())
            {
                case Constantes.Almacenes.ALGETE: return ALGETE;
                case Constantes.Almacenes.ALCOBENDAS: return ALCOBENDAS;
                case Constantes.Almacenes.REINA: return REINA;
                default: return null;
            }
        }
    }

    /// <summary>
    /// NestoAPI#767: la dirección de una parada tal como viene del envío. La <see cref="Clave"/> (SHA-1 de la dirección, el CP y la
    /// población normalizados: mayúsculas, sin tildes ni signos) es la de la caché DireccionesCoordenadas.
    /// </summary>
    public class DireccionParada
    {
        public DireccionParada(string direccion, string codigoPostal, string poblacion)
        {
            Direccion = direccion?.Trim();
            CodigoPostal = codigoPostal?.Trim();
            Poblacion = poblacion?.Trim();
            Clave = CalcularClave(Direccion, CodigoPostal, Poblacion);
        }

        public string Direccion { get; }
        public string CodigoPostal { get; }
        public string Poblacion { get; }
        /// <summary>40 caracteres hexadecimales en mayúsculas.</summary>
        public string Clave { get; }

        /// <summary>Sin CP ni población no hay nada que buscar.</summary>
        public bool Geocodificable => !string.IsNullOrWhiteSpace(CodigoPostal) || !string.IsNullOrWhiteSpace(Poblacion);

        internal static string Normalizar(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return string.Empty;
            }
            string descompuesto = texto.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(descompuesto.Length);
            foreach (char c in descompuesto)
            {
                UnicodeCategory categoria = CharUnicodeInfo.GetUnicodeCategory(c);
                if (categoria == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }
                _ = sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        internal static string CalcularClave(string direccion, string codigoPostal, string poblacion)
        {
            string texto = Normalizar(direccion) + "|" + Normalizar(codigoPostal) + "|" + Normalizar(poblacion);
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(texto));
                return string.Concat(hash.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>
        /// La calle para Nominatim: abreviaturas desplegadas («C/» → «Calle») y sin lo que va detrás del número (piso, letra,
        /// local, nave…), que Nominatim no entiende y le hace fallar. «C/ RUBENS, 12 - 9ºD» → «Calle RUBENS 12».
        /// </summary>
        internal static string CalleParaBuscar(string direccion)
        {
            if (string.IsNullOrWhiteSpace(direccion))
            {
                return null;
            }
            string calle = " " + direccion.Trim() + " ";
            var abreviaturas = new (string Patron, string Texto)[]
            {
                (@"\sC\s*/\s*", " Calle "), (@"\sCL\.?\s", " Calle "), (@"\sCALLE\s", " Calle "),
                (@"\sAVDA?\.?\s*", " Avenida "), (@"\sAV\.\s*", " Avenida "),
                (@"\sP[ºª°]\.?\s*", " Paseo "), (@"\sPZA?\.?\s*", " Plaza "), (@"\sCTRA\.?\s*", " Carretera "),
                (@"\sRDA\.?\s*", " Ronda "), (@"\sTRAV?\.?\s", " Travesía "), (@"\sGTA\.?\s*", " Glorieta "),
                // Incidencia 1699, con direcciones reales: «Plz. DE LA IGLESIA», «CARR. DE LA BASE» y «AMERICO CASTRO Nº 16».
                (@"\sPLZA?\.?\s", " Plaza "), (@"\sCARR\.?\s", " Carretera "), (@"\sN[º°ª]\.?\s*(?=\d)", " ")
            };
            foreach (var (patron, texto) in abreviaturas)
            {
                calle = Regex.Replace(calle, patron, texto, RegexOptions.IgnoreCase);
            }
            // Hasta el primer número (el portal); lo de detrás es piso, puerta o local.
            Match numero = Regex.Match(calle, @"^(.*?[A-Za-zÁÉÍÓÚÜÑáéíóúüñ][^0-9]*?)\b(\d+)");
            if (numero.Success)
            {
                calle = numero.Groups[1].Value + " " + numero.Groups[2].Value;
            }
            calle = Regex.Replace(calle, @"[,;\-]+", " ");
            calle = Regex.Replace(calle, @"\s+", " ").Trim();
            return calle.Length == 0 ? null : calle;
        }
    }

    /// <summary>NestoAPI#767: lo que dice el geocodificador. Null = no la encuentra.</summary>
    public class ResultadoGeocodificacion
    {
        public const string PRECISION_DIRECCION = "Direccion";
        public const string PRECISION_CODIGO_POSTAL = "CodigoPostal";
        public const string PRECISION_NO_ENCONTRADA = "NoEncontrada";

        /// <summary>
        /// Incidencia 1699: qué buscador la dio (columna Fuente, varchar(20); sin columnas nuevas).
        /// <list type="bullet">
        /// <item>«CartoCiudad»: la encontró CartoCiudad.</item>
        /// <item>«Nominatim»: la puso el código de ANTES de CartoCiudad (Nominatim sin la regla de aceptación). Se vuelve a buscar,
        /// una vez, en el job de la noche (<see cref="ServicioGeocodificacion.Revisar"/>).</item>
        /// <item>«NominatimDefinitiva»: CartoCiudad contestó y no tenía nada aceptable; Nominatim sí (o el centro del CP). No se vuelve
        /// a buscar: así no entra en bucle.</item>
        /// <item>«NominatimProvisional»: CartoCiudad no contestó en esa pasada; se usó Nominatim y se vuelve a buscar en la noche.</item>
        /// </list>
        /// </summary>
        public const string SUFIJO_DEFINITIVA = "Definitiva";
        public const string SUFIJO_PROVISIONAL = "Provisional";

        public decimal Latitud { get; set; }
        public decimal Longitud { get; set; }
    }

    /// <summary>NestoAPI#767: buscar coordenadas. Lanza si el servicio no responde (para no apuntar «no encontrada» por un corte).</summary>
    public interface IGeocodificador
    {
        string Fuente { get; }
        /// <summary>Con calle (null: solo CP y población). Null si no la encuentra.</summary>
        Task<ResultadoGeocodificacion> Buscar(string calle, string codigoPostal, string poblacion);
    }

    /// <summary>
    /// Incidencia 1699: el segundo buscador (CartoCiudad es el primero) y el del centro del CP. Con calle pide hasta 5 resultados con
    /// addressdetails=1 (CP, municipio, calle y número de cada uno) y los juzga <see cref="ReglaAceptacionGeocodificacion"/>: antes
    /// tomaba el primero sin mirar, y «Marqués de la Valdavia 3, 28012 Madrid» acababa en Collado Villalba. Sin calle, el centro del
    /// CP como siempre (el primero).
    /// NestoAPI#767: Nominatim de OpenStreetMap (gratis, sin clave). Cumple su política de uso
    /// (https://operations.osmfoundation.org/policies/nominatim/): User-Agent propio con contacto, como mucho 1 petición por
    /// segundo para TODO el proceso (un candado estático y una espera mínima entre peticiones) y nunca en la petición de la PDA:
    /// solo lo llaman los jobs de <see cref="GeocodificacionRepartoJobsService"/>.
    /// </summary>
    public class GeocodificadorNominatim : IGeocodificador
    {
        public const string USER_AGENT = "NestoAPI/1.0 (nuevavision.es; carlosadrian@nuevavision.es)";
        internal const string URL = "https://nominatim.openstreetmap.org/search";
        internal static readonly TimeSpan ESPERA_MINIMA = TimeSpan.FromMilliseconds(1100);
        private static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(15);

        private static readonly HttpClient cliente = CrearCliente();
        private static readonly SemaphoreSlim candado = new SemaphoreSlim(1, 1);
        private static DateTime ultimaPeticion = DateTime.MinValue;

        public const string FUENTE = "Nominatim";
        internal const int LIMITE_CON_CALLE = 5;

        public string Fuente => FUENTE;

        private static HttpClient CrearCliente()
        {
            var http = new HttpClient { Timeout = TIMEOUT };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(USER_AGENT);
            http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
            return http;
        }

        internal static string Url(string calle, string codigoPostal, string poblacion)
        {
            var partes = new List<string>();
            if (!string.IsNullOrWhiteSpace(calle))
            {
                partes.Add("street=" + Uri.EscapeDataString(calle.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(codigoPostal))
            {
                partes.Add("postalcode=" + Uri.EscapeDataString(codigoPostal.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(poblacion))
            {
                partes.Add("city=" + Uri.EscapeDataString(poblacion.Trim()));
            }
            partes.Add("countrycodes=es");
            partes.Add("format=jsonv2");
            if (string.IsNullOrWhiteSpace(calle))
            {
                partes.Add("limit=1");
            }
            else
            {
                partes.Add("addressdetails=1");
                partes.Add("limit=" + LIMITE_CON_CALLE.ToString(CultureInfo.InvariantCulture));
            }
            return URL + "?" + string.Join("&", partes);
        }

        public async Task<ResultadoGeocodificacion> Buscar(string calle, string codigoPostal, string poblacion)
        {
            string json = await PedirConTurno(Url(calle, codigoPostal, poblacion), CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(calle))
            {
                return Leer(json);
            }
            CandidatoGeocodificacion elegido = ReglaAceptacionGeocodificacion.Elegir(
                DireccionBuscada.DesdeCalleParaBuscar(calle, codigoPostal, poblacion), LeerCandidatos(json));
            return elegido == null ? null
                : new ResultadoGeocodificacion { Latitud = Math.Round(elegido.Latitud.Value, 6), Longitud = Math.Round(elegido.Longitud.Value, 6) };
        }

        /// <summary>Incidencia 1699: los resultados de /search con addressdetails=1, en la forma común que juzga la regla.</summary>
        internal static List<CandidatoGeocodificacion> LeerCandidatos(string json)
        {
            var lista = new List<CandidatoGeocodificacion>();
            JArray resultados = JArray.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            foreach (JToken r in resultados)
            {
                JToken direccion = r["address"];
                string numero = (string)direccion?["house_number"];
                string calle = (string)direccion?["road"] ?? (string)direccion?["pedestrian"] ?? (string)direccion?["footway"];
                Match digitos = Regex.Match(numero ?? string.Empty, @"^\s*(\d{1,5})");
                var candidato = new CandidatoGeocodificacion
                {
                    Latitud = decimal.TryParse((string)r["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal lat) ? lat : (decimal?)null,
                    Longitud = decimal.TryParse((string)r["lon"], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal lon) ? lon : (decimal?)null,
                    CodigoPostal = ((string)direccion?["postcode"])?.Trim(),
                    Calle = calle,
                    Tipo = string.IsNullOrWhiteSpace(calle) ? TipoCandidatoGeocodificacion.Otro
                        : !string.IsNullOrWhiteSpace(numero) ? TipoCandidatoGeocodificacion.Portal : TipoCandidatoGeocodificacion.Via,
                    Numero = digitos.Success ? int.Parse(digitos.Groups[1].Value, CultureInfo.InvariantCulture) : (int?)null
                };
                foreach (string clave in new[] { "city", "town", "village", "municipality" })
                {
                    string nombre = (string)direccion?[clave];
                    if (!string.IsNullOrWhiteSpace(nombre))
                    {
                        candidato.Municipios.Add(nombre.Trim());
                    }
                }
                lista.Add(candidato);
            }
            return lista;
        }

        /// <summary>
        /// Un GET a Nominatim respetando su política para TODO el proceso (el mismo candado y la misma espera mínima para la
        /// búsqueda de los jobs y la geocodificación inversa de la firma, NestoAPI#770). Con <paramref name="cancelar"/> se corta
        /// también la espera del turno.
        /// </summary>
        internal static async Task<string> PedirConTurno(string url, CancellationToken cancelar)
        {
            await candado.WaitAsync(cancelar).ConfigureAwait(false);
            try
            {
                TimeSpan falta = ESPERA_MINIMA - (DateTime.UtcNow - ultimaPeticion);
                if (falta > TimeSpan.Zero)
                {
                    await Task.Delay(falta, cancelar).ConfigureAwait(false);
                }
                try
                {
                    using (HttpResponseMessage respuesta = await cliente.GetAsync(url, cancelar).ConfigureAwait(false))
                    {
                        _ = respuesta.EnsureSuccessStatusCode();
                        return await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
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

        /// <summary>El primer resultado del JSON de /search, o null si no hay.</summary>
        internal static ResultadoGeocodificacion Leer(string json)
        {
            JArray resultados = JArray.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            JToken primero = resultados.FirstOrDefault();
            if (primero == null
                || !decimal.TryParse((string)primero["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal lat)
                || !decimal.TryParse((string)primero["lon"], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal lon))
            {
                return null;
            }
            return new ResultadoGeocodificacion { Latitud = Math.Round(lat, 6), Longitud = Math.Round(lon, 6) };
        }
    }

    /// <summary>NestoAPI#767: una fila de DireccionesCoordenadas.</summary>
    public class CoordenadasEnCache
    {
        public string Clave { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        /// <summary>Null si no se encontró (caché negativa: se vuelve a intentar pasados <see cref="ServicioGeocodificacion.DIAS_REINTENTO_NO_ENCONTRADA"/> días).</summary>
        public decimal? Latitud { get; set; }
        public decimal? Longitud { get; set; }
        public string Precision { get; set; }
        public string Fuente { get; set; }
        public DateTime Fecha { get; set; }
    }

    public interface IRepositorioCoordenadas
    {
        /// <summary>¿Existe DireccionesCoordenadas (Scripts/Issue767_DireccionesCoordenadas.sql)?</summary>
        bool ScriptAplicado();
        Task<List<CoordenadasEnCache>> Leer(IReadOnlyCollection<string> claves);
        /// <summary>Upsert por Clave.</summary>
        Task Guardar(CoordenadasEnCache fila);
        /// <summary>Incidencia 1699: como mucho <paramref name="maximo"/> filas con alguna de esas fuentes, las más antiguas primero.</summary>
        Task<List<CoordenadasEnCache>> LeerPorFuente(IReadOnlyCollection<string> fuentes, int maximo);
    }

    /// <summary>NestoAPI#767: DireccionesCoordenadas, fuera del EDMX (SQL a mano), como las demás tablas del reparto propio.</summary>
    public class RepositorioCoordenadas : IRepositorioCoordenadas
    {
        public const string TABLA = "DireccionesCoordenadas";
        private static readonly Regex CLAVE_VALIDA = new Regex("^[0-9A-F]{40}$", RegexOptions.Compiled);

        private const string SQL_GUARDAR = @"
SET NOCOUNT ON;
UPDATE dbo." + TABLA + @" SET Direccion = @Direccion, CodigoPostal = @CodigoPostal, Poblacion = @Poblacion, Latitud = @Latitud,
    Longitud = @Longitud, Precision = @Precision, Fuente = @Fuente, Fecha = GETDATE()
WHERE Clave = @Clave;
IF @@ROWCOUNT = 0
    INSERT INTO dbo." + TABLA + @" (Clave, Direccion, CodigoPostal, Poblacion, Latitud, Longitud, Precision, Fuente, Fecha)
    VALUES (@Clave, @Direccion, @CodigoPostal, @Poblacion, @Latitud, @Longitud, @Precision, @Fuente, GETDATE());";

        private readonly NVEntities db;

        public RepositorioCoordenadas(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool ScriptAplicado() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public Task<List<CoordenadasEnCache>> Leer(IReadOnlyCollection<string> claves)
        {
            // Solo hexadecimal de 40: se puede poner en el texto sin inyección posible.
            List<string> validas = (claves ?? new string[0]).Where(c => c != null && CLAVE_VALIDA.IsMatch(c)).Distinct().ToList();
            if (validas.Count == 0)
            {
                return Task.FromResult(new List<CoordenadasEnCache>());
            }
            string lista = string.Join(", ", validas.Select(c => "'" + c + "'"));
            return db.Database.SqlQuery<CoordenadasEnCache>(
                $"SELECT RTRIM(Clave) AS Clave, Direccion, CodigoPostal, Poblacion, Latitud, Longitud, RTRIM(Precision) AS Precision, RTRIM(Fuente) AS Fuente, Fecha " +
                $"FROM dbo.{TABLA} WITH (NOLOCK) WHERE Clave IN ({lista})").ToListAsync();
        }

        public Task Guardar(CoordenadasEnCache fila)
        {
            return db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR,
                new SqlParameter("@Clave", SqlDbType.Char, 40) { Value = fila.Clave },
                Texto("@Direccion", fila.Direccion, 200),
                Texto("@CodigoPostal", fila.CodigoPostal, 20),
                Texto("@Poblacion", fila.Poblacion, 100),
                Decimal("@Latitud", fila.Latitud),
                Decimal("@Longitud", fila.Longitud),
                new SqlParameter("@Precision", SqlDbType.VarChar, 12) { Value = fila.Precision },
                new SqlParameter("@Fuente", SqlDbType.VarChar, 20) { Value = fila.Fuente ?? string.Empty });
        }

        public Task<List<CoordenadasEnCache>> LeerPorFuente(IReadOnlyCollection<string> fuentes, int maximo)
        {
            List<string> lista = (fuentes ?? new string[0]).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToList();
            if (lista.Count == 0 || maximo <= 0)
            {
                return Task.FromResult(new List<CoordenadasEnCache>());
            }
            var parametros = new List<object> { new SqlParameter("@Maximo", SqlDbType.Int) { Value = maximo } };
            var nombres = new List<string>();
            for (int i = 0; i < lista.Count; i++)
            {
                nombres.Add("@F" + i);
                parametros.Add(new SqlParameter("@F" + i, SqlDbType.VarChar, 20) { Value = lista[i] });
            }
            // La tabla es pequeña (cientos de filas): sin índice por Fuente.
            return db.Database.SqlQuery<CoordenadasEnCache>(
                $"SELECT TOP (@Maximo) RTRIM(Clave) AS Clave, Direccion, CodigoPostal, Poblacion, Latitud, Longitud, RTRIM(Precision) AS Precision, RTRIM(Fuente) AS Fuente, Fecha " +
                $"FROM dbo.{TABLA} WITH (NOLOCK) WHERE Fuente IN ({string.Join(", ", nombres)}) ORDER BY Fecha, Clave", parametros.ToArray()).ToListAsync();
        }

        private static SqlParameter Texto(string nombre, string valor, int largo)
            => new SqlParameter(nombre, SqlDbType.NVarChar, largo) { Value = valor == null ? (object)DBNull.Value : (valor.Length > largo ? valor.Substring(0, largo) : valor) };

        private static SqlParameter Decimal(string nombre, decimal? valor)
            => new SqlParameter(nombre, SqlDbType.Decimal) { Precision = 9, Scale = 6, Value = valor.HasValue ? (object)valor.Value : DBNull.Value };
    }

    /// <summary>
    /// NestoAPI#767: lo que las paradas necesitan de las coordenadas: leer la caché (rápido, nunca sale a internet) y pedir que se
    /// geocodifique lo que falta (en segundo plano).
    /// </summary>
    public interface ICoordenadasParadas
    {
        /// <summary>Las que ya están en la caché, por <see cref="DireccionParada.Clave"/>. Sin el script, ninguna.</summary>
        Task<Dictionary<string, CoordenadasGeo>> Leer(IReadOnlyCollection<DireccionParada> direcciones);
        /// <summary>Que un job las busque (no espera; varias llamadas seguidas encolan uno solo). Nunca lanza.</summary>
        void PedirGeocodificacion();
    }

    /// <summary>
    /// NestoAPI#767: leer y rellenar la caché DireccionesCoordenadas. Incidencia 1699: con <c>primero</c> (CartoCiudad) se busca
    /// primero ahí; si no da nada aceptable, con <c>geocodificador</c> (Nominatim, juzgado por la misma regla); y si tampoco, el centro
    /// del CP (Nominatim, como siempre). Sin <c>primero</c>, lo de antes.
    /// </summary>
    public class ServicioGeocodificacion : ICoordenadasParadas
    {
        /// <summary>Una «no encontrada» se vuelve a intentar pasado este tiempo (OSM mejora; la dirección puede corregirse con la misma clave no).</summary>
        public const int DIAS_REINTENTO_NO_ENCONTRADA = 30;

        private readonly IRepositorioCoordenadas repositorio;
        private readonly IGeocodificador geocodificador;
        private readonly IGeocodificador primero;
        private readonly Action pedir;
        private readonly Func<DateTime> ahora;

        public ServicioGeocodificacion(IRepositorioCoordenadas repositorio, IGeocodificador geocodificador = null, Action pedir = null, Func<DateTime> ahora = null,
            IGeocodificador primero = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.geocodificador = geocodificador;
            this.primero = primero;
            this.pedir = pedir;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Incidencia 1699: las fuentes que se vuelven a buscar (la de antes de CartoCiudad y la provisional).</summary>
        internal IReadOnlyCollection<string> FuentesPorRevisar => geocodificador == null ? new string[0]
            : new[] { geocodificador.Fuente, geocodificador.Fuente + ResultadoGeocodificacion.SUFIJO_PROVISIONAL };

        public async Task<Dictionary<string, CoordenadasGeo>> Leer(IReadOnlyCollection<DireccionParada> direcciones)
        {
            var resultado = new Dictionary<string, CoordenadasGeo>();
            if (direcciones == null || direcciones.Count == 0 || !repositorio.ScriptAplicado())
            {
                return resultado;
            }
            List<CoordenadasEnCache> filas = await repositorio.Leer(direcciones.Select(d => d.Clave).Distinct().ToList()).ConfigureAwait(false)
                ?? new List<CoordenadasEnCache>();
            foreach (CoordenadasEnCache fila in filas.Where(f => CoordenadasGeo.Validas(f.Latitud, f.Longitud)))
            {
                resultado[fila.Clave] = new CoordenadasGeo(fila.Latitud.Value, fila.Longitud.Value)
                {
                    PorCodigoPostal = string.Equals(fila.Precision?.Trim(), ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, StringComparison.OrdinalIgnoreCase)
                };
            }
            return resultado;
        }

        public void PedirGeocodificacion()
        {
            if (pedir == null || !repositorio.ScriptAplicado())
            {
                return;
            }
            try
            {
                pedir();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reparto propio #767] No se pudo encolar la geocodificación: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Geocodifica las que no están en la caché (o son «no encontrada» de hace más de un mes), como mucho
        /// <paramref name="maximo"/> direcciones distintas, por <see cref="BuscarDireccion"/>. Si Nominatim falla, para y no apunta
        /// nada de esa dirección (la próxima pasada lo reintenta). Devuelve cuántas ha guardado.
        /// </summary>
        public async Task<int> Geocodificar(IEnumerable<DireccionParada> direcciones, int maximo)
        {
            if (geocodificador == null || !repositorio.ScriptAplicado())
            {
                return 0;
            }
            List<DireccionParada> unicas = (direcciones ?? Enumerable.Empty<DireccionParada>())
                .Where(d => d != null && d.Geocodificable)
                .GroupBy(d => d.Clave).Select(g => g.First()).ToList();
            if (unicas.Count == 0)
            {
                return 0;
            }
            var enCache = new Dictionary<string, CoordenadasEnCache>();
            foreach (List<string> lote in Lotes(unicas.Select(d => d.Clave).ToList(), 500))
            {
                foreach (CoordenadasEnCache fila in await repositorio.Leer(lote).ConfigureAwait(false) ?? new List<CoordenadasEnCache>())
                {
                    enCache[fila.Clave] = fila;
                }
            }
            DateTime limite = ahora().AddDays(-DIAS_REINTENTO_NO_ENCONTRADA);
            List<DireccionParada> pendientes = unicas
                .Where(d => !enCache.TryGetValue(d.Clave, out CoordenadasEnCache fila)
                    || (!CoordenadasGeo.Validas(fila.Latitud, fila.Longitud) && fila.Fecha < limite))
                .Take(Math.Max(0, maximo))
                .ToList();

            var pasada = new EstadoPasada();
            int guardadas = 0;
            foreach (DireccionParada direccion in pendientes)
            {
                Hallazgo hallazgo;
                try
                {
                    hallazgo = await BuscarDireccion(direccion, pasada, soloSiResponde: false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Reparto propio #767] {geocodificador.Fuente} no responde: se deja la geocodificación para la próxima pasada. {ex.Message}", ex));
                    break;
                }
                if (hallazgo == null)
                {
                    continue; // CartoCiudad no contestó y Nominatim no tiene nada: nunca «no encontrada» por un corte.
                }
                await repositorio.Guardar(Fila(direccion.Clave, direccion.Direccion, direccion.CodigoPostal, direccion.Poblacion, hallazgo)).ConfigureAwait(false);
                guardadas++;
            }
            return guardadas;
        }

        /// <summary>
        /// Incidencia 1699: vuelve a buscar, UNA vez cada una, las que puso Nominatim antes de CartoCiudad (Fuente «Nominatim») y las
        /// provisionales (CartoCiudad no contestó), las más antiguas primero y como mucho <paramref name="maximo"/>. Sin CartoCiudad no
        /// hace nada; si CartoCiudad deja de contestar, para (la fila se queda como estaba). Nunca deja una dirección sin coordenadas:
        /// lo que dé la búsqueda nueva, si no el centro del CP; y si ni eso, las coordenadas de antes como aproximadas
        /// (Precision «CodigoPostal»). Se reescribe con Fuente «CartoCiudad» o «NominatimDefinitiva», que ya no se revisan: no hay
        /// bucle. Devuelve cuántas ha reescrito.
        /// </summary>
        public async Task<int> Revisar(int maximo)
        {
            if (primero == null || geocodificador == null || maximo <= 0 || !repositorio.ScriptAplicado())
            {
                return 0;
            }
            List<CoordenadasEnCache> filas = await repositorio.LeerPorFuente(FuentesPorRevisar.ToList(), maximo).ConfigureAwait(false)
                ?? new List<CoordenadasEnCache>();
            var pasada = new EstadoPasada();
            int reescritas = 0;
            foreach (CoordenadasEnCache fila in filas.Take(maximo))
            {
                var direccion = new DireccionParada(fila.Direccion, fila.CodigoPostal, fila.Poblacion);
                Hallazgo hallazgo;
                try
                {
                    hallazgo = await BuscarDireccion(direccion, pasada, soloSiResponde: true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Geocodificación 1699] {geocodificador.Fuente} no responde: la revisión sigue en la próxima pasada. {ex.Message}", ex));
                    break;
                }
                if (hallazgo == null || pasada.PrimeroCaido)
                {
                    break; // CartoCiudad no contesta: la revisión espera a otra noche, sin tocar nada.
                }
                if (hallazgo.Encontrada == null && CoordenadasGeo.Validas(fila.Latitud, fila.Longitud))
                {
                    // Ni la calle ni el centro del CP: se quedan las de antes, pero como aproximadas.
                    hallazgo = new Hallazgo(new ResultadoGeocodificacion { Latitud = fila.Latitud.Value, Longitud = fila.Longitud.Value },
                        ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, hallazgo.Fuente);
                }
                await repositorio.Guardar(Fila(fila.Clave, fila.Direccion, fila.CodigoPostal, fila.Poblacion, hallazgo)).ConfigureAwait(false);
                reescritas++;
            }
            return reescritas;
        }

        /// <summary>Lo encontrado (null = no encontrada), con qué precisión y de qué fuente.</summary>
        private sealed class Hallazgo
        {
            public Hallazgo(ResultadoGeocodificacion encontrada, string precision, string fuente)
            {
                Encontrada = encontrada;
                Precision = precision;
                Fuente = fuente;
            }

            public ResultadoGeocodificacion Encontrada { get; }
            public string Precision { get; }
            public string Fuente { get; }
        }

        /// <summary>Lo que dura una pasada: si CartoCiudad ha dejado de contestar (se avisa a ELMAH una vez y no se le vuelve a llamar).</summary>
        private sealed class EstadoPasada
        {
            public bool PrimeroCaido { get; set; }
        }

        /// <summary>
        /// La búsqueda de una dirección: primero (CartoCiudad), si no Nominatim con la calle, si no el centro del CP (Nominatim), si no
        /// «no encontrada». Null = no apuntar nada: CartoCiudad no contestó y Nominatim no encontró la calle (o, con
        /// <paramref name="soloSiResponde"/>, CartoCiudad no contestó). Lanza si Nominatim no responde.
        /// </summary>
        private async Task<Hallazgo> BuscarDireccion(DireccionParada direccion, EstadoPasada pasada, bool soloSiResponde)
        {
            string calle = DireccionParada.CalleParaBuscar(direccion.Direccion);
            if (calle != null && primero != null && !pasada.PrimeroCaido)
            {
                try
                {
                    ResultadoGeocodificacion deCartoCiudad = await primero.Buscar(calle, direccion.CodigoPostal, direccion.Poblacion).ConfigureAwait(false);
                    if (deCartoCiudad != null)
                    {
                        return new Hallazgo(deCartoCiudad, ResultadoGeocodificacion.PRECISION_DIRECCION, primero.Fuente);
                    }
                }
                catch (Exception ex)
                {
                    pasada.PrimeroCaido = true;
                    ElmahHelper.Log(new Exception($"[Geocodificación 1699] {primero.Fuente} no responde: en esta pasada se usa {geocodificador.Fuente} " +
                        $"y lo que dé se vuelve a buscar de noche. {ex.Message}", ex));
                }
            }
            if (soloSiResponde && pasada.PrimeroCaido)
            {
                return null;
            }
            bool provisional = calle != null && primero != null && pasada.PrimeroCaido;
            string fuente = primero == null ? geocodificador.Fuente
                : geocodificador.Fuente + (provisional ? ResultadoGeocodificacion.SUFIJO_PROVISIONAL : ResultadoGeocodificacion.SUFIJO_DEFINITIVA);
            ResultadoGeocodificacion encontrada = calle == null ? null
                : await geocodificador.Buscar(calle, direccion.CodigoPostal, direccion.Poblacion).ConfigureAwait(false);
            if (encontrada != null)
            {
                return new Hallazgo(encontrada, ResultadoGeocodificacion.PRECISION_DIRECCION, fuente);
            }
            encontrada = await geocodificador.Buscar(null, direccion.CodigoPostal, direccion.Poblacion).ConfigureAwait(false);
            if (encontrada != null)
            {
                return new Hallazgo(encontrada, ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, fuente);
            }
            return provisional ? null : new Hallazgo(null, ResultadoGeocodificacion.PRECISION_NO_ENCONTRADA, fuente);
        }

        private CoordenadasEnCache Fila(string clave, string direccion, string codigoPostal, string poblacion, Hallazgo hallazgo)
            => new CoordenadasEnCache
            {
                Clave = clave,
                Direccion = direccion,
                CodigoPostal = codigoPostal,
                Poblacion = poblacion,
                Latitud = hallazgo.Encontrada?.Latitud,
                Longitud = hallazgo.Encontrada?.Longitud,
                Precision = hallazgo.Precision,
                Fuente = hallazgo.Fuente,
                Fecha = ahora()
            };

        private static IEnumerable<List<string>> Lotes(List<string> claves, int tamano)
        {
            for (int i = 0; i < claves.Count; i += tamano)
            {
                yield return claves.Skip(i).Take(tamano).ToList();
            }
        }
    }
}
