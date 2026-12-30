using NestoAPI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
    /// <summary>
    /// El acceso a datos del juego del asesor (Scripts/BuscadorAsesorJuego.sql: dbo.BuscadorAsesorPuntos, …Retos y …RetosVistos, y las
    /// columnas Opciones y MotivosEchaEnFalta de las valoraciones) y lo que se lee de las tablas del asesor para el juego y las
    /// conversaciones. Lo que necesita las tablas del juego lanza <see cref="AsesorJuegoSinTablasException"/> si faltan.
    /// </summary>
    public interface IRepositorioJuegoAsesor
    {
        /// <summary>El punto de una pregunta nueva (si <paramref name="cuenta"/> y no ha llegado al tope del día) y el total. Juego.</summary>
        Task<PuntosPreguntaAsesorDTO> PuntuarPreguntaAsync(string usuarioLibro, int mensaje, bool cuenta, DateTime hoy);
        /// <summary>El mensaje con su respuesta y detalle (tablas del asesor); null si no existe.</summary>
        Task<MensajeJuegoAsesor> LeerMensajeAsync(int mensaje);
        /// <summary>Lo que ha decidido gestión del reto (null = la regla). Juego.</summary>
        Task<bool?> LeerRetoForzadoAsync(int mensaje);
        /// <summary>De esas referencias, las que existen y no están anuladas.</summary>
        Task<HashSet<string>> ProductosValidosAsync(IReadOnlyCollection<string> referencias);
        /// <summary>
        /// Guarda la valoración y sus puntos EN UNA TRANSACCIÓN: lee las demás valoraciones del mensaje (bloqueadas hasta el final), calcula
        /// el plan con <paramref name="calcular"/> y escribe la valoración y el libro. Juego.
        /// </summary>
        Task<ResultadoValoracionJuegoAsesor> GuardarValoracionConPuntosAsync(int mensaje, string usuario, ValoracionAsesorDTO valoracion,
            Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor> calcular);
        /// <summary>Los candidatos a reto de ese usuario (sin los que ha valorado ni los retirados), con si los vio hoy. Juego.</summary>
        Task<List<MensajeJuegoAsesor>> LeerCandidatosRetoAsync(string usuario, DateTime dia);
        /// <summary>Las preguntas de empleados que pueden servir de ejemplo (las últimas, con tope; lo demás lo decide ReglaEjemplosAsesor).</summary>
        Task<List<MensajeJuegoAsesor>> LeerCandidatosEjemplosAsync();
        Task MarcarRetoVistoAsync(string usuarioLibro, DateTime dia, int mensaje);
        Task GuardarRetoForzadoAsync(int mensaje, bool? apto, string usuario);
        Task<List<FilaPuntosUsuarioAsesor>> LeerPuntosUsuariosAsync(DateTime lunes, DateTime hoy);
        Task<int> TotalAsync(string usuarioLibro);
        /// <summary>Los últimos apuntes con puntos de ese usuario; los negativos, siempre entre ellos (29/12/26).</summary>
        Task<List<ApuntePuntosAsesorDTO>> LeerApuntesAsync(string usuarioLibro, int maximo);
        /// <summary>Un apunte a mano (Criterio o Ajuste): inserta o cambia la línea de esa clave. Devuelve el total después. Juego.</summary>
        Task<int> GuardarPuntosAManoAsync(LineaLibroAsesor linea, string motivo, string usuarioAlta);
        /// <summary>Las conversaciones de un empleado, de la más reciente (tablas del asesor).</summary>
        Task<List<CharlaResumenAsesorDTO>> LeerCharlasAsync(string usuario, int pagina, int tamano);
        /// <summary>Una conversación entera con las valoraciones de <paramref name="usuario"/>; null si no existe.</summary>
        Task<CharlaLeidaAsesor> LeerCharlaAsync(Guid charla, string usuario);
    }

    public class RepositorioJuegoAsesorSql : IRepositorioJuegoAsesor
    {
        internal const int ERROR_COLUMNA_NO_EXISTE = 207;
        internal const int MAXIMO_CANDIDATOS_RETO = 200;
        private const int PRODUCTOS_POR_CONSULTA = 500;
        private readonly string cadenaConexion;

        public RepositorioJuegoAsesorSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioJuegoAsesorSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioJuegoAsesorSql(origen.ConnectionString);
        }

        /// <summary>Un 208 (falta la tabla) o un 207 (falta una columna nueva): falta el script del juego.</summary>
        internal static bool EsSinTablasJuego(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is SqlException sql && (sql.Number == RepositorioAsesorSql.ERROR_OBJETO_NO_EXISTE || sql.Number == ERROR_COLUMNA_NO_EXISTE))
                {
                    return true;
                }
            }
            return false;
        }

        /// <param name="juego">Si usa las tablas del juego: entonces un 208/207 es <see cref="AsesorJuegoSinTablasException"/>; si no, el
        /// <see cref="AsesorSinTablasException"/> de siempre.</param>
        private async Task<T> Ejecutar<T>(string sql, Action<SqlCommand> parametros, Func<SqlDataReader, Task<T>> leer, bool juego, int segundos = 30)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                using (SqlCommand comando = new SqlCommand(sql, conexion) { CommandTimeout = segundos })
                {
                    parametros?.Invoke(comando);
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                    {
                        return await leer(lector).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (juego && EsSinTablasJuego(ex))
            {
                throw new AsesorJuegoSinTablasException(ex);
            }
            catch (Exception ex) when (!juego && RepositorioAsesorSql.EsSinTablas(ex))
            {
                throw new AsesorSinTablasException(ex);
            }
        }

        private static string Cad(SqlDataReader l, int i) => l.IsDBNull(i) ? null : l.GetString(i);
        private static string Recortar(string s, int n) => s == null ? null : s.Length > n ? s.Substring(0, n) : s;

        internal const string SQL_PREGUNTAR = @"
SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @ganados int = 0;
IF @cuenta = 1
   AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK) WHERE Usuario = @usuario AND Clave = @clave)
   AND (SELECT COUNT(*) FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK)
        WHERE Usuario = @usuario AND Concepto = @concepto AND Fecha >= @hoy AND Fecha < DATEADD(day, 1, @hoy) AND Puntos > 0) < @tope
