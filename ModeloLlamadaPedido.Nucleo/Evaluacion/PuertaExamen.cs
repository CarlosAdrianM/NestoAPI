using System.Globalization;

namespace ModeloLlamadaPedido.Evaluacion;

/// <summary>Qué ha decidido la puerta del examen acumulado (Carlos, 14/12/26). Solo <see cref="Gana"/> y <see cref="EmpateRefresco"/> promueven.</summary>
public enum TipoDecisionExamen
{
    /// <summary>No hay modelo activo (ni con qué compararlo): no se promueve nada a ciegas.</summary>
    SinModeloActivo,
    /// <summary>Todavía no hay bastantes días, contactos o positivos que ningún modelo haya visto: el activo sigue y el examen se acumula.</summary>
    SinExamen,
    /// <summary>No se pueden calcular las métricas de alguno de los dos.</summary>
    SinMetricas,
    /// <summary>El candidato gana en AUC y la P@K no baja más de lo tolerado: se promueve.</summary>
    Gana,
    /// <summary>Empatan (dentro de las tolerancias) y el activo ya es viejo: se refresca con datos más nuevos.</summary>
    EmpateRefresco,
    /// <summary>Empatan, pero el activo es reciente (o no hay modelo propio que refrescar): se queda el que está.</summary>
    EmpateActivoReciente,
    /// <summary>Bajan el AUC y la P@K a la vez: nunca se promueve, aunque quepan en las tolerancias.</summary>
    BajanLasDos,
    /// <summary>El AUC baja más que la tolerancia del empate.</summary>
    BajaAuc,
    /// <summary>La P@K baja más de lo tolerado.</summary>
    BajaPrecision
}

/// <summary>
/// El periodo que el modelo activo no vio, [<see cref="CorteActivo"/>, <see cref="Fin"/>), partido en <see cref="Mitad"/>: el candidato
/// de examen aprende con lo anterior a la mitad y los dos se examinan con [Mitad, Fin), que ninguno ha visto.
/// </summary>
public sealed record PeriodoExamen(DateTime CorteActivo, DateTime Mitad, DateTime Fin)
{
    /// <summary>Días de [CorteActivo, Mitad): lo nuevo que aprende el candidato y el activo no vio.</summary>
    public int DiasAprendizaje => Math.Max(0, (Mitad - CorteActivo).Days);
    /// <summary>Días de [Mitad, Fin): el examen.</summary>
    public int DiasExamen => Math.Max(0, (Fin - Mitad).Days);
    public int DiasSinVer => Math.Max(0, (Fin - CorteActivo).Days);
}

/// <summary>Contactos (distintos) y positivos de un trozo del periodo.</summary>
public sealed record ConteoExamen(int Contactos, int Positivos)
{
    public static readonly ConteoExamen Vacio = new(0, 0);
}

/// <summary>Los umbrales de la puerta (appSettings ModeloLlamadas:* en la API; los de aquí, por defecto).</summary>
public sealed class OpcionesPuertaExamen
{
    /// <summary>Días mínimos de cada mitad: [C, M) y [M, H).</summary>
    public int MinDias { get; set; } = PuertaExamen.MIN_DIAS_POR_DEFECTO;
    /// <summary>Positivos mínimos en el examen [M, H) (appSetting ModeloLlamadas:MinPositivosExamen).</summary>
    public int MinPositivos { get; set; } = PuertaExamen.MIN_POSITIVOS_POR_DEFECTO;
    /// <summary>Contactos mínimos en el examen [M, H) (appSetting ModeloLlamadas:MinContactosExamen).</summary>
    public int MinContactos { get; set; } = PuertaExamen.MIN_CONTACTOS_POR_DEFECTO;
    /// <summary>Fracción: 0,01 = lo que puede bajar la P@K (1 punto) sin dejar de ganar o empatar.</summary>
    public double MaxBajadaPrecision { get; set; } = PuertaCalidad.MAX_BAJADA_PRECISION_POR_DEFECTO;
    /// <summary>La tolerancia del EMPATE en AUC: |ΔAUC| ≤ esto es empate (appSetting ModeloLlamadas:MaxBajadaAuc).</summary>
    public double MaxBajadaAuc { get; set; } = PuertaCalidad.MAX_BAJADA_AUC_POR_DEFECTO;
    /// <summary>Con empate, se promueve solo si el activo tiene MÁS de estos días (appSetting ModeloLlamadas:DiasRefresco).</summary>
    public int DiasRefresco { get; set; } = PuertaExamen.DIAS_REFRESCO_POR_DEFECTO;
}

