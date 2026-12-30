using NestoAPI.Models;
using Newtonsoft.Json;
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
    /// <summary>Las tablas de las propuestas, los votos y el trivial (Scripts/BuscadorAsesorGestion.sql), por ADO.NET como el resto del asesor.</summary>
    public interface IRepositorioGestionAsesor
    {
        Task<List<ValoracionLeidaAsesor>> LeerValoracionesAsync(int mensaje);
        /// <summary>Enlaza las aportaciones de un mensaje a sus propuestas (creándolas sin redactar si no existen). Idempotente. Devuelve
        /// las propuestas del mensaje que siguen sin redactar.</summary>
        Task<List<int>> EnlazarAportacionesAsync(int mensaje, IReadOnlyList<AportacionAsesor> aportaciones);
        Task<PropuestaConMensajeAsesor> LeerPropuestaAsync(int id);
        Task<Dictionary<string, ProductoLeidoAsesor>> LeerProductosAsync(IReadOnlyCollection<string> referencias);
        /// <summary>Guarda la redacción (y la pasa a votación si estaba sin redactar) o el error del intento. Solo si no está decidida.</summary>
        Task<bool> GuardarRedaccionAsync(int id, CriterioPropuestoAsesorDTO redaccion, bool seguridad, string modelo, string error);
        Task GuardarGastoAsync(string concepto, string usuario, int? referencia, string modelo, int tokensEntrada, int tokensSalida, decimal coste);
        Task<List<int>> LeerParaRedactarAsync(int maximo, int maximoIntentos);
        Task<List<int>> LeerMensajesValoradosAsync(DateTime desde, int maximo);
        /// <summary>Las que puede votar ese usuario: en votación (<paramref name="decididas"/> false) o ya decididas (las de control).</summary>
        Task<List<CandidataValidacionAsesor>> LeerCandidatasAsync(string usuarioLibro, DateTime dia, bool decididas);
        Task MarcarVistaAsync(string usuarioLibro, DateTime dia, int propuesta);
        Task<int> ContarPendientesAsync(string usuarioLibro);
        Task<SituacionTrivialAsesor> LeerSituacionTrivialAsync(string usuario, string usuarioLibro, DateTime dia);
        /// <summary>Apunta el trivial que se saca (los pendientes de antes pasan a saltados). Devuelve su Id.</summary>
        Task<int> CrearTrivialAsync(string usuarioLibro, int propuesta, bool esControl, bool obligatorio);
        Task SaltarTrivialAsync(string usuarioLibro, int propuesta);
        /// <summary>
        /// EL NÚCLEO de votar y forzar, EN UNA TRANSACCIÓN: lee y bloquea la propuesta, sus autores, sus votos, la fiabilidad de quienes
        /// votan, su criterio, las claves J y lo del libro de quien vota; calcula el plan con <paramref name="planificar"/> y lo escribe todo
        /// (o nada). Con <paramref name="ensayo"/>, no escribe nada.
        /// </summary>
        Task<ResultadoDecisionAsesor> DecidirAsync(int id, string usuarioLibro, DateTime hoy, Func<EstadoDecisionAsesor, PlanDecisionAsesor> planificar, bool ensayo);
        Task<PaginaPropuestasLeidaAsesor> LeerPropuestasAsync(FiltroPropuestasAsesor filtro);
        Task<List<CriterioJuegoLeidoAsesor>> LeerCriteriosJuegoAsync();
        /// <summary>El criterio (Origen, Datos, Activo); null si no existe.</summary>
        Task<CriterioLeidoAsesor> LeerCriterioAsync(string clave);
        /// <summary>Cambia el criterio (activo o Datos) con su rastro en Modificaciones, en una transacción.</summary>
        Task CambiarCriterioAsync(string clave, bool? activo, string datos, string usuario, string rastroAnterior, string rastroNuevo);
        Task<List<MensajeJuegoAsesor>> LeerMensajesRetoAsync(int maximo);
        Task<ResumenBdGestionAsesor> LeerResumenAsync(DateTime lunes, DateTime hoy);
        Task<List<VotanteLeidoAsesor>> LeerVotantesAsync();
    }

    public class CriterioLeidoAsesor
    {
        public string Clave { get; set; }
        public string Origen { get; set; }
        public string Datos { get; set; }
        public bool Activo { get; set; }
    }

    public class PaginaPropuestasLeidaAsesor
    {
        public int Total { get; set; }
        public int EnVotacion { get; set; }
        public int SinRedactar { get; set; }
        public int Seguridad { get; set; }
        public List<PropuestaConMensajeAsesor> Filas { get; set; } = new List<PropuestaConMensajeAsesor>();
        public Dictionary<int, List<VotoLeidoAsesor>> Votos { get; set; } = new Dictionary<int, List<VotoLeidoAsesor>>();
        public Dictionary<string, bool> CriteriosActivos { get; set; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ControlVotanteAsesor> Control { get; set; } = new Dictionary<string, ControlVotanteAsesor>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Los mensajes de las charlas de las propuestas que vienen de una continuación (para «Antes»), por charla y en orden.</summary>
        public Dictionary<Guid, List<MensajeHistorialAsesor>> Historiales { get; set; } = new Dictionary<Guid, List<MensajeHistorialAsesor>>();
    }

    public class RepositorioGestionAsesorSql : IRepositorioGestionAsesor
    {
        internal const int MAXIMO_CANDIDATAS = 500;
        private const int PRODUCTOS_POR_CONSULTA = 500;
        private readonly string cadenaConexion;

        public RepositorioGestionAsesorSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioGestionAsesorSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioGestionAsesorSql(origen.ConnectionString);
        }

        private async Task<T> Ejecutar<T>(string sql, Action<SqlCommand> parametros, Func<SqlDataReader, Task<T>> leer, int segundos = 30)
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
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorGestionSinTablasException(ex);
            }
        }

        private Task Ejecutar(string sql, Action<SqlCommand> parametros) => Ejecutar(sql, parametros, l => Task.FromResult(0));

        private static string Cad(SqlDataReader l, int i) => l.IsDBNull(i) ? null : Convert.ToString(l.GetValue(i), CultureInfo.InvariantCulture)?.TrimEnd();
        private static object Db(object o) => o ?? DBNull.Value;
        private static string Recortar(string s, int n) => s == null ? null : s.Length > n ? s.Substring(0, n) : s;

        // ------------------------------------------------------------------------------------------------ Aportaciones y redacción

        internal const string SQL_VALORACIONES = "SELECT v.* FROM dbo.BuscadorAsesorValoraciones v WITH (NOLOCK) WHERE v.Mensaje = @mensaje";

        public Task<List<ValoracionLeidaAsesor>> LeerValoracionesAsync(int mensaje) => Ejecutar(
            SQL_VALORACIONES,
            c => c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje,
            async l =>
            {
                List<ValoracionLeidaAsesor> r = new List<ValoracionLeidaAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    ValoracionAsesorDTO v = RepositorioJuegoAsesorSql.LeerValoracion(l, out string usuario);
                    r.Add(new ValoracionLeidaAsesor { Usuario = usuario, Valoracion = v });
                }
                return r;
            });

        internal const string SQL_PROPUESTA_NUEVA = @"
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPropuestas WITH (UPDLOCK, HOLDLOCK) WHERE Mensaje = @mensaje AND Grupo = {0}g)
    INSERT dbo.BuscadorAsesorPropuestas (Mensaje, Grupo, Tipo, Producto, Estado, Seguridad) VALUES (@mensaje, {0}g, {0}t, {0}p, 'SinRedactar', {0}s);";

        internal const string SQL_APORTACION_NUEVA = @"
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorAportaciones WITH (UPDLOCK, HOLDLOCK) WHERE Clave = {0}k)
    INSERT dbo.BuscadorAsesorAportaciones (Clave, Propuesta, Mensaje, Usuario, Tipo, Producto, Texto)
    SELECT {0}k, p.Id, @mensaje, {0}u, {0}t, {0}p, {0}x FROM dbo.BuscadorAsesorPropuestas p WHERE p.Mensaje = @mensaje AND p.Grupo = {0}g;";

        internal const string SQL_SIN_REDACTAR_MENSAJE = "SELECT Id FROM dbo.BuscadorAsesorPropuestas WHERE Mensaje = @mensaje AND Estado = 'SinRedactar' ORDER BY Id;";

        public Task<List<int>> EnlazarAportacionesAsync(int mensaje, IReadOnlyList<AportacionAsesor> aportaciones)
        {
            List<AportacionAsesor> todas = (aportaciones ?? new List<AportacionAsesor>()).Where(a => a != null).ToList();
            List<IGrouping<string, AportacionAsesor>> grupos = todas.GroupBy(a => a.Grupo, StringComparer.OrdinalIgnoreCase).ToList();
            StringBuilder sql = new StringBuilder("SET XACT_ABORT ON;\nBEGIN TRAN;\n");
            for (int i = 0; i < grupos.Count; i++)
            {
                sql.AppendFormat(CultureInfo.InvariantCulture, SQL_PROPUESTA_NUEVA, "@g" + i);
            }
            for (int j = 0; j < todas.Count; j++)
            {
                sql.AppendFormat(CultureInfo.InvariantCulture, SQL_APORTACION_NUEVA, "@a" + j);
            }
            sql.Append("\nCOMMIT;\n").Append(SQL_SIN_REDACTAR_MENSAJE);
            return Ejecutar(
                sql.ToString(),
                c =>
                {
                    c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                    for (int i = 0; i < grupos.Count; i++)
                    {
                        AportacionAsesor a = grupos[i].First();
                        c.Parameters.Add("@g" + i + "g", SqlDbType.VarChar, 40).Value = Recortar(a.Grupo, 40);
                        c.Parameters.Add("@g" + i + "t", SqlDbType.VarChar, 20).Value = a.Tipo;
                        c.Parameters.Add("@g" + i + "p", SqlDbType.VarChar, 15).Value = Db(a.Producto);
                        c.Parameters.Add("@g" + i + "s", SqlDbType.Bit).Value = a.Tipo == TiposAportacionAsesor.DANO;
                    }
                    for (int j = 0; j < todas.Count; j++)
                    {
                        AportacionAsesor a = todas[j];
                        c.Parameters.Add("@a" + j + "k", SqlDbType.VarChar, 200).Value = Recortar(a.Clave, 200);
                        c.Parameters.Add("@a" + j + "u", SqlDbType.VarChar, 50).Value = Recortar(a.Usuario, 50);
                        c.Parameters.Add("@a" + j + "t", SqlDbType.VarChar, 20).Value = a.Tipo;
                        c.Parameters.Add("@a" + j + "p", SqlDbType.VarChar, 15).Value = Db(a.Producto);
                        c.Parameters.Add("@a" + j + "x", SqlDbType.NVarChar, 2000).Value = Db(Recortar(a.Texto, 2000));
                        c.Parameters.Add("@a" + j + "g", SqlDbType.VarChar, 40).Value = Recortar(a.Grupo, 40);
                    }
                },
                async l =>
                {
                    List<int> r = new List<int>();
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        r.Add(l.GetInt32(0));
                    }
                    return r;
                });
        }

        internal const string COLUMNAS_PROPUESTA = @"p.Id, p.Mensaje, p.Grupo, p.Tipo, p.Producto, p.Estado, p.Seguridad, p.Pregunta, p.Texto, p.Productos, p.Aviso,
       p.CriterioClave, p.Intentos, p.UltimoError, p.Redactada, p.Decidida, p.DecididaPor, p.MotivoDecision, p.Fecha";

        private static PropuestaLeidaAsesor LeerPropuesta(SqlDataReader l, int desde = 0) => new PropuestaLeidaAsesor
        {
            Id = l.GetInt32(desde),
            Mensaje = l.GetInt32(desde + 1),
            Grupo = Cad(l, desde + 2),
            Tipo = Cad(l, desde + 3),
            Producto = Cad(l, desde + 4),
            Estado = Cad(l, desde + 5),
            Seguridad = l.GetBoolean(desde + 6),
            Pregunta = Cad(l, desde + 7),
            Texto = Cad(l, desde + 8),
            Productos = Cad(l, desde + 9),
            Aviso = Cad(l, desde + 10),
            CriterioClave = Cad(l, desde + 11),
            Intentos = l.GetInt32(desde + 12),
            UltimoError = Cad(l, desde + 13),
            Redactada = l.IsDBNull(desde + 14) ? (DateTime?)null : l.GetDateTime(desde + 14),
            Decidida = l.IsDBNull(desde + 15) ? (DateTime?)null : l.GetDateTime(desde + 15),
            DecididaPor = Cad(l, desde + 16),
            MotivoDecision = Cad(l, desde + 17),
            Fecha = l.GetDateTime(desde + 18)
        };

        private static MensajeJuegoAsesor LeerMensaje(SqlDataReader l, int desde) => new MensajeJuegoAsesor
        {
            Id = l.GetInt32(desde),
            Charla = l.GetGuid(desde + 1),
            Usuario = Cad(l, desde + 2),
            Cliente = Cad(l, desde + 3),
            Fecha = l.GetDateTime(desde + 4),
            Pregunta = Cad(l, desde + 5),
            EsContinuacion = l.GetBoolean(desde + 6),
            Respuesta = Cad(l, desde + 7),
            Detalle = Cad(l, desde + 8)
        };

        private static AportacionAsesor LeerAportacion(SqlDataReader l) => new AportacionAsesor
        {
            Clave = Cad(l, 0),
            Mensaje = l.GetInt32(2),
            Usuario = Cad(l, 3),
            Tipo = Cad(l, 4),
            Producto = Cad(l, 5),
            Texto = Cad(l, 6),
            Fecha = l.GetDateTime(7)
        };

        internal const string COLUMNAS_APORTACION = "a.Clave, a.Propuesta, a.Mensaje, a.Usuario, a.Tipo, a.Producto, a.Texto, a.Fecha";
        internal const string COLUMNAS_MENSAJE = "m.Id, m.Charla, m.Usuario, m.Cliente, m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle";

        internal static readonly string SQL_PROPUESTA = @"
