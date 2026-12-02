using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 4 (Carlos 02/12/26): los textos de cuando la agencia ENTREGA un envío que se había dado por devuelto
    /// para abonar (o con la devolución a origen solicitada). PUROS.
    /// </summary>
    public static class TextosEntregaTrasDevolucion
    {
        /// <summary>Tipo de la campana y de la push de «no hay que abonarlo».</summary>
        public const string TIPO_NO_ABONAR = "EntregadoNoAbonar";
        /// <summary>Tipo de la campana de «ya estaba abonado» (a Administración).</summary>
        public const string TIPO_ABONADO = "EntregadoYaAbonado";

        private static string Dia(DateTime cuando) => cuando.ToString("dd/MM", CultureInfo.InvariantCulture);

        public static string Historia(int envio, bool esAbonar, DateTime cuando)
            => esAbonar
                ? $"La agencia lo ha entregado el {Dia(cuando)}: estaba para abonar y ya no hay que abonarlo."
                : $"La agencia lo ha entregado el {Dia(cuando)}: tenía solicitada la devolución a origen y ya no vuelve.";

        public static string HistoriaQuitarVuelve(RegistroVuelve marca)
            => "La agencia lo ha entregado: se quita la devolución a origen solicitada" +
               (string.IsNullOrWhiteSpace(marca?.Usuario) ? "." : $" (solicitada por {marca.Usuario.Trim()}, {marca.Fecha.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}).");

        public static string CuerpoNoAbonar(EnviosAgencia e, bool esAbonar, DateTime cuando)
            => esAbonar
                ? $"El envío {e.Numero} se dio por devuelto para abonar, pero la agencia lo ha ENTREGADO el {Dia(cuando)}: no hay que abonarlo."
                : $"El envío {e.Numero} tenía solicitada la devolución a origen, pero la agencia lo ha ENTREGADO el {Dia(cuando)}: ya no vuelve.";

        public static NotificacionPushDTO NotificacionNoAbonar(EnviosAgencia e, bool esAbonar, DateTime cuando)
            => new NotificacionPushDTO
            {
                Titulo = esAbonar ? $"Envío {e.Numero} entregado: no hay que abonarlo" : $"Envío {e.Numero} entregado: ya no vuelve",
                Cuerpo = CuerpoNoAbonar(e, esAbonar, cuando),
                Tipo = TIPO_NO_ABONAR,
                Datos = Datos(e, TIPO_NO_ABONAR)
            };

        public static string CuerpoAbonado(EnviosAgencia e, ResumenAbonoEnvio r, DateTime cuando)
            => $"El envío {e.Numero}{(e.Pedido.HasValue ? $" (pedido {e.Pedido})" : string.Empty)} se dio por devuelto y ya se había abonado con " +
               $"{Facturas(r)}, pero la agencia lo ha ENTREGADO el {Dia(cuando)}: revise si hay que volver a facturarlo.";

        public static NotificacionPushDTO NotificacionAbonado(EnviosAgencia e, ResumenAbonoEnvio r, DateTime cuando)
            => new NotificacionPushDTO
            {
                Titulo = $"URGENTE: envío {e.Numero} abonado y entregado",
                Cuerpo = CuerpoAbonado(e, r, cuando),
                Tipo = TIPO_ABONADO,
                Datos = Datos(e, TIPO_ABONADO)
            };

        public static MailMessage CorreoAbonado(EnviosAgencia e, ResumenAbonoEnvio r, DateTime cuando)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(Constantes.Correos.CORREO_ADMON),
                Subject = $"URGENTE: el envío {e.Numero}{(e.Pedido.HasValue ? $" del pedido {e.Pedido}" : string.Empty)} se abonó y la agencia lo ha entregado",
                IsBodyHtml = true,
                Priority = MailPriority.High,
                Body = $"<p>{WebUtility.HtmlEncode(CuerpoAbonado(e, r, cuando))}</p>" +
                       $"<p>Cliente {WebUtility.HtmlEncode($"{e.Cliente?.Trim()}/{e.Contacto?.Trim()} {e.Nombre?.Trim()}".Trim())}. " +
                       "Si el cliente se queda la mercancía, hay que volver a facturársela (o anular el abono).</p>"
            };
            mail.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
            mail.CC.Add(new MailAddress(Constantes.Correos.LOGISTICA));
            return mail;
        }

        private static string Facturas(ResumenAbonoEnvio r)
        {
            List<string> facturas = r?.Facturas ?? new List<string>();
            if (facturas.Count > 0)
            {
                return (facturas.Count == 1 ? "la factura " : "las facturas ") + string.Join(", ", facturas);
            }
            List<int> pedidos = r?.Pedidos ?? new List<int>();
            return pedidos.Count > 0 ? "el pedido de abono " + string.Join(", ", pedidos) : "una rectificativa apuntada";
        }

        private static Dictionary<string, string> Datos(EnviosAgencia e, string tipo)
        {
            var datos = new Dictionary<string, string>
            {
                ["tipo"] = tipo,
                ["envio"] = e.Numero.ToString(CultureInfo.InvariantCulture),
                ["empresa"] = e.Empresa?.Trim()
            };
            if (e.Pedido.HasValue)
            {
                datos["pedido"] = e.Pedido.Value.ToString(CultureInfo.InvariantCulture);
            }
            return datos;
        }
    }

    /// <summary>Circuito de devoluciones, punto 4: a quién y cómo se avisa. Nunca lanza.</summary>
    public interface IAvisosEntregaTrasDevolucion
    {
        /// <summary>Campana de Nesto (buzón) y push de NestoApp a cada persona (sin repetir).</summary>
        Task AvisarPersonasAsync(IEnumerable<string> usuarios, NotificacionPushDTO notificacion);
        /// <summary>Correo urgente (prioridad alta) a administración@ con copia a Logística y campana a los del grupo Administración.</summary>
        Task AvisarAdministracionAsync(EnviosAgencia envio, NotificacionPushDTO notificacion, MailMessage correo);
    }

    /// <summary>
    /// Circuito de devoluciones, punto 4: con el mismo mecanismo que el aviso del reenvío anulado (campana con GuardarEnBuzonDeUsuario) y
    /// la push de NestoApp de «ha vuelto» (EnviarAUsuario). La urgencia de Administración es correo con prioridad alta y «URGENTE» en el
    /// título: no es una urgente de la ventana roja (NestoAPI#775), que exige algo que contestar y su comprobador.
    /// </summary>
    public class AvisosEntregaTrasDevolucion : IAvisosEntregaTrasDevolucion
    {
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly Func<IServicioNotificacionesPush> notificaciones;
        private readonly Func<IServicioCorreoElectronico> correo;
        private readonly Func<string, List<string>> miembros;

        public AvisosEntregaTrasDevolucion() : this(null, null, null)
        {
        }

        internal AvisosEntregaTrasDevolucion(Func<IServicioNotificacionesPush> notificaciones, Func<IServicioCorreoElectronico> correo, Func<string, List<string>> miembros)
        {
            this.notificaciones = notificaciones ?? (() => new ServicioNotificacionesPush());
            this.correo = correo ?? (() => new ServicioCorreoElectronico());
            this.miembros = miembros ?? MiembrosGrupoDominio.Leer;
        }

        /// <summary>Con dominio para la campana (la de quien ya lo trae, tal cual) y sin repetir.</summary>
        internal static List<string> ConDominio(IEnumerable<string> usuarios)
            => (usuarios ?? Enumerable.Empty<string>())
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u) && !u.StartsWith("(", StringComparison.Ordinal) && u != ReenvioEntregadoPorLaAgencia.USUARIO)
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        public async Task AvisarPersonasAsync(IEnumerable<string> usuarios, NotificacionPushDTO notificacion)
        {
            List<string> destinatarios = ConDominio(usuarios);
            if (destinatarios.Count == 0 || notificacion == null)
            {
                return;
            }
            IServicioNotificacionesPush push = notificaciones();
            foreach (string usuario in destinatarios)
            {
                await Seguro(() => push.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion)).ConfigureAwait(false);
                await Seguro(() => push.EnviarAUsuario(ServicioRecogidasSolicitadas.SinDominio(usuario), Constantes.Aplicaciones.NESTO_APP, notificacion))
                    .ConfigureAwait(false);
            }
        }

        public async Task AvisarAdministracionAsync(EnviosAgencia envio, NotificacionPushDTO notificacion, MailMessage mail)
        {
            if (mail != null)
            {
                await Seguro(() => Task.FromResult(correo().EnviarCorreoSMTP(mail))).ConfigureAwait(false);
            }
            if (notificacion == null)
            {
                return;
            }
            IServicioNotificacionesPush push = notificaciones();
            foreach (string usuario in ConDominio(miembros(Constantes.GruposSeguridad.ADMINISTRACION)))
            {
                await Seguro(() => push.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion)).ConfigureAwait(false);
            }
        }

        private static async Task Seguro(Func<Task> paso)
        {
            try
            {
                await paso().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"[Circuito de devoluciones] No se ha podido avisar de un envío entregado tras darlo por devuelto: {ex.Message}", ex));
                }
                catch
                {
                    // nunca romper el seguimiento
                }
            }
        }
    }
}
