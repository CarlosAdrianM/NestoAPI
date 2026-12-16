using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>NestoAPI#857: un pedido de compra ENVIADO y sin recibir (alguna línea -1/1 con Enviado), con lo que sirve para reconocerlo.</summary>
    public class PedidoCompraEnAire
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public string NombreProveedor { get; set; }
        /// <summary>Proveedores.Web (de ahí sale un dominio).</summary>
        public string Web { get; set; }
        /// <summary>Correos de las personas de contacto del proveedor.</summary>
        public List<string> Correos { get; set; } = new List<string>();
        /// <summary>CabPedidoCmp.[Fecha Modificación] (cuando se crea el pedido).</summary>
        public DateTime? FechaEnvio { get; set; }
        /// <summary>Solo en el histórico: CabPedidoCmp.Fecha.</summary>
        public DateTime? FechaPedido { get; set; }
        /// <summary>Solo en el histórico: el último albarán si ya no le queda nada pendiente; null si sigue en el aire.</summary>
        public DateTime? FechaRecibidoEntero { get; set; }
        /// <summary>Fase 3: líneas enviadas y sin recibir (en el job; en el histórico, las del filtro).</summary>
        public int LineasPendientes { get; set; }
        /// <summary>Fase 3: líneas ya albaraneadas del pedido (si hay, lo pendiente es un resto).</summary>
        public int LineasYaRecibidas { get; set; }
        /// <summary>NestoAPI#897: Proveedores.ControlPendientes (lo que no tienen se queda en el aire y lo mandan con otro pedido).</summary>
        public bool ControlPendientes { get; set; }
        /// <summary>NestoAPI#897: PedidosCompraEnvios.FechaEnvio (el primer envío; null sin Scripts/Issue853 o sin fila).</summary>
        public DateTime? FechaPrimerEnvio { get; set; }
    }

    public class CandidatoPedidoCompra
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        /// <summary><see cref="AsignadorPedidosCompra.MOTIVO_NUMERO"/>, _CORREO, _DOMINIO o _NOMBRE.</summary>
        public string Motivo { get; set; }
        /// <summary>NestoAPI#897: por qué se ha elegido este pedido (control de pendientes); solo viaja si lo hay.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Explicacion { get; set; }
    }

    public class AsignacionPedidoCompra
    {
        /// <summary>El proveedor, solo si todos los candidatos son de uno; null si no hay o hay varios.</summary>
        public string ProveedorPropuesto { get; set; }
        public List<CandidatoPedidoCompra> Candidatos { get; set; } = new List<CandidatoPedidoCompra>();
    }

    public class AlbaranPedidoCompra
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public DateTime FechaAlbaran { get; set; }
    }

    /// <summary>
    /// NestoAPI#857: asignación EN SOMBRA (pura) de un correo de seguimiento a pedidos de compra en el aire. Por este orden, y se
    /// queda con el primer criterio que encuentra algo: (1) un número de pedido nuestro en el asunto o el cuerpo; (1 bis, fase 3) quien
    /// expide el paquete está en la memoria de remitentes del paquete (todos los pedidos en el aire de su proveedor); (2) la dirección
    /// del remitente (directo u original de un reenvío) es la de un contacto del proveedor; (3) su dominio es el del proveedor (web o
    /// contactos; nunca uno de correo gratuito, nuestro o de una agencia); (4) el nombre del proveedor sale en el texto. Con (2)-(4)
    /// TODOS los pedidos en el aire de ese proveedor son candidatos: no se elige uno a ciegas. (5) NestoAPI#905: si nada de lo anterior da
    /// proveedor, el remitente del paquete que nombra la agencia casa con el nombre de UN proveedor (<see cref="ReglaNombreRemitentePaquete"/>).
    /// </summary>
    public static class AsignadorPedidosCompra
    {
        public const string MOTIVO_NUMERO = "Número";
        public const string MOTIVO_CORREO = "Correo";
        public const string MOTIVO_DOMINIO = "Dominio";
        public const string MOTIVO_NOMBRE = "Nombre";
        /// <summary>Fase 3: quien expide el paquete está en la memoria de remitentes (dbo.ComprasRemitentesPaquete).</summary>
        public const string MOTIVO_REMITENTE_PAQUETE = "RemitentePaquete";
        /// <summary>Fase 3: heredado de otro correo del mismo envío (comparten un código de seguimiento, <see cref="MismoEnvio"/>).</summary>
        public const string MOTIVO_MISMO_ENVIO = "MismoEnvio";
        /// <summary>NestoAPI#857e: el número del pedido sale en el PDF adjunto de un aviso de salida del proveedor (<see cref="ExtractorAvisoSalida"/>).</summary>
        public const string MOTIVO_PDF_ADJUNTO = "PdfAdjunto";
        /// <summary>NestoAPI#857g: la referencia del remitente es el pedido del proveedor de una confirmación suya (<see cref="ReglaPedidoProveedor"/>).</summary>
        public const string MOTIVO_PEDIDO_PROVEEDOR = "PedidoProveedor";
        /// <summary>20/11/26: los productos del aviso de salida casan con las líneas en el aire de ese pedido (<see cref="ReglaLineasAvisoSalida"/>).</summary>
        public const string MOTIVO_LINEAS_AVISO = "LineasAviso";
        /// <summary>NestoAPI#905: el remitente del paquete que nombra la agencia casa con el nombre de UN proveedor (<see cref="ReglaNombreRemitentePaquete"/>).</summary>
        public const string MOTIVO_NOMBRE_REMITENTE_PAQUETE = "NombreRemitentePaquete";
        /// <summary>NestoAPI#897: proveedor con control de pendientes: el pedido en curso más antiguo (<see cref="ReglaControlPendientes"/>).</summary>
        public const string MOTIVO_CONTROL_PENDIENTES = "ControlPendientes";
        /// <summary>NestoAPI#857i: la delegación de origen de la agencia es de UN proveedor que ya ha mandado desde allí (<see cref="ReglaOrigenAgencia"/>).</summary>
        public const string MOTIVO_ORIGEN_AGENCIA = "OrigenAgencia";
        /// <summary>NestoAPI#857i: desde ese origen han mandado varios proveedores: por asignar, sin que otra regla elija (<see cref="ReglaOrigenAgencia"/>).</summary>
        public const string MOTIVO_ORIGEN_AGENCIA_VARIOS = "OrigenAgenciaVarios";
        /// <summary>
        /// 02/12/26: la referencia del remitente que da la agencia contiene el albarán de un aviso de salida del mismo proveedor que ya tiene
        /// pedido (<see cref="ReglaReferenciaContieneAlbaran"/>). Criterio fuerte.
        /// </summary>
        public const string MOTIVO_ALBARAN_EN_REFERENCIA = "AlbaranEnReferencia";
        /// <summary>
        /// 02/12/26: la referencia del remitente que da la agencia lleva la misma orden del proveedor que otro envío suyo ya asignado a un pedido
        /// (<see cref="ReglaMismaOrdenProveedor"/>). Criterio fuerte.
        /// </summary>
        public const string MOTIVO_MISMA_ORDEN_PROVEEDOR = "MismaOrdenProveedor";
        public const int MAXIMO_CANDIDATOS = 20;
        public const int LONGITUD_MINIMA_NOMBRE = 5;

        /// <summary>
        /// NestoAPI#853 (ahora la asignación escribe en compras): un número de 4 a 8 cifras que es un token PROPIO: no pegado a letras, guiones
        /// ni subrayados de una referencia («SO252231WKOUT77626» no da ni 252231 ni 77626), ni parte de un número con decimales o de una fecha.
        /// </summary>
        private static readonly Regex Numeros = new Regex(@"(?<![\p{L}\d.,/\-_])\d{4,8}(?![\p{L}\d\-_]|[.,/]\d)", RegexOptions.Compiled);

        /// <summary>
        /// NestoAPI#853: lo que va justo antes de un número de pedido (en minúsculas y sin tildes): una etiqueta de pedido o referencia
        /// («pedido», «nº pedido», «su pedido», «PO», «purchase order», «order», «ref», «referencia», «s/ref», «n/ref»…) seguida solo de
        /// separadores y palabras de relleno («nº», «número», «de», «del remitente»…), dentro de los <see cref="VENTANA_ETIQUETA"/> caracteres
        /// anteriores.
        /// </summary>
        private static readonly Regex EtiquetaPedido = new Regex(
            @"(?:^|[^a-z0-9])(?:pedido|purchase\s+order|order|orden|po|p\.o|ref|referencia|reference|s/ref|n/ref|s/pedido|n/pedido)" +
            @"(?:[\s:#.\-º°]+|(?<![a-z])(?:n[º°o]|num|numero|number|no|de|del|su|nuestro|remitente|cliente|compra|pedido)(?![a-z]))*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal const int VENTANA_ETIQUETA = 30;

        internal static readonly string[] DominiosGratuitos =
        {
            "gmail.com", "googlemail.com", "hotmail.com", "hotmail.es", "outlook.com", "outlook.es", "live.com", "msn.com", "yahoo.com",
            "yahoo.es", "icloud.com", "me.com", "gmx.com", "gmx.es", "protonmail.com", "proton.me", "telefonica.net", "terra.es", "ono.com"
        };

        private static readonly HashSet<string> SufijosSociedad = new HashSet<string>
        {
            "S", "L", "A", "U", "SL", "SA", "SLU", "SAU", "SLL", "SC", "CB", "COOP", "SCOOP", "LTD", "LIMITED", "GMBH", "SRL", "SPA",
            "INC", "LLC", "BV", "SAS", "SARL", "AG", "CO", "Y", "CIA", "SLNE", "SCP", "SCCL", "SCL", "SRLS", "PLC", "CORP", "KG", "OHG", "NV", "SPRL"
        };

        /// <param name="remitentePaquete">Quién expide el paquete según el aviso (<see cref="ExtractorRemitentePaquete"/>).</param>
        /// <param name="recordados">La memoria de remitentes del paquete (dbo.ComprasRemitentesPaquete), como dato.</param>
        /// <param name="numerosQueNoSonPedido">
        /// 25/11/26: los números que la agencia sabe que no son un pedido nuestro («Ref.Cliente.: 128013», la referencia del remitente en DHL):
        /// nunca cuentan como número de pedido.
        /// </param>
        public static AsignacionPedidoCompra Asignar(CorreoCompras correo, IEnumerable<string> remitentesOriginales, IEnumerable<PedidoCompraEnAire> pedidos,
            string remitentePaquete = null, IEnumerable<RemitentePaqueteRecordado> recordados = null, IEnumerable<string> numerosQueNoSonPedido = null)
        {
            var asignacion = new AsignacionPedidoCompra();
            List<PedidoCompraEnAire> enAire = (pedidos ?? Enumerable.Empty<PedidoCompraEnAire>()).Where(p => p != null).ToList();
            if (correo == null || !enAire.Any())
            {
                return asignacion;
            }

            string textoCompleto = (correo.Asunto ?? string.Empty) + "\n" + correo.Texto;
            List<string> direcciones = new[] { correo.RemitenteDireccion }
                .Concat(remitentesOriginales ?? Enumerable.Empty<string>())
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d.Trim().ToLowerInvariant())
                .Where(d => !EsPropio(TextoCorreo.Dominio(d)))
                .Distinct()
                .ToList();
            List<string> dominios = direcciones.Select(TextoCorreo.Dominio)
                .Where(d => d != null && !EsGratuito(d) && !AgenciasEntradaRegistradas.EsDeAgenciaConocida(d))
                .Distinct().ToList();
            string textoNormalizado = " " + TextoCorreo.Normalizar((correo.RemitenteNombre ?? string.Empty) + " " + textoCompleto) + " ";
            List<PedidoCompraEnAire> porRemitente = PorRemitentePaquete(enAire, remitentePaquete, recordados);
            // NestoAPI#905: el nombre del remitente del paquete contra el de los proveedores (solo si casa uno)
            List<PedidoCompraEnAire> porNombreRemitente = ReglaNombreRemitentePaquete.Pedidos(enAire, remitentePaquete);
            var proveedores = enAire.GroupBy(p => (p.Empresa?.Trim() ?? string.Empty) + "|" + (p.Proveedor?.Trim() ?? string.Empty)).ToList();

            // (1) Número de pedido nuestro (NestoAPI#853, ahora se escribe en compras): con una etiqueta de pedido delante, o suelto si su
            // proveedor se reconoce también por otro criterio (correo, dominio, nombre o remitente del paquete). Un código postal o un número
            // metido en una referencia ya no bastan.
            var deLaReferencia = new HashSet<int>((numerosQueNoSonPedido ?? Enumerable.Empty<string>())
                .Select(r => int.TryParse(r?.Trim(), out int n) ? n : 0).Where(n => n > 0));
            List<(int Numero, bool Etiquetado)> numeros = NumerosDePedido(textoCompleto).Where(n => !deLaReferencia.Contains(n.Numero)).ToList();
            var etiquetados = new HashSet<int>(numeros.Where(n => n.Etiquetado).Select(n => n.Numero));
            List<PedidoCompraEnAire> porNumero = enAire.Where(p => etiquetados.Contains(p.Pedido)).ToList();
            if (!porNumero.Any())
            {
                var sueltos = new HashSet<int>(numeros.Where(n => !n.Etiquetado).Select(n => n.Numero));
                porNumero = enAire.Where(p => sueltos.Contains(p.Pedido)
                        && (porRemitente.Contains(p) || porNombreRemitente.Contains(p) || CRITERIOS_PROVEEDOR.Any(m => CasaProveedor(p, m, direcciones, dominios, textoNormalizado))))
                    .ToList();
            }
            if (porNumero.Any())
            {
                return Componer(porNumero, MOTIVO_NUMERO);
            }

            // (1 bis) Fase 3: quien expide el paquete ya lo ha dicho Compras de qué proveedor es
            if (porRemitente.Any())
            {
                return Componer(porRemitente, MOTIVO_REMITENTE_PAQUETE);
            }

            // (2)-(4) Por proveedor
            foreach (string motivo in new[] { MOTIVO_CORREO, MOTIVO_DOMINIO, MOTIVO_NOMBRE })
            {
                List<PedidoCompraEnAire> casan = proveedores
                    .Where(g => CasaProveedor(g.First(), motivo, direcciones, dominios, textoNormalizado))
                    .SelectMany(g => g)
                    .ToList();
                if (casan.Any())
                {
                    return Componer(casan, motivo);
                }
            }

            // (5) NestoAPI#905: ningún criterio ha dado proveedor, pero la agencia nombra quién expide y casa con el nombre de UNO
            if (porNombreRemitente.Any())
            {
                return Componer(porNombreRemitente, MOTIVO_NOMBRE_REMITENTE_PAQUETE);
            }
            return asignacion;
        }

        private static readonly string[] CRITERIOS_PROVEEDOR = { MOTIVO_CORREO, MOTIVO_DOMINIO, MOTIVO_NOMBRE };

        /// <summary>
        /// NestoAPI#853: los números que pueden ser un pedido nuestro (tokens propios de 4 a 8 cifras) y si llevan delante una etiqueta de
        /// pedido o referencia (<see cref="EtiquetaPedido"/>). Puro.
        /// </summary>
        internal static List<(int Numero, bool Etiquetado)> NumerosDePedido(string texto)
        {
            var resultado = new List<(int, bool)>();
            if (string.IsNullOrEmpty(texto))
            {
                return resultado;
            }
            foreach (Match m in Numeros.Matches(texto))
            {
                if (!int.TryParse(m.Value, out int numero) || numero <= 0)
                {
                    continue;
                }
                int inicio = Math.Max(0, m.Index - VENTANA_ETIQUETA);
                resultado.Add((numero, EtiquetaPedido.IsMatch(SinTildes(texto.Substring(inicio, m.Index - inicio)))));
            }
            return resultado;
        }

        /// <summary>En minúsculas y sin tildes, sin tocar la puntuación (al revés que <see cref="TextoCorreo.Normalizar"/>).</summary>
        private static string SinTildes(string texto)
        {
            string descompuesto = texto.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(descompuesto.Length);
            foreach (char c in descompuesto)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    _ = sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }

        /// <summary>Los pedidos en el aire del proveedor que Compras asoció a ese remitente del paquete (misma empresa).</summary>
        internal static List<PedidoCompraEnAire> PorRemitentePaquete(List<PedidoCompraEnAire> enAire, string remitentePaquete,
            IEnumerable<RemitentePaqueteRecordado> recordados)
        {
            string clave = ExtractorRemitentePaquete.Normalizar(remitentePaquete);
            if (clave == null || recordados == null)
            {
                return new List<PedidoCompraEnAire>();
            }
            RemitentePaqueteRecordado recordado = recordados
                .FirstOrDefault(r => r != null && ExtractorRemitentePaquete.Normalizar(r.RemitentePaquete) == clave && !string.IsNullOrWhiteSpace(r.Proveedor));
            if (recordado == null)
            {
                return new List<PedidoCompraEnAire>();
            }
            return enAire.Where(p => string.Equals(p.Proveedor?.Trim(), recordado.Proveedor.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Empresa?.Trim(), recordado.Empresa?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private static bool CasaProveedor(PedidoCompraEnAire proveedor, string motivo, List<string> direcciones, List<string> dominios, string texto)
        {
            List<string> correos = (proveedor.Correos ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToLowerInvariant()).ToList();
            switch (motivo)
            {
                case MOTIVO_CORREO:
                    return correos.Any(direcciones.Contains);
                case MOTIVO_DOMINIO:
                    var suyos = correos.Select(TextoCorreo.Dominio).Concat(new[] { DominioWeb(proveedor.Web) })
                        .Where(d => d != null && !EsGratuito(d) && !EsPropio(d)).ToList();
                    return dominios.Any(d => suyos.Any(s => TextoCorreo.HostDe(d, s) || TextoCorreo.HostDe(s, d)));
                default:
                    string nombre = NombreSinSociedad(proveedor.NombreProveedor);
                    return nombre.Length >= LONGITUD_MINIMA_NOMBRE && texto.Contains(" " + nombre + " ");
            }
        }

        private static AsignacionPedidoCompra Componer(List<PedidoCompraEnAire> pedidos, string motivo)
        {
            List<string> distintos = pedidos.Select(p => p.Proveedor?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new AsignacionPedidoCompra
            {
                ProveedorPropuesto = distintos.Count == 1 ? distintos[0] : null,
                Candidatos = pedidos
                    .GroupBy(p => (p.Empresa?.Trim(), p.Pedido)).Select(g => g.First())
                    .OrderByDescending(p => p.FechaEnvio ?? DateTime.MinValue).ThenByDescending(p => p.Pedido)
                    .Take(MAXIMO_CANDIDATOS)
                    .Select(p => new CandidatoPedidoCompra { Empresa = p.Empresa?.Trim(), Pedido = p.Pedido, Proveedor = p.Proveedor?.Trim(), Motivo = motivo })
                    .ToList()
            };
        }

        /// <summary>«COSMÉTICOS EJEMPLO, S.L.» → «COSMETICOS EJEMPLO».</summary>
        internal static string NombreSinSociedad(string nombre)
        {
            List<string> palabras = TextoCorreo.Normalizar(nombre).Split(' ').Where(p => p.Length > 0).ToList();
            // La forma societaria entera, también partida en letras sueltas («S. L. U.», «C.B.», «S.COOP.»)
            while (palabras.Count > 1)
            {
                // 16/12/26 (FABY LINE, S.R.L.): primero las letras sueltas juntas, de más a menos («S.R.L.», «S.P.A.», «S.A.R.L.»). Letra a letra se
                // quitaba la L y la «R» cortaba: quedaba «FABY LINE S R», que no casaba con ningún correo.
                int sueltas = palabras.AsEnumerable().Reverse().TakeWhile(p => p.Length == 1).Count();
                int juntas = Enumerable.Range(0, Math.Min(Math.Min(sueltas, 4), palabras.Count - 1) + 1).Reverse()
                    .FirstOrDefault(n => n >= 3 && SufijosSociedad.Contains(string.Concat(palabras.Skip(palabras.Count - n))));
                if (juntas > 0)
                {
                    palabras.RemoveRange(palabras.Count - juntas, juntas);
                    continue;
                }
                string ultima = palabras[palabras.Count - 1];
                if (SufijosSociedad.Contains(ultima))
                {
                    palabras.RemoveAt(palabras.Count - 1);
                }
                else if (palabras.Count > 2 && SufijosSociedad.Contains(palabras[palabras.Count - 2] + ultima))
                {
                    palabras.RemoveRange(palabras.Count - 2, 2);
                }
                else
                {
                    break;
                }
            }
            return string.Join(" ", palabras);
        }

        internal static string DominioWeb(string web)
        {
            if (string.IsNullOrWhiteSpace(web))
            {
                return null;
            }
            string limpia = web.Trim();
            if (!limpia.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                limpia = "http://" + limpia;
            }
            if (!Uri.TryCreate(limpia, UriKind.Absolute, out Uri uri) || !uri.Host.Contains("."))
            {
                return null;
            }
            string host = uri.Host.ToLowerInvariant();
            return host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host;
        }

        internal static bool EsGratuito(string dominio) => DominiosGratuitos.Any(g => TextoCorreo.HostDe(dominio, g));
        internal static bool EsPropio(string dominio) => AgenciaEntradaGenerica.DominiosPropios.Any(g => TextoCorreo.HostDe(dominio, g));

        /// <summary>
        /// Medición: de los candidatos, el que se recibió primero el día del correo o después (un albarán de antes no puede ser
        /// la mercancía que avisaba el correo). Null si ninguno se ha recibido aún.
        /// </summary>
        public static AlbaranPedidoCompra DecidirReal(DateTime recibido, IEnumerable<CandidatoPedidoCompra> candidatos, IEnumerable<AlbaranPedidoCompra> albaranes)
        {
            var claves = new HashSet<string>((candidatos ?? Enumerable.Empty<CandidatoPedidoCompra>()).Select(c => Clave(c.Empresa, c.Pedido)));
            return (albaranes ?? Enumerable.Empty<AlbaranPedidoCompra>())
                .Where(a => a != null && claves.Contains(Clave(a.Empresa, a.Pedido)) && a.FechaAlbaran.Date >= recibido.Date)
                .OrderBy(a => a.FechaAlbaran).ThenBy(a => a.Pedido)
                .FirstOrDefault();
        }

        /// <summary>
        /// Histórico (pura): de los pedidos de <see cref="IRepositorioCorreosSeguimiento.LeerPedidosDesde"/>, los que estaban en el
        /// aire el día del correo: hechos ese día o antes y sin recibir entero antes de ese día. Así un correo de marzo no se
        /// asigna a los pedidos en el aire de hoy (y la medición no da por bueno un albarán de un pedido que aún no existía).
        /// </summary>
        public static List<PedidoCompraEnAire> EnAireEl(IEnumerable<PedidoCompraEnAire> pedidos, DateTime dia)
        {
            return (pedidos ?? Enumerable.Empty<PedidoCompraEnAire>())
                .Where(p => p != null)
                .Where(p => (p.FechaPedido ?? p.FechaEnvio) == null || (p.FechaPedido ?? p.FechaEnvio).Value.Date <= dia.Date)
                .Where(p => p.FechaRecibidoEntero == null || p.FechaRecibidoEntero.Value.Date >= dia.Date)
                .ToList();
        }

        internal static string Clave(string empresa, int pedido) => (empresa?.Trim() ?? string.Empty) + "/" + pedido;

        public static string Serializar(List<CandidatoPedidoCompra> candidatos) =>
            candidatos == null || !candidatos.Any() ? null : JsonConvert.SerializeObject(candidatos);

        public static List<CandidatoPedidoCompra> Deserializar(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<CandidatoPedidoCompra>();
            }
            try
            {
                return JsonConvert.DeserializeObject<List<CandidatoPedidoCompra>>(json) ?? new List<CandidatoPedidoCompra>();
            }
            catch (JsonException)
            {
                return new List<CandidatoPedidoCompra>();
            }
        }
    }
}
