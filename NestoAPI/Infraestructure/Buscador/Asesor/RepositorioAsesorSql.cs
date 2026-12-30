using NestoAPI.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>El acceso a datos del asesor (tablas dbo.BuscadorAsesor*, fuera del EDMX).</summary>
    public interface IRepositorioAsesor
    {
        Task<CharlaAsesor> LeerCharlaAsync(Guid charla);
        Task<List<MensajeHistorialAsesor>> LeerHistorialAsync(Guid charla);
        Task<int> PreguntasHoyAsync(string usuario);
        /// <summary>El producto con esa referencia en la empresa por defecto, también si está anulado; null si no existe.</summary>
        Task<ProductoLeidoAsesor> LeerProductoAsync(string referencia);
        /// <summary>Lo gastado hoy por los empleados (las preguntas sin cliente).</summary>
        Task<decimal> GastoHoyAsync();
        /// <summary>Lo gastado hoy por los clientes de la tienda.</summary>
        Task<decimal> GastoHoyClientesAsync();
        /// <summary>Las conversaciones que ha empezado hoy un cliente de la tienda.</summary>
        Task<int> PreguntasNuevasHoyClienteAsync(string cliente);
        Task<int> GuardarMensajeAsync(MensajeAsesorNuevo mensaje);
        /// <summary>Quién hizo la pregunta del mensaje; null si no existe.</summary>
        Task<string> LeerUsuarioMensajeAsync(int mensaje);
        Task GuardarValoracionAsync(int mensaje, string usuario, ValoracionAsesorDTO valoracion);
        Task<PaginaMensajesAsesorDTO> LeerMensajesAsync(DateTime desde, DateTime hastaExclusive, string nota, int pagina, int tamano);
        Task<EstadoBdAsesor> LeerEstadoAsync();
        Task<DatosCatalogoAsesor> LeerDatosCatalogoAsync();
        Task<List<HuellaVectorAsesor>> LeerHuellasVectoresAsync();
        Task<List<VectorAsesor>> LeerVectoresAsync();
        Task GuardarVectoresAsync(IList<VectorAsesor> vectores);
    }

    public class RepositorioAsesorSql : IRepositorioAsesor
    {
        internal const int ERROR_OBJETO_NO_EXISTE = 208;
        private readonly string cadenaConexion;

        public RepositorioAsesorSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static RepositorioAsesorSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RepositorioAsesorSql(origen.ConnectionString);
        }

        /// <summary>Un 208 (la tabla no existe) es que falta el script: <see cref="AsesorSinTablasException"/>.</summary>
        internal static bool EsSinTablas(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is SqlException sql && sql.Number == ERROR_OBJETO_NO_EXISTE)
                {
                    return true;
                }
            }
            return false;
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
            catch (Exception ex) when (EsSinTablas(ex))
            {
                throw new AsesorSinTablasException(ex);
            }
        }

        private static string Cad(SqlDataReader l, int i) => l.IsDBNull(i) ? null : l.GetString(i);

        private static JToken Json(string s)
        {
            try
            {
                return TextoPython.Leer(s);
            }
            catch
            {
                return s == null ? null : new JValue(s);
            }
        }

        internal const string SQL_CHARLA = @"
SELECT c.Id, RTRIM(c.Usuario), RTRIM(c.Cliente),
       ISNULL((SELECT MAX(m.Fecha) FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id), c.Creada),
       (SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id)
FROM dbo.BuscadorAsesorCharlas c WHERE c.Id = @id";

        public Task<CharlaAsesor> LeerCharlaAsync(Guid charla) => Ejecutar(
            SQL_CHARLA,
            c => c.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = charla,
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new CharlaAsesor { Id = l.GetGuid(0), Usuario = Cad(l, 1), Cliente = Cad(l, 2), UltimaActividad = l.GetDateTime(3), Mensajes = l.GetInt32(4) }
                : null);

        public Task<List<MensajeHistorialAsesor>> LeerHistorialAsync(Guid charla) => Ejecutar(
            "SELECT Id, EsContinuacion, Pregunta, PreguntaClave FROM dbo.BuscadorAsesorMensajes WHERE Charla = @id ORDER BY Id",
            c => c.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = charla,
            async l =>
            {
                List<MensajeHistorialAsesor> lista = new List<MensajeHistorialAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new MensajeHistorialAsesor { Id = l.GetInt32(0), EsContinuacion = l.GetBoolean(1), Pregunta = Cad(l, 2), PreguntaClave = Cad(l, 3) });
                }
                return lista;
            });

        internal const string SQL_PRODUCTO = @"
