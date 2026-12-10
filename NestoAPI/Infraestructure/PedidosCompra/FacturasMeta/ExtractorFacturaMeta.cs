using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasMeta
{
    // ------------------------------------------------------------------------------------------------------------------
    // Facturas de Meta Ads a partir de su PDF (Carlos 09/12/26). Meta Platforms Ireland Limited (proveedor 1252 de la empresa 1) cobra la
    // publicidad por PayPal cada pocos días y emite un PDF de TEXTO por cobro. Aquí solo se LEE el texto (lo saca LectorTextoPdfPig, el de
    // los correos de compras) y se decide si se puede registrar sola; quién lo registra y cómo, ServicioFacturasMeta.
    //
    // No tenemos el texto literal entero de un PDF real: cada dato se busca con su expresión, tolerante (coma decimal española, puntos de
    // miles, meses en español abreviados y completos, el orden de los trozos puede variar) y se dice si se ha encontrado. NUNCA se inventa.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Una línea del detalle de la factura (una campaña o «Comisiones por ubicación») con su importe.</summary>
    public class LineaFacturaMeta
    {
        public string Concepto { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>Lo leído de una factura de Meta. Cada dato es null (o false) si no se ha encontrado.</summary>
    public class FacturaMetaLeida
    {
        /// <summary>«FBADS-588-106997973».</summary>
        public string NumeroFactura { get; set; }
        public DateTime? Fecha { get; set; }
        /// <summary>«Etiqueta» si se ha leído junto a «Fecha…»/«Pagado el»; «UltimaFecha» si no había etiqueta y es la más reciente del texto.</summary>
        public string FechaOrigen { get; set; }
        public decimal? ImporteTotal { get; set; }
        /// <summary>«Etiqueta» (junto a «Importe pagado», «Total»…) o «Mayor» (sin etiqueta, el mayor importe con moneda del texto).</summary>
        public string ImporteOrigen { get; set; }
        /// <summary>«EUR», «USD»… o null si el importe no lleva moneda al lado.</summary>
        public string Moneda { get; set; }
        public string IdTransaccion { get; set; }
        public string CuentaPublicitaria { get; set; }
        /// <summary>El NIF-IVA del emisor tal como sale, sin espacios («IE9692928F»).</summary>
        public string IvaEmisor { get; set; }
        /// <summary>El NIF del cliente sin espacios («ESA78368255» o «A78368255»).</summary>
        public string IvaCliente { get; set; }
        /// <summary>Aparece «Meta Platforms Ireland».</summary>
        public bool EmisorMeta { get; set; }
        /// <summary>Aparece una línea de IVA con un importe distinto de cero.</summary>
        public bool LlevaIva { get; set; }
        public decimal? ImporteIva { get; set; }
        /// <summary>Aparece la frase de inversión del sujeto pasivo («artículo 196 de la Directiva 2006/112/CE», «inversión del sujeto pasivo»…).</summary>
        public bool InversionSujetoPasivo { get; set; }
        public List<LineaFacturaMeta> Detalle { get; set; } = new List<LineaFacturaMeta>();

        /// <summary>La campaña de más importe (sin las comisiones), o null.</summary>
        public string CampanaPrincipal => Detalle
            .Where(l => !ExtractorFacturaMeta.EsComision(l.Concepto))
            .OrderByDescending(l => l.Importe)
            .Select(l => l.Concepto)
            .FirstOrDefault();

        /// <summary>Qué datos se han encontrado (para enseñarlo en el ensayo).</summary>
        public Dictionary<string, bool> Encontrados => new Dictionary<string, bool>
        {
            ["NumeroFactura"] = NumeroFactura != null,
            ["Fecha"] = Fecha.HasValue,
            ["ImporteTotal"] = ImporteTotal.HasValue,
            ["Moneda"] = Moneda != null,
            ["IdTransaccion"] = IdTransaccion != null,
            ["CuentaPublicitaria"] = CuentaPublicitaria != null,
            ["IvaEmisor"] = IvaEmisor != null,
            ["IvaCliente"] = IvaCliente != null,
            ["EmisorMeta"] = EmisorMeta,
            ["InversionSujetoPasivo"] = InversionSujetoPasivo,
            ["Detalle"] = Detalle.Count > 0
        };
    }

    /// <summary>Texto de la factura de Meta → datos. Pura.</summary>
    public static class ExtractorFacturaMeta
    {
        private const RegexOptions OPCIONES = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// <summary>Número de factura: «FBADS-588-106997973».</summary>
        internal static readonly Regex NUMERO = new Regex(@"\bFBADS-\d+-\d+\b", OPCIONES);

        private const string MESES = @"ene(?:ro)?|feb(?:rero)?|mar(?:zo)?|abr(?:il)?|may(?:o)?|jun(?:io)?|jul(?:io)?|ago(?:sto)?|sep(?:t(?:iembre)?)?|set(?:iembre)?|oct(?:ubre)?|nov(?:iembre)?|dic(?:iembre)?";

        /// <summary>Fecha en español: «26 nov 2026», «26 nov. 2026», «26 de noviembre de 2026», y también «26/11/2026».</summary>
        internal static readonly Regex FECHA = new Regex(
            @"(?<!\d)(?<dia>\d{1,2})\s*(?:de\s+)?(?<mes>" + MESES + @")\.?\s*(?:de\s+)?,?\s*(?<anio>\d{4})(?!\d)" +
            @"|(?<!\d)(?<dia2>\d{1,2})/(?<mes2>\d{1,2})/(?<anio2>\d{4})(?!\d)", OPCIONES);

        /// <summary>Etiqueta de la fecha de la factura o del pago, con la fecha detrás (hasta 60 caracteres, saltos de línea incluidos).</summary>
        internal static readonly Regex FECHA_CON_ETIQUETA = new Regex(
            @"(?:Fecha(?:\s+de\s+(?:la\s+)?(?:factura|emisi[oó]n|pago|transacci[oó]n)(?:\s*/\s*(?:pago|factura))?|\s+del\s+pago)?|Pagado\s+el|Pago\s+realizado\s+el)\s*:?[\s\S]{0,60}?(?<fecha>"
            + FECHA.ToString() + ")", OPCIONES);

        /// <summary>Importe español: «50,27», «1.234,56», «1 234,56» (con o sin signo).</summary>
        private const string IMPORTE = @"(?<!\d)-?(?:\d{1,3}(?:[.   ]\d{3})+|\d+),\d{2}(?!\d)";

        /// <summary>Importe con su moneda a un lado o al otro: «50,27 €», «€50,27», «50,27 EUR», «EUR 50,27».</summary>
        internal static readonly Regex IMPORTE_CON_MONEDA = new Regex(
            @"(?:(?<monedaAntes>€|EUR|US\$|\$|USD)\s?(?<importe>" + IMPORTE + @"))|(?:(?<importe2>" + IMPORTE + @")\s?(?<monedaDespues>€|EUR|USD|\$))", OPCIONES);

        /// <summary>Importe total con su etiqueta delante (en ese orden de preferencia), hasta 40 caracteres de por medio.</summary>
        private static readonly string[] ETIQUETAS_TOTAL = { @"Importe\s+pagado", @"Total\s+pagado", @"Importe\s+total", @"Total\s+a\s+pagar", @"Pagado", @"Total" };

        internal static readonly Regex ID_TRANSACCION = new Regex(
            @"Identificador\s+de\s+(?:la\s+)?transacci[oó]n\s*:?\s*(?<id>\d[\d-]{5,}\d)", OPCIONES);
        /// <summary>Sin etiqueta: dos números largos unidos por un guion (como el de Meta).</summary>
        internal static readonly Regex ID_TRANSACCION_SIN_ETIQUETA = new Regex(@"(?<!\d)(?<id>\d{10,}-\d{10,})(?!\d)", OPCIONES);

        internal static readonly Regex CUENTA_PUBLICITARIA = new Regex(
            @"(?:Identificador|ID|N[uú]mero)?\s*(?:de\s+)?(?:la\s+)?cuenta\s+publicitaria\s*:?[^\d\n]{0,20}\n?\s*(?<cuenta>\d{6,})", OPCIONES);

        /// <summary>NIF-IVA irlandés: IE + 7 cifras + 1 o 2 letras (o el formato antiguo con una letra en medio).</summary>
        internal static readonly Regex IVA_IRLANDA = new Regex(@"\bIE\s?(?<nif>\d{7}[A-Z]{1,2}|\d[A-Z+*]\d{5}[A-Z])\b", OPCIONES);
        /// <summary>NIF español, con o sin «ES» delante: CIF (letra + 7 cifras + control) o NIF de persona.</summary>
        internal static readonly Regex NIF_ESPANA = new Regex(@"\b(?<es>ES)?\s?(?<nif>[ABCDEFGHJKLMNPQRSUVW]\d{7}[0-9A-J]|\d{8}[A-Z])\b", OPCIONES);

        /// <summary>Una línea de IVA con porcentaje y el importe detrás: «IVA (21 %) 10,56 €».</summary>
        internal static readonly Regex LINEA_IVA = new Regex(
            @"\b(?:IVA|VAT)\b[^\n\d]{0,10}\(?\s*(?<porcentaje>\d{1,2}(?:[.,]\d+)?)\s*%\s*\)?[^\d\n-]{0,20}(?<importe>" + IMPORTE + ")", OPCIONES);

        internal static readonly Regex INVERSION_SUJETO_PASIVO = new Regex(
            @"art[ií]culo\s+196|196\s+de\s+la\s+Directiva|2006/112/CE|inversi[oó]n\s+del\s+sujeto\s+pasivo|reverse\s+charge|liquidar\s+el\s+IVA", OPCIONES);

        internal static readonly Regex EMISOR_META = new Regex(@"Meta\s+Platforms\s+Ireland", OPCIONES);

        /// <summary>Palabras de las líneas que NO son detalle (totales, IVA, pago…).</summary>
        private static readonly Regex NO_ES_DETALLE = new Regex(
            @"^\s*(?:importe|total|subtotal|pagado|pago|iva|vat|impuesto|base\s+imponible|saldo|cr[eé]dito|fecha|identificador|m[eé]todo|factura|n[uú]mero|del\s|desde|periodo|per[ií]odo)", OPCIONES);

        private static readonly Regex COMISION = new Regex(@"comisi[oó]n|comisiones", OPCIONES);

        internal static bool EsComision(string concepto) => concepto != null && COMISION.IsMatch(concepto);

        public static FacturaMetaLeida Extraer(string texto)
        {
            var r = new FacturaMetaLeida();
            if (string.IsNullOrWhiteSpace(texto))
            {
                return r;
            }
            string t = texto.Replace("\r", string.Empty).Replace(' ', ' ');

            Match numero = NUMERO.Match(t);
            r.NumeroFactura = numero.Success ? numero.Value.ToUpperInvariant() : null;

            LeerFecha(t, r);
            LeerImporte(t, r);

            Match id = ID_TRANSACCION.Match(t);
            if (!id.Success)
            {
                id = ID_TRANSACCION_SIN_ETIQUETA.Match(t);
            }
            r.IdTransaccion = id.Success ? id.Groups["id"].Value : null;

            Match cuenta = CUENTA_PUBLICITARIA.Match(t);
            r.CuentaPublicitaria = cuenta.Success ? cuenta.Groups["cuenta"].Value : null;

            Match emisor = IVA_IRLANDA.Match(t);
            r.IvaEmisor = emisor.Success ? "IE" + emisor.Groups["nif"].Value.ToUpperInvariant() : null;
            r.EmisorMeta = EMISOR_META.IsMatch(t);

            foreach (Match nif in NIF_ESPANA.Matches(t))
            {
                // El primero que no sea parte del NIF irlandés
                string valor = (nif.Groups["es"].Success ? "ES" : string.Empty) + nif.Groups["nif"].Value.ToUpperInvariant();
                r.IvaCliente = valor;
                break;
            }

            foreach (Match iva in LINEA_IVA.Matches(t))
            {
                if (TryImporte(iva.Groups["importe"].Value, out decimal importeIva) && importeIva != 0)
                {
                    r.LlevaIva = true;
                    r.ImporteIva = importeIva;
                    break;
                }
            }
            r.InversionSujetoPasivo = INVERSION_SUJETO_PASIVO.IsMatch(t);

            r.Detalle = LeerDetalle(t);
            return r;
        }

        private static void LeerFecha(string t, FacturaMetaLeida r)
        {
            Match conEtiqueta = FECHA_CON_ETIQUETA.Match(t);
            if (conEtiqueta.Success)
            {
                DateTime? fecha = Fecha(FECHA.Match(conEtiqueta.Groups["fecha"].Value));
                if (fecha.HasValue)
                {
                    r.Fecha = fecha;
                    r.FechaOrigen = "Etiqueta";
                    return;
                }
            }
            // Sin etiqueta: la más reciente del texto (el periodo facturado nunca pasa de la fecha de la factura)
            List<DateTime> fechas = FECHA.Matches(t).Cast<Match>().Select(Fecha).Where(f => f.HasValue).Select(f => f.Value).ToList();
            if (fechas.Count > 0)
            {
                r.Fecha = fechas.Max();
                r.FechaOrigen = "UltimaFecha";
            }
        }

        private static void LeerImporte(string t, FacturaMetaLeida r)
        {
            foreach (string etiqueta in ETIQUETAS_TOTAL)
            {
                var conEtiqueta = new Regex(@"(?<![A-Za-zÁÉÍÓÚáéíóú])" + etiqueta + @"\b\s*:?[^\d€$\n]{0,25}\n?\s*(?<valor>(?:€|EUR|US\$|\$|USD)?\s?" + IMPORTE + @"\s?(?:€|EUR|USD|\$)?)", OPCIONES);
                foreach (Match m in conEtiqueta.Matches(t))
                {
                    if (LeerImporteConMoneda(m.Groups["valor"].Value, out decimal importe, out string moneda, true))
                    {
                        r.ImporteTotal = importe;
                        r.Moneda = moneda;
                        r.ImporteOrigen = "Etiqueta";
                        return;
                    }
                }
            }
            // Sin etiqueta: el mayor importe con moneda (nunca uno sin moneda)
            decimal? mayor = null;
            string monedaMayor = null;
            foreach (Match m in IMPORTE_CON_MONEDA.Matches(t))
            {
                if (LeerImporteConMoneda(m.Value, out decimal importe, out string moneda, false) && (!mayor.HasValue || importe > mayor.Value))
                {
                    mayor = importe;
                    monedaMayor = moneda;
                }
            }
            if (mayor.HasValue)
            {
                r.ImporteTotal = mayor;
                r.Moneda = monedaMayor;
                r.ImporteOrigen = "Mayor";
            }
        }

        /// <summary>«50,27 €» → 50,27 y «EUR». Con <paramref name="sinMonedaVale"/>, un importe sin moneda vale (la moneda queda null).</summary>
        private static bool LeerImporteConMoneda(string valor, out decimal importe, out string moneda, bool sinMonedaVale)
        {
            importe = 0;
            moneda = null;
            Match conMoneda = IMPORTE_CON_MONEDA.Match(valor ?? string.Empty);
            if (conMoneda.Success)
            {
                string simbolo = conMoneda.Groups["monedaAntes"].Success ? conMoneda.Groups["monedaAntes"].Value : conMoneda.Groups["monedaDespues"].Value;
                string cifra = conMoneda.Groups["importe"].Success ? conMoneda.Groups["importe"].Value : conMoneda.Groups["importe2"].Value;
                moneda = Moneda(simbolo);
                return TryImporte(cifra, out importe);
            }
            if (!sinMonedaVale)
            {
                return false;
            }
            Match solo = Regex.Match(valor ?? string.Empty, IMPORTE);
            return solo.Success && TryImporte(solo.Value, out importe);
        }

        private static string Moneda(string simbolo)
        {
            string s = (simbolo ?? string.Empty).Trim().ToUpperInvariant();
            if (s == "€" || s == "EUR")
            {
                return "EUR";
            }
            if (s == "$" || s == "US$" || s == "USD")
            {
                return "USD";
            }
            return null;
        }

        /// <summary>«1.234,56» → 1234,56. Pura.</summary>
        internal static bool TryImporte(string valor, out decimal importe)
        {
            string limpio = Regex.Replace(valor ?? string.Empty, @"[.   ]", string.Empty).Replace(',', '.');
            return decimal.TryParse(limpio, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out importe);
        }

        /// <summary>La fecha de un acierto de <see cref="FECHA"/> (también la usa ReglaFacturaCorreo). Null si no es una fecha válida.</summary>
        internal static DateTime? Fecha(Match m)
        {
            if (m == null || !m.Success)
            {
                return null;
            }
            int dia, mes, anio;
            if (m.Groups["dia"].Success)
            {
                dia = int.Parse(m.Groups["dia"].Value, CultureInfo.InvariantCulture);
                mes = NumeroMes(m.Groups["mes"].Value);
                anio = int.Parse(m.Groups["anio"].Value, CultureInfo.InvariantCulture);
            }
            else
            {
                dia = int.Parse(m.Groups["dia2"].Value, CultureInfo.InvariantCulture);
                mes = int.Parse(m.Groups["mes2"].Value, CultureInfo.InvariantCulture);
                anio = int.Parse(m.Groups["anio2"].Value, CultureInfo.InvariantCulture);
            }
            if (mes < 1 || mes > 12 || anio < 2000 || anio > 2100 || dia < 1 || dia > DateTime.DaysInMonth(anio, mes))
            {
                return null;
            }
            return new DateTime(anio, mes, dia);
        }

        internal static int NumeroMes(string mes)
        {
            string m = (mes ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            string[] prefijos = { "ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic" };
            if (m.StartsWith("set", StringComparison.Ordinal))
            {
                return 9;
            }
            for (int i = 0; i < prefijos.Length; i++)
            {
                if (m.StartsWith(prefijos[i], StringComparison.Ordinal))
                {
                    return i + 1;
                }
            }
            return 0;
        }

        /// <summary>
        /// El detalle: cada línea «concepto … importe €» (o el concepto en una línea y el importe solo en la siguiente) que no sea un total,
        /// el IVA, una fecha o una etiqueta. Si el PDF trae además subtotales por conjunto de anuncios, la suma no cuadrará y la regla lo dirá.
        /// </summary>
        private static List<LineaFacturaMeta> LeerDetalle(string t)
        {
            var lineas = t.Split('\n').Select(l => l.Trim()).ToList();
            var detalle = new List<LineaFacturaMeta>();
            var soloImporte = new Regex(@"^(?:€|EUR)?\s?(?<importe>" + IMPORTE + @")\s?(?:€|EUR)?$", OPCIONES);
            var conceptoEImporte = new Regex(@"^(?<concepto>.*?[A-Za-zÁÉÍÓÚÑáéíóúñ].*?)\s+(?:€|EUR)?\s?(?<importe>" + IMPORTE + @")\s?(?:€|EUR)$", OPCIONES);
            for (int i = 0; i < lineas.Count; i++)
            {
                string linea = lineas[i];
                if (linea.Length == 0)
                {
                    continue;
                }
                Match junto = conceptoEImporte.Match(linea);
                if (junto.Success)
                {
                    Anadir(detalle, junto.Groups["concepto"].Value, junto.Groups["importe"].Value);
                    continue;
                }
                if (i + 1 < lineas.Count && Regex.IsMatch(linea, "[A-Za-zÁÉÍÓÚÑáéíóúñ]") && !IMPORTE_CON_MONEDA.IsMatch(linea))
                {
                    Match siguiente = soloImporte.Match(lineas[i + 1]);
                    if (siguiente.Success && (lineas[i + 1].Contains("€") || lineas[i + 1].ToUpperInvariant().Contains("EUR")))
                    {
                        if (Anadir(detalle, linea, siguiente.Groups["importe"].Value))
                        {
                            i++;
                        }
                    }
                }
            }
            return detalle;
        }

        private static bool Anadir(List<LineaFacturaMeta> detalle, string concepto, string importe)
        {
            string limpio = (concepto ?? string.Empty).Trim().TrimEnd(':').Trim();
            if (limpio.Length == 0 || NO_ES_DETALLE.IsMatch(limpio) || FECHA.IsMatch(limpio) || !TryImporte(importe, out decimal valor))
            {
                return false;
            }
            detalle.Add(new LineaFacturaMeta { Concepto = limpio, Importe = valor });
            return true;
        }
    }

    /// <summary>Lo que decide <see cref="ReglaFacturaMeta"/>.</summary>
    public class DecisionFacturaMeta
    {
        public bool Registrable { get; set; }
        /// <summary>Por qué no (de usted). Vacía si se puede registrar.</summary>
        public List<string> Motivos { get; set; } = new List<string>();
        /// <summary>«No se registra sola, revísela Administración: …» o null.</summary>
        public string Mensaje => Registrable ? null : "No se registra sola, revísela Administración: " + string.Join(" ", Motivos);
    }

    /// <summary>
    /// ¿Se puede registrar sola? Solo si: emisor Meta Platforms Ireland con su IVA, cliente con nuestro NIF, EUR, número de factura, fecha e
    /// importe encontrados, sin IVA y con la frase de inversión del sujeto pasivo, y, si hay detalle, que la suma cuadre con el total.
    /// Si algo falla, no se registra y se dice por qué. Pura.
    /// </summary>
    public static class ReglaFacturaMeta
    {
        public const string IVA_META = "IE9692928F";
        public const string NIF_NUEVA_VISION = "A78368255";

        public static DecisionFacturaMeta Decidir(FacturaMetaLeida f)
        {
            var d = new DecisionFacturaMeta();
            if (f == null)
            {
                d.Motivos.Add("No se ha podido leer el PDF.");
                return d;
            }
            if (f.NumeroFactura == null)
            {
                d.Motivos.Add("No se encuentra el número de factura (FBADS-…).");
            }
            if (!f.Fecha.HasValue)
            {
                d.Motivos.Add("No se encuentra la fecha de la factura.");
            }
            if (!f.ImporteTotal.HasValue)
            {
                d.Motivos.Add("No se encuentra el importe pagado.");
            }
            else if (f.ImporteTotal.Value <= 0)
            {
                d.Motivos.Add($"El importe ({f.ImporteTotal.Value:0.00}) no es positivo.");
            }
            if (f.Moneda != "EUR")
            {
                d.Motivos.Add(f.Moneda == null ? "No se sabe en qué moneda está el importe." : $"El importe está en {f.Moneda}, no en euros.");
            }
            if (!f.EmisorMeta || !string.Equals(f.IvaEmisor, IVA_META, StringComparison.OrdinalIgnoreCase))
            {
                d.Motivos.Add($"El emisor no es Meta Platforms Ireland Limited con IVA {IVA_META} (leído: {(f.EmisorMeta ? "Meta Platforms Ireland" : "otro emisor")}, IVA {f.IvaEmisor ?? "sin encontrar"}).");
            }
            string cliente = (f.IvaCliente ?? string.Empty).ToUpperInvariant();
            if (cliente.StartsWith("ES", StringComparison.Ordinal))
            {
                cliente = cliente.Substring(2);
            }
            if (cliente != NIF_NUEVA_VISION)
            {
                d.Motivos.Add($"La factura no está a nombre de Nueva Visión ({NIF_NUEVA_VISION}): NIF leído {f.IvaCliente ?? "sin encontrar"}.");
            }
            if (f.LlevaIva)
            {
                d.Motivos.Add($"La factura lleva IVA ({f.ImporteIva:0.00}): las de Meta van sin IVA, por inversión del sujeto pasivo.");
            }
            else if (!f.InversionSujetoPasivo)
            {
                d.Motivos.Add("No aparece la frase de inversión del sujeto pasivo: no se puede asegurar que vaya sin IVA.");
            }
            if (f.Detalle.Count > 0 && f.ImporteTotal.HasValue)
            {
                decimal suma = f.Detalle.Sum(l => l.Importe);
                if (suma != f.ImporteTotal.Value)
                {
                    d.Motivos.Add($"El detalle suma {suma:0.00} y el total es {f.ImporteTotal.Value:0.00}.");
                }
            }
            d.Registrable = d.Motivos.Count == 0;
            return d;
        }
    }
}
