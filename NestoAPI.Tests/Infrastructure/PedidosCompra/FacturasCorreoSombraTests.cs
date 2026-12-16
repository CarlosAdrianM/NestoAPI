using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Documentos de proveedor, corte 2 (Carlos 10/12/26): facturas del buzón de Compras EN SOMBRA. La regla, el servicio con dobles y el
    /// controlador. Todos los datos son INVENTADOS (proveedor, NIF, direcciones, números).
    /// </summary>
    [TestClass]
    public class FacturasCorreoSombraTests
    {
        private const string NIF_PROVEEDOR = "B12345674";
        private const string NIF_PROPIO = "A11111111";
        private const string PROVEEDOR = "900";
        private static readonly DateTime AHORA = new DateTime(2026, 12, 10, 9, 45, 0);

        private static string TextoFactura(string nif = NIF_PROVEEDOR, string numero = "F-2026/0457", string total = "121,00") =>
            "DISTRIBUCIONES EJEMPLO, S.L.\n" +
            (nif == null ? string.Empty : "CIF: " + nif + "\n") +
            "FACTURA\n" +
            "Nº factura: " + numero + "\n" +
            "Fecha de factura: 03/12/2026\n" +
            "Cliente: CLIENTE DE PRUEBA, S.A. NIF " + NIF_PROPIO + "\n" +
            "Su pedido 900001\n" +
            "Concepto Unidades Precio Importe\n" +
            "Producto de prueba 10 10,00 100,00\n" +
            "Base imponible 100,00\n" +
            "IVA 21% 21,00\n" +
            "Total factura " + total + " €\n";

        private static DatosFacturasCorreo Datos(params PedidoPendienteFacturarCorreo[] pendientes)
        {
            var datos = new DatosFacturasCorreo
            {
                Proveedores = new List<ProveedorFacturaCorreo>
                {
                    new ProveedorFacturaCorreo { Empresa = "1", Proveedor = PROVEEDOR, Nombre = "DISTRIBUCIONES EJEMPLO, S.L.", Nif = "B-12345674", Web = "www.ejemplo-proveedor.test" }
                },
                Contactos = new List<ContactoProveedorFacturaCorreo>
                {
                    new ContactoProveedorFacturaCorreo { Empresa = "1", Proveedor = PROVEEDOR, Correo = "facturacion@ejemplo-proveedor.test" }
                },
                PedidosPendientes = pendientes.ToList()
            };
            _ = datos.NifsPropios.Add(NIF_PROPIO);
            return datos;
        }

        private static PedidoPendienteFacturarCorreo Pendiente(int pedido, decimal total) =>
            new PedidoPendienteFacturarCorreo { Empresa = "1", Pedido = pedido, Proveedor = PROVEEDOR, Total = total, BaseImponible = Math.Round(total / 1.21m, 2) };

        private static CorreoCompras Correo(string remitente = "avisos@otro-dominio.test", string asunto = "Factura", string id = "m1") => new CorreoCompras
        {
            Id = id,
            MensajeId = "<" + id + "@ejemplo.test>",
            Recibido = AHORA.AddHours(-1),
            RemitenteDireccion = remitente,
            Asunto = asunto,
            Cuerpo = "Adjuntamos el documento.",
            TieneAdjuntos = true
        };

        private static AdjuntoFacturaCorreo Pdf(string texto, string nombre = "documento.pdf", string huella = "aaaa") => new AdjuntoFacturaCorreo
        {
            Nombre = nombre,
            Tipo = "application/pdf",
            Tamano = 40000,
            Huella = huella,
            EstadoPdf = EstadoPdfAdjunto.Leido,
            TextoPdf = texto
        };

        // ------------------------------------------------------------------ la regla

        [TestMethod]
        public void Leer_SacaNumeroFechaImportesYNifs()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer(TextoFactura());

            Assert.AreEqual(ReglaFacturaCorreo.TIPO_FACTURA, l.TipoDocumento);
            Assert.AreEqual("F-2026/0457", l.NumeroFactura);
            Assert.AreEqual(new DateTime(2026, 12, 3), l.Fecha);
            Assert.AreEqual(100.00m, l.BaseImponible);
            Assert.AreEqual(21.00m, l.ImporteIva);
            Assert.AreEqual(121.00m, l.Total);
            Assert.IsFalse(l.ImportesNoCuadran);
            CollectionAssert.Contains(l.Nifs, NIF_PROVEEDOR);
            CollectionAssert.Contains(l.Nifs, NIF_PROPIO);
        }

        [TestMethod]
        public void FacturaClaraPorNif_ConUnPedidoQueCuadra_Segura()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura()), Datos(Pendiente(900001, 121.00m), Pendiente(900002, 50m)));

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza, string.Join(" | ", p.Motivos));
            Assert.AreEqual(PROVEEDOR, p.Proveedor);
            Assert.AreEqual("Nif", p.PorQueProveedor);
            Assert.AreEqual(900001, p.PedidoCompra);
            Assert.AreEqual("F-2026/0457", p.NumeroFactura);
            Assert.AreEqual(121.00m, p.Total);
        }

        [TestMethod]
        public void NifPropio_NoEsElProveedor_YPorRemitenteEsProbable()
        {
            // Sin el NIF del proveedor en el PDF: solo el nuestro (cliente), que nunca cuenta
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("Facturacion@Ejemplo-Proveedor.test"), Pdf(TextoFactura(nif: null)),
                Datos(Pendiente(900001, 121.00m)));

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza, string.Join(" | ", p.Motivos));
            Assert.AreEqual(PROVEEDOR, p.Proveedor);
            Assert.AreEqual("Correo", p.PorQueProveedor);
            Assert.AreEqual(900001, p.PedidoCompra);
        }

        [TestMethod]
        public void PorDominioDeLaWeb_SinContacto_Probable()
        {
            DatosFacturasCorreo datos = Datos();
            datos.Contactos.Clear();
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("otra.persona@ejemplo-proveedor.test"), Pdf(TextoFactura(nif: null)), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza);
            Assert.AreEqual("Dominio", p.PorQueProveedor);
            Assert.IsNull(p.PedidoCompra);
        }

        [TestMethod]
        public void NumeroQueYaExiste_PropoeLaFacturaRegistrada()
        {
            DatosFacturasCorreo datos = Datos(Pendiente(900001, 121.00m));
            datos.Registrados.Add(new DocumentoRegistradoCorreo { Empresa = "1", Proveedor = PROVEEDOR, NumeroDocumentoProv = "F-2026/0457", Factura = "FC26/100" });

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura()), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Segura, p.Certeza);
            Assert.AreEqual("FC26/100", p.FacturaRegistrada);
            Assert.IsNull(p.PedidoCompra);
            Assert.IsTrue(p.Motivos.Any(m => m.Contains("Ya está registrada")));
        }

        [TestMethod]
        public void NumeroLargo_CasaConLosUltimos20DelCampo()
        {
            Assert.IsTrue(ReglaFacturaCorreo.MismoNumero("0123456789ABCDEFGHIJ", "XX-0123456789ABCDEFGHIJ"));
            Assert.IsFalse(ReglaFacturaCorreo.MismoNumero("F-1", "F-2"));
            CollectionAssert.AreEqual(new[] { "XX-0123456789ABCDEFGHIJ", "0123456789ABCDEFGHIJ" }, ReglaFacturaCorreo.VariantesNumero("xx-0123456789abcdefghij"));
        }

        [TestMethod]
        public void DosPedidosCandidatos_Dudosa()
        {
            // Ninguno de los dos es el «Su pedido 900001» que cita el texto (el citado desempataría: FacturasCorreoSombraFacturasRealesTests)
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura()), Datos(Pendiente(900012, 121.01m), Pendiente(900011, 121.00m)));

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza);
            Assert.IsNull(p.PedidoCompra);
            CollectionAssert.AreEqual(new[] { 900011, 900012 }, p.Candidatos);
        }

        [TestMethod]
        public void NingunPedidoCuadra_ProbableSinDestino()
        {
            // Un pedido que el texto no cita (el citado que no cuadra se propone: FacturasCorreoSombraFacturasRealesTests)
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura()), Datos(Pendiente(900011, 80m)));

            Assert.AreEqual(CertezaFacturaCorreo.Probable, p.Certeza);
            Assert.IsNull(p.PedidoCompra);
        }

        [TestMethod]
        public void Albaran_NoEsFactura()
        {
            string texto = "DISTRIBUCIONES EJEMPLO, S.L.\nCIF: " + NIF_PROVEEDOR + "\nALBARÁN DE ENTREGA\nNº albarán 555\nProducto de prueba 10\nBultos 2\n";
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(texto), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_ALBARAN, p.TipoDocumento);
            StringAssert.Contains(p.Motivos.Single(), "albarán");
        }

        [TestMethod]
        public void PorElNombreDelFichero_PresupuestoYProforma_NoEsFactura()
        {
            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura,
                ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura(), "Presupuesto_2026-12.pdf"), Datos()).Certeza);
            PropuestaFacturaCorreo proforma = ReglaFacturaCorreo.DecidirAdjunto(Correo(),
                Pdf("DISTRIBUCIONES EJEMPLO\nFACTURA PROFORMA\nNº 77\nTotal 10,00 €"), Datos());
            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, proforma.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_PROFORMA, proforma.TipoDocumento);
        }

        [TestMethod]
        public void ImagenDeFirma_NoEsFactura()
        {
            var firma = new AdjuntoFacturaCorreo { Nombre = "image001.png", Tipo = "image/png", Tamano = 3000, EnLinea = true };

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), firma, Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza);
            Assert.AreEqual(ReglaFacturaCorreo.TIPO_IMAGEN, p.TipoDocumento);
            StringAssert.Contains(p.Motivos.Single(), "firma");
        }

        [TestMethod]
        public void PdfSinTexto_Dudosa_ConElProveedorDelRemitente()
        {
            var escaneado = new AdjuntoFacturaCorreo { Nombre = "scan.pdf", Tipo = "application/pdf", Tamano = 80000, Huella = "bbbb", EstadoPdf = EstadoPdfAdjunto.SinTexto };

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("facturacion@ejemplo-proveedor.test"), escaneado, Datos());

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza);
            Assert.AreEqual(PROVEEDOR, p.Proveedor);
            Assert.IsTrue(p.Motivos.Any(m => m.Contains("no tiene texto")));
        }

        [TestMethod]
        public void MismoPdfYaSubido_YaEsta()
        {
            DatosFacturasCorreo datos = Datos(Pendiente(900001, 121.00m));
            _ = datos.HuellasExistentes.Add("cafe");

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura(), huella: "cafe"), datos);

            Assert.AreEqual(CertezaFacturaCorreo.YaEsta, p.Certeza);
        }

        [TestMethod]
        public void NifYRemitenteDeProveedoresDistintos_Dudosa()
        {
            DatosFacturasCorreo datos = Datos(Pendiente(900001, 121.00m));
            datos.Contactos.Add(new ContactoProveedorFacturaCorreo { Empresa = "1", Proveedor = "901", Correo = "gestoria@otra-empresa.test" });

            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo("gestoria@otra-empresa.test"), Pdf(TextoFactura()), datos);

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza);
            Assert.IsNull(p.PedidoCompra);
        }

        [TestMethod]
        public void SinProveedor_Dudosa()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf(TextoFactura(nif: null)), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, p.Certeza);
            Assert.IsNull(p.Proveedor);
        }

        [TestMethod]
        public void XmlYOtrosFicheros()
        {
            Assert.AreEqual(CertezaFacturaCorreo.Dudosa, ReglaFacturaCorreo.DecidirAdjunto(Correo(),
                new AdjuntoFacturaCorreo { Nombre = "factura.xsig", Tipo = "application/octet-stream", Tamano = 9000 }, Datos()).Certeza);
            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, ReglaFacturaCorreo.DecidirAdjunto(Correo(),
                new AdjuntoFacturaCorreo { Nombre = "tarifa.xlsx", Tipo = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Tamano = 9000 }, Datos()).Certeza);
        }

        [TestMethod]
        public void TextoSinLaPalabraFactura_NoEsFactura()
        {
            PropuestaFacturaCorreo p = ReglaFacturaCorreo.DecidirAdjunto(Correo(), Pdf("CATÁLOGO DE NOVEDADES 2027\nDescubra nuestra colección"), Datos());

            Assert.AreEqual(CertezaFacturaCorreo.NoEsFactura, p.Certeza);
        }

        [TestMethod]
        public void SubtotalNoEsElTotal()
        {
            FacturaCorreoLeida l = ReglaFacturaCorreo.Leer("FACTURA\nNº factura: A-1\nSubtotal 50,00\nTotal 60,50 €\n");

            Assert.AreEqual(60.50m, l.Total);
        }

        // ------------------------------------------------------------------ el servicio con dobles

        private class LectorFalso : ILectorBuzonCompras
        {
            public List<CorreoCompras> Correos { get; } = new List<CorreoCompras>();
            public Dictionary<string, List<AdjuntoCorreo>> Adjuntos { get; } = new Dictionary<string, List<AdjuntoCorreo>>();
            public Dictionary<string, List<PdfAdjunto>> Pdfs { get; } = new Dictionary<string, List<PdfAdjunto>>();
            public int Paginas { get; private set; }
            public int DescargasPdf { get; private set; }

            public string Buzon => "compras@ejemplo.test";

            public Task<LecturaBuzonCompras> LeerNuevos(string enlaceGuardado, DateTime desdeSiNoHayEnlace) => throw new NotSupportedException("No se usa el delta.");

            public Task<LecturaBuzonCompras> LeerPagina(string enlace, DateTime desde, DateTime hasta)
            {
                Paginas++;
                return Task.FromResult(new LecturaBuzonCompras { Correos = Correos.ToList(), Completa = true });
            }

            public Task<List<AdjuntoCorreo>> LeerAdjuntos(string idGraph) =>
                Task.FromResult(Adjuntos.TryGetValue(idGraph, out List<AdjuntoCorreo> a) ? a : null);

            public Task<List<PdfAdjunto>> LeerPdfs(string idGraph, int maximoPdfs, long maximoBytes)
            {
                DescargasPdf++;
                return Task.FromResult(Pdfs.TryGetValue(idGraph, out List<PdfAdjunto> p) ? p : null);
            }

            public void Anadir(CorreoCompras correo, string nombrePdf, string texto, bool conFirma = true)
            {
                Correos.Add(correo);
                var adjuntos = new List<AdjuntoCorreo> { new AdjuntoCorreo { Nombre = nombrePdf, Tipo = "application/pdf", Tamano = 40000 } };
                if (conFirma)
                {
                    adjuntos.Add(new AdjuntoCorreo { Nombre = "image001.png", Tipo = "image/png", Tamano = 3000, EnLinea = true });
                }
                Adjuntos[correo.Id] = adjuntos;
                Pdfs[correo.Id] = new List<PdfAdjunto> { new PdfAdjunto { Nombre = nombrePdf, Tamano = 40000, Contenido = Encoding.UTF8.GetBytes(texto) } };
            }
        }

        private class LectorPdfFalso : ILectorTextoPdf
        {
            public ResultadoTextoPdf Leer(byte[] pdf, int maximoPaginas) => LimitesPdfAdjuntos.Resultado(Encoding.UTF8.GetString(pdf));
        }

        private class RepositorioFalso : IRepositorioFacturasCorreoSombra
        {
            public bool Tabla { get; set; } = true;
            public List<FilaFacturaCorreoSombra> Filas { get; } = new List<FilaFacturaCorreoSombra>();
            public DatosFacturasCorreo Datos { get; set; } = new DatosFacturasCorreo();
            public List<PeticionDatosFacturasCorreo> Peticiones { get; } = new List<PeticionDatosFacturasCorreo>();

            public bool ExisteTabla() => Tabla;

            public HashSet<string> ClavesGuardadas(DateTime desde) =>
                new HashSet<string>(Filas.Where(f => f.Recibido >= desde).Select(f => f.MensajeId + "|" + f.NombreAdjunto));

            public bool Guardar(FilaFacturaCorreoSombra fila)
            {
                if (Filas.Any(f => f.MensajeId == fila.MensajeId && f.NombreAdjunto == fila.NombreAdjunto))
                {
                    return false;
                }
                Filas.Add(fila);
                return true;
            }

            public List<FilaFacturaCorreoSombra> Leer(DateTime desde, int maximo) => Filas.Where(f => f.Recibido >= desde).Take(maximo).ToList();

            public DatosFacturasCorreo LeerDatos(PeticionDatosFacturasCorreo peticion)
            {
                Peticiones.Add(peticion);
                return Datos;
            }
        }

        private static ServicioFacturasCorreoSombra Servicio(LectorFalso lector, RepositorioFalso repo, string interruptor, List<Exception> registradas = null) =>
            new ServicioFacturasCorreoSombra(lector, new LectorPdfFalso(), repo, () => interruptor, ex => registradas?.Add(ex), () => AHORA);

        [TestMethod]
        public async Task Servicio_Apagado_NoLeeElBuzon()
        {
            var lector = new LectorFalso();
            lector.Anadir(Correo(), "factura.pdf", TextoFactura());
            var repo = new RepositorioFalso();

            ResultadoLecturaFacturasCorreo r = await Servicio(lector, repo, null).Leer(4, aMano: false);

            Assert.AreEqual(EstadosLecturaFacturasCorreo.APAGADO, r.Estado);
            Assert.AreEqual(0, lector.Paginas);
            Assert.AreEqual(0, repo.Filas.Count);
            Assert.IsFalse(Servicio(lector, repo, "0").Encendido());
        }

        [TestMethod]
        public async Task Servicio_AMano_LeeAunqueEsteApagado_YApuntaLaPropuesta()
        {
            var lector = new LectorFalso();
            lector.Anadir(Correo(), "factura.pdf", TextoFactura());
            var repo = new RepositorioFalso { Datos = Datos(Pendiente(900001, 121.00m)) };
            var registradas = new List<Exception>();

            ResultadoLecturaFacturasCorreo r = await Servicio(lector, repo, null, registradas).Leer(7, aMano: true);

            Assert.AreEqual(EstadosLecturaFacturasCorreo.LEIDO, r.Estado);
            Assert.AreEqual(1, r.AdjuntosNuevos);
            Assert.AreEqual(1, r.Incrustados);
            FilaFacturaCorreoSombra fila = repo.Filas.Single();
            Assert.AreEqual("Segura", fila.Certeza);
            Assert.AreEqual(900001, fila.PedidoCompra);
            Assert.AreEqual(64, fila.Huella.Length);
            Assert.AreEqual("<m1@ejemplo.test>", fila.MensajeId);
            CollectionAssert.Contains(repo.Peticiones.Single().Nifs, NIF_PROVEEDOR);
            CollectionAssert.Contains(repo.Peticiones.Single().Numeros, "F-2026/0457");
            StringAssert.StartsWith(registradas.Single().Message, ServicioFacturasCorreoSombra.ETIQUETA);
            StringAssert.Contains(registradas.Single().Message, "1 Segura");
        }

        [TestMethod]
        public async Task Servicio_Idempotente_LaSegundaPasadaNiDescargaNiApunta()
        {
            var lector = new LectorFalso();
            lector.Anadir(Correo(), "factura.pdf", TextoFactura());
            var repo = new RepositorioFalso { Datos = Datos() };
            var registradas = new List<Exception>();
            ServicioFacturasCorreoSombra servicio = Servicio(lector, repo, "1", registradas);

            _ = await servicio.Leer(4, aMano: false);
            ResultadoLecturaFacturasCorreo segunda = await servicio.Leer(4, aMano: false);

            Assert.AreEqual(1, repo.Filas.Count);
            Assert.AreEqual(0, segunda.AdjuntosNuevos);
            Assert.AreEqual(1, segunda.AdjuntosYaVistos);
            Assert.AreEqual(1, lector.DescargasPdf);
            Assert.AreEqual(1, registradas.Count, "La segunda pasada no tiene nada nuevo: no va a ELMAH.");
        }

        [TestMethod]
        public async Task Servicio_SinTabla_NoLanzaNiLee()
        {
            var lector = new LectorFalso();
            lector.Anadir(Correo(), "factura.pdf", TextoFactura());
            var repo = new RepositorioFalso { Tabla = false };

            ResultadoLecturaFacturasCorreo r = await Servicio(lector, repo, "1").Leer(4, aMano: false);

            Assert.AreEqual(EstadosLecturaFacturasCorreo.SIN_TABLA, r.Estado);
            StringAssert.Contains(r.Mensaje, "DocumentosProveedor_FacturasCorreoSombra.sql");
            Assert.AreEqual(0, lector.Paginas);
            Assert.AreEqual(EstadosLecturaFacturasCorreo.SIN_TABLA, Servicio(lector, repo, "1").Consultar(7, null).Estado);
        }

        [TestMethod]
        public async Task Servicio_SinClavesDelBuzon_NoHaceNada()
        {
            var servicio = new ServicioFacturasCorreoSombra(null, new LectorPdfFalso(), new RepositorioFalso(), () => "1", null, () => AHORA);

            ResultadoLecturaFacturasCorreo r = await servicio.Leer(4, aMano: false);

            Assert.AreEqual(EstadosLecturaFacturasCorreo.SIN_BUZON, r.Estado);
        }

        [TestMethod]
        public async Task Servicio_UnCorreoQueFalla_NoParaLosDemas_YSeReintenta()
        {
            var lector = new LectorFalso();
            lector.Anadir(Correo(id: "m1"), "factura1.pdf", TextoFactura());
            lector.Anadir(Correo(id: "m2"), "factura2.pdf", TextoFactura(numero: "F-2026/0458"));
            lector.Adjuntos.Remove("m1"); // Graph no da los adjuntos del primero
            var repo = new RepositorioFalso { Datos = Datos() };
            var registradas = new List<Exception>();

            ResultadoLecturaFacturasCorreo r = await Servicio(lector, repo, "1", registradas).Leer(4, aMano: false);

            Assert.AreEqual(1, r.CorreosFallidos);
            Assert.AreEqual(1, r.AdjuntosNuevos);
            Assert.AreEqual("factura2.pdf", repo.Filas.Single().NombreAdjunto);
            StringAssert.Contains(registradas.Single().Message, "se reintentan");
        }

        [TestMethod]
        public void NombresRepetidosEnUnCorreo_SeDistinguen()
        {
            var lista = ServicioFacturasCorreoSombra.NombresUnicos(new[]
            {
                new AdjuntoCorreo { Nombre = "factura.pdf" }, new AdjuntoCorreo { Nombre = "factura.pdf" }, new AdjuntoCorreo { Nombre = null }
            });

            CollectionAssert.AreEqual(new[] { "factura.pdf", "factura.pdf (2)", "(sin nombre)" }, lista.Select(x => x.Nombre).ToList());
        }

        [TestMethod]
        public void Consultar_FiltraPorCerteza()
        {
            var repo = new RepositorioFalso();
            repo.Filas.Add(new FilaFacturaCorreoSombra { MensajeId = "a", NombreAdjunto = "1.pdf", Recibido = AHORA, Certeza = "Segura" });
            repo.Filas.Add(new FilaFacturaCorreoSombra { MensajeId = "b", NombreAdjunto = "2.pdf", Recibido = AHORA, Certeza = "NoEsFactura" });

            RespuestaFacturasCorreoSombraDTO r = Servicio(new LectorFalso(), repo, "1").Consultar(7, new[] { CertezaFacturaCorreo.Segura });

            Assert.AreEqual(1, r.Total);
            Assert.IsTrue(r.Encendido);
            Assert.AreEqual(1, r.PorCerteza["NoEsFactura"]);
        }

        // ------------------------------------------------------------------ el controlador y los permisos

        private static ClaimsPrincipal Usuario(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Usuario") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private static FacturasProveedorController Controlador(ClaimsPrincipal usuario, RepositorioFalso repo, List<(int, string)> encoladas = null) =>
            new FacturasProveedorController
            {
                Request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/FacturasProveedor/Correo/Sombra"),
                Configuration = new HttpConfiguration(),
                User = usuario,
                CrearServicioCorreo = () => Servicio(new LectorFalso(), repo, null),
                EncolarLectura = (dias, u) => { encoladas?.Add((dias, u)); return "77"; }
            };

        [TestMethod]
        public void Permisos_ComprasAdministracionDireccionEInformatica()
        {
            Assert.IsTrue(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.COMPRAS)));
            Assert.IsTrue(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.ADMINISTRACION)));
            Assert.IsTrue(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsTrue(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.INFORMATICA)));
            Assert.IsFalse(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsFalse(ServicioFacturasCorreoSombra.PuedeVer(Usuario(Constantes.GruposSeguridad.VENDEDORES)));
            Assert.IsFalse(ServicioFacturasCorreoSombra.PuedeVer(Usuario()));
            Assert.IsFalse(ServicioFacturasCorreoSombra.PuedeVer(null));
        }

        [TestMethod]
        public void Get_SinPermiso_403()
        {
            IHttpActionResult r = Controlador(Usuario(Constantes.GruposSeguridad.VENDEDORES), new RepositorioFalso()).GetCorreoSombra();

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)r).StatusCode);
        }

        [TestMethod]
        public void Get_Compras_200_YFiltrosValidados()
        {
            var repo = new RepositorioFalso();
            repo.Filas.Add(new FilaFacturaCorreoSombra { MensajeId = "a", NombreAdjunto = "1.pdf", Recibido = AHORA, Certeza = "Probable" });
            FacturasProveedorController c = Controlador(Usuario(Constantes.GruposSeguridad.COMPRAS), repo);

            var ok = (OkNegotiatedContentResult<RespuestaFacturasCorreoSombraDTO>)c.GetCorreoSombra(7, "probable");
            Assert.AreEqual(1, ok.Content.Total);
            Assert.IsFalse(ok.Content.Encendido);
            Assert.IsInstanceOfType(c.GetCorreoSombra(7, "Quizas"), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(c.GetCorreoSombra(0), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(c.GetCorreoSombra(61), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public void Post_Leer_202_EncolaEnHangfire()
        {
            var encoladas = new List<(int, string)>();
            FacturasProveedorController c = Controlador(Usuario(Constantes.GruposSeguridad.DIRECCION), new RepositorioFalso(), encoladas);

            var r = (NegotiatedContentResult<LecturaFacturasCorreoEncoladaDTO>)c.PostCorreoSombraLeer(10);

            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.AreEqual("77", r.Content.JobId);
            Assert.AreEqual(10, encoladas.Single().Item1);
            Assert.IsInstanceOfType(c.PostCorreoSombraLeer(31), typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)Controlador(Usuario(Constantes.GruposSeguridad.ALMACEN),
                new RepositorioFalso(), encoladas).PostCorreoSombraLeer(7)).StatusCode);
            Assert.AreEqual(1, encoladas.Count);
        }

        [TestMethod]
        public void Job_EstaEnHorarioDeMananaYNoCoincideConElSeguimiento()
        {
            Assert.AreEqual("compras-facturas-correo-sombra", FacturasCorreoSombraJobsService.JOB_ID);
            StringAssert.StartsWith(FacturasCorreoSombraJobsService.CRON, "45 ");
            StringAssert.EndsWith(FacturasCorreoSombraJobsService.CRON, "1-5");
        }
    }
}
