using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using static NestoAPI.Models.Constantes;

namespace NestoAPI.Infraestructure.Pagos
{
    public class ServicioPagos : IServicioPagos
    {
        private readonly IRedsysService _redsysService;
        private readonly IContabilidadService _contabilidadService;
        private readonly ILectorParametrosUsuario _lectorParametros;
        private readonly IServicioCorreoElectronico _servicioCorreo;
        private readonly ILogService _logService;
        private readonly ITarjetaClienteStore _tarjetaStore;

        /// <summary>
        /// NestoAPI#565: el servicio de avisos (campana de Nesto + push de NestoApp) del cobro realizado.
        /// Se crea solo cuando hay que avisar (arranca Firebase). Sustituible en tests.
        /// </summary>
        internal Func<IServicioNotificacionesPush> CrearNotificaciones { get; set; } = () => new ServicioNotificacionesPush();

        /// <summary>
        /// NestoAPI#611: (PagoTPV raíz, importe) → la inscripción a un evento de ese enlace pasa a Pagada (y de ahí al corte 2).
        /// Sustituible en tests.
        /// </summary>
        internal Func<int, decimal, Task> RegistrarCobroInscripcion { get; set; } = Eventos.CobroInscripcionEvento.Registrar;

        /// <summary>
        /// NestoAPI#663: el servicio de cobros de Aplázame, para cancelar en Aplázame lo que en Redsys sería una
        /// devolución. Se crea solo cuando hace falta. Sustituible en tests.
        /// </summary>
        internal Func<Aplazame.IServicioCobrosAplazame> CrearServicioAplazame { get; set; } = Aplazame.ServicioCobrosAplazame.CrearPorDefecto;

        /// <summary>
        /// NestoAPI#679 (punto 2): (empresa, pedido) → la forma de pago y los envíos del pedido, para avisar al generar un
        /// enlace de pago de un pedido contra reembolso. Sustituible en tests.
        /// </summary>
        internal Func<string, int, Task<DatosPedidoEnlacePago>> LeerDatosPedidoEnlace { get; set; } = LectorEnlacesPagoPedido.LeerDatosPedido;

        /// <summary>NestoAPI#849: (empresa, cliente, pedido) → el pedido existe y es de ese cliente. Sustituible en tests.</summary>
        internal Func<string, string, int, Task<bool>> PedidoEsDelCliente { get; set; } = PedidoExisteYEsDelCliente;

        /// <summary>
        /// Carlos 14/12/26: (empresa, pedido) → cuántas líneas tiene el pedido (de cualquier estado), o null si el pedido no existe. Una sola
        /// consulta. Sustituible en tests.
        /// </summary>
        internal Func<string, int, Task<int?>> LineasPedidoEnlace { get; set; } = ReglaEnlacePedidoSinLineas.LeerLineas;

        /// <summary>
        /// Carlos 14/12/26: (empresa, cliente, pedido) → cuántas líneas tiene el pedido SI EXISTE Y ES DE ESE CLIENTE; null si no existe, es de
        /// otro cliente o no se puede leer. Para el pedido que se saca del concepto (sin PedidoRelacionado). Una consulta. Sustituible en tests.
        /// </summary>
        internal Func<string, string, int, Task<int?>> LineasPedidoDelConceptoEnlace { get; set; } = ReglaEnlacePedidoSinLineas.LeerLineasDelCliente;

        /// <summary>NestoAPI#849: (id del PagoTPV, empresa, pedido) → lo guarda en el enlace (sin la columna, nada). Sustituible en tests.</summary>
        internal Func<int, string, int, Task<bool>> GuardarPedidoEnlace { get; set; } = GuardarPedidoEnlaceEnBD;

        /// <summary>
        /// NestoAPI#679 (punto 3): encola el aviso a logística y administración del enlace cobrado (id del PagoTPV). El job
        /// comprueba si el envío del pedido va en reparto con reembolso. Sustituible en tests.
        /// </summary>
        /// <summary>
        /// NestoAPI#773: el pago autorizado de un enlace del reparto propio (cobro con tarjeta por WhatsApp) avisa a la PDA que lo
        /// generó («pagoCompletado» por el AlmacenHub). Sustituible en tests.
        /// </summary>
        internal Func<PagoTPV, Task> AvisarCobroReparto { get; set; } = Agencias.RepartoPropio.AvisoPagoReparto.AvisarAsync;

        internal Action<int> EncolarAvisoCobroConReembolso { get; set; } =
            idPago => Hangfire.BackgroundJob.Enqueue(() => AvisoCobroEnlaceConReembolsoJobs.Avisar(idPago));

        public ServicioPagos(IRedsysService redsysService, IContabilidadService contabilidadService, ILectorParametrosUsuario lectorParametros)
            : this(redsysService, contabilidadService, lectorParametros, new ServicioCorreoElectronico(), new ElmahLogService())
        {
        }

        public ServicioPagos(IRedsysService redsysService, IContabilidadService contabilidadService, ILectorParametrosUsuario lectorParametros, IServicioCorreoElectronico servicioCorreo)
            : this(redsysService, contabilidadService, lectorParametros, servicioCorreo, new ElmahLogService())
        {
        }

        public ServicioPagos(IRedsysService redsysService, IContabilidadService contabilidadService, ILectorParametrosUsuario lectorParametros, IServicioCorreoElectronico servicioCorreo, ILogService logService, ITarjetaClienteStore tarjetaStore = null)
        {
            _redsysService = redsysService;
            _contabilidadService = contabilidadService;
            _lectorParametros = lectorParametros;
            _servicioCorreo = servicioCorreo;
            _logService = logService;
            _tarjetaStore = tarjetaStore ?? new TarjetaClienteStore();
        }

        public async Task<RespuestaIniciarPago> IniciarPago(SolicitudPagoTPV solicitud, string usuario)
        {
            if (solicitud.Importe <= 0)
            {
                throw new ArgumentException("El importe debe ser mayor que cero");
            }

            // #295: el concepto acaba en el extracto del cliente ("Pago TPV {Descripcion}").
            // Normalizamos mayúsculas y, si el enlace NO liquida efectos concretos, exigimos un
            // concepto real (con el genérico no hay forma de saber qué pagó el cliente).
            solicitud.Descripcion = FormateadorConcepto.Normalizar(solicitud.Descripcion);
            List<EfectoAPagar> efectos = NormalizarEfectos(solicitud);
            // A6 (11/12/26): el enlace que paga un recibo ya liquidado se comprueba con el MISMO núcleo que Cajas (en ensayo) antes de crearlo
            ResultadoCobroEfectoLiquidadoDTO ensayoEfectoLiquidado = await ComprobarEfectoLiquidadoDelEnlace(solicitud, efectos).ConfigureAwait(false);
            if (ensayoEfectoLiquidado != null && FormateadorConcepto.EsGenericoOVacio(solicitud.Descripcion))
            {
                solicitud.Descripcion = FormateadorConcepto.Normalizar(ReglaEnlaceEfectoLiquidado.Descripcion(ensayoEfectoLiquidado));
            }
            if (!efectos.Any() && FormateadorConcepto.EsGenericoOVacio(solicitud.Descripcion))
            {
                throw new ArgumentException(
                    "Indique un concepto que identifique el pago (por ejemplo 'Pago pedido 123456' o " +
                    "'Pago señal curso quiromasaje') o seleccione los efectos que paga el cliente.");
            }

            // Nesto#644 (hallazgo 2): los efectos que se liquidan tienen que ser del cliente del cobro. Antes solo se filtraban por
            // empresa al contabilizar: con la pantalla desincronizada se cobraba a nombre de B liquidando apuntes de A.
            string motivoEfectos = await MotivoEfectosDeOtroCliente(solicitud.Cliente, efectos).ConfigureAwait(false);
            if (motivoEfectos != null)
            {
                throw new ArgumentException(motivoEfectos);
            }

            // NestoAPI#728: además de "C" (tarjeta) y "z" (Bizum), "xpay" (Apple Pay) y
            // "google" (Google Pay). Otro valor no se puede mandar a Redsys.
            if (!MetodosPagoRedsys.EsValido(solicitud.MetodoPago))
            {
                throw new ArgumentException(
                    $"Método de pago '{solicitud.MetodoPago}' no válido. Use 'C' (tarjeta), 'z' (Bizum), " +
                    "'xpay' (Apple Pay), 'google' (Google Pay) o déjelo vacío para ofrecerlos todos.");
            }
            solicitud.MetodoPago = MetodosPagoRedsys.Normalizar(solicitud.MetodoPago);

            string urlBase = "https://api.nuevavision.es";
            string urlNotificacion = urlBase + "/api/Pagos/NotificacionRedsys";
            string urlOk = solicitud.UrlOk ?? urlBase + "/pago/ok.html";
            string urlKo = solicitud.UrlKo ?? urlBase + "/pago/ko.html";

            // NestoAPI#436 / TNV#68: los cobros de la tienda (el de un pedido ya creado y el del
            // carrito que aun no lo es) NO son enlaces de pago. El cliente esta delante y la
            // pasarela se abre en el momento: ni correo previo, ni contabilizacion contra el
            // extracto, ni reintentos automaticos.
            bool esCobroDeLaApp = solicitud.Pedido.HasValue || solicitud.EsCarritoApp;

            // Carlos 14/12/26 (926042: el enlace se creó nombrando un pedido cuyas líneas ya se habían pasado al 926037): un enlace de
            // pago no se crea a nombre de un pedido que no existe o no tiene ninguna línea. El enlace de un recibo ya liquidado (A6) no se toca.
            if (!esCobroDeLaApp && solicitud.EfectoLiquidado == null && solicitud.PedidoRelacionado.HasValue && solicitud.PedidoRelacionado.Value > 0)
            {
                string empresaPedido = (solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO).Trim();
                int? lineasPedido = await LineasPedidoEnlace(empresaPedido, solicitud.PedidoRelacionado.Value).ConfigureAwait(false);
                string motivoPedido = ReglaEnlacePedidoSinLineas.MotivoNoSePuedeCrear(solicitud.PedidoRelacionado.Value, lineasPedido);
                if (motivoPedido != null)
                {
                    throw new ArgumentException(motivoPedido);
                }
            }
            // Carlos 14/12/26: sin PedidoRelacionado (NestoApp, enlaces escritos a mano), la misma comprobación con el pedido que se saca del
            // concepto, el mismo que guardará GuardarPedidoDelEnlace. Solo si ese número es un pedido que EXISTE y es DEL CLIENTE del enlace:
            // si no, puede ser cualquier otro número escrito en el texto y no se bloquea nada.
            else if (!esCobroDeLaApp && solicitud.EfectoLiquidado == null && !string.IsNullOrWhiteSpace(solicitud.Cliente))
            {
                int? pedidoConcepto = EnlacesPagoPedido.PedidoDelConcepto(solicitud.Descripcion);
                if (pedidoConcepto.HasValue)
                {
                    string empresaPedido = (solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO).Trim();
                    int? lineasPedido = await LineasPedidoDelConceptoEnlace(empresaPedido, solicitud.Cliente.Trim(), pedidoConcepto.Value).ConfigureAwait(false);
                    string motivoPedido = ReglaEnlacePedidoSinLineas.MotivoPedidoDelConcepto(pedidoConcepto.Value, lineasPedido);
                    if (motivoPedido != null)
                    {
                        throw new ArgumentException(motivoPedido);
                    }
                }
            }

            // NestoAPI#178: en los cobros de pedidos de la app se pide a Redsys que tokenice la
            // tarjeta. El objetivo es que el cliente la meta UNA vez: cada pedido cobrado sin
            // tokenizar es un cliente al que habrá que volver a pedírsela.
            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosTPVVirtual(
                solicitud.Importe,
                solicitud.Descripcion,
                solicitud.Correo,
                solicitud.Cliente,
                urlNotificacion,
                urlOk,
                urlKo,
                solicitud.MetodoPago,
                // Con tarjeta guardada no se pide tokenizar (ya lo está): se manda la referencia.
                // NestoAPI#728: con Apple Pay / Google Pay tampoco: no dejan token reutilizable.
                solicitarToken: esCobroDeLaApp && solicitud.TarjetaGuardada == null
                    && MetodosPagoRedsys.PermiteTokenizar(solicitud.MetodoPago),
                tokenTarjeta: solicitud.TarjetaGuardada?.TokenRedsys,
                cofTxnId: solicitud.TarjetaGuardada?.CofTxnId);

            using (NVEntities db = new NVEntities())
            {
                var pago = new PagoTPV
                {
                    NumeroOrden = parametros.NumeroOrden,
                    // NestoAPI#436: el cobro de un pedido de la app no se contabiliza como el
                    // enlace de pago; se distingue por el Tipo y lleva el pedido en Documento.
                    // TNV#68: el del carrito es ese mismo cobro cuando el pedido aun no existe.
                    Tipo = solicitud.EsCarritoApp
                        ? Constantes.TiposPagoTPV.CARRITO_APP
                        : solicitud.Pedido.HasValue
                            ? Constantes.TiposPagoTPV.PEDIDO_APP
                            : Constantes.TiposPagoTPV.TPV_VIRTUAL,
                    Empresa = solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO,
                    Cliente = solicitud.Cliente,
                    Contacto = solicitud.Contacto,
                    Importe = solicitud.Importe,
                    Descripcion = solicitud.Descripcion,
                    Correo = solicitud.Correo,
                    // Campos legacy se mantienen para compatibilidad
                    ExtractoClienteId = solicitud.ExtractoClienteId,
                    Documento = solicitud.Pedido.HasValue
                        ? solicitud.Pedido.Value.ToString()
                        : ensayoEfectoLiquidado?.Documento ?? solicitud.Documento,
                    Efecto = ensayoEfectoLiquidado != null ? ensayoEfectoLiquidado.Efecto : solicitud.Efecto,
                    Vendedor = solicitud.Vendedor,
                    FormaVenta = solicitud.FormaVenta,
                    Delegacion = solicitud.Delegacion,
                    TipoApunte = solicitud.TipoApunte,
                    Estado = Constantes.EstadosPagoTPV.PENDIENTE,
                    FechaCreacion = DateTime.Now,
                    Usuario = usuario,
                    TokenAcceso = Guid.NewGuid(),
                    MetodoPago = solicitud.MetodoPago
                };

                db.PagosTPV.Add(pago);
                await db.SaveChangesAsync().ConfigureAwait(false);

                // NestoAPI#849: el pedido del enlace, guardado (si es seguro) para no tener que adivinarlo del concepto.
                int? pedidoGuardado = await GuardarPedidoDelEnlace(pago, solicitud).ConfigureAwait(false);
                if (ensayoEfectoLiquidado != null)
                {
                    await GuardarEfectoLiquidadoEnlace(pago.Id, solicitud.EfectoLiquidado.Value).ConfigureAwait(false);
                }

                foreach (var efecto in efectos)
                {
                    var pagoEfecto = new PagoTPV_Efecto
                    {
                        IdPago = pago.Id,
                        ExtractoClienteId = efecto.ExtractoClienteId,
                        Importe = efecto.Importe,
                        Documento = efecto.Documento,
                        Efecto = efecto.Efecto,
                        Contacto = efecto.Contacto,
                        Vendedor = efecto.Vendedor,
                        FormaVenta = efecto.FormaVenta,
                        Delegacion = efecto.Delegacion,
                        TipoApunte = efecto.TipoApunte
                    };
                    db.PagosTPV_Efectos.Add(pagoEfecto);
                }

                await db.SaveChangesAsync().ConfigureAwait(false);

                // NestoAPI#728: la app la abre en el navegador del sistema para Apple Pay y
                // Google Pay (no funcionan dentro de un WebView).
                string urlPaginaPago = UrlPaginaPago(pago.TokenAcceso);

                // NestoAPI#679 (punto 2): si es el enlace de un pedido contra reembolso, se avisa en la respuesta (sin bloquear).
                List<AvisoEnlacePago> avisos = esCobroDeLaApp
                    ? new List<AvisoEnlacePago>()
                    : await AvisosAlGenerarEnlace(pago.Empresa, solicitud.Descripcion, pedidoGuardado).ConfigureAwait(false);
                // NestoAPI#849 (01/12/26): el pedido que mandó quien crea el enlace no se ha podido guardar
                AvisoEnlacePago avisoPedido = esCobroDeLaApp ? null : AvisoPedidoRelacionadoNoGuardado(solicitud.PedidoRelacionado, pedidoGuardado);
                if (avisoPedido != null)
                {
                    avisos.Add(avisoPedido);
                }

                // Issue #139: Correo pre-cobro al cliente.
                // NestoAPI#436: en la app NO. Alli esto no es un enlace de pago que se manda para
                // que lo abra cuando quiera: es un cobro online, el cliente esta delante y la
                // pasarela se abre en el momento. Mandarle un correo con un enlace de pago
                // ademas del cobro que acaba de hacer solo confunde (y se pagaria dos veces).
                if (!esCobroDeLaApp)
                {
                    EnviarCorreoPreCobro(pago, efectos, urlPaginaPago);
                }

                return new RespuestaIniciarPago
                {
                    IdPago = pago.Id,
                    UrlRedsys = _redsysService.UrlFormularioRedsys,
                    Ds_SignatureVersion = parametros.Ds_SignatureVersion,
                    Ds_MerchantParameters = parametros.Ds_MerchantParameters,
                    Ds_Signature = parametros.Ds_Signature,
                    TokenAcceso = pago.TokenAcceso,
                    UrlPaginaPago = urlPaginaPago,
                    // NestoAPI#181: con tarjeta guardada, la app abre nuestra página de 3DS2 en
                    // vez de la pasarela. Si el emisor no exige desafío, el cliente no ve nada.
                    UrlPago3DS = solicitud.TarjetaGuardada != null
                        ? UrlPagina3DS(pago.TokenAcceso, solicitud.TarjetaGuardada.Id)
                        : null,
                    Avisos = avisos
                };
            }
        }

        /// <summary>
        /// La página de pago propia (/pago/{token}) del pago. Va en RespuestaIniciarPago.UrlPaginaPago.
        /// </summary>
        internal static string UrlPaginaPago(Guid tokenAcceso)
        {
            return $"https://api.nuevavision.es/pago/{tokenAcceso}";
        }

