using System.Diagnostics;
using System.Text;
using Microsoft.ML;
using ModeloLlamadaPedido.Datos;
using ModeloLlamadaPedido.Entrenamiento;
using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Features;

namespace ModeloLlamadaPedido.Reentrenamiento;

/// <summary>
/// NestoAPI#618: reentrenamiento del modelo por subgrupo (objetivo: pedido en ≤ 7 días que INCLUYA el subgrupo), con la misma
/// ventana, partición temporal y puerta que el general (<see cref="ProcesoReentrenamiento"/>):
/// <list type="number">
/// <item>Dataset por contacto y subgrupo (<see cref="ConstructorDatasetSubgrupo"/>); validación = los últimos <c>MesesValidacion</c> meses.</item>
/// <item>Con qué se compara («actual»): el modelo por subgrupo de producción si existe; si no, LO QUE SE HACE HOY, el modelo
/// general con el subgrupo pisando GrupoSubgrupoMasVendido. Así el primero solo entra si gana a eso.</item>
/// <item>Puerta (Carlos, 14/12/26): el examen acumulado del general (<see cref="ExamenAcumulado"/>). P@20 por vendedor, mes y
/// subgrupo (la lista que ve el vendedor al elegir un subgrupo).</item>
/// <item>Informativas: el «interino» de la issue, P(pedido) × (pedidos con el subgrupo en 12 m + 0,5) / (pedidos 12 m + 1), y
/// «pedidos con el subgrupo en 12 m».</item>
/// </list>
/// </summary>
public sealed class ProcesoReentrenamientoSubgrupo : IResultadoReentrenamiento
{
    private readonly OpcionesReentrenamiento _op;
    private readonly MLContext _ml;
    private readonly List<FilaEntrenamientoSubgrupo> _filas;
    private readonly List<FilaEntrenamientoSubgrupo> _entrenamiento;
    private readonly List<FilaEntrenamientoSubgrupo> _validacion;
    private readonly Action<string> _log;
    private readonly DateTime _hoy;

    public DateTime Desde { get; }
    public DateTime Hasta { get; }
    public DateTime Corte { get; }
    /// <summary>Filas (contacto × subgrupo).</summary>
    public int Contactos => _filas.Count;
    public int Positivos => _filas.Count(f => f.Label);
    public int ContactosDistintos => _filas.Select(f => (f.ClienteId, f.Fecha)).Distinct().Count();
    public bool DatosSuficientes { get; private set; }
    public string Tabla { get; private set; } = "";
    public string TablaCalibracion { get; private set; } = "";
    public string TablaPuerta { get; private set; } = "";
    /// <summary>Con qué se ha comparado: «modelo por subgrupo», «general con el subgrupo pisado» o "" si con nada.</summary>
    public string Comparado { get; private set; } = "";
    public bool HayModeloActual { get; private set; }
    public DateTime CortePuerta { get; private set; }
    public bool PuertaConContactosNoVistos { get; private set; }
    public MetricasPuerta Nuevo { get; private set; } = new(double.NaN, double.NaN);
    public MetricasPuerta? Actual { get; private set; }
    public DecisionPuerta Decision { get; private set; } = new(false, "");
    /// <summary>Carlos, 14/12/26: la puerta del examen acumulado.</summary>
    public ResultadoExamen Examen { get; private set; } = new();
    /// <summary>«activo P@20 … · candidato …; activo AUC … · candidato …; examen: …» ("" si no hubo examen).</summary>
    public string Comparacion => Examen.Comparacion;
    public OpcionesReentrenamiento Opciones => _op;

    private ProcesoReentrenamientoSubgrupo(DatosCrudos datos, OpcionesReentrenamiento op, DateTime hoy, Action<string>? log)
    {
        _op = op;
        _log = log ?? (_ => { });
        _hoy = hoy.Date;
        _ml = Entrenador.CrearContexto();
        (Desde, Hasta, Corte) = VentanaReentrenamiento.Calcular(hoy, op.Completo, op.Meses, op.MesesValidacion);
        _filas = ConstructorDatasetSubgrupo.Construir(datos, Desde, Hasta, op.Completo ? null : op.Vendedor);
        (List<int> iEnt, List<int> iVal) = ConstructorDataset.Particion(_filas, Corte);
        _entrenamiento = iEnt.Select(i => _filas[i]).ToList();
        _validacion = iVal.Select(i => _filas[i]).ToList();
    }

