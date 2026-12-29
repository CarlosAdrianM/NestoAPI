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
    /// <summary>Las dudas técnicas para formadoras (Scripts/BuscadorAsesorDudas.sql), por ADO.NET como el resto del asesor.</summary>
    public interface IRepositorioDudasAsesor
    {
        /// <summary>La crea; null si ya hay una sin decidir con los mismos criterios.</summary>
        Task<int?> CrearAsync(DudaTecnicaNueva duda);
        /// <summary>Con sus criterios y sus respuestas, la más reciente primero. <paramref name="soloAbiertas"/>: las que aún pueden cambiar.</summary>
        Task<List<DudaTecnicaLeida>> LeerAsync(bool soloAbiertas, string estado, int maximo);
        /// <summary>
        /// Todo o nada: lee la duda, sus respuestas, sus criterios y sus apuntes con bloqueo, <paramref name="planificar"/> dice qué hacer y se
        /// escribe en la misma transacción. Lo que lance <paramref name="planificar"/> la deshace.
        /// </summary>
        Task<ResultadoEscrituraDudaTecnica> ContestarAsync(int id, string usuarioLibro, Func<EstadoDudaTecnica, PlanDudaTecnica> planificar);
    }

    public class RepositorioDudasAsesorSql : IRepositorioDudasAsesor
    {
        private readonly string cadenaConexion;

        public RepositorioDudasAsesorSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioDudasAsesorSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioDudasAsesorSql(origen.ConnectionString);
        }

        private static string Cad(SqlDataReader l, int i) => l.IsDBNull(i) ? null : Convert.ToString(l.GetValue(i), CultureInfo.InvariantCulture)?.TrimEnd();
        private static object Db(object o) => o ?? DBNull.Value;
        private static string Recortar(string s, int n) => s == null ? null : s.Length > n ? s.Substring(0, n) : s;

        internal const string SQL_CREAR = @"
SET XACT_ABORT ON;
BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorDudas WITH (UPDLOCK, HOLDLOCK)
    WHERE Estado <> 'Decidida' AND ((CriterioA = @a AND ISNULL(CriterioB, '') = ISNULL(@b, '')) OR (CriterioA = @b AND CriterioB = @a)))
    INSERT dbo.BuscadorAsesorDudas (CriterioA, CriterioB, Pregunta, OrigenA, FuenteA, AutorA, OrigenB, FuenteB, AutorB, UsuarioAlta)
    OUTPUT INSERTED.Id
    VALUES (@a, @b, @pregunta, @origenA, @fuenteA, @autorA, @origenB, @fuenteB, @autorB, @usuario);
