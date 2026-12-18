using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace NestoAPI.Infraestructure.Clientes.AccesoApp
{
    /// <summary>Los correos que llevan el bloque de la app (cada uno con su utm_source y su ventaja).</summary>
    public enum CorreoConBloqueApp
    {
        EntregaAgencia,
        VideosPostCompra,
        Factura,
        FacturasTrimestre,
        Domiciliacion,
        EnlacePago,
        PagoDenegado,
        /// <summary>El correo del pedido es INTERNO (vendedor y copias de la casa): nunca lleva pase.</summary>
        Pedido,
        /// <summary>Aviso al cliente de que su envío va con retraso (18/12/26; hoy solo en sombra).</summary>
        RetrasoEnvio
    }

    /// <summary>
    /// App de clientes (09/12/26): EL bloque de la app de los correos, uno para todos (antes cada correo tenía el suyo). LA PLANTILLA (pura).
    /// Va justo después del contenido principal y ANTES de la firma; dice una ventaja concreta de ESE correo y una línea de cómo se entra
    /// («con este enlace entra directamente, sin contraseña» si lleva pase, «con su correo» si no). Solo Android. Sin precios.
    /// Estilos en línea, sin fondos (salvo el distintivo) y con colores que se leen en claro y en oscuro.
    /// </summary>
    public static class PlantillaBloqueApp
    {
        internal const string URL_DISTINTIVO = "https://upload.wikimedia.org/wikipedia/commons/7/78/Google_Play_Store_badge_EN.svg";
        internal const string COLOR_MARCA = "#BD052B";
        public const string TITULO = "La app de Nueva Visión";
        public const string COMO_ENTRAR_CON_PASE = "Con este enlace entra directamente, sin contraseña: descargue la app y al abrirla ya estará dentro. " +
            "El enlace es personal, sirve una sola vez y caduca en 30 días.";
        public const string COMO_ENTRAR_SIN_PASE = "Para entrar solo necesita su correo electrónico: le enviaremos un código de 6 cifras.";
        public const string SOLO_ANDROID = "Disponible para móviles Android.";

        /// <summary>El utm_source de cada correo: los de siempre (#706), para que Google Play Console siga atribuyendo igual.</summary>
        public static string UtmSource(CorreoConBloqueApp correo)
        {
            switch (correo)
            {
                case CorreoConBloqueApp.EntregaAgencia: return "correo_envio";
                case CorreoConBloqueApp.VideosPostCompra: return GeneradorContenidoCorreoPostCompra.UTM_SOURCE;
                case CorreoConBloqueApp.Factura: return "correo_factura";
                case CorreoConBloqueApp.FacturasTrimestre: return "correo_factura";
                case CorreoConBloqueApp.Domiciliacion: return "correo_domiciliacion";
                case CorreoConBloqueApp.EnlacePago: return "correo_precobro";
                case CorreoConBloqueApp.PagoDenegado: return "correo_pago_denegado";
                case CorreoConBloqueApp.Pedido: return "correo_pedido";
                case CorreoConBloqueApp.RetrasoEnvio: return "correo_retraso";
                default: return "correo";
            }
        }

        /// <summary>La ventaja concreta de la app para quien lee ESE correo (de usted, sin tono de venta).</summary>
        public static string Ventaja(CorreoConBloqueApp correo)
        {
            switch (correo)
            {
                case CorreoConBloqueApp.EntregaAgencia:
                case CorreoConBloqueApp.RetrasoEnvio:
                    return "Desde la app puede consultar este pedido y lo que le queda pendiente de recibir, sin esperar a ningún correo.";
                case CorreoConBloqueApp.VideosPostCompra:
                    return "En la app tiene siempre a mano los vídeos y protocolos paso a paso de los productos que usa.";
                case CorreoConBloqueApp.Factura:
                    return "Desde la app puede descargar esta factura y todas las anteriores cuando las necesite, sin buscarlas en el correo.";
                case CorreoConBloqueApp.FacturasTrimestre:
                    return "Desde la app puede descargar sus facturas de cualquier trimestre cuando se las pida su gestoría.";
                case CorreoConBloqueApp.Domiciliacion:
                    return "Desde la app puede consultar sus facturas y descargarlas cuando lo necesite, también las de estos recibos.";
                case CorreoConBloqueApp.EnlacePago:
                    return "Desde la app puede consultar sus pedidos y descargar sus facturas cuando lo necesite.";
                case CorreoConBloqueApp.PagoDenegado:
                    return "Desde la app puede consultar sus pedidos y descargar sus facturas cuando lo necesite.";
                case CorreoConBloqueApp.Pedido:
                    return "Desde la app el cliente puede seguir sus pedidos y descargar sus facturas cuando lo necesite.";
                default:
                    return "Desde la app puede consultar sus pedidos y descargar sus facturas cuando lo necesite.";
            }
        }

        /// <param name="enlace">El de Google Play (con su referrer y, si lo hay, el pase).</param>
        /// <param name="conPase">Si el enlace lleva pase (cambia la línea de cómo se entra).</param>
        /// <param name="contenidoExtra">HTML ya escapado que va tras la ventaja (el último protocolo del correo de envío).</param>
        public static string Html(CorreoConBloqueApp correo, string enlace, bool conPase, string contenidoExtra = null)
        {
            const string FUENTE = "font-family:Arial,Helvetica,sans-serif;";
            var s = new StringBuilder();
            s.AppendLine("<br/>");
            s.AppendLine("<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" width=\"100%\" style=\"max-width:600px;border-collapse:separate;margin:8px 0 16px 0;\">");
            s.AppendLine($"<tr><td style=\"padding:16px 20px;border:1px solid #d9d4d7;border-left:4px solid {COLOR_MARCA};border-radius:6px;text-align:left;{FUENTE}\">");
            s.AppendLine($"<p style=\"margin:0 0 8px 0;font-size:16px;line-height:22px;{FUENTE}\"><strong>{WebUtility.HtmlEncode(TITULO)}</strong></p>");
            s.AppendLine($"<p style=\"margin:0 0 10px 0;font-size:14px;line-height:21px;{FUENTE}\">{WebUtility.HtmlEncode(Ventaja(correo))}</p>");
            if (!string.IsNullOrEmpty(contenidoExtra))
            {
                s.AppendLine(contenidoExtra);
            }
            s.AppendLine($"<p style=\"margin:0 0 12px 0;font-size:14px;line-height:21px;{FUENTE}\">{WebUtility.HtmlEncode(conPase ? COMO_ENTRAR_CON_PASE : COMO_ENTRAR_SIN_PASE)}</p>");
            s.AppendLine("<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border-collapse:collapse;\"><tr>");
            s.AppendLine($"<td style=\"vertical-align:middle;border:0;padding:0;text-align:left;\"><a href=\"{enlace}\" target=\"_blank\" style=\"text-decoration:none;\">");
            s.AppendLine($"<img src=\"{URL_DISTINTIVO}\" alt=\"Descargar en Google Play\" width=\"135\" style=\"width:135px;height:auto;display:inline-block;border:0;\" /></a></td>");
            s.AppendLine($"<td style=\"vertical-align:middle;border:0;padding:0 0 0 12px;text-align:left;font-size:12px;line-height:18px;color:#777777;{FUENTE}\">{WebUtility.HtmlEncode(SOLO_ANDROID)}</td>");
            s.AppendLine("</tr></table>");
            // Outlook bloquea las imágenes: el enlace en texto
            s.AppendLine($"<p style=\"margin:12px 0 0 0;font-size:11px;line-height:16px;color:#777777;word-break:break-all;{FUENTE}\">¿No ve la imagen? Descargue la app aquí: " +
                $"<a href=\"{enlace}\" style=\"color:{COLOR_MARCA};\">{enlace}</a></p>");
            s.AppendLine("</td></tr></table>");
            return s.ToString();
        }

        /// <summary>
        /// Las direcciones de un «Para» (separadas por coma o punto y coma). El pase solo se emite si hay UNA: un correo a varias personas
        /// dejaría entrar a cualquiera de ellas con el correo de otra.
        /// </summary>
        public static List<string> Direcciones(string para)
            => string.IsNullOrWhiteSpace(para)
                ? new List<string>()
                : para.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim()).Where(d => d.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>App de clientes (09/12/26): qué bloque de la app lleva un correo. LA REGLA (pura).</summary>
    public static class ReglaBloqueApp
    {
        /// <summary>
        /// ¿Lleva bloque? No si el cliente ya tiene la app (dispositivo activo de NestoTiendas). Sin datos (cliente desconocido o la lectura
        /// falló), sí: es lo que se hacía antes con todos.
        /// </summary>
        public static bool LlevaBloque(DatosBloqueApp datos) => datos == null || !datos.TieneApp;

        /// <summary>
        /// ¿Se le puede poner pase? Solo si: no es el correo del pedido (interno), los pases están encendidos, va a UNA sola dirección y esa
        /// dirección es de una persona de contacto de una ficha viva del cliente (la que se guarda con el pase).
        /// </summary>
        public static bool PuedeLlevarPase(CorreoConBloqueApp correo, bool pasesEncendidos, int destinatarios, DatosBloqueApp datos)
            => correo != CorreoConBloqueApp.Pedido
               && pasesEncendidos
               && destinatarios == 1
               && datos != null && !datos.TieneApp
               && !string.IsNullOrWhiteSpace(datos.Contacto)
               && !string.IsNullOrWhiteSpace(datos.Correo)
               && !string.IsNullOrWhiteSpace(datos.Nif);
    }

    /// <summary>
    /// App de clientes (09/12/26): monta el bloque de la app de un correo. Una consulta (¿tiene la app? y la ficha del correo de destino) y,
    /// si toca, guarda un pase. NUNCA lanza: si algo falla, el bloque sale sin pase (como antes de esto) y el correo no se para.
    /// </summary>
    public class ServicioBloqueApp
    {
        private readonly IRepositorioAccesoApp repositorio;
        private readonly Func<bool> pasesEncendidos;
        private readonly Func<byte[]> secreto;
        private readonly Func<DateTime> ahora;

        public ServicioBloqueApp(IRepositorioAccesoApp repositorio, Func<bool> pasesEncendidos = null, Func<byte[]> secreto = null,
            Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.pasesEncendidos = pasesEncendidos ?? InterruptorPasesAccesoApp.Encendido;
            this.secreto = secreto ?? PaseAccesoApp.Secreto;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>El bloque de ese correo para ese cliente y ese «Para»; cadena vacía si el cliente ya tiene la app.</summary>
        /// <param name="permitirPase">False en los correos que manda una persona a mano a quien ella elige (p. ej. la gestoría): sin pase.</param>
        public string Html(CorreoConBloqueApp correo, string empresa, string cliente, string para, string contenidoExtra = null, bool permitirPase = true)
        {
            List<string> direcciones = PlantillaBloqueApp.Direcciones(para);
            DatosBloqueApp datos = null;
            if (!string.IsNullOrWhiteSpace(cliente))
            {
                try
                {
                    datos = repositorio.LeerDatosBloque(Empresa(empresa), cliente.Trim(), direcciones);
                }
                catch (Exception)
                {
                    datos = null; // sin BD: el bloque de siempre, sin pase
                }
            }
            if (!ReglaBloqueApp.LlevaBloque(datos))
            {
                return string.Empty;
            }
            string pase = null;
            if (permitirPase && ReglaBloqueApp.PuedeLlevarPase(correo, Encendidos(), direcciones.Count, datos))
            {
                pase = CrearPase(Empresa(empresa), cliente.Trim(), datos.Contacto, datos.Correo, datos.Nif, PlantillaBloqueApp.UtmSource(correo));
            }
            string enlace = EnlacesTienda.GooglePlay(PlantillaBloqueApp.UtmSource(correo), pase);
            return PlantillaBloqueApp.Html(correo, enlace, pase != null, contenidoExtra);
        }

        /// <summary>
        /// Un pase guardado para ese cliente y ese correo (30 días, un solo uso). Null si no se puede (sin tabla, sin secreto o falla el
        /// guardado): quien llama pone el enlace sin pase.
        /// </summary>
        public string CrearPase(string empresa, string cliente, string contacto, string correo, string nif, string origen)
        {
            try
            {
                if (!repositorio.TablaPasesExiste())
                {
                    return null;
                }
                string pase = PaseAccesoApp.Crear(secreto(), out string huella);
                if (pase == null)
                {
                    return null;
                }
                DateTime creado = ahora();
                repositorio.GuardarPase(new PaseGuardado
                {
                    Huella = huella,
                    Empresa = empresa,
                    Cliente = cliente,
                    Contacto = contacto,
                    Correo = correo?.Trim(),
                    Nif = nif?.Trim(),
                    Origen = origen,
                    Creado = creado,
                    Caduca = creado.AddDays(PaseAccesoApp.DIAS_VALIDEZ)
                });
                return pase;
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception("[Pase de la app] No se ha podido guardar el pase; el correo sale sin él: " + ex.Message, ex));
                }
                catch
                {
                    // ni ELMAH: el correo sigue
                }
                return null;
            }
        }

        private bool Encendidos()
        {
            try
            {
                return pasesEncendidos();
            }
            catch
            {
                return false;
            }
        }

        private static string Empresa(string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
    }

    /// <summary>
    /// El punto de entrada de los correos (GestorEnviosAgencia, CorreosPostCompraJobsService, GestorFacturas, GestorDomiciliaciones,
    /// ServicioPagos, GestorPresupuestos): <c>BloqueAppCorreo.Html(…)</c>. Sustituible en los tests.
    /// </summary>
    public static class BloqueAppCorreo
    {
        private static readonly Lazy<ServicioBloqueApp> porDefecto = new Lazy<ServicioBloqueApp>(() => new ServicioBloqueApp(new RepositorioAccesoApp()));

        /// <summary>Para los tests (null = el de la BD).</summary>
        internal static ServicioBloqueApp Sustituto { get; set; }

        public static ServicioBloqueApp Servicio => Sustituto ?? porDefecto.Value;

        public static string Html(CorreoConBloqueApp correo, string empresa, string cliente, string para, string contenidoExtra = null,
            bool permitirPase = true)
        {
            try
            {
                return Servicio.Html(correo, empresa, cliente, para, contenidoExtra, permitirPase);
            }
            catch (Exception)
            {
                return PlantillaBloqueApp.Html(correo, EnlacesTienda.GooglePlay(PlantillaBloqueApp.UtmSource(correo)), false, contenidoExtra);
            }
        }

        /// <summary>El bloque sin mirar al cliente ni poner pase (cuando no se sabe de quién es el correo).</summary>
        public static string SinCliente(CorreoConBloqueApp correo, string contenidoExtra = null)
            => PlantillaBloqueApp.Html(correo, EnlacesTienda.GooglePlay(PlantillaBloqueApp.UtmSource(correo)), false, contenidoExtra);
    }
}
