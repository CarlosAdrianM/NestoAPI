using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes.AccesoApp
{
    /// <summary>Una ficha viva (Estado &gt;= 0) que puede llevar al cliente a la app.</summary>
    public class FichaAccesoApp
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nif { get; set; }
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public bool ClientePrincipal { get; set; }
        /// <summary>Los correos de sus personas de contacto (solo en la búsqueda por NIF).</summary>
        public string Correos { get; set; }
    }

    /// <summary>Lo que hace falta para pintar el bloque de la app de un correo (UNA consulta).</summary>
    public class DatosBloqueApp
    {
        /// <summary>DispositivosNotificaciones activo de NestoTiendas (la comprobación de RepositorioPagoAPlazos).</summary>
        public bool TieneApp { get; set; }
        /// <summary>La ficha viva del cliente cuya persona de contacto tiene el correo de destino (null si ninguna): la del pase.</summary>
        public string Contacto { get; set; }
        public string Nif { get; set; }
        public string Correo { get; set; }
    }

    public interface IRepositorioAccesoApp
    {
        /// <summary>¿Existe dbo.PasesAccesoApp (Scripts/AppClientes_PasesAccesoApp.sql)? Sin ella no hay pases (los enlaces salen sin pase).</summary>
        bool TablaPasesExiste();
        void GuardarPase(PaseGuardado pase);
        Task<PaseGuardado> LeerPase(string huella);
        /// <summary>Marca el pase como usado si aún no lo estaba y no ha caducado (una sola sentencia: solo uno de dos canjes a la vez gana).</summary>
        Task<bool> MarcarUsado(string huella, DateTime ahora, string ip);
        DatosBloqueApp LeerDatosBloque(string empresa, string cliente, IList<string> correos);
        Task<List<FichaAccesoApp>> FichasPorEmail(string email);
        /// <summary>Candidatas por NIF (con las cifras del NIF dentro del CIF/NIF); quien llama compara normalizado.</summary>
        Task<List<FichaAccesoApp>> FichasPorNif(string nifNormalizado);
        Task<string> CorreoVendedor(string empresa, string vendedor);
        Task<bool> AvisoAyudaYaEnviado(string clave, DateTime desde);
        Task ApuntarAvisoAyuda(string clave, string destino);
        /// <summary>ParametrosUsuario «(defecto)» Clientes.AyudaAccesoAppCorreo; vacío o sin fila = null (no se manda).</summary>
        string CorreoAyudaSinFicha();
    }

    /// <summary>App de clientes (09/12/26): SQL a mano, fuera del EDMX, con NOLOCK en las lecturas. Sin la tabla de pases, la API no se cae.</summary>
    public class RepositorioAccesoApp : IRepositorioAccesoApp
    {
        public const string CLAVE_CORREO_AYUDA = "Clientes.AyudaAccesoAppCorreo";
        public const string TABLA_RASTRO_AYUDA = "AyudaAccesoApp";

        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.PasesAccesoApp', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_GUARDAR = @"INSERT INTO dbo.PasesAccesoApp (Huella, Empresa, Cliente, Contacto, Correo, Nif, Origen, Creado, Caduca)
VALUES (@huella, @empresa, @cliente, @contacto, @correo, @nif, @origen, @creado, @caduca)";

        internal const string SQL_LEER = @"SELECT Huella, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, RTRIM(Contacto) AS Contacto, Correo, Nif, Origen,
  Creado, Caduca, Usado FROM dbo.PasesAccesoApp WHERE Huella = @huella";

        internal const string SQL_MARCAR_USADO = @"UPDATE dbo.PasesAccesoApp SET Usado = @ahora, UsadoIp = @ip
WHERE Huella = @huella AND Usado IS NULL AND Caduca >= @ahora";

        /// <summary>{0} = la lista de parámetros de correo (@c0, @c1…).</summary>
        internal const string SQL_DATOS_BLOQUE = @"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.DispositivosNotificaciones d WITH (NOLOCK)
    WHERE (d.Empresa IS NULL OR d.Empresa = @empresa) AND d.Cliente = @cliente AND d.Aplicacion = @aplicacion AND d.Activo = 1) THEN 1 ELSE 0 END AS bit) AS TieneApp,
  f.Contacto, f.Nif, f.Correo
