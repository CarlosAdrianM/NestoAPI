using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Facturae;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Suplidos en el PDF de la factura y en el registro de Verifactu (Carlos 22/12/26: «mañana terminas Verifactu y PDF»). Las líneas
    /// con tipo de IVA «SUP» sin IVA salen de las bases (PDF) y del desglose (Verifactu); el total de la factura no cambia. Sin suplidos,
    /// todo igual que antes, campo a campo.
    /// </summary>
    [TestClass]
    public class SuplidosPdfVerifactuTests
    {
        private const string SUP = "SUP";
        private const decimal IGIC = 1027.54M;

        private static LinPedidoVta Producto(short orden, decimal baseImponible, byte iva = 0, string tipoIva = "EX", decimal re = 0)
        {
            decimal cuota = Math.Round(baseImponible * iva / 100M, 2, MidpointRounding.AwayFromZero);
            return new LinPedidoVta
            {
                Empresa = "1",
                Nº_Orden = orden,
                Número = 900001,
                Nº_Albarán = 732940,
                Fecha_Albarán = new DateTime(2026, 12, 22),
                TipoLinea = 1,
                Producto = "AP0001",
                Texto = "APARATO DE PRESOTERAPIA",
                Cantidad = 1,
                Precio = baseImponible,
                Bruto = baseImponible,
                Base_Imponible = baseImponible,
                PorcentajeIVA = iva,
                ImporteIVA = cuota,
                PorcentajeRE = re,
                ImporteRE = Math.Round(baseImponible * re, 2, MidpointRounding.AwayFromZero),
                Total = baseImponible + cuota,
                IVA = tipoIva
            };
        }

        private static LinPedidoVta Suplido(short orden, decimal importe, string tipoIva = SUP, byte iva = 0)
        {
            LinPedidoVta linea = Producto(orden, importe, iva, tipoIva);
            linea.TipoLinea = 2;
            linea.Producto = "44000004";
            linea.Texto = "IGIC IMPORTACIÓN DUA 26ES0001";
            return linea;
        }

        private static LinPedidoVta Texto(short orden) => new LinPedidoVta
        {
            Empresa = "1",
            Nº_Orden = orden,
            Número = 900001,
            TipoLinea = 0,
            Texto = "ENTREGA EN EL INSTITUTO",
            IVA = "EX"
        };

        // ---------------------------------------------------------------- La separación (UN punto para PDF, Verifactu y Facturae)

        [TestMethod]
        public void Separar_SinSuplidos_TodasConImpuestosEnElMismoOrden()
        {
            var lineas = new List<LinPedidoVta> { Producto(1, 100M, 21, "G21"), Texto(2), Producto(3, 50M, 10, "R10") };

            LineasSeparadasSuplidos separadas = ReglaSuplidoFactura.Separar(lineas);

            CollectionAssert.AreEqual(lineas, separadas.ConImpuestos);
            Assert.AreEqual(0, separadas.SuplidosValidos.Count);
            Assert.IsFalse(separadas.HaySuplidos);
            Assert.IsFalse(separadas.SoloSuplidos);
            Assert.AreEqual(0M, separadas.TotalSuplidos);
        }

        [TestMethod]
        public void Separar_ConSuplidoAparteYElMalConfiguradoSigueConSusImpuestos()
        {
            LinPedidoVta producto = Producto(1, 1000M);
            LinPedidoVta suplido = Suplido(2, IGIC);
            LinPedidoVta conIva = Suplido(3, 10M, iva: 21);

            LineasSeparadasSuplidos separadas = ReglaSuplidoFactura.Separar(new[] { producto, suplido, conIva });

            CollectionAssert.AreEqual(new[] { producto, conIva }, separadas.ConImpuestos, "El «SUP» con IVA no se aparta: no se declara menos impuesto del cobrado");
            CollectionAssert.AreEqual(new[] { suplido }, separadas.SuplidosValidos);
            CollectionAssert.AreEqual(new[] { suplido, conIva }, separadas.Suplidos, "El Facturae los aparta todos (y da falta por el de IVA)");
            CollectionAssert.AreEqual(new[] { producto }, separadas.Normales);
            Assert.AreEqual(IGIC, separadas.TotalSuplidos);
            Assert.IsFalse(separadas.SoloSuplidos);
        }

        [TestMethod]
        public void Separar_SoloSuplidos_AunqueHayaLineasDeTexto()
        {
            Assert.IsTrue(ReglaSuplidoFactura.Separar(new[] { Suplido(1, IGIC) }).SoloSuplidos);
            Assert.IsTrue(ReglaSuplidoFactura.Separar(new[] { Texto(1), Suplido(2, IGIC) }).SoloSuplidos, "Una línea de texto no es desglose");
            Assert.IsFalse(ReglaSuplidoFactura.Separar(new[] { Suplido(1, 0M) }).SoloSuplidos, "Un «SUP» a cero no es un suplido que apartar");
            Assert.IsFalse(ReglaSuplidoFactura.Separar(new LinPedidoVta[0]).SoloSuplidos);
            Assert.IsFalse(ReglaSuplidoFactura.Separar(null).SoloSuplidos);
        }

        // ---------------------------------------------------------------- Verifactu

        private static CabFacturaVta Factura(params LinPedidoVta[] lineas) => new CabFacturaVta
        {
            Empresa = "1",
            Serie = "NV",
            Número = "NV2600999 ",
            Fecha = new DateTime(2026, 12, 23),
            CifNif = "S3511001D",
            NombreFiscal = "COMUNIDAD AUTÓNOMA DE CANARIAS",
            Nº_Cliente = "40736",
            IVA = "EX",
            LinPedidoVtas = lineas.ToList()
        };

        [TestMethod]
        public void Verifactu_ProductosYSuplido_ElSuplidoFueraDelDesgloseYFueraDelImporteTotal()
        {
            VerifactuFacturaRequest request = MapeadorFacturaVerifactu.Mapear(Factura(Producto(1, 100M, 21, "G21"), Suplido(2, IGIC)));

            Assert.AreEqual(1, request.DesgloseIva.Count, "Sin la línea del 0 % del suplido");
            Assert.AreEqual(100M, request.DesgloseIva[0].BaseImponible);
            Assert.AreEqual(21M, request.DesgloseIva[0].TipoIva);
            Assert.AreEqual(21M, request.DesgloseIva[0].CuotaIva);
            // 23/12/26, criterio de la AEAT: el suplido no es un importe propio del registro; el total del registro cuadra con su desglose
            Assert.IsFalse(ReglaSuplidosVerifactu.IMPORTE_TOTAL_INCLUYE_SUPLIDOS, "Pregunta (a): el total del registro es el del desglose, sin suplidos");
            Assert.AreEqual(121M, request.ImporteTotal);
            Assert.AreEqual(request.DesgloseIva.Sum(d => d.BaseImponible + d.CuotaIva), request.ImporteTotal, "El total cuadra con el desglose");
            Assert.IsNull(ReglaSuplidosVerifactu.MotivoNoSeEnvia(Factura(Producto(1, 100M, 21, "G21"), Suplido(2, IGIC)).LinPedidoVtas));
        }

        [TestMethod]
        public void Verifactu_ProductoExentoYSuplido_ElDesgloseSoloLlevaElProducto()
        {
            VerifactuFacturaRequest request = MapeadorFacturaVerifactu.Mapear(Factura(Producto(1, 1000M), Suplido(2, IGIC)));

            Assert.AreEqual(1, request.DesgloseIva.Count);
            Assert.AreEqual(1000M, request.DesgloseIva[0].BaseImponible, "Antes era 2.027,54: el suplido dentro de la base al 0 %");
            Assert.AreEqual(1000M, request.ImporteTotal, "El total del registro, sin el suplido");
        }

        [TestMethod]
        public void Verifactu_SoloSuplidos_SinDesgloseYNoSeEnvia()
        {
            CabFacturaVta factura = Factura(Suplido(1, IGIC));

            VerifactuFacturaRequest request = MapeadorFacturaVerifactu.Mapear(factura);

            Assert.AreEqual(0, request.DesgloseIva.Count, "No se inventa ningún desglose");
            Assert.AreEqual(0M, request.ImporteTotal, "Sin desglose, el registro no tendría importe: por eso no se envía");
            Assert.AreEqual(ReglaSuplidosVerifactu.MOTIVO_SOLO_SUPLIDOS, ReglaSuplidosVerifactu.MotivoNoSeEnvia(factura.LinPedidoVtas));
            // Con una línea de texto el desglose llevaría un grupo a cero (como hoy con cualquier texto), que no es desglose de verdad:
            // tampoco se manda.
            Assert.AreEqual(ReglaSuplidosVerifactu.MOTIVO_SOLO_SUPLIDOS, ReglaSuplidosVerifactu.MotivoNoSeEnvia(Factura(Texto(1), Suplido(2, IGIC)).LinPedidoVtas));
            StringAssert.StartsWith(ReglaSuplidosVerifactu.MOTIVO_SOLO_SUPLIDOS, "Factura solo de suplidos: pendiente de decidir con el asesor cómo se registra en Verifactu");
        }

        [TestMethod]
        public void Verifactu_SoloSuplidos_LaVentanaDePendientesLoDiceConSuSituacion()
        {
            CabFacturaVta factura = Factura(Suplido(1, IGIC));
            factura.VerifactuUltimoError = ReglaSuplidosVerifactu.MOTIVO_SOLO_SUPLIDOS;

            string situacion = ServicioFacturasPendientesVerifactu.Situacion(factura, new DateTime(2026, 12, 23));

            Assert.AreEqual(ServicioFacturasPendientesVerifactu.SITUACION_SOLO_SUPLIDOS, situacion);
            StringAssert.Contains(ServicioFacturasPendientesVerifactu.QueHacer(situacion), "asesor");
        }

        [TestMethod]
        public void Verifactu_SinSuplidos_ElRegistroNoCambiaNiUnCampo()
        {
            // Una factura de siempre con varios tipos (y RE): el registro es el mismo que el de las mismas líneas sin tipo de IVA
            // (que nunca pasan por la regla de suplidos) y los importes son los de antes, a mano.
            Func<string, CabFacturaVta> crear = tipo =>
            {
                CabFacturaVta f = Factura(
                    Producto(1, 100M, 21, tipo), Producto(2, 33.33M, 21, tipo, 0.052M), Texto(3), Producto(4, 50M, 10, tipo), Producto(5, 20M, 0, tipo));
                f.IVA = "G21";
                return f;
            };
            string sinTipo = JsonConvert.SerializeObject(MapeadorFacturaVerifactu.Mapear(crear(null)));
            foreach (string tipo in new[] { "G21", "EX ", "" })
            {
                Assert.AreEqual(sinTipo, JsonConvert.SerializeObject(MapeadorFacturaVerifactu.Mapear(crear(tipo))), $"Tipo «{tipo}»");
            }

            VerifactuFacturaRequest request = MapeadorFacturaVerifactu.Mapear(crear("G21"));
            Assert.AreEqual(4, request.DesgloseIva.Count, "21 %, 21 % + RE, 10 % y 0 % (el texto va en el grupo del 0 %, como siempre)");
            Assert.AreEqual(100M, request.DesgloseIva[0].BaseImponible);
            Assert.AreEqual(21M, request.DesgloseIva[0].CuotaIva);
            Assert.AreEqual(33.33M, request.DesgloseIva[1].BaseImponible);
            Assert.AreEqual(5.2M, request.DesgloseIva[1].TipoRecargoEquivalencia);
            Assert.AreEqual(1.73M, request.DesgloseIva[1].CuotaRecargoEquivalencia);
            Assert.AreEqual(20M, request.DesgloseIva[3].BaseImponible);
            Assert.AreEqual(100M + 21M + 33.33M + 7M + 1.73M + 50M + 5M + 20M, request.ImporteTotal);
            Assert.IsNull(ReglaSuplidosVerifactu.MotivoNoSeEnvia(crear("G21").LinPedidoVtas));
        }

        [TestMethod]
        public void Verifactu_SupConIva_SigueComoHoyDentroDelDesglose()
        {
            VerifactuFacturaRequest request = MapeadorFacturaVerifactu.Mapear(Factura(Suplido(1, 100M, iva: 21)));

            Assert.AreEqual(1, request.DesgloseIva.Count);
            Assert.AreEqual(21M, request.DesgloseIva[0].CuotaIva);
            Assert.AreEqual(121M, request.ImporteTotal);
        }

        // ---------------------------------------------------------------- PDF (el modelo de GestorFacturas.LeerFactura)

        private static Factura LeerFactura(params LinPedidoVta[] lineas)
        {
            IServicioFacturas servicio = A.Fake<IServicioFacturas>();
            CabFacturaVta cab = A.Fake<CabFacturaVta>();
            cab.Empresa = "1";
            cab.Número = "NV2600999";
            cab.Nº_Cliente = "40736";
            cab.Serie = "NV";
            cab.Fecha = new DateTime(2026, 12, 23);
            foreach (LinPedidoVta linea in lineas)
            {
                cab.LinPedidoVtas.Add(linea);
            }
            A.CallTo(() => servicio.CargarCabFactura("1", "NV2600999")).Returns(cab);
            // El total que espera la factura: si no cuadra con los vencimientos, LeerFactura lanza
            decimal total = Math.Round(lineas.Sum(l => l.Base_Imponible + l.ImporteIVA + l.PorcentajeRE * l.Base_Imponible), 2, MidpointRounding.AwayFromZero);
            A.CallTo(() => servicio.CargarVencimientosExtracto(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<VencimientoFactura> { new VencimientoFactura { Importe = total, ImportePendiente = total, Vencimiento = new DateTime(2027, 1, 22) } });
            return new GestorFacturas(servicio).LeerFactura("1", "NV2600999");
        }

        [TestMethod]
        public void Pdf_ProductosYSuplido_ElSuplidoEnSuBloqueYElTotalElDeSiempre()
        {
            Factura factura = LeerFactura(Producto(1, 1000M), Suplido(2, IGIC));

            Assert.AreEqual(1, factura.Totales.Count, "Sin fila del suplido en las bases");
            Assert.AreEqual(1000M, factura.Totales[0].BaseImponible);
            Assert.AreEqual(1, factura.Suplidos.Count);
            Assert.AreEqual("IGIC IMPORTACIÓN DUA 26ES0001", factura.Suplidos[0].Descripcion);
            Assert.AreEqual(IGIC, factura.Suplidos[0].Importe);
            Assert.AreEqual(IGIC, factura.TotalSuplidos);
            Assert.AreEqual(1000M + IGIC, factura.ImporteTotal);
            Assert.AreEqual(2, factura.Lineas.Count, "En el detalle la línea del suplido se sigue viendo");
            Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento);
        }

        [TestMethod]
        public void Pdf_ProductoAl21YSuplido()
        {
            Factura factura = LeerFactura(Producto(1, 100M, 21, "G21"), Suplido(2, IGIC));

            Assert.AreEqual(1, factura.Totales.Count);
            Assert.AreEqual(21M, factura.Totales[0].ImporteIVA);
            Assert.AreEqual(121M + IGIC, factura.ImporteTotal);
        }

        [TestMethod]
        public void Pdf_SoloSuplidos_SinBasesYTotalIgualALosSuplidos()
        {
            Factura factura = LeerFactura(Suplido(1, IGIC));

            Assert.AreEqual(0, factura.Totales.Count, "Sin fila de base");
            Assert.AreEqual(1, factura.Suplidos.Count);
            Assert.AreEqual(IGIC, factura.ImporteTotal);
            Assert.AreEqual(Constantes.Facturas.TiposDocumento.FACTURA, factura.TipoDocumento, "Un total positivo sigue siendo factura, no rectificativa");
        }

        [TestMethod]
        public void Pdf_SinSuplidos_ElModeloNoCambiaNiUnCampo()
        {
            Func<string, LinPedidoVta[]> lineas = tipo => new[]
            {
                Producto(1, 100M, 21, tipo), Producto(2, 33.33M, 21, tipo, 0.052M), Texto(3), Producto(4, 50M, 10, tipo)
            };

            Factura sinTipo = LeerFactura(lineas(null));
            Factura conTipo = LeerFactura(lineas("G21"));

            Assert.IsNull(conTipo.Suplidos, "Nada nuevo en el documento");
            Assert.AreEqual(0M, conTipo.TotalSuplidos);
            Assert.AreEqual(JsonConvert.SerializeObject(sinTipo.Totales), JsonConvert.SerializeObject(conTipo.Totales));
            Assert.AreEqual(4, conTipo.Totales.Count, "21 %, 21 % + RE, 10 % y el 0 % del texto (base 0), como siempre");
            Assert.AreEqual(100M + 21M + 33.33M + 7M + 1.73M + 50M + 5M, conTipo.ImporteTotal);
            Assert.AreEqual(sinTipo.ImporteTotal, conTipo.ImporteTotal);
            Assert.AreEqual(4, conTipo.Lineas.Count);
        }

        [TestMethod]
        public void Pdf_SupConIva_SigueComoHoyEnLasBases()
        {
            Factura factura = LeerFactura(Suplido(1, 100M, iva: 21));

            Assert.IsNull(factura.Suplidos);
            Assert.AreEqual(1, factura.Totales.Count);
            Assert.AreEqual(121M, factura.ImporteTotal);
        }

        [TestMethod]
        public void Pdf_ConSuplidos_GeneraElDocumentoConSuBloque()
        {
            var generador = new GeneradorPdfFacturasQuestPdf();
            Factura sin = FacturaPdf(conSuplido: false);
            Factura con = FacturaPdf(conSuplido: true);
            Factura solo = FacturaPdf(conSuplido: true);
            solo.Totales = new List<TotalFactura>();
            solo.ImporteTotal = IGIC;

            byte[] pdfSin = generador.GenerarPdf(new List<Factura> { sin }).ReadAsByteArrayAsync().Result;
            byte[] pdfCon = generador.GenerarPdf(new List<Factura> { con }).ReadAsByteArrayAsync().Result;
            byte[] pdfSolo = generador.GenerarPdf(new List<Factura> { solo }).ReadAsByteArrayAsync().Result;

            Assert.AreEqual(0x25, pdfCon[0], "%PDF");
            Assert.AreEqual(0x25, pdfSolo[0], "%PDF");
            Assert.IsTrue(pdfCon.Length > pdfSin.Length, "El bloque de suplidos se incrusta en el PDF");
            StringAssert.Contains(GeneradorPdfFacturasQuestPdf.TITULO_SUPLIDOS, "no forman parte de la base imponible");
        }

        [TestMethod]
        public void Pdf_ConSuplidosYProntoPago_GeneraSinErrores()
        {
            Factura factura = FacturaPdf(conSuplido: true);
            factura.DescuentoPP = 0.02M;

            byte[] pdf = new GeneradorPdfFacturasQuestPdf().GenerarPdf(new List<Factura> { factura }).ReadAsByteArrayAsync().Result;

            Assert.AreEqual(0x25, pdf[0]);
        }

        private static Factura FacturaPdf(bool conSuplido)
        {
            var factura = new Factura
            {
                Cliente = "40736",
                NumeroFactura = "NV2600999",
                Fecha = new DateTime(2026, 12, 23),
                Serie = "NV",
                UrlLogo = "http://localhost/logo-inexistente.png", // la descarga falla en silencio
                TipoDocumento = "FACTURA",
                Direcciones = new List<DireccionFactura>
                {
                    new DireccionFactura { Tipo = "Empresa", Nombre = "Empresa", Direccion = "Calle 1", CodigoPostal = "28000", Poblacion = "Madrid", Provincia = "Madrid" },
                    new DireccionFactura { Tipo = "Fiscal", Nombre = "Organismo", Direccion = "Calle 2", CodigoPostal = "35008", Poblacion = "Las Palmas", Provincia = "Las Palmas" },
                    new DireccionFactura { Tipo = "Entrega", Nombre = "Organismo", Direccion = "Calle 2", CodigoPostal = "35008", Poblacion = "Las Palmas", Provincia = "Las Palmas" }
                },
                Lineas = new List<LineaFactura>
                {
                    new LineaFactura { Producto = "AP0001", Descripcion = "APARATO", Cantidad = 1, PrecioUnitario = 1000M, Importe = 1000M, Albaran = 1, FechaAlbaran = new DateTime(2026, 12, 22), Pedido = 900001 }
                },
                Totales = new List<TotalFactura> { new TotalFactura { BaseImponible = 1000M } },
                ImporteTotal = 1000M,
                Vencimientos = new List<VencimientoFactura>
                {
                    new VencimientoFactura { Importe = 1000M, Vencimiento = new DateTime(2027, 1, 22), FormaPago = "TRN", Iban = "ES00" }
                },
                Vendedores = new List<VendedorFactura>(),
                NotasAlPie = new List<NotaFactura>()
            };
            if (conSuplido)
            {
                factura.Lineas.Add(new LineaFactura { Producto = "44000004", Descripcion = "IGIC IMPORTACIÓN DUA 26ES0001", Cantidad = 1, PrecioUnitario = IGIC, Importe = IGIC, Albaran = 1, FechaAlbaran = new DateTime(2026, 12, 22), Pedido = 900001 });
                factura.Suplidos = new List<SuplidoFactura> { new SuplidoFactura { Descripcion = "IGIC IMPORTACIÓN DUA 26ES0001", Importe = IGIC } };
                factura.TotalSuplidos = IGIC;
                factura.ImporteTotal = 1000M + IGIC;
                factura.Vencimientos[0].Importe = factura.ImporteTotal;
            }
            return factura;
        }

        // ---------------------------------------------------------------- El aviso del Facturae

        [TestMethod]
        public void Facturae_ElAvisoDeVerifactuDiceLoQueHacenAhoraElPdfYVerifactu()
        {
            StringAssert.Contains(ConstructorModeloFacturae.AVISO_SUPLIDOS_VERIFACTU, "fuera de la base");
            StringAssert.Contains(ConstructorModeloFacturae.AVISO_SOLO_SUPLIDOS_VERIFACTU, "asesor");
        }
    }
}
