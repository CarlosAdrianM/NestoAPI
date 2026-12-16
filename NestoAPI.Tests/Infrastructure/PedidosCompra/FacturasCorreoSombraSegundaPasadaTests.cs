using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using System;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Facturas del buzón en sombra, segunda pasada (Carlos 16/12/26, 30 días de correos reales). El texto es el que saca el lector de PDF,
    /// RECORTADO y sin cuentas bancarias, teléfonos, correos ni nombres de personas; los NIF de los proveedores son inventados. Cada regla
    /// con su caso real y sus casos trampa.
    /// </summary>
    [TestClass]
    public class FacturasCorreoSombraSegundaPasadaTests
    {
        private const string NIF_NUEVA_VISION = "A78368255";

        private static DatosFacturasCorreo Datos()
        {
            var datos = new DatosFacturasCorreo();
            _ = datos.NifsPropios.Add(NIF_NUEVA_VISION);
            return datos;
        }

        private static ProveedorFacturaCorreo Ficha(string proveedor, string nombre, string nif = null, string web = null) =>
            new ProveedorFacturaCorreo { Empresa = "1", Proveedor = proveedor, Nombre = nombre, Nif = nif, Web = web };

        private static DocumentoRegistradoCorreo Registrada(string proveedor, string numero, string factura, decimal? total = null) =>
            new DocumentoRegistradoCorreo { Empresa = "1", Proveedor = proveedor, NumeroDocumentoProv = numero, Factura = factura, Total = total };

        private static CorreoCompras Correo(string remitente, string asunto, DateTime recibido) => new CorreoCompras
        {
            Id = "m1",
            MensajeId = "<m1@ejemplo.test>",
            Recibido = recibido,
            RemitenteDireccion = remitente,
            Asunto = asunto,
            Cuerpo = "Adjuntamos la factura.",
            TieneAdjuntos = true
        };

        private static AdjuntoFacturaCorreo Pdf(string nombre, string texto) => new AdjuntoFacturaCorreo
        {
            Nombre = nombre,
            Tipo = "application/pdf",
            Tamano = 60000,
            Huella = "h-" + nombre,
            EstadoPdf = EstadoPdfAdjunto.Leido,
            TextoPdf = texto
        };

        private static string Motivos(PropuestaFacturaCorreo p) => string.Join(" | ", p.Motivos);

        // ================================================================== 2 y 4. Importes: terna en la zona del IVA y pegados

        private const string TEXTO_MIRPLAY = @"Factura
Nº Factura
1/N/267873
Fecha
09/12/2026
CIF B00000101
N/2609473  -  03/12/2026 - 145915Nº Albaran - Fecha: Referencia:221048
VITUS - carro de peluquería 2,00 66,00 132,00
LIV - sillón de estética hidráulico 1,00 224,00 224,00
406,00
Transport Base Imponible
452,38
21 % IVA
95,00 547,38
28/02/2027 547,38 €
Total
€46,38
";

        [TestMethod]
        public void Mirplay_UnTotalQueNoCuadraNoGanaALaTernaDeLaZona()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_MIRPLAY, "Factura nº 1/N/267873", "Factura 1-N-267873.pdf", new DateTime(2026, 12, 9));

            Assert.AreEqual(452.38m, l.BaseImponible);
            Assert.AreEqual(95.00m, l.ImporteIva);
            Assert.AreEqual(547.38m, l.Total);
            Assert.IsFalse(l.ImportesNoCuadran);
        }

        private const string TEXTO_DDUUEETT = @"FACTURA
FC DVF26 -26004356 REF 220923 FECHA 17/11/2026 NIF ESA78368255
1,001690020051 BAZZ TABLE (51) 5,00% 48,00 45,60
1,00D000027 Transport 28,00 28,00
Subtotal:INCOTERMS: DAP 449,80
94,46
449,80
Total Oferta:Condición de Pago: Transferencia / 60 días
% IVA:
Total IVA:
Total:
21,00
544,26
Vencimientos: 16/01/2027 - 544,26EUR
CIF B00000102
";

        [TestMethod]
        public void Dduueett_ElTipoDebajoDeTotalNoEsElTotal()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_DDUUEETT, "Factura de clientes - 26004356", "Factura de clientes - 26004356.pdf");

            Assert.AreEqual("26004356", l.NumeroFactura);
            Assert.AreEqual(449.80m, l.BaseImponible);
            Assert.AreEqual(94.46m, l.ImporteIva);
            Assert.AreEqual(544.26m, l.Total);
        }

        private const string TEXTO_FAMA = @"NUEVA VISION, S.A.
