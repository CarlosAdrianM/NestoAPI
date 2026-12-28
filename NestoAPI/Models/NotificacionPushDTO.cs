using Newtonsoft.Json;
using System.Collections.Generic;

namespace NestoAPI.Models
{
    public class NotificacionPushDTO
    {
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
        public string Tipo { get; set; }
        public Dictionary<string, string> Datos { get; set; }
        /// <summary>
        /// Novedad 1797: a quién va por ser quien es (el que preparó la reposición) y no por su grupo: lo recibe aunque haya pedido no recibir
        /// los de este tipo (<see cref="Infraestructure.Notificaciones.ReglaAvisosSilenciados"/>). No sale en ningún JSON.
        /// </summary>
        [JsonIgnore]
        public List<string> PorSuNombre { get; set; }
    }
}
