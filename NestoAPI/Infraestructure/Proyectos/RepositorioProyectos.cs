using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Proyectos
{
    /// <summary>NestoAPI#901: filtro de GET api/Proyectos.</summary>
    public class FiltroProyectos
    {
        public string Empresa { get; set; }
        public bool SoloAbiertos { get; set; }
        public string Tipo { get; set; }
        /// <summary>Texto en código o nombre.</summary>
        public string Filtro { get; set; }
        public string Producto { get; set; }
        public IList<int> Ids { get; set; }
    }

    /// <summary>NestoAPI#901: filtro de GET api/Proyectos/ApuntesPorImputar (ya validado).</summary>
    public class FiltroApuntesProyecto
    {
        public string Empresa { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        /// <summary>Prefijos de cuenta («6», «7», «623»…).</summary>
        public IList<string> Cuentas { get; set; } = new List<string>();
        /// <summary>Número de proveedor (o de cliente) del asiento.</summary>
        public string Tercero { get; set; }
        public string Documento { get; set; }
        public string Texto { get; set; }
        public bool SoloPendientes { get; set; }
        public int Pagina { get; set; }
        public int Tope { get; set; }
    }

    public class LecturaApuntesProyecto
    {
        public List<FilaApunteContable> Apuntes { get; set; } = new List<FilaApunteContable>();
        public List<FilaImputacion> Imputaciones { get; set; } = new List<FilaImputacion>();
        public bool HayMas { get; set; }
    }

    public class ResultadoCrearProyecto
    {
        public bool CodigoRepetido { get; set; }
        public FilaProyecto Proyecto { get; set; }
    }

    public class ResultadoCambioProyecto
    {
        public DecisionCambioProyecto Decision { get; set; }
        public bool CodigoRepetido { get; set; }
    }

    /// <summary>NestoAPI#901: otra persona está repartiendo el mismo apunte a la vez.</summary>
    public class ApunteOcupadoException : Exception
    {
        public ApunteOcupadoException(int numeroOrden) : base($"El apunte {numeroOrden} lo está repartiendo otra persona ahora mismo: vuelva a intentarlo en unos segundos.") { }
    }

    /// <summary>NestoAPI#901: acceso a dbo.Proyectos y dbo.ProyectosImputaciones (fuera del EDMX) y lectura de Contabilidad.</summary>
    public interface IRepositorioProyectos
    {
        Task<bool> TablasExisten();
        Task<List<FilaProyecto>> LeerProyectos(FiltroProyectos filtro);
        Task<FilaProyecto> LeerProyecto(int id);
        Task<List<ResumenImputacionesProyecto>> LeerResumen(IList<int> ids);
        Task<List<FilaImputacion>> LeerImputacionesDeProyectos(IList<int> ids);
        Task<ResultadoCrearProyecto> Crear(FilaProyecto proyecto, string usuario);
        /// <summary>Lee el proyecto bloqueado y cuántas imputaciones tiene, decide con <paramref name="decidir"/> y escribe en la misma transacción.</summary>
        Task<ResultadoCambioProyecto> Cambiar(int id, Func<FilaProyecto, int, DecisionCambioProyecto> decidir, string usuario);
        Task<LecturaApuntesProyecto> LeerApuntesPorImputar(FiltroApuntesProyecto filtro);
        /// <summary>El apunte (null si no existe) y sus imputaciones (con el proyecto).</summary>
        Task<Tuple<FilaApunteContable, List<FilaImputacion>>> LeerApunte(string empresa, int numeroOrden);
        /// <summary>
        /// Con sp_getapplock «ProyectoImputacionApunte:{empresa}:{nº orden}» en una transacción: lee apunte, imputaciones y proyectos
        /// (bloqueados), decide con <paramref name="decidir"/> y, si procede, borra, inserta y deja el rastro. Todo o nada.
        /// </summary>
        Task<DecisionImputaciones> SustituirImputaciones(string empresa, int numeroOrden, IList<int> proyectosPedidos,
            Func<ContextoImputacionApunte, DecisionImputaciones> decidir, string usuario);

        // ---- Corte 2a: ejecuciones (Scripts/Issue901b_ProyectosEjecucion.sql)

        /// <summary>Están las columnas de horas de dbo.Proyectos y la tabla dbo.ProyectosEjecuciones.</summary>
        Task<bool> EjecucionesExisten();
        /// <summary>Las ejecuciones de esos proyectos (vacío sin el script).</summary>
        Task<List<FilaEjecucion>> LeerEjecuciones(IList<int> ids);
        /// <summary>
        /// Con sp_getapplock «ProyectoEjecucion:{id}» en una transacción (una sola conexión): lee el proyecto (UPDLOCK) y sus ejecuciones,
        /// decide y, si procede, INSERTA la ejecución sin asiento (la reserva) con su rastro. Otro a la vez → <see cref="ProyectoOcupadoException"/>.
        /// </summary>
        Task<DecisionEjecucion> ReservarEjecucion(int proyectoId, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario);
        /// <summary>Como <see cref="ReservarEjecucion"/>, leyendo además el apunte y si ya es de otra ejecución; inserta la ejecución adoptada (con su asiento).</summary>
        Task<DecisionEjecucion> AdoptarEjecucion(int proyectoId, int numeroOrden, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario);
        /// <summary>Borra una reserva sin asiento (la contabilización ha fallado), con su rastro.</summary>
        Task BorrarReservaEjecucion(int ejecucionId, string motivo, string usuario);
        /// <summary>Pone el asiento a la reserva y busca su apunte de la 74000005 (devuelve su nº de orden, o null si no lo encuentra).</summary>
        Task<int?> CompletarEjecucion(int ejecucionId, int asiento, string usuario);

        // ---- Corte 2b: concesión (Scripts/Issue901c_ProyectosConcesiones.sql)

        /// <summary>Está dbo.ProyectosConcesiones (y lo del corte 2a).</summary>
        Task<bool> ConcesionesExisten();
        /// <summary>Las concesiones de esos proyectos (vacío sin el script).</summary>
        Task<List<FilaConcesion>> LeerConcesiones(IList<int> ids);
        /// <summary>Los apuntes de la 47080001 con esos expedientes en el documento (los cobros).</summary>
        Task<List<FilaCobroConcesion>> LeerCobrosConcesion(string empresa, IList<string> expedientes);
        /// <summary>Para el ensayo, sin bloquear: proyecto, ejecuciones, concesiones de la empresa y apuntes de la 47080001 al Debe desde <paramref name="desdeApuntes"/>.</summary>
        Task<ContextoConcesion> LeerContextoConcesion(int proyectoId, DateTime desdeApuntes);
        /// <summary>
        /// Con sp_getapplock «ProyectoEjecucion:{id}» (el mismo de las ejecuciones) en una transacción: lee el contexto (proyecto con UPDLOCK),
        /// decide y, si procede, cambia el proyecto e INSERTA la concesión sin asiento (la reserva) con su rastro.
        /// </summary>
        Task<DecisionConcesion> ReservarConcesion(int proyectoId, DateTime desdeApuntes, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario);
        /// <summary>Como <see cref="ReservarConcesion"/>, leyendo además el apunte; inserta la concesión adoptada (con su asiento) y no toca el proyecto.</summary>
        Task<DecisionConcesion> AdoptarConcesion(int proyectoId, int numeroOrden, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario);
        /// <summary>Borra una reserva sin asiento (la contabilización ha fallado), con su rastro.</summary>
        Task BorrarReservaConcesion(int concesionId, string motivo, string usuario);
        /// <summary>Pone el asiento a la reserva y busca su apunte de la 47080001 al Debe (devuelve su nº de orden, o null si no lo encuentra).</summary>
        Task<int?> CompletarConcesion(int concesionId, int asiento, string usuario);

        // ---- Corte 2c: coste de la profesora (Scripts/Issue901d_ProyectosCostesProfesora.sql)

        /// <summary>Están las columnas Profesora y DelegacionProfesora de dbo.Proyectos y dbo.ProyectosCostesProfesora (y lo del corte 2a).</summary>
        Task<bool> CostesProfesoraExisten();
        /// <summary>Los costes de profesora registrados de esos proyectos (vacío sin el script).</summary>
        Task<List<FilaCosteProfesora>> LeerCostesProfesora(IList<int> ids);
        /// <summary>
        /// Para el ensayo, sin bloquear y en UNA ida: los proyectos pedidos (y los de las imputaciones de los apuntes), sus ejecuciones,
        /// los costes registrados de la empresa y el mes, los apuntes de la 64000000/64200000 con documento NOMINA del mes (todas las
        /// delegaciones) más los de <paramref name="ordenesAMano"/>, y sus imputaciones.
        /// </summary>
        Task<ContextoCosteProfesora> LeerContextoCosteProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano);
        /// <summary>
        /// De verdad, en UNA transacción: sp_getapplock «ProyectoCosteProfesora:{empresa}:{aaaamm}» y el de cada apunte leído
        /// («ProyectoImputacionApunte:{empresa}:{nº orden}», el mismo del reparto a mano, por orden), lee el contexto (proyectos con
        /// UPDLOCK), decide y, si procede, aplica los repartos, borra los costes sustituidos e inserta los nuevos, con su rastro.
        /// </summary>
        Task<DecisionCosteProfesora> ImputarCostesProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano,
            Func<ContextoCosteProfesora, DecisionCosteProfesora> decidir, string usuario);
    }

    /// <summary>NestoAPI#901 corte 2a: otra persona está contabilizando horas del mismo proyecto a la vez.</summary>
    public class ProyectoOcupadoException : Exception
    {
        public ProyectoOcupadoException(int proyectoId) : base($"Otra persona está contabilizando horas del proyecto {proyectoId} ahora mismo: vuelva a intentarlo en unos segundos.") { }
    }

    public partial class RepositorioProyectos : IRepositorioProyectos
    {
        private const string NOMBRE_APLICACION = "NestoAPI Proyectos";
        internal const string TABLA_RASTRO_PROYECTO = "Proyecto";
        internal const string TABLA_RASTRO_IMPUTACION = "ProyectoImputacion";
        internal const string TABLA_RASTRO_EJECUCION = "ProyectoEjecucion";

        /// <summary>Corte 2a: columnas de horas de dbo.Proyectos y dbo.ProyectosEjecuciones (Scripts/Issue901b). Sin ellas, todo como en el corte 1.</summary>
        internal const string SQL_CORTE_2A = "SELECT CASE WHEN COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL " +
            "AND COL_LENGTH(N'dbo.Proyectos', N'SesionesTotales') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'Delegacion') IS NOT NULL " +
            "AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL THEN 1 ELSE 0 END";

        internal const string COLUMNAS_PROYECTO_HORAS = ", p.HorasTotales, p.SesionesTotales, p.Delegacion";

        internal const string COLUMNAS_EJECUCION = "e.Id, e.ProyectoId, e.Empresa, e.Fecha, e.Horas, e.Sesiones, e.Importe, e.Documento, e.Concepto, e.Asiento, " +
            "e.NumeroOrdenApunteIngreso, e.Origen, e.Usuario, e.FechaAlta";

        internal const string SQL_TABLAS = "SELECT CASE WHEN OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosImputaciones', N'U') IS NOT NULL THEN 1 ELSE 0 END";

        internal const string COLUMNAS_PROYECTO = "p.Id, p.Empresa, p.Codigo, p.Nombre, p.Tipo, p.FechaDesde, p.FechaHasta, p.Estado, p.Producto, p.EventoId, " +
            "p.PresupuestoIngresos, p.PresupuestoGastos, p.Comentarios, p.Usuario, p.FechaAlta, p.UsuarioModificacion, p.FechaModificacion";

        internal const string COLUMNAS_IMPUTACION = "pi.Id, pi.ProyectoId, pi.Empresa, pi.NumeroOrdenApunte, pi.Importe, pi.Cuenta, pi.NombreCuenta, pi.FechaApunte, " +
            "pi.Concepto, pi.Documento, pi.Asiento, pi.Debe, pi.Haber, pi.Tercero, pi.TipoTercero, pi.NombreTercero, pi.Comentario, pi.Usuario, pi.Fecha, " +
            "p.Codigo AS CodigoProyecto, p.Nombre AS NombreProyecto, p.Estado AS EstadoProyecto";

        /// <summary>
        /// El apunte con el nombre de la cuenta y el tercero del asiento: el primer ExtractoProveedor o ExtractoCliente del MISMO asiento
        /// (en la 7xx primero el cliente, en las demás el proveedor). Sin asiento, sin tercero.
        /// </summary>
        internal const string SQL_APUNTE_DESDE = @"
FROM dbo.Contabilidad c {0}
LEFT JOIN dbo.PlanCuentas pc WITH (NOLOCK) ON pc.Empresa = c.Empresa AND pc.[Nº Cuenta] = c.[Nº Cuenta]
OUTER APPLY (
    SELECT TOP 1 x.Tercero, x.TipoTercero, x.NombreTercero FROM (
        SELECT * FROM (SELECT TOP 1 ep.Número AS Tercero, N'Proveedor' AS TipoTercero, pr.Nombre AS NombreTercero
            FROM dbo.ExtractoProveedor ep WITH (NOLOCK)
            LEFT JOIN dbo.Proveedores pr WITH (NOLOCK) ON pr.Empresa = ep.Empresa AND pr.Número = ep.Número AND pr.Contacto = ep.Contacto
            WHERE c.Asiento IS NOT NULL AND ep.Empresa = c.Empresa AND ep.Asiento = c.Asiento ORDER BY ep.NºOrden) a
        UNION ALL
        SELECT * FROM (SELECT TOP 1 ec.Número AS Tercero, N'Cliente' AS TipoTercero, cl.Nombre AS NombreTercero
            FROM dbo.ExtractoCliente ec WITH (NOLOCK)
            LEFT JOIN dbo.Clientes cl WITH (NOLOCK) ON cl.Empresa = ec.Empresa AND cl.[Nº Cliente] = ec.Número AND cl.Contacto = ec.Contacto
            WHERE c.Asiento IS NOT NULL AND ec.Empresa = c.Empresa AND ec.Asiento = c.Asiento ORDER BY ec.[Nº Orden]) b
    ) x
    ORDER BY CASE WHEN x.TipoTercero = CASE WHEN c.[Nº Cuenta] LIKE '7%' THEN N'Cliente' ELSE N'Proveedor' END THEN 0 ELSE 1 END
) t";

        internal const string SQL_APUNTE_COLUMNAS = "c.Empresa, c.[Nº Orden] AS NumeroOrden, c.[Nº Cuenta] AS Cuenta, pc.Concepto AS NombreCuenta, c.Fecha, " +
            "c.Concepto, c.[Nº Documento] AS Documento, c.Asiento, c.Diario, c.Debe, c.Haber, t.Tercero, t.TipoTercero, t.NombreTercero";

        /// <summary>Una sola ida y vuelta: la página de apuntes (topada) y las imputaciones de esos apuntes.</summary>
        internal static string SqlApuntesPorImputar(int numeroCuentas) => @"
SET NOCOUNT ON;
CREATE TABLE #a (Empresa char(3) NOT NULL, NumeroOrden int NOT NULL, Cuenta char(10) NULL, NombreCuenta char(75) NULL, Fecha datetime NOT NULL,
    Concepto char(50) NULL, Documento char(10) NULL, Asiento int NULL, Diario char(10) NULL, Debe money NOT NULL, Haber money NOT NULL,
    Tercero char(10) NULL, TipoTercero nvarchar(10) NULL, NombreTercero char(50) NULL, Imputado decimal(18,2) NOT NULL);
