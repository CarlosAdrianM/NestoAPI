using ModeloSugerenciasProductos.Entrenamiento;
using ModeloSugerenciasProductos.Evaluacion;
using System;
using System.Globalization;
using Examen = ModeloLlamadaPedido.Evaluacion;

namespace NestoAPI.Infraestructure.SugerenciasProductos
{
    /// <summary>Los umbrales del examen del modelo de sugerencias (appSettings ModeloSugerencias:*; los de aquí, por defecto).</summary>
    public sealed class OpcionesExamenSugerencias
    {
        internal const string CLAVE_MIN_MESES_APRENDIZAJE = "ModeloSugerencias:MinMesesAprendizaje";
        internal const string CLAVE_MIN_SESIONES_EXAMEN = "ModeloSugerencias:MinSesionesExamen";
        internal const string CLAVE_MAX_BAJADA_P3 = "ModeloSugerencias:MaxBajadaP3";
        internal const string CLAVE_MAX_BAJADA_NDCG = "ModeloSugerencias:MaxBajadaNdcg";
        internal const string CLAVE_DIAS_REFRESCO = "ModeloSugerencias:DiasRefresco";

        /// <summary>
        /// Meses de instantáneas que el candidato de examen aprende y el modelo en uso no vio. 1: el candidato tiene que haber visto al
        /// menos un mes nuevo; si no, los dos saben lo mismo y el examen solo mide el azar del entrenamiento.
        /// </summary>
        public int MinMesesAprendizaje { get; set; } = 1;
        /// <summary>
        /// Sesiones (pedidos con algún positivo) mínimas en el examen. Con 1.000, el error típico de la P@3 es de ~1 punto: lo justo para
        /// que la tolerancia del empate (0,5 puntos) no se la lleve el ruido de un examen pequeño.
        /// </summary>
        public int MinSesionesExamen { get; set; } = 1000;
        /// <summary>La tolerancia del EMPATE en P@3 (fracción: 0,005 = medio punto, lo mismo que se toleraba frente a «sin las features nuevas»).</summary>
        public double MaxBajadaP3 { get; set; } = 0.005;
        /// <summary>Lo que puede bajar la NDCG@3 sin dejar de ganar o empatar (0,01).</summary>
        public double MaxBajadaNdcg { get; set; } = 0.01;
        /// <summary>
        /// Con empate, se refresca si el modelo en uso tiene MÁS de estos días. 90 (no 28 como el de llamadas): se entrena una vez al mes y
        /// el examen solo llega meses después de cada promoción.
        /// </summary>
        public int DiasRefresco { get; set; } = 90;

        public static OpcionesExamenSugerencias Leer(Func<string, string> leerParametro)
        {
            var op = new OpcionesExamenSugerencias();
            op.MinMesesAprendizaje = Entero(leerParametro, CLAVE_MIN_MESES_APRENDIZAJE, op.MinMesesAprendizaje, 0);
            op.MinSesionesExamen = Entero(leerParametro, CLAVE_MIN_SESIONES_EXAMEN, op.MinSesionesExamen, 1);
            op.MaxBajadaP3 = Numero(leerParametro, CLAVE_MAX_BAJADA_P3, op.MaxBajadaP3);
            op.MaxBajadaNdcg = Numero(leerParametro, CLAVE_MAX_BAJADA_NDCG, op.MaxBajadaNdcg);
            op.DiasRefresco = Entero(leerParametro, CLAVE_DIAS_REFRESCO, op.DiasRefresco, 0);
            return op;
        }

