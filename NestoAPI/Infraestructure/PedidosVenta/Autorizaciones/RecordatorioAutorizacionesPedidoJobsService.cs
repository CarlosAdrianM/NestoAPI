using Hangfire;
using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>
    /// Nesto#657 (sugerencia 1523, Carlos 01/12/26): job <c>autorizaciones-pedido-pendientes</c>, de lunes a viernes a las 9:20 (hora
    /// local; en los festivos de Algete no hace nada, <see cref="JobsFestivos"/>). Recuerda por la campana las solicitudes de autorización
    /// de pedidos Pendientes desde hace más de un día laborable a los que pueden autorizarlas y a quien las pidió, una vez por solicitud y
    /// día (<see cref="ServicioAutorizacionesPedido.RecordarPendientes"/>). Nunca rompe: lo que falle va a ELMAH y no se reintenta. Sin la
    /// tabla no hace nada.
    /// </summary>
    public static class RecordatorioAutorizacionesPedidoJobsService
    {
        public const string ID_JOB = "autorizaciones-pedido-pendientes";
        public const string CRON = "20 9 * * 1-5";

        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 600)]
        public static async Task Avisar()
        {
            const string usuario = ServicioAutorizacionesPedido.USUARIO_RECORDATORIO;
            try
            {
                if (JobsFestivos.SaltarSiFestivo("[Autorizaciones de pedidos, Nesto#657] Hoy es festivo en Algete: no se recuerdan las solicitudes pendientes.",
                    usuario, JobsFestivos.EsFestivoAlgete, () => DateTime.Now))
                {
                    return;
                }
                _ = await ServicioAutorizacionesPedido.DeProduccion()
                    .RecordarPendientes(DateTime.Now, JobsFestivos.EsFestivoAlgete, ex => ElmahHelper.Log(ex, usuario))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Nesto#657] Error en el recordatorio de las pendientes: {ex.Message}", ex), usuario);
            }
        }
    }
}
