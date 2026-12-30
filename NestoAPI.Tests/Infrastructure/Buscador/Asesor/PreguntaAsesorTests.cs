using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Buscador.Asesor;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    /// <summary>
    /// Lo del 30/12/26: un número o una referencia no es una pregunta («24344»), el punto por preguntar solo por preguntas de verdad y los
    /// ejemplos para el texto de fondo del buscador. Con los casos reales de los primeros días de uso.
    /// </summary>
    [TestClass]
    public class PreguntaAsesorTests
    {
        private const string MESOTERAPIA = "Se puede usar aceite corporal con la mesoterapia?";

        private IRepositorioAsesor repo;
        private IRepositorioJuegoAsesor juego;
        private IClienteIaAsesor ia;
        private IParametrosAsesor parametros;
        private IProveedorCatalogoAsesor catalogo;
        private List<Exception> errores;

        [TestInitialize]
        public void Inicializar()
        {
            repo = A.Fake<IRepositorioAsesor>();
            juego = A.Fake<IRepositorioJuegoAsesor>();
            ia = A.Fake<IClienteIaAsesor>();
            parametros = A.Fake<IParametrosAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            errores = new List<Exception>();
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema")));
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).Returns(77);
            A.CallTo(() => repo.LeerProductoAsync(A<string>._)).Returns((ProductoLeidoAsesor)null);
            A.CallTo(() => juego.TotalAsync("prueba")).Returns(12);
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, true, A<DateTime>._)).Returns(new PuntosPreguntaAsesorDTO { Ganados = 1, Total = 13 });
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, false, A<DateTime>._)).Returns(new PuntosPreguntaAsesorDTO { Ganados = 0, Total = 12 });
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa { Vectores = new List<float[]> { new float[4], new float[4] } });
        }

        private void Contesta(string paso, string json) =>
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba " + paso, A<string>._, A<int>._)).Returns(new RespuestaChatIa { Contenido = json });

        private BuscadorAsesorController Controlador(IPrincipal usuario = null) => new BuscadorAsesorController(
            () => new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, errores.Add), parametros, null, catalogo, null, null, errores.Add,
            () => new ServicioJuegoAsesor(repo, juego, catalogo, new TarjetasAsesor(null, null, null), parametros, null, errores.Add))
        {
            Request = new HttpRequestMessage(),
            Configuration = new HttpConfiguration(),
            User = usuario ?? DatosPruebaAsesor.Empleado("Almacén")
        };

        private async Task<RespuestaPreguntarAsesorDTO> Preguntar(string pregunta, Guid? charla = null, IPrincipal usuario = null) =>
            ((OkNegotiatedContentResult<RespuestaPreguntarAsesorDTO>)await Controlador(usuario).PostPreguntar(new PreguntarAsesorDTO { Charla = charla, Pregunta = pregunta })).Content;

        private void NiModeloNiMensajeNiTopes()
        {
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).MustNotHaveHappened();
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).MustNotHaveHappened();
            A.CallTo(() => repo.PreguntasHoyAsync(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, A<bool>._, A<DateTime>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------------------------------------------ A. Un código no es una pregunta

        [TestMethod]
        public void EsCodigo_UnaPalabraConCifrasOSinNingunaLetra()
        {
            foreach (string si in new[] { "24344", "  24344 ", "¿24344?", "PQ-120", "b5", "24344 24345", "600 12 34 56" })
            {
                Assert.IsTrue(ReglaCodigoAsesor.EsCodigo(si), si);
            }
            foreach (string no in new[] { null, "", "cajas", "tiendas", "reposición", "chatgpt", "¿?", "crema 24344", "¿el 39322 lleva retinol?", MESOTERAPIA })
            {
                Assert.IsFalse(ReglaCodigoAsesor.EsCodigo(no), no);
            }
        }

        [TestMethod]
        public void Referencia_SinSignosALosLados_YNullSiNoPuedeSerDeUnProducto()
        {
            Assert.AreEqual("24344", ReglaCodigoAsesor.Referencia(" ¿24344?"));
            Assert.AreEqual("PQ-120", ReglaCodigoAsesor.Referencia("PQ-120."));
            Assert.IsNull(ReglaCodigoAsesor.Referencia("24344 24345"));
            Assert.IsNull(ReglaCodigoAsesor.Referencia("1234567890123456"));
            Assert.IsNull(ReglaCodigoAsesor.Referencia(null));
        }

        [TestMethod]
        public async Task Preguntar_24344Anulado_DiceQueEstaAnulado_SinModeloMensajeNiPuntos()
        {
            A.CallTo(() => repo.LeerProductoAsync("24344")).Returns(new ProductoLeidoAsesor { Producto = "24344", Nombre = "ESMALTE ESSIE Nº597", Estado = -1 });

            RespuestaPreguntarAsesorDTO r = await Preguntar(" 24344 ");

            Assert.AreEqual("noEsPregunta", r.Tipo);
            Assert.AreEqual("El producto 24344 (ESMALTE ESSIE Nº597) está anulado.", r.Aviso);
            Assert.AreEqual("24344", r.ProductoBuscado.Producto);
            Assert.AreEqual("ESMALTE ESSIE Nº597", r.ProductoBuscado.Nombre);
            Assert.IsTrue(r.ProductoBuscado.Anulado);
            Assert.IsNull(r.Mensaje);
            Assert.AreEqual(Guid.Empty, r.Charla);
            Assert.AreEqual(0, r.Opciones.Count);
            Assert.AreEqual(0, r.Puntos.Ganados);
            Assert.AreEqual(12, r.Puntos.Total);
            Assert.AreEqual(ReglaPuntosAsesor.SIN_PUNTO_NO_ES_FRASE, r.Puntos.Motivo);
            NiModeloNiMensajeNiTopes();
        }

        [TestMethod]
        public async Task Preguntar_CodigoDeUnProductoVivo_YCodigoQueNoEsDeNadie()
        {
            A.CallTo(() => repo.LeerProductoAsync("39322")).Returns(new ProductoLeidoAsesor { Producto = "39322", Nombre = "CREMA", Estado = 0 });
            RespuestaPreguntarAsesorDTO vivo = await Preguntar("39322");
            Assert.AreEqual("39322 es el producto CREMA. Búsquelo como producto.", vivo.Aviso);
            Assert.IsFalse(vivo.ProductoBuscado.Anulado);

            RespuestaPreguntarAsesorDTO nadie = await Preguntar("99999");
            Assert.AreEqual("Esto es el asesor técnico: escriba su duda con una frase, por ejemplo \"¿Qué crema le doy a una clienta con rosácea?\".", nadie.Aviso);
            Assert.IsNull(nadie.ProductoBuscado);

            A.CallTo(() => repo.LeerProductoAsync("88888")).Throws(new Exception("BD"));
            Assert.AreEqual(ReglaNoEsPreguntaAsesor.AVISO_FRASE, (await Preguntar("88888")).Aviso);
            Assert.AreEqual(1, errores.Count, "El fallo de la lectura va a ELMAH y no al usuario");
            NiModeloNiMensajeNiTopes();
        }

        [TestMethod]
        public async Task Preguntar_CodigoConElTopeDelDiaAlcanzado_TambienContesta()
        {
            A.CallTo(() => repo.PreguntasHoyAsync(A<string>._)).Returns(500);
            Assert.AreEqual("noEsPregunta", (await Preguntar("24344")).Tipo);
        }

        [TestMethod]
        public async Task Preguntar_NumeroQueContestaALaPreguntaDelAsesor_SigueLaCharla()
        {
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "NUEVAVISION\\prueba", Mensajes = 1 });
            A.CallTo(() => repo.LeerHistorialAsync(charla)).Returns(new List<MensajeHistorialAsesor> { new MensajeHistorialAsesor { Id = 1, Pregunta = "crema antiedad", PreguntaClave = "¿Qué edad tiene la clienta?" } });
            Contesta("SIGUE", "{\"sigue\":true}");
            Contesta("CLASE", "{\"tipo\":\"recomendar\"}");
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"uso\":\"casa\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}");
            Assert.AreEqual(TiposPreguntaAsesor.RECOMENDAR, (await Preguntar("55", charla)).Tipo);

            // Sin pregunta del asesor, el número no continúa nada: y la charla sigue siendo la suya
            A.CallTo(() => repo.LeerHistorialAsync(charla)).Returns(new List<MensajeHistorialAsesor> { new MensajeHistorialAsesor { Id = 1, Pregunta = "crema antiedad" } });
            RespuestaPreguntarAsesorDTO r = await Preguntar("24344", charla);
            Assert.AreEqual("noEsPregunta", r.Tipo);
            Assert.AreEqual(charla, r.Charla);
        }

        [TestMethod]
        public async Task Preguntar_CharlaVacia_EsUnaPreguntaNueva()
        {
            Contesta("CLASE", "{\"tipo\":\"recomendar\"}");
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"uso\":\"casa\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}");
            RespuestaPreguntarAsesorDTO r = await Preguntar("crema para piel seca", Guid.Empty);
            Assert.AreNotEqual(Guid.Empty, r.Charla);
            A.CallTo(() => repo.LeerCharlaAsync(A<Guid>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_CodigoDeUnClienteDeLaTienda_SinPuntos()
        {
            A.CallTo(() => parametros.Clientes()).Returns(new ParametrosClientesAsesor { Abierto = true });
            RespuestaPreguntarAsesorDTO r = await Preguntar("24344", null, DatosPruebaAsesor.ClienteTienda());
            Assert.AreEqual("noEsPregunta", r.Tipo);
            Assert.IsNull(r.Puntos);
            NiModeloNiMensajeNiTopes();
        }

        // ------------------------------------------------------------------------------------------------ B. El punto por preguntar

        [TestMethod]
        public void MotivoNoPuntua_LosCasosRealesDeLosPrimerosDias()
        {
            foreach (string no in new[] { "cajas", "tiendas", "reposición", "chatgpt", "24344", "micropigmentación", "crema facial", "   ", null })
            {
                Assert.AreEqual(ReglaPuntosAsesor.SIN_PUNTO_NO_ES_FRASE, ReglaPuntosAsesor.MotivoNoPuntua(no, null), no);
            }
            Assert.AreEqual(ReglaPuntosAsesor.SIN_PUNTO_FUERA, ReglaPuntosAsesor.MotivoNoPuntua("escribir correctamtne", ReglaRespuestaAsesor.CORTE_FUERA));
            Assert.IsNull(ReglaPuntosAsesor.MotivoNoPuntua(MESOTERAPIA, null));
            Assert.IsNull(ReglaPuntosAsesor.MotivoNoPuntua("Estoy embarazada, ¿qué me pongo?", ReglaRespuestaAsesor.CORTE_EMBARAZO));
        }

        [TestMethod]
        public async Task Preguntar_UnaPalabra_ContestaElAsesorPeroNoSuma()
        {
            Contesta("CLASE", "{\"tipo\":\"recomendar\"}");
            Contesta("ENTENDER", "{\"busqueda\":\"cajas\",\"uso\":\"casa\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}");
            RespuestaPreguntarAsesorDTO r = await Preguntar("cajas");
            Assert.AreEqual(0, r.Puntos.Ganados);
            Assert.AreEqual("No suma punto: escriba una pregunta con al menos 15 caracteres y dos palabras.", r.Puntos.Motivo);
            A.CallTo(() => juego.PuntuarPreguntaAsync("prueba", 77, false, A<DateTime>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Preguntar_FueraDeTema_NoSuma()
        {
            Contesta("CLASE", "{\"tipo\":\"recomendar\"}");
            Contesta("ENTENDER", "{\"fuera\":true}");
            RespuestaPreguntarAsesorDTO r = await Preguntar("escribir correctamtne");
            Assert.AreEqual(0, r.Puntos.Ganados);
            Assert.AreEqual("No suma punto: no parece una pregunta de estética ni de peluquería.", r.Puntos.Motivo);
        }

        [TestMethod]
        public async Task Preguntar_DudaQueNoSabe_SiSuma()
        {
            Contesta("CLASE", "{\"tipo\":\"duda\",\"se_puede\":true}");
            Contesta("ENTENDER", "{\"busqueda\":\"aceite\"}");
            Contesta("DUDA", "{\"sabe\":\"no\",\"respuesta\":\"No consta que se pueda usar.\"}");
            RespuestaPreguntarAsesorDTO r = await Preguntar(MESOTERAPIA);
            Assert.AreEqual("duda", r.Tipo);
            Assert.AreEqual("no", r.Sabe);
            Assert.AreEqual(1, r.Puntos.Ganados);
            Assert.IsNull(r.Puntos.Motivo);
            Assert.IsFalse(JsonConvert.SerializeObject(r).Contains("MotivoSinPunto"));
        }

        // ------------------------------------------------------------------------------------------------ C. Los ejemplos

        private static MensajeJuegoAsesor Duda(int id, string pregunta, string sabe) => new MensajeJuegoAsesor
        {
            Id = id,
            Usuario = "NUEVAVISION\\otra",
            Pregunta = pregunta,
            Respuesta = JsonConvert.SerializeObject(new { Tipo = "duda", Respuesta = "Sí, sin problema.", Sabe = sabe }),
            Detalle = "{\"Corte\":null}"
        };

        [TestMethod]
        public void Ejemplos_SoloLosAptos()
        {
            Assert.IsTrue(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1)));
            Assert.IsTrue(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, opciones: "1")), "Con una opción basta: aquí no se juega");
            Assert.IsTrue(ReglaEjemplosAsesor.EsApto(Duda(1, MESOTERAPIA, "si")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(Duda(1, MESOTERAPIA, "no")), "Una que el asesor no supo no anima a preguntar");
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, continuacion: true)));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, cliente: "15191")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, detalle: "{\"Corte\":\"Fuera\"}")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, detalle: "{\"Corte\":\"Medicacion\"}")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, pregunta: "Crema para la clienta 15191")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, pregunta: "cajas")));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, pregunta: "micropigmentación")));
            Assert.IsTrue(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, pregunta: "crema " + new string('a', 84))));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(DatosJuegoAsesor.Mensaje(1, pregunta: "crema " + new string('a', 85))));
            MensajeJuegoAsesor retirado = DatosJuegoAsesor.Mensaje(1);
            retirado.AptoForzado = false;
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(retirado));
            Assert.IsFalse(ReglaEjemplosAsesor.EsApto(null));
        }

        [TestMethod]
        public void Ejemplos_SinRepetidas_YMuestraSinRepetirDentroDelMaximo()
        {
            List<string> aptas = ReglaEjemplosAsesor.Aptas(new[]
            {
                DatosJuegoAsesor.Mensaje(3, pregunta: "¿Qué crema  va bien\npara la rosácea?"),
                DatosJuegoAsesor.Mensaje(2, pregunta: "que crema va bien para la ROSACEA"),
                DatosJuegoAsesor.Mensaje(1, pregunta: "¿Qué champú va bien para la caspa?")
            });
            CollectionAssert.AreEqual(new[] { "¿Qué crema va bien para la rosácea?", "¿Qué champú va bien para la caspa?" }, aptas);

            List<string> cien = Enumerable.Range(1, 100).Select(i => "p" + i).ToList();
            List<string> a = ReglaEjemplosAsesor.Muestra(cien, 20, new Random(1));
            List<string> b = ReglaEjemplosAsesor.Muestra(cien, 20, new Random(2));
            Assert.AreEqual(20, a.Distinct().Count());
            CollectionAssert.AreNotEqual(a, b);
            Assert.AreEqual(2, ReglaEjemplosAsesor.Muestra(aptas, 20, new Random(1)).Count);
            Assert.AreEqual(20, ReglaEjemplosAsesor.Cuantos(null));
            Assert.AreEqual(1, ReglaEjemplosAsesor.Cuantos(0));
            Assert.AreEqual(50, ReglaEjemplosAsesor.Cuantos(1000));
        }

        [TestMethod]
        public async Task Ejemplos_CacheDeQuinceMinutos_YSiFallaLosQueHabia()
        {
            DateTime ahora = new DateTime(2026, 12, 30, 10, 0, 0);
            CacheEjemplosAsesor cache = new CacheEjemplosAsesor();
            ServicioEjemplosAsesor Servicio() => new ServicioEjemplosAsesor(() => juego, cache, () => ahora, new Random(1), errores.Add);
            A.CallTo(() => juego.LeerCandidatosEjemplosAsync()).Returns(new List<MensajeJuegoAsesor> { DatosJuegoAsesor.Mensaje(1) });

            Assert.AreEqual(1, (await Servicio().EjemplosAsync(20)).Ejemplos.Count);
            ahora = ahora.AddMinutes(14);
            _ = await Servicio().EjemplosAsync(20);
            A.CallTo(() => juego.LeerCandidatosEjemplosAsync()).MustHaveHappenedOnceExactly();

            A.CallTo(() => juego.LeerCandidatosEjemplosAsync()).Throws(new Exception("BD"));
            ahora = ahora.AddMinutes(1);
            Assert.AreEqual(1, (await Servicio().EjemplosAsync(20)).Ejemplos.Count, "Los que había");
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task GetEjemplos_VaciaCon200_SinPermiso_ConClienteDeLaTienda_SinTablasYSiFalla()
        {
            async Task<List<string>> Leer(IPrincipal usuario)
            {
                BuscadorAsesorController c = Controlador(usuario);
                c.Ejemplos = () => new ServicioEjemplosAsesor(() => juego, new CacheEjemplosAsesor(), null, null, errores.Add);
                return ((OkNegotiatedContentResult<EjemplosAsesorDTO>)await c.GetEjemplos()).Content.Ejemplos;
            }
            A.CallTo(() => juego.LeerCandidatosEjemplosAsync()).Returns(new List<MensajeJuegoAsesor> { DatosJuegoAsesor.Mensaje(1) });
            Assert.AreEqual(1, (await Leer(DatosPruebaAsesor.Empleado("Almacén"))).Count);
            A.CallTo(() => parametros.Clientes()).Returns(new ParametrosClientesAsesor { Abierto = true });
            Assert.AreEqual(0, (await Leer(DatosPruebaAsesor.ClienteTienda())).Count);
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Gestion);
            Assert.AreEqual(0, (await Leer(DatosPruebaAsesor.Empleado("Almacén"))).Count);

            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            A.CallTo(() => juego.LeerCandidatosEjemplosAsync()).Throws(new AsesorJuegoSinTablasException());
            Assert.AreEqual(0, (await Leer(DatosPruebaAsesor.Empleado("Almacén"))).Count);
            Assert.AreEqual(0, errores.Count, "Sin el script no es un error");
            A.CallTo(() => parametros.Modo()).Throws(new Exception("BD"));
            Assert.AreEqual(0, (await Leer(DatosPruebaAsesor.Empleado("Almacén"))).Count);
        }
    }
}
