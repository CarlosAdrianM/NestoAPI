using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.Clientes.Bienvenida;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>App de clientes (09/12/26): el pase de acceso, su forma y su regla.</summary>
    [TestClass]
    public class PaseAccesoAppTests
    {
        private static readonly byte[] SECRETO = Encoding.UTF8.GetBytes("secreto-de-prueba-del-pase");

        [TestCleanup]
        public void Limpiar()
        {
            ConfigurationManager.AppSettings[PaseAccesoApp.SETTING_SECRETO] = null;
        }

        [TestMethod]
        public void Crear_Leer_IdaYVuelta_32CaracteresBase64Url_YLaMismaHuella()
        {
            string pase = PaseAccesoApp.Crear(SECRETO, out string huella);

            Assert.AreEqual(32, pase.Length);
            Assert.IsTrue(pase.All(c => (c < 128 && char.IsLetterOrDigit(c)) || c == '-' || c == '_'), pase);
            Assert.IsTrue(PaseAccesoApp.Leer(pase, SECRETO, out string leida));
            Assert.AreEqual(huella, leida);
            Assert.AreEqual(64, huella.Length);
            Assert.IsFalse(huella.Contains(pase), "en la BD va la huella, nunca el pase");
        }

        [TestMethod]
        public void Crear_DosPases_SonDistintos()
        {
            Assert.AreNotEqual(PaseAccesoApp.Crear(SECRETO, out _), PaseAccesoApp.Crear(SECRETO, out _));
        }

        [TestMethod]
        public void Leer_PaseTocadoOConOtroSecreto_NoVale_SinHuella()
        {
            string pase = PaseAccesoApp.Crear(SECRETO, out _);
            char ultimo = pase[pase.Length - 1];
            string tocado = pase.Substring(0, pase.Length - 1) + (ultimo == 'A' ? 'B' : 'A');

            Assert.IsFalse(PaseAccesoApp.Leer(tocado, SECRETO, out string h1));
            Assert.IsNull(h1);
            Assert.IsFalse(PaseAccesoApp.Leer(pase, Encoding.UTF8.GetBytes("otro"), out _));
            Assert.IsFalse(PaseAccesoApp.Leer(pase, null, out _), "sin secreto falla en cerrado");
        }

        [TestMethod]
        public void Leer_Basura_NoVale()
        {
            foreach (string basura in new[] { null, "", "   ", "corto", new string('A', 31), new string('*', 32), new string('A', 33),
                ServicioCorreoBienvenida.PASE_DE_MUESTRA })
            {
                Assert.IsFalse(PaseAccesoApp.Leer(basura, SECRETO, out _), basura ?? "(null)");
            }
        }

        [TestMethod]
        public void Crear_SinSecreto_Null()
        {
            Assert.IsNull(PaseAccesoApp.Crear(null, out string huella));
            Assert.IsNull(huella);
        }

        [TestMethod]
        public void Secreto_PropioSiLoHay_SiNoDerivadoDelDeLaAudiencia_YNuncaElMismo()
        {
            ConfigurationManager.AppSettings["as:AudienceSecret"] = "secreto-de-la-audiencia";
            byte[] derivado = PaseAccesoApp.Secreto();
            Assert.IsNotNull(derivado);
            CollectionAssert.AreNotEqual(Encoding.UTF8.GetBytes("secreto-de-la-audiencia"), derivado, "firmar un pase no sirve para firmar un JWT");

            ConfigurationManager.AppSettings[PaseAccesoApp.SETTING_SECRETO] = "propio";
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("propio"), PaseAccesoApp.Secreto());
        }

        [TestMethod]
        public void Evaluar_SinFila_Usado_Caducado_Valido()
        {
            DateTime ahora = new DateTime(2026, 12, 9, 10, 0, 0);
            var pase = new PaseGuardado { Caduca = ahora.AddDays(1) };

            Assert.AreEqual(EstadoPase.NoValido, ReglaPaseAccesoApp.Evaluar(null, ahora));
            Assert.AreEqual(EstadoPase.Valido, ReglaPaseAccesoApp.Evaluar(pase, ahora));
            Assert.AreEqual(EstadoPase.Caducado, ReglaPaseAccesoApp.Evaluar(pase, ahora.AddDays(2)));
            pase.Usado = ahora;
            Assert.AreEqual(EstadoPase.Usado, ReglaPaseAccesoApp.Evaluar(pase, ahora.AddDays(2)), "usado gana a caducado");
            Assert.AreEqual("PASE_NO_VALIDO", ReglaPaseAccesoApp.Codigo(EstadoPase.NoValido));
            Assert.AreEqual("PASE_CADUCADO", ReglaPaseAccesoApp.Codigo(EstadoPase.Caducado));
            Assert.AreEqual("PASE_USADO", ReglaPaseAccesoApp.Codigo(EstadoPase.Usado));
        }

        [TestMethod]
        public void GooglePlay_ConPase_AlFinalDelReferrer_YSinPaseComoAntes()
        {
            Assert.AreEqual("https://play.google.com/store/apps/details?id=com.nuevavision.nestotiendas" +
                "&referrer=utm_source%3Dcorreo_factura%26utm_medium%3Demail%26nv_pase%3DAbC-_123",
                EnlacesTienda.GooglePlay("correo_factura", "AbC-_123"));
            Assert.AreEqual(EnlacesTienda.GooglePlay("correo_factura"), EnlacesTienda.GooglePlay("correo_factura", null));
            Assert.AreEqual(EnlacesTienda.GooglePlay("correo_factura"), EnlacesTienda.GooglePlay("correo_factura", "a&b=c"), "un pase raro no se cuela");
        }

        [TestMethod]
        public void Sql_UnSoloUso_YSoloFichasVivas()
        {
            StringAssert.Contains(RepositorioAccesoApp.SQL_MARCAR_USADO, "Usado IS NULL");
            StringAssert.Contains(RepositorioAccesoApp.SQL_MARCAR_USADO, "Caduca >= @ahora");
            StringAssert.Contains(RepositorioAccesoApp.SQL_DATOS_BLOQUE, "d.Activo = 1");
            StringAssert.Contains(RepositorioAccesoApp.SQL_DATOS_BLOQUE, "c.Estado >= 0");
            StringAssert.Contains(RepositorioAccesoApp.SQL_FICHAS_POR_EMAIL, "c.Estado >= 0");
            StringAssert.Contains(RepositorioAccesoApp.SQL_FICHAS_POR_NIF, "c.Estado >= 0");
            Assert.IsFalse(RepositorioAccesoApp.SQL_GUARDAR.Contains("Pase,"), "se guarda la huella, no el pase");
        }
    }

    /// <summary>App de clientes (09/12/26): el bloque único de la app en los correos.</summary>
    [TestClass]
    public class BloqueAppCorreoTests
    {
        private static readonly byte[] SECRETO = Encoding.UTF8.GetBytes("secreto-de-prueba-del-pase");
        private static readonly DateTime AHORA = new DateTime(2026, 12, 9, 10, 0, 0);
        private IRepositorioAccesoApp repositorio;
        private bool encendidos;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioAccesoApp>();
            encendidos = true;
            A.CallTo(() => repositorio.TablaPasesExiste()).Returns(true);
            A.CallTo(() => repositorio.LeerDatosBloque("1", "15191", A<IList<string>>._))
                .Returns(new DatosBloqueApp { TieneApp = false, Contacto = "0", Nif = "B12345678", Correo = "ana@peluqueria.es" });
        }

        [TestCleanup]
        public void Limpiar() => BloqueAppCorreo.Sustituto = null;

        private ServicioBloqueApp Servicio() => new ServicioBloqueApp(repositorio, () => encendidos, () => SECRETO, () => AHORA);

        [TestMethod]
        public void ConFichaDelCorreo_LlevaPase_ElDelEnlaceVale_YSeGuardaConSuHuella30Dias()
        {
            PaseGuardado guardado = null;
            A.CallTo(() => repositorio.GuardarPase(A<PaseGuardado>._)).Invokes((PaseGuardado p) => guardado = p);

            string html = Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es");

            Assert.IsNotNull(guardado);
            StringAssert.Contains(html, "utm_source%3Dcorreo_factura%26utm_medium%3Demail%26nv_pase%3D");
            StringAssert.Contains(html, WebUtility.HtmlEncode(PlantillaBloqueApp.COMO_ENTRAR_CON_PASE));
            string pase = html.Split(new[] { "nv_pase%3D" }, StringSplitOptions.None)[1].Substring(0, 32);
            Assert.IsTrue(PaseAccesoApp.Leer(pase, SECRETO, out string huella));
            Assert.AreEqual(huella, guardado.Huella);
            Assert.AreEqual("15191", guardado.Cliente);
            Assert.AreEqual("0", guardado.Contacto);
            Assert.AreEqual("ana@peluqueria.es", guardado.Correo);
            Assert.AreEqual("B12345678", guardado.Nif);
            Assert.AreEqual("correo_factura", guardado.Origen);
            Assert.AreEqual(AHORA.AddDays(30), guardado.Caduca);
        }

        [TestMethod]
        public void ClienteConLaApp_SinBloque()
        {
            A.CallTo(() => repositorio.LeerDatosBloque("1", "15191", A<IList<string>>._)).Returns(new DatosBloqueApp { TieneApp = true, Contacto = "0" });

            Assert.AreEqual(string.Empty, Servicio().Html(CorreoConBloqueApp.EntregaAgencia, "1", "15191", "ana@peluqueria.es"));
            A.CallTo(() => repositorio.GuardarPase(A<PaseGuardado>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinPase_CuandoNoToca_ConSuLinea_DelCorreo()
        {
            // varias direcciones, interruptor apagado, sin tabla, correo del pedido, a mano, correo que no es de la ficha
            var casos = new List<Func<string>>
            {
                () => Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es, gestoria@asesores.es"),
                () => { encendidos = false; return Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es"); },
                () => { encendidos = true; A.CallTo(() => repositorio.TablaPasesExiste()).Returns(false); return Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es"); },
            };
            foreach (Func<string> caso in casos)
            {
                string html = caso();
                Assert.IsFalse(html.Contains("nv_pase"), html);
                StringAssert.Contains(html, WebUtility.HtmlEncode(PlantillaBloqueApp.COMO_ENTRAR_SIN_PASE));
            }
            A.CallTo(() => repositorio.TablaPasesExiste()).Returns(true);
            Assert.IsFalse(Servicio().Html(CorreoConBloqueApp.Pedido, "1", "15191", "ana@peluqueria.es").Contains("nv_pase"), "el del pedido es interno");
            Assert.IsFalse(Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es", permitirPase: false).Contains("nv_pase"));
            A.CallTo(() => repositorio.LeerDatosBloque("1", "15191", A<IList<string>>._)).Returns(new DatosBloqueApp { TieneApp = false });
            Assert.IsFalse(Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "otra@correo.es").Contains("nv_pase"));
            A.CallTo(() => repositorio.GuardarPase(A<PaseGuardado>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SiFallaLaBd_ElBloqueSaleIgualSinPase()
        {
            A.CallTo(() => repositorio.LeerDatosBloque(A<string>._, A<string>._, A<IList<string>>._)).Throws(new Exception("sin BD"));

            string html = Servicio().Html(CorreoConBloqueApp.Domiciliacion, "1", "15191", "ana@peluqueria.es");

            StringAssert.Contains(html, "utm_source%3Dcorreo_domiciliacion%26utm_medium%3Demail");
            Assert.IsFalse(html.Contains("nv_pase"));
        }

        [TestMethod]
        public void SiFallaElGuardado_SinPase()
        {
            A.CallTo(() => repositorio.GuardarPase(A<PaseGuardado>._)).Throws(new Exception("sin tabla"));

            Assert.IsFalse(Servicio().Html(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es").Contains("nv_pase"));
        }

        [TestMethod]
        public void Plantilla_CadaCorreoConSuUtmDeSiempre_SuVentaja_SoloAndroid_YFallbackDeTexto()
        {
            var esperadas = new Dictionary<CorreoConBloqueApp, string>
            {
                [CorreoConBloqueApp.EntregaAgencia] = "correo_envio",
                [CorreoConBloqueApp.VideosPostCompra] = "correo_postcompra",
                [CorreoConBloqueApp.Factura] = "correo_factura",
                [CorreoConBloqueApp.FacturasTrimestre] = "correo_factura",
                [CorreoConBloqueApp.Domiciliacion] = "correo_domiciliacion",
                [CorreoConBloqueApp.EnlacePago] = "correo_precobro",
                [CorreoConBloqueApp.PagoDenegado] = "correo_pago_denegado",
                [CorreoConBloqueApp.Pedido] = "correo_pedido"
            };
            foreach (KeyValuePair<CorreoConBloqueApp, string> par in esperadas)
            {
                string html = BloqueAppCorreo.SinCliente(par.Key);
                StringAssert.Contains(html, "&referrer=utm_source%3D" + par.Value + "%26utm_medium%3Demail");
                StringAssert.Contains(html, WebUtility.HtmlEncode(PlantillaBloqueApp.Ventaja(par.Key)));
                StringAssert.Contains(html, WebUtility.HtmlEncode(PlantillaBloqueApp.SOLO_ANDROID));
                StringAssert.Contains(html, "¿No ve la imagen?");
                Assert.IsFalse(html.Contains("€"), "sin precios");
            }
            Assert.AreNotEqual(PlantillaBloqueApp.Ventaja(CorreoConBloqueApp.Factura), PlantillaBloqueApp.Ventaja(CorreoConBloqueApp.EntregaAgencia));
        }

        [TestMethod]
        public void Direcciones_PorComaOPuntoYComa_SinRepetidas()
        {
            CollectionAssert.AreEqual(new[] { "a@x.es", "b@y.es" }, PlantillaBloqueApp.Direcciones(" a@x.es; b@y.es , A@X.ES ").ToArray());
            Assert.AreEqual(0, PlantillaBloqueApp.Direcciones(null).Count);
        }

        [TestMethod]
        public void CorreoEnvio_ElBloqueVaAntesDeLaFirma()
        {
            var envio = new EnviosAgencia
            {
                Numero = 4242, Empresa = "1", Agencia = Constantes.Agencias.AGENCIA_GLS, Cliente = "15191", Pedido = 987654,
                CodigoBarras = "61771001234567", CodPostal = "28110", Fecha = new DateTime(2026, 11, 3)
            };
            var agencia = new AgenciaTransporte { Numero = Constantes.Agencias.AGENCIA_GLS, Nombre = "ASM", Identificador = "123" };
            string cuerpo = GestorEnviosAgencia.CuerpoCorreoEntrega(envio, agencia, false, false, "<!--BLOQUE-->").ToString();

            Assert.IsTrue(cuerpo.IndexOf("<!--BLOQUE-->") < cuerpo.IndexOf("Firma.jpg"), "el bloque de la app va antes de la firma");
        }

        [TestMethod]
        public void PuntosDeEntrada_DeLosCorreos_UsanElBloqueUnico()
        {
            BloqueAppCorreo.Sustituto = Servicio();
            PaseGuardado guardado = null;
            A.CallTo(() => repositorio.GuardarPase(A<PaseGuardado>._)).Invokes((PaseGuardado p) => guardado = p);

            string postCompra = CorreosPostCompraJobsService.GenerarPieDescargaApp(new CorreoPostCompraClienteDTO
            {
                Empresa = "1", ClienteId = "15191", ClienteEmail = "ana@peluqueria.es"
            });
            StringAssert.Contains(postCompra, "utm_source%3Dcorreo_postcompra%26utm_medium%3Demail%26nv_pase%3D");
            Assert.AreEqual("correo_postcompra", guardado.Origen);

            string factura = GestorFacturas.GenerarSeccionDescargaApp(CorreoConBloqueApp.Factura, "1", "15191", "ana@peluqueria.es");
            StringAssert.Contains(factura, "nv_pase%3D");
        }
    }

    /// <summary>App de clientes (09/12/26): el correo solo, el canje del pase y la ayuda para entrar.</summary>
    [TestClass]
    public class ServicioAccesoAppTests
    {
        private static readonly byte[] SECRETO = Encoding.UTF8.GetBytes("secreto-de-prueba-del-pase");
        private static readonly DateTime AHORA = new DateTime(2026, 12, 9, 10, 0, 0);
        private IRepositorioAccesoApp repositorio;
        private IGestorClientes gestor;
        private IServicioCorreoElectronico correo;
        private List<MailMessage> enviados;
        private bool encendidos;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioAccesoApp>();
            gestor = A.Fake<IGestorClientes>();
            correo = A.Fake<IServicioCorreoElectronico>();
            enviados = new List<MailMessage>();
            encendidos = true;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviados.Add(m)).Returns(true);
            A.CallTo(() => repositorio.TablaPasesExiste()).Returns(true);
            A.CallTo(() => repositorio.MarcarUsado(A<string>._, A<DateTime>._, A<string>._)).Returns(true);
            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678")).Returns(new ClienteDTO { cliente = "15191     " });
        }

        private ServicioAccesoApp Servicio() => new ServicioAccesoApp(repositorio, gestor, correo, () => encendidos, () => SECRETO, () => AHORA);

        private string PaseGuardadoEnRepo(DateTime? usado = null, DateTime? caduca = null, string cliente = "15191")
        {
            string pase = PaseAccesoApp.Crear(SECRETO, out string huella);
            A.CallTo(() => repositorio.LeerPase(huella)).Returns(new PaseGuardado
            {
                Huella = huella, Empresa = "1", Cliente = cliente, Contacto = "0", Correo = "ana@peluqueria.es", Nif = "B12345678",
                Creado = AHORA.AddDays(-1), Caduca = caduca ?? AHORA.AddDays(29), Usado = usado
            });
            return pase;
        }

        private static FichaAccesoApp Ficha(string cliente, string nif, string vendedor = "JE", bool principal = true)
            => new FichaAccesoApp { Cliente = cliente, Contacto = "0", Nif = nif, Nombre = "Peluquería Ana", Vendedor = vendedor, ClientePrincipal = principal };

        // --- NIF por correo ---

        [TestMethod]
        public void NifPorEmail_Ninguno_Uno_Varios()
        {
            Assert.AreEqual(EstadoNifPorEmail.NoEncontrado, ReglaNifPorEmail.Resolver(new List<FichaAccesoApp>()).Estado);
            Assert.AreEqual(EstadoNifPorEmail.NoEncontrado, ReglaNifPorEmail.Resolver(new[] { Ficha("1", " ") }).Estado, "una ficha sin NIF no sirve para entrar");

            ResolucionNifPorEmail uno = ReglaNifPorEmail.Resolver(new[] { Ficha("2", "b-12.345.678", principal: false), Ficha("1", "B12345678") });
            Assert.AreEqual(EstadoNifPorEmail.Unico, uno.Estado, "el mismo NIF escrito de dos formas es uno");
            Assert.AreEqual("B12345678", uno.Nif, "el de la ficha principal");

            Assert.AreEqual(EstadoNifPorEmail.Varios, ReglaNifPorEmail.Resolver(new[] { Ficha("1", "B12345678"), Ficha("2", "12345678Z") }).Estado);
        }

        // --- Canje del pase ---

        [TestMethod]
        public async Task Canje_Valido_MarcaUsado_AvisaAlCliente_YDevuelveSusDatos()
        {
            string pase = PaseGuardadoEnRepo();

            ResultadoCanjePase r = await Servicio().CanjearPase(pase, "1.2.3.4");

            Assert.AreEqual(EstadoPase.Valido, r.Estado);
            Assert.AreEqual("ana@peluqueria.es", r.Email);
            Assert.AreEqual("B12345678", r.Nif);
            Assert.AreEqual("15191", r.Cliente);
            A.CallTo(() => repositorio.MarcarUsado(A<string>._, AHORA, "1.2.3.4")).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, enviados.Count);
            Assert.AreEqual("ana@peluqueria.es", enviados[0].To.Single().Address);
            Assert.AreEqual(ServicioAccesoApp.ASUNTO_AVISO_INICIO, enviados[0].Subject);
            StringAssert.Contains(enviados[0].Body, "Si no ha sido usted, avísenos");
            Assert.AreEqual(Constantes.Correos.TIENDA_ONLINE, enviados[0].From.Address);
        }

        [TestMethod]
        public async Task Canje_UsadoOCaducado_SinMarcarNiAvisar()
        {
            Assert.AreEqual(EstadoPase.Usado, (await Servicio().CanjearPase(PaseGuardadoEnRepo(usado: AHORA.AddHours(-1)), null)).Estado);
            Assert.AreEqual(EstadoPase.Caducado, (await Servicio().CanjearPase(PaseGuardadoEnRepo(caduca: AHORA.AddMinutes(-1)), null)).Estado);
            A.CallTo(() => repositorio.MarcarUsado(A<string>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public async Task Canje_FichaQueYaNoCasa_NoValido()
        {
            // dada de baja, el correo ya no es suyo o le han cambiado el NIF: la búsqueda del inicio de sesión no da ese cliente
            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678")).Returns((ClienteDTO)null);

            Assert.AreEqual(EstadoPase.NoValido, (await Servicio().CanjearPase(PaseGuardadoEnRepo(), null)).Estado);

            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678")).Returns(new ClienteDTO { cliente = "99999" });
            Assert.AreEqual(EstadoPase.NoValido, (await Servicio().CanjearPase(PaseGuardadoEnRepo(), null)).Estado);
            A.CallTo(() => repositorio.MarcarUsado(A<string>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Canje_DosALaVez_SoloUnoEntra()
        {
            A.CallTo(() => repositorio.MarcarUsado(A<string>._, A<DateTime>._, A<string>._)).Returns(false);

            Assert.AreEqual(EstadoPase.Usado, (await Servicio().CanjearPase(PaseGuardadoEnRepo(), null)).Estado);
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public async Task Canje_Inventado_ApagadoOSinTabla_NoValido_SinLeerLaBd()
        {
            Assert.AreEqual(EstadoPase.NoValido, (await Servicio().CanjearPase(new string('A', 32), null)).Estado);
            encendidos = false;
            Assert.AreEqual(EstadoPase.NoValido, (await Servicio().CanjearPase(PaseGuardadoEnRepo(), null)).Estado);
            A.CallTo(() => repositorio.LeerPase(A<string>._)).MustNotHaveHappened();

            encendidos = true;
            A.CallTo(() => repositorio.TablaPasesExiste()).Returns(false);
            Assert.AreEqual(EstadoPase.NoValido, (await Servicio().CanjearPase(PaseGuardadoEnRepo(), null)).Estado);
            A.CallTo(() => repositorio.LeerPase(A<string>._)).MustNotHaveHappened();
        }

        // --- Ayuda para entrar ---

        [TestMethod]
        public void Diagnostico_QueDatoNoCoincide()
        {
            var ana = Ficha("15191", "B12345678");
            ana.Correos = "ana@peluqueria.es, caja@peluqueria.es";

            DiagnosticoAyudaAccesoApp nifMal = ReglaAyudaAccesoApp.Diagnosticar(new SolicitudAyudaAccesoApp { Email = "ana@peluqueria.es", NIF = "X1" },
                new[] { ana }, new FichaAccesoApp[0]);
            StringAssert.Contains(nifMal.QueNoCoincide, "el NIF que ha escrito (X1) no es el de la ficha (B12345678)");
            Assert.AreSame(ana, nifMal.Ficha);

            DiagnosticoAyudaAccesoApp correoMal = ReglaAyudaAccesoApp.Diagnosticar(new SolicitudAyudaAccesoApp { Email = "otro@gmail.com", NIF = "b-12345678" },
                new FichaAccesoApp[0], new[] { ana, Ficha("2", "B87654321") });
            StringAssert.Contains(correoMal.QueNoCoincide, "el correo que ha escrito (otro@gmail.com) no está");
            StringAssert.Contains(correoMal.QueNoCoincide, "caja@peluqueria.es");
            Assert.AreSame(ana, correoMal.Ficha);

            DiagnosticoAyudaAccesoApp todoBien = ReglaAyudaAccesoApp.Diagnosticar(new SolicitudAyudaAccesoApp { Email = "ana@peluqueria.es", NIF = "B12345678" },
                new[] { ana }, new[] { ana });
            StringAssert.Contains(todoBien.QueNoCoincide, "debería poder entrar");

            DiagnosticoAyudaAccesoApp nada = ReglaAyudaAccesoApp.Diagnosticar(new SolicitudAyudaAccesoApp { Email = "x@y.es" }, new FichaAccesoApp[0], new FichaAccesoApp[0]);
            Assert.IsNull(nada.Ficha);
            Assert.AreNotEqual(nada.Clave, nifMal.Clave);
        }

        [TestMethod]
        public async Task Ayuda_ConFicha_AlVendedor_ConLoEscritoYQueNoCoincide_YSeApunta()
        {
            A.CallTo(() => repositorio.FichasPorEmail("ana@peluqueria.es")).Returns(new List<FichaAccesoApp> { Ficha("15191", "B12345678", "JE") });
            A.CallTo(() => repositorio.CorreoVendedor("1", "JE")).Returns("jesus@nuevavision.es");

            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "ana@peluqueria.es", NIF = "X1", Telefono = "600 000 000", Nombre = "Ana" });

            Assert.AreEqual(1, enviados.Count);
            Assert.AreEqual("jesus@nuevavision.es", enviados[0].To.Single().Address);
            Assert.AreEqual("ana@peluqueria.es", enviados[0].ReplyToList.Single().Address);
            StringAssert.Contains(enviados[0].Body, "600 000 000");
            StringAssert.Contains(enviados[0].Body, "no es el de la ficha");
            A.CallTo(() => repositorio.ApuntarAvisoAyuda(A<string>.That.StartsWith("15191|"), "jesus@nuevavision.es")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Ayuda_YaAvisada_NoSeRepite()
        {
            A.CallTo(() => repositorio.AvisoAyudaYaEnviado(A<string>._, A<DateTime>._)).Returns(true);
            A.CallTo(() => repositorio.CorreoAyudaSinFicha()).Returns("tiendaonline@nuevavision.es");

            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "x@y.es" });

            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public async Task Ayuda_SinFicha_ALaDireccionGeneral_OSinElla_NoSeManda()
        {
            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "x@y.es" });
            Assert.AreEqual(0, enviados.Count, "vacía = no se manda");

            A.CallTo(() => repositorio.CorreoAyudaSinFicha()).Returns("tiendaonline@nuevavision.es");
            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "x@y.es" });
            Assert.AreEqual("tiendaonline@nuevavision.es", enviados.Single().To.Single().Address);
        }

        [TestMethod]
        public async Task Ayuda_SiNoSaleElCorreo_NoSeApunta_YNoLanza()
        {
            A.CallTo(() => repositorio.CorreoAyudaSinFicha()).Returns("tiendaonline@nuevavision.es");
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Returns(false);
            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "x@y.es" });
            A.CallTo(() => repositorio.ApuntarAvisoAyuda(A<string>._, A<string>._)).MustNotHaveHappened();

            A.CallTo(() => repositorio.FichasPorEmail(A<string>._)).Throws(new Exception("sin BD"));
            await Servicio().AyudaAcceso(new SolicitudAyudaAccesoApp { Email = "x@y.es" });
        }
    }

    /// <summary>App de clientes (09/12/26): AuthController (request-code con el correo solo, validate-code con nif, pase y ayuda).</summary>
    [TestClass]
    public class AuthControllerAccesoAppTests
    {
        private const string SECRETO = "Y2xhdmVfZGVfcHJ1ZWJhX3BhcmFfbG9zX3Rlc3RzXzEyMzQ1Njc4OTA";
        private IGestorClientes gestor;
        private IServicioCorreoElectronico correo;
        private IServicioAccesoApp acceso;
        private List<MailMessage> enviados;

        [TestInitialize]
        public void Inicializar()
        {
            ConfigurationManager.AppSettings["as:AudienceSecret"] = SECRETO;
            ConfigurationManager.AppSettings["JwtIssuer"] = "carlos";
            ConfigurationManager.AppSettings["as:AudienceId"] = "12345678nuevavision0123456789012";
            LimitesAccesoApp.ReiniciarTodos();
            gestor = A.Fake<IGestorClientes>();
            correo = A.Fake<IServicioCorreoElectronico>();
            acceso = A.Fake<IServicioAccesoApp>();
            enviados = new List<MailMessage>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviados.Add(m)).Returns(true);
            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678")).Returns(new ClienteDTO { cliente = "15191" });
        }

        [TestCleanup]
        public void Limpiar() => LimitesAccesoApp.ReiniciarTodos();

        private AuthController Controlador(string ip = "1.2.3.4")
            => new AuthController(gestor, correo)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                ServicioAccesoApp = acceso,
                IpCliente = () => ip,
                ComprasRecientesAsync = _ => Task.FromResult(false),
                NivelPreciosAsync = (c, e) => Task.FromResult(PoliticaPreciosOcultos.NivelPrecios.Completo)
            };

        private static async Task<(HttpStatusCode estado, JObject cuerpo)> Ejecutar(IHttpActionResult resultado)
        {
            HttpResponseMessage respuesta = await resultado.ExecuteAsync(CancellationToken.None);
            string texto = respuesta.Content == null ? null : await respuesta.Content.ReadAsStringAsync();
            return (respuesta.StatusCode, string.IsNullOrEmpty(texto) || !texto.StartsWith("{") ? null : JObject.Parse(texto));
        }

        [TestMethod]
        public async Task RequestCode_SinCorreo_400()
        {
            var (estado, _) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { NIF = "B12345678" }));
            Assert.AreEqual(HttpStatusCode.BadRequest, estado);
        }

        [TestMethod]
        public async Task RequestCode_CorreoSolo_VariosNif_409NifNecesario_SinCorreo()
        {
            A.CallTo(() => acceso.ResolverNifPorEmail("ana@peluqueria.es")).Returns(new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.Varios });

            var (estado, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = "ana@peluqueria.es" }));

            Assert.AreEqual(HttpStatusCode.Conflict, estado);
            Assert.AreEqual("NIF_NECESARIO", (string)cuerpo["Codigo"]);
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public async Task RequestCode_CorreoSolo_NoEncontrado_401()
        {
            A.CallTo(() => acceso.ResolverNifPorEmail(A<string>._)).Returns(new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.NoEncontrado });

            var (estado, _) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = "nadie@x.es" }));

            Assert.AreEqual(HttpStatusCode.Unauthorized, estado);
        }

        [TestMethod]
        public async Task CorreoSolo_UnNif_MandaElCodigo_YValidateDevuelveTokenYElNifDeLaFicha()
        {
            A.CallTo(() => acceso.ResolverNifPorEmail("ana@peluqueria.es")).Returns(new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.Unico, Nif = "B12345678" });

            var (estado, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = " ana@peluqueria.es " }));

            Assert.AreEqual(HttpStatusCode.OK, estado);
            string tokenValidacion = (string)cuerpo["tokenForValidation"];
            MailMessage mail = enviados.Single();
            string codigo = mail.Subject.Substring(0, 6);
            Assert.AreEqual(codigo + " es su código de Nueva Visión", mail.Subject);
            Assert.AreEqual(Constantes.Correos.TIENDA_ONLINE, mail.From.Address);
            StringAssert.Contains(mail.Body, "Caduca en 10 minutos");
            StringAssert.Contains(mail.Body, "Si no lo ha pedido usted, no tiene que hacer nada");
            StringAssert.Contains(mail.Body, "Nueva Visión");

            var (estadoV, cuerpoV) = await Ejecutar(await Controlador().ValidateCodeAsync(new CodigoValidacionModel
            {
                Email = "ana@peluqueria.es", Token = tokenValidacion, Codigo = codigo
            }));
            Assert.AreEqual(HttpStatusCode.OK, estadoV);
            Assert.IsFalse(string.IsNullOrEmpty((string)cuerpoV["token"]));
            Assert.AreEqual("B12345678", (string)cuerpoV["nif"]);
        }

        [TestMethod]
        public async Task RequestCode_ConNif_ComoAntes_SinResolver()
        {
            var (estado, _) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = "ana@peluqueria.es", NIF = "B12345678" }));

            Assert.AreEqual(HttpStatusCode.OK, estado);
            A.CallTo(() => acceso.ResolverNifPorEmail(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RequestCode_SextoDelMismoCorreoEnUnaHora_429()
        {
            for (int i = 0; i < 5; i++)
            {
                var (ok, _) = await Ejecutar(await Controlador("10.0.0." + i).RequestCodeAsync(new ClientValidationRequest { Email = "ana@peluqueria.es", NIF = "B12345678" }));
                Assert.AreEqual(HttpStatusCode.OK, ok);
            }
            var (estado, cuerpo) = await Ejecutar(await Controlador("10.0.0.99").RequestCodeAsync(new ClientValidationRequest { Email = "ANA@peluqueria.es", NIF = "B12345678" }));

            Assert.AreEqual((HttpStatusCode)429, estado);
            Assert.AreEqual("DEMASIADAS_PETICIONES", (string)cuerpo["Codigo"]);
            Assert.AreEqual(5, enviados.Count);
        }

        [TestMethod]
        public async Task ValidateCode_CincoFallos_ElCodigoCae()
        {
            var (_, cuerpo) = await Ejecutar(await Controlador().RequestCodeAsync(new ClientValidationRequest { Email = "ana@peluqueria.es", NIF = "B12345678" }));
            string token = (string)cuerpo["tokenForValidation"];
            string codigo = enviados.Single().Subject.Substring(0, 6);
            string malo = codigo == "111111" ? "222222" : "111111";

            for (int i = 0; i < LimitesAccesoApp.FALLOS_POR_CODIGO; i++)
            {
                var (fallo, _) = await Ejecutar(await Controlador().ValidateCodeAsync(new CodigoValidacionModel { Email = "ana@peluqueria.es", Token = token, Codigo = malo }));
                Assert.AreEqual(HttpStatusCode.Unauthorized, fallo);
            }
            var (estado, _) = await Ejecutar(await Controlador().ValidateCodeAsync(new CodigoValidacionModel { Email = "ana@peluqueria.es", Token = token, Codigo = codigo }));

            Assert.AreEqual(HttpStatusCode.Unauthorized, estado, "con el código bueno ya no entra: hay que pedir otro");
        }

        [TestMethod]
        public async Task Pase_NoValido_401ConSuCodigo()
        {
            A.CallTo(() => acceso.CanjearPase("xyz", "1.2.3.4")).Returns(new ResultadoCanjePase { Estado = EstadoPase.Caducado });

            var (estado, cuerpo) = await Ejecutar(await Controlador().CanjearPaseAsync(new PaseAccesoRequest { Pase = "xyz" }));

            Assert.AreEqual(HttpStatusCode.Unauthorized, estado);
            Assert.AreEqual("PASE_CADUCADO", (string)cuerpo["Codigo"]);
        }

        [TestMethod]
        public async Task Pase_Valido_TokenEmailYNif()
        {
            A.CallTo(() => acceso.CanjearPase("bueno", A<string>._)).Returns(new ResultadoCanjePase
            {
                Estado = EstadoPase.Valido, Email = "ana@peluqueria.es", Nif = "B12345678", Cliente = "15191"
            });

            var (estado, cuerpo) = await Ejecutar(await Controlador().CanjearPaseAsync(new PaseAccesoRequest { Pase = "bueno" }));

            Assert.AreEqual(HttpStatusCode.OK, estado);
            Assert.IsFalse(string.IsNullOrEmpty((string)cuerpo["token"]));
            Assert.AreEqual("ana@peluqueria.es", (string)cuerpo["email"]);
            Assert.AreEqual("B12345678", (string)cuerpo["nif"]);
        }

        [TestMethod]
        public async Task Pase_UndecimoDeLaMismaIp_429_SinCanjear()
        {
            A.CallTo(() => acceso.CanjearPase(A<string>._, A<string>._)).Returns(new ResultadoCanjePase { Estado = EstadoPase.NoValido });
            for (int i = 0; i < 10; i++)
            {
                _ = await Controlador().CanjearPaseAsync(new PaseAccesoRequest { Pase = "p" + i });
            }

            var (estado, _) = await Ejecutar(await Controlador().CanjearPaseAsync(new PaseAccesoRequest { Pase = "otro" }));

            Assert.AreEqual((HttpStatusCode)429, estado);
            A.CallTo(() => acceso.CanjearPase(A<string>._, A<string>._)).MustHaveHappened(10, Times.Exactly);
        }

        [TestMethod]
        public async Task Ayuda_Siempre200_YConTopePorIp()
        {
            for (int i = 0; i < 7; i++)
            {
                var (estado, _) = await Ejecutar(await Controlador().AyudaAccesoAsync(new SolicitudAyudaAccesoApp { Email = "x@y.es" }));
                Assert.AreEqual(HttpStatusCode.OK, estado);
            }
            var (nulo, _) = await Ejecutar(await Controlador("5.5.5.5").AyudaAccesoAsync(null));
            Assert.AreEqual(HttpStatusCode.OK, nulo);
            A.CallTo(() => acceso.AyudaAcceso(A<SolicitudAyudaAccesoApp>._)).MustHaveHappened(6, Times.Exactly);
        }
    }

    /// <summary>App de clientes (09/12/26): el correo de bienvenida (#911) con el enlace con pase.</summary>
    [TestClass]
    public class CorreoBienvenidaConPaseTests
    {
        [TestMethod]
        public void ConPase_EnlaceConPase_YComoEntrarSinContrasena()
        {
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "ana@peluqueria.es", Pase = "AbC-_123" });

            StringAssert.Contains(html, WebUtility.HtmlEncode(EnlacesTienda.GooglePlay(PlantillaCorreoBienvenida.UTM_SOURCE, "AbC-_123")));
            StringAssert.Contains(html, "con este enlace entra directamente, sin contraseña");
            StringAssert.Contains(html, "<strong>ana@peluqueria.es</strong>");
        }

        [TestMethod]
        public void SinPase_EntraConSuCorreo_YElNifSoloSiHaceFalta()
        {
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = "ana@peluqueria.es" });

            Assert.IsFalse(html.Contains("nv_pase"));
            StringAssert.Contains(html, "Si ese correo está en más de una ficha, le pediremos también su NIF o CIF");
        }
    }

    /// <summary>Solicitud de alta desde la app de quien YA es cliente (Carlos 10/12/26): se dice a la tienda online y se le explica cómo entrar.</summary>
    [TestClass]
    public class SolicitudAltaYaEsClienteTests
    {
        private IServicioCorreoElectronico correo;
        private IRepositorioAccesoApp repositorio;
        private List<(string Para, string Asunto, string Cuerpo)> enviados;

        [TestInitialize]
        public void Preparar()
        {
            NestoAPI.Controllers.SolicitudAltaClienteController.AvisoYaEsCliente.Reiniciar();
            enviados = new List<(string, string, string)>();
            correo = A.Fake<IServicioCorreoElectronico>();
            _ = A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) =>
            {
                enviados.Add((m.To.ToString(), m.Subject, m.Body));
                return true;
            });
            repositorio = A.Fake<IRepositorioAccesoApp>();
        }

        private Task<IHttpActionResult> Pedir(string email)
            => new NestoAPI.Controllers.SolicitudAltaClienteController(correo, repositorio)
                .Post(new NestoAPI.Models.Clientes.SolicitudAltaClienteDTO { Email = email });

        private void Fichas(params string[] clientes)
            => A.CallTo(() => repositorio.FichasPorEmail(A<string>._))
                .Returns(clientes.Select(c => new FichaAccesoApp { Cliente = c, Contacto = "0", Nif = "B00000000" }).ToList());

        [TestMethod]
        public async Task NoEsCliente_SoloElCorreoALaTiendaYSinAviso()
        {
            Fichas();

            IHttpActionResult respuesta = await Pedir("nueva@example.com");

            Assert.IsInstanceOfType(respuesta, typeof(System.Web.Http.Results.OkResult));
            Assert.AreEqual(1, enviados.Count);
            Assert.IsFalse(enviados[0].Cuerpo.Contains("YA ES CLIENTE"));
        }

        [TestMethod]
        public async Task YaEsCliente_LoDiceALaTiendaYLeExplicaComoEntrar()
        {
            Fichas("100 ", "100");

            IHttpActionResult respuesta = await Pedir("clienta@example.com");

            Assert.IsInstanceOfType(respuesta, typeof(System.Web.Http.Results.OkResult));
            Assert.AreEqual(2, enviados.Count);
            Assert.IsTrue(enviados[0].Cuerpo.StartsWith("YA ES CLIENTE (n.º 100)"));
            Assert.AreEqual("clienta@example.com", enviados[1].Para);
            Assert.AreEqual(NestoAPI.Controllers.SolicitudAltaClienteController.ASUNTO_YA_ES_CLIENTE, enviados[1].Asunto);
            StringAssert.Contains(enviados[1].Cuerpo, "no necesita darse de alta");
            Assert.IsFalse(enviados[1].Cuerpo.Contains("100"), "al cliente no se le manda ningún dato de la ficha");
        }

        [TestMethod]
        public async Task YaEsCliente_VariasFichas_LasNombraALaTienda()
        {
            Fichas("100", "200");

            _ = await Pedir("clienta@example.com");

            StringAssert.Contains(enviados[0].Cuerpo, "varias fichas (n.º 100, 200)");
        }

        [TestMethod]
        public async Task YaEsCliente_ElAvisoNoSeRepiteElMismoDia()
        {
            Fichas("100");

            _ = await Pedir("clienta@example.com");
            _ = await Pedir("clienta@example.com");

            Assert.AreEqual(3, enviados.Count, "dos a la tienda y uno solo al cliente");
        }

        [TestMethod]
        public async Task SiLaBusquedaFalla_LaSolicitudSaleComoSiempre()
        {
            _ = A.CallTo(() => repositorio.FichasPorEmail(A<string>._)).Throws(new InvalidOperationException("sin base de datos"));

            IHttpActionResult respuesta = await Pedir("nueva@example.com");

            Assert.IsInstanceOfType(respuesta, typeof(System.Web.Http.Results.OkResult));
            Assert.AreEqual(1, enviados.Count);
        }
    }
}