SELECT RTRIM(p.[Número]), RTRIM(p.Nombre), RTRIM(p.Familia), ISNULL(p.Estado, 0) FROM Productos p WITH (NOLOCK)
WHERE p.Empresa = @empresa AND p.[Número] = @producto";

        public Task<ProductoLeidoAsesor> LeerProductoAsync(string referencia) => Ejecutar(
            SQL_PRODUCTO,
            c =>
            {
                // Tipados como las columnas (char), para que use la clave
                c.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                c.Parameters.Add("@producto", SqlDbType.Char, 15).Value = referencia;
            },
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new ProductoLeidoAsesor { Producto = Cad(l, 0), Nombre = Cad(l, 1), Familia = Cad(l, 2), Estado = Convert.ToInt32(l.GetValue(3)) }
                : null);

        public Task<int> PreguntasHoyAsync(string usuario) => Ejecutar(
            "SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes WHERE Usuario = @usuario AND Fecha >= CAST(GETDATE() AS date)",
            c => c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50),
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0);

        /// <summary>
        /// El gasto de hoy de los empleados: sus preguntas y, con el script de gestión, lo que se gasta en redactar propuestas y en «Probar»
        /// (dbo.BuscadorAsesorGastos). Sin esa tabla, como antes: solo se lee si existe.
        /// </summary>
        internal const string SQL_GASTO_HOY = @"
DECLARE @g decimal(18, 6) = (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= CAST(GETDATE() AS date) AND Cliente IS NULL);
IF OBJECT_ID('dbo.BuscadorAsesorGastos', 'U') IS NOT NULL
    SELECT @g = @g + ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorGastos WITH (NOLOCK) WHERE Fecha >= CAST(GETDATE() AS date);
SELECT @g;";

        public Task<decimal> GastoHoyAsync() => Ejecutar(
            SQL_GASTO_HOY,
            null,
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetDecimal(0) : 0m);

        public Task<decimal> GastoHoyClientesAsync() => Ejecutar(
            "SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= CAST(GETDATE() AS date) AND Cliente IS NOT NULL",
            null,
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetDecimal(0) : 0m);

        public Task<int> PreguntasNuevasHoyClienteAsync(string cliente) => Ejecutar(
            "SELECT COUNT(*) FROM dbo.BuscadorAsesorCharlas WHERE Cliente = @cliente AND Creada >= CAST(GETDATE() AS date)",
            c => c.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = Recortar((cliente ?? string.Empty).Trim(), 10),
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0);

        internal const string SQL_GUARDAR_MENSAJE = @"
SET XACT_ABORT ON;
BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorCharlas WITH (UPDLOCK, HOLDLOCK) WHERE Id = @charla)
    INSERT dbo.BuscadorAsesorCharlas (Id, Usuario, Cliente) VALUES (@charla, @usuario, @cliente);
INSERT dbo.BuscadorAsesorMensajes (Charla, Usuario, Cliente, Pregunta, EsContinuacion, PreguntaClave, Entendido, Respuesta, Detalle, VersionesTextos,
    Modelo, TokensEntrada, TokensSalida, Coste, Pasos, Milisegundos)
VALUES (@charla, @usuario, @cliente, @pregunta, @esContinuacion, @preguntaClave, @entendido, @respuesta, @detalle, @versiones,
    @modelo, @tokensEntrada, @tokensSalida, @coste, @pasos, @milisegundos);
