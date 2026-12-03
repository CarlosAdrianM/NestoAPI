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
    /// <summary>NestoAPI#901 corte 2b (Carlos 03/12/26): la concesión de un curso subvencionado (dbo.ProyectosConcesiones, Scripts/Issue901c).</summary>
    public partial class RepositorioProyectos
    {
        internal const string TABLA_RASTRO_CONCESION = "ProyectoConcesion";

        /// <summary>Corte 2b: lo del 2a más dbo.ProyectosConcesiones. Sin ello, lo nuevo da 503 y lo demás sigue igual.</summary>
        internal const string SQL_CORTE_2B = "SELECT CASE WHEN COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL " +
            "AND COL_LENGTH(N'dbo.Proyectos', N'SesionesTotales') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'Delegacion') IS NOT NULL " +
            "AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosConcesiones', N'U') IS NOT NULL THEN 1 ELSE 0 END";

        internal const string COLUMNAS_CONCESION = "pc.Id, pc.ProyectoId, pc.Empresa, pc.Expediente, pc.Curso, pc.Fecha, pc.Importe, pc.Documento, pc.Concepto, " +
            "pc.Asiento, pc.NumeroOrdenApunteDeuda, pc.Origen, pc.Usuario, pc.FechaAlta, p.Codigo AS CodigoProyecto";

        /// <summary>Los apuntes de la 47080001 al Debe (las concesiones a mano), sin terceros: pocas filas al año.</summary>
        internal const string SQL_APUNTES_DEUDA = @"SELECT c.Empresa, c.[Nº Orden] AS NumeroOrden, c.[Nº Cuenta] AS Cuenta, CAST(NULL AS char(75)) AS NombreCuenta, c.Fecha,
    c.Concepto, c.[Nº Documento] AS Documento, c.Asiento, c.Diario, c.Debe, c.Haber,
    CAST(NULL AS char(10)) AS Tercero, CAST(NULL AS nvarchar(10)) AS TipoTercero, CAST(NULL AS char(50)) AS NombreTercero
FROM dbo.Contabilidad c {0}
WHERE c.Empresa = @empresa AND c.[Nº Cuenta] = @cuenta AND c.Debe > 0 AND c.Fecha >= @desde
ORDER BY c.Fecha, c.[Nº Orden]";

        private static DateTime corte2bComprobadoHasta = DateTime.MinValue;

        private static async Task<bool> HayCorte2b(SqlConnection conexion, SqlTransaction transaccion)
        {
            lock (bloqueo)
            {
                if (DateTime.Now < corte2bComprobadoHasta)
                {
                    return true;
                }
            }
            using (var comando = new SqlCommand(SQL_CORTE_2B, conexion, transaccion))
            {
                bool hay = Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) == 1;
                if (hay)
                {
                    lock (bloqueo)
                    {
                        corte2bComprobadoHasta = DateTime.Now.AddMinutes(10);
                    }
                }
                return hay;
            }
        }

        public async Task<bool> ConcesionesExisten()
        {
            if (!await TablasExisten().ConfigureAwait(false))
            {
                return false;
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await HayCorte2b(conexion, null).ConfigureAwait(false);
            }
        }

        public async Task<List<FilaConcesion>> LeerConcesiones(IList<int> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<FilaConcesion>();
            }
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                if (!await HayCorte2b(conexion, null).ConfigureAwait(false))
                {
                    return new List<FilaConcesion>();
                }
                string sql = $"SELECT {COLUMNAS_CONCESION} FROM dbo.ProyectosConcesiones pc WITH (NOLOCK) JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pc.ProyectoId " +
                    "WHERE pc.ProyectoId IN (" + string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture))) + ")";
                using (var comando = new SqlCommand(sql, conexion))
                {
                    return await LeerLista(comando, LeerFilaConcesion).ConfigureAwait(false);
                }
            }
        }

        public async Task<List<FilaCobroConcesion>> LeerCobrosConcesion(string empresa, IList<string> expedientes)
        {
            List<string> lista = (expedientes ?? new List<string>()).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct().ToList();
            if (lista.Count == 0)
            {
                return new List<FilaCobroConcesion>();
            }
            string sql = @"SELECT RTRIM(c.[Nº Documento]) AS Expediente, c.Fecha, c.Debe, c.Haber, RTRIM(c.Concepto) AS Concepto, c.Asiento
FROM dbo.Contabilidad c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.[Nº Cuenta] = @cuenta AND c.[Nº Documento] IN (" + string.Join(",", lista.Select((e, n) => "@e" + n)) + @")
ORDER BY c.Fecha, c.[Nº Orden]";
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (var comando = new SqlCommand(sql, conexion))
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                comando.Parameters.Add(new SqlParameter("@cuenta", SqlDbType.Char, 10) { Value = ReglaConcesionProyecto.CUENTA_DEUDA });
                for (int n = 0; n < lista.Count; n++)
                {
                    comando.Parameters.Add(new SqlParameter("@e" + n, SqlDbType.Char, 10) { Value = lista[n] });
                }
                return await LeerLista(comando, r => new FilaCobroConcesion
                {
                    Expediente = Texto(r, "Expediente"),
                    Fecha = r.GetDateTime(r.GetOrdinal("Fecha")),
                    Debe = DecimalNulo(r, "Debe") ?? 0,
                    Haber = DecimalNulo(r, "Haber") ?? 0,
                    Concepto = Texto(r, "Concepto"),
                    Asiento = EnteroNulo(r, "Asiento")
                }).ConfigureAwait(false);
            }
        }

        /// <summary>Lee el contexto de la concesión; con transacción, el proyecto con UPDLOCK y las concesiones con HOLDLOCK.</summary>
        private static async Task<ContextoConcesion> LeerContextoConcesion(SqlConnection conexion, SqlTransaction transaccion, int proyectoId, DateTime desdeApuntes)
        {
            bool bloquear = transaccion != null;
            var contexto = new ContextoConcesion();
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_PROYECTO}{COLUMNAS_PROYECTO_HORAS} FROM dbo.Proyectos p WITH ({(bloquear ? "UPDLOCK, HOLDLOCK" : "NOLOCK")}) WHERE p.Id = @id",
                conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@id", proyectoId);
                contexto.Proyecto = (await LeerLista(comando, LeerFilaProyecto).ConfigureAwait(false)).FirstOrDefault();
            }
            if (contexto.Proyecto == null)
            {
                return contexto;
            }
            string empresa = contexto.Proyecto.Empresa?.Trim();
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_EJECUCION} FROM dbo.ProyectosEjecuciones e WITH ({(bloquear ? "HOLDLOCK" : "NOLOCK")}) WHERE e.ProyectoId = @id ORDER BY e.Fecha, e.Id",
                conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@id", proyectoId);
                contexto.Ejecuciones = await LeerLista(comando, LeerFilaEjecucion).ConfigureAwait(false);
            }
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_CONCESION} FROM dbo.ProyectosConcesiones pc WITH ({(bloquear ? "UPDLOCK, HOLDLOCK" : "NOLOCK")}) " +
                "JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pc.ProyectoId WHERE pc.Empresa = @empresa", conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                contexto.ConcesionesEmpresa = await LeerLista(comando, LeerFilaConcesion).ConfigureAwait(false);
            }
            contexto.ApuntesDeuda = await LeerApuntesDeuda(conexion, transaccion, empresa, desdeApuntes).ConfigureAwait(false);
            return contexto;
        }

        private static async Task<List<FilaApunteContable>> LeerApuntesDeuda(SqlConnection conexion, SqlTransaction transaccion, string empresa, DateTime desde)
        {
            using (var comando = new SqlCommand(string.Format(CultureInfo.InvariantCulture, SQL_APUNTES_DEUDA, transaccion != null ? string.Empty : "WITH (NOLOCK)"),
                conexion, transaccion))
            {
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                comando.Parameters.Add(new SqlParameter("@cuenta", SqlDbType.Char, 10) { Value = ReglaConcesionProyecto.CUENTA_DEUDA });
                comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde.Date });
                return await LeerLista(comando, LeerFilaApunte).ConfigureAwait(false);
            }
        }

        /// <summary>Solo para la medición nocturna: la consulta de las concesiones a mano de la 47080001 (sin proyecto ni tablas nuevas).</summary>
        public async Task<List<FilaApunteContable>> LeerApuntesDeuda(string empresa, DateTime desde)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await LeerApuntesDeuda(conexion, null, empresa, desde).ConfigureAwait(false);
            }
        }

        public async Task<ContextoConcesion> LeerContextoConcesion(int proyectoId, DateTime desdeApuntes)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            {
                return await LeerContextoConcesion(conexion, null, proyectoId, desdeApuntes).ConfigureAwait(false);
            }
        }

        public Task<DecisionConcesion> ReservarConcesion(int proyectoId, DateTime desdeApuntes, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario) =>
            DecidirEInsertarConcesion(proyectoId, desdeApuntes, null, decidir, usuario);

        public Task<DecisionConcesion> AdoptarConcesion(int proyectoId, int numeroOrden, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario) =>
            DecidirEInsertarConcesion(proyectoId, DateTime.Today, numeroOrden, decidir, usuario);

        private async Task<DecisionConcesion> DecidirEInsertarConcesion(int proyectoId, DateTime desdeApuntes, int? numeroOrdenAdoptar,
            Func<ContextoConcesion, DecisionConcesion> decidir, string usuario)
        {
            // UNA conexión y UNA transacción (nada de TransactionScope: MSDTC está deshabilitado en producción).
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    await BloquearProyecto(conexion, transaccion, proyectoId).ConfigureAwait(false);
                    ContextoConcesion contexto = await LeerContextoConcesion(conexion, transaccion, proyectoId, desdeApuntes).ConfigureAwait(false);
                    if (numeroOrdenAdoptar.HasValue && contexto.Proyecto != null)
                    {
                        contexto.Apunte = await LeerApunte(conexion, transaccion, contexto.Proyecto.Empresa?.Trim(), numeroOrdenAdoptar.Value, string.Empty).ConfigureAwait(false);
                    }
                    DecisionConcesion decision = decidir(contexto);
                    if (decision.Error != null || decision.Nueva == null)
                    {
                        transaccion.Rollback();
                        return decision;
                    }
                    if (decision.CambiaProyecto && decision.Proyecto != null)
                    {
                        using (var comando = new SqlCommand(@"UPDATE dbo.Proyectos SET PresupuestoIngresos = @presIngresos, HorasTotales = @horasTotales,
    SesionesTotales = @sesionesTotales, FechaDesde = @desde, FechaHasta = @hasta, UsuarioModificacion = @usuario, FechaModificacion = GETDATE()
WHERE Id = @id", conexion, transaccion))
                        {
                            FilaProyecto p = decision.Proyecto;
                            comando.Parameters.Add(new SqlParameter("@presIngresos", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = (object)p.PresupuestoIngresos ?? DBNull.Value });
                            comando.Parameters.Add(new SqlParameter("@horasTotales", SqlDbType.Decimal) { Precision = 9, Scale = 2, Value = (object)p.HorasTotales ?? DBNull.Value });
                            comando.Parameters.Add(new SqlParameter("@sesionesTotales", SqlDbType.Int) { Value = (object)p.SesionesTotales ?? DBNull.Value });
                            comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.Date) { Value = p.FechaDesde.Date });
                            comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.Date) { Value = (object)p.FechaHasta?.Date ?? DBNull.Value });
                            comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = usuario ?? string.Empty });
                            comando.Parameters.AddWithValue("@id", proyectoId);
                            await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                        decision.Proyecto.UsuarioModificacion = usuario;
                        decision.Proyecto.FechaModificacion = DateTime.Now;
                        await Rastro(conexion, transaccion, TABLA_RASTRO_PROYECTO, JsonConvert.SerializeObject(contexto.Proyecto), JsonConvert.SerializeObject(decision.Proyecto), usuario)
                            .ConfigureAwait(false);
                    }
                    decision.Nueva.Id = await InsertarConcesion(conexion, transaccion, decision.Nueva).ConfigureAwait(false);
                    await Rastro(conexion, transaccion, TABLA_RASTRO_CONCESION, "(nueva)", JsonConvert.SerializeObject(decision.Nueva), usuario).ConfigureAwait(false);
                    transaccion.Commit();
                    return decision;
                }
                catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                {
                    Deshacer(transaccion);
                    return new DecisionConcesion
                    {
                        Error = ErrorProyecto.Conflicto("CONCESION_YA_REGISTRADA",
                            "Otra persona acaba de registrar la concesión de este proyecto, de este expediente o de este apunte: vuelva a mirar el proyecto.")
                    };
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        private static async Task<int> InsertarConcesion(SqlConnection conexion, SqlTransaction transaccion, FilaConcesion c)
        {
            const string sql = @"INSERT INTO dbo.ProyectosConcesiones (ProyectoId, Empresa, Expediente, Curso, Fecha, Importe, Documento, Concepto, Asiento,
    NumeroOrdenApunteDeuda, Origen, Usuario, FechaAlta)
VALUES (@proyecto, @empresa, @expediente, @curso, @fecha, @importe, @documento, @concepto, @asiento, @orden, @origen, @usuario, @fechaAlta);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            using (var comando = new SqlCommand(sql, conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@proyecto", c.ProyectoId);
                comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = c.Empresa });
                comando.Parameters.Add(new SqlParameter("@expediente", SqlDbType.NVarChar, 10) { Value = c.Expediente });
                comando.Parameters.Add(new SqlParameter("@curso", SqlDbType.NVarChar, 10) { Value = c.Curso });
                comando.Parameters.Add(new SqlParameter("@fecha", SqlDbType.Date) { Value = c.Fecha.Date });
                comando.Parameters.Add(new SqlParameter("@importe", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = c.Importe });
                comando.Parameters.Add(new SqlParameter("@documento", SqlDbType.NVarChar, 10) { Value = (object)c.Documento ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@concepto", SqlDbType.NVarChar, 50) { Value = (object)c.Concepto ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@asiento", SqlDbType.Int) { Value = (object)c.Asiento ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@orden", SqlDbType.Int) { Value = (object)c.NumeroOrdenApunteDeuda ?? DBNull.Value });
                comando.Parameters.Add(new SqlParameter("@origen", SqlDbType.NVarChar, 15) { Value = c.Origen });
                comando.Parameters.Add(new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = c.Usuario ?? string.Empty });
                comando.Parameters.Add(new SqlParameter("@fechaAlta", SqlDbType.DateTime) { Value = c.FechaAlta == default ? DateTime.Now : c.FechaAlta });
                return Convert.ToInt32(await comando.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }

        private static async Task<FilaConcesion> LeerConcesionBloqueada(SqlConnection conexion, SqlTransaction transaccion, int concesionId)
        {
            using (var comando = new SqlCommand($"SELECT {COLUMNAS_CONCESION} FROM dbo.ProyectosConcesiones pc WITH (UPDLOCK, HOLDLOCK) " +
                "JOIN dbo.Proyectos p WITH (NOLOCK) ON p.Id = pc.ProyectoId WHERE pc.Id = @id", conexion, transaccion))
            {
                comando.Parameters.AddWithValue("@id", concesionId);
                return (await LeerLista(comando, LeerFilaConcesion).ConfigureAwait(false)).FirstOrDefault();
            }
        }

        public async Task BorrarReservaConcesion(int concesionId, string motivo, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    FilaConcesion fila = await LeerConcesionBloqueada(conexion, transaccion, concesionId).ConfigureAwait(false);
                    if (fila == null || fila.Asiento.HasValue)
                    {
                        transaccion.Rollback();
                        return;
                    }
                    using (var comando = new SqlCommand("DELETE FROM dbo.ProyectosConcesiones WHERE Id = @id AND Asiento IS NULL", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@id", concesionId);
                        await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    await Rastro(conexion, transaccion, TABLA_RASTRO_CONCESION, JsonConvert.SerializeObject(fila), "(borrada: " + motivo + ")", usuario).ConfigureAwait(false);
                    transaccion.Commit();
                }
                catch
                {
                    Deshacer(transaccion);
                    throw;
                }
            }
        }

        public async Task<int?> CompletarConcesion(int concesionId, int asiento, string usuario)
        {
            using (SqlConnection conexion = await Abrir().ConfigureAwait(false))
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                try
                {
                    FilaConcesion fila = await LeerConcesionBloqueada(conexion, transaccion, concesionId).ConfigureAwait(false);
                    if (fila == null)
                    {
                        throw new InvalidOperationException($"No está la concesión {concesionId} para ponerle el asiento {asiento}.");
                    }
                    int? orden;
                    using (var comando = new SqlCommand(@"SELECT TOP 1 c.[Nº Orden] FROM dbo.Contabilidad c
WHERE c.Empresa = @empresa AND c.Asiento = @asiento AND c.[Nº Cuenta] = @cuenta AND c.Debe = @importe AND c.Haber = 0
  AND c.Fecha >= @fecha AND c.Fecha < DATEADD(DAY, 1, @fecha)
  AND NOT EXISTS (SELECT 1 FROM dbo.ProyectosConcesiones x WHERE x.Empresa = c.Empresa AND x.NumeroOrdenApunteDeuda = c.[Nº Orden])
ORDER BY c.[Nº Orden]", conexion, transaccion))
                    {
                        comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = fila.Empresa });
                        comando.Parameters.AddWithValue("@asiento", asiento);
                        comando.Parameters.Add(new SqlParameter("@cuenta", SqlDbType.VarChar, 10) { Value = ReglaConcesionProyecto.CUENTA_DEUDA });
                        comando.Parameters.Add(new SqlParameter("@importe", SqlDbType.Money) { Value = fila.Importe });
                        comando.Parameters.Add(new SqlParameter("@fecha", SqlDbType.DateTime) { Value = fila.Fecha.Date });
                        object valor = await comando.ExecuteScalarAsync().ConfigureAwait(false);
                        orden = valor == null || valor == DBNull.Value ? (int?)null : Convert.ToInt32(valor, CultureInfo.InvariantCulture);
                    }
                    using (var comando = new SqlCommand("UPDATE dbo.ProyectosConcesiones SET Asiento = @asiento, NumeroOrdenApunteDeuda = @orden WHERE Id = @id", conexion, transaccion))
                    {
                        comando.Parameters.AddWithValue("@asiento", asiento);
                        comando.Parameters.Add(new SqlParameter("@orden", SqlDbType.Int) { Value = (object)orden ?? DBNull.Value });
                        comando.Parameters.AddWithValue("@id", concesionId);
                        await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    string anterior = JsonConvert.SerializeObject(fila);
                    fila.Asiento = asiento;
                    fila.NumeroOrdenApunteDeuda = orden;
                    await Rastro(conexion, transaccion, TABLA_RASTRO_CONCESION, anterior, JsonConvert.SerializeObject(fila), usuario).ConfigureAwait(false);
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

        private static FilaConcesion LeerFilaConcesion(SqlDataReader r) => new FilaConcesion
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            ProyectoId = r.GetInt32(r.GetOrdinal("ProyectoId")),
            Empresa = Texto(r, "Empresa"),
            Expediente = Texto(r, "Expediente"),
            Curso = Texto(r, "Curso"),
            Fecha = r.GetDateTime(r.GetOrdinal("Fecha")),
            Importe = DecimalNulo(r, "Importe") ?? 0,
            Documento = Texto(r, "Documento"),
            Concepto = Texto(r, "Concepto"),
            Asiento = EnteroNulo(r, "Asiento"),
            NumeroOrdenApunteDeuda = EnteroNulo(r, "NumeroOrdenApunteDeuda"),
            Origen = Texto(r, "Origen"),
            Usuario = Texto(r, "Usuario"),
            FechaAlta = r.GetDateTime(r.GetOrdinal("FechaAlta")),
            CodigoProyecto = Texto(r, "CodigoProyecto")
        };
    }
}
