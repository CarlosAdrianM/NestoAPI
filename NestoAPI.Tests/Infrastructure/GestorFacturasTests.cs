using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    [TestClass]
    public class GestorFacturasTests
    {
        [TestMethod]
        public void GestorFacturas_CargarFactura_SiLosVencimientosPendientesSumanLoMismoQueLaFacturaSeQuitanLosPagados()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 10,
                Producto = "123345",
                Base_Imponible = 8.26M,
                ImporteIVA = 1.74M,
                ImporteRE = 0,
                Total = 10,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                Importe = 10,
                ImportePendiente = 0
            };
            VencimientoFactura vto2 = new VencimientoFactura
            {
                Importe = -10,
                ImportePendiente = 0
            };
            VencimientoFactura vto3 = new VencimientoFactura
            {
                Importe = 10,
                ImportePendiente = 10
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1,
                vto2,
                vto3
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(1, factura.Vencimientos.Count);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiLosVencimientosPagadosHacenCeroLosQuitamos()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                Importe = 20,
                ImportePendiente = 0
            };
            VencimientoFactura vto2 = new VencimientoFactura
            {
                Importe = -20,
                ImportePendiente = 0
            };
            VencimientoFactura vto3 = new VencimientoFactura
            {
                Importe = 10,
                ImportePendiente = 0
            };
            VencimientoFactura vto4 = new VencimientoFactura
            {
                Importe = 10,
                ImportePendiente = 10
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1,
                vto2,
                vto3,
                vto4
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(2, factura.Vencimientos.Count);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiHayUnVencimientoNegativoQueNoEsElPrimeroLoRestamosDelAnterior()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                Importe = 20,
                ImportePendiente = 0
            };
            VencimientoFactura vto2 = new VencimientoFactura
            {
                Importe = -14,
                ImportePendiente = 0
            };
            VencimientoFactura vto3 = new VencimientoFactura
            {
                Importe = 7,
                ImportePendiente = 7
            };
            VencimientoFactura vto4 = new VencimientoFactura
            {
                Importe = 7,
                ImportePendiente = 7
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1,
                vto2,
                vto3,
                vto4
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(3, factura.Vencimientos.Count);
            Assert.AreEqual(6, factura.Vencimientos.First().Importe);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiLosVencimientosNoCuadranConElTotalDeLaFacturaCogemosLosOriginales()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                Importe = 20,
                ImportePendiente = 0
            };
            VencimientoFactura vto2 = new VencimientoFactura
            {
                Importe = -20,
                ImportePendiente = 0
            };
            VencimientoFactura vto3 = new VencimientoFactura
            {
                Importe = 10,
                ImportePendiente = 0
            };
            VencimientoFactura vto4 = new VencimientoFactura
            {
                Importe = 9, // 9 en vez de 10 para forzar que NO cuadre
                ImportePendiente = 9
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1,
                vto2,
                vto3,
                vto4
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            List<VencimientoFactura> vencimientosOriginales = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosOriginales(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientosOriginales);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(1, factura.Vencimientos.Count);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiLaFormaDePagoEsEfectivoElIbanEsNoProcede()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = 20,
                ImportePendiente = 0
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual("<<< No Procede >>>", factura.Vencimientos.Single().Iban);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiLaFormaDePagoEsTransferenciaElIbanEsElDeLaEmpresa()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "TRN",
                Importe = 20,
                ImportePendiente = 0
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            A.CallTo(() => servicio.CuentaBancoEmpresa(A<string>.Ignored)).Returns("CUENTA EMPRESA");
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual("CUENTA EMPRESA", factura.Vencimientos.Single().Iban);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiTieneCCCElIbanNoSeToca()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                CCC = "1",
                FormaPago = "TRN",
                Importe = 20,
                ImportePendiente = 0,
                Iban = "Iban Cliente"
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            A.CallTo(() => servicio.CuentaBancoEmpresa(A<string>.Ignored)).Returns("CUENTA EMPRESA");
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual("Iban Cliente", factura.Vencimientos.Single().Iban);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiElTotalEsPositivoMostramosTextoFactura()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = 20,
                ImportePendiente = 0
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento);
        }

        [TestMethod]
        public void GestorFacturas_CargarFactura_SiElTotalEsNegativoMostramosTextoFacturaRectificativa()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new System.DateTime(2019, 09, 5),
                Cantidad = -1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = -16.52M,
                ImporteIVA = -3.48M,
                ImporteRE = 0,
                Total = -20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = -20,
                ImportePendiente = 0
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>()
            {
                vto1
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA_RECTIFICATIVA, factura.TipoDocumento);
        }


        [TestMethod]
        public void GestorFacturas_CargarFactura_SiEsPresupuestoMostramosTextoFacturaProforma()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabPedidoVta cab = A.Fake<CabPedidoVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            cab.CCC = "1";
            cab.Forma_Pago = "EFC";
            cab.Fecha = new DateTime(2019, 11, 7);
            cab.Primer_Vencimiento = new DateTime(2019, 11, 7);
            cab.PlazosPago = "UnPlazo";
            PlazoPago plazoPago = new PlazoPago { Número = "UnPlazo", Nº_Plazos = 1 };
            A.CallTo(() => servicio.CargarPlazosPago(A<string>.Ignored, A<string>.Ignored)).Returns(plazoPago);

            LinPedidoVta linea = new LinPedidoVta
            {
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M,
                Estado = Constantes.EstadosLineaVenta.PRESUPUESTO
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabPedido("1", 11111)).Returns(cab);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerPedido("1", 11111);

            Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA_PROFORMA, factura.TipoDocumento);
        }


        [TestMethod]
        public void GestorFacturas_CargarFactura_SiEsNotaEntregaMostramosTextoNotaEntrega()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabPedidoVta cab = A.Fake<CabPedidoVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            cab.CCC = "1";
            cab.Forma_Pago = "EFC";
            cab.Fecha = new DateTime(2019, 11, 7);
            cab.Primer_Vencimiento = new DateTime(2019, 11, 7);
            cab.PlazosPago = "UnPlazo";
            cab.NotaEntrega = true;
            PlazoPago plazoPago = new PlazoPago { Número = "UnPlazo", Nº_Plazos = 1 };
            A.CallTo(() => servicio.CargarPlazosPago(A<string>.Ignored, A<string>.Ignored)).Returns(plazoPago);

            LinPedidoVta linea = new LinPedidoVta
            {
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M,
                Estado = Constantes.EstadosLineaVenta.EN_CURSO
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabPedido("1", 11111)).Returns(cab);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerPedido("1", 11111);

            Assert.AreEqual(Constantes.Facturas.TiposDocumento.NOTA_ENTREGA, factura.TipoDocumento);
            Assert.AreEqual(0, factura.ImporteTotal);
        }

        [TestMethod]
        public void GestorFacturas_LeerPedido_SiNoTieneLineasDaUnErrorQueLoExplica()
        {
            // NestoAPI#538: el pedido 927024 tenía cabecera (con cliente y plazos) y ninguna línea
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabPedidoVta cab = A.Fake<CabPedidoVta>();
            cab.Empresa = "1";
            cab.Número = 927024;
            cab.Nº_Cliente = "38496";
            cab.Contacto = "0";
            cab.Serie = "NV";
            cab.PlazosPago = "CONTADO";
            cab.Fecha = new DateTime(2026, 9, 24);
            cab.Primer_Vencimiento = new DateTime(2026, 9, 24);
            A.CallTo(() => servicio.CargarCabPedido("1", 927024)).Returns(cab);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Exception ex = Assert.ThrowsException<Exception>(() => gestor.LeerPedido("1", 927024));

            StringAssert.Contains(ex.Message, "no tiene ninguna línea");
        }

        [TestMethod]
        public void GestorFactura_CalcularVencimientos_SiNumeroPlazosEsUnoSoloPoneUnPlazo()
        {
            PlazoPago plazoPago = new PlazoPago { Nº_Plazos = 1, DíasPrimerPlazo = 0 };
            DateTime primerVencimiento = new DateTime(2019, 11, 7);

            var vtos = GestorFacturas.CalcularVencimientos(100, plazoPago, "EFC", "1", primerVencimiento);

            Assert.AreEqual(1, vtos.Count);
            Assert.AreEqual(100, vtos[0].Importe);
            Assert.AreEqual(100, vtos[0].ImportePendiente);
            Assert.AreEqual("EFC", vtos[0].FormaPago);
            Assert.AreEqual("1", vtos[0].CCC);
            Assert.AreEqual(primerVencimiento, vtos[0].Vencimiento);
        }

        [TestMethod]
        public void GestorFactura_CalcularVencimientos_SiTieneVariosPlazosDivideElImporteEntreEllos()
        {
            PlazoPago plazoPago = new PlazoPago { Nº_Plazos = 2, DíasPrimerPlazo = 30, DíasEntrePlazos = 30 };
            DateTime primerVencimiento = new DateTime(2019, 11, 7);

            var vtos = GestorFacturas.CalcularVencimientos(100, plazoPago, "EFC", "1", primerVencimiento);

            Assert.AreEqual(2, vtos.Count);
            Assert.AreEqual(50, vtos[0].Importe);
            Assert.AreEqual(50, vtos[0].ImportePendiente);
            Assert.AreEqual("EFC", vtos[0].FormaPago);
            Assert.AreEqual("1", vtos[0].CCC);
            Assert.AreEqual(primerVencimiento, vtos[0].Vencimiento);
            Assert.AreEqual(50, vtos[1].Importe);
            Assert.AreEqual(50, vtos[1].ImportePendiente);
            Assert.AreEqual("EFC", vtos[1].FormaPago);
            Assert.AreEqual("1", vtos[1].CCC);
            Assert.AreEqual(primerVencimiento.AddDays(plazoPago.DíasEntrePlazos), vtos[1].Vencimiento);
        }

        [TestMethod]
        public void GestorFactura_CalcularVencimientos_SiElImporteNoEsExactoAjustaEnElUltimoVencimiento()
        {
            PlazoPago plazoPago = new PlazoPago { Nº_Plazos = 3, MesesPrimerPlazo = 1, MesesEntrePlazos = 1 };
            DateTime primerVencimiento = new DateTime(2019, 11, 7);

            var vtos = GestorFacturas.CalcularVencimientos(100, plazoPago, "EFC", "1", primerVencimiento);

            Assert.AreEqual(3, vtos.Count);
            Assert.AreEqual(33.33M, vtos[0].Importe);
            Assert.AreEqual(33.33M, vtos[1].Importe);
            Assert.AreEqual(33.34M, vtos[2].Importe);
            Assert.AreEqual(primerVencimiento, vtos[0].Vencimiento);
            Assert.AreEqual(primerVencimiento.AddMonths(plazoPago.MesesEntrePlazos), vtos[1].Vencimiento);
            Assert.AreEqual(primerVencimiento.AddMonths(plazoPago.MesesEntrePlazos*2), vtos[2].Vencimiento);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_SiNoHayLineasImporteTotalEsCeroYLanzaExcepcion()
        {
            // Arrange - Este test documenta el bug que ocurría cuando CargarCabFactura
            // no incluía las líneas (LinPedidoVtas) con .Include() y LazyLoadingEnabled = false.
            // El importeTotal quedaba en 0 y no cuadraba con los vencimientos del extracto.
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            // NO añadimos líneas a cab.LinPedidoVtas para simular el bug
            // donde las líneas no se cargaban por falta de Include()

            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            // Los vencimientos sí se cargan correctamente del extracto
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = 744.09M,
                ImportePendiente = 744.09M
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>() { vto1 };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            A.CallTo(() => servicio.CargarVencimientosOriginales(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act & Assert - Sin líneas, importeTotal = 0, no cuadra con vencimientos = 744.09
            var ex = Assert.ThrowsException<Exception>(() => gestor.LeerFactura("1", "NV11111"));
            Assert.IsTrue(ex.Message.Contains("No cuadran los vencimientos"));
            Assert.IsTrue(ex.Message.Contains("Total calculado: 0,00€") || ex.Message.Contains("Total calculado: 0.00"));
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConLineaSinAlbaran_NoLanzaExcepcionYAlbaranEsCero()
        {
            // Regresión: una línea de factura sin albarán (Nº_Albarán/Fecha_Albarán null) hacía que el
            // cast (int)/(DateTime) lanzara InvalidOperationException ("El objeto que acepta valores Null
            // debe tener un valor") y tumbaba el envío del día (EnviarFacturasDia). ELMAH, usuario Manuel,
            // 25/06/2026. El modelo ya contempla Albaran == 0.
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = null,
                Fecha_Albarán = null,
                Cantidad = 1,
                Texto = "PRODUCTO SIN ALBARAN",
                Precio = 614.95M,
                Producto = "12345",
                Base_Imponible = 614.95M,
                ImporteIVA = 129.14M,
                ImporteRE = 0,
                Total = 744.09M,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = 744.09M,
                ImportePendiente = 744.09M
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { vto1 });
            IGestorFacturas gestor = new GestorFacturas(servicio);

            Factura factura = gestor.LeerFactura("1", "NV11111");

            LineaFactura lineaFactura = factura.Lineas.Single();
            Assert.AreEqual(0, lineaFactura.Albaran);
            // Con Albaran == 0 el modelo muestra "Pedido N" en vez de "Albarán...".
            StringAssert.StartsWith(lineaFactura.TextoAlbaran, "Pedido");
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConLineasCalculaImporteTotalCorrectamente()
        {
            // Arrange - Este test verifica que cuando las líneas SÍ se cargan,
            // el importeTotal se calcula correctamente y cuadra con los vencimientos.
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";

            // Añadimos una línea que genera un total de 744.09€
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2025, 12, 3),
                Cantidad = 1,
                Texto = "PRODUCTO TEST",
                Precio = 614.95M,
                Producto = "12345",
                Base_Imponible = 614.95M,
                ImporteIVA = 129.14M, // 21% de 614.95
                ImporteRE = 0,
                Total = 744.09M,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);

            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            VencimientoFactura vto1 = new VencimientoFactura
            {
                FormaPago = "EFC",
                Importe = 744.09M,
                ImportePendiente = 744.09M
            };
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>() { vto1 };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act - No debe lanzar excepción porque importeTotal = 744.09 cuadra con vencimientos
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert
            Assert.AreEqual(744.09M, factura.ImporteTotal);
            Assert.AreEqual(1, factura.Vencimientos.Count);
            Assert.AreEqual(744.09M, factura.Vencimientos.First().Importe);
        }

        [TestMethod]
        [ExpectedException(typeof(Exception))]
        public void GestorFacturas_LeerFacturas_CuandoVencimientosNoCuadranDebeLanzarExcepcion()
        {
            // Arrange
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabPedidoVta cab = A.Fake<CabPedidoVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            cab.Número = 12345;
            cab.CCC = "1";
            cab.Forma_Pago = "EFC";
            cab.Fecha = new DateTime(2019, 11, 7);
            cab.Primer_Vencimiento = new DateTime(2019, 11, 7);
            cab.PlazosPago = "UnPlazo";

            PlazoPago plazoPago = new PlazoPago { Número = "UnPlazo", Nº_Plazos = 1 };
            A.CallTo(() => servicio.CargarPlazosPago(A<string>.Ignored, A<string>.Ignored)).Returns(plazoPago);

            LinPedidoVta linea = new LinPedidoVta
            {
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M,
                Estado = Constantes.EstadosLineaVenta.PRESUPUESTO
            };
            cab.LinPedidoVtas.Add(linea);

            A.CallTo(() => servicio.CargarCabPedido("1", 12345)).Returns(cab);

            // Los efectos suman 15 en lugar de 20, generando un desbalance
            List<EfectoPedidoVenta> efectos = new List<EfectoPedidoVenta>
            {
                new EfectoPedidoVenta
                {
                    Importe = 15M, // Mal: debería ser 20
                    FechaVencimiento = new DateTime(2019, 11, 7),
                    FormaPago = "EFC",
                    CCC = "1"
                }
            };
            A.CallTo(() => servicio.CargarEfectosPedido(A<string>.Ignored, A<int>.Ignored)).Returns(efectos);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act - esto debería lanzar una excepción con el mensaje
            // "No cuadran los vencimientos con el total de la factura"
            List<FacturaLookup> facturas = new List<FacturaLookup>
            {
                new FacturaLookup { Empresa = "1", Factura = "12345" }
            };

            // Assert - ExpectedException debería capturar la excepción
            gestor.LeerFacturas(facturas);
        }

        #region Tests para GenerarMensajeModelo347 (Issue #72)

        [TestMethod]
        public void GenerarMensajeModelo347_EnEnero_DevuelveMensajeConContenido()
        {
            // Arrange
            DateTime fechaEnero = new DateTime(2025, 1, 15);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fechaEnero);

            // Assert
            Assert.IsFalse(string.IsNullOrEmpty(resultado));
            Assert.IsTrue(resultado.Contains("347"));
            Assert.IsTrue(resultado.Contains("certificado"));
        }

        [TestMethod]
        public void GenerarMensajeModelo347_EnFebrero_DevuelveMensajeConContenido()
        {
            // Arrange
            DateTime fechaFebrero = new DateTime(2025, 2, 28);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fechaFebrero);

            // Assert
            Assert.IsFalse(string.IsNullOrEmpty(resultado));
            Assert.IsTrue(resultado.Contains("347"));
        }

        [TestMethod]
        public void GenerarMensajeModelo347_EnMarzo_DevuelveCadenaVacia()
        {
            // Arrange
            DateTime fechaMarzo = new DateTime(2025, 3, 1);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fechaMarzo);

            // Assert
            Assert.AreEqual(string.Empty, resultado);
        }

        [TestMethod]
        public void GenerarMensajeModelo347_EnDiciembre_DevuelveCadenaVacia()
        {
            // Arrange
            DateTime fechaDiciembre = new DateTime(2025, 12, 31);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fechaDiciembre);

            // Assert
            Assert.AreEqual(string.Empty, resultado);
        }

        [TestMethod]
        public void GenerarMensajeModelo347_EnJulio_DevuelveCadenaVacia()
        {
            // Arrange
            DateTime fechaJulio = new DateTime(2025, 7, 15);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fechaJulio);

            // Assert
            Assert.AreEqual(string.Empty, resultado);
        }

        [TestMethod]
        public void GenerarMensajeModelo347_PrimerDiaEnero_DevuelveMensaje()
        {
            // Arrange - Caso límite: 1 de enero
            DateTime fecha = new DateTime(2025, 1, 1);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fecha);

            // Assert
            Assert.IsFalse(string.IsNullOrEmpty(resultado));
        }

        [TestMethod]
        public void GenerarMensajeModelo347_UltimoDiaFebrero_DevuelveMensaje()
        {
            // Arrange - Caso límite: último día de febrero (año no bisiesto)
            DateTime fecha = new DateTime(2025, 2, 28);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fecha);

            // Assert
            Assert.IsFalse(string.IsNullOrEmpty(resultado));
        }

        [TestMethod]
        public void GenerarMensajeModelo347_PrimerDiaMarzo_DevuelveCadenaVacia()
        {
            // Arrange - Caso límite: 1 de marzo (ya no debe mostrar)
            DateTime fecha = new DateTime(2025, 3, 1);

            // Act
            string resultado = GestorFacturas.GenerarMensajeModelo347(fecha);

            // Assert
            Assert.AreEqual(string.Empty, resultado);
        }

        #endregion

        #region Tests para ObtenerUltimosVencimientos (Issue #96)

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConListaVacia_RetornaNull()
        {
            var resultado = GestorFacturas.ObtenerUltimosVencimientos(new List<VencimientoFactura>(), 100);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConImporteTotalCero_RetornaNull()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 50 },
                new VencimientoFactura { Importe = -50 }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 0);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConUnSoloVencimientoPositivo_RetornaEse()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, Vencimiento = new DateTime(2026, 2, 4) }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 100);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual(100, resultado[0].Importe);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConMultiplesPositivosQueSumanTotal_RetornaTodos()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 50, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 50, Vencimiento = new DateTime(2026, 3, 4) }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 100);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(2, resultado.Count);
            Assert.AreEqual(50, resultado[0].Importe);
            Assert.AreEqual(50, resultado[1].Importe);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConUnaRondaDeModificacion_RetornaUltimaRonda()
        {
            // Efecto original + anulación + 3 nuevos efectos
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = -1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 362.65M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 362.65M, Vencimiento = new DateTime(2026, 3, 6) },
                new VencimientoFactura { Importe = 362.64M, Vencimiento = new DateTime(2026, 4, 5) }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 1087.94M);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(3, resultado.Count);
            Assert.AreEqual(362.65M, resultado[0].Importe);
            Assert.AreEqual(362.65M, resultado[1].Importe);
            Assert.AreEqual(362.64M, resultado[2].Importe);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConDosRondasDeModificacion_RetornaUltimaRonda()
        {
            // Efecto original + anulación + 3 efectos + reagrupación + anulación + 4 efectos
            var vencimientos = new List<VencimientoFactura>
            {
                // Ronda 1: efecto original
                new VencimientoFactura { Importe = 1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                // Anulación ronda 1
                new VencimientoFactura { Importe = -1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                // Ronda 2: dividido en 3
                new VencimientoFactura { Importe = 362.65M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 362.65M, Vencimiento = new DateTime(2026, 3, 6) },
                new VencimientoFactura { Importe = 362.64M, Vencimiento = new DateTime(2026, 4, 5) },
                // Reagrupación: anulan los 3
                new VencimientoFactura { Importe = -362.65M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = -362.65M, Vencimiento = new DateTime(2026, 3, 6) },
                new VencimientoFactura { Importe = -362.64M, Vencimiento = new DateTime(2026, 4, 5) },
                // Efecto agrupado
                new VencimientoFactura { Importe = 1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                // Anulación del agrupado
                new VencimientoFactura { Importe = -1087.94M, Vencimiento = new DateTime(2026, 2, 4) },
                // Ronda 3: dividido en 4 (CORRECTO)
                new VencimientoFactura { Importe = 271.98M, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 271.98M, Vencimiento = new DateTime(2026, 3, 6) },
                new VencimientoFactura { Importe = 271.98M, Vencimiento = new DateTime(2026, 4, 5) },
                new VencimientoFactura { Importe = 272.00M, Vencimiento = new DateTime(2026, 5, 5) }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 1087.94M);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(4, resultado.Count);
            Assert.AreEqual(271.98M, resultado[0].Importe);
            Assert.AreEqual(new DateTime(2026, 2, 4), resultado[0].Vencimiento);
            Assert.AreEqual(271.98M, resultado[1].Importe);
            Assert.AreEqual(new DateTime(2026, 3, 6), resultado[1].Vencimiento);
            Assert.AreEqual(271.98M, resultado[2].Importe);
            Assert.AreEqual(new DateTime(2026, 4, 5), resultado[2].Vencimiento);
            Assert.AreEqual(272.00M, resultado[3].Importe);
            Assert.AreEqual(new DateTime(2026, 5, 5), resultado[3].Vencimiento);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_CuandoSumaSuperaTotal_RetornaNull()
        {
            // Los últimos positivos suman más que el total
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 20 },
                new VencimientoFactura { Importe = -14 },
                new VencimientoFactura { Importe = 7 },
                new VencimientoFactura { Importe = 7 }
            };

            // Total es 20, pero los últimos positivos desde el final son 7+7=14, luego 14+20=34 > 20
            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 20);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConTotalNegativo_RetornaUltimosNegativos()
        {
            // Factura rectificativa: total negativo
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = -500, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = 500, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = -250, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura { Importe = -250, Vencimiento = new DateTime(2026, 3, 6) }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, -500);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(2, resultado.Count);
            Assert.AreEqual(-250, resultado[0].Importe);
            Assert.AreEqual(-250, resultado[1].Importe);
        }

        [TestMethod]
        public void ObtenerUltimosVencimientos_ConservaDatosDelVencimiento()
        {
            // Verifica que CCC, FormaPago, ImportePendiente se mantienen
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, Vencimiento = new DateTime(2026, 2, 4), CCC = "OLD", FormaPago = "OLD" },
                new VencimientoFactura { Importe = -100, Vencimiento = new DateTime(2026, 2, 4) },
                new VencimientoFactura
                {
                    Importe = 60, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4),
                    CCC = "10", FormaPago = "RCB", Iban = "ES21 2100 ****"
                },
                new VencimientoFactura
                {
                    Importe = 40, ImportePendiente = 40, Vencimiento = new DateTime(2026, 3, 6),
                    CCC = "10", FormaPago = "RCB", Iban = "ES21 2100 ****"
                }
            };

            var resultado = GestorFacturas.ObtenerUltimosVencimientos(vencimientos, 100);

            Assert.IsNotNull(resultado);
            Assert.AreEqual(2, resultado.Count);
            Assert.AreEqual(0, resultado[0].ImportePendiente);
            Assert.AreEqual("10", resultado[0].CCC);
            Assert.AreEqual("RCB", resultado[0].FormaPago);
            Assert.AreEqual(40, resultado[1].ImportePendiente);
        }

        #endregion

        #region Tests para LeerFactura con múltiples rondas de modificación (Issue #96)

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConMultiplesRondasDeModificacion_MuestraSoloUltimaRonda()
        {
            // Arrange - Reproduce el caso real de la factura NV2601836
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "IM";
            cab.Nº_Cliente = "11437";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 2, 4),
                Cantidad = 1,
                Texto = "PRODUCTO TEST",
                Precio = 899.12M,
                Producto = "12345",
                Base_Imponible = 899.12M,
                ImporteIVA = 188.82M,
                ImporteRE = 0,
                Total = 1087.94M,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV2601836")).Returns(cab);

            // 14 registros CARTERA simulando múltiples rondas de modificación
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                // Asiento 1171298: Efecto original
                new VencimientoFactura { Importe = 1087.94M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                // Asiento 1171582: Anulación + división en 3
                new VencimientoFactura { Importe = -1087.94M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 362.65M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 362.65M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 3, 6), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 362.64M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 4, 5), FormaPago = "RCB", CCC = "10" },
                // Asiento 1171584: Reagrupación (anulan los 3 + 1 nuevo efecto agrupado)
                new VencimientoFactura { Importe = -362.65M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB" },
                new VencimientoFactura { Importe = -362.65M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 3, 6), FormaPago = "RCB" },
                new VencimientoFactura { Importe = -362.64M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 4, 5), FormaPago = "RCB" },
                new VencimientoFactura { Importe = 1087.94M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                // Asiento 1171585: Anulación + división en 4 (CORRECTO)
                new VencimientoFactura { Importe = -1087.94M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 271.98M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 2, 4), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 271.98M, ImportePendiente = 271.98M, Vencimiento = new DateTime(2026, 3, 6), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 271.98M, ImportePendiente = 271.98M, Vencimiento = new DateTime(2026, 4, 5), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 272.00M, ImportePendiente = 259.66M, Vencimiento = new DateTime(2026, 5, 5), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV2601836");

            // Assert - Solo deben aparecer los 4 vencimientos de la última ronda
            Assert.AreEqual(4, factura.Vencimientos.Count);
            Assert.AreEqual(271.98M, factura.Vencimientos[0].Importe);
            Assert.AreEqual(new DateTime(2026, 2, 4), factura.Vencimientos[0].Vencimiento);
            Assert.AreEqual(0M, factura.Vencimientos[0].ImportePendiente);
            Assert.AreEqual(271.98M, factura.Vencimientos[1].Importe);
            Assert.AreEqual(new DateTime(2026, 3, 6), factura.Vencimientos[1].Vencimiento);
            Assert.AreEqual(271.98M, factura.Vencimientos[2].Importe);
            Assert.AreEqual(new DateTime(2026, 4, 5), factura.Vencimientos[2].Vencimiento);
            Assert.AreEqual(272.00M, factura.Vencimientos[3].Importe);
            Assert.AreEqual(259.66M, factura.Vencimientos[3].ImportePendiente);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConUnaRondaDeModificacion_MuestraNuevosVencimientos()
        {
            // Arrange - Un solo cambio de plazos (caso más habitual)
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 15),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 100,
                Producto = "12345",
                Base_Imponible = 82.64M,
                ImporteIVA = 17.36M,
                ImporteRE = 0,
                Total = 100,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            // Efecto original + anulación + 2 nuevos efectos
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 0, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = -100, ImportePendiente = 0, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 50, ImportePendiente = 50, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 50, ImportePendiente = 50, Vencimiento = new DateTime(2026, 2, 15), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert
            Assert.AreEqual(2, factura.Vencimientos.Count);
            Assert.AreEqual(50, factura.Vencimientos[0].Importe);
            Assert.AreEqual(50, factura.Vencimientos[1].Importe);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_SinModificaciones_MuestraVencimientoOriginal()
        {
            // Arrange - Caso más simple: un solo vencimiento sin cambios
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 15),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 100,
                Producto = "12345",
                Base_Imponible = 82.64M,
                ImporteIVA = 17.36M,
                ImporteRE = 0,
                Total = 100,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 100, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert
            Assert.AreEqual(1, factura.Vencimientos.Count);
            Assert.AreEqual(100, factura.Vencimientos.First().Importe);
            Assert.AreEqual(100, factura.Vencimientos.First().ImportePendiente);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_SinModificacionesConTresPlazos_MuestraTresVencimientos()
        {
            // Arrange - Tres plazos originales sin modificación
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 15),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 300,
                Producto = "12345",
                Base_Imponible = 247.93M,
                ImporteIVA = 52.07M,
                ImporteRE = 0,
                Total = 300,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 0, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 100, ImportePendiente = 100, Vencimiento = new DateTime(2026, 2, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 100, ImportePendiente = 100, Vencimiento = new DateTime(2026, 3, 15), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert
            Assert.AreEqual(3, factura.Vencimientos.Count);
            Assert.AreEqual(100, factura.Vencimientos[0].Importe);
            Assert.AreEqual(100, factura.Vencimientos[1].Importe);
            Assert.AreEqual(100, factura.Vencimientos[2].Importe);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConModificacionParcial_ManejaCorrectamente()
        {
            // Arrange - Modificación parcial: [20, -14, 7, 7] (caso del test existente)
            // El while loop existente maneja esto: convierte a [6, 7, 7]
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 15),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 20,
                Producto = "12345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = (byte)0.21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 20, ImportePendiente = 0, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = -14, ImportePendiente = 0, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB" },
                new VencimientoFactura { Importe = 7, ImportePendiente = 7, Vencimiento = new DateTime(2026, 1, 15), FormaPago = "RCB", CCC = "10" },
                new VencimientoFactura { Importe = 7, ImportePendiente = 7, Vencimiento = new DateTime(2026, 2, 15), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert - El while loop maneja esto: [6, 7, 7]
            Assert.AreEqual(3, factura.Vencimientos.Count);
            Assert.AreEqual(6, factura.Vencimientos[0].Importe);
            Assert.AreEqual(7, factura.Vencimientos[1].Importe);
            Assert.AreEqual(7, factura.Vencimientos[2].Importe);
        }

        #endregion

        #region NestoAPI#573: pedir una factura que no existe

        [TestMethod]
        public void GestorFacturas_LeerFactura_LaFacturaNoExiste_AvisaEnVezDeReventar()
        {
            // ELMAH 30/09/26: se pidió el PDF de la factura «FDM» (lo que enseña un pedido de fin
            // de mes sin facturar) y acabó en una referencia nula
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            A.CallTo(() => servicio.CargarCabFactura("1", "FDM")).Returns(null);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            var ex = Assert.ThrowsException<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.LeerFactura("1", "FDM"));

            Assert.AreEqual("No existe la factura FDM.", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.NotFound, ex.StatusCode);
        }

        [TestMethod]
        public void GestorFacturas_LeerFacturas_LaFacturaNoExiste_ElAvisoLlegaSinEnvolver()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            A.CallTo(() => servicio.CargarCabFactura("1", "FDM")).Returns(null);
            IGestorFacturas gestor = new GestorFacturas(servicio);

            var ex = Assert.ThrowsException<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.LeerFacturas(new List<FacturaLookup> { new FacturaLookup { Empresa = "1", Factura = "FDM" } }));

            Assert.AreEqual("No existe la factura FDM.", ex.Message);
        }

        #endregion

        #region Tests para AplicarImpagados (Issue #96)

        [TestMethod]
        public void AplicarImpagados_ConListaNull_NoFalla()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 0 }
            };

            GestorFacturas.AplicarImpagados(vencimientos, null);

            Assert.AreEqual(100, vencimientos[0].Importe);
            Assert.IsFalse(vencimientos[0].EsImpagado);
        }

        [TestMethod]
        public void AplicarImpagados_SinImpagados_NoModificaVencimientos()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 0, Vencimiento = new DateTime(2025, 10, 19) }
            };

            GestorFacturas.AplicarImpagados(vencimientos, new List<ImpagadoPendiente>());

            Assert.AreEqual(100, vencimientos[0].Importe);
            Assert.IsFalse(vencimientos[0].EsImpagado);
        }

        [TestMethod]
        public void AplicarImpagados_ConImpagadoSinGastos_MarcaComoImpagado()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 11, 19) }
            };
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 223.42M, EsGastos = false }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            Assert.IsTrue(vencimientos[0].EsImpagado);
            Assert.AreEqual(223.42M, vencimientos[0].Importe);
            Assert.AreEqual(223.42M, vencimientos[0].ImportePendiente);
            Assert.AreEqual(0, vencimientos[0].GastosImpagado);
            Assert.AreEqual("Impagado", vencimientos[0].TextoPagado);
        }

        [TestMethod]
        public void AplicarImpagados_ConImpagadoYGastos_ActualizaImporteYMarca()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 11, 19) }
            };
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 223.42M, EsGastos = false },
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 3.00M, EsGastos = true }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            Assert.IsTrue(vencimientos[0].EsImpagado);
            Assert.AreEqual(226.42M, vencimientos[0].Importe);
            Assert.AreEqual(226.42M, vencimientos[0].ImportePendiente);
            Assert.AreEqual(3.00M, vencimientos[0].GastosImpagado);
            Assert.IsTrue(vencimientos[0].TextoPagado.Contains("Impagado"));
            Assert.IsTrue(vencimientos[0].TextoPagado.Contains("gastos"));
        }

        [TestMethod]
        public void AplicarImpagados_ConMultiplesVencimientos_SoloMarcaElCorrecto()
        {
            // 4 efectos como el caso real NV2515520
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 223.25M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 9, 19), FormaPago = "TRN" },
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 10, 19), FormaPago = "RCB" },
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 11, 19), FormaPago = "RCB" },
                new VencimientoFactura { Importe = 223.41M, ImportePendiente = 223.41M, Vencimiento = new DateTime(2025, 12, 19), FormaPago = "RCB" }
            };
            // Impagado solo en efecto 3 (19/11)
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 223.42M, EsGastos = false },
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 3.00M, EsGastos = true }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            // Efecto 1: pagado, sin cambios
            Assert.IsFalse(vencimientos[0].EsImpagado);
            Assert.AreEqual(223.25M, vencimientos[0].Importe);
            // Efecto 2: pagado, sin cambios
            Assert.IsFalse(vencimientos[1].EsImpagado);
            Assert.AreEqual(223.42M, vencimientos[1].Importe);
            // Efecto 3: impagado con gastos
            Assert.IsTrue(vencimientos[2].EsImpagado);
            Assert.AreEqual(226.42M, vencimientos[2].Importe);
            Assert.AreEqual(3.00M, vencimientos[2].GastosImpagado);
            // Efecto 4: pendiente, sin cambios
            Assert.IsFalse(vencimientos[3].EsImpagado);
            Assert.AreEqual(223.41M, vencimientos[3].Importe);
        }

        // NestoAPI#572 (Magan, 30/09/26): factura NV2615330, cliente 32667. El recibo del 18/09 se
        // devolvió y el impagado se apuntó con vencimiento 22/09 (el del cargo de la remesa); además
        // está compensado en parte con un abono (quedan 16,00 € de 30,19 €). La factura decía «Pagado».

        [TestMethod]
        public void AplicarImpagados_ElImpagadoTieneOtraFechaQueElEfecto_SeCasaPorElNumeroDeEfecto()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Efecto = "1  ", Importe = 30.19M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 9, 18), FormaPago = "RCB" }
            };
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { Efecto = "1", FechaVto = new DateTime(2026, 9, 22), ImportePendiente = 16.00M, EsGastos = false }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            Assert.IsTrue(vencimientos[0].EsImpagado);
            Assert.AreEqual(30.19M, vencimientos[0].Importe, "El importe del vencimiento no cambia");
            Assert.AreEqual(16.00M, vencimientos[0].ImportePendiente);
            Assert.AreEqual(string.Format("Impagado, pendientes {0:C2}", 16.00M), vencimientos[0].TextoPagado);
        }

        [TestMethod]
        public void AplicarImpagados_VariosEfectosYFechasQueNoCoinciden_CadaImpagadoVaASuEfecto()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Efecto = "1", Importe = 100M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 9, 18) },
                new VencimientoFactura { Efecto = "2", Importe = 100M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 10, 18) }
            };
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { Efecto = "2", FechaVto = new DateTime(2026, 10, 22), ImportePendiente = 100M, EsGastos = false },
                new ImpagadoPendiente { Efecto = "2", FechaVto = new DateTime(2026, 10, 22), ImportePendiente = 3M, EsGastos = true }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            Assert.IsFalse(vencimientos[0].EsImpagado);
            Assert.IsTrue(vencimientos[1].EsImpagado);
            Assert.AreEqual(103M, vencimientos[1].Importe, "Impagado entero: como siempre, con los gastos");
            Assert.AreEqual(3M, vencimientos[1].GastosImpagado);
        }

        [TestMethod]
        public void AplicarImpagados_SinEfectoNiFechaQueCoincida_PeroUnSoloVencimiento_EsSuyo()
        {
            var vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 50M, ImportePendiente = 0, Vencimiento = new DateTime(2026, 9, 18) }
            };
            var impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { FechaVto = new DateTime(2026, 9, 25), ImportePendiente = 50M, EsGastos = false }
            };

            GestorFacturas.AplicarImpagados(vencimientos, impagados);

            Assert.IsTrue(vencimientos[0].EsImpagado);
            Assert.AreEqual("Impagado", vencimientos[0].TextoPagado);
        }

        #endregion

        #region Tests de TextoPagado con impagados

        [TestMethod]
        public void TextoPagado_CuandoEsImpagadoSinGastos_MuestraImpagado()
        {
            var vencimiento = new VencimientoFactura
            {
                Importe = 223.42M,
                ImportePendiente = 223.42M,
                EsImpagado = true,
                GastosImpagado = 0
            };

            Assert.AreEqual("Impagado", vencimiento.TextoPagado);
        }

        [TestMethod]
        public void TextoPagado_CuandoEsImpagadoConGastos_MuestraDesglose()
        {
            var vencimiento = new VencimientoFactura
            {
                Importe = 226.42M,
                ImportePendiente = 226.42M,
                EsImpagado = true,
                GastosImpagado = 3.00M
            };

            string texto = vencimiento.TextoPagado;
            Assert.IsTrue(texto.StartsWith("Impagado ("));
            Assert.IsTrue(texto.Contains("gastos"));
        }

        [TestMethod]
        public void TextoPagado_CuandoNoEsImpagado_FuncionaComoAntes()
        {
            var pagado = new VencimientoFactura { Importe = 100, ImportePendiente = 0 };
            var pendiente = new VencimientoFactura { Importe = 100, ImportePendiente = 100 };
            var parcial = new VencimientoFactura { Importe = 100, ImportePendiente = 40 };
            var oculto = new VencimientoFactura { Importe = 100, ImportePendiente = 100, OcultarEstadoPago = true };

            Assert.AreEqual("Pagado", pagado.TextoPagado);
            Assert.AreEqual("Pendiente de pago", pendiente.TextoPagado);
            Assert.IsTrue(parcial.TextoPagado.Contains("40"));
            Assert.AreEqual(string.Empty, oculto.TextoPagado);
        }

        #endregion

        #region Tests de integración LeerFactura con impagados (Issue #96)

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConImpagadoPendiente_MuestraEfectosOriginalesConImpagado()
        {
            // Arrange - Reproduce el caso real NV2515520
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "IM";
            cab.Nº_Cliente = "25104";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2025, 9, 30),
                Cantidad = 1,
                Texto = "PRODUCTO TEST",
                Precio = 738.43M,
                Producto = "12345",
                Base_Imponible = 738.43M,
                ImporteIVA = 155.07M,
                ImporteRE = 0,
                Total = 893.50M,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV2515520")).Returns(cab);

            // Efectos originales (del asiento de la factura)
            List<VencimientoFactura> vencimientosOriginales = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 223.25M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 9, 19), FormaPago = "TRN", CCC = null },
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 10, 19), FormaPago = "RCB", CCC = "1" },
                new VencimientoFactura { Importe = 223.42M, ImportePendiente = 0, Vencimiento = new DateTime(2025, 11, 19), FormaPago = "RCB", CCC = "2" },
                new VencimientoFactura { Importe = 223.41M, ImportePendiente = 223.41M, Vencimiento = new DateTime(2025, 12, 19), FormaPago = "RCB", CCC = "2" }
            };
            A.CallTo(() => servicio.CargarVencimientosOriginales("1", A<string>.Ignored, "NV2515520")).Returns(vencimientosOriginales);

            // Impagados pendientes: efecto 3 devuelto con gastos
            List<ImpagadoPendiente> impagados = new List<ImpagadoPendiente>
            {
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 223.42M, EsGastos = false },
                new ImpagadoPendiente { FechaVto = new DateTime(2025, 11, 19), ImportePendiente = 3.00M, EsGastos = true }
            };
            A.CallTo(() => servicio.CargarImpagadosPendientes("1", A<string>.Ignored, "NV2515520")).Returns(impagados);

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV2515520");

            // Assert - 4 vencimientos: pagado, pagado, impagado, pendiente
            Assert.AreEqual(4, factura.Vencimientos.Count);

            // Efecto 1: TRN, pagado
            Assert.AreEqual(223.25M, factura.Vencimientos[0].Importe);
            Assert.AreEqual("Pagado", factura.Vencimientos[0].TextoPagado);
            Assert.IsFalse(factura.Vencimientos[0].EsImpagado);

            // Efecto 2: RCB, pagado
            Assert.AreEqual(223.42M, factura.Vencimientos[1].Importe);
            Assert.AreEqual("Pagado", factura.Vencimientos[1].TextoPagado);

            // Efecto 3: RCB, impagado con gastos
            Assert.IsTrue(factura.Vencimientos[2].EsImpagado);
            Assert.AreEqual(226.42M, factura.Vencimientos[2].Importe);
            Assert.AreEqual(3.00M, factura.Vencimientos[2].GastosImpagado);
            Assert.IsTrue(factura.Vencimientos[2].TextoPagado.Contains("Impagado"));
            Assert.IsTrue(factura.Vencimientos[2].TextoPagado.Contains("gastos"));

            // Efecto 4: RCB, pendiente
            Assert.AreEqual(223.41M, factura.Vencimientos[3].Importe);
            Assert.AreEqual(223.41M, factura.Vencimientos[3].ImportePendiente);
            Assert.IsFalse(factura.Vencimientos[3].EsImpagado);
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_SinImpagados_FuncionaIgualQueAntes()
        {
            // Arrange - Caso sin impagados, un solo vencimiento
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2025, 1, 15),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 100,
                Producto = "12345",
                Base_Imponible = 82.64M,
                ImporteIVA = 17.36M,
                ImporteRE = 0,
                Total = 100,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);

            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>
            {
                new VencimientoFactura { Importe = 100, ImportePendiente = 100, Vencimiento = new DateTime(2025, 1, 15), FormaPago = "RCB", CCC = "10" }
            };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(vencimientos);
            // CargarImpagadosPendientes no configurado → devuelve null (FakeItEasy default)

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV11111");

            // Assert - Funciona como antes
            Assert.AreEqual(1, factura.Vencimientos.Count);
            Assert.AreEqual(100, factura.Vencimientos.First().Importe);
            Assert.AreEqual("Pendiente de pago", factura.Vencimientos.First().TextoPagado);
            Assert.IsFalse(factura.Vencimientos.First().EsImpagado);
        }

        #endregion

        #region Tests para Datos Fiscales Persistidos (Verifactu - Issue #88)

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConDatosFiscalesPersistidos_UsaDatosDeCabFactura()
        {
            // Arrange
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            // Datos fiscales persistidos en CabFacturaVta
            cab.NombreFiscal = "EMPRESA PERSISTIDA S.L.";
            cab.CifNif = "B12345678";
            cab.DireccionFiscal = "Calle Persistida 123";
            cab.CodPostalFiscal = "28001";
            cab.PoblacionFiscal = "Madrid";
            cab.ProvinciaFiscal = "Madrid";

            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 29),
                Cantidad = 1,
                Texto = "PRODUCTO TEST",
                Precio = 100,
                Producto = "12345",
                Base_Imponible = 100M,
                ImporteIVA = 21M,
                ImporteRE = 0,
                Total = 121,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV26/001234")).Returns(cab);

            // Cliente con datos DIFERENTES a los persistidos
            Cliente clientePrincipal = new Cliente
            {
                Nombre = "EMPRESA ACTUAL S.L.",  // Diferente
                CIF_NIF = "B99999999",           // Diferente
                Dirección = "Calle Actual 456",  // Diferente
                CodPostal = "28002",
                Población = "Barcelona",
                Provincia = "Barcelona",
                ClientePrincipal = true
            };
            A.CallTo(() => servicio.CargarCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);
            A.CallTo(() => servicio.CargarClientePrincipal(A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);

            VencimientoFactura vto = new VencimientoFactura { Importe = 121, ImportePendiente = 121 };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { vto });

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV26/001234");

            // Assert - Debe usar datos de CabFacturaVta, NO de Cliente
            var direccionFiscal = factura.Direcciones.FirstOrDefault(d => d.Tipo == "Fiscal");
            Assert.IsNotNull(direccionFiscal);
            Assert.AreEqual("EMPRESA PERSISTIDA S.L.", direccionFiscal.Nombre, "Debe usar NombreFiscal de CabFacturaVta");
            Assert.AreEqual("Calle Persistida 123", direccionFiscal.Direccion, "Debe usar DireccionFiscal de CabFacturaVta");
            Assert.AreEqual("28001", direccionFiscal.CodigoPostal, "Debe usar CodPostalFiscal de CabFacturaVta");
            Assert.AreEqual("Madrid", direccionFiscal.Poblacion, "Debe usar PoblacionFiscal de CabFacturaVta");
            Assert.AreEqual("B12345678", factura.Nif, "Debe usar CifNif de CabFacturaVta");
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_SinDatosFiscalesPersistidos_UsaDatosDeCliente()
        {
            // Arrange - Factura antigua sin datos fiscales persistidos
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            // Sin datos fiscales (NombreFiscal = null)
            cab.NombreFiscal = null;
            cab.CifNif = null;
            cab.DireccionFiscal = null;

            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2025, 6, 15),
                Cantidad = 1,
                Texto = "PRODUCTO ANTIGUO",
                Precio = 50,
                Producto = "54321",
                Base_Imponible = 50M,
                ImporteIVA = 10.50M,
                ImporteRE = 0,
                Total = 60.50M,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV25/000001")).Returns(cab);

            // Cliente actual
            Cliente clientePrincipal = new Cliente
            {
                Nombre = "CLIENTE ACTUAL S.L.",
                CIF_NIF = "B11111111",
                Dirección = "Calle Cliente 789",
                CodPostal = "28003",
                Población = "Valencia",
                Provincia = "Valencia",
                ClientePrincipal = true
            };
            A.CallTo(() => servicio.CargarCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);
            A.CallTo(() => servicio.CargarClientePrincipal(A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);

            VencimientoFactura vto = new VencimientoFactura { Importe = 60.50M, ImportePendiente = 60.50M };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { vto });

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV25/000001");

            // Assert - Debe usar datos de Cliente (fallback)
            var direccionFiscal = factura.Direcciones.FirstOrDefault(d => d.Tipo == "Fiscal");
            Assert.IsNotNull(direccionFiscal);
            Assert.AreEqual("CLIENTE ACTUAL S.L.", direccionFiscal.Nombre, "Debe usar nombre de Cliente");
            Assert.AreEqual("Calle Cliente 789", direccionFiscal.Direccion, "Debe usar direccion de Cliente");
            Assert.AreEqual("B11111111", factura.Nif, "Debe usar CIF_NIF de Cliente");
        }

        [TestMethod]
        public void GestorFacturas_LeerFactura_ConNombreFiscalVacio_UsaDatosDeCliente()
        {
            // Arrange - NombreFiscal es cadena vacia (equivalente a null)
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Serie = "NV";
            cab.NombreFiscal = "   "; // Solo espacios

            LinPedidoVta linea = new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 1, 29),
                Cantidad = 1,
                Texto = "PRODUCTO",
                Precio = 100,
                Producto = "11111",
                Base_Imponible = 100M,
                ImporteIVA = 21M,
                ImporteRE = 0,
                Total = 121,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            };
            cab.LinPedidoVtas.Add(linea);
            A.CallTo(() => servicio.CargarCabFactura("1", "NV26/000002")).Returns(cab);

            Cliente clientePrincipal = new Cliente
            {
                Nombre = "CLIENTE FALLBACK",
                CIF_NIF = "B22222222",
                Dirección = "Calle Fallback",
                CodPostal = "28004",
                Población = "Sevilla",
                Provincia = "Sevilla",
                ClientePrincipal = true
            };
            A.CallTo(() => servicio.CargarCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);
            A.CallTo(() => servicio.CargarClientePrincipal(A<string>.Ignored, A<string>.Ignored)).Returns(clientePrincipal);

            VencimientoFactura vto = new VencimientoFactura { Importe = 121M, ImportePendiente = 121M };
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { vto });

            IGestorFacturas gestor = new GestorFacturas(servicio);

            // Act
            Factura factura = gestor.LeerFactura("1", "NV26/000002");

            // Assert - Debe usar fallback a Cliente
            var direccionFiscal = factura.Direcciones.FirstOrDefault(d => d.Tipo == "Fiscal");
            Assert.AreEqual("CLIENTE FALLBACK", direccionFiscal.Nombre);
        }

        #endregion

        #region DebeMostrarDireccionesEntrega (NestoAPI#196)

        [TestMethod]
        public void DebeMostrarDireccionesEntrega_MonoContactoIgualQueCabecera_DevuelveFalse()
        {
            // CA-1/CA-3: factura estándar (todo a la dirección de la cabecera) → no cambia el PDF.
            Assert.IsFalse(GestorFacturas.DebeMostrarDireccionesEntrega(new[] { "0", "0" }, "0"));
        }

        [TestMethod]
        public void DebeMostrarDireccionesEntrega_MonoContactoDistintoDeCabecera_DevuelveTrue()
        {
            // CA-2: un solo contacto pero entregado en otra dirección distinta de la cabecera.
            Assert.IsTrue(GestorFacturas.DebeMostrarDireccionesEntrega(new[] { "5", "5" }, "0"));
        }

        [TestMethod]
        public void DebeMostrarDireccionesEntrega_VariosContactos_DevuelveTrue()
        {
            // CA-4: multi-dirección.
            Assert.IsTrue(GestorFacturas.DebeMostrarDireccionesEntrega(new[] { "0", "5", "7" }, "0"));
        }

        [TestMethod]
        public void DebeMostrarDireccionesEntrega_SinContactos_DevuelveFalse()
        {
            // CA-6: sin líneas de producto con contacto (vacíos/null) → no se fuerza nada.
            Assert.IsFalse(GestorFacturas.DebeMostrarDireccionesEntrega(new[] { "", "  ", null }, "0"));
            Assert.IsFalse(GestorFacturas.DebeMostrarDireccionesEntrega(null, "0"));
        }

        [TestMethod]
        public void DebeMostrarDireccionesEntrega_IgnoraPaddingYMayusculas()
        {
            // Los contactos legacy vienen con padding; "0 " == "0" y no debe contar como multi.
            Assert.IsFalse(GestorFacturas.DebeMostrarDireccionesEntrega(new[] { "0 ", " 0" }, " 0 "));
        }

        #endregion

        #region Envío diario de facturas resiliente (NestoAPI#261)

        /// <summary>
        /// Doble de test que sustituye el stack real de PDF (QuestPDF/RDLC → SkiaSharp nativo,
        /// que no corre en headless) y permite forzar el fallo de facturas concretas.
        /// </summary>
        private class GestorFacturasPdfControlado : GestorFacturas
        {
            private readonly HashSet<string> facturasQueFallan;

            public GestorFacturasPdfControlado(IServicioFacturas servicio, params string[] facturasQueFallan)
                : base(servicio)
            {
                this.facturasQueFallan = new HashSet<string>(facturasQueFallan);
            }

            public override ByteArrayContent FacturaEnPDF(string empresa, string numeroFactura)
            {
                if (facturasQueFallan.Contains(numeroFactura))
                {
                    throw new InvalidOperationException($"Fallo simulado generando el PDF de {numeroFactura}");
                }
                return new ByteArrayContent(new byte[] { 1, 2, 3 });
            }
        }

        [TestMethod]
        public async Task ConstruirCorreosFacturasDia_UnaFacturaFalla_LasDemasSeAdjuntanYLaMalaSeOmite()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            var gestor = new GestorFacturasPdfControlado(servicio, "NV22222");
            var facturas = new List<FacturaCorreo>
            {
                new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "cliente@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV22222", Correo = "cliente@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV33333", Correo = "cliente@correo.es" }
            };

            List<MailMessage> correos = await gestor.ConstruirCorreosFacturasDia(facturas);

            Assert.AreEqual(1, correos.Count);
            Assert.AreEqual(2, correos[0].Attachments.Count, "La factura mala se omite pero las demás se adjuntan");
            StringAssert.Contains(correos[0].Subject, "NV11111");
            StringAssert.Contains(correos[0].Subject, "NV33333");
            Assert.IsFalse(correos[0].Subject.Contains("NV22222"), "La factura que falló no debe figurar en el asunto");
        }

        // 28/12/26: el 23/12 no salió ninguna factura porque la ficha del 14040 tenía dos correos separados por un
        // salto de línea: el constructor lanzaba y el asunto de reserva, con el salto dentro, volvía a lanzar.
        [TestMethod]
        public async Task ConstruirCorreosFacturasDia_CorreoConSaltoDeLinea_SeMandaAlClienteYNoTumbaALosDemas()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            var gestor = new GestorFacturasPdfControlado(servicio);
            var facturas = new List<FacturaCorreo>
            {
                new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "antes@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV22222", Correo = "repetido@correo.es\r\nrepetido@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV33333", Correo = "despues@correo.es" }
            };

            List<MailMessage> correos = await gestor.ConstruirCorreosFacturasDia(facturas);

            Assert.AreEqual(3, correos.Count);
            Assert.AreEqual("repetido@correo.es", correos[1].To.Single().Address);
            Assert.AreEqual("Facturación nº NV22222", correos[1].Subject);
        }

        [TestMethod]
        public async Task ConstruirCorreosFacturasDia_CorreoQueNoVale_VaAAdministracionSinSaltosEnElAsuntoYSoloConSuFactura()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            var gestor = new GestorFacturasPdfControlado(servicio);
            var facturas = new List<FacturaCorreo>
            {
                new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "antes@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV22222", Correo = "esto no es\r\nun correo" },
                new FacturaCorreo { Empresa = "1", Factura = "NV33333", Correo = "despues@correo.es" }
            };

            List<MailMessage> correos = await gestor.ConstruirCorreosFacturasDia(facturas);

            Assert.AreEqual(3, correos.Count);
            MailMessage malo = correos[1];
            Assert.AreEqual(Constantes.Correos.CORREO_ADMON, malo.To.Single().Address, "No hereda el destinatario del cliente anterior");
            Assert.AreEqual(1, malo.Attachments.Count);
            StringAssert.StartsWith(malo.Subject, "[ERROR: esto no es, un correo]");
            Assert.AreEqual("antes@correo.es", correos[0].To.Single().Address);
            Assert.AreEqual(1, correos[0].Attachments.Count);
        }

        [TestMethod]
        public void CorreosSinSaltos_SinSaltos_NoTocaNada()
        {
            Assert.AreEqual("a@b.es, c@d.es", GestorFacturas.CorreosSinSaltos("a@b.es, c@d.es"));
            Assert.IsNull(GestorFacturas.CorreosSinSaltos(null));
        }

        [TestMethod]
        public async Task ConstruirCorreosFacturasDia_UnicaFacturaDelClienteFalla_NoSeMandaCorreoVacio()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            var gestor = new GestorFacturasPdfControlado(servicio, "NV11111");
            var facturas = new List<FacturaCorreo>
            {
                new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "malasuerte@correo.es" },
                new FacturaCorreo { Empresa = "1", Factura = "NV22222", Correo = "otrocliente@correo.es" }
            };

            List<MailMessage> correos = await gestor.ConstruirCorreosFacturasDia(facturas);

            Assert.AreEqual(1, correos.Count, "El cliente cuya única factura falló no debe recibir un correo vacío");
            Assert.AreEqual("otrocliente@correo.es", correos[0].To.Single().Address);
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_ElEnvioVaPorLaCosturaSMTPDelServicio()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            _ = A.CallTo(() => servicio.LeerFacturasDia(new DateTime(2026, 7, 16)))
                .Returns(new List<FacturaCorreo> { new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "cliente@correo.es" } });
            _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).Returns(true);
            var gestor = new GestorFacturasPdfControlado(servicio);

            _ = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 7, 16));

            A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_SiFallaElEnvioReintentaYRedirigeAAdministracion()
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            _ = A.CallTo(() => servicio.LeerFacturasDia(new DateTime(2026, 7, 16)))
                .Returns(new List<FacturaCorreo> { new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "cliente@correo.es" } });
            var envios = new List<(string Destinatarios, string Asunto)>();
            _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                .Invokes((MailMessage m) => envios.Add((string.Join(",", m.To.Select(t => t.Address)), m.Subject)))
                .Returns(false);
            var gestor = new GestorFacturasPdfControlado(servicio);

            _ = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 7, 16));

            Assert.AreEqual(3, envios.Count, "Reintento a los 2s y último intento redirigido");
            Assert.AreEqual("cliente@correo.es", envios[0].Destinatarios);
            Assert.AreEqual("cliente@correo.es", envios[1].Destinatarios);
            Assert.AreEqual(Constantes.Correos.CORREO_ADMON, envios[2].Destinatarios, "El último intento va a administración para que la factura no se pierda");
            StringAssert.StartsWith(envios[2].Asunto, "[ERROR]");
        }

        #endregion

        #region NestoAPI#522: justificante provisional (factura sin registrar en Verifactu)

        private static readonly DateTime FECHA_PRODUCCION_VERIFACTU = new DateTime(2026, 12, 1);

        private static IGestorFacturas GestorConFactura(CabFacturaVta cab)
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            cab.Vendedor = "VD";
            cab.Nº_Cliente = "1111";
            cab.Número = "NV11111";
            cab.LinPedidoVtas.Add(new LinPedidoVta
            {
                Nº_Albarán = 1,
                Fecha_Albarán = new DateTime(2026, 12, 2),
                Cantidad = 1,
                Texto = "PRODUCTO ROJO",
                Precio = 20,
                Producto = "123345",
                Base_Imponible = 16.52M,
                ImporteIVA = 3.48M,
                ImporteRE = 0,
                Total = 20,
                PorcentajeIVA = 21,
                PorcentajeRE = 0M
            });
            A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { new VencimientoFactura { FormaPago = "EFC", Importe = 20, ImportePendiente = 0 } });
            return new GestorFacturas(servicio);
        }

        private static CabFacturaVta CabSinRegistrar(string serie = "NV", DateTime? fecha = null)
        {
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Serie = serie;
            cab.Fecha = fecha ?? new DateTime(2026, 12, 2);
            cab.VerifactuUUID = null;
            return cab;
        }

        [TestMethod]
        public void LeerFactura_SinRegistroEnVerifactuConElInterruptorEncendido_SaleComoDocumentoProvisional()
        {
            // Verifacti (23/09/26): la AEAT no permite emitir la factura sin haber generado el XML;
            // hasta que se registre solo puede entregarse un justificante provisional que diga
            // claramente que NO es una factura y cómo obtenerla después.
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = FECHA_PRODUCCION_VERIFACTU;
                IGestorFacturas gestor = GestorConFactura(CabSinRegistrar());

                Factura factura = gestor.LeerFactura("1", "NV11111");

                Assert.AreEqual(Constantes.Facturas.TiposDocumento.DOCUMENTO_PROVISIONAL, factura.TipoDocumento);
                Assert.IsTrue(factura.EsDocumentoProvisional);
                Assert.IsNull(factura.VerifactuQrBase64, "Sin registro no hay QR que imprimir");
                StringAssert.Contains(factura.NotasAlPie.First().Nota, "NO ES UNA FACTURA");
                StringAssert.Contains(factura.NotasAlPie.First().Nota, "NV11111");
                StringAssert.Contains(factura.NotasAlPie.First().Nota, "administracion@nuevavision.es", "Cómo obtenerla después");
                Assert.IsTrue(factura.NotasAlPie.Count > new NestoAPI.Models.Facturas.SeriesFactura.SerieNV().Notas.Count, "Las notas de la serie se conservan detrás del aviso");
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
            }
        }

        [TestMethod]
        public void LeerFactura_SinRegistroEnVerifactuConElInterruptorApagado_SigueSiendoFactura()
        {
            // Fase en sombra (hoy): NADA cambia en lo que se imprime
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = null;
                IGestorFacturas gestor = GestorConFactura(CabSinRegistrar());

                Factura factura = gestor.LeerFactura("1", "NV11111");

                Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento);
                Assert.IsFalse(factura.EsDocumentoProvisional);
                Assert.AreEqual(new NestoAPI.Models.Facturas.SeriesFactura.SerieNV().Notas.Count, factura.NotasAlPie.Count);
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
            }
        }

        [TestMethod]
        public void LeerFactura_RegistradaEnProduccion_EsFacturaAunqueElInterruptorEsteEncendido()
        {
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = FECHA_PRODUCCION_VERIFACTU;
                CabFacturaVta cab = CabSinRegistrar();
                cab.VerifactuUUID = "uuid-prod";
                cab.VerifactuURL = "https://www2.agenciatributaria.gob.es/wlpl/TIKE-CONT/ValidarQR?nif=A78368255";
                IGestorFacturas gestor = GestorConFactura(cab);

                Factura factura = gestor.LeerFactura("1", "NV11111");

                Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento);
                Assert.IsFalse(factura.EsDocumentoProvisional);
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
            }
        }

        [TestMethod]
        public void LeerFactura_AnteriorALaFechaDelInterruptor_EsFactura()
        {
            // Antes de la entrada en producción no había obligación de registro: las facturas de
            // la sombra (y las históricas) se reimprimen como facturas.
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = FECHA_PRODUCCION_VERIFACTU;
                IGestorFacturas gestor = GestorConFactura(CabSinRegistrar(fecha: new DateTime(2026, 11, 30)));

                Factura factura = gestor.LeerFactura("1", "NV11111");

                Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento);
                Assert.IsFalse(factura.EsDocumentoProvisional);
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
            }
        }

        [TestMethod]
        public void EsDocumentoProvisional_CasosLimite()
        {
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = FECHA_PRODUCCION_VERIFACTU;
                Assert.IsFalse(GestorFacturas.EsDocumentoProvisional(null));
                Assert.IsTrue(GestorFacturas.EsDocumentoProvisional(CabSinRegistrar()));
                Assert.IsTrue(GestorFacturas.EsDocumentoProvisional(CabSinRegistrar(serie: "RV")), "Las rectificativas también tramitan");
                Assert.IsFalse(GestorFacturas.EsDocumentoProvisional(CabSinRegistrar(serie: "GB")), "GB no tramita Verifactu");
                Assert.IsTrue(GestorFacturas.EsDocumentoProvisional(CabSinRegistrar(fecha: FECHA_PRODUCCION_VERIFACTU)), "El mismo día del interruptor ya cuenta");

                CabFacturaVta sandbox = CabSinRegistrar();
                sandbox.VerifactuUUID = "uuid-sandbox";
                sandbox.VerifactuURL = "https://prewww2.aeat.es/wlpl/TIKE-CONT/ValidarQR?nif=B75777847";
                Assert.IsTrue(GestorFacturas.EsDocumentoProvisional(sandbox), "Un registro del sandbox no es un registro");

                CabFacturaVta sinUrl = CabSinRegistrar();
                sinUrl.VerifactuUUID = "uuid-sin-url";
                Assert.IsFalse(GestorFacturas.EsDocumentoProvisional(sinUrl), "El UUID manda; la URL solo descarta el sandbox");

                GestorFacturas.JustificanteProvisionalDesde = null;
                Assert.IsFalse(GestorFacturas.EsDocumentoProvisional(CabSinRegistrar()), "Apagado: nunca");
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
            }
        }

        [TestMethod]
        public void TextoAvisoDocumentoProvisional_SinCorreoDeContacto_NoRompe()
        {
            string texto = GestorFacturas.TextoAvisoDocumentoProvisional("NV11111", null);

            StringAssert.Contains(texto, "NO ES UNA FACTURA");
            StringAssert.Contains(texto, "NV11111");
            Assert.IsFalse(texto.Contains("@"));
        }

        #endregion

        #region NestoAPI#522 (parte 1): la factura definitiva tras el justificante provisional

        private static IServicioFacturas ServicioConFacturaDelDia(CabFacturaVta cab, bool smtpOk)
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            _ = A.CallTo(() => servicio.LeerFacturasDia(new DateTime(2026, 12, 2)))
                .Returns(new List<FacturaCorreo> { new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "cliente@correo.es" } });
            _ = A.CallTo(() => servicio.CargarCabFactura("1", "NV11111")).Returns(cab);
            _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).Returns(smtpOk);
            return servicio;
        }

        private static async Task ConInterruptorEncendido(Func<Task> prueba)
        {
            DateTime? original = GestorFacturas.JustificanteProvisionalDesde;
            int esperaOriginal = GestorFacturas.EsperaReintentoCorreoMs;
            try
            {
                GestorFacturas.JustificanteProvisionalDesde = FECHA_PRODUCCION_VERIFACTU;
                GestorFacturas.EsperaReintentoCorreoMs = 0;
                await prueba();
            }
            finally
            {
                GestorFacturas.JustificanteProvisionalDesde = original;
                GestorFacturas.EsperaReintentoCorreoMs = esperaOriginal;
            }
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_JustificanteProvisionalQueSaleBien_MarcaLaFactura()
        {
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturaDelDia(CabSinRegistrar(), smtpOk: true);
                var gestor = new GestorFacturasPdfControlado(servicio);

                _ = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 12, 2));

                A.CallTo(() => servicio.MarcarEnviadaProvisional("1", "NV11111")).MustHaveHappenedOnceExactly();
            });
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_FacturaYaRegistrada_NoSeMarca()
        {
            await ConInterruptorEncendido(async () =>
            {
                CabFacturaVta cab = CabSinRegistrar();
                cab.VerifactuUUID = "uuid-prod";
                cab.VerifactuURL = "https://www2.agenciatributaria.gob.es/wlpl/TIKE-CONT/ValidarQR?nif=A78368255";
                IServicioFacturas servicio = ServicioConFacturaDelDia(cab, smtpOk: true);
                var gestor = new GestorFacturasPdfControlado(servicio);

                _ = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 12, 2));

                A.CallTo(() => servicio.MarcarEnviadaProvisional(A<string>._, A<string>._)).MustNotHaveHappened();
            });
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_JustificanteQueAcabaEnAdministracion_NoSeMarca()
        {
            // El cliente no lo ha recibido: administración lo reenvía a mano
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturaDelDia(CabSinRegistrar(), smtpOk: false);
                var gestor = new GestorFacturasPdfControlado(servicio);

                _ = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 12, 2));

                A.CallTo(() => servicio.MarcarEnviadaProvisional(A<string>._, A<string>._)).MustNotHaveHappened();
            });
        }

        [TestMethod]
        public async Task EnviarFacturasPorCorreo_SiFallaLaMarca_ElEnvioSigue()
        {
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturaDelDia(CabSinRegistrar(), smtpOk: true);
                _ = A.CallTo(() => servicio.MarcarEnviadaProvisional(A<string>._, A<string>._))
                    .Throws(new InvalidOperationException("BD caída"));
                var gestor = new GestorFacturasPdfControlado(servicio);

                IEnumerable<FacturaCorreo> resultado = await gestor.EnviarFacturasPorCorreo(new DateTime(2026, 12, 2));

                Assert.AreEqual(1, resultado.Count());
                A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedOnceExactly();
            });
        }

        [TestMethod]
        public async Task EnviarFacturaDefinitivaTrasProvisional_VaAlCorreoDeFacturasDelClienteConLaFactura()
        {
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = A.Fake<IServicioFacturas>();
                _ = A.CallTo(() => servicio.LeerCorreoFacturas("1", "NV11111")).Returns("cliente@correo.es, otro@correo.es");
                MailMessage enviado = null;
                List<string> destinatarios = null;
                string nombreAdjunto = null;
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                    .Invokes((MailMessage m) =>
                    {
                        enviado = m;
                        destinatarios = m.To.Select(t => t.Address).ToList();
                        nombreAdjunto = m.Attachments.Single().Name;
                    })
                    .Returns(true);
                var gestor = new GestorFacturasPdfControlado(servicio);

                bool ok = await gestor.EnviarFacturaDefinitivaTrasProvisional("1", "NV11111");

                Assert.IsTrue(ok);
                CollectionAssert.AreEquivalent(new[] { "cliente@correo.es", "otro@correo.es" }, destinatarios);
                Assert.AreEqual("administracion@nuevavision.es", enviado.From.Address, "El remitente de la serie, como el envío diario");
                StringAssert.Contains(enviado.Subject, "Factura definitiva nº NV11111");
                StringAssert.Contains(enviado.Body, "sustituye");
                Assert.AreEqual("NV11111.pdf", nombreAdjunto, "Ya no es _PROVISIONAL");
            });
        }

        [TestMethod]
        public async Task EnviarFacturaDefinitivaTrasProvisional_ClienteSinCorreoDeFacturas_VaAAdministracion()
        {
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = A.Fake<IServicioFacturas>();
                _ = A.CallTo(() => servicio.LeerCorreoFacturas("1", "NV11111")).Returns(null);
                string destinatario = null;
                string asunto = null;
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                    .Invokes((MailMessage m) => { destinatario = m.To.Single().Address; asunto = m.Subject; })
                    .Returns(true);
                var gestor = new GestorFacturasPdfControlado(servicio);

                bool ok = await gestor.EnviarFacturaDefinitivaTrasProvisional("1", "NV11111");

                Assert.IsTrue(ok, "Ha salido (a administración): el job quita la marca");
                Assert.AreEqual(Constantes.Correos.CORREO_ADMON, destinatario);
                StringAssert.StartsWith(asunto, "[SIN CORREO DE FACTURAS");
            });
        }

        [TestMethod]
        public async Task EnviarFacturaDefinitivaTrasProvisional_SiNoSaleElCorreo_DevuelveFalseTrasReintentar()
        {
            await ConInterruptorEncendido(async () =>
            {
                IServicioFacturas servicio = A.Fake<IServicioFacturas>();
                _ = A.CallTo(() => servicio.LeerCorreoFacturas("1", "NV11111")).Returns("cliente@correo.es");
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).Returns(false);
                var gestor = new GestorFacturasPdfControlado(servicio);

                bool ok = await gestor.EnviarFacturaDefinitivaTrasProvisional("1", "NV11111");

                Assert.IsFalse(ok);
                A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedTwiceExactly();
            });
        }

        #endregion

        #region Nesto#259: enviar facturas marcadas a un correo, desde la ficha comercial

        private static IServicioFacturas ServicioConFacturasDelCliente(params string[] facturas)
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            foreach (string factura in facturas)
            {
                CabFacturaVta cab = A.Fake<CabFacturaVta>();
                cab.Empresa = "1  ";
                cab.Número = factura;
                cab.Nº_Cliente = "15191     ";
                _ = A.CallTo(() => servicio.CargarCabFactura("1", factura)).Returns(cab);
            }
            _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).Returns(true);
            return servicio;
        }

        private static async Task SinEsperas(Func<Task> prueba)
        {
            int esperaOriginal = GestorFacturas.EsperaReintentoCorreoMs;
            try
            {
                GestorFacturas.EsperaReintentoCorreoMs = 0;
                await prueba();
            }
            finally
            {
                GestorFacturas.EsperaReintentoCorreoMs = esperaOriginal;
            }
        }

        [TestMethod]
        public void NormalizarCorreos_SeparaPorPuntoYComaYComaQuitaEspaciosYRepetidos()
        {
            List<string> correos = GestorFacturas.NormalizarCorreos(new[] { " cliente@correo.es; otro@correo.es ,cliente@correo.es", "" });

            CollectionAssert.AreEqual(new[] { "cliente@correo.es", "otro@correo.es" }, correos);
        }

        [TestMethod]
        public void NormalizarCorreos_UnCorreoMal_DiceCualEs()
        {
            var ex = Assert.ThrowsException<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => GestorFacturas.NormalizarCorreos(new[] { "cliente@correo.es; clientecorreo.es" }));

            StringAssert.Contains(ex.Message, "clientecorreo.es");
        }

        [TestMethod]
        public void NormalizarCorreos_SinNinguno_SeRechaza()
        {
            _ = Assert.ThrowsException<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => GestorFacturas.NormalizarCorreos(new[] { " ; " }));
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_UnCorreoConTodasLasFacturasAlCorreoEscrito()
        {
            await SinEsperas(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111", "NV22222");
                MailMessage enviado = null;
                List<string> destinatarios = null;
                List<string> adjuntos = null;
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                    .Invokes((MailMessage m) =>
                    {
                        enviado = m;
                        destinatarios = m.To.Select(t => t.Address).ToList();
                        adjuntos = m.Attachments.Select(a => a.Name).ToList();
                    })
                    .Returns(true);
                var gestor = new GestorFacturasPdfControlado(servicio);

                ResultadoEnvioFacturasCorreoDTO resultado = await gestor.EnviarFacturasACorreo("1",
                    new[] { "NV11111", " NV22222 " }, new[] { "gestoria@correo.es; cliente@correo.es" }, "NUEVAVISION\\Manuel");

                Assert.IsTrue(resultado.Enviado);
                CollectionAssert.AreEqual(new[] { "NV11111", "NV22222" }, resultado.Facturas);
                A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedOnceExactly();
                CollectionAssert.AreEqual(new[] { "gestoria@correo.es", "cliente@correo.es" }, destinatarios);
                CollectionAssert.AreEqual(new[] { "NV11111.pdf", "NV22222.pdf" }, adjuntos);
                Assert.AreEqual("administracion@nuevavision.es", enviado.From.Address, "El remitente de la serie, como el envío diario");
                StringAssert.Contains(enviado.Subject, "NV11111");
                StringAssert.Contains(enviado.Subject, "NV22222");
                Assert.IsFalse(enviado.Body.Contains("generado hoy"), "No es la facturación del día: puede ser una factura antigua");
            });
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_Sugerencia1167_ConLosDatosDelUsuario_ASuNombreConRespuestaCopiaYSuFirma()
        {
            await SinEsperas(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
                MailMessage enviado = null;
                List<string> copias = null;
                List<string> responderA = null;
                string nombre = null;
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                    .Invokes((MailMessage m) =>
                    {
                        enviado = m;
                        copias = m.CC.Select(c => c.Address).ToList();
                        responderA = m.ReplyToList.Select(r => r.Address).ToList();
                        nombre = m.From.DisplayName;
                    })
                    .Returns(true);
                var gestor = new GestorFacturasPdfControlado(servicio)
                {
                    RemitenteDelUsuario = u => new NestoAPI.Infraestructure.EnvioDocumentosCorreo.RemitenteUsuario { Nombre = "Paloma", Correo = "paloma@nuevavision.es" }
                };

                _ = await gestor.EnviarFacturasACorreo("1", new[] { "NV11111" }, new[] { "cliente@correo.es" }, "NUEVAVISION\\Paloma");

                Assert.AreEqual("administracion@nuevavision.es", enviado.From.Address, "La misma dirección técnica");
                Assert.AreEqual("Paloma - Nueva Visión", nombre);
                CollectionAssert.AreEqual(new[] { "paloma@nuevavision.es" }, copias, "Hoy no se ponía en copia al usuario");
                CollectionAssert.AreEqual(new[] { "paloma@nuevavision.es" }, responderA);
                StringAssert.Contains(enviado.Body, "<p>Paloma<br/>Tel. 916281914<br/>paloma@nuevavision.es</p>");
                Assert.IsFalse(enviado.Body.Contains("Departamento de Administración"));
            });
        }

        [TestMethod]
        public async Task ConstruirCorreosFacturasDia_Sugerencia1167_ElEnvioDiarioNoCambiaAunqueSePasenDatos()
        {
            await SinEsperas(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
                var gestor = new GestorFacturasPdfControlado(servicio);
                var remitente = new NestoAPI.Infraestructure.EnvioDocumentosCorreo.RemitenteUsuario { Nombre = "Paloma", Correo = "paloma@nuevavision.es" };

                List<MailMessage> correos = await gestor.ConstruirCorreosFacturasDia(
                    new[] { new FacturaCorreo { Empresa = "1", Factura = "NV11111", Correo = "cliente@correo.es" } }, null, envioAMano: false, remitenteAMano: remitente);

                Assert.IsTrue(string.IsNullOrEmpty(correos.Single().From.DisplayName));
                Assert.AreEqual(0, correos.Single().CC.Count);
                StringAssert.Contains(correos.Single().Body, "Departamento de Administración");
            });
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_FacturaDeOtroCliente_SeRechazaSinEnviarNada()
        {
            IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
            CabFacturaVta otra = A.Fake<CabFacturaVta>();
            otra.Nº_Cliente = "99999";
            _ = A.CallTo(() => servicio.CargarCabFactura("1", "NV33333")).Returns(otra);
            var gestor = new GestorFacturasPdfControlado(servicio);

            var ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.EnviarFacturasACorreo("1", new[] { "NV11111", "NV33333" }, new[] { "cliente@correo.es" }, "Manuel"));

            StringAssert.Contains(ex.Message, "mismo cliente");
            A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_FacturaQueNoExiste_DiceCual()
        {
            IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
            _ = A.CallTo(() => servicio.CargarCabFactura("1", "NV44444")).Returns(null);
            var gestor = new GestorFacturasPdfControlado(servicio);

            var ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.EnviarFacturasACorreo("1", new[] { "NV11111", "NV44444" }, new[] { "cliente@correo.es" }, "Manuel"));

            StringAssert.Contains(ex.Message, "NV44444");
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_MasDelMaximo_SeRechaza()
        {
            IServicioFacturas servicio = ServicioConFacturasDelCliente();
            var gestor = new GestorFacturasPdfControlado(servicio);
            IEnumerable<string> muchas = Enumerable.Range(1, GestorFacturas.MAXIMO_FACTURAS_POR_CORREO + 1).Select(i => "NV" + (10000 + i));

            _ = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.EnviarFacturasACorreo("1", muchas, new[] { "cliente@correo.es" }, "Manuel"));

            A.CallTo(() => servicio.CargarCabFactura(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_SinFacturas_SeRechaza()
        {
            var gestor = new GestorFacturasPdfControlado(ServicioConFacturasDelCliente());

            _ = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.EnviarFacturasACorreo("1", new string[0], new[] { "cliente@correo.es" }, "Manuel"));
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_SiNoSaleElCorreo_LoDiceYNoLoRedirigeAAdministracion()
        {
            // Lo ha pedido una persona que está delante: mejor que lo sepa y lo vuelva a intentar
            await SinEsperas(async () =>
            {
                IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
                var destinatarios = new List<string>();
                _ = A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._))
                    .Invokes((MailMessage m) => destinatarios.Add(string.Join(",", m.To.Select(t => t.Address))))
                    .Returns(false);
                var gestor = new GestorFacturasPdfControlado(servicio);

                ResultadoEnvioFacturasCorreoDTO resultado = await gestor.EnviarFacturasACorreo("1",
                    new[] { "NV11111" }, new[] { "cliente@correo.es" }, "Manuel");

                Assert.IsFalse(resultado.Enviado);
                CollectionAssert.AreEqual(new[] { "cliente@correo.es", "cliente@correo.es" }, destinatarios, "Un reintento, sin redirigir");
                StringAssert.Contains(resultado.Mensaje, "no se ha podido enviar");
            });
        }

        [TestMethod]
        public async Task EnviarFacturasACorreo_SiNingunaSePuedeGenerar_LoDice()
        {
            IServicioFacturas servicio = ServicioConFacturasDelCliente("NV11111");
            var gestor = new GestorFacturasPdfControlado(servicio, "NV11111");

            var ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => gestor.EnviarFacturasACorreo("1", new[] { "NV11111" }, new[] { "cliente@correo.es" }, "Manuel"));

            StringAssert.Contains(ex.Message, "NV11111");
            A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        #endregion
    }


}
