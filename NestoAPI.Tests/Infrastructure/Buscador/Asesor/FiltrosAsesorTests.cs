using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.Productos;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    /// <summary>Los filtros v4 del asesor («sin X», producto o aparato, «ya tengo el aparato» y la salud), con datos inventados.</summary>
    [TestClass]
    public class FiltrosAsesorTests
    {
        private static ProductoAsesor Producto(string referencia, string nombre, string texto, string grupo = "COS")
        {
            ProductoAsesor p = DatosPruebaAsesor.Producto(referencia, nombre, grupo: grupo);
            p.Texto = texto;
            p.Resumen["uso"] = null;
            return p;
        }

        private static CatalogoAsesor Catalogo() => DatosPruebaAsesor.Catalogo(
            Producto("1", "Crema reductora", "Con extracto de ingrediente-a y cafeína."),
            Producto("2", "Gel frío", "Lleva ingrediente-b, mentol y alcanfor."),
            Producto("3", "Crema suave", "Fórmula sin ingrediente-a ni ingrediente-b, con cafeína."),
            Producto("4", "Aparato de prueba", "Equipo para cabina.", grupo: "APA"),
            Producto("5", "Loción", "Hidrata; no contiene perfume."));

        private static IReadOnlyDictionary<string, List<string>> Familias() =>
            ReglaFiltrosAsesor.Familias(DatosPruebaAsesor.Texto(TextosAsesor.FAMILIAS_INGREDIENTES));

        [TestMethod]
        public void Preparar_SinX_QuitaLosQueLoLlevanYSuFamilia_NoLosQueDicenQueNo()
        {
            CatalogoAsesor c = Catalogo();
            JObject e = JObject.Parse("{\"busqueda\":\"crema\",\"uso\":\"casa\",\"sin\":[\"ingrediente-a\",\"\",null],\"busca\":null,\"con_aparato\":null}");
            FiltroAsesor f = ReglaFiltrosAsesor.Preparar(c, e, Familias());
            CollectionAssert.AreEqual(new[] { "ingrediente-a" }, f.Sin);
            CollectionAssert.AreEqual(new[] { false, false, true, true, true }, f.Dentro, "El 2 lleva el de su familia; el 3 dice «sin»");
            Assert.AreEqual(2, f.Quitados);
            Assert.AreEqual("casa", (string)e["uso"], "Sin «busca producto» el uso no cambia");
        }

        [TestMethod]
        public void Preparar_ProductoParaSuAparato_FueraLosAparatosYUsoCabina()
        {
            CatalogoAsesor c = Catalogo();
            JObject e = JObject.Parse("{\"busqueda\":\"gel\",\"uso\":\"casa\",\"sin\":[],\"busca\":\"producto\",\"con_aparato\":\"cavitación\"}");
            FiltroAsesor f = ReglaFiltrosAsesor.Preparar(c, e, Familias());
            CollectionAssert.AreEqual(new[] { true, true, true, false, true }, f.Dentro);
            Assert.AreEqual("cabina", (string)e["uso"]);

            JObject compra = JObject.Parse("{\"busqueda\":\"equipo\",\"uso\":null,\"sin\":[],\"busca\":\"aparato\",\"con_aparato\":null}");
            FiltroAsesor g = ReglaFiltrosAsesor.Preparar(c, compra, Familias());
            Assert.IsNull(g.Dentro, "Si compra un aparato no se quita nada");
            Assert.AreEqual(0, g.Quitados);
        }

        [TestMethod]
        public void Lexico_ConLosQueQuedan_IgualQueRehacerloSoloConEllos()
        {
            CatalogoAsesor c = Catalogo();
            bool[] dentro = { true, false, true, false, true };
            double[] conMascara = c.Lexico.Puntuar("crema con cafeína que hidrata", dentro);
            LexicoAsesor rehecho = new LexicoAsesor(new[] { c.Productos[0], c.Productos[2], c.Productos[4] });
            double[] esperado = rehecho.Puntuar("crema con cafeína que hidrata");
            CollectionAssert.AreEqual(esperado, new[] { conMascara[0], conMascara[2], conMascara[4] });
            Assert.AreEqual(0, conMascara[1]);
            Assert.AreEqual(0, conMascara[3]);
        }

        [TestMethod]
        public void Buscar_ConFiltro_LosQuitadosNoSonCandidatos()
        {
            CatalogoAsesor c = Catalogo();
            JObject e = JObject.Parse("{\"busqueda\":\"crema\",\"necesidades\":[]}");
            bool[] dentro = { false, true, true, false, true };
            ResultadoBusquedaAsesor r = BuscadorAsesor.Buscar(c, "crema", e, new[] { 1f, 0f, 0f, 0f }, new[] { 1f, 0f, 0f, 0f }, dentro);
            CollectionAssert.AreEquivalent(new[] { "2", "3", "5" }, r.Candidatos.Select(i => c.Productos[i].Producto).ToList());
            Assert.IsFalse(r.MensajeElegir.Contains("[1]"));
        }

        [TestMethod]
        public void Nota_SoloConSinX_AlFinalDelMensaje()
        {
            FiltroAsesor f = new FiltroAsesor { Sin = new List<string> { "uno", "dos" } };
            Assert.AreEqual("M\n\nNOTA uno, dos.", ReglaFiltrosAsesor.MensajeElegir("M", f, "NOTA {0}."));
            Assert.AreEqual("M", ReglaFiltrosAsesor.MensajeElegir("M", new FiltroAsesor(), "NOTA {0}."));
        }

        [TestMethod]
        public void Aplicar_LaFichaNoLoConfirma_QuitaLaFraseYAvisa_SiLoConfirma_NoToca()
        {
            CatalogoAsesor c = Catalogo();
            RespuestaAsesor r = new RespuestaAsesor
            {
                Opciones = new List<OpcionAsesor>
                {
                    new OpcionAsesor { Producto = "1", PorQue = "Reduce la celulitis, no lleva perfume según su ficha, y se trabaja con masaje." },
                    new OpcionAsesor { Producto = "5", PorQue = "Hidrata y no lleva perfume." }
                },
                SegunRespuesta = new List<SegunRespuestaAsesor> { new SegunRespuestaAsesor { Producto = "1", PorQue = "Sin perfume." } }
            };
            FiltroAsesor f = new FiltroAsesor { Sin = new List<string> { "perfumes" } };
            ReglaFiltrosAsesor.Aplicar(r, new JObject(), f, c);
            Assert.AreEqual("Reduce la celulitis, y se trabaja con masaje. (Su ficha no confirma que no lleve perfumes: mire la composición en el envase.)", r.Opciones[0].PorQue);
            Assert.AreEqual("Hidrata y no lleva perfume.", r.Opciones[1].PorQue, "Su ficha dice «no contiene perfume»");
            Assert.AreEqual(ReglaFiltrosAsesor.POR_QUE_NEUTRO + " (Su ficha no confirma que no lleve perfumes: mire la composición en el envase.)", r.SegunRespuesta[0].PorQue);
        }

        [TestMethod]
        public void Aplicar_ConCuidado_QuitaLoQueDiceDeLaSalud()
        {
            RespuestaAsesor r = new RespuestaAsesor
            {
                Opciones = new List<OpcionAsesor>
                {
                    new OpcionAsesor { Producto = "1", PorQue = "Apta para diabéticas, hidrata mucho. úsela a diario; deja la piel suave." },
                    new OpcionAsesor { Producto = "2", PorQue = "Por enfermedad, mejor no." }
                }
            };
            ReglaFiltrosAsesor.Aplicar(r, JObject.Parse("{\"cuidado\":\"diabetes\"}"), new FiltroAsesor(), Catalogo());
            Assert.AreEqual("Úsela a diario; Deja la piel suave.", r.Opciones[0].PorQue);
            Assert.AreEqual(ReglaFiltrosAsesor.POR_QUE_NEUTRO, r.Opciones[1].PorQue);

            RespuestaAsesor sinCuidado = new RespuestaAsesor { Opciones = new List<OpcionAsesor> { new OpcionAsesor { Producto = "1", PorQue = "Apta para diabéticas." } } };
            ReglaFiltrosAsesor.Aplicar(sinCuidado, new JObject(), new FiltroAsesor(), Catalogo());
            Assert.AreEqual("Apta para diabéticas.", sinCuidado.Opciones[0].PorQue);
        }

        [TestMethod]
        public void Lleva_NoCuentaLaNegacion_NiLoCorto()
        {
            Assert.IsTrue(ReglaFiltrosAsesor.Lleva(ReglaFiltrosAsesor.Plano("Con Ingrediente-Á."), "ingrediente-a"));
            Assert.IsFalse(ReglaFiltrosAsesor.Lleva("libre de ingrediente-a", "ingrediente-a"));
            Assert.IsFalse(ReglaFiltrosAsesor.Lleva("exento de ingrediente-a", "ingrediente-a"));
            Assert.IsTrue(ReglaFiltrosAsesor.Lleva("sin nada. ingrediente-a", "ingrediente-a"), "La negación de otra frase no cuenta");
            Assert.IsFalse(ReglaFiltrosAsesor.Lleva("con ab", "ab"));
        }

        [TestMethod]
        public void Importar_NotaSinMarcador_YFamiliasQueNoSonJson_SonErrores()
        {
            List<string> errores = ReglaImportacionAsesor.Validar(new PeticionImportacionAsesor
            {
                Textos = new Dictionary<string, string> { ["NOTA_SIN"] = "sin marcador", ["FAMILIAS_INGREDIENTES"] = "[1, 2]" }
            });
            Assert.AreEqual(2, errores.Count, string.Join(" | ", errores));
            List<string> bien = ReglaImportacionAsesor.Validar(new PeticionImportacionAsesor
            {
                Textos = new Dictionary<string, string> { ["NOTA_SIN"] = "Nota {0}", ["FAMILIAS_INGREDIENTES"] = "{\"a\": [\"a\", \"b\"]}" }
            });
            Assert.AreEqual(0, bien.Count, string.Join(" | ", bien));
        }

        [TestMethod]
        public async Task Servicio_SinXYProducto_NotaEnElegirSinAparatosYAvisoEnElPorQue()
        {
            IRepositorioAsesor repo = A.Fake<IRepositorioAsesor>();
            IClienteIaAsesor ia = A.Fake<IClienteIaAsesor>();
            IParametrosAsesor parametros = A.Fake<IParametrosAsesor>();
            IProveedorCatalogoAsesor catalogo = A.Fake<IProveedorCatalogoAsesor>();
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => parametros.Modelo()).Returns("gpt-4.1-mini");
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(Catalogo());
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa
            {
                Vectores = new List<float[]> { new[] { 1f, 0f, 0f, 0f }, new[] { 1f, 0f, 0f, 0f } }
            });
            void Contesta(string paso, string json) => A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba " + paso, A<string>._, A<int>._))
                .Returns(new RespuestaChatIa { Contenido = json });
            Contesta("CLASE", "{\"tipo\":\"recomendar\",\"producto\":null,\"se_puede\":false}");
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"necesidades\":[],\"uso\":null,\"cuidado\":null,\"fuera\":false,\"sin\":[\"ingrediente-b\"],\"busca\":\"producto\",\"con_aparato\":\"radiofrecuencia\"}");
            string elegir = null;
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba ELEGIR", A<string>._, A<int>._))
                .Invokes((string m, string s, string u, int t) => elegir = u)
                .Returns(new RespuestaChatIa { Contenido = "{\"opciones\":[{\"ref\":\"5\",\"por_que\":\"Hidrata la piel, sin ingrediente-b, con buena textura.\"}],\"aviso\":null}" });

            RespuestaPreguntarAsesorDTO r = await new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, _ => { })
                .PreguntarAsync(null, "crema para mi radiofrecuencia", "NUEVAVISION\\prueba", true);

            StringAssert.EndsWith(elegir, "\n\ninstrucciones de prueba NOTA_SIN ingrediente-b");
            StringAssert.Contains(elegir, "\"uso\": \"cabina\"");
            Assert.IsFalse(elegir.Contains("[4]"), "Pide un producto: el aparato no compite");
            Assert.IsFalse(elegir.Contains("[1]") || elegir.Contains("[2]"), "Llevan ingrediente-b o su familia");
            Assert.AreEqual("Hidrata la piel, con buena textura. (Su ficha no confirma que no lleve ingrediente-b: mire la composición en el envase.)", r.Opciones[0].PorQue);
            Assert.AreEqual(3, r.Detalle.Quitados);
            CollectionAssert.AreEqual(new[] { "ingrediente-b" }, r.Detalle.Sin);
        }
    }
}