    /// <param name="datos">Leído con <c>incluirSubgrupos: true</c> (si no, no hay filas).</param>
    public static ProcesoReentrenamientoSubgrupo Evaluar(DatosCrudos datos, OpcionesReentrenamiento op, DateTime hoy, Action<string>? log = null)
    {
        var r = new ProcesoReentrenamientoSubgrupo(datos, op, hoy, log);
        r.EvaluarInterno();
        return r;
    }

    private static bool Entrenable(List<FilaEntrenamientoSubgrupo> filas) => filas.Any(f => f.Label) && filas.Any(f => !f.Label);

    private FilaInforme Fila(string nombre, List<FilaEntrenamientoSubgrupo> filas, List<float> p, bool calibracion = true)
    {
        List<bool> etiquetas = filas.Select(f => f.Label).ToList();
        return new FilaInforme(nombre, Metricas.Auc(p, etiquetas), Metricas.PrecisionEnK(filas, p, _op.K), calibracion ? Metricas.Calibracion(p, etiquetas) : null);
    }

    private string NombreNuevo => $"Nuevo por subgrupo {_op.Trainer}{(_op.Pesos ? " (pesos)" : "")}";

    private void EvaluarInterno()
    {
        var reloj = Stopwatch.StartNew();
        if (_filas.Count > 0)
            _log($"Dataset por subgrupo: {_filas.Count} filas de {ContactosDistintos} contactos ({Informe.Pct(_filas.Average(f => f.Label ? 1.0 : 0.0))} positivas). " +
                 $"Entrenamiento {_entrenamiento.Count} ({_entrenamiento.Count(f => f.Label)} +), validación {_validacion.Count} ({_validacion.Count(f => f.Label)} +).");
        if (_entrenamiento.Count == 0 || _validacion.Count == 0 || !Entrenable(_entrenamiento))
        {
            DatosSuficientes = false;
            Decision = new DecisionPuerta(false, "no hay datos suficientes para entrenar y validar el modelo por subgrupo");
            Examen = new ResultadoExamen { K = _op.K, Decision = new DecisionExamen(TipoDecisionExamen.SinMetricas, Decision.Motivo) };
            _log("No hay datos suficientes para entrenar y validar el modelo por subgrupo.");
            return;
        }
        DatosSuficientes = true;

        EntrenadorSubgrupo.AsignarPesos(_entrenamiento, _op.Pesos);
        ITransformer nuevo = EntrenadorSubgrupo.Entrenar(_ml, _entrenamiento, _op.Trainer, _op.Pesos);
        var resultados = new List<FilaInforme> { Fila(NombreNuevo, _validacion, EntrenadorSubgrupo.Probabilidades(_ml, nuevo, _validacion)) };
        FilaInforme filaNuevo = resultados[0];

        // Con qué se compara: el de subgrupo de producción o, si no hay, lo que se hace hoy.
        ITransformer? general = Existe(_op.ModeloGeneral) ? Entrenador.Cargar(_ml, _op.ModeloGeneral!) : null;
        Func<IEnumerable<ModeloContactoSubgrupoEntrada>, List<float>>? puntuarActual = null;
        if (Existe(_op.ModeloActual))
        {
            ITransformer actual = Entrenador.Cargar(_ml, _op.ModeloActual!);
            puntuarActual = e => EntrenadorSubgrupo.Probabilidades(_ml, actual, e);
            Comparado = $"modelo por subgrupo ({File.GetLastWriteTime(_op.ModeloActual):dd/MM/yyyy})";
        }
        else if (general != null)
        {
            puntuarActual = e => EntrenadorSubgrupo.ProbabilidadesGeneralConSubgrupoPisado(_ml, general, e);
            Comparado = "hoy: modelo general con el subgrupo pisado";
        }
        HayModeloActual = puntuarActual != null;
        FilaInforme? filaActual = null;
        if (puntuarActual != null)
        {
            filaActual = Fila($"Actual ({Comparado})", _validacion, puntuarActual(_validacion));
            resultados.Add(filaActual);
        }
        else
        {
            _log("No hay modelo por subgrupo ni modelo general con el que comparar.");
        }

        if (general != null)
        {
            List<float> pGeneral = EntrenadorSubgrupo.ProbabilidadesGeneral(_ml, general, _validacion);
            resultados.Add(Fila("Interino: P(pedido) × frecuencia del subgrupo", _validacion,
                _validacion.Select((f, i) => pGeneral[i] * f.FrecuenciaSubgrupo).ToList(), calibracion: false));
        }
        resultados.Add(Fila("Base: pedidos con el subgrupo en 12 meses", _validacion,
            _validacion.Select(f => f.PedidosSubgrupo12Meses + f.CuotaImporteSubgrupo / 10f).ToList(), calibracion: false));

        Tabla = Informe.Tabla(resultados, _op.K);
        TablaCalibracion = Informe.TablaCalibracion(resultados);
        _log($"Validación por subgrupo ({Corte:dd/MM/yyyy} – {Hasta.AddDays(-1):dd/MM/yyyy}), precision@{_op.K} por vendedor, mes y subgrupo:");
        _log(Tabla);

        // Puerta (Carlos, 14/12/26): el mismo examen acumulado que el general. Con modelo por subgrupo, contra él y con su corte; sin él,
        // contra lo que se hace hoy (el general con el subgrupo pisado) y con el corte del general; entonces no hay modelo propio que
        // «refrescar» (FechaActivo null) y el primero tiene que GANAR, no le basta empatar.
        Examen = ExamenAcumulado.Ejecutar(_filas, Hasta, puntuarActual == null ? null : _op.CorteActual ?? Corte, _op, ExamenAcumulado.Contar,
            (entrenamiento, examen) =>
            {
                EntrenadorSubgrupo.AsignarPesos(entrenamiento, _op.Pesos);
                ITransformer candidato = EntrenadorSubgrupo.Entrenar(_ml, entrenamiento, _op.Trainer, _op.Pesos);
                return EntrenadorSubgrupo.Probabilidades(_ml, candidato, examen);
            },
            puntuarActual == null ? null : examen => puntuarActual(examen),
            ProcesoReentrenamiento.DiasActivo(_op.FechaActivo, _hoy), NombreNuevo.Replace("Nuevo", "Candidato"), filaActual?.Modelo ?? "Activo", _log);
        // Sin examen, las de la validación de siempre (informativas: no deciden nada).
        Nuevo = Examen.Decision.HuboExamen ? Examen.Candidato : new MetricasPuerta(filaNuevo.Precision.Media, filaNuevo.Auc);
        Actual = Examen.Decision.HuboExamen ? Examen.Activo
            : filaActual == null ? null : new MetricasPuerta(filaActual.Precision.Media, filaActual.Auc);
        PuertaConContactosNoVistos = Examen.Decision.HuboExamen;
        CortePuerta = Examen.Periodo?.Mitad ?? Corte;
        TablaPuerta = Examen.Tabla;
        string motivo = Examen.MotivoCompleto;
        if (HayModeloActual)
            motivo = $"{motivo} (contra el {Comparado})";
        Decision = new DecisionPuerta(Examen.Decision.Promover, motivo);
        _log($"Evaluación por subgrupo terminada en {reloj.Elapsed.TotalSeconds:0.0} s.");
    }