SELECT " + COLUMNAS_PROPUESTA + ", " + COLUMNAS_MENSAJE + @"
FROM dbo.BuscadorAsesorPropuestas p WITH (NOLOCK)
JOIN dbo.BuscadorAsesorMensajes m WITH (NOLOCK) ON m.Id = p.Mensaje
WHERE p.Id = @id;
SELECT " + COLUMNAS_APORTACION + @" FROM dbo.BuscadorAsesorAportaciones a WITH (NOLOCK) WHERE a.Propuesta = @id ORDER BY a.Fecha;";

        public Task<PropuestaConMensajeAsesor> LeerPropuestaAsync(int id) => Ejecutar(
            SQL_PROPUESTA,
            c => c.Parameters.Add("@id", SqlDbType.Int).Value = id,
            async l =>
            {
                if (!await l.ReadAsync().ConfigureAwait(false))
                {
                    return null;
                }
                PropuestaConMensajeAsesor r = new PropuestaConMensajeAsesor { Propuesta = LeerPropuesta(l), Mensaje = LeerMensaje(l, 19) };
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Aportaciones.Add(LeerAportacion(l));
                }
                return r;
            });

        internal const string SQL_PRODUCTOS = @"
SELECT RTRIM(p.[Número]), RTRIM(p.Nombre), RTRIM(p.Familia), ISNULL(p.Estado, 0) FROM Productos p WITH (NOLOCK)
WHERE p.Empresa = @empresa AND p.[Número] IN ({0})";

        public async Task<Dictionary<string, ProductoLeidoAsesor>> LeerProductosAsync(IReadOnlyCollection<string> referencias)
        {
            Dictionary<string, ProductoLeidoAsesor> r = new Dictionary<string, ProductoLeidoAsesor>(StringComparer.OrdinalIgnoreCase);
            List<string> todas = (referencias ?? new List<string>()).Select(x => (x ?? string.Empty).Trim()).Where(x => x.Length > 0 && x.Length <= 15)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (int desde = 0; desde < todas.Count; desde += PRODUCTOS_POR_CONSULTA)
            {
                List<string> tanda = todas.Skip(desde).Take(PRODUCTOS_POR_CONSULTA).ToList();
                List<ProductoLeidoAsesor> leidos = await Ejecutar(
                    string.Format(CultureInfo.InvariantCulture, SQL_PRODUCTOS, string.Join(", ", tanda.Select((_, i) => "@p" + i))),
                    c =>
                    {
                        // Tipados como las columnas (char), para que use el índice
                        c.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                        for (int i = 0; i < tanda.Count; i++)
                        {
                            c.Parameters.Add("@p" + i, SqlDbType.Char, 15).Value = tanda[i];
                        }
                    },
                    async l =>
                    {
                        List<ProductoLeidoAsesor> lista = new List<ProductoLeidoAsesor>();
                        while (await l.ReadAsync().ConfigureAwait(false))
                        {
                            lista.Add(new ProductoLeidoAsesor { Producto = Cad(l, 0), Nombre = Cad(l, 1), Familia = Cad(l, 2), Estado = Convert.ToInt32(l.GetValue(3), CultureInfo.InvariantCulture) });
                        }
                        return lista;
                    }).ConfigureAwait(false);
                foreach (ProductoLeidoAsesor p in leidos)
                {
                    r[p.Producto] = p;
                }
            }
            return r;
        }

        internal const string SQL_GUARDAR_REDACCION = @"
