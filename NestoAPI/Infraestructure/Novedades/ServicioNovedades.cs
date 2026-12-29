using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Novedades
{
    /// <summary>
    /// Issue Nesto#372: la tabla Novedades no está en el EDMX a propósito; es una tabla satélite
    /// de solo lectura para la API y se consulta con SqlQuery para no tocar el designer.
    /// Las entradas se insertan por SQL al publicar cada versión (ver Scripts/Issue372_Novedades.sql).
    ///
    /// <para>NestoAPI#526: las sugerencias de los usuarios son filas SIN versión
    /// (Scripts/Issue526_SugerenciasNovedades.sql).</para>
    /// </summary>
    public class ServicioNovedades : IServicioNovedades
    {
        private const string COLUMNAS_SUGERENCIA =
            "Id, Version, Fecha, Categoria, Titulo, Descripcion, Ambito, TextoOriginal, SugeridaNombre, SugeridaFecha, Estado, SugeridaPor, " +
            "CAST(CASE WHEN Imagen IS NULL THEN 0 ELSE 1 END AS bit) AS TieneImagen, " +
            // NestoAPI#558 (Scripts/Issue558_IncidenciasNovedades.sql)
            "Contexto, " +
            // Quick win (descartadas invisibles): la última actividad, para que el autor siga viendo su
            // descartada 30 días (ReglasSugerenciasNovedades.SeVeEnLaLista)
            "Fecha_Modificación AS FechaModificacion, " +
            "(SELECT MAX(c.Fecha) FROM NovedadesComentarios c WHERE c.NovedadId = Novedades.Id AND c.Borrado = 0) AS FechaUltimoComentario";

        public List<NovedadDTO> LeerNovedadesPublicadas()
        {
            using (NVEntities db = new NVEntities())
            {
                // NestoAPI#526: sin versión es una sugerencia; nunca sale en el changelog ni en el popup
                return db.Database.SqlQuery<NovedadFila>(
                    "SELECT Id, Version, Fecha, Categoria, Titulo, Descripcion, Ambito " +
                    "FROM Novedades WHERE Publicada = 1 AND Version IS NOT NULL").ToList()
                    .Select(f => f.ADto()).ToList();
            }
        }

        public NovedadDTO LeerNovedadPublicada(int id)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<NovedadFila>(
                    "SELECT Id, Version, Fecha, Categoria, Titulo, Descripcion, Ambito " +
                    "FROM Novedades WHERE Id = @id AND Publicada = 1 AND Version IS NOT NULL",
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }).ToList()
                    .Select(f => f.ADto()).FirstOrDefault();
            }
        }

        public NovedadConSugerenciaFila LeerSugerencia(int id)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<NovedadConSugerenciaFila>(
                    "SELECT " + COLUMNAS_SUGERENCIA + " FROM Novedades WHERE Id = @id AND Publicada = 1 AND Version IS NULL",
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }).ToList().FirstOrDefault();
            }
        }

        public Dictionary<int, string> LeerPerfiles()
        {
            // Sugerencia 551: consulta aparte (y no una columna más en la de arriba) para que, mientras no se
            // lance el script de la columna, las novedades sigan saliendo, para todos.
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<PerfilesNovedadFila>(
                    "SELECT Id, Perfiles FROM Novedades WHERE Perfiles IS NOT NULL AND LTRIM(RTRIM(Perfiles)) <> N''")
                    .ToList()
                    .GroupBy(f => f.Id)
                    .ToDictionary(g => g.Key, g => g.First().Perfiles);
            }
        }

        public bool GuardarPerfiles(int novedadId, string perfiles, string usuario)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.ExecuteSqlCommand(@"
                    UPDATE Novedades SET
                        Perfiles = @perfiles,
                        Usuario = @usuario,
                        Fecha_Modificación = GETDATE()
                    WHERE Id = @id;",
                    new SqlParameter("@perfiles", SqlDbType.NVarChar, ReglasPerfilesNovedades.LONGITUD_COLUMNA) { Value = (object)perfiles ?? DBNull.Value },
                    new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(usuario, 50) },
                    new SqlParameter("@id", novedadId)) > 0;
            }
        }

        public List<NovedadConSugerenciaFila> LeerSugerencias(bool incluirCerradas)
        {
            string filtroEstado = incluirCerradas ? string.Empty : " AND Estado IN ('Pendiente', 'Aceptada')";
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<NovedadConSugerenciaFila>(
                    "SELECT " + COLUMNAS_SUGERENCIA + " FROM Novedades " +
                    "WHERE Publicada = 1 AND Version IS NULL" + filtroEstado).ToList();
            }
        }

        public int CrearSugerencia(SugerenciaNovedadAGrabar s)
        {
            using (NVEntities db = new NVEntities())
            {
                const string INSERT = @"
                    INSERT INTO Novedades (Version, Fecha, Categoria, Titulo, Descripcion, Ambito, Publicada, Usuario,
                                           TextoOriginal, Imagen, ImagenTipo, SugeridaPor, SugeridaNombre, SugeridaFecha, Estado, Contexto)
                    OUTPUT CAST(INSERTED.Id AS int) {0}
                    VALUES (NULL, CAST(GETDATE() AS date), @categoria, @titulo, NULL, @ambito, 1, @usuarioCorto,
                            @texto, @imagen, @tipo, @usuario, @nombre, SYSDATETIME(), 'Pendiente', @contexto);";
                // NestoAPI#650: la privada se crea y se marca en la misma transacción (la marca, con SQL dinámico
                // porque la columna puede no existir aún; el controlador lo comprueba antes). La pública, como siempre.
                // NestoAPI#936: los invitados, en esa misma transacción (o se crea con ellos o no se crea).
                var parametrosInvitados = new List<SqlParameter>();
                string sqlInvitados = s.Privada ? RepositorioInvitadosNovedadesSql.SqlAnadir(s.Invitados, s.SugeridaPor, parametrosInvitados) : string.Empty;
                string sql = !s.Privada
                    ? string.Format(INSERT, string.Empty)
                    : "SET XACT_ABORT ON; BEGIN TRAN; DECLARE @nueva TABLE (Id int); " +
                      string.Format(INSERT, "INTO @nueva (Id)") +
                      " DECLARE @id int = (SELECT Id FROM @nueva);" +
                      " EXEC sp_executesql N'UPDATE dbo.Novedades SET Privada = 1 WHERE Id = @id', N'@id int', @id;" +
                      sqlInvitados +
                      " COMMIT; SET XACT_ABORT OFF; SELECT @id;";
                var parametros = new List<SqlParameter>
                {
                    // NestoAPI#558: Incidencia para «Algo no funciona»; si no, Nuevo como siempre
                    new SqlParameter("@categoria", SqlDbType.NVarChar, 20) { Value = string.IsNullOrWhiteSpace(s.Categoria) ? ReglasSugerenciasNovedades.CATEGORIA_SUGERENCIA : s.Categoria },
                    new SqlParameter("@contexto", SqlDbType.NVarChar, -1) { Value = (object)s.Contexto ?? DBNull.Value },
                    new SqlParameter("@titulo", SqlDbType.NVarChar, 200) { Value = s.Titulo },
                    new SqlParameter("@ambito", SqlDbType.NVarChar, 20) { Value = s.Ambito },
                    new SqlParameter("@usuarioCorto", SqlDbType.NVarChar, 50) { Value = Recortar(s.SugeridaPor, 50) },
                    new SqlParameter("@usuario", SqlDbType.NVarChar, 128) { Value = s.SugeridaPor },
                    new SqlParameter("@texto", SqlDbType.NVarChar, 2000) { Value = s.TextoOriginal },
                    new SqlParameter("@imagen", SqlDbType.VarBinary, -1) { Value = (object)s.Imagen ?? DBNull.Value },
                    new SqlParameter("@tipo", SqlDbType.VarChar, 30) { Value = (object)s.ImagenTipo ?? DBNull.Value },
                    new SqlParameter("@nombre", SqlDbType.NVarChar, 100) { Value = s.SugeridaNombre }
                };
                parametros.AddRange(parametrosInvitados);
                return db.Database.SqlQuery<int>(sql, parametros.ToArray()).Single();
            }
        }

        public bool ActualizarSugerencia(int id, ActualizarSugerenciaNovedadDTO cambios, string usuario)
        {
            // Solo se tocan las sugerencias (TextoOriginal informado), y nunca el texto del usuario.
            // ISNULL: lo que llega a null se queda como estaba.
            using (NVEntities db = new NVEntities())
            {
                return db.Database.ExecuteSqlCommand(@"
                    UPDATE Novedades SET
                        Titulo = ISNULL(@titulo, Titulo),
                        Descripcion = ISNULL(@descripcion, Descripcion),
                        Estado = ISNULL(@estado, Estado),
                        Version = ISNULL(@version, Version),
                        -- NestoAPI#703: al implementarla, el ámbito del programa de esa versión
                        Ambito = ISNULL(@ambito, Ambito),
                        -- NestoAPI#558: la incidencia que recibe versión es que ya está corregida
                        Categoria = ISNULL(@categoria, CASE WHEN @version IS NOT NULL AND Categoria = N'Incidencia' THEN N'Corregido' ELSE Categoria END),
                        Usuario = @usuario,
                        Fecha_Modificación = GETDATE()
                    WHERE Id = @id AND TextoOriginal IS NOT NULL;",
                    new SqlParameter("@titulo", SqlDbType.NVarChar, 200) { Value = (object)cambios.Titulo ?? DBNull.Value },
                    new SqlParameter("@descripcion", SqlDbType.NVarChar, 1000) { Value = (object)cambios.Descripcion ?? DBNull.Value },
                    new SqlParameter("@estado", SqlDbType.VarChar, 20) { Value = (object)cambios.Estado ?? DBNull.Value },
                    new SqlParameter("@version", SqlDbType.VarChar, 23) { Value = (object)cambios.Version ?? DBNull.Value },
                    new SqlParameter("@ambito", SqlDbType.NVarChar, 20) { Value = (object)cambios.Ambito ?? DBNull.Value },
                    new SqlParameter("@categoria", SqlDbType.NVarChar, 20) { Value = (object)cambios.Categoria ?? DBNull.Value },
                    new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(usuario, 50) },
                    new SqlParameter("@id", id)) > 0;
            }
        }

        public string LeerAmbitoSugerencia(int id)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<string>(
                    "SELECT Ambito FROM Novedades WHERE Id = @id AND TextoOriginal IS NOT NULL",
                    new SqlParameter("@id", id)).FirstOrDefault()?.Trim();
            }
        }

        public ImagenComentarioNovedad LeerImagen(int novedadId)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<ImagenComentarioNovedad>(
                    "SELECT Imagen, ImagenTipo FROM Novedades WHERE Id = @id AND Publicada = 1 AND Imagen IS NOT NULL",
                    new SqlParameter("@id", novedadId)).FirstOrDefault();
            }
        }

        public List<NovedadConSugerenciaFila> Buscar(IReadOnlyList<string> palabras)
        {
            if (palabras == null || palabras.Count == 0)
            {
                return new List<NovedadConSugerenciaFila>();
            }
            // Cada palabra tiene que estar en el título, la descripción o el texto del usuario, sin
            // distinguir mayúsculas ni tildes («camion» encuentra «camión»).
            List<SqlParameter> parametros = new List<SqlParameter>();
            List<string> condiciones = new List<string>();
            for (int i = 0; i < palabras.Count; i++)
            {
                string nombre = "@p" + i;
                parametros.Add(new SqlParameter(nombre, SqlDbType.NVarChar, 200) { Value = ReglasSugerenciasNovedades.PatronLike(palabras[i]) });
                condiciones.Add("(Titulo COLLATE Latin1_General_CI_AI LIKE " + nombre +
                                " OR ISNULL(Descripcion, N'') COLLATE Latin1_General_CI_AI LIKE " + nombre +
                                " OR ISNULL(TextoOriginal, N'') COLLATE Latin1_General_CI_AI LIKE " + nombre + ")");
            }
            string sql = "SELECT TOP (" + ReglasSugerenciasNovedades.MAXIMO_RESULTADOS + ") " + COLUMNAS_SUGERENCIA +
                         " FROM Novedades WHERE Publicada = 1 AND " + string.Join(" AND ", condiciones) +
                         " ORDER BY Fecha DESC, Id DESC";
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<NovedadConSugerenciaFila>(sql, parametros.ToArray()).ToList();
            }
        }

        public List<ErrorElmahResumen> LeerErroresElmah(IReadOnlyList<string> usuarios, DateTime desdeUtc, int maximo)
        {
            if (usuarios == null || usuarios.Count == 0 || maximo <= 0)
            {
                return new List<ErrorElmahResumen>();
            }
            List<SqlParameter> parametros = new List<SqlParameter>
            {
                new SqlParameter("@desde", SqlDbType.DateTime) { Value = desdeUtc }
            };
            List<string> nombres = new List<string>();
            for (int i = 0; i < usuarios.Count; i++)
            {
                string nombre = "@u" + i;
                nombres.Add(nombre);
                parametros.Add(new SqlParameter(nombre, SqlDbType.NVarChar, 100) { Value = usuarios[i] });
            }
            // NOLOCK: es solo diagnóstico y no debe esperar a nadie (ni bloquear a ELMAH mientras escribe)
            string sql = "SELECT TOP (" + maximo + ") TimeUtc, Type, Message FROM dbo.ELMAH_Error WITH (NOLOCK) " +
                         "WHERE TimeUtc >= @desde AND [User] IN (" + string.Join(", ", nombres) + ") ORDER BY TimeUtc DESC";
            using (NVEntities db = new NVEntities())
            {
                db.Database.CommandTimeout = 10;
                return db.Database.SqlQuery<ErrorElmahResumen>(sql, parametros.ToArray()).ToList();
            }
        }

        // NestoAPI#650: la columna Privada se lee y se escribe con SQL dinámico para que, mientras no se lance
        // Scripts/Issue650_SugerenciasPrivadas.sql, nada falle (un SELECT con la columna no compilaría).
        private const string EXISTE_COLUMNA_PRIVADA = "COL_LENGTH('dbo.Novedades', 'Privada') IS NOT NULL";

        public List<SugerenciaPrivadaFila> LeerPrivadas()
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<SugerenciaPrivadaFila>(
                    "IF " + EXISTE_COLUMNA_PRIVADA + " " +
                    "EXEC sp_executesql N'SELECT Id, SugeridaPor, SugeridaNombre FROM dbo.Novedades WHERE Privada = 1' " +
                    "ELSE SELECT CAST(0 AS int) AS Id, CAST(NULL AS nvarchar(128)) AS SugeridaPor, " +
                    "CAST(NULL AS nvarchar(100)) AS SugeridaNombre WHERE 1 = 0").ToList();
            }
        }

        public bool AdmitePrivadas()
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<bool>(
                    "SELECT CAST(CASE WHEN " + EXISTE_COLUMNA_PRIVADA + " THEN 1 ELSE 0 END AS bit)").Single();
            }
        }

        public bool GuardarPrivada(int id, bool privada, string usuario)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<int>(
                    "IF " + EXISTE_COLUMNA_PRIVADA + " " +
                    "EXEC sp_executesql N'UPDATE dbo.Novedades SET Privada = @privada, Usuario = @usuario, Fecha_Modificación = GETDATE() " +
                    "WHERE Id = @id AND TextoOriginal IS NOT NULL; SELECT CAST(@@ROWCOUNT AS int);', " +
                    "N'@privada bit, @usuario nvarchar(50), @id int', @privada, @usuario, @id " +
                    "ELSE SELECT CAST(0 AS int)",
                    new SqlParameter("@privada", SqlDbType.Bit) { Value = privada },
                    new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(usuario, 50) },
                    new SqlParameter("@id", id)).Single() > 0;
            }
        }

        private static string Recortar(string texto, int longitud)
        {
            string limpio = (texto ?? string.Empty).Trim();
            return limpio.Length <= longitud ? limpio : limpio.Substring(0, longitud);
        }
    }
}
