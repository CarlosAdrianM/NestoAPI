using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Models.Picking
{
    /// <summary>
    /// Sugerencia 1696: por qué se avisa de un pedido que ha cogido picking. Puede ser por las dos cosas a la vez, y entonces sale UN
    /// solo aviso (correo, campana y push) que dice las dos.
    /// </summary>
    [Flags]
    public enum MotivosAvisoPicking
    {
        Ninguno = 0,
        /// <summary>NestoAPI#253: la casilla «Avisar con importe al coger picking», con importe que sale.</summary>
        Importe = 1,
        /// <summary>Sugerencia 1696: lo que quedaba pendiente de un pedido que ya se sirvió en parte.</summary>
        LoPendiente = 2
    }

    /// <summary>Sugerencia 1696: un aviso por pedido y picking, con sus motivos.</summary>
    public class AvisoPicking
    {
        public PedidoPicking Pedido { get; set; }
        public MotivosAvisoPicking Motivos { get; set; }
    }

    /// <summary>
    /// NestoAPI#253: aviso automático (al vendedor y al usuario que metió el pedido) con el
    /// importe de las líneas que han cogido picking, para los pedidos con la casilla
    /// "Avisar con importe cuando coja picking". Sustituye al aviso manual que un compañero
    /// escribía leyendo el comentario de picking. Se avisa en cada tanda con el importe de esa
    /// tanda (un picking parcial genera un aviso por cada salida).
    ///
    /// <para>Sugerencia 1696 (Manuel, 16/12/26): el mismo aviso sale también SIN la casilla cuando el pedido ya tuvo una entrega
    /// anterior y ahora coge picking lo que quedaba pendiente (unos 70 al mes): es el momento de que el vendedor llame al cliente por si
    /// quiere ampliar o quitar algo. Mismo núcleo y un solo aviso por pedido aunque tenga además la casilla (<see cref="Preparar"/>).
    /// No para notas de entrega, pedidos de la tienda online, la app de clientes o los canales externos (nadie tiene que llamar al
    /// cliente) ni El Edén. Interruptor <see cref="Constantes.ParametrosUsuario.AVISO_PICKING_LO_PENDIENTE"/>.</para>
    /// </summary>
    public class GestorAvisosPicking
    {
        /// <summary>
        /// Sugerencia 1696: el pedido cumple lo necesario para el aviso de lo pendiente (sin mirar el interruptor): ya tuvo una entrega
        /// anterior, no es nota de entrega, ni de la tienda online / app / canal externo, ni de El Edén, y salen productos.
        /// </summary>
        internal static bool EsAvisableLoPendiente(PedidoPicking pedido)
        {
            return pedido != null
                && pedido.TieneEntregaAnterior
                && !pedido.EsNotaEntrega
                && !pedido.EsTiendaOnline
                && !EsElEden(pedido.Cliente)
                && ProductosQueSalen(pedido).Any();
        }

        private static bool EsElEden(string cliente)
            => !string.IsNullOrWhiteSpace(cliente) && cliente.Trim() == Constantes.ClientesEspeciales.EL_EDEN;

        /// <summary>Los motivos del aviso de un pedido (pura). <paramref name="loPendienteEncendido"/> = el interruptor.</summary>
        internal static MotivosAvisoPicking Motivos(PedidoPicking pedido, bool loPendienteEncendido)
        {
            MotivosAvisoPicking motivos = MotivosAvisoPicking.Ninguno;
            if (pedido == null)
            {
                return motivos;
            }
            if (pedido.AvisarConImporteAlCogerPicking && ImporteCogido(pedido) > 0)
            {
                motivos |= MotivosAvisoPicking.Importe;
            }
            if (loPendienteEncendido && EsAvisableLoPendiente(pedido))
            {
                motivos |= MotivosAvisoPicking.LoPendiente;
            }
            return motivos;
        }

        /// <summary>
        /// Sugerencia 1696: los avisos de un picking, uno por pedido (empresa + número) con todos sus motivos. El interruptor solo se lee
        /// si algún pedido lo necesita. Nunca lanza: si algo falla, a ELMAH y sin avisos de lo pendiente (los de la casilla siguen).
        /// </summary>
        public static List<AvisoPicking> Preparar(IEnumerable<PedidoPicking> candidatos, Func<bool> loPendienteEncendido)
        {
            List<PedidoPicking> pedidos = (candidatos ?? Enumerable.Empty<PedidoPicking>())
                .Where(p => p != null)
                .GroupBy(p => (p.Empresa?.Trim(), p.Id))
                .Select(g => g.First())
                .ToList();
            bool encendido = false;
            try
            {
                encendido = pedidos.Any(EsAvisableLoPendiente) && (loPendienteEncendido?.Invoke() ?? false);
            }
            catch (Exception ex)
            {
                RegistrarFallo(new Exception($"[AvisoPicking 1696] No se ha podido leer el interruptor del aviso de lo pendiente: {ex.Message}", ex));
            }
            var avisos = new List<AvisoPicking>();
            foreach (PedidoPicking pedido in pedidos)
            {
                try
                {
                    MotivosAvisoPicking motivos = Motivos(pedido, encendido);
                    if (motivos != MotivosAvisoPicking.Ninguno)
                    {
                        avisos.Add(new AvisoPicking { Pedido = pedido, Motivos = motivos });
                    }
                }
                catch (Exception ex)
                {
                    RegistrarFallo(new Exception($"[AvisoPicking] No se ha podido preparar el aviso del pedido {pedido.Empresa?.Trim()}/{pedido.Id}: {ex.Message}", ex));
                }
            }
            return avisos;
        }

        /// <summary>
        /// Sugerencia 1696: el interruptor en ParametrosUsuario «(defecto)» de la empresa 1, sin caché ni crear filas. Sin fila o vacío,
        /// encendido; «0», «false», «no», «off» o «apagado», apagado. Si no se puede leer, apagado (un aviso de menos no rompe nada).
        /// </summary>
        public static bool InterruptorLoPendiente()
        {
            try
            {
                string valor = Controllers.ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, Constantes.ParametrosUsuario.AVISO_PICKING_LO_PENDIENTE);
                return InterpretarInterruptor(valor);
            }
            catch (Exception ex)
            {
                RegistrarFallo(new Exception($"[AvisoPicking 1696] No se ha podido leer {Constantes.ParametrosUsuario.AVISO_PICKING_LO_PENDIENTE}: sin aviso de lo pendiente. {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>Encendido salvo «0», «false», «no», «off» o «apagado» (vacío o sin fila = encendido).</summary>
        internal static bool InterpretarInterruptor(string valor)
        {
            string limpio = valor?.Trim().ToLowerInvariant();
            return !(limpio == "0" || limpio == "false" || limpio == "no" || limpio == "off" || limpio == "apagado");
        }

        /// <summary>Sustituible en los tests. Nunca lanza.</summary>
        internal static Action<Exception> RegistrarFallo { get; set; } = ex =>
        {
            try
            {
                ElmahHelper.Log(ex, "Sistema (picking)");
            }
            catch { /* nunca romper el picking */ }
        };

        /// <summary>Sustituible en los tests (por defecto, SMTP de Office 365).</summary>
        internal static Action<MailMessage> EnviarCorreo { get; set; } = Enviar;

        /// <summary>
        /// Nunca lanza: un fallo del aviso no debe romper el proceso de picking.
        /// </summary>
        public static void EnviarCorreos(IEnumerable<AvisoPicking> avisos, Func<string, string> buscarCorreoVendedor)
        {
            if (avisos == null)
            {
                return;
            }

            foreach (AvisoPicking aviso in avisos.Where(a => a?.Pedido != null && a.Motivos != MotivosAvisoPicking.Ninguno))
            {
                PedidoPicking pedido = aviso.Pedido;
                try
                {
                    string correoVendedor = string.IsNullOrWhiteSpace(pedido.Vendedor) ? null : buscarCorreoVendedor?.Invoke(pedido.Vendedor);
                    MailMessage mail = ComponerCorreo(pedido, aviso.Motivos, correoVendedor, pedido.CorreoUsuarioPedido);
                    if (mail == null)
                    {
                        continue;
                    }
                    EnviarCorreo(mail);
                }
                catch (Exception ex)
                {
                    // Sin correo válido o SMTP caído: loguear y seguir con el resto
                    RegistrarFallo(new Exception(
                        $"[AvisoPicking] No se pudo enviar el aviso del pedido {pedido.Empresa?.Trim()}/{pedido.Id}", ex));
                }
            }
        }

        /// <summary>NestoAPI#253: el aviso de la casilla, sin más (los motivos que tenga el pedido sin el aviso de lo pendiente).</summary>
        internal static MailMessage ComponerCorreo(PedidoPicking pedido, string correoVendedor, string correoUsuario)
            => ComponerCorreo(pedido, Motivos(pedido, false), correoVendedor, correoUsuario);

        /// <summary>
        /// Compone el correo del aviso. Devuelve null si no hay nada que avisar o ningún
        /// destinatario con correo (no se debe enviar nada).
        /// </summary>
        internal static MailMessage ComponerCorreo(PedidoPicking pedido, MotivosAvisoPicking motivos, string correoVendedor, string correoUsuario)
        {
            if (pedido == null || motivos == MotivosAvisoPicking.Ninguno)
            {
                return null;
            }
            bool porImporte = motivos.HasFlag(MotivosAvisoPicking.Importe);
            decimal importe = ImporteCogido(pedido);
            if (porImporte && importe <= 0)
            {
                porImporte = false;
            }
            bool porLoPendiente = motivos.HasFlag(MotivosAvisoPicking.LoPendiente) && ProductosQueSalen(pedido).Any();
            if (!porImporte && !porLoPendiente)
            {
                return null;
            }

            var destinatarios = new List<string>();
            if (!string.IsNullOrWhiteSpace(correoVendedor))
            {
                destinatarios.Add(correoVendedor.Trim());
            }
            if (!string.IsNullOrWhiteSpace(correoUsuario) && !destinatarios.Contains(correoUsuario.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                destinatarios.Add(correoUsuario.Trim());
            }
            if (!destinatarios.Any())
            {
                return null;
            }

            MailMessage mail = new MailMessage
            {
                From = new MailAddress(CORREO_REMITENTE),
                // #314: asunto "Pedido {n} - c/ {cliente}". Outlook agrupa por asunto, así que el
                // aviso queda en la misma conversación que el resto de correos de ese pedido. El
                // importe se ha movido al cuerpo.
                Subject = $"Pedido {pedido.Id} - c/ {pedido.Cliente?.Trim()}",
                IsBodyHtml = true,
                Body = porImporte
                    ? GenerarCuerpo(pedido, importe, TotalConIvaCogido(pedido), porLoPendiente)
                    : GenerarCuerpoLoPendiente(pedido)
            };
            foreach (string destinatario in destinatarios)
            {
                mail.To.Add(new MailAddress(destinatario));
            }
            // #314: al responder, la respuesta va a almacén (no al buzón técnico nesto@), que es
            // quien puede hacer algo con ella. Enviar DESDE almacen@ requeriría permiso Send As en
            // Office 365 sobre ese buzón; mientras no se conceda, esta es la alternativa acordada.
            mail.ReplyToList.Add(new MailAddress(CORREO_ALMACEN));
            return mail;
        }

        /// <summary>NestoAPI#555: tipo de la notificación en la campana de Nesto y en la push de NestoApp. Sugerencia 1696: el mismo
        /// para el aviso de lo pendiente (Nesto y NestoApp ya abren el pedido con él).</summary>
        public const string TIPO_NOTIFICACION = "AvisoPickingConImporte";
        private const string DOMINIO = "NUEVAVISION\\";

        /// <summary>
        /// NestoAPI#555 (Carlos, 29/09/26): además del correo, el usuario que metió el pedido recibe el aviso en
        /// la campana de Nesto (buzón + SignalR) y, si tiene NestoApp con el móvil registrado, en una push.
        /// Nunca lanza: un fallo del aviso no debe romper el picking.
        /// </summary>
        public static async Task AvisarEnAplicaciones(IEnumerable<AvisoPicking> avisos, IServicioNotificacionesPush notificaciones)
        {
            if (avisos == null || notificaciones == null)
            {
                return;
            }
            foreach (AvisoPicking aviso in avisos.Where(a => a?.Pedido != null && a.Motivos != MotivosAvisoPicking.Ninguno))
            {
                PedidoPicking pedido = aviso.Pedido;
                try
                {
                    string usuario = UsuarioSinDominio(pedido.Usuario);
                    NotificacionPushDTO notificacion = ComponerNotificacion(pedido, aviso.Motivos);
                    if (usuario == null || notificacion == null)
                    {
                        continue;
                    }
                    await notificaciones.GuardarEnBuzonDeUsuario(DOMINIO + usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                    _ = await notificaciones.EnviarAUsuario(usuario, Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    RegistrarFallo(new Exception(
                        $"[AvisoPicking #555] No se pudo avisar en Nesto/NestoApp del pedido {pedido.Empresa?.Trim()}/{pedido.Id}: {ex.Message}", ex));
                }
            }
        }

        /// <summary>NestoAPI#555: el aviso de la casilla para la campana y la push (sin el de lo pendiente).</summary>
        internal static NotificacionPushDTO ComponerNotificacion(PedidoPicking pedido)
            => ComponerNotificacion(pedido, Motivos(pedido, false));

        /// <summary>El aviso para la campana y la push. Null si no hay nada que avisar (igual que el correo).</summary>
        internal static NotificacionPushDTO ComponerNotificacion(PedidoPicking pedido, MotivosAvisoPicking motivos)
        {
            if (pedido == null)
            {
                return null;
            }
            bool porImporte = motivos.HasFlag(MotivosAvisoPicking.Importe) && ImporteCogido(pedido) > 0;
            bool porLoPendiente = motivos.HasFlag(MotivosAvisoPicking.LoPendiente) && ProductosQueSalen(pedido).Any();
            string cuerpo;
            string titulo;
            if (porImporte)
            {
                titulo = $"El pedido {pedido.Id} ha cogido picking";
                cuerpo = $"Cliente {pedido.Cliente?.Trim()}: {TotalConIvaCogido(pedido):C} a cobrar (IVA incluido).";
                if (porLoPendiente)
                {
                    cuerpo += " " + TEXTO_PUSH_LO_PENDIENTE_ADEMAS;
                }
            }
            else if (porLoPendiente)
            {
                titulo = $"El pedido {pedido.Id} sale con lo que quedaba pendiente";
                cuerpo = $"Cliente {pedido.Cliente?.Trim()}: " + TEXTO_PUSH_LO_PENDIENTE;
            }
            else
            {
                return null;
            }
            return new NotificacionPushDTO
            {
                Titulo = titulo,
                Cuerpo = cuerpo,
                Tipo = TIPO_NOTIFICACION,
                Datos = new Dictionary<string, string>
                {
                    ["tipo"] = TIPO_NOTIFICACION,
                    ["empresa"] = pedido.Empresa?.Trim(),
                    ["pedido"] = pedido.Id.ToString()
                }
            };
        }

        internal const string TEXTO_PUSH_LO_PENDIENTE = "el pedido ya se sirvió en parte. Avise al cliente por si quiere ampliar o quitar algo.";
        internal const string TEXTO_PUSH_LO_PENDIENTE_ADEMAS = "Es lo que quedaba pendiente: avise al cliente por si quiere ampliar o quitar algo.";

        /// <summary>«NUEVAVISION\Lidia» → «Lidia». Null si no hay usuario.</summary>
        internal static string UsuarioSinDominio(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            string sinDominio = usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
            return sinDominio.Length == 0 ? null : sinDominio;
        }

        private const string CORREO_REMITENTE = "nesto@nuevavision.es";
        private const string CORREO_ALMACEN = "almacen@nuevavision.es";

        /// <summary>
        /// Importe de lo que ha cogido picking en ESTA tanda (solo las líneas que salen).
        /// </summary>
        internal static decimal ImporteCogido(PedidoPicking pedido)
        {
            if (pedido?.Lineas == null)
            {
                return 0;
            }
            return pedido.Lineas.Sum(l => l.BaseImponibleEntrega);
        }

        /// <summary>
        /// NestoAPI#314: total CON IVA (y recargo de equivalencia) de lo que sale en esta tanda.
        /// Es el dinero que el cliente tiene que tener preparado, que es para lo que se usa el aviso.
        /// </summary>
        internal static decimal TotalConIvaCogido(PedidoPicking pedido)
        {
            if (pedido?.Lineas == null)
            {
                return 0;
            }
            return pedido.Lineas.Sum(l => l.TotalEntrega);
        }

        /// <summary>Sugerencia 1696: las líneas de producto que salen en esta tanda (con algo reservado).</summary>
        internal static IEnumerable<LineaPedidoPicking> ProductosQueSalen(PedidoPicking pedido)
        {
            return (pedido?.Lineas ?? Enumerable.Empty<LineaPedidoPicking>())
                .Where(l => l != null && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.CantidadReservada > 0);
        }

        /// <summary>Sugerencia 1696: el párrafo del caso nuevo (va en el correo solo de lo pendiente y en el que lleva las dos cosas).</summary>
        internal const string PARRAFO_LO_PENDIENTE =
            "Es <b>lo que quedaba pendiente</b> de un pedido que ya se sirvió en parte. Es el momento de avisar al cliente, por si quiere ampliar el pedido o quitar algo.";

        internal static string GenerarCuerpo(PedidoPicking pedido, decimal importe, decimal totalConIva, bool tambienLoPendiente = false)
        {
            System.Text.StringBuilder s = new System.Text.StringBuilder();
            _ = s.AppendLine($"<p>El pedido <b>{pedido.Id}</b> del cliente <b>{pedido.Cliente?.Trim()}</b> ha cogido picking.</p>");
            if (tambienLoPendiente)
            {
                _ = s.AppendLine($"<p>{PARRAFO_LO_PENDIENTE}</p>");
            }
            // #314: el TOTAL con IVA va primero y destacado (es el dinero que el cliente tiene que
            // tener preparado); la base imponible se mantiene desglosada debajo.
            _ = s.AppendLine($"<p style=\"font-size:14px\">Total a cobrar (IVA incluido): <b>{totalConIva:C}</b></p>");
            _ = s.AppendLine($"<p>Base imponible de las líneas que salen: <b>{importe:C}</b></p>");
            _ = s.AppendLine("<table border=\"1\"><thead><tr><th>Producto</th><th>Cantidad</th><th>Base imponible</th><th>Total con IVA</th></tr></thead><tbody>");
            foreach (LineaPedidoPicking linea in pedido.Lineas.Where(l => l.BaseImponibleEntrega != 0))
            {
                _ = s.AppendLine($"<tr><td>{linea.Producto?.Trim()}</td><td style=\"text-align:right\">{linea.CantidadReservada}</td><td style=\"text-align:right\">{linea.BaseImponibleEntrega:C}</td><td style=\"text-align:right\">{linea.TotalEntrega:C}</td></tr>");
            }
            _ = s.AppendLine("</tbody></table>");
            _ = s.AppendLine(tambienLoPendiente
                ? "<p>Este aviso se genera automáticamente porque el pedido tiene marcada la casilla \"Avisar con importe cuando coja picking\" y ya tuvo una entrega anterior.</p>"
                : "<p>Este aviso se genera automáticamente porque el pedido tiene marcada la casilla \"Avisar con importe cuando coja picking\".</p>");
            return s.ToString();
        }

        /// <summary>Sugerencia 1696: el correo del caso nuevo, sin la casilla: qué productos van y que es el momento de avisar al cliente.</summary>
        internal static string GenerarCuerpoLoPendiente(PedidoPicking pedido)
        {
            System.Text.StringBuilder s = new System.Text.StringBuilder();
            _ = s.AppendLine($"<p>El pedido <b>{pedido.Id}</b> del cliente <b>{pedido.Cliente?.Trim()}</b> ha cogido picking.</p>");
            _ = s.AppendLine($"<p>{PARRAFO_LO_PENDIENTE}</p>");
            _ = s.AppendLine("<p>Estos son los productos que van ahora:</p>");
            _ = s.AppendLine("<table border=\"1\"><thead><tr><th>Producto</th><th>Descripción</th><th>Cantidad</th></tr></thead><tbody>");
            foreach (LineaPedidoPicking linea in ProductosQueSalen(pedido))
            {
                _ = s.AppendLine($"<tr><td>{AvisadorPickingAutomatico.Escapar(linea.Producto?.Trim())}</td><td>{AvisadorPickingAutomatico.Escapar(linea.Texto?.Trim())}</td><td style=\"text-align:right\">{linea.CantidadReservada}</td></tr>");
            }
            _ = s.AppendLine("</tbody></table>");
            _ = s.AppendLine("<p>Este aviso se genera automáticamente porque el pedido ya tuvo una entrega anterior.</p>");
            return s.ToString();
        }

        // Mismo transporte que GestorPrepagos (reintento único a los 2s)
        private static void Enviar(MailMessage mail)
        {
            SmtpClient client = new SmtpClient
            {
                Port = 587,
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new System.Net.NetworkCredential("nesto@nuevavision.es", ConfigurationManager.AppSettings["office365password"]),
                Host = "smtp.office365.com"
            };
            try
            {
                client.Send(mail);
            }
            catch
            {
                Task.Delay(2000).Wait();
                client.Send(mail);
            }
        }
    }
}
