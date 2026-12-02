using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Una línea del pedido tal como está en la BD (Actual) y como la deja el recálculo previo a facturar (Nueva):
    /// <c>ServicioFacturas.RecalcularLineasPedido</c>. Se leen TODAS las líneas que se facturan (estado -1 a 2), cambien o no,
    /// porque la suma de los totales por tipo de IVA necesita también las que no cambian. Los importes van con 4 decimales
    /// (las columnas son money), los porcentajes de RE en fracción (0,052) como en LinPedidoVta.
    /// </summary>
    public class LineaRecalculadaFactura
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public decimal BaseImponibleActual { get; set; }
        public decimal BaseImponibleNueva { get; set; }
        public decimal ImporteDtoActual { get; set; }
        public decimal ImporteDtoNuevo { get; set; }
        public decimal PorcentajeIVAActual { get; set; }
        public decimal PorcentajeIVANuevo { get; set; }
        public decimal PorcentajeREActual { get; set; }
        public decimal PorcentajeRENuevo { get; set; }
        public decimal ImporteIVAActual { get; set; }
        public decimal ImporteIVANuevo { get; set; }
        public decimal ImporteREActual { get; set; }
        public decimal ImporteRENuevo { get; set; }
        public decimal TotalActual { get; set; }
        public decimal TotalNuevo { get; set; }
    }

    public enum TipoDesvioLineasFactura
    {
        /// <summary>Ninguna línea cambia (más de 0,0001).</summary>
        Ninguno,
        /// <summary>Solo decimales del Total, del IVA o del RE de alguna línea, sin mover nada de lo que se factura.</summary>
        Cosmetico,
        /// <summary>Cambia la base, el descuento, un porcentaje, o se mueve la suma de un tipo de IVA: esto sí se mira.</summary>
        Real
    }

    /// <summary>Resultado de <see cref="ReglaDesvioLineasFactura.Clasificar"/>.</summary>
    public class DesvioLineasFactura
    {
        public TipoDesvioLineasFactura Tipo { get; set; }
        /// <summary>Las líneas que cambian (más de 0,0001 en alguna columna).</summary>
        public List<LineaRecalculadaFactura> LineasQueCambian { get; set; } = new List<LineaRecalculadaFactura>();
        /// <summary>Por qué es real (vacío si no lo es), en frases cortas.</summary>
        public List<string> Motivos { get; set; } = new List<string>();
    }

    /// <summary>
    /// LA REGLA (pura, Carlos 02/12/26) que clasifica lo que cambia el recálculo de líneas antes de facturar
    /// (<c>ServicioFacturas.RecalcularLineasPedido</c>). El recálculo se hace siempre igual; esta regla solo decide si se
    /// apunta en ELMAH:
    /// - COSMÉTICO: solo cambian el Total y/o el ImporteIVA/ImporteRE de alguna línea por decimales (menos de un céntimo) y la
    ///   suma de los Total de cada (%IVA, %RE), redondeada a 2, no se mueve. Caso típico: el Total de la línea guardado con 2
    ///   decimales (50,64) frente a 4 (50,6385) por algún programa que redondea; ni la base, ni el IVA, ni el total del pedido
    ///   cambian. Va a la traza, no a ELMAH.
    /// - REAL: cambia la base imponible, el importe del descuento, el %IVA o el %RE de alguna línea, o un Total/IVA/RE en un
    ///   céntimo o más, o se mueve la suma redondeada de un (%IVA, %RE). Va a ELMAH con el detalle.
    /// </summary>
    public static class ReglaDesvioLineasFactura
    {
        /// <summary>La misma tolerancia que el UPDATE del recálculo.</summary>
        public const decimal TOLERANCIA_LINEA = 0.0001m;
        public const decimal UN_CENTIMO = 0.01m;

        public static bool Cambia(decimal actual, decimal nuevo) => Math.Abs(nuevo - actual) > TOLERANCIA_LINEA;

        public static bool CambiaLinea(LineaRecalculadaFactura l)
            => Cambia(l.BaseImponibleActual, l.BaseImponibleNueva)
            || Cambia(l.ImporteDtoActual, l.ImporteDtoNuevo)
            || Cambia(l.PorcentajeIVAActual, l.PorcentajeIVANuevo)
            || Cambia(l.PorcentajeREActual, l.PorcentajeRENuevo)
            || Cambia(l.ImporteIVAActual, l.ImporteIVANuevo)
            || Cambia(l.ImporteREActual, l.ImporteRENuevo)
            || Cambia(l.TotalActual, l.TotalNuevo);

        public static DesvioLineasFactura Clasificar(IEnumerable<LineaRecalculadaFactura> lineas)
        {
            var todas = (lineas ?? Enumerable.Empty<LineaRecalculadaFactura>()).Where(l => l != null).ToList();
            var resultado = new DesvioLineasFactura
            {
                LineasQueCambian = todas.Where(CambiaLinea).OrderBy(l => l.NumeroOrden).ToList()
            };
            if (!resultado.LineasQueCambian.Any())
            {
                resultado.Tipo = TipoDesvioLineasFactura.Ninguno;
                return resultado;
            }

            int ContarLineas(Func<LineaRecalculadaFactura, bool> condicion) => resultado.LineasQueCambian.Count(condicion);
            void Motivo(int cuantas, string que)
            {
                if (cuantas > 0)
                {
                    resultado.Motivos.Add($"cambia {que} de {cuantas} línea{(cuantas == 1 ? "" : "s")}");
                }
            }

            Motivo(ContarLineas(l => Cambia(l.BaseImponibleActual, l.BaseImponibleNueva)), "la base imponible");
            Motivo(ContarLineas(l => Cambia(l.ImporteDtoActual, l.ImporteDtoNuevo)), "el importe del descuento");
            Motivo(ContarLineas(l => Cambia(l.PorcentajeIVAActual, l.PorcentajeIVANuevo)), "el % de IVA");
            Motivo(ContarLineas(l => Cambia(l.PorcentajeREActual, l.PorcentajeRENuevo)), "el % de RE");
            Motivo(ContarLineas(l => Math.Abs(l.TotalNuevo - l.TotalActual) >= UN_CENTIMO
                                  || Math.Abs(l.ImporteIVANuevo - l.ImporteIVAActual) >= UN_CENTIMO
                                  || Math.Abs(l.ImporteRENuevo - l.ImporteREActual) >= UN_CENTIMO),
                "en un céntimo o más el total, el IVA o el RE");

            // La suma de los Total por (%IVA, %RE), redondeada a 2: la de antes con los porcentajes de antes y la de después
            // con los de después (si un porcentaje cambia ya es real por lo de arriba).
            var antes = todas.GroupBy(l => (l.PorcentajeIVAActual, l.PorcentajeREActual))
                .ToDictionary(g => g.Key, g => Redondear2(g.Sum(l => l.TotalActual)));
            var despues = todas.GroupBy(l => (l.PorcentajeIVANuevo, l.PorcentajeRENuevo))
                .ToDictionary(g => g.Key, g => Redondear2(g.Sum(l => l.TotalNuevo)));
            foreach (var clave in antes.Keys.Union(despues.Keys).OrderBy(k => k.Item1).ThenBy(k => k.Item2))
            {
                antes.TryGetValue(clave, out decimal sumaAntes);
                despues.TryGetValue(clave, out decimal sumaDespues);
                if (Math.Abs(sumaDespues - sumaAntes) >= UN_CENTIMO)
                {
                    resultado.Motivos.Add(string.Format(CultureInfo.GetCultureInfo("es-ES"),
                        "la suma de los totales con IVA {0:0.##} % y RE {1:0.##} % pasa de {2:N2} a {3:N2} €",
                        clave.Item1, clave.Item2 * 100m, sumaAntes, sumaDespues));
                }
            }

            resultado.Tipo = resultado.Motivos.Any() ? TipoDesvioLineasFactura.Real : TipoDesvioLineasFactura.Cosmetico;
            return resultado;
        }

        /// <summary>
        /// El título del apunte de ELMAH (solo para el REAL): «Líneas del pedido 1/931234 recalculadas antes de facturar: …».
        /// Sin hablar de error ni de reintento: no lo hay, el recálculo es preventivo.
        /// </summary>
        public static string Titulo(string empresa, int numero, DesvioLineasFactura desvio)
        {
            string motivos = desvio?.Motivos != null && desvio.Motivos.Any()
                ? string.Join("; ", desvio.Motivos)
                : "solo decimales";
            return $"Líneas del pedido {empresa?.Trim()}/{numero} recalculadas antes de facturar: {motivos}.";
        }

        /// <summary>El detalle por línea de lo que cambia («Nº Orden 3 [PROD]: BI 10,0000→10,0100 (Dif +0,0100) | …»).</summary>
        public static List<string> DetallePorLinea(DesvioLineasFactura desvio)
        {
            var lineas = new List<string>();
            foreach (var d in desvio?.LineasQueCambian ?? new List<LineaRecalculadaFactura>())
            {
                var partes = new List<string>();
                AnadirDiferencia(partes, "BI", d.BaseImponibleActual, d.BaseImponibleNueva);
                AnadirDiferencia(partes, "Dto", d.ImporteDtoActual, d.ImporteDtoNuevo);
                AnadirDiferencia(partes, "%IVA", d.PorcentajeIVAActual, d.PorcentajeIVANuevo);
                AnadirDiferencia(partes, "%RE", d.PorcentajeREActual, d.PorcentajeRENuevo);
                AnadirDiferencia(partes, "IVA", d.ImporteIVAActual, d.ImporteIVANuevo);
                AnadirDiferencia(partes, "RE", d.ImporteREActual, d.ImporteRENuevo);
                AnadirDiferencia(partes, "Tot", d.TotalActual, d.TotalNuevo);
                lineas.Add($"Nº Orden {d.NumeroOrden} [{d.Producto?.Trim()}]: " + string.Join(" | ", partes));
            }
            return lineas;
        }

        // Solo añade la columna si cambia (más de 0,00005 a 4 decimales): sin el ruido de «Dif 0,0000».
        private static void AnadirDiferencia(List<string> partes, string etiqueta, decimal actual, decimal nuevo)
        {
            decimal diferencia = nuevo - actual;
            if (Math.Abs(diferencia) < 0.00005m)
            {
                return;
            }
            partes.Add($"{etiqueta} {actual:N4}→{nuevo:N4} (Dif {diferencia:+0.0000;-0.0000;0.0000})");
        }

        // Como el ROUND de SQL Server (y el del SP de facturar): lejos del cero.
        private static decimal Redondear2(decimal valor) => Math.Round(valor, 2, MidpointRounding.AwayFromZero);
    }
}
