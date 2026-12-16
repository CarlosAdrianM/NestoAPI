using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Facturas del buzón en sombra (Carlos 16/12/26): siete facturas reales que no salían «Segura» o «Probable». El texto es el que saca el
    /// lector de PDF, RECORTADO y sin cuentas bancarias, teléfonos ni correos de personas. La situación de la base de datos (fichas, contactos,
    /// facturas registradas y pedidos pendientes) está simulada con lo que había ese día. Y los casos trampa de cada regla nueva.
    /// </summary>
    [TestClass]
    public class FacturasCorreoSombraFacturasRealesTests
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

        private static ContactoProveedorFacturaCorreo Contacto(string proveedor, string correo) =>
            new ContactoProveedorFacturaCorreo { Empresa = "1", Proveedor = proveedor, Correo = correo };

        private static PedidoPendienteFacturarCorreo Pendiente(string proveedor, int pedido, decimal total) =>
            new PedidoPendienteFacturarCorreo { Empresa = "1", Proveedor = proveedor, Pedido = pedido, Total = total, BaseImponible = Math.Round(total / 1.21m, 2) };

        private static DocumentoRegistradoCorreo Registrada(string proveedor, string numero, string factura) =>
            new DocumentoRegistradoCorreo { Empresa = "1", Proveedor = proveedor, NumeroDocumentoProv = numero, Factura = factura };

        private static CorreoCompras Correo(string remitente, string asunto) => new CorreoCompras
        {
            Id = "m1",
            MensajeId = "<m1@ejemplo.test>",
            Recibido = new DateTime(2026, 12, 15, 9, 0, 0),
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

        // ------------------------------------------------------------------ 1. Uniuso (362): número del fichero, fecha pegada a su etiqueta

        private const string TEXTO_UNIUSO = @"Avenida de Madrid, 42
28750  San Agustín de Guadalix  ( Madrid )
www.uniuso.com
CIF:  B84297308
Nº Factura:
11/12/2026Fecha:
26-109788
Nueva Visión, S.A.
c/ Río Tiétar, 11 nave 22
28110     Algete
Factura
Página: 1
Cliente:
CIF/NIF:  A78368255
Num. Cliente: 1138
Inversiones Blanco Paris S.L.
Referencia Descripción Cantidad Precio €/Ud. % dto. Importe €
11/12/202626/113994Albarán: 220671
08/02/100 400Pantalón presoterápia pp. 30 grs., BLANCO, única (XL) 0,3990 159,60 0,00
11/12/202626/113995Albarán: 220944
08/02/100 800Pantalón presoterápia pp. 30 grs., BLANCO, única (XL) 0,3990 319,20 0,00
R.E.Base I.V.A.Descuento Pronto Pago Rec.FinancieroImporte % IVA
478,80 478,80 21,00 100,55
Observaciones:
579,35TOTAL €:
Forma de Pago: Confirming Bancario 60 DIAS
Vencimientos        / Importe
28/02/2027 579,35";

        [TestMethod]
        public void Uniuso_NumeroDelFichero_ImportesPorColumnas_YaRegistrada_Segura()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("362", "INVERSIONES BLANCO PARIS, S.L.", "B84297308", "www.uniuso.com"));
            datos.Contactos.Add(Contacto("362", "facturacion@uniuso.com"));
            datos.Registrados.Add(Registrada("362", "26-109788", "89206"));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturacion@uniuso.com", "Factura Elec. Inversiones Blanco Paris S.L."),
                Pdf("11122026_26-109788_S.pdf", TEXTO_UNIUSO), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual("362", p.Proveedor);
            Assert.AreEqual("Nif+Correo", p.PorQueProveedor);
            Assert.AreEqual("26-109788", p.NumeroFactura, "El «11122026» del fichero es una fecha: no es el número.");
            Assert.AreEqual(new DateTime(2026, 12, 11), p.Fecha);
            Assert.AreEqual(478.80m, p.BaseImponible);
            Assert.AreEqual(100.55m, p.ImporteIva);
            Assert.AreEqual(579.35m, p.Total);
            Assert.AreEqual("89206", p.FacturaRegistrada);
        }

        // ------------------------------------------------------------------ 2. Maystar (65): número del asunto, total detrás de la etiqueta

        private const string TEXTO_MAYSTAR = @"Factura de Venta
