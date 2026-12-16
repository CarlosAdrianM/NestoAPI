using System;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    /// <summary>Un vídeo del canal tal y como lo devuelve YouTube (videos.list).</summary>
    public class VideoYouTube
    {
        public string VideoId { get; set; }
        public string Titulo { get; set; }
        public string Descripcion { get; set; }
        /// <summary>En UTC. En un directo pasa a ser la fecha de emisión.</summary>
        public DateTime FechaPublicacion { get; set; }
        /// <summary>public, unlisted o private.</summary>
        public string Privacidad { get; set; }
        /// <summary>none, upcoming o live.</summary>
        public string EstadoDirecto { get; set; }
    }

    /// <summary>Qué vídeos del canal se crean y cuándo. Son las reglas que tenía NVIA (ConsolaNVIA), sin cambios.</summary>
    public static class ReglasVideosYouTube
    {
        public const string PUBLICO = "public";
        public const string PRIVADO = "private";

        /// <summary>
        /// Directo o estreno que todavía no ha terminado de emitirse. No se crea hasta entonces: antes no tiene subtítulos, y el
        /// título, la fecha y la descripción pueden cambiar. Una vez emitido, YouTube lo devuelve como «none».
        /// </summary>
        public static bool EstaPendienteDeEmision(VideoYouTube video) =>
            video.EstadoDirecto == "upcoming" || video.EstadoDirecto == "live";

        /// <summary>Lleva #Shorts en el título o en la descripción. Los Shorts no se crean.</summary>
        public static bool EsShort(VideoYouTube video) =>
            Regex.IsMatch($"{video.Titulo}\n{video.Descripcion}", @"#shorts\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// Un vídeo SIN subtítulos publicado hace menos de <paramref name="diasEspera"/> días: los automáticos pueden tardar horas,
        /// así que no se crea todavía y la pasada siguiente lo vuelve a encontrar como nuevo.
        /// </summary>
        public static bool DebeEsperarSubtitulos(VideoYouTube video, DateTime ahoraUtc, int diasEspera) =>
            ahoraUtc - video.FechaPublicacion < TimeSpan.FromDays(diasEspera);
    }
}
