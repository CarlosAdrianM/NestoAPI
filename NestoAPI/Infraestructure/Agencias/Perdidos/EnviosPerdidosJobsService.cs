using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>Lo que ha hecho el job (para los tests y el registro).</summary>
    public class ResultadoJobEnviosPerdidos
    {
        public int RecibosLiberados { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>
    /// Job «agencias-perdidos» (L-V 9:35): devuelve los recibos retenidos de las reposiciones ya entregadas (o anuladas), por si el gancho del
    /// paso a entregado no llegó (el envío se cerró por un camino que no pasa por él). Las agencias no pagan (Carlos 17/12/26): no se
    /// reclama nada y no hay avisos de reclamación.
    /// </summary>
    public class EnviosPerdidosJobsService
    {
        public const string JOB_ID = "agencias-perdidos";
        public const string CRON = "35 9 * * 1-5";
        internal const string USUARIO_SISTEMA = "Sistema (envíos perdidos)";
        internal const string MENSAJE_FESTIVO = "[Envíos perdidos] No se repasan los envíos perdidos: el día es festivo";

        private readonly ServicioEnviosPerdidos servicio;
        private readonly IRepositorioEnviosPerdidos perdidos;

        internal EnviosPerdidosJobsService(ServicioEnviosPerdidos servicio, IRepositorioEnviosPerdidos perdidos)
        {
            this.servicio = servicio ?? throw new ArgumentNullException(nameof(servicio));
            this.perdidos = perdidos ?? throw new ArgumentNullException(nameof(perdidos));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos (es idempotente: lo que no salga hoy sale mañana).</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            if (JobsFestivos.SaltarSiFestivo(MENSAJE_FESTIVO, USUARIO_SISTEMA, JobsFestivos.EsFestivoAlgete, () => DateTime.Now))
            {
                return;
            }
            try
            {
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    db.Configuration.ProxyCreationEnabled = false;
                    var datos = new DatosEnviosPerdidosSql(db);
                    var servicio = new ServicioEnviosPerdidos(datos, new EscrituraEnviosPerdidosSql(db), new AvisosEnviosPerdidos(db));
                    _ = await new EnviosPerdidosJobsService(servicio, datos.Perdidos).EjecutarAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envíos perdidos] El repaso de los envíos perdidos ha fallado: {ex.Message}", ex));
            }
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoJobEnviosPerdidos> EjecutarAsync()
        {
            var resultado = new ResultadoJobEnviosPerdidos();
            try
            {
                if (!perdidos.TablaDisponible())
                {
                    resultado.Motivo = "Falta el script Scripts/EnviosAgenciaPerdidos.sql.";
                    return resultado;
                }
                resultado.RecibosLiberados = await servicio.LiberarPendientesAsync(USUARIO_SISTEMA).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envíos perdidos] El repaso de los envíos perdidos ha fallado: {ex.Message}", ex));
                resultado.Motivo = ex.Message;
            }
            return resultado;
        }
    }

    /// <summary>
    /// El gancho del paso a entregado (<see cref="ReenvioEntregadoPorLaAgencia.ResolverConContextoPropioAsync(EnviosAgencia, string, string)"/>):
    /// con su propio contexto y sin lanzar nunca.
    /// </summary>
    public static class GanchoEnviosPerdidos
    {
        public static async Task TrasEntregadoAsync(EnviosAgencia envio, string usuario)
        {
            try
            {
                if (envio == null)
                {
                    return;
                }
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    db.Configuration.ProxyCreationEnabled = false;
                    var datos = new DatosEnviosPerdidosSql(db);
                    if (!datos.Perdidos.TablaDisponible())
                    {
                        return;
                    }
                    await new ServicioEnviosPerdidos(datos, new EscrituraEnviosPerdidosSql(db), new AvisosEnviosPerdidos(db))
                        .TrasEntregadoAsync(envio, string.IsNullOrWhiteSpace(usuario) ? EnviosPerdidosJobsService.USUARIO_SISTEMA : usuario).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"[Envío perdido] Tras la entrega del envío {envio?.Numero}: {ex.Message}", ex));
                }
                catch
                {
                    // nunca romper el seguimiento
                }
            }
        }
    }
}