/// <summary>Una métrica de la puerta: su nombre, su artículo («el AUC», «la P@3») y si es una fracción que se lee en puntos (× 100).</summary>
public sealed record MetricaExamen(string Nombre, string Articulo, bool EnPuntos)
{
    /// <summary>«AUC +0,008» o «P@20 −1,0 puntos».</summary>
    internal string Diferencia(double d)
        => EnPuntos ? $"{Nombre} {PuertaExamen.Signo(d * 100, "0.0")} puntos" : $"{Nombre} {PuertaExamen.Signo(d, "0.000")}";

    /// <summary>Una bajada o una tolerancia sin el nombre: «2,7 puntos» / «0,017». <paramref name="conUnidad"/>: false = «1,0» (sin «puntos»).</summary>
    internal string Magnitud(double v, bool conUnidad = true)
        => EnPuntos ? Informe.Num(v * 100, "0.0") + (conUnidad ? " puntos" : "") : Informe.Num(v, "0.000");

    /// <summary>El valor de un modelo: «45,7 %» o «0,717».</summary>
    internal string Valor(double v) => EnPuntos ? Informe.Pct(v) : Informe.Num(v, "0.000");
}

/// <summary>
/// Carlos, 14/12/26: cómo se llaman las dos métricas de la puerta y los casos del examen. La puerta es la misma para todos los modelos que la
/// usan (llamadas y sugerencias de productos); cambian los nombres. La PRINCIPAL decide ganar o empatar (en <see cref="MetricasPuerta.Auc"/>);
/// la SECUNDARIA tiene su tolerancia (en <see cref="MetricasPuerta.PrecisionK"/>).
/// </summary>
public sealed class DescripcionExamen
{
    public MetricaExamen Principal { get; set; } = new("AUC", "el", false);
    public MetricaExamen Secundaria { get; set; } = new("P@20", "la", true);
    public string CasoSingular { get; set; } = "contacto";
    public string CasoPlural { get; set; } = "contactos";

    /// <summary>La del modelo de llamadas: AUC y P@k, contactos.</summary>
    public static DescripcionExamen Llamadas(int k) => new() { Secundaria = new MetricaExamen($"P@{k}", "la", true) };
}

public sealed record DecisionExamen(TipoDecisionExamen Tipo, string Motivo)
{
    public bool Promover => Tipo == TipoDecisionExamen.Gana || Tipo == TipoDecisionExamen.EmpateRefresco;
    /// <summary>Hubo examen de verdad (las métricas de los dos se midieron con datos que ninguno vio).</summary>
    public bool HuboExamen => Tipo != TipoDecisionExamen.SinModeloActivo && Tipo != TipoDecisionExamen.SinExamen;
}

/// <summary>
/// Carlos, 14/12/26: «cada semana tenemos que conseguir mejores modelos, no peores». La puerta del modelo de llamadas (general y por
/// subgrupo) deja de comparar con UNA semana y con un candidato que ha visto lo mismo que el activo: EXAMEN ACUMULADO Y CON DATOS
/// NUEVOS DE VERDAD.
/// <list type="number">
/// <item>El periodo que el activo no vio, [C, H) (C = su corte, H = fin de la ventana), se parte por la mitad en M (<see cref="Partir"/>).
/// El candidato de examen aprende con lo anterior a M (ha visto [C, M), que el activo no vio) y los dos se examinan SOLO con [M, H).</item>
/// <item>Examen suficiente (<see cref="Suficiencia"/>): las dos mitades de al menos <see cref="OpcionesPuertaExamen.MinDias"/> días y el
/// examen con al menos <see cref="OpcionesPuertaExamen.MinContactos"/> contactos y <see cref="OpcionesPuertaExamen.MinPositivos"/>
/// positivos. Si no, <see cref="TipoDecisionExamen.SinExamen"/>: el activo sigue y, como su corte no se mueve, el examen se acumula.</item>
/// <item>Con examen (<see cref="Decidir"/>): se promueve si GANA (AUC mayor y la P@K no baja más de lo tolerado) o si EMPATA
/// (|ΔAUC| ≤ tolerancia y la P@K dentro de la suya) y el activo tiene más de <see cref="OpcionesPuertaExamen.DiasRefresco"/> días.
/// NUNCA si bajan las dos métricas a la vez.</item>
/// </list>
/// Funciones puras (sin E/S), probadas en NestoAPI.Tests (PuertaExamenTests).
/// </summary>
public static class PuertaExamen
{
    public const int MIN_DIAS_POR_DEFECTO = 14;
    public const int MIN_POSITIVOS_POR_DEFECTO = 30;
    public const int MIN_CONTACTOS_POR_DEFECTO = 300;
    public const int DIAS_REFRESCO_POR_DEFECTO = 28;
    private const double EPSILON = 1e-9;
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>[C, H) partido por la mitad (en días enteros, la mitad de más va al examen). Si C es posterior a H, el periodo queda vacío.</summary>
    public static PeriodoExamen Partir(DateTime corteActivo, DateTime fin)
    {
        DateTime c = corteActivo.Date;
        DateTime h = fin.Date;
        if (c >= h) return new PeriodoExamen(c, c, c);
        int dias = (h - c).Days;
        return new PeriodoExamen(c, c.AddDays(dias / 2), h);
    }

