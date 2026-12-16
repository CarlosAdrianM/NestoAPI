using NestoAPI.Models;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    /// <summary>La push de «Nuevo protocolo disponible», la misma desde el job y desde POST api/Notificaciones/NuevoProtocolo.</summary>
    public static class NotificacionNuevoProtocolo
    {
        public static NotificacionPushDTO Crear(string titulo, int? videoId, string imagenUrl)
        {
            var notificacion = new NotificacionPushDTO
            {
                Titulo = "Nuevo protocolo disponible",
                Cuerpo = titulo,
                Datos = new Dictionary<string, string> { { "tipo", "protocolo" } }
            };
            if (videoId.HasValue)
            {
                notificacion.Datos["videoId"] = videoId.Value.ToString();
            }
            if (!string.IsNullOrWhiteSpace(imagenUrl))
            {
                notificacion.Datos["imagenUrl"] = imagenUrl;
            }
            return notificacion;
        }
    }
}