COMMIT;";

        public async Task<int?> CrearAsync(DudaTecnicaNueva d)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                using (SqlCommand c = new SqlCommand(SQL_CREAR, conexion))
                {
                    c.Parameters.Add("@a", SqlDbType.VarChar, 100).Value = d.ClaveA;
                    c.Parameters.Add("@b", SqlDbType.VarChar, 100).Value = Db(d.ClaveB);
                    c.Parameters.Add("@pregunta", SqlDbType.NVarChar, 1000).Value = Recortar(d.Pregunta, 1000);
                    c.Parameters.Add("@origenA", SqlDbType.VarChar, 20).Value = Db(Recortar(d.OrigenA, 20));
                    c.Parameters.Add("@fuenteA", SqlDbType.NVarChar, 200).Value = Db(Recortar(d.FuenteA, 200));
                    c.Parameters.Add("@autorA", SqlDbType.NVarChar, 200).Value = Db(Recortar(d.AutorA, 200));
                    c.Parameters.Add("@origenB", SqlDbType.VarChar, 20).Value = Db(Recortar(d.OrigenB, 20));
                    c.Parameters.Add("@fuenteB", SqlDbType.NVarChar, 200).Value = Db(Recortar(d.FuenteB, 200));
                    c.Parameters.Add("@autorB", SqlDbType.NVarChar, 200).Value = Db(Recortar(d.AutorB, 200));
                    c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(d.UsuarioAlta ?? string.Empty, 50);
                    await conexion.OpenAsync().ConfigureAwait(false);
                    object id = await c.ExecuteScalarAsync().ConfigureAwait(false);
                    return id == null || id is DBNull ? (int?)null : Convert.ToInt32(id, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorDudasSinTablasException(ex);
            }
        }

        private const string COLUMNAS = @"d.Id, d.CriterioA, d.CriterioB, d.Pregunta, d.Estado, d.Decision, d.Explicacion, d.DecididaPor, d.EsFinal, d.Decidida,
       d.DesactivadoA, d.DesactivadoB, d.CriterioNuevo, d.UsuarioAlta, d.FechaAlta";

        private static DudaTecnicaLeida LeerDuda(SqlDataReader l) => new DudaTecnicaLeida
        {
            Id = l.GetInt32(0),
            ClaveA = Cad(l, 1),
            ClaveB = Cad(l, 2),
            Pregunta = Cad(l, 3),
            Estado = Cad(l, 4),
            Decision = Cad(l, 5),
            Explicacion = Cad(l, 6),
            DecididaPor = Cad(l, 7),
            EsFinal = l.GetBoolean(8),
            Decidida = l.IsDBNull(9) ? (DateTime?)null : l.GetDateTime(9),
            DesactivadoA = l.GetBoolean(10),
            DesactivadoB = l.GetBoolean(11),
            CriterioNuevo = Cad(l, 12),
            UsuarioAlta = Cad(l, 13),
            FechaAlta = l.GetDateTime(14)
        };

        private static CriterioLeidoAsesor LeerCriterio(SqlDataReader l) =>
            new CriterioLeidoAsesor { Clave = Cad(l, 0), Origen = Cad(l, 1), Datos = Cad(l, 2), Activo = l.GetBoolean(3) };

        private static RespuestaDadaDudaTecnicaDTO LeerRespuesta(SqlDataReader l) =>
            new RespuestaDadaDudaTecnicaDTO { Usuario = Cad(l, 1), Respuesta = Cad(l, 2), Explicacion = Cad(l, 3), Fecha = l.GetDateTime(4) };

        private static void PonerCriterios(DudaTecnicaLeida d, IReadOnlyDictionary<string, CriterioLeidoAsesor> criterios)
        {
            d.A = criterios.TryGetValue(d.ClaveA, out CriterioLeidoAsesor a) ? a : new CriterioLeidoAsesor { Clave = d.ClaveA };
            d.B = string.IsNullOrEmpty(d.ClaveB) ? null
                : criterios.TryGetValue(d.ClaveB, out CriterioLeidoAsesor b) ? b : new CriterioLeidoAsesor { Clave = d.ClaveB };
        }

        internal const string SQL_LEER = @"
DECLARE @ids TABLE (Id int NOT NULL PRIMARY KEY);
INSERT @ids SELECT TOP (@maximo) Id FROM dbo.BuscadorAsesorDudas
WHERE (@estado IS NULL OR Estado = @estado) AND (@abiertas = 0 OR EsFinal = 0) ORDER BY Id DESC;
SELECT " + COLUMNAS + @" FROM dbo.BuscadorAsesorDudas d WHERE d.Id IN (SELECT Id FROM @ids) ORDER BY d.Id DESC;
SELECT r.Duda, r.Usuario, r.Respuesta, r.Explicacion, r.FechaModificacion FROM dbo.BuscadorAsesorDudasRespuestas r
WHERE r.Duda IN (SELECT Id FROM @ids) ORDER BY r.Id;
SELECT RTRIM(k.Clave), RTRIM(k.Origen), k.Datos, k.Activo FROM dbo.BuscadorAsesorCriterios k
WHERE k.Clave IN (SELECT d.CriterioA FROM dbo.BuscadorAsesorDudas d WHERE d.Id IN (SELECT Id FROM @ids)
    UNION SELECT d.CriterioB FROM dbo.BuscadorAsesorDudas d WHERE d.CriterioB IS NOT NULL AND d.Id IN (SELECT Id FROM @ids));";

        public async Task<List<DudaTecnicaLeida>> LeerAsync(bool soloAbiertas, string estado, int maximo)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                using (SqlCommand c = new SqlCommand(SQL_LEER, conexion))
                {
                    c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo;
                    c.Parameters.Add("@estado", SqlDbType.VarChar, 12).Value = Db(estado);
                    c.Parameters.Add("@abiertas", SqlDbType.Bit).Value = soloAbiertas;
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
                    {
                        List<DudaTecnicaLeida> lista = new List<DudaTecnicaLeida>();
                        while (await l.ReadAsync().ConfigureAwait(false))
                        {
                            lista.Add(LeerDuda(l));
                        }
                        Dictionary<int, DudaTecnicaLeida> porId = lista.ToDictionary(d => d.Id);
                        await l.NextResultAsync().ConfigureAwait(false);
                        while (await l.ReadAsync().ConfigureAwait(false))
                        {
                            porId[l.GetInt32(0)].Respuestas.Add(LeerRespuesta(l));
                        }
                        Dictionary<string, CriterioLeidoAsesor> criterios = new Dictionary<string, CriterioLeidoAsesor>(StringComparer.OrdinalIgnoreCase);
                        await l.NextResultAsync().ConfigureAwait(false);
                        while (await l.ReadAsync().ConfigureAwait(false))
                        {
                            CriterioLeidoAsesor k = LeerCriterio(l);
                            criterios[k.Clave] = k;
                        }
                        lista.ForEach(d => PonerCriterios(d, criterios));
                        return lista;
                    }
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorDudasSinTablasException(ex);
            }
        }

        internal const string SQL_LEER_PARA_CONTESTAR = @"