    /// <summary>
    /// Null si hay examen suficiente; si no, la decisión <see cref="TipoDecisionExamen.SinExamen"/> con el motivo y lo que falta.
    /// </summary>
    /// <param name="desdeCorte">Contactos y positivos de [C, H) (lo que se dice cuando faltan días).</param>
    /// <param name="examen">Contactos y positivos de [M, H).</param>
    public static DecisionExamen? Suficiencia(PeriodoExamen periodo, ConteoExamen desdeCorte, ConteoExamen examen, OpcionesPuertaExamen op)
    {
        if (periodo.DiasAprendizaje < op.MinDias || periodo.DiasExamen < op.MinDias)
        {
            int faltan = Math.Max(1, 2 * op.MinDias - periodo.DiasSinVer);
            return new DecisionExamen(TipoDecisionExamen.SinExamen,
                $"todavía no hay examen suficiente: {Contactos(desdeCorte)} desde el {periodo.CorteActivo:dd/MM/yyyy}, que el modelo activo no vio; " +
                $"hacen falta {2 * op.MinDias} días ({op.MinDias} para aprender y {op.MinDias} para examinar): faltan {Dias(faltan)}");
        }
        if (examen.Contactos < op.MinContactos || examen.Positivos < op.MinPositivos)
        {
            return new DecisionExamen(TipoDecisionExamen.SinExamen,
                $"todavía no hay examen suficiente: {Contactos(examen)} desde el {periodo.Mitad:dd/MM/yyyy}; " +
                $"hacen falta {op.MinContactos.ToString("N0", Es)} contactos y {op.MinPositivos.ToString("N0", Es)} positivos");
        }
        return null;
    }

    /// <summary>
    /// La decisión con examen suficiente (llamar antes a <see cref="Suficiencia"/>). <paramref name="diasActivo"/>: días desde que se
    /// promovió el activo; null = no hay modelo propio que «refrescar» (el primer modelo por subgrupo frente al general con el subgrupo
    /// pisado): entonces el empate no basta, tiene que ganar.
    /// </summary>
    public static DecisionExamen Decidir(MetricasPuerta? activo, MetricasPuerta candidato, int? diasActivo, int k, OpcionesPuertaExamen op)
        => Decidir(activo, candidato, diasActivo, op, DescripcionExamen.Llamadas(k));

