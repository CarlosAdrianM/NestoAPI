using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    /// <summary>Una encuesta decidida por el gobernador (dbo.CalidadEncuestas) que todavía no se ha mandado.</summary>
    public class EncuestaPendienteEnvio
    {
        public int Id { get; set; }
        public CandidataEncuesta Candidata { get; set; }
    }

    /// <summary>Una fila de los resultados: un envío (no ensayo) con su respuesta, si la hay.</summary>
    public class FilaResultadoEncuesta
    {
        public int EnvioId { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Tema { get; set; }
        public string Origen { get; set; }
        public int? Pedido { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public string Canal { get; set; }
        public DateTime EnviadaEl { get; set; }
        /// <summary>No se llegó a entregar (el SMTP o la push fallaron): no cuenta como enviada.</summary>
        public string Error { get; set; }
        public NotaEncuesta? Nota { get; set; }
        public string Comentario { get; set; }
        public DateTime? RespondidaEl { get; set; }
        public bool Dudosa { get; set; }
    }

    public interface IRepositorioEnvioEncuestas
    {
        /// <summary>Las tablas de E1 y las de Scripts/Issue914v_CalidadEncuestasEnvios.sql.</summary>
        bool ExistenTablas();
        /// <summary>Las encuestas decididas con día en [desde, hasta), sin EnviadaEl y sin ningún envío, de la más reciente a la más antigua.</summary>
        List<EncuestaPendienteEnvio> LeerPendientes(string empresa, DateTime desde, DateTime hasta, int tope);
        /// <summary>Envíos de verdad (no ensayo, sin error) desde esa hora.</summary>
        int EnviadasDesde(string empresa, DateTime desde);
        /// <summary>«cliente|contacto» → el vendedor de la ficha hoy.</summary>
        Dictionary<string, string> VendedoresFicha(string empresa, IReadOnlyCollection<string> clientes);
        /// <summary>Guarda el envío (y, si es de una encuesta decidida, le pone EnviadaEl, CanalEnvio y Sombra = 0) en una transacción. Su Id.</summary>
        int Registrar(EnvioEncuestaGuardado envio);
        /// <summary>No se ha podido entregar: el envío se queda con el error y la encuesta vuelve a como estaba (no se reintenta).</summary>
        void MarcarFallo(int envioId, int? encuestaId, string error);
        EnvioEncuestaGuardado LeerEnvio(string huella);
        RespuestaEncuestaGuardada LeerRespuesta(int envioId);
        /// <summary>Inserta o actualiza la respuesta del envío (una por envío).</summary>
        void GuardarRespuesta(RespuestaEncuestaGuardada respuesta);
        /// <summary>Pone el comentario a la respuesta del envío (si la hay). False si no hay respuesta.</summary>
        bool GuardarComentario(int envioId, string comentario, DateTime ahora);
        /// <summary>Baja de las encuestas (CorreosPostCompraBajas con Tipo EncuestasCalidad), como la de las preferencias de la app.</summary>
        void DarDeBaja(string empresa, string cliente, string motivo, string usuario);
        List<FilaResultadoEncuesta> LeerResultados(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// NestoAPI#914 E2: lectura y escritura de dbo.CalidadEncuestasEnvios y dbo.CalidadEncuestasRespuestas (fuera del EDMX, SQL a mano;
    /// Scripts/Issue914v_CalidadEncuestasEnvios.sql). Conexión propia sin alistar. Lecturas con NOLOCK salvo las que deciden una escritura
    /// (la respuesta de un envío).
    /// </summary>
    public class RepositorioEnvioEncuestasSql : IRepositorioEnvioEncuestas
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (encuestas #914 E2)";
        internal const int TIMEOUT_SEGUNDOS = 120;

        internal const string SQL_TABLAS = @"
SELECT CAST(CASE WHEN OBJECT_ID('dbo.CalidadEncuestas', 'U') IS NULL OR OBJECT_ID('dbo.CalidadEncuestasEnvios', 'U') IS NULL
                   OR OBJECT_ID('dbo.CalidadEncuestasRespuestas', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_PENDIENTES = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT TOP (@tope) e.Id, RTRIM(e.Cliente) AS Cliente, RTRIM(e.Contacto) AS Contacto, CAST(e.Fecha AS datetime) AS Dia, RTRIM(e.Tema) AS Tema,
       RTRIM(e.Origen) AS Origen, RTRIM(e.Clase) AS Clase, e.Motivo, e.FechaEvento, e.Pedido, RTRIM(e.Factura) AS Factura, e.Envio, e.EventoId,
       RTRIM(e.Producto) AS Producto, e.NombreProducto, RTRIM(e.Vendedor) AS Vendedor, e.NombreVendedor, RTRIM(e.AmbitoVendedor) AS AmbitoVendedor,
       e.Profesora, RTRIM(e.CanalPrevisto) AS CanalPrevisto
FROM dbo.CalidadEncuestas e WITH (NOLOCK)
WHERE e.Empresa = @empresa AND e.Fecha >= @desde AND e.Fecha < @hasta AND e.EnviadaEl IS NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.CalidadEncuestasEnvios v WITH (NOLOCK) WHERE v.EncuestaId = e.Id)
ORDER BY e.Fecha DESC, e.Id;";

        internal const string SQL_ENVIADAS_DESDE = @"
SELECT COUNT(*) FROM dbo.CalidadEncuestasEnvios WITH (NOLOCK)
WHERE Empresa = @empresa AND Ensayo = 0 AND Error IS NULL AND EnviadaEl >= @desde;";

        /// <summary>El vendedor de la ficha de un lote de clientes. {0} = la lista de parámetros.</summary>
        internal const string SQL_VENDEDORES_FICHA = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT RTRIM([Nº Cliente]) AS Cliente, RTRIM(Contacto) AS Contacto, RTRIM(Vendedor) AS Vendedor
FROM Clientes WITH (NOLOCK)
WHERE Empresa = @empresa AND [Nº Cliente] IN ({0});";

        internal const string SQL_INSERTAR_ENVIO = @"
INSERT INTO dbo.CalidadEncuestasEnvios (EncuestaId, Empresa, Cliente, Contacto, Tema, Origen, Pedido, Vendedor, VendedorFicha, Canal, Destino,
    Pregunta, Huella, EnviadaEl, Caduca, Ensayo, Usuario)
VALUES (@encuestaId, @empresa, @cliente, @contacto, @tema, @origen, @pedido, @vendedor, @vendedorFicha, @canal, @destino,
    @pregunta, @huella, @enviadaEl, @caduca, @ensayo, @usuario);
SELECT CAST(SCOPE_IDENTITY() AS int);";

        internal const string SQL_MARCAR_ENCUESTA_ENVIADA = @"
UPDATE dbo.CalidadEncuestas SET EnviadaEl = @enviadaEl, CanalEnvio = @canal, Sombra = 0 WHERE Id = @encuestaId AND EnviadaEl IS NULL;";

        internal const string SQL_MARCAR_FALLO = @"
UPDATE dbo.CalidadEncuestasEnvios SET Error = @error WHERE Id = @id;
IF @encuestaId IS NOT NULL
    UPDATE dbo.CalidadEncuestas SET EnviadaEl = NULL, CanalEnvio = NULL, Sombra = 1 WHERE Id = @encuestaId;";

        internal const string SQL_LEER_ENVIO = @"
SELECT Id, EncuestaId, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, RTRIM(Contacto) AS Contacto, RTRIM(Tema) AS Tema, RTRIM(Origen) AS Origen,
       Pedido, RTRIM(Vendedor) AS Vendedor, RTRIM(VendedorFicha) AS VendedorFicha, RTRIM(Canal) AS Canal, Destino, Pregunta, Huella, EnviadaEl,
       Caduca, Ensayo, Usuario, Error
FROM dbo.CalidadEncuestasEnvios WHERE Huella = @huella;";

        internal const string SQL_LEER_RESPUESTA = @"
SELECT EnvioId, Nota, Comentario, RespondidaEl, ModificadaEl, ComentadaEl, CambiosNota, Dudosa
FROM dbo.CalidadEncuestasRespuestas WHERE EnvioId = @envioId;";

        // Una por envío (UNIQUE EnvioId): si dos pulsaciones llegan a la vez, la segunda actualiza (HOLDLOCK, como ProductosMotivoTecleo)
        internal const string SQL_GUARDAR_RESPUESTA = @"
MERGE dbo.CalidadEncuestasRespuestas WITH (HOLDLOCK) AS t
USING (SELECT @envioId AS EnvioId) AS s ON t.EnvioId = s.EnvioId
WHEN MATCHED THEN
    UPDATE SET Nota = @nota, ModificadaEl = @modificadaEl, CambiosNota = @cambios, Dudosa = @dudosa
WHEN NOT MATCHED THEN
    INSERT (EnvioId, Nota, RespondidaEl, ModificadaEl, CambiosNota, Dudosa)
    VALUES (@envioId, @nota, @respondidaEl, @modificadaEl, @cambios, @dudosa);";

        internal const string SQL_GUARDAR_COMENTARIO = @"
UPDATE dbo.CalidadEncuestasRespuestas SET Comentario = @comentario, ComentadaEl = @ahora WHERE EnvioId = @envioId;";

        internal const string SQL_RESULTADOS = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT v.Id AS EnvioId, RTRIM(v.Cliente) AS Cliente, RTRIM(v.Contacto) AS Contacto, RTRIM(v.Tema) AS Tema, RTRIM(v.Origen) AS Origen, v.Pedido,
       RTRIM(v.Vendedor) AS Vendedor, RTRIM(vd.[Descripción]) AS NombreVendedor, RTRIM(v.Canal) AS Canal, v.EnviadaEl, v.Error,
       r.Nota, r.Comentario, r.RespondidaEl, r.Dudosa
FROM dbo.CalidadEncuestasEnvios v WITH (NOLOCK)
LEFT JOIN dbo.CalidadEncuestasRespuestas r WITH (NOLOCK) ON r.EnvioId = v.Id
LEFT JOIN Vendedores vd WITH (NOLOCK) ON vd.Empresa = v.Empresa AND vd.[Número] = v.Vendedor
WHERE v.Empresa = @empresa AND v.Ensayo = 0 AND v.EnviadaEl >= @desde AND v.EnviadaEl < @hasta;";

        private readonly string cadenaConexion;

        public RepositorioEnvioEncuestasSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static RepositorioEnvioEncuestasSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioEnvioEncuestasSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        private SqlConnection Abrir()
        {
            var conexion = new SqlConnection(cadenaConexion);
            conexion.Open();
            return conexion;
        }

        private static SqlCommand Comando(SqlConnection conexion, string sql, SqlTransaction transaccion = null) =>
            new SqlCommand(sql, conexion, transaccion) { CommandTimeout = TIMEOUT_SEGUNDOS };

        public bool ExistenTablas()
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_TABLAS))
            {
                return Convert.ToBoolean(comando.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }

        public List<EncuestaPendienteEnvio> LeerPendientes(string empresa, DateTime desde, DateTime hasta, int tope)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_PENDIENTES))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@desde", SqlDbType.Date).Value = desde.Date;
                comando.Parameters.Add("@hasta", SqlDbType.Date).Value = hasta.Date;
                comando.Parameters.Add("@tope", SqlDbType.Int).Value = Math.Max(0, tope);
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerPendientes(r, empresa);
                }
            }
        }

        internal static List<EncuestaPendienteEnvio> LeerPendientes(IDataReader r, string empresa)
        {
            var lista = new List<EncuestaPendienteEnvio>();
            while (r.Read())
            {
                if (!Enum.TryParse(Cadena(r, "Tema"), out TemaEncuesta tema))
                {
                    continue;
                }
                _ = Enum.TryParse(Cadena(r, "Clase"), out ClaseCandidataEncuesta clase);
                lista.Add(new EncuestaPendienteEnvio
                {
                    Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
                    Candidata = new CandidataEncuesta
                    {
                        Empresa = empresa,
                        Cliente = Cadena(r, "Cliente"),
                        Contacto = Cadena(r, "Contacto"),
                        Dia = Convert.ToDateTime(r["Dia"], CultureInfo.InvariantCulture),
                        Tema = tema,
                        Origen = Cadena(r, "Origen"),
                        Clase = clase,
                        Motivo = Cadena(r, "Motivo"),
                        FechaEvento = Convert.ToDateTime(r["FechaEvento"], CultureInfo.InvariantCulture),
                        Pedido = Entero(r, "Pedido"),
                        Factura = Cadena(r, "Factura"),
                        Envio = Entero(r, "Envio"),
                        EventoId = Entero(r, "EventoId"),
                        Producto = Cadena(r, "Producto"),
                        NombreProducto = Cadena(r, "NombreProducto"),
                        Vendedor = Cadena(r, "Vendedor"),
                        NombreVendedor = Cadena(r, "NombreVendedor"),
                        AmbitoVendedor = Cadena(r, "AmbitoVendedor"),
                        Profesora = Cadena(r, "Profesora"),
                        Canal = Cadena(r, "CanalPrevisto")
                    }
                });
            }
            return lista;
        }

        public int EnviadasDesde(string empresa, DateTime desde)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_ENVIADAS_DESDE))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                return Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }

        public Dictionary<string, string> VendedoresFicha(string empresa, IReadOnlyCollection<string> clientes)
        {
            var resultado = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> lista = (clientes ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            using (SqlConnection conexion = Abrir())
            {
                for (int i = 0; i < lista.Count; i += LectorEncuestasSql.LOTE_CLIENTES)
                {
                    List<string> lote = lista.Skip(i).Take(LectorEncuestasSql.LOTE_CLIENTES).ToList();
                    string nombres = string.Join(", ", lote.Select((_, n) => "@c" + n.ToString(CultureInfo.InvariantCulture)));
                    using (SqlCommand comando = Comando(conexion, string.Format(CultureInfo.InvariantCulture, SQL_VENDEDORES_FICHA, nombres)))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        for (int n = 0; n < lote.Count; n++)
                        {
                            comando.Parameters.Add("@c" + n.ToString(CultureInfo.InvariantCulture), SqlDbType.VarChar, 10).Value = lote[n];
                        }
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                resultado[ReglaCanalEncuesta.Clave(Cadena(r, "Cliente"), Cadena(r, "Contacto"))] = Cadena(r, "Vendedor");
                            }
                        }
                    }
                }
            }
            return resultado;
        }

        public int Registrar(EnvioEncuestaGuardado e)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                int id;
                using (SqlCommand comando = Comando(conexion, SQL_INSERTAR_ENVIO, transaccion))
                {
                    comando.Parameters.Add("@encuestaId", SqlDbType.Int).Value = (object)e.EncuestaId ?? DBNull.Value;
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = e.Empresa;
                    comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = Recortar(e.Cliente, 10);
                    comando.Parameters.Add("@contacto", SqlDbType.VarChar, 3).Value = Recortar(e.Contacto ?? "0", 3);
                    comando.Parameters.Add("@tema", SqlDbType.VarChar, 30).Value = Recortar(e.Tema, 30);
                    comando.Parameters.Add("@origen", SqlDbType.VarChar, 50).Value = Recortar(e.Origen ?? string.Empty, 50);
                    comando.Parameters.Add("@pedido", SqlDbType.Int).Value = (object)e.Pedido ?? DBNull.Value;
                    comando.Parameters.Add("@vendedor", SqlDbType.VarChar, 10).Value = Nulo(Recortar(e.Vendedor, 10));
                    comando.Parameters.Add("@vendedorFicha", SqlDbType.VarChar, 10).Value = Nulo(Recortar(e.VendedorFicha, 10));
                    comando.Parameters.Add("@canal", SqlDbType.VarChar, 10).Value = e.Canal;
                    comando.Parameters.Add("@destino", SqlDbType.VarChar, 255).Value = Nulo(Recortar(e.Destino, 255));
                    comando.Parameters.Add("@pregunta", SqlDbType.NVarChar, 300).Value = Recortar(e.Pregunta ?? string.Empty, 300);
                    comando.Parameters.Add("@huella", SqlDbType.Char, 64).Value = e.Huella;
                    comando.Parameters.Add("@enviadaEl", SqlDbType.DateTime).Value = e.EnviadaEl;
                    comando.Parameters.Add("@caduca", SqlDbType.DateTime).Value = e.Caduca;
                    comando.Parameters.Add("@ensayo", SqlDbType.Bit).Value = e.Ensayo;
                    comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Recortar(e.Usuario ?? "NestoAPI", 50);
                    id = Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                if (e.EncuestaId.HasValue)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_MARCAR_ENCUESTA_ENVIADA, transaccion))
                    {
                        comando.Parameters.Add("@encuestaId", SqlDbType.Int).Value = e.EncuestaId.Value;
                        comando.Parameters.Add("@enviadaEl", SqlDbType.DateTime).Value = e.EnviadaEl;
                        comando.Parameters.Add("@canal", SqlDbType.VarChar, 10).Value = e.Canal;
                        _ = comando.ExecuteNonQuery();
                    }
                }
                transaccion.Commit();
                return id;
            }
        }

        public void MarcarFallo(int envioId, int? encuestaId, string error)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_MARCAR_FALLO))
            {
                comando.Parameters.Add("@id", SqlDbType.Int).Value = envioId;
                comando.Parameters.Add("@encuestaId", SqlDbType.Int).Value = (object)encuestaId ?? DBNull.Value;
                comando.Parameters.Add("@error", SqlDbType.NVarChar, 400).Value = Recortar(error ?? "Error", 400);
                _ = comando.ExecuteNonQuery();
            }
        }

        public EnvioEncuestaGuardado LeerEnvio(string huella)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_LEER_ENVIO))
            {
                comando.Parameters.Add("@huella", SqlDbType.Char, 64).Value = huella;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return r.Read() ? LeerEnvio(r) : null;
                }
            }
        }

        internal static EnvioEncuestaGuardado LeerEnvio(IDataRecord r) => new EnvioEncuestaGuardado
        {
            Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
            EncuestaId = Entero(r, "EncuestaId"),
            Empresa = Cadena(r, "Empresa"),
            Cliente = Cadena(r, "Cliente"),
            Contacto = Cadena(r, "Contacto"),
            Tema = Cadena(r, "Tema"),
            Origen = Cadena(r, "Origen"),
            Pedido = Entero(r, "Pedido"),
            Vendedor = Cadena(r, "Vendedor"),
            VendedorFicha = Cadena(r, "VendedorFicha"),
            Canal = Cadena(r, "Canal"),
            Destino = Cadena(r, "Destino"),
            Pregunta = Cadena(r, "Pregunta"),
            Huella = Cadena(r, "Huella"),
            EnviadaEl = Convert.ToDateTime(r["EnviadaEl"], CultureInfo.InvariantCulture),
            Caduca = Convert.ToDateTime(r["Caduca"], CultureInfo.InvariantCulture),
            Ensayo = Convert.ToBoolean(r["Ensayo"], CultureInfo.InvariantCulture),
            Usuario = Cadena(r, "Usuario"),
            Error = Cadena(r, "Error")
        };

        public RespuestaEncuestaGuardada LeerRespuesta(int envioId)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_LEER_RESPUESTA))
            {
                comando.Parameters.Add("@envioId", SqlDbType.Int).Value = envioId;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return r.Read() ? LeerRespuesta(r) : null;
                }
            }
        }

        internal static RespuestaEncuestaGuardada LeerRespuesta(IDataRecord r) => new RespuestaEncuestaGuardada
        {
            EnvioId = Convert.ToInt32(r["EnvioId"], CultureInfo.InvariantCulture),
            Nota = (NotaEncuesta)Convert.ToInt32(r["Nota"], CultureInfo.InvariantCulture),
            Comentario = Cadena(r, "Comentario"),
            RespondidaEl = Convert.ToDateTime(r["RespondidaEl"], CultureInfo.InvariantCulture),
            ModificadaEl = Convert.ToDateTime(r["ModificadaEl"], CultureInfo.InvariantCulture),
            ComentadaEl = r["ComentadaEl"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["ComentadaEl"], CultureInfo.InvariantCulture),
            CambiosNota = Convert.ToInt32(r["CambiosNota"], CultureInfo.InvariantCulture),
            Dudosa = Convert.ToBoolean(r["Dudosa"], CultureInfo.InvariantCulture)
        };

        public void GuardarRespuesta(RespuestaEncuestaGuardada respuesta)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_GUARDAR_RESPUESTA))
            {
                comando.Parameters.Add("@envioId", SqlDbType.Int).Value = respuesta.EnvioId;
                comando.Parameters.Add("@nota", SqlDbType.TinyInt).Value = (byte)respuesta.Nota;
                comando.Parameters.Add("@respondidaEl", SqlDbType.DateTime).Value = respuesta.RespondidaEl;
                comando.Parameters.Add("@modificadaEl", SqlDbType.DateTime).Value = respuesta.ModificadaEl;
                comando.Parameters.Add("@cambios", SqlDbType.Int).Value = respuesta.CambiosNota;
                comando.Parameters.Add("@dudosa", SqlDbType.Bit).Value = respuesta.Dudosa;
                _ = comando.ExecuteNonQuery();
            }
        }

        public bool GuardarComentario(int envioId, string comentario, DateTime ahora)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_GUARDAR_COMENTARIO))
            {
                comando.Parameters.Add("@envioId", SqlDbType.Int).Value = envioId;
                comando.Parameters.Add("@comentario", SqlDbType.NVarChar, ReglaRespuestaEncuesta.LONGITUD_COMENTARIO).Value = Nulo(comentario);
                comando.Parameters.Add("@ahora", SqlDbType.DateTime).Value = ahora;
                return comando.ExecuteNonQuery() > 0;
            }
        }

        public void DarDeBaja(string empresa, string cliente, string motivo, string usuario)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, RepositorioPreferenciasCorreoSql.SQL_DAR_DE_BAJA))
            {
                comando.Parameters.AddWithValue("@empresa", empresa);
                comando.Parameters.AddWithValue("@cliente", cliente?.Trim() ?? (object)DBNull.Value);
                comando.Parameters.AddWithValue("@tipo", ParametrosEnvioEncuestas.TIPO_BAJA);
                comando.Parameters.AddWithValue("@motivo", Recortar(motivo, 200) ?? (object)DBNull.Value);
                comando.Parameters.AddWithValue("@usuario", Recortar(usuario, 50) ?? (object)DBNull.Value);
                _ = comando.ExecuteNonQuery();
            }
        }

        public List<FilaResultadoEncuesta> LeerResultados(string empresa, DateTime desde, DateTime hasta)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_RESULTADOS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerResultados(r);
                }
            }
        }

        internal static List<FilaResultadoEncuesta> LeerResultados(IDataReader r)
        {
            var filas = new List<FilaResultadoEncuesta>();
            while (r.Read())
            {
                int? nota = Entero(r, "Nota");
                filas.Add(new FilaResultadoEncuesta
                {
                    EnvioId = Convert.ToInt32(r["EnvioId"], CultureInfo.InvariantCulture),
                    Cliente = Cadena(r, "Cliente"),
                    Contacto = Cadena(r, "Contacto"),
                    Tema = Cadena(r, "Tema"),
                    Origen = Cadena(r, "Origen"),
                    Pedido = Entero(r, "Pedido"),
                    Vendedor = Cadena(r, "Vendedor"),
                    NombreVendedor = Cadena(r, "NombreVendedor"),
                    Canal = Cadena(r, "Canal"),
                    EnviadaEl = Convert.ToDateTime(r["EnviadaEl"], CultureInfo.InvariantCulture),
                    Error = Cadena(r, "Error"),
                    Nota = nota.HasValue && nota.Value >= 1 && nota.Value <= 4 ? (NotaEncuesta?)nota.Value : null,
                    Comentario = Cadena(r, "Comentario"),
                    RespondidaEl = r["RespondidaEl"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["RespondidaEl"], CultureInfo.InvariantCulture),
                    Dudosa = r["Dudosa"] != DBNull.Value && Convert.ToBoolean(r["Dudosa"], CultureInfo.InvariantCulture)
                });
            }
            return filas;
        }

        private static string Cadena(IDataRecord r, string columna)
        {
            object v = r[columna];
            return v == null || v == DBNull.Value ? null : Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim();
        }

        private static int? Entero(IDataRecord r, string columna)
        {
            object v = r[columna];
            return v == null || v == DBNull.Value ? (int?)null : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        }

        private static object Nulo(string valor) => string.IsNullOrWhiteSpace(valor) ? (object)DBNull.Value : valor;

        private static string Recortar(string valor, int largo)
        {
            string limpio = valor?.Trim();
            return limpio == null || limpio.Length <= largo ? limpio : limpio.Substring(0, largo);
        }
    }
}
