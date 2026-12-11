using System.Collections.Generic;

namespace NestoAPI.Models
{
    public class RespuestaModificacionPedidoDTO
    {
        public List<AvisoPedidoDTO> Avisos { get; set; } = new List<AvisoPedidoDTO>();
        /// <summary>Nesto#588: «fechas futuras» del pedido tal como ha quedado (la regla de la lista); null = no se ha podido calcular.</summary>
        public bool? tieneFechasFuturas { get; set; }
        /// <summary>NestoAPI#873: la versión del pedido tal como ha quedado, para seguir guardando sin recargar. Null si no se ha podido calcular.</summary>
        public string Version { get; set; }
        /// <summary>
        /// NestoAPI#873 (ampliación): con «?devolverPedido=true», el pedido tal como ha quedado (el del GET, con los Nº de orden de
        /// las líneas nuevas) y, en su Version, la misma que <see cref="Version"/>, leídos de forma coherente. Null si no se pide o no
        /// se ha podido leer (el cliente hace lo de antes). No viaja si es null.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public NestoAPI.Models.PedidosVenta.PedidoVentaDTO Pedido { get; set; }
        /// <summary>
        /// Caso 931007: con AmpliacionEnPreparacion = «PedidoNuevo», el número del pedido nuevo que ha creado la API con lo añadido (el aviso
        /// AmpliacionEnPedidoNuevo lo explica). No viaja si es null.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? PedidoNuevo { get; set; }
        /// <summary>
        /// Carlos 04/12/26 (aditivo): como <see cref="NestoAPI.Models.PedidosVenta.PedidoVentaDTO.UltimaModificacion"/>, la del pedido tal como ha
        /// quedado (la de este guardado, si puso quién y cuándo), para que el cliente la devuelva en el siguiente PUT. No viaja si es null.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public System.DateTime? UltimaModificacion { get; set; }
        /// <summary>
        /// NestoAPI#538 (aditivo): true si el PUT, con SiQuedaSinLineas = «Borrar», ha borrado el pedido que se quedaba sin líneas. No viaja si
        /// es null.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? PedidoBorrado { get; set; }
    }

    public class AvisoPedidoDTO
    {
        public string Tipo { get; set; }
        public string Mensaje { get; set; }
        public object Datos { get; set; }
    }

    public class AvisoEtiquetaPendienteDTO
    {
        public int EtiquetaId { get; set; }
        public DireccionDTO DireccionActual { get; set; }
        public DireccionDTO DireccionNuevoContacto { get; set; }
    }

    public class DireccionDTO
    {
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
    }
}
