using Hangfire;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Incidencia 1750: la tabla de la sombra de la adjudicación por antigüedad (fuera del EDMX, Scripts/Incidencia1750_FechasEntregaAdjudicacionSombra.sql).</summary>
    public interface IRepositorioSombraAdjudicacion
    {
        bool TablaDisponible();
        /// <summary>Apunta la fila si no está ya la misma (empresa, pedido, día y huella). Devuelve si es nueva.</summary>
        Task<bool> ApuntarAsync(FilaSombraAdjudicacionDTO fila);
        Task<List<FilaSombraAdjudicacionDTO>> ListarAsync(DateTime desde, DateTime hasta, int? pedido);
    }

    public class RepositorioSombraAdjudicacion : IRepositorioSombraAdjudicacion
    {
        public const string TABLA = "FechasEntregaAdjudicacionSombra";
        internal const string COLUMNAS = "Id, Fecha, RTRIM(Empresa) AS Empresa, Pedido, Modo, QuienEspera, FechaAntes, FechaNueva, CambiaFecha, Productos, " +
            "Diferencias, RepartoAntes, RepartoNuevo, MotivoAntes, MotivoNuevo, Huella, FechaCalculo";

        internal const string SQL_INSERTAR = "INSERT INTO dbo." + TABLA + @" (Fecha, Empresa, Pedido, Modo, QuienEspera, FechaAntes, FechaNueva, CambiaFecha,
  Productos, Diferencias, RepartoAntes, RepartoNuevo, MotivoAntes, MotivoNuevo, Huella, FechaCalculo)
SELECT @Fecha, @Empresa, @Pedido, @Modo, @QuienEspera, @FechaAntes, @FechaNueva, @CambiaFecha, @Productos, @Diferencias, @RepartoAntes, @RepartoNuevo,
  @MotivoAntes, @MotivoNuevo, @Huella, @FechaCalculo
WHERE NOT EXISTS (SELECT 1 FROM dbo." + TABLA + " WHERE Empresa = @Empresa AND Pedido = @Pedido AND Fecha = @Fecha AND Huella = @Huella)";

        internal const string SQL_LISTAR = "SELECT TOP 2000 " + COLUMNAS + " FROM dbo." + TABLA + @" WITH (NOLOCK)
WHERE Fecha >= @desde AND Fecha <= @hasta AND (@pedido IS NULL OR Pedido = @pedido)
ORDER BY Fecha DESC, Id DESC";

        private readonly Func<NVEntities> crearContexto;

        public RepositorioSombraAdjudicacion(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public bool TablaDisponible()
        {
            try
            {
                using (NVEntities db = crearContexto())
                {
                    return ColumnasOpcionales.ExisteTabla(db, TABLA);
                }
            }
            catch
            {
                return false;
            }
        }

        public async Task<bool> ApuntarAsync(FilaSombraAdjudicacionDTO f)
        {
            if (f == null)
            {
                return false;
            }
            using (NVEntities db = crearContexto())
            {
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_INSERTAR,
                    new SqlParameter("@Fecha", SqlDbType.Date) { Value = f.Fecha.Date },
                    new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = Corta(f.Empresa, 3) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO },
                    new SqlParameter("@Pedido", SqlDbType.Int) { Value = f.Pedido },
                    P("@Modo", Corta(f.Modo, 20)), P("@QuienEspera", Corta(f.QuienEspera, 255)),
                    new SqlParameter("@FechaAntes", SqlDbType.Date) { Value = (object)f.FechaAntes?.Date ?? DBNull.Value },
                    new SqlParameter("@FechaNueva", SqlDbType.Date) { Value = (object)f.FechaNueva?.Date ?? DBNull.Value },
                    new SqlParameter("@CambiaFecha", SqlDbType.Bit) { Value = f.CambiaFecha },
                    P("@Productos", Corta(f.Productos, 500)), P("@Diferencias", f.Diferencias), P("@RepartoAntes", f.RepartoAntes),
                    P("@RepartoNuevo", f.RepartoNuevo), P("@MotivoAntes", Corta(f.MotivoAntes, 1000)), P("@MotivoNuevo", Corta(f.MotivoNuevo, 1000)),
                    new SqlParameter("@Huella", SqlDbType.Char, 64) { Value = f.Huella ?? string.Empty },
                    new SqlParameter("@FechaCalculo", SqlDbType.DateTime) { Value = f.FechaCalculo == default ? DateTime.Now : f.FechaCalculo })
                    .ConfigureAwait(false);
                return filas > 0;
            }
        }

        public async Task<List<FilaSombraAdjudicacionDTO>> ListarAsync(DateTime desde, DateTime hasta, int? pedido)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<FilaSombraAdjudicacionDTO>(SQL_LISTAR,
                    new SqlParameter("@desde", SqlDbType.Date) { Value = desde.Date },
                    new SqlParameter("@hasta", SqlDbType.Date) { Value = hasta.Date },
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = (object)pedido ?? DBNull.Value }).ToListAsync().ConfigureAwait(false);
            }
        }

        private static SqlParameter P(string nombre, string valor) => new SqlParameter(nombre, SqlDbType.NVarChar) { Value = (object)valor ?? DBNull.Value };

        private static string Corta(string texto, int largo)
        {
            string t = texto?.Trim();
            return t == null || t.Length <= largo ? t : t.Substring(0, largo);
        }
    }

    /// <summary>
    /// Incidencia 1750: apuntar en la sombra SIEMPRE por Hangfire, nunca en la petición ni en la pasada de la promesa en riesgo. Sin la tabla, no
    /// hace nada (y lo dice en ELMAH como mucho una vez al día).
    /// </summary>
    public static class SombraAdjudicacionJobs
    {
        internal static Func<IRepositorioSombraAdjudicacion> CrearRepositorio { get; set; } = () => new RepositorioSombraAdjudicacion();
        private static readonly object cerrojo = new object();
        private static DateTime ultimoAvisoSinTabla = DateTime.MinValue;

        /// <summary>Encola la fila (nunca lanza: si Hangfire falla, ELMAH y nada más).</summary>
        public static void Encolar(FilaSombraAdjudicacionDTO fila)
        {
            try
            {
                if (fila != null)
                {
                    _ = BackgroundJob.Enqueue(() => Apuntar(fila));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Adjudicación por antigüedad en sombra] No se ha podido encolar la diferencia: " + ex.Message, ex));
            }
        }

        [AutomaticRetry(Attempts = 0)]
        public static async Task Apuntar(FilaSombraAdjudicacionDTO fila)
        {
            IRepositorioSombraAdjudicacion repositorio = CrearRepositorio();
            if (!repositorio.TablaDisponible())
            {
                lock (cerrojo)
                {
                    if (ultimoAvisoSinTabla.Date == DateTime.Today)
                    {
                        return;
                    }
                    ultimoAvisoSinTabla = DateTime.Today;
                }
                ElmahHelper.Log(new Exception("[Adjudicación por antigüedad en sombra] Falta el script Scripts/Incidencia1750_FechasEntregaAdjudicacionSombra.sql: " +
                    "la diferencia se calcula, pero no se apunta. No afecta a los pedidos."));
                return;
            }
            _ = await repositorio.ApuntarAsync(fila).ConfigureAwait(false);
        }
    }
}
