using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Las verificaciones de las respuestas a las dudas (Scripts/BuscadorAsesorVerificaciones.sql), por ADO.NET como el resto del asesor.</summary>
    public interface IRepositorioVerificacionesAsesor
    {
        /// <summary>Las dudas de los empleados que siguen abiertas y ese usuario no ha contestado (las últimas, con tope; con
        /// <paramref name="enRevision"/>, también las que están en revisión).</summary>
        Task<List<CandidataVerificacionAsesor>> LeerCandidatasAsync(string usuarioLibro, bool enRevision);
        /// <summary>El mensaje con lo que ha decidido gestión de él como reto; null si no existe.</summary>
        Task<MensajeJuegoAsesor> LeerMensajeAsync(int mensaje);
        /// <summary>Las cartas de hoy de ese usuario: retos vistos y respuestas contestadas.</summary>
        Task<Tuple<int, int>> CartasDeHoyAsync(string usuarioLibro, DateTime dia);
        /// <summary>Lee y bloquea, calcula el plan y lo escribe TODO O NADA.</summary>
        Task<ResultadoVerificacionAsesor> VotarAsync(int mensaje, string usuarioLibro, DateTime dia, bool seguridad, string versionesTextos,
            Func<EstadoVerificacionAsesor, PlanVerificacionAsesor> planificar);
        /// <summary>Cuántas hay en cada estado (solo las que tienen algún voto).</summary>
        Task<Dictionary<string, int>> ContarAsync();
        /// <summary>Las que tienen algún voto y están en ese estado, con sus votos, de la más reciente.</summary>
        Task<List<VerificacionLeidaAsesor>> LeerAsync(string estado, int maximo);
    }

    public class RepositorioVerificacionesAsesorSql : IRepositorioVerificacionesAsesor
    {
        internal const int MAXIMO_CANDIDATAS = 500;
        private readonly string cadenaConexion;

        public RepositorioVerificacionesAsesorSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioVerificacionesAsesorSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioVerificacionesAsesorSql(origen.ConnectionString);
        }

        private async Task<T> Ejecutar<T>(string sql, Action<SqlCommand> parametros, Func<SqlDataReader, Task<T>> leer)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                using (SqlCommand comando = new SqlCommand(sql, conexion))
                {
                    parametros?.Invoke(comando);
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                    {
                        return await leer(lector).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorVerificacionesSinTablasException(ex);
            }
        }

        private static string Cad(SqlDataReader l, int i) => l.IsDBNull(i) ? null : Convert.ToString(l.GetValue(i), CultureInfo.InvariantCulture)?.TrimEnd();
        private static object Db(object o) => o ?? DBNull.Value;
        private static string Recortar(string s, int n) => s == null ? null : s.Length > n ? s.Substring(0, n) : s;

        private const string COLUMNAS_MENSAJE = "m.Id, m.Charla, m.Usuario, m.Cliente, m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle, r.Apto, m.VersionesTextos";

        private static MensajeJuegoAsesor LeerMensaje(SqlDataReader l) => new MensajeJuegoAsesor
        {
            Id = l.GetInt32(0),
            Charla = l.GetGuid(1),
            Usuario = Cad(l, 2),
            Cliente = Cad(l, 3),
            Fecha = l.GetDateTime(4),
            Pregunta = Cad(l, 5),
            EsContinuacion = l.GetBoolean(6),
            Respuesta = Cad(l, 7),
            Detalle = Cad(l, 8),
            AptoForzado = l.IsDBNull(9) ? (bool?)null : l.GetBoolean(9)
        };

        // La respuesta se guarda sin espacios (JsonConvert): el LIKE solo adelanta trabajo, quien decide es ReglaVerificacionDuda
        internal const string SQL_CANDIDATAS = @"