INSERT INTO #a
SELECT " + SQL_APUNTE_COLUMNAS + @", ISNULL(i.Imputado, 0)
" + string.Format(CultureInfo.InvariantCulture, SQL_APUNTE_DESDE, "WITH (NOLOCK)") + @"
OUTER APPLY (SELECT SUM(pi.Importe) AS Imputado FROM dbo.ProyectosImputaciones pi WITH (NOLOCK)
             WHERE pi.Empresa = c.Empresa AND pi.NumeroOrdenApunte = c.[Nº Orden]) i
WHERE c.Empresa = @empresa AND c.Fecha >= @desde AND c.Fecha < @hasta
  AND (" + string.Join(" OR ", Enumerable.Range(0, Math.Max(1, numeroCuentas)).Select(n => $"c.[Nº Cuenta] LIKE @cuenta{n}")) + @")
  AND (@documento IS NULL OR c.[Nº Documento] LIKE @documento)
  AND (@texto IS NULL OR c.Concepto LIKE @texto)
  AND (@tercero IS NULL
       OR EXISTS (SELECT 1 FROM dbo.ExtractoProveedor ep2 WITH (NOLOCK) WHERE ep2.Empresa = c.Empresa AND ep2.Asiento = c.Asiento AND ep2.Número = @tercero)
       OR EXISTS (SELECT 1 FROM dbo.ExtractoCliente ec2 WITH (NOLOCK) WHERE ec2.Empresa = c.Empresa AND ec2.Asiento = c.Asiento AND ec2.Número = @tercero))
  AND (@soloPendientes = 0 OR ABS(c.Debe - c.Haber) - ISNULL(i.Imputado, 0) > 0.01)