FAC-00126-03408
14/12/2026
128013
221176
Factura de Venta
Fecha
Código cliente
Nº IVA intracomunitario
Referencia
NIF A78368255
NUEVA VISION, S.A.
28110 ALGETE
Artículo Descripción Cantidad P.Bruto Desc.1 Desc.2 P.Neto Importe
ENV-00126-03447 14/12/2026Entrega Fecha
3010306001 LATA STARPIL NATURAL 500ML D93 Un 10,49 62,96% 3,89 93,25 24
3010214001 CERA STARPIL ROSA 4AB Un 15,19 53,10% 5,00% 6,77 81,21 12
3050531003 STARSUN FACIAL SPF 50+ DAILY
PROTECTION 50ML
Un 9,06 50,00% 4,53 217,44 48
4050516002 SYNERGY LIFT MUESTRA SERUM 2 ml Un 0,55 100,00% 25
1.769,89Importe líneas EUR
IVA Normal 21,00 % 371,68 1.769,89
2.141,57Total EUR
Transferencias EUR 2.141,5730/03/2027
Vencimientos
MAYSTAR, S.L. · CIF: ES B59412080 · ENV/2023/000024234 · Reg.Merc. Tarragona, Tomo 1192, Folio 153, Hoja T-11075
· info@maystar.es · maystar.com";

        private static DatosFacturasCorreo DatosMaystar()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("65", "MAYSTAR, S.L.", "B59412080", "maystar.com"));
            datos.Contactos.Add(Contacto("65", "facturacion@maystar.es"));
            return datos;
        }

        [TestMethod]
        public void Maystar_NumeroDelAsunto_ImportesPorColumnas_YaRegistrada_Segura()
        {
            DatosFacturasCorreo datos = DatosMaystar();
            datos.Registrados.Add(Registrada("65", "FAC-00126-03408", "89212"));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturacion@maystar.es", "FACTURA FAC-00126-03408"),
                Pdf("jobrpt_ZMAFV-MAIL_42211.pdf", TEXTO_MAYSTAR), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual("65", p.Proveedor);
            Assert.AreEqual("FAC-00126-03408", p.NumeroFactura);
            Assert.AreEqual(new DateTime(2026, 12, 14), p.Fecha);
            Assert.AreEqual(1769.89m, p.BaseImponible);
            Assert.AreEqual(371.68m, p.ImporteIva, "El «21,00» de «IVA Normal 21,00 %» es el tipo, no la cuota.");
            Assert.AreEqual(2141.57m, p.Total);
            Assert.AreEqual("89212", p.FacturaRegistrada);
        }

        [TestMethod]
        public void Maystar_SinRegistrar_ElPedidoCitadoDesempataEntreDosQueCuadran()
        {
            DatosFacturasCorreo datos = DatosMaystar();
            datos.PedidosPendientes.Add(Pendiente("65", 221176, 2141.57m));
            datos.PedidosPendientes.Add(Pendiente("65", 221200, 2141.57m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturacion@maystar.es", "FACTURA FAC-00126-03408"),
                Pdf("jobrpt_ZMAFV-MAIL_42211.pdf", TEXTO_MAYSTAR), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual(221176, p.PedidoCompra);
            Assert.AreEqual(0, p.Candidatos.Count);
        }

        // ------------------------------------------------------------------ 3. Cosmética Cabinas (1087): número del asunto, sin pedido que cuadre

        private const string TEXTO_CABINAS = @"Nº Descripcion Cantidad Unidad
de
medida
Precio
unitario
% Dto. Importe
R2601 CANNABI7 CREMA RICA 7 BENEFICIOS AC. CANNABI
50 ML 00/620956
6 UDS 12,28 73,68
R8024N GEL LIMPIADOR EXFOLIANTE  100 ML 2 UDS 5,50 11,00
R3301M MULTIVIT GLOW  CREMA RICA 2 ML 100 UDS 0,20 100,00 0,00
PACK2673 PACK NAVIDAD 2026 HI-LURONIC CREMA (R7000-
R7002-R8024NA)
3 UDS 16,40 49,20
Importe
línea
Imp. dto.
P.P.
Base IVA % IVA Importe IVA % RE Importe REImporte
descuento
factura
Total(€) : 309,86
256,08 256,08 21,00 53,78
Importe VencimientoFecha Vencimiento
309,861 14/03/27
Transferencia (nacional) 90 díasForma de pago
COSMETICA CABINAS S.L.
AVENIDA DE ALICANTE 13
03820 COCENTAINA
CIF/NIF: B61090114
Nº Factura Cliente Fecha registro
NAC26-00527 2396 14/12/26
Ventas - Factura
Página 1 de 1
NUEVA VISION, S.A.
28110 ALGETE
CIF/NIF: A78368255
Web: www.ainhoacosmetics.com";

        [TestMethod]
        public void Cabinas_NumeroDelAsunto_PedidoQueNoCuadra_Probable()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("1087", "COSMETICA CABINAS, S.L.", "B61090114", "www.ainhoacosmetics.com"));
            datos.PedidosPendientes.Add(Pendiente("1087", 221170, 377.71m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("pedidos@ainhoacosmetics.com", "COSMETICA CABINAS S.L. - Factura venta NAC26-00527"),
                Pdf("Factura venta NAC26-00527.pdf", TEXTO_CABINAS), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual("1087", p.Proveedor);
            Assert.AreEqual("NAC26-00527", p.NumeroFactura);
            Assert.AreEqual(256.08m, p.BaseImponible);
            Assert.AreEqual(53.78m, p.ImporteIva);
            Assert.AreEqual(309.86m, p.Total);
            Assert.IsNull(p.PedidoCompra);
        }

        // ------------------------------------------------------------------ 4. Perfect Beauty (689): decimales con punto, número pegado a la fecha,
        // dominio en dos fichas

        private const string TEXTO_PERFECT_BEAUTY = @" 25%
25%          86.40
8.50
CREMA ACTIVADORA 100 ML APRAISE
PORTES
2026/00775114/12/2026  1
Fecha Número Página
APEST014258
PORTES
48.00
36.00
Descripción artículo Cantidad Precio Dto. Importe
Albarán:
Forma de Pago: 140 - CONFIMING A 30 DIAS
Vencimiento(s): 396.34 > 30/01/2027
FACTURA
Agente: INTEGRACION NUEVA VISION, S.A
28119 ALGETE  MADRID
CIF/DNI: A78368255
ORIGINAL
396.34 €
Base Imponible Tipo Importe IVA. Rec. Importe Recargo TOTAL
327.55 21.00%        68.79
327.55
2026/009296Pedido:
Dto. P.P. Importe P.P. Gast.Fin. Importe Gas.Fin.Total
2026/008111 14/12/2026
NET WEIGHT:      7.38 KG
CIF LORCA (MU)
PERFECT BEAUTY S.L. es responsable de tratamiento de los datos suministrados con fines de administración interna.
2026/009296Subtotal pedido:         327.55€";

        private static DatosFacturasCorreo DatosPerfectBeauty()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("689", "PERFECT BEAUTY, S.L.", "B30000000", "www.perfectbeauty.es"));
            datos.Proveedores.Add(Ficha("72", "ITALORCA, S.L.", "B30000001"));
            datos.Contactos.Add(Contacto("72", "comercial@perfectbeauty.es"));
            datos.PedidosPendientes.Add(Pendiente("689", 221085, 386.05m));
            return datos;
        }

        [TestMethod]
        public void PerfectBeauty_DominioEnDosFichas_DesempataElNombre_DecimalesConPunto_Probable()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(
                Correo("facturas@perfectbeauty.es", "Factura número 2026/007751 de PERFECT BEAUTY, S.L."),
                Pdf("Factura_2026007751_NUEVAVISIONSA.pdf", TEXTO_PERFECT_BEAUTY), DatosPerfectBeauty());

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual("689", p.Proveedor);
            Assert.AreEqual("Dominio+Nombre", p.PorQueProveedor);
            Assert.AreEqual("2026/007751", p.NumeroFactura);
            Assert.AreEqual(new DateTime(2026, 12, 14), p.Fecha);
            Assert.AreEqual(327.55m, p.BaseImponible);
            Assert.AreEqual(68.79m, p.ImporteIva);
            Assert.AreEqual(396.34m, p.Total);
            Assert.IsNull(p.PedidoCompra, "El 221085 (386,05) no cuadra: la diferencia son portes.");
        }

        [TestMethod]
        public void Trampa_DominioEnDosFichasSinNombreEnElDocumento_Dudosa()
        {
            string sinNombre = TEXTO_PERFECT_BEAUTY.Replace("PERFECT BEAUTY S.L.", "LA EMPRESA");

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@perfectbeauty.es", "Factura número 2026/007751"),
                Pdf("Factura_2026007751_NUEVAVISIONSA.pdf", sinNombre), DatosPerfectBeauty());

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza, Motivos(p));
            Assert.IsNull(p.Proveedor);
            Assert.IsTrue(p.Motivos.Any(m => m.Contains("varios proveedores")));
        }

        // ------------------------------------------------------------------ 5. Santex (1280): cita el albarán antes que «FACTURA», NIF con guion

        private const string TEXTO_SANTEX = @"SANTEX
