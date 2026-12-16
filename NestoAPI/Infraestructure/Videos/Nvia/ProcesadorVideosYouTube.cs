using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    /// <summary>Lo que ha hecho una pasada.</summary>
    public class ResultadoVideosYouTube
    {
        public int EnElCanal { get; set; }
        public List<string> Creados { get; } = new List<string>();
        public List<string> SinSubtitulos { get; } = new List<string>();
        public List<string> EnEspera { get; } = new List<string>();
        public List<string> DadosDeBaja { get; } = new List<string>();
        public List<string> DeBajaPeroPublicos { get; } = new List<string>();
        public List<string> ConError { get; } = new List<string>();

        public override string ToString() =>
            $"{EnElCanal} vídeos en el canal. Creados: {Lista(Creados)}. Guardados sin subtítulos: {Lista(SinSubtitulos)}. "
            + $"En espera (sin emitir o sin subtítulos todavía): {Lista(EnEspera)}. Dados de baja por estar en privado: {Lista(DadosDeBaja)}. "
            + $"De baja pero públicos en YouTube: {DeBajaPeroPublicos.Count}. Con error: {Lista(ConError)}.";

        private static string Lista(List<string> ids) => ids.Count == 0 ? "0" : $"{ids.Count} ({string.Join(", ", ids)})";
    }

    /// <summary>
    /// El proceso de NVIA (ConsolaNVIA, GestorTranscripciones) dentro de NestoAPI: recorre el canal ENTERO, crea los vídeos nuevos con
    /// su protocolo y sus productos, y da de baja los que se han puesto en privado.
    ///
    /// <para>Se recorre entero a propósito: así se detecta también un vídeo antiguo que se pone en privado. Los que ya están
    /// guardados no gastan OpenAI.</para>
    /// <para>Un vídeo de baja que es público NO se reactiva solo: FechaBaja no dice si se retiró por privacidad o por decisión de
    /// Dirección (11 vídeos el 08/09/26), y deshacer lo segundo sería grave.</para>
    /// <para>Cada vídeo va por su cuenta: si uno falla no se guarda nada suyo, se registra y la pasada siguiente lo reintenta.</para>
    /// </summary>
    public class ProcesadorVideosYouTube
    {
        internal const string ETIQUETA = "[Vídeos de YouTube]";
        internal const string SIN_SUBTITULOS = "[SIN CAPTIONS DISPONIBLES]";
        internal const int DIAS_ESPERA_SUBTITULOS = 7;

        private readonly IClienteYouTube youtube;
        private readonly IAnalizadorVideos analizador;
        private readonly IBuscadorReferenciasTienda buscador;
        private readonly IRepositorioVideosYouTube repositorio;
        private readonly Func<Video, Task> avisarNuevoProtocolo;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime> ahoraUtc;

        public ProcesadorVideosYouTube(IClienteYouTube youtube, IAnalizadorVideos analizador, IBuscadorReferenciasTienda buscador,
            IRepositorioVideosYouTube repositorio, Func<Video, Task> avisarNuevoProtocolo, Action<Exception> registrar,
            Func<DateTime> ahoraUtc = null)
        {
            this.youtube = youtube;
            this.analizador = analizador;
            this.buscador = buscador;
            this.repositorio = repositorio;
            this.avisarNuevoProtocolo = avisarNuevoProtocolo;
            this.registrar = registrar;
            this.ahoraUtc = ahoraUtc ?? (() => DateTime.UtcNow);
        }

        public async Task<ResultadoVideosYouTube> Procesar()
        {
            Dictionary<string, bool> guardados = await repositorio.LeerGuardados().ConfigureAwait(false);
            List<VideoYouTube> canal = await youtube.LeerCanal().ConfigureAwait(false);
            var resultado = new ResultadoVideosYouTube { EnElCanal = canal.Count };

            foreach (VideoYouTube video in canal)
            {
                try
                {
                    await ProcesarVideo(video, guardados, resultado).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    resultado.ConError.Add(video.VideoId);
                    registrar(new Exception($"{ETIQUETA} Error con el vídeo {video.VideoId} «{video.Titulo}»: {ex.Message}", ex));
                }
            }
            return resultado;
        }

        private async Task ProcesarVideo(VideoYouTube video, Dictionary<string, bool> guardados, ResultadoVideosYouTube resultado)
        {
            bool guardado = guardados.TryGetValue(video.VideoId, out bool vivo);

            if (video.Privacidad == ReglasVideosYouTube.PRIVADO)
            {
                if (vivo)
                {
                    await repositorio.DarDeBaja(video.VideoId).ConfigureAwait(false);
                    resultado.DadosDeBaja.Add(video.VideoId);
                }
                return;
            }
            if (video.Privacidad != ReglasVideosYouTube.PUBLICO)
            {
                return; // Oculto: ni se crea ni se retira.
            }
            if (guardado)
            {
                if (!vivo)
                {
                    resultado.DeBajaPeroPublicos.Add(video.VideoId);
                }
                return;
            }
            if (ReglasVideosYouTube.EsShort(video))
            {
                return;
            }
            if (ReglasVideosYouTube.EstaPendienteDeEmision(video))
            {
                resultado.EnEspera.Add(video.VideoId);
                return;
            }

            string subtitulos = await youtube.LeerSubtitulos(video.VideoId).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(subtitulos))
            {
                if (ReglasVideosYouTube.DebeEsperarSubtitulos(video, ahoraUtc(), DIAS_ESPERA_SUBTITULOS))
                {
                    resultado.EnEspera.Add(video.VideoId);
                    return;
                }
                if (await repositorio.Insertar(CrearFicha(video, SIN_SUBTITULOS, false, string.Empty)).ConfigureAwait(false))
                {
                    resultado.SinSubtitulos.Add(video.VideoId);
                }
                return;
            }

            AnalisisVideo analisis = await analizador.Analizar(video, subtitulos).ConfigureAwait(false);
            Video ficha = CrearFicha(video, subtitulos, analisis.EsUnProtocolo, analisis.Protocolo);
            foreach (ProductoAnalizado producto in await CompletarReferencias(analisis.Productos).ConfigureAwait(false))
            {
                ficha.VideosProductos.Add(new VideoProducto
                {
                    NombreProducto = Recortar(producto.NombreProducto, 255),
                    Referencia = Recortar(producto.Referencia, 100),
                    EnlaceTienda = Recortar(producto.EnlaceTienda, 500),
                    EnlaceVideo = Recortar(producto.EnlaceVideo, 500),
                    TiempoAparicion = Recortar(producto.TiempoAparicion, 50)
                });
            }

            if (!await repositorio.Insertar(ficha).ConfigureAwait(false))
            {
                return;
            }
            resultado.Creados.Add(video.VideoId);

            if (ficha.EsUnProtocolo)
            {
                try
                {
                    await avisarNuevoProtocolo(ficha).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // El vídeo ya está guardado: que falle la push no lo convierte en un error del vídeo.
                    registrar(new Exception($"{ETIQUETA} No se ha podido avisar del protocolo {ficha.Id} ({video.VideoId}): {ex.Message}", ex));
                }
            }
        }

        /// <summary>
        /// Pone a cada producto con enlace la referencia de la tienda. Si el enlace es un listado con varias, añade una copia del
        /// producto por cada una de más. Ninguna referencia se repite.
        /// </summary>
        internal async Task<List<ProductoAnalizado>> CompletarReferencias(List<ProductoAnalizado> productos)
        {
            var resultado = new List<ProductoAnalizado>(productos);
            foreach (ProductoAnalizado producto in productos.Where(p => !string.IsNullOrWhiteSpace(p.EnlaceTienda)))
            {
                List<string> encontradas = await buscador.Buscar(producto.EnlaceTienda).ConfigureAwait(false);
                foreach (string referencia in encontradas)
                {
                    if (resultado.Any(p => p.Referencia == referencia))
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(producto.Referencia))
                    {
                        producto.Referencia = referencia;
                    }
                    else
                    {
                        resultado.Add(new ProductoAnalizado
                        {
                            NombreProducto = producto.NombreProducto,
                            Referencia = referencia,
                            EnlaceTienda = producto.EnlaceTienda,
                            EnlaceVideo = producto.EnlaceVideo,
                            TiempoAparicion = producto.TiempoAparicion
                        });
                    }
                }
            }
            return resultado;
        }

        private static Video CrearFicha(VideoYouTube video, string transcripcion, bool esUnProtocolo, string protocolo) => new Video
        {
            VideoId = video.VideoId,
            Titulo = Recortar(video.Titulo, 255),
            Descripcion = video.Descripcion,
            FechaPublicacion = video.FechaPublicacion,
            Transcripcion = transcripcion,
            EsUnProtocolo = esUnProtocolo,
            Protocolo = protocolo
        };

        /// <summary>A lo que cabe en la columna; vacío = null.</summary>
        private static string Recortar(string texto, int maximo)
        {
            string limpio = texto?.Trim();
            return string.IsNullOrEmpty(limpio) ? null : limpio.Length <= maximo ? limpio : limpio.Substring(0, maximo);
        }
    }
}
