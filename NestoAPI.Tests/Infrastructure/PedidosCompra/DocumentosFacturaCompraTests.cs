using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using NestoAPI.Models;
using NestoAPI.Tests.Infrastructure.Contabilidad;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#934: el PDF unido a la factura de compra y a su asiento. El SQL, en PagoFacturaCompraLocalDbTests.</summary>
    [TestClass]
    public class DocumentosFacturaCompraTests
    {
        private static readonly byte[] PDF = Encoding.ASCII.GetBytes("%PDF-1.4 prueba");

        private IRepositorioDocumentosFacturaCompra repositorio;
        private IAlmacenDocumentosProveedor almacen;
        private AdjuntoPedidoCompraNuevo grabado;
        private bool creada;

        private static FilaDocumentoProveedor Fila(int id, string factura = null, string ambito = "Administracion", string empresa = "1  ") => new FilaDocumentoProveedor
        {
            Id = id, Empresa = empresa, Nombre = $"doc{id}.pdf", TipoContenido = "application/pdf", Ambito = ambito, FacturaCmp = factura, Usuario = "otra"
        };

        private static readonly FacturaCompraDocumento FACTURA = new FacturaCompraDocumento
        {
            Empresa = "1", Factura = "88130", Proveedor = "433", NumeroDocumentoProv = "F-77", Asiento = 77, Pedido = 221500
        };

        [TestInitialize]
        public void Preparar()
        {
            creada = true;
            grabado = null;
            repositorio = A.Fake<IRepositorioDocumentosFacturaCompra>();
            A.CallTo(() => repositorio.Estado()).Returns(EstadoTablaDocumentos.ConBlob);
            A.CallTo(() => repositorio.LeerFactura(A<string>._, A<string>._)).Returns(null);
            A.CallTo(() => repositorio.LeerFactura("1", "88130")).Returns(FACTURA);
            A.CallTo(() => repositorio.CrearOEnlazar(A<AdjuntoPedidoCompraNuevo>._, A<FacturaCompraDocumento>._)).ReturnsLazily((AdjuntoPedidoCompraNuevo a, FacturaCompraDocumento f) =>
            {
                grabado = a;
                FilaDocumentoProveedor fila = Fila(9, a.FacturaCmp, a.Ambito);
                return (fila, creada);
            });
            almacen = A.Fake<IAlmacenDocumentosProveedor>();
            A.CallTo(() => almacen.Configurado).Returns(true);
            A.CallTo(() => almacen.ExisteContenedor()).Returns(true);
            A.CallTo(() => almacen.Contenedor).Returns("documentos-proveedor");
        }

        // ------------------------------------------------------------------ la regla

        [TestMethod]
        public void ElMismo_PrefiereElYaEnlazadoALaFactura_YLuegoElLibre()
        {
            Assert.AreEqual(3, ReglaDocumentoFacturaCompra.ElMismo(new[] { Fila(1, "77000"), Fila(2), Fila(3, "88130 ") }, FACTURA).Id);
            Assert.AreEqual(2, ReglaDocumentoFacturaCompra.ElMismo(new[] { Fila(1, "77000"), Fila(2) }, FACTURA).Id);
        }

        [TestMethod]
        public void ElMismo_EnOtraFacturaUOtraEmpresa_SeGuardaUnoNuevo()
        {
            Assert.IsNull(ReglaDocumentoFacturaCompra.ElMismo(new[] { Fila(1, "77000"), Fila(2, empresa: "3") }, FACTURA));
            Assert.IsNull(ReglaDocumentoFacturaCompra.ElMismo(null, FACTURA));
        }

        // ------------------------------------------------------------------ el controlador

        private PedidosCompraAdjuntosController Controlador(HttpRequestMessage peticion, params string[] grupos)
        {
            ILectorAmbitosDocumentos ambitos = A.Fake<ILectorAmbitosDocumentos>();
            A.CallTo(() => ambitos.Leer()).Returns(new ParametrosAmbitosDocumentos());
            return new PedidosCompraAdjuntosController
            {
                RepositorioFactura = repositorio, Almacen = almacen, Ambitos = ambitos, Ahora = () => new DateTime(2026, 12, 29),
                User = ReglasDiarioContableTests.Usuario(@"NUEVAVISION\Carlos", grupos), Request = peticion, Configuration = new HttpConfiguration()
            };
        }

        private static async Task<(HttpStatusCode Codigo, string Texto)> Leer(IHttpActionResult r)
        {
            HttpResponseMessage m = await r.ExecuteAsync(CancellationToken.None);
            return (m.StatusCode, m.Content == null ? string.Empty : await m.Content.ReadAsStringAsync());
        }

        private async Task<(HttpStatusCode Codigo, string Texto)> Adjuntar(string factura = "88130", string grupo = "Dirección", HttpRequestMessage peticion = null)
            => await Leer(await Controlador(peticion ?? LecturaFacturaPdfTests.Peticion(("factura.pdf", "application/pdf", PDF)), grupo).PostDocumentoFactura("1", factura));

        [TestMethod]
        public async Task Adjuntar_LosDatosSalenDeLaFactura_YSubeAlBlob()
        {
            (HttpStatusCode codigo, _) = await Adjuntar();

            Assert.AreEqual(HttpStatusCode.Created, codigo);
            Assert.AreEqual("433", grabado.Proveedor);
            Assert.AreEqual("F-77", grabado.NumeroDocumentoProv);
            Assert.AreEqual("88130", grabado.FacturaCmp);
            Assert.AreEqual(77, grabado.Asiento);
            Assert.AreEqual(221500, grabado.Pedido);
            Assert.AreEqual(TiposDocumentoProveedor.FACTURA, grabado.Tipo);
            A.CallTo(() => almacen.Subir(grabado.RutaBlob, A<byte[]>._, "application/pdf")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Adjuntar_ElMismoPdfYaEstaba_200()
        {
            creada = false;
            Assert.AreEqual(HttpStatusCode.OK, (await Adjuntar()).Codigo);
        }

        [TestMethod]
        public async Task Adjuntar_SinBlob_503YNoGrabaNada()
        {
            A.CallTo(() => almacen.Configurado).Returns(false);
            (HttpStatusCode codigo, string texto) = await Adjuntar();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, codigo);
            StringAssert.Contains(texto, PreparadorContenidoDocumento.CODIGO_SIN_BLOB);
            Assert.IsNull(grabado);
        }

        [TestMethod]
        public async Task Adjuntar_SinElScript_503()
        {
            A.CallTo(() => repositorio.Estado()).Returns(EstadoTablaDocumentos.Original);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await Adjuntar()).Codigo);
        }

        [TestMethod]
        public async Task Adjuntar_FacturaQueNoExiste_404()
            => Assert.AreEqual(HttpStatusCode.NotFound, (await Adjuntar("99999")).Codigo);

        [TestMethod]
        public async Task Adjuntar_QuienNoVeDocumentos_403()
            => Assert.AreEqual(HttpStatusCode.Forbidden, (await Adjuntar(grupo: "Vendedores")).Codigo);

        [TestMethod]
        public async Task Adjuntar_SinPdf_400()
            => Assert.AreEqual(HttpStatusCode.BadRequest, (await Adjuntar(peticion: LecturaFacturaPdfTests.Peticion())).Codigo);

        [TestMethod]
        public async Task Listar_DeFacturaYDeAsiento_SoloLosQueVe()
        {
            A.CallTo(() => repositorio.ListarPorFactura("1", "88130")).Returns(new List<FilaDocumentoProveedor> { Fila(1), Fila(2, ambito: "Compras") });
            A.CallTo(() => repositorio.ListarPorAsiento("1", 77)).Returns(new List<FilaDocumentoProveedor> { Fila(3) });

            (HttpStatusCode codigo, string compras) = await Leer(Controlador(new HttpRequestMessage(), "Compras").GetDocumentosFactura("1", "88130"));
            (_, string direccion) = await Leer(Controlador(new HttpRequestMessage(), "Dirección").GetDocumentosAsiento("1", 77));
            (HttpStatusCode nadie, _) = await Leer(Controlador(new HttpRequestMessage(), "Almacén").GetDocumentosFactura("1", "88130"));

            Assert.AreEqual(HttpStatusCode.OK, codigo);
            StringAssert.Contains(compras, "doc2.pdf");
            Assert.IsFalse(compras.Contains("doc1.pdf"), "De otro ámbito");
            StringAssert.Contains(direccion, "doc3.pdf");
            Assert.AreEqual(HttpStatusCode.Forbidden, nadie);
        }

        [TestMethod]
        public void De_CerosDelProcedimiento_SonNulos()
        {
            FacturaCompraDocumento f = RepositorioDocumentosFacturaCompraSql.De("1", "433", "F-77", 0, 0, 0);
            Assert.IsNull(f.Factura);
            Assert.IsNull(f.Asiento);
            Assert.IsNull(f.Pedido);
        }

        [TestMethod]
        public void EnlazarTrasFacturar_SiFalla_NoLanza()
            => RepositorioDocumentosFacturaCompraSql.EnlazarTrasFacturar(null, FACTURA);
    }
}
