using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Features;

namespace ModeloLlamadaPedido.Reentrenamiento;

/// <summary>Lo que ha pasado en la puerta del examen acumulado (Carlos, 14/12/26): periodo, conteos, métricas y decisión.</summary>
public sealed class ResultadoExamen
{
    /// <summary>[C, M, H). Null sin modelo activo (no hay corte).</summary>
    public PeriodoExamen? Periodo { get; set; }
    /// <summary>Contactos y positivos de [C, H).</summary>
    public ConteoExamen DesdeCorte { get; set; } = ConteoExamen.Vacio;
    /// <summary>Contactos y positivos de [M, H): el examen.</summary>
    public ConteoExamen Examen { get; set; } = ConteoExamen.Vacio;
    /// <summary>Filas con las que aprendió el candidato de examen (las anteriores a M, con el hueco de 7 días).</summary>
    public int FilasCandidato { get; set; }
    /// <summary>Filas del examen (en el de subgrupo, contacto × subgrupo; en el general, igual que los contactos).</summary>
    public int FilasExamen { get; set; }
    public MetricasPuerta? Activo { get; set; }
    public MetricasPuerta Candidato { get; set; } = new(double.NaN, double.NaN);
    public DecisionExamen Decision { get; set; } = new(TipoDecisionExamen.SinModeloActivo, "");
    /// <summary>Días del activo al decidir (null = no hay modelo propio que refrescar).</summary>
    public int? DiasActivo { get; set; }
    /// <summary>Tabla markdown del examen ("" si no lo hubo).</summary>
    public string Tabla { get; set; } = "";
    public int K { get; set; }

    /// <summary>«activo P@20 … · candidato …; activo AUC … · candidato …; examen: N contactos (P positivos) desde el …» o "" sin examen.</summary>
    public string Comparacion => Decision.HuboExamen ? PuertaExamen.Comparacion(Activo, Candidato, K, Periodo, Examen) : "";

    /// <summary>El motivo con la comparación detrás (lo que va en los avisos y en el registro).</summary>
    public string MotivoCompleto => Comparacion.Length == 0 ? Decision.Motivo : $"{Decision.Motivo}; {Comparacion}";
}

/// <summary>
/// El examen acumulado, común al modelo general y al de subgrupo (cambian el tipo de fila y cómo se entrena y puntúa). Sin E/S.
/// </summary>
internal static class ExamenAcumulado
{
    /// <param name="filas">Todas las filas de la ventana (antes de H).</param>
    /// <param name="hasta">H, fin (excluido) de la ventana.</param>
    /// <param name="corteActivo">C, primer día que el activo no vio; null sin activo.</param>
    /// <param name="contar">Contactos distintos y positivos de unas filas.</param>
    /// <param name="entrenarYPuntuar">Entrena un candidato con la primera lista y puntúa la segunda.</param>
    /// <param name="puntuarActivo">Puntúa con el activo; null sin activo.</param>
    /// <param name="diasActivo">Ver <see cref="PuertaExamen.Decidir"/>.</param>
    internal static ResultadoExamen Ejecutar<T>(IReadOnlyList<T> filas, DateTime hasta, DateTime? corteActivo, OpcionesReentrenamiento op,
        Func<IReadOnlyList<T>, ConteoExamen> contar, Func<List<T>, List<T>, List<float>> entrenarYPuntuar,
        Func<List<T>, List<float>>? puntuarActivo, int? diasActivo, string nombreCandidato, string nombreActivo, Action<string> log)
        where T : IFilaEvaluable
    {
        var r = new ResultadoExamen { K = op.K, DiasActivo = diasActivo };
        if (puntuarActivo == null || corteActivo == null)
        {
            r.Decision = new DecisionExamen(TipoDecisionExamen.SinModeloActivo, "no hay modelo activo con el que comparar: no se promueve a ciegas");
            return r;
        }

        OpcionesPuertaExamen puerta = op.Puerta();
        PeriodoExamen periodo = PuertaExamen.Partir(corteActivo.Value, hasta);
        r.Periodo = periodo;
        List<T> desdeCorte = filas.Where(f => f.Fecha.Date >= periodo.CorteActivo && f.Fecha.Date < periodo.Fin).ToList();
        r.DesdeCorte = contar(desdeCorte);
        (List<int> iEnt, List<int> iExamen) = ConstructorDataset.Particion(filas, periodo.Mitad);
        List<T> examen = iExamen.Select(i => filas[i]).Where(f => f.Fecha.Date < periodo.Fin).ToList();
        r.Examen = contar(examen);
        r.FilasExamen = examen.Count;

        DecisionExamen? insuficiente = PuertaExamen.Suficiencia(periodo, r.DesdeCorte, r.Examen, puerta);
        if (insuficiente != null)
        {
            r.Decision = insuficiente;
            log($"Puerta: {insuficiente.Motivo}.");
            return r;
        }

        List<T> entrenamiento = iEnt.Select(i => filas[i]).ToList();
        r.FilasCandidato = entrenamiento.Count;
        if (!entrenamiento.Any(f => f.Label) || !entrenamiento.Any(f => !f.Label))
        {
            r.Decision = new DecisionExamen(TipoDecisionExamen.SinMetricas, "no hay con qué entrenar el candidato de examen (le falta alguna de las dos clases)");
            return r;
        }

        List<float> pCandidato = entrenarYPuntuar(entrenamiento, examen);
        List<float> pActivo = puntuarActivo(examen);
        FilaInforme filaCandidato = Fila(nombreCandidato, examen, pCandidato, op.K);
        FilaInforme filaActivo = Fila(nombreActivo, examen, pActivo, op.K);
        r.Candidato = new MetricasPuerta(filaCandidato.Precision.Media, filaCandidato.Auc);
        r.Activo = new MetricasPuerta(filaActivo.Precision.Media, filaActivo.Auc);
        r.Decision = PuertaExamen.Decidir(r.Activo, r.Candidato, diasActivo, op.K, puerta);
        r.Tabla = $"Examen: {PuertaExamen.Contactos(r.Examen)} del {periodo.Mitad:dd/MM/yyyy} al {periodo.Fin.AddDays(-1):dd/MM/yyyy} ({examen.Count} filas), " +
                  $"que no ha visto ninguno de los dos. El candidato aprendió con {entrenamiento.Count} filas anteriores al {periodo.Mitad:dd/MM/yyyy} " +
                  $"(las del {periodo.CorteActivo:dd/MM/yyyy} en adelante, el activo no las vio).{Environment.NewLine}{Environment.NewLine}" +
                  Informe.Tabla(new List<FilaInforme> { filaActivo, filaCandidato }, op.K);
        log("Puerta, examen acumulado con datos que ninguno de los dos vio:");
        log(r.Tabla);
        log($"Puerta: {r.MotivoCompleto}.");
        return r;
    }

    private static FilaInforme Fila<T>(string nombre, List<T> filas, List<float> p, int k) where T : IFilaEvaluable
    {
        List<bool> etiquetas = filas.Select(f => f.Label).ToList();
        return new FilaInforme(nombre, Metricas.Auc(p, etiquetas), Metricas.PrecisionEnK(filas, p, k), Metricas.Calibracion(p, etiquetas));
    }

    /// <summary>Contactos distintos (cliente y día) y filas positivas.</summary>
    internal static ConteoExamen Contar<T>(IReadOnlyList<T> filas) where T : IFilaEvaluable
        => new(filas.Select(f => (f.ClienteId, f.Fecha.Date)).Distinct().Count(), filas.Count(f => f.Label));
}
