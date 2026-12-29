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
        /// <summary>
        /// 16/12/26: el total de la factura registrada (SUM(Importe) de ExtractoProveedor, TipoApunte 1, con su NºDocumento; un abono en
        /// negativo). Null en los pedidos o si no hay apunte.
        /// </summary>
        public decimal? Total { get; set; }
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
        /// <summary>16/12/26: el título dice que es un abono o rectificativa (los importes van en negativo).</summary>
        public bool TituloAbono { get; set; }
        /// <summary>Los números de 6 cifras del texto (pueden ser nuestros pedidos de compra; la regla solo usa los del proveedor).</summary>
        public List<int> NumerosSeisCifras { get; set; } = new List<int>();
        /// <summary>
        /// NestoAPI#935: base y cuota de cada tipo de IVA (con su signo). Vacía si no se sabe: el tipo no está claro o los importes no cuadran.
        /// </summary>
        public List<ImporteTipoIvaLeido> ImportesPorTipo { get; set; } = new List<ImporteTipoIvaLeido>();
        /// <summary>NestoAPI#935: de dónde sale la fecha: «Numero» (pegada al número), «Etiqueta» o «SinEtiqueta». Null si no hay.</summary>
        public string OrigenFecha { get; set; }
    }

    /// <summary>NestoAPI#935: lo de un tipo de IVA del cuadro de la factura. <c>Tipo</c> en porcentaje: 21, 10 o 4.</summary>
    public class ImporteTipoIvaLeido
    {
        public decimal Base { get; set; }
        public decimal Tipo { get; set; }
        public decimal Cuota { get; set; }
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
        /// <summary>NestoAPI#935: <see cref="PedidoCompra"/> está pendiente de facturar y su total cuadra (no solo citado ni ya con el número).</summary>
        public bool PedidoCuadra { get; set; }
        /// <summary>NestoAPI#935: lo leído del PDF, para decir lo seguro que es cada dato. Null si no se ha leído como factura. No se guarda.</summary>
        public FacturaCorreoLeida Leida { get; set; }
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
        /// <summary>16/12/26: «Aviso de pago», la relación de facturas que vencen (Payments.PDF): no es una factura.</summary>
        public const string TIPO_AVISO_PAGO = "AvisoPago";
        public const string TIPO_OTRO = "Otro";
        public const string FECHA_NUMERO = "Numero";
        public const string FECHA_ETIQUETA = "Etiqueta";
        public const string FECHA_SIN_ETIQUETA = "SinEtiqueta";
        internal const string MOTIVO_SIN_PROVEEDOR = "No se sabe de qué proveedor es (ni el NIF del PDF ni el remitente).";

        /// <summary>
        /// 16/12/26: cifras significativas que tiene que tener un número para que, solo por estar ya registrado, la factura sea Segura
        /// (sin ceros a la izquierda: «000411» tiene 3).
        /// </summary>
        public const int CIFRAS_NUMERO_REGISTRADO = 4;
        /// <summary>16/12/26: la fecha de la factura nunca es posterior a la del correo; un día de margen.</summary>
        public const int DIAS_MARGEN_FECHA = 1;
        /// <summary>16/12/26: sin etiqueta «Fecha», solo cuentan las fechas de estos días antes del correo.</summary>
        public const int DIAS_FECHA_SIN_ETIQUETA = 120;
        /// <summary>16/12/26: líneas (no vacías) que puede ocupar el cuadro de IVA leído por zona.</summary>
        public const int LINEAS_ZONA_IVA = 12;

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
            (TIPO_AVISO_PAGO, new Regex(@"\baviso\s+de\s+pago\b|\brelaci[oó]n\s+de\s+facturas\b|\bremittance\s+advice\b|\bpayment\s+advice\b", OPCIONES)),
            (TIPO_FACTURA, new Regex(@"\bfactura\b|\binvoice\b|\bfattura\b|\brechnung\b|\bfacture\b", OPCIONES))
        };

        private static readonly Regex PALABRA_FACTURA = TIPOS.Last().Patron;

        /// <summary>«Nº factura: 2026/0123», «Factura nº A-123», «Invoice number 123», «Factura 26-00123».</summary>
        private static readonly Regex NUMERO = new Regex(
            @"(?:n[º°o]\.?\s*(?:de\s+)?factura|n[uú]m(?:ero|\.)?\s*(?:de\s+)?factura|factura\s*(?:n[º°o]\.?|n[uú]m(?:ero|\.)?|#)|invoice\s*(?:no\.?|n[º°o]|number|#)|factura|invoice)\s*:?\s*(?<num>[A-Z0-9](?:[A-Z0-9\-/\.]{0,38}[A-Z0-9])?(?:[ \t]{1,2}[\-/][ \t]{1,2}\d{1,12}(?![\d/\-.]))?)(?![\d,])",
            OPCIONES);
        /// <summary>16/12/26: un número que es solo un año («2026» de «FACTURA 2026 / 289» mal leído) no es el número.</summary>
        private static readonly Regex SOLO_ANIO = new Regex(@"^(?:19|20)\d{2}$", OPCIONES);
        /// <summary>16/12/26: los separadores con espacios alrededor («FAC - 949», «2026 / 289») se quedan sin ellos.</summary>
        private static readonly Regex SEPARADOR_CON_ESPACIOS = new Regex(@"[ \t]*([\-/.])[ \t]*", OPCIONES);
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

        // ---- 16/12/26: segunda pasada (30 días de correos reales)

        /// <summary>Dos importes pegados («225,64186,48», «3.230,9721,00»): se separa tras los dos decimales si detrás empieza otro importe.</summary>
        private static readonly Regex IMPORTES_PEGADOS = new Regex(@"(?<=\d,\d{2})(?=-?(?:\d{1,3}(?:\.\d{3})+|\d+),\d{2}(?!\d))", OPCIONES);
        /// <summary>El tipo de IVA escrito sin decimales ni «%» («… 186,48 21 39,16», «TOTAL EUROS21 0»): solo vale en la zona del IVA.</summary>
        private static readonly Regex TIPO_SUELTO = new Regex(@"(?<![\d.,])(?<tipo>21|10)(?![\d.,%])", OPCIONES);
        /// <summary>Que en la zona se habla del IVA («IVA», «I.V.A.», «%I.V.A.», «Impuesto»).</summary>
        private static readonly Regex PALABRA_IVA = new Regex(@"\bi\.?\s?v\.?\s?a\b|\bimpuesto", OPCIONES);
        /// <summary>«Proforma» citada como origen («DOCUMENTO ORIGEN\nProforma 2026/162 de …»): lo que la precede.</summary>
        private static readonly Regex CITA_ANTES = new Regex(@"(?:documento\s+(?:de\s+)?origen|\borigen|\breferencia|\bref\.?|\bseg[uú]n|\bs/)\s*:?\s*$", OPCIONES);
        /// <summary>Lo que sigue a «Proforma» cuando se cita una: su número.</summary>
        private static readonly Regex NUMERO_TRAS_CITA = new Regex(@"\G\s*(?:n[º°o]\.?\s*)?:?\s*[A-Z]{0,4}[\-/]?\d", OPCIONES);
        /// <summary>El nombre del fichero empieza por «Pedido» o «Ped» («Pedido_2026009124_…», «Pedido de cliente - …», «Ped-2026-01136»).</summary>
        private static readonly Regex NOMBRE_PEDIDO = new Regex(@"^\s*(?:pedido|ped)\b", OPCIONES);
        /// <summary>El nombre del fichero es un aviso de pago («Payments.PDF»).</summary>
        private static readonly Regex NOMBRE_AVISO_PAGO = new Regex(@"^\s*payments?\b", OPCIONES);
        /// <summary>
        /// Título de abono o rectificativa al principio de una línea de la cabecera o del nombre del fichero («Nota abono venta REC26-0037»).
        /// «Abono» solo, únicamente como título (seguido de «Nº», «:» o nada): una línea que cita un abono no lo es.
        /// </summary>
        private static readonly Regex TITULO_ABONO = new Regex(
            @"^[ \t]*(?:nota\s+(?:de\s+)?abono|factura\s+(?:de\s+)?abono|factura\s+rectificativa|rectificativa|nota\s+de\s+cr[eé]dito|credit\s+note|abono(?=[ \t]*(?:n[º°o]|:|$)))",
            OPCIONES | RegexOptions.Multiline);

        private const string MESES = @"ene(?:ro)?|feb(?:rero)?|mar(?:zo)?|abr(?:il)?|may(?:o)?|jun(?:io)?|jul(?:io)?|ago(?:sto)?|sep(?:t(?:iembre)?)?|set(?:iembre)?|oct(?:ubre)?|nov(?:iembre)?|dic(?:iembre)?";
        /// <summary>
        /// Las fechas de la factura (las de Meta siguen con su propio lector): «18. noviembre 2026», «18 / Noviembre / 2026», «23 de Noviembre de
        /// 2026», «04-12-2026», «07/12/26» (dos cifras) y pegada por la izquierda a otro número con día y mes de dos cifras («2810407/12/26»).
        /// </summary>
        private static readonly Regex FECHA_FACTURA = new Regex(
            @"(?<!\d)(?<dia>\d{1,2})\.?[ \t]*(?:/[ \t]*|de[ \t]+|-[ \t]*)?(?<mesTexto>" + MESES + @")\.?[ \t]*(?:/[ \t]*|de[ \t]+|-[ \t]*)?,?[ \t]*(?<anio>\d{4})(?!\d)" +
            @"|(?<!\d)(?<dia>\d{1,2})(?<sep>[/\-.])(?<mes>\d{1,2})\k<sep>(?<anio>\d{4}|\d{2})(?![\d/\-]|\.\d)" +
            @"|(?<=\d)(?<dia>\d{2})/(?<mes>\d{2})/(?<anio>\d{4}|\d{2})(?![\d/\-]|\.\d)",
            OPCIONES);
        /// <summary>Las etiquetas que dicen de qué es una fecha (la más cercana por delante manda).</summary>
        private static readonly Regex ETIQUETA_FECHA = new Regex(
            @"(?<vto>\bv(?:to|tos|encimientos?|ence)\b|\bvencimiento)" +
            @"|(?<otra>\bfecha\s+(?:de\s+(?:la\s+)?|del\s+)?(?:entrega|albar[aá]n|pedido|servicio|pago|valor|caducidad|recepci[oó]n|env[ií]o|nacimiento|alta))" +
            @"|(?<fecha>\bfecha\b)",
            OPCIONES);
        private enum ClaseFecha { SinEtiqueta, Factura, Vencimiento, Otra }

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
        public static string NormalizarNumero(string numero) =>
            string.IsNullOrWhiteSpace(numero) ? null : SEPARADOR_CON_ESPACIOS.Replace(numero.Trim(), "$1").ToUpperInvariant();

        /// <summary>
        /// 16/12/26 (Lashbrow): «Proforma» como título, no citada como documento de origen («DOCUMENTO ORIGEN\nProforma 2026/162 de …»).
        /// «FACTURA PROFORMA», «PROFORMA Nº 77»… siguen siendo proformas.
        /// </summary>
        internal static bool ProformaComoTitulo(string texto)
        {
            if (string.IsNullOrEmpty(texto))
            {
                return false;
            }
            return PROFORMA.Matches(texto).Cast<Match>().Any(m => !ProformaCitada(texto, m));
        }

        private static bool ProformaCitada(string texto, Match m)
        {
            int desde = Math.Max(0, m.Index - 40);
            string antes = texto.Substring(desde, m.Index - desde);
            return CITA_ANTES.IsMatch(antes) && NUMERO_TRAS_CITA.Match(texto, m.Index + m.Length).Success;
        }

        /// <summary>El tipo de documento por las palabras de un texto: el que aparece antes. Null si no hay ninguna.</summary>
        internal static string TipoPorPalabras(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            if (ProformaComoTitulo(texto))
            {
                return TIPO_PROFORMA;
            }
            string mejor = null;
            int posicion = int.MaxValue;
            foreach ((string tipo, Regex patron) in TIPOS)
            {
                Match m = patron.Match(texto);
                while (m.Success && tipo == TIPO_PROFORMA && ProformaCitada(texto, m))
                {
                    m = m.NextMatch();
                }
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
            return TipoPorPalabras(comoTexto)
                ?? (NOMBRE_PEDIDO.IsMatch(comoTexto) ? TIPO_PEDIDO : null) // 16/12/26: «Pedido_2026009124_…» (confirmación de pedido)
                ?? (NOMBRE_AVISO_PAGO.IsMatch(comoTexto) ? TIPO_AVISO_PAGO : null) // 16/12/26: «Payments.PDF»
                ?? (ABREVIATURA_FACTURA_FICHERO.IsMatch(comoTexto) ? TIPO_FACTURA : null);
        }

        /// <summary>Compatibilidad: sin asunto ni nombre de fichero.</summary>
        public static FacturaCorreoLeida Leer(string texto) => Leer(texto, null, null);

        /// <summary>Compatibilidad: sin la fecha del correo.</summary>
        public static FacturaCorreoLeida Leer(string texto, string asunto, string nombreFichero) => Leer(texto, asunto, nombreFichero, null);

        /// <summary>
        /// Lee el texto de un PDF. El asunto del correo y el nombre del fichero solo sirven para proponer el número, que además tiene que
        /// aparecer en el PDF (con cualquier separador: «F1/260765» = «F1-260765»). Con <paramref name="recibido"/> (la fecha del correo), la
        /// fecha de la factura nunca es posterior (un día de margen) y, sin etiqueta «Fecha», vale la última de antes del correo.
        /// </summary>
        public static FacturaCorreoLeida Leer(string texto, string asunto, string nombreFichero, DateTime? recibido)
        {
            var r = new FacturaCorreoLeida();
            if (string.IsNullOrWhiteSpace(texto))
            {
                return r;
            }
            string t = texto.Replace("\r", string.Empty).Replace(' ', ' ');
            string cabecera = t.Length <= CABECERA ? t : t.Substring(0, CABECERA);
            r.TipoDocumento = ProformaComoTitulo(cabecera) ? TIPO_PROFORMA : TipoPorPalabras(cabecera);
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
                r.Fecha = FechaPosible(FechaJuntoAlNumero(t, inicio, fin), recibido);
                r.OrigenFecha = r.Fecha.HasValue ? FECHA_NUMERO : null;
            }

            // 16/12/26: la etiquetada «Fecha» (nunca «Fecha Vto.» ni «Vencimiento») y nunca posterior al correo
            if (!r.Fecha.HasValue)
            {
                r.Fecha = FechaEtiquetada(t, recibido);
            }
            if (!r.Fecha.HasValue)
            {
                r.Fecha = FechaPosible(FechaDe(FECHA_ANTES_ETIQUETA.Match(t)), recibido);
            }
            if (r.Fecha.HasValue)
            {
                r.OrigenFecha = r.OrigenFecha ?? FECHA_ETIQUETA;
            }
            else if (recibido.HasValue)
            {
                r.Fecha = FechaSinEtiqueta(t, recibido.Value);
                r.OrigenFecha = r.Fecha.HasValue ? FECHA_SIN_ETIQUETA : null;
            }

            // Los importes, con los pegados separados («225,64186,48» → «225,64 186,48»)
            string ti = SepararImportesPegados(t);
            r.BaseImponible = UnicoImporte(BASE, ti);
            r.ImporteIva = UnicoImporte(IVA, ti);
            List<decimal> totales = Importes(TOTAL, ti);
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
                // 16/12/26: si no está en una línea, en la zona del cuadro de IVA (Mirplay, Dduueett, Fama Fabré, Dárdalo)
                TernaIva terna = BuscarTerna(ti) ?? BuscarTernaZona(ti);
                // Una etiqueta «total» que da otro importe manda (la terna sería casualidad), salvo que dé la base («SUMA TOTAL 605,27»), que
                // otra etiqueta «total» dé el de la terna (Iberocel) o que no pueda ser un total: menor que la base o el tipo («Total: 21,00»)
                if (terna != null && TernaGanaALasEtiquetas(terna, totales))
                {
                    r.BaseImponible = terna.Base;
                    r.ImporteIva = terna.Cuota;
                    r.Total = terna.Total;
                    r.TipoIva = terna.Tipo == 0 ? (decimal?)null : terna.Tipo;
                    r.ImportesPorColumnas = true;
                    r.ImportesNoCuadran = false;
                    r.ImportesPorTipo = PorTipo(terna);
                }
            }
            else
            {
                r.ImportesPorTipo = PorTipo(r.BaseImponible.Value, r.ImporteIva.Value, ti);
            }

            // Factura a cero (una cesta de regalo): dice «total» y todos sus importes son 0,00
            if (!r.Total.HasValue && totales.Count == 0 && PALABRA_TOTAL.IsMatch(t))
            {
                List<decimal> todos = ImportesColumna(ti).Select(x => x.Valor).ToList();
                if (todos.Count > 0 && todos.All(x => x == 0))
                {
                    r.Total = 0;
                    r.BaseImponible = 0;
                    r.ImporteIva = 0;
                    r.TotalCero = true;
                    r.ImportesNoCuadran = false;
                }
            }

            // 16/12/26: un abono o rectificativa por su TÍTULO (no porque cite uno) va en negativo, como en contabilidad (REC26-0037: -7,26)
            if ((r.TipoDocumento == null || r.TipoDocumento == TIPO_FACTURA || r.TipoDocumento == TIPO_RECTIFICATIVA) && EsTituloAbono(cabecera, nombreFichero))
            {
                r.TipoDocumento = TIPO_RECTIFICATIVA;
                r.TituloAbono = true;
                r.Total = Negativo(r.Total);
                r.BaseImponible = Negativo(r.BaseImponible);
                r.ImporteIva = Negativo(r.ImporteIva);
                foreach (ImporteTipoIvaLeido x in r.ImportesPorTipo)
                {
                    x.Base = -Math.Abs(x.Base);
                    x.Cuota = -Math.Abs(x.Cuota);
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
                if (numero.Any(char.IsDigit) && !PARECE_FECHA.IsMatch(numero) && !FECHA_NUMERICA.IsMatch(numero) && !SOLO_ANIO.IsMatch(numero)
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
                    // 16/12/26 (Iberocel): el código entero y, si no está, sus tramos («FAC-A-2606297-17030720» → «A-2606297»)
                    foreach (string candidato in Tramos(m.Value))
                    {
                        if (EsCandidato(candidato, nifs, admiteSeisCifras: false) && EnElPdf(t, candidato) is Match enPdf)
                        {
                            return (enPdf.Value, enPdf.Index, enPdf.Index + enPdf.Length, origen);
                        }
                    }
                }
            }
            return (null, -1, -1, null);
        }

        /// <summary>
        /// Un código y sus tramos seguidos (por sus separadores - / .), de más partes a menos y de izquierda a derecha: «FAC-A-2606297» →
        /// «FAC-A-2606297», «FAC-A», «A-2606297», «FAC», «A», «2606297».
        /// </summary>
        internal static IEnumerable<string> Tramos(string codigo)
        {
            string[] partes = Regex.Split(codigo ?? string.Empty, @"[\-/.]").Where(x => x.Length > 0).ToArray();
            if (partes.Length <= 1)
            {
                yield return codigo;
                yield break;
            }
            for (int largo = partes.Length; largo >= 1; largo--)
            {
                for (int desde = 0; desde + largo <= partes.Length; desde++)
                {
                    yield return string.Join("-", partes.Skip(desde).Take(largo));
                }
            }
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
            // 16/12/26: también con espacios alrededor del separador («2026 / 289», «FAC - 949»)
            string patron = @"(?<![A-Z0-9])" + string.Join(@"(?:[ \t]{0,2}[\-/.][ \t]{0,2}|[ \t])?", alfanumerico.Select(c => Regex.Escape(c.ToString())))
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

        /// <summary>16/12/26: la fecha, salvo que sea posterior a la del correo (con un día de margen): la factura ya existía al mandarla.</summary>
        private static DateTime? FechaPosible(DateTime? fecha, DateTime? recibido)
        {
            if (!fecha.HasValue || !recibido.HasValue)
            {
                return fecha;
            }
            return fecha.Value.Date <= recibido.Value.Date.AddDays(DIAS_MARGEN_FECHA) ? fecha : null;
        }

        /// <summary>
        /// 16/12/26: la primera fecha cuya etiqueta más cercana por delante (hasta 60 caracteres) es «Fecha» o «Fecha factura»: nunca la de
        /// «Fecha Vto.», «Vencimiento» ni «Fecha entrega/albarán/pedido…». Y nunca posterior al correo (Postquam: «25/12/2026» era el vencimiento).
        /// </summary>
        private static DateTime? FechaEtiquetada(string t, DateTime? recibido)
        {
            foreach (Match m in FECHA_FACTURA.Matches(t))
            {
                if (Clasificar(t, m.Index) == ClaseFecha.Factura && FechaPosible(FechaFactura(m), recibido) is DateTime fecha)
                {
                    return fecha;
                }
            }
            return null;
        }

        /// <summary>
        /// 16/12/26: sin etiqueta, la última fecha sin etiqueta de vencimiento ni de otra cosa entre <see cref="DIAS_FECHA_SIN_ETIQUETA"/> días
        /// antes del correo y el día siguiente (Fama Fabré «07/12/26», Lashbrow «18 / Noviembre / 2026»). Solo con la fecha del correo.
        /// </summary>
        private static DateTime? FechaSinEtiqueta(string t, DateTime recibido)
        {
            DateTime desde = recibido.Date.AddDays(-DIAS_FECHA_SIN_ETIQUETA);
            DateTime hasta = recibido.Date.AddDays(DIAS_MARGEN_FECHA);
            return FECHA_FACTURA.Matches(t).Cast<Match>()
                .Where(m => Clasificar(t, m.Index) == ClaseFecha.SinEtiqueta || Clasificar(t, m.Index) == ClaseFecha.Factura)
                .Select(FechaFactura)
                .Where(f => f.HasValue && f.Value >= desde && f.Value <= hasta)
                .OrderByDescending(f => f.Value)
                .FirstOrDefault();
        }

        /// <summary>De qué es la fecha que empieza en <paramref name="indice"/>: por la etiqueta más cercana por delante (hasta 60 caracteres).</summary>
        private static ClaseFecha Clasificar(string t, int indice)
        {
            int desde = Math.Max(0, indice - 60);
            Match ultima = ETIQUETA_FECHA.Matches(t.Substring(desde, indice - desde)).Cast<Match>().LastOrDefault();
            if (ultima == null)
            {
                return ClaseFecha.SinEtiqueta;
            }
            return ultima.Groups["vto"].Success ? ClaseFecha.Vencimiento : ultima.Groups["otra"].Success ? ClaseFecha.Otra : ClaseFecha.Factura;
        }

        /// <summary>Una fecha de <see cref="FECHA_FACTURA"/>; el año de dos cifras es del 2000. Null si no es válida.</summary>
        private static DateTime? FechaFactura(Match m)
        {
            if (m == null || !m.Success)
            {
                return null;
            }
            int dia = int.Parse(m.Groups["dia"].Value, CultureInfo.InvariantCulture);
            int mes = m.Groups["mesTexto"].Success
                ? ExtractorFacturaMeta.NumeroMes(m.Groups["mesTexto"].Value)
                : int.Parse(m.Groups["mes"].Value, CultureInfo.InvariantCulture);
            int anio = int.Parse(m.Groups["anio"].Value, CultureInfo.InvariantCulture);
            if (anio < 100)
            {
                anio += 2000;
            }
            if (anio < 2000 || anio > 2100 || mes < 1 || mes > 12 || dia < 1 || dia > DateTime.DaysInMonth(anio, mes))
            {
                return null;
            }
            return new DateTime(anio, mes, dia);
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
            /// <summary>NestoAPI#935: con varios tipos, cada uno. Null con uno solo.</summary>
            public List<TernaIva> Parciales { get; set; }
        }

        private static List<ImporteTipoIvaLeido> PorTipo(TernaIva terna) =>
            (terna.Parciales ?? new List<TernaIva> { terna }).OrderByDescending(x => x.Tipo)
                .Select(x => new ImporteTipoIvaLeido { Base = x.Base, Tipo = x.Tipo, Cuota = x.Cuota }).ToList();

        /// <summary>
        /// NestoAPI#935: el reparto por tipos cuando la base y la cuota salen de sus etiquetas: el único tipo con el que base × tipo da la
        /// cuota o, si no, los del cuadro por columnas que suman lo mismo. Vacía si no está claro.
        /// </summary>
        private static List<ImporteTipoIvaLeido> PorTipo(decimal baseImponible, decimal cuota, string texto)
        {
            List<decimal> tipos = TIPOS_IVA.Where(x => Math.Abs(Math.Round(baseImponible * x / 100m, 2, MidpointRounding.AwayFromZero) - cuota) <= TOLERANCIA).ToList();
            if (tipos.Count == 1)
            {
                return new List<ImporteTipoIvaLeido> { new ImporteTipoIvaLeido { Base = baseImponible, Tipo = tipos[0], Cuota = cuota } };
            }
            TernaIva terna = BuscarTerna(texto);
            return terna != null && Math.Abs(terna.Base - baseImponible) <= TOLERANCIA && Math.Abs(terna.Cuota - cuota) <= TOLERANCIA
                ? PorTipo(terna) : new List<ImporteTipoIvaLeido>();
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
                    return new TernaIva { Base = bases, Tipo = 0, Cuota = cuotas, Parciales = parciales };
                }
            }
            return parciales.Where(p => valores.Contains(p.Total)).OrderByDescending(p => p.Total).FirstOrDefault();
        }

        /// <summary>16/12/26: «225,64186,48» → «225,64 186,48»; «3.230,9721,00» → «3.230,97 21,00». Un precio de 4 decimales no se parte.</summary>
        internal static string SepararImportesPegados(string texto) => IMPORTES_PEGADOS.Replace(texto ?? string.Empty, " ");

        /// <summary>
        /// 16/12/26: la terna cuando el cuadro de IVA no está en una línea (Mirplay «452,38 / 21 % IVA / 95,00 547,38», Dduueett con las
        /// etiquetas arriba y los importes debajo, Fama Fabré y Dárdalo con el tipo sin «%»). En como mucho <see cref="LINEAS_ZONA_IVA"/>
        /// líneas no vacías: la base, el tipo escrito (21, 10 o 4 con «%» o «,00»; 21 o 10 sueltos), la cuota = base × tipo al céntimo y el
        /// total = base + cuota, cada uno en un sitio distinto; y la palabra «IVA» en la zona o en las 6 líneas de encima. Si cuadran
        /// varias, la de total mayor. Null si no hay ninguna.
        /// </summary>
        internal static TernaIva BuscarTernaZona(string texto)
        {
            if (string.IsNullOrEmpty(texto))
            {
                return null;
            }
            List<string> lineas = texto.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            var importes = new List<(decimal Valor, int Linea, int Indice)>();
            var tipos = new List<(decimal Tipo, int Linea, int Indice)>();
            for (int i = 0; i < lineas.Count; i++)
            {
                List<ImporteEnTexto> enLinea = ImportesColumna(lineas[i]);
                importes.AddRange(enLinea.Select(x => (x.Valor, i, x.Indice)));
                tipos.AddRange(enLinea.Where(x => TIPOS_IVA.Contains(x.Valor)).Select(x => (x.Valor, i, x.Indice)));
                tipos.AddRange(TIPO_PORCENTAJE.Matches(lineas[i]).Cast<Match>()
                    .Select(m => (decimal.Parse(m.Groups["tipo"].Value, CultureInfo.InvariantCulture), i, m.Index)));
                tipos.AddRange(TIPO_SUELTO.Matches(lineas[i]).Cast<Match>()
                    .Select(m => (decimal.Parse(m.Groups["tipo"].Value, CultureInfo.InvariantCulture), i, m.Index)));
            }
            bool[] hablaDeIva = lineas.Select(l => PALABRA_IVA.IsMatch(l)).ToArray();
            TernaIva mejor = null;
            foreach (var tipo in tipos)
            {
                foreach (var b in importes.Where(x => x.Valor > 0 && Math.Abs(x.Linea - tipo.Linea) < LINEAS_ZONA_IVA))
                {
                    if (b.Linea == tipo.Linea && b.Indice == tipo.Indice)
                    {
                        continue;
                    }
                    decimal cuota = Math.Round(b.Valor * tipo.Tipo / 100m, 2, MidpointRounding.AwayFromZero);
                    decimal total = b.Valor + cuota;
                    foreach (var c in importes.Where(x => x.Valor == cuota && !Mismo(x, b) && !(x.Linea == tipo.Linea && x.Indice == tipo.Indice)))
                    {
                        foreach (var tt in importes.Where(x => x.Valor == total && !Mismo(x, b) && !Mismo(x, c)))
                        {
                            int primera = new[] { tipo.Linea, b.Linea, c.Linea, tt.Linea }.Min();
                            int ultima = new[] { tipo.Linea, b.Linea, c.Linea, tt.Linea }.Max();
                            bool conIva = Enumerable.Range(Math.Max(0, primera - 6), Math.Min(lineas.Count, ultima + 1) - Math.Max(0, primera - 6)).Any(i => hablaDeIva[i]);
                            if (ultima - primera < LINEAS_ZONA_IVA && conIva && (mejor == null || total > mejor.Total))
                            {
                                mejor = new TernaIva { Base = b.Valor, Tipo = tipo.Tipo, Cuota = cuota };
                            }
                        }
                    }
                }
            }
            return mejor;
        }

        private static bool Mismo((decimal Valor, int Linea, int Indice) a, (decimal Valor, int Linea, int Indice) b) => a.Linea == b.Linea && a.Indice == b.Indice;

        /// <summary>
        /// 16/12/26: la terna gana a las etiquetas «total» si no hay ninguna, si alguna da su total, o si todas dan la base o un importe que
        /// no puede ser el total (menor que la base, o el tipo: «Total:\n21,00», «Total €46,38» con base 452,38). Una etiqueta con un total
        /// MAYOR (un recargo) sigue mandando.
        /// </summary>
        internal static bool TernaGanaALasEtiquetas(TernaIva terna, IReadOnlyCollection<decimal> totales)
        {
            if (totales == null || totales.Count == 0 || totales.Contains(terna.Total))
            {
                return true;
            }
            return totales.All(x => x == terna.Base || Math.Abs(x) < Math.Abs(terna.Base) - TOLERANCIA || (terna.Tipo != 0 && x == terna.Tipo));
        }

        /// <summary>16/12/26: el título (una línea de la cabecera o el nombre del fichero) dice que es un abono o una rectificativa.</summary>
        internal static bool EsTituloAbono(string cabecera, string nombreFichero) =>
            TITULO_ABONO.IsMatch(cabecera ?? string.Empty) || TITULO_ABONO.IsMatch(NombreComoTexto(nombreFichero));

        private static decimal? Negativo(decimal? importe) => importe.HasValue && importe.Value > 0 ? -importe.Value : importe;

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
            List<PropuestaFacturaCorreo> propuestas = (adjuntos ?? Enumerable.Empty<AdjuntoFacturaCorreo>()).Where(a => a != null)
                .Select(a => DecidirAdjunto(correo, a, datos, boletin)).ToList();
            MarcarCopiasElectronicas(propuestas);
            return propuestas;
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

            DateTime? recibido = correo == null || correo.Recibido == default(DateTime) ? (DateTime?)null : correo.Recibido;
            FacturaCorreoLeida leida = Leer(a.TextoPdf, correo?.Asunto, a.Nombre, recibido);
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
            if (leida.TituloAbono)
            {
                p.Motivos.Add("El título dice que es un abono o una rectificativa: los importes van en negativo.");
            }

            p.Leida = leida;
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
                p.Motivos.Add(MOTIVO_SIN_PROVEEDOR);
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
            DocumentoRegistradoCorreo facturaRegistrada = null;
            if (p.Proveedor != null && !conflicto)
            {
                List<DocumentoRegistradoCorreo> registrados = p.NumeroFactura == null ? new List<DocumentoRegistradoCorreo>()
                    : datos.Registrados.Where(d => d.Proveedor == p.Proveedor && MismoNumero(d.NumeroDocumentoProv, p.NumeroFactura)).ToList();
                DocumentoRegistradoCorreo factura = registrados.FirstOrDefault(d => !string.IsNullOrEmpty(d.Factura));
                facturaRegistrada = factura;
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
                        p.PedidoCuadra = true;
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

            // 16/12/26: el total contra el de la factura ya registrada (si se sabe los dos)
            bool totalContradice = false;
            if (facturaRegistrada?.Total is decimal totalRegistrado && p.Total.HasValue)
            {
                totalContradice = Math.Abs(totalRegistrado - p.Total.Value) > TOLERANCIA;
                p.Motivos.Add(totalContradice
                    ? $"El total leído ({Importe(p.Total.Value)}) no es el de la factura registrada ({Importe(totalRegistrado)})."
                    : $"El total coincide con el de la factura registrada ({Importe(totalRegistrado)}).");
            }
            // 16/12/26: proveedor sin dudas (por cualquier vía) + un número fiable del PDF que ya está registrado como factura suya = Segura,
            // aunque no se lea el total ni el NIF; si el total leído contradice el registrado, Probable
            string noFiable = facturaRegistrada == null ? null : MotivoNumeroNoFiable(p.NumeroFactura, a.TextoPdf, datos);
            bool registradaConNumeroFiable = esFacturaClara && p.Proveedor != null && !conflicto && facturaRegistrada != null && !variosCandidatos
                && leida.OrigenNumero != null && noFiable == null;

            bool basico = esFacturaClara && p.Proveedor != null && !conflicto && p.NumeroFactura != null && p.Total.HasValue && !variosCandidatos;
            if (registradaConNumeroFiable && !totalContradice)
            {
                p.Certeza = CertezaFacturaCorreo.Segura;
                if (!proveedorPorNif || !p.Total.HasValue)
                {
                    p.Motivos.Add("Segura porque el número, leído en el PDF, ya está registrado como factura de este proveedor.");
                }
            }
            else if (registradaConNumeroFiable)
            {
                p.Certeza = CertezaFacturaCorreo.Probable;
            }
            else if (basico && proveedorPorNif && destinoUnico && !leida.ImportesNoCuadran && !totalContradice)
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
            if (noFiable != null && p.Certeza != CertezaFacturaCorreo.Segura)
            {
                p.Motivos.Add(noFiable);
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

        /// <summary>
        /// 16/12/26: por qué un número NO basta para dar la factura por registrada solo por él (null si basta): menos de
        /// <see cref="CIFRAS_NUMERO_REGISTRADO"/> cifras significativas, un año, una fecha, un código postal, un teléfono, nuestro NIF o
        /// uno de nuestros pedidos.
        /// </summary>
        internal static string MotivoNumeroNoFiable(string numero, string texto, DatosFacturasCorreo datos)
        {
            if (string.IsNullOrWhiteSpace(numero))
            {
                return "No se lee el número.";
            }
            string razon = RazonNumeroNoFiable(numero, texto, datos);
            return razon == null ? null : $"El número {numero} no basta para darla por registrada: {razon}";
        }

        /// <summary>NestoAPI#935: solo la razón («es un año.», «es un código postal.»…); null si el número es fiable.</summary>
        internal static string RazonNumeroNoFiable(string numero, string texto, DatosFacturasCorreo datos)
        {
            string alfanumerico = SoloLetrasYCifras(numero).ToUpperInvariant();
            string cifras = new string(alfanumerico.Where(char.IsDigit).ToArray());
            bool soloCifras = cifras.Length == alfanumerico.Length;
            if (cifras.TrimStart('0').Length < CIFRAS_NUMERO_REGISTRADO)
            {
                return $"tiene menos de {CIFRAS_NUMERO_REGISTRADO} cifras significativas.";
            }
            if (soloCifras && SOLO_ANIO.IsMatch(cifras))
            {
                return "es un año.";
            }
            if (PARECE_FECHA.IsMatch(numero) || FECHA_NUMERICA.IsMatch(numero) || EsFechaPegada(alfanumerico))
            {
                return "parece una fecha.";
            }
            string t = texto ?? string.Empty;
            string n = Regex.Escape(cifras);
            if (soloCifras && cifras.Length == 5 && (Regex.IsMatch(t, @"(?<!\d)" + n + @"[ \t\-]+\p{Lu}{3,}") || Regex.IsMatch(t, @"\bC\.?\s?P\.?\s*:?\s*" + n + @"(?!\d)", OPCIONES)))
            {
                return "es un código postal.";
            }
            if (soloCifras && ((cifras.Length == 9 && "6789".Contains(cifras[0]))
                || Regex.IsMatch(t, @"(?:\btel|\btfno|\btel[eé]fono|\bfax|\bm[oó]vil)[^\n]{0,20}(?<!\d)" + n + @"(?!\d)", OPCIONES)))
            {
                return "es un teléfono.";
            }
            if (datos?.NifsPropios != null && datos.NifsPropios.Any(nif => nif == alfanumerico || new string(nif.Where(char.IsDigit).ToArray()) == alfanumerico))
            {
                return "es nuestro NIF.";
            }
            if (soloCifras && int.TryParse(cifras, NumberStyles.None, CultureInfo.InvariantCulture, out int comoPedido)
                && ((datos?.PedidosPendientes?.Any(x => x.Pedido == comoPedido) ?? false)
                    || Regex.IsMatch(t, @"\b(?:pedido|ped\.|referencia|ref\.?|orden\s+de\s+compra)[^\n]{0,25}(?<!\d)" + n + @"(?!\d)", OPCIONES)))
            {
                return "es uno de nuestros pedidos.";
            }
            return null;
        }

        /// <summary>
        /// 16/12/26: el XML de factura electrónica (Weelko, «*_ubl_bis3.xml») que va en el mismo correo que el PDF de la misma factura (su número
        /// en el nombre del XML) es su copia electrónica: no es otra factura dudosa. Un XML solo, sin ese PDF, sigue Dudosa.
        /// </summary>
        internal static void MarcarCopiasElectronicas(List<PropuestaFacturaCorreo> propuestas)
        {
            List<PropuestaFacturaCorreo> facturas = propuestas.Where(x => x.NumeroFactura != null
                && (x.TipoDocumento == TIPO_FACTURA || x.TipoDocumento == TIPO_RECTIFICATIVA)
                && (x.Certeza == CertezaFacturaCorreo.Segura || x.Certeza == CertezaFacturaCorreo.Probable || x.Certeza == CertezaFacturaCorreo.Dudosa)).ToList();
            foreach (PropuestaFacturaCorreo xml in propuestas.Where(x => x.TipoDocumento == TIPO_XML && x.Certeza == CertezaFacturaCorreo.Dudosa))
            {
                string nombre = ClaveNumero(Regex.Replace(xml.NombreAdjunto ?? string.Empty, @"\.[A-Za-z0-9]{2,4}$", string.Empty));
                PropuestaFacturaCorreo pdf = facturas.FirstOrDefault(f => ClaveNumero(f.NumeroFactura).Length >= LONGITUD_MINIMA_CANDIDATO
                    && nombre.Contains(ClaveNumero(f.NumeroFactura)));
                if (pdf != null)
                {
                    xml.Certeza = CertezaFacturaCorreo.NoEsFactura;
                    xml.Motivos.Clear();
                    xml.Motivos.Add($"Es la copia electrónica (XML) de la factura {pdf.NumeroFactura}, que viene en PDF en el mismo correo ({pdf.NombreAdjunto}).");
                }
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
                case TIPO_AVISO_PAGO:
                    return "un aviso de pago";
                case TIPO_FACTURA:
                    return "una factura";
                default:
                    return "otro documento";
            }
        }

        internal static string Importe(decimal importe) => importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
    }
}
