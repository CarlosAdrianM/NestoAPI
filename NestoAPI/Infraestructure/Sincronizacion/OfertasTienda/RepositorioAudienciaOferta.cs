using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.OfertasTienda
{
    /// <summary>
    /// NestoAPI#877 (09/12/26): leer y guardar <c>OfertasPermitidas.Audiencia</c> (0 = no se publica en la web, 1 = solo profesionales,
    /// 2 = todos), fuera del EDMX como <c>AcumulaPrecioEspecial</c> (#589, <see cref="ValidadoresPedido.RepositorioAcumulaPrecioEspecial"/>).
    /// Sin la columna (<c>Scripts/Issue877_OfertasPermitidas_Audiencia.sql</c> sin lanzar), todo como antes: se lee 0 y no se escribe nada.
    /// </summary>
    public interface IRepositorioAudienciaOferta
    {
        /// <summary>Si la columna existe (el script está lanzado).</summary>
        bool HayColumna(NVEntities db);

        /// <summary>Las audiencias distintas de 0 de TODAS las ofertas, en una sola lectura. Vacío sin la columna.</summary>
        Task<Dictionary<int, byte>> LeerTodasAsync(NVEntities db);

        /// <summary>La audiencia de una oferta (0 si no la tiene, no existe o no hay columna).</summary>
        Task<byte> LeerAsync(NVEntities db, int nOrden);

        /// <summary>
        /// Guarda la oferta (<paramref name="guardarOferta"/>) y, si <paramref name="audiencia"/> tiene valor y la columna existe, escribe la
        /// audiencia en la MISMA transacción. Con null no la toca. Devuelve la que queda en la fila (0 sin la columna).
        /// </summary>
        Task<byte> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, byte? audiencia);

        /// <summary>Pone la audiencia a varias ofertas en una sentencia (con Usuario y FechaModificación). Devuelve las filas cambiadas.</summary>
        Task<int> MarcarAsync(NVEntities db, IReadOnlyCollection<int> nOrdenes, byte audiencia, string usuario);
    }

    public class RepositorioAudienciaOferta : IRepositorioAudienciaOferta
    {
        internal const string TABLA = "OfertasPermitidas";
        internal const string COLUMNA = "Audiencia";
        internal const string SQL_TODAS = "SELECT NºOrden AS NOrden, Audiencia FROM dbo.OfertasPermitidas WHERE Audiencia <> 0";
        /// <summary>Hasta 2.000 parámetros por sentencia; las ofertas generales son unas pocas centenas.</summary>
        internal const int TAMANO_LOTE = 500;

        private class FilaAudiencia
        {
            public int NOrden { get; set; }
            public byte Audiencia { get; set; }
        }

        public bool HayColumna(NVEntities db) => ColumnasOpcionales.Existen(db, TABLA, COLUMNA);

        public async Task<Dictionary<int, byte>> LeerTodasAsync(NVEntities db)
        {
            if (!HayColumna(db))
            {
                return new Dictionary<int, byte>();
            }
            List<FilaAudiencia> filas = await db.Database.SqlQuery<FilaAudiencia>(SQL_TODAS).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.NOrden).ToDictionary(g => g.Key, g => g.First().Audiencia);
        }

        public async Task<byte> LeerAsync(NVEntities db, int nOrden)
        {
            if (!HayColumna(db))
            {
                return AudienciasOferta.NINGUNA;
            }
            return await db.Database
                .SqlQuery<byte>("SELECT Audiencia FROM dbo.OfertasPermitidas WHERE NºOrden = @p0", nOrden)
                .FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public async Task<byte> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, byte? audiencia)
        {
            if (!HayColumna(db))
            {
                await guardarOferta().ConfigureAwait(false);
                return AudienciasOferta.NINGUNA;
            }

            if (!audiencia.HasValue)
            {
                // Cliente viejo que no manda el campo: no se quita de la web una oferta que estaba publicada.
                await guardarOferta().ConfigureAwait(false);
                return await LeerAsync(db, nOrden()).ConfigureAwait(false);
            }

            DbContextTransaction transaccion = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
            try
            {
                await guardarOferta().ConfigureAwait(false);
                _ = await db.Database.ExecuteSqlCommandAsync(
                    "UPDATE dbo.OfertasPermitidas SET Audiencia = @p0 WHERE NºOrden = @p1",
                    audiencia.Value, nOrden()).ConfigureAwait(false);
                transaccion?.Commit();
            }
            catch
            {
                transaccion?.Rollback();
                throw;
            }
            finally
            {
                transaccion?.Dispose();
            }
            return audiencia.Value;
        }

        public async Task<int> MarcarAsync(NVEntities db, IReadOnlyCollection<int> nOrdenes, byte audiencia, string usuario)
        {
            List<int> ids = (nOrdenes ?? new List<int>()).Distinct().ToList();
            if (ids.Count == 0 || !HayColumna(db))
            {
                return 0;
            }
            string quien = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            if (quien.Length > 30)
            {
                quien = quien.Substring(0, 30); // OfertasPermitidas.Usuario es varchar(30)
            }
            int cambiadas = 0;
            DbContextTransaction transaccion = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
            try
            {
                for (int i = 0; i < ids.Count; i += TAMANO_LOTE)
                {
                    List<int> lote = ids.Skip(i).Take(TAMANO_LOTE).ToList();
                    List<object> parametros = new List<object> { audiencia, quien };
                    parametros.AddRange(lote.Cast<object>());
                    string enLista = string.Join(", ", lote.Select((_, n) => "@p" + (n + 2)));
                    cambiadas += await db.Database.ExecuteSqlCommandAsync(
                        "UPDATE dbo.OfertasPermitidas SET Audiencia = @p0, Usuario = @p1, FechaModificación = GETDATE() " +
                        "WHERE Cliente IS NULL AND Audiencia <> @p0 AND NºOrden IN (" + enLista + ")",
                        parametros.ToArray()).ConfigureAwait(false);
                }
                transaccion?.Commit();
            }
            catch
            {
                transaccion?.Rollback();
                throw;
            }
            finally
            {
                transaccion?.Dispose();
            }
            return cambiadas;
        }
    }
}
