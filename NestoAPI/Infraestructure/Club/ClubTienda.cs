using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>
    /// NestoAPI#918: lo que devuelve GET api/Clientes/GetClientePorEmailNif (el login de la tienda: nestologin y la app TNV). Es el
    /// <see cref="ClienteDTO"/> de siempre, campo a campo, más el nivel del club. ADITIVO y SIEMPRE presente en el JSON (null explícito,
    /// nunca omitido). En camelCase como el resto del DTO.
    /// <para>Contrato (Carlos 09/12/26, la tienda QUITA el grupo con "" y no toca nada con null): null = NO SE SABE (club apagado, antes de
    /// Club.FechaVigor, sin tablas, la consulta falla o tarda más de 1,5 s, o no hay cliente); "" = el club está en vigor, la consulta ha ido
    /// bien y la ficha no tiene nivel; "Oro" / "Platino".</para>
    /// </summary>
    public class ClienteLoginDTO : ClienteDTO
    {
        /// <summary>null (no se sabe) | "" (sin nivel, sabido) | "Oro" | "Platino".</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Include)]
        public string nivelClub { get; set; }
        /// <summary>Miembro con los beneficios suspendidos por un impagado sin liquidar (no pierde el nivel). False si no es miembro.</summary>
        public bool clubSuspendido { get; set; }

        /// <summary>Copia el DTO de siempre propiedad a propiedad (un campo nuevo de ClienteDTO viaja solo). null → null.</summary>
        public static ClienteLoginDTO Desde(ClienteDTO origen)
        {
            if (origen == null)
            {
                return null;
            }
            var destino = new ClienteLoginDTO();
            foreach (System.Reflection.PropertyInfo p in typeof(ClienteDTO).GetProperties())
            {
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                {
                    p.SetValue(destino, p.GetValue(origen));
                }
            }
            return destino;
        }
    }

    /// <summary>NestoAPI#918: el nivel del club tal como viaja a la tienda. Pura.</summary>
    public static class ReglaNivelClubTienda
    {
        public const string ORO = "Oro";
        public const string PLATINO = "Platino";

        /// <summary>"" si no es miembro (o null), "Oro" o "Platino".</summary>
        public static string Texto(NivelClub nivel) =>
            nivel == NivelClub.Platino ? PLATINO : nivel == NivelClub.Oro ? ORO : string.Empty;

        /// <summary>
        /// Pone nivelClub y clubSuspendido a partir del nivel vigente: null y false si no se sabe (nivel null o no <see cref="NivelVigenteClub.Sabido"/>);
        /// "" y false si se sabe que no tiene nivel; "Oro"/"Platino" con su suspensión.
        /// </summary>
        public static void Aplicar(ClienteLoginDTO dto, NivelVigenteClub nivel)
        {
            if (dto == null)
            {
                return;
            }
            if (nivel == null || !nivel.Sabido)
            {
                dto.nivelClub = null;
                dto.clubSuspendido = false;
                return;
            }
            string texto = Texto(nivel.Nivel);
            dto.nivelClub = texto;
            dto.clubSuspendido = texto.Length > 0 && nivel.Suspendido;
        }
    }

    /// <summary>
    /// NestoAPI#918: el nivel vigente para el login de la tienda, que no puede fallar ni esperar. <see cref="IServicioClub.NivelVigente"/>
    /// ya no lanza y tiene caché (5 min el club, 10 min el impagado), pero la primera consulta tras caducar va a la BD: si tarda más de
    /// <see cref="TIEMPO_MAXIMO"/>, el login sigue sin nivel y la consulta termina por su cuenta (deja la caché llena para el siguiente).
    /// </summary>
    public static class NivelClubLogin
    {
        public static readonly TimeSpan TIEMPO_MAXIMO = TimeSpan.FromMilliseconds(1500);

        /// <summary>null si no hay cliente, si falla o si no contesta a tiempo.</summary>
        public static async Task<NivelVigenteClub> Leer(IServicioClub servicio, string empresa, string cliente, TimeSpan? tiempoMaximo = null)
        {
            if (servicio == null || string.IsNullOrWhiteSpace(cliente))
            {
                return null;
            }
            try
            {
                Task<NivelVigenteClub> tarea = Task.Run(() => servicio.NivelVigente(empresa, cliente.Trim()));
                Task primera = await Task.WhenAny(tarea, Task.Delay(tiempoMaximo ?? TIEMPO_MAXIMO)).ConfigureAwait(false);
                if (primera != tarea)
                {
                    _ = tarea.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    return null;
                }
                return await tarea.ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>NestoAPI#918: una ficha de una clienta del club para la carga inicial de la tienda (una fila por ficha y NIF).</summary>
    public class MiembroTiendaClubDTO
    {
        /// <summary>La ficha (número de cliente). Puede ser una equivalente de la titular.</summary>
        public string Cliente { get; set; }
        /// <summary>El número con que la clienta está en el club.</summary>
        public string Titular { get; set; }
        /// <summary>El NIF de la ficha normalizado como en el login (ServicioGestorClientes.NormalizarNif).</summary>
        public string Nif { get; set; }
        /// <summary>"Oro" o "Platino".</summary>
        public string NivelClub { get; set; }
        /// <summary>Según la foto de la noche (el login lo da al momento).</summary>
        public bool Suspendido { get; set; }
    }

    public class CargaInicialTiendaClubDTO
    {
        public string Empresa { get; set; }
        /// <summary>False con el club apagado o antes de la entrada en vigor: la tienda no debe aplicar nada todavía (el login da null).</summary>
        public bool Vigente { get; set; }
        public string MotivoNoVigente { get; set; }
        public DateTime VigenteDesde { get; set; }
        public DateTime? FotoFecha { get; set; }
        public int Miembros { get; set; }
        public int Fichas { get; set; }
        /// <summary>Fichas sin NIF (o anuladas): no salen en Filas porque la tienda no podría casarlas.</summary>
        public List<string> FichasSinNif { get; set; } = new List<string>();
        public List<MiembroTiendaClubDTO> Filas { get; set; } = new List<MiembroTiendaClubDTO>();
        public string Aviso { get; set; }
    }

    /// <summary>NestoAPI#918: la carga inicial de la tienda a partir del listado de miembros y de los NIF de sus fichas. Pura.</summary>
    public static class ReglaCargaInicialTiendaClub
    {
        public static CargaInicialTiendaClubDTO Construir(ListadoMiembrosClubDTO listado, IReadOnlyDictionary<string, List<string>> nifsPorFicha,
            DateTime vigenteDesde)
        {
            var resultado = new CargaInicialTiendaClubDTO
            {
                Empresa = listado?.Empresa,
                Vigente = listado?.Vigente ?? false,
                MotivoNoVigente = listado?.MotivoNoVigente,
                VigenteDesde = vigenteDesde,
                FotoFecha = listado?.FotoFecha,
                Aviso = listado?.Aviso
            };
            var vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sinNif = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MiembroClubDTO m in listado?.Miembros ?? new List<MiembroClubDTO>())
            {
                string titular = m.Cliente?.Trim();
                string nivel = ReglaNivelClubTienda.Texto(Enum.TryParse(m.Nivel, out NivelClub n) ? n : NivelClub.Ninguno);
                if (string.IsNullOrEmpty(titular) || nivel.Length == 0)
                {
                    continue;
                }
                resultado.Miembros++;
                IEnumerable<string> fichas = new[] { titular }.Concat(m.Fichas ?? new List<string>())
                    .Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string ficha in fichas)
                {
                    resultado.Fichas++;
                    List<string> nifs = (nifsPorFicha != null && nifsPorFicha.TryGetValue(ficha, out List<string> leidos) ? leidos : new List<string>())
                        .Select(ServicioGestorClientes.NormalizarNif)
                        .Where(x => !string.IsNullOrEmpty(x))
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(x => x, StringComparer.Ordinal)
                        .ToList();
                    if (nifs.Count == 0)
                    {
                        sinNif.Add(ficha);
                        continue;
                    }
                    foreach (string nif in nifs)
                    {
                        if (vistas.Add(ficha + "|" + nif))
                        {
                            resultado.Filas.Add(new MiembroTiendaClubDTO { Cliente = ficha, Titular = titular, Nif = nif, NivelClub = nivel, Suspendido = m.Suspendido });
                        }
                    }
                }
            }
            resultado.FichasSinNif = sinNif.OrderBy(x => x, StringComparer.Ordinal).ToList();
            return resultado;
        }
    }

    /// <summary>NestoAPI#918: los NIF de las fichas vivas (Estado &gt;= 0, cualquier contacto) de unos clientes.</summary>
    public interface ILectorNifsClub
    {
        Dictionary<string, List<string>> LeerNifs(string empresa, IReadOnlyCollection<string> fichas);
    }

    public class LectorNifsClubSql : ILectorNifsClub
    {
        public const int TROZO = 500;

        internal const string SQL_NIFS_PREFIJO = @"SELECT RTRIM([Nº Cliente]) AS Cliente, CIF_NIF
FROM dbo.Clientes WITH (NOLOCK)
WHERE Empresa = @empresa AND Estado >= 0 AND CIF_NIF IS NOT NULL AND [Nº Cliente] IN (";

        private readonly string cadenaConexion;

        public LectorNifsClubSql(string cadenaConexion)
        {
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static LectorNifsClubSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorNifsClubSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = RepositorioClubSql.NOMBRE_APLICACION }.ConnectionString);
        }

        /// <summary>El SQL de un trozo: un parámetro por ficha (@c0, @c1…).</summary>
        internal static string Sql(int fichas) =>
            SQL_NIFS_PREFIJO + string.Join(", ", Enumerable.Range(0, fichas).Select(i => "@c" + i)) + ")";

        public Dictionary<string, List<string>> LeerNifs(string empresa, IReadOnlyCollection<string> fichas)
        {
            var resultado = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> lista = (fichas ?? new List<string>()).Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (lista.Count == 0)
            {
                return resultado;
            }
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                for (int inicio = 0; inicio < lista.Count; inicio += TROZO)
                {
                    List<string> trozo = lista.Skip(inicio).Take(TROZO).ToList();
                    using (var comando = new SqlCommand(Sql(trozo.Count), conexion) { CommandTimeout = 60 })
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        for (int i = 0; i < trozo.Count; i++)
                        {
                            comando.Parameters.Add("@c" + i, SqlDbType.Char, 10).Value = trozo[i];
                        }
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                string cliente = r["Cliente"] as string;
                                string nif = r["CIF_NIF"] as string;
                                if (string.IsNullOrWhiteSpace(cliente))
                                {
                                    continue;
                                }
                                if (!resultado.TryGetValue(cliente.Trim(), out List<string> nifs))
                                {
                                    resultado[cliente.Trim()] = nifs = new List<string>();
                                }
                                nifs.Add(nif);
                            }
                        }
                    }
                }
            }
            return resultado;
        }
    }
}
