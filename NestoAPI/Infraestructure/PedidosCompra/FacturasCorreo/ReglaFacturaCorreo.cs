using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    // ------------------------------------------------------------------------------------------------------------------
    // Documentos de proveedor, corte 2 (Carlos 10/12/26): facturas del buzón de Compras EN SOMBRA. Aquí solo se DECIDE, por adjunto, si
    // parece una factura de proveedor y qué se propone (proveedor, número, fecha, importes y adónde iría). No se adjunta ni se escribe nada
    // de negocio: el servicio lo apunta en dbo.ComprasFacturasCorreoSombra. Conservador: ante la duda, Dudosa.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Lo segura que es la propuesta de un adjunto.</summary>
    public enum CertezaFacturaCorreo
    {
        /// <summary>Factura del proveedor por su NIF, con número y con destino único (factura ya registrada o un pedido que cuadra).</summary>
        Segura,
        /// <summary>Factura con proveedor, número y total, sin contradicciones (el destino puede faltar).</summary>
        Probable,
        /// <summary>Puede ser una factura, pero falta algo o hay más de una opción.</summary>
        Dudosa,
        /// <summary>Albarán, pedido, presupuesto, publicidad, imagen…</summary>
        NoEsFactura,
        /// <summary>El mismo PDF (misma huella SHA-256) ya está entre los documentos de proveedor.</summary>
        YaEsta
    }

    /// <summary>Un adjunto tal como llega al reconocimiento (el texto del PDF solo vive en memoria; nunca se guarda).</summary>
    public class AdjuntoFacturaCorreo
    {
        public string Nombre { get; set; }
        public string Tipo { get; set; }
        public long Tamano { get; set; }
        /// <summary>Imagen incrustada (la firma, el logotipo).</summary>
        public bool EnLinea { get; set; }
        /// <summary>SHA-256 del contenido en hexadecimal (minúsculas); null si no se ha descargado.</summary>
        public string Huella { get; set; }
        /// <summary>Solo para los PDF: cómo ha ido la lectura (null = no se ha intentado).</summary>
        public EstadoPdfAdjunto? EstadoPdf { get; set; }
        /// <summary>Solo con <see cref="EstadoPdfAdjunto.Leido"/>.</summary>
        public string TextoPdf { get; set; }
    }

    public class ProveedorFacturaCorreo
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string Nombre { get; set; }
        public string Nif { get; set; }
        public string Web { get; set; }
    }

    public class ContactoProveedorFacturaCorreo
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string Correo { get; set; }
    }

    /// <summary>Una factura (CabFacturaCmp) o un pedido (CabPedidoCmp) del proveedor que ya lleva ese NºDocumentoProv.</summary>
    public class DocumentoRegistradoCorreo
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
        /// <summary>Número de la factura de compra (si viene de CabFacturaCmp).</summary>
        public string Factura { get; set; }
        /// <summary>Número del pedido de compra (si viene de CabPedidoCmp).</summary>
        public int? Pedido { get; set; }
    }

    /// <summary>Un pedido de compra con líneas sin facturar (Estado -1, 1 o 2): su total y su base.</summary>
    public class PedidoPendienteFacturarCorreo
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public decimal Total { get; set; }
        public decimal BaseImponible { get; set; }
    }

    /// <summary>Lo que hace falta de la base de datos para decidir (lo lee el repositorio; la regla no consulta nada).</summary>
    public class DatosFacturasCorreo
    {
        public List<ProveedorFacturaCorreo> Proveedores { get; set; } = new List<ProveedorFacturaCorreo>();
        public List<ContactoProveedorFacturaCorreo> Contactos { get; set; } = new List<ContactoProveedorFacturaCorreo>();
        public List<DocumentoRegistradoCorreo> Registrados { get; set; } = new List<DocumentoRegistradoCorreo>();
        public List<PedidoPendienteFacturarCorreo> PedidosPendientes { get; set; } = new List<PedidoPendienteFacturarCorreo>();
        /// <summary>Huellas que ya están en dbo.PedidosCompraAdjuntos.</summary>
        public HashSet<string> HuellasExistentes { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Los NIF de nuestras empresas (aparecen en todas las facturas como cliente: nunca son el proveedor).</summary>
        public HashSet<string> NifsPropios { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lo leído del texto de un PDF (puro).</summary>
    public class FacturaCorreoLeida
    {
        public string TipoDocumento { get; set; }
        public List<string> Nifs { get; set; } = new List<string>();
        public string NumeroFactura { get; set; }
        public DateTime? Fecha { get; set; }
        public decimal? BaseImponible { get; set; }
        public decimal? ImporteIva { get; set; }
        public decimal? Total { get; set; }
        /// <summary>Base + IVA no da el total (puede haber recargo o retención): nunca Segura.</summary>
        public bool ImportesNoCuadran { get; set; }
    }

    /// <summary>La propuesta para UN adjunto.</summary>
    public class PropuestaFacturaCorreo
    {
        public string NombreAdjunto { get; set; }
        public string TipoAdjunto { get; set; }
        public long Tamano { get; set; }
        public string Huella { get; set; }
        public CertezaFacturaCorreo Certeza { get; set; }
        /// <summary>Factura, Rectificativa, Albaran, Pedido, Presupuesto, Proforma, Imagen, Otro… (null si no se sabe).</summary>
        public string TipoDocumento { get; set; }
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string NombreProveedor { get; set; }
        /// <summary>Nif, Correo, Dominio (o Nif+Correo…).</summary>
        public string PorQueProveedor { get; set; }
        public string NumeroFactura { get; set; }
        public DateTime? Fecha { get; set; }
        public decimal? BaseImponible { get; set; }
        public decimal? ImporteIva { get; set; }
        public decimal? Total { get; set; }
        /// <summary>El pedido de compra al que iría (uno solo que cuadra, o el pedido que ya lleva ese número).</summary>
        public int? PedidoCompra { get; set; }
        /// <summary>La factura de compra ya registrada con ese número.</summary>
        public string FacturaRegistrada { get; set; }
        /// <summary>Con varios pedidos que cuadran: todos (ninguno se propone).</summary>
        public List<int> Candidatos { get; set; } = new List<int>();
        public List<string> Motivos { get; set; } = new List<string>();
    }

    /// <summary>LA REGLA (pura): reconoce si cada adjunto de un correo parece una factura de proveedor y qué se propone.</summary>
    public static class ReglaFacturaCorreo
    {
        public const string TIPO_FACTURA = "Factura";
        public const string TIPO_RECTIFICATIVA = "Rectificativa";
        public const string TIPO_ALBARAN = "Albaran";
        public const string TIPO_PEDIDO = "Pedido";
        public const string TIPO_PRESUPUESTO = "Presupuesto";
        public const string TIPO_PROFORMA = "Proforma";
        public const string TIPO_IMAGEN = "Imagen";
        public const string TIPO_XML = "Xml";
        public const string TIPO_OTRO = "Otro";

        /// <summary>Tolerancia al comparar el total de la factura con el de un pedido o base + IVA con el total.</summary>
        public const decimal TOLERANCIA = 0.02m;
        /// <summary>Un PDF de menos de esto no es una factura (iconos, PDF vacíos).</summary>
        public const long TAMANO_MINIMO_PDF = 2 * 1024;
        /// <summary>Caracteres del principio del texto donde se busca el título del documento.</summary>
        public const int CABECERA = 800;

        private const RegexOptions OPCIONES = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        private static readonly Regex PROFORMA = new Regex(@"\bpro-?\s?forma\b", OPCIONES);
        private static readonly Regex RECTIFICATIVA = new Regex(@"factura\s+rectificativa|\brectificativa\b|\bcredit\s+note\b|\bnota\s+de\s+cr[eé]dito\b|\bfactura\s+de\s+abono\b", OPCIONES);

        /// <summary>Las palabras del título de cada tipo (el que aparece antes manda).</summary>
        private static readonly (string Tipo, Regex Patron)[] TIPOS =
        {
            (TIPO_PROFORMA, PROFORMA),
            (TIPO_ALBARAN, new Regex(@"\balbar[aá]n(?:es)?\b|\bdelivery\s+note\b|\bnota\s+de\s+entrega\b|\bpacking\s+list\b|\blieferschein\b", OPCIONES)),
            (TIPO_PEDIDO, new Regex(@"confirmaci[oó]n\s+del?\s+pedido|\border\s+confirmation\b|\bpurchase\s+order\b|\bhoja\s+de\s+pedido\b|\bnota\s+de\s+pedido\b", OPCIONES)),
            (TIPO_PRESUPUESTO, new Regex(@"\bpresupuesto\b|\bcotizaci[oó]n\b|\bquotation\b|\bquote\b", OPCIONES)),
            (TIPO_FACTURA, new Regex(@"\bfactura\b|\binvoice\b|\bfattura\b|\brechnung\b|\bfacture\b", OPCIONES))
        };

        private static readonly Regex PALABRA_FACTURA = TIPOS.Last().Patron;

        /// <summary>«Nº factura: 2026/0123», «Factura nº A-123», «Invoice number 123», «Factura 26-00123».</summary>
        private static readonly Regex NUMERO = new Regex(
            @"(?:n[º°o]\.?\s*(?:de\s+)?factura|n[uú]m(?:ero|\.)?\s*(?:de\s+)?factura|factura\s*(?:n[º°o]\.?|n[uú]m(?:ero|\.)?|#)|invoice\s*(?:no\.?|n[º°o]|number|#)|factura|invoice)\s*:?\s*(?<num>[A-Z0-9](?:[A-Z0-9\-/\.]{0,38}[A-Z0-9])?)(?![\d,])",
            OPCIONES);
        private static readonly Regex PARECE_FECHA = new Regex(@"^\d{1,2}[/\-.]\d{1,2}[/\-.]\d{2,4}$", OPCIONES);

        /// <summary>Importe español: «50,27», «1.234,56», «1 234,56».</summary>
        private const string IMPORTE = @"(?<!\d)-?(?:\d{1,3}(?:[.  ]\d{3})+|\d+),\d{2}(?!\d)";
        private const string HASTA_IMPORTE = @"[^\d\n%-]{0,30}\n?[^\d\n%-]{0,10}";

        private static readonly Regex TOTAL = new Regex(
            @"(?<![A-Za-zÁÉÍÓÚáéíóú])(?:total\s+(?:factura|a\s+pagar|documento|importe|eur)|importe\s+total|total)(?!\s*(?:bruto|base|dto|descuento|l[ií]neas|unidades|uds|bultos|kg|peso|i\.?v\.?a|cuota|neto|imponible|r\.?e\b|recargo))\b"
            + HASTA_IMPORTE + "(?<importe>" + IMPORTE + ")", OPCIONES);
        private static readonly Regex BASE = new Regex(@"base\s+imponible" + HASTA_IMPORTE + "(?<importe>" + IMPORTE + ")", OPCIONES);
        private static readonly Regex IVA = new Regex(
            @"(?:cuota\s+(?:de\s+)?i\.?v\.?a\.?|total\s+i\.?v\.?a\.?|importe\s+i\.?v\.?a\.?|\bi\.?v\.?a\.?(?:\s*\(?\s*\d{1,2}(?:[.,]\d+)?\s*%\s*\)?)?)"
            + HASTA_IMPORTE + "(?<importe>" + IMPORTE + ")", OPCIONES);

        // ------------------------------------------------------------------ leer el texto

        /// <summary>El NIF sin guiones, puntos ni espacios, en mayúsculas y sin el «ES» del NIF-IVA. Null si queda vacío.</summary>
        public static string NormalizarNif(string nif)
        {
            if (string.IsNullOrWhiteSpace(nif))
            {
                return null;
            }
            string limpio = new string(nif.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if (limpio.Length == 11 && limpio.StartsWith("ES", StringComparison.Ordinal))
            {
                limpio = limpio.Substring(2);
            }
            return limpio.Length == 0 ? null : limpio;
        }

        /// <summary>El número de factura comparable: sin espacios alrededor y en mayúsculas.</summary>
        public static string NormalizarNumero(string numero) => string.IsNullOrWhiteSpace(numero) ? null : numero.Trim().ToUpperInvariant();

        /// <summary>El tipo de documento por las palabras de un texto: el que aparece antes. Null si no hay ninguna.</summary>
        internal static string TipoPorPalabras(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            if (PROFORMA.IsMatch(texto))
            {
                return TIPO_PROFORMA;
            }
            string mejor = null;
            int posicion = int.MaxValue;
            foreach ((string tipo, Regex patron) in TIPOS)
            {
                Match m = patron.Match(texto);
                if (m.Success && m.Index < posicion)
                {
                    mejor = tipo;
                    posicion = m.Index;
                }
            }
            return mejor;
        }

        /// <summary>El nombre del fichero con separadores como espacios («Factura_2026-01.pdf» → «Factura 2026 01 pdf»).</summary>
        private static string NombreComoTexto(string nombre) => Regex.Replace(nombre ?? string.Empty, @"[_\-.]+", " ");

        public static FacturaCorreoLeida Leer(string texto)
        {
            var r = new FacturaCorreoLeida();
            if (string.IsNullOrWhiteSpace(texto))
            {
                return r;
            }
            string t = texto.Replace("\r", string.Empty).Replace(' ', ' ');
            string cabecera = t.Length <= CABECERA ? t : t.Substring(0, CABECERA);
            r.TipoDocumento = PROFORMA.IsMatch(cabecera) ? TIPO_PROFORMA : TipoPorPalabras(cabecera);
            if (r.TipoDocumento == TIPO_FACTURA && RECTIFICATIVA.IsMatch(cabecera))
            {
                r.TipoDocumento = TIPO_RECTIFICATIVA;
            }

            foreach (Match nif in ExtractorFacturaMeta.NIF_ESPANA.Matches(t))
            {
                string valor = NormalizarNif(nif.Groups["nif"].Value);
                if (valor != null && !r.Nifs.Contains(valor))
                {
                    r.Nifs.Add(valor);
                }
            }

            // Se prueba en cada posición (no seguido): el título «FACTURA» seguido de «Nº factura: X» no debe tragarse la etiqueta buena
            for (Match m = NUMERO.Match(t); m.Success; m = NUMERO.Match(t, m.Index + 1))
            {
                string numero = m.Groups["num"].Value;
                if (numero.Any(char.IsDigit) && !PARECE_FECHA.IsMatch(numero) && NormalizarNif(numero) is string n && !r.Nifs.Contains(n))
                {
                    r.NumeroFactura = NormalizarNumero(numero);
                    break;
                }
            }

            Match conEtiqueta = ExtractorFacturaMeta.FECHA_CON_ETIQUETA.Match(t);
            if (conEtiqueta.Success)
            {
                r.Fecha = ExtractorFacturaMeta.Fecha(ExtractorFacturaMeta.FECHA.Match(conEtiqueta.Groups["fecha"].Value));
            }

            r.BaseImponible = UnicoImporte(BASE, t);
            r.ImporteIva = UnicoImporte(IVA, t);
            List<decimal> totales = Importes(TOTAL, t);
            if (totales.Count == 1)
            {
                r.Total = totales[0];
            }
            else if (totales.Count > 1 && r.BaseImponible.HasValue && r.ImporteIva.HasValue)
            {
                decimal suma = r.BaseImponible.Value + r.ImporteIva.Value;
                decimal? casa = totales.Where(x => Math.Abs(x - suma) <= TOLERANCIA).Select(x => (decimal?)x).FirstOrDefault();
                r.Total = casa;
            }
            if (r.Total.HasValue && r.BaseImponible.HasValue && r.ImporteIva.HasValue
                && Math.Abs(r.BaseImponible.Value + r.ImporteIva.Value - r.Total.Value) > TOLERANCIA)
            {
                r.ImportesNoCuadran = true;
            }
            return r;
        }

        private static List<decimal> Importes(Regex patron, string texto) =>
            patron.Matches(texto).Cast<Match>()
                .Select(m => ExtractorFacturaMeta.TryImporte(m.Groups["importe"].Value, out decimal v) ? (decimal?)v : null)
                .Where(v => v.HasValue && v.Value != 0).Select(v => v.Value).Distinct().ToList();

        /// <summary>Solo si todos los importes con esa etiqueta son el mismo (con varios tipos de IVA, nada: no está claro).</summary>
        private static decimal? UnicoImporte(Regex patron, string texto)
        {
            List<decimal> valores = Importes(patron, texto);
            return valores.Count == 1 ? valores[0] : (decimal?)null;
        }

        // ------------------------------------------------------------------ decidir

        /// <summary>
        /// Las direcciones que identifican al remitente: la del correo y, si viene de nuestro dominio (un compañero que reenvía), las de los
        /// «De:» del reenvío. En minúsculas.
        /// </summary>
        public static List<string> DireccionesRemitente(CorreoCompras correo)
        {
            var lista = new List<string>();
            if (correo == null)
            {
                return lista;
            }
            string directa = correo.RemitenteDireccion?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(directa))
            {
                lista.Add(directa);
            }
            if (directa == null || AsignadorPedidosCompra.EsPropio(TextoCorreo.Dominio(directa)))
            {
                lista.AddRange(TextoCorreo.RemitentesOriginales(correo.Texto).Where(d => !lista.Contains(d)));
            }
            return lista;
        }

        /// <summary>Los dominios que sirven para buscar al proveedor (ni gratuitos ni nuestros).</summary>
        public static List<string> DominiosRemitente(CorreoCompras correo) =>
            DireccionesRemitente(correo).Select(TextoCorreo.Dominio)
                .Where(d => d != null && !AsignadorPedidosCompra.EsGratuito(d) && !AsignadorPedidosCompra.EsPropio(d))
                .Distinct().ToList();

        public static bool EsImagen(AdjuntoFacturaCorreo a) =>
            (a?.Tipo ?? string.Empty).Trim().StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(a?.Nombre ?? string.Empty, @"\.(png|jpe?g|gif|bmp|tiff?|webp|heic)$", OPCIONES);

        public static bool EsXml(AdjuntoFacturaCorreo a) =>
            Regex.IsMatch(a?.Nombre ?? string.Empty, @"\.(xml|xsig)$", OPCIONES)
            || Regex.IsMatch((a?.Tipo ?? string.Empty).Trim(), @"^(application|text)/xml$|\+xml$", OPCIONES);

        public static List<PropuestaFacturaCorreo> Decidir(CorreoCompras correo, IEnumerable<AdjuntoFacturaCorreo> adjuntos, DatosFacturasCorreo datos)
        {
            datos = datos ?? new DatosFacturasCorreo();
            bool boletin = correo != null && BoletinComercial.Es(correo);
            return (adjuntos ?? Enumerable.Empty<AdjuntoFacturaCorreo>()).Where(a => a != null)
                .Select(a => DecidirAdjunto(correo, a, datos, boletin)).ToList();
        }

        public static PropuestaFacturaCorreo DecidirAdjunto(CorreoCompras correo, AdjuntoFacturaCorreo a, DatosFacturasCorreo datos, bool boletin = false)
        {
            datos = datos ?? new DatosFacturasCorreo();
            var p = new PropuestaFacturaCorreo
            {
                NombreAdjunto = a.Nombre,
                TipoAdjunto = a.Tipo,
                Tamano = a.Tamano,
                Huella = a.Huella
            };

            if (EsImagen(a))
            {
                return No(p, TIPO_IMAGEN, a.EnLinea ? "Imagen incrustada (firma o logotipo)." : "Es una imagen, no un PDF.");
            }
            if (a.EnLinea)
            {
                return No(p, TIPO_OTRO, "Adjunto incrustado en el cuerpo del correo.");
            }
            if (EsXml(a))
            {
                p.TipoDocumento = TIPO_XML;
                p.Certeza = CertezaFacturaCorreo.Dudosa;
                p.Motivos.Add("Es un XML: puede ser una factura electrónica (Facturae), pero este corte no lee XML.");
                return p;
            }
            if (!LimitesPdfAdjuntos.EsPdf(a.Nombre, a.Tipo))
            {
                return No(p, TIPO_OTRO, "No es un PDF.");
            }
            if (!string.IsNullOrEmpty(a.Huella) && datos.HuellasExistentes.Contains(a.Huella))
            {
                p.Certeza = CertezaFacturaCorreo.YaEsta;
                p.Motivos.Add("Este mismo PDF (misma huella) ya está entre los documentos de proveedor.");
                return p;
            }
            if (boletin)
            {
                return No(p, TIPO_OTRO, "El correo es un boletín o publicidad.");
            }

            string tipoNombre = TipoPorPalabras(NombreComoTexto(a.Nombre));
            if (tipoNombre != null && tipoNombre != TIPO_FACTURA)
            {
                return No(p, tipoNombre, $"El nombre del fichero dice que es {Articulo(tipoNombre)}.");
            }

            if (a.EstadoPdf != EstadoPdfAdjunto.Leido || string.IsNullOrWhiteSpace(a.TextoPdf))
            {
                if (a.Tamano > 0 && a.Tamano < TAMANO_MINIMO_PDF)
                {
                    return No(p, TIPO_OTRO, "PDF demasiado pequeño para ser una factura.");
                }
                p.TipoDocumento = tipoNombre;
                p.Certeza = CertezaFacturaCorreo.Dudosa;
                p.Motivos.Add(MotivoSinTexto(a.EstadoPdf));
                AnadirProveedorPorRemitente(correo, datos, p);
                return p;
            }

            FacturaCorreoLeida leida = Leer(a.TextoPdf);
            string tipo = leida.TipoDocumento;
            bool palabraFactura = PALABRA_FACTURA.IsMatch(a.TextoPdf);
            if (tipo == TIPO_PROFORMA)
            {
                return No(p, tipo, "El documento dice que es una factura proforma.");
            }
            if (tipo != null && tipo != TIPO_FACTURA && tipo != TIPO_RECTIFICATIVA && tipoNombre != TIPO_FACTURA)
            {
                string cabecera = a.TextoPdf.Length <= CABECERA ? a.TextoPdf : a.TextoPdf.Substring(0, CABECERA);
                if (tipo == TIPO_PROFORMA || !PALABRA_FACTURA.IsMatch(cabecera))
                {
                    return No(p, tipo, $"El documento dice que es {Articulo(tipo)}.");
                }
                p.Motivos.Add($"El título habla de {Articulo(tipo)} y también de factura.");
                p.TipoDocumento = tipo;
            }
            else if (tipo == null && !palabraFactura && tipoNombre != TIPO_FACTURA)
            {
                bool pareceFactura = leida.NumeroFactura != null && leida.Total.HasValue && leida.Nifs.Any();
                if (!pareceFactura)
                {
                    return No(p, TIPO_OTRO, "No dice que sea una factura en ningún sitio.");
                }
                p.Motivos.Add("No dice «factura», pero tiene número, total y NIF.");
            }
            p.TipoDocumento = p.TipoDocumento ?? (tipo == TIPO_RECTIFICATIVA ? TIPO_RECTIFICATIVA : TIPO_FACTURA);
            bool esFacturaClara = p.Motivos.Count == 0;

            p.NumeroFactura = leida.NumeroFactura;
            p.Fecha = leida.Fecha;
            p.BaseImponible = leida.BaseImponible;
            p.ImporteIva = leida.ImporteIva;
            p.Total = leida.Total;

            // Proveedor: por el NIF del PDF (sin los nuestros) y por el remitente
            List<string> porNif = leida.Nifs.Where(n => !datos.NifsPropios.Contains(n))
                .SelectMany(n => datos.Proveedores.Where(pr => NormalizarNif(pr.Nif) == n)).Select(pr => pr.Proveedor).Distinct().ToList();
            (List<string> porCorreo, List<string> porDominio) = ProveedoresPorRemitente(correo, datos);
            List<string> porRemitente = porCorreo.Count > 0 ? porCorreo : porDominio;
            string nombreRemitente = porCorreo.Count > 0 ? "Correo" : "Dominio";

            bool conflicto = false;
            bool proveedorPorNif = false;
            if (porNif.Count == 1)
            {
                p.Proveedor = porNif[0];
                proveedorPorNif = true;
                p.PorQueProveedor = "Nif";
                if (porRemitente.Count > 0)
                {
                    if (porRemitente.Contains(porNif[0]))
                    {
                        p.PorQueProveedor = "Nif+" + nombreRemitente;
                    }
                    else
                    {
                        conflicto = true;
                        p.Motivos.Add($"El NIF del PDF es del proveedor {porNif[0]}, pero el remitente es de {string.Join(", ", porRemitente)}.");
                    }
                }
                p.Motivos.Add($"Proveedor {porNif[0]} por el NIF del PDF.");
            }
            else if (porNif.Count > 1)
            {
                conflicto = true;
                p.Motivos.Add($"El PDF trae NIF de varios proveedores ({string.Join(", ", porNif)}).");
            }
            else if (porRemitente.Count == 1)
            {
                p.Proveedor = porRemitente[0];
                p.PorQueProveedor = nombreRemitente;
                p.Motivos.Add(porCorreo.Count > 0
                    ? $"Proveedor {porRemitente[0]} por la dirección del remitente (ningún NIF del PDF es de un proveedor)."
                    : $"Proveedor {porRemitente[0]} por el dominio del remitente (ningún NIF del PDF es de un proveedor).");
            }
            else if (porRemitente.Count > 1)
            {
                p.Motivos.Add($"El remitente es de varios proveedores ({string.Join(", ", porRemitente)}).");
            }
            else
            {
                p.Motivos.Add("No se sabe de qué proveedor es (ni el NIF del PDF ni el remitente).");
            }
            if (p.Proveedor != null)
            {
                ProveedorFacturaCorreo ficha = datos.Proveedores.Where(pr => pr.Proveedor == p.Proveedor)
                    .OrderBy(pr => pr.Empresa == NestoAPI.Models.Constantes.Empresas.EMPRESA_POR_DEFECTO ? 0 : 1).FirstOrDefault();
                p.Empresa = ficha?.Empresa;
                p.NombreProveedor = ficha?.Nombre;
            }

            if (p.NumeroFactura == null)
            {
                p.Motivos.Add("No se lee el número de la factura.");
            }
            if (!p.Total.HasValue)
            {
                p.Motivos.Add("No se lee el total con claridad.");
            }
            if (leida.ImportesNoCuadran)
            {
                p.Motivos.Add("Base imponible + IVA no da el total (¿recargo o retención?).");
            }

            // Adónde iría: la factura o el pedido que ya lleva ese número; si no, el único pedido pendiente cuyo total cuadra
            bool destinoUnico = false;
            bool variosCandidatos = false;
            if (p.Proveedor != null && !conflicto)
            {
                List<DocumentoRegistradoCorreo> registrados = p.NumeroFactura == null ? new List<DocumentoRegistradoCorreo>()
                    : datos.Registrados.Where(d => d.Proveedor == p.Proveedor && MismoNumero(d.NumeroDocumentoProv, p.NumeroFactura)).ToList();
                DocumentoRegistradoCorreo factura = registrados.FirstOrDefault(d => !string.IsNullOrEmpty(d.Factura));
                DocumentoRegistradoCorreo pedido = registrados.FirstOrDefault(d => d.Pedido.HasValue);
                if (factura != null || pedido != null)
                {
                    p.FacturaRegistrada = factura?.Factura;
                    p.PedidoCompra = pedido?.Pedido;
                    p.Empresa = (factura ?? pedido).Empresa;
                    destinoUnico = true;
                    p.Motivos.Add(factura != null
                        ? $"Ya está registrada: factura de compra {factura.Factura} con el número {p.NumeroFactura}."
                        : $"El pedido de compra {pedido.Pedido} ya lleva el número {p.NumeroFactura}.");
                }
                else if (p.Total.HasValue)
                {
                    List<PedidoPendienteFacturarCorreo> cuadran = datos.PedidosPendientes
                        .Where(x => x.Proveedor == p.Proveedor && Math.Abs(x.Total - p.Total.Value) <= TOLERANCIA)
                        .GroupBy(x => x.Pedido).Select(g => g.First()).ToList();
                    if (cuadran.Count == 1)
                    {
                        p.PedidoCompra = cuadran[0].Pedido;
                        p.Empresa = cuadran[0].Empresa;
                        destinoUnico = true;
                        p.Motivos.Add($"El pedido de compra {cuadran[0].Pedido} está pendiente de facturar y su total cuadra ({Importe(p.Total.Value)}).");
                    }
                    else if (cuadran.Count > 1)
                    {
                        variosCandidatos = true;
                        p.Candidatos = cuadran.Select(x => x.Pedido).OrderBy(x => x).ToList();
                        p.Motivos.Add($"Varios pedidos pendientes cuadran con el total ({string.Join(", ", p.Candidatos)}): no se propone ninguno.");
                    }
                    else
                    {
                        p.Motivos.Add("Ningún pedido pendiente de facturar de ese proveedor cuadra con el total.");
                    }
                }
            }

            bool basico = esFacturaClara && p.Proveedor != null && !conflicto && p.NumeroFactura != null && p.Total.HasValue && !variosCandidatos;
            if (basico && proveedorPorNif && destinoUnico && !leida.ImportesNoCuadran)
            {
                p.Certeza = CertezaFacturaCorreo.Segura;
            }
            else if (basico)
            {
                p.Certeza = CertezaFacturaCorreo.Probable;
            }
            else
            {
                p.Certeza = CertezaFacturaCorreo.Dudosa;
            }
            return p;
        }

        /// <summary>Proveedores por la dirección exacta de un contacto y, aparte, por el dominio (contactos o web).</summary>
        internal static (List<string> PorCorreo, List<string> PorDominio) ProveedoresPorRemitente(CorreoCompras correo, DatosFacturasCorreo datos)
        {
            List<string> direcciones = DireccionesRemitente(correo);
            List<string> dominios = DominiosRemitente(correo);
            List<string> porCorreo = datos.Contactos
                .Where(c => !string.IsNullOrWhiteSpace(c.Correo) && direcciones.Contains(c.Correo.Trim().ToLowerInvariant()))
                .Select(c => c.Proveedor).Distinct().ToList();
            List<string> porDominio = dominios.Count == 0 ? new List<string>() : datos.Contactos
                .Where(c => dominios.Any(d => TextoCorreo.HostDe(TextoCorreo.Dominio(c.Correo), d)))
                .Select(c => c.Proveedor)
                .Concat(datos.Proveedores.Where(pr => dominios.Any(d => TextoCorreo.HostDe(AsignadorPedidosCompra.DominioWeb(pr.Web), d)))
                    .Select(pr => pr.Proveedor))
                .Distinct().ToList();
            return (porCorreo, porDominio);
        }

        private static void AnadirProveedorPorRemitente(CorreoCompras correo, DatosFacturasCorreo datos, PropuestaFacturaCorreo p)
        {
            (List<string> porCorreo, List<string> porDominio) = ProveedoresPorRemitente(correo, datos);
            List<string> lista = porCorreo.Count > 0 ? porCorreo : porDominio;
            if (lista.Count == 1)
            {
                p.Proveedor = lista[0];
                p.PorQueProveedor = porCorreo.Count > 0 ? "Correo" : "Dominio";
                ProveedorFacturaCorreo ficha = datos.Proveedores.FirstOrDefault(pr => pr.Proveedor == lista[0]);
                p.Empresa = ficha?.Empresa;
                p.NombreProveedor = ficha?.Nombre;
                p.Motivos.Add($"Proveedor {lista[0]} por el remitente.");
            }
        }

        /// <summary>El NºDocumentoProv de la tabla (char 20) contra el número leído: igual, o los últimos 20 caracteres si no cabía.</summary>
        internal static bool MismoNumero(string enTabla, string leido)
        {
            string a = NormalizarNumero(enTabla);
            string b = NormalizarNumero(leido);
            if (a == null || b == null)
            {
                return false;
            }
            return a == b || (b.Length > 20 && a == b.Substring(b.Length - 20));
        }

        /// <summary>Las variantes del número para buscarlo en NºDocumentoProv (entero y, si no cabe en 20, sus últimos 20).</summary>
        public static List<string> VariantesNumero(string numero)
        {
            string n = NormalizarNumero(numero);
            var lista = new List<string>();
            if (n == null)
            {
                return lista;
            }
            lista.Add(n);
            if (n.Length > 20)
            {
                lista.Add(n.Substring(n.Length - 20));
            }
            return lista;
        }

        private static PropuestaFacturaCorreo No(PropuestaFacturaCorreo p, string tipo, string motivo)
        {
            p.Certeza = CertezaFacturaCorreo.NoEsFactura;
            p.TipoDocumento = tipo;
            p.Motivos.Add(motivo);
            return p;
        }

        private static string MotivoSinTexto(EstadoPdfAdjunto? estado)
        {
            switch (estado)
            {
                case EstadoPdfAdjunto.SinTexto:
                    return "El PDF no tiene texto (escaneado): no se puede leer.";
                case EstadoPdfAdjunto.Ilegible:
                    return "El PDF no se ha podido abrir (dañado o cifrado).";
                case EstadoPdfAdjunto.Grande:
                    return "El PDF es demasiado grande: no se ha descargado.";
                default:
                    return "El PDF no se ha descargado.";
            }
        }

        private static string Articulo(string tipo)
        {
            switch (tipo)
            {
                case TIPO_ALBARAN:
                    return "un albarán";
                case TIPO_PEDIDO:
                    return "un pedido";
                case TIPO_PRESUPUESTO:
                    return "un presupuesto";
                case TIPO_PROFORMA:
                    return "una factura proforma";
                case TIPO_FACTURA:
                    return "una factura";
                default:
                    return "otro documento";
            }
        }

        internal static string Importe(decimal importe) => importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
    }
}