Cliente: 2810407/12/26
CIF/NIF A78368255
Factura: FV26-08604 Fecha:
Código Descripción Cant.
XP8203975 PINZA DEPILAR 100 Unidad 2,50 250,00
XL22013 LAPIZ KAJAL 24 Unidad 1,04 24,96
07/02/27 514,13
424,90 0,00 424,90 89,23 0,00 514,13
TOTAL BRUTO FACTURA Y P.P.
BASE
IMPONIBLE % IVA % RE TOTAL EUROS21 0
CIF B00000103
";

        [TestMethod]
        public void FamaFabre_TipoSinPorcentaje_YFechaPegadaAlCliente()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_FAMA, "Factura Nº FV26-08604", "FV26-08604.pdf", new DateTime(2026, 12, 7));

            Assert.AreEqual("FV26-08604", l.NumeroFactura);
            Assert.AreEqual(424.90m, l.BaseImponible);
            Assert.AreEqual(89.23m, l.ImporteIva);
            Assert.AreEqual(514.13m, l.Total);
            Assert.AreEqual(new DateTime(2026, 12, 7), l.Fecha);
        }

        private const string TEXTO_DARDALO = @"FECHA
CLIENTE FACTURA
TOTAL A PAGARIMPUESTO BASE IMPONIBLE %I.V.A. IMPORTE IVA %R.E. IMPORTE R.E. TOTAL A PAGARDTO.
FACTURA 26-09490
Albarán Nº: 26-16645 Fecha: 03-12-26
01000370 SUPERMAX CAJA 6X1L. 6 44,40 30 186,48
225,64186,48 21 39,16 0 0
225,64
CIF B00000104
";

        [TestMethod]
        public void Dardalo_ImportesPegados_YTipoSinPorcentaje()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_DARDALO, "Factura 26-09490", "Factura 26-09490.pdf", new DateTime(2026, 12, 4));

            Assert.AreEqual(186.48m, l.BaseImponible);
            Assert.AreEqual(39.16m, l.ImporteIva);
            Assert.AreEqual(225.64m, l.Total);
        }

        [TestMethod]
        public void Serigofer_YLashes_BaseYTipoPegados_TotalLineasAbajo()
        {
            const string serigofer = @"NÚMERO PÁGINA FECHA
TIPO IMPORTE BASE I.V.A.
TOTAL:
FACTURA
1-000411 1 20/11/2026
Tubo 50 ml. 2.950,00 0,6108 1.801,86
Tubo 200 ml. 251,00 1,2893 323,61
3.230,97 3.230,9721,00 678,50
5,20
3.909,47
20/11/2026 3.909,47
";
            const string lashes = @"DOCUMENTO NÚMERO PÁGINA FECHA
TIPO IMPORTE DESCUENTO PRONTO PAGO PORTES FINANCIACIÓN BASE I.V.A. R.E.
TOTAL:
Factura
1 000273 1 11/12/2026
Parches (10 unidades) 24,00 5,40 129,60 50,00 64,80
114,38 114,3821,00 24,02
10,00
4,00
138,40
";
            FacturaCorreoLeida s = ReglaFacturaCorreo.Leer(serigofer, "FACTURA 000411", "Factura 1-000411.pdf", new DateTime(2026, 11, 20));
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(lashes, "FACTURAS", "Factura 1-000273.pdf", new DateTime(2026, 12, 11));

            Assert.AreEqual(3909.47m, s.Total);
            Assert.AreEqual(3230.97m, s.BaseImponible);
            Assert.AreEqual(678.50m, s.ImporteIva);
            Assert.AreEqual(138.40m, l.Total);
            Assert.AreEqual(114.38m, l.BaseImponible);
        }

        [TestMethod]
        public void ImportesPegados_SeSeparan_PreciosDeCuatroDecimalesNo()
        {
            Assert.AreEqual("225,64 186,48 21", ReglaFacturaCorreo.SepararImportesPegados("225,64186,48 21"));
            Assert.AreEqual("3.230,97 21,00", ReglaFacturaCorreo.SepararImportesPegados("3.230,9721,00"));
            Assert.AreEqual("6,950 233,5230", ReglaFacturaCorreo.SepararImportesPegados("6,950 233,5230"));
            Assert.AreEqual("0,2598 504,53", ReglaFacturaCorreo.SepararImportesPegados("0,2598 504,53"));
        }

        [TestMethod]
        public void Trampa_ZonaSinLaPalabraIva_NoEsUnaTerna()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: Z-12345\nProducto uno 100,00\nDescuento 21,00\nProducto dos 21,00\nImporte 121,00\n");

            Assert.IsNull(l.Total);
            Assert.IsNull(l.BaseImponible);
        }

        [TestMethod]
        public void Trampa_ImportesDeUnaLineaDeProductoSinTipo_NoSonUnaTerna()
        {
            Assert.IsNull(ReglaFacturaCorreo.BuscarTernaZona("Producto 1 100,00 21,00 121,00\n"));
        }

        [TestMethod]
        public void Trampa_EtiquetaConUnTotalMayor_SigueMandando()
        {
            // Un recargo: la etiqueta da más que la terna y no se sustituye por ella
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: R-55555\nBase 100,00 21 % IVA 21,00\nRecargo 5,20\nTotal factura 126,20\n");

            Assert.AreEqual(126.20m, l.Total);
            Assert.IsFalse(l.ImportesPorColumnas);
        }

        [TestMethod]
        public void LaTernaGanaSiLaEtiquetaDaUnImporteQueNoPuedeSerElTotal()
        {
            var terna = new ReglaFacturaCorreo.TernaIva { Base = 452.38m, Tipo = 21, Cuota = 95.00m };

            Assert.IsTrue(ReglaFacturaCorreo.TernaGanaALasEtiquetas(terna, new[] { 46.38m }));
            Assert.IsTrue(ReglaFacturaCorreo.TernaGanaALasEtiquetas(terna, new[] { 21m }));
            Assert.IsTrue(ReglaFacturaCorreo.TernaGanaALasEtiquetas(terna, new[] { 452.38m }));
            Assert.IsTrue(ReglaFacturaCorreo.TernaGanaALasEtiquetas(terna, new[] { 46.38m, 547.38m }));
            Assert.IsFalse(ReglaFacturaCorreo.TernaGanaALasEtiquetas(terna, new[] { 600.00m }));
        }

        // ================================================================== 3. La fecha de la factura

        private const string TEXTO_POSTQUAM = @"Importe Vto.Fecha Vto.
