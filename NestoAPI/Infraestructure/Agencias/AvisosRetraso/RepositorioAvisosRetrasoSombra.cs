using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>La tabla de la sombra (fuera del EDMX, Scripts/EnviosAgenciaAvisosRetrasoSombra.sql). Lo ÚNICO que escriben los avisos de retraso.</summary>
    public interface IRepositorioAvisosRetrasoSombra
    {
        bool TablaDisponible();
        /// <summary>De los envíos dados, los que ya tienen su aviso apuntado (una sola vez por envío). Una consulta.</summary>
        Task<HashSet<int>> YaAvisadosAsync(IEnumerable<int> envios);
        /// <summary>Apunta los avisos que aún no estén (por envío); devuelve cuántos son nuevos.</summary>
        Task<int> ApuntarAsync(IEnumerable<AvisoRetrasoSombraDTO> avisos);
        /// <summary>Los apuntados con Fecha entre las dos (incluidas).</summary>
        Task<List<AvisoRetrasoSombraDTO>> ListarAsync(DateTime desde, DateTime hasta);
    }

    public class RepositorioAvisosRetrasoSombra : IRepositorioAvisosRetrasoSombra
    {
        public const string TABLA = "EnviosAgenciaAvisosRetrasoSombra";
        private const int TOPE_LISTA = 2000;
        private const string COLUMNAS = "Envio, Fecha, Empresa, Pedido, Cliente, Contacto, Nombre, Agencia, NombreAgencia, FechaSalida, DiasLaborables, " +
            "Umbral, Para, ResponderA, Vendedor, TiendaOnline, DetalleEstado, Enlace, Asunto, Html, FechaCalculo, Usuario";

        private readonly NVEntities db;

        public RepositorioAvisosRetrasoSombra(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool TablaDisponible() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public async Task<HashSet<int>> YaAvisadosAsync(IEnumerable<int> envios)
        {
            List<int> numeros = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0 || !TablaDisponible())
            {
                return new HashSet<int>();
            }
            // Pocos números (los retrasados de 3 semanas): IN con enteros, sin parámetros que pasen del límite.
            List<int> ya = await db.Database.SqlQuery<int>(
                $"SELECT Envio FROM dbo.{TABLA} WITH (NOLOCK) WHERE Envio IN ({string.Join(",", numeros)})").ToListAsync().ConfigureAwait(false);
            return new HashSet<int>(ya);
        }

        public async Task<int> ApuntarAsync(IEnumerable<AvisoRetrasoSombraDTO> avisos)
        {
            int nuevos = 0;
            foreach (AvisoRetrasoSombraDTO a in avisos ?? Enumerable.Empty<AvisoRetrasoSombraDTO>())
            {
                // Una fila por envío: la clave lo garantiza y el NOT EXISTS evita el error si dos pasadas coinciden.
                nuevos += await db.Database.ExecuteSqlCommandAsync(
                    $"INSERT INTO dbo.{TABLA} ({COLUMNAS}) SELECT @Envio, @Fecha, @Empresa, @Pedido, @Cliente, @Contacto, @Nombre, @Agencia, " +
                    "@NombreAgencia, @FechaSalida, @DiasLaborables, @Umbral, @Para, @ResponderA, @Vendedor, @TiendaOnline, @DetalleEstado, @Enlace, " +
                    $"@Asunto, @Html, @FechaCalculo, @Usuario WHERE NOT EXISTS (SELECT 1 FROM dbo.{TABLA} WHERE Envio = @Envio)",
                    P("@Envio", a.Envio), P("@Fecha", a.Fecha.Date), P("@Empresa", Corta(a.Empresa, 3)), P("@Pedido", a.Pedido),
                    P("@Cliente", Corta(a.Cliente, 10)), P("@Contacto", Corta(a.Contacto, 3)), P("@Nombre", Corta(a.Nombre, 100)),
                    P("@Agencia", a.Agencia), P("@NombreAgencia", Corta(a.NombreAgencia, 50)), P("@FechaSalida", a.FechaSalida),
                    P("@DiasLaborables", a.DiasLaborables), P("@Umbral", a.Umbral), P("@Para", Corta(a.Para, 255)),
                    P("@ResponderA", Corta(a.ResponderA, 255)), P("@Vendedor", Corta(a.Vendedor, 10)), P("@TiendaOnline", a.TiendaOnline),
                    P("@DetalleEstado", Corta(a.DetalleEstado, 255)), P("@Enlace", Corta(a.Enlace, 500)), P("@Asunto", Corta(a.Asunto, 200)),
                    P("@Html", a.Html), P("@FechaCalculo", a.FechaCalculo), P("@Usuario", Corta(a.Usuario, 50))).ConfigureAwait(false);
            }
            return nuevos;
        }

        public async Task<List<AvisoRetrasoSombraDTO>> ListarAsync(DateTime desde, DateTime hasta)
        {
            if (!TablaDisponible())
            {
                return new List<AvisoRetrasoSombraDTO>();
            }
            return await db.Database.SqlQuery<AvisoRetrasoSombraDTO>(
                $"SELECT TOP {TOPE_LISTA} {COLUMNAS} FROM dbo.{TABLA} WITH (NOLOCK) WHERE Fecha >= @p0 AND Fecha <= @p1 ORDER BY Fecha DESC, Agencia, Envio",
                desde.Date, hasta.Date).ToListAsync().ConfigureAwait(false);
        }

        private static SqlParameter P(string nombre, object valor) => new SqlParameter(nombre, valor ?? DBNull.Value);

        private static string Corta(string texto, int largo)
        {
            string t = texto?.Trim();
            return t == null || t.Length <= largo ? t : t.Substring(0, largo);
        }
    }
}