BEGIN
    INSERT dbo.BuscadorAsesorPuntos (Usuario, Clave, Concepto, Puntos, Mensaje) VALUES (@usuario, @clave, @concepto, @puntos, @mensaje);
    SET @ganados = @puntos;
END
COMMIT;
SELECT @ganados, ISNULL((SELECT SUM(Puntos) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario), 0);";

        public Task<PuntosPreguntaAsesorDTO> PuntuarPreguntaAsync(string usuarioLibro, int mensaje, bool cuenta, DateTime hoy) => Ejecutar(
            SQL_PREGUNTAR,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = usuarioLibro;
                c.Parameters.Add("@clave", SqlDbType.VarChar, 150).Value = ReglaPuntosAsesor.Clave(mensaje, ConceptosPuntosAsesor.PREGUNTAR);
                c.Parameters.Add("@concepto", SqlDbType.VarChar, 20).Value = ConceptosPuntosAsesor.PREGUNTAR;
                c.Parameters.Add("@puntos", SqlDbType.Int).Value = ReglaPuntosAsesor.PUNTOS_PREGUNTAR;
                c.Parameters.Add("@tope", SqlDbType.Int).Value = ReglaPuntosAsesor.TOPE_PREGUNTAR_DIA;
                c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                c.Parameters.Add("@cuenta", SqlDbType.Bit).Value = cuenta;
                c.Parameters.Add("@hoy", SqlDbType.DateTime).Value = hoy.Date;
            },
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new PuntosPreguntaAsesorDTO { Ganados = l.GetInt32(0), Total = l.GetInt32(1) }
                : new PuntosPreguntaAsesorDTO(),
            true);

        internal const string SQL_MENSAJE = @"
SELECT m.Id, m.Charla, RTRIM(m.Usuario), RTRIM(m.Cliente), m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle
FROM dbo.BuscadorAsesorMensajes m WHERE m.Id = @id";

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
            Detalle = Cad(l, 8)
        };

        public Task<MensajeJuegoAsesor> LeerMensajeAsync(int mensaje) => Ejecutar(
            SQL_MENSAJE,
            c => c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje,
            async l => await l.ReadAsync().ConfigureAwait(false) ? LeerMensaje(l) : null,
            false);

        public Task<bool?> LeerRetoForzadoAsync(int mensaje) => Ejecutar(
            "SELECT Apto FROM dbo.BuscadorAsesorRetos WHERE Mensaje = @id",
            c => c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje,
            async l => await l.ReadAsync().ConfigureAwait(false) && !l.IsDBNull(0) ? l.GetBoolean(0) : (bool?)null,
            true);

        internal const string SQL_PRODUCTOS_VALIDOS = @"