        public async Task<bool> ProcesarNotificacion(NotificacionRedsys notificacion)
        {
            ResultadoValidacionNotificacion resultado = _redsysService.ValidarNotificacion(notificacion);

            if (!resultado.FirmaValida)
            {
                string mensajeFirma = $"[ProcesarNotificacion] Firma inválida. Orden: {resultado.NumeroOrden}, Error: {resultado.MensajeError}";
                _logService.LogError(mensajeFirma);
                EnviarCorreoAlertaPago("Firma invalida en notificacion Redsys", mensajeFirma, resultado);
                return false;
            }


            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV
                    .Include(p => p.PagosTPV_Efectos)
                    .FirstOrDefaultAsync(p => p.NumeroOrden == resultado.NumeroOrden)
                    .ConfigureAwait(false);

                if (pago == null)
                {
                    string mensajeNoEncontrado = $"[ProcesarNotificacion] Pago no encontrado. " +
                        $"Orden: {resultado.NumeroOrden}, " +
                        $"Codigo respuesta: {resultado.CodigoRespuesta}, " +
                        $"Codigo autorizacion: {resultado.CodigoAutorizacion}, " +
                        $"Pago autorizado: {resultado.PagoAutorizado}";
                    _logService.LogError(mensajeNoEncontrado);
                    EnviarCorreoAlertaPago(
                        "Pago Redsys recibido pero NO encontrado en base de datos",
                        mensajeNoEncontrado,
                        resultado);
                    return false;
                }

                pago.CodigoRespuesta = resultado.CodigoRespuesta;
                pago.CodigoAutorizacion = resultado.CodigoAutorizacion;
                pago.FechaActualizacion = DateTime.Now;

                // 09/11/26: un enlace anulado (consulta de reembolso #734 o «Anular enlace» de Administración) ya no se puede abrir,
                // pero quien tenía la página de Redsys abierta antes de anularlo aún puede pagar. Ese dinero está cobrado: se apunta
                // como cualquier cobro y se avisa (ELMAH y correo a Administración) para que mire si hay que devolverlo. Si se
                // deniega, el enlace sigue anulado y no se regenera otro.
                DecisionNotificacionAnulado decisionAnulado = AnulacionEnlacesPago.DecidirNotificacion(pago.Estado, pago.Tipo, resultado.PagoAutorizado);
                if (decisionAnulado == DecisionNotificacionAnulado.DejarAnulado)
                {
                    await db.SaveChangesAsync().ConfigureAwait(false);
                    _logService.LogError($"[ProcesarNotificacion] Notificación denegada de un enlace anulado (Id {pago.Id}, orden {pago.NumeroOrden}): " +
                        "sigue anulado y no se regenera.");
                    return true;
                }
                if (decisionAnulado == DecisionNotificacionAnulado.CobrarYAvisar)
                {
                    string mensajeAnulado = $"[ProcesarNotificacion] El cliente {pago.Cliente?.Trim()} ha PAGADO el enlace {pago.Id} " +
                        $"({pago.Importe:0.00} EUR, «{pago.Descripcion?.Trim()}») que estaba ANULADO. Se apunta el cobro como cualquier otro; " +
                        "revise si el pedido ya se cobró por otro lado (reembolso) y hay que devolver el dinero.";
                    _logService.LogError(mensajeAnulado);
                    EnviarCorreoAlertaPago("Se ha pagado un enlace de pago que estaba anulado", mensajeAnulado, resultado);
                }

                if (resultado.PagoAutorizado)
                {
                    pago.Estado = Constantes.EstadosPagoTPV.AUTORIZADO;
                    await db.SaveChangesAsync().ConfigureAwait(false);

                    // NestoAPI#178: si Redsys ha tokenizado la tarjeta, se guarda para poder
                    // cobrar al cliente en el futuro sin que vuelva a meterla. Que esto falle no
                    // puede tirar el procesado del pago: el cobro ya está hecho.
                    GuardarTarjetaDeLaNotificacion(resultado, pago);

                    // Issue #143: Contabilizar con resiliencia - si falla, el correo debe enviarse igualmente
                    string errorContabilizacion = null;
                    // Carlos 02/12/26: lo que ha hecho la contabilización, para la fila «Contabilizado» del correo a Administración
                    ResultadoContabilizacionCobro resultadoContabilizacion = null;
                    bool reintentoProgramado = false;
                    try
                    {
                        // NestoAPI#436: el cobro de un pedido de la app NO va por el circuito del
                        // enlace de pago (que apunta un cobro contra el extracto del cliente): entra
                        // como Prepago del pedido, igual que hace CanalesExternos con PrestaShop, y
                        // se aplica al facturarlo. Contabilizarlo por los dos sitios seria contarlo
                        // dos veces.
                        resultadoContabilizacion = await AplicarCobroSegunDestino(pago, db).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        errorContabilizacion = ObtenerMensajeCompletoExcepcion(ex);
                        _logService.LogError($"[ProcesarNotificacion] Error al contabilizar cobro. Orden: {pago.NumeroOrden}, Error: {errorContabilizacion}", ex);
                        // Carlos 01/12/26 (PagoTPV F32B71C40222, 30/11/26: interbloqueo tras los 3 reintentos): además del correo,
                        // reintentos por Hangfire a los 5, 15 y 60 minutos, comprobando antes que nadie lo haya resuelto a mano.
                        reintentoProgramado = EncolarPrimerReintentoContabilizacion(pago);
                    }

                    // Issue #139/#142/#143: Correo post-cobro a administración (siempre, incluso si falló la contabilización)
                    // NestoAPI#436: en los pedidos de la app, solo si algo ha fallado. Son cobros
                    // online de una tienda: avisar a administracion de cada compra seria ruido, y
                    // el ruido acaba en que nadie mira el correo que si importa.
                    // NestoAPI#178: el alta de tarjeta (0 EUR) tampoco avisa: no hay cobro.
                    if (!EsCobroDeLaTienda(pago) || errorContabilizacion != null)
                    {
                        // Carlos 02/12/26: el correo sale DESPUÉS de contabilizar, así que dice dónde ha quedado el dinero.
                        EnviarCorreoPostCobro(pago, errorContabilizacion,
                            TextoContabilizacionTrasNotificacion(resultadoContabilizacion, errorContabilizacion, reintentoProgramado));
                    }

                    // NestoAPI#565: y quien creó el enlace lo ve en la campana de Nesto y en NestoApp
                    AvisarCobroEnAplicaciones(pago, errorContabilizacion);

                    // NestoAPI#679 (punto 3): si el pedido del enlace va en reparto contra reembolso, aviso a logística (Hangfire)
                    AvisarSiElEnvioVaContraReembolso(pago);

                    // NestoAPI#773: si el enlace es un cobro con tarjeta del reparto propio, la PDA que lo generó se entera ya (SignalR)
                    await AvisarCobroDelReparto(pago).ConfigureAwait(false);

                    // NestoAPI#611: si el enlace es el de una inscripción a un evento, la inscripción pasa a Pagada
                    await RegistrarCobroInscripcionEvento(pago).ConfigureAwait(false);
                }
                else
                {
                    pago.Estado = Constantes.EstadosPagoTPV.DENEGADO;
                    await db.SaveChangesAsync().ConfigureAwait(false);

                    // Issue #156: Regenerar enlace de pago si no se ha superado el límite de reintentos
                    try
                    {
                        await RegenerarPagoDenegado(pago, db).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logService.LogError($"[ProcesarNotificacion] Error al regenerar pago denegado. Orden: {pago.NumeroOrden}, Error: {ex.Message}", ex);
                    }
                }

                return true;
            }
        }

