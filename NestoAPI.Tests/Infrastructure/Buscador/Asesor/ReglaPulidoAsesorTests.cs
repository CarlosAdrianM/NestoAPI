using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    [TestClass]
    public class ReglaPulidoAsesorTests
    {
        [TestMethod]
        public void Pulir_SinCambios_NoTocaNadaAunqueEmpiecePorAdemas()
        {
            Assert.AreEqual("Además, hidrata mucho.", ReglaPulidoAsesor.Pulir("Además, hidrata mucho.", "Además, hidrata mucho."));
        }

        [TestMethod]
        public void Pulir_SeQuitoLaPrimeraFrase_ElConectorInicialSobra()
        {
            Assert.AreEqual("Hidrata y deja la piel suave.",
                ReglaPulidoAsesor.Pulir("Es apto para embarazadas. Además, hidrata y deja la piel suave.", "Además, hidrata y deja la piel suave."));
        }

        [TestMethod]
        public void Pulir_FinalColgadoTrasQuitarLaPromesa_SeQuita()
        {
            Assert.AreEqual("Repara el cabello teñido.",
                ReglaPulidoAsesor.Pulir("Repara el cabello teñido, por lo que si su cabello teñido está dañado, es seguro.",
                    "Repara el cabello teñido, por lo que si su cabello teñido está dañado."));
        }

        [TestMethod]
        public void Pulir_CondicionalCompleta_NoSeToca()
        {
            string t = "Hidrata, por lo que si tiene la piel seca, le irá bien.";
            Assert.AreEqual(t, ReglaPulidoAsesor.Pulir("Otra cosa. " + t, t));
        }

        [TestMethod]
        public void Pulir_NoSeEspecificaDelanteDelAviso_NoSeDiceDosVeces()
        {
            string aviso = string.Format(ReglaFiltrosAsesor.AVISO_SIN_CONFIRMAR, "fucus");
            Assert.AreEqual("Gel reductor para masaje corporal." + aviso,
                ReglaPulidoAsesor.Pulir("x", "Gel reductor para masaje corporal. No se especifica si contiene fucus en su composición." + aviso, new[] { "fucus" }));
        }

        [TestMethod]
        public void Pulir_SinAviso_LaFraseDeNoSeEspecificaSeQueda()
        {
            string t = "Gel reductor para masaje corporal. No se especifica si contiene fucus.";
            Assert.AreEqual(t, ReglaPulidoAsesor.Pulir("x. " + t, t, new[] { "fucus" }));
        }

        [TestMethod]
        public void Aplicar_SiCambiaElNumeroDeOpciones_NoToca()
        {
            var r = new RespuestaAsesor();
            r.Opciones.Add(new OpcionAsesor { Producto = "1", PorQue = "Además, hidrata." });
            ReglaPulidoAsesor.Aplicar(r, new System.Collections.Generic.List<string>(), null);
            Assert.AreEqual("Además, hidrata.", r.Opciones[0].PorQue);
        }
    }
}