SELECT TOP (@maximo) " + COLUMNAS_MENSAJE + @", v.Estado,
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorVerificacionesVotos n WITH (NOLOCK) WHERE n.Mensaje = m.Id AND n.Voto <> 'NoLoSe') AS Votos
FROM dbo.BuscadorAsesorMensajes m WITH (NOLOCK)
LEFT JOIN dbo.BuscadorAsesorRetos r WITH (NOLOCK) ON r.Mensaje = m.Id
LEFT JOIN dbo.BuscadorAsesorVerificaciones v WITH (NOLOCK) ON v.Mensaje = m.Id
WHERE m.EsContinuacion = 0 AND m.Cliente IS NULL AND m.Respuesta LIKE '%""Tipo"":""duda""%' AND (r.Apto IS NULL OR r.Apto = 1)
  AND (v.Estado IS NULL OR v.Estado = 'SinVerificar' OR (@enRevision = 1 AND v.Estado = 'EnRevision'))
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorVerificacionesVotos x WITH (NOLOCK) WHERE x.Mensaje = m.Id AND x.Usuario = @usuario)
ORDER BY m.Id DESC;";

        public Task<List<CandidataVerificacionAsesor>> LeerCandidatasAsync(string usuarioLibro, bool enRevision) => Ejecutar(
            SQL_CANDIDATAS,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = MAXIMO_CANDIDATAS;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro ?? string.Empty, 50);
                c.Parameters.Add("@enRevision", SqlDbType.Bit).Value = enRevision;
            },
            async l =>
            {
                List<CandidataVerificacionAsesor> r = new List<CandidataVerificacionAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Add(new CandidataVerificacionAsesor { Mensaje = LeerMensaje(l), VersionesTextos = Cad(l, 10), Estado = Cad(l, 11), Votos = l.GetInt32(12) });
                }
                return r;
            });

        internal const string SQL_MENSAJE = @"
SELECT " + COLUMNAS_MENSAJE + @" FROM dbo.BuscadorAsesorMensajes m WITH (NOLOCK)
LEFT JOIN dbo.BuscadorAsesorRetos r WITH (NOLOCK) ON r.Mensaje = m.Id WHERE m.Id = @id;";

        public Task<MensajeJuegoAsesor> LeerMensajeAsync(int mensaje) => Ejecutar(
            SQL_MENSAJE,
            c => c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje,
            async l =>
            {
                if (!await l.ReadAsync().ConfigureAwait(false))
                {
                    return null;
                }
                MensajeJuegoAsesor m = LeerMensaje(l);
                m.VersionesTextos = Cad(l, 10);
                return m;
            });

        internal const string SQL_CARTAS_HOY = @"
SELECT (SELECT COUNT(*) FROM dbo.BuscadorAsesorRetosVistos WITH (NOLOCK) WHERE Usuario = @usuario AND Dia = @dia),
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorVerificacionesVotos WITH (NOLOCK) WHERE Usuario = @usuario AND Fecha >= @dia AND Fecha < DATEADD(day, 1, CAST(@dia AS datetime)));";

        public Task<Tuple<int, int>> CartasDeHoyAsync(string usuarioLibro, DateTime dia) => Ejecutar(
            SQL_CARTAS_HOY,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@dia", SqlDbType.Date).Value = dia.Date;
            },
            async l => await l.ReadAsync().ConfigureAwait(false) ? Tuple.Create(l.GetInt32(0), l.GetInt32(1)) : Tuple.Create(0, 0));

        internal static readonly string SQL_LEER_PARA_VOTAR = @"
SET XACT_ABORT ON;
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorVerificaciones WITH (UPDLOCK, HOLDLOCK) WHERE Mensaje = @id)
    INSERT dbo.BuscadorAsesorVerificaciones (Mensaje, Seguridad, VersionesTextos) VALUES (@id, @seguridad, @versiones);
SELECT v.Estado FROM dbo.BuscadorAsesorVerificaciones v WITH (UPDLOCK, HOLDLOCK) WHERE v.Mensaje = @id;
SELECT x.Usuario, x.Voto, x.Motivo, x.Fecha FROM dbo.BuscadorAsesorVerificacionesVotos x WITH (UPDLOCK, HOLDLOCK) WHERE x.Mensaje = @id ORDER BY x.Id;
" + string.Format(CultureInfo.InvariantCulture, RepositorioGestionAsesorSql.SQL_CONTROL,
            "AND t.Usuario IN (SELECT x.Usuario FROM dbo.BuscadorAsesorVerificacionesVotos x WHERE x.Mensaje = @id UNION SELECT @usuario)") + @"
