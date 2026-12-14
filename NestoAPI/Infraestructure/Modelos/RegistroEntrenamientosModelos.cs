using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Threading;

namespace NestoAPI.Infraestructure.Modelos
{
    /// <summary>
    /// Carlos, 14/12/26: la clave estable de cada modelo (columna Modelo de dbo.ModelosEntrenamientos y dbo.ModelosNotaSemanal) y su
    /// nombre para personas. Los siete del boletín de los lunes.
    /// </summary>
    public static class ClavesModelos
    {
        public const string LLAMADAS = "llamadas";
        public const string LLAMADAS_SUBGRUPO = "llamadas-subgrupo";
        public const string SUGERENCIAS = "sugerencias-productos";
        public const string ACEPTACION = "aceptacion-sugerencias";
        public const string IMPAGADOS = "impagados-remesas";
        public const string PLAZOS = "plazos-proveedores";
        public const string TIEMPOS_PARADA = "tiempos-parada";

        /// <summary>En el orden del boletín.</summary>
        public static readonly string[] Todos = { LLAMADAS, LLAMADAS_SUBGRUPO, SUGERENCIAS, ACEPTACION, IMPAGADOS, PLAZOS, TIEMPOS_PARADA };

        public static string Nombre(string clave)
        {
            switch (clave)
            {
                case LLAMADAS: return "Llamadas sugeridas";
                case LLAMADAS_SUBGRUPO: return "Llamadas sugeridas por subgrupo";
                case SUGERENCIAS: return "Sugerencias de productos";
                case ACEPTACION: return "Aceptación de sugerencias";
                case IMPAGADOS: return "Impagados de remesas";
                case PLAZOS: return "Plazos de proveedores";
                case TIEMPOS_PARADA: return "Tiempos de parada del reparto";
                default: return clave;
            }
        }
    }

    /// <summary>Los valores de dbo.ModelosEntrenamientos.Resultado (sin CHECK en la tabla: puede haber otros en el futuro).</summary>
    public static class ResultadosEntrenamiento
    {
        public const string PROMOVIDO = "Promovido";
        public const string NO_PROMOVIDO = "NoPromovido";
        public const string SIN_EXAMEN = "SinExamen";
        public const string DATOS_INSUFICIENTES = "DatosInsuficientes";
        public const string ERROR = "Error";
    }

    /// <summary>Una fila de dbo.ModelosEntrenamientos (Scripts/ModelosEntrenamientos.sql).</summary>
    public class FilaEntrenamientoModelo
    {
        public int Id { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Clave estable (<see cref="ClavesModelos"/>).</summary>
        public string Modelo { get; set; }
        /// <summary>«job semanal», «a mano (usuario)»...</summary>
        public string Origen { get; set; }
        /// <summary><see cref="ResultadosEntrenamiento"/>.</summary>
        public string Resultado { get; set; }
        public string Motivo { get; set; }
        /// <summary>El modelo de esta fila es el que quedó en uso (una fila a la vez por Modelo).</summary>
        public bool ModeloActivo { get; set; }
        /// <summary>Primer día que el modelo activo no vio.</summary>
        public DateTime? CorteActivo { get; set; }
        /// <summary>Primer día del examen (el que ninguno de los dos vio).</summary>
        public DateTime? CorteExamen { get; set; }
        public int? EjemplosEntrenamiento { get; set; }
        public int? EjemplosExamen { get; set; }
        public int? PositivosExamen { get; set; }
        /// <summary>«AUC», «P@3»...</summary>
        public string MetricaPrincipal { get; set; }
        public double? ValorActivo { get; set; }
        public double? ValorCandidato { get; set; }
        public string MetricaSecundaria { get; set; }
        public double? ValorActivo2 { get; set; }
        public double? ValorCandidato2 { get; set; }
        /// <summary>La de la regla o la base, si la hay (métrica principal).</summary>
        public double? ValorReferencia { get; set; }
        public string Version { get; set; }
        public int? Segundos { get; set; }
        /// <summary>JSON con el resto.</summary>
        public string Detalle { get; set; }
    }

