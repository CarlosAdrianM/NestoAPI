using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes.Bienvenida;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>NestoAPI#911: el correo de bienvenida de los clientes nuevos (solo plantilla y ensayo; nunca va a un cliente).</summary>
    [TestClass]
    public class CorreoBienvenidaClienteTests
    {
        private IRepositorioCorreoBienvenida repositorio;
        private IServicioCorreoElectronico correo;
        private List<string> destinatarios;
        private string asuntoEnviado;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioCorreoBienvenida>();
            correo = A.Fake<IServicioCorreoElectronico>();
            destinatarios = new List<string>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) =>
            {
                destinatarios.AddRange(m.To.Select(t => t.Address));
                destinatarios.AddRange(m.CC.Select(t => t.Address));
                destinatarios.AddRange(m.Bcc.Select(t => t.Address));
                asuntoEnviado = m.Subject;
            }).Returns(true);
            A.CallTo(() => repositorio.LeerFicha("1", "15191", A<string>._)).Returns(Ficha());
            A.CallTo(() => repositorio.ClienteConElQueEntra("cliente@peluqueria.es", "B12345678")).Returns("15191");
        }

        private static FichaCorreoBienvenida Ficha(string email = "cliente@peluqueria.es", string nif = "B12345678", short? estado = 0)
        {
            var ficha = new FichaCorreoBienvenida { Cliente = "15191", Contacto = "0", Nombre = "PELUQUERÍA PRUEBA", Nif = nif, Estado = estado };
            if (email != null)
            {
                ficha.Personas.Add(new PersonaCorreoBienvenida { Numero = "1", Nombre = "ANA", Email = email, EnviarBoletin = true });
            }
            return ficha;
        }

        private ServicioCorreoBienvenida Servicio() => new ServicioCorreoBienvenida(repositorio, correo);

        // --- Plantilla ---

        [TestMethod]
        public void Plantilla_ExplicaComoEntrarConCorreoYNif_YEnlazaAGooglePlayConUtm()
        {
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "ana@peluqueria.es" });

            StringAssert.Contains(html, "<strong>ana@peluqueria.es</strong>");
            StringAssert.Contains(html, "NIF");
            StringAssert.Contains(html, "código de 6 cifras");
            StringAssert.Contains(html, WebUtility.HtmlEncode(EnlacesTienda.GooglePlay(PlantillaCorreoBienvenida.UTM_SOURCE)));
            StringAssert.Contains(html, "utm_source%3D" + PlantillaCorreoBienvenida.UTM_SOURCE);
            foreach (string ventaja in PlantillaCorreoBienvenida.Ventajas)
            {
                StringAssert.Contains(html, ventaja);
            }
        }

        [TestMethod]
        public void Plantilla_ModoClaroYOscuro_YTablasParaOutlook()
        {
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "a@b.es" });

            StringAssert.Contains(html, "<meta name=\"color-scheme\" content=\"light dark\">");
            StringAssert.Contains(html, "@media (prefers-color-scheme: dark)");
            StringAssert.Contains(html, "[data-ogsc]");
            StringAssert.Contains(html, "role=\"presentation\"");
        }

        [TestMethod]
        public void Plantilla_DeUsted_SinPrecios_YConTildes()
        {
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "a@b.es" });

            Assert.IsFalse(html.Contains("€"), "sin precios");
            Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(html, @"\b(tu|tus|te|puedes|descarga tu)\b"), "de usted, nunca de tú");
            StringAssert.Contains(html, "Le damos la bienvenida");
            StringAssert.Contains(html, "Nueva Visión");
            StringAssert.Contains(html, "Cómo entrar");
        }

        [TestMethod]
        public void Plantilla_CorreoConCaracteresRaros_SeEscapa_YSinCorreoNoQuedaHueco()
        {
            string conRaros = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "<script>@x.es" });
            string sinCorreo = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida());

            Assert.IsFalse(conRaros.Contains("<script>"));
            StringAssert.Contains(sinCorreo, "el que nos dio al darse de alta");
            Assert.IsFalse(sinCorreo.Contains("<strong></strong>"));
        }

        // --- Destino del ensayo ---

        [TestMethod]
        public void Destino_SoloDireccionesDeLaCasa()
        {
            Assert.IsNull(ReglaDestinoEnsayoBienvenida.Motivo("carlos@nuevavision.es"));
            Assert.IsNull(ReglaDestinoEnsayoBienvenida.Motivo("  Marketing@NuevaVision.es "));
            Assert.AreEqual(ReglaDestinoEnsayoBienvenida.MENSAJE_SIN_DESTINO, ReglaDestinoEnsayoBienvenida.Motivo(" "));
            Assert.AreEqual(ReglaDestinoEnsayoBienvenida.MENSAJE_DESTINO_EXTERNO, ReglaDestinoEnsayoBienvenida.Motivo("cliente@peluqueria.es"));
            Assert.AreEqual(ReglaDestinoEnsayoBienvenida.MENSAJE_DESTINO_EXTERNO, ReglaDestinoEnsayoBienvenida.Motivo("x@nuevavision.es.malo.com"));
            Assert.IsNotNull(ReglaDestinoEnsayoBienvenida.Motivo("carlos@nuevavision.es, cliente@peluqueria.es"), "nunca dos destinatarios");
            Assert.IsNotNull(ReglaDestinoEnsayoBienvenida.Motivo("no es un correo"));
        }

        // --- Ensayo ---

        [TestMethod]
        public async Task Ensayo_VaSoloALaDireccionDePrueba_NuncaAlCliente()
        {
            CorreoBienvenidaEnsayoDTO r = await Servicio().Ensayo("1", "15191", null, "carlos@nuevavision.es", "Carlos");

            Assert.IsTrue(r.Enviado);
            CollectionAssert.AreEqual(new[] { "carlos@nuevavision.es" }, destinatarios, "ni el cliente, ni copias");
            StringAssert.StartsWith(asuntoEnviado, "[ENSAYO]");
            Assert.AreEqual("cliente@peluqueria.es", r.EmailCliente);
            Assert.IsTrue(r.PuedeEntrar.Value);
            Assert.IsFalse(r.DeBajaDeTodo);
            Assert.IsTrue(r.AceptaBoletin);
        }

        [TestMethod]
        public async Task Ensayo_ElCorreoYElNifLlevanAOtroCliente_NoPuedeEntrar()
        {
            A.CallTo(() => repositorio.ClienteConElQueEntra("cliente@peluqueria.es", "B12345678")).Returns("99999");

            CorreoBienvenidaEnsayoDTO r = await Servicio().Ensayo("1", "15191", null, "carlos@nuevavision.es", "Carlos");

            Assert.IsFalse(r.PuedeEntrar.Value);
            StringAssert.Contains(r.MotivoNoPuedeEntrar, "99999");
            Assert.IsTrue(r.Enviado, "es un ensayo: se manda igual");
        }

        [TestMethod]
        public async Task Ensayo_SinCorreoOSinNif_NoPuedeEntrar_YNoPreguntaAlLogin()
        {
            A.CallTo(() => repositorio.LeerFicha("1", "2", A<string>._)).Returns(Ficha(email: null));
            A.CallTo(() => repositorio.LeerFicha("1", "3", A<string>._)).Returns(Ficha(nif: " "));

            CorreoBienvenidaEnsayoDTO sinCorreo = await Servicio().Ensayo("1", "2", null, "carlos@nuevavision.es", "Carlos");
            CorreoBienvenidaEnsayoDTO sinNif = await Servicio().Ensayo("1", "3", null, "carlos@nuevavision.es", "Carlos");

            Assert.IsFalse(sinCorreo.PuedeEntrar.Value);
            Assert.IsFalse(sinNif.PuedeEntrar.Value);
            A.CallTo(() => repositorio.ClienteConElQueEntra(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Ensayo_DeBajaDeTodo_SeAvisa()
        {
            A.CallTo(() => repositorio.EstaDeBajaDeTodo("1", "15191", "cliente@peluqueria.es")).Returns(true);

            CorreoBienvenidaEnsayoDTO r = await Servicio().Ensayo(null, "15191", null, "carlos@nuevavision.es", "Carlos");

            Assert.IsTrue(r.DeBajaDeTodo);
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("baja")));
        }

        [TestMethod]
        public async Task Ensayo_FichaDeBaja_SeAvisa()
        {
            A.CallTo(() => repositorio.LeerFicha("1", "4", A<string>._)).Returns(Ficha(estado: -1));

            CorreoBienvenidaEnsayoDTO r = await Servicio().Ensayo("1", "4", null, "carlos@nuevavision.es", "Carlos");

            Assert.IsTrue(r.Avisos.Any(a => a.Contains("no está de alta")));
        }

        [TestMethod]
        public async Task Ensayo_ClienteQueNoExiste_NullYNoSeManda()
        {
            A.CallTo(() => repositorio.LeerFicha("1", "0", A<string>._)).Returns((FichaCorreoBienvenida)null);

            Assert.IsNull(await Servicio().Ensayo("1", "0", null, "carlos@nuevavision.es", "Carlos"));
            Assert.IsNull(await Servicio().Html("1", "0", null));
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Html_ConElCorreoDeLaFicha_NoMandaNada()
        {
            string html = await Servicio().Html("1", "15191", null);

            StringAssert.Contains(html, "cliente@peluqueria.es");
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        // --- Controlador ---

        private CorreoBienvenidaClientesController Controlador(string grupo)
            => new CorreoBienvenidaClientesController(Servicio())
            {
                User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), grupo == null ? new string[0] : new[] { grupo })
            };

        [TestMethod]
        public void Controlador_Authorize_CerradoATienda_YRutas()
        {
            System.Type tipo = typeof(CorreoBienvenidaClientesController);
            Assert.IsTrue(tipo.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(tipo.GetCustomAttributes(typeof(NestoAPI.Infraestructure.Seguridad.CerradoAClientesTiendaAttribute), true).Any());
            var get = (RouteAttribute)tipo.GetMethod(nameof(CorreoBienvenidaClientesController.GetCorreoBienvenida)).GetCustomAttributes(typeof(RouteAttribute), true).Single();
            var post = (RouteAttribute)tipo.GetMethod(nameof(CorreoBienvenidaClientesController.PostEnsayo)).GetCustomAttributes(typeof(RouteAttribute), true).Single();
            Assert.AreEqual("api/Clientes/{empresa}/{cliente}/CorreoBienvenida", get.Template);
            Assert.AreEqual("api/Clientes/{empresa}/{cliente}/CorreoBienvenida/Ensayo", post.Template);
        }

        [TestMethod]
        public async Task Controlador_SinSerDireccionNiInformatica_403YNoSeManda()
        {
            var get = await Controlador("Vendedores").GetCorreoBienvenida("1", "15191") as NegotiatedContentResult<string>;
            var post = await Controlador("Vendedores").PostEnsayo("1", "15191", new PeticionEnsayoCorreoBienvenidaDTO { Para = "carlos@nuevavision.es" })
                as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, get.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, post.StatusCode);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_ParaDeFuera_400YNoSeManda()
        {
            var r = await Controlador(Constantes.GruposSeguridad.DIRECCION)
                .PostEnsayo("1", "15191", new PeticionEnsayoCorreoBienvenidaDTO { Para = "cliente@peluqueria.es" }) as BadRequestErrorMessageResult;

            Assert.AreEqual(ReglaDestinoEnsayoBienvenida.MENSAJE_DESTINO_EXTERNO, r.Message);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_Informatica_EnsayoOk_Y404SiNoExiste()
        {
            A.CallTo(() => repositorio.LeerFicha("1", "0", A<string>._)).Returns((FichaCorreoBienvenida)null);

            var ok = await Controlador(Constantes.GruposSeguridad.INFORMATICA)
                .PostEnsayo("1", "15191", new PeticionEnsayoCorreoBienvenidaDTO { Para = "carlos@nuevavision.es" })
                as OkNegotiatedContentResult<CorreoBienvenidaEnsayoDTO>;
            var noExiste = await Controlador(Constantes.GruposSeguridad.INFORMATICA).GetCorreoBienvenida("1", "0") as NegotiatedContentResult<string>;

            Assert.IsTrue(ok.Content.Enviado);
            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
        }
    }
}
