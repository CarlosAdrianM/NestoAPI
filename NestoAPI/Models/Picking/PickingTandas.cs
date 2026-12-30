using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Caching;

namespace NestoAPI.Models.Picking
{
    /// <summary>
    /// Picking por tandas con la lista del día y «solo online» (30/12/26): el INTERRUPTOR y sus parámetros, en UN solo sitio (patrón de
    /// <see cref="HoraCortePicking"/>). Son parámetros de usuario «(defecto)» de la empresa 1:
    /// <list type="bullet">
    /// <item><see cref="CLAVE_DESDE"/> (yyyy-MM-dd): desde ese día, encendido. Sin fila, vacío, ilegible o con una fecha futura, APAGADO:
    /// todo como siempre. Se estrena el martes 05/01/2027; vaciarlo vuelve atrás (en un minuto, lo que dura la caché).</item>
    /// <item><see cref="CLAVE_TOPE"/>: unidades de producto por tanda (350 sin fila).</item>
    /// <item><see cref="CLAVE_FORMAS_ONLINE"/>: formas de venta del picking «solo online», separadas por comas (WEB y STK sin fila).</item>
    /// </list>
    /// </summary>
    public static class PickingTandas
    {
        public const string CLAVE_DESDE = "Picking.Tandas.Desde";
        public const string CLAVE_TOPE = "Picking.Tandas.TopeUnidades";
        public const string CLAVE_FORMAS_ONLINE = "Picking.Online.FormasVenta";
        public const int TOPE_POR_DEFECTO = 350;

        /// <summary>Tienda online y Amazon. Perfumes Club, Miravia y la app no entran si no se añaden en el parámetro.</summary>
        public static readonly string[] FORMAS_ONLINE_POR_DEFECTO = { Constantes.FormasVenta.TIENDA_ONLINE, Constantes.FormasVenta.AMAZON };

        private const string PREFIJO_CACHE = "PickingTandas:";
        private static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(1);
        private static readonly MemoryCache cache = MemoryCache.Default;

        /// <summary>Cómo se lee el valor crudo de una clave. Sustituible en los tests (sin BD).</summary>
        internal static Func<string, string> LectorValor { get; set; } = LeerValorDeBD;

        /// <summary>¿Está creada dbo.PickingListaDia? Sustituible en los tests.</summary>
        internal static Func<bool> HayTabla { get; set; } = () => new Infraestructure.Picking.Tandas.RepositorioPickingListaDia().TablaExiste();

        /// <summary>El interruptor en ese día. Manda el aviso al ampliar y al crear; la lista y las tandas piden además la tabla (<see cref="Activo"/>).</summary>
        public static bool Encendido(DateTime dia) => EncendidoCon(Leer(CLAVE_DESDE), dia);

        /// <summary>Lista del día, tandas y «Sale hoy»: encendido y con la tabla creada. Sin la tabla, el picking funciona como siempre.</summary>
        public static bool Activo(DateTime dia) => Encendido(dia) && HayTabla();

        public static int TopeUnidades => InterpretarTope(Leer(CLAVE_TOPE));

        public static HashSet<string> FormasVentaOnline => InterpretarFormas(Leer(CLAVE_FORMAS_ONLINE));

        internal static bool EncendidoCon(string valor, DateTime dia)
            => DateTime.TryParseExact(valor?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime desde)
                && dia.Date >= desde;

        internal static int InterpretarTope(string valor)
            => int.TryParse(valor?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int tope) && tope > 0 ? tope : TOPE_POR_DEFECTO;

        internal static HashSet<string> InterpretarFormas(string valor)
        {
            List<string> formas = (valor ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
            return new HashSet<string>(formas.Count > 0 ? formas : FORMAS_ONLINE_POR_DEFECTO.ToList(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>El valor crudo (cacheado un minuto). Nunca lanza: si no se puede leer, null (y no se cachea).</summary>
        private static string Leer(string clave)
        {
            if (cache.Get(PREFIJO_CACHE + clave) is string cacheado)
            {
                return cacheado;
            }
            try
            {
                string valor = LectorValor(clave) ?? string.Empty;
                cache.Set(PREFIJO_CACHE + clave, valor, DateTimeOffset.Now.Add(DURACION_CACHE));
                return valor;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Solo para tests: olvida lo cacheado.</summary>
        internal static void LimpiarCache()
        {
            foreach (string clave in cache.Where(c => c.Key.StartsWith(PREFIJO_CACHE)).Select(c => c.Key).ToList())
            {
                _ = cache.Remove(clave);
            }
        }

        private static string LeerValorDeBD(string clave)
        {
            using (NVEntities db = new NVEntities())
            {
                return db.ParametrosUsuario
                    .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == "(defecto)" && p.Clave == clave)
                    .Select(p => p.Valor)
                    .FirstOrDefault();
            }
        }
    }
}
