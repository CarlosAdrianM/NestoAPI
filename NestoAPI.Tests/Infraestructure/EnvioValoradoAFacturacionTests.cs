using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.EnvioDocumentosCorreo;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Incidencia 1534 (Carlos 01/12/26): el pedido CON precios a un cliente «sin valorar», solo al correo de facturación (cargo 22)
    /// y con confirmación. La descarga sigue sin precios.
    /// </summary>
    [TestClass]
    public class EnvioValoradoAFacturacionTests
    {
        private const short CARGO_22 = Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO;

        private IProveedorDocumentosCorreo proveedor;
        private IServicioCorreoElectronico servicioCorreo;
        private GestorEnvioDocumentosCorreo gestor;
        private MailMessage enviado;
        private string registro;

        private static PersonaCorreoFacturacion Persona(string nombre, string correo, short cargo, short estado = 0)
            => new PersonaCorreoFacturacion { Nombre = nombre, Correo = correo, Cargo = cargo, Estado = estado };

        private static DatosValoradoFacturacion Datos(bool albaranValorado, params PersonaCorreoFacturacion[] personas) => new DatosValoradoFacturacion
        {
            Cliente = "15191",
            Contacto = "0",
            AlbaranValorado = albaranValorado,
            Personas = personas.ToList()
        };

        [TestInitialize]
        public void Inicializar()
        {
            proveedor = A.Fake<IProveedorDocumentosCorreo>();
            servicioCorreo = A.Fake<IServicioCorreoElectronico>();
            enviado = null;
            registro = null;
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) =>
            {
                enviado = new MailMessage { Subject = m.Subject, From = m.From };
                foreach (MailAddress to in m.To) { enviado.To.Add(to); }
                foreach (MailAddress cc in m.CC) { enviado.CC.Add(cc); }
                return true;
            });
            A.CallTo(() => proveedor.PdfPedidoValorado("1", 929498, A<string>._)).Returns(Task.FromResult(new DocumentoParaCorreo
            {
                Pdf = new byte[] { 0x25, 0x50, 0x44, 0x46 },
                NombreFichero = "Pedido_929498.pdf",
                Cliente = "15191",
                Contacto = "0",
                Remitente = new MailAddress("administracion@nuevavision.es")
            }));
            A.CallTo(() => proveedor.DatosRemitenteUsuario(A<string>._, A<string>._)).Returns(null);
            A.CallTo(() => proveedor.CorreoUsuario("NUEVAVISION\\Paloma")).Returns("paloma@nuevavision.es");
            A.CallTo(() => proveedor.RegistrarEnvio(A<string>._, A<string>._, A<string>._, A<string>._))
                .Invokes((string t, string d, string desc, string u) => registro = desc)
                .Returns(Task.CompletedTask);
            gestor = new GestorEnvioDocumentosCorreo(proveedor, servicioCorreo);
        }

        private void ConDatos(DatosValoradoFacturacion datos)
            => A.CallTo(() => proveedor.DatosValoradoFacturacion("1", 929498)).Returns(Task.FromResult(datos));

        // ----- La regla (pura) -----

        [TestMethod]
        public void Destinatarios_SoloCargo22ActivosYConCorreoValido_SinCaerALaPrimeraPersona()
        {
            var r = ReglaValoradoAFacturacion.Destinatarios(new[]
            {
                Persona("Empleada", "empleada@cliente.es", 14),
                Persona("Dueña", "duena@cliente.es", CARGO_22),
                Persona("Baja", "baja@cliente.es", CARGO_22, estado: -1),
                Persona("Mal escrito", "no-es-un-correo", CARGO_22),
                Persona("Dueña otra vez", "DUENA@cliente.es", CARGO_22)
            });

            CollectionAssert.AreEqual(new[] { "duena@cliente.es" }, r.Correos);
            Assert.AreEqual("Dueña", r.Nombre);
            Assert.AreEqual(0, ReglaValoradoAFacturacion.Destinatarios(new[] { Persona("Empleada", "empleada@cliente.es", 14) }).Correos.Count);
        }

        [TestMethod]
        public void NecesitaConfirmacion_SoloConLaFichaSinValorar()
        {
            Assert.IsTrue(ReglaValoradoAFacturacion.NecesitaConfirmacion(albaranValorado: false));
            Assert.IsFalse(ReglaValoradoAFacturacion.NecesitaConfirmacion(albaranValorado: true));
        }

        [TestMethod]
        public void Evaluar_SinValorarConCargo22_SePuedeConAvisoYConfirmacion()
        {
            var r = ReglaValoradoAFacturacion.Evaluar(Datos(false, Persona("Dueña", "duena@cliente.es", CARGO_22)), 929498);

            Assert.IsTrue(r.SePuede);
            Assert.IsNull(r.Motivo);
            Assert.IsTrue(r.NecesitaConfirmacion);
            Assert.AreEqual("La ficha de este cliente indica que sus documentos van sin valorar (sin precios). " +
                "Se enviará con precios únicamente a duena@cliente.es. Confirme para continuar.", r.Aviso);
        }

        [TestMethod]
        public void Evaluar_PedidoQueNoSeDescarga_NoSePuedeConElMensajeDeLaRegla()
        {
            DatosValoradoFacturacion datos = Datos(true, Persona("Dueña", "duena@cliente.es", CARGO_22));
            datos.NoSeSirve = true;

            var r = ReglaValoradoAFacturacion.Evaluar(datos, 929498);

            Assert.IsFalse(r.SePuede);
            Assert.AreEqual(ReglaDocumentoNoDescargable.Mensaje("929498"), r.Motivo);
        }

        [TestMethod]
        public void Evaluar_NotaDeEntrega_NoSePuede()
        {
            DatosValoradoFacturacion datos = Datos(true, Persona("Dueña", "duena@cliente.es", CARGO_22));
            datos.NotaEntrega = true;

            Assert.AreEqual(ReglaValoradoAFacturacion.MotivoNotaEntrega(929498), ReglaValoradoAFacturacion.Evaluar(datos, 929498).Motivo);
        }

        [TestMethod]
        public void PonerPreciosPedido_SinForzarEsLaReglaDeSiempreYForzarSoloCambiaLaFichaSinValorar()
        {
            string pedido = Constantes.Facturas.TiposDocumento.PEDIDO;
            Assert.IsFalse(GestorFacturas.PonerPreciosPedido(pedido, false, false, false), "La descarga de un cliente sin valorar, sin precios");
            Assert.IsTrue(GestorFacturas.PonerPreciosPedido(pedido, false, true, false));
            Assert.IsTrue(GestorFacturas.PonerPreciosPedido(Constantes.Facturas.TiposDocumento.FACTURA_PROFORMA, false, false, false));
            Assert.IsTrue(GestorFacturas.PonerPreciosPedido(pedido, false, false, true), "Solo el envío a facturación");
            Assert.IsFalse(GestorFacturas.PonerPreciosPedido(Constantes.Facturas.TiposDocumento.NOTA_ENTREGA, true, false, true), "La nota de entrega nunca");
        }

        // ----- El envío -----

        [TestMethod]
        public async Task Ensayo_NoEnviaYDiceAQuien()
        {
            ConDatos(Datos(false, Persona("Dueña", "duena@cliente.es", CARGO_22)));

            var r = await gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Ensayo = true }, "NUEVAVISION\\Paloma");

            Assert.IsTrue(r.SePuede);
            Assert.IsFalse(r.Enviado);
            Assert.IsFalse(r.AlbaranValorado);
            CollectionAssert.AreEqual(new[] { "duena@cliente.es" }, r.Destinatarios);
            Assert.AreEqual("Dueña", r.NombreContacto);
            Assert.IsNotNull(r.Aviso);
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
            A.CallTo(() => proveedor.PdfPedidoValorado(A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinCargo22_EnsayoDiceQueNoYEnviarDa400()
        {
            ConDatos(Datos(false, Persona("Empleada", "empleada@cliente.es", 14)));

            var ensayo = await gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Ensayo = true }, "NUEVAVISION\\Paloma");
            Assert.IsFalse(ensayo.SePuede);
            Assert.AreEqual(ReglaValoradoAFacturacion.MotivoSinCargoFacturacion("0"), ensayo.Motivo);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Confirmado = true }, "NUEVAVISION\\Paloma"));
            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinValorarSinConfirmar_Da409ConElAvisoYNoEnvia()
        {
            ConDatos(Datos(false, Persona("Dueña", "duena@cliente.es", CARGO_22)));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO(), "NUEVAVISION\\Paloma"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.Contains(ex.Message, "Confirme para continuar");
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinValorarConfirmado_EnviaConPreciosSoloAlCargo22ConCopiaAlUsuarioYDejaRastro()
        {
            ConDatos(Datos(false, Persona("Empleada", "empleada@cliente.es", 14), Persona("Dueña", "duena@cliente.es", CARGO_22)));

            var r = await gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Confirmado = true }, "NUEVAVISION\\Paloma");

            Assert.IsTrue(r.Enviado);
            Assert.AreEqual("Pedido_929498.pdf", r.Adjunto);
            CollectionAssert.AreEqual(new[] { "duena@cliente.es" }, enviado.To.Select(t => t.Address).ToList());
            CollectionAssert.AreEqual(new[] { "paloma@nuevavision.es" }, enviado.CC.Select(t => t.Address).ToList());
            Assert.AreEqual("Pedido nº 929498", enviado.Subject);
            A.CallTo(() => proveedor.PdfPedidoValorado("1", 929498, "NUEVAVISION\\Paloma")).MustHaveHappenedOnceExactly();
            A.CallTo(() => proveedor.PdfPedido(A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
            StringAssert.Contains(registro, "«sin valorar», confirmado por el usuario");
            StringAssert.Contains(registro, "duena@cliente.es");
        }

        [TestMethod]
        public async Task ClienteValorado_EnviaSinPedirConfirmacion()
        {
            ConDatos(Datos(true, Persona("Dueña", "duena@cliente.es", CARGO_22)));

            var r = await gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO(), "NUEVAVISION\\Paloma");

            Assert.IsTrue(r.Enviado);
            Assert.IsFalse(r.NecesitaConfirmacion);
            Assert.IsNull(r.Aviso);
            StringAssert.Contains(registro, "ficha valorada");
        }

        [TestMethod]
        public async Task PedidoSinDocumentosDescargables_Da403()
        {
            DatosValoradoFacturacion datos = Datos(true, Persona("Dueña", "duena@cliente.es", CARGO_22));
            datos.NoSeSirve = true;
            ConDatos(datos);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Confirmado = true }, "NUEVAVISION\\Paloma"));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual("El documento 929498 no se puede descargar.", ex.Message);
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PedidoQueNoExiste_Da404()
        {
            ConDatos(null);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                gestor.EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Ensayo = true }, "NUEVAVISION\\Paloma"));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
        }

        // ----- El endpoint -----

        private EnvioDocumentosCorreoController Controlador(params Claim[] claims)
        {
            var identity = new ClaimsIdentity("TestAuth");
            identity.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Paloma"));
            identity.AddClaims(claims);
            return new EnvioDocumentosCorreoController(proveedor, servicioCorreo) { User = new ClaimsPrincipal(identity) };
        }

        [TestMethod]
        public void Endpoint_LlevaAuthorizeYLaRuta()
        {
            Assert.IsTrue(typeof(EnvioDocumentosCorreoController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            var ruta = (RouteAttribute)typeof(EnvioDocumentosCorreoController).GetMethod(nameof(EnvioDocumentosCorreoController.EnviarValoradoAFacturacion))
                .GetCustomAttributes(typeof(RouteAttribute), false).Single();
            Assert.AreEqual("api/PedidosVenta/{empresa}/{pedido:int}/EnviarValoradoAFacturacion", ruta.Template);
        }

        [TestMethod]
        public async Task Endpoint_EnsayoDeEmpleado_DevuelveOk()
        {
            ConDatos(Datos(false, Persona("Dueña", "duena@cliente.es", CARGO_22)));

            IHttpActionResult r = await Controlador(new Claim("IsEmployee", "true"))
                .EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Ensayo = true });

            var ok = (OkNegotiatedContentResult<ResultadoValoradoFacturacionDTO>)r;
            Assert.IsTrue(ok.Content.SePuede);
            Assert.IsTrue(ok.Content.NecesitaConfirmacion);
        }

        [TestMethod]
        public async Task Endpoint_ConfirmacionPendiente_Da409()
        {
            ConDatos(Datos(false, Persona("Dueña", "duena@cliente.es", CARGO_22)));

            IHttpActionResult r = await Controlador(new Claim("IsEmployee", "true"))
                .EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO());

            var conflicto = (NegotiatedContentResult<string>)r;
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            StringAssert.Contains(conflicto.Content, "duena@cliente.es");
        }

        [TestMethod]
        public async Task Endpoint_SinCargo22_Da400()
        {
            ConDatos(Datos(false));

            IHttpActionResult r = await Controlador(new Claim("IsEmployee", "true"))
                .EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Confirmado = true });

            Assert.IsInstanceOfType(r, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Endpoint_ClienteDeTienda_Da403SinMirarNada()
        {
            IHttpActionResult r = await Controlador().EnviarValoradoAFacturacion("1", 929498, new EnvioValoradoFacturacionDTO { Ensayo = true });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
            A.CallTo(() => proveedor.DatosValoradoFacturacion(A<string>._, A<int>._)).MustNotHaveHappened();
        }
    }
}
