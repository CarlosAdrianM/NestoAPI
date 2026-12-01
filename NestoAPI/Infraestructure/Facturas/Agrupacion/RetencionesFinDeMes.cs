using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26 (Dirección, con Facturación y el jefe de ventas): un cliente apartado del fin de mes por motivos comerciales
    /// (albarán a 0 €, resto pequeño, espera al siguiente pedido), con nombre y con tope. Tabla dbo.RetencionesFinDeMes, fuera del
    /// EDMX (Scripts/Issue1522c_RetencionesFinDeMes.sql). Viva mientras no tenga FechaFin.
    /// </summary>
    public class RetencionFinDeMes
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>El mes de los albaranes que se retienen (primer día del mes).</summary>
        public DateTime Mes { get; set; }
        public string Motivo { get; set; }
        /// <summary>Quién lo retuvo (con dominio).</summary>
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Quién la levantó (null = viva).</summary>
        public string UsuarioFin { get; set; }
        public DateTime? FechaFin { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26: las reglas puras de la retención. Base legal (BOE): lo entregado a un profesional se factura antes del día 16 del
    /// mes siguiente (RD 1619/2012, art. 11) y una factura que agrupa albaranes solo junta los de un mismo mes natural (art. 13).
    /// </summary>
    public static class ReglaRetencionFinDeMes
    {
        public const int DIA_TOPE = 15;
        /// <summary>Desde qué día del mes siguiente avisa el job (laborables del 8 al 15).</summary>
        public const int DIA_PRIMER_AVISO = 8;
        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        public static DateTime PrimerDiaDelMes(DateTime fecha) => new DateTime(fecha.Year, fecha.Month, 1);

        public static DateTime MesAnterior(DateTime hoy) => PrimerDiaDelMes(hoy).AddMonths(-1);

        /// <summary>El mes que se retiene si no se dice: hasta el día 15, el anterior (aún en plazo); después, el actual.</summary>
        public static DateTime MesPorDefecto(DateTime hoy) => hoy.Day <= DIA_TOPE ? MesAnterior(hoy) : PrimerDiaDelMes(hoy);

        /// <summary>El día 15 del mes siguiente al de los albaranes: el último en que la factura sale en plazo.</summary>
        public static DateTime FechaTope(DateTime mes) => PrimerDiaDelMes(mes).AddMonths(1).AddDays(DIA_TOPE - 1);

        /// <summary>Días naturales de hoy al tope (0 = hoy es el último día; negativo = pasado).</summary>
        public static int DiasHastaTope(DateTime hoy, DateTime mes) => (FechaTope(mes) - hoy.Date).Days;

        /// <summary>El job solo avisa los laborables del 8 al 15 de cada mes (de los albaranes del mes anterior).</summary>
        public static bool TocaAvisar(DateTime hoy, Func<DateTime, bool> esLaborable)
            => hoy.Day >= DIA_PRIMER_AVISO && hoy.Day <= DIA_TOPE && (esLaborable == null || esLaborable(hoy.Date));

        /// <summary>Lo que se le dice al usuario de cuánto queda.</summary>
        public static string TextoPlazo(DateTime hoy, DateTime mes)
        {
            DateTime tope = FechaTope(mes);
            int dias = DiasHastaTope(hoy, mes);
            if (dias > 0)
            {
                return $"Quedan {dias} {(dias == 1 ? "día" : "días")} hasta el día {DIA_TOPE} ({tope:dd/MM/yyyy}): pasado ese día, la factura de los albaranes de {NombreMes(mes)} sale fuera del plazo legal (RD 1619/2012, art. 11).";
            }
            if (dias == 0)
            {
                return $"Hoy, día {DIA_TOPE}, es el ÚLTIMO DÍA para facturar los albaranes de {NombreMes(mes)}: a partir de mañana la factura sale fuera del plazo legal (RD 1619/2012, art. 11).";
            }
            return $"El día {DIA_TOPE} ({tope:dd/MM/yyyy}) ya ha pasado: la factura de los albaranes de {NombreMes(mes)} sale fuera del plazo legal (RD 1619/2012, art. 11).";
        }

        public static string NombreMes(DateTime mes) => mes.ToString("MMMM 'de' yyyy", ES);

        /// <summary>El motivo con el que sale en «Saltados» del fin de mes.</summary>
        public static string MotivoSalto(RetencionFinDeMes retencion)
            => $"Retenido por {SinDominio(retencion?.Usuario)} hasta el {FechaTope(retencion?.Mes ?? DateTime.Today):dd/MM}: {retencion?.Motivo?.Trim()}";

        public static string SinDominio(string usuario)
        {
            string u = (usuario ?? string.Empty).Trim();
            int barra = u.LastIndexOf('\\');
            return barra >= 0 ? u.Substring(barra + 1) : u;
        }

        /// <summary>
        /// Error al retener (o null): el mes no puede ser futuro ni tener el tope ya pasado (para entonces hay que facturar), y el
        /// motivo es obligatorio.
        /// </summary>
        public static string MotivoNoSePuedeRetener(DateTime hoy, DateTime mes, string motivo)
        {
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return "Indique el motivo de la retención.";
            }
            if (PrimerDiaDelMes(mes) > PrimerDiaDelMes(hoy))
            {
                return $"No se pueden retener albaranes de un mes que no ha empezado ({NombreMes(mes)}).";
            }
            if (DiasHastaTope(hoy, mes) < 0)
            {
                return $"El tope para retener los albaranes de {NombreMes(mes)} era el {FechaTope(mes):dd/MM/yyyy}: ya hay que facturarlos.";
            }
            return null;
        }

        /// <summary>
        /// Quién puede retener (o levantar) los albaranes de un cliente: Facturación, Administración, Dirección e Informática
        /// (<paramref name="esOficina"/>), el vendedor del cliente (el de alguno de sus contactos) o su jefe de ventas (alguien
        /// de su equipo lleva el cliente; el equipo sale de EquiposVenta como en Nesto#458).
        /// </summary>
        public static bool PuedeRetener(bool esOficina, string vendedorUsuario, IEnumerable<string> equipoUsuario, IEnumerable<string> vendedoresCliente)
        {
            if (esOficina)
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(vendedorUsuario))
            {
                return false;
            }
            var conjunto = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { vendedorUsuario.Trim() };
            foreach (string v in equipoUsuario ?? Enumerable.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(v))
                {
                    _ = conjunto.Add(v.Trim());
                }
            }
            return (vendedoresCliente ?? Enumerable.Empty<string>()).Any(v => !string.IsNullOrWhiteSpace(v) && conjunto.Contains(v.Trim()));
        }

        /// <summary>
        /// La retención que aparta un grupo del fin de mes: una viva del cliente para el mes de alguno de los albaranes que entran
        /// (el fin de mes de noviembre lanzado el 1 de diciembre sigue respetando la retención de noviembre). Null si ninguna.
        /// </summary>
        public static RetencionFinDeMes RetencionQueAplica(string empresa, string cliente, IEnumerable<DateTime> fechasAlbaranes, IEnumerable<RetencionFinDeMes> retenciones)
        {
            var meses = new HashSet<DateTime>((fechasAlbaranes ?? Enumerable.Empty<DateTime>()).Select(PrimerDiaDelMes));
            return (retenciones ?? Enumerable.Empty<RetencionFinDeMes>())
                .Where(r => r != null && r.FechaFin == null
                    && string.Equals((r.Empresa ?? string.Empty).Trim(), (empresa ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals((r.Cliente ?? string.Empty).Trim(), (cliente ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                    && meses.Contains(PrimerDiaDelMes(r.Mes)))
                .OrderBy(r => r.Mes)
                .FirstOrDefault();
        }
    }

    public interface IRepositorioRetencionesFinDeMes
    {
        /// <summary>¿Está la tabla dbo.RetencionesFinDeMes?</summary>
        bool TablaExiste();

        /// <summary>Las vivas de la empresa con el mes entre los dos (incluidos). Sin tabla, ninguna. Nunca lanza (ELMAH).</summary>
        IList<RetencionFinDeMes> Vivas(string empresa, DateTime desdeMes, DateTime hastaMes);

        /// <summary>Crea o actualiza (motivo y usuario) la viva del cliente y el mes. Lanza NestoBusinessException sin la tabla.</summary>
        Task Guardar(string empresa, string cliente, DateTime mes, string motivo, string usuario);

        /// <summary>La levanta (UsuarioFin y FechaFin). false si no había ninguna viva. Lanza NestoBusinessException sin la tabla.</summary>
        Task<bool> Levantar(string empresa, string cliente, DateTime mes, string usuario);
    }

    /// <summary>La tabla dbo.RetencionesFinDeMes con su propio contexto (como dbo.ClientesFinDeMes).</summary>
    public class RepositorioRetencionesFinDeMesSql : IRepositorioRetencionesFinDeMes
    {
        internal const string MOTIVO_SIN_TABLA = "Falta la tabla RetencionesFinDeMes (Scripts/Issue1522c_RetencionesFinDeMes.sql): no se puede retener a ningún cliente del fin de mes. Avise a Informática.";

        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.RetencionesFinDeMes', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_VIVAS =
            "SELECT Id, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, CAST(Mes AS datetime) AS Mes, Motivo, Usuario, Fecha, UsuarioFin, FechaFin " +
            "FROM dbo.RetencionesFinDeMes WITH (NOLOCK) WHERE Empresa = @empresa AND FechaFin IS NULL AND Mes >= @desde AND Mes <= @hasta ORDER BY Cliente, Mes";
        internal const string SQL_GUARDAR =
            "UPDATE dbo.RetencionesFinDeMes SET Motivo = @motivo, Usuario = @usuario, Fecha = GETDATE() " +
            "WHERE Empresa = @empresa AND Cliente = @cliente AND Mes = @mes AND FechaFin IS NULL; " +
            "IF @@ROWCOUNT = 0 INSERT INTO dbo.RetencionesFinDeMes (Empresa, Cliente, Mes, Motivo, Usuario) VALUES (@empresa, @cliente, @mes, @motivo, @usuario);";
        internal const string SQL_LEVANTAR =
            "UPDATE dbo.RetencionesFinDeMes SET UsuarioFin = @usuario, FechaFin = GETDATE() " +
            "WHERE Empresa = @empresa AND Cliente = @cliente AND Mes = @mes AND FechaFin IS NULL; SELECT @@ROWCOUNT;";

        private static readonly object candado = new object();
        private static bool existe;
        private static bool avisado;
        private static DateTime ultimaComprobacion = DateTime.MinValue;
        private static readonly TimeSpan cadaCuanto = TimeSpan.FromMinutes(5);
        private readonly Func<NVEntities> crearContexto;

        public RepositorioRetencionesFinDeMesSql(Func<NVEntities> crearContexto = null)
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
                ElmahHelper.Log(new Exception("[Fin de mes, retenciones] " + MOTIVO_SIN_TABLA));
            }
            return ahora;
        }

        public IList<RetencionFinDeMes> Vivas(string empresa, DateTime desdeMes, DateTime hastaMes)
        {
            try
            {
                if (!TablaExiste())
                {
                    return new List<RetencionFinDeMes>();
                }
                using (NVEntities db = crearContexto())
                {
                    return db.Database.SqlQuery<RetencionFinDeMes>(SQL_VIVAS, Empresa(empresa),
                        new SqlParameter("@desde", SqlDbType.Date) { Value = ReglaRetencionFinDeMes.PrimerDiaDelMes(desdeMes) },
                        new SqlParameter("@hasta", SqlDbType.Date) { Value = ReglaRetencionFinDeMes.PrimerDiaDelMes(hastaMes) }).ToList();
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, retenciones] No se han podido leer las retenciones: {ex.Message}", ex));
                return new List<RetencionFinDeMes>();
            }
        }

        public async Task Guardar(string empresa, string cliente, DateTime mes, string motivo, string usuario)
        {
            if (!TablaExiste())
            {
                throw new NestoBusinessException(MOTIVO_SIN_TABLA);
            }
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR, Empresa(empresa), Cliente(cliente), Mes(mes),
                    new SqlParameter("@motivo", SqlDbType.NVarChar, 500) { Value = Recortar(motivo, 500) },
                    Usuario(usuario)).ConfigureAwait(false);
            }
        }

        public async Task<bool> Levantar(string empresa, string cliente, DateTime mes, string usuario)
        {
            if (!TablaExiste())
            {
                throw new NestoBusinessException(MOTIVO_SIN_TABLA);
            }
            using (NVEntities db = crearContexto())
            {
                int filas = await db.Database.SqlQuery<int>(SQL_LEVANTAR, Empresa(empresa), Cliente(cliente), Mes(mes), Usuario(usuario))
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                return filas > 0;
            }
        }

        private static string Recortar(string texto, int maximo)
        {
            string t = (texto ?? string.Empty).Trim();
            return t.Length > maximo ? t.Substring(0, maximo) : t;
        }
        private static SqlParameter Empresa(string empresa)
            => new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() };
        private static SqlParameter Cliente(string cliente)
            => new SqlParameter("@cliente", SqlDbType.Char, 10) { Value = cliente?.Trim() ?? string.Empty };
        private static SqlParameter Mes(DateTime mes)
            => new SqlParameter("@mes", SqlDbType.Date) { Value = ReglaRetencionFinDeMes.PrimerDiaDelMes(mes) };
        private static SqlParameter Usuario(string usuario)
            => new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : Recortar(usuario, 50) };
    }
}
