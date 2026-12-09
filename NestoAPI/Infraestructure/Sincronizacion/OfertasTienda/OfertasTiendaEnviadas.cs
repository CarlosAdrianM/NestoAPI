using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.OfertasTienda
{
    /// <summary>Lo último enviado de una oferta (<c>dbo.OfertasTiendaEnviadas</c>).</summary>
    public class OfertaTiendaEnviada
    {
        public string Empresa { get; set; }
        public string Tipo { get; set; }
        public int Id { get; set; }
        /// <summary>«activa» o «retirada».</summary>
        public string Estado { get; set; }
        public string Huella { get; set; }
        public DateTime FechaEnvio { get; set; }
    }

    /// <summary>Un mensaje que manda el repaso nocturno y por qué.</summary>
    public class MensajeRepasoOfertaTienda
    {
        public const string MOTIVO_NUEVA = "Sin envío anterior";
        public const string MOTIVO_CAMBIO = "Distinta de lo último enviado";
        public const string MOTIVO_YA_NO_ACTIVA = "Constaba activa y ya no sale (borrada o sin audiencia fuera de la API)";

        public OfertaSyncMessage Mensaje { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>
    /// Sincronización sin repetidos de las ofertas (Carlos 09/12/26): la huella del mensaje «Ofertas» y LA REGLA (pura) del repaso nocturno.
    /// </summary>
    public static class ReglaRepasoOfertasTienda
    {
        /// <summary>Fuera de la huella: el envoltorio (Tabla, Source), quién (Usuario) y FechaModificacion (en una borrada vale «ahora»).</summary>
        public static readonly IReadOnlyList<string> CAMPOS_FUERA_HUELLA = new[]
        {
            nameof(OfertaSyncMessage.Tabla), nameof(OfertaSyncMessage.Source), nameof(OfertaSyncMessage.Usuario), nameof(OfertaSyncMessage.FechaModificacion)
        };

        /// <summary>La huella del mensaje: todo lo demás, con <c>Productos</c> ordenados (ordinal).</summary>
        public static string Huella(OfertaSyncMessage mensaje)
            => HuellaMensajeSync.Calcular(mensaje, CAMPOS_FUERA_HUELLA,
                o => HuellaMensajeSync.OrdenarArreglo(o, nameof(OfertaSyncMessage.Productos), e => HuellaMensajeSync.Texto(e)));

        public static string Clave(string empresa, string tipo, int id)
            => (empresa?.Trim() ?? string.Empty) + "|" + (tipo?.Trim().ToUpperInvariant() ?? string.Empty) + "|" + id.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Qué manda el repaso: de lo que se mandaría hoy en un reenvío completo (<paramref name="previstos"/>), SOLO lo que difiere de lo
        /// último enviado (o no se ha enviado nunca); y «retirada» para toda oferta que consta ACTIVA en lo enviado y ya no sale en lo
        /// previsto (borrada o con audiencia 0 fuera de la API: el reenvío completo no sabe retirarlas).
        /// </summary>
        /// <param name="fila">La fila de la oferta por su Id (null si está borrada), para el mensaje de retirada.</param>
        public static List<MensajeRepasoOfertaTienda> QueMandar(IEnumerable<OfertaSyncMessage> previstos, IEnumerable<OfertaTiendaEnviada> enviadas,
            Func<int, FilaOfertaTienda> fila, string empresa, string usuario, DateTime ahora)
        {
            Dictionary<string, OfertaTiendaEnviada> porClave = new Dictionary<string, OfertaTiendaEnviada>(StringComparer.Ordinal);
            foreach (OfertaTiendaEnviada e in enviadas ?? Enumerable.Empty<OfertaTiendaEnviada>())
            {
                if (e != null)
                {
                    porClave[Clave(e.Empresa, e.Tipo, e.Id)] = e;
                }
            }

            List<MensajeRepasoOfertaTienda> mandar = new List<MensajeRepasoOfertaTienda>();
            HashSet<string> previstas = new HashSet<string>(StringComparer.Ordinal);
            foreach (OfertaSyncMessage m in (previstos ?? Enumerable.Empty<OfertaSyncMessage>()).Where(m => m != null))
            {
                string clave = Clave(m.Empresa, m.Tipo, m.Id);
                _ = previstas.Add(clave);
                if (!porClave.TryGetValue(clave, out OfertaTiendaEnviada enviada))
                {
                    mandar.Add(new MensajeRepasoOfertaTienda { Mensaje = m, Motivo = MensajeRepasoOfertaTienda.MOTIVO_NUEVA });
                }
                else if (!HuellaMensajeSync.Iguales(enviada.Huella, Huella(m)))
                {
                    mandar.Add(new MensajeRepasoOfertaTienda { Mensaje = m, Motivo = MensajeRepasoOfertaTienda.MOTIVO_CAMBIO });
                }
            }

            foreach (OfertaTiendaEnviada e in porClave.Values
                .Where(e => string.Equals(e.Estado?.Trim(), OfertaSyncMessage.ESTADO_ACTIVA, StringComparison.OrdinalIgnoreCase))
                .Where(e => string.Equals(e.Empresa?.Trim(), empresa?.Trim(), StringComparison.Ordinal))
                .OrderBy(e => e.Id))
            {
                if (previstas.Contains(Clave(e.Empresa, e.Tipo, e.Id)))
                {
                    continue;
                }
                FilaOfertaTienda f = fila?.Invoke(e.Id);
                OfertaSyncMessage retirada = ReglaOfertaTienda.Mensaje(e.Empresa, e.Id, f, AccionOfertaTienda.Retirada, null, usuario, ahora);
                mandar.Add(new MensajeRepasoOfertaTienda { Mensaje = retirada, Motivo = MensajeRepasoOfertaTienda.MOTIVO_YA_NO_ACTIVA });
            }
            return mandar;
        }
    }

    /// <summary>
    /// La tabla <c>dbo.OfertasTiendaEnviadas</c> (fuera del EDMX, <c>Scripts/Sync_ProductosPublicados.sql</c>). Sin la tabla no se apunta
    /// nada y el repaso no hace nada.
    /// </summary>
    public interface IRepositorioOfertasTiendaEnviadas
    {
        bool HayTabla();
        Task<List<OfertaTiendaEnviada>> LeerTodas(string empresa);
        /// <summary>Apunta lo enviado (solo tras publicar bien).</summary>
        Task Guardar(OfertaSyncMessage mensaje, string huella, DateTime ahora);
    }

    public class RepositorioOfertasTiendaEnviadasSql : IRepositorioOfertasTiendaEnviadas
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (ofertas en la tienda)";
        internal const string SQL_TABLA = "SELECT CASE WHEN OBJECT_ID('dbo.OfertasTiendaEnviadas', 'U') IS NOT NULL THEN 1 ELSE 0 END";
        internal const string SQL_LEER = @"SELECT RTRIM(Empresa) AS Empresa, RTRIM(Tipo) AS Tipo, Id, RTRIM(Estado) AS Estado, Huella, FechaEnvio
FROM dbo.OfertasTiendaEnviadas WHERE Empresa = @empresa";
        internal const string SQL_GUARDAR = @"SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.OfertasTiendaEnviadas WITH (UPDLOCK, HOLDLOCK) SET Estado = @estado, Huella = @huella, FechaEnvio = @ahora
WHERE Empresa = @empresa AND Tipo = @tipo AND Id = @id;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.OfertasTiendaEnviadas (Empresa, Tipo, Id, Estado, Huella, FechaEnvio) VALUES (@empresa, @tipo, @id, @estado, @huella, @ahora);
COMMIT;";

        private readonly string cadenaConexion;

        public RepositorioOfertasTiendaEnviadasSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static RepositorioOfertasTiendaEnviadasSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioOfertasTiendaEnviadasSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public bool HayTabla()
        {
            try
            {
                using (SqlConnection conexion = new SqlConnection(cadenaConexion))
                using (SqlCommand comando = new SqlCommand(SQL_TABLA, conexion) { CommandTimeout = 30 })
                {
                    conexion.Open();
                    return Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
                }
            }
            catch
            {
                return false;
            }
        }

        public async Task<List<OfertaTiendaEnviada>> LeerTodas(string empresa)
        {
            List<OfertaTiendaEnviada> lista = new List<OfertaTiendaEnviada>();
            using (SqlConnection conexion = new SqlConnection(cadenaConexion))
            using (SqlCommand comando = new SqlCommand(SQL_LEER, conexion) { CommandTimeout = 30 })
            {
                await conexion.OpenAsync().ConfigureAwait(false);
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                using (SqlDataReader r = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await r.ReadAsync().ConfigureAwait(false))
                    {
                        lista.Add(new OfertaTiendaEnviada
                        {
                            Empresa = Convert.ToString(r["Empresa"], CultureInfo.InvariantCulture),
                            Tipo = Convert.ToString(r["Tipo"], CultureInfo.InvariantCulture),
                            Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
                            Estado = Convert.ToString(r["Estado"], CultureInfo.InvariantCulture),
                            Huella = r["Huella"] == DBNull.Value ? null : Convert.ToString(r["Huella"], CultureInfo.InvariantCulture).Trim(),
                            FechaEnvio = Convert.ToDateTime(r["FechaEnvio"], CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return lista;
        }

        public async Task Guardar(OfertaSyncMessage mensaje, string huella, DateTime ahora)
        {
            using (SqlConnection conexion = new SqlConnection(cadenaConexion))
            using (SqlCommand comando = new SqlCommand(SQL_GUARDAR, conexion) { CommandTimeout = 30 })
            {
                await conexion.OpenAsync().ConfigureAwait(false);
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = mensaje.Empresa?.Trim() ?? string.Empty;
                comando.Parameters.Add("@tipo", SqlDbType.VarChar, 5).Value = mensaje.Tipo?.Trim() ?? string.Empty;
                comando.Parameters.Add("@id", SqlDbType.Int).Value = mensaje.Id;
                comando.Parameters.Add("@estado", SqlDbType.VarChar, 10).Value = mensaje.Estado?.Trim() ?? string.Empty;
                comando.Parameters.Add("@huella", SqlDbType.Char, HuellaMensajeSync.LONGITUD).Value = huella;
                comando.Parameters.Add("@ahora", SqlDbType.DateTime).Value = ahora;
                _ = await comando.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// El ÚNICO punto por el que sale un mensaje «Ofertas»: publica y, si fue bien, apunta su huella en <c>dbo.OfertasTiendaEnviadas</c>
    /// (sin la tabla, solo publica). Lo usan la publicación tras guardar, el reenvío completo y el repaso nocturno.
    /// </summary>
    public class EnviadorOfertasTienda
    {
        private readonly Func<OfertaSyncMessage, Task> publicar;
        private readonly IRepositorioOfertasTiendaEnviadas repositorio;
        private readonly Func<DateTime> reloj;
        private readonly Action<Exception> log;
        private bool? hayTabla;

        public EnviadorOfertasTienda(Func<OfertaSyncMessage, Task> publicar, IRepositorioOfertasTiendaEnviadas repositorio,
            Func<DateTime> reloj = null, Action<Exception> log = null)
        {
            this.publicar = publicar ?? throw new ArgumentNullException(nameof(publicar));
            this.repositorio = repositorio;
            this.reloj = reloj ?? (() => DateTime.Now);
            this.log = log ?? (ex => ElmahHelper.Log(ex, "Sistema (ofertas en la tienda)"));
        }

        public static EnviadorOfertasTienda Produccion()
        {
            IRepositorioOfertasTiendaEnviadas repositorio = null;
            try
            {
                repositorio = RepositorioOfertasTiendaEnviadasSql.DesdeConfiguracion();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Ofertas en la tienda] Sin repositorio de lo enviado: {ex.Message}", ex));
            }
            return new EnviadorOfertasTienda(PublicadorOfertasTienda.Produccion().Publicar, repositorio);
        }

        public bool HayTabla()
        {
            if (!hayTabla.HasValue)
            {
                hayTabla = repositorio != null && repositorio.HayTabla();
            }
            return hayTabla.Value;
        }

        public Task<List<OfertaTiendaEnviada>> LeerEnviadas(string empresa)
            => HayTabla() ? repositorio.LeerTodas(empresa) : Task.FromResult(new List<OfertaTiendaEnviada>());

        /// <summary>Publica (lanza si Pub/Sub falla: no se apunta nada) y apunta la huella (si eso falla, ELMAH y sigue).</summary>
        public async Task Enviar(OfertaSyncMessage mensaje)
        {
            await publicar(mensaje).ConfigureAwait(false);
            if (mensaje == null || !HayTabla())
            {
                return;
            }
            try
            {
                await repositorio.Guardar(mensaje, ReglaRepasoOfertasTienda.Huella(mensaje), reloj()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log(new Exception($"[Ofertas en la tienda] Publicada la oferta {mensaje.Id}, pero no se ha podido apuntar lo enviado: {ex.Message}", ex));
            }
        }
    }
}