DECLARE @id int = CAST(SCOPE_IDENTITY() AS int);
COMMIT;
SELECT @id;";

        public Task<int> GuardarMensajeAsync(MensajeAsesorNuevo m) => Ejecutar(
            SQL_GUARDAR_MENSAJE,
            c =>
            {
                c.Parameters.Add("@charla", SqlDbType.UniqueIdentifier).Value = m.Charla;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(m.Usuario, 50);
                c.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = string.IsNullOrWhiteSpace(m.Cliente) ? (object)DBNull.Value : Recortar(m.Cliente.Trim(), 10);
                c.Parameters.Add("@pregunta", SqlDbType.NVarChar, 1000).Value = Recortar(m.Pregunta, 1000);
                c.Parameters.Add("@esContinuacion", SqlDbType.Bit).Value = m.EsContinuacion;
                c.Parameters.Add("@preguntaClave", SqlDbType.NVarChar, 500).Value = (object)Recortar(m.PreguntaClave, 500) ?? DBNull.Value;
                c.Parameters.Add("@entendido", SqlDbType.NVarChar, -1).Value = (object)m.Entendido ?? DBNull.Value;
                c.Parameters.Add("@respuesta", SqlDbType.NVarChar, -1).Value = m.Respuesta ?? "{}";
                c.Parameters.Add("@detalle", SqlDbType.NVarChar, -1).Value = (object)m.Detalle ?? DBNull.Value;
                c.Parameters.Add("@versiones", SqlDbType.VarChar, 200).Value = (object)Recortar(m.VersionesTextos, 200) ?? DBNull.Value;
                c.Parameters.Add("@modelo", SqlDbType.VarChar, 50).Value = (object)Recortar(m.Modelo, 50) ?? DBNull.Value;
                c.Parameters.Add("@tokensEntrada", SqlDbType.Int).Value = m.TokensEntrada;
                c.Parameters.Add("@tokensSalida", SqlDbType.Int).Value = m.TokensSalida;
                SqlParameter coste = c.Parameters.Add("@coste", SqlDbType.Decimal);
                coste.Precision = 18;
                coste.Scale = 6;
                coste.Value = Math.Round(m.Coste, 6);
                c.Parameters.Add("@pasos", SqlDbType.NVarChar, -1).Value = (object)m.Pasos ?? DBNull.Value;
                c.Parameters.Add("@milisegundos", SqlDbType.Int).Value = m.Milisegundos;
            },
            async l => await l.ReadAsync().ConfigureAwait(false) ? l.GetInt32(0) : 0);

        public Task<string> LeerUsuarioMensajeAsync(int mensaje) => Ejecutar(
            "SELECT RTRIM(Usuario) FROM dbo.BuscadorAsesorMensajes WHERE Id = @id",
            c => c.Parameters.Add("@id", SqlDbType.Int).Value = mensaje,
            async l => await l.ReadAsync().ConfigureAwait(false) ? Cad(l, 0) : null);

        internal const string SQL_VALORAR = @"
SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.BuscadorAsesorValoraciones WITH (UPDLOCK, SERIALIZABLE)
SET Nota = @nota, Comentario = @comentario, [Daño] = @dano, FaltaPreguntar = @falta, ProductosOrden = @orden,
    ProductosEchaEnFalta = @echa, Fecha = GETDATE()
WHERE Mensaje = @mensaje AND Usuario = @usuario;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorValoraciones (Mensaje, Usuario, Nota, Comentario, [Daño], FaltaPreguntar, ProductosOrden, ProductosEchaEnFalta)
    VALUES (@mensaje, @usuario, @nota, @comentario, @dano, @falta, @orden, @echa);
COMMIT;
SELECT 1;";

        public Task GuardarValoracionAsync(int mensaje, string usuario, ValoracionAsesorDTO v) => Ejecutar(
            SQL_VALORAR,
            c =>
            {
                c.Parameters.Add("@mensaje", SqlDbType.Int).Value = mensaje;
                c.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(usuario, 50);
                c.Parameters.Add("@nota", SqlDbType.VarChar, 10).Value = v.Nota;
                c.Parameters.Add("@comentario", SqlDbType.NVarChar, 2000).Value = (object)Recortar(v.Comentario, 2000) ?? DBNull.Value;
                c.Parameters.Add("@dano", SqlDbType.Bit).Value = v.Daño;
                c.Parameters.Add("@falta", SqlDbType.NVarChar, 500).Value = (object)Recortar(v.FaltaPreguntar, 500) ?? DBNull.Value;
                c.Parameters.Add("@orden", SqlDbType.NVarChar, -1).Value = v.ProductosOrden == null ? (object)DBNull.Value : new JArray(v.ProductosOrden).ToString(Newtonsoft.Json.Formatting.None);
                c.Parameters.Add("@echa", SqlDbType.NVarChar, -1).Value = v.ProductosEchaEnFalta == null ? (object)DBNull.Value : new JArray(v.ProductosEchaEnFalta).ToString(Newtonsoft.Json.Formatting.None);
            },
            async l => await l.ReadAsync().ConfigureAwait(false));

        internal const string SQL_MENSAJES = @"
SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes m
WHERE m.Fecha >= @desde AND m.Fecha < @hasta
  AND (@nota IS NULL OR EXISTS (SELECT 1 FROM dbo.BuscadorAsesorValoraciones v WHERE v.Mensaje = m.Id AND v.Nota = @nota));