SELECT " + COLUMNAS + @" FROM dbo.BuscadorAsesorDudas d WITH (UPDLOCK, HOLDLOCK) WHERE d.Id = @id;
SELECT r.Duda, r.Usuario, r.Respuesta, r.Explicacion, r.FechaModificacion FROM dbo.BuscadorAsesorDudasRespuestas r WITH (UPDLOCK, HOLDLOCK)
WHERE r.Duda = @id ORDER BY r.Id;
SELECT RTRIM(k.Clave), RTRIM(k.Origen), k.Datos, k.Activo FROM dbo.BuscadorAsesorCriterios k WITH (UPDLOCK, HOLDLOCK)
WHERE k.Clave = @nuevo OR k.Clave IN (SELECT CriterioA FROM dbo.BuscadorAsesorDudas WHERE Id = @id
    UNION SELECT CriterioB FROM dbo.BuscadorAsesorDudas WHERE Id = @id AND CriterioB IS NOT NULL);
SELECT o.CriterioA FROM dbo.BuscadorAsesorDudas o WHERE o.Id <> @id AND o.Decision IN ('ValeB', 'NingunaDeLasDos')
UNION SELECT o.CriterioB FROM dbo.BuscadorAsesorDudas o WHERE o.Id <> @id AND o.CriterioB IS NOT NULL AND o.Decision IN ('ValeA', 'NingunaDeLasDos');
SELECT DISTINCT p.Usuario FROM dbo.BuscadorAsesorPuntos p;
SELECT p.Usuario, p.Clave, p.Concepto, p.Puntos, p.Motivo FROM dbo.BuscadorAsesorPuntos p WITH (UPDLOCK) WHERE p.Clave LIKE @claves;";

        internal const string SQL_RESPUESTA = @"
UPDATE dbo.BuscadorAsesorDudasRespuestas SET Respuesta = @respuesta, Explicacion = @explicacion, FechaModificacion = GETDATE() WHERE Duda = @id AND Usuario = @usuario;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorDudasRespuestas (Duda, Usuario, Respuesta, Explicacion) VALUES (@id, @usuario, @respuesta, @explicacion);";

        internal const string SQL_DUDA = @"
UPDATE dbo.BuscadorAsesorDudas SET Estado = @estado, Decision = @decision, Explicacion = @explicacionDuda, DecididaPor = @decididaPor, EsFinal = @esFinal,
    Decidida = @decidida, DesactivadoA = @desactivadoA, DesactivadoB = @desactivadoB, CriterioNuevo = @criterioNuevo, FechaModificacion = GETDATE()