    /// <summary>Lo que hace falta de la tabla (sustituible en los tests).</summary>
    public interface IAlmacenEntrenamientosModelos
    {
        bool TablaExiste();
        /// <summary>Inserta; si <see cref="FilaEntrenamientoModelo.ModeloActivo"/>, deja las demás filas del mismo Modelo a 0 en la misma transacción.</summary>
        void Insertar(FilaEntrenamientoModelo fila);
        /// <summary>De cada Modelo, la última fila y la última con ModeloActivo = 1 (una consulta). Vacía sin la tabla.</summary>
        List<FilaEntrenamientoModelo> LeerUltimas();
    }

    /// <summary>Apunta un entrenamiento. NUNCA lanza: lo llaman los jobs de entrenamiento después de decidir.</summary>
    public interface IRegistroEntrenamientosModelos
    {
        /// <summary>True si se ha apuntado.</summary>
        bool Apuntar(FilaEntrenamientoModelo fila);
    }

    /// <summary>
    /// Carlos, 14/12/26: el registro ÚNICO de entrenamientos de los modelos que no tenían tabla (llamadas, llamadas por subgrupo, sugerencias
    /// de productos y aceptación de sugerencias). Sin la tabla (Scripts/ModelosEntrenamientos.sql sin lanzar) avisa UNA vez en ELMAH y sigue;
    /// cualquier otro fallo, a ELMAH y sigue: el entrenamiento ya está hecho y el aviso de la campana sale igual.
    /// </summary>
    public class RegistroEntrenamientosModelos : IRegistroEntrenamientosModelos
    {
        public const string SCRIPT = "Scripts/ModelosEntrenamientos.sql";
        public const string MENSAJE_SIN_TABLA = "Todavía no existe dbo.ModelosEntrenamientos: hay que lanzar " + SCRIPT + ".";
        internal const string USUARIO_ELMAH = "Sistema (registro de modelos)";

        private static int sinTablaAvisado;

        private readonly Func<IAlmacenEntrenamientosModelos> almacen;
        private readonly Action<Exception> registrar;

        public RegistroEntrenamientosModelos(Func<IAlmacenEntrenamientosModelos> almacen, Action<Exception> registrar = null)
        {
            this.almacen = almacen ?? throw new ArgumentNullException(nameof(almacen));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, USUARIO_ELMAH));
        }

        public static RegistroEntrenamientosModelos Produccion() => new RegistroEntrenamientosModelos(() => AlmacenEntrenamientosModelosSql.DesdeConfiguracion());