SELECT COUNT(*) FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK)
WHERE Usuario = @usuario AND Concepto = @noLoSe AND Puntos > 0 AND Fecha >= @dia AND Fecha < DATEADD(day, 1, @dia);
SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario;";

        internal const string SQL_VOTO = @"
INSERT dbo.BuscadorAsesorVerificacionesVotos (Mensaje, Usuario, Voto, Motivo) VALUES (@id, @usuario, @voto, @motivo);";

        internal const string SQL_ESTADO = @"
UPDATE dbo.BuscadorAsesorVerificaciones SET Estado = @estado, DecididaPor = @decididaPor, MotivoDecision = @motivoDecision, FechaEstado = GETDATE()
WHERE Mensaje = @id;";

        internal static string SqlEscritura(PlanVerificacionAsesor plan)
        {
            StringBuilder sb = new StringBuilder(SQL_VOTO);
            if (plan.CambiaEstado)
            {
                _ = sb.Append(SQL_ESTADO);
            }
            for (int i = 0; i < plan.Lineas.Count; i++)
            {
                _ = sb.AppendFormat(CultureInfo.InvariantCulture, RepositorioGestionAsesorSql.SQL_LINEA_PLAN, "@l" + i);
            }
            return sb.Append("\nSELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario;").ToString();
        }

        private static void ParametrosEscritura(SqlCommand c, int mensaje, PlanVerificacionAsesor plan)
        {
            c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje;
            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(plan.Usuario, 50);
            c.Parameters.Add("@voto", SqlDbType.VarChar, 10).Value = plan.Voto;
            c.Parameters.Add("@motivo", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.Motivo, 500));
            if (plan.CambiaEstado)
            {
                c.Parameters.Add("@estado", SqlDbType.VarChar, 25).Value = plan.Estado;
                c.Parameters.Add("@decididaPor", SqlDbType.VarChar, 70).Value = Db(Recortar(plan.DecididaPor, 70));
                c.Parameters.Add("@motivoDecision", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.MotivoDecision, 500));
            }
            RepositorioGestionAsesorSql.ParametrosLineas(c, plan.Lineas);
        }

        private static async Task<ResultadoVerificacionAsesor> LeerParaVotar(SqlCommand c, EstadoVerificacionAsesor e)
        {
            using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
            {
                if (await l.ReadAsync().ConfigureAwait(false))
                {
                    e.Estado = Cad(l, 0);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    e.Votos.Add(new VotoLeidoAsesor { Usuario = Cad(l, 0), Voto = Cad(l, 1), Motivo = Cad(l, 2), Fecha = l.GetDateTime(3), FechaModificacion = l.GetDateTime(3) });
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    e.Control[Cad(l, 0)] = new ControlVotanteAsesor { Contestadas = l.GetInt32(1), Aciertos = l.GetInt32(2) };
                }
                await l.NextResultAsync().ConfigureAwait(false);
                if (await l.ReadAsync().ConfigureAwait(false))
                {
                    e.NoLoSeHoy = l.GetInt32(0);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                return new ResultadoVerificacionAsesor { TotalAntes = await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0 };
            }
        }

        public async Task<ResultadoVerificacionAsesor> VotarAsync(int mensaje, string usuarioLibro, DateTime dia, bool seguridad, string versionesTextos,
            Func<EstadoVerificacionAsesor, PlanVerificacionAsesor> planificar)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                {
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlTransaction transaccion = conexion.BeginTransaction(IsolationLevel.ReadCommitted))
                    {
                        EstadoVerificacionAsesor e = new EstadoVerificacionAsesor();
                        ResultadoVerificacionAsesor r;
                        using (SqlCommand c = new SqlCommand(SQL_LEER_PARA_VOTAR, conexion, transaccion))
                        {
                            c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje;
                            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                            c.Parameters.Add("@seguridad", SqlDbType.Bit).Value = seguridad;
                            c.Parameters.Add("@versiones", SqlDbType.VarChar, 200).Value = Db(Recortar(versionesTextos, 200));
                            c.Parameters.Add("@noLoSe", SqlDbType.VarChar, 20).Value = ConceptosPuntosAsesor.VERIFICAR_NO_LO_SE;
                            c.Parameters.Add("@dia", SqlDbType.DateTime).Value = dia.Date;
                            r = await LeerParaVotar(c, e).ConfigureAwait(false);
                        }
                        r.Plan = planificar(e); // si no se puede (ya votada, cerrada), lanza y no se guarda nada
                        using (SqlCommand c = new SqlCommand(SqlEscritura(r.Plan), conexion, transaccion))
                        {
                            ParametrosEscritura(c, mensaje, r.Plan);
                            r.TotalDespues = Convert.ToInt32(await c.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                        }
                        transaccion.Commit();
                        return r;
                    }
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorVerificacionesSinTablasException(ex);
            }
        }

        internal const string SQL_CONTAR = "SELECT Estado, COUNT(*) FROM dbo.BuscadorAsesorVerificaciones WITH (NOLOCK) GROUP BY Estado;";

        public Task<Dictionary<string, int>> ContarAsync() => Ejecutar(
            SQL_CONTAR,
            null,
            async l =>
            {
                Dictionary<string, int> r = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r[Cad(l, 0)] = l.GetInt32(1);
                }
                return r;
            });

        internal const string SQL_LEER = @"
