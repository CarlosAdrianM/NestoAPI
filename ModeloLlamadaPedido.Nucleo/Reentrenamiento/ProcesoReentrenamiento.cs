using System.Diagnostics;
using System.Text;
using Microsoft.ML;
using ModeloLlamadaPedido.Datos;
using ModeloLlamadaPedido.Entrenamiento;
using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Features;

namespace ModeloLlamadaPedido.Reentrenamiento;

/// <summary>
/// NestoAPI#603 c3 / #619: el reentrenamiento entero salvo la lectura de la BD y la promoción, para que la consola y el job
/// de la API hagan exactamente lo mismo:
/// <list type="number">
/// <item>Dataset (una fila por contacto) y partición temporal: validación = los últimos <c>MesesValidacion</c> meses.</item>
/// <item>Modelo nuevo entrenado con la parte de entrenamiento y comparado en la validación con el de producción (puntuado con
/// <see cref="ModeloContactoEntrada"/>, como la API) y con las bases (informativo: ahí el actual juega en casa).</item>
/// <item>Puerta (Carlos, 14/12/26): EXAMEN ACUMULADO (<see cref="ExamenAcumulado"/>, <see cref="PuertaExamen"/>). Lo que el activo
/// no vio, [C, H), se parte en M: el candidato de examen aprende con lo anterior a M y los dos se examinan con [M, H). Sin examen
/// suficiente no se promueve (y el examen se acumula).</item>
/// <item><see cref="EntrenarFinalYGuardar"/>: el modelo que se guarda se reentrena con TODO el dataset.</item>
/// </list>
/// </summary>
public sealed class ProcesoReentrenamiento : IResultadoReentrenamiento
{
    private readonly OpcionesReentrenamiento _op;
    private readonly MLContext _ml;
    private readonly List<FilaEntrenamiento> _filas;
    private readonly List<FilaEntrenamiento> _entrenamiento;
    private readonly List<FilaEntrenamiento> _validacion;
    private readonly Action<string> _log;
    private readonly DateTime _hoy;

    public DateTime Desde { get; }
    public DateTime Hasta { get; }
    public DateTime Corte { get; }
    public int Contactos => _filas.Count;
    public int Positivos => _filas.Count(f => f.Label);
    public int ContactosEntrenamiento => _entrenamiento.Count;
    public int ContactosValidacion => _validacion.Count;

    /// <summary>False si no hay con qué entrenar y validar (entonces <see cref="Decision"/> no promueve).</summary>
    public bool DatosSuficientes { get; private set; }
    /// <summary>Tabla de la validación temporal (informativa).</summary>
    public string Tabla { get; private set; } = "";
    public string TablaCalibracion { get; private set; } = "";
    /// <summary>Tabla de la puerta con los contactos no vistos ("" si la puerta usa la validación de arriba).</summary>
    public string TablaPuerta { get; private set; } = "";
    public bool HayModeloActual { get; private set; }
    /// <summary>Día desde el que compara la puerta.</summary>
    public DateTime CortePuerta { get; private set; }
    public bool PuertaConContactosNoVistos { get; private set; }
    public MetricasPuerta Nuevo { get; private set; } = new(double.NaN, double.NaN);
    public MetricasPuerta? Actual { get; private set; }
    public DecisionPuerta Decision { get; private set; } = new(false, "");
    /// <summary>Carlos, 14/12/26: la puerta del examen acumulado.</summary>
    public ResultadoExamen Examen { get; private set; } = new();
    /// <summary>«activo P@20 45,7 % · candidato 46,7 %; activo AUC 0,717 · candidato 0,714; examen: …» ("" si no hubo examen).</summary>
    public string Comparacion => Examen.Comparacion;
    public OpcionesReentrenamiento Opciones => _op;

    private ProcesoReentrenamiento(DatosCrudos datos, OpcionesReentrenamiento op, DateTime hoy, Action<string>? log)
    {
        _op = op;
        _log = log ?? (_ => { });
        _hoy = hoy.Date;
        _ml = Entrenador.CrearContexto();
        (Desde, Hasta, Corte) = VentanaReentrenamiento.Calcular(hoy, op.Completo, op.Meses, op.MesesValidacion);
        _filas = ConstructorDataset.Construir(datos, Desde, Hasta, op.Completo ? null : op.Vendedor).Filas;
        (List<int> iEntrenamiento, List<int> iValidacion) = ConstructorDataset.Particion(_filas, Corte);
        _entrenamiento = iEntrenamiento.Select(i => _filas[i]).ToList();
        _validacion = iValidacion.Select(i => _filas[i]).ToList();
    }

