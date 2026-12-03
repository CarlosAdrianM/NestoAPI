namespace NestoAPI.Models
{
    public class Parametros
    {
        public struct Claves
        {
            // Colocar por orden alfabético
            public const string CorreoDefecto = "CorreoDefecto";
            /// <summary>Carlos (28/10/26): qué avisos de pedidos en riesgo (#693) recibe el usuario: Todo | SoloCorreo | SoloCampana | Nada.</summary>
            public const string AvisosPedidosEnRiesgo = "AvisosPedidosEnRiesgo";
            /// <summary>
            /// Sugerencia 1585 (Alberto Sancho, Carlos 03/12/26): DE QUÉ pedidos en riesgo (#693) recibe avisos el usuario, aparte del canal:
            /// Todos (lo de siempre) | SoloMios (solo los pedidos en los que es comercial o que grabó; no los que le llegan por ser jefe de
            /// equipo o Dirección).
            /// </summary>
            public const string AvisosPedidosEnRiesgoAlcance = "AvisosPedidosEnRiesgoAlcance";
            public const string CuentaBancoTarjeta = "CuentaBancoTarjeta";
            /// <summary>NestoAPI#345: días de antelación con los que se giran los recibos
            /// (default 1 si el usuario no tiene el parámetro; p. ej. 5 = estilo eléctricas).</summary>
            public const string DiasAntelacionRemesa = "DiasAntelacionRemesa";
        }
    }
}