UPDATE dbo.BuscadorAsesorPropuestas
SET Pregunta = @pregunta, Texto = @texto, Productos = @productos, Aviso = @aviso, Seguridad = @seguridad, Modelo = @modelo,
    Estado = CASE WHEN Estado = 'SinRedactar' THEN 'EnVotacion' ELSE Estado END,
    Redactada = GETDATE(), Intentos = Intentos + 1, UltimoError = NULL, FechaModificacion = GETDATE()
WHERE Id = @id AND Estado IN ('SinRedactar', 'EnVotacion');
SELECT @@ROWCOUNT;";

        internal const string SQL_ERROR_REDACCION = @"
UPDATE dbo.BuscadorAsesorPropuestas SET Intentos = Intentos + 1, UltimoError = @error, FechaModificacion = GETDATE()
WHERE Id = @id AND Estado IN ('SinRedactar', 'EnVotacion');
SELECT @@ROWCOUNT;";

        internal static string ProductosJson(CriterioPropuestoAsesorDTO c) =>
            c?.Productos == null || c.Productos.Count == 0 ? null : JsonConvert.SerializeObject(c.Productos, Formatting.None);

        public Task<bool> GuardarRedaccionAsync(int id, CriterioPropuestoAsesorDTO redaccion, bool seguridad, string modelo, string error) => Ejecutar(
            redaccion != null ? SQL_GUARDAR_REDACCION : SQL_ERROR_REDACCION,
            c =>
            {
                c.Parameters.Add("@id", SqlDbType.Int).Value = id;
                if (redaccion != null)
                {
                    c.Parameters.Add("@pregunta", SqlDbType.NVarChar, 500).Value = Db(Recortar(redaccion.Pregunta, 500));
                    c.Parameters.Add("@texto", SqlDbType.NVarChar, 2000).Value = Recortar(redaccion.Texto, 2000) ?? string.Empty;
                    c.Parameters.Add("@productos", SqlDbType.NVarChar, -1).Value = Db(ProductosJson(redaccion));
                    c.Parameters.Add("@aviso", SqlDbType.NVarChar, 500).Value = Db(Recortar(redaccion.Aviso, 500));
                    c.Parameters.Add("@seguridad", SqlDbType.Bit).Value = seguridad;
                    c.Parameters.Add("@modelo", SqlDbType.VarChar, 50).Value = Db(Recortar(modelo, 50));
                }
                else
                {
                    c.Parameters.Add("@error", SqlDbType.NVarChar, 500).Value = Db(Recortar(error, 500));
                }
            },
            async l => await l.ReadAsync().ConfigureAwait(false) && l.GetInt32(0) > 0);

        internal const string SQL_GASTO = @"
INSERT dbo.BuscadorAsesorGastos (Concepto, Usuario, Referencia, Modelo, TokensEntrada, TokensSalida, Coste)
VALUES (@concepto, @usuario, @referencia, @modelo, @entrada, @salida, @coste);";

        public Task GuardarGastoAsync(string concepto, string usuario, int? referencia, string modelo, int tokensEntrada, int tokensSalida, decimal coste) => Ejecutar(
            SQL_GASTO,
            c =>
            {
                c.Parameters.Add("@concepto", SqlDbType.VarChar, 20).Value = concepto;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario ?? string.Empty, 50);
                c.Parameters.Add("@referencia", SqlDbType.Int).Value = Db(referencia);
                c.Parameters.Add("@modelo", SqlDbType.VarChar, 50).Value = Db(Recortar(modelo, 50));
                c.Parameters.Add("@entrada", SqlDbType.Int).Value = tokensEntrada;
                c.Parameters.Add("@salida", SqlDbType.Int).Value = tokensSalida;
                SqlParameter coste_ = c.Parameters.Add("@coste", SqlDbType.Decimal);
                coste_.Precision = 18;
                coste_.Scale = 6;
                coste_.Value = Math.Round(coste, 6);
            });

        internal const string SQL_PARA_REDACTAR = @"
SELECT TOP (@maximo) Id FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK)
WHERE Estado = 'SinRedactar' AND Intentos < @intentos ORDER BY Fecha;";

        public Task<List<int>> LeerParaRedactarAsync(int maximo, int maximoIntentos) => Ejecutar(
            SQL_PARA_REDACTAR,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo;
                c.Parameters.Add("@intentos", SqlDbType.Int).Value = maximoIntentos;
            },
            LeerEnteros);

        internal const string SQL_MENSAJES_VALORADOS = @"
SELECT TOP (@maximo) v.Mensaje FROM dbo.BuscadorAsesorValoraciones v WITH (NOLOCK)
WHERE v.Fecha >= @desde GROUP BY v.Mensaje ORDER BY MAX(v.Fecha) DESC;";

        public Task<List<int>> LeerMensajesValoradosAsync(DateTime desde, int maximo) => Ejecutar(
            SQL_MENSAJES_VALORADOS,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo;
                c.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
            },
            LeerEnteros);

        private static async Task<List<int>> LeerEnteros(SqlDataReader l)
        {
            List<int> r = new List<int>();
            while (await l.ReadAsync().ConfigureAwait(false))
            {
                r.Add(l.GetInt32(0));
            }
            return r;
        }

        // ------------------------------------------------------------------------------------------------ Validar y trivial

        /// <summary>Lo que puede votar alguien: no suya, no votada, ni contestada como de control.</summary>
        internal const string FILTRO_CANDIDATAS = @"
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorAportaciones a WITH (NOLOCK) WHERE a.Propuesta = p.Id AND a.Usuario = @usuario)
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorVotos v WITH (NOLOCK) WHERE v.Propuesta = p.Id AND v.Usuario = @usuario)
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorTrivial t WITH (NOLOCK) WHERE t.Propuesta = p.Id AND t.Usuario = @usuario AND t.Estado = 'Votada')";

        internal static readonly string SQL_CANDIDATAS = @"