2000 Internacional S.L. N.I.F. B-61905519 - Reg. Merc. Barcelona - Tomo 31.563 - Folio 26 - Sección. Gral. - Hoja B
193975 - Inscrip. 1ª
Albarán SC/162780 de fecha 02/12/2026
PC / 112269 - Pedido Cliente 221046
GD10NB VINILO S/POLVO TRANSP. SANTEX AQL 1.5 T/S 1000u. 2,00 14,49 28,98
2 - PP5918 : 01/07/2031
GD20NB NITRILO NITRIFLEX BLACK AQL 1.5 T/S 1000u. 8,00 26,49 211,92
8 - PP5930 : 01/09/2031
GD20NC NITRILO NITRIFLEX BLACK AQL 1.5 T/M 1000u. 5,00 26,49 132,45
GD20RC NITRILO NITRIFLEX ROSE AQL 1.5 T/M 1000u. 6,00 28,99 173,94
GD20MB NITRILO NITRIFLEX MAGENTA AQL 1.5 T/S 1000u. 2,00 28,99 57,98
Condiciones de pago :
28/02/2027 732,38
CONFIRMING A 60 DIAS
Fecha Vtos. Importe EURO
605,27 21,00 127,11 732,38
Base Imponible % Cuota I.V.A. % Cuota R.E. TOTAL FACTURA
Copia Página
1 1/1
SUMA TOTAL
605,27
Precio válido salvo circunstancias excepcionales del mercado.
NUEVA VISION, S.A.
28119 ALGETE
Fecha Número Factura
04/12/2026 FA-151997
Código Cliente C.I.F.
005057 A78368255
Artículo Descripción Unidades Precio DTO. Total EURO
www.santex.es
FACTURA";

        private static DatosFacturasCorreo DatosSantex()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("1280", "2000 INTERNACIONAL, S.L.", "B61905519", "www.santex.es"));
            datos.Contactos.Add(Contacto("1280", "info@santex.es"));
            return datos;
        }

        [TestMethod]
        public void Santex_CitaElAlbaranAntesQueFactura_EsFactura_YaRegistrada_Segura()
        {
            DatosFacturasCorreo datos = DatosSantex();
            // Registrada sin el guion: casa igual
            datos.Registrados.Add(Registrada("1280", "FA151997", "89205"));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("info@santex.es", "Factura SANTEX"),
                Pdf("FAC_FA151997.pdf", TEXTO_SANTEX), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_FACTURA, p.TipoDocumento);
            Assert.AreEqual("1280", p.Proveedor);
            Assert.AreEqual("Nif+Correo", p.PorQueProveedor, "El NIF «B-61905519» lleva guion.");
            Assert.AreEqual("FA-151997", p.NumeroFactura);
            Assert.AreEqual(new DateTime(2026, 12, 4), p.Fecha, "La del número, no la del albarán (02/12).");
            Assert.AreEqual(605.27m, p.BaseImponible);
            Assert.AreEqual(127.11m, p.ImporteIva);
            Assert.AreEqual(732.38m, p.Total, "«SUMA TOTAL 605,27» es la base.");
            Assert.AreEqual("89205", p.FacturaRegistrada);
        }

        [TestMethod]
        public void Santex_SoloPorElTexto_SinElNombreDelFichero_TambienEsFactura()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TEXTO_SANTEX);

            Assert.AreEqual(ReglaFacturaCorreo.TIPO_FACTURA, l.TipoDocumento);
            CollectionAssert.Contains(l.Nifs, "B61905519");
        }

        [TestMethod]
        public void Santex_SinRegistrar_ElPedidoCitadoQueCuadra_Segura()
        {
            DatosFacturasCorreo datos = DatosSantex();
            datos.PedidosPendientes.Add(Pendiente("1280", 221046, 732.38m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("info@santex.es", "Factura SANTEX"), Pdf("FAC_FA151997.pdf", TEXTO_SANTEX), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, Motivos(p));
            Assert.AreEqual(221046, p.PedidoCompra);
        }

        [TestMethod]
        public void Trampa_PedidoCitadoQueNoEsDeEseProveedor_NoSePropone()
        {
            DatosFacturasCorreo datos = DatosSantex();
            datos.PedidosPendientes.Add(Pendiente("999", 221046, 500m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("info@santex.es", "Factura SANTEX"), Pdf("FAC_FA151997.pdf", TEXTO_SANTEX), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.IsNull(p.PedidoCompra);
            Assert.IsFalse(p.Motivos.Any(m => m.Contains("221046")));
        }

        [TestMethod]
        public void PedidoCitadoQueNoCuadra_SePropone_PeroProbable()
        {
            DatosFacturasCorreo datos = DatosSantex();
            datos.PedidosPendientes.Add(Pendiente("1280", 221046, 700m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("info@santex.es", "Factura SANTEX"), Pdf("FAC_FA151997.pdf", TEXTO_SANTEX), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual(221046, p.PedidoCompra);
            Assert.IsTrue(p.Motivos.Any(m => m.Contains("no cuadra")));
        }

        // ------------------------------------------------------------------ 6. Anubis (838): sin el NIF del proveedor, contacto con salto de línea

        private const string TEXTO_ANUBIS = @"ANUBIS COSMETICS SL
Frederic Soler, 110
08205 - SABADELL (BARCELONA)
e-mail: comercial@anubis-cosmetics.com
Nueva Vision, S.A.
Algete28110
Serie / Número Factura Fecha Código Cliente C.I.F. Página
F1-260765 15/12/2026 2390 ESA78368255 1 / 3
Artículo Descripción Unidades Precio Unitario DTO. Total
Albarán A1/260818 De Fecha 15/12/2026
12140050 New Even Glyco-Gel 15/10, 50ml. 5,00 35,000 50,00 87,50
14010050 Total Hydrating Bi-Gel, 50ml.(pf) 10,00 25,350 50,00 126,75
M04040002 Muestra Vital Line Best Cream, 2ml. (pf) 50,00 0,320 100,00 0,00
Suma y Sigue
1.961,42
Serie / Número Factura Fecha Código Cliente C.I.F. Página
F1-260765 15/12/2026 2390 ESA78368255 3 / 3
AM04030050 AnubisMed TRX Ferulic Skin Peel, 50ml. 6,00 40,100 50,00 120,30
Condiciones de pago: CONFIRMING
Portes PAGADOS
Base Imponible % Cuota I.V.A. % Cuota R.E. Total EUR
3.487,41 21,00 732,36 4.219,77
SUMA TOTAL
3.487,41
Fecha Vtos. Importe
30/03/2027 4.219,77
**Los productos relacionados en la presente factura/albarán no podrán ser comercializados a terceros por Internet.";

        private static DatosFacturasCorreo DatosAnubis(string correoContacto)
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("838", "ANUBIS COSMETICS, S.L.", "B08000000"));
            datos.Contactos.Add(Contacto("838", correoContacto));
            datos.PedidosPendientes.Add(Pendiente("838", 221178, 4843.33m));
            return datos;
        }

        [TestMethod]
        public void Anubis_ContactoConSaltoDeLinea_CasaPorElCorreo_Probable()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("comercial@anubis-cosmetics.com", "ANUBIS COSMETICS - Factura F1/260765"),
                Pdf("FAC_F1260765.pdf", TEXTO_ANUBIS), DatosAnubis("comercial@anubis-cosmetics.com\r\n"));

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual("838", p.Proveedor);
            Assert.AreEqual("Correo", p.PorQueProveedor);
            Assert.AreEqual("F1-260765", p.NumeroFactura, "El del asunto (F1/260765) en la forma del PDF.");
            Assert.AreEqual(new DateTime(2026, 12, 15), p.Fecha);
            Assert.AreEqual(3487.41m, p.BaseImponible);
            Assert.AreEqual(732.36m, p.ImporteIva);
            Assert.AreEqual(4219.77m, p.Total);
            Assert.IsNull(p.PedidoCompra, "El 221178 (4.843,33) no cuadra.");
        }

        [TestMethod]
        public void Anubis_OtroContactoConSaltoDeLinea_CasaPorElDominio_Probable()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturas@anubis-cosmetics.com", "ANUBIS COSMETICS - Factura F1/260765"),
                Pdf("FAC_F1260765.pdf", TEXTO_ANUBIS), DatosAnubis("pedidos@anubis-cosmetics.com\n"));

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual("838", p.Proveedor);
            Assert.AreEqual("Dominio", p.PorQueProveedor);
        }

        // ------------------------------------------------------------------ 7. PostQuam (451): factura a cero

        private const string TEXTO_POSTQUAM = @"Albarán Referencia Descripción Cantidad Precio % Dto Importe
