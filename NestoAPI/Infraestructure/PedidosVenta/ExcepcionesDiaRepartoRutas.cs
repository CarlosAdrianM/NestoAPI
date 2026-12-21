using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Excepción del día de reparto de nuestra ruta (Carlos 21/12/26, fiestas de Navidad): la ruta que tocaría
    /// <see cref="FechaNominal"/> (un día de lunes a viernes; afecta a los pedidos cuyo día de reparto es ese día de la semana)
    /// sale de verdad <see cref="FechaReparto"/>, antes o después. Tabla <c>dbo.RutasDiaRepartoExcepciones</c>, fuera del EDMX.
    /// </summary>
    public class ExcepcionDiaRepartoRutaDTO
    {
        public DateTime FechaNominal { get; set; }
        public DateTime FechaReparto { get; set; }
        public string Motivo { get; set; }
        /// <summary>Solo lectura.</summary>
        public string Usuario { get; set; }
        /// <summary>Solo lectura.</summary>
        public DateTime? FechaModificacion { get; set; }
        /// <summary>Solo lectura: «jueves 24/12 → miércoles 23/12».</summary>
        public string Texto { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de qué excepción se puede guardar. La fecha de reparto manda tal cual (no se vuelve a pasar por festivos),
    /// así que se comprueba aquí que la furgoneta sale ese día.
    /// </summary>
    public static class ReglaExcepcionDiaRepartoRuta
    {
        /// <summary>Como mucho una semana: <see cref="CalendarioRutasDia.ProximoDiaReparto(DayOfWeek, DateTime, Func{DateTime, bool}, Func{DateTime, DateTime?})"/> mira con ese margen.</summary>
        public const int MAXIMO_DIAS_DESPLAZAMIENTO = 7;
        public const int LONGITUD_MOTIVO = 200;

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <returns>El error de usted, o null si vale.</returns>
        public static string Validar(DateTime? fechaNominal, DateTime? fechaReparto, string motivo, DateTime hoy, Func<DateTime, bool> esFestivoRepartoPropio)
        {
            if (!fechaNominal.HasValue || fechaNominal.Value == default(DateTime))
            {
                return "Falta la fecha en que tocaría la ruta.";
            }
            if (!fechaReparto.HasValue || fechaReparto.Value == default(DateTime))
            {
                return "Falta la fecha en que sale de verdad.";
            }
            DateTime nominal = fechaNominal.Value.Date;
            DateTime reparto = fechaReparto.Value.Date;
            if (EsFinDeSemana(nominal))
            {
                return $"El {Fecha(nominal)} es fin de semana: nuestra ruta solo tiene días de lunes a viernes.";
            }
            if (nominal < hoy.Date)
            {
                return $"El {Fecha(nominal)} ya ha pasado.";
            }
            if (reparto < hoy.Date)
            {
                return $"No puede salir el {Fecha(reparto)}: ya ha pasado.";
            }
            if (reparto == nominal)
            {
                return "La fecha en que sale es la misma en que tocaría: no hace falta ninguna excepción.";
            }
            if (Math.Abs((reparto - nominal).TotalDays) > MAXIMO_DIAS_DESPLAZAMIENTO)
            {
                return $"No se puede mover la ruta más de {MAXIMO_DIAS_DESPLAZAMIENTO} días.";
            }
            if (EsFinDeSemana(reparto))
            {
                return $"El {Fecha(reparto)} es fin de semana: elija un día laborable.";
            }
            if (esFestivoRepartoPropio != null && esFestivoRepartoPropio(reparto))
            {
                return $"El {Fecha(reparto)} es festivo o no hay reparto propio: elija otro día.";
            }
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return "Falta el motivo.";
            }
            return null;
        }

        /// <summary>«jueves 24/12/2026 → miércoles 23/12/2026».</summary>
        public static string Texto(DateTime nominal, DateTime reparto) => $"{Fecha(nominal)} → {Fecha(reparto)}";

        internal static string Fecha(DateTime dia) => $"{dia.ToString("dddd", ES)} {dia:dd/MM/yyyy}";

        private static bool EsFinDeSemana(DateTime dia) => dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday;
    }

    /// <summary>
    /// Las excepciones del día de reparto de nuestra ruta en caché (fecha nominal → fecha en que sale), como
    /// <see cref="DiasRepartoCodigosPostales"/>: se leen como mucho una vez cada <see cref="DURACION_CACHE"/> y
    /// <see cref="Invalidar"/> (al escribir por api/Festivos/RutaInterna) hace que la siguiente consulta vuelva a leer. Sin lector
    /// (las pruebas) o sin la tabla: ninguna (todo como antes). Si falla la lectura, lo último leído y ELMAH. Nunca lanza.
    /// El lector lo pone Startup (<see cref="UsarBaseDeDatos"/>).
    /// </summary>
    public static class ExcepcionesDiaRepartoRutas
    {
        public static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(10);

        /// <summary>Hacia atrás: una fecha guardada de hace unos días aún puede preguntar por su semana.</summary>
        public const int DIAS_ATRAS = 21;

        internal const string SQL_LEER =
            "IF OBJECT_ID(N'dbo.RutasDiaRepartoExcepciones', N'U') IS NOT NULL " +
            "SELECT CAST(FechaNominal AS datetime) AS FechaNominal, CAST(FechaReparto AS datetime) AS FechaReparto " +
            "FROM dbo.RutasDiaRepartoExcepciones WITH (NOLOCK) " +
            "WHERE FechaNominal >= DATEADD(day, -21, CAST(GETDATE() AS date))";

        private static readonly IReadOnlyDictionary<DateTime, DateTime> NINGUNA = new Dictionary<DateTime, DateTime>();
        private static readonly object candado = new object();
        private static Func<IEnumerable<KeyValuePair<DateTime, DateTime>>> lector;
        private static Action<Exception> registrar;
        private static Func<DateTime> reloj = () => DateTime.UtcNow;
        private static IReadOnlyDictionary<DateTime, DateTime> enCache = NINGUNA;
        private static DateTime caducaEn = DateTime.MinValue;

        /// <summary>Fecha nominal → fecha en que sale. Nunca lanza ni devuelve null.</summary>
        public static IReadOnlyDictionary<DateTime, DateTime> Actuales
        {
            get
            {
                Func<IEnumerable<KeyValuePair<DateTime, DateTime>>> lectorActual = lector;
                if (lectorActual == null)
                {
                    return enCache;
                }
                DateTime ahora = reloj();
                if (ahora < caducaEn)
                {
                    return enCache;
                }
                Exception error = null;
                IReadOnlyDictionary<DateTime, DateTime> resultado;
                lock (candado)
                {
                    if (ahora < caducaEn)
                    {
                        return enCache;
                    }
                    try
                    {
                        enCache = Interpretar(lectorActual());
                    }
                    catch (Exception ex)
                    {
                        error = new Exception($"[Día de reparto de nuestra ruta] No se han podido leer las excepciones (se usa lo último leído): {ex.Message}", ex);
                    }
                    caducaEn = ahora + DURACION_CACHE;
                    resultado = enCache;
                }
                if (error != null)
                {
                    try
                    {
                        registrar?.Invoke(error);
                    }
                    catch
                    {
                        // El registro nunca puede tumbar el calendario.
                    }
                }
                return resultado;
            }
        }

        /// <summary>La fecha en que sale la ruta que tocaría <paramref name="fechaNominal"/>, o null si no tiene excepción.</summary>
        public static DateTime? FechaRepartoDe(DateTime fechaNominal)
            => Actuales.TryGetValue(fechaNominal.Date, out DateTime reparto) ? reparto : (DateTime?)null;

        /// <summary>Al escribir en la tabla: la siguiente consulta la vuelve a leer.</summary>
        public static void Invalidar()
        {
            lock (candado)
            {
                caducaEn = DateTime.MinValue;
            }
        }

        internal static IReadOnlyDictionary<DateTime, DateTime> Interpretar(IEnumerable<KeyValuePair<DateTime, DateTime>> filas)
        {
            var resultado = new Dictionary<DateTime, DateTime>();
            foreach (KeyValuePair<DateTime, DateTime> fila in filas ?? Enumerable.Empty<KeyValuePair<DateTime, DateTime>>())
            {
                if (fila.Key != default(DateTime) && fila.Value != default(DateTime))
                {
                    resultado[fila.Key.Date] = fila.Value.Date;
                }
            }
            return resultado;
        }

        private class FilaLeida
        {
            public DateTime FechaNominal { get; set; }
            public DateTime FechaReparto { get; set; }
        }

        /// <summary>Startup: lee la tabla con su propio contexto.</summary>
        public static void UsarBaseDeDatos(Action<Exception> registrarError)
        {
            Configurar(LeerDeLaBaseDeDatos, registrarError);
        }

        internal static IEnumerable<KeyValuePair<DateTime, DateTime>> LeerDeLaBaseDeDatos()
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<FilaLeida>(SQL_LEER).ToList()
                    .Select(f => new KeyValuePair<DateTime, DateTime>(f.FechaNominal, f.FechaReparto))
                    .ToList();
            }
        }

        /// <summary>Pone el lector (null = sin BD: ninguna excepción) y vacía la caché.</summary>
        internal static void Configurar(Func<IEnumerable<KeyValuePair<DateTime, DateTime>>> nuevoLector, Action<Exception> registrarError = null,
            Func<DateTime> nuevoReloj = null)
        {
            lock (candado)
            {
                lector = nuevoLector;
                registrar = registrarError;
                reloj = nuevoReloj ?? (() => DateTime.UtcNow);
                enCache = NINGUNA;
                caducaEn = DateTime.MinValue;
            }
        }

        /// <summary>Pruebas: con estas excepciones (fecha nominal → fecha en que sale).</summary>
        internal static void ConfigurarPara(IDictionary<DateTime, DateTime> excepciones)
        {
            List<KeyValuePair<DateTime, DateTime>> filas = excepciones?.ToList() ?? new List<KeyValuePair<DateTime, DateTime>>();
            Configurar(() => filas);
        }

        /// <summary>Pruebas: vuelve al estado de arranque (sin lector: ninguna excepción).</summary>
        internal static void Reiniciar() => Configurar(null);
    }

    /// <summary>Lo que ha pasado al escribir una excepción.</summary>
    public enum ResultadoEscrituraExcepcionRuta
    {
        Hecho,
        SinTabla,
        NoExiste
    }

    /// <summary>Acceso a <c>dbo.RutasDiaRepartoExcepciones</c> (sustituible en los tests).</summary>
    public interface IRepositorioExcepcionesDiaRepartoRutas
    {
        /// <summary>Las de <paramref name="desde"/> en adelante, por fecha nominal; null si no existe la tabla.</summary>
        Task<List<ExcepcionDiaRepartoRutaDTO>> Leer(DateTime desde);
        /// <summary>Crea o cambia la de esa fecha nominal y deja el rastro en Modificaciones.</summary>
        Task<ResultadoEscrituraExcepcionRuta> Guardar(ExcepcionDiaRepartoRutaDTO excepcion, string usuario);
        Task<ResultadoEscrituraExcepcionRuta> Borrar(DateTime fechaNominal, string usuario);
    }

    public class RepositorioExcepcionesDiaRepartoRutas : IRepositorioExcepcionesDiaRepartoRutas
    {
        internal const string SQL_HAY_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.RutasDiaRepartoExcepciones', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_LEER =
            "SELECT CAST(FechaNominal AS datetime) AS FechaNominal, CAST(FechaReparto AS datetime) AS FechaReparto, Motivo, " +
            "RTRIM(Usuario) AS Usuario, CAST(FechaModificacion AS datetime) AS FechaModificacion, CAST(NULL AS nvarchar(100)) AS Texto " +
            "FROM dbo.RutasDiaRepartoExcepciones WITH (NOLOCK) " +
            "WHERE FechaNominal >= @desde ORDER BY FechaNominal";

        internal const string SQL_GUARDAR = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @anterior nvarchar(400) = (SELECT CONCAT(CONVERT(char(10), FechaReparto, 103), N' ', Motivo)
                                   FROM dbo.RutasDiaRepartoExcepciones WITH (UPDLOCK, HOLDLOCK) WHERE FechaNominal = @nominal);
IF @anterior IS NULL
    INSERT INTO dbo.RutasDiaRepartoExcepciones (FechaNominal, FechaReparto, Motivo, Usuario, FechaModificacion)
    VALUES (@nominal, @reparto, @motivo, @usuario, GETDATE());
ELSE
    UPDATE dbo.RutasDiaRepartoExcepciones SET FechaReparto = @reparto, Motivo = @motivo, Usuario = @usuario, FechaModificacion = GETDATE()
    WHERE FechaNominal = @nominal;
INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario)
VALUES (N'RutasDiaRepartoExcepciones',
        CONCAT(CONVERT(char(10), @nominal, 103), N': ', ISNULL(@anterior, N'sin excepción')),
        CONCAT(CONVERT(char(10), @nominal, 103), N': ', CONVERT(char(10), @reparto, 103), N' ', @motivo),
        @usuario);
