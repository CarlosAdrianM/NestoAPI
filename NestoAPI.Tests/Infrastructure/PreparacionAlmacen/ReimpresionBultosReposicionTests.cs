using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models.PreparacionAlmacen;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    // Carlos 03/12/26 (novedades 1535, 1581 y 1583): reimprimir las etiquetas de bulto de una reposición, todas o una, en la
    // impresora del usuario o en otra, sin crear ni renumerar bultos, y con rastro en Modificaciones.
    [TestClass]
    public class ReimpresionBultosReposicionTests
    {
        private const string DEL_USUARIO = "\\\\RDS2016\\Alcobendas - Zebra";
        private const string ALGETE = "\\\\RDS2016\\etiquetas2";

        private IRepositorioBultosReposicion repositorio;
        private ILectorParametrosUsuario parametros;
        private IImpresoraEtiquetasAlmacen impresora;
        private IRastroReimpresionBultos rastro;
        private ServicioBultosReposicion servicio;
        private List<(string Impresora, TrabajoEtiquetas Trabajo)> impresos;
        private List<(string Usuario, int Traspaso, string Nuevo)> apuntes;

        [TestInitialize]
        public void Inicializar()
        {
            // Estricto: si el servicio llamara a Reemplazar (crear, renumerar o borrar bultos) la prueba revienta
            repositorio = A.Fake<IRepositorioBultosReposicion>(o => o.Strict());
            A.CallTo(() => repositorio.ExisteTabla()).Returns(true);
            A.CallTo(() => repositorio.LeerOrigenDestino("1", 81797)).Returns(new OrigenDestinoReposicion { Origen = "ALC", Destino = "ALG" });
            A.CallTo(() => repositorio.Leer("1", 81797)).Returns(new List<FilaBultoReposicion>
            {
                new FilaBultoReposicion { Traspaso = 81797, Bulto = 2, Total = 3, Codigo = "R81797-2", FechaLectura = new DateTime(2026, 12, 3, 10, 0, 0) },
                new FilaBultoReposicion { Traspaso = 81797, Bulto = 1, Total = 3, Codigo = "R81797-1" },
                new FilaBultoReposicion { Traspaso = 81797, Bulto = 3, Total = 3, Codigo = "R81797-3" }
            });
            parametros = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => parametros.LeerParametro("1", "Paloma", ServicioEtiquetasHueco.PARAMETRO_IMPRESORA)).Returns(DEL_USUARIO);
            impresora = A.Fake<IImpresoraEtiquetasAlmacen>();
            impresos = new List<(string, TrabajoEtiquetas)>();
            A.CallTo(() => impresora.Imprimir(A<string>._, A<TrabajoEtiquetas>._)).Invokes((string i, TrabajoEtiquetas t) => impresos.Add((i, t)));
            rastro = A.Fake<IRastroReimpresionBultos>();
            apuntes = new List<(string, int, string)>();
            A.CallTo(() => rastro.Apuntar(A<string>._, A<int>._, A<string>._)).Invokes((string u, int t, string n) => apuntes.Add((u, t, n)));
            servicio = new ServicioBultosReposicion(repositorio, parametros, impresora, rastro: rastro);
        }

        // ---------------------------------------------------------------- la regla

        [TestMethod]
        public void Elegir_SinBulto_TodasPorOrden()
        {
            List<FilaBultoReposicion> filas = ReglaReimpresionBultos.Elegir(81797, new[]
            {
                new FilaBultoReposicion { Bulto = 2, Codigo = "R81797-2" }, null, new FilaBultoReposicion { Bulto = 1, Codigo = "R81797-1" }
            }, null);

            CollectionAssert.AreEqual(new[] { "R81797-1", "R81797-2" }, filas.Select(f => f.Codigo).ToArray());
        }

        [TestMethod]
        public void Elegir_SinFilas_404()
        {
            BultosReposicionException ex = Assert.ThrowsException<BultosReposicionException>(() => ReglaReimpresionBultos.Elegir(81797, null, null));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual("La reposición 81797 no tiene etiquetas de bulto.", ex.Message);
        }

        [DataTestMethod]
        [DataRow(4, "La reposición 81797 no tiene el bulto 4: tiene 2 bultos.")]
        [DataRow(0, "La reposición 81797 no tiene el bulto 0: tiene 2 bultos.")]
        public void Elegir_BultoQueNoTiene_404(int bulto, string mensaje)
        {
            BultosReposicionException ex = Assert.ThrowsException<BultosReposicionException>(() => ReglaReimpresionBultos.Elegir(81797, new[]
            {
                new FilaBultoReposicion { Bulto = 1, Codigo = "R81797-1" }, new FilaBultoReposicion { Bulto = 2, Codigo = "R81797-2" }
            }, bulto));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual(mensaje, ex.Message);
        }

        [TestMethod]
        public void Mensaje_DiceAdondeSeHaMandadoYQueHacerSiNoSale()
        {
            Assert.AreEqual("1 etiqueta mandada a \\\\RDS2016\\etiquetas2. Si no sale, revise la impresora (papel, cinta, luz roja) " +
                "o elija otra y vuelva a reimprimir.", ReglaReimpresionBultos.Mensaje(1, ALGETE));
            Assert.AreEqual("3 etiquetas mandadas a \\\\RDS2016\\etiquetas2. Si no sale ninguna, revise la impresora (papel, cinta, luz roja) " +
                "o elija otra y vuelva a reimprimir.", ReglaReimpresionBultos.Mensaje(3, ALGETE));
        }

        // ---------------------------------------------------------------- el servicio

        [TestMethod]
        public async Task Reimprimir_SinPeticion_TodasEnLaDelUsuarioComoSiempre()
        {
            ResultadoBultosReposicionDTO resultado = await servicio.Reimprimir("1", 81797, "NUEVAVISION\\Paloma");

            Assert.AreEqual(DEL_USUARIO, impresos.Single().Impresora);
            StringAssert.Contains(impresos.Single().Trabajo.Zpl, "^FDR81797-1^FS");
            StringAssert.Contains(impresos.Single().Trabajo.Zpl, "^FDR81797-3^FS");
            CollectionAssert.AreEqual(new[] { "R81797-1", "R81797-2", "R81797-3" }, resultado.Bultos.Select(b => b.Codigo).ToArray());
            Assert.AreEqual(DEL_USUARIO, resultado.Impresora);
            StringAssert.StartsWith(resultado.Mensaje, "3 etiquetas mandadas a ");
        }

        [TestMethod]
        public async Task Reimprimir_UnBulto_SoloEseConSuNumeroYSuTotalDeSiempre()
        {
            ResultadoBultosReposicionDTO resultado = await servicio.Reimprimir("1", 81797, "Paloma", new ReimprimirBultosReposicionDTO { Bulto = 2 });

            TrabajoEtiquetas trabajo = impresos.Single().Trabajo;
            StringAssert.Contains(trabajo.Zpl, "^FDR81797-2^FS");
            Assert.IsFalse(trabajo.Zpl.Contains("R81797-1") || trabajo.Zpl.Contains("R81797-3"));
            StringAssert.Contains(trabajo.Epl, "\"81797 - bulto 2/3\"");
            Assert.AreEqual("R81797-2", resultado.Bultos.Single().Codigo);
            Assert.AreEqual(3, resultado.Bultos.Single().Total);
        }

        /// <summary>
        /// Regresión: reimprimir un bulto ya leído al recibir no lo «desmarca» ni rehace nada (el repositorio es estricto: solo se
        /// puede leer; Reemplazar, el único que borra y crea filas, revienta la prueba).
        /// </summary>
        [TestMethod]
        public async Task Reimprimir_NoCreaNiRenumeraNiTocaLaLectura()
        {
            _ = await servicio.Reimprimir("1", 81797, "Paloma", new ReimprimirBultosReposicionDTO { Bulto = 2 });
            _ = await servicio.Reimprimir("1", 81797, "Paloma");

            A.CallTo(() => repositorio.Reemplazar(A<string>._, A<int>._, A<int>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(2, impresos.Count);
        }

        [TestMethod]
        public async Task Reimprimir_BultoQueNoTiene_404SinImprimirNiApuntar()
        {
            BultosReposicionException ex = await Assert.ThrowsExceptionAsync<BultosReposicionException>(() =>
                servicio.Reimprimir("1", 81797, "Paloma", new ReimprimirBultosReposicionDTO { Bulto = 7 }));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual(0, impresos.Count);
            Assert.AreEqual(0, apuntes.Count);
        }

        [TestMethod]
        public async Task Reimprimir_EnOtraImpresora_LaElegida()
        {
            ResultadoBultosReposicionDTO resultado = await servicio.Reimprimir("1", 81797, "Paloma",
                new ReimprimirBultosReposicionDTO { Impresora = " " + ALGETE + " " });

            Assert.AreEqual(ALGETE, impresos.Single().Impresora);
            Assert.AreEqual(ALGETE, resultado.Impresora);
        }

        [DataTestMethod]
        [DataRow("\\\\OTROSERVIDOR\\etiquetas")]
        [DataRow("C:\\etiquetas")]
        [DataRow("\\\\RDS2016\\..\\x")]
        public async Task Reimprimir_ImpresoraQueNoVale_400SinImprimir(string pedida)
        {
            BultosReposicionException ex = await Assert.ThrowsExceptionAsync<BultosReposicionException>(() =>
                servicio.Reimprimir("1", 81797, "Paloma", new ReimprimirBultosReposicionDTO { Impresora = pedida }));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "Elíjala de la lista");
            Assert.AreEqual(0, impresos.Count);
        }

        [TestMethod]
        public async Task Reimprimir_UsuarioSinImpresoraNiElegida_502QueDiceQueElija()
        {
            ImpresionBultosException ex = await Assert.ThrowsExceptionAsync<ImpresionBultosException>(() =>
                servicio.Reimprimir("1", 81797, "NUEVAVISION\\Nadie"));

            Assert.AreEqual("No se han podido reimprimir las etiquetas de la reposición 81797: el usuario Nadie no tiene impresora de etiquetas " +
                "(parámetro ImpresoraCodBarras). Elija una impresora de la lista y vuelva a reimprimir.", ex.Message);
            Assert.AreEqual(0, impresos.Count);
        }

        [TestMethod]
        public async Task Reimprimir_UsuarioSinImpresoraPeroEligeUna_Imprime()
        {
            _ = await servicio.Reimprimir("1", 81797, "NUEVAVISION\\Nadie", new ReimprimirBultosReposicionDTO { Impresora = ALGETE });

            Assert.AreEqual(ALGETE, impresos.Single().Impresora);
        }

        [TestMethod]
        public async Task Reimprimir_ApuntaEnModificacionesQueSeMandoYAdonde()
        {
            _ = await servicio.Reimprimir("1", 81797, "NUEVAVISION\\Paloma", new ReimprimirBultosReposicionDTO { Bulto = 1, Impresora = ALGETE });

            (string usuario, int traspaso, string nuevo) = apuntes.Single();
            Assert.AreEqual("NUEVAVISION\\Paloma", usuario);
            Assert.AreEqual(81797, traspaso);
            JObject json = JObject.Parse(nuevo);
            Assert.AreEqual("1", (string)json["Empresa"]);
            CollectionAssert.AreEqual(new[] { "R81797-1" }, json["Bultos"].Values<string>().ToArray());
            Assert.AreEqual(ALGETE, (string)json["Impresora"]);
            Assert.IsTrue((bool)json["ImpresoraElegida"]);
            Assert.IsTrue((bool)json["Impresa"]);
            Assert.AreEqual(JTokenType.Null, json["Error"].Type);
            Assert.AreEqual("ReposicionBultosReimpresos", ReglaReimpresionBultos.TABLA_MODIFICACIONES);
        }

        [TestMethod]
        public async Task Reimprimir_FallaLaImpresion_502ConElMotivoYApuntaElFallo()
        {
            A.CallTo(() => impresora.Imprimir(A<string>._, A<TrabajoEtiquetas>._))
                .Throws(new ImpresionEtiquetasException("No se puede abrir la impresora X (error de Windows 1801)."));

            ImpresionBultosException ex = await Assert.ThrowsExceptionAsync<ImpresionBultosException>(() =>
                servicio.Reimprimir("1", 81797, "Paloma"));

            Assert.AreEqual("No se han podido reimprimir las etiquetas de la reposición 81797 en \\\\RDS2016\\Alcobendas - Zebra: No se puede abrir " +
                "la impresora X (error de Windows 1801). Pruebe otra vez o elija otra impresora.", ex.Message);
            Assert.IsFalse(ex.Message.Contains("están creados"));
            JObject json = JObject.Parse(apuntes.Single().Nuevo);
            Assert.IsFalse((bool)json["Impresa"]);
            Assert.IsFalse((bool)json["ImpresoraElegida"]);
            StringAssert.Contains((string)json["Error"], "1801");
        }

        [TestMethod]
        public async Task Reimprimir_SiFallaElRastro_LaEtiquetaSeHaMandadoIgual()
        {
            A.CallTo(() => rastro.Apuntar(A<string>._, A<int>._, A<string>._)).Throws(new InvalidOperationException("BD caída"));

            ResultadoBultosReposicionDTO resultado = await servicio.Reimprimir("1", 81797, "Paloma");

            Assert.AreEqual(1, impresos.Count);
            Assert.IsNotNull(resultado.Mensaje);
        }

        [TestMethod]
        public void Impresoras_LasDeLosAlmacenesYLaDelUsuario()
        {
            List<ImpresoraEtiquetasDTO> lista = servicio.Impresoras("1", "NUEVAVISION\\Paloma");

            CollectionAssert.AreEqual(new[] { "ALG", "REI", "ALC", null }, lista.Select(i => i.Almacen).ToArray());
            Assert.AreEqual(DEL_USUARIO, lista.Last().Impresora);
            Assert.IsTrue(lista.Last().EsLaDelUsuario);
        }

        // ---------------------------------------------------------------- endpoints

        private static ReposicionesController Controlador(IServicioBultosReposicion bultos)
        {
            return new ReposicionesController(null, A.Fake<NestoAPI.Infraestructure.Reposiciones.IServicioPreparacionReposicion>(), bultos: bultos)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Paloma") }, "prueba"))
            };
        }

        [TestMethod]
        public async Task PostReimprimirBultos_PasaLaPeticionYDevuelveElResultado()
        {
            IServicioBultosReposicion bultos = A.Fake<IServicioBultosReposicion>();
            var peticion = new ReimprimirBultosReposicionDTO { Bulto = 2, Impresora = ALGETE };
            A.CallTo(() => bultos.Reimprimir("1", 81797, "NUEVAVISION\\Paloma", peticion))
                .Returns(new ResultadoBultosReposicionDTO { Traspaso = 81797, Mensaje = "1 etiqueta mandada" });

            IHttpActionResult respuesta = await Controlador(bultos).PostReimprimirBultos(81797, peticion);

            Assert.AreEqual("1 etiqueta mandada", ((OkNegotiatedContentResult<ResultadoBultosReposicionDTO>)respuesta).Content.Mensaje);
        }

        [TestMethod]
        public async Task PostReimprimirBultos_SinCuerpo_ComoAntes()
        {
            IServicioBultosReposicion bultos = A.Fake<IServicioBultosReposicion>();
            A.CallTo(() => bultos.Reimprimir("1", 81797, "NUEVAVISION\\Paloma", null)).Returns(new ResultadoBultosReposicionDTO { Traspaso = 81797 });

            // Sin cuerpo, Web API pasa null (el [FromBody] no puede llevar valor por defecto: ParametrosFromBodyOpcionalesTests)
            IHttpActionResult respuesta = await Controlador(bultos).PostReimprimirBultos(81797, null);

            Assert.AreEqual(81797, ((OkNegotiatedContentResult<ResultadoBultosReposicionDTO>)respuesta).Content.Traspaso);
        }

        [DataTestMethod]
        [DataRow(HttpStatusCode.NotFound)]
        [DataRow(HttpStatusCode.BadRequest)]
        [DataRow(HttpStatusCode.ServiceUnavailable)]
        public async Task PostReimprimirBultos_ErroresConSuCodigoYSuMensaje(HttpStatusCode codigo)
        {
            IServicioBultosReposicion bultos = A.Fake<IServicioBultosReposicion>();
            A.CallTo(() => bultos.Reimprimir(A<string>._, A<int>._, A<string>._, A<ReimprimirBultosReposicionDTO>._))
                .Throws(new BultosReposicionException(codigo, "motivo de usted"));

            HttpResponseMessage respuesta = await (await Controlador(bultos).PostReimprimirBultos(81797, null)).ExecuteAsync(default);

            Assert.AreEqual(codigo, respuesta.StatusCode);
            Assert.AreEqual("motivo de usted", (await respuesta.Content.ReadAsAsync<HttpError>()).Message);
        }

        [TestMethod]
        public async Task PostReimprimirBultos_FallaLaImpresion_502()
        {
            IServicioBultosReposicion bultos = A.Fake<IServicioBultosReposicion>();
            A.CallTo(() => bultos.Reimprimir(A<string>._, A<int>._, A<string>._, A<ReimprimirBultosReposicionDTO>._))
                .Throws(new ImpresionBultosException("No se han podido reimprimir las etiquetas.", null, null));

            HttpResponseMessage respuesta = await (await Controlador(bultos).PostReimprimirBultos(81797, null)).ExecuteAsync(default);

            Assert.AreEqual(HttpStatusCode.BadGateway, respuesta.StatusCode);
            Assert.AreEqual("No se han podido reimprimir las etiquetas.", (await respuesta.Content.ReadAsAsync<HttpError>()).Message);
        }

        [TestMethod]
        public void GetImpresorasBultos_LaListaDelServicio()
        {
            IServicioBultosReposicion bultos = A.Fake<IServicioBultosReposicion>();
            A.CallTo(() => bultos.Impresoras("1", "NUEVAVISION\\Paloma")).Returns(new List<ImpresoraEtiquetasDTO>
            {
                new ImpresoraEtiquetasDTO { Almacen = "ALG", Nombre = "Algete", Impresora = ALGETE }
            });

            IHttpActionResult respuesta = Controlador(bultos).GetImpresorasBultos();

            Assert.AreEqual(ALGETE, ((OkNegotiatedContentResult<List<ImpresoraEtiquetasDTO>>)respuesta).Content.Single().Impresora);
        }
    }
}