FROM (SELECT 1 AS Uno) u
OUTER APPLY (SELECT TOP 1 RTRIM(c.Contacto) AS Contacto, RTRIM(c.[CIF/NIF]) AS Nif, LTRIM(RTRIM(p.CorreoElectrónico)) AS Correo
    FROM dbo.Clientes c WITH (NOLOCK)
    INNER JOIN dbo.PersonasContactoCliente p WITH (NOLOCK) ON p.Empresa = c.Empresa AND p.NºCliente = c.[Nº Cliente] AND p.Contacto = c.Contacto
    WHERE c.Empresa = @empresa AND c.[Nº Cliente] = @cliente AND c.Estado >= 0 AND p.CorreoElectrónico IN ({0})
    ORDER BY c.ClientePrincipal DESC, c.Contacto) f";

        internal const string SQL_FICHAS_POR_EMAIL = @"SELECT RTRIM(c.[Nº Cliente]) AS Cliente, RTRIM(c.Contacto) AS Contacto, RTRIM(c.[CIF/NIF]) AS Nif, RTRIM(c.Nombre) AS Nombre,
  RTRIM(c.Vendedor) AS Vendedor, c.ClientePrincipal, CAST(NULL AS nvarchar(max)) AS Correos
FROM dbo.Clientes c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.Estado >= 0
  AND EXISTS (SELECT 1 FROM dbo.PersonasContactoCliente p WITH (NOLOCK)
              WHERE p.Empresa = c.Empresa AND p.NºCliente = c.[Nº Cliente] AND p.Contacto = c.Contacto AND p.CorreoElectrónico = @email)
ORDER BY c.ClientePrincipal DESC, c.[Nº Cliente], c.Contacto";

        internal const string SQL_FICHAS_POR_NIF = @"SELECT TOP 20 RTRIM(c.[Nº Cliente]) AS Cliente, RTRIM(c.Contacto) AS Contacto, RTRIM(c.[CIF/NIF]) AS Nif, RTRIM(c.Nombre) AS Nombre,
  RTRIM(c.Vendedor) AS Vendedor, c.ClientePrincipal,
  STUFF((SELECT ', ' + LTRIM(RTRIM(p.CorreoElectrónico)) FROM dbo.PersonasContactoCliente p WITH (NOLOCK)
         WHERE p.Empresa = c.Empresa AND p.NºCliente = c.[Nº Cliente] AND p.Contacto = c.Contacto
           AND p.CorreoElectrónico IS NOT NULL AND LTRIM(RTRIM(p.CorreoElectrónico)) <> ''
         FOR XML PATH('')), 1, 2, '') AS Correos