SELECT m.Id INTO #pagina FROM dbo.BuscadorAsesorMensajes m
WHERE m.Fecha >= @desde AND m.Fecha < @hasta
  AND (@nota IS NULL OR EXISTS (SELECT 1 FROM dbo.BuscadorAsesorValoraciones v WHERE v.Mensaje = m.Id AND v.Nota = @nota))
ORDER BY m.Id DESC OFFSET @saltar ROWS FETCH NEXT @filas ROWS ONLY;

SELECT m.Id, m.Charla, RTRIM(m.Usuario), m.Fecha, m.Pregunta, m.EsContinuacion, m.Entendido, m.Respuesta, m.Detalle, m.Modelo,
       m.VersionesTextos, m.Coste, m.Milisegundos
FROM dbo.BuscadorAsesorMensajes m INNER JOIN #pagina p ON p.Id = m.Id
ORDER BY m.Id DESC;

SELECT v.Mensaje, RTRIM(v.Usuario), v.Nota, v.Comentario, v.[Daño], v.FaltaPreguntar, v.ProductosOrden, v.ProductosEchaEnFalta, v.Fecha
FROM dbo.BuscadorAsesorValoraciones v INNER JOIN #pagina p ON p.Id = v.Mensaje
ORDER BY v.Mensaje DESC, v.Fecha;

DROP TABLE #pagina;";

        public Task<PaginaMensajesAsesorDTO> LeerMensajesAsync(DateTime desde, DateTime hastaExclusive, string nota, int pagina, int tamano) => Ejecutar(
            SQL_MENSAJES,
            c =>
            {
                c.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                c.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hastaExclusive;
                c.Parameters.Add("@nota", SqlDbType.VarChar, 10).Value = (object)nota ?? DBNull.Value;
                c.Parameters.Add("@saltar", SqlDbType.Int).Value = (pagina - 1) * tamano;
                c.Parameters.Add("@filas", SqlDbType.Int).Value = tamano;
            },
            async l =>
            {
                PaginaMensajesAsesorDTO r = new PaginaMensajesAsesorDTO { Pagina = pagina, Tamano = tamano };
                if (await l.ReadAsync().ConfigureAwait(false))
                {
                    r.Total = l.GetInt32(0);
                }
                await l.NextResultAsync().ConfigureAwait(false);
                Dictionary<int, MensajeAsesorDTO> porId = new Dictionary<int, MensajeAsesorDTO>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    MensajeAsesorDTO m = new MensajeAsesorDTO
                    {
                        Id = l.GetInt32(0),
                        Charla = l.GetGuid(1),
                        Usuario = Cad(l, 2),
                        Fecha = l.GetDateTime(3),
                        Pregunta = Cad(l, 4),
                        EsContinuacion = l.GetBoolean(5),
                        Entendido = Json(Cad(l, 6)),
                        Respuesta = Json(Cad(l, 7)),
                        Detalle = Json(Cad(l, 8)),
                        Modelo = Cad(l, 9),
                        VersionesTextos = Cad(l, 10),
                        Coste = l.IsDBNull(11) ? 0 : l.GetDecimal(11),
                        Milisegundos = l.IsDBNull(12) ? 0 : l.GetInt32(12)
                    };
                    r.Mensajes.Add(m);
                    porId[m.Id] = m;
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    if (porId.TryGetValue(l.GetInt32(0), out MensajeAsesorDTO m))
                    {
                        m.Valoraciones.Add(new ValoracionGuardadaAsesorDTO
                        {
                            Mensaje = m.Id,
                            Usuario = Cad(l, 1),
                            Nota = Cad(l, 2),
                            Comentario = Cad(l, 3),
                            Daño = !l.IsDBNull(4) && l.GetBoolean(4),
                            FaltaPreguntar = Cad(l, 5),
                            ProductosOrden = Lista(Cad(l, 6)),
                            ProductosEchaEnFalta = Lista(Cad(l, 7)),
                            Fecha = l.GetDateTime(8)
                        });
                    }
                }
                return r;
            });

        private static List<string> Lista(string json) =>
            Json(json) is JArray a ? a.Select(x => x.Type == JTokenType.String ? x.Value<string>() : x.ToString()).ToList() : null;

        internal const string SQL_ESTADO = @"
