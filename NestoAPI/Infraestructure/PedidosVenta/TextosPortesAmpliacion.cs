using System;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Los avisos de que lo nuevo puede llevar portes (Carlos 30/12/26: «hay que informar muy bien al usuario de que eso puede suceder, aunque no
    /// sepamos todavía si va a caber»), en UN solo sitio para que digan lo mismo. Son solo textos: el cálculo de los portes no cambia. Siempre
    /// «tramitado a la agencia», nunca «entregado».
    /// </summary>
    public static class TextosPortesAmpliacion
    {
        /// <summary>La redacción de Carlos (30/12/26) para lo que se saca hoy como urgente.</summary>
        internal const string URGENTE_HOY = "Si Almacén lo saca hoy como urgente y cabe en el mismo bulto, no tendrá coste, pero si no cabe y va en bulto aparte " +
            "sí se le añadirán portes.";

        internal const string SI_CABE_O_NO = URGENTE_HOY + " Si sale otro día, irá en un envío independiente y llevará portes si no llega al mínimo.";

        /// <summary>Ampliar un pedido con la etiqueta ya impresa: solo cabe el pedido nuevo.</summary>
        public const string YA_ETIQUETADO = "No se va a poder ampliar, porque su pedido ya está tramitado a la agencia. Lo nuevo irá en un pedido aparte. " +
            SI_CABE_O_NO;

        /// <summary>Al crear un pedido de un cliente que ya tiene hoy un envío.</summary>
        public static string YaTieneEnvio(int pedidoConEnvio)
            => $"Este cliente ya tiene hoy un envío tramitado a la agencia (pedido {pedidoConEnvio}), así que lo nuevo irá en un pedido aparte. {SI_CABE_O_NO}";

        /// <summary>Ampliar, pasado el corte, un pedido de la lista de hoy que todavía no tiene picking.</summary>
        public static string PickingCerrado(TimeSpan corte, bool recogeEnTienda)
        {
            string inicio = $"El picking de hoy ya está cerrado (son más de las {corte:hh\\:mm}). Lo que añada ya no saldrá hoy con el resto del pedido: " +
                "se servirá el siguiente día de envío";
            // Quien lo recoge en la tienda no paga portes
            return inicio + (recogeEnTienda
                ? ". "
                : $" y llevará sus propios portes si no llega al mínimo. {URGENTE_HOY} ") +
                "¿Quiere añadirlo a este pedido o crear un pedido nuevo con ello?";
        }

        /// <summary>La respuesta cuando elige el pedido nuevo.</summary>
        public static string PedidoNuevoPorPickingCerrado(int pedido, int pedidoNuevo, string productos, bool recogeEnTienda)
            => $"El picking de hoy ya estaba cerrado: {productos} no sale hoy con el pedido {pedido}. Va en el pedido nuevo {pedidoNuevo}, que se servirá el " +
                "siguiente día de envío" + (recogeEnTienda ? "." : " y llevará portes si no llega al mínimo.");

        /// <summary>Al marcar «Sale hoy (urgente)» un pedido cuyo cliente ya tiene hoy un envío.</summary>
        public static string SaleHoy(int envio)
            => $"Si no cabe en el bulto del envío {envio}, saldrá en un envío independiente y llevará portes.";
    }
}
