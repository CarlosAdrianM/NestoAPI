using NestoAPI.Infraestructure.Club;
using System;
using System.Globalization;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>El nivel del club con el que se miden los límites del asesor de una clienta de la tienda.</summary>
    public enum NivelLimitesAsesor
    {
        /// <summary>El resto: sin club, club apagado, suspendida o sin saberse.</summary>
        Resto,
        Oro,
        Platino
    }

    /// <summary>Los límites de un nivel (de los parámetros, con los valores aprobados si no hay fila).</summary>
    public class LimitesNivelAsesor
    {
        /// <summary>Preguntas nuevas (conversaciones que empiezan) al día.</summary>
        public int PreguntasDia { get; set; }
        /// <summary>Mensajes seguidos en una conversación; null = sin tope propio.</summary>
        public int? MensajesConversacion { get; set; }
        /// <summary>Días durante los que una conversación se puede retomar (desde su último mensaje).</summary>
        public int DiasRetomar { get; set; }
        /// <summary>Hasta qué parte del gasto del día de los clientes puede preguntar (0,7 = hasta el 70 %).</summary>
        public decimal UmbralGasto { get; set; }
    }

    /// <summary>Los parámetros de los clientes de la tienda (ParametrosUsuario «(defecto)»).</summary>
    public class ParametrosClientesAsesor
    {
        public bool Abierto { get; set; }
        public decimal GastoDiaUsd { get; set; } = ReglaLimitesClientesAsesor.GASTO_DIA_POR_DEFECTO;
        public LimitesNivelAsesor Resto { get; set; } = ReglaLimitesClientesAsesor.PorDefecto(NivelLimitesAsesor.Resto);
        public LimitesNivelAsesor Oro { get; set; } = ReglaLimitesClientesAsesor.PorDefecto(NivelLimitesAsesor.Oro);
        public LimitesNivelAsesor Platino { get; set; } = ReglaLimitesClientesAsesor.PorDefecto(NivelLimitesAsesor.Platino);

        public LimitesNivelAsesor De(NivelLimitesAsesor nivel) =>
            nivel == NivelLimitesAsesor.Platino ? Platino : nivel == NivelLimitesAsesor.Oro ? Oro : Resto;
    }

    /// <summary>Lo que se sabe de quien pregunta y de cómo va el día, para decidir si puede.</summary>
    public class SituacionClienteAsesor
    {
        /// <summary>El nivel vigente del club (null = no se sabe).</summary>
        public NivelVigenteClub Club { get; set; }
        /// <summary>Conversaciones que ha empezado hoy (todas sus fichas no: la ficha del token).</summary>
        public int PreguntasNuevasHoy { get; set; }
        /// <summary>True si la pregunta empieza una conversación.</summary>
        public bool EsNueva { get; set; }
        /// <summary>Los mensajes que ya tiene la conversación que se retoma.</summary>
        public int MensajesConversacion { get; set; }
        /// <summary>El último mensaje de la conversación que se retoma (o cuándo empezó, si no tiene).</summary>
        public DateTime? UltimaActividadConversacion { get; set; }
        public DateTime Ahora { get; set; }
        /// <summary>Lo gastado hoy por las preguntas de los clientes (USD).</summary>
        public decimal GastoClientesHoy { get; set; }
    }

    public class DecisionLimitesAsesor
    {
        public bool Puede { get; set; }
        public NivelLimitesAsesor Nivel { get; set; }
        /// <summary>"" el resto, "Oro" o "Platino".</summary>
        public string NivelClub { get; set; }
        public int TopeDia { get; set; }
        /// <summary>Las que le quedan hoy contando con esta si se contesta.</summary>
        public int PreguntasRestantes { get; set; }
        public string Codigo { get; set; }
        /// <summary>429 los topes; 409 una conversación que ya no se puede retomar.</summary>
        public int Estado { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de los límites del asesor para las clientas de la tienda, según su nivel del club (aprobados por Carlos el 17/12/26):
    /// el resto 5 preguntas nuevas al día, 6 mensajes seguidos en una conversación y conversaciones que se retoman hasta 7 días; Oro 20, 15 y 3
    /// meses (90 días); Platino 50, sin tope propio de mensajes y un año (365 días). Sin club, club apagado, suspendida o nivel sin saberse =
    /// el resto. El gasto del día de los clientes es aparte del de los empleados y se corta por orden: el resto al 70 %, Oro al 90 % y Platino
    /// al 100 %. Solo se limita lo que se pregunta o se retoma; no se borra nada. La seguridad (embarazo, medicación, avisos) no depende del
    /// nivel: va en las reglas de la respuesta, igual para todos.
    /// </summary>
    public static class ReglaLimitesClientesAsesor
    {
        public const string CLAVE_ABIERTO = "Buscador.Asesor.Clientes";
        public const string CLAVE_GASTO_DIA = "Buscador.Asesor.Clientes.GastoDiaUsd";
        public const string PREFIJO_PREGUNTAS_DIA = "Buscador.Asesor.Clientes.PreguntasDia.";
        public const string PREFIJO_MENSAJES = "Buscador.Asesor.Clientes.MensajesConversacion.";
        public const string PREFIJO_DIAS_RETOMAR = "Buscador.Asesor.Clientes.DiasRetomar.";
        public const string PREFIJO_UMBRAL_GASTO = "Buscador.Asesor.Clientes.UmbralGasto.";
        public const decimal GASTO_DIA_POR_DEFECTO = 5m;

        public const string CODIGO_TOPE_DIA = "BUSCADOR_ASESOR_TOPE";
        public const string CODIGO_TOPE_CONVERSACION = "BUSCADOR_ASESOR_TOPE_CONVERSACION";
        public const string CODIGO_CONVERSACION_CADUCADA = "BUSCADOR_ASESOR_CONVERSACION_CADUCADA";
        public const string CODIGO_TOPE_GASTO = "BUSCADOR_ASESOR_TOPE_GASTO";

        public const string MENCION_CLUB = " Las clientas del Club Oro y Platino pueden hacer más preguntas cada día.";
        public const string MENCION_CLUB_GASTO = " Las clientas del Club Oro y Platino tienen preferencia cuando hay muchas consultas.";

        public static string Sufijo(NivelLimitesAsesor nivel) => nivel.ToString();

        public static LimitesNivelAsesor PorDefecto(NivelLimitesAsesor nivel)
        {
            switch (nivel)
            {
                case NivelLimitesAsesor.Platino:
                    return new LimitesNivelAsesor { PreguntasDia = 50, MensajesConversacion = null, DiasRetomar = 365, UmbralGasto = 1.00m };
                case NivelLimitesAsesor.Oro:
                    return new LimitesNivelAsesor { PreguntasDia = 20, MensajesConversacion = 15, DiasRetomar = 90, UmbralGasto = 0.90m };
                default:
                    return new LimitesNivelAsesor { PreguntasDia = 5, MensajesConversacion = 6, DiasRetomar = 7, UmbralGasto = 0.70m };
            }
        }

        /// <summary>Sin fila (o cualquier otra cosa) = cerrado; «Encendido», «Abierto», «Si» o «1» = abierto.</summary>
        public static bool InterpretarAbierto(string valor)
        {
            switch ((valor ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "ENCENDIDO":
                case "ABIERTO":
                case "SI":
                case "SÍ":
                case "1":
                    return true;
                default:
                    return false;
            }
        }

        public static int InterpretarEntero(string valor, int porDefecto) =>
            int.TryParse((valor ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : porDefecto;

        /// <summary>Mensajes por conversación: sin fila, lo de por defecto; «0» o «sin tope» = sin tope propio.</summary>
        public static int? InterpretarMensajes(string valor, int? porDefecto)
        {
            string v = (valor ?? string.Empty).Trim();
            if (v.Length == 0)
            {
                return porDefecto;
            }
            if (v.Equals("sin tope", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? (n == 0 ? (int?)null : n) : porDefecto;
        }

        public static decimal InterpretarDecimal(string valor, decimal porDefecto)
        {
            string v = (valor ?? string.Empty).Trim().Replace(',', '.');
            return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) && d >= 0 ? d : porDefecto;
        }

        /// <summary>El umbral del gasto: admite «0,7» o «70» (por ciento).</summary>
        public static decimal InterpretarUmbral(string valor, decimal porDefecto)
        {
            decimal d = InterpretarDecimal(valor, -1m);
            if (d < 0)
            {
                return porDefecto;
            }
            return d > 1.5m ? d / 100m : d;
        }

        /// <summary>El nivel con el que se mide: solo un nivel SABIDO y con beneficios cuenta; lo demás es el resto. Nunca lanza.</summary>
        public static NivelLimitesAsesor Nivel(NivelVigenteClub club)
        {
            if (club == null || !club.Sabido || club.Suspendido)
            {
                return NivelLimitesAsesor.Resto;
            }
            switch (club.Nivel)
            {
                case NivelClub.Platino:
                    return NivelLimitesAsesor.Platino;
                case NivelClub.Oro:
                    return NivelLimitesAsesor.Oro;
                default:
                    return NivelLimitesAsesor.Resto;
            }
        }

        /// <summary>
        /// ¿Se le habla del club? Solo al resto, solo si el club está en vigor (nivel sabido) y solo si no es ya socia (una suspendida
        /// ya lo conoce).
        /// </summary>
        public static bool MencionarClub(NivelVigenteClub club) => club != null && club.Sabido && club.Nivel == NivelClub.Ninguno;

        private static string TextoNivel(NivelLimitesAsesor nivel) => nivel == NivelLimitesAsesor.Resto ? string.Empty : nivel.ToString();

        private static string Plazo(int dias)
        {
            if (dias >= 365 && dias % 365 == 0) return dias == 365 ? "un año" : (dias / 365) + " años";
            if (dias >= 30 && dias % 30 == 0) return dias == 30 ? "un mes" : (dias / 30) + " meses";
            return dias == 1 ? "un día" : dias + " días";
        }

        public static DecisionLimitesAsesor Decidir(ParametrosClientesAsesor parametros, SituacionClienteAsesor s)
        {
            parametros = parametros ?? new ParametrosClientesAsesor();
            NivelLimitesAsesor nivel = Nivel(s.Club);
            LimitesNivelAsesor limites = parametros.De(nivel) ?? PorDefecto(nivel);
            bool mencionar = MencionarClub(s.Club);
            int usadas = Math.Max(0, s.PreguntasNuevasHoy);
            DecisionLimitesAsesor d = new DecisionLimitesAsesor
            {
                Puede = true,
                Nivel = nivel,
                NivelClub = TextoNivel(nivel),
                TopeDia = limites.PreguntasDia,
                PreguntasRestantes = Math.Max(0, limites.PreguntasDia - usadas - (s.EsNueva ? 1 : 0))
            };

            // El gasto de los clientes, por orden: primero se corta al resto, luego a Oro y lo último a Platino
            if (parametros.GastoDiaUsd <= 0 || s.GastoClientesHoy >= parametros.GastoDiaUsd * limites.UmbralGasto)
            {
                return Negar(d, CODIGO_TOPE_GASTO, 429,
                    "El asesor ha recibido hoy muchas consultas y ahora mismo no puede atender la suya. Mañana volverá a estar disponible; si lo necesita antes, su comercial o nuestras tiendas le atenderán con mucho gusto."
                    + (mencionar ? MENCION_CLUB_GASTO : string.Empty));
            }
            if (s.EsNueva)
            {
                if (usadas >= limites.PreguntasDia)
                {
                    d.PreguntasRestantes = 0;
                    return Negar(d, CODIGO_TOPE_DIA, 429,
                        $"Ya ha hecho hoy sus {limites.PreguntasDia} preguntas al asesor. Mañana podrá hacer más; si lo necesita antes, su comercial o nuestras tiendas le atenderán con mucho gusto."
                        + (mencionar ? MENCION_CLUB : string.Empty));
                }
            }
            else
            {
                if (s.UltimaActividadConversacion.HasValue && s.UltimaActividadConversacion.Value.AddDays(limites.DiasRetomar) < s.Ahora)
                {
                    return Negar(d, CODIGO_CONVERSACION_CADUCADA, 409,
                        $"Esta conversación es de hace más de {Plazo(limites.DiasRetomar)} y ya no se puede retomar. Hágame la pregunta en una conversación nueva, por favor.");
                }
                if (limites.MensajesConversacion.HasValue && s.MensajesConversacion >= limites.MensajesConversacion.Value)
                {
                    return Negar(d, CODIGO_TOPE_CONVERSACION, 429,
                        $"Esta conversación ya tiene {limites.MensajesConversacion.Value} mensajes, el máximo. Para seguir, empiece una conversación nueva, por favor."
                        + (mencionar ? MENCION_CLUB : string.Empty));
                }
            }
            return d;
        }

        private static DecisionLimitesAsesor Negar(DecisionLimitesAsesor d, string codigo, int estado, string mensaje)
        {
            d.Puede = false;
            d.Codigo = codigo;
            d.Estado = estado;
            d.Mensaje = mensaje;
            return d;
        }
    }
}
