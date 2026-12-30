using Hangfire;
using Hangfire.Server;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Picking
{
    /// <summary>
    /// NestoAPI#361: el picking de CIERRE del día (el de las 11h), que hasta ahora lanzaba una
    /// tarea del Task Scheduler llamando a la API por HTTP.
    ///
    /// Dos cosas lo hacían frágil, y las dos se arreglan aquí:
    ///
    /// 1. <b>Nadie se enteraba del resultado.</b> Al no haber ninguna pantalla delante, "no ha
    ///    salido picking" significaba tres cosas distintas —no había nada, falló algo, o la tarea
    ///    ni se ejecutó— y el almacén acababa preguntando a Informática. Ahora se avisa por correo
    ///    de los dos primeros casos, así que el silencio solo puede significar el tercero.
    ///
    /// 2. <b>El horizonte de entrega salía del reloj.</b> Ver <c>GestorPicking.SacarPicking(DateTime)</c>:
    ///    arrancar a las 11:00:01 en vez de a las 10:59:59 no dejaba el picking vacío, lo sacaba DE
    ///    MÁS. Ahora el horizonte se declara (hoy) y da igual el segundo en que arranque.
    ///
    /// Con (2) resuelto, llegar tarde dejó de costar nada, que es justo lo que permite moverlo a
    /// Hangfire: el cron dispara con unos segundos de retraso natural y eso ya no importa. Es más,
    /// ahora es una ventaja, porque da margen a que commiteen los pedidos metidos justo antes del
    /// corte.
    /// </summary>
    public class PickingJobsService
    {
        /// <summary>
        /// Punto de entrada para Hangfire (job recurrente <c>picking-cierre-diario</c>).
        ///
        /// <para>NestoAPI#416: es <c>void</c> A PROPÓSITO. Hangfire serializa el valor de retorno
        /// del job y lo escribe dentro de la misma transacción que marca el Succeeded. En la
        /// primera ejecución real (26/08/2026, job 89877) el picking salió bien, pero la lista
        /// completa de pedidos con sus líneas reventó ese commit: la transacción quedó "completada
        /// pero sin desechar" en la conexión dedicada del worker, los 10 reintentos del cambio de
        /// estado reutilizaron la conexión envenenada y el job acabó en Failed sin que fallara
        /// nada del negocio. El resultado solo lo necesita el endpoint manual
        /// (<c>api/Picking/Automatico</c>), que sigue llamando a <see cref="SacarPickingDeCierre"/>.</para>
        ///
        /// <para>30/12/26 (picking por tandas): solo se reintenta si ha fallado ANTES de hacer la lista de hoy
        /// (<see cref="Tandas.ListaDelDiaSinCongelarException"/>): hacerla es idempotente por día. Al minuto, a los 2 y a los 5; el correo
        /// de «ha fallado» sale solo en el último intento. Con la lista ya hecha, o con las tandas apagadas, sigue lo de abajo.</para>
        ///
        /// <para>En lo demás, SIN REINTENTO AUTOMÁTICO a propósito. No es por riesgo —el picking es idempotente,
        /// las líneas ya asignadas se filtran por <c>Picking == null || Picking == 0</c>— sino para
        /// no mandarle al almacén un correo por cada intento. Si falla, se ve en rojo en el
        /// dashboard de Hangfire y se relanza desde ahí con un clic; llegar tarde no tiene ningún
        /// coste.</para>
        /// </summary>
        // NestoAPI#780: se salta los festivos de Algete (actúa sobre el almacén y le manda correo); ver EjecutarJobCierre.
        [AutomaticRetry(Attempts = REINTENTOS_SIN_LISTA, DelaysInSeconds = new[] { 60, 120, 300 }, OnlyOn = new[] { typeof(Tandas.ListaDelDiaSinCongelarException) })]
        [DisableConcurrentExecution(timeoutInSeconds: 600)]
        public static void SacarPickingDeCierreJob(PerformContext contexto)
        {
            int reintento = contexto?.GetJobParameter<int>("RetryCount") ?? REINTENTOS_SIN_LISTA;
            _ = EjecutarJobCierre(JobsFestivos.EsFestivoAlgete, () => DateTime.Now, () => SacarPickingDeCierre(true, reintento < REINTENTOS_SIN_LISTA));
        }

        internal const int REINTENTOS_SIN_LISTA = 3;

        internal const string MENSAJE_FESTIVO = "[Picking] No se saca el picking automático de cierre: el día es festivo";
        internal const string USUARIO_SISTEMA = "Sistema (picking automático)";

        /// <summary>
        /// NestoAPI#780: el job de las 11 no saca picking en festivo de Algete (el 02/11/2026 lo sacó: el cron solo excluye
        /// sábados y domingos). Deja la traza en ELMAH y no hace nada más. El endpoint manual (<c>api/Picking/Automatico</c>)
        /// no pasa por aquí: si alguien lo pide a mano en festivo, es su decisión. Devuelve true si ha sacado el picking.
        /// </summary>
        internal static bool EjecutarJobCierre(Func<DateTime, bool> esFestivo, Func<DateTime> ahora, Action sacarPicking,
            Action<Exception, string> trazar = null)
        {
            if (JobsFestivos.SaltarSiFestivo(MENSAJE_FESTIVO, USUARIO_SISTEMA, esFestivo, ahora, trazar))
            {
                return false;
            }
            sacarPicking();
            return true;
        }

        /// <summary>
        /// El picking de cierre en sí. Lo comparten el job de Hangfire (vía
        /// <see cref="SacarPickingDeCierreJob"/>, que tira el resultado) y el endpoint manual
        /// <c>api/Picking/Automatico</c> (que responde con él): una sola implementación para los
        /// dos. La protección contra ejecuciones solapadas de cualquier origen es el applock de
        /// <c>GestorPicking</c> (NestoAPI#405), no los filtros de Hangfire.
        /// </summary>
        public static List<PedidoPicking> SacarPickingDeCierre() => SacarPickingDeCierre(false, false);

        private static List<PedidoPicking> SacarPickingDeCierre(bool delJob, bool quedanReintentos)
        {
            // 30/12/26: con el interruptor encendido, se congela la lista de hoy y sale la primera tanda (Tandas.ServicioPickingTandas).
            if (PickingTandas.Activo(DateTime.Today))
            {
                return SacarPickingDeCierre(() =>
                {
                    Tandas.ResultadoSiguienteTandaDTO tanda = new Tandas.ServicioPickingTandas().Cierre(USUARIO_SISTEMA, delJob);
                    CrearAvisador().AvisarTanda(tanda.Texto, DateTime.Now);
                    return tanda.Pedidos;
                }, quedanReintentos);
            }
            if (PickingTandas.Encendido(DateTime.Today))
            {
                ElmahHelper.Log(new Exception("[Picking por tandas] Está encendido, pero falta la tabla dbo.PickingListaDia " +
                    "(Scripts/PickingListaDia_Tandas.sql): el picking de cierre sale entero, como siempre."), USUARIO_SISTEMA);
            }
            return SacarPickingDeCierre(() =>
            {
                GestorPicking gestorPicking = CrearGestor();
                // El horizonte es un DATO, no una lectura del reloj: este es el picking de HOY.
                gestorPicking.SacarPicking(DateTime.Today);
                return gestorPicking.PedidosEnPicking();
            });
        }

        /// <param name="quedanReintentos">Si no ha llegado a hacer la lista, el job lo repite solo: queda en ELMAH y no se manda el correo todavía.</param>
        private static List<PedidoPicking> SacarPickingDeCierre(Func<List<PedidoPicking>> sacar, bool quedanReintentos = false)
        {
            try
            {
                return sacar();
            }
            catch (Tandas.ListaDelDiaSinCongelarException ex) when (quedanReintentos)
            {
                ElmahHelper.Log(new Exception($"[Picking por tandas] El job de las 11 no ha podido hacer la lista de hoy y lo va a repetir: {ex.Message}", ex), USUARIO_SISTEMA);
                throw;
            }
            catch (Exception ex)
            {
                CrearAvisador().Avisar(ex, DateTime.Now);

                // "No había nada que sacar" es un resultado NORMAL, no un fallo: el almacén ya está
                // avisado y el job no debe quedarse en rojo por ello (si no, el dashboard mentiría
                // justo los días tranquilos). Cualquier otra cosa sí se relanza, para que Hangfire
                // la registre y se vea en el dashboard.
                // 20/11/26: también si los únicos candidatos son de clientes que cierran el día de la entrega (PICKING_CLIENTE_CERRADO).
                if (AvisadorPickingAutomatico.NoEsUnFallo(ex))
                {
                    return new List<PedidoPicking>();
                }

                throw;
            }
        }

        internal static GestorPicking CrearGestor()
        {
            ModulosPicking modulos = new ModulosPicking
            {
                rellenadorPicking = new RellenadorPickingService(),
                rellenadorStocks = new RellenadorStocksService(),
                rellenadorUbicaciones = new RellenadorUbicacionesService(),
                finalizador = new FinalizadorPicking()
            };

            return new GestorPicking(modulos);
        }

        internal static AvisadorPickingAutomatico CrearAvisador()
        {
            return new AvisadorPickingAutomatico(
                new ServicioCorreoElectronico(),
                new LectorParametrosUsuario());
        }
    }
}
