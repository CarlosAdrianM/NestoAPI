using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// NestoAPI#589 corte 2 (01/12/26): leer y guardar por la API la casilla «Acumulable con precio especial»
    /// (<c>OfertasPermitidas.AcumulaPrecioEspecial</c>, fuera del EDMX) desde el mantenimiento de ofertas por producto
    /// (Nesto#506). Sin la columna (script <c>Scripts/Novedades1263_OfertaAcumulaPrecioEspecial.sql</c> sin lanzar),
    /// todo como antes: se lee false y no se escribe nada.
    /// </summary>
    public interface IRepositorioAcumulaPrecioEspecial
    {
        /// <summary>Los Nº Orden de TODAS las ofertas marcadas, en una sola lectura. Vacío sin la columna.</summary>
        Task<HashSet<int>> MarcadasAsync(NVEntities db);

        /// <summary>
        /// Guarda la oferta (<paramref name="guardarOferta"/>: el SaveChanges de EF) y, si <paramref name="acumula"/>
        /// tiene valor y la columna existe, escribe la marca en la MISMA transacción. Con null no la toca.
        /// Devuelve el valor que queda en la fila (false sin la columna).
        /// </summary>
        Task<bool> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, bool? acumula);
    }

    public class RepositorioAcumulaPrecioEspecial : IRepositorioAcumulaPrecioEspecial
    {
        private bool HayColumna(NVEntities db)
            => ColumnasOpcionales.Existen(db, OfertasQueAcumulanPrecioEspecial.TABLA, OfertasQueAcumulanPrecioEspecial.COLUMNA);

        public async Task<HashSet<int>> MarcadasAsync(NVEntities db)
        {
            if (!HayColumna(db))
            {
                return new HashSet<int>();
            }
            List<int> ids = await db.Database
                .SqlQuery<int>(OfertasQueAcumulanPrecioEspecial.SQL_MARCADAS)
                .ToListAsync().ConfigureAwait(false);
            return new HashSet<int>(ids);
        }

        public async Task<bool> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, bool? acumula)
        {
            if (!HayColumna(db))
            {
                await guardarOferta().ConfigureAwait(false);
                return false;
            }

            if (!acumula.HasValue)
            {
                // Cliente viejo que no manda el campo: no se apaga una casilla encendida.
                await guardarOferta().ConfigureAwait(false);
                return await db.Database
                    .SqlQuery<bool>("SELECT AcumulaPrecioEspecial FROM dbo.OfertasPermitidas WHERE NºOrden = @p0", nOrden())
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }

            DbContextTransaction transaccion = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
            try
            {
                await guardarOferta().ConfigureAwait(false);
                _ = await db.Database.ExecuteSqlCommandAsync(
                    "UPDATE dbo.OfertasPermitidas SET AcumulaPrecioEspecial = @p0 WHERE NºOrden = @p1",
                    acumula.Value, nOrden()).ConfigureAwait(false);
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
            return acumula.Value;
        }
    }
}
