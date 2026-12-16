using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using System.Collections.Generic;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    [TestClass]
    public class ReglaNombreProveedorBancoTests
    {
        private static readonly List<ProveedorPorNombre> proveedores = new List<ProveedorPorNombre>
        {
            new ProveedorPorNombre { Numero = "1258      ", Nombre = "DECORA OFICINA DISEÑO INTEGRAL, S.L.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "1100      ", Nombre = "DECORACIONES LOUVRE PICASSO S.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "1477      ", Nombre = "UPAMA S.A. HERMANOS ARAGONESES", Estado = 0 },
            new ProveedorPorNombre { Numero = "1483      ", Nombre = "COOKADAS COCINAMOS TU REUNION S.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "20        ", Nombre = "INTERBEAUTY, S.L.", Estado = -1 },
            new ProveedorPorNombre { Numero = "21        ", Nombre = "INTERBEAUTY, S.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "30        ", Nombre = "ALDICEL MADRID, S.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "31        ", Nombre = "ALDICEL MADRID SUR, S.L.", Estado = 0 },
            new ProveedorPorNombre { Numero = "32        ", Nombre = null, Estado = 0 }
        };

        [DataTestMethod]
        [DataRow("DECORA OFICINA DISENO INTEGRAL, S.L.L.", "1258")]
        [DataRow("DECORA OFICINA DISEÑO INTEGRAL, S.L.L.", "1258")]
        [DataRow("DECORA OFICINA DISE�O INTEGRAL, S.L.L.", "1258")]
        [DataRow("UPAMA SA HERMANOS ARAGONESES", "1477")]
        [DataRow("COOKADAS COCINAMOS TU REUNIÓN, S.L.", "1483")]
        public void Buscar_ComoLoEscribeElBanco(string banco, string numero)
            => Assert.AreEqual(numero, ReglaNombreProveedorBanco.Buscar(banco, proveedores));

        [TestMethod]
        public void Buscar_Repetido_ElQueNoEstaANulo()
            => Assert.AreEqual("21", ReglaNombreProveedorBanco.Buscar("INTERBEAUTY SL", proveedores));

        [DataTestMethod]
        [DataRow("ALDICEL MADRID")] // dos posibles: ninguno
        [DataRow("DECORA")] // muy corto
        [DataRow("DECORA OFICINA CENTRAL")]
        [DataRow("���������")]
        [DataRow("")]
        [DataRow(null)]
        public void Buscar_AnteLaDuda_Ninguno(string banco)
            => Assert.AreEqual(string.Empty, ReglaNombreProveedorBanco.Buscar(banco, proveedores));
    }
}
