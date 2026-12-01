using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// NestoAPI#645 corte 2: una fila de la consulta de «otra reposición pendiente del mismo origen con ese producto»: un traspaso y un
    /// producto.
    /// </summary>
    public class CandidataOtraReposicion
    {
        public int Traspaso { get; set; }
        public string Producto { get; set; }
        public string Origen { get; set; }
        public string Destino { get; set; }
        /// <summary>Lo de ese producto que sigue en el diario de entrada del destino (lo enviado y aún sin recibir).</summary>
        public int Enviado { get; set; }
        /// <summary>Lo ya leído de ese producto en la recepción EN CURSO de esa otra reposición (suma de apuntes).</summary>
        public int LeidoEnCurso { get; set; }
        /// <summary>La fecha del envío (la más antigua de sus filas de entrada).</summary>
        public DateTime Fecha { get; set; }
        /// <summary>ReposicionesTraspasos.Herramienta («Puntual», «Automatico»…); null si no tiene cabecera (Nesto viejo).</summary>
        public string Herramienta { get; set; }
    }

    /// <summary>
    /// NestoAPI#645 corte 2 (decisión 4 de Carlos, 15/10/26): «si al recibir se lee un producto que no es de esa reposición pero sí de otra
    /// pendiente del mismo origen, avisar y ofrecer moverlo». LA REGLA, pura.
    /// <para>Conservador (01/12/26): solo salta con un producto que NO es de la reposición que se recibe (ni pendiente en su diario ni ya
    /// dado de alta en una recepción en parte suya). Uno que sí es suyo y se lee de más NO salta: lo normal es que se haya contado dos
    /// veces, y moverlo crearía el error contrario; eso lo sigue tratando la diferencia «de más» de siempre al terminar.</para>
    /// </summary>
    public static class ReglaOtraReposicion
    {
        public const string HERRAMIENTA_PUNTUAL = "Puntual";
        public const string HERRAMIENTA_AUTOMATICA = "Automatico";

        /// <summary>
        /// La otra reposición para ese producto: entre las candidatas (ya del mismo origen y destino, enviadas y sin recibir del todo), las
        /// que aún tienen pendiente (enviado − leído en curso &gt; 0); de ellas, la MÁS ANTIGUA (fecha de envío y, a igual fecha, el traspaso
        /// menor). Null si ninguna.
        /// </summary>
        public static CandidataOtraReposicion Elegir(IEnumerable<CandidataOtraReposicion> candidatas, string producto)
        {
            string buscado = PlanificadorRecepcionCompra.Normalizar(producto);
            if (string.IsNullOrEmpty(buscado))
            {
                return null;
            }
            return (candidatas ?? Enumerable.Empty<CandidataOtraReposicion>())
                .Where(c => c != null && string.Equals(PlanificadorRecepcionCompra.Normalizar(c.Producto), buscado, StringComparison.OrdinalIgnoreCase))
                .Where(c => Pendiente(c) > 0)
                .OrderBy(c => c.Fecha)
                .ThenBy(c => c.Traspaso)
                .FirstOrDefault();
        }

        public static int Pendiente(CandidataOtraReposicion candidata) => candidata == null ? 0 : candidata.Enviado - Math.Max(0, candidata.LeidoEnCurso);

        /// <summary>«Puntual», «Automatica» o la herramienta tal cual; null si no consta.</summary>
        public static string Tipo(string herramienta)
        {
            string limpia = herramienta?.Trim();
            if (string.IsNullOrEmpty(limpia))
            {
                return null;
            }
            if (string.Equals(limpia, HERRAMIENTA_PUNTUAL, StringComparison.OrdinalIgnoreCase))
            {
                return "Puntual";
            }
            return string.Equals(limpia, HERRAMIENTA_AUTOMATICA, StringComparison.OrdinalIgnoreCase) ? "Automatica" : limpia;
        }

        /// <summary>«reposición puntual 81011», «reposición automática 81010» o «reposición 81009».</summary>
        public static string Nombre(string tipo, int traspaso)
        {
            string numero = traspaso.ToString(CultureInfo.InvariantCulture);
            switch (tipo)
            {
                case "Puntual":
                    return $"reposición puntual {numero}";
                case "Automatica":
                    return $"reposición automática {numero}";
                default:
                    return $"reposición {numero}";
            }
        }

        public static string Texto(string tipo, int traspaso) => $"Este producto es de la {Nombre(tipo, traspaso)}; ¿lo cuento en esa?";

        public static OtraReposicionDTO Construir(CandidataOtraReposicion candidata, Guid idCliente)
        {
            if (candidata == null)
            {
                return null;
            }
            string tipo = Tipo(candidata.Herramienta);
            return new OtraReposicionDTO
            {
                Documento = candidata.Traspaso.ToString(CultureInfo.InvariantCulture),
                Tipo = tipo,
                EsPuntual = tipo == "Puntual",
                Origen = candidata.Origen?.Trim(),
                Destino = candidata.Destino?.Trim(),
                Producto = PlanificadorRecepcionCompra.Normalizar(candidata.Producto),
                CantidadPendiente = Pendiente(candidata),
                IdCliente = idCliente,
                Texto = Texto(tipo, candidata.Traspaso)
            };
        }
    }

    /// <summary>NestoAPI#645 corte 2: la lectura original (la ya apuntada en la reposición que se recibe) que se quiere contar en otra.</summary>
    public class LecturaAMover
    {
        public long Id { get; set; }
        public Guid IdRecepcion { get; set; }
        public string Documento { get; set; }
        public string Estado { get; set; }
        public string Producto { get; set; }
        public string CodigoBulto { get; set; }
        public int Cantidad { get; set; }
        public string Usuario { get; set; }
        public string Dispositivo { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>
    /// NestoAPI#645 corte 2: «cuéntalo en esa», LA REGLA (pura). La tabla de lo leído es de apuntes y no se borra ni se reescribe nada (es la
    /// constancia de lo leído): mover = un apunte que lo QUITA de esta reposición (−cantidad, de quien lo mueve, ahora) y otro que lo PONE
    /// en la otra (+cantidad, con el usuario, el dispositivo y la fecha de la lectura original). Los dos con un IdCliente derivado del de
    /// la lectura original: un reintento no mueve dos veces (el índice único de IdCliente lo garantiza también con dos a la vez).
    /// </summary>
    public static class ReglaMoverLectura
    {
        public enum Decision { Mover, YaMovida }

        public static Guid IdQuitar(Guid idCliente) => Derivar(idCliente, "NestoAPI#645 mover: quitar");
        public static Guid IdPoner(Guid idCliente) => Derivar(idCliente, "NestoAPI#645 mover: poner");

        private static Guid Derivar(Guid idCliente, string sufijo)
        {
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] datos = idCliente.ToByteArray().Concat(System.Text.Encoding.UTF8.GetBytes(sufijo)).ToArray();
                return new Guid(md5.ComputeHash(datos));
            }
        }

        /// <param name="original">La fila con el IdCliente; null si no está en este almacén.</param>
        /// <param name="documento">La reposición que se recibe (de donde se quita).</param>
        /// <param name="yaMovida">Si el apunte «poner» de esa lectura ya existe.</param>
        /// <param name="leidoEnDocumento">Lo que suma ahora ese producto en lo en curso de la reposición que se recibe.</param>
        public static Decision Decidir(LecturaAMover original, string documento, bool yaMovida, int leidoEnDocumento)
        {
            if (original == null)
            {
                throw new NestoBusinessException($"Esa lectura no está apuntada en la reposición {documento}: léala otra vez.") { StatusCode = HttpStatusCode.NotFound };
            }
            if (yaMovida)
            {
                return Decision.YaMovida;
            }
            if (string.IsNullOrWhiteSpace(original.Producto) || original.Cantidad <= 0)
            {
                throw new NestoBusinessException("Solo se puede contar en otra reposición la lectura de un producto (no una etiqueta de bulto ni una que quita).");
            }
            if (!string.Equals(original.Documento?.Trim(), documento?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new NestoBusinessException($"Esa lectura es de la reposición {original.Documento?.Trim()}, no de la {documento}.") { StatusCode = HttpStatusCode.Conflict };
            }
            if (!string.Equals(original.Estado?.Trim(), LecturasRecepcionEnCursoSql.EN_CURSO, StringComparison.OrdinalIgnoreCase))
            {
                throw new NestoBusinessException($"Esa lectura ya no está en curso en la reposición {documento} (se ha terminado o descartado lo leído).")
                { StatusCode = HttpStatusCode.Conflict };
            }
            if (leidoEnDocumento < original.Cantidad)
            {
                throw new NestoBusinessException($"El {original.Producto.Trim()} ya se ha quitado de lo leído de la reposición {documento}: no hay nada que mover.")
                { StatusCode = HttpStatusCode.Conflict };
            }
            return Decision.Mover;
        }

        /// <summary>El apunte que lo quita de la reposición que se recibe: quien lo mueve, ahora.</summary>
        public static LecturaRecepcionEnCursoNueva Quitar(Guid idCliente, LecturaAMover original, string dispositivo, DateTime ahora) => new LecturaRecepcionEnCursoNueva
        {
            IdCliente = IdQuitar(idCliente),
            Producto = PlanificadorRecepcionCompra.Normalizar(original.Producto),
            Cantidad = -original.Cantidad,
            Dispositivo = string.IsNullOrWhiteSpace(dispositivo) ? original.Dispositivo : dispositivo.Trim(),
            Fecha = ahora
        };

        /// <summary>El apunte que lo pone en la otra: la misma lectura (cantidad, dispositivo y fecha de la original).</summary>
        public static LecturaRecepcionEnCursoNueva Poner(Guid idCliente, LecturaAMover original) => new LecturaRecepcionEnCursoNueva
        {
            IdCliente = IdPoner(idCliente),
            Producto = PlanificadorRecepcionCompra.Normalizar(original.Producto),
            Cantidad = original.Cantidad,
            Dispositivo = original.Dispositivo,
            Fecha = original.Fecha
        };
    }

    /// <summary>Lo que devuelve el repositorio al mover: la decisión, la lectura original y lo en curso de las dos reposiciones después.</summary>
    public class ResultadoMoverLecturaRepositorio
    {
        public ReglaMoverLectura.Decision Decision { get; set; }
        public LecturaAMover Original { get; set; }
        public List<FilaLecturaRecepcionEnCurso> FilasDocumento { get; set; } = new List<FilaLecturaRecepcionEnCurso>();
        public List<FilaLecturaRecepcionEnCurso> FilasOtra { get; set; } = new List<FilaLecturaRecepcionEnCurso>();
    }

    /// <summary>NestoAPI#645 corte 2: leer las candidatas y mover una lectura (SQL a mano, como RecepcionesLecturasEnCurso).</summary>
    public interface IRepositorioOtraReposicion
    {
        /// <summary>
        /// UNA consulta: para los productos dados que NO son de <paramref name="traspaso"/>, las otras reposiciones pendientes de entrar en
        /// el mismo almacén, del mismo origen, enviadas (ya han salido) y con ese producto pendiente.
        /// </summary>
        Task<List<CandidataOtraReposicion>> Buscar(string empresa, string almacen, int traspaso, IReadOnlyCollection<string> productos);

        /// <summary>En una transacción: decide con <see cref="ReglaMoverLectura.Decidir"/> y, si toca, apunta los dos movimientos.</summary>
        Task<ResultadoMoverLecturaRepositorio> Mover(ClaveRecepcionEnCurso de, ClaveRecepcionEnCurso a, Guid idCliente, string usuario, string dispositivo, DateTime ahora);
    }

    public class RepositorioOtraReposicionSql : IRepositorioOtraReposicion
    {
        /// <summary>Como mucho tantos productos por consulta (un POST normal lleva uno; la cola sin red de Ariadna, unos pocos).</summary>
        internal const int MAXIMO_PRODUCTOS = 20;

        private readonly Func<NVEntities> crearContexto;

        public RepositorioOtraReposicionSql() : this(null)
        {
        }

        internal RepositorioOtraReposicionSql(Func<NVEntities> crearContexto)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        /// <summary>
        /// PreExtrProducto es pequeña (~200 filas) y se filtra por empresa + almacén de destino + diario de entrada; el resto, por clave.
        /// El origen es la Delegación de las filas de entrada (como en <see cref="RepositorioRecepcionReposiciones"/>).
        /// «Suya» = pendiente en el diario de esta reposición o ya dada de alta en una recepción en parte de ella (evidencia RECE).
        /// {0} = la lista de parámetros de productos.
        /// </summary>
        internal const string SQL_CANDIDATAS = @"
SET NOCOUNT ON;
DECLARE @Origen varchar(10) = (SELECT TOP (1) RTRIM(c.[Delegación]) FROM PreExtrProducto c
    JOIN Almacenes ca ON ca.Empresa = c.Empresa AND ca.[Número] = c.[Almacén] AND ca.DiarioEntradaRep = c.Diario
    WHERE c.Empresa = @Empresa AND c.[Almacén] = @Almacen AND c.[NºTraspaso] = @Traspaso);
SELECT x.Traspaso, x.Producto, x.Origen, x.Destino, x.Enviado, x.Fecha,
       CAST(ISNULL(l.Leido, 0) AS int) AS LeidoEnCurso, RTRIM(t.Herramienta) AS Herramienta
FROM (
    SELECT p.[NºTraspaso] AS Traspaso, RTRIM(p.[Número]) AS Producto, RTRIM(MAX(p.[Delegación])) AS Origen, RTRIM(MAX(p.[Almacén])) AS Destino,
           CAST(SUM(p.Cantidad) AS int) AS Enviado, MIN(p.Fecha) AS Fecha
    FROM PreExtrProducto p
         JOIN Almacenes a ON a.Empresa = p.Empresa AND a.[Número] = p.[Almacén] AND a.DiarioEntradaRep = p.Diario
    WHERE @Origen IS NOT NULL AND p.Empresa = @Empresa AND p.[Almacén] = @Almacen AND p.[NºTraspaso] > 0 AND p.[NºTraspaso] <> @Traspaso
      AND p.[Delegación] = @Origen AND p.[Número] IN ({0})
      AND " + SalidaReposicionSql.YA_HA_SALIDO + @"
      AND NOT EXISTS (SELECT 1 FROM PreExtrProducto c JOIN Almacenes ca ON ca.Empresa = c.Empresa AND ca.[Número] = c.[Almacén] AND ca.DiarioEntradaRep = c.Diario
                      WHERE c.Empresa = @Empresa AND c.[Almacén] = @Almacen AND c.[NºTraspaso] = @Traspaso AND c.[Número] = p.[Número])
      AND NOT EXISTS (SELECT 1 FROM dbo.PreparacionEscaneos e
                      WHERE e.Empresa = @Empresa AND e.TipoOrigen = 'REPO' AND e.NumeroOrigen = @Traspaso AND e.Fase = '" + EvidenciasRecepcionSql.FASE + @"'
                        AND e.Cantidad > 0 AND e.Motivo LIKE @MotivoParcial AND RTRIM(LTRIM(e.Producto)) = RTRIM(p.[Número]))
    GROUP BY p.[NºTraspaso], p.[Número]
    HAVING SUM(p.Cantidad) > 0
) x
OUTER APPLY (SELECT SUM(r.Cantidad) AS Leido FROM " + LecturasRecepcionEnCursoSql.TABLA + @" r
             WHERE r.Empresa = @Empresa AND r.TipoOrigen = 'REPO' AND r.Documento = CAST(x.Traspaso AS varchar(20)) AND r.Almacen = @Almacen
               AND r.Estado = '" + LecturasRecepcionEnCursoSql.EN_CURSO + @"' AND r.Producto = x.Producto) l
OUTER APPLY (SELECT TOP (1) h.Herramienta FROM dbo.ReposicionesTraspasos h WHERE h.Empresa = @Empresa AND h.NumTraspaso = x.Traspaso) t
ORDER BY x.Fecha, x.Traspaso";

        public async Task<List<CandidataOtraReposicion>> Buscar(string empresa, string almacen, int traspaso, IReadOnlyCollection<string> productos)
        {
            List<string> lista = (productos ?? new string[0]).Select(PlanificadorRecepcionCompra.Normalizar)
                .Where(p => !string.IsNullOrEmpty(p) && p.Length <= 15).Distinct(StringComparer.OrdinalIgnoreCase).Take(MAXIMO_PRODUCTOS).ToList();
            if (!lista.Any())
            {
                return new List<CandidataOtraReposicion>();
            }
            var parametros = new List<SqlParameter>
            {
                new SqlParameter("@Empresa", System.Data.SqlDbType.Char, 3) { Value = empresa },
                new SqlParameter("@Almacen", System.Data.SqlDbType.Char, 3) { Value = almacen },
                new SqlParameter("@Traspaso", System.Data.SqlDbType.Int) { Value = traspaso },
                new SqlParameter("@MotivoParcial", System.Data.SqlDbType.VarChar, 100) { Value = EvidenciasRecepcionSql.MOTIVO_PARCIAL + " %" }
            };
            var nombres = new List<string>();
            for (int i = 0; i < lista.Count; i++)
            {
                nombres.Add("@q" + i.ToString(CultureInfo.InvariantCulture));
                parametros.Add(new SqlParameter(nombres[i], System.Data.SqlDbType.VarChar, 15) { Value = lista[i] });
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<CandidataOtraReposicion>(string.Format(CultureInfo.InvariantCulture, SQL_CANDIDATAS, string.Join(", ", nombres)),
                    parametros.Cast<object>().ToArray()).ToListAsync().ConfigureAwait(false);
            }
        }

        /// <summary>La lectura por su IdCliente (índice único), bloqueada hasta el final, si es de este almacén y tipo.</summary>
        internal const string SQL_ORIGINAL = @"
SELECT TOP (1) Id, IdRecepcion, RTRIM(Documento) AS Documento, RTRIM(Estado) AS Estado, RTRIM(Producto) AS Producto, RTRIM(CodigoBulto) AS CodigoBulto,
       Cantidad, RTRIM(Usuario) AS Usuario, RTRIM(Dispositivo) AS Dispositivo, Fecha
FROM " + LecturasRecepcionEnCursoSql.TABLA + @" WITH (UPDLOCK, HOLDLOCK)
WHERE IdCliente = @IdCliente AND Empresa = @Empresa AND TipoOrigen = @Tipo AND Almacen = @Almacen";

        internal const string SQL_EXISTE_ID = "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM " + LecturasRecepcionEnCursoSql.TABLA +
            " WITH (UPDLOCK, HOLDLOCK) WHERE IdCliente = @IdCliente) THEN 1 ELSE 0 END AS bit)";

        public async Task<ResultadoMoverLecturaRepositorio> Mover(ClaveRecepcionEnCurso de, ClaveRecepcionEnCurso a, Guid idCliente, string usuario, string dispositivo, DateTime ahora)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                LecturaAMover original = await db.Database.SqlQuery<LecturaAMover>(SQL_ORIGINAL,
                    new SqlParameter("@IdCliente", idCliente),
                    new SqlParameter("@Empresa", System.Data.SqlDbType.Char, 3) { Value = de.Empresa },
                    new SqlParameter("@Tipo", System.Data.SqlDbType.Char, 4) { Value = de.Tipo },
                    new SqlParameter("@Almacen", System.Data.SqlDbType.Char, 3) { Value = de.Almacen }).FirstOrDefaultAsync().ConfigureAwait(false);
                bool yaMovida = await db.Database.SqlQuery<bool>(SQL_EXISTE_ID, new SqlParameter("@IdCliente", ReglaMoverLectura.IdPoner(idCliente)))
                    .SingleAsync().ConfigureAwait(false);
                int leido = 0;
                Guid idDe = Guid.Empty;
                if (original != null && !yaMovida && string.Equals(original.Estado, LecturasRecepcionEnCursoSql.EN_CURSO, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(original.Documento, de.Documento, StringComparison.OrdinalIgnoreCase))
                {
                    idDe = await LecturasRecepcionEnCursoSql.Abrir(db, de, usuario, dispositivo).ConfigureAwait(false);
                    string producto = PlanificadorRecepcionCompra.Normalizar(original.Producto);
                    leido = (await LecturasRecepcionEnCursoSql.Leer(db, de, idDe).ConfigureAwait(false))
                        .Where(f => producto != null && string.Equals(PlanificadorRecepcionCompra.Normalizar(f.Producto), producto, StringComparison.OrdinalIgnoreCase))
                        .Sum(f => f.Cantidad);
                }
                ReglaMoverLectura.Decision decision = ReglaMoverLectura.Decidir(original, de.Documento, yaMovida, leido);
                if (idDe == Guid.Empty)
                {
                    idDe = await LecturasRecepcionEnCursoSql.Abrir(db, de, usuario, dispositivo).ConfigureAwait(false);
                }
                Guid idA = await LecturasRecepcionEnCursoSql.Abrir(db, a, usuario, dispositivo).ConfigureAwait(false);
                if (decision == ReglaMoverLectura.Decision.Mover)
                {
                    await LecturasRecepcionEnCursoSql.Anotar(db, de, idDe, usuario, ReglaMoverLectura.Quitar(idCliente, original, dispositivo, ahora)).ConfigureAwait(false);
                    // La lectura es de quien la leyó (no de quien la mueve)
                    await LecturasRecepcionEnCursoSql.Anotar(db, a, idA, original.Usuario ?? usuario, ReglaMoverLectura.Poner(idCliente, original)).ConfigureAwait(false);
                }
                var resultado = new ResultadoMoverLecturaRepositorio
                {
                    Decision = decision,
                    Original = original,
                    FilasDocumento = await LecturasRecepcionEnCursoSql.Leer(db, de, idDe).ConfigureAwait(false),
                    FilasOtra = await LecturasRecepcionEnCursoSql.Leer(db, a, idA).ConfigureAwait(false)
                };
                transaccion.Commit();
                return resultado;
            }
        }
    }
}
