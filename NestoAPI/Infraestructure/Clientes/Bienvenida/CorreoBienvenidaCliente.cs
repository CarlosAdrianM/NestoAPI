using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes.Bienvenida
{
    /// <summary>NestoAPI#911: lo que pinta el correo de bienvenida de UN cliente.</summary>
    public class DatosCorreoBienvenida
    {
        /// <summary>El correo con el que entrará en la app (el de la persona de contacto de su ficha).</summary>
        public string Email { get; set; }
        /// <summary>
        /// App de clientes (09/12/26): el pase de acceso del enlace (el mismo de los demás correos, <see cref="AccesoApp.BloqueAppCorreo"/>).
        /// Con él, «Cómo entrar» dice que el enlace le deja dentro sin contraseña; sin él, que entra con su correo.
        /// </summary>
        public string Pase { get; set; }
    }

    /// <summary>NestoAPI#911: la ficha del cliente para el correo (lo que lee el repositorio).</summary>
    public class FichaCorreoBienvenida
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Nif { get; set; }
        public short? Estado { get; set; }
        /// <summary>Las personas de contacto con correo, por número.</summary>
        public List<PersonaCorreoBienvenida> Personas { get; set; } = new List<PersonaCorreoBienvenida>();
    }

    public class PersonaCorreoBienvenida
    {
        public string Numero { get; set; }
        public string Nombre { get; set; }
        public string Email { get; set; }
        public bool EnviarBoletin { get; set; }
    }

    /// <summary>NestoAPI#911: respuesta del ensayo (POST …/CorreoBienvenida/Ensayo). Lo de las comprobaciones es informativo: no frena nada.</summary>
    public class CorreoBienvenidaEnsayoDTO
    {
        public bool Enviado { get; set; }
        /// <summary>La dirección de prueba a la que ha ido (nunca la del cliente).</summary>
        public string Para { get; set; }
        public string Asunto { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        /// <summary>El correo del cliente que se pinta en el texto («entre con …»).</summary>
        public string EmailCliente { get; set; }
        /// <summary>
        /// ¿Ese correo y el NIF de la ficha le dejan entrar hoy en la app? Con la MISMA búsqueda que el inicio de sesión
        /// (<c>BuscarClientePorEmailNif</c>). null si no se ha podido comprobar.
        /// </summary>
        public bool? PuedeEntrar { get; set; }
        public string MotivoNoPuedeEntrar { get; set; }
        /// <summary>Tiene una baja de TODOS los correos automáticos (CorreosPostCompraBajas con Tipo NULL, #532).</summary>
        public bool DeBajaDeTodo { get; set; }
        /// <summary>La persona de contacto tiene marcado «Enviar boletín» (el consentimiento de hoy, «todo o nada»: #845).</summary>
        public bool AceptaBoletin { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// NestoAPI#911: LA PLANTILLA (pura) del correo de bienvenida que explica la app de clientes. HTML de tablas con estilos en línea (Outlook),
    /// modo claro y oscuro (color-scheme y <c>prefers-color-scheme</c>, con <c>data-ogsc</c> para Outlook.com), de usted y sin precios.
    /// El texto es la opción prudente mientras Marketing no dé el suyo (decisión abierta en la issue).
    /// </summary>
    public static class PlantillaCorreoBienvenida
    {
        public const string ASUNTO = "Le damos la bienvenida a Nueva Visión: su app para profesionales";
        public const string UTM_SOURCE = "correo_bienvenida";
        internal const string COLOR_MARCA = "#BD052B";

        public static string Generar(DatosCorreoBienvenida datos)
        {
            string email = WebUtility.HtmlEncode(datos?.Email?.Trim() ?? string.Empty);
            bool conPase = !string.IsNullOrWhiteSpace(datos?.Pase);
            string urlApp = WebUtility.HtmlEncode(EnlacesTienda.GooglePlay(UTM_SOURCE, conPase ? datos.Pase : null));
            string conCorreo = string.IsNullOrEmpty(email)
                ? "su correo electrónico (el que nos dio al darse de alta)"
                : $"su correo electrónico, <strong>{email}</strong>,";

            var s = new StringBuilder();
            s.Append("<!DOCTYPE html><html lang=\"es\" xmlns=\"http://www.w3.org/1999/xhtml\"><head>");
            s.Append("<meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
            s.Append("<meta name=\"color-scheme\" content=\"light dark\"><meta name=\"supported-color-schemes\" content=\"light dark\">");
            s.Append("<title>").Append(WebUtility.HtmlEncode(ASUNTO)).Append("</title>");
            s.Append("<style>");
            s.Append(":root{color-scheme:light dark;supported-color-schemes:light dark;}");
            s.Append("@media (prefers-color-scheme: dark){");
            s.Append(".nv-fondo{background-color:#16141a !important;}");
            s.Append(".nv-tarjeta{background-color:#221f28 !important;}");
            s.Append(".nv-texto{color:#ece8f0 !important;}");
            s.Append(".nv-suave{color:#aba3b4 !important;}");
            s.Append(".nv-caja{background-color:#2c2833 !important;}");
            s.Append(".nv-enlace{color:#ff8fa3 !important;}");
            s.Append("}");
            s.Append("[data-ogsc] .nv-fondo{background-color:#16141a !important;}");
            s.Append("[data-ogsc] .nv-tarjeta{background-color:#221f28 !important;}");
            s.Append("[data-ogsc] .nv-texto{color:#ece8f0 !important;}");
            s.Append("[data-ogsc] .nv-suave{color:#aba3b4 !important;}");
            s.Append("[data-ogsc] .nv-caja{background-color:#2c2833 !important;}");
            s.Append("[data-ogsc] .nv-enlace{color:#ff8fa3 !important;}");
            s.Append("</style></head>");
            s.Append("<body class=\"nv-fondo\" style=\"margin:0;padding:0;background-color:#f4f4f6;\">");
            // Preencabezado (lo que se ve en la lista de correos)
            s.Append("<div style=\"display:none;max-height:0;overflow:hidden;mso-hide:all;\">")
                .Append(conPase
                    ? "Con el enlace de este correo entra en la app directamente, sin contraseña.</div>"
                    : "Entre en la app con su correo: sin contraseñas, con un código que le llega al correo.</div>");
            s.Append("<table role=\"presentation\" class=\"nv-fondo\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" bgcolor=\"#f4f4f6\" style=\"background-color:#f4f4f6;\"><tr><td align=\"center\" style=\"padding:24px 12px;\">");
            s.Append("<table role=\"presentation\" class=\"nv-tarjeta\" width=\"600\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" bgcolor=\"#ffffff\" style=\"width:100%;max-width:600px;background-color:#ffffff;border-radius:8px;\">");

            // Cabecera
            s.Append($"<tr><td style=\"padding:28px 32px 8px 32px;border-top:4px solid {COLOR_MARCA};border-radius:8px 8px 0 0;\">");
            s.Append(P("Nueva Visión", "font-size:13px;letter-spacing:1px;text-transform:uppercase;font-weight:bold;", "nv-suave", "#777777"));
            s.Append("<h1 class=\"nv-texto\" style=\"margin:8px 0 0 0;font-family:Arial,Helvetica,sans-serif;font-size:24px;line-height:30px;color:#222222;\">Le damos la bienvenida a Nueva Visión</h1>");
            s.Append("</td></tr>");

            // Cuerpo
            s.Append("<tr><td style=\"padding:16px 32px 0 32px;\">");
            s.Append(P("Gracias por confiar en nosotros. Para que tenga siempre a mano lo que necesita de su distribuidor, le invitamos a " +
                "descargar la app de Nueva Visión: es gratuita y está pensada para profesionales como usted."));
            s.Append(P("<strong>Con la app podrá:</strong>", "margin-top:18px;"));
            s.Append("<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" width=\"100%\">");
            foreach (string ventaja in Ventajas)
            {
                s.Append($"<tr><td valign=\"top\" class=\"nv-texto\" style=\"padding:4px 10px 4px 0;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:22px;color:{COLOR_MARCA};\">&#10003;</td>");
                s.Append("<td class=\"nv-texto\" style=\"padding:4px 0;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:22px;color:#333333;\">")
                    .Append(ventaja).Append("</td></tr>");
            }
            s.Append("</table>");
            s.Append("</td></tr>");

            // Cómo entrar
            s.Append("<tr><td style=\"padding:22px 32px 0 32px;\">");
            s.Append("<table role=\"presentation\" class=\"nv-caja\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" bgcolor=\"#f6f1f3\" style=\"background-color:#f6f1f3;border-radius:6px;\"><tr><td style=\"padding:18px 20px;\">");
            s.Append(P("<strong>Cómo entrar (sin contraseña)</strong>", "margin:0 0 8px 0;"));
            if (conPase)
            {
                // App de clientes (09/12/26): el enlace lleva el pase de acceso
                s.Append(P("1. Descargue la app desde Google Play con el botón de abajo.", "margin:0 0 6px 0;"));
                s.Append(P("2. Ábrala: con este enlace entra directamente, sin contraseña. El enlace es personal, sirve una sola vez y caduca en 30 días.",
                    "margin:0 0 6px 0;"));
                s.Append(P($"3. Si ya tenía la app o el enlace ha caducado, pulse «Identificarse» y escriba {conCorreo}: le enviaremos un código de 6 cifras. " +
                    "Si ese correo está en más de una ficha, le pediremos también su NIF o CIF.", "margin:0;"));
            }
            else
            {
                s.Append(P("1. Descargue la app desde Google Play con el botón de abajo.", "margin:0 0 6px 0;"));
                s.Append(P($"2. Pulse «Identificarse» y escriba {conCorreo}. Si ese correo está en más de una ficha, le pediremos también su NIF o CIF " +
                    "(el que figura en sus facturas).", "margin:0 0 6px 0;"));
                s.Append(P("3. Le enviaremos a ese correo un código de 6 cifras. Escríbalo en la app y ya estará dentro.", "margin:0;"));
            }
            s.Append("</td></tr></table>");
            s.Append("</td></tr>");

            // Botón (tabla: se ve igual en Outlook)
            s.Append("<tr><td align=\"center\" style=\"padding:24px 32px 8px 32px;\">");
            s.Append($"<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\"><tr><td align=\"center\" bgcolor=\"{COLOR_MARCA}\" style=\"border-radius:6px;background-color:{COLOR_MARCA};\">");
            s.Append($"<a href=\"{urlApp}\" target=\"_blank\" style=\"display:inline-block;padding:14px 28px;font-family:Arial,Helvetica,sans-serif;font-size:16px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;\">Descargar la app en Google Play</a>");
            s.Append("</td></tr></table>");
            s.Append("</td></tr>");
            s.Append("<tr><td style=\"padding:4px 32px 0 32px;\">");
            s.Append(P($"¿No funciona el botón? Copie este enlace en el navegador: <a class=\"nv-enlace\" href=\"{urlApp}\" style=\"color:{COLOR_MARCA};word-break:break-all;\">{urlApp}</a>",
                "font-size:12px;line-height:18px;", "nv-suave", "#777777"));
            s.Append("</td></tr>");

            // Despedida
            s.Append("<tr><td style=\"padding:18px 32px 0 32px;\">");
            s.Append(P("Si tiene cualquier duda para entrar, responda a este correo o comente con su comercial: le ayudaremos encantados."));
            s.Append(P("Un saludo,<br>El equipo de Nueva Visión", "margin-top:14px;"));
            s.Append("</td></tr>");

            // Pie
            s.Append("<tr><td style=\"padding:24px 32px 28px 32px;\">");
            s.Append("<hr style=\"border:none;border-top:1px solid #e3e3e3;margin:0 0 14px 0;\">");
            s.Append(P(WebUtility.HtmlEncode(FRASE_PIE), "font-size:11px;line-height:16px;", "nv-suave", "#999999"));
            s.Append("</td></tr>");

            s.Append("</table></td></tr></table></body></html>");
            return s.ToString();
        }

        /// <summary>Las ventajas de la issue (vídeos y protocolos, pedidos y facturas, precio profesional, ofertas, avisos), sin importes.</summary>
        internal static readonly IReadOnlyList<string> Ventajas = new List<string>
        {
            "Ver los vídeos y protocolos paso a paso de los productos de nuestras marcas.",
            "Consultar sus pedidos y descargar sus facturas cuando lo necesite.",
            "Ver su precio profesional y las ofertas que tenga en cada momento.",
            "Recibir avisos de sus pedidos y de las novedades que le interesen."
        };

        internal const string FRASE_PIE = "Recibe este correo porque es cliente de Nueva Visión. Es un único correo de bienvenida: si prefiere no " +
            "recibir correos como este, responda a este mensaje y se lo quitaremos. Los avisos de sus pedidos y facturas le seguirán llegando.";

        private static string P(string html, string estiloExtra = "", string clase = "nv-texto", string color = "#333333")
            => $"<p class=\"{clase}\" style=\"margin:0 0 12px 0;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:22px;color:{color};{estiloExtra}\">{html}</p>";
    }

    /// <summary>NestoAPI#911: el ensayo solo va a direcciones de la casa (nunca a un cliente). LA REGLA (pura).</summary>
    public static class ReglaDestinoEnsayoBienvenida
    {
        public const string DOMINIO = "@nuevavision.es";
        public const string MENSAJE_SIN_DESTINO = "Indique la dirección de prueba (Para) a la que mandar el ensayo.";
        public const string MENSAJE_DESTINO_EXTERNO = "El ensayo del correo de bienvenida solo se manda a direcciones @nuevavision.es: nunca a un cliente.";

        /// <summary>Null si vale; si no, el motivo (de usted).</summary>
        public static string Motivo(string para) => Motivo(para, MENSAJE_DESTINO_EXTERNO);

        /// <summary>La misma regla para otros ensayos (las encuestas de #914 E2), con su texto cuando la dirección no es de la casa.</summary>
        public static string Motivo(string para, string mensajeExterno)
        {
            string limpio = para?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return MENSAJE_SIN_DESTINO;
            }
            MailAddress direccion;
            try
            {
                direccion = new MailAddress(limpio);
            }
            catch (FormatException)
            {
                return $"La dirección «{limpio}» no es un correo válido.";
            }
            return direccion.Address.EndsWith(DOMINIO, StringComparison.OrdinalIgnoreCase) && direccion.Address.IndexOf(',') < 0
                ? null
                : mensajeExterno;
        }
    }

    /// <summary>NestoAPI#911: lo que se lee para el correo (sustituible en los tests). Solo lectura.</summary>
    public interface IRepositorioCorreoBienvenida
    {
        /// <summary>La ficha (el contacto pedido o, sin él, la principal) con sus personas con correo; null si no existe.</summary>
        Task<FichaCorreoBienvenida> LeerFicha(string empresa, string cliente, string contacto);
        /// <summary>¿Tiene una baja de todos los correos automáticos (#532, Tipo NULL)?</summary>
        Task<bool> EstaDeBajaDeTodo(string empresa, string cliente, string email);
        /// <summary>El cliente con el que entraría en la app con ese correo y NIF (la búsqueda del inicio de sesión); null si ninguno.</summary>
        Task<string> ClienteConElQueEntra(string email, string nif);
    }

    public class RepositorioCorreoBienvenidaSql : IRepositorioCorreoBienvenida
    {
        internal const string SQL_FICHA = @"
SELECT TOP 1 RTRIM([Nº Cliente]) AS Cliente, RTRIM(Contacto) AS Contacto, RTRIM(Nombre) AS Nombre, RTRIM([CIF/NIF]) AS Nif, Estado
FROM Clientes WITH (NOLOCK)
WHERE Empresa = @empresa AND [Nº Cliente] = @cliente AND (@contacto IS NULL OR Contacto = @contacto)
ORDER BY ClientePrincipal DESC, Contacto";

        internal const string SQL_PERSONAS = @"
SELECT RTRIM(Número) AS Numero, RTRIM(Nombre) AS Nombre, LTRIM(RTRIM(CorreoElectrónico)) AS Email, EnviarBoletin
FROM PersonasContactoCliente WITH (NOLOCK)
WHERE Empresa = @empresa AND NºCliente = @cliente AND Contacto = @contacto
  AND CorreoElectrónico IS NOT NULL AND LTRIM(RTRIM(CorreoElectrónico)) <> ''
ORDER BY Número";

        private class FilaFicha
        {
            public string Cliente { get; set; }
            public string Contacto { get; set; }
            public string Nombre { get; set; }
            public string Nif { get; set; }
            public short? Estado { get; set; }
        }

        public async Task<FichaCorreoBienvenida> LeerFicha(string empresa, string cliente, string contacto)
        {
            using (var db = new NVEntities())
            {
                FilaFicha fila = (await db.Database.SqlQuery<FilaFicha>(SQL_FICHA, Char("@empresa", empresa, 3), Char("@cliente", cliente, 10),
                    Char("@contacto", string.IsNullOrWhiteSpace(contacto) ? null : contacto, 3)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (fila == null)
                {
                    return null;
                }
                List<PersonaCorreoBienvenida> personas = await db.Database.SqlQuery<PersonaCorreoBienvenida>(SQL_PERSONAS,
                    Char("@empresa", empresa, 3), Char("@cliente", fila.Cliente, 10), Char("@contacto", fila.Contacto, 3))
                    .ToListAsync().ConfigureAwait(false);
                return new FichaCorreoBienvenida
                {
                    Cliente = fila.Cliente,
                    Contacto = fila.Contacto,
                    Nombre = fila.Nombre,
                    Nif = fila.Nif,
                    Estado = fila.Estado,
                    Personas = personas
                };
            }
        }

        public async Task<bool> EstaDeBajaDeTodo(string empresa, string cliente, string email)
        {
            using (var db = new NVEntities())
            {
                BajasCorreosPostCompra bajas = await new RepositorioPreferenciasCorreoSql(db).LeerBajas(empresa, cliente, email).ConfigureAwait(false);
                return bajas != null && bajas.Incluye(cliente, email);
            }
        }

        public async Task<string> ClienteConElQueEntra(string email, string nif)
        {
            ClienteDTO cliente = await new ServicioGestorClientes().BuscarClientePorEmailNif(email, nif).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(cliente?.cliente) ? null : cliente.cliente.Trim();
        }

        private static SqlParameter Char(string nombre, string valor, int largo)
            => new SqlParameter(nombre, SqlDbType.Char, largo) { Value = (object)valor?.Trim() ?? DBNull.Value };
    }

    /// <summary>
    /// NestoAPI#911, SOLO ENSAYO: monta el correo de bienvenida de un cliente y, en el ensayo, lo manda a UNA dirección de prueba de la casa.
    /// Nunca al cliente; no hay job ni disparador (el envío de verdad, cuando Carlos decida cuándo y a quién, irá por Hangfire detrás de un
    /// interruptor apagado: docs/claude/clientes.md).
    /// </summary>
    public class ServicioCorreoBienvenida
    {
        private readonly IRepositorioCorreoBienvenida repositorio;
        private readonly IServicioCorreoElectronico correo;

        public ServicioCorreoBienvenida(IRepositorioCorreoBienvenida repositorio, IServicioCorreoElectronico correo)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.correo = correo;
        }

        /// <summary>
        /// App de clientes (09/12/26): el pase que llevan la vista previa y el ensayo (los ve gente de la casa: nunca uno de verdad). Tiene la
        /// forma de un pase para que el enlace se vea como el real, pero no tiene firma: POST api/auth/pase contesta PASE_NO_VALIDO.
        /// </summary>
        internal const string PASE_DE_MUESTRA = "MUESTRA_SIN_VALOR_NO_DEJA_ENTRAR";
        internal const string AVISO_PASE_DE_MUESTRA = "El enlace de la app lleva un pase de muestra que no deja entrar; el correo de verdad llevará uno personal.";

        /// <summary>El correo que se pinta para el cliente: la primera persona de contacto con correo.</summary>
        internal static PersonaCorreoBienvenida PersonaDestino(FichaCorreoBienvenida ficha)
            => ficha?.Personas?.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p?.Email));

        /// <summary>El HTML del correo del cliente; null si el cliente no existe.</summary>
        public async Task<string> Html(string empresa, string cliente, string contacto)
        {
            FichaCorreoBienvenida ficha = await repositorio.LeerFicha(Empresa(empresa), cliente, contacto).ConfigureAwait(false);
            return ficha == null ? null : PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = PersonaDestino(ficha)?.Email, Pase = PASE_DE_MUESTRA });
        }

        /// <summary>
        /// Monta el correo del cliente y lo manda SOLO a <paramref name="para"/> (que el controlador ya ha validado con
        /// <see cref="ReglaDestinoEnsayoBienvenida"/>). Null si el cliente no existe.
        /// </summary>
        public async Task<CorreoBienvenidaEnsayoDTO> Ensayo(string empresa, string cliente, string contacto, string para, string usuario)
        {
            string emp = Empresa(empresa);
            FichaCorreoBienvenida ficha = await repositorio.LeerFicha(emp, cliente, contacto).ConfigureAwait(false);
            if (ficha == null)
            {
                return null;
            }
            PersonaCorreoBienvenida persona = PersonaDestino(ficha);
            var respuesta = new CorreoBienvenidaEnsayoDTO
            {
                Para = para.Trim(),
                Asunto = "[ENSAYO] " + PlantillaCorreoBienvenida.ASUNTO,
                Cliente = ficha.Cliente,
                Contacto = ficha.Contacto,
                NombreCliente = ficha.Nombre,
                EmailCliente = persona?.Email,
                AceptaBoletin = persona?.EnviarBoletin ?? false
            };
            await Comprobar(emp, ficha, persona, respuesta).ConfigureAwait(false);

            // App de clientes (09/12/26): el ensayo va a la casa, así que lleva un pase de MUESTRA (no deja entrar); el envío de verdad llevará
            // uno personal, creado con BloqueAppCorreo.Servicio.CrearPase para la persona de contacto.
            string html = PlantillaCorreoBienvenida.Generar(new DatosCorreoBienvenida { Email = persona?.Email, Pase = PASE_DE_MUESTRA });
            respuesta.Avisos.Add(AVISO_PASE_DE_MUESTRA);
            using (var mail = new MailMessage())
            {
                mail.From = new MailAddress(Constantes.Correos.TIENDA_ONLINE, "El equipo de Nueva Visión");
                mail.To.Add(respuesta.Para);
                mail.Subject = respuesta.Asunto;
                mail.Body = html;
                mail.IsBodyHtml = true;
                mail.BodyEncoding = Encoding.UTF8;
                mail.SubjectEncoding = Encoding.UTF8;
                respuesta.Enviado = correo != null && correo.EnviarCorreoSMTP(mail);
            }
            if (!respuesta.Enviado)
            {
                respuesta.Avisos.Add("El servidor de correo no ha aceptado el ensayo (el motivo está en ELMAH).");
            }
            return respuesta;
        }

        /// <summary>Las comprobaciones informativas (no frenan nada: es un ensayo).</summary>
        internal async Task Comprobar(string empresa, FichaCorreoBienvenida ficha, PersonaCorreoBienvenida persona, CorreoBienvenidaEnsayoDTO respuesta)
        {
            if (ficha.Estado == null || ficha.Estado < 0)
            {
                respuesta.Avisos.Add($"La ficha del cliente {ficha.Cliente} no está de alta (estado {ficha.Estado?.ToString() ?? "vacío"}): no podría entrar en la app.");
            }
            if (persona == null)
            {
                respuesta.PuedeEntrar = false;
                respuesta.MotivoNoPuedeEntrar = "Ninguna persona de contacto de la ficha tiene correo: no tendría con qué entrar en la app.";
            }
            else if (string.IsNullOrWhiteSpace(ficha.Nif))
            {
                respuesta.PuedeEntrar = false;
                respuesta.MotivoNoPuedeEntrar = "La ficha no tiene NIF: no podría entrar en la app.";
            }
            else
            {
                try
                {
                    string entra = await repositorio.ClienteConElQueEntra(persona.Email, ficha.Nif).ConfigureAwait(false);
                    respuesta.PuedeEntrar = string.Equals(entra, ficha.Cliente?.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (respuesta.PuedeEntrar == false)
                    {
                        respuesta.MotivoNoPuedeEntrar = entra == null
                            ? $"Con {persona.Email} y el NIF de la ficha la app no encuentra ningún cliente."
                            : $"Con {persona.Email} y el NIF de la ficha la app entraría en el cliente {entra}, no en el {ficha.Cliente}.";
                    }
                }
                catch (Exception ex)
                {
                    respuesta.Avisos.Add($"No se ha podido comprobar si puede entrar en la app: {ex.Message}");
                }
            }
            try
            {
                respuesta.DeBajaDeTodo = await repositorio.EstaDeBajaDeTodo(empresa, ficha.Cliente, persona?.Email).ConfigureAwait(false);
                if (respuesta.DeBajaDeTodo)
                {
                    respuesta.Avisos.Add("El cliente tiene una baja de todos los correos automáticos: de verdad no se le mandaría.");
                }
            }
            catch (Exception ex)
            {
                respuesta.Avisos.Add($"No se han podido leer las bajas de correo: {ex.Message}");
            }
        }

        private static string Empresa(string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
    }
}
