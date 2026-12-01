using System.Collections.Generic;

namespace NestoAPI.Models
{
    /// <summary>
    /// Incidencia 1534 (Carlos 01/12/26): POST api/PedidosVenta/{empresa}/{pedido}/EnviarValoradoAFacturacion.
    /// Ensayo = true: no envía, dice si se puede y a quién. Ensayo = false: lo envía; si la ficha dice «sin valorar» exige Confirmado.
    /// </summary>
    public class EnvioValoradoFacturacionDTO
    {
        public bool Ensayo { get; set; }
        public bool Confirmado { get; set; }
    }

    public class ResultadoValoradoFacturacionDTO
    {
        /// <summary>¿Se puede mandar el pedido con precios al correo de facturación del cliente?</summary>
        public bool SePuede { get; set; }
        /// <summary>Por qué no (de usted). Null si se puede.</summary>
        public string Motivo { get; set; }
        /// <summary>La casilla «Albarán valorado» de la ficha del contacto del pedido.</summary>
        public bool AlbaranValorado { get; set; }
        /// <summary>true si la ficha dice «sin valorar»: para enviar hay que mandar Confirmado = true.</summary>
        public bool NecesitaConfirmacion { get; set; }
        /// <summary>Los correos de las personas de contacto con cargo 22 (factura por correo) del contacto del pedido.</summary>
        public List<string> Destinatarios { get; set; } = new List<string>();
        public string NombreContacto { get; set; }
        /// <summary>El aviso que hay que enseñar antes de confirmar (null si la ficha es «valorado»).</summary>
        public string Aviso { get; set; }
        /// <summary>true si el correo ha salido (nunca en el ensayo).</summary>
        public bool Enviado { get; set; }
        /// <summary>El nombre del PDF que va adjunto (solo si se ha enviado).</summary>
        public string Adjunto { get; set; }
        public string Mensaje { get; set; }
    }
}
