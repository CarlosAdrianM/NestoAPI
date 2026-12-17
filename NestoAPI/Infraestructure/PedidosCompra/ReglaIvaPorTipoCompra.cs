using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>Una línea a efectos de importes: su base (ya redondeada a 2) y sus porcentajes (0,21 = 21 %).</summary>
    public class ImporteLineaCompra
    {
        public decimal BaseImponible { get; set; }
        public decimal PorcentajeIva { get; set; }
        public decimal PorcentajeRecargo { get; set; }
    }

    /// <summary>Las bases y el IVA de un tipo de IVA (y de recargo) de la factura.</summary>
    public class ImportePorTipoIvaDTO
    {
        /// <summary>0,21 = 21 %.</summary>
        public decimal PorcentajeIva { get; set; }
        public decimal PorcentajeRecargo { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal ImporteIva { get; set; }
        public decimal ImporteRecargo { get; set; }
        public decimal Total { get; set; }
    }

    /// <summary>
    /// NestoAPI#933 (épica Nesto#660): el total de un pedido o factura de compra COMO LA FACTURA. LA REGLA (pura): se agrupan las bases por
    /// tipo de IVA y de recargo, el IVA y el recargo se redondean a 2 POR TIPO (no línea a línea ni al final) y el total es la suma de los
    /// tipos. Con un solo tipo coincide con lo de antes; con varios, sumar el IVA sin redondear de cada línea podía dar un céntimo distinto
    /// del que se contabiliza.
    /// </summary>
    public static class ReglaIvaPorTipoCompra
    {
        public static List<ImportePorTipoIvaDTO> PorTipo(IEnumerable<ImporteLineaCompra> lineas)
            => (lineas ?? Enumerable.Empty<ImporteLineaCompra>())
                .Where(l => l != null)
                .GroupBy(l => new { l.PorcentajeIva, l.PorcentajeRecargo })
                .OrderByDescending(g => g.Key.PorcentajeIva).ThenByDescending(g => g.Key.PorcentajeRecargo)
                .Select(g =>
                {
                    decimal baseTipo = RoundingHelper.DosDecimalesRound(g.Sum(l => l.BaseImponible));
                    decimal iva = RoundingHelper.DosDecimalesRound(baseTipo * g.Key.PorcentajeIva);
                    decimal recargo = RoundingHelper.DosDecimalesRound(baseTipo * g.Key.PorcentajeRecargo);
                    return new ImportePorTipoIvaDTO
                    {
                        PorcentajeIva = g.Key.PorcentajeIva,
                        PorcentajeRecargo = g.Key.PorcentajeRecargo,
                        BaseImponible = baseTipo,
                        ImporteIva = iva,
                        ImporteRecargo = recargo,
                        Total = baseTipo + iva + recargo
                    };
                })
                .ToList();

        public static decimal Total(IEnumerable<ImporteLineaCompra> lineas) => PorTipo(lineas).Sum(t => t.Total);
    }
}