DECLARE @gHoy decimal(18, 6) = 0, @gMes decimal(18, 6) = 0;
IF OBJECT_ID('dbo.BuscadorAsesorGastos', 'U') IS NOT NULL
    SELECT @gHoy = ISNULL(SUM(CASE WHEN Fecha >= CAST(GETDATE() AS date) THEN Coste ELSE 0 END), 0), @gMes = ISNULL(SUM(Coste), 0)
    FROM dbo.BuscadorAsesorGastos WITH (NOLOCK) WHERE Fecha >= DATEFROMPARTS(YEAR(GETDATE()), MONTH(GETDATE()), 1);
SELECT
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorFichas WHERE Activa = 1),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorCriterios WHERE Activo = 1),
    (SELECT COUNT(*) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= CAST(GETDATE() AS date)),
    (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= CAST(GETDATE() AS date) AND Cliente IS NULL) + @gHoy,
    (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= DATEFROMPARTS(YEAR(GETDATE()), MONTH(GETDATE()), 1)) + @gMes,
    (SELECT ISNULL(SUM(Coste), 0) FROM dbo.BuscadorAsesorMensajes WHERE Fecha >= CAST(GETDATE() AS date) AND Cliente IS NOT NULL);";

        public Task<EstadoBdAsesor> LeerEstadoAsync() => Ejecutar(
            SQL_ESTADO,
            null,
            async l => await l.ReadAsync().ConfigureAwait(false)
                ? new EstadoBdAsesor
                {
                    FichasActivas = l.GetInt32(0),
                    CriteriosActivos = l.GetInt32(1),
                    PreguntasHoy = l.GetInt32(2),
                    GastoHoy = l.GetDecimal(3),
                    GastoMes = l.GetDecimal(4),
                    GastoHoyClientes = l.GetDecimal(5)
                }
                : new EstadoBdAsesor());

        /// <summary>
        /// UNA lectura: textos vigentes, criterios activos y fichas activas con lo que se lee EN VIVO de la tabla de productos (nombre de la
        /// tienda si lo hay, grupo, subgrupo, familia, PVP, estado, exclusivo y tamaño). Una ficha de un producto anulado o que no existe, fuera.
        /// </summary>
        internal const string SQL_CATALOGO = @"
SELECT RTRIM(Clave), Version, Texto FROM dbo.BuscadorAsesorTextos WHERE Vigente = 1 ORDER BY Clave, Version;

SELECT RTRIM(Clave), RTRIM(Origen), Datos FROM dbo.BuscadorAsesorCriterios WHERE Activo = 1 ORDER BY Clave;

SELECT RTRIM(f.Producto), f.Texto, f.Resumen, f.Venta,
       CASE WHEN p.[Número] IS NULL THEN 0 ELSE 1 END AS Existe,
       ISNULL(NULLIF(LTRIM(RTRIM(pp.Nombre)), ''), LTRIM(RTRIM(p.Nombre))) AS Nombre,
       ISNULL(RTRIM(p.Grupo), '') AS Grupo,
       ISNULL(RTRIM(s.[Descripción]), '') AS Subgrupo,
       ISNULL(RTRIM(fa.[Descripción]), '') AS Familia,
       CAST(ISNULL(p.PVP, 0) AS float) AS Pvp,
       CAST(ISNULL(p.Estado, 0) AS int) AS Estado,
       CAST(ISNULL(p.ExclusivoProfesional, 0) AS bit) AS Exclusivo,
       CAST(p.[Tamaño] AS int) AS Tamano,
       NULLIF(LTRIM(RTRIM(p.UnidadMedida)), '') AS UnidadMedida