SELECT RTRIM(p.[Número]) FROM Productos p
WHERE p.Empresa = @empresa AND p.[Número] IN ({0}) AND ISNULL(p.Estado, 0) >= 0";

        public async Task<HashSet<string>> ProductosValidosAsync(IReadOnlyCollection<string> referencias)
        {
            HashSet<string> r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> todas = (referencias ?? new List<string>()).Select(x => (x ?? string.Empty).Trim()).Where(x => x.Length > 0 && x.Length <= 15)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (int desde = 0; desde < todas.Count; desde += PRODUCTOS_POR_CONSULTA)
            {
                List<string> tanda = todas.Skip(desde).Take(PRODUCTOS_POR_CONSULTA).ToList();
                HashSet<string> leidas = await Ejecutar(
                    string.Format(SQL_PRODUCTOS_VALIDOS, string.Join(", ", tanda.Select((_, i) => "@p" + i))),
                    c =>
                    {
                        // Tipados como las columnas (char): con nvarchar SQL Server convertiría cada fila y no usaría el índice
                        c.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                        for (int i = 0; i < tanda.Count; i++)
                        {
                            c.Parameters.Add("@p" + i, SqlDbType.Char, 15).Value = tanda[i];
                        }
                    },
                    async l =>
                    {
                        HashSet<string> h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        while (await l.ReadAsync().ConfigureAwait(false))
                        {
                            h.Add(l.GetString(0).Trim());
                        }
                        return h;
                    },
                    false).ConfigureAwait(false);
                r.UnionWith(leidas);
            }
            return r;
        }

        /// <summary>
        /// La valoración leída por el nombre de sus columnas (las del juego pueden no estar: entonces quedan en null). Las listas y los
        /// juicios se guardan como JSON.
        /// </summary>
        internal static ValoracionAsesorDTO LeerValoracion(SqlDataReader l, out string usuario)
        {
            Dictionary<string, int> col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < l.FieldCount; i++)
            {
                col[l.GetName(i)] = i;
            }
            string C(string nombre) => col.TryGetValue(nombre, out int i) && !l.IsDBNull(i) ? Convert.ToString(l.GetValue(i), CultureInfo.InvariantCulture) : null;
            usuario = C("Usuario")?.Trim();
            return new ValoracionAsesorDTO
            {
                Nota = C("Nota")?.Trim(),
                Comentario = C("Comentario"),
                Daño = col.TryGetValue("Daño", out int d) && !l.IsDBNull(d) && l.GetBoolean(d),
                FaltaPreguntar = C("FaltaPreguntar"),
                ProductosOrden = Json<List<string>>(C("ProductosOrden")),
                ProductosEchaEnFalta = Json<List<string>>(C("ProductosEchaEnFalta")),
                Opciones = Json<List<JuicioOpcionAsesorDTO>>(C("Opciones")),
                MotivosEchaEnFalta = Json<Dictionary<string, string>>(C("MotivosEchaEnFalta"))
            };
        }

        private static T Json<T>(string s) where T : class
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return null;
            }
            try
            {
                return JsonConvert.DeserializeObject<T>(s);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal static string AJson(object o) => o == null ? null : JsonConvert.SerializeObject(o, Formatting.None);

        internal const string SQL_LEER_PARA_VALORAR = @"
SELECT v.* FROM dbo.BuscadorAsesorValoraciones v WITH (UPDLOCK, HOLDLOCK) WHERE v.Mensaje = @mensaje;
SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK) WHERE Mensaje = @mensaje AND Usuario = @libro;";

        internal const string SQL_GUARDAR_VALORACION = @"
UPDATE dbo.BuscadorAsesorValoraciones
SET Nota = @nota, Comentario = @comentario, [Daño] = @dano, FaltaPreguntar = @falta, ProductosOrden = @orden,
    ProductosEchaEnFalta = @echa, Opciones = @opciones, MotivosEchaEnFalta = @motivos, Fecha = GETDATE()
