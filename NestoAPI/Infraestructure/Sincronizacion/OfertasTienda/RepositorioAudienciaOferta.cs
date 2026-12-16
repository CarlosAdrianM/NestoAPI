using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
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
        /// Pone la audiencia a varias ofertas en una sentencia (con Usuario y FechaModificación). Devuelve las filas cambiadas.
        /// Ofertas para profesionales (16/12/26): con la columna Destinatarios, una audiencia 1/2 pone también el «Para quién» (coherencia:
        /// la audiencia es 0 o igual a Destinatarios); 0 la quita de la web sin tocar el «Para quién».
        /// </summary>
        Task<int> MarcarAsync(NVEntities db, IReadOnlyCollection<int> nOrdenes, byte audiencia, string usuario);

        /// <summary>Ofertas para profesionales (Carlos 16/12/26): si está la columna Destinatarios (Scripts/OfertasPermitidas_Destinatarios.sql).</summary>
        bool HayColumnaDestinatarios(NVEntities db);

        /// <summary>
        /// El público (Destinatarios efectivo y Audiencia) de las ofertas que tienen alguno, en una sola lectura. Vacío sin la columna Audiencia.
        /// Sin la columna Destinatarios, el «Para quién» sale de la audiencia (<see cref="ReglaDestinatariosOferta.Efectivos"/>).
        /// </summary>
        Task<Dictionary<int, PublicoOferta>> LeerPublicoTodasAsync(NVEntities db);

        /// <summary>El público de una oferta (sin nada si no lo tiene, no existe o no hay columnas).</summary>
        Task<PublicoOferta> LeerPublicoAsync(NVEntities db, int nOrden);

        /// <summary>
        /// Guarda la oferta (<paramref name="guardarOferta"/>) y, si <paramref name="nuevo"/> no es null y la columna Audiencia existe, escribe
        /// Audiencia y (si existe su columna) Destinatarios en UNA sentencia y en la MISMA transacción. Con null no los toca. Devuelve lo que
        /// queda en la fila.
        /// </summary>
        Task<PublicoOferta> GuardarPublicoAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, PublicoOferta nuevo);
    }

    public class RepositorioAudienciaOferta : IRepositorioAudienciaOferta
    {
        internal const string TABLA = "OfertasPermitidas";
        internal const string COLUMNA = "Audiencia";
        /// <summary>Ofertas para profesionales (Carlos 16/12/26): el «Para quién» (1 solo profesionales, 2 profesionales y público, NULL sin elegir).</summary>
        internal const string COLUMNA_DESTINATARIOS = "Destinatarios";
        internal const string SQL_PUBLICO_TODAS = "SELECT NºOrden AS NOrden, Destinatarios, Audiencia FROM dbo.OfertasPermitidas " +
            "WHERE Audiencia <> 0 OR Destinatarios IS NOT NULL";
        internal const string SQL_PUBLICO_UNA = "SELECT NºOrden AS NOrden, Destinatarios, Audiencia FROM dbo.OfertasPermitidas WHERE NºOrden = @p0";
        internal const string SQL_TODAS = "SELECT NºOrden AS NOrden, Audiencia FROM dbo.OfertasPermitidas WHERE Audiencia <> 0";
        /// <summary>Hasta 2.000 parámetros por sentencia; las ofertas generales son unas pocas centenas.</summary>
        internal const int TAMANO_LOTE = 500;

        private class FilaAudiencia
        {
            public int NOrden { get; set; }
            public byte Audiencia { get; set; }
        }

        private class FilaPublico
        {
            public int NOrden { get; set; }
            public byte? Destinatarios { get; set; }
            public byte Audiencia { get; set; }

            public PublicoOferta ComoPublico() => new PublicoOferta(ReglaDestinatariosOferta.Efectivos(Destinatarios, Audiencia), Audiencia);
        }

        public bool HayColumnaDestinatarios(NVEntities db) => HayColumna(db) && ColumnasOpcionales.Existen(db, TABLA, COLUMNA_DESTINATARIOS);

        public async Task<Dictionary<int, PublicoOferta>> LeerPublicoTodasAsync(NVEntities db)
        {
            if (!HayColumna(db))
            {
                return new Dictionary<int, PublicoOferta>();
            }
            if (!HayColumnaDestinatarios(db))
            {
                return (await LeerTodasAsync(db).ConfigureAwait(false))
                    .ToDictionary(a => a.Key, a => new PublicoOferta(ReglaDestinatariosOferta.Efectivos(null, a.Value), a.Value));
            }
            List<FilaPublico> filas = await db.Database.SqlQuery<FilaPublico>(SQL_PUBLICO_TODAS).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.NOrden).ToDictionary(g => g.Key, g => g.First().ComoPublico());
        }

        public async Task<PublicoOferta> LeerPublicoAsync(NVEntities db, int nOrden)
        {
            if (!HayColumna(db))
            {
                return PublicoOferta.Ninguno();
            }
            if (!HayColumnaDestinatarios(db))
            {
                byte audiencia = await LeerAsync(db, nOrden).ConfigureAwait(false);
                return new PublicoOferta(ReglaDestinatariosOferta.Efectivos(null, audiencia), audiencia);
            }
            FilaPublico fila = await db.Database.SqlQuery<FilaPublico>(SQL_PUBLICO_UNA, nOrden).FirstOrDefaultAsync().ConfigureAwait(false);
            return fila?.ComoPublico() ?? PublicoOferta.Ninguno();
        }

        public async Task<PublicoOferta> GuardarPublicoAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, PublicoOferta nuevo)
        {
            if (!HayColumna(db))
            {
                await guardarOferta().ConfigureAwait(false);
                return PublicoOferta.Ninguno();
            }
            if (nuevo == null)
            {
                // Cliente viejo que no manda ningún campo: ni la web ni el «Para quién» cambian.
                await guardarOferta().ConfigureAwait(false);
                return await LeerPublicoAsync(db, nOrden()).ConfigureAwait(false);
            }

            bool hayDestinatarios = HayColumnaDestinatarios(db);
            DbContextTransaction transaccion = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
            try
            {
                await guardarOferta().ConfigureAwait(false);
                // Las dos columnas en UNA sentencia: la restricción de coherencia (Audiencia 0 o igual a Destinatarios) se mira por fila.
                List<SqlParameter> parametros = new List<SqlParameter>
                {
                    new SqlParameter("@audiencia", SqlDbType.TinyInt) { Value = nuevo.Audiencia },
                    new SqlParameter("@nOrden", SqlDbType.Int) { Value = nOrden() }
                };
                string sql = "UPDATE dbo.OfertasPermitidas SET Audiencia = @audiencia";
                if (hayDestinatarios)
                {
                    sql += ", Destinatarios = @destinatarios";
                    parametros.Add(new SqlParameter("@destinatarios", SqlDbType.TinyInt) { Value = (object)nuevo.Destinatarios ?? DBNull.Value });
                }
                _ = await db.Database.ExecuteSqlCommandAsync(sql + " WHERE NºOrden = @nOrden", parametros.Cast<object>().ToArray()).ConfigureAwait(false);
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
            return hayDestinatarios
                ? new PublicoOferta(nuevo.Destinatarios, nuevo.Audiencia)
                : new PublicoOferta(ReglaDestinatariosOferta.Efectivos(null, nuevo.Audiencia), nuevo.Audiencia);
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
            // Ofertas para profesionales (16/12/26): con la columna Destinatarios, 1/2 en la web pone también el «Para quién».
            bool hayDestinatarios = HayColumnaDestinatarios(db);
            DbContextTransaction transaccion = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
            try
            {
                for (int i = 0; i < ids.Count; i += TAMANO_LOTE)
                {
                    List<int> lote = ids.Skip(i).Take(TAMANO_LOTE).ToList();
                    List<object> parametros = new List<object> { audiencia, quien };
                    parametros.AddRange(lote.Cast<object>());
                    string enLista = string.Join(", ", lote.Select((_, n) => "@p" + (n + 2)));
                    cambiadas += await db.Database.ExecuteSqlCommandAsync(SqlMarcar(hayDestinatarios, audiencia, enLista),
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

        /// <summary>
        /// La sentencia del marcado en bloque. Sin la columna Destinatarios, la de siempre. Con ella: 1/2 pone Audiencia y Destinatarios
        /// (y cuenta como cambio si cualquiera de las dos era distinta); 0 solo quita de la web.
        /// </summary>
        internal static string SqlMarcar(bool hayDestinatarios, byte audiencia, string enLista)
        {
            if (!hayDestinatarios || audiencia == AudienciasOferta.NINGUNA)
            {
                return "UPDATE dbo.OfertasPermitidas SET Audiencia = @p0, Usuario = @p1, FechaModificación = GETDATE() " +
                    "WHERE Cliente IS NULL AND Audiencia <> @p0 AND NºOrden IN (" + enLista + ")";
            }
            return "UPDATE dbo.OfertasPermitidas SET Audiencia = @p0, Destinatarios = @p0, Usuario = @p1, FechaModificación = GETDATE() " +
                "WHERE Cliente IS NULL AND Denegar = 0 AND (Audiencia <> @p0 OR Destinatarios IS NULL OR Destinatarios <> @p0) AND NºOrden IN (" + enLista + ")";
        }
    }
}
