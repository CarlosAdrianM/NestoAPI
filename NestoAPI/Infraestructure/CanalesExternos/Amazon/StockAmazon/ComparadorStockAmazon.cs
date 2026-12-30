using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>Por qué no cuadra un SKU (un único motivo, el primero que aplica en este orden).</summary>
    public enum MotivoDiferenciaStockAmazon
    {
        /// <summary>No se sabe de qué producto es: no se calcula.</summary>
        SkuNoReconocido,
        /// <summary>El SKU apunta a un producto que no existe en Nesto y Amazon tiene cantidad (se mandaría 0).</summary>
        ProductoNoExiste,
        /// <summary>Duplicado «/N» o pack «xN»: la plantilla no los lleva y su cantidad no se actualiza nunca.</summary>
        SufijoSinActualizar,
        /// <summary>A 0 (o sin cantidad) en Amazon y con unidades para vender.</summary>
        ACeroConStock,
        /// <summary>Amazon tiene más de lo que hay: se puede vender lo que no está.</summary>
        MasEnAmazonQueEnAlmacen,
        /// <summary>Amazon tiene menos de lo que hay (y algo): se vende menos de lo que se podría.</summary>
        MenosEnAmazonQueEnAlmacen
    }

    /// <summary>Un SKU de envío propio que no cuadra.</summary>
    public class DiferenciaStockAmazonDTO
    {
        public string Sku { get; set; }
        public string Producto { get; set; }
        public string Asin { get; set; }
        public string Nombre { get; set; }
        public string EstadoListado { get; set; }
        public string Tipo { get; set; }
        public int UnidadesPorPack { get; set; }
        public int? CantidadAmazon { get; set; }
        public int? CantidadCalculada { get; set; }
        public int DiasTramitacion { get; set; }
        public string Origen { get; set; }
        public string Motivo { get; set; }
        /// <summary>Unidades del producto contadas de dentro de kits ya montados (0 = ninguna) y qué kits son (29/12/26).</summary>
        public int UnidadesEnKits { get; set; }
        public List<string> KitsDesmontables { get; set; } = new List<string>();
    }

    public class ResumenStockAmazonDTO
    {
        public int Listados { get; set; }
        public int EnvioPropio { get; set; }
        /// <summary>Los de FBA: no se tocan ni se comparan.</summary>
        public int Fba { get; set; }
        public int Coinciden { get; set; }
        public int Diferencias { get; set; }
        /// <summary>Los de envío propio con 3 días (salen de las tiendas).</summary>
        public int ConTresDias { get; set; }
        /// <summary>Enrique 03/12/26: los de envío propio con sufijo «/N» (duplicados y packs duplicados, p. ej. los recambios antiguos de
        /// Staleks), a los que él pone el stock a mano; y cuántos de ellos no cuadran.</summary>
        public int ConSufijo { get; set; }
        public int ConSufijoDiferencias { get; set; }
        public Dictionary<string, int> PorMotivo { get; set; } = new Dictionary<string, int>();
    }

    /// <summary>
    /// NestoAPI#917 corte 2: LA COMPARACIÓN (pura) de lo que hay en Amazon con lo que mandaría NestoAPI. Solo los listados de envío
    /// propio; los de FBA se cuentan y no se tocan.
    /// </summary>
    public static class ComparadorStockAmazon
    {
        public static MotivoDiferenciaStockAmazon? Motivo(ListadoAmazon listado, CantidadSkuAmazon calculada)
        {
            if (calculada == null || calculada.Tipo == TipoSkuAmazon.NoReconocido || string.IsNullOrEmpty(calculada.Producto))
            {
                return MotivoDiferenciaStockAmazon.SkuNoReconocido;
            }
            int enAmazon = listado?.Cantidad ?? 0;
            int calculado = calculada.Cantidad ?? 0;
            if (calculada.Origen == OrigenStockAmazon.ProductoNoExiste)
            {
                // A 0 en Amazon y a 0 aquí: cuadra (listados viejos de productos que ya no están).
                return enAmazon > 0 ? MotivoDiferenciaStockAmazon.ProductoNoExiste : (MotivoDiferenciaStockAmazon?)null;
            }
            if (enAmazon == calculado)
            {
                return null;
            }
            if (calculada.Tipo == TipoSkuAmazon.Duplicado || calculada.Tipo == TipoSkuAmazon.Pack)
            {
                return MotivoDiferenciaStockAmazon.SufijoSinActualizar;
            }
            if (enAmazon <= 0)
            {
                return MotivoDiferenciaStockAmazon.ACeroConStock;
            }
            return enAmazon > calculado
                ? MotivoDiferenciaStockAmazon.MasEnAmazonQueEnAlmacen
                : MotivoDiferenciaStockAmazon.MenosEnAmazonQueEnAlmacen;
        }

        /// <summary>
        /// Cruza los listados con lo calculado (por SKU, sin distinguir mayúsculas). Devuelve el resumen y las diferencias, ordenadas por
        /// motivo y SKU.
        /// </summary>
        public static (ResumenStockAmazonDTO Resumen, List<DiferenciaStockAmazonDTO> Diferencias) Comparar(
            IEnumerable<ListadoAmazon> listados, IEnumerable<CantidadSkuAmazon> calculadas)
        {
            Dictionary<string, CantidadSkuAmazon> porSku = PorSku(calculadas);
            var resumen = new ResumenStockAmazonDTO();
            var diferencias = new List<DiferenciaStockAmazonDTO>();
            foreach (ListadoAmazon listado in listados ?? Enumerable.Empty<ListadoAmazon>())
            {
                if (listado == null)
                {
                    continue;
                }
                resumen.Listados++;
                porSku.TryGetValue(listado.Sku ?? string.Empty, out CantidadSkuAmazon calculada);
                if (listado.EsFba || calculada?.Tipo == TipoSkuAmazon.Fba)
                {
                    resumen.Fba++;
                    continue;
                }
                resumen.EnvioPropio++;
                if (calculada?.Cantidad > 0 && calculada.DiasTramitacion == ReglaStockAmazon.DIAS_TRAMITACION_TIENDAS)
                {
                    resumen.ConTresDias++;
                }
                MotivoDiferenciaStockAmazon? motivo = Motivo(listado, calculada);
                if (motivo == null)
                {
                    resumen.Coinciden++;
                    continue;
                }
                resumen.Diferencias++;
                string clave = motivo.Value.ToString();
                resumen.PorMotivo[clave] = (resumen.PorMotivo.TryGetValue(clave, out int n) ? n : 0) + 1;
                diferencias.Add(Fila(listado, calculada, clave));
            }
            List<DiferenciaStockAmazonDTO> conSufijo = ConSufijo(listados, calculadas);
            resumen.ConSufijo = conSufijo.Count;
            resumen.ConSufijoDiferencias = conSufijo.Count(d => d.Motivo != null);
            diferencias = diferencias
                .OrderBy(d => (int)Enum.Parse(typeof(MotivoDiferenciaStockAmazon), d.Motivo))
                .ThenBy(d => d.Sku, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return (resumen, diferencias);
        }

        /// <summary>
        /// Enrique 03/12/26: TODOS los SKU de envío propio con sufijo «/N» (cuadren o no; <c>Motivo</c> null si cuadran), para comparar con
        /// lo que él pone a mano. El SKU «producto/N» se resuelve al producto de delante de la barra (<see cref="InterpreteSkuAmazon"/>) y
        /// enseña su disponible entero, como cualquier duplicado. Ordenados por SKU.
        /// </summary>
        public static List<DiferenciaStockAmazonDTO> ConSufijo(IEnumerable<ListadoAmazon> listados, IEnumerable<CantidadSkuAmazon> calculadas)
        {
            Dictionary<string, CantidadSkuAmazon> porSku = PorSku(calculadas);
            var resultado = new List<DiferenciaStockAmazonDTO>();
            foreach (ListadoAmazon listado in listados ?? Enumerable.Empty<ListadoAmazon>())
            {
                if (listado == null || listado.EsFba || !porSku.TryGetValue(listado.Sku ?? string.Empty, out CantidadSkuAmazon calculada)
                    || calculada.Tipo == TipoSkuAmazon.Fba || calculada.Tipo == TipoSkuAmazon.NoReconocido
                    || (listado.Sku ?? string.Empty).IndexOf('/') < 0)
                {
                    continue;
                }
                resultado.Add(Fila(listado, calculada, Motivo(listado, calculada)?.ToString()));
            }
            return resultado.OrderBy(d => d.Sku, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// TODOS los listados del informe con lo que se ha calculado para cada uno, cuadren o no y también los de FBA (<c>Tipo</c> «Fba», cantidad
        /// null): de aquí sale la subida del corte 3, que tiene que poder decir por qué NO sube cada SKU.
        /// </summary>
        public static List<DiferenciaStockAmazonDTO> Todos(IEnumerable<ListadoAmazon> listados, IEnumerable<CantidadSkuAmazon> calculadas)
        {
            Dictionary<string, CantidadSkuAmazon> porSku = PorSku(calculadas);
            return (listados ?? Enumerable.Empty<ListadoAmazon>()).Where(l => l != null).Select(listado =>
            {
                porSku.TryGetValue(listado.Sku ?? string.Empty, out CantidadSkuAmazon calculada);
                bool fba = listado.EsFba || calculada?.Tipo == TipoSkuAmazon.Fba;
                DiferenciaStockAmazonDTO fila = Fila(listado, calculada, fba ? null : Motivo(listado, calculada)?.ToString());
                if (fba)
                {
                    fila.Tipo = nameof(TipoSkuAmazon.Fba);
                    fila.CantidadCalculada = null;
                }
                return fila;
            }).ToList();
        }

        private static Dictionary<string, CantidadSkuAmazon> PorSku(IEnumerable<CantidadSkuAmazon> calculadas)
        {
            var porSku = new Dictionary<string, CantidadSkuAmazon>(StringComparer.OrdinalIgnoreCase);
            foreach (CantidadSkuAmazon c in calculadas ?? Enumerable.Empty<CantidadSkuAmazon>())
            {
                if (c?.Sku != null && !porSku.ContainsKey(c.Sku))
                {
                    porSku[c.Sku] = c;
                }
            }
            return porSku;
        }

        private static DiferenciaStockAmazonDTO Fila(ListadoAmazon listado, CantidadSkuAmazon calculada, string motivo) => new DiferenciaStockAmazonDTO
        {
            Sku = listado.Sku,
            Producto = calculada?.Producto,
            Asin = listado.Asin,
            Nombre = listado.Nombre,
            EstadoListado = listado.Estado,
            Tipo = (calculada?.Tipo ?? TipoSkuAmazon.NoReconocido).ToString(),
            UnidadesPorPack = calculada?.UnidadesPorPack ?? 1,
            CantidadAmazon = listado.Cantidad,
            CantidadCalculada = calculada?.Cantidad,
            DiasTramitacion = calculada?.DiasTramitacion ?? ReglaStockAmazon.DIAS_TRAMITACION_ALGETE,
            Origen = calculada?.Origen.ToString(),
            Motivo = motivo,
            UnidadesEnKits = calculada?.UnidadesEnKits ?? 0,
            KitsDesmontables = calculada?.KitsDesmontables ?? new List<string>()
        };
    }
}