WHERE Mensaje = @mensaje AND Usuario = @usuario;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorValoraciones (Mensaje, Usuario, Nota, Comentario, [Daño], FaltaPreguntar, ProductosOrden, ProductosEchaEnFalta,
        Opciones, MotivosEchaEnFalta)
    VALUES (@mensaje, @usuario, @nota, @comentario, @dano, @falta, @orden, @echa, @opciones, @motivos);";

        /// <summary>Una línea del libro: la cambia si ya está (la fecha, solo si vuelve a puntuar) o la inserta.</summary>
        internal const string SQL_LINEA = @"
UPDATE dbo.BuscadorAsesorPuntos
SET Fecha = CASE WHEN Puntos <= 0 AND {0}p > 0 THEN GETDATE() ELSE Fecha END, Puntos = {0}p, FechaModificacion = GETDATE()
WHERE Usuario = {0}u AND Clave = {0}k AND Puntos <> {0}p;
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPuntos WHERE Usuario = {0}u AND Clave = {0}k)
    INSERT dbo.BuscadorAsesorPuntos (Usuario, Clave, Concepto, Puntos, Mensaje) VALUES ({0}u, {0}k, {0}c, {0}p, @mensaje);";

        internal const string SQL_RESULTADO_VALORACION = @"
SELECT Concepto, Puntos FROM dbo.BuscadorAsesorPuntos WHERE Mensaje = @mensaje AND Usuario = @libro AND Puntos <> 0;
SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @libro;";

        public async Task<ResultadoValoracionJuegoAsesor> GuardarValoracionConPuntosAsync(int mensaje, string usuario, ValoracionAsesorDTO v,
            Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor> calcular)
        {
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                {
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlTransaction transaccion = conexion.BeginTransaction(IsolationLevel.ReadCommitted))
                    {
                        ResultadoValoracionJuegoAsesor r = new ResultadoValoracionJuegoAsesor();
                        List<ValoracionLeidaAsesor> otras = new List<ValoracionLeidaAsesor>();
                        using (SqlCommand c = new SqlCommand(SQL_LEER_PARA_VALORAR, conexion, transaccion))
                        {
                            c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                            c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = libro;
                            using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
                            {
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    ValoracionAsesorDTO leida = LeerValoracion(l, out string quien);
                                    if (!ServicioAsesorBuscador.MismoUsuario(quien, usuario))
                                    {
                                        otras.Add(new ValoracionLeidaAsesor { Usuario = quien, Valoracion = leida });
                                    }
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    r.Antes = l.GetInt32(0);
                                }
                            }
                        }

                        PlanPuntosAsesor plan = calcular(otras) ?? new PlanPuntosAsesor();

                        using (SqlCommand c = new SqlCommand(SqlEscritura(plan, out Action<SqlCommand> parametros), conexion, transaccion))
                        {
                            c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
                            c.Parameters.Add("@nota", SqlDbType.VarChar, 10).Value = v.Nota;
                            c.Parameters.Add("@comentario", SqlDbType.NVarChar, 2000).Value = (object)Recortar(v.Comentario, 2000) ?? DBNull.Value;
                            c.Parameters.Add("@dano", SqlDbType.Bit).Value = v.Daño;
                            c.Parameters.Add("@falta", SqlDbType.NVarChar, 500).Value = (object)Recortar(v.FaltaPreguntar, 500) ?? DBNull.Value;
                            c.Parameters.Add("@orden", SqlDbType.NVarChar, -1).Value = (object)AJson(v.ProductosOrden) ?? DBNull.Value;
                            c.Parameters.Add("@echa", SqlDbType.NVarChar, -1).Value = (object)AJson(v.ProductosEchaEnFalta) ?? DBNull.Value;
                            c.Parameters.Add("@opciones", SqlDbType.NVarChar, -1).Value = (object)AJson(v.Opciones) ?? DBNull.Value;
                            c.Parameters.Add("@motivos", SqlDbType.NVarChar, -1).Value = (object)AJson(v.MotivosEchaEnFalta) ?? DBNull.Value;
                            parametros(c);
                            await c.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }

                        using (SqlCommand c = new SqlCommand(SQL_RESULTADO_VALORACION, conexion, transaccion))
                        {
                            c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                            c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = libro;
                            using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
                            {
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    r.Lineas.Add(new LineaLibroAsesor { Usuario = libro, Mensaje = mensaje, Concepto = l.GetString(0).Trim(), Puntos = l.GetInt32(1) });
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    r.Total = l.GetInt32(0);
                                }
                            }
                        }
                        transaccion.Commit();
                        return r;
                    }
                }
            }
            catch (Exception ex) when (EsSinTablasJuego(ex))
            {
                throw new AsesorJuegoSinTablasException(ex);
            }
        }

        /// <summary>
        /// El lote que escribe la valoración y el libro: una línea por cada una del plan (cambia o inserta) y, por cada usuario del plan, a
        /// 0 las de sus conceptos recalculados de ese mensaje que ya no están en el plan (no se borra nada).
        /// </summary>
        internal static string SqlEscritura(PlanPuntosAsesor plan, out Action<SqlCommand> parametros)
        {
            StringBuilder sql = new StringBuilder(SQL_GUARDAR_VALORACION);
            List<Action<SqlCommand>> acciones = new List<Action<SqlCommand>>();
            int n = 0;
            int u = 0;
            foreach (KeyValuePair<string, List<LineaLibroAsesor>> usuario in plan.PorUsuario)
            {
                string pu = "@zu" + u;
                string usuarioLibro = usuario.Key;
                acciones.Add(c => c.Parameters.Add(pu, SqlDbType.VarChar, 50).Value = usuarioLibro);
                List<string> claves = new List<string>();
                foreach (LineaLibroAsesor linea in usuario.Value)
                {
                    string prefijo = "@l" + n + "_";
                    sql.Append(string.Format(CultureInfo.InvariantCulture, SQL_LINEA, prefijo));
                    LineaLibroAsesor copia = linea;
                    acciones.Add(c =>
                    {
                        c.Parameters.Add(prefijo + "u", SqlDbType.VarChar, 50).Value = usuarioLibro;
                        c.Parameters.Add(prefijo + "k", SqlDbType.VarChar, 150).Value = Recortar(copia.Clave, 150);
                        c.Parameters.Add(prefijo + "c", SqlDbType.VarChar, 20).Value = copia.Concepto;
                        c.Parameters.Add(prefijo + "p", SqlDbType.Int).Value = copia.Puntos;
                    });
                    claves.Add(prefijo + "k");
                    n++;
                }
                IReadOnlyList<string> conceptos = plan.Conceptos.TryGetValue(usuario.Key, out IReadOnlyList<string> cs) ? cs : new string[0];
                if (conceptos.Count > 0)
                {
                    List<string> pc = new List<string>();
                    for (int i = 0; i < conceptos.Count; i++)
                    {
                        string nombre = "@zc" + u + "_" + i;
                        string concepto = conceptos[i];
                        acciones.Add(c => c.Parameters.Add(nombre, SqlDbType.VarChar, 20).Value = concepto);
                        pc.Add(nombre);
                    }
                    sql.Append("\nUPDATE dbo.BuscadorAsesorPuntos SET Puntos = 0, FechaModificacion = GETDATE() WHERE Mensaje = @mensaje AND Usuario = ")
                        .Append(pu).Append(" AND Puntos <> 0 AND Concepto IN (").Append(string.Join(", ", pc)).Append(")");
                    if (claves.Count > 0)
                    {
                        sql.Append(" AND Clave NOT IN (").Append(string.Join(", ", claves)).Append(")");
                    }
                    sql.Append(";");
                }
                u++;
            }
            parametros = c =>
            {
                foreach (Action<SqlCommand> a in acciones)
                {
                    a(c);
                }
            };
            return sql.ToString();
        }

        internal const string SQL_CANDIDATOS_RETO = @"
