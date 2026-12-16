using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Videos.Nvia;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Videos
{
    /// <summary>El proceso de NVIA como job de NestoAPI: qué se crea, qué se retira, qué espera y qué pasa cuando algo falla.</summary>
    [TestClass]
    public class VideosYouTubeTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);

        private class YouTubeFalso : IClienteYouTube
        {
            public List<VideoYouTube> Canal = new List<VideoYouTube>();
            public Dictionary<string, string> Subtitulos = new Dictionary<string, string>();
            public Task<List<VideoYouTube>> LeerCanal() => Task.FromResult(Canal);
            public Task<string> LeerSubtitulos(string videoId) =>
                Task.FromResult(Subtitulos.TryGetValue(videoId, out string texto) ? texto : null);
        }

        private class AnalizadorFalso : IAnalizadorVideos
        {
            public List<string> Analizados = new List<string>();
            public Func<VideoYouTube, AnalisisVideo> Responder = v => new AnalisisVideo { EsUnProtocolo = true, Protocolo = "<h1>P</h1>" };
            public Task<AnalisisVideo> Analizar(VideoYouTube video, string subtitulos)
            {
                Analizados.Add(video.VideoId);
                return Task.FromResult(Responder(video));
            }
        }

        private class BuscadorFalso : IBuscadorReferenciasTienda
        {
            public Dictionary<string, List<string>> Referencias = new Dictionary<string, List<string>>();
            public Task<List<string>> Buscar(string enlace) =>
                Task.FromResult(Referencias.TryGetValue(enlace, out List<string> r) ? r : new List<string>());
        }

        private class RepositorioFalso : IRepositorioVideosYouTube
        {
            public Dictionary<string, bool> Guardados = new Dictionary<string, bool>();
            public List<string> Bajas = new List<string>();
            public List<Video> Insertados = new List<Video>();
            public bool YaExisteAlInsertar;
            public Task<Dictionary<string, bool>> LeerGuardados() => Task.FromResult(Guardados);
            public Task DarDeBaja(string videoIdYouTube)
            {
                Bajas.Add(videoIdYouTube);
                return Task.CompletedTask;
            }
            public Task<bool> Insertar(Video video)
            {
                if (YaExisteAlInsertar)
                {
                    return Task.FromResult(false);
                }
                video.Id = 5000 + Insertados.Count;
                Insertados.Add(video);
                return Task.FromResult(true);
            }
        }

        private YouTubeFalso youtube;
        private AnalizadorFalso analizador;
        private BuscadorFalso buscador;
        private RepositorioFalso repositorio;
        private List<Video> avisados;
        private List<Exception> errores;
        private Func<Video, Task> avisar;

        [TestInitialize]
        public void Preparar()
        {
            youtube = new YouTubeFalso();
            analizador = new AnalizadorFalso();
            buscador = new BuscadorFalso();
            repositorio = new RepositorioFalso();
            avisados = new List<Video>();
            errores = new List<Exception>();
            avisar = v =>
            {
                avisados.Add(v);
                return Task.CompletedTask;
            };
        }

        private VideoYouTube Video(string id, string privacidad = "public", string titulo = "Protocolo facial", string directo = "none",
            int diasPublicado = 1, string subtitulos = "0:00:01.000,0:00:02.000\nhola")
        {
            var video = new VideoYouTube
            {
                VideoId = id,
                Titulo = titulo,
                Descripcion = "Descripción",
                Privacidad = privacidad,
                EstadoDirecto = directo,
                FechaPublicacion = AHORA.AddDays(-diasPublicado)
            };
            youtube.Canal.Add(video);
            youtube.Subtitulos[id] = subtitulos;
            return video;
        }

        private Task<ResultadoVideosYouTube> Procesar() =>
            new ProcesadorVideosYouTube(youtube, analizador, buscador, repositorio, v => avisar(v), errores.Add, () => AHORA).Procesar();

        [TestMethod]
        public async Task UnVideoNuevo_SeGuardaConSuProtocoloYSeAvisaUnaVez()
        {
            _ = Video("nuevo");

            ResultadoVideosYouTube resultado = await Procesar();

            Video guardado = repositorio.Insertados.Single();
            Assert.AreEqual("nuevo", guardado.VideoId);
            Assert.AreEqual("<h1>P</h1>", guardado.Protocolo);
            Assert.IsTrue(guardado.EsUnProtocolo);
            Assert.IsNull(guardado.FechaBaja);
            Assert.AreSame(guardado, avisados.Single());
            CollectionAssert.AreEqual(new[] { "nuevo" }, resultado.Creados);
        }

        [TestMethod]
        public async Task SiNoEsUnProtocolo_SeGuardaPeroNoSeAvisa()
        {
            _ = Video("charla");
            analizador.Responder = v => new AnalisisVideo { EsUnProtocolo = false, Protocolo = "" };

            _ = await Procesar();

            Assert.AreEqual(1, repositorio.Insertados.Count);
            Assert.AreEqual(0, avisados.Count);
        }

        [TestMethod]
        public async Task UnVideoYaGuardado_NiSeTocaNiGastaOpenAI()
        {
            _ = Video("viejo");
            repositorio.Guardados["viejo"] = true;

            _ = await Procesar();

            Assert.AreEqual(0, analizador.Analizados.Count);
            Assert.AreEqual(0, repositorio.Insertados.Count);
            Assert.AreEqual(0, repositorio.Bajas.Count);
        }

        [TestMethod]
        public async Task UnVideoPrivado_SeDaDeBajaSoloSiEstabaVivo()
        {
            _ = Video("vivo", "private");
            _ = Video("yaDeBaja", "private");
            _ = Video("desconocido", "private");
            repositorio.Guardados["vivo"] = true;
            repositorio.Guardados["yaDeBaja"] = false;

            _ = await Procesar();

            CollectionAssert.AreEqual(new[] { "vivo" }, repositorio.Bajas);
            Assert.AreEqual(0, repositorio.Insertados.Count);
        }

        [TestMethod]
        public async Task UnVideoDeBajaQueEsPublico_NoSeReactiva()
        {
            _ = Video("retirado");
            repositorio.Guardados["retirado"] = false;

            ResultadoVideosYouTube resultado = await Procesar();

            Assert.AreEqual(0, repositorio.Insertados.Count);
            CollectionAssert.AreEqual(new[] { "retirado" }, resultado.DeBajaPeroPublicos);
        }

        [TestMethod]
        public async Task OcultosShortsYSinEmitir_NoSeCrean()
        {
            _ = Video("oculto", "unlisted");
            _ = Video("short", titulo: "Truco #Shorts");
            _ = Video("programado", directo: "upcoming");
            _ = Video("emitiendose", directo: "live");

            ResultadoVideosYouTube resultado = await Procesar();

            Assert.AreEqual(0, repositorio.Insertados.Count);
            Assert.AreEqual(0, analizador.Analizados.Count);
            CollectionAssert.AreEqual(new[] { "programado", "emitiendose" }, resultado.EnEspera);
        }

        [TestMethod]
        public async Task SinSubtitulos_EsperaSieteDiasYDespuesSeGuardaMarcado()
        {
            _ = Video("reciente", diasPublicado: 6, subtitulos: null);
            _ = Video("antiguo", diasPublicado: 7, subtitulos: null);

            ResultadoVideosYouTube resultado = await Procesar();

            Video guardado = repositorio.Insertados.Single();
            Assert.AreEqual("antiguo", guardado.VideoId);
            Assert.AreEqual("[SIN CAPTIONS DISPONIBLES]", guardado.Transcripcion);
            CollectionAssert.AreEqual(new[] { "reciente" }, resultado.EnEspera);
            Assert.AreEqual(0, analizador.Analizados.Count);
            Assert.AreEqual(0, avisados.Count);
        }

        [TestMethod]
        public async Task SiUnVideoFalla_NoSeGuardaYLosDemasSiguen()
        {
            _ = Video("malo");
            _ = Video("bueno");
            analizador.Responder = v => v.VideoId == "malo"
                ? throw new HttpRequestException("OpenAI caído")
                : new AnalisisVideo { EsUnProtocolo = true, Protocolo = "P" };

            ResultadoVideosYouTube resultado = await Procesar();

            Assert.AreEqual("bueno", repositorio.Insertados.Single().VideoId);
            CollectionAssert.AreEqual(new[] { "malo" }, resultado.ConError);
            StringAssert.Contains(errores.Single().Message, "malo");
        }

        [TestMethod]
        public async Task SiFallaLaPush_ElVideoQuedaCreadoYSinError()
        {
            _ = Video("nuevo");
            avisar = v => throw new InvalidOperationException("Firebase");

            ResultadoVideosYouTube resultado = await Procesar();

            CollectionAssert.AreEqual(new[] { "nuevo" }, resultado.Creados);
            Assert.AreEqual(0, resultado.ConError.Count);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task SiMientrasTantoLoHaCreadoOtro_NoSeAvisaDosVeces()
        {
            _ = Video("nuevo");
            repositorio.YaExisteAlInsertar = true;

            ResultadoVideosYouTube resultado = await Procesar();

            Assert.AreEqual(0, avisados.Count);
            Assert.AreEqual(0, resultado.Creados.Count);
        }

        [TestMethod]
        public async Task LasReferenciasDeLaTienda_SeRepartenSinRepetirse()
        {
            _ = Video("nuevo");
            analizador.Responder = v => new AnalisisVideo
            {
                EsUnProtocolo = true,
                Productos = new List<ProductoAnalizado>
                {
                    new ProductoAnalizado { NombreProducto = "Crema", EnlaceTienda = "ficha", TiempoAparicion = "10" },
                    new ProductoAnalizado { NombreProducto = "Gama", EnlaceTienda = "listado", TiempoAparicion = "20" },
                    new ProductoAnalizado { NombreProducto = new string('x', 300) }
                }
            };
            buscador.Referencias["ficha"] = new List<string> { "111" };
            buscador.Referencias["listado"] = new List<string> { "111", "222", "333" };

            _ = await Procesar();

            List<VideoProducto> productos = repositorio.Insertados.Single().VideosProductos.ToList();
            CollectionAssert.AreEquivalent(new[] { "Crema/111", "Gama/222", "Gama/333" },
                productos.Where(p => p.Referencia != null).Select(p => p.NombreProducto + "/" + p.Referencia).ToList());
            Assert.AreEqual(4, productos.Count);
            Assert.IsTrue(productos.All(p => p.NombreProducto.Length <= 255), "No puede pasarse de lo que cabe en la columna");
            Assert.AreEqual("20", productos.Single(p => p.Referencia == "333").TiempoAparicion);
        }

        [TestMethod]
        public void ExtraerReferencias_FichaListadoYNada()
        {
            CollectionAssert.AreEqual(new[] { "123" },
                BuscadorReferenciasTienda.Extraer("<span itemprop='sku'> 123 </span><meta itemprop='sku' content='9'>"));
            CollectionAssert.AreEqual(new[] { "1", "2" },
                BuscadorReferenciasTienda.Extraer("<meta itemprop='sku' content='1'><meta itemprop='sku' content='2'><meta itemprop='sku' content=''>"));
            Assert.AreEqual(0, BuscadorReferenciasTienda.Extraer("<p>404</p>").Count);
        }

        [TestMethod]
        public void EsShort_SoloConElHashtagExacto()
        {
            Assert.IsTrue(ReglasVideosYouTube.EsShort(new VideoYouTube { Titulo = "Truco", Descripcion = "#estetica #shorts" }));
            Assert.IsFalse(ReglasVideosYouTube.EsShort(new VideoYouTube { Titulo = "Shorts de verano", Descripcion = "#shortsleeve" }));
        }

        [TestMethod]
        public void ElPrompt_LlevaLosTiemposEnSegundosYElFormatoDeSalida()
        {
            string prompt = AnalizadorVideosOpenAI.CrearPrompt(new VideoYouTube { VideoId = "abc", Descripcion = "Mi {descripción}" },
                "1:02:03.500,1:02:04.000\nhola");

            StringAssert.Contains(prompt, "<ts seconds=\"3723s\"/>\nhola");
            StringAssert.Contains(prompt, "https://www.youtube.com/watch?v=abc");
            StringAssert.Contains(prompt, "Mi {descripción}");
            StringAssert.Contains(prompt, "\"esUnProtocolo\": true/false");
        }

        private static AnalizadorVideosOpenAI.RespuestaOpenAI Respuesta(int estado, string contenido) =>
            new AnalizadorVideosOpenAI.RespuestaOpenAI { Estado = (HttpStatusCode)estado, Contenido = contenido };

        private static AnalizadorVideosOpenAI.RespuestaOpenAI Correcta(string mensaje) =>
            Respuesta(200, JsonConvert.SerializeObject(new { choices = new[] { new { message = new { content = mensaje } } } }));

        private async Task<(AnalisisVideo Analisis, List<string> Modelos)> Analizar(params AnalizadorVideosOpenAI.RespuestaOpenAI[] respuestas)
        {
            var modelos = new List<string>();
            var openAI = new AnalizadorVideosOpenAI(errores.Add, (modelo, _) =>
            {
                modelos.Add(modelo);
                return Task.FromResult(respuestas[modelos.Count - 1]);
            });
            return (await openAI.Analizar(new VideoYouTube { VideoId = "abc" }, "hola"), modelos);
        }

        [TestMethod]
        public async Task OpenAI_LeeElJsonAunqueVengaRodeadoDeTexto()
        {
            var (analisis, modelos) = await Analizar(Correcta(
                "```json\n{\"esUnProtocolo\": true, \"protocolo\": \"P\", \"productos\": [{\"NombreProducto\": \"Crema\", \"TiempoAparicion\": 90}]}\n```"));

            Assert.IsTrue(analisis.EsUnProtocolo);
            Assert.AreEqual("P", analisis.Protocolo);
            Assert.AreEqual("90", analisis.Productos.Single().TiempoAparicion);
            CollectionAssert.AreEqual(new[] { "gpt-4o" }, modelos);
        }

        [TestMethod]
        public async Task OpenAI_SiNoCabeOElModeloEstaRetirado_PruebaElSiguiente()
        {
            var (analisis, modelos) = await Analizar(
                Respuesta(429, "Limit on TPM: 30000, Requested 45000"),
                Respuesta(404, "model_not_found"),
                Correcta("{\"esUnProtocolo\": false}"));

            Assert.IsFalse(analisis.EsUnProtocolo);
            Assert.AreEqual(0, analisis.Productos.Count);
            CollectionAssert.AreEqual(AnalizadorVideosOpenAI.MODELOS, modelos);
        }

        [TestMethod]
        public async Task OpenAI_ConOtroError_LanzaParaReintentarEnLaPasadaSiguiente()
        {
            _ = await Assert.ThrowsExceptionAsync<HttpRequestException>(() => Analizar(Respuesta(500, "error")));
            _ = await Assert.ThrowsExceptionAsync<HttpRequestException>(() => Analizar(Respuesta(429, "insufficient_quota")));
        }

        [TestMethod]
        public async Task OpenAI_ConUnJsonCortado_GuardaSinProtocoloYDejaConstancia()
        {
            var (analisis, _) = await Analizar(Correcta("{\"esUnProtocolo\": true, \"protocolo\": \"P\", \"productos\": [{\"NombreProducto\": \"Cre} "));

            Assert.IsFalse(analisis.EsUnProtocolo);
            Assert.AreEqual(1, errores.Count);
        }

        private class LectorFalso : ILectorParametrosUsuario
        {
            public string Valor;
            public bool Falla;
            public string LeerParametro(string empresa, string usuario, string parametro)
            {
                if (Falla)
                {
                    throw new InvalidOperationException();
                }
                return usuario == "(defecto)" && parametro == "Videos.ProcesarYouTube" ? Valor : null;
            }
            public string LeerParametroSinDefecto(string empresa, string usuario, string parametro) => LeerParametro(empresa, usuario, parametro);
        }

        private async Task<(string Texto, int Pasadas)> LanzarJob(LectorFalso lector, bool festivo = false)
        {
            int pasadas = 0;
            string texto = await VideosYouTubeJobsService.Procesar(lector, _ => festivo, () => AHORA, () =>
            {
                pasadas++;
                return Task.FromResult(new ResultadoVideosYouTube { EnElCanal = 771 });
            }, errores.Add);
            return (texto, pasadas);
        }

        [TestMethod]
        public async Task ElJob_SoloTrabajaEncendidoYEnLaborable()
        {
            Assert.AreEqual(0, (await LanzarJob(new LectorFalso())).Pasadas, "Sin fila, apagado");
            Assert.AreEqual(0, (await LanzarJob(new LectorFalso { Valor = "0" })).Pasadas);
            Assert.AreEqual(0, (await LanzarJob(new LectorFalso { Falla = true })).Pasadas, "Si no se puede leer, apagado");
            Assert.AreEqual(0, (await LanzarJob(new LectorFalso { Valor = "1" }, festivo: true)).Pasadas, "En festivo, nada");

            var (texto, pasadas) = await LanzarJob(new LectorFalso { Valor = "1 " });
            Assert.AreEqual(1, pasadas);
            StringAssert.Contains(texto, "771 vídeos en el canal");
        }

        [TestMethod]
        public void ElJob_UsaLosFestivosDeMadridYNoLosDeAlgete()
        {
            var almudena = new DateTime(2026, 11, 10);
            Assert.IsTrue(VideosYouTubeJobsService.EsFestivoMadrid(almudena));
            Assert.IsFalse(JobsFestivos.EsFestivoAlgete(almudena), "Si también lo fuera en Algete, este test no distinguiría nada");
            Assert.IsTrue(VideosYouTubeJobsService.EsFestivoMadrid(new DateTime(2026, 12, 25)));
            Assert.IsFalse(VideosYouTubeJobsService.EsFestivoMadrid(new DateTime(2026, 12, 17)));
        }

        [TestMethod]
        public async Task ElJob_SiNoPuedeLeerElCanal_LoRegistraYFalla()
        {
            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => VideosYouTubeJobsService.Procesar(
                new LectorFalso { Valor = "1" }, _ => false, () => AHORA, () => throw new InvalidOperationException("invalid_grant"), errores.Add));

            StringAssert.Contains(errores.Single().Message, "invalid_grant");
        }

        [TestMethod]
        public void LaPushDeNuevoProtocolo_LlevaElVideoYLaImagenSiLosHay()
        {
            NotificacionPushDTO completa = NotificacionNuevoProtocolo.Crear("Título", 7, "img");
            Assert.AreEqual("Título", completa.Cuerpo);
            Assert.AreEqual("protocolo", completa.Datos["tipo"]);
            Assert.AreEqual("7", completa.Datos["videoId"]);
            Assert.AreEqual("img", completa.Datos["imagenUrl"]);

            Assert.AreEqual(1, NotificacionNuevoProtocolo.Crear("Título", null, " ").Datos.Count);
        }
    }
}