WHERE Id = @id;";

        /// <summary>Un criterio por parámetros {0}: activarlo o desactivarlo (como POST …/Criterios/{clave}/Activo) y su rastro; con Datos, crearlo.</summary>
        internal const string SQL_CRITERIO = @"
UPDATE dbo.BuscadorAsesorCriterios SET Activo = {0}a, Datos = ISNULL({0}d, Datos), Usuario = @usuario, Fecha = GETDATE() WHERE Clave = {0}k;
IF @@ROWCOUNT = 0 AND {0}d IS NOT NULL
    INSERT dbo.BuscadorAsesorCriterios (Clave, Origen, Datos, Activo, Usuario) VALUES ({0}k, 'Persona', {0}d, {0}a, @usuario);
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES ('BuscadorAsesorCriterio', {0}ra, {0}rn, @usuario);";

        /// <summary>Un apunte del libro por parámetros {0}: admite negativos y lleva su motivo. Uno por usuario y clave: nunca se acumula.</summary>
        internal const string SQL_LINEA = @"
UPDATE dbo.BuscadorAsesorPuntos SET Fecha = CASE WHEN Puntos = 0 AND {0}p <> 0 THEN GETDATE() ELSE Fecha END, Puntos = {0}p, Motivo = {0}m,
    UsuarioAlta = @usuario, FechaModificacion = GETDATE()
