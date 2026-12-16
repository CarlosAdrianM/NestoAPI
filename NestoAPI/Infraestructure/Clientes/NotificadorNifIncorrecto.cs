using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// NestoAPI#327: correo al VENDEDOR del cliente (con copia a administración) cuando el
    /// NIF de una ficha resulta incorrecto contra el censo de la AEAT, para que soliciten el
    /// NIF correcto al cliente. Desde el 16/12/26 dice lo que pasa según la retención por NIF
    /// incorrecto (<see cref="TextoConsecuencia"/>): ya no hay periodo de gracia.
    /// </summary>
    public class NotificadorNifIncorrecto
    {
        private readonly NVEntities db;
        private readonly IServicioCorreoElectronico servicioCorreo;
        private readonly IServicioNotificacionesPush notificaciones;

        /// <summary>NestoAPI#557: tipo del aviso en la campana de Nesto y en la push de NestoApp.</summary>
        public const string TIPO_NOTIFICACION = "NifIncorrectoPedido";

        /// <summary>16/12/26: la retención por NIF incorrecto (Clientes.RetenerNifIncorrecto), que cambia lo que se le dice.</summary>
        private readonly Func<bool> retencionEncendida;

        /// <summary>
        /// Qué pasa con el documento (16/12/26: ya no hay «periodo de gracia hasta el 01/12/2026»). Con la retención encendida, el pedido
        /// queda retenido hasta que se corrija; apagada, sigue su curso, pero la factura no se podrá declarar bien a Verifactu. La factura
        /// solo se hace con el NIF mal cuando el pedido ya había salido. PURA.
        /// </summary>
        internal static string TextoConsecuencia(bool esFactura, bool retencionEncendida)
        {
            if (esFactura)
            {
                return "<b>La factura se ha emitido igualmente</b> porque el pedido ya había salido, pero con este NIF no se puede " +
                    "declarar bien a Verifactu: hay que corregirlo cuanto antes.";
            }
            return retencionEncendida
                ? "<b>El pedido ha quedado RETENIDO</b>: no saldrá ni se facturará hasta que se corrija el NIF. En cuanto quede bien, " +
                  "se libera solo y vuelve a su modo de servicio."
                : "Por ahora el pedido sigue su curso, pero con este NIF <b>la factura no se podrá declarar bien a Verifactu</b>. " +
                  "Corríjalo antes de que se facture.";
        }

        /// <param name="notificaciones">NestoAPI#557: si se pasa, el aviso de un PEDIDO llega también a la
        /// campana de Nesto y a NestoApp del usuario que lo metió. Null = solo correo.</param>
        public NotificadorNifIncorrecto(NVEntities db, IServicioCorreoElectronico servicioCorreo = null,
            IServicioNotificacionesPush notificaciones = null, Func<bool> retencionEncendida = null)
        {
            this.retencionEncendida = retencionEncendida ?? PedidosVenta.Retencion.InterruptorRetencionNif.Encendido;
            this.db = db;
            this.servicioCorreo = servicioCorreo ?? new ServicioCorreoElectronico();
            this.notificaciones = notificaciones;
        }

        /// <param name="contexto">De dónde viene el aviso: "el pedido 922123" o "la factura NV2612489".</param>
        /// <param name="esFactura">True si el aviso salta al facturar (el texto cambia: ya no
        /// queda margen hasta facturar, el documento acaba de emitirse).</param>
        /// <param name="usuario">Quien procesó el documento (con o sin dominio). Si el vendedor
        /// es el general o no tiene correo, el aviso va a su CorreoDefecto de ParametrosUsuario.</param>
        /// <param name="pedido">NestoAPI#557: el pedido que se acaba de crear. Con él, el aviso llega además a la
        /// campana de Nesto / NestoApp del usuario y al pulsarlo se abre el pedido.</param>
        public async Task Enviar(string empresa, string cliente, string contexto, bool esFactura,
            string nif, string nombre, string resultadoAeat, string usuario = null, int? pedido = null)
        {
            Cliente ficha = await LeerFichaPrincipalOContacto(empresa, cliente).ConfigureAwait(false);
            Vendedor vendedor = ficha == null ? null : db.Vendedores
                .FirstOrDefault(v => v.Empresa == empresa && v.Número == ficha.Vendedor);

            // Destinatario (Carlos 22/07): al vendedor si es uno REAL con correo; con el vendedor
            // general (NV) o sin correo, al USUARIO que metió el documento (su CorreoDefecto);
            // y si tampoco tiene correo, solo a administración (sin duplicarla en CC).
            bool vendedorGeneral = ficha?.Vendedor?.Trim() == Constantes.Vendedores.VENDEDOR_GENERAL;
            string correoVendedor = vendedor?.Mail?.Trim();
            string correoUsuario = LeerCorreoUsuario(empresa, usuario);
            string destinatario = !vendedorGeneral && !string.IsNullOrWhiteSpace(correoVendedor)
                ? correoVendedor
                : correoUsuario;

            var mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es"),
                Subject = $"NIF incorrecto del cliente {cliente?.Trim()} - {nombre?.Trim()}",
                IsBodyHtml = true,
                Body =
                    $"<p>El NIF <b>{nif?.Trim()}</b> del cliente <b>{cliente?.Trim()} - {nombre?.Trim()}</b> " +
                    $"no está registrado en el censo de la AEAT (resultado: {resultadoAeat ?? "NO IDENTIFICADO"}). " +
                    $"Se ha detectado al procesar {contexto}.</p>" +
                    $"<p>{TextoConsecuencia(esFactura, retencionEncendida())}</p>" +
                    "<p><b>Por favor, pida al cliente el NIF correcto</b> (tal como figura en su DNI o CIF) " +
                    "y corríjalo en la ficha. Si es un documento de otro país, elija en la ficha el país que lo expidió. " +
                    "Al corregirlo se revalida solo y desaparecen los avisos.</p>"
            };
            if (!string.IsNullOrWhiteSpace(destinatario))
            {
                mail.To.Add(new MailAddress(destinatario.ToLower()));
                mail.CC.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                // Carlos 24/07: el USUARIO que metió el documento va SIEMPRE en copia (tiene al
                // cliente delante o al teléfono y puede corregir el NIF al momento), aunque el
                // aviso vaya dirigido al vendedor del cliente. Se omite si ya es el destinatario
                // (vendedor general o él mismo es el vendedor) o si coincide con administración.
                if (!string.IsNullOrWhiteSpace(correoUsuario)
                    && !string.Equals(correoUsuario, destinatario, System.StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(correoUsuario, Constantes.Correos.CORREO_ADMON, System.StringComparison.OrdinalIgnoreCase))
                {
                    mail.CC.Add(new MailAddress(correoUsuario.ToLower()));
                }
            }
            else
            {
                mail.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
            }

            _ = servicioCorreo.EnviarCorreoSMTP(mail);

            if (pedido.HasValue && notificaciones != null)
            {
                await AvisarEnAplicaciones(empresa, cliente, nombre, nif, pedido.Value, usuario).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// NestoAPI#557 (Carlos, 29/09/26): el que mete el pedido tiene al cliente delante o al teléfono; el
        /// aviso le llega también a la campana de Nesto (buzón + SignalR) y, si usa NestoApp, en una push.
        /// Nunca lanza: el pedido ya está creado.
        /// </summary>
        internal async Task AvisarEnAplicaciones(string empresa, string cliente, string nombre, string nif, int pedido, string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return;
            }
            try
            {
                string sinDominio = usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = $"NIF incorrecto del cliente {cliente?.Trim()}",
                    Cuerpo = $"Pedido {pedido} ({nombre?.Trim()}): el NIF {nif?.Trim()} no está en el censo de la AEAT. " +
                        (retencionEncendida() ? "El pedido queda retenido hasta que se corrija. " : string.Empty) +
                        "Pida al cliente el NIF correcto y corríjalo en la ficha.",
                    Tipo = TIPO_NOTIFICACION,
                    Datos = new Dictionary<string, string>
                    {
                        ["tipo"] = TIPO_NOTIFICACION,
                        ["empresa"] = empresa?.Trim(),
                        ["pedido"] = pedido.ToString(),
                        ["cliente"] = cliente?.Trim()
                    }
                };
                await notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\" + sinDominio, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                _ = await notificaciones.EnviarAUsuario(sinDominio, Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[NIF incorrecto #557] No se pudo avisar en Nesto/NestoApp del pedido {pedido}: {ex.Message}", ex));
            }
        }

        // El correo del usuario que procesó el documento: parámetro CorreoDefecto de
        // ParametrosUsuario (mismo mecanismo que GestorPresupuestos), quitando el dominio
        // ("NUEVAVISION\Laura" → "Laura"). Null si no lo tiene.
        private string LeerCorreoUsuario(string empresa, string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            string usuarioSinDominio = usuario.Substring(usuario.IndexOf("\\") + 1).Trim();
            ParametroUsuario parametro = db.ParametrosUsuario.FirstOrDefault(p =>
                p.Empresa == empresa && p.Usuario == usuarioSinDominio
                && p.Clave == Parametros.Claves.CorreoDefecto);
            return string.IsNullOrWhiteSpace(parametro?.Valor) ? null : parametro.Valor.Trim();
        }

        // El vendedor sale del contacto principal (o del primero que haya): el aviso es por
        // CLIENTE, aunque el NIF viva por contacto.
        private async Task<Cliente> LeerFichaPrincipalOContacto(string empresa, string cliente)
        {
            var fichas = await System.Data.Entity.QueryableExtensions.ToListAsync(
                db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente))
                .ConfigureAwait(false);
            return fichas.FirstOrDefault(c => c.ClientePrincipal) ?? fichas.FirstOrDefault();
        }
    }
}
