using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Facturae;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Suplidos en el Facturae (Carlos 22/12/26: IGIC de importación pagado en nombre de un organismo de Canarias, cliente «EX»).
    /// La línea de cuenta contable contra la cuenta puente (Facturacion.CuentaSuplidos) va en InvoiceTotals/ReimbursableExpenses,
    /// fuera de Items, de la base y de los impuestos; sin cuenta configurada, todo como siempre.
    /// </summary>
    [TestClass]
    public class FacturaeSuplidosTests
    {
        private const string CUENTA = "55500099";

        private static LinPedidoVta Producto(int orden, short cantidad, decimal precio, byte iva = 0)
            => FacturaeTests.Linea(orden, cantidad, precio, 0, iva, producto: "AP0001", texto: "APARATO DE PRESOTERAPIA");

        private static LinPedidoVta Suplido(int orden, decimal importe, string cuenta = CUENTA, byte iva = 0)
            => FacturaeTests.Linea(orden, 1, importe, 0, iva, producto: cuenta, texto: "IGIC IMPORTACIÓN DUA 26ES0001", tipoLinea: 2, albaran: 732940);

        private static DatosOrigenFacturae Datos(List<LinPedidoVta> lineas, string cuenta, params (DateTime fecha, decimal importe, string forma)[] vencimientos)
        {
            DatosOrigenFacturae datos = FacturaeTests.Datos(lineas, vencimientos);
            datos.CuentaSuplidos = cuenta;
            return datos;
        }

        private static decimal D(XElement e) => decimal.Parse(e.Value, CultureInfo.InvariantCulture);
        private static string[] Nombres(XElement e) => e.Elements().Select(x => x.Name.LocalName).ToArray();
        private static XElement Invoice(XDocument doc) => doc.Root.Element("Invoices").Element("Invoice");

        private static XDocument Xml(DatosOrigenFacturae datos, out ResultadoModeloFacturae resultado)
        {
            resultado = ConstructorModeloFacturae.Construir(datos);
            Assert.IsTrue(resultado.Listo, "Faltas: " + string.Join(" | ", resultado.Faltas));
            return XDocument.Parse(GeneradorFacturae.Generar(resultado.Modelo));
        }

        [TestMethod]
        public void ReglaSuplidoFactura_SoloCuentaContableDeLaCuentaConfigurada()
        {
            Assert.IsTrue(ReglaSuplidoFactura.EsSuplido(Suplido(1, 10M, cuenta: CUENTA + "  "), " " + CUENTA + " "), "Se compara sin espacios");
            Assert.IsFalse(ReglaSuplidoFactura.EsSuplido(Suplido(1, 10M, cuenta: "62400003"), CUENTA), "Otra cuenta");
            Assert.IsFalse(ReglaSuplidoFactura.EsSuplido(FacturaeTests.Linea(1, 1, 10M, 0, 0, producto: CUENTA), CUENTA), "Un producto con el mismo código no es suplido");
            Assert.IsFalse(ReglaSuplidoFactura.EsSuplido(Suplido(1, 10M), null), "Sin cuenta configurada no hay suplidos");
            Assert.IsFalse(ReglaSuplidoFactura.EsSuplido(Suplido(1, 10M), "   "), "Cuenta vacía = sin suplidos");
            Assert.IsNull(ReglaSuplidoFactura.MotivoNoValido(Suplido(1, 10M)));
            StringAssert.Contains(ReglaSuplidoFactura.MotivoNoValido(Suplido(1, 10M, iva: 21)), "Un suplido va sin IVA");
        }

        [TestMethod]
        public void SinSuplidos_ElFicheroEsElMismoConOSinCuentaConfigurada()
        {
            // Una factura de siempre (productos y portes de cuenta contable): la cuenta de suplidos no la toca
            var lineas = new List<LinPedidoVta>
            {
                FacturaeTests.Linea(1, 4, 12.5M, 0.15M, 21),
                FacturaeTests.Linea(2, 1, 6.95M, 0, 21, producto: "62400003", texto: "PORTES", tipoLinea: 2)
            };
            string sinCuenta = GeneradorFacturae.Generar(ConstructorModeloFacturae.Construir(Datos(lineas, null)).Modelo);

            foreach (string cuenta in new[] { "", "   ", CUENTA })
            {
                ResultadoModeloFacturae resultado = ConstructorModeloFacturae.Construir(Datos(lineas, cuenta));
                Assert.IsTrue(resultado.Listo, string.Join(" | ", resultado.Faltas));
                Assert.AreEqual(sinCuenta, GeneradorFacturae.Generar(resultado.Modelo), $"Cuenta «{cuenta}»");
                Assert.IsFalse(resultado.Avisos.Any(a => a.Contains("suplido")), "Sin suplidos no se avisa de nada");
            }
            XElement totales = Invoice(XDocument.Parse(sinCuenta)).Element("InvoiceTotals");
            Assert.IsNull(totales.Element("ReimbursableExpenses"));
            Assert.IsNull(totales.Element("TotalReimbursableExpenses"));
        }

        [TestMethod]
        public void ParametroVacio_LaLineaDeLaCuentaPuenteVaComoHoy()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };

            XDocument doc = Xml(Datos(lineas, null), out ResultadoModeloFacturae resultado);

            XElement invoice = Invoice(doc);
            Assert.AreEqual(2, invoice.Element("Items").Elements("InvoiceLine").Count(), "La línea va en Items, como hoy");
            Assert.IsNull(invoice.Element("InvoiceTotals").Element("ReimbursableExpenses"));
            Assert.AreEqual(2234.56M, D(invoice.Element("InvoiceTotals").Element("InvoiceTotal")));
            Assert.AreEqual(2234.56M, D(invoice.Element("TaxesOutputs").Element("Tax").Element("TaxableBase").Element("TotalAmount")), "Dentro de la base al 0 %");
            Assert.AreEqual(0, resultado.Modelo.Suplidos.Count);
        }

        [TestMethod]
        public void ConProductosYUnSuplido_ElSuplidoVaFueraDeLaBaseYSumaEnElTotalAEjecutar()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };

            XDocument doc = Xml(Datos(lineas, CUENTA), out ResultadoModeloFacturae resultado);

            XElement invoice = Invoice(doc);
            List<XElement> items = invoice.Element("Items").Elements("InvoiceLine").ToList();
            Assert.AreEqual(1, items.Count, "El suplido no va en Items");
            Assert.AreEqual("AP0001", items[0].Element("ArticleCode").Value);
            XElement tax = invoice.Element("TaxesOutputs").Element("Tax");
            Assert.AreEqual(1, invoice.Element("TaxesOutputs").Elements("Tax").Count());
            Assert.AreEqual(1000M, D(tax.Element("TaxableBase").Element("TotalAmount")), "La base es solo la de los productos");

            XElement totales = invoice.Element("InvoiceTotals");
            // Orden de InvoiceTotalsType (Facturaev3_2_2.xsd): … InvoiceTotal, [Subsidies], [PaymentsOnAccount], ReimbursableExpenses,
            // [TotalFinancialExpenses], TotalOutstandingAmount, [TotalPaymentsOnAccount], [AmountsWithheld], TotalExecutableAmount, TotalReimbursableExpenses
            CollectionAssert.AreEqual(new[] { "TotalGrossAmount", "TotalGeneralDiscounts", "TotalGeneralSurcharges", "TotalGrossAmountBeforeTaxes", "TotalTaxOutputs",
                "TotalTaxesWithheld", "InvoiceTotal", "ReimbursableExpenses", "TotalOutstandingAmount", "TotalExecutableAmount", "TotalReimbursableExpenses" }, Nombres(totales));
            Assert.AreEqual(1000M, D(totales.Element("TotalGrossAmount")));
            Assert.AreEqual(1000M, D(totales.Element("InvoiceTotal")), "InvoiceTotal sin suplidos");
            Assert.AreEqual(1000M, D(totales.Element("TotalOutstandingAmount")), "TotalOutstandingAmount = InvoiceTotal (sin subvenciones ni anticipos)");
            Assert.AreEqual(2234.56M, D(totales.Element("TotalExecutableAmount")), "TotalExecutableAmount = TotalOutstandingAmount + suplidos");
            Assert.AreEqual(1234.56M, D(totales.Element("TotalReimbursableExpenses")));

            List<XElement> suplidos = totales.Element("ReimbursableExpenses").Elements("ReimbursableExpenses").ToList();
            Assert.AreEqual(1, suplidos.Count);
            CollectionAssert.AreEqual(new[] { "ReimbursableExpensesSellerParty", "ReimbursableExpensesBuyerParty", "ReimbursableExpensesAmount" }, Nombres(suplidos[0]));
            CollectionAssert.AreEqual(new[] { "PersonTypeCode", "ResidenceTypeCode", "TaxIdentificationNumber" }, Nombres(suplidos[0].Element("ReimbursableExpensesSellerParty")));
            Assert.AreEqual("B99999999", suplidos[0].Element("ReimbursableExpensesSellerParty").Element("TaxIdentificationNumber").Value);
            Assert.AreEqual("P2800000J", suplidos[0].Element("ReimbursableExpensesBuyerParty").Element("TaxIdentificationNumber").Value);
            Assert.AreEqual("1234.56", suplidos[0].Element("ReimbursableExpensesAmount").Value);
            Assert.IsTrue(suplidos.All(s => s.Elements().All(e => e.Name.Namespace == XNamespace.None)), "Sin espacio de nombres, como el resto");

            XElement lote = doc.Root.Element("FileHeader").Element("Batch");
            Assert.AreEqual(1000M, D(lote.Element("TotalInvoicesAmount").Element("TotalAmount")));
            Assert.AreEqual(1000M, D(lote.Element("TotalOutstandingAmount").Element("TotalAmount")));
            Assert.AreEqual(2234.56M, D(lote.Element("TotalExecutableAmount").Element("TotalAmount")));
            Assert.AreEqual(2234.56M, invoice.Element("PaymentDetails").Elements("Installment").Sum(i => D(i.Element("InstallmentAmount"))),
                "Los vencimientos de la factura suman el total a ejecutar");

            Assert.IsTrue(resultado.Avisos.Any(a => a.StartsWith("La línea 2 (IGIC IMPORTACIÓN DUA 26ES0001) es un suplido de 1234.56 €")), string.Join(" | ", resultado.Avisos));
            CollectionAssert.Contains(resultado.Avisos, ConstructorModeloFacturae.AVISO_SUPLIDOS_VERIFACTU);
            CollectionAssert.DoesNotContain(resultado.Avisos, ConstructorModeloFacturae.AVISO_SOLO_SUPLIDOS);
        }

        [TestMethod]
        public void ConProductosAl21YUnSuplido_ElIvaEsSoloDeLosProductos()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 3, 33.33M, iva: 21), Suplido(2, 50M) };

            XDocument doc = Xml(Datos(lineas, CUENTA), out _);

            XElement invoice = Invoice(doc);
            List<XElement> impuestos = invoice.Element("TaxesOutputs").Elements("Tax").ToList();
            Assert.AreEqual(1, impuestos.Count, "El 0 % del suplido no sale como impuesto");
            Assert.AreEqual("21.00", impuestos[0].Element("TaxRate").Value);
            Assert.AreEqual(99.99M, D(impuestos[0].Element("TaxableBase").Element("TotalAmount")));
            Assert.AreEqual(21.00M, D(impuestos[0].Element("TaxAmount").Element("TotalAmount")));
            XElement totales = invoice.Element("InvoiceTotals");
            Assert.AreEqual(120.99M, D(totales.Element("InvoiceTotal")));
            Assert.AreEqual(170.99M, D(totales.Element("TotalExecutableAmount")));
        }

        [TestMethod]
        public void SoloSuplido_LineaInformativaDeCeroAlCeroPorCientoYElImporteEnSuplidos()
        {
            var lineas = new List<LinPedidoVta> { Suplido(1, 1234.56M) };

            XDocument doc = Xml(Datos(lineas, CUENTA), out ResultadoModeloFacturae resultado);

            XElement invoice = Invoice(doc);
            CollectionAssert.AreEqual(new[] { "InvoiceHeader", "InvoiceIssueData", "TaxesOutputs", "InvoiceTotals", "Items", "PaymentDetails" }, Nombres(invoice),
                "Items y TaxesOutputs son obligatorios en el esquema");
            List<XElement> items = invoice.Element("Items").Elements("InvoiceLine").ToList();
            Assert.AreEqual(1, items.Count);
            StringAssert.StartsWith(items[0].Element("ItemDescription").Value, "Suplidos pagados en nombre y por cuenta del cliente: IGIC IMPORTACIÓN DUA 26ES0001");
            Assert.AreEqual("1", items[0].Element("Quantity").Value);
            Assert.AreEqual("0.00", items[0].Element("UnitPriceWithoutTax").Value);
            Assert.AreEqual("0.00", items[0].Element("TotalCost").Value);
            Assert.AreEqual("0.00", items[0].Element("GrossAmount").Value);
            Assert.AreEqual("PO-2026/118", items[0].Element("ReceiverTransactionReference").Value);
            Assert.IsNull(items[0].Element("ArticleCode"));
            Assert.IsNull(items[0].Element("DeliveryNotesReferences"));
            XElement tax = invoice.Element("TaxesOutputs").Element("Tax");
            Assert.AreEqual("0.00", tax.Element("TaxRate").Value);
            Assert.AreEqual("0.00", tax.Element("TaxableBase").Element("TotalAmount").Value);
            Assert.AreEqual("0.00", tax.Element("TaxAmount").Element("TotalAmount").Value);

            XElement totales = invoice.Element("InvoiceTotals");
            Assert.AreEqual(0M, D(totales.Element("InvoiceTotal")));
            Assert.AreEqual(1234.56M, D(totales.Element("TotalExecutableAmount")));
            Assert.AreEqual(1234.56M, D(totales.Element("TotalReimbursableExpenses")));
            Assert.AreEqual(1234.56M, D(doc.Root.Element("FileHeader").Element("Batch").Element("TotalExecutableAmount").Element("TotalAmount")));
            Assert.AreEqual(1234.56M, D(invoice.Element("PaymentDetails").Element("Installment").Element("InstallmentAmount")));
            CollectionAssert.Contains(resultado.Avisos, ConstructorModeloFacturae.AVISO_SOLO_SUPLIDOS);
        }

        [TestMethod]
        public void SoloSuplido_SinPedidoDelOrganismo_LaLineaInformativaLlevaNuestroPedido()
        {
            DatosOrigenFacturae datos = Datos(new List<LinPedidoVta> { Suplido(1, 80M) }, CUENTA);
            datos.Referencias = new ReferenciasFacturae();

            ResultadoModeloFacturae resultado = ConstructorModeloFacturae.Construir(datos);

            Assert.IsTrue(resultado.Listo, string.Join(" | ", resultado.Faltas));
            Assert.AreEqual("930001", resultado.Modelo.Lineas.Single().ReferenciaPedido);
            Assert.AreEqual(ConstructorModeloFacturae.ORIGEN_PEDIDO_NUESTRO, resultado.OrigenSuPedido);
        }

        [TestMethod]
        public void SuplidoConIva_Falta()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 1, 100M, iva: 21), Suplido(2, 50M, iva: 21) };

            ResultadoModeloFacturae resultado = ConstructorModeloFacturae.Construir(Datos(lineas, CUENTA));

            Assert.IsFalse(resultado.Listo);
            Assert.IsTrue(resultado.Faltas.Any(f => f.StartsWith("La línea 2 (IGIC IMPORTACIÓN DUA 26ES0001) es un suplido (cuenta 55500099) pero lleva IVA del 21 %")),
                string.Join(" | ", resultado.Faltas));
        }

        [TestMethod]
        public void Vencimientos_DosPlazosQueSumanElTotalConSuplidos_Cuadra()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };
            DatosOrigenFacturae datos = Datos(lineas, CUENTA, (new DateTime(2026, 12, 24), 1000M, "TRN"), (new DateTime(2027, 1, 24), 1234.56M, "TRN"));

            XDocument doc = Xml(datos, out _);

            List<XElement> plazos = Invoice(doc).Element("PaymentDetails").Elements("Installment").ToList();
            Assert.AreEqual(2, plazos.Count);
            Assert.AreEqual(2234.56M, plazos.Sum(p => D(p.Element("InstallmentAmount"))));
        }

        [TestMethod]
        public void Vencimientos_QueSoloSumanLaBase_Falta()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };
            DatosOrigenFacturae datos = Datos(lineas, CUENTA, (new DateTime(2026, 12, 24), 1000M, "TRN"));

            ResultadoModeloFacturae resultado = ConstructorModeloFacturae.Construir(datos);

            CollectionAssert.Contains(resultado.Faltas, "Los vencimientos suman 1000.00 € y la factura 2234.56 €. Revise los vencimientos de la factura.");
        }

        [TestMethod]
        public void TotalDeLaFacturaDistinto_Falta()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };
            DatosOrigenFacturae datos = Datos(lineas, CUENTA);
            datos.Factura.ImporteTotal = 1000M;
            datos.Factura.Vencimientos[0].Importe = 1000M;

            ResultadoModeloFacturae resultado = ConstructorModeloFacturae.Construir(datos);

            CollectionAssert.Contains(resultado.Faltas, "El total del fichero (2234.56 €) no cuadra con el de la factura (1000.00 €). Avise a Informática.");
        }

        [TestMethod]
        public void Comprobacion_ListaDeSuplidosYTotales()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) };
            var preparacion = new PreparacionFacturae { Cliente = "40736", Resultado = ConstructorModeloFacturae.Construir(Datos(lineas, CUENTA)) };

            ComprobacionFacturaeDTO dto = FacturaeController.Comprobacion("1", "NV2616075", preparacion);

            Assert.IsTrue(dto.Listo, string.Join(" | ", dto.Faltas));
            Assert.AreEqual(1000M, dto.BaseImponible);
            Assert.AreEqual(1000M, dto.Total, "Total = InvoiceTotal, sin suplidos");
            Assert.AreEqual(1234.56M, dto.TotalSuplidos);
            Assert.AreEqual(2234.56M, dto.TotalAEjecutar);
            Assert.AreEqual(1, dto.Lineas);
            Assert.AreEqual(1, dto.Suplidos.Count);
            Assert.AreEqual(2, dto.Suplidos[0].Linea);
            Assert.AreEqual(CUENTA, dto.Suplidos[0].Cuenta);
            Assert.AreEqual("IGIC IMPORTACIÓN DUA 26ES0001", dto.Suplidos[0].Descripcion);
            Assert.AreEqual(1234.56M, dto.Suplidos[0].Importe);
            Assert.AreEqual(2234.56M, dto.Vencimientos.Sum(v => v.Importe));
        }

        [TestMethod]
        public void Comprobacion_SinSuplidos_ListaVaciaYTotalAEjecutarIgualAlTotal()
        {
            var preparacion = new PreparacionFacturae { Resultado = ConstructorModeloFacturae.Construir(Datos(new List<LinPedidoVta> { Producto(1, 1, 10M, iva: 21) }, null)) };

            ComprobacionFacturaeDTO dto = FacturaeController.Comprobacion("1", "NV2616075", preparacion);

            Assert.AreEqual(0, dto.Suplidos.Count);
            Assert.AreEqual(0M, dto.TotalSuplidos);
            Assert.AreEqual(12.10M, dto.Total);
            Assert.AreEqual(dto.Total, dto.TotalAEjecutar);
        }

        private static ServicioFacturae Servicio(List<LinPedidoVta> lineas, Func<string> leerCuenta)
        {
            var servicioFacturas = A.Fake<IServicioFacturas>();
            var gestor = A.Fake<IGestorFacturas>();
            var repositorio = A.Fake<IRepositorioClientesFacturaElectronica>();
            DatosOrigenFacturae datos = FacturaeTests.Datos(lineas);
            A.CallTo(() => servicioFacturas.CargarCabFactura("1", "NV2616075")).Returns(new CabFacturaVta
            {
                Empresa = "1", Número = "NV2616075", Serie = "NV", Nº_Cliente = "40736     ", Contacto = "0  ", LinPedidoVtas = lineas
            });
            A.CallTo(() => gestor.LeerFactura("1", "NV2616075")).Returns(datos.Factura);
            A.CallTo(() => servicioFacturas.CargarEmpresa("1")).Returns(new Empresa { NIF = "B99999999" });
            A.CallTo(() => repositorio.Leer(A<string>._, A<string>._, A<string>._)).Returns(new LecturaClienteFacturaElectronica { HayTabla = true });
            return new ServicioFacturae(gestor, servicioFacturas, repositorio, (e, n) => Task.FromResult(new List<VerifactuFacturaRectificada>()), leerCuenta);
        }

        private static readonly PeticionFacturae PETICION = new PeticionFacturae { OficinaContable = "L01280796", OrganoGestor = "L01280796", UnidadTramitadora = "LA0007357" };

        [TestMethod]
        public async Task Servicio_ConLaCuentaDelParametro_ElSuplidoVaAparte()
        {
            ServicioFacturae servicio = Servicio(new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) }, () => " " + CUENTA + " ");

            PreparacionFacturae preparacion = await servicio.Preparar("1", "NV2616075", PETICION);

            Assert.IsTrue(preparacion.Resultado.Listo, string.Join(" | ", preparacion.Resultado.Faltas));
            Assert.AreEqual(1, preparacion.Resultado.Modelo.Suplidos.Count);
            Assert.AreEqual(1, preparacion.Resultado.Modelo.Lineas.Count);
        }

        [TestMethod]
        public async Task Servicio_SinLector_ComoSiempre()
        {
            ServicioFacturae servicio = Servicio(new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) }, null);

            PreparacionFacturae preparacion = await servicio.Preparar("1", "NV2616075", PETICION);

            Assert.IsTrue(preparacion.Resultado.Listo, string.Join(" | ", preparacion.Resultado.Faltas));
            Assert.AreEqual(0, preparacion.Resultado.Modelo.Suplidos.Count);
            Assert.AreEqual(2, preparacion.Resultado.Modelo.Lineas.Count);
        }

        [TestMethod]
        public async Task Servicio_SiNoSePuedeLeerLaCuenta_ComoSiempreYAvisa()
        {
            ServicioFacturae servicio = Servicio(new List<LinPedidoVta> { Producto(1, 2, 500M), Suplido(2, 1234.56M) }, () => throw new InvalidOperationException("sin conexión"));

            PreparacionFacturae preparacion = await servicio.Preparar("1", "NV2616075", PETICION);

            Assert.IsTrue(preparacion.Resultado.Listo, string.Join(" | ", preparacion.Resultado.Faltas));
            Assert.AreEqual(2, preparacion.Resultado.Modelo.Lineas.Count);
            Assert.IsTrue(preparacion.Resultado.Avisos.Any(a => a.StartsWith("No se ha podido leer la cuenta de suplidos (Facturacion.CuentaSuplidos)")));
        }
    }
}