    private static bool Existe(string? ruta) => !string.IsNullOrEmpty(ruta) && File.Exists(ruta);

    /// <summary>Reentrena con TODO el dataset, lo guarda con el esquema de <see cref="ModeloContactoSubgrupoEntrada"/> y comprueba la ida y vuelta.</summary>
    public List<float> EntrenarFinalYGuardar(string ruta)
    {
        if (!DatosSuficientes) throw new InvalidOperationException("No hay datos suficientes para entrenar el modelo por subgrupo");
        EntrenadorSubgrupo.AsignarPesos(_filas, _op.Pesos);
        ITransformer final = EntrenadorSubgrupo.Entrenar(_ml, _filas, _op.Trainer, _op.Pesos);
        EntrenadorSubgrupo.Guardar(_ml, final, ruta);
        ITransformer cargado = Entrenador.Cargar(_ml, ruta);
        List<float> prueba = EntrenadorSubgrupo.Probabilidades(_ml, cargado, _validacion.Take(5));
        if (prueba.Count == 0 || prueba.Any(float.IsNaN))
            throw new InvalidOperationException($"El modelo por subgrupo guardado en {ruta} no puntúa bien en la ida y vuelta");
        _log($"Modelo por subgrupo guardado en {ruta} (ida y vuelta OK: {string.Join("; ", prueba.Select(x => x.ToString("0.000")))}).");
        return prueba;
    }

