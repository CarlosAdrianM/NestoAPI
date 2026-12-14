using Hangfire;
using ModeloLlamadaPedido.Datos;
using ModeloLlamadaPedido.Evaluacion;
using ModeloLlamadaPedido.Features;
using ModeloLlamadaPedido.Reentrenamiento;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Modelos;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Rapports
{
    /// <summary>NestoAPI#619: lo que hace falta del núcleo para un reentrenamiento (sustituible en los tests).</summary>
    public interface IEntrenadorModeloLlamadas
    {
        /// <summary>Lee la BD (ventana de <paramref name="opciones"/>) y entrena, compara y decide sin guardar nada.</summary>
        IEvaluacionModeloLlamadas Evaluar(OpcionesReentrenamiento opciones, DateTime hoy);

        /// <summary>
        /// NestoAPI#618: lo mismo para el modelo por subgrupo (objetivo: pedido en 7 días que incluya el subgrupo). Si ya se
        /// leyó la BD para el general con la misma ventana, no se vuelve a leer.
        /// </summary>
        IEvaluacionModeloLlamadas EvaluarSubgrupo(OpcionesReentrenamiento opciones, DateTime hoy);
    }

    public interface IEvaluacionModeloLlamadas
    {
        bool DatosSuficientes { get; }
        DecisionPuerta Decision { get; }
        /// <summary>«activo P@20 x · candidato y; activo AUC a · candidato b; examen: …» ("" si no hubo examen).</summary>
        string Comparacion { get; }
        /// <summary>Carlos, 14/12/26: la puerta del examen acumulado (null en los dobles de los tests antiguos).</summary>
        ResultadoExamen Examen { get; }
        /// <summary>Contactos (o filas contacto × subgrupo) de la ventana: con ellos se entrena el modelo final.</summary>
        int Contactos { get; }
        void EntrenarFinalYGuardar(string ruta);
        string Readme(string rutaModelo, string resultado);
        MetadatosModelo Metadatos(DateTime fecha, string origen);
    }

    /// <summary>
    /// El de verdad: <see cref="RepositorioDatosSql"/> con NestoConnection y <see cref="ProcesoReentrenamiento"/> (o
    /// <see cref="ProcesoReentrenamientoSubgrupo"/>, NestoAPI#618). La BD se lee una vez por ejecución (con lo comprado por
    /// día y subgrupo) y la usan los dos modelos.
    /// </summary>
    public class EntrenadorModeloLlamadas : IEntrenadorModeloLlamadas
    {
        private DatosCrudos datosLeidos;
        private string claveLeida;

        public IEvaluacionModeloLlamadas Evaluar(OpcionesReentrenamiento opciones, DateTime hoy)
        {
            ProcesoReentrenamiento proceso = ProcesoReentrenamiento.Evaluar(Leer(opciones, hoy), opciones, hoy);
            return new Evaluacion(proceso, proceso.DatosSuficientes, proceso.Comparacion,
                ruta => proceso.EntrenarFinalYGuardar(ruta),
                (rutaModelo, resultado) => proceso.Readme(rutaModelo, resultado, ReentrenamientoModeloLlamadasJobsService.COMO_REENTRENAR));
        }

        public IEvaluacionModeloLlamadas EvaluarSubgrupo(OpcionesReentrenamiento opciones, DateTime hoy)
        {
            ProcesoReentrenamientoSubgrupo proceso = ProcesoReentrenamientoSubgrupo.Evaluar(Leer(opciones, hoy), opciones, hoy);
            return new Evaluacion(proceso, proceso.DatosSuficientes, proceso.Comparacion,
                ruta => proceso.EntrenarFinalYGuardar(ruta),
                (rutaModelo, resultado) => proceso.Readme(rutaModelo, resultado, ReentrenamientoModeloLlamadasJobsService.COMO_REENTRENAR_SUBGRUPO));
        }

        private DatosCrudos Leer(OpcionesReentrenamiento opciones, DateTime hoy)
        {
            (DateTime desde, DateTime hasta, _) = VentanaReentrenamiento.Calcular(hoy, opciones.Completo, opciones.Meses, opciones.MesesValidacion);
            string vendedor = opciones.Completo ? null : opciones.Vendedor;
            string clave = $"{desde:yyyyMMdd}|{hasta:yyyyMMdd}|{vendedor}";
            if (datosLeidos == null || claveLeida != clave)
            {
                string cadena = ConfigurationManager.ConnectionStrings["NestoConnection"].ConnectionString;
                datosLeidos = new RepositorioDatosSql(() => new SqlConnection(cadena))
                    .Leer(desde, hasta, vendedor, CalculadoraFeatures.MESES_HISTORIAL, CalculadoraFeatures.VENTANA_POSITIVO_DIAS, incluirSubgrupos: true);
                claveLeida = clave;
            }
            return datosLeidos;
        }

        private sealed class Evaluacion : IEvaluacionModeloLlamadas
        {
            private readonly IResultadoReentrenamiento proceso;
            private readonly Func<string, List<float>> entrenarFinal;
            private readonly Func<string, string, string> readme;

            public Evaluacion(IResultadoReentrenamiento proceso, bool datosSuficientes, string comparacion,
                Func<string, List<float>> entrenarFinal, Func<string, string, string> readme)
            {
                this.proceso = proceso;
                DatosSuficientes = datosSuficientes;
                Comparacion = comparacion;
                this.entrenarFinal = entrenarFinal;
                this.readme = readme;
            }

            public bool DatosSuficientes { get; }
            public DecisionPuerta Decision => proceso.Decision;
            public string Comparacion { get; }
            public ResultadoExamen Examen => proceso.Examen;
            public int Contactos => proceso.Contactos;
            public void EntrenarFinalYGuardar(string ruta) => _ = entrenarFinal(ruta);
            public string Readme(string rutaModelo, string resultado) => readme(rutaModelo, resultado);
            public MetadatosModelo Metadatos(DateTime fecha, string origen) => MetadatosModelo.Desde(proceso, fecha, origen);
        }
    }

    public enum EstadoReentrenamiento
    {
        Promovido,
        NoPromovido,
        /// <summary>Simulación y el nuevo pasaría la puerta (no se toca nada).</summary>
        Pasaria,
        Error,
        /// <summary>Carlos, 14/12/26: todavía no hay examen suficiente (días, contactos o positivos que ningún modelo vio): se queda el activo.</summary>
        SinExamen,
        /// <summary>No hay con qué entrenar y validar: se queda el activo.</summary>
        DatosInsuficientes
    }

    /// <summary>
    /// NestoAPI#619: reentrenamiento del modelo de llamadas de Rapports DENTRO de la API (decisión de Carlos, 09/10/26;
    /// sustituye a la tarea del Task Scheduler + consola + commit del zip).
    /// <para>Job «reentrenar-modelo-llamadas»: TODOS los sábados a las 02:30 (el domingo de madrugada corre el SP de
    /// precios medios, que bloquea LinPedidoVta). Era el primer sábado de cada mes; Carlos, 10/11/26: cada semana, para que
    /// el modelo mejore de continuo con los rapports nuevos (unos 900 por semana). Solo de madrugada
    /// (<see cref="TocaReentrenar"/>). Corre en su propia cola (<see cref="COLA"/>, servidor de Hangfire
    /// con un solo hilo en Startup) para no tener parados una hora los jobs de cada 5 minutos.</para>
    /// <para>Entrena con la ventana de 3 años y la puerta del núcleo (ModeloLlamadaPedido.Nucleo). Desde el 14/12/26 (Carlos: «cada
    /// semana tenemos que conseguir mejores modelos, no peores») es el EXAMEN ACUMULADO (<see cref="PuertaExamen"/>): lo que el activo no
    /// vio se parte por la mitad, el candidato de examen aprende con la primera mitad y los dos se examinan con la segunda; sin examen
    /// suficiente (14 + 14 días, <see cref="CLAVE_MIN_CONTACTOS"/> contactos y <see cref="CLAVE_MIN_POSITIVOS"/> positivos) no se
    /// promueve y el examen se acumula; con examen, se promueve si gana o si empata con un activo de más de <see cref="CLAVE_DIAS_REFRESCO"/>
    /// días, y nunca si bajan las dos métricas (tolerancias: <see cref="CLAVE_MAX_BAJADA_PRECISION"/> en puntos y <see cref="CLAVE_MAX_BAJADA_AUC"/>,
    /// la del empate). Sin las claves, los valores del núcleo. Si pasa, se promueve con <see cref="AlmacenModeloLlamadas"/> el modelo
    /// entrenado con TODO y la API lo usa en la siguiente puntuación. Cada ejecución (no las simulaciones) se apunta en
    /// dbo.ModelosEntrenamientos (<see cref="RegistroEntrenamientosModelos"/>).</para>
    /// <para>NestoAPI#618: en la misma ejecución, después del general, el modelo por subgrupo (<c>modelo_llamadas_subgrupo.zip</c>,
    /// objetivo «pedido en 7 días que incluya el subgrupo»), con la misma puerta; mientras no hay ninguno, compara con lo que se
    /// hace hoy (el general con el subgrupo pisado). Su propio aviso.</para>
    /// <para>Aviso en la campana de Nesto (buzón + SignalR) a <see cref="CLAVE_USUARIOS_AVISO"/> (por defecto Carlos) en todos los
    /// casos; los errores, además, a ELMAH. Sin reintentos automáticos: un reintento caería en horario y carga la BD.</para>
    /// </summary>
    public class ReentrenamientoModeloLlamadasJobsService
    {
        public const string ID_JOB = "reentrenar-modelo-llamadas";
        /// <summary>Todos los sábados a las 02:30.</summary>
        public const string CRON = "30 2 * * 6";
        /// <summary>Cola propia, con su servidor de un hilo (Startup).</summary>
        public const string COLA = "entrenamiento";
        /// <summary>Si por lo que sea (reciclado del grupo de aplicaciones, cola atascada) el programado arranca a esta hora o más tarde, no entrena: sería en horario.</summary>
        internal const int HORA_LIMITE_PROGRAMADO = 7;
        internal const string CLAVE_MAX_BAJADA_PRECISION = "ModeloLlamadas:MaxBajadaPrecision";
        /// <summary>Desde el 14/12/26, la tolerancia del EMPATE en AUC.</summary>
        internal const string CLAVE_MAX_BAJADA_AUC = "ModeloLlamadas:MaxBajadaAuc";
        internal const string CLAVE_MIN_POSITIVOS = "ModeloLlamadas:MinPositivosExamen";
        internal const string CLAVE_MIN_CONTACTOS = "ModeloLlamadas:MinContactosExamen";
        internal const string CLAVE_DIAS_REFRESCO = "ModeloLlamadas:DiasRefresco";
        internal const string CLAVE_USUARIOS_AVISO = "ModeloLlamadas:UsuariosAviso";
        internal const string USUARIOS_AVISO_POR_DEFECTO = "Carlos";
        internal const string TITULO_AVISO = "Modelo de llamadas";
        /// <summary>NestoAPI#618: nombre del modelo por subgrupo en los avisos («Modelo de llamadas por subgrupo: promovido…»).</summary>
        internal const string NOMBRE_SUBGRUPO = "Modelo de llamadas por subgrupo";
        internal const string USO_GENERAL = "Ya lo usan las sugerencias de contacto.";
        internal const string ORIGEN_PROGRAMADO = "job semanal";

        internal const string COMO_REENTRENAR = "Lo hace el job «reentrenar-modelo-llamadas» de NestoAPI todos los sábados a las 02:30 " +
            "(cola «entrenamiento» de Hangfire). A mano: `POST api/Rapports/ReentrenarModeloLlamadas?simular=true|false` (Dirección o " +
            "Informática); con simular=true entrena y evalúa pero no promueve. Umbrales: appSettings ModeloLlamadas:MaxBajadaPrecision " +
            "(puntos), ModeloLlamadas:MaxBajadaAuc (tolerancia del empate), ModeloLlamadas:MinContactosExamen, ModeloLlamadas:MinPositivosExamen " +
            "y ModeloLlamadas:DiasRefresco. Cada ejecución queda en dbo.ModelosEntrenamientos (Modelo «llamadas»). Para volver al anterior: copiar " +
            "modelo_llamadas_anterior.zip encima de modelo_llamadas.zip.";

        internal const string COMO_REENTRENAR_SUBGRUPO = "Lo entrena el mismo job «reentrenar-modelo-llamadas» justo después del general, " +
            "con la misma puerta (el examen acumulado, con los mismos appSettings ModeloLlamadas:*). Mientras no hay modelo por " +
            "subgrupo, se compara con lo que se hace hoy (el general con el subgrupo pisado) y el primero tiene que ganar. La API solo lo usa con el appSetting " +
            "ModeloLlamadas:Subgrupo:Activo = true y un subgrupo elegido. Para volver al anterior: copiar modelo_llamadas_subgrupo_anterior.zip " +
            "encima de modelo_llamadas_subgrupo.zip (o borrar modelo_llamadas_subgrupo.zip para volver al general con el subgrupo pisado).";

        private readonly IEntrenadorModeloLlamadas entrenador;
        private readonly AlmacenModeloLlamadas almacen;
        private readonly AlmacenModeloLlamadas almacenSubgrupo;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly Func<DateTime> ahora;
        private readonly Func<string, string> leerParametro;
        private readonly Action asegurarNativo;
        private readonly Action<Exception> registrarError;
        private readonly IRegistroEntrenamientosModelos registro;

        public ReentrenamientoModeloLlamadasJobsService() : this(null)
        {
        }

        /// <param name="almacenSubgrupo">NestoAPI#618. Null = el de producción o, si se pasa <paramref name="almacen"/>, su misma carpeta.</param>
        internal ReentrenamientoModeloLlamadasJobsService(IEntrenadorModeloLlamadas entrenador, AlmacenModeloLlamadas almacen = null,
            IServicioNotificacionesPush notificaciones = null, Func<DateTime> ahora = null, Func<string, string> leerParametro = null,
            Action asegurarNativo = null, Action<Exception> registrarError = null, AlmacenModeloLlamadas almacenSubgrupo = null,
            IRegistroEntrenamientosModelos registro = null)
        {
            this.entrenador = entrenador ?? new EntrenadorModeloLlamadas();
            this.almacen = almacen ?? AlmacenModeloLlamadas.Produccion();
            this.almacenSubgrupo = almacenSubgrupo ?? (almacen == null
                ? AlmacenModeloLlamadas.ProduccionSubgrupo()
                : new AlmacenModeloLlamadas(almacen.Carpeta, null, AlmacenModeloLlamadas.BASE_SUBGRUPO));
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.ahora = ahora ?? (() => DateTime.Now);
            this.leerParametro = leerParametro ?? (clave => ConfigurationManager.AppSettings[clave]);
            this.asegurarNativo = asegurarNativo ?? (() => _ = CargadorLightGbmNativo.Asegurar());
            this.registrarError = registrarError ?? ElmahHelper.Log;
            this.registro = registro ?? RegistroEntrenamientosModelos.Produccion();
        }

        /// <summary>Punto de entrada del job recurrente (todos los sábados; solo hace algo si arranca de madrugada).</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        public static void ReentrenarProgramado()
        {
            var servicio = new ReentrenamientoModeloLlamadasJobsService();
            if (!TocaReentrenar(servicio.ahora()))
            {
                return;
            }
            _ = servicio.Ejecutar(simular: false, ORIGEN_PROGRAMADO);
        }

        /// <summary>Lo que encola POST api/Rapports/ReentrenarModeloLlamadas.</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        public static void ReentrenarManual(bool simular, string usuario)
        {
            _ = new ReentrenamientoModeloLlamadasJobsService().Ejecutar(simular, string.IsNullOrWhiteSpace(usuario) ? "a mano" : $"a mano ({usuario})");
        }

        /// <summary>Cualquier sábado y de madrugada (antes de las <see cref="HORA_LIMITE_PROGRAMADO"/>). Hasta el 10/11/26, solo el primero del mes.</summary>
        internal static bool TocaReentrenar(DateTime ahora)
            => ahora.DayOfWeek == DayOfWeek.Saturday && ahora.Hour < HORA_LIMITE_PROGRAMADO;

        /// <summary>
        /// Entrena, compara, promueve si pasa la puerta (y no es simulación) y avisa. Nunca lanza. Devuelve lo del modelo general.
        /// <para>NestoAPI#618: después, si el general no ha dado error (un error de BD o de la librería nativa se repetiría), lo
        /// mismo con el modelo por subgrupo, con su propio aviso. Se compara con el modelo general que estaba activo AL EMPEZAR
        /// (si el general se acaba de promover, el nuevo ya vio todos los contactos y la puerta no tendría con qué medir).</para>
        /// </summary>
        public EstadoReentrenamiento Ejecutar(bool simular, string origen)
        {
            string generalAlEmpezar = null;
            DateTime? corteGeneralAlEmpezar = null;
            try
            {
                generalAlEmpezar = almacen.RutaModeloActivo;
                corteGeneralAlEmpezar = almacen.CorteModeloActivo();
            }
            catch (Exception)
            {
                // Si no se puede leer, el general lo dirá en su propio intento.
            }

            EstadoReentrenamiento estado = EjecutarModelo(TITULO_AVISO, ClavesModelos.LLAMADAS, almacen, opciones => entrenador.Evaluar(opciones, ahora().Date),
                Opciones, USO_GENERAL, simular, origen, asegurarNativo);
            if (estado == EstadoReentrenamiento.Error)
            {
                return estado;
            }

            string general = estado == EstadoReentrenamiento.Promovido && string.Equals(generalAlEmpezar, almacen.RutaModelo, StringComparison.OrdinalIgnoreCase)
                ? almacen.RutaAnterior
                : generalAlEmpezar;
            _ = EjecutarSubgrupo(simular, origen, general, corteGeneralAlEmpezar);
            return estado;
        }

        /// <summary>NestoAPI#618: el modelo por subgrupo, contra el suyo o contra <paramref name="modeloGeneral"/> con el subgrupo pisado.</summary>
        internal EstadoReentrenamiento EjecutarSubgrupo(bool simular, string origen, string modeloGeneral, DateTime? corteGeneral)
            => EjecutarModelo(NOMBRE_SUBGRUPO, ClavesModelos.LLAMADAS_SUBGRUPO, almacenSubgrupo, opciones => entrenador.EvaluarSubgrupo(opciones, ahora().Date),
                () => OpcionesSubgrupo(modeloGeneral, corteGeneral), UsoSubgrupo(), simular, origen, null);

        /// <summary>NestoAPI#618: lo que se dice al promover el de subgrupo, según el interruptor (en sombra la API no lo usa).</summary>
        internal string UsoSubgrupo() => ProbabilidadesContactoModelo.SubgrupoActivo(leerParametro)
            ? "Lo usan las sugerencias de contacto al elegir un subgrupo."
            : $"En sombra: la API no lo usa hasta poner {ProbabilidadesContactoModelo.CLAVE_SUBGRUPO_ACTIVO} = true en el Web.config.";

        private EstadoReentrenamiento EjecutarModelo(string nombre, string clave, AlmacenModeloLlamadas almacenModelo,
            Func<OpcionesReentrenamiento, IEvaluacionModeloLlamadas> evaluar, Func<OpcionesReentrenamiento> crearOpciones,
            string usoSiPromovido, bool simular, string origen, Action previo)
        {
            string temporal = null;
            DateTime inicio = ahora();
            var reloj = System.Diagnostics.Stopwatch.StartNew();
            IEvaluacionModeloLlamadas evaluacion = null;
            OpcionesReentrenamiento opciones = null;
            try
            {
                previo?.Invoke();
                opciones = crearOpciones();
                evaluacion = evaluar(opciones);
                DecisionPuerta decision = evaluacion.Decision;

                if (!decision.Promover || simular)
                {
                    string resultado = decision.Promover ? "pasa (simulación: no se promueve)" : (simular ? "no pasa (simulación)" : "no pasa");
                    almacenModelo.GuardarInforme(evaluacion.Readme(null, resultado));
                    EstadoReentrenamiento estado = decision.Promover ? EstadoReentrenamiento.Pasaria : EstadoSinPromover(evaluacion);
                    Avisar(TextoAviso(nombre, estado, simular, decision.Motivo, almacenModelo.RutaUltimoInforme, usoSiPromovido));
                    if (!simular)
                    {
                        Apuntar(clave, origen, estado, decision.Motivo, false, evaluacion, opciones, inicio, reloj, almacenModelo.RutaUltimoInforme);
                    }
                    return estado;
                }

                temporal = almacenModelo.NuevaRutaTemporal();
                evaluacion.EntrenarFinalYGuardar(temporal);
                string readme = evaluacion.Readme(almacenModelo.RutaModelo, "pasa: promovido");
                almacenModelo.Promover(temporal, evaluacion.Metadatos(ahora(), origen), readme);
                temporal = null;
                almacenModelo.GuardarInforme(readme);
                Avisar(TextoAviso(nombre, EstadoReentrenamiento.Promovido, false, decision.Motivo, almacenModelo.RutaModelo, usoSiPromovido));
                Apuntar(clave, origen, EstadoReentrenamiento.Promovido, decision.Motivo, true, evaluacion, opciones, inicio, reloj, almacenModelo.RutaModelo);
                return EstadoReentrenamiento.Promovido;
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[{nombre}] Error en el reentrenamiento ({origen}{(simular ? ", simulación" : "")}): {ex.Message}", ex));
                Avisar(TextoAviso(nombre, EstadoReentrenamiento.Error, simular, ex.Message, null, usoSiPromovido));
                if (!simular)
                {
                    Apuntar(clave, origen, EstadoReentrenamiento.Error, ex.Message, false, evaluacion, opciones, inicio, reloj, null);
                }
                return EstadoReentrenamiento.Error;
            }
            finally
            {
                almacenModelo.Descartar(temporal);
            }
        }

        /// <summary>No promovido, sin examen suficiente o sin datos (14/12/26: el registro y el aviso los distinguen).</summary>
        internal static EstadoReentrenamiento EstadoSinPromover(IEvaluacionModeloLlamadas evaluacion)
        {
            if (!evaluacion.DatosSuficientes)
            {
                return EstadoReentrenamiento.DatosInsuficientes;
            }
            return evaluacion.Examen?.Decision?.Tipo == TipoDecisionExamen.SinExamen
                ? EstadoReentrenamiento.SinExamen
                : EstadoReentrenamiento.NoPromovido;
        }

        /// <summary>Una fila en dbo.ModelosEntrenamientos (el registro nunca lanza: sin la tabla, ELMAH una vez y sigue).</summary>
        private void Apuntar(string clave, string origen, EstadoReentrenamiento estado, string motivo, bool activo, IEvaluacionModeloLlamadas evaluacion,
            OpcionesReentrenamiento opciones, DateTime inicio, System.Diagnostics.Stopwatch reloj, string ruta)
        {
            _ = registro.Apuntar(FilaRegistro(clave, origen, estado, motivo, activo, evaluacion, opciones, inicio, (int)reloj.Elapsed.TotalSeconds, ruta));
        }

        /// <summary>Lo que se apunta de un reentrenamiento del modelo de llamadas (general o por subgrupo).</summary>
        internal static FilaEntrenamientoModelo FilaRegistro(string clave, string origen, EstadoReentrenamiento estado, string motivo, bool activo,
            IEvaluacionModeloLlamadas evaluacion, OpcionesReentrenamiento opciones, DateTime inicio, int segundos, string ruta)
        {
            ResultadoExamen examen = evaluacion?.Examen;
            int k = opciones?.K ?? 20;
            var fila = new FilaEntrenamientoModelo
            {
                Fecha = inicio,
                Modelo = clave,
                Origen = origen,
                Resultado = ResultadoRegistro(estado),
                Motivo = motivo,
                ModeloActivo = activo,
                CorteActivo = examen?.Periodo?.CorteActivo ?? opciones?.CorteActual,
                CorteExamen = examen?.Periodo?.Mitad,
                EjemplosEntrenamiento = evaluacion?.Contactos,
                EjemplosExamen = examen != null && examen.Periodo != null ? examen.Examen.Contactos : (int?)null,
                PositivosExamen = examen != null && examen.Periodo != null ? examen.Examen.Positivos : (int?)null,
                MetricaPrincipal = "AUC",
                ValorActivo = Numero(examen?.Activo?.Auc),
                ValorCandidato = Numero(examen?.Candidato?.Auc),
                MetricaSecundaria = "P@" + k,
                ValorActivo2 = Numero(examen?.Activo?.PrecisionK),
                ValorCandidato2 = Numero(examen?.Candidato?.PrecisionK),
                Version = inicio.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture),
                Segundos = segundos,
                Detalle = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    Decision = examen?.Decision?.Tipo.ToString(),
                    FinExamen = examen?.Periodo?.Fin,
                    DiasAprendizaje = examen?.Periodo?.DiasAprendizaje,
                    DiasExamen = examen?.Periodo?.DiasExamen,
                    ContactosDesdeCorte = examen?.DesdeCorte?.Contactos,
                    PositivosDesdeCorte = examen?.DesdeCorte?.Positivos,
                    FilasCandidato = examen?.FilasCandidato,
                    FilasExamen = examen?.FilasExamen,
                    DiasActivo = examen?.DiasActivo,
                    MaxBajadaAuc = opciones?.MaxBajadaAuc,
                    MaxBajadaPrecision = opciones?.MaxBajadaPrecision,
                    MinContactosExamen = opciones?.MinContactosExamen,
                    MinPositivosExamen = opciones?.MinPositivosExamen,
                    DiasRefresco = opciones?.DiasRefresco,
                    Ruta = ruta
                })
            };
            return fila;
        }

        internal static string ResultadoRegistro(EstadoReentrenamiento estado)
        {
            switch (estado)
            {
                case EstadoReentrenamiento.Promovido:
                    return ResultadosEntrenamiento.PROMOVIDO;
                case EstadoReentrenamiento.SinExamen:
                    return ResultadosEntrenamiento.SIN_EXAMEN;
                case EstadoReentrenamiento.DatosInsuficientes:
                    return ResultadosEntrenamiento.DATOS_INSUFICIENTES;
                case EstadoReentrenamiento.Error:
                    return ResultadosEntrenamiento.ERROR;
                default:
                    return ResultadosEntrenamiento.NO_PROMOVIDO;
            }
        }

        private static double? Numero(double? v) => v == null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) ? (double?)null : Math.Round(v.Value, 6);

        /// <summary>Completo (3 años), solo LightGBM, contra el modelo activo y con los umbrales del Web.config o los del núcleo.</summary>
        internal OpcionesReentrenamiento Opciones() => new OpcionesReentrenamiento
        {
            Completo = true,
            EvaluarAlternativas = false,
            ModeloActual = almacen.RutaModeloActivo,
            CorteActual = almacen.CorteModeloActivo(),
            FechaActivo = almacen.FechaModeloActivo(),
            MaxBajadaPrecision = Numero(CLAVE_MAX_BAJADA_PRECISION, PuertaCalidad.MAX_BAJADA_PRECISION_POR_DEFECTO * 100) / 100,
            MaxBajadaAuc = Numero(CLAVE_MAX_BAJADA_AUC, PuertaCalidad.MAX_BAJADA_AUC_POR_DEFECTO),
            MinContactosExamen = Entero(CLAVE_MIN_CONTACTOS, PuertaExamen.MIN_CONTACTOS_POR_DEFECTO),
            MinPositivosExamen = Entero(CLAVE_MIN_POSITIVOS, PuertaExamen.MIN_POSITIVOS_POR_DEFECTO),
            DiasRefresco = Entero(CLAVE_DIAS_REFRESCO, PuertaExamen.DIAS_REFRESCO_POR_DEFECTO)
        };

        /// <summary>
        /// NestoAPI#618: como <see cref="Opciones"/>, contra el modelo por subgrupo activo (con su corte) o, si aún no hay, contra
        /// el general con el subgrupo pisado (<paramref name="modeloGeneral"/>, con <paramref name="corteGeneral"/>).
        /// </summary>
        internal OpcionesReentrenamiento OpcionesSubgrupo(string modeloGeneral, DateTime? corteGeneral) => new OpcionesReentrenamiento
        {
            Completo = true,
            EvaluarAlternativas = false,
            ModeloActual = almacenSubgrupo.RutaModeloActivo,
            CorteActual = almacenSubgrupo.RutaModeloActivo != null ? almacenSubgrupo.CorteModeloActivo() : corteGeneral,
            // Sin modelo por subgrupo no hay nada propio que «refrescar»: el primero tiene que ganar al general con el subgrupo pisado.
            FechaActivo = almacenSubgrupo.RutaModeloActivo != null ? almacenSubgrupo.FechaModeloActivo() : null,
            ModeloGeneral = modeloGeneral,
            MaxBajadaPrecision = Numero(CLAVE_MAX_BAJADA_PRECISION, PuertaCalidad.MAX_BAJADA_PRECISION_POR_DEFECTO * 100) / 100,
            MaxBajadaAuc = Numero(CLAVE_MAX_BAJADA_AUC, PuertaCalidad.MAX_BAJADA_AUC_POR_DEFECTO),
            MinContactosExamen = Entero(CLAVE_MIN_CONTACTOS, PuertaExamen.MIN_CONTACTOS_POR_DEFECTO),
            MinPositivosExamen = Entero(CLAVE_MIN_POSITIVOS, PuertaExamen.MIN_POSITIVOS_POR_DEFECTO),
            DiasRefresco = Entero(CLAVE_DIAS_REFRESCO, PuertaExamen.DIAS_REFRESCO_POR_DEFECTO)
        };

        private int Entero(string clave, int porDefecto)
        {
            string valor = leerParametro(clave);
            return !string.IsNullOrWhiteSpace(valor) && int.TryParse(valor.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int numero) && numero >= 0
                ? numero
                : porDefecto;
        }

        private double Numero(string clave, double porDefecto)
        {
            string valor = leerParametro(clave);
            return !string.IsNullOrWhiteSpace(valor)
                && double.TryParse(valor.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double numero)
                && numero >= 0
                ? numero
                : porDefecto;
        }

        internal static string TextoAviso(EstadoReentrenamiento estado, bool simular, string detalle, string ruta)
            => TextoAviso(TITULO_AVISO, estado, simular, detalle, ruta, USO_GENERAL);

        /// <summary>
        /// Carlos, 14/12/26: el aviso dice qué ha pasado y por qué, sin flechas que se puedan leer al revés (el motivo ya lleva
        /// «activo P@20 x · candidato y; activo AUC a · candidato b; examen: N contactos (P positivos) desde el …»).
        /// NestoAPI#618: el del modelo por subgrupo dice «se queda el que había» en vez de «el de producción no se toca».
        /// </summary>
        internal static string TextoAviso(string nombre, EstadoReentrenamiento estado, bool simular, string detalle, string ruta, string usoSiPromovido)
        {
            bool general = nombre == TITULO_AVISO;
            string seQueda = general ? "El de producción no se toca." : "Se queda el que había.";
            switch (estado)
            {
                case EstadoReentrenamiento.Promovido:
                    return $"{nombre}: promovido: {detalle}. {usoSiPromovido} Modelo: {ruta}";
                case EstadoReentrenamiento.Pasaria:
                    return $"{nombre}: simulación, pasaría la puerta: {detalle}. {(general ? "No se ha tocado el de producción." : "No se ha cambiado nada.")} Informe: {ruta}";
                case EstadoReentrenamiento.SinExamen:
                    return $"{nombre}: {(simular ? "simulación, " : "")}se queda el que estaba: {detalle}. Informe: {ruta}";
                case EstadoReentrenamiento.DatosInsuficientes:
                    return $"{nombre}: {(simular ? "simulación, " : "")}no hay datos suficientes para entrenar y validar ({detalle}). {seQueda} Informe: {ruta}";
                case EstadoReentrenamiento.NoPromovido:
                    return $"{nombre}: {(simular ? "simulación, " : "")}no promovido: {detalle}. {seQueda} Informe: {ruta}";
                default:
                    return $"{nombre}: error{(simular ? " en la simulación" : "")} ({detalle}). {seQueda} Detalle en ELMAH.";
            }
        }

        internal List<string> Destinatarios() => Destinatarios(leerParametro);

        /// <summary>Quién recibe los avisos de los modelos (también el boletín de los lunes, 14/12/26).</summary>
        internal static List<string> Destinatarios(Func<string, string> leerParametro)
        {
            string configurados = leerParametro(CLAVE_USUARIOS_AVISO);
            return (string.IsNullOrWhiteSpace(configurados) ? USUARIOS_AVISO_POR_DEFECTO : configurados)
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(u => u.Trim())
                .Where(u => u.Length > 0)
                .Select(u => u.Contains("\\") ? u : "NUEVAVISION\\" + u)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>A la campana de Nesto. Si falla el aviso, a ELMAH (el reentrenamiento ya está hecho o descartado).</summary>
        private void Avisar(string texto)
        {
            var notificacion = new NotificacionPushDTO
            {
                Titulo = TITULO_AVISO,
                Cuerpo = texto,
                Tipo = NotificacionesController.TIPO_AVISO_NESTO,
                Datos = new Dictionary<string, string> { ["tipo"] = NotificacionesController.TIPO_AVISO_NESTO }
            };
            foreach (string usuario in Destinatarios())
            {
                try
                {
                    notificaciones.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    registrarError(new Exception($"[{TITULO_AVISO}] No se pudo avisar a {usuario}: {ex.Message}. Aviso: {texto}", ex));
                }
            }
        }
    }
}
