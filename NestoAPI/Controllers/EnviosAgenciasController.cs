using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Validation;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using System.Xml.Linq;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System.Net.Mail;
using System.Text;
using System.Configuration;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Agencias.Gls;
using NestoAPI.Infraestructure.Agencias.Innovatrans;
using NestoAPI.Infraestructure.Agencias.Perfiles;
using NestoAPI.Infraestructure.Agencias.Tarifas;
using System.Web.Http.Cors;
using System.Security.Claims;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Exceptions;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Resultado de tramitar un envío con una agencia remota: el albarán que asignó la agencia, los
    /// bultos y la etiqueta (ZPL en base64) para mandar a la Zebra. <see cref="Reimpresion"/> indica
    /// que el envío ya estaba tramitado y solo se reimprimió (no se volvió a registrar).
    /// </summary>
    public class TramitarEnvioResultadoDTO
    {
        public int Numero { get; set; }
        public string Albaran { get; set; }
        public int Bultos { get; set; }
        public bool Reimpresion { get; set; }
        public string EtiquetaTipo { get; set; }
        public string EtiquetaCodificacion { get; set; }
        public string EtiquetaContenido { get; set; }
        /// <summary>NestoAPI#552 (fase 2): número de expedición de GLS (codexp) cuando la API tramita GLS. Null en las demás.</summary>
        public string Expedicion { get; set; }
        /// <summary>
        /// NestoAPI#552 (fase 5): GLS ya lo tenía grabado (-33) pero con otros datos (o no se encuentra la grabación para
        /// comprobarlo): para que Almacén lo revise con GLS. Null si no hay nada que revisar.
        /// </summary>
        public string AvisoGls { get; set; }
        /// <summary>
        /// Sugerencia 1701 (corte 2, aditivo): incidentados de la 14 del mismo pedido que este envío ha cerrado como devueltos al quedar
        /// tramitado (los sustituye y sus bultos están en el almacén), o por qué no. Vacía si no hay ninguno.
        /// </summary>
        public List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> EnviosIncidentadosAnteriores { get; set; }
            = new List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>();
    }

    /// <summary>
    /// NestoAPI#595 (slice 4): cuerpo opcional de POST api/EnviosAgencias/{id}/ImprimirEtiqueta. Sin impresora, la de
    /// etiquetas del usuario que llama (ParámetrosUsuario ImpresoraCodBarras).
    /// </summary>
    public class ImprimirEtiquetaEnvioDTO
    {
        public string Impresora { get; set; }
        /// <summary>
        /// Sugerencia 1773: el cliente sabe preguntar. Con un envío del reparto propio aún sin tramitar cuyo pedido va por otra ruta, 409
        /// REPARTO_PROPIO_RUTA_AJENA sin imprimir nada. Sin él, como siempre.
        /// </summary>
        public bool AvisaRutaAjena { get; set; }
        /// <summary>El usuario ha visto el aviso REPARTO_PROPIO_RUTA_AJENA y quiere seguir.</summary>
        public bool ConfirmarRutaAjena { get; set; }
    }

    /// <summary>NestoAPI#595 (slice 4): resultado de imprimir la etiqueta de un envío en el servidor.</summary>
    public class ImprimirEtiquetaEnvioResultadoDTO
    {
        public int Envio { get; set; }
        public string CodigoBarras { get; set; }
        public int Bultos { get; set; }
        public string Impresora { get; set; }
        public bool Reimpresion { get; set; }
    }

    /// <summary>
    /// NestoAPI#552 (fase 4): cuerpo de POST api/EnviosAgencias/TramitarTodos. Sin agencia, GLS (1); fase 5: también la 5 (GLS
    /// de la empresa espejo). Sin envíos, todos los
    /// En curso de la agencia; Nesto manda los de su pestaña (ya sin los que el usuario no ha confirmado).
    /// </summary>
    public class TramitarEnviosDTO
    {
        public int? Agencia { get; set; }
        public List<int> Envios { get; set; }
    }

    /// <summary>NestoAPI#552 (fase 4): lo que ha pasado con UN envío en «Tramitar todos».</summary>
    public class ResultadoTramitarEnvioDTO
    {
        public const string TRAMITADO = "Tramitado";
        public const string YA_TRAMITADO = "YaTramitado";
        public const string ERROR = "Error";
        /// <summary>NestoAPI#870: reenvío cuya caja original no ha vuelto: se salta, sin tocarlo.</summary>
        public const string ESPERANDO_CAJA = "EsperandoCaja";

        public int Numero { get; set; }
        public int? Pedido { get; set; }
        /// <summary><see cref="TRAMITADO"/>, <see cref="YA_TRAMITADO"/> (se ha saltado) o <see cref="ERROR"/>.</summary>
        public string Resultado { get; set; }
        /// <summary>Para el usuario, de usted.</summary>
        public string Mensaje { get; set; }
        public int Asiento { get; set; }
        /// <summary>Número de expedición de GLS (codexp), si lo ha dado.</summary>
        public string Expedicion { get; set; }
        /// <summary>GLS ya lo tenía grabado (-33): se ha dado por bueno y se ha cerrado.</summary>
        public bool YaEstabaEnGls { get; set; }
        /// <summary>
        /// NestoAPI#552 (fase 5, decisión de Carlos del 27/10/26): con -33, si los datos del envío han cambiado desde que se
        /// grabó en GLS (dirección, bultos, reembolso...), qué ha cambiado, para que Almacén lo revise con GLS (de usted).
        /// Null si no hay nada que revisar.
        /// </summary>
        public string Aviso { get; set; }
        /// <summary>Sugerencia 1701 (corte 2, aditivo): ver <see cref="TramitarEnvioResultadoDTO.EnviosIncidentadosAnteriores"/>.</summary>
        public List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> EnviosIncidentadosAnteriores { get; set; }
            = new List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>();

        internal static ResultadoTramitarEnvioDTO Error(int numero, int? pedido, string mensaje)
            => new ResultadoTramitarEnvioDTO { Numero = numero, Pedido = pedido, Resultado = ERROR, Mensaje = mensaje };
    }

    /// <summary>NestoAPI#552 (fase 4): resumen de «Tramitar todos».</summary>
    public class ResultadoTramitarEnviosDTO
    {
        public List<ResultadoTramitarEnvioDTO> Envios { get; set; } = new List<ResultadoTramitarEnvioDTO>();
        public int Tramitados => Envios.Count(e => e.Resultado == ResultadoTramitarEnvioDTO.TRAMITADO);
        public int YaTramitados => Envios.Count(e => e.Resultado == ResultadoTramitarEnvioDTO.YA_TRAMITADO);
        public int Fallidos => Envios.Count(e => e.Resultado == ResultadoTramitarEnvioDTO.ERROR);
        /// <summary>NestoAPI#870: los reenvíos que se han saltado porque su caja no ha vuelto.</summary>
        public int EsperandoCaja => Envios.Count(e => e.Resultado == ResultadoTramitarEnvioDTO.ESPERANDO_CAJA);
        /// <summary>NestoAPI#552 (fase 5): los que hay que revisar con GLS (ver <see cref="ResultadoTramitarEnvioDTO.Aviso"/>).</summary>
        public int ConAviso => Envios.Count(e => !string.IsNullOrEmpty(e.Aviso));
    }

    /// <summary>NestoAPI#552 (fase 4): la etiqueta de un envío montada en la API (GET api/EnviosAgencias/{id}/EtiquetaZpl).</summary>
    public class EtiquetaEnvioDTO
    {
        public int Envio { get; set; }
        public string CodigoBarras { get; set; }
        public int Bultos { get; set; }
        public string EtiquetaTipo { get; set; }
        public string EtiquetaCodificacion { get; set; }
        public string EtiquetaContenido { get; set; }
    }

    /// <summary>
    /// Datos corregidos para modificar un envío YA registrado en la agencia (#317). Solo se pisan
    /// los campos informados (null/vacío = conservar el valor actual del envío). La provincia solo
    /// se persiste en BD (las agencias la derivan del CP).
    /// </summary>
    public class ModificarEnvioAgenciaDTO
    {
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
        public string Observaciones { get; set; }
    }

    /// <summary>
    /// NestoAPI#335 / Nesto#420: importe a RESTAR del reembolso de un envío (típicamente la
    /// comisión contra reembolso que se acaba de quitar del pedido). Restar, nunca recalcular:
    /// así se respetan los reembolsos fijados a mano (pago a cuenta, abono...).
    /// </summary>
    public class RestarReembolsoDTO
    {
        public decimal Importe { get; set; }
    }

    public class RestarReembolsoResponseDTO
    {
        public int Numero { get; set; }
        public decimal Reembolso { get; set; }
    }

    /// <summary>
    /// NestoAPI#810: cuerpo de PUT api/EnviosAgencias/{id}/Reembolso (solo reparto propio sin entregar). Reembolso = el importe
    /// nuevo (no lo que se suma ni se resta); Observaciones, opcional, va a EnviosHistoria.
    /// </summary>
    public class CambiarReembolsoEnvioDTO
    {
        public decimal Reembolso { get; set; }
        public string Observaciones { get; set; }
    }

    /// <summary>NestoAPI#810: respuesta de PUT api/EnviosAgencias/{id}/Reembolso.</summary>
    public class ReembolsoEnvioCambiadoDTO
    {
        public int Numero { get; set; }
        public int? Pedido { get; set; }
        public decimal ReembolsoAnterior { get; set; }
        public decimal Reembolso { get; set; }
        /// <summary>False si el importe pedido era el que ya tenía (no se ha escrito nada).</summary>
        public bool Cambiado { get; set; }
    }

    /// <summary>
    /// Nesto#340 (Agencias, slice A4.2): respuesta de POST EnviosAgencias/{id}/RecibirRetorno.
    /// La fecha la pone el servidor, para que el cliente la refleje sin recargar la lista.
    /// </summary>
    public class RetornoRecibidoDTO
    {
        public int Numero { get; set; }
        public int? Pedido { get; set; }
        public DateTime FechaRetornoRecibido { get; set; }
    }

    /// <summary>NestoAPI#748: respuesta de GET EnviosAgencias/{id}/EnlaceSeguimiento.</summary>
    public class EnlaceSeguimientoEnvioDTO
    {
        public int Numero { get; set; }
        /// <summary>Null si el envío no tiene enlace de seguimiento.</summary>
        public string Url { get; set; }
    }

    /// <summary>NestoAPI#676: cuerpo de POST EnviosAgencias/{id}/DarPorCerrado.</summary>
    public class DarPorCerradoEnvioDTO
    {
        public string Motivo { get; set; }
    }

    /// <summary>NestoAPI#676: respuesta de POST EnviosAgencias/{id}/DarPorCerrado (el envío ya cerrado).</summary>
    public class EnvioCerradoDTO
    {
        public int Numero { get; set; }
        public int? Pedido { get; set; }
        public short Estado { get; set; }
        public string DetalleEstado { get; set; }
    }

    /// <summary>
    /// Nesto#340 (Agencias, slice A1): fila de los listados de la ventana de Agencias de Nesto
    /// (pendientes, en curso, tramitados, incidentados, reembolsos y retornos), calcada del
    /// EnvioAgenciaWrapper del cliente, con el nombre de la agencia aplanado para no viajar
    /// entidades ni navegaciones.
    /// </summary>
    public class EnvioAgenciaListadoDTO
    {
        public int Numero { get; set; }
        /// <summary>Envíos perdidos (17/12/26), aditivo: dado por perdido (solo sale con incluirPerdidos=true; si no, la lista no lo trae).</summary>
        public bool Perdido { get; set; }
        public string Empresa { get; set; }
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public int? Pedido { get; set; }
        public short Estado { get; set; }
        public DateTime Fecha { get; set; }
        public short Servicio { get; set; }
        public short Horario { get; set; }
        public short Bultos { get; set; }
        public short Retorno { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
        public string Email { get; set; }
        public string Observaciones { get; set; }
        public string Atencion { get; set; }
        public decimal Reembolso { get; set; }
        public DateTime? FechaPagoReembolso { get; set; }
        public decimal ImporteGasto { get; set; }
        public string CodigoBarras { get; set; }
        public int Pais { get; set; }
        public DateTime? FechaEntrega { get; set; }
        public decimal ImporteAsegurado { get; set; }
        public decimal Peso { get; set; }
        // Nesto#448: columnas que faltaban — sin ellas, Modificar machacaba estos campos a NULL.
        public string Vendedor { get; set; }
        public DateTime? FechaFactura { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaModificacion { get; set; }
        public DateTime? FechaRetornoRecibido { get; set; }
        public string NombrePlaza { get; set; }
        public string Nemonico { get; set; }
        public string TelefonoPlaza { get; set; }
        public string EmailPlaza { get; set; }
        /// <summary>Para la concurrencia optimista del PUT cuando la pestaña migre (slice A2).</summary>
        public byte[] RowVersion { get; set; }
        /// <summary>
        /// NestoAPI#259: etiqueta del estado tal y como la da la agencia ("DISPONIBLE PARA RECOGER",
        /// el texto de la incidencia de GLS...). Solo de lectura: lo escribe el poll de seguimiento,
        /// y el PUT lo ignora a propósito para que el cliente no lo pise con un valor viejo.
        /// </summary>
        public string DetalleEstado { get; set; }
        /// <summary>
        /// NestoAPI#516: tramitado que la agencia ya ha sacado a reparto (se entrega hoy, en principio).
        /// Se deriva de DetalleEstado; no es un estado nuevo ni lo cambia de pestaña.
        /// </summary>
        public bool EnReparto => Infraestructure.Agencias.ReglasEnReparto.EstaEnReparto(Estado, DetalleEstado);
        /// <summary>
        /// NestoAPI#880: reparto propio entregado con algún bulto de menos («Entregado (reparto propio): 4 de 5 bultos. Falta RP…-5»).
        /// Se deriva de DetalleEstado; el envío sigue Entregado.
        /// </summary>
        public bool EntregaIncompleta => Estado == Constantes.Agencias.ESTADO_ENTREGADO
            && Infraestructure.Agencias.RepartoPropio.EntregaIncompletaReparto.EsIncompleta(DetalleEstado);
    }

    // Issue #189: [Authorize] de clase. Llamantes auditados 13/07/26: Nesto (JWT vía
    // IClienteApiFactory desde 1.10.9.0), NestoApp (interceptor Bearer + refresh desde v2.17.2)
    // y TiendasNuevaVision (MyHttpClient con AuthHeaderHandler). Lo anónimo, explícito abajo.
    [Authorize]
    public partial class EnviosAgenciasController : ApiController
    {
        public EnviosAgenciasController() : this(new NVEntities())
        {
        }

        public EnviosAgenciasController(NVEntities db)
        {
            this.db = db;
            db.Configuration.LazyLoadingEnabled = false;
            fabricaAgenciasRemotas = new FabricaAgenciasRemotas(db);
        }

        public EnviosAgenciasController(NVEntities db, IFabricaAgenciasRemotas fabricaAgenciasRemotas) : this(db)
        {
            this.fabricaAgenciasRemotas = fabricaAgenciasRemotas;
        }

        // Nesto#340 (A4.1): la tramitación se inyecta para poder testearla sin BD ni SP.
        public EnviosAgenciasController(NVEntities db, ITramitacionEnviosService tramitacionEnviosService) : this(db)
        {
            this.tramitacionEnviosService = tramitacionEnviosService;
        }

        private NVEntities db;

        /// <summary>NestoAPI#595 (slice 5): el contexto del controlador, para que la etiqueta del packing lea y tramite sobre el mismo.</summary>
        internal NVEntities BaseDeDatos => db;
        private IFabricaAgenciasRemotas fabricaAgenciasRemotas;
        private ITramitacionEnviosService tramitacionEnviosService;

        /// <summary>NestoAPI#739: para los tests que necesitan a la vez la fábrica de agencias y la tramitación falsas.</summary>
        internal ITramitacionEnviosService TramitacionEnvios { set => tramitacionEnviosService = value; }

        private IRegistroReembolsosAlEntregar reembolsosAlEntregar;

        /// <summary>NestoAPI#742: el registro de los reembolsos diferidos al entregar (sustituible en tests).</summary>
        internal IRegistroReembolsosAlEntregar ReembolsosAlEntregar
        {
            get => reembolsosAlEntregar ?? (reembolsosAlEntregar = new RegistroReembolsosAlEntregar(db));
            set => reembolsosAlEntregar = value;
        }

        /// <summary>NestoAPI#666: aviso a los comerciales cuando la consulta a demanda descubre una incidencia.
        /// Sustituible en tests (null = no se avisa).</summary>
        internal Func<EnviosAgencia, Task> AvisarIncidencia { get; set; } = AvisadorIncidenciasEnvio.AvisarConContextoPropioAsync;

        /// <summary>NestoAPI#699: el envío que se decidió reenviar y la consulta a demanda ve entregado. Sustituible en tests
        /// (null = no se mira).</summary>
        internal Func<EnviosAgencia, Task> ResolverReenvioEntregado { get; set; } = ReenvioEntregadoPorLaAgencia.ResolverConContextoPropioAsync;

        /// <summary>
        /// Novedad 1366: el original terminado (entregado o cerrado a mano) por una persona («Dar por cerrado», PUT, borrar el reenvío que
        /// sobra) anula su reenvío sin tramitar (envío, usuario, motivo de la historia). Sustituible en tests (null = no se mira).
        /// </summary>
        internal Func<EnviosAgencia, string, string, Task<ResultadoReenvioEntregado>> ResolverReenvioSobrante { get; set; }
            = ReenvioEntregadoPorLaAgencia.ResolverConContextoPropioAsync;

        /// <summary>Novedad 1366: nunca rompe lo que ya se ha guardado.</summary>
        private async Task<ResultadoReenvioEntregado> AnularReenvioSobrante(EnviosAgencia original, string usuario)
        {
            if (original == null || ResolverReenvioSobrante == null || !ReenvioEntregadoPorLaAgencia.EstaTerminado(original.Estado))
            {
                return ResultadoReenvioEntregado.SinReenvio;
            }
            try
            {
                return await ResolverReenvioSobrante(original, usuario, ReenvioEntregadoPorLaAgencia.MotivoPorEstado(original.Estado));
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(new System.Exception($"[Reenvío] No se pudo anular el reenvío del envío {original.Numero}, ya terminado: {ex.Message}", ex));
                return ResultadoReenvioEntregado.SinReenvio;
            }
        }

        // NestoAPI#513: el reembolso de la etiqueta mira los efectos manuales del pedido. Perezoso
        // (ServicioPedidosVenta abre su propia conexión al construirse) e inyectable para los tests.
        private IServicioPedidosVenta servicioPedidosVenta;
        internal IServicioPedidosVenta ServicioPedidosVenta
        {
            get => servicioPedidosVenta ?? (servicioPedidosVenta = new ServicioPedidosVenta());
            set => servicioPedidosVenta = value;
        }

        // NestoAPI#595 (slice 1): la propuesta de envío del servidor. Perezosa e inyectable para los tests (sin
        // constructor nuevo: AddControllersAsServices elige constructor por parámetros resolubles).
        private IPropuestaEnvioService propuestaEnvio;
        internal IPropuestaEnvioService PropuestaEnvio
        {
            // NestoAPI#734: con la última consulta de reembolso a Administración (sin la tabla, null: como antes).
            get => propuestaEnvio ?? (propuestaEnvio = new PropuestaEnvioService(new DatosPropuestaEnvioEF(db, () => ServicioPedidosVenta),
                (empresa, pedido) => new Infraestructure.PedidosVenta.ConsultaReembolso.RepositorioConsultasReembolso().LeerUltima(empresa, pedido)));
            set => propuestaEnvio = value;
        }

        /// <summary>Dónde se registran la sombra de la propuesta y sus fallos (ELMAH; sustituible en los tests).</summary>
        internal Action<Exception> RegistrarEnElmah { get; set; } = ex => ElmahHelper.Log(ex);

        // NestoAPI#595 (slice 4): la etiqueta se imprime en el servidor con el mismo mecanismo que las etiquetas de hueco.
        internal ILectorParametrosUsuario LectorParametros { get; set; } = new LectorParametrosUsuario();
        internal Infraestructure.PreparacionAlmacen.IImpresoraEtiquetas ImpresoraEtiquetas { get; set; } =
            new Infraestructure.PreparacionAlmacen.ImpresoraEtiquetasWindows();

        // ========== Nesto#340 (Agencias, slice A1): listados de la ventana de Agencias ==========
        // Cada endpoint replica el filtro EXACTO del método EF de AgenciaService en el cliente,
        // para que la migración por pestañas sea un cambio de origen de datos sin cambio de
        // comportamiento. La proyección aplana el nombre de la agencia (sin Include ni entidades).

        internal static IQueryable<EnvioAgenciaListadoDTO> ProyectarListado(IQueryable<EnviosAgencia> envios)
        {
            return envios.Select(e => new EnvioAgenciaListadoDTO
            {
                Numero = e.Numero,
                // Nesto#448: Empresa/Cliente/Contacto van SIN trimear, con el relleno del char,
                // como los daba EF. El cliente los compara EN MEMORIA contra otras entidades
                // ('1  ' != '1' en .NET, aunque en SQL sí casen) y trimearlos rompía, p. ej.,
                // el Single() de empresas al modificar un reembolso (pedido 924495).
                Empresa = e.Empresa,
                Agencia = e.Agencia,
                NombreAgencia = e.AgenciasTransporte != null ? e.AgenciasTransporte.Nombre.Trim() : null,
                Cliente = e.Cliente,
                Contacto = e.Contacto,
                Pedido = e.Pedido,
                Estado = e.Estado,
                Fecha = e.Fecha,
                Servicio = e.Servicio,
                Horario = e.Horario,
                Bultos = e.Bultos,
                Retorno = e.Retorno,
                Nombre = e.Nombre,
                Direccion = e.Direccion,
                CodPostal = e.CodPostal,
                Poblacion = e.Poblacion,
                Provincia = e.Provincia,
                Telefono = e.Telefono,
                Movil = e.Movil,
                Email = e.Email,
                Observaciones = e.Observaciones,
                Atencion = e.Atencion,
                Reembolso = e.Reembolso,
                FechaPagoReembolso = e.FechaPagoReembolso,
                ImporteGasto = e.ImporteGasto,
                CodigoBarras = e.CodigoBarras,
                Pais = e.Pais,
                FechaEntrega = e.FechaEntrega,
                ImporteAsegurado = e.ImporteAsegurado,
                Peso = e.Peso,
                // Nesto#448: el DTO tiene que llevar TODAS las columnas de la entidad: el cliente
                // reconstruye EnviosAgencia desde aquí y Modificar (PUT / EF attach) actualiza la
                // fila ENTERA — cada campo que falte se machaca a NULL en la BD al modificar.
                Vendedor = e.Vendedor,
                FechaFactura = e.FechaFactura,
                Usuario = e.Usuario,
                FechaModificacion = e.FechaModificacion,
                FechaRetornoRecibido = e.FechaRetornoRecibido,
                NombrePlaza = e.NombrePlaza,
                Nemonico = e.Nemonico,
                TelefonoPlaza = e.TelefonoPlaza,
                EmailPlaza = e.EmailPlaza,
                RowVersion = e.RowVersion,
                DetalleEstado = e.DetalleEstado
            });
        }

        /// <summary>Pendientes (Estado &lt; 0), de todas las empresas — pestaña Pendientes.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Pendientes")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosPendientes()
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Estado < Constantes.Agencias.ESTADO_EN_CURSO))
                .ToListAsync();
            return Ok(envios);
        }

        /// <summary>
        /// El envío PENDIENTE (Estado &lt; 0) de un pedido concreto. Nesto lo usa para heredar el
        /// destino real de la etiqueta que creó la tienda online (Nesto#395) cuando se abre el
        /// pedido en la ventana de Agencias y al insertar el registro.
        ///
        /// Nesto#340 (Agencias, slice A3): replica el filtro EXACTO de AgenciaService.CargarEnvio.
        /// ESTADO_INICIAL_ENVIO, la constante que usaba el cliente, vale 0 igual que ESTADO_EN_CURSO
        /// aquí. Devuelve una LISTA de cero o un elemento a propósito: el cliente reutiliza así el
        /// mapeo de los demás listados, y un pedido sin envío pendiente es una lista vacía en vez de
        /// un 404 que haya que distinguir de un fallo de red. El OrderBy no estaba en la consulta de
        /// EF, que se fiaba del orden que devolviera SQL Server: con varios pendientes del mismo
        /// pedido ahora gana siempre el más antiguo, que es lo que hacía en la práctica.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/PendientePorPedido")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnvioPendientePorPedido(string empresa, int pedido)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envio = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Estado < Constantes.Agencias.ESTADO_EN_CURSO &&
                            e.Empresa == empresa && e.Pedido == pedido)
                .OrderBy(e => e.Numero))
                .Take(1)
                .ToListAsync();
            return Ok(envio);
        }

        /// <summary>
        /// TODOS los envíos de un pedido, en cualquier estado, por orden de número (o sea, de
        /// creación). Nesto#340 (Agencias, slice A3): sustituye a AgenciaService.CargarListaEnviosPedido,
        /// que era la lista de la pestaña Pedidos (y de la que sale envioActual = el último). Replica
        /// su filtro EXACTO: empresa y pedido, sin filtrar por estado, Order By Numero.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/PorPedido")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosPorPedido(string empresa, int pedido)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Pedido == pedido)
                .OrderBy(e => e.Numero))
                .ToListAsync();
            return Ok(envios);
        }

        /// <summary>
        /// Envío EN CURSO (Estado = 0, etiqueta creada hoy sin cerrar el día) del mismo cliente,
        /// contacto y dirección: es la "ampliación" de Agencias (si el cliente ya tiene un envío
        /// abierto hoy a esa dirección, el nuevo pedido va en el mismo bulto). Nesto#340 (Agencias,
        /// slice A3): sustituye a AgenciaService.CargarEnvioPorClienteYDireccion y replica su filtro
        /// EXACTO (sin empresa: la consulta EF tampoco la miraba). Devuelve lista de 0 o 1 para
        /// reutilizar el listado del cliente y que "no hay ampliación" no sea un 404. El EF no
        /// ordenaba; con varios abiertos gana el más antiguo.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/EnCursoPorClienteYDireccion")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnvioEnCursoPorClienteYDireccion(string cliente, string contacto, string direccion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envio = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Estado == Constantes.Agencias.ESTADO_EN_CURSO &&
                            e.Cliente == cliente && e.Contacto == contacto && e.Direccion == direccion)
                .OrderBy(e => e.Numero))
                .Take(1)
                .ToListAsync();
            return Ok(envio);
        }

        /// <summary>En curso (Estado = 0, etiqueta creada sin cerrar el día) de una agencia —
        /// pestaña En curso.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/EnCurso")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosEnCurso(int agencia)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Agencia == agencia && e.Estado == Constantes.Agencias.ESTADO_EN_CURSO)
                .OrderBy(e => e.Numero))
                .ToListAsync();
            return Ok(envios);
        }

        /// <summary>
        /// NestoAPI#173: envíos que salieron hace días y que la agencia todavía no ha dado por
        /// entregados. Para llamar al cliente antes de que llame él, y como termómetro del
        /// seguimiento de cada agencia.
        ///
        /// <para><b>Qué cuenta como retrasado</b>: estado TRAMITADO (salió con la agencia) y
        /// ninguno de los terminales que llegan por el poll (Entregado, Incidentado, Devuelto),
        /// con al menos <paramref name="diasUmbral"/> días desde que salió. La issue original
        /// planteaba filtrar por <c>FechaEntrega IS NULL</c>, pero esa columna NO sirve: se
        /// rellena al crear el envío y en producción no hay ni una fila con ella a null. Lo que sí
        /// sirve —y no existía cuando se escribió la issue— es la columna Estado que mantiene el
        /// job de seguimiento, así que esto ya no depende de la fase 0 de #172.</para>
        ///
        /// <para><b>Por qué hay un techo de antigüedad</b> (<paramref name="diasMaximo"/>): antes
        /// de que cada agencia tuviera seguimiento automático, sus envíos se quedaban en TRAMITADO
        /// para siempre. En producción eso son ~3.500 filas anteriores a junio de 2026 (2.617 de
        /// ASM y 952 de Correos Express) que nadie va a reclamar ya. Sin techo, el listado nacería
        /// con tres mil falsos positivos y no lo miraría nadie, que es la manera segura de que una
        /// pantalla así no sirva para nada.</para>
        ///
        /// <para><b>Solo agencias con seguimiento automático</b> (sugerencia 1329, 18/11/26): un envío de una agencia cuyo estado
        /// no avanza solo (Canteras, sin integración) se queda en TRAMITADO aunque se haya entregado, y salía aquí sus 60 días
        /// enteros. Ahora solo entran las agencias de <see cref="ReglaSeguimientoAutomaticoAgencia"/>: las que consulta el job de
        /// seguimiento (las mismas de <see cref="SeguimientoEnviosJobsService"/>) más el reparto propio, cuyo repartidor cierra
        /// los envíos desde Ariadna (si uno suyo sigue tramitado días después, es un retraso de verdad). Con
        /// <paramref name="agencia"/> de una agencia sin seguimiento, la lista sale vacía.</para>
        /// </summary>
        /// <param name="diasUmbral">Días desde la salida a partir de los cuales interesa mirarlo (por defecto 3).</param>
        /// <param name="diasMaximo">Antigüedad máxima; más allá es residuo histórico (por defecto 60).</param>
        /// <param name="agencia">Filtrar por una agencia.</param>
        /// <param name="vendedor">Filtrar por el vendedor del envío.</param>
        [HttpGet]
        [Route("api/EnviosAgencias/Retrasados")]
        [ResponseType(typeof(List<EnvioRetrasadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosRetrasados(int diasUmbral = 3, int diasMaximo = 60,
            int? agencia = null, string vendedor = null, bool incluirPerdidos = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            if (diasUmbral < 0)
            {
                return BadRequest("El umbral de días no puede ser negativo.");
            }
            if (diasMaximo < diasUmbral)
            {
                return BadRequest("La antigüedad máxima no puede ser menor que el umbral de días.");
            }

            // LA consulta de los retrasados, la misma que los avisos de retraso al cliente (18/12/26)
            List<EnvioRetrasadoDTO> envios = await ConsultaEnviosRetrasados.LeerAsync(db, LeerAgenciasConSeguimientoAutomatico().ToList(),
                DateTime.Today, diasUmbral, diasMaximo, agencia, vendedor);

            // Envíos perdidos (17/12/26): fuera (o marcados con incluirPerdidos), una consulta para toda la lista
            envios = await FiltrarPerdidos(envios, e => e.Numero, e => e.Perdido = true, incluirPerdidos);
            return Ok(envios);
        }

        /// <summary>
        /// Sugerencia 1329: las agencias con seguimiento automático (<see cref="ReglaSeguimientoAutomaticoAgencia"/>). Sustituible
        /// en los tests; null = las del job de seguimiento (<see cref="IFabricaAgenciasRemotas.AgenciasConSeguimiento"/>, con la
        /// puerta de activas) más las de estados propios.
        /// </summary>
        internal Func<ISet<int>> AgenciasConSeguimientoAutomatico { get; set; }

        private ISet<int> LeerAgenciasConSeguimientoAutomatico()
            => AgenciasConSeguimientoAutomatico != null
                ? AgenciasConSeguimientoAutomatico()
                : ReglaSeguimientoAutomaticoAgencia.AgenciasConSeguimientoAutomatico(
                    fabricaAgenciasRemotas.AgenciasConSeguimiento, ReglaSeguimientoAutomaticoAgencia.AgenciasConEstadosPropios);

        /// <summary>Días naturales transcurridos desde la salida. Internal para tests.</summary>
        internal static int DiasDesde(DateTime? fecha, DateTime hoy) => ConsultaEnviosRetrasados.DiasDesde(fecha, hoy);

        // GET api/EnviosAgencias/SombraGls?desde=2026-09-24&hasta=2026-10-01
        /// <summary>
        /// NestoAPI#552 (fase 1, sombra): compara las peticiones a GLS que mandó Nesto en el periodo (AgenciasLlamadasWeb)
        /// con las que construiría la API para esos mismos envíos. Solo lee; no manda nada a GLS. Máximo 31 días.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/SombraGls")]
        [ResponseType(typeof(Infraestructure.Agencias.Gls.ResultadoSombraGls))]
        public async Task<IHttpActionResult> GetSombraGls(DateTime desde, DateTime? hasta = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            var resultado = await new Infraestructure.Agencias.Gls.SombraPeticionesGls(db)
                .Ejecutar(desde, hasta ?? DateTime.Now).ConfigureAwait(false);
            return Ok(resultado);
        }

        /// <summary>
        /// Tramitados (Estado &gt;= 1, que incluye Entregado e Incidentado, #387; NestoAPI#676: menos los cerrados a
        /// mano, que ya no están vivos) con las tres
        /// búsquedas de la pestaña: por agencia+fecha, por cliente o por texto (nombre,
        /// dirección o teléfonos). Sin ningún filtro no hay listado: el histórico es enorme.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Tramitados")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosTramitados(string empresa, int? agencia = null,
            DateTime? fecha = null, string cliente = null, string texto = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            if (fecha == null && string.IsNullOrWhiteSpace(cliente) && string.IsNullOrWhiteSpace(texto))
            {
                return BadRequest("Indique al menos una fecha, un cliente o un texto de búsqueda.");
            }

            IQueryable<EnviosAgencia> query = db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                    && e.Estado != Constantes.Agencias.ESTADO_CERRADO_A_MANO);
            if (agencia.HasValue)
            {
                query = query.Where(e => e.Agencia == agencia.Value);
            }
            if (fecha.HasValue)
            {
                DateTime dia = fecha.Value.Date;
                query = query.Where(e => e.Fecha == dia);
            }
            if (!string.IsNullOrWhiteSpace(cliente))
            {
                query = query.Where(e => e.Cliente == cliente);
            }
            if (!string.IsNullOrWhiteSpace(texto))
            {
                query = query.Where(e =>
                    (e.Nombre != null && e.Nombre.Contains(texto)) ||
                    (e.Direccion != null && e.Direccion.Contains(texto)) ||
                    (e.Telefono != null && e.Telefono.Contains(texto)) ||
                    (e.Movil != null && e.Movil.Contains(texto)));
            }

            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(
                query.OrderByDescending(e => e.Fecha)).ToListAsync();
            return Ok(envios);
        }

        /// <summary>Incidentados (#387): estado de paso, sin filtro de fecha. Los devueltos
        /// (terminales) no aparecen a propósito: la lista crecería sin fin.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Incidentados")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosIncidentados(string empresa, bool incluirPerdidos = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Estado == Constantes.Agencias.ESTADO_INCIDENTADO)
                .OrderByDescending(e => e.Fecha))
                .ToListAsync();
            // Envíos perdidos (17/12/26): fuera (o marcados con incluirPerdidos), una consulta para toda la lista
            envios = await FiltrarPerdidos(envios, e => e.Numero, e => e.Perdido = true, incluirPerdidos);
            return Ok(envios);
        }

        /// <summary>Reembolsos tramitados pendientes de pago por la agencia — pestaña Reembolsos. NestoAPI#676: los
        /// cerrados a mano (Estado 5) siguen saliendo, como un entregado: la agencia todavía puede pagarlo.
        /// NestoAPI#742: NO salen los reembolsos diferidos aún sin contabilizar (tramitados que la agencia no ha entregado, o
        /// incidentados, devueltos y cerrados a mano que no llegaron a entregarse). Nesto cuadra esta lista contra el saldo
        /// de la CuentaReembolsos de la agencia (#349): lo que no está contabilizado no puede estar en la lista, y la agencia
        /// solo nos debe (y liquida) lo que ha entregado. Entran en cuanto el seguimiento contabiliza la entrega.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Reembolsos")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosReembolsos(string empresa, int agencia)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            // NestoAPI#778: el reembolso del reparto propio lo cobra el repartidor; ninguna agencia nos lo debe ni lo liquida.
            if (NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(agencia))
            {
                return Ok(new List<EnvioAgenciaListadoDTO>());
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Agencia == agencia
                    && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                    && e.Reembolso != 0 && e.FechaPagoReembolso == null))
                .ToListAsync();
            HashSet<int> sinContabilizar = await ReembolsosAlEntregar.LeerPendientesAsync();
            if (sinContabilizar.Count > 0)
            {
                envios = envios.Where(e => !sinContabilizar.Contains(e.Numero)).ToList();
            }
            return Ok(envios);
        }

        /// <summary>
        /// Nesto#340 (slice A3): el historial de cambios de un envío, que la pestaña de Agencias
        /// leía con su propio DbContext (era la única consulta de Nesto sobre EnviosHistoria).
        ///
        /// Solo lectura. Las ESCRITURAS del historial siguen en el ViewModel, dentro de las
        /// transacciones de contabilización de reembolsos, y se migrarán con ellas.
        ///
        /// Devuelve lista vacía, no 404, cuando el envío no tiene historial: es lo normal en un
        /// envío que nadie ha tocado, y el llamante pinta una rejilla.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/{id:int}/Historia")]
        [ResponseType(typeof(List<EnvioHistoriaDTO>))]
        public async Task<IHttpActionResult> GetHistoriaEnvio(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioHistoriaDTO> historia = await db.EnviosHistorias
                .Where(h => h.NumeroEnvio == id)
                // El orden lo fija el servidor: la consulta de Nesto no lo hacía y dependía del
                // plan de SQL Server. Por número, que es identity, o sea orden de los hechos.
                .OrderBy(h => h.Numero)
                .Select(h => new EnvioHistoriaDTO
                {
                    Numero = h.Numero,
                    NumeroEnvio = h.NumeroEnvio,
                    Campo = h.Campo,
                    ValorAnterior = h.ValorAnterior,
                    Observaciones = h.Observaciones,
                    Usuario = h.Usuario,
                    FechaModificacion = h.FechaModificacion
                })
                .ToListAsync();
            return Ok(historia);
        }

        /// <summary>
        /// NestoAPI#748: el enlace de seguimiento de un envío, para el botón «Abrir seguimiento» de Nesto. El del reparto
        /// propio (NestoAPI#744) va firmado con una clave que solo tiene la API, así que el cliente no puede calcularlo.
        /// Sirve para cualquier agencia. Url = null si no hay enlace (sin albarán, agencia sin seguimiento o sin clave);
        /// 404 si el envío no existe.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/{id:int}/EnlaceSeguimiento")]
        [ResponseType(typeof(EnlaceSeguimientoEnvioDTO))]
        public async Task<IHttpActionResult> GetEnlaceSeguimiento(int id)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            (string url, _) = await EnlaceSeguimientoDe(envio);
            return Ok(new EnlaceSeguimientoEnvioDTO { Numero = envio.Numero, Url = url });
        }

        /// <summary>
        /// El enlace de seguimiento de un envío (NestoAPI#748) y el nombre de su agencia (null en el reparto propio, que no lee la
        /// agencia). Lo comparten …/EnlaceSeguimiento y …/Seguimiento (novedad 1743).
        /// </summary>
        private async Task<(string Url, string NombreAgencia)> EnlaceSeguimientoDe(EnviosAgencia envio)
        {
            AgenciaTransporte agencia = envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO
                ? null // no hace falta: se firma el número del envío
                : await db.AgenciasTransportes.FindAsync(envio.Agencia);
            string url = RegistroSeguimientoAgencias.UrlDeEnvio(envio.Numero, envio.Agencia, agencia?.Nombre,
                agencia?.Identificador, envio.CodigoBarras, envio.CodPostal, envio.Cliente, envio.Pedido ?? 0);
            return (url, agencia?.Nombre?.Trim());
        }

        /// <summary>Retornos pendientes de recibir (excluyendo el tipo "sin retorno" de cada
        /// agencia) — pestaña Retornos.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Retornos")]
        [ResponseType(typeof(List<EnvioAgenciaListadoDTO>))]
        public async Task<IHttpActionResult> GetEnviosRetornos(string empresa, int agencia, int tipoRetornoExcluido)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaListadoDTO> envios = await ProyectarListado(db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Agencia == agencia
                    && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                    && e.Retorno != tipoRetornoExcluido && e.FechaRetornoRecibido == null)
                .OrderBy(e => e.Fecha))
                .ToListAsync();
            return Ok(envios);
        }

        /*
        // GET: api/EnviosAgencias
        public IQueryable<EnviosAgencia> GetEnviosAgencias()
        {
            return db.EnviosAgencias;
        }
        */
        // GET: api/EnviosAgencias/5
        [ResponseType(typeof(EnviosAgencia))]
        public async Task<IHttpActionResult> GetEnviosAgencia(int id, string cliente)
        {
            //EnviosAgencia enviosAgencia = await db.EnviosAgencias.FindAsync(id);
            EnviosAgencia enviosAgencia = await (from c in db.EnviosAgencias where c.Numero==id && c.Cliente==cliente select c).FirstOrDefaultAsync();
            //EnviosAgencia enviosAgencia = await db.EnviosAgencias.FindAsync(id);
            if (enviosAgencia == null)
            {
                return NotFound();
            }
            
            return Ok(enviosAgencia);
        }

        // GET: api/EnviosAgencias/5
        [ResponseType(typeof(EnviosAgencia))]
        public async Task<IHttpActionResult> GetEnviosAgencia(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            EnviosAgencia enviosAgencia = await db.EnviosAgencias.FindAsync(id);
            if (enviosAgencia == null)
            {
                return NotFound();
            }

            return Ok(enviosAgencia);
        }

        // GET: api/EnviosAgencias/5
        [ResponseType(typeof(List<EnvioAgenciaDTO>))]
        public async Task<IHttpActionResult> GetEnviosAgencia(string empresa, int pedido)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            List<EnvioAgenciaDTO> enviosAgencia = await db.EnviosAgencias.Where(e => e.Empresa == empresa && e.Pedido == pedido).Include("AgenciasTransportes").Select(e => new EnvioAgenciaDTO {
                Numero = e.Numero,
                AgenciaId = e.Agencia,
                AgenciaIdentificador = e.AgenciasTransporte.Identificador,
                AgenciaNombre = e.AgenciasTransporte.Nombre,
                Estado = e.Estado,
                Retorno = e.Retorno,
                Fecha = e.Fecha,
                CodigoBarras = e.CodigoBarras,
                CodigoPostal = e.CodPostal,
                Cliente = e.Cliente,
                Pedido = (int)e.Pedido,
                DetalleEstado = e.DetalleEstado // NestoAPI#880: de aquí sale EntregaIncompleta
            }).ToListAsync();
            return Ok(enviosAgencia);
        }

        /// <summary>NestoAPI#725: código del 409 del PUT cuando cambia un dato que ya viajó a la agencia y no viene la confirmación.</summary>
        public const string CODIGO_CAMBIO_SIN_AGENCIA = "CAMBIO_SIN_AGENCIA";

        /// <summary>NestoAPI#725: longitud mínima del texto de la confirmación (con quién se habló en la agencia y cuándo).</summary>
        public const int LONGITUD_MINIMA_CONFIRMACION_AGENCIA = 5;

        /// <summary>
        /// NestoAPI#761 (sugerencia 906, 30/10/26; envíos 250390, 250391, 250271, 250177, 250162, 250161 y 250074): ¿este PUT le
        /// quita el retorno a un envío PENDIENTE («Recoger producto») sin que el usuario lo haya pedido (?quitarRetorno=true)?
        /// Misma agencia: si la cambia, el retorno puede no existir en la nueva y lo decide el usuario en Pendientes.
        /// </summary>
        internal static bool QuitaElRetornoDelPendienteSinPedirlo(EnviosAgencia registrado, EnviosAgencia nuevo, bool quitarRetorno)
            => !quitarRetorno && registrado != null && nuevo != null
            && registrado.Estado < Constantes.Agencias.ESTADO_EN_CURSO
            && registrado.Retorno > 0 && nuevo.Retorno == 0
            && registrado.Agencia == nuevo.Agencia;

        /// <summary>Sugerencia 906: la fila de EnviosHistoria que deja constancia de que se ha conservado el retorno.</summary>
        internal static EnvioHistoria HistoriaRetornoConservado(int numeroEnvio, short retorno, string usuario, DateTime ahora) => new EnvioHistoria
        {
            NumeroEnvio = numeroEnvio,
            Campo = "Retorno",
            ValorAnterior = retorno.ToString(),
            Observaciones = $"Se conserva el retorno {retorno} del envío pendiente: el cliente lo grababa sin retorno sin que el usuario lo quitara (sugerencia 906).",
            Usuario = usuario == null || usuario.Length <= 50 ? usuario : usuario.Substring(0, 50),
            FechaModificacion = ahora
        };

        // PUT: api/EnviosAgencias/5
        // PUT: api/EnviosAgencias/5?confirmadoConLaAgencia=true&confirmacionAgencia=<con quién y cuándo> (NestoAPI#725)
        // PUT: api/EnviosAgencias/5?quitarRetorno=true (sugerencia 906: el usuario le quita a mano el retorno a un pendiente)
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutEnviosAgencia(int id, EnviosAgencia enviosAgencia,
            bool confirmadoConLaAgencia = false, string confirmacionAgencia = null, bool quitarRetorno = false, bool yaEstaAqui = false)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (id != enviosAgencia.Numero)
            {
                return BadRequest();
            }

            if (confirmadoConLaAgencia && (confirmacionAgencia == null || confirmacionAgencia.Trim().Length < LONGITUD_MINIMA_CONFIRMACION_AGENCIA))
            {
                return BadRequest("Indique con quién ha hablado en la agencia y cuándo (al menos " +
                    $"{LONGITUD_MINIMA_CONFIRMACION_AGENCIA} caracteres): el cambio queda registrado con esa confirmación.");
            }

            // NestoAPI#596: el CP se graba canónico («4480 670» -> «4480-670»).
            enviosAgencia.CodPostal = CodigoPostalEnvio(enviosAgencia.CodPostal, Infraestructure.Direcciones.CodigoPostal.PaisIso(enviosAgencia.Pais));

            // Issue #135: Si la etiqueta pasa a estado >= en_curso, convertir el sentinel
            // de reembolso a 0 para evitar enviar valores negativos a la agencia
            if (enviosAgencia.Estado >= Constantes.Agencias.ESTADO_EN_CURSO && enviosAgencia.Reembolso < 0)
            {
                enviosAgencia.Reembolso = 0;
            }
            // Antes de comparar con lo registrado: las observaciones se graban recortadas.
            RecortarTextosLibres(enviosAgencia);

            // Where + ToListAsync (no FirstOrDefaultAsync con predicado): ver el «Limit1» de TramitacionEnviosService.
            EnviosAgencia registrado = (await db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Numero == id)
                .ToListAsync())
                .FirstOrDefault();

            // Carlos 04/12/26: pasar a tramitado a mano un envío con reembolso, no (el reembolso no se contabilizaría nunca)
            string tramitarAMano = registrado == null ? null
                : ReglaTramitarAManoConReembolso.Motivo(id, registrado.Estado, enviosAgencia.Estado, enviosAgencia.Reembolso, enviosAgencia.Agencia);
            if (tramitarAMano != null)
            {
                return BadRequest(tramitarAMano);
            }

            // Carlos 20/11/26: cambiar la agencia o pasar a un estado terminal un envío del reparto propio con bultos en una furgoneta, no.
            if (registrado != null && Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.CambioQueFrena(registrado, enviosAgencia.Agencia, enviosAgencia.Estado))
            {
                IHttpActionResult candadoPut = await CandadoFurgoneta(registrado);
                if (candadoPut != null)
                {
                    return candadoPut;
                }
            }

            // NestoAPI#870: registrar («Insertar e Imprimir») o tramitar un reenvío cuya caja original no ha vuelto: 409
            // ESPERANDO_CAJA (?yaEstaAqui=true lo fuerza y marca que ha vuelto).
            if (registrado != null && ReglasHaVuelto.PutLoHaceSalir(registrado.Estado, enviosAgencia.Estado))
            {
                IHttpActionResult sinCaja = await GuardaCajaReenvio(id, yaEstaAqui);
                if (sinCaja != null)
                {
                    return sinCaja;
                }
            }

            // NestoAPI#847 / Novedades 1162 (pedido 930294, envíos 250772 y 250782): registrar («Insertar e Imprimir») una etiqueta
            // pendiente del reparto propio cuando el pedido ya tiene otro envío suyo de hoy creaba la segunda parada. Lo mismo
            // que el POST: 409 con el que ya tiene, para reimprimirlo (el propio pendiente no cuenta).
            if (registrado != null && registrado.Estado < Constantes.Agencias.ESTADO_EN_CURSO && EnvioRepartoPropioRepetido.AplicaA(enviosAgencia))
            {
                EnviosAgencia existente = await EnvioRepartoPropioDelPedido(enviosAgencia.Empresa, enviosAgencia.Pedido.Value, excluirEnvio: id);
                if (existente != null)
                {
                    return Content(HttpStatusCode.Conflict, EnvioRepartoPropioRepetido.Respuesta(existente));
                }
            }

            // NestoAPI#725 (Carlos, 28/10/26; sustituye los bloqueos de #512, reembolso, y del envío 249990, retorno): nunca
            // una cosa en nuestra BD y otra en la de la agencia. Con CTT/Innovatrans los datos del envío viajaron al registrarlo
            // (imprimir la etiqueta): si este PUT cambia alguno, solo se guarda si el usuario confirma que la agencia se lo ha
            // confirmado por teléfono, y queda marcado. Si no, 409 y nada guardado. GLS (tramita al cierre) sigue igual.
            List<DatosQueViajaronALaAgencia.CampoCambiado> cambiosQueViajaron = new List<DatosQueViajaronALaAgencia.CampoCambiado>();
            if (registrado != null && DatosQueViajaronALaAgencia.EstaRegistradoEnLaAgencia(registrado.CodigoBarras, registrado.Estado,
                    _perfilesAgencias.Perfil(registrado.Agencia) is Infraestructure.Agencias.Perfiles.IPerfilConGestionRemota))
            {
                cambiosQueViajaron = DatosQueViajaronALaAgencia.Diferencias(registrado, enviosAgencia);
            }
            if (cambiosQueViajaron.Count > 0 && !confirmadoConLaAgencia)
            {
                List<string> campos = cambiosQueViajaron.Select(c => c.Campo).ToList();
                string mensaje = DatosQueViajaronALaAgencia.MensajeCambioSinAgencia(id, campos);
                var error = new HttpError(mensaje)
                {
                    ["Codigo"] = CODIGO_CAMBIO_SIN_AGENCIA,
                    ["Campos"] = campos,
                    ["Mensaje"] = mensaje
                };
                return ResponseMessage(new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new ObjectContent<HttpError>(error, new System.Net.Http.Formatting.JsonMediaTypeFormatter())
                });
            }
            // NestoAPI#778: en el reparto propio la FechaPagoReembolso no es «cobrado por la agencia» (la lleva desde que nace).
            if (cambiosQueViajaron.Any(c => c.Campo == "Reembolso") && NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.PagadoPorLaAgencia(registrado))
            {
                // Como en «Modificar datos» (Carlos 14/12/16): un reembolso ya cobrado no se toca.
                return BadRequest($"No se puede cambiar el reembolso del envío {id}, porque ya está cobrado.");
            }

            // Sugerencia 906: el retorno de un pendiente («Recoger producto») solo lo quita el usuario. Si llega a 0 sin
            // ?quitarRetorno=true (Nesto se lo había pisado en pantalla al imprimir), se conserva, queda en la historia del
            // envío y en ELMAH. No se bloquea: el envío sale, y con su retorno.
            EnvioHistoria historiaRetorno = null;
            if (QuitaElRetornoDelPendienteSinPedirlo(registrado, enviosAgencia, quitarRetorno))
            {
                string usuarioRetorno = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                enviosAgencia.Retorno = registrado.Retorno;
                historiaRetorno = HistoriaRetornoConservado(id, registrado.Retorno, usuarioRetorno, DateTime.Now);
                RegistrarEnElmah(new Exception($"[Retorno pendiente 906] Envío {id} (pedido {registrado.Pedido}, agencia {registrado.Agencia}): " +
                    $"el PUT de {usuarioRetorno} lo grababa sin retorno y el pendiente tenía el {registrado.Retorno}. Se conserva."));
            }

            // NestoAPI#785 (929609 / 250432): al registrar (imprimir) una etiqueta pendiente que se creó con reembolso 0 antes del
            // picking, se recalcula; contra reembolso, ya facturado y a 0 €, no se imprime (409). Cambiar el reembolso de un pendiente
            // deja la marca de «cambiado a mano», que el registro respeta.
            EnvioHistoria historiaReembolso = null;
            var avisos = new List<string>();
            if (registrado != null && registrado.Estado < Constantes.Agencias.ESTADO_EN_CURSO && registrado.Pedido.HasValue)
            {
                string usuarioReembolso = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                if (enviosAgencia.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
                {
                    // Solo si la pantalla no trae otro importe (lo que teclee el usuario manda).
                    ResultadoReembolsoPendiente decision = registrado.Reembolso == 0m && enviosAgencia.Reembolso == 0m
                        ? DecidirReembolsoPendienteAlRegistrar(registrado)
                        : null;
                    if (decision?.Decision == DecisionReembolsoPendiente.Bloqueado)
                    {
                        RegistrarEnElmah(new Exception($"[Reembolso pendiente #785] Envío {id} (pedido {registrado.Pedido}): no se registra. {decision.Aviso}"));
                        var error = new HttpError(decision.Aviso)
                        {
                            ["Codigo"] = ReembolsoEtiquetaPendiente.CODIGO_REEMBOLSO_CERO,
                            ["Mensaje"] = decision.Aviso
                        };
                        return ResponseMessage(new HttpResponseMessage(HttpStatusCode.Conflict)
                        {
                            Content = new ObjectContent<HttpError>(error, new System.Net.Http.Formatting.JsonMediaTypeFormatter())
                        });
                    }
                    if (decision?.Decision == DecisionReembolsoPendiente.Recalculado)
                    {
                        enviosAgencia.Reembolso = decision.Reembolso;
                        historiaReembolso = ReembolsoEtiquetaPendiente.FilaRecalculado(id, registrado.Reembolso, usuarioReembolso, DateTime.Now);
                    }
                    if (decision != null && decision.Aviso != null)
                    {
                        avisos.Add(decision.Aviso);
                        RegistrarEnElmah(new Exception($"[Reembolso pendiente #785] Envío {id} (pedido {registrado.Pedido}): {decision.Aviso}"));
                    }
                }
                else if (registrado.Reembolso != enviosAgencia.Reembolso)
                {
                    historiaReembolso = ReembolsoEtiquetaPendiente.FilaCambioManual(id, registrado.Reembolso, enviosAgencia.Reembolso, usuarioReembolso, DateTime.Now);
                }
            }

            // NestoAPI#546 (28/09/26, envíos 249165/249181/249182): un pendiente de GLS se guardó con el
            // servicio 48 / horario 0 de CTT. Solo se valida si el envío está pendiente o si el PUT toca
            // agencia/servicio/horario/retorno: los tramitados con datos históricos se pueden seguir tocando.
            if (registrado == null || CatalogoServiciosAgencias.DebeValidarModificacion(registrado.Estado, registrado.Agencia,
                    registrado.Servicio, registrado.Horario, registrado.Retorno, enviosAgencia))
            {
                string errorCatalogo = CatalogoServiciosAgencias.Validar(enviosAgencia);
                if (errorCatalogo != null)
                {
                    return BadRequest($"Envío {id}: {errorCatalogo}");
                }
            }

            // Incidencia 1689 (envío 252192): al cambiar de agencia un envío sin tramitar, el código calculado en local por la anterior
            // y no registrado en ella se vacía (la nueva le pone el suyo). Si puede estar vivo en la anterior (CTT, Innovatrans, GLS
            // grabado o sin saberlo), se conserva como antes y queda en ELMAH.
            EnvioHistoria historiaCodigo = await DecidirCodigoAlCambiarDeAgencia(registrado, enviosAgencia, avisos);

            enviosAgencia.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            // NestoAPI#778: pasa a reparto propio (o cambia su reembolso) → pagado; vuelve a una agencia de fuera → pendiente.
            NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.AplicarFechaPago(enviosAgencia, registrado?.Agencia);

            if (historiaReembolso != null)
            {
                _ = db.EnviosHistorias.Add(historiaReembolso);
            }
            if (historiaCodigo != null)
            {
                _ = db.EnviosHistorias.Add(historiaCodigo);
            }

            try
            {
                if (cambiosQueViajaron.Count > 0)
                {
                    // Confirmado con la agencia: se guarda y queda marcado (historia + Modificaciones, y el reembolso contabilizado).
                    string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
                    ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
                    _ = await servicio.GuardarCambioConfirmadoPorAgenciaAsync(id, cambiosQueViajaron, registrado.Estado, registrado.Reembolso, enviosAgencia.Reembolso,
                        confirmacionAgencia.Trim(), usuario, async () =>
                        {
                            MarcarEnvioModificado(enviosAgencia);
                            _ = await db.SaveChangesAsync();
                        });
                }
                else
                {
                    MarcarEnvioModificado(enviosAgencia);
                    if (historiaRetorno != null)
                    {
                        _ = db.EnviosHistorias.Add(historiaRetorno);
                    }
                    _ = await db.SaveChangesAsync();
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!EnviosAgenciaExists(id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            // NestoAPI#881: el PUT adjunta la entidad entera (sin valores originales), así que el guardado no ve qué ha cambiado: se
            // compara aquí con lo registrado. Si cambia una parada del reparto propio, las PDA lo releen (agrupado; nunca lanza).
            if (registrado != null && Infraestructure.Agencias.RepartoPropio.CambiosParadasReparto.AfectaAlReparto(EntityState.Modified,
                    Infraestructure.Agencias.RepartoPropio.FotoEnvioParada.De(registrado), Infraestructure.Agencias.RepartoPropio.FotoEnvioParada.De(enviosAgencia)))
            {
                AvisarRepartoCambiado?.Invoke(enviosAgencia.Usuario);
            }

            // Novedad 1366: un PUT que lo deja entregado o cerrado a mano anula su reenvío sin tramitar (nunca hace fallar el PUT)
            if (registrado != null && ReenvioEntregadoPorLaAgencia.PasaATerminado(registrado.Estado, enviosAgencia.Estado))
            {
                _ = await AnularReenvioSobrante(enviosAgencia, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            }

            // Incidencia 1328: al registrar o tocar un envío que aún está en el almacén, sus pickings (unión; nunca hace fallar el PUT).
            if (Infraestructure.Agencias.ReglasPickingsEnvio.ApuntarAlModificar(registrado?.Estado, enviosAgencia.Estado))
            {
                await PickingsEnvio.ApuntarDesdeLineasAsync(id, enviosAgencia.Pedido ?? registrado?.Pedido, enviosAgencia.Usuario);
            }

            // Sugerencia 1701 (corte 2): pasado a tramitado a mano, como al tramitar (después de los pickings: los necesita). Nunca hace fallar el PUT.
            if (registrado != null && registrado.Estado < Constantes.Agencias.ESTADO_TRAMITADO && enviosAgencia.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                && enviosAgencia.Estado != Constantes.Agencias.ESTADO_DEVUELTO && CierreTrasTramitar != null)
            {
                try
                {
                    List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> anteriores =
                        await CierreTrasTramitar(id, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
                    avisos.AddRange((anteriores ?? new List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>())
                        .Where(a => !string.IsNullOrWhiteSpace(a?.Mensaje)).Select(a => a.Mensaje));
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"{Infraestructure.Agencias.RepartoPropio.ServicioCierreAutomaticoRepartoPropio.PREFIJO} Envío {id} pasado a tramitado: " +
                        $"no se ha podido mirar si sustituye a un incidentado: {ex.Message}", ex));
                }
            }

            // NestoAPI#595 (slice 2): sombra de la plaza y el código de barras (solo lectura + log; nunca hace fallar el PUT).
            await SombraPlazaYCodigoBarras(enviosAgencia, registrado != null, registrado?.CodigoBarras);

            // Nesto#340 (Agencias, slice A2): se devuelve la RowVersion refrescada para que el
            // cliente pueda encadenar modificaciones sobre el mismo objeto sin recargar (antes
            // 204 sin cuerpo; 200 con cuerpo es compatible con quien solo mira IsSuccessStatusCode).
            // NestoAPI#785: el reembolso con el que ha quedado y los avisos (recalculado o respetado), para quien los quiera leer.
            return Ok(new { enviosAgencia.RowVersion, enviosAgencia.Reembolso, Avisos = avisos });
        }

        /// <summary>
        /// Incidencia 1689: lo que pasa con el código de barras de un envío que cambia de agencia (<see cref="ReglaCodigoBarrasCambioAgencia"/>).
        /// Si se vacía, la fila de la historia (aún sin añadir) y un aviso; si se conserva, ELMAH. Nunca lanza.
        /// </summary>
        private async Task<EnvioHistoria> DecidirCodigoAlCambiarDeAgencia(EnviosAgencia registrado, EnviosAgencia enviosAgencia, List<string> avisos)
        {
            if (ReglaCodigoBarrasCambioAgencia.Decidir(registrado, enviosAgencia, false, false) == ReglaCodigoBarrasCambioAgencia.Decision.NoAplica)
            {
                return null;
            }
            bool? grabadoEnGls = null;
            if (AgenciasGls.Es(registrado.Agencia))
            {
                try
                {
                    grabadoEnGls = await (GrabacionAnteriorGls ?? CambiosGrabacionGls.DesdeLaBD(db))(registrado) != null;
                }
                catch (Exception ex)
                {
                    RegistrarEnElmah?.Invoke(new Exception($"[Código de barras al cambiar de agencia] Envío {registrado.Numero}: no se ha podido saber si está grabado en GLS. {ex.Message}", ex));
                }
            }
            bool conGestionRemota = _perfilesAgencias.Perfil(registrado.Agencia) is Infraestructure.Agencias.Perfiles.IPerfilConGestionRemota;
            ReglaCodigoBarrasCambioAgencia.Decision decision = ReglaCodigoBarrasCambioAgencia.Decidir(registrado, enviosAgencia, conGestionRemota, grabadoEnGls);
            string codigo = registrado.CodigoBarras.Trim();
            if (decision == ReglaCodigoBarrasCambioAgencia.Decision.Conservar)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Código de barras al cambiar de agencia] Envío {registrado.Numero} (pedido {registrado.Pedido}): pasa de la agencia " +
                    $"{registrado.Agencia} a la {enviosAgencia.Agencia} y conserva el código {codigo}, porque puede estar vivo en la anterior" +
                    $"{(AgenciasGls.Es(registrado.Agencia) ? (grabadoEnGls == null ? " (no se ha podido saber si está grabado en GLS)" : " (está grabado en GLS)") : string.Empty)}."));
                return null;
            }
            enviosAgencia.CodigoBarras = string.Empty;
            avisos.Add($"El envío {registrado.Numero} cambia de agencia: se quita el código de barras {codigo} de la anterior, que no vale en la nueva.");
            return ReglaCodigoBarrasCambioAgencia.Historia(registrado.Numero, codigo,
                ReglaCodigoBarrasCambioAgencia.ObservacionesCambioAgencia(registrado.Agencia, enviosAgencia.Agencia),
                UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")), DateTime.Now);
        }

        private IDatosReembolsoEtiquetaPendiente datosReembolsoPendiente;
        /// <summary>NestoAPI#785: lo que lee el registro de una etiqueta pendiente para decidir su reembolso. Sustituible en los tests.</summary>
        internal IDatosReembolsoEtiquetaPendiente DatosReembolsoPendiente
        {
            get => datosReembolsoPendiente ?? (datosReembolsoPendiente = new DatosReembolsoEtiquetaPendienteEF(db, () => ServicioPedidosVenta));
            set => datosReembolsoPendiente = value;
        }

        /// <summary>NestoAPI#785: best-effort; si no se puede leer, el PUT sigue como antes (y queda en ELMAH).</summary>
        private ResultadoReembolsoPendiente DecidirReembolsoPendienteAlRegistrar(EnviosAgencia registrado)
        {
            try
            {
                string empresa = registrado.Empresa?.Trim();
                int pedido = registrado.Pedido.Value;
                decimal calculado = DatosReembolsoPendiente.ReembolsoCalculado(empresa, pedido);
                bool aMano = DatosReembolsoPendiente.ReembolsoCambiadoAMano(registrado.Numero);
                decimal facturado = calculado > 0m ? 0m : DatosReembolsoPendiente.FacturadoContraReembolsoSinCobrar(empresa, pedido);
                return ReembolsoEtiquetaPendiente.Decidir(registrado.Numero, registrado.Reembolso, calculado, aMano, facturado);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Reembolso pendiente #785] Envío {registrado.Numero}: no se pudo comprobar el reembolso. {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// El PUT marca la entidad entera como Modified. NestoAPI#259: DetalleEstado lo escribe SOLO el poll de seguimiento,
        /// así que se excluye del UPDATE (el cliente lo pisaría con el valor que cargó al abrir la pestaña).
        /// internal virtual para interceptarlo en los tests (db.Entry no es fakeable).
        /// </summary>
        internal virtual void MarcarEnvioModificado(EnviosAgencia enviosAgencia)
        {
            db.Entry(enviosAgencia).State = EntityState.Modified;
            db.Entry(enviosAgencia).Property(e => e.DetalleEstado).IsModified = false;
        }

        // POST: api/EnviosAgencias/5/Tramitar
        // Tramita un envío con la agencia (server-side): lo inserta en su API, guarda el albarán y los
        // bultos y devuelve la etiqueta ZPL para la Zebra. Solo agencias con gestión remota (hoy
        // Innovatrans); el resto devuelve BadRequest. Idempotente: si el envío ya tiene albarán, NO
        // reinserta (evita envío fantasma + cobro doble), solo reimprime la etiqueta. Crea envío REAL.
        // Sugerencia 1773: ?avisaRutaAjena=true y ?confirmarRutaAjena=true (ver GuardaRutaAjena); sin ellos, como siempre.
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Tramitar")]
        [ResponseType(typeof(TramitarEnvioResultadoDTO))]
        public async Task<IHttpActionResult> TramitarEnvio(int id, bool yaEstaAqui = false, bool avisaRutaAjena = false, bool confirmarRutaAjena = false)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            // NestoAPI#870: un reenvío no se registra en la agencia hasta que la caja del original ha vuelto (o «Ya está aquí»).
            if (envio.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
            {
                IHttpActionResult sinCaja = await GuardaCajaReenvio(id, yaEstaAqui);
                if (sinCaja != null)
                {
                    return sinCaja;
                }
            }
            // NestoAPI#698: el envío de un pedido retenido no se registra en la agencia (ni se reimprime). NestoAPI#831: un aplazado
            // sí saca la etiqueta del reparto propio (con su día de reparto); la de las demás agencias, no.
            string retenido = await MotivoRetenido(envio.Empresa, envio.Pedido, EsEtiquetaRepartoPropio(envio));
            if (retenido != null)
            {
                return Content(HttpStatusCode.Conflict, retenido);
            }
            // Sugerencia 1773: por el reparto propio, un pedido de otra ruta se pregunta antes de tocar nada.
            (IHttpActionResult preguntaRuta, string rutaAjenaConfirmada) = await GuardaRutaAjena(envio, avisaRutaAjena, confirmarRutaAjena);
            if (preguntaRuta != null)
            {
                return preguntaRuta;
            }
            // Incidencia 1689 (envío 252192): un envío del reparto propio con el código de otra agencia se registra como si no lo tuviera.
            QuitarCodigoAjenoRepartoPropio(envio);
            // NestoAPI#831: la primera vez, el día de reparto del envío del reparto propio sale del pedido (también si lo grabó Nesto)
            if (EsEtiquetaRepartoPropio(envio) && string.IsNullOrWhiteSpace(envio.CodigoBarras) && envio.Estado <= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                await FijarFechaRepartoPropio(envio);
            }

            // NestoAPI#552 (fase 2): con el interruptor encendido, la API graba el envío de GLS ella misma. Apagado (por
            // defecto), GLS sigue dando el 400 de abajo y se tramita desde Nesto (AgenciaASM). Fase 5: la 1 y la 5.
            if (AgenciasGls.Es(envio.Agencia) && GlsTramitarPorApi())
            {
                return await TramitarGls(envio);
            }

            IAgenciaRemota agencia = fabricaAgenciasRemotas.Crear(envio.Agencia);
            if (agencia == null)
            {
                return BadRequest($"La agencia {envio.Agencia} no tiene gestión remota en el servidor.");
            }

            // Idempotencia: si ya hay albarán, "tramitar" = reimprimir (no reinsertar).
            if (!string.IsNullOrWhiteSpace(envio.CodigoBarras))
            {
                string sinEtiqueta = await MotivoSinEtiquetaRepartoPropio(envio); // NestoAPI#847: recogida o cobro
                if (sinEtiqueta != null)
                {
                    return Content(HttpStatusCode.Conflict, sinEtiqueta);
                }
                (EtiquetaDataTrans reimpresion, AgenciaRemotaException errorReimpresion) = await ReimprimirSeguro(agencia, envio.CodigoBarras.Trim());
                bool reimpresionOk = reimpresion != null && reimpresion.Exito && reimpresion.EsZpl;
                if (FallosAgenciaRemota.NoResponde(errorReimpresion))
                {
                    // Sugerencia 507: con la agencia caída, el aviso de Nesto#412 (borrar el código de barras) despistaría.
                    await AuditarTramitacion(envio, agencia, false, errorReimpresion.Message);
                    return RespuestaAgenciaNoResponde(await NombreAgenciaDe(envio), errorReimpresion, envio, "Tramitar (reimpresión)");
                }
                await AuditarTramitacion(envio, agencia, reimpresionOk, reimpresionOk ? null : "No se pudo reimprimir la etiqueta.");
                if (!reimpresionOk)
                {
                    // Nesto#412: si el código de barras no es un albarán real de esta agencia (p. ej.
                    // un envío que heredó el código local de OTRA agencia), la reimpresión falla
                    // SIEMPRE y el mensaje genérico no daba pista de cómo salir del bucle.
                    return Content(HttpStatusCode.BadGateway,
                        $"No se pudo reimprimir la etiqueta del albarán {envio.CodigoBarras.Trim()}. " +
                        "Si ese código no es un albarán de esta agencia (p. ej. viene de una etiqueta de otra agencia), " +
                        "borra el código de barras del envío para que se registre de nuevo con albarán propio.");
                }
                // NestoAPI#739: si el cierre del reparto propio falló la otra vez, se hace ahora.
                IHttpActionResult sinCerrar = await CerrarRepartoPropioSiToca(envio);
                if (sinCerrar != null)
                {
                    return sinCerrar;
                }
                await DejarRastroRutaAjena(envio, rutaAjenaConfirmada);
                return Ok(ConIncidentadosAnteriores(AResultado(envio, envio.CodigoBarras.Trim(), envio.Bultos, reimpresion, reimpresion: true)));
            }

            // NestoAPI#546: no se registra en la agencia un envío con un servicio/horario/retorno que no es suyo.
            string errorCatalogo = CatalogoServiciosAgencias.Validar(envio);
            if (errorCatalogo != null)
            {
                return BadRequest($"Envío {id}: {errorCatalogo}");
            }

            ResultadoTramitacionRemota resultado;
            try
            {
                resultado = await agencia.InsertarYEtiquetarAsync(MapearEnvioRemoto(envio));
            }
            catch (AgenciaRemotaException ex)
            {
                await AuditarTramitacion(envio, agencia, false, ex.Message);
                if (FallosAgenciaRemota.NoResponde(ex))
                {
                    // Sugerencia 507: «CTT no responde…» en vez de «CTT (Insertar) respondió HTTP 500: …». Con un timeout
                    // en el alta CTT pudo crearlo sin que llegara la respuesta: se avisa de mirarlo antes de reintentar.
                    return RespuestaAgenciaNoResponde(await NombreAgenciaDe(envio), ex, envio, "Tramitar",
                        puedeHaberseCreado: FallosAgenciaRemota.EsTimeout(ex));
                }
                return Content(HttpStatusCode.BadGateway, ex.Message);
            }

            // Si la agencia asignó albarán, el envío YA existe en su sistema: hay que persistirlo SIEMPRE
            // (aunque la etiqueta haya fallado) para no reinsertarlo en un reintento (envío fantasma +
            // cobro doble). Si no hubo albarán (inserción rechazada), el envío queda intacto/pendiente.
            if (!string.IsNullOrWhiteSpace(resultado.Albaran))
            {
                envio.CodigoBarras = resultado.Albaran;
                envio.Bultos = (short)resultado.Bultos;
                envio.Estado = (short)Constantes.Agencias.ESTADO_EN_CURSO;
                // Issue #135: con el envío ya tramitado, el sentinel de reembolso (<0) pasa a 0.
                if (envio.Reembolso < 0)
                {
                    envio.Reembolso = 0;
                }
                envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                envio.FechaModificacion = DateTime.Now;
                // CRÍTICO: persistir el registro (albarán/estado) ANTES de auditar; si no, un fallo de la
                // auditoría dejaría un envío registrado en la agencia pero no en nuestra BD (envío fantasma).
                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbEntityValidationException ex)
                {
                    // El envío YA está registrado en la agencia (albarán resultado.Albaran) pero no se
                    // pudo guardar en nuestra BD. Logueamos el detalle de los ValidationErrors (que el
                    // mensaje genérico de EF oculta) CON el albarán, para diagnosticar el campo y poder
                    // recuperar el envío sin perderlo.
                    string detalle = DescribirErroresValidacion(ex);
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"Innovatrans registró el envío {envio.Numero} (albarán {resultado.Albaran}) pero falló al guardar en BD: {detalle}", ex)));
                    return Content(HttpStatusCode.InternalServerError,
                        $"Se registró en la agencia (albarán {resultado.Albaran}) pero no se pudo guardar en nuestra BD: {detalle}");
                }
            }

            if (!resultado.Exito)
            {
                // Dos casos: (a) inserción rechazada (sin albarán, el envío queda intacto/pendiente) o
                // (b) registrado pero sin etiqueta ZPL válida (el albarán ya quedó guardado arriba, así
                // que un reintento reimprimirá en vez de reinsertar). En ambos: BadGateway con el motivo.
                await AuditarTramitacion(envio, agencia, false, resultado.Error);
                return Content(HttpStatusCode.BadGateway, resultado.Error);
            }

            await AuditarTramitacion(envio, agencia, true, null);

            IHttpActionResult noCerrado = await CerrarRepartoPropioSiToca(envio);
            if (noCerrado != null)
            {
                return noCerrado;
            }
            await DejarRastroRutaAjena(envio, rutaAjenaConfirmada);

            return Ok(ConIncidentadosAnteriores(AResultado(envio, resultado.Albaran, (short)resultado.Bultos, resultado.Etiqueta, reimpresion: false)));
        }

        /// <summary>Sugerencia 1773: la ruta del pedido de un envío. Sustituible en los tests.</summary>
        internal Func<EnviosAgencia, Task<string>> RutaDelPedidoDelEnvio { get; set; }

        /// <summary>Sugerencia 1773: la fila de Modificaciones (envío, JSON, usuario) al confirmar. Sustituible en los tests.</summary>
        internal Func<int, string, string, Task> ApuntarRutaAjena { get; set; }

        /// <summary>
        /// Sugerencia 1773 (envío 252439, pedido 933064): EL sitio donde se mira si un envío del reparto propio, aún sin tramitar, es de un
        /// pedido de otra ruta (<see cref="Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena"/>). Lo usan Tramitar,
        /// ConfirmarTramitacion e ImprimirEtiqueta y, a través de ellos, la etiqueta del packing de Ariadna. Con <paramref name="avisa"/> y sin confirmar, el 409;
        /// confirmado, la ruta ajena, para el rastro. Sin ninguno de los dos no se lee nada. Un tramitado ya se decidió: reimprimirlo no
        /// pregunta. Si no se puede leer la ruta, ELMAH y adelante.
        /// </summary>
        private async Task<(IHttpActionResult Respuesta, string RutaConfirmada)> GuardaRutaAjena(EnviosAgencia envio, bool avisa, bool confirmar)
        {
            if ((!avisa && !confirmar) || !EsEtiquetaRepartoPropio(envio) || envio.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                || !envio.Pedido.HasValue || envio.Pedido.Value <= 0)
            {
                return (null, null);
            }
            string ruta;
            try
            {
                ruta = RutaDelPedidoDelEnvio != null
                    ? await RutaDelPedidoDelEnvio(envio)
                    : await Infraestructure.Agencias.RepartoPropio.FechaRepartoPropio.RutaDelPedidoAsync(db, envio);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Reparto propio, sugerencia 1773] No se ha podido leer la ruta del pedido {envio.Pedido} del envío {envio.Numero}: {ex.Message}", ex));
                return (null, null);
            }
            if (Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.Decidir(envio.Agencia, ruta, avisa, confirmar)
                == Infraestructure.Agencias.RepartoPropio.DecisionRutaAjena.Preguntar)
            {
                return (Content(HttpStatusCode.Conflict,
                    Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.Conflicto(envio.Numero, envio.Pedido.Value, ruta)), null);
            }
            return (null, Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.EsRutaAjena(envio.Agencia, ruta) ? ruta : null);
        }

        /// <summary>
        /// Sugerencia 1773: quién siguió adelante con una ruta ajena, en dbo.Modificaciones. Justo después de tramitar y no en su mismo
        /// guardado: el envío ya está hecho y un fallo del rastro no lo puede impedir (ELMAH).
        /// </summary>
        private async Task DejarRastroRutaAjena(EnviosAgencia envio, string rutaConfirmada)
        {
            if (rutaConfirmada == null)
            {
                return;
            }
            try
            {
                string usuario = RastroBorradoEnvio.Recortar(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), 50);
                string json = Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.RastroJson(envio.Pedido.Value, rutaConfirmada);
                await (ApuntarRutaAjena ?? ApuntarRutaAjenaEnLaBD)(envio.Numero, json, usuario);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Reparto propio, sugerencia 1773] Envío {envio.Numero} tramitado con la ruta ajena {rutaConfirmada} confirmada, pero no se ha podido dejar el rastro: {ex.Message}", ex));
            }
        }

        private Task ApuntarRutaAjenaEnLaBD(int envio, string json, string usuario)
            => db.Database.ExecuteSqlCommandAsync(
                "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p0, @p1, @p2, @p3)",
                Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.TABLA_RASTRO,
                envio.ToString(System.Globalization.CultureInfo.InvariantCulture), json, usuario);

        /// <summary>
        /// Incidencia 1689: si el envío es del reparto propio, sin tramitar y con un código que no es el suyo
        /// (<see cref="ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio"/>), se le quita (en memoria) y se apunta en su historia
        /// con el código anterior; se graba con el alta. True si lo ha quitado.
        /// </summary>
        private bool QuitarCodigoAjenoRepartoPropio(EnviosAgencia envio)
        {
            if (!ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(envio))
            {
                return false;
            }
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            _ = db.EnviosHistorias.Add(ReglaCodigoBarrasCambioAgencia.Historia(envio.Numero, envio.CodigoBarras,
                ReglaCodigoBarrasCambioAgencia.OBSERVACIONES_RESCATE, usuario, DateTime.Now));
            envio.CodigoBarras = string.Empty;
            return true;
        }

        /// <summary>
        /// NestoAPI#739: el reparto propio no tiene «cierre del día» con nadie: registrado el envío (albarán RP{envío} y bultos),
        /// queda Tramitado en el acto (el mismo cierre que ConfirmarTramitacion, que para esta agencia NO contabiliza el
        /// reembolso: eso es al entregar). Así el repartidor lo ve en Ariadna sin que nadie tenga que tramitarlo en Nesto.
        /// Null si no toca o ha ido bien; si falla, la respuesta de error (el envío ya tiene albarán: reintentar lo cierra).
        /// </summary>
        /// <summary>
        /// NestoAPI#831: el día de reparto de un envío del reparto propio (<see cref="NestoAPI.Infraestructure.Agencias.RepartoPropio.FechaRepartoPropio"/>), con lo que hay en la
        /// BD. Sustituible en los tests.
        /// </summary>
        internal Func<EnviosAgencia, Task<DateTime>> FechaRepartoPropioDe { get; set; }

        /// <summary>
        /// NestoAPI#831: antes de registrar el envío del reparto propio, su FechaEntrega pasa a ser el día de reparto del pedido
        /// (la misma regla que la propuesta; así también vale para el que grabó Agencias de Nesto con «mañana»). Si no se puede
        /// calcular, se queda la que tenga (nunca impide la etiqueta).
        /// </summary>
        private async Task FijarFechaRepartoPropio(EnviosAgencia envio)
        {
            try
            {
                DateTime dia = FechaRepartoPropioDe != null
                    ? await FechaRepartoPropioDe(envio)
                    : await NestoAPI.Infraestructure.Agencias.RepartoPropio.FechaRepartoPropio.DelEnvioAsync(db, envio, DateTime.Today,
                        NestoAPI.Infraestructure.Agencias.RepartoPropio.FechaRepartoPropio.EsDiaSinReparto);
                if (envio.FechaEntrega?.Date != dia.Date)
                {
                    envio.FechaEntrega = dia.Date;
                }
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Reparto propio #831] No se ha podido calcular el día de reparto del envío {envio.Numero}: {ex.Message}", ex));
            }
        }

        /// <summary>Sugerencia 1701 (corte 2): lo que dejó <see cref="CerrarRepartoPropioSiToca"/> sobre los incidentados anteriores del pedido.</summary>
        private List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> incidentadosAnterioresAlTramitar;

        private TramitarEnvioResultadoDTO ConIncidentadosAnteriores(TramitarEnvioResultadoDTO resultado)
        {
            if (resultado != null && incidentadosAnterioresAlTramitar != null)
            {
                resultado.EnviosIncidentadosAnteriores = incidentadosAnterioresAlTramitar;
            }
            return resultado;
        }

        private async Task<IHttpActionResult> CerrarRepartoPropioSiToca(EnviosAgencia envio)
        {
            if (envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO || envio.Estado != Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return null;
            }
            try
            {
                ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
                ResultadoTramitacionEnvio cierre = await servicio.TramitarAsync(envio.Numero, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
                incidentadosAnterioresAlTramitar = cierre?.EnviosIncidentadosAnteriores;
                return null;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reparto propio #739] El envío {envio.Numero} tiene sus bultos numerados pero no se ha podido dar por tramitado: {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError,
                    $"El envío {envio.Numero} tiene sus bultos numerados ({envio.CodigoBarras?.Trim()}), pero no se ha podido dar por tramitado: {ex.Message} " +
                    "Vuelva a tramitarlo: no se duplica.");
            }
        }

        // ========== NestoAPI#552 (fase 2): GLS tramitado por la API, detrás de Agencias:GlsTramitarPorApi ==========

        /// <summary>NestoAPI#552 (fase 2): el interruptor (Web.config, apagado por defecto). Sustituible en los tests.</summary>
        internal Func<bool> GlsTramitarPorApi { get; set; } = InterruptorTramitacionGls.EstaActivo;

        /// <summary>NestoAPI#552 (fase 2): el WS de GLS. En los tests, un fake: nada sale hacia GLS.</summary>
        internal IClienteGrabaServiciosGls ClienteGls { get; set; } = new ClienteGrabaServiciosGls();

        /// <summary>NestoAPI#552 (fase 2): el día de tramitación, que es la fecha que se manda a GLS.</summary>
        internal Func<DateTime> HoyGls { get; set; } = () => DateTime.Today;

        /// <summary>NestoAPI#552 (fase 2): la empresa remitente y la agencia del envío (uid y prefijo). Sustituible en los tests.</summary>
        internal Func<EnviosAgencia, Task<(Empresa Empresa, AgenciaTransporte Agencia)>> CargarDatosGls { get; set; }

        /// <summary>Lo que lleva AgenciasLlamadasWeb.Agencia en las llamadas a GLS: lo mismo que Nesto (la sombra las busca así).</summary>
        internal const string AGENCIA_LLAMADAS_GLS = SombraPeticionesGls.AGENCIA_LLAMADAS;

        /// <summary>
        /// NestoAPI#552 (fase 2): PRIMER paso de tramitar un envío de GLS, como hoy AgenciaASM.LlamadaWebService en Nesto: lo graba
        /// en GLS (GrabaServicios) con la petición de <see cref="PeticionGls"/> y la fecha del día de tramitación, y deja la
        /// llamada en AgenciasLlamadasWeb igual que Nesto (Agencia «ASM», el SOAP tal cual). No cierra el envío: el segundo paso
        /// sigue siendo ConfirmarTramitacion. GLS no devuelve etiqueta en esta llamada (la sigue montando Nesto).
        /// Repetirlo es inocuo: GLS contesta «ya existe el código de barras» (-33) y se da por bueno, como en Nesto.
        /// </summary>
        private async Task<IHttpActionResult> TramitarGls(EnviosAgencia envio)
        {
            GrabacionGls grabacion = await GrabarEnGls(envio);
            if (grabacion.Exito)
            {
                return Ok(grabacion.Resultado);
            }
            if (grabacion.NoResponde)
            {
                // Reintentar no duplica: si GLS llegó a grabarlo, contestará -33 y se dará por bueno.
                return RespuestaAgenciaNoResponde("GLS", grabacion.Fallo, envio, "Tramitar");
            }
            if (grabacion.Estado == HttpStatusCode.BadRequest)
            {
                return BadRequest(grabacion.Mensaje);
            }
            return Content(grabacion.Estado, grabacion.Mensaje);
        }

        /// <summary>NestoAPI#552 (fase 4): lo que ha pasado al grabar un envío en GLS, para el envío suelto y para «Tramitar todos».</summary>
        internal class GrabacionGls
        {
            public TramitarEnvioResultadoDTO Resultado { get; set; }
            public HttpStatusCode Estado { get; set; }
            public string Mensaje { get; set; }
            /// <summary>GLS no responde (5xx sin XML, timeout, sin conexión): <see cref="Fallo"/> lleva el detalle.</summary>
            public bool NoResponde { get; set; }
            public Exception Fallo { get; set; }
            public bool Exito => Resultado != null;

            public static GrabacionGls Mal(HttpStatusCode estado, string mensaje) => new GrabacionGls { Estado = estado, Mensaje = mensaje };
        }

        /// <summary>
        /// NestoAPI#552 (fase 2, extraído en la fase 4): el núcleo de grabar un envío en GLS (GrabaServicios), común a
        /// POST {id}/Tramitar y a «Tramitar todos». Audita la llamada en AgenciasLlamadasWeb como Nesto.
        /// </summary>
        private async Task<GrabacionGls> GrabarEnGls(EnviosAgencia envio)
        {
            if (envio.Estado >= Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return GrabacionGls.Mal(HttpStatusCode.Conflict, $"El envío {envio.Numero} ya está tramitado.");
            }

            string errorCatalogo = CatalogoServiciosAgencias.Validar(envio);
            if (errorCatalogo != null)
            {
                return GrabacionGls.Mal(HttpStatusCode.BadRequest, $"Envío {envio.Numero}: {errorCatalogo}");
            }

            (Empresa empresa, AgenciaTransporte agenciaTransporte) = await (CargarDatosGls ?? CargarDatosGlsDeLaBD)(envio);
            if (empresa == null)
            {
                return GrabacionGls.Mal(HttpStatusCode.BadRequest, $"No se encuentra la empresa {envio.Empresa?.Trim()} del envío {envio.Numero}.");
            }

            // Issue #135: el centinela «no cobrar» (-1) no puede viajar a GLS como importe negativo (Nesto hace lo mismo).
            if (envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            // Los envíos de GLS ya nacen con su código de barras (lo calcula Nesto al crearlos); si falta, se calcula igual.
            if (string.IsNullOrWhiteSpace(envio.CodigoBarras))
            {
                string codigo = TramitadorGls.CalcularCodigoBarras(envio, agenciaTransporte?.PrefijoCodigoBarras);
                if (codigo == null)
                {
                    return GrabacionGls.Mal(HttpStatusCode.BadRequest, $"El envío {envio.Numero} no tiene código de barras y la agencia no tiene prefijo para calcularlo.");
                }
                envio.CodigoBarras = codigo;
                envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                envio.FechaModificacion = DateTime.Now;
                await db.SaveChangesAsync();
            }

            // El -33 («ya existe el código de barras») se da por bueno, como en Nesto. Fase 5 (Carlos, 27/10/26): si los datos
            // cambiaron desde que se grabó, se avisa (ver AvisoSiYaEstabaEnGls).
            TramitacionGls tramitacion = await new TramitadorGls(ClienteGls)
                .TramitarAsync(envio, empresa, agenciaTransporte?.Identificador, HoyGls());
            await AuditarGls(envio, tramitacion);

            if (tramitacion.Fallo != null)
            {
                if (FallosAgenciaRemota.NoResponde(tramitacion.Fallo))
                {
                    return new GrabacionGls
                    {
                        Estado = HttpStatusCode.BadGateway,
                        Mensaje = FallosAgenciaRemota.MensajeNoResponde("GLS"),
                        NoResponde = true,
                        Fallo = tramitacion.Fallo
                    };
                }
                return GrabacionGls.Mal(HttpStatusCode.BadGateway, tramitacion.Fallo.Message);
            }

            if (!tramitacion.Resultado.Aceptado)
            {
                return GrabacionGls.Mal(HttpStatusCode.BadGateway, $"GLS no ha aceptado el envío {envio.Numero}: {tramitacion.Resultado.Error}");
            }

            return new GrabacionGls
            {
                Estado = HttpStatusCode.OK,
                Resultado = new TramitarEnvioResultadoDTO
                {
                    Numero = envio.Numero,
                    Albaran = envio.CodigoBarras.Trim(),
                    Bultos = envio.Bultos,
                    Reimpresion = tramitacion.Resultado.YaRegistrado,
                    Expedicion = tramitacion.Resultado.CodigoExpedicion,
                    AvisoGls = tramitacion.Resultado.YaRegistrado ? await AvisoSiYaEstabaEnGls(envio, tramitacion.Peticion) : null
                }
            };
        }

        /// <summary>
        /// NestoAPI#552 (fase 5): la grabación que GLS ya tiene de un envío (el GrabaServicios aceptado guardado en
        /// AgenciasLlamadasWeb), o null si no se encuentra. Sustituible en los tests.
        /// </summary>
        internal Func<EnviosAgencia, Task<XElement>> GrabacionAnteriorGls { get; set; }

        /// <summary>
        /// NestoAPI#552 (fase 5, decisión de Carlos del 27/10/26): GLS ha contestado -33. Se da por bueno, pero si los datos del
        /// envío han cambiado desde que se grabó, devuelve el aviso para que Almacén lo revise con GLS (null si coinciden).
        /// Best-effort: un fallo buscando la grabación no para la tramitación (se avisa de que no se ha podido comprobar).
        /// </summary>
        private async Task<string> AvisoSiYaEstabaEnGls(EnviosAgencia envio, string peticionActual)
        {
            try
            {
                XElement actual = PeticionGls.ServiciosDeLaPeticion(peticionActual);
                XElement grabado = await (GrabacionAnteriorGls ?? CambiosGrabacionGls.DesdeLaBD(db))(envio);
                if (grabado == null || actual == null)
                {
                    return CambiosGrabacionGls.AvisoSinGrabacionAnterior(envio.Pedido);
                }
                return CambiosGrabacionGls.Aviso(envio.Pedido, CambiosGrabacionGls.Detectar(grabado, actual));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[GLS #552] No se ha podido comprobar si el envío {envio.Numero} cambió desde que se grabó en GLS: {ex.Message}", ex));
                return CambiosGrabacionGls.AvisoSinGrabacionAnterior(envio.Pedido);
            }
        }

        // POST: api/EnviosAgencias/TramitarTodos   { "agencia": 1, "envios": [249723, 249724] }  (envios opcional)
        /// <summary>
        /// NestoAPI#552 (fase 4): «Tramitar todos» de GLS al cerrar el día, desde la API (decisión de Carlos del 21/10/26: se sigue
        /// trabajando igual, primero imprimir y tramitar al final). Por cada envío, lo mismo que el botón Tramitar de Nesto:
        /// grabarlo en GLS (GrabaServicios, auditado en AgenciasLlamadasWeb como Nesto) y cerrarlo (ConfirmarTramitacion: estado
        /// tramitado y contabilizar el reembolso). Sin lista, todos los En curso (Estado 0) de la agencia, como la pestaña de Nesto.
        /// <list type="bullet">
        /// <item>Idempotente: un envío ya tramitado se salta («YaTramitado»); uno que GLS ya tenía (-33) se da por bueno y se cierra.</item>
        /// <item>Un error en un envío no para los demás: cada uno lleva su resultado y su motivo.</item>
        /// <item>Si GLS lo graba pero no se puede cerrar, se avisa: al repetir, GLS contesta -33 y se cierra sin duplicarlo.</item>
        /// </list>
        /// <item>Fase 5: con -33, si los datos cambiaron desde la grabación, el envío se cierra igual pero lleva un aviso.</item>
        /// Detrás de Agencias:GlsTramitarPorApi (apagado: 400, como el envío suelto). La agencia 1 y, desde la fase 5, la 5 (GLS de
        /// la empresa espejo, con su cuenta).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/TramitarTodos")]
        [ResponseType(typeof(ResultadoTramitarEnviosDTO))]
        public async Task<IHttpActionResult> TramitarTodos([FromBody] TramitarEnviosDTO peticion)
        {
            int agencia = peticion?.Agencia ?? Constantes.Agencias.AGENCIA_GLS;
            if (!AgenciasGls.Es(agencia))
            {
                return BadRequest($"«Tramitar todos» por la API solo está disponible para GLS (agencias {Constantes.Agencias.AGENCIA_GLS} y {Constantes.Agencias.AGENCIA_GLS_EMPRESA_ESPEJO}); la agencia {agencia} se sigue tramitando desde Nesto.");
            }
            if (!GlsTramitarPorApi())
            {
                return BadRequest($"La agencia {agencia} no tiene gestión remota en el servidor: GLS se sigue tramitando desde Nesto.");
            }

            List<int> numeros = peticion?.Envios?.Where(n => n > 0).Distinct().ToList();
            if (numeros == null || numeros.Count == 0)
            {
                numeros = await db.EnviosAgencias
                    .Where(e => e.Agencia == agencia && e.Estado == Constantes.Agencias.ESTADO_EN_CURSO)
                    .OrderBy(e => e.Numero)
                    .Select(e => e.Numero)
                    .ToListAsync();
            }

            var resultado = new ResultadoTramitarEnviosDTO();
            foreach (int numero in numeros)
            {
                ResultadoTramitarEnvioDTO delEnvio;
                try
                {
                    delEnvio = await TramitarUnoDeGls(numero, agencia);
                }
                catch (Exception ex)
                {
                    // Un fallo inesperado en un envío no para los demás.
                    ElmahHelper.Log(new Exception($"[Tramitar todos GLS #552] Envío {numero}: {ex.Message}", ex));
                    DescartarCambiosPendientes();
                    delEnvio = ResultadoTramitarEnvioDTO.Error(numero, null, ex.Message);
                }
                resultado.Envios.Add(delEnvio);
            }
            return Ok(resultado);
        }

        private async Task<ResultadoTramitarEnvioDTO> TramitarUnoDeGls(int numero, int agencia)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(numero);
            if (envio == null)
            {
                return ResultadoTramitarEnvioDTO.Error(numero, null, $"No existe el envío {numero}.");
            }
            if (envio.Agencia != agencia)
            {
                return ResultadoTramitarEnvioDTO.Error(numero, envio.Pedido, $"El envío {numero} no es de la agencia {agencia} (es de la {envio.Agencia}).");
            }
            // NestoAPI#698: un pedido retenido no se tramita (tampoco en «Tramitar todos»).
            string retenido = await MotivoRetenido(envio.Empresa, envio.Pedido);
            if (retenido != null)
            {
                return ResultadoTramitarEnvioDTO.Error(numero, envio.Pedido, retenido);
            }
            if (envio.Estado >= Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return new ResultadoTramitarEnvioDTO
                {
                    Numero = numero,
                    Pedido = envio.Pedido,
                    Resultado = ResultadoTramitarEnvioDTO.YA_TRAMITADO,
                    Mensaje = $"El envío del pedido {envio.Pedido} ya estaba tramitado."
                };
            }
            if (envio.Estado != Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return ResultadoTramitarEnvioDTO.Error(numero, envio.Pedido,
                    $"El envío del pedido {envio.Pedido} es una etiqueta pendiente: no se tramita hasta que se imprima.");
            }
            // NestoAPI#870: un reenvío cuya caja no ha vuelto se salta (y se dice); los demás siguen.
            ReenvioEsperandoCaja esperando = await EsperandoCajaSeguro(numero);
            if (esperando != null)
            {
                return new ResultadoTramitarEnvioDTO
                {
                    Numero = numero,
                    Pedido = envio.Pedido,
                    Resultado = ResultadoTramitarEnvioDTO.ESPERANDO_CAJA,
                    Mensaje = esperando.Mensaje
                };
            }

            // TODO NestoAPI#552: la confirmación de «envío a la dirección de Nueva Visión» la sigue preguntando Nesto antes de
            // mandar la lista; se moverá aquí en el remate, cuando no quede otro camino.
            GrabacionGls grabacion = await GrabarEnGls(envio);
            if (!grabacion.Exito)
            {
                if (grabacion.NoResponde)
                {
                    ElmahHelper.Log(new Exception($"GLS no responde (Tramitar todos, envío {numero}): {grabacion.Fallo?.Message}", grabacion.Fallo));
                }
                DescartarCambiosPendientes();
                return ResultadoTramitarEnvioDTO.Error(numero, envio.Pedido, grabacion.Mensaje);
            }

            ResultadoTramitacionEnvio cierre;
            try
            {
                ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
                cierre = await servicio.TramitarAsync(numero, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Tramitar todos GLS #552] El envío {numero} está grabado en GLS pero no se ha podido cerrar: {ex.Message}", ex));
                DescartarCambiosPendientes();
                return ResultadoTramitarEnvioDTO.Error(numero, envio.Pedido,
                    $"El envío del pedido {envio.Pedido} está grabado en GLS, pero no se ha podido dar por tramitado: {ex.Message} " +
                    "Vuelva a tramitarlo: GLS ya lo tiene y no se duplica.");
            }

            return new ResultadoTramitarEnvioDTO
            {
                Numero = numero,
                Pedido = envio.Pedido,
                Resultado = ResultadoTramitarEnvioDTO.TRAMITADO,
                Mensaje = cierre?.Mensaje ?? $"Envío del pedido {envio.Pedido} tramitado correctamente.",
                Asiento = cierre?.Asiento ?? 0,
                Expedicion = grabacion.Resultado.Expedicion,
                YaEstabaEnGls = grabacion.Resultado.Reimpresion,
                Aviso = grabacion.Resultado.AvisoGls,
                EnviosIncidentadosAnteriores = cierre?.EnviosIncidentadosAnteriores
                    ?? new List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>()
            };
        }

        /// <summary>
        /// NestoAPI#552 (fase 4): tras un fallo en un envío de «Tramitar todos», se descartan los cambios que hayan quedado sin
        /// guardar en el contexto (una auditoría que no entró, un envío a medias) para que no arrastren al siguiente envío.
        /// </summary>
        private void DescartarCambiosPendientes()
        {
            try
            {
                foreach (DbEntityEntry entrada in db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged && e.State != EntityState.Detached).ToList())
                {
                    if (entrada.State == EntityState.Added)
                    {
                        entrada.State = EntityState.Detached;
                    }
                    else
                    {
                        entrada.Reload();
                    }
                }
            }
            catch (Exception)
            {
                // Best-effort: en los tests el contexto es falso y aquí no hay nada que descartar.
            }
        }

        // GET: api/EnviosAgencias/5/EtiquetaZpl
        /// <summary>
        /// NestoAPI#552 (fase 4): la etiqueta ZPL de un envío de GLS montada en la API (la misma que AgenciaASM.imprimirEtiqueta),
        /// SIN grabarlo en GLS: se sigue imprimiendo primero y tramitando al cerrar. Para que Nesto la mande a su Zebra
        /// (ImpresoraAgenciaGLS) con el interruptor encendido. Base64 en ANSI 1252, como las de CTT. Detrás de
        /// Agencias:GlsTramitarPorApi (apagado: 400). Otras agencias: 400 (las remotas ya la dan al tramitar o reimprimir).
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/EtiquetaZpl")]
        [ResponseType(typeof(EtiquetaEnvioDTO))]
        public async Task<IHttpActionResult> GetEtiquetaZpl(int id, bool yaEstaAqui = false)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            // NestoAPI#870: sin etiqueta para un reenvío cuya caja no ha vuelto.
            if (envio.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
            {
                IHttpActionResult sinCaja = await GuardaCajaReenvio(id, yaEstaAqui);
                if (sinCaja != null)
                {
                    return sinCaja;
                }
            }
            if (!AgenciasGls.Es(envio.Agencia) || !GlsTramitarPorApi())
            {
                return BadRequest($"La etiqueta del envío {id} todavía se imprime desde Nesto (#552).");
            }

            (EtiquetaGlsGenerada etiqueta, IHttpActionResult error) = await GenerarEtiquetaGls(envio);
            if (error != null)
            {
                return error;
            }
            return Ok(new EtiquetaEnvioDTO
            {
                Envio = envio.Numero,
                CodigoBarras = envio.CodigoBarras?.Trim(),
                Bultos = envio.Bultos,
                EtiquetaTipo = "ZPL",
                EtiquetaCodificacion = "base64",
                EtiquetaContenido = EtiquetaGls.EnBase64(etiqueta.Zpl)
            });
        }

        /// <summary>NestoAPI#552 (fase 4): GetTSP de GLS (consulta). En los tests, un fake: nada sale hacia GLS.</summary>
        internal IClienteTspGls ClienteTspGls { get; set; } = new ClienteTspGls();

        /// <summary>NestoAPI#552 (fase 4): la plaza de GLS si el envío no la tiene (null = la de siempre, GetPlazaXCP).</summary>
        internal IPlazaYCodigoBarrasAgencia PlazaGls { get; set; }

        /// <summary>
        /// NestoAPI#552 (fase 4): la etiqueta de GLS con la plaza y el código de barras del envío. Si GLS no responde al pedir el
        /// código de ruta, no hay etiqueta (como en Nesto): 502 AGENCIA_NO_RESPONDE.
        /// </summary>
        private async Task<(EtiquetaGlsGenerada Etiqueta, IHttpActionResult Error)> GenerarEtiquetaGls(EnviosAgencia envio)
        {
            try
            {
                string prefijo = null;
                if (string.IsNullOrWhiteSpace(envio.CodigoBarras))
                {
                    prefijo = (await (CargarDatosGls ?? CargarDatosGlsDeLaBD)(envio)).Agencia?.PrefijoCodigoBarras;
                }
                var generador = new GeneradorEtiquetaGls(ClienteTspGls,
                    PlazaGls ?? new PlazaYCodigoBarrasGls(new ClientePlazaGls()));
                return (await generador.GenerarAsync(envio, prefijo), null);
            }
            catch (AgenciaRemotaException ex)
            {
                return (null, RespuestaAgenciaNoResponde("GLS", ex, envio, "Etiqueta"));
            }
            catch (InvalidOperationException ex)
            {
                return (null, BadRequest(ex.Message));
            }
        }

        /// <summary>
        /// NestoAPI#552 (fase 4): POST {id}/ImprimirEtiqueta con un envío de GLS e interruptor encendido. La etiqueta la monta la
        /// API (sin grabar en GLS) y se imprime en el servidor, en la impresora pedida o en la de etiquetas del usuario. Es lo
        /// que usa el packing de Ariadna (F8 «Etiqueta de agencia», #595 slice 5).
        /// </summary>
        private async Task<IHttpActionResult> ImprimirEtiquetaGls(EnviosAgencia envio, ImprimirEtiquetaEnvioDTO peticion)
        {
            string impresora = peticion?.Impresora?.Trim();
            if (string.IsNullOrEmpty(impresora))
            {
                try
                {
                    impresora = Infraestructure.PreparacionAlmacen.ServicioEtiquetasHueco.ImpresoraDelUsuario(LectorParametros,
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, UsuarioAuditoriaHelper.Resolver(User, null), Infraestructure.Agencias.ImpresorasAgencia.PARAMETRO_IMPRESORA_GLS);
                }
                catch (ArgumentException ex)
                {
                    return BadRequest(ex.Message);
                }
            }

            bool sinCodigo = string.IsNullOrWhiteSpace(envio.CodigoBarras);
            (EtiquetaGlsGenerada etiqueta, IHttpActionResult error) = await GenerarEtiquetaGls(envio);
            if (error != null)
            {
                return error;
            }

            if (sinCodigo || etiqueta.PlazaConsultada)
            {
                // El código de barras (determinista) o la plaza que faltaban se quedan en el envío. Best-effort: la etiqueta
                // sale igual.
                try
                {
                    envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                    envio.FechaModificacion = DateTime.Now;
                    await db.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Etiqueta GLS #552] No se ha podido guardar la plaza o el código de barras del envío {envio.Numero}: {ex.Message}", ex));
                }
            }

            try
            {
                ImpresoraEtiquetas.Imprimir(impresora, etiqueta.Zpl, $"Etiqueta envío {envio.Numero}");
            }
            catch (Infraestructure.PreparacionAlmacen.ImpresionEtiquetasException ex)
            {
                ElmahHelper.Log(ex);
                return Content(HttpStatusCode.BadGateway, ex.Message);
            }

            return Ok(new ImprimirEtiquetaEnvioResultadoDTO
            {
                Envio = envio.Numero,
                CodigoBarras = envio.CodigoBarras?.Trim(),
                Bultos = envio.Bultos,
                Impresora = impresora,
                Reimpresion = false
            });
        }

        private async Task<(Empresa Empresa, AgenciaTransporte Agencia)> CargarDatosGlsDeLaBD(EnviosAgencia envio)
        {
            // Where + ToListAsync (no FirstOrDefaultAsync con predicado): ver el «Limit1» de TramitacionEnviosService.
            string numeroEmpresa = envio.Empresa;
            Empresa empresa = (await db.Empresas.AsNoTracking().Where(e => e.Número == numeroEmpresa).ToListAsync()).FirstOrDefault();
            int numeroAgencia = envio.Agencia;
            AgenciaTransporte agencia = (await db.AgenciasTransportes.AsNoTracking().Where(a => a.Numero == numeroAgencia).ToListAsync()).FirstOrDefault();
            return (empresa, agencia);
        }

        /// <summary>
        /// NestoAPI#552 (fase 2): la llamada a GLS en AgenciasLlamadasWeb con el mismo formato que AgenciaService.GuardarLlamadaAgencia
        /// de Nesto (Agencia «ASM», el SOAP en CuerpoLlamada, «OK» o el error en TextoRespuestaError), para que la sombra y las
        /// consultas de siempre la sigan leyendo. Best-effort: si falla, a ELMAH, y la tramitación sigue.
        /// </summary>
        private async Task AuditarGls(EnviosAgencia envio, TramitacionGls tramitacion)
        {
            bool exito = tramitacion.Resultado?.Exito == true;
            string error = tramitacion.Fallo?.Message ?? tramitacion.Resultado?.Error;
            try
            {
                db.AgenciasLlamadasWeb.Add(new AgenciaLlamadaWeb
                {
                    Agencia = AGENCIA_LLAMADAS_GLS,
                    Fecha = DateTime.Now,
                    Exito = exito,
                    UrlLlamada = Limitar(tramitacion.Url, 255) ?? string.Empty,
                    CuerpoLlamada = tramitacion.Peticion ?? string.Empty,
                    CuerpoRespuesta = tramitacion.Respuesta ?? string.Empty,
                    TextoRespuestaError = Limitar(exito ? "OK" : error, 255) ?? string.Empty,
                    Usuario = Limitar(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), 30)
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                    $"Fallo auditando la tramitación en GLS del envío {envio.Numero}: {DescribirErroresValidacion(ex)}", ex)));
            }
        }

        // POST: api/EnviosAgencias/5/ImprimirEtiqueta   { "impresora": "nombre" } (opcional)
        /// <summary>
        /// NestoAPI#595 (slice 4): imprime EN EL SERVIDOR la etiqueta de un envío ya tramitado (reimpresión = este mismo
        /// endpoint). Pide la ZPL a la agencia (ReimprimirAsync, como la rama idempotente de Tramitar) y la manda a la
        /// impresora indicada o, si no viene, a la de etiquetas del usuario (ImpresoraCodBarras, igual que las etiquetas de
        /// hueco). No tramita: sin código de barras, 409. Agencias sin gestión remota en el servidor (GLS, Correos Express,
        /// Canteras): 400, su etiqueta sigue saliendo de Nesto (#552).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/ImprimirEtiqueta")]
        [ResponseType(typeof(ImprimirEtiquetaEnvioResultadoDTO))]
        public async Task<IHttpActionResult> ImprimirEtiqueta(int id, [FromBody] ImprimirEtiquetaEnvioDTO peticion, bool yaEstaAqui = false)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            // NestoAPI#870: sin etiqueta para un reenvío cuya caja no ha vuelto.
            if (envio.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
            {
                IHttpActionResult sinCaja = await GuardaCajaReenvio(id, yaEstaAqui);
                if (sinCaja != null)
                {
                    return sinCaja;
                }
            }
            // NestoAPI#698: sin etiqueta para un pedido retenido. NestoAPI#831: la del reparto propio de un aplazado, sí.
            string retenido = await MotivoRetenido(envio.Empresa, envio.Pedido, EsEtiquetaRepartoPropio(envio));
            if (retenido != null)
            {
                return Content(HttpStatusCode.Conflict, retenido);
            }

            // NestoAPI#552 (fase 4): con el interruptor encendido, la etiqueta de GLS la monta la API (sin grabar en GLS).
            // Fase 5: también la agencia 5 (GLS de la empresa espejo).
            if (AgenciasGls.Es(envio.Agencia) && GlsTramitarPorApi())
            {
                return await ImprimirEtiquetaGls(envio, peticion);
            }

            IAgenciaRemota agencia = fabricaAgenciasRemotas.Crear(envio.Agencia);
            if (agencia == null)
            {
                string nombre = await NombreAgenciaDe(envio);
                return BadRequest($"La etiqueta de {(string.IsNullOrWhiteSpace(nombre) ? $"la agencia {envio.Agencia}" : nombre)} todavía se imprime desde Nesto (#552).");
            }

            // Incidencia 1689 (envío 252192): con el código de otra agencia, el reparto propio lo registra antes (como Tramitar, con su
            // día de reparto y su cierre) y luego imprime la etiqueta RP como siempre.
            bool avisaRutaAjena = peticion?.AvisaRutaAjena == true;
            bool confirmarRutaAjena = peticion?.ConfirmarRutaAjena == true;
            if (ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(envio))
            {
                IHttpActionResult registro = await TramitarEnvio(id, yaEstaAqui, avisaRutaAjena, confirmarRutaAjena);
                if (!(registro is System.Web.Http.Results.OkNegotiatedContentResult<TramitarEnvioResultadoDTO>))
                {
                    return registro;
                }
                avisaRutaAjena = confirmarRutaAjena = false; // Sugerencia 1773: ya lo ha mirado (y apuntado) Tramitar
            }
            if (string.IsNullOrWhiteSpace(envio.CodigoBarras))
            {
                return Content(HttpStatusCode.Conflict, "Primero hay que tramitar el envío.");
            }
            string sinEtiquetaRp = await MotivoSinEtiquetaRepartoPropio(envio); // NestoAPI#847: recogida o cobro
            if (sinEtiquetaRp != null)
            {
                return Content(HttpStatusCode.Conflict, sinEtiquetaRp);
            }
            // Sugerencia 1773: con su RP pero sin tramitar todavía (el cierre falló), también se pregunta.
            (IHttpActionResult preguntaRuta, string rutaAjenaConfirmada) = await GuardaRutaAjena(envio, avisaRutaAjena, confirmarRutaAjena);
            if (preguntaRuta != null)
            {
                return preguntaRuta;
            }

            string impresora = peticion?.Impresora?.Trim();
            if (string.IsNullOrEmpty(impresora))
            {
                try
                {
                    impresora = Infraestructure.PreparacionAlmacen.ServicioEtiquetasHueco.ImpresoraDelUsuario(LectorParametros,
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, UsuarioAuditoriaHelper.Resolver(User, null), Infraestructure.Agencias.ImpresorasAgencia.Parametro(envio.Agencia));
                }
                catch (ArgumentException ex)
                {
                    return BadRequest(ex.Message);
                }
            }

            string albaran = envio.CodigoBarras.Trim();
            (EtiquetaDataTrans etiqueta, AgenciaRemotaException errorAgencia) = await ReimprimirSeguro(agencia, albaran);
            if (FallosAgenciaRemota.NoResponde(errorAgencia))
            {
                // Sugerencia 507: la agencia no responde; el aviso de Nesto#412 (borrar el código de barras) despistaría.
                await AuditarOperacion(envio, agencia, false, errorAgencia.Message, OPERACION_IMPRIMIR_ETIQUETA);
                return RespuestaAgenciaNoResponde(await NombreAgenciaDe(envio), errorAgencia, envio, OPERACION_IMPRIMIR_ETIQUETA);
            }
            string zpl = etiqueta != null && etiqueta.Exito && etiqueta.EsZpl ? ZplParaImprimir(etiqueta) : null;
            if (zpl == null)
            {
                await AuditarOperacion(envio, agencia, false, "No se pudo reimprimir la etiqueta.", OPERACION_IMPRIMIR_ETIQUETA);
                // Nesto#412: el mismo mensaje que Tramitar cuando el albarán no es de esta agencia.
                return Content(HttpStatusCode.BadGateway,
                    $"No se pudo reimprimir la etiqueta del albarán {albaran}. " +
                    "Si ese código no es un albarán de esta agencia (p. ej. viene de una etiqueta de otra agencia), " +
                    "borra el código de barras del envío para que se registre de nuevo con albarán propio.");
            }

            try
            {
                ImpresoraEtiquetas.Imprimir(impresora, zpl, $"Etiqueta envío {envio.Numero}");
            }
            catch (Infraestructure.PreparacionAlmacen.ImpresionEtiquetasException ex)
            {
                ElmahHelper.Log(ex);
                await AuditarOperacion(envio, agencia, false, ex.Message, OPERACION_IMPRIMIR_ETIQUETA);
                return Content(HttpStatusCode.BadGateway, ex.Message);
            }

            await AuditarOperacion(envio, agencia, true, null, OPERACION_IMPRIMIR_ETIQUETA);
            await DejarRastroRutaAjena(envio, rutaAjenaConfirmada);
            return Ok(new ImprimirEtiquetaEnvioResultadoDTO
            {
                Envio = envio.Numero,
                CodigoBarras = albaran,
                Bultos = envio.Bultos,
                Impresora = impresora,
                Reimpresion = true
            });
        }

        /// <summary>Operación con la que queda en AgenciasLlamadasWeb (reimpresión de la etiqueta en el servidor).</summary>
        internal const string OPERACION_IMPRIMIR_ETIQUETA = "Imprimir etiqueta (reimpresión)";

        /// <summary>
        /// La ZPL que va a la Zebra: la agencia la da en crudo («^XA...») o en base64. Los bytes se pasan a texto en
        /// ANSI 1252, que es como los vuelve a escribir ImpresoraEtiquetasWindows (ida y vuelta sin pérdida).
        /// </summary>
        internal static string ZplParaImprimir(EtiquetaDataTrans etiqueta)
        {
            string contenido = etiqueta?.Contenido?.Trim();
            if (string.IsNullOrEmpty(contenido))
            {
                return null;
            }
            if (contenido.StartsWith("^XA", StringComparison.Ordinal))
            {
                return contenido;
            }
            try
            {
                return Encoding.GetEncoding(1252).GetString(Convert.FromBase64String(contenido));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        // POST: api/EnviosAgencias/5/Anular
        // Anula en la agencia un envío YA registrado (con albarán, Estado En curso) y lo devuelve a
        // etiqueta PENDIENTE en nuestra BD (#316): Estado=-1 y sin albarán. Así el usuario puede
        // corregir la dirección con los flujos de pendientes, re-tramitar o borrarlo con el DELETE
        // normal (que exige Estado < 0). API primero, BD después: si la agencia rechaza (p. ej.
        // ventana de edición del día cerrada), la BD queda intacta y se devuelve SU motivo tal cual.
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Anular")]
        [ResponseType(typeof(EnvioAgenciaDTO))]
        public async Task<IHttpActionResult> AnularEnvio(int id)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            // Carlos 20/11/26: con un bulto en una furgoneta, nada de oficina lo toca.
            IHttpActionResult candadoAnular = await CandadoFurgoneta(envio);
            if (candadoAnular != null)
            {
                return candadoAnular;
            }

            // NestoAPI#552 (fase 3): la anulación, no la gestión remota completa. Innovatrans y CTT, su propia estrategia;
            // GLS, la suya solo con Agencias:GlsAnularPorApi encendido (apagado: null y el 400 de siempre).
            IAnulacionAgenciaRemota agencia = fabricaAgenciasRemotas.CrearAnulacion(envio.Agencia);
            if (agencia == null)
            {
                return BadRequest($"La agencia {envio.Agencia} no tiene gestión remota en el servidor.");
            }

            // Novedades 1162: en el reparto propio también el Tramitado (imprimir la etiqueta ya lo tramita), si no ha empezado a
            // repartirse. 409 con el motivo si no se puede.
            bool repartoPropio = Infraestructure.Agencias.RepartoPropio.AnulacionEnvioRepartoPropio.Aplica(envio);
            if (repartoPropio && envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                string motivo = Infraestructure.Agencias.RepartoPropio.AnulacionEnvioRepartoPropio.Validar(envio, await DatosAnulacionRepartoPropio.Leer(envio));
                if (motivo != null)
                {
                    return Content(HttpStatusCode.Conflict, motivo);
                }
            }
            bool estadoAnulable = envio.Estado == Constantes.Agencias.ESTADO_EN_CURSO
                || (repartoPropio && envio.Estado == Constantes.Agencias.ESTADO_TRAMITADO);
            if (string.IsNullOrWhiteSpace(envio.CodigoBarras) || !estadoAnulable)
            {
                return BadRequest(repartoPropio
                    ? "Solo se puede anular un envío del reparto propio En curso o Tramitado con su etiqueta. " +
                      "Las etiquetas pendientes se borran directamente, sin anular."
                    : "Solo se puede anular un envío En curso ya registrado en la agencia. " +
                      "Las etiquetas pendientes se borran directamente, sin anular.");
            }

            // El reembolso ya cobrado/pagado implica que el envío llegó a destino: anularlo en la
            // agencia dejaría la contabilidad descuadrada. Regla heredada del procedimiento manual.
            if (NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.PagadoPorLaAgencia(envio))
            {
                return BadRequest("El reembolso de este envío ya está pagado: no se puede anular. " +
                    "Cualquier problema se gestiona como incidencia con la agencia.");
            }

            ResultadoOperacionRemota resultado;
            try
            {
                resultado = await agencia.AnularAsync(envio.CodigoBarras.Trim());
            }
            catch (AgenciaRemotaException ex)
            {
                await AuditarOperacion(envio, agencia, false, ex.Message, "Anular");
                if (FallosAgenciaRemota.NoResponde(ex))
                {
                    // Sugerencia 507: el mismo aviso que al tramitar, en vez de «CTT (Anular) respondió HTTP 500: …».
                    return RespuestaAgenciaNoResponde(await NombreAgenciaParaUsuario(envio), ex, envio, "Anular");
                }
                return Content(HttpStatusCode.BadGateway, ex.Message);
            }

            if (!resultado.Exito)
            {
                await AuditarOperacion(envio, agencia, false, resultado.Error, "Anular");
                return Content(HttpStatusCode.BadGateway, resultado.Error);
            }

            // Anulado en la agencia: devolver el envío a etiqueta pendiente en nuestra BD.
            string albaranAnulado = envio.CodigoBarras.Trim();
            short estadoAnterior = envio.Estado;
            envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            if (repartoPropio)
            {
                // Novedades 1162: con su fila en la historia y sin la FechaPagoReembolso de antes (se recalcula al registrarlo).
                _ = db.EnviosHistorias.Add(Infraestructure.Agencias.RepartoPropio.AnulacionEnvioRepartoPropio.Aplicar(envio,
                    UsuarioAuditoriaHelper.ParaAuditoria(envio.Usuario), DateTime.Now));
            }
            else
            {
                envio.CodigoBarras = string.Empty;
                envio.Estado = (short)Constantes.Agencias.ESTADO_PENDIENTE;
            }
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbEntityValidationException ex)
            {
                string detalle = DescribirErroresValidacion(ex);
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                    $"{await NombreAgenciaParaUsuario(envio) ?? "La agencia"} anuló el envío {envio.Numero} (albarán {albaranAnulado}) pero falló al actualizar la BD: {detalle}", ex)));
                return Content(HttpStatusCode.InternalServerError,
                    $"Se anuló en la agencia (albarán {albaranAnulado}) pero no se pudo actualizar nuestra BD: {detalle}");
            }

            await AuditarOperacion(envio, agencia, true, null, "Anular");
            // Novedades 1162: la parada de un tramitado desaparece del reparto; las PDA lo releen.
            if (repartoPropio && estadoAnterior == Constantes.Agencias.ESTADO_TRAMITADO)
            {
                try
                {
                    AvisarRepartoCambiado?.Invoke(envio.Usuario);
                }
                catch (Exception ex)
                {
                    // Ya está anulado: un aviso que no sale no puede tumbar la respuesta (las PDA releen al volver)
                    RegistrarEnElmah?.Invoke(new Exception($"[Reparto propio] Anulado el envío {envio.Numero}, pero no se ha podido avisar a las PDA: {ex.Message}", ex));
                }
            }
            return Ok(new EnvioAgenciaDTO(envio));
        }

        private Infraestructure.Agencias.RepartoPropio.IDatosAnulacionEnvioRepartoPropio datosAnulacionRepartoPropio;
        /// <summary>Novedades 1162: lo que lee Anular de un envío del reparto propio. Sustituible en los tests.</summary>
        internal Infraestructure.Agencias.RepartoPropio.IDatosAnulacionEnvioRepartoPropio DatosAnulacionRepartoPropio
        {
            get => datosAnulacionRepartoPropio ?? (datosAnulacionRepartoPropio = new Infraestructure.Agencias.RepartoPropio.DatosAnulacionEnvioRepartoPropioEF(db));
            set => datosAnulacionRepartoPropio = value;
        }

        /// <summary>
        /// NestoAPI#847: el tipo de nota (Entrega, Recogida, Cobro) del pedido, o null si no es una nota. Sustituible en los tests.
        /// </summary>
        internal Func<int, Task<string>> TipoNotaDelPedido { get; set; }

        /// <summary>
        /// NestoAPI#847 (11/11/26): la parada de una nota de recogida o de cobro no tiene etiqueta RP que reimprimir (se vio un bulto
        /// fantasma en la furgoneta tras reimprimirla). Motivo de usted o null. Si no se puede saber, se deja imprimir (como antes).
        /// </summary>
        private async Task<string> MotivoSinEtiquetaRepartoPropio(EnviosAgencia envio)
        {
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO || !envio.Pedido.HasValue || envio.Pedido.Value <= 0)
            {
                return null;
            }
            try
            {
                Func<int, Task<string>> leer = TipoNotaDelPedido
                    ?? (p => new Infraestructure.Agencias.RepartoPropio.DatosAnulacionEnvioRepartoPropioEF(db).TipoNota(p));
                return Infraestructure.Agencias.RepartoPropio.EtiquetaRepartoPropioDeNota.MotivoSinEtiqueta(envio, await leer(envio.Pedido.Value));
            }
            catch (Exception ex)
            {
                RegistrarEnElmah(new Exception($"[NestoAPI#847] No se ha podido saber si el envío {envio.Numero} es de una nota de recogida: se imprime. {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// Novedades 1162: «repartoCambiado» (Motivo «Parada») a las PDA del reparto. NestoAPI#881: por el punto único agrupado, así que
        /// no se repite con el del guardado. Sustituible en los tests. Nunca lanza.
        /// </summary>
        internal Action<string> AvisarRepartoCambiado { get; set; } = Infraestructure.Agencias.RepartoPropio.AvisoParadasReparto.Avisar;

        // POST: api/EnviosAgencias/5/Modificar
        // Modifica en la agencia un envío YA registrado (con albarán, Estado En curso) con la
        // dirección corregida y devuelve la etiqueta REIMPRESA (#317): la etiqueta lleva CP/población
        // impresos, así que modificar obliga a re-etiquetar. Para etiquetas pendientes (sin albarán)
        // ya existe ActualizarDireccionEtiqueta. API primero, BD después: los datos nuevos solo se
        // persisten si la agencia acepta la modificación.
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Modificar")]
        [ResponseType(typeof(TramitarEnvioResultadoDTO))]
        public async Task<IHttpActionResult> ModificarEnvio(int id, ModificarEnvioAgenciaDTO datos)
        {
            if (datos == null)
            {
                return BadRequest("Faltan los datos a modificar.");
            }

            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            IAgenciaRemota agencia = fabricaAgenciasRemotas.Crear(envio.Agencia);
            if (agencia == null)
            {
                return BadRequest($"La agencia {envio.Agencia} no tiene gestión remota en el servidor.");
            }

            if (string.IsNullOrWhiteSpace(envio.CodigoBarras) || envio.Estado != Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return BadRequest("Solo se puede modificar en la agencia un envío En curso ya registrado. " +
                    "Las etiquetas pendientes se corrigen con ActualizarDireccionEtiqueta.");
            }

            DatosEnvioRemoto datosRemotos = MapearEnvioRemoto(envio);
            AplicarCorrecciones(datosRemotos, datos);

            ResultadoTramitacionRemota resultado;
            try
            {
                resultado = await agencia.ModificarYEtiquetarAsync(datosRemotos, envio.CodigoBarras.Trim());
            }
            catch (AgenciaRemotaException ex)
            {
                await AuditarOperacion(envio, agencia, false, ex.Message, "Modificar");
                if (FallosAgenciaRemota.NoResponde(ex))
                {
                    // Sugerencia 507: el mismo aviso que al tramitar. CTT modifica anulando y registrando un albarán
                    // nuevo: con un timeout pudo crearlo sin que llegara la respuesta, como en el alta.
                    return RespuestaAgenciaNoResponde(await NombreAgenciaDe(envio), ex, envio, "Modificar",
                        puedeHaberseCreado: agencia.ModificarCreaEnvioNuevo && FallosAgenciaRemota.EsTimeout(ex));
                }
                return Content(HttpStatusCode.BadGateway, ex.Message);
            }

            // Si hay albarán en el resultado, la agencia SÍ aplicó la modificación (aunque la etiqueta
            // fallara): hay que persistir los datos nuevos SIEMPRE, para que la BD no se quede con la
            // dirección vieja de un envío que ya viaja con la corregida.
            if (!string.IsNullOrWhiteSpace(resultado.Albaran))
            {
                envio.Nombre = datosRemotos.Nombre;
                envio.Direccion = datosRemotos.Direccion;
                envio.CodPostal = datosRemotos.CodigoPostal;
                envio.Poblacion = datosRemotos.Poblacion;
                envio.Telefono = datosRemotos.Telefono;
                envio.Movil = datosRemotos.Movil;
                envio.Observaciones = datosRemotos.Observaciones;
                if (!string.IsNullOrWhiteSpace(datos.Provincia))
                {
                    envio.Provincia = datos.Provincia.Trim();
                }
                // NestoAPI#597: CTT no modifica, anula y registra un albarán NUEVO; sin esto la BD se
                // quedaba con el anulado (en Innovatrans es el mismo y no cambia nada).
                envio.CodigoBarras = resultado.Albaran;
                envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbEntityValidationException ex)
                {
                    string detalle = DescribirErroresValidacion(ex);
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"Innovatrans modificó el envío {envio.Numero} (albarán {resultado.Albaran}) pero falló al guardar en BD: {detalle}", ex)));
                    return Content(HttpStatusCode.InternalServerError,
                        $"Se modificó en la agencia (albarán {resultado.Albaran}) pero no se pudo guardar en nuestra BD: {detalle}");
                }
            }

            if (!resultado.Exito)
            {
                // Dos casos: (a) modificación rechazada (sin albarán, BD intacta) o (b) modificada
                // pero sin etiqueta ZPL (los datos ya quedaron guardados arriba; el usuario puede
                // reimprimir con Tramitar, que es idempotente). En ambos: BadGateway con el motivo.
                await AuditarOperacion(envio, agencia, false, resultado.Error, "Modificar");
                return Content(HttpStatusCode.BadGateway, resultado.Error);
            }

            await AuditarOperacion(envio, agencia, true, null, "Modificar");
            return Ok(AResultado(envio, resultado.Albaran, (short)resultado.Bultos, resultado.Etiqueta, reimpresion: false));
        }

        // Pisa en los datos remotos SOLO los campos informados del DTO (null/vacío = conservar).
        private static void AplicarCorrecciones(DatosEnvioRemoto datosRemotos, ModificarEnvioAgenciaDTO datos)
        {
            if (!string.IsNullOrWhiteSpace(datos.Nombre)) datosRemotos.Nombre = datos.Nombre.Trim();
            if (!string.IsNullOrWhiteSpace(datos.Direccion)) datosRemotos.Direccion = datos.Direccion.Trim();
            // NestoAPI#596: canónico, tanto para la agencia como para lo que se graba después.
            if (!string.IsNullOrWhiteSpace(datos.CodigoPostal)) datosRemotos.CodigoPostal = CodigoPostalEnvio(datos.CodigoPostal, Infraestructure.Direcciones.CodigoPostal.PaisIso(datosRemotos.Pais));
            if (!string.IsNullOrWhiteSpace(datos.Poblacion)) datosRemotos.Poblacion = datos.Poblacion.Trim();
            if (!string.IsNullOrWhiteSpace(datos.Telefono)) datosRemotos.Telefono = datos.Telefono.Trim();
            if (!string.IsNullOrWhiteSpace(datos.Movil)) datosRemotos.Movil = datos.Movil.Trim();
            if (!string.IsNullOrWhiteSpace(datos.Observaciones)) datosRemotos.Observaciones = datos.Observaciones.Trim();
        }

        // POST: api/EnviosAgencias/5/RestarReembolso
        // NestoAPI#335 / Nesto#420: al quitar la comisión contra reembolso de un pedido, el
        // importe del envío queda desfasado. La regla acordada es RESTAR el importe indicado
        // (nunca recalcular, para respetar reembolsos fijados a mano) y siempre por acción
        // explícita del usuario: el servidor nunca lo hace solo. Solo envíos PENDIENTES o EN
        // CURSO: un envío ya TRAMITADO no se toca — la agencia ya tiene el importe y es lo que
        // va a cobrar; en ese caso lo que procede es abonar la comisión después (Carlos 21/07/26).
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/RestarReembolso")]
        [ResponseType(typeof(RestarReembolsoResponseDTO))]
        public async Task<IHttpActionResult> RestarReembolso(int id, RestarReembolsoDTO datos)
        {
            if (datos == null || datos.Importe <= 0)
            {
                return BadRequest("El importe a restar debe ser mayor que cero.");
            }

            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            if (envio.Estado >= Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return BadRequest($"El envío {id} ya está tramitado con la agencia: el reembolso no se puede " +
                    "ajustar porque la agencia ya tiene el importe y es lo que va a cobrar. " +
                    "En todo caso, abone la comisión posteriormente.");
            }

            if (envio.Reembolso <= 0)
            {
                return BadRequest($"El envío {id} no tiene reembolso que ajustar.");
            }

            if (datos.Importe > envio.Reembolso)
            {
                return BadRequest($"No se puede restar {datos.Importe:N2} € de un reembolso de {envio.Reembolso:N2} €.");
            }

            envio.Reembolso -= datos.Importe;
            envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            _ = await db.SaveChangesAsync();

            return Ok(new RestarReembolsoResponseDTO { Numero = envio.Numero, Reembolso = envio.Reembolso });
        }

        // PUT: api/EnviosAgencias/5/Reembolso
        /// <summary>
        /// NestoAPI#810 (pedido 928723, envío 250518): cambia el reembolso de un envío del REPARTO PROPIO aún sin entregar, por
        /// ejemplo a lo facturado tras una ampliación (FacturarPedido lo devuelve en ReembolsosDesfasados y Nesto pregunta). Solo el
        /// campo y su fila en EnviosHistoria: NO contabiliza (el reparto propio cobra al entregar contra la caja del repartidor).
        /// 400 si el envío no es del reparto propio (las demás van por ModificarDatos) o el importe es negativo; 409 si ya está
        /// entregado (o devuelto, cerrado…).
        /// </summary>
        [HttpPut]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Reembolso")]
        [ResponseType(typeof(ReembolsoEnvioCambiadoDTO))]
        public async Task<IHttpActionResult> CambiarReembolsoRepartoPropio(int id, CambiarReembolsoEnvioDTO datos)
        {
            if (datos == null)
            {
                return BadRequest("Falta el reembolso.");
            }
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            Infraestructure.Agencias.RepartoPropio.RechazoCambioReembolso rechazo =
                Infraestructure.Agencias.RepartoPropio.CambioReembolsoRepartoPropio.Validar(envio, datos.Reembolso);
            if (rechazo != null)
            {
                return rechazo.Estado == HttpStatusCode.BadRequest
                    ? BadRequest(rechazo.Motivo)
                    : (IHttpActionResult)Content(rechazo.Estado, rechazo.Motivo);
            }

            decimal anterior = envio.Reembolso;
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            EnvioHistoria fila = Infraestructure.Agencias.RepartoPropio.CambioReembolsoRepartoPropio.Aplicar(
                envio, datos.Reembolso, datos.Observaciones, usuario, DateTime.Now);
            if (fila != null)
            {
                _ = db.EnviosHistorias.Add(fila);
                _ = await db.SaveChangesAsync();
            }

            return Ok(new ReembolsoEnvioCambiadoDTO
            {
                Numero = envio.Numero,
                Pedido = envio.Pedido,
                ReembolsoAnterior = anterior,
                Reembolso = envio.Reembolso,
                Cambiado = fila != null
            });
        }

        // POST: api/EnviosAgencias/5/ConfirmarTramitacion
        /// <summary>
        /// Nesto#340 (Agencias, slice A4.1) / Nesto#415: SEGUNDO paso de tramitar un envío, el que
        /// cierra en NUESTRA base de datos — no confundir con <see cref="TramitarEnvio"/>, que es el
        /// primero y habla con la agencia (registra el envío y trae la etiqueta ZPL). Aquí el envío
        /// pasa a Tramitado con sus fechas y, si lleva reembolso, se contabiliza el cobro.
        ///
        /// Sustituye a <c>AgenciaService.TramitarEnvio</c> del cliente, que escribía por Entity
        /// Framework y llamaba a <c>prdContabilizar</c> por su cuenta. El usuario del asiento sale
        /// del JWT, no del cliente (ver reference_prdcontabilizar_usuario_api).
        /// Sugerencia 1773: ?avisaRutaAjena=true y ?confirmarRutaAjena=true, como en Tramitar (<see cref="GuardaRutaAjena"/>).
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/ConfirmarTramitacion")]
        [ResponseType(typeof(ResultadoTramitacionEnvio))]
        public async Task<IHttpActionResult> ConfirmarTramitacion(int id, bool yaEstaAqui = false, bool avisaRutaAjena = false, bool confirmarRutaAjena = false)
        {
            // NestoAPI#870: un reenvío no se da por tramitado hasta que la caja del original ha vuelto (o «Ya está aquí»). La guarda
            // solo actúa con el reenvío por debajo de tramitado.
            IHttpActionResult sinCaja = await GuardaCajaReenvio(id, yaEstaAqui);
            if (sinCaja != null)
            {
                return sinCaja;
            }
            // Sugerencia 1773: el botón «Tramitar» de un envío del reparto propio de un pedido de otra ruta también pregunta. El envío solo
            // se lee si el cliente manda alguno de los dos avisos.
            EnviosAgencia envio = avisaRutaAjena || confirmarRutaAjena ? await LeerEnvioParaCandado(id) : null;
            string rutaAjenaConfirmada = null;
            if (envio != null)
            {
                IHttpActionResult preguntaRuta;
                (preguntaRuta, rutaAjenaConfirmada) = await GuardaRutaAjena(envio, avisaRutaAjena, confirmarRutaAjena);
                if (preguntaRuta != null)
                {
                    return preguntaRuta;
                }
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
            ResultadoTramitacionEnvio resultado = await servicio.TramitarAsync(id, usuario);
            await DejarRastroRutaAjena(envio, rutaAjenaConfirmada);
            return Ok(resultado);
        }

        // POST: api/EnviosAgencias/PagarReembolsos
        /// <summary>
        /// Nesto#415 / Nesto#340 (Agencias, slice A4.3): la agencia paga los reembolsos que cobró.
        /// Apuntes en _PagoReemb + prdContabilizar + FechaPagoReembolso en los envíos, todo en una
        /// transacción del servidor. Sustituye a <c>AgenciasViewModel.OnContabilizarReembolso</c>,
        /// que era el último sitio de Nesto que llamaba a prdContabilizar por Entity Framework.
        /// El usuario del asiento sale del JWT.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/PagarReembolsos")]
        [ResponseType(typeof(ResultadoPagoReembolsos))]
        public async Task<IHttpActionResult> PagarReembolsos(PagoReembolsosDTO datos)
        {
            if (datos == null)
            {
                return BadRequest("Faltan los datos del pago.");
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
            try
            {
                return Ok(await servicio.PagarReembolsosAsync(datos, usuario));
            }
            catch (NestoBusinessException ex)
            {
                // Motivo de negocio (envío ya pagado, cliente inexistente...): 400 con el texto tal
                // cual, que es lo que Nesto enseña al usuario.
                return BadRequest(ex.Message);
            }
        }

        // POST: api/EnviosAgencias/5/ModificarDatos
        /// <summary>
        /// Nesto#340 (Agencias, slice A4.4): reembolso, retorno, estado y fecha de entrega de un envío
        /// ya tramitado (pestaña Tramitados y «Rehusar»), con historia, contabilización del cambio de
        /// reembolso y marcado RHS del efecto, en una transacción del servidor. No confundir con
        /// <see cref="ModificarEnvio"/>, que corrige la DIRECCIÓN en la agencia (#317).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/ModificarDatos")]
        [ResponseType(typeof(ResultadoModificacionEnvio))]
        public async Task<IHttpActionResult> ModificarDatosEnvio(int id, ModificarDatosEnvioDTO datos)
        {
            if (datos == null)
            {
                return BadRequest("Faltan los datos a modificar.");
            }
            // Carlos 20/11/26: pasar a un estado terminal un envío del reparto propio con bultos en una furgoneta, no.
            EnviosAgencia antesDeModificar = await LeerEnvioParaCandado(id);
            if (antesDeModificar != null && Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.CambioQueFrena(antesDeModificar, antesDeModificar.Agencia, datos.Estado))
            {
                IHttpActionResult candadoModificar = await CandadoFurgoneta(antesDeModificar);
                if (candadoModificar != null)
                {
                    return candadoModificar;
                }
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            // NestoAPI#597: con la fábrica de agencias remotas, para reenviar a Innovatrans/CTT los cambios
            // de retorno, reembolso o servicio de una etiqueta viva; auditado como /Modificar.
            ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db, fabricaAgenciasRemotas,
                (envio, agencia, exito, error) => AuditarOperacion(envio, agencia, exito, error, "ModificarDatos"));
            try
            {
                return Ok(await servicio.ModificarDatosAsync(id, datos, usuario));
            }
            catch (NestoBusinessException ex) when (ex.GetErrorCode() == CODIGO_AGENCIA_NO_RESPONDE)
            {
                // Sugerencia 507: la agencia no responde al reenviarle el cambio; mismo 502 que al tramitar.
                return Respuesta502AgenciaNoResponde(ex.Message, ex.InnerException?.Message, ex);
            }
            catch (NestoBusinessException ex)
            {
                // 409: entregado/recogido; 502: la agencia lo rechaza; 500: la agencia lo aceptó y la BD no.
                return ex.StatusCode == HttpStatusCode.BadRequest
                    ? BadRequest(ex.Message)
                    : (IHttpActionResult)Content(ex.StatusCode, ex.Message);
            }
        }

        // POST: api/EnviosAgencias/5/RecibirRetorno
        /// <summary>
        /// Nesto#340 (Agencias, slice A4.2): el almacén confirma que ha recibido el retorno del envío
        /// (la mercancía que la agencia trae de vuelta) y se estampa la fecha de recepción. Sustituye
        /// al UPDATE por Entity Framework de <c>AgenciasViewModel.OnRecibirRetorno</c>. Un retorno ya
        /// recibido no se vuelve a estampar: la lista de retornos solo enseña los que no tienen fecha,
        /// así que un segundo intento es otra sesión pisando la misma fila.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/RecibirRetorno")]
        [ResponseType(typeof(RetornoRecibidoDTO))]
        public async Task<IHttpActionResult> RecibirRetorno(int id)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            if (envio.FechaRetornoRecibido.HasValue)
            {
                return BadRequest($"El retorno del envío {id} (pedido {envio.Pedido}) ya se recibió el " +
                    $"{envio.FechaRetornoRecibido.Value:dd/MM/yyyy}.");
            }

            envio.FechaRetornoRecibido = DateTime.Today;
            envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            _ = await db.SaveChangesAsync();

            return Ok(new RetornoRecibidoDTO
            {
                Numero = envio.Numero,
                Pedido = envio.Pedido,
                FechaRetornoRecibido = envio.FechaRetornoRecibido.Value
            });
        }

        /// <summary>
        /// NestoAPI#676 (Sugerencia 673): da por cerrado un envío INCIDENTADO que la agencia nunca cerró. Pasa a
        /// «Cerrado a mano» (Estado 5, ver <see cref="CierreManualEnvio"/> cómo se comporta) y
        /// deja en EnviosHistoria el estado y la incidencia anteriores con el usuario del token, la fecha y el motivo.
        /// Sale de Incidentados y el seguimiento automático ya no lo vuelve a consultar ni a avisar. Sugerencia 1701: en el reparto propio,
        /// solo con TODOS sus bultos de vuelta en el almacén (<see cref="Infraestructure.Agencias.RepartoPropio.ReglaCierreAManoRepartoPropio"/>;
        /// 409 EN_FURGONETA, BULTOS_SIN_LOCALIZAR, BULTOS_SIN_COMPROBAR, DECISION_PENDIENTE o CIERRE_NO_PERMITIDO en notas de recogida y cobro).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/DarPorCerrado")]
        [ResponseType(typeof(EnvioCerradoDTO))]
        public async Task<IHttpActionResult> DarPorCerrado(int id, DarPorCerradoEnvioDTO datos)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            string error = CierreManualEnvio.Validar(envio, datos?.Motivo);
            if (error != null)
            {
                return BadRequest(error);
            }

            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));

            // Sugerencia 1701 (Carlos 16/12/26): un envío del reparto propio solo se da por cerrado con TODOS sus bultos de vuelta en el
            // almacén, comprobado bajo el bloqueo del envío (el mismo que Cargar) y en la misma transacción que el cierre. Si no se puede
            // comprobar, no se cierra. Las notas de recogida y de cobro siguen sus caminos (CIERRE_NO_PERMITIDO).
            if (Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.Aplica(envio))
            {
                Infraestructure.Agencias.RepartoPropio.ResultadoCierreAManoReparto cierre =
                    await CierreRepartoPropio.Cerrar(envio, datos.Motivo, usuario, DateTime.Now);
                if (cierre.MensajeInvalido != null)
                {
                    return BadRequest(cierre.MensajeInvalido);
                }
                if (!cierre.Cerrado)
                {
                    return Content(HttpStatusCode.Conflict, cierre.Cuerpo409);
                }
                // Sin anular el reenvío «sobrante»: aquí los bultos han VUELTO al almacén (no es una entrega), así que el reenvío hace falta.
                return Ok(new EnvioCerradoDTO
                {
                    Numero = envio.Numero,
                    Pedido = envio.Pedido,
                    Estado = envio.Estado,
                    DetalleEstado = envio.DetalleEstado
                });
            }

            short estadoAntesDeCerrar = envio.Estado;
            List<EnvioHistoria> historia = CierreManualEnvio.Aplicar(envio, datos.Motivo, usuario, DateTime.Now);
            foreach (EnvioHistoria fila in historia)
            {
                _ = db.EnviosHistorias.Add(fila);
            }
            _ = await db.SaveChangesAsync();
            // Novedad 1366: cerrado a mano = entregado: su reenvío sin tramitar ya no hace falta
            if (ReenvioEntregadoPorLaAgencia.PasaATerminado(estadoAntesDeCerrar, envio.Estado))
            {
                _ = await AnularReenvioSobrante(envio, usuario);
            }

            return Ok(new EnvioCerradoDTO
            {
                Numero = envio.Numero,
                Pedido = envio.Pedido,
                Estado = envio.Estado,
                DetalleEstado = envio.DetalleEstado
            });
        }

        // ========== NestoAPI#699 (corte 2): «Volver a enviar» un envío devuelto o incidentado ==========

        private IServicioReenviosEnvio servicioReenvios;

        /// <summary>NestoAPI#699: el servicio de reenvíos (perezoso e inyectable para los tests).</summary>
        internal IServicioReenviosEnvio ServicioReenvios
        {
            get => servicioReenvios ?? (servicioReenvios = new ServicioReenviosEnvio(new DatosReenviosEnvioEF(db), PlazasAgencias,
                haVuelto: new RepositorioEnviosHaVuelto(db), vuelven: new RepositorioEnviosVuelven(db), abonos: new RepositorioAbonosEnvio(db))
            {
                // Incidencia 1328: el reenvío lleva lo mismo que el original
                CopiarPickings = (origen, nuevo, usuario) => PickingsEnvio.CopiarAsync(origen, nuevo, usuario)
            });
            set => servicioReenvios = value;
        }

        /// <summary>
        /// NestoAPI#699: los envíos DEVUELTOS (4) e INCIDENTADOS (3) de los últimos 60 días con la decisión de cada uno:
        /// SinDecidir (primero), Reenviar (con el envío nuevo y si ya tiene etiqueta) o Abonar. Pestaña Devueltos de Agencias.
        /// 400 si falta el script de la tabla. Sugerencia 1356 (19/11/26): con <paramref name="pedido"/>, solo los de ese pedido (la
        /// pestaña Entrega del pedido en Nesto); sin él, como siempre. Sugerencia 1552 (02/12/26): con <paramref name="soloVuelven"/>,
        /// solo los devueltos y los incidentados marcados «vuelve» (o cuya caja ya ha vuelto) (<see cref="ReglasVuelve.SaleEnDevueltos(EnvioDevueltoDTO)"/>);
        /// sin el script Issue1552 se ignora. Desde el 03/12/26 (NestoApp 2.30.0) ese filtro se aplica SIEMPRE: el parámetro ya no cambia nada.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Devueltos")]
        [ResponseType(typeof(List<EnvioDevueltoDTO>))]
        public async Task<IHttpActionResult> GetEnviosDevueltos(string empresa, int? pedido = null, bool soloVuelven = false, bool incluirPerdidos = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("Indique la empresa.");
            }
            // Carlos 03/12/26: SIEMPRE solo lo que vuelve (ReglasVuelve.SaleEnDevueltos), venga o no «soloVuelven». NestoApp 2.30.0 y la
            // pestaña Entrega del pedido en Nesto lo pedían sin él y ofrecían al vendedor incidentados que nadie había pedido devolver;
            // los incidentados sin marcar tienen su propia lista (Incidentados/Decisiones). El parámetro se acepta por compatibilidad.
            List<EnvioDevueltoDTO> envios = await ServicioReenvios.LeerDevueltosAsync(empresa.Trim(), pedido, soloVuelven: true);
            if (envios == null)
            {
                return BadRequest(ServicioReenviosEnvio.MENSAJE_SIN_TABLA);
            }
            // Envíos perdidos (17/12/26): no se pide decisión al vendedor de lo que se ha dado por perdido
            envios = await FiltrarPerdidos(envios, e => e.Numero, e => e.Perdido = true, incluirPerdidos);
            return Ok(envios);
        }

        /// <summary>
        /// Sugerencia 1552 (02/12/26): para la pestaña Incidentados de Agencias: cada incidentado (estado 3, sin filtro de fecha, como
        /// GET api/EnviosAgencias/Incidentados) con su marca «vuelve» y lo apuntado para cuando llegue (Decision, EnvioNuevo,
        /// UsuarioDecision, FechaDecision…), con la misma forma que una fila de Devueltos. 400 si falta el script de #699.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Incidentados/Decisiones")]
        [ResponseType(typeof(List<EnvioDevueltoDTO>))]
        public async Task<IHttpActionResult> GetIncidentadosConDecision(string empresa, bool incluirPerdidos = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("Indique la empresa.");
            }
            List<EnvioDevueltoDTO> envios = await ServicioReenvios.LeerIncidentadosConDecisionAsync(empresa.Trim());
            if (envios == null)
            {
                return BadRequest(ServicioReenviosEnvio.MENSAJE_SIN_TABLA);
            }
            // Envíos perdidos (17/12/26): fuera (o marcados con incluirPerdidos)
            envios = await FiltrarPerdidos(envios, e => e.Numero, e => e.Perdido = true, incluirPerdidos);
            return Ok(envios);
        }

        private IServicioEnviosVuelven servicioVuelven;

        /// <summary>Sugerencia 1552: la marca «vuelve» (perezoso e inyectable para los tests).</summary>
        internal IServicioEnviosVuelven ServicioVuelven
        {
            get => servicioVuelven ?? (servicioVuelven = new ServicioEnviosVuelven(new DatosEnviosVuelvenEF(db)));
            set => servicioVuelven = value;
        }

        /// <summary>
        /// Sugerencia 1552 (Aida, Carlos 02/12/26): Logística sabe que un envío INCIDENTADO vuelve (la agencia lo trae): lo marca y
        /// sale en Agencias › Devueltos (con soloVuelven) sin esperar a que la agencia lo ponga en devuelto. Idempotente (repetir
        /// devuelve la marca original con SinCambios). Lo que se haga al llegar se apunta con Reenviar o Abonar. 403 si no puede
        /// decidir sobre el envío, 404 si no existe, 409 NO_INCIDENTADO / YA_DEVUELTO, 503 sin el script.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Vuelve")]
        [ResponseType(typeof(EnvioVuelveDTO))]
        public async Task<IHttpActionResult> MarcarVuelve(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (await SinPermisoParaDecidirDevuelto(id, PermisosDevueltos.MENSAJE_VUELVE) is IHttpActionResult prohibido)
            {
                return prohibido;
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            return RespuestaVuelve(await ServicioVuelven.MarcarAsync(id, usuario));
        }

        /// <summary>
        /// Sugerencia 1552: quita la marca «vuelve» (se marcó por error o la agencia lo vuelve a intentar). Deja rastro en la historia
        /// del envío; lo apuntado para cuando llegue no se toca. Idempotente (SinCambios si no estaba marcado). 403, 404 y 503 como al marcar.
        /// </summary>
        [HttpDelete]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Vuelve")]
        [ResponseType(typeof(EnvioVuelveDTO))]
        public async Task<IHttpActionResult> DesmarcarVuelve(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (await SinPermisoParaDecidirDevuelto(id, PermisosDevueltos.MENSAJE_VUELVE) is IHttpActionResult prohibido)
            {
                return prohibido;
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            return RespuestaVuelve(await ServicioVuelven.DesmarcarAsync(id, usuario));
        }

        private IHttpActionResult RespuestaVuelve(ResultadoVuelve resultado)
        {
            switch (resultado.Tipo)
            {
                case TipoResultadoVuelve.Correcto:
                    return Ok(resultado.Envio);
                case TipoResultadoVuelve.NoEncontrado:
                    return Content(HttpStatusCode.NotFound, new { Message = resultado.Mensaje });
                case TipoResultadoVuelve.Conflicto:
                    return Content(HttpStatusCode.Conflict, new { Message = resultado.Mensaje, Codigo = resultado.Codigo });
                default:
                    return Content(HttpStatusCode.ServiceUnavailable, new { Message = resultado.Mensaje });
            }
        }

        /// <summary>
        /// NestoAPI#699: el cliente sigue queriendo el pedido de un envío devuelto o incidentado. Crea un envío NUEVO del mismo
        /// pedido (clon del devuelto, con la dirección y los teléfonos corregidos si vienen), en curso y sin etiqueta: se tramita
        /// e imprime como cualquier otro. Sin abono, sin stock, sin picking y sin factura. <c>IncluirPortes</c> añade al pedido una
        /// línea de portes (por defecto no: «nos los comemos»). 409 si ya tiene decisión, si está entregado o si no está devuelto
        /// ni incidentado; 400 sin el script.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Reenviar")]
        [ResponseType(typeof(DecisionReenvioDTO))]
        public async Task<IHttpActionResult> Reenviar(int id, ReenviarEnvioDTO datos)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (await SinPermisoParaDecidirDevuelto(id) is IHttpActionResult prohibido)
            {
                return prohibido;
            }
            if (await DevolucionSinSolicitar(id) is IHttpActionResult sinSolicitar)
            {
                return sinSolicitar;
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            return RespuestaReenvio(await ServicioReenvios.ReenviarAsync(id, datos, usuario));
        }

        /// <summary>
        /// NestoAPI#699: el cliente NO quiere el pedido de un envío devuelto o incidentado. Solo deja la decisión: el abono lo hace
        /// el almacén con Copiar factura, como siempre. Mismos 409 y 400 que Reenviar.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Abonar")]
        [ResponseType(typeof(DecisionReenvioDTO))]
        public async Task<IHttpActionResult> Abonar(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (await SinPermisoParaDecidirDevuelto(id) is IHttpActionResult prohibido)
            {
                return prohibido;
            }
            if (await DevolucionSinSolicitar(id) is IHttpActionResult sinSolicitar)
            {
                return sinSolicitar;
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            return RespuestaReenvio(await ServicioReenvios.AbonarAsync(id, usuario));
        }

        // ========== Circuito de devoluciones (Carlos 02/12/26), punto 1: el abono consta ==========

        private IServicioAbonosEnvio servicioAbonos;

        /// <summary>Circuito de devoluciones: el abono apuntado a mano (perezoso e inyectable para los tests).</summary>
        internal IServicioAbonosEnvio ServicioAbonos
        {
            get => servicioAbonos ?? (servicioAbonos = new ServicioAbonosEnvio(new DatosAbonosEnvioEF(db),
                (envio, usuario) => ServicioReenvios.AbonarAsync(envio, usuario)));
            set => servicioAbonos = value;
        }

        /// <summary>
        /// Circuito de devoluciones (02/12/26): el envío se abonó POR FUERA del circuito (Copiar factura de siempre…): se apunta con su
        /// rectificativa (tiene que existir) y deja de estar pendiente en Devueltos. Sin decidir: se apunta «Abonar» en el mismo paso.
        /// Almacén, Dirección, Informática y Administración (403). 400 sin factura o si no existe (FACTURA_NO_EXISTE); 404; 409
        /// DECISION_REENVIAR / DECISION_FINAL / ABONO_HECHO («no procede» ya apuntado); 503 SIN_SCRIPT.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/AbonoHecho")]
        [ResponseType(typeof(EstadoAbonoEnvioDTO))]
        public async Task<IHttpActionResult> AbonoHecho(int id, AbonoHechoEnvioDTO peticion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PermisosDevueltos.PuedeAbonarEnvio(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosDevueltos.MENSAJE_ABONAR, Codigo = (string)null });
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoCircuito<EstadoAbonoEnvioDTO> resultado = await ServicioAbonos.AbonoHechoAsync(id, peticion, usuario);
            _ = await CerrarTrasAbono(id, usuario, resultado.Tipo == TipoResultadoCircuito.Correcto ? resultado.Contenido : null);
            return RespuestaCircuito(resultado);
        }

        /// <summary>
        /// Circuito de devoluciones (02/12/26): no procede abonar un envío marcado para abonar (con su motivo, obligatorio): deja de estar
        /// pendiente en Devueltos sin rectificativa. Mismos permisos que <see cref="AbonoHecho"/>. 400 sin motivo; 404; 409 NO_ES_ABONAR /
        /// ABONO_HECHO; 503 SIN_SCRIPT.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/NoProcedeAbonar")]
        [ResponseType(typeof(EstadoAbonoEnvioDTO))]
        public async Task<IHttpActionResult> NoProcedeAbonar(int id, NoProcedeAbonarEnvioDTO peticion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PermisosDevueltos.PuedeAbonarEnvio(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosDevueltos.MENSAJE_ABONAR, Codigo = (string)null });
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoCircuito<EstadoAbonoEnvioDTO> resultado = await ServicioAbonos.NoProcedeAbonarAsync(id, peticion, usuario);
            _ = await CerrarTrasAbono(id, usuario, resultado.Tipo == TipoResultadoCircuito.Correcto ? resultado.Contenido : null);
            return RespuestaCircuito(resultado);
        }

        // ========== Circuito de devoluciones, punto 2: abonar escaneando lo que ha vuelto ==========

        private IServicioAbonoEnvioDevuelto servicioAbonoEnvio;

        /// <summary>Circuito de devoluciones: las líneas del envío y su abono (perezoso e inyectable para los tests).</summary>
        internal IServicioAbonoEnvioDevuelto ServicioAbonoEnvio
        {
            get => servicioAbonoEnvio ?? (servicioAbonoEnvio = new ServicioAbonoEnvioDevuelto(new DatosAbonoEnvioDevueltoEF(db),
                // El MISMO gestor que POST api/PedidosVenta/CopiarFactura y GET …/CopiarFactura/Lineas
                () => new Infraestructure.Rectificativas.GestorCopiaPedidos(db, new ServicioPedidosVenta(),
                    new Infraestructure.AlbaranesVenta.ServicioAlbaranesVenta(db), new Infraestructure.Facturas.ServicioFacturas(db)),
                (envio, usuario) => ServicioReenvios.AbonarAsync(envio, usuario),
                (empresa, lineas) => Infraestructure.Productos.CompletadorCodigosBarras.Completar(
                    new Infraestructure.Productos.RepositorioCodigosBarras(db), empresa, lineas)));
            set => servicioAbonoEnvio = value;
        }

        /// <summary>
        /// Circuito de devoluciones (Carlos 02/12/26): lo que salió en ESTE envío y se puede abonar, para escanear en Nesto lo que vuelve en la
        /// caja. Las facturas de sus líneas (por los pickings del envío; sin ese dato, todo lo servido del pedido, con aviso si hay más
        /// envíos), cada una con sus líneas en el formato de GET api/PedidosVenta/CopiarFactura/Lineas (lo ya abonado, lo que queda, los
        /// códigos de barras). Siempre 200 si el envío existe: sin pedido o sin facturar, sin facturas y con Mensaje. Cualquier empleado;
        /// cliente de la tienda 403; 404 si no existe.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/LineasParaAbonar")]
        [ResponseType(typeof(LineasParaAbonarEnvioDTO))]
        public async Task<IHttpActionResult> GetLineasParaAbonar(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            return RespuestaCircuito(await ServicioAbonoEnvio.LineasParaAbonarAsync(id));
        }

        /// <summary>
        /// Circuito de devoluciones (Carlos 02/12/26): la rectificativa SOLO de lo que ha vuelto en la caja (lo escaneado), por el mismo
        /// camino que POST api/PedidosVenta/CopiarFactura con Lineas (una por factura, con albarán y factura), y el abono queda apuntado en
        /// el envío. <c>Ensayo</c> (por defecto true) dice lo que se abonaría sin escribir. La caja tiene que haber vuelto (409
        /// CAJA_NO_HA_VUELTO) salvo <paramref name="forzar"/> o Forzar en el cuerpo (Almacén y Dirección; si no, 403 FORZAR_SIN_PERMISO),
        /// que deja rastro. Sin decidir: se apunta «Abonar» en el mismo paso; Reenviar, 409 DECISION_REENVIAR. Almacén, Dirección,
        /// Informática y Administración (403). 400 LINEAS_INVALIDAS / COPIA_FALLIDA; 404; 409 SIN_PEDIDO / SIN_FACTURA / DECISION_FINAL /
        /// ABONO_HECHO; 503 SIN_SCRIPT (solo sin ensayo).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/Abono")]
        [ResponseType(typeof(AbonoEnvioResultadoDTO))]
        public async Task<IHttpActionResult> AbonarEnvio(int id, AbonarEnvioDTO peticion, bool forzar = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PermisosDevueltos.PuedeAbonarEnvio(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosDevueltos.MENSAJE_ABONAR, Codigo = (string)null });
            }
            peticion = peticion ?? new AbonarEnvioDTO();
            peticion.Forzar = peticion.Forzar || forzar;
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoCircuito<AbonoEnvioResultadoDTO> resultado = await ServicioAbonoEnvio.AbonarAsync(id, peticion, usuario, PermisosDevueltos.PuedeForzarAbono(User));
            AbonoEnvioResultadoDTO abono = resultado.Tipo == TipoResultadoCircuito.Correcto ? resultado.Contenido : null;
            if (abono != null && !abono.Ensayo && abono.Estado != null && abono.Abonos.Any(a => a.Exitoso))
            {
                Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO cierre = await CerrarTrasAbono(id, usuario, abono.Estado);
                if (cierre != null)
                {
                    abono.CierreRepartoPropio = cierre;
                    abono.Mensaje = Infraestructure.Agencias.RepartoPropio.ReglaCierreAutomaticoRepartoPropio.AnadirAlMensaje(abono.Mensaje, new[] { cierre });
                    if (!cierre.Cerrado)
                    {
                        abono.Avisos.Add(cierre.Mensaje);
                    }
                }
            }
            return RespuestaCircuito(resultado);
        }

        /// <summary>Sugerencia 1701 (corte 2): tras apuntar el abono, si cierra el incidentado de la 14 (inyectable en los tests; null = nada).</summary>
        internal Func<int, string, Task<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>> CierreTrasAbono { get; set; }
            = Infraestructure.Agencias.RepartoPropio.ServicioCierreAutomaticoRepartoPropio.TrasAbonoConContextoPropio;

        /// <summary>Sugerencia 1701 (corte 2): tras pasar un envío a tramitado en el PUT (inyectable en los tests; null = nada).</summary>
        internal Func<int, string, Task<List<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>>> CierreTrasTramitar { get; set; }
            = Infraestructure.Agencias.RepartoPropio.ServicioCierreAutomaticoRepartoPropio.TrasTramitarConContextoPropio;

        /// <summary>
        /// Sugerencia 1701 (corte 2): apuntado el abono (o «no procede»), el incidentado de la 14 pasa a devuelto si todos sus bultos están
        /// en el almacén; si no, el porqué. Va en <see cref="EstadoAbonoEnvioDTO.CierreRepartoPropio"/> y al final de su Mensaje. Nunca
        /// hace fallar el abono, que ya está hecho.
        /// </summary>
        private async Task<Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> CerrarTrasAbono(int id, string usuario, EstadoAbonoEnvioDTO estado)
        {
            if (estado == null || CierreTrasAbono == null)
            {
                return null;
            }
            Infraestructure.Agencias.RepartoPropio.ResultadoCierreAutomaticoRepartoDTO cierre;
            try
            {
                cierre = await CierreTrasAbono(id, usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{Infraestructure.Agencias.RepartoPropio.ServicioCierreAutomaticoRepartoPropio.PREFIJO} Envío {id}: " +
                    $"abono apuntado, pero no se ha podido mirar si lo cierra: {ex.Message}", ex));
                return null;
            }
            if (cierre != null)
            {
                estado.CierreRepartoPropio = cierre;
                estado.Mensaje = Infraestructure.Agencias.RepartoPropio.ReglaCierreAutomaticoRepartoPropio.AnadirAlMensaje(estado.Mensaje, new[] { cierre });
            }
            return cierre;
        }

        // ========== Circuito de devoluciones, punto 3: cambiar lo decidido mientras la caja no ha llegado ==========

        private IServicioCambioDecisionEnvio servicioCambioDecision;

        /// <summary>Circuito de devoluciones: cambiar la decisión (perezoso e inyectable para los tests).</summary>
        internal IServicioCambioDecisionEnvio ServicioCambioDecision
        {
            get => servicioCambioDecision ?? (servicioCambioDecision = new ServicioCambioDecisionEnvio(new DatosCambioDecisionEF(db), ServicioReenvios));
            set => servicioCambioDecision = value;
        }

        /// <summary>
        /// Circuito de devoluciones (Carlos 02/12/26): cambia lo decidido sobre un envío devuelto o incidentado {Decision: Abonar | Reenviar |
        /// SinDecidir, Motivo (obligatorio) y, con Reenviar, los datos de siempre del Reenviar}, mientras la caja NO ha vuelto (409
        /// CAJA_YA_HA_VUELTO) y no hay abono hecho (409 ABONO_HECHO). De Reenviar a otra cosa se anula el reenvío si sigue pendiente (si
        /// no, 409 REENVIO_CON_ETIQUETA); de Abonar a Reenviar, por el Reenviar de siempre. Sin decidir: como Reenviar/Abonar. Rastro en
        /// EnviosHistoria (Campo «Decision»). Los mismos que deciden (<see cref="PermisosDevueltos"/>, 403). 400; 404; 409 DECISION_FINAL /
        /// NO_ADMITE_DECISION; 503 SIN_SCRIPT.
        /// </summary>
        [AcceptVerbs("POST", "PUT")]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/CambiarDecision")]
        [ResponseType(typeof(CambioDecisionEnvioDTO))]
        public async Task<IHttpActionResult> CambiarDecision(int id, CambiarDecisionEnvioDTO peticion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (await SinPermisoParaDecidirDevuelto(id) is IHttpActionResult prohibido)
            {
                return prohibido;
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            return RespuestaCircuito(await ServicioCambioDecision.CambiarAsync(id, peticion, usuario));
        }

        /// <summary>Circuito de devoluciones: 200 con el contenido o { Message, Codigo } con su estado.</summary>
        internal IHttpActionResult RespuestaCircuito<T>(ResultadoCircuito<T> resultado) where T : class
        {
            switch (resultado.Tipo)
            {
                case TipoResultadoCircuito.Correcto:
                    return Ok(resultado.Contenido);
                case TipoResultadoCircuito.Prohibido:
                    return Content(HttpStatusCode.Forbidden, new { Message = resultado.Mensaje, resultado.Codigo });
                case TipoResultadoCircuito.NoEncontrado:
                    return Content(HttpStatusCode.NotFound, new { Message = resultado.Mensaje, resultado.Codigo });
                case TipoResultadoCircuito.Conflicto:
                    return Content(HttpStatusCode.Conflict, new { Message = resultado.Mensaje, resultado.Codigo });
                case TipoResultadoCircuito.SinScript:
                    return Content(HttpStatusCode.ServiceUnavailable, new { Message = resultado.Mensaje, resultado.Codigo });
                default:
                    return Content(HttpStatusCode.BadRequest, new { Message = resultado.Mensaje, resultado.Codigo });
            }
        }

        /// <summary>Quién hizo el pedido del envío y sus comerciales (inyectable en los tests). Null si el envío no existe.</summary>
        internal Func<int, Task<ComercialesPedido>> ComercialesDelEnvio { get; set; }

        private async Task<ComercialesPedido> LeerComercialesDelEnvio(int id)
        {
            var envio = await db.EnviosAgencias.Where(e => e.Numero == id)
                .Select(e => new { e.Empresa, e.Pedido, e.Vendedor, e.Usuario }).FirstOrDefaultAsync();
            if (envio == null)
            {
                return null;
            }
            var lector = new LectorComercialesPedido(db);
            return (envio.Pedido.HasValue ? lector.Leer(envio.Empresa, envio.Pedido.Value) : null)
                ?? lector.LeerDeVendedor(envio.Empresa, envio.Vendedor, envio.Usuario)
                ?? new ComercialesPedido();
        }

        /// <summary>
        /// Reenviar, Abonar y «vuelve» los deciden quien hizo el pedido, su vendedor, Almacén, Dirección, Informática y Administración
        /// (Logística; sugerencia 1552, 02/12/26) (<see cref="PermisosDevueltos"/>). Null si puede; 403 de usted si no. Envío que no
        /// existe: null (el servicio dará su 404).
        /// </summary>
        private async Task<IHttpActionResult> SinPermisoParaDecidirDevuelto(int id, string mensaje = PermisosDevueltos.MENSAJE_DECIDIR)
        {
            if (PermisosDevueltos.EsDeLosGruposQueDeciden(User))
            {
                return null;
            }
            ComercialesPedido comerciales = await (ComercialesDelEnvio ?? LeerComercialesDelEnvio)(id);
            if (comerciales == null)
            {
                return null; // el envío no existe: el servicio dará su 404
            }
            return PermisosDevueltos.PuedeDecidir(User, comerciales)
                ? null
                : Content(HttpStatusCode.Forbidden, new { Message = mensaje });
        }

        /// <summary>
        /// Carlos 03/12/26: un incidentado sin la devolución a origen solicitada (y cuya caja no ha vuelto) no lo decide quien solo tiene
        /// permiso por ser el vendedor o haber hecho el pedido: 409 DEVOLUCION_NO_SOLICITADA (<see cref="ReglasVuelve.DevolucionSinSolicitar"/>).
        /// Logística (Administración), Almacén, Dirección e Informática siguen pudiendo apuntar la decisión anticipada. Null si puede seguir.
        /// </summary>
        private async Task<IHttpActionResult> DevolucionSinSolicitar(int id)
        {
            if (PermisosDevueltos.EsDeLosGruposQueDeciden(User) || !await ServicioReenvios.DevolucionSinSolicitarAsync(id))
            {
                return null;
            }
            return Content(HttpStatusCode.Conflict, new
            {
                Message = ReglasVuelve.MensajeDevolucionNoSolicitada(id),
                Codigo = ReglasVuelve.CODIGO_DEVOLUCION_NO_SOLICITADA
            });
        }

        /// <summary>403 para un token de cliente de la tienda online en los endpoints de Devueltos (datos de otros clientes).</summary>
        private IHttpActionResult SoloInterno()
            => Content(HttpStatusCode.Forbidden, new { Message = ValidadorAccesoCliente.MENSAJE_SOLO_INTERNO });

        private IHttpActionResult RespuestaReenvio(ResultadoReenvio resultado)
        {
            switch (resultado.Tipo)
            {
                case TipoResultadoReenvio.Correcto:
                    return Ok(resultado.Decision);
                case TipoResultadoReenvio.NoEncontrado:
                    return NotFound();
                case TipoResultadoReenvio.Conflicto:
                    return Content(HttpStatusCode.Conflict, resultado.Mensaje);
                default:
                    return BadRequest(resultado.Mensaje);
            }
        }

        // ========== NestoAPI#870: la caja de un devuelto ha vuelto; solo sale el reenvío de lo que está aquí ==========

        private IServicioEnviosHaVuelto servicioHaVuelto;

        /// <summary>NestoAPI#870: «ha vuelto» y la guarda de los reenvíos (perezoso e inyectable para los tests).</summary>
        internal IServicioEnviosHaVuelto ServicioHaVuelto
        {
            get => servicioHaVuelto ?? (servicioHaVuelto = new ServicioEnviosHaVuelto(new DatosEnviosHaVueltoEF(db), new AvisosEnvioHaVuelto()));
            set => servicioHaVuelto = value;
        }

        /// <summary>
        /// NestoAPI#870: «Ya está aquí» de Agencias › Devueltos (Nesto): la caja de este envío ha vuelto al almacén. Idempotente
        /// (repetir devuelve la marca original con YaEstabaMarcado). Se marca aunque no tenga reenvío; si tiene uno esperando, se
        /// avisa a quien lo pidió. 404 si no existe, 409 si no ha salido, 503 sin el script. Circuito de devoluciones (02/12/26): con
        /// <paramref name="imprimirEtiqueta"/> y un reenvío esperando, tramita e imprime ya su etiqueta (en <paramref name="impresora"/> o en la
        /// de etiquetas del usuario); si no puede, lo dice (MotivoSinEtiqueta) sin deshacer el «ha vuelto». Siempre trae QueHacer.
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/HaVuelto")]
        [ResponseType(typeof(EnvioHaVueltoDTO))]
        public async Task<IHttpActionResult> HaVuelto(int id, bool imprimirEtiqueta = false, string impresora = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PermisosDevueltos.PuedeMarcarHaVuelto(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosDevueltos.MENSAJE_HA_VUELTO });
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoHaVuelto resultado = await ServicioHaVuelto.MarcarAsync(id, ComoHaVuelto.YA_ESTA_AQUI, null, usuario);
            await EtiquetaDelReenvio(resultado, imprimirEtiqueta, impresora);
            return RespuestaHaVuelto(resultado);
        }

        /// <summary>
        /// NestoAPI#870: Ariadna («Ha vuelto un paquete»): el mozo lee la etiqueta de un paquete devuelto (la de la agencia, con o
        /// sin el número de bulto al final) o teclea el número del envío. Lo mismo que <see cref="HaVuelto(int)"/>; 400 sin código,
        /// 404 si no casa con ningún envío, 409 VARIOS_ENVIOS si casa con varios. Circuito de devoluciones: ImprimirEtiqueta e Impresora en el
        /// cuerpo (o en la ruta, imprimirEtiqueta e impresora), como en la otra ruta.
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/HaVuelto")]
        [ResponseType(typeof(EnvioHaVueltoDTO))]
        public async Task<IHttpActionResult> HaVueltoPorLectura(LecturaHaVueltoDTO lectura, bool imprimirEtiqueta = false, string impresora = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!PermisosDevueltos.PuedeMarcarHaVuelto(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosDevueltos.MENSAJE_HA_VUELTO });
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoHaVuelto resultado = await ServicioHaVuelto.MarcarPorLecturaAsync(lectura?.Codigo, usuario);
            await EtiquetaDelReenvio(resultado, imprimirEtiqueta || lectura?.ImprimirEtiqueta == true,
                string.IsNullOrWhiteSpace(impresora) ? lectura?.Impresora : impresora);
            return RespuestaHaVuelto(resultado);
        }

        /// <summary>
        /// Circuito de devoluciones (inyectable en los tests): (envío nuevo, impresora) → tramita e imprime su etiqueta por el núcleo de la
        /// etiqueta del packing (<see cref="ServicioEtiquetaPacking.TramitarEImprimirAsync"/>, con los mismos Tramitar e ImprimirEtiqueta de
        /// este controlador y el usuario de la petición).
        /// </summary>
        internal Func<EnviosAgencia, string, Task<(ResultadoPasosEtiqueta Resultado, string Motivo, string Impresora)>> ImprimirEtiquetaReenvio { get; set; }

        /// <summary>Circuito de devoluciones (inyectable en los tests): el envío nuevo tal como está ahora.</summary>
        internal Func<int, Task<EnviosAgencia>> LeerEnvioReenvio { get; set; }

        /// <summary>Circuito de devoluciones (inyectable en los tests): el nombre de la agencia.</summary>
        internal Func<EnviosAgencia, Task<string>> NombreAgenciaReenvio { get; set; }

        /// <summary>
        /// Circuito de devoluciones (02/12/26): tras marcar «ha vuelto», si su reenvío espera la etiqueta, lo que el cliente necesita para
        /// imprimirla (ReenvioPendienteDeEtiqueta) y, con <paramref name="imprimir"/>, tramitarla e imprimirla ya. El fallo de la etiqueta no
        /// deshace el «ha vuelto»: queda en MotivoSinEtiqueta (y en ELMAH si es una excepción). Rehace el Mensaje.
        /// </summary>
        internal const string MOTIVO_GLS_SIN_ETIQUETA_AL_VOLVER = "con GLS la etiqueta sale al tramitar el envío en Agencias › Pendientes.";

        internal async Task EtiquetaDelReenvio(ResultadoHaVuelto resultado, bool imprimir, string impresora)
        {
            EnvioHaVueltoDTO dto = resultado?.Tipo == TipoResultadoHaVuelto.Correcto ? resultado.Envio : null;
            if (dto == null || dto.Decision != DecisionesReenvio.REENVIAR || !dto.EnvioNuevo.HasValue || !dto.ReenvioEsperando)
            {
                return;
            }
            try
            {
                EnviosAgencia nuevo = await (LeerEnvioReenvio ?? LeerEnvioSinSeguimiento)(dto.EnvioNuevo.Value);
                if (nuevo == null)
                {
                    return;
                }
                bool glsPorApi = AgenciasGls.Es(nuevo.Agencia) && GlsTramitarPorApi();
                dto.ReenvioPendienteDeEtiqueta = new ReenvioPendienteDeEtiquetaDTO
                {
                    Envio = nuevo.Numero,
                    Agencia = nuevo.Agencia,
                    NombreAgencia = await (NombreAgenciaReenvio ?? NombreAgenciaDe)(nuevo),
                    CodigoBarras = string.IsNullOrWhiteSpace(nuevo.CodigoBarras) ? null : nuevo.CodigoBarras.Trim(),
                    Bultos = nuevo.Bultos,
                    Estado = nuevo.Estado,
                    EtiquetaEnNesto = !glsPorApi && ServicioEnvioDesdePedido.FlujoDe(nuevo.Agencia) != FlujosEnvioDesdePedido.REGISTRAR_AL_IMPRIMIR
                };
                if (!imprimir)
                {
                    return;
                }
                // Incidencia 1680 (Alfredo, Carlos 14/12/26): con GLS la etiqueta NO sale al volver la caja, la pida quien la pida
                // (Nesto ya no la pide; Ariadna sí). Salía una pegatina y el reenvío seguía en Pendientes: sale al tramitarlo.
                if (AgenciasGls.Es(nuevo.Agencia))
                {
                    dto.MotivoSinEtiqueta = MOTIVO_GLS_SIN_ETIQUETA_AL_VOLVER;
                    return;
                }
                var (hecho, motivo, enImpresora) = await (ImprimirEtiquetaReenvio ?? ImprimirEtiquetaReenvioEnElServidor)(nuevo,
                    string.IsNullOrWhiteSpace(impresora) ? null : impresora.Trim());
                dto.Impresora = enImpresora;
                if (hecho == ResultadoPasosEtiqueta.Impresa)
                {
                    dto.EtiquetaImpresa = true;
                    dto.ReenvioPendienteDeEtiqueta = null;
                }
                else
                {
                    dto.MotivoSinEtiqueta = motivo;
                }
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Circuito de devoluciones] Ha vuelto la caja del {dto.Envio}, pero no se ha podido hacer la etiqueta de su reenvío {dto.EnvioNuevo}: {ex.Message}", ex));
                if (imprimir)
                {
                    dto.MotivoSinEtiqueta = $"No se ha podido imprimir la etiqueta del reenvío {dto.EnvioNuevo}: {ex.Message?.Trim()} Imprímala desde Agencias › Pendientes.";
                }
            }
            finally
            {
                dto.Mensaje = ReglasHaVuelto.Mensaje(dto);
                resultado.Mensaje = dto.Mensaje;
            }
        }

        private async Task<EnviosAgencia> LeerEnvioSinSeguimiento(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync()).FirstOrDefault();

        /// <summary>
        /// El camino de servidor de la etiqueta del reenvío: el mismo que la etiqueta del packing de Ariadna (Tramitar si la agencia
        /// registra al imprimir y aún no tiene albarán, e ImprimirEtiqueta), con el usuario de la petición; la guarda de #870 ya deja pasar
        /// porque la caja acaba de marcarse. GLS sin el interruptor, Canteras y las demás: EnNesto (no se toca nada).
        /// </summary>
        private async Task<(ResultadoPasosEtiqueta Resultado, string Motivo, string Impresora)> ImprimirEtiquetaReenvioEnElServidor(EnviosAgencia nuevo, string impresora)
        {
            bool glsPorApi = AgenciasGls.Es(nuevo.Agencia) && GlsTramitarPorApi();
            string agencia = await NombreAgenciaDe(nuevo);
            agencia = string.IsNullOrWhiteSpace(agencia) ? $"la agencia {nuevo.Agencia}" : agencia.Trim();
            var etiqueta = new EtiquetaPackingDTO
            {
                Envio = nuevo.Numero,
                Agencia = nuevo.Agencia,
                Bultos = nuevo.Bultos,
                CodigoBarras = string.IsNullOrWhiteSpace(nuevo.CodigoBarras) ? null : nuevo.CodigoBarras.Trim(),
                EnvioNuevo = true
            };
            using (IPasosEtiquetaPacking pasos = new PasosEtiquetaPackingApi(User, null))
            {
                PasosEtiquetaHechos hechos = await ServicioEtiquetaPacking.TramitarEImprimirAsync(pasos, nuevo, impresora, glsPorApi, etiqueta);
                switch (hechos.Resultado)
                {
                    case ResultadoPasosEtiqueta.Impresa:
                        return (hechos.Resultado, null, etiqueta.Impresora);
                    case ResultadoPasosEtiqueta.EnNesto:
                        return (hechos.Resultado, $"La etiqueta de {agencia} se imprime desde Nesto (Agencias › Pendientes, envío {nuevo.Numero}).", null);
                    case ResultadoPasosEtiqueta.TramitarFallido:
                        return (hechos.Resultado, $"{agencia} no ha registrado el reenvío {nuevo.Numero}: {ServicioEtiquetaPacking.Motivo(hechos.Fallo)} " +
                            "Imprímala desde Agencias › Pendientes.", null);
                    default:
                        return (hechos.Resultado, $"No se ha impreso la etiqueta del reenvío {nuevo.Numero}: {ServicioEtiquetaPacking.Motivo(hechos.Fallo)} " +
                            "Vuelva a imprimirla desde Agencias › Pendientes.", etiqueta.Impresora);
                }
            }
        }

        private IHttpActionResult RespuestaHaVuelto(ResultadoHaVuelto resultado)
        {
            switch (resultado.Tipo)
            {
                case TipoResultadoHaVuelto.Correcto:
                    return Ok(resultado.Envio);
                case TipoResultadoHaVuelto.NoEncontrado:
                    return Content(HttpStatusCode.NotFound, new { Message = resultado.Mensaje });
                case TipoResultadoHaVuelto.Conflicto:
                    return Content(HttpStatusCode.Conflict, new { Message = resultado.Mensaje, Codigo = resultado.Codigo });
                case TipoResultadoHaVuelto.SinTabla:
                    return Content(HttpStatusCode.ServiceUnavailable, new { Message = resultado.Mensaje });
                default:
                    return Content(HttpStatusCode.BadRequest, new { Message = resultado.Mensaje });
            }
        }

        /// <summary>
        /// NestoAPI#870, la guarda: si el envío es un reenvío cuya caja original no ha vuelto, la respuesta 409 ESPERANDO_CAJA; si
        /// <paramref name="yaEstaAqui"/>, se marca que ha vuelto («AlImprimir») y sigue. Null = adelante. Nunca rompe lo de antes:
        /// si no se puede comprobar, ELMAH y adelante.
        /// </summary>
        internal async Task<IHttpActionResult> GuardaCajaReenvio(int envio, bool yaEstaAqui)
        {
            ReenvioEsperandoCaja esperando = await EsperandoCajaSeguro(envio);
            if (esperando == null)
            {
                return null;
            }
            if (yaEstaAqui)
            {
                try
                {
                    ResultadoHaVuelto marcado = await ServicioHaVuelto.MarcarAsync(esperando.EnvioOrigen, ComoHaVuelto.AL_IMPRIMIR, null,
                        UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
                    if (marcado.Tipo != TipoResultadoHaVuelto.Correcto)
                    {
                        RegistrarEnElmah?.Invoke(new Exception($"[Ha vuelto #870] Reenvío {envio} forzado («Ya está aquí»), pero no se ha podido marcar " +
                            $"que ha vuelto el {esperando.EnvioOrigen}: {marcado.Mensaje}"));
                    }
                }
                catch (Exception ex)
                {
                    RegistrarEnElmah?.Invoke(new Exception($"[Ha vuelto #870] Reenvío {envio} forzado: no se ha podido marcar que ha vuelto el {esperando.EnvioOrigen}. {ex.Message}", ex));
                }
                return null;
            }
            return RespuestaEsperandoCaja(esperando);
        }

        /// <summary>NestoAPI#870: la guarda sin forzar (también para los bucles). Si no se puede comprobar, ELMAH y null (adelante).</summary>
        private async Task<ReenvioEsperandoCaja> EsperandoCajaSeguro(int numero)
        {
            try
            {
                return await ServicioHaVuelto.EsperandoCajaAsync(numero);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Ha vuelto #870] Envío {numero}: no se ha podido comprobar si es un reenvío que espera la caja. {ex.Message}", ex));
                return null;
            }
        }

        internal IHttpActionResult RespuestaEsperandoCaja(ReenvioEsperandoCaja esperando)
        {
            var error = new HttpError(esperando.Mensaje)
            {
                ["Codigo"] = ReenvioEsperandoCaja.CODIGO,
                ["Mensaje"] = esperando.Mensaje,
                ["EnvioOrigen"] = esperando.EnvioOrigen,
                ["EnvioNuevo"] = esperando.EnvioNuevo
            };
            return ResponseMessage(new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new ObjectContent<HttpError>(error, new System.Net.Http.Formatting.JsonMediaTypeFormatter())
            });
        }

        // POST: api/EnviosAgencias/5/ActualizarSeguimiento
        // Actualiza el estado de UN envío a demanda (sin esperar al job de Hangfire que corre cada 2h):
        // consulta el seguimiento de su agencia por el albarán y persiste Estado/FechaEntrega. Reutiliza
        // la misma lógica que el job. Devuelve el seguimiento (Estado/FechaEntrega/Detalle).
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/ActualizarSeguimiento")]
        [ResponseType(typeof(SeguimientoEnvioRemoto))]
        public async Task<IHttpActionResult> ActualizarSeguimiento(int id)
        {
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            if (string.IsNullOrWhiteSpace(envio.CodigoBarras))
            {
                return BadRequest("El envío no tiene albarán todavía: no se puede consultar el seguimiento.");
            }

            ISeguimientoAgenciaRemota agencia = fabricaAgenciasRemotas.CrearSeguimiento(envio.Agencia);
            if (agencia == null)
            {
                return BadRequest("La agencia de este envío no tiene seguimiento remoto.");
            }

            SeguimientoEnvioRemoto seguimiento;
            try
            {
                seguimiento = await agencia.ConsultarSeguimientoAsync(envio.CodigoBarras.Trim());
            }
            catch (CupoAgenciaAgotadoException ex)
            {
                // NestoAPI#602: la agencia limita las consultas (CTT: 429). Es esperable, no un fallo nuestro: queda
                // en AgenciasLlamadasWeb pero NO en ELMAH, y el usuario recibe cuándo volver a intentarlo.
                await AuditarSeguimiento(envio, agencia, false, ex.Message, avisarElmah: false);
                return RespuestaCupoAgenciaAgotado(await NombreAgenciaDe(envio), ex.ReintentarTras);
            }
            catch (System.Exception ex)
            {
                // AuditarSeguimiento registra el fallo en AgenciasLlamadasWeb (con el SOAP crudo) y en ELMAH.
                await AuditarSeguimiento(envio, agencia, false, ex.Message);
                return Content(HttpStatusCode.BadGateway, $"No se pudo consultar el seguimiento en la agencia: {ex.Message}");
            }

            bool eraDevuelto = envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO;
            short estadoAnterior = envio.Estado;
            SeguimientoEnviosJobsService.AplicarSeguimiento(envio, seguimiento);
            await db.SaveChangesAsync();                            // persiste el nuevo estado (lo importante) antes de auditar
            await AuditarSeguimiento(envio, agencia, true, null);   // audita la llamada (best-effort; captura denegaciones suaves)

            // NestoAPI#666: si la consulta a demanda es la que descubre la incidencia, avisa ella (el job ya lo verá
            // incidentado y no avisará). Nunca lanza.
            // NestoAPI#699: también al pasar a DEVUELTO (se pregunta al vendedor si el cliente lo sigue queriendo).
            if (AvisadorIncidenciasEnvio.HayQueAvisar(estadoAnterior, envio) && AvisarIncidencia != null)
            {
                try
                {
                    await AvisarIncidencia(envio);
                }
                catch (System.Exception ex)
                {
                    ElmahHelper.Log(new System.Exception($"No se pudo avisar de la incidencia del envío {envio.Numero}: {ex.Message}", ex),
                        "Sistema (seguimiento de envíos)");
                }
            }

            // NestoAPI#699: si la consulta a demanda es la que ve la entrega de un envío que se decidió reenviar, anula el
            // reenvío sin etiqueta (o avisa de que hay dos vivos). Nunca lanza.
            if (ReenvioEntregadoPorLaAgencia.PasaAEntregado(estadoAnterior, envio) && ResolverReenvioEntregado != null)
            {
                try
                {
                    await ResolverReenvioEntregado(envio);
                }
                catch (System.Exception ex)
                {
                    ElmahHelper.Log(new System.Exception($"No se pudo resolver el reenvío del envío {envio.Numero}, entregado: {ex.Message}", ex),
                        "Sistema (seguimiento de envíos)");
                }
            }

            // NestoAPI#742: si la consulta a demanda es la que ve la entrega, contabiliza ya el reembolso diferido (si no, lo
            // haría la siguiente pasada del job, que barre todos los entregados pendientes). Idempotente; nunca rompe la respuesta.
            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO && envio.Reembolso > 0)
            {
                try
                {
                    ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
                    _ = await servicio.ContabilizarReembolsoAlEntregarAsync(envio.Numero, SeguimientoEnviosJobsService.USUARIO_REEMBOLSO_ENTREGADO);
                }
                catch (System.Exception ex)
                {
                    ElmahHelper.Log(new System.Exception($"No se pudo contabilizar el reembolso del envío {envio.Numero}, entregado: {ex.Message}. " +
                        "Lo reintenta la siguiente pasada del seguimiento.", ex), "Sistema (seguimiento de envíos)");
                }
            }

            // Sugerencia 544: igual que el poll, si el envío acaba de pasar a DEVUELTO se le quita el reembolso
            // (ningún devuelto lo cobra), por la vía del cambio manual y con el usuario del proceso automático.
            if (!eraDevuelto && TramitacionEnviosService.DebeQuitarseReembolsoPorDevuelto(envio))
            {
                try
                {
                    ITramitacionEnviosService servicio = tramitacionEnviosService ?? new TramitacionEnviosService(db);
                    _ = await servicio.QuitarReembolsoDevueltoAsync(envio.Numero, SeguimientoEnviosJobsService.USUARIO_REEMBOLSO_DEVUELTO);
                }
                catch (System.Exception ex)
                {
                    // El estado ya está guardado: el reembolso se puede quitar a mano desde Agencias.
                    ElmahHelper.Log(new System.Exception($"No se pudo quitar el reembolso del envío {envio.Numero}, devuelto a origen: {ex.Message}", ex),
                        "Sistema (seguimiento de envíos)");
                }
            }
            return Ok(seguimiento);
        }

        /// <summary>
        /// NestoAPI#602: código propio del error de «Actualizar estado» cuando la agencia limita las consultas
        /// (va en el cuerpo, campo «Codigo», junto a «Message» y, si se sabe, «ReintentarEnMinutos»).
        /// </summary>
        public const string CODIGO_CUPO_AGENCIA_AGOTADO = "CUPO_AGENCIA_AGOTADO";

        /// <summary>
        /// NestoAPI#602: 429 con el mensaje para el usuario, el código propio y, si la agencia dijo cuánto
        /// esperar, la cabecera Retry-After y los minutos en el cuerpo.
        /// </summary>
        private IHttpActionResult RespuestaCupoAgenciaAgotado(string agencia, TimeSpan? reintentarTras)
        {
            int? minutos = MinutosParaReintentar(reintentarTras);
            var error = new HttpError(MensajeCupoAgenciaAgotado(agencia, reintentarTras))
            {
                ["Codigo"] = CODIGO_CUPO_AGENCIA_AGOTADO
            };
            if (minutos.HasValue)
            {
                error["ReintentarEnMinutos"] = minutos.Value;
            }
            var respuesta = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new ObjectContent<HttpError>(error, new System.Net.Http.Formatting.JsonMediaTypeFormatter())
            };
            if (reintentarTras.HasValue)
            {
                respuesta.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                    TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(reintentarTras.Value.TotalSeconds))));
            }
            return ResponseMessage(respuesta);
        }

        /// <summary>
        /// Sugerencia 507: código propio del error de tramitar / imprimir la etiqueta cuando la agencia no responde (HTTP 5xx,
        /// timeout, sin conexión). Va en el cuerpo, campo «Codigo», junto a «Message» (para el usuario) y «Detalle» (lo que
        /// contestó la agencia, para diagnosticar).
        /// </summary>
        public const string CODIGO_AGENCIA_NO_RESPONDE = FallosAgenciaRemota.CODIGO_NO_RESPONDE;

        /// <summary>
        /// Sugerencia 507: 502 con el mensaje claro («CTT no responde ahora mismo… sácalo por GLS»), el código propio y el
        /// detalle crudo. Se loguea a ELMAH con la respuesta de la agencia.
        /// </summary>
        private IHttpActionResult RespuestaAgenciaNoResponde(string agencia, Exception ex, EnviosAgencia envio, string operacion,
            bool puedeHaberseCreado = false)
        {
            string nombre = string.IsNullOrWhiteSpace(agencia) ? "La agencia" : agencia.Trim();
            ElmahHelper.Log(new Exception($"{nombre} no responde ({operacion} del envío {envio?.Numero}): {ex?.Message}", ex));
            return Respuesta502AgenciaNoResponde(FallosAgenciaRemota.MensajeNoResponde(agencia, puedeHaberseCreado), ex?.Message);
        }

        /// <summary>Sugerencia 507: el 502 con «Message», «Codigo» = AGENCIA_NO_RESPONDE y «Detalle» (lo crudo).</summary>
        private IHttpActionResult Respuesta502AgenciaNoResponde(string mensaje, string detalle, Exception paraElmah = null)
        {
            if (paraElmah != null)
            {
                ElmahHelper.Log(paraElmah);
            }
            var error = new HttpError(mensaje)
            {
                ["Codigo"] = CODIGO_AGENCIA_NO_RESPONDE,
                ["Detalle"] = detalle
            };
            return ResponseMessage(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new ObjectContent<HttpError>(error, new System.Net.Http.Formatting.JsonMediaTypeFormatter())
            });
        }

        /// <summary>NestoAPI#602: minutos enteros (hacia arriba, como poco 1) de la espera que pide la agencia.</summary>
        internal static int? MinutosParaReintentar(TimeSpan? reintentarTras)
            => reintentarTras.HasValue ? Math.Max(1, (int)Math.Ceiling(reintentarTras.Value.TotalMinutes)) : (int?)null;

        /// <summary>NestoAPI#602: lo que lee el usuario cuando la agencia no deja consultar más el seguimiento.</summary>
        internal static string MensajeCupoAgenciaAgotado(string agencia, TimeSpan? reintentarTras)
        {
            string nombre = string.IsNullOrWhiteSpace(agencia) ? "La agencia" : agencia.Trim();
            int? minutos = MinutosParaReintentar(reintentarTras);
            string cuando = minutos.HasValue
                ? $"vuelve a intentarlo en {minutos.Value} {(minutos.Value == 1 ? "minuto" : "minutos")}"
                : "vuelve a intentarlo dentro de un rato";
            return $"{nombre} limita las consultas de seguimiento y ahora mismo no deja hacer más; {cuando}. " +
                "Mientras tanto, el estado se sigue actualizando solo en las pasadas automáticas.";
        }

        // Extrae el detalle de los ValidationErrors de EF (campo + mensaje); el Message genérico de
        // DbEntityValidationException no los incluye y deja el error sin diagnosticar.
        private static string DescribirErroresValidacion(Exception ex)
        {
            DbEntityValidationException validacion = ex as DbEntityValidationException;
            if (validacion == null)
            {
                return ex.Message;
            }
            string campos = string.Join(" | ", validacion.EntityValidationErrors
                .SelectMany(e => e.ValidationErrors)
                .Select(v => $"{v.PropertyName}: {v.ErrorMessage}"));
            return string.IsNullOrEmpty(campos) ? ex.Message : campos;
        }

        // Sin etiqueta (null) si la agencia falla; el error se devuelve para distinguir «no responde» (sugerencia 507).
        private static async Task<(EtiquetaDataTrans Etiqueta, AgenciaRemotaException Error)> ReimprimirSeguro(IAgenciaRemota agencia, string albaran)
        {
            try
            {
                return (await agencia.ReimprimirAsync(albaran), null);
            }
            catch (AgenciaRemotaException ex)
            {
                return (null, ex);
            }
        }

        /// <summary>
        /// NestoAPI#596: el CP que se graba en un envío, en el canónico de Direcciones.CodigoPostal
        /// («4480 670» o «4480670» -> «4480-670»). Con UNA excepción: un CP de 4 cifras no se rellena
        /// con el cero aunque el país diga España. Los envíos copian el CP de la ficha, y en una ficha un
        /// CP español de 4 cifras no puede existir (la FK con CódigosPostales obliga a 5): esos son de
        /// Bélgica, Suiza o Portugal con el país mal puesto (hay decenas así en Clientes con país ES).
        /// Nunca rechaza nada; null queda en "".
        /// </summary>
        internal static string CodigoPostalEnvio(string codigoPostal, string paisIso)
        {
            string tecleado = codigoPostal?.Trim() ?? string.Empty;
            string canonico = Infraestructure.Direcciones.CodigoPostal.Normalizar(tecleado, paisIso) ?? string.Empty;
            return canonico.Length == 5 && tecleado.Length == 4 ? tecleado : canonico;
        }

        private static DatosEnvioRemoto MapearEnvioRemoto(EnviosAgencia envio) => DatosEnvioRemoto.DesdeEnvio(envio);

        private Task AuditarTramitacion(EnviosAgencia envio, IAgenciaRemota agencia, bool exito, string error)
            => AuditarOperacion(envio, agencia, exito, error, "Tramitar");

        // Auditoría común de las operaciones remotas del controller (Tramitar/Anular/Modificar, #316/#317).
        private async Task AuditarOperacion(EnviosAgencia envio, IAnulacionAgenciaRemota agencia, bool exito, string error, string operacion)
        {
            // NestoAPI#259: una operación fallida queda en AgenciasLlamadasWeb (Exito=false), pero
            // además la logueamos en ELMAH con contexto para detectarla desde el primer momento (antes
            // solo se veía revisando la tabla de llamadas o cuando se quejaba el almacén). Cubre todas
            // las rutas de fallo que pasan por aquí: DataTransException, BadGateway, sin ZPL, reimpresión.
            // Gobernado por el flag de logging detallado de la agencia (hoy ON solo en Innovatrans).
            // NestoAPI#552 (fase 3): la anulación de GLS no es una agencia remota completa ni tiene detalle (GLS está rodada).
            if (!exito && (agencia as ISeguimientoAgenciaRemota)?.LoggingDetallado == true)
            {
                try
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"{operacion} en agencia fallido: envío {envio.Numero} (pedido {envio.Pedido}, " +
                        $"cliente {envio.Cliente?.Trim()}, albarán {envio.CodigoBarras?.Trim()}): {error}")));
                }
                catch
                {
                    // El logueo nunca debe enmascarar ni romper la operación.
                }
            }

            // La auditoría es best-effort: si falla (validación, etc.) NUNCA debe enmascarar el error
            // real de la operación ni revertir el registro ya guardado del envío.
            try
            {
                db.AgenciasLlamadasWeb.Add(ConstruirAuditoria(agencia.Intercambios,
                    $"{operacion} envío {envio.Numero} (pedido {envio.Pedido}, CP {envio.CodPostal?.Trim()})", exito, error,
                    await NombreAgenciaDe(envio)));
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                    $"Fallo auditando {operacion} del envío {envio.Numero}: {DescribirErroresValidacion(ex)}", ex)));
            }
        }

        // NestoAPI#259: audita en AgenciasLlamadasWeb la consulta de seguimiento a demanda (éxito y fallo),
        // igual que la tramitación. Clave: guarda el CuerpoRespuesta crudo, así que captura también las
        // denegaciones "suaves" de la agencia (p.ej. respuesta=400 con HTTP 200, que NO lanzan excepción).
        // En fallo, además loguea en ELMAH (gobernado por LoggingDetallado de la agencia). Best-effort:
        // la auditoría nunca debe romper la operación.
        private async Task AuditarSeguimiento(EnviosAgencia envio, ISeguimientoAgenciaRemota agencia, bool exito, string error, bool avisarElmah = true)
        {
            if (!exito && avisarElmah && agencia?.LoggingDetallado == true)
            {
                try
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"Seguimiento a demanda fallido: envío {envio.Numero} (cliente {envio.Cliente?.Trim()}, " +
                        $"albarán {envio.CodigoBarras?.Trim()}): {error}")));
                }
                catch
                {
                    // El logueo nunca debe romper la operación.
                }
            }

            try
            {
                // Las llamadas SOAP del seguimiento se registran en Intercambios si la estrategia las
                // expone (Innovatrans, que es IAgenciaRemota); GLS sigue por su web de tracking y no.
                IReadOnlyList<IntercambioRemoto> intercambios = (agencia as IAgenciaRemota)?.Intercambios
                    ?? new List<IntercambioRemoto>();
                db.AgenciasLlamadasWeb.Add(ConstruirAuditoria(intercambios,
                    $"Consultar seguimiento envío {envio.Numero} (pedido {envio.Pedido}, albarán {envio.CodigoBarras?.Trim()})", exito, error,
                    await NombreAgenciaDe(envio)));
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                    $"Fallo auditando el seguimiento del envío {envio.Numero}: {DescribirErroresValidacion(ex)}", ex)));
            }
        }

        // Construye la fila de auditoría de AgenciasLlamadasWeb a partir de los intercambios SOAP crudos
        // (petición/respuesta) y una cabecera de contexto. La usan tanto la tramitación como el seguimiento.
        // Las columnas son NOT NULL con longitud máxima (UrlLlamada/TextoRespuestaError 255, Usuario 30,
        // Agencia 50); CuerpoLlamada/Respuesta son nvarchar(max). Hay que respetar ambas o EF lanza
        // DbEntityValidationException.
        /// <summary>
        /// NestoAPI#552 (fase 3): el nombre que lee el usuario. GLS es «GLS» aunque en AgenciasTransporte se llame ASM (como
        /// TramitacionEnviosService.NombreAgencia), para que el aviso de «no responde» proponga otra agencia y no GLS.
        /// </summary>
        private async Task<string> NombreAgenciaParaUsuario(EnviosAgencia envio)
            => envio != null && AgenciasGls.Es(envio.Agencia) ? "GLS" : await NombreAgenciaDe(envio);

        /// <summary>
        /// NestoAPI#512: el nombre de la agencia del envío para la auditoría. La navegación no viene
        /// cargada (FindAsync sin Include y sin lazy loading), así que se busca por su número.
        /// </summary>
        private async Task<string> NombreAgenciaDe(EnviosAgencia envio)
        {
            string nombre = envio?.AgenciasTransporte?.Nombre?.Trim();
            if (!string.IsNullOrWhiteSpace(nombre) || envio == null)
            {
                return nombre;
            }
            try
            {
                return (await db.AgenciasTransportes.AsNoTracking()
                    .Where(a => a.Numero == envio.Agencia)
                    .Select(a => a.Nombre)
                    .FirstOrDefaultAsync())?.Trim();
            }
            catch
            {
                return null;
            }
        }

        private AgenciaLlamadaWeb ConstruirAuditoria(IReadOnlyList<IntercambioRemoto> intercambios, string cabecera, bool exito, string error, string nombreAgencia)
        {
            return new AgenciaLlamadaWeb
            {
                // NestoAPI#512: antes ponía "Innovatrans" fijo y las llamadas de CTT figuraban como suyas.
                Agencia = Limitar(string.IsNullOrWhiteSpace(nombreAgencia) ? "Agencia remota" : nombreAgencia.Trim(), 50),
                Fecha = DateTime.Now,
                Exito = exito,
                UrlLlamada = Limitar(intercambios.LastOrDefault()?.Url ?? "(sin intercambios)", 255),
                CuerpoLlamada = cabecera + "\n\n" + (Serializar(intercambios, i => i.Peticion) ?? string.Empty),
                CuerpoRespuesta = Serializar(intercambios, i => i.Respuesta) ?? string.Empty,
                TextoRespuestaError = Limitar(error, 255),
                Usuario = Limitar(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), 30)
            };
        }

        private static string Serializar(IReadOnlyList<IntercambioRemoto> intercambios, Func<IntercambioRemoto, string> parte)
            => intercambios.Count == 0
                ? null
                : string.Join("\n\n", intercambios.Select(i => $"=== {i.Operacion} ===\n{parte(i)}"));

        /// <summary>
        /// ELMAH 20-21/08/26: el alta de un envío reventaba entero con DbEntityValidationException
        /// porque Observaciones venía con más de 80 caracteres (columna varchar(80)), y el
        /// expedidor se quedaba sin poder tramitar el envío. Los textos LIBRES se recortan a lo
        /// que cabe —más de 80 no se puede guardar de ninguna manera, así que recortar es
        /// estrictamente mejor que perder el envío— y queda rastro en ELMAH para poder limitarlo
        /// también en el cliente.
        ///
        /// A propósito NO se recortan Nombre, Direccion, CodPostal, Poblacion, Provincia,
        /// Telefono ni Movil: ahí un recorte silencioso significa un paquete mal entregado, así
        /// que es preferible que falle de forma ruidosa.
        /// </summary>
        internal static void RecortarTextosLibres(EnviosAgencia envio)
        {
            if (envio == null)
            {
                return;
            }
            envio.Observaciones = RecortarAvisando(envio.Observaciones, LONGITUD_TEXTO_LIBRE, nameof(envio.Observaciones), envio);
            envio.Atencion = RecortarAvisando(envio.Atencion, LONGITUD_TEXTO_LIBRE, nameof(envio.Atencion), envio);
        }

        private const int LONGITUD_TEXTO_LIBRE = 80;

        private static string RecortarAvisando(string valor, int maximo, string campo, EnviosAgencia envio)
        {
            if (valor == null || valor.Length <= maximo)
            {
                return valor;
            }
            Infraestructure.ElmahHelper.Log(new Exception(
                $"EnviosAgencias: se ha recortado {campo} de {valor.Length} a {maximo} caracteres " +
                $"(pedido {envio.Pedido}, cliente {envio.Cliente?.Trim()}). El envío se tramita igual, " +
                $"pero conviene limitarlo también en el cliente. Texto completo: {valor}"));
            return valor.Substring(0, maximo);
        }

        // Recorta a la longitud máxima de la columna y nunca devuelve null (las columnas son NOT NULL).
        private static string Limitar(string valor, int maximo)
        {
            if (string.IsNullOrEmpty(valor))
            {
                return string.Empty;
            }
            return valor.Length <= maximo ? valor : valor.Substring(0, maximo);
        }

        private static TramitarEnvioResultadoDTO AResultado(EnviosAgencia envio, string albaran, short bultos, EtiquetaDataTrans etiqueta, bool reimpresion) => new TramitarEnvioResultadoDTO
        {
            Numero = envio.Numero,
            Albaran = albaran,
            Bultos = bultos,
            Reimpresion = reimpresion,
            EtiquetaTipo = etiqueta?.Tipo,
            EtiquetaCodificacion = etiqueta?.Codificacion,
            EtiquetaContenido = etiqueta?.Contenido
        };

        // GET: api/EnviosAgencias/Propuesta?empresa=1&pedido=927700&bultos=2&peso=3.5
        /// <summary>
        /// NestoAPI#595 (slice 1): el envío que grabaría Agencias de Nesto para este pedido (destino, agencia, servicio,
        /// reembolso, coste...), con los avisos que Nesto pregunta antes de insertar y de dónde sale (nuevo, pendiente
        /// reutilizado o ampliación). Solo lectura. 404 si el pedido no existe.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/EnviosAgencias/Propuesta")]
        [ResponseType(typeof(PropuestaEnvioDTO))]
        public async Task<IHttpActionResult> GetPropuestaEnvio(string empresa, int pedido, short? bultos = null, decimal? peso = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("Hay que indicar la empresa.");
            }
            PropuestaEnvioDTO propuesta = await PropuestaEnvio.Calcular(empresa.Trim(), pedido, bultos, peso).ConfigureAwait(false);
            if (propuesta == null)
            {
                return NotFound();
            }
            return Ok(propuesta);
        }

        // NestoAPI#595 (slice 2): el alta desde el pedido. Perezosa e inyectable para los tests.
        /// <summary>
        /// NestoAPI#698 (Carlos, 28/10/26): un pedido retenido no sale: ni envío nuevo, ni tramitar ni etiqueta. (empresa, pedido)
        /// → el motivo para el usuario o null. Sustituible en los tests; en producción, <see cref="GuardiaPedidoRetenido"/>.
        /// </summary>
        /// <remarks>
        /// NestoAPI#831: el tercer parámetro es «es la etiqueta de un envío del reparto propio»: entonces un aplazado (picking con
        /// fecha futura) no bloquea (se etiqueta con su día de reparto); un retenido (modo 5), sí. Para lo demás, false.
        /// </remarks>
        internal Func<string, int, bool, Task<string>> MotivoPedidoRetenido { get; set; } = GuardiaPedidoRetenido.Motivo;

        private async Task<string> MotivoRetenido(string empresa, int? pedido, bool etiquetaRepartoPropio = false)
            => pedido.HasValue && pedido.Value > 0 ? await MotivoPedidoRetenido(empresa, pedido.Value, etiquetaRepartoPropio).ConfigureAwait(true) : null;

        /// <summary>NestoAPI#847: hoy, para la regla del envío del reparto propio repetido (sustituible en los tests).</summary>
        internal Func<DateTime> HoyRepartoPropio { get; set; } = () => DateTime.Today;

        /// <summary>NestoAPI#847: el envío del reparto propio que ya tiene el pedido (<see cref="EnvioRepartoPropioRepetido"/>), o null.</summary>
        /// <param name="excluirEnvio">El envío que se está registrando o reutilizando (no es «otro»).</param>
        private async Task<EnviosAgencia> EnvioRepartoPropioDelPedido(string empresa, int pedido, int? excluirEnvio = null)
        {
            DateTime hoy = HoyRepartoPropio().Date;
            List<EnviosAgencia> candidatos = await db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Pedido == pedido && e.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO &&
                            (e.Estado == Constantes.Agencias.ESTADO_EN_CURSO || e.Estado == Constantes.Agencias.ESTADO_TRAMITADO) &&
                            e.Fecha >= hoy)
                .ToListAsync();
            return EnvioRepartoPropioRepetido.Buscar(candidatos.Where(e => e.Numero != excluirEnvio), empresa, pedido, hoy);
        }

        /// <summary>NestoAPI#831: ¿la etiqueta de este envío es del reparto propio (la que el aplazado deja sacar)?</summary>
        private static bool EsEtiquetaRepartoPropio(EnviosAgencia envio) => envio?.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO;

        private IServicioEnvioDesdePedido envioDesdePedido;
        internal IServicioEnvioDesdePedido EnvioDesdePedido
        {
            get => envioDesdePedido ?? (envioDesdePedido = new ServicioEnvioDesdePedido(PropuestaEnvio, new DatosEnvioDesdePedidoEF(db),
                PlazasAgencias, new NotificadorEntregaAgenciaCorreo(), ex => RegistrarEnElmah?.Invoke(ex))
            {
                // NestoAPI#831: con la agencia ya decidida, un aplazado solo sale por el reparto propio
                MotivoNoSale = (empresa, pedido, agencia) => MotivoPedidoRetenido(empresa, pedido, agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO),
                // NestoAPI#847 / Novedades 1162: también cuando la 14 la elige la propuesta (sin Cambios.Agencia) o se reutiliza un pendiente
                EnvioRepartoPropioDelPedido = (empresa, pedido, excluir) => EnvioRepartoPropioDelPedido(empresa, pedido, excluir),
                // Incidencia 1328: el envío grabado (nuevo, pendiente reutilizado o ampliado) apunta los pickings del pedido
                ApuntarPickings = (envio, pedido, usuario) => PickingsEnvio.ApuntarDesdeLineasAsync(envio, pedido, usuario)
            });
            set => envioDesdePedido = value;
        }

        /// <summary>Incidencia 1328: los pickings que lleva cada envío (EnviosAgenciaPickings). Sustituible en los tests.</summary>
        internal Infraestructure.Agencias.IRepositorioPickingsEnvio PickingsEnvio
        {
            get => pickingsEnvio ?? (pickingsEnvio = new Infraestructure.Agencias.RepositorioPickingsEnvio(db));
            set => pickingsEnvio = value;
        }
        private Infraestructure.Agencias.IRepositorioPickingsEnvio pickingsEnvio;

        // POST: api/EnviosAgencias/DesdePedido
        /// <summary>
        /// NestoAPI#595 (slice 2): crea el envío de un pedido en el servidor con las reglas de InsertarRegistro de Agencias de
        /// Nesto (propuesta + cambios de la pantalla + confirmaciones), con la plaza y el código de barras del servidor, y
        /// avisa al cliente si toca. CTT e Innovatrans NO se tramitan aquí (el cliente sigue con /Tramitar al imprimir).
        /// <list type="bullet">
        /// <item>200 <see cref="EnvioDesdePedidoDTO"/>: grabado.</item>
        /// <item>409 <see cref="ConflictoEnvioDesdePedidoDTO"/>: falta confirmar (códigos de AvisosDetalle), elegir los prepagos
        /// (DescontarPrepagos) o las dimensiones de Canteras. Se repite con las respuestas.</item>
        /// <item>400 <see cref="ErrorEnvioDesdePedidoDTO"/> con su Codigo (<see cref="CodigosErrorEnvioDesdePedido"/>).</item>
        /// <item>404: el pedido no existe.</item>
        /// </list>
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/DesdePedido")]
        [ResponseType(typeof(EnvioDesdePedidoDTO))]
        public async Task<IHttpActionResult> PostEnvioDesdePedido(CrearEnvioDesdePedidoDTO peticion)
        {
            // NestoAPI#831: aquí solo el retenido (modo 5), que no sale por nada. El aplazado depende de la agencia, que decide la
            // propuesta: lo mira el servicio (MotivoNoSale) y solo deja pasar el reparto propio.
            bool aplazadoLoMiraElServicio = EnvioDesdePedido is ServicioEnvioDesdePedido real && real.MotivoNoSale != null;
            string retenido = await MotivoRetenido(peticion?.Empresa, peticion?.Pedido, etiquetaRepartoPropio: aplazadoLoMiraElServicio);
            if (retenido != null)
            {
                return Content(HttpStatusCode.Conflict, retenido);
            }
            // NestoAPI#847: lo mismo que el POST cuando la pantalla ya ha elegido el reparto propio.
            if (peticion != null && peticion.Pedido > 0 && peticion.Cambios?.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                EnviosAgencia existente = await EnvioRepartoPropioDelPedido(peticion.Empresa, peticion.Pedido);
                if (existente != null)
                {
                    return Content(HttpStatusCode.Conflict, EnvioRepartoPropioRepetido.Respuesta(existente));
                }
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            ResultadoEnvioDesdePedido resultado = await EnvioDesdePedido.Crear(peticion, usuario);
            switch (resultado.Tipo)
            {
                case TipoResultadoEnvioDesdePedido.Creado:
                    return Ok(resultado.Envio);
                case TipoResultadoEnvioDesdePedido.Conflicto:
                    return Content(HttpStatusCode.Conflict, resultado.Conflicto);
                case TipoResultadoEnvioDesdePedido.RepartoPropioRepetido:
                    return Content(HttpStatusCode.Conflict, resultado.Repetido);
                case TipoResultadoEnvioDesdePedido.NoEncontrado:
                    return NotFound();
                default:
                    // NestoAPI#831: el aplazado que no va por el reparto propio, como siempre: 409 con el texto
                    if (resultado.Error?.Codigo == CodigosErrorEnvioDesdePedido.PEDIDO_RETENIDO)
                    {
                        return Content(HttpStatusCode.Conflict, resultado.Error.Message);
                    }
                    return Content(HttpStatusCode.BadRequest, resultado.Error);
            }
        }

        /// <summary>
        /// NestoAPI#595 (slice 1, sombra): tras grabar un envío NUEVO de un pedido (Estado ≥ 0, lo que inserta Agencias
        /// de Nesto; las etiquetas pendientes no), calcula la propuesta del servidor con los bultos y el peso grabados y
        /// la compara campo a campo. Si difiere, PropuestaEnvioDifiereInfo a ELMAH; si coincide, nada. Best-effort:
        /// cualquier fallo se registra y NUNCA hace fallar el POST.
        /// </summary>
        internal async Task SombraPropuestaEnvio(EnviosAgencia envio)
        {
            if (envio == null || !envio.Pedido.HasValue || envio.Estado < Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return;
            }
            try
            {
                PropuestaEnvioDTO propuesta = await PropuestaEnvio.Calcular(envio.Empresa?.Trim(), envio.Pedido.Value,
                    envio.Bultos, envio.Peso, excluirEnvio: envio.Numero).ConfigureAwait(false);
                List<string> diferencias = propuesta == null
                    ? new List<string> { "pedido: la propuesta no encuentra el pedido" }
                    : ComparadorPropuestaEnvio.Diferencias(envio, propuesta);
                if (diferencias.Count > 0)
                {
                    Registrar(PropuestaEnvioDifiereInfo.Crear(envio, diferencias));
                }
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Propuesta de envío #595] No se pudo comparar el envío {envio.Numero} (pedido {envio.Pedido}) " +
                    $"con la propuesta del servidor: {ex.Message}", ex));
            }
        }

        // NestoAPI#595 (slice 2): plaza y código de barras del servidor. Inyectables para los tests (null = los reales).
        private RegistroPlazasAgencias plazasAgencias;
        internal RegistroPlazasAgencias PlazasAgencias
        {
            get => plazasAgencias ?? (plazasAgencias = RegistroPlazasAgencias.PorDefecto());
            set => plazasAgencias = value;
        }

        /// <summary>La fila de AgenciasTransporte de un número de agencia (null = de la BD).</summary>
        internal Func<int, Task<AgenciaTransporte>> CargarAgenciaTransporte { get; set; }

        private async Task<AgenciaTransporte> CargarAgenciaTransporteDeLaBD(int numero)
            // Where + ToListAsync (no FirstOrDefaultAsync con predicado): ver el «Limit1» de TramitacionEnviosService.
            => (await db.AgenciasTransportes.AsNoTracking().Where(a => a.Numero == numero).ToListAsync()).FirstOrDefault();

        /// <summary>
        /// NestoAPI#595 (slice 2, 20/10/26, sombra): Agencias de Nesto graba el envío (POST) y, con su Numero, calcula el
        /// código de barras y lo manda en un PUT (InsertarRegistro). En ese PUT —el envío ya existía SIN código y está en
        /// curso— se compara lo que ha grabado Nesto con lo que calcularía el servidor (<see cref="RegistroPlazasAgencias"/>);
        /// si difiere, <see cref="PlazaCodigoBarrasDifiereInfo"/> a ELMAH. Best-effort: nunca hace fallar el PUT.
        /// <list type="bullet">
        /// <item>GLS (calcula el código): solo cuando el PUT trae código (el que lo pone).</item>
        /// <item>Canteras, CTT e Innovatrans (código ""): solo la plaza; el código no se compara porque lo pega el usuario
        /// (Canteras) o lo da /Tramitar (CTT, Innovatrans).</item>
        /// <item>GLS: NO se compara la plaza. Pedirla es una llamada síncrona a GLS (GetPlazaXCP, hasta 15 s) y el PUT de
        /// Nesto no debe esperar por una sombra; el código de barras sí, que es local.</item>
        /// <item>Agencias sin implementación (Glovo, OnTime...): nada.</item>
        /// </list>
        /// </summary>
        /// <param name="existia">El envío ya estaba en la BD antes del PUT.</param>
        /// <param name="codigoBarrasAnterior">El código de barras que tenía en la BD antes del PUT.</param>
        internal async Task SombraPlazaYCodigoBarras(EnviosAgencia envio, bool existia, string codigoBarrasAnterior)
        {
            // Sin ConfigureAwait(false): ELMAH toma el usuario de HttpContext.Current.
            if (envio == null || !existia || !string.IsNullOrWhiteSpace(codigoBarrasAnterior) ||
                envio.Estado != Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return;
            }
            try
            {
                RegistroPlazasAgencias registro = PlazasAgencias;
                if (!registro.Soporta(envio.Agencia))
                {
                    return;
                }
                IPlazaYCodigoBarrasAgencia agencia = registro.Para(envio.Agencia);
                AgenciaTransporte filaAgencia = await (CargarAgenciaTransporte ?? CargarAgenciaTransporteDeLaBD)(envio.Agencia);
                string codigoEsperado = agencia.CalcularCodigoBarras(envio, filaAgencia?.PrefijoCodigoBarras);
                bool agenciaCalculaCodigo = codigoEsperado != string.Empty;
                if (agenciaCalculaCodigo && string.IsNullOrWhiteSpace(envio.CodigoBarras))
                {
                    // Aún no es el PUT que pone el código (por ejemplo, otra modificación antes de calcularlo).
                    return;
                }
                PlazaAgencia plazaEsperada = agencia.PlazaConsultaLaAgencia
                    ? null
                    : await agencia.CalcularPlazaAsync(envio.CodPostal, envio.Pais);

                List<string> diferencias = ComparadorPlazaYCodigoBarras.Diferencias(envio, agenciaCalculaCodigo, codigoEsperado, plazaEsperada);
                if (diferencias.Count > 0)
                {
                    Registrar(PlazaCodigoBarrasDifiereInfo.Crear(envio, diferencias));
                }
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Plaza y código de barras #595] No se pudo comparar el envío {envio.Numero} " +
                    $"con lo que calcularía el servidor: {ex.Message}", ex));
            }
        }

        private void Registrar(Exception ex)
        {
            try
            {
                RegistrarEnElmah?.Invoke(ex);
            }
            catch
            {
                // El registro de la sombra nunca rompe la operación.
            }
        }

        // POST: api/EnviosAgencias
        [ResponseType(typeof(EnviosAgencia))]
        public async Task<IHttpActionResult> PostEnviosAgencia(EnviosAgencia enviosAgencia)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            // Fallo 20/08/26 (A2 CRUD por API): el cliente no manda Usuario (NOT NULL en BD) y el
            // alta reventaba con DbEntityValidationException ("El campo Usuario es obligatorio")
            // al crear la etiqueta desde CanalesExternos. Igual que en el PUT: el usuario de
            // auditoría sale SIEMPRE del Identity, nunca del cliente (UsuarioAuditoriaHelper
            // además cubre el principal anónimo, cuyo Name es "" y no null).
            // NestoAPI#546: el alta siempre se valida contra el catálogo de la agencia.
            string errorCatalogo = CatalogoServiciosAgencias.Validar(enviosAgencia);
            if (errorCatalogo != null)
            {
                return BadRequest(errorCatalogo);
            }
            // NestoAPI#698: un pedido retenido no tiene envío. NestoAPI#831 (Alfredo 09/11/26, «Insertar e Imprimir» de Agencias en
            // Nesto): el del reparto propio de un aplazado, sí; el día de reparto se lo fija el Tramitar que Nesto llama justo después.
            // Incidencia 1483 (Alfredo, 26/11/26; decisión de Carlos): GRABAR el envío de un pedido aplazado sí se puede, de
            // cualquier agencia, mientras quede sin tramitar: es solo nuestro, la agencia no se entera. Lo que sigue bloqueado hasta
            // su día es TRAMITAR e imprimir la etiqueta (ahí es cuando la agencia espera el bulto; en CTT la etiqueta exige tramitar)
            // y el albarán. Un retenido (modo 5) o retenido por falta sigue sin poder tener envío.
            bool aplazadoNoBloquea = EsEtiquetaRepartoPropio(enviosAgencia) || enviosAgencia.Estado < Constantes.Agencias.ESTADO_TRAMITADO;
            string retenido = await MotivoRetenido(enviosAgencia.Empresa, enviosAgencia.Pedido, aplazadoNoBloquea);
            if (retenido != null)
            {
                return Content(HttpStatusCode.Conflict, retenido);
            }
            // NestoAPI#847 (sugerencia 1103): «Insertar e Imprimir» otra vez porque no salió la etiqueta no crea otro envío del
            // reparto propio: 409 con el que ya tiene el pedido, para reimprimirlo.
            if (EnvioRepartoPropioRepetido.AplicaA(enviosAgencia))
            {
                EnviosAgencia existente = await EnvioRepartoPropioDelPedido(enviosAgencia.Empresa, enviosAgencia.Pedido.Value);
                if (existente != null)
                {
                    return Content(HttpStatusCode.Conflict, EnvioRepartoPropioRepetido.Respuesta(existente));
                }
            }

            enviosAgencia.Usuario = Infraestructure.UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            RecortarTextosLibres(enviosAgencia);
            // NestoAPI#596: el CP se graba canónico («4480 670» -> «4480-670»). También cubre la
            // importación de Canales Externos, que entra por aquí.
            enviosAgencia.CodPostal = CodigoPostalEnvio(enviosAgencia.CodPostal, Infraestructure.Direcciones.CodigoPostal.PaisIso(enviosAgencia.Pais));
            // NestoAPI#778: el reembolso del reparto propio nace pagado.
            NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.AplicarFechaPago(enviosAgencia);
            db.EnviosAgencias.Add(enviosAgencia);
            await db.SaveChangesAsync();

            // Incidencia 1328: qué picking(s) lleva (los del pedido en curso o en albarán). Una etiqueta pendiente aún no lleva nada:
            // se le apuntan al registrarla (PUT). Nunca hace fallar el alta.
            if (enviosAgencia.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                await PickingsEnvio.ApuntarDesdeLineasAsync(enviosAgencia.Numero, enviosAgencia.Pedido, enviosAgencia.Usuario);
            }

            // NestoAPI#595: sombra de la propuesta de envío (solo lectura + log; nunca hace fallar el alta).
            await SombraPropuestaEnvio(enviosAgencia);

            return CreatedAtRoute("DefaultApi", new { id = enviosAgencia.Numero }, enviosAgencia);
        }
        
        /*
        [HttpPost]
        public void PostEnviosAgencia(EnviosAgencia enviosAgencia) {
            // Command line argument must the the SMTP host.
            SmtpClient client = new SmtpClient();
            client.Port = 25;
            client.Host = "smtp.nuevavision.es";
            client.EnableSsl = false;
            //client.Timeout = 10000;
            client.DeliveryMethod = SmtpDeliveryMethod.Network;
            client.UseDefaultCredentials = false;
            //client.Credentials = new System.Net.NetworkCredential("Boletin", "Madrid2010");
            string asunto = "Observación C/" + enviosAgencia.Cliente.Trim() + ", pedido " + enviosAgencia.Pedido;
            string cuerpo = 
                "Nombre: " + enviosAgencia.Nombre + "\n" +
                "Dirección: " + enviosAgencia.Direccion + "\n" +
                "Reembolso: " + enviosAgencia.Reembolso.ToString("C2") + "\n\n" +
                "Observaciones:\n" +
                enviosAgencia.Observaciones + "\n";

            MailMessage mm = new MailMessage(enviosAgencia.Email, enviosAgencia.Empresa1.Email.Trim(), 
                asunto, 
                cuerpo);
            mm.BodyEncoding = UTF8Encoding.UTF8;
            mm.DeliveryNotificationOptions = DeliveryNotificationOptions.OnFailure;

            client.Send(mm);
        }
        */


        // DELETE: api/EnviosAgencias/5
        // Nesto#340 (Agencias, slice A2): permitirEnCurso es para Nesto, que borra envíos ya
        // tramitados TRAS anularlos en la agencia (o descarta el que acaba de insertar si la
        // etiqueta no llegó a generarse). Las apps (etiquetas pendientes, #427) no mandan el
        // flag y siguen limitadas a Estado < EN_CURSO. Se borra también la historia de
        // seguimiento (paridad con el borrado que hacía Nesto por EF; EnviosHistoria no está
        // en el EDMX, así que va por SQL crudo, patrón ValidacionesNif).
        [Authorize]
        [ResponseType(typeof(EnviosAgencia))]
        public async Task<IHttpActionResult> DeleteEnviosAgencia(int id, bool permitirEnCurso = false)
        {
            EnviosAgencia enviosAgencia = await db.EnviosAgencias.FindAsync(id);
            if (enviosAgencia == null)
            {
                return NotFound();
            }

            if (!permitirEnCurso && enviosAgencia.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return BadRequest("Solo se pueden eliminar etiquetas pendientes (Estado < 0)");
            }

            // Carlos 20/11/26 (envío 251227): con un bulto en una furgoneta no se borra.
            IHttpActionResult candadoBorrar = await CandadoFurgoneta(enviosAgencia);
            if (candadoBorrar != null)
            {
                return candadoBorrar;
            }

            // Incidencia 1191: la BD lo impide con FK_EnviosAgenciaReenvios y al usuario le llegaba el genérico de EF en inglés.
            string papel = await LeerPapelEnReenvio(id);
            EnviosAgencia originalDelReenvio = null;
            if (papel == PAPEL_REENVIO_NUEVO)
            {
                // Novedad 1366 (envíos 250953 y 251026): el reenvío que sobra porque el original ya está entregado o cerrado a mano se
                // anula con la misma anulación que el seguimiento (borra el envío y su historia y deja la decisión en EntregadoPorLaAgencia).
                originalDelReenvio = await LeerOrigenDelReenvio(id);
                if (originalDelReenvio != null && ReenvioEntregadoPorLaAgencia.EstaTerminado(originalDelReenvio.Estado)
                    && await AnularReenvioSobrante(originalDelReenvio, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")) == ResultadoReenvioEntregado.ReenvioAnulado)
                {
                    return Ok(enviosAgencia);
                }
            }
            string mensajeReenvio = MensajeBorradoConReenvio(papel, originalDelReenvio);
            if (mensajeReenvio != null)
            {
                return Content(HttpStatusCode.Conflict, new { Message = mensajeReenvio });
            }

            // Carlos 20/11/26: borrar deja SIEMPRE rastro (Modificaciones, Tabla «EnvioAgenciaBorrado», el envío entero y su historia), en
            // la misma transacción que el borrado, de cualquier agencia y estado.
            string usuarioBorrado = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            await EnTransaccionBorrado(async () =>
            {
                List<EnvioHistoria> historiaBorrada = await LeerHistoriaParaRastro(id);
                await ApuntarRastroBorrado(RastroBorradoEnvio.Json(enviosAgencia, historiaBorrada, usuarioBorrado, DateTime.Now), usuarioBorrado);
                _ = await BorrarHistoriaEnvio(id);
                db.EnviosAgencias.Remove(enviosAgencia);
                await db.SaveChangesAsync();
            });

            return Ok(enviosAgencia);
        }

        /// <summary>Carlos 20/11/26: el borrado y su rastro, juntos. internal virtual para los tests (db.Database no es fakeable).</summary>
        internal virtual async Task EnTransaccionBorrado(Func<Task> trabajo)
        {
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                try
                {
                    await trabajo();
                    transaccion.Commit();
                }
                catch (Exception)
                {
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
        }

        /// <summary>La historia del envío antes de borrarla (para el rastro). internal virtual para los tests.</summary>
        internal virtual Task<List<EnvioHistoria>> LeerHistoriaParaRastro(int id)
            => db.Database.SqlQuery<EnvioHistoria>(
                "SELECT Numero, NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion FROM EnviosHistoria " +
                "WHERE NumeroEnvio = @p0 ORDER BY FechaModificacion, Numero", id).ToListAsync();

        /// <summary>La fila de Modificaciones del borrado. internal virtual para los tests.</summary>
        internal virtual Task ApuntarRastroBorrado(string json, string usuario)
            => db.Database.ExecuteSqlCommandAsync(
                "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p0, @p1, NULL, @p2)",
                RastroBorradoEnvio.TABLA, json, RastroBorradoEnvio.Recortar(usuario, 50));

        private Infraestructure.Agencias.RepartoPropio.ServicioCierreAManoRepartoPropio cierreRepartoPropio;
        /// <summary>Sugerencia 1701: «Dar por cerrado» un envío de la 14. Sustituible en los tests.</summary>
        internal Infraestructure.Agencias.RepartoPropio.ServicioCierreAManoRepartoPropio CierreRepartoPropio
        {
            get => cierreRepartoPropio ?? (cierreRepartoPropio = new Infraestructure.Agencias.RepartoPropio.ServicioCierreAManoRepartoPropio(
                new Infraestructure.Agencias.RepartoPropio.DatosCierreAManoRepartoSql(db), ex => RegistrarEnElmah?.Invoke(ex)));
            set => cierreRepartoPropio = value;
        }

        private Infraestructure.Agencias.RepartoPropio.ILectorFurgonetaEnvio lectorFurgoneta;
        /// <summary>Carlos 20/11/26: si algún bulto del envío va en una furgoneta. Sustituible en los tests.</summary>
        internal Infraestructure.Agencias.RepartoPropio.ILectorFurgonetaEnvio LectorFurgoneta
        {
            get => lectorFurgoneta ?? (lectorFurgoneta = new Infraestructure.Agencias.RepartoPropio.LectorFurgonetaEnvioSql(db));
            set => lectorFurgoneta = value;
        }

        /// <summary>
        /// Carlos 20/11/26: el 409 EN_FURGONETA si el envío es de la 14 y algún bulto suyo va en una furgoneta; null si se puede seguir
        /// (otra agencia, ninguno en furgoneta, sin el script o si no se puede leer: ELMAH y se sigue, como antes).
        /// </summary>
        private async Task<IHttpActionResult> CandadoFurgoneta(EnviosAgencia envio)
        {
            if (!Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.Aplica(envio))
            {
                return null;
            }
            Infraestructure.Agencias.RepartoPropio.BultosEnFurgoneta furgoneta;
            try
            {
                furgoneta = await LectorFurgoneta.Leer(envio);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah?.Invoke(new Exception($"[Reparto propio] No se ha podido saber si el envío {envio.Numero} va en una furgoneta: se sigue. {ex.Message}", ex));
                return null;
            }
            if (furgoneta == null)
            {
                return null;
            }
            string mensaje = Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.MensajeEnvio(envio.Numero, furgoneta, DateTime.Now);
            return Content(HttpStatusCode.Conflict, Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.Cuerpo409(mensaje, furgoneta));
        }

        /// <summary>El envío tal como está (sin seguimiento de EF), para el candado de ModificarDatos. Null si no se puede leer.</summary>
        internal virtual async Task<EnviosAgencia> LeerEnvioParaCandado(int id)
        {
            try
            {
                return (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == id).ToListAsync()).FirstOrDefault();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public class NotaEnvioDTO
        {
            public string Texto { get; set; }
        }

        public class NotaEnvioAnotadaDTO
        {
            public int Numero { get; set; }
            public string Texto { get; set; }
            public string Usuario { get; set; }
            public DateTime Fecha { get; set; }
        }

        public const int LONGITUD_MAXIMA_NOTA_ENVIO = 500;

        /// <summary>Quién puede apuntar una nota en un envío: Almacén, Administración, Dirección e Informática.</summary>
        internal static bool PuedeAnotarEnvio(System.Security.Principal.IPrincipal usuario)
            => usuario != null && new[]
            {
                Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.ADMINISTRACION,
                Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
            }.Any(g => NestoAPI.Infrastructure.PrincipalExtensions.IsInRoleSinDominio(usuario, g));

        // POST: api/EnviosAgencias/5/Nota { Texto }
        /// <summary>
        /// Carlos 20/11/26: una nota en la historia del envío (Campo «Nota», Observaciones = el texto), sin cambiar nada del envío.
        /// 200 { Numero, Texto, Usuario, Fecha }; 400 sin texto o de más de 500; 403; 404 si no existe.
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/Nota")]
        [ResponseType(typeof(NotaEnvioAnotadaDTO))]
        public async Task<IHttpActionResult> AnotarEnvio(int id, [FromBody] NotaEnvioDTO peticion)
        {
            if (!PuedeAnotarEnvio(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Almacén, Administración, Dirección e Informática pueden apuntar notas en un envío." });
            }
            string texto = peticion?.Texto?.Trim();
            if (string.IsNullOrEmpty(texto))
            {
                return BadRequest("Escriba la nota.");
            }
            if (texto.Length > LONGITUD_MAXIMA_NOTA_ENVIO)
            {
                return BadRequest($"La nota no puede pasar de {LONGITUD_MAXIMA_NOTA_ENVIO} caracteres.");
            }
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            var fila = new EnvioHistoria
            {
                NumeroEnvio = id,
                Campo = "Nota",
                ValorAnterior = string.Empty,
                Observaciones = texto,
                Usuario = usuario,
                FechaModificacion = DateTime.Now
            };
            NVEntities.AcotarHistoriaEnvio(fila);
            _ = db.EnviosHistorias.Add(fila);
            _ = await db.SaveChangesAsync();
            return Ok(new NotaEnvioAnotadaDTO { Numero = id, Texto = texto, Usuario = fila.Usuario, Fecha = fila.FechaModificacion });
        }

        public const string PAPEL_REENVIO_NUEVO = "EnvioNuevo";
        public const string PAPEL_REENVIO_ORIGEN = "EnvioOrigen";

        // Incidencia 1191. El de EnvioNuevo lleva FK_EnviosAgenciaReenvios para que el Nesto de hoy (ErroresBorradoEnvio.vb) lo
        // reconozca y enseñe su MENSAJE_REENVIO, que es este mismo texto. El de EnvioOrigen NO la lleva: Nesto enseñaría el de
        // EnvioNuevo, que no es la causa.
        internal const string MENSAJE_BORRAR_REENVIO_NUEVO = "Este envío no se puede borrar porque nació de la decisión de volver a enviar un envío devuelto. " +
            "Si no se va a reenviar, avise a Informática. (FK_EnviosAgenciaReenvios)";
        internal const string MENSAJE_BORRAR_REENVIO_ORIGEN = "Este envío no se puede borrar porque es un envío devuelto sobre el que ya se ha decidido qué hacer. " +
            "Avise a Informática.";

        internal static string MensajeBorradoConReenvio(string papel, EnviosAgencia origen = null)
        {
            switch (papel)
            {
                case PAPEL_REENVIO_NUEVO:
                    return MensajeBorrarReenvioNuevo(origen);
                case PAPEL_REENVIO_ORIGEN:
                    return MENSAJE_BORRAR_REENVIO_ORIGEN;
                default:
                    return null;
            }
        }

        /// <summary>
        /// 17/12/26: el reenvío pendiente no se borra, pero tiene una salida que no pasa por Informática: «Dar por cerrado» el envío
        /// original en Incidentados lo anula solo (DarPorCerrado → <see cref="ReenvioEntregadoPorLaAgencia"/>, novedad 1366). Solo se
        /// ofrece cuando ese camino existe: el original sigue incidentado (DarPorCerrado no admite otro estado) y no es del reparto propio
        /// (allí el cierre a mano no anula el reenvío porque los bultos han vuelto). Este texto NO lleva la clave de la FK: con ella, Nesto
        /// lo cambiaría por su texto fijo y se perdería el número del original. En los demás casos, el de siempre.
        /// </summary>
        internal static string MensajeBorrarReenvioNuevo(EnviosAgencia origen)
        {
            if (origen == null || origen.Estado != Constantes.Agencias.ESTADO_INCIDENTADO
                || Infraestructure.Agencias.RepartoPropio.CandadoFurgonetaEnvio.Aplica(origen))
            {
                return MENSAJE_BORRAR_REENVIO_NUEVO;
            }
            string pedido = origen.Pedido.HasValue ? $" (pedido {origen.Pedido})" : string.Empty;
            return $"Este envío no se puede borrar porque nació de la decisión de volver a enviar el envío {origen.Numero}{pedido}. " +
                $"Si ya no se va a reenviar, dé por cerrado el envío {origen.Numero} en «Incidentados» («Dar por cerrado», con el motivo): " +
                "al cerrarlo, este envío pendiente se anula solo.";
        }

        /// <summary>
        /// Incidencia 1191: si el envío está en EnviosAgenciaReenvios (NestoAPI#699, fuera del EDMX), como EnvioNuevo o como EnvioOrigen.
        /// Null si no está o si la tabla no existe. internal virtual para interceptarlo en los tests (db.Database no es fakeable).
        /// </summary>
        internal virtual async Task<string> LeerPapelEnReenvio(int id)
        {
            if (!ColumnasOpcionales.ExisteTabla(db, RepositorioReenviosEnvio.TABLA))
            {
                return null;
            }
            List<string> papeles = await db.Database.SqlQuery<string>(
                $"SELECT CASE WHEN EnvioNuevo = @p0 THEN '{PAPEL_REENVIO_NUEVO}' ELSE '{PAPEL_REENVIO_ORIGEN}' END " +
                $"FROM dbo.{RepositorioReenviosEnvio.TABLA} WHERE EnvioNuevo = @p0 OR EnvioOrigen = @p0", id).ToListAsync();
            return papeles.Contains(PAPEL_REENVIO_NUEVO) ? PAPEL_REENVIO_NUEVO : papeles.FirstOrDefault();
        }

        /// <summary>
        /// Novedad 1366: el envío original de un reenvío (decisión Reenviar con EnvioNuevo = <paramref name="id"/>). Null si no hay o no se
        /// puede leer. internal virtual para los tests.
        /// </summary>
        internal virtual async Task<EnviosAgencia> LeerOrigenDelReenvio(int id)
        {
            try
            {
                List<int> origenes = await db.Database.SqlQuery<int>(
                    $"SELECT EnvioOrigen FROM dbo.{RepositorioReenviosEnvio.TABLA} WHERE EnvioNuevo = @p0 AND Decision = @p1", id, DecisionesReenvio.REENVIAR)
                    .ToListAsync();
                return origenes == null || origenes.Count == 0 ? null : await db.EnviosAgencias.FindAsync(origenes[0]);
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        // internal virtual para interceptarlo en los tests (db.Database no es fakeable).
        internal virtual Task<int> BorrarHistoriaEnvio(int id)
        {
            return db.Database.ExecuteSqlCommandAsync(
                "DELETE FROM EnviosHistoria WHERE NumeroEnvio = @p0", id);
        }

        /// <summary>NestoAPI#595 (20/10/26): Correos Express (agencia 8) se quitó porque ya no se usa.</summary>
        internal const string MENSAJE_CORREOS_EXPRESS_RETIRADA = "Correos Express ya no se usa. Elija otra agencia.";

        [HttpPost]
        [Authorize]
        [Route("api/EnviosAgencias/CrearEtiquetaPendiente")]
        [ResponseType(typeof(EnvioAgenciaDTO))]
        public async Task<IHttpActionResult> CrearEtiquetaPendiente(CrearEtiquetaPendienteDTO request)
        {
            if (request == null)
            {
                return BadRequest("El request no puede ser nulo");
            }

            var pedido = await db.CabPedidoVtas
                .Include(p => p.LinPedidoVtas)
                .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == request.Pedido);

            if (pedido == null)
            {
                return NotFound();
            }

            bool yaExisteEtiquetaPendiente = await db.EnviosAgencias
                .AnyAsync(e => e.Empresa == request.Empresa && e.Pedido == request.Pedido && e.Estado < Constantes.Agencias.ESTADO_EN_CURSO);

            if (yaExisteEtiquetaPendiente)
            {
                return Conflict();
            }

            var direccion = await db.Clientes
                .Include(c => c.PersonasContactoClientes)
                .FirstOrDefaultAsync(c => c.Empresa == pedido.Empresa && c.Nº_Cliente == pedido.Nº_Cliente && c.Contacto == pedido.Contacto);

            if (direccion == null)
            {
                return BadRequest("No se encontró la dirección del contacto del pedido");
            }

            // NestoAPI#596: el CP de la ficha, canónico, para elegir agencia, validar y grabar.
            string codPostalFicha = CodigoPostalEnvio(direccion.CodPostal, direccion.Pais);

            // NestoAPI#494 (28/09/26): «Recoger producto» ya no fija GLS; la agencia la elige el comparador
            // igual que la de un envío, en el modo del retorno. Sin agencia con precio, GLS como siempre.
            if (request.Agencia <= 0)
            {
                request.Agencia = ElegirAgenciaPendiente(request, codPostalFicha,
                    request.CobrarReembolso ? request.ImporteReembolso ?? 0m : 0m);
            }

            // NestoAPI#595 (20/10/26): Correos Express ya no se usa; sin su perfil saldría una etiqueta sin servicio ni país.
            if (request.Agencia == Constantes.Agencias.AGENCIA_CORREOS_EXPRESS)
            {
                return BadRequest(MENSAJE_CORREOS_EXPRESS_RETIRADA);
            }

            // NestoAPI#204: validar combinación agencia + destino antes de crear la etiqueta.
            var errorAgencia = ValidarAgenciaCompatibleConDestino(
                request.Agencia, codPostalFicha, pedido, request.CobrarReembolso);
            if (errorAgencia != null)
            {
                return BadRequest(errorAgencia);
            }

            // Cobertura de tarifa: una agencia del comparador (GLS/Innovatrans) no puede tramitar una
            // zona en la que NO tiene tarifa (p.ej. GLS a Portugal). Mismo criterio que el comparador
            // de Nesto, para que los 3 clientes (Nesto, NestoApp, TiendasNuevaVision) se comporten igual.
            var errorCobertura = ValidarCoberturaTarifa(request.Agencia, codPostalFicha, request.Empresa);
            if (errorCobertura != null)
            {
                return BadRequest(errorCobertura);
            }

            var telefono = new Telefono(direccion.Teléfono);
            var correo = new CorreoCliente(direccion.PersonasContactoClientes);

            decimal reembolso;
            if (!request.CobrarReembolso)
            {
                reembolso = Constantes.Agencias.REEMBOLSO_NO_COBRAR;
            }
            else if (request.ImporteReembolso.HasValue)
            {
                reembolso = request.ImporteReembolso.Value;
            }
            else
            {
                // NestoAPI#365: antes aquí se ponía 0 siempre, así que la etiqueta de recogida de un
                // pedido en efectivo salía sin reembolso. Se calcula igual que en Agencias de Nesto
                // (GET PedidosVenta/ImporteReembolso) y que la comprobación del PUT del pedido: contra
                // reembolso solo si la forma de pago lo es, y por el total de las líneas con picking.
                reembolso = GestorEnviosAgencia.ImporteReembolso(pedido, pedido.LinPedidoVtas, ServicioPedidosVenta);
            }

            var codPostal = codPostalFicha;
            var defaultsAgencia = ObtenerDefaultsAgencia(request.Agencia, codPostal);

            // NestoAPI#310: red de seguridad — la casilla "Recoger producto" (Nesto/NestoApp) crea
            // esta etiqueta con Retorno > 0, pero el repartidor se entera por los comentarios de
            // ruta. Si el usuario no lo escribió, se añade aquí SIN pisar lo que hubiera.
            if (request.Retorno > 0)
            {
                pedido.Comentarios = AnadirAvisoRecogerProducto(pedido.Comentarios);
            }

            var envio = new EnviosAgencia
            {
                Empresa = request.Empresa,
                Pedido = request.Pedido,
                Cliente = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Agencia = request.Agencia,
                Estado = (short)Constantes.Agencias.ESTADO_PENDIENTE,
                Retorno = request.Retorno,
                Reembolso = reembolso,
                Fecha = DateTime.Today,
                FechaModificacion = DateTime.Now,
                Bultos = 0,
                Servicio = defaultsAgencia.Servicio,
                Horario = defaultsAgencia.Horario,
                Nombre = direccion.Nombre?.Trim() ?? "",
                Direccion = direccion.Dirección?.Trim() ?? "",
                CodPostal = codPostal,
                Poblacion = direccion.Población?.Trim() ?? "",
                Provincia = direccion.Provincia?.Trim() ?? "",
                Telefono = telefono.FijoUnico(),
                Movil = telefono.MovilUnico(),
                Email = correo.CorreoAgencia(),
                Atencion = direccion.Nombre?.Trim() ?? "",
                // NestoAPI#309: Observaciones es varchar(80); copiar Comentarios sin truncar
                // reventaba SaveChanges con DbEntityValidationException cuando eran más largos.
                Observaciones = TruncarObservaciones(pedido.Comentarios),
                FechaEntrega = pedido.Fecha,
                Pais = defaultsAgencia.Pais,
                Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")
            };

            // NestoAPI#874: la Dirección 2 del cliente (piso, local + rótulo…) en la dirección o en las observaciones.
            AplicarDireccion2(envio, direccion);

            // NestoAPI#546: servicio y horario salen de los defaults de la agencia, pero el retorno viene del
            // cliente (p. ej. «Recoger producto» con una agencia sin retornos, como Canteras).
            string errorCatalogo = CatalogoServiciosAgencias.Validar(envio);
            if (errorCatalogo != null)
            {
                return BadRequest(errorCatalogo);
            }

            // NestoAPI#778: el reembolso del reparto propio nace pagado.
            NestoAPI.Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.AplicarFechaPago(envio);
            db.EnviosAgencias.Add(envio);
            await db.SaveChangesAsync();

            var dto = new EnvioAgenciaDTO(envio);
            return Created(new Uri(Request.RequestUri, envio.Numero.ToString()), dto);
        }

        /// <summary>
        /// NestoAPI#874: la Dirección 2 de la ficha entra en la dirección del envío o, si no cabe, en sus observaciones
        /// (<see cref="DireccionEnvioCliente"/>). Si tampoco cabe, queda en ELMAH para ponerla a mano.
        /// </summary>
        private void AplicarDireccion2(EnviosAgencia envio, Cliente ficha)
        {
            DireccionEnvioCompuesta compuesta = DireccionEnvioCliente.DesdeFicha(db, ficha.Empresa, ficha.Nº_Cliente, ficha.Contacto,
                envio.Direccion, envio.Observaciones);
            envio.Direccion = compuesta.Direccion;
            envio.Observaciones = compuesta.Observaciones;
            if (compuesta.Aviso != null)
            {
                ElmahHelper.Log(new Exception($"[Dirección 2 #874] Etiqueta del pedido {envio.Pedido} (cliente {ficha.Nº_Cliente?.Trim()}/{ficha.Contacto?.Trim()}): {compuesta.Aviso}"));
            }
        }

        // NestoAPI#310: texto que se añade a los comentarios de ruta como red de seguridad
        internal const string AVISO_RECOGER_PRODUCTO = "Recoger producto";
        private const int LONGITUD_MAXIMA_OBSERVACIONES = 80; // EnviosAgencia.Observaciones es varchar(80)

        /// <summary>
        /// NestoAPI#310: añade "Recoger producto" a los comentarios de ruta si no lo contienen ya
        /// (case-insensitive). Solo añade al final, nunca pisa ni borra lo que hubiera.
        /// </summary>
        internal static string AnadirAvisoRecogerProducto(string comentarios)
        {
            if (comentarios != null && comentarios.IndexOf(AVISO_RECOGER_PRODUCTO, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return comentarios;
            }
            if (string.IsNullOrWhiteSpace(comentarios))
            {
                return AVISO_RECOGER_PRODUCTO;
            }
            string existente = comentarios.TrimEnd();
            string separador = existente.EndsWith(".") ? " " : ". ";
            return existente + separador + AVISO_RECOGER_PRODUCTO;
        }

        internal static string TruncarObservaciones(string comentarios)
        {
            if (comentarios == null || comentarios.Length <= LONGITUD_MAXIMA_OBSERVACIONES)
            {
                return comentarios;
            }
            return comentarios.Substring(0, LONGITUD_MAXIMA_OBSERVACIONES);
        }

        // NestoAPI#258 (Fase 3): las reglas de destino y los defaults por agencia viven en los
        // perfiles (PerfilesAgencias.cs). Registro SIN puerta: las reglas aplican también a
        // agencias en cuarentena (CEX, Sending), como hacían los switch que había aquí. Es puro
        // (sin BBDD), por eso se cachea estáticamente.
        private static readonly Infraestructure.Agencias.Perfiles.RegistroAgencias _perfilesAgencias =
            Infraestructure.Agencias.Perfiles.RegistroAgencias.PorReflexionSinPuerta();

        /// <summary>
        /// NestoAPI#204: rechazos por combinación agencia + destino (mensaje de error o null si es
        /// válida). La regla de cada agencia vive en su perfil (IPerfilConReglasDestino).
        /// </summary>
        private static string ValidarAgenciaCompatibleConDestino(int agencia, string codPostal, CabPedidoVta pedido, bool cobrarReembolso)
        {
            return (_perfilesAgencias.Perfil(agencia) as Infraestructure.Agencias.Perfiles.IPerfilConReglasDestino)?
                .ValidarDestino(codPostal, pedido, cobrarReembolso);
        }

        /// <summary>
        /// Requisito Innovatrans: una agencia gestionada por el comparador (GLS/Innovatrans) NO puede
        /// crear una etiqueta para una zona en la que no tiene tarifa portada (p.ej. GLS a Portugal,
        /// que solo cubre Provincial/Peninsular/Baleares). Devuelve el mensaje de error o null si la
        /// combinación es válida. Las agencias FUERA del comparador (Canteras manual, CEX/Sending en
        /// cuarentena, OnTime) tienen su propia lógica y NO se validan aquí.
        /// </summary>
        private string ValidarCoberturaTarifa(int agencia, string codPostal, string empresa)
        {
            bool esAgenciaComparador = new RegistroTarifas().Todas().Any(t => t.AgenciaId == agencia);
            if (!esAgenciaComparador)
            {
                return null;
            }

            // NestoAPI#493: agencias de alta, sombras fuera de la elección y freno por zonas (CTT).
            var comparador = ComparadorAgenciasFactory.ParaSeleccion(db);

            // peso/reembolso 0: la cobertura depende solo de que la zona tenga tramos en la tarifa.
            if (comparador.CosteDeAgencia(empresa, codPostal, 0m, 0m, agencia) == null)
            {
                return $"La agencia seleccionada no tiene tarifa para la zona del destino (CP {codPostal}). No se puede crear la etiqueta.";
            }
            return null;
        }

        /// <summary>
        /// NestoAPI#494: la etiqueta se crea al hacer el pedido, sin bultos ni peso: se compara con un peso
        /// nominal (el primer tramo), que es lo que pesan casi todas las recogidas.
        /// </summary>
        internal const decimal PESO_NOMINAL_PENDIENTE = 1m;

        internal static ModoComparacionAgencia ModoSegunRetorno(short retorno)
            => retorno == Infraestructure.Agencias.CTT.AgenciaRemotaCTT.RETORNO_RECOGIDA_EN_ORIGEN ? ModoComparacionAgencia.Retorno
                : retorno > 0 ? ModoComparacionAgencia.EnvioYRetorno
                : ModoComparacionAgencia.Envio;

        /// <summary>Comparador por el que se elige la agencia de una etiqueta pendiente (sustituible en tests).</summary>
        internal Func<ComparadorAgencias> ComparadorParaPendientes { get; set; }

        internal int ElegirAgenciaPendiente(CrearEtiquetaPendienteDTO request, string codPostal, decimal reembolso)
        {
            try
            {
                ComparadorAgencias comparador = ComparadorParaPendientes?.Invoke() ?? ComparadorAgenciasFactory.ParaSeleccion(db);
                OpcionEnvioAgencia mejor = comparador.MasEconomica(request.Empresa, codPostal, PESO_NOMINAL_PENDIENTE,
                    reembolso, "ES", ModoSegunRetorno(request.Retorno));
                if (mejor != null)
                {
                    return mejor.AgenciaId;
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"Etiqueta pendiente del pedido {request.Pedido}: el comparador falló, se usa GLS. {ex.Message}", ex));
            }
            return Constantes.Agencias.AGENCIA_GLS;
        }

        /// <summary>Defaults de envío de la agencia (su perfil) o el genérico si no tiene.</summary>
        private static (short Servicio, short Horario, int Pais) ObtenerDefaultsAgencia(int agencia, string codPostal)
        {
            return (_perfilesAgencias.Perfil(agencia) as Infraestructure.Agencias.Perfiles.IPerfilConDefaultsEnvio)?
                .DefaultsEnvio(codPostal) ?? (Servicio: 0, Horario: 0, Pais: 1);
        }

        [HttpPut]
        [Authorize]
        [Route("api/EnviosAgencias/ActualizarDireccionEtiqueta/{id}")]
        public async Task<IHttpActionResult> ActualizarDireccionEtiqueta(int id, ActualizarDireccionEtiquetaDTO request)
        {
            if (request == null)
            {
                return BadRequest("El request no puede ser nulo");
            }

            var envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return BadRequest("Solo se puede actualizar la dirección de etiquetas pendientes");
            }

            var direccion = await db.Clientes
                .Include(c => c.PersonasContactoClientes)
                .FirstOrDefaultAsync(c => c.Empresa == request.Empresa && c.Nº_Cliente == request.Cliente && c.Contacto == request.Contacto);

            if (direccion == null)
            {
                return BadRequest("No se encontró la dirección del contacto");
            }

            var telefono = new Telefono(direccion.Teléfono);
            var correo = new CorreoCliente(direccion.PersonasContactoClientes);

            envio.Contacto = request.Contacto;
            envio.Nombre = direccion.Nombre?.Trim() ?? "";
            envio.Direccion = direccion.Dirección?.Trim() ?? "";
            envio.CodPostal = CodigoPostalEnvio(direccion.CodPostal, direccion.Pais); // NestoAPI#596
            envio.Poblacion = direccion.Población?.Trim() ?? "";
            envio.Provincia = direccion.Provincia?.Trim() ?? "";
            envio.Telefono = telefono.FijoUnico();
            envio.Movil = telefono.MovilUnico();
            envio.Email = correo.CorreoAgencia();
            envio.Atencion = direccion.Nombre?.Trim() ?? "";
            AplicarDireccion2(envio, direccion); // NestoAPI#874
            envio.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            envio.FechaModificacion = DateTime.Now;

            await db.SaveChangesAsync();

            return Ok(new EnvioAgenciaDTO(envio));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool EnviosAgenciaExists(int id)
        {
            return db.EnviosAgencias.Count(e => e.Numero == id) > 0;
        }

        // Anónimo a propósito (Issue #189): se llama desde navegador con CORS abierto (página
        // externa de entrega/seguimiento), sin sesión de NestoAPI.
        [AllowAnonymous]
        [HttpPost]
        [EnableCors(origins: "*", headers: "*", methods: "*", SupportsCredentials = true)]
        [Route("api/EnviosAgencias/EnviarCorreoEntregaAgencia")]
        public async Task EnviarCorreoEntregaAgencia(EnviosAgencia envio)
        {
            GestorEnviosAgencia gestor = new GestorEnviosAgencia
            {
                // NestoAPI#494: para adjuntar la etiqueta PDF de una recogida en origen de CTT
                CrearAgenciaRemota = fabricaAgenciasRemotas.Crear
            };

            await gestor.EnviarCorreoEntregaAgencia(envio);
        }

        /// <summary>
        /// Obtiene el último envío de un cliente con información de seguimiento.
        /// Issue #70 - Para TiendasNuevaVision
        /// </summary>
        /// <param name="empresa">Código de empresa</param>
        /// <param name="cliente">Código de cliente</param>
        /// <returns>Información del último envío con URL de seguimiento</returns>
        [HttpGet]
        [Authorize]
        [Route("api/EnviosAgencias/UltimoEnvioCliente")]
        [ResponseType(typeof(UltimoEnvioClienteDTO))]
        public async Task<IHttpActionResult> GetUltimoEnvioCliente(string empresa, string cliente)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // 19/11/26: datos personales de otros clientes
            }
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Los parámetros empresa y cliente son obligatorios");
            }

            // Validación de seguridad según tipo de usuario
            var identity = User.Identity as ClaimsIdentity;
            var validacion = ValidadorAccesoCliente.ValidarAcceso(identity, cliente);
            if (!validacion.Autorizado)
            {
                return Unauthorized();
            }

            var ultimoEnvio = await db.EnviosAgencias
                .Where(e => e.Empresa == empresa &&
                            e.Cliente == cliente &&
                            e.CodigoBarras != null &&
                            e.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
                .OrderByDescending(e => e.Fecha)
                .ThenByDescending(e => e.Numero)
                .Include(e => e.AgenciasTransporte)
                .Select(e => new UltimoEnvioClienteDTO
                {
                    Pedido = e.Pedido ?? 0,
                    Fecha = e.Fecha,
                    FechaEntrega = e.FechaEntrega,
                    AgenciaId = e.Agencia,
                    AgenciaNombre = e.AgenciasTransporte.Nombre,
                    AgenciaIdentificador = e.AgenciasTransporte.Identificador,
                    NumeroSeguimiento = e.CodigoBarras,
                    CodigoPostal = e.CodPostal,
                    Cliente = e.Cliente,
                    Estado = e.Estado,
                    Bultos = e.Bultos,
                    Observaciones = e.Observaciones
                })
                .FirstOrDefaultAsync();

            if (ultimoEnvio == null)
            {
                return NotFound();
            }

            return Ok(ultimoEnvio);
        }

    }
}