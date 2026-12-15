using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.ChequesRegalo;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.Pagos.Aplazame;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Ganavisiones;
using NestoAPI.Models.Pagos;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using System.Web.Http.Results;

using NestoAPI.Infraestructure.Clientes.Demostracion;
namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#436: el carrito de TiendasNuevaVision. Un cliente final, autenticado con el JWT de
    /// la app, crea su propio pedido sin que intervenga nadie.
    ///
    /// <para><b>La regla que ordena el diseño: el cliente dice qué y cuánto; todo lo demás lo
    /// decide el servidor.</b> Y "lo decide el servidor" significa ignorar esos campos si vienen
    /// en la petición, no confiar en que la app los mande bien: un cliente que manipule la
    /// petición no puede cambiar su precio, su descuento ni sus portes. Por eso
    /// <see cref="PedidoClienteRequest"/> ni siquiera los tiene.</para>
    ///
    /// <para>Lo que distingue a este controller no es exigir un usuario determinado, sino el
    /// <b>canal</b> desde el que llega la petición: el claim <c>cliente</c> del JWT que emite
    /// <c>AuthController.CrearJWTAsync</c>. Las reglas de acceso son las que ya estaban escritas y
    /// en producción en <see cref="ValidadorAccesoCliente"/>.</para>
    ///
    /// <para><b>TNV#68: con tarjeta se cobra ANTES de crear el pedido.</b> Nació al revés (crear
    /// y luego cobrar), y el 07/09/26 el cliente 25299 canceló el pago en Redsys y el pedido
    /// 925607 se creó igualmente: un pedido fantasma que hubo que borrar a mano y que él veía en
    /// «Mis pedidos». Ahora la app cobra el carrito (<c>POST Cliente/Carrito/Pago</c>), lo
    /// autentica por EMV 3DS 2 y solo pide crear el pedido si el banco autorizó, mandando el
    /// cobro en <see cref="PedidoClienteRequest.IdPagoCarrito"/>. Si el pedido no se puede crear,
    /// el dinero se devuelve.</para>
    ///
    /// <para>Sin tarjeta (recibo, transferencia) el pedido se crea sin más, que es lo de siempre.
    /// Y el camino antiguo —crear y cobrar después— sigue vivo para las versiones de la app ya
    /// instaladas: al crearse con plazos de pago PRE, el picking retiene el pedido hasta que los
    /// prepagos cubren el total (ver PedidoPicking.RetenidoPorPrepago), así que no sale sin
    /// pagar; lo que deja son pedidos fantasma, que es justo lo que quita el orden nuevo.</para>
    /// </summary>
    [Authorize]
    [RoutePrefix("api/Pedidos")]
    public class PedidosClienteController : ApiController
    {
        /// <summary>TNV#66: cuántos días de pedidos ve el cliente en la app si no pide otra cosa.</summary>
        internal const int DIAS_DE_PEDIDOS_POR_DEFECTO = 60;

        /// <summary>Tope para que nadie se traiga el histórico entero en una llamada.</summary>
        internal const int MAXIMO_DIAS_DE_PEDIDOS = 365;

        /// <summary>
        /// TNV#68: interruptor del orden nuevo (cobrar y luego crear). Nace ENCENDIDO, porque el
        /// orden nuevo es el correcto; existe para poder volver al antiguo desde el Web.config sin
        /// esperar a que Google apruebe una versión de la app, que es lo único que no podríamos
        /// hacer deprisa si algo saliera mal en el cobro.
        /// </summary>
        internal const string CLAVE_COBRAR_CARRITO_ANTES = "Pagos:CobrarCarritoAntesDelPedido";

        /// <summary>Encendido salvo que el Web.config diga expresamente "false".</summary>
        internal static bool CobrarCarritoAntesDelPedido =>
            !string.Equals(System.Configuration.ConfigurationManager.AppSettings[CLAVE_COBRAR_CARRITO_ANTES]?.Trim(),
                "false", StringComparison.OrdinalIgnoreCase);

        private readonly NVEntities db;
        private readonly IServicioPagos servicioPagos;

        // OJO con los constructores: los controllers se resuelven por el contenedor
        // (AddControllersAsServices), que elige el que puede construir entero. NVEntities no está
        // registrado, asi que el unico resoluble es este; el otro es para los tests.
        public PedidosClienteController()
            : this(new NVEntities(), new ServicioPagos(new RedsysService(), new ContabilidadService(), new LectorParametrosUsuario()))
        {
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
        }

        // Para poder hacer tests sobre el controlador
        public PedidosClienteController(NVEntities db, IServicioPagos servicioPagos)
        {
            this.db = db;
            this.servicioPagos = servicioPagos;
        }

        // POST: api/Pedidos/Cliente
        [HttpPost]
        [Route("Cliente")]
        [ResponseType(typeof(PedidoClienteResponse))]
        public async Task<IHttpActionResult> PostPedidoCliente(PedidoClienteRequest peticion)
        {
            // NestoAPI#728 (TNV#97): Apple Pay / Google Pay / Bizum / tarjeta, si la app lo fija. Sin él, como siempre.
            string metodoPago = null;
            if (peticion != null && !peticion.IdPagoCarrito.HasValue)
            {
                string metodoNoValido = MetodoPagoApp.Validar(peticion, out metodoPago);
                if (metodoNoValido != null)
                {
                    return BadRequest(metodoNoValido);
                }
            }

            // NestoAPI#446: quien hace pedidos sin ver los precios no elige cómo paga (la pasarela
            // enseñaría el importe): se ignora lo que pida y se resuelve la forma habitual.
            bool sinPrecios = PoliticaPreciosOcultos.OcultaImportes(User?.Identity);
            if (sinPrecios)
            {
                if (peticion.IdPagoCarrito.HasValue)
                {
                    // No debería llegar aquí (a este usuario no se le arranca el cobro del
                    // carrito), y si llega no se le crea el pedido con una tarjeta que su política
                    // no permite. El cobro, si existiera, lo recoge el job de cobros huérfanos.
                    return BadRequest("Tu pedido se paga con tu forma de pago habitual, no con tarjeta.");
                }
                PoliticaPreciosOcultos.ForzarFormaDePagoHabitual(peticion);
            }

            // TNV#68: si viene el cobro del carrito, se paga con tarjeta guardada y punto. Lo
            // decide el servidor y no la petición, para que un cuerpo mal montado no acabe
            // creando un pedido a crédito con un cobro con tarjeta ya hecho.
            // NestoAPI#663: salvo que el cobro sea de Aplázame: entonces el pedido va TRN / PRE, como los
            // de PrestaShop pagados con Aplázame, y no hay tarjeta ninguna. Lo dice el TIPO del cobro
            // guardado, no la petición; que el cobro sea de este cliente y esté aprobado lo comprueba
            // después ReservarCobroCarrito, igual que con Redsys.
            ProveedorCobroCarrito proveedorCobro = null;
            if (peticion.IdPagoCarrito.HasValue)
            {
                proveedorCobro = await ProveedorDelCobro(peticion.IdPagoCarrito.Value).ConfigureAwait(false);
                if (proveedorCobro == ProveedorCobroCarrito.Aplazame)
                {
                    peticion.PagarConTarjeta = false;
                    peticion.PagarConTarjetaGuardada = false;
                    peticion.TarjetaId = null;
                }
                else
                {
                    peticion.PagarConTarjetaGuardada = true;
                }
            }

            PedidoPreparado preparado = await PrepararPedido(peticion, proveedorCobro).ConfigureAwait(false);
            if (preparado.Error != null)
            {
                return preparado.Error;
            }
            // NestoAPI#593 (TNV): un cheque que no se puede usar no llega ni al cobro
            if (preparado.ChequeRegalo?.Error != null)
            {
                throw preparado.ChequeRegalo.Error;
            }
            // NestoAPI#614 (TNV#82): un cupón que no se puede usar, tampoco (400 con su código CUPON_* y, en el mínimo, lo que falta)
            if (preparado.Cupon?.Error != null)
            {
                throw preparado.Cupon.Error;
            }

            // Cuenta de demostración (revisión de Apple, 15/12/26): preparado y validado como siempre (sin escribir nada) y se corta AQUÍ,
            // antes de cobrar y de PostPedidoVenta: ni pedido, ni correo, ni origen push, ni cupón o cheque gastado, ni pasarela.
            if (CuentaDemostracion.EsTokenDemostracion(User))
            {
                return Ok(await RespuestaPedidoDemostracion(peticion, preparado, sinPrecios).ConfigureAwait(false));
            }

            // NestoAPI#178/#181: el pedido lo hace el CLIENTE con su tarjeta guardada, así que es
            // un CIT sobre credencial en fichero y hay que autenticarlo. Se crea el pedido y el
            // pago se confirma con la tarjeta ya cargada, sin volver a teclearla, por EMV 3DS 2
            // (frictionless cuando el emisor no exige reto). Aquí NO se cobra por MIT: hacerlo
            // sería clasificar mal la operación, saltarse la SCA y renunciar al traslado de
            // responsabilidad. El MIT que el banco activó el 07/09/26 es para la cartera de
            // aplazados y periódicos (#181), que cobrará desde el motor de remesa, no desde aquí.
            // TNV#68: cuando el cobro ya está hecho (IdPagoCarrito), la tarjeta solo sirve para
            // contarle al cliente en qué tarjeta se le ha cobrado. No se le puede rechazar el
            // pedido por ella: el dinero ya está cobrado y rechazarlo dejaría un cobro sin pedido.
            bool yaSeHaCobrado = peticion.IdPagoCarrito.HasValue;
            TarjetaCliente tarjetaParaLaPasarela = null;
            if (peticion.PagarConTarjetaGuardada)
            {
                if (!peticion.TarjetaId.HasValue)
                {
                    if (!yaSeHaCobrado)
                    {
                        return BadRequest("Falta la tarjeta con la que pagar (TarjetaId)");
                    }
                }
                else
                {
                    tarjetaParaLaPasarela = servicioPagos.TarjetaGuardadaDe(
                        preparado.Pedido.empresa, preparado.Pedido.cliente, peticion.TarjetaId.Value);
                    if (tarjetaParaLaPasarela == null && !yaSeHaCobrado)
                    {
                        return BadRequest("No encontramos esa tarjeta guardada. Elige otra forma de pago.");
                    }
                }
            }

            // TNV#68: el cobro del carrito se toma ANTES de crear nada. Aquí se decide si este
            // pedido llega a existir: si el cobro no está autorizado, no es de este cliente, ya se
            // usó o no cuadra con el importe, no se crea el pedido (que es exactamente lo que
            // faltaba el día del 925607).
            ReservaCobroCarrito cobroCarrito = null;
            if (peticion.IdPagoCarrito.HasValue)
            {
                cobroCarrito = await servicioPagos.ReservarCobroCarrito(
                    peticion.IdPagoCarrito.Value, preparado.Pedido.empresa, preparado.Pedido.cliente)
                    .ConfigureAwait(false);
                if (!cobroCarrito.Valido)
                {
                    return BadRequest(cobroCarrito.Motivo);
                }

                // El mismo cálculo con el que se cobró. Si no da lo mismo, algo ha cambiado entre
                // el pago y ahora (un precio, el stock que decide los portes) y no se crea el
                // pedido: se devuelve el dinero y que lo vuelva a intentar viendo el importe nuevo.
                decimal totalAhora = (await CalcularTotalDelCarrito(preparado).ConfigureAwait(false)).Total;
                if (totalAhora != cobroCarrito.Importe)
                {
                    _ = await DevolverCobroDelCarrito(cobroCarrito,
                        $"el pedido vale ahora {totalAhora:N2} EUR y se cobraron {cobroCarrito.Importe:N2} EUR")
                        .ConfigureAwait(false);
                    return BadRequest("El importe del pedido ha cambiado desde que lo pagaste, así que no lo hemos " +
                        "creado y te hemos devuelto el pago. Vuelve a entrar en el carrito para verlo y confirmarlo otra vez.");
                }
            }

            // Se crea por el camino de siempre, que es el que añade los portes, valida ofertas y
            // descuentos, manda el correo y guarda.
            PedidosVentaController controllerPedidos = CrearControllerPedidos();

            IHttpActionResult resultado;
            try
            {
                resultado = await controllerPedidos.PostPedidoVenta(preparado.Pedido).ConfigureAwait(false);
            }
            catch (PedidoValidacionException ex)
            {
                // El pedido no se ha creado. Que un pedido se quede esperando aprobación sin
                // decir nada es peor que un error: el cliente se entera de por qué.
                return await NoSeHaCreado(cobroCarrito, MotivoParaElCliente(ex)).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (CarritoChequesRegalo.EsErrorDelCheque(ex))
            {
                // NestoAPI#593 (TNV): PostPedidoVenta vuelve a comprobar el cheque al guardar (y lo reserva): si otro
                // pedido lo ha cogido a la vez, aquí llega CHEQUE_REGALO_YA_USADO
                return await NoSeHaCreadoPorElCheque(cobroCarrito, ex).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (CarritoCupones.EsErrorDelCupon(ex))
            {
                // NestoAPI#614 (TNV#82): PostPedidoVenta vuelve a comprobar el cupón al guardar (y lo marca Usado): si otro pedido
                // lo ha cogido a la vez, CUPON_YA_USADO. Sale con su código; si estaba cobrado, el dinero vuelve.
                return await NoSeHaCreadoPorElCupon(cobroCarrito, ex).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                return await NoSeHaCreado(cobroCarrito, ex.Message).ConfigureAwait(false);
            }

            if (!(resultado is CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO>))
            {
                // BadRequest, Conflict... lo que haya respondido el endpoint de siempre. Si el
                // dinero ya estaba cobrado vuelve: cobrado y sin pedido no se queda nada.
                if (cobroCarrito != null)
                {
                    _ = await DevolverCobroDelCarrito(cobroCarrito, "el pedido no se ha llegado a crear")
                        .ConfigureAwait(false);
                }
                return resultado;
            }

            PedidoClienteResponse respuesta = ConstruirRespuesta(
                preparado.Pedido, preparado.FormaPago, preparado.PlazosPago, yaCobrado: cobroCarrito != null);

            if (preparado.ChequeRegalo?.Aplicado == true)
            {
                respuesta.Avisos.Add(CarritoChequesRegalo.MensajeAplicado(preparado.ChequeRegalo.Importe));
            }
            // NestoAPI#614 (TNV#82): el cupón, ya Usado en este pedido
            if (preparado.Cupon?.Aplicado == true)
            {
                respuesta.Cupon = preparado.Cupon.ParaElCarrito();
                respuesta.Avisos.Add(CarritoCupones.MensajeAplicado(preparado.Cupon.Importe));
            }

            if (sinPrecios)
            {
                // El pedido se ha creado con sus precios reales; a este usuario no se le cuentan
                PoliticaPreciosOcultos.OcultarImportes(respuesta);
            }

            if (cobroCarrito != null)
            {
                await AplicarCobroDelCarrito(cobroCarrito, respuesta, tarjetaParaLaPasarela).ConfigureAwait(false);
            }
            else if (respuesta.RequierePago)
            {
                await ArrancarPago(respuesta, preparado, tarjetaParaLaPasarela, metodoPago).ConfigureAwait(false);
            }

            // NestoAPI#444: el cliente recibe su confirmación (hasta hoy no recibía nada). Va después
            // del cobro para decirle la situación real del pago, y en segundo plano.
            CorreoConfirmacionPedidoCliente.Encolar(
                CorreoConfirmacionPedidoCliente.Preparar(respuesta, preparado.Correo, sinPrecios), EncolarCorreoCliente);

            // NestoAPI#709 (TNV#95): la push con la que se abrió la app, si la hubo. Best-effort: nunca lanza.
            _ = await RegistroOrigenPushPedido.Registrar(RepositorioOrigenPush, peticion,
                respuesta.Empresa ?? preparado.Pedido.empresa, respuesta.Numero, DateTime.Now).ConfigureAwait(false);

            return Ok(respuesta);
        }

        /// <summary>
        /// Cuenta de demostración: la respuesta de siempre del pedido preparado (con sus portes, calculados como en el carrito y sin grabar),
        /// con el número de ejemplo y sin pago. Si se pidió pagar con tarjeta o Aplázame, se dice que la demo no cobra.
        /// </summary>
        private async Task<PedidoClienteResponse> RespuestaPedidoDemostracion(PedidoClienteRequest peticion, PedidoPreparado preparado, bool sinPrecios)
        {
            _ = await CalcularTotalDelCarrito(preparado).ConfigureAwait(false);
            return ConstruirRespuestaDemostracion(peticion, preparado.Pedido, preparado.FormaPago, preparado.PlazosPago, sinPrecios);
        }

        /// <summary>Cuenta de demostración: la respuesta del pedido ya calculado (pura, para los tests).</summary>
        internal static PedidoClienteResponse ConstruirRespuestaDemostracion(PedidoClienteRequest peticion, PedidoVentaDTO pedido, string formaPago,
            string plazosPago, bool sinPrecios)
        {
            PedidoClienteResponse respuesta = ConstruirRespuesta(pedido, formaPago, plazosPago, yaCobrado: true);
            respuesta.Numero = EjemplosCuentaDemostracion.NUMERO_PEDIDO_EJEMPLO;
            respuesta.RequierePago = false;
            if (ReglaCuentaDemostracion.PideCobro(peticion, PoliticaPagoCanal.SeCobraEnElMomento(formaPago, plazosPago)))
            {
                respuesta.Avisos.Add(CuentaDemostracion.MENSAJE_NO_SE_COBRA);
            }
            respuesta.Avisos.Add(EjemplosCuentaDemostracion.AVISO_PEDIDO_NO_GUARDADO);
            if (sinPrecios)
            {
                PoliticaPreciosOcultos.OcultarImportes(respuesta);
            }
            return respuesta;
        }

        /// <summary>NestoAPI#709: dónde se guarda y se lee el origen push de los pedidos. Para tests.</summary>
        internal IRepositorioOrigenPushPedidos RepositorioOrigenPush { get; set; } = new RepositorioOrigenPushPedidosSql();

        /// <summary>NestoAPI#709: hoy (para la ventana por defecto del informe). Para tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>
        /// NestoAPI#709 (TNV#95): ¿venden las push? Por semana (de lunes a domingo), los pedidos de la app y su base imponible por tipo
        /// y campaña de la push con la que se abrió la app (tabla PedidosOrigenPush), frente a los pedidos de la app sin push; y los
        /// totales del periodo. Sin <paramref name="desde"/>, las últimas 12 semanas; sin <paramref name="hasta"/>, hasta hoy incluido.
        /// Sin la tabla, todos los pedidos salen sin push. Solo Dirección e Informática.
        /// GET api/PedidosCliente/OrigenPush/Informe?desde=2026-11-01&amp;hasta=2026-11-30
        /// </summary>
        [HttpGet]
        [Route("~/api/PedidosCliente/OrigenPush/Informe")]
        [ResponseType(typeof(InformeOrigenPushDTO))]
        public async Task<IHttpActionResult> GetInformeOrigenPush(DateTime? desde = null, DateTime? hasta = null)
        {
            if (User == null || !(User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) || User.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA)))
            {
                return StatusCode(System.Net.HttpStatusCode.Forbidden);
            }
            DateTime hoy = Hoy().Date;
            DateTime inicio = (desde ?? InformeOrigenPushPedidos.LunesDe(hoy).AddDays(-7 * (InformeOrigenPushPedidos.SEMANAS_POR_DEFECTO - 1))).Date;
            DateTime fin = (hasta?.Date ?? hoy).AddDays(1); // exclusivo
            if (fin <= inicio)
            {
                return BadRequest("La fecha «hasta» no puede ser anterior a «desde».");
            }
            List<FilaPedidoAppOrigenPush> filas = await RepositorioOrigenPush.LeerPedidosApp(inicio, fin).ConfigureAwait(false);
            return Ok(InformeOrigenPushPedidos.Calcular(filas, inicio, fin));
        }

        /// <summary>NestoAPI#444: cómo se encola el correo al cliente (Hangfire); sustituible en tests.</summary>
        internal Action<CorreoConfirmacionPedidoDTO> EncolarCorreoCliente { get; set; }

        /// <summary>
        /// NestoAPI#593 (TNV): el canje del cheque regalo, el MISMO servicio que usa POST/PUT de api/PedidosVenta (se le
        /// pasa al controller de pedidos en <see cref="CrearControllerPedidos"/>, así que las campañas se leen una vez
        /// por petición). Sustituible en tests.
        /// </summary>
        private IServicioCanjeChequesRegalo servicioCanje;
        internal IServicioCanjeChequesRegalo ServicioCanje
        {
            get => servicioCanje ?? (servicioCanje = new ServicioCanjeChequesRegalo(new RepositorioCanjeChequesRegalo(db)));
            set => servicioCanje = value;
        }

        /// <summary>
        /// NestoAPI#593 (TNV): los productos de cheque regalo de las campañas (activas o no). Si no se pueden leer, la
        /// línea se trata como un producto más y el pedido no sale (sin precio, o lo rechaza PostPedidoVenta).
        /// </summary>
        internal async Task<List<string>> LeerProductosCheque(PedidoClienteRequest peticion)
        {
            if (peticion?.Lineas == null || !peticion.Lineas.Any(l => !string.IsNullOrWhiteSpace(l?.Producto)))
            {
                return new List<string>();
            }
            try
            {
                return await ServicioCanje.ProductosCheque().ConfigureAwait(false) ?? new List<string>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[Cheque regalo #593] No se pudieron leer las campañas: {ex.Message}");
                return new List<string>();
            }
        }

        /// <summary>
        /// NestoAPI#593 (TNV): el pedido no se ha creado por el cheque regalo. Si se había cobrado por adelantado, el
        /// dinero vuelve, y el error sale con su código CHEQUE_REGALO_* y sus detalles (GlobalExceptionFilter:
        /// <c>{"error":{"code","message","details"}}</c>) para que la app sepa, por ejemplo, cuánto falta para el mínimo.
        /// </summary>
        private async Task<IHttpActionResult> NoSeHaCreadoPorElCheque(ReservaCobroCarrito cobroCarrito, NestoBusinessException ex)
        {
            NestoBusinessException paraLaClienta = CarritoChequesRegalo.ParaLaClienta(ex);
            if (cobroCarrito == null)
            {
                throw paraLaClienta;
            }
            bool devuelto = await DevolverCobroDelCarrito(cobroCarrito, "el pedido no se ha podido crear (cheque regalo)")
                .ConfigureAwait(false);
            throw new NestoBusinessException(paraLaClienta.Message + (devuelto
                ? " No te hemos cobrado nada: el pago se ha devuelto."
                : " El pago se te devolverá; si en unos días no lo ves, llámanos."), ex.Context, ex);
        }

        /// <summary>NestoAPI#614 (TNV#82): como el cheque: el error sale con su código CUPON_* y, si se había cobrado, el dinero vuelve.</summary>
        private async Task<IHttpActionResult> NoSeHaCreadoPorElCupon(ReservaCobroCarrito cobroCarrito, NestoBusinessException ex)
        {
            if (cobroCarrito == null)
            {
                throw ex;
            }
            bool devuelto = await DevolverCobroDelCarrito(cobroCarrito, "el pedido no se ha podido crear (cupón)").ConfigureAwait(false);
            throw new NestoBusinessException(ex.Message + (devuelto
                ? " No le hemos cobrado nada: el pago se ha devuelto."
                : " El pago se le devolverá; si en unos días no lo ve, llámenos."), ex.Context, ex);
        }

        /// <summary>NestoAPI#614 (TNV#82): el uso del cupón, el MISMO servicio que POST/PUT de api/PedidosVenta. Sustituible en tests.</summary>
        private IServicioCanjeCupones servicioCupones;
        internal IServicioCanjeCupones ServicioCupones
        {
            // NestoAPI#696: con los productos de cheque regalo, para que el carrito no aplique el cupón si ya lleva el cheque (no son acumulables)
            get => servicioCupones ?? (servicioCupones = new ServicioCanjeCupones(new RepositorioCupones(db), productosCheque: () => ServicioCanje.ProductosCheque()));
            set => servicioCupones = value;
        }

        /// <summary>
        /// TNV#68: el pedido no se ha creado. Si se había cobrado por adelantado, el dinero vuelve
        /// antes de contestar: un cobro sin pedido no puede esperar a que alguien lo vea.
        /// </summary>
        private async Task<IHttpActionResult> NoSeHaCreado(ReservaCobroCarrito cobroCarrito, string motivo)
        {
            if (cobroCarrito == null)
            {
                return BadRequest(motivo);
            }

            bool devuelto = await DevolverCobroDelCarrito(cobroCarrito, "el pedido no se ha podido crear")
                .ConfigureAwait(false);

            return BadRequest(devuelto
                ? motivo + " No te hemos cobrado nada: el pago se ha devuelto."
                : motivo + " El pago se te devolverá; si en unos días no lo ves, llámanos.");
        }

        /// <summary>
        /// TNV#68: devuelve el cobro del carrito cuando el pedido no llega a existir. Que la
        /// devolución falle no puede tumbar la respuesta al cliente (el pedido no se ha creado
        /// igualmente), pero sí tiene que dejar rastro: eso lo hace ServicioPagos.DevolverCobro.
        /// </summary>
        private async Task<bool> DevolverCobroDelCarrito(ReservaCobroCarrito cobro, string motivo)
        {
            try
            {
                return await servicioPagos.DevolverCobro(cobro.IdPago, motivo).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Pedido app] No se ha podido devolver el cobro {cobro.NumeroOrden} " +
                    $"({cobro.Importe:N2} EUR) despues de que {motivo}: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>
        /// TNV#68: el pedido ya existe y el dinero ya estaba cobrado. Solo queda enlazarlos, que
        /// es lo que apunta el Prepago y saca al pedido de la retención por prepago del picking.
        ///
        /// <para>Si esto fallara, el pedido se queda creado y retenido: no se sirve sin cobrar
        /// (que es lo que hay que proteger), pero tampoco sale, así que el aviso a ELMAH es de los
        /// que hay que mirar el mismo día.</para>
        /// </summary>
        private async Task AplicarCobroDelCarrito(ReservaCobroCarrito cobro, PedidoClienteResponse respuesta,
            TarjetaCliente tarjeta)
        {
            string diferencia = DiferenciaCobroPedido(cobro.Importe, respuesta.Total, respuesta.Numero, cobro.NumeroOrden);
            if (diferencia != null)
            {
                // No debería pasar (el importe se comprueba antes de crear), pero si pasa hay que
                // enterarse hoy: el pedido habría salido cobrado de menos o de más.
                ElmahHelper.Log(new Exception(diferencia));
            }

            try
            {
                await servicioPagos.AplicarCobroAlPedido(cobro.IdPago, respuesta.Numero).ConfigureAwait(false);
                respuesta.Pagado = true;
                respuesta.TarjetaUltimosDigitos = tarjeta?.UltimosDigitos;
                respuesta.TarjetaDescripcion = tarjeta?.Descripcion;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Pedido app] Cobrados {cobro.Importe:N2} EUR (orden {cobro.NumeroOrden}) y creado el pedido " +
                    $"{respuesta.Numero}, pero NO se ha podido apuntar el prepago: el pedido se queda retenido " +
                    $"hasta que se apunte a mano. {ex.Message}", ex));
                respuesta.Avisos.Add("Hemos cobrado tu pedido, pero el cobro tardará un poco en reflejarse. " +
                    "Si en un rato sigue como pendiente de pago, llámanos y lo miramos.");
            }
        }

        /// <summary>
        /// El controller de pedidos de siempre, cableado para que actúe como si hubiera atendido
        /// él la petición (mismo principal, misma request, misma configuración).
        ///
        /// <para>Sin using al consumirlo: comparte el DbContext de este controller y su Dispose se
        /// lo llevaría por delante. Del contexto se encarga el Dispose de aquí abajo.</para>
        ///
        /// <para>El ORDEN de asignación no es capricho: RequestContext ANTES que Request. El setter
        /// de Request exige que el contexto que viaja dentro del HttpRequestMessage coincida con el
        /// RequestContext del controller destino y, si este aún tiene el suyo por defecto, revienta
        /// con "la propiedad de contexto de solicitud debe tener un valor nulo o coincidir con
        /// ApiController.RequestContext" (fallo del 01/09/26 en producción; los tests no lo veían
        /// porque en ellos Request es null).</para>
        /// </summary>
        internal PedidosVentaController CrearControllerPedidos()
        {
            PedidosVentaController controllerPedidos = new PedidosVentaController(db)
            {
                // El principal viaja en el RequestContext: el pedido lo crea el cliente del JWT.
                RequestContext = RequestContext,
                // NestoAPI#593 (TNV): el mismo canje que ha preparado el carrito
                ServicioCanje = ServicioCanje,
                // NestoAPI#614 (TNV#82): el mismo uso del cupón que ha preparado el carrito
                ServicioCupones = ServicioCupones
            };
            if (Request != null)
            {
                controllerPedidos.Request = Request;
            }
            if (Configuration != null)
            {
                controllerPedidos.Configuration = Configuration;
            }
            return controllerPedidos;
        }

        /// <summary>
        /// NestoAPI#436: arranca el cobro con tarjeta del pedido recien creado y devuelve a la app
        /// los parametros de Redsys ya firmados.
        ///
        /// <para>El importe es el del pedido, calculado por el servidor: por eso el cobro se
        /// arranca aqui y no dejando que la app llame a <c>api/Pagos</c> por su cuenta, donde
        /// podria mandar el importe que quisiera. Cuando Redsys confirma, el cobro entra como
        /// Prepago del pedido (ServicioPagos.ProcesarNotificacion).</para>
        ///
        /// <para>Si falla, el pedido ya esta creado y se devuelve igualmente con un aviso: un
        /// pedido sin cobrar es recuperable, y el picking no lo va a servir mientras no haya
        /// prepago que cubra el total.</para>
        /// </summary>
        private async Task ArrancarPago(PedidoClienteResponse respuesta, PedidoPreparado preparado, TarjetaCliente tarjetaGuardada = null,
            string metodoPago = null)
        {
            try
            {
                respuesta.Pago = await servicioPagos.IniciarPago(
                    SolicitudCobroPedido(respuesta, preparado.Correo, tarjetaGuardada, metodoPago), preparado.Pedido.Usuario).ConfigureAwait(false);

                if (tarjetaGuardada != null)
                {
                    respuesta.TarjetaUltimosDigitos = tarjetaGuardada.UltimosDigitos;
                    respuesta.TarjetaDescripcion = tarjetaGuardada.Descripcion;
                    respuesta.Avisos.Add($"Confirma el pago con tu tarjeta guardada ({tarjetaGuardada.Descripcion}): " +
                        "no tendrás que volver a teclearla.");
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Pedido app] El pedido {respuesta.Numero} se ha creado pero no se ha podido " +
                    $"arrancar el cobro con tarjeta: {ex.Message}", ex));
                respuesta.Avisos.Add("El pedido se ha creado, pero no hemos podido abrir la pasarela de pago. " +
                    "Inténtalo de nuevo desde tus pedidos o llámanos.");
            }
        }

        /// <summary>
        /// NestoAPI#436 / #728: la solicitud del cobro de un pedido de la app recién creado. Con Apple Pay / Google Pay / Bizum
        /// (<paramref name="metodoPago"/>) no hay tarjeta guardada y IniciarPago no pide tokenizar.
        /// </summary>
        internal static SolicitudPagoTPV SolicitudCobroPedido(PedidoClienteResponse respuesta, string correo, TarjetaCliente tarjetaGuardada,
            string metodoPago) => new SolicitudPagoTPV
            {
                Empresa = respuesta.Empresa,
                Cliente = respuesta.Cliente,
                Contacto = respuesta.Contacto,
                Importe = respuesta.Total,
                Descripcion = $"Pago pedido {respuesta.Numero}",
                // Va a Redsys (DS_MERCHANT_CUSTOMER_MAIL, que ayuda en la autenticacion y en
                // el justificante del banco). NO se le manda ningun enlace de pago: el cobro
                // es online y ocurre en la propia app.
                Correo = correo,
                Pedido = respuesta.Numero,
                // NestoAPI#178 (plan B): con la referencia, Redsys enseña la tarjeta guardada
                TarjetaGuardada = MetodoPagoApp.UsaTarjetaGuardada(metodoPago) ? tarjetaGuardada : null,
                // NestoAPI#728: el método fijado (null = todos, como siempre)
                MetodoPago = metodoPago
            };

        /// <summary>TNV#68 / NestoAPI#728: la solicitud del cobro del carrito (sin pedido todavía).</summary>
        internal static SolicitudPagoTPV SolicitudCobroCarrito(PedidoVentaDTO pedido, decimal total, string correo, TarjetaCliente tarjeta,
            string metodoPago) => new SolicitudPagoTPV
            {
                Empresa = pedido.empresa,
                Cliente = pedido.cliente,
                Contacto = pedido.contacto,
                Importe = total,
                Descripcion = "Pedido en Nueva Visión",
                Correo = correo,
                // Sin pedido: todavía no existe, y solo existirá si esto se autoriza
                EsCarritoApp = true,
                TarjetaGuardada = MetodoPagoApp.UsaTarjetaGuardada(metodoPago) ? tarjeta : null,
                MetodoPago = metodoPago
            };

        /// <summary>
        /// NestoAPI#436 (aviso del equipo de la app): lo que cuesta el envío del carrito ANTES de
        /// crear el pedido, con lo que necesita el aviso de "te faltan X € para el envío gratis".
        ///
        /// <para>Nace de que <c>POST api/PedidosVenta/CalcularPortes</c> no le sirve a la app: aquel
        /// recibe la base imponible y el código postal en la petición, y aquí ninguno de los dos los
        /// puede decir el cliente. Este calcula el envío del MISMO pedido que se crearía —mismos
        /// precios, misma ficha, mismas condiciones de pago—, así que el importe que se enseña en el
        /// carrito es exactamente el que va a pagar.</para>
        /// </summary>
        // POST: api/Pedidos/Cliente/Portes
        [HttpPost]
        [Route("Cliente/Portes")]
        [ResponseType(typeof(PortesClienteResponse))]
        public async Task<IHttpActionResult> PostPortesCliente(PedidoClienteRequest peticion)
        {
            // NestoAPI#446: "te faltan X € para el envío gratis" es un importe
            if (PoliticaPreciosOcultos.OcultaImportes(User?.Identity))
            {
                return BadRequest(PoliticaPreciosOcultos.MOTIVO_PORTES);
            }

            PedidoPreparado preparado = await PrepararPedido(peticion).ConfigureAwait(false);
            if (preparado.Error != null)
            {
                return preparado.Error;
            }
            // NestoAPI#593 (TNV): si el cheque no se puede usar, el carrito se calcula sin él y se dice por qué (con
            // cuánto falta para el mínimo); el pedido, si lo confirma así, no se crearía.
            if (preparado.ChequeRegalo?.Error != null)
            {
                CarritoChequesRegalo.QuitarLineasCheque(preparado.Pedido);
            }
            // NestoAPI#614 (TNV#82): igual con el cupón: sin él, y se dice por qué (con lo que falta para el mínimo)
            if (preparado.Cupon?.Error != null)
            {
                new CarritoCupones(ServicioCupones).QuitarLineasCupon(preparado.Pedido);
            }

            // TNV#68: el total va aquí porque es el número que el carrito le enseña al cliente, y
            // tiene que ser el mismo que se le va a cobrar. La app lo calculaba por su cuenta
            // sumando un 21 % a los portes, así que a un cliente con recargo de equivalencia le
            // enseñaba uno y se le habría cobrado otro.
            TotalCarrito carrito = await CalcularTotalDelCarrito(preparado).ConfigureAwait(false);
            ResultadoPortes portes = carrito.Portes;
            // NestoAPI#593 (TNV): el pronto pago va en el total (como en la factura) y se dice cuánto es, para su fila
            ConstructorPedidoCliente.ImportesProntoPago prontoPago = ConstructorPedidoCliente.CalcularProntoPago(preparado.Pedido);

            return Ok(new PortesClienteResponse
            {
                BaseImponibleProductos = portes.ImporteActualPedido,
                Portes = portes.ImportePortes,
                PortesGratis = portes.PortesGratis,
                ImporteMinimoSinPortes = portes.ImporteMinimoPedidoSinPortes,
                FaltaParaPortesGratis = portes.ImporteFaltaParaPortesGratis,
                TotalConIva = carrito.Total,
                ComisionReembolso = portes.ComisionReembolso,
                // TNV#70: con la tienda elegida, el mismo cálculo dice ya qué no está allí
                ProductosSinStockEnTienda = LoQueNoHayEnLaTienda(preparado.Pedido, preparado.Tienda),
                ChequeRegalo = preparado.ChequeRegalo?.ParaElCarrito(),
                Cupon = preparado.Cupon?.ParaElCarrito(),
                DescuentoProntoPago = prontoPago.Descuento,
                ImporteProntoPago = prontoPago.BaseImponible,
                ImporteProntoPagoConIva = prontoPago.ConIva
            });
        }

        /// <summary>
        /// NestoAPI#525: los Ganavisiones del carrito, calculados con el MISMO pedido que se crearía
        /// (sus precios reales) y no con la base que suma el móvil. El móvil suma lo que VE, y quien
        /// no ve el precio de cliente (#446) ve la tarifa (cargo 31) o nada (cargo 30): la app le
        /// prometía más puntos de los que luego valida ValidadorGanavisiones, o ninguno.
        ///
        /// <para>Devuelve lo mismo que <c>GET api/Ganavisiones/ProductosBonificables</c>. Con los
        /// precios ocultos, los puntos y los regalos son los reales pero van sin importes.</para>
        /// </summary>
        // POST: api/Pedidos/Cliente/Ganavisiones
        [HttpPost]
        [Route("Cliente/Ganavisiones")]
        [ResponseType(typeof(ProductosBonificablesResponse))]
        public async Task<IHttpActionResult> PostGanavisionesCliente(PedidoClienteRequest peticion,
            bool incluirBloqueados = false, int? maximoBloqueados = null)
        {
            PedidoPreparado preparado = await PrepararPedido(peticion).ConfigureAwait(false);
            if (preparado.Error != null)
            {
                return preparado.Error;
            }
            if (preparado.ChequeRegalo?.Error != null)
            {
                CarritoChequesRegalo.QuitarLineasCheque(preparado.Pedido); // como en los portes: sin el cheque
            }
            if (preparado.Cupon?.Error != null)
            {
                new CarritoCupones(ServicioCupones).QuitarLineasCupon(preparado.Pedido); // NestoAPI#614: sin el cupón
            }

            PedidoVentaDTO pedido = preparado.Pedido;
            Dictionary<string, string> grupos = await LeerGruposProductos(pedido.empresa,
                pedido.Lineas.Select(l => l.Producto)).ConfigureAwait(false);
            decimal baseBonificable = BaseImponibleBonificable(pedido, grupos);

            GanavisionesController controllerGanavisiones = CrearControllerGanavisiones?.Invoke() ?? new GanavisionesController(db);
            // Recogiendo en tienda, el regalo tiene que estar en esa tienda (TNV#70)
            IHttpActionResult resultado = await controllerGanavisiones.GetProductosBonificables(
                pedido.empresa, baseBonificable,
                almacen: preparado.Tienda?.Almacen,
                servirJunto: preparado.Tienda == null,
                cliente: pedido.cliente,
                incluirBloqueados: incluirBloqueados,
                maximoBloqueados: maximoBloqueados).ConfigureAwait(false);

            if (resultado is OkNegotiatedContentResult<ProductosBonificablesResponse> ok)
            {
                PoliticaPreciosOcultos.OcultarImportes(ok.Content, PoliticaPreciosOcultos.NivelDe(User?.Identity));
                return Ok(ok.Content);
            }
            return resultado;
        }

        /// <summary>NestoAPI#525: cómo se crea el controller de Ganavisiones; sustituible en tests.</summary>
        internal Func<GanavisionesController> CrearControllerGanavisiones { get; set; }

        /// <summary>
        /// NestoAPI#525: la base que da Ganavisiones, con el mismo criterio que ValidadorGanavisiones
        /// (líneas de producto de los grupos bonificables, por su BaseImponible). Internal para tests.
        /// </summary>
        internal static decimal BaseImponibleBonificable(PedidoVentaDTO pedido, IDictionary<string, string> grupoPorProducto)
        {
            return pedido.Lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .Where(l => grupoPorProducto.TryGetValue(l.Producto?.Trim() ?? string.Empty, out string grupo)
                    && Constantes.Productos.GRUPOS_BONIFICABLES_CON_GANAVISIONES.Contains(grupo?.Trim()))
                .Sum(l => l.BaseImponible);
        }

        /// <summary>
        /// NestoAPI#530: la ficha de los productos regalo, con la tarifa en <c>precio</c>. Si el
        /// producto ya no existe, no está: el pedido se rechaza en vez de perder el regalo.
        /// </summary>
        private async Task<Dictionary<string, ProductoPlantillaDTO>> LeerTarifaRegalos(string empresa, IEnumerable<string> productos)
        {
            List<string> numeros = productos.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
            if (!numeros.Any())
            {
                return new Dictionary<string, ProductoPlantillaDTO>();
            }
            var fichas = await db.Productos
                .Where(p => p.Empresa == empresa && numeros.Contains(p.Número))
                .Select(p => new { p.Número, p.Nombre, p.PVP, p.IVA_Repercutido })
                .ToListAsync()
                .ConfigureAwait(false);
            return fichas
                .GroupBy(p => p.Número.Trim())
                .ToDictionary(g => g.Key, g => new ProductoPlantillaDTO
                {
                    producto = g.Key,
                    nombre = g.First().Nombre?.Trim(),
                    precio = g.First().PVP ?? 0M,
                    iva = g.First().IVA_Repercutido
                });
        }

        private async Task<Dictionary<string, string>> LeerGruposProductos(string empresa, IEnumerable<string> productos)
        {
            List<string> numeros = productos.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
            var grupos = await db.Productos
                .Where(p => p.Empresa == empresa && numeros.Contains(p.Número))
                .Select(p => new { p.Número, p.Grupo })
                .ToListAsync()
                .ConfigureAwait(false);
            return grupos
                .GroupBy(p => p.Número.Trim())
                .ToDictionary(g => g.Key, g => g.First().Grupo?.Trim());
        }

        /// <summary>
        /// TNV#69: las direcciones a las que este cliente puede pedir que le mandemos el pedido.
        ///
        /// <para>Hasta ahora cerraba el pedido <b>sin ver a dónde se lo íbamos a mandar</b>: se
        /// creaba siempre contra el contacto principal de su ficha y no tenía forma ni de saberlo
        /// ni de cambiarlo.</para>
        ///
        /// <para>Va aquí, acotado al canal de la app, y no se reutiliza <c>GET api/Clientes</c>:
        /// aquel devuelve la ficha entera de UN contacto —CCC, vendedor, comentarios internos—, y
        /// para elegir a dónde va el paquete solo hace falta la dirección.</para>
        /// </summary>
        // GET: api/Pedidos/Cliente/Direcciones
        [HttpGet]
        [Route("Cliente/Direcciones")]
        [ResponseType(typeof(List<DireccionEntregaClienteDTO>))]
        public async Task<IHttpActionResult> GetDireccionesCliente()
        {
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente)
                || !ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;

            // Solo las fichas vivas: una ficha anulada es una dirección a la que ya no se manda,
            // y ofrecerla es ofrecer un pedido que luego se rechaza.
            List<DireccionEntregaClienteDTO> direcciones = await db.Clientes
                .Where(c => c.Empresa == empresa
                         && c.Nº_Cliente == cliente
                         && c.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL)
                .OrderByDescending(c => c.ClientePrincipal)
                .ThenBy(c => c.Nombre)
                .Select(c => new DireccionEntregaClienteDTO
                {
                    Contacto = c.Contacto,
                    Nombre = c.Nombre,
                    Direccion = c.Dirección,
                    CodigoPostal = c.CodPostal,
                    Poblacion = c.Población,
                    Provincia = c.Provincia,
                    Telefono = c.Teléfono,
                    EsPrincipal = c.ClientePrincipal
                })
                .ToListAsync()
                .ConfigureAwait(false);

            // Los char de la base vienen rellenos de espacios y la app los pinta tal cual
            foreach (DireccionEntregaClienteDTO direccion in direcciones)
            {
                direccion.Contacto = direccion.Contacto?.Trim();
                direccion.Nombre = direccion.Nombre?.Trim();
                direccion.Direccion = direccion.Direccion?.Trim();
                direccion.CodigoPostal = direccion.CodigoPostal?.Trim();
                direccion.Poblacion = direccion.Poblacion?.Trim();
                direccion.Provincia = direccion.Provincia?.Trim();
                direccion.Telefono = direccion.Telefono?.Trim();
            }
            // NestoAPI#874 (bloque 4b): aditivo, la dirección con la Dirección 2 (una lectura para todos los contactos)
            Infraestructure.Clientes.DireccionCompletaCliente.RellenarPorEmpresa(db, direcciones, d => empresa, d => cliente, d => d.Contacto,
                d => d.Direccion, (d, completa) => d.DireccionCompleta = completa);

            return Ok(direcciones);
        }

        /// <summary>
        /// TNV#70: las tiendas donde el cliente puede pasar a recoger el pedido en vez de que se
        /// lo mandemos. Recogiendo no hay portes.
        ///
        /// <para>Se devuelven siempre las tres: qué hay y qué no en cada una depende del carrito,
        /// y eso lo dice <c>POST Cliente/Portes</c> con la tienda elegida
        /// (<c>ProductosSinStockEnTienda</c>), que es donde el cliente puede verlo con su pedido
        /// delante.</para>
        /// </summary>
        // GET: api/Pedidos/Cliente/Tiendas
        [HttpGet]
        [Route("Cliente/Tiendas")]
        [ResponseType(typeof(List<TiendaRecogidaDTO>))]
        public IHttpActionResult GetTiendasRecogida()
        {
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente)
                || !ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            return Ok(TiendasRecogida.Todas.Select(t => new TiendaRecogidaDTO
            {
                Almacen = t.Almacen,
                Nombre = t.Nombre,
                Direccion = t.Direccion,
                CodigoPostal = t.CodigoPostal,
                Poblacion = t.Poblacion,
                Telefono = t.Telefono,
                UrlGoogle = t.UrlGoogle
            }).ToList());
        }

        /// <summary>
        /// TNV#70: lo que el cliente ha pedido y no está en la tienda donde quiere recogerlo.
        ///
        /// <para>Se decidió avisar y que decida él, no esconderle la tienda: puede que le compense
        /// esperar. Pero tiene que verlo antes de confirmar, porque si no se planta allí a por un
        /// pedido que todavía no está.</para>
        ///
        /// <para>Disponible es lo mismo que mira el picking: el stock de ese almacén menos lo que
        /// ya está comprometido en otros pedidos.</para>
        /// </summary>
        private static List<ProductoSinStockEnTiendaDTO> LoQueNoHayEnLaTienda(
            PedidoVentaDTO pedido, TiendasRecogida.Tienda tienda)
        {
            if (tienda == null)
            {
                return new List<ProductoSinStockEnTiendaDTO>();
            }

            IGestorStocks gestorStocks = new GestorStocks();
            List<ProductoSinStockEnTiendaDTO> faltan = new List<ProductoSinStockEnTiendaDTO>();

            foreach (LineaPedidoVentaDTO linea in pedido.Lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO))
            {
                string producto = linea.Producto?.Trim();
                if (string.IsNullOrWhiteSpace(producto))
                {
                    continue;
                }

                int disponible = gestorStocks.Stock(producto, tienda.Almacen)
                    - gestorStocks.UnidadesPendientesEntregarAlmacen(producto, tienda.Almacen);

                if (disponible < linea.Cantidad)
                {
                    faltan.Add(new ProductoSinStockEnTiendaDTO
                    {
                        Producto = producto,
                        Texto = linea.texto,
                        Cantidad = (short)linea.Cantidad,
                        Disponible = disponible < 0 ? 0 : disponible
                    });
                }
            }

            return faltan;
        }

        /// <summary>
        /// TNV#68: cobra el carrito ANTES de que exista el pedido. Es el primer paso del orden
        /// nuevo; el segundo es <c>POST Cliente</c> con el <c>IdPagoCarrito</c> que se devuelve
        /// aquí.
        ///
        /// <para>El importe es el del pedido que se crearía —los mismos precios, los mismos portes
        /// y el mismo IVA, calculados con el mismo código—, no el que diga la app: si lo dijera
        /// ella, el cliente podría pagar 1 € por un carrito de 100. Y es ese importe exacto el que
        /// se le exige al pedido cuando se crea.</para>
        ///
        /// <para>El cobro nace sin pedido, y así se queda si el cliente cancela: no hay nada que
        /// borrar a mano. Un cobro autorizado que no llegue a ser pedido lo caza el job de cobros
        /// huérfanos.</para>
        /// </summary>
        // POST: api/Pedidos/Cliente/Carrito/Pago
        [HttpPost]
        [Route("Cliente/Carrito/Pago")]
        [ResponseType(typeof(PagoCarritoResponse))]
        public async Task<IHttpActionResult> PostPagoCarrito(PedidoClienteRequest peticion)
        {
            if (!CobrarCarritoAntesDelPedido)
            {
                // Interruptor apagado: la app se entera y se va por el camino de siempre (crear y
                // luego cobrar), sin dejar de vender mientras se arregla lo que sea.
                return BadRequest("Ahora mismo el pago se hace al confirmar el pedido.");
            }

            if (PoliticaPreciosOcultos.OcultaImportes(User?.Identity))
            {
                // NestoAPI#446: quien no ve los precios no paga con tarjeta (la pasarela enseñaría
                // el importe): su pedido va con la forma de pago habitual de su ficha.
                return BadRequest("Tu pedido se paga con tu forma de pago habitual, no con tarjeta.");
            }

            // NestoAPI#728 (TNV#97): con Apple Pay, Google Pay o Bizum no hay tarjeta guardada; la app abre Pago.UrlPaginaPago
            string metodoNoValido = MetodoPagoApp.Validar(peticion, out string metodoPago);
            if (metodoNoValido != null)
            {
                return BadRequest(metodoNoValido);
            }
            bool conTarjetaGuardada = MetodoPagoApp.UsaTarjetaGuardada(metodoPago);
            if (conTarjetaGuardada && peticion?.TarjetaId == null)
            {
                return BadRequest("Falta la tarjeta con la que pagar (TarjetaId)");
            }
            if (conTarjetaGuardada)
            {
                peticion.PagarConTarjetaGuardada = true;
            }
            else
            {
                // Se cobra con tarjeta (la del wallet) al contado, como con la guardada
                peticion.PagarConTarjeta = true;
            }

            CarritoACobrar carrito = await PrepararCarritoACobrar(peticion, ProveedorCobroCarrito.Redsys).ConfigureAwait(false);
            if (carrito.Error != null)
            {
                return carrito.Error;
            }
            PedidoPreparado preparado = carrito.Preparado;
            decimal total = carrito.Total;

            TarjetaCliente tarjeta = null;
            if (conTarjetaGuardada)
            {
                tarjeta = servicioPagos.TarjetaGuardadaDe(
                    preparado.Pedido.empresa, preparado.Pedido.cliente, peticion.TarjetaId.Value);
                if (tarjeta == null)
                {
                    return BadRequest("No encontramos esa tarjeta guardada. Elige otra forma de pago.");
                }
            }

            RespuestaIniciarPago pago;
            try
            {
                pago = await servicioPagos.IniciarPago(SolicitudCobroCarrito(preparado.Pedido, total, preparado.Correo, tarjeta, metodoPago),
                    preparado.Pedido.Usuario).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Pedido app] No se ha podido arrancar el cobro del carrito del cliente " +
                    $"{preparado.Pedido.cliente?.Trim()} ({total:N2} EUR): {ex.Message}", ex));
                return BadRequest("No hemos podido abrir el pago. Inténtalo de nuevo en unos minutos.");
            }

            return Ok(new PagoCarritoResponse
            {
                Pago = pago,
                IdPago = pago.IdPago,
                Importe = total,
                BaseImponible = preparado.Pedido.BaseImponible,
                Portes = PortesDelPedido(preparado.Pedido),
                TarjetaUltimosDigitos = tarjeta?.UltimosDigitos,
                TarjetaDescripcion = tarjeta?.Descripcion,
                MetodoPago = metodoPago
            });
        }

        /// <summary>El carrito listo para cobrarlo por adelantado (o el error por el que no se puede).</summary>
        private class CarritoACobrar
        {
            public IHttpActionResult Error { get; set; }
            public PedidoPreparado Preparado { get; set; }
            public decimal Total { get; set; }
        }

        /// <summary>
        /// TNV#68 / NestoAPI#663: lo común a cobrar el carrito por adelantado, sea con tarjeta (Redsys) o con Aplázame: el
        /// mismo pedido que se crearía, las mismas comprobaciones y el MISMO total (<see cref="CalcularTotalDelCarrito"/>),
        /// que es el que luego se le exige al pedido al crearlo.
        /// </summary>
        private async Task<CarritoACobrar> PrepararCarritoACobrar(PedidoClienteRequest peticion, ProveedorCobroCarrito proveedor)
        {
            PedidoPreparado preparado = await PrepararPedido(peticion, proveedor).ConfigureAwait(false);
            if (preparado.Error != null)
            {
                return new CarritoACobrar { Error = preparado.Error };
            }
            // NestoAPI#593 (TNV): no se cobra un carrito con un cheque que no se puede usar
            if (preparado.ChequeRegalo?.Error != null)
            {
                throw preparado.ChequeRegalo.Error;
            }
            // NestoAPI#614 (TNV#82): ni con un cupón que no se puede usar
            if (preparado.Cupon?.Error != null)
            {
                throw preparado.Cupon.Error;
            }

            if (!PoliticaPagoCanal.SeCobraEnElMomento(preparado.FormaPago, preparado.PlazosPago))
            {
                // La política del canal no ha dejado el pedido en tarjeta al contado: no hay nada
                // que cobrar por adelantado.
                return new CarritoACobrar { Error = BadRequest("Este pedido no se cobra con tarjeta, así que no hay nada que pagar ahora.") };
            }

            decimal total = (await CalcularTotalDelCarrito(preparado).ConfigureAwait(false)).Total;
            if (total <= 0)
            {
                return new CarritoACobrar { Error = BadRequest("No hemos podido calcular el importe del pedido. Vuelve a abrir el carrito.") };
            }

            return new CarritoACobrar { Preparado = preparado, Total = total };
        }

        /// <summary>NestoAPI#663: de qué proveedor es un cobro del carrito (null si no existe o no es del carrito).</summary>
        private async Task<ProveedorCobroCarrito> ProveedorDelCobro(int idPago)
        {
            try
            {
                Models.Pagos.PagoTPVDTO pago = await servicioPagos.ConsultarPago(idPago).ConfigureAwait(false);
                return ProveedorCobroCarrito.DeTipo(pago?.Tipo);
            }
            catch (Exception ex)
            {
                // Sin poder leerlo se sigue como siempre (tarjeta): ReservarCobroCarrito decidirá si vale
                ElmahHelper.Log(new Exception($"[Pedido app] No se ha podido leer el cobro {idPago}: {ex.Message}", ex));
                return null;
            }
        }

        #region NestoAPI#663: Aplázame

        /// <summary>NestoAPI#663: el servicio de cobros de Aplázame. Sustituible en tests.</summary>
        private IServicioCobrosAplazame servicioAplazame;
        internal IServicioCobrosAplazame ServicioAplazame
        {
            get => servicioAplazame ?? (servicioAplazame = ServicioCobrosAplazame.CrearPorDefecto());
            set => servicioAplazame = value;
        }

        /// <summary>
        /// NestoAPI#663: si se le ofrece Aplázame a este cliente (el del JWT) para un carrito de este importe (con IVA).
        /// Interruptor AplazameApp (Apagado / Sandbox con sus clientes de prueba / Activo), cobro del carrito antes del
        /// pedido encendido, que vea los precios y, si existen, AplazameImporteMinimo / AplazameImporteMaximo.
        /// </summary>
        // GET: api/Pedidos/Cliente/Aplazame/Disponible?importe=123.45
        [HttpGet]
        [Route("Cliente/Aplazame/Disponible")]
        [ResponseType(typeof(DisponibilidadAplazameDTO))]
        public IHttpActionResult GetAplazameDisponible(decimal importe = 0)
        {
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente)
                || !ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            return Ok(ServicioAplazame.Configuracion.Disponibilidad(cliente, importe,
                CobrarCarritoAntesDelPedido, PoliticaPreciosOcultos.OcultaImportes(identity)));
        }

        /// <summary>
        /// NestoAPI#663: abre el pago con Aplázame del carrito, ANTES de que exista el pedido (como
        /// <see cref="PostPagoCarrito"/> con Redsys, y con el mismo cálculo del importe). Crea el cobro y el checkout en
        /// Aplázame y devuelve con qué abrirlo. El pedido se crea después con <c>POST Cliente</c> e
        /// <c>IdPagoCarrito</c>, y solo si Aplázame lo ha aprobado.
        /// </summary>
        // POST: api/Pedidos/Cliente/Carrito/Aplazame
        [HttpPost]
        [Route("Cliente/Carrito/Aplazame")]
        [ResponseType(typeof(CobroAplazameIniciadoDTO))]
        public async Task<IHttpActionResult> PostCarritoAplazame(PedidoClienteRequest peticion)
        {
            if (!CobrarCarritoAntesDelPedido)
            {
                return BadRequest("Ahora mismo no se puede pagar con Aplázame. Elige otra forma de pago.");
            }
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return Unauthorized();
            }
            if (PoliticaPreciosOcultos.OcultaImportes(identity))
            {
                return BadRequest("Tu pedido se paga con tu forma de pago habitual, no con Aplázame.");
            }
            if (peticion == null)
            {
                return BadRequest("El carrito está vacío.");
            }
            // Ni tarjeta ni forma de pago de la petición: lo decide el servidor (TRN / PRE)
            peticion.PagarConTarjeta = false;
            peticion.PagarConTarjetaGuardada = false;
            peticion.TarjetaId = null;
            peticion.IdPagoCarrito = null;

            CarritoACobrar carrito = await PrepararCarritoACobrar(peticion, ProveedorCobroCarrito.Aplazame).ConfigureAwait(false);
            if (carrito.Error != null)
            {
                return carrito.Error;
            }
            PedidoPreparado preparado = carrito.Preparado;

            DisponibilidadAplazameDTO disponible = ServicioAplazame.Configuracion.Disponibilidad(
                preparado.Pedido.cliente?.Trim(), carrito.Total, CobrarCarritoAntesDelPedido, ocultaPrecios: false);
            if (!disponible.Disponible)
            {
                return BadRequest(disponible.Motivo);
            }

            DatosAplazameCliente datos = await LeerDatosAplazame(preparado).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(datos.Correo))
            {
                return BadRequest("Para pagar con Aplázame necesitamos tu correo electrónico. Llámanos y lo añadimos a tu ficha.");
            }

            try
            {
                CobroAplazameIniciadoDTO cobro = await ServicioAplazame.IniciarCobro(new SolicitudCobroAplazame
                {
                    Empresa = preparado.Pedido.empresa,
                    Cliente = preparado.Pedido.cliente,
                    Contacto = preparado.Pedido.contacto,
                    Correo = datos.Correo,
                    Usuario = preparado.Pedido.Usuario,
                    Importe = carrito.Total,
                    Lineas = preparado.Pedido.Lineas,
                    Facturacion = datos.Facturacion,
                    Envio = datos.Envio,
                    NombreEnvio = preparado.Tienda != null ? "Recogida en " + preparado.Tienda.Nombre : "Envío",
                    RecogidaEnTienda = preparado.Tienda != null
                }).ConfigureAwait(false);
                return Ok(cobro);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Aplázame #663] No se ha podido abrir el pago con Aplázame del cliente " +
                    $"{preparado.Pedido.cliente?.Trim()} ({carrito.Total:N2} EUR): {ex.Message}", ex));
                return BadRequest("No hemos podido abrir el pago con Aplázame. Inténtalo de nuevo en unos minutos o elige otra forma de pago.");
            }
        }

        /// <summary>NestoAPI#663: cómo va el cobro de Aplázame (solo si es del cliente del JWT).</summary>
        // GET: api/Pedidos/Cliente/Carrito/Aplazame/5
        [HttpGet]
        [Route("Cliente/Carrito/Aplazame/{idPago:int}")]
        [ResponseType(typeof(EstadoCobroAplazameDTO))]
        public async Task<IHttpActionResult> GetCobroAplazame(int idPago)
        {
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente)
                || !ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            // La misma respuesta si no existe que si es de otro: no se dice qué cobros hay ni de quién son
            EstadoCobroAplazameDTO estado = await ServicioAplazame
                .Estado(idPago, Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente).ConfigureAwait(false);
            return estado == null ? (IHttpActionResult)NotFound() : Ok(estado);
        }

        private class DatosAplazameCliente
        {
            public string Correo { get; set; }
            public DireccionCheckout Facturacion { get; set; }
            public DireccionCheckout Envio { get; set; }
        }

        /// <summary>
        /// NestoAPI#663: correo y direcciones para Aplázame. Facturación, la ficha principal; envío, el contacto del pedido
        /// (o la tienda donde lo recoge). El correo, el del usuario de la app y, si no tiene, el de las personas de contacto
        /// de su ficha.
        /// </summary>
        private async Task<DatosAplazameCliente> LeerDatosAplazame(PedidoPreparado preparado)
        {
            string empresa = preparado.Pedido.empresa;
            string cliente = preparado.Pedido.cliente?.Trim();
            string contacto = preparado.Pedido.contacto?.Trim();

            List<Cliente> fichas = await db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                .ToListAsync()
                .ConfigureAwait(false);
            Cliente principal = fichas.FirstOrDefault(c => c.ClientePrincipal) ?? fichas.FirstOrDefault(c => c.Contacto?.Trim() == contacto);
            Cliente entrega = fichas.FirstOrDefault(c => c.Contacto?.Trim() == contacto) ?? principal;

            string correo = preparado.Correo?.Trim();
            if (string.IsNullOrWhiteSpace(correo))
            {
                List<string> correos = await db.PersonasContactoClientes
                    .Where(p => p.Empresa == empresa && p.NºCliente == cliente && p.CorreoElectrónico != null && p.CorreoElectrónico != "")
                    .OrderBy(p => p.Contacto == contacto ? 0 : 1)
                    .Select(p => p.CorreoElectrónico)
                    .ToListAsync()
                    .ConfigureAwait(false);
                correo = correos.Select(c => c?.Trim()).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && c.Contains("@"));
            }

            DireccionCheckout Direccion(Cliente ficha) => ficha == null ? null : new DireccionCheckout
            {
                Nombre = ficha.Nombre?.Trim(),
                // NestoAPI#874 (bloque 4b): la calle con la Dirección 2 si cabe entera en lo que admitimos para Aplázame
                Direccion = ConstructorCheckoutAplazame.Calle(ficha.Dirección,
                    Infraestructure.Clientes.Direccion2ClienteSql.Leer(db, ficha.Empresa, ficha.Nº_Cliente, ficha.Contacto)),
                CodigoPostal = ficha.CodPostal?.Trim(),
                Poblacion = ficha.Población?.Trim(),
                Provincia = ficha.Provincia?.Trim(),
                Pais = ficha.Pais?.Trim(),
                Telefono = ficha.Teléfono?.Trim()
            };

            DireccionCheckout envio = Direccion(entrega);
            if (preparado.Tienda != null)
            {
                envio = new DireccionCheckout
                {
                    Nombre = principal?.Nombre?.Trim() ?? preparado.Tienda.Nombre,
                    Direccion = preparado.Tienda.Direccion,
                    CodigoPostal = preparado.Tienda.CodigoPostal,
                    Poblacion = preparado.Tienda.Poblacion,
                    Provincia = preparado.Tienda.Poblacion,
                    Pais = "ES",
                    Telefono = principal?.Teléfono?.Trim()
                };
            }

            return new DatosAplazameCliente
            {
                Correo = correo,
                Facturacion = Direccion(principal) ?? envio,
                Envio = envio ?? Direccion(principal)
            };
        }

        #endregion

        /// <summary>
        /// TNV#68: lo que va a costar el pedido que se crearía con este carrito, con IVA y portes
        /// incluidos. Es el importe que se cobra y, después, el que se le exige al pedido.
        ///
        /// <para>No es una cuenta aparte: monta las líneas de portes con el MISMO
        /// <c>GestorPortes.GestionarLineasPortes</c> que usa PostPedidoVenta al crear el pedido, y
        /// con el mismo input. Por eso lo cobrado y lo facturado coinciden al céntimo, y por eso
        /// deja el DTO ya con su línea de portes: el pedido que se cree después es exactamente el
        /// que se ha cobrado (volver a gestionarlas es idempotente, y la base de portes no cuenta
        /// las líneas de cuenta contable).</para>
        /// </summary>
        private async Task<TotalCarrito> CalcularTotalDelCarrito(PedidoPreparado preparado)
        {
            PedidoVentaDTO pedido = preparado.Pedido;

            if (pedido.ParametrosIva == null || !pedido.ParametrosIva.Any())
            {
                pedido.ParametrosIva = await LeerParametrosIva(pedido.empresa, pedido.iva).ConfigureAwait(false);
            }

            ResultadoPortes portes = CalcularPortesDelCarrito(pedido, preparado.CodigoPostal);
            _ = GestorPortes.GestionarLineasPortes(pedido.Lineas, portes, pedido.iva, pedido.ParametrosIva);
            // NestoAPI#918 corte 2 (11/12/26): la condonación de portes del club, aquí también, para que lo cobrado sea lo que se graba (el
            // POST no añade otra si el pedido ya la trae). Apagada salvo Club.Activo, Club.FechaVigor y Club.CondonacionPortes.
            _ = Infraestructure.Club.CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, preparado.CodigoPostal);
            // NestoAPI#593 (TNV): la línea de portes es nueva; vinculada, lleva el pronto pago como la que se grabará
            pedido.VincularLineas();

            // NestoAPI#452: sin los porcentajes, el "total" del DTO es la base pelada y se cobraría
            // el pedido sin IVA.
            RellenarPorcentajesIva(pedido);

            return new TotalCarrito { Total = pedido.Total, Portes = portes };
        }

        /// <summary>Lo que cuesta el carrito y por qué: el total que se cobra y los portes que
        /// lleva dentro. Van juntos porque salen del mismo cálculo.</summary>
        private class TotalCarrito
        {
            public decimal Total { get; set; }
            public ResultadoPortes Portes { get; set; }
        }

        /// <summary>Los parámetros de IVA del cliente, los mismos que lee PostPedidoVenta cuando el
        /// DTO no los trae.</summary>
        private async Task<List<ParametrosIvaBase>> LeerParametrosIva(string empresa, string iva)
        {
            return await db.ParametrosIVA
                .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == iva)
                .Select(p => new ParametrosIvaBase
                {
                    CodigoIvaProducto = p.IVA_Producto.Trim(),
                    PorcentajeIvaProducto = (decimal)p.C__IVA / 100,
                    PorcentajeRecargoEquivalencia = (decimal)p.C__RE / 100
                })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        /// <summary>Los portes del pedido: son líneas de cuenta contable, no de producto.</summary>
        private static decimal PortesDelPedido(PedidoVentaDTO pedido)
        {
            return pedido.Lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE)
                .Sum(l => l.BaseImponible);
        }

        /// <summary>
        /// Todo lo que resuelve el servidor antes de tocar el pedido: quién pide, su ficha, sus
        /// condiciones de pago y el precio de cada línea. Lo comparten la creación del pedido y el
        /// cálculo de portes del carrito, para que los dos vean exactamente lo mismo.
        /// </summary>
        private class PedidoPreparado
        {
            public IHttpActionResult Error { get; set; }
            public PedidoVentaDTO Pedido { get; set; }
            public string FormaPago { get; set; }
            public string PlazosPago { get; set; }
            public string CodigoPostal { get; set; }

            /// <summary>Correo del cliente (del JWT), para el aviso previo al cobro.</summary>
            public string Correo { get; set; }

            /// <summary>TNV#70: la tienda donde lo va a recoger, o null si se lo mandamos.</summary>
            public TiendasRecogida.Tienda Tienda { get; set; }

            /// <summary>NestoAPI#593 (TNV): el cheque regalo del carrito (normalizado y comprobado). Nunca null.</summary>
            public ResultadoChequeCarrito ChequeRegalo { get; set; } = new ResultadoChequeCarrito();

            /// <summary>NestoAPI#614 (TNV#82): el cupón del carrito (normalizado y comprobado). Nunca null.</summary>
            public ResultadoCuponCarrito Cupon { get; set; } = new ResultadoCuponCarrito();
        }

        /// <param name="proveedorCobro">NestoAPI#663: el proveedor del cobro del carrito, si lo hay. Con Aplázame la forma y
        /// los plazos de pago los pone el proveedor (TRN / PRE, como los pedidos de PrestaShop pagados con Aplázame), no la
        /// política del canal ni la ficha.</param>
        private async Task<PedidoPreparado> PrepararPedido(PedidoClienteRequest peticion, ProveedorCobroCarrito proveedorCobro = null)
        {
            bool pagaConAplazame = proveedorCobro == ProveedorCobroCarrito.Aplazame;
            // 1. Quién pide. El cliente sale SIEMPRE del JWT: si viniera en el cuerpo se ignora,
            //    que es lo que impide pedir en nombre de otro.
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente))
            {
                // Un empleado o un vendedor no tienen claim "cliente": este endpoint es solo para
                // clientes finales. Ellos tienen POST api/PedidosVenta, que es el de siempre.
                return new PedidoPreparado { Error = Unauthorized() };
            }
            ValidadorAccesoCliente.ResultadoValidacion acceso = ValidadorAccesoCliente.ValidarAcceso(identity, cliente);
            if (!acceso.Autorizado)
            {
                return new PedidoPreparado { Error = Unauthorized() };
            }

            // 2. Qué pide
            string errorPeticion = ConstructorPedidoCliente.ValidarPeticion(peticion);
            if (errorPeticion != null)
            {
                return new PedidoPreparado { Error = BadRequest(errorPeticion) };
            }
            // NestoAPI#593 (TNV): la línea del cheque regalo no lleva precio de cliente: la monta el servicio del canje
            List<string> productosCheque = await LeerProductosCheque(peticion).ConfigureAwait(false);

            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;

            // 2 bis. TNV#70: ¿se lo mandamos o pasa a recogerlo? Solo valen las tres tiendas; un
            //    almacén cualquiera que llegue en la petición se rechaza, no se ignora en
            //    silencio, porque el cliente ha elegido algo y hay que decirle que no puede.
            TiendasRecogida.Tienda tienda = null;
            if (!string.IsNullOrWhiteSpace(peticion.TiendaRecogida))
            {
                tienda = TiendasRecogida.Buscar(peticion.TiendaRecogida);
                if (tienda == null)
                {
                    return new PedidoPreparado { Error = BadRequest("Esa tienda no existe. Elige una de las nuestras o pide que te lo enviemos.") };
                }
            }

            // 3. Su ficha: de ahí salen iva, ruta, ccc, periodo de facturación, servir junto,
            //    vendedor y el código postal con el que se calculan los portes.
            //    TNV#69: y la dirección, que ahora puede elegir. Recogiendo en tienda no hay
            //    dirección que elegir, así que se usa la principal.
            string contactoPedido = tienda != null ? null : peticion.Contacto?.Trim();
            ClienteDTO fichaCliente = await LeerFichaCliente(empresa, cliente, contactoPedido).ConfigureAwait(false);
            if (fichaCliente == null)
            {
                return new PedidoPreparado
                {
                    Error = BadRequest(string.IsNullOrWhiteSpace(contactoPedido)
                        ? $"No se encuentra la ficha del cliente {cliente}"
                        : "Esa dirección de entrega ya no está disponible. Elige otra.")
                };
            }
            if (fichaCliente.estado < Constantes.Clientes.Estados.VISITA_PRESENCIAL)
            {
                return new PedidoPreparado { Error = BadRequest("La ficha del cliente no está activa: no se pueden crear pedidos") };
            }

            // 4. Las condiciones de pago, con la política del canal APP (NestoAPI#435): por
            //    defecto tarjeta al contado, crédito solo si su ficha lo permite y, con deuda,
            //    solo tarjeta. La política vive en PoliticaPagoCanal, aplicada por el mismo
            //    endpoint que consulta la app para pintar las opciones.
            CondicionesPagoResponse condiciones = await LeerCondicionesPago(empresa, cliente).ConfigureAwait(false);
            // NestoAPI#178: la tarjeta guardada es tarjeta a todos los efectos de forma y plazos
            bool pagaConTarjeta = peticion.PagarConTarjeta || peticion.PagarConTarjetaGuardada;
            string formaPagoSolicitada = pagaConTarjeta ? Constantes.FormasPago.TARJETA : peticion.FormaPago;
            string plazosPagoSolicitados = pagaConTarjeta ? Constantes.PlazosPago.PREPAGO : peticion.PlazosPago;
            string formaPago = PoliticaPagoCanal.ResolverFormaPago(condiciones, formaPagoSolicitada);
            string plazosPago = PoliticaPagoCanal.ResolverPlazosPago(condiciones, plazosPagoSolicitados);
            if (pagaConAplazame)
            {
                // NestoAPI#663: lo paga Aplázame por adelantado (financia al cliente y nos paga a nosotros), así que la
                // deuda o el crédito de la ficha no cuentan: el pedido va como los de PrestaShop pagados con Aplázame.
                formaPago = proveedorCobro.FormaPago;
                plazosPago = proveedorCobro.PlazosPago;
            }

            // NestoAPI#446: sin ver los precios no hay tarjeta (la pasarela enseña el importe):
            // la forma habitual de la ficha, y si solo queda la tarjeta, el pedido no se crea.
            if (PoliticaPreciosOcultos.OcultaImportes(identity))
            {
                PoliticaPreciosOcultos.FormaYPlazos habitual = PoliticaPreciosOcultos.ResolverFormaDePagoHabitual(condiciones);
                if (habitual == null)
                {
                    return new PedidoPreparado { Error = BadRequest(PoliticaPreciosOcultos.MOTIVO_SIN_FORMA_DE_PAGO_HABITUAL) };
                }
                formaPago = habitual.FormaPago;
                plazosPago = habitual.PlazosPago;
            }

            // 5. El precio y el descuento de cada línea los calcula el servidor, exactamente igual
            //    que GET api/Productos?cliente=&contacto=&cantidad=
            //    NestoAPI#530: los regalos de Ganavisiones no tienen precio de cliente: van a tarifa
            //    con el 100 % de descuento, como en Nesto.
            foreach (LineaPedidoClienteRequest lineaCheque in peticion.Lineas.Where(l => CarritoChequesRegalo.EsLineaCheque(l.Producto, productosCheque)))
            {
                lineaCheque.EsRegaloGanavisiones = false; // el cheque es el cheque, venga como venga
            }
            List<LineaPedidoClienteRequest> compradas = peticion.Lineas
                .Where(l => !l.EsRegaloGanavisiones && !CarritoChequesRegalo.EsLineaCheque(l.Producto, productosCheque))
                .ToList();
            Dictionary<string, ProductoPlantillaDTO> precios;
            try
            {
                precios = await CalcularPrecios(empresa, fichaCliente, compradas).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                return new PedidoPreparado { Error = BadRequest(ex.Message) };
            }
            string productoSinPrecio = compradas
                .Select(l => l.Producto.Trim())
                .FirstOrDefault(p => !precios.ContainsKey(p));
            if (productoSinPrecio != null)
            {
                return new PedidoPreparado { Error = BadRequest($"No se ha podido calcular el precio del producto {productoSinPrecio}") };
            }

            Dictionary<string, ProductoPlantillaDTO> regalos = await LeerTarifaRegalos(empresa,
                peticion.Lineas.Where(l => l.EsRegaloGanavisiones).Select(l => l.Producto)).ConfigureAwait(false);
            string regaloDesconocido = peticion.Lineas
                .Where(l => l.EsRegaloGanavisiones)
                .Select(l => l.Producto.Trim())
                .FirstOrDefault(p => !regalos.ContainsKey(p));
            if (regaloDesconocido != null)
            {
                return new PedidoPreparado { Error = BadRequest($"El regalo {regaloDesconocido} ya no está disponible. Quítalo del carrito y elige otro.") };
            }

            // TNV#55: con «Recibo bancario» (o cualquier forma de su ficha que no sea tarjeta) la app manda los plazos
            // recomendados del canal, que son PRE: el pedido salía sin su pronto pago y a la pasarela. Van sus plazos
            // habituales para esa forma y ese importe, como si hubiera llamado a su vendedor. El importe, el que mira
            // la plantilla de Nesto para elegirlos (PoliticaPagoCanal.ImporteParaPlazos).
            // NestoAPI#663: con Aplázame no: sus plazos son PRE siempre
            if (!PoliticaPreciosOcultos.OcultaImportes(identity) && !pagaConAplazame)
            {
                List<CondPagoCliente> condicionesFicha = await db.CondPagoClientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                    .ToListAsync()
                    .ConfigureAwait(false);
                decimal baseImponible = ConstructorPedidoCliente.Construir(
                    peticion, fichaCliente, precios, formaPago, plazosPago, DateTime.Today, tienda, regalos).BaseImponible;
                plazosPago = PoliticaPagoCanal.ResolverPlazosPago(condiciones, formaPago, plazosPagoSolicitados,
                    condicionesFicha, fichaCliente.contacto, PoliticaPagoCanal.ImporteParaPlazos(baseImponible, fichaCliente.iva));
            }

            // NestoAPI#593 (TNV): el pronto pago de esos plazos, como lo graba CrearLineaVta y lo factura el SP (también en
            // el cheque y los portes). Con tarjeta los plazos son PRE: 0 %.
            decimal descuentoPP = await LeerDescuentoProntoPago(empresa, plazosPago).ConfigureAwait(false);

            PedidoVentaDTO pedido = ConstructorPedidoCliente.Construir(
                peticion, fichaCliente, precios, formaPago, plazosPago, DateTime.Today, tienda, regalos, descuentoPP);

            // NestoAPI#593 (TNV): la línea del cheque, normalizada y comprobada con las reglas de POST api/PedidosVenta
            // (que las vuelve a mirar al crear el pedido, y reserva el cheque). Así el total del carrito, y lo que se
            // cobra por adelantado, ya llevan el cheque descontado.
            ResultadoChequeCarrito cheque = await new CarritoChequesRegalo(ServicioCanje)
                .Preparar(pedido, productosCheque).ConfigureAwait(false);

            // NestoAPI#614 (TNV#82): el cupón de la cabecera, como línea con su código, normalizada y comprobada con las reglas de
            // POST api/PedidosVenta (que las vuelve a mirar al crear el pedido y lo marca Usado). Así el total del carrito, y lo
            // que se cobra por adelantado, ya lo llevan descontado.
            ResultadoCuponCarrito cupon = new ResultadoCuponCarrito();
            if (!string.IsNullOrWhiteSpace(peticion.CodigoCupon))
            {
                if (pedido.ParametrosIva == null || !pedido.ParametrosIva.Any())
                {
                    pedido.ParametrosIva = await LeerParametrosIva(pedido.empresa, pedido.iva).ConfigureAwait(false);
                }
                cupon = await new CarritoCupones(ServicioCupones).Preparar(pedido, peticion.CodigoCupon, RellenarPorcentajesIva).ConfigureAwait(false);
            }

            return new PedidoPreparado
            {
                Pedido = pedido,
                ChequeRegalo = cheque,
                Cupon = cupon,
                FormaPago = formaPago,
                PlazosPago = plazosPago,
                CodigoPostal = fichaCliente.codigoPostal?.Trim() ?? string.Empty,
                Correo = identity.FindFirst(ClaimTypes.Email)?.Value,
                Tienda = tienda
            };
        }

        /// <summary>
        /// Los portes del carrito, con el mismo cálculo que hace PostPedidoVenta al crear el pedido
        /// (los dos montan el input con <see cref="GestorPortes.ConstruirInput"/>). AnadirPortes va
        /// siempre a true: suprimirlos es cosa de Almacén y Compras, no de un cliente.
        /// </summary>
        private ResultadoPortes CalcularPortesDelCarrito(PedidoVentaDTO pedido, string codigoPostal)
        {
            GestorPedidosVenta gestorPedidos = new GestorPedidosVenta(new ServicioPedidosVenta());
            gestorPedidos.RellenarEstadoProducto(pedido);
            // NestoAPI#482: el pedido nacerá en el modo informado o en el por defecto (3), no en el
            // servirJunto de la ficha; los portes del carrito se estiman con ese mismo modo (1 y 4 =
            // entrega única), igual que hará PostPedidoVenta tras normalizar.
            // NestoAPI#506: el mismo modo que pondrá PostPedidoVenta si el pedido llega sin él: el que
            // dicta el stock real de las líneas (el cliente de la tienda no tiene parámetro de usuario).
            byte modoAlCrear = pedido.modoServicio ?? SugeridorModoServicio.Sugerir(pedido, new GestorStocks(), new FuenteKitsModoServicioSql()).Modo;
            decimal baseImponibleProductos = GestorPortes.CalcularBaseImponibleProductos(
                pedido.Lineas, Constantes.Pedidos.ModosServicio.EsEntregaUnica(modoAlCrear), new GestorStocks());
            PedidoPortesInput input = GestorPortes.ConstruirInput(
                pedido, codigoPostal, baseImponibleProductos, anadirPortes: true);
            return GestorPortes.CalcularPortes(input);
        }

        /// <summary>El porcentaje de IVA y de recargo de cada línea, a partir de su código de IVA.
        /// El DTO recién construido solo trae el CÓDIGO ("G21"), y sin el porcentaje el total del
        /// pedido es la base imponible (NestoAPI#452). Internal para tests.</summary>
        internal static void RellenarPorcentajesIva(PedidoVentaDTO pedido)
        {
            if (pedido.ParametrosIva == null || !pedido.ParametrosIva.Any())
            {
                return;
            }
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                ParametrosIvaBase parametro = pedido.ParametrosIva
                    .FirstOrDefault(p => p.CodigoIvaProducto == linea.iva?.Trim());
                if (parametro != null)
                {
                    linea.PorcentajeIva = parametro.PorcentajeIvaProducto;
                    linea.PorcentajeRecargoEquivalencia = parametro.PorcentajeRecargoEquivalencia;
                }
            }
        }

        /// <summary>
        /// NestoAPI#452: avisa si lo que se cobró no es lo que ha acabado costando el pedido. No
        /// toca nada (el cobro ya está hecho y el pedido creado): deja el rastro para arreglarlo a
        /// mano el mismo día. Internal para tests.
        /// </summary>
        internal static string DiferenciaCobroPedido(decimal importeCobrado, decimal totalPedido, int numeroPedido, string numeroOrden)
        {
            if (importeCobrado == totalPedido)
            {
                return null;
            }
            string signo = importeCobrado < totalPedido ? "de MENOS" : "de MÁS";
            return $"[Pedido app] Se ha cobrado {signo}: orden {numeroOrden} por {importeCobrado:N2} EUR " +
                   $"y el pedido {numeroPedido} ha quedado en {totalPedido:N2} EUR " +
                   $"(diferencia {totalPedido - importeCobrado:N2} EUR). Revisar el cobro y el prepago.";
        }


        /// <summary>
        /// La ficha sobre la que se crea el pedido. El JWT identifica al CLIENTE, no a uno de sus
        /// contactos, así que por defecto se usa el principal — que es lo que se hacía siempre.
        ///
        /// <para>TNV#69: si el cliente ha elegido una de sus direcciones, se usa ESE contacto, y
        /// con él van su código postal (los portes), su ruta y su dirección de entrega. Que el
        /// contacto sea suyo no hace falta comprobarlo aparte: los contactos cuelgan del número de
        /// cliente y el número de cliente sale del JWT, así que el de otro sencillamente no
        /// aparece. Lo que sí se exige es que esté activo, igual que el principal.</para>
        /// </summary>
        private async Task<ClienteDTO> LeerFichaCliente(string empresa, string cliente, string contacto = null)
        {
            Cliente fichaCliente = string.IsNullOrWhiteSpace(contacto)
                ? await db.Clientes
                    // NestoAPI#500: tolera dos fichas principales en vez de devolver un 500.
                    .BuscarPrincipalAsync(empresa, cliente)
                    .ConfigureAwait(false)
                : await db.Clientes
                    .SingleOrDefaultAsync(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                    .ConfigureAwait(false);
            if (fichaCliente == null)
            {
                return null;
            }
            return new ClienteDTO
            {
                empresa = fichaCliente.Empresa.Trim(),
                cliente = fichaCliente.Nº_Cliente.Trim(),
                contacto = fichaCliente.Contacto.Trim(),
                estado = fichaCliente.Estado,
                iva = fichaCliente.IVA,
                ccc = fichaCliente.CCC,
                codigoPostal = fichaCliente.CodPostal,
                periodoFacturacion = fichaCliente.PeriodoFacturación,
                ruta = fichaCliente.Ruta,
                servirJunto = fichaCliente.ServirJunto,
                mantenerJunto = fichaCliente.MantenerJunto,
                noComisiona = fichaCliente.NoComisiona,
                vendedor = fichaCliente.Vendedor,
                comentarioPicking = fichaCliente.ComentarioPicking
            };
        }

        /// <summary>
        /// NestoAPI#593 (TNV): el pronto pago de unos plazos (PlazosPago.DtoProntoPago), la misma fila que leen
        /// PostPedidoVenta y CrearLineaVta al grabar el pedido. 0 si no existen (PostPedidoVenta lo rechazará).
        /// </summary>
        private async Task<decimal> LeerDescuentoProntoPago(string empresa, string plazosPago)
        {
            if (string.IsNullOrWhiteSpace(plazosPago))
            {
                return 0;
            }
            decimal? descuento = await db.PlazosPago
                .Where(p => p.Empresa == empresa && p.Número == plazosPago)
                .Select(p => (decimal?)p.DtoProntoPago)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
            return descuento ?? 0;
        }

        private async Task<CondicionesPagoResponse> LeerCondicionesPago(string empresa, string cliente)
        {
            // Sin using, igual que arriba: comparte el DbContext de este controller.
            PlazosPagoController controllerPlazos = new PlazosPagoController(db);
            IHttpActionResult resultado = await controllerPlazos
                .GetCondicionesPago(empresa, cliente, Constantes.FormasVenta.APP)
                .ConfigureAwait(false);
            return resultado is OkNegotiatedContentResult<CondicionesPagoResponse> ok ? ok.Content : null;
        }

        /// <summary>NestoAPI#524: cómo se crea el controller de productos; sustituible en tests.</summary>
        internal Func<ProductosController> CrearControllerProductos { get; set; }

        internal async Task<Dictionary<string, ProductoPlantillaDTO>> CalcularPrecios(
            string empresa, ClienteDTO cliente, IEnumerable<LineaPedidoClienteRequest> lineas)
        {
            Dictionary<string, ProductoPlantillaDTO> precios = new Dictionary<string, ProductoPlantillaDTO>();
            // Sin using, igual que arriba: comparte el DbContext de este controller.
            ProductosController controllerProductos = CrearControllerProductos?.Invoke() ?? new ProductosController(db);
            foreach (LineaPedidoClienteRequest linea in lineas)
            {
                string producto = linea.Producto.Trim();
                // NestoAPI#524: el precio REAL, no el que ve quien ha iniciado sesión. GetProducto
                // aplicaba aquí la política de precios ocultos (el principal del JWT llega al
                // controller creado con new) y el pedido salía a tarifa, o a cero con el cargo 30.
                IHttpActionResult resultado = await controllerProductos
                    .GetProductoPrecioReal(empresa, producto, cliente.cliente, cliente.contacto, linea.Cantidad)
                    .ConfigureAwait(false);
                if (resultado is OkNegotiatedContentResult<ProductoPlantillaDTO> ok)
                {
                    precios[producto] = ok.Content;
                }
            }
            return precios;
        }

        /// <param name="yaCobrado">TNV#68: el pedido se ha pagado ANTES de crearse, asi que no
        /// hay nada pendiente ni pasarela que abrir.</param>
        private static PedidoClienteResponse ConstruirRespuesta(PedidoVentaDTO pedido, string formaPago,
            string plazosPago, bool yaCobrado = false)
        {
            // NestoAPI#593 (TNV): PostPedidoVenta le ha añadido los portes; sin vincularlos, su línea no lleva el pronto pago
            pedido.VincularLineas();
            PedidoClienteResponse respuesta = new PedidoClienteResponse
            {
                Empresa = pedido.empresa,
                Numero = pedido.numero,
                Cliente = pedido.cliente?.Trim(),
                Contacto = pedido.contacto?.Trim(),
                FormaPago = formaPago,
                PlazosPago = plazosPago,
                BaseImponible = pedido.BaseImponible,
                Total = pedido.Total,
                ImporteRecargoEquivalencia = Infraestructure.RoundingHelper.DosDecimalesRound(pedido.Lineas.Sum(l => l.ImporteRecargoEquivalencia)),
                // Los portes los ha calculado el servidor y son una línea más de cuenta contable
                Portes = PortesDelPedido(pedido),
                RequierePago = !yaCobrado && PoliticaPagoCanal.SeCobraEnElMomento(formaPago, plazosPago)
            };

            foreach (LineaPedidoVentaDTO linea in pedido.Lineas.Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO))
            {
                respuesta.Lineas.Add(new LineaPedidoClienteResponse
                {
                    Producto = linea.Producto?.Trim(),
                    Texto = linea.texto,
                    Cantidad = (short)linea.Cantidad,
                    PrecioUnitario = linea.PrecioUnitario,
                    Descuento = linea.SumaDescuentos,
                    BaseImponible = linea.BaseImponible,
                    Total = linea.Total
                });
            }

            if (respuesta.RequierePago)
            {
                respuesta.Avisos.Add("El pedido no se prepara hasta que se recibe el pago.");
            }

            return respuesta;
        }

        /// <summary>
        /// TNV#66: los pedidos recientes del cliente que ha iniciado sesión, para que después de
        /// comprar tenga dónde comprobar que su pedido existe y por dónde va.
        ///
        /// <para>Hasta ahora, al confirmar se le vaciaba el carrito y ya: exactamente lo mismo que
        /// vería si el pedido hubiera fallado. La única señal que le dábamos era ambigua justo en
        /// el momento de más incertidumbre.</para>
        ///
        /// <para>Se devuelven también los ya servidos de los últimos días, no solo los que están
        /// en curso: el paquete de un pedido facturado ayer todavía está de camino, y es el que el
        /// cliente quiere seguir. El envío viaja en el mismo DTO que usa
        /// <c>EnviosAgencias/UltimoEnvioCliente</c> (TNV#5), con su URL de seguimiento ya montada.</para>
        /// </summary>
        /// <param name="dias">Cuántos días atrás se miran (1-365). Por defecto, dos meses.</param>
        // GET: api/Pedidos/Cliente
        [HttpGet]
        [Route("Cliente")]
        [ResponseType(typeof(List<PedidoClienteResumenDTO>))]
        public async Task<IHttpActionResult> GetPedidosCliente(int dias = DIAS_DE_PEDIDOS_POR_DEFECTO)
        {
            // El cliente sale SIEMPRE del JWT, nunca de la petición: es lo que impide ver los
            // pedidos de otro. Misma regla que el POST.
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return Unauthorized();
            }
            if (!ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            if (dias < 1 || dias > MAXIMO_DIAS_DE_PEDIDOS)
            {
                return BadRequest($"El número de días tiene que estar entre 1 y {MAXIMO_DIAS_DE_PEDIDOS}");
            }

            // La lectura y el resumen viven en ServicioPedidosCliente porque los comparte el job
            // que avisa por push de los cambios de estado (TNV#66): si cada uno calculara el estado
            // por su cuenta, la notificación diría una cosa y la pantalla otra.
            List<PedidoClienteResumenDTO> resumenes = await new ServicioPedidosCliente(db)
                .LeerPedidosRecientes(Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente, dias)
                .ConfigureAwait(false);

            if (PoliticaPreciosOcultos.OcultaImportes(identity))
            {
                // NestoAPI#446: quien hace pedidos sin ver los precios tampoco ve lo que costaron.
                foreach (PedidoClienteResumenDTO resumen in resumenes)
                {
                    resumen.Total = 0m;
                    resumen.ImportePendiente = 0m;
                }
            }

            return Ok(resumenes);
        }

        /// <summary>
        /// NestoAPI#661: de dónde sale la lectura de habituales. Sustituible en tests (sin BD).
        /// </summary>
        internal Func<NVEntities, ISelectorRecordatoriosReposicion> CrearSelectorReposicion { get; set; }
            = db => new SelectorRecordatoriosReposicion(db);

        /// <summary>NestoAPI#661: para leer la lista de consumibles del recordatorio. Sustituible en tests.</summary>
        internal ILectorParametrosUsuario LectorParametros { get; set; } = new LectorParametrosUsuario();

        /// <summary>
        /// NestoAPI#661 (TNV#86): los productos que ha comprado el cliente que ha iniciado sesión, ordenados para
        /// que arriba salga lo que, por su propio ritmo de compra, ya le tocaría reponer, con la cantidad que suele
        /// llevarse. Es el criterio del recordatorio de reposición (NestoAPI#532, un solo sitio:
        /// <see cref="CalculadoraReposicion.Habituales"/>), para un solo cliente y bajo demanda: la consulta va
        /// acotada por su Nº Cliente.
        ///
        /// <para>Como en <see cref="GetPedidosCliente"/>, el cliente sale SIEMPRE del JWT: si viene otro en la
        /// query, se ignora. Un cliente sin compras recibe una lista vacía.</para>
        /// </summary>
        // GET: api/Pedidos/Cliente/Habituales
        [HttpGet]
        [Route("Cliente/Habituales")]
        [ResponseType(typeof(List<HabitualClienteDTO>))]
        public async Task<IHttpActionResult> GetHabitualesCliente()
        {
            ClaimsIdentity identity = User?.Identity as ClaimsIdentity;
            string cliente = identity?.FindFirst("cliente")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return Unauthorized();
            }
            if (!ValidadorAccesoCliente.ValidarAcceso(identity, cliente).Autorizado)
            {
                return Unauthorized();
            }

            List<HabitualClienteDTO> habituales = await CrearSelectorReposicion(db)
                .LeerHabituales(Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente, DateTime.Today,
                    RecordatorioReposicionJobsService.LeerConsumibles(LectorParametros))
                .ConfigureAwait(false);

            return Ok(habituales ?? new List<HabitualClienteDTO>());
        }

        private static string MotivoParaElCliente(PedidoValidacionException ex)
        {
            List<string> motivos = ex.RespuestaValidacion?.Motivos;
            string detalle = motivos != null && motivos.Any()
                ? string.Join(". ", motivos)
                : ex.Message;
            return "El pedido no se ha podido crear y necesita que lo revisemos: " + detalle;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