    /// <summary>
    /// Carlos, 14/12/26: la misma decisión con otros nombres de métricas (sugerencias de productos: P@3 la principal y NDCG@3 la secundaria).
    /// La principal va en <see cref="MetricasPuerta.Auc"/> y su tolerancia del empate es <see cref="OpcionesPuertaExamen.MaxBajadaAuc"/>; la
    /// secundaria va en <see cref="MetricasPuerta.PrecisionK"/> con <see cref="OpcionesPuertaExamen.MaxBajadaPrecision"/>.
    /// </summary>
    public static DecisionExamen Decidir(MetricasPuerta? activo, MetricasPuerta candidato, int? diasActivo, OpcionesPuertaExamen op, DescripcionExamen nombres)
    {
        MetricaExamen m1 = nombres.Principal;
        MetricaExamen m2 = nombres.Secundaria;
        if (activo == null)
            return new DecisionExamen(TipoDecisionExamen.SinModeloActivo, "no hay modelo activo con el que comparar: no se promueve a ciegas");
        if (double.IsNaN(activo.Auc) || double.IsNaN(activo.PrecisionK) || double.IsNaN(candidato.Auc) || double.IsNaN(candidato.PrecisionK))
            return new DecisionExamen(TipoDecisionExamen.SinMetricas, $"no se pueden calcular {m1.Articulo} {m1.Nombre} o {m2.Articulo} {m2.Nombre} de los dos modelos en el examen");

        double dAuc = candidato.Auc - activo.Auc;
        double dP = candidato.PrecisionK - activo.PrecisionK;
        string auc = m1.Diferencia(dAuc);
        string p = m2.Diferencia(dP);

        if (dAuc < -EPSILON && dP < -EPSILON)
            return new DecisionExamen(TipoDecisionExamen.BajanLasDos,
                $"no se promueve: el candidato baja en las dos métricas a la vez ({auc}, {p}), aunque quepan en las tolerancias");

        bool precisionDentro = dP >= -op.MaxBajadaPrecision - EPSILON;
        if (!precisionDentro)
            return new DecisionExamen(TipoDecisionExamen.BajaPrecision,
                $"no se promueve: {m2.Articulo} {m2.Nombre} del candidato baja {m2.Magnitud(-dP)} y solo se tolera {m2.Magnitud(op.MaxBajadaPrecision, conUnidad: false)} ({auc})");

        if (dAuc > EPSILON)
            return new DecisionExamen(TipoDecisionExamen.Gana,
                $"se promueve porque GANA: el candidato sube {m1.Articulo} {m1.Nombre} ({auc}) y {m2.Articulo} {m2.Nombre} no baja más de lo tolerado ({p})");

        if (Math.Abs(dAuc) <= op.MaxBajadaAuc + EPSILON)
        {
            string empate = $"empatan ({auc}, dentro de la tolerancia de {m1.Magnitud(op.MaxBajadaAuc)}; {p})";
            if (diasActivo == null)
                return new DecisionExamen(TipoDecisionExamen.EmpateActivoReciente,
                    $"no se promueve: {empate} y no hay modelo propio que refrescar: el primero tiene que ganar a lo que se hace hoy");
            if (diasActivo.Value > op.DiasRefresco)
                return new DecisionExamen(TipoDecisionExamen.EmpateRefresco,
                    $"se promueve para REFRESCAR: {empate} y el activo ya tiene {Dias(diasActivo.Value)} (más de {op.DiasRefresco}): el nuevo lleva datos más recientes");
            return new DecisionExamen(TipoDecisionExamen.EmpateActivoReciente,
                $"no se promueve: {empate} y el activo solo tiene {Dias(diasActivo.Value)} (con empate se refresca pasados {op.DiasRefresco})");
        }

        return new DecisionExamen(TipoDecisionExamen.BajaAuc,
            $"no se promueve: {m1.Articulo} {m1.Nombre} del candidato baja {m1.Magnitud(-dAuc)}, más que la tolerancia del empate ({m1.Magnitud(op.MaxBajadaAuc)}; {p})");
    }

    /// <summary>
    /// Lo que dicen los avisos, sin flechas que se puedan leer al revés: «activo P@20 45,7 % · candidato 46,7 %; activo AUC 0,717 ·
    /// candidato 0,714; examen: 1.850 contactos (420 positivos) desde el 18/12/2026».
    /// </summary>
    public static string Comparacion(MetricasPuerta? activo, MetricasPuerta candidato, int k, PeriodoExamen? periodo, ConteoExamen? examen)
        => Comparacion(activo, candidato, DescripcionExamen.Llamadas(k), periodo?.Mitad, examen);

    /// <summary>Carlos, 14/12/26: la misma, con los nombres de <paramref name="nombres"/>; primero la secundaria y después la principal.</summary>
    public static string Comparacion(MetricasPuerta? activo, MetricasPuerta candidato, DescripcionExamen nombres, DateTime? desde, ConteoExamen? examen)
    {
        MetricaExamen m1 = nombres.Principal;
        MetricaExamen m2 = nombres.Secundaria;
        string texto = $"activo {m2.Nombre} {(activo == null ? "—" : m2.Valor(activo.PrecisionK))} · candidato {m2.Valor(candidato.PrecisionK)}; " +
                       $"activo {m1.Nombre} {(activo == null ? "—" : m1.Valor(activo.Auc))} · candidato {m1.Valor(candidato.Auc)}";
        if (desde != null && examen != null)
            texto += $"; examen: {Casos(examen, nombres)} desde el {desde:dd/MM/yyyy}";
        return texto;
    }

    /// <summary>«1.850 contactos (420 positivos)».</summary>
    public static string Contactos(ConteoExamen c) => Casos(c, new DescripcionExamen());

    /// <summary>Carlos, 14/12/26: «1.850 contactos (420 positivos)» o «2.400 sesiones (3.100 positivos)», según <paramref name="nombres"/>.</summary>
    public static string Casos(ConteoExamen c, DescripcionExamen nombres)
        => $"{c.Contactos.ToString("N0", Es)} {(c.Contactos == 1 ? nombres.CasoSingular : nombres.CasoPlural)} ({c.Positivos.ToString("N0", Es)} {(c.Positivos == 1 ? "positivo" : "positivos")})";

    private static string Dias(int n) => n == 1 ? "1 día" : $"{n} días";

    internal static string Signo(double v, string formato) => (v >= 0 ? "+" : "−") + Math.Abs(v).ToString(formato, Es);
}