        private static int Entero(Func<string, string> leer, string clave, int porDefecto, int minimo)
        {
            string valor = leer?.Invoke(clave);
            return int.TryParse(valor?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= minimo ? n : porDefecto;
        }

        private static double Numero(Func<string, string> leer, string clave, double porDefecto)
        {
            string valor = leer?.Invoke(clave)?.Trim().Replace(',', '.');
            return double.TryParse(valor, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n >= 0 && n < 1 ? n : porDefecto;
        }
    }

    /// <summary>Lo que ha decidido la puerta del modelo de sugerencias y con qué examen.</summary>
    public sealed class ExamenSugerencias
    {
        /// <summary>
        /// Pasaria (se promueve), NoPasaria o SinExamen (este último, solo si no se le dio la puerta anterior). Carlos 14/12/26: sin examen
        /// suficiente decide la puerta anterior y queda Pasaria/NoPasaria con <see cref="PorPuertaAnterior"/>.
        /// </summary>
        public EstadoEntrenamientoSugerencias Estado { get; set; }
        /// <summary>El tipo de la puerta común; null si no se llegó a ella (condición mínima, primer modelo, corte desconocido, error al medir).</summary>
        public Examen.TipoDecisionExamen? Tipo { get; set; }
        /// <summary>Corto: «condición mínima», «primer modelo», «sin corte», «sin examen», «examen»…</summary>
        public string Paso { get; set; }
        public string Motivo { get; set; }
        /// <summary>«activo P@3 … · candidato …; activo NDCG@3 … · candidato …; examen: N sesiones (P positivos) desde el …»; null si no hubo examen.</summary>
        public string Comparacion { get; set; }
        public DateTime? CorteActivo { get; set; }
        public DateTime CorteExamen { get; set; }
        public int MesesAprendizaje { get; set; }
        public int? DiasActivo { get; set; }
        public bool Promover => Estado == EstadoEntrenamientoSugerencias.Pasaria;
        public bool HuboExamen { get; set; }
        /// <summary>El modelo en uso medido en el examen (null si no se llegó a medirlo).</summary>
        public ResultadoRanking Activo { get; set; }
        /// <summary>El candidato de examen medido en la validación de esta ventana (el examen, si lo hay).</summary>
        public ResultadoRanking Candidato { get; set; }
        public int SesionesExamen => Candidato?.Sesiones ?? 0;
        public int PositivosExamen { get; set; }
        /// <summary>
        /// Carlos 14/12/26: true si todavía no había examen suficiente y lo ha decidido la PUERTA ANTERIOR (la de antes del 14/12/26: ganar a
        /// reglas-1 y no perder más de medio punto de P@3 frente a «sin las features nuevas»).
        /// </summary>
        public bool PorPuertaAnterior { get; set; }
        /// <summary>Por qué no hay examen todavía (con «faltan N meses» o las sesiones); null si lo hubo o no se llegó a mirarlo.</summary>
        public string MotivoSinExamen { get; set; }
        /// <summary>El tipo de decisión para el registro: el de la puerta común, «PuertaAnteriorSinExamen» o null.</summary>
        public string TipoDecision => PorPuertaAnterior ? TIPO_PUERTA_ANTERIOR : Tipo?.ToString();
        public const string TIPO_PUERTA_ANTERIOR = "PuertaAnteriorSinExamen";
        public const string PASO_PUERTA_ANTERIOR = "puerta anterior, sin examen";
    }

    /// <summary>
    /// Carlos, 14/12/26 («cada vez, mejores modelos, no peores»): la puerta del modelo 1 de sugerencias de productos. El mismo principio que la
    /// de llamadas (<see cref="Examen.PuertaExamen"/>): el candidato se compara con el MODELO EN USO, con datos que ninguno de los dos ha visto,
    /// y solo se promueve si gana, o si empata con un modelo en uso ya viejo; nunca si bajan las dos métricas. Función pura.
    /// <para>Dónde se parte. El modelo en uso se entrenó con las instantáneas hasta su <see cref="MetadatosModelo.UltimaInstantanea"/>, cuyas
    /// etiquetas llegan hasta el mes siguiente: su corte C es ese mes + 2 (<see cref="CorteDe"/>). El candidato de examen es el que el
    /// entrenamiento ya mide (instantáneas hasta Corte − 2, etiquetas hasta Corte) y el examen, su validación (Corte y los dos meses
    /// siguientes). Para que el examen no lo haya visto el modelo en uso hace falta Corte ≥ C, y para que el candidato haya aprendido algo
    /// nuevo, instantáneas de entrenamiento desde C (<see cref="OpcionesExamenSugerencias.MinMesesAprendizaje"/>). No se lee la BD dos
    /// veces: la partición ya existe.</para>
    /// <para>El orden: (1) la condición mínima de siempre, ganar a reglas-1 (si no, nunca); (2) sin modelo en uso, basta con ella (el primero
    /// tiene que ganar a las reglas, que es lo que se hace hoy); (3) sin saber el corte del modelo en uso, no se promueve a ciegas; (4) sin
    /// examen suficiente, SinExamen: se queda el que está y el examen se acumula; (5) la puerta común con la P@3 (top-3 como lo da la API) de
    /// principal y la NDCG@3 de secundaria. «Sin las features nuevas» ya no decide: es un dato del informe.</para>
    /// <para>Carlos 14/12/26 (después): con los valores por defecto no habría examen hasta el 12/06/2027 y ningún modelo nuevo entraría en medio
    /// año. Mientras no haya examen suficiente (paso 4, por meses o por sesiones), decide la PUERTA ANTERIOR (<see cref="PuertaAnterior"/>) y
    /// se promueve o no según ella, diciéndolo en el motivo («por la puerta anterior, sin examen»). Con examen, manda el examen.</para>
    /// </summary>
    public static class PuertaExamenSugerencias
    {
        public static readonly Examen.DescripcionExamen NOMBRES = new Examen.DescripcionExamen
        {
            Principal = new Examen.MetricaExamen("P@3", "la", true),
            Secundaria = new Examen.MetricaExamen("NDCG@3", "la", false),
            CasoSingular = "sesión",
            CasoPlural = "sesiones"
        };

        private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>
        /// El primer mes cuyas sesiones (features y etiquetas) no vio el modelo en uso: su última instantánea + 2 meses. Si el json no la
        /// tiene (modelos muy antiguos), la ventana que habría calculado el día que se entrenó (<see cref="MetadatosModelo.DatosHasta"/> o
        /// <see cref="MetadatosModelo.Fecha"/>); null si no hay nada.
        /// </summary>
        public static DateTime? CorteDe(MetadatosModelo meta)
        {
            if (meta == null)
            {
                return null;
            }
            if (meta.UltimaInstantanea != default)
            {
                return Mes(meta.UltimaInstantanea).AddMonths(2);
            }
            DateTime hoy = meta.DatosHasta != default ? meta.DatosHasta : meta.Fecha;
            if (hoy == default)
            {
                return null;
            }
            // La misma fórmula que VentanaEntrenamiento.Calcular: última instantánea = mes de (hoy − días de etiqueta) − 1
            DateTime ultima = Mes(hoy.Date.AddDays(-new OpcionesEntrenamiento().DiasEtiqueta)).AddMonths(-1);
            return ultima.AddMonths(2);
        }

        /// <param name="reglas">La condición mínima frente a reglas-1 (<see cref="ProcesoEntrenamiento.DecisionReglas"/>).</param>
        /// <param name="candidato">El candidato de examen en la validación (<see cref="ProcesoEntrenamiento.Modelo"/>).</param>
        /// <param name="hayActivo">Si hay un modelo en uso (un zip con PasaPuerta).</param>
        /// <param name="ficheroActivo">Su fichero, para los textos.</param>
        /// <param name="corteActivo"><see cref="CorteDe"/> del modelo en uso.</param>
        /// <param name="corteExamen">El corte de esta ventana (primera instantánea de validación).</param>
        /// <param name="ultimaEntrenamiento">La última instantánea con la que aprende el candidato de examen.</param>
        /// <param name="medirActivo">Mide el modelo en uso en la misma validación (cargar el zip y puntuar: caro). Solo se llama si se llega
        /// al examen; si lanza, no se promueve a ciegas.</param>
        /// <param name="positivosExamen">Positivos de las sesiones del examen.</param>
        /// <param name="diasActivo">Días desde que se entrenó el modelo en uso.</param>
        /// <param name="puertaAnterior">Carlos 14/12/26: la puerta de antes (<see cref="PuertaAnterior"/>), que decide mientras no hay examen
        /// suficiente. Null: sin examen, SinExamen (no se promueve), como el 14/12/26 por la mañana.</param>
        public static ExamenSugerencias Decidir(DecisionPuerta reglas, ResultadoRanking candidato, bool hayActivo, string ficheroActivo,
            DateTime? corteActivo, DateTime corteExamen, DateTime ultimaEntrenamiento, Func<ResultadoRanking> medirActivo,
            int positivosExamen, int? diasActivo, OpcionesExamenSugerencias op, DecisionPuerta puertaAnterior = null)
        {
            op = op ?? new OpcionesExamenSugerencias();
            var r = new ExamenSugerencias
            {
                CorteActivo = corteActivo,
                CorteExamen = Mes(corteExamen),
                DiasActivo = diasActivo,
                PositivosExamen = positivosExamen,
                Candidato = candidato,
                MesesAprendizaje = corteActivo == null ? 0 : Math.Max(0, Meses(corteActivo.Value, Mes(ultimaEntrenamiento)) + 1)
            };
            string modeloEnUso = string.IsNullOrWhiteSpace(ficheroActivo) ? "el modelo en uso" : $"el modelo en uso ({ficheroActivo})";

            if (reglas == null || !reglas.Pasa)
            {
                return Fijar(r, EstadoEntrenamientoSugerencias.NoPasaria, "condición mínima",
                    $"no se promueve: no gana a reglas-1 ({reglas?.Motivo ?? "sin métricas"})");
            }
            if (!hayActivo)
            {
                return Fijar(r, EstadoEntrenamientoSugerencias.Pasaria, "primer modelo",
                    $"se promueve: no hay modelo en uso y el primero solo tiene que ganar a reglas-1, que es lo que se hace hoy ({reglas.Motivo})");
            }
            if (corteActivo == null)
            {
                return Fijar(r, EstadoEntrenamientoSugerencias.NoPasaria, "sin corte",
                    $"no se promueve: no se sabe con qué meses se entrenó {modeloEnUso} y no se puede examinar con datos que no haya visto (no se promueve a ciegas)");
            }

            // La suficiencia: el examen no lo vio el modelo en uso y el candidato aprendió algo que él no vio
            DateTime corteMinimo = op.MinMesesAprendizaje <= 0 ? corteActivo.Value : corteActivo.Value.AddMonths(op.MinMesesAprendizaje + 1);
            if (r.CorteExamen < corteMinimo)
            {
                int faltan = Meses(r.CorteExamen, corteMinimo);
                string porque = r.CorteExamen < corteActivo.Value
                    ? $"{modeloEnUso} ya vio los meses del examen (desde el {r.CorteExamen:MM/yyyy}; él no vio nada hasta el {corteActivo.Value:MM/yyyy})"
                    : $"el candidato solo ha aprendido {MesesTexto(r.MesesAprendizaje)} que {modeloEnUso} no vio y hace falta {MesesTexto(op.MinMesesAprendizaje)}";
                return SinExamen(r, $"{porque}; faltan {MesesTexto(faltan)} (cada mes entra uno nuevo en el examen)", puertaAnterior);
            }
            int sesiones = candidato?.Sesiones ?? 0;
            if (sesiones < op.MinSesionesExamen)
            {
                return SinExamen(r, $"{Casos(sesiones, positivosExamen)} desde el {r.CorteExamen:dd/MM/yyyy} " +
                    $"y hacen falta {op.MinSesionesExamen.ToString("N0", Es)} sesiones", puertaAnterior);
            }
            ResultadoRanking activo = null;
            string errorActivo = null;
            try
            {
                activo = medirActivo?.Invoke();
            }
            catch (Exception ex)
            {
                errorActivo = ex.Message;
            }
            if (activo == null)
            {
                return Fijar(r, EstadoEntrenamientoSugerencias.NoPasaria, "sin medir el activo",
                    $"no se promueve: no se ha podido medir {modeloEnUso} en el examen ({errorActivo ?? "sin detalle"}); no se promueve a ciegas");
            }
            r.Activo = activo;

            var metricasActivo = new Examen.MetricasPuerta(activo.Ndcg3, activo.P3);
            var metricasCandidato = new Examen.MetricasPuerta(candidato.Ndcg3, candidato.P3);
            var opciones = new Examen.OpcionesPuertaExamen
            {
                // La principal (P@3) va en Auc y la secundaria (NDCG@3) en PrecisionK: ver DescripcionExamen
                MaxBajadaAuc = op.MaxBajadaP3,
                MaxBajadaPrecision = op.MaxBajadaNdcg,
                DiasRefresco = op.DiasRefresco
            };
            Examen.DecisionExamen decision = Examen.PuertaExamen.Decidir(metricasActivo, metricasCandidato, diasActivo, opciones, NOMBRES);
            r.HuboExamen = true;
            r.Tipo = decision.Tipo;
            r.Comparacion = Examen.PuertaExamen.Comparacion(metricasActivo, metricasCandidato, NOMBRES, r.CorteExamen,
                new Examen.ConteoExamen(sesiones, positivosExamen));
            r.Estado = decision.Promover ? EstadoEntrenamientoSugerencias.Pasaria : EstadoEntrenamientoSugerencias.NoPasaria;
            r.Paso = "examen";
            r.Motivo = decision.Motivo;
            return r;
        }

        /// <summary>
        /// Sin examen suficiente: sin la puerta anterior, SinExamen (no se promueve); con ella, lo que diga ella, y el motivo lo dice:
        /// «se promueve por la puerta anterior, sin examen: …» / «no se promueve por la puerta anterior, sin examen: …».
        /// </summary>
        private static ExamenSugerencias SinExamen(ExamenSugerencias r, string porque, DecisionPuerta puertaAnterior)
        {
            r.MotivoSinExamen = porque;
            if (puertaAnterior == null)
            {
                return Fijar(r, EstadoEntrenamientoSugerencias.SinExamen, "sin examen", $"no se promueve: todavía no hay examen suficiente: {porque}");
            }
            r.PorPuertaAnterior = true;
            return puertaAnterior.Pasa
                ? Fijar(r, EstadoEntrenamientoSugerencias.Pasaria, ExamenSugerencias.PASO_PUERTA_ANTERIOR,
                    $"se promueve por la puerta anterior, sin examen: todavía no hay examen suficiente ({porque}) y, mientras, decide la puerta " +
                    $"anterior ({TEXTO_PUERTA_ANTERIOR}), que la cumple: {puertaAnterior.Motivo}")
                : Fijar(r, EstadoEntrenamientoSugerencias.NoPasaria, ExamenSugerencias.PASO_PUERTA_ANTERIOR,
                    $"no se promueve por la puerta anterior, sin examen: todavía no hay examen suficiente ({porque}) y, mientras, decide la puerta " +
                    $"anterior ({TEXTO_PUERTA_ANTERIOR}), que NO la cumple: {puertaAnterior.Motivo}");
        }

        public const string TEXTO_PUERTA_ANTERIOR = "ganar a reglas-1 y no perder más de medio punto de P@3 frente a «sin las features nuevas»";

        /// <summary>
        /// Carlos 14/12/26: la puerta que había antes del examen (hasta 05e9574e), exactamente: la condición mínima del proceso (ganar a reglas-1
        /// por <paramref name="minimaMejoraP3"/> con la NDCG@3 no peor y con el historial de estados; <paramref name="reglas"/>) y, si la cumple,
        /// <see cref="PuertaCalidad.Decidir"/> con «sin las features nuevas» (no perder más de <see cref="PuertaCalidad.MAXIMA_PERDIDA_FRENTE_ANTERIOR"/>
        /// de P@3 frente a él). Pura.
        /// </summary>
        public static DecisionPuerta PuertaAnterior(DecisionPuerta reglas, ResultadoRanking modelo, ResultadoRanking reglasRanking, ResultadoRanking sinEstado,
            double minimaMejoraP3)
        {
            if (reglas == null || !reglas.Pasa)
            {
                return reglas ?? new DecisionPuerta(false, "sin métricas");
            }
            if (modelo == null || reglasRanking == null)
            {
                return new DecisionPuerta(false, "sin las métricas del modelo o de reglas-1");
            }
            return PuertaCalidad.Decidir(modelo, reglasRanking, minimaMejoraP3, sinEstado);
        }

        /// <summary>«2.400 sesiones (3.100 positivos)».</summary>
        public static string Casos(int sesiones, int positivos) => Examen.PuertaExamen.Casos(new Examen.ConteoExamen(sesiones, positivos), NOMBRES);

        private static ExamenSugerencias Fijar(ExamenSugerencias r, EstadoEntrenamientoSugerencias estado, string paso, string motivo)
        {
            r.Estado = estado;
            r.Paso = paso;
            r.Motivo = motivo;
            return r;
        }

        private static DateTime Mes(DateTime d) => new DateTime(d.Year, d.Month, 1);

        private static int Meses(DateTime desde, DateTime hasta) => (hasta.Year - desde.Year) * 12 + hasta.Month - desde.Month;

        private static string MesesTexto(int n) => n == 1 ? "1 mes" : $"{n} meses";
    }
}
