using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>Sugerencia 1777: PUT api/Eventos/Inscripciones/{id}/FormaPago.</summary>
    public class CambiarFormaPagoInscripcionDTO
    {
        /// <summary>Tarjeta, Transferencia o Efectivo (las de inscribir).</summary>
        public string FormaPago { get; set; }
        /// <summary>Solo con Tarjeta: genera un enlace de pago nuevo por la señal de su modalidad. Por defecto, no.</summary>
        public bool GenerarEnlacePago { get; set; }
        /// <summary>Opcional: si viene, ServicioPagos manda el enlace nuevo por correo al cliente.</summary>
        public string Correo { get; set; }
        /// <summary>True: no cambia nada y dice en Avisos lo que pasaría.</summary>
        public bool Ensayo { get; set; }
    }

    /// <summary>Lo que ha decidido <see cref="ReglaCambiarFormaPagoInscripcion.Decidir"/>.</summary>
    public class DecisionCambiarFormaPago
    {
        /// <summary>No se puede: lo que se contesta (400 o 409) y nada cambia. Null si se puede.</summary>
        public NestoBusinessException Error { get; set; }
        public bool CambiaForma { get; set; }
        public bool AnulaEnlace { get; set; }
        public bool GeneraEnlace { get; set; }
        public bool SinCambios => Error == null && !CambiaForma && !GeneraEnlace;
    }

    /// <summary>
    /// Sugerencia 1777 (Lidia; decisión de Carlos 23/12/26): la forma de pago de una inscripción se puede cambiar MIENTRAS NO ESTÉ PAGADA,
    /// anulando su enlace de pago si lo tiene. Reglas puras.
    /// </summary>
    public static class ReglaCambiarFormaPagoInscripcion
    {
        public const string ERROR_YA_PAGADA = "INSCRIPCION_YA_PAGADA";
        public const string ERROR_ENLACE_COMPARTIDO = "ENLACE_PAGO_COMPARTIDO";
        public const string MENSAJE_YA_PAGADA = "La inscripción ya está pagada: su forma de pago no se puede cambiar.";
        public const string AVISO_SIN_CAMBIOS = "Ya tenía esa forma de pago.";
        /// <summary>Modificaciones.Tabla del rastro del cambio.</summary>
        public const string TABLA_MODIFICACIONES = "InscripcionFormaPago";

        private static readonly CultureInfo es = new CultureInfo("es-ES");

        /// <param name="gratuita">La inscripción o el evento son gratuitos.</param>
        /// <param name="formaActual">La guardada (null: no se dijo).</param>
        /// <param name="importe">La señal de su modalidad (sin importe no hay enlace que generar).</param>
        /// <param name="enlace">Lo leído de su enlace (<see cref="ReglaAnularEnlaceInscripcion.Decidir"/>).</param>
        /// <param name="enlaceSePuedePagar">Algún PagoTPV de su cadena sigue pendiente.</param>
        public static DecisionCambiarFormaPago Decidir(EstadoInscripcionEvento estado, bool gratuita, string formaActual, FormaPagoInscripcionEvento formaNueva,
            bool generarEnlace, decimal importe, DecisionEnlaceAlAnularInscripcion enlace, int? pagoTPVId, bool enlaceSePuedePagar)
        {
            NestoBusinessException error = ErrorPorEstado(estado, gratuita);
            if (error != null)
            {
                return new DecisionCambiarFormaPago { Error = error };
            }
            bool misma = ReglasInscripcionEvento.FormaPago(formaActual) == formaNueva;
            bool genera = generarEnlace && formaNueva == FormaPagoInscripcionEvento.Tarjeta && importe > 0;
            if (misma && (!genera || enlaceSePuedePagar))
            {
                return new DecisionCambiarFormaPago();
            }
            if (enlace.Cobrado)
            {
                return new DecisionCambiarFormaPago { Error = EnlacePagado(pagoTPVId ?? 0) };
            }
            if (enlace.Resultado == ResultadoEnlaceAlAnularInscripcion.Compartido)
            {
                return new DecisionCambiarFormaPago { Error = EnlaceCompartido(enlace.CompartidoCon) };
            }
            return new DecisionCambiarFormaPago { CambiaForma = !misma, AnulaEnlace = enlace.AAnular.Any(), GeneraEnlace = genera };
        }

        /// <summary>Null si está Reservada y es de pago; si no, por qué no se puede (de usted).</summary>
        public static NestoBusinessException ErrorPorEstado(EstadoInscripcionEvento estado, bool gratuita)
        {
            if (estado == EstadoInscripcionEvento.Reservada && !gratuita)
            {
                return null;
            }
            if (estado == EstadoInscripcionEvento.Anulada || estado == EstadoInscripcionEvento.Caducada)
            {
                return new NestoBusinessException($"La inscripción está {ReglasInscripcionEvento.Texto(estado).ToLowerInvariant()}: solo se puede cambiar " +
                    "la forma de pago de una inscripción reservada sin pagar.");
            }
            if (gratuita || estado == EstadoInscripcionEvento.Inscrita)
            {
                return new NestoBusinessException("La inscripción es gratuita: no tiene forma de pago que cambiar.");
            }
            return Conflicto(MENSAJE_YA_PAGADA, ERROR_YA_PAGADA);
        }

        public static NestoBusinessException EnlacePagado(int pagoTPVId) =>
            Conflicto($"El enlace de pago {pagoTPVId} de esta inscripción acaba de cambiar (puede que lo hayan pagado): no se ha cambiado nada, " +
                "ni la forma de pago ni el enlace. Vuelva a cargar las inscripciones.", ReglaAnularEnlaceInscripcion.ERROR_ENLACE_PAGADO);

        public static NestoBusinessException EnlaceCompartido(IReadOnlyCollection<int> otras) =>
            Conflicto($"Esta inscripción se paga con un enlace compartido con {(otras.Count == 1 ? "la inscripción" : "las inscripciones")} " +
                $"{string.Join(", ", otras)}: no se puede cambiar su forma de pago por separado.", ERROR_ENLACE_COMPARTIDO);

        private static NestoBusinessException Conflicto(string mensaje, string codigo) =>
            new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo }) { StatusCode = HttpStatusCode.Conflict };

        /// <summary>
        /// El enlace guardado en la inscripción es el que vale para pagarla: lo tiene y no ha pasado a transferencia o efectivo (el PagoTPVId se
        /// conserva al cambiar, para reconocer un cobro de quien ya tenía abierta la página de Redsys).
        /// </summary>
        public static bool PagaConEnlace(EventoInscripcion inscripcion)
        {
            FormaPagoInscripcionEvento? forma = ReglasInscripcionEvento.FormaPago(inscripcion?.FormaPago);
            return inscripcion?.PagoTPVId != null && (forma == null || forma == FormaPagoInscripcionEvento.Tarjeta);
        }

        /// <summary>El motivo que queda en Modificaciones (Tabla PagosTPV) del enlace anulado.</summary>
        public static string Motivo(EventoInscripcion inscripcion, Evento evento) =>
            $"Cambiada la forma de pago de la inscripción {inscripcion.Id} del evento {inscripcion.EventoId} «{evento?.Titulo?.Trim()}» " +
            $"(cliente {inscripcion.Cliente?.Trim()}/{inscripcion.Contacto?.Trim()})";

        /// <summary>Lo que ha pasado (o, en un ensayo, lo que pasaría) con la forma de pago y el enlace que tenía.</summary>
        public static List<string> Avisos(DecisionCambiarFormaPago decision, FormaPagoInscripcionEvento forma, decimal importeEnlace, bool ensayo)
        {
            var avisos = new List<string>();
            if (!decision.CambiaForma)
            {
                avisos.Add(AVISO_SIN_CAMBIOS);
                return avisos;
            }
            string nueva = Texto(forma);
            string frase = ensayo ? $"La inscripción pasará a {nueva}" : $"La inscripción ha pasado a {nueva}";
            avisos.Add(decision.AnulaEnlace
                ? string.Format(es, "{0} y {1} su enlace de pago de {2:N2} €: el cliente ya no {3} pagarlo.", frase, ensayo ? "se anulará" : "se ha anulado",
                    importeEnlace, ensayo ? "podrá" : "puede")
                : frase + ".");
            return avisos;
        }

        public static string AvisoEnlaceNuevo(decimal importe, bool ensayo) =>
            string.Format(es, ensayo ? "Se generará un enlace de pago nuevo de {0:N2} €." : "Se ha generado un enlace de pago nuevo de {0:N2} €.", importe);

        public static string AvisoEnlaceNoGenerado(bool formaCambiada, string motivo) =>
            "No se ha podido generar el enlace de pago" + (string.IsNullOrWhiteSpace(motivo) ? "" : $" ({motivo.Trim().TrimEnd('.')})") +
            (formaCambiada ? ", pero la forma de pago sí ha cambiado" : "") + ". Vuelva a intentarlo más tarde.";

        public static string Texto(FormaPagoInscripcionEvento forma) => forma.ToString().ToLowerInvariant();
    }

    public partial class ServicioInscripcionesEventos
    {
        /// <summary>
        /// Sugerencia 1777: (inscripción) → su estado, bloqueando la fila hasta el final de la transacción, para no cambiar la forma de pago
        /// de una que se está cobrando en Cajas. Los tests lo sustituyen.
        /// </summary>
        internal Func<int, Task<string>> LeerEstadoBloqueando { get; set; }

        private async Task<string> LeerEstadoBloqueandoSql(int id) =>
            (await db.Database.SqlQuery<string>(RepositorioCobroSenalCaja.SQL_ESTADO, new SqlParameter("@p0", id)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        /// <summary>
        /// Sugerencia 1777: cambia la forma de pago de una inscripción sin pagar. En UNA transacción: el enlace pendiente anulado (con su
        /// rastro), la forma de pago y el rastro del cambio. El enlace nuevo (llama a fuera) se genera DESPUÉS de confirmar: si falla, el
        /// cambio queda hecho y se dice en Avisos. El último día para pagar no cambia.
        /// </summary>
        public async Task<InscripcionEventoDTO> CambiarFormaPago(int id, CambiarFormaPagoInscripcionDTO peticion, IPrincipal usuario)
        {
            if (PermisosEventos.ClienteDelToken(usuario) != null)
            {
                throw Prohibido("La forma de pago de la inscripción la cambia la tienda.");
            }
            FormaPagoInscripcionEvento forma = ReglasInscripcionEvento.FormaPago(peticion?.FormaPago)
                ?? throw new NestoBusinessException("La forma de pago tiene que ser Tarjeta, Transferencia o Efectivo.");
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);

            bool gratuita = ReglasModalidadEvento.DeInscripcion(inscripcion) == ModalidadInscripcionEvento.Gratuita || ReglasModalidadEvento.EsGratuito(evento);
            decimal importe = ReglasModalidadEvento.ImporteDe(inscripcion, evento);
            (DecisionEnlaceAlAnularInscripcion enlace, Dictionary<int, Pagos.EnlaceAAnular> datosEnlaces) = await LeerEnlaceDeLaInscripcion(inscripcion).ConfigureAwait(false);
            DecisionCambiarFormaPago decision = ReglaCambiarFormaPagoInscripcion.Decidir(EstadoDe(inscripcion), gratuita, inscripcion.FormaPago, forma,
                peticion.GenerarEnlacePago, importe, enlace, inscripcion.PagoTPVId,
                datosEnlaces.Values.Any(e => ReglasPasoAGratuitoEvento.SeAnula(new EnlacePagoInscripcionLeido { Tipo = e.Tipo, Estado = e.Estado })));
            if (decision.Error != null)
            {
                throw decision.Error;
            }

            string usuarioAuditoria = UsuarioDe(usuario);
            if (decision.CambiaForma && !peticion.Ensayo)
            {
                await EnTransaccion($"Cambiar la forma de pago de la inscripción {id}", async () =>
                {
                    // Bloquea la inscripción (como el cobro en Cajas, y en el mismo orden) y comprueba que sigue sin pagar
                    EstadoInscripcionEvento ahora = ReglasInscripcionEvento.Estado(await LeerEstadoBloqueando(id).ConfigureAwait(false)) ?? EstadoInscripcionEvento.Anulada;
                    NestoBusinessException error = ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(ahora, false);
                    if (error != null)
                    {
                        throw error;
                    }
                    await AnularEnlacesConRastro(enlace, datosEnlaces, ReglaCambiarFormaPagoInscripcion.Motivo(inscripcion, evento), usuarioAuditoria,
                        () => ReglaCambiarFormaPagoInscripcion.EnlacePagado(inscripcion.PagoTPVId ?? 0)).ConfigureAwait(false);
                    await ApuntarModificacion(ReglaCambiarFormaPagoInscripcion.TABLA_MODIFICACIONES,
                        $"{id}: {Limpiar(inscripcion.FormaPago) ?? "(sin indicar)"}", forma.ToString(), usuarioAuditoria).ConfigureAwait(false);
                    inscripcion.FormaPago = forma.ToString();
                    inscripcion.Usuario = usuarioAuditoria;
                    inscripcion.FechaModificacion = reloj();
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }).ConfigureAwait(false);
            }

            List<string> avisos = decision.CambiaForma || decision.SinCambios
                ? ReglaCambiarFormaPagoInscripcion.Avisos(decision, forma, enlace.Importe, peticion.Ensayo)
                : new List<string>();
            string urlPago = null;
            if (decision.GeneraEnlace && peticion.Ensayo)
            {
                avisos.Add(ReglaCambiarFormaPagoInscripcion.AvisoEnlaceNuevo(importe, true));
            }
            else if (decision.GeneraEnlace)
            {
                urlPago = await GenerarEnlaceTrasCambiar(inscripcion, evento, importe, peticion.Correo, decision.CambiaForma, usuario, avisos).ConfigureAwait(false);
            }

            InscripcionEventoDTO dto = await CompletarSinFallar(inscripcion, evento).ConfigureAwait(false);
            dto.Avisos = avisos;
            if (urlPago != null)
            {
                dto.UrlPago = urlPago;
                dto.ImporteEnlacePago = importe;
            }
            dto.ResultadoEnlacePago = decision.SinCambios ? (ResultadoEnlaceAlAnularInscripcion?)null : enlace.Resultado;
            return dto;
        }

        /// <summary>La inscripción como sale en la lista. El cambio ya está hecho: si algo de la ficha no se puede leer, sale sin ello.</summary>
        private async Task<InscripcionEventoDTO> CompletarSinFallar(EventoInscripcion inscripcion, Evento evento)
        {
            try
            {
                return (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false)).Single();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos, sugerencia 1777] No se han podido leer los datos de la ficha de la inscripción {inscripcion.Id}: {ex.Message}", ex));
                return Componer(inscripcion, evento, null);
            }
        }

        /// <summary>El enlace nuevo, con el cambio ya confirmado: nunca lanza (lo que falle, a ELMAH y en los avisos). Devuelve su página.</summary>
        private async Task<string> GenerarEnlaceTrasCambiar(EventoInscripcion inscripcion, Evento evento, decimal importe, string correo, bool formaCambiada,
            IPrincipal usuario, List<string> avisos)
        {
            RespuestaIniciarPago enlace;
            try
            {
                Cliente ficha = await LeerFichaCliente(EmpresaOPorDefecto(inscripcion.Empresa), Limpiar(inscripcion.Cliente), Limpiar(inscripcion.Contacto)).ConfigureAwait(false);
                enlace = await IniciarEnlacePago(inscripcion, evento, ficha, importe, correo, usuario).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos, sugerencia 1777] No se ha podido generar el enlace de pago de la inscripción {inscripcion.Id}: {ex.Message}", ex));
                avisos.Add(ReglaCambiarFormaPagoInscripcion.AvisoEnlaceNoGenerado(formaCambiada, (ex as NestoBusinessException)?.Message));
                return null;
            }
            try
            {
                inscripcion.PagoTPVId = enlace.IdPago;
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // El enlace existe (y quizá ya va por correo), pero su cobro no marcaría la inscripción: que lo vean
                ElmahHelper.Log(new Exception($"[Eventos, sugerencia 1777] El enlace de pago {enlace.IdPago} de la inscripción {inscripcion.Id} se ha generado, " +
                    $"pero no se ha podido guardar en ella: anúlelo o apúntelo a mano. {ex.Message}", ex));
                avisos.Add($"Se ha generado el enlace de pago {enlace.IdPago}, pero no se ha podido guardar en la inscripción: no lo use y avise a Informática.");
                return null;
            }
            avisos.Add(ReglaCambiarFormaPagoInscripcion.AvisoEnlaceNuevo(importe, false));
            return enlace.UrlPaginaPago;
        }
    }
}
