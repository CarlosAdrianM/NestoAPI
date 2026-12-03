using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    /// <summary>La mediana del resto de dueños en una semana y cuántos entran en ella.</summary>
    public class MedianaRestoKpi
    {
        /// <summary>Null si hay menos de <see cref="ReglaMedianaResto.MINIMO_DUENOS_RESTO"/> «demás» con valor.</summary>
        public decimal? Mediana { get; set; }
        /// <summary>Cuántos «demás» con valor hay (aunque no lleguen al mínimo y la mediana sea null).</summary>
        public int Duenos { get; set; }
    }

    /// <summary>
    /// Mediana del resto en la evolución del tablero (Carlos 03/12/26): para comparar la línea de una persona con la de sus compañeros en el
    /// gráfico de Nesto. Mediana y no media para que un valor disparatado no la mueva. LA REGLA, pura:
    /// <list type="bullet">
    /// <item>«Los demás» = filas de ese KPI, ese tipo de dueño y esa semana, con Valor, de un tipo que siga siendo del KPI
    /// (<see cref="FilasKpi.EsDeSuTipo"/>) y que NO son del dueño pedido (Trim y sin distinguir mayúsculas). Dueño pedido null: todos.</item>
    /// <item>Mediana clásica: con número par, la media de los dos centrales. Sin redondear (redondea quien pinta).</item>
    /// <item>Con menos de <see cref="MINIMO_DUENOS_RESTO"/> «demás», mediana null (y el número real de dueños).</item>
    /// </list>
    /// </summary>
    public static class ReglaMedianaResto
    {
        /// <summary>
        /// Con un solo compañero la «mediana» sería su dato exacto, y cada persona solo puede ver lo suyo: por debajo de 2 no se da mediana.
        /// </summary>
        public const int MINIMO_DUENOS_RESTO = 2;

        /// <summary>La mediana del resto en UNA semana.</summary>
        public static MedianaRestoKpi Calcular(IKpiTablero kpi, IEnumerable<SemanaKpiGuardada> filas, TipoDuenoKpi tipo, string dueno, DateTime semana) =>
            Resultado(Demas(kpi, filas, tipo, dueno).Where(f => f.Semana == semana.Date).Select(f => f.Valor.Value).ToList());

        /// <summary>La mediana del resto de CADA semana que aparece en las filas (una sola pasada para todas las semanas pedidas).</summary>
        public static Dictionary<DateTime, MedianaRestoKpi> PorSemana(IKpiTablero kpi, IEnumerable<SemanaKpiGuardada> filas, TipoDuenoKpi tipo, string dueno) =>
            Demas(kpi, filas, tipo, dueno)
                .GroupBy(f => f.Semana.Date)
                .ToDictionary(g => g.Key, g => Resultado(g.Select(f => f.Valor.Value).ToList()));

        /// <summary>Mediana clásica (par: media de los dos centrales), sin redondear. Null sin valores.</summary>
        public static decimal? Mediana(IEnumerable<decimal> valores)
        {
            List<decimal> ordenados = (valores ?? Enumerable.Empty<decimal>()).OrderBy(v => v).ToList();
            if (ordenados.Count == 0)
            {
                return null;
            }
            int mitad = ordenados.Count / 2;
            return ordenados.Count % 2 == 1 ? ordenados[mitad] : (ordenados[mitad - 1] + ordenados[mitad]) / 2m;
        }

        private static IEnumerable<SemanaKpiGuardada> Demas(IKpiTablero kpi, IEnumerable<SemanaKpiGuardada> filas, TipoDuenoKpi tipo, string dueno)
        {
            string propio = dueno?.Trim();
            return (filas ?? Enumerable.Empty<SemanaKpiGuardada>())
                .Where(f => FilasKpi.EsDeSuTipo(kpi, f) && f.TipoDueno == tipo && f.Valor.HasValue)
                .Where(f => propio == null || !string.Equals(f.Dueno?.Trim(), propio, StringComparison.OrdinalIgnoreCase));
        }

        private static MedianaRestoKpi Resultado(List<decimal> valores) => new MedianaRestoKpi
        {
            Duenos = valores.Count,
            Mediana = valores.Count < MINIMO_DUENOS_RESTO ? null : Mediana(valores)
        };
    }
}
