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
        NoReconocido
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
    }

    /// <summary>
    /// LA REGLA de los SKU (pura): «producto», «producto/N», «productoxN», «productoxN/M»; «FBA» en cualquier sitio o el canal de
    /// Amazon = FBA. El producto no puede llevar «/» ni «x» (no hay ninguno así en la plantilla de hoy: 37.022 SKU, 03/12/26).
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
    }

    /// <summary>
    /// Cómo se reparten las unidades entre los listados que venden lo mismo (el base y sus duplicados «/N», o los duplicados de un
    /// mismo pack). La issue lo deja «a decidir»: estrategia intercambiable, decisión abierta de Carlos.
    /// </summary>
    public interface IEstrategiaDuplicadosAmazon
    {
        string Nombre { get; }
        /// <summary>Una cantidad por listado, en el orden recibido (el base primero).</summary>
        IReadOnlyList<int> Repartir(int cantidad, int listados);
    }

    /// <summary>
    /// POR DEFECTO (la prudente, 03/12/26): las unidades se reparten entre los listados y la suma nunca pasa de lo que hay, así que la
    /// misma unidad no se puede vender dos veces. A partes iguales; el resto, uno a uno empezando por el base (con 1 unidad y dos
    /// listados: 1 y 0).
    /// </summary>
    public class DuplicadosRepartidos : IEstrategiaDuplicadosAmazon
    {
        public string Nombre => "Repartida";

        public IReadOnlyList<int> Repartir(int cantidad, int listados)
        {
            if (listados <= 0)
            {
                return new int[0];
            }
            int total = Math.Max(0, cantidad);
            int cada = total / listados;
            int resto = total % listados;
            return Enumerable.Range(0, listados).Select(i => cada + (i < resto ? 1 : 0)).ToList();
        }
    }

    /// <summary>La alternativa: todos los listados muestran la cantidad entera (se vende más deprisa, pero dos pedidos a la vez pueden
    /// llevarse la misma unidad).</summary>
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
    /// <item>Packs «xN»: las unidades entre N, hacia abajo. Duplicados «/N»: según la estrategia (por defecto, repartidas).</item>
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
            this.estrategia = estrategia ?? new DuplicadosRepartidos();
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
            }
            else if (disponibleEmpresa > 0)
            {
                disponible.Unidades = disponibleEmpresa;
                disponible.DiasTramitacion = DIAS_TRAMITACION_TIENDAS;
                disponible.Origen = OrigenStockAmazon.Tiendas;
            }
            else
            {
                disponible.DiasTramitacion = DIAS_TRAMITACION_ALGETE;
                disponible.Origen = OrigenStockAmazon.SinStock;
            }
            return disponible;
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
                    Origen = disponible.Origen
                });
            }
            return resultado;
        }

        private static bool EsAlgete(string almacen)
            => string.Equals(almacen?.Trim(), Constantes.Productos.ALMACEN_POR_DEFECTO, StringComparison.OrdinalIgnoreCase);
    }
}