    /// <summary>Construye el dataset, entrena, compara y decide (sin guardar nada).</summary>
    /// <param name="datos">Lo leído de la BD (<see cref="RepositorioDatosSql"/>) para la misma ventana.</param>
    /// <param name="op">Qué se entrena y contra qué se compara.</param>
    /// <param name="hoy">Día del reentrenamiento (la ventana termina 8 días antes).</param>
    /// <param name="log">Progreso legible (la consola lo escribe en pantalla).</param>
    public static ProcesoReentrenamiento Evaluar(DatosCrudos datos, OpcionesReentrenamiento op, DateTime hoy, Action<string>? log = null)
    {
        var r = new ProcesoReentrenamiento(datos, op, hoy, log);
        r.EvaluarInterno();
        return r;
    }

    private void EvaluarInterno()
    {
        var reloj = Stopwatch.StartNew();
        if (_filas.Count > 0)
            _log($"Dataset: {_filas.Count} contactos ({Informe.Pct(_filas.Average(f => f.Label ? 1.0 : 0.0))} positivos, " +
                 $"{_filas.Count(f => f.SinHistorial > 0)} sin historial). Entrenamiento {_entrenamiento.Count} ({_entrenamiento.Count(f => f.Label)} +), " +
                 $"validación {_validacion.Count} ({_validacion.Count(f => f.Label)} +).");
        if (_entrenamiento.Count == 0 || _validacion.Count == 0 || _entrenamiento.All(f => f.Label) || _entrenamiento.All(f => !f.Label))
        {
            DatosSuficientes = false;
            Decision = new DecisionPuerta(false, "no hay datos suficientes para entrenar y validar");
            Examen = new ResultadoExamen { K = _op.K, Decision = new DecisionExamen(TipoDecisionExamen.SinMetricas, Decision.Motivo) };
            _log("No hay datos suficientes para entrenar y validar.");
            return;
        }
        DatosSuficientes = true;

        List<bool> etiquetas = _validacion.Select(f => f.Label).ToList();
        var resultados = new List<FilaInforme>();
        FilaInforme? filaNuevo = null;
        IEnumerable<string> trainers = _op.EvaluarAlternativas
            ? new[] { Entrenador.LIGHTGBM, Entrenador.FASTTREE }
            : new[] { _op.Trainer };
        foreach (string trainer in trainers)
        {
            Entrenador.AsignarPesos(_entrenamiento, _op.Pesos);
            ITransformer modelo = Entrenador.Entrenar(_ml, _entrenamiento, trainer, _op.Pesos);
            List<float> p = Entrenador.Probabilidades(_ml, modelo, _validacion);
            var fila = new FilaInforme($"Nuevo {trainer}{(_op.Pesos ? " (pesos)" : "")}", Metricas.Auc(p, etiquetas),
                Metricas.PrecisionEnK(_validacion, p, _op.K), Metricas.Calibracion(p, etiquetas));
            resultados.Add(fila);
            if (trainer == _op.Trainer) filaNuevo = fila;
        }
        _log($"Modelo nuevo entrenado y validado en {reloj.Elapsed.TotalSeconds:0.0} s.");

        // El de producción se puntúa con la MISMA clase de entrada que usa la API (ModeloContactoEntrada) y sobre la MISMA
        // validación temporal.
        FilaInforme? filaActual = null;
        ITransformer? actual = null;
        if (!string.IsNullOrEmpty(_op.ModeloActual) && File.Exists(_op.ModeloActual))
        {
            actual = Entrenador.Cargar(_ml, _op.ModeloActual!);
            HayModeloActual = true;
            List<float> p = Entrenador.Probabilidades(_ml, actual, _validacion);
            filaActual = new FilaInforme($"Actual ({File.GetLastWriteTime(_op.ModeloActual):dd/MM/yyyy})", Metricas.Auc(p, etiquetas),
                Metricas.PrecisionEnK(_validacion, p, _op.K), Metricas.Calibracion(p, etiquetas));
            resultados.Add(filaActual);
        }
        else
        {
            _log($"No se encuentra el modelo actual ({_op.ModeloActual ?? "sin ruta"}): no se compara.");
        }

        if (_op.EvaluarAlternativas)
        {
            List<float> porPedidos = _validacion.Select(f => f.Pedidos12Meses + f.Importe12Meses / 1e7f).ToList(); // desempate por importe
            resultados.Add(new FilaInforme("Base: pedidos en 12 meses", Metricas.Auc(porPedidos, etiquetas), Metricas.PrecisionEnK(_validacion, porPedidos, _op.K), null));
            List<float> porConversion = _validacion.Select(f => f.TasaConversionCliente).ToList();
            resultados.Add(new FilaInforme("Base: tasa de conversión", Metricas.Auc(porConversion, etiquetas), Metricas.PrecisionEnK(_validacion, porConversion, _op.K), null));
        }

        Tabla = Informe.Tabla(resultados, _op.K);
        TablaCalibracion = Informe.TablaCalibracion(resultados);
        _log("");
        _log($"Validación ({Corte:dd/MM/yyyy} – {Hasta.AddDays(-1):dd/MM/yyyy}), precision@{_op.K} por vendedor y mes (un contacto por cliente y mes):");
        _log(Tabla);
        _log("Calibración (el motor de la API usa p ≥ 0,6 para la prioridad Máxima):");
        _log(TablaCalibracion);

        // Puerta (Carlos, 14/12/26): EXAMEN ACUMULADO Y CON DATOS NUEVOS DE VERDAD. El periodo que el activo no vio, [C, H), se
        // parte por la mitad en M; el candidato de examen aprende con lo anterior a M (ha visto [C, M), que el activo no vio) y
        // los dos se examinan SOLO con [M, H), que ninguno ha visto. Antes el candidato se entrenaba con el MISMO corte que el
        // activo (veían casi lo mismo: la diferencia era ruido) y se comparaba con una semana.
        Examen = ExamenAcumulado.Ejecutar(_filas, Hasta, actual == null ? null : _op.CorteActual ?? Corte, _op, ExamenAcumulado.Contar,
            (entrenamiento, examen) =>
            {
                Entrenador.AsignarPesos(entrenamiento, _op.Pesos);
                ITransformer candidato = Entrenador.Entrenar(_ml, entrenamiento, _op.Trainer, _op.Pesos);
                return Entrenador.Probabilidades(_ml, candidato, examen);
            },
            actual == null ? null : examen => Entrenador.Probabilidades(_ml, actual, examen),
            DiasActivo(_op.FechaActivo, _hoy), $"Candidato {_op.Trainer}{(_op.Pesos ? " (pesos)" : "")}", filaActual?.Modelo ?? "Activo", _log);
        AplicarExamen(filaNuevo, filaActual);
        _log($"Evaluación terminada en {reloj.Elapsed.TotalSeconds:0.0} s.");
    }

