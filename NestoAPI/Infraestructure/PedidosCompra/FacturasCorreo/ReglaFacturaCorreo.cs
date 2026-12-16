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
        /// <summary>De dónde sale el número: «Asunto», «Fichero» (confirmado en el PDF) o «Etiqueta» (del PDF). Null si no hay.</summary>
        public string OrigenNumero { get; set; }
        /// <summary>Los importes salen de la terna por columnas (base × tipo = cuota y base + cuota = total), no de sus etiquetas.</summary>
        public bool ImportesPorColumnas { get; set; }
        /// <summary>El tipo de IVA de la terna (21, 10 o 4); null si los importes no salen por columnas o hay varios tipos.</summary>
        public decimal? TipoIva { get; set; }
        /// <summary>Factura a cero: dice «total» y todos sus importes son 0,00.</summary>
        public bool TotalCero { get; set; }
        /// <summary>Los números de 6 cifras del texto (pueden ser nuestros pedidos de compra; la regla solo usa los del proveedor).</summary>
        public List<int> NumerosSeisCifras { get; set; } = new List<int>();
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

        /// <summary>NIF con un separador tras la letra («B-61905519», «B.61905519»), que <see cref="ExtractorFacturaMeta.NIF_ESPANA"/> no ve.</summary>
        private static readonly Regex NIF_CON_SEPARADOR = new Regex(@"\b(?<letra>[ABCDEFGHJKLMNPQRSUVW])[\-. ](?<resto>\d{7}[0-9A-J])\b", OPCIONES);

        /// <summary>Señales fuertes de factura en cualquier parte del documento (no solo en la cabecera).</summary>
        private static readonly Regex FACTURA_FUERTE = new Regex(
            @"\btotal\s+factura\b|n[º°o]\.?\s*(?:de\s+)?factura\b|\bn[uú]m(?:ero|\.)?\s*(?:de\s+)?factura\b|\bfecha\s+(?:de\s+)?factura\b|\bfactura\s+de\s+venta\b|\bventas\s*-\s*factura\b|^\s*factura\s*$",
            OPCIONES | RegexOptions.Multiline);
        /// <summary>Lo que sigue a «Albarán» cuando es una referencia a un albarán («Albarán SC/162780», «Albarán: 220671», «Albarán A1/260818»).</summary>
        private static readonly Regex REFERENCIA_ALBARAN = new Regex(@"\G\s*(?:n[º°o]\.?\s*)?:?\s*[A-Z]{0,4}[\-/]?\d", OPCIONES);
        /// <summary>«FAC_…», «FRA-…» en el nombre del fichero: abreviaturas de factura.</summary>
        private static readonly Regex ABREVIATURA_FACTURA_FICHERO = new Regex(@"^\s*(?:fac|fact|fra)\b", OPCIONES);

        /// <summary>Un código (letras, cifras y separadores - / .).</summary>
        private const string CODIGO = @"[A-Z0-9]+(?:[\-/.][A-Z0-9]+)*";
        private static readonly Regex TOKEN = new Regex(CODIGO, OPCIONES);
        /// <summary>El número que sigue a «Factura», «Factura venta», «Factura número», «Nº»… en el asunto o el nombre del fichero.</summary>
        private static readonly Regex TRAS_FACTURA = new Regex(
            @"(?:\bfactura|\binvoice|\bfra\.?|n[º°]\.?)(?:\s+(?:de\s+)?(?:ventas?|compra|n[º°o]\.?|n[uú]m(?:ero|\.)?|number|no\.?|electr[oó]nica|elec\.?))*\s*[:#]?\s*(?<num>" + CODIGO + ")",
            OPCIONES);
        /// <summary>Mínimo de letras y cifras de un número candidato del asunto o del fichero (menos, demasiadas casualidades).</summary>
        public const int LONGITUD_MINIMA_CANDIDATO = 5;
        private static readonly Regex FECHA_NUMERICA = new Regex(@"^\d{1,2}[/\-.]\d{1,2}[/\-.]\d{2,4}", OPCIONES);
        private static readonly Regex FECHA_TRAS_NUMERO = new Regex(@"\G[ \t]{0,3}\n?[ \t]{0,3}(?<dia>\d{1,2})/(?<mes>\d{1,2})/(?<anio>\d{4})(?!\d)", OPCIONES);
        private static readonly Regex FECHA_ANTES_NUMERO = new Regex(@"(?<!\d)(?<dia>\d{1,2})/(?<mes>\d{1,2})/(?<anio>\d{4})[ \t]{1,3}$", OPCIONES);
        /// <summary>La fecha pegada delante de su etiqueta («11/12/2026Fecha:»).</summary>
        private static readonly Regex FECHA_ANTES_ETIQUETA = new Regex(@"(?<!\d)(?<dia>\d{1,2})/(?<mes>\d{1,2})/(?<anio>\d{4})\s*fecha\b", OPCIONES);

        /// <summary>
        /// Un importe con dos decimales, con coma («1.769,89») o con punto («327.55», «4,219.77»). Nunca parte de una cifra mayor, de una
        /// fecha con puntos ni de un número con tres decimales.
        /// </summary>
        private static readonly Regex IMPORTE_COLUMNA = new Regex(
            @"(?<![\d.,])(?<coma>-?(?:\d{1,3}(?:\.\d{3})+|\d+),\d{2})(?![.,]?\d)|(?<![\d.,])(?<punto>-?(?:\d{1,3}(?:,\d{3})+|\d+)\.\d{2})(?![.,]?\d)",
            OPCIONES);
        /// <summary>Un tipo de IVA sin decimales con su «%» («21%», «10 %»).</summary>
        private static readonly Regex TIPO_PORCENTAJE = new Regex(@"(?<![\d.,])(?<tipo>21|10|4)\s*%", OPCIONES);
        /// <summary>Los tipos de IVA que se buscan en la terna por columnas (el 0 % solo con etiqueta: con 0 cuadra cualquier cosa).</summary>
        private static readonly decimal[] TIPOS_IVA = { 21m, 10m, 4m };
        private static readonly Regex PALABRA_TOTAL = new Regex(@"\btotal", OPCIONES);
        private static readonly Regex SEIS_CIFRAS = new Regex(@"(?<!\d)\d{6}(?!\d)", OPCIONES);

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

        /// <summary>El tipo por el nombre del fichero: sus palabras y, si no hay, las abreviaturas «FAC_», «FRA-»… del principio.</summary>
        internal static string TipoPorNombre(string nombre)
        {
            string comoTexto = NombreComoTexto(nombre);
            return TipoPorPalabras(comoTexto) ?? (ABREVIATURA_FACTURA_FICHERO.IsMatch(comoTexto) ? TIPO_FACTURA : null);
        }

        /// <summary>Compatibilidad: sin asunto ni nombre de fichero.</summary>
        public static FacturaCorreoLeida Leer(string texto) => Leer(texto, null, null);

        /// <summary>
        /// Lee el texto de un PDF. El asunto del correo y el nombre del fichero solo sirven para proponer el número, que además tiene que
        /// aparecer en el PDF (con cualquier separador: «F1/260765» = «F1-260765»).
        /// </summary>
        public static FacturaCorreoLeida Leer(string texto, string asunto, string nombreFichero)
        {
            var r = new FacturaCorreoLeida();
            if (string.IsNullOrWhiteSpace(texto))
            {
                return r;
            }
            string t = texto.Replace("\r", string.Empty).Replace(' ', ' ');
            string cabecera = t.Length <= CABECERA ? t : t.Substring(0, CABECERA);
            r.TipoDocumento = PROFORMA.IsMatch(cabecera) ? TIPO_PROFORMA : TipoPorPalabras(cabecera);
            if (r.TipoDocumento == TIPO_ALBARAN && AlbaranSoloComoReferencia(t) && FACTURA_FUERTE.IsMatch(t))
            {
                // Factura que cita sus albaranes antes que su título («Albarán SC/162780 de fecha…» … «TOTAL FACTURA»)
                r.TipoDocumento = TIPO_FACTURA;
            }
            if (r.TipoDocumento == TIPO_FACTURA && RECTIFICATIVA.IsMatch(cabecera))
            {
                r.TipoDocumento = TIPO_RECTIFICATIVA;
            }

            foreach (Match nif in ExtractorFacturaMeta.NIF_ESPANA.Matches(t))
            {
                AnadirNif(r, nif.Groups["nif"].Value);
            }
            foreach (Match nif in NIF_CON_SEPARADOR.Matches(t))
            {
                AnadirNif(r, nif.Groups["letra"].Value + nif.Groups["resto"].Value);
            }

            (string numero, int inicio, int fin, string origen) = BuscarNumero(t, asunto, nombreFichero, r.Nifs);
            if (numero != null)
            {
                r.NumeroFactura = NormalizarNumero(numero);
                r.OrigenNumero = origen;
                r.Fecha = FechaJuntoAlNumero(t, inicio, fin);
            }

            if (!r.Fecha.HasValue)
            {
                Match conEtiqueta = ExtractorFacturaMeta.FECHA_CON_ETIQUETA.Match(t);
                if (conEtiqueta.Success)
                {
                    r.Fecha = ExtractorFacturaMeta.Fecha(ExtractorFacturaMeta.FECHA.Match(conEtiqueta.Groups["fecha"].Value));
                }
            }
            if (!r.Fecha.HasValue)
            {
                r.Fecha = FechaDe(FECHA_ANTES_ETIQUETA.Match(t));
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

            // Si las etiquetas no dan unos importes que cuadran, la terna por columnas (base × tipo = cuota, base + cuota = total)
            bool etiquetasCuadran = r.Total.HasValue && r.BaseImponible.HasValue && r.ImporteIva.HasValue && !r.ImportesNoCuadran;
            if (!etiquetasCuadran)
            {
                TernaIva terna = BuscarTerna(t);
                // Una etiqueta «total» que da otro importe manda (la terna sería casualidad), salvo que dé la base («SUMA TOTAL 605,27»)
                if (terna != null && totales.All(x => x == terna.Total || x == terna.Base))
                {
                    r.BaseImponible = terna.Base;
                    r.ImporteIva = terna.Cuota;
                    r.Total = terna.Total;
                    r.TipoIva = terna.Tipo == 0 ? (decimal?)null : terna.Tipo;
                    r.ImportesPorColumnas = true;
                    r.ImportesNoCuadran = false;
                }
            }

            // Factura a cero (una cesta de regalo): dice «total» y todos sus importes son 0,00
            if (!r.Total.HasValue && totales.Count == 0 && PALABRA_TOTAL.IsMatch(t))
            {
                List<decimal> todos = ImportesColumna(t).Select(x => x.Valor).ToList();
                if (todos.Count > 0 && todos.All(x => x == 0))
                {
                    r.Total = 0;
                    r.BaseImponible = 0;
                    r.ImporteIva = 0;
                    r.TotalCero = true;
                    r.ImportesNoCuadran = false;
                }
            }

            foreach (Match m in SEIS_CIFRAS.Matches(t))
            {
                int n = int.Parse(m.Value, CultureInfo.InvariantCulture);
                if (!r.NumerosSeisCifras.Contains(n))
                {
                    r.NumerosSeisCifras.Add(n);
                }
            }
            return r;
        }

        private static void AnadirNif(FacturaCorreoLeida r, string nif)
        {
            string valor = NormalizarNif(nif);
            if (valor != null && !r.Nifs.Contains(valor))
            {
                r.Nifs.Add(valor);
            }
        }

        /// <summary>Todas las veces que el documento dice «albarán» es para citar uno («Albarán SC/162780», «Albarán: 220671»), no de título.</summary>
        private static bool AlbaranSoloComoReferencia(string t)
        {
            Regex albaran = TIPOS.First(x => x.Tipo == TIPO_ALBARAN).Patron;
            MatchCollection menciones = albaran.Matches(t);
            return menciones.Count > 0 && menciones.Cast<Match>().All(m => REFERENCIA_ALBARAN.Match(t, m.Index + m.Length).Success);
        }

        // ------------------------------------------------------------------ el número

        /// <summary>
        /// El número de la factura, por este orden: el que sigue a «Factura…» en el asunto o en el nombre del fichero y aparece en el PDF; el
        /// de la etiqueta del PDF («Nº factura: X»); cualquier otro código del asunto o del fichero que aparezca en el PDF. Devuelve la forma
        /// del PDF y dónde está (para la fecha pegada).
        /// </summary>
        private static (string Numero, int Inicio, int Fin, string Origen) BuscarNumero(string t, string asunto, string nombreFichero, List<string> nifs)
        {
            string fichero = Regex.Replace(nombreFichero ?? string.Empty, @"\.[A-Za-z0-9]{2,4}$", string.Empty).Replace('_', ' ');

            foreach ((string fuente, string origen) in new[] { (asunto, "Asunto"), (fichero, "Fichero") })
            {
                foreach (Match m in TRAS_FACTURA.Matches(fuente ?? string.Empty))
                {
                    if (EsCandidato(m.Groups["num"].Value, nifs, admiteSeisCifras: true) && EnElPdf(t, m.Groups["num"].Value) is Match enPdf)
                    {
                        return (enPdf.Value, enPdf.Index, enPdf.Index + enPdf.Length, origen);
                    }
                }
            }

            // Se prueba en cada posición (no seguido): el título «FACTURA» seguido de «Nº factura: X» no debe tragarse la etiqueta buena
            for (Match m = NUMERO.Match(t); m.Success; m = NUMERO.Match(t, m.Index + 1))
            {
                string numero = m.Groups["num"].Value;
                if (numero.Any(char.IsDigit) && !PARECE_FECHA.IsMatch(numero) && !FECHA_NUMERICA.IsMatch(numero)
                    && NormalizarNif(numero) is string n && !nifs.Contains(n))
                {
                    Group g = m.Groups["num"];
                    return (numero, g.Index, g.Index + g.Length, "Etiqueta");
                }
            }

            foreach ((string fuente, string origen) in new[] { (asunto, "Asunto"), (fichero, "Fichero") })
            {
                foreach (Match m in TOKEN.Matches(fuente ?? string.Empty))
                {
                    if (EsCandidato(m.Value, nifs, admiteSeisCifras: false) && EnElPdf(t, m.Value) is Match enPdf)
                    {
                        return (enPdf.Value, enPdf.Index, enPdf.Index + enPdf.Length, origen);
                    }
                }
            }
            return (null, -1, -1, null);
        }

        /// <summary>
        /// Un código del asunto o del fichero que puede ser el número: con alguna cifra, 5 letras o cifras como poco, que no sea una fecha ni un
        /// NIF del PDF. Fuera de «Factura X», un número suelto de 6 cifras no (suele ser nuestro pedido).
        /// </summary>
        private static bool EsCandidato(string codigo, List<string> nifs, bool admiteSeisCifras)
        {
            string alfanumerico = SoloLetrasYCifras(codigo);
            if (alfanumerico.Length < LONGITUD_MINIMA_CANDIDATO || !alfanumerico.Any(char.IsDigit))
            {
                return false;
            }
            if (FECHA_NUMERICA.IsMatch(codigo) || PARECE_FECHA.IsMatch(codigo) || EsFechaPegada(alfanumerico))
            {
                return false;
            }
            if (nifs.Contains(alfanumerico.ToUpperInvariant()) || (NormalizarNif(codigo) is string n && nifs.Contains(n)))
            {
                return false;
            }
            return admiteSeisCifras || !(alfanumerico.Length == 6 && alfanumerico.All(char.IsDigit));
        }

        /// <summary>«11122026» (ddMMyyyy) o «20261211» (yyyyMMdd), con un año de este siglo («26109788» no es el 26/10/9788).</summary>
        private static bool EsFechaPegada(string alfanumerico)
        {
            if (alfanumerico.Length != 8 || !alfanumerico.All(char.IsDigit))
            {
                return false;
            }
            bool Valida(string formato) => DateTime.TryParseExact(alfanumerico, formato, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime f)
                && f.Year >= 2000 && f.Year < 2100;
            return Valida("ddMMyyyy") || Valida("yyyyMMdd");
        }

        /// <summary>
        /// El código en el texto del PDF con cualquier separador entre sus letras y cifras («FA151997» → «FA-151997»), sin ser parte de un
        /// código mayor; por la derecha puede ir pegado a una fecha («2026/00775114/12/2026»).
        /// </summary>
        internal static Match EnElPdf(string texto, string codigo)
        {
            string alfanumerico = SoloLetrasYCifras(codigo);
            if (alfanumerico.Length == 0 || string.IsNullOrEmpty(texto))
            {
                return null;
            }
            string patron = @"(?<![A-Z0-9])" + string.Join(@"[\-/. ]?", alfanumerico.Select(c => Regex.Escape(c.ToString())))
                + @"(?:(?![A-Z0-9])|(?=\d{1,2}[/\-.]\d{1,2}[/\-.]\d{2,4}))";
            Match m = Regex.Match(texto, patron, OPCIONES);
            return m.Success ? m : null;
        }

        private static string SoloLetrasYCifras(string valor) => new string((valor ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

        /// <summary>La fecha pegada al número: justo detrás («FAC-00126-03408\n14/12/2026», «2026/00775114/12/2026») o delante en su línea.</summary>
        private static DateTime? FechaJuntoAlNumero(string t, int inicio, int fin)
        {
            if (inicio < 0)
            {
                return null;
            }
            DateTime? detras = FechaDe(FECHA_TRAS_NUMERO.Match(t, fin));
            if (detras.HasValue)
            {
                return detras;
            }
            int inicioLinea = t.LastIndexOf('\n', Math.Max(0, inicio - 1)) + 1;
            if (inicio <= 0 || inicioLinea > inicio)
            {
                return null;
            }
            return FechaDe(FECHA_ANTES_NUMERO.Match(t.Substring(inicioLinea, inicio - inicioLinea)));
        }

        private static DateTime? FechaDe(Match m)
        {
            if (m == null || !m.Success)
            {
                return null;
            }
            int dia = int.Parse(m.Groups["dia"].Value, CultureInfo.InvariantCulture);
            int mes = int.Parse(m.Groups["mes"].Value, CultureInfo.InvariantCulture);
            int anio = int.Parse(m.Groups["anio"].Value, CultureInfo.InvariantCulture);
            if (anio < 2000 || anio > 2100 || mes < 1 || mes > 12 || dia < 1 || dia > DateTime.DaysInMonth(anio, mes))
            {
                return null;
            }
            return new DateTime(anio, mes, dia);
        }

        // ------------------------------------------------------------------ los importes por columnas

        internal class TernaIva
        {
            public decimal Base { get; set; }
            public decimal Tipo { get; set; }
            public decimal Cuota { get; set; }
            public decimal Total => Base + Cuota;
        }

        private class ImporteEnTexto
        {
            public decimal Valor { get; set; }
            public int Indice { get; set; }
        }

        private static List<ImporteEnTexto> ImportesColumna(string texto)
        {
            var lista = new List<ImporteEnTexto>();
            foreach (Match m in IMPORTE_COLUMNA.Matches(texto ?? string.Empty))
            {
                string valor = m.Groups["coma"].Success
                    ? m.Groups["coma"].Value.Replace(".", string.Empty).Replace(',', '.')
                    : m.Groups["punto"].Value.Replace(",", string.Empty);
                if (decimal.TryParse(valor, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v))
                {
                    lista.Add(new ImporteEnTexto { Valor = v, Indice = m.Index });
                }
            }
            return lista;
        }

        /// <summary>
        /// La terna del cuadro de IVA leída por columnas: en UNA línea la base, el tipo (21, 10 o 4, escrito aparte) y la cuota = base × tipo
        /// al céntimo; y en cualquier sitio del documento el total = base + cuota. Con varios tipos de IVA, la suma de las bases y de las
        /// cuotas tiene que dar un importe del documento. Si cuadran varias, la de total mayor. Null si no hay ninguna.
        /// </summary>
        internal static TernaIva BuscarTerna(string texto)
        {
            if (string.IsNullOrEmpty(texto))
            {
                return null;
            }
            List<ImporteEnTexto> todos = ImportesColumna(texto);
            var valores = new HashSet<decimal>(todos.Select(x => x.Valor));
            var parciales = new List<TernaIva>();
            foreach (string linea in texto.Split('\n'))
            {
                List<ImporteEnTexto> importes = ImportesColumna(linea);
                var tipos = importes.Where(x => TIPOS_IVA.Contains(x.Valor)).Select(x => (x.Valor, x.Indice)).ToList();
                tipos.AddRange(TIPO_PORCENTAJE.Matches(linea).Cast<Match>()
                    .Select(m => (decimal.Parse(m.Groups["tipo"].Value, CultureInfo.InvariantCulture), m.Index)));
                foreach ((decimal tipo, int indiceTipo) in tipos)
                {
                    foreach (ImporteEnTexto baseImponible in importes.Where(x => x.Indice != indiceTipo && x.Valor != 0))
                    {
                        decimal cuota = Math.Round(baseImponible.Valor * tipo / 100m, 2, MidpointRounding.AwayFromZero);
                        bool hayCuota = importes.Any(x => x.Indice != indiceTipo && x.Indice != baseImponible.Indice && x.Valor == cuota);
                        if (hayCuota && !parciales.Any(p => p.Base == baseImponible.Valor && p.Tipo == tipo))
                        {
                            parciales.Add(new TernaIva { Base = baseImponible.Valor, Tipo = tipo, Cuota = cuota });
                        }
                    }
                }
            }
            if (parciales.Count == 0)
            {
                return null;
            }
            // Varios tipos de IVA (uno por tipo): la suma tiene que estar en el documento
            if (parciales.Select(p => p.Tipo).Distinct().Count() == parciales.Count && parciales.Count > 1)
            {
                decimal bases = parciales.Sum(p => p.Base);
                decimal cuotas = parciales.Sum(p => p.Cuota);
                if (valores.Contains(bases + cuotas))
                {
                    return new TernaIva { Base = bases, Tipo = 0, Cuota = cuotas };
                }
            }
            return parciales.Where(p => valores.Contains(p.Total)).OrderByDescending(p => p.Total).FirstOrDefault();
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

            string tipoNombre = TipoPorNombre(a.Nombre);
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

            FacturaCorreoLeida leida = Leer(a.TextoPdf, correo?.Asunto, a.Nombre);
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
            if (leida.OrigenNumero == "Asunto" || leida.OrigenNumero == "Fichero")
            {
                p.Motivos.Add($"El número sale del {(leida.OrigenNumero == "Asunto" ? "asunto" : "nombre del fichero")} y está en el PDF.");
            }
            if (leida.ImportesPorColumnas)
            {
                p.Motivos.Add(leida.TipoIva.HasValue
                    ? $"Importes por columnas: base {Importe(leida.BaseImponible.Value)} al {leida.TipoIva.Value:0} % = IVA {Importe(leida.ImporteIva.Value)}; total {Importe(leida.Total.Value)}."
                    : $"Importes por columnas con varios tipos de IVA: base {Importe(leida.BaseImponible.Value)} + IVA {Importe(leida.ImporteIva.Value)} = total {Importe(leida.Total.Value)}.");
            }
            if (leida.TotalCero)
            {
                p.Motivos.Add("Factura a cero: todos sus importes son 0,00.");
            }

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
            if (porRemitente.Count > 1 && porNif.Count == 0)
            {
                // El mismo dominio en varias fichas: desempata el nombre del proveedor en el PDF o en el asunto (si sale uno solo)
                List<string> porNombre = ProveedoresPorNombre(porRemitente, datos, a.TextoPdf + "\n" + correo?.Asunto);
                if (porNombre.Count == 1)
                {
                    p.Motivos.Add($"El remitente es de varios proveedores ({string.Join(", ", porRemitente)}); el nombre del {porNombre[0]} sale en el documento.");
                    porRemitente = porNombre;
                    nombreRemitente += "+Nombre";
                }
            }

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
                else if (p.Total.HasValue && p.Total.Value == 0)
                {
                    p.Motivos.Add("Con total 0,00 no se busca el pedido por el importe.");
                }
                else if (p.Total.HasValue)
                {
                    // Nuestro nº de pedido citado en el documento (solo si es un pendiente de ESE proveedor)
                    List<PedidoPendienteFacturarCorreo> citados = datos.PedidosPendientes
                        .Where(x => x.Proveedor == p.Proveedor && leida.NumerosSeisCifras.Contains(x.Pedido))
                        .GroupBy(x => x.Pedido).Select(g => g.First()).OrderBy(x => x.Pedido).ToList();
                    List<PedidoPendienteFacturarCorreo> cuadran = datos.PedidosPendientes
                        .Where(x => x.Proveedor == p.Proveedor && Math.Abs(x.Total - p.Total.Value) <= TOLERANCIA)
                        .GroupBy(x => x.Pedido).Select(g => g.First()).ToList();
                    List<PedidoPendienteFacturarCorreo> citadosQueCuadran = cuadran.Where(x => citados.Any(c => c.Pedido == x.Pedido)).ToList();
                    if (citadosQueCuadran.Count == 1)
                    {
                        cuadran = citadosQueCuadran;
                        p.Motivos.Add($"El documento cita nuestro pedido {cuadran[0].Pedido}.");
                    }
                    if (cuadran.Count == 0 && citados.Count == 1)
                    {
                        // Lo cita pero no cuadra (portes, parte servida…): se propone, sin ser destino seguro
                        p.PedidoCompra = citados[0].Pedido;
                        p.Empresa = citados[0].Empresa;
                        p.Motivos.Add($"El documento cita nuestro pedido {citados[0].Pedido}, pendiente de facturar, pero su total ({Importe(citados[0].Total)}) no cuadra con el de la factura.");
                    }
                    else if (cuadran.Count == 0 && citados.Count > 1)
                    {
                        p.Candidatos = citados.Select(x => x.Pedido).ToList();
                        decimal suma = citados.Sum(x => x.Total);
                        p.Motivos.Add(Math.Abs(suma - p.Total.Value) <= TOLERANCIA
                            ? $"El documento cita nuestros pedidos {string.Join(", ", p.Candidatos)}, pendientes de facturar, y entre todos cuadran con el total."
                            : $"El documento cita nuestros pedidos {string.Join(", ", p.Candidatos)}, pendientes de facturar; entre todos suman {Importe(suma)}.");
                    }
                    else if (cuadran.Count == 1)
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
                .Where(c => NormalizarCorreo(c.Correo) is string correoContacto && direcciones.Contains(correoContacto))
                .Select(c => c.Proveedor).Distinct().ToList();
            List<string> porDominio = dominios.Count == 0 ? new List<string>() : datos.Contactos
                .Where(c => dominios.Any(d => TextoCorreo.HostDe(TextoCorreo.Dominio(NormalizarCorreo(c.Correo)), d)))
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
            string claveA = ClaveNumero(a);
            return a == b || (b.Length > 20 && a == b.Substring(b.Length - 20))
                || (claveA.Length > 0 && ClavesNumero(b).Contains(claveA));
        }

        /// <summary>
        /// El número sin los separadores - / . _ ni espacios, en mayúsculas: «F1/260765» = «F1-260765» = «F1260765». Lo mismo que hace
        /// <see cref="RepositorioFacturasCorreoSombraSql.NUMERO_NORMALIZADO"/> con NºDocumentoProv.
        /// </summary>
        public static string ClaveNumero(string numero) =>
            Regex.Replace(NormalizarNumero(numero) ?? string.Empty, @"[\-/._ ]", string.Empty);

        /// <summary>Las claves del número para buscarlo en NºDocumentoProv sin separadores (entero y, si no cabe en 20, sus últimos 20).</summary>
        public static List<string> ClavesNumero(string numero) =>
            VariantesNumero(numero).Select(ClaveNumero).Where(x => x.Length > 0).Distinct().ToList();

        /// <summary>La dirección de correo sin espacios, tabuladores ni saltos de línea (hay contactos con un salto de línea pegado) y en minúsculas.</summary>
        public static string NormalizarCorreo(string correo)
        {
            if (string.IsNullOrWhiteSpace(correo))
            {
                return null;
            }
            string limpio = new string(correo.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray()).ToLowerInvariant();
            return limpio.Length == 0 ? null : limpio;
        }

        private static readonly HashSet<string> FORMAS_SOCIALES = new HashSet<string>(StringComparer.Ordinal)
        {
            "SL", "SA", "SLU", "SAU", "SLL", "SLP", "SLNE", "SC", "SCP", "CB", "SCOOP", "COOP", "SOCIEDAD", "LIMITADA", "ANONIMA", "UNIPERSONAL",
            "LTD", "LTDA", "GMBH", "SRL", "SPA", "SAS", "SARL", "BV", "INC", "LLC", "CO", "DE", "DEL", "LA", "LAS", "LOS", "Y", "THE", "AND"
        };

        /// <summary>Las palabras que identifican a un proveedor por su nombre (sin la forma social ni palabras de menos de 3 letras).</summary>
        internal static List<string> PalabrasNombre(string nombre) =>
            TextoCorreo.Normalizar(Regex.Replace(nombre ?? string.Empty, @"\.(?=[A-Za-z]\.|\s|$)", string.Empty))
                .Split(' ').Where(w => w.Length >= 3 && !FORMAS_SOCIALES.Contains(w)).Distinct().ToList();

        /// <summary>
        /// De esos proveedores, los que tienen TODAS las palabras de su nombre (al menos 5 letras en total) en el texto. Sirve para desempatar
        /// un dominio que está en varias fichas.
        /// </summary>
        internal static List<string> ProveedoresPorNombre(IEnumerable<string> proveedores, DatosFacturasCorreo datos, string texto)
        {
            var palabrasTexto = new HashSet<string>(TextoCorreo.Normalizar(texto).Split(' '), StringComparer.Ordinal);
            return (proveedores ?? Enumerable.Empty<string>()).Distinct().Where(pr => datos.Proveedores.Where(f => f.Proveedor == pr).Any(f =>
            {
                List<string> palabras = PalabrasNombre(f.Nombre);
                return palabras.Sum(w => w.Length) >= 5 && palabras.All(palabrasTexto.Contains);
            })).ToList();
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