        public bool Apuntar(FilaEntrenamientoModelo fila)
        {
            if (fila == null)
            {
                return false;
            }
            try
            {
                IAlmacenEntrenamientosModelos tabla = almacen();
                if (!tabla.TablaExiste())
                {
                    if (Interlocked.Exchange(ref sinTablaAvisado, 1) == 0)
                    {
                        Registrar(new Exception($"[Registro de modelos] {MENSAJE_SIN_TABLA} No se apunta el entrenamiento de «{fila.Modelo}» (se avisa una vez)."));
                    }
                    return false;
                }
                _ = Interlocked.Exchange(ref sinTablaAvisado, 0);
                tabla.Insertar(fila);
                return true;
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Registro de modelos] No se ha podido apuntar el entrenamiento de «{fila.Modelo}» ({fila.Resultado}): {ex.Message}", ex));
                return false;
            }
        }

        private void Registrar(Exception ex)
        {
            try
            {
                registrar(ex);
            }
            catch (Exception)
            {
                // Ni ELMAH puede romper un entrenamiento ya hecho.
            }
        }

        /// <summary>Para los tests.</summary>
        internal static void ReiniciarAvisos() => Interlocked.Exchange(ref sinTablaAvisado, 0);
    }

    /// <summary><see cref="IAlmacenEntrenamientosModelos"/> con ADO.NET (la tabla va fuera del EDMX).</summary>
    public class AlmacenEntrenamientosModelosSql : IAlmacenEntrenamientosModelos
    {
        internal const string NOMBRE_APLICACION = "NestoAPI-RegistroModelos";
        private const int TIMEOUT = 30;

        internal const string SQL_EXISTE = "SELECT CASE WHEN OBJECT_ID('dbo.ModelosEntrenamientos', 'U') IS NULL THEN 0 ELSE 1 END";

        internal const string SQL_INSERTAR = @"
IF @activo = 1
    UPDATE dbo.ModelosEntrenamientos SET ModeloActivo = 0 WHERE Modelo = @modelo AND ModeloActivo = 1;
INSERT INTO dbo.ModelosEntrenamientos (Fecha, Modelo, Origen, Resultado, Motivo, ModeloActivo, CorteActivo, CorteExamen, EjemplosEntrenamiento,
    EjemplosExamen, PositivosExamen, MetricaPrincipal, ValorActivo, ValorCandidato, MetricaSecundaria, ValorActivo2, ValorCandidato2,
    ValorReferencia, Version, Segundos, Detalle)
VALUES (@fecha, @modelo, @origen, @resultado, @motivo, @activo, @corteActivo, @corteExamen, @ejemplos, @ejemplosExamen, @positivosExamen,
    @metrica, @valorActivo, @valorCandidato, @metrica2, @valorActivo2, @valorCandidato2, @referencia, @version, @segundos, @detalle);";

        internal const string SQL_COLUMNAS = @"Id, Fecha, RTRIM(Modelo), Origen, Resultado, Motivo, ModeloActivo, CAST(CorteActivo AS datetime), CAST(CorteExamen AS datetime),
    EjemplosEntrenamiento, EjemplosExamen, PositivosExamen, MetricaPrincipal, ValorActivo, ValorCandidato, MetricaSecundaria, ValorActivo2,
    ValorCandidato2, ValorReferencia, Version, Segundos, Detalle";

        /// <summary>De cada Modelo, la última fila y la última activa (pueden ser la misma).</summary>
        internal const string SQL_ULTIMAS = @"
SELECT " + SQL_COLUMNAS + @"
FROM (SELECT e.*,
             ROW_NUMBER() OVER (PARTITION BY e.Modelo ORDER BY e.Id DESC) AS Ultima,
             ROW_NUMBER() OVER (PARTITION BY e.Modelo, e.ModeloActivo ORDER BY e.Id DESC) AS UltimaSegunActivo
      FROM dbo.ModelosEntrenamientos e WITH (NOLOCK)) t
WHERE t.Ultima = 1 OR (t.ModeloActivo = 1 AND t.UltimaSegunActivo = 1)
ORDER BY t.Modelo, t.Id DESC";

        private readonly string cadenaConexion;

        public AlmacenEntrenamientosModelosSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static AlmacenEntrenamientosModelosSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new AlmacenEntrenamientosModelosSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public bool TablaExiste()
        {
            using (SqlConnection conexion = Abrir())
            using (var comando = new SqlCommand(SQL_EXISTE, conexion) { CommandTimeout = TIMEOUT })
            {
                return Convert.ToInt32(comando.ExecuteScalar()) == 1;
            }
        }

        public void Insertar(FilaEntrenamientoModelo f)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            using (var c = new SqlCommand(SQL_INSERTAR, conexion, transaccion) { CommandTimeout = TIMEOUT })
            {
                c.Parameters.Add("@fecha", SqlDbType.DateTime).Value = f.Fecha;
                c.Parameters.Add("@modelo", SqlDbType.VarChar, 40).Value = Recortar(f.Modelo, 40) ?? string.Empty;
                c.Parameters.Add("@origen", SqlDbType.NVarChar, 100).Value = (object)Recortar(f.Origen, 100) ?? DBNull.Value;
                c.Parameters.Add("@resultado", SqlDbType.VarChar, 30).Value = Recortar(f.Resultado, 30) ?? string.Empty;
                c.Parameters.Add("@motivo", SqlDbType.NVarChar, 1000).Value = (object)Recortar(f.Motivo, 1000) ?? DBNull.Value;
                c.Parameters.Add("@activo", SqlDbType.Bit).Value = f.ModeloActivo;
                c.Parameters.Add("@corteActivo", SqlDbType.Date).Value = (object)f.CorteActivo?.Date ?? DBNull.Value;
                c.Parameters.Add("@corteExamen", SqlDbType.Date).Value = (object)f.CorteExamen?.Date ?? DBNull.Value;
                c.Parameters.Add("@ejemplos", SqlDbType.Int).Value = (object)f.EjemplosEntrenamiento ?? DBNull.Value;
                c.Parameters.Add("@ejemplosExamen", SqlDbType.Int).Value = (object)f.EjemplosExamen ?? DBNull.Value;
                c.Parameters.Add("@positivosExamen", SqlDbType.Int).Value = (object)f.PositivosExamen ?? DBNull.Value;
                c.Parameters.Add("@metrica", SqlDbType.VarChar, 30).Value = (object)Recortar(f.MetricaPrincipal, 30) ?? DBNull.Value;
                Doble(c, "@valorActivo", f.ValorActivo);
                Doble(c, "@valorCandidato", f.ValorCandidato);
                c.Parameters.Add("@metrica2", SqlDbType.VarChar, 30).Value = (object)Recortar(f.MetricaSecundaria, 30) ?? DBNull.Value;
                Doble(c, "@valorActivo2", f.ValorActivo2);
                Doble(c, "@valorCandidato2", f.ValorCandidato2);
                Doble(c, "@referencia", f.ValorReferencia);
                c.Parameters.Add("@version", SqlDbType.VarChar, 40).Value = (object)Recortar(f.Version, 40) ?? DBNull.Value;
                c.Parameters.Add("@segundos", SqlDbType.Int).Value = (object)f.Segundos ?? DBNull.Value;
                c.Parameters.Add("@detalle", SqlDbType.NVarChar, -1).Value = (object)f.Detalle ?? DBNull.Value;
                _ = c.ExecuteNonQuery();
                transaccion.Commit();
            }
        }

        public List<FilaEntrenamientoModelo> LeerUltimas()
        {
            var filas = new List<FilaEntrenamientoModelo>();
            if (!TablaExiste())
            {
                return filas;
            }
            using (SqlConnection conexion = Abrir())
            using (var c = new SqlCommand(SQL_ULTIMAS, conexion) { CommandTimeout = TIMEOUT })
            using (SqlDataReader l = c.ExecuteReader())
            {
                while (l.Read())
                {
                    filas.Add(new FilaEntrenamientoModelo
                    {
                        Id = l.GetInt32(0),
                        Fecha = l.GetDateTime(1),
                        Modelo = Cadena(l, 2),
                        Origen = Cadena(l, 3),
                        Resultado = Cadena(l, 4),
                        Motivo = Cadena(l, 5),
                        ModeloActivo = l.GetBoolean(6),
                        CorteActivo = l.IsDBNull(7) ? (DateTime?)null : l.GetDateTime(7),
                        CorteExamen = l.IsDBNull(8) ? (DateTime?)null : l.GetDateTime(8),
                        EjemplosEntrenamiento = l.IsDBNull(9) ? (int?)null : l.GetInt32(9),
                        EjemplosExamen = l.IsDBNull(10) ? (int?)null : l.GetInt32(10),
                        PositivosExamen = l.IsDBNull(11) ? (int?)null : l.GetInt32(11),
                        MetricaPrincipal = Cadena(l, 12),
                        ValorActivo = DobleDe(l, 13),
                        ValorCandidato = DobleDe(l, 14),
                        MetricaSecundaria = Cadena(l, 15),
                        ValorActivo2 = DobleDe(l, 16),
                        ValorCandidato2 = DobleDe(l, 17),
                        ValorReferencia = DobleDe(l, 18),
                        Version = Cadena(l, 19),
                        Segundos = l.IsDBNull(20) ? (int?)null : l.GetInt32(20),
                        Detalle = Cadena(l, 21)
                    });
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

        private static void Doble(SqlCommand comando, string nombre, double? valor)
            => comando.Parameters.Add(nombre, SqlDbType.Float).Value = valor.HasValue && !double.IsNaN(valor.Value) && !double.IsInfinity(valor.Value) ? (object)valor.Value : DBNull.Value;

        private static string Cadena(SqlDataReader l, int i) => l.IsDBNull(i) ? null : Convert.ToString(l.GetValue(i))?.Trim();

        private static double? DobleDe(SqlDataReader l, int i) => l.IsDBNull(i) ? (double?)null : Convert.ToDouble(l.GetValue(i));

        private static string Recortar(string valor, int longitud)
        {
            string limpio = valor?.Trim();
            return limpio == null || limpio.Length <= longitud ? limpio : limpio.Substring(0, longitud);
        }
    }
}