    /// <summary>Días del activo el día del reentrenamiento (null si no se sabe cuándo se promovió).</summary>
    internal static int? DiasActivo(DateTime? fechaActivo, DateTime hoy)
        => fechaActivo == null ? null : Math.Max(0, (hoy.Date - fechaActivo.Value.Date).Days);

    /// <summary>
    /// Las propiedades de siempre (las usa la consola) a partir del examen. Sin examen, <see cref="Nuevo"/> y <see cref="Actual"/> son
    /// las de la validación de siempre (informativas: no deciden nada).
    /// </summary>
    private void AplicarExamen(FilaInforme? filaNuevo, FilaInforme? filaActual)
    {
        Nuevo = Examen.Decision.HuboExamen || filaNuevo == null ? Examen.Candidato : new MetricasPuerta(filaNuevo.Precision.Media, filaNuevo.Auc);
        Actual = Examen.Decision.HuboExamen ? Examen.Activo
            : filaActual == null ? null : new MetricasPuerta(filaActual.Precision.Media, filaActual.Auc);
        PuertaConContactosNoVistos = Examen.Decision.HuboExamen;
        CortePuerta = Examen.Periodo?.Mitad ?? Corte;
        TablaPuerta = Examen.Tabla;
        Decision = new DecisionPuerta(Examen.Decision.Promover, Examen.MotivoCompleto);
    }

    /// <summary>
    /// Reentrena con TODO el dataset (entrenamiento + validación), lo guarda en <paramref name="ruta"/> con el esquema de
    /// <see cref="ModeloContactoEntrada"/> y comprueba la ida y vuelta (cargarlo y puntuar unas filas con la clase de la API).
    /// Devuelve esas probabilidades de prueba.
    /// </summary>
    public List<float> EntrenarFinalYGuardar(string ruta)
    {
        if (!DatosSuficientes) throw new InvalidOperationException("No hay datos suficientes para entrenar el modelo final");
        Entrenador.AsignarPesos(_filas, _op.Pesos);
        ITransformer final = Entrenador.Entrenar(_ml, _filas, _op.Trainer, _op.Pesos);
        Entrenador.Guardar(_ml, final, ruta);
        ITransformer cargado = Entrenador.Cargar(_ml, ruta);
        List<float> prueba = Entrenador.Probabilidades(_ml, cargado, _validacion.Take(5));
        if (prueba.Count == 0 || prueba.Any(float.IsNaN))
            throw new InvalidOperationException($"El modelo guardado en {ruta} no puntúa bien en la ida y vuelta");
        _log($"Modelo guardado en {ruta} (ida y vuelta OK: {string.Join("; ", prueba.Select(x => x.ToString("0.000")))}).");
        return prueba;
    }

