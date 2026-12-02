using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Facturas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Carlos 02/12/26: el recálculo de líneas antes de facturar apuntaba en ELMAH «AUTO-FIX DE DESCUADRE… se reintentó la
    /// factura» varias veces al día, y casi siempre era solo el Total de la línea guardado con 2 decimales (50,64) frente a 4
    /// (50,6385). LA REGLA <see cref="ReglaDesvioLineasFactura"/>: cosmético (a la traza) si solo cambian decimales del
    /// Total/IVA/RE de línea sin mover la suma redondeada de ningún tipo de IVA; real (a ELMAH) en lo demás.
    /// </summary>
    [TestClass]
    public class ReglaDesvioLineasFacturaTests
    {
        private static LineaRecalculadaFactura Linea(int orden, decimal baseImponible, decimal totalGuardado,
            decimal porcentajeIVA = 21m, decimal porcentajeRE = 0m)
        {
            decimal iva = baseImponible * porcentajeIVA / 100m;
            decimal re = baseImponible * porcentajeRE;
            decimal total = Math.Round(baseImponible + iva + re, 4, MidpointRounding.AwayFromZero);
            return new LineaRecalculadaFactura
            {
                NumeroOrden = orden,
                Producto = "P" + orden,
                BaseImponibleActual = baseImponible,
                BaseImponibleNueva = baseImponible,
                ImporteDtoActual = 0,
                ImporteDtoNuevo = 0,
                PorcentajeIVAActual = porcentajeIVA,
                PorcentajeIVANuevo = porcentajeIVA,
                PorcentajeREActual = porcentajeRE,
                PorcentajeRENuevo = porcentajeRE,
                ImporteIVAActual = Math.Round(iva, 4, MidpointRounding.AwayFromZero),
                ImporteIVANuevo = Math.Round(iva, 4, MidpointRounding.AwayFromZero),
                ImporteREActual = Math.Round(re, 4, MidpointRounding.AwayFromZero),
                ImporteRENuevo = Math.Round(re, 4, MidpointRounding.AwayFromZero),
                TotalActual = totalGuardado,
                TotalNuevo = total
            };
        }

        /// <summary>El caso real del 02/12/26: 9 líneas al 21 %, base 381,43 y total 461,53 sin cambio.</summary>
        private static List<LineaRecalculadaFactura> CasoReal() => new List<LineaRecalculadaFactura>
        {
            Linea(1, 41.85m, 50.64m),   // 50,6385
            Linea(2, 20.92m, 25.31m),   // 25,3132
            Linea(3, 54.22m, 65.61m),   // 65,6062
            Linea(4, 72.30m, 87.48m),   // 87,4830
            Linea(5, 41.85m, 50.64m),   // 50,6385
            Linea(6, 36.15m, 43.74m),   // 43,7415
            Linea(7, 54.22m, 65.61m),   // 65,6062
            Linea(8, 41.85m, 50.64m),   // 50,6385
            Linea(9, 18.07m, 21.86m),   // 21,8647
        };

        [TestMethod]
        public void CasoReal_SoloTotalesConDosDecimales_EsCosmetico()
        {
            var lineas = CasoReal();
            CollectionAssert.AreEqual(
                new[] { 50.6385m, 25.3132m, 65.6062m, 87.4830m, 50.6385m, 43.7415m, 65.6062m, 50.6385m, 21.8647m },
                lineas.Select(l => l.TotalNuevo).ToArray(), "las cifras del caso real");
            Assert.AreEqual(381.43m, lineas.Sum(l => l.BaseImponibleNueva));
            Assert.AreEqual(461.53m, lineas.Sum(l => l.TotalActual));
            Assert.AreEqual(461.53m, Math.Round(lineas.Sum(l => l.TotalNuevo), 2, MidpointRounding.AwayFromZero));

            var desvio = ReglaDesvioLineasFactura.Clasificar(lineas);

            Assert.AreEqual(TipoDesvioLineasFactura.Cosmetico, desvio.Tipo);
            Assert.AreEqual(9, desvio.LineasQueCambian.Count);
            Assert.AreEqual(0, desvio.Motivos.Count);
        }

        [TestMethod]
        public void NadaCambia_EsNinguno()
        {
            var lineas = CasoReal();
            lineas.ForEach(l => l.TotalActual = l.TotalNuevo);

            var desvio = ReglaDesvioLineasFactura.Clasificar(lineas);

            Assert.AreEqual(TipoDesvioLineasFactura.Ninguno, desvio.Tipo);
            Assert.AreEqual(0, desvio.LineasQueCambian.Count);
        }

        [TestMethod]
        public void SoloDecimalesDelIVA_EsCosmetico()
        {
            var lineas = CasoReal();
            lineas.ForEach(l => l.TotalActual = l.TotalNuevo);
            lineas[0].ImporteIVAActual = 8.79m;   // 8,7885 guardado con 2 decimales

            Assert.AreEqual(TipoDesvioLineasFactura.Cosmetico, ReglaDesvioLineasFactura.Clasificar(lineas).Tipo);
        }

        [TestMethod]
        public void CambiaLaBaseImponible_EsReal()
        {
            var lineas = CasoReal();
            lineas[3].BaseImponibleActual = 72.31m;   // guardada sin ROUND(Bruto, 2)

            var desvio = ReglaDesvioLineasFactura.Clasificar(lineas);

            Assert.AreEqual(TipoDesvioLineasFactura.Real, desvio.Tipo);
            Assert.IsTrue(desvio.Motivos.Any(m => m.Contains("la base imponible de 1 línea")), string.Join(" / ", desvio.Motivos));
        }

        [TestMethod]
        public void CambiaElImporteDelDescuento_EsReal()
        {
            var lineas = CasoReal();
            lineas[0].ImporteDtoActual = 4.6551m;
            lineas[0].ImporteDtoNuevo = 4.66m;

            Assert.AreEqual(TipoDesvioLineasFactura.Real, ReglaDesvioLineasFactura.Clasificar(lineas).Tipo);
        }

        [TestMethod]
        public void PorcentajeDeIVAIncoherente_EsReal()
        {
            // NestoAPI#342 (pedido 921468): IVA 'G21' con PorcentajeIVA = 0.
            var linea = Linea(1, 100m, 121m);
            linea.PorcentajeIVAActual = 0m;
            linea.ImporteIVAActual = 0m;
            linea.TotalActual = 100m;

            var desvio = ReglaDesvioLineasFactura.Clasificar(new[] { linea });

            Assert.AreEqual(TipoDesvioLineasFactura.Real, desvio.Tipo);
            Assert.IsTrue(desvio.Motivos.Any(m => m.Contains("% de IVA")), string.Join(" / ", desvio.Motivos));
        }

        [TestMethod]
        public void LaSumaDeUnTipoDeIVASeMueveUnCentimo_EsReal()
        {
            // Tres líneas de base 8,27 al 21 %: 10,0067 cada una, guardadas como 10,01. Antes suman 30,03; después 30,0201 → 30,02.
            var lineas = new List<LineaRecalculadaFactura> { Linea(1, 8.27m, 10.01m), Linea(2, 8.27m, 10.01m), Linea(3, 8.27m, 10.01m) };

            var desvio = ReglaDesvioLineasFactura.Clasificar(lineas);

            Assert.AreEqual(TipoDesvioLineasFactura.Real, desvio.Tipo);
            Assert.AreEqual(1, desvio.Motivos.Count, string.Join(" / ", desvio.Motivos));
            StringAssert.Contains(desvio.Motivos[0], "IVA 21 %");
            StringAssert.Contains(desvio.Motivos[0], "30,03 a 30,02");
        }

        [TestMethod]
        public void LaSumaSeMiraPorTipoDeIVA_NoSeCompensaEntreTipos()
        {
            // Una línea al 21 % sube un céntimo al redondear y otra al 10 % baja otro: el total del pedido no se mueve, pero
            // cada tipo de IVA sí (el SP factura por tipo).
            var al21 = Linea(1, 8.27m, 10.01m);       // 10,0067 guardado como 10,01
            var al21b = Linea(2, 8.27m, 10.01m);      // el 21 %: 20,02 → 20,0134 → 20,01 (baja)
            var al10 = Linea(3, 9.05m, 9.95m, 10m);   // el 10 %: 9,95 → 9,955 → 9,96 (sube); el pedido: 29,97 → 29,9684 → 29,97
            var desvio = ReglaDesvioLineasFactura.Clasificar(new[] { al21, al21b, al10 });

            Assert.AreEqual(TipoDesvioLineasFactura.Real, desvio.Tipo);
            Assert.AreEqual(2, desvio.Motivos.Count, string.Join(" / ", desvio.Motivos));
        }

        [TestMethod]
        public void Titulo_DiceRecalculadasYNoHablaDeErrorNiReintento()
        {
            var lineas = CasoReal();
            lineas[3].BaseImponibleActual = 72.31m;
            var desvio = ReglaDesvioLineasFactura.Clasificar(lineas);

            string titulo = ReglaDesvioLineasFactura.Titulo("1  ", 931234, desvio);

            StringAssert.StartsWith(titulo, "Líneas del pedido 1/931234 recalculadas antes de facturar: ");
            StringAssert.Contains(titulo, "la base imponible");
            Assert.IsFalse(titulo.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.IsFalse(titulo.IndexOf("reintent", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [TestMethod]
        public void DetallePorLinea_SoloLasQueCambianYSoloSusColumnas()
        {
            var lineas = CasoReal();
            lineas.ForEach(l => l.TotalActual = l.TotalNuevo);
            lineas[1].TotalActual = 25.31m;

            var detalle = ReglaDesvioLineasFactura.DetallePorLinea(ReglaDesvioLineasFactura.Clasificar(lineas));

            Assert.AreEqual(1, detalle.Count);
            StringAssert.StartsWith(detalle[0], "Nº Orden 2 [P2]: Tot ");
            Assert.IsFalse(detalle[0].Contains("BI "));
        }
    }
}
