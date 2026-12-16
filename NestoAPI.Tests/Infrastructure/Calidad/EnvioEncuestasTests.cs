using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Calidad.Encuestas;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>NestoAPI#914, encuestas a clientes, corte E2 (09/12/26): enlace firmado, plantillas, envío, página pública y resultados.</summary>
    [TestClass]
    public class EnvioEncuestasTests
    {
        private static readonly byte[] SECRETO = Encoding.UTF8.GetBytes("secreto de prueba de las encuestas");
        private static readonly DateTime AHORA = new DateTime(2026, 12, 14, 10, 15, 0);

        [TestInitialize]
        public void Preparar() => LimitesEncuestas.Reiniciar();

        // ------------------------------------------------------------ enlace firmado

        [TestMethod]
        public void EnlaceFirmado_CrearYLeer_OpacoAptoParaUrlYConLaMismaHuella()
        {
            string enlace = EnlaceEncuesta.Crear(SECRETO, out string huella);

            Assert.AreEqual(32, enlace.Length);
            Assert.IsTrue(enlace.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
            Assert.AreEqual(enlace, Uri.EscapeDataString(enlace));
            Assert.AreEqual(64, huella.Length);
            Assert.IsTrue(EnlaceEncuesta.Leer(enlace, SECRETO, out string leida));
            Assert.AreEqual(huella, leida);
            Assert.AreNotEqual(enlace, EnlaceEncuesta.Crear(SECRETO, out _), "Cada enlace es aleatorio");
        }

        [TestMethod]
        public void EnlaceFirmado_Tocado_OtroSecreto_OMalFormado_NoVale()
        {
            string enlace = EnlaceEncuesta.Crear(SECRETO, out _);
            char ultimo = enlace[enlace.Length - 1];
            string tocado = enlace.Substring(0, enlace.Length - 1) + (ultimo == 'A' ? 'B' : 'A');

            Assert.IsFalse(EnlaceEncuesta.Leer(tocado, SECRETO, out string huella));
            Assert.IsNull(huella);
            Assert.IsFalse(EnlaceEncuesta.Leer(enlace, Encoding.UTF8.GetBytes("otro"), out _));
            Assert.IsFalse(EnlaceEncuesta.Leer(enlace.Substring(1), SECRETO, out _));
            Assert.IsFalse(EnlaceEncuesta.Leer("....____....____....____....____", SECRETO, out _));
            Assert.IsFalse(EnlaceEncuesta.Leer(null, SECRETO, out _));
            Assert.IsNull(EnlaceEncuesta.Crear(null, out _), "Sin secreto no hay enlaces");
        }

        [TestMethod]
        public void EnlaceFirmado_ElPaseDeLaAppYLaEncuestaSonElMismoNucleoConOtraClave()
        {
            byte[] pase = EnlaceFirmado.Derivar("maestra", "NestoAPI pase de acceso a la app v1");
            byte[] encuesta = EnlaceFirmado.Derivar("maestra", "NestoAPI enlace de encuesta a clientes v1");
            string enlace = PaseAccesoApp.Crear(pase, out _);

            Assert.IsFalse(pase.SequenceEqual(encuesta));
            Assert.IsTrue(PaseAccesoApp.Leer(enlace, pase, out _));
            Assert.IsTrue(EnlaceFirmado.Leer(enlace, pase, out _));
            Assert.IsFalse(EnlaceEncuesta.Leer(enlace, encuesta, out _), "Un pase de la app no vale como encuesta");
            Assert.IsNull(EnlaceFirmado.Derivar(null, "x"));
        }

        [TestMethod]
        public void EnlaceEncuesta_Url_ConYSinNota()
        {
            Assert.AreEqual("https://api.nuevavision.es/encuesta/abc", EnlaceEncuesta.Url("abc", null, "https://api.nuevavision.es/"));
            Assert.AreEqual("https://api.nuevavision.es/encuesta/abc/4", EnlaceEncuesta.Url("abc", NotaEncuesta.Excelente, "https://api.nuevavision.es"));
        }

        // ------------------------------------------------------------ reglas puras

        [TestMethod]
        public void Nota_TextosDelTableroYLectura()
        {
            CollectionAssert.AreEqual(new[] { "Mal", "Regular", "Bien", "Excelente" }, ReglaNotaEncuesta.Todas.Select(ReglaNotaEncuesta.Texto).ToArray());
            Assert.AreEqual(NotaEncuesta.Mal, ReglaNotaEncuesta.Leer("1"));
            Assert.AreEqual(NotaEncuesta.Excelente, ReglaNotaEncuesta.Leer("excelente"));
            Assert.IsNull(ReglaNotaEncuesta.Leer("5"));
            Assert.IsNull(ReglaNotaEncuesta.Leer("0"));
            Assert.IsNull(ReglaNotaEncuesta.Leer("comentario"));
            Assert.IsNull(ReglaNotaEncuesta.Leer(null));
        }

        [TestMethod]
        public void AplicarNota_Idempotente_ElMismoBotonNoCreaOtraRespuestaNiCuentaUnCambio()
        {
            RespuestaEncuestaGuardada primera = ReglaRespuestaEncuesta.AplicarNota(null, 7, NotaEncuesta.Bien, AHORA, out bool cambia1);
            RespuestaEncuestaGuardada otraVez = ReglaRespuestaEncuesta.AplicarNota(primera, 7, NotaEncuesta.Bien, AHORA.AddMinutes(3), out bool cambia2);

            Assert.IsTrue(cambia1);
            Assert.IsFalse(cambia2);
            Assert.AreSame(primera, otraVez);
            Assert.AreEqual(0, otraVez.CambiosNota);
            Assert.IsTrue(ReglaRespuestaEncuesta.Contestada(otraVez));
        }

        [TestMethod]
        public void AplicarNota_CambioEnSegundos_Dudosa_YUnCambioDespuesLaVuelveBuena()
        {
            RespuestaEncuestaGuardada primera = ReglaRespuestaEncuesta.AplicarNota(null, 7, NotaEncuesta.Mal, AHORA, out _);
            RespuestaEncuestaGuardada rafaga = ReglaRespuestaEncuesta.AplicarNota(primera, 7, NotaEncuesta.Excelente, AHORA.AddSeconds(2), out _);
            RespuestaEncuestaGuardada persona = ReglaRespuestaEncuesta.AplicarNota(rafaga, 7, NotaEncuesta.Bien, AHORA.AddMinutes(5), out _);

            Assert.IsTrue(rafaga.Dudosa);
            Assert.IsFalse(ReglaRespuestaEncuesta.Contestada(rafaga));
            Assert.IsFalse(persona.Dudosa);
            Assert.AreEqual(2, persona.CambiosNota);
            Assert.AreEqual(AHORA, persona.RespondidaEl);
            Assert.AreEqual(NotaEncuesta.Bien, persona.Nota);
        }

        [TestMethod]
        public void EstadoDelEnlace_NoValidoCaducadoYValido()
        {
            var envio = new EnvioEncuestaGuardado { Caduca = AHORA };

            Assert.AreEqual(EstadoEnlaceEncuesta.NoValido, ReglaRespuestaEncuesta.Estado(null, AHORA));
            Assert.AreEqual(EstadoEnlaceEncuesta.Valido, ReglaRespuestaEncuesta.Estado(envio, AHORA));
            Assert.AreEqual(EstadoEnlaceEncuesta.Caducado, ReglaRespuestaEncuesta.Estado(envio, AHORA.AddSeconds(1)));
        }

        [TestMethod]
        public void Comentario_LimpioYRecortado()
        {
            Assert.IsNull(ReglaRespuestaEncuesta.LimpiarComentario("   "));
            Assert.AreEqual("Todo bien", ReglaRespuestaEncuesta.LimpiarComentario("  Todo bien "));
            Assert.AreEqual(ReglaRespuestaEncuesta.LONGITUD_COMENTARIO, ReglaRespuestaEncuesta.LimpiarComentario(new string('x', 5000)).Length);
        }

        [DataTestMethod]
        [DataRow(null, true)]
        [DataRow("", true)]
        [DataRow("Mozilla/5.0 (compatible; Googlebot/2.1)", true)]
        [DataRow("Mozilla/5.0 Barracuda Sentinel", true)]
        [DataRow("Microsoft Office/16.0 (Windows NT 10.0; Microsoft Outlook 16.0)", true)]
        [DataRow("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1", false)]
        [DataRow("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120.0 Mobile Safari/537.36", false)]
        public void AgenteAutomatico(string agente, bool automatico) => Assert.AreEqual(automatico, ReglaAgenteAutomatico.EsAutomatico(agente));

        [TestMethod]
        public void Pregunta_SegunElEvento_DeUstedYSinPrecios()
        {
            Assert.AreEqual("¿Qué le parecieron la preparación y la entrega de su pedido 930001?",
                ReglaPreguntaEncuesta.Pregunta("PreparacionEntrega", "EntregaPedido", 930001, null, null));
            Assert.AreEqual("¿Cómo valora la atención de Paloma Sánchez?", ReglaPreguntaEncuesta.Pregunta("Vendedor", "VendedorCambioFicha", null, " Paloma Sánchez ", null));
            Assert.AreEqual("¿Qué le pareció el curso?", ReglaPreguntaEncuesta.Pregunta("InformacionTecnica", "TecnicaAsistenciaEvento", null, null, null));
            Assert.AreEqual("¿Cómo valora la forma en que lo hemos resuelto?", ReglaPreguntaEncuesta.Pregunta("ProblemaResuelto", "ProblemaRectificativa", 1, null, null));
            Assert.AreEqual("Una pregunta sobre su pedido 930001", ReglaPreguntaEncuesta.Asunto("PreparacionEntrega", "EntregaPedido", 930001, null));
            Assert.AreEqual("¿Cómo valora nuestro servicio?", ReglaPreguntaEncuesta.Pregunta("Otro", null, null, null, null));
            foreach (string origen in new[] { "EntregaPedido", "VendedorPrimerPedido", "ProblemaReenvioEntregado", "CobroPrimerGiro", "TecnicaAparato", "TecnicaFormacionSinEvento" })
            {
                CandidataEncuesta c = MuestrasEncuesta.De(origen);
                string pregunta = ReglaPreguntaEncuesta.Pregunta(c.Tema.ToString(), c.Origen, c.Pedido, c.NombreVendedor, c.NombreProducto);
                Assert.IsTrue(pregunta.StartsWith("¿") && pregunta.EndsWith("?"), origen);
                Assert.IsFalse(pregunta.Contains("€"), origen);
            }
        }

        [TestMethod]
        public void VendedorDelResultado_ElDeLaPreguntaEnElTemaVendedor_SiNoElDeLaFicha()
        {
            Assert.AreEqual("PA", ReglaVendedorResultadoEncuesta.Vendedor("Vendedor", "PA", "NV"));
            Assert.AreEqual("NV", ReglaVendedorResultadoEncuesta.Vendedor("PreparacionEntrega", "PA", "NV"));
            Assert.AreEqual("PA", ReglaVendedorResultadoEncuesta.Vendedor("PreparacionEntrega", "PA", null));
        }

        [TestMethod]
        public void CanalDeEnvio_LaPushSoloConSuInterruptor()
        {
            Assert.AreEqual(CanalesEncuesta.PUSH, ReglaCanalEnvioEncuesta.Canal(CanalesEncuesta.PUSH, "a@b.es", true));
            Assert.AreEqual(CanalesEncuesta.CORREO, ReglaCanalEnvioEncuesta.Canal(CanalesEncuesta.PUSH, "a@b.es", false));
            Assert.AreEqual(CanalesEncuesta.SIN_CANAL, ReglaCanalEnvioEncuesta.Canal(CanalesEncuesta.PUSH, null, false));
            Assert.AreEqual(CanalesEncuesta.CORREO, ReglaCanalEnvioEncuesta.Canal(CanalesEncuesta.CORREO, "a@b.es", true));
        }

        [TestMethod]
        public void Situacion_LaBajaDeEncuestasCuentaComoBaja()
        {
            var ctx = new ContextoClientesEncuesta();
            ctx.Bajas.Agregar("40483", null, ParametrosEnvioEncuestas.TIPO_BAJA);
            ctx.Bajas.Agregar("20000", null, "Facturas");

            Assert.IsTrue(ReglaCanalEncuesta.Situacion(ctx, "40483", AHORA).DeBaja);
            Assert.IsFalse(ReglaCanalEncuesta.Situacion(ctx, "20000", AHORA).DeBaja, "La baja de otro tipo no frena las encuestas");
        }

        // ------------------------------------------------------------ plantillas

        [TestMethod]
        public void Correo_UnaPreguntaYCuatroBotonesConElEnlace_ModoOscuro_SinPrecios()
        {
            string html = PlantillaCorreoEncuesta.Generar(new DatosCorreoEncuesta
            {
                Asunto = "Una pregunta sobre su pedido 930001",
                Pregunta = "¿Qué le parecieron la preparación y la entrega de su pedido 930001?",
                Motivo = "Recibió el pedido 930001 el 12/12.",
                Enlace = "ENLACE",
                UrlBase = "https://api.nuevavision.es"
            });

            for (int n = 1; n <= 4; n++)
            {
                StringAssert.Contains(html, "https://api.nuevavision.es/encuesta/ENLACE/" + n);
            }
            StringAssert.Contains(html, ">Mal</a>");
            StringAssert.Contains(html, ">Excelente</a>");
            StringAssert.Contains(html, "prefers-color-scheme: dark");
            StringAssert.Contains(html, "El equipo de Nueva Visi"); // HtmlEncode deja la ó como &#243;
            StringAssert.Contains(html, "el pedido 930001 el 12/12.");
            Assert.IsFalse(html.Contains("€"));
        }

        [TestMethod]
        public void Correo_CadaBotonEnElColorDeSuNota_LetraBlanca_TambienEnOscuro()
        {
            string html = PlantillaCorreoEncuesta.Generar(new DatosCorreoEncuesta { Asunto = "A", Pregunta = "¿P?", Enlace = "ENLACE", UrlBase = "https://x.es" });

            foreach (string intenso in new[] { ColoresNotaKpi.MAL_INTENSO, ColoresNotaKpi.REGULAR_INTENSO, ColoresNotaKpi.BIEN_INTENSO, ColoresNotaKpi.EXCELENTE_INTENSO })
            {
                StringAssert.Contains(html, $"bgcolor=\"{intenso}\" style=\"background-color:{intenso};");
            }
            // Mal, rojo, y su enlace con la letra blanca
            int mal = html.IndexOf($"bgcolor=\"{ColoresNotaKpi.MAL_INTENSO}\"", StringComparison.Ordinal);
            StringAssert.Contains(html.Substring(mal, 600), $"color:{ColoresNotaKpi.BLANCO};text-decoration:none;\">Mal</a>");
            // En oscuro, los botones no se repintan: ni el fondo oscuro ni el rosa de antes
            Assert.IsFalse(html.Contains(".nv-boton{background-color:#2c2833"));
            Assert.IsFalse(html.Contains("#ff8fa3"));
        }

        [TestMethod]
        public void Pagina_BotonesEnSuColor_LaElegidaConMarcaYLaNotaEnElTextoEnSuColor()
        {
            var envio = new EnvioEncuestaGuardado { Pregunta = "¿Qué tal?" };
            var respuesta = new RespuestaEncuestaGuardada { Nota = NotaEncuesta.Bien };

            string gracias = PaginaEncuesta.Gracias(envio, respuesta, "ENLACE", "https://x.es");
            string pregunta = PaginaEncuesta.Pregunta(envio, null, "ENLACE", "https://x.es");

            foreach (string html in new[] { gracias, pregunta })
            {
                StringAssert.Contains(html, $".nota-1{{background:{ColoresNotaKpi.MAL_INTENSO};");
                StringAssert.Contains(html, $".nota-2{{background:{ColoresNotaKpi.REGULAR_INTENSO};");
                StringAssert.Contains(html, $".nota-3{{background:{ColoresNotaKpi.BIEN_INTENSO};");
                StringAssert.Contains(html, $".nota-4{{background:{ColoresNotaKpi.EXCELENTE_INTENSO};");
                StringAssert.Contains(html, "class=\"nota-boton nota-1\"");
                StringAssert.Contains(html, "prefers-color-scheme:dark");
            }
            StringAssert.Contains(gracias, "class=\"nota-boton nota-3 elegida\" aria-current=\"true\"");
            StringAssert.Contains(gracias, ">✓ Bien</a>");
            StringAssert.Contains(gracias, $"<span class=\"nota-elegida\" style=\"background:{ColoresNotaKpi.BIEN_FONDO};color:{ColoresNotaKpi.BIEN_TEXTO}\">Bien</span>");
            Assert.IsFalse(pregunta.Contains(" elegida\""), "Sin contestar, ninguna elegida");
            Assert.IsFalse(pregunta.Contains("✓"));
        }

        [TestMethod]
        public void Push_LlevaElTipoYLaPagina()
        {
            NotificacionPushDTO push = PlantillaPushEncuesta.Generar(new DatosCorreoEncuesta
            {
                Asunto = "Una pregunta sobre su pedido 930001",
                Pregunta = "¿Qué le parecieron?",
                Enlace = "ENLACE",
                UrlBase = "https://x.es"
            });

            Assert.AreEqual("Encuesta", push.Tipo);
            Assert.AreEqual("Encuesta", push.Datos["tipo"]);
            Assert.AreEqual("https://x.es/encuesta/ENLACE", push.Datos["url"]);
            StringAssert.StartsWith(push.Cuerpo, "¿Qué le parecieron?");
        }

        // ------------------------------------------------------------ envío (job)

        private IRepositorioEnvioEncuestas repo;
        private ILectorEncuestas lector;
        private ILectorParametrosUsuario parametros;
        private IServicioCorreoElectronico correo;
        private IServicioNotificacionesPush push;
        private List<MailMessage> correos;
        private ContextoClientesEncuesta ctx;

        private ServicioEnvioEncuestas Envio(string envio, string push = null)
        {
            repo = A.Fake<IRepositorioEnvioEncuestas>();
            lector = A.Fake<ILectorEncuestas>();
            parametros = A.Fake<ILectorParametrosUsuario>();
            correo = A.Fake<IServicioCorreoElectronico>();
            this.push = A.Fake<IServicioNotificacionesPush>();
            correos = new List<MailMessage>();
            A.CallTo(() => parametros.LeerParametroSinDefecto(A<string>._, A<string>._, ParametrosEnvioEncuestas.ENVIO)).Returns(envio);
            A.CallTo(() => parametros.LeerParametroSinDefecto(A<string>._, A<string>._, ParametrosEnvioEncuestas.ENVIO_PUSH)).Returns(push);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => correos.Add(Copia(m))).Returns(true);
            A.CallTo(() => repo.ExistenTablas()).Returns(true);
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>._)).Returns(99);
            A.CallTo(() => repo.VendedoresFicha(A<string>._, A<IReadOnlyCollection<string>>._))
                .Returns(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "40483|0", "NV" } });
            ctx = new ContextoClientesEncuesta();
            ctx.CorreoPorContacto["40483|0"] = "cliente@ejemplo.es";
            ctx.CorreoPorCliente["40483"] = "cliente@ejemplo.es";
            A.CallTo(() => lector.LeerContexto(A<string>._, A<IReadOnlyCollection<string>>._)).Returns(ctx);
            return new ServicioEnvioEncuestas(() => repo, () => lector, parametros, correo, this.push, () => AHORA, () => SECRETO, _ => { });
        }

        private static MailMessage Copia(MailMessage m)
        {
            var c = new MailMessage { From = m.From, Subject = m.Subject, Body = m.Body, IsBodyHtml = m.IsBodyHtml };
            foreach (MailAddress a in m.To)
            {
                c.To.Add(a);
            }
            return c;
        }

        private static EncuestaPendienteEnvio Pendiente(string cliente = "40483", int id = 5) => new EncuestaPendienteEnvio
        {
            Id = id,
            Candidata = new CandidataEncuesta
            {
                Empresa = "1", Cliente = cliente, Contacto = "0", Tema = TemaEncuesta.PreparacionEntrega, Origen = "EntregaPedido",
                Pedido = 930001, Motivo = "Recibió el pedido 930001 el 12/12.", Vendedor = "PA", Canal = CanalesEncuesta.CORREO
            }
        };

        [DataTestMethod]
        [DataRow(null)]
        [DataRow("0")]
        [DataRow("si")]
        public async Task Envio_Apagado_NoLeeNiMandaNada(string valor)
        {
            ResultadoEnvioEncuestasDTO r = await Envio(valor).EnviarPendientes("1");

            Assert.IsFalse(r.Encendido);
            A.CallTo(repo).MustNotHaveHappened();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
            A.CallTo(push).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Envio_Encendido_ApuntaYDespuesMandaElCorreo_ConElTopeQueQueda()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.EnviadasDesde("1", AHORA.Date)).Returns(140);
            A.CallTo(() => repo.LeerPendientes("1", AHORA.Date.AddDays(-ParametrosEnvioEncuestas.DIAS_PENDIENTE), AHORA.Date, 10))
                .Returns(new List<EncuestaPendienteEnvio> { Pendiente() });

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.AreEqual(1, r.Enviadas);
            Assert.AreEqual(ParametrosEncuestas.TOPE_DIARIO_POR_DEFECTO, r.TopeDiario);
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>.That.Matches(e => e.EncuestaId == 5 && e.Canal == CanalesEncuesta.CORREO
                && e.Destino == "cliente@ejemplo.es" && e.Vendedor == "NV" && e.VendedorFicha == "NV" && !e.Ensayo && e.Huella.Length == 64
                && e.Caduca == AHORA.AddDays(EnlaceEncuesta.DIAS_VALIDEZ)))).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedOnceExactly());
            Assert.AreEqual("cliente@ejemplo.es", correos.Single().To.Single().Address);
            Assert.AreEqual(Constantes.Correos.TIENDA_ONLINE, correos.Single().From.Address);
            Assert.AreEqual("Una pregunta sobre su pedido 930001", correos.Single().Subject);
            A.CallTo(() => repo.MarcarFallo(A<int>._, A<int?>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Envio_TopeAgotado_NoLeePendientes()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.EnviadasDesde("1", AHORA.Date)).Returns(150);

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.AreEqual(0, r.Enviadas);
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Envio_DeBajaImpagoOBajaDeEncuestasPorCorreo_NoSeMandaNiSeApunta()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._))
                .Returns(new List<EncuestaPendienteEnvio> { Pendiente("40483", 1), Pendiente("20000", 2), Pendiente("30000", 3), Pendiente("40000", 4) });
            ctx.Bajas.Agregar("40483", null, null);                                   // baja de todo
            ctx.ImpagoPendienteDesde["20000"] = AHORA.Date.AddDays(-10);              // impago
            ctx.CorreoPorCliente["30000"] = "baja@ejemplo.es";
            ctx.Bajas.Agregar(null, "baja@ejemplo.es", ParametrosEnvioEncuestas.TIPO_BAJA); // baja de encuestas de esa dirección
            // 40000: sin correo ni app

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.AreEqual(0, r.Enviadas);
            Assert.AreEqual(2, r.Saltadas[ServicioEnvioEncuestas.MOTIVO_BAJA]);
            Assert.AreEqual(1, r.Saltadas[ServicioEnvioEncuestas.MOTIVO_IMPAGO]);
            Assert.AreEqual(1, r.Saltadas[ServicioEnvioEncuestas.MOTIVO_SIN_CANAL]);
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>._)).MustNotHaveHappened();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Envio_SinPoderLeerLasBajas_NoMandaNinguna()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).Returns(new List<EncuestaPendienteEnvio> { Pendiente() });
            ctx.Bajas = null;

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.AreEqual(0, r.Enviadas);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Envio_ElCorreoFalla_SeApuntaElErrorYLaEncuestaVuelveANoEnviada()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).Returns(new List<EncuestaPendienteEnvio> { Pendiente() });
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Returns(false);

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.AreEqual(1, r.Fallidas);
            A.CallTo(() => repo.MarcarFallo(99, 5, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Envio_ConApp_PushSoloConSuInterruptor_SiNoPorCorreo()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).Returns(new List<EncuestaPendienteEnvio> { Pendiente() });
            _ = ctx.ClientesConApp.Add("40483");

            _ = await s.EnviarPendientes("1");

            A.CallTo(push).MustNotHaveHappened();
            Assert.AreEqual(1, correos.Count);

            ServicioEnvioEncuestas conPush = Envio("1", "1");
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).Returns(new List<EncuestaPendienteEnvio> { Pendiente() });
            _ = ctx.ClientesConApp.Add("40483");
            A.CallTo(() => this.push.EnviarACliente("1", "40483", A<NotificacionPushDTO>._)).Returns(1);

            ResultadoEnvioEncuestasDTO r = await conPush.EnviarPendientes("1");

            Assert.AreEqual(1, r.Enviadas);
            A.CallTo(() => this.push.EnviarACliente("1", "40483", A<NotificacionPushDTO>.That.Matches(n => n.Tipo == "Encuesta"))).MustHaveHappenedOnceExactly();
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>.That.Matches(e => e.Canal == CanalesEncuesta.PUSH && e.Destino == null))).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, correos.Count);
        }

        [TestMethod]
        public async Task Envio_SinTablas_NoMandaNada()
        {
            ServicioEnvioEncuestas s = Envio("1");
            A.CallTo(() => repo.ExistenTablas()).Returns(false);

            ResultadoEnvioEncuestasDTO r = await s.EnviarPendientes("1");

            Assert.IsTrue(r.Encendido);
            Assert.AreEqual(ServicioEnvioEncuestas.MENSAJE_SIN_TABLAS, r.Avisos.Single());
            A.CallTo(() => repo.LeerPendientes(A<string>._, A<DateTime>._, A<DateTime>._, A<int>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ ensayo

        [DataTestMethod]
        [DataRow(null)]
        [DataRow("cliente@gmail.com")]
        [DataRow("carlos@nuevavision.es.ejemplo.com")]
        public void Ensayo_FueraDeLaCasa_NoSeManda(string para)
        {
            ServicioEnvioEncuestas s = Envio(null);

            Assert.IsNull(s.Ensayo(new EnsayoEncuestaRequest { Para = para }, "Carlos", out string motivo));
            Assert.IsNotNull(motivo);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Ensayo_ALaCasa_UnaMuestraConEnlaceQueFunciona_ApuntadaComoEnsayo()
        {
            ServicioEnvioEncuestas s = Envio(null);

            EnsayoEncuestaDTO r = s.Ensayo(new EnsayoEncuestaRequest { Para = " carlos@nuevavision.es ", Origen = "VendedorCambioFicha" }, "Carlos", out string motivo);

            Assert.IsNull(motivo);
            Assert.IsTrue(r.Enviado);
            Assert.AreEqual("carlos@nuevavision.es", correos.Single().To.Single().Address);
            StringAssert.StartsWith(r.Asunto, "[ENSAYO] ");
            StringAssert.Contains(r.Pregunta, "Paloma Sánchez");
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>.That.Matches(e => e.Ensayo && e.EncuestaId == null && e.Usuario == "Carlos")))
                .MustHaveHappenedOnceExactly();
            Assert.IsFalse(r.Url.EndsWith(ServicioEnvioEncuestas.ENLACE_DE_MUESTRA));
            A.CallTo(() => lector.LeerContexto(A<string>._, A<IReadOnlyCollection<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Ensayo_SinTablas_SeMandaConUnEnlaceQueNoVale()
        {
            ServicioEnvioEncuestas s = Envio(null);
            A.CallTo(() => repo.ExistenTablas()).Returns(false);

            EnsayoEncuestaDTO r = s.Ensayo(new EnsayoEncuestaRequest { Para = "carlos@nuevavision.es" }, "Carlos", out _);

            Assert.IsTrue(r.Enviado);
            StringAssert.EndsWith(r.Url, ServicioEnvioEncuestas.ENLACE_DE_MUESTRA);
            Assert.AreEqual(1, r.Avisos.Count);
            A.CallTo(() => repo.Registrar(A<EnvioEncuestaGuardado>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ resultados

        [TestMethod]
        public void Resultados_PorVendedorYPorEvento_ContestadasSinDudosasNiFallidas()
        {
            var filas = new List<FilaResultadoEncuesta>
            {
                new FilaResultadoEncuesta { EnvioId = 1, Vendedor = "NV", NombreVendedor = "Nesto", Origen = "EntregaPedido", Tema = "PreparacionEntrega", Nota = NotaEncuesta.Excelente, Comentario = "Muy rápido", EnviadaEl = AHORA },
                new FilaResultadoEncuesta { EnvioId = 2, Vendedor = "NV", Origen = "EntregaPedido", Tema = "PreparacionEntrega", Nota = NotaEncuesta.Mal },
                new FilaResultadoEncuesta { EnvioId = 3, Vendedor = "NV", Origen = "EntregaPedido", Tema = "PreparacionEntrega", Nota = NotaEncuesta.Bien, Dudosa = true },
                new FilaResultadoEncuesta { EnvioId = 4, Vendedor = "PA", Origen = "VendedorCambioFicha", Tema = "Vendedor" },
                new FilaResultadoEncuesta { EnvioId = 5, Vendedor = "PA", Origen = "VendedorCambioFicha", Tema = "Vendedor", Error = "SMTP" }
            };

            ResultadosEncuestasDTO r = ReglaResultadosEncuestas.Resumir(filas, AHORA.Date, AHORA.Date.AddDays(1));

            Assert.AreEqual(4, r.Total.Enviadas);
            Assert.AreEqual(2, r.Total.Contestadas);
            Assert.AreEqual(50m, r.Total.PorcentajeRespuesta);
            Assert.AreEqual(1, r.Fallidas);
            Assert.AreEqual(1, r.Dudosas);
            Assert.AreEqual(1, r.Total.Notas.Mal);
            Assert.AreEqual(1, r.Total.Notas.Excelente);
            Assert.AreEqual(0, r.Total.Notas.Bien, "La dudosa no cuenta");
            Assert.AreEqual(50m, r.Total.PorcentajeBienOExcelente);
            GrupoResultadoEncuestaDTO nv = r.PorVendedor.Single(g => g.Clave == "NV");
            Assert.AreEqual("Nesto", nv.Nombre);
            Assert.AreEqual(3, nv.Enviadas);
            GrupoResultadoEncuestaDTO pa = r.PorVendedor.Single(g => g.Clave == "PA");
            Assert.AreEqual(1, pa.Enviadas);
            Assert.IsNull(pa.PorcentajeBienOExcelente);
            Assert.AreEqual(2, r.PorOrigen.Count);
            Assert.AreEqual("Muy rápido", r.ComentariosRecibidos.Single().Comentario);
            Assert.AreEqual("Excelente", r.ComentariosRecibidos.Single().Nota);
        }

        [TestMethod]
        public void LectorDeResultados_NotaNulaYFueraDeRango()
        {
            var t = new DataTable();
            foreach (string c in new[] { "EnvioId", "Cliente", "Contacto", "Tema", "Origen", "Pedido", "Vendedor", "NombreVendedor", "Canal", "EnviadaEl", "Error", "Nota", "Comentario", "RespondidaEl", "Dudosa" })
            {
                _ = t.Columns.Add(c, c == "EnviadaEl" || c == "RespondidaEl" ? typeof(DateTime) : c == "Dudosa" ? typeof(bool) : c == "EnvioId" || c == "Pedido" || c == "Nota" ? typeof(int) : typeof(string));
            }
            _ = t.Rows.Add(1, "40483", "0", "PreparacionEntrega", "EntregaPedido", 930001, "NV", "Nesto", "Correo", AHORA, DBNull.Value, 4, "Bien", AHORA, false);
            _ = t.Rows.Add(2, "40483", "0", "PreparacionEntrega", "EntregaPedido", DBNull.Value, "NV", DBNull.Value, "Correo", AHORA, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);

            List<FilaResultadoEncuesta> filas = RepositorioEnvioEncuestasSql.LeerResultados(t.CreateDataReader());

            Assert.AreEqual(NotaEncuesta.Excelente, filas[0].Nota);
            Assert.AreEqual(930001, filas[0].Pedido);
            Assert.IsNull(filas[1].Nota);
            Assert.IsNull(filas[1].RespondidaEl);
            Assert.IsFalse(filas[1].Dudosa);
        }

        // ------------------------------------------------------------ página pública

        private IRepositorioEnvioEncuestas repoPublico;
        private EnvioEncuestaGuardado envioPublico;
        private string enlacePublico;

        private ServicioRespuestaEncuestas Publico(DateTime? ahora = null)
        {
            repoPublico = A.Fake<IRepositorioEnvioEncuestas>();
            enlacePublico = EnlaceEncuesta.Crear(SECRETO, out string huella);
            envioPublico = new EnvioEncuestaGuardado
            {
                Id = 42, Empresa = "1", Cliente = "40483", Huella = huella, Pregunta = "¿Qué le parecieron la preparación y la entrega de su pedido 930001?",
                EnviadaEl = AHORA.AddDays(-1), Caduca = AHORA.AddDays(29)
            };
            A.CallTo(() => repoPublico.LeerEnvio(A<string>._)).Returns(null);
            A.CallTo(() => repoPublico.LeerRespuesta(A<int>._)).Returns(null);
            A.CallTo(() => repoPublico.LeerEnvio(huella)).Returns(envioPublico);
            return new ServicioRespuestaEncuestas(() => repoPublico, () => ahora ?? AHORA, () => SECRETO, _ => { });
        }

        private const string MOVIL = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1";

        [TestMethod]
        public void Publico_Boton_ApuntaLaNotaYDaLasGracias_YElMismoBotonNoVuelveAGuardar()
        {
            ServicioRespuestaEncuestas s = Publico();

            PaginaEncuestaResultado r = s.Responder(enlacePublico, "4", MOVIL, "1.2.3.4");

            Assert.AreEqual(HttpStatusCode.OK, r.Estado);
            StringAssert.Contains(r.Html, "Gracias");
            StringAssert.Contains(r.Html, "comentario");
            StringAssert.Contains(r.Html, "prefers-color-scheme");
            A.CallTo(() => repoPublico.GuardarRespuesta(A<RespuestaEncuestaGuardada>.That.Matches(x => x.EnvioId == 42 && x.Nota == NotaEncuesta.Excelente)))
                .MustHaveHappenedOnceExactly();

            A.CallTo(() => repoPublico.LeerRespuesta(42)).Returns(new RespuestaEncuestaGuardada { EnvioId = 42, Nota = NotaEncuesta.Excelente, RespondidaEl = AHORA, ModificadaEl = AHORA });
            _ = s.Responder(enlacePublico, "4", MOVIL, "1.2.3.4");

            A.CallTo(() => repoPublico.GuardarRespuesta(A<RespuestaEncuestaGuardada>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Publico_NavegadorAutomaticoONotaRara_SoloEnseñaLaPregunta()
        {
            ServicioRespuestaEncuestas s = Publico();

            PaginaEncuestaResultado bot = s.Responder(enlacePublico, "1", "Mozilla/5.0 Barracuda Sentinel", "1.2.3.4");
            PaginaEncuestaResultado rara = s.Responder(enlacePublico, "7", MOVIL, "1.2.3.4");

            Assert.AreEqual(HttpStatusCode.OK, bot.Estado);
            StringAssert.Contains(bot.Html, "Pulse la respuesta");
            StringAssert.Contains(rara.Html, "Pulse la respuesta");
            A.CallTo(() => repoPublico.GuardarRespuesta(A<RespuestaEncuestaGuardada>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Publico_EnlaceInventado_PaginaAmableSinTocarLaBD()
        {
            ServicioRespuestaEncuestas s = Publico();

            PaginaEncuestaResultado r = s.Abrir("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "1.2.3.4");

            Assert.AreEqual(HttpStatusCode.NotFound, r.Estado);
            StringAssert.Contains(r.Html, "No encontramos esta encuesta");
            A.CallTo(repoPublico).MustNotHaveHappened();
        }

        [TestMethod]
        public void Publico_Caducado_PaginaAmable_NoApunta()
        {
            ServicioRespuestaEncuestas s = Publico(AHORA.AddDays(31));

            PaginaEncuestaResultado r = s.Responder(enlacePublico, "2", MOVIL, "1.2.3.4");

            Assert.AreEqual(HttpStatusCode.Gone, r.Estado);
            StringAssert.Contains(r.Html, "ya está cerrada");
            A.CallTo(() => repoPublico.GuardarRespuesta(A<RespuestaEncuestaGuardada>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Publico_FirmaBuenaPeroNoEstaEnLaBD_NoValido()
        {
            ServicioRespuestaEncuestas s = Publico();
            string otro = EnlaceEncuesta.Crear(SECRETO, out _);

            Assert.AreEqual(HttpStatusCode.NotFound, s.Abrir(otro, "1.2.3.4").Estado);
        }

        [TestMethod]
        public void Publico_FallaLaBD_PaginaAmable503()
        {
            ServicioRespuestaEncuestas s = Publico();
            A.CallTo(() => repoPublico.LeerEnvio(A<string>._)).Throws(new InvalidOperationException("Invalid object name 'dbo.CalidadEncuestasEnvios'"));

            PaginaEncuestaResultado r = s.Abrir(enlacePublico, "1.2.3.4");

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.Estado);
            Assert.IsFalse(r.Html.Contains("Invalid object name"));
        }

        [TestMethod]
        public void Publico_Comentario_SoloConNota()
        {
            ServicioRespuestaEncuestas s = Publico();

            PaginaEncuestaResultado sinNota = s.Comentar(enlacePublico, "Hola", "1.2.3.4");
            A.CallTo(() => repoPublico.LeerRespuesta(42)).Returns(new RespuestaEncuestaGuardada { EnvioId = 42, Nota = NotaEncuesta.Bien });
            PaginaEncuestaResultado conNota = s.Comentar(enlacePublico, "  Tardó un poco  ", "1.2.3.4");

            StringAssert.Contains(sinNota.Html, "Pulse la respuesta");
            StringAssert.Contains(conNota.Html, "Gracias por su comentario");
            A.CallTo(() => repoPublico.GuardarComentario(42, "Tardó un poco", AHORA)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Publico_Baja_DeLasEncuestasDeEseCliente_SalvoEnLosEnsayos()
        {
            ServicioRespuestaEncuestas s = Publico();

            StringAssert.Contains(s.DarDeBaja(enlacePublico, "1.2.3.4").Html, "No le enviaremos más encuestas");
            A.CallTo(() => repoPublico.DarDeBaja("1", "40483", A<string>._, ServicioRespuestaEncuestas.USUARIO_BAJA)).MustHaveHappenedOnceExactly();

            envioPublico.Ensayo = true;
            _ = s.DarDeBaja(enlacePublico, "1.2.3.4");
            A.CallTo(() => repoPublico.DarDeBaja(A<string>._, A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Publico_TopePorIp_429Amable()
        {
            ServicioRespuestaEncuestas s = Publico();
            for (int i = 0; i < LimitesEncuestas.PorIp.Maximo; i++)
            {
                Assert.AreEqual(HttpStatusCode.OK, s.Abrir(enlacePublico, "9.9.9.9").Estado);
            }

            PaginaEncuestaResultado r = s.Abrir(enlacePublico, "9.9.9.9");

            Assert.AreEqual(429, (int)r.Estado);
            StringAssert.Contains(r.Html, "Espere");
            Assert.AreEqual(HttpStatusCode.OK, s.Abrir(enlacePublico, "8.8.8.8").Estado, "Otra IP sigue pudiendo");
        }

        [TestMethod]
        public void ControladorPublico_PaginaSinCacheNiIndexar()
        {
            HttpResponseMessage r = EncuestaPublicaController.Pagina(new PaginaEncuestaResultado { Estado = HttpStatusCode.Gone, Html = "<p>x</p>" });

            Assert.AreEqual(HttpStatusCode.Gone, r.StatusCode);
            Assert.AreEqual("text/html", r.Content.Headers.ContentType.MediaType);
            Assert.IsTrue(r.Headers.CacheControl.NoStore);
            Assert.AreEqual("noindex, nofollow", r.Headers.GetValues("X-Robots-Tag").Single());
            Assert.AreEqual("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
        }

        [TestMethod]
        public void ControladorPublico_GetNota_UsaElAgenteDelNavegador()
        {
            ServicioRespuestaEncuestas s = Publico();
            var c = new EncuestaPublicaController(() => s) { Request = new HttpRequestMessage() };
            c.Request.Headers.UserAgent.ParseAdd(MOVIL);

            HttpResponseMessage r = c.GetNota(enlacePublico, "3");

            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            A.CallTo(() => repoPublico.GuardarRespuesta(A<RespuestaEncuestaGuardada>.That.Matches(x => x.Nota == NotaEncuesta.Bien))).MustHaveHappenedOnceExactly();
        }

        // ------------------------------------------------------------ endpoints autenticados

        private CalidadEncuestasController Controlador(ServicioEnvioEncuestas envio, params string[] roles) =>
            new CalidadEncuestasController(() => A.Fake<IServicioEncuestas>(), () => AHORA.Date, () => envio)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [TestMethod]
        public void Endpoints_SinGrupo_403_YNoMandaNada()
        {
            ServicioEnvioEncuestas s = Envio(null);
            CalidadEncuestasController c = Controlador(s, "Vendedores");

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)c.GetCorreo()).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)c.PostEnsayo(new EnsayoEncuestaRequest { Para = "carlos@nuevavision.es" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)c.GetResultados()).StatusCode);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Endpoints_Direccion_CorreoHtml_EnsayoYResultados()
        {
            ServicioEnvioEncuestas s = Envio(null);
            A.CallTo(() => repo.LeerResultados(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new List<FilaResultadoEncuesta>());
            CalidadEncuestasController c = Controlador(s, "Dirección");

            var html = (ResponseMessageResult)c.GetCorreo("CobroPrimerGiro");
            StringAssert.Contains(html.Response.Content.ReadAsStringAsync().Result, "facturas y recibos");
            Assert.IsInstanceOfType(c.PostEnsayo(new EnsayoEncuestaRequest { Para = "cliente@gmail.com" }), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(c.PostEnsayo(new EnsayoEncuestaRequest { Para = "carlos@nuevavision.es" }), typeof(OkNegotiatedContentResult<EnsayoEncuestaDTO>));
            var resultados = (OkNegotiatedContentResult<ResultadosEncuestasDTO>)c.GetResultados();
            Assert.AreEqual(AHORA.Date.AddDays(1), resultados.Content.Hasta);
            Assert.AreEqual(AHORA.Date.AddDays(1 - CalidadEncuestasController.DIAS_POR_DEFECTO), resultados.Content.Desde);
            StringAssert.Contains(resultados.Content.Avisos.Single(), "apagado");
            Assert.IsInstanceOfType(c.GetResultados(new DateTime(2026, 12, 10), new DateTime(2026, 12, 1)), typeof(BadRequestErrorMessageResult));
        }
    }
}
