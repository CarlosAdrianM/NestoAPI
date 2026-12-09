using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados
{
    /// <summary>Una fila del resumen diario de envíos de productos (<c>dbo.ProductosPublicadosResumen</c>).</summary>
    public class FilaResumenEnviosProductos
    {
        public DateTime Fecha { get; set; }
        public string Source { get; set; }
        public string Motivo { get; set; }
        /// <summary>Mensajes que salieron al bus.</summary>
        public int Enviados { get; set; }
        /// <summary>Mensajes que NO salieron (idénticos con la huella encendida).</summary>
        public int Omitidos { get; set; }
    }

    /// <summary>
    /// Sincronización sin repetidos (Carlos 09/12/26): las tablas <c>dbo.ProductosPublicados</c> (la huella de lo último enviado de cada
    /// producto) y <c>dbo.ProductosPublicadosResumen</c> (el contador por día), fuera del EDMX: <c>Scripts/Sync_ProductosPublicados.sql</c>.
    /// Sin las tablas todo funciona como antes (<see cref="HayTablas"/> false: no se lee ni se escribe nada).
    /// </summary>
    public interface IRepositorioProductosPublicados
    {
        /// <summary>Si las tablas existen. Nunca lanza (false ante error).</summary>
        bool HayTablas();
        /// <summary>Las filas «(defecto)» de ParametrosUsuario de la huella (clave → valor).</summary>
        Dictionary<string, string> LeerParametros(string empresa);
        /// <summary>Lo guardado del producto, o null si no hay fila.</summary>
        Task<ProductoPublicadoRegistrado> Leer(string empresa, string producto);
        /// <summary>
        /// Apunta un mensaje que SÍ ha salido (solo tras publicar bien). <paramref name="cuentaComoEnvio"/> = la regla lo mandaba (en sombra,
        /// uno idéntico sale pero no cuenta para la red de seguridad). Quita la marca de forzar.
        /// </summary>
        Task Guardar(string empresa, string producto, string huella, DateTime ahora, bool cuentaComoEnvio, MotivoEnvioProducto motivo, string source);
        /// <summary>Marca los productos (los que tienen fila) para que su próxima publicación se mande sí o sí. Devuelve cuántos.</summary>
        Task<int> MarcarForzar(string empresa, IEnumerable<string> productos);
        /// <summary>Suma los contadores al resumen diario.</summary>
        Task SumarResumen(IEnumerable<FilaResumenEnviosProductos> filas);
        Task<List<FilaResumenEnviosProductos>> LeerResumen(DateTime desde, DateTime hasta);
    }

    public class RepositorioProductosPublicadosSql : IRepositorioProductosPublicados
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (productos publicados)";
        internal const int TIMEOUT_SEGUNDOS = 30;
        internal const int TAMANO_LOTE = 500;
        /// <summary>Sin las tablas se vuelve a mirar cada 5 minutos (con ellas, se recuerda hasta reciclar).</summary>
        internal static readonly TimeSpan REPETIR_SIN_TABLAS = TimeSpan.FromMinutes(5);

        internal const string SQL_TABLAS = @"SELECT CASE WHEN OBJECT_ID('dbo.ProductosPublicados', 'U') IS NOT NULL
 AND OBJECT_ID('dbo.ProductosPublicadosResumen', 'U') IS NOT NULL THEN 1 ELSE 0 END";

        internal const string SQL_PARAMETROS = @"SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor FROM ParametrosUsuario WITH (NOLOCK)
WHERE Empresa = @empresa AND Usuario = '(defecto)' AND Clave LIKE 'Tienda.HuellaProductos%'";

        internal const string SQL_LEER = @"SELECT Huella, FechaEnvio, ForzarEnvio FROM dbo.ProductosPublicados
WHERE Empresa = @empresa AND Producto = @producto";

        /// <summary>Upsert sin carrera (UPDLOCK + HOLDLOCK en la misma transacción): dos publicaciones del mismo producto a la vez no chocan.</summary>
        internal const string SQL_GUARDAR = @"SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.ProductosPublicados WITH (UPDLOCK, HOLDLOCK) SET
    FechaUltimoCambio = CASE WHEN Huella <> @huella THEN @ahora ELSE FechaUltimoCambio END,
    Huella = @huella,
    FechaEnvio = CASE WHEN @cuenta = 1 THEN @ahora ELSE FechaEnvio END,
    FechaUltimoMensaje = @ahora,
    Mensajes = Mensajes + 1,
    ForzarEnvio = 0,
    UltimoMotivo = @motivo,
    UltimoSource = @source
WHERE Empresa = @empresa AND Producto = @producto;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ProductosPublicados (Empresa, Producto, Huella, FechaEnvio, FechaUltimoCambio, FechaUltimoMensaje, Mensajes, ForzarEnvio, UltimoMotivo, UltimoSource)
    VALUES (@empresa, @producto, @huella, @ahora, @ahora, @ahora, 1, 0, @motivo, @source);
COMMIT;";

        internal const string SQL_SUMAR_RESUMEN = @"SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.ProductosPublicadosResumen WITH (UPDLOCK, HOLDLOCK) SET Enviados = Enviados + @enviados, Omitidos = Omitidos + @omitidos
WHERE Fecha = @fecha AND Source = @source AND Motivo = @motivo;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ProductosPublicadosResumen (Fecha, Source, Motivo, Enviados, Omitidos) VALUES (@fecha, @source, @motivo, @enviados, @omitidos);
COMMIT;";

        internal const string SQL_RESUMEN = @"SELECT Fecha, RTRIM(Source) AS Source, RTRIM(Motivo) AS Motivo, Enviados, Omitidos
FROM dbo.ProductosPublicadosResumen WITH (NOLOCK) WHERE Fecha >= @desde AND Fecha <= @hasta ORDER BY Fecha, Source, Motivo";

        private static readonly object cerrojo = new object();
        private static bool hayTablas;
        private static DateTime? comprobadoSinTablasUtc;

        private readonly string cadenaConexion;

        public RepositorioProductosPublicadosSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static RepositorioProductosPublicadosSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioProductosPublicadosSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        /// <summary>Para los tests de lo que construye el repositorio sin BD.</summary>
        internal static void OlvidarTablas()
        {
            lock (cerrojo)
            {
                hayTablas = false;
                comprobadoSinTablasUtc = null;
            }
        }

        public bool HayTablas()
        {
            lock (cerrojo)
            {
                if (hayTablas)
                {
                    return true;
                }
                if (comprobadoSinTablasUtc.HasValue && DateTime.UtcNow - comprobadoSinTablasUtc.Value < REPETIR_SIN_TABLAS)
                {
                    return false;
                }
            }
            bool existen;
            try
            {
                using (SqlConnection conexion = Abrir())
                using (SqlCommand comando = Comando(conexion, SQL_TABLAS))
                {
                    existen = Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
                }
            }
            catch
            {
                existen = false;
            }
            lock (cerrojo)
            {
                hayTablas = existen;
                comprobadoSinTablasUtc = existen ? (DateTime?)null : DateTime.UtcNow;
            }
            return existen;
        }

        public Dictionary<string, string> LeerParametros(string empresa)
        {
            Dictionary<string, string> valores = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_PARAMETROS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        valores[Convert.ToString(r["Clave"], CultureInfo.InvariantCulture)] = Convert.ToString(r["Valor"], CultureInfo.InvariantCulture);
                    }
                }
            }
            return valores;
        }

        public async Task<ProductoPublicadoRegistrado> Leer(string empresa, string producto)
        {
            using (SqlConnection conexion = await AbrirAsync().ConfigureAwait(false))
            using (SqlCommand comando = Comando(conexion, SQL_LEER))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@producto", SqlDbType.VarChar, 15).Value = producto;
                using (SqlDataReader r = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    if (!await r.ReadAsync().ConfigureAwait(false))
                    {
                        return null;
                    }
                    return new ProductoPublicadoRegistrado
                    {
                        Huella = r["Huella"] == DBNull.Value ? null : Convert.ToString(r["Huella"], CultureInfo.InvariantCulture).Trim(),
                        FechaEnvio = r["FechaEnvio"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["FechaEnvio"], CultureInfo.InvariantCulture),
                        ForzarEnvio = r["ForzarEnvio"] != DBNull.Value && Convert.ToBoolean(r["ForzarEnvio"], CultureInfo.InvariantCulture)
                    };
                }
            }
        }

        public async Task Guardar(string empresa, string producto, string huella, DateTime ahora, bool cuentaComoEnvio, MotivoEnvioProducto motivo, string source)
        {
            using (SqlConnection conexion = await AbrirAsync().ConfigureAwait(false))
            using (SqlCommand comando = Comando(conexion, SQL_GUARDAR))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@producto", SqlDbType.VarChar, 15).Value = producto;
                comando.Parameters.Add("@huella", SqlDbType.Char, HuellaMensajeSync.LONGITUD).Value = huella;
                comando.Parameters.Add("@ahora", SqlDbType.DateTime).Value = ahora;
                comando.Parameters.Add("@cuenta", SqlDbType.Bit).Value = cuentaComoEnvio;
                comando.Parameters.Add("@motivo", SqlDbType.VarChar, 20).Value = motivo.ToString();
                comando.Parameters.Add("@source", SqlDbType.VarChar, 50).Value = Recortar(source, 50);
                _ = await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        public async Task<int> MarcarForzar(string empresa, IEnumerable<string> productos)
        {
            List<string> lista = (productos ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int marcados = 0;
            if (lista.Count == 0)
            {
                return 0;
            }
            using (SqlConnection conexion = await AbrirAsync().ConfigureAwait(false))
            {
                for (int i = 0; i < lista.Count; i += TAMANO_LOTE)
                {
                    List<string> lote = lista.Skip(i).Take(TAMANO_LOTE).ToList();
                    using (SqlCommand comando = Comando(conexion, SqlMarcarForzar(lote.Count)))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        for (int n = 0; n < lote.Count; n++)
                        {
                            comando.Parameters.Add("@p" + n.ToString(CultureInfo.InvariantCulture), SqlDbType.VarChar, 15).Value = lote[n];
                        }
                        marcados += await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                }
            }
            return marcados;
        }

        internal static string SqlMarcarForzar(int cuantos)
            => "UPDATE dbo.ProductosPublicados SET ForzarEnvio = 1 WHERE Empresa = @empresa AND ForzarEnvio = 0 AND Producto IN ("
                + string.Join(", ", Enumerable.Range(0, cuantos).Select(n => "@p" + n.ToString(CultureInfo.InvariantCulture))) + ")";

        public async Task SumarResumen(IEnumerable<FilaResumenEnviosProductos> filas)
        {
            List<FilaResumenEnviosProductos> lista = (filas ?? Enumerable.Empty<FilaResumenEnviosProductos>()).Where(f => f != null).ToList();
            if (lista.Count == 0)
            {
                return;
            }
            using (SqlConnection conexion = await AbrirAsync().ConfigureAwait(false))
            {
                foreach (FilaResumenEnviosProductos f in lista)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_SUMAR_RESUMEN))
                    {
                        comando.Parameters.Add("@fecha", SqlDbType.Date).Value = f.Fecha.Date;
                        comando.Parameters.Add("@source", SqlDbType.VarChar, 50).Value = Recortar(f.Source, 50) ?? string.Empty;
                        comando.Parameters.Add("@motivo", SqlDbType.VarChar, 20).Value = Recortar(f.Motivo, 20) ?? string.Empty;
                        comando.Parameters.Add("@enviados", SqlDbType.Int).Value = f.Enviados;
                        comando.Parameters.Add("@omitidos", SqlDbType.Int).Value = f.Omitidos;
                        _ = await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                }
            }
        }

        public async Task<List<FilaResumenEnviosProductos>> LeerResumen(DateTime desde, DateTime hasta)
        {
            List<FilaResumenEnviosProductos> lista = new List<FilaResumenEnviosProductos>();
            using (SqlConnection conexion = await AbrirAsync().ConfigureAwait(false))
            using (SqlCommand comando = Comando(conexion, SQL_RESUMEN))
            {
                comando.Parameters.Add("@desde", SqlDbType.Date).Value = desde.Date;
                comando.Parameters.Add("@hasta", SqlDbType.Date).Value = hasta.Date;
                using (SqlDataReader r = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await r.ReadAsync().ConfigureAwait(false))
                    {
                        lista.Add(new FilaResumenEnviosProductos
                        {
                            Fecha = Convert.ToDateTime(r["Fecha"], CultureInfo.InvariantCulture),
                            Source = Convert.ToString(r["Source"], CultureInfo.InvariantCulture),
                            Motivo = Convert.ToString(r["Motivo"], CultureInfo.InvariantCulture),
                            Enviados = Convert.ToInt32(r["Enviados"], CultureInfo.InvariantCulture),
                            Omitidos = Convert.ToInt32(r["Omitidos"], CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return lista;
        }

        internal static string Recortar(string texto, int largo)
        {
            string limpio = texto?.Trim();
            return limpio != null && limpio.Length > largo ? limpio.Substring(0, largo) : limpio;
        }

        private SqlConnection Abrir()
        {
            SqlConnection conexion = new SqlConnection(cadenaConexion);
            conexion.Open();
            return conexion;
        }

        private async Task<SqlConnection> AbrirAsync()
        {
            SqlConnection conexion = new SqlConnection(cadenaConexion);
            await conexion.OpenAsync().ConfigureAwait(false);
            return conexion;
        }

        private static SqlCommand Comando(SqlConnection conexion, string sql) => new SqlCommand(sql, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS };
    }
}