FROM dbo.Clientes c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.Estado >= 0 AND c.[CIF/NIF] LIKE @patron
ORDER BY c.ClientePrincipal DESC, c.[Nº Cliente], c.Contacto";

        internal const string SQL_CORREO_VENDEDOR = "SELECT TOP 1 LTRIM(RTRIM(Mail)) FROM dbo.Vendedores WITH (NOLOCK) WHERE Empresa = @empresa AND Número = @vendedor";

        internal const string SQL_AYUDA_YA_ENVIADA = @"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Modificaciones WITH (NOLOCK)
    WHERE Tabla = @tabla AND Anterior = @clave AND Fecha >= @desde) THEN 1 ELSE 0 END AS bit)";

        internal const string SQL_APUNTAR_AYUDA = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @clave, @destino, @usuario)";

        private static readonly TimeSpan REINTENTO_SIN_TABLA = TimeSpan.FromMinutes(5);
        private static readonly object cerrojo = new object();
        private static bool existe;
        private static DateTime comprobada = DateTime.MinValue;

        private readonly Func<NVEntities> crearContexto;

        public RepositorioAccesoApp() : this(null)
        {
        }

        internal RepositorioAccesoApp(Func<NVEntities> crearContexto)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public bool TablaPasesExiste()
        {
            lock (cerrojo)
            {
                if (existe || DateTime.Now - comprobada < REINTENTO_SIN_TABLA)
                {
                    return existe;
                }
            }
            bool ahora;
            try
            {
                using (NVEntities db = crearContexto())
                {
                    ahora = db.Database.SqlQuery<bool>(SQL_EXISTE).FirstOrDefault();
                }
            }
            catch (Exception)
            {
                ahora = false;
            }
            lock (cerrojo)
            {
                existe = ahora;
                comprobada = DateTime.Now;
                return existe;
            }
        }

        public void GuardarPase(PaseGuardado pase)
        {
            using (NVEntities db = crearContexto())
            {
                _ = db.Database.ExecuteSqlCommand(SQL_GUARDAR,
                    Texto("@huella", pase.Huella, 64), Texto("@empresa", pase.Empresa, 3), Texto("@cliente", pase.Cliente, 10),
                    Texto("@contacto", pase.Contacto, 3), NTexto("@correo", pase.Correo, 200), Texto("@nif", pase.Nif, 20),
                    Texto("@origen", pase.Origen, 50), Fecha("@creado", pase.Creado), Fecha("@caduca", pase.Caduca));
            }
        }

        public async Task<PaseGuardado> LeerPase(string huella)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<PaseGuardado>(SQL_LEER, Texto("@huella", huella, 64)).FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task<bool> MarcarUsado(string huella, DateTime ahora, string ip)
        {
            using (NVEntities db = crearContexto())
            {
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_MARCAR_USADO, Texto("@huella", huella, 64), Fecha("@ahora", ahora),
                    Texto("@ip", Recortar(ip, 50), 50)).ConfigureAwait(false);
                return filas == 1;
            }
        }

        public DatosBloqueApp LeerDatosBloque(string empresa, string cliente, IList<string> correos)
        {
            List<string> lista = (correos ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c) && c.Trim().Length <= 50).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
            var parametros = new List<SqlParameter>
            {
                Texto("@empresa", empresa, 3),
                Texto("@cliente", cliente, 10),
                NTexto("@aplicacion", Constantes.Aplicaciones.NESTO_TIENDAS, 50)
            };
            string lugares;
            if (lista.Any())
            {
                lugares = string.Join(", ", lista.Select((c, i) => "@c" + i));
                parametros.AddRange(lista.Select((c, i) => Texto("@c" + i, c, 50))); // varchar como la columna (char(50)): sin conversión implícita
            }
            else
            {
                lugares = "NULL";
            }
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<DatosBloqueApp>(string.Format(SQL_DATOS_BLOQUE, lugares), parametros.ToArray<object>()).FirstOrDefault()
                    ?? new DatosBloqueApp();
            }
        }

        public async Task<List<FichaAccesoApp>> FichasPorEmail(string email)
        {
            if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 50)
            {
                return new List<FichaAccesoApp>(); // la columna es char(50): uno más largo no está, y truncarlo podría casar con otro
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<FichaAccesoApp>(SQL_FICHAS_POR_EMAIL, Texto("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO, 3),
                    Texto("@email", email?.Trim(), 50)).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<FichaAccesoApp>> FichasPorNif(string nifNormalizado)
        {
            string cifras = new string((nifNormalizado ?? string.Empty).Where(char.IsDigit).ToArray());
            if (cifras.Length < 5)
            {
                return new List<FichaAccesoApp>(); // con tan pocas cifras casaría con medio fichero
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<FichaAccesoApp>(SQL_FICHAS_POR_NIF, Texto("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO, 3),
                    Texto("@patron", "%" + cifras + "%", 30)).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<string> CorreoVendedor(string empresa, string vendedor)
        {
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                return null;
            }
            using (NVEntities db = crearContexto())
            {
                string correo = await db.Database.SqlQuery<string>(SQL_CORREO_VENDEDOR, Texto("@empresa", empresa, 3), Texto("@vendedor", vendedor, 3))
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(correo) ? null : correo.Trim();
            }
        }

        public async Task<bool> AvisoAyudaYaEnviado(string clave, DateTime desde)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<bool>(SQL_AYUDA_YA_ENVIADA, Texto("@tabla", TABLA_RASTRO_AYUDA, 50),
                    NTexto("@clave", clave, 200), Fecha("@desde", desde)).FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task ApuntarAvisoAyuda(string clave, string destino)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_APUNTAR_AYUDA, Texto("@tabla", TABLA_RASTRO_AYUDA, 50), NTexto("@clave", clave, 200),
                    NTexto("@destino", Recortar(destino, 200), 200), NTexto("@usuario", "App de clientes", 50)).ConfigureAwait(false);
            }
        }

        public string CorreoAyudaSinFicha()
        {
            string valor = new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", CLAVE_CORREO_AYUDA);
            return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
        }

        private static string Recortar(string texto, int maximo) => texto == null || texto.Length <= maximo ? texto : texto.Substring(0, maximo);

        private static SqlParameter Texto(string nombre, string valor, int largo) =>
            new SqlParameter(nombre, SqlDbType.VarChar, largo) { Value = valor == null ? (object)DBNull.Value : valor.Trim() };

        private static SqlParameter NTexto(string nombre, string valor, int largo) =>
            new SqlParameter(nombre, SqlDbType.NVarChar, largo) { Value = valor == null ? (object)DBNull.Value : valor.Trim() };

        private static SqlParameter Fecha(string nombre, DateTime valor) => new SqlParameter(nombre, SqlDbType.DateTime) { Value = valor };
    }

    /// <summary>
    /// App de clientes (09/12/26): ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. Sin fila = ENCENDIDO (con la tabla de pases);
    /// «0» = los enlaces salen sin pase y POST api/auth/pase contesta PASE_NO_VALIDO. Caché de 5 minutos.
    /// </summary>
    public static class InterruptorPasesAccesoApp
    {
        public const string CLAVE = "Clientes.PasesAccesoApp";

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<bool> Sustituto { get; set; }

        private static readonly InterruptorCacheado interruptor = new InterruptorCacheado(
            () => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", CLAVE),
            TimeSpan.FromMinutes(5));

        public static bool Encendido() => Sustituto != null ? Sustituto() : interruptor.EstaActivo();
    }
}
