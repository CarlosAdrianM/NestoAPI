using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    /// <summary>Lo que pinta el correo (o la push) de UNA encuesta.</summary>
    public class DatosCorreoEncuesta
    {
        public string Asunto { get; set; }
        public string Pregunta { get; set; }
        /// <summary>De usted, por qué se le pregunta (el Motivo de la candidata de E1: «Recibió el pedido 930001 el 20/11.»).</summary>
        public string Motivo { get; set; }
        /// <summary>El enlace firmado (sin él, los botones llevan a una página que dice que el enlace no es válido: la vista previa).</summary>
        public string Enlace { get; set; }
        public string UrlBase { get; set; }
    }

    /// <summary>
    /// NestoAPI#914 E2: LA PLANTILLA (pura) del correo de la encuesta. Como el correo de bienvenida (#911): HTML de tablas con estilos en
    /// línea, modo claro y oscuro, de usted, sin precios. Una pregunta y cuatro botones (Mal, Regular, Bien, Excelente) que son enlaces: al
    /// pulsar uno se apunta la nota y se abre la página de «Gracias» con un cuadro opcional de comentario. Remitente y firma, los del resto de
    /// correos a clientes («El equipo de Nueva Visión», desde la dirección de la tienda online). Cada botón, en el color intenso de su nota con
    /// la letra blanca (<see cref="ColoresNotaKpi"/>, Carlos 16/12/26): se lee igual en claro y en oscuro, porque el botón lleva su propio fondo.
    /// </summary>
    public static class PlantillaCorreoEncuesta
    {
        internal const string COLOR_MARCA = "#BD052B";
        public const string NOMBRE_REMITENTE = "El equipo de Nueva Visión";
        public const string REMITENTE = Constantes.Correos.TIENDA_ONLINE;

        internal const string FRASE_PIE = "Recibe este correo porque es cliente de Nueva Visión. Como mucho le preguntaremos de vez en cuando y " +
            "nunca por lo mismo dos veces seguidas. Si prefiere no recibir más encuestas, puede indicarlo en la página que se abre al contestar " +
            "o respondiendo a este correo. Los avisos de sus pedidos y facturas le seguirán llegando.";

        public static string Generar(DatosCorreoEncuesta d)
        {
            string pregunta = WebUtility.HtmlEncode(d?.Pregunta ?? string.Empty);
            var s = new StringBuilder();
            s.Append("<!DOCTYPE html><html lang=\"es\" xmlns=\"http://www.w3.org/1999/xhtml\"><head>");
            s.Append("<meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
            s.Append("<meta name=\"color-scheme\" content=\"light dark\"><meta name=\"supported-color-schemes\" content=\"light dark\">");
            s.Append("<title>").Append(WebUtility.HtmlEncode(d?.Asunto ?? string.Empty)).Append("</title>");
            s.Append("<style>:root{color-scheme:light dark;supported-color-schemes:light dark;}");
            s.Append("@media (prefers-color-scheme: dark){.nv-fondo{background-color:#16141a !important;}.nv-tarjeta{background-color:#221f28 !important;}");
            s.Append(".nv-texto{color:#ece8f0 !important;}.nv-suave{color:#aba3b4 !important;}}");
            s.Append("[data-ogsc] .nv-fondo{background-color:#16141a !important;}[data-ogsc] .nv-tarjeta{background-color:#221f28 !important;}");
            s.Append("[data-ogsc] .nv-texto{color:#ece8f0 !important;}[data-ogsc] .nv-suave{color:#aba3b4 !important;}");
            // Los botones no cambian en oscuro: fondo intenso de su nota y letra blanca (contraste AA en los dos modos)
            s.Append("[data-ogsc] .nv-boton a{color:#ffffff !important;}");
            s.Append("</style></head>");
            s.Append("<body class=\"nv-fondo\" style=\"margin:0;padding:0;background-color:#f4f4f6;\">");
            s.Append("<div style=\"display:none;max-height:0;overflow:hidden;mso-hide:all;\">Una sola pregunta: pulse la respuesta y listo.</div>");
            s.Append("<table role=\"presentation\" class=\"nv-fondo\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" bgcolor=\"#f4f4f6\" style=\"background-color:#f4f4f6;\"><tr><td align=\"center\" style=\"padding:24px 12px;\">");
            s.Append("<table role=\"presentation\" class=\"nv-tarjeta\" width=\"600\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" bgcolor=\"#ffffff\" style=\"width:100%;max-width:600px;background-color:#ffffff;border-radius:8px;\">");

            s.Append($"<tr><td style=\"padding:28px 32px 8px 32px;border-top:4px solid {COLOR_MARCA};border-radius:8px 8px 0 0;\">");
            s.Append(P("Nueva Visión", "font-size:13px;letter-spacing:1px;text-transform:uppercase;font-weight:bold;", "nv-suave", "#777777"));
            if (!string.IsNullOrWhiteSpace(d?.Motivo))
            {
                s.Append(P(WebUtility.HtmlEncode(d.Motivo.Trim()), "margin-top:8px;", "nv-suave", "#666666"));
            }
            s.Append("<h1 class=\"nv-texto\" style=\"margin:8px 0 0 0;font-family:Arial,Helvetica,sans-serif;font-size:22px;line-height:29px;color:#222222;\">")
                .Append(pregunta).Append("</h1>");
            s.Append("</td></tr>");

            // Los cuatro botones (una fila de tablas: se ven igual en Outlook)
            s.Append("<tr><td style=\"padding:20px 26px 4px 26px;\"><table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr>");
            foreach (NotaEncuesta nota in ReglaNotaEncuesta.Todas)
            {
                string url = WebUtility.HtmlEncode(EnlaceEncuesta.Url(d?.Enlace, nota, d?.UrlBase));
                s.Append("<td width=\"25%\" align=\"center\" style=\"padding:0 6px;\">");
                s.Append("<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr>");
                string intenso = ColoresNotaKpi.De(nota).Intenso;
                s.Append($"<td class=\"nv-boton\" align=\"center\" bgcolor=\"{intenso}\" style=\"background-color:{intenso};border:1px solid {intenso};border-radius:6px;\">");
                s.Append($"<a href=\"{url}\" target=\"_blank\" style=\"display:block;padding:14px 4px;font-family:Arial,Helvetica,sans-serif;font-size:15px;font-weight:bold;color:{ColoresNotaKpi.BLANCO};text-decoration:none;\">")
                    .Append(WebUtility.HtmlEncode(ReglaNotaEncuesta.Texto(nota))).Append("</a>");
                s.Append("</td></tr></table></td>");
            }
            s.Append("</tr></table></td></tr>");

            s.Append("<tr><td style=\"padding:14px 32px 0 32px;\">");
            s.Append(P("Solo le llevará un momento: pulse la respuesta que mejor lo describa. Después, si quiere, podrá dejarnos un comentario."));
            s.Append(P("Gracias por su tiempo.<br>Un saludo,<br>" + WebUtility.HtmlEncode(NOMBRE_REMITENTE), "margin-top:14px;"));
            s.Append("</td></tr>");

            s.Append("<tr><td style=\"padding:24px 32px 28px 32px;\">");
            s.Append("<hr style=\"border:none;border-top:1px solid #e3e3e3;margin:0 0 14px 0;\">");
            s.Append(P(WebUtility.HtmlEncode(FRASE_PIE), "font-size:11px;line-height:16px;", "nv-suave", "#999999"));
            s.Append("</td></tr>");
            s.Append("</table></td></tr></table></body></html>");
            return s.ToString();
        }

        private static string P(string html, string estiloExtra = "", string clase = "nv-texto", string color = "#333333")
            => $"<p class=\"{clase}\" style=\"margin:0 0 12px 0;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:22px;color:{color};{estiloExtra}\">{html}</p>";
    }

    /// <summary>
    /// NestoAPI#914 E2: la push equivalente para quien tiene la app de clientes. Lleva en Datos «tipo» = Encuesta y «url» = la página de la
    /// encuesta (la app tiene que abrirla en el navegador: TiendasNuevaVision aún no lo hace; antes de encender, issue gemela). PURA.
    /// </summary>
    public static class PlantillaPushEncuesta
    {
        public const string TIPO = "Encuesta";

        public static NotificacionPushDTO Generar(DatosCorreoEncuesta d) => new NotificacionPushDTO
        {
            Titulo = d?.Asunto,
            Cuerpo = (d?.Pregunta ?? string.Empty) + " Toque para contestar: es una sola pregunta.",
            Tipo = TIPO,
            Datos = new Dictionary<string, string>
            {
                { "tipo", TIPO },
                { "url", EnlaceEncuesta.Url(d?.Enlace, null, d?.UrlBase) }
            }
        };
    }

    /// <summary>
    /// NestoAPI#914 E2: las páginas que se abren desde el correo (en el móvil). Sobrias, de usted, modo claro y oscuro (prefers-color-scheme),
    /// con el envoltorio de las páginas públicas (<see cref="PaginaHtmlSeguimientoReparto.Documento"/>). Nunca enseñan un error técnico. PURA.
    /// Cada botón y la nota elegida, en el color de su nota (<see cref="ColoresNotaKpi"/>, Carlos 16/12/26): los botones con su fondo intenso y la
    /// letra blanca, la elegida además con «✓» y un anillo; la nota contestada en el texto, en su color suave. Los dos con su propio fondo: se
    /// leen igual en claro y en oscuro.
    /// </summary>
    public static class PaginaEncuesta
    {
        private static readonly string ESTILOS = "<style>" +
            ".notas{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;margin:8px 0 16px}" +
            ".nota-boton{display:block;text-align:center;padding:14px 8px;border-radius:12px;border:1px solid transparent;" +
            "color:" + ColoresNotaKpi.BLANCO + ";text-decoration:none;font-weight:600;font-size:17px}" +
            EstilosNotas() +
            ".nota-boton.elegida{box-shadow:0 0 0 3px var(--fondo),0 0 0 6px var(--texto)}" +
            ".nota-elegida{padding:1px 8px;border-radius:6px;font-weight:700;white-space:nowrap}" +
            "form{margin:0 0 16px}textarea{width:100%;min-height:110px;border-radius:12px;border:1px solid var(--borde);background:var(--tarjeta);" +
            "color:var(--texto);padding:10px;font:inherit}" +
            "button{margin-top:8px;padding:12px 18px;border-radius:12px;border:0;background:var(--marca);color:var(--tarjeta);font:inherit;font-weight:600}" +
            ".baja button{background:transparent;color:var(--suave);border:1px solid var(--borde);font-weight:400;font-size:14px}" +
            "@media (min-width:480px){.notas{grid-template-columns:repeat(4,1fr)}}</style>";

        /// <summary>La pregunta con los cuatro botones (la que abre la push o el enlace sin nota). Si ya contestó, lo dice y deja comentar.</summary>
        public static string Pregunta(EnvioEncuestaGuardado envio, RespuestaEncuestaGuardada respuesta, string enlace, string urlBase = null)
        {
            var c = new StringBuilder(ESTILOS);
            c.Append("<p class=\"etiqueta\">Su opinión</p>");
            c.Append("<div class=\"estado\"><h1>").Append(H(envio?.Pregunta)).Append("</h1>");
            c.Append(respuesta == null
                ? "<p>Pulse la respuesta que mejor lo describa.</p>"
                : "<p>Ya nos contestó " + NotaElegida(respuesta.Nota) + ". Si quiere, puede cambiarla.</p>");
            c.Append("</div>");
            c.Append(Botones(enlace, respuesta?.Nota, urlBase));
            if (respuesta != null)
            {
                c.Append(Comentario(enlace, respuesta, urlBase));
            }
            c.Append(Baja(enlace, urlBase));
            return PaginaHtmlSeguimientoReparto.Documento("Su opinión", c.ToString());
        }

        /// <summary>Tras pulsar un botón: «Gracias», la nota (que se puede cambiar) y el cuadro opcional de comentario.</summary>
        public static string Gracias(EnvioEncuestaGuardado envio, RespuestaEncuestaGuardada respuesta, string enlace, string urlBase = null)
        {
            var c = new StringBuilder(ESTILOS);
            c.Append("<div class=\"estado estado-entregado\"><h1>Gracias por su respuesta</h1>");
            c.Append("<p>").Append(H(envio?.Pregunta)).Append(" Nos ha contestado: <strong>").Append(NotaElegida(respuesta.Nota))
                .Append("</strong>.</p></div>");
            c.Append("<p class=\"nota\">¿Se ha equivocado? Puede cambiarla:</p>");
            c.Append(Botones(enlace, respuesta.Nota, urlBase));
            c.Append(Comentario(enlace, respuesta, urlBase));
            c.Append(Baja(enlace, urlBase));
            return PaginaHtmlSeguimientoReparto.Documento("Gracias", c.ToString());
        }

        public static string ComentarioGuardado()
            => Mensaje("Gracias", "Gracias por su comentario", "Lo hemos recibido y lo leeremos con atención.", true);

        public static string ComentarioSinNota(EnvioEncuestaGuardado envio, string enlace, string urlBase = null)
            => Pregunta(envio, null, enlace, urlBase);

        public static string BajaHecha()
            => Mensaje("Hecho", "No le enviaremos más encuestas", "Hemos apuntado que prefiere no recibirlas. Los avisos de sus pedidos y facturas le seguirán llegando.", true);

        public static string NoValido()
            => Mensaje("Enlace no válido", "No encontramos esta encuesta",
                "Puede que el enlace no se haya copiado entero. No se preocupe: no tiene que hacer nada más.", false);

        public static string Caducado()
            => Mensaje("Encuesta cerrada", "Esta encuesta ya está cerrada",
                $"Las encuestas se pueden contestar durante {EnlaceEncuesta.DIAS_VALIDEZ} días. Gracias de todos modos por su interés.", false);

        public static string Demasiadas()
            => Mensaje("Espere un momento", "Demasiados intentos seguidos", "Espere unos minutos y vuelva a abrir el enlace.", false);

        public static string NoDisponible()
            => Mensaje("No disponible", "Ahora mismo no podemos recoger su respuesta", "Inténtelo de nuevo dentro de un rato. Gracias por su paciencia.", false);

        private static string Botones(string enlace, NotaEncuesta? elegida, string urlBase)
        {
            var c = new StringBuilder("<div class=\"notas\">");
            foreach (NotaEncuesta nota in ReglaNotaEncuesta.Todas)
            {
                c.Append("<a class=\"nota-boton nota-").Append((int)nota).Append(elegida == nota ? " elegida\" aria-current=\"true" : string.Empty).Append("\" href=\"")
                    .Append(H(EnlaceEncuesta.Url(enlace, nota, urlBase))).Append("\">").Append(elegida == nota ? "✓ " : string.Empty)
                    .Append(H(ReglaNotaEncuesta.Texto(nota))).Append("</a>");
            }
            return c.Append("</div>").ToString();
        }

        /// <summary>«.nota-1{…}» … «.nota-4{…}»: el fondo intenso de cada nota (de ColoresNotaKpi, no se escribe aquí ningún color).</summary>
        private static string EstilosNotas()
        {
            var c = new StringBuilder();
            foreach (NotaEncuesta nota in ReglaNotaEncuesta.Todas)
            {
                string intenso = ColoresNotaKpi.De(nota).Intenso;
                c.Append(".nota-").Append((int)nota).Append("{background:").Append(intenso).Append(";border-color:").Append(intenso).Append('}');
            }
            return c.ToString();
        }

        /// <summary>La nota contestada en el texto: su nombre en el color suave de la nota (con su propio fondo: vale en claro y en oscuro).</summary>
        internal static string NotaElegida(NotaEncuesta nota)
        {
            ColorNotaKpi color = ColoresNotaKpi.De(nota);
            return $"<span class=\"nota-elegida\" style=\"background:{color.Fondo};color:{color.Texto}\">{H(ReglaNotaEncuesta.Texto(nota))}</span>";
        }

        private static string Comentario(string enlace, RespuestaEncuestaGuardada respuesta, string urlBase)
            => "<form method=\"post\" action=\"" + H(EnlaceEncuesta.Url(enlace, null, urlBase) + "/comentario") + "\">" +
               "<h2><label for=\"comentario\">¿Quiere contarnos algo más? (opcional)</label></h2>" +
               "<textarea id=\"comentario\" name=\"comentario\" maxlength=\"" + ReglaRespuestaEncuesta.LONGITUD_COMENTARIO.ToString(CultureInfo.InvariantCulture) + "\">" +
               H(respuesta?.Comentario) + "</textarea>" +
               "<button type=\"submit\">Enviar comentario</button></form>";

        private static string Baja(string enlace, string urlBase)
            => "<form class=\"baja\" method=\"post\" action=\"" + H(EnlaceEncuesta.Url(enlace, null, urlBase) + "/baja") + "\">" +
               "<button type=\"submit\">No quiero recibir más encuestas</button></form>";

        private static string Mensaje(string titulo, string encabezado, string texto, bool bien)
            => PaginaHtmlSeguimientoReparto.Documento(titulo,
                "<div class=\"estado" + (bien ? " estado-entregado" : string.Empty) + "\"><h1>" + H(encabezado) + "</h1><p>" + H(texto) + "</p></div>");

        private static string H(string texto) => PaginaHtmlSeguimientoReparto.H(texto);
    }
}
