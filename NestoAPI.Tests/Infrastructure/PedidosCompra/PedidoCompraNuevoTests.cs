using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>Nesto#661: un pedido de compra nuevo, en blanco, con los datos del proveedor como prdCrearPedidoCmpAuto.</summary>
    [TestClass]
    public class PedidoCompraNuevoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 17);

        private class Lector : ILectorPedidoCompraNuevo
        {
            public ProveedorPedidoNuevo Proveedor = new ProveedorPedidoNuevo
            {
                Proveedor = "1252      ", Contacto = "0  ", Nombre = "PROVEEDOR DE PRUEBA  ", Direccion = "CALLE 1  ", Iva = "G21", PeriodoFacturacion = "NRM", DiasEnServir = 3
            };
            public List<CondicionPagoProveedor> Condiciones = new List<CondicionPagoProveedor>
            {
                new CondicionPagoProveedor { FormaPago = "TRN", PlazosPago = "30D", ImporteMinimo = 0 },
                new CondicionPagoProveedor { FormaPago = "RCB", PlazosPago = "60D", ImporteMinimo = 1000 }
            };
            public DateTime? Vencimiento = new DateTime(2027, 1, 16);
            public List<string> Llamadas = new List<string>();

            public Task<ProveedorPedidoNuevo> LeerProveedor(string empresa, string proveedor, string contacto)
            {
                Llamadas.Add($"proveedor {empresa}/{proveedor}/{contacto ?? "principal"}");
                return Task.FromResult(proveedor == "1252" ? Proveedor : null);
            }

            public Task<List<CondicionPagoProveedor>> LeerCondiciones(string empresa, string proveedor, string contacto)
            {
                Llamadas.Add($"condiciones {empresa}/{proveedor}/{contacto}");
                return Task.FromResult(Condiciones);
            }

            public Task<DateTime?> CalcularPrimerVencimiento(string empresa, string proveedor, string contacto, DateTime fecha, string plazosPago)
            {
                Llamadas.Add($"vencimiento {fecha:dd/MM/yy} {plazosPago}");
                return Task.FromResult(Vencimiento);
            }

            public Task<decimal> LeerDescuentoProntoPago(string empresa, string plazosPago) => Task.FromResult(plazosPago == "30D" ? 0.02M : 0M);

            public Task<List<ParametrosIvaBase>> LeerParametrosIva(string empresa, string ivaProveedor)
                => Task.FromResult(new List<ParametrosIvaBase> { new ParametrosIvaBase { CodigoIvaProducto = "G21", PorcentajeIvaProducto = 0.21M } });

            public Task<string> LeerCorreoRecepcionPedidos(string empresa, string proveedor, string contacto) => Task.FromResult("pedidos@ejemplo.es");
        }

        private static async Task<NestoBusinessException> Lanza(Lector lector, string proveedor = "1252")
        {
            try
            {
                _ = await new ServicioPedidoCompraNuevo(lector).Preparar("1", proveedor, null, HOY);
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            Assert.Fail("Debía lanzar");
            return null;
        }

        [TestMethod]
        public async Task Preparar_ConCondiciones_PedidoEnBlancoComoElAutomatico()
        {
            var lector = new Lector();

            PedidoCompraDTO p = await new ServicioPedidoCompraNuevo(lector).Preparar("1", " 1252 ", null, HOY);

            Assert.AreEqual(0, p.Id);
            Assert.AreEqual("1", p.Empresa);
            Assert.AreEqual("1252", p.Proveedor);
            Assert.AreEqual("0", p.Contacto);
            Assert.AreEqual(HOY, p.Fecha);
            Assert.AreEqual("TRN", p.FormaPago, "La forma de pago de la fila de importe mínimo 0");
            Assert.AreEqual("30D", p.PlazosPago);
            Assert.AreEqual(new DateTime(2027, 1, 16), p.PrimerVencimiento, "El de prdCalcularFechaPrimerVtoProveedor");
            Assert.AreEqual("G21", p.CodigoIvaProveedor);
            Assert.AreEqual("NRM", p.PeriodoFacturacion);
            Assert.AreEqual(3, p.DiasEnServir);
            Assert.AreEqual("PROVEEDOR DE PRUEBA", p.Nombre);
            Assert.AreEqual("CALLE 1", p.Direccion);
            Assert.AreEqual(0.02M, p.DescuentoPP, "El pronto pago de su plazo");
            Assert.AreEqual(1, p.ParametrosIva.Count());
            Assert.AreEqual("pedidos@ejemplo.es", p.CorreoRecepcionPedidos);
            Assert.AreEqual(0, p.Lineas.Count);
            CollectionAssert.Contains(lector.Llamadas, "condiciones 1/1252/0", "Las condiciones del contacto que se ha leído");
            CollectionAssert.Contains(lector.Llamadas, "vencimiento 17/12/26 30D");
        }

        [TestMethod]
        public async Task Preparar_SinFilaDeImporteMinimoCero_409YNoSeInventanPlazos()
        {
            var lector = new Lector();
            lector.Condiciones.RemoveAt(0);

            NestoBusinessException ex = await Lanza(lector);

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaPedidoCompraNuevo.PROVEEDOR_SIN_CONDICIONES_PAGO, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "importe mínimo 0");
            Assert.IsFalse(lector.Llamadas.Any(l => l.StartsWith("vencimiento")), "Sin plazos no se calcula nada");
        }

        [TestMethod]
        public async Task Preparar_SinNingunaCondicion_409ConElMensajeClaro()
        {
            var lector = new Lector();
            lector.Condiciones.Clear();

            NestoBusinessException ex = await Lanza(lector);

            Assert.AreEqual(ReglaPedidoCompraNuevo.PROVEEDOR_SIN_CONDICIONES_PAGO, ex.Context.ErrorCode);
            Assert.AreEqual("El proveedor 1252 no tiene condiciones de pago. Póngale en su ficha la forma y los plazos de pago antes de hacerle un pedido.", ex.Message);
        }

        [TestMethod]
        public async Task Preparar_ProveedorQueNoExiste_404()
        {
            NestoBusinessException ex = await Lanza(new Lector(), "9999");

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual(ReglaPedidoCompraNuevo.PROVEEDOR_NO_EXISTE, ex.Context.ErrorCode);
        }

        [TestMethod]
        public async Task Preparar_SinProveedor_400()
        {
            NestoBusinessException ex = await Lanza(new Lector(), " ");

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
        }

        [TestMethod]
        public async Task Preparar_SinPrimerVencimiento_409()
        {
            var lector = new Lector { Vencimiento = null };

            NestoBusinessException ex = await Lanza(lector);

            Assert.AreEqual(ReglaPedidoCompraNuevo.PRIMER_VENCIMIENTO_NO_CALCULADO, ex.Context.ErrorCode);
        }

        [TestMethod]
        public async Task GetNuevo_DevuelveElPedidoDelServicio()
        {
            var controller = new PedidosCompraNuevoController
            {
                CrearServicio = () => new ServicioPedidoCompraNuevo(new Lector()),
                Hoy = () => HOY
            };

            var resultado = await controller.GetNuevo("1", "1252") as OkNegotiatedContentResult<PedidoCompraDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual("30D", resultado.Content.PlazosPago);
        }

        /// <summary>Nesto#660: el vencimiento de una factura se cuenta desde la fecha de la factura, no desde hoy.</summary>
        [TestMethod]
        public async Task GetNuevo_ConFecha_ElVencimientoSeCuentaDesdeElla_YSinElla_DesdeHoy()
        {
            var lector = new Lector();
            var controller = new PedidosCompraNuevoController { CrearServicio = () => new ServicioPedidoCompraNuevo(lector), Hoy = () => HOY };

            var conFecha = await controller.GetNuevo("1", "1252", null, new DateTime(2026, 11, 3, 10, 0, 0)) as OkNegotiatedContentResult<PedidoCompraDTO>;
            _ = await controller.GetNuevo("1", "1252");

            Assert.AreEqual(new DateTime(2026, 11, 3), conFecha.Content.Fecha);
            CollectionAssert.Contains(lector.Llamadas, "vencimiento 03/11/26 30D");
            CollectionAssert.Contains(lector.Llamadas, $"vencimiento {HOY:dd/MM/yy} 30D");
        }

        [TestMethod]
        public void SqlCondiciones_FiltraPorEmpresaProveedorYContacto()
        {
            StringAssert.Contains(LectorPedidoCompraNuevoSql.SQL_CONDICIONES, "c.Empresa = @p0 AND c.[NºProveedor] = @p1 AND c.Contacto = @p2");
        }
    }
}
