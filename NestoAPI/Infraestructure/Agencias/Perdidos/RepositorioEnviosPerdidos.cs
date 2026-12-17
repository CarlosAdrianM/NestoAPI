using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>Envíos que pierde la agencia: dbo.EnviosAgenciaPerdidos (fuera del EDMX), por SQL. Sin la tabla, todo vacío.</summary>
    public interface IRepositorioEnviosPerdidos
    {
        bool TablaDisponible();
        Task<EnvioPerdidoDTO> LeerAsync(int envio);
        Task<List<EnvioPerdidoDTO>> ListarAsync(bool soloAbiertos);
        /// <summary>De los envíos dados, los que están dados por perdidos (y no anulados). Una consulta.</summary>
        Task<HashSet<int>> PerdidosDeAsync(IEnumerable<int> envios);
        /// <summary>La fila cuya nota de reposición es ese pedido (o null).</summary>
        Task<EnvioPerdidoDTO> LeerPorNotaAsync(string empresa, int nota);
        /// <summary>Las filas con recibos retenidos aún sin devolver.</summary>
        Task<List<EnvioPerdidoDTO>> ConEfectosRetenidosAsync();
        /// <summary>Las no anuladas con la fecha del ENVÍO perdido entre las dos (incluidas), de una agencia o de todas.</summary>
        Task<List<EnvioPerdidoDTO>> ListarEntreAsync(DateTime desde, DateTime hasta, int? agencia);
    }

    public class RepositorioEnviosPerdidos : IRepositorioEnviosPerdidos
    {
        internal const string COLUMNAS = "Envio, RTRIM(Empresa) AS Empresa, Pedido, RTRIM(Cliente) AS Cliente, RTRIM(Contacto) AS Contacto, Agencia, Solucion, Estado, " +
            "Coste, RTRIM(CuentaCoste) AS CuentaCoste, FechaEnvio, NotaReposicion, AsientoCoste, AsientoDeshecho, Rectificativa, " +
            "EfectosRetenidos AS EfectosRetenidosJson, EfectosLiberados, Lineas AS LineasJson, Aparecido, Motivo, UsuarioRegistro, FechaRegistro, " +
            "UsuarioAparecido, FechaAparecido";

        private readonly NVEntities db;

        public RepositorioEnviosPerdidos(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool TablaDisponible() => ColumnasOpcionales.ExisteTabla(db, ReglasEnvioPerdido.TABLA);

        public async Task<EnvioPerdidoDTO> LeerAsync(int envio)
        {
            if (!TablaDisponible())
            {
                return null;
            }
            List<FilaEnvioPerdido> filas = await db.Database.SqlQuery<FilaEnvioPerdido>(
                $"SELECT {COLUMNAS} FROM dbo.{ReglasEnvioPerdido.TABLA} WHERE Envio = @p0", envio).ToListAsync().ConfigureAwait(false);
            return filas.Select(Convertir).FirstOrDefault();
        }

        public async Task<List<EnvioPerdidoDTO>> ListarAsync(bool soloAbiertos)
        {
            if (!TablaDisponible())
            {
                return new List<EnvioPerdidoDTO>();
            }
            // Pocas filas (una por envío perdido). «Abiertos» = la reposición aún no entregada: eso lo decide el servicio con la nota;
            // aquí, las no anuladas de los dos últimos años. Sin él, el último año entero.
            string donde = soloAbiertos
                ? $"WHERE Estado <> '{EstadosEnvioPerdido.ANULADA}' AND FechaRegistro >= DATEADD(YEAR, -2, GETDATE())"
                : "WHERE FechaRegistro >= DATEADD(YEAR, -1, GETDATE())";
            List<FilaEnvioPerdido> filas = await db.Database.SqlQuery<FilaEnvioPerdido>(
                $"SELECT TOP 1000 {COLUMNAS} FROM dbo.{ReglasEnvioPerdido.TABLA} WITH (NOLOCK) {donde} ORDER BY FechaRegistro DESC")
                .ToListAsync().ConfigureAwait(false);
            return filas.Select(Convertir).ToList();
        }

        public async Task<HashSet<int>> PerdidosDeAsync(IEnumerable<int> envios)
        {
            List<int> numeros = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0 || !TablaDisponible())
            {
                return new HashSet<int>();
            }
            var resultado = new HashSet<int>();
            // Son enteros: van en el IN sin riesgo de inyección. En trozos de 1.000 por si el listado es grande.
            foreach (List<int> trozo in Trozos(numeros, 1000))
            {
                string lista = string.Join(",", trozo.Select(n => n.ToString(CultureInfo.InvariantCulture)));
                List<int> filas = await db.Database.SqlQuery<int>(
                    $"SELECT Envio FROM dbo.{ReglasEnvioPerdido.TABLA} WITH (NOLOCK) WHERE Estado <> '{EstadosEnvioPerdido.ANULADA}' AND Envio IN ({lista})")
                    .ToListAsync().ConfigureAwait(false);
                resultado.UnionWith(filas);
            }
            return resultado;
        }

        public async Task<EnvioPerdidoDTO> LeerPorNotaAsync(string empresa, int nota)
        {
            if (!TablaDisponible())
            {
                return null;
            }
            List<FilaEnvioPerdido> filas = await db.Database.SqlQuery<FilaEnvioPerdido>(
                $"SELECT TOP 1 {COLUMNAS} FROM dbo.{ReglasEnvioPerdido.TABLA} WITH (NOLOCK) WHERE NotaReposicion = @p0 AND Empresa = @p1",
                nota, empresa?.Trim() ?? string.Empty).ToListAsync().ConfigureAwait(false);
            return filas.Select(Convertir).FirstOrDefault();
        }

        public async Task<List<EnvioPerdidoDTO>> ConEfectosRetenidosAsync()
        {
            if (!TablaDisponible())
            {
                return new List<EnvioPerdidoDTO>();
            }
            List<FilaEnvioPerdido> filas = await db.Database.SqlQuery<FilaEnvioPerdido>(
                $"SELECT TOP 500 {COLUMNAS} FROM dbo.{ReglasEnvioPerdido.TABLA} WHERE EfectosRetenidos IS NOT NULL AND EfectosLiberados IS NULL")
                .ToListAsync().ConfigureAwait(false);
            return filas.Select(Convertir).ToList();
        }

        public async Task<List<EnvioPerdidoDTO>> ListarEntreAsync(DateTime desde, DateTime hasta, int? agencia)
        {
            if (!TablaDisponible())
            {
                return new List<EnvioPerdidoDTO>();
            }
            List<FilaEnvioPerdido> filas = await db.Database.SqlQuery<FilaEnvioPerdido>(
                $"SELECT {COLUMNAS} FROM dbo.{ReglasEnvioPerdido.TABLA} WITH (NOLOCK) WHERE Estado <> '{EstadosEnvioPerdido.ANULADA}' " +
                "AND FechaEnvio >= @p0 AND FechaEnvio < @p1 AND (@p2 = 0 OR Agencia = @p2) ORDER BY FechaEnvio",
                desde.Date, hasta.Date.AddDays(1), agencia ?? 0).ToListAsync().ConfigureAwait(false);
            return filas.Select(Convertir).ToList();
        }

        private static IEnumerable<List<int>> Trozos(List<int> lista, int tamano)
        {
            for (int i = 0; i < lista.Count; i += tamano)
            {
                yield return lista.Skip(i).Take(tamano).ToList();
            }
        }

        internal static EnvioPerdidoDTO Convertir(FilaEnvioPerdido f) => new EnvioPerdidoDTO
        {
            Envio = f.Envio,
            Empresa = f.Empresa,
            Pedido = f.Pedido,
            Cliente = f.Cliente,
            Contacto = f.Contacto,
            Agencia = f.Agencia,
            Solucion = f.Solucion?.Trim(),
            Estado = f.Estado?.Trim(),
            Coste = f.Coste,
            CuentaCoste = f.CuentaCoste,
            FechaEnvio = f.FechaEnvio,
            NotaReposicion = f.NotaReposicion,
            AsientoCoste = f.AsientoCoste,
            AsientoDeshecho = f.AsientoDeshecho,
            Rectificativa = f.Rectificativa?.Trim(),
            EfectosRetenidos = Json<List<EfectoRetenidoPerdido>>(f.EfectosRetenidosJson) ?? new List<EfectoRetenidoPerdido>(),
            EfectosLiberados = f.EfectosLiberados,
            Lineas = Json<List<LineaPerdida>>(f.LineasJson) ?? new List<LineaPerdida>(),
            Aparecido = string.IsNullOrWhiteSpace(f.Aparecido) ? null : f.Aparecido.Trim(),
            Motivo = f.Motivo,
            UsuarioRegistro = f.UsuarioRegistro?.Trim(),
            FechaRegistro = f.FechaRegistro,
            UsuarioAparecido = f.UsuarioAparecido?.Trim(),
            FechaAparecido = f.FechaAparecido
        };

        internal static T Json<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- escrituras (dentro de la transacción del llamante)

        internal const string SQL_INSERTAR = @"
INSERT INTO dbo.EnviosAgenciaPerdidos (Envio, Empresa, Pedido, Cliente, Contacto, Agencia, Solucion, Estado, Coste, FechaEnvio,
    NotaReposicion, AsientoCoste, EfectosRetenidos, Lineas, Motivo, UsuarioRegistro, CuentaCoste, FechaRegistro)
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13, @p14, @p15, @p16, GETDATE())";

        /// <summary>Inserta la fila (dentro de la transacción del llamante). La PK impide dos filas del mismo envío.</summary>
        internal static Task InsertarAsync(NVEntities db, EnvioPerdidoDTO r)
            => db.Database.ExecuteSqlCommandAsync(SQL_INSERTAR,
                r.Envio, r.Empresa, r.Pedido, r.Cliente ?? string.Empty, r.Contacto ?? string.Empty, r.Agencia, r.Solucion, r.Estado, r.Coste ?? 0m,
                r.FechaEnvio.HasValue ? (object)r.FechaEnvio.Value.Date : DBNull.Value, Nulo(r.NotaReposicion), Nulo(r.AsientoCoste),
                r.EfectosRetenidos != null && r.EfectosRetenidos.Count > 0 ? (object)JsonConvert.SerializeObject(r.EfectosRetenidos) : DBNull.Value,
                (object)JsonConvert.SerializeObject(r.Lineas ?? new List<LineaPerdida>()),
                (object)ReglasEnvioPerdido.Recortar(r.Motivo, 255) ?? DBNull.Value,
                ReglasEnvioPerdido.Recortar(string.IsNullOrWhiteSpace(r.UsuarioRegistro) ? "NestoAPI" : r.UsuarioRegistro, 50),
                (object)ReglasEnvioPerdido.Recortar(r.CuentaCoste, 10) ?? DBNull.Value);

        internal static async Task<bool> ApuntarAparecidoAsync(NVEntities db, int envio, string que, string usuario, string motivo, bool anular, int? asientoDeshecho)
        {
            string sql = $"UPDATE dbo.{ReglasEnvioPerdido.TABLA} SET Aparecido = @p1, UsuarioAparecido = @p2, FechaAparecido = GETDATE(), " +
                "Motivo = COALESCE(@p3, Motivo), AsientoDeshecho = COALESCE(@p4, AsientoDeshecho)" +
                (anular ? $", Estado = '{EstadosEnvioPerdido.ANULADA}'" : string.Empty) +
                $" WHERE Envio = @p0 AND Aparecido IS NULL AND Estado <> '{EstadosEnvioPerdido.ANULADA}'";
            int filas = await db.Database.ExecuteSqlCommandAsync(sql, envio, que,
                ReglasEnvioPerdido.Recortar(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario, 50),
                (object)ReglasEnvioPerdido.Recortar(motivo, 255) ?? DBNull.Value, Nulo(asientoDeshecho)).ConfigureAwait(false);
            return filas == 1;
        }

        internal static Task MarcarLiberadosAsync(NVEntities db, int envio)
            => db.Database.ExecuteSqlCommandAsync(
                $"UPDATE dbo.{ReglasEnvioPerdido.TABLA} SET EfectosLiberados = GETDATE() WHERE Envio = @p0 AND EfectosLiberados IS NULL", envio);

        private static object Nulo<T>(T? valor) where T : struct => valor.HasValue ? (object)valor.Value : DBNull.Value;
    }

    /// <summary>La fila tal cual (los JSON en texto).</summary>
    public class FilaEnvioPerdido
    {
        public int Envio { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public int Agencia { get; set; }
        public string Solucion { get; set; }
        public string Estado { get; set; }
        public decimal Coste { get; set; }
        public string CuentaCoste { get; set; }
        public DateTime? FechaEnvio { get; set; }
        public int? NotaReposicion { get; set; }
        public int? AsientoCoste { get; set; }
        public int? AsientoDeshecho { get; set; }
        public string Rectificativa { get; set; }
        public string EfectosRetenidosJson { get; set; }
        public DateTime? EfectosLiberados { get; set; }
        public string LineasJson { get; set; }
        public string Aparecido { get; set; }
        public string Motivo { get; set; }
        public string UsuarioRegistro { get; set; }
        public DateTime FechaRegistro { get; set; }
        public string UsuarioAparecido { get; set; }
        public DateTime? FechaAparecido { get; set; }
    }
}
