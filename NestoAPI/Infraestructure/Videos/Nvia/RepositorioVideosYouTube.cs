using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    public interface IRepositorioVideosYouTube
    {
        /// <summary>Id de YouTube → true si le queda alguna ficha viva (puede haber duplicados), false si está de baja.</summary>
        Task<Dictionary<string, bool>> LeerGuardados();

        Task DarDeBaja(string videoIdYouTube);

        /// <summary>Guarda el vídeo con sus productos, todo o nada. False si ya existía (no se toca).</summary>
        Task<bool> Insertar(Video video);
    }

    /// <summary>Un contexto por operación: si un vídeo falla al guardar, no arrastra a los siguientes.</summary>
    public class RepositorioVideosYouTube : IRepositorioVideosYouTube
    {
        public async Task<Dictionary<string, bool>> LeerGuardados()
        {
            using (var db = new NVEntities())
            {
                var filas = await db.Videos.Where(v => v.VideoId != null)
                    .Select(v => new { v.VideoId, Vivo = v.FechaBaja == null })
                    .ToListAsync().ConfigureAwait(false);
                // Ordinal: los ids de YouTube distinguen mayúsculas.
                return filas.GroupBy(f => f.VideoId.Trim(), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Any(f => f.Vivo), StringComparer.Ordinal);
            }
        }

        public async Task DarDeBaja(string videoIdYouTube)
        {
            using (var db = new NVEntities())
            {
                List<Video> vivos = await db.Videos.Where(v => v.VideoId == videoIdYouTube && v.FechaBaja == null)
                    .ToListAsync().ConfigureAwait(false);
                foreach (Video video in vivos.Where(v => v.VideoId.Trim() == videoIdYouTube))
                {
                    video.FechaBaja = DateTime.Now;
                }
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }
        }

        public async Task<bool> Insertar(Video video)
        {
            using (var db = new NVEntities())
            {
                // Se vuelve a mirar justo antes: OpenAI tarda minutos y alguien puede haber lanzado NVIA a mano mientras tanto.
                List<string> iguales = await db.Videos.Where(v => v.VideoId == video.VideoId).Select(v => v.VideoId)
                    .ToListAsync().ConfigureAwait(false);
                if (iguales.Any(id => id.Trim() == video.VideoId))
                {
                    return false;
                }
                _ = db.Videos.Add(video);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                return true;
            }
        }
    }
}