DECLARE @ids TABLE (Id int NOT NULL PRIMARY KEY);
INSERT @ids SELECT TOP (@maximo) Mensaje FROM dbo.BuscadorAsesorVerificaciones WITH (NOLOCK) WHERE Estado = @estado ORDER BY ISNULL(FechaEstado, FechaAlta) DESC;
SELECT " + COLUMNAS_MENSAJE + @", v.Estado, v.Seguridad, v.DecididaPor, v.FechaEstado
FROM @ids i JOIN dbo.BuscadorAsesorMensajes m WITH (NOLOCK) ON m.Id = i.Id
JOIN dbo.BuscadorAsesorVerificaciones v WITH (NOLOCK) ON v.Mensaje = m.Id
LEFT JOIN dbo.BuscadorAsesorRetos r WITH (NOLOCK) ON r.Mensaje = m.Id
ORDER BY ISNULL(v.FechaEstado, v.FechaAlta) DESC;
SELECT x.Mensaje, x.Usuario, x.Voto, x.Motivo, x.Fecha FROM dbo.BuscadorAsesorVerificacionesVotos x WITH (NOLOCK) WHERE x.Mensaje IN (SELECT Id FROM @ids) ORDER BY x.Id;";

        public Task<List<VerificacionLeidaAsesor>> LeerAsync(string estado, int maximo) => Ejecutar(
            SQL_LEER,
            c =>
            {
                c.Parameters.Add("@estado", SqlDbType.VarChar, 25).Value = estado;
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo;
            },
            async l =>
            {
                List<VerificacionLeidaAsesor> r = new List<VerificacionLeidaAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Add(new VerificacionLeidaAsesor
                    {
                        Mensaje = LeerMensaje(l),
                        Estado = Cad(l, 11),
                        Seguridad = l.GetBoolean(12),
                        DecididaPor = Cad(l, 13),
                        FechaEstado = l.IsDBNull(14) ? (DateTime?)null : l.GetDateTime(14)
                    });
                }
                Dictionary<int, VerificacionLeidaAsesor> porId = r.ToDictionary(v => v.Mensaje.Id);
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    if (porId.TryGetValue(l.GetInt32(0), out VerificacionLeidaAsesor v))
                    {
                        v.Votos.Add(new VotoLeidoAsesor { Usuario = Cad(l, 1), Voto = Cad(l, 2), Motivo = Cad(l, 3), Fecha = l.GetDateTime(4) });
                    }
                }
                return r;
            });
    }
}
