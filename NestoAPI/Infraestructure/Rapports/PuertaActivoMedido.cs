using System;
using System.Globalization;

namespace NestoAPI.Infraestructure.Rapports
{
    /// <summary>
    /// 30/11/26 (el trinquete, NestoAPI#853 → #896 y #881): el modelo activo y el candidato medidos la MISMA noche en los MISMOS ejemplos.
    /// Lo común de las puertas de calidad de los modelos de plazos de proveedores, impagados de remesas y tiempos de parada. Cada modelo
    /// decide qué ejemplos «no vio» su activo (depende de cómo parte entrenamiento y validación y de cuándo madura su etiqueta) y con qué
    /// métricas se comparan; aquí solo queda lo que es igual en los tres: los datos de la medición, el texto del Motivo y la caída.
    /// <para>El activo se entrenó con TODO lo que se sabía su día, así que en la validación de esta noche jugaría en casa. Si es posterior
    /// al inicio de la validación (<see cref="SoloNoVistos"/>), solo cuentan los ejemplos que no vio (desde <see cref="Desde"/>) y enfrente
    /// va el mismo proceso de hoy entrenado con lo que se sabía ese día (los dos fuera de muestra y con datos hasta la misma fecha, como
    /// el modelo de llamadas). Si es anterior, no vio nada de la validación y se compara con el candidato de esta noche en toda ella.</para>
    /// </summary>
    /// <typeparam name="TMetricas">Las métricas de cada modelo (MetricasPlazos, MetricasImpagos, el error medio de las paradas…).</typeparam>
    public class MedicionActivoModelo<TMetricas>
    {
        /// <summary>Se pudo cargar y puntuar el activo. Si no, <see cref="Motivo"/> dice por qué y la puerta usa las métricas guardadas.</summary>
        public bool Medido { get; set; }
        public string Motivo { get; set; }
        /// <summary>Ejemplos (pedidos, recibos, paradas) en los que se comparan los dos.</summary>
        public int Ejemplos { get; set; }
        public TMetricas Activo { get; set; }
        public TMetricas Candidato { get; set; }
        /// <summary>Día en que se entrenó el activo (lo que se sabía ese día).</summary>
        public DateTime CorteActivo { get; set; }
        public bool SoloNoVistos { get; set; }
        /// <summary>Con <see cref="SoloNoVistos"/>: el primer día de lo que el activo no vio.</summary>
        public DateTime? Desde { get; set; }
    }

    /// <summary>Lo común de las puertas «contra el activo medido esta noche». PURA.</summary>
    public static class PuertaActivoMedido
    {
        /// <summary>Lo que se añade a la decisión de siempre (con las métricas guardadas) cuando el activo no se pudo medir.</summary>
        public static string SufijoNoMedido(string motivo)
            => $" (no se pudo medir el activo esta noche: {(string.IsNullOrWhiteSpace(motivo) ? "sin detalle" : motivo)}; comparado con sus métricas guardadas)";

        /// <summary>
        /// «en N pedidos que no vio (primer albarán desde el dd/MM/yyyy), frente a un candidato entrenado con lo que se sabía el dd/MM/yyyy»
        /// o «en N pedidos de la validación de esta noche (el activo es del dd/MM/yyyy, anterior a ella), frente al candidato de esta noche».
        /// </summary>
        /// <param name="unidad">«pedidos», «recibos (35 devueltos)», «paradas»…</param>
        /// <param name="queNoVio">Lo que va antes de la fecha: «primer albarán desde», «girados desde», «desde».</param>
        public static string TextoDonde<T>(MedicionActivoModelo<T> m, string unidad, string queNoVio)
            => $"en {m.Ejemplos} {unidad} " + (m.SoloNoVistos
                ? $"que no vio ({queNoVio} el {Fecha(m.Desde)}), frente a un candidato entrenado con lo que se sabía el {Fecha(m.CorteActivo)}"
                : $"de la validación de esta noche (el activo es del {Fecha(m.CorteActivo)}, anterior a ella), frente al candidato de esta noche");

        /// <summary>
        /// Mide sin romper nunca: una excepción (también de quien mide) o un null son «no medido», nunca un error del job.
        /// </summary>
        public static TMedicion Seguro<TMedicion>(Func<TMedicion> medir, Func<string, TMedicion> noMedido) where TMedicion : class
        {
            try
            {
                return medir() ?? noMedido("sin medición");
            }
            catch (Exception ex)
            {
                return noMedido("no se pudo cargar o puntuar: " + ex.Message);
            }
        }

        /// <summary>Recorta el Motivo al tamaño de su columna (sin cambiar el esquema), con «…» al final si sobra.</summary>
        public static string Recortar(string motivo, int largo)
            => motivo == null || motivo.Length <= largo ? motivo : motivo.Substring(0, largo - 1) + "…";

        internal static string Fecha(DateTime? dia) => dia.HasValue ? dia.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "—";
    }
}
