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
    /// NestoAPI#936: a quién se puede invitar a una sugerencia privada. Quién la ve, la comenta, recibe sus avisos o cambia
    /// la lista NO está aquí: es <see cref="PrivacidadNovedades"/>, la única regla. Pura, para testear sin BD.
    /// </summary>
    public static class ReglasInvitadosNovedades
    {
        public const int MAXIMO_INVITADOS = 20;

        public const string ERROR_SIN_TABLA =
            "Todavía no se puede invitar a otros usuarios a una sugerencia privada. Envíela sin invitados o inténtelo de nuevo más tarde.";
        public const string ERROR_SOLO_PRIVADAS =
            "Solo se puede invitar a otros usuarios a las sugerencias privadas: las públicas ya las ven todos.";
        public const string ERROR_NO_LEIDOS =
            "No se ha podido leer quién está invitado y no se ha cambiado nada. Inténtelo de nuevo en unos minutos.";
        public const string ERROR_SIN_PERMISO =
            "Solo quien creó la sugerencia privada y Dirección o Informática pueden cambiar los invitados.";
        public const string ERROR_FALTA_LISTA =
            "Indique la lista completa de invitados (vacía para que no haya ninguno).";

        /// <summary>
        /// Las claves (o nombres) pedidas, como invitados: se buscan entre los <paramref name="mencionables"/> y los que ya
        /// lo estaban (<paramref name="actuales"/>, que pueden haber dejado de ser mencionables). Sin repetir y sin
        /// el autor, que ya la ve. Si alguno no existe, no se invita a nadie y <paramref name="error"/> dice quién es.
        /// </summary>
        public static List<MencionableDTO> Resolver(IEnumerable<string> pedidos, IEnumerable<MencionableDTO> mencionables,
            IEnumerable<MencionableDTO> actuales, IEnumerable<string> autor, out string error)
        {
            error = null;
            List<MencionableDTO> candidatos = (actuales ?? Enumerable.Empty<MencionableDTO>())
                .Concat(mencionables ?? Enumerable.Empty<MencionableDTO>())
                .Where(m => !string.IsNullOrWhiteSpace(m?.Clave))
                .GroupBy(m => m.Clave.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            List<string> delAutor = (autor ?? Enumerable.Empty<string>()).ToList();
            var resultado = new List<MencionableDTO>();
            foreach (string pedido in (pedidos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()))
            {
                MencionableDTO invitado = candidatos.FirstOrDefault(c => string.Equals(c.Clave.Trim(), pedido, StringComparison.OrdinalIgnoreCase));
                if (invitado == null)
                {
                    List<MencionableDTO> porNombre = candidatos.Where(c => string.Equals(c.Nombre?.Trim(), pedido, StringComparison.OrdinalIgnoreCase)).ToList();
                    invitado = porNombre.Count == 1 ? porNombre[0] : null;
                }
                if (invitado == null)
                {
                    error = $"No se puede invitar a «{pedido}»: no está entre los usuarios de Novedades.";
                    return new List<MencionableDTO>();
                }
                if (!delAutor.Any(a => PrivacidadNovedades.EsLaMismaPersona(a, invitado.Clave))
                    && !resultado.Any(r => PrivacidadNovedades.EsLaMismaPersona(r.Clave, invitado.Clave)))
                {
                    resultado.Add(new MencionableDTO { Nombre = invitado.Nombre?.Trim(), Clave = invitado.Clave.Trim(), Aplicacion = invitado.Aplicacion?.Trim() });
                }
            }
            if (resultado.Count > MAXIMO_INVITADOS)
            {
                error = $"Como mucho se puede invitar a {MAXIMO_INVITADOS} usuarios.";
                return new List<MencionableDTO>();
            }
            return resultado;
        }

        /// <summary>Los de <paramref name="unos"/> que no están en <paramref name="otros"/> (altas y bajas).</summary>
        public static List<MencionableDTO> QueNoEstan(IEnumerable<MencionableDTO> unos, IEnumerable<MencionableDTO> otros)
        {
            List<MencionableDTO> lista = (otros ?? Enumerable.Empty<MencionableDTO>()).ToList();
            return (unos ?? Enumerable.Empty<MencionableDTO>())
                .Where(u => !lista.Any(o => string.Equals(o.Clave?.Trim(), u.Clave?.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    /// <summary>
    /// NestoAPI#936: la tabla dbo.NovedadesInvitados (Scripts/NovedadesInvitados.sql), fuera del EDMX como el resto de
    /// Novedades. Mientras no exista, no hay ningún invitado y todo sigue como siempre.
    /// </summary>
    public interface IRepositorioInvitadosNovedades
    {
        /// <summary>Si ya existe la tabla (si no, no se puede invitar).</summary>
        bool Disponible();

        /// <summary>Todos los invitados, en UNA consulta. null si la tabla aún no existe; lanza solo si falla la BD.</summary>
        List<InvitadoNovedadFila> Leer();

        /// <summary>Añade y quita, todo o nada. Los que ya estaban no se repiten.</summary>
        void Guardar(int novedadId, IReadOnlyList<MencionableDTO> altas, IReadOnlyList<MencionableDTO> bajas, string invitadoPor);
    }

    public class RepositorioInvitadosNovedadesSql : IRepositorioInvitadosNovedades
    {
        private const string EXISTE_TABLA = "OBJECT_ID('dbo.NovedadesInvitados', 'U') IS NOT NULL";

        internal const string SQL_DISPONIBLE = "SELECT CAST(CASE WHEN " + EXISTE_TABLA + " THEN 1 ELSE 0 END AS bit)";

        // Sin la tabla, una fila con NovedadId = 0 (no es de ninguna novedad): así se distingue de «no hay ningún invitado».
        internal const string SQL_LEER =
            "IF " + EXISTE_TABLA + " " +
            "SELECT NovedadId, Clave, Nombre, Aplicacion FROM dbo.NovedadesInvitados WITH (NOLOCK) " +
            "ELSE SELECT 0 AS NovedadId, CAST(NULL AS nvarchar(128)) AS Clave, CAST(NULL AS nvarchar(100)) AS Nombre, " +
            "CAST(NULL AS varchar(20)) AS Aplicacion";

        public bool Disponible()
        {
            using (NVEntities db = new NVEntities())
            {
                return db.Database.SqlQuery<bool>(SQL_DISPONIBLE).Single();
            }
        }

        public List<InvitadoNovedadFila> Leer()
        {
            using (NVEntities db = new NVEntities())
            {
                List<InvitadoNovedadFila> filas = db.Database.SqlQuery<InvitadoNovedadFila>(SQL_LEER).ToList();
                return filas.Any(f => f.NovedadId == 0) ? null : filas;
            }
        }

        public void Guardar(int novedadId, IReadOnlyList<MencionableDTO> altas, IReadOnlyList<MencionableDTO> bajas, string invitadoPor)
        {
            var parametros = new List<SqlParameter> { new SqlParameter("@id", SqlDbType.Int) { Value = novedadId } };
            string sql = SqlQuitar(bajas, parametros) + SqlAnadir(altas, invitadoPor, parametros);
            if (sql.Length == 0)
            {
                return;
            }
            using (NVEntities db = new NVEntities())
            {
                // ExecuteSqlCommand abre su propia transacción: las altas y las bajas van juntas
                _ = db.Database.ExecuteSqlCommand(sql, parametros.ToArray());
            }
        }

        /// <summary>
        /// El INSERT de los invitados de la novedad @id (variable o parámetro que pone quien llama), en una sola sentencia.
        /// Lo usa también ServicioNovedades.CrearSugerencia, dentro de su transacción. Vacío si no hay ninguno.
        /// </summary>
        internal static string SqlAnadir(IReadOnlyList<MencionableDTO> altas, string invitadoPor, List<SqlParameter> parametros)
        {
            if (altas == null || altas.Count == 0)
            {
                return string.Empty;
            }
            var filas = new List<string>();
            for (int i = 0; i < altas.Count; i++)
            {
                filas.Add($"(@invClave{i}, @invNombre{i}, @invAplicacion{i})");
                parametros.Add(new SqlParameter("@invClave" + i, SqlDbType.NVarChar, 128) { Value = altas[i].Clave });
                parametros.Add(new SqlParameter("@invNombre" + i, SqlDbType.NVarChar, 100) { Value = (object)altas[i].Nombre ?? DBNull.Value });
                parametros.Add(new SqlParameter("@invAplicacion" + i, SqlDbType.VarChar, 20) { Value = (object)altas[i].Aplicacion ?? DBNull.Value });
            }
            parametros.Add(new SqlParameter("@invitadoPor", SqlDbType.NVarChar, 128) { Value = (object)invitadoPor ?? DBNull.Value });
            return " INSERT INTO dbo.NovedadesInvitados (NovedadId, Clave, Nombre, Aplicacion, InvitadoPor)" +
                   " SELECT @id, v.Clave, v.Nombre, v.Aplicacion, @invitadoPor" +
                   " FROM (VALUES " + string.Join(", ", filas) + ") AS v (Clave, Nombre, Aplicacion)" +
                   " WHERE NOT EXISTS (SELECT 1 FROM dbo.NovedadesInvitados i WITH (UPDLOCK, HOLDLOCK) WHERE i.NovedadId = @id AND i.Clave = v.Clave);";
        }

        internal static string SqlQuitar(IReadOnlyList<MencionableDTO> bajas, List<SqlParameter> parametros)
        {
            if (bajas == null || bajas.Count == 0)
            {
                return string.Empty;
            }
            var nombres = new List<string>();
            for (int i = 0; i < bajas.Count; i++)
            {
                nombres.Add("@invBaja" + i);
                parametros.Add(new SqlParameter("@invBaja" + i, SqlDbType.NVarChar, 128) { Value = bajas[i].Clave });
            }
            return " DELETE FROM dbo.NovedadesInvitados WHERE NovedadId = @id AND Clave IN (" + string.Join(", ", nombres) + ");";
        }
    }
}
