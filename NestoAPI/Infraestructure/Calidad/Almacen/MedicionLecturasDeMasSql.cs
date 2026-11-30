using Hangfire;
using NestoAPI.Infraestructure.Calidad.PedidoPerfecto;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Common;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Almacen
{
    public interface ILectorLecturasDeMas
    {
        /// <summary>Las recogidas (PICK y REPO) cuya PRIMERA lectura del recorrido cae en [desde, hasta), con lo leído de más.</summary>
        LecturaMedicionLecturasDeMas Leer(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// NestoAPI#914 (30/11/26): SOLO LECTURA (READ UNCOMMITTED / NOLOCK), por tandas de un mes (<see cref="LectorPedidoPerfectoSql.Tandas"/>), como
    /// los demás lectores de Calidad. Cada tanda es UNA ida: las recogidas con lecturas del recorrido en la tanda (IX_PreparacionEscaneos_Fecha)
    /// cuya primera lectura cae dentro; de ahí, todo por clave (IX_PreparacionEscaneos_Origen; LinPedidoVta por Empresa + Picking;
    /// PreExtrProducto/ExtractoProducto por Empresa + NºTraspaso; DiferenciasReposiciones por traspaso). Solo baja al detalle (lectura a lectura,
    /// packing, tienda) de los productos sospechosos (lo leído pasa de lo esperado hoy).
    /// </summary>
    public class LectorLecturasDeMasSql : ILectorLecturasDeMas
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (lecturas de más #914)";
        internal const int TIMEOUT_SEGUNDOS = 300;

        internal const string SQL_TABLAS = @"
SELECT CAST(CASE WHEN OBJECT_ID('dbo.PreparacionEscaneos', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Escaneos,
       CAST(CASE WHEN COL_LENGTH('dbo.PreparacionEscaneos', 'TotalParada') IS NULL THEN 0 ELSE 1 END AS bit) AS TotalParada,
       CAST(CASE WHEN OBJECT_ID('dbo.DiferenciasReposiciones', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Diferencias";

        /// <summary>{0}: lo que pedían las paradas al leer (SUM de los TotalParada distintos) o NULL sin la columna.</summary>
        internal const string SQL_UNIVERSO = @"
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
IF OBJECT_ID('tempdb..#c') IS NOT NULL DROP TABLE #c;
IF OBJECT_ID('tempdb..#k') IS NOT NULL DROP TABLE #k;
IF OBJECT_ID('tempdb..#t') IS NOT NULL DROP TABLE #t;
IF OBJECT_ID('tempdb..#e') IS NOT NULL DROP TABLE #e;
IF OBJECT_ID('tempdb..#s') IS NOT NULL DROP TABLE #s;
SELECT DISTINCT e.TipoOrigen, e.NumeroOrigen
INTO #c
FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
WHERE e.Empresa = @empresa AND e.Fase = 'PICK' AND e.FechaEscaneo >= @desde AND e.FechaEscaneo < @hasta AND e.TipoOrigen IN ('PICK', 'REPO');
SELECT c.TipoOrigen, c.NumeroOrigen, MIN(e.FechaEscaneo) AS Fecha
INTO #k
FROM #c c
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = c.TipoOrigen AND e.NumeroOrigen = c.NumeroOrigen AND e.Fase = 'PICK'
GROUP BY c.TipoOrigen, c.NumeroOrigen
HAVING MIN(e.FechaEscaneo) >= @desde;
SELECT k.TipoOrigen, k.NumeroOrigen, RTRIM(e.Producto) AS Producto,
       CAST(SUM(CASE WHEN e.Metodo <> 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Cogidas,
       CAST(SUM(CASE WHEN e.Metodo = 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Faltas,
       {0} AS EsperadoAlLeer
INTO #t
FROM #k k
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = k.TipoOrigen AND e.NumeroOrigen = k.NumeroOrigen AND e.Fase = 'PICK'
GROUP BY k.TipoOrigen, k.NumeroOrigen, RTRIM(e.Producto)
HAVING SUM(CASE WHEN e.Metodo <> 'FALTA' THEN e.Cantidad ELSE 0 END) > 0;
CREATE TABLE #e (TipoOrigen char(4) NOT NULL, NumeroOrigen int NOT NULL, Producto varchar(20) NOT NULL, Esperado int NULL, Servido int NULL);
INSERT INTO #e (TipoOrigen, NumeroOrigen, Producto, Esperado, Servido)
SELECT 'PICK', l.Picking, RTRIM(l.Producto),
       CAST(SUM(ISNULL(l.Cantidad, 0) - ISNULL(l.Recoger, 0)) AS int),
       CAST(SUM(CASE WHEN l.Estado >= 2 THEN ISNULL(l.Cantidad, 0) - ISNULL(l.Recoger, 0) ELSE 0 END) AS int)
FROM (SELECT DISTINCT NumeroOrigen FROM #k WHERE TipoOrigen = 'PICK') k
INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = @empresa AND l.Picking = k.NumeroOrigen
LEFT JOIN Productos p WITH (NOLOCK) ON p.Empresa = l.Empresa AND p.[Número] = l.Producto
WHERE l.TipoLinea = 1 AND ISNULL(p.Ficticio, 0) = 0 AND ISNULL(l.Cantidad, 0) - ISNULL(l.Recoger, 0) > 0
GROUP BY l.Picking, RTRIM(l.Producto);
INSERT INTO #e (TipoOrigen, NumeroOrigen, Producto, Esperado, Servido)
SELECT 'REPO', x.Traspaso, x.Producto, CAST(-SUM(x.Cantidad) AS int), NULL
FROM (
    SELECT s.[NºTraspaso] AS Traspaso, RTRIM(s.[Número]) AS Producto, s.Cantidad
    FROM (SELECT DISTINCT NumeroOrigen FROM #k WHERE TipoOrigen = 'REPO') k
    INNER JOIN PreExtrProducto s WITH (NOLOCK) ON s.Empresa = @empresa AND s.[NºTraspaso] = k.NumeroOrigen
    INNER JOIN Almacenes a WITH (NOLOCK) ON a.Empresa = s.Empresa AND a.[Número] = s.[Almacén] AND s.Diario = a.DiarioSalidaRep
    WHERE s.Cantidad < 0
    UNION ALL
    SELECT x.[NºTraspaso], RTRIM(x.[Número]), x.Cantidad
    FROM (SELECT DISTINCT NumeroOrigen FROM #k WHERE TipoOrigen = 'REPO') k
    INNER JOIN ExtractoProducto x WITH (NOLOCK) ON x.Empresa = @empresa AND x.[NºTraspaso] = k.NumeroOrigen
    INNER JOIN Almacenes a WITH (NOLOCK) ON a.Empresa = x.Empresa AND a.[Número] = x.[Almacén] AND x.Diario = a.DiarioSalidaRep
    WHERE x.Cantidad < 0
) x
GROUP BY x.Traspaso, x.Producto;
SELECT t.TipoOrigen, t.NumeroOrigen, t.Producto, RTRIM(p.Nombre) AS Descripcion, t.Cogidas, t.Faltas, e.Esperado, e.Servido, t.EsperadoAlLeer, k.Fecha
INTO #s
FROM #t t
INNER JOIN #k k ON k.TipoOrigen = t.TipoOrigen AND k.NumeroOrigen = t.NumeroOrigen
LEFT JOIN #e e ON e.TipoOrigen = t.TipoOrigen AND e.NumeroOrigen = t.NumeroOrigen AND e.Producto = t.Producto
LEFT JOIN Productos p WITH (NOLOCK) ON p.Empresa = @empresa AND p.[Número] = t.Producto
WHERE t.Cogidas > ISNULL(e.Esperado, 0);
SELECT RTRIM(s.TipoOrigen), s.NumeroOrigen, s.Producto, s.Descripcion, s.Cogidas, s.Faltas, s.Esperado, s.Servido, s.EsperadoAlLeer, s.Fecha FROM #s s;
SELECT RTRIM(e.TipoOrigen), e.NumeroOrigen, RTRIM(e.Producto), RTRIM(e.Usuario), RTRIM(e.Dispositivo), CAST(e.Cantidad AS int), e.FechaEscaneo, e.FechaRegistro
FROM #s s
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = s.TipoOrigen AND e.NumeroOrigen = s.NumeroOrigen AND e.Fase = 'PICK'
                                                AND e.Producto = s.Producto
WHERE e.Metodo <> 'FALTA';
SELECT s.NumeroOrigen, s.Producto,
       CAST(SUM(CASE WHEN e.Metodo <> 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Metidas,
       CAST(SUM(CASE WHEN e.Metodo = 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Faltas
FROM #s s
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = s.NumeroOrigen AND e.Fase = 'PACK'
                                                AND e.Producto = s.Producto
WHERE s.TipoOrigen = 'PICK'
GROUP BY s.NumeroOrigen, s.Producto;
";

        internal const string SQL_TOTAL_PARADA = "CAST(SUM(DISTINCT CASE WHEN e.Metodo <> 'FALTA' AND e.Cantidad > 0 THEN e.TotalParada END) AS int)";
        internal const string SQL_SIN_TOTAL_PARADA = "CAST(NULL AS int)";

        internal const string SQL_DIFERENCIAS = @"
SELECT d.NumTraspaso, RTRIM(d.Producto), d.Diferencia, RTRIM(d.Resolucion)
FROM #s s
INNER JOIN dbo.DiferenciasReposiciones d WITH (NOLOCK) ON d.Empresa = @empresa AND d.NumTraspaso = s.NumeroOrigen AND d.Producto = s.Producto
WHERE s.TipoOrigen = 'REPO';
";

        internal const string SQL_FIN = @"
DROP TABLE #s;
DROP TABLE #e;
DROP TABLE #t;
DROP TABLE #k;
DROP TABLE #c;";

        private readonly string cadenaConexion;

        public LectorLecturasDeMasSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static LectorLecturasDeMasSql DesdeConfiguracion() =>
            new LectorLecturasDeMasSql(CadenaConexion(NOMBRE_APLICACION));

        internal static string CadenaConexion(string aplicacion)
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = aplicacion }.ConnectionString;
        }

        /// <summary>El lote de una tanda (público para poder lanzarlo a mano en SSMS con @empresa, @desde y @hasta).</summary>
        public static string Lote(bool totalParada, bool diferencias) =>
            string.Format(CultureInfo.InvariantCulture, SQL_UNIVERSO, totalParada ? SQL_TOTAL_PARADA : SQL_SIN_TOTAL_PARADA)
            + (diferencias ? SQL_DIFERENCIAS : string.Empty)
            + SQL_FIN;

        public LecturaMedicionLecturasDeMas Leer(string empresa, DateTime desde, DateTime hasta)
        {
            var lectura = new LecturaMedicionLecturasDeMas();
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                bool escaneos, totalParada, diferencias;
                using (var comando = new SqlCommand(SQL_TABLAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    _ = r.Read();
                    escaneos = r.GetBoolean(0);
                    totalParada = r.GetBoolean(1);
                    diferencias = r.GetBoolean(2);
                }
                lectura.HayDiferencias = diferencias;
                if (!escaneos)
                {
                    lectura.Avisos.Add("No existe dbo.PreparacionEscaneos: no hay nada que medir.");
                    return lectura;
                }
                if (!totalParada)
                {
                    lectura.Avisos.Add("Sin PreparacionEscaneos.TotalParada (Scripts/Issue713): no se descartan las líneas cambiadas después de leer.");
                }
                if (!diferencias)
                {
                    lectura.Avisos.Add("Sin dbo.DiferenciasReposiciones: no se sabe si la tienda apuntó la sobra.");
                }
                string lote = Lote(totalParada, diferencias);
                foreach (Tuple<DateTime, DateTime> tanda in LectorPedidoPerfectoSql.Tandas(desde, hasta))
                {
                    using (var comando = new SqlCommand(lote, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = tanda.Item1;
                        comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = tanda.Item2;
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            LeerTanda(r, diferencias, lectura);
                        }
                    }
                }
            }
            return lectura;
        }

        /// <summary>Los resultados de una tanda, en el orden del lote (público para los tests con resultados simulados).</summary>
        public static void LeerTanda(DbDataReader r, bool diferencias, LecturaMedicionLecturasDeMas lectura)
        {
            while (r.Read())
            {
                lectura.Sospechosos.Add(new SospechosoLecturaDeMas
                {
                    TipoOrigen = Texto(r, 0),
                    NumeroOrigen = Entero(r, 1),
                    Producto = Texto(r, 2),
                    Descripcion = Texto(r, 3),
                    Cogidas = Entero(r, 4),
                    Faltas = Entero(r, 5),
                    Esperado = EnteroNulo(r, 6),
                    Servido = EnteroNulo(r, 7),
                    EsperadoAlLeer = EnteroNulo(r, 8),
                    FechaPrimeraLectura = Convert.ToDateTime(r.GetValue(9), CultureInfo.InvariantCulture)
                });
            }
            if (r.NextResult())
            {
                while (r.Read())
                {
                    lectura.Lecturas.Add(new LecturaSospechosaDeMas
                    {
                        TipoOrigen = Texto(r, 0),
                        NumeroOrigen = Entero(r, 1),
                        Producto = Texto(r, 2),
                        Usuario = Texto(r, 3),
                        Dispositivo = Texto(r, 4),
                        Cantidad = Entero(r, 5),
                        FechaEscaneo = Convert.ToDateTime(r.GetValue(6), CultureInfo.InvariantCulture),
                        FechaRegistro = Convert.ToDateTime(r.GetValue(7), CultureInfo.InvariantCulture)
                    });
                }
            }
            if (r.NextResult())
            {
                while (r.Read())
                {
                    lectura.Packing.Add(new PackingSospechosoDeMas
                    {
                        Picking = Entero(r, 0),
                        Producto = Texto(r, 1),
                        Metidas = Entero(r, 2),
                        Faltas = Entero(r, 3)
                    });
                }
            }
            if (diferencias && r.NextResult())
            {
                while (r.Read())
                {
                    lectura.Diferencias.Add(new DiferenciaReposicionDeMas
                    {
                        Traspaso = Entero(r, 0),
                        Producto = Texto(r, 1),
                        Diferencia = Entero(r, 2),
                        Resolucion = Texto(r, 3)
                    });
                }
            }
        }

        private static int Entero(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);

        private static int? EnteroNulo(DbDataReader r, int i) => r.IsDBNull(i) ? (int?)null : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);

        private static string Texto(DbDataReader r, int i)
        {
            if (r.IsDBNull(i))
            {
                return null;
            }
            string texto = Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)?.Trim();
            return string.IsNullOrEmpty(texto) ? null : texto;
        }
    }

    public interface IRepositorioLecturasDeMas
    {
        bool TablaExiste();
        /// <summary>Sustituye lo medido del periodo (por fecha de la primera lectura) por <paramref name="casos"/>, en una transacción.</summary>
        void Guardar(string empresa, DateTime desde, DateTime hasta, IReadOnlyCollection<CasoLecturaDeMasDTO> casos);
        List<CasoLecturaDeMasDTO> Leer(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// dbo.CalidadLecturasDeMas (Scripts/Issue914l_CalidadLecturasDeMas.sql, fuera del EDMX): un caso por recogida y producto, con la fecha en
    /// que se midió. Medir otra vez el mismo periodo lo sustituye (DELETE + INSERT en una transacción).
    /// </summary>
    public class RepositorioLecturasDeMasSql : IRepositorioLecturasDeMas
    {
        public const string TABLA = "dbo.CalidadLecturasDeMas";
        public const string SCRIPT = "Scripts/Issue914l_CalidadLecturasDeMas.sql";
        internal const string NOMBRE_APLICACION = "NestoAPI (lecturas de más #914, guardar)";

        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.CalidadLecturasDeMas', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_BORRAR = "DELETE FROM dbo.CalidadLecturasDeMas WHERE Empresa = @empresa AND FechaPrimeraLectura >= @desde AND FechaPrimeraLectura < @hasta";
        internal const string SQL_INSERTAR = @"
INSERT INTO dbo.CalidadLecturasDeMas (Empresa, TipoOrigen, NumeroOrigen, Producto, Descripcion, FechaPrimeraLectura, Esperado, Cogidas, DeMas, Faltas,
       Clase, MotivoDescarte, Usuarios, Personas, Dispositivos, RetrasoMaximoSegundos, SubioTarde, SegundosEntreLecturas, Despues, UnidadesDespues, MedidoEl)
VALUES (@empresa, @tipo, @numero, @producto, @descripcion, @fecha, @esperado, @cogidas, @deMas, @faltas,
       @clase, @motivo, @usuarios, @personas, @dispositivos, @retraso, @subioTarde, @segundos, @despues, @unidadesDespues, @medidoEl)";
        internal const string SQL_LEER = @"
SELECT RTRIM(Empresa), RTRIM(TipoOrigen), NumeroOrigen, RTRIM(Producto), Descripcion, FechaPrimeraLectura, Esperado, Cogidas, DeMas, Faltas,
       RTRIM(Clase), RTRIM(MotivoDescarte), Usuarios, Personas, Dispositivos, RetrasoMaximoSegundos, RTRIM(SubioTarde), SegundosEntreLecturas,
       RTRIM(Despues), UnidadesDespues, MedidoEl
FROM dbo.CalidadLecturasDeMas WITH (NOLOCK)
WHERE Empresa = @empresa AND FechaPrimeraLectura >= @desde AND FechaPrimeraLectura < @hasta";

        private readonly string cadenaConexion;

        public RepositorioLecturasDeMasSql(string cadenaConexion)
        {
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static RepositorioLecturasDeMasSql DesdeConfiguracion() =>
            new RepositorioLecturasDeMasSql(LectorLecturasDeMasSql.CadenaConexion(NOMBRE_APLICACION));

        public bool TablaExiste()
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_EXISTE, conexion))
            {
                conexion.Open();
                return (bool)comando.ExecuteScalar();
            }
        }

        public void Guardar(string empresa, DateTime desde, DateTime hasta, IReadOnlyCollection<CasoLecturaDeMasDTO> casos)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                using (SqlTransaction tx = conexion.BeginTransaction())
                {
                    using (var borrar = new SqlCommand(SQL_BORRAR, conexion, tx))
                    {
                        borrar.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        borrar.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                        borrar.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                        _ = borrar.ExecuteNonQuery();
                    }
                    foreach (CasoLecturaDeMasDTO c in casos ?? new List<CasoLecturaDeMasDTO>())
                    {
                        using (var insertar = new SqlCommand(SQL_INSERTAR, conexion, tx))
                        {
                            Parametros(insertar, c);
                            _ = insertar.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }
            }
        }

        internal static void Parametros(SqlCommand comando, CasoLecturaDeMasDTO c)
        {
            SqlParameterCollection p = comando.Parameters;
            p.Add("@empresa", SqlDbType.Char, 3).Value = c.Empresa;
            p.Add("@tipo", SqlDbType.Char, 4).Value = c.TipoOrigen;
            p.Add("@numero", SqlDbType.Int).Value = c.NumeroOrigen;
            p.Add("@producto", SqlDbType.VarChar, 20).Value = Recortar(c.Producto, 20) ?? string.Empty;
            p.Add("@descripcion", SqlDbType.NVarChar, 100).Value = (object)Recortar(c.Descripcion, 100) ?? DBNull.Value;
            p.Add("@fecha", SqlDbType.DateTime).Value = c.FechaPrimeraLectura;
            p.Add("@esperado", SqlDbType.Int).Value = (object)c.Esperado ?? DBNull.Value;
            p.Add("@cogidas", SqlDbType.Int).Value = c.Cogidas;
            p.Add("@deMas", SqlDbType.Int).Value = c.DeMas;
            p.Add("@faltas", SqlDbType.Int).Value = c.Faltas;
            p.Add("@clase", SqlDbType.VarChar, 20).Value = c.Clase;
            p.Add("@motivo", SqlDbType.VarChar, 40).Value = (object)c.MotivoDescarte ?? DBNull.Value;
            p.Add("@usuarios", SqlDbType.NVarChar, 200).Value = (object)Recortar(c.Usuarios, 200) ?? DBNull.Value;
            p.Add("@personas", SqlDbType.Int).Value = c.Personas;
            p.Add("@dispositivos", SqlDbType.Int).Value = c.Dispositivos;
            p.Add("@retraso", SqlDbType.Int).Value = (object)c.RetrasoMaximoSegundos ?? DBNull.Value;
            p.Add("@subioTarde", SqlDbType.VarChar, 50).Value = (object)Recortar(c.SubioTarde, 50) ?? DBNull.Value;
            p.Add("@segundos", SqlDbType.Int).Value = (object)c.SegundosEntreLecturas ?? DBNull.Value;
            p.Add("@despues", SqlDbType.VarChar, 30).Value = (object)c.Despues ?? DBNull.Value;
            p.Add("@unidadesDespues", SqlDbType.Int).Value = (object)c.UnidadesDespues ?? DBNull.Value;
            p.Add("@medidoEl", SqlDbType.DateTime).Value = c.MedidoEl;
        }

        private static string Recortar(string texto, int largo) =>
            texto == null ? null : (texto.Length > largo ? texto.Substring(0, largo) : texto);

        public List<CasoLecturaDeMasDTO> Leer(string empresa, DateTime desde, DateTime hasta)
        {
            var casos = new List<CasoLecturaDeMasDTO>();
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_LEER, conexion))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        casos.Add(new CasoLecturaDeMasDTO
                        {
                            Empresa = Texto(r, 0),
                            TipoOrigen = Texto(r, 1),
                            NumeroOrigen = r.GetInt32(2),
                            Producto = Texto(r, 3),
                            Descripcion = Texto(r, 4),
                            FechaPrimeraLectura = r.GetDateTime(5),
                            Esperado = r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
                            Cogidas = r.GetInt32(7),
                            DeMas = r.GetInt32(8),
                            Faltas = r.GetInt32(9),
                            Clase = Texto(r, 10),
                            MotivoDescarte = Texto(r, 11),
                            Usuarios = Texto(r, 12),
                            Personas = r.GetInt32(13),
                            Dispositivos = r.GetInt32(14),
                            RetrasoMaximoSegundos = r.IsDBNull(15) ? (int?)null : r.GetInt32(15),
                            SubioTarde = Texto(r, 16),
                            SegundosEntreLecturas = r.IsDBNull(17) ? (int?)null : r.GetInt32(17),
                            Despues = Texto(r, 18),
                            UnidadesDespues = r.IsDBNull(19) ? (int?)null : r.GetInt32(19),
                            MedidoEl = r.GetDateTime(20)
                        });
                    }
                }
            }
            return casos;
        }

        private static string Texto(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i).ToString().Trim();
    }

    public interface IServicioLecturasDeMas
    {
        LecturasDeMasMedidasDTO Consultar(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>NestoAPI#914 (30/11/26): medir lo pasado (el job) y consultarlo (GET api/Calidad/Almacen/LecturasDeMas).</summary>
    public class ServicioLecturasDeMas : IServicioLecturasDeMas
    {
        public static readonly DateTime DESDE_POR_DEFECTO = new DateTime(2026, 10, 1);
        public const string MENSAJE_SIN_TABLA = "Todavía no existe dbo.CalidadLecturasDeMas: hay que lanzar " + RepositorioLecturasDeMasSql.SCRIPT + ".";

        private readonly Func<ILectorLecturasDeMas> lector;
        private readonly Func<IRepositorioLecturasDeMas> repositorio;
        private readonly Func<DateTime> ahora;

        public ServicioLecturasDeMas(Func<ILectorLecturasDeMas> lector = null, Func<IRepositorioLecturasDeMas> repositorio = null, Func<DateTime> ahora = null)
        {
            this.lector = lector ?? (() => LectorLecturasDeMasSql.DesdeConfiguracion());
            this.repositorio = repositorio ?? (() => RepositorioLecturasDeMasSql.DesdeConfiguracion());
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Lee, clasifica y guarda (si existe la tabla). Devuelve el resumen; sin la tabla, también la frase para ELMAH en el Aviso.</summary>
        public LecturasDeMasMedidasDTO Medir(string empresa, DateTime desde, DateTime hasta)
        {
            LecturaMedicionLecturasDeMas lectura = lector().Leer(empresa, desde, hasta) ?? new LecturaMedicionLecturasDeMas();
            DateTime medidoEl = ahora();
            List<CasoLecturaDeMasDTO> casos = ReglaMedicionLecturasDeMas.Clasificar(empresa, lectura, medidoEl);
            var resultado = new LecturasDeMasMedidasDTO
            {
                Empresa = empresa,
                Desde = desde,
                Hasta = hasta,
                MedidoEl = medidoEl,
                Resumen = ReglaMedicionLecturasDeMas.Resumir(casos),
                Casos = Ordenar(casos)
            };
            var avisos = new List<string>(lectura.Avisos ?? new List<string>());
            IRepositorioLecturasDeMas repo = repositorio();
            if (repo.TablaExiste())
            {
                repo.Guardar(empresa, desde, hasta, casos);
            }
            else
            {
                avisos.Add(MENSAJE_SIN_TABLA + " No se ha guardado nada.");
            }
            resultado.Aviso = avisos.Count == 0 ? null : string.Join(" ", avisos);
            return resultado;
        }

        public LecturasDeMasMedidasDTO Consultar(string empresa, DateTime desde, DateTime hasta)
        {
            var resultado = new LecturasDeMasMedidasDTO { Empresa = empresa, Desde = desde, Hasta = hasta };
            IRepositorioLecturasDeMas repo = repositorio();
            if (!repo.TablaExiste())
            {
                resultado.Aviso = MENSAJE_SIN_TABLA + " Hasta entonces la medición nocturna solo deja su resumen en ELMAH.";
                return resultado;
            }
            List<CasoLecturaDeMasDTO> casos = repo.Leer(empresa, desde, hasta);
            resultado.Casos = Ordenar(casos);
            resultado.Resumen = ReglaMedicionLecturasDeMas.Resumir(casos);
            resultado.MedidoEl = casos.Count == 0 ? (DateTime?)null : casos.Max(c => c.MedidoEl);
            if (casos.Count == 0)
            {
                resultado.Aviso = "No hay nada medido en ese periodo (o no ha pasado nada): lance POST api/Calidad/Almacen/LecturasDeMas/Medir.";
            }
            return resultado;
        }

        internal static List<CasoLecturaDeMasDTO> Ordenar(IEnumerable<CasoLecturaDeMasDTO> casos) =>
            casos.OrderBy(c => c.Clase == ClasesLecturaDeMas.CARRERA ? 0 : c.Clase == ClasesLecturaDeMas.UN_SOLO_DISPOSITIVO ? 1 : 2)
                .ThenByDescending(c => c.FechaPrimeraLectura).ThenBy(c => c.Producto, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public interface IProgramadorLecturasDeMas
    {
        string Encolar(string empresa, DateTime desde, DateTime hasta, string usuario);
        string Programar(DateTime cuandoMadrid, string empresa, DateTime desde, DateTime hasta, string usuario);
    }

    public class ProgramadorLecturasDeMasHangfire : IProgramadorLecturasDeMas
    {
        public string Encolar(string empresa, DateTime desde, DateTime hasta, string usuario) =>
            BackgroundJob.Enqueue(() => LecturasDeMasJobsService.Medir(empresa, desde, hasta, usuario));

        public string Programar(DateTime cuandoMadrid, string empresa, DateTime desde, DateTime hasta, string usuario)
        {
            DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(cuandoMadrid, DateTimeKind.Unspecified), Startup.ZonaHorariaPeninsular());
            return BackgroundJob.Schedule(() => LecturasDeMasJobsService.Medir(empresa, desde, hasta, usuario), new DateTimeOffset(utc, TimeSpan.Zero));
        }
    }

    /// <summary>
    /// NestoAPI#914 (Carlos 30/11/26): la medición de lo pasado, de noche y por Hangfire (cola «indicadores»). Nunca en horario (L-V 8-20 de
    /// Madrid): si la cola va con retraso y arranca en horario, se reprograma para las 22:00. Recurrente: los domingos a la 1:10 (antes de los
    /// entrenamientos del domingo a las 3:30 y 4:40), la última semana.
    /// </summary>
    public static class LecturasDeMasJobsService
    {
        public const string JOB_ID = "calidad-lecturas-de-mas";
        public const string CRON = "10 1 * * 0";
        public const string COLA = IndicadoresStock.IndicadoresStockJobsService.COLA;
        public const int HORA_NOCHE = 22;
        public const int DIAS_SEMANAL = 7;
        internal const string USUARIO_ELMAH = "Sistema (lecturas de más)";

        /// <summary>La próxima franja fuera de horario: de L a V antes de las 22:00, las 22:00 de hoy; si no, ya.</summary>
        public static DateTime ProximaFranja(DateTime madrid)
        {
            bool laborable = madrid.DayOfWeek != DayOfWeek.Saturday && madrid.DayOfWeek != DayOfWeek.Sunday;
            return laborable && madrid.Hour < HORA_NOCHE ? madrid.Date.AddHours(HORA_NOCHE) : madrid;
        }

        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void MedirSemanal()
        {
            DateTime hoy = Tablero.FuentesKpiSql.AhoraMadrid().Date;
            Medir(NestoAPI.Models.Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddDays(-DIAS_SEMANAL), hoy, null);
        }

        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void Medir(string empresa, DateTime desde, DateTime hasta, string usuario)
        {
            DateTime madrid = Tablero.FuentesKpiSql.AhoraMadrid();
            if (HorarioHistoricoCorreos.EnHorario(madrid))
            {
                _ = new ProgramadorLecturasDeMasHangfire().Programar(ProximaFranja(madrid), empresa, desde, hasta, usuario);
                return;
            }
            _ = Ejecutar(empresa, desde, hasta, usuario);
        }

        internal static LecturasDeMasMedidasDTO Ejecutar(string empresa, DateTime desde, DateTime hasta, string usuario,
            ServicioLecturasDeMas servicio = null, Action<Exception> registrar = null)
        {
            Action<Exception> log = registrar ?? (ex => ElmahHelper.Log(ex, USUARIO_ELMAH));
            string origen = string.IsNullOrWhiteSpace(usuario) ? "job semanal" : $"a mano ({usuario})";
            try
            {
                LecturasDeMasMedidasDTO r = (servicio ?? new ServicioLecturasDeMas()).Medir(empresa, desde, hasta);
                if (!string.IsNullOrWhiteSpace(r.Aviso))
                {
                    // Sin la tabla (u otro aviso) el resumen queda al menos en ELMAH
                    log(new Exception($"[Lecturas de más #914] {desde:dd/MM/yyyy}-{hasta:dd/MM/yyyy} ({origen}): " +
                        ReglaMedicionLecturasDeMas.Frase(r.Resumen) + " " + r.Aviso));
                }
                return r;
            }
            catch (Exception ex)
            {
                log(new Exception($"[Lecturas de más #914] La medición ({origen}, {desde:dd/MM/yyyy}-{hasta:dd/MM/yyyy}) ha fallado: {ex.Message}", ex));
                return null;
            }
        }
    }
}
