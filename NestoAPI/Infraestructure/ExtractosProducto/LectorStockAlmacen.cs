using NestoAPI.Models;
using System;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosProducto
{
    /// <summary>
    /// El stock de un producto en un almacén antes de una SALIDA por prdExtrProducto, para decir claro que no hay (en vez del RAISERROR
    /// de prdComprobarStockNegativo, «Se quedaría un stock negativo», que no dice qué producto ni qué hacer). Lo usan la resolución
    /// de diferencias de reposición (novedad 1619) y la baja de stock de las notas de entrega (incidencia 1629).
    /// </summary>
    public interface ILectorStockAlmacen
    {
        /// <summary>
        /// Null si el almacén admite negativos (no hay nada que comprobar); si no, la suma de ExtractoProducto del producto en ese
        /// almacén y empresa, bloqueada (UPDLOCK, HOLDLOCK) hasta el final de la transacción del llamante.
        /// </summary>
        Task<int?> LeerStockSiNoAdmiteNegativo(NVEntities db, string empresa, string almacen, string producto);

        /// <summary>
        /// El stock del producto en el almacén sumando la empresa por defecto y su espejo (el de Algete es de las dos): la cuenta que tiene
        /// que cuadrar con Ubicaciones (invariante «stock-alg-descuadrado-con-ubicaciones»). Bloqueado (UPDLOCK, HOLDLOCK) hasta el final
        /// de la transacción del llamante: nadie mueve ese producto entre esta lectura y lo que se escriba con ella.
        /// </summary>
        Task<int> LeerStockConEspejo(NVEntities db, string almacen, string producto);
    }

    public class LectorStockAlmacenSql : ILectorStockAlmacen
    {
        // Novedad 1619: null si el almacén admite negativos; si no, su stock (índice extractoproducto11), bloqueado hasta el apunte
        internal const string SQL_STOCK_SI_NO_ADMITE_NEGATIVO = @"
SELECT CASE WHEN EXISTS (SELECT 1 FROM Almacenes WHERE Empresa = @p0 AND [Número] = @p1 AND ISNULL(PermitirNegativo, 0) <> 0)
            THEN CAST(NULL AS int)
            ELSE (SELECT CAST(ISNULL(SUM(Cantidad), 0) AS int) FROM ExtractoProducto WITH (UPDLOCK, HOLDLOCK)
                  WHERE Empresa = @p0 AND [Número] = @p2 AND [Almacén] = @p1) END";

        public Task<int?> LeerStockSiNoAdmiteNegativo(NVEntities db, string empresa, string almacen, string producto)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }
            return db.Database.SqlQuery<int?>(SQL_STOCK_SI_NO_ADMITE_NEGATIVO,
                Char("@p0", empresa?.Trim(), 3), Char("@p1", almacen?.Trim(), 3), Char("@p2", producto?.Trim(), 15)).FirstOrDefaultAsync();
        }

        internal static readonly string SQL_STOCK_CON_ESPEJO = $@"
SELECT CAST(ISNULL(SUM(Cantidad), 0) AS int) FROM ExtractoProducto WITH (UPDLOCK, HOLDLOCK)
WHERE Empresa IN ('{Constantes.Empresas.EMPRESA_POR_DEFECTO}', '{Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO}') AND [Número] = @p0 AND [Almacén] = @p1";

        public Task<int> LeerStockConEspejo(NVEntities db, string almacen, string producto)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }
            return db.Database.SqlQuery<int>(SQL_STOCK_CON_ESPEJO, Char("@p0", producto?.Trim(), 15), Char("@p1", almacen?.Trim(), 3)).SingleAsync();
        }

        private static SqlParameter Char(string nombre, string valor, int longitud)
            => new SqlParameter(nombre, SqlDbType.Char, longitud) { Value = (object)valor ?? DBNull.Value };
    }
}