PACKNAVM26 CESTA NAVIDAD 2026 MAN 1
Nº Registro envases: ENV/2023/000031338
Bruto FRA. RETENCION B. IMPONIB. % IVA % RECTotal IVA TOTAL FACTURATOTAL REC
0
0,00 0,00
0,00 0,00
0,00 0,00
Nº factura
Cliente No.
FVC26-060549
ES A78368255CIF/NIF
28110 ALGETE
NUEVA VISION S.A.
Página 1
Nº pedido PV26-58871
*** Importes referidos en EURO ***
Fecha 15. diciembre 2026
Peso Neto
0,652";

        [TestMethod]
        public void Postquam_FacturaACero_TotalCeroReconocido_Probable()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Proveedores.Add(Ficha("451", "POSTQUAM COSMETIC, S.L.", "B30000002", "www.postquam.com"));
            // Un pendiente a cero no se propone por el importe
            datos.PedidosPendientes.Add(Pendiente("451", 221300, 0m));

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("atencionalcliente@postquam.com", "PostQuam Cosmetic, S.L. - Factura FVC26-060549"),
                Pdf("Ventas Factura FVC26-060549.pdf", TEXTO_POSTQUAM), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, Motivos(p));
            Assert.AreEqual("451", p.Proveedor);
            Assert.AreEqual("FVC26-060549", p.NumeroFactura);
            Assert.AreEqual(0m, p.Total);
            Assert.IsNull(p.PedidoCompra);
            Assert.IsFalse(p.Motivos.Any(m => m.Contains("No se lee el total")));
        }

        // ------------------------------------------------------------------ trampas

        [TestMethod]
        public void Trampa_AlbaranValorado_NoEsFactura()
        {
            string texto = "DISTRIBUCIONES EJEMPLO, S.L.\nCIF: B12345674\nALBARÁN VALORADO\nAlbarán nº 555 Fecha 03/12/2026\n" +
                "Producto de prueba 10 10,00 100,00\nBase imponible 100,00 21,00 21,00\nTotal 121,00 €\nPendiente de facturar a fin de mes\n";

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("avisos@ejemplo.test", "Albarán 555"), Pdf("documento.pdf", texto), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza, Motivos(p));
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_ALBARAN, p.TipoDocumento);
        }

        [TestMethod]
        public void Trampa_AlbaranValoradoQueHablaDeFactura_SigueSiendoAlbaran()
        {
            string texto = "ALBARÁN VALORADO\nAlbarán nº 555\nProducto de prueba 10 10,00 100,00\n" + new string('.', 900) +
                "\nTOTAL FACTURA se emitirá a fin de mes\n";

            Assert.AreEqual(ReglaFacturaCorreo.TIPO_ALBARAN, ReglaFacturaCorreo.Leer(texto).TipoDocumento);
        }

        [TestMethod]
        public void Trampa_ImportesQueCuadranEnLineasDistintas_NoSonLaTerna()
        {
            string texto = "FACTURA\nNº factura: A-12345\nProducto uno 100,00\nDescuento 21,00\nProducto dos 21,00\nImporte 121,00\n";

            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(texto);

            Assert.IsNull(l.Total);
            Assert.IsFalse(l.ImportesPorColumnas);
        }

        [TestMethod]
        public void Trampa_ElTipoNoPuedeSerTambienLaCuota()
        {
            // Una línea de producto con 100,00 y un único 21,00 (descuento) y 121,00: no hay tipo Y cuota
            Assert.IsNull(ReglaFacturaCorreo.BuscarTerna("Producto 1 100,00 21,00 121,00\n"));
            Assert.IsNotNull(ReglaFacturaCorreo.BuscarTerna("100,00 21,00 21,00\nTotal 121,00\n"));
        }

        [TestMethod]
        public void Trampa_EtiquetaTotalDistintaDeLaTerna_MandaLaEtiqueta()
        {
            string texto = "FACTURA\nNº factura: A-12345\n100,00 21,00 21,00 121,00\nRecargo 5,20\nTotal factura 126,20 €\n";

            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(texto);

            Assert.AreEqual(126.20m, l.Total);
            Assert.IsFalse(l.ImportesPorColumnas);
        }

        [TestMethod]
        public void VariosTiposDeIva_LaSumaDaElTotal()
        {
            string texto = "FACTURA\nNº factura: A-12345\nBase Tipo Cuota\n100,00 21,00 21,00\n50,00 10,00 5,00\nTotal 176,00\n";

            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(texto);

            Assert.AreEqual(150.00m, l.BaseImponible);
            Assert.AreEqual(26.00m, l.ImporteIva);
            Assert.AreEqual(176.00m, l.Total);
            Assert.IsNull(l.TipoIva);
        }

        [TestMethod]
        public void Trampa_NumeroDelAsuntoQueNoEstaEnElPdf_NoSeUsa()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: B-777\nTotal 10,00 €\n", "Factura ZZ-99999", "ZZ-99999.pdf");

            Assert.AreEqual("B-777", l.NumeroFactura);
            Assert.AreEqual("Etiqueta", l.OrigenNumero);
        }

        [TestMethod]
        public void Trampa_SinPalabraTotal_LosCerosNoSonUnaFacturaACero()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: C-1\n0,00 0,00\n");

            Assert.IsNull(l.Total);
            Assert.IsFalse(l.TotalCero);
        }

        [TestMethod]
        public void ClavesDelNumeroYCorreoNormalizado()
        {
            Assert.AreEqual("F1260765", ReglaFacturaCorreo.ClaveNumero("f1/260765"));
            Assert.IsTrue(ReglaFacturaCorreo.MismoNumero("F1/260765", "F1-260765"));
            Assert.IsTrue(ReglaFacturaCorreo.MismoNumero("FA151997", "FA-151997"));
            Assert.IsFalse(ReglaFacturaCorreo.MismoNumero("FA151998", "FA-151997"));
            Assert.AreEqual("ja@ejemplo.test", ReglaFacturaCorreo.NormalizarCorreo(" JA@ejemplo.test\r\n "));
            Assert.IsNull(ReglaFacturaCorreo.NormalizarCorreo("\r\n"));
        }

        [TestMethod]
        public void ConsultasSql_ComparanElCorreoSinRellenoNiSaltos_YElNumeroSinSeparadores()
        {
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.CORREO_NORMALIZADO, "CHAR(10)");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.CORREO_NORMALIZADO, "RTRIM(");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_CONTACTOS, RepositorioFacturasCorreoSombraSql.CORREO_NORMALIZADO);
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(RTRIM(f.[NºDocumentoProv]))");
            StringAssert.Contains(RepositorioFacturasCorreoSombraSql.SQL_REGISTRADOS, "REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(RTRIM(c.[NºDocumentoProv]))");
        }
    }
}
