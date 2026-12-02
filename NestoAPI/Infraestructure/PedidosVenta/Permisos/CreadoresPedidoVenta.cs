using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Permisos
{
    // Permisos de los pedidos (Carlos 02/12/26), corte 1: quién CREÓ cada pedido. dbo.PedidosVentaCreadores, fuera del EDMX
    // (Scripts/PermisosPedidos_PedidosVentaCreadores.sql). Se apunta al grabar la cabecera nueva desde NVEntities.SaveChanges, así que
    // vale para TODOS los caminos de la API que crean un pedido por EF (POST, tienda, plantilla, autorizaciones, ampliaciones, cursos,
    // notas de entrega y de cobro, recogidas, copias y rectificativas). Ver docs/claude/pedidos-venta.md.

    /// <summary>Una cabecera nueva vista antes de grabar.</summary>
    public class CabeceraNuevaPedido
    {
        public string Empresa { get; set; }
        public int Numero { get; set; }
        /// <summary>El Usuario de la cabecera (viene del cuerpo): solo de respaldo si no hay token.</summary>
        public string UsuarioCabecera { get; set; }
    }

    /// <summary>Quién se apunta como creador y de dónde sale.</summary>
    public class CreadorAApuntar
    {
        public string Usuario { get; set; }
        public string Origen { get; set; }
    }

    /// <summary>
    /// El apunte del creador. Nunca rompe el alta del pedido: si algo falla, a ELMAH y sigue. El INSERT va por la MISMA conexión del
    /// contexto que acaba de grabar la cabecera (y, si hay transacción, dentro de ella): nada de otra conexión (MSDTC está deshabilitado).
    /// </summary>
    public static class RegistroCreadorPedido
    {
        public const string TABLA = "PedidosVentaCreadores";
        public const int LONGITUD_USUARIO = 128;
        public const int LONGITUD_ORIGEN = 100;

        public const string ORIGEN_TOKEN = "Token";
        public const string ORIGEN_SOLICITANTE = "Solicitante";
        public const string ORIGEN_CABECERA = "Cabecera (sin token)";

        /// <summary>
        /// Con la tabla ausente el IF no entra (resolución diferida de nombres: el INSERT ni se compila). Sin duplicar si ya hay fila.
        /// </summary>
        internal const string SQL_INSERTAR =
            "IF OBJECT_ID(N'dbo." + TABLA + "', N'U') IS NOT NULL " +
            "AND NOT EXISTS (SELECT 1 FROM dbo." + TABLA + " WHERE Numero = @Numero AND Empresa = @Empresa) " +
            "INSERT INTO dbo." + TABLA + " (Empresa, Numero, Usuario, Fecha, Origen) VALUES (@Empresa, @Numero, @Usuario, GETDATE(), @Origen);";

        /// <summary>«NUEVAVISION\mjose» → «mjose» (como <see cref="Controllers.PedidosVentaController.UsuarioSinDominio"/>), sin espacios y acotado.</summary>
        public static string Normalizar(string usuario)
        {
            string sinDominio = Controllers.PedidosVentaController.UsuarioSinDominio(usuario)?.Trim();
            if (string.IsNullOrEmpty(sinDominio))
            {
                return null;
            }
            return sinDominio.Length > LONGITUD_USUARIO ? sinDominio.Substring(0, LONGITUD_USUARIO) : sinDominio;
        }

        /// <summary>
        /// LA REGLA de quién se apunta: (1) el forzado por quien crea (autorizaciones: el solicitante, no quien autoriza); (2) el usuario del
        /// TOKEN; (3) sin token (jobs), el Usuario de la cabecera. Null si no hay ninguno.
        /// </summary>
        public static CreadorAApuntar Decidir(string forzado, IPrincipal principal, string usuarioCabecera, string ruta)
        {
            string sufijo = string.IsNullOrWhiteSpace(ruta) ? string.Empty : " " + ruta.Trim();
            string usuario = Normalizar(forzado);
            if (usuario != null)
            {
                return new CreadorAApuntar { Usuario = usuario, Origen = Acotar(ORIGEN_SOLICITANTE + sufijo) };
            }
            usuario = principal?.Identity?.IsAuthenticated == true ? Normalizar(principal.Identity.Name) : null;
            if (usuario != null)
            {
                return new CreadorAApuntar { Usuario = usuario, Origen = Acotar(ORIGEN_TOKEN + sufijo) };
            }
            usuario = Normalizar(usuarioCabecera);
            return usuario == null ? null : new CreadorAApuntar { Usuario = usuario, Origen = Acotar(ORIGEN_CABECERA + sufijo) };
        }

        private static string Acotar(string origen) => origen.Length > LONGITUD_ORIGEN ? origen.Substring(0, LONGITUD_ORIGEN) : origen;

        /// <summary>Las cabeceras de pedido que se van a insertar (antes de SaveChanges, que las deja Unchanged). Nunca lanza.</summary>
        public static List<CabeceraNuevaPedido> CabecerasNuevas(DbChangeTracker cambios)
        {
            try
            {
                return cambios.Entries<CabPedidoVta>()
                    .Where(e => e.State == EntityState.Added)
                    .Select(e => new CabeceraNuevaPedido { Empresa = e.Entity.Empresa, Numero = e.Entity.Número, UsuarioCabecera = e.Entity.Usuario })
                    .ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Creador del pedido] No se han podido mirar las cabeceras nuevas: {ex.Message}", ex));
                return new List<CabeceraNuevaPedido>();
            }
        }

        /// <summary>El principal de la petición: el de Web API (Thread.CurrentPrincipal sigue al flujo async) o el de HttpContext.</summary>
        internal static IPrincipal PrincipalActual()
        {
            IPrincipal hilo = System.Threading.Thread.CurrentPrincipal;
            if (hilo?.Identity?.IsAuthenticated == true)
            {
                return hilo;
            }
            try
            {
                return System.Web.HttpContext.Current?.User ?? hilo;
            }
            catch
            {
                return hilo;
            }
        }

        internal static string RutaActual()
        {
            try
            {
                return System.Web.HttpContext.Current?.Request?.Path;
            }
            catch
            {
                return null;
            }
        }

        internal static SqlParameter[] Parametros(CabeceraNuevaPedido cabecera, CreadorAApuntar creador) => new[]
        {
            new SqlParameter("@Empresa", (cabecera.Empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).Trim()),
            new SqlParameter("@Numero", cabecera.Numero),
            new SqlParameter("@Usuario", creador.Usuario),
            new SqlParameter("@Origen", (object)creador.Origen ?? DBNull.Value)
        };

        /// <summary>Apunta el creador de cada cabecera nueva ya grabada. Nunca lanza.</summary>
        public static void Apuntar(DbContext db, List<CabeceraNuevaPedido> cabeceras, string forzado)
        {
            if (cabeceras == null || cabeceras.Count == 0)
            {
                return;
            }
            IPrincipal principal = PrincipalActual();
            string ruta = RutaActual();
            foreach (CabeceraNuevaPedido cabecera in cabeceras)
            {
                try
                {
                    CreadorAApuntar creador = Decidir(forzado, principal, cabecera.UsuarioCabecera, ruta);
                    if (creador != null)
                    {
                        _ = db.Database.ExecuteSqlCommand(TransactionalBehavior.DoNotEnsureTransaction, SQL_INSERTAR, Parametros(cabecera, creador));
                    }
                }
                catch (Exception ex)
                {
                    Loguear(cabecera, ex);
                }
            }
        }

        /// <summary>Como <see cref="Apuntar"/>, asíncrono. Nunca lanza.</summary>
        public static async Task ApuntarAsync(DbContext db, List<CabeceraNuevaPedido> cabeceras, string forzado)
        {
            if (cabeceras == null || cabeceras.Count == 0)
            {
                return;
            }
            IPrincipal principal = PrincipalActual();
            string ruta = RutaActual();
            foreach (CabeceraNuevaPedido cabecera in cabeceras)
            {
                try
                {
                    CreadorAApuntar creador = Decidir(forzado, principal, cabecera.UsuarioCabecera, ruta);
                    if (creador != null)
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync(TransactionalBehavior.DoNotEnsureTransaction, SQL_INSERTAR, Parametros(cabecera, creador))
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    Loguear(cabecera, ex);
                }
            }
        }

        private static void Loguear(CabeceraNuevaPedido cabecera, Exception ex)
            => ElmahHelper.Log(new Exception($"[Creador del pedido] El pedido {cabecera?.Numero} está grabado, pero no se ha podido apuntar quién lo creó: {ex.Message}", ex));
    }

    /// <summary>De dónde sale el creador de un pedido.</summary>
    public enum FuenteCreadorPedido
    {
        Desconocido = 0,
        Tabla = 1,
        PrimeraLinea = 2
    }

    public class CreadorPedido
    {
        /// <summary>Sin dominio; null si no se sabe.</summary>
        public string Usuario { get; set; }
        public FuenteCreadorPedido Fuente { get; set; }
        public bool Conocido => Usuario != null;
    }

    /// <summary>
    /// LA REGLA (pura) del creador de un pedido: el de dbo.PedidosVentaCreadores; si no hay fila (pedidos anteriores al 02/12/26 o creados
    /// fuera de la API, p. ej. Nesto viejo), el Usuario de la línea más antigua (FechaCreacion y, a igualdad o sin ella, Nº de orden); si
    /// tampoco, desconocido.
    /// </summary>
    public static class ReglaCreadorPedido
    {
        public static CreadorPedido Resolver(string deLaTabla, string usuarioPrimeraLinea)
        {
            string tabla = RegistroCreadorPedido.Normalizar(deLaTabla);
            if (tabla != null)
            {
                return new CreadorPedido { Usuario = tabla, Fuente = FuenteCreadorPedido.Tabla };
            }
            string linea = RegistroCreadorPedido.Normalizar(usuarioPrimeraLinea);
            return linea != null
                ? new CreadorPedido { Usuario = linea, Fuente = FuenteCreadorPedido.PrimeraLinea }
                : new CreadorPedido { Usuario = null, Fuente = FuenteCreadorPedido.Desconocido };
        }

        /// <summary>¿Es <paramref name="usuario"/> quien lo creó? Sin dominio, sin espacios y sin distinguir mayúsculas.</summary>
        public static bool EsElCreador(CreadorPedido creador, string usuario)
        {
            string quien = RegistroCreadorPedido.Normalizar(usuario);
            return creador?.Usuario != null && quien != null && string.Equals(creador.Usuario, quien, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Lo que se lee de la BD para decidir sobre un pedido: el creador (tabla o primera línea) y los vendedores por grupo.</summary>
    public class FilaCreadorPedido
    {
        public string DeLaTabla { get; set; }
        public string PrimeraLinea { get; set; }
    }

    /// <summary>
    /// La lectura del creador: UNA consulta (con la tabla ausente, el IF no entra). La tabla se busca por Número (la numeración de pedidos es
    /// global: tras el traspaso a la empresa espejo el pedido conserva su número), prefiriendo la misma empresa.
    /// </summary>
    public static class LectorCreadorPedido
    {
        internal const string SQL = "SET NOCOUNT ON; DECLARE @u nvarchar(128) = NULL; " +
            "IF OBJECT_ID(N'dbo." + RegistroCreadorPedido.TABLA + "', N'U') IS NOT NULL " +
            "SELECT TOP 1 @u = RTRIM(Usuario) FROM dbo." + RegistroCreadorPedido.TABLA + " WHERE Numero = @Numero " +
            "ORDER BY CASE WHEN Empresa = @Empresa THEN 0 ELSE 1 END; " +
            "SELECT @u AS DeLaTabla, (SELECT TOP 1 RTRIM(l.Usuario) FROM LinPedidoVta l WHERE l.Empresa = @Empresa AND l.[Número] = @Numero " +
            "ORDER BY CASE WHEN l.FechaCreacion IS NULL THEN 1 ELSE 0 END, l.FechaCreacion, l.[Nº Orden]) AS PrimeraLinea;";

        public static async Task<CreadorPedido> Leer(NVEntities db, string empresa, int numero)
        {
            FilaCreadorPedido fila = (await db.Database.SqlQuery<FilaCreadorPedido>(SQL,
                new SqlParameter("@Empresa", (empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).Trim()),
                new SqlParameter("@Numero", numero)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            return ReglaCreadorPedido.Resolver(fila?.DeLaTabla, fila?.PrimeraLinea);
        }
    }

    /// <summary>
    /// ¿Existe dbo.PedidosVentaCreadores? Para no lanzar consultas de más en las listas mientras Carlos no ha lanzado el script. Lo que
    /// existe se recuerda para siempre; lo que no, se vuelve a mirar a los <see cref="MINUTOS"/> minutos. Nunca lanza (si falla, «no existe»).
    /// </summary>
    public static class TablaCreadoresPedido
    {
        public const int MINUTOS = 10;
        private static readonly object candado = new object();
        private static bool existe;
        private static DateTime comprobadaEl = DateTime.MinValue;

        /// <summary>Para los tests: null = mirar la BD.</summary>
        internal static Func<bool> Forzado { get; set; }

        public static bool Existe(NVEntities db)
        {
            if (Forzado != null)
            {
                return Forzado();
            }
            lock (candado)
            {
                if (existe || DateTime.Now - comprobadaEl < TimeSpan.FromMinutes(MINUTOS))
                {
                    return existe;
                }
            }
            bool ahora;
            try
            {
                ahora = db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo." + RegistroCreadorPedido.TABLA + "', N'U') IS NULL THEN 0 ELSE 1 END")
                    .FirstOrDefault() == 1;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Creador del pedido] No se ha podido mirar si existe dbo.{RegistroCreadorPedido.TABLA}: {ex.Message}", ex));
                ahora = false;
            }
            lock (candado)
            {
                existe = ahora;
                comprobadaEl = DateTime.Now;
            }
            return ahora;
        }
    }
}