    public string Readme(string? rutaModelo, string? resultado, string comoReentrenar)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Modelo de llamadas por subgrupo — {DateTime.Now:dd/MM/yyyy HH:mm} (NestoAPI#618)");
        sb.AppendLine();
        if (rutaModelo != null)
            sb.AppendLine($"- Fichero: `{Path.GetFileName(rutaModelo)}` — trainer **{_op.Trainer}**, reentrenado con todo el dataset.");
        sb.AppendLine($"- Alcance: {_op.Alcance}. Contactos del {Desde:dd/MM/yyyy} al {Hasta.AddDays(-1):dd/MM/yyyy}: {ContactosDistintos} contactos, " +
                      $"{Contactos} filas contacto × subgrupo ({Positivos} positivas).");
        sb.AppendLine($"- Filas por contacto: los subgrupos comprados en los 24 meses anteriores (máximo {CalculadoraFeaturesSubgrupo.MAX_COMPRADOS_POR_CONTACTO}) " +
                      $"y {CalculadoraFeaturesSubgrupo.NO_COMPRADOS_POR_CONTACTO} no comprados al azar del catálogo.");
        sb.AppendLine("- Positiva = pedido del cliente en los 7 días siguientes con alguna línea del subgrupo (TipoLinea 1, base > 0, NotaEntrega 0, Estado ≥ -1, sin MMP).");
        sb.AppendLine($"- Validación temporal desde {Corte:dd/MM/yyyy}: entrenamiento {_entrenamiento.Count}, validación {_validacion.Count} filas.");
        sb.AppendLine($"- Comparado con: {(HayModeloActual ? Comparado : "(nada: no hay modelo por subgrupo ni general)")}.");
        sb.AppendLine();
        if (resultado != null)
        {
            sb.AppendLine("## Puerta de calidad (examen acumulado, 14/12/26)");
            sb.AppendLine();
            sb.AppendLine($"- Resultado: **{resultado}** — {Decision.Motivo}.");
            sb.AppendLine(ProcesoReentrenamiento.ReglaPuertaTexto(_op) + $" La P@{_op.K} es por vendedor, mes y subgrupo.");
            sb.AppendLine("- Mientras no haya modelo por subgrupo, se compara con lo que se hace hoy (modelo general con el subgrupo pisado) y con el corte " +
                          "del general; entonces empatar no basta: el primero tiene que ganar.");
            sb.AppendLine();
            if (TablaPuerta.Length > 0)
            {
                sb.AppendLine(TablaPuerta);
                sb.AppendLine();
            }
        }
        if (!DatosSuficientes)
        {
            sb.AppendLine("No hay datos suficientes para entrenar y validar.");
            return sb.ToString();
        }
        sb.AppendLine($"## Resultados en validación (precision@{_op.K} por vendedor, mes y subgrupo)");
        sb.AppendLine();
        sb.AppendLine(Tabla);
        sb.AppendLine("## Calibración");
        sb.AppendLine();
        sb.AppendLine(TablaCalibracion);
        sb.AppendLine("## Entrada del modelo");
        sb.AppendLine();
        sb.AppendLine("Clase `ModeloContactoSubgrupoEntrada` del núcleo (las features generales de `ModeloContactoEntrada` más las de relación " +
                      "cliente↔subgrupo, calculadas en `CalculadoraFeaturesSubgrupo`). La misma que usa la API.");
        sb.AppendLine();
        sb.AppendLine("## Cómo reentrenar");
        sb.AppendLine();
        sb.AppendLine(comoReentrenar);
        return sb.ToString();
    }
}
