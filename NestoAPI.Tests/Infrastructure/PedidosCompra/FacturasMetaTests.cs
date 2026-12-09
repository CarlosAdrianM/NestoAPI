using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Facturas de Meta Ads a partir de su PDF (Carlos 09/12/26): extractor, regla, pedido, sin repetir, ensayo por defecto, permisos,
    /// adjuntos de los pedidos de compra y el pago pendiente para el cuadre de banco. El texto de ejemplo está construido con los datos de
    /// la factura real FBADS-588-106997973 (no es el texto literal del PDF).
    /// </summary>
    [TestClass]
    public class FacturasMetaTests
    {
        internal const string TEXTO_EJEMPLO = @"Recibo
Factura n.º FBADS-588-106997973
Fecha de la factura/pago 26 nov 2026
Importe pagado
50,27 €
Identificador de la transacción
30012107341811745-30012107428478403
Método de pago
PayPal
Identificador de la cuenta publicitaria: 463183770715787
Facturado a
Nueva Visión, S.A.
Calle Ejemplo 1, Algete
ESA78368255
Meta Platforms Ireland Limited
4 Grand Canal Square, Grand Canal Harbour
Dublín 2, Irlanda
IVA: IE9692928F
Campañas
Del 20 nov 2026 al 26 nov 2026
NV | HARMONIA | LEADS | NOV26
49,00 €
Comisiones por ubicación
1,27 €
Total 50,27 €
El cliente tiene que liquidar el IVA en virtud del artículo 196 de la Directiva 2006/112/CE del Consejo.";

        // ------------------------------------------------------------------ extractor

        [TestMethod]
        public void Extractor_TextoDeEjemplo_LeeTodosLosDatos()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO);

            Assert.AreEqual("FBADS-588-106997973", f.NumeroFactura);
            Assert.AreEqual(new DateTime(2026, 11, 26), f.Fecha);
            Assert.AreEqual("Etiqueta", f.FechaOrigen);
            Assert.AreEqual(50.27m, f.ImporteTotal);
            Assert.AreEqual("Etiqueta", f.ImporteOrigen);
            Assert.AreEqual("EUR", f.Moneda);
            Assert.AreEqual("30012107341811745-30012107428478403", f.IdTransaccion);
            Assert.AreEqual("463183770715787", f.CuentaPublicitaria);
            Assert.AreEqual("IE9692928F", f.IvaEmisor);
            Assert.AreEqual("ESA78368255", f.IvaCliente);
            Assert.IsTrue(f.EmisorMeta);
            Assert.IsFalse(f.LlevaIva);
            Assert.IsTrue(f.InversionSujetoPasivo);
            Assert.AreEqual(2, f.Detalle.Count, string.Join(" | ", f.Detalle.Select(d => d.Concepto + "=" + d.Importe)));
            Assert.AreEqual("NV | HARMONIA | LEADS | NOV26", f.Detalle[0].Concepto);
            Assert.AreEqual(49.00m, f.Detalle[0].Importe);
            Assert.AreEqual(1.27m, f.Detalle[1].Importe);
            Assert.AreEqual("NV | HARMONIA | LEADS | NOV26", f.CampanaPrincipal);
            Assert.IsTrue(f.Encontrados.Values.All(v => v), "todos los datos encontrados");
            Assert.IsTrue(ReglaFacturaMeta.Decidir(f).Registrable, string.Join(" ", ReglaFacturaMeta.Decidir(f).Motivos));
        }

        [TestMethod]
        public void Extractor_ConElDetalleYElImporteEnLaMismaLinea_YLosTrozosEnOtroOrden()
        {
            string texto = "Meta Platforms Ireland Limited · IE9692928F\nComisiones por ubicación 1,27 €\nNV | HARMONIA | LEADS | NOV26 49,00 €\n" +
                "Total pagado: 50,27 €\nCliente: Nueva Visión, S.A. (ESA78368255)\nFactura n.º FBADS-588-106997973\nPagado el 26 nov. 2026\n" +
                "Inversión del sujeto pasivo";
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(texto);

            Assert.AreEqual(2, f.Detalle.Count);
            Assert.AreEqual(50.27m, f.ImporteTotal);
            Assert.AreEqual(new DateTime(2026, 11, 26), f.Fecha);
            Assert.IsTrue(ReglaFacturaMeta.Decidir(f).Registrable, string.Join(" ", ReglaFacturaMeta.Decidir(f).Motivos));
        }

        [TestMethod]
        public void Extractor_SinDetalle_SeRegistraIgual()
        {
            string texto = Quitar(TEXTO_EJEMPLO, "NV | HARMONIA | LEADS | NOV26\n49,00 €\n", "Comisiones por ubicación\n1,27 €\n");
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(texto);

            Assert.AreEqual(0, f.Detalle.Count);
            Assert.IsNull(f.CampanaPrincipal);
            Assert.IsTrue(ReglaFacturaMeta.Decidir(f).Registrable);
        }

        [TestMethod]
        public void Extractor_ImporteConMiles()
        {
            string texto = TEXTO_EJEMPLO.Replace("50,27 €", "1.234,56 €").Replace("49,00 €", "1.200,00 €").Replace("1,27 €", "34,56 €");
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(texto);

            Assert.AreEqual(1234.56m, f.ImporteTotal);
            Assert.AreEqual(1200.00m, f.Detalle[0].Importe);
            Assert.IsTrue(ReglaFacturaMeta.Decidir(f).Registrable, string.Join(" ", ReglaFacturaMeta.Decidir(f).Motivos));
        }

        [TestMethod]
        public void Extractor_FechaConElMesCompleto()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("Fecha de la factura/pago 26 nov 2026", "Fecha de pago: 3 de septiembre de 2026"));

            Assert.AreEqual(new DateTime(2026, 9, 3), f.Fecha);
            Assert.AreEqual("Etiqueta", f.FechaOrigen);
        }

        [TestMethod]
        public void Extractor_SinEtiquetaDeFecha_LaMasRecienteYLoDice()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("Fecha de la factura/pago 26 nov 2026", "Recibo de pago"));

            Assert.AreEqual(new DateTime(2026, 11, 26), f.Fecha, "la última del periodo");
            Assert.AreEqual("UltimaFecha", f.FechaOrigen);
        }

        [TestMethod]
        public void Extractor_MesesAbreviadosYCompletos()
        {
            Assert.AreEqual(1, ExtractorFacturaMeta.NumeroMes("ene"));
            Assert.AreEqual(3, ExtractorFacturaMeta.NumeroMes("marzo"));
            Assert.AreEqual(5, ExtractorFacturaMeta.NumeroMes("may"));
            Assert.AreEqual(9, ExtractorFacturaMeta.NumeroMes("sept."));
            Assert.AreEqual(9, ExtractorFacturaMeta.NumeroMes("setiembre"));
            Assert.AreEqual(12, ExtractorFacturaMeta.NumeroMes("diciembre"));
        }

        [TestMethod]
        public void Extractor_TextoVacio_NadaEncontradoYNoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer("");

            Assert.IsTrue(f.Encontrados.Values.All(v => !v));
            Assert.IsFalse(ReglaFacturaMeta.Decidir(f).Registrable);
        }

        // ------------------------------------------------------------------ regla

        [TestMethod]
        public void Regla_ConIva_NoSeRegistraSola()
        {
            string texto = TEXTO_EJEMPLO.Replace("Total 50,27 €", "IVA (21 %) 10,56 €\nTotal 50,27 €");
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(texto);

            Assert.IsTrue(f.LlevaIva);
            DecisionFacturaMeta d = ReglaFacturaMeta.Decidir(f);
            Assert.IsFalse(d.Registrable);
            StringAssert.StartsWith(d.Mensaje, "No se registra sola, revísela Administración:");
            StringAssert.Contains(d.Mensaje, "lleva IVA");
        }

        [TestMethod]
        public void Regla_SinLaFraseDeInversion_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace(
                "El cliente tiene que liquidar el IVA en virtud del artículo 196 de la Directiva 2006/112/CE del Consejo.", "Gracias."));

            Assert.IsFalse(f.InversionSujetoPasivo);
            StringAssert.Contains(ReglaFacturaMeta.Decidir(f).Mensaje, "inversión del sujeto pasivo");
        }

        [TestMethod]
        public void Regla_OtroCliente_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("ESA78368255", "ESB12345678").Replace("Nueva Visión, S.A.", "Otra, S.L."));

            DecisionFacturaMeta d = ReglaFacturaMeta.Decidir(f);
            Assert.IsFalse(d.Registrable);
            StringAssert.Contains(d.Mensaje, "B12345678");
        }

        [TestMethod]
        public void Regla_OtroEmisor_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("Meta Platforms Ireland Limited", "Google Ireland Limited").Replace("IE9692928F", "IE6388047V"));

            Assert.IsFalse(ReglaFacturaMeta.Decidir(f).Registrable);
        }

        [TestMethod]
        public void Regla_ElDetalleNoCuadra_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("1,27 €", "1,28 €"));

            DecisionFacturaMeta d = ReglaFacturaMeta.Decidir(f);
            Assert.IsFalse(d.Registrable);
            StringAssert.Contains(d.Mensaje, "El detalle suma");
            StringAssert.Contains(d.Mensaje, "28");
        }

        [TestMethod]
        public void Regla_EnDolares_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("€", "USD"));

            Assert.AreEqual("USD", f.Moneda);
            StringAssert.Contains(ReglaFacturaMeta.Decidir(f).Mensaje, "USD");
        }

        [TestMethod]
        public void Regla_SinNumeroDeFactura_NoSeRegistra()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO.Replace("FBADS-588-106997973", "pendiente"));

            Assert.IsNull(f.NumeroFactura);
            StringAssert.Contains(ReglaFacturaMeta.Decidir(f).Mensaje, "número de factura");
        }

        // ------------------------------------------------------------------ el pedido

        private static ProveedorFacturaMeta Meta() => new ProveedorFacturaMeta { Numero = "1252", Contacto = "0", Nombre = "META PLATFORMS IRELAND LIMITED", Iva = "G21", PeriodoFacturacion = "NRM" };

        [TestMethod]
        public void Pedido_ComoLosDeAdministracion()
        {
            FacturaMetaLeida f = ExtractorFacturaMeta.Extraer(TEXTO_EJEMPLO);
            PlanPedidoFacturaMetaDTO plan = ReglaPedidoFacturaMeta.Plan(f, new ParametrosFacturasMeta(), Meta());
            PedidoCompraDTO pedido = ReglaPedidoFacturaMeta.Pedido(plan, Meta(), "NUEVAVISION\\Alfredo");

            Assert.AreEqual("1252", pedido.Proveedor);
            Assert.AreEqual("0", pedido.Contacto);
            Assert.AreEqual(new DateTime(2026, 11, 26), pedido.Fecha);
            Assert.AreEqual("TAR", pedido.FormaPago);
            Assert.AreEqual("CONTADO", pedido.PlazosPago);
            Assert.AreEqual("G21", pedido.CodigoIvaProveedor);
            Assert.AreEqual("FBADS-588-106997973", pedido.FacturaProveedor);
            StringAssert.Contains(pedido.Comentarios, "30012107341811745-30012107428478403");
            LineaPedidoCompraDTO linea = pedido.Lineas.Single();
            Assert.AreEqual(Constantes.TiposLineaCompra.CUENTA_CONTABLE, linea.TipoLinea);
            Assert.AreEqual("62700003", linea.Producto);
            Assert.AreEqual("EX", linea.CodigoIvaProducto);
            Assert.AreEqual(0m, linea.PorcentajeIva);
            Assert.AreEqual(50.27m, linea.BaseImponible);
            Assert.AreEqual(50.27m, pedido.Total);
            Assert.AreEqual("ALG", linea.Delegacion);
            Assert.AreEqual("VAR", linea.FormaVenta);
            Assert.AreEqual("ADM", linea.Departamento);
            Assert.AreEqual("CA", linea.CentroCoste);
            Assert.AreEqual("Publicidad Meta NV | HARMONIA | LEADS | NOV26", linea.Texto);
        }

        [TestMethod]
        public void Pedido_TextoRecortadoYNumeroLargo_LosUltimosCaracteresYElEnteroEnElComentario()
        {
            var f = new FacturaMetaLeida
            {
                NumeroFactura = "FBADS-12345678-1234567890123",
                Fecha = new DateTime(2026, 12, 1),
                ImporteTotal = 10m,
                Detalle = { new LineaFacturaMeta { Concepto = new string('X', 60), Importe = 10m } }
            };
            PlanPedidoFacturaMetaDTO plan = ReglaPedidoFacturaMeta.Plan(f, new ParametrosFacturasMeta(), Meta());

            Assert.AreEqual(50, plan.Texto.Length);
            Assert.AreEqual(20, plan.NumeroFacturaProveedor.Length);
            Assert.IsTrue("FBADS-12345678-1234567890123".EndsWith(plan.NumeroFacturaProveedor, StringComparison.Ordinal));
            StringAssert.Contains(plan.Comentarios, "FBADS-12345678-1234567890123");
        }

        [TestMethod]
        public void Parametros_PorDatoYConLosDeCodigoSinFila()
        {
            ParametrosFacturasMeta sinFilas = ParametrosFacturasMeta.Leer(_ => null);
            Assert.IsFalse(sinFilas.Encendido);
            Assert.AreEqual("1252", sinFilas.Proveedor);
            Assert.AreEqual("62700003", sinFilas.Cuenta);

            var filas = new Dictionary<string, string> { [ParametrosFacturasMeta.CLAVE_INTERRUPTOR] = "1", [ParametrosFacturasMeta.CLAVE_CUENTA] = " 62700009 " };
            ParametrosFacturasMeta p = ParametrosFacturasMeta.Leer(c => filas.TryGetValue(c, out string v) ? v : null);
            Assert.IsTrue(p.Encendido);
            Assert.AreEqual("62700009", p.Cuenta);
            Assert.AreEqual("ALG", p.Delegacion);

            Assert.IsFalse(ParametrosFacturasMeta.Leer(_ => throw new InvalidOperationException("sin BD")).Encendido);
        }

        // ------------------------------------------------------------------ el servicio

        private IRepositorioFacturasMeta repositorio;
        private ILectorTextoPdf lector;
        private ParametrosFacturasMeta parametros;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioFacturasMeta>();
            A.CallTo(() => repositorio.ExisteTablaAdjuntos()).Returns(true);
            A.CallTo(() => repositorio.LeerProveedor(A<string>._, A<string>._)).Returns(Meta());
            A.CallTo(() => repositorio.BuscarRegistrada(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._)).Returns((FacturaMetaYaRegistrada)null);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._))
                .Returns(new ResultadoRegistroFacturaMeta { Pedido = 221500, Factura = 98765, AsientoFactura = 4321, ExtractoProveedorPendiente = 777, Adjunto = 5 });
            lector = A.Fake<ILectorTextoPdf>();
            A.CallTo(() => lector.Leer(A<byte[]>._, A<int>._)).Returns(new ResultadoTextoPdf { Estado = EstadoPdfAdjunto.Leido, Texto = TEXTO_EJEMPLO });
            parametros = new ParametrosFacturasMeta { Encendido = true };
        }

        private ServicioFacturasMeta Servicio() => new ServicioFacturasMeta(repositorio, lector, () => parametros);

        private static List<PdfFacturaMeta> Pdfs(params byte[][] contenidos) =>
            contenidos.Select((c, i) => new PdfFacturaMeta { Nombre = $"factura{i}.pdf", Contenido = c }).ToList();

        [TestMethod]
        public async Task Servicio_Ensayo_DiceLoQueHariaYNoRegistra()
        {
            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 1, 2, 3 }), true, "NUEVAVISION\\Alfredo");

            ResultadoFacturaMetaDTO f = r.Facturas.Single();
            Assert.AreEqual(EstadosFacturaMeta.ENSAYO, f.Estado);
            Assert.IsTrue(f.Registrable);
            Assert.AreEqual("62700003", f.Plan.Cuenta);
            StringAssert.Contains(f.Mensaje, "Se crearía");
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_DeVerdad_RegistraPendienteDePagoConElPdf()
        {
            byte[] pdf = { 1, 2, 3 };
            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(pdf), false, "NUEVAVISION\\Alfredo");

            ResultadoFacturaMetaDTO f = r.Facturas.Single();
            Assert.AreEqual(EstadosFacturaMeta.REGISTRADA, f.Estado);
            Assert.AreEqual(221500, f.Pedido);
            Assert.AreEqual(777, f.ExtractoProveedorPendiente);
            Assert.AreEqual(5, f.Adjunto);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>.That.Matches(p => p.Proveedor == "1252" && p.Lineas.Single().Producto == "62700003"),
                A<PlanPedidoFacturaMetaDTO>._, "factura0.pdf", pdf, "NUEVAVISION\\Alfredo")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Servicio_YaRegistrada_NoRepiteYDiceDondeEsta()
        {
            A.CallTo(() => repositorio.BuscarRegistrada("1", "1252", "FBADS-588-106997973", "FBADS-588-106997973", A<string>._))
                .Returns(new FacturaMetaYaRegistrada { Pedido = 221400, Factura = 98000, DondeSeEncontro = "Factura" });

            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 9 }), false, "x");

            ResultadoFacturaMetaDTO f = r.Facturas.Single();
            Assert.AreEqual(ServicioFacturasMeta.CODIGO_YA_REGISTRADA, f.Codigo);
            Assert.AreEqual(221400, f.Pedido);
            StringAssert.Contains(f.Mensaje, "pedido 221400");
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_ElRegistroDiceQueYaEstaba_AlMismoTiempo_YaRegistrada()
        {
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._))
                .Throws(new FacturaCompraRechazadaException(ServicioFacturasMeta.CODIGO_YA_REGISTRADA, "ya") { Pedido = 221401 });

            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 9 }), false, "x");

            Assert.AreEqual(ServicioFacturasMeta.CODIGO_YA_REGISTRADA, r.Facturas.Single().Codigo);
            Assert.AreEqual(221401, r.Facturas.Single().Pedido);
        }

        [TestMethod]
        public async Task Servicio_ElMismoPdfDosVecesEnLaPeticion_SoloUnaVez()
        {
            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 7 }, new byte[] { 7 }), false, "x");

            Assert.AreEqual(EstadosFacturaMeta.REGISTRADA, r.Facturas[0].Estado);
            Assert.AreEqual(ServicioFacturasMeta.CODIGO_YA_REGISTRADA, r.Facturas[1].Codigo);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Servicio_NoRegistrable_NiSeIntenta()
        {
            A.CallTo(() => lector.Leer(A<byte[]>._, A<int>._)).Returns(new ResultadoTextoPdf
            {
                Estado = EstadoPdfAdjunto.Leido, Texto = TEXTO_EJEMPLO.Replace("Total 50,27 €", "IVA (21 %) 10,56 €\nTotal 50,27 €")
            });

            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 1 }), false, "x");

            Assert.AreEqual(ServicioFacturasMeta.CODIGO_NO_REGISTRABLE, r.Facturas.Single().Codigo);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_PdfEscaneado_NoRegistrable()
        {
            A.CallTo(() => lector.Leer(A<byte[]>._, A<int>._)).Returns(new ResultadoTextoPdf { Estado = EstadoPdfAdjunto.SinTexto });

            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 1 }), true, "x");

            StringAssert.Contains(r.Facturas.Single().Mensaje, "no tiene texto");
        }

        [TestMethod]
        public async Task Servicio_SinProveedor_NoRegistrable()
        {
            A.CallTo(() => repositorio.LeerProveedor(A<string>._, A<string>._)).Returns((ProveedorFacturaMeta)null);

            RespuestaFacturasMetaDTO r = await Servicio().Procesar(Pdfs(new byte[] { 1 }), true, "x");

            StringAssert.Contains(r.Facturas.Single().Mensaje, "No existe el proveedor 1252");
        }

        // ------------------------------------------------------------------ el controlador

        private static ClaimsPrincipal Usuario(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Alfredo") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private FacturasProveedorController Controlador(ClaimsPrincipal usuario, params (string Nombre, string Tipo, byte[] Contenido)[] ficheros)
        {
            var multipart = new MultipartFormDataContent();
            foreach ((string nombre, string tipo, byte[] contenido) in ficheros)
            {
                var parte = new ByteArrayContent(contenido);
                parte.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                multipart.Add(parte, "fichero", nombre);
            }
            return new FacturasProveedorController
            {
                Request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/FacturasProveedor/Meta") { Content = multipart },
                Configuration = new HttpConfiguration(),
                User = usuario,
                CrearServicio = Servicio
            };
        }

        [TestMethod]
        public void Permisos_AdministracionDireccionEInformatica()
        {
            Assert.IsTrue(ServicioFacturasMeta.PuedeRegistrar(Usuario(Constantes.GruposSeguridad.ADMINISTRACION)));
            Assert.IsTrue(ServicioFacturasMeta.PuedeRegistrar(Usuario(Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsTrue(ServicioFacturasMeta.PuedeRegistrar(Usuario(Constantes.GruposSeguridad.INFORMATICA)));
            Assert.IsFalse(ServicioFacturasMeta.PuedeRegistrar(Usuario(Constantes.GruposSeguridad.COMPRAS)));
            Assert.IsFalse(ServicioFacturasMeta.PuedeRegistrar(Usuario()));
            Assert.IsFalse(ServicioFacturasMeta.PuedeRegistrar(null));
        }

        [TestMethod]
        public async Task Controlador_SinPermiso_403()
        {
            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.COMPRAS), ("f.pdf", "application/pdf", new byte[] { 1 })).PostMeta();

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)r).StatusCode);
        }

        [TestMethod]
        public async Task Controlador_EnsayoPorDefecto()
        {
            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.ADMINISTRACION), ("f.pdf", "application/pdf", new byte[] { 1 })).PostMeta();

            var ok = (OkNegotiatedContentResult<RespuestaFacturasMetaDTO>)r;
            Assert.IsTrue(ok.Content.Ensayo);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
            Assert.IsTrue(FacturasProveedorController.EsEnsayo(null, null));
            Assert.IsTrue(FacturasProveedorController.EsEnsayo(null, "null"));
            Assert.IsFalse(FacturasProveedorController.EsEnsayo(null, "false"));
            Assert.IsFalse(FacturasProveedorController.EsEnsayo(false, null));
        }

        [TestMethod]
        public async Task Controlador_DeVerdadConElInterruptorApagado_409YNoRegistra()
        {
            parametros.Encendido = false;

            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.ADMINISTRACION), ("f.pdf", "application/pdf", new byte[] { 1 })).PostMeta(false);

            var conflicto = (NegotiatedContentResult<ErrorFacturasMetaDTO>)r;
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            Assert.AreEqual("REGISTRO_APAGADO", conflicto.Content.Codigo);
            A.CallTo(() => repositorio.Registrar(A<PedidoCompraDTO>._, A<PlanPedidoFacturaMetaDTO>._, A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_DeVerdadSinTabla_503()
        {
            A.CallTo(() => repositorio.ExisteTablaAdjuntos()).Returns(false);

            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.ADMINISTRACION), ("f.pdf", "application/pdf", new byte[] { 1 })).PostMeta(false);

            var error = (NegotiatedContentResult<ErrorFacturasMetaDTO>)r;
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.StatusCode);
            Assert.AreEqual("SIN_TABLA", error.Content.Codigo);
        }

        [TestMethod]
        public async Task Controlador_DeVerdadYaRegistrada_409ConElPedido()
        {
            A.CallTo(() => repositorio.BuscarRegistrada(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .Returns(new FacturaMetaYaRegistrada { Pedido = 221400, DondeSeEncontro = "Adjunto" });

            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.DIRECCION), ("f.pdf", "application/pdf", new byte[] { 1 })).PostMeta(false);

            var conflicto = (NegotiatedContentResult<ErrorFacturasMetaDTO>)r;
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            Assert.AreEqual(ServicioFacturasMeta.CODIGO_YA_REGISTRADA, conflicto.Content.Codigo);
            Assert.AreEqual(221400, conflicto.Content.Pedido);
        }

        [TestMethod]
        public async Task Controlador_UnaImagen_400()
        {
            IHttpActionResult r = await Controlador(Usuario(Constantes.GruposSeguridad.ADMINISTRACION), ("f.png", "image/png", new byte[] { 1 })).PostMeta();

            StringAssert.Contains(((BadRequestErrorMessageResult)r).Message, "no es un PDF");
        }

        [TestMethod]
        public void ValidarPdfs_LimiteDeTamano()
        {
            var grande = new List<(string, string, byte[])> { ("f.pdf", "application/pdf", new byte[10 * 1024 * 1024 + 1]) };

            StringAssert.Contains(FacturasProveedorController.ValidarPdfs(grande, out _), "pesa demasiado");
        }

        // ------------------------------------------------------------------ adjuntos de los pedidos de compra

        private PedidosCompraAdjuntosController ControladorAdjuntos(IRepositorioAdjuntosPedidosCompra repo, ClaimsPrincipal usuario,
            params (string Nombre, string Tipo, byte[] Contenido)[] ficheros)
        {
            var c = new PedidosCompraAdjuntosController { Repositorio = repo, User = usuario, Configuration = new HttpConfiguration() };
            if (ficheros.Length > 0)
            {
                var multipart = new MultipartFormDataContent();
                foreach ((string nombre, string tipo, byte[] contenido) in ficheros)
                {
                    var parte = new ByteArrayContent(contenido);
                    parte.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                    multipart.Add(parte, "fichero", nombre);
                }
                c.Request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/PedidosCompra/1/221500/Adjuntos") { Content = multipart };
            }
            else
            {
                c.Request = new HttpRequestMessage();
            }
            return c;
        }

        private static IRepositorioAdjuntosPedidosCompra RepoAdjuntos(bool tabla = true)
        {
            IRepositorioAdjuntosPedidosCompra repo = A.Fake<IRepositorioAdjuntosPedidosCompra>();
            A.CallTo(() => repo.ExisteTabla()).Returns(tabla);
            A.CallTo(() => repo.ExistePedido(A<string>._, A<int>._)).Returns(true);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).ReturnsLazily((AdjuntoPedidoCompraNuevo a) =>
                new AdjuntoPedidoCompraDTO { Id = 1, Empresa = a.Empresa, Pedido = a.Pedido, Nombre = a.Nombre, TipoContenido = a.TipoContenido, Tamano = a.Contenido.Length, Origen = a.Origen });
            return repo;
        }

        [TestMethod]
        public void Adjuntos_ElListadoNoLlevaContenido()
        {
            Assert.IsNull(typeof(AdjuntoPedidoCompraDTO).GetProperty("Contenido"));
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new AdjuntoPedidoCompraDTO { Id = 1, Nombre = "f.pdf" });
            Assert.IsFalse(json.Contains("\"Contenido\""));
        }

        [TestMethod]
        public async Task Adjuntos_SubirUnPdf_201ManualYConQuien()
        {
            IRepositorioAdjuntosPedidosCompra repo = RepoAdjuntos();

            IHttpActionResult r = await ControladorAdjuntos(repo, Usuario(), ("factura.pdf", "application/pdf", new byte[] { 1, 2 })).PostAdjuntos("1", 221500);

            Assert.AreEqual(HttpStatusCode.Created, ((NegotiatedContentResult<List<AdjuntoPedidoCompraDTO>>)r).StatusCode);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>.That.Matches(a => a.Pedido == 221500 && a.Origen == OrigenesAdjuntoPedidoCompra.MANUAL
                && a.TipoContenido == "application/pdf"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Adjuntos_TipoNoPermitido_415_YDemasiadoGrande_400()
        {
            IRepositorioAdjuntosPedidosCompra repo = RepoAdjuntos();

            IHttpActionResult tipo = await ControladorAdjuntos(repo, Usuario(), ("hoja.xlsx", "application/vnd.ms-excel", new byte[] { 1 })).PostAdjuntos("1", 221500);
            IHttpActionResult grande = await ControladorAdjuntos(repo, Usuario(), ("f.pdf", "application/pdf", new byte[10 * 1024 * 1024 + 1])).PostAdjuntos("1", 221500);

            Assert.AreEqual(HttpStatusCode.UnsupportedMediaType, ((NegotiatedContentResult<HttpError>)tipo).StatusCode);
            Assert.IsInstanceOfType(grande, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Adjuntos_PedidoQueNoExiste_404()
        {
            IRepositorioAdjuntosPedidosCompra repo = RepoAdjuntos();
            A.CallTo(() => repo.ExistePedido("1", 1)).Returns(false);

            IHttpActionResult r = await ControladorAdjuntos(repo, Usuario(), ("f.pdf", "application/pdf", new byte[] { 1 })).PostAdjuntos("1", 1);

            Assert.IsInstanceOfType(r, typeof(NotFoundResult));
        }

        [TestMethod]
        public void Adjuntos_SinTabla_503()
        {
            IHttpActionResult r = ControladorAdjuntos(RepoAdjuntos(tabla: false), Usuario()).GetAdjuntos("1", 221500);

            Assert.AreEqual("NegotiatedContentResult`1", r.GetType().Name);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (HttpStatusCode)r.GetType().GetProperty("StatusCode").GetValue(r));
        }

        [TestMethod]
        public void Adjuntos_BorrarSoloAdministracionComprasDireccionEInformatica()
        {
            IRepositorioAdjuntosPedidosCompra repo = RepoAdjuntos();
            A.CallTo(() => repo.Borrar("1", 221500, 3, A<string>._)).Returns(new AdjuntoPedidoCompraDTO { Id = 3 });

            IHttpActionResult sinPermiso = ControladorAdjuntos(repo, Usuario(Constantes.GruposSeguridad.VENDEDORES)).DeleteAdjunto("1", 221500, 3);
            IHttpActionResult compras = ControladorAdjuntos(repo, Usuario(Constantes.GruposSeguridad.COMPRAS)).DeleteAdjunto("1", 221500, 3);

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)sinPermiso).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, ((StatusCodeResult)compras).StatusCode);
            A.CallTo(() => repo.Borrar("1", 221500, 3, "NUEVAVISION\\Alfredo")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Huella_Sha256EnHexadecimal()
        {
            Assert.AreEqual("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", HuellaAdjunto.Calcular(new byte[0]));
        }

        // ------------------------------------------------------------------ el pago pendiente (cuadre de banco)

        private static FacturaMetaPendienteDTO Pendiente(int orden, DateTime fecha, decimal importe = -50.27m) =>
            new FacturaMetaPendienteDTO { NumeroOrden = orden, Fecha = fecha, ImportePendiente = importe, Documento = "F" + orden, DocumentoProveedor = "FBADS-588-" + orden };

        [TestMethod]
        public void PagoPendiente_Una_LaMasCercana()
        {
            PagoMetaPendienteDTO r = ReglaPagoMetaPendiente.Decidir("1", "1252", -50.27m, new DateTime(2026, 11, 27), new[]
            {
                Pendiente(10, new DateTime(2026, 11, 26)),
                Pendiente(11, new DateTime(2026, 11, 23)),
                Pendiente(12, new DateTime(2026, 11, 20)) // fuera de ±5 días
            });

            Assert.IsTrue(r.Encontrada);
            Assert.IsFalse(r.Dudoso);
            Assert.AreEqual(10, r.Factura.NumeroOrden);
            Assert.AreEqual(1, r.Factura.Dias);
            Assert.AreEqual(2, r.Candidatas.Count);
        }

        [TestMethod]
        public void PagoPendiente_Ninguna()
        {
            PagoMetaPendienteDTO r = ReglaPagoMetaPendiente.Decidir("1", "1252", 50.27m, new DateTime(2026, 11, 27), new[]
            {
                Pendiente(10, new DateTime(2026, 11, 26), -50.28m)
            });

            Assert.IsFalse(r.Encontrada);
            Assert.IsNull(r.Factura);
            StringAssert.Contains(r.Mensaje, "No hay ninguna factura");
        }

        [TestMethod]
        public void PagoPendiente_VariasIgualDeCercanas_DudosoYTodas()
        {
            PagoMetaPendienteDTO r = ReglaPagoMetaPendiente.Decidir("1", "1252", 50.27m, new DateTime(2026, 11, 27), new[]
            {
                Pendiente(10, new DateTime(2026, 11, 26)),
                Pendiente(11, new DateTime(2026, 11, 28))
            });

            Assert.IsFalse(r.Encontrada);
            Assert.IsTrue(r.Dudoso);
            Assert.IsNull(r.Factura);
            Assert.AreEqual(2, r.Candidatas.Count);
        }

        [TestMethod]
        public async Task PagoPendiente_ElServicioBuscaDelProveedorDeLosParametrosYEnLaVentana()
        {
            ILectorPagoMetaPendiente lectorPago = A.Fake<ILectorPagoMetaPendiente>();
            A.CallTo(() => lectorPago.Leer(A<string>._, A<string>._, A<decimal>._, A<DateTime>._, A<DateTime>._)).Returns(new List<FacturaMetaPendienteDTO>());

            _ = await new ServicioPagoMetaPendiente(lectorPago, () => new ParametrosFacturasMeta()).Buscar("1", -50.27m, new DateTime(2026, 11, 27));

            A.CallTo(() => lectorPago.Leer("1", "1252", -50.27m, new DateTime(2026, 11, 22), new DateTime(2026, 12, 2))).MustHaveHappenedOnceExactly();
        }

        private static string Quitar(string texto, params string[] trozos)
        {
            foreach (string t in trozos)
            {
                Assert.IsTrue(texto.Replace("\r", "").Contains(t), "el texto de ejemplo tiene «" + t + "»");
                texto = texto.Replace("\r", "").Replace(t, string.Empty);
            }
            return texto;
        }
    }
}