WHERE Usuario = {0}u AND Clave = {0}k;
IF @@ROWCOUNT = 0 AND {0}p <> 0
    INSERT dbo.BuscadorAsesorPuntos (Usuario, Clave, Concepto, Puntos, Motivo, UsuarioAlta) VALUES ({0}u, {0}k, {0}c, {0}p, {0}m, @usuario);";

        internal static string SqlEscritura(PlanDudaTecnica plan)
        {
            StringBuilder sb = new StringBuilder(SQL_RESPUESTA).Append(SQL_DUDA);
            for (int i = 0; i < plan.Criterios.Count; i++)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, SQL_CRITERIO, "@c" + i);
            }
            for (int i = 0; i < plan.Lineas.Count; i++)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, SQL_LINEA, "@l" + i);
            }
            return sb.Append("\nSELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario;").ToString();
        }

        private static void ParametrosEscritura(SqlCommand c, PlanDudaTecnica plan)
        {
            DudaTecnicaLeida d = plan.Duda;
            c.Parameters.Add("@id", SqlDbType.Int).Value = d.Id;
            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(plan.Usuario, 50);
            c.Parameters.Add("@respuesta", SqlDbType.VarChar, 20).Value = plan.Respuesta;
            c.Parameters.Add("@explicacion", SqlDbType.NVarChar, 2000).Value = Db(plan.Explicacion);
            c.Parameters.Add("@estado", SqlDbType.VarChar, 12).Value = d.Estado;
            c.Parameters.Add("@decision", SqlDbType.VarChar, 20).Value = Db(d.Decision);
            c.Parameters.Add("@explicacionDuda", SqlDbType.NVarChar, 2000).Value = Db(d.Explicacion);
            c.Parameters.Add("@decididaPor", SqlDbType.VarChar, 50).Value = Db(Recortar(d.DecididaPor, 50));
            c.Parameters.Add("@esFinal", SqlDbType.Bit).Value = d.EsFinal;
            c.Parameters.Add("@decidida", SqlDbType.DateTime).Value = Db(d.Decidida);
            c.Parameters.Add("@desactivadoA", SqlDbType.Bit).Value = d.DesactivadoA;
            c.Parameters.Add("@desactivadoB", SqlDbType.Bit).Value = d.DesactivadoB;
            c.Parameters.Add("@criterioNuevo", SqlDbType.VarChar, 100).Value = Db(d.CriterioNuevo);
            for (int i = 0; i < plan.Criterios.Count; i++)
            {
                CambioCriterioDudaTecnica k = plan.Criterios[i];
                c.Parameters.Add("@c" + i + "k", SqlDbType.VarChar, 100).Value = k.Clave;
                c.Parameters.Add("@c" + i + "a", SqlDbType.Bit).Value = k.Activo;
                c.Parameters.Add("@c" + i + "d", SqlDbType.NVarChar, -1).Value = Db(k.Datos);
                c.Parameters.Add("@c" + i + "ra", SqlDbType.NVarChar, -1).Value = Db(k.RastroAnterior);
                c.Parameters.Add("@c" + i + "rn", SqlDbType.NVarChar, -1).Value = Db(k.RastroNuevo);
            }
            for (int i = 0; i < plan.Lineas.Count; i++)
            {
                LineaDudaTecnica l = plan.Lineas[i];
                c.Parameters.Add("@l" + i + "u", SqlDbType.VarChar, 50).Value = Recortar(l.Usuario, 50);
                c.Parameters.Add("@l" + i + "k", SqlDbType.VarChar, 150).Value = Recortar(l.Clave, 150);
                c.Parameters.Add("@l" + i + "c", SqlDbType.VarChar, 20).Value = l.Concepto;
                c.Parameters.Add("@l" + i + "p", SqlDbType.Int).Value = l.Puntos;
                c.Parameters.Add("@l" + i + "m", SqlDbType.NVarChar, 500).Value = Db(Recortar(l.Motivo, 500));
            }
        }

        private static async Task<EstadoDudaTecnica> LeerEstado(SqlConnection conexion, SqlTransaction transaccion, int id)
        {
            string claveNuevo = ReglaTextoCriterioDuda.ClaveNuevo(id);
            EstadoDudaTecnica e = new EstadoDudaTecnica();
            using (SqlCommand c = new SqlCommand(SQL_LEER_PARA_CONTESTAR, conexion, transaccion))
            {
                c.Parameters.Add("@id", SqlDbType.Int).Value = id;
                c.Parameters.Add("@nuevo", SqlDbType.VarChar, 100).Value = claveNuevo;
                c.Parameters.Add("@claves", SqlDbType.VarChar, 150).Value = claveNuevo + "|%";
                using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    if (!await l.ReadAsync().ConfigureAwait(false))
                    {
                        return e;
                    }
                    e.Duda = LeerDuda(l);
                    await l.NextResultAsync().ConfigureAwait(false);
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        e.Duda.Respuestas.Add(LeerRespuesta(l));
                    }
                    Dictionary<string, CriterioLeidoAsesor> criterios = new Dictionary<string, CriterioLeidoAsesor>(StringComparer.OrdinalIgnoreCase);
                    await l.NextResultAsync().ConfigureAwait(false);
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        CriterioLeidoAsesor k = LeerCriterio(l);
                        criterios[k.Clave] = k;
                    }
                    PonerCriterios(e.Duda, criterios);
                    e.Nuevo = criterios.TryGetValue(claveNuevo, out CriterioLeidoAsesor nuevo) ? nuevo : null;
                    await l.NextResultAsync().ConfigureAwait(false);
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        e.DescartadosPorOtra.Add(Cad(l, 0));
                    }
                    await l.NextResultAsync().ConfigureAwait(false);
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        e.UsuariosConocidos.Add(Cad(l, 0));
                    }
                    await l.NextResultAsync().ConfigureAwait(false);
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        e.Lineas.Add(new LineaDudaTecnica { Usuario = Cad(l, 0), Clave = Cad(l, 1), Concepto = Cad(l, 2), Puntos = l.GetInt32(3), Motivo = Cad(l, 4) });
                    }
                }
            }
            return e;
        }

        public async Task<ResultadoEscrituraDudaTecnica> ContestarAsync(int id, string usuarioLibro, Func<EstadoDudaTecnica, PlanDudaTecnica> planificar)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                {
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlTransaction transaccion = conexion.BeginTransaction(IsolationLevel.ReadCommitted))
                    {
                        PlanDudaTecnica plan = planificar(await LeerEstado(conexion, transaccion, id).ConfigureAwait(false));
                        int total;
                        using (SqlCommand c = new SqlCommand("SET XACT_ABORT ON;" + SqlEscritura(plan), conexion, transaccion))
                        {
                            ParametrosEscritura(c, plan);
                            total = Convert.ToInt32(await c.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
                        }
                        transaccion.Commit();
                        return new ResultadoEscrituraDudaTecnica { Plan = plan, Total = total };
                    }
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorDudasSinTablasException(ex);
            }
        }
    }
}
