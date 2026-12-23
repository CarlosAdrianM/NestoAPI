using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    // NestoAPI#914, corte «tablero de KPI con nota semanal» (idea de Carlos, 27/11/26; como los informes de Amazon): cada KPI tiene su
    // valor «ahora» y una nota por semana (POOR, FAIR, GOOD, FANTASTIC). Aquí, el catálogo: UNA CLASE POR KPI con la interfaz común; nada de
    // «si el KPI es X» fuera de su clase. Definiciones exactas en docs/claude/calidad-kpi.md, «Tablero de KPI con nota semanal».

    /// <summary>De quién es el valor de un KPI.</summary>
    public enum TipoDuenoKpi
    {
        Empresa,
        Almacen,
        Vendedor,
        Preparador,
        /// <summary>
        /// Quien entregó en nuestro reparto (Carlos 04/12/26: «Los KPI de reparto no deben ser de Algete […]. Deben colgar del repartidor»).
        /// Necesita Scripts/Issue914u en los CHECK de las tablas; sin él, sus filas no se guardan (ReglaTiposDuenoGuardables).
        /// </summary>
        Repartidor,
        /// <summary>
        /// La agencia de transporte (su número en AgenciasTransporte), para los envíos que pierde (Carlos 17/12/26). Necesita
        /// Scripts/CalidadTablero_TipoDuenoAgencia.sql en los CHECK; sin él, sus filas no se guardan (ReglaTiposDuenoGuardables).
        /// </summary>
        Agencia
    }

    public enum UnidadKpi
    {
        Porcentaje,
        Euros,
        Unidades
    }

    public enum SentidoKpi
    {
        MasEsMejor,
        MenosEsMejor
    }

    /// <summary>Una semana (lunes a domingo) o lo que va de ella: [<see cref="Lunes"/>, <see cref="Hasta"/>).</summary>
    public class PeriodoKpi
    {
        public PeriodoKpi(DateTime lunes, DateTime? hasta = null)
        {
            Lunes = SemanaKpi.LunesDe(lunes);
            DateTime fin = Lunes.AddDays(7);
            Hasta = hasta.HasValue && hasta.Value.Date < fin ? hasta.Value.Date : fin;
        }

        public DateTime Lunes { get; }
        /// <summary>Exclusivo: el lunes siguiente si la semana está entera; mañana si está en curso.</summary>
        public DateTime Hasta { get; }
        /// <summary>El último día incluido.</summary>
        public DateTime UltimoDia => Hasta.AddDays(-1);
        public bool Entera => Hasta == Lunes.AddDays(7);
    }

    /// <summary>El valor de un KPI para un dueño en un periodo.</summary>
    public class ValorKpi
    {
        public TipoDuenoKpi TipoDueno { get; set; }
        public string Dueno { get; set; }
        /// <summary>Null = no hay base para calcularlo (p. ej. un porcentaje sin denominador).</summary>
        public decimal? Valor { get; set; }
        public decimal? Numerador { get; set; }
        public decimal? Denominador { get; set; }
        /// <summary>Una explicación corta, de usted (el motivo que más resta, lo que queda sin imputar…). ≤ 400.</summary>
        public string Detalle { get; set; }
    }

    /// <summary>Un KPI del tablero. Cada uno, su clase; el catálogo es <see cref="CatalogoKpiTablero"/>.</summary>
    public interface IKpiTablero
    {
        /// <summary>Clave estable (va en la BD y en las URL): no se cambia nunca.</summary>
        string Clave { get; }
        /// <summary>Nombre corto para enseñar.</summary>
        string Nombre { get; }
        /// <summary>Qué mide, de usted.</summary>
        string Descripcion { get; }
        /// <summary>De quién puede ser (un KPI puede darse por empresa y por almacén, p. ej.).</summary>
        IReadOnlyList<TipoDuenoKpi> TiposDueno { get; }
        UnidadKpi Unidad { get; }
        SentidoKpi Sentido { get; }
        /// <summary>0 = la semana se cierra al acabar (y hay valor en curso). N = hay que esperar N días después del domingo.</summary>
        int DiasMaduracion { get; }
        /// <summary>Por qué hay que esperar (null si no hay que esperar), de usted.</summary>
        string PorQueMadura { get; }
        /// <summary>
        /// Lo que se añade al Detalle de una semana PROVISIONAL (terminada pero sin madurar): qué puede cambiar todavía, de usted. Null si el KPI
        /// no madura (Carlos 30/11/26).
        /// </summary>
        string AvisoProvisional { get; }
        /// <summary>False = todavía no hay de dónde leerlo (el tablero lo lista como «todavía no disponible»).</summary>
        bool TieneFuente { get; }
        /// <summary>
        /// Cuántas de las semanas cerradas más recientes se recalculan SIEMPRE (por si llegan datos tardíos); las anteriores solo se calculan
        /// si faltan. Lo normal, <see cref="SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO"/>. Un KPI con menos lo hace porque su pasado no se puede
        /// rehacer (lee algo sin histórico, como la cartera de hoy): tampoco el recalcular a mano pasa de ahí (<see cref="SemanaKpi.SemanasARecalcular"/>).
        /// </summary>
        int SemanasRecalcularSiempre { get; }
        /// <summary>Lo calcula para el periodo, para todos sus dueños (lee por <paramref name="fuentes"/>, por lotes y con NOLOCK).</summary>
        List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes);
    }

    public static class SemanaKpi
    {
        /// <summary>Las semanas cerradas más recientes que se recalculan siempre, salvo que el KPI diga otra cosa (lo de siempre: 8).</summary>
        public const int SEMANAS_RECALCULAR_POR_DEFECTO = 8;

        /// <summary>
        /// Cuántas de las semanas cerradas más recientes de <paramref name="kpi"/> se recalculan cuando se piden <paramref name="pedidas"/> (8 el
        /// job; N el recalcular a mano). Un KPI que recalcula menos de <see cref="SEMANAS_RECALCULAR_POR_DEFECTO"/> se queda en las suyas aunque se
        /// pidan más (su pasado ya guardado no se pisa); los demás, las pedidas.
        /// </summary>
        public static int SemanasARecalcular(IKpiTablero kpi, int pedidas)
        {
            int suyas = kpi?.SemanasRecalcularSiempre ?? SEMANAS_RECALCULAR_POR_DEFECTO;
            return suyas < SEMANAS_RECALCULAR_POR_DEFECTO ? Math.Max(0, Math.Min(pedidas, suyas)) : pedidas;
        }

        /// <summary>El lunes de la semana de <paramref name="dia"/>.</summary>
        public static DateTime LunesDe(DateTime dia)
        {
            DateTime d = dia.Date;
            return d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
        }

        /// <summary>El día en que la semana del <paramref name="lunes"/> se puede dar por cerrada: el lunes siguiente + los días de maduración.</summary>
        public static DateTime CerradaEl(DateTime lunes, int diasMaduracion) => LunesDe(lunes).AddDays(7 + Math.Max(0, diasMaduracion));

        public static bool EstaCerrada(DateTime lunes, int diasMaduracion, DateTime hoy) => hoy.Date >= CerradaEl(lunes, diasMaduracion);

        /// <summary>La semana ya ha acabado (hoy es el lunes siguiente o después), esté o no cerrada por la maduración.</summary>
        public static bool EstaTerminada(DateTime lunes, DateTime hoy) => hoy.Date >= LunesDe(lunes).AddDays(7);

        /// <summary>
        /// PROVISIONAL (Carlos 30/11/26): la semana ha terminado pero todavía no está cerrada para esa maduración. Su valor se calcula y se
        /// enseña como provisional, pero NUNCA da nota definitiva, tendencia ni entra en la propuesta de umbrales. Se deriva al leer (no se guarda).
        /// </summary>
        public static bool EsProvisional(DateTime lunes, int diasMaduracion, DateTime hoy) =>
            EstaTerminada(lunes, hoy) && !EstaCerrada(lunes, diasMaduracion, hoy);

        /// <summary>Los lunes de las semanas provisionales a <paramref name="hoy"/>, de la más antigua a la más nueva (vacío sin maduración).</summary>
        public static List<DateTime> Provisionales(int diasMaduracion, DateTime hoy)
        {
            var lunes = new List<DateTime>();
            for (DateTime l = LunesDe(hoy).AddDays(-7); EsProvisional(l, diasMaduracion, hoy); l = l.AddDays(-7))
            {
                lunes.Insert(0, l);
            }
            return lunes;
        }

        /// <summary>La última semana ya cerrada a <paramref name="hoy"/> para esa maduración.</summary>
        public static DateTime UltimaCerrada(int diasMaduracion, DateTime hoy)
        {
            DateTime lunes = LunesDe(hoy).AddDays(-7);
            while (!EstaCerrada(lunes, diasMaduracion, hoy))
            {
                lunes = lunes.AddDays(-7);
            }
            return lunes;
        }

        internal static decimal? Porcentaje(decimal parte, decimal total) =>
            total <= 0 ? (decimal?)null : Math.Round(100m * parte / total, 1, MidpointRounding.AwayFromZero);

        internal static string Recortar(string texto, int maximo = 400) =>
            string.IsNullOrEmpty(texto) || texto.Length <= maximo ? texto : texto.Substring(0, maximo - 1) + "…";
    }

    /// <summary>El catálogo de KPI del tablero. Un KPI nuevo = una clase nueva aquí.</summary>
    public static class CatalogoKpiTablero
    {
        public static IReadOnlyList<IKpiTablero> Todos { get; } = new List<IKpiTablero>
        {
            new KpiPerdidaDesconocida(),
            new KpiDiferenciasReposicion(),
            new KpiDiferenciasInventario(),
            new KpiEntregasIncompletas(),
            new KpiBultosDeMenosReparto(),
            new KpiErroresReparto(),
            new KpiPedidoPerfecto(),
            new KpiReenviadoSinCoste(),
            new KpiCodigosBarrasFabricante(),
            new KpiCodigosBarrasInternos(),
            new KpiCodigosBarrasProblemas(),
            new KpiCoberturaCartera(),
            new KpiEnviosRepuestos(),
            new KpiCosteEnviosRepuestos()
        };

        public static IKpiTablero Buscar(string clave) =>
            Todos.FirstOrDefault(k => string.Equals(k.Clave, clave?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Qué filas guardadas de dbo.CalidadKpiSemanas valen para cada uso (Carlos 30/11/26). TODA lectura que da nota, tendencia, tira o propuesta
    /// de umbrales pasa por <see cref="Definitivas"/>: solo semanas CERRADAS hoy para ese KPI y de un tipo de dueño que sigue siendo suyo (las
    /// filas viejas de un tipo que el KPI ya no tiene, p. ej. EntregasIncompletas por almacén, no asoman). Las provisionales, aparte.
    /// </summary>
    public static class FilasKpi
    {
        public static bool EsDeSuTipo(IKpiTablero kpi, SemanaKpiGuardada s) =>
            kpi != null && s != null && string.Equals(s.Kpi, kpi.Clave, StringComparison.OrdinalIgnoreCase) && kpi.TiposDueno.Contains(s.TipoDueno);

        public static bool EsDefinitiva(IKpiTablero kpi, SemanaKpiGuardada s, DateTime hoy) =>
            EsDeSuTipo(kpi, s) && SemanaKpi.EstaCerrada(s.Semana, kpi.DiasMaduracion, hoy);

        public static bool EsProvisional(IKpiTablero kpi, SemanaKpiGuardada s, DateTime hoy) =>
            EsDeSuTipo(kpi, s) && SemanaKpi.EsProvisional(s.Semana, kpi.DiasMaduracion, hoy);

        public static List<SemanaKpiGuardada> Definitivas(IKpiTablero kpi, IEnumerable<SemanaKpiGuardada> filas, DateTime hoy) =>
            (filas ?? Enumerable.Empty<SemanaKpiGuardada>()).Where(s => EsDefinitiva(kpi, s, hoy)).ToList();

        public static List<SemanaKpiGuardada> Provisionales(IKpiTablero kpi, IEnumerable<SemanaKpiGuardada> filas, DateTime hoy) =>
            (filas ?? Enumerable.Empty<SemanaKpiGuardada>()).Where(s => EsProvisional(kpi, s, hoy)).ToList();

        /// <summary>El Detalle de una fila provisional: el suyo más el aviso del KPI de lo que aún puede cambiar.</summary>
        public static string DetalleProvisional(IKpiTablero kpi, string detalle)
        {
            string aviso = kpi?.AvisoProvisional?.Trim();
            if (string.IsNullOrEmpty(aviso))
            {
                return detalle;
            }
            return string.IsNullOrWhiteSpace(detalle) ? aviso : detalle.TrimEnd() + " " + aviso;
        }
    }
}
