using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.Encuestas;
using NestoAPI.Infraestructure.Calidad.Tablero;
using System;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>
    /// El color de cada nota (Carlos 16/12/26): Mal rojo, Regular naranja, Bien azul, Excelente verde y el gris solo sin nota. Contraste AA (4,5:1)
    /// de la letra blanca sobre el intenso y del texto sobre el fondo suave.
    /// </summary>
    [TestClass]
    public class ColoresNotaKpiTests
    {
        private const double AA = 4.5;

        [TestMethod]
        public void De_CadaNotaSuColor_YElGrisSoloSinNota()
        {
            Assert.AreSame(ColoresNotaKpi.Mal, ColoresNotaKpi.De(NotaKpi.POOR));
            Assert.AreSame(ColoresNotaKpi.Regular, ColoresNotaKpi.De(NotaKpi.FAIR));
            Assert.AreSame(ColoresNotaKpi.Bien, ColoresNotaKpi.De(NotaKpi.GOOD));
            Assert.AreSame(ColoresNotaKpi.Excelente, ColoresNotaKpi.De(NotaKpi.FANTASTIC));
            Assert.AreSame(ColoresNotaKpi.SinNota, ColoresNotaKpi.De((NotaKpi?)null));
            Assert.AreEqual("#C62828", ColoresNotaKpi.Mal.Intenso, "La peor, roja");
            Assert.AreEqual("#2E7D32", ColoresNotaKpi.Excelente.Intenso, "La mejor, verde");
            Assert.AreEqual("#1565C0", ColoresNotaKpi.Bien.Intenso, "Bien, azul");
            Assert.AreEqual(5, ColoresNotaKpi.Todos.Select(c => c.Intenso).Distinct().Count(), "Cinco colores distintos");
        }

        [TestMethod]
        public void De_LaEncuestaEsLaMismaEscala()
        {
            Assert.AreSame(ColoresNotaKpi.Mal, ColoresNotaKpi.De(NotaEncuesta.Mal));
            Assert.AreSame(ColoresNotaKpi.Regular, ColoresNotaKpi.De(NotaEncuesta.Regular));
            Assert.AreSame(ColoresNotaKpi.Bien, ColoresNotaKpi.De(NotaEncuesta.Bien));
            Assert.AreSame(ColoresNotaKpi.Excelente, ColoresNotaKpi.De(NotaEncuesta.Excelente));
        }

        [TestMethod]
        public void Contraste_BlancoSobreIntenso_yTextoSobreSuave_AlMenosAA()
        {
            foreach (ColorNotaKpi c in ColoresNotaKpi.Todos)
            {
                double intenso = Contraste(ColoresNotaKpi.BLANCO, c.Intenso);
                double suave = Contraste(c.Texto, c.Fondo);
                Assert.IsTrue(intenso >= AA, $"Blanco sobre {c.Intenso}: {intenso:0.00}");
                Assert.IsTrue(suave >= AA, $"{c.Texto} sobre {c.Fondo}: {suave:0.00}");
            }
        }

        [TestMethod]
        public void Contraste_ElNaranjaDePartidaNoLlegabaConHolgura()
        {
            // #C75300 da 4,5009: justo en el límite. Por eso el naranja es #BF5000 (4,8).
            Assert.IsTrue(Contraste("#FFFFFF", "#C75300") < 4.51);
            Assert.IsTrue(Contraste("#FFFFFF", ColoresNotaKpi.REGULAR_INTENSO) > 4.7);
        }

        [TestMethod]
        public void Etiqueta_LlevaElTextoYElColorSuave()
        {
            string html = ColoresNotaKpi.EtiquetaHtml(NotaKpi.POOR, "Mal");

            StringAssert.Contains(html, $"background-color:{ColoresNotaKpi.MAL_FONDO};color:{ColoresNotaKpi.MAL_TEXTO};");
            StringAssert.EndsWith(html, ">Mal</span>");
        }

        /// <summary>WCAG 2.x: (L1 + 0,05) / (L2 + 0,05) con la luminancia relativa.</summary>
        internal static double Contraste(string a, string b)
        {
            double la = Luminancia(a);
            double lb = Luminancia(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static double Luminancia(string hex)
        {
            string h = hex.TrimStart('#');
            double[] c = new[] { 0, 2, 4 }.Select(i => int.Parse(h.Substring(i, 2), NumberStyles.HexNumber) / 255.0)
                .Select(v => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).ToArray();
            return (0.2126 * c[0]) + (0.7152 * c[1]) + (0.0722 * c[2]);
        }
    }
}