        /// <summary>
        /// NestoAPI#178: da de alta (o refresca) la tarjeta guardada del cliente con el token que
        /// viene en la notificación de un pago autorizado. Sin cliente no hay a quién asignarla y
        /// no se guarda nada.
        /// </summary>
        internal void GuardarTarjetaDeLaNotificacion(ResultadoValidacionNotificacion resultado, PagoTPV pago)
        {
            if (!resultado.TieneTokenTarjeta || string.IsNullOrWhiteSpace(pago.Cliente))
            {
                return;
            }

            // NestoAPI#728: con Apple Pay / Google Pay no se pide tokenizar; si aun así llegara un
            // token (sería del wallet, no de la tarjeta), no se guarda como tarjeta del cliente.
            if (!MetodosPagoRedsys.PermiteTokenizar(pago.MetodoPago))
            {
                return;
            }

            // Los últimos dígitos NO son obligatorios (01/09/26: el terminal no tiene activado el
            // envío de datos de tarjeta y el alta se perdió por un NOT NULL). Se deja rastro; la
            // notificación completa (ya no se loguea: el diagnóstico #445 se retiró el 04/09).
            if (string.IsNullOrWhiteSpace(resultado.UltimosDigitosTarjeta))
            {
                _logService.LogError($"[Tarjetas] La notificación de la orden {pago.NumeroOrden} trae token pero " +
                    $"no el número de tarjeta (el terminal no manda datos de tarjeta). La tarjeta se guarda " +
                    $"igualmente como '{TarjetaCliente.Describir(resultado.MarcaTarjeta, null, resultado.FechaCaducidadTarjeta)}'.");
            }

            try
            {
                _tarjetaStore.GuardarOActualizar(new TarjetaCliente
                {
                    Empresa = pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO,
                    Cliente = pago.Cliente?.Trim(),
                    Contacto = pago.Contacto?.Trim(),
                    TokenRedsys = resultado.TokenTarjeta,
                    CofTxnId = resultado.CofTxnId,
                    UltimosDigitos = resultado.UltimosDigitosTarjeta,
                    TipoTarjeta = resultado.TipoTarjeta,
                    MarcaTarjeta = resultado.MarcaTarjeta,
                    FechaCaducidad = resultado.FechaCaducidadTarjeta,
                    UsuarioCreacion = pago.Usuario
                });
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Tarjetas] No se pudo guardar el token de la tarjeta del " +
                    $"cliente {pago.Cliente?.Trim()} (orden {pago.NumeroOrden}): {ex.Message}", ex);
            }
        }

        /// <summary>
        /// NestoAPI#178: arranca el alta de una tarjeta SIN cobro — una autorización de 0 EUR en
        /// la pasarela, con autenticación fuerte del cliente y tokenización. Es el pago inicial
        /// (CIT, COF_INI=S) que ampara los cobros con token posteriores; con esto el PRIMER
        /// pedido del cliente ya puede ir por el flujo cobrar-primero, sin el hueco de "pedido
        /// creado y pasarela KO".
        ///
        /// <para>Requiere que el terminal tenga habilitadas las operaciones de importe 0; si el
        /// banco no las activa, el plan B es una preautorización de 1 EUR anulada.</para>
        /// </summary>
        public async Task<RespuestaIniciarPago> IniciarAltaTarjeta(SolicitudAltaTarjeta solicitud, string usuario)
        {
            if (string.IsNullOrWhiteSpace(solicitud?.Cliente))
            {
                throw new ArgumentException("El alta de tarjeta necesita un cliente");
            }

            string urlBase = "https://api.nuevavision.es";

            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosTPVVirtual(
                0m,
                "Alta de tarjeta",
                solicitud.Correo,
                solicitud.Cliente,
                urlBase + "/api/Pagos/NotificacionRedsys",
                solicitud.UrlOk ?? urlBase + "/pago/ok.html",
                solicitud.UrlKo ?? urlBase + "/pago/ko.html",
                metodoPago: "C", // solo tarjeta: Bizum no deja token
                solicitarToken: true);

            using (NVEntities db = new NVEntities())
            {
                var pago = new PagoTPV
                {
                    NumeroOrden = parametros.NumeroOrden,
                    Tipo = Constantes.TiposPagoTPV.ALTA_TARJETA,
                    Empresa = solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO,
                    Cliente = solicitud.Cliente,
                    Contacto = solicitud.Contacto,
                    Importe = 0m,
                    Descripcion = "Alta de tarjeta",
                    Correo = solicitud.Correo,
                    Estado = Constantes.EstadosPagoTPV.PENDIENTE,
                    FechaCreacion = DateTime.Now,
                    Usuario = usuario,
                    TokenAcceso = Guid.NewGuid()
                };
                db.PagosTPV.Add(pago);
                await db.SaveChangesAsync().ConfigureAwait(false);

                return new RespuestaIniciarPago
                {
                    IdPago = pago.Id,
                    UrlRedsys = _redsysService.UrlFormularioRedsys,
                    Ds_SignatureVersion = parametros.Ds_SignatureVersion,
                    Ds_MerchantParameters = parametros.Ds_MerchantParameters,
                    Ds_Signature = parametros.Ds_Signature,
                    TokenAcceso = pago.TokenAcceso
                };
            }
        }

        /// <summary>
        /// NestoAPI#178: es una autorización de 0 EUR solo para tokenizar? No mueve dinero: ni
        /// contabiliza, ni prepago, ni correos — solo la fila de TarjetasClientes.
        /// </summary>
        internal static bool EsAltaTarjeta(PagoTPV pago)
        {
            return pago != null
                && string.Equals(pago.Tipo?.Trim(), Constantes.TiposPagoTPV.ALTA_TARJETA, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// NestoAPI#178: la tarjeta guardada con ese id SI es de ese cliente y se puede usar;
        /// null en cualquier otro caso (misma respuesta si no existe que si es de otro).
        /// </summary>
        public TarjetaCliente TarjetaGuardadaDe(string empresa, string cliente, int tarjetaId)
        {
            TarjetaCliente tarjeta = _tarjetaStore.ObtenerPorId(tarjetaId);
            if (tarjeta == null
                || !tarjeta.Usable
                || !string.Equals(tarjeta.Cliente?.Trim(), cliente?.Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(tarjeta.Empresa?.Trim(), (empresa ?? Empresas.EMPRESA_POR_DEFECTO).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return tarjeta;
        }

        /// <summary>
        /// NestoAPI#178/#181: cobro directo y síncrono con una tarjeta guardada. Al contrario que
        /// el flujo de pasarela (crear pedido -> cobrar -> esperar la notificación), aquí el
        /// resultado se sabe en el momento, y eso permite el flujo que quiere la app: cobrar
        /// PRIMERO y crear el pedido solo si el cobro se autoriza (KO = no se crea nada).
        ///
        /// <para>El PagoTPV se crea sin Documento (el pedido aún no existe); cuando el pedido se
        /// crea, <see cref="AplicarCobroAlPedido"/> lo enlaza y apunta el Prepago.</para>
        /// </summary>
        public async Task<ResultadoCobroTarjetaGuardada> CobrarConTarjetaGuardada(SolicitudCobroTarjetaGuardada solicitud, string usuario)
        {
            if (solicitud == null || solicitud.Importe <= 0)
            {
                throw new ArgumentException("El importe debe ser mayor que cero");
            }

            TarjetaCliente tarjeta = _tarjetaStore.ObtenerPorId(solicitud.TarjetaId);
            if (tarjeta == null
                || !string.Equals(tarjeta.Cliente?.Trim(), solicitud.Cliente?.Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(tarjeta.Empresa?.Trim(), solicitud.Empresa?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                // La misma respuesta si no existe que si es de otro: no se filtra qué ids hay
                return new ResultadoCobroTarjetaGuardada
                {
                    Autorizado = false,
                    MensajeError = "No encontramos esa tarjeta guardada. Elige otra forma de pago."
                };
            }
            if (!tarjeta.Usable)
            {
                string motivo = tarjeta.Caducada
                    ? $"La tarjeta ({tarjeta.Descripcion}) está caducada."
                    : $"La tarjeta ({tarjeta.Descripcion}) no se puede usar ahora mismo.";
                return new ResultadoCobroTarjetaGuardada
                {
                    Autorizado = false,
                    UltimosDigitos = tarjeta.UltimosDigitos,
                    Descripcion = tarjeta.Descripcion,
                    MensajeError = motivo + " Paga con otra tarjeta para volver a activarla."
                };
            }

            solicitud.Descripcion = FormateadorConcepto.Normalizar(solicitud.Descripcion);

            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosCobroConToken(
                solicitud.Importe,
                solicitud.Descripcion,
                solicitud.Cliente,
                tarjeta.TokenRedsys,
                tarjeta.CofTxnId);

            int idPago;
            using (NVEntities db = new NVEntities())
            {
                var pago = new PagoTPV
                {
                    NumeroOrden = parametros.NumeroOrden,
                    Tipo = Constantes.TiposPagoTPV.PEDIDO_APP,
                    Empresa = solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO,
                    Cliente = solicitud.Cliente,
                    Contacto = solicitud.Contacto,
                    Importe = solicitud.Importe,
                    Descripcion = solicitud.Descripcion,
                    Estado = Constantes.EstadosPagoTPV.PENDIENTE,
                    FechaCreacion = DateTime.Now,
                    Usuario = usuario,
                    TokenAcceso = Guid.NewGuid()
                };
                db.PagosTPV.Add(pago);
                await db.SaveChangesAsync().ConfigureAwait(false);
                idPago = pago.Id;
            }

            RespuestaRedsys respuesta;
            try
            {
                respuesta = await _redsysService.EnviarPeticionREST(parametros).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await ActualizarEstadoCobro(idPago, Constantes.EstadosPagoTPV.DENEGADO, null, null).ConfigureAwait(false);
                _logService.LogError($"[Tarjetas] Error al cobrar con tarjeta guardada. Orden: {parametros.NumeroOrden}, Error: {ex.Message}", ex);
                return new ResultadoCobroTarjetaGuardada
                {
                    Autorizado = false,
                    IdPago = idPago,
                    NumeroOrden = parametros.NumeroOrden,
                    UltimosDigitos = tarjeta.UltimosDigitos,
                    Descripcion = tarjeta.Descripcion,
                    // Redsys rechazó la petición sin procesarla (SIS0xxx): el código va aparte
                    // para que el que cobra pueda caer al plan B si es el SIS0883 del terminal.
                    CodigoErrorRedsys = (ex as RedsysRestException)?.ErrorCode,
                    MensajeError = "No hemos podido conectar con el banco. Inténtalo de nuevo en unos minutos."
                };
            }

            bool autorizado = int.TryParse(respuesta?.Ds_Response, out int codigo) && codigo >= 0 && codigo <= 99;

            await ActualizarEstadoCobro(idPago,
                autorizado ? Constantes.EstadosPagoTPV.AUTORIZADO : Constantes.EstadosPagoTPV.DENEGADO,
                respuesta?.Ds_Response,
                respuesta?.Ds_AuthorisationCode).ConfigureAwait(false);

            try
            {
                _tarjetaStore.RegistrarUso(tarjeta.Id, autorizado);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Tarjetas] No se pudo registrar el uso de la tarjeta {tarjeta.Id}: {ex.Message}", ex);
            }

            return new ResultadoCobroTarjetaGuardada
            {
                Autorizado = autorizado,
                IdPago = idPago,
                NumeroOrden = parametros.NumeroOrden,
                CodigoRespuesta = respuesta?.Ds_Response,
                UltimosDigitos = tarjeta.UltimosDigitos,
                Descripcion = tarjeta.Descripcion,
                MensajeError = autorizado
                    ? null
                    : $"El banco no ha autorizado el cobro en la tarjeta ({tarjeta.Descripcion}). " +
                      "Puedes intentarlo con otra tarjeta."
            };
        }

        #region EMV 3DS 2 (NestoAPI#181)

        internal const string URL_BASE_API = "https://api.nuevavision.es";
        private static string UrlNotificacionRedsys => URL_BASE_API + "/api/Pagos/NotificacionRedsys";

        /// <summary>
        /// NestoAPI#181: el pago y la tarjeta con los que trabaja el flujo 3DS. Todo lo que
        /// importa (importe, cliente, número de orden) sale del PagoTPV, no del navegador: el
        /// único dato que viene de fuera es el token de acceso, que es el que da permiso.
        /// </summary>
        private class Contexto3DS
        {
            public PagoTPV Pago { get; set; }
            public TarjetaCliente Tarjeta { get; set; }
        }

        private async Task<Contexto3DS> CargarContexto3DS(Guid tokenAcceso, int tarjetaId)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV
                    .FirstOrDefaultAsync(p => p.TokenAcceso == tokenAcceso)
                    .ConfigureAwait(false);

                if (pago == null || pago.Estado == Constantes.EstadosPagoTPV.AUTORIZADO)
                {
                    // Un pago ya cobrado no se vuelve a cobrar aunque alguien reabra la página
                    return null;
                }

                // La tarjeta tiene que ser del cliente de ESTE pago: con esto, el id de tarjeta
                // puede viajar por la URL sin que sirva para cobrar en la tarjeta de otro.
                TarjetaCliente tarjeta = TarjetaGuardadaDe(pago.Empresa, pago.Cliente, tarjetaId);
                if (tarjeta == null || !tarjeta.Usable)
                {
                    return null;
                }

                return new Contexto3DS { Pago = pago, Tarjeta = tarjeta };
            }
        }

        /// <summary>
        /// NestoAPI#181, paso 1: pregunta a Redsys qué sabe hacer la tarjeta. Si no soporta
        /// EMV 3DS 2 devuelve el formulario de la pasarela de siempre para que la página lo
        /// envíe: el cliente paga igual, solo que viendo la pasarela.
        /// </summary>
        public async Task<InicioAutenticacion3DS> Iniciar3DS(Guid tokenAcceso, int tarjetaId)
        {
            Contexto3DS contexto = await CargarContexto3DS(tokenAcceso, tarjetaId).ConfigureAwait(false);
            if (contexto == null)
            {
                return new InicioAutenticacion3DS
                {
                    Soporta3DS2 = false,
                    Motivo = "El pago no existe, ya está cobrado o la tarjeta no es utilizable"
                };
            }

            try
            {
                ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosInicio3DS(
                    contexto.Pago.Importe,
                    contexto.Pago.NumeroOrden,
                    contexto.Pago.Descripcion,
                    contexto.Tarjeta.TokenRedsys,
                    contexto.Tarjeta.CofTxnId,
                    UrlNotificacionRedsys);

                RespuestaRedsys respuesta = await _redsysService.EnviarPeticionREST(parametros).ConfigureAwait(false);
                JObject emv3ds = RedsysService.Emv3DSDe(respuesta);
                string protocolVersion = emv3ds?["protocolVersion"]?.ToString();

                if (!SoportaEmv3DS2(protocolVersion))
                {
                    return ConPasarelaClasica(contexto,
                        $"La tarjeta no soporta EMV 3DS 2 (protocolVersion '{protocolVersion}')");
                }

                string transId = emv3ds["threeDSServerTransID"]?.ToString();
                string metodoUrl = emv3ds["threeDSMethodURL"]?.ToString();

                return new InicioAutenticacion3DS
                {
                    Soporta3DS2 = true,
                    ProtocolVersion = protocolVersion,
                    ThreeDSServerTransID = transId,
                    ThreeDSMethodURL = metodoUrl,
                    ThreeDSMethodData = string.IsNullOrWhiteSpace(metodoUrl)
                        ? null
                        : ConstruirMethodData(transId, UrlMetodo3DS(tokenAcceso))
                };
            }
            catch (Exception ex)
            {
                // Que no se pueda autenticar por REST no puede dejar al cliente sin pagar
                _logService.LogError($"[3DS] No se pudo iniciar la autenticación del pago " +
                    $"{contexto.Pago.NumeroOrden}: {ex.Message}", ex);
                return ConPasarelaClasica(contexto, ex.Message);
            }
        }

        /// <summary>
        /// NestoAPI#181, paso 2: autentica. O sale autorizado sin que el cliente vea nada
        /// (frictionless) o el emisor pide desafío y hay que pintárselo.
        /// </summary>
        public async Task<ResultadoAutenticacion3DS> Autenticar3DS(Guid tokenAcceso, int tarjetaId,
            PeticionAutenticacion3DS peticion)
        {
            Contexto3DS contexto = await CargarContexto3DS(tokenAcceso, tarjetaId).ConfigureAwait(false);
            if (contexto == null || peticion == null)
            {
                return Denegado("No hemos podido continuar con el pago. Inténtalo de nuevo.");
            }

            peticion.NotificationURL = UrlReto3DS(tokenAcceso, tarjetaId, peticion.ProtocolVersion);

            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosAutenticacion3DS(
                contexto.Pago.Importe,
                contexto.Pago.NumeroOrden,
                contexto.Pago.Descripcion,
                contexto.Tarjeta.TokenRedsys,
                contexto.Tarjeta.CofTxnId,
                UrlNotificacionRedsys,
                peticion);

            return await EnviarYInterpretar3DS(parametros, contexto, peticion.ProtocolVersion).ConfigureAwait(false);
        }

        /// <summary>
        /// NestoAPI#181, paso 3: cierra el desafío con el cres que ha dejado el emisor.
        /// </summary>
        public async Task<ResultadoAutenticacion3DS> ResolverReto3DS(Guid tokenAcceso, int tarjetaId,
            string protocolVersion, string cres)
        {
            Contexto3DS contexto = await CargarContexto3DS(tokenAcceso, tarjetaId).ConfigureAwait(false);
            if (contexto == null || string.IsNullOrWhiteSpace(cres))
            {
                return Denegado("No hemos podido confirmar la autenticación con tu banco.");
            }

            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosRespuestaReto3DS(
                contexto.Pago.Importe,
                contexto.Pago.NumeroOrden,
                contexto.Pago.Descripcion,
                contexto.Tarjeta.TokenRedsys,
                contexto.Tarjeta.CofTxnId,
                UrlNotificacionRedsys,
                protocolVersion,
                cres);

            return await EnviarYInterpretar3DS(parametros, contexto, protocolVersion).ConfigureAwait(false);
        }

        /// <summary>
        /// El núcleo común de los pasos 2 y 3: manda la petición y traduce la respuesta a
        /// autorizado / denegado / hay que retar.
        ///
        /// <para>Aplicar el cobro al pedido (el prepago) lo sigue haciendo la notificación de
        /// Redsys (ProcesarNotificacion), igual que en el pago por redirección. Lo que sí se
        /// escribe aquí es el ESTADO del pago, porque la respuesta REST del banco ya lo dice y
        /// esperar a la notificación abría una carrera: en el flujo cobrar-primero (TNV#68) la
        /// app pide crear el pedido en cuanto ve el pago autorizado, y con el PagoTPV todavía en
        /// "Pendiente" el pedido se le rechazaría a un cliente que sí ha pagado. Escribirlo dos
        /// veces no molesta: ProcesarNotificacion es idempotente.</para>
        /// </summary>
        private async Task<ResultadoAutenticacion3DS> EnviarYInterpretar3DS(
            ParametrosRedsysFirmados parametros, Contexto3DS contexto, string protocolVersion)
        {
            RespuestaRedsys respuesta;
            try
            {
                respuesta = await _redsysService.EnviarPeticionREST(parametros).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[3DS] Error autenticando el pago {contexto.Pago.NumeroOrden}: {ex.Message}", ex);
                return Denegado("No hemos podido conectar con el banco. Inténtalo de nuevo en unos minutos.");
            }

            JObject emv3ds = RedsysService.Emv3DSDe(respuesta);
            if (string.Equals(emv3ds?["threeDSInfo"]?.ToString(), "ChallengeRequest", StringComparison.OrdinalIgnoreCase))
            {
                return new ResultadoAutenticacion3DS
                {
                    Estado = EstadoAutenticacion3DS.RetoRequerido,
                    AcsUrl = emv3ds["acsURL"]?.ToString(),
                    Creq = emv3ds["creq"]?.ToString(),
                    ProtocolVersion = emv3ds["protocolVersion"]?.ToString() ?? protocolVersion
                };
            }

            bool autorizado = int.TryParse(respuesta?.Ds_Response, out int codigo) && codigo >= 0 && codigo <= 99;

            // El desafio no ha terminado: solo se escribe cuando el banco ya ha dicho si o no.
            await ActualizarEstadoCobro(contexto.Pago.Id,
                autorizado ? Constantes.EstadosPagoTPV.AUTORIZADO : Constantes.EstadosPagoTPV.DENEGADO,
                respuesta?.Ds_Response,
                respuesta?.Ds_AuthorisationCode).ConfigureAwait(false);

            return new ResultadoAutenticacion3DS
            {
                Estado = autorizado ? EstadoAutenticacion3DS.Autorizado : EstadoAutenticacion3DS.Denegado,
                CodigoRespuesta = respuesta?.Ds_Response,
                CodigoAutorizacion = respuesta?.Ds_AuthorisationCode,
                ProtocolVersion = protocolVersion,
                MensajeError = autorizado
                    ? null
                    : $"El banco no ha autorizado el pago con la tarjeta ({contexto.Tarjeta.Descripcion})."
            };
        }

        /// <summary>
        /// Redsys responde "NO_3DS_v2" cuando la tarjeta no está en el protocolo. Se acepta solo
        /// lo que empieza por "2.": cualquier otra cosa se trata como que no se puede autenticar
        /// por REST, y se cae a la pasarela.
        /// </summary>
        internal static bool SoportaEmv3DS2(string protocolVersion)
        {
            return !string.IsNullOrWhiteSpace(protocolVersion)
                && protocolVersion.Trim().StartsWith("2.", StringComparison.Ordinal);
        }

        private InicioAutenticacion3DS ConPasarelaClasica(Contexto3DS contexto, string motivo)
        {
            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosTPVVirtual(
                contexto.Pago.Importe,
                contexto.Pago.Descripcion,
                contexto.Pago.Correo,
                contexto.Pago.Cliente,
                UrlNotificacionRedsys,
                URL_BASE_API + "/pago/ok.html",
                URL_BASE_API + "/pago/ko.html",
                metodoPago: null,
                numeroOrdenExistente: contexto.Pago.NumeroOrden,
                solicitarToken: false,
                tokenTarjeta: contexto.Tarjeta.TokenRedsys,
                cofTxnId: contexto.Tarjeta.CofTxnId);

            return new InicioAutenticacion3DS
            {
                Soporta3DS2 = false,
                Motivo = motivo,
                FormularioClasico = new FormularioRedsysClasico
                {
                    Url = _redsysService.UrlFormularioRedsys,
                    Ds_SignatureVersion = parametros.Ds_SignatureVersion,
                    Ds_MerchantParameters = parametros.Ds_MerchantParameters,
                    Ds_Signature = parametros.Ds_Signature
                }
            };
        }

        private static ResultadoAutenticacion3DS Denegado(string mensaje)
        {
            return new ResultadoAutenticacion3DS
            {
                Estado = EstadoAutenticacion3DS.Denegado,
                MensajeError = mensaje
            };
        }

        /// <summary>
        /// El threeDSMethodData que la página postea al emisor: base64 (sin relleno, en URL-safe
        /// como pide la especificación) del transId y de la URL donde avisarnos.
        /// </summary>
        internal static string ConstruirMethodData(string threeDSServerTransID, string urlNotificacionMetodo)
        {
            JObject datos = new JObject
            {
                ["threeDSServerTransID"] = threeDSServerTransID,
                ["threeDSMethodNotificationURL"] = urlNotificacionMetodo
            };

            string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(datos.ToString(Formatting.None)));
            return base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal static string UrlPagina3DS(Guid tokenAcceso, int tarjetaId)
        {
            return $"{URL_BASE_API}/pago3ds/{tokenAcceso}/{tarjetaId}";
        }

        private static string UrlMetodo3DS(Guid tokenAcceso)
        {
            return $"{URL_BASE_API}/pago3ds/{tokenAcceso}/metodo";
        }

        /// <summary>
        /// La URL donde el ACS deja el cres. La version del protocolo va en la query porque el
        /// emisor solo devuelve el cres, y el paso 3 la necesita para cerrar la autenticacion.
        /// </summary>
        private static string UrlReto3DS(Guid tokenAcceso, int tarjetaId, string protocolVersion)
        {
            return $"{URL_BASE_API}/pago3ds/{tokenAcceso}/{tarjetaId}/reto" +
                $"?pv={HttpUtility.UrlEncode(protocolVersion ?? string.Empty)}";
        }

        #endregion

        /// <summary>
        /// NestoAPI#178: enlaza un cobro con tarjeta guardada con el pedido recién creado y apunta
        /// el Prepago (el mismo circuito que los cobros de pasarela de la app, NestoAPI#436).
        /// </summary>
        public async Task AplicarCobroAlPedido(int idPago, int pedido)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV.FirstOrDefaultAsync(p => p.Id == idPago).ConfigureAwait(false);
                if (pago == null)
                {
                    throw new InvalidOperationException($"No existe el pago {idPago} para aplicarlo al pedido {pedido}");
                }
                pago.Documento = pedido.ToString();
                pago.FechaActualizacion = DateTime.Now;
                await db.SaveChangesAsync().ConfigureAwait(false);
                await AnadirPrepagoAlPedido(pago, db).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// TNV#68: toma el cobro del carrito para el pedido que se va a crear, y lo deja marcado
        /// para que no lo pueda usar ningún otro.
        ///
        /// <para>Comprueba lo único que importa: que ese cobro existe, que es un cobro de carrito,
        /// que es de ESTE cliente (el del JWT, no el que diga la petición), que el banco lo
        /// autorizó, que no está caducado y que no se ha usado ya. El pedido no se crea si algo
        /// de eso falla, que es justamente lo que evita el pedido fantasma del 925607.</para>
        ///
        /// <para>La marca se pone con un UPDATE condicional, no leyendo y luego escribiendo: dos
        /// peticiones simultáneas con el mismo cobro (un reintento de la app sobre una llamada que
        /// sí había llegado) crearían dos pedidos y aplicarían el mismo dinero a los dos. Gana la
        /// primera; la segunda se encuentra el cobro tomado y no crea nada.</para>
        /// </summary>
        public async Task<ReservaCobroCarrito> ReservarCobroCarrito(int idPago, string empresa, string cliente)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == idPago)
                    .ConfigureAwait(false);

                ReservaCobroCarrito comprobacion = ComprobarCobroCarrito(pago, empresa, cliente, DateTime.Now);
                if (!comprobacion.Valido)
                {
                    if (comprobacion.HayQueDevolver)
                    {
                        // Cobrado hace demasiado y sin pedido: el dinero vuelve aquí mismo, sin
                        // esperar al job. Lo prometido en el mensaje se cumple en el acto.
                        _ = await DevolverCobro(pago.Id, "cobro de carrito caducado sin pedido (TNV#68)")
                            .ConfigureAwait(false);
                    }
                    return comprobacion;
                }

                int reservados = await db.Database.ExecuteSqlCommandAsync(
                    "UPDATE dbo.PagosTPV SET Documento = @p1, FechaActualizacion = GETDATE() " +
                    "WHERE Id = @p0 AND Estado = @p2 AND (Documento IS NULL OR LTRIM(RTRIM(Documento)) = '')",
                    idPago, MARCA_COBRO_RESERVADO, Constantes.EstadosPagoTPV.AUTORIZADO)
                    .ConfigureAwait(false);

                if (reservados == 0)
                {
                    return ReservaCobroCarrito.No("Ese pago ya corresponde a un pedido. Míralo en «Mis pedidos» " +
                        "antes de volver a comprar, para no pagarlo dos veces.");
                }

                return new ReservaCobroCarrito
                {
                    Valido = true,
                    IdPago = pago.Id,
                    NumeroOrden = pago.NumeroOrden,
                    Importe = pago.Importe
                };
            }
        }

        /// <summary>
        /// TNV#68: las reglas de si un cobro de carrito sirve para crear un pedido, separadas de
        /// la base de datos para poder probarlas. El caso que las motiva es el del 925607: pago
        /// DENEGADO (código 9915, cancelación del usuario) y pedido creado igualmente.
        /// </summary>
        internal static ReservaCobroCarrito ComprobarCobroCarrito(PagoTPV pago, string empresa,
            string cliente, DateTime ahora)
        {
            // La misma respuesta si no existe que si es de otro cliente: no se filtra qué cobros
            // hay ni de quién son.
            if (pago == null
                || !EsCobroDeCarrito(pago)
                || !string.Equals(pago.Cliente?.Trim(), cliente?.Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(pago.Empresa?.Trim(), (empresa ?? Empresas.EMPRESA_POR_DEFECTO).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return ReservaCobroCarrito.No("No encontramos el pago de este pedido. Vuelve a intentarlo desde el carrito.");
            }

            ProveedorCobroCarrito proveedor = ProveedorCobroCarrito.De(pago);

            if (!string.Equals(pago.Estado?.Trim(), Constantes.EstadosPagoTPV.AUTORIZADO, StringComparison.OrdinalIgnoreCase))
            {
                // Aquí es donde se corta el pedido fantasma: el banco no ha dicho que sí.
                // NestoAPI#663: con Aplázame, «Autorizado» es que Aplázame lo aprobó y se lo confirmamos.
                return ReservaCobroCarrito.No(proveedor == ProveedorCobroCarrito.Aplazame
                    ? "Aplázame no ha aprobado el pago, así que no hemos creado el pedido ni se le ha cobrado nada. " +
                      "Su carrito sigue igual: puede intentarlo de nuevo."
                    : "El banco no ha confirmado el pago, así que no hemos creado el pedido " +
                      "ni te hemos cobrado nada. Tu carrito sigue igual: puedes intentarlo de nuevo.");
            }

            if (!string.IsNullOrWhiteSpace(pago.Documento))
            {
                return ReservaCobroCarrito.No("Ese pago ya corresponde a un pedido. Míralo en «Mis pedidos» " +
                    "antes de volver a comprar, para no pagarlo dos veces.");
            }

            // NestoAPI#663: Redsys cuenta desde el cobro (30 min); Aplázame, desde que lo confirmamos (2 h)
            if (proveedor.CaducaEl(pago) < ahora)
            {
                // No se crea el pedido con un cobro de hace horas: los precios y el stock que se
                // cobraron ya no tienen por qué ser los de ahora. Se devuelve el dinero.
                return new ReservaCobroCarrito
                {
                    Valido = false,
                    HayQueDevolver = true,
                    Motivo = proveedor == ProveedorCobroCarrito.Aplazame
                        ? "Ha pasado demasiado tiempo desde que Aplázame aprobó el pago. Lo hemos cancelado, así que no " +
                          "se le cobrará nada, y puede volver a hacer el pedido."
                        : "Ha pasado demasiado tiempo desde el pago. " +
                          "Te devolvemos el importe y puedes volver a hacer el pedido."
                };
            }

            return new ReservaCobroCarrito
            {
                Valido = true,
                IdPago = pago.Id,
                NumeroOrden = pago.NumeroOrden,
                Importe = pago.Importe
            };
        }

        /// <summary>
        /// TNV#68: cuánto vale un cobro de carrito sin pedido. Es el tiempo que puede pasar entre
        /// que el banco autoriza y la app pide crear el pedido: lo normal es un segundo, y media
        /// hora ya es que algo se torció.
        /// </summary>
        internal const int MINUTOS_VALIDEZ_COBRO_CARRITO = 30;

        /// <summary>
        /// TNV#68: lo que se escribe en Documento mientras el pedido se está creando. No es un
        /// número de pedido, así que <see cref="EsPagoDePedido"/> lo descarta y la notificación de
        /// Redsys no intenta apuntarle ningún prepago; y ocupa el hueco, que es lo que impide que
        /// dos peticiones a la vez usen el mismo cobro. Caben 10 caracteres en la columna.
        /// </summary>
        internal const string MARCA_COBRO_RESERVADO = "RESERVADO";

        /// <summary>
        /// NestoAPI#178: devuelve un cobro hecho con tarjeta guardada. Es la red de seguridad del
        /// flujo cobrar-primero: si el pedido no se llega a crear, el dinero vuelve. Devuelve true
        /// si Redsys acepta la devolución.
        /// </summary>
        public async Task<bool> DevolverCobro(int idPago, string motivo)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV.FirstOrDefaultAsync(p => p.Id == idPago).ConfigureAwait(false);
                if (pago == null)
                {
                    return false;
                }

                // NestoAPI#663: un cobro de Aplázame no se devuelve por Redsys: se cancela en Aplázame (no está capturado).
                // Es el mismo punto de entrada para que el flujo del carrito (importe cambiado, pedido que no sale,
                // cobro caducado, huérfanos) no tenga que saber de qué proveedor es el cobro.
                if (ProveedorCobroCarrito.EsAplazame(pago))
                {
                    return await CrearServicioAplazame().Cancelar(pago.Id, motivo).ConfigureAwait(false);
                }

                ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosDevolucion(pago.Importe, pago.NumeroOrden);
                bool devuelto;
                try
                {
                    RespuestaRedsys respuesta = await _redsysService.EnviarPeticionREST(parametros).ConfigureAwait(false);
                    // 0900 = devolución aceptada
                    devuelto = string.Equals(respuesta?.Ds_Response?.Trim(), "0900", StringComparison.Ordinal);
                }
                catch (Exception ex)
                {
                    _logService.LogError($"[Tarjetas] Error al devolver el cobro {pago.NumeroOrden}: {ex.Message}", ex);
                    devuelto = false;
                }

                if (devuelto)
                {
                    pago.Estado = Constantes.EstadosPagoTPV.DEVUELTO;
                    pago.FechaActualizacion = DateTime.Now;
                    await db.SaveChangesAsync().ConfigureAwait(false);
                }

                _logService.LogError($"[Tarjetas] Cobro {pago.NumeroOrden} ({pago.Importe:N2} EUR, cliente " +
                    $"{pago.Cliente?.Trim()}): {motivo}. Devolución {(devuelto ? "ACEPTADA" : "FALLIDA: revisar en el panel de Redsys")}.");

                return devuelto;
            }
        }

        private async Task ActualizarEstadoCobro(int idPago, string estado, string codigoRespuesta, string codigoAutorizacion)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV.FirstOrDefaultAsync(p => p.Id == idPago).ConfigureAwait(false);
                if (pago == null)
                {
                    return;
                }
                pago.Estado = estado;
                pago.CodigoRespuesta = codigoRespuesta;
                pago.CodigoAutorizacion = codigoAutorizacion;
                pago.FechaActualizacion = DateTime.Now;
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Carlos 01/12/26: el camino del dinero de un cobro autorizado según su destino. Lo usan la notificación de Redsys y su
        /// reintento (<see cref="ReintentoContabilizacionCobroTPV"/>), para que el reintento haga exactamente lo mismo.
        /// </summary>
        /// <returns>Carlos 02/12/26: dónde ha quedado el dinero (para la fila «Contabilizado» del correo a Administración). Si falla, lanza.</returns>
        internal async Task<ResultadoContabilizacionCobro> AplicarCobroSegunDestino(PagoTPV pago, NVEntities db)
        {
            // NestoAPI#436: el cobro de un pedido de la app NO va por el circuito del enlace de pago (que apunta un cobro contra el
            // extracto del cliente): entra como Prepago del pedido y se aplica al facturarlo. Contabilizarlo por los dos sitios
            // sería contarlo dos veces. NestoAPI#728: el destino depende del Tipo del pago, NUNCA del método (tarjeta, Bizum,
            // Apple Pay o Google Pay): todos son cobros por el mismo terminal y entran igual. Ver DestinoDelCobro.
            DestinoCobro destino = DestinoDelCobro(pago);
            if (destino == DestinoCobro.Ninguno)
            {
                // NestoAPI#178: 0 EUR solo para tokenizar. El token ya está guardado (GuardarTarjetaDeLaNotificacion); no hay
                // dinero que apuntar.
                return new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.NoAplica };
            }
            else if (destino == DestinoCobro.PrepagoPedido)
            {
                int pedidoApp = await AnadirPrepagoAlPedido(pago, db).ConfigureAwait(false);
                return new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.PrepagoPedido, PedidoPrepago = pedidoApp, PedidoRelacionado = pedidoApp };
            }
            else if (destino == DestinoCobro.PendienteDeCrearPedido)
            {
                // TNV#68: cobro de la tienda que todavía no tiene pedido al que pertenecer (el del carrito, que se cobra ANTES de
                // crearlo). No hay nada que apuntar aquí: el prepago lo pone AplicarCobroAlPedido cuando la app pide crear el
                // pedido, que es el único momento en que se sabe a qué pedido corresponde este dinero. Lo que NO puede pasar es caer
                // en ContabilizarCobro y apuntarlo contra el extracto, porque luego se contaría otra vez como prepago.
                return new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.NoAplica };
            }
            else
            {
                // A6 (11/12/26): el enlace que paga un recibo ya liquidado se reserva a ese recibo (antes que el prepago y que a cuenta)
                ResultadoContabilizacionCobro reservado = await CobrarEnlaceEfectoLiquidado(pago).ConfigureAwait(false);
                if (reservado != null)
                {
                    return reservado;
                }
                // NestoAPI#849 (corte 2, 01/12/26): el enlace de un pedido sin facturar, al prepago de ese pedido (con el interruptor)
                (int? pedidoPrepago, int? pedidoRelacionado) = await DecidirPrepagoDelEnlace(pago, db).ConfigureAwait(false);
                if (pedidoPrepago.HasValue)
                {
                    await AnadirPrepagoDelEnlace(pago, db, pedidoPrepago.Value).ConfigureAwait(false);
                    return new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.PrepagoPedido, PedidoPrepago = pedidoPrepago, PedidoRelacionado = pedidoPrepago };
                }
                ResultadoContabilizacionCobro resultado = await ContabilizarCobro(pago).ConfigureAwait(false);
                resultado.PedidoRelacionado = pedidoRelacionado ?? resultado.PedidoRelacionado;
                return resultado;
            }
        }

        // ---------- A6 (Carlos 11/12/26): enlace de pago de un efecto ya liquidado ----------

        /// <summary>A6: id del PagoTPV → el efecto ya liquidado que paga (PagosTPV.EfectoLiquidado). Sustituible en tests.</summary>
        internal Func<int, int?> LeerEfectoLiquidadoEnlace { get; set; } = id =>
        {
            using (var db = new NVEntities())
            {
                return ColumnaEfectoLiquidadoPagosTPV.De(db, id);
            }
        };

        /// <summary>A6: ¿está la columna PagosTPV.EfectoLiquidado? Sustituible en tests.</summary>
        internal Func<bool> HayColumnaEfectoLiquidado { get; set; } = () =>
        {
            using (var db = new NVEntities())
            {
                return ColumnaEfectoLiquidadoPagosTPV.Existe(db);
            }
        };

        /// <summary>A6: (id del PagoTPV, nº de orden del efecto) → guardado. Sustituible en tests.</summary>
        internal Func<int, int, Task<bool>> GuardarEfectoLiquidadoEnlaceEnBd { get; set; } = async (id, numOrden) =>
        {
            using (var db = new NVEntities())
            {
                return await ColumnaEfectoLiquidadoPagosTPV.Guardar(db, id, numOrden).ConfigureAwait(false);
            }
        };

        /// <summary>
        /// A6: EL núcleo de Cajas (<see cref="ServicioCobroEfectoLiquidado.CobrarConCaja"/>) con la caja del TPV virtual: (petición, caja,
        /// usuario, admitir el recibo ya devuelto). Sustituible en tests.
        /// </summary>
        internal Func<CobroEfectoLiquidadoDTO, CajaCobroSenal, string, bool, Task<ResultadoCobroEfectoLiquidadoDTO>> NucleoEfectoLiquidado { get; set; } =
            async (peticion, caja, usuario, admitirYaDevuelto) =>
            {
                using (var db = new NVEntities())
                {
                    return await ServicioCobroEfectoLiquidado.Crear(db)
                        .CobrarConCaja(peticion, () => caja, Constantes.FormasPago.TARJETA, usuario, admitirYaDevuelto).ConfigureAwait(false);
                }
            };

        /// <summary>A6: liquidar ya las reservas cuyo recibo se ha devuelto (por Hangfire, lo diferido siempre). Sustituible en tests.</summary>
        internal Action EncolarLiquidacionReservas { get; set; } = () =>
            _ = Hangfire.BackgroundJob.Enqueue(() => ServicioLiquidarCobrosReservados.EjecutarJob());

        /// <summary>A6: dónde se apunta lo que no se ha podido reservar (null = ELMAH). Sustituible en tests.</summary>
        internal Action<Exception> RegistrarEfectoLiquidadoEnlace { get; set; }

        private void RegistrarA6(Exception ex)
        {
            if (RegistrarEfectoLiquidadoEnlace != null)
            {
                RegistrarEfectoLiquidadoEnlace(ex);
            }
            else
            {
                ElmahHelper.Log(ex, "Sistema (enlaces de pago)");
            }
        }

        /// <summary>
        /// A6: al crear el enlace con <see cref="SolicitudPagoTPV.EfectoLiquidado"/>, lo comprueba el núcleo en ensayo (existe, es del
        /// cliente, está liquidado y sin devolver, sin otra reserva viva y el importe cubre el efecto). null si no lo lleva.
        /// </summary>
        internal async Task<ResultadoCobroEfectoLiquidadoDTO> ComprobarEfectoLiquidadoDelEnlace(SolicitudPagoTPV solicitud, List<EfectoAPagar> efectos)
        {
            if (solicitud?.EfectoLiquidado == null)
            {
                return null;
            }
            string motivo = ReglaEnlaceEfectoLiquidado.MotivoNoAdmitido(solicitud, efectos, solicitud.Pedido.HasValue || solicitud.EsCarritoApp);
            if (motivo != null)
            {
                throw new ArgumentException(motivo);
            }
            if (!HayColumnaEfectoLiquidado())
            {
                throw new NestoBusinessException($"Falta lanzar {ColumnaEfectoLiquidadoPagosTPV.SCRIPT}: todavía no se puede mandar un enlace que pague un recibo ya liquidado.",
                    new ErrorContext { ErrorCode = ReglasEfectosLiquidados.CODIGO_SIN_TABLA }) { StatusCode = System.Net.HttpStatusCode.ServiceUnavailable };
            }
            var provisional = new PagoTPV
            {
                Empresa = solicitud.Empresa ?? Empresas.EMPRESA_POR_DEFECTO,
                Cliente = solicitud.Cliente,
                Contacto = solicitud.Contacto,
                Importe = solicitud.Importe,
                Delegacion = solicitud.Delegacion,
                FormaVenta = solicitud.FormaVenta
            };
            CobroEfectoLiquidadoDTO peticion = ReglaEnlaceEfectoLiquidado.Peticion(provisional, solicitud.EfectoLiquidado.Value, ensayo: true,
                confirmarImporte: solicitud.Confirmar);
            peticion.Clave = Guid.NewGuid();
            // Al crear el enlace el recibo devuelto NO vale (409 EFECTO_YA_DEVUELTO): entonces el enlace es del impagado, como siempre.
            return await NucleoEfectoLiquidado(peticion, ReglaEnlaceEfectoLiquidado.Caja(provisional, CuentaBancoTarjeta(provisional.Empresa)),
                null, false).ConfigureAwait(false);
        }

        private string CuentaBancoTarjeta(string empresa)
            => _lectorParametros.LeerParametro(empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO, "(defecto)", Parametros.Claves.CuentaBancoTarjeta);

        private async Task GuardarEfectoLiquidadoEnlace(int idPago, int numOrdenEfecto)
        {
            bool guardado = false;
            Exception error = null;
            try
            {
                guardado = await GuardarEfectoLiquidadoEnlaceEnBd(idPago, numOrdenEfecto).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            if (!guardado)
            {
                RegistrarA6(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido guardar en el enlace {idPago} el efecto ya liquidado " +
                    $"{numOrdenEfecto}: si se paga, irá a cuenta como siempre. Revíselo.", error));
            }
        }

        /// <summary>
        /// A6: el cobro de un enlace que paga un recibo ya liquidado, por EL núcleo de Cajas con la clave derivada del pago (la notificación
        /// y el reintento dan la misma: lo de antes, sin apuntarlo dos veces). Si el recibo ya se había devuelto, se reserva igual y se
        /// encola la liquidación con el impagado y sus gastos. Si el núcleo no lo admite (ya no está liquidado, otro cobro reservado, el
        /// importe no llega…), ELMAH «[Cobros reservados]» y null: se contabiliza como siempre (a cuenta). null también si no lo lleva.
        /// Lo que no es de negocio (BD, interbloqueo) lanza, para el reintento.
        /// </summary>
        internal async Task<ResultadoContabilizacionCobro> CobrarEnlaceEfectoLiquidado(PagoTPV pago)
        {
            if (pago == null || pago.Id <= 0 || string.IsNullOrWhiteSpace(pago.Cliente))
            {
                return null;
            }
            int? numOrden = LeerEfectoLiquidadoEnlace(pago.Id);
            if (!numOrden.HasValue)
            {
                return null;
            }
            string cuenta = CuentaBancoTarjeta(pago.Empresa);
            if (string.IsNullOrWhiteSpace(cuenta))
            {
                return null;
            }
            ResultadoCobroEfectoLiquidadoDTO cobro;
            try
            {
                cobro = await NucleoEfectoLiquidado(ReglaEnlaceEfectoLiquidado.Peticion(pago, numOrden.Value, ensayo: false),
                    ReglaEnlaceEfectoLiquidado.Caja(pago, cuenta), string.IsNullOrWhiteSpace(pago.Usuario) ? "NestoAPI" : pago.Usuario, true).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                RegistrarA6(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} El enlace {pago.NumeroOrden} (cliente {pago.Cliente?.Trim()}) pagaba el " +
                    $"efecto ya liquidado {numOrden.Value} y no se ha podido reservar: {ex.Message} Se ha contabilizado como siempre (a cuenta).", ex));
                return null;
            }
            if (!cobro.Reservado)
            {
                // NestoAPI#937: el efecto no es un recibo girado que pueda venir devuelto: el cobro queda como saldo a favor, libre
                return new ResultadoContabilizacionCobro
                {
                    Donde = DondeContabilizadoCobro.SaldoAFavorEfectoLiquidado,
                    EfectoReservado = ReglasEfectosLiquidados.Referencia(cobro.Documento, cobro.Efecto)
                };
            }
            if (cobro.YaDevuelto)
            {
                try
                {
                    EncolarLiquidacionReservas();
                }
                catch (Exception ex)
                {
                    RegistrarA6(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido encolar la liquidación del cobro del enlace " +
                        $"{pago.NumeroOrden}: la hará el job de las 8:40.", ex));
                }
            }
            return new ResultadoContabilizacionCobro
            {
                Donde = DondeContabilizadoCobro.ReservadoEfecto,
                EfectoReservado = ReglasEfectosLiquidados.Referencia(cobro.Documento, cobro.Efecto),
                EfectoYaDevuelto = cobro.YaDevuelto
            };
        }

        /// <summary>NestoAPI#849 (corte 2): lo que hace falta del pedido guardado en el enlace. Sustituible en tests.</summary>
        internal Func<PagoTPV, NVEntities, Task<DatosPedidoCobroEnlace>> LeerPedidoCobroEnlace { get; set; } = LectorPedidoCobroEnlace.Leer;

        /// <summary>NestoAPI#849 (corte 2): (anterior, nuevo) → fila en Modificaciones (Tabla «PagosTPV»). Sustituible en tests.</summary>
        internal Action<string, string> RastroCobroEnlace { get; set; } = (anterior, nuevo) =>
        {
            using (var db = new NVEntities())
            {
                _ = db.Modificaciones.Add(new Modificacion { Tabla = ReintentoContabilizacionCobroTPV.TABLA_RASTRO, Anterior = anterior, Nuevo = nuevo, Usuario = "NestoAPI" });
                _ = db.SaveChanges();
            }
        };

        /// <summary>NestoAPI#849 (corte 2): apunta el prepago del enlace (pago, empresa, prepago, fecha del cobro). Sustituible en tests.</summary>
        internal Func<PagoTPV, NVEntities, Prepago, DateTime, Task<bool>> ApuntarPrepagoEnlace { get; set; }

        /// <summary>
        /// NestoAPI#849 (corte 2): el pedido a cuyo prepago va el cobro de un enlace de pago, o null = como siempre (ContabilizarCobro).
        /// Según el interruptor <see cref="InterruptorCobroEnlaceAlPrepago"/> (sin fila: sombra, solo deja rastro de lo que habría hecho) y
        /// LA REGLA <see cref="ReglaCobroEnlaceAlPrepago"/>. Nunca lanza: ante cualquier fallo, como siempre.
        /// </summary>
        internal async Task<int?> PedidoPrepagoDelEnlace(PagoTPV pago, NVEntities db)
            => (await DecidirPrepagoDelEnlace(pago, db).ConfigureAwait(false)).AlPrepago;

        /// <summary>
        /// <see cref="PedidoPrepagoDelEnlace"/> y, además (Carlos 02/12/26, para el correo a Administración), el pedido relacionado con el
        /// enlace que ha leído para decidir, aunque el cobro no vaya a su prepago. Nunca lanza.
        /// </summary>
        private async Task<(int? AlPrepago, int? Relacionado)> DecidirPrepagoDelEnlace(PagoTPV pago, NVEntities db)
        {
            if (pago == null || !string.Equals(pago.Tipo?.Trim(), TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase))
            {
                return (null, null);
            }
            int? relacionado = null;
            try
            {
                string empresa = pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO;
                ModoCobroEnlaceAlPrepago modo = InterruptorCobroEnlaceAlPrepago.Interpretar(
                    _lectorParametros?.LeerParametro(empresa, "(defecto)", InterruptorCobroEnlaceAlPrepago.CLAVE));
                if (modo == ModoCobroEnlaceAlPrepago.Apagado)
                {
                    return (null, null);
                }
                DatosPedidoCobroEnlace datos = await LeerPedidoCobroEnlace(pago, db).ConfigureAwait(false);
                AvisarSiCobroDePedidoVacio(pago, datos);
                DecisionCobroEnlace decision = ReglaCobroEnlaceAlPrepago.Decidir(pago, datos);
                relacionado = decision.Pedido;
                if (!decision.AlPrepago)
                {
                    return (null, relacionado);
                }
                if (modo == ModoCobroEnlaceAlPrepago.Sombra)
                {
                    RastroDelCobroEnlace(pago, "Sombra: habría ido al prepago del pedido (va al extracto, como siempre)", decision);
                    return (null, relacionado);
                }
                return (decision.Pedido, relacionado);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Enlace de pago #849] No se ha podido decidir si el cobro {pago.NumeroOrden} va al prepago de su pedido: " +
                    $"va al extracto, como siempre. {ex.Message}", ex);
                return (null, relacionado);
            }
        }

        /// <summary>
        /// Carlos 14/12/26 (cobro de un enlace en un pedido vacío): si el pedido guardado en el enlace existe pero no tiene NINGUNA línea al
        /// cobrarse, una línea en ELMAH con el prefijo <see cref="ReglaCobroPedidoVacio.PREFIJO"/> para verlo ese mismo día. La contabilización
        /// no cambia (va al extracto, a cuenta, como decide <see cref="ReglaCobroEnlaceAlPrepago"/>). Nunca lanza.
        /// </summary>
        internal void AvisarSiCobroDePedidoVacio(PagoTPV pago, DatosPedidoCobroEnlace datos)
        {
            try
            {
                string texto = ReglaCobroPedidoVacio.Texto(pago, datos);
                if (texto != null)
                {
                    _logService?.LogError(texto);
                }
            }
            catch (Exception ex)
            {
                try
                {
                    _logService?.LogError($"{ReglaCobroPedidoVacio.PREFIJO} No se ha podido avisar del cobro {pago?.NumeroOrden}: {ex.Message}", ex);
                }
                catch
                {
                    // nunca rompe el cobro
                }
            }
        }

        /// <summary>
        /// NestoAPI#849 (corte 2): el cobro del enlace como prepago del pedido, en la cuenta en la que hoy se apunta el cobro del enlace
        /// (parámetro CuentaBancoTarjeta; sin él, la de Redsys), con la fecha real del cobro (Prepagos.FechaCobro, #860). Idempotente
        /// por el concepto, que lleva la orden de Redsys (<see cref="ReglaCobroEnlaceAlPrepago.ConceptoPrepago"/>).
        /// </summary>
        private async Task AnadirPrepagoDelEnlace(PagoTPV pago, NVEntities db, int numeroPedido)
        {
            string empresa = pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO;
            string cuenta = _lectorParametros?.LeerParametro(empresa, "(defecto)", Parametros.Claves.CuentaBancoTarjeta)?.Trim();
            var prepago = new Prepago
            {
                Empresa = empresa,
                Pedido = numeroPedido,
                Importe = pago.Importe,
                CuentaContable = string.IsNullOrWhiteSpace(cuenta) ? Constantes.Prepagos.CUENTA_REDSYS : cuenta,
                ConceptoAdicional = ReglaCobroEnlaceAlPrepago.ConceptoPrepago(numeroPedido, pago.NumeroOrden),
                Usuario = UsuarioAuditoriaHelper.ParaAuditoria(pago.Usuario)
            };
            DateTime fechaCobro = (pago.FechaActualizacion ?? DateTime.Now).Date;
            bool apuntado = ApuntarPrepagoEnlace != null
                ? await ApuntarPrepagoEnlace(pago, db, prepago, fechaCobro).ConfigureAwait(false)
                : await ApuntarPrepago(pago, db, prepago, fechaCobro).ConfigureAwait(false);
            RastroDelCobroEnlace(pago, apuntado ? "Al prepago del pedido" : "Ya tenía el prepago de este cobro (no se duplica)",
                new DecisionCobroEnlace { AlPrepago = true, Pedido = numeroPedido, Motivo = prepago.ConceptoAdicional });
        }

        private void RastroDelCobroEnlace(PagoTPV pago, string resultado, DecisionCobroEnlace decision)
        {
            try
            {
                RastroCobroEnlace?.Invoke(
                    JsonConvert.SerializeObject(new { Proceso = "Cobro de un enlace al prepago de su pedido (#849)", Pago = pago.Id, Orden = pago.NumeroOrden?.Trim(), Cliente = pago.Cliente?.Trim(), pago.Importe }),
                    JsonConvert.SerializeObject(new { Resultado = resultado, decision.Pedido, decision.Motivo }));
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Enlace de pago #849] No se ha podido dejar el rastro del cobro {pago?.NumeroOrden}: {ex.Message}", ex);
            }
        }

        /// <summary>Carlos 01/12/26: encola (Hangfire) el primer reintento (id del pago, intento). Sustituible en tests.</summary>
        internal Action<int, int> EncolarReintentoContabilizacion { get; set; } = ReintentoContabilizacionCobroTPV.Encolar;

        /// <returns>Carlos 02/12/26: si ha quedado programado el reintento (para la fila «Contabilizado» del correo). Nunca lanza.</returns>
        private bool EncolarPrimerReintentoContabilizacion(PagoTPV pago)
        {
            try
            {
                if (ReglaReintentoCobroTPV.HayQueReintentar(DestinoDelCobro(pago)) && EncolarReintentoContabilizacion != null)
                {
                    EncolarReintentoContabilizacion(pago.Id, 1);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[ProcesarNotificacion] No se ha podido programar el reintento de contabilizar el cobro {pago.NumeroOrden}: {ex.Message}", ex);
            }
            return false;
        }

        /// <summary>
        /// Carlos 02/12/26: el texto de la fila «Contabilizado» del correo a Administración tras la notificación de Redsys, con lo que ya
        /// sabe el propio proceso (la contabilización y, si falló, si quedó programado el reintento). Nunca lanza: si algo falla, null (sin fila).
        /// </summary>
        internal string TextoContabilizacionTrasNotificacion(ResultadoContabilizacionCobro resultado, string errorContabilizacion, bool reintentoProgramado)
        {
            try
            {
                return ReglaTextoContabilizacionCobro.Texto(resultado, errorContabilizacion != null, reintentoProgramado);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoPostCobro] No se ha podido componer la fila «Contabilizado»: {ex.Message}", ex);
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#728: a dónde va el dinero de un cobro autorizado.
        /// </summary>
        internal enum DestinoCobro
        {
            /// <summary>Alta de tarjeta (0 EUR): no hay dinero que apuntar.</summary>
            Ninguno,
            /// <summary>Cobro de un pedido de la app: Prepago del pedido.</summary>
            PrepagoPedido,
            /// <summary>Cobro del carrito: el prepago lo pone AplicarCobroAlPedido al crear el pedido.</summary>
            PendienteDeCrearPedido,
            /// <summary>Enlace de pago: cobro contra el extracto del cliente (cuenta de tarjeta).</summary>
            ContabilizarCobro
        }

        /// <summary>
        /// NestoAPI#728: el destino del dinero de un cobro autorizado. Depende solo del Tipo (y del
        /// pedido en Documento), no de PagoTPV.MetodoPago: tarjeta, Bizum, Apple Pay y Google Pay
        /// entran exactamente igual (cuenta de tarjeta del enlace, o prepago del pedido). Así no
        /// puede pasar lo de la tienda (Nesto#565), donde un nombre de método nuevo dejó cobros
        /// sin prepago.
        /// </summary>
        internal static DestinoCobro DestinoDelCobro(PagoTPV pago)
        {
            if (EsAltaTarjeta(pago))
            {
                return DestinoCobro.Ninguno;
            }
            if (EsPagoDePedido(pago))
            {
                return DestinoCobro.PrepagoPedido;
            }
            if (EsCobroDeLaTienda(pago))
            {
                return DestinoCobro.PendienteDeCrearPedido;
            }
            return DestinoCobro.ContabilizarCobro;
        }

        /// <summary>
        /// NestoAPI#436: es este cobro el de un pedido que ha creado un cliente desde la app? El
        /// numero de pedido viaja en Documento, asi que no hizo falta columna nueva.
        /// </summary>
        internal static bool EsPagoDePedido(PagoTPV pago)
        {
            // TNV#68: el cobro del carrito es un cobro de pedido en cuanto el pedido existe, y lo
            // que dice que existe es el numero en Documento. Mientras no lo tenga (o lleve la
            // marca de reservado) no hay pedido al que apuntarle el prepago.
            return EsCobroDeLaTienda(pago)
                && !EsAltaTarjeta(pago)
                && int.TryParse(pago.Documento?.Trim(), out int numero)
                && numero > 0;
        }

        /// <summary>
        /// NestoAPI#436 / #178 / TNV#68: cobros de la tienda (la app y su carrito). Ninguno es un
        /// enlace de pago, asi que ninguno contabiliza contra el extracto, ni manda el correo de
        /// "pago no procesado", ni genera enlaces de reintento: eso lo lleva la app.
        /// </summary>
        internal static bool EsCobroDeLaTienda(PagoTPV pago)
        {
            string tipo = pago?.Tipo?.Trim();
            return string.Equals(tipo, Constantes.TiposPagoTPV.PEDIDO_APP, StringComparison.OrdinalIgnoreCase)
                || string.Equals(tipo, Constantes.TiposPagoTPV.CARRITO_APP, StringComparison.OrdinalIgnoreCase)
                || string.Equals(tipo, Constantes.TiposPagoTPV.ALTA_TARJETA, StringComparison.OrdinalIgnoreCase)
                // NestoAPI#663: el de Aplázame tampoco es un enlace de pago (ni siquiera pasa por Redsys)
                || string.Equals(tipo, Constantes.TiposPagoTPV.CARRITO_APLAZAME, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>TNV#68: cobro del carrito (el que va ANTES de crear el pedido). NestoAPI#663: de Redsys o de Aplázame.</summary>
        internal static bool EsCobroDeCarrito(PagoTPV pago)
        {
            return ProveedorCobroCarrito.De(pago) != null;
        }

        /// <summary>
        /// NestoAPI#436: concepto del prepago. Al contabilizar se le antepone "Prepago", así que
        /// dice QUÉ es (tarjeta de la app) y de QUÉ pedido, y detrás el numero de orden de Redsys,
        /// que es unico por cobro y es lo que hace la insercion idempotente: Redsys puede mandar
        /// la misma notificacion mas de una vez y el pedido no puede acabar con el cobro por
        /// duplicado. El campo son 50 caracteres.
        /// </summary>
        internal static string ConceptoPrepagoPedido(int numeroPedido, string numeroOrden)
        {
            return ProveedorCobroCarrito.Redsys.ConceptoPrepago(numeroPedido, numeroOrden);
        }

        /// <summary>
        /// NestoAPI#663: la fila de Prepago que se apunta al pedido por un cobro de la app. Con tarjeta (Redsys), en la
        /// cuenta de Redsys; con Aplázame, en la 57200013 como los pedidos de PrestaShop pagados con Aplázame. Internal
        /// para los tests.
        /// </summary>
        internal static Prepago ConstruirPrepago(PagoTPV pago, int numeroPedido, string empresa)
        {
            // PEDIDO_APP (cobro tras crear el pedido) es tarjeta: Redsys
            ProveedorCobroCarrito proveedor = ProveedorCobroCarrito.De(pago) ?? ProveedorCobroCarrito.Redsys;
            return new Prepago
            {
                Empresa = empresa,
                Pedido = numeroPedido,
                Importe = pago.Importe,
                CuentaContable = proveedor.CuentaPrepago,
                ConceptoAdicional = proveedor.ConceptoPrepago(numeroPedido, pago.NumeroOrden),
                // NestoAPI#456: ya no lo tapa el valor por defecto de la BD
                Usuario = UsuarioAuditoriaHelper.ParaAuditoria(pago.Usuario)
            };
        }

        /// <summary>
        /// NestoAPI#436: apunta el cobro como Prepago del pedido. A partir de ahi el pedido deja de
        /// estar retenido en el picking (PedidoPicking.RetenidoPorPrepago) y, al facturarlo, el
        /// prepago se aplica contra la cuenta de Redsys.
        /// </summary>
        private async Task<int> AnadirPrepagoAlPedido(PagoTPV pago, NVEntities db)
        {
            int numeroPedido = int.Parse(pago.Documento.Trim());
            string empresa = pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO;
            _ = await ApuntarPrepago(pago, db, ConstruirPrepago(pago, numeroPedido, empresa), null).ConfigureAwait(false);
            return numeroPedido;
        }

        /// <summary>
        /// El núcleo común del prepago de un cobro (el de la app, #436, y el del enlace de un pedido sin facturar, #849): el pedido tiene
        /// que existir (si no, lanza: el dinero está cobrado y hay que enterarse hoy), idempotente por el concepto (Redsys puede repetir
        /// la notificación), aviso a quien tenga el pedido abierto (#873), la fecha real del cobro si se da (#860) y ELMAH si no cubre el
        /// pedido. Devuelve si lo ha apuntado (false = ya estaba).
        /// </summary>
        private async Task<bool> ApuntarPrepago(PagoTPV pago, NVEntities db, Prepago prepago, DateTime? fechaCobro)
        {
            // Medida 3 de los prepagos (01/12/26): con fecha de cobro es el del enlace (#849); sin ella, el de la app (#436/#663).
            string origen = fechaCobro.HasValue ? PedidosVenta.OrigenesPrepago.ENLACE_TPV : PedidosVenta.OrigenesPrepago.APP;
            int numeroPedido = prepago.Pedido;
            string empresa = prepago.Empresa;
            string concepto = prepago.ConceptoAdicional;

            CabPedidoVta pedido = await db.CabPedidoVtas
                .FirstOrDefaultAsync(cab => cab.Empresa == empresa && cab.Número == numeroPedido)
                .ConfigureAwait(false);

            if (pedido == null)
            {
                // Dinero cobrado y ningun pedido al que aplicarlo: hay que enterarse hoy, no al
                // cuadrar el mes. La excepcion la recoge ProcesarNotificacion, que igualmente
                // manda el correo post-cobro con el error.
                string mensaje = $"[Prepago pedido app] Cobrado {pago.Importe:N2} EUR del pedido " +
                    $"{numeroPedido} (orden {pago.NumeroOrden}, cliente {pago.Cliente?.Trim()}), " +
                    "pero ese pedido NO existe. El prepago no se ha creado.";
                _logService.LogError(mensaje);
                throw new InvalidOperationException(mensaje);
            }

            // Medida 1 de los prepagos (Carlos 01/12/26): por el concepto (lleva la orden de Redsys, única) en CUALQUIER pedido de la
            // empresa, no solo en este: si el prepago se movió al pedido donde acabaron las líneas, un reintento no debe duplicarlo aquí.
            bool yaEstaba = await db.Prepagos
                .AnyAsync(pre => pre.Empresa == empresa && pre.ConceptoAdicional == concepto)
                .ConfigureAwait(false);
            if (yaEstaba)
            {
                // Notificacion repetida de Redsys: el cobro no se duplica.
                return false;
            }

            _ = db.Prepagos.Add(prepago);
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            // NestoAPI#873: quien tenga el pedido abierto en Nesto se entera de que tiene un prepago nuevo (nunca lanza)
            PedidosVenta.AvisoPedidoCambiado.CalcularYAvisarEnSegundoPlano(empresa, numeroPedido, pago.Usuario);

            if (fechaCobro.HasValue)
            {
                // NestoAPI#849 (corte 2): el enlace de un pedido sin facturar. Ya está apuntado: lo que sigue no puede hacer que se
                // reintente (y se duplique). La fecha real del cobro (#860, columna fuera del EDMX: sin ella, nada) y nada de avisar
                // de que no cubre el pedido (un enlace puede ser un pago a cuenta).
                try
                {
                    new PedidosVenta.RepositorioFechaCobroPrepagos(db).Guardar(new Dictionary<int, DateTime> { { prepago.Id, fechaCobro.Value.Date } });
                }
                catch (Exception ex)
                {
                    _logService.LogError($"[Enlace de pago #849] Prepago {prepago.Id} del pedido {numeroPedido} apuntado, pero sin su fecha de cobro: {ex.Message}", ex);
                }
                // Medida 3: el origen, lo último (nunca lanza)
                PedidosVenta.RepositorioOrigenPrepagos.MarcarSinLanzar(db, prepago.Id, origen);
                return true;
            }
            // Medida 3: el origen (nunca lanza)
            PedidosVenta.RepositorioOrigenPrepagos.MarcarSinLanzar(db, prepago.Id, origen);

            // El prepago tiene que cubrir el total para que el pedido salga en el picking. Si no
            // llega (un pago parcial, o el pedido ha cambiado despues de cobrarlo), mejor saberlo
            // ahora que cuando el cliente pregunte por que no le ha llegado.
            decimal totalPedido = await db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && l.Número == numeroPedido)
                .Select(l => l.Total)
                .DefaultIfEmpty(0)
                .SumAsync()
                .ConfigureAwait(false);
            decimal prepagos = await db.Prepagos
                .Where(pre => pre.Empresa == empresa && pre.Pedido == numeroPedido)
                .Select(pre => pre.Importe)
                .DefaultIfEmpty(0)
                .SumAsync()
                .ConfigureAwait(false);
            if (prepagos < Math.Round(totalPedido, 2, MidpointRounding.AwayFromZero))
            {
                _logService.LogError($"[Prepago pedido app] El pedido {numeroPedido} sigue retenido en " +
                    $"el picking: cobrado {prepagos:N2} EUR de {totalPedido:N2} EUR (orden {pago.NumeroOrden}).");
            }
            return true;
        }

        private async Task<ResultadoContabilizacionCobro> ContabilizarCobro(PagoTPV pago)
        {
            var resultado = new ResultadoContabilizacionCobro { Donde = DondeContabilizadoCobro.SinContabilizar };
            if (string.IsNullOrWhiteSpace(pago.Cliente))
            {
                return resultado;
            }

            string cuentaBanco = _lectorParametros.LeerParametro(
                pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO,
                "(defecto)",
                Parametros.Claves.CuentaBancoTarjeta);

            if (string.IsNullOrWhiteSpace(cuentaBanco))
            {
                return resultado;
            }

            string empresa = pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO;
            // Carlos 01/12/26: el mismo concepto que busca el reintento para no apuntarlo dos veces.
            string concepto = ReglaReintentoCobroTPV.ConceptoContabilizacion(pago.Descripcion);

            // NestoAPI#824 (929852, 05/11/26): el enlace de pago de un pedido (Nesto/NestoApp, sin efectos) liquida la factura del
            // pedido si ya está facturado y lo cobrado cuadra con su pendiente (o se queda a céntimos de redondeo); si no, a cuenta
            // como siempre. Sin esto, el efecto seguía pendiente y el reembolso del envío no bajaba aunque el cliente hubiera pagado.
            List<PagoTPV_Efecto> efectosDelPedido = await EfectosDelEnlaceDePedido(pago, empresa, pedido => resultado.PedidoRelacionado = pedido).ConfigureAwait(false);
            List<PagoTPV_Efecto> efectos = efectosDelPedido ?? pago.PagosTPV_Efectos?.ToList() ?? new List<PagoTPV_Efecto>();

            var numerosOrden = efectos.Select(e => e.ExtractoClienteId).ToList();
            if (efectos.Count == 0 && pago.ExtractoClienteId.HasValue)
            {
                numerosOrden.Add(pago.ExtractoClienteId.Value);
            }
            numerosOrden = numerosOrden.Distinct().ToList();
            var movimientosOriginales = new List<ExtractoCliente>();
            if (numerosOrden.Any())
            {
                using (NVEntities db = new NVEntities())
                {
                    movimientosOriginales = await db.ExtractosCliente
                        .Where(e => e.Empresa == empresa && numerosOrden.Contains(e.Nº_Orden))
                        .ToListAsync()
                        .ConfigureAwait(false);
                }
            }

            List<PreContabilidad> lineas = ConstruirLineasCobro(pago, cuentaBanco, empresa, concepto, efectosDelPedido,
                SeLiquidanEnteros(efectos, movimientosOriginales));

            // Si hay Liquidado, copiar Nº_Documento, Vendedor y Ruta del movimiento original
            var lineasConLiquidado = lineas.Where(l => l.Liquidado.HasValue).ToList();
            if (lineasConLiquidado.Any())
            {
                foreach (var linea in lineasConLiquidado)
                {
                    var original = movimientosOriginales.FirstOrDefault(e => e.Nº_Orden == linea.Liquidado.Value);
                    if (original != null)
                    {
                        linea.Nº_Documento = original.Nº_Documento?.Trim();
                        linea.Vendedor = original.Vendedor?.Trim();
                        linea.Ruta = original.Ruta?.Trim();
                    }
                }

                // Si hay líneas con Liquidado, usar el Nº_Documento del movimiento original también en el banco (como hace Cajas)
                var lineaConDocumentoOriginal = lineasConLiquidado.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Nº_Documento));
                var lineaBanco = lineas.FirstOrDefault(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE);
                if (lineaConDocumentoOriginal != null && lineaBanco != null)
                {
                    lineaBanco.Nº_Documento = lineaConDocumentoOriginal.Nº_Documento;
                }
            }

            await _contabilidadService.CrearLineasYContabilizarDiario(lineas).ConfigureAwait(false);
            resultado.Donde = lineas.Any(l => l.Liquidado.HasValue)
                ? DondeContabilizadoCobro.ExtractoLiquidandoEfectos
                : DondeContabilizadoCobro.ExtractoACuenta;
            return resultado;
        }

        /// <summary>NestoAPI#824: los efectos de cartera pendientes de la factura del pedido (empresa, cliente, pedido). Sustituible en los tests.</summary>
        internal Func<string, string, int, Task<List<ExtractoCliente>>> LeerEfectosFacturaPedido { get; set; } = LeerEfectosPendientesFacturaPedido;

        /// <summary>
        /// NestoAPI#849 (01/12/26): (id del PagoTPV, empresa) → el pedido guardado en el enlace (PagosTPV.Pedido) si es de esa empresa;
        /// null si no lo tiene, no está la columna o falla la lectura (entonces, el concepto). Sustituible en los tests.
        /// </summary>
        internal Func<int, string, Task<int?>> LeerPedidoGuardadoEnlace { get; set; } = LeerPedidoGuardadoEnlaceEnBD;

        private static Task<int?> LeerPedidoGuardadoEnlaceEnBD(int idPago, string empresa)
        {
            try
            {
                using (var db = new NVEntities())
                {
                    PedidoGuardadoEnlace guardado = ColumnaPedidoPagosTPV.PedidoDe(db, idPago);
                    return Task.FromResult(guardado != null && string.Equals(guardado.Empresa?.Trim(), empresa?.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? guardado.Pedido : (int?)null);
                }
            }
            catch (Exception)
            {
                // Sin BD (o sin la columna): el pedido sale del concepto, como siempre
                return Task.FromResult<int?>(null);
            }
        }

        /// <summary>
        /// NestoAPI#824 (929852, 05/11/26): los efectos de la factura que liquida el enlace de pago de un pedido (el de Nesto/NestoApp,
        /// que no lleva efectos: «Pago pedido 929852 de Nueva Visión»), con la tolerancia de <see cref="ToleranciaRedondeoCobro"/>.
        /// Null (a cuenta, como hasta ahora) si el pago ya lleva sus efectos, no es el enlace de un pedido, el pedido aún no está
        /// facturado o lo cobrado no cuadra. Nunca lanza: si falla la lectura, a cuenta y a ELMAH.
        /// </summary>
        internal Task<List<PagoTPV_Efecto>> EfectosDelEnlaceDePedido(PagoTPV pago, string empresa)
            => EfectosDelEnlaceDePedido(pago, empresa, null);

        /// <param name="pedidoDelEnlace">Carlos 02/12/26: recibe el pedido del enlace en cuanto se sabe (para el correo a Administración).</param>
        private async Task<List<PagoTPV_Efecto>> EfectosDelEnlaceDePedido(PagoTPV pago, string empresa, Action<int> pedidoDelEnlace)
        {
            if (pago == null || (pago.PagosTPV_Efectos != null && pago.PagosTPV_Efectos.Any()) || pago.ExtractoClienteId.HasValue
                || LeerEfectosFacturaPedido == null)
            {
                return null;
            }
            int? pedido = null;
            try
            {
                // NestoAPI#849 (01/12/26): el pedido guardado en el enlace manda; el concepto, de respaldo para los enlaces antiguos
                int? guardado = LeerPedidoGuardadoEnlace == null ? null : await LeerPedidoGuardadoEnlace(pago.Id, empresa).ConfigureAwait(false);
                pedido = EnlacesPagoPedido.PedidoDelEnlace(guardado, pago.Descripcion);
                if (!pedido.HasValue || !EnlacesPagoPedido.EsEnlaceDelPedido(pago.Tipo, pago.Descripcion, pedido.Value, guardado))
                {
                    return null;
                }
                pedidoDelEnlace?.Invoke(pedido.Value);
                List<ExtractoCliente> deLaFactura = await LeerEfectosFacturaPedido(empresa, pago.Cliente?.Trim(), pedido.Value).ConfigureAwait(false);
                return ToleranciaRedondeoCobro.EfectosDelEnlaceDePedido(deLaFactura, pago.Importe);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Enlace de pago #824] No se ha podido buscar la factura del pedido {pedido} para liquidarla con el " +
                    $"cobro {pago.NumeroOrden}: queda a cuenta. {ex.Message}", ex);
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#824 (pura): ¿cada efecto se liquida por todo su pendiente? Solo entonces la diferencia de redondeo va a
        /// Regularización saldo; en un cobro parcial elegido a mano la diferencia sigue quedando en el cliente.
        /// </summary>
        internal static bool SeLiquidanEnteros(IEnumerable<PagoTPV_Efecto> efectos, IEnumerable<ExtractoCliente> movimientosOriginales)
        {
            List<PagoTPV_Efecto> lista = (efectos ?? Enumerable.Empty<PagoTPV_Efecto>()).ToList();
            List<ExtractoCliente> originales = (movimientosOriginales ?? Enumerable.Empty<ExtractoCliente>()).ToList();
            return lista.Count > 0 && lista.GroupBy(e => e.ExtractoClienteId).All(g =>
            {
                ExtractoCliente original = originales.FirstOrDefault(o => o.Nº_Orden == g.Key);
                return original != null
                    && RoundingHelper.DosDecimalesRound(original.ImportePdte) == RoundingHelper.DosDecimalesRound(g.Sum(e => e.Importe));
            });
        }

        /// <summary>Nesto#644: los movimientos del extracto con esos Nº de orden (de cualquier empresa). Sustituible en los tests.</summary>
        internal Func<List<int>, Task<List<ExtractoCliente>>> LeerMovimientosDeEfectos { get; set; } = LeerMovimientosPorNumeroOrden;

        /// <summary>
        /// Nesto#644 (hallazgo 2): null si todos los efectos son del cliente del cobro; si no, el motivo (400). Sin cliente o sin
        /// efectos no hay nada que comprobar (sin cliente el cobro no se contabiliza contra el extracto).
        /// </summary>
        internal async Task<string> MotivoEfectosDeOtroCliente(string cliente, List<EfectoAPagar> efectos)
        {
            if (string.IsNullOrWhiteSpace(cliente) || efectos == null || !efectos.Any(e => e.ExtractoClienteId > 0))
            {
                return null;
            }
            List<int> ids = efectos.Where(e => e.ExtractoClienteId > 0).Select(e => e.ExtractoClienteId).Distinct().ToList();
            List<ExtractoCliente> movimientos = await LeerMovimientosDeEfectos(ids).ConfigureAwait(false);
            return MotivoEfectosDeOtroCliente(cliente, efectos, movimientos);
        }

        /// <summary>
        /// Nesto#644 (hallazgo 2, pura): cada efecto (Nº de orden &gt; 0) tiene que existir y ser del cliente del cobro. No se mira la
        /// empresa (la 1 y su espejo la 3 son el mismo cliente) ni el contacto del cobro (se pueden pagar efectos de varios contactos
        /// del mismo cliente), pero el contacto de cada efecto se corrige con el de su apunte: la línea del cobro va a ese contacto.
        /// </summary>
        internal static string MotivoEfectosDeOtroCliente(string cliente, List<EfectoAPagar> efectos, IEnumerable<ExtractoCliente> movimientos)
        {
            string clienteCobro = cliente?.Trim();
            if (string.IsNullOrEmpty(clienteCobro) || efectos == null)
            {
                return null;
            }
            List<ExtractoCliente> lista = (movimientos ?? Enumerable.Empty<ExtractoCliente>()).ToList();
            foreach (EfectoAPagar efecto in efectos.Where(e => e.ExtractoClienteId > 0))
            {
                ExtractoCliente movimiento = lista.FirstOrDefault(m => m.Nº_Orden == efecto.ExtractoClienteId);
                string queEfecto = string.IsNullOrWhiteSpace(efecto.Documento)
                    ? $"El efecto con nº de orden {efecto.ExtractoClienteId}"
                    : $"El efecto {efecto.Documento.Trim()} (nº de orden {efecto.ExtractoClienteId})";
                if (movimiento == null)
                {
                    return $"{queEfecto} no existe en el extracto. Vuelva a cargar la deuda del cliente {clienteCobro} y selecciónelo de nuevo.";
                }
                string clienteEfecto = movimiento.Número?.Trim();
                if (!string.Equals(clienteEfecto, clienteCobro, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{queEfecto} es del cliente {clienteEfecto}, no del cliente {clienteCobro}. Vuelva a cargar la deuda del " +
                        $"cliente {clienteCobro} y seleccione solo sus efectos.";
                }
                string contactoApunte = movimiento.Contacto?.Trim();
                if (!string.IsNullOrEmpty(contactoApunte))
                {
                    efecto.Contacto = contactoApunte;
                }
            }
            return null;
        }

        private static async Task<List<ExtractoCliente>> LeerMovimientosPorNumeroOrden(List<int> ids)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return await db.ExtractosCliente.AsNoTracking()
                    .Where(e => ids.Contains(e.Nº_Orden))
                    .ToListAsync().ConfigureAwait(false);
            }
        }

        private static async Task<List<ExtractoCliente>> LeerEfectosPendientesFacturaPedido(string empresa, string cliente, int pedido)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                List<string> facturas = (await db.LinPedidoVtas
                        .Where(l => l.Empresa == empresa && l.Número == pedido && l.Nº_Factura != null)
                        .Select(l => l.Nº_Factura)
                        .Distinct()
                        .ToListAsync().ConfigureAwait(false))
                    .Select(f => f?.Trim())
                    .Where(f => !string.IsNullOrEmpty(f))
                    .Distinct()
                    .ToList();
                if (facturas.Count == 0)
                {
                    return new List<ExtractoCliente>();
                }
                return await db.ExtractosCliente.AsNoTracking()
                    .Where(e => e.Empresa == empresa && e.Número == cliente && facturas.Contains(e.Nº_Documento)
                        && e.TipoApunte == TiposExtractoCliente.CARTERA && e.ImportePdte > 0)
                    .ToListAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Construye las líneas de PreContabilidad de un cobro TPV: una línea HABER por cada efecto
        /// liquidado (o una línea legacy si no hay efectos) y la línea DEBE del banco por el importe cobrado.
        /// No accede a base de datos para que sea testeable de forma aislada.
        /// </summary>
        /// <param name="efectos">NestoAPI#824: los efectos que liquida, si no son los de <c>pago.PagosTPV_Efectos</c> (los de la factura
        /// del pedido del enlace, que no se guardan en PagosTPV_Efectos). Null: los del pago.</param>
        /// <param name="efectosEnteros">NestoAPI#824: cada efecto se liquida por todo su pendiente. Solo entonces una diferencia de
        /// redondeo (<see cref="ToleranciaRedondeoCobro"/>) va a Regularización de saldo (65900004 de menos, 75900004 de más) en vez de
        /// quedarse en el cliente (a favor o pendiente).</param>
        internal static List<PreContabilidad> ConstruirLineasCobro(PagoTPV pago, string cuentaBanco, string empresa, string concepto,
            IEnumerable<PagoTPV_Efecto> efectos = null, bool efectosEnteros = false)
        {
            var lineas = new List<PreContabilidad>();
            List<PagoTPV_Efecto> efectosQueLiquida = efectos?.ToList() ?? pago.PagosTPV_Efectos?.ToList();

            if (efectosQueLiquida != null && efectosQueLiquida.Any())
            {
                // Pagos multiples: una linea HABER por cada efecto
                foreach (var efecto in efectosQueLiquida)
                {
                    string docEfecto = efecto.Documento?.Trim();
                    if (string.IsNullOrWhiteSpace(docEfecto))
                    {
                        docEfecto = pago.NumeroOrden?.Length > 10
                            ? pago.NumeroOrden.Substring(pago.NumeroOrden.Length - 10)
                            : pago.NumeroOrden;
                    }

                    lineas.Add(new PreContabilidad
                    {
                        Empresa = empresa,
                        Nº_Cuenta = pago.Cliente,
                        Contacto = efecto.Contacto?.Trim() ?? pago.Contacto ?? "0",
                        TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                        TipoApunte = TiposExtractoCliente.PAGO,
                        Haber = efecto.Importe,
                        Concepto = concepto,
                        Nº_Documento = docEfecto,
                        Efecto = efecto.Efecto?.Trim(),
                        Diario = "_CobrosTPV",
                        Fecha = DateTime.Today,
                        FechaVto = DateTime.Today,
                        Asiento = 1,
                        Asiento_Automático = true,
                        Delegación = efecto.Delegacion?.Trim() ?? "ALG",
                        FormaVenta = efecto.FormaVenta?.Trim() ?? Constantes.FormasVenta.TIENDA_ONLINE,
                        FormaPago = Constantes.FormasPago.TARJETA,
                        Vendedor = efecto.Vendedor?.Trim(),
                        Liquidado = efecto.ExtractoClienteId,
                        Origen = Empresas.EMPRESA_POR_DEFECTO,
                        Usuario = "NestoAPI",
                        Fecha_Modificación = DateTime.Now
                    });
                }
            }
            else
            {
                // Pago individual legacy (sin tabla de efectos)
                string delegacion = pago.Delegacion?.Trim() ?? "ALG";
                string formaVenta = pago.FormaVenta?.Trim() ?? Constantes.FormasVenta.TIENDA_ONLINE;
                string documento = pago.Documento?.Trim();
                if (string.IsNullOrWhiteSpace(documento))
                {
                    documento = pago.NumeroOrden?.Length > 10
                        ? pago.NumeroOrden.Substring(pago.NumeroOrden.Length - 10)
                        : pago.NumeroOrden;
                }

                lineas.Add(new PreContabilidad
                {
                    Empresa = empresa,
                    Nº_Cuenta = pago.Cliente,
                    Contacto = pago.Contacto ?? "0",
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                    TipoApunte = TiposExtractoCliente.PAGO,
                    Haber = pago.Importe,
                    Concepto = concepto,
                    Nº_Documento = documento,
                    Efecto = pago.Efecto,
                    Diario = "_CobrosTPV",
                    Fecha = DateTime.Today,
                    FechaVto = DateTime.Today,
                    Asiento = 1,
                    Asiento_Automático = true,
                    Delegación = delegacion,
                    FormaVenta = formaVenta,
                    FormaPago = Constantes.FormasPago.TARJETA,
                    Vendedor = pago.Vendedor,
                    Liquidado = pago.ExtractoClienteId,
                    Origen = Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = "NestoAPI",
                    Fecha_Modificación = DateTime.Now
                });
            }

            string docBanco = pago.NumeroOrden?.Length > 10
                ? pago.NumeroOrden.Substring(pago.NumeroOrden.Length - 10)
                : pago.NumeroOrden;

            // Si el importe cobrado no coincide con la suma de los efectos liquidados
            // (p.ej. se reclama 40,65 € contra un movimiento de -150 €, o un cobro parcial),
            // se añade una línea de cliente con el resto para que el asiento cuadre:
            //  - diferencia > 0 -> queda un saldo a favor del cliente (HABER pendiente)
            //  - diferencia < 0 -> queda deuda pendiente del cliente (DEBE pendiente)
            // En el caso normal (importe == suma de efectos) la diferencia es 0 y no se añade nada.
            decimal sumaHaberEfectos = lineas.Sum(l => l.Haber);
            decimal diferencia = pago.Importe - sumaHaberEfectos;
            if (efectosEnteros && ToleranciaRedondeoCobro.EsRedondeo(diferencia))
            {
                // NestoAPI#824 (929852, 05/11/26): el enlace de 40,02 € contra la factura de 40,03 €. El efecto se liquida entero
                // y el céntimo va a Regularización saldo (como lo regulariza Administración a mano): ni 0,01 € pendiente en el
                // cliente (que volvería a salir de reembolso) ni a favor. Carlos 05/11/26: de menos, al Debe de 65900004 (gasto);
                // de más, al Haber de 75900004 (ingreso).
                PreContabilidad plantilla = lineas.First();
                lineas.Add(new PreContabilidad
                {
                    Empresa = empresa,
                    Nº_Cuenta = diferencia < 0 ? Constantes.Cuentas.REGULARIZACION_SALDO : Constantes.Cuentas.REGULARIZACION_SALDO_INGRESO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                    TipoApunte = TiposExtractoCliente.PAGO,
                    Haber = diferencia > 0 ? diferencia : 0,
                    Debe = diferencia < 0 ? -diferencia : 0,
                    Concepto = concepto,
                    Nº_Documento = plantilla.Nº_Documento,
                    Diario = "_CobrosTPV",
                    Fecha = DateTime.Today,
                    FechaVto = DateTime.Today,
                    Asiento = 1,
                    Asiento_Automático = true,
                    Delegación = plantilla.Delegación,
                    FormaVenta = plantilla.FormaVenta,
                    FormaPago = Constantes.FormasPago.TARJETA,
                    Origen = Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = "NestoAPI",
                    Fecha_Modificación = DateTime.Now
                });
            }
            else if (diferencia != 0)
            {
                PreContabilidad plantilla = lineas.First();
                lineas.Add(new PreContabilidad
                {
                    Empresa = empresa,
                    Nº_Cuenta = pago.Cliente,
                    Contacto = plantilla.Contacto,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                    TipoApunte = TiposExtractoCliente.PAGO,
                    Haber = diferencia > 0 ? diferencia : 0,
                    Debe = diferencia < 0 ? -diferencia : 0,
                    Concepto = concepto,
                    Nº_Documento = docBanco,
                    Diario = "_CobrosTPV",
                    Fecha = DateTime.Today,
                    FechaVto = DateTime.Today,
                    Asiento = 1,
                    Asiento_Automático = true,
                    Delegación = plantilla.Delegación,
                    FormaVenta = plantilla.FormaVenta,
                    FormaPago = Constantes.FormasPago.TARJETA,
                    Vendedor = plantilla.Vendedor,
                    Liquidado = null,
                    Origen = Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = "NestoAPI",
                    Fecha_Modificación = DateTime.Now
                });
            }

            // Linea banco (DEBE) - siempre una sola linea por el total cobrado
            lineas.Insert(0, new PreContabilidad
            {
                Empresa = empresa,
                Nº_Cuenta = cuentaBanco,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                TipoApunte = TiposExtractoCliente.PAGO,
                Debe = pago.Importe,
                Concepto = concepto,
                Nº_Documento = docBanco,
                Diario = "_CobrosTPV",
                Fecha = DateTime.Today,
                FechaVto = DateTime.Today,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = "ALG",
                FormaVenta = Constantes.FormasVenta.TIENDA_ONLINE,
                FormaPago = Constantes.FormasPago.TARJETA,
                Origen = Empresas.EMPRESA_POR_DEFECTO,
                Usuario = "NestoAPI",
                Fecha_Modificación = DateTime.Now
            });

            return lineas;
        }

        internal static List<EfectoAPagar> NormalizarEfectos(SolicitudPagoTPV solicitud)
        {
            if (solicitud.Efectos != null && solicitud.Efectos.Any())
            {
                return solicitud.Efectos;
            }

            // Compatibilidad: si no hay Efectos pero hay ExtractoClienteId, crear uno
            if (solicitud.ExtractoClienteId.HasValue)
            {
                return new List<EfectoAPagar>
                {
                    new EfectoAPagar
                    {
                        ExtractoClienteId = solicitud.ExtractoClienteId.Value,
                        Importe = solicitud.Importe,
                        Documento = solicitud.Documento,
                        Efecto = solicitud.Efecto,
                        Contacto = solicitud.Contacto,
                        Vendedor = solicitud.Vendedor,
                        FormaVenta = solicitud.FormaVenta,
                        Delegacion = solicitud.Delegacion,
                        TipoApunte = solicitud.TipoApunte
                    }
                };
            }

            return new List<EfectoAPagar>();
        }

        public async Task<PagoTPVDTO> ConsultarPago(int idPago)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV
                    .Include(p => p.PagosTPV_Efectos)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == idPago)
                    .ConfigureAwait(false);

                return pago != null ? MapearADTO(pago) : null;
            }
        }

        public async Task<PagoTPVDTO> ConsultarAuditoria(string numeroOrden)
        {
            using (NVEntities db = new NVEntities())
            {
                PagoTPV pago = await db.PagosTPV
                    .Include(p => p.PagosTPV_Efectos)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.NumeroOrden == numeroOrden)
                    .ConfigureAwait(false);

                return pago != null ? MapearADTO(pago) : null;
            }
        }

        public async Task<List<PagoTPVDTO>> ListarPorCliente(string empresa, string cliente, int limite = 20)
        {
            using (NVEntities db = new NVEntities())
            {
                string empresaPadded = empresa.PadRight(3);
                var pagos = await db.PagosTPV
                    .Include(p => p.PagosTPV_Efectos)
                    .AsNoTracking()
                    .Where(p => p.Empresa == empresaPadded && p.Cliente == cliente)
                    .OrderByDescending(p => p.FechaCreacion)
                    .Take(limite)
                    .ToListAsync()
                    .ConfigureAwait(false);

                return pagos.Select(p => MapearADTO(p)).ToList();
            }
        }

        /// <summary>
        /// Nesto#261: auditoría de enlaces de pago para Administración. Solo lectura.
        /// </summary>
        public async Task<List<PagoTPVAuditoriaDTO>> BuscarAuditoria(FiltroAuditoriaPagosTPV filtro)
        {
            filtro = filtro ?? new FiltroAuditoriaPagosTPV();
            using (NVEntities db = new NVEntities())
            {
                List<PagoTPV> pagos = await AplicarFiltroAuditoria(db.PagosTPV.Include(p => p.PagosTPV_Efectos).AsNoTracking(), filtro)
                    .ToListAsync()
                    .ConfigureAwait(false);

                if (!pagos.Any())
                {
                    return new List<PagoTPVAuditoriaDTO>();
                }

                // Nombres de los clientes: una sola consulta con los números que salen (SQL ignora el relleno de los char).
                List<string> numerosCliente = pagos.Select(p => p.Cliente).Where(c => c != null).Distinct().ToList();
                var clientes = await db.Clientes.AsNoTracking()
                    .Where(c => numerosCliente.Contains(c.Nº_Cliente))
                    .Select(c => new { c.Empresa, c.Nº_Cliente, c.Contacto, c.Nombre, c.ClientePrincipal })
                    .ToListAsync()
                    .ConfigureAwait(false);

                // NestoAPI#849 (01/12/26): el pedido guardado en cada enlace (sin la columna, ninguno: el del concepto)
                var guardados = new Dictionary<int, int>();
                foreach (var porEmpresa in pagos.GroupBy(p => p.Empresa?.Trim()))
                {
                    foreach (KeyValuePair<int, int> g in ColumnaPedidoPagosTPV.PedidosDe(db, porEmpresa.Key, porEmpresa.Select(p => p.Id)))
                    {
                        guardados[g.Key] = g.Value;
                    }
                }

                return pagos.Select(p =>
                {
                    var delCliente = clientes.Where(c => c.Empresa?.Trim() == p.Empresa?.Trim() && c.Nº_Cliente?.Trim() == p.Cliente?.Trim()).ToList();
                    var cliente = delCliente.FirstOrDefault(c => c.Contacto?.Trim() == p.Contacto?.Trim())
                        ?? delCliente.FirstOrDefault(c => c.ClientePrincipal)
                        ?? delCliente.FirstOrDefault();
                    PagoTPVAuditoriaDTO dto = MapearAuditoria(p, cliente?.Nombre);
                    dto.Pedido = PedidoAuditoria(p.Tipo, p.Descripcion, guardados.TryGetValue(p.Id, out int pedido) ? pedido : (int?)null);
                    return dto;
                }).ToList();
            }
        }

        /// <summary>NestoAPI#849: el pedido de un enlace en la auditoría: el guardado y, en los enlaces sin él, el del concepto.</summary>
        internal static int? PedidoAuditoria(string tipo, string concepto, int? pedidoGuardado)
        {
            if (pedidoGuardado.HasValue && pedidoGuardado.Value > 0)
            {
                return pedidoGuardado;
            }
            return string.Equals(tipo?.Trim(), TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase)
                ? EnlacesPagoPedido.PedidoDelConcepto(concepto)
                : null;
        }

        internal static IQueryable<PagoTPV> AplicarFiltroAuditoria(IQueryable<PagoTPV> pagos, FiltroAuditoriaPagosTPV filtro)
        {
            if (!string.IsNullOrWhiteSpace(filtro.NumeroOrden))
            {
                string numeroOrden = filtro.NumeroOrden.Trim().ToUpperInvariant();
                pagos = pagos.Where(p => p.NumeroOrden == numeroOrden);
            }
            else
            {
                if (filtro.FechaDesde.HasValue)
                {
                    DateTime desde = filtro.FechaDesde.Value.Date;
                    pagos = pagos.Where(p => p.FechaCreacion >= desde);
                }
                if (filtro.FechaHasta.HasValue)
                {
                    DateTime hastaExclusive = filtro.FechaHasta.Value.Date.AddDays(1);
                    pagos = pagos.Where(p => p.FechaCreacion < hastaExclusive);
                }
            }

            if (!string.IsNullOrWhiteSpace(filtro.Cliente))
            {
                string cliente = filtro.Cliente.Trim();
                pagos = pagos.Where(p => p.Cliente == cliente);
            }
            if (!string.IsNullOrWhiteSpace(filtro.Usuario))
            {
                string usuario = filtro.Usuario.Trim();
                pagos = pagos.Where(p => p.Usuario != null && p.Usuario.Contains(usuario));
            }
            if (!string.IsNullOrWhiteSpace(filtro.Estado))
            {
                string estado = filtro.Estado.Trim();
                pagos = pagos.Where(p => p.Estado == estado);
            }

            int limite = filtro.Limite.HasValue && filtro.Limite.Value > 0
                ? Math.Min(filtro.Limite.Value, FiltroAuditoriaPagosTPV.LIMITE_MAXIMO)
                : FiltroAuditoriaPagosTPV.LIMITE_POR_DEFECTO;

            return pagos.OrderByDescending(p => p.FechaCreacion).ThenByDescending(p => p.Id).Take(limite);
        }

        internal static PagoTPVAuditoriaDTO MapearAuditoria(PagoTPV pago, string nombreCliente)
        {
            List<PagoTPV_Efecto> efectos = pago.PagosTPV_Efectos?.ToList() ?? new List<PagoTPV_Efecto>();
            List<string> documentos = efectos
                .Select(e => e.Documento?.Trim())
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToList();
            if (!documentos.Any() && !string.IsNullOrWhiteSpace(pago.Documento))
            {
                documentos.Add(pago.Documento.Trim());
            }

            return new PagoTPVAuditoriaDTO
            {
                Id = pago.Id,
                NumeroOrden = pago.NumeroOrden?.Trim(),
                Tipo = pago.Tipo,
                Estado = pago.Estado,
                Empresa = pago.Empresa?.Trim(),
                Cliente = pago.Cliente?.Trim(),
                Contacto = pago.Contacto?.Trim(),
                NombreCliente = nombreCliente?.Trim(),
                Importe = pago.Importe,
                Descripcion = pago.Descripcion,
                Usuario = pago.Usuario,
                FechaCreacion = pago.FechaCreacion,
                FechaActualizacion = pago.FechaActualizacion,
                Correo = string.IsNullOrWhiteSpace(pago.Correo) ? null : pago.Correo.Trim(),
                Movil = string.IsNullOrWhiteSpace(pago.Movil) ? null : pago.Movil.Trim(),
                CodigoRespuesta = pago.CodigoRespuesta,
                CodigoAutorizacion = pago.CodigoAutorizacion,
                MetodoPago = pago.MetodoPago,
                NumeroEfectos = efectos.Count,
                Documentos = string.Join(", ", documentos)
            };
        }

        internal static PagoTPVDTO MapearADTO(PagoTPV pago)
        {
            var dto = new PagoTPVDTO
            {
                Id = pago.Id,
                NumeroOrden = pago.NumeroOrden,
                Tipo = pago.Tipo,
                Empresa = pago.Empresa?.Trim(),
                Cliente = pago.Cliente?.Trim(),
                Contacto = pago.Contacto?.Trim(),
                Importe = pago.Importe,
                Descripcion = pago.Descripcion,
                Correo = pago.Correo,
                Movil = pago.Movil,
                Estado = pago.Estado,
                CodigoRespuesta = pago.CodigoRespuesta,
                CodigoAutorizacion = pago.CodigoAutorizacion,
                FechaCreacion = pago.FechaCreacion,
                FechaActualizacion = pago.FechaActualizacion,
                Usuario = pago.Usuario,
                ExtractoClienteId = pago.ExtractoClienteId,
                Documento = pago.Documento?.Trim(),
                Efecto = pago.Efecto?.Trim(),
                Vendedor = pago.Vendedor?.Trim(),
                FormaVenta = pago.FormaVenta?.Trim(),
                Delegacion = pago.Delegacion?.Trim(),
                TipoApunte = pago.TipoApunte?.Trim(),
                PagoOriginalId = pago.PagoOriginalId
            };

            if (pago.PagosTPV_Efectos != null && pago.PagosTPV_Efectos.Any())
            {
                dto.Efectos = pago.PagosTPV_Efectos.Select(e => new EfectoTPVDTO
                {
                    Id = e.Id,
                    ExtractoClienteId = e.ExtractoClienteId,
                    Importe = e.Importe,
                    Documento = e.Documento?.Trim(),
                    Efecto = e.Efecto?.Trim(),
                    Contacto = e.Contacto?.Trim(),
                    Vendedor = e.Vendedor?.Trim(),
                    FormaVenta = e.FormaVenta?.Trim(),
                    Delegacion = e.Delegacion?.Trim(),
                    TipoApunte = e.TipoApunte?.Trim()
                }).ToList();
            }

            return dto;
        }

        private const string URL_LOGO = "https://www.productosdeesteticaypeluqueriaprofesional.com/img/cms/Landing/logo.png";
        // NestoAPI#706: Google Play con el referrer de instalación de cada correo
        internal const string UTM_SOURCE_CORREO_PRECOBRO = "correo_precobro";
        internal const string UTM_SOURCE_CORREO_PAGO_DENEGADO = "correo_pago_denegado";

        /// <summary>
        /// App de clientes (09/12/26): el bloque único de la app (<see cref="BloqueAppCorreo"/>) como fila de la tarjeta del correo, tras el
        /// contenido y antes del pie (antes, el distintivo suelto en el pie). Vacía si el cliente ya tiene la app.
        /// </summary>
        internal static string FilaBloqueApp(CorreoConBloqueApp correo, PagoTPV pago)
        {
            string bloque = BloqueAppCorreo.Html(correo, pago?.Empresa, pago?.Cliente, pago?.Correo);
            return string.IsNullOrEmpty(bloque) ? string.Empty : "<tr><td style='padding:0 35px 10px 35px'>" + bloque + "</td></tr>";
        }

        /// <summary>
        /// Envía correo al cliente con el enlace de pago generado.
        /// Issue #139: Correo pre-cobro. Si el correo es null, no envía.
        /// </summary>
        internal void EnviarCorreoPreCobro(PagoTPV pago, List<EfectoAPagar> efectos, string urlPaginaPago)
        {
            if (string.IsNullOrWhiteSpace(pago.Correo))
            {
                return;
            }

            try
            {
                string filasEfectos = "";
                bool alternar = false;
                if (efectos != null && efectos.Any())
                {
                    foreach (var e in efectos)
                    {
                        string bgColor = alternar ? "background-color:#faf5f7;" : "";
                        filasEfectos +=
                            $"<tr style='{bgColor}'>" +
                            $"<td style='padding:10px;border-bottom:1px solid #f0e8ec'>{e.Documento?.Trim()}</td>" +
                            $"<td style='padding:10px;border-bottom:1px solid #f0e8ec;text-align:right;white-space:nowrap'>{e.Importe:N2} &euro;</td></tr>";
                        alternar = !alternar;
                    }
                }

                string seccionEfectos = efectos != null && efectos.Any()
                    ? $@"<table style='border-collapse:collapse;width:100%;margin:20px 0'>
                        <tr style='background:#f8f4f6'>
                            <th style='padding:10px;text-align:left;border-bottom:2px solid #d4a5b5;color:#6b3a5d'>Documento</th>
                            <th style='padding:10px;text-align:right;border-bottom:2px solid #d4a5b5;color:#6b3a5d'>Importe</th>
                        </tr>
                        {filasEfectos}
                        <tr style='background:#f8f4f6'>
                            <td style='padding:10px;font-weight:bold;color:#6b3a5d'>Total</td>
                            <td style='padding:10px;font-weight:bold;text-align:right;color:#6b3a5d'>{pago.Importe:N2} &euro;</td>
                        </tr>
                    </table>"
                    : $"<p style='font-size:24px;font-weight:bold;color:#6b3a5d;text-align:center;margin:20px 0'>{pago.Importe:N2} &euro;</p>";

                string filaApp = FilaBloqueApp(CorreoConBloqueApp.EnlacePago, pago);
                string html = $@"<!DOCTYPE html>
<html>
<head><meta charset='utf-8'></head>
<body style='margin:0;padding:0;background-color:#f8f4f6;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Arial,sans-serif'>
    <table width='100%' cellpadding='0' cellspacing='0' style='background-color:#f8f4f6;padding:20px 0'>
        <tr><td align='center'>
            <table width='600' cellpadding='0' cellspacing='0' style='background:white;border-radius:12px;overflow:hidden;box-shadow:0 2px 12px rgba(0,0,0,0.08)'>
                <!-- Cabecera con logo -->
                <tr>
                    <td style='background:linear-gradient(135deg,#8b5a6b 0%,#6b3a5d 100%);padding:30px;text-align:center'>
                        <img src='{URL_LOGO}' alt='Nueva Visi&oacute;n' style='max-width:180px;height:auto' />
                    </td>
                </tr>
                <!-- Contenido -->
                <tr>
                    <td style='padding:30px 35px'>
                        <h1 style='color:#6b3a5d;font-size:22px;margin:0 0 15px 0'>Enlace de pago</h1>
                        <p style='color:#555;font-size:15px;line-height:1.6;margin:0 0 5px 0'>
                            Estimado cliente,
                        </p>
                        <p style='color:#555;font-size:15px;line-height:1.6;margin:0 0 20px 0'>
                            Le hemos preparado un enlace de pago seguro para que pueda realizar su abono de forma r&aacute;pida y c&oacute;moda.
                        </p>
                        {seccionEfectos}
                        <table role='presentation' cellpadding='0' cellspacing='0' border='0' align='center' style='margin:25px auto'>
                            <tr>
                                <td bgcolor='#6b3a5d' style='border-radius:8px;background:linear-gradient(135deg,#8b5a6b 0%,#6b3a5d 100%)'>
                                    <a href='{urlPaginaPago}' style='display:inline-block;padding:14px 40px;color:#ffffff;text-decoration:none;font-size:16px;font-weight:bold;letter-spacing:0.5px;border-radius:8px'>
                                        Realizar pago seguro
                                    </a>
                                </td>
                            </tr>
                        </table>
                        <p style='color:#999;font-size:12px;text-align:center;margin:15px 0 0 0'>
                            El pago se realiza a trav&eacute;s de la pasarela segura Redsys, con la m&aacute;xima protecci&oacute;n para sus datos.
                        </p>
                    </td>
                </tr>
                <!-- App de clientes (09/12/26): el bloque único de la app, tras el contenido y antes del pie -->
                {filaApp}
                <!-- Pie -->
                <tr>
                    <td style='background:#f8f4f6;padding:20px 35px;border-top:1px solid #f0e8ec'>
                        <p style='color:#999;font-size:12px;margin:0;text-align:center'>
                            &iquest;Tiene alguna duda? Contacte con nosotros en
                            <a href='mailto:administracion@nuevavision.es' style='color:#8b5a6b'>administracion@nuevavision.es</a>
                        </p>
                        <p style='color:#ccc;font-size:11px;margin:8px 0 0 0;text-align:center'>
                            Nueva Visi&oacute;n &middot; Distribuci&oacute;n de productos de est&eacute;tica y peluquer&iacute;a profesional
                        </p>
                    </td>
                </tr>
            </table>
        </td></tr>
    </table>
</body>
</html>";

                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Correos.CORREO_ADMON, "Nueva Visión");
                    mail.To.Add(pago.Correo);
                    mail.Subject = $"Enlace de pago - {pago.Descripcion ?? "Nueva Visión"}";
                    mail.Body = html;
                    mail.IsBodyHtml = true;
                    _servicioCorreo.EnviarCorreoSMTP(mail);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoPreCobro] Error enviando correo a {pago.Correo}: {ex.Message}");
            }
        }

        /// <summary>
        /// Envía correo a administración con los detalles del cobro realizado.
        /// Issue #139: Correo post-cobro.
        /// </summary>
        /// <summary>
        /// NestoAPI#565: el aviso se compone aquí (con el pago aún en memoria) y se envía en segundo plano.
        /// Devuelve la tarea para los tests; quien llama no la espera. Nunca lanza.
        /// </summary>
        internal Task AvisarCobroEnAplicaciones(PagoTPV pago, string errorContabilizacion = null)
        {
            try
            {
                NotificacionPushDTO notificacion = AvisoCobroNestoPago.ComponerNotificacion(pago, errorContabilizacion);
                if (notificacion == null)
                {
                    return Task.CompletedTask;
                }
                string usuario = pago.Usuario;
                return Task.Run(async () =>
                {
                    try
                    {
                        await AvisoCobroNestoPago.Avisar(usuario, notificacion, CrearNotificaciones()).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logService.LogError($"[CobroNestoPago #565] Error al avisar del cobro {pago.NumeroOrden}: {ex.Message}", ex);
                    }
                });
            }
            catch (Exception ex)
            {
                _logService.LogError($"[CobroNestoPago #565] Error al componer el aviso del cobro {pago?.NumeroOrden}: {ex.Message}", ex);
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// NestoAPI#849 (corte 1): al crear un enlace de pago (TPV virtual) o el cobro de un pedido de la app, guarda en el enlace el
        /// pedido de la solicitud o el que identifica el concepto, solo si existe y es del mismo cliente. Devuelve el guardado (o null).
        /// Nunca lanza: si algo falla, el enlace sale igual (y el pedido se seguirá sacando del concepto).
        /// </summary>
        internal async Task<int?> GuardarPedidoDelEnlace(PagoTPV pago, SolicitudPagoTPV solicitud)
        {
            try
            {
                if (pago == null || solicitud == null || string.IsNullOrWhiteSpace(pago.Cliente))
                {
                    return null;
                }
                bool esEnlace = string.Equals(pago.Tipo?.Trim(), TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase);
                if (!esEnlace && !solicitud.Pedido.HasValue)
                {
                    return null;
                }
                string empresa = (pago.Empresa ?? Empresas.EMPRESA_POR_DEFECTO).Trim();
                string cliente = pago.Cliente.Trim();
                // 01/12/26: en un enlace, el pedido que manda quien lo crea (PedidoRelacionado) y, sin él, el del concepto
                int? pedidoSolicitud = solicitud.Pedido ?? (esEnlace ? solicitud.PedidoRelacionado : null);
                int? pedido = await EnlacesPagoPedido.PedidoAGuardar(pedidoSolicitud, esEnlace ? solicitud.Descripcion : null,
                    p => PedidoEsDelCliente(empresa, cliente, p)).ConfigureAwait(false);
                if (!pedido.HasValue)
                {
                    return null;
                }
                return await GuardarPedidoEnlace(pago.Id, empresa, pedido.Value).ConfigureAwait(false) ? pedido : null;
            }
            catch (Exception ex)
            {
                _logService?.LogError($"[Enlaces de pago #849] No se ha podido guardar el pedido del enlace {pago?.Id}: {ex.Message}", ex);
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#849 (01/12/26): si quien crea el enlace mandó <see cref="SolicitudPagoTPV.PedidoRelacionado"/> y no se ha guardado ese
        /// pedido (no existe, es de otro cliente o falta la columna), un aviso en la respuesta. El enlace se crea igual.
        /// </summary>
        internal static AvisoEnlacePago AvisoPedidoRelacionadoNoGuardado(int? pedidoRelacionado, int? pedidoGuardado)
        {
            if (!pedidoRelacionado.HasValue || pedidoRelacionado.Value <= 0 || pedidoGuardado == pedidoRelacionado)
            {
                return null;
            }
            return new AvisoEnlacePago
            {
                Codigo = CodigosAvisoEnlacePago.PEDIDO_NO_GUARDADO,
                Texto = $"No se ha podido asociar el pedido {pedidoRelacionado.Value} al enlace (no existe o no es de este cliente): " +
                    "el enlace se ha creado igual, sin pedido."
            };
        }

        private static async Task<bool> PedidoExisteYEsDelCliente(string empresa, string cliente, int pedido)
        {
            using (var db = new NVEntities())
            {
                return await db.CabPedidoVtas.AsNoTracking()
                    .AnyAsync(c => c.Empresa == empresa && c.Número == pedido && c.Nº_Cliente == cliente).ConfigureAwait(false);
            }
        }

        private static async Task<bool> GuardarPedidoEnlaceEnBD(int idPago, string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return await ColumnaPedidoPagosTPV.Guardar(db, idPago, empresa, pedido).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// NestoAPI#679 (punto 2): los avisos al generar el enlace de pago de un pedido (por el concepto). Nunca lanza: si algo
        /// falla, el enlace sale igual y sin avisos.
        /// </summary>
        internal async Task<List<AvisoEnlacePago>> AvisosAlGenerarEnlace(string empresa, string concepto, int? pedidoGuardado = null)
        {
            try
            {
                // NestoAPI#849: el pedido guardado en el enlace manda; el concepto, de respaldo
                int? pedido = EnlacesPagoPedido.PedidoDelEnlace(pedidoGuardado, concepto);
                if (!pedido.HasValue)
                {
                    return new List<AvisoEnlacePago>();
                }
                DatosPedidoEnlacePago datos = await LeerDatosPedidoEnlace(empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO, pedido.Value).ConfigureAwait(false);
                return EnlacesPagoPedido.AvisosAlGenerar(pedido.Value, datos);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Enlace de pago #679] No se pudo comprobar el reembolso del pedido del enlace «{concepto}»: {ex.Message}", ex);
                return new List<AvisoEnlacePago>();
            }
        }

        /// <summary>
        /// NestoAPI#679 (punto 3): el enlace de un pedido se ha cobrado; si su envío va en reparto con reembolso hay que avisar
        /// a logística ya. Solo se encola (lo comprueba el job): la notificación de Redsys no espera. Nunca lanza.
        /// </summary>
        /// <summary>NestoAPI#773: el aviso a la PDA del reparto que generó el enlace. Nunca lanza.</summary>
        internal async Task AvisarCobroDelReparto(PagoTPV pago)
        {
            try
            {
                if (AvisarCobroReparto != null && !EsCobroDeLaTienda(pago))
                {
                    await AvisarCobroReparto(pago).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Cobro con tarjeta #773] No se pudo avisar a la PDA del cobro {pago?.NumeroOrden}: {ex.Message}", ex);
            }
        }

        internal void AvisarSiElEnvioVaContraReembolso(PagoTPV pago)
        {
            try
            {
                if (pago == null || !string.Equals(pago.Tipo?.Trim(), TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                // NestoAPI#849 (01/12/26): el pedido guardado en el enlace manda; el concepto, de respaldo (la lectura por defecto es
                // síncrona: Task.FromResult)
                int? guardado = LeerPedidoGuardadoEnlace?.Invoke(pago.Id, pago.Empresa?.Trim() ?? Empresas.EMPRESA_POR_DEFECTO)?.GetAwaiter().GetResult();
                int? pedido = EnlacesPagoPedido.PedidoDelEnlace(guardado, pago.Descripcion);
                if (!pedido.HasValue || !EnlacesPagoPedido.EsEnlaceDelPedido(pago.Tipo, pago.Descripcion, pedido.Value, guardado))
                {
                    return;
                }
                EncolarAvisoCobroConReembolso(pago.Id);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Enlace de pago #679] No se pudo encolar el aviso de reembolso del cobro {pago?.NumeroOrden}: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// NestoAPI#611: el cobro del enlace de una inscripción (Documento «INS{id}») la pasa a Pagada. El dinero ya está
        /// contabilizado como un cobro a cuenta en el extracto del cliente (ContabilizarCobro); que esto falle no puede tirar el
        /// procesado del pago: va a ELMAH y la inscripción se marca a mano. Nunca lanza.
        /// </summary>
        internal async Task RegistrarCobroInscripcionEvento(PagoTPV pago)
        {
            if (!Eventos.CobroInscripcionEvento.EsEnlaceDeInscripcion(pago))
            {
                return;
            }
            try
            {
                await RegistrarCobroInscripcion(pago.PagoOriginalId ?? pago.Id, pago.Importe).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Inscripciones #611] Cobrado el enlace {pago.NumeroOrden} ({pago.Documento?.Trim()}), pero no se " +
                    $"ha podido marcar la inscripción como pagada: {ex.Message}", ex);
            }
        }

        /// <param name="textoContabilizacion">Carlos 02/12/26: la fila «Contabilizado» (<see cref="ReglaTextoContabilizacionCobro"/>); null = sin fila.
        /// Si algún día el reintento manda también este correo, basta con llamarlo con el texto de su resultado.</param>
        internal void EnviarCorreoPostCobro(PagoTPV pago, string errorContabilizacion = null, string textoContabilizacion = null)
        {
            try
            {
                string filaContabilizado = string.IsNullOrWhiteSpace(textoContabilizacion)
                    ? ""
                    : $"<tr><td style='padding:6px 0;color:#888'>Contabilizado</td><td style='padding:6px 0'>{HttpUtility.HtmlEncode(textoContabilizacion)}</td></tr>";
                string filasEfectos = "";
                if (pago.PagosTPV_Efectos != null && pago.PagosTPV_Efectos.Any())
                {
                    bool alternar = false;
                    foreach (var e in pago.PagosTPV_Efectos)
                    {
                        string bgColor = alternar ? "background-color:#f9f9f9;" : "";
                        filasEfectos +=
                            $"<tr style='{bgColor}'>" +
                            $"<td style='padding:8px;border-bottom:1px solid #eee'>{e.Documento?.Trim()}</td>" +
                            $"<td style='padding:8px;border-bottom:1px solid #eee'>{e.Efecto?.Trim()}</td>" +
                            $"<td style='padding:8px;border-bottom:1px solid #eee'>{e.Contacto?.Trim()}</td>" +
                            $"<td style='padding:8px;border-bottom:1px solid #eee;text-align:right'>{e.Importe:N2} &euro;</td></tr>";
                        alternar = !alternar;
                    }
                }

                // Issue #143: Alerta de error de contabilización
                string seccionError = !string.IsNullOrEmpty(errorContabilizacion)
                    ? $@"<div style='background:#fdecea;border:1px solid #f5c6cb;border-radius:6px;padding:15px;margin:0 0 15px 0'>
                        <strong style='color:#c0392b'>ERROR: No se ha podido contabilizar el cobro</strong>
                        <p style='color:#721c24;margin:8px 0 0 0;font-size:13px'>{HttpUtility.HtmlEncode(errorContabilizacion)}</p>
                    </div>"
                    : "";

                string seccionEfectos = pago.PagosTPV_Efectos != null && pago.PagosTPV_Efectos.Any()
                    ? $@"<h3 style='color:#333;font-size:14px;margin:20px 0 10px 0'>Efectos cobrados</h3>
                    <table style='border-collapse:collapse;width:100%'>
                        <tr style='background:#f5f5f5'>
                            <th style='padding:8px;text-align:left;border-bottom:2px solid #ddd;font-size:12px'>Documento</th>
                            <th style='padding:8px;text-align:left;border-bottom:2px solid #ddd;font-size:12px'>Efecto</th>
                            <th style='padding:8px;text-align:left;border-bottom:2px solid #ddd;font-size:12px'>Contacto</th>
                            <th style='padding:8px;text-align:right;border-bottom:2px solid #ddd;font-size:12px'>Importe</th>
                        </tr>
                        {filasEfectos}
                    </table>"
                    : "";

                string html = $@"<!DOCTYPE html>
<html>
<head><meta charset='utf-8'></head>
<body style='margin:0;padding:0;background-color:#f4f4f4;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Arial,sans-serif'>
    <table width='100%' cellpadding='0' cellspacing='0' style='background-color:#f4f4f4;padding:20px 0'>
        <tr><td align='center'>
            <table width='600' cellpadding='0' cellspacing='0' style='background:white;border-radius:8px;overflow:hidden;box-shadow:0 2px 8px rgba(0,0,0,0.06)'>
                <!-- Cabecera -->
                <tr>
                    <td style='background:#27ae60;padding:20px 30px;text-align:center'>
                        <img src='{URL_LOGO}' alt='Nueva Visi&oacute;n' style='max-width:120px;height:auto;margin-bottom:8px' />
                        <h1 style='color:white;font-size:18px;margin:0'>Cobro NestoPago realizado</h1>
                    </td>
                </tr>
                <!-- Datos del cobro -->
                <tr>
                    <td style='padding:25px 30px'>
                        {seccionError}
                        <table style='width:100%;font-size:14px'>
                            <tr><td style='padding:6px 0;color:#888;width:140px'>Cliente</td><td style='padding:6px 0;font-weight:bold'>{pago.Cliente?.Trim()}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Concepto</td><td style='padding:6px 0'>{HttpUtility.HtmlEncode(pago.Descripcion?.Trim())}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Importe</td><td style='padding:6px 0;font-weight:bold;color:#27ae60;font-size:18px'>{pago.Importe:N2} &euro;</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>N&ordm; Orden</td><td style='padding:6px 0'>{pago.NumeroOrden}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Autorizaci&oacute;n</td><td style='padding:6px 0'>{pago.CodigoAutorizacion}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Fecha</td><td style='padding:6px 0'>{pago.FechaActualizacion:g}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Correo cliente</td><td style='padding:6px 0'>{pago.Correo}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Usuario</td><td style='padding:6px 0'>{pago.Usuario}</td></tr>
                            {filaContabilizado}
                        </table>
                        {seccionEfectos}
                    </td>
                </tr>
            </table>
        </td></tr>
    </table>
</body>
</html>";

                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Correos.CORREO_ADMON, "NestoPago");
                    mail.To.Add(Correos.CORREO_ADMON);

                    // Issue #142: CC al creador del enlace de pago
                    string correoCreador = ObtenerCorreoUsuario(pago.Usuario);
                    if (!string.IsNullOrEmpty(correoCreador))
                    {
                        try
                        {
                            mail.CC.Add(correoCreador);
                        }
                        catch
                        {
                            // Si el correo no es válido, ignorar
                        }
                    }

                    string prefijoAsunto = !string.IsNullOrEmpty(errorContabilizacion) ? "ERROR " : "";
                    mail.Subject = $"{prefijoAsunto}Cobro NestoPago: {pago.Importe:C} - Cliente {pago.Cliente?.Trim()}";
                    mail.Body = html;
                    mail.IsBodyHtml = true;
                    _servicioCorreo.EnviarCorreoSMTP(mail);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoPostCobro] Error enviando correo post-cobro: {ex.Message}");
            }
        }

        /// <summary>
        /// Obtiene el correo electrónico de un usuario.
        /// Si el usuario ya es un email, lo devuelve directamente.
        /// Si es un usuario de Windows (DOMINIO\Usuario), lee el parámetro Parametros.Claves.CorreoDefecto.
        /// </summary>
        internal string ObtenerCorreoUsuario(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }

            // Si ya parece un email, devolverlo directamente
            if (usuario.Contains("@"))
            {
                return usuario.Trim();
            }

            // Extraer nombre de usuario sin dominio (NUEVAVISION\Lidia → Lidia)
            string nombreUsuario = usuario.Contains("\\")
                ? usuario.Substring(usuario.IndexOf('\\') + 1)
                : usuario;

            try
            {
                return _lectorParametros.LeerParametro(
                    Empresas.EMPRESA_POR_DEFECTO, nombreUsuario, Parametros.Claves.CorreoDefecto);
            }
            catch
            {
                return null;
            }
        }

        internal void EnviarCorreoAlertaPago(string titulo, string detalle, ResultadoValidacionNotificacion resultado)
        {
            try
            {
                string html = $@"<!DOCTYPE html>
<html>
<head><meta charset='utf-8'></head>
<body style='margin:0;padding:0;background-color:#f4f4f4;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Arial,sans-serif'>
    <table width='100%' cellpadding='0' cellspacing='0' style='background-color:#f4f4f4;padding:20px 0'>
        <tr><td align='center'>
            <table width='600' cellpadding='0' cellspacing='0' style='background:white;border-radius:8px;overflow:hidden;box-shadow:0 2px 8px rgba(0,0,0,0.06)'>
                <tr>
                    <td style='background:#c0392b;padding:20px 30px;text-align:center'>
                        <img src='{URL_LOGO}' alt='Nueva Visi&oacute;n' style='max-width:120px;height:auto;margin-bottom:8px' />
                        <h1 style='color:white;font-size:18px;margin:0'>ALERTA NestoPago</h1>
                    </td>
                </tr>
                <tr>
                    <td style='padding:25px 30px'>
                        <div style='background:#fdecea;border:1px solid #f5c6cb;border-radius:6px;padding:15px;margin:0 0 15px 0'>
                            <strong style='color:#c0392b'>{HttpUtility.HtmlEncode(titulo)}</strong>
                        </div>
                        <table style='width:100%;font-size:14px'>
                            <tr><td style='padding:6px 0;color:#888;width:160px'>N&ordm; Orden Redsys</td><td style='padding:6px 0;font-weight:bold'>{resultado?.NumeroOrden}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Pago autorizado</td><td style='padding:6px 0;font-weight:bold'>{(resultado?.PagoAutorizado == true ? "SI" : "NO")}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>C&oacute;digo respuesta</td><td style='padding:6px 0'>{resultado?.CodigoRespuesta}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>C&oacute;digo autorizaci&oacute;n</td><td style='padding:6px 0'>{resultado?.CodigoAutorizacion}</td></tr>
                        </table>
                        <p style='color:#555;font-size:13px;margin:15px 0 0 0;padding:10px;background:#f9f9f9;border-radius:4px;word-break:break-all'>
                            {HttpUtility.HtmlEncode(detalle)}
                        </p>
                        <p style='color:#999;font-size:12px;margin:15px 0 0 0'>
                            Este correo se ha generado autom&aacute;ticamente porque se ha recibido una notificaci&oacute;n de Redsys
                            que no se ha podido procesar correctamente. Es necesario investigar y actuar manualmente.
                        </p>
                    </td>
                </tr>
            </table>
        </td></tr>
    </table>
</body>
</html>";

                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Correos.CORREO_ADMON, "NestoPago");
                    mail.To.Add(Correos.CORREO_ADMON);
                    mail.Subject = $"ALERTA NestoPago: {titulo} - Orden {resultado?.NumeroOrden}";
                    mail.Body = html;
                    mail.IsBodyHtml = true;
                    _servicioCorreo.EnviarCorreoSMTP(mail);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoAlertaPago] Error enviando correo de alerta: {ex.Message}. Alerta original: {detalle}");
            }
        }

        internal const int LIMITE_REINTENTOS_PAGO = 3;

        internal async Task RegenerarPagoDenegado(PagoTPV pagoDenegado, NVEntities db)
        {
            // Ningun cobro de la tienda es un enlace de pago: el pago se cancela o deniega DENTRO
            // de la app y es la app quien ofrece reintentarlo. Generar aquí un enlace y mandar el
            // correo de "Pago no procesado" confunde (detectado por Carlos el 01/09/26 con el
            // primer pedido real: canceló en la pasarela y le llegó el correo del circuito de
            // enlaces). Vale para el cobro del pedido (#436), para el alta de tarjeta (#178) y
            // para el del carrito (TNV#68), que ademas no ha llegado a crear pedido ninguno.
            if (EsCobroDeLaTienda(pagoDenegado))
            {
                return;
            }

            // Buscar el pago raíz de la cadena de reintentos
            int pagoRaizId = pagoDenegado.PagoOriginalId ?? pagoDenegado.Id;

            // Contar reintentos previos vinculados al pago raíz
            int reintentosPrevios = await db.PagosTPV
                .CountAsync(p => p.PagoOriginalId == pagoRaizId)
                .ConfigureAwait(false);

            if (reintentosPrevios >= LIMITE_REINTENTOS_PAGO)
            {
                EnviarCorreoLimiteReintentos(pagoDenegado);
                return;
            }

            // Crear nuevos parámetros Redsys
            string urlBase = "https://api.nuevavision.es";
            string urlNotificacion = urlBase + "/api/Pagos/NotificacionRedsys";
            string urlOk = urlBase + "/pago/ok.html";
            string urlKo = urlBase + "/pago/ko.html";

            ParametrosRedsysFirmados parametros = _redsysService.CrearParametrosTPVVirtual(
                pagoDenegado.Importe,
                pagoDenegado.Descripcion,
                pagoDenegado.Correo,
                pagoDenegado.Cliente,
                urlNotificacion,
                urlOk,
                urlKo,
                pagoDenegado.MetodoPago);

            // Crear nuevo PagoTPV con los mismos datos
            var nuevoPago = new PagoTPV
            {
                NumeroOrden = parametros.NumeroOrden,
                Tipo = pagoDenegado.Tipo,
                Empresa = pagoDenegado.Empresa,
                Cliente = pagoDenegado.Cliente,
                Contacto = pagoDenegado.Contacto,
                Importe = pagoDenegado.Importe,
                Descripcion = pagoDenegado.Descripcion,
                Correo = pagoDenegado.Correo,
                Movil = pagoDenegado.Movil,
                ExtractoClienteId = pagoDenegado.ExtractoClienteId,
                Documento = pagoDenegado.Documento,
                Efecto = pagoDenegado.Efecto,
                Vendedor = pagoDenegado.Vendedor,
                FormaVenta = pagoDenegado.FormaVenta,
                Delegacion = pagoDenegado.Delegacion,
                TipoApunte = pagoDenegado.TipoApunte,
                Estado = Constantes.EstadosPagoTPV.PENDIENTE,
                FechaCreacion = DateTime.Now,
                Usuario = pagoDenegado.Usuario,
                TokenAcceso = Guid.NewGuid(),
                PagoOriginalId = pagoRaizId,
                MetodoPago = pagoDenegado.MetodoPago
            };

            db.PagosTPV.Add(nuevoPago);
            await db.SaveChangesAsync().ConfigureAwait(false);

            // NestoAPI#849 (01/12/26): el enlace nuevo es del mismo pedido que el denegado (las columnas están fuera del EDMX)
            _ = await ColumnaPedidoPagosTPV.CopiarDe(db, pagoDenegado.Id, nuevoPago.Id).ConfigureAwait(false);
            // A6 (11/12/26): y paga el mismo recibo ya liquidado
            _ = await ColumnaEfectoLiquidadoPagosTPV.CopiarDe(db, pagoDenegado.Id, nuevoPago.Id).ConfigureAwait(false);

            // Duplicar efectos
            if (pagoDenegado.PagosTPV_Efectos != null)
            {
                foreach (var efecto in pagoDenegado.PagosTPV_Efectos)
                {
                    db.PagosTPV_Efectos.Add(new PagoTPV_Efecto
                    {
                        IdPago = nuevoPago.Id,
                        ExtractoClienteId = efecto.ExtractoClienteId,
                        Importe = efecto.Importe,
                        Documento = efecto.Documento,
                        Efecto = efecto.Efecto,
                        Contacto = efecto.Contacto,
                        Vendedor = efecto.Vendedor,
                        FormaVenta = efecto.FormaVenta,
                        Delegacion = efecto.Delegacion,
                        TipoApunte = efecto.TipoApunte
                    });
                }
                await db.SaveChangesAsync().ConfigureAwait(false);
            }

            string urlPaginaPago = $"https://api.nuevavision.es/pago/{nuevoPago.TokenAcceso}";
            EnviarCorreoPagoDenegado(pagoDenegado, urlPaginaPago);
        }

        internal void EnviarCorreoPagoDenegado(PagoTPV pagoDenegado, string urlNuevoPago)
        {
            try
            {
                string filasEfectos = "";
                if (pagoDenegado.PagosTPV_Efectos != null && pagoDenegado.PagosTPV_Efectos.Any())
                {
                    bool alternar = false;
                    foreach (var e in pagoDenegado.PagosTPV_Efectos)
                    {
                        string bgColor = alternar ? "background-color:#fef5f5;" : "";
                        filasEfectos +=
                            $"<tr style='{bgColor}'>" +
                            $"<td style='padding:10px;border-bottom:1px solid #f0e0e0'>{e.Documento?.Trim()}</td>" +
                            $"<td style='padding:10px;border-bottom:1px solid #f0e0e0;text-align:right;white-space:nowrap'>{e.Importe:N2} &euro;</td></tr>";
                        alternar = !alternar;
                    }
                }

                string seccionEfectos = pagoDenegado.PagosTPV_Efectos != null && pagoDenegado.PagosTPV_Efectos.Any()
                    ? $@"<table style='border-collapse:collapse;width:100%;margin:20px 0'>
                        <tr style='background:#fef5f5'>
                            <th style='padding:10px;text-align:left;border-bottom:2px solid #e8b4b4;color:#8b3a3a'>Documento</th>
                            <th style='padding:10px;text-align:right;border-bottom:2px solid #e8b4b4;color:#8b3a3a'>Importe</th>
                        </tr>
                        {filasEfectos}
                        <tr style='background:#fef5f5'>
                            <td style='padding:10px;font-weight:bold;color:#8b3a3a'>Total</td>
                            <td style='padding:10px;font-weight:bold;text-align:right;color:#8b3a3a'>{pagoDenegado.Importe:N2} &euro;</td>
                        </tr>
                    </table>"
                    : $"<p style='font-size:24px;font-weight:bold;color:#8b3a3a;text-align:center;margin:20px 0'>{pagoDenegado.Importe:N2} &euro;</p>";

                string filaApp = FilaBloqueApp(CorreoConBloqueApp.PagoDenegado, pagoDenegado);
                string html = $@"<!DOCTYPE html>
<html>
<head><meta charset='utf-8'></head>
<body style='margin:0;padding:0;background-color:#fef5f5;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Arial,sans-serif'>
    <table width='100%' cellpadding='0' cellspacing='0' style='background-color:#fef5f5;padding:20px 0'>
        <tr><td align='center'>
            <table width='600' cellpadding='0' cellspacing='0' style='background:white;border-radius:12px;overflow:hidden;box-shadow:0 2px 12px rgba(0,0,0,0.08)'>
                <!-- Cabecera con logo -->
                <tr>
                    <td style='background:linear-gradient(135deg,#c0392b 0%,#8b3a3a 100%);padding:30px;text-align:center'>
                        <img src='{URL_LOGO}' alt='Nueva Visi&oacute;n' style='max-width:180px;height:auto' />
                    </td>
                </tr>
                <!-- Contenido -->
                <tr>
                    <td style='padding:30px 35px'>
                        <h1 style='color:#8b3a3a;font-size:22px;margin:0 0 15px 0'>Pago no procesado</h1>
                        <p style='color:#555;font-size:15px;line-height:1.6;margin:0 0 5px 0'>
                            Estimado cliente,
                        </p>
                        <p style='color:#555;font-size:15px;line-height:1.6;margin:0 0 20px 0'>
                            Le informamos de que su intento de pago no ha podido ser procesado. No se ha realizado ning&uacute;n cargo en su tarjeta.
                        </p>
                        <p style='color:#555;font-size:15px;line-height:1.6;margin:0 0 20px 0'>
                            Hemos generado autom&aacute;ticamente un nuevo enlace de pago para que pueda reintentar la operaci&oacute;n cuando lo desee.
                        </p>
                        {seccionEfectos}
                        <table role='presentation' cellpadding='0' cellspacing='0' border='0' align='center' style='margin:25px auto'>
                            <tr>
                                <td bgcolor='#6b3a5d' style='border-radius:8px;background:linear-gradient(135deg,#8b5a6b 0%,#6b3a5d 100%)'>
                                    <a href='{urlNuevoPago}' style='display:inline-block;padding:14px 40px;color:#ffffff;text-decoration:none;font-size:16px;font-weight:bold;letter-spacing:0.5px;border-radius:8px'>
                                        Reintentar pago seguro
                                    </a>
                                </td>
                            </tr>
                        </table>
                        <p style='color:#999;font-size:12px;text-align:center;margin:15px 0 0 0'>
                            El pago se realiza a trav&eacute;s de la pasarela segura Redsys, con la m&aacute;xima protecci&oacute;n para sus datos.
                        </p>
                    </td>
                </tr>
                <!-- App de clientes (09/12/26): el bloque único de la app, tras el contenido y antes del pie -->
                {filaApp}
                <!-- Pie -->
                <tr>
                    <td style='background:#fef5f5;padding:20px 35px;border-top:1px solid #f0e0e0'>
                        <p style='color:#999;font-size:12px;margin:0;text-align:center'>
                            &iquest;Tiene alguna duda? Contacte con nosotros en
                            <a href='mailto:administracion@nuevavision.es' style='color:#8b5a6b'>administracion@nuevavision.es</a>
                        </p>
                        <p style='color:#ccc;font-size:11px;margin:8px 0 0 0;text-align:center'>
                            Nueva Visi&oacute;n &middot; Distribuci&oacute;n de productos de est&eacute;tica y peluquer&iacute;a profesional
                        </p>
                    </td>
                </tr>
            </table>
        </td></tr>
    </table>
</body>
</html>";

                // Enviar al cliente
                if (!string.IsNullOrWhiteSpace(pagoDenegado.Correo))
                {
                    using (var mail = new MailMessage())
                    {
                        mail.From = new MailAddress(Correos.CORREO_ADMON, "Nueva Visión");
                        mail.To.Add(pagoDenegado.Correo);
                        mail.CC.Add(Correos.CORREO_ADMON);
                        mail.Subject = $"Pago no procesado - {pagoDenegado.Descripcion ?? "Nueva Visión"} - Nuevo enlace disponible";
                        mail.Body = html;
                        mail.IsBodyHtml = true;
                        _servicioCorreo.EnviarCorreoSMTP(mail);
                    }
                }
                else
                {
                    // Sin correo de cliente, avisar solo a administración
                    EnviarCorreoLimiteReintentos(pagoDenegado);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoPagoDenegado] Error enviando correo: {ex.Message}");
            }
        }

        internal void EnviarCorreoLimiteReintentos(PagoTPV pago)
        {
            try
            {
                string html = $@"<!DOCTYPE html>
<html>
<head><meta charset='utf-8'></head>
<body style='margin:0;padding:0;background-color:#f4f4f4;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Arial,sans-serif'>
    <table width='100%' cellpadding='0' cellspacing='0' style='background-color:#f4f4f4;padding:20px 0'>
        <tr><td align='center'>
            <table width='600' cellpadding='0' cellspacing='0' style='background:white;border-radius:8px;overflow:hidden;box-shadow:0 2px 8px rgba(0,0,0,0.06)'>
                <tr>
                    <td style='background:#c0392b;padding:20px 30px;text-align:center'>
                        <img src='{URL_LOGO}' alt='Nueva Visi&oacute;n' style='max-width:120px;height:auto;margin-bottom:8px' />
                        <h1 style='color:white;font-size:18px;margin:0'>L&iacute;mite de reintentos NestoPago</h1>
                    </td>
                </tr>
                <tr>
                    <td style='padding:25px 30px'>
                        <div style='background:#fdecea;border:1px solid #f5c6cb;border-radius:6px;padding:15px;margin:0 0 15px 0'>
                            <strong style='color:#c0392b'>Se ha superado el l&iacute;mite de {LIMITE_REINTENTOS_PAGO} reintentos autom&aacute;ticos</strong>
                            <p style='color:#721c24;margin:8px 0 0 0;font-size:13px'>
                                El cliente ha agotado los intentos autom&aacute;ticos de pago. Es necesario intervenci&oacute;n manual para generar un nuevo enlace.
                            </p>
                        </div>
                        <table style='width:100%;font-size:14px'>
                            <tr><td style='padding:6px 0;color:#888;width:140px'>Cliente</td><td style='padding:6px 0;font-weight:bold'>{pago.Cliente?.Trim()}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Importe</td><td style='padding:6px 0;font-weight:bold;color:#c0392b;font-size:18px'>{pago.Importe:N2} &euro;</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>N&ordm; Orden</td><td style='padding:6px 0'>{pago.NumeroOrden}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>C&oacute;digo respuesta</td><td style='padding:6px 0'>{pago.CodigoRespuesta}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Correo cliente</td><td style='padding:6px 0'>{pago.Correo}</td></tr>
                            <tr><td style='padding:6px 0;color:#888'>Usuario</td><td style='padding:6px 0'>{pago.Usuario}</td></tr>
                        </table>
                    </td>
                </tr>
            </table>
        </td></tr>
    </table>
</body>
</html>";

                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Correos.CORREO_ADMON, "NestoPago");
                    mail.To.Add(Correos.CORREO_ADMON);
                    mail.Subject = $"LIMITE REINTENTOS NestoPago: {pago.Importe:C} - Cliente {pago.Cliente?.Trim()}";
                    mail.Body = html;
                    mail.IsBodyHtml = true;
                    _servicioCorreo.EnviarCorreoSMTP(mail);
                }
            }
            catch (Exception ex)
            {
                _logService.LogError($"[EnviarCorreoLimiteReintentos] Error enviando correo: {ex.Message}");
            }
        }

        private static string ObtenerMensajeCompletoExcepcion(Exception ex)
        {
            var mensajes = new System.Text.StringBuilder();
            var actual = ex;
            while (actual != null)
            {
                if (mensajes.Length > 0) mensajes.Append(" → ");
                mensajes.Append(actual.Message);
                actual = actual.InnerException;
            }
            return mensajes.ToString();
        }
    }
}