    /// <summary>La regla de la puerta en el README (la misma para el general y el de subgrupo).</summary>
    internal static string ReglaPuertaTexto(OpcionesReentrenamiento op)
        => $"- Regla: lo que el modelo activo no vio (desde su corte C hasta el fin de la ventana H) se parte por la mitad en M. El candidato de " +
           $"examen aprende con lo anterior a M y los dos se examinan SOLO con [M, H), que ninguno ha visto. Hace falta un examen suficiente: " +
           $"{op.MinDiasExamen} días en cada mitad, {op.MinContactosExamen} contactos y {op.MinPositivosExamen} positivos en el examen; si no, " +
           $"no se promueve y el examen se acumula semana a semana. Con examen, se promueve si GANA (AUC mayor y la P@{op.K} no baja más de " +
           $"{Informe.Num(op.MaxBajadaPrecision * 100, "0.0")} puntos) o si EMPATA (AUC dentro de ±{Informe.Num(op.MaxBajadaAuc, "0.000")} y la P@{op.K} " +
           $"dentro de su tolerancia) y el activo tiene más de {op.DiasRefresco} días. Nunca si bajan las dos métricas a la vez. El modelo que se " +
           "guarda al promover es el entrenado con TODO el dataset.";

    /// <param name="rutaModelo">Zip guardado (null si no se guardó).</param>
    /// <param name="resultado">Lo que se hizo con la decisión («pasa», «no pasa», «pasa (simulación…)»); null si no se aplicó la puerta.</param>
    /// <param name="comoReentrenar">Sección final con cómo lanzarlo (cada llamante pone la suya).</param>
    public string Readme(string? rutaModelo, string? resultado, string comoReentrenar)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Modelo de llamadas — {DateTime.Now:dd/MM/yyyy HH:mm} (NestoAPI#603 c3, #619)");
        sb.AppendLine();
        if (rutaModelo != null)
            sb.AppendLine($"- Fichero: `{Path.GetFileName(rutaModelo)}` — trainer **{_op.Trainer}**{(_op.Pesos ? " con pesos de clase" : "")}, reentrenado con todo el dataset.");
        sb.AppendLine($"- Alcance: {_op.Alcance}. Contactos del {Desde:dd/MM/yyyy} al {Hasta.AddDays(-1):dd/MM/yyyy}: {Contactos} ({Positivos} positivos).");
        sb.AppendLine($"- Validación temporal desde {Corte:dd/MM/yyyy}: entrenamiento {ContactosEntrenamiento}, validación {ContactosValidacion} (hueco de 7 días).");
        sb.AppendLine($"- Comparado con el modelo actual: {(HayModeloActual ? _op.ModeloActual : "(sin modelo actual)")} (puntuado con ModeloContactoEntrada sobre la misma validación).");
        sb.AppendLine("- Positivo = rapport T/V/W Estado 0 con Pedido = 1, o pedido del cliente en los 7 días siguientes (CabPedidoVta/LinPedidoVta TipoLinea 1, base > 0, NotaEntrega 0, Estado ≥ -1).");
        sb.AppendLine();
        if (resultado != null)
        {
            sb.AppendLine("## Puerta de calidad (examen acumulado, 14/12/26)");
            sb.AppendLine();
            sb.AppendLine($"- Resultado: **{resultado}** — {Decision.Motivo}.");
            sb.AppendLine(ReglaPuertaTexto(_op));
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
        sb.AppendLine($"## Resultados en validación (precision@{_op.K} por vendedor y mes)");
        sb.AppendLine();
        sb.AppendLine("El modelo actual ya vio al entrenar la parte de esta validación anterior a su fecha: aquí juega en casa (solo informativo).");
        sb.AppendLine();
        sb.AppendLine(Tabla);
        sb.AppendLine("## Calibración");
        sb.AppendLine();
        sb.AppendLine(TablaCalibracion);
        sb.AppendLine("## Entrada del modelo");
        sb.AppendLine();
        sb.AppendLine("Clase `ModeloContactoEntrada` del núcleo (NestoAPI/ModeloLlamadaPedido.Nucleo/Features), la MISMA que usa la API para " +
                      "puntuar: nombres y tipos exactos (ML.NET enlaza por nombre). Cálculo en `CalculadoraFeatures` (d = día del contacto).");
        sb.AppendLine();
        sb.AppendLine("Salida: `PredictedLabel` (bool), `Score` (float), `Probability` (float).");
        sb.AppendLine();
        sb.AppendLine("## Cómo reentrenar");
        sb.AppendLine();
        sb.AppendLine(comoReentrenar);
        return sb.ToString();
    }
}