SELECT TOP (@maximo) m.Id, m.Charla, RTRIM(m.Usuario), RTRIM(m.Cliente), m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle,
       r.Apto,
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorValoraciones v WHERE v.Mensaje = m.Id) AS Valoraciones,
       (SELECT MAX(x.Fecha) FROM dbo.BuscadorAsesorRetosVistos x WHERE x.Usuario = @libro AND x.Dia = @dia AND x.Mensaje = m.Id) AS VistoHoy
FROM dbo.BuscadorAsesorMensajes m
LEFT JOIN dbo.BuscadorAsesorRetos r ON r.Mensaje = m.Id
WHERE m.EsContinuacion = 0 AND m.Cliente IS NULL AND m.Usuario <> @usuario
  AND (r.Apto IS NULL OR r.Apto = 1)
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorValoraciones v WHERE v.Mensaje = m.Id AND v.Usuario = @usuario)
ORDER BY m.Id DESC;";

        public Task<List<MensajeJuegoAsesor>> LeerCandidatosRetoAsync(string usuario, DateTime dia) => Ejecutar(
            SQL_CANDIDATOS_RETO,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = MAXIMO_CANDIDATOS_RETO;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
                c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = ReglaPuntosAsesor.UsuarioLibro(usuario);
                c.Parameters.Add("@dia", SqlDbType.Date).Value = dia.Date;
            },
            async l =>
            {
                List<MensajeJuegoAsesor> lista = new List<MensajeJuegoAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    MensajeJuegoAsesor m = LeerMensaje(l);
                    m.AptoForzado = l.IsDBNull(9) ? (bool?)null : l.GetBoolean(9);
                    m.Valoraciones = l.GetInt32(10);
                    m.VistoHoy = l.IsDBNull(11) ? (DateTime?)null : l.GetDateTime(11);
                    lista.Add(m);
                }
                return lista;
            },
            true);

        internal const int MAXIMO_CANDIDATOS_EJEMPLOS = 300;

        internal const string SQL_CANDIDATOS_EJEMPLOS = @"
