using Hangfire;
using NestoAPI.Infraestructure.Diagnostico;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.CambioAnio
{
    public interface IServicioCambioAnioSeries
    {
        /// <summary>Con <paramref name="ensayo"/> no escribe nada.</summary>
        Task<ResultadoCambioAnioSeriesDTO> Cambiar(int anio, bool ensayo, string usuario);
    }

    /// <summary>dbo.Series no está en el EDMX: SQL a mano. El Contador lo pone el disparador trgSeriesUpdateFacturaInicial, como con el UPDATE de siempre.</summary>
    public class ServicioCambioAnioSeries : IServicioCambioAnioSeries
    {
        /// <summary>Tabla del rastro en Modificaciones.</summary>
        public const string RASTRO = "SeriesCambioAnio";

        internal const string SQL_SERIES = @"
SELECT RTRIM(s.Empresa) AS Empresa, RTRIM(s.[Número]) AS Serie, RTRIM(CAST(s.[Descripción] AS varchar(100))) AS Descripcion,
       RTRIM(CAST(s.[Factura Inicial] AS varchar(20))) AS FacturaInicial, RTRIM(CAST(s.Contador AS varchar(20))) AS Contador
FROM dbo.Series s {0} ORDER BY s.Empresa, s.[Número]";

        internal const string SQL_CAMBIAR = "UPDATE dbo.Series SET [Factura Inicial] = @Nueva WHERE Empresa = @Empresa AND [Número] = @Serie";

        internal const string SQL_PERMISO = "SELECT ISNULL(HAS_PERMS_BY_NAME('dbo.Series', 'OBJECT', 'UPDATE'), 0)";

        private readonly Func<NVEntities> crearContexto;

        public ServicioCambioAnioSeries(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public async Task<ResultadoCambioAnioSeriesDTO> Cambiar(int anio, bool ensayo, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                bool permiso = (await db.Database.SqlQuery<int>(SQL_PERMISO).ToListAsync().ConfigureAwait(false)).First() == 1;
                if (ensayo)
                {
                    return Rematar(ReglaCambioAnioSeries.Planificar(await Leer(db, "WITH (NOLOCK)").ConfigureAwait(false), anio), true, permiso);
                }
                // Lo normal casi todos los días de enero: ya está hecho y no se abre transacción ni se bloquea nada
                ResultadoCambioAnioSeriesDTO plan = ReglaCambioAnioSeries.Planificar(await Leer(db, string.Empty).ConfigureAwait(false), anio);
                if (plan.Cambios.Count > 0)
                {
                    plan = await UnidadDeTrabajo.TodoONadaAsync(db, $"Cambio de año de las series de facturas a {anio}", async u =>
                    {
                        ResultadoCambioAnioSeriesDTO dentro = ReglaCambioAnioSeries.Planificar(await Leer(db, "WITH (UPDLOCK, HOLDLOCK)").ConfigureAwait(false), anio);
                        foreach (CambioSerieDTO c in dentro.Cambios)
                        {
                            _ = await db.Database.ExecuteSqlCommandAsync(SQL_CAMBIAR,
                                new SqlParameter("@Nueva", SqlDbType.VarChar, 10) { Value = c.FacturaInicialNueva },
                                new SqlParameter("@Empresa", SqlDbType.VarChar, 10) { Value = c.Empresa },
                                new SqlParameter("@Serie", SqlDbType.VarChar, 10) { Value = c.Serie }).ConfigureAwait(false);
                        }
                        List<SerieFacturaFila> despues = await Leer(db, string.Empty).ConfigureAwait(false);
                        foreach (CambioSerieDTO c in dentro.Cambios)
                        {
                            SerieFacturaFila fila = despues.Single(s => s.Empresa == c.Empresa && s.Serie == c.Serie);
                            if (fila.FacturaInicial?.Trim() != c.FacturaInicialNueva)
                            {
                                throw new InvalidOperationException($"La serie {c.Serie} de la empresa {c.Empresa} no ha quedado con la factura inicial {c.FacturaInicialNueva}, sino con «{fila.FacturaInicial}».");
                            }
                            c.ContadorNuevo = fila.Contador?.Trim();
                        }
                        if (dentro.Cambios.Count > 0)
                        {
                            _ = db.Modificaciones.Add(new Modificacion
                            {
                                Tabla = RASTRO,
                                Anterior = JsonConvert.SerializeObject(dentro.Cambios.Select(c => new { c.Empresa, c.Serie, FacturaInicial = c.FacturaInicialAnterior, Contador = c.ContadorAnterior })),
                                Nuevo = JsonConvert.SerializeObject(new { dentro.Anio, Series = dentro.Cambios.Select(c => new { c.Empresa, c.Serie, FacturaInicial = c.FacturaInicialNueva, Contador = c.ContadorNuevo }) }),
                                Usuario = usuario,
                                Fecha = DateTime.Now
                            });
                            _ = await db.SaveChangesAsync().ConfigureAwait(false);
                        }
                        return dentro;
                    }).ConfigureAwait(false);
                }
                return Rematar(plan, false, permiso);
            }
        }

        private static Task<List<SerieFacturaFila>> Leer(NVEntities db, string bloqueo) =>
            db.Database.SqlQuery<SerieFacturaFila>(string.Format(SQL_SERIES, bloqueo)).ToListAsync();

        private static ResultadoCambioAnioSeriesDTO Rematar(ResultadoCambioAnioSeriesDTO r, bool ensayo, bool permiso)
        {
            r.Ensayo = ensayo;
            r.TienePermiso = permiso;
            if (!permiso)
            {
                r.Avisos.Insert(0, "La cuenta de la API no puede escribir en la tabla Series: el cambio de año fallaría. Falta lanzar Scripts/CambioAnioSeries_Permiso.sql.");
            }
            r.Mensaje = r.Cambios.Count == 0
                ? $"Todas las series están ya en {r.FacturaInicial} o por encima: no hay nada que cambiar."
                : ensayo
                    ? $"Ensayo: no se ha cambiado nada. Se pondría la factura inicial {r.FacturaInicial} en {r.Cambios.Count} series."
                    : $"Se ha puesto la factura inicial {r.FacturaInicial} en {r.Cambios.Count} series.";
            return r;
        }
    }

    /// <summary>
    /// El 1 de enero a las 0:05 y, por si el servidor estaba parado o falló, cada día de enero a las 6:00. Sin nada que cambiar no escribe ni manda correo.
    /// </summary>
    public class CambioAnioSeriesJobsService
    {
        public const string JOB_ID = "series-cambio-anio";
        public const string JOB_ID_REPASO = "series-cambio-anio-repaso";
        public const string CRON = "5 0 1 1 *";
        public const string CRON_REPASO = "0 6 * 1 *";
        /// <summary>ParametrosUsuario «(defecto)»: sin fila = encendido; «0» o «Apagado» lo para. El endpoint a mano funciona igual.</summary>
        public const string CLAVE = "Facturacion.SeriesCambioDeAnio";
        internal const string USUARIO = "Sistema (cambio de año)";
        internal const string PREFIJO = "[Series: cambio de año]";

        private readonly IServicioCambioAnioSeries servicio;
        private readonly IServicioCorreoElectronico correo;
        private readonly Func<bool> encendido;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Action<Exception> registrar;

        internal CambioAnioSeriesJobsService(IServicioCambioAnioSeries servicio, IServicioCorreoElectronico correo, Func<bool> encendido, Func<DateTime> ahoraMadrid, Action<Exception> registrar)
        {
            this.servicio = servicio;
            this.correo = correo;
            this.encendido = encendido;
            this.ahoraMadrid = ahoraMadrid;
            this.registrar = registrar;
        }

        /// <summary>Sin reintentos: el repaso de las 6:00 es el reintento y así un fallo no manda un correo detrás de otro.</summary>
        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(300)]
        public static Task Ejecutar() => new CambioAnioSeriesJobsService(new ServicioCambioAnioSeries(), new ServicioCorreoElectronico(), LeerEncendido,
            MedicionConsultasJobsService.AhoraMadrid, e => ElmahHelper.Log(e)).EjecutarAsync();

        /// <summary>Nunca lanza: si no se puede leer, encendido.</summary>
        public static bool LeerEncendido()
        {
            try
            {
                return ReglaCambioAnioSeries.Encendido(new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", CLAVE));
            }
            catch
            {
                return true;
            }
        }

        internal async Task EjecutarAsync()
        {
            if (!encendido())
            {
                return;
            }
            int anio = ahoraMadrid().Year;
            ResultadoCambioAnioSeriesDTO r;
            try
            {
                r = await servicio.Cambiar(anio, false, USUARIO).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} No se han podido cambiar las series a {anio}: {ex.Message}", ex));
                Enviar(() => CorreoCambioAnioSeries.Fallo(anio, MedidorConsultas.MensajeCompleto(ex)));
                throw;
            }
            if (r.Cambios.Count > 0)
            {
                Enviar(() => CorreoCambioAnioSeries.Hecho(r));
            }
        }

        private void Enviar(Func<MailMessage> componer)
        {
            try
            {
                using (MailMessage mail = componer())
                {
                    if (!correo.EnviarCorreoSMTP(mail))
                    {
                        registrar(new Exception($"{PREFIJO} No se ha podido mandar el correo «{mail.Subject}»."));
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} No se ha podido mandar el correo: {ex.Message}", ex));
            }
        }
    }
}
