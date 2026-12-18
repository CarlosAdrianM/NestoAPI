using NestoAPI.Models;
using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>
    /// Job «agencias-avisos-retraso-sombra» (L-V 11:20, solo laborables de Algete): apunta en la tabla de la sombra a quién se habría avisado
    /// hoy de su envío retrasado. A las 11:20 ya han pasado las primeras vueltas del seguimiento automático de la mañana (cada 30 minutos). No
    /// manda nada a nadie. Con el interruptor en «Apagado», nada; sin la tabla, calcula y deja UNA línea en ELMAH (el job corre una vez al día).
    /// </summary>
    public class AvisosRetrasoJobsService
    {
        public const string JOB_ID = "agencias-avisos-retraso-sombra";
        public const string CRON = "20 11 * * 1-5";
        internal const string MENSAJE_FESTIVO = "[Avisos de retraso en sombra] No se calculan: el día es festivo";

        private readonly ServicioAvisosRetrasoSombra servicio;
        private readonly Func<ModoAvisoRetraso> modo;
        private readonly Action<Exception> registrar;

        internal AvisosRetrasoJobsService(ServicioAvisosRetrasoSombra servicio, Func<ModoAvisoRetraso> modo, Action<Exception> registrar)
        {
            this.servicio = servicio ?? throw new ArgumentNullException(nameof(servicio));
            this.modo = modo ?? throw new ArgumentNullException(nameof(modo));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: lo que no salga hoy sale mañana (la regla recupera 2 laborables).</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            if (JobsFestivos.SaltarSiFestivo(MENSAJE_FESTIVO, ServicioAvisosRetrasoSombra.USUARIO_SISTEMA, JobsFestivos.EsFestivoAlgete, () => DateTime.Now))
            {
                return;
            }
            try
            {
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    db.Configuration.ProxyCreationEnabled = false;
                    var servicio = new ServicioAvisosRetrasoSombra(new DatosAvisosRetrasoSql(db), new RepositorioAvisosRetrasoSombra(db),
                        JobsFestivos.EsFestivoAlgete, () => DateTime.Now);
                    _ = await new AvisosRetrasoJobsService(servicio, InterruptorAvisoRetraso.Modo, null).EjecutarAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Avisos de retraso en sombra] El cálculo ha fallado: {ex.Message}", ex));
            }
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoCalculoAvisosRetrasoDTO> EjecutarAsync()
        {
            try
            {
                ModoAvisoRetraso actual = modo();
                if (actual == ModoAvisoRetraso.Apagado)
                {
                    return new ResultadoCalculoAvisosRetrasoDTO { Modo = actual.ToString(), Motivo = ServicioAvisosRetrasoSombra.MOTIVO_APAGADO };
                }
                ResultadoCalculoAvisosRetrasoDTO resultado = await servicio.CalcularAsync(false, actual, ServicioAvisosRetrasoSombra.USUARIO_SISTEMA)
                    .ConfigureAwait(false);
                if (!resultado.TablaDisponible)
                {
                    registrar(new Exception($"[Avisos de retraso en sombra] {ServicioAvisosRetrasoSombra.MOTIVO_SIN_TABLA} Hoy serían {resultado.Avisos.Count}."));
                }
                return resultado;
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Avisos de retraso en sombra] El cálculo ha fallado: {ex.Message}", ex));
                return new ResultadoCalculoAvisosRetrasoDTO { Motivo = ex.Message };
            }
        }
    }
}