SELECT TOP (@maximo) m.Id, m.Charla, RTRIM(m.Usuario), RTRIM(m.Cliente), m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle, r.Apto
FROM dbo.BuscadorAsesorMensajes m WITH (NOLOCK)
LEFT JOIN dbo.BuscadorAsesorRetos r WITH (NOLOCK) ON r.Mensaje = m.Id
WHERE m.EsContinuacion = 0 AND m.Cliente IS NULL AND LEN(m.Pregunta) BETWEEN @minimo AND @largo AND (r.Apto IS NULL OR r.Apto = 1)
ORDER BY m.Id DESC;";

        public Task<List<MensajeJuegoAsesor>> LeerCandidatosEjemplosAsync() => Ejecutar(
            SQL_CANDIDATOS_EJEMPLOS,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = MAXIMO_CANDIDATOS_EJEMPLOS;
                c.Parameters.Add("@minimo", SqlDbType.Int).Value = ReglaRetoAsesor.LARGO_MINIMO;
                c.Parameters.Add("@largo", SqlDbType.Int).Value = ReglaEjemplosAsesor.LARGO_MAXIMO;
            },
            async l =>
            {
                List<MensajeJuegoAsesor> lista = new List<MensajeJuegoAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    MensajeJuegoAsesor m = LeerMensaje(l);
                    m.AptoForzado = l.IsDBNull(9) ? (bool?)null : l.GetBoolean(9);
                    lista.Add(m);
                }
                return lista;
            },
            true);

        internal const string SQL_RETO_VISTO = @"
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorRetosVistos WHERE Usuario = @libro AND Dia = @dia AND Mensaje = @mensaje)
    INSERT dbo.BuscadorAsesorRetosVistos (Usuario, Dia, Mensaje) VALUES (@libro, @dia, @mensaje);
SELECT 1;";

        public Task MarcarRetoVistoAsync(string usuarioLibro, DateTime dia, int mensaje) => Ejecutar(
            SQL_RETO_VISTO,
            c =>
            {
                c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = usuarioLibro;
                c.Parameters.Add("@dia", SqlDbType.Date).Value = dia.Date;
                c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
            },
            async l => await l.ReadAsync().ConfigureAwait(false),
            true);

        internal const string SQL_RETO_FORZADO = @"
UPDATE dbo.BuscadorAsesorRetos SET Apto = @apto, Usuario = @usuario, Fecha = GETDATE() WHERE Mensaje = @mensaje;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorRetos (Mensaje, Apto, Usuario) VALUES (@mensaje, @apto, @usuario);
SELECT 1;";

        public Task GuardarRetoForzadoAsync(int mensaje, bool? apto, string usuario) => Ejecutar(
            SQL_RETO_FORZADO,
            c =>
            {
                c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                c.Parameters.Add("@apto", SqlDbType.Bit).Value = apto.HasValue ? (object)apto.Value : DBNull.Value;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
            },
            async l => await l.ReadAsync().ConfigureAwait(false),
            true);

        /// <summary>UNA consulta para el marcador entero: por usuario, el total, la semana, hoy y los mensajes en los que ha aportado.</summary>
        internal const string SQL_MARCADOR = @"
