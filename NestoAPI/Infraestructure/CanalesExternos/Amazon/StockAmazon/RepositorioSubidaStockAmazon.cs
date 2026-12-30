using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>Una fila de dbo.AmazonStockSubidas.</summary>
    public class RastroSubidaStockAmazon
    {
        public int Id { get; set; }
        /// <summary>La misma en todas las filas de una pasada («20270105-064512345»).</summary>
        public string Pasada { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        /// <summary>Ensayo o Real.</summary>
        public string Modo { get; set; }
        public string Sku { get; set; }
        public string Producto { get; set; }
        public int? CantidadAntes { get; set; }
        public int? CantidadSubida { get; set; }
        public string Resultado { get; set; }
        public string Motivo { get; set; }
        public string Respuesta { get; set; }
        public string SubmissionId { get; set; }
        /// <summary>Aplicada, NoAplicada o SinComparar; null = sin comprobar todavía.</summary>
        public string Verificacion { get; set; }
        /// <summary>Solo si se subió para reactivar un listado y no ha servido.</summary>
        public string MotivoVerificacion { get; set; }
        public DateTime? FechaVerificacion { get; set; }
        /// <summary>El listado estaba inactivo a 0 y se sube para reactivarlo.</summary>
        public bool Reactiva { get; set; }
    }

    /// <summary>El rastro de la subida (fuera del EDMX, Scripts/Issue917_AmazonStockSubidas.sql). En interfaz para los tests.</summary>
    public interface IRepositorioSubidaStockAmazon
    {
        bool TablaExiste();
        /// <summary>Apunta la fila y devuelve su Id.</summary>
        int Apuntar(RastroSubidaStockAmazon fila);
        /// <summary>Lo que ha contestado Amazon a una fila ya apuntada.</summary>
        void Completar(int id, string resultado, string motivo, string respuesta, string submissionId);
        /// <summary>Las subidas de verdad que Amazon aceptó desde esa fecha y no se han comprobado.</summary>
        List<SubidaPorVerificarStockAmazon> LeerPorVerificar(DateTime desde);
        void Verificar(int id, string verificacion, string motivo, DateTime fecha);
        /// <summary>Las filas de las últimas pasadas, la más reciente primero.</summary>
        List<RastroSubidaStockAmazon> LeerUltimasPasadas(int pasadas);
    }

    public class RepositorioSubidaStockAmazonSql : IRepositorioSubidaStockAmazon
    {
        public const string TABLA = "AmazonStockSubidas";
        internal const int TIMEOUT_SEGUNDOS = 30;
        internal const int LARGO_MOTIVO = 500;
        internal const int LARGO_RESPUESTA = 2000;

        internal const string SQL_EXISTE = "SELECT CASE WHEN OBJECT_ID(N'dbo." + TABLA + "', N'U') IS NULL THEN 0 ELSE 1 END";

        internal const string SQL_APUNTAR = @"
INSERT INTO dbo." + TABLA + @" (Pasada, Fecha, Usuario, Modo, Sku, Producto, CantidadAntes, CantidadSubida, Resultado, Motivo, Respuesta, SubmissionId, Reactiva)
VALUES (@Pasada, @Fecha, @Usuario, @Modo, @Sku, @Producto, @CantidadAntes, @CantidadSubida, @Resultado, @Motivo, @Respuesta, @SubmissionId, @Reactiva);
SELECT CAST(SCOPE_IDENTITY() AS int);";

        internal const string SQL_COMPLETAR = "UPDATE dbo." + TABLA
            + " SET Resultado = @Resultado, Motivo = @Motivo, Respuesta = @Respuesta, SubmissionId = @SubmissionId WHERE Id = @Id";

        internal const string SQL_POR_VERIFICAR = "SELECT Id, Sku, Producto, Fecha, CantidadSubida, Reactiva FROM dbo." + TABLA + " WITH (NOLOCK)"
            + " WHERE Fecha >= @Desde AND Modo = 'Real' AND Resultado = 'Aceptada' AND Verificacion IS NULL AND CantidadSubida IS NOT NULL ORDER BY Id";

        internal const string SQL_VERIFICAR = "UPDATE dbo." + TABLA + " SET Verificacion = @Verificacion, MotivoVerificacion = @MotivoVerificacion, FechaVerificacion = @Fecha WHERE Id = @Id";

        internal const string SQL_ULTIMAS = @"
SELECT s.Id, s.Pasada, s.Fecha, s.Usuario, s.Modo, s.Sku, s.Producto, s.CantidadAntes, s.CantidadSubida, s.Resultado, s.Motivo, s.Respuesta, s.SubmissionId,
    s.Verificacion, s.FechaVerificacion, s.MotivoVerificacion, s.Reactiva
FROM dbo." + TABLA + @" s WITH (NOLOCK)
WHERE s.Pasada IN (SELECT TOP (@Pasadas) u.Pasada FROM dbo." + TABLA + @" u WITH (NOLOCK) GROUP BY u.Pasada ORDER BY MAX(u.Id) DESC)
ORDER BY s.Pasada DESC, s.Id";

        private readonly string cadenaConexion;

        public RepositorioSubidaStockAmazonSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioSubidaStockAmazonSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioSubidaStockAmazonSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = "NestoAPI (subida de stock a Amazon #917)"
            }.ConnectionString);
        }

        public bool TablaExiste() => (int)Ejecutar(SQL_EXISTE, c => c.ExecuteScalar()) == 1;

        public int Apuntar(RastroSubidaStockAmazon f) => (int)Ejecutar(SQL_APUNTAR, c =>
        {
            Texto(c, "@Pasada", f.Pasada, 20);
            c.Parameters.Add("@Fecha", SqlDbType.DateTime).Value = f.Fecha;
            Texto(c, "@Usuario", f.Usuario, 50);
            Texto(c, "@Modo", f.Modo, 10);
            Texto(c, "@Sku", f.Sku, 100);
            Texto(c, "@Producto", f.Producto, 200);
            c.Parameters.Add("@CantidadAntes", SqlDbType.Int).Value = (object)f.CantidadAntes ?? DBNull.Value;
            c.Parameters.Add("@CantidadSubida", SqlDbType.Int).Value = (object)f.CantidadSubida ?? DBNull.Value;
            c.Parameters.Add("@Reactiva", SqlDbType.Bit).Value = f.Reactiva;
            Respuesta(c, f.Resultado, f.Motivo, f.Respuesta, f.SubmissionId);
            return c.ExecuteScalar();
        });

        public void Completar(int id, string resultado, string motivo, string respuesta, string submissionId) => Ejecutar(SQL_COMPLETAR, c =>
        {
            c.Parameters.Add("@Id", SqlDbType.Int).Value = id;
            Respuesta(c, resultado, motivo, respuesta, submissionId);
            return c.ExecuteNonQuery();
        });

        public List<SubidaPorVerificarStockAmazon> LeerPorVerificar(DateTime desde) => (List<SubidaPorVerificarStockAmazon>)Ejecutar(SQL_POR_VERIFICAR, c =>
        {
            c.Parameters.Add("@Desde", SqlDbType.DateTime).Value = desde;
            var filas = new List<SubidaPorVerificarStockAmazon>();
            using (SqlDataReader l = c.ExecuteReader())
            {
                while (l.Read())
                {
                    filas.Add(new SubidaPorVerificarStockAmazon
                    {
                        Id = l.GetInt32(0),
                        Sku = l.GetString(1),
                        Producto = Cadena(l, 2),
                        Fecha = l.GetDateTime(3),
                        CantidadSubida = l.GetInt32(4),
                        Reactiva = l.GetBoolean(5)
                    });
                }
            }
            return filas;
        });

        public void Verificar(int id, string verificacion, string motivo, DateTime fecha) => Ejecutar(SQL_VERIFICAR, c =>
        {
            c.Parameters.Add("@Id", SqlDbType.Int).Value = id;
            Texto(c, "@Verificacion", verificacion, 12);
            Texto(c, "@MotivoVerificacion", motivo, LARGO_MOTIVO);
            c.Parameters.Add("@Fecha", SqlDbType.DateTime).Value = fecha;
            return c.ExecuteNonQuery();
        });

        public List<RastroSubidaStockAmazon> LeerUltimasPasadas(int pasadas) => (List<RastroSubidaStockAmazon>)Ejecutar(SQL_ULTIMAS, c =>
        {
            c.Parameters.Add("@Pasadas", SqlDbType.Int).Value = pasadas;
            var filas = new List<RastroSubidaStockAmazon>();
            using (SqlDataReader l = c.ExecuteReader())
            {
                while (l.Read())
                {
                    filas.Add(new RastroSubidaStockAmazon
                    {
                        Id = l.GetInt32(0),
                        Pasada = l.GetString(1),
                        Fecha = l.GetDateTime(2),
                        Usuario = Cadena(l, 3),
                        Modo = l.GetString(4),
                        Sku = l.GetString(5),
                        Producto = Cadena(l, 6),
                        CantidadAntes = l.IsDBNull(7) ? (int?)null : l.GetInt32(7),
                        CantidadSubida = l.IsDBNull(8) ? (int?)null : l.GetInt32(8),
                        Resultado = l.GetString(9),
                        Motivo = Cadena(l, 10),
                        Respuesta = Cadena(l, 11),
                        SubmissionId = Cadena(l, 12),
                        Verificacion = Cadena(l, 13),
                        FechaVerificacion = l.IsDBNull(14) ? (DateTime?)null : l.GetDateTime(14),
                        MotivoVerificacion = Cadena(l, 15),
                        Reactiva = l.GetBoolean(16)
                    });
                }
            }
            return filas;
        });

        internal static string Recortar(string texto, int largo) => texto != null && texto.Length > largo ? texto.Substring(0, largo) : texto;

        private static string Cadena(SqlDataReader lector, int columna) => lector.IsDBNull(columna) ? null : lector.GetString(columna);

        private static void Respuesta(SqlCommand c, string resultado, string motivo, string respuesta, string submissionId)
        {
            Texto(c, "@Resultado", resultado, 12);
            Texto(c, "@Motivo", motivo, LARGO_MOTIVO);
            Texto(c, "@Respuesta", respuesta, LARGO_RESPUESTA);
            Texto(c, "@SubmissionId", submissionId, 100);
        }

        private static void Texto(SqlCommand c, string nombre, string valor, int largo)
            => c.Parameters.Add(nombre, SqlDbType.NVarChar, largo).Value = (object)Recortar(valor, largo) ?? DBNull.Value;

        private object Ejecutar(string sql, Func<SqlCommand, object> hacer)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(sql, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                conexion.Open();
                return hacer(comando);
            }
        }
    }
}
