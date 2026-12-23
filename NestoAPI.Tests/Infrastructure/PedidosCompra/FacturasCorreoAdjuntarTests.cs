using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Documentos de proveedor, corte 3 (Carlos 23/12/26): adjuntar las facturas reconocidas en el buzón de Compras. La regla, la pasada del
    /// job (interruptor, idempotencia, fallos sin nada a medias), a mano y el controlador. Todos los datos son INVENTADOS.
    /// </summary>
    [TestClass]
    public class FacturasCorreoAdjuntarTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 23, 9, 45, 0);
        private static readonly byte[] PDF = Encoding.UTF8.GetBytes("pdf inventado");

        private static FilaFacturaCorreoSombra Fila(int id = 1, string certeza = "Segura", byte[] pdf = null, string numero = "F-1") => new FilaFacturaCorreoSombra
        {
            Id = id,
            MensajeId = $"<m{id}@ejemplo.test>",
            Recibido = AHORA.AddHours(-1),
            NombreAdjunto = "factura.pdf",
            TipoAdjunto = "application/pdf",
            Huella = HuellaAdjunto.Calcular(pdf ?? PDF),
            Certeza = certeza,
            TipoDocumento = ReglaFacturaCorreo.TIPO_FACTURA,
            Empresa = "1",
            Proveedor = "900",
            NombreProveedor = "EJEMPLO, S.L.",
            NumeroFactura = numero,
            PedidoCompra = 900001,
            FacturaRegistrada = "FC1"
        };

        private static DocumentoYaGuardado Guardado(int id = 7, string huella = "otra", string numero = "F-1", bool borrado = false, string correo = null, string nombre = "x.pdf") =>
            new DocumentoYaGuardado { Id = id, Empresa = "1", Proveedor = "900", NumeroDocumentoProv = numero, Huella = huella, Borrado = borrado, CorreoMensajeId = correo, Nombre = nombre, Tipo = "Factura" };

        private static string Codigo(FilaFacturaCorreoSombra f, bool aMano, params DocumentoYaGuardado[] guardados) =>
            ReglaAdjuntarFacturaCorreo.Decidir(f, guardados, aMano).Codigo;

        // ------------------------------------------------------------------ la regla

        [TestMethod]
        public void Modo_SoloEnsayoYEncendido_LoDemasApagado()
        {
            Assert.AreEqual(ModoAdjuntarFacturasCorreo.Encendido, ReglaAdjuntarFacturaCorreo.Modo(" encendido  "));
            Assert.AreEqual(ModoAdjuntarFacturasCorreo.Ensayo, ReglaAdjuntarFacturaCorreo.Modo("Ensayo"));
            foreach (string v in new[] { null, "", "1", "2", "Apagado", "si" })
            {
                Assert.AreEqual(ModoAdjuntarFacturasCorreo.Apagado, ReglaAdjuntarFacturaCorreo.Modo(v), v);
            }
        }

        [TestMethod]
        public void Regla_SolaSoloLaSegura_AManoTambienProbableYDudosa()
        {
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, Codigo(Fila(), false));
            foreach (string c in new[] { "Probable", "Dudosa" })
            {
                Assert.AreEqual(ReglaAdjuntarFacturaCorreo.NO_SEGURA, Codigo(Fila(certeza: c), false));
                DecisionAdjuntarFactura d = ReglaAdjuntarFacturaCorreo.Decidir(Fila(certeza: c), null, true);
                Assert.IsTrue(d.Adjuntar);
                Assert.IsTrue(d.Avisos.Any(a => a.Contains(c)));
            }
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.NO_ES_FACTURA, Codigo(Fila(certeza: "NoEsFactura"), true));
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA, Codigo(Fila(certeza: "YaEsta"), true));
        }

        [TestMethod]
        public void Regla_ElMismoPdf_NuncaDosVeces_NiSiSeQuito()
        {
            FilaFacturaCorreoSombra f = Fila();
            foreach (bool aMano in new[] { false, true })
            {
                Assert.AreEqual(ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA, Codigo(f, aMano, Guardado(huella: f.Huella.ToUpperInvariant())));
                Assert.AreEqual(ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA, Codigo(f, aMano, Guardado(correo: f.MensajeId, nombre: "factura.pdf", numero: "Z")));
                Assert.AreEqual(ReglaAdjuntarFacturaCorreo.YA_QUITADA, Codigo(f, aMano, Guardado(huella: f.Huella, borrado: true)));
            }
            // Quitado uno y vivo otro: está
            Assert.AreEqual(8, ReglaAdjuntarFacturaCorreo.Decidir(f, new[] { Guardado(7, f.Huella, borrado: true), Guardado(8, f.Huella) }, false).Documento.Id);
        }

        [TestMethod]
        public void Regla_OtroPdfDeLaMismaFactura_SolaNo_AManoAvisando()
        {
            DocumentoYaGuardado otro = Guardado(numero: "F/1");
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.OTRO_DOCUMENTO, Codigo(Fila(), false, otro));
            DecisionAdjuntarFactura d = ReglaAdjuntarFacturaCorreo.Decidir(Fila(), new[] { otro }, true);
            Assert.IsTrue(d.Adjuntar);
            StringAssert.Contains(d.Avisos.Single(), "otro documento");
            // El albarán, uno quitado o el de otro proveedor no cuentan
            otro.Tipo = "Albaran";
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, Codigo(Fila(), false, otro));
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, Codigo(Fila(), false, Guardado(borrado: true)));
            DocumentoYaGuardado ajeno = Guardado();
            ajeno.Proveedor = "901";
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, Codigo(Fila(), false, ajeno));
        }

        [TestMethod]
        public void Regla_SinAncla_SinPdf_YMetaSinRegistrar_No()
        {
            FilaFacturaCorreoSombra f = Fila();
            f.NumeroFactura = null;
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.FALTAN_DATOS, Codigo(f, true));
            f = Fila();
            f.Huella = null;
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.SIN_PDF, Codigo(f, true));
            f = Fila(numero: "FBADS-1-2");
            f.FacturaRegistrada = null;
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.FACTURA_META, Codigo(f, true));
            f.FacturaRegistrada = "FC2";
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, Codigo(f, true));
        }

        [TestMethod]
        public void Documento_ConSuAncla_OrigenCorreoYAmbitoCompras()
        {
            FilaFacturaCorreoSombra f = Fila();
            f.NombreAdjunto = "factura.pdf (2)";
            f.TipoDocumento = ReglaFacturaCorreo.TIPO_RECTIFICATIVA;
            AdjuntoPedidoCompraNuevo d = ReglaAdjuntarFacturaCorreo.Documento(f, PDF, "yo");

            Assert.AreEqual("1", d.Empresa);
            Assert.AreEqual("900", d.Proveedor);
            Assert.AreEqual("F-1", d.NumeroDocumentoProv);
            Assert.AreEqual(900001, d.Pedido);
            Assert.AreEqual("FC1", d.FacturaCmp);
            Assert.AreEqual("CorreoCompras", d.Origen);
            Assert.AreEqual("Compras", d.Ambito);
            Assert.AreEqual("Rectificativa", d.Tipo);
            Assert.AreEqual(f.MensajeId, d.CorreoMensajeId);
            Assert.AreEqual("factura (2).pdf", d.Nombre);
        }

        [TestMethod]
        public void Sql_ConLosQuitados_YElMismoPorHuellaOCorreo()
        {
            Assert.IsFalse(RepositorioAdjuntarFacturasCorreoSql.SQL_EL_MISMO.Contains("Borrado = 0"));
            Assert.IsFalse(RepositorioAdjuntarFacturasCorreoSql.SQL_GUARDADOS.Contains("Borrado = 0"));
            StringAssert.Contains(RepositorioAdjuntarFacturasCorreoSql.SQL_EL_MISMO, "Huella = @huella OR (CorreoMensajeId = @correo AND Nombre = @nombre)");
        }

        // ------------------------------------------------------------------ dobles

        private class Entorno : IRepositorioAdjuntarFacturasCorreo
        {
            public List<FilaFacturaCorreoSombra> Filas { get; } = new List<FilaFacturaCorreoSombra>();
            public List<DocumentoYaGuardado> Documentos { get; } = new List<DocumentoYaGuardado>();
            public List<AdjuntoPedidoCompraNuevo> Creados { get; } = new List<AdjuntoPedidoCompraNuevo>();
            public List<Exception> Registradas { get; } = new List<Exception>();
            public EstadoTablaDocumentos EstadoTabla { get; set; } = EstadoTablaDocumentos.SinContenido;
            public string Interruptor { get; set; }
            public Func<AdjuntoPedidoCompraNuevo, bool> FallaAlGrabar { get; set; } = _ => false;
            public IRepositorioFacturasCorreoSombra Sombra { get; } = A.Fake<IRepositorioFacturasCorreoSombra>();
            public ILectorBuzonCompras Lector { get; } = A.Fake<ILectorBuzonCompras>();
            public IAlmacenDocumentosProveedor Almacen { get; } = A.Fake<IAlmacenDocumentosProveedor>();

            public Entorno(params FilaFacturaCorreoSombra[] filas)
            {
                Filas.AddRange(filas);
                A.CallTo(() => Sombra.ExisteTabla()).Returns(true);
                A.CallTo(() => Sombra.Leer(A<DateTime>._, A<int>._)).ReturnsLazily((DateTime desde, int maximo) => Filas.Where(f => f.Recibido >= desde).ToList());
                A.CallTo(() => Lector.LeerPagina(A<string>._, A<DateTime>._, A<DateTime>._)).ReturnsLazily((string enlace, DateTime desde, DateTime hasta) =>
                    new LecturaBuzonCompras { Correos = Filas.Where(f => f.Recibido >= desde && f.Recibido < hasta).Select(f => new CorreoCompras { Id = "g" + f.Id, MensajeId = f.MensajeId }).ToList() });
                A.CallTo(() => Lector.LeerPdfs(A<string>._, A<int>._, A<long>._)).Returns(new List<PdfAdjunto>
                {
                    new PdfAdjunto { Nombre = "factura.pdf", Contenido = new byte[] { 1 } }, new PdfAdjunto { Nombre = "factura.pdf", Contenido = PDF }
                });
                A.CallTo(() => Almacen.Configurado).Returns(true);
                A.CallTo(() => Almacen.Contenedor).Returns("documentos-proveedor");
                A.CallTo(() => Almacen.ExisteContenedor()).Returns(true);
            }

            public EstadoTablaDocumentos Estado() => EstadoTabla;
            public FilaFacturaCorreoSombra LeerFila(int id) => Filas.FirstOrDefault(f => f.Id == id);
            public List<DocumentoYaGuardado> LeerGuardados(IReadOnlyCollection<FilaFacturaCorreoSombra> filas) => Documentos.ToList();

            public Func<List<int>> PedidosDeFactura { get; set; } = () => new List<int>();
            public List<string> FacturasBuscadas { get; } = new List<string>();
            public List<int> LeerPedidosDeFactura(string empresa, string proveedor, string factura)
            {
                FacturasBuscadas.Add($"{empresa}|{proveedor}|{factura}");
                return PedidosDeFactura();
            }

            public (FilaDocumentoProveedor Fila, bool Creada) CrearSiNoEsta(AdjuntoPedidoCompraNuevo d)
            {
                if (FallaAlGrabar(d))
                {
                    throw new InvalidOperationException("La base de datos ha fallado");
                }
                string huella = HuellaAdjunto.Calcular(d.Contenido);
                DocumentoYaGuardado ya = Documentos.FirstOrDefault(x => x.Huella == huella);
                if (ya != null)
                {
                    return (new FilaDocumentoProveedor { Id = ya.Id }, false);
                }
                Creados.Add(d);
                int id = 100 + Creados.Count;
                Documentos.Add(new DocumentoYaGuardado
                {
                    Id = id, Empresa = d.Empresa, Proveedor = d.Proveedor, NumeroDocumentoProv = d.NumeroDocumentoProv, Huella = huella,
                    CorreoMensajeId = d.CorreoMensajeId, Nombre = d.Nombre, Tipo = d.Tipo, Origen = d.Origen, Usuario = d.Usuario
                });
                return (new FilaDocumentoProveedor { Id = id, Empresa = d.Empresa, Ambito = d.Ambito, Usuario = d.Usuario, Nombre = d.Nombre }, true);
            }

            public ServicioAdjuntarFacturasCorreo Servicio() => new ServicioAdjuntarFacturasCorreo(Sombra, this, Almacen, Lector,
                A.Fake<ILectorAmbitosDocumentos>(), () => Interruptor, Registradas.Add, () => AHORA);

            public void NadaSubido() => A.CallTo(() => Almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
            public void Subido(int veces) => A.CallTo(() => Almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustHaveHappened(veces, Times.Exactly);
        }

        // ------------------------------------------------------------------ el job

        [TestMethod]
        public async Task Job_SinFila_ApagadoYNoMiraNada()
        {
            var e = new Entorno(Fila());

            ResultadoPasadaAdjuntar r = await e.Servicio().AdjuntarSeguras(4, true);

            Assert.AreEqual(ModoAdjuntarFacturasCorreo.Apagado, r.Modo);
            Assert.AreEqual(0, e.Creados.Count);
            e.NadaSubido();
            A.CallTo(() => e.Sombra.Leer(A<DateTime>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_Ensayo_DiceQueAdjuntaria_SinEscribirNiBajarElCorreo()
        {
            var e = new Entorno(Fila(), Fila(2, "Probable")) { Interruptor = "Ensayo" };

            ResultadoPasadaAdjuntar r = await e.Servicio().AdjuntarSeguras(4, haySegurasNuevas: true);

            Assert.AreEqual(1, r.SeAdjuntarian);
            Assert.AreEqual(0, e.Creados.Count);
            e.NadaSubido();
            A.CallTo(() => e.Lector.LeerPagina(A<string>._, A<DateTime>._, A<DateTime>._)).MustNotHaveHappened();
            StringAssert.Contains(e.Registradas.Single().Message, "ENSAYO");

            _ = await e.Servicio().AdjuntarSeguras(4, haySegurasNuevas: false);
            Assert.AreEqual(1, e.Registradas.Count, "Sin Seguras nuevas no se repite el aviso.");
        }

        [TestMethod]
        public async Task Job_Encendido_SoloLaSegura_YLaSegundaPasadaNoRepite()
        {
            var e = new Entorno(Fila(), Fila(2, "Probable"), Fila(3, "Dudosa")) { Interruptor = "Encendido" };

            ResultadoPasadaAdjuntar r = await e.Servicio().AdjuntarSeguras(4, true);
            ResultadoPasadaAdjuntar segunda = await e.Servicio().AdjuntarSeguras(4, false);

            Assert.AreEqual(1, r.Adjuntadas);
            AdjuntoPedidoCompraNuevo d = e.Creados.Single();
            Assert.AreEqual($"1/2026/{HuellaAdjunto.Calcular(PDF)}.pdf", d.RutaBlob);
            Assert.AreEqual("documentos-proveedor", d.Contenedor);
            Assert.AreEqual(ServicioAdjuntarFacturasCorreo.USUARIO_JOB, d.Usuario);
            CollectionAssert.AreEqual(PDF, d.Contenido, "Se elige el PDF por la huella, no por el nombre.");
            Assert.AreEqual(0, segunda.Adjuntadas);
            Assert.AreEqual(1, segunda.YaEstaban);
            e.Subido(1);
            Assert.AreEqual(1, e.Registradas.Count);
        }

        [TestMethod]
        public async Task Job_ElMismoPdfEnDosCorreos_UnSoloDocumento()
        {
            var e = new Entorno(Fila(1), Fila(2)) { Interruptor = "Encendido" };

            ResultadoPasadaAdjuntar r = await e.Servicio().AdjuntarSeguras(4, true);

            Assert.AreEqual(1, r.Adjuntadas);
            Assert.AreEqual(1, r.YaEstaban);
            Assert.AreEqual(1, e.Creados.Count);
        }

        [TestMethod]
        public async Task Job_BlobSubidoYFilaNoEscrita_NoQuedaFila_SigueConLasDemas_YSeReintenta()
        {
            byte[] pdf2 = Encoding.UTF8.GetBytes("otro pdf");
            var e = new Entorno(Fila(1), Fila(2, pdf: pdf2, numero: "F-2")) { Interruptor = "Encendido", FallaAlGrabar = d => d.NumeroDocumentoProv == "F-1" };
            A.CallTo(() => e.Lector.LeerPdfs("g2", A<int>._, A<long>._)).Returns(new List<PdfAdjunto> { new PdfAdjunto { Contenido = pdf2 } });

            ResultadoPasadaAdjuntar r = await e.Servicio().AdjuntarSeguras(4, true);

            Assert.AreEqual(1, r.Fallidas);
            Assert.AreEqual(1, r.Adjuntadas);
            Assert.AreEqual("F-2", e.Creados.Single().NumeroDocumentoProv);
            StringAssert.Contains(e.Registradas.Single().Message, "se reintentan");

            e.FallaAlGrabar = _ => false;
            ResultadoPasadaAdjuntar segunda = await e.Servicio().AdjuntarSeguras(4, false);
            Assert.AreEqual(1, segunda.Adjuntadas);
            Assert.AreEqual("F-1", e.Creados.Last().NumeroDocumentoProv);
            A.CallTo(() => e.Almacen.Subir($"1/2026/{HuellaAdjunto.Calcular(PDF)}.pdf", A<byte[]>._, "application/pdf")).MustHaveHappenedTwiceExactly();
        }

        [TestMethod]
        public async Task Job_FallaLaSubida_ONoHayContenedor_NoSeGrabaFila()
        {
            var e = new Entorno(Fila()) { Interruptor = "Encendido" };
            A.CallTo(() => e.Almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).ThrowsAsync(new Exception("Azure no contesta"));
            Assert.AreEqual(1, (await e.Servicio().AdjuntarSeguras(4, true)).Fallidas);
            Assert.AreEqual(0, e.Creados.Count);

            var sin = new Entorno(Fila()) { Interruptor = "Encendido" };
            A.CallTo(() => sin.Almacen.ExisteContenedor()).Returns(false);
            Assert.AreEqual(1, (await sin.Servicio().AdjuntarSeguras(4, true)).Fallidas);
            Assert.AreEqual(0, sin.Creados.Count);
        }

        [TestMethod]
        public async Task Job_AntesDelScriptA_NoAdjunta_YNuncaLanza()
        {
            var e = new Entorno(Fila()) { Interruptor = "Encendido", EstadoTabla = EstadoTablaDocumentos.Original };
            StringAssert.Contains((await e.Servicio().AdjuntarSeguras(4, true)).Mensaje, "DocumentosProveedor_Blob.sql");
            e.NadaSubido();

            A.CallTo(() => e.Sombra.Leer(A<DateTime>._, A<int>._)).Throws(new Exception("sin conexión"));
            StringAssert.Contains((await e.Servicio().AdjuntarSeguras(4, true)).Mensaje, "sin conexión");
        }

        [TestMethod]
        public async Task Pasada_SiLaSombraNoHaLeido_NoAdjunta()
        {
            var e = new Entorno(Fila()) { Interruptor = "Encendido" };
            var apagada = new ServicioFacturasCorreoSombra(e.Lector, null, e.Sombra, () => null, null, () => AHORA);
            Assert.IsNull(await FacturasCorreoSombraJobsService.LeerYAdjuntar(apagada, e.Servicio()));
            Assert.AreEqual(0, e.Creados.Count);

            // El buzón de mentira no trae correos con adjuntos: no hay nada nuevo, pero la Segura pendiente se adjunta
            var encendida = new ServicioFacturasCorreoSombra(e.Lector, null, e.Sombra, () => "1", null, () => AHORA);
            Assert.AreEqual(1, (await FacturasCorreoSombraJobsService.LeerYAdjuntar(encendida, e.Servicio())).Adjuntadas);
        }

        // ------------------------------------------------------------------ el pedido de una factura ya registrada (Carlos 23/12/26)

        private static async Task<Entorno> AdjuntarSinPedido(Func<List<int>> pedidos, string factura = "FC1")
        {
            FilaFacturaCorreoSombra f = Fila();
            f.PedidoCompra = null;
            f.FacturaRegistrada = factura;
            var e = new Entorno(f) { Interruptor = "Encendido", PedidosDeFactura = pedidos };
            Assert.AreEqual(1, (await e.Servicio().AdjuntarSeguras(4, true)).Adjuntadas);
            return e;
        }

        [TestMethod]
        public async Task Pedido_DeLasLineasDeLaFactura_SoloSiEsUno()
        {
            Entorno uno = await AdjuntarSinPedido(() => new List<int> { 900005 });
            Assert.AreEqual(900005, uno.Creados.Single().Pedido);
            Assert.AreEqual("FC1", uno.Creados.Single().FacturaCmp);
            Assert.AreEqual("1|900|FC1", uno.FacturasBuscadas.Single());

            Assert.IsNull((await AdjuntarSinPedido(() => new List<int> { 900005, 900006 })).Creados.Single().Pedido, "Varios: sin pedido");
            Assert.IsNull((await AdjuntarSinPedido(() => new List<int>())).Creados.Single().Pedido, "Ninguno: sin pedido");
        }

        [TestMethod]
        public async Task Pedido_SoloSeBuscaCuandoHaceFalta_YSiFallaSeGuardaSinEl()
        {
            var conPedido = new Entorno(Fila()) { Interruptor = "Encendido" };
            _ = await conPedido.Servicio().AdjuntarSeguras(4, true);
            Assert.AreEqual(900001, conPedido.Creados.Single().Pedido);
            Assert.AreEqual(0, conPedido.FacturasBuscadas.Count, "La sombra ya lo trae");
            Assert.AreEqual(0, (await AdjuntarSinPedido(() => new List<int> { 1 }, null)).FacturasBuscadas.Count, "Sin factura registrada");

            Entorno falla = await AdjuntarSinPedido(() => throw new Exception("sin conexión"));
            Assert.IsNull(falla.Creados.Single().Pedido);
            Assert.IsTrue(falla.Registradas.Any(x => x.Message.Contains("se guarda sin pedido")));
        }

        // ------------------------------------------------------------------ el controlador

        private static ClaimsPrincipal Usuario(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Usuario") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private static FacturasProveedorController Controlador(Entorno e, string grupo = Constantes.GruposSeguridad.COMPRAS) => new FacturasProveedorController
        {
            Request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/FacturasProveedor/Correo/Adjuntar"),
            Configuration = new HttpConfiguration(),
            User = Usuario(grupo),
            CrearServicioAdjuntar = e.Servicio
        };

        private static async Task<(HttpStatusCode, ResultadoAdjuntarFacturaCorreoDTO)> Post(Entorno e, int id, bool? ensayo, string grupo = Constantes.GruposSeguridad.COMPRAS)
        {
            var r = (NegotiatedContentResult<ResultadoAdjuntarFacturaCorreoDTO>)await Controlador(e, grupo).PostCorreoAdjuntar(id, ensayo);
            return (r.StatusCode, r.Content);
        }

        [TestMethod]
        public void Get_DiceLoAdjuntadoYLoQueSeHaria()
        {
            FilaFacturaCorreoSombra guardada = Fila(4, pdf: new byte[] { 4 }, numero: "F-4");
            var e = new Entorno(Fila(), Fila(2, "Probable", new byte[] { 2 }, "F-2"), Fila(3, "NoEsFactura", new byte[] { 3 }), guardada);
            e.Documentos.Add(Guardado(55, guardada.Huella, "F-4"));

            RespuestaAdjuntarFacturasCorreoDTO r = ((OkNegotiatedContentResult<RespuestaAdjuntarFacturasCorreoDTO>)Controlador(e).GetCorreoAdjuntar()).Content;

            Assert.AreEqual("Apagado", r.Modo);
            Assert.AreEqual(3, r.Filas.Count, "Sin «todas», lo que no es factura no sale.");
            Assert.AreEqual(1, r.Adjuntadas);
            Assert.AreEqual(1, r.SeAdjuntarian);
            Assert.AreEqual(1, r.SoloAMano);
            Assert.AreEqual(55, r.Filas.Single(f => f.Id == 4).DocumentoId);
            Assert.AreEqual(4, ((OkNegotiatedContentResult<RespuestaAdjuntarFacturasCorreoDTO>)Controlador(e).GetCorreoAdjuntar(7, true)).Content.Filas.Count);
            Assert.IsInstanceOfType(Controlador(e).GetCorreoAdjuntar(61), typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(HttpStatusCode.Forbidden,
                ((NegotiatedContentResult<HttpError>)Controlador(e, Constantes.GruposSeguridad.ALMACEN).GetCorreoAdjuntar()).StatusCode);
        }

        [TestMethod]
        public async Task Post_EnsayoPorDefecto_YDeVerdad201_AunqueElJobEsteApagado()
        {
            var e = new Entorno(Fila(1, "Probable"));

            (HttpStatusCode http, ResultadoAdjuntarFacturaCorreoDTO r) = await Post(e, 1, null);
            Assert.AreEqual(HttpStatusCode.OK, http);
            Assert.IsTrue(r.Ensayo && !r.Adjuntada);
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.ADJUNTAR, r.Codigo);
            e.NadaSubido();

            (http, r) = await Post(e, 1, false);
            Assert.AreEqual(HttpStatusCode.Created, http);
            Assert.IsTrue(r.Adjuntada && r.Factura.Adjuntada);
            Assert.AreEqual(101, r.Documento.Id);
            StringAssert.Contains(e.Creados.Single().Usuario, "Usuario");

            (http, r) = await Post(e, 1, false);
            Assert.AreEqual(HttpStatusCode.Conflict, http);
            Assert.AreEqual(ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA, r.Codigo);
            Assert.AreEqual(101, r.Factura.DocumentoId);
            Assert.AreEqual(1, e.Creados.Count);
        }

        [TestMethod]
        public async Task Post_403_404_YFallosClarosSinNadaAMedias()
        {
            var e = new Entorno(Fila());
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Post(e, 1, false, Constantes.GruposSeguridad.VENDEDORES)).Item1);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Post(e, 99, false)).Item1);

            e.FallaAlGrabar = _ => true;
            (HttpStatusCode http, ResultadoAdjuntarFacturaCorreoDTO r) = await Post(e, 1, false);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, http);
            Assert.IsFalse(r.Adjuntada);
            Assert.IsFalse(r.Mensaje.Contains("base de datos ha fallado"), "El error técnico va a ELMAH, no al usuario.");
            Assert.AreEqual(1, e.Registradas.Count);

            A.CallTo(() => e.Lector.LeerPdfs(A<string>._, A<int>._, A<long>._)).Returns(new List<PdfAdjunto> { new PdfAdjunto { Contenido = new byte[] { 9 } } });
            (http, r) = await Post(e, 1, false);
            Assert.AreEqual(HttpStatusCode.Conflict, http);
            Assert.AreEqual(ServicioAdjuntarFacturasCorreo.CODIGO_PDF_DISTINTO, r.Codigo);

            A.CallTo(() => e.Lector.LeerPagina(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturaBuzonCompras());
            Assert.AreEqual(ServicioAdjuntarFacturasCorreo.CODIGO_CORREO_NO_ENCONTRADO, (await Post(e, 1, false)).Item2.Codigo);

            A.CallTo(() => e.Lector.LeerPagina(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturaBuzonCompras { Error = "429" });
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await Post(e, 1, false)).Item1);
            Assert.AreEqual(0, e.Creados.Count);
        }
    }
}
