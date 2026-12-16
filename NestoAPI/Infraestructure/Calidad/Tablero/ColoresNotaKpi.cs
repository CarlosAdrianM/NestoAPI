using NestoAPI.Infraestructure.Calidad.Encuestas;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    /// <summary>
    /// Los dos juegos de color de UNA nota: intenso (marcas con letra blanca, puntos del gráfico, botones) y suave (fondo claro con texto oscuro,
    /// para celdas y etiquetas).
    /// </summary>
    public sealed class ColorNotaKpi
    {
        internal ColorNotaKpi(string intenso, string fondo, string texto)
        {
            Intenso = intenso;
            Fondo = fondo;
            Texto = texto;
        }

        /// <summary>Fondo de las marcas y botones; la letra encima, <see cref="ColoresNotaKpi.BLANCO"/>.</summary>
        public string Intenso { get; }
        /// <summary>Fondo claro de celdas y etiquetas.</summary>
        public string Fondo { get; }
        /// <summary>Texto oscuro sobre <see cref="Fondo"/>.</summary>
        public string Texto { get; }
    }

    /// <summary>
    /// EL COLOR de cada nota (Carlos 16/12/26): la mejor verde, la peor roja; Mal = rojo, Regular = naranja, Bien = azul, Excelente = verde. El
    /// gris, solo para «sin nota», «sin umbral» y lo provisional. Es la ÚNICA fuente de esos colores en la API: el correo semanal de calidad, el
    /// correo diario de rapports (cobertura de cartera) y las encuestas los cogen de aquí. Nesto tiene su copia (otro repositorio, en
    /// Modulos/Cajas, ColoresNotaKpi) con los mismos valores.
    /// <para>El color nunca va solo: siempre con el texto o la letra de la nota. Contraste AA (4,5:1) comprobado en los tests: blanco sobre el
    /// intenso y el texto sobre el fondo suave. El naranja de partida (#C75300) daba 4,50 justo: se oscurece a #BF5000 (4,8).</para>
    /// </summary>
    public static class ColoresNotaKpi
    {
        public const string BLANCO = "#FFFFFF";

        public const string MAL_INTENSO = "#C62828";
        public const string MAL_FONDO = "#F8D7DA";
        public const string MAL_TEXTO = "#842029";

        public const string REGULAR_INTENSO = "#BF5000";
        public const string REGULAR_FONDO = "#FFE5D0";
        public const string REGULAR_TEXTO = "#7A3E00";

        public const string BIEN_INTENSO = "#1565C0";
        public const string BIEN_FONDO = "#CFE2FF";
        public const string BIEN_TEXTO = "#084298";

        public const string EXCELENTE_INTENSO = "#2E7D32";
        public const string EXCELENTE_FONDO = "#D1E7DD";
        public const string EXCELENTE_TEXTO = "#0F5132";

        /// <summary>Sin nota, sin umbral o provisional.</summary>
        public const string GRIS_INTENSO = "#757575";
        public const string GRIS_FONDO = "#EEEEEE";
        public const string GRIS_TEXTO = "#616161";

        public static readonly ColorNotaKpi Mal = new ColorNotaKpi(MAL_INTENSO, MAL_FONDO, MAL_TEXTO);
        public static readonly ColorNotaKpi Regular = new ColorNotaKpi(REGULAR_INTENSO, REGULAR_FONDO, REGULAR_TEXTO);
        public static readonly ColorNotaKpi Bien = new ColorNotaKpi(BIEN_INTENSO, BIEN_FONDO, BIEN_TEXTO);
        public static readonly ColorNotaKpi Excelente = new ColorNotaKpi(EXCELENTE_INTENSO, EXCELENTE_FONDO, EXCELENTE_TEXTO);
        public static readonly ColorNotaKpi SinNota = new ColorNotaKpi(GRIS_INTENSO, GRIS_FONDO, GRIS_TEXTO);

        /// <summary>Los cinco juegos (las cuatro notas y el gris), para comprobar el contraste.</summary>
        public static IReadOnlyList<ColorNotaKpi> Todos { get; } = new[] { Mal, Regular, Bien, Excelente, SinNota };

        /// <summary>El color de la nota; el gris sin nota.</summary>
        public static ColorNotaKpi De(NotaKpi? nota)
        {
            switch (nota)
            {
                case NotaKpi.POOR: return Mal;
                case NotaKpi.FAIR: return Regular;
                case NotaKpi.GOOD: return Bien;
                case NotaKpi.FANTASTIC: return Excelente;
                default: return SinNota;
            }
        }

        /// <summary>La nota de una encuesta es la misma escala: Mal, Regular, Bien, Excelente.</summary>
        public static ColorNotaKpi De(NotaEncuesta nota) => De(NotaDe(nota));

        public static NotaKpi NotaDe(NotaEncuesta nota)
        {
            switch (nota)
            {
                case NotaEncuesta.Mal: return NotaKpi.POOR;
                case NotaEncuesta.Regular: return NotaKpi.FAIR;
                case NotaEncuesta.Bien: return NotaKpi.GOOD;
                default: return NotaKpi.FANTASTIC;
            }
        }

        /// <summary>Estilo en línea suave (celdas y etiquetas de los correos): «background-color:…;color:…;».</summary>
        public static string EstiloSuave(NotaKpi? nota)
        {
            ColorNotaKpi c = De(nota);
            return $"background-color:{c.Fondo};color:{c.Texto};";
        }

        /// <summary>Estilo en línea intenso (marcas y botones, letra blanca): «background-color:…;color:#FFFFFF;».</summary>
        public static string EstiloIntenso(NotaKpi? nota) => $"background-color:{De(nota).Intenso};color:{BLANCO};";

        /// <summary>
        /// Una etiqueta de la nota para los correos: el texto (YA codificado en HTML) en su color suave, en negrita. Lleva el texto siempre: el
        /// color solo acompaña.
        /// </summary>
        public static string EtiquetaHtml(NotaKpi? nota, string textoCodificado) =>
            $"<span style=\"{EstiloSuave(nota)}padding:0 4px;border-radius:3px;font-weight:bold;white-space:nowrap;\">{textoCodificado}</span>";
    }
}