SELECT TOP (@maximo) p.Id, p.Fecha, p.Seguridad, p.DecididaPor,
       (SELECT COUNT(DISTINCT a.Usuario) FROM dbo.BuscadorAsesorAportaciones a WITH (NOLOCK) WHERE a.Propuesta = p.Id) AS Autores,
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorVotos v WITH (NOLOCK) WHERE v.Propuesta = p.Id AND v.Voto = 'Si') AS Si,
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorVotos v WITH (NOLOCK) WHERE v.Propuesta = p.Id AND v.Voto = 'No') AS No,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPropuestasVistas x WITH (NOLOCK) WHERE x.Usuario = @usuario AND x.Dia = @dia AND x.Propuesta = p.Id)
            THEN 1 ELSE 0 END AS VistaHoy
FROM dbo.BuscadorAsesorPropuestas p WITH (NOLOCK)
WHERE ((@decididas = 0 AND p.Estado = 'EnVotacion') OR (@decididas = 1 AND p.Estado IN ('Aceptada', 'Rechazada')))" + FILTRO_CANDIDATAS + @"
ORDER BY p.Fecha;";

        public Task<List<CandidataValidacionAsesor>> LeerCandidatasAsync(string usuarioLibro, DateTime dia, bool decididas) => Ejecutar(
            SQL_CANDIDATAS,
            c =>
            {
                c.Parameters.Add("@maximo", SqlDbType.Int).Value = MAXIMO_CANDIDATAS;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@dia", SqlDbType.Date).Value = dia.Date;
                c.Parameters.Add("@decididas", SqlDbType.Bit).Value = decididas;
            },
            async l =>
            {
                List<CandidataValidacionAsesor> r = new List<CandidataValidacionAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Add(new CandidataValidacionAsesor
                    {
                        Propuesta = l.GetInt32(0),
                        Fecha = l.GetDateTime(1),
                        Seguridad = l.GetBoolean(2),
                        DecididaPor = Cad(l, 3),
                        Autores = l.GetInt32(4),
                        Si = l.GetInt32(5),
                        No = l.GetInt32(6),
                        VistaHoy = l.GetInt32(7) == 1
                    });
                }
                return r;
            });

        internal const string SQL_VISTA = @"
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPropuestasVistas WHERE Usuario = @usuario AND Dia = @dia AND Propuesta = @propuesta)
    INSERT dbo.BuscadorAsesorPropuestasVistas (Usuario, Dia, Propuesta) VALUES (@usuario, @dia, @propuesta);";

        public Task MarcarVistaAsync(string usuarioLibro, DateTime dia, int propuesta) => Ejecutar(
            SQL_VISTA,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@dia", SqlDbType.Date).Value = dia.Date;
                c.Parameters.Add("@propuesta", SqlDbType.Int).Value = propuesta;
            });

        internal static readonly string SQL_CUANTAS = @"
SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas p WITH (NOLOCK) WHERE p.Estado = 'EnVotacion'" + FILTRO_CANDIDATAS + ";";

        public Task<int> ContarPendientesAsync(string usuarioLibro) => Ejecutar(
            SQL_CUANTAS,
            c => c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50),
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0);

        internal const string SQL_SITUACION_TRIVIAL = @"
SELECT (SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Usuario = @usuario AND Fecha >= @dia AND Fecha < DATEADD(day, 1, @dia)),
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorTrivial WITH (NOLOCK) WHERE Usuario = @libro AND Fecha >= @dia AND Fecha < DATEADD(day, 1, @dia)),
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorTrivial WITH (NOLOCK) WHERE Usuario = @libro);
SELECT TOP (50) Estado FROM dbo.BuscadorAsesorTrivial WITH (NOLOCK) WHERE Usuario = @libro ORDER BY Fecha DESC, Id DESC;";

        public Task<SituacionTrivialAsesor> LeerSituacionTrivialAsync(string usuario, string usuarioLibro, DateTime dia) => Ejecutar(
            SQL_SITUACION_TRIVIAL,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario ?? string.Empty, 50);
                c.Parameters.Add("@libro", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@dia", SqlDbType.DateTime).Value = dia.Date;
            },
            async l =>
            {
                SituacionTrivialAsesor s = new SituacionTrivialAsesor();
                if (await l.ReadAsync().ConfigureAwait(false))
                {
                    s.MensajesHoy = l.GetInt32(0);
                    s.TrivialHoy = l.GetInt32(1);
                    s.TrivialTotal = l.GetInt32(2);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                bool seguidas = true;
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    if (seguidas && Cad(l, 0) != "Votada")
                    {
                        s.SaltadasSeguidas++;
                    }
                    else
                    {
                        seguidas = false;
                    }
                }
                return s;
            });

        internal const string SQL_CREAR_TRIVIAL = @"
SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.BuscadorAsesorTrivial SET Estado = 'Saltada', FechaRespuesta = GETDATE() WHERE Usuario = @usuario AND Estado = 'Pendiente';
INSERT dbo.BuscadorAsesorTrivial (Usuario, Propuesta, EsControl, Obligatorio, Estado) VALUES (@usuario, @propuesta, @control, @obligatorio, 'Pendiente');
SELECT CAST(SCOPE_IDENTITY() AS int);
COMMIT;";

        public Task<int> CrearTrivialAsync(string usuarioLibro, int propuesta, bool esControl, bool obligatorio) => Ejecutar(
            SQL_CREAR_TRIVIAL,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@propuesta", SqlDbType.Int).Value = propuesta;
                c.Parameters.Add("@control", SqlDbType.Bit).Value = esControl;
                c.Parameters.Add("@obligatorio", SqlDbType.Bit).Value = obligatorio;
            },
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0);

        internal const string SQL_SALTAR_TRIVIAL = @"
UPDATE dbo.BuscadorAsesorTrivial SET Estado = 'Saltada', FechaRespuesta = GETDATE()
WHERE Usuario = @usuario AND Propuesta = @propuesta AND Estado = 'Pendiente';";

        public Task SaltarTrivialAsync(string usuarioLibro, int propuesta) => Ejecutar(
            SQL_SALTAR_TRIVIAL,
            c =>
            {
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro, 50);
                c.Parameters.Add("@propuesta", SqlDbType.Int).Value = propuesta;
            });

        // ------------------------------------------------------------------------------------------------ El núcleo de decidir

        /// <summary>Las de control contestadas (Sí/No) y acertadas de cada usuario, contra cómo está decidida AHORA cada una.</summary>
        internal const string SQL_CONTROL = @"
SELECT t.Usuario, COUNT(*),
       SUM(CASE WHEN (t.Voto = 'Si' AND c.Estado = 'Aceptada') OR (t.Voto = 'No' AND c.Estado = 'Rechazada') THEN 1 ELSE 0 END)
FROM dbo.BuscadorAsesorTrivial t WITH (NOLOCK)
JOIN dbo.BuscadorAsesorPropuestas c WITH (NOLOCK) ON c.Id = t.Propuesta
WHERE t.EsControl = 1 AND t.Estado = 'Votada' AND t.Voto IN ('Si', 'No') {0}
GROUP BY t.Usuario;";

        internal static readonly string SQL_LEER_PARA_DECIDIR = @"
