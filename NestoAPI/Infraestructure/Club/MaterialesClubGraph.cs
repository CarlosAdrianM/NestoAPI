using NestoAPI.Infraestructure.Graph;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>
    /// NestoAPI#918 (22/12/26): los materiales de difusión del club en SharePoint por Microsoft Graph (HttpClient, sin SDK), SOLO LECTURA.
    /// Token de aplicación con EL núcleo <see cref="TokenAplicacionGraph"/>. Permiso que necesita: Sites.Selected con «read» sobre el sitio
    /// (ver <see cref="ServicioMaterialesClub.PERMISO_NECESARIO"/>). Pasos: el sitio por su ruta, la biblioteca (la de por defecto o la que
    /// diga Club.MaterialesBiblioteca), los hijos de la carpeta raíz, y de cada mes que interesa sus marcas y lo que hay en cada marca.
    /// </summary>
    public class LectorMaterialesClubGraph : ILectorMaterialesClub
    {
        public const string CLAVE_TENANT = "ClubMaterialesTenant";
        public const string CLAVE_CLIENT_ID = "ClubMaterialesClientId";
        public const string CLAVE_SECRETO = "ClubMaterialesSecreto";
        public const string MOTIVO_SIN_CREDENCIALES = "Faltan las credenciales de Graph en secretos.config (ClubMaterialesTenant/ClientId/Secreto o, " +
            "si no están, las del buzón de Compras: ComprasBuzonTenant/ClientId/Secreto).";
        public const string CAMPOS = "id,name,size,lastModifiedDateTime,folder,file";
        public const int TAMANO_PAGINA = 200;
        public const int MAXIMO_PAGINAS = 10;

        private static readonly HttpClient httpPorDefecto = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        /// <summary>Una instancia por aplicación: así el token se reutiliza entre peticiones.</summary>
        private static readonly ConcurrentDictionary<string, LectorMaterialesClubGraph> instancias =
            new ConcurrentDictionary<string, LectorMaterialesClubGraph>(StringComparer.OrdinalIgnoreCase);

        private readonly HttpClient http;
        private readonly TokenAplicacionGraph tokens;

        public LectorMaterialesClubGraph(CredencialesAppGraph credenciales, string descripcion, HttpClient http = null, Func<DateTime> ahoraUtc = null)
        {
            if (credenciales == null)
            {
                throw new ArgumentNullException(nameof(credenciales));
            }
            this.http = http ?? httpPorDefecto;
            tokens = new TokenAplicacionGraph(credenciales, this.http, ahoraUtc);
            Descripcion = descripcion;
        }

        public string Descripcion { get; }

        /// <summary>
        /// Las claves propias (ClubMateriales*) si están las tres; si no, las de la aplicación del buzón de Compras (#857), que es la que hay
        /// hoy. Null si no hay ninguna de las dos: el servicio lo da por «sin configuración».
        /// </summary>
        public static ILectorMaterialesClub DesdeConfiguracion(Func<string, string> configuracion)
        {
            CredencialesAppGraph propias = CredencialesAppGraph.Leer(configuracion, CLAVE_TENANT, CLAVE_CLIENT_ID, CLAVE_SECRETO);
            CredencialesAppGraph credenciales = propias ?? CredencialesAppGraph.Leer(configuracion, ConfiguracionBuzonCompras.CLAVE_TENANT,
                ConfiguracionBuzonCompras.CLAVE_CLIENT_ID, ConfiguracionBuzonCompras.CLAVE_SECRETO);
            if (credenciales == null)
            {
                return null;
            }
            string descripcion = $"Aplicación {credenciales.ClientId} (claves {(propias != null ? "ClubMateriales*" : "ComprasBuzon*")} de secretos.config)";
            return instancias.GetOrAdd(credenciales.Tenant + "|" + credenciales.ClientId + "|" + credenciales.Secreto.GetHashCode(),
                _ => new LectorMaterialesClubGraph(credenciales, descripcion));
        }

        /// <summary>«https://x.sharepoint.com/sites/abc» → («x.sharepoint.com», «/sites/abc»). Null si no se entiende.</summary>
        internal static (string Host, string Ruta)? PartesSitio(string sitio)
        {
            if (string.IsNullOrWhiteSpace(sitio))
            {
                return null;
            }
            string texto = sitio.Trim();
            if (!texto.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                texto = "https://" + texto;
            }
            if (!Uri.TryCreate(texto, UriKind.Absolute, out Uri uri) || string.IsNullOrEmpty(uri.Host))
            {
                return null;
            }
            string ruta = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
            return (uri.Host, string.IsNullOrEmpty(ruta) ? "/" : ruta);
        }

        /// <summary>Cada trozo de una ruta escapado por separado (los espacios, %20; las barras se quedan).</summary>
        internal static string EscaparRuta(string ruta) =>
            string.Join("/", (ruta ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

        internal static string UrlSitio(string host, string ruta) =>
            $"{TokenAplicacionGraph.URL_GRAPH}/sites/{host}:/{EscaparRuta(ruta)}?$select=id,webUrl";

        internal static string UrlBibliotecaPorDefecto(string sitioId) => $"{TokenAplicacionGraph.URL_GRAPH}/sites/{sitioId}/drive?$select=id,name,webUrl";

        internal static string UrlBibliotecas(string sitioId) => $"{TokenAplicacionGraph.URL_GRAPH}/sites/{sitioId}/drives?$select=id,name,webUrl";

        internal static string UrlHijosRuta(string driveId, string carpeta) =>
            $"{TokenAplicacionGraph.URL_GRAPH}/drives/{driveId}/root:/{EscaparRuta(carpeta)}:/children?$select={CAMPOS}&$top={TAMANO_PAGINA}";

        internal static string UrlHijos(string driveId, string itemId) =>
            $"{TokenAplicacionGraph.URL_GRAPH}/drives/{driveId}/items/{itemId}/children?$select={CAMPOS}&$top={TAMANO_PAGINA}";

        internal static string UrlContenido(string driveId, string itemId) =>
            $"{TokenAplicacionGraph.URL_GRAPH}/drives/{driveId}/items/{itemId}/content";

        /// <summary>La miniatura que genera SharePoint (imágenes, vídeos y PDF): el primer juego, en «small» (96) o «medium» (176).</summary>
        internal static string UrlMiniatura(string driveId, string itemId, TamanoMiniaturaClub tamano) =>
            $"{TokenAplicacionGraph.URL_GRAPH}/drives/{driveId}/items/{itemId}/thumbnails/0/{(tamano == TamanoMiniaturaClub.Mediana ? "medium" : "small")}/content";

        /// <summary>Para no meter en una URL un id que no sea de Graph (los ids de drive e item son «b!…» y alfanuméricos).</summary>
        internal static bool IdValido(string id) =>
            !string.IsNullOrWhiteSpace(id) && id.Length <= 300 && id.All(c => char.IsLetterOrDigit(c) || c == '!' || c == '-' || c == '_' || c == ',' || c == '.');

        private class FalloGraph : Exception
        {
            public FalloGraph(EstadoLecturaMaterialesClub estado, string motivo, int? http) : base(motivo)
            {
                Estado = estado;
                Http = http;
            }

            public EstadoLecturaMaterialesClub Estado { get; }
            public int? Http { get; }
        }

        private static EstadoLecturaMaterialesClub EstadoDe(HttpStatusCode codigo) =>
            codigo == HttpStatusCode.Unauthorized || codigo == HttpStatusCode.Forbidden ? EstadoLecturaMaterialesClub.SinPermiso
            : codigo == HttpStatusCode.NotFound ? EstadoLecturaMaterialesClub.NoEncontrado
            : EstadoLecturaMaterialesClub.Error;

        /// <summary>Un GET de JSON (solo lectura). Lanza <see cref="FalloGraph"/> con el estado si Graph no contesta 2xx.</summary>
        private async Task<JObject> Get(string url, string bearer, string queSeBusca)
        {
            using (var peticion = new HttpRequestMessage(HttpMethod.Get, url))
            {
                peticion.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                using (HttpResponseMessage respuesta = await http.SendAsync(peticion).ConfigureAwait(false))
                {
                    string cuerpo = respuesta.Content == null ? null : await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!respuesta.IsSuccessStatusCode)
                    {
                        if (respuesta.StatusCode == HttpStatusCode.Unauthorized)
                        {
                            tokens.Invalidar();
                        }
                        EstadoLecturaMaterialesClub estado = EstadoDe(respuesta.StatusCode);
                        string explicacion = estado == EstadoLecturaMaterialesClub.SinPermiso
                            ? "la aplicación no tiene permiso de lectura sobre el sitio (Sites.Selected con «read»)"
                            : estado == EstadoLecturaMaterialesClub.NoEncontrado ? "no se encuentra " + queSeBusca : "error al leer " + queSeBusca;
                        throw new FalloGraph(estado, $"Graph ha contestado {(int)respuesta.StatusCode} ({respuesta.StatusCode}): {explicacion}. " +
                            TokenAplicacionGraph.Recortar(cuerpo, 300), (int)respuesta.StatusCode);
                    }
                    return JObject.Parse(cuerpo ?? "{}");
                }
            }
        }

        /// <summary>Todos los elementos de una colección, siguiendo @odata.nextLink (como mucho <see cref="MAXIMO_PAGINAS"/>).</summary>
        private async Task<List<JToken>> GetTodos(string url, string bearer, string queSeBusca)
        {
            var todos = new List<JToken>();
            string actual = url;
            for (int pagina = 0; pagina < MAXIMO_PAGINAS && !string.IsNullOrEmpty(actual); pagina++)
            {
                JObject json = await Get(actual, bearer, queSeBusca).ConfigureAwait(false);
                if (json["value"] is JArray valores)
                {
                    todos.AddRange(valores);
                }
                actual = (string)json["@odata.nextLink"];
            }
            return todos;
        }

        internal static ElementoMaterialClub Convertir(JToken item, string rutaPadre)
        {
            string nombre = ((string)item?["name"])?.Trim();
            if (string.IsNullOrEmpty(nombre))
            {
                return null;
            }
            DateTime? modificado = null;
            JToken fecha = item["lastModifiedDateTime"];
            if (fecha != null && fecha.Type == JTokenType.Date)
            {
                modificado = ((DateTime)fecha).ToUniversalTime().ToLocalTime();
            }
            else if (fecha != null && DateTimeOffset.TryParse((string)fecha, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dto))
            {
                modificado = dto.UtcDateTime.ToLocalTime();
            }
            return new ElementoMaterialClub
            {
                Id = (string)item["id"],
                Nombre = nombre,
                Ruta = string.IsNullOrEmpty(rutaPadre) ? nombre : rutaPadre + "/" + nombre,
                EsCarpeta = item["folder"] != null && item["folder"].Type != JTokenType.Null,
                Tamano = (long?)item["size"] ?? 0,
                Modificado = modificado
            };
        }

        public async Task<LecturaMaterialesClub> Leer(UbicacionMaterialesClub ubicacion, Func<string, bool> leerMes)
        {
            var partes = PartesSitio(ubicacion?.Sitio);
            if (partes == null)
            {
                return LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.NoEncontrado, $"No se entiende la dirección del sitio «{ubicacion?.Sitio}» (Club.MaterialesSitio).");
            }
            string bearer;
            try
            {
                bearer = await tokens.Obtener().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "No se ha podido obtener el token de Graph: " + ex.Message);
            }
            try
            {
                JObject sitio = await Get(UrlSitio(partes.Value.Host, partes.Value.Ruta), bearer, $"el sitio «{ubicacion.Sitio}»").ConfigureAwait(false);
                string sitioId = (string)sitio["id"];
                if (!IdValido(sitioId))
                {
                    return LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "Graph no ha devuelto el id del sitio.");
                }
                string driveId = await Biblioteca(sitioId, ubicacion.Biblioteca, bearer).ConfigureAwait(false);
                var lectura = new LecturaMaterialesClub { Estado = EstadoLecturaMaterialesClub.Ok, DriveId = driveId };
                List<JToken> raiz = await GetTodos(UrlHijosRuta(driveId, ubicacion.Carpeta), bearer, $"la carpeta «{ubicacion.Carpeta}»").ConfigureAwait(false);
                foreach (JToken itemMes in raiz)
                {
                    ElementoMaterialClub mes = Convertir(itemMes, null);
                    if (mes == null)
                    {
                        continue;
                    }
                    lectura.Elementos.Add(mes);
                    if (!mes.EsCarpeta || !IdValido(mes.Id) || leerMes == null || !leerMes(mes.Nombre))
                    {
                        continue;
                    }
                    List<JToken> marcas = await GetTodos(UrlHijos(driveId, mes.Id), bearer, $"la carpeta «{mes.Ruta}»").ConfigureAwait(false);
                    foreach (JToken itemMarca in marcas)
                    {
                        ElementoMaterialClub marca = Convertir(itemMarca, mes.Ruta);
                        if (marca == null)
                        {
                            continue;
                        }
                        lectura.Elementos.Add(marca);
                        if (!marca.EsCarpeta || !IdValido(marca.Id))
                        {
                            continue;
                        }
                        List<JToken> ficheros = await GetTodos(UrlHijos(driveId, marca.Id), bearer, $"la carpeta «{marca.Ruta}»").ConfigureAwait(false);
                        lectura.Elementos.AddRange(ficheros.Select(f => Convertir(f, marca.Ruta)).Where(f => f != null));
                    }
                }
                lectura.LeidoUtc = DateTime.UtcNow;
                return lectura;
            }
            catch (FalloGraph fallo)
            {
                return LecturaMaterialesClub.Fallo(fallo.Estado, fallo.Message, fallo.Http);
            }
            catch (Exception ex)
            {
                return LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "No se ha podido leer SharePoint: " + ex.Message);
            }
        }

        /// <summary>La biblioteca: sin nombre, la de documentos por defecto del sitio; con nombre, la que se llama así o cuya dirección acaba así.</summary>
        private async Task<string> Biblioteca(string sitioId, string biblioteca, string bearer)
        {
            if (string.IsNullOrWhiteSpace(biblioteca))
            {
                JObject drive = await Get(UrlBibliotecaPorDefecto(sitioId), bearer, "la biblioteca de documentos del sitio").ConfigureAwait(false);
                string id = (string)drive["id"];
                if (!IdValido(id))
                {
                    throw new FalloGraph(EstadoLecturaMaterialesClub.Error, "Graph no ha devuelto el id de la biblioteca.", null);
                }
                return id;
            }
            List<JToken> drives = await GetTodos(UrlBibliotecas(sitioId), bearer, "las bibliotecas del sitio").ConfigureAwait(false);
            string buscada = ReglaMaterialesClub.Normalizar(biblioteca);
            JToken encontrada = drives.FirstOrDefault(d => ReglaMaterialesClub.Normalizar((string)d["name"]) == buscada
                || ReglaMaterialesClub.Normalizar(UltimoTrozo((string)d["webUrl"])) == buscada);
            string driveId = (string)encontrada?["id"];
            if (!IdValido(driveId))
            {
                throw new FalloGraph(EstadoLecturaMaterialesClub.NoEncontrado, $"No se encuentra la biblioteca «{biblioteca}» en el sitio (Club.MaterialesBiblioteca).", null);
            }
            return driveId;
        }

        private static string UltimoTrozo(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }
            string limpia = Uri.UnescapeDataString(url).TrimEnd('/');
            int barra = limpia.LastIndexOf('/');
            return barra < 0 ? limpia : limpia.Substring(barra + 1);
        }

        public Task<DescargaMaterialClub> Descargar(string driveId, string id) => Bajar(driveId, id, UrlContenido(driveId, id));

        public Task<DescargaMaterialClub> Miniatura(string driveId, string id, TamanoMiniaturaClub tamano) =>
            Bajar(driveId, id, UrlMiniatura(driveId, id, tamano));

        private async Task<DescargaMaterialClub> Bajar(string driveId, string id, string url)
        {
            if (!IdValido(driveId) || !IdValido(id))
            {
                return new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.NoEncontrado, Motivo = "Id de biblioteca o de fichero no válido." };
            }
            HttpResponseMessage respuesta = null;
            try
            {
                string bearer = await tokens.Obtener().ConfigureAwait(false);
                using (var peticion = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    peticion.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                    // Graph contesta 302 a una dirección de descarga ya firmada; HttpClient la sigue (y no le manda el token).
                    respuesta = await http.SendAsync(peticion, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                }
                if (!respuesta.IsSuccessStatusCode || respuesta.Content == null)
                {
                    if (respuesta.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        tokens.Invalidar();
                    }
                    var fallo = new DescargaMaterialClub
                    {
                        Estado = EstadoDe(respuesta.StatusCode),
                        Http = (int)respuesta.StatusCode,
                        Motivo = $"Graph ha contestado {(int)respuesta.StatusCode} ({respuesta.StatusCode}) al descargar."
                    };
                    respuesta.Dispose();
                    return fallo;
                }
                return new DescargaMaterialClub
                {
                    Estado = EstadoLecturaMaterialesClub.Ok,
                    Http = (int)respuesta.StatusCode,
                    Contenido = await respuesta.Content.ReadAsStreamAsync().ConfigureAwait(false),
                    Tamano = respuesta.Content.Headers.ContentLength,
                    Mime = respuesta.Content.Headers.ContentType?.MediaType,
                    Recurso = respuesta
                };
            }
            catch (Exception ex)
            {
                respuesta?.Dispose();
                return new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.Error, Motivo = "No se ha podido descargar: " + ex.Message };
            }
        }
    }
}
