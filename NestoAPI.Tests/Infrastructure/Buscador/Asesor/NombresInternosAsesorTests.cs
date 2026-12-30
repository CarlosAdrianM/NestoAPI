using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    [TestClass]
    public class NombresInternosAsesorTests
    {
        [DataTestMethod]
        // La real (30/12/26)
        [DataRow("Además, en LO QUE SABEMOS se señala que se deben evitar aceites y cremas.", "Además, se deben evitar aceites y cremas.")]
        [DataRow("En LO QUE SABEMOS se señala que se deben evitar aceites.", "Se deben evitar aceites.")]
        [DataRow("Los avisos indican que no se use en verano.", "No se use en verano.")]
        [DataRow("Es suave. Los AVISOS también indican que irrita.", "Es suave. Irrita.")]
        [DataRow("Las fichas proporcionadas indican que es para cabina.", "Es para cabina.")]
        [DataRow("Según la información disponible, se aplica en seco.", "Se aplica en seco.")]
        [DataRow("Con la información disponible no se puede asegurar.", "No se puede asegurar.")]
        [DataRow("El aceite, según los avisos, se debe evitar.", "El aceite se debe evitar.")]
        [DataRow("Como indican los avisos, evite el sol.", "Evite el sol.")]
        [DataRow("Se deja diez minutos (LO QUE SABEMOS 3).", "Se deja diez minutos.")]
        [DataRow("No aparece en las fichas proporcionadas.", "No aparece.")]
        // La negación no se pierde
        [DataRow("En LO QUE SABEMOS no se indica que se pueda mezclar.", "No se indica que se pueda mezclar.")]
        [DataRow("Los avisos no indican que se pueda mezclar.", "No consta que se pueda mezclar.")]
        // Lo que quede suelto no parece una etiqueta
        [DataRow("LO QUE SABEMOS no menciona aceites.", "Nuestra información no menciona aceites.")]
        [DataRow("Mire los AVISOS del equipo.", "Mire los avisos del equipo.")]
        public void Quitar_LaCitaYDejaLaFraseEntera(string antes, string despues)
        {
            Assert.AreEqual(despues, ReglaNombresInternosAsesor.Quitar(antes));
            Assert.AreEqual(despues, ReglaNombresInternosAsesor.Quitar(despues), "Dos veces, lo mismo");
        }

        [DataTestMethod]
        [DataRow("La ficha del producto indica que se aplica en seco.")]
        [DataRow("Fíjese en los avisos de la etiqueta.")]
        [DataRow("Las fichas de Maderas y de Lisap indican que no se mezclen.")]
        [DataRow("No consta que se pueda usar con la mesoterapia.")]
        [DataRow("Pida a la clienta la información de sus tratamientos.")]
        [DataRow("")]
        [DataRow(null)]
        public void Quitar_NoTocaLoQueNoEsUnaCita(string texto) => Assert.AreEqual(texto, ReglaNombresInternosAsesor.Quitar(texto));

        [TestMethod]
        public void Procesar_LaRespuestaALaDudaSaleSinElNombreDelBloque()
        {
            RespuestaDudaAsesor r = ReglaDudaAsesor.Procesar(
                JObject.Parse("{\"sabe\":\"no\",\"respuesta\":\"No consta que se pueda usar. Además, en LO QUE SABEMOS se señala que se deben evitar aceites y cremas.\"}"),
                null, null, DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema")), new ResultadoDudaAsesor());
            Assert.AreEqual("No consta que se pueda usar. Además, se deben evitar aceites y cremas.", r.Respuesta);
            Assert.AreEqual("no", r.Sabe);
        }
    }
}
