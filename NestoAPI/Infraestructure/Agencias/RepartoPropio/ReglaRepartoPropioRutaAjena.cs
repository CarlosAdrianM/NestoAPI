using Newtonsoft.Json;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Qué hacer al tramitar o imprimir por Reparto propio según la ruta del pedido (<see cref="ReglaRepartoPropioRutaAjena.Decidir"/>).</summary>
    public enum DecisionRutaAjena
    {
        /// <summary>Se sigue como siempre (otra agencia, ruta propia, sin ruta, el cliente no sabe preguntar o el usuario ya ha confirmado).</summary>
        Seguir,
        /// <summary>409 REPARTO_PROPIO_RUTA_AJENA: no se ha tocado nada; se repite con ConfirmarRutaAjena.</summary>
        Preguntar
    }

    /// <summary>Los <c>details</c> del 409 REPARTO_PROPIO_RUTA_AJENA.</summary>
    public class DetallesRutaAjenaDTO
    {
        public int Envio { get; set; }
        public int Pedido { get; set; }
        public string Ruta { get; set; }
        /// <summary>Siempre true: Sí → repetir la misma llamada con ConfirmarRutaAjena = true.</summary>
        [JsonProperty("puedeConfirmar")]
        public bool PuedeConfirmar { get; set; }
    }

    /// <summary>
    /// Sugerencia 1773 (Alfredo; Carlos 23/12/26: «avisar y dejar seguir»). El 16/12/26 se imprimió la etiqueta del reparto propio (que ya
    /// deja el envío tramitado) del pedido 933064, de una ruta que no es nuestra; salió por otra agencia y el envío 252439 se quedó tramitado
    /// sin cargarse nunca, en «Retrasados». LA REGLA, pura: qué rutas son nuestras lo dice <see cref="RutasRepartoPropio.EsRutaPropia"/>.
    /// </summary>
    public static class ReglaRepartoPropioRutaAjena
    {
        public const string CODIGO = "REPARTO_PROPIO_RUTA_AJENA";
        /// <summary>Tabla de la fila de dbo.Modificaciones que queda al confirmar.</summary>
        public const string TABLA_RASTRO = "RepartoPropioRutaAjena";

        /// <summary>¿Va por la agencia 14 un pedido con una ruta que no es del reparto propio? Sin ruta no se sabe: no.</summary>
        public static bool EsRutaAjena(int agencia, string ruta)
            => ReembolsoRepartoPropio.EsAgenciaRepartoPropio(agencia) && !string.IsNullOrWhiteSpace(ruta) && !RutasRepartoPropio.EsRutaPropia(ruta.Trim());

        /// <param name="avisa">AvisaRutaAjena: el cliente sabe preguntar. Sin él (versiones anteriores), todo como siempre.</param>
        /// <param name="confirmar">ConfirmarRutaAjena: el usuario ha visto el aviso y quiere seguir.</param>
        public static DecisionRutaAjena Decidir(int agencia, string ruta, bool avisa, bool confirmar)
            => avisa && !confirmar && EsRutaAjena(agencia, ruta) ? DecisionRutaAjena.Preguntar : DecisionRutaAjena.Seguir;

        public static string Mensaje(int pedido, string ruta)
            => $"El pedido {pedido} va por la ruta {ruta?.Trim()}, que no es del reparto propio. Si lo tramita por Reparto propio lo tendrá que cargar " +
               "el repartidor en la furgoneta. ¿Quiere seguir?";

        /// <summary>El 409, con el mismo sobre que PACKING_INCOMPLETO.</summary>
        public static Conflicto409ConCodigoDTO Conflicto(int envio, int pedido, string ruta)
            => Conflicto409ConCodigoDTO.De(CODIGO, Mensaje(pedido, ruta),
                new DetallesRutaAjenaDTO { Envio = envio, Pedido = pedido, Ruta = ruta?.Trim(), PuedeConfirmar = true });

        /// <summary>El «Nuevo» del rastro: {"Pedido":933064,"Ruta":"00"}.</summary>
        public static string RastroJson(int pedido, string ruta)
            => JsonConvert.SerializeObject(new { Pedido = pedido, Ruta = ruta?.Trim() });
    }
}
