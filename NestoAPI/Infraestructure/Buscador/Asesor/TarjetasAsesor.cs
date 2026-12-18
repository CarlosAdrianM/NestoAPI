using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Productos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// EL ÚNICO sitio que pone lo que hace falta para pintar la tarjeta de un producto del asesor (respuesta de Preguntar, reto y
    /// conversaciones guardadas): el disponible (con el núcleo de GET api/Productos/Disponibles, una lectura para todos), el PVP, el tamaño
    /// y la unidad (del catálogo en memoria, sin consultas) y la foto (la de la ficha, con la caché común de <see cref="FotosProductoAlmacen"/>,
    /// todas a la vez). Nunca lanza: lo que no se puede saber se queda en null y va a ELMAH.
    /// </summary>
    public class TarjetasAsesor
    {
        private readonly Func<ILectorDisponiblesProductos> disponibles;
        private readonly IFotosProductoAlmacen fotos;
        private readonly Action<Exception> registrar;

        /// <param name="disponibles">Sin él, el disponible no se toca.</param>
        /// <param name="fotos">Sin él, sin foto.</param>
        public TarjetasAsesor(Func<ILectorDisponiblesProductos> disponibles, IFotosProductoAlmacen fotos, Action<Exception> registrar)
        {
            this.disponibles = disponibles;
            this.fotos = fotos;
            this.registrar = registrar ?? (_ => { });
        }

        /// <summary>Las referencias distintas, sin vacías.</summary>
        private static List<string> Referencias(IEnumerable<ITarjetaAsesor> tarjetas) => tarjetas
            .Select(t => t.Producto?.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        /// <param name="catalogo">Para el PVP, el tamaño y la unidad; null = no se ponen.</param>
        /// <param name="conDisponible">Leer (o volver a leer) el disponible.</param>
        /// <param name="conDatosTarjeta">Poner precio, foto, tamaño y unidad (no a los clientes de la tienda).</param>
        public async Task Completar(CatalogoAsesor catalogo, IEnumerable<ITarjetaAsesor> tarjetas, bool conDisponible, bool conDatosTarjeta)
        {
            List<ITarjetaAsesor> lista = (tarjetas ?? Enumerable.Empty<ITarjetaAsesor>()).Where(t => t != null).ToList();
            List<string> referencias = Referencias(lista);
            if (referencias.Count == 0)
            {
                return;
            }

            // La foto va a la tienda: se pregunta mientras se lee el disponible
            Task<IDictionary<string, string>> urls = conDatosTarjeta ? LeerFotos(referencias) : Task.FromResult<IDictionary<string, string>>(null);
            Dictionary<string, int?> disponible = conDisponible ? LeerDisponibles(referencias) : null;
            Dictionary<string, ProductoAsesor> fichas = conDatosTarjeta ? PorReferencia(catalogo) : null;
            IDictionary<string, string> fotosLeidas = await urls.ConfigureAwait(false);

            foreach (ITarjetaAsesor t in lista)
            {
                string referencia = t.Producto?.Trim();
                if (string.IsNullOrEmpty(referencia))
                {
                    continue;
                }
                if (disponible != null)
                {
                    t.Disponible = disponible.TryGetValue(referencia, out int? d) ? d : null;
                }
                if (!conDatosTarjeta)
                {
                    continue;
                }
                if (fichas != null && fichas.TryGetValue(referencia, out ProductoAsesor p))
                {
                    t.Precio = Precio(p.Pvp);
                    t.Tamano = p.Tamano.HasValue && p.Tamano.Value > 0 ? p.Tamano : null;
                    t.UnidadMedida = string.IsNullOrWhiteSpace(p.UnidadMedida) ? null : p.UnidadMedida.Trim();
                }
                if (fotosLeidas != null && fotosLeidas.TryGetValue(referencia, out string url))
                {
                    t.UrlFoto = string.IsNullOrWhiteSpace(url) ? null : url;
                }
            }
        }

        /// <summary>El PVP de la ficha con dos decimales; 0 o menos = no se sabe.</summary>
        internal static decimal? Precio(double pvp) => pvp > 0 && !double.IsNaN(pvp) && !double.IsInfinity(pvp)
            ? Math.Round((decimal)pvp, 2, MidpointRounding.AwayFromZero)
            : (decimal?)null;

        private static Dictionary<string, ProductoAsesor> PorReferencia(CatalogoAsesor catalogo)
        {
            Dictionary<string, ProductoAsesor> r = new Dictionary<string, ProductoAsesor>(StringComparer.OrdinalIgnoreCase);
            foreach (ProductoAsesor p in catalogo?.Productos ?? (IReadOnlyList<ProductoAsesor>)new List<ProductoAsesor>())
            {
                if (!string.IsNullOrWhiteSpace(p?.Producto) && !r.ContainsKey(p.Producto.Trim()))
                {
                    r[p.Producto.Trim()] = p;
                }
            }
            return r;
        }

        private async Task<IDictionary<string, string>> LeerFotos(List<string> referencias)
        {
            if (fotos == null)
            {
                return null;
            }
            try
            {
                return await fotos.Urls(referencias).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se han podido leer las fotos: " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>El disponible con el núcleo de GET api/Productos/Disponibles; si falla, null y la respuesta sale igual.</summary>
        private Dictionary<string, int?> LeerDisponibles(List<string> productos)
        {
            Dictionary<string, int?> r = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
            if (disponibles == null)
            {
                return r;
            }
            try
            {
                List<string> lista = ReglaDisponiblesProductos.Normalizar(productos);
                List<CantidadesStockAlmacen> filas = disponibles().Leer(lista, ReglaDisponiblesProductos.ALMACENES);
                foreach (DisponibleProductoDTO d in ReglaDisponiblesProductos.Montar(lista, ReglaDisponiblesProductos.ALMACENES, filas))
                {
                    r[d.Producto] = d.CantidadDisponibleTotal;
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se ha podido leer el disponible: " + ex.Message, ex));
            }
            return r;
        }
    }
}