SELECT " + COLUMNAS_PROPUESTA + @" FROM dbo.BuscadorAsesorPropuestas p WITH (UPDLOCK, HOLDLOCK) WHERE p.Id = @id;
SELECT DISTINCT a.Usuario FROM dbo.BuscadorAsesorAportaciones a WITH (UPDLOCK, HOLDLOCK) WHERE a.Propuesta = @id;
SELECT v.Usuario, v.Voto, v.Motivo, v.Fecha, v.FechaModificacion, v.Origen FROM dbo.BuscadorAsesorVotos v WITH (UPDLOCK, HOLDLOCK) WHERE v.Propuesta = @id;
" + string.Format(CultureInfo.InvariantCulture, SQL_CONTROL, "AND t.Usuario IN (SELECT v.Usuario FROM dbo.BuscadorAsesorVotos v WHERE v.Propuesta = @id UNION SELECT @usuario)") + @"
SELECT k.Activo FROM dbo.BuscadorAsesorCriterios k WITH (UPDLOCK, HOLDLOCK)
WHERE k.Clave = (SELECT x.CriterioClave FROM dbo.BuscadorAsesorPropuestas x WHERE x.Id = @id);
SELECT RTRIM(k.Clave) FROM dbo.BuscadorAsesorCriterios k WITH (UPDLOCK, HOLDLOCK) WHERE k.Clave LIKE 'J%';
SELECT COUNT(*) FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK)
WHERE Usuario = @usuario AND Concepto = @validar AND Puntos > 0 AND Fecha >= @hoy AND Fecha < DATEADD(day, 1, @hoy);
SELECT Puntos FROM dbo.BuscadorAsesorPuntos WITH (UPDLOCK, HOLDLOCK) WHERE Usuario = @usuario AND Clave = @claveValidar;
SELECT TOP (1) t.Id, t.EsControl FROM dbo.BuscadorAsesorTrivial t WITH (UPDLOCK, HOLDLOCK)
WHERE t.Usuario = @usuario AND t.Propuesta = @id ORDER BY t.Fecha DESC, t.Id DESC;
SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario;";

        /// <summary>Una línea del libro por parámetros {0}: la cambia si está (salvo «solo si no existe») o la inserta si da puntos.</summary>
        internal const string SQL_LINEA_PLAN = @"
UPDATE dbo.BuscadorAsesorPuntos
SET Fecha = CASE WHEN Puntos <= 0 AND {0}p > 0 THEN GETDATE() ELSE Fecha END, Puntos = {0}p, FechaModificacion = GETDATE()
WHERE Usuario = {0}u AND Clave = {0}k AND Puntos <> {0}p AND {0}solo = 0;
IF {0}p > 0 AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorPuntos WHERE Usuario = {0}u AND Clave = {0}k)
    INSERT dbo.BuscadorAsesorPuntos (Usuario, Clave, Concepto, Puntos, Mensaje) VALUES ({0}u, {0}k, {0}c, {0}p, {0}m);";

        internal const string SQL_VOTO = @"
UPDATE dbo.BuscadorAsesorVotos SET Voto = @voto, Motivo = @motivoVoto, Origen = @origen, FechaModificacion = GETDATE()
WHERE Propuesta = @id AND Usuario = @usuario;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorVotos (Propuesta, Usuario, Voto, Motivo, Origen) VALUES (@id, @usuario, @voto, @motivoVoto, @origen);";

        internal const string SQL_TRIVIAL_VOTADO = @"
UPDATE dbo.BuscadorAsesorTrivial SET Estado = 'Votada', Voto = @votoTrivial, FechaRespuesta = GETDATE() WHERE Id = @trivial;";

        internal const string SQL_DECISION = @"
UPDATE dbo.BuscadorAsesorPropuestas
SET Estado = @estado, Decidida = GETDATE(), DecididaPor = @decididaPor, MotivoDecision = @motivoDecision, Seguridad = @seguridad,
    CriterioClave = ISNULL(@criterio, CriterioClave), FechaModificacion = GETDATE()
WHERE Id = @id;";

        internal const string SQL_REDACCION_FORZADA = @"
UPDATE dbo.BuscadorAsesorPropuestas
SET Pregunta = @pregunta, Texto = @texto, Productos = @productos, Aviso = @aviso, Redactada = ISNULL(Redactada, GETDATE())
WHERE Id = @id;";

        internal const string SQL_CRITERIO_CREAR = @"
INSERT dbo.BuscadorAsesorCriterios (Clave, Origen, Datos, Activo, Usuario) VALUES (@criterio, 'Juego', @datos, 1, @usuarioCriterio);";

        internal const string SQL_CRITERIO_ACTIVAR = @"
UPDATE dbo.BuscadorAsesorCriterios SET Activo = 1, Datos = ISNULL(@datos, Datos), Usuario = @usuarioCriterio, Fecha = GETDATE() WHERE Clave = @criterio;";

        internal const string SQL_CRITERIO_DESACTIVAR = @"
