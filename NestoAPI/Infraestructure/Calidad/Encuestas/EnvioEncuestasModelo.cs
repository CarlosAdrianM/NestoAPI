using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.ChequesRegalo;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    // NestoAPI#914, encuestas a clientes, corte E2 (Carlos 09/12/26): lo necesario para poder ENVIAR, sin enviar a ningún cliente mientras el
    // interruptor Calidad.EncuestasEnvio no valga «1». Definiciones en docs/claude/calidad-kpi.md, «Encuestas a clientes, corte E2».

    /// <summary>La nota de una encuesta (Carlos 04/12/26: obligatoria; 09/12/26: en español, como el tablero). Se guarda el número.</summary>
    public enum NotaEncuesta
    {
        Mal = 1,
        Regular = 2,
        Bien = 3,
        Excelente = 4
    }

    /// <summary>Los textos y la lectura de la nota (los textos son los del tablero, <see cref="ReglaNotaKpi"/>). PURA.</summary>
    public static class ReglaNotaEncuesta
    {
        public static readonly IReadOnlyList<NotaEncuesta> Todas = new[] { NotaEncuesta.Mal, NotaEncuesta.Regular, NotaEncuesta.Bien, NotaEncuesta.Excelente };

        public static string Texto(NotaEncuesta nota)
        {
            switch (nota)
            {
                case NotaEncuesta.Mal: return ReglaNotaKpi.Texto(NotaKpi.POOR);
                case NotaEncuesta.Regular: return ReglaNotaKpi.Texto(NotaKpi.FAIR);
                case NotaEncuesta.Bien: return ReglaNotaKpi.Texto(NotaKpi.GOOD);
                default: return ReglaNotaKpi.Texto(NotaKpi.FANTASTIC);
            }
        }

        /// <summary>«1»…«4» o el texto («mal», «Excelente»…, sin distinguir mayúsculas). Null si no es una nota.</summary>
        public static NotaEncuesta? Leer(string valor)
        {
            string limpio = valor?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            if (int.TryParse(limpio, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                return n >= 1 && n <= 4 ? (NotaEncuesta?)n : null;
            }
            foreach (NotaEncuesta nota in Todas)
            {
                if (string.Equals(limpio, Texto(nota), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(limpio, nota.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return nota;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// El enlace de una encuesta: un <see cref="EnlaceFirmado"/> (el núcleo del pase de acceso a la app) con su propio secreto. Opaco, apto
    /// para URL, sin nada del cliente; la caducidad y a quién corresponde van en dbo.CalidadEncuestasEnvios, por la huella.
    /// </summary>
    public static class EnlaceEncuesta
    {
        /// <summary>Días que vale el enlace (contestar y cambiar la nota). Decisión del agente: el mismo plazo que el pase de la app.</summary>
        public const int DIAS_VALIDEZ = 30;
        /// <summary>Clave propia en secretos.config (opcional). Sin ella, se deriva de as:AudienceSecret con otra etiqueta.</summary>
        public const string SETTING_SECRETO = "Calidad:SecretoEncuestas";
        private const string ETIQUETA_DERIVACION = "NestoAPI enlace de encuesta a clientes v1";
        /// <summary>La ruta pública (anónima): https://api.nuevavision.es/encuesta/{enlace}[/{nota}].</summary>
        public const string RUTA = "encuesta";

        public static byte[] Secreto() => EnlaceFirmado.Secreto(SETTING_SECRETO, ETIQUETA_DERIVACION);

        public static string Crear(byte[] secreto, out string huella) => EnlaceFirmado.Crear(secreto, out huella);

        public static bool Leer(string enlace, byte[] secreto, out string huella) => EnlaceFirmado.Leer(enlace, secreto, out huella);

        /// <summary>La página de la encuesta (sin nota: enseña la pregunta) o el enlace de un botón (con nota: la registra).</summary>
        public static string Url(string enlace, NotaEncuesta? nota = null, string urlBase = null)
        {
            string raiz = string.IsNullOrWhiteSpace(urlBase) ? MiniaturasChequeRegalo.UrlPublicaApi : urlBase.Trim().TrimEnd('/');
            string url = $"{raiz}/{RUTA}/{Uri.EscapeDataString(enlace ?? string.Empty)}";
            return nota.HasValue ? $"{url}/{((int)nota.Value).ToString(CultureInfo.InvariantCulture)}" : url;
        }
    }

    /// <summary>Una fila de dbo.CalidadEncuestasEnvios (Scripts/Issue914v_CalidadEncuestasEnvios.sql).</summary>
    public class EnvioEncuestaGuardado
    {
        public int Id { get; set; }
        /// <summary>La encuesta decidida por el gobernador (dbo.CalidadEncuestas.Id). Null en los ensayos.</summary>
        public int? EncuestaId { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Tema { get; set; }
        public string Origen { get; set; }
        public int? Pedido { get; set; }
        /// <summary>El vendedor al que se le cuenta (el de la pregunta en el tema Vendedor; si no, el de la ficha al enviarla).</summary>
        public string Vendedor { get; set; }
        /// <summary>El vendedor de la ficha al enviarla («el vendedor del momento»).</summary>
        public string VendedorFicha { get; set; }
        public string Canal { get; set; }
        /// <summary>El correo al que fue (null por push).</summary>
        public string Destino { get; set; }
        /// <summary>La pregunta tal cual se hizo (la página la repite).</summary>
        public string Pregunta { get; set; }
        public string Huella { get; set; }
        public DateTime EnviadaEl { get; set; }
        public DateTime Caduca { get; set; }
        public bool Ensayo { get; set; }
        public string Usuario { get; set; }
        public string Error { get; set; }
    }

    /// <summary>Una fila de dbo.CalidadEncuestasRespuestas (una por envío).</summary>
    public class RespuestaEncuestaGuardada
    {
        public int EnvioId { get; set; }
        public NotaEncuesta Nota { get; set; }
        public string Comentario { get; set; }
        public DateTime RespondidaEl { get; set; }
        public DateTime ModificadaEl { get; set; }
        public DateTime? ComentadaEl { get; set; }
        public int CambiosNota { get; set; }
        /// <summary>Cambió de nota a los pocos segundos (un antivirus de correo que abre todos los botones): no cuenta como contestada.</summary>
        public bool Dudosa { get; set; }
    }

    public enum EstadoEnlaceEncuesta
    {
        Valido,
        NoValido,
        Caducado
    }

    /// <summary>
    /// Qué vale un enlace y qué hace pulsar un botón. PURA.
    /// <para>«Contestada» (lo que lee el gobernador y los resultados) = tiene respuesta y NO es dudosa. Dudosa = la nota cambió a otra en
    /// menos de <see cref="SEGUNDOS_RAFAGA"/> segundos desde la anterior: lo que hacen los antivirus de correo que abren todos los enlaces
    /// de un mensaje. Un cambio pasado ese tiempo (una persona) la vuelve a dar por buena.</para>
    /// </summary>
    public static class ReglaRespuestaEncuesta
    {
        public const int SEGUNDOS_RAFAGA = 30;
        public const int LONGITUD_COMENTARIO = 1000;

        public static EstadoEnlaceEncuesta Estado(EnvioEncuestaGuardado envio, DateTime ahora)
        {
            if (envio == null)
            {
                return EstadoEnlaceEncuesta.NoValido;
            }
            return ahora > envio.Caduca ? EstadoEnlaceEncuesta.Caducado : EstadoEnlaceEncuesta.Valido;
        }

        /// <summary>
        /// La respuesta tras pulsar <paramref name="nota"/>. Idempotente: la misma nota otra vez no cambia nada (<paramref name="cambia"/> =
        /// false), así que el mismo enlace nunca crea dos respuestas ni cuenta dos cambios.
        /// </summary>
        public static RespuestaEncuestaGuardada AplicarNota(RespuestaEncuestaGuardada previa, int envioId, NotaEncuesta nota, DateTime ahora, out bool cambia)
        {
            if (previa == null)
            {
                cambia = true;
                return new RespuestaEncuestaGuardada { EnvioId = envioId, Nota = nota, RespondidaEl = ahora, ModificadaEl = ahora };
            }
            if (previa.Nota == nota)
            {
                cambia = false;
                return previa;
            }
            cambia = true;
            return new RespuestaEncuestaGuardada
            {
                EnvioId = envioId,
                Nota = nota,
                Comentario = previa.Comentario,
                ComentadaEl = previa.ComentadaEl,
                RespondidaEl = previa.RespondidaEl,
                ModificadaEl = ahora,
                CambiosNota = previa.CambiosNota + 1,
                Dudosa = (ahora - previa.ModificadaEl).TotalSeconds < SEGUNDOS_RAFAGA
            };
        }

        /// <summary>El comentario limpio y recortado; null si está vacío.</summary>
        public static string LimpiarComentario(string comentario)
        {
            string limpio = comentario?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            return limpio.Length <= LONGITUD_COMENTARIO ? limpio : limpio.Substring(0, LONGITUD_COMENTARIO);
        }

        public static bool Contestada(RespuestaEncuestaGuardada r) => r != null && !r.Dudosa;
    }

    /// <summary>
    /// Los navegadores que no son una persona (antivirus de correo, vistas previas, robots): con ellos un GET de un botón NO registra la nota
    /// (solo enseña la página). Sin agente, tampoco. PURA.
    /// </summary>
    public static class ReglaAgenteAutomatico
    {
        private static readonly string[] MARCAS = { "bot", "crawler", "spider", "preview", "scanner", "safelinks", "urldefense", "proofpoint",
            "mimecast", "barracuda", "symantec", "trendmicro", "fireeye", "curl", "wget", "python-requests", "go-http-client", "java/", "okhttp",
            "headless", "microsoft office", "ms-office", "outlook-ios-linkpreview", "skypeuripreview", "whatsapp", "facebookexternalhit",
            "slackbot", "telegrambot", "googleimageproxy" };

        public static bool EsAutomatico(string agente)
        {
            if (string.IsNullOrWhiteSpace(agente))
            {
                return true;
            }
            string a = agente.ToLowerInvariant();
            return MARCAS.Any(m => a.Contains(m));
        }
    }

    /// <summary>
    /// Qué se pregunta y cómo se titula, según el evento que la dispara (el tema y la fuente de E1). De usted, una sola pregunta, sin
    /// precios ni importes. PURA.
    /// </summary>
    public static class ReglaPreguntaEncuesta
    {
        public static string Pregunta(string tema, string origen, int? pedido, string nombreVendedor, string nombreProducto)
        {
            switch (Tema(tema))
            {
                case TemaEncuesta.PreparacionEntrega:
                    return pedido.HasValue
                        ? $"¿Qué le parecieron la preparación y la entrega de su pedido {pedido.Value.ToString(CultureInfo.InvariantCulture)}?"
                        : "¿Qué le parecieron la preparación y la entrega de su último pedido?";
                case TemaEncuesta.Vendedor:
                    return string.IsNullOrWhiteSpace(nombreVendedor)
                        ? "¿Cómo valora la atención de su comercial?"
                        : $"¿Cómo valora la atención de {nombreVendedor.Trim()}?";
                case TemaEncuesta.ProblemaResuelto:
                    return "¿Cómo valora la forma en que lo hemos resuelto?";
                case TemaEncuesta.AdministracionCobro:
                    return "¿Cómo valora la gestión de sus facturas y recibos con nosotros?";
                case TemaEncuesta.InformacionTecnica:
                    if (string.Equals(origen, "TecnicaAsistenciaEvento", StringComparison.OrdinalIgnoreCase))
                    {
                        return "¿Qué le pareció el curso?";
                    }
                    if (string.Equals(origen, "TecnicaFormacionSinEvento", StringComparison.OrdinalIgnoreCase))
                    {
                        return "¿Qué le pareció la formación?";
                    }
                    return string.IsNullOrWhiteSpace(nombreProducto)
                        ? "¿Cómo valora la información y la ayuda que ha recibido para usar su aparato?"
                        : $"¿Cómo valora la información y la ayuda que ha recibido para usar {nombreProducto.Trim()}?";
                default:
                    return "¿Cómo valora nuestro servicio?";
            }
        }

        /// <summary>El asunto del correo («Una pregunta sobre su pedido 930001»).</summary>
        public static string Asunto(string tema, string origen, int? pedido, string nombreVendedor)
        {
            switch (Tema(tema))
            {
                case TemaEncuesta.PreparacionEntrega:
                    return pedido.HasValue ? $"Una pregunta sobre su pedido {pedido.Value.ToString(CultureInfo.InvariantCulture)}" : "Una pregunta sobre su pedido";
                case TemaEncuesta.Vendedor:
                    return string.IsNullOrWhiteSpace(nombreVendedor) ? "Una pregunta sobre la atención que recibe" : $"Una pregunta sobre la atención de {nombreVendedor.Trim()}";
                case TemaEncuesta.ProblemaResuelto:
                    return "Una pregunta sobre la incidencia que resolvimos";
                case TemaEncuesta.AdministracionCobro:
                    return "Una pregunta sobre sus facturas y recibos";
                case TemaEncuesta.InformacionTecnica:
                    return string.Equals(origen, "TecnicaAsistenciaEvento", StringComparison.OrdinalIgnoreCase) ? "Una pregunta sobre el curso"
                        : string.Equals(origen, "TecnicaFormacionSinEvento", StringComparison.OrdinalIgnoreCase) ? "Una pregunta sobre su formación"
                        : "Una pregunta sobre su aparato";
                default:
                    return "Una pregunta sobre nuestro servicio";
            }
        }

        private static TemaEncuesta? Tema(string tema) => Enum.TryParse(tema?.Trim(), out TemaEncuesta t) ? t : (TemaEncuesta?)null;
    }

    /// <summary>A qué vendedor se cuenta una encuesta en los resultados. PURA.</summary>
    public static class ReglaVendedorResultadoEncuesta
    {
        /// <summary>En el tema Vendedor, el vendedor por el que se pregunta; en el resto, el de la ficha al enviarla.</summary>
        public static string Vendedor(string tema, string vendedorPregunta, string vendedorFicha)
        {
            string pregunta = vendedorPregunta?.Trim();
            if (string.Equals(tema?.Trim(), TemaEncuesta.Vendedor.ToString(), StringComparison.Ordinal) && !string.IsNullOrEmpty(pregunta))
            {
                return pregunta;
            }
            string ficha = vendedorFicha?.Trim();
            return string.IsNullOrEmpty(ficha) ? pregunta : ficha;
        }
    }

    /// <summary>Las candidatas de muestra para ver y ensayar el correo sin datos de un cliente (una por fuente de E1).</summary>
    public static class MuestrasEncuesta
    {
        public const string ORIGEN_POR_DEFECTO = "EntregaPedido";

        public static CandidataEncuesta De(string origen)
        {
            string o = string.IsNullOrWhiteSpace(origen) ? ORIGEN_POR_DEFECTO : origen.Trim();
            var c = new CandidataEncuesta { Empresa = Models.Constantes.Empresas.EMPRESA_POR_DEFECTO, Cliente = "MUESTRA", Contacto = "0", Origen = o, Dia = DateTime.Today };
            switch (o.ToUpperInvariant())
            {
                case "VENDEDORPRIMERPEDIDO":
                case "VENDEDORCAMBIOFICHA":
                case "VENDEDORPELUQUERIACAMBIOFICHA":
                    c.Tema = TemaEncuesta.Vendedor;
                    c.NombreVendedor = "Paloma Sánchez";
                    c.Motivo = "Desde hace unas semanas le atiende Paloma Sánchez de estética.";
                    break;
                case "PROBLEMANOTAENTREGAPENDIENTE":
                case "PROBLEMAREENVIOENTREGADO":
                case "PROBLEMABULTOSPENDIENTESCERRADOS":
                case "PROBLEMARECTIFICATIVA":
                    c.Tema = TemaEncuesta.ProblemaResuelto;
                    c.Pedido = 930001;
                    c.Motivo = "Hace unos días recibió lo que se quedó pendiente de entregar del pedido 930001.";
                    break;
                case "COBROPRIMERGIRO":
                    c.Tema = TemaEncuesta.AdministracionCobro;
                    c.Motivo = "Hace unos días le pasamos al banco su primer recibo.";
                    break;
                case "TECNICAAPARATO":
                case "TECNICAFORMACIONSINEVENTO":
                case "TECNICAASISTENCIAEVENTO":
                    c.Tema = TemaEncuesta.InformacionTecnica;
                    c.NombreProducto = "el aparato de radiofrecuencia";
                    c.Motivo = "Recibió el aparato hace unos días y ya lleva un tiempo con él.";
                    break;
                default:
                    c.Origen = ORIGEN_POR_DEFECTO;
                    c.Tema = TemaEncuesta.PreparacionEntrega;
                    c.Pedido = 930001;
                    c.Motivo = "Recibió el pedido 930001 hace un par de días.";
                    break;
            }
            return c;
        }
    }

    /// <summary>Los parámetros de ParametrosUsuario «(defecto)» del envío (E2).</summary>
    public static class ParametrosEnvioEncuestas
    {
        /// <summary>Interruptor del ENVÍO a clientes: SOLO «1» enciende; sin fila, apagado (nace apagado y nadie lo ha encendido).</summary>
        public const string ENVIO = "Calidad.EncuestasEnvio";
        /// <summary>
        /// Interruptor de la PUSH (solo «1»; sin fila, apagado): la app de clientes todavía no abre el enlace de una push de tipo Encuesta.
        /// Apagado, a quien tiene la app se le manda por correo si tiene correo.
        /// </summary>
        public const string ENVIO_PUSH = "Calidad.EncuestasEnvioPush";
        /// <summary>Las encuestas decididas hace más de estos días y sin mandar ya no se mandan (lo del fin de semana sale el lunes).</summary>
        public const int DIAS_PENDIENTE = 4;
        /// <summary>La baja que se da desde la página de la encuesta (CorreosPostCompraBajas.Tipo, sin CHECK).</summary>
        public const string TIPO_BAJA = "EncuestasCalidad";
    }
}
