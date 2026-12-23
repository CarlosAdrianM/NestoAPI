using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Clientes;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>Incidencia 1762: ficha con país ES y dirección en Berlín (CP 13156) no se podía modificar.</summary>
    [TestClass]
    public class ReglaPaisDireccionTests
    {
        [TestMethod]
        public void PaisDireccion_SiViene_MandaSobreElDeLaFicha()
        {
            Assert.AreEqual("DE", ReglaPaisDireccion.Decidir("de ", "ES"));
        }

        [TestMethod]
        public void PaisDireccion_SiNoViene_ElDeLaFichaComoSiempre()
        {
            Assert.AreEqual("ES", ReglaPaisDireccion.Decidir(null, "ES  "));
            Assert.AreEqual("PT", ReglaPaisDireccion.Decidir("  ", "PT"));
            Assert.IsNull(ReglaPaisDireccion.Decidir(null, null));
        }
    }
}
