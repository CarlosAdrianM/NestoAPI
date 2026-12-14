using Hangfire;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Modelos
{
    /// <summary>Una fila de dbo.ModelosNotaSemanal: la nota REAL de un modelo en una semana cerrada (lo que predijo frente a lo que pasó).</summary>
    public class FilaNotaSemanal
    {
        public string Modelo { get; set; }
        /// <summary>El lunes de la semana.</summary>
        public DateTime Semana { get; set; }
        public string Metrica { get; set; }
        /// <summary>Null si no se puede calcular (por ejemplo, un AUC sin ningún positivo).</summary>
        public double? Valor { get; set; }
        public int Casos { get; set; }
        public int? Positivos { get; set; }
        public DateTime FechaCalculo { get; set; }
    }

    /// <summary>Lo que se lee de cada predicción guardada con su resultado (columnas comunes a todas las fuentes).</summary>
    public class ObservacionModelo
    {
        public DateTime Fecha { get; set; }
        /// <summary>Vendedor, proveedor... (para las métricas por grupo, como la P@20 por vendedor).</summary>
        public string Grupo { get; set; }
        /// <summary>Cliente, pedido, sugerencia... (para contar distintos).</summary>
        public string Clave { get; set; }
        public double? Puntuacion { get; set; }
        public bool? Positivo { get; set; }
        /// <summary>Error en días (real − previsto) en los modelos de fechas.</summary>
        public double? Error { get; set; }
    }

    /// <summary>Las métricas de la nota real y cómo se leen.</summary>
    public static class MetricasNota
    {
        public const string AUC = "AUC";
        public const string P20 = "P@20";
        public const string ACIERTO = "Acierto";
        public const string ERROR_MEDIO_DIAS = "ErrorMedioDias";
        public const string PCT_TARDE = "PctTarde";

        public static bool MayorEsMejor(string metrica) => metrica != ERROR_MEDIO_DIAS && metrica != PCT_TARDE;

        public static string Nombre(string metrica)
        {
            switch (metrica)
            {
                case ACIERTO: return "acierto";
                case ERROR_MEDIO_DIAS: return "error medio";
                case PCT_TARDE: return "llega más tarde de lo previsto";
                default: return metrica;
            }
        }

        private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

        public static string Formatear(string metrica, double? valor)
        {
            if (valor == null)
            {
                return "—";
            }
            switch (metrica)
            {
                case AUC: return valor.Value.ToString("0.000", Es);
                case ERROR_MEDIO_DIAS: return valor.Value.ToString("0.0", Es) + " días";
                default: return (valor.Value * 100).ToString("0.0", Es) + " %";
            }
        }
    }

    /// <summary>De dónde sale la nota real de un modelo (estrategia: la consulta y las métricas; el núcleo es <see cref="ReglaNotaSemanal"/>).</summary>
    public class FuenteNotaModelo
    {
        public string Modelo { get; set; }
        /// <summary>Días que hay que esperar tras el domingo para que el resultado de la semana esté completo.</summary>
        public int DiasMadurez { get; set; }
        /// <summary>UNA consulta de solo lectura con @desde y @hasta que devuelve Fecha, Grupo, Clave, Puntuacion, Positivo, Error.</summary>
        public string Sql { get; set; }
        /// <summary>La primera es la principal (la de la tendencia del boletín).</summary>
        public string[] Metricas { get; set; }
    }

    /// <summary>
    /// Carlos, 14/12/26: qué modelos tienen nota real (predicción y resultado ya guardados) y cuáles no, con lo que haría falta.
    /// </summary>
    public static class CatalogoNotaModelos
    {
        /// <summary>Lo que se mira de cada modelo; los que no están aquí, en <see cref="SinNota"/>.</summary>
        public static readonly IReadOnlyList<FuenteNotaModelo> Fuentes = new List<FuenteNotaModelo>
        {
            // La probabilidad que vio el vendedor en la lista del día (la de la primera consulta) y si el cliente pidió en 7 días
            // (job «sugerencias-contacto-resultado», 3:25). Solo las atendidas: el modelo predice «pedido si se le llama».
            new FuenteNotaModelo
            {
                Modelo = ClavesModelos.LLAMADAS,
                DiasMadurez = 9,
                Metricas = new[] { MetricasNota.AUC, MetricasNota.P20 },
                Sql = @"
SELECT s.Fecha, RTRIM(s.Vendedor), RTRIM(s.Cliente) + '/' + RTRIM(s.Contacto), CAST(s.Probabilidad AS float), s.PedidoEn7Dias, CAST(NULL AS float)
FROM dbo.SugerenciasContacto s WITH (NOLOCK)
WHERE s.Fecha >= @desde AND s.Fecha < @hasta AND s.Atendida = 1 AND s.Probabilidad > 0 AND s.PedidoEn7Dias IS NOT NULL"
            },
            // La de cada recibo el día de la remesa y si volvió en los 45 días siguientes (job «remesas-impagos-resultado»).
            new FuenteNotaModelo
            {
                Modelo = ClavesModelos.IMPAGADOS,
                DiasMadurez = 46,
                Metricas = new[] { MetricasNota.AUC },
                Sql = @"
SELECT CAST(p.FechaGiro AS datetime), RTRIM(p.Empresa), RTRIM(p.Cliente), p.Probabilidad, p.Devuelto, CAST(NULL AS float)
FROM dbo.RemesasPrediccionesImpago p WITH (NOLOCK)
WHERE p.FechaGiro >= @desde AND p.FechaGiro < @hasta AND p.Probabilidad IS NOT NULL AND p.Devuelto IS NOT NULL"
            },
            // La fecha que dio el modelo al enviar el pedido frente al primer albarán (semana del albarán).
            new FuenteNotaModelo
            {
                Modelo = ClavesModelos.PLAZOS,
                DiasMadurez = 1,
                Metricas = new[] { MetricasNota.ERROR_MEDIO_DIAS, MetricasNota.PCT_TARDE },
                Sql = @"
SELECT CAST(v.PrimerAlbaran AS datetime), RTRIM(v.Proveedor), RTRIM(v.Empresa) + '/' + CAST(v.Pedido AS varchar(12)), CAST(NULL AS float), CAST(NULL AS bit),
    CAST(v.ErrorModeloPrimero AS float)
FROM dbo.vPedidosCompraEnviosError v WITH (NOLOCK)
WHERE v.FechaEnvio >= DATEADD(day, -365, @desde) AND v.PrimerAlbaran >= @desde AND v.PrimerAlbaran < @hasta AND v.FechaModelo IS NOT NULL"
            },
            // Lo que ordenó el modelo 1 (VersionMotor «m1-…», sin la exploración) y si la sugerencia se añadió o entró en el pedido.
            new FuenteNotaModelo
            {
                Modelo = ClavesModelos.SUGERENCIAS,
                DiasMadurez = 7,
                Metricas = new[] { MetricasNota.ACIERTO, MetricasNota.AUC },
                Sql = @"
SELECT m.FechaMostrada, CAST(NULL AS varchar(10)), CAST(m.Id AS varchar(12)), CAST(m.Puntuacion AS float),
    CAST(CASE WHEN m.Respuesta = 'Anadido' OR m.EntroEnPedido = 1 THEN 1 ELSE 0 END AS bit), CAST(NULL AS float)
FROM dbo.SugerenciasProductosMostradas m WITH (NOLOCK)
WHERE m.FechaMostrada >= @desde AND m.FechaMostrada < @hasta AND m.VersionMotor LIKE 'm1-%' AND m.Exploracion = 0
    AND (m.Respuesta IS NOT NULL OR m.EntroEnPedido IS NOT NULL)"
            },
            // La puntuación del modelo 2 en la sombra frente a la respuesta del vendedor (✓ o ✗).
            new FuenteNotaModelo
            {
                Modelo = ClavesModelos.ACEPTACION,
                DiasMadurez = 2,
                Metricas = new[] { MetricasNota.AUC },
                Sql = @"
SELECT m.FechaMostrada, CAST(NULL AS varchar(10)), CAST(m.Id AS varchar(12)), CAST(s.PuntuacionSombra AS float),
    CAST(CASE WHEN m.Respuesta = 'Anadido' THEN 1 ELSE 0 END AS bit), CAST(NULL AS float)
FROM dbo.SugerenciasProductosSombra s WITH (NOLOCK)
JOIN dbo.SugerenciasProductosMostradas m WITH (NOLOCK) ON m.Id = s.MostradaId
WHERE m.FechaMostrada >= @desde AND m.FechaMostrada < @hasta AND s.VersionSombra LIKE 'm2-%' AND s.PuntuacionSombra IS NOT NULL
    AND m.Respuesta IN ('Anadido', 'NoLeInteresa')"
            }
        };

        /// <summary>Los que no tienen nota real todavía y qué haría falta guardar.</summary>
        public static readonly IReadOnlyDictionary<string, string> SinNota = new Dictionary<string, string>
        {
            [ClavesModelos.LLAMADAS_SUBGRUPO] = "no tiene nota real: no se guarda qué subgrupo eligió el vendedor ni la probabilidad del modelo por subgrupo; " +
                "haría falta apuntarlos en SugerenciasContacto y si el pedido de los 7 días incluyó ese subgrupo",
            [ClavesModelos.TIEMPOS_PARADA] = "no tiene nota real: los minutos previstos que se guardan de cada parada son los de la regla, no los del modelo; " +
                "haría falta guardar también los del modelo para compararlos con el tiempo real"
        };

        public static FuenteNotaModelo De(string modelo) => Fuentes.FirstOrDefault(f => f.Modelo == modelo);
    }

    /// <summary>El núcleo de la nota semanal: funciones puras (semanas cerradas y métricas).</summary>
    public static class ReglaNotaSemanal
    {
        /// <summary>Semanas cerradas que se miran hacia atrás.</summary>
        public const int SEMANAS = 12;
        public const int K = 20;

        public static DateTime Lunes(DateTime dia) => dia.Date.AddDays(-(((int)dia.DayOfWeek + 6) % 7));

        /// <summary>Las últimas <paramref name="cuantas"/> semanas (lunes) ya cerradas y maduras el día <paramref name="hoy"/>, de la más antigua a la más reciente.</summary>
        public static List<DateTime> SemanasCerradas(DateTime hoy, int diasMadurez, int cuantas = SEMANAS)
        {
            DateTime ultima = Lunes(hoy.Date.AddDays(-diasMadurez)).AddDays(-7);
            return Enumerable.Range(0, cuantas).Select(i => ultima.AddDays(-7 * (cuantas - 1 - i))).ToList();
        }

        /// <summary>Las filas de las semanas que faltan (<paramref name="yaCalculadas"/> no se tocan; las semanas sin ningún caso, tampoco).</summary>
        public static List<FilaNotaSemanal> Calcular(FuenteNotaModelo fuente, IEnumerable<ObservacionModelo> observaciones, IEnumerable<DateTime> semanas,
            ISet<DateTime> yaCalculadas, DateTime ahora)
        {
            var filas = new List<FilaNotaSemanal>();
            ILookup<DateTime, ObservacionModelo> porSemana = (observaciones ?? Enumerable.Empty<ObservacionModelo>()).ToLookup(o => Lunes(o.Fecha));
            foreach (DateTime semana in semanas.Where(s => yaCalculadas == null || !yaCalculadas.Contains(s)))
            {
                List<ObservacionModelo> deLaSemana = porSemana[semana].ToList();
                if (deLaSemana.Count == 0)
                {
                    continue;
                }
                foreach (string metrica in fuente.Metricas)
                {
                    (double? valor, int casos, int? positivos) = Medir(metrica, deLaSemana);
                    if (casos == 0)
                    {
                        continue;
                    }
                    filas.Add(new FilaNotaSemanal
                    {
                        Modelo = fuente.Modelo,
                        Semana = semana,
                        Metrica = metrica,
                        Valor = valor.HasValue && !double.IsNaN(valor.Value) ? Math.Round(valor.Value, 6) : (double?)null,
                        Casos = casos,
                        Positivos = positivos,
                        FechaCalculo = ahora
                    });
                }
            }
            return filas;
        }

        internal static (double? valor, int casos, int? positivos) Medir(string metrica, List<ObservacionModelo> obs)
        {
            switch (metrica)
            {
                case MetricasNota.AUC:
                    {
                        List<ObservacionModelo> validas = obs.Where(o => o.Puntuacion.HasValue && o.Positivo.HasValue).ToList();
                        int positivos = validas.Count(o => o.Positivo.Value);
                        double auc = ModeloLlamadaPedido.Evaluacion.Metricas.Auc(validas.Select(o => (float)o.Puntuacion.Value).ToList(),
                            validas.Select(o => o.Positivo.Value).ToList());
                        return (double.IsNaN(auc) ? (double?)null : auc, validas.Count, positivos);
                    }
                case MetricasNota.P20:
                    return PrecisionEnK(obs, K);
                case MetricasNota.ACIERTO:
                    {
                        List<ObservacionModelo> validas = obs.Where(o => o.Positivo.HasValue).ToList();
                        int positivos = validas.Count(o => o.Positivo.Value);
                        return (validas.Count == 0 ? (double?)null : (double)positivos / validas.Count, validas.Count, positivos);
                    }
                case MetricasNota.ERROR_MEDIO_DIAS:
                    {
                        List<double> errores = obs.Where(o => o.Error.HasValue).Select(o => Math.Abs(o.Error.Value)).ToList();
                        return (errores.Count == 0 ? (double?)null : errores.Average(), errores.Count, null);
                    }
                case MetricasNota.PCT_TARDE:
                    {
                        List<double> errores = obs.Where(o => o.Error.HasValue).Select(o => o.Error.Value).ToList();
                        int tarde = errores.Count(e => e > 0);
                        return (errores.Count == 0 ? (double?)null : (double)tarde / errores.Count, errores.Count, tarde);
                    }
                default:
                    return (null, 0, null);
            }
        }

        /// <summary>
        /// P@K de la semana: por cada grupo (vendedor) con al menos K contactos distintos, de los K con más probabilidad, cuántos pidieron;
        /// la media de los grupos. Casos = contactos de esos grupos.
        /// </summary>
        internal static (double? valor, int casos, int? positivos) PrecisionEnK(List<ObservacionModelo> obs, int k)
        {
            var precisiones = new List<double>();
            int casos = 0;
            int positivos = 0;
            foreach (IGrouping<string, ObservacionModelo> grupo in obs.Where(o => o.Puntuacion.HasValue && o.Positivo.HasValue).GroupBy(o => o.Grupo ?? ""))
            {
                var contactos = grupo.GroupBy(o => o.Clave ?? "")
                    .Select(c => new { Puntuacion = c.Max(o => o.Puntuacion.Value), Positivo = c.Any(o => o.Positivo.Value) })
                    .ToList();
                if (contactos.Count < k)
                {
                    continue;
                }
                int aciertos = contactos.OrderByDescending(c => c.Puntuacion).Take(k).Count(c => c.Positivo);
                precisiones.Add((double)aciertos / k);
                casos += contactos.Count;
                positivos += contactos.Count(c => c.Positivo);
            }
            return (precisiones.Count == 0 ? (double?)null : precisiones.Average(), casos, positivos);
        }
    }

    /// <summary>Lo que hace falta de la BD para la nota (sustituible en los tests).</summary>
    public interface IAlmacenNotaSemanal
    {
        bool TablaExiste();
        /// <summary>Las semanas ya calculadas de cada modelo desde <paramref name="desde"/>.</summary>
        HashSet<(string Modelo, DateTime Semana)> SemanasCalculadas(DateTime desde);
        /// <summary>UNA consulta de solo lectura (NOLOCK).</summary>
        List<ObservacionModelo> Leer(FuenteNotaModelo fuente, DateTime desde, DateTime hasta);
        void Insertar(IReadOnlyList<FilaNotaSemanal> filas);
        /// <summary>Las notas desde <paramref name="desde"/> (para el boletín). Vacía sin la tabla.</summary>
        List<FilaNotaSemanal> LeerDesde(DateTime desde);
    }

    /// <summary>Lo que ha pasado con cada modelo al calcular la nota.</summary>
    public class ResultadoNotaSemanal
    {
        public bool TablaExiste { get; set; }
        public Dictionary<string, int> Insertadas { get; } = new Dictionary<string, int>();
        public Dictionary<string, string> Errores { get; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// Carlos, 14/12/26: la nota REAL de cada modelo por semana cerrada (lo que predijo frente a lo que pasó), en dbo.ModelosNotaSemanal.
    /// Idempotente: solo calcula las semanas cerradas que faltan (las últimas <see cref="ReglaNotaSemanal.SEMANAS"/>). Solo lee las tablas
    /// de negocio (una consulta por modelo, NOLOCK). Un modelo que falla (su tabla no existe todavía, por ejemplo) no para a los demás.
    /// </summary>
    public class ServicioNotaSemanalModelos
    {
        private readonly IAlmacenNotaSemanal almacen;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrarError;

        public ServicioNotaSemanalModelos(IAlmacenNotaSemanal almacen, Func<DateTime> ahora = null, Action<Exception> registrarError = null)
        {
            this.almacen = almacen ?? throw new ArgumentNullException(nameof(almacen));
            this.ahora = ahora ?? (() => DateTime.Now);
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex, RegistroEntrenamientosModelos.USUARIO_ELMAH));
        }

        public ResultadoNotaSemanal Calcular()
        {
            var resultado = new ResultadoNotaSemanal { TablaExiste = almacen.TablaExiste() };
            if (!resultado.TablaExiste)
            {
                registrarError(new Exception("[Nota semanal de los modelos] Todavía no existe dbo.ModelosNotaSemanal: hay que lanzar " +
                    RegistroEntrenamientosModelos.SCRIPT + ". No se calcula nada."));
                return resultado;
            }
            DateTime momento = ahora();
            DateTime hoy = momento.Date;
            DateTime desde = CatalogoNotaModelos.Fuentes.Min(f => ReglaNotaSemanal.SemanasCerradas(hoy, f.DiasMadurez)[0]);
            HashSet<(string Modelo, DateTime Semana)> hechas = almacen.SemanasCalculadas(desde);
            foreach (FuenteNotaModelo fuente in CatalogoNotaModelos.Fuentes)
            {
                try
                {
                    var yaCalculadas = new HashSet<DateTime>(hechas.Where(h => h.Modelo == fuente.Modelo).Select(h => h.Semana));
                    List<DateTime> faltan = ReglaNotaSemanal.SemanasCerradas(hoy, fuente.DiasMadurez).Where(s => !yaCalculadas.Contains(s)).ToList();
                    if (faltan.Count == 0)
                    {
                        resultado.Insertadas[fuente.Modelo] = 0;
                        continue;
                    }
                    List<ObservacionModelo> observaciones = almacen.Leer(fuente, faltan.Min(), faltan.Max().AddDays(7));
                    List<FilaNotaSemanal> filas = ReglaNotaSemanal.Calcular(fuente, observaciones, faltan, yaCalculadas, momento);
                    if (filas.Count > 0)
                    {
                        almacen.Insertar(filas);
                    }
                    resultado.Insertadas[fuente.Modelo] = filas.Count;
                }
                catch (Exception ex)
                {
                    resultado.Errores[fuente.Modelo] = ex.Message;
                    registrarError(new Exception($"[Nota semanal de los modelos] «{fuente.Modelo}»: {ex.Message}", ex));
                }
            }
            return resultado;
        }
    }

    /// <summary><see cref="IAlmacenNotaSemanal"/> con ADO.NET (fuera del EDMX).</summary>
    public class AlmacenNotaSemanalSql : IAlmacenNotaSemanal
    {
        internal const string NOMBRE_APLICACION = "NestoAPI-NotaModelos";
        private const int TIMEOUT = 120;

        internal const string SQL_EXISTE = "SELECT CASE WHEN OBJECT_ID('dbo.ModelosNotaSemanal', 'U') IS NULL THEN 0 ELSE 1 END";
        internal const string SQL_CALCULADAS = "SELECT DISTINCT RTRIM(Modelo), CAST(Semana AS datetime) FROM dbo.ModelosNotaSemanal WITH (NOLOCK) WHERE Semana >= @desde";
        internal const string SQL_DESDE = "SELECT RTRIM(Modelo), CAST(Semana AS datetime), Metrica, Valor, Casos, Positivos, FechaCalculo FROM dbo.ModelosNotaSemanal WITH (NOLOCK) " +
            "WHERE Semana >= @desde ORDER BY Modelo, Semana, Metrica";
        internal const string SQL_INSERTAR = @"
IF NOT EXISTS (SELECT 1 FROM dbo.ModelosNotaSemanal WHERE Modelo = @modelo AND Semana = @semana AND Metrica = @metrica)
    INSERT INTO dbo.ModelosNotaSemanal (Modelo, Semana, Metrica, Valor, Casos, Positivos, FechaCalculo)
    VALUES (@modelo, @semana, @metrica, @valor, @casos, @positivos, @fecha);";

        private readonly string cadenaConexion;

        public AlmacenNotaSemanalSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static AlmacenNotaSemanalSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new AlmacenNotaSemanalSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public bool TablaExiste()
        {
            using (SqlConnection conexion = Abrir())
            using (var comando = new SqlCommand(SQL_EXISTE, conexion) { CommandTimeout = 30 })
            {
                return Convert.ToInt32(comando.ExecuteScalar()) == 1;
            }
        }

        public HashSet<(string Modelo, DateTime Semana)> SemanasCalculadas(DateTime desde)
        {
            var hechas = new HashSet<(string, DateTime)>();
            using (SqlConnection conexion = Abrir())
            using (var c = new SqlCommand(SQL_CALCULADAS, conexion) { CommandTimeout = 30 })
            {
                c.Parameters.Add("@desde", SqlDbType.Date).Value = desde.Date;
                using (SqlDataReader l = c.ExecuteReader())
                {
                    while (l.Read())
                    {
                        _ = hechas.Add((l.GetString(0), l.GetDateTime(1).Date));
                    }
                }
            }
            return hechas;
        }

        public List<ObservacionModelo> Leer(FuenteNotaModelo fuente, DateTime desde, DateTime hasta)
        {
            var filas = new List<ObservacionModelo>();
            using (SqlConnection conexion = Abrir())
            using (var c = new SqlCommand("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;" + fuente.Sql, conexion) { CommandTimeout = TIMEOUT })
            {
                c.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde.Date;
                c.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta.Date;
                using (SqlDataReader l = c.ExecuteReader())
                {
                    while (l.Read())
                    {
                        filas.Add(new ObservacionModelo
                        {
                            Fecha = l.GetDateTime(0),
                            Grupo = l.IsDBNull(1) ? null : Convert.ToString(l.GetValue(1)),
                            Clave = l.IsDBNull(2) ? null : Convert.ToString(l.GetValue(2)),
                            Puntuacion = l.IsDBNull(3) ? (double?)null : Convert.ToDouble(l.GetValue(3)),
                            Positivo = l.IsDBNull(4) ? (bool?)null : Convert.ToBoolean(l.GetValue(4)),
                            Error = l.IsDBNull(5) ? (double?)null : Convert.ToDouble(l.GetValue(5))
                        });
                    }
                }
            }
            return filas;
        }

        public void Insertar(IReadOnlyList<FilaNotaSemanal> filas)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                foreach (FilaNotaSemanal f in filas)
                {
                    using (var c = new SqlCommand(SQL_INSERTAR, conexion, transaccion) { CommandTimeout = 30 })
                    {
                        c.Parameters.Add("@modelo", SqlDbType.VarChar, 40).Value = f.Modelo;
                        c.Parameters.Add("@semana", SqlDbType.Date).Value = f.Semana.Date;
                        c.Parameters.Add("@metrica", SqlDbType.VarChar, 30).Value = f.Metrica;
                        c.Parameters.Add("@valor", SqlDbType.Float).Value = (object)f.Valor ?? DBNull.Value;
                        c.Parameters.Add("@casos", SqlDbType.Int).Value = f.Casos;
                        c.Parameters.Add("@positivos", SqlDbType.Int).Value = (object)f.Positivos ?? DBNull.Value;
                        c.Parameters.Add("@fecha", SqlDbType.DateTime).Value = f.FechaCalculo;
                        _ = c.ExecuteNonQuery();
                    }
                }
                transaccion.Commit();
            }
        }

        public List<FilaNotaSemanal> LeerDesde(DateTime desde)
        {
            var filas = new List<FilaNotaSemanal>();
            if (!TablaExiste())
            {
                return filas;
            }
            using (SqlConnection conexion = Abrir())
            using (var c = new SqlCommand(SQL_DESDE, conexion) { CommandTimeout = 30 })
            {
                c.Parameters.Add("@desde", SqlDbType.Date).Value = desde.Date;
                using (SqlDataReader l = c.ExecuteReader())
                {
                    while (l.Read())
                    {
                        filas.Add(new FilaNotaSemanal
                        {
                            Modelo = l.GetString(0),
                            Semana = l.GetDateTime(1).Date,
                            Metrica = l.GetString(2).Trim(),
                            Valor = l.IsDBNull(3) ? (double?)null : Convert.ToDouble(l.GetValue(3)),
                            Casos = l.GetInt32(4),
                            Positivos = l.IsDBNull(5) ? (int?)null : l.GetInt32(5),
                            FechaCalculo = l.GetDateTime(6)
                        });
                    }
                }
            }
            return filas;
        }

        private SqlConnection Abrir()
        {
            var conexion = new SqlConnection(cadenaConexion);
            conexion.Open();
            return conexion;
        }
    }

    /// <summary>
    /// Carlos, 14/12/26: job «modelos-nota-semanal», los lunes a las 06:50 (antes del horario y antes del boletín de las 8:35). Solo lee
    /// las tablas de negocio y escribe en dbo.ModelosNotaSemanal. Sin reintentos: el lunes siguiente recoge lo que falte.
    /// </summary>
    public static class NotaSemanalModelosJobsService
    {
        public const string ID_JOB = "modelos-nota-semanal";
        public const string CRON = "50 6 * * 1";

        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        public static void Ejecutar()
        {
            _ = new ServicioNotaSemanalModelos(AlmacenNotaSemanalSql.DesdeConfiguracion()).Calcular();
        }
    }
}
