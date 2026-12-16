using Hangfire;
using NestoAPI.Infraestructure.IndicadoresStock;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    /// <summary>
    /// Job «videos-youtube»: de lunes a viernes a las 9:00 de Madrid, saltando los festivos de Madrid (Carlos, 16/12/26). Sustituye a lanzar NVIA a mano.
    /// Interruptor: ParametrosUsuario, usuario «(defecto)», clave <see cref="CLAVE_INTERRUPTOR"/>; solo «1» lo enciende.
    /// Va en la cola de los jobs largos: con vídeos nuevos puede tardar varios minutos.
    /// El resumen de la pasada se ve en el propio job, en el panel de Hangfire.
    /// </summary>
    public static class VideosYouTubeJobsService
    {
        public const string JOB_ID = "videos-youtube";
        public const string CRON = "0 9 * * 1-5";
        public const string CLAVE_INTERRUPTOR = "Videos.ProcesarYouTube";
        internal const string USUARIO_SISTEMA = "Sistema (vídeos de YouTube)";
        internal const string APAGADO = "Apagado: ParametrosUsuario «(defecto)» " + CLAVE_INTERRUPTOR + " no es 1.";
        internal const string FESTIVO = ProcesadorVideosYouTube.ETIQUETA + " Hoy es festivo en Madrid: no se procesa el canal.";

        // Sin reintentos: la pasada siguiente recoge lo que haya quedado. Y nunca dos a la vez.
        [Queue(IndicadoresStockJobsService.COLA)]
        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 60)]
        public static Task<string> Procesar() =>
            Procesar(new LectorParametrosUsuario(), EsFestivoMadrid, () => DateTime.Now, ProcesarCanal, Registrar);

        internal static async Task<string> Procesar(ILectorParametrosUsuario lector, Func<DateTime, bool> esFestivo, Func<DateTime> ahora,
            Func<Task<ResultadoVideosYouTube>> procesarCanal, Action<Exception> registrar)
        {
            if (!Encendido(lector))
            {
                return APAGADO;
            }
            if (JobsFestivos.SaltarSiFestivo(FESTIVO, USUARIO_SISTEMA, esFestivo, ahora, (ex, _) => registrar(ex)))
            {
                return FESTIVO;
            }
            try
            {
                return (await procesarCanal().ConfigureAwait(false)).ToString();
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ProcesadorVideosYouTube.ETIQUETA} No se ha podido procesar el canal: {ex.Message}", ex));
                throw;
            }
        }

        /// <summary>El calendario de Reina, que es la delegación de Madrid capital.</summary>
        internal static bool EsFestivoMadrid(DateTime dia) => GestorFestivos.EsFestivo(dia, Constantes.Almacenes.REINA);

        internal static bool Encendido(ILectorParametrosUsuario lector)
        {
            try
            {
                return lector.LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO,
                    CLAVE_INTERRUPTOR)?.Trim() == "1";
            }
            catch
            {
                return false;
            }
        }

        private static async Task<ResultadoVideosYouTube> ProcesarCanal()
        {
            using (var youtube = new ClienteYouTube())
            {
                return await new ProcesadorVideosYouTube(youtube, new AnalizadorVideosOpenAI(Registrar),
                    new BuscadorReferenciasTienda(Registrar), new RepositorioVideosYouTube(), AvisarNuevoProtocolo, Registrar)
                    .Procesar().ConfigureAwait(false);
            }
        }

        private static async Task AvisarNuevoProtocolo(Video video)
        {
            _ = await new ServicioNotificacionesPush().EnviarATodosDeAplicacion(Constantes.Aplicaciones.NESTO_TIENDAS,
                NotificacionNuevoProtocolo.Crear(video.Titulo, video.Id, $"https://img.youtube.com/vi/{video.VideoId}/hqdefault.jpg"))
                .ConfigureAwait(false);
        }

        private static void Registrar(Exception ex) => ElmahHelper.Log(ex, USUARIO_SISTEMA);
    }
}
