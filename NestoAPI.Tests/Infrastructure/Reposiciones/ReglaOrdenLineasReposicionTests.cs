using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Reposiciones;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Reposiciones
{
    /// <summary>Sugerencia 1698 (Paloma): la reposición que sale de una tienda, por casa.</summary>
    [TestClass]
    public class ReglaOrdenLineasReposicionTests
    {
        private static FilaReposicionEnPreparacion Fila(string producto, string familia, string subgrupo)
        {
            return new FilaReposicionEnPreparacion { Producto = producto, Familia = familia, SubGrupo = subgrupo };
        }

        private static List<string> Orden(IEnumerable<FilaReposicionEnPreparacion> filas, bool conUbicaciones = false)
        {
            return ReglaOrdenLineasReposicion.Ordenar(filas, conUbicaciones).Select(f => f.Producto).ToList();
        }

        [TestMethod]
        public void Tienda_PorCasaYDentroPorSubgrupoYProducto()
        {
            // Como llegan de la consulta: por subgrupo y producto, las casas mezcladas
            var filas = new[]
            {
                Fila("11", "Eva Visnú", "ACE"),
                Fila("22", "Anubis", "ACE"),
                Fila("12", "Eva Visnú", "ACE"),
                Fila("23", "Anubis", "CRE"),
                Fila("13", "Eva Visnú", "CRE")
            };

            CollectionAssert.AreEqual(new[] { "22", "23", "11", "12", "13" }, Orden(filas));
        }

        [TestMethod]
        public void Tienda_LaFamiliaSinDistinguirMayusculasNiTildes()
        {
            var filas = new[]
            {
                Fila("3", "EVA VISNU", "CRE"),
                Fila("1", "eva visnú", "ACE"),
                Fila("2", "Ésika", "ACE"),
                Fila("4", "Dermo", "ACE")
            };

            CollectionAssert.AreEqual(new[] { "4", "2", "1", "3" }, Orden(filas),
                "«Ésika» entre «Dermo» y «Eva» (la tilde no la manda al final) y las dos «Eva Visnú» juntas, por subgrupo");
            Assert.AreEqual(0, ReglaOrdenLineasReposicion.CompararFamilia("Eva Visnú", "eva visnu"));
        }

        [TestMethod]
        public void Tienda_SinFamiliaAlFinal_VacioOEspaciosTambien()
        {
            var filas = new[]
            {
                Fila("1", null, "AAA"),
                Fila("2", "Zeta", "ZZZ"),
                Fila("3", "   ", "AAA"),
                Fila("4", "Alfa", "ZZZ")
            };

            CollectionAssert.AreEqual(new[] { "4", "2", "1", "3" }, Orden(filas));
        }

        [TestMethod]
        public void Tienda_DentroDeLaCasa_SubgrupoVacioPrimeroComoElOrderByDeAntes()
        {
            var filas = new[]
            {
                Fila("2", "Anubis", "ACE"),
                Fila("1", "Anubis", null),
                Fila("3", "Anubis", "ace")
            };

            CollectionAssert.AreEqual(new[] { "1", "2", "3" }, Orden(filas));
        }

        [TestMethod]
        public void ConUbicaciones_TalCualLlegan()
        {
            var filas = new[]
            {
                Fila("11", "Eva Visnú", "ACE"),
                Fila("22", "Anubis", "ACE"),
                Fila("33", null, "ACE")
            };

            CollectionAssert.AreEqual(new[] { "11", "22", "33" }, Orden(filas, conUbicaciones: true));
        }

        [TestMethod]
        public void SinFilas_ListaVacia_YNoCambiaLaDeEntrada()
        {
            Assert.AreEqual(0, ReglaOrdenLineasReposicion.Ordenar(null, false).Count);
            var filas = new List<FilaReposicionEnPreparacion> { Fila("2", "Zeta", "A"), Fila("1", "Alfa", "A") };

            _ = ReglaOrdenLineasReposicion.Ordenar(filas, false);

            Assert.AreEqual("2", filas[0].Producto);
        }
    }
}