SELECT RTRIM(Usuario) AS Usuario,
       SUM(Puntos) AS Puntos,
       SUM(CASE WHEN Fecha >= @lunes THEN Puntos ELSE 0 END) AS PuntosSemana,
       SUM(CASE WHEN Fecha >= @hoy THEN Puntos ELSE 0 END) AS Hoy,
       COUNT(DISTINCT CASE WHEN Puntos > 0 AND Mensaje IS NOT NULL AND Concepto NOT IN (@sinAportar1, @sinAportar2) THEN Mensaje END) AS Aportadas
FROM dbo.BuscadorAsesorPuntos
GROUP BY RTRIM(Usuario);";

        public Task<List<FilaPuntosUsuarioAsesor>> LeerPuntosUsuariosAsync(DateTime lunes, DateTime hoy) => Ejecutar(
            SQL_MARCADOR,
            c =>
            {
                c.Parameters.Add("@lunes", SqlDbType.DateTime).Value = lunes.Date;
                c.Parameters.Add("@hoy", SqlDbType.DateTime).Value = hoy.Date;
                c.Parameters.Add("@sinAportar1", SqlDbType.VarChar, 20).Value = ReglaPuntosAsesor.CONCEPTOS_SIN_APORTAR[0];
                c.Parameters.Add("@sinAportar2", SqlDbType.VarChar, 20).Value = ReglaPuntosAsesor.CONCEPTOS_SIN_APORTAR[1];
            },
            async l =>
            {
                List<FilaPuntosUsuarioAsesor> lista = new List<FilaPuntosUsuarioAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new FilaPuntosUsuarioAsesor
                    {
                        Usuario = Cad(l, 0),
                        Puntos = l.GetInt32(1),
                        PuntosSemana = l.GetInt32(2),
                        Hoy = l.GetInt32(3),
                        Aportadas = l.GetInt32(4)
                    });
                }
                return lista;
            },
            true);

        public Task<int> TotalAsync(string usuarioLibro) => Ejecutar(
            "SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @libro",
            c => c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = usuarioLibro,
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0,
            true);

        internal const string SQL_APUNTES = @"
SELECT TOP (@maximo) Fecha, Concepto, Puntos, Motivo FROM dbo.BuscadorAsesorPuntos
WHERE Usuario = @libro AND Puntos <> 0
ORDER BY CASE WHEN Puntos < 0 THEN 0 ELSE 1 END, Fecha DESC, Id DESC;";

        public Task<List<ApuntePuntosAsesorDTO>> LeerApuntesAsync(string usuarioLibro, int maximo) => Ejecutar(
            SQL_APUNTES,
            c =>
            {
                c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = usuarioLibro ?? string.Empty;
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo;
            },
            async l =>
            {
                List<ApuntePuntosAsesorDTO> lista = new List<ApuntePuntosAsesorDTO>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new ApuntePuntosAsesorDTO { Fecha = l.GetDateTime(0), Concepto = Cad(l, 1), Puntos = l.GetInt32(2), Motivo = Cad(l, 3) });
                }
                return lista;
            },
            true);

        internal const string SQL_A_MANO = @"
SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.BuscadorAsesorPuntos WITH (UPDLOCK, SERIALIZABLE)
SET Puntos = @puntos, Motivo = @motivo, UsuarioAlta = @alta, FechaModificacion = GETDATE()
WHERE Usuario = @libro AND Clave = @clave;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorPuntos (Usuario, Clave, Concepto, Puntos, Mensaje, Motivo, UsuarioAlta)
    VALUES (@libro, @clave, @concepto, @puntos, @mensaje, @motivo, @alta);
COMMIT;
SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @libro;";

        public Task<int> GuardarPuntosAManoAsync(LineaLibroAsesor linea, string motivo, string usuarioAlta) => Ejecutar(
            SQL_A_MANO,
            c =>
            {
                c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = linea.Usuario;
                c.Parameters.Add("@clave", SqlDbType.VarChar, 150).Value = Recortar(linea.Clave, 150);
                c.Parameters.Add("@concepto", SqlDbType.VarChar, 20).Value = linea.Concepto;
                c.Parameters.Add("@puntos", SqlDbType.Int).Value = linea.Puntos;
                c.Parameters.Add("@mensaje", SqlDbType.Int).Value = linea.Mensaje.HasValue ? (object)linea.Mensaje.Value : DBNull.Value;
                c.Parameters.Add("@motivo", SqlDbType.NVarChar, 500).Value = (object)Recortar(motivo, 500) ?? DBNull.Value;
                c.Parameters.Add("@alta", SqlDbType.VarChar, 50).Value = (object)Recortar(usuarioAlta, 50) ?? DBNull.Value;
            },
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0,
            true);

        /// <summary>
        /// Las conversaciones de un empleado (sin las de clientes de la tienda), de la más reciente por su último mensaje. Usa
        /// IX_BuscadorAsesorCharlas_UsuarioCreada (script del juego) y IX_BuscadorAsesorMensajes_Charla.
        /// </summary>
        internal const string SQL_CHARLAS = @"
