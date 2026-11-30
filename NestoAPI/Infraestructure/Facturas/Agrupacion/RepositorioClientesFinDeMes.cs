using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Sugerencia 1522 (Alfredo y Manuel, Carlos 30/11/26): cómo factura el fin de mes a un cliente con varios contactos.
    /// Sin fila (o con <see cref="JuntarContactos"/> = false), UNA FACTURA POR CONTACTO (como el fin de mes de Nesto viejo); con
    /// <see cref="JuntarContactos"/> = true, todos sus contactos en una factura a la ficha principal (lo que hacía la API desde #727).
    /// </summary>
    public class PreferenciaClienteFinDeMes
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public bool JuntarContactos { get; set; }
        /// <summary>true = no hay fila: es el valor por defecto (una factura por contacto).</summary>
        public bool PorDefecto { get; set; }
        public string Usuario { get; set; }
        public DateTime? Fecha { get; set; }
    }

    public interface IRepositorioClientesFinDeMes
    {
        /// <summary>
        /// Los clientes (recortados) que juntan sus contactos en una factura. Nunca lanza: si la tabla no está o no se puede leer,
        /// conjunto vacío (todos una factura por contacto) y se apunta en ELMAH una vez.
        /// </summary>
        ISet<string> ClientesQueJuntanContactos(string empresa);

        /// <summary>¿Está la tabla dbo.ClientesFinDeMes? (sin ella, todo con el valor por defecto).</summary>
        bool TablaExiste();

        /// <summary>La preferencia del cliente (con <see cref="PreferenciaClienteFinDeMes.PorDefecto"/> si no tiene fila).</summary>
        Task<PreferenciaClienteFinDeMes> Leer(string empresa, string cliente);

        /// <summary>Las filas de la empresa (los clientes que tienen la preferencia puesta, en un sentido o en otro).</summary>
        Task<IList<PreferenciaClienteFinDeMes>> Listar(string empresa);

        /// <summary>Pone la preferencia. Lanza <see cref="NestoBusinessException"/> si falta la tabla.</summary>
        Task Guardar(string empresa, string cliente, bool juntarContactos, string usuario);
    }

    /// <summary>La tabla dbo.ClientesFinDeMes (fuera del EDMX; Scripts/Issue1522_ClientesFinDeMes.sql), con su propio contexto.</summary>
    public class RepositorioClientesFinDeMesSql : IRepositorioClientesFinDeMes
    {
        internal const string MOTIVO_SIN_TABLA = "Falta la tabla ClientesFinDeMes (Scripts/Issue1522_ClientesFinDeMes.sql): todos los clientes se facturan con una factura por contacto. Avise a Informática.";

        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.ClientesFinDeMes', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_JUNTAN = "SELECT RTRIM(Cliente) FROM dbo.ClientesFinDeMes WITH (NOLOCK) WHERE Empresa = @empresa AND JuntarContactos = 1";
        internal const string SQL_COLUMNAS = "SELECT RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, JuntarContactos, CAST(0 AS bit) AS PorDefecto, Usuario, Fecha FROM dbo.ClientesFinDeMes WITH (NOLOCK) ";
        internal const string SQL_LEER = SQL_COLUMNAS + "WHERE Empresa = @empresa AND Cliente = @cliente";
        internal const string SQL_LISTAR = SQL_COLUMNAS + "WHERE Empresa = @empresa ORDER BY Cliente";
        internal const string SQL_GUARDAR =
            "UPDATE dbo.ClientesFinDeMes SET JuntarContactos = @juntar, Usuario = @usuario, Fecha = GETDATE() WHERE Empresa = @empresa AND Cliente = @cliente; " +
            "IF @@ROWCOUNT = 0 INSERT INTO dbo.ClientesFinDeMes (Empresa, Cliente, JuntarContactos, Usuario) VALUES (@empresa, @cliente, @juntar, @usuario);";

        private static readonly object candado = new object();
        private static bool existe;
        private static bool avisado;
        private static DateTime ultimaComprobacion = DateTime.MinValue;
        private static readonly TimeSpan cadaCuanto = TimeSpan.FromMinutes(5);
        private readonly Func<NVEntities> crearContexto;

        public RepositorioClientesFinDeMesSql(Func<NVEntities> crearContexto = null)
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
            lock (candado)
            {
                if (existe || DateTime.Now - ultimaComprobacion < cadaCuanto)
                {
                    return existe;
                }
                ultimaComprobacion = DateTime.Now;
            }
            bool ahora;
            try
            {
                using (NVEntities db = crearContexto())
                {
                    ahora = db.Database.SqlQuery<bool>(SQL_EXISTE).FirstOrDefault();
                }
            }
            catch
            {
                ahora = false;
            }
            bool avisar;
            lock (candado)
            {
                existe = ahora;
                avisar = !ahora && !avisado;
                if (avisar)
                {
                    avisado = true;
                }
            }
            if (avisar)
            {
                ElmahHelper.Log(new Exception("[Fin de mes, sugerencia 1522] " + MOTIVO_SIN_TABLA));
            }
            return ahora;
        }

        public ISet<string> ClientesQueJuntanContactos(string empresa)
        {
            var juntan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!TablaExiste())
                {
                    return juntan;
                }
                using (NVEntities db = crearContexto())
                {
                    foreach (string cliente in db.Database.SqlQuery<string>(SQL_JUNTAN, Empresa(empresa)).ToList())
                    {
                        if (!string.IsNullOrWhiteSpace(cliente))
                        {
                            _ = juntan.Add(cliente.Trim());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, sugerencia 1522] No se ha podido leer ClientesFinDeMes: todos una factura por contacto. {ex.Message}", ex));
            }
            return juntan;
        }

        public async Task<PreferenciaClienteFinDeMes> Leer(string empresa, string cliente)
        {
            string empresaLimpia = LimpiarEmpresa(empresa);
            string clienteLimpio = cliente?.Trim();
            PreferenciaClienteFinDeMes fila = null;
            if (TablaExiste())
            {
                using (NVEntities db = crearContexto())
                {
                    fila = await db.Database.SqlQuery<PreferenciaClienteFinDeMes>(SQL_LEER, Empresa(empresaLimpia), Cliente(clienteLimpio))
                        .FirstOrDefaultAsync().ConfigureAwait(false);
                }
            }
            return fila ?? new PreferenciaClienteFinDeMes { Empresa = empresaLimpia, Cliente = clienteLimpio, JuntarContactos = false, PorDefecto = true };
        }

        public async Task<IList<PreferenciaClienteFinDeMes>> Listar(string empresa)
        {
            if (!TablaExiste())
            {
                return new List<PreferenciaClienteFinDeMes>();
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<PreferenciaClienteFinDeMes>(SQL_LISTAR, Empresa(empresa)).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task Guardar(string empresa, string cliente, bool juntarContactos, string usuario)
        {
            if (!TablaExiste())
            {
                throw new NestoBusinessException(MOTIVO_SIN_TABLA);
            }
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR, Empresa(empresa), Cliente(cliente),
                    new SqlParameter("@juntar", SqlDbType.Bit) { Value = juntarContactos },
                    new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = (object)usuario?.Trim() ?? "NestoAPI" }).ConfigureAwait(false);
            }
        }

        private static string LimpiarEmpresa(string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
        private static SqlParameter Empresa(string empresa)
            => new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = LimpiarEmpresa(empresa) };
        private static SqlParameter Cliente(string cliente)
            => new SqlParameter("@cliente", SqlDbType.Char, 10) { Value = cliente?.Trim() ?? string.Empty };
    }
}
