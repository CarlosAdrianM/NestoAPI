using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Recibe solicitudes de alta como cliente desde TiendasNuevaVision (TiendasNuevaVision#14).
    /// Usuarios que todavía no son clientes (y por tanto no pueden hacer login) dejan sus datos
    /// y se envía un correo a la tienda online para contactarles.
    /// Quien ya es cliente (Carlos 10/12/26, caso de una clienta que pidió el alta sin probar a identificarse): si el correo ya está en
    /// una ficha viva, el correo a la tienda online lo dice arriba con el número de cliente, y a ese correo se le explica cómo entrar
    /// (una vez al día como mucho). La respuesta a la app es la misma en los dos casos: no dice si el correo es de un cliente.
    /// </summary>
    [RoutePrefix("api/SolicitudAltaCliente")]
    public class SolicitudAltaClienteController : ApiController
    {
        private readonly IServicioCorreoElectronico _servicioCorreo;

        private readonly IRepositorioAccesoApp _repositorioAcceso;

        /// <summary>El correo «ya es cliente» no se repite a la misma dirección en 24 horas (el endpoint es anónimo).</summary>
        internal static readonly LimitadorPeticiones AvisoYaEsCliente = new LimitadorPeticiones(1, TimeSpan.FromHours(24));

        internal const string ASUNTO_YA_ES_CLIENTE = "Ya es cliente de Nueva Visión: cómo entrar en la app";

        public SolicitudAltaClienteController() : this(new ServicioCorreoElectronico(), new RepositorioAccesoApp()) { }

        public SolicitudAltaClienteController(IServicioCorreoElectronico servicioCorreo) : this(servicioCorreo, null) { }

        public SolicitudAltaClienteController(IServicioCorreoElectronico servicioCorreo, IRepositorioAccesoApp repositorioAcceso)
        {
            _servicioCorreo = servicioCorreo;
            _repositorioAcceso = repositorioAcceso;
        }

        /// <summary>La línea que va arriba del correo a la tienda online cuando el correo ya está en alguna ficha viva (null si no).</summary>
        internal static string TextoYaEsCliente(IEnumerable<FichaAccesoApp> fichas)
        {
            List<string> clientes = (fichas ?? Enumerable.Empty<FichaAccesoApp>())
                .Where(f => !string.IsNullOrWhiteSpace(f?.Cliente)).Select(f => f.Cliente.Trim()).Distinct().ToList();
            return clientes.Count == 0
                ? null
                : clientes.Count == 1
                    ? $"YA ES CLIENTE (n.º {clientes[0]}): puede entrar en la app con este mismo correo. Se le ha enviado un correo explicándoselo."
                    : $"YA ES CLIENTE: este correo está en varias fichas (n.º {string.Join(", ", clientes)}). Puede entrar en la app con este correo y su NIF o CIF. Se le ha enviado un correo explicándoselo.";
        }

        internal static string CuerpoYaEsCliente()
            => "Estimado cliente:\n\n" +
               "Hemos recibido su solicitud de alta desde la app de Nueva Visión, pero este correo ya figura en su ficha de cliente, así que no necesita darse de alta.\n\n" +
               "Para entrar en la app, pulse «Identificarse» y escriba este mismo correo electrónico (y su NIF o CIF, si la app se lo pide). " +
               "Le enviaremos un código de 6 cifras a este correo: escríbalo en la app y ya estará dentro.\n\n" +
               "Si no consigue entrar, responda a este correo y le ayudamos.\n\n" +
               "Un saludo,\nNueva Visión";

        private async Task<List<FichaAccesoApp>> FichasDelCorreo(string email)
        {
            if (_repositorioAcceso == null)
            {
                return new List<FichaAccesoApp>();
            }
            try
            {
                return await _repositorioAcceso.FichasPorEmail(email) ?? new List<FichaAccesoApp>();
            }
            catch (Exception ex)
            {
                // Si la búsqueda falla, la solicitud sale como siempre
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(ex));
                return new List<FichaAccesoApp>();
            }
        }

        private void AvisarQueYaEsCliente(MailAddress cliente)
        {
            if (!AvisoYaEsCliente.Permitir(cliente.Address))
            {
                return;
            }
            try
            {
                using (MailMessage aviso = new MailMessage())
                {
                    aviso.From = new MailAddress(Constantes.Correos.TIENDA_ONLINE, "Nueva Visión");
                    aviso.To.Add(cliente);
                    aviso.Subject = ASUNTO_YA_ES_CLIENTE;
                    aviso.Body = CuerpoYaEsCliente();
                    _ = _servicioCorreo.EnviarCorreoSMTP(aviso);
                }
            }
            catch (Exception ex)
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(ex));
            }
        }

        [HttpPost]
        [Route("")]
        // AllowAnonymous a propósito: la solicitud la envían usuarios que aún no son
        // clientes y no tienen forma de autenticarse
        [AllowAnonymous]
        public async Task<IHttpActionResult> Post([FromBody] SolicitudAltaClienteDTO solicitud)
        {
            if (solicitud == null || string.IsNullOrWhiteSpace(solicitud.Email))
            {
                return BadRequest("El correo electrónico es obligatorio");
            }

            MailAddress remitente;
            try
            {
                // Valida de paso el formato del email que nos han dado
                remitente = new MailAddress(solicitud.Email.Trim());
            }
            catch (FormatException)
            {
                return BadRequest("El correo electrónico no tiene un formato válido");
            }

            string yaEsCliente = TextoYaEsCliente(await FichasDelCorreo(remitente.Address));

            StringBuilder cuerpo = new StringBuilder();
            if (yaEsCliente != null)
            {
                _ = cuerpo.AppendLine(yaEsCliente);
                _ = cuerpo.AppendLine();
            }
            _ = cuerpo.AppendLine("Solicitud de alta como cliente desde la app Tiendas Nueva Visión:");
            _ = cuerpo.AppendLine();
            _ = cuerpo.AppendLine($"Email: {remitente.Address}");
            _ = cuerpo.AppendLine($"Teléfono: {solicitud.Telefono?.Trim()}");
            _ = cuerpo.AppendLine($"País: {solicitud.Pais?.Trim()}");
            _ = cuerpo.AppendLine($"Código postal: {solicitud.CodigoPostal?.Trim()}");
            _ = cuerpo.AppendLine($"Comentarios: {solicitud.Comentarios?.Trim()}");

            using (MailMessage mail = new MailMessage())
            {
                mail.From = new MailAddress("nesto@nuevavision.es", "Tiendas Nueva Visión");
                mail.To.Add(Constantes.Correos.TIENDA_ONLINE);
                mail.ReplyToList.Add(remitente);
                mail.Subject = $"Solicitud de alta como cliente: {remitente.Address}";
                mail.Body = cuerpo.ToString();

                bool enviado = _servicioCorreo.EnviarCorreoSMTP(mail);
                if (enviado && yaEsCliente != null)
                {
                    AvisarQueYaEsCliente(remitente);
                }
                return enviado
                    ? (IHttpActionResult)Ok()
                    : InternalServerError(new Exception("No se pudo enviar la solicitud"));
            }
        }
    }
}