UPDATE dbo.BuscadorAsesorCriterios SET Activo = 0, Usuario = @usuarioCriterio, Fecha = GETDATE() WHERE Clave = @criterio;";

        internal const string SQL_RASTRO = @"
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tablaRastro, @anteriorRastro, @nuevoRastro, @usuarioRastro);";

        /// <summary>El lote que escribe el plan (público para las pruebas de que no borra ni usa funciones JSON).</summary>
        internal static string SqlEscritura(PlanDecisionAsesor plan)
        {
            StringBuilder sb = new StringBuilder();
            if (plan.Voto != null)
            {
                sb.Append(SQL_VOTO);
            }
            if (plan.Trivial.HasValue)
            {
                sb.Append(SQL_TRIVIAL_VOTADO);
            }
            if (plan.Decide)
            {
                if (plan.Redaccion != null)
                {
                    sb.Append(SQL_REDACCION_FORZADA);
                }
                sb.Append(SQL_DECISION);
                switch (plan.AccionCriterio)
                {
                    case AccionCriterioAsesor.Crear:
                        sb.Append(SQL_CRITERIO_CREAR);
                        break;
                    case AccionCriterioAsesor.Activar:
                    case AccionCriterioAsesor.Actualizar:
                        sb.Append(SQL_CRITERIO_ACTIVAR);
                        break;
                    case AccionCriterioAsesor.Desactivar:
                        sb.Append(SQL_CRITERIO_DESACTIVAR);
                        break;
                }
            }
            for (int i = 0; i < plan.Lineas.Count; i++)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, SQL_LINEA_PLAN, "@l" + i);
            }
            if (plan.RastroNuevo != null)
            {
                sb.Append(SQL_RASTRO);
            }
            sb.Append("\nSELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = @usuario;");
            return sb.ToString();
        }

        /// <summary>Los parámetros de cada <see cref="SQL_LINEA_PLAN"/> (también para las verificaciones).</summary>
        internal static void ParametrosLineas(SqlCommand c, IReadOnlyList<LineaPlanAsesor> lineas)
        {
            for (int i = 0; i < lineas.Count; i++)
            {
                LineaPlanAsesor l = lineas[i];
                c.Parameters.Add("@l" + i + "u", SqlDbType.VarChar, 50).Value = Recortar(l.Usuario, 50);
                c.Parameters.Add("@l" + i + "k", SqlDbType.VarChar, 150).Value = Recortar(l.Clave, 150);
                c.Parameters.Add("@l" + i + "c", SqlDbType.VarChar, 20).Value = l.Concepto;
                c.Parameters.Add("@l" + i + "p", SqlDbType.Int).Value = l.Puntos;
                c.Parameters.Add("@l" + i + "m", SqlDbType.Int).Value = Db(l.Mensaje);
                c.Parameters.Add("@l" + i + "solo", SqlDbType.Bit).Value = l.SoloSiNoExiste;
            }
        }

        private static void ParametrosEscritura(SqlCommand c, PlanDecisionAsesor plan, int id, string usuarioLibro)
        {
            c.Parameters.Add("@id", SqlDbType.Int).Value = id;
            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuarioLibro ?? string.Empty, 50);
            if (plan.Voto != null)
            {
                c.Parameters.Add("@voto", SqlDbType.VarChar, 4).Value = plan.Voto.Voto;
                c.Parameters.Add("@motivoVoto", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.Voto.Motivo, 500));
                c.Parameters.Add("@origen", SqlDbType.VarChar, 12).Value = plan.OrigenVoto ?? PeticionVotoAsesorDTO.ORIGEN_VALIDACION;
            }
            if (plan.Trivial.HasValue)
            {
                c.Parameters.Add("@trivial", SqlDbType.Int).Value = plan.Trivial.Value;
                c.Parameters.Add("@votoTrivial", SqlDbType.VarChar, 4).Value = Db(plan.VotoTrivial);
            }
            if (plan.Decide)
            {
                c.Parameters.Add("@estado", SqlDbType.VarChar, 12).Value = plan.Estado;
                c.Parameters.Add("@decididaPor", SqlDbType.VarChar, 60).Value = Db(Recortar(plan.DecididaPor, 60));
                c.Parameters.Add("@motivoDecision", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.MotivoDecision, 500));
                c.Parameters.Add("@seguridad", SqlDbType.Bit).Value = plan.Seguridad;
                c.Parameters.Add("@criterio", SqlDbType.VarChar, 100).Value = Db(plan.CriterioClave);
                c.Parameters.Add("@datos", SqlDbType.NVarChar, -1).Value = Db(plan.DatosCriterio);
                c.Parameters.Add("@usuarioCriterio", SqlDbType.VarChar, 50).Value = Recortar(plan.UsuarioRastro ?? "Juego (votos)", 50);
                if (plan.Redaccion != null)
                {
                    c.Parameters.Add("@pregunta", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.Redaccion.Pregunta, 500));
                    c.Parameters.Add("@texto", SqlDbType.NVarChar, 2000).Value = Recortar(plan.Redaccion.Texto, 2000) ?? string.Empty;
                    c.Parameters.Add("@productos", SqlDbType.NVarChar, -1).Value = Db(ProductosJson(plan.Redaccion));
                    c.Parameters.Add("@aviso", SqlDbType.NVarChar, 500).Value = Db(Recortar(plan.Redaccion.Aviso, 500));
                }
            }
            ParametrosLineas(c, plan.Lineas);
            if (plan.RastroNuevo != null)
            {
                c.Parameters.Add("@tablaRastro", SqlDbType.NVarChar, 50).Value = ReglaDecisionPropuestaAsesor.TABLA_RASTRO;
                c.Parameters.Add("@anteriorRastro", SqlDbType.NVarChar, -1).Value = Db(plan.RastroAnterior);
                c.Parameters.Add("@nuevoRastro", SqlDbType.NVarChar, -1).Value = plan.RastroNuevo;
                c.Parameters.Add("@usuarioRastro", SqlDbType.NVarChar, 50).Value = Recortar(plan.UsuarioRastro ?? string.Empty, 50);
            }
        }

        public async Task<ResultadoDecisionAsesor> DecidirAsync(int id, string usuarioLibro, DateTime hoy, Func<EstadoDecisionAsesor, PlanDecisionAsesor> planificar,
            bool ensayo)
        {
            string usuario = usuarioLibro ?? string.Empty;
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                {
                    await conexion.OpenAsync().ConfigureAwait(false);
                    using (SqlTransaction transaccion = conexion.BeginTransaction(IsolationLevel.ReadCommitted))
                    {
                        EstadoDecisionAsesor e = new EstadoDecisionAsesor();
                        ResultadoDecisionAsesor r = new ResultadoDecisionAsesor();
                        using (SqlCommand c = new SqlCommand(SQL_LEER_PARA_DECIDIR, conexion, transaccion))
                        {
                            c.Parameters.Add("@id", SqlDbType.Int).Value = id;
                            c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
                            c.Parameters.Add("@validar", SqlDbType.VarChar, 20).Value = ConceptosPuntosAsesor.VALIDAR;
                            c.Parameters.Add("@claveValidar", SqlDbType.VarChar, 150).Value = ReglaDecisionPropuestaAsesor.ClaveValidar(id);
                            c.Parameters.Add("@hoy", SqlDbType.DateTime).Value = hoy.Date;
                            using (SqlDataReader l = await c.ExecuteReaderAsync().ConfigureAwait(false))
                            {
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.Propuesta = LeerPropuesta(l);
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.Autores.Add(Cad(l, 0));
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.Votos.Add(new VotoLeidoAsesor
                                    {
                                        Usuario = Cad(l, 0),
                                        Voto = Cad(l, 1),
                                        Motivo = Cad(l, 2),
                                        Fecha = l.GetDateTime(3),
                                        FechaModificacion = l.GetDateTime(4),
                                        Origen = Cad(l, 5)
                                    });
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.Control[Cad(l, 0)] = new ControlVotanteAsesor { Contestadas = l.GetInt32(1), Aciertos = l.GetInt32(2) };
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.CriterioActivo = l.GetBoolean(0);
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                while (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.ClavesJ.Add(Cad(l, 0));
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.ValidarHoy = l.GetInt32(0);
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.ValidarEsta = l.GetInt32(0);
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    e.Trivial = l.GetInt32(0);
                                    e.TrivialEsControl = l.GetBoolean(1);
                                }
                                await l.NextResultAsync().ConfigureAwait(false);
                                if (await l.ReadAsync().ConfigureAwait(false))
                                {
                                    r.TotalAntes = l.GetInt32(0);
                                }
                            }
                        }

                        PlanDecisionAsesor plan = planificar(e) ?? new PlanDecisionAsesor();
                        r.Plan = plan;
                        r.TotalDespues = r.TotalAntes;
                        if (ensayo)
                        {
                            transaccion.Rollback();
                            return r;
                        }
                        using (SqlCommand c = new SqlCommand(SqlEscritura(plan), conexion, transaccion))
                        {
                            ParametrosEscritura(c, plan, id, usuario);
                            object total = await c.ExecuteScalarAsync().ConfigureAwait(false);
                            r.TotalDespues = total == null || total is DBNull ? r.TotalAntes : Convert.ToInt32(total, CultureInfo.InvariantCulture);
                        }
                        transaccion.Commit();
                        return r;
                    }
                }
            }
            catch (Exception ex) when (RepositorioJuegoAsesorSql.EsSinTablasJuego(ex))
            {
                throw new AsesorGestionSinTablasException(ex);
            }
        }

        // ------------------------------------------------------------------------------------------------ Supervisión

        internal static readonly string SQL_PROPUESTAS = @"
DECLARE @t TABLE (Id int PRIMARY KEY, Orden int);
INSERT @t (Id, Orden)
SELECT x.Id, x.Orden FROM (
    SELECT p.Id, ROW_NUMBER() OVER (ORDER BY
        CASE p.Estado WHEN 'EnVotacion' THEN 0 WHEN 'SinRedactar' THEN 1 ELSE 2 END,
        CASE WHEN p.Estado = 'EnVotacion' THEN CASE WHEN p.Seguridad = 1 THEN 0 ELSE 1 END ELSE 0 END,
        CASE WHEN p.Estado IN ('EnVotacion', 'SinRedactar') THEN p.Fecha END,
        p.Fecha DESC) AS Orden
    FROM dbo.BuscadorAsesorPropuestas p WITH (NOLOCK)
    WHERE p.Fecha >= @desde AND p.Fecha < @hasta
      AND (@estado IS NULL OR p.Estado = @estado) AND (@tipo IS NULL OR p.Tipo = @tipo) AND (@seguridad IS NULL OR p.Seguridad = @seguridad)
      AND (@soloId IS NULL OR p.Id = @soloId)
) x WHERE x.Orden > (@pagina - 1) * @tamano AND x.Orden <= @pagina * @tamano;

SELECT COUNT(*), SUM(CASE WHEN p.Estado = 'EnVotacion' THEN 1 ELSE 0 END), SUM(CASE WHEN p.Estado = 'SinRedactar' THEN 1 ELSE 0 END),
       SUM(CASE WHEN p.Seguridad = 1 AND p.Estado IN ('EnVotacion', 'SinRedactar') THEN 1 ELSE 0 END)
