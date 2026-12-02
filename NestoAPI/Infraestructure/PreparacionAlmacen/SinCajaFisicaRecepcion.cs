using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// NestoAPI#645 (decisión de Carlos, 02/12/26): la lectura ORIGINAL de la que salió un apunte «poner» de
    /// <see cref="ReglaMoverLectura"/> (una lectura de OTRA reposición que se contó en esta con …/Lecturas/Mover).
    /// </summary>
    public class OrigenLecturaMovida
    {
        public Guid IdCliente { get; set; }
        /// <summary>La reposición en cuya caja se leyó («81010»).</summary>
        public string Documento { get; set; }
    }

    /// <summary>Lo en curso de una recepción de reposición y las lecturas originales que pueden haber llegado movidas a ella.</summary>
    public class ContenidoSinCajaFisica
    {
        public List<FilaLecturaRecepcionEnCurso> Filas { get; set; } = new List<FilaLecturaRecepcionEnCurso>();
        public List<OrigenLecturaMovida> Originales { get; set; } = new List<OrigenLecturaMovida>();
    }

    public class ResultadoSinCajaFisica
    {
        public bool SinCajaFisica { get; set; }
        /// <summary>Las reposiciones en cuya caja llegó su contenido, de menor a mayor.</summary>
        public List<string> Reposiciones { get; set; } = new List<string>();
        /// <summary>«todo su contenido llegó en la caja de la reposición 81010». Null si no es el caso.</summary>
        public string Motivo { get; set; }

        public static ResultadoSinCajaFisica No() => new ResultadoSinCajaFisica();
    }

    /// <summary>
    /// NestoAPI#645 (decisión de Carlos, 02/12/26; resuelve la «⚠️ Duda para Carlos» del corte 1 de la etiqueta del bulto). LA REGLA, pura.
    /// Una reposición cerrada con bultos exige leer una etiqueta suya al terminar («manda el bulto»). EXCEPCIÓN, solo en este caso exacto:
    /// TODO lo leído vigente llegó MOVIDO desde otra reposición (…/Lecturas/Mover tras el aviso <c>OtraReposicion</c>; ninguna unidad se leyó
    /// de su propia caja) y no se ha leído ninguna etiqueta. Entonces se quedó sin caja física y se puede terminar sin leer su bulto.
    /// <para>«Movida» = un apunte cuyo IdCliente es <see cref="ReglaMoverLectura.IdPoner"/> de una lectura original de otra reposición (lo
    /// comprueba el hash: la consulta solo trae candidatas). Lo propio que se leyó y se quitó (neto 0) no cuenta; lo propio vigente, sí.</para>
    /// </summary>
    public static class ReglaSinCajaFisica
    {
        /// <param name="bultos">Los bultos (etiquetas) de la reposición. Sin bultos no hay etiqueta que pedir: no es el caso.</param>
        /// <param name="leidoAlTerminar">Lo que manda la app al terminar (producto → unidades). Con él, todo tiene que estar cubierto por lo
        /// movido. Null en el GET.</param>
        public static ResultadoSinCajaFisica Evaluar(int bultos, ContenidoSinCajaFisica contenido, IDictionary<string, int> leidoAlTerminar = null)
        {
            if (bultos <= 0 || contenido == null)
            {
                return ResultadoSinCajaFisica.No();
            }
            List<FilaLecturaRecepcionEnCurso> lecturas = (contenido.Filas ?? new List<FilaLecturaRecepcionEnCurso>())
                .Where(f => f != null && !FilaLecturaRecepcionEnCurso.EsApertura(f)).ToList();
            if (HayEtiquetaVigente(lecturas))
            {
                return ResultadoSinCajaFisica.No();
            }

            var ponerDe = new Dictionary<Guid, string>();
            foreach (OrigenLecturaMovida original in contenido.Originales ?? new List<OrigenLecturaMovida>())
            {
                if (original != null && original.IdCliente != Guid.Empty && !string.IsNullOrWhiteSpace(original.Documento))
                {
                    ponerDe[ReglaMoverLectura.IdPoner(original.IdCliente)] = original.Documento.Trim();
                }
            }
            List<FilaLecturaRecepcionEnCurso> deProducto = lecturas.Where(f => !string.IsNullOrWhiteSpace(f.Producto)).ToList();
            List<FilaLecturaRecepcionEnCurso> movidas = deProducto.Where(f => f.Cantidad > 0 && ponerDe.ContainsKey(f.IdCliente)).ToList();
            if (!movidas.Any())
            {
                return ResultadoSinCajaFisica.No();
            }

            // Por producto: lo vigente (la suma de todos los apuntes) no puede pasar de lo que llegó movido
            var vigente = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, FilaLecturaRecepcionEnCurso> producto in deProducto.GroupBy(f => PlanificadorRecepcionCompra.Normalizar(f.Producto), StringComparer.OrdinalIgnoreCase))
            {
                int neto = producto.Sum(f => f.Cantidad);
                int movido = producto.Where(movidas.Contains).Sum(f => f.Cantidad);
                if (neto > movido)
                {
                    return ResultadoSinCajaFisica.No();
                }
                vigente[producto.Key] = Math.Max(neto, 0);
            }
            if (vigente.Values.Sum() <= 0)
            {
                return ResultadoSinCajaFisica.No();
            }
            if (leidoAlTerminar != null)
            {
                foreach (KeyValuePair<string, int> leido in leidoAlTerminar.Where(l => l.Value > 0))
                {
                    string producto = PlanificadorRecepcionCompra.Normalizar(leido.Key);
                    if (producto == null || !vigente.TryGetValue(producto, out int cubierto) || leido.Value > cubierto)
                    {
                        return ResultadoSinCajaFisica.No();
                    }
                }
            }

            List<string> reposiciones = movidas.Select(f => ponerDe[f.IdCliente]).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue)
                .ThenBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new ResultadoSinCajaFisica
            {
                SinCajaFisica = true,
                Reposiciones = reposiciones,
                Motivo = Motivo(reposiciones)
            };
        }

        /// <summary>Hay alguna etiqueta de bulto leída y no quitada.</summary>
        internal static bool HayEtiquetaVigente(IEnumerable<FilaLecturaRecepcionEnCurso> lecturas) =>
            (lecturas ?? Enumerable.Empty<FilaLecturaRecepcionEnCurso>())
                .Where(f => !string.IsNullOrWhiteSpace(f.CodigoBulto))
                .GroupBy(f => f.CodigoBulto.Trim().ToUpperInvariant())
                .Any(g => g.Sum(f => f.Cantidad) > 0);

        /// <summary>«todo su contenido llegó en la caja de la reposición 81010» (varias: «…en las cajas de las reposiciones 81010 y 81012»).</summary>
        public static string Motivo(IReadOnlyList<string> reposiciones)
        {
            List<string> lista = (reposiciones ?? new List<string>()).ToList();
            if (lista.Count <= 1)
            {
                return $"todo su contenido llegó en la caja de la reposición {lista.FirstOrDefault()}";
            }
            return $"todo su contenido llegó en las cajas de las reposiciones {string.Join(", ", lista.Take(lista.Count - 1))} y {lista.Last()}";
        }

        /// <summary>Para el GET de la recepción: lo que la app enseña en vez de pedir la etiqueta.</summary>
        public static string TextoRecepcion(ResultadoSinCajaFisica resultado) =>
            resultado?.SinCajaFisica == true
                ? $"Esta reposición no tiene caja propia: {resultado.Motivo}. Se puede terminar sin leer su etiqueta."
                : null;

        /// <summary>El aviso al terminarla.</summary>
        public static string AvisoTerminada(ResultadoSinCajaFisica resultado) =>
            $"Terminada sin leer su etiqueta: {resultado?.Motivo}.";
    }

    /// <summary>NestoAPI#645 (02/12/26): las lecturas de RecepcionesLecturasEnCurso que hacen falta para <see cref="ReglaSinCajaFisica"/>.</summary>
    public static class SinCajaFisicaSql
    {
        /// <summary>La tabla de Modificaciones donde queda quién la terminó sin etiqueta, cuándo y por qué.</summary>
        public const string TABLA_MODIFICACIONES = "ReposicionSinCajaFisica";

        internal const string SQL_ID_EN_CURSO = @"
SELECT TOP (1) IdRecepcion FROM " + LecturasRecepcionEnCursoSql.TABLA + @"
WHERE Empresa = @Empresa AND TipoOrigen = @Tipo AND Documento = @Documento AND Almacen = @Almacen AND Estado = '" + LecturasRecepcionEnCursoSql.EN_CURSO + @"'
ORDER BY Id";

        /// <summary>
        /// Las lecturas de OTRAS reposiciones del mismo almacén que pueden ser el original de un apunte de esta: el apunte «poner» copia el
        /// producto, la cantidad y la fecha de la original (<see cref="ReglaMoverLectura.Poner"/>). Solo candidatas: la regla lo confirma
        /// con el hash del IdCliente.
        /// </summary>
        internal const string SQL_ORIGINALES = @"
SELECT DISTINCT o.IdCliente, RTRIM(o.Documento) AS Documento
FROM " + LecturasRecepcionEnCursoSql.TABLA + @" b
JOIN " + LecturasRecepcionEnCursoSql.TABLA + @" o ON o.Empresa = b.Empresa AND o.TipoOrigen = b.TipoOrigen AND o.Almacen = b.Almacen
     AND o.Producto = b.Producto AND o.Cantidad = b.Cantidad AND o.Fecha = b.Fecha AND o.Documento <> b.Documento
WHERE b.Empresa = @Empresa AND b.TipoOrigen = @Tipo AND b.Documento = @Documento AND b.Almacen = @Almacen
  AND b.IdRecepcion = @IdRecepcion AND b.Estado = '" + LecturasRecepcionEnCursoSql.EN_CURSO + @"' AND b.Producto IS NOT NULL AND b.Cantidad > 0";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario)";

        /// <summary>
        /// Lo en curso con <paramref name="idRecepcion"/> (si no tiene lecturas, lo en curso ahora: una app que no comparte el IdRecepcion) y
        /// las candidatas a original. Sin la tabla, vacío. Solo consulta las originales si puede ser el caso (sin etiqueta y con algo leído).
        /// </summary>
        public static async Task<ContenidoSinCajaFisica> Leer(NVEntities db, ClaveRecepcionEnCurso clave, Guid? idRecepcion)
        {
            var contenido = new ContenidoSinCajaFisica();
            if (!await db.Database.SqlQuery<bool>(LecturasRecepcionEnCursoSql.SQL_EXISTE).FirstOrDefaultAsync().ConfigureAwait(false))
            {
                return contenido;
            }
            Guid? id = idRecepcion;
            if (id.HasValue && id.Value != Guid.Empty)
            {
                contenido.Filas = await LecturasRecepcionEnCursoSql.Leer(db, clave, id.Value).ConfigureAwait(false);
            }
            if (!contenido.Filas.Any(f => !FilaLecturaRecepcionEnCurso.EsApertura(f)))
            {
                id = (await db.Database.SqlQuery<Guid>(SQL_ID_EN_CURSO, Parametros(clave).Cast<object>().ToArray()).ToListAsync().ConfigureAwait(false))
                    .Cast<Guid?>().FirstOrDefault();
                if (!id.HasValue)
                {
                    return contenido;
                }
                contenido.Filas = await LecturasRecepcionEnCursoSql.Leer(db, clave, id.Value).ConfigureAwait(false);
            }
            List<FilaLecturaRecepcionEnCurso> lecturas = contenido.Filas.Where(f => !FilaLecturaRecepcionEnCurso.EsApertura(f)).ToList();
            if (ReglaSinCajaFisica.HayEtiquetaVigente(lecturas) || !lecturas.Any(f => !string.IsNullOrWhiteSpace(f.Producto) && f.Cantidad > 0))
            {
                return contenido;
            }
            List<SqlParameter> parametros = Parametros(clave);
            parametros.Add(new SqlParameter("@IdRecepcion", id.Value));
            contenido.Originales = await db.Database.SqlQuery<OrigenLecturaMovida>(SQL_ORIGINALES, parametros.Cast<object>().ToArray())
                .ToListAsync().ConfigureAwait(false);
            return contenido;
        }

        /// <summary>Para el GET de la recepción, con su propio contexto.</summary>
        public static async Task<ContenidoSinCajaFisica> LeerConContextoPropio(ClaveRecepcionEnCurso clave)
        {
            using (var db = new NVEntities())
            {
                return await Leer(db, clave, null).ConfigureAwait(false);
            }
        }

        /// <summary>El rastro: quién (Usuario), cuándo (Fecha, la de la BD) y el motivo, en la transacción de la recepción.</summary>
        public static Task Apuntar(NVEntities db, int traspaso, string usuario, string nuevo)
        {
            string quien = string.IsNullOrWhiteSpace(usuario) ? UsuarioAuditoriaHelper.DESCONOCIDO : usuario.Trim();
            return db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                new SqlParameter("@Tabla", TABLA_MODIFICACIONES),
                new SqlParameter("@Anterior", traspaso.ToString(CultureInfo.InvariantCulture)),
                new SqlParameter("@Nuevo", (object)nuevo ?? DBNull.Value),
                new SqlParameter("@Usuario", quien.Length > 50 ? quien.Substring(0, 50) : quien));
        }

        private static List<SqlParameter> Parametros(ClaveRecepcionEnCurso clave)
        {
            return new List<SqlParameter>
            {
                new SqlParameter("@Empresa", System.Data.SqlDbType.Char, 3) { Value = clave.Empresa },
                new SqlParameter("@Tipo", System.Data.SqlDbType.Char, 4) { Value = clave.Tipo },
                new SqlParameter("@Documento", System.Data.SqlDbType.VarChar, 20) { Value = clave.Documento },
                new SqlParameter("@Almacen", System.Data.SqlDbType.Char, 3) { Value = clave.Almacen }
            };
        }
    }
}
