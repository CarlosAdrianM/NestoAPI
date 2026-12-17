using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#931: facturas anteriores de un proveedor y la propuesta para una nueva.</summary>
    [TestClass]
    public class FacturasAnterioresProveedorTests
    {
        private static FacturaAnteriorProveedorDTO Factura(string numero, int anio, string cuenta = "62900000", string departamento = "ADM", string plazos = "CONTADO")
            => new FacturaAnteriorProveedorDTO
            {
                Factura = numero,
                Fecha = new DateTime(anio, 12, 1),
                NumeroDocumentoProv = "A-" + anio,
                FormaPago = "TRN",
                PlazosPago = plazos,
                Lineas = new List<LineaFacturaAnteriorDTO>
                {
                    new LineaFacturaAnteriorDTO { TipoLinea = "2", Producto = cuenta, Texto = "Cuota anual " + anio, CodigoIva = "G21", Delegacion = "ALG", FormaVenta = "VAR", Departamento = departamento, CentroCoste = "CA", BaseImponible = 300M },
                    new LineaFacturaAnteriorDTO { TipoLinea = "0", Texto = "Nota" }
                }
            };

        [TestMethod]
        public void Proponer_DeLaUltima_ConSusCuentasYPlazos()
        {
            PropuestaFacturaProveedorDTO p = ReglaPropuestaFacturaProveedor.Proponer(new[] { Factura("900", 2026), Factura("800", 2025) });

            Assert.AreEqual("900", p.DeLaFactura);
            Assert.AreEqual("A-2026", p.DeLaFacturaProveedor);
            Assert.AreEqual("CONTADO", p.PlazosPago);
            LineaPropuestaFacturaDTO linea = p.Lineas.Single();
            Assert.AreEqual("62900000", linea.Cuenta);
            Assert.AreEqual("Cuota anual 2026", linea.Texto);
            Assert.AreEqual("ADM", linea.Departamento);
            Assert.AreEqual("CA", linea.CentroCoste);
            Assert.IsTrue(p.AnterioresCoinciden, "El texto distinto no cuenta");
            StringAssert.Contains(p.Mensaje, "coinciden");
        }

        [TestMethod]
        public void Proponer_AnteriorConOtraCuentaYOtrosPlazos_LoDice()
        {
            PropuestaFacturaProveedorDTO p = ReglaPropuestaFacturaProveedor.Proponer(new[] { Factura("900", 2026), Factura("800", 2025, cuenta: "62300000", plazos: "30D") });

            Assert.IsFalse(p.AnterioresCoinciden);
            string diferencia = p.Diferencias.Single();
            StringAssert.Contains(diferencia, "800");
            StringAssert.Contains(diferencia, "62300000");
            StringAssert.Contains(diferencia, "30D");
            StringAssert.Contains(p.Mensaje, "OJO");
        }

        [TestMethod]
        public void Proponer_OtroDepartamento_TambienEsDiferencia()
        {
            PropuestaFacturaProveedorDTO p = ReglaPropuestaFacturaProveedor.Proponer(new[] { Factura("900", 2026), Factura("800", 2025, departamento: "COM") });

            Assert.IsFalse(p.AnterioresCoinciden);
            StringAssert.Contains(p.Diferencias.Single(), "departamento");
        }

        [TestMethod]
        public void Proponer_SinFacturas_NadaQueProponer()
        {
            PropuestaFacturaProveedorDTO p = ReglaPropuestaFacturaProveedor.Proponer(new List<FacturaAnteriorProveedorDTO>());

            Assert.IsNull(p.DeLaFactura);
            Assert.AreEqual(0, p.Lineas.Count);
            StringAssert.Contains(p.Mensaje, "no tiene facturas anteriores");
        }

        [TestMethod]
        public void Proponer_UltimaDeMercancia_SoloFormaYPlazos()
        {
            FacturaAnteriorProveedorDTO mercancia = Factura("900", 2026);
            mercancia.Lineas[0].TipoLinea = "1";

            PropuestaFacturaProveedorDTO p = ReglaPropuestaFacturaProveedor.Proponer(new[] { mercancia });

            Assert.AreEqual(0, p.Lineas.Count);
            Assert.AreEqual("TRN", p.FormaPago);
            StringAssert.Contains(p.Mensaje, "mercancía");
        }

        [DataTestMethod]
        [DataRow(null, 5)]
        [DataRow(0, 5)]
        [DataRow(3, 3)]
        [DataRow(99, 20)]
        public void Maximo_PorDefecto5YTope20(int? pedido, int esperado)
        {
            Assert.AreEqual(esperado, ReglaPropuestaFacturaProveedor.Maximo(pedido));
        }

        private class Repo : IRepositorioFacturasAnterioresProveedor
        {
            public int MaximoPedido;
            public Task<List<FacturaAnteriorProveedorDTO>> LeerFacturas(string empresa, string proveedor, int maximo)
            {
                MaximoPedido = maximo;
                return Task.FromResult(new List<FacturaAnteriorProveedorDTO> { Factura("900", 2026) });
            }
            public Task<List<PedidoCompraAnteriorDTO>> LeerPedidosSinFacturar(string empresa, string proveedor, int maximo)
                => Task.FromResult(new List<PedidoCompraAnteriorDTO> { new PedidoCompraAnteriorDTO { Pedido = 221500 } });
        }

        [TestMethod]
        public async Task Controlador_Compras_DevuelveFacturasPedidosYPropuesta()
        {
            var repo = new Repo();
            var controlador = new PedidosCompraFacturaController
            {
                User = new GenericPrincipal(new GenericIdentity("Santiago", "Bearer"), new[] { "Compras" }),
                CrearServicioAnteriores = () => new ServicioFacturasAnterioresProveedor(repo)
            };

            var r = (OkNegotiatedContentResult<FacturasAnterioresProveedorDTO>)await controlador.GetFacturasAnteriores("1", " 1252 ", 50);

            Assert.AreEqual("1252", r.Content.Proveedor);
            Assert.AreEqual(20, repo.MaximoPedido);
            Assert.AreEqual(221500, r.Content.PedidosSinFacturar.Single().Pedido);
            Assert.AreEqual("900", r.Content.Propuesta.DeLaFactura);
        }

        [TestMethod]
        public async Task Controlador_SinPermiso_403()
        {
            var controlador = new PedidosCompraFacturaController
            {
                User = new GenericPrincipal(new GenericIdentity("Ana", "Bearer"), new[] { "Vendedores" }),
                CrearServicioAnteriores = () => throw new InvalidOperationException("no debe llegar")
            };

            var r = (NegotiatedContentResult<string>)await controlador.GetFacturasAnteriores("1", "1252");

            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
        }
    }
}