COMMIT TRANSACTION;";

        internal const string SQL_BORRAR = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @anterior nvarchar(400) = (SELECT CONCAT(CONVERT(char(10), FechaReparto, 103), N' ', Motivo)
                                   FROM dbo.RutasDiaRepartoExcepciones WITH (UPDLOCK, HOLDLOCK) WHERE FechaNominal = @nominal);
IF @anterior IS NOT NULL
BEGIN
    DELETE FROM dbo.RutasDiaRepartoExcepciones WHERE FechaNominal = @nominal;
    INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario)
    VALUES (N'RutasDiaRepartoExcepciones', CONCAT(CONVERT(char(10), @nominal, 103), N': ', @anterior),
            CONCAT(CONVERT(char(10), @nominal, 103), N': sin excepción'), @usuario);
END
COMMIT TRANSACTION;
SELECT CAST(CASE WHEN @anterior IS NULL THEN 0 ELSE 1 END AS bit);";

        private readonly Func<NVEntities> crearContexto;

        public RepositorioExcepcionesDiaRepartoRutas(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() =>
            {
                var db = new NVEntities();
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return db;
            });
        }

        private static async Task<bool> HayTabla(NVEntities db)
            => (await db.Database.SqlQuery<bool>(SQL_HAY_TABLA).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<List<ExcepcionDiaRepartoRutaDTO>> Leer(DateTime desde)
        {
            using (NVEntities db = crearContexto())
            {
                if (!await HayTabla(db).ConfigureAwait(false))
                {
                    return null;
                }
                List<ExcepcionDiaRepartoRutaDTO> filas = await db.Database.SqlQuery<ExcepcionDiaRepartoRutaDTO>(SQL_LEER,
                    new SqlParameter("@desde", System.Data.SqlDbType.Date) { Value = desde.Date }).ToListAsync().ConfigureAwait(false);
                foreach (ExcepcionDiaRepartoRutaDTO fila in filas)
                {
                    fila.Texto = ReglaExcepcionDiaRepartoRuta.Texto(fila.FechaNominal, fila.FechaReparto);
                }
                return filas;
            }
        }

        public async Task<ResultadoEscrituraExcepcionRuta> Guardar(ExcepcionDiaRepartoRutaDTO excepcion, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                if (!await HayTabla(db).ConfigureAwait(false))
                {
                    return ResultadoEscrituraExcepcionRuta.SinTabla;
                }
                _ = await db.Database.ExecuteSqlCommandAsync(TransactionalBehavior.DoNotEnsureTransaction, SQL_GUARDAR,
                    new SqlParameter("@nominal", System.Data.SqlDbType.Date) { Value = excepcion.FechaNominal.Date },
                    new SqlParameter("@reparto", System.Data.SqlDbType.Date) { Value = excepcion.FechaReparto.Date },
                    new SqlParameter("@motivo", System.Data.SqlDbType.NVarChar, ReglaExcepcionDiaRepartoRuta.LONGITUD_MOTIVO) { Value = excepcion.Motivo ?? string.Empty },
                    new SqlParameter("@usuario", System.Data.SqlDbType.NVarChar, 50) { Value = usuario ?? string.Empty }).ConfigureAwait(false);
                return ResultadoEscrituraExcepcionRuta.Hecho;
            }
        }

        public async Task<ResultadoEscrituraExcepcionRuta> Borrar(DateTime fechaNominal, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                if (!await HayTabla(db).ConfigureAwait(false))
                {
                    return ResultadoEscrituraExcepcionRuta.SinTabla;
                }
                List<bool> borrada = await db.Database.SqlQuery<bool>(SQL_BORRAR,
                    new SqlParameter("@nominal", System.Data.SqlDbType.Date) { Value = fechaNominal.Date },
                    new SqlParameter("@usuario", System.Data.SqlDbType.NVarChar, 50) { Value = usuario ?? string.Empty }).ToListAsync().ConfigureAwait(false);
                return borrada.FirstOrDefault() ? ResultadoEscrituraExcepcionRuta.Hecho : ResultadoEscrituraExcepcionRuta.NoExiste;
            }
        }
    }
}
