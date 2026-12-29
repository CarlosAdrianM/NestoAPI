using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>
    /// NestoAPI#614: POST api/Eventos/CursoTienda. Nesto (CanalesExternos) ha importado de la tienda PrestaShop un pedido con la
    /// referencia de un curso: en vez de facturarlo como un pedido normal, lo pasa aquí como pago de la inscripción.
    /// </summary>
    public class CursoTiendaDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>
        /// La referencia del curso comprado. Carlos (22/10/26): EVENTO{Id:00000} es la plaza reembolsable de ese evento y
        /// EVENTO{Id:00000}NR la no reembolsable; cualquier otra es un producto forzado (Evento.ProductoCurso, puede ser de varios
        /// eventos) y la modalidad sale de lo pagado.
        /// </summary>
        public string Producto { get; set; }
        /// <summary>
        /// Opcional: el evento, cuando Nesto lo sabe. Con un producto forzado compartido por varios eventos, decide cuál; si no
        /// viene, el de la inscripción pendiente del cliente o, si no tiene, el más cercano.
        /// </summary>
        public int? EventoId { get; set; }
        /// <summary>
        /// Opcional (Carlos, 22/10/26): la referencia de la combinación comprada. En la tienda, un curso con dos modalidades es un
        /// producto con dos combinaciones, «Con cupón de productos» (la referencia del producto de Nesto) y «Sin cupón» (la misma
        /// con NR). Si viene, manda sobre Producto para saber la modalidad.
        /// </summary>
        public string Combinacion { get; set; }
        /// <summary>Lo que ha cobrado la tienda por el curso. Si no coincide con la señal, el corte 2 no lo automatiza y avisa.</summary>
        public decimal Importe { get; set; }
        /// <summary>Fecha del pedido de la tienda. Si no viene, hoy.</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>El pedido de la tienda (id o referencia de PrestaShop), para los mensajes.</summary>
        public string ReferenciaTienda { get; set; }
        /// <summary>Opcional: Tarjeta (por defecto) o Transferencia.</summary>
        public string FormaPago { get; set; }
    }

    /// <summary>NestoAPI#611: POST api/Eventos/{id}/Inscripciones.</summary>
    public class InscribirEventoDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>Opcional: si no viene, el contacto principal del cliente.</summary>
        public string Contacto { get; set; }
        /// <summary>Nesto, NestoApp o Telefono (Teléfono). Con el token de un cliente de la tienda se ignora: TNV.</summary>
        public string Origen { get; set; }
        /// <summary>
        /// Opcional: cómo va a pagar (Tarjeta, Transferencia, Efectivo). Solo con Tarjeta (o sin decir nada) se genera el
        /// enlace de pago, y solo si <see cref="GenerarEnlacePago"/>.
        /// </summary>
        public string FormaPago { get; set; }
        /// <summary>Carlos (14/10/26): el enlace es opcional. Por defecto, sí.</summary>
        public bool GenerarEnlacePago { get; set; } = true;
        /// <summary>Opcional: si viene, ServicioPagos manda el enlace por correo al cliente.</summary>
        public string Correo { get; set; }
        /// <summary>
        /// NestoAPI#690: Reembolsable, NoReembolsable o Gratuita. Opcional: si no viene, Gratuita en un evento gratuito y, si
        /// no, Reembolsable (o NoReembolsable si el evento solo tiene esa). 400 si el evento no la ofrece.
        /// </summary>
        public string Modalidad { get; set; }
        /// <summary>
        /// NestoAPI#731: opcional, la persona que asiste (PersonasContactoClientes.Número de una persona del mismo cliente y
        /// contacto; GET api/Eventos/PersonasContacto). 400 si no es de esa ficha. Si no viene y se inscribe la propia clienta
        /// desde la tienda online, la persona cuyo correo es el de su usuario (si la hay).
        /// </summary>
        public string PersonaContacto { get; set; }
        /// <summary>
        /// NestoAPI#746: opcional, inscribir YA PAGADA (como «Marcar pagada»: quien mantiene el evento, Administración o
        /// Dirección; nunca la tienda online). Entra aunque el evento esté lleno; sin enlace de pago.
        /// </summary>
        public MarcarPagoInscripcionDTO Pago { get; set; }
        /// <summary>
        /// NestoAPI#811: opcional, cuántas personas vienen con esta inscripción (un centro que compra 2 kits trae a 2). Si no
        /// viene, 1. Mínimo 1. Ocupa esas plazas y, en un evento «gratuito por compra», pide una unidad comprada por asistente.
        /// </summary>
        public int? Asistentes { get; set; }
    }

    /// <summary>NestoAPI#690: POST api/Eventos/Inscripciones/{id}/ConfirmarAsistencia.</summary>
    public class ConfirmarAsistenciaDTO
    {
        /// <summary>Confirma («Confirmo asistencia») o NoPodraIr («No podré ir»).</summary>
        public string Respuesta { get; set; }
    }

    /// <summary>NestoAPI#690: la respuesta del cliente al recordatorio (o la que apunta la tienda). Null = sin contestar.</summary>
    public class AsistenciaConfirmadaDTO
    {
        [JsonConverter(typeof(StringEnumConverter))]
        public RespuestaAsistenciaEvento Respuesta { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        /// <summary>Cliente (desde la app o el enlace del correo) o Tienda.</summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public OrigenRespuestaAsistenciaEvento Origen { get; set; }
    }

    /// <summary>NestoAPI#690: lo que contesta el enlace del correo (para pintar la página).</summary>
    public class ResultadoAsistenciaEnlace
    {
        /// <summary>False si la clave no es de ninguna inscripción (404).</summary>
        public bool Existe { get; set; }
        /// <summary>Se ha apuntado la respuesta.</summary>
        public bool Apuntada { get; set; }
        public string Evento { get; set; }
        public DateTime FechaEvento { get; set; }
        public string HoraInicio { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Carlos (22/10/26): una reserva sin pagar a la que hay que avisar de que su plaza se libera.</summary>
    public class AvisoPagoInscripcion
    {
        public Evento Evento { get; set; }
        public EventoInscripcion Inscripcion { get; set; }
        /// <summary>El último día para pagar.</summary>
        public DateTime FechaLimite { get; set; }
        /// <summary>El día en que se libera la plaza si no se paga.</summary>
        public DateTime FechaLiberacion { get; set; }
        /// <summary>La página del enlace de pago, si lo tiene.</summary>
        public string UrlPago { get; set; }
        /// <summary>NestoAPI#887: los datos de la transferencia (los pone el job si paga por transferencia y hay cuenta). Null: «pídanoslos».</summary>
        public DatosTransferenciaInscripcionDTO DatosTransferencia { get; set; }
    }

    /// <summary>NestoAPI#611: POST api/Eventos/Inscripciones/{id}/Pago (marcar pagada a mano).</summary>
    public class MarcarPagoInscripcionDTO
    {
        /// <summary>Tarjeta, Transferencia o Efectivo.</summary>
        public string FormaPago { get; set; }
        /// <summary>Lo que se ha cobrado. Si no viene, el importe de la señal del evento.</summary>
        public decimal? Importe { get; set; }
        /// <summary>Cuándo se cobró. Si no viene, ahora. No puede ser futura.</summary>
        public DateTime? Fecha { get; set; }
    }

    /// <summary>NestoAPI#611: POST api/Eventos/{id}/Asistencia. Los Id de las inscripciones que vinieron.</summary>
    public class AsistenciaEventoDTO
    {
        public List<int> Asistentes { get; set; } = new List<int>();
        /// <summary>
        /// NestoAPI#908: «confirmo» expreso para guardar la lista sin nadie marcado (todas las pagadas pierden el cupón). Sin él, 409
        /// <see cref="ReglasListaAsistencia.ERROR_SIN_ASISTENTES"/>.
        /// </summary>
        public bool Confirmar { get; set; }
    }

    /// <summary>NestoAPI#611: una inscripción con su evento y su cliente.</summary>
    public class InscripcionEventoDTO
    {
        public int Id { get; set; }
        public int EventoId { get; set; }
        public string Evento { get; set; }
        public DateTime FechaEvento { get; set; }
        public string Almacen { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        [JsonConverter(typeof(StringEnumConverter))]
        public OrigenInscripcionEvento Origen { get; set; }
        [JsonConverter(typeof(StringEnumConverter))]
        public EstadoInscripcionEvento Estado { get; set; }
        /// <summary>«Asistió», «No asistió»… (con tildes, para pintar).</summary>
        public string EstadoTexto { get; set; }
        /// <summary>Hasta ese día (incluido) se puede pagar. Null si entró ya pagada.</summary>
        public DateTime? FechaLimitePago { get; set; }
        /// <summary>Mientras está Reservada, la prevista; luego, la real. Null si no se dijo.</summary>
        public string FormaPago { get; set; }
        public decimal? ImportePagado { get; set; }
        public DateTime? FechaPago { get; set; }
        public string UsuarioPago { get; set; }
        /// <summary>El enlace de pago (PagosTPV.Id del primero; los reintentos cuelgan de él).</summary>
        public int? PagoTPVId { get; set; }
        /// <summary>
        /// La página del enlace de pago (https://api.nuevavision.es/pago/{token}), al crear y al leer, solo mientras se puede pagar:
        /// inscripción Reservada o Caducada con su PagoTPV pendiente (ni autorizado, ni anulado, ni devuelto). Si no, null.
        /// </summary>
        public string UrlPago { get; set; }
        /// <summary>
        /// Carlos 16/12/26 (aditivo): el importe del enlace de pago mientras se puede pagar (cuando sale <see cref="UrlPago"/>), para que
        /// Nesto pregunte «¿Anula también el enlace de 120,00 €?» al anular la inscripción. Solo en las listas de inscripciones; null en el resto.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public decimal? ImporteEnlacePago { get; set; }
        /// <summary>
        /// Carlos 16/12/26 (aditivo, NestoAPI#691): el enlace de pago que se puede pagar lo usan también estas otras inscripciones sin
        /// anular (pedido de cursos): al anular esta, el enlace NO se anula. Null si no lo comparte (o fuera de las listas).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<int> EnlacePagoCompartidoCon { get; set; }
        /// <summary>
        /// Carlos 16/12/26 (aditivo): solo en la respuesta de DELETE api/Eventos/Inscripciones/{id}?anularEnlace=true: qué ha pasado con el
        /// enlace de pago (<see cref="ResultadoEnlaceAlAnularInscripcion"/>: Anulado, Compartido, NoPendiente o SinEnlace). Null sin el parámetro.
        /// La frase para el usuario va en <see cref="Avisos"/>.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        [JsonConverter(typeof(StringEnumConverter))]
        public ResultadoEnlaceAlAnularInscripcion? ResultadoEnlacePago { get; set; }
        /// <summary>La señal (#591) cuando el dinero entra por transferencia.</summary>
        public int? EventoSenalId { get; set; }
        public string UsuarioCreacion { get; set; }
        public DateTime FechaCreacion { get; set; }
        /// <summary>NestoAPI#612: la facturación del curso (pedido, factura, liquidación). Null si no ha empezado.</summary>
        public FacturacionCursoDTO Facturacion { get; set; }

        /// <summary>
        /// Carlos 02/12/26: el curso ya se ha pasado a cupón con IVA (POST api/Eventos/Inscripciones/{id}/PasarCursoACupon): rectificativa
        /// del curso y factura del cupón en NV hechas. Solo en las listas de inscripciones (del evento y del cliente).
        /// </summary>
        public bool CursoPasadoACupon { get; set; }
        /// <summary>Carlos 02/12/26: la rectificativa del curso (RC…) si ya se pasó a cupón. Null si no.</summary>
        public string FacturaRectificativaCursoACupon { get; set; }
        /// <summary>Carlos 02/12/26: la factura del cupón en NV si ya se pasó a cupón. Null si no.</summary>
        public string FacturaCuponCursoACupon { get; set; }
        /// <summary>
        /// Carlos 02/12/26: quien pregunta puede pasar el curso a cupón y la inscripción lo admite (curso facturado, con cupón en el
        /// estado que sea —usado, sin usar, caducado o anulado, Carlos 02/12/26—, factura sin corregir, sin hacer). Para que Nesto pinte el botón. El POST lo vuelve a comprobar todo.
        /// </summary>
        public bool PuedePasarCursoACupon { get; set; }

        /// <summary>NestoAPI#690: Reembolsable, NoReembolsable o Gratuita (las de antes, Reembolsable).</summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public ModalidadInscripcionEvento Modalidad { get; set; }
        /// <summary>NestoAPI#690: lo que se cobra por esta inscripción según su modalidad (0 si es gratuita).</summary>
        public decimal ImporteSenal { get; set; }
        /// <summary>NestoAPI#690: al confirmar el pago se emite cupón (solo Reembolsable).</summary>
        public bool ConCupon { get; set; }
        /// <summary>NestoAPI#690: «Confirmo asistencia» / «No podré ir», cuándo y quién. Null = todavía no ha contestado.</summary>
        public AsistenciaConfirmadaDTO AsistenciaConfirmada { get; set; }
        /// <summary>NestoAPI#690: Pendiente, Confirmada, NoPodraIr, Asistio o NoAsistio (la lista pasada manda).</summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public EstadoAsistenciaEvento EstadoAsistencia { get; set; }
        /// <summary>NestoAPI#690: «Pendiente», «Confirmada», «No podrá ir», «Asistió», «No asistió».</summary>
        public string EstadoAsistenciaTexto { get; set; }
        /// <summary>NestoAPI#690: cuándo salió el recordatorio (null = todavía no).</summary>
        public DateTime? RecordatorioEnviado { get; set; }
        /// <summary>
        /// NestoAPI#690: la base imponible de los pedidos del cliente del día del evento en Reina o Alcobendas (sin
        /// presupuestos ni la línea del curso). Solo en la lista de inscritos del evento; null en el resto.
        /// </summary>
        public decimal? BaseImponibleDia { get; set; }
        /// <summary>
        /// Sugerencia 776: avisos (no errores) al inscribir desde la casa, p. ej. que a la ficha le falta el teléfono o el
        /// correo. Solo en la respuesta de POST api/Eventos/{id}/Inscripciones (vacía si no falta nada); null en el resto y
        /// cuando se inscribe la propia clienta desde la tienda online.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Avisos { get; set; }

        /// <summary>
        /// NestoAPI#918 (aditivo, 11/12/26): true solo en la respuesta de «Inscribir» cuando la clienta Platino ha reservado un curso de pago
        /// sin adelantar la señal (gratis y sin cupón; <see cref="Club.ReservaCursosClub"/>). Sin el interruptor nunca sale.
        /// </summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool ReservaClubPlatino { get; set; }

        /// <summary>
        /// NestoAPI#731: la persona que asiste (una persona de contacto del cliente, de la misma dirección). Null = sin indicar.
        /// Se pone al inscribir (InscribirEventoDTO.PersonaContacto) y se cambia con PUT api/Eventos/Inscripciones/{id}/PersonaContacto.
        /// </summary>
        public PersonaContactoEventoDTO PersonaContacto { get; set; }
        /// <summary>
        /// NestoAPI#731: solo lectura, de la ficha (no se guarda): el correo de la persona que asiste o, si no tiene, el de otra
        /// persona de contacto de la dirección o del cliente. Null si no hay ninguno.
        /// </summary>
        public string Correo { get; set; }
        /// <summary>NestoAPI#731: solo lectura, de la ficha del contacto (no se guarda): «Calle, CP Población (Provincia)».</summary>
        public string Direccion { get; set; }
        /// <summary>
        /// Sugerencia 1362 (fleco, 19/11/26): solo lectura, el teléfono de la ficha del cliente/contacto de la inscripción (Clientes.Teléfono,
        /// tal cual). Null si no tiene. Lo usa la hoja «Imprimir lista» de Nesto cuando no hay persona que asiste con teléfono.
        /// </summary>
        public string Telefono { get; set; }
        /// <summary>
        /// NestoAPI#732: en un evento «gratuito por compra», el pedido de venta que justifica la inscripción (el que tiene el
        /// producto requerido). Null en el resto. Si se borra ese pedido o se le quita la línea, la inscripción se anula.
        /// </summary>
        public int? PedidoJustificante { get; set; }
        /// <summary>
        /// NestoAPI#811: cuántas personas vienen con esta inscripción (ocupa esas plazas). 1 en las de antes y sin el script. Se
        /// pone al inscribir (InscribirEventoDTO.Asistentes) y se cambia con PUT api/Eventos/Inscripciones/{id}/Asistentes.
        /// La persona que asiste (<see cref="PersonaContacto"/>) es la principal; el resto cuentan como «+N».
        /// </summary>
        public int Asistentes { get; set; } = ReglasAsistentesEvento.POR_DEFECTO;
        /// <summary>
        /// NestoAPI#829 (Reina, sugerencia 1064): en un evento mixto, si viene «Presencial» u «Online». Null = sin indicar (y
        /// siempre en los eventos que no son mixtos, o sin el script). Se cambia con PUT api/Eventos/Inscripciones/{id}/FormaAsistencia.
        /// </summary>
        public string FormaAsistencia { get; set; }
        /// <summary>
        /// Nesto#619: los vendedores del cliente (el de estética del contacto y el de peluquería), como para inscribir
        /// (NestoAPI#741). Solo en la lista de inscritos del evento (GET api/Eventos/{id}/Inscripciones); null en el resto.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Vendedores { get; set; }
        /// <summary>
        /// Nesto#619 (sugerencia 1021 de Sancho): es de los clientes del usuario que pide la lista (su vendedor o, si es jefe de
        /// equipo, uno de su equipo), para el filtro «Solo mis clientes» de Nesto. Solo en la lista de inscritos del evento;
        /// null en el resto (o si no se ha podido calcular).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? EsDeMisClientes { get; set; }
    }

    /// <summary>
    /// NestoAPI#611: PUNTO DE ENGANCHE DEL CORTE 2 (#612). Se llama cada vez que una inscripción pasa a Pagada, venga el dinero
    /// por el enlace de pago (<see cref="ServicioInscripcionesEventos.RegistrarCobroEnlace"/>), por una transferencia o en
    /// efectivo (<see cref="ServicioInscripcionesEventos.MarcarPagada"/>) o por una señal sin inscripción previa
    /// (<see cref="ServicioInscripcionesEventos.InscribirDesdeTransferencia"/>). El corte 2 creará aquí el pedido del curso,
    /// la factura exenta, liquidará la señal, pasará la inscripción a Facturada y avisará (correo, push, nota en la ficha).
    /// Se llama con la inscripción ya guardada como Pagada; si lanza, la inscripción se queda Pagada y el error va a ELMAH.
    /// </summary>
    public interface IProcesadorInscripcionPagada
    {
        Task Procesar(EventoInscripcion inscripcion, Evento evento);
    }

    /// <summary>NestoAPI#611 (corte 1): todavía no hay nada que hacer al pagar. El corte 2 (#612) lo sustituye.</summary>
    public class ProcesadorInscripcionPagadaPendiente : IProcesadorInscripcionPagada
    {
        public Task Procesar(EventoInscripcion inscripcion, Evento evento) => Task.CompletedTask;
    }

    public interface IServicioInscripcionesEventos
    {
        Task<InscripcionEventoDTO> Inscribir(int eventoId, InscribirEventoDTO peticion, IPrincipal usuario);
        Task<List<InscripcionEventoDTO>> LeerInscripcionesEvento(int eventoId, IPrincipal usuario);
        Task<List<InscripcionEventoDTO>> LeerInscripcionesCliente(string empresa, string cliente, string contacto, IPrincipal usuario);
        Task<InscripcionEventoDTO> Anular(int id, IPrincipal usuario);
        /// <summary>
        /// Carlos 16/12/26: con <paramref name="anularEnlace"/>, también su enlace de pago pendiente, en la misma transacción (todo o nada).
        /// Sin él, como <see cref="Anular(int, IPrincipal)"/>.
        /// </summary>
        Task<InscripcionEventoDTO> Anular(int id, IPrincipal usuario, bool anularEnlace);
        Task<InscripcionEventoDTO> MarcarPagada(int id, MarcarPagoInscripcionDTO peticion, IPrincipal usuario);
        /// <summary>Sugerencia 1777: cambia cómo va a pagar una inscripción sin pagar, anulando su enlace de pago si lo tiene. Solo la casa.</summary>
        Task<InscripcionEventoDTO> CambiarFormaPago(int id, CambiarFormaPagoInscripcionDTO peticion, IPrincipal usuario);
        Task<List<InscripcionEventoDTO>> PasarLista(int eventoId, AsistenciaEventoDTO peticion, IPrincipal usuario);
        /// <summary>NestoAPI#612: relanzar a mano la facturación del curso desde donde se quedó.</summary>
        Task<InscripcionEventoDTO> FacturarCurso(int id, IPrincipal usuario);
        /// <summary>NestoAPI#612: una señal (#591) recién marcada paga (o crea) la inscripción del cliente en el evento.</summary>
        Task<InscripcionEventoDTO> InscribirDesdeTransferencia(int eventoSenalId, string usuario);
        /// <summary>NestoAPI#690: «Confirmo asistencia» / «No podré ir», desde la app del cliente o por la tienda.</summary>
        Task<InscripcionEventoDTO> ConfirmarAsistencia(int id, ConfirmarAsistenciaDTO peticion, IPrincipal usuario);
        /// <summary>NestoAPI#690: lo que enseña el enlace del correo (sin apuntar nada).</summary>
        Task<ResultadoAsistenciaEnlace> LeerAsistenciaConClave(Guid clave);
        /// <summary>NestoAPI#690: la respuesta que llega por el enlace del correo (sin usuario).</summary>
        Task<ResultadoAsistenciaEnlace> ConfirmarAsistenciaConClave(Guid clave, string respuesta);
        /// <summary>NestoAPI#614: la compra del curso en la tienda PrestaShop paga (o crea) la inscripción del cliente.</summary>
        Task<InscripcionEventoDTO> InscribirDesdeTienda(CursoTiendaDTO peticion, IPrincipal usuario);
        /// <summary>
        /// NestoAPI#691: el enlace de pago único del pedido de cursos de la plantilla, por el total de sus inscripciones. Devuelve la
        /// primera inscripción con UrlPago.
        /// </summary>
        Task<InscripcionEventoDTO> GenerarEnlacePagoPedidoCursos(int pedido, List<int> inscripciones, IPrincipal usuario);
        /// <summary>NestoAPI#731: las personas de contacto de un cliente (de un contacto o de todos), para el combo «Asiste». Solo la casa.</summary>
        Task<List<PersonaContactoEventoDTO>> LeerPersonasContacto(string empresa, string cliente, string contacto, IPrincipal usuario);
        /// <summary>NestoAPI#731: cambia (o quita) la persona que asiste. Quien mantiene el evento.</summary>
        Task<InscripcionEventoDTO> CambiarPersonaContacto(int id, CambiarPersonaContactoInscripcionDTO peticion, IPrincipal usuario);
        /// <summary>NestoAPI#811: cambia el número de asistentes (revalida plazas y compra). Quien mantiene el evento.</summary>
        Task<InscripcionEventoDTO> CambiarAsistentes(int id, CambiarAsistentesInscripcionDTO peticion, IPrincipal usuario);
        /// <summary>NestoAPI#829: en un evento mixto, si viene presencial u online (null lo quita). Quien mantiene el evento.</summary>
        Task<InscripcionEventoDTO> CambiarFormaAsistencia(int id, CambiarFormaAsistenciaInscripcionDTO peticion, IPrincipal usuario);
        /// <summary>19/11/26: las reservas de eventos sin pagar de un cliente, para cobrarlas en Cajas.</summary>
        Task<List<ReservaEventoSinPagarDTO>> LeerReservasSinPagar(string empresa, string cliente, IPrincipal usuario);
        /// <summary>19/11/26: cobra la señal en Cajas (cobro, pagada, factura del curso y cupón, como el enlace pagado).</summary>
        Task<ResultadoCobroSenalCajaDTO> CobrarSenalEnCaja(int id, CobrarSenalCajaDTO peticion, IPrincipal usuario);
    }

    /// <summary>
    /// NestoAPI#690: la base imponible de los pedidos de unos clientes en un día, en Reina o Alcobendas (lista de asistencia).
    /// </summary>
    public interface ILectorBaseImponibleDia
    {
        /// <summary>Cliente (sin relleno) → suma de la BaseImponible. Los que no compraron no salen.</summary>
        Task<Dictionary<string, decimal>> Leer(string empresa, DateTime dia, IReadOnlyCollection<string> clientes, string productoExcluido);
    }

    /// <summary>
    /// NestoAPI#690: una consulta ligera, con NOLOCK y por los clientes inscritos (índice por Nº Cliente de CabPedidoVta): la
    /// cabecera con fecha del día, sus líneas en REI o ALC, sin presupuestos y sin la línea del propio curso.
    /// </summary>
    public class LectorBaseImponibleDia : ILectorBaseImponibleDia
    {
        internal const string SQL = @"
SELECT RTRIM(c.[Nº Cliente]) AS Cliente, SUM(l.[Base Imponible]) AS BaseImponible
FROM dbo.CabPedidoVta c WITH (NOLOCK)
JOIN dbo.LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.Número = c.Número
WHERE c.Empresa = @empresa AND c.[Nº Cliente] IN ({0}) AND c.Fecha >= @dia AND c.Fecha < DATEADD(day, 1, @dia)
  AND l.Almacén IN ('REI', 'ALC') AND l.Estado >= -1
  AND (@producto IS NULL OR l.Producto IS NULL OR RTRIM(l.Producto) <> @producto)
GROUP BY RTRIM(c.[Nº Cliente])";

        private readonly NVEntities db;

        public LectorBaseImponibleDia(NVEntities db)
        {
            this.db = db;
        }

        public async Task<Dictionary<string, decimal>> Leer(string empresa, DateTime dia, IReadOnlyCollection<string> clientes, string productoExcluido)
        {
            List<string> lista = (clientes ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!lista.Any())
            {
                return new Dictionary<string, decimal>();
            }
            var parametros = new List<object>
            {
                new System.Data.SqlClient.SqlParameter("@empresa", empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO),
                new System.Data.SqlClient.SqlParameter("@dia", System.Data.SqlDbType.DateTime) { Value = dia.Date },
                new System.Data.SqlClient.SqlParameter("@producto", (object)productoExcluido?.Trim() ?? DBNull.Value)
            };
            var nombres = new List<string>();
            for (int i = 0; i < lista.Count; i++)
            {
                nombres.Add("@c" + i);
                parametros.Add(new System.Data.SqlClient.SqlParameter("@c" + i, lista[i]));
            }
            List<BaseImponibleCliente> filas = await db.Database
                .SqlQuery<BaseImponibleCliente>(string.Format(SQL, string.Join(", ", nombres)), parametros.ToArray())
                .ToListAsync().ConfigureAwait(false);
            return filas.Where(f => f.Cliente != null).GroupBy(f => f.Cliente.Trim())
                .ToDictionary(g => g.Key, g => g.Sum(f => f.BaseImponible ?? 0));
        }

        private class BaseImponibleCliente
        {
            public string Cliente { get; set; }
            public decimal? BaseImponible { get; set; }
        }
    }

    /// <summary>
    /// NestoAPI#611 (corte 1 de los cupones, #610): inscripciones a eventos SIN pedido. Al inscribir se genera (si se quiere)
    /// un enlace de pago con el evento como concepto y la inscripción como referencia (PagosTPV.Documento = «INS{id}»); la
    /// inscripción caduca a los 7 días sin pagar (o el día del evento, si es antes). Cuando el dinero llega —enlace,
    /// transferencia o efectivo—, pasa a Pagada y llama a <see cref="IProcesadorInscripcionPagada"/> (corte 2). El día del
    /// evento se pasa lista; si nadie lo hace, al día siguiente el job da a todos por asistidos y avisa a la tienda.
    /// </summary>
    public partial class ServicioInscripcionesEventos : IServicioInscripcionesEventos
    {
        /// <summary>PagosTPV.Documento del enlace de una inscripción: «INS» + Id (cabe en los 10 de Nº_Documento).</summary>
        public const string PREFIJO_DOCUMENTO_PAGO = "INS";
        public const string USUARIO_AUTOMATICO = "NestoAPI";
        /// <summary>NestoAPI#690: quién consta cuando el cliente contesta por el enlace del correo (no hay usuario).</summary>
        public const string USUARIO_ENLACE_CORREO = "Enlace del correo";
        private const string URL_PAGINA_PAGO = "https://api.nuevavision.es/pago/";

        private static readonly OrigenInscripcionEvento[] origenesDeLaCasa =
        {
            OrigenInscripcionEvento.Nesto, OrigenInscripcionEvento.NestoApp, OrigenInscripcionEvento.Telefono
        };

        private readonly NVEntities db;
        private readonly Func<DateTime> reloj;
        private readonly Func<IServicioPagos> pagos;
        private readonly Func<string, string, string> almacenDelUsuario;
        private readonly IProcesadorInscripcionPagada procesador;
        private readonly IRepositorioFacturacionCursos facturacion;
        private readonly Func<List<KeyValuePair<int, bool>>, string, Task> aplicarAsistenciaCupones;
        private ILectorBaseImponibleDia baseImponibleDia;
        private readonly Func<bool> cursosTiendaEncendido;
        private readonly Func<bool> liberarReservasEncendido;

        /// <summary>NestoAPI#612: en producción, el enganche es el que factura el curso (detrás de su interruptor).</summary>
        public ServicioInscripcionesEventos(NVEntities db)
            : this(db, () => DateTime.Now,
                () => new ServicioPagos(new RedsysService(), new ContabilidadService(), new LectorParametrosUsuario()),
                null, new ConfirmadorSenalEvento(db), new RepositorioFacturacionCursos(db),
                (asistencias, usuario) => new Cupones.ServicioCupones(db).AplicarAsistencia(asistencias, usuario))
        {
            baseImponibleDia = new LectorBaseImponibleDia(db);
            PersonasAsistentes = new RepositorioPersonaAsistenteEventos(db);
            AsistentesInscripciones = new RepositorioAsistentesEventos(db);
            FormasAsistencia = new RepositorioFormaAsistenciaEventos(db);
            ProductosRequeridos = new RepositorioProductosRequeridosEventos(db);
            // NestoAPI#746: reservas sin pagar con el evento lleno
            PlazasLlenas = new RepositorioPlazasLlenas(db);
            ParametrosPlazasLlenas = () => ParametrosPlazasLlenasEventos.Leer(db);
            EncolarPlazasLlenas = PlazasLlenasEventosJobsService.Encolar;
            AvisarPagoFueraDePlazo = PlazasLlenasEventosJobsService.AvisarPagoFueraDePlazo;
            EncolarAvisosInscripcion = AvisosInscripcionEventosJobs.Encolar;
            // 19/11/26: el cupón recién emitido, para el mensaje del cobro de la señal en Cajas
            CuponDeInscripcion = id => new Cupones.RepositorioCupones(db).LeerDeInscripcion(id);
            // NestoAPI#918: la reserva de cursos sin señal de las Platino (apagada con Club.ReservaCursos)
            ReservaCursosClub = Club.ReservaCursosClub.Decidir;
            ApuntarReservaCursosClub = Club.ReservaCursosClub.Apuntar;
        }

        /// <summary>
        /// NestoAPI#918: (empresa, cliente) → si la Platino reserva este curso de pago sin señal. Nunca lanza. Null (tests y los flujos que no
        /// pasan por «Inscribir»): nadie.
        /// </summary>
        internal Func<string, string, Club.DecisionReservaCursosClub> ReservaCursosClub { get; set; }

        /// <summary>NestoAPI#918: apunta el beneficio ReservaCursos (decisión, empresa, cliente, inscripción, evento, fecha, usuario, ahora).</summary>
        internal Action<Club.DecisionReservaCursosClub, string, string, int, string, DateTime, string, DateTime> ApuntarReservaCursosClub { get; set; }

        /// <summary>
        /// NestoAPI#875: (inscripción) → en segundo plano, lo que le toque ya por haber cambiado (el recordatorio con el enlace si
        /// ya salió el de su evento). Null (tests): nada.
        /// </summary>
        internal Action<int> EncolarAvisosInscripcion { get; set; }

        private readonly HashSet<int> avisosEncolados = new HashSet<int>();

        /// <summary>NestoAPI#875: encola una vez por petición los avisos de la inscripción. Nunca rompe lo que la ha cambiado.</summary>
        private void EncolarAvisos(EventoInscripcion inscripcion)
        {
            if (EncolarAvisosInscripcion == null || inscripcion == null || inscripcion.Id <= 0 || !avisosEncolados.Add(inscripcion.Id))
            {
                return;
            }
            try
            {
                EncolarAvisosInscripcion(inscripcion.Id);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #875] No se han podido encolar los avisos de la inscripción {inscripcion.Id}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#741: el servicio de «Inscribir» a petición de un usuario (POST api/Eventos/{id}/Inscripciones): cada comercial
        /// solo a sus clientes (<see cref="AutorizadorInscripcion"/>). Los demás flujos que inscriben (señal, plantilla,
        /// PrestaShop, tienda, jobs) usan el constructor normal y no se acotan.
        /// </summary>
        public static ServicioInscripcionesEventos ParaPeticionDeUsuario(NVEntities db) =>
            new ServicioInscripcionesEventos(db)
            {
                AutorizadorInscripcion = new AutorizadorInscripcionEventos(new LectorVendedoresInscripcion(db)),
                MarcasCursoACupon = new LectorCursoACupon(db)
            };

        /// <summary>
        /// Carlos 02/12/26: lo hecho y lo que se puede hacer de «pasar el curso a cupón» en las listas de inscripciones (solo en la petición de
        /// un usuario). Null (flujos automáticos y tests): no se mira.
        /// </summary>
        internal ILectorCursoACupon MarcasCursoACupon { get; set; }

        /// <summary>
        /// NestoAPI#741: quién puede inscribir a quién (<see cref="PermisosEventos.PuedeInscribir"/>). Null (los flujos
        /// automáticos y los tests): no se acota a los usuarios de la casa.
        /// </summary>
        internal AutorizadorInscripcionEventos AutorizadorInscripcion { get; set; }

        /// <summary>
        /// NestoAPI#732: los productos requeridos de los eventos «gratuitos por compra» y el pedido que justifica cada inscripción
        /// (fuera del EDMX). Null (tests): ningún evento exige compra.
        /// </summary>
        internal IRepositorioProductosRequeridosEventos ProductosRequeridos { get; set; }

        /// <summary>NestoAPI#690: la base imponible del día en la lista de inscritos. Null (tests): no se calcula.</summary>
        internal ILectorBaseImponibleDia BaseImponibleDia { get => baseImponibleDia; set => baseImponibleDia = value; }

        /// <summary>
        /// NestoAPI#731: la columna EventosInscripciones.PersonaContacto (fuera del EDMX). Null (tests): la persona que asiste ni
        /// se lee ni se guarda, y el PUT para cambiarla contesta que falta el script.
        /// </summary>
        internal IRepositorioPersonaAsistenteEventos PersonasAsistentes { get; set; }

        /// <summary>
        /// NestoAPI#811: la columna EventosInscripciones.Asistentes (fuera del EDMX). Null (tests) o sin la columna: todas las
        /// inscripciones son de 1 asistente, inscribir más de 1 y el PUT contestan que falta el script.
        /// </summary>
        internal IRepositorioAsistentesEventos AsistentesInscripciones { get; set; }

        /// <summary>
        /// NestoAPI#829: la columna EventosInscripciones.FormaAsistencia (fuera del EDMX). Null (tests) o sin la columna: ninguna
        /// inscripción la tiene y el PUT contesta que falta el script.
        /// </summary>
        internal IRepositorioFormaAsistenciaEventos FormasAsistencia { get; set; }

        /// <param name="pagos">Para generar el enlace (perezoso: solo se crea si hace falta).</param>
        /// <param name="almacenDelUsuario">(empresa, usuario sin dominio) → su AlmacénPedidoVta. Null: el de ParametrosUsuario.</param>
        /// <param name="procesador">El enganche del corte 2. Null: <see cref="ProcesadorInscripcionPagadaPendiente"/>.</param>
        /// <param name="facturacion">NestoAPI#612: para enseñar en qué punto está la facturación del curso. Null: no se enseña.</param>
        /// <param name="aplicarAsistenciaCupones">NestoAPI#613: (inscripción → ¿vino?, usuario) anula o recupera su cupón. Null: nada.</param>
        internal ServicioInscripcionesEventos(NVEntities db, Func<DateTime> reloj, Func<IServicioPagos> pagos,
            Func<string, string, string> almacenDelUsuario = null, IProcesadorInscripcionPagada procesador = null,
            IRepositorioFacturacionCursos facturacion = null, Func<List<KeyValuePair<int, bool>>, string, Task> aplicarAsistenciaCupones = null,
            Func<bool> cursosTiendaEncendido = null, Func<bool> liberarReservasEncendido = null)
        {
            this.liberarReservasEncendido = liberarReservasEncendido ?? (() => InterruptoresEventos.LiberarReservasSinPagar);
            this.aplicarAsistenciaCupones = aplicarAsistenciaCupones;
            this.cursosTiendaEncendido = cursosTiendaEncendido ?? (() => InterruptoresEventos.CursosDesdePrestashop);
            this.db = db;
            this.reloj = reloj ?? (() => DateTime.Now);
            this.pagos = pagos;
            this.almacenDelUsuario = almacenDelUsuario
                ?? ((empresa, usuario) => Controllers.ParametrosUsuarioController.LeerParametro(empresa, usuario, PermisosEventos.CLAVE_ALMACEN_USUARIO));
            this.procesador = procesador ?? new ProcesadorInscripcionPagadaPendiente();
            this.facturacion = facturacion;
            // 16/12/26: anular la inscripción con su enlace (AnulacionInscripcionConEnlace.cs)
            AnularEnlacesPago = (empresa, ids) => AnulacionEnlacesPago.Anular(this.db, empresa, ids);
            EnTransaccion = (operacion, trabajo) => UnidadDeTrabajo.TodoONadaAsync(this.db, operacion, u => trabajo());
            // Sugerencia 1777: cambiar la forma de pago (CambioFormaPagoInscripcion.cs)
            LeerEstadoBloqueando = LeerEstadoBloqueandoSql;
            ApuntarModificacion = ApuntarModificacionSql;
        }

        // ---------------- Inscribir ----------------

        public async Task<InscripcionEventoDTO> Inscribir(int eventoId, InscribirEventoDTO peticion, IPrincipal usuario)
        {
            if (peticion == null || Limpiar(peticion.Cliente) == null)
            {
                throw new NestoBusinessException("Falta el cliente que se inscribe.");
            }
            string empresa = EmpresaOPorDefecto(peticion.Empresa);
            string cliente = Limpiar(peticion.Cliente);
            // NestoAPI#811: sin decir nada, 1 (lo que mandan hoy Nesto, NestoApp y la tienda)
            int asistentes = ReglasAsistentesEvento.Normalizar(peticion.Asistentes);

            // El cliente de la tienda online solo se inscribe a sí mismo, y su origen es TNV diga lo que diga.
            string clienteDelToken = PermisosEventos.ClienteDelToken(usuario);
            OrigenInscripcionEvento origen;
            if (clienteDelToken != null)
            {
                if (clienteDelToken != cliente)
                {
                    throw Prohibido("Solo puede inscribirse a sí mismo.");
                }
                origen = OrigenInscripcionEvento.TNV;
            }
            else
            {
                OrigenInscripcionEvento? leido = ReglasInscripcionEvento.Origen(peticion.Origen);
                if (!leido.HasValue || !origenesDeLaCasa.Contains(leido.Value))
                {
                    throw new NestoBusinessException("Indique desde dónde se inscribe: Nesto, NestoApp o Teléfono.");
                }
                origen = leido.Value;
            }

            FormaPagoInscripcionEvento? formaPago = null;
            if (Limpiar(peticion.FormaPago) != null)
            {
                formaPago = ReglasInscripcionEvento.FormaPago(peticion.FormaPago)
                    ?? throw new NestoBusinessException("La forma de pago tiene que ser Tarjeta, Transferencia o Efectivo.");
            }

            Evento evento = await LeerEvento(eventoId).ConfigureAwait(false);
            if (Limpiar(evento.Empresa) != empresa)
            {
                throw new NestoBusinessException($"El evento «{evento.Titulo?.Trim()}» no es de la empresa {empresa}.");
            }
            DateTime ahora = reloj();
            if (!evento.Activo)
            {
                throw new NestoBusinessException($"El evento «{evento.Titulo?.Trim()}» no está activo: no admite inscripciones.");
            }
            if (evento.Fecha.Date < ahora.Date)
            {
                throw new NestoBusinessException($"El evento «{evento.Titulo?.Trim()}» ya ha pasado.");
            }
            if (asistentes > ReglasAsistentesEvento.POR_DEFECTO)
            {
                ComprobarColumnaAsistentes();
            }

            // NestoAPI#746: inscribir ya pagada (efectivo, datáfono, transferencia recibida). Quien puede marcar pagos; entra
            // aunque el evento esté lleno (las reservas sin pagar reciben el aviso para pagar o perder la plaza).
            FormaPagoInscripcionEvento? formaPagada = null;
            if (peticion.Pago != null)
            {
                if (clienteDelToken != null)
                {
                    throw Prohibido("El pago de la inscripción lo apunta la tienda.");
                }
                // Carlos (19/11/26): inscribir ya pagada es «Marcar pagada»: solo Administración (las tiendas cobran en Cajas)
                ComprobarPuedeMarcarPagadaAMano(usuario);
                formaPagada = ReglasInscripcionEvento.FormaPago(peticion.Pago.FormaPago)
                    ?? throw new NestoBusinessException("Indique cómo ha pagado: Tarjeta, Transferencia o Efectivo.");
                if (peticion.Pago.Importe.HasValue && peticion.Pago.Importe.Value < 0)
                {
                    throw new NestoBusinessException("El importe pagado no puede ser negativo.");
                }
                if (peticion.Pago.Fecha.HasValue && peticion.Pago.Fecha.Value.Date > ahora.Date)
                {
                    throw new NestoBusinessException("La fecha del pago no puede ser futura.");
                }
            }

            Cliente ficha = await LeerFichaCliente(empresa, cliente, Limpiar(peticion.Contacto)).ConfigureAwait(false);
            string contacto = Limpiar(ficha.Contacto);

            // NestoAPI#741: los de la casa, cada comercial a sus clientes (el jefe, a los de su equipo); 403 si no.
            if (clienteDelToken == null && AutorizadorInscripcion != null)
            {
                await AutorizadorInscripcion.Comprobar(usuario, empresa, cliente, contacto).ConfigureAwait(false);
            }

            List<EventoInscripcion> delEvento = await db.EventosInscripciones
                .Where(i => i.EventoId == evento.Id).ToListAsync().ConfigureAwait(false);
            List<EventoInscripcion> ocupan = delEvento.Where(OcupaPlaza).ToList();
            // Ya inscrito: cualquier inscripción viva, también la de quien dijo «No podré ir» (libera la plaza, pero para
            // volver basta con confirmar la asistencia: no se crea otra).
            EventoInscripcion yaInscrita = delEvento.FirstOrDefault(i => ReglasInscripcionEvento.OCUPAN_PLAZA.Contains(EstadoDe(i))
                && Limpiar(i.Cliente) == cliente && Limpiar(i.Contacto) == contacto);
            if (yaInscrita != null)
            {
                throw new NestoBusinessException(OcupaPlaza(yaInscrita)
                    ? $"El cliente {cliente}/{contacto} ya está inscrito en «{evento.Titulo?.Trim()}». Si vienen más personas del " +
                      "mismo centro, cambie el número de asistentes de esa inscripción."
                    : $"El cliente {cliente}/{contacto} ya está inscrito en «{evento.Titulo?.Trim()}», pero dijo que no podría ir: " +
                      "si al final viene, confirme su asistencia en esa inscripción.");
            }
            // NestoAPI#746 (Pilar/Carlos, 30/10/26): sin plazas no se reserva sin pagar; el mensaje dice cuántas son reservas
            // sin pagar y cuándo vencen. La que entra ya pagada pasa igual.
            // NestoAPI#811: cada inscripción ocupa sus asistentes; si quedan plazas pero no tantas, se dice cuántas quedan.
            if (evento.Plazas.HasValue && formaPagada == null)
            {
                int ocupadas = ReglasAsistentesEvento.PlazasOcupadas(ocupan,
                    await RepositorioAsistentesEventos.LeerSinFallar(AsistentesInscripciones, ocupan.Select(i => i.Id)).ConfigureAwait(false));
                if (!ReglasAsistentesEvento.Caben(evento, ocupadas, asistentes))
                {
                    int libres = ReglasAsistentesEvento.Libres(evento, ocupadas) ?? 0;
                    throw new NestoBusinessException(libres > 0
                        ? ReglasAsistentesEvento.MensajeNoCaben(evento, libres, asistentes)
                        : await MensajeSinPlazas(evento, delEvento).ConfigureAwait(false));
                }
            }

            // NestoAPI#731: la persona que asiste (opcional). Si la dicen, tiene que ser de la ficha.
            List<KeyValuePair<string, PersonaContactoEventoDTO>> personasCliente = null;
            string personaAsiste = null;
            string personaPedida = Limpiar(peticion.PersonaContacto);
            if (personaPedida != null)
            {
                personasCliente = await LeerPersonasDe(new List<string> { empresa }, new List<string> { cliente }).ConfigureAwait(false);
                personaAsiste = ComprobarPersonaDeLaFicha(personasCliente, cliente, contacto, personaPedida);
            }
            else if (origen == OrigenInscripcionEvento.TNV)
            {
                personasCliente = await LeerPersonasSinFallar(empresa, cliente).ConfigureAwait(false);
                personaAsiste = PersonaDelCorreo(personasCliente, cliente, contacto, usuario?.Identity?.Name);
            }

            // NestoAPI#732: «gratuito por compra». Si el evento exige productos, el cliente tiene que haber comprado o pedido
            // alguno (modo «Alguno») o todos (modo «Todos»; ReglasProductosRequeridosEvento); el pedido que lo justifica se
            // guarda en la inscripción.
            // NestoAPI#745 (Carlos, 30/10/26): Dirección (e Informática) inscribe aunque no haya compra; si la hay, el
            // justificante se guarda igual. Nunca el cliente de la tienda online.
            JustificanteCompraEvento justificante = null;
            string sinCompraPorDireccion = null;
            if (ProductosRequeridos != null)
            {
                List<ProductoRequeridoLeido> requeridos = (await ProductosRequeridos.Leer(new List<int> { evento.Id }).ConfigureAwait(false))?
                    .FirstOrDefault().Value ?? new List<ProductoRequeridoLeido>();
                if (requeridos.Any())
                {
                    bool exigirCompra = clienteDelToken != null || !PermisosEventos.EsDireccion(usuario);
                    DateTime desde = ReglasProductosRequeridosEvento.Desde(requeridos);
                    bool exigeTodos = (await ProductosRequeridos.EventosQueExigenTodos(new List<int> { evento.Id }).ConfigureAwait(false))?
                        .Contains(evento.Id) == true;
                    bool habiaCompra;
                    if (exigeTodos)
                    {
                        List<ProductoRequeridoLeido> faltan;
                        (justificante, faltan) = await JustificanteDeTodos(empresa, cliente, requeridos, desde).ConfigureAwait(false);
                        if (faltan.Any())
                        {
                            if (exigirCompra)
                            {
                                throw ReglasProductosRequeridosEvento.RequiereCompraTodos(evento.Titulo, faltan, desde);
                            }
                            sinCompraPorDireccion = ReglasProductosRequeridosEvento.AvisoSinCompraPorDireccion(evento.Titulo, faltan, desde, todos: true);
                        }
                        habiaCompra = !faltan.Any();
                    }
                    else
                    {
                        justificante = await ProductosRequeridos.BuscarJustificante(empresa, cliente,
                            requeridos.Select(r => r.Producto).ToList(), desde).ConfigureAwait(false);
                        if (justificante == null)
                        {
                            if (exigirCompra)
                            {
                                throw ReglasProductosRequeridosEvento.RequiereCompra(evento.Titulo, requeridos, desde);
                            }
                            sinCompraPorDireccion = ReglasProductosRequeridosEvento.AvisoSinCompraPorDireccion(evento.Titulo, requeridos, desde, todos: false);
                        }
                        habiaCompra = justificante != null;
                    }
                    // NestoAPI#811: con varios asistentes, una unidad comprada por asistente (con uno basta con que haya compra).
                    // NestoAPI#843: y, si el evento tiene importe mínimo, lo comprado de los requeridos llega al mínimo por asistente.
                    if (habiaCompra)
                    {
                        sinCompraPorDireccion = await ComprobarCompraSuficiente(evento, empresa, cliente, contacto, requeridos, desde,
                            exigeTodos, asistentes, exigirCompra).ConfigureAwait(false);
                    }
                }
            }

            // NestoAPI#690: la modalidad fija lo que se cobra y si habrá cupón. La gratuita no se paga: entra Inscrita, sin
            // fecha límite ni forma de pago, y va directa a la lista de asistencia.
            ModalidadInscripcionEvento modalidad = ReglasModalidadEvento.Elegir(evento, peticion.Modalidad);
            bool gratuita = modalidad == ModalidadInscripcionEvento.Gratuita;
            decimal importe = ReglasModalidadEvento.Importe(evento, modalidad);
            if (gratuita && formaPagada != null)
            {
                throw new NestoBusinessException($"«{evento.Titulo?.Trim()}» es gratuito: la inscripción no se paga.");
            }
            // NestoAPI#918 (Carlos 10/12/26): la Platino reserva el curso de pago sin adelantar la señal: gratis y sin cupón, como la
            // gratuita (Inscrita, sin fecha límite, ni enlace, ni factura). Solo si no entra ya pagada. A la tercera falta pierde el derecho.
            Club.DecisionReservaCursosClub reservaClub = null;
            if (!gratuita && formaPagada == null && ReservaCursosClub != null)
            {
                reservaClub = ReservaCursosClub(empresa, cliente);
                if (reservaClub?.Aplica == true)
                {
                    modalidad = ModalidadInscripcionEvento.Gratuita;
                    gratuita = true;
                    importe = 0;
                }
            }
            // Retención por NIF incorrecto (16/12/26): una reserva de pago (aún sin cobrar) de un cliente con el NIF incorrecto no se crea,
            // porque luego no se le podría facturar el curso. Lo que llega YA pagado sí entra (no se pierde el cobro): su facturación
            // se para antes del pedido (ConfirmadorSenalEvento) y el dinero se queda a cuenta.
            if (!gratuita && formaPagada == null && importe > 0)
            {
                string motivoNif = RetencionNifCursos.MotivoNoInscribir(empresa, cliente, evento.Titulo, clienteDelToken != null);
                if (motivoNif != null)
                {
                    throw new NestoBusinessException(motivoNif);
                }
            }

            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(usuario, null));
            var inscripcion = new EventoInscripcion
            {
                EventoId = evento.Id,
                Empresa = empresa,
                Cliente = cliente,
                Contacto = contacto,
                Origen = origen.ToString(),
                Estado = (gratuita ? EstadoInscripcionEvento.Inscrita : EstadoInscripcionEvento.Reservada).ToString(),
                // Carlos (22/10/26): con Eventos:LiberarReservasSinPagar, el plazo del evento (DiasPagoAntesEvento)
                FechaLimitePago = gratuita ? (DateTime?)null : liberarReservasEncendido()
                    ? ReglasInscripcionEvento.FechaLimitePago(ahora, evento)
                    : ReglasInscripcionEvento.FechaLimitePago(ahora, evento.Fecha),
                FormaPago = gratuita ? null : formaPago?.ToString(),
                Modalidad = modalidad.ToString(),
                UsuarioCreacion = usuarioAuditoria,
                FechaCreacion = ahora,
                Usuario = usuarioAuditoria,
                FechaModificacion = ahora
            };
            db.EventosInscripciones.Add(inscripcion);
            await db.SaveChangesAsync().ConfigureAwait(false);
            if (asistentes != ReglasAsistentesEvento.POR_DEFECTO)
            {
                await GuardarAsistentesOQuitar(inscripcion, asistentes).ConfigureAwait(false);
            }
            bool personaGuardada = await GuardarPersonaSinFallar(inscripcion.Id, personaAsiste).ConfigureAwait(false);
            bool justificanteGuardado = await GuardarJustificanteSinFallar(inscripcion.Id, justificante?.Pedido).ConfigureAwait(false);
            if (reservaClub?.Aplica == true)
            {
                ApuntarReservaCursosClub?.Invoke(reservaClub, empresa, cliente, inscripcion.Id, evento.Titulo, evento.Fecha, usuarioAuditoria, ahora);
            }
            if (sinCompraPorDireccion != null)
            {
                await ApuntarSinCompraPorDireccion(inscripcion, cliente, contacto, sinCompraPorDireccion, usuarioAuditoria).ConfigureAwait(false);
            }

            string urlPago = null;
            if (formaPagada != null)
            {
                decimal pagado = Math.Round(peticion.Pago.Importe ?? importe, 2, MidpointRounding.AwayFromZero);
                await Pagar(inscripcion, evento, formaPagada.Value, pagado, peticion.Pago.Fecha ?? ahora, UsuarioDe(usuario), null).ConfigureAwait(false);
            }
            bool conEnlace = formaPagada == null && !gratuita && peticion.GenerarEnlacePago && importe > 0
                && (formaPago == null || formaPago == FormaPagoInscripcionEvento.Tarjeta);
            if (conEnlace)
            {
                RespuestaIniciarPago enlace;
                try
                {
                    enlace = await IniciarEnlacePago(inscripcion, evento, ficha, importe, peticion.Correo, usuario).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Sin enlace no hay inscripción a medias: se quita y se cuenta por qué.
                    db.EventosInscripciones.Remove(inscripcion);
                    await db.SaveChangesAsync().ConfigureAwait(false);
                    if (ex is NestoBusinessException)
                    {
                        throw;
                    }
                    throw new NestoBusinessException($"No se ha podido generar el enlace de pago: {ex.Message}");
                }
                inscripcion.PagoTPVId = enlace.IdPago;
                inscripcion.FormaPago = FormaPagoInscripcionEvento.Tarjeta.ToString();
                await db.SaveChangesAsync().ConfigureAwait(false);
                urlPago = enlace.UrlPaginaPago;
            }

            InscripcionEventoDTO dto = Componer(inscripcion, evento, ficha.Nombre?.Trim());
            dto.UrlPago = urlPago;
            dto.Asistentes = asistentes;
            // NestoAPI#731: lo de la ficha (solo lectura) y la persona que asiste
            personasCliente = personasCliente ?? await LeerPersonasSinFallar(empresa, cliente).ConfigureAwait(false);
            RellenarFicha(dto, Clientes.DireccionCompletaCliente.Componer(ficha.Dirección,
                    Clientes.Direccion2ClienteSql.Leer(db, ficha.Empresa, ficha.Nº_Cliente, ficha.Contacto)), // NestoAPI#874
                ficha.CodPostal, ficha.Población, ficha.Provincia, ficha.Teléfono,
                personasCliente.Where(p => p.Key == cliente).Select(p => p.Value), personaGuardada ? personaAsiste : null);
            dto.PedidoJustificante = justificanteGuardado ? justificante?.Pedido : null;
            if (origen != OrigenInscripcionEvento.TNV)
            {
                dto.Avisos = await AvisosFicha(empresa, cliente, contacto, ficha.Teléfono).ConfigureAwait(false);
            }
            if (sinCompraPorDireccion != null)
            {
                dto.Avisos = dto.Avisos ?? new List<string>();
                dto.Avisos.Insert(0, sinCompraPorDireccion);
            }
            if (reservaClub != null && (reservaClub.Aplica || reservaClub.DerechoPerdido))
            {
                dto.ReservaClubPlatino = reservaClub.Aplica;
                dto.Avisos = dto.Avisos ?? new List<string>();
                dto.Avisos.Insert(0, reservaClub.Motivo);
            }
            // NestoAPI#746: si con esta se llena (o ya estaba lleno y ha entrado pagada), aviso a las reservas sin pagar
            await AvisarSiSeLlena(evento).ConfigureAwait(false);
            // NestoAPI#875: si el recordatorio de su evento ya ha salido, el suyo (con el enlace) ahora
            EncolarAvisos(inscripcion);
            return dto;
        }

        /// <summary>El enlace de pago de UNA inscripción por <paramref name="importe"/> (inscribir y cambiar la forma de pago, sugerencia 1777).</summary>
        private Task<RespuestaIniciarPago> IniciarEnlacePago(EventoInscripcion inscripcion, Evento evento, Cliente ficha, decimal importe, string correo,
            IPrincipal usuario) =>
            pagos().IniciarPago(new SolicitudPagoTPV
            {
                Empresa = EmpresaOPorDefecto(inscripcion.Empresa),
                Cliente = Limpiar(inscripcion.Cliente),
                Contacto = Limpiar(inscripcion.Contacto),
                Importe = importe,
                Descripcion = ConceptoPago(evento),
                Correo = Limpiar(correo),
                Documento = DocumentoPago(inscripcion.Id),
                Vendedor = Limpiar(ficha.Vendedor)
            }, UsuarioAuditoriaHelper.Resolver(usuario, UsuarioDe(usuario)));

        /// <summary>
        /// Sugerencia 776: si a la ficha le falta el teléfono o el correo (<see cref="AvisosFichaInscripcion"/>). Nunca
        /// bloquea: si algo falla al mirarlo, sin avisos (y a ELMAH).
        /// </summary>
        private async Task<List<string>> AvisosFicha(string empresa, string cliente, string contacto, string telefonoFicha)
        {
            try
            {
                List<AvisosFichaInscripcion.PersonaContacto> personas = await db.PersonasContactoClientes
                    .Where(p => p.Empresa == empresa && p.NºCliente == cliente)
                    .Select(p => new AvisosFichaInscripcion.PersonaContacto
                    {
                        Contacto = p.Contacto,
                        Telefono = p.Teléfono,
                        Correo = p.CorreoElectrónico
                    })
                    .ToListAsync().ConfigureAwait(false);
                return AvisosFichaInscripcion.Calcular(contacto, telefonoFicha, personas);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Sugerencia 776] No se ha podido mirar el teléfono y el correo de {cliente}/{contacto}: {ex.Message}", ex));
                return new List<string>();
            }
        }

        // ---------------- NestoAPI#731: persona que asiste, correo y dirección ----------------

        public async Task<List<PersonaContactoEventoDTO>> LeerPersonasContacto(string empresa, string cliente, string contacto, IPrincipal usuario)
        {
            if (PermisosEventos.ClienteDelToken(usuario) != null)
            {
                throw Prohibido("Las personas de contacto del cliente solo las ve la casa.");
            }
            string clienteLimpio = Limpiar(cliente) ?? throw new NestoBusinessException("Indique el cliente.");
            string contactoLimpio = Limpiar(contacto);
            List<KeyValuePair<string, PersonaContactoEventoDTO>> personas =
                await LeerPersonasDe(new List<string> { EmpresaOPorDefecto(empresa) }, new List<string> { clienteLimpio }).ConfigureAwait(false);
            return personas.Where(p => p.Key == clienteLimpio && (contactoLimpio == null || p.Value.Contacto == contactoLimpio))
                .Select(p => p.Value)
                .OrderBy(p => p.Contacto).ThenBy(p => p.Numero)
                .ToList();
        }

        public async Task<InscripcionEventoDTO> CambiarPersonaContacto(int id, CambiarPersonaContactoInscripcionDTO peticion, IPrincipal usuario)
        {
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            ComprobarPuedeMantener(usuario, evento);
            string numero = Limpiar(peticion?.PersonaContacto);
            if (numero != null)
            {
                List<KeyValuePair<string, PersonaContactoEventoDTO>> personas = await LeerPersonasDe(
                    new List<string> { EmpresaOPorDefecto(inscripcion.Empresa) }, new List<string> { Limpiar(inscripcion.Cliente) }).ConfigureAwait(false);
                numero = ComprobarPersonaDeLaFicha(personas, Limpiar(inscripcion.Cliente), Limpiar(inscripcion.Contacto), numero);
            }
            if (PersonasAsistentes == null || !await PersonasAsistentes.Poner(inscripcion.Id, numero).ConfigureAwait(false))
            {
                throw new NestoBusinessException("Todavía no se puede indicar quién asiste: falta lanzar el script " +
                    "Scripts/Issue731_EventosInscripcionesPersonaContacto.sql. Avise a Informática.");
            }
            inscripcion.Usuario = UsuarioDe(usuario);
            inscripcion.FechaModificacion = reloj();
            await db.SaveChangesAsync().ConfigureAwait(false);
            return (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false))
                .Single();
        }

        // ---------------- Asistentes (NestoAPI#811) ----------------

        /// <summary>
        /// NestoAPI#811: cambia cuántas personas vienen con la inscripción (mínimo 1). Quien mantiene el evento, como la persona
        /// que asiste. Si sube, revalida las plazas (si la inscripción ocupa plaza) y, en un evento «gratuito por compra», que
        /// haya una unidad comprada por asistente (Dirección se lo salta, con aviso, como al inscribir). Solo inscripciones vivas.
        /// </summary>
        public async Task<InscripcionEventoDTO> CambiarAsistentes(int id, CambiarAsistentesInscripcionDTO peticion, IPrincipal usuario)
        {
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            ComprobarPuedeMantener(usuario, evento);
            if (peticion?.Asistentes == null)
            {
                throw new NestoBusinessException("Indique el número de asistentes.");
            }
            int nuevos = ReglasAsistentesEvento.Normalizar(peticion.Asistentes);
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            if (!ReglasInscripcionEvento.OCUPAN_PLAZA.Contains(estado))
            {
                throw new NestoBusinessException($"La inscripción {inscripcion.Id} está {ReglasInscripcionEvento.Texto(estado).ToLowerInvariant()}: " +
                    "no se puede cambiar el número de asistentes.");
            }
            ComprobarColumnaAsistentes();

            List<EventoInscripcion> delEvento = await db.EventosInscripciones
                .Where(i => i.EventoId == evento.Id).ToListAsync().ConfigureAwait(false);
            Dictionary<int, int> asistentes = await RepositorioAsistentesEventos.LeerSinFallar(AsistentesInscripciones,
                delEvento.Select(i => i.Id).Concat(new[] { inscripcion.Id })).ConfigureAwait(false);
            int actuales = ReglasAsistentesEvento.De(inscripcion.Id, asistentes);
            List<string> avisos = null;
            if (nuevos > actuales)
            {
                if (OcupaPlaza(inscripcion) && evento.Plazas.HasValue)
                {
                    int ocupadas = ReglasAsistentesEvento.PlazasOcupadas(delEvento.Where(i => i.Id != inscripcion.Id), asistentes);
                    if (!ReglasAsistentesEvento.Caben(evento, ocupadas, nuevos))
                    {
                        int libres = ReglasAsistentesEvento.Libres(evento, ocupadas) ?? 0;
                        throw new NestoBusinessException(libres > 0
                            ? ReglasAsistentesEvento.MensajeNoCaben(evento, libres, nuevos)
                            : $"No quedan plazas en «{evento.Titulo?.Trim()}»: no se pueden añadir asistentes a esta inscripción.");
                    }
                }
                string aviso = await ComprobarUnidadesDeLaInscripcion(evento, inscripcion, nuevos, !PermisosEventos.EsDireccion(usuario)).ConfigureAwait(false);
                if (aviso != null)
                {
                    avisos = new List<string> { aviso };
                }
            }
            if (nuevos != actuales)
            {
                if (!await AsistentesInscripciones.Poner(inscripcion.Id, nuevos).ConfigureAwait(false))
                {
                    throw FaltaScriptAsistentes();
                }
                inscripcion.Usuario = UsuarioDe(usuario);
                inscripcion.FechaModificacion = reloj();
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            InscripcionEventoDTO dto = (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false))
                .Single();
            dto.Asistentes = nuevos;
            dto.Avisos = avisos;
            if (nuevos > actuales)
            {
                await AvisarSiSeLlena(evento).ConfigureAwait(false);
            }
            return dto;
        }

        // ---------------- Presencial u online (NestoAPI#829) ----------------

        /// <summary>
        /// NestoAPI#829 (Reina, sugerencia 1064): en un evento mixto, apunta si la inscripción viene presencial u online (null o
        /// vacío lo quita). Quien mantiene el evento, como la persona que asiste y los asistentes. No cambia plazas, estado ni
        /// pago: vale para cualquier inscripción del evento (también la de alguien que ya vino).
        /// </summary>
        public async Task<InscripcionEventoDTO> CambiarFormaAsistencia(int id, CambiarFormaAsistenciaInscripcionDTO peticion, IPrincipal usuario)
        {
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            ComprobarPuedeMantener(usuario, evento);
            ReglasFormaAsistenciaEvento.ComprobarEventoMixto(evento);
            string forma = ReglasFormaAsistenciaEvento.Interpretar(peticion?.FormaAsistencia);
            if (FormasAsistencia == null || !await FormasAsistencia.Poner(inscripcion.Id, forma).ConfigureAwait(false))
            {
                throw ReglasFormaAsistenciaEvento.FaltaScript();
            }
            inscripcion.Usuario = UsuarioDe(usuario);
            inscripcion.FechaModificacion = reloj();
            await db.SaveChangesAsync().ConfigureAwait(false);
            InscripcionEventoDTO dto = (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false))
                .Single();
            dto.FormaAsistencia = forma;
            // NestoAPI#875: si pasa a online con el recordatorio ya en marcha, el enlace ahora
            EncolarAvisos(inscripcion);
            return dto;
        }

        /// <summary>NestoAPI#811: más de 1 asistente necesita la columna (si no, se perdería el número).</summary>
        private void ComprobarColumnaAsistentes()
        {
            bool disponible;
            try
            {
                disponible = AsistentesInscripciones?.Disponible() == true;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #811] No se ha podido comprobar la columna EventosInscripciones.Asistentes: {ex.Message}", ex));
                disponible = false;
            }
            if (!disponible)
            {
                throw FaltaScriptAsistentes();
            }
        }

        private static NestoBusinessException FaltaScriptAsistentes() =>
            new NestoBusinessException("Todavía no se puede inscribir a más de un asistente por inscripción: falta lanzar el script " +
                "Scripts/Issue811_EventosInscripcionesAsistentes.sql. Avise a Informática.");

        /// <summary>
        /// NestoAPI#811: guarda los asistentes de la inscripción recién creada. Si no se puede, se quita la inscripción (contaría 1
        /// plaza en vez de varias) y se dice por qué.
        /// </summary>
        private async Task GuardarAsistentesOQuitar(EventoInscripcion inscripcion, int asistentes)
        {
            string motivo = null;
            try
            {
                if (AsistentesInscripciones == null || !await AsistentesInscripciones.Poner(inscripcion.Id, asistentes).ConfigureAwait(false))
                {
                    motivo = "falta la columna EventosInscripciones.Asistentes";
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #811] No se han podido guardar los {asistentes} asistentes de la inscripción {inscripcion.Id}: {ex.Message}", ex));
                motivo = ex.Message;
            }
            if (motivo == null)
            {
                return;
            }
            db.EventosInscripciones.Remove(inscripcion);
            await db.SaveChangesAsync().ConfigureAwait(false);
            throw motivo.StartsWith("falta la columna", StringComparison.Ordinal)
                ? FaltaScriptAsistentes()
                : new NestoBusinessException($"No se ha podido guardar el número de asistentes ({asistentes}): {motivo}. No se ha hecho la inscripción.");
        }

        /// <summary>
        /// NestoAPI#811: con varios asistentes, hace falta una unidad comprada del producto requerido por asistente (la suma de
        /// Cantidad de las líneas que cuentan; con el modo «Todos», de cada producto). Con 1 no se mira (basta con que haya
        /// compra, como antes). Si no llega: 400 EVENTO_REQUIERE_COMPRA o, si es Dirección (<paramref name="exigirCompra"/> false),
        /// el aviso que lo cuenta. Null si llega.
        /// </summary>
        private async Task<string> ComprobarUnidadesCompradas(Evento evento, string empresa, string cliente, string contacto,
            List<ProductoRequeridoLeido> requeridos, DateTime desde, bool exigeTodos, int asistentes, bool exigirCompra)
        {
            if (asistentes <= ReglasAsistentesEvento.POR_DEFECTO || ProductosRequeridos == null || requeridos == null || !requeridos.Any())
            {
                return null;
            }
            Dictionary<string, int> unidades = await ProductosRequeridos.UnidadesCompradas(empresa, cliente,
                requeridos.Select(r => r.Producto).ToList(), desde).ConfigureAwait(false) ?? new Dictionary<string, int>();
            int compradas = ReglasAsistentesEvento.UnidadesQueCuentan(requeridos, unidades, exigeTodos);
            if (compradas >= asistentes)
            {
                return null;
            }
            string mensaje = ReglasAsistentesEvento.MensajeFaltanUnidades(evento.Titulo, cliente, contacto, requeridos, exigeTodos, compradas, asistentes, desde);
            if (exigirCompra)
            {
                throw ReglasAsistentesEvento.FaltanUnidades(mensaje, requeridos, exigeTodos, compradas, asistentes, desde);
            }
            return ReglasAsistentesEvento.AvisoFaltanUnidadesPorDireccion(mensaje);
        }

        /// <summary>NestoAPI#811: lo mismo para una inscripción ya hecha (PUT de asistentes).</summary>
        private async Task<string> ComprobarUnidadesDeLaInscripcion(Evento evento, EventoInscripcion inscripcion, int asistentes, bool exigirCompra)
        {
            if (asistentes <= ReglasAsistentesEvento.POR_DEFECTO || ProductosRequeridos == null)
            {
                return null;
            }
            List<ProductoRequeridoLeido> requeridos = (await ProductosRequeridos.Leer(new List<int> { evento.Id }).ConfigureAwait(false))?
                .FirstOrDefault().Value ?? new List<ProductoRequeridoLeido>();
            if (!requeridos.Any())
            {
                return null;
            }
            bool exigeTodos = (await ProductosRequeridos.EventosQueExigenTodos(new List<int> { evento.Id }).ConfigureAwait(false))?
                .Contains(evento.Id) == true;
            return await ComprobarCompraSuficiente(evento, EmpresaOPorDefecto(inscripcion.Empresa), Limpiar(inscripcion.Cliente),
                Limpiar(inscripcion.Contacto), requeridos, ReglasProductosRequeridosEvento.Desde(requeridos), exigeTodos, asistentes,
                exigirCompra).ConfigureAwait(false);
        }

        /// <summary>
        /// Con la compra ya encontrada: las unidades por asistente (NestoAPI#811) y el importe mínimo (NestoAPI#843). Si algo no
        /// llega: 400 EVENTO_REQUIERE_COMPRA o, para Dirección (<paramref name="exigirCompra"/> false), un único aviso que lo
        /// cuenta todo. Null si llega.
        /// </summary>
        private async Task<string> ComprobarCompraSuficiente(Evento evento, string empresa, string cliente, string contacto,
            List<ProductoRequeridoLeido> requeridos, DateTime desde, bool exigeTodos, int asistentes, bool exigirCompra)
        {
            string avisoUnidades = await ComprobarUnidadesCompradas(evento, empresa, cliente, contacto, requeridos, desde, exigeTodos,
                asistentes, exigirCompra).ConfigureAwait(false);
            string faltaImporte = await ComprobarImporteMinimo(evento, empresa, cliente, requeridos, desde, exigeTodos, asistentes,
                exigirCompra).ConfigureAwait(false);
            return faltaImporte == null ? avisoUnidades
                : avisoUnidades == null ? ReglasProductosRequeridosEvento.AvisoImporteMinimoPorDireccion(faltaImporte)
                : $"{avisoUnidades} {faltaImporte}";
        }

        /// <summary>
        /// NestoAPI#843 (Carlos, 09/11/26): si el evento tiene importe mínimo, la base imponible comprada o pedida de los productos
        /// requeridos (mismas líneas y ventana que la compra; en el modo «Todos», la suma de todos) tiene que llegar al mínimo por
        /// cada asistente. Si no llega: 400 o, para Dirección, el texto de lo que falta. Null si llega o si no hay mínimo.
        /// </summary>
        private async Task<string> ComprobarImporteMinimo(Evento evento, string empresa, string cliente, List<ProductoRequeridoLeido> requeridos,
            DateTime desde, bool exigeTodos, int asistentes, bool exigirCompra)
        {
            if (ProductosRequeridos == null || requeridos == null || !requeridos.Any())
            {
                return null;
            }
            Dictionary<int, decimal> minimos = await ProductosRequeridos.ImportesMinimos(new List<int> { evento.Id }).ConfigureAwait(false)
                ?? new Dictionary<int, decimal>();
            decimal minimo = minimos.TryGetValue(evento.Id, out decimal suyo) ? suyo : 0;
            decimal exigido = ReglasProductosRequeridosEvento.ImporteMinimoExigido(minimo, asistentes);
            if (exigido <= 0)
            {
                return null;
            }
            decimal comprado = await ProductosRequeridos.ImporteComprado(empresa, cliente, requeridos.Select(r => r.Producto).ToList(), desde)
                .ConfigureAwait(false);
            if (Math.Round(comprado, 2, MidpointRounding.AwayFromZero) >= exigido)
            {
                return null;
            }
            string mensaje = ReglasProductosRequeridosEvento.MensajeImporteMinimo(minimo, asistentes, comprado, desde);
            if (exigirCompra)
            {
                throw ReglasProductosRequeridosEvento.ImporteInsuficiente(mensaje, requeridos, desde, exigeTodos, minimo, asistentes, comprado);
            }
            return mensaje;
        }

        /// <summary>Las personas de contacto de unos clientes (cliente → persona), ya limpias.</summary>
        private async Task<List<KeyValuePair<string, PersonaContactoEventoDTO>>> LeerPersonasDe(List<string> empresas, List<string> clientes)
        {
            var filas = await db.PersonasContactoClientes
                .Where(p => empresas.Contains(p.Empresa) && clientes.Contains(p.NºCliente))
                .Select(p => new { p.NºCliente, p.Contacto, p.Número, p.Nombre, p.CorreoElectrónico, p.Teléfono })
                .ToListAsync().ConfigureAwait(false);
            return filas.Select(p => new KeyValuePair<string, PersonaContactoEventoDTO>(Limpiar(p.NºCliente), new PersonaContactoEventoDTO
            {
                Contacto = Limpiar(p.Contacto),
                Numero = Limpiar(p.Número),
                Nombre = Limpiar(p.Nombre),
                Correo = Limpiar(p.CorreoElectrónico),
                Telefono = Limpiar(p.Teléfono)
            })).ToList();
        }

        /// <summary>Lo mismo, para enseñar: si falla, sin personas (y a ELMAH). Nunca bloquea.</summary>
        private async Task<List<KeyValuePair<string, PersonaContactoEventoDTO>>> LeerPersonasSinFallar(string empresa, string cliente)
        {
            try
            {
                return await LeerPersonasDe(new List<string> { empresa }, new List<string> { cliente }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #731] No se han podido leer las personas de contacto de {cliente}: {ex.Message}", ex));
                return new List<KeyValuePair<string, PersonaContactoEventoDTO>>();
            }
        }

        /// <summary>El Número limpio si la persona es de ese cliente y contacto; 400 si no.</summary>
        internal static string ComprobarPersonaDeLaFicha(IEnumerable<KeyValuePair<string, PersonaContactoEventoDTO>> personas, string cliente,
            string contacto, string numero)
        {
            PersonaContactoEventoDTO persona = (personas ?? Enumerable.Empty<KeyValuePair<string, PersonaContactoEventoDTO>>())
                .Where(p => p.Key == cliente && p.Value.Contacto == contacto)
                .Select(p => p.Value)
                .FirstOrDefault(p => string.Equals(p.Numero, numero?.Trim(), StringComparison.OrdinalIgnoreCase));
            return persona?.Numero ?? throw new NestoBusinessException(
                $"La persona de contacto {numero?.Trim()} no es de la ficha del cliente {cliente}/{contacto}. Elija una de sus personas de contacto.");
        }

        /// <summary>NestoAPI#731: la clienta que se inscribe desde la tienda es la persona de su dirección con el correo de su usuario.</summary>
        internal static string PersonaDelCorreo(IEnumerable<KeyValuePair<string, PersonaContactoEventoDTO>> personas, string cliente, string contacto,
            string correoUsuario)
        {
            string correo = correoUsuario?.Trim();
            if (string.IsNullOrEmpty(correo) || correo.IndexOf('@') < 0)
            {
                return null;
            }
            return (personas ?? Enumerable.Empty<KeyValuePair<string, PersonaContactoEventoDTO>>())
                .Where(p => p.Key == cliente && p.Value.Contacto == contacto && p.Value.Correo != null)
                .Select(p => p.Value)
                .FirstOrDefault(p => p.Correo.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Any(c => string.Equals(c.Trim(), correo, StringComparison.OrdinalIgnoreCase)))?.Numero;
        }

        /// <summary>Guarda la persona que asiste de una inscripción recién creada. Sin columna o si falla: sin persona (y a ELMAH).</summary>
        private async Task<bool> GuardarPersonaSinFallar(int inscripcion, string numero)
        {
            if (numero == null || PersonasAsistentes == null)
            {
                return false;
            }
            try
            {
                return await PersonasAsistentes.Poner(inscripcion, numero).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #731] La inscripción {inscripcion} está hecha, pero no se ha podido guardar quién asiste ({numero}): {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>
        /// NestoAPI#745: constancia de que Dirección inscribió sin compra, en Modificaciones (Tabla EventosInscripciones; la
        /// columna Usuario la rellena la BD, así que el usuario del token va en Nuevo). Si falla, la inscripción vale igual (y a ELMAH).
        /// </summary>
        private async Task ApuntarSinCompraPorDireccion(EventoInscripcion inscripcion, string cliente, string contacto, string aviso, string usuario)
        {
            try
            {
                db.Modificaciones.Add(new Modificacion
                {
                    Tabla = "EventosInscripciones",
                    Anterior = null,
                    Nuevo = $"Inscripción {inscripcion.Id} (evento {inscripcion.EventoId}, cliente {cliente}/{contacto}) SIN COMPRA POR DIRECCIÓN " +
                            $"(NestoAPI#745; usuario {usuario}): {aviso}"
                });
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #745] La inscripción {inscripcion.Id} está hecha sin compra por Dirección ({usuario}), " +
                    $"pero no se ha podido apuntar en Modificaciones: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#732, modo «Todos»: cada producto requerido tiene que tener su línea (mismas líneas válidas y misma ventana
        /// que con «Alguno»). Devuelve el justificante (el pedido más reciente de los que justifican; null si falta alguno) y los
        /// que faltan. Quien llama decide: 400 EVENTO_REQUIERE_COMPRA con los que faltan o, si es Dirección (NestoAPI#745), sin compra.
        /// </summary>
        private async Task<(JustificanteCompraEvento, List<ProductoRequeridoLeido>)> JustificanteDeTodos(string empresa, string cliente,
            List<ProductoRequeridoLeido> requeridos, DateTime desde)
        {
            var encontrados = new List<JustificanteCompraEvento>();
            var faltan = new List<ProductoRequeridoLeido>();
            foreach (ProductoRequeridoLeido requerido in requeridos)
            {
                JustificanteCompraEvento suyo = await ProductosRequeridos.BuscarJustificante(empresa, cliente,
                    new List<string> { requerido.Producto }, desde).ConfigureAwait(false);
                if (suyo == null)
                {
                    faltan.Add(requerido);
                }
                else
                {
                    encontrados.Add(suyo);
                }
            }
            return (faltan.Any() ? null : encontrados.OrderByDescending(j => j.Pedido).First(), faltan);
        }

        /// <summary>
        /// NestoAPI#732: el pedido que justifica la inscripción recién creada. Sin columna o si falla: la inscripción vale igual
        /// (la compra está comprobada), pero borrar el pedido no la anulará (y queda en ELMAH).
        /// </summary>
        private async Task<bool> GuardarJustificanteSinFallar(int inscripcion, int? pedido)
        {
            if (!pedido.HasValue || ProductosRequeridos == null)
            {
                return false;
            }
            try
            {
                bool guardado = await ProductosRequeridos.PonerJustificante(inscripcion, pedido.Value).ConfigureAwait(false);
                if (!guardado)
                {
                    ElmahHelper.Log(new Exception($"[Eventos #732] La inscripción {inscripcion} está justificada por el pedido {pedido}, pero falta la " +
                        "columna EventosInscripciones.PedidoJustificante (Scripts/Issue732_EventosProductosRequeridos.sql)."));
                }
                return guardado;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #732] La inscripción {inscripcion} está hecha, pero no se ha podido guardar su pedido justificante {pedido}: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>NestoAPI#731: dirección y correo de la ficha (solo lectura) y la persona que asiste.</summary>
        private static void RellenarFicha(InscripcionEventoDTO dto, string direccion, string codigoPostal, string poblacion, string provincia,
            string telefono, IEnumerable<PersonaContactoEventoDTO> personasDelCliente, string personaAsiste)
        {
            List<PersonaContactoEventoDTO> personas = (personasDelCliente ?? Enumerable.Empty<PersonaContactoEventoDTO>()).ToList();
            dto.Direccion = FichaInscripcionEvento.Direccion(direccion, codigoPostal, poblacion, provincia);
            // Sugerencia 1362 (fleco): el de la ficha del cliente/contacto, de la misma consulta que la dirección (sin otra por inscrito).
            dto.Telefono = string.IsNullOrWhiteSpace(telefono) ? null : telefono.Trim();
            dto.Correo = FichaInscripcionEvento.Correo(dto.Contacto, personaAsiste, personas);
            if (personaAsiste != null)
            {
                dto.PersonaContacto = personas.FirstOrDefault(p => p.Contacto == dto.Contacto && p.Numero == personaAsiste)
                    // La persona se ha borrado de la ficha: se enseña el número que quedó guardado
                    ?? new PersonaContactoEventoDTO { Contacto = dto.Contacto, Numero = personaAsiste };
            }
        }

        internal static string ConceptoPago(Evento evento) => $"Señal {evento.Titulo?.Trim()}";

        internal static string DocumentoPago(int inscripcionId) => PREFIJO_DOCUMENTO_PAGO + inscripcionId;

        // ---------------- Leer ----------------

        public async Task<List<InscripcionEventoDTO>> LeerInscripcionesEvento(int eventoId, IPrincipal usuario)
        {
            if (PermisosEventos.ClienteDelToken(usuario) != null)
            {
                throw Prohibido("La lista de inscritos de un evento solo la ve la casa.");
            }
            Evento evento = await LeerEvento(eventoId).ConfigureAwait(false);
            List<EventoInscripcion> inscripciones = await db.EventosInscripciones
                .Where(i => i.EventoId == eventoId).ToListAsync().ConfigureAwait(false);
            List<InscripcionEventoDTO> lista = await Completar(inscripciones, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false);
            await RellenarBaseImponibleDia(lista, evento).ConfigureAwait(false);
            await MarcarMisClientesSinFallar(lista, evento, usuario).ConfigureAwait(false);
            await MarcarCursoACuponSinFallar(lista, usuario).ConfigureAwait(false);
            return lista.OrderBy(i => OrdenEstado(i.Estado)).ThenBy(i => i.Nombre).ThenBy(i => i.Cliente).ToList();
        }

        /// <summary>
        /// Carlos 02/12/26: <see cref="InscripcionEventoDTO.CursoPasadoACupon"/>, sus facturas y <see cref="InscripcionEventoDTO.PuedePasarCursoACupon"/>,
        /// en UNA consulta para toda la lista y solo para la casa. Lo hecho se ve siempre; «puede» solo con el permiso. Un fallo no rompe la lista.
        /// </summary>
        internal async Task MarcarCursoACuponSinFallar(List<InscripcionEventoDTO> lista, IPrincipal usuario)
        {
            if (MarcasCursoACupon == null || lista == null || !lista.Any() || PermisosEventos.ClienteDelToken(usuario) != null)
            {
                return;
            }
            List<int> conFactura = lista.Where(i => !string.IsNullOrWhiteSpace(i.Facturacion?.Factura)).Select(i => i.Id).ToList();
            if (!conFactura.Any())
            {
                return;
            }
            try
            {
                Dictionary<int, MarcaCursoACupon> marcas = await MarcasCursoACupon.LeerMarcas(conFactura).ConfigureAwait(false)
                    ?? new Dictionary<int, MarcaCursoACupon>();
                bool puede = ReglasCursoACupon.PuedePasar(usuario);
                foreach (InscripcionEventoDTO dto in lista)
                {
                    if (!marcas.TryGetValue(dto.Id, out MarcaCursoACupon m))
                    {
                        continue;
                    }
                    dto.CursoPasadoACupon = ReglasCursoACupon.Hecho(m);
                    dto.FacturaRectificativaCursoACupon = dto.CursoPasadoACupon ? m.FacturaRectificativa?.Trim() : null;
                    dto.FacturaCuponCursoACupon = dto.CursoPasadoACupon ? m.FacturaCupon?.Trim() : null;
                    dto.PuedePasarCursoACupon = puede && ReglasCursoACupon.SePuede(m);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Curso a cupón] No se ha podido leer lo hecho en las inscripciones: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Nesto#619: los vendedores de cada inscrito y si es de los clientes del usuario (solo en la petición de un usuario,
        /// con <see cref="AutorizadorInscripcion"/>). Un fallo no rompe la lista: se queda sin ello (null) y va a ELMAH.
        /// </summary>
        private async Task MarcarMisClientesSinFallar(List<InscripcionEventoDTO> lista, Evento evento, IPrincipal usuario)
        {
            if (AutorizadorInscripcion == null || lista == null || !lista.Any())
            {
                return;
            }
            try
            {
                await AutorizadorInscripcion.MarcarMisClientes(usuario, EmpresaOPorDefecto(evento.Empresa), lista).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                foreach (InscripcionEventoDTO inscripcion in lista)
                {
                    inscripcion.Vendedores = null;
                    inscripcion.EsDeMisClientes = null;
                }
                ElmahHelper.Log(new Exception($"[Eventos Nesto#619] No se han podido leer los vendedores de los inscritos del evento {evento.Id}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#690: en la lista de inscritos, la base imponible de los pedidos de cada cliente del día del evento en Reina
        /// o Alcobendas (0 si no compró; null si no se ha podido leer). Una consulta para todos. Un fallo no rompe la lista.
        /// </summary>
        private async Task RellenarBaseImponibleDia(List<InscripcionEventoDTO> lista, Evento evento)
        {
            // Antes del día del evento no hay nada que sumar: ni se consulta (null).
            if (baseImponibleDia == null || lista == null || !lista.Any() || evento.Fecha.Date > reloj().Date)
            {
                return;
            }
            try
            {
                Dictionary<string, decimal> bases = await baseImponibleDia.Leer(EmpresaOPorDefecto(evento.Empresa), evento.Fecha.Date,
                    lista.Select(i => i.Cliente).Distinct().ToList(), Limpiar(evento.ProductoCurso)).ConfigureAwait(false)
                    ?? new Dictionary<string, decimal>();
                var porCliente = new Dictionary<string, decimal>(bases, StringComparer.OrdinalIgnoreCase);
                foreach (InscripcionEventoDTO inscripcion in lista)
                {
                    inscripcion.BaseImponibleDia = inscripcion.Cliente != null && porCliente.TryGetValue(inscripcion.Cliente, out decimal b)
                        ? Math.Round(b, 2, MidpointRounding.AwayFromZero)
                        : 0;
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #690] No se ha podido leer la base imponible del día del evento {evento.Id}: {ex.Message}", ex));
            }
        }

        public async Task<List<InscripcionEventoDTO>> LeerInscripcionesCliente(string empresa, string cliente, string contacto, IPrincipal usuario)
        {
            string clienteLimpio = Limpiar(cliente) ?? throw new NestoBusinessException("Falta el cliente.");
            string clienteDelToken = PermisosEventos.ClienteDelToken(usuario);
            if (clienteDelToken != null && clienteDelToken != clienteLimpio)
            {
                throw Prohibido("Solo puede ver sus inscripciones.");
            }
            string empresaLimpia = EmpresaOPorDefecto(empresa);
            string contactoLimpio = Limpiar(contacto);
            List<EventoInscripcion> inscripciones = (await db.EventosInscripciones
                .Where(i => i.Empresa == empresaLimpia && i.Cliente == clienteLimpio).ToListAsync().ConfigureAwait(false))
                .Where(i => contactoLimpio == null || Limpiar(i.Contacto) == contactoLimpio)
                .ToList();
            List<InscripcionEventoDTO> lista = await Completar(inscripciones, null).ConfigureAwait(false);
            await MarcarCursoACuponSinFallar(lista, usuario).ConfigureAwait(false);
            return lista.OrderByDescending(i => i.FechaEvento).ThenByDescending(i => i.FechaCreacion).ToList();
        }

        // ---------------- Anular ----------------

        /// <summary>
        /// Solo una inscripción sin pagar (Reservada). Pagada no se anula: las normas del evento no devuelven la señal, y el
        /// dinero ya está contabilizado. La puede anular cualquiera de la casa y el propio cliente desde la tienda.
        /// </summary>
        public Task<InscripcionEventoDTO> Anular(int id, IPrincipal usuario) => AnularInscripcion(id, usuario, false);

        /// <summary>
        /// Carlos 16/12/26: con <paramref name="anularEnlace"/> (DELETE …?anularEnlace=true, Nesto tras preguntar), también su enlace de pago
        /// pendiente, en la misma transacción. Ver <see cref="AnularConEnlace"/>. Sin él, exactamente lo de antes, salvo la clienta desde la
        /// app: es su enlace, así que se anula siempre y sin preguntar (aquí, para que valga también en las versiones de la app ya instaladas).
        /// </summary>
        public Task<InscripcionEventoDTO> Anular(int id, IPrincipal usuario, bool anularEnlace) =>
            AnularInscripcion(id, usuario, anularEnlace || PermisosEventos.ClienteDelToken(usuario) != null);

        private async Task<InscripcionEventoDTO> AnularInscripcion(int id, IPrincipal usuario, bool anularEnlace)
        {
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            string clienteDelToken = PermisosEventos.ClienteDelToken(usuario);
            if (clienteDelToken != null && clienteDelToken != Limpiar(inscripcion.Cliente))
            {
                throw Prohibido("Solo puede anular sus inscripciones.");
            }
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            // NestoAPI#690: la gratuita (Inscrita) se anula igual: no hay dinero de por medio.
            if (estado != EstadoInscripcionEvento.Reservada && estado != EstadoInscripcionEvento.Inscrita)
            {
                // 16/12/26: quien pidió anular también el enlace lo hizo con la inscripción sin pagar en pantalla: si ya está pagada (acaban de
                // pagar el enlace), 409 y nada cambia.
                throw new NestoBusinessException(anularEnlace && ReglasInscripcionEvento.EN_LISTA_ASISTENCIA.Contains(estado)
                    ? ReglaAnularEnlaceInscripcion.MENSAJE_YA_PAGADA
                    : $"La inscripción está {ReglasInscripcionEvento.Texto(estado).ToLowerInvariant()}: solo se puede anular una inscripción sin pagar.")
                {
                    StatusCode = anularEnlace && ReglasInscripcionEvento.EN_LISTA_ASISTENCIA.Contains(estado) ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest
                };
            }
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            if (anularEnlace)
            {
                return await AnularConEnlace(inscripcion, evento, UsuarioDe(usuario), clienteDelToken != null).ConfigureAwait(false);
            }
            Cambiar(inscripcion, EstadoInscripcionEvento.Anulada, UsuarioDe(usuario));
            await db.SaveChangesAsync().ConfigureAwait(false);
            return Componer(inscripcion, evento, null);
        }

        // ---------------- Pagos ----------------

        /// <summary>
        /// Carlos (14/10/26): marcar a mano que la inscripción está pagada (transferencia, tarjeta en el datáfono o efectivo en la
        /// tienda). NO apunta nada en contabilidad: la factura del curso queda pendiente de cobro.
        /// <para>Carlos (19/11/26): es la salida de emergencia y solo la usa Administración (y Dirección e Informática). Las
        /// tiendas, y Administración en lo normal, cobran la señal en Cajas (<see cref="CobrarSenalEnCaja"/>), que contabiliza el
        /// cobro, factura el curso y emite el cupón como el enlace pagado. 403 para los demás.</para>
        /// </summary>
        public async Task<InscripcionEventoDTO> MarcarPagada(int id, MarcarPagoInscripcionDTO peticion, IPrincipal usuario)
        {
            ComprobarPuedeMarcarPagadaAMano(usuario);
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            ComprobarQueNoEsGratuita(inscripcion, evento);

            FormaPagoInscripcionEvento forma = ReglasInscripcionEvento.FormaPago(peticion?.FormaPago)
                ?? throw new NestoBusinessException("Indique cómo ha pagado: Tarjeta, Transferencia o Efectivo.");
            // NestoAPI#690: por defecto, la señal de su modalidad (reembolsable o no reembolsable)
            decimal importe = Math.Round(peticion.Importe ?? ReglasModalidadEvento.ImporteDe(inscripcion, evento), 2, MidpointRounding.AwayFromZero);
            if (importe < 0)
            {
                throw new NestoBusinessException("El importe pagado no puede ser negativo.");
            }
            DateTime ahora = reloj();
            DateTime fecha = peticion.Fecha ?? ahora;
            if (fecha.Date > ahora.Date)
            {
                throw new NestoBusinessException("La fecha del pago no puede ser futura.");
            }

            await Pagar(inscripcion, evento, forma, importe, fecha, UsuarioDe(usuario), null).ConfigureAwait(false);
            return Componer(inscripcion, evento, null);
        }

        /// <summary>
        /// Lo llama ServicioPagos cuando Redsys confirma un enlace cuyo Documento empieza por «INS»: la inscripción de ese
        /// enlace pasa a Pagada. <paramref name="pagoRaizId"/> es el PagoTPV original (los reintentos llevan PagoOriginalId).
        /// Idempotente: si ya estaba pagada, no hace nada. Devuelve null si no hay inscripción con ese enlace.
        /// </summary>
        public async Task<InscripcionEventoDTO> RegistrarCobroEnlace(int pagoRaizId, decimal importe)
        {
            List<EventoInscripcion> delEnlace = await db.EventosInscripciones
                .Where(i => i.PagoTPVId == pagoRaizId).ToListAsync().ConfigureAwait(false);
            if (!delEnlace.Any())
            {
                return null;
            }
            if (delEnlace.Count > 1)
            {
                return await RegistrarCobroEnlaceDelPedido(pagoRaizId, delEnlace).ConfigureAwait(false);
            }
            EventoInscripcion inscripcion = delEnlace[0];
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            if (estado == EstadoInscripcionEvento.Anulada)
            {
                ElmahHelper.Log(new Exception($"[Inscripciones #611] Se ha cobrado el enlace {pagoRaizId} de la inscripción {inscripcion.Id} " +
                    $"(cliente {Limpiar(inscripcion.Cliente)}, evento «{evento.Titulo?.Trim()}»), pero estaba anulada: el cobro está en su " +
                    "extracto; decidan si se reactiva (marcándola pagada) o se devuelve."));
                await AvisarFueraDePlazo(inscripcion, evento, estado).ConfigureAwait(false);
                return Componer(inscripcion, evento, null);
            }
            if (estado == EstadoInscripcionEvento.Inscrita)
            {
                await AvisarCobroDeGratuita(pagoRaizId, inscripcion, evento).ConfigureAwait(false);
                return Componer(inscripcion, evento, null);
            }
            if (!ReglasInscripcionEvento.PuedePasar(estado, EstadoInscripcionEvento.Pagada) || estado == EstadoInscripcionEvento.Pagada)
            {
                return Componer(inscripcion, evento, null);
            }
            await Pagar(inscripcion, evento, FormaPagoInscripcionEvento.Tarjeta, importe, reloj(), USUARIO_AUTOMATICO, null).ConfigureAwait(false);
            return Componer(inscripcion, evento, null);
        }

        /// <summary>
        /// Novedades 1233: llega el cobro de un enlace de una inscripción que ya es gratuita (el evento pasó a gratuito y el enlace
        /// no se pudo anular o el cliente tenía la página de Redsys abierta). NO se pasa a Pagada ni se factura ni da cupón: sigue
        /// inscrita; el cobro está en su extracto y Administración decide si lo devuelve. Nunca lanza.
        /// </summary>
        private async Task AvisarCobroDeGratuita(int pagoRaizId, EventoInscripcion inscripcion, Evento evento)
        {
            ElmahHelper.Log(new Exception($"[Eventos, Novedades 1233] Se ha cobrado el enlace {pagoRaizId} de la inscripción {inscripcion.Id} " +
                $"(cliente {Limpiar(inscripcion.Cliente)}, evento «{evento?.Titulo?.Trim()}»), que es gratuita: sigue inscrita, no se factura " +
                "ni da cupón; el cobro está en su extracto: decidan si se devuelve."));
            await AvisarFueraDePlazo(inscripcion, evento, EstadoInscripcionEvento.Inscrita).ConfigureAwait(false);
        }

        /// <summary>
        /// NestoAPI#691 (Carlos, 22/10/26): el enlace único del pedido de cursos de la plantilla paga TODAS sus inscripciones, cada
        /// una por el importe de su modalidad. Primero se apuntan todas como pagadas y después se procesan: la primera factura
        /// las líneas de todas (una sola factura) y las demás ya la encuentran hecha.
        /// </summary>
        private async Task<InscripcionEventoDTO> RegistrarCobroEnlaceDelPedido(int pagoRaizId, List<EventoInscripcion> delEnlace)
        {
            DateTime ahora = reloj();
            var pagadas = new List<KeyValuePair<EventoInscripcion, Evento>>();
            var caducadasPagadas = new List<KeyValuePair<EventoInscripcion, Evento>>();
            foreach (EventoInscripcion inscripcion in delEnlace.OrderBy(i => i.Id))
            {
                Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
                EstadoInscripcionEvento estado = EstadoDe(inscripcion);
                if (estado == EstadoInscripcionEvento.Anulada)
                {
                    ElmahHelper.Log(new Exception($"[Cursos #691] Se ha cobrado el enlace {pagoRaizId} del pedido de cursos, pero la inscripción " +
                        $"{inscripcion.Id} (cliente {Limpiar(inscripcion.Cliente)}, evento «{evento.Titulo?.Trim()}») estaba anulada: su parte del " +
                        "cobro está en el extracto; decidan si se reactiva (marcándola pagada) o se devuelve."));
                    await AvisarFueraDePlazo(inscripcion, evento, estado).ConfigureAwait(false);
                    continue;
                }
                if (estado == EstadoInscripcionEvento.Inscrita)
                {
                    await AvisarCobroDeGratuita(pagoRaizId, inscripcion, evento).ConfigureAwait(false);
                    continue;
                }
                if (!ReglasInscripcionEvento.PuedePasar(estado, EstadoInscripcionEvento.Pagada) || estado == EstadoInscripcionEvento.Pagada)
                {
                    continue;
                }
                AnotarPago(inscripcion, FormaPagoInscripcionEvento.Tarjeta, ReglasModalidadEvento.ImporteDe(inscripcion, evento), ahora, USUARIO_AUTOMATICO, null);
                pagadas.Add(new KeyValuePair<EventoInscripcion, Evento>(inscripcion, evento));
                if (estado == EstadoInscripcionEvento.Caducada)
                {
                    caducadasPagadas.Add(new KeyValuePair<EventoInscripcion, Evento>(inscripcion, evento));
                }
            }
            if (pagadas.Any())
            {
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            // NestoAPI#746: pagadas fuera de plazo (Caducada): recuperan la plaza; aviso a Administración y a las reservas sin pagar
            foreach (KeyValuePair<EventoInscripcion, Evento> tarde in caducadasPagadas)
            {
                await AvisarFueraDePlazo(tarde.Key, tarde.Value, EstadoInscripcionEvento.Caducada).ConfigureAwait(false);
                await AvisarSiSeLlena(tarde.Value).ConfigureAwait(false);
            }
            foreach (KeyValuePair<EventoInscripcion, Evento> pagada in pagadas)
            {
                await ProcesarPagada(pagada.Key, pagada.Value).ConfigureAwait(false);
                // Carlos (18/11/26): pagada ya está formalizada: si el dosier (o el recordatorio) de su evento ya salió, el suyo ahora,
                // como en Pagar
                EncolarAvisos(pagada.Key);
            }
            EventoInscripcion primera = delEnlace.OrderBy(i => i.Id).First();
            return Componer(primera, await LeerEvento(primera.EventoId).ConfigureAwait(false), null);
        }

        /// <summary>
        /// Incidencia 1796 (Carlos 29/12/26, pedido 934014, inscripción 62): el pedido de cursos de la plantilla cobrado con PREPAGOS puestos a
        /// mano en el pedido (dos transferencias) no marcaba la inscripción, que seguía «Reservada» con el dinero ya dentro. Si los prepagos sin
        /// facturar del pedido cubren lo que deben sus inscripciones sin pagar, quedan Pagadas todas, por el mismo camino que el enlace del
        /// pedido (<see cref="RegistrarCobroEnlaceDelPedido"/>): se apuntan, se guardan y después se procesa cada una (factura, cupón, avisos).
        /// Si no llegan (un prepago de 120 € para un curso de 125 €), no hace nada: la siguiente pasada lo vuelve a mirar. Idempotente.
        /// Devuelve cuántas ha dejado pagadas. Lo llama <see cref="PrepagosPedidoCursosJobs"/>.
        /// </summary>
        public async Task<int> RegistrarPrepagosPedidoCursos(string empresa, int pedido, IEnumerable<int> inscripcionIds)
        {
            List<int> ids = (inscripcionIds ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (!ids.Any())
            {
                return 0;
            }
            List<EventoInscripcion> lista = (await db.EventosInscripciones.Where(i => ids.Contains(i.Id)).ToListAsync().ConfigureAwait(false))
                .OrderBy(i => i.Id).ToList();
            var sinPagar = new List<KeyValuePair<EventoInscripcion, Evento>>();
            foreach (EventoInscripcion inscripcion in lista)
            {
                EstadoInscripcionEvento estado = EstadoDe(inscripcion);
                if (estado != EstadoInscripcionEvento.Reservada && estado != EstadoInscripcionEvento.Caducada)
                {
                    continue; // pagada, facturada, anulada o gratuita: no es una reserva que espere el dinero
                }
                sinPagar.Add(new KeyValuePair<EventoInscripcion, Evento>(inscripcion, await LeerEvento(inscripcion.EventoId).ConfigureAwait(false)));
            }
            if (!sinPagar.Any())
            {
                return 0;
            }
            string empresaLimpia = Limpiar(empresa);
            List<Prepago> prepagos = (await db.Prepagos.Where(p => p.Pedido == pedido && p.Factura == null).ToListAsync().ConfigureAwait(false))
                .Where(p => Limpiar(p.Empresa) == empresaLimpia).ToList();
            decimal pendiente = sinPagar.Sum(p => ReglasModalidadEvento.ImporteDe(p.Key, p.Value));
            if (!ReglaPrepagoPedidoCursos.CubreLoPendiente(prepagos.Sum(p => p.Importe), pendiente))
            {
                return 0;
            }
            FormaPagoInscripcionEvento forma = ReglaPrepagoPedidoCursos.Forma(prepagos.Select(p => p.CuentaContable));
            DateTime ahora = reloj();
            var estadosAntes = sinPagar.ToDictionary(p => p.Key.Id, p => EstadoDe(p.Key));
            foreach (KeyValuePair<EventoInscripcion, Evento> par in sinPagar)
            {
                AnotarPago(par.Key, forma, ReglasModalidadEvento.ImporteDe(par.Key, par.Value), ahora, USUARIO_AUTOMATICO, null);
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
            foreach (KeyValuePair<EventoInscripcion, Evento> par in sinPagar)
            {
                await TrasPagar(par.Key, par.Value, estadosAntes[par.Key.Id]).ConfigureAwait(false);
            }
            return sinPagar.Count;
        }

        /// <summary>
        /// NestoAPI#691: el enlace de pago único del pedido de cursos de la plantilla, por el total de sus inscripciones (cada una,
        /// el importe de su modalidad). Es un enlace de pago como el de una inscripción (PagosTPV.Documento «INS{id}» de la primera,
        /// para que el cobro no se proponga como señal y se liquide contra la factura) y, como lleva el pedido en el concepto, es
        /// también un enlace del pedido (#679). Todas las inscripciones apuntan a él (PagoTPVId): al cobrarlo, quedan pagadas todas.
        /// </summary>
        public async Task<InscripcionEventoDTO> GenerarEnlacePagoPedidoCursos(int pedido, List<int> inscripciones, IPrincipal usuario)
        {
            List<int> ids = (inscripciones ?? new List<int>()).Distinct().ToList();
            List<EventoInscripcion> lista = (await db.EventosInscripciones.Where(i => ids.Contains(i.Id)).ToListAsync().ConfigureAwait(false))
                .OrderBy(i => i.Id).ToList();
            if (!lista.Any())
            {
                throw NoEncontrado($"No existen las inscripciones del pedido {pedido}.");
            }
            decimal total = 0;
            var eventos = new Dictionary<int, Evento>();
            foreach (EventoInscripcion inscripcion in lista)
            {
                if (!eventos.TryGetValue(inscripcion.EventoId, out Evento evento))
                {
                    evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
                    eventos[evento.Id] = evento;
                }
                total += ReglasModalidadEvento.ImporteDe(inscripcion, evento);
            }
            total = Math.Round(total, 2, MidpointRounding.AwayFromZero);
            EventoInscripcion primera = lista[0];
            string empresa = EmpresaOPorDefecto(primera.Empresa);
            Cliente ficha = await LeerFichaCliente(empresa, Limpiar(primera.Cliente), Limpiar(primera.Contacto)).ConfigureAwait(false);
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(usuario, null));
            RespuestaIniciarPago enlace = await pagos().IniciarPago(new SolicitudPagoTPV
            {
                Empresa = empresa,
                Cliente = Limpiar(primera.Cliente),
                Contacto = Limpiar(ficha.Contacto),
                Importe = total,
                Descripcion = ConceptoPagoPedidoCursos(pedido),
                Correo = null,
                Documento = DocumentoPago(primera.Id),
                Vendedor = Limpiar(ficha.Vendedor)
            }, UsuarioAuditoriaHelper.Resolver(usuario, usuarioAuditoria)).ConfigureAwait(false);

            foreach (EventoInscripcion inscripcion in lista)
            {
                inscripcion.PagoTPVId = enlace.IdPago;
                inscripcion.FormaPago = FormaPagoInscripcionEvento.Tarjeta.ToString();
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
            InscripcionEventoDTO dto = Componer(primera, eventos[primera.EventoId], ficha.Nombre?.Trim());
            dto.UrlPago = enlace.UrlPaginaPago;
            return dto;
        }

        /// <summary>«Pago pedido 930400 cursos»: el pedido en el concepto lo hace enlace del pedido (#679, EnlacesPagoPedido).</summary>
        internal static string ConceptoPagoPedidoCursos(int pedido) => $"Pago pedido {pedido} cursos";

        /// <summary>
        /// NestoAPI#611: llega una señal (#591) por transferencia. Si el cliente tenía una inscripción sin pagar en el evento,
        /// pasa a Pagada con esa señal; si no tenía ninguna, se crea con origen Cobro, ya pagada. Si ya estaba pagada,
        /// solo se le apunta la señal. Pensado para el corte 2 (#612), que es quien lo engancha al marcar la señal.
        /// </summary>
        public async Task<InscripcionEventoDTO> InscribirDesdeTransferencia(int eventoSenalId, string usuario)
        {
            EventoSenal senal = await db.EventosSenales.SingleOrDefaultAsync(s => s.Id == eventoSenalId).ConfigureAwait(false)
                ?? throw NoEncontrado($"No existe la señal {eventoSenalId}.");
            Evento evento = await LeerEvento(senal.EventoId).ConfigureAwait(false);
            string cliente = Limpiar(senal.Cliente);
            string contacto = Limpiar(senal.Contacto);
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            DateTime ahora = reloj();
            // 29/10/26 (primera señal real, cliente 22709): el cobro era un enlace de tarjeta y la inscripción decía «Transferencia».
            // La forma de pago sale del apunte que es la señal (TAR → Tarjeta, EFC → Efectivo, el resto → Transferencia), y el
            // origen es Cobro (no Transferencia): llegó el dinero sin inscripción previa, fuera por donde fuera.
            string formaPagoApunte = null;
            try
            {
                formaPagoApunte = await db.ExtractosCliente
                    .Where(e => e.Nº_Orden == senal.NumOrdenExtracto)
                    .Select(e => e.FormaPago)
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Sin poder leer el apunte, como antes: Transferencia (es solo la etiqueta de la inscripción).
            }
            EventoInscripcion inscripcion = await PagarOInscribir(evento, Limpiar(senal.Empresa), cliente, contacto, OrigenInscripcionEvento.Cobro,
                FormaPagoDeLaSenal(formaPagoApunte), senal.Importe, ahora, usuarioAuditoria, senal.Id).ConfigureAwait(false);
            return Componer(inscripcion, evento, null);
        }

        /// <summary>La forma de pago de la inscripción según la del apunte que es la señal.</summary>
        internal static FormaPagoInscripcionEvento FormaPagoDeLaSenal(string formaPagoApunte)
        {
            string forma = formaPagoApunte?.Trim().ToUpperInvariant();
            if (forma == Constantes.FormasPago.TARJETA)
            {
                return FormaPagoInscripcionEvento.Tarjeta;
            }
            return forma == Constantes.FormasPago.EFECTIVO ? FormaPagoInscripcionEvento.Efectivo : FormaPagoInscripcionEvento.Transferencia;
        }

        /// <summary>
        /// NestoAPI#614: Nesto ha importado de la tienda PrestaShop la compra de un curso (la referencia de Evento.ProductoCurso de un
        /// evento activo y por venir). En vez de un pedido normal, paga la inscripción del cliente (o la crea con origen PrestaShop)
        /// y de ahí sigue el corte 2: pedido del curso, factura exenta y cupón. Sin enlace de pago, la factura queda pendiente de
        /// cobro (SinCobro) y se cobra como los demás pedidos de la tienda. Idempotente: si ya estaba pagada, se devuelve tal cual.
        /// </summary>
        public async Task<InscripcionEventoDTO> InscribirDesdeTienda(CursoTiendaDTO peticion, IPrincipal usuario)
        {
            if (!cursosTiendaEncendido())
            {
                throw new NestoBusinessException($"La compra de cursos desde la tienda PrestaShop está apagada ({InterruptoresEventos.CLAVE_CURSOS_TIENDA}).");
            }
            if (usuario == null || PermisosEventos.ClienteDelToken(usuario) != null)
            {
                throw Prohibido("Solo la casa puede pasar la compra de un curso de la tienda.");
            }
            if (peticion == null || Limpiar(peticion.Cliente) == null)
            {
                throw new NestoBusinessException("Falta el cliente que ha comprado el curso.");
            }
            string producto = Limpiar(peticion.Producto) ?? throw new NestoBusinessException("Falta la referencia del curso.");
            string empresa = EmpresaOPorDefecto(peticion.Empresa);
            string cliente = Limpiar(peticion.Cliente);
            FormaPagoInscripcionEvento forma = FormaPagoInscripcionEvento.Tarjeta;
            if (Limpiar(peticion.FormaPago) != null)
            {
                forma = ReglasInscripcionEvento.FormaPago(peticion.FormaPago) ?? throw new NestoBusinessException(
                    "La forma de pago tiene que ser Tarjeta o Transferencia.");
            }
            decimal importe = Math.Round(peticion.Importe, 2, MidpointRounding.AwayFromZero);
            if (importe < 0)
            {
                throw new NestoBusinessException("El importe del curso no puede ser negativo.");
            }
            DateTime ahora = reloj();
            DateTime fecha = peticion.Fecha ?? ahora;
            string pedidoTienda = Limpiar(peticion.ReferenciaTienda) == null ? "" : $" (pedido {Limpiar(peticion.ReferenciaTienda)} de la tienda)";

            Cliente ficha = await LeerFichaCliente(empresa, cliente, Limpiar(peticion.Contacto)).ConfigureAwait(false);
            string contacto = Limpiar(ficha.Contacto);

            // Carlos (22/10/26): la referencia de la combinación comprada (o la del producto) dice el curso y, con el sufijo NR, la
            // modalidad; si no la dice, el importe. El mismo reconocedor sirve para otros canales.
            CursoReconocido reconocido = ReconocedorCursoComprado.Reconocer(Limpiar(peticion.Combinacion) ?? producto);
            Evento evento;
            if (reconocido.EventoId.HasValue)
            {
                // EVENTO00123 / EVENTO00123NR dicen el evento
                if (peticion.EventoId.HasValue && peticion.EventoId.Value != reconocido.EventoId.Value)
                {
                    throw new NestoBusinessException($"La referencia {producto} es del evento {reconocido.EventoId.Value}, no del {peticion.EventoId.Value}{pedidoTienda}.");
                }
                int id = reconocido.EventoId.Value;
                evento = await db.Eventos.SingleOrDefaultAsync(e => e.Id == id).ConfigureAwait(false);
                if (evento == null || Limpiar(evento.Empresa) != empresa || !evento.Activo || evento.Fecha.Date < fecha.Date)
                {
                    throw NoEncontrado($"El evento {id} de la referencia {producto} no existe, no está activo o ya ha pasado{pedidoTienda}: revise el pedido a mano.");
                }
            }
            else
            {
                // Producto forzado: puede ser de varios eventos (fechas o tiendas distintas). La referencia, en memoria: los char
                // vienen con relleno (los eventos activos son pocos)
                List<Evento> activos = (await db.Eventos.Where(e => e.Empresa == empresa && e.Activo && e.ProductoCurso != null)
                    .ToListAsync().ConfigureAwait(false))
                    .Where(e => e.Fecha.Date >= fecha.Date)
                    .ToList();
                List<Evento> eventos = activos.Where(e => Limpiar(e.ProductoCurso) == reconocido.Producto).ToList();
                if (!eventos.Any() && reconocido.Modalidad.HasValue)
                {
                    // Un producto de Nesto que de verdad acaba en NR: la referencia tal cual, sin modalidad
                    string tal = Limpiar(peticion.Combinacion) ?? producto;
                    eventos = activos.Where(e => Limpiar(e.ProductoCurso) == tal).ToList();
                    if (eventos.Any())
                    {
                        reconocido = new CursoReconocido { Producto = tal };
                    }
                }
                evento = await ElegirEventoDeLaTienda(eventos, peticion.EventoId, cliente, contacto, producto, pedidoTienda).ConfigureAwait(false);
            }
            ModalidadInscripcionEvento modalidad = ReconocedorCursoComprado.Modalidad(reconocido, evento, importe, out bool sinCoincidencia);
            if (sinCoincidencia)
            {
                ElmahHelper.Log(new Exception($"[Cursos de la tienda #614] El cliente {cliente} ha pagado {importe:0.00} € por {producto} " +
                    $"(«{evento.Titulo?.Trim()}»){pedidoTienda} y ni la referencia ni el importe dicen la modalidad: se toma como reembolsable."));
            }
            EventoInscripcion inscripcion = await PagarOInscribir(evento, empresa, cliente, contacto, OrigenInscripcionEvento.PrestaShop,
                forma, importe, fecha, UsuarioDe(usuario), null, modalidad).ConfigureAwait(false);
            return (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento })
                .ConfigureAwait(false)).Single();
        }

        /// <summary>
        /// Con un producto forzado compartido, el evento de la compra: el que diga Nesto (EventoId); si no, el único; si hay
        /// varios, aquel en el que el cliente tiene una inscripción sin pagar; y si no, el más cercano (queda en ELMAH).
        /// </summary>
        private async Task<Evento> ElegirEventoDeLaTienda(List<Evento> eventos, int? eventoId, string cliente, string contacto,
            string producto, string pedidoTienda)
        {
            if (eventoId.HasValue)
            {
                return eventos.FirstOrDefault(e => e.Id == eventoId.Value)
                    ?? throw NoEncontrado($"El evento {eventoId.Value} no está activo y por venir con la referencia {producto}{pedidoTienda}: revise el pedido a mano.");
            }
            if (!eventos.Any())
            {
                throw NoEncontrado($"No hay ningún evento activo y por venir con la referencia {producto}{pedidoTienda}: revise el pedido a mano.");
            }
            if (eventos.Count == 1)
            {
                return eventos[0];
            }
            List<int> ids = eventos.Select(e => e.Id).ToList();
            List<int> conReserva = (await db.EventosInscripciones.Where(i => ids.Contains(i.EventoId) && i.Cliente == cliente)
                .ToListAsync().ConfigureAwait(false))
                .Where(i => Limpiar(i.Contacto) == contacto
                    && (EstadoDe(i) == EstadoInscripcionEvento.Reservada || EstadoDe(i) == EstadoInscripcionEvento.Caducada))
                .Select(i => i.EventoId).Distinct().ToList();
            if (conReserva.Count == 1)
            {
                return eventos.Single(e => e.Id == conReserva[0]);
            }
            Evento cercano = eventos.OrderBy(e => e.Fecha).ThenBy(e => e.Id).First();
            ElmahHelper.Log(new Exception($"[Cursos de la tienda #614] {producto} es de {eventos.Count} eventos (" +
                string.Join(", ", eventos.OrderBy(e => e.Fecha).Select(e => $"{e.Id} del {e.Fecha:dd/MM/yyyy}")) +
                $") y el cliente {cliente} no tiene reserva en uno solo{pedidoTienda}: se inscribe en el más cercano, el {cercano.Id}."));
            return cercano;
        }

        /// <summary>
        /// El núcleo de las inscripciones que llegan ya pagadas (señal por transferencia, compra en la tienda): si el cliente ya
        /// estaba pagado en el evento, esa (con la señal apuntada si no la tenía); si tenía una sin pagar, se paga; si no tenía
        /// ninguna, se crea con <paramref name="origen"/> y se paga.
        /// </summary>
        private async Task<EventoInscripcion> PagarOInscribir(Evento evento, string empresa, string cliente, string contacto, OrigenInscripcionEvento origen,
            FormaPagoInscripcionEvento forma, decimal importe, DateTime fecha, string usuarioAuditoria, int? eventoSenalId,
            ModalidadInscripcionEvento? modalidad = null)
        {
            DateTime ahora = reloj();
            List<EventoInscripcion> delCliente = (await db.EventosInscripciones
                .Where(i => i.EventoId == evento.Id && i.Cliente == cliente).ToListAsync().ConfigureAwait(false))
                .Where(i => Limpiar(i.Contacto) == contacto)
                .ToList();

            EventoInscripcion yaPagada = delCliente.FirstOrDefault(i => EstadoDe(i) != EstadoInscripcionEvento.Reservada
                && EstadoDe(i) != EstadoInscripcionEvento.Caducada && EstadoDe(i) != EstadoInscripcionEvento.Anulada);
            if (yaPagada != null)
            {
                if (eventoSenalId.HasValue && yaPagada.EventoSenalId == null)
                {
                    yaPagada.EventoSenalId = eventoSenalId;
                    yaPagada.Usuario = usuarioAuditoria;
                    yaPagada.FechaModificacion = ahora;
                    await db.SaveChangesAsync().ConfigureAwait(false);
                }
                return yaPagada;
            }

            EventoInscripcion pendiente = delCliente
                .Where(i => EstadoDe(i) == EstadoInscripcionEvento.Reservada || EstadoDe(i) == EstadoInscripcionEvento.Caducada)
                .OrderBy(i => EstadoDe(i) == EstadoInscripcionEvento.Reservada ? 0 : 1).ThenByDescending(i => i.FechaCreacion)
                .FirstOrDefault();
            bool nueva = false;
            if (pendiente == null)
            {
                pendiente = new EventoInscripcion
                {
                    EventoId = evento.Id,
                    Empresa = empresa,
                    Cliente = cliente,
                    Contacto = contacto,
                    Origen = origen.ToString(),
                    Estado = EstadoInscripcionEvento.Reservada.ToString(),
                    FechaLimitePago = null,
                    // NestoAPI#690: la que se ha comprado o, si no se sabe, la modalidad cuyo importe coincide con lo cobrado (si
                    // no, la reembolsable, como hasta ahora)
                    Modalidad = (modalidad ?? ReglasModalidadEvento.PorImporte(evento, importe)).ToString(),
                    UsuarioCreacion = usuarioAuditoria,
                    FechaCreacion = ahora,
                    Usuario = usuarioAuditoria,
                    FechaModificacion = ahora
                };
                db.EventosInscripciones.Add(pendiente);
                nueva = true;
            }
            else if (modalidad.HasValue)
            {
                // La que se ha comprado manda sobre la que eligió al reservar
                pendiente.Modalidad = modalidad.Value.ToString();
            }
            await Pagar(pendiente, evento, forma, importe, fecha, usuarioAuditoria, eventoSenalId).ConfigureAwait(false);
            if (nueva)
            {
                // NestoAPI#746: la pagada entra aunque el evento esté lleno; si ahora lo está, aviso a las reservas sin pagar
                await AvisarSiSeLlena(evento).ConfigureAwait(false);
            }
            return pendiente;
        }

        /// <summary>Pasa a Pagada, guarda y llama al enganche del corte 2 (sus fallos no deshacen el pago: van a ELMAH).</summary>
        private async Task Pagar(EventoInscripcion inscripcion, Evento evento, FormaPagoInscripcionEvento forma, decimal importe,
            DateTime fecha, string usuario, int? eventoSenalId)
        {
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            if (!ReglasInscripcionEvento.PuedePasar(estado, EstadoInscripcionEvento.Pagada) || estado == EstadoInscripcionEvento.Pagada)
            {
                throw new NestoBusinessException(
                    $"La inscripción está {ReglasInscripcionEvento.Texto(estado).ToLowerInvariant()}: no se puede marcar como pagada.");
            }
            AnotarPago(inscripcion, forma, importe, fecha, usuario, eventoSenalId);
            await db.SaveChangesAsync().ConfigureAwait(false);
            await TrasPagar(inscripcion, evento, estado).ConfigureAwait(false);
        }

        /// <summary>
        /// Lo que viene después de guardar la inscripción como Pagada (el núcleo común de <see cref="Pagar"/> y del cobro en Cajas):
        /// el corte 2 (pedido, factura, liquidación, cupón; sus fallos van a ELMAH), los avisos que ya le tocaban y, si estaba
        /// caducada, el aviso de pago fuera de plazo.
        /// </summary>
        private async Task TrasPagar(EventoInscripcion inscripcion, Evento evento, EstadoInscripcionEvento estado)
        {
            await ProcesarPagada(inscripcion, evento).ConfigureAwait(false);
            // NestoAPI#875: pagada ya espera al evento: si su recordatorio ya habría salido, el suyo ahora
            EncolarAvisos(inscripcion);
            if (estado == EstadoInscripcionEvento.Caducada)
            {
                // NestoAPI#746: pagada fuera de plazo: el dinero manda (recupera la plaza aunque el evento quede por encima de
                // sus plazas); Administración decide, y las reservas sin pagar reciben el aviso si ahora está lleno.
                await AvisarFueraDePlazo(inscripcion, evento, estado).ConfigureAwait(false);
                await AvisarSiSeLlena(evento).ConfigureAwait(false);
            }
        }

        private void AnotarPago(EventoInscripcion inscripcion, FormaPagoInscripcionEvento forma, decimal importe, DateTime fecha, string usuario,
            int? eventoSenalId)
        {
            Cambiar(inscripcion, EstadoInscripcionEvento.Pagada, usuario);
            inscripcion.FormaPago = forma.ToString();
            inscripcion.ImportePagado = importe;
            inscripcion.FechaPago = fecha;
            inscripcion.UsuarioPago = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            if (eventoSenalId.HasValue)
            {
                inscripcion.EventoSenalId = eventoSenalId;
            }
        }

        /// <summary>El enganche del corte 2 con la inscripción ya guardada como Pagada (sus fallos no deshacen el pago: van a ELMAH).</summary>
        private async Task ProcesarPagada(EventoInscripcion inscripcion, Evento evento)
        {
            try
            {
                await procesador.Procesar(inscripcion, evento).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Inscripciones #611] La inscripción {inscripcion.Id} está pagada, pero ha fallado lo que " +
                    $"viene después (corte 2): {ex.Message}", ex));
            }
        }

        // ---------------- NestoAPI#612: facturación del curso ----------------

        /// <summary>
        /// Relanza a mano la facturación del curso (pedido, factura exenta, liquidación de la señal) desde donde se quedó: lo
        /// hecho no se repite. Quien puede marcar pagos (la tienda del evento, Administración, Dirección). 400 con el motivo
        /// si no se puede automatizar o si falla; con el interruptor apagado, 400.
        /// </summary>
        public async Task<InscripcionEventoDTO> FacturarCurso(int id, IPrincipal usuario)
        {
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            ComprobarPuedeMantener(usuario, evento, paraMarcarPagada: true);
            ComprobarQueNoEsGratuita(inscripcion, evento);
            if (!(procesador is IConfirmadorSenalEvento confirmador))
            {
                throw new NestoBusinessException("La facturación automática de los cursos no está disponible.");
            }
            _ = await confirmador.ConfirmarSenal(inscripcion, evento, aMano: true).ConfigureAwait(false);
            return (await Completar(new List<EventoInscripcion> { inscripcion }, new Dictionary<int, Evento> { [evento.Id] = evento })
                .ConfigureAwait(false)).Single();
        }

        /// <summary>
        /// Lo que no terminó (job diario): las que fallaron, desde donde se quedaron, hasta <see cref="ConfirmadorSenalEvento.MAX_INTENTOS_AUTOMATICOS"/>
        /// intentos; y las facturadas sin cupón (corte 3). Devuelve cuántas se han relanzado.
        /// </summary>
        internal async Task<int> ReintentarFacturacionCursos()
        {
            if (facturacion == null || !(procesador is ConfirmadorSenalEvento confirmador) || !confirmador.Encendido)
            {
                return 0;
            }
            List<int> ids = (await facturacion.ConError(ConfirmadorSenalEvento.MAX_INTENTOS_AUTOMATICOS).ConfigureAwait(false) ?? new List<int>())
                .Concat(await facturacion.FacturadasSinCupon().ConfigureAwait(false) ?? new List<int>())
                .Distinct().ToList();
            int relanzadas = 0;
            foreach (int id in ids)
            {
                try
                {
                    EventoInscripcion inscripcion = await db.EventosInscripciones.SingleOrDefaultAsync(i => i.Id == id).ConfigureAwait(false);
                    if (inscripcion == null || !ReglasInscripcionEvento.EN_LISTA_ASISTENCIA.Contains(EstadoDe(inscripcion)))
                    {
                        continue;
                    }
                    Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
                    _ = await confirmador.ConfirmarSenal(inscripcion, evento, aMano: false).ConfigureAwait(false);
                    relanzadas++;
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Cursos #612] No se ha podido relanzar la facturación del curso de la inscripción {id}: {ex.Message}", ex));
                }
            }
            return relanzadas;
        }

        // ---------------- NestoAPI#690: confirmación de asistencia ----------------

        /// <summary>
        /// «Confirmo asistencia» / «No podré ir». El cliente de la tienda (token de TNV), solo por las suyas (Origen Cliente); la
        /// tienda del evento, Administración o Dirección, por cualquiera (Origen Tienda). Independiente del pago: no anula ni
        /// devuelve nada. Hasta el día del evento; se puede cambiar de respuesta.
        /// </summary>
        public async Task<InscripcionEventoDTO> ConfirmarAsistencia(int id, ConfirmarAsistenciaDTO peticion, IPrincipal usuario)
        {
            RespuestaAsistenciaEvento respuesta = ReglasAsistenciaEvento.Respuesta(peticion?.Respuesta)
                ?? throw new NestoBusinessException("Indique la respuesta: Confirma o NoPodraIr.");
            EventoInscripcion inscripcion = await LeerInscripcion(id).ConfigureAwait(false);
            Evento evento = await LeerEvento(inscripcion.EventoId).ConfigureAwait(false);
            string clienteDelToken = PermisosEventos.ClienteDelToken(usuario);
            OrigenRespuestaAsistenciaEvento origen;
            if (clienteDelToken != null)
            {
                if (clienteDelToken != Limpiar(inscripcion.Cliente))
                {
                    throw Prohibido("Solo puede contestar por sus inscripciones.");
                }
                origen = OrigenRespuestaAsistenciaEvento.Cliente;
            }
            else
            {
                ComprobarPuedeMantener(usuario, evento, paraMarcarPagada: true);
                origen = OrigenRespuestaAsistenciaEvento.Tienda;
            }
            string motivo = MotivoNoPuedeContestar(inscripcion, evento);
            if (motivo != null)
            {
                throw new NestoBusinessException(motivo);
            }
            await Contestar(inscripcion, evento, respuesta, origen, UsuarioDe(usuario)).ConfigureAwait(false);
            InscripcionEventoDTO dto = Componer(inscripcion, evento, null);
            dto.Asistentes = ReglasAsistentesEvento.De(inscripcion.Id,
                await RepositorioAsistentesEventos.LeerSinFallar(AsistentesInscripciones, new[] { inscripcion.Id }).ConfigureAwait(false));
            return dto;
        }

        /// <summary>
        /// Decisión de Carlos (22/10/26): «No podré ir» LIBERA la plaza.
        /// <list type="bullet">
        /// <item>Sin pagar (Reservada): se anula (no hay dinero de por medio y el enlace de pago deja de valer).</item>
        /// <item>Pagada, Facturada o gratuita (Inscrita): la inscripción se queda como está (el dinero no se toca) pero deja de
        /// ocupar plaza (<see cref="ReglasInscripcionEvento.OcupaPlaza"/>). Si cambia de idea y confirma, recupera su plaza
        /// si todavía queda alguna. Las reglas de su modalidad no cambian: no hay devolución de la señal en ninguna (épica #610:
        /// «si no viene, lo pierde»); la Reembolsable pierde el cupón cuando la lista le marca «No asistió» (#613), y si nadie
        /// pasa lista el job la marca «No asistió», no «Asistió».</item>
        /// </list>
        /// </summary>
        private async Task Contestar(EventoInscripcion inscripcion, Evento evento, RespuestaAsistenciaEvento respuesta,
            OrigenRespuestaAsistenciaEvento origen, string usuario)
        {
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            if (respuesta == RespuestaAsistenciaEvento.Confirma && !OcupaPlaza(inscripcion) && evento.Plazas.HasValue)
            {
                // Vuelve a ocupar plaza: solo si queda alguna (la suya la puede haber cogido otro). NestoAPI#811: tantas como
                // asistentes tiene la inscripción.
                List<EventoInscripcion> otras = (await db.EventosInscripciones.Where(i => i.EventoId == evento.Id).ToListAsync().ConfigureAwait(false))
                    .Where(i => i.Id != inscripcion.Id && OcupaPlaza(i)).ToList();
                Dictionary<int, int> asistentes = await RepositorioAsistentesEventos.LeerSinFallar(AsistentesInscripciones,
                    otras.Select(i => i.Id).Concat(new[] { inscripcion.Id })).ConfigureAwait(false);
                int ocupadas = ReglasAsistentesEvento.PlazasOcupadas(otras, asistentes);
                int suyos = ReglasAsistentesEvento.De(inscripcion.Id, asistentes);
                if (!ReglasAsistentesEvento.Caben(evento, ocupadas, suyos))
                {
                    int libres = ReglasAsistentesEvento.Libres(evento, ocupadas) ?? 0;
                    throw new NestoBusinessException(libres > 0
                        ? ReglasAsistentesEvento.MensajeNoCabenAlConfirmar(evento, libres, suyos)
                        : $"Lo sentimos: ya no quedan plazas en «{evento.Titulo?.Trim()}». " +
                          "Su plaza quedó libre cuando nos dijo que no podría ir.");
                }
            }
            ApuntarRespuesta(inscripcion, respuesta, origen, usuario);
            if (respuesta == RespuestaAsistenciaEvento.NoPodraIr && estado == EstadoInscripcionEvento.Reservada)
            {
                Cambiar(inscripcion, EstadoInscripcionEvento.Anulada, usuario);
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        public async Task<ResultadoAsistenciaEnlace> LeerAsistenciaConClave(Guid clave)
        {
            (EventoInscripcion inscripcion, Evento evento) = await LeerPorClave(clave).ConfigureAwait(false);
            if (inscripcion == null)
            {
                return new ResultadoAsistenciaEnlace { Existe = false, Mensaje = "Este enlace ya no es válido." };
            }
            ResultadoAsistenciaEnlace resultado = Resultado(evento);
            resultado.Mensaje = MotivoNoPuedeContestar(inscripcion, evento);
            return resultado;
        }

        public async Task<ResultadoAsistenciaEnlace> ConfirmarAsistenciaConClave(Guid clave, string respuesta)
        {
            (EventoInscripcion inscripcion, Evento evento) = await LeerPorClave(clave).ConfigureAwait(false);
            if (inscripcion == null)
            {
                return new ResultadoAsistenciaEnlace { Existe = false, Mensaje = "Este enlace ya no es válido." };
            }
            ResultadoAsistenciaEnlace resultado = Resultado(evento);
            RespuestaAsistenciaEvento? leida = ReglasAsistenciaEvento.Respuesta(respuesta);
            if (!leida.HasValue)
            {
                resultado.Mensaje = "Elija «Confirmo asistencia» o «No podré ir».";
                return resultado;
            }
            string motivo = MotivoNoPuedeContestar(inscripcion, evento);
            if (motivo != null)
            {
                resultado.Mensaje = motivo;
                return resultado;
            }
            bool sinPagar = EstadoDe(inscripcion) == EstadoInscripcionEvento.Reservada;
            // Sin usuario: queda que fue el cliente por el enlace del correo
            try
            {
                await Contestar(inscripcion, evento, leida.Value, OrigenRespuestaAsistenciaEvento.Cliente, USUARIO_ENLACE_CORREO).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                resultado.Mensaje = ex.Message;
                return resultado;
            }
            resultado.Apuntada = true;
            resultado.Mensaje = leida.Value == RespuestaAsistenciaEvento.Confirma
                ? $"Gracias: queda confirmada su asistencia a «{resultado.Evento}» el {resultado.FechaEvento:dd/MM/yyyy}{(resultado.HoraInicio != null ? " a las " + resultado.HoraInicio : "")}. Le esperamos."
                : sinPagar
                    ? $"Gracias por avisarnos: queda anulada su inscripción a «{resultado.Evento}» y su plaza queda libre."
                    : $"Gracias por avisarnos: queda apuntado que no podrá ir a «{resultado.Evento}» y su plaza queda libre. Si cambia de idea, puede confirmar con el mismo enlace mientras queden plazas.";
            return resultado;
        }

        private async Task<(EventoInscripcion, Evento)> LeerPorClave(Guid clave)
        {
            if (clave == Guid.Empty)
            {
                return (null, null);
            }
            Guid? buscada = clave;
            EventoInscripcion inscripcion = await db.EventosInscripciones.FirstOrDefaultAsync(i => i.ClaveAsistencia == buscada).ConfigureAwait(false);
            if (inscripcion == null)
            {
                return (null, null);
            }
            Evento evento = await db.Eventos.SingleOrDefaultAsync(e => e.Id == inscripcion.EventoId).ConfigureAwait(false);
            return evento == null ? (null, null) : (inscripcion, evento);
        }

        private static ResultadoAsistenciaEnlace Resultado(Evento evento) => new ResultadoAsistenciaEnlace
        {
            Existe = true,
            Evento = evento.Titulo?.Trim(),
            FechaEvento = evento.Fecha.Date,
            HoraInicio = ReglasModalidadEvento.EscribirHora(evento.HoraInicio)
        };

        /// <summary>Null si todavía se puede contestar; si no, por qué (de usted, para el cliente y para la tienda).</summary>
        internal string MotivoNoPuedeContestar(EventoInscripcion inscripcion, Evento evento)
        {
            EstadoInscripcionEvento estado = EstadoDe(inscripcion);
            if (!ReglasInscripcionEvento.PUEDEN_CONFIRMAR_ASISTENCIA.Contains(estado))
            {
                return $"La inscripción a «{evento.Titulo?.Trim()}» está {ReglasInscripcionEvento.Texto(estado).ToLowerInvariant()}: ya no se puede contestar.";
            }
            if (evento.Fecha.Date < reloj().Date)
            {
                return $"«{evento.Titulo?.Trim()}» ya ha pasado.";
            }
            return null;
        }

        private void ApuntarRespuesta(EventoInscripcion inscripcion, RespuestaAsistenciaEvento respuesta, OrigenRespuestaAsistenciaEvento origen, string usuario)
        {
            DateTime ahora = reloj();
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            inscripcion.AsistenciaRespuesta = respuesta.ToString();
            inscripcion.AsistenciaFecha = ahora;
            inscripcion.AsistenciaUsuario = usuarioAuditoria;
            inscripcion.AsistenciaOrigen = origen.ToString();
            inscripcion.Usuario = usuarioAuditoria;
            inscripcion.FechaModificacion = ahora;
        }

        // ---------------- NestoAPI#690: recordatorio ----------------

        /// <summary>
        /// Las inscripciones a las que les toca el recordatorio hoy: las que esperan al evento (pagadas o gratuitas) de los
        /// eventos activos de dentro de <paramref name="diasAntes"/> días y, si un día no corrió el job, también las de antes
        /// de esa fecha (mañana), sin recordatorio todavía. A cada una le pone su clave para el enlace del correo.
        /// </summary>
        internal async Task<List<KeyValuePair<Evento, List<EventoInscripcion>>>> PendientesDeRecordatorio(int diasAntes)
        {
            DateTime hoy = reloj().Date;
            DateTime desde = hoy.AddDays(1);
            DateTime hasta = hoy.AddDays(diasAntes);
            List<Evento> eventos = await db.Eventos
                .Where(e => e.Activo && e.Fecha >= desde && e.Fecha <= hasta)
                .ToListAsync().ConfigureAwait(false);
            var resultado = new List<KeyValuePair<Evento, List<EventoInscripcion>>>();
            if (!eventos.Any())
            {
                return resultado;
            }
            List<int> ids = eventos.Select(e => e.Id).ToList();
            List<string> estados = ReglasInscripcionEvento.ESPERAN_AL_EVENTO.Select(e => e.ToString()).ToList();
            List<EventoInscripcion> inscripciones = await db.EventosInscripciones
                .Where(i => ids.Contains(i.EventoId) && estados.Contains(i.Estado) && i.RecordatorioEnviado == null)
                .ToListAsync().ConfigureAwait(false);
            bool cambios = false;
            foreach (Evento evento in eventos.OrderBy(e => e.Fecha))
            {
                // Quien ya dijo «No podré ir» ha liberado su plaza: no se le recuerda
                List<EventoInscripcion> suyas = inscripciones.Where(i => i.EventoId == evento.Id && OcupaPlaza(i)).ToList();
                if (!suyas.Any())
                {
                    continue;
                }
                foreach (EventoInscripcion inscripcion in suyas.Where(i => i.ClaveAsistencia == null))
                {
                    inscripcion.ClaveAsistencia = Guid.NewGuid();
                    cambios = true;
                }
                resultado.Add(new KeyValuePair<Evento, List<EventoInscripcion>>(evento, suyas));
            }
            if (cambios)
            {
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            return resultado;
        }

        /// <summary>Apunta que ya salió el recordatorio (una sola vez por inscripción).</summary>
        internal async Task MarcarRecordatorioEnviado(IEnumerable<EventoInscripcion> inscripciones)
        {
            DateTime ahora = reloj();
            foreach (EventoInscripcion inscripcion in inscripciones ?? Enumerable.Empty<EventoInscripcion>())
            {
                inscripcion.RecordatorioEnviado = ahora;
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        // ---------------- Decisión de Carlos (22/10/26): plazo de pago de las reservas ----------------

        /// <summary>
        /// Las reservas sin pagar a las que toca avisar hoy de que su plaza se libera: eventos activos por venir, sin aviso todavía
        /// y con el último día para pagar (<see cref="ReglasInscripcionEvento.LimitePagoEfectivo"/>) a dos días o menos. Con la
        /// fecha en que se liberará (el día después del límite, y nunca antes de mañana: siempre se avisa antes de liberar) y
        /// el enlace de pago si lo tiene.
        /// </summary>
        internal async Task<List<AvisoPagoInscripcion>> PendientesDeAvisoPago()
        {
            DateTime hoy = reloj().Date;
            List<KeyValuePair<Evento, EventoInscripcion>> reservas = await ReservasVivas(hoy).ConfigureAwait(false);
            var avisos = new List<AvisoPagoInscripcion>();
            foreach (KeyValuePair<Evento, EventoInscripcion> r in reservas.Where(r => r.Value.AvisoPagoEnviado == null))
            {
                DateTime? limite = ReglasInscripcionEvento.LimitePagoEfectivo(r.Value, r.Key);
                if (limite == null || hoy < limite.Value.AddDays(-ReglasInscripcionEvento.DIAS_AVISO_ANTES_DE_VENCER))
                {
                    continue;
                }
                DateTime liberacion = (limite.Value < hoy ? hoy : limite.Value).AddDays(1);
                avisos.Add(new AvisoPagoInscripcion { Evento = r.Key, Inscripcion = r.Value, FechaLimite = limite.Value, FechaLiberacion = liberacion });
            }
            // Sugerencia 1777: sin el enlace anulado al cambiar la forma de pago (la de transferencia lleva los datos de la cuenta)
            List<int> pagos = avisos.Where(a => ReglaCambiarFormaPagoInscripcion.PagaConEnlace(a.Inscripcion)).Select(a => a.Inscripcion.PagoTPVId.Value).Distinct().ToList();
            if (pagos.Any())
            {
                Dictionary<int, Guid> tokens = (await db.PagosTPV.Where(p => pagos.Contains(p.Id))
                    .Select(p => new { p.Id, p.TokenAcceso, p.Estado }).ToListAsync().ConfigureAwait(false))
                    .Where(p => EnlaceSePuedePagar(p.Estado))
                    .ToDictionary(p => p.Id, p => p.TokenAcceso);
                foreach (AvisoPagoInscripcion aviso in avisos.Where(a => ReglaCambiarFormaPagoInscripcion.PagaConEnlace(a.Inscripcion)))
                {
                    if (tokens.TryGetValue(aviso.Inscripcion.PagoTPVId.Value, out Guid token))
                    {
                        aviso.UrlPago = URL_PAGINA_PAGO + token;
                    }
                }
            }
            return avisos;
        }

        /// <summary>Apunta que ya salió el aviso de pago (una sola vez por inscripción).</summary>
        internal async Task MarcarAvisoPagoEnviado(IEnumerable<EventoInscripcion> inscripciones)
        {
            DateTime ahora = reloj();
            foreach (EventoInscripcion inscripcion in inscripciones ?? Enumerable.Empty<EventoInscripcion>())
            {
                inscripcion.AvisoPagoEnviado = ahora;
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Pasado el último día para pagar, la reserva avisada (el aviso salió otro día) se libera: pasa a Caducada, el mismo
        /// estado que la del plazo de siempre (no ocupa plaza y, si paga tarde, el dinero manda). Las que vencen por la fecha
        /// guardada las sigue caducando el job de las 7:55 (<see cref="CaducarVencidas"/>), avisadas o no, como hasta ahora.
        /// </summary>
        internal async Task<List<InscripcionEventoDTO>> LiberarReservasVencidas()
        {
            DateTime hoy = reloj().Date;
            List<KeyValuePair<Evento, EventoInscripcion>> reservas = await ReservasVivas(hoy).ConfigureAwait(false);
            List<KeyValuePair<Evento, EventoInscripcion>> vencidas = reservas
                .Where(r => r.Value.AvisoPagoEnviado.HasValue && r.Value.AvisoPagoEnviado.Value.Date < hoy)
                .Where(r => ReglasInscripcionEvento.LimitePagoEfectivo(r.Value, r.Key) is DateTime limite && limite < hoy)
                .ToList();
            if (!vencidas.Any())
            {
                return new List<InscripcionEventoDTO>();
            }
            foreach (KeyValuePair<Evento, EventoInscripcion> r in vencidas)
            {
                Cambiar(r.Value, EstadoInscripcionEvento.Caducada, USUARIO_AUTOMATICO);
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
            Dictionary<int, Evento> eventos = vencidas.GroupBy(r => r.Key.Id).ToDictionary(g => g.Key, g => g.First().Key);
            return await Completar(vencidas.Select(r => r.Value).ToList(), eventos).ConfigureAwait(false);
        }

        /// <summary>Las reservas sin pagar (que no dijeron «No podré ir») de los eventos activos de hoy en adelante.</summary>
        private async Task<List<KeyValuePair<Evento, EventoInscripcion>>> ReservasVivas(DateTime hoy)
        {
            // Novedades 1233: red de seguridad. Las reservas de un evento que HOY es gratuito no se avisan ni se liberan (al pasar a
            // gratuito ya se convierten en Inscrita; si quedara alguna, no se le pide pagar lo que ya no se cobra).
            List<Evento> eventos = (await db.Eventos.Where(e => e.Activo && e.Fecha >= hoy).ToListAsync().ConfigureAwait(false))
                .Where(e => !ReglasModalidadEvento.EsGratuito(e)).ToList();
            if (!eventos.Any())
            {
                return new List<KeyValuePair<Evento, EventoInscripcion>>();
            }
            List<int> ids = eventos.Select(e => e.Id).ToList();
            string reservada = EstadoInscripcionEvento.Reservada.ToString();
            List<EventoInscripcion> inscripciones = await db.EventosInscripciones
                .Where(i => ids.Contains(i.EventoId) && i.Estado == reservada).ToListAsync().ConfigureAwait(false);
            return inscripciones.Where(OcupaPlaza)
                .Select(i => new KeyValuePair<Evento, EventoInscripcion>(eventos.First(e => e.Id == i.EventoId), i))
                .ToList();
        }

        // ---------------- Lista de asistencia ----------------

        /// <summary>
        /// La tienda del evento (o Dirección) pasa lista desde el día del evento: las inscripciones pagadas que vienen en
        /// <see cref="AsistenciaEventoDTO.Asistentes"/> pasan a Asistio y el resto de pagadas a NoAsistio (pierden el cupón,
        /// corte 3). Se puede repetir para corregirla.
        /// </summary>
        public async Task<List<InscripcionEventoDTO>> PasarLista(int eventoId, AsistenciaEventoDTO peticion, IPrincipal usuario)
        {
            Evento evento = await LeerEvento(eventoId).ConfigureAwait(false);
            ComprobarPuedeMantener(usuario, evento);
            DateTime ahora = reloj();
            // NestoAPI#908: en un evento online nadie «viene»: no se pasa lista (el job da por asistidas a las pagadas)
            string online = ReglasListaAsistencia.MotivoNoSePasaLista(evento);
            if (online != null)
            {
                throw new NestoBusinessException(online, new ErrorContext { ErrorCode = ReglasListaAsistencia.ERROR_EVENTO_ONLINE });
            }
            if (evento.Fecha.Date > ahora.Date)
            {
                throw new NestoBusinessException($"El evento «{evento.Titulo?.Trim()}» es el {evento.Fecha:dd/MM/yyyy}: la lista se pasa desde ese día.");
            }

            HashSet<int> vinieron = new HashSet<int>(peticion?.Asistentes ?? new List<int>());
            List<EventoInscripcion> inscripciones = await db.EventosInscripciones
                .Where(i => i.EventoId == eventoId).ToListAsync().ConfigureAwait(false);
            List<EventoInscripcion> enLista = inscripciones
                .Where(i => ReglasInscripcionEvento.EN_LISTA_ASISTENCIA.Contains(EstadoDe(i))).ToList();

            List<int> ajenas = vinieron.Where(id => !inscripciones.Any(i => i.Id == id)).ToList();
            if (ajenas.Any())
            {
                throw new NestoBusinessException($"Estas inscripciones no son del evento «{evento.Titulo?.Trim()}»: {string.Join(", ", ajenas)}.");
            }
            List<EventoInscripcion> sinPagar = inscripciones.Where(i => vinieron.Contains(i.Id) && !enLista.Contains(i)).ToList();
            if (sinPagar.Any())
            {
                throw new NestoBusinessException("Estas inscripciones no están pagadas; márquelas como pagadas antes de pasar lista: " +
                    string.Join(", ", sinPagar.Select(i => $"{i.Id} ({Limpiar(i.Cliente)}, {ReglasInscripcionEvento.Texto(EstadoDe(i)).ToLowerInvariant()})")) + ".");
            }
            // NestoAPI#908: una lista sin nadie marcado deja a todas sin cupón: solo con un «confirmo» expreso
            string confirmar = ReglasListaAsistencia.MotivoConfirmar(enLista.Count, enLista.Count(i => vinieron.Contains(i.Id)), peticion?.Confirmar == true);
            if (confirmar != null)
            {
                throw new NestoBusinessException(confirmar, new ErrorContext { ErrorCode = ReglasListaAsistencia.ERROR_SIN_ASISTENTES }
                    .WithData("perderanElCupon", enLista.Count))
                { StatusCode = HttpStatusCode.Conflict, IsWarning = true };
            }

            string usuarioAuditoria = UsuarioDe(usuario);
            foreach (EventoInscripcion inscripcion in enLista)
            {
                Cambiar(inscripcion, vinieron.Contains(inscripcion.Id) ? EstadoInscripcionEvento.Asistio : EstadoInscripcionEvento.NoAsistio,
                    usuarioAuditoria);
            }
            evento.FechaListaAsistencia = ahora;
            await db.SaveChangesAsync().ConfigureAwait(false);

            // NestoAPI#613: quien no vino pierde el cupón; si se corrige la lista y sí vino, lo recupera. Si falla, la lista
            // queda pasada igual y el error va a ELMAH.
            if (aplicarAsistenciaCupones != null)
            {
                try
                {
                    await aplicarAsistenciaCupones(enLista.Select(i => new KeyValuePair<int, bool>(i.Id, vinieron.Contains(i.Id))).ToList(),
                        usuarioAuditoria).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Cupones #613] La lista del evento {evento.Id} está pasada, pero no se han podido anular o " +
                        $"recuperar los cupones: {ex.Message}", ex));
                }
            }

            List<InscripcionEventoDTO> lista = await Completar(inscripciones, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false);
            await RellenarBaseImponibleDia(lista, evento).ConfigureAwait(false);
            return lista.OrderBy(i => OrdenEstado(i.Estado)).ThenBy(i => i.Nombre).ToList();
        }

        // ---------------- Jobs ----------------

        /// <summary>Las Reservada con la fecha límite pasada pasan a Caducada. Devuelve las caducadas (para avisar a quien las creó).</summary>
        internal async Task<List<InscripcionEventoDTO>> CaducarVencidas()
        {
            DateTime ahora = reloj();
            DateTime hoy = ahora.Date;
            string reservada = EstadoInscripcionEvento.Reservada.ToString();
            List<EventoInscripcion> vencidas = (await db.EventosInscripciones
                .Where(i => i.Estado == reservada && i.FechaLimitePago < hoy).ToListAsync().ConfigureAwait(false))
                .Where(i => ReglasInscripcionEvento.EstaCaducada(i.FechaLimitePago, hoy))
                .ToList();
            if (vencidas.Any())
            {
                // Novedades 1233: red de seguridad. No se caduca una reserva de un evento que HOY es gratuito.
                List<int> idsEventos = vencidas.Select(i => i.EventoId).Distinct().ToList();
                HashSet<int> gratuitos = new HashSet<int>((await db.Eventos.Where(e => idsEventos.Contains(e.Id)).ToListAsync().ConfigureAwait(false))
                    .Where(ReglasModalidadEvento.EsGratuito).Select(e => e.Id));
                vencidas = vencidas.Where(i => !gratuitos.Contains(i.EventoId)).ToList();
            }
            if (!vencidas.Any())
            {
                return new List<InscripcionEventoDTO>();
            }
            foreach (EventoInscripcion inscripcion in vencidas)
            {
                Cambiar(inscripcion, EstadoInscripcionEvento.Caducada, USUARIO_AUTOMATICO);
            }
            await db.SaveChangesAsync().ConfigureAwait(false);
            return await Completar(vencidas, null).ConfigureAwait(false);
        }

        /// <summary>Cuántos días atrás mira el job los eventos sin lista (por si un día no corre).</summary>
        internal const int DIAS_ATRAS_SIN_LISTA = 7;

        /// <summary>
        /// Eventos ya pasados (de ayer hacia atrás) en los que nadie ha pasado lista: todas las pagadas se dan por asistidas
        /// (no se bloquea a los clientes) y se apunta la fecha de la lista. Devuelve cada evento con las que se han marcado,
        /// para avisar a su tienda. Los eventos sin nadie pagado no se tocan.
        /// </summary>
        internal async Task<List<KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>>> DarPorAsistidosSinLista()
        {
            DateTime ahora = reloj();
            DateTime hoy = ahora.Date;
            DateTime desde = hoy.AddDays(-DIAS_ATRAS_SIN_LISTA);
            List<Evento> eventos = await db.Eventos
                .Where(e => e.Fecha < hoy && e.Fecha >= desde && e.FechaListaAsistencia == null)
                .ToListAsync().ConfigureAwait(false);
            var resultado = new List<KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>>();
            if (!eventos.Any())
            {
                return resultado;
            }
            List<int> ids = eventos.Select(e => e.Id).ToList();
            List<string> pagadas = ReglasInscripcionEvento.ESPERAN_AL_EVENTO.Select(e => e.ToString()).ToList();
            List<EventoInscripcion> inscripciones = await db.EventosInscripciones
                .Where(i => ids.Contains(i.EventoId) && pagadas.Contains(i.Estado)).ToListAsync().ConfigureAwait(false);
            var noVinieron = new List<int>();

            foreach (Evento evento in eventos.Where(e => e.Fecha.Date < hoy).OrderBy(e => e.Fecha))
            {
                List<EventoInscripcion> suyas = inscripciones.Where(i => i.EventoId == evento.Id).ToList();
                if (!suyas.Any())
                {
                    continue;
                }
                foreach (EventoInscripcion inscripcion in suyas)
                {
                    // Decisión de Carlos (22/10/26): quien dijo «No podré ir» no se da por asistido (pierde el cupón, #613)
                    bool avisoQueNoVenia = !OcupaPlaza(inscripcion);
                    Cambiar(inscripcion, avisoQueNoVenia ? EstadoInscripcionEvento.NoAsistio : EstadoInscripcionEvento.Asistio, USUARIO_AUTOMATICO);
                    if (avisoQueNoVenia)
                    {
                        noVinieron.Add(inscripcion.Id);
                    }
                }
                evento.FechaListaAsistencia = ahora;
                resultado.Add(new KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>(
                    ServicioEventos.ADTO(evento, suyas.Count),
                    await Completar(suyas, new Dictionary<int, Evento> { [evento.Id] = evento }).ConfigureAwait(false)));
            }
            if (resultado.Any())
            {
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
            if (noVinieron.Any() && aplicarAsistenciaCupones != null)
            {
                try
                {
                    await aplicarAsistenciaCupones(noVinieron.Select(id => new KeyValuePair<int, bool>(id, false)).ToList(), USUARIO_AUTOMATICO)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Cupones #613] No se han podido anular los cupones de quienes dijeron que no podrían ir " +
                        $"({string.Join(", ", noVinieron)}): {ex.Message}", ex));
                }
            }
            return resultado;
        }

        // ---------------- Ayudantes ----------------

        /// <summary>NestoAPI#690: una inscripción gratuita no se paga ni se factura (400).</summary>
        private static void ComprobarQueNoEsGratuita(EventoInscripcion inscripcion, Evento evento)
        {
            if (ReglasModalidadEvento.DeInscripcion(inscripcion) == ModalidadInscripcionEvento.Gratuita)
            {
                throw new NestoBusinessException($"La inscripción {inscripcion.Id} es gratuita («{evento?.Titulo?.Trim()}»): no se paga ni se factura.");
            }
        }

        private static void ComprobarPuedeMarcarPagadaAMano(IPrincipal usuario)
        {
            if (!PermisosEventos.PuedeMarcarPagadaAMano(usuario))
            {
                throw Prohibido(PermisosEventos.MENSAJE_MARCAR_PAGADA_SOLO_ADMINISTRACION);
            }
        }

        private void ComprobarPuedeMantener(IPrincipal usuario, Evento evento, bool paraMarcarPagada = false)
        {
            string almacenUsuario = null;
            if (!PermisosEventos.EsDireccion(usuario))
            {
                string sinDominio = PermisosEventos.SinDominio(usuario?.Identity?.Name);
                almacenUsuario = sinDominio == null ? null : almacenDelUsuario(Limpiar(evento.Empresa) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO, sinDominio);
            }
            bool puede = paraMarcarPagada
                ? PermisosEventos.PuedeMarcarPagada(usuario, almacenUsuario, evento.Almacen)
                : PermisosEventos.PuedeMantener(usuario, almacenUsuario, evento.Almacen);
            if (!puede)
            {
                throw Prohibido($"{PermisosEventos.MENSAJE_SIN_PERMISO_EVENTOS} Este evento es de {PermisosEventos.NombreAlmacen(evento.Almacen) ?? "ninguna tienda"}.");
            }
        }

        private void Cambiar(EventoInscripcion inscripcion, EstadoInscripcionEvento nuevo, string usuario)
        {
            EstadoInscripcionEvento actual = EstadoDe(inscripcion);
            if (!ReglasInscripcionEvento.PuedePasar(actual, nuevo))
            {
                throw new NestoBusinessException(
                    $"La inscripción {inscripcion.Id} no puede pasar de {ReglasInscripcionEvento.Texto(actual)} a {ReglasInscripcionEvento.Texto(nuevo)}.");
            }
            inscripcion.Estado = nuevo.ToString();
            inscripcion.Usuario = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            inscripcion.FechaModificacion = reloj();
        }

        private static EstadoInscripcionEvento EstadoDe(EventoInscripcion inscripcion) =>
            ReglasInscripcionEvento.Estado(inscripcion.Estado) ?? EstadoInscripcionEvento.Anulada;

        private static bool OcupaPlaza(EventoInscripcion inscripcion) => ReglasInscripcionEvento.OcupaPlaza(inscripcion);

        private static int OrdenEstado(EstadoInscripcionEvento estado) => (int)estado;

        private static string UsuarioDe(IPrincipal usuario) =>
            UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(usuario, null));

        private async Task<Evento> LeerEvento(int id) =>
            await db.Eventos.SingleOrDefaultAsync(e => e.Id == id).ConfigureAwait(false)
                ?? throw NoEncontrado($"No existe el evento {id}.");

        private async Task<EventoInscripcion> LeerInscripcion(int id) =>
            await db.EventosInscripciones.SingleOrDefaultAsync(i => i.Id == id).ConfigureAwait(false)
                ?? throw NoEncontrado($"No existe la inscripción {id}.");

        /// <summary>La ficha del contacto pedido o, si no se pide, la del contacto principal (en memoria: los char vienen con relleno).</summary>
        private async Task<Cliente> LeerFichaCliente(string empresa, string cliente, string contacto)
        {
            List<Cliente> fichas = await db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                .ToListAsync().ConfigureAwait(false);
            Cliente ficha = contacto != null
                ? fichas.FirstOrDefault(c => Limpiar(c.Contacto) == contacto)
                : fichas.FirstOrDefault(c => c.ClientePrincipal) ?? fichas.FirstOrDefault();
            return ficha ?? throw NoEncontrado(contacto == null
                ? $"No existe el cliente {cliente}."
                : $"No existe el cliente {cliente}/{contacto}.");
        }

        /// <summary>Junta cada inscripción con su evento, el nombre del cliente y, si se puede pagar, la página del enlace.</summary>
        private async Task<List<InscripcionEventoDTO>> Completar(List<EventoInscripcion> inscripciones, Dictionary<int, Evento> eventosConocidos)
        {
            if (!inscripciones.Any())
            {
                return new List<InscripcionEventoDTO>();
            }
            Dictionary<int, Evento> eventos = eventosConocidos ?? new Dictionary<int, Evento>();
            List<int> faltan = inscripciones.Select(i => i.EventoId).Distinct().Where(id => !eventos.ContainsKey(id)).ToList();
            if (faltan.Any())
            {
                foreach (Evento e in await db.Eventos.Where(e => faltan.Contains(e.Id)).ToListAsync().ConfigureAwait(false))
                {
                    eventos[e.Id] = e;
                }
            }

            List<string> empresas = inscripciones.Select(i => Limpiar(i.Empresa)).Distinct().ToList();
            List<string> clientes = inscripciones.Select(i => Limpiar(i.Cliente)).Distinct().ToList();
            var fichas = (await db.Clientes
                .Where(c => empresas.Contains(c.Empresa) && clientes.Contains(c.Nº_Cliente))
                .Select(c => new { c.Nº_Cliente, c.Contacto, c.Nombre, c.Dirección, c.CodPostal, c.Población, c.Provincia, c.Teléfono })
                .ToListAsync().ConfigureAwait(false))
                .GroupBy(c => Limpiar(c.Nº_Cliente) + "/" + Limpiar(c.Contacto))
                .ToDictionary(g => g.Key, g => g.First());
            // NestoAPI#874: la Dirección 2 de los inscritos (piso, rótulo, nave), UNA consulta por empresa; sin columnas, como antes
            var direcciones2 = new Dictionary<string, Clientes.Direccion2Contacto>();
            foreach (string empresaInscritos in empresas)
            {
                foreach (var fila in Clientes.Direccion2ClienteSql.LeerDeClientes(db, empresaInscritos, clientes, Clientes.Direccion2ClienteSql.PARA_PANTALLA)
                    ?? new Dictionary<string, Clientes.Direccion2Contacto>())
                {
                    if (!direcciones2.ContainsKey(fila.Key))
                    {
                        direcciones2.Add(fila.Key, fila.Value);
                    }
                }
            }

            // NestoAPI#731: la persona que asiste y las personas de contacto (correo). Si algo falla, la lista sale igual sin ello.
            Dictionary<int, string> asistentes = await LeerAsistentesSinFallar(inscripciones.Select(i => i.Id).ToList()).ConfigureAwait(false);
            List<KeyValuePair<string, PersonaContactoEventoDTO>> personas;
            try
            {
                personas = await LeerPersonasDe(empresas, clientes).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #731] No se han podido leer las personas de contacto de los inscritos: {ex.Message}", ex));
                personas = new List<KeyValuePair<string, PersonaContactoEventoDTO>>();
            }
            ILookup<string, PersonaContactoEventoDTO> personasPorCliente = personas.ToLookup(p => p.Key, p => p.Value);
            Dictionary<int, int> justificantes = await LeerJustificantesSinFallar(inscripciones.Select(i => i.Id).ToList()).ConfigureAwait(false);
            // NestoAPI#811: cuántas personas trae cada una (sin la columna o si falla, 1)
            Dictionary<int, int> cuantos = await RepositorioAsistentesEventos.LeerSinFallar(AsistentesInscripciones,
                inscripciones.Select(i => i.Id)).ConfigureAwait(false);
            // NestoAPI#829: presencial u online, solo en los eventos mixtos (sin la columna o si falla, sin indicar)
            List<int> deMixtos = inscripciones
                .Where(i => eventos.TryGetValue(i.EventoId, out Evento e) && FormatosEvento.EsMixto(e))
                .Select(i => i.Id).ToList();
            Dictionary<int, string> formas = await RepositorioFormaAsistenciaEventos.LeerSinFallar(FormasAsistencia, deMixtos).ConfigureAwait(false);

            var porPagar = new HashSet<int>(inscripciones
                .Where(i => ReglaCambiarFormaPagoInscripcion.PagaConEnlace(i)
                    && (EstadoDe(i) == EstadoInscripcionEvento.Reservada || EstadoDe(i) == EstadoInscripcionEvento.Caducada))
                .Select(i => i.Id));
            List<int> pagosPendientes = inscripciones.Where(i => porPagar.Contains(i.Id))
                .Select(i => i.PagoTPVId.Value).Distinct().ToList();
            // 29/10/26: el enlace sale en la lista de inscritos (y en las del cliente) mientras se puede pagar: inscripción sin
            // pagar y PagoTPV pendiente (ni autorizado, ni anulado, ni devuelto). Una sola consulta para toda la lista.
            Dictionary<int, Guid> tokens = new Dictionary<int, Guid>();
            var importesEnlace = new Dictionary<int, decimal>();
            ILookup<int, KeyValuePair<int, string>> inscripcionesDelEnlace = Enumerable.Empty<EventoInscripcion>().ToLookup(i => 0, i => default(KeyValuePair<int, string>));
            if (pagosPendientes.Any())
            {
                var sePuedenPagar = (await db.PagosTPV.Where(p => pagosPendientes.Contains(p.Id))
                    .Select(p => new { p.Id, p.TokenAcceso, p.Estado, p.Importe }).ToListAsync().ConfigureAwait(false))
                    .Where(p => EnlaceSePuedePagar(p.Estado))
                    .ToList();
                tokens = sePuedenPagar.ToDictionary(p => p.Id, p => p.TokenAcceso);
                // Carlos 16/12/26: el importe (misma consulta) y, en UNA consulta más para toda la lista, qué otras inscripciones usan el
                // mismo enlace (pedido de cursos, #691), para que Nesto sepa si preguntar «¿Anula también el enlace?» al anular.
                importesEnlace = sePuedenPagar.ToDictionary(p => p.Id, p => p.Importe);
                List<int> conEnlace = tokens.Keys.ToList();
                if (conEnlace.Any())
                {
                    inscripcionesDelEnlace = (await db.EventosInscripciones
                        .Where(i => i.PagoTPVId.HasValue && conEnlace.Contains(i.PagoTPVId.Value))
                        .Select(i => new { i.Id, i.PagoTPVId, i.Estado }).ToListAsync().ConfigureAwait(false))
                        .ToLookup(i => i.PagoTPVId.Value, i => new KeyValuePair<int, string>(i.Id, i.Estado));
                }
            }

            Dictionary<int, FacturacionCursoInscripcion> facturaciones = await LeerFacturaciones(inscripciones).ConfigureAwait(false);

            return inscripciones.Select(i =>
            {
                eventos.TryGetValue(i.EventoId, out Evento evento);
                fichas.TryGetValue(Limpiar(i.Cliente) + "/" + Limpiar(i.Contacto), out var ficha);
                InscripcionEventoDTO dto = Componer(i, evento, ficha?.Nombre?.Trim());
                dto.Asistentes = ReglasAsistentesEvento.De(i.Id, cuantos);
                dto.FormaAsistencia = ReglasFormaAsistenciaEvento.De(i.Id, formas);
                asistentes.TryGetValue(i.Id, out string asiste);
                RellenarFicha(dto, Clientes.DireccionCompletaCliente.Componer(ficha?.Dirección,
                        Clientes.Direccion2ClienteSql.ParaPublicar(direcciones2, i.Cliente, i.Contacto).Direccion2),
                    ficha?.CodPostal, ficha?.Población, ficha?.Provincia, ficha?.Teléfono,
                    personasPorCliente[Limpiar(i.Cliente) ?? ""], asiste);
                if (justificantes.TryGetValue(i.Id, out int pedidoJustificante))
                {
                    dto.PedidoJustificante = pedidoJustificante;
                }
                if (porPagar.Contains(i.Id) && tokens.TryGetValue(i.PagoTPVId.Value, out Guid token))
                {
                    dto.UrlPago = ServicioPagos.UrlPaginaPago(token);
                    dto.ImporteEnlacePago = importesEnlace.TryGetValue(i.PagoTPVId.Value, out decimal importeEnlace) ? importeEnlace : (decimal?)null;
                    List<int> compartido = ReglaAnularEnlaceInscripcion.CompartidoCon(
                        inscripcionesDelEnlace[i.PagoTPVId.Value].Where(o => o.Key != i.Id));
                    if (compartido.Any())
                    {
                        dto.EnlacePagoCompartidoCon = compartido;
                    }
                }
                if (facturaciones.TryGetValue(i.Id, out FacturacionCursoInscripcion f))
                {
                    dto.Facturacion = FacturacionCursoDTO.De(f);
                }
                return dto;
            }).ToList();
        }

        /// <summary>
        /// El enlace de pago de la inscripción todavía sirve: ni cobrado (Autorizado), ni anulado (Cancelado), ni devuelto. Un
        /// Denegado sí: la página /pago/{token} lleva al reintento.
        /// </summary>
        internal static bool EnlaceSePuedePagar(string estadoPagoTPV)
        {
            string estado = estadoPagoTPV?.Trim();
            return !string.Equals(estado, Constantes.EstadosPagoTPV.AUTORIZADO, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(estado, Constantes.EstadosPagoTPV.CANCELADO, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(estado, Constantes.EstadosPagoTPV.DEVUELTO, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>NestoAPI#731: inscripción → persona que asiste. Sin columna (o si falla): ninguna, y la lista sale igual.</summary>
        private async Task<Dictionary<int, string>> LeerAsistentesSinFallar(List<int> ids)
        {
            if (PersonasAsistentes == null || !ids.Any())
            {
                return new Dictionary<int, string>();
            }
            try
            {
                return await PersonasAsistentes.Leer(ids).ConfigureAwait(false) ?? new Dictionary<int, string>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #731] No se ha podido leer quién asiste: {ex.Message}", ex));
                return new Dictionary<int, string>();
            }
        }

        /// <summary>NestoAPI#732: inscripción → pedido que la justifica. Sin columna (o si falla): ninguno, y la lista sale igual.</summary>
        private async Task<Dictionary<int, int>> LeerJustificantesSinFallar(List<int> ids)
        {
            if (ProductosRequeridos == null || !ids.Any())
            {
                return new Dictionary<int, int>();
            }
            try
            {
                return await ProductosRequeridos.LeerJustificantes(ids).ConfigureAwait(false) ?? new Dictionary<int, int>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #732] No se han podido leer los pedidos justificantes: {ex.Message}", ex));
                return new Dictionary<int, int>();
            }
        }

        /// <summary>NestoAPI#612: la facturación del curso de las que ya están pagadas. Un fallo aquí no rompe la lista.</summary>
        private async Task<Dictionary<int, FacturacionCursoInscripcion>> LeerFacturaciones(List<EventoInscripcion> inscripciones)
        {
            List<int> pagadas = inscripciones.Where(i => ReglasInscripcionEvento.EN_LISTA_ASISTENCIA.Contains(EstadoDe(i))).Select(i => i.Id).ToList();
            if (facturacion == null || !pagadas.Any())
            {
                return new Dictionary<int, FacturacionCursoInscripcion>();
            }
            try
            {
                return await facturacion.Leer(pagadas).ConfigureAwait(false) ?? new Dictionary<int, FacturacionCursoInscripcion>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cursos #612] No se ha podido leer la facturación de los cursos: {ex.Message}", ex));
                return new Dictionary<int, FacturacionCursoInscripcion>();
            }
        }

        internal static InscripcionEventoDTO Componer(EventoInscripcion i, Evento evento, string nombre)
        {
            EstadoInscripcionEvento estado = EstadoDe(i);
            ModalidadInscripcionEvento modalidad = ReglasModalidadEvento.DeInscripcion(i);
            EstadoAsistenciaEvento asistencia = ReglasAsistenciaEvento.Estado(i);
            return new InscripcionEventoDTO
            {
                Id = i.Id,
                EventoId = i.EventoId,
                Evento = evento?.Titulo?.Trim(),
                FechaEvento = evento?.Fecha.Date ?? DateTime.MinValue.Date,
                Almacen = Limpiar(evento?.Almacen),
                Empresa = Limpiar(i.Empresa),
                Cliente = Limpiar(i.Cliente),
                Contacto = Limpiar(i.Contacto),
                Nombre = nombre,
                Origen = ReglasInscripcionEvento.Origen(i.Origen) ?? OrigenInscripcionEvento.Nesto,
                Estado = estado,
                EstadoTexto = ReglasInscripcionEvento.Texto(estado),
                FechaLimitePago = i.FechaLimitePago,
                FormaPago = Limpiar(i.FormaPago),
                ImportePagado = i.ImportePagado,
                FechaPago = i.FechaPago,
                UsuarioPago = Limpiar(i.UsuarioPago),
                PagoTPVId = i.PagoTPVId,
                EventoSenalId = i.EventoSenalId,
                UsuarioCreacion = Limpiar(i.UsuarioCreacion),
                FechaCreacion = i.FechaCreacion,
                Modalidad = modalidad,
                ImporteSenal = ReglasModalidadEvento.Importe(evento, modalidad),
                ConCupon = ReglasModalidadEvento.EmiteCupon(modalidad),
                AsistenciaConfirmada = AsistenciaDe(i),
                EstadoAsistencia = asistencia,
                EstadoAsistenciaTexto = ReglasAsistenciaEvento.Texto(asistencia),
                RecordatorioEnviado = i.RecordatorioEnviado
            };
        }

        private static AsistenciaConfirmadaDTO AsistenciaDe(EventoInscripcion i)
        {
            RespuestaAsistenciaEvento? respuesta = ReglasAsistenciaEvento.Respuesta(i.AsistenciaRespuesta);
            if (!respuesta.HasValue)
            {
                return null;
            }
            return new AsistenciaConfirmadaDTO
            {
                Respuesta = respuesta.Value,
                Fecha = i.AsistenciaFecha ?? i.FechaModificacion,
                Usuario = Limpiar(i.AsistenciaUsuario),
                Origen = string.Equals(Limpiar(i.AsistenciaOrigen), OrigenRespuestaAsistenciaEvento.Tienda.ToString(), StringComparison.OrdinalIgnoreCase)
                    ? OrigenRespuestaAsistenciaEvento.Tienda
                    : OrigenRespuestaAsistenciaEvento.Cliente
            };
        }

        private static NestoBusinessException NoEncontrado(string mensaje) =>
            new NestoBusinessException(mensaje) { StatusCode = HttpStatusCode.NotFound };

        private static NestoBusinessException Prohibido(string mensaje) =>
            new NestoBusinessException(mensaje) { StatusCode = HttpStatusCode.Forbidden };

        private static string EmpresaOPorDefecto(string empresa) => Limpiar(empresa) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;

        private static string Limpiar(string valor)
        {
            string limpio = valor?.Trim();
            return string.IsNullOrEmpty(limpio) ? null : limpio;
        }
    }

    /// <summary>
    /// NestoAPI#611: lo que llama ServicioPagos al confirmarse el cobro de un enlace de inscripción (Documento «INS…»). Abre
    /// su propio contexto, como el resto de ProcesarNotificacion.
    /// </summary>
    public static class CobroInscripcionEvento
    {
        public static bool EsEnlaceDeInscripcion(PagoTPV pago) =>
            pago != null
            && string.Equals(pago.Tipo?.Trim(), Constantes.TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase)
            && (pago.Documento?.Trim().StartsWith(ServicioInscripcionesEventos.PREFIJO_DOCUMENTO_PAGO, StringComparison.OrdinalIgnoreCase) ?? false);

        public static async Task Registrar(int pagoRaizId, decimal importe)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                await new ServicioInscripcionesEventos(db).RegistrarCobroEnlace(pagoRaizId, importe).ConfigureAwait(false);
            }
        }
    }
}
