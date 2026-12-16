using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Services;
using Google.Apis.YouTube.v3;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    public interface IClienteYouTube
    {
        /// <summary>Todos los vídeos del canal (también ocultos y privados), del más antiguo al más nuevo.</summary>
        Task<List<VideoYouTube>> LeerCanal();

        /// <summary>El texto de la primera pista de subtítulos que traiga algo, o null si ninguna sirve.</summary>
        Task<string> LeerSubtitulos(string videoId);
    }

    /// <summary>
    /// YouTube Data API v3 con el refresh token del canal: no hay navegador ni fichero de token en el servidor. El access token se
    /// pide en memoria en cada pasada. Las tres claves van en secretos.config: <see cref="CLAVE_CLIENT_ID"/>,
    /// <see cref="CLAVE_CLIENT_SECRET"/> y <see cref="CLAVE_REFRESH_TOKEN"/>.
    /// </summary>
    public sealed class ClienteYouTube : IClienteYouTube, IDisposable
    {
        public const string CLAVE_CLIENT_ID = "YouTube:ClientId";
        public const string CLAVE_CLIENT_SECRET = "YouTube:ClientSecret";
        public const string CLAVE_REFRESH_TOKEN = "YouTube:RefreshToken";
        internal const string CANAL = "UCPu0e7gg8bbBXL1eKjyrasg";
        private const int TAMANNO_PAGINA = 50;

        private readonly YouTubeService servicio;

        public ClienteYouTube() : this(Leer(CLAVE_CLIENT_ID), Leer(CLAVE_CLIENT_SECRET), Leer(CLAVE_REFRESH_TOKEN))
        {
        }

        internal ClienteYouTube(string clientId, string clientSecret, string refreshToken)
        {
            var flujo = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
            {
                ClientSecrets = new ClientSecrets { ClientId = clientId, ClientSecret = clientSecret }
            });
            servicio = new YouTubeService(new BaseClientService.Initializer
            {
                HttpClientInitializer = new UserCredential(flujo, "nvia", new TokenResponse { RefreshToken = refreshToken }),
                ApplicationName = "NVIA"
            });
        }

        private static string Leer(string clave)
        {
            string valor = ConfigurationManager.AppSettings[clave];
            return string.IsNullOrWhiteSpace(valor)
                ? throw new InvalidOperationException($"Falta la clave «{clave}» en secretos.config.")
                : valor.Trim();
        }

        public async Task<List<VideoYouTube>> LeerCanal()
        {
            // La lista de subidas del canal es su id con «UU» en vez de «UC». Incluye los programados y cuesta 1 unidad de cuota
            // por página (search.list cuesta 100).
            var ids = new List<string>();
            PlaylistItemsResource.ListRequest peticion = servicio.PlaylistItems.List("snippet");
            peticion.PlaylistId = "UU" + CANAL.Substring(2);
            peticion.MaxResults = TAMANNO_PAGINA;
            do
            {
                var pagina = await peticion.ExecuteAsync().ConfigureAwait(false);
                ids.AddRange(pagina.Items.Select(i => i.Snippet.ResourceId.VideoId));
                peticion.PageToken = pagina.NextPageToken;
            } while (!string.IsNullOrEmpty(peticion.PageToken));

            ids = ids.Distinct().ToList();
            var videos = new List<VideoYouTube>();
            for (int i = 0; i < ids.Count; i += TAMANNO_PAGINA)
            {
                VideosResource.ListRequest detalle = servicio.Videos.List("snippet,status");
                detalle.Id = string.Join(",", ids.Skip(i).Take(TAMANNO_PAGINA));
                var respuesta = await detalle.ExecuteAsync().ConfigureAwait(false);
                videos.AddRange(respuesta.Items.Select(v => new VideoYouTube
                {
                    VideoId = v.Id,
                    Titulo = v.Snippet.Title ?? string.Empty,
                    Descripcion = v.Snippet.Description ?? string.Empty,
                    FechaPublicacion = v.Snippet.PublishedAtDateTimeOffset?.UtcDateTime ?? DateTime.UtcNow,
                    Privacidad = v.Status?.PrivacyStatus,
                    EstadoDirecto = v.Snippet.LiveBroadcastContent ?? "none"
                }));
            }
            return videos.OrderBy(v => v.FechaPublicacion).ToList();
        }

        public async Task<string> LeerSubtitulos(string videoId)
        {
            // Un vídeo puede tener varias pistas (manual, automática, idiomas) y alguna baja vacía, pero es UN vídeo: una fila.
            var pistas = await servicio.Captions.List("snippet", videoId).ExecuteAsync().ConfigureAwait(false);
            foreach (var pista in pistas.Items)
            {
                using (Stream contenido = await servicio.Captions.Download(pista.Id).ExecuteAsStreamAsync().ConfigureAwait(false))
                using (var lector = new StreamReader(contenido))
                {
                    string texto = await lector.ReadToEndAsync().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(texto))
                    {
                        return texto;
                    }
                }
            }
            return null;
        }

        public void Dispose() => servicio.Dispose();
    }
}
