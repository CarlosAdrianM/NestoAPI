using Hangfire;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Una dirección del correo del pedido (serializable para Hangfire).</summary>
    public class DireccionCorreoPedido
    {
        public string Direccion { get; set; }
        public string Nombre { get; set; }

        internal static DireccionCorreoPedido De(MailAddress direccion) => new DireccionCorreoPedido
        {
            Direccion = direccion.Address,
            Nombre = string.IsNullOrEmpty(direccion.DisplayName) ? null : direccion.DisplayName
        };

        internal MailAddress AMailAddress() => string.IsNullOrEmpty(Nombre) ? new MailAddress(Direccion) : new MailAddress(Direccion, Nombre);
    }

    /// <summary>
    /// Pedidos lentos (Carlos 30/11/26 y 01/12/26): el correo interno del pedido (alta y modificación) YA MONTADO dentro de la petición
    /// (destinatarios, asunto, prioridad y cuerpo con los datos de ese momento), salvo la foto y el enlace de cada producto, que son
    /// GET a la web y van como marcas en el cuerpo. Lo completa y lo manda <see cref="CorreoPedidoJobs.Enviar"/> por Hangfire. Solo
    /// cadenas y números: se serializa en el job (sin EF ni DbContext).
    /// </summary>
    public class CorreoPedidoPendiente
    {
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public DireccionCorreoPedido De { get; set; }
        public List<DireccionCorreoPedido> Para { get; set; } = new List<DireccionCorreoPedido>();
        public List<DireccionCorreoPedido> Copia { get; set; } = new List<DireccionCorreoPedido>();
        public string Asunto { get; set; }
        public string Cuerpo { get; set; }
        public bool Html { get; set; }
        /// <summary>System.Net.Mail.MailPriority como número.</summary>
        public int Prioridad { get; set; }
        /// <summary>Marca única de este correo (las marcas del cuerpo la llevan: no se confunden con nada que escriba un usuario).</summary>
        public string Token { get; set; }
        /// <summary>Los productos con foto y enlace pendientes, en el orden de sus marcas (cada uno una vez, tal cual va en la línea).</summary>
        public List<string> Productos { get; set; } = new List<string>();
        /// <summary>
        /// Si falta la foto de algún producto, copia a la tienda online (NestoAPI#170). False si ya va en copia por la forma de venta.
        /// </summary>
        public bool CopiaTiendaOnlineSiFaltaFoto { get; set; }

        public static CorreoPedidoPendiente Nuevo(int pedido, string cliente) => new CorreoPedidoPendiente
        {
            Pedido = pedido,
            Cliente = cliente?.Trim(),
            Token = Guid.NewGuid().ToString("N")
        };

        public string MarcaImagen(int indice) => $"[[nesto-foto:{Token}:{indice}]]";
        public string MarcaEnlaceInicio(int indice) => $"[[nesto-enlace:{Token}:{indice}]]";
        public string MarcaEnlaceFin(int indice) => $"[[nesto-enlace-fin:{Token}:{indice}]]";

        /// <summary>El índice del producto (clave: el producto tal cual, null como ""), añadiéndolo si es nuevo.</summary>
        public int Indice(string producto)
        {
            string clave = producto ?? string.Empty;
            int indice = Productos.IndexOf(clave);
            if (indice < 0)
            {
                Productos.Add(clave);
                indice = Productos.Count - 1;
            }
            return indice;
        }

        /// <summary>Copia del MailMessage montado (el cuerpo con las marcas todavía).</summary>
        internal void CopiarDe(MailMessage mail)
        {
            De = mail.From == null ? null : DireccionCorreoPedido.De(mail.From);
            Para = mail.To.Select(DireccionCorreoPedido.De).ToList();
            Copia = mail.CC.Select(DireccionCorreoPedido.De).ToList();
            Asunto = mail.Subject;
            Cuerpo = mail.Body;
            Html = mail.IsBodyHtml;
            Prioridad = (int)mail.Priority;
        }

        public MailMessage AMailMessage()
        {
            var mail = new MailMessage();
            if (De != null)
            {
                mail.From = De.AMailAddress();
            }
            foreach (DireccionCorreoPedido para in Para ?? new List<DireccionCorreoPedido>())
            {
                mail.To.Add(para.AMailAddress());
            }
            foreach (DireccionCorreoPedido copia in Copia ?? new List<DireccionCorreoPedido>())
            {
                mail.CC.Add(copia.AMailAddress());
            }
            mail.Subject = Asunto;
            mail.Body = Cuerpo;
            mail.IsBodyHtml = Html;
            mail.Priority = (MailPriority)Prioridad;
            return mail;
        }
    }

    /// <summary>
    /// Pedidos lentos: el interruptor ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. Sin fila (o cualquier valor que no sea de
    /// apagado), ENCENDIDO: el correo del pedido sale por Hangfire. «0», «no», «false» o «apagado»: como antes, dentro de la petición. Lee
    /// solo la fila de «(defecto)» (no crea filas), con caché de <see cref="MINUTOS_CACHE"/> minutos. Nunca lanza (si falla, encendido).
    /// </summary>
    public static class InterruptorCorreoPedidoHangfire
    {
        public const string CLAVE = "PedidoVenta.CorreoPorHangfire";
        public const int MINUTOS_CACHE = 2;
        internal const string USUARIO_DEFECTO = "(defecto)";
        private static readonly object bloqueo = new object();
        private static bool? cache;
        private static DateTime caduca;

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static ILectorParametrosUsuario Lector { get; set; }

        public static bool Encendido()
        {
            lock (bloqueo)
            {
                if (cache.HasValue && DateTime.Now < caduca)
                {
                    return cache.Value;
                }
            }
            bool encendido;
            try
            {
                // Regresión 01/12/26 (UnirPedidos): la lectura abre su propio NVEntities; dentro del TransactionScope de quien guarda el
                // pedido, esa segunda conexión escalaría a MSDTC (deshabilitado) y mataría la transacción. Es una lectura de apoyo: fuera.
                using (new TransactionScope(TransactionScopeOption.Suppress))
                {
                    encendido = Interpretar((Lector ?? new LectorParametrosUsuario()).LeerParametroSinDefecto(
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Correo del pedido] No se ha podido leer el interruptor {CLAVE}; el correo va por Hangfire. {ex.Message}", ex));
                return true;
            }
            lock (bloqueo)
            {
                cache = encendido;
                caduca = DateTime.Now.AddMinutes(MINUTOS_CACHE);
            }
            return encendido;
        }

        internal static bool Interpretar(string valor)
        {
            switch (valor?.Trim().ToUpperInvariant())
            {
                case "0":
                case "NO":
                case "FALSE":
                case "APAGADO":
                    return false;
                default:
                    return true;
            }
        }

        internal static void Olvidar()
        {
            lock (bloqueo)
            {
                cache = null;
            }
        }
    }

    /// <summary>
    /// Pedidos lentos (Carlos 01/12/26: «el correo, por Hangfire»): completa las fotos y enlaces del correo del pedido y lo manda, fuera
    /// de la petición.
    /// </summary>
    public static class CorreoPedidoJobs
    {
        /// <summary>Encola el envío. Devuelve el id del job (lanza si Hangfire no lo acepta: el llamante lo manda en la petición).</summary>
        public static string Encolar(CorreoPedidoPendiente correo) => BackgroundJob.Enqueue(() => Enviar(correo));

        /// <summary>
        /// El job: pide la foto y el enlace de cada producto (a la vez, una vez por producto), los pone en el cuerpo y manda el correo.
        /// Si el SMTP no lo acepta (ni al reintentar dentro del servicio), lanza para que Hangfire reintente más tarde. Si ya ha salido,
        /// no lanza por nada (un reintento lo mandaría dos veces).
        /// </summary>
        [AutomaticRetry(Attempts = 5)]
        public static void Enviar(CorreoPedidoPendiente correo)
        {
            Enviar(correo, ProductoDTO.RutaImagen, ProductoDTO.RutaEnlace, new ServicioCorreoElectronico());
        }

        internal static void Enviar(CorreoPedidoPendiente correo, Func<string, Task<string>> rutaImagen, Func<string, Task<string>> rutaEnlace,
            IServicioCorreoElectronico servicioCorreo)
        {
            if (correo == null)
            {
                return;
            }
            Task.Run(() => CompletarFotos(correo, rutaImagen, rutaEnlace)).GetAwaiter().GetResult();
            MailMessage mail = correo.AMailMessage();
            if (!servicioCorreo.EnviarCorreoSMTP(mail))
            {
                throw new Exception($"[Correo del pedido] No se ha podido enviar el correo interno del {correo.Asunto} a {mail.To} (cc {mail.CC}). " +
                    "El pedido está creado; Hangfire lo reintentará.");
            }
        }

        /// <summary>
        /// Pone en el cuerpo la foto y el enlace de cada producto, exactamente como los ponía el montaje del correo dentro de la petición
        /// (<c>GestorPresupuestos.GenerarTablaHTML</c>): src de la imagen (vacío si no hay), enlace con UTM o sin enlace, y copia a la
        /// tienda online si falta alguna foto.
        /// </summary>
        public static async Task CompletarFotos(CorreoPedidoPendiente correo, Func<string, Task<string>> rutaImagen, Func<string, Task<string>> rutaEnlace)
        {
            if (correo?.Productos == null || correo.Productos.Count == 0 || correo.Cuerpo == null)
            {
                return;
            }
            Task<string[]> pidiendoImagenes = Task.WhenAll(correo.Productos.Select(rutaImagen));
            Task<string[]> pidiendoEnlaces = Task.WhenAll(correo.Productos.Select(rutaEnlace));
            string[] imagenes = await pidiendoImagenes.ConfigureAwait(false);
            string[] enlaces = await pidiendoEnlaces.ConfigureAwait(false);

            var cuerpo = new StringBuilder(correo.Cuerpo);
            bool faltaFoto = false;
            for (int i = 0; i < correo.Productos.Count; i++)
            {
                if (GestorPresupuestos.EsRutaImagenRota(imagenes[i]))
                {
                    faltaFoto = true;
                }
                _ = cuerpo.Replace(correo.MarcaImagen(i), imagenes[i] ?? string.Empty);
                string enlace = GestorPresupuestos.EnlaceProductoCorreo(enlaces[i]);
                _ = cuerpo.Replace(correo.MarcaEnlaceInicio(i), enlace == null ? string.Empty : "<a href=\"" + enlace + "\">");
                _ = cuerpo.Replace(correo.MarcaEnlaceFin(i), enlace == null ? string.Empty : "</a>");
            }
            correo.Cuerpo = cuerpo.ToString();
            correo.Productos = new List<string>();
            if (faltaFoto && correo.CopiaTiendaOnlineSiFaltaFoto
                && !correo.Copia.Any(c => string.Equals(c.Direccion, Constantes.Correos.TIENDA_ONLINE, StringComparison.OrdinalIgnoreCase)))
            {
                correo.Copia.Add(new DireccionCorreoPedido { Direccion = Constantes.Correos.TIENDA_ONLINE });
            }
            correo.CopiaTiendaOnlineSiFaltaFoto = false;
        }
    }
}
