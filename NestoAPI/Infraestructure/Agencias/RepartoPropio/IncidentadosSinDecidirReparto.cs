using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Un incidentado de la 14 tal como lo lee el aviso (sugerencia 1701, corte 2).</summary>
    public class IncidentadoRepartoLeido
    {
        public int Numero { get; set; }
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public short Bultos { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        /// <summary>Desde cuándo está incidentado: el último cambio de Estado en EnviosHistoria (o, sin él, su última modificación o su fecha).</summary>
        public DateTime Desde { get; set; }
        /// <summary>Hay otro envío posterior del mismo pedido (en cualquier estado). Se avisa igual, diciéndolo: si lo sustituyera sin dudas, ya se habría cerrado solo.</summary>
        public int TieneEnvioNuevo { get; set; }
    }

    /// <summary>Lo que hace falta para decidir si se avisa de un incidentado.</summary>
    public class CandidatoAvisoIncidentado
    {
        public IncidentadoRepartoLeido Envio { get; set; }
        /// <summary>Tiene una fila en EnviosAgenciaReenvios (Reenviar, Abonar o lo que la agencia acabó entregando).</summary>
        public bool TieneDecision { get; set; }
        /// <summary>El tipo de nota del pedido (Entrega, Recogida, Cobro) o null si no es una nota.</summary>
        public string TipoNota { get; set; }
        /// <summary>Sus bultos con su última lectura (<see cref="ReglaCierreAManoRepartoPropio.Bultos"/>).</summary>
        public List<BultoCierreReparto> Bultos { get; set; } = new List<BultoCierreReparto>();
    }

    /// <summary>
    /// Sugerencia 1701, corte 2 (Carlos 16/12/26): aviso a Almacén de los incidentados de la 14 que llevan 2 días laborables sin que nadie
    /// decida qué hacer, con todos sus bultos de vuelta en el almacén. LA REGLA, pura.
    /// </summary>
    public static class ReglaIncidentadosSinDecidir
    {
        /// <summary>Interruptor en ParametrosUsuario «(defecto)»: sin fila, encendido; «0» lo apaga.</summary>
        public const string PARAMETRO = "RepartoPropio.AvisoIncidentadosSinDecidir";
        public const int DIAS_LABORABLES = 2;
        /// <summary>Rastro en Modificaciones (Tabla), una fila por envío avisado: así no se repite.</summary>
        public const string TABLA_RASTRO = "RepartoIncidentadoSinDecidir";
        public const string TIPO_NOTIFICACION = "RepartoIncidentadosSinDecidir";
        public const int MAXIMO_EN_EL_AVISO = 15;

        /// <summary>«252100|202612141820»: el envío y desde cuándo está incidentado (si vuelve a estarlo otro día, se avisa otra vez).</summary>
        public static string Clave(IncidentadoRepartoLeido e)
            => e.Numero.ToString(CultureInfo.InvariantCulture) + "|" + e.Desde.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

        /// <summary>El primer día en que se avisa: <see cref="DIAS_LABORABLES"/> laborables (sin fines de semana ni festivos de Algete) después.</summary>
        public static DateTime DiaDeAviso(DateTime desde, Func<DateTime, bool> esFestivo)
            => ReglasEfectosLiquidados.SumarLaborables(desde.Date, DIAS_LABORABLES, esFestivo);

        /// <summary>
        /// Los que hay que avisar hoy: sin decisión (Reenviar/Abonar; también si el pedido tiene un envío nuevo que no se sabe si lo sustituye), que no son la parada de una nota de recogida
        /// o de cobro, con TODOS sus bultos de vuelta en el almacén (si alguno falta, es otra cosa: no hay nada que decidir todavía), con 2 días
        /// laborables cumplidos y sin avisar antes.
        /// </summary>
        public static List<CandidatoAvisoIncidentado> ParaAvisar(IEnumerable<CandidatoAvisoIncidentado> candidatos, DateTime ahora,
            Func<DateTime, bool> esFestivo, ISet<string> yaAvisados)
            => (candidatos ?? Enumerable.Empty<CandidatoAvisoIncidentado>())
                .Where(c => c?.Envio != null && !c.TieneDecision)
                .Where(c => !EsNotaSinEnvio(c.TipoNota))
                .Where(c => c.Bultos != null && c.Bultos.Count > 0 && c.Bultos.All(b => b.Situacion == SituacionesBultoCierre.EN_ALMACEN))
                .Where(c => ahora.Date >= DiaDeAviso(c.Envio.Desde, esFestivo))
                .Where(c => yaAvisados == null || !yaAvisados.Contains(Clave(c.Envio)))
                .OrderBy(c => c.Envio.Desde).ThenBy(c => c.Envio.Numero)
                .ToList();

        private static bool EsNotaSinEnvio(string tipoNota)
        {
            string t = TiposNotaEntrega.Normalizar(tipoNota);
            return t == TiposNotaEntrega.RECOGIDA || t == TiposNotaEntrega.COBRO;
        }

        public static string Titulo(int cuantos)
            => cuantos == 1
                ? "Un envío del reparto propio lleva 2 días o más incidentado sin decidir qué hacer"
                : $"{cuantos} envíos del reparto propio llevan 2 días o más incidentados sin decidir qué hacer";

        public static string Cuerpo(IReadOnlyList<CandidatoAvisoIncidentado> avisar)
        {
            string lista = string.Join("; ", avisar.Take(MAXIMO_EN_EL_AVISO).Select(c =>
                $"{c.Envio.Numero} (pedido {c.Envio.Pedido}, {c.Envio.Nombre?.Trim()}, incidentado el {c.Envio.Desde.ToString("dd/MM", CultureInfo.InvariantCulture)}, " +
                $"{(c.Bultos.Count == 1 ? "1 bulto" : $"{c.Bultos.Count} bultos")}{(c.Envio.TieneEnvioNuevo != 0 ? ", el pedido tiene otro envío posterior" : string.Empty)})")) +
                (avisar.Count > MAXIMO_EN_EL_AVISO ? $" y {avisar.Count - MAXIMO_EN_EL_AVISO} más" : string.Empty);
            return (avisar.Count == 1 ? "Tiene todos sus bultos de vuelta en el almacén y nadie ha decidido si se vuelve a enviar o se abona: "
                    : "Tienen todos sus bultos de vuelta en el almacén y nadie ha decidido si se vuelven a enviar o se abonan: ") +
                lista + ". Decídalo en Agencias › Incidentados («Reenviar» o «Abonar»; si no lo sabe, pregunte al vendedor). " +
                "Si ya está resuelto de otra forma, «Dar por cerrado».";
        }

        public static NotificacionPushDTO Notificacion(IReadOnlyList<CandidatoAvisoIncidentado> avisar) => new NotificacionPushDTO
        {
            Titulo = Titulo(avisar.Count),
            Cuerpo = Cuerpo(avisar),
            Tipo = TIPO_NOTIFICACION,
            Datos = new Dictionary<string, string>
            {
                ["tipo"] = TIPO_NOTIFICACION,
                ["envios"] = string.Join(",", avisar.Select(c => c.Envio.Numero.ToString(CultureInfo.InvariantCulture)))
            }
        };
    }

    /// <summary>Lo que lee y escribe el aviso. Sustituible en los tests.</summary>
    public interface IRepositorioIncidentadosSinDecidir
    {
        /// <summary>El interruptor. Lanza si no se puede leer.</summary>
        string LeerInterruptor();
        /// <summary>Los incidentados de la 14 (como mucho 500).</summary>
        Task<List<IncidentadoRepartoLeido>> LeerIncidentados();
        /// <summary>Los envíos (de los dados) con una fila en EnviosAgenciaReenvios.</summary>
        Task<HashSet<int>> ConDecision(IReadOnlyCollection<int> envios);
        /// <summary>Historia y cargas de sus bultos. Null si faltan las tablas de la furgoneta.</summary>
        Task<LecturaBultosCierre> LeerBultos(IReadOnlyCollection<int> envios);
        Task<string> TipoNota(int pedido);
        /// <summary>Las claves ya avisadas (Modificaciones, desde esa fecha).</summary>
        Task<HashSet<string>> YaAvisados(DateTime desde);
        Task MarcarAvisados(IEnumerable<string> claves, string texto);
    }

    public class RepositorioIncidentadosSinDecidirSql : IRepositorioIncidentadosSinDecidir
    {
        private readonly NVEntities db;

        public RepositorioIncidentadosSinDecidirSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public string LeerInterruptor()
            => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, ReglaIncidentadosSinDecidir.PARAMETRO);

        /// <summary>Pocos (los incidentados de la 14): sin bloquear a nadie.</summary>
        internal const string SQL_INCIDENTADOS = @"
SELECT TOP 500 e.Numero, RTRIM(e.Empresa) AS Empresa, e.Pedido, e.Bultos, RTRIM(e.Cliente) AS Cliente, RTRIM(e.Nombre) AS Nombre,
    COALESCE((SELECT MAX(h.FechaModificacion) FROM dbo.EnviosHistoria h WITH (NOLOCK) WHERE h.NumeroEnvio = e.Numero AND h.Campo = 'Estado'),
        e.FechaModificacion, CAST(e.Fecha AS datetime)) AS Desde,
    CASE WHEN EXISTS (SELECT 1 FROM dbo.EnviosAgencia n WITH (NOLOCK) WHERE n.Pedido = e.Pedido AND n.Empresa = e.Empresa AND n.Numero > e.Numero)
        THEN 1 ELSE 0 END AS TieneEnvioNuevo
FROM dbo.EnviosAgencia e WITH (NOLOCK)
WHERE e.Agencia = @agencia AND e.Estado = @incidentado
ORDER BY e.Numero";

        public Task<List<IncidentadoRepartoLeido>> LeerIncidentados()
            => db.Database.SqlQuery<IncidentadoRepartoLeido>(SQL_INCIDENTADOS,
                new SqlParameter("@agencia", Constantes.Agencias.AGENCIA_REPARTO_PROPIO),
                new SqlParameter("@incidentado", Constantes.Agencias.ESTADO_INCIDENTADO)).ToListAsync();

        public async Task<HashSet<int>> ConDecision(IReadOnlyCollection<int> envios)
        {
            Dictionary<int, RegistroReenvioEnvio> filas = await new RepositorioReenviosEnvio(db).LeerAsync(envios).ConfigureAwait(false);
            return new HashSet<int>(filas.Keys);
        }

        public async Task<LecturaBultosCierre> LeerBultos(IReadOnlyCollection<int> envios)
        {
            var furgoneta = new RepositorioFurgoneta(db);
            if (!furgoneta.ScriptAplicado())
            {
                return null;
            }
            var lectura = new LecturaBultosCierre
            {
                Historia = await furgoneta.LeerHistoria(new ConsultaMovimientosBulto { Envios = envios }).ConfigureAwait(false) ?? new List<MovimientoBultoReparto>()
            };
            var cargas = new RepositorioCargaFurgoneta(db);
            if (cargas.ScriptAplicado())
            {
                lectura.Cargas = await cargas.LeerCargas(envios).ConfigureAwait(false) ?? new List<CargaBultoReparto>();
            }
            return lectura;
        }

        public Task<string> TipoNota(int pedido) => new DatosAnulacionEnvioRepartoPropioEF(db).TipoNota(pedido);

        public async Task<HashSet<string>> YaAvisados(DateTime desde)
        {
            List<string> claves = await db.Database.SqlQuery<string>(
                "SELECT Anterior FROM dbo.Modificaciones WITH (NOLOCK) WHERE Fecha >= @desde AND Tabla = @tabla",
                new SqlParameter("@desde", desde), new SqlParameter("@tabla", ReglaIncidentadosSinDecidir.TABLA_RASTRO)).ToListAsync().ConfigureAwait(false);
            return new HashSet<string>(claves.Where(c => c != null).Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
        }

        public async Task MarcarAvisados(IEnumerable<string> claves, string texto)
        {
            foreach (string clave in claves ?? Enumerable.Empty<string>())
            {
                _ = await db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo) VALUES (@tabla, @clave, @texto)",
                    new SqlParameter("@tabla", ReglaIncidentadosSinDecidir.TABLA_RASTRO), new SqlParameter("@clave", clave),
                    new SqlParameter("@texto", texto ?? string.Empty)).ConfigureAwait(false);
            }
        }
    }

    public class ResultadoAvisoIncidentadosSinDecidir
    {
        public bool Avisado { get; set; }
        public string Motivo { get; set; }
        public List<int> Envios { get; set; } = new List<int>();
        public int Avisados { get; set; }
    }

    /// <summary>
    /// Sugerencia 1701, corte 2: job <see cref="JOB_ID"/> de lunes a viernes a las 9:25, solo los laborables de Algete. UN aviso en la
    /// campana de Almacén con todos los incidentados de la 14 que lo necesitan (<see cref="ReglaIncidentadosSinDecidir.ParaAvisar"/>);
    /// cada uno se avisa una vez (rastro en Modificaciones). Solo lectura salvo el rastro. Un fallo al leer = hoy no se avisa (ELMAH).
    /// </summary>
    public class AvisoIncidentadosSinDecidirJobsService
    {
        public const string JOB_ID = "reparto-incidentados-sin-decidir";
        public const string CRON = "25 9 * * 1-5";
        internal const string USUARIO_SISTEMA = "Sistema (incidentados sin decidir)";
        internal const string MENSAJE_FESTIVO = "[Reparto propio, sugerencia 1701] No se avisa de los incidentados sin decidir: el día es festivo";

        private readonly IRepositorioIncidentadosSinDecidir repositorio;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Func<IServicioNotificacionesPush> notificaciones;
        private readonly Func<string, List<string>> miembros;
        private readonly Action<Exception> registrar;

        internal AvisoIncidentadosSinDecidirJobsService(IRepositorioIncidentadosSinDecidir repositorio, Func<DateTime, bool> esFestivo,
            Func<IServicioNotificacionesPush> notificaciones, Func<string, List<string>> miembros, Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.esFestivo = esFestivo;
            this.notificaciones = notificaciones ?? throw new ArgumentNullException(nameof(notificaciones));
            this.miembros = miembros ?? (_ => new List<string>());
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento avisaría dos veces.</summary>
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
                    _ = await new AvisoIncidentadosSinDecidirJobsService(new RepositorioIncidentadosSinDecidirSql(db), JobsFestivos.EsFestivoAlgete,
                        () => new ServicioNotificacionesPush(), MiembrosGrupoDominio.Leer).EjecutarAsync(DateTime.Now).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioCierreAutomaticoRepartoPropio.PREFIJO} El aviso de los incidentados sin decidir ha fallado: {ex.Message}", ex));
            }
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoAvisoIncidentadosSinDecidir> EjecutarAsync(DateTime ahora)
        {
            var resultado = new ResultadoAvisoIncidentadosSinDecidir();
            try
            {
                if (!JobsFestivos.EsLaborable(ahora.Date, esFestivo))
                {
                    resultado.Motivo = "Hoy no es laborable.";
                    return resultado;
                }
                if (!ReglaCierreAutomaticoRepartoPropio.Encendido(repositorio.LeerInterruptor()))
                {
                    resultado.Motivo = $"Apagado ({ReglaIncidentadosSinDecidir.PARAMETRO}).";
                    return resultado;
                }
                List<IncidentadoRepartoLeido> incidentados = (await repositorio.LeerIncidentados().ConfigureAwait(false) ?? new List<IncidentadoRepartoLeido>())
                    .Where(e => ahora.Date >= ReglaIncidentadosSinDecidir.DiaDeAviso(e.Desde, esFestivo))
                    .ToList();
                if (incidentados.Count == 0)
                {
                    resultado.Motivo = "No hay incidentados del reparto propio que avisar.";
                    return resultado;
                }
                List<int> numeros = incidentados.Select(e => e.Numero).ToList();
                HashSet<int> conDecision = await repositorio.ConDecision(numeros).ConfigureAwait(false) ?? new HashSet<int>();
                incidentados = incidentados.Where(e => !conDecision.Contains(e.Numero)).ToList();
                if (incidentados.Count == 0)
                {
                    resultado.Motivo = "Todos tienen una decisión apuntada.";
                    return resultado;
                }
                LecturaBultosCierre lectura = await repositorio.LeerBultos(incidentados.Select(e => e.Numero).ToList()).ConfigureAwait(false);
                if (lectura == null)
                {
                    resultado.Motivo = "Faltan las tablas de la furgoneta: no se sabe dónde están los bultos.";
                    return resultado;
                }
                var candidatos = new List<CandidatoAvisoIncidentado>();
                foreach (IncidentadoRepartoLeido e in incidentados)
                {
                    candidatos.Add(new CandidatoAvisoIncidentado
                    {
                        Envio = e,
                        TipoNota = e.Pedido.HasValue && e.Pedido.Value > 0 ? await repositorio.TipoNota(e.Pedido.Value).ConfigureAwait(false) : null,
                        Bultos = ReglaCierreAManoRepartoPropio.Bultos(e.Numero, e.Bultos, lectura.Historia, lectura.Cargas)
                    });
                }
                HashSet<string> yaAvisados = await repositorio.YaAvisados(incidentados.Min(e => e.Desde).Date).ConfigureAwait(false) ?? new HashSet<string>();
                List<CandidatoAvisoIncidentado> avisar = ReglaIncidentadosSinDecidir.ParaAvisar(candidatos, ahora, esFestivo, yaAvisados);
                if (avisar.Count == 0)
                {
                    resultado.Motivo = "No hay incidentados del reparto propio que avisar.";
                    return resultado;
                }
                NotificacionPushDTO notificacion = ReglaIncidentadosSinDecidir.Notificacion(avisar);
                IServicioNotificacionesPush servicio = notificaciones();
                foreach (string usuario in new HashSet<string>((miembros(Constantes.GruposSeguridad.ALMACEN) ?? new List<string>())
                    .Where(u => !string.IsNullOrWhiteSpace(u)).Select(AvisosFurgonetaSinDescargar.ConDominio), StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        await servicio.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                        resultado.Avisados++;
                    }
                    catch (Exception ex)
                    {
                        registrar(new Exception($"{ServicioCierreAutomaticoRepartoPropio.PREFIJO} No se ha podido avisar a {usuario} de los incidentados sin decidir: {ex.Message}", ex));
                    }
                }
                if (resultado.Avisados == 0)
                {
                    // Sin nadie avisado no se apunta: mañana se vuelve a intentar.
                    resultado.Motivo = "No se ha podido avisar a nadie de Almacén.";
                    return resultado;
                }
                await repositorio.MarcarAvisados(avisar.Select(c => ReglaIncidentadosSinDecidir.Clave(c.Envio)), notificacion.Titulo).ConfigureAwait(false);
                resultado.Avisado = true;
                resultado.Envios = avisar.Select(c => c.Envio.Numero).ToList();
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ServicioCierreAutomaticoRepartoPropio.PREFIJO} El aviso de los incidentados sin decidir ha fallado: {ex.Message}", ex));
                resultado.Motivo = ex.Message;
            }
            return resultado;
        }
    }
}