ORDER BY c.Fecha DESC, c.[Nº Orden] DESC
OFFSET @saltar ROWS FETCH NEXT @filas ROWS ONLY;
SELECT * FROM #a ORDER BY Fecha DESC, NumeroOrden DESC;
SELECT " + COLUMNAS_IMPUTACION + @"
FROM dbo.ProyectosImputaciones pi WITH (NOLOCK)
JOIN #a ON #a.Empresa = pi.Empresa AND #a.NumeroOrden = pi.NumeroOrdenApunte
JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pi.ProyectoId
ORDER BY pi.NumeroOrdenApunte, p.Codigo;
DROP TABLE #a;";

        private static readonly object bloqueo = new object();
        private static DateTime tablasComprobadasHasta = DateTime.MinValue;

        private readonly string cadenaConexion;

        public RepositorioProyectos(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = cadenaConexion;
        }

        public static RepositorioProyectos DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioProyectos(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        private async Task<SqlConnection> Abrir()
        {
            var conexion = new SqlConnection(cadenaConexion);
            await conexion.OpenAsync().ConfigureAwait(false);
            return conexion;
        }

        public async Task<bool> TablasExisten()
        {
            lock (bloqueo)
            {
                if (DateTime.Now < tablasComprobadasHasta)
                {
                    return true;
                }
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (var comando = new SqlCommand(SQL_TABLAS, conexion))
            {
                bool hay = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) == 1;
                if (hay)
                {
                    lock (bloqueo)
                    {
                        tablasComprobadasHasta = DateTime.Now.AddMinutes(10);
                    }
                }
                return hay;
            }
        }

        private static DateTime corte2aComprobadoHasta = DateTime.MinValue;

        /// <summary>Corte 2a: si están las columnas de horas y la tabla de ejecuciones (lo positivo se recuerda 10 minutos).</summary>
        private static async Task<bool> HayCorte2a(SqlConnection conexion, SqlTransaction transaccion)
        {
            lock (bloqueo)
            {
                if (DateTime.Now < corte2aComprobadoHasta)
                {
                    return true;
                }
            }
            using (var comando = new SqlCommand(SQL_CORTE_2A, conexion, transaccion))
            {
                bool hay = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) == 1;
                if (hay)
                {
                    lock (bloqueo)
                    {
                        corte2aComprobadoHasta = DateTime.Now.AddMinutes(10);
                    }
                }
                return hay;
            }
        }

        private static async Task<string> ColumnasProyecto(SqlConnection conexion, SqlTransaction transaccion) =>
            COLUMNAS_PROYECTO + (await HayCorte2a(conexion, transaccion).ConfigureAwait(false) ? COLUMNAS_PROYECTO_HORAS : string.Empty)
            + (await HayCorte2c(conexion, transaccion).ConfigureAwait(false) ? COLUMNAS_PROYECTO_PROFESORA : string.Empty);

        // ------------------------------------------------------------------ Proyectos

        public async Task<List<FilaProyecto>> LeerProyectos(FiltroProyectos filtro)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await LeerProyectos(conexion, filtro).ConfigureAwait(false);
            }
        }

        private async Task<List<FilaProyecto>> LeerProyectos(SqlConnection conexion, FiltroProyectos filtro)
        {
            string columnas = await ColumnasProyecto(conexion, null).ConfigureAwait(false);
            var sql = new System.Text.StringBuilder($"SELECT TOP 500 {columnas} FROM dbo.Proyectos p WITH (NOLOCK) WHERE p.Empresa = @empresa");
            var parametros = new List<SqlParameter> { new SqlParameter("@empresa", filtro.Empresa ?? Models.Constantes.Empresas.EMPRESA_POR_DEFECTO) };
            if (filtro.SoloAbiertos)
            {
                sql.Append(" AND p.Estado = N'Abierto'");
            }
            if (!string.IsNullOrWhiteSpace(filtro.Tipo))
            {
                sql.Append(" AND p.Tipo = @tipo");
                parametros.Add(new SqlParameter("@tipo", SqlDbType.NVarChar, 20) { Value = filtro.Tipo });
            }
            if (!string.IsNullOrWhiteSpace(filtro.Filtro))
            {
                sql.Append(" AND (p.Codigo LIKE @filtro OR p.Nombre LIKE @filtro)");
                parametros.Add(new SqlParameter("@filtro", SqlDbType.NVarChar, 120) { Value = "%" + Like(filtro.Filtro.Trim()) + "%" });
            }
            if (!string.IsNullOrWhiteSpace(filtro.Producto))
            {
                sql.Append(" AND p.Producto = @producto");
                parametros.Add(new SqlParameter("@producto", SqlDbType.NVarChar, 15) { Value = filtro.Producto.Trim() });
            }
            if (filtro.Ids != null && filtro.Ids.Count > 0)
            {
                sql.Append(" AND p.Id IN (" + string.Join(",", filtro.Ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ")");
            }
            sql.Append(" ORDER BY p.FechaDesde DESC, p.Codigo");
            using (var comando = new SqlCommand(sql.ToString(), conexion))
            {
                comando.Parameters.AddRange(parametros.ToArray());
                return await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false);
            }
        }

        public async Task<FilaProyecto> LeerProyecto(int id)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                string columnas = await ColumnasProyecto(conexion, null).ConfigureAwait(false);
                using (var comando = new SqlCommand($"SELECT {columnas} FROM dbo.Proyectos p WITH (NOLOCK) WHERE p.Id = @id", conexion))
                {
                    comando.Parameters.AddWithValue("@id", id);
                    return (await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false)).FirstOrDefault();
                }
            }
        }

        public async Task<List<ResumenImputacionesProyecto>> LeerResumen(IList<int> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<ResumenImputacionesProyecto>();
            }
            string sql = "SELECT pi.ProyectoId, pi.Cuenta, CASE WHEN pi.Debe >= pi.Haber THEN 1 ELSE -1 END AS Lado, SUM(pi.Importe) AS Importe, COUNT(*) AS Numero " +
                "FROM dbo.ProyectosImputaciones pi WITH (NOLOCK) WHERE pi.ProyectoId IN (" + string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ") " +
                "GROUP BY pi.ProyectoId, pi.Cuenta, CASE WHEN pi.Debe >= pi.Haber THEN 1 ELSE -1 END";
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (var comando = new SqlCommand(sql, conexion))
            {
                return await LeerLista(comando, r => new ResumenImputacionesProyecto
                {
                    ProyectoId = r.GetInt32(0),
                    Cuenta = Texto(r, "Cuenta"),
                    Lado = r.GetInt32(2),
                    Importe = r.GetDecimal(3),
                    Numero = r.GetInt32(4)
                }).ConfigureAwait(false);
            }
        }

        public async Task<List<FilaImputacion>> LeerImputacionesDeProyectos(IList<int> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<FilaImputacion>();
            }
            string sql = $"SELECT {COLUMNAS_IMPUTACION} FROM dbo.ProyectosImputaciones pi WITH (NOLOCK) JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pi.ProyectoId " +
                "WHERE pi.ProyectoId IN (" + string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ") ORDER BY pi.FechaApunte, pi.NumeroOrdenApunte";
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (var comando = new SqlCommand(sql, conexion))
            {
                return await LeerLista(comando, LeerFilaImputacion).ConfigureAwait(false);
            }
        }

        public async Task<ResultadoCrearProyecto> Crear(FilaProyecto proyecto, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    bool horas = await HayCorte2a(conexion, transaccion).ConfigureAwait(false);
                    bool profesora = horas && await HayCorte2c(conexion, transaccion).ConfigureAwait(false);
                    string sql = @"INSERT INTO dbo.Proyectos (Empresa, Codigo, Nombre, Tipo, FechaDesde, FechaHasta, Estado, Producto, EventoId,
    PresupuestoIngresos, PresupuestoGastos, Comentarios, Usuario, FechaAlta" + (horas ? ", HorasTotales, SesionesTotales, Delegacion" : string.Empty) +
                        (profesora ? ", Profesora, DelegacionProfesora" : string.Empty) + @")
VALUES (@empresa, @codigo, @nombre, @tipo, @desde, @hasta, N'Abierto', @producto, @evento, @presIngresos, @presGastos, @comentarios, @usuario, GETDATE()" +
                        (horas ? ", @horasTotales, @sesionesTotales, @delegacion" : string.Empty) + (profesora ? ", @profesora, @delegacionProfesora" : string.Empty) + @");
SELECT CAST(SCOPE_IDENTITY() AS int);";
                    int id;
                    using (var comando = new SqlCommand(sql, conexion, transaccion))
                    {
                        ParametrosProyecto(comando, proyecto, usuario);
                        if (horas)
                        {
                            ParametrosHoras(comando, proyecto);
                        }
                        if (profesora)
                        {
                            ParametrosProfesora(comando, proyecto);
                        }
                        id = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                    }
                    FilaProyecto creado = proyecto.Copia();
                    if (!horas)
                    {
                        creado.HorasTotales = null;
                        creado.SesionesTotales = null;
                        creado.Delegacion = null;
                    }
                    if (!profesora)
                    {
                        creado.Profesora = null;
                        creado.DelegacionProfesora = null;
                    }
                    creado.Id = id;
                    creado.Estado = ReglasProyectos.ESTADO_ABIERTO;
                    creado.Usuario = usuario;
                    creado.FechaAlta = DateTime.Now;
                    await Rastro(conexion, transaccion, TABLA_RASTRO_PROYECTO, "(nuevo)", JsonConvert.SerializeObject(creado), usuario).ConfigureAwait(false);
                    transaccion.Commit();
                    return new ResultadoCrearProyecto { Proyecto = creado };
                }
                catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                {
                    Deshacer(transaccion);
                    return new ResultadoCrearProyecto { CodigoRepetido = true };
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        public async Task<ResultadoCambioProyecto> Cambiar(int id, Func<FilaProyecto, int, DecisionCambioProyecto> decidir, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    FilaProyecto actual;
                    bool horas = await HayCorte2a(conexion, transaccion).ConfigureAwait(false);
                    bool profesora = horas && await HayCorte2c(conexion, transaccion).ConfigureAwait(false);
                    string columnas = COLUMNAS_PROYECTO + (horas ? COLUMNAS_PROYECTO_HORAS : string.Empty) + (profesora ? COLUMNAS_PROYECTO_PROFESORA : string.Empty);
                    using (var comando = new SqlCommand($"SELECT {columnas} FROM dbo.Proyectos p WITH (UPDLOCK, HOLDLOCK) WHERE p.Id = @id", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@id", id);
                        actual = (await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false)).FirstOrDefault();
                    }
                    int imputaciones = 0;
                    if (actual != null)
                    {
                        using (var comando = new SqlCommand("SELECT COUNT(*) FROM dbo.ProyectosImputaciones WITH (HOLDLOCK) WHERE ProyectoId = @id", conexion, transaccion))
                        {
                            comando.Parameters.AddWithValue("@id", id);
                            imputaciones = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                        }
                    }
                    DecisionCambioProyecto decision = decidir(actual, imputaciones);
                    if (decision.Error != null || decision.SinCambios)
                    {
                        transaccion.Rollback();
                        if (decision.Nuevo == null && decision.Error == null)
                        {
                            decision.Nuevo = actual;
                        }
                        return new ResultadoCambioProyecto { Decision = decision };
                    }
                    if (decision.Borrar)
                    {
                        using (var comando = new SqlCommand("DELETE FROM dbo.Proyectos WHERE Id = @id", conexion, transaccion))
                        {
                            comando.Parameters.AddWithValue("@id", id);
                            await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                        await Rastro(conexion, transaccion, TABLA_RASTRO_PROYECTO, JsonConvert.SerializeObject(actual), "(borrado)", usuario).ConfigureAwait(false);
                    }
                    else
                    {
                        string sql = @"UPDATE dbo.Proyectos SET Codigo = @codigo, Nombre = @nombre, Tipo = @tipo, FechaDesde = @desde, FechaHasta = @hasta,
    Estado = @estado, Producto = @producto, EventoId = @evento, PresupuestoIngresos = @presIngresos, PresupuestoGastos = @presGastos,
    Comentarios = @comentarios, UsuarioModificacion = @usuario, FechaModificacion = GETDATE()" +
                            (horas ? ", HorasTotales = @horasTotales, SesionesTotales = @sesionesTotales, Delegacion = @delegacion" : string.Empty) +
                            (profesora ? ", Profesora = @profesora, DelegacionProfesora = @delegacionProfesora" : string.Empty) + @"
WHERE Id = @id";
                        using (var comando = new SqlCommand(sql, conexion, transaccion))
                        {
                            ParametrosProyecto(comando, decision.Nuevo, usuario);
                            if (horas)
                            {
                                ParametrosHoras(comando, decision.Nuevo);
                            }
                            if (profesora)
                            {
                                ParametrosProfesora(comando, decision.Nuevo);
                            }
                            comando.Parameters.Add(new SqlParameter("@estado", SqlDbType.NVarChar, 10) { Value = decision.Nuevo.Estado });
                            comando.Parameters.AddWithValue("@id", id);
                            await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                        decision.Nuevo.UsuarioModificacion = usuario;
                        decision.Nuevo.FechaModificacion = DateTime.Now;
                        await Rastro(conexion, transaccion, TABLA_RASTRO_PROYECTO, JsonConvert.SerializeObject(actual), JsonConvert.SerializeObject(decision.Nuevo), usuario)
                            .ConfigureAwait(false);
                    }
                    transaccion.Commit();
                    return new ResultadoCambioProyecto { Decision = decision };
                }
                catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                {
                    Deshacer(transaccion);
                    return new ResultadoCambioProyecto { CodigoRepetido = true };
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        private static void ParametrosProyecto(SqlCommand comando, FilaProyecto p, string usuario)
        {
            comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = p.Empresa });
            comando.Parameters.Add(new SqlParameter("@codigo", SqlDbType.NVarChar, 20) { Value = p.Codigo });
            comando.Parameters.Add(new SqlParameter("@nombre", SqlDbType.NVarChar, 100) { Value = p.Nombre });
            comando.Parameters.Add(new SqlParameter("@tipo", SqlDbType.NVarChar, 20) { Value = p.Tipo });
            comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.Date) { Value = p.FechaDesde.Date });
            comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.Date) { Value = (object)p.FechaHasta?.Date ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@producto", SqlDbType.NVarChar, 15) { Value = (object)p.Producto ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@evento", SqlDbType.Int) { Value = (object)p.EventoId ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@presIngresos", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = (object)p.PresupuestoIngresos ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@presGastos", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = (object)p.PresupuestoGastos ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@comentarios", SqlDbType.NVarChar, 1000) { Value = (object)p.Comentarios ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = usuario ?? string.Empty });
        }

        private static void ParametrosHoras(SqlCommand comando, FilaProyecto p)
        {
            comando.Parameters.Add(new SqlParameter("@horasTotales", SqlDbType.Decimal) { Precision = 9, Scale = 2, Value = (object)p.HorasTotales ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@sesionesTotales", SqlDbType.Int) { Value = (object)p.SesionesTotales ?? DBNull.Value });
            comando.Parameters.Add(new SqlParameter("@delegacion", SqlDbType.NVarChar, 3) { Value = (object)p.Delegacion ?? DBNull.Value });
        }

        private static void ParametrosProfesora(SqlCommand comando, FilaProyecto p)
        {
            comando.Parameters.Add(new SqlParameter("@profesora", SqlDbType.NVarChar, ReglasProyectos.LONGITUD_PROFESORA)
            { Value = string.IsNullOrEmpty(p.Profesora) ? (object)DBNull.Value : p.Profesora });
            comando.Parameters.Add(new SqlParameter("@delegacionProfesora", SqlDbType.NVarChar, 3)
            { Value = string.IsNullOrEmpty(p.DelegacionProfesora) ? (object)DBNull.Value : p.DelegacionProfesora });
        }

        // ------------------------------------------------------------------ Ejecuciones (corte 2a)

        public async Task<bool> EjecucionesExisten()
        {
            if (!await TablasExisten().ConfigureAwait(false))
            {
                return false;
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await HayCorte2a(conexion, null).ConfigureAwait(false);
            }
        }

        public async Task<List<FilaEjecucion>> LeerEjecuciones(IList<int> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<FilaEjecucion>();
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                if (!await HayCorte2a(conexion, null).ConfigureAwait(false))
                {
                    return new List<FilaEjecucion>();
                }
                string sql = $"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH (NOLOCK) WHERE e.ProyectoId IN (" +
                    string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ") ORDER BY e.ProyectoId, e.Fecha, e.Id";
                using (var comando = new SqlCommand(sql, conexion))
                {
                    return await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false);
                }
            }
        }

        /// <summary>sp_getapplock por proyecto (dueño la transacción: se suelta al confirmar o deshacer).</summary>
        private static async Task BloquearProyecto(SqlConnection conexion, SqlTransaction transaccion, int proyectoId)
        {
            using (var comando = new SqlCommand("DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
                "@LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;", conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = $"ProyectoEjecucion:{proyectoId}" });
                int r = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (r < 0)
                {
                    throw new ProyectoOcupadoException(proyectoId);
                }
            }
        }

        private static async Task<ContextoEjecucion> LeerContextoBloqueado(SqlConnection conexion, SqlTransaction transaccion, int proyectoId)
        {
            await BloquearProyecto(conexion, transaccion, proyectoId).ConfigureAwait(false);
            var contexto = new ContextoEjecucion();
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_PROYECTO}{COLUMNAS_PROYECTO_HORAS} FROM dbo.Proyectos p WITH (UPDLOCK, HOLDLOCK) WHERE p.Id = @id", conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@id", proyectoId);
                contexto.Proyecto = (await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false)).FirstOrDefault();
            }
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH (HOLDLOCK) WHERE e.ProyectoId = @id ORDER BY e.Fecha, e.Id", conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@id", proyectoId);
                contexto.Ejecuciones = await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false);
            }
            return contexto;
        }

        public Task<DecisionEjecucion> ReservarEjecucion(int proyectoId, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario) =>
            DecidirEInsertarEjecucion(proyectoId, null, decidir, usuario);

        public Task<DecisionEjecucion> AdoptarEjecucion(int proyectoId, int numeroOrden, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario) =>
            DecidirEInsertarEjecucion(proyectoId, numeroOrden, decidir, usuario);

        private async Task<DecisionEjecucion> DecidirEInsertarEjecucion(int proyectoId, int? numeroOrdenAdoptar, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario)
        {
            // UNA conexión y UNA transacción (nada de TransactionScope: MSDTC está deshabilitado en producción).
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    ContextoEjecucion contexto = await LeerContextoBloqueado(conexion, transaccion, proyectoId).ConfigureAwait(false);
                    if (numeroOrdenAdoptar.HasValue && contexto.Proyecto != null)
                    {
                        string empresa = contexto.Proyecto.Empresa?.Trim();
                        contexto.Apunte = await LeerApunte(conexion, transaccion, empresa, numeroOrdenAdoptar.Value, string.Empty).ConfigureAwait(false);
                        using (var comando = new SqlCommand($"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH (UPDLOCK, HOLDLOCK) " +
                            "WHERE e.Empresa = @empresa AND e.NumeroOrdenApunteIngreso = @orden", conexion, transaccion))
                        {
                            comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                            comando.Parameters.AddWithValue("@orden", numeroOrdenAdoptar.Value);
                            contexto.EjecucionDelApunte = (await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false)).FirstOrDefault();
                        }
                    }
                    DecisionEjecucion decision = decidir(contexto);
                    if (decision.Error != null || decision.Nueva == null)
                    {
                        transaccion.Rollback();
                        return decision;
                    }
                    decision.Nueva.Id = await InsertarEjecucion(conexion, transaccion, decision.Nueva).ConfigureAwait(false);
                    await Rastro(conexion, transaccion, TABLA_RASTRO_EJECUCION, "(nueva)", JsonConvert.SerializeObject(decision.Nueva), usuario).ConfigureAwait(false);
                    transaccion.Commit();
                    return decision;
                }
                catch (SqlException ex) when ((ex.Number == 2601 || ex.Number == 2627) && numeroOrdenAdoptar.HasValue)
                {
                    Deshacer(transaccion);
                    return new DecisionEjecucion { Error = ErrorProyecto.Conflicto("APUNTE_YA_ADOPTADO", $"El apunte {numeroOrdenAdoptar} ya es de otra ejecución.") };
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        private static async Task<int> InsertarEjecucion(SqlConnection conexion, SqlTransaction transaccion, FilaEjecucion e)
        {
            const string sql = @"INSERT INTO dbo.ProyectosEjecuciones (ProyectoId, Empresa, Fecha, Horas, Sesiones, Importe, Documento, Concepto, Asiento,
    NumeroOrdenApunteIngreso, Origen, Usuario, FechaAlta)
VALUES (@proyecto, @empresa, @fecha, @horas, @sesiones, @importe, @documento, @concepto, @asiento, @orden, @origen, @usuario, @fechaAlta);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@proyecto", e.ProyectoId);
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = e.Empresa });
                comando.Parameters.Add(new SqlParameter("@fecha", SqlDbType.Date) { Value = e.Fecha.Date });
                comando.Parameters.Add(new SqlParameter("@horas", SqlDbType.Decimal) { Precision = 9, Scale = 2, Value = e.Horas });
                comando.Parameters.Add(new SqlParameter("@sesiones", SqlDbType.Int) { Value = (object)e.Sesiones ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@importe", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = e.Importe });
                comando.Parameters.Add(new SqlParameter("@documento", SqlDbType.NVarChar, 10) { Value = (object)e.Documento ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@concepto", SqlDbType.NVarChar, 50) { Value = (object)e.Concepto ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@asiento", SqlDbType.Int) { Value = (object)e.Asiento ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@orden", SqlDbType.Int) { Value = (object)e.NumeroOrdenApunteIngreso ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@origen", SqlDbType.NVarChar, 15) { Value = e.Origen });
                comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = e.Usuario ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@fechaAlta", SqlDbType.DateTime) { Value = e.FechaAlta == default ? DateTime.Now : e.FechaAlta });
                return Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }

        public async Task BorrarReservaEjecucion(int ejecucionId, string motivo, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    FilaEjecucion fila;
                    using (var comando = new SqlCommand($"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH (UPDLOCK, HOLDLOCK) WHERE e.Id = @id", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@id", ejecucionId);
                        fila = (await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false)).FirstOrDefault();
                    }
                    if (fila == null || fila.Asiento.HasValue)
                    {
                        // Ya no está, o ya tiene asiento: no se borra nada.
                        transaccion.Rollback();
                        return;
                    }
                    using (var comando = new SqlCommand("DELETE FROM dbo.ProyectosEjecuciones WHERE Id = @id AND Asiento IS NULL", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@id", ejecucionId);
                        await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    await Rastro(conexion, transaccion, TABLA_RASTRO_EJECUCION, JsonConvert.SerializeObject(fila), "(borrada: " + motivo + ")", usuario).ConfigureAwait(false);
                    transaccion.Commit();
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        public async Task<int?> CompletarEjecucion(int ejecucionId, int asiento, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    FilaEjecucion fila;
                    using (var comando = new SqlCommand($"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH (UPDLOCK, HOLDLOCK) WHERE e.Id = @id", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@id", ejecucionId);
                        fila = (await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false)).FirstOrDefault();
                    }
                    if (fila == null)
                    {
                        throw new InvalidOperationException($"No está la ejecución {ejecucionId} para ponerle el asiento {asiento}.");
                    }
                    int? orden;
                    using (var comando = new SqlCommand(@"SELECT TOP 1 c.[Nº Orden] FROM dbo.Contabilidad c
WHERE c.Empresa = @empresa AND c.Asiento = @asiento AND c.[Nº Cuenta] = @cuenta AND c.Haber = @importe AND c.Debe = 0
  AND c.Fecha >= @fecha AND c.Fecha < DATEADD(DAY, 1, @fecha)
  AND NOT EXISTS (SELECT 1 FROM dbo.ProyectosEjecuciones x WHERE x.Empresa = c.Empresa AND x.NumeroOrdenApunteIngreso = c.[Nº Orden])
ORDER BY c.[Nº Orden]", conexion, transaccion))
                    {
                        comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = fila.Empresa });
                        comando.Parameters.AddWithValue("@asiento", asiento);
                        comando.Parameters.Add(new SqlParameter("@cuenta", SqlDbType.VarChar, 10) { Value = ReglaEjecucionProyecto.CUENTA_INGRESO_SUBVENCION });
                        comando.Parameters.Add(new SqlParameter("@importe", SqlDbType.Money) { Value = fila.Importe });
                        comando.Parameters.Add(new SqlParameter("@fecha", SqlDbType.DateTime) { Value = fila.Fecha.Date });
                        object valor = await comando.ExecuteScalarAsync().ConfigureAwait(false);
                        orden = valor == null || valor == DBNull.Value ? (int?)null : Convert.ToInt32(valor, CultureInfo.InvariantCulture);
                    }
                    using (var comando = new SqlCommand("UPDATE dbo.ProyectosEjecuciones SET Asiento = @asiento, NumeroOrdenApunteIngreso = @orden WHERE Id = @id", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@asiento", asiento);
                        comando.Parameters.Add(new SqlParameter("@orden", SqlDbType.Int) { Value = (object)orden ?? DBNull.Value });
                        comando.Parameters.AddWithValue("@id", ejecucionId);
                        await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    string anterior = JsonConvert.SerializeObject(fila);
                    fila.Asiento = asiento;
                    fila.NumeroOrdenApunteIngreso = orden;
                    await Rastro(conexion, transaccion, TABLA_RASTRO_EJECUCION, anterior, JsonConvert.SerializeObject(fila), usuario).ConfigureAwait(false);
                    transaccion.Commit();
                    return orden;
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        // ------------------------------------------------------------------ Apuntes

        public async Task<LecturaApuntesProyecto> LeerApuntesPorImputar(FiltroApuntesProyecto filtro)
        {
            var lectura = new LecturaApuntesProyecto();
            List<string> cuentas = filtro.Cuentas.Count > 0 ? filtro.Cuentas.ToList() : new List<string> { "6", "7" };
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (var comando = new SqlCommand(SqlApuntesPorImputar(cuentas.Count), conexion) { CommandTimeout = 60 })
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = filtro.Empresa });
                comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = filtro.Desde.Date });
                comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.DateTime) { Value = filtro.Hasta.Date.AddDays(1) });
                for (int n = 0; n < cuentas.Count; n++)
                {
                    comando.Parameters.Add(new SqlParameter("@cuenta" + n, SqlDbType.VarChar, 11) { Value = cuentas[n] + "%" });
                }
                comando.Parameters.Add(new SqlParameter("@documento", SqlDbType.VarChar, 11) { Value = string.IsNullOrWhiteSpace(filtro.Documento) ? (object)DBNull.Value : Like(filtro.Documento.Trim()) + "%" });
                comando.Parameters.Add(new SqlParameter("@texto", SqlDbType.VarChar, 60) { Value = string.IsNullOrWhiteSpace(filtro.Texto) ? (object)DBNull.Value : "%" + Like(filtro.Texto.Trim()) + "%" });
                comando.Parameters.Add(new SqlParameter("@tercero", SqlDbType.VarChar, 10) { Value = string.IsNullOrWhiteSpace(filtro.Tercero) ? (object)DBNull.Value : filtro.Tercero.Trim() });
                comando.Parameters.Add(new SqlParameter("@soloPendientes", SqlDbType.Bit) { Value = filtro.SoloPendientes });
                comando.Parameters.Add(new SqlParameter("@saltar", SqlDbType.Int) { Value = filtro.Pagina * filtro.Tope });
                comando.Parameters.Add(new SqlParameter("@filas", SqlDbType.Int) { Value = filtro.Tope + 1 });
                using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        FilaApunteContable apunte = LeerFilaApunte(lector);
                        apunte.Imputado = lector.GetDecimal(lector.GetOrdinal("Imputado"));
                        lectura.Apuntes.Add(apunte);
                    }
                    if (await lector.NextResultAsync().ConfigureAwait(false))
                    {
                        while (await lector.ReadAsync().ConfigureAwait(false))
                        {
                            lectura.Imputaciones.Add(LeerFilaImputacion(lector));
                        }
                    }
                }
            }
            if (lectura.Apuntes.Count > filtro.Tope)
            {
                lectura.HayMas = true;
                FilaApunteContable sobra = lectura.Apuntes[filtro.Tope];
                lectura.Apuntes.RemoveAt(filtro.Tope);
                lectura.Imputaciones.RemoveAll(i => i.NumeroOrdenApunte == sobra.NumeroOrden);
            }
            return lectura;
        }

        public async Task<Tuple<FilaApunteContable, List<FilaImputacion>>> LeerApunte(string empresa, int numeroOrden)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                FilaApunteContable apunte = await LeerApunte(conexion, null, empresa, numeroOrden, "WITH (NOLOCK)").ConfigureAwait(false);
                List<FilaImputacion> imputaciones = await LeerImputacionesApunte(conexion, null, empresa, numeroOrden, "WITH (NOLOCK)").ConfigureAwait(false);
                return Tuple.Create(apunte, imputaciones);
            }
        }

        private static async Task<FilaApunteContable> LeerApunte(SqlConnection conexion, SqlTransaction transaccion, string empresa, int numeroOrden, string sugerencia)
        {
            string sql = "SELECT " + SQL_APUNTE_COLUMNAS + string.Format(CultureInfo.InvariantCulture, SQL_APUNTE_DESDE, sugerencia) +
                " WHERE c.Empresa = @empresa AND c.[Nº Orden] = @orden";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                comando.Parameters.AddWithValue("@orden", numeroOrden);
                return (await LeerLista(comando, LeerFilaApunte).ConfigureAwait(false)).FirstOrDefault();
            }
        }

        private static async Task<List<FilaImputacion>> LeerImputacionesApunte(SqlConnection conexion, SqlTransaction transaccion, string empresa, int numeroOrden, string sugerencia)
        {
            string sql = $"SELECT {COLUMNAS_IMPUTACION} FROM dbo.ProyectosImputaciones pi {sugerencia} JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pi.ProyectoId " +
                "WHERE pi.Empresa = @empresa AND pi.NumeroOrdenApunte = @orden ORDER BY p.Codigo";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                comando.Parameters.AddWithValue("@orden", numeroOrden);
                return await LeerLista(comando, LeerFilaImputacion).ConfigureAwait(false);
            }
        }

        public async Task<DecisionImputaciones> SustituirImputaciones(string empresa, int numeroOrden, IList<int> proyectosPedidos,
            Func<ContextoImputacionApunte, DecisionImputaciones> decidir, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    using (var comando = new SqlCommand("DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
                        "@LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;", conexion, transaccion))
                    {
                        comando.Parameters.Add(new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = $"ProyectoImputacionApunte:{empresa}:{numeroOrden}" });
                        int r = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                        if (r < 0)
                        {
                            throw new ApunteOcupadoException(numeroOrden);
                        }
                    }
                    var contexto = new ContextoImputacionApunte
                    {
                        Apunte = await LeerApunte(conexion, transaccion, empresa, numeroOrden, string.Empty).ConfigureAwait(false),
                        Actuales = await LeerImputacionesApunte(conexion, transaccion, empresa, numeroOrden, string.Empty).ConfigureAwait(false)
                    };
                    List<int> ids = contexto.Actuales.Select(a => a.ProyectoId).Concat(proyectosPedidos ?? new List<int>()).Distinct().ToList();
                    if (ids.Count > 0)
                    {
                        using (var comando = new SqlCommand($"SELECT {COLUMNAS_PROYECTO} FROM dbo.Proyectos p WITH (UPDLOCK, HOLDLOCK) WHERE p.Id IN (" +
                            string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ")", conexion, transaccion))
                        {
                            foreach (FilaProyecto p in await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false))
                            {
                                contexto.Proyectos[p.Id] = p;
                            }
                        }
                    }

                    DecisionImputaciones decision = decidir(contexto);
                    if (decision.Error != null || decision.SinCambios)
                    {
                        transaccion.Rollback();
                        return decision;
                    }
                    await AplicarReparto(conexion, transaccion, empresa, numeroOrden, contexto.Actuales, decision, usuario).ConfigureAwait(false);
                    transaccion.Commit();
                    return decision;
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        /// <summary>Escribe el reparto decidido de un apunte (borra, inserta y deja el rastro) dentro de la transacción de quien llama.</summary>
        private static async Task AplicarReparto(SqlConnection conexion, SqlTransaction transaccion, string empresa, int numeroOrden,
            List<FilaImputacion> actuales, DecisionImputaciones decision, string usuario)
        {
            if (decision.IdsABorrar.Count > 0)
            {
                using (var comando = new SqlCommand("DELETE FROM dbo.ProyectosImputaciones WHERE Empresa = @empresa AND NumeroOrdenApunte = @orden AND Id IN (" +
                    string.Join(",", decision.IdsABorrar.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ")", conexion, transaccion))
                {
                    comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                    comando.Parameters.AddWithValue("@orden", numeroOrden);
                    await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
            foreach (FilaImputacion fila in decision.Insertar)
            {
                fila.Id = await Insertar(conexion, transaccion, fila).ConfigureAwait(false);
            }
            await Rastro(conexion, transaccion, TABLA_RASTRO_IMPUTACION,
                TextoRastroReparto(empresa, numeroOrden, actuales),
                TextoRastroReparto(empresa, numeroOrden, decision.Resultado), usuario).ConfigureAwait(false);
        }

        internal static string TextoRastroReparto(string empresa, int numeroOrden, IEnumerable<FilaImputacion> filas) => JsonConvert.SerializeObject(new
        {
            Empresa = empresa,
            NumeroOrdenApunte = numeroOrden,
            Imputaciones = (filas ?? Enumerable.Empty<FilaImputacion>()).Select(f => new
            {
                f.ProyectoId,
                Proyecto = f.CodigoProyecto?.Trim(),
                f.Importe,
                f.Comentario
            })
        });

        private static async Task<int> Insertar(SqlConnection conexion, SqlTransaction transaccion, FilaImputacion f)
        {
            const string sql = @"INSERT INTO dbo.ProyectosImputaciones (ProyectoId, Empresa, NumeroOrdenApunte, Importe, Cuenta, NombreCuenta, FechaApunte,
    Concepto, Documento, Asiento, Debe, Haber, Tercero, TipoTercero, NombreTercero, Comentario, Usuario, Fecha)
VALUES (@proyecto, @empresa, @orden, @importe, @cuenta, @nombreCuenta, @fechaApunte, @concepto, @documento, @asiento, @debe, @haber,
    @tercero, @tipoTercero, @nombreTercero, @comentario, @usuario, @fecha);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                object Nulo(string texto, int largo) => string.IsNullOrEmpty(texto) ? (object)DBNull.Value : (texto.Length > largo ? texto.Substring(0, largo) : texto);
                comando.Parameters.AddWithValue("@proyecto", f.ProyectoId);
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = f.Empresa });
                comando.Parameters.AddWithValue("@orden", f.NumeroOrdenApunte);
                comando.Parameters.Add(new SqlParameter("@importe", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = f.Importe });
                comando.Parameters.Add(new SqlParameter("@cuenta", SqlDbType.NVarChar, 10) { Value = f.Cuenta ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@nombreCuenta", SqlDbType.NVarChar, 75) { Value = Nulo(f.NombreCuenta, 75) });
                comando.Parameters.Add(new SqlParameter("@fechaApunte", SqlDbType.DateTime) { Value = f.FechaApunte });
                comando.Parameters.Add(new SqlParameter("@concepto", SqlDbType.NVarChar, 50) { Value = Nulo(f.Concepto, 50) });
                comando.Parameters.Add(new SqlParameter("@documento", SqlDbType.NVarChar, 10) { Value = Nulo(f.Documento, 10) });
                comando.Parameters.Add(new SqlParameter("@asiento", SqlDbType.Int) { Value = (object)f.Asiento ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@debe", SqlDbType.Money) { Value = f.Debe });
                comando.Parameters.Add(new SqlParameter("@haber", SqlDbType.Money) { Value = f.Haber });
                comando.Parameters.Add(new SqlParameter("@tercero", SqlDbType.NVarChar, 10) { Value = Nulo(f.Tercero, 10) });
                comando.Parameters.Add(new SqlParameter("@tipoTercero", SqlDbType.NVarChar, 10) { Value = Nulo(f.TipoTercero, 10) });
                comando.Parameters.Add(new SqlParameter("@nombreTercero", SqlDbType.NVarChar, 50) { Value = Nulo(f.NombreTercero, 50) });
                comando.Parameters.Add(new SqlParameter("@comentario", SqlDbType.NVarChar, 200) { Value = Nulo(f.Comentario, 200) });
                comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = f.Usuario ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@fecha", SqlDbType.DateTime) { Value = f.Fecha == default ? DateTime.Now : f.Fecha });
                return Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }

        private static async Task Rastro(SqlConnection conexion, SqlTransaction transaccion, string tabla, string anterior, string nuevo, string usuario)
        {
            using (var comando = new SqlCommand("INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario)", conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@tabla", SqlDbType.NVarChar, 50) { Value = tabla });
                comando.Parameters.Add(new SqlParameter("@anterior", SqlDbType.NVarChar, -1) { Value = anterior ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@nuevo", SqlDbType.NVarChar, -1) { Value = nuevo ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = usuario ?? string.Empty });
                await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        private static void Deshacer(SqlTransaction transaccion)
        {
            try
            {
                transaccion.Rollback();
            }
            catch (InvalidOperationException)
            {
                // Ya deshecha (XACT_ABORT o la conexión cerrada).
            }
        }

        // ------------------------------------------------------------------ Lectura

        internal static string Like(string texto) => texto.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

        private static async Task<List<T>> LeerLista<T>(SqlCommand comando, Func<SqlDataReader, T> leer)
        {
            var lista = new List<T>();
            using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await lector.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(leer(lector));
                }
            }
            return lista;
        }

        private static string Texto(SqlDataReader r, string columna)
        {
            int i = r.GetOrdinal(columna);
            return r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)?.Trim();
        }

        private static DateTime? FechaNula(SqlDataReader r, string columna)
        {
            int i = r.GetOrdinal(columna);
            return r.IsDBNull(i) ? (DateTime?)null : r.GetDateTime(i);
        }

        private static decimal? DecimalNulo(SqlDataReader r, string columna)
        {
            int i = r.GetOrdinal(columna);
            return r.IsDBNull(i) ? (decimal?)null : Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);
        }

        private static int? EnteroNulo(SqlDataReader r, string columna)
        {
            int i = r.GetOrdinal(columna);
            return r.IsDBNull(i) ? (int?)null : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
        }

        private static FilaProyecto LeerFilaProyecto(SqlDataReader r) => new FilaProyecto
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            Empresa = Texto(r, "Empresa"),
            Codigo = Texto(r, "Codigo"),
            Nombre = Texto(r, "Nombre"),
            Tipo = Texto(r, "Tipo"),
            FechaDesde = r.GetDateTime(r.GetOrdinal("FechaDesde")),
            FechaHasta = FechaNula(r, "FechaHasta"),
            Estado = Texto(r, "Estado"),
            Producto = Texto(r, "Producto"),
            EventoId = EnteroNulo(r, "EventoId"),
            PresupuestoIngresos = DecimalNulo(r, "PresupuestoIngresos"),
            PresupuestoGastos = DecimalNulo(r, "PresupuestoGastos"),
            Comentarios = Texto(r, "Comentarios"),
            Usuario = Texto(r, "Usuario"),
            FechaAlta = r.GetDateTime(r.GetOrdinal("FechaAlta")),
            UsuarioModificacion = Texto(r, "UsuarioModificacion"),
            FechaModificacion = FechaNula(r, "FechaModificacion"),
            HorasTotales = TieneColumna(r, "HorasTotales") ? DecimalNulo(r, "HorasTotales") : null,
            SesionesTotales = TieneColumna(r, "SesionesTotales") ? EnteroNulo(r, "SesionesTotales") : null,
            Delegacion = TieneColumna(r, "Delegacion") ? Texto(r, "Delegacion") : null,
            Profesora = TieneColumna(r, "Profesora") ? Texto(r, "Profesora") : null,
            DelegacionProfesora = TieneColumna(r, "DelegacionProfesora") ? Texto(r, "DelegacionProfesora") : null
        };

        private static bool TieneColumna(SqlDataReader r, string columna)
        {
            for (int i = 0; i < r.FieldCount; i++)
            {
                if (string.Equals(r.GetName(i), columna, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static FilaEjecucion LeerFilaEjecucion(SqlDataReader r) => new FilaEjecucion
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            ProyectoId = r.GetInt32(r.GetOrdinal("ProyectoId")),
            Empresa = Texto(r, "Empresa"),
            Fecha = r.GetDateTime(r.GetOrdinal("Fecha")),
            Horas = DecimalNulo(r, "Horas") ?? 0,
            Sesiones = EnteroNulo(r, "Sesiones"),
            Importe = DecimalNulo(r, "Importe") ?? 0,
            Documento = Texto(r, "Documento"),
            Concepto = Texto(r, "Concepto"),
            Asiento = EnteroNulo(r, "Asiento"),
            NumeroOrdenApunteIngreso = EnteroNulo(r, "NumeroOrdenApunteIngreso"),
            Origen = Texto(r, "Origen"),
            Usuario = Texto(r, "Usuario"),
            FechaAlta = r.GetDateTime(r.GetOrdinal("FechaAlta"))
        };

        private static FilaApunteContable LeerFilaApunte(SqlDataReader r) => new FilaApunteContable
        {
            Empresa = Texto(r, "Empresa"),
            NumeroOrden = r.GetInt32(r.GetOrdinal("NumeroOrden")),
            Cuenta = Texto(r, "Cuenta"),
            NombreCuenta = Texto(r, "NombreCuenta"),
            Fecha = r.GetDateTime(r.GetOrdinal("Fecha")),
            Concepto = Texto(r, "Concepto"),
            Documento = Texto(r, "Documento"),
            Asiento = EnteroNulo(r, "Asiento"),
            Diario = Texto(r, "Diario"),
            Debe = DecimalNulo(r, "Debe") ?? 0,
            Haber = DecimalNulo(r, "Haber") ?? 0,
            Tercero = Texto(r, "Tercero"),
            TipoTercero = Texto(r, "TipoTercero"),
            NombreTercero = Texto(r, "NombreTercero")
        };

        private static FilaImputacion LeerFilaImputacion(SqlDataReader r) => new FilaImputacion
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            ProyectoId = r.GetInt32(r.GetOrdinal("ProyectoId")),
            Empresa = Texto(r, "Empresa"),
            NumeroOrdenApunte = r.GetInt32(r.GetOrdinal("NumeroOrdenApunte")),
            Importe = DecimalNulo(r, "Importe") ?? 0,
            Cuenta = Texto(r, "Cuenta"),
            NombreCuenta = Texto(r, "NombreCuenta"),
            FechaApunte = r.GetDateTime(r.GetOrdinal("FechaApunte")),
            Concepto = Texto(r, "Concepto"),
            Documento = Texto(r, "Documento"),
            Asiento = EnteroNulo(r, "Asiento"),
            Debe = DecimalNulo(r, "Debe") ?? 0,
            Haber = DecimalNulo(r, "Haber") ?? 0,
            Tercero = Texto(r, "Tercero"),
            TipoTercero = Texto(r, "TipoTercero"),
            NombreTercero = Texto(r, "NombreTercero"),
            Comentario = Texto(r, "Comentario"),
            Usuario = Texto(r, "Usuario"),
            Fecha = r.GetDateTime(r.GetOrdinal("Fecha")),
            CodigoProyecto = Texto(r, "CodigoProyecto"),
            NombreProyecto = Texto(r, "NombreProyecto"),
            EstadoProyecto = Texto(r, "EstadoProyecto")
        };
    }
}