FROM dbo.BuscadorAsesorPropuestas p WITH (NOLOCK)
WHERE p.Fecha >= @desde AND p.Fecha < @hasta
  AND (@estado IS NULL OR p.Estado = @estado) AND (@tipo IS NULL OR p.Tipo = @tipo) AND (@seguridad IS NULL OR p.Seguridad = @seguridad)
  AND (@soloId IS NULL OR p.Id = @soloId);

SELECT " + COLUMNAS_PROPUESTA + ", " + COLUMNAS_MENSAJE + @"
FROM @t t JOIN dbo.BuscadorAsesorPropuestas p WITH (NOLOCK) ON p.Id = t.Id
JOIN dbo.BuscadorAsesorMensajes m WITH (NOLOCK) ON m.Id = p.Mensaje
ORDER BY t.Orden;

SELECT " + COLUMNAS_APORTACION + @" FROM @t t JOIN dbo.BuscadorAsesorAportaciones a WITH (NOLOCK) ON a.Propuesta = t.Id ORDER BY a.Fecha;

SELECT v.Propuesta, v.Usuario, v.Voto, v.Motivo, v.Fecha, v.FechaModificacion, v.Origen
FROM @t t JOIN dbo.BuscadorAsesorVotos v WITH (NOLOCK) ON v.Propuesta = t.Id ORDER BY v.Fecha;

SELECT RTRIM(k.Clave), k.Activo FROM @t t JOIN dbo.BuscadorAsesorPropuestas p WITH (NOLOCK) ON p.Id = t.Id
JOIN dbo.BuscadorAsesorCriterios k WITH (NOLOCK) ON k.Clave = p.CriterioClave;
" + string.Format(CultureInfo.InvariantCulture, SQL_CONTROL, "AND t.Usuario IN (SELECT v.Usuario FROM @t x JOIN dbo.BuscadorAsesorVotos v WITH (NOLOCK) ON v.Propuesta = x.Id)") + SQL_HISTORIAL_PROPUESTAS;

        /// <summary>
        /// Lo anterior de la charla de las propuestas de la página que vienen de una continuación (para «Antes»), en el MISMO lote: los
        /// mensajes de esas charlas; cada propuesta se queda con los anteriores al suyo (en C#).
        /// </summary>
        internal const string SQL_HISTORIAL_PROPUESTAS = @"

SELECT h.Charla, h.Id, h.EsContinuacion, h.Pregunta, h.PreguntaClave
FROM dbo.BuscadorAsesorMensajes h WITH (NOLOCK)
WHERE h.Charla IN (SELECT m.Charla FROM @t t JOIN dbo.BuscadorAsesorPropuestas p WITH (NOLOCK) ON p.Id = t.Id
                   JOIN dbo.BuscadorAsesorMensajes m WITH (NOLOCK) ON m.Id = p.Mensaje WHERE m.EsContinuacion = 1)
ORDER BY h.Charla, h.Id;";

        public Task<PaginaPropuestasLeidaAsesor> LeerPropuestasAsync(FiltroPropuestasAsesor f) => Ejecutar(
            SQL_PROPUESTAS,
            c =>
            {
                c.Parameters.Add("@desde", SqlDbType.DateTime).Value = f.Desde;
                c.Parameters.Add("@hasta", SqlDbType.DateTime).Value = f.HastaExclusive;
                c.Parameters.Add("@estado", SqlDbType.VarChar, 12).Value = Db(f.Estado);
                c.Parameters.Add("@tipo", SqlDbType.VarChar, 20).Value = Db(f.Tipo);
                c.Parameters.Add("@seguridad", SqlDbType.Bit).Value = Db(f.Seguridad);
                c.Parameters.Add("@soloId", SqlDbType.Int).Value = Db(f.Id);
                c.Parameters.Add("@pagina", SqlDbType.Int).Value = Math.Max(1, f.Pagina);
                c.Parameters.Add("@tamano", SqlDbType.Int).Value = Math.Max(1, f.Tamano);
            },
            async l =>
            {
                PaginaPropuestasLeidaAsesor r = new PaginaPropuestasLeidaAsesor();
                if (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Total = l.GetInt32(0);
                    r.EnVotacion = l.IsDBNull(1) ? 0 : l.GetInt32(1);
                    r.SinRedactar = l.IsDBNull(2) ? 0 : l.GetInt32(2);
                    r.Seguridad = l.IsDBNull(3) ? 0 : l.GetInt32(3);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                Dictionary<int, PropuestaConMensajeAsesor> porId = new Dictionary<int, PropuestaConMensajeAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    PropuestaConMensajeAsesor p = new PropuestaConMensajeAsesor { Propuesta = LeerPropuesta(l), Mensaje = LeerMensaje(l, 19) };
                    r.Filas.Add(p);
                    porId[p.Propuesta.Id] = p;
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    if (porId.TryGetValue(l.GetInt32(1), out PropuestaConMensajeAsesor p))
                    {
                        p.Aportaciones.Add(LeerAportacion(l));
                    }
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    int id = l.GetInt32(0);
                    if (!r.Votos.TryGetValue(id, out List<VotoLeidoAsesor> lista))
                    {
                        r.Votos[id] = lista = new List<VotoLeidoAsesor>();
                    }
                    lista.Add(new VotoLeidoAsesor
                    {
                        Usuario = Cad(l, 1),
                        Voto = Cad(l, 2),
                        Motivo = Cad(l, 3),
                        Fecha = l.GetDateTime(4),
                        FechaModificacion = l.GetDateTime(5),
                        Origen = Cad(l, 6)
                    });
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.CriteriosActivos[Cad(l, 0)] = l.GetBoolean(1);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Control[Cad(l, 0)] = new ControlVotanteAsesor { Contestadas = l.GetInt32(1), Aciertos = l.GetInt32(2) };
                }
                if (await l.NextResultAsync().ConfigureAwait(false))
                {
                    while (await l.ReadAsync().ConfigureAwait(false))
                    {
                        Guid charla = l.GetGuid(0);
                        if (!r.Historiales.TryGetValue(charla, out List<MensajeHistorialAsesor> h))
                        {
                            r.Historiales[charla] = h = new List<MensajeHistorialAsesor>();
                        }
                        h.Add(new MensajeHistorialAsesor { Id = l.GetInt32(1), EsContinuacion = l.GetBoolean(2), Pregunta = Cad(l, 3), PreguntaClave = Cad(l, 4) });
                    }
                }
                return r;
            });

        internal const string SQL_CRITERIOS_JUEGO = @"
SELECT RTRIM(k.Clave), k.Datos, k.Activo,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.BuscadorAsesorVectores v WITH (NOLOCK) WHERE v.Tipo = 'C' AND v.Clave = k.Clave) THEN 1 ELSE 0 END
FROM dbo.BuscadorAsesorCriterios k WITH (NOLOCK)
WHERE k.Origen = 'Juego'
ORDER BY k.Fecha DESC;";

        public Task<List<CriterioJuegoLeidoAsesor>> LeerCriteriosJuegoAsync() => Ejecutar(
            SQL_CRITERIOS_JUEGO,
            null,
            async l =>
            {
                List<CriterioJuegoLeidoAsesor> r = new List<CriterioJuegoLeidoAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Add(new CriterioJuegoLeidoAsesor { Clave = Cad(l, 0), Datos = Cad(l, 1), Activo = l.GetBoolean(2), TieneVector = l.GetInt32(3) == 1 });
                }
                return r;
            });

        internal const string SQL_CRITERIO = "SELECT RTRIM(Clave), RTRIM(Origen), Datos, Activo FROM dbo.BuscadorAsesorCriterios WITH (NOLOCK) WHERE Clave = @clave";

        public Task<CriterioLeidoAsesor> LeerCriterioAsync(string clave) => Ejecutar(
            SQL_CRITERIO,
            c => c.Parameters.Add("@clave", SqlDbType.VarChar, 100).Value = Recortar((clave ?? string.Empty).Trim(), 100),
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new CriterioLeidoAsesor { Clave = Cad(l, 0), Origen = Cad(l, 1), Datos = Cad(l, 2), Activo = l.GetBoolean(3) }
                : null);

        // 28/12/26: activar o desactivar (sin @datos) vale para un criterio de cualquier origen; cambiar sus Datos, solo los del juego
        internal const string SQL_CAMBIAR_CRITERIO = @"
SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.BuscadorAsesorCriterios SET Activo = ISNULL(@activo, Activo), Datos = ISNULL(@datos, Datos), Usuario = @usuario, Fecha = GETDATE()
WHERE Clave = @clave AND (Origen = 'Juego' OR @datos IS NULL);
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario);
COMMIT;";

        public Task CambiarCriterioAsync(string clave, bool? activo, string datos, string usuario, string rastroAnterior, string rastroNuevo) => Ejecutar(
            SQL_CAMBIAR_CRITERIO,
            c =>
            {
                c.Parameters.Add("@clave", SqlDbType.VarChar, 100).Value = Recortar(clave, 100);
                c.Parameters.Add("@activo", SqlDbType.Bit).Value = Db(activo);
                c.Parameters.Add("@datos", SqlDbType.NVarChar, -1).Value = Db(datos);
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario ?? string.Empty, 50);
                c.Parameters.Add("@tabla", SqlDbType.NVarChar, 50).Value = "BuscadorAsesorCriterio";
                c.Parameters.Add("@anterior", SqlDbType.NVarChar, -1).Value = Db(rastroAnterior);
                c.Parameters.Add("@nuevo", SqlDbType.NVarChar, -1).Value = Db(rastroNuevo);
            });

        internal const string SQL_MENSAJES_RETO = @"
SELECT TOP (@maximo) m.Id, m.Charla, m.Usuario, m.Cliente, m.Fecha, m.Pregunta, m.EsContinuacion, m.Respuesta, m.Detalle, r.Apto,
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorValoraciones v WITH (NOLOCK) WHERE v.Mensaje = m.Id) AS Valoraciones
FROM dbo.BuscadorAsesorMensajes m WITH (NOLOCK)
LEFT JOIN dbo.BuscadorAsesorRetos r WITH (NOLOCK) ON r.Mensaje = m.Id
WHERE m.EsContinuacion = 0 AND m.Cliente IS NULL
ORDER BY m.Id DESC;";

        public Task<List<MensajeJuegoAsesor>> LeerMensajesRetoAsync(int maximo) => Ejecutar(
            SQL_MENSAJES_RETO,
            c => c.Parameters.Add("@maximo", SqlDbType.Int).Value = maximo,
            async l =>
            {
                List<MensajeJuegoAsesor> r = new List<MensajeJuegoAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    MensajeJuegoAsesor m = LeerMensaje(l, 0);
                    m.AptoForzado = l.IsDBNull(9) ? (bool?)null : l.GetBoolean(9);
                    m.Valoraciones = l.GetInt32(10);
                    r.Add(m);
                }
                return r;
            });

        internal const string SQL_RESUMEN = @"
DECLARE @gHoy decimal(18, 6) = 0, @gMes decimal(18, 6) = 0;
SELECT @gHoy = ISNULL(SUM(CASE WHEN Fecha >= @hoy THEN Coste ELSE 0 END), 0), @gMes = ISNULL(SUM(Coste), 0)
FROM dbo.BuscadorAsesorGastos WITH (NOLOCK) WHERE Fecha >= DATEFROMPARTS(YEAR(@hoy), MONTH(@hoy), 1);
SELECT
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Fecha >= @hoy AND Cliente IS NULL),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Fecha >= @lunes AND Cliente IS NULL),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorValoraciones WITH (NOLOCK) WHERE Fecha >= @lunes),
    (SELECT COUNT(DISTINCT x.U) FROM (
        SELECT CASE WHEN CHARINDEX('\', Usuario) > 0 THEN SUBSTRING(Usuario, CHARINDEX('\', Usuario) + 1, 50) ELSE Usuario END AS U
        FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Fecha >= @lunes AND Cliente IS NULL
        UNION SELECT CASE WHEN CHARINDEX('\', Usuario) > 0 THEN SUBSTRING(Usuario, CHARINDEX('\', Usuario) + 1, 50) ELSE Usuario END
        FROM dbo.BuscadorAsesorValoraciones WITH (NOLOCK) WHERE Fecha >= @lunes
        UNION SELECT Usuario FROM dbo.BuscadorAsesorVotos WITH (NOLOCK) WHERE FechaModificacion >= @lunes) x),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK) WHERE Estado = 'EnVotacion'),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK) WHERE Estado = 'SinRedactar'),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK) WHERE Seguridad = 1 AND Estado IN ('EnVotacion', 'SinRedactar')),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK) WHERE Estado = 'Aceptada' AND Decidida >= @lunes AND DecididaPor = 'Votos'),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorPropuestas WITH (NOLOCK) WHERE Estado = 'Rechazada' AND Decidida >= @lunes),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorCriterios WITH (NOLOCK) WHERE Origen = 'Juego' AND Activo = 1),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorVotos WITH (NOLOCK) WHERE FechaModificacion >= @lunes),
    (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Fecha >= @hoy AND Cliente IS NULL) + @gHoy,
    (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WITH (NOLOCK) WHERE Fecha >= DATEFROMPARTS(YEAR(@hoy), MONTH(@hoy), 1)) + @gMes;";

        public Task<ResumenBdGestionAsesor> LeerResumenAsync(DateTime lunes, DateTime hoy) => Ejecutar(
            SQL_RESUMEN,
            c =>
            {
                c.Parameters.Add("@lunes", SqlDbType.DateTime).Value = lunes.Date;
                c.Parameters.Add("@hoy", SqlDbType.DateTime).Value = hoy.Date;
            },
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new ResumenBdGestionAsesor
                {
                    PreguntasHoy = l.GetInt32(0),
                    PreguntasSemana = l.GetInt32(1),
                    Valoraciones = l.GetInt32(2),
                    Participantes = l.GetInt32(3),
                    EnVotacion = l.GetInt32(4),
                    SinRedactar = l.GetInt32(5),
                    Seguridad = l.GetInt32(6),
                    AceptadasSolasSemana = l.GetInt32(7),
                    RechazadasSemana = l.GetInt32(8),
                    CriteriosDelJuego = l.GetInt32(9),
                    VotosSemana = l.GetInt32(10),
                    GastoHoy = l.GetDecimal(11),
                    GastoMes = l.GetDecimal(12)
                }
                : new ResumenBdGestionAsesor());

        internal static readonly string SQL_VOTANTES = @"
SELECT v.Usuario, COUNT(*) FROM dbo.BuscadorAsesorVotos v WITH (NOLOCK) GROUP BY v.Usuario;
" + string.Format(CultureInfo.InvariantCulture, SQL_CONTROL, string.Empty);

        public Task<List<VotanteLeidoAsesor>> LeerVotantesAsync() => Ejecutar(
            SQL_VOTANTES,
            null,
            async l =>
            {
                Dictionary<string, VotanteLeidoAsesor> r = new Dictionary<string, VotanteLeidoAsesor>(StringComparer.OrdinalIgnoreCase);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    r[Cad(l, 0)] = new VotanteLeidoAsesor { Usuario = Cad(l, 0), Votos = l.GetInt32(1) };
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    string u = Cad(l, 0);
                    if (!r.TryGetValue(u, out VotanteLeidoAsesor v))
                    {
                        r[u] = v = new VotanteLeidoAsesor { Usuario = u };
                    }
                    v.Contestadas = l.GetInt32(1);
                    v.Aciertos = l.GetInt32(2);
                }
                return r.Values.OrderBy(x => x.Usuario, StringComparer.OrdinalIgnoreCase).ToList();
            });
    }
}
