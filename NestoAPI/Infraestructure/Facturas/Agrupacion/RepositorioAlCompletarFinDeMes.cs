using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>Novedad 1811: alguien ha validado que un pedido «Al completar» sin completar se quede otro mes. Vale solo para ese cierre.</summary>
    public class ValidacionAlCompletar
    {
        public int Pedido { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    public interface IRepositorioAlCompletarFinDeMes
    {
        /// <summary>¿Está la tabla dbo.FinDeMesAlCompletarValidaciones?</summary>
        bool TablaExiste();

        /// <summary>Las validaciones de la empresa para ese cierre. Lanza si no se puede leer.</summary>
        IList<ValidacionAlCompletar> Leer(string empresa, DateTime cierre);

        /// <summary>La apunta con su rastro en Modificaciones. Si ya estaba, no la cambia (queda quien la validó primero).</summary>
        Task Guardar(string empresa, int pedido, DateTime cierre, string usuario);

        /// <summary>La quita con su rastro. false si no había.</summary>
        Task<bool> Quitar(string empresa, int pedido, DateTime cierre, string usuario);
    }

    /// <summary>dbo.FinDeMesAlCompletarValidaciones, fuera del EDMX (Scripts/Novedad1811_FinDeMesAlCompletarValidaciones.sql).</summary>
    public class RepositorioAlCompletarFinDeMesSql : IRepositorioAlCompletarFinDeMes
    {
        internal const string MOTIVO_SIN_TABLA = "Falta la tabla FinDeMesAlCompletarValidaciones (Scripts/Novedad1811_FinDeMesAlCompletarValidaciones.sql): el límite de tiempo de los pedidos «Al completar el pedido» no se aplica y el fin de mes factura como hasta ahora. Avise a Informática.";
        public const string CODIGO_SIN_TABLA = "AL_COMPLETAR_SIN_TABLA";
        internal const string PROCESO = "Fin de mes: «Al completar el pedido» se queda otro mes (novedad 1811)";

        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.FinDeMesAlCompletarValidaciones', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_LEER =
            "SELECT Pedido, Usuario, Fecha FROM dbo.FinDeMesAlCompletarValidaciones WHERE Empresa = @empresa AND Cierre = @cierre";
        internal const string SQL_GUARDAR =
            "INSERT INTO dbo.FinDeMesAlCompletarValidaciones (Empresa, Pedido, Cierre, Usuario) SELECT @empresa, @pedido, @cierre, @usuario " +
            "WHERE NOT EXISTS (SELECT 1 FROM dbo.FinDeMesAlCompletarValidaciones WITH (UPDLOCK, HOLDLOCK) WHERE Empresa = @empresa AND Pedido = @pedido AND Cierre = @cierre)";
        internal const string SQL_QUITAR =
            "DELETE FROM dbo.FinDeMesAlCompletarValidaciones WHERE Empresa = @empresa AND Pedido = @pedido AND Cierre = @cierre";

        private readonly Func<NVEntities> crearContexto;

        public RepositorioAlCompletarFinDeMesSql(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() =>
            {
                var db = new NVEntities();
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return db;
            });
        }

        public bool TablaExiste()
        {
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<bool>(SQL_EXISTE).FirstOrDefault();
            }
        }

        public IList<ValidacionAlCompletar> Leer(string empresa, DateTime cierre)
        {
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<ValidacionAlCompletar>(SQL_LEER, Empresa(empresa), Cierre(cierre)).ToList();
            }
        }

        public async Task Guardar(string empresa, int pedido, DateTime cierre, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                await UnidadDeTrabajo.TodoONadaAsync(db, $"Fin de mes: el pedido {pedido} se queda otro mes", async _ =>
                {
                    int filas = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR, Empresa(empresa), Pedido(pedido), Cierre(cierre),
                        new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Usuario(usuario) }).ConfigureAwait(false);
                    if (filas > 0)
                    {
                        await Rastro(db, empresa, pedido, cierre, usuario, false, true).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
        }

        public async Task<bool> Quitar(string empresa, int pedido, DateTime cierre, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                return await UnidadDeTrabajo.TodoONadaAsync(db, $"Fin de mes: el pedido {pedido} ya no se queda otro mes", async _ =>
                {
                    int filas = await db.Database.ExecuteSqlCommandAsync(SQL_QUITAR, Empresa(empresa), Pedido(pedido), Cierre(cierre)).ConfigureAwait(false);
                    if (filas > 0)
                    {
                        await Rastro(db, empresa, pedido, cierre, usuario, true, false).ConfigureAwait(false);
                    }
                    return filas > 0;
                }).ConfigureAwait(false);
            }
        }

        private static async Task Rastro(NVEntities db, string empresa, int pedido, DateTime cierre, string usuario, bool antes, bool ahora)
        {
            string Json(bool seQueda) => JsonConvert.SerializeObject(new
            {
                Proceso = PROCESO,
                Empresa = empresa?.Trim(),
                Pedido = pedido,
                Cierre = ReglaAlCompletarConLimite.TextoCierre(cierre),
                SeQuedaOtroMes = seQueda
            });
            _ = db.Modificaciones.Add(new Modificacion
            {
                Tabla = ServicioFacturarFinDeMes.TABLA_MODIFICACIONES,
                Anterior = Json(antes),
                Nuevo = Json(ahora),
                Usuario = Usuario(usuario)
            });
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
        }

        internal static NestoBusinessException SinTabla()
            => new NestoBusinessException(MOTIVO_SIN_TABLA, new ErrorContext { ErrorCode = CODIGO_SIN_TABLA }) { StatusCode = HttpStatusCode.ServiceUnavailable };

        private static string Usuario(string usuario)
        {
            string u = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return u.Length > 50 ? u.Substring(0, 50) : u;
        }
        private static SqlParameter Empresa(string empresa) => new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = (empresa ?? string.Empty).Trim() };
        private static SqlParameter Pedido(int pedido) => new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido };
        private static SqlParameter Cierre(DateTime cierre) => new SqlParameter("@cierre", SqlDbType.Date) { Value = ReglaRetencionFinDeMes.PrimerDiaDelMes(cierre) };
    }
}
