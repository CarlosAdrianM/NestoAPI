using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2c: otra persona está imputando costes de profesora de la misma empresa y mes a la vez.</summary>
    public class CosteProfesoraOcupadoException : Exception
    {
        public CosteProfesoraOcupadoException(DateTime mes) : base($"Otra persona está imputando costes de profesora de {ReglaCosteProfesora.TextoMes(mes)} ahora mismo: vuelva a intentarlo en unos segundos.") { }
    }

    /// <summary>NestoAPI#901 corte 2c (Carlos 09/12/26): el coste de la profesora (dbo.ProyectosCostesProfesora, Scripts/Issue901d).</summary>
    public partial class RepositorioProyectos
    {
        /// <summary>Corte 2c: lo del 2a más Profesora y DelegacionProfesora en dbo.Proyectos y dbo.ProyectosCostesProfesora.</summary>
        internal const string SQL_CORTE_2C = "SELECT CASE WHEN COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL " +
            "AND COL_LENGTH(N'dbo.Proyectos', N'Profesora') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'DelegacionProfesora') IS NOT NULL " +
            "AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosCostesProfesora', N'U') IS NOT NULL THEN 1 ELSE 0 END";

        internal const string COLUMNAS_PROYECTO_PROFESORA = ", p.Profesora, p.DelegacionProfesora";

        internal const string COLUMNAS_COSTE = "cp.Id, cp.ProyectoId, cp.Empresa, cp.Mes, cp.Profesora, cp.DelegacionProfesora, cp.CosteCargoEmpresa, cp.CosteSSEmpresa, " +
            "cp.Prorrata, cp.HorasTrabajadas, cp.HorasCurso, cp.ImporteSueldo, cp.ImporteProrrata, cp.ImporteSS, cp.NumeroOrdenSueldo, cp.NumeroOrdenProrrata, " +
            "cp.NumeroOrdenSS, cp.Usuario, cp.FechaAlta, p.Codigo AS CodigoProyecto";

        private static DateTime corte2cComprobadoHasta = DateTime.MinValue;

        private static async Task<bool> HayCorte2c(SqlConnection conexion, SqlTransaction transaccion)
        {
            lock (bloqueo)
            {
                if (DateTime.Now < corte2cComprobadoHasta)
                {
                    return true;
                }
            }
            using (var comando = new SqlCommand(SQL_CORTE_2C, conexion, transaccion))
            {
                bool hay = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) == 1;
                if (hay)
                {
                    lock (bloqueo)
                    {
                        corte2cComprobadoHasta = DateTime.Now.AddMinutes(10);
                    }
                }
                return hay;
            }
        }

        public async Task<bool> CostesProfesoraExisten()
        {
            if (!await TablasExisten().ConfigureAwait(false))
            {
                return false;
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await HayCorte2c(conexion, null).ConfigureAwait(false);
            }
        }

        public async Task<List<FilaCosteProfesora>> LeerCostesProfesora(IList<int> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<FilaCosteProfesora>();
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                if (!await HayCorte2c(conexion, null).ConfigureAwait(false))
                {
                    return new List<FilaCosteProfesora>();
                }
                string sql = $"SELECT {COLUMNAS_COSTE} FROM dbo.ProyectosCostesProfesora cp WITH (NOLOCK) JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = cp.ProyectoId " +
                    "WHERE cp.ProyectoId IN (" + Lista(ids) + ") ORDER BY cp.Mes, cp.Profesora, cp.Id";
                using (var comando = new SqlCommand(sql, conexion))
                {
                    return await LeerLista(comando, LeerFilaCoste).ConfigureAwait(false);
                }
            }
        }

        private static string Lista(IEnumerable<int> ids)
        {
            List<int> lista = (ids ?? Enumerable.Empty<int>()).Distinct().ToList();
            return lista.Count == 0 ? "0" : string.Join(",", lista.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// UNA ida y vuelta con varios resultados: los apuntes de nóminas del mes (la 64000000 y la 64200000 con documento NOMINA, todas las
        /// delegaciones) y los elegidos a mano, sus imputaciones, los proyectos (los pedidos y los de esas imputaciones), las ejecuciones de
        /// los pedidos y los costes registrados de la empresa y el mes. <paramref name="bloquear"/>: dentro de la transacción de verdad
        /// (proyectos con UPDLOCK, imputaciones y costes con HOLDLOCK); si no, todo NOLOCK.
        /// </summary>
        internal static string SqlContextoCosteProfesora(IList<int> proyectos, IList<int> ordenesAMano, bool bloquear)
        {
            string lectura = bloquear ? string.Empty : "WITH (NOLOCK)";
            string retener = bloquear ? "WITH (HOLDLOCK)" : "WITH (NOLOCK)";
            string proyectosBloqueo = bloquear ? "WITH (UPDLOCK, HOLDLOCK)" : "WITH (NOLOCK)";
            const string columnasApunte = "c.Empresa, c.[Nº Orden], c.[Nº Cuenta], pc.Concepto, c.Fecha, c.Concepto, c.[Nº Documento], c.Asiento, c.Diario, c.Debe, c.Haber, c.[Delegación]";
            string desde = $"FROM dbo.Contabilidad c {lectura} LEFT JOIN dbo.PlanCuentas pc WITH (NOLOCK) ON pc.Empresa = c.Empresa AND pc.[Nº Cuenta] = c.[Nº Cuenta]";
            string ids = Lista(proyectos);
            var sql = new System.Text.StringBuilder(@"SET NOCOUNT ON;
CREATE TABLE #a (Empresa char(3) NOT NULL, NumeroOrden int NOT NULL PRIMARY KEY, Cuenta varchar(10) NULL, NombreCuenta varchar(75) NULL, Fecha datetime NOT NULL,
    Concepto varchar(50) NULL, Documento varchar(10) NULL, Asiento int NULL, Diario varchar(10) NULL, Debe money NOT NULL, Haber money NOT NULL, Delegacion varchar(10) NULL);
INSERT INTO #a
SELECT " + columnasApunte + @"
" + desde + @"
WHERE c.Empresa = @empresa AND c.Fecha >= @desde AND c.Fecha < @hasta AND c.[Nº Cuenta] IN (@cuentaSueldos, @cuentaSS) AND c.[Nº Documento] = @documento;
");
            if (ordenesAMano != null && ordenesAMano.Count > 0)
            {
                sql.Append(@"INSERT INTO #a
SELECT " + columnasApunte + @"
" + desde + @"
WHERE c.Empresa = @empresa AND c.[Nº Orden] IN (" + Lista(ordenesAMano) + @") AND NOT EXISTS (SELECT 1 FROM #a x WHERE x.NumeroOrden = c.[Nº Orden]);
");
            }
            sql.Append(@"SELECT Empresa, NumeroOrden, Cuenta, NombreCuenta, Fecha, Concepto, Documento, Asiento, Diario, Debe, Haber,
    CAST(NULL AS char(10)) AS Tercero, CAST(NULL AS nvarchar(10)) AS TipoTercero, CAST(NULL AS char(50)) AS NombreTercero, Delegacion
FROM #a ORDER BY NumeroOrden;
SELECT " + COLUMNAS_IMPUTACION + @"
FROM dbo.ProyectosImputaciones pi " + retener + @"
JOIN #a ON #a.Empresa = pi.Empresa AND #a.NumeroOrden = pi.NumeroOrdenApunte
JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pi.ProyectoId
ORDER BY pi.NumeroOrdenApunte, p.Codigo;
SELECT " + COLUMNAS_PROYECTO + COLUMNAS_PROYECTO_HORAS + COLUMNAS_PROYECTO_PROFESORA + @"
FROM dbo.Proyectos p " + proyectosBloqueo + @"
WHERE p.Id IN (" + ids + @")
   OR p.Id IN (SELECT pi.ProyectoId FROM dbo.ProyectosImputaciones pi WITH (NOLOCK) JOIN #a ON #a.Empresa = pi.Empresa AND #a.NumeroOrden = pi.NumeroOrdenApunte);
SELECT " + COLUMNAS_EJECUCION + @" FROM dbo.ProyectosEjecuciones e WITH (NOLOCK) WHERE e.ProyectoId IN (" + ids + @") ORDER BY e.ProyectoId, e.Fecha, e.Id;
SELECT " + COLUMNAS_COSTE + @"
FROM dbo.ProyectosCostesProfesora cp " + retener + @"
JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = cp.ProyectoId
WHERE cp.Empresa = @empresa AND cp.Mes = @mes
ORDER BY cp.ProyectoId, cp.Id;
DROP TABLE #a;");
            return sql.ToString();
        }

        private static async Task<ContextoCosteProfesora> LeerContextoCosteProfesora(SqlConnection conexion, SqlTransaction transaccion, string empresa, DateTime mes,
            IList<int> proyectos, IList<int> ordenesAMano, bool bloquear)
        {
            DateTime primero = ReglaCosteProfesora.PrimerDiaMes(mes);
            var contexto = new ContextoCosteProfesora();
            using (var comando = new SqlCommand(SqlContextoCosteProfesora(proyectos, ordenesAMano, bloquear), conexion, transaccion) { CommandTimeout = 60 })
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = primero });
                comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.DateTime) { Value = primero.AddMonths(1) });
                comando.Parameters.Add(new SqlParameter("@mes", SqlDbType.Date) { Value = primero });
                comando.Parameters.Add(new SqlParameter("@cuentaSueldos", SqlDbType.VarChar, 10) { Value = ReglaCosteProfesora.CUENTA_SUELDOS });
                comando.Parameters.Add(new SqlParameter("@cuentaSS", SqlDbType.VarChar, 10) { Value = ReglaCosteProfesora.CUENTA_SEGURIDAD_SOCIAL });
                comando.Parameters.Add(new SqlParameter("@documento", SqlDbType.VarChar, 10) { Value = ReglaCosteProfesora.DOCUMENTO_NOMINA });
                using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        FilaApunteContable a = LeerFilaApunte(lector);
                        a.Delegacion = Texto(lector, "Delegacion");
                        contexto.Apuntes.Add(a);
                    }
                    await lector.NextResultAsync().ConfigureAwait(false);
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        contexto.Imputaciones.Add(LeerFilaImputacion(lector));
                    }
                    await lector.NextResultAsync().ConfigureAwait(false);
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        FilaProyecto p = LeerFilaProyecto(lector);
                        contexto.Proyectos[p.Id] = p;
                    }
                    await lector.NextResultAsync().ConfigureAwait(false);
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        contexto.Ejecuciones.Add(LeerFilaEjecucion(lector));
                    }
                    await lector.NextResultAsync().ConfigureAwait(false);
                    while (await lector.ReadAsync().ConfigureAwait(false))
                    {
                        contexto.Costes.Add(LeerFilaCoste(lector));
                    }
                }
            }
            return contexto;
        }

        public async Task<ContextoCosteProfesora> LeerContextoCosteProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await LeerContextoCosteProfesora(conexion, null, empresa, mes, proyectos, ordenesAMano, false).ConfigureAwait(false);
            }
        }

        private static async Task Bloquear(SqlConnection conexion, SqlTransaction transaccion, string recurso, Func<Exception> ocupado)
        {
            using (var comando = new SqlCommand("DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
                "@LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;", conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = recurso });
                int r = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (r < 0)
                {
                    throw ocupado();
                }
            }
        }

        public async Task<DecisionCosteProfesora> ImputarCostesProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano,
            Func<ContextoCosteProfesora, DecisionCosteProfesora> decidir, string usuario)
        {
            DateTime primero = ReglaCosteProfesora.PrimerDiaMes(mes);
            // UNA conexión y UNA transacción (nada de TransactionScope: MSDTC está deshabilitado en producción).
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    // 1. El mes (dos costes del mismo mes no se cruzan: las horas de la misma profesora en varios cursos).
                    await Bloquear(conexion, transaccion, $"ProyectoCosteProfesora:{empresa}:{primero:yyyyMM}", () => new CosteProfesoraOcupadoException(primero))
                        .ConfigureAwait(false);
                    // 2. Los apuntes que se pueden tocar, con el MISMO bloqueo que el reparto a mano, en orden (sin abrazos mortales).
                    ContextoCosteProfesora previo = await LeerContextoCosteProfesora(conexion, transaccion, empresa, primero, proyectos, ordenesAMano, false).ConfigureAwait(false);
                    var bloqueados = new HashSet<int>();
                    foreach (int orden in previo.Apuntes.Select(a => a.NumeroOrden).Distinct().OrderBy(o => o))
                    {
                        await Bloquear(conexion, transaccion, $"ProyectoImputacionApunte:{empresa}:{orden}", () => new ApunteOcupadoException(orden)).ConfigureAwait(false);
                        bloqueados.Add(orden);
                    }
                    // 3. Leer de nuevo con todo bloqueado y decidir.
                    ContextoCosteProfesora contexto = await LeerContextoCosteProfesora(conexion, transaccion, empresa, primero, proyectos, ordenesAMano, true).ConfigureAwait(false);
                    DecisionCosteProfesora decision = decidir(contexto);
                    if (decision.Error != null)
                    {
                        transaccion.Rollback();
                        return decision;
                    }
                    int? sinBloquear = decision.Repartos.Keys.Where(o => !bloqueados.Contains(o)).Select(o => (int?)o).FirstOrDefault();
                    if (sinBloquear.HasValue)
                    {
                        transaccion.Rollback();
                        return new DecisionCosteProfesora { Error = ErrorProyecto.Conflicto("APUNTE_OCUPADO", new ApunteOcupadoException(sinBloquear.Value).Message) };
                    }
                    // 4. Escribir: los repartos, los costes sustituidos y los nuevos.
                    foreach (KeyValuePair<int, DecisionImputaciones> reparto in decision.Repartos)
                    {
                        await AplicarReparto(conexion, transaccion, empresa, reparto.Key,
                            contexto.Imputaciones.Where(i => i.NumeroOrdenApunte == reparto.Key).ToList(), reparto.Value, usuario).ConfigureAwait(false);
                    }
                    foreach (FilaCosteProfesora viejo in decision.Sustituidos)
                    {
                        using (var comando = new SqlCommand("DELETE FROM dbo.ProyectosCostesProfesora WHERE Id = @id", conexion, transaccion))
                        {
                            comando.Parameters.AddWithValue("@id", viejo.Id);
                            await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                        await Rastro(conexion, transaccion, ReglaCosteProfesora.TABLA_RASTRO, JsonConvert.SerializeObject(viejo), "(sustituido)", usuario).ConfigureAwait(false);
                    }
                    foreach (FilaCosteProfesora nuevo in decision.Nuevos)
                    {
                        nuevo.Id = await InsertarCoste(conexion, transaccion, nuevo).ConfigureAwait(false);
                        await Rastro(conexion, transaccion, ReglaCosteProfesora.TABLA_RASTRO, "(nuevo)", JsonConvert.SerializeObject(nuevo), usuario).ConfigureAwait(false);
                    }
                    transaccion.Commit();
                    return decision;
                }
                catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                {
                    Deshacer(transaccion);
                    return new DecisionCosteProfesora { Error = ErrorProyecto.Conflicto("COSTE_YA_IMPUTADO",
                        "Ese curso ya tiene imputado el coste de esa profesora ese mes (lo acaba de guardar otra persona): vuelva a cargarlo.") };
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        private static async Task<int> InsertarCoste(SqlConnection conexion, SqlTransaction transaccion, FilaCosteProfesora c)
        {
            const string sql = @"INSERT INTO dbo.ProyectosCostesProfesora (ProyectoId, Empresa, Mes, Profesora, DelegacionProfesora, CosteCargoEmpresa, CosteSSEmpresa,
    Prorrata, HorasTrabajadas, HorasCurso, ImporteSueldo, ImporteProrrata, ImporteSS, NumeroOrdenSueldo, NumeroOrdenProrrata, NumeroOrdenSS, Usuario, FechaAlta)
VALUES (@proyecto, @empresa, @mes, @profesora, @delegacion, @cce, @ss, @prorrata, @horasTrabajadas, @horasCurso, @sueldo, @importeProrrata, @importeSS,
    @ordenSueldo, @ordenProrrata, @ordenSS, @usuario, @fechaAlta);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                SqlParameter Dinero(string nombre, decimal valor) => new SqlParameter(nombre, SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = valor };
                SqlParameter Horas(string nombre, decimal valor) => new SqlParameter(nombre, SqlDbType.Decimal) { Precision = 9, Scale = 2, Value = valor };
                SqlParameter Orden(string nombre, int? valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = (object)valor ?? DBNull.Value };
                comando.Parameters.AddWithValue("@proyecto", c.ProyectoId);
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = c.Empresa });
                comando.Parameters.Add(new SqlParameter("@mes", SqlDbType.Date) { Value = c.Mes.Date });
                comando.Parameters.Add(new SqlParameter("@profesora", SqlDbType.NVarChar, ReglasProyectos.LONGITUD_PROFESORA) { Value = c.Profesora });
                comando.Parameters.Add(new SqlParameter("@delegacion", SqlDbType.NVarChar, 3) { Value = c.DelegacionProfesora });
                comando.Parameters.Add(Dinero("@cce", c.CosteCargoEmpresa));
                comando.Parameters.Add(Dinero("@ss", c.CosteSSEmpresa));
                comando.Parameters.Add(Dinero("@prorrata", c.Prorrata));
                comando.Parameters.Add(Horas("@horasTrabajadas", c.HorasTrabajadas));
                comando.Parameters.Add(Horas("@horasCurso", c.HorasCurso));
                comando.Parameters.Add(Dinero("@sueldo", c.ImporteSueldo));
                comando.Parameters.Add(Dinero("@importeProrrata", c.ImporteProrrata));
                comando.Parameters.Add(Dinero("@importeSS", c.ImporteSS));
                comando.Parameters.Add(Orden("@ordenSueldo", c.NumeroOrdenSueldo));
                comando.Parameters.Add(Orden("@ordenProrrata", c.NumeroOrdenProrrata));
                comando.Parameters.Add(Orden("@ordenSS", c.NumeroOrdenSS));
                comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = c.Usuario ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@fechaAlta", SqlDbType.DateTime) { Value = c.FechaAlta == default ? DateTime.Now : c.FechaAlta });
                return Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }

        private static FilaCosteProfesora LeerFilaCoste(SqlDataReader r) => new FilaCosteProfesora
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            ProyectoId = r.GetInt32(r.GetOrdinal("ProyectoId")),
            Empresa = Texto(r, "Empresa"),
            Mes = r.GetDateTime(r.GetOrdinal("Mes")),
            Profesora = Texto(r, "Profesora"),
            DelegacionProfesora = Texto(r, "DelegacionProfesora"),
            CosteCargoEmpresa = DecimalNulo(r, "CosteCargoEmpresa") ?? 0,
            CosteSSEmpresa = DecimalNulo(r, "CosteSSEmpresa") ?? 0,
            Prorrata = DecimalNulo(r, "Prorrata") ?? 0,
            HorasTrabajadas = DecimalNulo(r, "HorasTrabajadas") ?? 0,
            HorasCurso = DecimalNulo(r, "HorasCurso") ?? 0,
            ImporteSueldo = DecimalNulo(r, "ImporteSueldo") ?? 0,
            ImporteProrrata = DecimalNulo(r, "ImporteProrrata") ?? 0,
            ImporteSS = DecimalNulo(r, "ImporteSS") ?? 0,
            NumeroOrdenSueldo = EnteroNulo(r, "NumeroOrdenSueldo"),
            NumeroOrdenProrrata = EnteroNulo(r, "NumeroOrdenProrrata"),
            NumeroOrdenSS = EnteroNulo(r, "NumeroOrdenSS"),
            Usuario = Texto(r, "Usuario"),
            FechaAlta = r.GetDateTime(r.GetOrdinal("FechaAlta")),
            CodigoProyecto = Texto(r, "CodigoProyecto")
        };
    }
}