FROM dbo.BuscadorAsesorFichas f
LEFT JOIN Productos p ON p.Empresa = @empresa AND p.[Número] = f.Producto
LEFT JOIN SubGruposProducto s ON s.Empresa = p.Empresa AND s.Grupo = p.Grupo AND s.[Número] = p.SubGrupo
LEFT JOIN Familias fa ON fa.Empresa = p.Empresa AND fa.[Número] = p.Familia
LEFT JOIN PrestashopProductos pp ON pp.Empresa = p.Empresa AND pp.[Número] = p.[Número]
WHERE f.Activa = 1
ORDER BY f.Producto;";

        public Task<DatosCatalogoAsesor> LeerDatosCatalogoAsync() => Ejecutar(
            SQL_CATALOGO,
            c => c.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_POR_DEFECTO,
            async l =>
            {
                DatosCatalogoAsesor d = new DatosCatalogoAsesor();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    d.Textos[l.GetString(0)] = new TextoVigenteAsesor { Clave = l.GetString(0), Version = l.GetInt32(1), Texto = Cad(l, 2) };
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    d.Criterios.Add(new CriterioAsesor
                    {
                        Clave = l.GetString(0),
                        Origen = Cad(l, 1),
                        Datos = CriterioAsesor.Normalizar(Json(Cad(l, 2)) as JObject)
                    });
                }
                await l.NextResultAsync().ConfigureAwait(false);
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    string producto = l.GetString(0);
                    bool existe = l.GetInt32(4) == 1;
                    int estado = l.GetInt32(10);
                    if (!existe || estado < 0)
                    {
                        d.FichasFuera.Add(producto);
                        continue;
                    }
                    d.Productos.Add(new ProductoAsesor
                    {
                        Producto = producto,
                        Texto = Cad(l, 1) ?? string.Empty,
                        Resumen = Json(Cad(l, 2)) as JObject,
                        Venta = Json(Cad(l, 3)) as JObject,
                        Nombre = Cad(l, 5) ?? string.Empty,
                        Grupo = Cad(l, 6) ?? string.Empty,
                        Subgrupo = Cad(l, 7) ?? string.Empty,
                        Familia = Cad(l, 8) ?? string.Empty,
                        Pvp = l.GetDouble(9),
                        Estado = estado,
                        Exclusivo = l.GetBoolean(11),
                        Tamano = l.IsDBNull(12) ? (int?)null : l.GetInt32(12),
                        UnidadMedida = Cad(l, 13)
                    });
                }
                return d;
            },
            120);

        public Task<List<HuellaVectorAsesor>> LeerHuellasVectoresAsync() => Ejecutar(
            "SELECT RTRIM(Tipo), RTRIM(Clave), RTRIM(Huella), RTRIM(Modelo) FROM dbo.BuscadorAsesorVectores",
            null,
            async l =>
            {
                List<HuellaVectorAsesor> lista = new List<HuellaVectorAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new HuellaVectorAsesor { Tipo = l.GetString(0), Clave = l.GetString(1), Huella = Cad(l, 2), Modelo = Cad(l, 3) });
                }
                return lista;
            });

        public Task<List<VectorAsesor>> LeerVectoresAsync() => Ejecutar(
            "SELECT RTRIM(Tipo), RTRIM(Clave), RTRIM(Huella), RTRIM(Modelo), Vector FROM dbo.BuscadorAsesorVectores",
            null,
            async l =>
            {
                List<VectorAsesor> lista = new List<VectorAsesor>();
                while (await l.ReadAsync().ConfigureAwait(false))
                {
                    lista.Add(new VectorAsesor
                    {
                        Tipo = l.GetString(0),
                        Clave = l.GetString(1),
                        Huella = Cad(l, 2),
                        Modelo = Cad(l, 3),
                        Vector = l.IsDBNull(4) ? null : VectorAsesor.DeBytes((byte[])l.GetValue(4))
                    });
                }
                return lista;
            },
            300);

        internal const string SQL_GUARDAR_VECTOR = @"
UPDATE dbo.BuscadorAsesorVectores SET Huella = @huella, Modelo = @modelo, Vector = @vector, Fecha = GETDATE()
WHERE Tipo = @tipo AND Clave = @clave;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorVectores (Tipo, Clave, Huella, Modelo, Vector) VALUES (@tipo, @clave, @huella, @modelo, @vector);";

        public async Task GuardarVectoresAsync(IList<VectorAsesor> vectores)
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                {
                    await conexion.OpenAsync().ConfigureAwait(false);
                    foreach (VectorAsesor v in vectores)
                    {
                        using (SqlCommand c = new SqlCommand(SQL_GUARDAR_VECTOR, conexion))
                        {
                            c.Parameters.Add("@tipo", SqlDbType.Char, 1).Value = v.Tipo;
                            c.Parameters.Add("@clave", SqlDbType.VarChar, 100).Value = v.Clave;
                            c.Parameters.Add("@huella", SqlDbType.Char, 64).Value = v.Huella;
                            c.Parameters.Add("@modelo", SqlDbType.VarChar, 50).Value = v.Modelo;
                            c.Parameters.Add("@vector", SqlDbType.VarBinary, -1).Value = VectorAsesor.ABytes(v.Vector);
                            await c.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception ex) when (EsSinTablas(ex))
            {
                throw new AsesorSinTablasException(ex);
            }
        }

        private static string Recortar(string s, int n) => s == null ? null : s.Length > n ? s.Substring(0, n) : s;
    }
}
