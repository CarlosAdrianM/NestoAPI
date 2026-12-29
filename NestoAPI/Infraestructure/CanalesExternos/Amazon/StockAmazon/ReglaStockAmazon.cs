using NestoAPI.Infraestructure.Kits;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>Qué es cada SKU de Amazon respecto al número de producto de Nesto.</summary>
    public enum TipoSkuAmazon
    {
        /// <summary>SKU = número de producto (lo único que sube hoy la plantilla).</summary>
        Base,
        /// <summary>«41677/2»: otro listado del MISMO producto (no es un pack).</summary>
        Duplicado,
        /// <summary>«15477x9»: un pack de N unidades (con o sin «/N» detrás).</summary>
        Pack,
        /// <summary>Logística de Amazon (canal AMAZON_EU o «FBA» en el SKU): no se toca nunca.</summary>
        Fba,
        /// <summary>No se sabe de qué producto es.</summary>
        NoReconocido,
        /// <summary>«41214+42269»: un lote de varios productos (con o sin «/N» detrás).</summary>
        Lote
    }

    /// <summary>Un producto de un lote y cuántas unidades suyas lleva cada lote.</summary>
    public class PiezaLoteAmazon
    {
        public string Producto { get; set; }
        public int Unidades { get; set; } = 1;
    }

    /// <summary>Un SKU partido en sus piezas.</summary>
    public class SkuAmazon
    {
        public string Sku { get; set; }
        public string Producto { get; set; }
        public TipoSkuAmazon Tipo { get; set; }
        /// <summary>Unidades por listado: 1 salvo en los packs.</summary>
        public int UnidadesPorPack { get; set; } = 1;
        /// <summary>El N de «/N»; 1 si no lleva.</summary>
        public int NumeroDuplicado { get; set; } = 1;
        /// <summary>Solo en los lotes: sus productos, sin repetir. Vacío en los demás.</summary>
        public List<PiezaLoteAmazon> Piezas { get; set; } = new List<PiezaLoteAmazon>();
    }

    /// <summary>
    /// LA REGLA de los SKU (pura): «producto», «producto/N», «productoxN», «productoxN/M»; «FBA» en cualquier sitio o el canal de
    /// Amazon = FBA. El producto no puede llevar «/» ni «x» (no hay ninguno así en la plantilla de hoy: 37.022 SKU, 03/12/26).
    /// Lotes (Carlos y Enrique, 29/12/26): «A+B» son varios productos. «xN» es de SU trozo («A+Bx3» = 1 de A y 3 de B); «/N» solo al final
    /// y es otro listado del mismo lote; un producto repetido suma («A+A» = 2 de A). Un trozo vacío o que no se entiende: NoReconocido.
    /// </summary>
    public static class InterpreteSkuAmazon
    {
        private static readonly Regex Patron = new Regex(@"^(?<producto>[^/xX]+?)(?:[xX](?<pack>\d+))?(?:/(?<dup>\d+))?$",
            RegexOptions.CultureInvariant);

        public static SkuAmazon Interpretar(string sku, bool canalFba = false)
        {
            string limpio = sku?.Trim() ?? string.Empty;
            var resultado = new SkuAmazon { Sku = limpio, Tipo = TipoSkuAmazon.NoReconocido };
            bool fbaEnSku = limpio.IndexOf("FBA", StringComparison.OrdinalIgnoreCase) >= 0;
            if (canalFba || fbaEnSku)
            {
                resultado.Tipo = TipoSkuAmazon.Fba;
                string sinFba = Regex.Replace(limpio, "FBA", string.Empty, RegexOptions.IgnoreCase).Trim('/', '-', ' ');
                Match m = Patron.Match(sinFba);
                resultado.Producto = m.Success ? m.Groups["producto"].Value.Trim() : null;
                return resultado;
            }
            if (limpio.Length == 0)
            {
                return resultado;
            }
            if (limpio.IndexOf('+') >= 0)
            {
                return InterpretarLote(limpio);
            }
            Match match = Patron.Match(limpio);
            if (!match.Success)
            {
                return resultado;
            }
            resultado.Producto = match.Groups["producto"].Value.Trim();
            int pack = match.Groups["pack"].Success ? int.Parse(match.Groups["pack"].Value) : 1;
            int dup = match.Groups["dup"].Success ? int.Parse(match.Groups["dup"].Value) : 1;
            if (pack < 1 || dup < 1 || resultado.Producto.Length == 0)
            {
                resultado.Producto = null;
                return resultado;
            }
            resultado.UnidadesPorPack = pack;
            resultado.NumeroDuplicado = dup;
            resultado.Tipo = pack > 1 ? TipoSkuAmazon.Pack : (match.Groups["dup"].Success ? TipoSkuAmazon.Duplicado : TipoSkuAmazon.Base);
            return resultado;
        }

        private static SkuAmazon InterpretarLote(string limpio)
        {
            var noReconocido = new SkuAmazon { Sku = limpio, Tipo = TipoSkuAmazon.NoReconocido };
            string[] trozos = limpio.Split('+');
            var piezas = new List<PiezaLoteAmazon>();
            int duplicado = 1;
            for (int i = 0; i < trozos.Length; i++)
            {
                SkuAmazon trozo = Interpretar(trozos[i]);
                bool esElUltimo = i == trozos.Length - 1;
                if (string.IsNullOrEmpty(trozo.Producto) || (!esElUltimo && trozos[i].IndexOf('/') >= 0))
                {
                    return noReconocido;
                }
                duplicado = trozo.NumeroDuplicado;
                PiezaLoteAmazon repetida = piezas.FirstOrDefault(p => string.Equals(p.Producto, trozo.Producto, StringComparison.OrdinalIgnoreCase));
                if (repetida != null)
                {
                    repetida.Unidades += trozo.UnidadesPorPack;
                }
                else
                {
                    piezas.Add(new PiezaLoteAmazon { Producto = trozo.Producto, Unidades = trozo.UnidadesPorPack });
                }
            }
            return new SkuAmazon
            {
                Sku = limpio,
                Tipo = TipoSkuAmazon.Lote,
                Producto = string.Join("+", piezas.Select(p => p.Producto)),
                NumeroDuplicado = duplicado,
                Piezas = piezas
            };
        }
    }

    /// <summary>
    /// Cómo se reparten las unidades entre los listados que venden lo mismo (el base y sus duplicados «/N», o los duplicados de un
    /// mismo pack). Decisión de Enrique (03/12/26, pasada por Carlos): «todos deben mostrar la cantidad entera… prefiero no poder servir
    /// un pedido que nos llegue que dejar de vender» → <see cref="DuplicadosCompartidos"/>, la única. (El reparto a partes iguales, que
    /// era el de por defecto del corte 2, se quitó ese día.)
    /// </summary>
    public interface IEstrategiaDuplicadosAmazon
    {
        string Nombre { get; }
        /// <summary>Una cantidad por listado, en el orden recibido (el base primero).</summary>
        IReadOnlyList<int> Repartir(int cantidad, int listados);
    }

    /// <summary>
    /// Todos los listados muestran la cantidad entera: dos pedidos a la vez pueden llevarse la misma unidad, y se acepta (Enrique 03/12/26:
    /// «ante la duda, enseñar más stock»). Vale también para los SKU antiguos con sufijo «/2», «/3»… (los recambios de Staleks).
    /// </summary>
    public class DuplicadosCompartidos : IEstrategiaDuplicadosAmazon
    {
        public string Nombre => "Compartida";

        public IReadOnlyList<int> Repartir(int cantidad, int listados)
            => Enumerable.Repeat(Math.Max(0, cantidad), Math.Max(0, listados)).ToList();
    }

    /// <summary>De dónde sale la cantidad que se mandaría.</summary>
    public enum OrigenStockAmazon
    {
        Algete,
        Tiendas,
        SinStock,
        ProductoNoExiste,
        /// <summary>Estado negativo (nulo) o ficticio: a 0.</summary>
        NoVendible
    }

    /// <summary>Un kit que contiene el producto: cuántas unidades suyas lleva y el stock del KIT (no el de sus componentes).</summary>
    public class KitQueContieneAmazon
    {
        public string Kit { get; set; }
        /// <summary>Unidades del producto dentro de cada kit.</summary>
        public int Cantidad { get; set; }
        /// <summary>Stock y pendiente de entregar del kit en cada almacén (ALG, REI, ALC), empresas 1 y 3.</summary>
        public List<ProductoDTO.StockProducto> Stocks { get; set; } = new List<ProductoDTO.StockProducto>();
    }

    /// <summary>Lo que hace falta saber de UN producto (lo carga el lector; la regla no va a la BD).</summary>
    public class EntradaStockAmazon
    {
        public string Producto { get; set; }
        public bool Existe { get; set; } = true;
        public short? Estado { get; set; }
        public bool Ficticio { get; set; }
        /// <summary>Stock y pendiente de entregar de cada almacén (ALG, REI, ALC), empresas 1 y 3.</summary>
        public List<ProductoDTO.StockProducto> Stocks { get; set; } = new List<ProductoDTO.StockProducto>();
        /// <summary>Si es un kit, sus componentes; vacío si no.</summary>
        public List<ProductoKit> Componentes { get; set; } = new List<ProductoKit>();
        /// <summary>El disponible en Algete de cada componente (<see cref="ProductoDTO.StockProducto.CantidadDisponible"/>, como la tienda).</summary>
        public Dictionary<string, int> DisponibleAlgeteComponentes { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Los kits que contienen este producto (se pueden desmontar); vacío si no está en ninguno.</summary>
        public List<KitQueContieneAmazon> KitsQueLoContienen { get; set; } = new List<KitQueContieneAmazon>();
        /// <summary>Los SKU suyos en Amazon (de envío propio y de FBA).</summary>
        public List<SkuAmazon> Skus { get; set; } = new List<SkuAmazon>();
    }

    /// <summary>Las unidades de un producto que se pueden vender en Amazon, antes de repartirlas entre sus SKU.</summary>
    public class DisponibleAmazon
    {
        public int Unidades { get; set; }
        public int DiasTramitacion { get; set; }
        public OrigenStockAmazon Origen { get; set; }
        public int DisponibleAlgete { get; set; }
        public int DisponibleEmpresa { get; set; }
        public int KitsMontables { get; set; }
        /// <summary>De <see cref="Unidades"/>, como mucho cuántas están dentro de kits ya montados.</summary>
        public int UnidadesEnKits { get; set; }
        /// <summary>Los kits montados de los que salen <see cref="UnidadesEnKits"/>.</summary>
        public List<string> KitsDesmontables { get; set; } = new List<string>();
    }

    /// <summary>Lo que se mandaría a UN SKU.</summary>
    public class CantidadSkuAmazon
    {
        public string Sku { get; set; }
        public string Producto { get; set; }
        public TipoSkuAmazon Tipo { get; set; }
        public int UnidadesPorPack { get; set; } = 1;
        /// <summary>null = no se toca (FBA, o no se sabe de qué producto es).</summary>
        public int? Cantidad { get; set; }
        public int DiasTramitacion { get; set; }
        public OrigenStockAmazon Origen { get; set; }
        /// <summary>Unidades del PRODUCTO (no packs ni lotes) contadas de dentro de kits ya montados; en un lote, las del que lo limita.</summary>
        public int UnidadesEnKits { get; set; }
        public List<string> KitsDesmontables { get; set; } = new List<string>();
    }

    /// <summary>
    /// NestoAPI#917 corte 2: LA REGLA (pura) de la cantidad y los días de tramitación de cada SKU de un producto en Amazon. Las reglas
    /// del corte 1 que siguen (docs/claude/canales-amazon.md), con la fórmula de stock que ya existe y sin repetirla:
    /// <list type="number">
    /// <item>Disponible de Algete = <see cref="ProductoDTO.CalcularCantidadDisponibleTotal"/> sobre ALG (stock − pendiente, nunca &lt; 0),
    /// sin pasar nunca del disponible de la EMPRESA (la misma función sobre ALG, REI y ALC: lo de #818); más los kits que se pueden
    /// montar con lo disponible en Algete de sus componentes (<see cref="ProductoService.CalcularKitsMontables"/>). 1 día.</item>
    /// <item>Si eso es 0 y la empresa tiene disponible (está en las tiendas): ese disponible, con 3 días.</item>
    /// <item>Nulo (estado &lt; 0), ficticio o inexistente: 0.</item>
    /// <item>Packs «xN»: las unidades entre N, hacia abajo, sin reservar nada: el suelto enseña todo su disponible y el pack de N
    /// floor(disponible / N) (Enrique 03/12/26). Duplicados «/N»: cada uno la cantidad entera (Enrique 03/12/26).</item>
    /// <item>Kits y componentes: cada uno su disponible completo, sin reservas cruzadas (el kit, su stock más los que se pueden montar;
    /// el componente, el suyo, sin restarle lo que se usaría para montar kits).</item>
    /// <item>Componentes (la regla 11 de la consulta heredada, Enrique y Carlos 29/12/26): se les suman las unidades que hay dentro de los
    /// kits YA MONTADOS, disponible del kit × cantidad por kit, de TODOS los kits que lo contienen. Del kit solo cuenta su propio stock
    /// menos lo que tiene pendiente (nunca los montables, que saldrían de este mismo componente, ni lo que haya dentro de otro kit: un solo
    /// nivel). Entran como stock del componente, así que lo que él tiene pendiente de entregar también se descuenta de ellas.</item>
    /// <item>Lotes «A+B»: el mínimo de disponible / unidades de sus productos (<see cref="CalcularLote"/>).</item>
    /// <item>FBA: no se toca (cantidad null).</item>
    /// </list>
    /// </summary>
    public class ReglaStockAmazon
    {
        public const int DIAS_TRAMITACION_ALGETE = 1;
        public const int DIAS_TRAMITACION_TIENDAS = 3;

        private readonly IEstrategiaDuplicadosAmazon estrategia;

        public ReglaStockAmazon(IEstrategiaDuplicadosAmazon estrategia = null)
        {
            this.estrategia = estrategia ?? new DuplicadosCompartidos();
        }

        public IEstrategiaDuplicadosAmazon Estrategia => estrategia;

        public static DisponibleAmazon Disponible(EntradaStockAmazon entrada)
        {
            if (entrada == null || !entrada.Existe)
            {
                return new DisponibleAmazon { DiasTramitacion = DIAS_TRAMITACION_ALGETE, Origen = OrigenStockAmazon.ProductoNoExiste };
            }
            if (entrada.Ficticio || (entrada.Estado ?? -1) < 0)
            {
                return new DisponibleAmazon { DiasTramitacion = DIAS_TRAMITACION_ALGETE, Origen = OrigenStockAmazon.NoVendible };
            }
            List<ProductoDTO.StockProducto> stocks = (entrada.Stocks ?? new List<ProductoDTO.StockProducto>()).Where(s => s != null).ToList();
            (List<ProductoDTO.StockProducto> enKits, List<string> kitsAlgete, List<string> kitsEmpresa) =
                DentroDeKitsMontados(entrada.Producto, entrada.KitsQueLoContienen);
            stocks.AddRange(enKits);
            int disponibleEmpresa = ProductoDTO.CalcularCantidadDisponibleTotal(stocks);
            int disponibleAlgete = ProductoDTO.CalcularCantidadDisponibleTotal(
                stocks.Where(s => EsAlgete(s.Almacen)));
            int montables = entrada.Componentes != null && entrada.Componentes.Count > 0
                ? ProductoService.CalcularKitsMontables(entrada.Componentes, entrada.DisponibleAlgeteComponentes)
                : 0;
            int deAlgete = Math.Min(disponibleAlgete, disponibleEmpresa) + Math.Max(0, montables);

            var disponible = new DisponibleAmazon
            {
                DisponibleAlgete = disponibleAlgete,
                DisponibleEmpresa = disponibleEmpresa,
                KitsMontables = Math.Max(0, montables)
            };
            if (deAlgete > 0)
            {
                disponible.Unidades = deAlgete;
                disponible.DiasTramitacion = DIAS_TRAMITACION_ALGETE;
                disponible.Origen = OrigenStockAmazon.Algete;
                disponible.UnidadesEnKits = Math.Min(deAlgete, enKits.Where(s => EsAlgete(s.Almacen)).Sum(s => s.Stock));
                disponible.KitsDesmontables = kitsAlgete;
            }
            else if (disponibleEmpresa > 0)
            {
                disponible.Unidades = disponibleEmpresa;
                disponible.DiasTramitacion = DIAS_TRAMITACION_TIENDAS;
                disponible.Origen = OrigenStockAmazon.Tiendas;
                disponible.UnidadesEnKits = Math.Min(disponibleEmpresa, enKits.Sum(s => s.Stock));
                disponible.KitsDesmontables = kitsEmpresa;
            }
            else
            {
                disponible.DiasTramitacion = DIAS_TRAMITACION_ALGETE;
                disponible.Origen = OrigenStockAmazon.SinStock;
            }
            return disponible;
        }

        /// <summary>
        /// Las unidades del producto que hay dentro de kits ya montados, como stock suyo: las de los kits disponibles en Algete (sin pasar del
        /// disponible del kit en la empresa, como cualquier producto) y las de los que están en las tiendas. Un kit que se contenga a sí mismo
        /// o con cantidad 0 o negativa (dato corrupto) no cuenta.
        /// </summary>
        private static (List<ProductoDTO.StockProducto> Stocks, List<string> KitsAlgete, List<string> KitsEmpresa) DentroDeKitsMontados(
            string producto, IEnumerable<KitQueContieneAmazon> kits)
        {
            var stocks = new List<ProductoDTO.StockProducto>();
            var kitsAlgete = new List<string>();
            var kitsEmpresa = new List<string>();
            foreach (KitQueContieneAmazon kit in kits ?? Enumerable.Empty<KitQueContieneAmazon>())
            {
                if (kit == null || kit.Cantidad <= 0 || string.Equals(kit.Kit?.Trim(), producto?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                List<ProductoDTO.StockProducto> delKit = (kit.Stocks ?? new List<ProductoDTO.StockProducto>()).Where(s => s != null).ToList();
                int montadosEmpresa = ProductoDTO.CalcularCantidadDisponibleTotal(delKit);
                if (montadosEmpresa <= 0)
                {
                    continue;
                }
                int montadosAlgete = Math.Min(montadosEmpresa,
                    ProductoDTO.CalcularCantidadDisponibleTotal(delKit.Where(s => EsAlgete(s.Almacen))));
                kitsEmpresa.Add(kit.Kit?.Trim());
                if (montadosAlgete > 0)
                {
                    kitsAlgete.Add(kit.Kit?.Trim());
                    stocks.Add(new ProductoDTO.StockProducto { Almacen = Constantes.Productos.ALMACEN_POR_DEFECTO, Stock = montadosAlgete * kit.Cantidad });
                }
                if (montadosEmpresa > montadosAlgete)
                {
                    // Sin almacén: en alguna tienda (solo se distingue Algete de lo demás).
                    stocks.Add(new ProductoDTO.StockProducto { Stock = (montadosEmpresa - montadosAlgete) * kit.Cantidad });
                }
            }
            return (stocks, kitsAlgete, kitsEmpresa);
        }

        /// <summary>
        /// Lotes «A+B» (Carlos y Enrique, 29/12/26): el MÍNIMO de lo disponible de cada producto entre las unidades suyas que lleva el lote,
        /// sin reservar nada para los sueltos. Con 3 días si alguno sale de las tiendas. Un producto nulo o ficticio lo deja a 0; si alguno NO
        /// EXISTE, no se sabe leer (NoReconocido, cantidad null): nunca un 0 que parezca calculado.
        /// </summary>
        public static CantidadSkuAmazon CalcularLote(SkuAmazon lote, IDictionary<string, DisponibleAmazon> disponiblePorProducto)
        {
            var resultado = new CantidadSkuAmazon
            {
                Sku = lote.Sku,
                Producto = lote.Producto,
                Tipo = TipoSkuAmazon.NoReconocido,
                DiasTramitacion = DIAS_TRAMITACION_ALGETE,
                Origen = OrigenStockAmazon.ProductoNoExiste
            };
            DisponibleAmazon elQueLimita = null;
            int cantidad = int.MaxValue;
            bool algunoDeTiendas = false;
            foreach (PiezaLoteAmazon pieza in lote.Piezas)
            {
                if (!disponiblePorProducto.TryGetValue(pieza.Producto, out DisponibleAmazon disponible)
                    || disponible.Origen == OrigenStockAmazon.ProductoNoExiste)
                {
                    return resultado;
                }
                algunoDeTiendas |= disponible.Origen == OrigenStockAmazon.Tiendas;
                int lotes = disponible.Unidades / Math.Max(1, pieza.Unidades);
                if (lotes < cantidad)
                {
                    cantidad = lotes;
                    elQueLimita = disponible;
                }
            }
            if (elQueLimita == null)
            {
                return resultado;
            }
            resultado.Tipo = TipoSkuAmazon.Lote;
            resultado.Cantidad = cantidad;
            resultado.UnidadesEnKits = elQueLimita.UnidadesEnKits;
            resultado.KitsDesmontables = elQueLimita.KitsDesmontables;
            if (cantidad == 0)
            {
                resultado.Origen = elQueLimita.Origen == OrigenStockAmazon.NoVendible ? OrigenStockAmazon.NoVendible : OrigenStockAmazon.SinStock;
            }
            else
            {
                resultado.Origen = algunoDeTiendas ? OrigenStockAmazon.Tiendas : OrigenStockAmazon.Algete;
                resultado.DiasTramitacion = algunoDeTiendas ? DIAS_TRAMITACION_TIENDAS : DIAS_TRAMITACION_ALGETE;
            }
            return resultado;
        }

        /// <summary>Una fila por SKU recibido, en su orden.</summary>
        public List<CantidadSkuAmazon> Calcular(EntradaStockAmazon entrada)
        {
            var resultado = new List<CantidadSkuAmazon>();
            if (entrada?.Skus == null || entrada.Skus.Count == 0)
            {
                return resultado;
            }
            DisponibleAmazon disponible = Disponible(entrada);
            var porSku = new Dictionary<SkuAmazon, int>();

            // Cada grupo de listados que vende lo mismo (mismas unidades por pack) se reparte las unidades: el base primero.
            foreach (IGrouping<int, SkuAmazon> grupo in entrada.Skus
                .Where(s => s.Tipo == TipoSkuAmazon.Base || s.Tipo == TipoSkuAmazon.Duplicado || s.Tipo == TipoSkuAmazon.Pack)
                .GroupBy(s => Math.Max(1, s.UnidadesPorPack)))
            {
                List<SkuAmazon> ordenados = grupo.OrderBy(s => s.NumeroDuplicado).ThenBy(s => s.Sku, StringComparer.OrdinalIgnoreCase).ToList();
                int unidadesDelGrupo = disponible.Unidades / grupo.Key;
                IReadOnlyList<int> reparto = estrategia.Repartir(unidadesDelGrupo, ordenados.Count);
                for (int i = 0; i < ordenados.Count; i++)
                {
                    porSku[ordenados[i]] = i < reparto.Count ? Math.Max(0, reparto[i]) : 0;
                }
            }

            foreach (SkuAmazon sku in entrada.Skus)
            {
                bool seCalcula = porSku.TryGetValue(sku, out int cantidad);
                resultado.Add(new CantidadSkuAmazon
                {
                    Sku = sku.Sku,
                    Producto = sku.Producto ?? entrada.Producto,
                    Tipo = sku.Tipo,
                    UnidadesPorPack = sku.UnidadesPorPack,
                    Cantidad = seCalcula ? cantidad : (int?)null,
                    DiasTramitacion = disponible.DiasTramitacion,
                    Origen = disponible.Origen,
                    UnidadesEnKits = seCalcula ? disponible.UnidadesEnKits : 0,
                    KitsDesmontables = seCalcula ? disponible.KitsDesmontables : new List<string>()
                });
            }
            return resultado;
        }

        private static bool EsAlgete(string almacen)
            => string.Equals(almacen?.Trim(), Constantes.Productos.ALMACEN_POR_DEFECTO, StringComparison.OrdinalIgnoreCase);
    }
}