25/12/2026 161,97
Bruto FRA. B. IMPONIB. % IVA Total IVA TOTAL FACTURA
133,86 21 28,11 161,97
Nº factura
FVC26-055114
Fecha 18. noviembre 2026
CIF B00000105
";

        [TestMethod]
        public void Postquam_NoTomaElVencimiento_SinoLaFechaDeLaFactura()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_POSTQUAM, "Factura FVC26-055114", "Ventas Factura FVC26-055114.pdf", new DateTime(2026, 11, 18, 10, 0, 0));

            Assert.AreEqual(new DateTime(2026, 11, 18), l.Fecha);
        }

        [TestMethod]
        public void Fechas_FormatosNuevos()
        {
            DateTime correo = new DateTime(2026, 12, 10);
            Assert.AreEqual(new DateTime(2026, 11, 18), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 18 / Noviembre / 2026\n", null, null, correo).Fecha);
            Assert.AreEqual(new DateTime(2026, 12, 7), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 07/12/26\n", null, null, correo).Fecha);
            Assert.AreEqual(new DateTime(2026, 12, 4), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 04-12-2026\n", null, null, correo).Fecha);
            Assert.AreEqual(new DateTime(2026, 11, 23), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 23 de Noviembre de 2026\n", null, null, correo).Fecha);
        }

        [TestMethod]
        public void Trampa_SoloUnVencimientoPosteriorAlCorreo_SinFecha()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nVencimiento 25/12/2026\n", null, null, new DateTime(2026, 11, 18));

            Assert.IsNull(l.Fecha);
        }

        [TestMethod]
        public void Trampa_FechaEtiquetadaPosteriorAlCorreo_NoVale_UnDiaDeMargenSi()
        {
            Assert.IsNull(ReglaFacturaCorreo.Leer("FACTURA\nFecha: 20/12/2026\n", null, null, new DateTime(2026, 12, 15)).Fecha);
            Assert.AreEqual(new DateTime(2026, 12, 16), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 16/12/2026\n", null, null, new DateTime(2026, 12, 15)).Fecha);
        }

        [TestMethod]
        public void SinLaFechaDelCorreo_ComoAntes()
        {
            // Sin la fecha del correo no se descarta ninguna (las llamadas antiguas a Leer siguen igual)
            Assert.AreEqual(new DateTime(2026, 12, 20), ReglaFacturaCorreo.Leer("FACTURA\nFecha: 20/12/2026\n").Fecha);
        }

        // ================================================================== 5. Números

        [TestMethod]
        public void Lashbrow_NumeroConEspaciosAlrededorDeLaBarra_NoSoloElAnio()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA  2026 / 289\nBase 1.902,56 21% 399,54\nTOTAL 2.302,10\n",
                "Factura 2026/289 de 02/12/2026", "Factura 2026289.pdf");

            Assert.AreEqual("2026/289", l.NumeroFactura);
        }

        [TestMethod]
        public void Albiline_FacConEspacios()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNúm: FAC - 949\nFecha: 23 de Noviembre de 2026\n", "fac", "FV-FAC-2026-949.pdf");

            Assert.AreEqual("FAC-949", l.NumeroFactura);
        }

        [TestMethod]
        public void Iberocel_TramoDelNombreDelFichero()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("MADRID NÚMERO FECHA CLIENTE PÁG\nA/2606297 16/11/2026 5778 1\nFACTURA\n",
                "Adjuntamos factura de su ultimo pedido", "FAC-A-2606297-17030720.pdf");

            Assert.AreEqual("A/2606297", l.NumeroFactura);
            Assert.AreEqual("Fichero", l.OrigenNumero);
        }

        [TestMethod]
        public void TramosDeUnCodigo()
        {
            CollectionAssert.AreEqual(new[] { "FAC-A-2606297", "FAC-A", "A-2606297", "FAC", "A", "2606297" },
                ReglaFacturaCorreo.Tramos("FAC-A-2606297").ToArray());
            CollectionAssert.AreEqual(new[] { "F1260765" }, ReglaFacturaCorreo.Tramos("F1260765").ToArray());
        }

        [TestMethod]
        public void Trampa_ElNumeroNoSeTragaLaFechaDeDetras()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: 26-00123 - 15/12/2026\n");

            Assert.AreEqual("26-00123", l.NumeroFactura);
        }

        // ================================================================== 6. Proforma citada como origen

        [TestMethod]
        public void Lashbrow_CitaLaProformaDeOrigen_EsFactura()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA  2026 / 276\nDOCUMENTO ORIGEN\nProforma 2026/162 de 18/11/2026.\n2 19,31 38,62 PEEL 30 ML\n",
                "Factura 2026/276 de 18/11/2026", "Factura 2026276.pdf");

            Assert.AreEqual(ReglaFacturaCorreo.TIPO_FACTURA, l.TipoDocumento);
            Assert.AreEqual("2026/276", l.NumeroFactura);
        }

        [TestMethod]
        public void Trampa_UnaProformaDeVerdadSigueSiendoProforma()
        {
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_PROFORMA, ReglaFacturaCorreo.Leer("FACTURA PROFORMA\nNº 77\nTotal 10,00\n").TipoDocumento);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_PROFORMA, ReglaFacturaCorreo.Leer("PROFORMA Nº 2026/162\nTotal 10,00\n").TipoDocumento);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_PROFORMA, ReglaFacturaCorreo.TipoPorPalabras("Proforma 2026/162"));
        }

        // ================================================================== 8. Ruido: avisos de pago y pedidos

        [TestMethod]
        public void AvisoDePago_NoEsFactura()
        {
            CorreoCompras correo = Correo("no-reply@proveedor.test", "Aviso de pago", new DateTime(2026, 11, 28));
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(correo, Pdf("Payments.PDF",
                "Detallamos a continuación la relación de facturas con vencimiento en los próximos días:\nNr. Factura Vencimiento EURFecha\n26003735 222,2801/12/202602/10/2026\n"), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_AVISO_PAGO, p.TipoDocumento);
        }

        [TestMethod]
        public void PedidoDelProveedor_PorElNombreDelFichero_NoEsFactura()
        {
            CorreoCompras correo = Correo("pedidos@proveedor.test", "NUEVA VISION - Pedido número 2026/009124", new DateTime(2026, 12, 1));
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(correo, Pdf("Pedido_2026009124_NUEVAVISIONSA.pdf",
                "LÍQUIDO ACTIVADOR 3% 50 ML\nBase Imponible Tipo Importe IVA TOTAL\nFecha Número Página\nPedido cliente:\nPEDIDO\n"), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_PEDIDO, p.TipoDocumento);
        }

        [TestMethod]
        public void Trampa_FacturaQueMencionaElPedido_SigueSiendoFactura()
        {
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_FACTURA, ReglaFacturaCorreo.TipoPorNombre("Factura pedido 2026-124.pdf"));
            Assert.IsNull(ReglaFacturaCorreo.TipoPorNombre("Pedidos.pdf"));
        }

        // ================================================================== 9. Abonos en negativo

        [TestMethod]
        public void NotaDeAbono_ImportesEnNegativo()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("Nota abono venta\nNº: REC26-0037\nBase imponible 6,00\nIVA 21% 1,26\nTotal 7,26\n", "Abono", "REC26-0037.pdf");

            Assert.AreEqual(ReglaFacturaCorreo.TIPO_RECTIFICATIVA, l.TipoDocumento);
            Assert.AreEqual(-7.26m, l.Total);
            Assert.AreEqual(-6.00m, l.BaseImponible);
            Assert.AreEqual(-1.26m, l.ImporteIva);
            Assert.IsTrue(l.TituloAbono);
        }

        [TestMethod]
        public void Trampa_FacturaQueCitaUnAbono_SigueEnPositivo()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: F-12345\nSegún abono nº 12\nBase imponible 6,00\nIVA 21% 1,26\nTotal 7,26\n");

            Assert.AreEqual(7.26m, l.Total);
            Assert.IsFalse(l.TituloAbono);
        }

        [TestMethod]
        public void Trampa_AbonoYaEnNegativo_NoSeDaLaVuelta()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA RECTIFICATIVA\nNº factura: R-12345\nBase imponible -6,00\nIVA 21% -1,26\nTotal -7,26\n");

            Assert.AreEqual(-7.26m, l.Total);
        }

        // ================================================================== 1. Registrada con un número fiable = Segura

        private const string TEXTO_SIN_TOTAL = "FACTURA\nNº factura: 26-09490\nFecha: 04/12/2026\nCIF B00000104\n";

        private static DatosFacturasCorreo DatosDardalo(decimal? totalRegistrado)
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("1039", "DARDALO", null, "www.dardalo.test"));
            datos.Registrados.Add(Registrada("1039", "26-09490", "89087", totalRegistrado));
            return datos;
        }

        [TestMethod]
        public void Registrada_ProveedorPorElDominio_SinTotal_Segura()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@dardalo.test", "Factura 26-09490", new DateTime(2026, 12, 4)),
                Pdf("Factura 26-09490.pdf", TEXTO_SIN_TOTAL), DatosDardalo(225.64m));

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual("89087", p.FacturaRegistrada);
            StringAssert.Contains(Motivos(p), "ya está registrado como factura de este proveedor");
        }

        [TestMethod]
        public void Registrada_ConUnTotalQueNoEsElRegistrado_Probable()
        {
            string texto = TEXTO_SIN_TOTAL + "Base imponible 100,00\nIVA 21% 21,00\nTotal 121,00\n";
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@dardalo.test", "Factura 26-09490", new DateTime(2026, 12, 4)),
                Pdf("Factura 26-09490.pdf", texto), DatosDardalo(225.64m));

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            StringAssert.Contains(Motivos(p), "no es el de la factura registrada (225,64");
        }

        [TestMethod]
        public void Registrada_ConElTotalRegistrado_SeDice()
        {
            string texto = TEXTO_SIN_TOTAL + "Base imponible 186,48\nIVA 21% 39,16\nTotal 225,64\n";
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@dardalo.test", "Factura 26-09490", new DateTime(2026, 12, 4)),
                Pdf("Factura 26-09490.pdf", texto), DatosDardalo(225.64m));

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            StringAssert.Contains(Motivos(p), "coincide con el de la factura registrada");
        }

        [TestMethod]
        public void Trampa_NumeroCorto_NoBastaParaDarlaPorRegistrada()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("1479", "PROVEEDOR", null, "www.proveedor.test"));
            datos.Registrados.Add(Registrada("1479", "949", "89100"));
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("admin@proveedor.test", "Factura 949", new DateTime(2026, 11, 23)),
                Pdf("Factura 949.pdf", "FACTURA\nNº factura: 949\n"), datos);

            Assert.AreNotEqual(CertezaFacturaCorreo.Segura, p.Certeza);
            StringAssert.Contains(Motivos(p), "menos de 4 cifras significativas");
        }

        [TestMethod]
        public void Trampa_NumerosQueNoSonFiables()
        {
            DatosFacturasCorreo datos = Datos();
            datos.PedidosPendientes.Add(new PedidoPendienteFacturarCorreo { Empresa = "1", Proveedor = "9", Pedido = 221048, Total = 10 });

            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("2026", "", datos), "es un año");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("000411", "", datos), "cifras significativas");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("15/12/2026", "", datos), "fecha");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("28110", "28110 ALGETE", datos), "código postal");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("912345678", "", datos), "teléfono");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("A78368255", "", datos), "nuestro NIF");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("221048", "", datos), "nuestros pedidos");
            StringAssert.Contains(ReglaFacturaCorreo.MotivoNumeroNoFiable("221050", "Referencia: 221050", datos), "nuestros pedidos");
            Assert.IsNull(ReglaFacturaCorreo.MotivoNumeroNoFiable("26-09490", "", datos));
            Assert.IsNull(ReglaFacturaCorreo.MotivoNumeroNoFiable("FV26-08604", "", datos));
            Assert.IsNull(ReglaFacturaCorreo.MotivoNumeroNoFiable("2026/289", "", datos));
        }

        [TestMethod]
        public void Trampa_RegistradaDeOtroProveedor_NoEsSegura()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("1039", "DARDALO", null, "www.dardalo.test"));
            datos.Registrados.Add(Registrada("777", "26-09490", "89087", 225.64m));
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@dardalo.test", "Factura 26-09490", new DateTime(2026, 12, 4)),
                Pdf("Factura 26-09490.pdf", TEXTO_SIN_TOTAL), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza);
            Assert.IsNull(p.FacturaRegistrada);
        }

        // ================================================================== 7. XML del mismo correo que su PDF

        private static AdjuntoFacturaCorreo Xml(string nombre) =>
            new AdjuntoFacturaCorreo { Nombre = nombre, Tipo = "application/xml", Tamano = 9000, Huella = "x-" + nombre };

        [TestMethod]
        public void XmlDeLaMismaFacturaQueElPdf_EsLaCopiaElectronica()
        {
            CorreoCompras correo = Correo("facturas@weelko.test", "Factura FV-2026-01234", new DateTime(2026, 12, 2));
            var propuestas = ReglaFacturaCorreo.Decidir(correo, new[]
            {
                Pdf("FV-2026-01234.pdf", "FACTURA\nNº factura: FV-2026-01234\nBase imponible 100,00\nIVA 21% 21,00\nTotal 121,00\n"),
                Xml("FV-2026-01234_ubl_bis3.xml")
            }, Datos());

            PropuestaFacturaCorreo xml = propuestas.Single(x => x.NombreAdjunto.EndsWith(".xml", StringComparison.Ordinal));
            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, xml.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_XML, xml.TipoDocumento);
            StringAssert.Contains(Motivos(xml), "copia electrónica");
        }

        [TestMethod]
        public void Trampa_XmlSolo_OConOtroNumero_SigueDudosa()
        {
            CorreoCompras correo = Correo("facturas@weelko.test", "Factura", new DateTime(2026, 12, 2));
            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, ReglaFacturaCorreo.Decidir(correo, new[] { Xml("FV-2026-01234_ubl_bis3.xml") }, Datos()).Single().Certeza);

            var propuestas = ReglaFacturaCorreo.Decidir(correo, new[]
            {
                Pdf("FV-2026-01234.pdf", "FACTURA\nNº factura: FV-2026-01234\nTotal 121,00\n"),
                Xml("FV-2026-09999_ubl_bis3.xml")
            }, Datos());
            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, propuestas.Single(x => x.NombreAdjunto.EndsWith(".xml", StringComparison.Ordinal)).Certeza);
        }

        // ================================================================== La consulta

        [TestMethod]
        public void ConsultaDeRegistradas_TraeElTotalDelExtractoDelProveedor()
        {
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "dbo.ExtractoProveedor");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "e.TipoApunte = '1'");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "e.[NºDocumento] = f.[Número]");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "AS Total");
        }
    }
}
