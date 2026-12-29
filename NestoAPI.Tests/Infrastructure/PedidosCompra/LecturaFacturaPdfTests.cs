using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using NestoAPI.Tests.Infrastructure.Contabilidad;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#935: la propuesta a partir de un PDF suelto (POST api/FacturasProveedor/Leer). Datos INVENTADOS.</summary>
    [TestClass]
    public class LecturaFacturaPdfTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 29, 10, 0, 0);
        private static readonly byte[] PDF = Encoding.ASCII.GetBytes("%PDF-1.4 " + new string('x', 5000));

        private const string FACTURA = "DISTRIBUCIONES EJEMPLO, S.L.\nCIF: B12345674\nFACTURA\nNº factura: F-2026/0457\nFecha de factura: 03/12/2026\n" +
            "Cliente NIF A11111111\nBase imponible 100,00\nIVA 21% 21,00\nTotal factura 121,00 €\n";

        private static PropuestaFacturaPdfDTO Leer(string texto, Action<DatosFacturasCorreo> cambiar = null, string nombre = "documento.pdf",
            EstadoPdfAdjunto estado = EstadoPdfAdjunto.Leido, Action<IRepositorioFacturasCorreoSombra> comprobar = null)
        {
            var datos = new DatosFacturasCorreo
            {
                Proveedores = { new ProveedorFacturaCorreo { Empresa = "1", Proveedor = "900", Nombre = "DISTRIBUCIONES EJEMPLO, S.L.", Nif = "B-12345674" } }
            };
            _ = datos.NifsPropios.Add("A11111111");
            cambiar?.Invoke(datos);
            var lector = A.Fake<ILectorTextoPdf>();
            A.CallTo(() => lector.Leer(A<byte[]>._, A<int>._)).Returns(new ResultadoTextoPdf { Estado = estado, Texto = texto });
            var repositorio = A.Fake<IRepositorioFacturasCorreoSombra>();
            A.CallTo(() => repositorio.LeerDatos(A<PeticionDatosFacturasCorreo>._)).Returns(datos);
            PropuestaFacturaPdfDTO r = new ServicioLeerFacturaPdf(lector, repositorio, () => AHORA).Leer(nombre, PDF);
            comprobar?.Invoke(repositorio);
            return r;
        }

        [TestMethod]
        public void FacturaClara_TodoSeguro_ConElIvaPorTipo_YSinGuardarNada()
        {
            PropuestaFacturaPdfDTO r = Leer(FACTURA, comprobar: repo => A.CallTo(() => repo.Guardar(A<FilaFacturaCorreoSombra>._)).MustNotHaveHappened());

            Assert.AreEqual(PropuestaFacturaPdfDTO.LEIDA, r.Estado);
            Assert.AreEqual("900", r.Proveedor.Valor);
            Assert.AreEqual("F-2026/0457", r.NumeroFactura.Valor);
            Assert.AreEqual(new DateTime(2026, 12, 3), r.Fecha.Valor);
            Assert.AreEqual(121m, r.Total.Valor);
            Assert.IsTrue(new[] { r.Proveedor.Seguridad, r.NumeroFactura.Seguridad, r.Fecha.Seguridad, r.Total.Seguridad }.All(s => s == SeguridadDato.SEGURO));
            Assert.AreEqual(0.21m, r.ImportesPorTipoIva.Single().PorcentajeIva);
            Assert.AreEqual(100m, r.ImportesPorTipoIva.Single().BaseImponible);
            Assert.AreEqual(21m, r.ImportesPorTipoIva.Single().ImporteIva);
            Assert.IsNull(r.FacturaRegistrada);
            Assert.IsNull(r.PedidoCompra);
        }

        [TestMethod]
        public void VariosTiposDeIva_CadaUnoConSuBase()
        {
            PropuestaFacturaPdfDTO r = Leer("CIF: B12345674\nFACTURA\nNº factura: F-2026/0457\nFecha: 03/12/2026\nBase % IVA Cuota\n" +
                "100,00 21,00 21,00\n200,00 10,00 20,00\nTotal factura 341,00\n");

            CollectionAssert.AreEqual(new[] { 0.21m, 0.10m }, r.ImportesPorTipoIva.Select(x => x.PorcentajeIva).ToArray(), r.Mensaje);
            CollectionAssert.AreEqual(new[] { 100m, 200m }, r.ImportesPorTipoIva.Select(x => x.BaseImponible).ToArray());
            Assert.AreEqual(341m, r.Total.Valor);
        }

        [TestMethod]
        public void Abono_ElRepartoTambienEnNegativo()
        {
            PropuestaFacturaPdfDTO r = Leer(FACTURA.Replace("\nFACTURA\n", "\nFactura rectificativa\n"));

            Assert.AreEqual(-121m, r.Total.Valor);
            Assert.AreEqual(-100m, r.ImportesPorTipoIva.Single().BaseImponible);
            Assert.AreEqual(-21m, r.ImportesPorTipoIva.Single().ImporteIva);
        }

        [TestMethod]
        public void LoQueNoEstaClaro_SaleDudosoONoLeido_ConSuMotivo()
        {
            PropuestaFacturaPdfDTO r = Leer("CIF: B99999999\nFACTURA\nNº factura: 12\n03/12/2026\nBase imponible 100,00\nIVA 21% 21,00\nTotal factura 106,00 €\n");

            Assert.AreEqual(SeguridadDato.NO_LEIDO, r.Proveedor.Seguridad);
            Assert.AreEqual(ReglaPropuestaFacturaPdf.SIN_PROVEEDOR, r.Proveedor.Motivo);
            Assert.AreEqual(SeguridadDato.DUDOSO, r.NumeroFactura.Seguridad);
            Assert.AreEqual("12", r.NumeroFactura.Valor);
            Assert.AreEqual(SeguridadDato.DUDOSO, r.Total.Seguridad);
            Assert.AreEqual(0, r.ImportesPorTipoIva.Count);
            StringAssert.Contains(r.Mensaje, "la base más el IVA no da el total");
            Assert.IsFalse(r.Motivos.Any(m => m.Contains("remitente")), "un PDF suelto no tiene remitente");
        }

        [TestMethod]
        public void FechaSinEtiqueta_Dudosa_YNuncaFutura()
        {
            string sinEtiqueta = FACTURA.Replace("Fecha de factura: 03/12/2026\n", string.Empty) + "Madrid, 03 de diciembre de 2026\n";
            PropuestaFacturaPdfDTO r = Leer(sinEtiqueta);
            Assert.AreEqual(new DateTime(2026, 12, 3), r.Fecha.Valor);
            Assert.AreEqual(SeguridadDato.DUDOSO, r.Fecha.Seguridad);

            Assert.IsNull(Leer(FACTURA.Replace("03/12/2026", "03/02/2027")).Fecha.Valor);
        }

        [TestMethod]
        public void YaRegistrada_YPedidoQueCuadra_SeDicen()
        {
            PropuestaFacturaPdfDTO r = Leer(FACTURA, d => d.Registrados.Add(new DocumentoRegistradoCorreo { Empresa = "1", Proveedor = "900", NumeroDocumentoProv = "F-2026/0457", Factura = "FC1" }));
            Assert.AreEqual("FC1", r.FacturaRegistrada);
            StringAssert.Contains(r.Mensaje, "YA ESTÁ REGISTRADA");

            r = Leer(FACTURA, d => d.PedidosPendientes.Add(new PedidoPendienteFacturarCorreo { Empresa = "1", Pedido = 900001, Proveedor = "900", Total = 121m }));
            Assert.AreEqual(900001, r.PedidoCompra);
            Assert.IsTrue(r.PedidoCuadra);

            r = Leer(FACTURA + "Su pedido 900001\n", d => d.PedidosPendientes.Add(new PedidoPendienteFacturarCorreo { Empresa = "1", Pedido = 900001, Proveedor = "900", Total = 50m }));
            Assert.AreEqual(900001, r.PedidoCompra);
            Assert.IsFalse(r.PedidoCuadra);
        }

        [TestMethod]
        public void ElPdfQueYaGuardoElBuzon_SeProponeIgual()
        {
            PropuestaFacturaPdfDTO r = Leer(FACTURA, d => d.HuellasExistentes.Add(ServicioFacturasCorreoSombra.Huella(PDF)));

            Assert.IsTrue(r.YaGuardado);
            Assert.AreEqual(PropuestaFacturaPdfDTO.LEIDA, r.Estado);
            Assert.AreEqual("900", r.Proveedor.Valor);
        }

        [TestMethod]
        public void AlbaranOEscaneada_NoRellenaNada()
        {
            PropuestaFacturaPdfDTO r = Leer("ALBARÁN nº 123\nCIF: B12345674\nTotal 121,00\n");
            Assert.AreEqual(PropuestaFacturaPdfDTO.NO_ES_FACTURA, r.Estado);
            Assert.IsNull(r.Proveedor.Valor);

            r = Leer(null, estado: EstadoPdfAdjunto.SinTexto);
            Assert.AreEqual(PropuestaFacturaPdfDTO.SIN_LEER, r.Estado);
            Assert.AreEqual(SeguridadDato.NO_LEIDO, r.Total.Seguridad);
        }

        // ------------------------------------------------------------------ el controlador

        internal static HttpRequestMessage Peticion(params (string Nombre, string Tipo, byte[] Contenido)[] ficheros)
        {
            var cuerpo = new MultipartFormDataContent();
            foreach ((string nombre, string tipo, byte[] contenido) in ficheros)
            {
                var parte = new ByteArrayContent(contenido);
                parte.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                cuerpo.Add(parte, "fichero", nombre);
            }
            return new HttpRequestMessage(HttpMethod.Post, "http://localhost/x") { Content = cuerpo };
        }

        private static FacturasProveedorController Controlador(HttpRequestMessage peticion, params string[] grupos)
        {
            var lector = A.Fake<ILectorTextoPdf>();
            A.CallTo(() => lector.Leer(A<byte[]>._, A<int>._)).Returns(new ResultadoTextoPdf { Estado = EstadoPdfAdjunto.Leido, Texto = FACTURA });
            var repositorio = A.Fake<IRepositorioFacturasCorreoSombra>();
            A.CallTo(() => repositorio.LeerDatos(A<PeticionDatosFacturasCorreo>._)).Returns(new DatosFacturasCorreo());
            return new FacturasProveedorController
            {
                Request = peticion,
                Configuration = new HttpConfiguration(),
                User = ReglasDiarioContableTests.Usuario(@"NUEVAVISION\Prueba", grupos),
                CrearServicioLeer = () => new ServicioLeerFacturaPdf(lector, repositorio, () => AHORA)
            };
        }

        [TestMethod]
        public async Task Leer_UnPdf_200_YSinPermiso403()
        {
            IHttpActionResult r = await Controlador(Peticion(("f.pdf", "application/pdf", PDF)), "Administración").PostLeer();
            Assert.AreEqual("F-2026/0457", ((OkNegotiatedContentResult<PropuestaFacturaPdfDTO>)r).Content.NumeroFactura.Valor);

            r = await Controlador(Peticion(("f.pdf", "application/pdf", PDF)), "Almacén").PostLeer();
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)r).StatusCode);
        }

        [TestMethod]
        public async Task Leer_NingunoVariosOQueNoSeaPdf_400()
        {
            foreach (HttpRequestMessage peticion in new[]
            {
                new HttpRequestMessage(HttpMethod.Post, "http://localhost/x"),
                Peticion(("a.pdf", "application/pdf", PDF), ("b.pdf", "application/pdf", PDF)),
                Peticion(("a.txt", "text/plain", Encoding.ASCII.GetBytes("hola")))
            })
            {
                Assert.IsInstanceOfType(await Controlador(peticion, "Dirección").PostLeer(), typeof(BadRequestErrorMessageResult));
            }
        }

        // ------------------------------------------------------------------ Nesto#660: quién ve la ventana

        [TestMethod]
        public void PuedeUsar_SoloConSuFilaPropia()
        {
            bool Puede(string usuario, string valor, params string[] grupos) => ((System.Web.Http.Results.OkNegotiatedContentResult<bool>)new FacturasProveedorController
            {
                User = NestoAPI.Tests.Infrastructure.Contabilidad.ReglasDiarioContableTests.Usuario(usuario, grupos),
                LeerParametroPropio = u => u == "Carlos" ? valor : null
            }.GetPuedeUsar()).Content;

            Assert.IsTrue(Puede(@"NUEVAVISION\Carlos", "1"));
            Assert.IsFalse(Puede(@"NUEVAVISION\Carlos", "0", "Dirección"));
            Assert.IsFalse(Puede("Alfredo", "1", "Dirección", "Informática", "Compras"));
        }
    }
}
