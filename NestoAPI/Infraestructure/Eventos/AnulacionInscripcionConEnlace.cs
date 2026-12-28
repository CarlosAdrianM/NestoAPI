using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>Carlos 16/12/26: qué ha pasado con el enlace de pago al anular la inscripción con DELETE …?anularEnlace=true.</summary>
    public enum ResultadoEnlaceAlAnularInscripcion
    {
        /// <summary>La inscripción no tenía enlace de pago.</summary>
        SinEnlace,
        /// <summary>El enlace (y los reintentos pendientes de su cadena) se han anulado: el cliente ya no puede pagarlo.</summary>
        Anulado,
        /// <summary>El enlace lo usan otras inscripciones sin anular (pedido de cursos, NestoAPI#691): NO se ha anulado.</summary>
        Compartido,
        /// <summary>El enlace ya no estaba pendiente (denegado, anulado o devuelto): no hacía falta anularlo.</summary>
        NoPendiente
    }

    /// <summary>Lo que ha decidido <see cref="ReglaAnularEnlaceInscripcion.Decidir"/>.</summary>
    public class DecisionEnlaceAlAnularInscripcion
    {
        public ResultadoEnlaceAlAnularInscripcion Resultado { get; set; }
        /// <summary>Algún PagoTPV de la cadena está cobrado (Autorizado): 409 y no se cambia nada.</summary>
        public bool Cobrado { get; set; }
        /// <summary>Los PagosTPV que hay que anular (pendientes y de TPV virtual), con su empresa.</summary>
        public List<EnlacePagoInscripcionLeido> AAnular { get; } = new List<EnlacePagoInscripcionLeido>();
        /// <summary>Las otras inscripciones sin anular que usan el mismo enlace.</summary>
        public List<int> CompartidoCon { get; } = new List<int>();
        /// <summary>El importe del enlace (el del original de la cadena).</summary>
        public decimal Importe { get; set; }
        /// <summary>El estado del enlace cuando no estaba pendiente (para la frase).</summary>
        public string EstadoEnlace { get; set; }
    }

    /// <summary>
    /// Carlos 16/12/26 («que se anule, pero preguntando primero al usuario»): al anular una inscripción sin pagar, también su enlace de pago,
    /// para que la clienta no pague un enlace de una inscripción anulada (caso real: dos enlaces hechos con el precio viejo). Reglas puras;
    /// el UPDATE es el de siempre (<see cref="AnulacionEnlacesPago"/>), el mismo que el paso a gratuito (Novedades 1233) y «Anular enlace».
    /// </summary>
    public static class ReglaAnularEnlaceInscripcion
    {
        public const string ERROR_ENLACE_PAGADO = "ENLACE_PAGO_PAGADO";
        public const string MENSAJE_YA_PAGADA = "La inscripción ya está pagada: no se ha anulado nada (ni la inscripción ni el enlace de pago). " +
            "Vuelva a cargar las inscripciones.";

        private static readonly CultureInfo es = new CultureInfo("es-ES");

        /// <param name="pagoTPVId">El enlace de la inscripción (el original de la cadena).</param>
        /// <param name="cadena">Los PagosTPV de su cadena (el original y sus reintentos).</param>
        /// <param name="otrasDelEnlace">Las OTRAS inscripciones con ese PagoTPVId: Id → estado.</param>
        public static DecisionEnlaceAlAnularInscripcion Decidir(int? pagoTPVId, IEnumerable<EnlacePagoInscripcionLeido> cadena,
            IEnumerable<KeyValuePair<int, string>> otrasDelEnlace)
        {
            var decision = new DecisionEnlaceAlAnularInscripcion();
            List<EnlacePagoInscripcionLeido> pagos = (cadena ?? Enumerable.Empty<EnlacePagoInscripcionLeido>()).ToList();
            if (!pagoTPVId.HasValue || !pagos.Any())
            {
                decision.Resultado = ResultadoEnlaceAlAnularInscripcion.SinEnlace;
                return decision;
            }
            EnlacePagoInscripcionLeido original = pagos.FirstOrDefault(p => p.Id == pagoTPVId.Value) ?? pagos.First();
            decision.Importe = original.Importe;
            decision.EstadoEnlace = original.Estado?.Trim();
            // Cobrado entre medias (Redsys ya lo ha autorizado y la inscripción aún no se ha enterado): no se toca nada.
            decision.Cobrado = pagos.Any(p => string.Equals(p.Estado?.Trim(), Constantes.EstadosPagoTPV.AUTORIZADO, StringComparison.OrdinalIgnoreCase));
            decision.CompartidoCon.AddRange(CompartidoCon(otrasDelEnlace));
            if (decision.CompartidoCon.Any())
            {
                decision.Resultado = ResultadoEnlaceAlAnularInscripcion.Compartido;
                return decision;
            }
            decision.AAnular.AddRange(pagos.Where(ReglasPasoAGratuitoEvento.SeAnula).OrderBy(p => p.Id));
            decision.Resultado = decision.AAnular.Any() ? ResultadoEnlaceAlAnularInscripcion.Anulado : ResultadoEnlaceAlAnularInscripcion.NoPendiente;
            return decision;
        }

        /// <summary>
        /// De las OTRAS inscripciones con el mismo enlace (Id → estado), las que no están anuladas: con alguna, el enlace es compartido y no se
        /// anula (una caducada o una gratuita también cuentan: ante la duda, el enlace se deja y lo decide Administración).
        /// </summary>
        public static List<int> CompartidoCon(IEnumerable<KeyValuePair<int, string>> otrasDelEnlace) =>
            (otrasDelEnlace ?? Enumerable.Empty<KeyValuePair<int, string>>())
                .Where(o => (ReglasInscripcionEvento.Estado(o.Value) ?? EstadoInscripcionEvento.Anulada) != EstadoInscripcionEvento.Anulada)
                .Select(o => o.Key).Distinct().OrderBy(i => i).ToList();

        /// <summary>El 409 cuando el enlace acaba de pagarse (antes de tocar nada o porque el UPDATE no lo encontró pendiente).</summary>
        public static NestoBusinessException EnlacePagado(int pagoTPVId) =>
            new NestoBusinessException($"El enlace de pago {pagoTPVId} de esta inscripción acaba de cambiar (puede que lo hayan pagado): no se ha " +
                "anulado nada, ni la inscripción ni el enlace. Vuelva a cargar las inscripciones.", new ErrorContext { ErrorCode = ERROR_ENLACE_PAGADO })
            { StatusCode = HttpStatusCode.Conflict };

        /// <summary>La frase para el usuario (va en Avisos).</summary>
        public static string Mensaje(DecisionEnlaceAlAnularInscripcion decision)
        {
            switch (decision.Resultado)
            {
                case ResultadoEnlaceAlAnularInscripcion.Anulado:
                    return string.Format(es, "Se han anulado la inscripción y su enlace de pago de {0:N2} €: el cliente ya no puede pagarlo.", decision.Importe);
                case ResultadoEnlaceAlAnularInscripcion.Compartido:
                    return string.Format(es, "Se ha anulado la inscripción, pero NO su enlace de pago de {0:N2} €: lo comparte con {1} {2} " +
                        "(pedido de cursos) y el cliente puede seguir pagándolo. Si hay que anularlo, pídaselo a Administración.", decision.Importe,
                        decision.CompartidoCon.Count == 1 ? "la inscripción" : "las inscripciones", string.Join(", ", decision.CompartidoCon));
                case ResultadoEnlaceAlAnularInscripcion.NoPendiente:
                    return $"Se ha anulado la inscripción. Su enlace de pago ya no estaba pendiente ({decision.EstadoEnlace}): no hacía falta anularlo.";
                default:
                    return "Se ha anulado la inscripción. No tenía enlace de pago.";
            }
        }

        /// <summary>La frase para la clienta que anula su reserva en la app: solo importa si el enlace sigue vivo por otros cursos.</summary>
        public static string MensajeParaLaClienta(DecisionEnlaceAlAnularInscripcion decision) =>
            decision.Resultado == ResultadoEnlaceAlAnularInscripcion.Compartido
                ? string.Format(es, "Su reserva está anulada. El enlace de pago que le enviamos, de {0:N2} €, incluye también otros cursos y sigue " +
                    "activo con ese importe: antes de pagarlo, llámenos y se lo cambiamos.", decision.Importe)
                : "Su reserva está anulada.";

        /// <summary>El motivo que queda en Modificaciones (Tabla PagosTPV) de cada enlace anulado.</summary>
        public static string Motivo(EventoInscripcion inscripcion, Evento evento) =>
            $"Anulada la inscripción {inscripcion.Id} del evento {inscripcion.EventoId} «{evento?.Titulo?.Trim()}» (cliente {inscripcion.Cliente?.Trim()}/{inscripcion.Contacto?.Trim()})";
    }

    public partial class ServicioInscripcionesEventos
    {
        /// <summary>
        /// 16/12/26: (empresa del enlace, ids) → los que ha anulado. Por defecto el UPDATE de <see cref="AnulacionEnlacesPago"/> sobre el MISMO
        /// contexto (y transacción) de la inscripción, como el paso a gratuito; los tests lo sustituyen.
        /// </summary>
        internal Func<string, List<int>, Task<List<int>>> AnularEnlacesPago { get; set; }

        /// <summary>
        /// (tabla, anterior, nuevo, usuario) → el rastro en Modificaciones, en la transacción del contexto. Por SQL y no con EF: en el EDMX
        /// Usuario es Computed, así que EF no lo manda y se quedaría en suser_sname(), la cuenta del servidor (visto el 28/12/26, sugerencia
        /// 1777; hasta entonces también al anular la inscripción con su enlace). Los tests lo sustituyen.
        /// </summary>
        internal Func<string, string, string, string, Task> ApuntarModificacion { get; set; }

        private Task ApuntarModificacionSql(string tabla, string anterior, string nuevo, string usuario) =>
            db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario)",
                new SqlParameter("@tabla", SqlDbType.NVarChar, 50) { Value = tabla },
                new SqlParameter("@anterior", SqlDbType.NVarChar, -1) { Value = (object)anterior ?? DBNull.Value },
                new SqlParameter("@nuevo", SqlDbType.NVarChar, -1) { Value = (object)nuevo ?? DBNull.Value },
                new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = usuario });

        /// <summary>16/12/26: (operación, trabajo) → todo o nada. Por defecto <see cref="UnidadDeTrabajo.TodoONadaAsync(DbContext, string, Func{IUnidadDeTrabajo, Task}, Func{Task{string}})"/>; los tests, directo.</summary>
        internal Func<string, Func<Task>, Task> EnTransaccion { get; set; }

        /// <summary>
        /// Carlos 16/12/26: anula la inscripción (ya comprobada: sin pagar y de quien la pide) y su enlace de pago, todo o nada.
        /// <list type="bullet">
        /// <item>Enlace cobrado (Autorizado) al leerlo o al anularlo: 409 <see cref="ReglaAnularEnlaceInscripcion.ERROR_ENLACE_PAGADO"/> y nada cambia.</item>
        /// <item>Compartido con otras inscripciones sin anular (NestoAPI#691): solo la inscripción, y se dice.</item>
        /// <item>Denegado, anulado o devuelto: solo la inscripción («no hacía falta»).</item>
        /// </list>
        /// Cada enlace anulado deja su rastro en Modificaciones (Tabla PagosTPV) con el usuario real, en la misma transacción.
        /// </summary>
        private async Task<InscripcionEventoDTO> AnularConEnlace(EventoInscripcion inscripcion, Evento evento, string usuario, bool esLaClienta)
        {
            (DecisionEnlaceAlAnularInscripcion decision, Dictionary<int, EnlaceAAnular> datosEnlaces) = await LeerEnlaceDeLaInscripcion(inscripcion).ConfigureAwait(false);
            if (decision.Cobrado)
            {
                throw ReglaAnularEnlaceInscripcion.EnlacePagado(inscripcion.PagoTPVId ?? 0);
            }

            await EnTransaccion($"Anular la inscripción {inscripcion.Id} y su enlace de pago", async () =>
            {
                await AnularEnlacesConRastro(decision, datosEnlaces, ReglaAnularEnlaceInscripcion.Motivo(inscripcion, evento), usuario,
                    () => ReglaAnularEnlaceInscripcion.EnlacePagado(inscripcion.PagoTPVId ?? 0)).ConfigureAwait(false);
                Cambiar(inscripcion, EstadoInscripcionEvento.Anulada, usuario);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);

            InscripcionEventoDTO dto = Componer(inscripcion, evento, null);
            dto.ResultadoEnlacePago = decision.Resultado;
            dto.Avisos = new List<string> { esLaClienta ? ReglaAnularEnlaceInscripcion.MensajeParaLaClienta(decision) : ReglaAnularEnlaceInscripcion.Mensaje(decision) };
            if (decision.Resultado == ResultadoEnlaceAlAnularInscripcion.Compartido)
            {
                dto.EnlacePagoCompartidoCon = decision.CompartidoCon.ToList();
            }
            return dto;
        }

        /// <summary>
        /// El enlace de pago de la inscripción (la cadena entera y con quién lo comparte) y lo que se haría con él. Lo usan anular la
        /// inscripción y cambiar su forma de pago (sugerencia 1777). Solo lee.
        /// </summary>
        private async Task<(DecisionEnlaceAlAnularInscripcion, Dictionary<int, EnlaceAAnular>)> LeerEnlaceDeLaInscripcion(EventoInscripcion inscripcion)
        {
            var datosEnlaces = new Dictionary<int, EnlaceAAnular>();
            if (!inscripcion.PagoTPVId.HasValue)
            {
                return (ReglaAnularEnlaceInscripcion.Decidir(null, null, null), datosEnlaces);
            }
            int raiz = inscripcion.PagoTPVId.Value;
            var leidos = await db.PagosTPV
                .Where(p => p.Id == raiz || p.PagoOriginalId == raiz)
                .Select(p => new { p.Id, p.Empresa, p.Tipo, p.Estado, p.Cliente, p.Importe, p.Descripcion, p.NumeroOrden })
                .ToListAsync().ConfigureAwait(false);
            foreach (var p in leidos)
            {
                datosEnlaces[p.Id] = new EnlaceAAnular
                {
                    Id = p.Id, Empresa = p.Empresa, Tipo = p.Tipo, Estado = p.Estado, Cliente = p.Cliente, Importe = p.Importe,
                    Descripcion = p.Descripcion, NumeroOrden = p.NumeroOrden
                };
            }
            int id = inscripcion.Id;
            var otras = (await db.EventosInscripciones
                .Where(i => i.PagoTPVId == raiz && i.Id != id)
                .Select(i => new { i.Id, i.Estado })
                .ToListAsync().ConfigureAwait(false))
                .Select(o => new KeyValuePair<int, string>(o.Id, o.Estado));
            DecisionEnlaceAlAnularInscripcion decision = ReglaAnularEnlaceInscripcion.Decidir(raiz, leidos.Select(p => new EnlacePagoInscripcionLeido
            {
                Id = p.Id, Raiz = raiz, Empresa = p.Empresa, Tipo = p.Tipo, Estado = p.Estado, Importe = p.Importe
            }), otras);
            return (decision, datosEnlaces);
        }

        /// <summary>
        /// DENTRO de la transacción: anula con EL UPDATE de <see cref="AnulacionEnlacesPago"/> los enlaces de la decisión y apunta el rastro de
        /// cada uno (Modificaciones, Tabla PagosTPV). Si alguno ya no estaba pendiente (lo han pagado entre medias), lanza
        /// <paramref name="siYaNoEstaPendiente"/> y se deshace todo.
        /// </summary>
        private async Task AnularEnlacesConRastro(DecisionEnlaceAlAnularInscripcion decision, Dictionary<int, EnlaceAAnular> datosEnlaces, string motivo,
            string usuario, Func<NestoBusinessException> siYaNoEstaPendiente)
        {
            var anulados = new List<int>();
            foreach (IGrouping<string, EnlacePagoInscripcionLeido> grupo in decision.AAnular.GroupBy(e => e.Empresa?.Trim()))
            {
                List<int> ids = grupo.Select(e => e.Id).ToList();
                List<int> hechos = await AnularEnlacesPago(grupo.Key, ids).ConfigureAwait(false) ?? new List<int>();
                if (ids.Except(hechos).Any())
                {
                    throw siYaNoEstaPendiente();
                }
                anulados.AddRange(hechos);
            }
            foreach (int anulado in anulados)
            {
                (string anterior, string nuevo) = AnulacionEnlacesPago.TextosModificacion(datosEnlaces[anulado], motivo);
                await ApuntarModificacion("PagosTPV", anterior, nuevo, usuario).ConfigureAwait(false);
            }
        }
    }
}