SELECT c.Id, x.Ultima, x.Mensajes,
       (SELECT TOP 1 m.Pregunta FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id ORDER BY m.Id) AS Titulo
FROM dbo.BuscadorAsesorCharlas c
CROSS APPLY (SELECT MAX(m.Fecha) AS Ultima, COUNT(*) AS Mensajes FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id) x
WHERE c.Usuario = @usuario AND c.Cliente IS NULL AND x.Mensajes > 0
ORDER BY x.Ultima DESC, c.Id
OFFSET @saltar ROWS FETCH NEXT @filas ROWS ONLY;";

        public const int LARGO_TITULO = 80;

        public Task<List<CharlaResumenAsesorDTO>> LeerCharlasAsync(string usuario, int pagina, int tamano) => Ejecutar(
            SQL_CHARLAS,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
                c.Parameters.Add("@saltar", SqlDbType.Int).Value = (pagina - 1) * tamano;
                c.Parameters.Add("@filas", SqlDbType.Int).Value = tamano;
            },
            async l =>
            {
                List<CharlaResumenAsesorDTO> lista = new List<CharlaResumenAsesorDTO>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new CharlaResumenAsesorDTO
                    {
                        Charla = l.GetGuid(0),
                        Fecha = l.GetDateTime(1),
                        Mensajes = l.GetInt32(2),
                        Titulo = Titulo(Cad(l, 3))
                    });
                }
                return lista;
            },
            false);

        /// <summary>La primera pregunta en una línea, 80 caracteres como mucho (con «…» si se corta).</summary>
        internal static string Titulo(string pregunta)
        {
            string t = string.Join(" ", (pregunta ?? string.Empty).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            return t.Length <= LARGO_TITULO ? t : t.Substring(0, LARGO_TITULO - 1).TrimEnd() + "…";
        }

        internal const string SQL_CHARLA_ENTERA = @"
SELECT c.Id, RTRIM(c.Usuario), RTRIM(c.Cliente) FROM dbo.BuscadorAsesorCharlas c WHERE c.Id = @charla;

SELECT m.Id, m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle, m.Entendido, m.Pasos, m.Coste, m.Modelo, m.VersionesTextos
FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = @charla ORDER BY m.Id;

SELECT v.* FROM dbo.BuscadorAsesorValoraciones v INNER JOIN dbo.BuscadorAsesorMensajes m ON m.Id = v.Mensaje
WHERE m.Charla = @charla AND v.Usuario = @usuario;";

        public Task<CharlaLeidaAsesor> LeerCharlaAsync(Guid charla, string usuario) => Ejecutar(
            SQL_CHARLA_ENTERA,
            c =>
            {
                c.Parameters.Add("@charla", SqlDbType.UniqueIdentifier).Value = charla;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
            },
            async l =>
            {
                if (!await l.ReadAsync().ConfigureAwait(false))
                {
                    return null;
                }
                CharlaLeidaAsesor r = new CharlaLeidaAsesor { Id = l.GetGuid(0), Usuario = Cad(l, 1), Cliente = Cad(l, 2) };
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Mensajes.Add(new MensajeLeidoAsesor
                    {
                        Id = l.GetInt32(0),
                        Fecha = l.GetDateTime(1),
                        Pregunta = Cad(l, 2),
                        EsContinuacion = l.GetBoolean(3),
                        Respuesta = Cad(l, 4),
                        Detalle = Cad(l, 5),
                        Entendido = Cad(l, 6),
                        Pasos = Cad(l, 7),
                        Coste = l.IsDBNull(8) ? 0 : l.GetDecimal(8),
                        Modelo = Cad(l, 9),
                        VersionesTextos = Cad(l, 10)
                    });
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    int mensaje = l.GetInt32(l.GetOrdinal("Mensaje"));
                    r.Valoraciones[mensaje] = LeerValoracion(l, out _);
                }
                return r;
            },
            false);
    }
}
