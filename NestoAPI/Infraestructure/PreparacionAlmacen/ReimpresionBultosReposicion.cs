using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// LA REGLA (pura) de reimprimir las etiquetas de bulto de una reposición (Carlos 03/12/26, novedades 1535, 1581 y 1583: «no sale la
    /// etiqueta de bulto»). Reimprimir NUNCA crea, renumera ni borra bultos ni toca FechaLectura: solo vuelve a mandar las etiquetas que el
    /// traspaso ya tiene en ReposicionesBultos (todas o una), a la impresora del usuario o a otra de la lista. La API no puede saber si el
    /// papel ha salido (el spooler da el trabajo por impreso aunque la impresora no saque nada): por eso el mensaje lo dice.
    /// </summary>
    public static class ReglaReimpresionBultos
    {
        /// <summary>La Tabla del rastro en Modificaciones (Anterior = el número de traspaso).</summary>
        public const string TABLA_MODIFICACIONES = "ReposicionBultosReimpresos";

        /// <summary>
        /// Las filas que se reimprimen, en orden de bulto: todas o solo <paramref name="bulto"/>. 404 si el traspaso no tiene bultos o no
        /// tiene ese.
        /// </summary>
        /// <exception cref="BultosReposicionException">404 sin bultos o sin ese bulto.</exception>
        public static List<FilaBultoReposicion> Elegir(int traspaso, IEnumerable<FilaBultoReposicion> filas, int? bulto)
        {
            List<FilaBultoReposicion> todas = (filas ?? Enumerable.Empty<FilaBultoReposicion>()).Where(f => f != null).OrderBy(f => f.Bulto).ToList();
            if (todas.Count == 0)
            {
                throw new BultosReposicionException(HttpStatusCode.NotFound, $"La reposición {Numero(traspaso)} no tiene etiquetas de bulto.");
            }
            if (!bulto.HasValue)
            {
                return todas;
            }
            List<FilaBultoReposicion> una = todas.Where(f => f.Bulto == bulto.Value).ToList();
            if (una.Count == 0)
            {
                string tiene = todas.Count == 1 ? "solo tiene 1 bulto" : $"tiene {todas.Count} bultos";
                throw new BultosReposicionException(HttpStatusCode.NotFound,
                    $"La reposición {Numero(traspaso)} no tiene el bulto {bulto.Value.ToString(CultureInfo.InvariantCulture)}: {tiene}.");
            }
            return una;
        }

        /// <summary>«2 etiquetas mandadas a \\RDS2016\etiquetas2. Si no sale ninguna, revise la impresora (papel, cinta, luz roja) o elija otra y vuelva a reimprimir.»</summary>
        public static string Mensaje(int etiquetas, string impresora)
            => $"{(etiquetas == 1 ? "1 etiqueta mandada" : etiquetas.ToString(CultureInfo.InvariantCulture) + " etiquetas mandadas")} a {impresora?.Trim()}. " +
               (etiquetas == 1 ? "Si no sale" : "Si no sale ninguna") +
               ", revise la impresora (papel, cinta, luz roja) o elija otra y vuelva a reimprimir.";

        /// <summary>El 502 de una reimpresión que Windows no ha aceptado.</summary>
        public static string MensajeFallo(int traspaso, string impresora, string motivo)
            => $"No se han podido reimprimir las etiquetas de la reposición {Numero(traspaso)} en {impresora?.Trim()}: " +
               $"{motivo?.Trim().TrimEnd('.')}. Pruebe otra vez o elija otra impresora.";

        /// <summary>El 502 de quien no tiene impresora de etiquetas y no ha elegido ninguna.</summary>
        public static string MensajeSinImpresora(int traspaso, string usuario)
        {
            string sinDominio = (usuario ?? string.Empty).Substring((usuario ?? string.Empty).IndexOf('\\') + 1).Trim();
            return $"No se han podido reimprimir las etiquetas de la reposición {Numero(traspaso)}: el usuario {sinDominio} no tiene impresora " +
                   $"de etiquetas (parámetro {ServicioEtiquetasHueco.PARAMETRO_IMPRESORA}). Elija una impresora de la lista y vuelva a reimprimir.";
        }

        /// <summary>Lo que se apunta en Nuevo: qué se mandó, adónde y si Windows lo aceptó.</summary>
        public static string Rastro(string empresa, int traspaso, IEnumerable<string> codigos, string impresora, bool pedida, bool impresa, string error)
            => JsonConvert.SerializeObject(new
            {
                Empresa = empresa?.Trim(),
                Traspaso = traspaso,
                Bultos = (codigos ?? Enumerable.Empty<string>()).ToList(),
                Impresora = impresora?.Trim(),
                ImpresoraElegida = pedida,
                Impresa = impresa,
                Error = error
            });

        private static string Numero(int traspaso) => traspaso.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>El rastro de cada reimpresión en Modificaciones.</summary>
    public interface IRastroReimpresionBultos
    {
        Task Apuntar(string usuario, int traspaso, string nuevo);
    }

    public class RastroReimpresionBultosSql : IRastroReimpresionBultos
    {
        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @UsuarioRastro);";

        private readonly NVEntities db;

        public RastroReimpresionBultosSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public Task Apuntar(string usuario, int traspaso, string nuevo)
            => db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = ReglaReimpresionBultos.TABLA_MODIFICACIONES },
                new SqlParameter("@Anterior", SqlDbType.NVarChar, -1) { Value = traspaso.ToString(CultureInfo.InvariantCulture) },
                new SqlParameter("@Nuevo", SqlDbType.NVarChar, -1) { Value = (object)nuevo ?? DBNull.Value },
                new SqlParameter("@UsuarioRastro", SqlDbType.NVarChar, 50) { Value = ReposicionesBultosSql.Recortar(usuario, 50) ?? string.Empty });
    }
}
