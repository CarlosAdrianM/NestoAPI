using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26): los Nº Orden de las autorizaciones GENERALES cuyo «Para quién» efectivo es «solo
    /// profesionales» (<see cref="ReglaDestinatariosOferta.Efectivos"/>: <c>Destinatarios</c>, o la audiencia de la web si no lo tiene).
    /// Como <see cref="OfertasQueAcumulanPrecioEspecial"/>: UNA lectura para todas las ofertas, cacheada 5 minutos en el proceso, y se tira
    /// al guardar una oferta. Así la validación no añade ninguna consulta por línea ni por pedido mientras ninguna oferta lleve la marca.
    /// <para>Sin las columnas (scripts sin lanzar), vacío: todo como hoy. Si no se puede leer, vacío (como hoy) y a ELMAH.</para>
    /// </summary>
    public static class OfertasSoloProfesionales
    {
        internal const string TABLA = RepositorioAudienciaOferta.TABLA;
        internal const string FILTRO_GENERALES = "Cliente IS NULL AND Denegar = 0";

        /// <summary>Con <c>Destinatarios</c> y <c>Audiencia</c>.</summary>
        internal const string SQL_CON_DESTINATARIOS = "SELECT NºOrden FROM dbo.OfertasPermitidas WHERE " + FILTRO_GENERALES +
            " AND COALESCE(Destinatarios, NULLIF(Audiencia, 0)) = 1";

        /// <summary>Solo con <c>Audiencia</c> (Scripts/OfertasPermitidas_Destinatarios.sql sin lanzar): 1 en la web implica solo profesionales.</summary>
        internal const string SQL_SOLO_AUDIENCIA = "SELECT NºOrden FROM dbo.OfertasPermitidas WHERE " + FILTRO_GENERALES + " AND Audiencia = 1";

        internal static readonly TimeSpan CADUCIDAD = TimeSpan.FromMinutes(5);
        internal static readonly TimeSpan CADUCIDAD_SI_FALLA = TimeSpan.FromMinutes(1);

        /// <summary>De dónde salen los Nº Orden (sustituible en los tests). Puede lanzar: se registra en ELMAH y cuenta como vacío.</summary>
        internal static Func<HashSet<int>> Lector = LeerDeLaBaseDeDatos;

        /// <summary>El reloj (sustituible en los tests).</summary>
        internal static Func<DateTime> Ahora = () => DateTime.Now;

        private static readonly object cerrojo = new object();
        private static HashSet<int> enCache;
        private static DateTime caducaEn = DateTime.MinValue;

        /// <summary>¿Esta fila de OfertasPermitidas es solo para profesionales? (Sin mirar si es de cliente o denegación: eso lo hace la regla.)</summary>
        public static bool EsSoloProfesionales(OfertaPermitida oferta)
            => oferta != null && Marcadas().Contains(oferta.NºOrden);

        /// <summary>Lo mismo por Nº Orden (las sugerencias de la plantilla, que no cargan la entidad).</summary>
        public static bool EsSoloProfesionales(int nOrden) => Marcadas().Contains(nOrden);

        internal static HashSet<int> Marcadas()
        {
            lock (cerrojo)
            {
                if (enCache != null && Ahora() < caducaEn)
                {
                    return enCache;
                }
            }
            HashSet<int> leidas;
            try
            {
                leidas = Lector() ?? new HashSet<int>();
            }
            catch (Exception ex)
            {
                // Sin poder leer la marca, todos cuentan como profesionales: lo de hoy. Se recuerda un minuto para no repetir la lectura
                // fallida (ni el aviso) en cada línea del pedido.
                ElmahHelper.Log(new Exception("[Ofertas solo para profesionales] No se ha podido leer el «Para quién»: " + ex.Message, ex));
                lock (cerrojo)
                {
                    enCache = new HashSet<int>();
                    caducaEn = Ahora().Add(CADUCIDAD_SI_FALLA);
                    return enCache;
                }
            }
            lock (cerrojo)
            {
                enCache = leidas;
                caducaEn = Ahora().Add(CADUCIDAD);
                return enCache;
            }
        }

        /// <summary>Tira la caché (tests, y al guardar o borrar una oferta o cambiar audiencias en bloque).</summary>
        internal static void Invalidar()
        {
            lock (cerrojo)
            {
                enCache = null;
                caducaEn = DateTime.MinValue;
            }
        }

        /// <summary>La consulta según las columnas que haya; null = ninguna (vacío, como hoy).</summary>
        internal static string Consulta(bool hayAudiencia, bool hayDestinatarios)
            => !hayAudiencia ? null : hayDestinatarios ? SQL_CON_DESTINATARIOS : SQL_SOLO_AUDIENCIA;

        private static HashSet<int> LeerDeLaBaseDeDatos()
        {
            using (NVEntities db = new NVEntities())
            {
                bool hayAudiencia = ColumnasOpcionales.Existen(db, TABLA, RepositorioAudienciaOferta.COLUMNA);
                bool hayDestinatarios = hayAudiencia && ColumnasOpcionales.Existen(db, TABLA, RepositorioAudienciaOferta.COLUMNA_DESTINATARIOS);
                string sql = Consulta(hayAudiencia, hayDestinatarios);
                return sql == null ? new HashSet<int>() : new HashSet<int>(db.Database.SqlQuery<int>(sql).ToList());
            }
        }
    }
}
