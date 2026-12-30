using Elmah;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosRuta;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.RestoAlContado;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.ServirJunto;
using NestoAPI.Infraestructure.Traspasos;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models.Rectificativas;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.PedidosVenta.ServirJunto;
using NestoAPI.Models.Picking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;
using System.Web.Http;
using System.Web.Http.Cors;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    // Issue #186: [Authorize] de clase. Sin él, un JWT caducado NO daba 401: OWIN lo rechazaba en
    // silencio y el controller se ejecutaba como anónimo (pedidos creados sin usuario en ELMAH;
    // caso Javier 5 días con token caducado). Llamantes auditados 13/07/26: Nesto (JWT vía
    // IClienteApiFactory/ConfigurarAutorizacion desde 1.10.9.0, INCLUIDO CanalesExternos, que crea
    // pedidos por IPedidoVentaService y cuadra por PorCanalExterno con ConfigurarAutorizacion) y
    // NestoApp (interceptor Bearer + refresh transparente desde v2.17.2). TiendasNuevaVision no
    // llama a este controller. Ninguna ruta necesita ser anónima.
    [Authorize]
    // NestoAPI#190 (01/12/26): con un token de cliente de la tienda (TNV), todo 403 salvo lo marcado [AbiertoAClientesTienda]
    // (su pedido por número, su versión y el cálculo de portes que usa la app). A empleados y vendedores no les cambia nada.
    [Infraestructure.Seguridad.CerradoAClientesTienda]
    public class PedidosVentaController : ApiController
    {
        /// <summary>Pedido 929031 (22/10/26): una CCC en blanco no es una cuenta; sin cuenta es NULL (si no, la factura revienta con FK_CabFacturaVta_CCC).</summary>
        internal static string CccOVacia(string ccc) => string.IsNullOrWhiteSpace(ccc) ? null : ccc;

        private const int ESTADO_LINEA_EN_CURSO = Constantes.EstadosLineaVenta.EN_CURSO;
        private const int ESTADO_LINEA_PENDIENTE = Constantes.EstadosLineaVenta.PENDIENTE;

        public const int TIPO_LINEA_TEXTO = 0;
        public const int TIPO_LINEA_PRODUCTO = 1;
        public const int TIPO_LINEA_CUENTA_CONTABLE = 2;
        public const int TIPO_LINEA_INMOVILIZADO = 3;

        public const int NUMERO_PRESUPUESTOS_MOSTRADOS = 50;


        private readonly NVEntities db;
        /// <summary>Medida 1 de los prepagos (01/12/26): el contexto del controlador, para mover prepagos en la misma transacción que la unión.</summary>
        internal NVEntities Contexto => db;
        private readonly ServicioPedidosVenta servicio = new ServicioPedidosVenta(); // inyectar para tests
        private readonly IServicioVendedores servicioVendedores;
        private readonly IServicioValidarServirJunto servicioValidarServirJunto;
        private readonly GestorPedidosVenta gestor;

        /// <summary>Nesto#510: (empresa, pedido) → su picking en curso. Null = PickingEnCursoDelPedido contra la BD. Para tests.</summary>
        internal Func<string, int, Task<int?>> LeerPickingEnCurso { get; set; }

        private Task<int?> LeerPickingEnCursoDeBD(string empresa, int pedido)
        {
            return new Infraestructure.PreparacionAlmacen.RepositorioPreparacionAlmacen(db).PickingEnCursoDelPedido(empresa, pedido);
        }

        // NestoAPI#732: las inscripciones gratuitas por compra que justifica el pedido (aviso al borrar o quitar la línea). Para tests.
        private Infraestructure.Eventos.IInscripcionesPorCompraEventos inscripcionesPorCompra;
        internal Infraestructure.Eventos.IInscripcionesPorCompraEventos InscripcionesPorCompra
        {
            get => inscripcionesPorCompra ?? (inscripcionesPorCompra = new Infraestructure.Eventos.ServicioInscripcionesPorCompraEventos(db));
            set => inscripcionesPorCompra = value;
        }

        /// <summary>
        /// NestoAPI#732: las inscripciones que se quedarían sin justificante. Nunca bloquea el pedido por un fallo al mirarlo: sin
        /// poder leerlo, como antes (lista vacía) y a ELMAH.
        /// </summary>
        private async Task<List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>> InscripcionesAfectadasSinFallar(
            Func<Task<List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>>> mirar, int pedido)
        {
            try
            {
                return await mirar().ConfigureAwait(true) ?? new List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #732] No se ha podido mirar si el pedido {pedido} justifica inscripciones a eventos: {ex.Message}", ex));
                return new List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>();
            }
        }

        /// <summary>NestoAPI#732: anula las inscripciones ya confirmadas. El pedido ya está guardado: si falla, a ELMAH y sigue.</summary>
        private async Task<List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>> AnularInscripcionesSinFallar(
            List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO> afectadas, int pedido, bool borrarPedido, string usuario)
        {
            if (afectadas == null || !afectadas.Any())
            {
                return new List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>();
            }
            try
            {
                return await InscripcionesPorCompra.Anular(afectadas, pedido, borrarPedido, usuario).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #732] El pedido {pedido} está guardado, pero no se han podido anular las inscripciones " +
                    $"{string.Join(", ", afectadas.Select(a => a.Id))}: {ex.Message}", ex));
                return new List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO>();
            }
        }

        /// <summary>
        /// NestoAPI#732: los productos con los que queda el pedido tras el PUT: las líneas que vienen con cantidad positiva (nuevas
        /// o modificadas) y las grabadas que no vienen y se conservan tal cual (albarán o factura, ver EvaluarLineaProtegida).
        /// </summary>
        internal static List<string> ProductosQueQuedanTrasElPut(PedidoVentaDTO pedido, IEnumerable<LinPedidoVta> lineasGrabadas)
        {
            List<LineaPedidoVentaDTO> lineas = pedido?.Lineas?.ToList() ?? new List<LineaPedidoVentaDTO>();
            var idsQueVienen = new HashSet<int>(lineas.Select(l => l.id));
            IEnumerable<string> conservadas = (lineasGrabadas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => !idsQueVienen.Contains(l.Nº_Orden) && l.Estado >= Constantes.EstadosLineaVenta.ALBARAN && l.Cantidad > 0)
                .Select(l => l.Producto);
            return lineas.Where(l => l.Cantidad > 0).Select(l => l.Producto)
                .Concat(conservadas)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Permisos de los pedidos (Carlos 02/12/26): quién puede modificar o borrar un pedido (en sombra hasta el interruptor). Para tests.
        private Infraestructure.PedidosVenta.Permisos.IServicioPermisosPedido permisosPedido;
        internal Infraestructure.PedidosVenta.Permisos.IServicioPermisosPedido PermisosPedido
        {
            get => permisosPedido ?? (permisosPedido = new Infraestructure.PedidosVenta.Permisos.ServicioPermisosPedido(db, servicioVendedores));
            set => permisosPedido = value;
        }

        // Novedades 1283: lo que impide borrar un pedido (picking, albarán, envíos, prepagos…). Sustituible en tests.
        private ILectorBorrarPedidoVenta lectorBorrar;
        internal ILectorBorrarPedidoVenta LectorBorrar
        {
            get => lectorBorrar ?? (lectorBorrar = new LectorBorrarPedidoVentaSql(db));
            set => lectorBorrar = value;
        }

        // NestoAPI#864: el pago a plazos del pedido (para cancelarlo al borrar el pedido). Sustituible en tests.
        private Infraestructure.Pagos.PagoAPlazos.IServicioPagoAPlazos servicioPagoAPlazos;
        internal Infraestructure.Pagos.PagoAPlazos.IServicioPagoAPlazos ServicioPagoAPlazos
        {
            get => servicioPagoAPlazos ?? (servicioPagoAPlazos = Infraestructure.Pagos.PagoAPlazos.ServicioPagoAPlazos.CrearPorDefecto());
            set => servicioPagoAPlazos = value;
        }

        // NestoAPI#593 (c4): el canje del cheque regalo (reglas duras fuera del pipeline de validación). Para tests.
        private Infraestructure.ChequesRegalo.IServicioCanjeChequesRegalo servicioCanje;
        internal Infraestructure.ChequesRegalo.IServicioCanjeChequesRegalo ServicioCanje
        {
            get => servicioCanje ?? (servicioCanje = new Infraestructure.ChequesRegalo.ServicioCanjeChequesRegalo(
                new Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo(db)));
            set => servicioCanje = value;
        }

        // NestoAPI#808: el aviso del cheque regalo sin usar en la respuesta del POST/PUT. Para tests.
        private Infraestructure.ChequesRegalo.IAvisadorChequeRegaloSinUsar avisadorChequeSinUsar;
        internal Infraestructure.ChequesRegalo.IAvisadorChequeRegaloSinUsar AvisadorChequeSinUsar
        {
            get => avisadorChequeSinUsar ?? (avisadorChequeSinUsar = new Infraestructure.ChequesRegalo.AvisadorChequeRegaloSinUsar(
                ServicioCanje, new Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo(db),
                (empresa, numero) => db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Número == numero).ToListAsync()));
            set => avisadorChequeSinUsar = value;
        }

        /// <summary>
        /// NestoAPI#808: el cliente tiene un cheque regalo disponible, el pedido grabado supera el mínimo y no lleva la línea del
        /// cheque. Nunca lanza ni bloquea: si algo falla, sin aviso.
        /// </summary>
        internal async Task<AvisoPedidoDTO> AvisoChequeRegaloSinUsar(PedidoVentaDTO pedido)
        {
            try
            {
                return pedido == null ? null
                    : await AvisadorChequeSinUsar.Aviso(pedido.empresa, pedido.numero, pedido.cliente).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#808: no se ha podido comprobar el cheque regalo sin usar del pedido {pedido?.numero}: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#593 (c4): guarda el pedido y, en la MISMA transacción, reserva el cheque regalo (UPDATE condicionado:
        /// si otro pedido lo ha cogido a la vez, no se guarda nada y sale CHEQUE_REGALO_YA_USADO) y suelta los que ya no le
        /// tocan. Dentro de un TransactionScope (UnirPedidos) se usa ese; si no, se abre una aquí. Sin nada que hacer con
        /// cheques, el SaveChanges de siempre.
        /// </summary>
        /// <param name="trasGuardar">NestoAPI#926: un paso que debe ir tras el SaveChanges y en la MISMA transacción (null = ninguno, como siempre).</param>
        private async Task GuardarConChequeRegalo(Infraestructure.ChequesRegalo.PlanCanjeChequeRegalo plan,
            Infraestructure.Cupones.PlanCanjeCupon planCupon = null, PasoTrasGuardarPedido trasGuardar = null)
        {
            bool hayCheques = plan != null && plan.HayQueTocarCheques;
            bool hayCupones = planCupon != null && planCupon.HayQueTocarCupones;
            if (!hayCheques && !hayCupones)
            {
                await GuardadoPlazosModoFacturacion.Guardar(db, async () => _ = await db.SaveChangesAsync(), trasGuardar).ConfigureAwait(true);
                return;
            }
            DbContextTransaction transaccion = System.Transactions.Transaction.Current == null ? db.Database.BeginTransaction() : null;
            Infraestructure.Cupones.ResultadoEspejo espejo = null;
            try
            {
                if (hayCheques)
                {
                    await ServicioCanje.Reservar(plan).ConfigureAwait(true);
                }
                // NestoAPI#613: el cupón queda Usado en la misma transacción (dos pedidos a la vez: solo entra uno)
                if (hayCupones)
                {
                    await ServicioCupones.Reservar(planCupon).ConfigureAwait(true);
                }
                _ = await db.SaveChangesAsync();
                if (trasGuardar != null)
                {
                    await trasGuardar.Ejecutar().ConfigureAwait(true);
                }
                if (hayCheques)
                {
                    await ServicioCanje.LiberarOtros(plan).ConfigureAwait(true);
                }
                if (hayCupones)
                {
                    await ServicioCupones.LiberarOtros(planCupon).ConfigureAwait(true);
                }
                // NestoAPI#614: el cupón usado aquí se desactiva en PrestaShop ANTES de confirmar el pedido. Nunca para el pedido:
                // si la tienda no contesta, lo hace el job. Dentro de un TransactionScope de fuera (UnirPedidos) no: no sabríamos
                // si se confirma, así que lo deja al job.
                if (hayCupones && planCupon.CuponAReservar != null && transaccion != null)
                {
                    espejo = await EspejoCupones.DesactivarAntesDeConfirmar(planCupon.CuponAReservar.Id).ConfigureAwait(true);
                }
                transaccion?.Commit();
            }
            finally
            {
                transaccion?.Dispose();
                // Fuera de la transacción: si se ha deshecho, el job ve el cupón libre e inactivo en la tienda y lo reactiva
                await EspejoCupones.ApuntarResultado(espejo).ConfigureAwait(true);
            }
        }

        // NestoAPI#614: el espejo de los cupones en PrestaShop. Para tests.
        private Infraestructure.Cupones.IEspejoCupones espejoCupones;
        internal Infraestructure.Cupones.IEspejoCupones EspejoCupones
        {
            get => espejoCupones ?? (espejoCupones = new Infraestructure.Cupones.ServicioEspejoCuponesPrestashop(db,
                Infraestructure.Cupones.ServicioEspejoCuponesPrestashop.TIEMPO_ANTES_DE_CONFIRMAR));
            set => espejoCupones = value;
        }

        // NestoAPI#613: el uso del cupón de evento (reglas duras fuera del pipeline de validación). Para tests.
        private Infraestructure.Cupones.IServicioCanjeCupones servicioCupones;
        internal Infraestructure.Cupones.IServicioCanjeCupones ServicioCupones
        {
            // NestoAPI#696: con los productos de cheque regalo, para rechazar el pedido que lleva cheque y cupón (no son acumulables)
            get => servicioCupones ?? (servicioCupones = new Infraestructure.Cupones.ServicioCanjeCupones(
                new Infraestructure.Cupones.RepositorioCupones(db), productosCheque: () => ServicioCanje.ProductosCheque()));
            set => servicioCupones = value;
        }

        /// <summary>NestoAPI#613: el pedido tenía (o tiene) una línea del producto del cupón, así que al guardarlo puede haber un cupón que soltar.</summary>
        private bool TieneOTeniaLineaCupon(string empresa, int numero) =>
            db.ChangeTracker.Entries<LinPedidoVta>()
                .Any(e => e.Entity.Número == numero && (e.Entity.Empresa ?? string.Empty).Trim() == (empresa ?? string.Empty).Trim()
                    && Infraestructure.Cupones.ReglasCupon.EsProductoCupon(e.Entity.Producto, ServicioCupones.ProductoCupon));
        // Carlos 04/09/15: lo pongo para desactivar el Lazy Loading
        public PedidosVentaController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            servicioVendedores = new ServicioVendedores();
            servicioValidarServirJunto = new ServicioValidarServirJunto();
            gestor = new GestorPedidosVenta(servicio);
        }

        // Carlos 31/05/18: para poder hacer tests sobre el controlador
        public PedidosVentaController(NVEntities db)
        {
            this.db = db;
            db.Configuration.LazyLoadingEnabled = false;
            servicioVendedores = new ServicioVendedores();
            servicioValidarServirJunto = new ServicioValidarServirJunto();
            gestor = new GestorPedidosVenta(servicio);
        }

        // NestoAPI#163: ctor adicional para inyectar IServicioVendedores y testear
        // la expansión de equipos en la pestaña Pedidos de la ficha de cliente.
        public PedidosVentaController(NVEntities db, IServicioVendedores servicioVendedores)
        {
            this.db = db;
            db.Configuration.LazyLoadingEnabled = false;
            this.servicioVendedores = servicioVendedores;
            servicioValidarServirJunto = new ServicioValidarServirJunto();
            gestor = new GestorPedidosVenta(servicio);
        }

        // NestoAPI#176: ctor adicional para inyectar IServicioValidarServirJunto y
        // testear la validación de servirJunto al crear/modificar pedidos.
        public PedidosVentaController(NVEntities db, IServicioValidarServirJunto servicioValidarServirJunto)
        {
            this.db = db;
            db.Configuration.LazyLoadingEnabled = false;
            servicioVendedores = new ServicioVendedores();
            this.servicioValidarServirJunto = servicioValidarServirJunto;
            gestor = new GestorPedidosVenta(servicio);
        }


        // GET: api/PedidosVenta
        public async Task<List<ResumenPedidoVentaDTO>> GetPedidosVenta()
        {
            return await GetPedidosVenta("");
        }

        public async Task<List<ResumenPedidoVentaDTO>> GetPedidosVenta(string vendedor)
        {
            return await GetPedidosVenta(vendedor, soloCartera: false).ConfigureAwait(false);
        }

        /// <summary>
        /// Sugerencia 1606 (Paloma, Carlos 04/12/26): «Solo mi cartera» en la lista de pedidos de Nesto. Con <paramref name="soloCartera"/>
        /// = true, la lista sin los pedidos que solo salen por haberlos CREADO quien pide (los de su equipo, como antes del 02/12/26).
        /// Sin el parámetro (NestoApp, TNV y Nesto con la casilla desmarcada), la de siempre. No cambia permisos ni la búsqueda.
        /// </summary>
        public async Task<List<ResumenPedidoVentaDTO>> GetPedidosVenta(string vendedor, bool soloCartera)
        {
            List<string> vendedoresLista;
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                vendedoresLista = new List<string>();
            }
            else
            {
                string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                List<VendedorDTO> listaVendedores = await servicioVendedores.VendedoresEquipo(empresa, vendedor).ConfigureAwait(false);
                vendedoresLista = listaVendedores.Select(v => v.vendedor).ToList();
            }

            // Permisos de los pedidos (02/12/26): «los suyos» incluyen los que CREÓ quien pide (token), aunque el vendedor sea otro
            // Sugerencia 1606: con «Solo mi cartera», ni se preguntan
            List<int> creados = vendedoresLista.Count == 0 ? null
                : Infraestructure.PedidosVenta.Permisos.FiltroPedidosDelUsuario.CreadosSegunCartera(soloCartera,
                    () => Infraestructure.PedidosVenta.Permisos.PedidosCreadosPorUsuario.Pendientes(db, UsuarioDelTokenSinDominio()));
            return ResumirPedidos(vendedoresLista, cliente: null, soloLineasPendientes: true, maximo: null, numerosCreados: creados);
        }

        /// <summary>Permisos de los pedidos (02/12/26): el usuario del token sin dominio (null sin token). Nunca el del cuerpo.</summary>
        private string UsuarioDelTokenSinDominio()
            => User?.Identity?.IsAuthenticated == true ? Infraestructure.PedidosVenta.Permisos.RegistroCreadorPedido.Normalizar(User.Identity.Name) : null;

        public async Task<List<ResumenPedidoVentaDTO>> GetPedidosVenta(string vendedor, string cliente)
        {
            // NestoAPI#163: expandir vendedor al equipo del superior (si es jefe) para que
            // en la ficha de cliente se vean los pedidos de todo su equipo, igual que hace
            // el overload GetPedidosVenta(vendedor) sin cliente.
            List<string> vendedoresLista;
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                vendedoresLista = new List<string>();
            }
            else
            {
                string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                vendedoresLista = await servicioVendedores
                    .VendedoresEquipoString(empresa, vendedor)
                    .ConfigureAwait(false);
            }

            // Permisos de los pedidos (02/12/26): y los de ese cliente que creó quien pide
            List<int> creados = vendedoresLista.Count == 0 ? null
                : Infraestructure.PedidosVenta.Permisos.PedidosCreadosPorUsuario.DeCliente(db, UsuarioDelTokenSinDominio(), cliente);
            return ResumirPedidos(vendedoresLista, cliente, soloLineasPendientes: false, maximo: NUMERO_PRESUPUESTOS_MOSTRADOS, numerosCreados: creados);
        }

        /// <summary>
        /// NestoAPI#496: el listado de pedidos de la app (y el de la ficha de cliente) en TRES viajes a
        /// SQL en vez de 1 + 2 por pedido. Antes, sin vendedor (administración), el left join de todas
        /// las cabeceras históricas con VendedoresPedidosGruposProductos agotaba el timeout antes de
        /// que el filtro de líneas pendientes dejara los ~290 pedidos que de verdad se devuelven, y
        /// después se lanzaban dos consultas más por cada uno (tieneFechasFuturas y ultimoSeguimiento).
        ///
        /// Ahora: (1) se parte de las LÍNEAS (pendientes, si procede) y el vendedor se filtra con un
        /// EXISTS sobre VendedoresPedidosGruposProductos —el left join de antes DUPLICABA las líneas
        /// (y sus sumas) cuando un pedido tenía varias filas de grupos—; (2) tieneFechasFuturas sale de
        /// la propia agrupación (la última fecha de entrega de las líneas pendientes, comparada en
        /// memoria con la fecha ajustada de su ruta, que son pocas); (3) los seguimientos se traen de
        /// una vez para todos los números.
        /// </summary>
        internal List<ResumenPedidoVentaDTO> ResumirPedidos(List<string> vendedoresLista, string cliente, bool soloLineasPendientes, int? maximo,
            List<int> numerosCreados = null)
        {
            bool filtrarVendedor = vendedoresLista != null && vendedoresLista.Count > 0;

            IQueryable<CabPedidoVta> cabeceras = db.CabPedidoVtas;
            if (!string.IsNullOrWhiteSpace(cliente))
            {
                cabeceras = cabeceras.Where(c => c.Nº_Cliente == cliente);
            }
            if (filtrarVendedor)
            {
                // Permisos de los pedidos (02/12/26): sin pedidos creados, la condición de siempre (mismo SQL); con ellos, «OR Número IN (…)»
                cabeceras = Infraestructure.PedidosVenta.Permisos.FiltroPedidosDelUsuario.Aplicar(cabeceras, db.VendedoresPedidosGruposProductos,
                    vendedoresLista, numerosCreados);
            }
            return ResumirCabeceras(cabeceras, soloLineasPendientes, maximo);
        }

        /// <summary>
        /// El resumen de unas cabeceras ya filtradas (la lista de pedidos, la de la ficha del cliente y la búsqueda), del más nuevo al más
        /// viejo y con <paramref name="maximo"/> como tope.
        /// </summary>
        private List<ResumenPedidoVentaDTO> ResumirCabeceras(IQueryable<CabPedidoVta> cabeceras, bool soloLineasPendientes, int? maximo)
        {
            IQueryable<LinPedidoVta> lineas = db.LinPedidoVtas;
            if (soloLineasPendientes)
            {
                lineas = lineas.Where(l => l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO);
            }

            var grupos = lineas
                .Join(cabeceras, l => new { l.Empresa, Numero = l.Número }, c => new { c.Empresa, Numero = c.Número },
                    (l, c) => new { c.Vendedor, c.Empresa, c.Número, c.Nº_Cliente, c.Contacto, c.Cliente.Nombre, c.Cliente.Dirección, c.Cliente.CodPostal, c.Cliente.Población, c.Cliente.Provincia, l.TipoLinea, l.Estado, l.Picking, l.Fecha_Entrega, l.Base_Imponible, l.Total, c.Ruta, c.NotaEntrega })
                .GroupBy(g => new { g.Empresa, g.Número, g.Nº_Cliente, g.Contacto, g.Nombre, g.Dirección, g.CodPostal, g.Población, g.Provincia, g.Vendedor, g.Ruta, g.NotaEntrega })
                .Select(x => new
                {
                    x.Key.NotaEntrega,
                    x.Key.Empresa,
                    x.Key.Número,
                    x.Key.Nº_Cliente,
                    x.Key.Contacto,
                    x.Key.Nombre,
                    x.Key.Dirección,
                    x.Key.CodPostal,
                    x.Key.Población,
                    x.Key.Provincia,
                    x.Key.Vendedor,
                    x.Key.Ruta,
                    fecha = x.Min(c => c.Fecha_Entrega),
                    tieneProductos = x.Any(c => c.TipoLinea == 1),
                    tienePendientes = x.Any(c => c.Estado < 0),
                    // NestoAPI#11 (2016): una línea servida o facturada conserva su nº de picking; «tiene
                    // picking» es solo de lo que aún no ha salido (pendiente..en curso).
                    tienePicking = x.Any(c => c.Picking != 0 && c.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && c.Estado <= Constantes.EstadosLineaVenta.EN_CURSO),
                    baseImponible = x.Sum(c => c.Base_Imponible),
                    total = x.Sum(c => c.Total),
                    // Solo las líneas pendientes/en curso cuentan para "tiene fechas futuras".
                    ultimaEntregaPendiente = x.Where(c => c.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && c.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                        .Max(c => (DateTime?)c.Fecha_Entrega),
                    // Sugerencia 1551: líneas por estado (sin las de texto), en la misma agrupación por pedido
                    lineasPresupuesto = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.PRESUPUESTO && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO),
                    lineasNotaEntrega = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO),
                    lineasPendientes = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.PENDIENTE && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO),
                    lineasEnCurso = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.EN_CURSO && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO),
                    lineasAlbaran = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.ALBARAN && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO),
                    lineasFactura = x.Count(c => c.Estado == Constantes.EstadosLineaVenta.FACTURA && c.TipoLinea != Constantes.TiposLineaVenta.TEXTO)
                })
                .OrderByDescending(g => g.Número);

            var lista = (maximo.HasValue ? grupos.Take(maximo.Value) : grupos).ToList();

            // Un viaje para los seguimientos de todos los pedidos de la lista.
            List<int> numeros = lista.Select(g => g.Número).ToList();
            Dictionary<int, string> seguimientos = numeros.Count == 0
                ? new Dictionary<int, string>()
                : db.EnviosAgencias
                    .Where(e => e.Pedido.HasValue && numeros.Contains(e.Pedido.Value))
                    .Select(e => new { e.Pedido, e.Numero, e.CodigoBarras })
                    .ToList()
                    .GroupBy(e => e.Pedido.Value)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Numero).First().CodigoBarras);

            // Sugerencia 1551: los días de albarán de lo servido, un viaje para todos los pedidos de la lista (agrupado en SQL por
            // pedido y día). En la lista de pendientes no hay nada servido: ni se pregunta.
            Dictionary<(string Empresa, int Numero), List<DiaSalidaPedidoDTO>> diasSalida = soloLineasPendientes || numeros.Count == 0
                ? new Dictionary<(string Empresa, int Numero), List<DiaSalidaPedidoDTO>>()
                : LeerDiasSalida(numeros);

            // La fecha ajustada depende de la ruta (y de la hora): una por ruta distinta. NestoAPI#764: y, en las rutas
            // internas, del código postal de entrega (su día de reparto). Nesto#588: la regla, la de FechasFuturasPedido.
            Dictionary<string, DateTime> fechaAjustadaPorRuta = new Dictionary<string, DateTime>();

            List<ResumenPedidoVentaDTO> resumenes = lista.Select(g =>
            {
                string ruta = g.Ruta?.Trim() ?? string.Empty;
                string claveFecha = FechasFuturasPedido.Clave(ruta, g.CodPostal, g.Empresa, g.Nº_Cliente, g.Contacto); // NestoAPI#799
                if (!fechaAjustadaPorRuta.TryGetValue(claveFecha, out DateTime fechaEntregaFutura))
                {
                    fechaEntregaFutura = FechasFuturasPedido.FechaEntregaFutura(ruta, g.CodPostal, g.Empresa, g.Nº_Cliente, g.Contacto);
                    fechaAjustadaPorRuta[claveFecha] = fechaEntregaFutura;
                }
                var resumen = new ResumenPedidoVentaDTO
                {
                    empresa = g.Empresa?.Trim(),
                    numero = g.Número,
                    cliente = g.Nº_Cliente?.Trim(),
                    contacto = g.Contacto?.Trim(),
                    nombre = g.Nombre?.Trim(),
                    direccion = g.Dirección?.Trim(),
                    codPostal = g.CodPostal?.Trim(),
                    poblacion = g.Población?.Trim(),
                    provincia = g.Provincia?.Trim(),
                    fecha = g.fecha,
                    tieneProductos = g.tieneProductos,
                    tienePendientes = g.tienePendientes,
                    tienePicking = g.tienePicking,
                    baseImponible = g.baseImponible,
                    total = g.total,
                    vendedor = g.Vendedor?.Trim(),
                    ruta = ruta,
                    tieneFechasFuturas = FechasFuturasPedido.TieneFechasFuturas(g.ultimaEntregaPendiente, fechaEntregaFutura),
                    ultimoSeguimiento = seguimientos.TryGetValue(g.Número, out string codigoBarras) ? codigoBarras : null,
                    notaEntrega = g.NotaEntrega // NestoAPI#925
                };
                // Sugerencia 1551: «Estado» y «Salió» (la ficha del cliente), con la regla pura
                _ = diasSalida.TryGetValue((resumen.empresa, resumen.numero), out List<DiaSalidaPedidoDTO> dias);
                EstadoLineasListaPedidos.Rellenar(resumen, new RecuentoEstadosLineasDTO
                {
                    presupuesto = g.lineasPresupuesto,
                    notaEntrega = g.lineasNotaEntrega,
                    pendiente = g.lineasPendientes,
                    enCurso = g.lineasEnCurso,
                    albaran = g.lineasAlbaran,
                    factura = g.lineasFactura
                }, dias);
                return resumen;
            }).ToList();

            // Sugerencia 1184: «Retenido» (etiqueta y casilla de la lista de Nesto), con una consulta de las retenciones vivas.
            Infraestructure.PedidosVenta.Retencion.RetenidosListaPedidos.Marcar(resumenes, GestorPedidosVenta.RepositorioRetenciones);
            // NestoAPI#874: la dirección completa (con la Dirección 2) de los clientes de la lista, UNA consulta por empresa
            Infraestructure.Clientes.DireccionCompletaCliente.RellenarPorEmpresa(db, resumenes, r => r.empresa, r => r.cliente, r => r.contacto,
                r => r.direccion, (r, d) => r.direccionCompleta = d);
            // NestoAPI#925: el tipo de las notas de la lista, una lectura de NotasEntregaCabecera (los que no son nota ni se preguntan)
            Infraestructure.NotasEntrega.TipoNotaEntregaListas.Rellenar(db, resumenes, r => r.empresa, r => r.numero, r => r.notaEntrega,
                (r, t) => r.tipoNotaEntrega = t);
            return resumenes;
        }

        /// <summary>
        /// Sugerencia 1551: por pedido y día de albarán, cuántas líneas (sin las de texto) han salido (estado 2 o 4). Una sola
        /// consulta agrupada en SQL para todos los números de la lista (como los seguimientos); otra empresa con el mismo número
        /// se queda fuera al buscar por (empresa, número).
        /// Sugerencia 1665: en la MISMA consulta, las líneas de nota de entrega ya procesadas (−2) con la fecha de su fila en
        /// NotasEntrega (subconsulta correlacionada por Nº_Orden, como en ParadasReparto; solo para las −2). El día de cada línea lo
        /// decide la regla pura <see cref="EstadoLineasListaPedidos.FechaSalida"/>.
        /// </summary>
        private Dictionary<(string Empresa, int Numero), List<DiaSalidaPedidoDTO>> LeerDiasSalida(List<int> numeros)
        {
            try
            {
                var filas = db.LinPedidoVtas
                    .Where(l => numeros.Contains(l.Número)
                        && l.TipoLinea != Constantes.TiposLineaVenta.TEXTO
                        && (((l.Estado == Constantes.EstadosLineaVenta.ALBARAN || l.Estado == Constantes.EstadosLineaVenta.FACTURA) && l.Fecha_Albarán != null)
                            || l.Estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA))
                    .Select(l => new
                    {
                        l.Empresa,
                        l.Número,
                        l.Estado,
                        l.Fecha_Albarán,
                        FechaNota = l.Estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA
                            ? db.NotasEntregas.Where(n => n.NºOrden == l.Nº_Orden).Max(n => (DateTime?)n.Fecha)
                            : (DateTime?)null
                    })
                    .GroupBy(l => new { l.Empresa, l.Número, l.Estado, l.Fecha_Albarán, l.FechaNota })
                    .Select(g => new { g.Key.Empresa, g.Key.Número, g.Key.Estado, g.Key.Fecha_Albarán, g.Key.FechaNota, Lineas = g.Count() })
                    .ToList();
                return filas
                    .Select(f => new
                    {
                        Clave = (Empresa: f.Empresa?.Trim(), Numero: f.Número),
                        Fecha = EstadoLineasListaPedidos.FechaSalida(f.Estado, f.Fecha_Albarán, f.FechaNota),
                        f.Lineas
                    })
                    .Where(f => f.Fecha.HasValue)
                    .GroupBy(f => f.Clave)
                    .ToDictionary(g => g.Key, g => g.Select(f => new DiaSalidaPedidoDTO { fecha = f.Fecha.Value, lineas = f.Lineas }).ToList());
            }
            catch (Exception ex)
            {
                // Es información de ayuda: sin ella la lista sale igual, con «Salió» vacío
                ElmahHelper.Log(new Exception($"[Sugerencia 1551] No se han podido leer los días de salida de la lista de pedidos: {ex.Message}", ex));
                return new Dictionary<(string Empresa, int Numero), List<DiaSalidaPedidoDTO>>();
            }
        }

        public IQueryable<ResumenPedidoVentaDTO> GetPedidosVenta(string vendedor, int estado)
        {
            return GetPedidosVenta(vendedor, estado, soloCartera: false);
        }

        /// <summary>Sugerencia 1606: la lista de un estado (presupuestos) con «Solo mi cartera» (ver <see cref="GetPedidosVenta(string, bool)"/>).</summary>
        public IQueryable<ResumenPedidoVentaDTO> GetPedidosVenta(string vendedor, int estado, bool soloCartera)
        {
            IServicioVendedores servicioVendedores = new ServicioVendedores();
            var vendedoresEquipo = servicioVendedores.VendedoresEquipoString(Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor).ConfigureAwait(false).GetAwaiter().GetResult();
            // Permisos de los pedidos (02/12/26): con vendedor, también los de ese estado que CREÓ quien pide. Sin ninguno, la consulta de siempre.
            // Sugerencia 1606: con «Solo mi cartera», ninguno.
            List<int> creados = string.IsNullOrEmpty(vendedor) ? new List<int>()
                : Infraestructure.PedidosVenta.Permisos.FiltroPedidosDelUsuario.CreadosSegunCartera(soloCartera,
                    () => Infraestructure.PedidosVenta.Permisos.PedidosCreadosPorUsuario.EnEstado(db, UsuarioDelTokenSinDominio(), estado)) ?? new List<int>();

            IQueryable<CabPedidoVta> pedidosVendedor = from c in db.CabPedidoVtas
                                                       join v in db.VendedoresPedidosGruposProductos

                                                       //This is how you join by multiple values
                                                       on new { empresa = c.Empresa, pedido = c.Número } equals new { empresa = v.Empresa, pedido = v.Pedido }
                                                       into jointData

                                                       //This is how you actually turn the join into a left-join
                                                       from jointRecord in jointData.DefaultIfEmpty()

                                                       where vendedor == "" || vendedor == null || vendedoresEquipo.Contains(c.Vendedor) || vendedoresEquipo.Contains(jointRecord.Vendedor)
                                                       select c;
            if (creados.Count > 0)
            {
                // La misma consulta con «OR Número IN (…)» (no un UNION: duplicaría las líneas y sus importes)
                pedidosVendedor = from c in db.CabPedidoVtas
                                  join v in db.VendedoresPedidosGruposProductos
                                  on new { empresa = c.Empresa, pedido = c.Número } equals new { empresa = v.Empresa, pedido = v.Pedido }
                                  into jointData
                                  from jointRecord in jointData.DefaultIfEmpty()
                                  where vendedoresEquipo.Contains(c.Vendedor) || vendedoresEquipo.Contains(jointRecord.Vendedor) || creados.Contains(c.Número)
                                  select c;
            }

            IQueryable<ResumenPedidoVentaDTO> cabeceraPedidos = pedidosVendedor
                .Join(db.LinPedidoVtas, c => new { empresa = c.Empresa, numero = c.Número }, l => new { empresa = l.Empresa, numero = l.Número }, (c, l) => new { c.Vendedor, c.Empresa, c.Número, c.Nº_Cliente, c.Cliente.Nombre, c.Cliente.Dirección, c.Cliente.CodPostal, c.Cliente.Población, c.Cliente.Provincia, c.Fecha, l.TipoLinea, l.Estado, l.Picking, l.Fecha_Entrega, l.Base_Imponible, l.Total, c.Ruta, c.NotaEntrega })
                .Where(c => c.Estado == estado)
                .GroupBy(g => new { g.Empresa, g.Número, g.Nº_Cliente, g.Nombre, g.Dirección, g.CodPostal, g.Población, g.Provincia, g.Vendedor, g.Ruta, g.NotaEntrega })
                .Select(x => new ResumenPedidoVentaDTO
                {
                    empresa = x.Key.Empresa.Trim(),
                    numero = x.Key.Número,
                    cliente = x.Key.Nº_Cliente.Trim(),
                    nombre = x.Key.Nombre.Trim(),
                    direccion = x.Key.Dirección.Trim(),
                    codPostal = x.Key.CodPostal.Trim(),
                    poblacion = x.Key.Población.Trim(),
                    provincia = x.Key.Provincia.Trim(),
                    fecha = x.Min(c => c.Fecha_Entrega),
                    tieneProductos = x.FirstOrDefault(c => c.TipoLinea == 1) != null,
                    //tienePendientes = x.FirstOrDefault(c => c.Estado == Constantes.EstadosLineaVenta.PENDIENTE) != null,
                    tienePresupuesto = x.FirstOrDefault(c => c.Estado == Constantes.EstadosLineaVenta.PRESUPUESTO) != null,
                    // NestoAPI#11: solo las líneas que aún no han salido (una facturada conserva su nº de picking).
                    tienePicking = x.FirstOrDefault(c => c.Picking != 0 && c.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && c.Estado <= Constantes.EstadosLineaVenta.EN_CURSO) != null,
                    baseImponible = x.Sum(c => c.Base_Imponible),
                    total = x.Sum(c => c.Total),
                    vendedor = x.Key.Vendedor.Trim(),
                    ruta = x.Key.Ruta.Trim(),
                    // NestoAPI#925: solo si es nota (esta lista es un IQueryable que se vuelve a leer al serializar: el tipo no sobreviviría)
                    notaEntrega = x.Key.NotaEntrega
                })
                .OrderByDescending(c => c.numero).Take(NUMERO_PRESUPUESTOS_MOSTRADOS);

            foreach (ResumenPedidoVentaDTO cab in cabeceraPedidos)
            {
                DateTime fechaEntregaFutura = FechasFuturasPedido.FechaEntregaFutura(cab.ruta, cab.codPostal); // NestoAPI#764 / Nesto#588
                cab.tieneFechasFuturas = db.LinPedidoVtas.FirstOrDefault(c => c.Empresa == cab.empresa && c.Número == cab.numero && c.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && c.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && c.Fecha_Entrega > fechaEntregaFutura) != null;
            }

            return cabeceraPedidos;
        }

        // GET: api/PedidosVenta/5
        [ResponseType(typeof(PedidoVentaDTO))]
        [Infraestructure.Seguridad.AbiertoAClientesTienda] // NestoAPI#190: solo SUS pedidos (404 a los ajenos, abajo)
        public async Task<IHttpActionResult> GetPedidoVenta(string empresa, int numero)
        {
            // NestoAPI#873: la versión se lee ANTES que el pedido: si alguien guarda entre medias, la versión es la de antes y el
            // siguiente PUT da 409 (de más, nunca de menos: con la versión de después, un PUT con los datos de antes pasaría).
            DatosVersionPedido datosVersion = LeerDatosVersionSinFallar(empresa, numero);
            string version = VersionPedidoVenta.Calcular(datosVersion);
            PedidoVentaDTO pedido = await GestorPedidosVenta.LeerPedido(empresa, numero).ConfigureAwait(false);
            if (pedido == null)
            {
                return NotFound();
            }
            // Carlos 04/12/26: el último cambio con nombre que ya incluye esta versión (para no atribuir luego lo que no tiene autor)
            pedido.UltimaModificacion = VersionPedidoVenta.UltimaModificacion(datosVersion)?.Fecha;
            // NestoAPI#190 (01/12/26): un cliente de la tienda solo ve SUS pedidos. 404 y no 403: no se le dice ni que existe.
            if (!Infraestructure.Seguridad.ValidadorAccesoCliente.PuedeVerPedidoDe(User, pedido.cliente))
            {
                return NotFound();
            }
            pedido.Version = version;
            // Permisos de los pedidos (02/12/26): aditivo, también en sombra. Nunca rompe el GET (null si no se puede calcular).
            Infraestructure.PedidosVenta.Permisos.DecisionAccesoPedido permiso = await PermisosPedido
                .Calcular(User, empresa, numero, pedido.vendedor ?? string.Empty).ConfigureAwait(true);
            pedido.PuedeModificar = permiso?.Puede;
            pedido.MotivoNoPuedeModificar = permiso?.Motivo;
            // Carlos 21/12/26: el botón «Pasar al extracto» de cada prepago, sin consultas (lo que ya trae el pedido y el token)
            Infraestructure.Pagos.ReglaPrepagoAlExtracto.MarcarPuedePasar(pedido.Prepagos, PrepagosController.PuedeVer(User));
            return Ok(pedido);
        }

        /// <summary>
        /// NestoAPI#873: la versión del pedido ahora y quién lo tocó el último ({ Version, Usuario, Fecha }), sin leer el pedido. Nesto
        /// la pide al volver a enseñar el detalle o al recuperar la conexión de SignalR (pudo perderse un «pedidoCambiado»).
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/Version")]
        [Infraestructure.Seguridad.AbiertoAClientesTienda] // NestoAPI#190: solo SUS pedidos (404 a los ajenos, abajo)
        public IHttpActionResult GetVersionPedido(string empresa, int numero)
        {
            // NestoAPI#190 (01/12/26): igual que el pedido, la versión de un pedido ajeno no se le da a un cliente de la tienda
            if (Infraestructure.Seguridad.ValidadorAccesoCliente.EsClienteTienda(User))
            {
                string clienteDelPedido = db.CabPedidoVtas.Where(c => c.Empresa == empresa && c.Número == numero)
                    .Select(c => c.Nº_Cliente).FirstOrDefault();
                if (!Infraestructure.Seguridad.ValidadorAccesoCliente.PuedeVerPedidoDe(User, clienteDelPedido))
                {
                    return NotFound();
                }
            }
            DatosVersionPedido datos = LeerDatosVersionSinFallar(empresa, numero);
            if (datos == null)
            {
                return NotFound();
            }
            UltimaModificacionPedido ultima = VersionPedidoVenta.UltimaModificacion(datos);
            // Carlos 26/11/26 (aditivo): Pickings y HuellaContenido, para saber si lo que ha cambiado es solo el picking
            return Ok(new
            {
                Version = VersionPedidoVenta.Calcular(datos), ultima?.Usuario, ultima?.Fecha,
                Pickings = VersionPedidoVenta.Pickings(datos), HuellaContenido = VersionPedidoVenta.HuellaContenido(datos)
            });
        }

        /// <summary>
        /// Nesto#340 (slice A3): el pedido que necesita el módulo de Agencias, para que deje de
        /// leerlo con EF. Una sola ruta con tres modos, uno por cada método que sustituye:
        ///
        /// - <c>?empresa=1&amp;numero=924645</c> → CargarPedido (por clave)
        /// - <c>?numero=924645</c> → CargarPedidoPorNumero, excluyendo la empresa espejo
        /// - <c>?numero=924645&amp;incluirEspejo=true</c> → la sobrecarga que sí la incluye
        /// - <c>?factura=NV2612345</c> → CargarPedidoPorFactura
        ///
        /// Devuelve 404 cuando no hay pedido: el cliente lo traduce a Nothing, que es lo que
        /// devolvía EF, y sus caminos de "no encontrado" siguen igual.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/ParaAgencia")]
        [ResponseType(typeof(PedidoParaAgenciaDTO))]
        public async Task<IHttpActionResult> GetPedidoParaAgencia(string empresa = null, int? numero = null,
            string factura = null, bool incluirEspejo = false, string textoCliente = null)
        {
            var gestor = new Infraestructure.PedidosVenta.GestorPedidoParaAgencia(db);
            PedidoParaAgenciaDTO pedido;

            if (!string.IsNullOrWhiteSpace(factura))
            {
                pedido = await gestor.LeerPorFactura(factura).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(textoCliente))
            {
                if (string.IsNullOrWhiteSpace(empresa))
                {
                    return BadRequest("Con 'textoCliente' hay que indicar tambien 'empresa'.");
                }
                pedido = await gestor.LeerPorTextoDeCliente(empresa, textoCliente).ConfigureAwait(false);
            }
            else if (numero == null)
            {
                return BadRequest("Hay que indicar 'numero', 'factura' o 'textoCliente'.");
            }
            else if (!string.IsNullOrWhiteSpace(empresa))
            {
                pedido = await gestor.LeerPorEmpresaYNumero(empresa, numero.Value).ConfigureAwait(false);
            }
            else
            {
                pedido = await gestor.LeerPorNumero(numero.Value, incluirEspejo).ConfigureAwait(false);
            }

            return pedido == null ? NotFound() : (IHttpActionResult)Ok(pedido);
        }

        /// <summary>
        /// Nesto#340 (slice A3): las dos preguntas sobre las lineas de un pedido que el modulo de
        /// Agencias resolvia abriendo su propio DbContext. Devuelve solo dos booleanos.
        ///
        /// A diferencia de ParaAgencia, este NO devuelve 404 cuando el pedido no existe: un pedido
        /// sin lineas tiene respuesta valida (ver SituacionLineasPedidoDTO) y los dos llamantes de
        /// Nesto esperan un booleano, no un "no encontrado".
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/ParaAgencia/SituacionLineas")]
        [ResponseType(typeof(SituacionLineasPedidoDTO))]
        public async Task<IHttpActionResult> GetSituacionLineasParaAgencia(string empresa, int numero)
        {
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("Hay que indicar 'empresa'.");
            }

            var gestor = new Infraestructure.PedidosVenta.GestorPedidoParaAgencia(db);
            return Ok(await gestor.LeerSituacionLineas(empresa, numero).ConfigureAwait(false));
        }

        // Nesto#397: el pedido YA en forma de plantilla (ofertas colapsadas, Ganavisiones como
        // regalos). La inversión vive en el backend para que Nesto y NestoApp no la dupliquen.
        [HttpGet]
        [Route("api/PedidosVenta/ParaPlantilla")]
        [ResponseType(typeof(PedidoParaPlantillaDTO))]
        public async Task<IHttpActionResult> GetPedidoParaPlantilla(string empresa, int numero)
        {
            PedidoVentaDTO pedido = await GestorPedidosVenta.LeerPedido(empresa, numero).ConfigureAwait(false);
            return pedido == null
                ? NotFound()
                : (IHttpActionResult)Ok(ConvertidorPedidoAPlantilla.Convertir(pedido));
        }

        // Nesto#397 (Parte 1, portapapeles): convierte un PedidoVentaDTO SUELTO (p. ej. el dump
        // JSON de un pedido que NO llegó a crearse, sacado de ELMAH) a la forma de plantilla,
        // con la MISMA inversión que el GET. Sin este POST, un pedido no creado no se puede
        // recuperar por el GET (no existe en BD). Los regalos Ganavisiones del dump llegan sin
        // confirmar contra la tabla (línea a 0 € sin flag) y se cargan como líneas normales.
        // NestoAPI#457 (corte 1): qué ofertas N+M se podrían aplicar al pedido que se está montando y
        // no se están aplicando. Mismo DTO que se manda a guardar; la respuesta es accionable (producto
        // y cantidades) para que Nesto, NestoApp y, más adelante, la tienda puedan pintarla y aplicarla.
        /// <summary>
        /// NestoAPI#506: el modo de servicio que el servidor pondría al pedido que se está montando, según
        /// el stock real de sus líneas (o el que fuerce el parámetro del usuario). Las plantillas de Nesto y
        /// NestoApp lo llaman al llegar al resumen para preseleccionarlo; el usuario puede cambiarlo.
        /// Misma regla que aplica PostPedidoVenta cuando el pedido llega sin modo.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/PedidosVenta/ModoServicioSugerido")]
        [ResponseType(typeof(SugeridorModoServicio.Sugerencia))]
        public IHttpActionResult PostModoServicioSugerido([FromBody] PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return BadRequest("Falta el pedido.");
            }
            // NestoAPI#691: los cursos van en un pedido aparte y no cuentan para el de productos
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);
            // Sugerencia 1340: el modo 6 solo se ofrece si el contacto tiene algo pendiente con lo que juntarse (o el pedido ya está en él).
            bool yaEnModo6 = Constantes.Pedidos.ModosServicio.EsJuntoConLoPendiente(pedido.modoServicio) || (pedido.numero != 0
                && JuntoConPendiente.ModoAdmitido()
                && db.CabPedidoVtas.Where(c => c.Empresa == pedido.empresa && c.Número == pedido.numero)
                    .Select(c => new { c.ModoServicio, c.ServirJunto }).ToList()
                    .Any(c => Constantes.Pedidos.ModosServicio.Efectivo(c.ModoServicio, c.ServirJunto) == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE));
            return Ok(JuntoConPendiente.Ofrecer(SugerenciaModoServicio(pedido), pedido, yaEnModo6));
        }

        /// <summary>Sugerencia 1340: el modo 6 (con qué se junta el pedido). Sustituible en los tests.</summary>
        internal ServicioJuntoConPendiente JuntoConPendiente
        {
            get => juntoConPendiente ?? (juntoConPendiente = new ServicioJuntoConPendiente());
            set => juntoConPendiente = value;
        }
        private ServicioJuntoConPendiente juntoConPendiente;

        /// <summary>NestoAPI#688: la sugerencia de ModoServicioSugerido, para reutilizarla en OpcionesModos.</summary>
        private SugeridorModoServicio.Sugerencia SugerenciaModoServicio(PedidoVentaDTO pedido)
        {
            // NestoAPI#517: va en la misma petición de la plantilla que las ofertas; mismo trato: caché por
            // huella del pedido (que incluye el almacén de cada línea) y el stock de todos sus productos leído
            // de golpe (antes 2-5 consultas por producto).
            SugeridorModoServicio.Sugerencia sugerencia = CachePorHuellaPedido.ObtenerOCalcular(CachePorHuellaPedido.ESPACIO_MODO_SERVICIO, pedido,
                () =>
                {
                    SugeridorModoServicio.Sugerencia calculada = SugeridorModoServicio.Sugerir(pedido, StocksPrecargados(pedido), KitsParaSugerir());
                    // NestoAPI#563: sombra del sugeridor por causas (en segundo plano; apagada salvo parámetro, no toca la respuesta).
                    SombraModoServicio.Registrar(SombraModoServicio.ORIGEN_PLANTILLA, pedido, calculada.Modo);
                    return calculada;
                });
            // NestoAPI#518: el parámetro del usuario manda solo si su modo tiene sentido para el pedido (se
            // aplica fuera de la caché: la sugerencia es del pedido y el parámetro, de cada usuario).
            byte? forzado = ModoServicioForzadoPorParametro();
            return forzado.HasValue ? SugeridorModoServicio.AplicarForzado(sugerencia, forzado.Value) : sugerencia;
        }

        /// <summary>
        /// NestoAPI#542: qué modos de facturación se pueden elegir para el pedido y cuál se propone. La regla
        /// es la de los plazos (<see cref="ModosFacturacionPermitidos"/>); Nesto y NestoApp la usan para
        /// habilitar el selector. Misma regla que aplica el POST/PUT al guardar un modo informado.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/PedidosVenta/ModoFacturacionSugerido")]
        [ResponseType(typeof(ModosFacturacionPermitidos.Sugerencia))]
        public IHttpActionResult PostModoFacturacionSugerido([FromBody] PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return BadRequest("Falta el pedido.");
            }
            // NestoAPI#691: los cursos van en un pedido aparte y no cuentan para el de productos
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);
            byte? modoAlmacenado = pedido.numero != 0
                ? db.CabPedidoVtas.Where(c => c.Empresa == pedido.empresa && c.Número == pedido.numero).Select(c => c.ModoFacturacion).FirstOrDefault()
                : null;
            return Ok(ModosFacturacionPermitidos.Sugerir(pedido, modoAlmacenado, PlazosSonDeLaFicha(pedido)));
        }

        /// <summary>
        /// NestoAPI#688: LA regla de qué enseñar de los modos del pedido (servicio × facturación × casilla «¿Servir lo
        /// pendiente en cuanto haya stock?»), ver <see cref="OpcionesModosPedido"/>. Mismo DTO que se manda a guardar.
        /// Servicio y Facturacion son las MISMAS sugerencias que ModoServicioSugerido y ModoFacturacionSugerido (que
        /// siguen igual); esta respuesta añade si se enseña cada cosa.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/PedidosVenta/OpcionesModos")]
        [ResponseType(typeof(OpcionesModosPedidoDTO))]
        public IHttpActionResult PostOpcionesModos([FromBody] PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return BadRequest("Falta el pedido.");
            }
            // NestoAPI#691: los cursos van en un pedido aparte y no cuentan para el de productos
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);
            var guardado = pedido.numero != 0
                ? db.CabPedidoVtas.Where(c => c.Empresa == pedido.empresa && c.Número == pedido.numero)
                    .Select(c => new { c.ModoServicio, c.ServirJunto, c.ModoFacturacion, c.MantenerJunto, c.NotaEntrega })
                    .FirstOrDefault()
                : null;
            bool esNota = pedido.notaEntrega || guardado?.NotaEntrega == true;

            SugeridorModoServicio.Sugerencia servicio = SugerenciaModoServicio(pedido);
            ModosFacturacionPermitidos.Sugerencia facturacion = ModosFacturacionPermitidos.Sugerir(pedido, guardado?.ModoFacturacion, PlazosSonDeLaFicha(pedido));

            // El modo de servicio: el que manda el cliente; si no, el del pedido guardado; en la plantilla, el sugerido.
            byte modoServicio = pedido.modoServicio
                ?? (guardado != null ? Constantes.Pedidos.ModosServicio.Efectivo(guardado.ModoServicio, guardado.ServirJunto) : servicio.Modo);
            // Sugerencia 1340: el modo 6, solo si hay algo pendiente con lo que juntarse (o el pedido ya está en él).
            bool yaEnModo6 = modoServicio == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE || (guardado != null
                && Constantes.Pedidos.ModosServicio.Efectivo(guardado.ModoServicio, guardado.ServirJunto) == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE);
            servicio = JuntoConPendiente.Ofrecer(servicio, pedido, yaEnModo6);
            // El de facturación: el informado tal cual (como Normalizar); si no, el efectivo del guardado con el bit del DTO.
            byte modoFacturacion = pedido.modoFacturacion
                ?? Constantes.Pedidos.ModosFacturacion.Efectivo(guardado?.ModoFacturacion, pedido.mantenerJunto);
            byte? anterior = guardado != null ? Constantes.Pedidos.ModosFacturacion.Efectivo(guardado.ModoFacturacion, guardado.MantenerJunto) : (byte?)null;
            bool? almacenado = null;
            if (guardado != null && (esNota || Constantes.Pedidos.ModosFacturacion.EsTodoAhora(anterior.Value)))
            {
                almacenado = OpcionesModosPedido.Efectivo(LeerServirPendienteGuardado(pedido.empresa, pedido.numero),
                    anterior.Value, esNota);
            }

            OpcionesModosPedidoDTO opciones = OpcionesModosPedido.Calcular(servicio, facturacion, modoServicio, modoFacturacion,
                pedido.servirPendienteAlHaberStock, almacenado, esNota);
            // Carlos 01/12/26: «Todo ahora» en un pedido que ya tiene albarán y pendientes sin picking (solo entonces se leen sus líneas).
            if (guardado != null && !esNota && Constantes.Pedidos.ModosFacturacion.EsTodoAhora(modoFacturacion))
            {
                try
                {
                    opciones.Facturacion.AvisoTodoAhora = OpcionesModosPedido.AvisoTodoAhora(modoFacturacion, esNota, LineasParaAvisoTodoAhora(pedido.empresa, pedido.numero));
                }
                catch (Exception ex)
                {
                    // Un aviso nunca rompe las opciones de los modos.
                    ElmahHelper.Log(new Exception($"[Todo ahora] No se han podido leer las líneas del pedido {pedido.numero} para el aviso: {ex.Message}", ex));
                }
            }
            return Ok(opciones);
        }

        /// <summary>Carlos 01/12/26: el estado y el picking de las líneas guardadas (para el aviso de «Todo ahora»). Sustituible en los tests.</summary>
        internal Func<string, int, List<LineaAvisoTodoAhora>> LineasParaAvisoTodoAhora
        {
            get => lineasParaAvisoTodoAhora ?? ((empresa, numero) => db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && l.Número == numero)
                .Select(l => new LineaAvisoTodoAhora { Estado = l.Estado, Picking = l.Picking })
                .ToList());
            set => lineasParaAvisoTodoAhora = value;
        }
        private Func<string, int, List<LineaAvisoTodoAhora>> lineasParaAvisoTodoAhora;

        /// <summary>NestoAPI#688: la casilla guardada en el pedido (null si no tiene o la columna aún no existe).</summary>
        private bool? LeerServirPendienteGuardado(string empresa, int numero) => RepositorioServirPendiente.Leer(empresa, numero);

        /// <summary>NestoAPI#688: las columnas de la casilla y del aviso (fuera del EDMX). Sustituible en tests.</summary>
        internal IRepositorioServirPendienteAlHaberStock RepositorioServirPendiente
        {
            get => repositorioServirPendiente ?? (repositorioServirPendiente = new RepositorioServirPendienteAlHaberStock());
            set => repositorioServirPendiente = value;
        }
        private IRepositorioServirPendienteAlHaberStock repositorioServirPendiente;

        // NestoAPI#860: la columna Prepagos.FechaCobro (fuera del EDMX). Para tests.
        private IRepositorioFechaCobroPrepagos repositorioFechaCobroPrepagos;
        internal IRepositorioFechaCobroPrepagos RepositorioFechaCobroPrepagos
        {
            get => repositorioFechaCobroPrepagos ?? (repositorioFechaCobroPrepagos = new RepositorioFechaCobroPrepagos(db));
            set => repositorioFechaCobroPrepagos = value;
        }

        // Medida 3 de los prepagos (01/12/26): la columna Prepagos.Origen (fuera del EDMX). Para tests.
        private IRepositorioOrigenPrepagos repositorioOrigenPrepagos;
        internal IRepositorioOrigenPrepagos RepositorioOrigenPrepagos
        {
            get => repositorioOrigenPrepagos ?? (repositorioOrigenPrepagos = new RepositorioOrigenPrepagos(db));
            set => repositorioOrigenPrepagos = value;
        }

        /// <summary>Medida 3 de los prepagos (01/12/26): tras guardar, el origen de los prepagos NUEVOS que lo traían. Nunca lanza.</summary>
        internal void GuardarOrigenesPrepagos(int pedido, OrigenesPrepagosAGuardar origenes)
        {
            try
            {
                if (origenes == null || !origenes.HayAlgo)
                {
                    return;
                }
                RepositorioOrigenPrepagos.Marcar(origenes.PorId());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Origen del prepago] Pedido {pedido}: no se ha podido guardar: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Medida 3 de los prepagos (Carlos, Dirección, 01/12/26): ¿el guardado cambia el importe, la cuenta o la fecha de cobro de un prepago
        /// AUTOMÁTICO, o lo quita? Devuelve el motivo (de usted) para rechazarlo con un 400 ANTES de tocar nada, o null. Mismo emparejamiento
        /// que <see cref="AplicarPrepagosAlModificar"/> (por concepto). Si no se puede leer el origen, como antes (y ELMAH).
        /// </summary>
        internal string MotivoPrepagoAutomaticoAlModificar(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido, bool versionComprobada)
        {
            List<Prepago> sinFactura = (cabPedidoVta?.Prepagos ?? new List<Prepago>()).Where(p => p.Factura == null).ToList();
            if (!sinFactura.Any())
            {
                return null;
            }
            Dictionary<int, string> origenes;
            Dictionary<int, DateTime> fechas;
            try
            {
                origenes = RepositorioOrigenPrepagos.Leer(cabPedidoVta.Empresa, cabPedidoVta.Número);
                if (origenes == null || !origenes.Any())
                {
                    return null;
                }
                fechas = RepositorioFechaCobroPrepagos.Leer(cabPedidoVta.Empresa, cabPedidoVta.Número) ?? new Dictionary<int, DateTime>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Origen del prepago] Pedido {cabPedidoVta.Número}: no se ha podido comprobar si sus prepagos son automáticos: {ex.Message}", ex));
                return null;
            }
            List<PrepagoGuardado> guardados = sinFactura.Select(p => new PrepagoGuardado
            {
                Id = p.Id,
                Importe = p.Importe,
                CuentaContable = p.CuentaContable,
                ConceptoAdicional = p.ConceptoAdicional,
                FechaCobro = fechas.TryGetValue(p.Id, out DateTime fecha) ? fecha : (DateTime?)null,
                Origen = origenes.TryGetValue(p.Id, out string origen) ? origen : null
            }).ToList();
            return ReglaPrepagoAutomatico.MotivoAlGuardarPedido(guardados, pedido?.Prepagos, versionComprobada);
        }

        /// <summary>Prepagos (Carlos 17/12/26): la comprobación de la cuenta de los prepagos (no existe o anulada). Sustituible en los tests.</summary>
        internal ComprobacionCuentasPrepago ComprobacionCuentasPrepago
        {
            get => comprobacionCuentasPrepago ?? (comprobacionCuentasPrepago = ComprobacionCuentasPrepago.DesdeBd(db));
            set => comprobacionCuentasPrepago = value;
        }
        private ComprobacionCuentasPrepago comprobacionCuentasPrepago;

        /// <summary>
        /// Carlos 04/12/26: ¿el guardado cambia la fecha de cobro de un prepago YA FACTURADO? Motivo de usted para un 400 antes de tocar nada,
        /// o null. Solo lee las fechas si el guardado trae algún facturado con fecha. Si no se pueden leer, como antes (se ignoran, y ELMAH).
        /// </summary>
        internal string MotivoFechaCobroPrepagoFacturadoAlModificar(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido)
        {
            List<Prepago> facturados = (cabPedidoVta?.Prepagos ?? new List<Prepago>()).Where(p => p.Factura != null).ToList();
            if (!facturados.Any() || !ReglasFechaCobroPrepago.TraeFacturadosConFecha(pedido?.Prepagos))
            {
                return null;
            }
            Dictionary<int, DateTime> fechas;
            try
            {
                fechas = RepositorioFechaCobroPrepagos.Leer(cabPedidoVta.Empresa, cabPedidoVta.Número) ?? new Dictionary<int, DateTime>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fecha de cobro del prepago #860] Pedido {cabPedidoVta.Número}: no se ha podido comprobar la de los facturados: {ex.Message}", ex));
                return null;
            }
            List<PrepagoGuardado> guardados = facturados.Select(p => new PrepagoGuardado
            {
                Id = p.Id,
                Importe = p.Importe,
                CuentaContable = p.CuentaContable,
                ConceptoAdicional = p.ConceptoAdicional,
                Factura = p.Factura,
                FechaCobro = fechas.TryGetValue(p.Id, out DateTime fecha) ? fecha : (DateTime?)null
            }).ToList();
            return ReglasFechaCobroPrepago.MotivoFacturado(guardados, pedido.Prepagos);
        }

        /// <summary>
        /// NestoAPI#860: tras guardar el pedido, escribe la fecha real del cobro de los prepagos que la traían. Sin la columna
        /// (script sin lanzar) no hace nada. Nunca lanza: si falla, ELMAH y el prepago se queda sin fecha (al contabilizar, la
        /// de la factura, como siempre).
        /// </summary>
        internal void GuardarFechasCobroPrepagos(int pedido, FechasCobroPrepagosAGuardar fechas)
        {
            try
            {
                if (fechas == null || !fechas.HayAlgo)
                {
                    return;
                }
                RepositorioFechaCobroPrepagos.Guardar(fechas.PorId());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fecha de cobro del prepago #860] Pedido {pedido}: no se ha podido guardar: {ex.Message}", ex));
            }
        }

        // NestoAPI#873: lo que hace falta para la versión del pedido (una consulta). Para tests.
        private ILectorVersionPedido lectorVersionPedido;
        internal ILectorVersionPedido LectorVersionPedido
        {
            get => lectorVersionPedido ?? (lectorVersionPedido = new LectorVersionPedidoSql(db));
            set => lectorVersionPedido = value;
        }

        /// <summary>
        /// NestoAPI#873 (ampliación, Carlos 17/11/26): «?devolverPedido=true» en el PUT y el POST: la respuesta lleva además el pedido
        /// tal como ha quedado (con los Nº de orden de las líneas nuevas) y su versión. Opcional por el tamaño (pedidos de 234 líneas):
        /// los clientes viejos no lo mandan y reciben lo de siempre.
        /// </summary>
        public const string PARAMETRO_DEVOLVER_PEDIDO = "devolverPedido";

        /// <summary>Para los tests: cómo se lee el pedido guardado (por defecto, el GET de siempre, con su propio contexto).</summary>
        internal Func<string, int, Task<PedidoVentaDTO>> LeerPedidoGuardado { get; set; }

        /// <summary>Si la petición pide el pedido guardado en la respuesta (sin Request, como en UnirPedidos: no).</summary>
        internal bool QuiereElPedidoGuardado()
        {
            try
            {
                string valor = Request?.GetQueryNameValuePairs()
                    .FirstOrDefault(p => string.Equals(p.Key, PARAMETRO_DEVOLVER_PEDIDO, StringComparison.OrdinalIgnoreCase)).Value;
                return bool.TryParse(valor?.Trim(), out bool si) && si;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// NestoAPI#873 (ampliación): el pedido guardado y SU versión, coherentes: versión, pedido y versión otra vez; solo si las dos
        /// versiones coinciden el pedido es exactamente el de esa versión (nadie ha escrito mientras se leía). Si alguien escribe
        /// entre medias se repite (3 veces como mucho); si no se consigue, null (el cliente hace lo de antes). Lo que se devuelve es
        /// lo que hay en la BD, como un GET: si otro ha guardado justo después de este guardado, viene con lo suyo y su versión, y
        /// el cliente lo enseña como si hubiera recargado (no queda un hueco entre lo que ve y lo que cree que hay). Nunca lanza.
        /// </summary>
        internal async Task<PedidoVentaDTO> LeerPedidoConVersionCoherente(string empresa, int numero)
        {
            try
            {
                Func<string, int, Task<PedidoVentaDTO>> leer = LeerPedidoGuardado ?? GestorPedidosVenta.LeerPedido;
                for (int intento = 0; intento < 3; intento++)
                {
                    DatosVersionPedido datosAntes = LeerDatosVersionSinFallar(empresa, numero);
                    string antes = VersionPedidoVenta.Calcular(datosAntes);
                    PedidoVentaDTO leido = await leer(empresa, numero).ConfigureAwait(true);
                    string despues = VersionPedidoVenta.Calcular(LeerDatosVersionSinFallar(empresa, numero));
                    if (leido == null || antes == null)
                    {
                        return null;
                    }
                    if (string.Equals(antes, despues, StringComparison.Ordinal))
                    {
                        leido.Version = antes;
                        leido.UltimaModificacion = VersionPedidoVenta.UltimaModificacion(datosAntes)?.Fecha; // Carlos 04/12/26
                        return leido;
                    }
                }
                ElmahHelper.Log(new Exception($"[Pedido guardado #873] Pedido {numero}: no se ha podido leer con una versión estable (lo están cambiando a la vez)."));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pedido guardado #873] Pedido {numero}: no se ha podido leer: {ex.Message}", ex));
            }
            return null;
        }

        /// <summary>NestoAPI#873: los datos de la versión del pedido, o null si no existe o no se han podido leer (ELMAH). Nunca lanza.</summary>
        internal DatosVersionPedido LeerDatosVersionSinFallar(string empresa, int numero)
        {
            try
            {
                return LectorVersionPedido.Leer(empresa, numero);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Versión del pedido #873] Pedido {numero}: no se ha podido leer: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#873 (pedido 929555): aplica al pedido guardado los prepagos sin factura que trae el PUT. Los que trae se añaden o
        /// se actualizan (por concepto) como siempre. Los que NO trae solo se quitan si el guardado mandó la versión y coincidía
        /// (<see cref="VersionPedidoVenta.PuedeQuitarPrepagosQueNoVienen"/>): si no, se conservan, se devuelve un aviso por cada
        /// uno y se apunta en ELMAH. Así un guardado con una copia de antes del prepago no puede borrarlo.
        /// </summary>
        internal List<AvisoPedidoDTO> AplicarPrepagosAlModificar(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido, bool versionComprobada,
            FechasCobroPrepagosAGuardar fechasCobroPrepagos, OrigenesPrepagosAGuardar origenesPrepagos = null)
        {
            var avisosPrepagos = new List<AvisoPedidoDTO>();
            IEnumerable<PrepagoDTO> prepagosDelPedido = (pedido.Prepagos ?? new List<PrepagoDTO>()).Where(p => p != null && p.Factura == null).ToList();

            // Carlos 27/08/20: comprobamos solo un prepago. Para comprobar todos hay que poner Id en PrepagoDTO
            // Carlos 12/01/22: usamos el concepto como Id
            if (prepagosDelPedido.Any())
            {
                foreach (var prepagoPedido in prepagosDelPedido)
                {
                    if (cabPedidoVta.Prepagos.Where(p => p.Factura == null && p.ConceptoAdicional == prepagoPedido.ConceptoAdicional).Any())
                    {
                        Prepago prepagoCabecera = cabPedidoVta.Prepagos.Where(p => p.Factura == null && p.ConceptoAdicional == prepagoPedido.ConceptoAdicional).Single();
                        prepagoCabecera.Importe = prepagoPedido.Importe;
                        prepagoCabecera.CuentaContable = prepagoPedido.CuentaContable;
                        prepagoCabecera.ConceptoAdicional = prepagoPedido.ConceptoAdicional;
                        // NestoAPI#860: sin fecha no se toca la guardada
                        fechasCobroPrepagos?.Apuntar(prepagoCabecera, prepagoPedido.FechaCobro);
                    }
                    else
                    {
                        Prepago prepagoNuevo = new Prepago
                        {
                            Importe = prepagoPedido.Importe,
                            CuentaContable = prepagoPedido.CuentaContable,
                            ConceptoAdicional = prepagoPedido.ConceptoAdicional,
                            // NestoAPI#456: ya no lo tapa el valor por defecto de la BD
                            Usuario = UsuarioAuditoriaHelper.ParaAuditoria(pedido.Usuario)
                        };
                        cabPedidoVta.Prepagos.Add(prepagoNuevo);
                        fechasCobroPrepagos?.Apuntar(prepagoNuevo, prepagoPedido.FechaCobro);
                        // Medida 3 de los prepagos: el origen solo se pone al crearlo
                        origenesPrepagos?.Apuntar(prepagoNuevo, prepagoPedido.Origen);
                    }
                }
                return avisosPrepagos;
            }

            List<Prepago> sinFactura = cabPedidoVta.Prepagos.Where(p => p.Factura == null).ToList();
            if (!sinFactura.Any())
            {
                return avisosPrepagos;
            }
            if (VersionPedidoVenta.PuedeQuitarPrepagosQueNoVienen(versionComprobada))
            {
                foreach (var prepago in sinFactura)
                {
                    _ = db.Prepagos.Remove(prepago);
                }
                return avisosPrepagos;
            }
            foreach (var prepago in sinFactura)
            {
                string mensaje = VersionPedidoVenta.MensajePrepagoConservado(prepago.Importe, prepago.ConceptoAdicional);
                avisosPrepagos.Add(new AvisoPedidoDTO
                {
                    Tipo = VersionPedidoVenta.TIPO_AVISO_PREPAGO_CONSERVADO,
                    Mensaje = mensaje,
                    Datos = new { prepago.Id, prepago.Importe, Concepto = prepago.ConceptoAdicional?.Trim() }
                });
                try
                {
                    ElmahHelper.Log(new Exception($"[Prepago conservado #873] Pedido {pedido.numero}: el guardado de {pedido.Usuario} llegó sin prepagos " +
                        $"y sin versión; no se quita el prepago {prepago.Id} de {prepago.Importe:N2} € («{prepago.ConceptoAdicional?.Trim()}»)."));
                }
                catch
                {
                    // nada
                }
            }
            return avisosPrepagos;
        }

        /// <summary>NestoAPI#873: el 409 PEDIDO_CAMBIADO, con el formato de GlobalExceptionFilter ({ error: { code, message, details } }) y Message.</summary>
        private IHttpActionResult RespuestaPedidoCambiado(PedidoVentaDTO pedido, DatosVersionPedido datosVersion, string versionActual)
        {
            // Carlos 04/12/26: solo con nombre si ese cambio es posterior a lo que cargó el cliente (si no, no se sabe quién ha sido)
            UltimaModificacionPedido ultima = VersionPedidoVenta.SoloSiEsPosterior(VersionPedidoVenta.UltimaModificacion(datosVersion), pedido.UltimaModificacion);
            string mensaje = VersionPedidoVenta.MensajeConflicto(pedido.numero, ultima, pedido.Usuario, DateTime.Today);
            object cuerpo = new
            {
                error = new
                {
                    code = VersionPedidoVenta.CODIGO_CONFLICTO,
                    message = mensaje,
                    details = new
                    {
                        Version = versionActual, ultima?.Usuario, ultima?.Fecha,
                        Pickings = VersionPedidoVenta.Pickings(datosVersion), HuellaContenido = VersionPedidoVenta.HuellaContenido(datosVersion)
                    }
                },
                Message = mensaje
            };
            return Content(HttpStatusCode.Conflict, cuerpo);
        }

        /// <summary>
        /// NestoAPI#688: tras grabar el pedido, guarda la casilla (si hay algo que guardar; sin la columna no hace nada) y
        /// deja en el DTO su valor efectivo para el correo. Nunca lanza.
        /// </summary>
        internal void GuardarServirPendiente(PedidoVentaDTO pedido, bool? aGuardar)
        {
            try
            {
                byte modo = Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.modoFacturacion, pedido.mantenerJunto);
                bool aplica = pedido.notaEntrega || Constantes.Pedidos.ModosFacturacion.EsTodoAhora(modo);
                if (aGuardar.HasValue)
                {
                    _ = RepositorioServirPendiente.Guardar(pedido.empresa, pedido.numero, aGuardar.Value);
                }
                bool? guardado = aGuardar ?? (aplica ? RepositorioServirPendiente.Leer(pedido.empresa, pedido.numero) : null);
                pedido.servirPendienteAlHaberStock = OpcionesModosPedido.ParaLeer(guardado, modo, pedido.notaEntrega);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Servir lo pendiente #688] Pedido {pedido?.numero}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#688: comprueba la casilla «¿Servir lo pendiente en cuanto haya stock?» contra el modo de facturación ya
        /// normalizado y deja en el DTO lo que hay que guardar (null = no se toca). Devuelve el motivo del rechazo o null.
        /// </summary>
        internal string ResolverServirPendiente(PedidoVentaDTO pedido, byte? modoFacturacionAnterior, out bool? aGuardar)
        {
            byte nuevo = Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.modoFacturacion, pedido.mantenerJunto);
            OpcionesModosPedido.ResolucionCasilla resolucion = OpcionesModosPedido.ResolverAlGuardar(pedido.servirPendienteAlHaberStock, nuevo, modoFacturacionAnterior);
            aGuardar = resolucion.AGuardar;
            return resolucion.Error;
        }

        /// <summary>
        /// NestoAPI#542: normaliza el modo de facturación del DTO y, solo si el cliente lo ha INFORMADO, comprueba
        /// que se puede elegir (la regla de los plazos). Un cliente que no lo manda nunca se rechaza por esto: se
        /// deriva de mantenerJunto, como hasta ahora. Devuelve el mensaje de error o null.
        /// </summary>
        internal string NormalizarModoFacturacion(PedidoVentaDTO pedido, byte? modoAlmacenado)
        {
            bool informado = pedido.modoFacturacion.HasValue;
            string invalido = Constantes.Pedidos.ModosFacturacion.Normalizar(pedido, modoAlmacenado);
            if (invalido != null || !informado)
            {
                return invalido;
            }
            return ModosFacturacionPermitidos.MotivoRechazo(pedido.modoFacturacion.Value, pedido.plazosPago, pedido.periodoFacturacion,
                PlazosSonDeLaFicha(pedido), pedido.notaEntrega);
        }

        /// <summary>Carlos 15/12/26: lecturas y escrituras del resto al contado. Sustituible en los tests; null = las de verdad con este contexto.</summary>
        internal IRepositorioRestoAlContado RepositorioRestoAlContado { get; set; }

        private ServicioRestoAlContado ServicioDelRestoAlContado()
            => new ServicioRestoAlContado(RepositorioRestoAlContado ?? new RepositorioRestoAlContadoSql(db));

        /// <summary>Carlos 22/12/26: los enlaces cobrados del pedido que no son ya un prepago. Sustituible en los tests; null = la lectura de verdad.</summary>
        internal ILectorCobroPedido LectorCobroPedido { get; set; }

        /// <summary>Carlos 22/12/26: en los tests, en vez de Hangfire. Null = BackgroundJob.Enqueue.</summary>
        internal Action<AvisoCobroSuperaTotalDTO> EncoladorAvisoCobroSuperaTotal { get; set; }

        /// <summary>Incidencia 1796: lo que comprueba, ya guardado el pedido, si sus prepagos pagan inscripciones de cursos. Para tests.</summary>
        internal Func<string, int, bool, Task<int>> ComprobadorPrepagosPedidoCursos { get; set; }

        /// <summary>
        /// Incidencia 1796 (Carlos 29/12/26, «por eventos»): el evento es guardar un pedido con prepagos sin facturar. Sin ellos no se consulta
        /// nada. Nunca lanza.
        /// </summary>
        private async Task ComprobarPrepagosPedidoCursos(PedidoVentaDTO pedido)
        {
            try
            {
                bool tiene = pedido?.Prepagos != null && pedido.Prepagos.Any(p => p != null && p.Factura == null && p.Importe != 0);
                if (!tiene)
                {
                    return;
                }
                _ = await (ComprobadorPrepagosPedidoCursos ?? Infraestructure.Eventos.PrepagosPedidoCursosJobs.TrasGuardarPedido)
                    (pedido.empresa, pedido.numero, true).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos de pedidos de cursos] Pedido {pedido?.numero}: {ex.Message}", ex));
            }
        }

        private ServicioCobroSuperaTotal ServicioDelCobroSuperaTotal()
            => new ServicioCobroSuperaTotal(LectorCobroPedido ?? new LectorCobroPedidoSql(db));

        /// <summary>Los importes de los prepagos sin facturar tal como quedan tras el PUT (los que se quitan, no).</summary>
        private List<decimal> PrepagosSinFacturarTrasElPut(CabPedidoVta cabecera)
            => (cabecera?.Prepagos ?? Enumerable.Empty<Prepago>())
                .Where(p => p != null && p.Factura == null && db.Entry(p).State != EntityState.Deleted && db.Entry(p).State != EntityState.Detached)
                .Select(p => p.Importe).ToList();

        /// <summary>
        /// NestoAPI#542: la misma pregunta que hacen los triggers trgCabPedidoVtaIns/Upd: ¿los plazos del pedido son
        /// alguno de los de la ficha (CondPagoClientes) del contacto de cobro?
        /// </summary>
        internal bool PlazosSonDeLaFicha(PedidoVentaDTO pedido)
        {
            string contactoCobro = string.IsNullOrWhiteSpace(pedido.contactoCobro) ? pedido.contacto : pedido.contactoCobro;
            return db.CondPagoClientes.Any(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente
                && c.Contacto == contactoCobro && c.PlazosPago == pedido.plazosPago);
        }

        /// <summary>
        /// NestoAPI#517: el gestor de stocks con los productos del pedido ya leídos, si es el real. En los
        /// tests (Stocks sustituido por un doble) se usa el doble tal cual.
        /// </summary>
        private IGestorStocks StocksPrecargados(PedidoVentaDTO pedido)
        {
            IGestorStocks stocks = Stocks();
            if (stocks is GestorStocks real && pedido?.Lineas != null)
            {
                return real.PrecargarParaProductos(pedido.Lineas
                    .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto))
                    .Select(l => l.Producto.Trim())
                    .Distinct());
            }
            return stocks;
        }

        [HttpPost]
        [Authorize]
        [Route("api/PedidosVenta/OfertasSugeridas")]
        [ResponseType(typeof(List<Infraestructure.ValidadoresPedido.SugerenciaOfertaDTO>))]
        public IHttpActionResult PostOfertasSugeridas([FromBody] PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return BadRequest("Falta el pedido.");
            }
            // NestoAPI#691: los cursos van en un pedido aparte y no cuentan para el de productos
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);
            // NestoAPI#517 (23/09/26: este endpoint tumbó RDS2016). Tres defensas:
            //   1. Interruptor en ParámetrosUsuario ((defecto) / OfertasSugeridasActivas = "0" lo apaga sin
            //      publicar; se relee cada minuto). Apagado = lista vacía, que los clientes ya tratan como
            //      «no hay ofertas que avisar».
            //   2. Caché por huella del pedido (30 s): el mismo pedido repetido no se recalcula.
            //   3. Una caché de lecturas por petición compartida con las validaciones (GestorSugerenciasOfertas).
            if (!InterruptorOfertasSugeridas.EstaActivo())
            {
                return Ok(new List<Infraestructure.ValidadoresPedido.SugerenciaOfertaDTO>());
            }
            return Ok(CachePorHuellaPedido.ObtenerOCalcular(CachePorHuellaPedido.ESPACIO_SUGERENCIAS_OFERTAS, pedido,
                () => Infraestructure.ValidadoresPedido.GestorSugerenciasOfertas.Calcular(pedido, GestorPrecios.servicio)));
        }

        /// <summary>NestoAPI#517: interruptor de las sugerencias de ofertas (sustituible en tests).</summary>
        internal static InterruptorCacheado InterruptorOfertasSugeridas { get; set; } = new InterruptorCacheado(
            () => new LectorParametrosUsuario().LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, Constantes.ParametrosUsuario.OFERTAS_SUGERIDAS_ACTIVAS),
            TimeSpan.FromSeconds(60));

        [HttpPost]
        [Route("api/PedidosVenta/ParaPlantilla")]
        [ResponseType(typeof(PedidoParaPlantillaDTO))]
        public IHttpActionResult PostPedidoParaPlantilla([FromBody] PedidoVentaDTO pedido)
        {
            return pedido == null
                ? (IHttpActionResult)BadRequest("El cuerpo debe ser un PedidoVentaDTO válido")
                : Ok(ConvertidorPedidoAPlantilla.Convertir(pedido));
        }

        /// <summary>
        /// NestoAPI#519: pasa a otro cliente un pedido que todavía no tiene picking, albarán ni factura, y lo
        /// recalcula como si hubiera nacido para él (condiciones de pago, CCC, IVA, vendedor, ruta, precios,
        /// portes...). Ver <see cref="GestorCambioClientePedido"/>. 400 con el motivo si no se puede.
        /// </summary>
        /// <summary>
        /// Nesto#552: las líneas de producto pendientes de entregar (estado -1 o 1, sin presupuestos) de todos los
        /// almacenes, con filtros opcionales de almacén, producto y vendedor del pedido. Solo lectura.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/PendientesEntregar")]
        [ResponseType(typeof(List<Infraestructure.PedidosVenta.LineaPendienteEntregarDTO>))]
        public async Task<IHttpActionResult> GetPendientesEntregar(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
            string almacen = null, string producto = null, string vendedor = null)
        {
            return Ok(await new Infraestructure.PedidosVenta.ServicioPendientesEntregar(db)
                .Listar(empresa, almacen, producto, vendedor).ConfigureAwait(false));
        }

        /// <summary>
        /// Sugerencia 1627: las mismas líneas que <see cref="GetPendientesEntregar"/>, una fila por pedido (misma consulta, agrupada en memoria).
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/PendientesEntregar/PorPedido")]
        [ResponseType(typeof(List<Infraestructure.PedidosVenta.PedidoPendienteEntregarDTO>))]
        public async Task<IHttpActionResult> GetPendientesEntregarPorPedido(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
            string almacen = null, string producto = null, string vendedor = null)
        {
            return Ok(await new Infraestructure.PedidosVenta.ServicioPendientesEntregar(db)
                .ListarPorPedido(empresa, almacen, producto, vendedor).ConfigureAwait(false));
        }

        /// <summary>
        /// Nesto#552: las mismas líneas que <see cref="GetPendientesEntregar"/> en Excel. Sugerencia 1627: con porPedido=true, una fila
        /// por pedido (lo que se ve en pantalla con «Una fila por pedido»); sin el parámetro, como siempre.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/PendientesEntregar/Excel")]
        public async Task<HttpResponseMessage> GetPendientesEntregarExcel(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
            string almacen = null, string producto = null, string vendedor = null, bool porPedido = false)
        {
            Infraestructure.PedidosVenta.ServicioPendientesEntregar servicio = new Infraestructure.PedidosVenta.ServicioPendientesEntregar(db);
            Infraestructure.PedidosVenta.GeneradorExcelPendientesEntregar generador = new Infraestructure.PedidosVenta.GeneradorExcelPendientesEntregar();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = porPedido
                    ? generador.GenerarExcelPorPedido(await servicio.ListarPorPedido(empresa, almacen, producto, vendedor).ConfigureAwait(false), DateTime.Today)
                    : generador.GenerarExcel(await servicio.Listar(empresa, almacen, producto, vendedor).ConfigureAwait(false), DateTime.Today)
            };
        }

        /// <summary>
        /// NestoAPI#582: las notas de entrega de ese pedido que siguen sin fecha de entrega (la nota automática nace
        /// sin fecha para no colarse en el picking del día). Nesto lo pregunta tras hacer el albarán desde el detalle.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/{empresa}/{pedido:int}/NotasEntregaSinFecha")]
        [ResponseType(typeof(List<Infraestructure.NotasEntrega.NotaEntregaSinFechaDTO>))]
        public async Task<IHttpActionResult> GetNotasEntregaSinFecha(string empresa, int pedido)
        {
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            return Ok(await new Infraestructure.NotasEntrega.GestorFechaEntregaNotas(db).NotasSinFecha(empresaPedido, pedido).ConfigureAwait(false));
        }

        /// <summary>NestoAPI#582: pone la fecha de entrega a una nota de entrega (sus líneas pendientes, sin picking).</summary>
        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{nota:int}/FechaEntrega")]
        public async Task<IHttpActionResult> PostFechaEntregaNota(string empresa, int nota, [FromBody] FechaEntregaNotaRequest peticion)
        {
            if (peticion == null || peticion.FechaEntrega == default)
            {
                return BadRequest("Falta la fecha de entrega.");
            }
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion.Usuario);
            string error = await new Infraestructure.NotasEntrega.GestorFechaEntregaNotas(db)
                .PonerFecha(empresaPedido, nota, peticion.FechaEntrega, usuario).ConfigureAwait(false);
            return error == null ? (IHttpActionResult)Ok() : BadRequest(error);
        }

        /// <summary>
        /// NestoAPI#688 (decisión 9): marca o desmarca en una nota de entrega «¿Servir lo pendiente en cuanto haya stock?»
        /// mientras no tenga picking. Marcar = sale todo junto en cuanto haya stock (las líneas pasan a la fecha mínima de
        /// hoy); desmarcar = vuelve a «sin fecha». 400 con el motivo si no se puede.
        /// </summary>
        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{nota:int}/ServirPendienteAlHaberStock")]
        public async Task<IHttpActionResult> PostServirPendienteAlHaberStockNota(string empresa, int nota, [FromBody] ServirPendienteAlHaberStockRequest peticion)
        {
            if (peticion == null)
            {
                return BadRequest("Falta indicar si se sirve en cuanto haya stock.");
            }
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion.Usuario);
            var gestorNotas = new Infraestructure.NotasEntrega.GestorFechaEntregaNotas(db) { RepositorioServirPendiente = RepositorioServirPendiente };
            if (FechaEntregaAjustadaNotas != null)
            {
                gestorNotas.FechaEntregaAjustada = FechaEntregaAjustadaNotas;
            }
            string error = await gestorNotas.CambiarServirAlHaberStock(empresaPedido, nota, peticion.Valor, usuario).ConfigureAwait(false);
            return error == null ? (IHttpActionResult)Ok() : BadRequest(error);
        }

        /// <summary>Novedad 1711: ¿la nota es «Ruta» todo junto? (empresa, nota, pedido de origen). Sustituible en tests.</summary>
        internal Func<string, int, int?, Task<bool>> EsNotaRutaTodoJunto
        {
            get => esNotaRutaTodoJunto ?? ((e, n, o) => Infraestructure.PedidosVenta.GuardaNotaRutaTodoJunto.EsNotaRuta(db, e, n, o));
            set => esNotaRutaTodoJunto = value;
        }
        private Func<string, int, int?, Task<bool>> esNotaRutaTodoJunto;

        /// <summary>NestoAPI#688: la fecha mínima de las notas (sustituible en tests; null = la de siempre).</summary>
        internal Func<DateTime, string, string, DateTime> FechaEntregaAjustadaNotas { get; set; }

        /// <summary>NestoAPI#606: el servicio de la fecha de entrega a la agencia. Sustituible en los tests.</summary>
        internal IServicioFechaEntregaAgencia ServicioFechaEntregaAgencia
        {
            get => servicioFechaEntregaAgencia ?? (servicioFechaEntregaAgencia = new ServicioFechaEntregaAgencia(db));
            set => servicioFechaEntregaAgencia = value;
        }
        private IServicioFechaEntregaAgencia servicioFechaEntregaAgencia;

        /// <summary>
        /// NestoAPI#606: qué día entregamos el pedido a la agencia (primera entrega y entrega completa), calculado ahora con el
        /// stock, las reposiciones, los modos y el corte del picking, y la fecha que se prometió al crearlo. Detalle del pedido.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/FechaEntregaAgencia")]
        [ResponseType(typeof(FechaEntregaAgenciaDTO))]
        public async Task<IHttpActionResult> GetFechaEntregaAgencia(string empresa, int numero)
        {
            FechaEntregaAgenciaDTO fecha = await ServicioFechaEntregaAgencia.CalcularPedido(empresa, numero).ConfigureAwait(false);
            return fecha == null ? (IHttpActionResult)NotFound() : Ok(fecha);
        }

        /// <summary>
        /// NestoAPI#606: lo mismo para la plantilla, sin pedido creado: recibe el pedido que se está montando (líneas, ruta,
        /// cliente/contacto para sus días de servir, modo de servicio y de facturación). Si trae número (modificar un pedido
        /// desde la plantilla), sus líneas grabadas no cuentan como pendientes de otros.
        /// </summary>
        [HttpPost]
        [Route("api/PedidosVenta/FechaEntregaAgencia")]
        [ResponseType(typeof(FechaEntregaAgenciaDTO))]
        public async Task<IHttpActionResult> PostFechaEntregaAgencia([FromBody] PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return BadRequest("Falta el pedido.");
            }
            // NestoAPI#691: los cursos van en un pedido aparte y no cuentan para el de productos
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);
            // NestoAPI#830: con la ruta que se grabará
            _ = RutaQueVale.AjustarPedido(db, pedido);
            return Ok(await ServicioFechaEntregaAgencia.CalcularPlantilla(pedido).ConfigureAwait(false));
        }

        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/CambiarCliente")]
        [ResponseType(typeof(CambiarClientePedidoRespuesta))]
        public async Task<IHttpActionResult> PostCambiarCliente(string empresa, int numero, [FromBody] CambiarClientePedidoRequest peticion)
        {
            // Solo empleados y vendedores: un cliente de la tienda (JWT con claim "cliente") no cambia pedidos de sitio.
            if ((User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("cliente") != null)
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            ResultadoCambioClientePedido resultadoCambio = await CambiarClienteDelPedido(empresa, numero, peticion).ConfigureAwait(true);
            if (resultadoCambio.NoEncontrado)
            {
                return NotFound();
            }
            if (resultadoCambio.Codigo != null)
            {
                // NestoAPI#876: con picking y algo cambiaría al recalcular
                return Content(HttpStatusCode.Conflict, new { Message = resultadoCambio.Error, resultadoCambio.Codigo });
            }
            if (resultadoCambio.Error != null)
            {
                return BadRequest(resultadoCambio.Error);
            }
            return Ok(resultadoCambio.Respuesta);
        }

        /// <summary>
        /// El núcleo de <see cref="PostCambiarCliente"/> sin traducir a HTTP. NestoAPI#876: lo usa también el paso de los pedidos
        /// pendientes de un cliente que cambia de forma fiscal (api/Clientes/CambioFiscal/PasarPedidos), pedido a pedido.
        /// </summary>
        internal async Task<ResultadoCambioClientePedido> CambiarClienteDelPedido(string empresa, int numero, CambiarClientePedidoRequest peticion)
        {
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion?.Usuario);
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            // Permisos de los pedidos (Carlos 02/12/26): cambiar el cliente es modificar el pedido (también al pasar los pedidos de un
            // cliente que cambia de forma fiscal, que hace Administración). Sin cabecera no dice nada: contesta el 404 de siempre.
            await PermisosPedido.Comprobar(PrincipalParaValidacion(), empresaPedido, numero,
                Infraestructure.PedidosVenta.Permisos.AccionPedido.Modificar, null).ConfigureAwait(true);

            GestorCambioClientePedido gestorCambio = new GestorCambioClientePedido(db, PutPedidoVenta)
            {
                CalcularPrecio = async (emp, producto, cliente, contacto, cantidad) =>
                {
                    IHttpActionResult resultado = await new ProductosController(db)
                        .GetProductoPrecioReal(emp, producto, cliente, contacto, cantidad).ConfigureAwait(true);
                    return resultado is System.Web.Http.Results.OkNegotiatedContentResult<ProductoPlantillaDTO> ok ? ok.Content : null;
                },
                CalcularImportes = (linea, iva) => gestor.CalcularImportesLinea(linea, iva),
                // Mismo permiso que el PUT para seguir con un pedido que no pasa la validación
                PuedeOmitirValidacion = validacion => UsuarioPuedeOmitirValidacion(empresaPedido, numero, usuario, validacion),
                AvisarAlmacen = n => AvisadorAlmacen.Avisar(n)
            };

            return await gestorCambio.CambiarCliente(empresaPedido, numero, peticion, usuario).ConfigureAwait(true);
        }

        /// <summary>NestoAPI#723: (empresa, cliente) → si el cliente exige el P.O. en todos sus pedidos (sustituible en los tests).</summary>
        internal Func<string, string, Task<bool>> ClienteExigeSuPedido { get; set; } = (empresa, cliente) => new Infraestructure.Clientes.RepositorioSuPedidoObligatorio().Exige(empresa, cliente);

        private async Task<string> MotivoSuPedidoObligatorio(PedidoVentaDTO pedido)
        {
            if (pedido == null || !Infraestructure.Clientes.ReglaSuPedidoObligatorio.Activa || pedido.EsPresupuesto
                || Infraestructure.Clientes.ReglaSuPedidoObligatorio.TieneSuPedido(pedido.suPedido))
            {
                return null;
            }
            bool exige = await ClienteExigeSuPedido(pedido.empresa, pedido.cliente).ConfigureAwait(true);
            return Infraestructure.Clientes.ReglaSuPedidoObligatorio.MotivoAlGrabar(pedido, exige);
        }

        /// <summary>NestoAPI#722: la campana al grupo Almacén al aplazar un pedido con picking (sustituible en los tests).</summary>
        internal Infraestructure.PedidosVenta.Retencion.AvisadorRetencionAlmacen AvisadorAlmacen
        {
            get => avisadorAlmacen ?? (avisadorAlmacen = new Infraestructure.PedidosVenta.Retencion.AvisadorRetencionAlmacen());
            set => avisadorAlmacen = value;
        }
        private Infraestructure.PedidosVenta.Retencion.AvisadorRetencionAlmacen avisadorAlmacen;

        /// <summary>NestoAPI#722: el cambio de fecha en la agencia de un envío que ya la tiene (sustituible en los tests).</summary>
        internal Infraestructure.PedidosVenta.Retencion.ICambioFechaEnvioAgencia CambioFechaEnvio
        {
            get => cambioFechaEnvio ?? (cambioFechaEnvio = new Infraestructure.PedidosVenta.Retencion.CambioFechaEnvioAgencia(User));
            set => cambioFechaEnvio = value;
        }
        private Infraestructure.PedidosVenta.Retencion.ICambioFechaEnvioAgencia cambioFechaEnvio;

        /// <summary>NestoAPI#698: el servicio de Retener/Liberar (sustituible en los tests).</summary>
        internal Func<Infraestructure.PedidosVenta.Retencion.ServicioRetencionPedidos> CrearServicioRetencion { get; set; } = () =>
            new Infraestructure.PedidosVenta.Retencion.ServicioRetencionPedidos(
                new Infraestructure.PedidosVenta.Retencion.RepositorioPedidosRetenidos(), new RepositorioPromesaRiesgo(),
                // 16/12/26: tampoco se libera a mano con el NIF del cliente incorrecto (ninguna retención: ni la del NIF ni una de a mano)
                bloqueoLiberacionAMano: Infraestructure.PedidosVenta.Retencion.ServicioRetencionNif.ConBloqueoNif(
                    Infraestructure.PedidosVenta.ConsultaReembolso.LiberacionConConsultaAbierta.Comprobador(
                        new Infraestructure.PedidosVenta.ConsultaReembolso.RepositorioConsultasReembolso())));

        /// <summary>
        /// NestoAPI#698: retener el pedido «hasta nuevo aviso» (o hasta una fecha de revisión). Pasa al modo de servicio 5, que no
        /// sale en el picking, sin tocar la fecha de entrega. Lo pueden hacer el vendedor y el almacén; un cliente de la tienda no.
        /// </summary>
        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/Retener")]
        [ResponseType(typeof(Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO))]
        public async Task<IHttpActionResult> PostRetener(string empresa, int numero, [FromBody] Infraestructure.PedidosVenta.Retencion.RetenerPedidoRequest peticion)
        {
            if (EsClienteDeTienda())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion?.Usuario);
            Infraestructure.PedidosVenta.Retencion.ResultadoRetencion resultado = await CrearServicioRetencion()
                .Retener(empresa, numero, peticion, usuario).ConfigureAwait(false);
            return RespuestaRetencion(resultado);
        }

        /// <summary>NestoAPI#722: el correo a logística para aplazar un pedido que ya tiene la agencia (sustituible en los tests).</summary>
        internal IServicioCorreoElectronico ServicioCorreoAplazamiento
        {
            get => servicioCorreoAplazamiento ?? (servicioCorreoAplazamiento = new ServicioCorreoElectronico());
            set => servicioCorreoAplazamiento = value;
        }
        private IServicioCorreoElectronico servicioCorreoAplazamiento;

        /// <summary>Incidencia 1328: los pickings que lleva cada envío (EnviosAgenciaPickings). Sustituible en los tests.</summary>
        internal Infraestructure.Agencias.IRepositorioPickingsEnvio PickingsEnvio
        {
            get => pickingsEnvio ?? (pickingsEnvio = new Infraestructure.Agencias.RepositorioPickingsEnvio(db));
            set => pickingsEnvio = value;
        }
        private Infraestructure.Agencias.IRepositorioPickingsEnvio pickingsEnvio;

        /// <summary>Incidencia 1328: a cada envío, sus pickings (los que no tienen fila se quedan sin dato). Nunca lanza.</summary>
        private async Task RellenarPickingsEnvios(List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido> envios)
        {
            if (envios == null || envios.Count == 0)
            {
                return;
            }
            try
            {
                Dictionary<int, List<int>> pickings = await PickingsEnvio.LeerAsync(envios.Select(e => e.Numero)).ConfigureAwait(true);
                foreach (Infraestructure.PedidosVenta.Retencion.EnvioDelPedido envio in envios)
                {
                    envio.Pickings = pickings != null && pickings.TryGetValue(envio.Numero, out List<int> suyos) ? suyos : null;
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pickings del envío, incidencia 1328] No se han podido leer: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#891, EN SOMBRA: ya guardado el pedido, si lleva líneas de abono de productos que el cliente no tiene comprados (o ya
        /// abonados), una línea en ELMAH. No frena nada (dónde frena está por decidir). Sin líneas de abono no lee nada. Nunca lanza.
        /// </summary>
        private async Task ApuntarSombraAbonoSoloLoComprado(PedidoVentaDTO pedido)
        {
            try
            {
                if (!Infraestructure.PedidosVenta.ReglaAbonoSoloLoComprado.LineasAbono(pedido?.Lineas, null).Any())
                {
                    return;
                }
                string productoCupon = ServicioCupones.ProductoCupon;
                List<string> productosCheque = await ServicioCanje.ProductosCheque().ConfigureAwait(true) ?? new List<string>();
                _ = Infraestructure.PedidosVenta.SombraAbonoSoloLoComprado.Apuntar(pedido,
                    p => Infraestructure.Cupones.ReglasCupon.EsProductoCupon(p, productoCupon)
                        || productosCheque.Any(c => string.Equals(c?.Trim(), p, StringComparison.OrdinalIgnoreCase)),
                    LectorCompradoParaAbono ?? new Infraestructure.PedidosVenta.LectorCompradoParaAbonoSql(db),
                    ex => ElmahHelper.Log(ex));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Abono de lo no comprado #891, sombra] Pedido {pedido?.numero}: {ex.Message}", ex));
            }
        }

        /// <summary>NestoAPI#891: lo comprado por el cliente para la sombra del abono. Sustituible en los tests (null = el de SQL).</summary>
        internal Infraestructure.PedidosVenta.ILectorCompradoParaAbono LectorCompradoParaAbono { get; set; }

        /// <summary>
        /// NestoAPI#900 (pedido 930535): la línea de cupón o de cheque regalo añadida en este PUT a un pedido con picking vivo toma ese
        /// picking si llega a su mínimo (<see cref="Models.Picking.ReglaDescuentoAnadidoConPicking"/>). Solo lee algo si hay una línea
        /// nueva negativa y un picking vivo. Nunca lanza: si algo falla, la línea se queda sin picking, como antes (ELMAH).
        /// Devuelve los envíos del pedido (leídos aquí si hizo falta) para no volver a leerlos.
        /// </summary>
        private async Task<List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido>> PonerPickingADescuentoAnadido(PedidoVentaDTO pedido,
            CabPedidoVta cabPedidoVta, List<LinPedidoVta> lineasVivas, List<LinPedidoVta> lineasNuevas, bool hayEtiquetaEnCurso,
            Infraestructure.Cupones.PlanCanjeCupon planCupon, List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido> envios)
        {
            try
            {
                bool hayNegativaNueva = lineasNuevas.Any(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && (l.Cantidad ?? 0) < 0);
                bool hayPickingVivo = lineasVivas.Any(l => (l.Picking ?? 0) > 0
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO);
                if (!hayNegativaNueva || !hayPickingVivo)
                {
                    return envios;
                }
                if (envios == null)
                {
                    envios = await db.EnviosAgencias
                        .Where(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero)
                        .Select(e => new Infraestructure.PedidosVenta.Retencion.EnvioDelPedido { Numero = e.Numero, Estado = e.Estado, Agencia = e.Agencia })
                        .ToListAsync().ConfigureAwait(true);
                    await RellenarPickingsEnvios(envios).ConfigureAwait(true);
                }
                List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido> enviosLeidos = envios;
                Infraestructure.Cupones.CuponLeido cupon = planCupon?.CuponAReservar;
                var nuevas = new HashSet<LinPedidoVta>(lineasNuevas);
                Models.Picking.ResultadoDescuentoAnadidoConPicking resultado = Models.Picking.ReglaDescuentoAnadidoConPicking.Decidir(
                    pedido.empresa, pedido.numero,
                    esNotaEntrega: cabPedidoVta.NotaEntrega && !lineasVivas.Any(l => l.YaFacturado),
                    hayEtiquetaEnCurso: hayEtiquetaEnCurso,
                    lineasDelPedido: lineasVivas.Where(l => !nuevas.Contains(l)).ToList(),
                    lineasNuevas: lineasNuevas,
                    laAgenciaYaLoTiene: p => Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.YaLoTieneLaAgencia(enviosLeidos, new[] { p }, out _),
                    productoCupon: ServicioCupones.ProductoCupon,
                    cupon: cupon == null ? null : new Models.Picking.CuponUsadoPicking { Importe = cupon.Importe, PedidoMinimo = cupon.PedidoMinimo,
                        FechaUso = Infraestructure.Cupones.ReglasCupon.AplicadoEnEstePedidoEl(cupon, pedido.numero) },
                    leerProductosCupon: (e, c) => Models.Picking.RellenadorPickingService.ProductosCupon(db, e, c),
                    campanas: () => new Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo(db).LeerCampanasSincrono(),
                    leerProductosCheque: (e, c) => Models.Picking.RellenadorPickingService.ProductosChequeRegalo(db, e, c),
                    hoy: DateTime.Today);
                Models.Picking.ReglaDescuentoAnadidoConPicking.Aplicar(resultado);
                if (resultado.Picking > 0)
                {
                    System.Diagnostics.Trace.WriteLine($"[NestoAPI#900] Pedido {pedido.numero}: la línea de cupón o cheque añadida toma el picking {resultado.Picking}.");
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[NestoAPI#900] Pedido {pedido?.numero}: no se ha podido poner el picking vivo a la línea de cupón o cheque añadida (se queda sin picking, como antes): {ex.Message}", ex));
            }
            return envios;
        }

        /// <summary>
        /// NestoAPI#722 (06/11/26): el botón del rechazo PEDIDO_YA_EN_AGENCIA del PUT. Manda a logística, con copia al vendedor del
        /// pedido, el pedido, el envío, la fecha pedida y quién lo pide, para que intenten hablar con la agencia (sin prometer nada).
        /// 200 { Mensaje, Destinatarios }; 400 sin fecha; 404 si el pedido (o el envío indicado del pedido) no existe; 502 si el
        /// correo no sale.
        /// </summary>
        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/AvisarLogisticaAplazamiento")]
        [ResponseType(typeof(Infraestructure.PedidosVenta.Retencion.AvisarLogisticaAplazamientoRespuesta))]
        public async Task<IHttpActionResult> PostAvisarLogisticaAplazamiento(string empresa, int numero, [FromBody] Infraestructure.PedidosVenta.Retencion.AvisarLogisticaAplazamientoRequest peticion)
        {
            if (EsClienteDeTienda())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            if (peticion?.Fecha == null)
            {
                return BadRequest("Falta la fecha de entrega que quiere el cliente.");
            }
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            var cabecera = await db.CabPedidoVtas
                .Where(c => c.Empresa == empresaPedido && c.Número == numero)
                .Select(c => new { c.Nº_Cliente, c.Contacto, c.Vendedor })
                .FirstOrDefaultAsync().ConfigureAwait(true);
            if (cabecera == null)
            {
                return NotFound();
            }

            List<EnviosAgencia> envios = await db.EnviosAgencias
                .Where(e => e.Empresa == empresaPedido && e.Pedido == numero)
                .ToListAsync().ConfigureAwait(true);
            EnviosAgencia envio;
            if (peticion.Envio.HasValue)
            {
                envio = envios.FirstOrDefault(e => e.Numero == peticion.Envio.Value);
                if (envio == null)
                {
                    return NotFound();
                }
            }
            else
            {
                // Incidencia 1328: con los pickings de cada envío y los de las líneas que se aplazarían (con picking, sin albarán)
                List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido> delPedido = envios
                    .Select(e => new Infraestructure.PedidosVenta.Retencion.EnvioDelPedido { Numero = e.Numero, Estado = e.Estado, Agencia = e.Agencia })
                    .ToList();
                await RellenarPickingsEnvios(delPedido).ConfigureAwait(true);
                List<int> pickingsPendientes = null;
                try
                {
                    short albaran = Constantes.EstadosLineaVenta.ALBARAN;
                    pickingsPendientes = await db.LinPedidoVtas
                        .Where(l => l.Empresa == empresaPedido && l.Número == numero && l.Picking > 0 && l.Estado < albaran)
                        .Select(l => l.Picking ?? 0)
                        .Distinct().ToListAsync().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    // Sin los pickings de las líneas: los envíos con dato cuentan (prudente), como antes
                    ElmahHelper.Log(new Exception($"[Pickings del envío, incidencia 1328] Pedido {numero}: no se han podido leer los pickings de sus líneas: {ex.Message}", ex));
                }
                envio = Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.YaLoTieneLaAgencia(
                    delPedido, pickingsPendientes?.Count > 0 ? pickingsPendientes : null, out int numeroEnvio)
                    ? envios.First(e => e.Numero == numeroEnvio)
                    : null;
            }

            string nombreAgencia = null;
            string nombreCliente = null;
            string correoVendedor = null;
            try
            {
                if (envio != null)
                {
                    nombreAgencia = (await db.AgenciasTransportes.Where(a => a.Numero == envio.Agencia).Select(a => a.Nombre)
                        .FirstOrDefaultAsync().ConfigureAwait(true))?.Trim();
                }
                nombreCliente = (await db.Clientes.Where(c => c.Empresa == empresaPedido && c.Nº_Cliente == cabecera.Nº_Cliente && c.Contacto == cabecera.Contacto)
                    .Select(c => c.Nombre).FirstOrDefaultAsync().ConfigureAwait(true))?.Trim();
                if (!string.IsNullOrWhiteSpace(cabecera.Vendedor))
                {
                    string vendedor = cabecera.Vendedor.Trim();
                    correoVendedor = (await db.Vendedores.Where(v => v.Empresa == empresaPedido && v.Número == vendedor).Select(v => v.Mail)
                        .FirstOrDefaultAsync().ConfigureAwait(true))?.Trim();
                }
            }
            catch (Exception ex)
            {
                // Lo que adorna el correo no lo para: sale con lo que haya.
                ElmahHelper.Log(new Exception($"[Avisar a logística #722] Pedido {numero}: no se han podido leer la agencia, el cliente o el vendedor: {ex.Message}", ex));
            }

            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion.Usuario);
            System.Net.Mail.MailMessage correo = Infraestructure.PedidosVenta.Retencion.AplazamientoEnvioEnAgencia.ComponerCorreoLogistica(
                empresaPedido, numero, cabecera.Nº_Cliente, nombreCliente, envio?.Numero, envio?.CodigoBarras, nombreAgencia,
                peticion.Fecha.Value.Date, usuario, peticion.Comentario, correoVendedor);
            bool enviado;
            try
            {
                enviado = ServicioCorreoAplazamiento.EnviarCorreoSMTP(correo);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Avisar a logística #722] Pedido {numero}: no se ha podido mandar el correo: {ex.Message}", ex));
                enviado = false;
            }
            if (!enviado)
            {
                return Content(HttpStatusCode.BadGateway, new HttpError("No se ha podido mandar el correo a logística. Vuelva a intentarlo en unos minutos."));
            }
            var destinatarios = correo.To.Select(d => d.Address).Concat(correo.CC.Select(d => d.Address)).ToList();
            return Ok(new Infraestructure.PedidosVenta.Retencion.AvisarLogisticaAplazamientoRespuesta
            {
                Mensaje = "Se ha mandado el correo a logística" + (correo.CC.Count > 0 ? " con copia al vendedor" : string.Empty) +
                    ". Intentarán hablar con la agencia, pero no es seguro que lleguen a tiempo.",
                Destinatarios = destinatarios
            });
        }

        /// <summary>
        /// NestoAPI#698: liberar el pedido: vuelve a su modo de servicio anterior y entra en el picking. NestoAPI#734: 409 si tiene una
        /// consulta de reembolso abierta (la retención la levanta la respuesta de Administración).
        /// </summary>
        [HttpPost]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/Liberar")]
        [ResponseType(typeof(Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO))]
        public async Task<IHttpActionResult> PostLiberar(string empresa, int numero, [FromBody] Infraestructure.PedidosVenta.Retencion.LiberarPedidoRequest peticion)
        {
            if (EsClienteDeTienda())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion?.Usuario);
            Infraestructure.PedidosVenta.Retencion.ResultadoRetencion resultado = await CrearServicioRetencion()
                .LiberarAMano(empresa, numero, usuario).ConfigureAwait(false);
            return RespuestaRetencion(resultado);
        }

        /// <summary>NestoAPI#698: la retención viva del pedido (200) o nada (204) si no está retenido.</summary>
        [HttpGet]
        [Route("api/PedidosVenta/{empresa}/{numero:int}/Retencion")]
        [ResponseType(typeof(Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO))]
        public async Task<IHttpActionResult> GetRetencion(string empresa, int numero)
        {
            Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO retencion = await CrearServicioRetencion().Leer(empresa, numero).ConfigureAwait(false);
            return retencion == null ? StatusCode(HttpStatusCode.NoContent) : (IHttpActionResult)Ok(retencion);
        }

        /// <summary>NestoAPI#698: los pedidos retenidos ahora mismo, con cliente y vendedor (vista del almacén y de cada vendedor).</summary>
        [HttpGet]
        [Route("api/PedidosVenta/Retenidos")]
        [ResponseType(typeof(List<Infraestructure.PedidosVenta.Retencion.PedidoRetenidoListadoDTO>))]
        public async Task<IHttpActionResult> GetRetenidos(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (EsClienteDeTienda())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            return Ok(await CrearServicioRetencion().Listado(empresa).ConfigureAwait(false));
        }

        /// <summary>Un cliente de la tienda (JWT con claim "cliente") no retiene ni libera pedidos.</summary>
        private bool EsClienteDeTienda()
            => (User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("cliente") != null;

        private IHttpActionResult RespuestaRetencion(Infraestructure.PedidosVenta.Retencion.ResultadoRetencion resultado)
        {
            if (resultado.NoEncontrado)
            {
                return NotFound();
            }
            if (resultado.Conflicto)
            {
                // Mismo cuerpo que BadRequest(mensaje): { "Message": "..." }.
                return Request != null
                    ? ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Conflict, resultado.Error))
                    : (IHttpActionResult)Content(HttpStatusCode.Conflict, resultado.Error);
            }
            return resultado.Error != null ? BadRequest(resultado.Error) : (IHttpActionResult)Ok(resultado.Retencion);
        }

        /// <summary>
        /// NestoAPI#519: la misma regla que aplica el PUT: Dirección, Almacén o el parámetro; Tiendas si todas las
        /// líneas son de su almacén; y, si la denegación pide un permiso propio, tenerlo también.
        /// </summary>
        private bool UsuarioPuedeOmitirValidacion(string empresa, int numero, string usuario, RespuestaValidacion validacion)
        {
            try
            {
                IPrincipal principal = PrincipalParaValidacion();
                bool grupoPermitido = principal.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) ||
                    principal.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN) ||
                    TieneParametroPermitirOmitirValidacion(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);
                if (!grupoPermitido && principal.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS))
                {
                    string almacenUsuario = ParametrosUsuarioController.LeerParametro(empresa, UsuarioSinDominio(usuario), "AlmacénPedidoVta");
                    List<string> almacenes = db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Número == numero)
                        .Select(l => l.Almacén).ToList();
                    grupoPermitido = !string.IsNullOrWhiteSpace(almacenUsuario) && almacenes.Any()
                        && almacenes.All(a => a?.Trim() == almacenUsuario.Trim());
                }
                return grupoPermitido && PuedeSaltarseEstaDenegacion(validacion, empresa, usuario);
            }
            catch
            {
                return false;
            }
        }

        // PUT: api/PedidosVenta/5
        [ResponseType(typeof(RespuestaModificacionPedidoDTO))]
        public async Task<IHttpActionResult> PutPedidoVenta(PedidoVentaDTO pedido)
        {
            // NestoAPI#827 (sugerencia 959; Carlos 05/11/26): el usuario de dominio con su grafía canónica.
            if (pedido != null)
            {
                pedido.Usuario = UsuarioAuditoriaHelper.SoloGrafia(pedido.Usuario);
            }
            var avisos = new List<AvisoPedidoDTO>();
            // NestoAPI#335: avisos que además del canal de respuesta deben llegar por correo
            // (el correo de modificación es el único canal que los clientes muestran seguro hoy).
            var avisosCorreoModificacion = new List<string>();
            // 19/11/26 (caso 33895): las líneas nuevas, para avisar si alguna es el curso de un evento vendido a mano
            List<LineaPedidoVentaDTO> lineasNuevasCurso = pedido?.Lineas?.Where(l => l != null && l.EsLineaNueva).ToList()
                ?? new List<LineaPedidoVentaDTO>();

            // NestoAPI#684 (pedido 928623): 19/10/2027 llegó como 19/10/1926 y se sirvió al día siguiente. Una fecha de
            // entrega anterior al 01/01/2000 es un 400 con el producto y la fecha, antes de tocar nada.
            string fechaEntregaNoValida = ValidadorFechaEntrega.Validar(pedido?.Lineas);
            if (fechaEntregaNoValida != null)
            {
                return BadRequest(fechaEntregaNoValida);
            }
            // NestoAPI#860: la fecha real del cobro de un prepago (de los que se guardan: sin factura) no puede ser posterior a
            // hoy. Antes de tocar nada.
            string motivoFechaCobro = ReglasFechaCobroPrepago.MotivoRechazo(pedido?.Prepagos?.Where(p => p != null && p.Factura == null), DateTime.Today);
            if (motivoFechaCobro != null)
            {
                return BadRequest(motivoFechaCobro);
            }

            CabPedidoVta cabPedidoVta = db.CabPedidoVtas.SingleOrDefault(p => p.Empresa == pedido.empresa && p.Número == pedido.numero);

            // NestoAPI#377: sin esta guarda, db.Entry(null) lanza ArgumentNullException y el
            // cliente recibe un 500 sin información en vez de un 404
            if (cabPedidoVta == null)
            {
                return NotFound();
            }
            // Permisos de los pedidos (Carlos 02/12/26): su vendedor o jefe de equipo, quien lo creó, Tiendas y los grupos de oficina. Con el
            // interruptor a «1», 403 PEDIDO_AJENO; en sombra solo se apunta. Identidad del token (UnirPedidos: el principal de la petición).
            await PermisosPedido.Comprobar(PrincipalParaValidacion(), pedido.empresa, pedido.numero,
                Infraestructure.PedidosVenta.Permisos.AccionPedido.Modificar, cabPedidoVta.Vendedor ?? string.Empty).ConfigureAwait(true);
            // NestoAPI#873 (pedido 929555): con Version, si el pedido guardado ya no es el que abrió el usuario, 409 sin tocar nada.
            // Sin Version (NestoApp, TiendasNuevaVision, Nesto viejo), como antes; pero entonces no se quitan los prepagos que no trae.
            bool versionComprobada = false;
            if (!string.IsNullOrWhiteSpace(pedido.Version))
            {
                DatosVersionPedido datosVersion = LeerDatosVersionSinFallar(pedido.empresa, pedido.numero);
                string versionActual = VersionPedidoVenta.Calcular(datosVersion);
                if (VersionPedidoVenta.HayConflicto(pedido.Version, versionActual))
                {
                    return RespuestaPedidoCambiado(pedido, datosVersion, versionActual);
                }
                versionComprobada = versionActual != null;
            }
            // NestoAPI#889 (Carlos 24/11/26): con «QuitarDescuento», lo que no hay en stock de una campaña «solo en stock» va sin su
            // descuento. Solo se tocan (o parten) líneas pendientes sin picking. ANTES de la ampliación en preparación y de validar.
            AvisoPedidoDTO avisoSoloEnStockAplicado = await Infraestructure.PedidosVenta.CondicionesCampana.ServicioCampanaSoloEnStock
                .AlGuardar(pedido, DateTime.Today, l => l.picking == 0 && l.estado == Constantes.EstadosLineaVenta.PENDIENTE).ConfigureAwait(true);
            // Caso 931007: añadir líneas a un pedido en preparación no pasa en silencio (409 PEDIDO_EN_PREPARACION, pedido nuevo o pedir a
            // Almacén). Antes de tocar nada; con «PedidoNuevo» este mismo PUT (sin lo añadido) y el POST del pedido nuevo van en una transacción.
            Infraestructure.PedidosVenta.ComprobacionAmpliacion ampliacion = await ServicioAmpliacionEnPreparacion.Comprobar(pedido).ConfigureAwait(true);
            if (ampliacion.Accion == Infraestructure.PedidosVenta.AccionAmpliacion.PedidoNuevo)
            {
                Infraestructure.PedidosVenta.ResultadoSeparacion separacion = await Infraestructure.PedidosVenta.ServicioAmpliacionPedidoEnPreparacion
                    .SepararDelPut(pedido, ampliacion, PutPedidoVenta, PostPedidoVenta, DateTime.Today).ConfigureAwait(true);
                return separacion.Error ?? Ok(separacion.Respuesta);
            }
            // NestoAPI#830: fuera de la empresa 1, la ruta que vale es la de la ficha de la empresa 1 (antes de las fechas de entrega)
            _ = RutaQueVale.AjustarPedido(db, pedido);
            // NestoAPI#571: «Recoge en tienda» contra la ruta GUARDADA; si cambia, la ruta nueva va ANTES de la fecha de entrega
            // y del recálculo de portes y comisión contra reembolso (que la quitan al marcar y la ponen al desmarcar).
            string errorRecogeEnTienda = await AplicarRecogeEnTiendaAlModificar(pedido, cabPedidoVta).ConfigureAwait(true);
            if (errorRecogeEnTienda != null)
            {
                return BadRequest(errorRecogeEnTienda);
            }
            // NestoAPI#764: el código postal de entrega, solo si el pedido va por ruta interna (para su día de reparto)
            string codigoPostalRutaInterna = this.gestor.CodigoPostalSiRutaInterna(pedido.empresa, pedido.cliente, pedido.contacto, pedido.ruta);
            // NestoAPI#723: el cliente exige el P.O. y el pedido no lo trae
            string sinSuPedido = await MotivoSuPedidoObligatorio(pedido);
            if (sinSuPedido != null)
            {
                return BadRequest(sinSuPedido);
            }

            try
            {
                // Guardamos registro de los cambios
                Modificacion modificacion = new Modificacion
                {
                    Tabla = "Pedidos",
                    Anterior = JsonConvert.SerializeObject(cabPedidoVta),
                    Nuevo = JsonConvert.SerializeObject(pedido),
                    Usuario = pedido.Usuario
                };
                _ = db.Modificaciones.Add(modificacion);
            }
            catch (Exception)
            {

            }


            db.Entry(cabPedidoVta).Collection(c => c.Prepagos).Load();
            db.Entry(cabPedidoVta).Collection(c => c.EfectosPedidoVentas).Load();

            if (!ModelState.IsValid)
            {
                return ModelStateNoValido(); // Novedades 1314: dice qué falta
            }

            if (pedido.empresa != cabPedidoVta.Empresa.Trim() || pedido.numero != cabPedidoVta.Número)
            {
                return BadRequest();
            }

            // NestoAPI#593 (c4): la línea del cheque regalo la pone el servidor, venga como venga (cantidad −1, importe de
            // la campaña, sin descuentos), antes de tocar las líneas y de validar
            await ServicioCanje.NormalizarLineas(pedido).ConfigureAwait(true);
            // NestoAPI#613: la línea del cupón (CodigoCupon) la pone el servidor: producto, −1, importe / (1 + IVA + RE del cliente), sin descuentos.
            await ServicioCupones.NormalizarLineas(pedido).ConfigureAwait(true);

            // NestoAPI#691: un curso nuevo (con evento) va siempre en un pedido nuevo (CV, prepago): no se añade a uno que existe
            string cursoEnPedidoExistente = Infraestructure.Eventos.ReglasCursosPlantilla.MotivoCursoEnPedidoExistente(pedido);
            if (cursoEnPedidoExistente != null)
            {
                return BadRequest(cursoEnPedidoExistente);
            }

            // NestoAPI#449: descuentos fuera de 0-100 % con mensaje claro, no con el CHECK de SQL
            string fueraDeRango = ValidarRangosLineas(pedido);
            if (fueraDeRango != null)
            {
                return BadRequest(fueraDeRango);
            }
            // Carlos 28/11/25: Verificar si pertenece al grupo "Dirección", "Almacén" o "Tiendas" (igual que en POST)
            bool grupoPermitidoSinValidacion;
            bool grupoTiendasConAlmacenCorrecto = false;
            // NestoAPI#324: con el controller instanciado a mano (UnirPedidos) User es null
            IPrincipal usuarioValidacion = PrincipalParaValidacion();
            // 17/12/26: al aplicar los cambios de una autorización, los parámetros que permiten modificarlo de todos modos son los de quien la
            // autoriza (UsuarioPermisosValidacion), no los del solicitante (pedido.Usuario). Null (siempre, salvo ahí) = como hasta ahora.
            string usuarioPermisosValidacionPut = UsuarioPermisosValidacion ?? pedido.Usuario;
            try
            {
                // Dirección y Almacén pueden modificar sin validación sin importar el almacén
                grupoPermitidoSinValidacion = usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) ||
                                             usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN) ||
                                             TieneParametroPermitirOmitirValidacion(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuarioPermisosValidacionPut);

                // Tiendas puede modificar sin validación solo si todas las líneas están en su almacén
                if (!grupoPermitidoSinValidacion && usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS))
                {
                    string usuarioParam = UsuarioSinDominio(usuarioPermisosValidacionPut);
                    string almacenUsuario = ParametrosUsuarioController.LeerParametro(pedido.empresa, usuarioParam, "AlmacénPedidoVta");

                    if (!string.IsNullOrWhiteSpace(almacenUsuario) && pedido.Lineas.Any())
                    {
                        grupoTiendasConAlmacenCorrecto = pedido.Lineas.All(l => l.almacen == almacenUsuario);
                    }
                }
            }
            catch
            {
                grupoPermitidoSinValidacion = false;
                grupoTiendasConAlmacenCorrecto = false;
            }

            Cliente cliente = await db.Clientes.SingleAsync(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto);
            if (cliente == null || string.IsNullOrWhiteSpace(cliente.CIF_NIF))
            {
                throw new ArgumentException("No se pueden modificar pedidos de clientes sin NIF");
            }

            // Cargamos las líneas
            //db.Entry(cabPedidoVta).Reference(l => l.LinPedidoVtas).Load();
            cabPedidoVta = db.CabPedidoVtas.Include(l => l.LinPedidoVtas).SingleOrDefault(p => p.Empresa == pedido.empresa && p.Número == pedido.numero);

            // Pedido 932043 (Carlos 30/11/26): quien no puede suprimir los portes tampoco cambia el importe de los que ya están
            // guardados (precio, cantidad, descuentos): se le devuelven los de la BD en silencio, antes de comparar y validar líneas.
            // Vaciarlos (cantidad 0) sigue siendo borrarlos (se reponen abajo si corresponden). Lo que mandó queda en Modificaciones.
            bool protegerImportePortesPut = DebeProtegerImportePortes(UsuarioPuedeSuprimirPortes(), pedido.Lineas.FirstOrDefault()?.almacen?.Trim(),
                pedido.ruta, pedido.Lineas.Any(l => Constantes.FormasVenta.EsCanalExterno(l.formaVenta)));
            if (protegerImportePortesPut)
            {
                _ = GestorPortes.RestaurarImporteLineasPortesGuardadas(pedido.Lineas, cabPedidoVta.LinPedidoVtas);
            }

            // Incidencia 1790 (Carlos 29/12/26): en una nota de entrega se puede cambiar cómo se entrega (almacén de las líneas y ruta o «Recoge en
            // tienda»). Deja la cabecera, sus líneas y el DTO con los valores nuevos: de aquí en adelante es un cambio solo de cabecera.
            Infraestructure.NotasEntrega.CambioEntregaNotaPreparado cambioEntregaNota = await ServicioDelCambioEntregaNota()
                .Preparar(cabPedidoVta, pedido, cliente, usuarioValidacion, UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario)).ConfigureAwait(true);

            // Comprobar que se puede modificar el pedido. Además del caso de siempre (hay líneas
            // pendientes) se admite un cambio SOLO de cabecera (p.ej. el CCC de un pedido RCB)
            // aunque las líneas estén en albarán. Las líneas en albarán las protege el bucle de
            // líneas de abajo; aquí solo dejamos pasar cambios que no las tocan.
            if (!PuedeModificarsePedido(cabPedidoVta, pedido))
            {
                errorPersonalizado("No se puede modificar un pedido ya facturado");
            }

            // NestoAPI#712 (pedido 929057): una línea nueva o con la fecha cambiada a más de 60 días se pregunta (si el
            // cliente sabe preguntar: ConfirmarFechaEntregaLejana = false). Lo que ya estaba así y no se toca, no.
            AvisoFechaEntregaLejana.Comprobar(pedido, cabPedidoVta.LinPedidoVtas, DateTime.Today);

            // Carlos 11/12/26: una línea nueva de un producto que el pedido ya tenía se pregunta (409 PRODUCTOS_REPETIDOS, nada guardado),
            // solo si el cliente sabe preguntar (AvisaRepetidos = true) y no lo ha confirmado ya. Ofertas, regalos y El Edén, no.
            ReglaProductosRepetidos.Comprobar(pedido, cabPedidoVta.LinPedidoVtas);

            // NestoAPI#538 (Carlos 11/12/26): el pedido que tenía líneas y se queda sin ninguna no se guarda vacío: 409 PEDIDO_SIN_LINEAS con
            // la pregunta o, con SiQuedaSinLineas = «Borrar», se borra por el camino del DELETE. Antes de tocar nada (y antes de la pregunta
            // de las inscripciones, que al borrar se hace con borrarPedido). Ni notas de entrega ni llamadas internas (unir pedidos).
            List<LineaPedidoSinLineas> lineasAntesSinLineas = cabPedidoVta.LinPedidoVtas.Select(LineaPedidoSinLineas.De).ToList();
            // Carlos 22/12/26 (pedido 933660): el total sin facturar ANTES de tocar las líneas, para ver si el cambio hace que sobre lo cobrado
            decimal totalAnteriorCobro = ReglaCobroSuperaTotal.TotalSinFacturar(cabPedidoVta.LinPedidoVtas);
            IHttpActionResult respuestaSinLineas = await ComprobarPedidoSinLineas(pedido, cabPedidoVta).ConfigureAwait(true);
            if (respuestaSinLineas != null)
            {
                return respuestaSinLineas;
            }

            // NestoAPI#732: si el pedido se queda sin el producto que justifica una inscripción gratuita por compra, se pregunta
            // (409 PEDIDO_JUSTIFICA_INSCRIPCIONES_EVENTO, sin guardar nada) y, confirmado, se anula al guardar.
            // Con el modo «Todos», solo se pregunta si se va del pedido un producto requerido que el pedido tenía.
            List<string> productosQueQuedan = ProductosQueQuedanTrasElPut(pedido, cabPedidoVta.LinPedidoVtas);
            List<string> productosQueTenia = Infraestructure.Eventos.ReglasProductosRequeridosEvento.ProductosQueJustifican(cabPedidoVta.LinPedidoVtas);
            List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO> inscripcionesSinJustificante = await InscripcionesAfectadasSinFallar(
                () => InscripcionesPorCompra.AfectadasAlModificar(pedido.empresa, pedido.numero, productosQueQuedan, productosQueTenia), pedido.numero);
            if (inscripcionesSinJustificante.Any() && pedido.ConfirmarAnularInscripcionesEventos != true)
            {
                throw Infraestructure.Eventos.ReglasProductosRequeridosEvento.Aviso(pedido.empresa?.Trim(), pedido.numero, inscripcionesSinJustificante, borrarPedido: false);
            }

            // NestoAPI#715: foto de las líneas grabadas ANTES de tocarlas, para que la sombra de anomalías mire solo lo nuevo o lo que cambia.
            List<Infraestructure.PedidosVenta.Anomalias.LineaGrabadaAnomalia> lineasAntesAnomalias =
                Infraestructure.PedidosVenta.Anomalias.RegistroAnomaliasPedido.Instantanea(cabPedidoVta.LinPedidoVtas);

            // NestoAPI#176: bloquear desmarcado de servirJunto si una línea MMP o un
            // bonificado Ganavisiones se quedaría pendiente. Cierra el agujero de orden
            // de operaciones sin depender del cliente.
            // NestoAPI#470: va DESPUÉS de comprobar que el pedido es modificable. Antes iba primero
            // y quien tocaba un pedido ya facturado veía el mensaje de la muestra, que no explica
            // nada de lo que pasa de verdad (caso del 08/09/26, pedido facturado el 03/09).
            // NestoAPI#482: se normaliza antes de validar. Un cliente que no manda el modo (NestoApp)
            // no pisa el modo 3/4 que ya tenga el pedido, salvo que marque servirJunto (→ 1).
            byte modoEfectivoAnterior = Constantes.Pedidos.ModosServicio.Efectivo(cabPedidoVta.ModoServicio, cabPedidoVta.ServirJunto);
            // NestoAPI#704: lo que manda el cliente sobre el modo, copiado ANTES de normalizar (se registra solo si el modo efectivo cambia).
            Infraestructure.PedidosVenta.EnvioModoServicio envioModoServicio = Infraestructure.PedidosVenta.RegistroOrigenModoServicio.Capturar(pedido);
            // Retención por NIF incorrecto (16/12/26): retenido por el NIF, el modo que trae el cliente (quizá el de antes de retenerlo) no
            // da 400: se queda en 5 y, si pedía otro, se avisa. Con el contexto del PUT (puede ir dentro de una transacción). Nunca lanza.
            AvisoPedidoDTO avisoModoRetenidoNif = null;
            try
            {
                if (Constantes.Pedidos.ModosServicio.EsRetenido(cabPedidoVta.ModoServicio) && pedido.modoServicio.HasValue
                    && pedido.modoServicio.Value != Constantes.Pedidos.ModosServicio.RETENIDO)
                {
                    avisoModoRetenidoNif = Infraestructure.PedidosVenta.Retencion.ReglaRetencionNif.AjustarModoAlModificar(pedido, cabPedidoVta.ModoServicio,
                        Infraestructure.PedidosVenta.Retencion.RepositorioPedidosRetenidos.LeerActivaCon(db, pedido.empresa, pedido.numero));
                }
            }
            catch (Exception exModoNif)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] Pedido {pedido.numero}: no se ha podido leer su retención al modificarlo: {exModoNif.Message}", exModoNif));
            }
            string modoInvalido = Constantes.Pedidos.ModosServicio.Normalizar(pedido, cabPedidoVta.ModoServicio);
            if (modoInvalido != null)
            {
                return BadRequest(modoInvalido);
            }
            // NestoAPI#542: lo mismo con el modo de facturación. Un cliente que no lo manda (Nesto hasta el
            // corte 3, NestoApp) no pisa el 3 que ya tenga el pedido, salvo que marque mantenerJunto (→ 2).
            // NestoAPI#926: si el cliente lo informa, antes de normalizar (la regla de los plazos solo corrige el que no se informa)
            bool modoFacturacionInformado = pedido.modoFacturacion.HasValue;
            byte modoFacturacionEfectivoGuardado = Constantes.Pedidos.ModosFacturacion.Efectivo(cabPedidoVta.ModoFacturacion, cabPedidoVta.MantenerJunto);
            string modoFacturacionInvalido = NormalizarModoFacturacion(pedido, cabPedidoVta.ModoFacturacion);
            if (modoFacturacionInvalido != null)
            {
                return BadRequest(modoFacturacionInvalido);
            }
            // NestoAPI#686 (pedido 928220): al contado no se puede ACTIVAR «Mantener junto». Si el pedido ya estaba así,
            // se respeta (su reembolso cobra todo lo pendiente en el envío que lo completa).
            string contadoMantenerJunto = MantenerJuntoContado.MotivoRechazoAlModificar(pedido, cabPedidoVta);
            if (contadoMantenerJunto != null)
            {
                return BadRequest(contadoMantenerJunto);
            }
            // NestoAPI#688: la casilla «¿Servir lo pendiente en cuanto haya stock?», solo con «Todo ahora» (rechazo solo al entrar).
            string servirPendienteInvalido = ResolverServirPendiente(pedido,
                Constantes.Pedidos.ModosFacturacion.Efectivo(cabPedidoVta.ModoFacturacion, cabPedidoVta.MantenerJunto), out bool? servirPendienteAGuardar);
            if (servirPendienteInvalido != null)
            {
                return BadRequest(servirPendienteInvalido);
            }
            servirPendienteAGuardar = cambioEntregaNota?.ServirPendienteAlHaberStock ?? servirPendienteAGuardar;
            // NestoAPI#533: con picking (o albarán de hoy) el modo ya no se cambia; el cliente ofrece pedírselo a almacén.
            if (Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto) != modoEfectivoAnterior)
            {
                string motivoConPicking = Infraestructure.PedidosVenta.CambioModoConPicking.Motivo(cabPedidoVta.LinPedidoVtas, DateTime.Today);
                // Sugerencia 618: Almacén y Dirección sí pueden (son a quienes se les pide el cambio).
                if (motivoConPicking != null && !Infraestructure.PedidosVenta.CambioModoConPicking.PuedeCambiarConPicking(usuarioValidacion))
                {
                    throw new Infraestructure.PedidosVenta.ModoConPickingException(motivoConPicking, pedido.empresa, pedido.numero);
                }
            }
            // Novedad 1711: la nota «Ruta» de «Pagar todo y servir lo que falta» sale de Algete todo junto, nunca por partes. Solo consulta si
            // es una nota y el modo nuevo la partiría.
            string motivoNotaRuta = await Infraestructure.PedidosVenta.GuardaNotaRutaTodoJunto.MotivoCambioModo(cabPedidoVta, modoEfectivoAnterior,
                Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto), EsNotaRutaTodoJunto).ConfigureAwait(true);
            if (motivoNotaRuta != null)
            {
                return BadRequest(motivoNotaRuta);
            }
            // NestoAPI#518: solo si el modo CAMBIA; un pedido que no toca el modo no se bloquea por el stock.
            ComprobarModoServicioAlModificar(pedido, modoEfectivoAnterior);
            // Incidencia 1460: en un pedido de tienda las muestras sin stock se quitan solas (con aviso) en vez del 400, si queda algo más.
            // Solo líneas nuevas o pendientes sin picking (y sin picking en el pedido); lo que ya está en curso no se toca.
            var muestrasQuitadasTienda = new List<Infraestructure.PedidosVenta.MuestraQuitadaTienda>();
            var fallaServirJunto = await ValidarServirJuntoQuitandoMuestrasDeTiendaAsync(pedido, cabPedidoVta,
                l => SePuedeQuitarMuestraAlModificar(l, cabPedidoVta.LinPedidoVtas), muestrasQuitadasTienda).ConfigureAwait(false);
            if (fallaServirJunto != null)
            {
                return BadRequest(fallaServirJunto.Mensaje);
            }

            // En una primera fase no permitimos modificar si ya está impresa la etiqueta de la agencia
            // En una segunda fase se podría ajustar para permitir modificar algunos campos, aún con la etiqueta impresa
            // bool estaImpresaLaEtiqueta = db.EnviosAgencias.FirstOrDefault(e => e.Pedido == pedido.numero && e.Estado == ESTADO_ENVIO_EN_CURSO) != null;
            var etiquetaAgencia = db.EnviosAgencias.SingleOrDefault(e => e.Estado == Constantes.Agencias.ESTADO_EN_CURSO && e.Pedido == pedido.numero);

            // En una primera fase no permitimos modificar si alguna línea de las pendientes tiene picking
            // En una segunda fase se podría ajustar para permitir modificar algunos campos, aún teniendo picking
            //bool algunaLineaTienePicking = estaImpresaLaEtiqueta || cabPedidoVta.LinPedidoVtas.FirstOrDefault(l => l.Estado >= ESTADO_LINEA_PENDIENTE && l.Estado <= ESTADO_LINEA_EN_CURSO && l.Picking > 0) != null;
            bool algunaLineaTienePicking = cabPedidoVta.LinPedidoVtas.Any(l => l.Estado >= ESTADO_LINEA_PENDIENTE && l.Estado <= ESTADO_LINEA_EN_CURSO && l.Picking > 0);
            // Sugerencia 832: la primera fecha de entrega ANTES de tocar nada, para saber si el usuario la adelanta
            DateTime? fechaEntregaMinimaAntes = Infraestructure.PedidosVenta.AdelantoFechaEntrega.FechaMinima(cabPedidoVta.LinPedidoVtas);

            // Nesto#510: el almacén de las líneas solo se cambia (en cualquier serie) si todo el pedido está sin picking,
            // sin albarán ni factura, sin nota de entrega, fuera de un picking en curso y sin etiqueta de agencia viva.
            bool cambiaAlmacen = Infraestructure.PedidosVenta.CambioAlmacenPedido.CambiaAlmacen(cabPedidoVta.LinPedidoVtas, pedido.Lineas);
            if (cambiaAlmacen)
            {
                List<EnviosAgencia> enviosPedido = db.EnviosAgencias
                    .Where(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero).ToList();
                int? pickingEnCurso = await (LeerPickingEnCurso ?? LeerPickingEnCursoDeBD)(pedido.empresa, pedido.numero).ConfigureAwait(false);
                string motivoAlmacen = Infraestructure.PedidosVenta.CambioAlmacenPedido.Motivo(
                    cabPedidoVta.LinPedidoVtas, cabPedidoVta.NotaEntrega, enviosPedido, pickingEnCurso);
                if (motivoAlmacen != null)
                {
                    return BadRequest(motivoAlmacen);
                }
            }


            // Son diferentes, porque el del pedido está con trim
            // Comprobar si en SQL los da por iguales y no hace update si solo cambia esto
            // Si hace update aunque no cambien, hay que poner un IF delante para comprobar
            // que cabPedidoVta.Nº_Cliente.Trim() != pedido.cliente.Trim()
            bool cambiarClienteEnLineas = false;
            if (cabPedidoVta.Nº_Cliente.Trim() != pedido.cliente.Trim())
            {
                cabPedidoVta.Nº_Cliente = pedido.cliente;
                cambiarClienteEnLineas = true;
            }

            bool cambiarContactoEnLineas = false;
            if (cabPedidoVta.Contacto.Trim() != pedido.contacto.Trim())
            {
                if (etiquetaAgencia != null)
                {
                    errorPersonalizado("No se puede cambiar el contacto " + pedido.numero + " porque ya tiene lo tiene la agencia");
                }

                // Issue #135: Comprobar si hay etiqueta pendiente y avisar al cliente
                var etiquetaPendiente = db.EnviosAgencias
                    .FirstOrDefault(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero && e.Estado < Constantes.Agencias.ESTADO_EN_CURSO);
                if (etiquetaPendiente != null)
                {
                    var direccionNuevoContacto = db.Clientes
                        .FirstOrDefault(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto);
                    avisos.Add(new AvisoPedidoDTO
                    {
                        Tipo = "EtiquetaPendienteDireccion",
                        Mensaje = "El pedido tiene una etiqueta pendiente. ¿Desea actualizar la dirección de la etiqueta con la del nuevo contacto?",
                        Datos = new AvisoEtiquetaPendienteDTO
                        {
                            EtiquetaId = etiquetaPendiente.Numero,
                            DireccionActual = new DireccionDTO
                            {
                                Contacto = etiquetaPendiente.Contacto?.Trim(),
                                Nombre = etiquetaPendiente.Nombre?.Trim(),
                                Direccion = etiquetaPendiente.Direccion?.Trim(),
                                CodPostal = etiquetaPendiente.CodPostal?.Trim(),
                                Poblacion = etiquetaPendiente.Poblacion?.Trim(),
                                Provincia = etiquetaPendiente.Provincia?.Trim(),
                                Telefono = etiquetaPendiente.Telefono?.Trim()
                            },
                            DireccionNuevoContacto = direccionNuevoContacto != null ? new DireccionDTO
                            {
                                Contacto = pedido.contacto?.Trim(),
                                Nombre = direccionNuevoContacto.Nombre?.Trim(),
                                // NestoAPI#874: con la Dirección 2 (la que llevará la etiqueta al actualizarla)
                                Direccion = Infraestructure.Clientes.DireccionCompletaCliente.Componer(direccionNuevoContacto.Dirección,
                                    Infraestructure.Clientes.Direccion2ClienteSql.Leer(db, pedido.empresa, pedido.cliente, pedido.contacto)),
                                CodPostal = direccionNuevoContacto.CodPostal?.Trim(),
                                Poblacion = direccionNuevoContacto.Población?.Trim(),
                                Provincia = direccionNuevoContacto.Provincia?.Trim(),
                                Telefono = direccionNuevoContacto.Teléfono?.Trim()
                            } : null
                        }
                    });
                }

                cabPedidoVta.Contacto = pedido.contacto;
                // hay cambiar el contacto a todas las líneas
                // ojo con la PK, que igual no puede haber diferentes contactos en un mismo pedido
                // comprobarlo con algunas facturas de FDM
                cambiarContactoEnLineas = true;
            }

            // Carlos 17/06/22: no se pueden mezclar lineas de distintos almacenes
            if (Infraestructure.NotasEntrega.ReglaCambioEntregaNota.MezclaAlmacenes(pedido.Lineas, cabPedidoVta.NotaEntrega))
            {
                errorPersonalizado("No se pueden mezclar líneas de distintos almacenes");
            }


            // Carlos 17/06/22: no se pueden mezclar pedidos con presupuestos
            // Novedad 1170 (10/11/26): las líneas NUEVAS no cuentan aquí. Su estado lo decide el servidor más abajo
            // (TransicionPresupuesto.EstadoLineaNueva, NestoAPI#503) y la guardia final vuelve a mirar la mezcla sobre lo
            // que de verdad se va a guardar. Sin esto, ampliar un presupuesto con una línea que Nesto manda «en curso»
            // (un texto, unos portes) se rechazaba entero y se perdía el trabajo.
            if (TransicionPresupuesto.HayMezclaEnLineasExistentesDelDto(pedido.Lineas))
            {
                errorPersonalizado("No se pueden mezclar pedidos con presupuestos");
            }

            // NestoAPI#193: distinguir "aceptar presupuesto" (todas las líneas activas en BD
            // estaban en PRESUPUESTO y el cliente quiere salir) de "pasar a presupuesto"
            // (líneas en BD en PENDIENTE/EN_CURSO sin picking que el cliente quiere bloquear).
            // Antes solo existía la primera transición y la segunda se confundía con ella.
            var transicion = TransicionPresupuesto.Decidir(cabPedidoVta.LinPedidoVtas, pedido);
            bool aceptarPresupuesto = transicion.EsAceptarPresupuesto;
            bool pasarAPresupuesto = transicion.EsPasarAPresupuesto;
            // NestoAPI#503: se calcula ANTES de tocar estados; decide en qué estado nacen las líneas
            // nuevas (ampliar un presupuesto no puede meter líneas en -1 junto a las de -3).
            bool pedidoEsPresupuestoVivoEnBD = TransicionPresupuesto.EsPresupuestoVivo(cabPedidoVta.LinPedidoVtas);

            // Feria online 11/26: la fecha del pedido GUARDADO, antes de pisarla con la que manda el cliente; con ella se
            // validan las ofertas más abajo (VigenciaPedidoTienda).
            DateTime? fechaGuardada = cabPedidoVta.Fecha;
            cabPedidoVta.Fecha = pedido.fecha;
            // La forma de pago influye en el importe del reembolso de la agencia. Si se modifica la forma de pago
            // hay que modificar el importe del reembolso
            FormaPago formaPago = db.FormasPago.Single(f => f.Empresa == pedido.empresa && f.Número == pedido.formaPago);
            cabPedidoVta.Forma_Pago = pedido.formaPago;
            // Ojo, que el CCC va en función de la forma de pago.
            // Mirad cómo lo hace la plantilla e intentar traer aquí la lógica (y la plantilla llame aquí)
            if (formaPago.CCCObligatorio && string.IsNullOrWhiteSpace(pedido.ccc))
            {
                pedido.ccc = cliente.CCC;
            }
            cabPedidoVta.CCC = formaPago.CCCObligatorio ? CccOVacia(pedido.ccc) : null;
            // NestoAPI#926: los plazos guardados, antes de pisarlos, para saber si cambian de verdad
            string plazosPagoGuardados = cabPedidoVta.PlazosPago;
            // Comprobar si los plazos de pago son válidos
            cabPedidoVta.PlazosPago = pedido.plazosPago;
            cabPedidoVta.vtoBuenoPlazosPago = pedido.vistoBuenoPlazosPago;
            cabPedidoVta.Primer_Vencimiento = pedido.primerVencimiento;
            // Mirad en la plantilla cómo juega el contacto cobro
            cabPedidoVta.ContactoCobro = pedido.contactoCobro;

            bool cambiarIvaEnLineas = false;
            if ((cabPedidoVta.IVA == null && pedido.iva != null) ||
                (cabPedidoVta.IVA != null && pedido.iva == null) ||
                (cabPedidoVta.IVA != null && pedido.iva != null &&
                cabPedidoVta.IVA.Trim() != pedido.iva.Trim()))
            {
                cabPedidoVta.IVA = pedido.iva;
                // hay que cambiarlo en todas las líneas pendientes
                // y recalcular el total
                // traer aquí la lógica de las líneas y que la plantilla llame aquí
                cambiarIvaEnLineas = true;
            }

            // Si cambia el periodo de facturación cambia el reembolso de la etiqueta
            cabPedidoVta.Periodo_Facturacion = pedido.periodoFacturacion;

            if (cambiarIvaEnLineas && pedido.iva == null)
            {
                // NestoAPI#200: normalizar el DTO (mismo helper que POST) y reflejarlo en
                // la cabecera para que el correo y la BD muestren los mismos valores.
                Empresa empresaPedido = await db.Empresas
                    .SingleOrDefaultAsync(e => e.Número == pedido.empresa).ConfigureAwait(false);
                NormalizarPedidoSiIvaNull(pedido, empresaPedido);
                pedido.periodoFacturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL;

                cabPedidoVta.CCC = CccOVacia(pedido.ccc);
                cabPedidoVta.Forma_Pago = pedido.formaPago;
                cabPedidoVta.PlazosPago = pedido.plazosPago;
                cabPedidoVta.Periodo_Facturacion = pedido.periodoFacturacion;
            }

            cabPedidoVta.Vendedor = pedido.vendedor;
            cabPedidoVta.Comentarios = pedido.comentarios;
            cabPedidoVta.ComentarioPicking = pedido.comentarioPicking;
            cabPedidoVta.AvisarConImporteAlCogerPicking = pedido.avisarConImporteAlCogerPicking;
            cabPedidoVta.SuPedido = pedido.suPedido;
            cabPedidoVta.Ruta = pedido.ruta;
            cabPedidoVta.Serie = pedido.serie;
            cabPedidoVta.Origen = pedido.origen;
            cabPedidoVta.NoComisiona = pedido.noComisiona;
            // NestoAPI#926 (incidencia 1685): PlazosPago solo va en el SET si cambia, y lo que hacía el disparador con los plazos lo hace aquí
            // la API (ReglaPlazosModoFacturacion). Con los plazos definitivos (NormalizarPedidoSiIvaNull puede cambiarlos).
            DecisionPlazosModoFacturacion decisionPlazos = ReglaPlazosModoFacturacion.Decidir(plazosPagoGuardados, pedido.plazosPago,
                pedido.periodoFacturacion, modoFacturacionInformado, pedido.modoFacturacion.Value, pedido.mantenerJunto, () => PlazosSonDeLaFicha(pedido));
            pedido.modoFacturacion = decisionPlazos.ModoFacturacion;
            pedido.mantenerJunto = decisionPlazos.MantenerJunto;
            // Carlos 15/12/26: si la API cambia el modo, se le dice al usuario (respuesta y correo), solo si cambia respecto a lo guardado
            string mensajeModoCorregido = ReglaPlazosModoFacturacion.MensajeModoCorregido(decisionPlazos, modoFacturacionEfectivoGuardado);
            if (mensajeModoCorregido != null)
            {
                avisos.Add(new AvisoPedidoDTO
                {
                    Tipo = ReglaPlazosModoFacturacion.TIPO_AVISO_MODO_CORREGIDO,
                    Mensaje = mensajeModoCorregido,
                    Datos = new { ModoFacturacion = decisionPlazos.ModoFacturacion, PlazosPago = pedido.plazosPago?.Trim() }
                });
                avisosCorreoModificacion.Add(mensajeModoCorregido);
            }
            // Carlos 15/12/26: «Por entregas» con plazos partidos que la ficha admite desde un importe: se pregunta si el resto que no llegue a
            // ese importe se factura al contado (409 RESTO_AL_CONTADO_SIN_ACEPTAR, nada guardado; solo con AvisaRestoAlContado). Con el modo
            // FINAL (el que deja la regla de los plazos). Interruptor Facturacion.RestoAlContado; apagado o sin tabla, nada.
            ResultadoRestoAlContadoAlGuardar restoAlContado = ServicioDelRestoAlContado().AlGuardar(pedido.empresa, pedido.numero, pedido.cliente,
                pedido.contacto, pedido.contactoCobro, modoFacturacionEfectivoGuardado, plazosPagoGuardados,
                Constantes.Pedidos.ModosFacturacion.Efectivo(decisionPlazos.ModoFacturacion, decisionPlazos.MantenerJunto), pedido.plazosPago,
                cabPedidoVta.NotaEntrega, pedido.AvisaRestoAlContado, pedido.AceptaRestoAlContado, UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario));
            if (restoAlContado?.Aviso != null)
            {
                avisos.Add(restoAlContado.Aviso);
            }
            cabPedidoVta.MantenerJunto = pedido.mantenerJunto;
            cabPedidoVta.ModoFacturacion = pedido.modoFacturacion; // #542: ya normalizado, nunca null aquí
            cabPedidoVta.ServirJunto = pedido.servirJunto;
            cabPedidoVta.ModoServicio = pedido.modoServicio; // #482: ya normalizado, nunca null aquí
            cabPedidoVta.NoCobrarComisionReembolso = pedido.NoCobrarComisionReembolso;

            cabPedidoVta.Usuario = pedido.Usuario;
            cabPedidoVta.Fecha_Modificación = DateTime.Now;

            db.Entry(cabPedidoVta).State = EntityState.Modified;
            GuardadoPlazosModoFacturacion.AplicarAlSet(db, cabPedidoVta, decisionPlazos);

            // Carlos 02/03/17: gestionamos el vendedor por grupo de producto
            GestorComisiones.ActualizarVendedorPedidoGrupoProducto(db, cabPedidoVta, pedido);

            // Si alguno de los tres se cumple, no hace falta comprobarlo
            bool hayLineasNuevas = false;
            if (!cambiarClienteEnLineas && !cambiarContactoEnLineas && !cambiarIvaEnLineas)
            {
                hayLineasNuevas = pedido.Lineas.Where(l => l.id == 0).Any();
            }

            // Sacar diferencias entre el pedido original y el que hemos pasado:
            // - las líneas que la cantidad, o la base imponible sean diferentes hay que actualizarlas enteras
            // - las líneas que directamente no estén, hay que borrarlas
            // Carlos 23/10/25: Guardamos las cantidades y productos originales para luego poder mostrarlas en el correo
            foreach (LineaPedidoVentaDTO lineaPedido in pedido.Lineas.Where(l => l.id != 0))
            {
                var lineaOriginal = cabPedidoVta.LinPedidoVtas.SingleOrDefault(l => l.Nº_Orden == lineaPedido.id);
                if (lineaOriginal != null)
                {
                    lineaPedido.CantidadAnterior = lineaOriginal.Cantidad;
                    lineaPedido.ProductoAnterior = lineaOriginal.Producto;
                    // Issue #237: si la línea no se toca (misma cantidad y precio) y no tiene oferta, no
                    // se re-valida su descuento (una subida de tarifa posterior la bloquearía sin tocarla).
                    lineaPedido.NoRevalidarDescuento = lineaPedido.EsIntactaParaDescuento(
                        lineaOriginal.Cantidad ?? -1, lineaOriginal.Precio ?? -1);
                    // NestoAPI#528: al aceptar un presupuesto sus regalos se validan como nuevos
                    lineaPedido.VieneDePresupuesto = aceptarPresupuesto;
                }
            }

            bool hayAlgunaLineaModificada = false;
            // NestoAPI#722 (Carlos, 28/10/26): aplazar la fecha de una línea con picking se acepta si la agencia aún no lo tiene
            // (se avisa al usuario y a Almacén y el pedido no sale hasta la fecha); si ya está tramitado, se rechaza.
            var lineasAplazadas = new List<Infraestructure.PedidosVenta.Retencion.LineaAplazable>();
            List<Infraestructure.PedidosVenta.Retencion.EnvioDelPedido> enviosDelPedido = null;
            // NestoAPI#722 (06/11/26): el envío que ya tiene la agencia y admite cambiar la fecha en tránsito (CTT): se le cambia
            // justo antes de guardar el pedido, y si la agencia no lo hace, no se guarda.
            int envioACambiarEnAgencia = 0;
            foreach (LinPedidoVta linea in cabPedidoVta.LinPedidoVtas.ToList())
            {
                LineaPedidoVentaDTO lineaEncontrada = pedido.Lineas.SingleOrDefault(l => l.id == linea.Nº_Orden);

                // NestoAPI#303: la decisión sobre líneas protegidas (picking/albarán/factura) vive
                // en GestorPedidosVenta.EvaluarLineaProtegida. Novedad: una línea en albarán o
                // factura que NO viene en el payload se conserva tal cual (la plantilla de
                // Nesto#397 no las carga; su ausencia no es un borrado).
                TratamientoLineaProtegida tratamiento = GestorPedidosVenta.EvaluarLineaProtegida(
                    linea.Picking != 0,
                    linea.Estado,
                    lineaEncontrada != null,
                    lineaEncontrada != null && lineaEncontrada.Cantidad == linea.Cantidad);
                if (tratamiento == TratamientoLineaProtegida.ConservarTalCual)
                {
                    // NestoAPI#508: conservar tal cual NO puede significar tragarse un cambio de fecha
                    // de entrega sin decir nada (pedido 926673: el correo salió con la fecha nueva y la
                    // línea de portes nació en ella, pero las líneas con picking no cambiaron).
                    if (lineaEncontrada != null && GestorPedidosVenta.CambiaFechaEntregaDeLineaConPicking(
                            linea.Picking != 0, linea.Estado, linea.Fecha_Entrega, lineaEncontrada.fechaEntrega))
                    {
                        // NestoAPI#722: antes era «quite el picking primero»; ahora se aplaza o se rechaza según la agencia
                        if (enviosDelPedido == null)
                        {
                            enviosDelPedido = db.EnviosAgencias
                                .Where(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero)
                                .Select(e => new Infraestructure.PedidosVenta.Retencion.EnvioDelPedido { Numero = e.Numero, Estado = e.Estado, Agencia = e.Agencia })
                                .ToList();
                            // Incidencia 1328: qué picking(s) lleva cada envío (sin la tabla o sin filas, sin dato: como antes)
                            await RellenarPickingsEnvios(enviosDelPedido).ConfigureAwait(true);
                        }
                        // Incidencia 1328: solo cuenta el envío que puede llevar ESTA línea (su picking), no cualquiera del pedido
                        if (envioACambiarEnAgencia == 0 && Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.YaLoTieneLaAgencia(
                                enviosDelPedido, new[] { linea.Picking ?? 0 }, out int envioEnAgencia))
                        {
                            // Si la agencia no admite cambiarle la fecha (no es CTT, o su estado no lo deja): 403 PEDIDO_YA_EN_AGENCIA
                            envioACambiarEnAgencia = await Infraestructure.PedidosVenta.Retencion.AplazamientoEnvioEnAgencia.EnvioACambiarOExcepcion(
                                CambioFechaEnvio, pedido.empresa, pedido.numero, envioEnAgencia, lineaEncontrada.fechaEntrega.Date, pedido.Usuario).ConfigureAwait(true);
                        }
                        DateTime fechaNueva = this.gestor.FechaEntregaAjustada(lineaEncontrada.fechaEntrega.Date, pedido.ruta, linea.Almacén, codigoPostalRutaInterna, pedido.empresa, pedido.cliente, pedido.contacto);
                        lineasAplazadas.Add(new Infraestructure.PedidosVenta.Retencion.LineaAplazable
                        {
                            NumeroOrden = linea.Nº_Orden,
                            Producto = linea.Producto?.Trim(),
                            Picking = linea.Picking ?? 0,
                            FechaAnterior = linea.Fecha_Entrega,
                            FechaNueva = fechaNueva
                        });
                        linea.Fecha_Entrega = fechaNueva;
                        hayAlgunaLineaModificada = true;
                    }
                    continue;
                }
                if (tratamiento == TratamientoLineaProtegida.Rechazar)
                {
                    errorPersonalizado("No se puede borrar la línea " + linea.Nº_Orden + " porque ya tiene picking o albarán");
                }

                if (lineaEncontrada == null || (lineaEncontrada.Cantidad == 0 && linea.Cantidad != 0))
                {
                    // Caso 931007: lo añadido que Almacén no mete en el envío de hoy sale hacia un pedido nuevo aunque sea después del corte
                    bool pasaAPedidoNuevo = pedido.LineasQuePasanAPedidoNuevo?.Contains(linea.Nº_Orden) == true;
                    if (linea.Picking != 0 || (algunaLineaTienePicking && !pasaAPedidoNuevo && DateTime.Today < this.gestor.FechaEntregaAjustada(linea.Fecha_Entrega, pedido.ruta, linea.Almacén, codigoPostalRutaInterna, pedido.empresa, pedido.cliente, pedido.contacto)))
                    {
                        errorPersonalizado("No se puede borrar la línea " + linea.Nº_Orden + " porque ya tiene picking");
                    }
                    _ = db.LinPedidoVtas.Remove(linea);
                }
                else
                {
                    bool modificado = false;
                    if (linea.Producto?.Trim() != lineaEncontrada.Producto?.Trim())
                    {
                        Producto producto = db.Productos.Include(f => f.Familia1).Where(p => p.Empresa == pedido.empresa && p.Número == lineaEncontrada.Producto).SingleOrDefault();
                        if (producto.Estado < Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
                        {
                            errorPersonalizado($"El producto {producto.Número} está en un estado nulo ({producto.Estado})");
                        }
                        linea.Producto = producto.Número;
                        // NestoAPI#249: al cambiar el producto, el grupo se resuelve igual que al
                        // crear la línea (productos marcados pueden comisionar por otro grupo según
                        // quién modifica el pedido). NestoAPI#319: y el subgrupo con él (si el grupo
                        // convierte, la línea lleva el subgrupo por defecto del grupo convertido).
                        GestorPedidosVenta.GrupoSubgrupoLinea grupoLinea = this.gestor.ResolverGrupoProducto(producto, pedido.empresa, pedido.cliente, pedido.contacto, pedido.vendedor, pedido.Usuario);
                        linea.Grupo = grupoLinea.Grupo;
                        linea.SubGrupo = grupoLinea.SubGrupo;
                        linea.Familia = producto.Familia;
                        linea.TipoExclusiva = producto.Familia1.TipoExclusiva;
                        linea.PrecioTarifa = producto.PVP;
                        linea.Coste = (decimal)producto.PrecioMedio;
                        modificado = true;
                    }
                    if (linea.Texto?.Trim() != lineaEncontrada.texto?.Trim())
                    {
                        linea.Texto = lineaEncontrada.texto;
                        modificado = true;
                    }
                    if (linea.Precio != lineaEncontrada.PrecioUnitario)
                    {
                        linea.Precio = lineaEncontrada.PrecioUnitario;
                        modificado = true;
                    }
                    if (linea.Cantidad != lineaEncontrada.Cantidad)
                    {
                        linea.Cantidad = (short)lineaEncontrada.Cantidad;
                        // Novedad 1564: lo que se deja a recoger nunca es más que la cantidad (con más, la nota llevaría unidades sin cobrar)
                        linea.Recoger = Infraestructure.PedidosVenta.ReglaRecogerTienda.RecogerTrasCambiarCantidad(linea.Recoger, linea.Cantidad, linea.YaFacturado);
                        modificado = true;
                    }
                    if (linea.DescuentoProducto != lineaEncontrada.DescuentoProducto)
                    {
                        linea.DescuentoProducto = lineaEncontrada.DescuentoProducto;
                        modificado = true;
                    }
                    if (linea.Descuento != lineaEncontrada.DescuentoLinea)
                    {
                        linea.Descuento = lineaEncontrada.DescuentoLinea;
                        modificado = true;
                    }
                    // El DescuentoPP está en la cabecera
                    if (pedido.DescuentoPP != linea.DescuentoPP)
                    {
                        linea.DescuentoPP = pedido.DescuentoPP;
                        modificado = true;
                    }
                    if (linea.Aplicar_Dto != lineaEncontrada.AplicarDescuento)
                    {
                        linea.Aplicar_Dto = lineaEncontrada.AplicarDescuento;
                        modificado = true;
                    }
                    if (linea.Fecha_Entrega != lineaEncontrada.fechaEntrega)
                    {
                        linea.Fecha_Entrega = lineaEncontrada.fechaEntrega;
                        modificado = true;
                    }
                    // Nesto#510: ya validado arriba (cambiaAlmacen) que se puede
                    if (cambiaAlmacen && !string.IsNullOrWhiteSpace(lineaEncontrada.almacen)
                        && !string.Equals(linea.Almacén?.Trim(), lineaEncontrada.almacen.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        linea.Almacén = lineaEncontrada.almacen.Trim();
                        modificado = true;
                    }
                    //if (linea.Grupo != lineaEncontrada.GrupoProducto)
                    //{
                    //    linea.Grupo = lineaEncontrada.GrupoProducto;
                    //    modificado = true;
                    //}
                    //if (linea.SubGrupo != lineaEncontrada.SubgrupoProducto)
                    //{
                    //    linea.SubGrupo = lineaEncontrada.SubgrupoProducto;
                    //    modificado = true;
                    //}

                    if (modificado)
                    {
                        hayAlgunaLineaModificada = true;
                        if (linea.Picking != 0 || (algunaLineaTienePicking && DateTime.Today < this.gestor.FechaEntregaAjustada(linea.Fecha_Entrega, pedido.ruta, linea.Almacén, codigoPostalRutaInterna, pedido.empresa, pedido.cliente, pedido.contacto)))
                        {
                            errorPersonalizado("No se puede modificar la línea " + linea.Nº_Orden.ToString() + " porque ya tiene picking");
                        }
                        this.gestor.CalcularImportesLinea(linea, cabPedidoVta.IVA); // NestoAPI#718: el IVA de la cabecera en este PUT, no el de la BD
                    }
                    //lineaEncontrada.BaseImponible = linea.Base_Imponible;
                    //lineaEncontrada.Total = linea.Total;
                }
            }


            // Caso 931007: las líneas nuevas con su fila, para apuntar sus Nº de orden en la solicitud a Almacén ya guardado el pedido
            var lineasNuevasCreadas = new List<KeyValuePair<LineaPedidoVentaDTO, LinPedidoVta>>();
            // Modificamos las líneas
            if (cambiarClienteEnLineas || cambiarContactoEnLineas || cambiarIvaEnLineas || hayLineasNuevas || aceptarPresupuesto || pasarAPresupuesto)
            {
                foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
                {
                    LinPedidoVta lineaPedido;

                    if (linea.id == 0)
                    {
                        // Caso 931007: lo que impedía insertar (ComprobarSiSePuedenInsertarLineas: picking + fecha de hoy + pasada la hora de
                        // corte) no saltaba nunca tras el corte; ahora lo decide ServicioAmpliacionEnPreparacion.Comprobar al principio.
                        // NestoAPI#503: el estado de una línea nueva lo decide el servidor según la
                        // transición y el estado real del pedido, no lo que traiga el DTO.
                        linea.estado = TransicionPresupuesto.EstadoLineaNueva(transicion, pedidoEsPresupuestoVivoEnBD, linea.estado);
                        lineaPedido = this.gestor.CrearLineaVtaConIvaCabecera(linea, pedido.empresa, pedido.numero, null, cabPedidoVta.IVA);
                        _ = db.LinPedidoVtas.Add(lineaPedido);
                        lineasNuevasCreadas.Add(new KeyValuePair<LineaPedidoVentaDTO, LinPedidoVta>(linea, lineaPedido));
                        //linea.BaseImponible = lineaPedido.Base_Imponible;
                        //linea.Total = lineaPedido.Total;
                        continue;
                    }

                    if (cambiarClienteEnLineas || cambiarContactoEnLineas || cambiarIvaEnLineas)
                    {

                        lineaPedido = db.LinPedidoVtas.SingleOrDefault(l => l.Nº_Orden == linea.id);

                        if (lineaPedido == null || lineaPedido.Número != pedido.numero)
                        {
                            errorPersonalizado("Alguien modificó o eliminó la línea mientras se actualizaba el pedido");
                        }
                        if (cambiarClienteEnLineas)
                        {
                            lineaPedido.Nº_Cliente = pedido.cliente;
                        }
                        if (cambiarContactoEnLineas)
                        {
                            lineaPedido.Contacto = pedido.contacto;
                        }
                        if (cambiarIvaEnLineas)
                        {
                            if (pedido.iva == null)
                            {
                                // Pedidos 929956, 931502, 931561, 931592 (25/11/26): ponía a 0 los importes pero dejaba PorcentajeIVA
                                // (21) y PorcentajeRE: pedido a medias. LA REGLA: sin IVA, todo a 0 (el código de IVA de la línea se queda).
                                Infraestructure.PedidosVenta.ReglaIvaLineasPedido.PonerSinIva(lineaPedido);
                            }
                            else
                            {
                                errorPersonalizado("No se puede poner ese IVA al pedido");
                            }
                        }

                        //linea.BaseImponible = lineaPedido.Base_Imponible;
                        //linea.Total = lineaPedido.Total;

                        db.Entry(lineaPedido).State = EntityState.Modified;
                    }

                    if (aceptarPresupuesto)
                    {
                        lineaPedido = db.LinPedidoVtas.SingleOrDefault(l => l.Nº_Orden == linea.id);
                        // 03/09/26: si la línea ya no está (otro la borró mientras se aceptaba el
                        // presupuesto) esto daba NullReference (500 en ELMAH) en vez del aviso.
                        if (lineaPedido == null || lineaPedido.Número != pedido.numero)
                        {
                            errorPersonalizado("Alguien modificó o eliminó la línea mientras se aceptaba el presupuesto");
                        }
                        lineaPedido.Estado = Constantes.EstadosLineaVenta.EN_CURSO;
                    }

                }

                // NestoAPI#193/#503: pasar a presupuesto afecta a TODAS las líneas que el helper marcó
                // como elegibles (PENDIENTE/EN_CURSO sin picking en BD), vengan o no en el DTO. Antes
                // se aplicaba dentro del bucle del DTO y una elegible que el cliente no mandaba se
                // quedaba en -1 junto a las demás en -3 (presupuestos «a medias»).
                _ = TransicionPresupuesto.AplicarPasoAPresupuesto(cabPedidoVta.LinPedidoVtas, transicion);
            }

            // Carlos 16/02/21: si el reembolso en la etiqueta ha variado, damos error
            if (etiquetaAgencia != null)
            {
                decimal nuevoReembolso = GestorEnviosAgencia.ImporteReembolso(cabPedidoVta, cabPedidoVta.LinPedidoVtas, servicio);
                if (nuevoReembolso != etiquetaAgencia.Reembolso)
                {
                    string mensajeError = string.Format("No se puede modificar el pedido porque ya hay una etiqueta impresa con {0} de reembolso y el nuevo reembolso serían {1}",
                        etiquetaAgencia.Reembolso.ToString("c"), nuevoReembolso.ToString("c"));
                    errorPersonalizado(mensajeError);
                }
            }

            // Carlos 04/01/18: comprobamos que las ofertas del pedido sean todas válidas
            // Carlos 01/12/25: Movemos respuestaValidacion fuera del if para poder pasarla al correo (Issue #48)
            RespuestaValidacion respuestaValidacion = null;
            if (hayAlgunaLineaModificada || hayLineasNuevas || aceptarPresupuesto)
            {
                // Feria online 11/26: con la fecha del pedido GUARDADO (un pedido de la tienda se valida con
                // las ofertas vigentes ese día, VigenciaPedidoTienda).
                respuestaValidacion = GestorPrecios.EsPedidoValidoConFechaDelPedido(pedido, fechaGuardada,
                    VigenciaPedidoTienda.PuedeValidarConDiaDelPedido(usuarioValidacion));

                // Carlos 28/11/25: Permitir omitir validación si (igual que en POST):
                // - Tiene rol Dirección o Almacén (sin importar almacenes), O
                // - Tiene rol Tiendas Y todas las líneas están en su almacén
                bool puedeOmitirValidacion = (grupoPermitidoSinValidacion || grupoTiendasConAlmacenCorrecto)
                    // NestoAPI#501: y, si la denegación exige un permiso propio, tenerlo también.
                    && PuedeSaltarseEstaDenegacion(respuestaValidacion, pedido.empresa, usuarioPermisosValidacionPut);

                if (!pedido.CreadoSinPasarValidacion || !puedeOmitirValidacion)
                {
                    if (!respuestaValidacion.ValidacionSuperada)
                    {
                        throw new PedidoValidacionException(
                            respuestaValidacion.Motivo,
                            respuestaValidacion,
                            pedido);
                    }
                }
            }
            // Carlos 01/12/25: Si el pedido se creó sin pasar validación pero no hubo cambios en las líneas,
            // calculamos la respuesta de validación para incluirla en el correo (Issue #48)
            else if (pedido.CreadoSinPasarValidacion)
            {
                respuestaValidacion = GestorPrecios.EsPedidoValidoConFechaDelPedido(pedido, fechaGuardada,
                    VigenciaPedidoTienda.PuedeValidarConDiaDelPedido(usuarioValidacion));
            }

            bool pedidoTeniaPrepago = cabPedidoVta.Prepagos.Any(p => p.Factura == null);
            bool pedidoQuierePrepago = pedido.Prepagos.Any(p => p.Factura == null);
            string motivoNoAnadirPrepago = MotivoParaNoAnadirPrepago(pedidoTeniaPrepago, pedidoQuierePrepago, etiquetaAgencia?.Reembolso);
            if (motivoNoAnadirPrepago != null)
            {
                return BadRequest(motivoNoAnadirPrepago);
            }
            // Medida 3 de los prepagos (Carlos 01/12/26): un prepago automático (tarjeta, enlace, financiera, canal externo) no cambia de
            // importe, cuenta ni fecha de cobro, ni se quita: es lo que hay en el banco.
            string motivoPrepagoAutomatico = MotivoPrepagoAutomaticoAlModificar(cabPedidoVta, pedido, versionComprobada);
            if (motivoPrepagoAutomatico != null)
            {
                return BadRequest(motivoPrepagoAutomatico);
            }
            // Carlos 04/12/26: la fecha de cobro de un prepago ya facturado tampoco (ya está contabilizada); antes se ignoraba en silencio.
            string motivoPrepagoFacturado = MotivoFechaCobroPrepagoFacturadoAlModificar(cabPedidoVta, pedido);
            if (motivoPrepagoFacturado != null)
            {
                return BadRequest(motivoPrepagoFacturado);
            }
            // Prepagos (Carlos 17/12/26): uno nuevo, o sin facturar al que le cambia la cuenta, no va a una cuenta que no existe o anulada.
            // Lo guardado que no cambia, como siempre; los cobros automáticos se guardan igual (ELMAH). Una consulta, solo si hay qué mirar.
            string motivoCuentaPrepago = ComprobacionCuentasPrepago.Motivo(cabPedidoVta.Empresa, cabPedidoVta.Número, pedido.Prepagos,
                cabPedidoVta.Prepagos.Where(p => p.Factura == null));
            if (motivoCuentaPrepago != null)
            {
                return BadRequest(motivoCuentaPrepago);
            }

            // NestoAPI#860: las fechas de cobro que traen los prepagos se escriben tras guardar (columna fuera del EDMX)
            FechasCobroPrepagosAGuardar fechasCobroPrepagos = new FechasCobroPrepagosAGuardar();
            OrigenesPrepagosAGuardar origenesPrepagos = new OrigenesPrepagosAGuardar();

            // NestoAPI#873 (pedido 929555): los que no trae solo se quitan si el guardado mandó la versión y coincidía
            List<AvisoPedidoDTO> avisosPrepagos = AplicarPrepagosAlModificar(cabPedidoVta, pedido, versionComprobada, fechasCobroPrepagos, origenesPrepagos);
            avisos.AddRange(avisosPrepagos);
            avisosCorreoModificacion.AddRange(avisosPrepagos.Select(a => a.Mensaje));


            // Issue #326: cuadrar efectos antes de guardar y enviar correo
            pedido.CuadrarEfectos();

            // Carlos 21/07/22: guardamos los efectos
            if (pedido.crearEfectosManualmente && pedido.Efectos.Any())
            {
                foreach (var efectoPedido in pedido.Efectos)
                {
                    if (efectoPedido.Id != 0)
                    {
                        EfectoPedidoVenta efectoCabecera = cabPedidoVta.EfectosPedidoVentas.Where(
                            p => p.Id == efectoPedido.Id
                        ).Single();
                        efectoCabecera.FechaVencimiento = efectoPedido.FechaVencimiento;
                        efectoCabecera.Importe = efectoPedido.Importe;
                        efectoCabecera.FormaPago = FormaPagoDelEfecto(efectoPedido.FormaPago, pedido.formaPago);
                        efectoCabecera.CCC = string.IsNullOrWhiteSpace(efectoPedido.Ccc) ? null : efectoPedido.Ccc;
                        efectoCabecera.Usuario = pedido.Usuario;
                        efectoCabecera.FechaModificacion = DateTime.Now;
                    }
                    else
                    {
                        cabPedidoVta.EfectosPedidoVentas.Add(new EfectoPedidoVenta
                        {
                            FechaVencimiento = efectoPedido.FechaVencimiento,
                            Importe = efectoPedido.Importe,
                            FormaPago = FormaPagoDelEfecto(efectoPedido.FormaPago, pedido.formaPago),
                            CCC = string.IsNullOrWhiteSpace(efectoPedido.Ccc) ? null : efectoPedido.Ccc,
                            Usuario = pedido.Usuario
                        });
                    }
                }
                List<EfectoPedidoVenta> efectosBorrar = new List<EfectoPedidoVenta>();
                for (var i = 0; i < cabPedidoVta.EfectosPedidoVentas.Count(); i++)
                {
                    var efectoCabecera = cabPedidoVta.EfectosPedidoVentas.ElementAt(i);
                    if (!pedido.Efectos.Any(e =>
                        e.Id == efectoCabecera.Id
                    ))
                    {
                        efectosBorrar.Add(efectoCabecera);
                    }
                }
                _ = db.EfectosPedidosVentas.RemoveRange(efectosBorrar);
            }
            else
            {
                if (cabPedidoVta.EfectosPedidoVentas.Any())
                {
                    foreach (var efecto in cabPedidoVta.EfectosPedidoVentas.ToList())
                    {
                        _ = db.EfectosPedidosVentas.Remove(efecto);
                    }
                }
            }

            // Gestionar portes automáticos en PUT (si no es Glovo ni canal externo)
            // Canales externos gestionan sus propios portes: si los traen se respetan.
            bool esCanalExternoPut = pedido.Lineas.Any(l => Constantes.FormasVenta.EsCanalExterno(l.formaVenta));
            if (pedido.ruta != Constantes.Pedidos.RUTA_GLOVO && !esCanalExternoPut)
            {
                string codigoPostalPut = "";
                try
                {
                    codigoPostalPut = cliente.CodPostal?.Trim() ?? "";
                }
                catch { }

                // NestoAPI#211: con servir junto toda la base cuenta (una entrega); sin servir junto se
                // excluyen las líneas sobre pedido (EstadoProducto != 0 sin stock en el almacén).
                // NestoAPI#299: EstadoProducto no viene del cliente; se rellena de la ficha del producto.
                this.gestor.RellenarEstadoProducto(pedido);
                decimal baseImponibleProductosPut = GestorPortes.CalcularBaseImponibleProductos(pedido.Lineas, Constantes.Pedidos.ModosServicio.EsEntregaUnica(Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto)), new GestorStocks());
                bool anadirPortesPut = DebeAnadirPortes(UsuarioPuedeSuprimirPortes(), pedido.AnadirPortes, pedido.Lineas.FirstOrDefault()?.almacen?.Trim());
                // Sugerencia 1340: en modo 6, el mínimo sobre lo que viaja junto y los portes una sola vez
                baseImponibleProductosPut = BasePortesConLoPendiente(pedido, baseImponibleProductosPut, ref anadirPortesPut);
                var inputPortesPut = GestorPortes.ConstruirInput(pedido, codigoPostalPut, baseImponibleProductosPut, anadirPortesPut);
                var resultadoPortesPut = GestorPortes.CalcularPortes(inputPortesPut);
                // Pedido 932043 (Carlos 30/11/26): unos portes NUEVOS que manda quien no puede suprimirlos no valen menos que los que
                // calcula la API (si el pedido los lleva).
                if (protegerImportePortesPut)
                {
                    foreach (var nueva in lineasNuevasCreadas.Where(n => GestorPortes.AplicarImportePortesDeLaApi(n.Key, resultadoPortesPut)))
                    {
                        GestorPortes.CopiarImporteALinea(nueva.Key, nueva.Value);
                        this.gestor.CalcularImportesLinea(nueva.Value, cabPedidoVta.IVA);
                    }
                }

                // Verificar si ya tiene línea de portes en BD (excluyendo reembolso, cuya cuenta
                // también empieza por 624). NestoAPI#509: el predicado cuenta también las líneas en
                // PRESUPUESTO (-3); antes solo PENDIENTE..EN_CURSO y cada guardado de un presupuesto
                // añadía otra línea de portes.
                // Pedido 932043 (30/11/26): sin contar la que el bucle de líneas acaba de borrar (llegó vaciada o no llegó). Así un
                // vendedor no deja el pedido sin portes al borrarlos o vaciarlos: si corresponden, se reponen (AnadirPortes solo lo
                // puede desmarcar quien puede suprimirlos, DebeAnadirPortes).
                bool yaLlevaPortesBD = GestorPortes.LlevaPortesVivos(cabPedidoVta.LinPedidoVtas, l => db.Entry(l).State == EntityState.Deleted);

                // NestoAPI#277: vendedor de las líneas de cuenta contable (portes/reembolso) = predominante por grupo.
                string vendedorContablePut = this.gestor.CalcularVendedorCuentaContable(pedido);
                LinPedidoVta linPedidoPortesNuevaPut = null;
                // Añadir portes si no los tiene y los necesita
                if (resultadoPortesPut.ImportePortes > 0 && !resultadoPortesPut.PortesGratis && !yaLlevaPortesBD)
                {
                    var lineaPortesPut = GestorPortes.CrearLineaPortesPut(resultadoPortesPut, pedido.Lineas, cabPedidoVta.LinPedidoVtas, pedido.iva);
                    if (lineaPortesPut != null)
                    {
                        var linPedidoPortes = this.gestor.CrearLineaVtaConIvaCabecera(lineaPortesPut, pedido.empresa, pedido.numero, vendedorContablePut, cabPedidoVta.IVA);
                        linPedidoPortesNuevaPut = linPedidoPortes;
                        _ = db.LinPedidoVtas.Add(linPedidoPortes);
                        pedido.Lineas.Add(lineaPortesPut);
                    }
                }
                // Quitar portes si ya no los necesita. Se excluyen las líneas cuyo texto
                // contiene "reembolso" porque la cuenta de comisión reembolso también
                // empieza por 624 (issue #159).
                else if ((resultadoPortesPut.PortesGratis || resultadoPortesPut.ImportePortes == 0) && yaLlevaPortesBD)
                {
                    var lineaPortesBD = cabPedidoVta.LinPedidoVtas.FirstOrDefault(l =>
                        GestorPortes.EsLineaPortesViva(l) && l.Picking == 0 && db.Entry(l).State != EntityState.Deleted);
                    if (lineaPortesBD != null)
                    {
                        _ = db.LinPedidoVtas.Remove(lineaPortesBD);
                        var lineaPortesDTO = pedido.Lineas.FirstOrDefault(l =>
                            l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                            l.Producto != null &&
                            l.Producto.Trim().StartsWith("624") &&
                            !(l.texto != null && l.texto.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0) &&
                            !Infraestructure.Club.ReglaCondonacionPortesClub.EsLineaCondonacion(l));
                        if (lineaPortesDTO != null)
                        {
                            pedido.Lineas.Remove(lineaPortesDTO);
                        }
                    }
                }

                // NestoAPI#918 corte 2 (Carlos 11/12/26): la condonación del club sigue a los portes que han quedado (se pone, se quita o se
                // rehace; la que está en un picking no se toca). Apagada salvo Club.Activo, Club.FechaVigor y Club.CondonacionPortes.
                var lineasVivasCondonacion = cabPedidoVta.LinPedidoVtas.Where(l => db.Entry(l).State != EntityState.Deleted).ToList();
                if (linPedidoPortesNuevaPut != null && !lineasVivasCondonacion.Contains(linPedidoPortesNuevaPut))
                {
                    lineasVivasCondonacion.Add(linPedidoPortesNuevaPut);
                }
                // Carlos 11/12/26: la condonación la pueden QUITAR Almacén y Compras (los que cambian el importe de los portes). Si la han
                // quitado en este PUT no se repone y queda el rastro; con ese rastro, tampoco se repone a nadie después.
                var condonacionesQuitadasPut = cabPedidoVta.LinPedidoVtas.Where(l => db.Entry(l).State == EntityState.Deleted
                    && Infraestructure.Club.ReglaCondonacionPortesClub.EsLineaCondonacion(l)).ToList();
                bool condonacionQuitadaPorQuienPuede = condonacionesQuitadasPut.Any() && UsuarioPuedeSuprimirPortes();
                var planCondonacionClub = Infraestructure.Club.CondonacionPortesClub.PlanPedidoModificado(pedido.empresa, pedido.cliente, codigoPostalPut,
                    pedido.ruta, cabPedidoVta.Fecha ?? pedido.fecha, lineasVivasCondonacion, condonacionQuitadaPorQuienPuede,
                    () => Infraestructure.Club.CondonacionPortesClub.QuitadaAProposito(db, pedido.empresa, pedido.numero));
                if (planCondonacionClub != null)
                {
                    if (planCondonacionClub.ApuntarRastroQuitada)
                    {
                        _ = db.Modificaciones.Add(Infraestructure.Club.CondonacionPortesClub.RastroQuitada(pedido.empresa, pedido.numero, pedido.Usuario,
                            condonacionesQuitadasPut));
                    }
                    foreach (LinPedidoVta quitar in planCondonacionClub.Quitar)
                    {
                        _ = db.LinPedidoVtas.Remove(quitar);
                        foreach (LineaPedidoVentaDTO dtoQuitar in pedido.Lineas.Where(l => l.id != 0 && l.id == quitar.Nº_Orden).ToList())
                        {
                            _ = pedido.Lineas.Remove(dtoQuitar);
                        }
                    }
                    if (planCondonacionClub.Anadir != null)
                    {
                        var linCondonacion = this.gestor.CrearLineaVtaConIvaCabecera(planCondonacionClub.Anadir, pedido.empresa, pedido.numero, vendedorContablePut, cabPedidoVta.IVA);
                        _ = db.LinPedidoVtas.Add(linCondonacion);
                        pedido.Lineas.Add(planCondonacionClub.Anadir);
                    }
                }

                // Gestionar comisión reembolso (solo si INCREMENTO_REEMBOLSO > 0)
                if (Constantes.Portes.INCREMENTO_REEMBOLSO > 0)
                {
                    bool yaLlevaReembolsoBD = cabPedidoVta.LinPedidoVtas.Any(GestorPortes.EsComisionReembolsoViva);

                    if (resultadoPortesPut.EsContraReembolso && resultadoPortesPut.ComisionReembolso > 0 && !yaLlevaReembolsoBD)
                    {
                        // NestoAPI#580: de una línea que aún queda por servir, nunca de una ya en albarán.
                        var lineaRefReemb = GestorPortes.LineaReferenciaCuentaContable(pedido.Lineas);
                        if (lineaRefReemb != null)
                        {
                            var lineaReembolso = new LineaPedidoVentaDTO
                            {
                                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                                almacen = lineaRefReemb.almacen,
                                Producto = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL,
                                Cantidad = 1,
                                delegacion = lineaRefReemb.delegacion,
                                formaVenta = lineaRefReemb.formaVenta,
                                estado = lineaRefReemb.estado,
                                texto = "Comisión contra reembolso",
                                PrecioUnitario = resultadoPortesPut.ComisionReembolso,
                                iva = pedido.iva,
                                vistoBueno = true,
                                usuario = lineaRefReemb.usuario,
                                // NestoAPI#508: misma regla que la línea de portes.
                                fechaEntrega = GestorPortes.FechaEntregaLineaCuentaContable(cabPedidoVta.LinPedidoVtas, lineaRefReemb.fechaEntrega)
                            };
                            var linPedidoReemb = this.gestor.CrearLineaVtaConIvaCabecera(lineaReembolso, pedido.empresa, pedido.numero, vendedorContablePut, cabPedidoVta.IVA);
                            _ = db.LinPedidoVtas.Add(linPedidoReemb);
                            pedido.Lineas.Add(lineaReembolso);
                        }
                    }
                    else if ((!resultadoPortesPut.EsContraReembolso || resultadoPortesPut.ComisionReembolso == 0) && yaLlevaReembolsoBD)
                    {
                        var lineaReembBD = cabPedidoVta.LinPedidoVtas.First(GestorPortes.EsComisionReembolsoViva);

                        // NestoAPI#335 (evolución del canario de #194): si la línea está reservada
                        // por picking se desreserva y se borra igualmente. Es una CUENTA CONTABLE:
                        // no hay nada físico preparado en el almacén, así que quitarla no afecta a
                        // su trabajo. El canario saltó 2 veces (920278, 922604) y en ambas la línea
                        // acabó borrada A MANO tras liberar el picking; el día que nadie se fijara,
                        // el cliente pagaba una comisión que ya no procede. Se deja traza
                        // informativa para vigilar la frecuencia (vía ElmahHelper: este PUT corre
                        // dentro del TransactionScope de UnirPedidos y un log directo se alistaría
                        // en la transacción, lección de #182).
                        int pickingLiberado = lineaReembBD.Picking ?? 0;
                        if (pickingLiberado != 0)
                        {
                            lineaReembBD.Picking = 0;
                            ElmahHelper.Log(new Exception(
                                $"[Comisión reembolso con picking] Pedido {pedido.empresa}/{pedido.numero}: " +
                                $"la cabecera deja de ser contra reembolso (FormaPago={pedido.formaPago?.Trim()}, " +
                                $"Plazos={pedido.plazosPago?.Trim()}, NoCobrarComisionReembolso={pedido.NoCobrarComisionReembolso}) " +
                                $"y la línea de comisión Nº_Orden={lineaReembBD.Nº_Orden} estaba reservada " +
                                $"(Picking={pickingLiberado}): se desreserva y se borra en este guardado (#335)."));
                        }
                        _ = db.LinPedidoVtas.Remove(lineaReembBD);

                        // NestoAPI#335 (feedback Carlos 21/07): si el pedido ya tiene envío de
                        // agencia con reembolso, quitar la comisión cambia el importe que la
                        // agencia debe cobrar. NO se modifica automáticamente (el usuario puede
                        // haberlo fijado a mano, p. ej. descontando un pago a cuenta o un abono):
                        // se avisa destacado en el correo de modificación y en ELMAH para que lo
                        // ajusten con criterio (si procede, restando la comisión, no recalculando).
                        decimal importeComisionQuitada = lineaReembBD.Total;
                        var enviosVivosConReembolso = db.EnviosAgencias.Where(e =>
                            e.Empresa == pedido.empresa && e.Pedido == pedido.numero &&
                            e.Estado >= Constantes.Agencias.ESTADO_PENDIENTE &&
                            e.Estado < Constantes.Agencias.ESTADO_ENTREGADO &&
                            e.Reembolso > 0).ToList();
                        foreach (var envioReembolso in enviosVivosConReembolso)
                        {
                            // Un envío ya TRAMITADO no se puede ajustar: la agencia ya tiene el
                            // importe y es lo que va a cobrar (Carlos 21/07/26). Ahí lo que
                            // procede es abonar la comisión después.
                            bool ajustable = envioReembolso.Estado < Constantes.Agencias.ESTADO_TRAMITADO;
                            string aviso = $"Se ha quitado la comisión contra reembolso " +
                                $"({importeComisionQuitada:N2} €) del pedido, pero el envío {envioReembolso.Numero} " +
                                $"de la agencia {envioReembolso.Agencia} sigue con un reembolso de " +
                                $"{envioReembolso.Reembolso:N2} €. " +
                                (ajustable
                                    ? "NO se ha modificado automáticamente: revisa si hay que restarle la comisión."
                                    : "El envío ya está TRAMITADO: la agencia cobrará ese importe y no se puede " +
                                      "ajustar; en todo caso, abona la comisión posteriormente.");
                            avisosCorreoModificacion.Add(aviso);
                            avisos.Add(new AvisoPedidoDTO
                            {
                                Tipo = "ReembolsoEnvioSinAjustar",
                                Mensaje = aviso,
                                Datos = new
                                {
                                    Envio = envioReembolso.Numero,
                                    Reembolso = envioReembolso.Reembolso,
                                    ComisionQuitada = importeComisionQuitada,
                                    Ajustable = ajustable
                                }
                            });
                            ElmahHelper.Log(new Exception(
                                $"[Comisión reembolso quitada con envío vivo] Pedido {pedido.empresa}/{pedido.numero}: {aviso}"));
                        }

                        // Espejo del DTO (mismo patrón que la línea de portes arriba): el correo
                        // de modificación lee de pedido.Lineas, así que si la línea ya no debe
                        // estar en BD también hay que quitarla del DTO para que el correo no la
                        // siga mostrando.
                        var lineaReembDTO = pedido.Lineas.FirstOrDefault(l =>
                            l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                            l.Producto != null &&
                            l.Producto.Trim() == Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL &&
                            l.texto != null &&
                            l.texto.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (lineaReembDTO != null)
                        {
                            pedido.Lineas.Remove(lineaReembDTO);
                        }
                    }
                }
            }

            // NestoAPI#503: guardia final. Pase lo que pase arriba, entre las líneas editables del pedido
            // (activas y sin picking) no puede quedar PRESUPUESTO junto a PENDIENTE/EN_CURSO. Se mira el
            // ChangeTracker para incluir las líneas añadidas en este PUT y excluir las borradas.
            // ¡Solo ANTES del guardado! ChangeTracker.Entries() toma la foto de las entradas al llamarlo (aquí) y la consulta perezosa
            // la vuelve a recorrer en cada uso: tras el SaveChanges las entradas borradas quedan desprendidas y leerlas lanza «The object
            // is in a detached state» (ELMAH 30/11/26, unir pedidos). Después del guardado, las líneas salen de cabPedidoVta.LinPedidoVtas.
            var lineasVivasTrasElPut = db.ChangeTracker.Entries<LinPedidoVta>()
                .Where(e => e.State != EntityState.Deleted && e.State != EntityState.Detached)
                .Select(e => e.Entity)
                .Where(l => l.Número == pedido.numero && (l.Empresa ?? string.Empty).Trim() == (pedido.empresa ?? string.Empty).Trim());
            if (TransicionPresupuesto.HayMezclaPresupuesto(lineasVivasTrasElPut))
            {
                errorPersonalizado("No se pueden mezclar pedidos con presupuestos: el guardado dejaría líneas en presupuesto junto a líneas pendientes");
            }
            // NestoAPI#538: guardia final sobre lo que queda de verdad (portes repuestos o quitados incluidos). Aquí ya no se borra: el 409.
            if (ReglaPedidoSinLineas.SeQuedaSinLineas(lineasAntesSinLineas, lineasVivasTrasElPut.Select(LineaPedidoSinLineas.De).ToList(),
                cabPedidoVta.NotaEntrega, pedido.PermitirQuedarSinLineas))
            {
                string causas = await ServicioBorrar().CausasNoSePuedeBorrar(pedido.empresa, pedido.numero).ConfigureAwait(true);
                throw ReglaPedidoSinLineas.Error(pedido.empresa, pedido.numero, causas);
            }

            // NestoAPI#593 (c4): el cheque regalo es regla dura (no se la salta nadie, tampoco al borrar líneas o cambiar
            // de cliente). Se mira sobre las líneas que quedan de verdad en el pedido, también las ya servidas.
            Infraestructure.ChequesRegalo.PlanCanjeChequeRegalo planChequeRegalo = await ServicioCanje.Comprobar(
                pedido.empresa, pedido.numero, pedido.cliente, lineasVivasTrasElPut.ToList(), pedido.iva,
                l => this.gestor.CalcularImportesLinea(l, pedido.iva), pedido.Usuario, pedidoNuevo: false,
                momentoCanje: MomentoCanjeChequeRegalo(pedido)).ConfigureAwait(true);
            // Sugerencia 462: un pedido que solo lleva cursos va en CV o no se puede facturar. Después del cheque, que en un
            // pedido de solo cursos pasa a grupo CUR (Novedades 1166) y si no, lo dejaría en NV.
            cabPedidoVta.Serie = SerieSegunLineas.Resolver(cabPedidoVta.Serie, cabPedidoVta.Empresa, lineasVivasTrasElPut);
            pedido.serie = cabPedidoVta.Serie;
            // NestoAPI#613: el cupón, igual: regla dura sobre las líneas que quedan (también al quitarlo o cambiar de cliente).
            Infraestructure.Cupones.PlanCanjeCupon planCupon = await ServicioCupones.Comprobar(
                pedido.empresa, pedido.numero, pedido.cliente, lineasVivasTrasElPut.ToList(), pedido.iva,
                l => this.gestor.CalcularImportesLinea(l, pedido.iva), pedido.Usuario, pedidoNuevo: false,
                teniaLineaCupon: TieneOTeniaLineaCupon(pedido.empresa, pedido.numero)).ConfigureAwait(true);

            // NestoAPI#900: el cupón o cheque añadido a un pedido con picking vivo toma ese picking si llega a su mínimo (sale en el
            // mismo albarán y factura). Después de las reglas duras del cheque y del cupón; nunca rompe el guardado.
            if (lineasNuevasCreadas.Count > 0)
            {
                enviosDelPedido = await PonerPickingADescuentoAnadido(pedido, cabPedidoVta, lineasVivasTrasElPut.ToList(),
                    lineasNuevasCreadas.Select(k => k.Value).ToList(), etiquetaAgencia != null, planCupon, enviosDelPedido).ConfigureAwait(true);
            }

            // Validación: verificar que ninguna línea tenga TipoLinea NULL
            var lineasConTipoNull = cabPedidoVta.LinPedidoVtas
                .Where(l => l.TipoLinea == null
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                    && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .ToList();
            if (lineasConTipoNull.Any())
            {
                var errores = string.Join(", ", lineasConTipoNull.Select(l => $"línea {l.Nº_Orden}"));
                throw new InvalidOperationException(
                    $"No se puede modificar el pedido {pedido.numero} porque tiene {lineasConTipoNull.Count} línea(s) con tipo de línea en blanco (NULL). " +
                    $"Esto indica un error en la creación de las líneas. Líneas afectadas: {errores}");
            }

            // NestoAPI#360: guard del invariante estado<->Nº factura (constraint CK_LinPedidoVta_1):
            // una línea en estado FACTURA (4) DEBE tener Nº factura, y una que no está facturada NO
            // puede tenerlo. Sin esto, la incoherencia reventaba con el texto SQL crudo de la
            // constraint (poco accionable). Condición EXACTA (== null / != null) para no ser más
            // estricto que la BD (unos espacios no son NULL). Anticiparlo da un mensaje claro con
            // las líneas afectadas.
            var lineasFacturaIncoherente = cabPedidoVta.LinPedidoVtas
                .Where(l => (l.Estado == Constantes.EstadosLineaVenta.FACTURA && l.Nº_Factura == null)
                         || (l.Estado != Constantes.EstadosLineaVenta.FACTURA && l.Nº_Factura != null))
                .ToList();
            if (lineasFacturaIncoherente.Any())
            {
                var detalle = string.Join(", ", lineasFacturaIncoherente.Select(l =>
                    $"línea {l.Nº_Orden} (estado {l.Estado}, factura '{l.Nº_Factura?.Trim()}')"));
                throw new InvalidOperationException(
                    $"No se puede guardar el pedido {pedido.numero}: hay líneas con estado y Nº de factura incoherentes " +
                    "(una línea facturada debe llevar Nº factura y una no facturada no puede llevarlo). " +
                    $"Líneas afectadas: {detalle}. Indica un error al crear/modificar las líneas (CK_LinPedidoVta_1).");
            }

            // Pedido 931479 (25/11/26): UNA verdad para el IVA de las líneas, la cabecera tal como se guarda. Sin IVA, ninguna línea
            // viva (-1..1) se queda con IVA, venga de donde venga (líneas de antes, nuevas, partidas, portes…).
            AplicarIvaCabeceraAlGuardar(cabPedidoVta.IVA, lineasVivasTrasElPut.ToList(), pedido.empresa, pedido.numero, "PUT", pedido.Usuario);
            // Incidencia 1460: el rastro de las muestras quitadas, en el mismo guardado que el pedido
            AnotarMuestrasQuitadasTienda(muestrasQuitadasTienda, pedido.empresa, pedido.numero, pedido.Usuario);

            // Carlos 22/12/26 (pedido 933660): si el cambio baja el total y lo ya cobrado pasa a superarlo, se pregunta (409 COBRO_SUPERA_TOTAL,
            // nada guardado; solo con AvisaCobroSuperaTotal). Confirmado: rastro en este mismo guardado y campana a Administración después.
            // Con las líneas y los prepagos tal como se van a guardar (cupón, portes e IVA incluidos) y antes de tocar la agencia.
            ResultadoCobroSuperaTotal cobroSuperaTotal = ServicioDelCobroSuperaTotal().Comprobar(pedido, totalAnteriorCobro,
                ReglaCobroSuperaTotal.TotalSinFacturar(lineasVivasTrasElPut.ToList()), PrepagosSinFacturarTrasElPut(cabPedidoVta));
            if (cobroSuperaTotal != null)
            {
                _ = db.Modificaciones.Add(ReglaCobroSuperaTotal.Rastro(pedido.empresa, pedido.numero, pedido.cliente, cobroSuperaTotal,
                    UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario)));
            }

            // NestoAPI#722: la fecha nueva en la agencia (la misma lógica que POST api/EnviosAgencias/{id}/FechaEntrega), lo último
            // antes de guardar: si la agencia la rechaza o no responde, el pedido no se guarda.
            ResultadoCambioFechaEnAgencia fechaCambiadaEnAgencia = null;
            if (envioACambiarEnAgencia > 0 && lineasAplazadas.Count > 0)
            {
                DateTime fechaEnAgencia = lineasAplazadas.Max(l => l.FechaNueva.Date);
                ResultadoCambioFechaEnAgencia cambio = await CambioFechaEnvio.CambiarFecha(envioACambiarEnAgencia, fechaEnAgencia).ConfigureAwait(true);
                if (cambio == null || !cambio.Hecho)
                {
                    throw Infraestructure.PedidosVenta.Retencion.AplazamientoEnvioEnAgencia.ExcepcionAgenciaNoLoHace(pedido.empresa, pedido.numero,
                        cambio ?? new ResultadoCambioFechaEnAgencia { Envio = envioACambiarEnAgencia, Fecha = fechaEnAgencia }, pedido.Usuario);
                }
                fechaCambiadaEnAgencia = cambio;
            }

            // NestoAPI#831: el envío del reparto propio ya etiquetado no se anula: pasa al día de reparto nuevo (se guarda con el pedido)
            if (lineasAplazadas.Count > 0 && enviosDelPedido != null)
            {
                // Incidencia 1328: solo los que pueden llevar las líneas aplazadas (sin dato, todos, como antes)
                List<int> repartoPropio = Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.EnviosRepartoPropioAfectados(
                    enviosDelPedido, lineasAplazadas.Select(l => l.Picking));
                if (repartoPropio.Count > 0)
                {
                    List<EnviosAgencia> aMover = await db.EnviosAgencias.Where(e => repartoPropio.Contains(e.Numero)).ToListAsync().ConfigureAwait(true);
                    _ = Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.MoverFechaReparto(aMover,
                        lineasAplazadas.Max(l => l.FechaNueva.Date), DateTime.Today);
                }
            }

            try
            {
                // NestoAPI#926: con plazos que pasan a ser de la ficha y «al completar», el modo se reescribe en la misma transacción
                PasoTrasGuardarPedido trasGuardar = GuardadoPlazosModoFacturacion.TrasGuardar(db, pedido.empresa, pedido.numero, decisionPlazos);
                await GuardarConChequeRegalo(planChequeRegalo, planCupon,
                    cambioEntregaNota == null ? trasGuardar : cambioEntregaNota.AlGuardar(pedido.numero, trasGuardar)).ConfigureAwait(true);
            }
            catch (NestoBusinessException)
            {
                throw; // NestoAPI#593: el cheque lo ha cogido otro pedido a la vez (400 con su código)
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!CabPedidoVtaExists(pedido.empresa, pedido.numero))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }
            catch (Exception e)
            {
                // 28/09/26: el HttpResponseException de abajo no pasa por el GlobalExceptionFilter, así que un
                // fallo al guardar la modificación (p. ej. vendedor NULL de Alfredo) no llegaba a ELMAH.
                LoguearPedidoEnElmah(pedido, e, "Exception al modificar pedido");
                if (fechaCambiadaEnAgencia != null)
                {
                    ElmahHelper.Log(new Exception($"[Aplazar con envío en la agencia #722] Pedido {pedido.numero}: la agencia YA ha cambiado la fecha del envío " +
                        $"{fechaCambiadaEnAgencia.Envio} al {fechaCambiadaEnAgencia.Fecha:dd/MM/yyyy}, pero el pedido no se ha guardado.", e));
                }
                string message = e.Message;
                Exception recorremosExcepcion = e;
                while (recorremosExcepcion.InnerException != null)
                {
                    message = recorremosExcepcion.Message + ". " + recorremosExcepcion.InnerException.Message;
                    recorremosExcepcion = recorremosExcepcion.InnerException;
                }
                // Que el usuario vea también qué campo no pasa la validación.
                string detalleValidacion = DetalleValidacion(e);
                if (detalleValidacion != null)
                {
                    message += Environment.NewLine + detalleValidacion;
                }
                // NestoAPI#323: PutPedidoVenta también se invoca INTERNAMENTE (UnirPedidos →
                // PersistirUnion instancia el controller a mano, sin Request). Aquí Request es null
                // y el CreateErrorResponse explotaba con "ArgumentNullException: request",
                // ENTERRANDO el mensaje real del fallo de SaveChanges (incidente 19/07/26).
                if (Request == null)
                {
                    throw new Exception(message, e);
                }
                throw new HttpResponseException(Request.CreateErrorResponse(HttpStatusCode.NotAcceptable, message));
            }

            // NestoAPI#926: red de seguridad, el modo que ha quedado en la BD es el que se quiso guardar (aviso y ELMAH si no). Nunca lanza.
            AvisoPedidoDTO avisoModoNoGuardado = await ComprobacionModoFacturacionGuardado.Comprobar(db, pedido.empresa, pedido.numero,
                decisionPlazos.ModoFacturacion, pedido.plazosPago, pedido.Usuario).ConfigureAwait(true);
            if (avisoModoNoGuardado != null)
            {
                avisos.Add(avisoModoNoGuardado);
                avisosCorreoModificacion.Add(avisoModoNoGuardado.Mensaje);
            }
            if (cambioEntregaNota != null)
            {
                avisos.Add(cambioEntregaNota.Aviso);
                avisosCorreoModificacion.Add(cambioEntregaNota.Aviso.Mensaje);
            }
            // Carlos 15/12/26: la aceptación del resto al contado, con su usuario y fecha, ya guardado el pedido. Nunca lanza.
            AvisoPedidoDTO avisoRestoAlContado = ServicioDelRestoAlContado().GuardarAceptacion(restoAlContado, pedido.numero);
            if (avisoRestoAlContado != null)
            {
                avisos.Add(avisoRestoAlContado);
                avisosCorreoModificacion.Add(avisoRestoAlContado.Mensaje);
            }
            // Carlos 22/12/26: guardado sabiendo que sobra lo cobrado: se dice en la respuesta y en el correo, y campana a Administración por Hangfire
            if (cobroSuperaTotal != null)
            {
                string textoCobroSuperaTotal = ReglaCobroSuperaTotal.TextoGuardado(pedido.numero, cobroSuperaTotal);
                avisos.Add(new AvisoPedidoDTO
                {
                    Tipo = ReglaCobroSuperaTotal.TIPO_AVISO,
                    Mensaje = textoCobroSuperaTotal,
                    Datos = new { cobroSuperaTotal.Cobrado, cobroSuperaTotal.TotalNuevo, cobroSuperaTotal.Sobra }
                });
                avisosCorreoModificacion.Add(textoCobroSuperaTotal);
                ServicioCobroSuperaTotal.ProgramarAviso(ReglaCobroSuperaTotal.Aviso(pedido.empresa, pedido.numero, pedido.cliente, pedido.contacto,
                    cliente?.Nombre, cobroSuperaTotal, UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario)), EncoladorAvisoCobroSuperaTotal);
            }
            // NestoAPI#688: la casilla «¿Servir lo pendiente en cuanto haya stock?» (columna fuera del EDMX). Nunca lanza.
            GuardarServirPendiente(pedido, servirPendienteAGuardar);
            // NestoAPI#860: la fecha real del cobro de los prepagos (columna fuera del EDMX). Nunca lanza.
            GuardarFechasCobroPrepagos(pedido.numero, fechasCobroPrepagos);
            // Medida 3 de los prepagos: el origen de los nuevos (columna fuera del EDMX), después de la fecha. Nunca lanza.
            GuardarOrigenesPrepagos(pedido.numero, origenesPrepagos);
            // Incidencia 1796: pedido de cursos cobrado con prepagos: sus inscripciones quedan pagadas ahora. Nunca lanza.
            await ComprobarPrepagosPedidoCursos(pedido).ConfigureAwait(true);
            // NestoAPI#891 (en sombra): el abono de lo que el cliente no ha comprado, solo a ELMAH. Nunca lanza.
            await ApuntarSombraAbonoSoloLoComprado(pedido).ConfigureAwait(true);
            // Caso 931007: ya guardado, la pregunta urgente a Almacén (PedirAlmacen) o el aviso de lo añadido a un pedido que hoy no sale. Nunca lanza.
            AvisoPedidoDTO avisoAmpliacion = await ServicioAmpliacionEnPreparacion.DespuesDeGuardar(pedido, ampliacion, lineasNuevasCreadas, cliente?.Nombre)
                .ConfigureAwait(true);
            if (avisoAmpliacion != null)
            {
                avisos.Add(avisoAmpliacion);
                avisosCorreoModificacion.Add(avisoAmpliacion.Mensaje);
            }
            // NestoAPI#732: confirmado, las inscripciones que se han quedado sin justificante se anulan (y se avisa a la tienda)
            List<Infraestructure.Eventos.InscripcionAfectadaPedidoDTO> inscripcionesAnuladas = await AnularInscripcionesSinFallar(
                inscripcionesSinJustificante, pedido.numero, borrarPedido: false, UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario));
            if (inscripcionesAnuladas.Any())
            {
                avisos.Add(new AvisoPedidoDTO
                {
                    Tipo = Infraestructure.Eventos.ReglasProductosRequeridosEvento.TIPO_AVISO_ANULADAS,
                    Mensaje = inscripcionesAnuladas.Count == 1
                        ? $"Se ha anulado la inscripción de {inscripcionesAnuladas[0].Cliente} a «{inscripcionesAnuladas[0].Evento}» y se ha avisado a la tienda."
                        : $"Se han anulado {inscripcionesAnuladas.Count} inscripciones a eventos y se ha avisado a la tienda.",
                    Datos = new { Inscripciones = inscripcionesAnuladas }
                });
            }
            // NestoAPI#722: la agencia ya tenía el envío y le ha cambiado la fecha: aviso al usuario (el almacén ya no lo tiene).
            if (fechaCambiadaEnAgencia != null)
            {
                avisos.Add(new AvisoPedidoDTO
                {
                    Tipo = Infraestructure.PedidosVenta.Retencion.AplazamientoEnvioEnAgencia.TIPO_AVISO_CAMBIADA_EN_AGENCIA,
                    Mensaje = Infraestructure.PedidosVenta.Retencion.AplazamientoEnvioEnAgencia.MensajeCambiadaEnAgencia(fechaCambiadaEnAgencia),
                    Datos = new
                    {
                        fechaCambiadaEnAgencia.Envio,
                        Agencia = fechaCambiadaEnAgencia.NombreAgencia,
                        FechaNueva = fechaCambiadaEnAgencia.Fecha.ToString("yyyy-MM-dd")
                    }
                });
            }
            // NestoAPI#722: líneas con picking aplazadas: aviso al usuario y campana a Almacén (best-effort, ya está guardado).
            if (lineasAplazadas.Count > 0)
            {
                Infraestructure.PedidosVenta.Retencion.ResultadoAplazamiento aplazamiento = Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking
                    .Evaluar(pedido.numero, lineasAplazadas, enviosDelPedido, DateTime.Today);
                if (aplazamiento.Decision == Infraestructure.PedidosVenta.Retencion.DecisionAplazamiento.Aplazar)
                {
                    avisos.Add(new AvisoPedidoDTO
                    {
                        Tipo = Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.TIPO_AVISO,
                        Mensaje = aplazamiento.Mensaje,
                        Datos = new { aplazamiento.Pickings, aplazamiento.Etiquetas, FechaNueva = aplazamiento.FechaNueva.ToString("yyyy-MM-dd") }
                    });
                    try
                    {
                        string nombreCliente = db.Clientes.Where(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto)
                            .Select(c => c.Nombre).FirstOrDefault();
                        await AvisadorAlmacen.Avisar(Infraestructure.PedidosVenta.Retencion.AplazamientoPedidoConPicking.Notificacion(
                            pedido.numero, pedido.cliente, nombreCliente, pedido.Usuario, aplazamiento)).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Aplazado con picking #722] Pedido {pedido.numero}: no se ha podido avisar al almacén: {ex.Message}", ex));
                    }
                }
            }

            // NestoAPI#606 (decisión de Carlos, 08/10): un presupuesto que se convierte en pedido «nace» ahora como pedido: se le
            // da la fecha de entrega a la agencia prometida como al crearlo (solo si aún no tiene: el UPDATE lleva IS NULL).
            // Nunca lanza.
            // NestoAPI#606 (09/10): el correo de la modificación enseña la prometida (la de la columna) frente a la de ahora.
            FechaEntregaAgenciaDTO fechaEntregaAgencia = null;
            bool fechaEntregaAgenciaRecienPrometida = TransicionPresupuesto.TocaGuardarFechaEntregaAgenciaPrometida(transicion);
            if (fechaEntregaAgenciaRecienPrometida)
            {
                fechaEntregaAgencia = await ServicioFechaEntregaAgencia.CalcularYGuardarPrometidaAlCrear(pedido.empresa, pedido.numero);
            }
            else if (!pedido.EsPresupuesto && Infraestructure.PedidosVenta.AdelantoFechaEntrega.SeAdelanta(
                algunaLineaTienePicking, fechaEntregaMinimaAntes, Infraestructure.PedidosVenta.AdelantoFechaEntrega.FechaMinima(pedido.Lineas)))
            {
                // Sugerencia 832 (Lidia, 28/10/26; OK de Carlos): al adelantar la entrega de un pedido sin picking, la prometida
                // pasa al nuevo cálculo si es anterior (el 928658 nació con 01/01/2027 por error y la prometida se quedó ahí).
                fechaEntregaAgencia = await ServicioFechaEntregaAgencia.AdelantarPrometida(pedido.empresa, pedido.numero);
            }
            else if (!pedido.EsPresupuesto)
            {
                fechaEntregaAgencia = await ServicioFechaEntregaAgencia.CalcularPedidoParaCorreo(pedido.empresa, pedido.numero);
            }

            // Carlos 02/12/25: Red de seguridad - cargar ParametrosIva si no viene para que el correo muestre IVA correcto (Issue #46)
            if (pedido.iva != null && (pedido.ParametrosIva == null || !pedido.ParametrosIva.Any()))
            {
                var parametros = db.ParametrosIVA
                    .Where(p => p.Empresa == pedido.empresa && p.IVA_Cliente_Prov == pedido.iva)
                    .Select(p => new ParametrosIvaBase
                    {
                        CodigoIvaProducto = p.IVA_Producto.Trim(),
                        PorcentajeIvaProducto = (decimal)p.C__IVA / 100,
                        PorcentajeRecargoEquivalencia = (decimal)p.C__RE / 100
                    });
                pedido.ParametrosIva = await parametros.ToListAsync().ConfigureAwait(false);

                // Recalcular porcentajes en las líneas para el correo
                foreach (var linea in pedido.Lineas.Where(l => !string.IsNullOrEmpty(l.iva)))
                {
                    var parametro = pedido.ParametrosIva.SingleOrDefault(p => p.CodigoIvaProducto == linea.iva.Trim());
                    if (parametro != null)
                    {
                        linea.PorcentajeIva = parametro.PorcentajeIvaProducto;
                        linea.PorcentajeRecargoEquivalencia = parametro.PorcentajeRecargoEquivalencia;
                    }
                }
            }

            // NestoAPI#670: la sesión de sugerencias de la plantilla, con el pedido (y qué sugerencias entraron). Sin
            // IdSesionSugerencias no hace nada; nunca lanza.
            await Infraestructure.SugerenciasProductos.ServicioSugerenciasProductos.EnlazarPedidoSinFallar(pedido);

            // NestoAPI#889 (Black Friday 2026): líneas con el descuento de una campaña «solo en stock» que hoy no se pueden servir
            // con lo que hay. Solo avisa (respuesta y correo): ni bloquea ni quita el descuento; nunca lanza. Si ya se le preguntó
            // (CampanaSoloEnStock), no se vuelve a avisar; con «QuitarDescuento», lo hecho.
            AvisoPedidoDTO avisoSoloEnStock = Infraestructure.PedidosVenta.CondicionesCampana.OpcionesCampanaSoloEnStock.YaContestada(pedido.CampanaSoloEnStock)
                ? avisoSoloEnStockAplicado
                : await Infraestructure.PedidosVenta.CondicionesCampana.AvisoCampanaSoloEnStock.Calcular(pedido, DateTime.Today).ConfigureAwait(true);
            if (avisoSoloEnStock != null)
            {
                avisos.Add(avisoSoloEnStock);
                avisosCorreoModificacion.Add(avisoSoloEnStock.Mensaje);
            }
            // Incidencia 1460: las muestras sin stock que se han quitado de un pedido de tienda (respuesta y correo)
            AvisoPedidoDTO avisoMuestrasQuitadas = Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.Aviso(
                muestrasQuitadasTienda.FirstOrDefault()?.Linea?.almacen, muestrasQuitadasTienda);
            if (avisoMuestrasQuitadas != null)
            {
                avisos.Add(avisoMuestrasQuitadas);
                avisosCorreoModificacion.Add(avisoMuestrasQuitadas.Mensaje);
            }

            // Pedido 929421 (27/11/26): el correo dice en qué está cada línea (entregada, facturada) con lo que ha quedado en la BD, no
            // con lo que mandó el cliente; sin nada por entregar, sin bloque de entrega. Nunca rompe el PUT.
            try
            {
                // Pedido 932043 (30/11/26): los portes del correo, los que han quedado guardados (sin la línea vaciada que se ha sustituido).
                // ELMAH 30/11/26 (unir pedidos): las líneas guardadas salen de la cabecera ya guardada, no de lineasVivasTrasElPut, cuya
                // foto del ChangeTracker tiene las entradas borradas en este PUT, desprendidas tras el guardado.
                Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.AplicarLineasGuardadas(pedido.Lineas, cabPedidoVta.LinPedidoVtas);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Correo de la modificación] Pedido {pedido.numero}: no se ha podido leer el estado guardado de las líneas (el correo usa el del DTO): {ex.Message}", ex));
            }

            // Carlos 01/12/25: Pasar respuestaValidacion al GestorPresupuestos para incluirla en el correo (Issue #48)
            GestorPresupuestos gestor = new GestorPresupuestos(pedido, respuestaValidacion)
            {
                FechaEntregaAgencia = fechaEntregaAgencia,
                FechaEntregaAgenciaRecienPrometida = fechaEntregaAgenciaRecienPrometida,
                ProductosPendientesDeAlmacen = ampliacion.ProductosPendientesDeAlmacen // caso 931007
            };
            gestor.Avisos.AddRange(avisosCorreoModificacion);
            await EnviarCorreoPedidoSinFallar(gestor, "Modificación").ConfigureAwait(true);

            // NestoAPI#715: señales de anomalía en sombra (interruptor Anomalias:Modo), en segundo plano y best-effort: ni cambia la
            // respuesta ni la retrasa. Solo mira las líneas nuevas o que cambian respecto a lineasAntesAnomalias.
            Infraestructure.PedidosVenta.Anomalias.RegistroAnomaliasPedido.Registrar(
                Infraestructure.PedidosVenta.Anomalias.OperacionesAnomalia.MODIFICAR, pedido, lineasAntesAnomalias, respuestaValidacion,
                Infraestructure.PedidosVenta.Anomalias.AplicacionesOrigen.DesdeCabecera(Request), PrincipalParaValidacion()?.Identity?.Name);

            // NestoAPI#704: si el modo efectivo ha cambiado, de dónde salió el nuevo (en segundo plano y best-effort).
            Infraestructure.PedidosVenta.RegistroOrigenModoServicio.Registrar(Infraestructure.PedidosVenta.RegistroOrigenModoServicio.OPERACION_MODIFICAR,
                pedido, envioModoServicio, null, modoEfectivoAnterior,
                Infraestructure.PedidosVenta.Anomalias.AplicacionesOrigen.DesdeCabecera(Request), PrincipalParaValidacion()?.Identity?.Name);

            // NestoAPI#760: el abono de una recogida con factura original avisa (sin bloquear) de lo que no está en esa factura.
            AvisoPedidoDTO avisoFueraDeFactura = await ServicioAbonosRecogida.AvisoProductosFueraDeFactura(pedido).ConfigureAwait(true);
            if (avisoFueraDeFactura != null)
            {
                avisos.Add(avisoFueraDeFactura);
            }

            // NestoAPI#764: va por ruta interna y el cliente cierra justo su día de reparto (no bloquea; nunca lanza)
            AvisoPedidoDTO avisoCierreDiaReparto = AvisoCierreDiaReparto(pedido, codigoPostalRutaInterna);
            if (avisoCierreDiaReparto != null)
            {
                avisos.Add(avisoCierreDiaReparto);
            }

            // NestoAPI#808: cheque regalo disponible que el pedido podría usar y no lleva (no bloquea; nunca lanza)
            AvisoPedidoDTO avisoChequeSinUsar = await AvisoChequeRegaloSinUsar(pedido).ConfigureAwait(true);
            if (avisoChequeSinUsar != null)
            {
                avisos.Add(avisoChequeSinUsar);
            }

            // 19/11/26 (caso 33895): una línea nueva es el curso de un evento vivo vendido a mano (no bloquea; nunca lanza)
            AvisoPedidoDTO avisoCurso = await Infraestructure.Eventos.AvisoCursoVendidoAMano.Calcular(db, pedido.empresa, lineasNuevasCurso, DateTime.Today).ConfigureAwait(true);
            if (avisoCurso != null)
            {
                avisos.Add(avisoCurso);
            }

            // Retención por NIF incorrecto (Carlos 16/12/26): con el NIF del cliente incorrecto y el interruptor encendido, el pedido
            // modificado queda RETENIDO (antes de leer la versión, que cambia con el modo). Nunca rompe el PUT.
            AvisoPedidoDTO avisoRetencionNif = await Infraestructure.PedidosVenta.Retencion.ServicioRetencionNif.Crear()
                .RetenerTrasModificar(pedido.empresa, pedido.numero, pedido.cliente, pedido.Usuario).ConfigureAwait(true);
            if (avisoRetencionNif != null)
            {
                avisos.Insert(0, avisoRetencionNif);
            }
            if (avisoModoRetenidoNif != null)
            {
                avisos.Add(avisoModoRetenidoNif);
            }

            // Nesto#588: «fechas futuras» del pedido tal como ha quedado, con la regla de la lista. Si no se ha podido calcular
            // y no hay avisos, el 204 de siempre.
            bool? tieneFechasFuturas = TieneFechasFuturasGrabado(pedido, codigoPostalRutaInterna);

            // NestoAPI#873: la versión tal como ha quedado (lo último, tras todo lo que escribe el PUT), para que el cliente siga
            // guardando sin recargar, y el aviso «pedidoCambiado» a quien tenga el pedido abierto (en segundo plano; nunca lanza).
            // Ampliación: con ?devolverPedido=true, además el pedido tal como ha quedado (Nº de orden de las líneas nuevas) y su versión.
            PedidoVentaDTO pedidoGuardado = QuiereElPedidoGuardado()
                ? await LeerPedidoConVersionCoherente(pedido.empresa, pedido.numero).ConfigureAwait(true)
                : null;
            DatosVersionPedido datosNuevos = pedidoGuardado == null ? LeerDatosVersionSinFallar(pedido.empresa, pedido.numero) : null;
            string versionNueva = pedidoGuardado?.Version ?? VersionPedidoVenta.Calcular(datosNuevos);
            AvisoPedidoCambiado.EnSegundoPlano(pedido.empresa, pedido.numero, pedido.Usuario, versionNueva, datosNuevos);

            if (avisos.Count > 0 || tieneFechasFuturas.HasValue || versionNueva != null)
            {
                return Ok(new RespuestaModificacionPedidoDTO
                {
                    Avisos = avisos, tieneFechasFuturas = tieneFechasFuturas, Version = versionNueva, Pedido = pedidoGuardado,
                    UltimaModificacion = pedidoGuardado != null ? pedidoGuardado.UltimaModificacion : VersionPedidoVenta.UltimaModificacion(datosNuevos)?.Fecha
                });
            }
            return StatusCode(HttpStatusCode.NoContent);
        }

        /// <summary>
        /// Nesto#588: «fechas futuras» del pedido recién grabado (POST y PUT), de sus líneas en la BD y con la regla de la lista
        /// (<see cref="FechasFuturasPedido"/>). Nunca lanza: si no se puede calcular, null (y el cliente hace lo de antes).
        /// </summary>
        internal bool? TieneFechasFuturasGrabado(PedidoVentaDTO pedido, string codigoPostalRutaInterna)
        {
            try
            {
                string empresa = pedido.empresa;
                int numero = pedido.numero;
                DateTime? ultimaEntregaPendiente = db.LinPedidoVtas
                    .Where(l => l.Empresa == empresa && l.Número == numero && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                    .Max(l => (DateTime?)l.Fecha_Entrega);
                return ultimaEntregaPendiente.HasValue &&
                    FechasFuturasPedido.TieneFechasFuturas(ultimaEntregaPendiente, FechasFuturasPedido.FechaEntregaFutura(pedido.ruta, codigoPostalRutaInterna, pedido.empresa, pedido.cliente, pedido.contacto));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"Nesto#588: no se ha podido calcular si el pedido {pedido?.numero} tiene fechas futuras: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// Por qué no se puede apuntar un prepago nuevo en el pedido, o null si se puede.
        ///
        /// La issue #130 lo impedía en cuanto había picking, pensando que el pedido saldría sin
        /// cobrar. Pero un prepago es dinero ya cobrado: lo que retiene un pedido en el picking son
        /// los plazos PRE sin prepagos que cubran el total (PedidoPicking.CubiertoPorPrepago), y
        /// apuntar el cobro de un pedido que ya tiene picking no cambia lo que sale ni lo que se
        /// factura. Lo único que sí hace daño es que ya esté impresa la etiqueta con reembolso: la
        /// agencia le cobraría al cliente lo que ya ha pagado.
        /// </summary>
        internal static string MotivoParaNoAnadirPrepago(bool pedidoTeniaPrepago, bool pedidoQuierePrepago, decimal? reembolsoEtiquetaImpresa)
        {
            if (pedidoTeniaPrepago || !pedidoQuierePrepago || !(reembolsoEtiquetaImpresa > 0))
            {
                return null;
            }
            return $"No se puede añadir el prepago porque ya hay una etiqueta impresa con {reembolsoEtiquetaImpresa.Value:c} de reembolso " +
                "y la agencia se lo cobraría otra vez al cliente. Quite primero el reembolso de la etiqueta.";
        }

        // Caso 931007 (18/11/26): ComprobarSiSePuedenInsertarLineas se ha quitado. Exigía fecha de entrega ajustada <= hoy Y pasada la hora
        // de corte, pero FechaEntregaAjustada ya da mañana pasado el corte: no saltaba nunca. Lo sustituye ServicioAmpliacionEnPreparacion.

        private Infraestructure.PedidosVenta.ServicioAmpliacionPedidoEnPreparacion servicioAmpliacionEnPreparacion;
        /// <summary>Caso 931007: la ampliación de un pedido en preparación (sustituible en los tests).</summary>
        internal Infraestructure.PedidosVenta.ServicioAmpliacionPedidoEnPreparacion ServicioAmpliacionEnPreparacion
        {
            get => servicioAmpliacionEnPreparacion ?? (servicioAmpliacionEnPreparacion = new Infraestructure.PedidosVenta.ServicioAmpliacionPedidoEnPreparacion(
                new Infraestructure.PedidosVenta.LectorAmpliacionPedido(db), new Infraestructure.PedidosVenta.RepositorioAmpliacionesPedido(),
                new Infraestructure.PedidosVenta.AvisosAmpliacionPedido()));
            set => servicioAmpliacionEnPreparacion = value;
        }

        /// <summary>
        /// Pedido 931479 (25/11/26): lo último antes de guardar (POST y PUT). Con la cabecera sin IVA, las líneas vivas que lleven
        /// IVA se ponen a 0 en la misma transacción (<see cref="Infraestructure.PedidosVenta.ReglaIvaLineasPedido"/>) y se apunta en
        /// ELMAH cuáles eran, para ver qué camino las había calculado con IVA. Con IVA en la cabecera y líneas del mismo código a 0 %
        /// y con IVA, solo ELMAH «[Pedido con IVA mixto]», sin tocar nada. El registro nunca rompe el guardado.
        /// </summary>
        internal static List<LinPedidoVta> AplicarIvaCabeceraAlGuardar(string ivaCabecera, IList<LinPedidoVta> lineas, string empresa, int numero,
            string operacion, string usuario)
        {
            List<LinPedidoVta> normalizadas = Infraestructure.PedidosVenta.ReglaIvaLineasPedido.NormalizarSiSinIva(ivaCabecera, lineas);
            try
            {
                if (normalizadas.Any())
                {
                    ElmahHelper.Log(new Exception(Infraestructure.PedidosVenta.ReglaIvaLineasPedido.MensajeNormalizadas(empresa, numero, operacion, usuario, normalizadas)));
                }
                string mixto = Infraestructure.PedidosVenta.ReglaIvaLineasPedido.MotivoIvaMixto(ivaCabecera, lineas);
                if (mixto != null)
                {
                    ElmahHelper.Log(new Exception(Infraestructure.PedidosVenta.ReglaIvaLineasPedido.MensajeMixto(empresa, numero, operacion, usuario, ivaCabecera, mixto)));
                }
            }
            catch (Exception)
            {
                // el aviso no para el guardado
            }
            return normalizadas;
        }

        // NestoAPI#200: cuando un pedido llega con iva=null la cabecera se persiste con los
        // defaults de pago de la empresa (excepto en prepago, donde se respeta el plazo PRE
        // y solo se anula el CCC). El correo lee del DTO 'pedido' pasado a GestorPresupuestos,
        // así que el DTO debe normalizarse ANTES de construir/actualizar la cabecera para que
        // ambos vean los mismos valores.
        internal static void NormalizarPedidoSiIvaNull(PedidoVentaDTO pedido, Empresa empresa)
        {
            if (pedido.iva != null) return;
            pedido.ccc = null;
            if (pedido.plazosPago == "PRE") return;
            pedido.formaPago = empresa.FormaPagoEfectivo;
            pedido.plazosPago = empresa.PlazosPagoDefecto;
        }

        // NestoAPI#757: la cabecera de las notas de entrega (tipo, bultos, factura original). Para tests.
        private Infraestructure.NotasEntrega.IServicioAbonosRecogida servicioAbonosRecogida;
        /// <summary>NestoAPI#760: el aviso del PUT de un abono por recogida con factura original (sustituible en los tests).</summary>
        internal Infraestructure.NotasEntrega.IServicioAbonosRecogida ServicioAbonosRecogida
        {
            get => servicioAbonosRecogida ?? (servicioAbonosRecogida = new Infraestructure.NotasEntrega.ServicioAbonosRecogida(
                new Infraestructure.NotasEntrega.RepositorioAbonosRecogida(db)));
            set => servicioAbonosRecogida = value;
        }

        private Infraestructure.NotasEntrega.IServicioNotasEntregaCabecera servicioNotasEntregaCabecera;
        internal Infraestructure.NotasEntrega.IServicioNotasEntregaCabecera ServicioNotasEntregaCabecera
        {
            get => servicioNotasEntregaCabecera ?? (servicioNotasEntregaCabecera = new Infraestructure.NotasEntrega.ServicioNotasEntregaCabecera(
                new Infraestructure.NotasEntrega.RepositorioNotasEntregaCabecera(db))
            {
                // NestoAPI#881: el servicio técnico de la nota al crearla
                ServicioTecnico = Infraestructure.Agencias.RepartoPropio.ServicioServicioTecnicoReparto.DeLaBaseDeDatos(db)
            });
            set => servicioNotasEntregaCabecera = value;
        }

        // NestoAPI#691: los cursos de la plantilla (comprobar, inscribir, crear su pedido CV). Para tests.
        private Infraestructure.Eventos.IServicioCursosPlantilla servicioCursosPlantilla;
        internal Infraestructure.Eventos.IServicioCursosPlantilla ServicioCursosPlantilla
        {
            get => servicioCursosPlantilla ?? (servicioCursosPlantilla = new Infraestructure.Eventos.ServicioCursosPlantilla(db));
            set => servicioCursosPlantilla = value;
        }

        /// <summary>
        /// La guarda contra el pedido duplicado del endpoint. Sustituible en los tests; por defecto la del proceso.
        /// </summary>
        internal GuardaPedidoDuplicado GuardaDuplicados { get; set; }

        // POST: api/PedidosVenta
        /// <summary>
        /// El endpoint HTTP de crear pedido: <see cref="PostPedidoVenta"/> con la guarda contra el pedido duplicado (pedidos 932041 y
        /// 932042, 30/11/26). Si el MISMO usuario manda el MISMO pedido mientras el primero sigue en curso, o dentro de
        /// <see cref="GuardaPedidoDuplicado.VENTANA"/> desde que se creó, no se crea otro: recibe el mismo 201 con el pedido ya creado
        /// (y queda una línea «[Pedido duplicado]» en ELMAH). Los caminos internos (tienda online, autorizaciones, ampliaciones)
        /// siguen llamando a <see cref="PostPedidoVenta"/> sin guarda.
        /// </summary>
        [HttpPost]
        [ResponseType(typeof(PedidoVentaDTO))]
        public async Task<IHttpActionResult> PostPedidoVentaUnaVez(PedidoVentaDTO pedido)
        {
            string usuario = User?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(usuario))
            {
                usuario = pedido?.Usuario;
            }
            string huella = ModelState.IsValid ? GuardaPedidoDuplicado.Huella(pedido, usuario) : null;
            if (huella == null)
            {
                return await PostPedidoVenta(pedido).ConfigureAwait(true);
            }
            GuardaPedidoDuplicado guarda = GuardaDuplicados ?? GuardaPedidoDuplicado.Compartida;
            return await guarda.Ejecutar(huella,
                () => PostPedidoVenta(pedido),
                yaCreado => CreatedAtRoute("DefaultApi", new { id = yaCreado.numero }, yaCreado),
                mensaje => ElmahHelper.Log(new Exception(mensaje))).ConfigureAwait(true);
        }

        /// <summary>
        /// Crea el pedido (sin la guarda de duplicados: es el núcleo que usan el endpoint y los caminos internos). NestoAPI#691: si lleva
        /// cursos de la plantilla (líneas con EventoId), los SEPARA: los productos van a este pedido (NV) y todos los cursos a UN pedido
        /// aparte (CV, prepago), una línea por curso con su inscripción. La respuesta es la de siempre (Location y cuerpo del pedido de
        /// productos o, si solo hay cursos, del de cursos) más PedidosAdicionales (el de cursos).
        /// </summary>
        [NonAction]
        public async Task<IHttpActionResult> PostPedidoVenta(PedidoVentaDTO pedido)
        {
            if (!ModelState.IsValid)
            {
                return ModelStateNoValido(); // Novedades 1314: dice qué falta
            }
            // NestoAPI#827 (sugerencia 959; Carlos 05/11/26): el usuario de dominio con su grafía canónica.
            if (pedido != null)
            {
                pedido.Usuario = UsuarioAuditoriaHelper.SoloGrafia(pedido.Usuario);
            }
            // Novedad 1673 (Carlos 21/12/26): un pedido de un canal externo que ya está en Nesto (su cabecera existe) no se crea otra vez: 409
            // PEDIDO_CANAL_YA_IMPORTADO, sin confirmar. Antes de grabar nada; DESPUÉS de la guarda de 60 s de PostPedidoVentaUnaVez (que envuelve
            // este método), así que el reintento de la misma petición sigue recibiendo su 201. Los clientes de la tienda no pasan por aquí.
            await ComprobacionPedidoCanalYaImportado.Comprobar(() => db.CabPedidoVtas, pedido, User, DateTime.Today).ConfigureAwait(true);
            // NestoAPI#860: la fecha real del cobro del prepago no puede ser posterior a hoy. Antes de tocar nada (y antes de
            // separar los cursos, para no dejar creado su pedido).
            string motivoFechaCobro = ReglasFechaCobroPrepago.MotivoRechazo(pedido?.Prepagos, DateTime.Today);
            if (motivoFechaCobro != null)
            {
                return BadRequest(motivoFechaCobro);
            }
            // Prepagos (Carlos 17/12/26): ni a una cuenta que no existe ni a una anulada (los cobros automáticos, canales externos incluidos,
            // se guardan igual y se avisa por ELMAH). Antes de tocar nada; una consulta, solo si trae prepagos sin factura con cuenta.
            string motivoCuentaPrepago = pedido == null ? null
                : ComprobacionCuentasPrepago.Motivo(pedido.empresa, pedido.numero, pedido.Prepagos, null);
            if (motivoCuentaPrepago != null)
            {
                return BadRequest(motivoCuentaPrepago);
            }
            if (pedido?.Lineas == null || ValidarDatosObligatoriosPedido(pedido) != null)
            {
                // Lo que falta se dice antes de mirar nada en la base de datos (NestoAPI#434)
                return await CrearPedidoVenta(pedido).ConfigureAwait(true);
            }

            // NestoAPI#712 (pedido 929057): antes de separar los cursos, para no dejar creado el pedido de cursos si luego
            // hay que preguntar por la fecha de los productos.
            AvisoFechaEntregaLejana.Comprobar(pedido, null, DateTime.Today);

            // Pedidos 932041/932042: el cronómetro de fases empieza aquí; lo hereda el primer CrearPedidoVenta
            cronometroAlta = CronometroFasesPedido.Iniciar();
            Infraestructure.Eventos.PreparacionCursos cursos = await ServicioCursosPlantilla.Preparar(pedido).ConfigureAwait(true);
            cronometroAlta.Marcar("cursos de la plantilla");
            if (cursos.Error != null)
            {
                return BadRequest(cursos.Error);
            }
            if (cursos.HayFormacionQueSeparar)
            {
                // Incidencia 1398: la formación sin evento va sola a un pedido aparte (CV); los productos, a este
                return await Infraestructure.Eventos.OrquestadorPedidoConFormacion.Crear(pedido, cursos.Formacion, CrearPedidoVenta, CopiaParaFormacion)
                    .ConfigureAwait(true);
            }
            if (!cursos.HayCursos)
            {
                return await CrearPedidoVenta(pedido).ConfigureAwait(true);
            }

            IPrincipal usuario = PrincipalParaValidacion();
            Infraestructure.Eventos.ResultadoPedidoConCursos resultado = await Infraestructure.Eventos.OrquestadorPedidoConCursos.Crear(
                pedido, cursos, CrearPedidoVenta,
                lista => ServicioCursosPlantilla.CrearPedidoCursos(pedido, cursos.Ficha, lista, usuario)).ConfigureAwait(true);
            if (resultado.NoCreado != null)
            {
                return resultado.NoCreado;
            }
            return CreatedAtRoute("DefaultApi", new { id = resultado.Respuesta.numero }, resultado.Respuesta);
        }

        /// <summary>
        /// Incidencia 1398: la cabecera del pedido de la formación: la misma que la del pedido (cliente, contacto, forma y plazos de pago,
        /// vendedor, ruta…), sin líneas, prepagos, efectos manuales ni sesión de sugerencias (son del pedido de productos).
        /// </summary>
        internal static PedidoVentaDTO CopiaParaFormacion(PedidoVentaDTO pedido)
        {
            List<LineaPedidoVentaDTO> lineas = pedido.Lineas.ToList();
            pedido.Lineas.Clear();
            PedidoVentaDTO copia;
            try
            {
                copia = Newtonsoft.Json.JsonConvert.DeserializeObject<PedidoVentaDTO>(Newtonsoft.Json.JsonConvert.SerializeObject(pedido));
            }
            finally
            {
                foreach (LineaPedidoVentaDTO linea in lineas)
                {
                    pedido.Lineas.Add(linea);
                }
            }
            copia.numero = 0;
            copia.Lineas.Clear();
            copia.Prepagos = new List<PrepagoDTO>();
            copia.Efectos = new List<EfectoPedidoVentaDTO>();
            copia.crearEfectosManualmente = false;
            copia.IdSesionSugerencias = null;
            copia.PedidosAdicionales = null;
            copia.AvisosCursos = null;
            copia.AvisosGrabacion = null;
            return copia;
        }

        /// <summary>Pedidos 932041/932042: el cronómetro que empieza PostPedidoVenta y hereda el primer CrearPedidoVenta.</summary>
        private CronometroFasesPedido cronometroAlta;

        /// <summary>Pedidos 932041/932042: si el alta pasa del umbral, la línea «[Pedido lento]» con el desglose en ELMAH. Nunca lanza.</summary>
        private static void AvisarSiPedidoLento(CronometroFasesPedido crono, PedidoVentaDTO pedido)
        {
            try
            {
                string mensaje = crono?.MensajeSiLento(pedido.numero, pedido.cliente, pedido.contacto, pedido.Lineas?.Count ?? 0, pedido.Usuario);
                if (mensaje != null)
                {
                    ElmahHelper.Log(new Exception(mensaje));
                }
            }
            catch
            {
                // medir nunca puede tumbar el alta del pedido
            }
        }

        private async Task<IHttpActionResult> CrearPedidoVenta(PedidoVentaDTO pedido)
        {
            CronometroFasesPedido crono = cronometroAlta ?? CronometroFasesPedido.Iniciar();
            cronometroAlta = null; // el pedido de formación (segunda llamada) mide lo suyo
            // NestoAPI#434: los datos que el resto del método da por hechos se comprueban AQUÍ,
            // antes de tocar nada. Sin esto, un pedido incompleto no daba un error entendible sino
            // una NullReferenceException opaca (500) a mitad de la creación.
            string faltanDatos = ValidarDatosObligatoriosPedido(pedido);
            if (faltanDatos != null)
            {
                return BadRequest(faltanDatos);
            }
            // NestoAPI#830: fuera de la empresa 1, la ruta que vale es la de la ficha de la empresa 1. ANTES de todo lo que mira
            // la ruta (modo de servicio, portes, fecha de entrega, día de ruta interna).
            _ = RutaQueVale.AjustarPedido(db, pedido);
            // NestoAPI#757: Almacén, Administración, Dirección e Informática pueden crear notas de entrega (con tipo y bultos);
            // para los demás notaEntrega sigue a false, como siempre. ANTES de los portes y del modo de facturación.
            string motivoNota = await ServicioNotasEntregaCabecera.PrepararAlCrear(pedido, PrincipalParaValidacion()).ConfigureAwait(true);
            if (motivoNota != null)
            {
                return BadRequest(motivoNota);
            }
            // NestoAPI#571: «Recoge en tienda» se traduce a ruta (ALG → AM, ALC → ALC, REI → REI) ANTES de los portes, la
            // comisión contra reembolso y la fecha de entrega, que salen de la ruta. Sin la marca (null), nada.
            RecogeEnTienda.Resultado recogeEnTienda = RecogeEnTienda.AlCrear(pedido.RecogeEnTiendaRecibido, pedido.notaEntrega, pedido.Lineas);
            if (recogeEnTienda.Error != null)
            {
                return BadRequest(recogeEnTienda.Error);
            }
            if (recogeEnTienda.Ruta != null)
            {
                pedido.ruta = recogeEnTienda.Ruta;
            }
            // NestoAPI#723: el cliente exige el P.O. y el pedido no lo trae (los presupuestos no lo exigen)
            string sinSuPedido = await MotivoSuPedidoObligatorio(pedido);
            if (sinSuPedido != null)
            {
                return BadRequest(sinSuPedido);
            }
            crono.Marcar("ruta, nota de entrega y P.O.");

            // NestoAPI#593 (c4): la línea del cheque regalo la pone el servidor, venga como venga (NestoApp mandaría +1
            // o +50): cantidad −1, importe de la campaña, sin descuentos. Antes de crear las líneas y de validar.
            await ServicioCanje.NormalizarLineas(pedido).ConfigureAwait(true);
            // NestoAPI#613: la línea del cupón (CodigoCupon) la pone el servidor: producto, −1, importe / (1 + IVA + RE del cliente), sin descuentos.
            await ServicioCupones.NormalizarLineas(pedido).ConfigureAwait(true);
            // NestoAPI#889 (Carlos 24/11/26): con «QuitarDescuento», lo que no hay en stock de una campaña «solo en stock» va sin su
            // descuento (la línea se parte si hace falta). ANTES de modo de servicio, portes y validación. Sin el campo, nada.
            AvisoPedidoDTO avisoSoloEnStockAplicado = await Infraestructure.PedidosVenta.CondicionesCampana.ServicioCampanaSoloEnStock
                .AlGuardar(pedido, DateTime.Today, l => l.picking == 0).ConfigureAwait(true);
            crono.Marcar("cheque, cupón y campaña solo en stock (normalizar)");

            // NestoAPI#482: sin modo informado el pedido NACE en el modo por defecto, no en el ServirJunto
            // de la ficha del cliente. NestoAPI#506: ese defecto es el que fuerce el parámetro
            // ModoServicioPorDefecto del usuario o, si no fuerza nada, el que dicta el stock real del pedido.
            // NestoAPI#518: si el cliente ELIGE modo, tiene que tener sentido con el stock de ahora (no se corrige
            // en silencio: se rechaza diciendo cuál vale). Sin modo, nace en el sugerido y no hay nada que rechazar.
            // NestoAPI#704: lo que manda el cliente sobre el modo (y de dónde sale) se copia ANTES de normalizar, para dejarlo registrado.
            Infraestructure.PedidosVenta.EnvioModoServicio envioModoServicio = Infraestructure.PedidosVenta.RegistroOrigenModoServicio.Capturar(pedido);
            ComprobarModoServicioAlCrear(pedido);
            string modoInvalido = Constantes.Pedidos.ModosServicio.NormalizarAlCrear(pedido, ModoServicioAlCrear(pedido));
            if (modoInvalido != null)
            {
                return BadRequest(modoInvalido);
            }
            // NestoAPI#542: sin modo de facturación, el pedido nace en el que dice mantenerJunto (como hasta ahora).
            string modoFacturacionInvalido = NormalizarModoFacturacion(pedido, null);
            if (modoFacturacionInvalido != null)
            {
                return BadRequest(modoFacturacionInvalido);
            }
            // Carlos 15/12/26: el resto al contado, como en el PUT (409 RESTO_AL_CONTADO_SIN_ACEPTAR solo con AvisaRestoAlContado). Antes de
            // reservar el número. Sin IVA los plazos pasan a CONTADO al grabar (NormalizarPedidoSiIvaNull): no se pregunta.
            ResultadoRestoAlContadoAlGuardar restoAlContadoAlCrear = pedido.iva == null ? null : ServicioDelRestoAlContado().AlGuardar(pedido.empresa,
                null, pedido.cliente, pedido.contacto, pedido.contactoCobro, null, null,
                Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.modoFacturacion, pedido.mantenerJunto), pedido.plazosPago, pedido.notaEntrega,
                pedido.AvisaRestoAlContado, pedido.AceptaRestoAlContado, UsuarioAuditoriaHelper.Resolver(User, pedido.Usuario));
            // NestoAPI#686 (pedido 928220): un pedido al contado no nace con «Mantener junto».
            string contadoMantenerJunto = MantenerJuntoContado.MotivoRechazoAlCrear(pedido);
            if (contadoMantenerJunto != null)
            {
                return BadRequest(contadoMantenerJunto);
            }
            // NestoAPI#688: la casilla «¿Servir lo pendiente en cuanto haya stock?», solo con «Todo ahora» (marcada si no la manda).
            string servirPendienteInvalido = ResolverServirPendiente(pedido, null, out bool? servirPendienteAGuardar);
            if (servirPendienteInvalido != null)
            {
                return BadRequest(servirPendienteInvalido);
            }
            crono.Marcar("modo de servicio y de facturación");

            // NestoAPI#176: bloquear creación de pedido si servirJunto=false y alguna
            // línea MMP o bonificado Ganavisiones se quedaría pendiente. Cierra el
            // agujero de orden de operaciones sin depender del cliente.
            // Incidencia 1460: en un pedido de tienda las muestras sin stock se quitan solas (con aviso) en vez del 400, si queda algo más.
            // ANTES de los portes, la validación de precios y la creación de las líneas, que ven el pedido ya sin ellas.
            var muestrasQuitadasTienda = new List<Infraestructure.PedidosVenta.MuestraQuitadaTienda>();
            var fallaServirJunto = await ValidarServirJuntoQuitandoMuestrasDeTiendaAsync(pedido, null, _ => true, muestrasQuitadasTienda).ConfigureAwait(false);
            if (fallaServirJunto != null)
            {
                return BadRequest(fallaServirJunto.Mensaje);
            }
            crono.Marcar("servir junto (muestras y bonificados)");

            // Carlos 12/01/25: Verificar si pertenece al grupo "Dirección", "Almacén" o "Tiendas"
            // Novedades 1258: LA REGLA es ReglaOmitirValidacionPedido (la misma que decide quién autoriza el pedido de otro). Al
            // crear el de una autorización, cuentan los parámetros de quien la autoriza (UsuarioPermisosValidacion), no los del solicitante.
            bool grupoPermitidoSinValidacion;
            bool grupoTiendasConAlmacenCorrecto = false;
            // NestoAPI#324: mismo principal efectivo que en el PUT (User puede ser null en llamadas internas)
            IPrincipal usuarioValidacion = PrincipalParaValidacion();
            string usuarioPermisosValidacion = UsuarioPermisosValidacion ?? pedido.Usuario;
            try
            {
                // Dirección y Almacén pueden crear sin validación sin importar el almacén;
                // Tiendas puede crear sin validación solo si todas las líneas están en su almacén
                grupoPermitidoSinValidacion = Infraestructure.PedidosVenta.Autorizaciones.ReglaOmitirValidacionPedido.GrupoPermite(
                    usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION),
                    usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN),
                    () => TieneParametroPermitirOmitirValidacion(pedido.empresa, usuarioPermisosValidacion),
                    usuarioValidacion.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS),
                    () => ParametrosUsuarioController.LeerParametro(pedido.empresa, UsuarioSinDominio(usuarioPermisosValidacion),
                        Infraestructure.PedidosVenta.Autorizaciones.ReglaOmitirValidacionPedido.PARAMETRO_ALMACEN),
                    pedido.Lineas.Select(l => l.almacen).ToList());
            }
            catch
            {
                grupoPermitidoSinValidacion = false;
                grupoTiendasConAlmacenCorrecto = false;
            }

            // Carlos 28/09/15: ajustamos el primer vencimiento a los plazos de pago y a los días de pago
            // (la comprobación de que formaPago y plazosPago vienen rellenos está arriba, en
            // ValidarDatosObligatoriosPedido, junto al resto de datos obligatorios — NestoAPI#434)
            DateTime vencimientoPedido;
            System.Data.Entity.Core.Objects.ObjectParameter primerVencimiento = new System.Data.Entity.Core.Objects.ObjectParameter("FechaOut", typeof(DateTime));
            PlazoPago plazoPago = db.PlazosPago.SingleOrDefault(p => p.Empresa == pedido.empresa && p.Número == pedido.plazosPago);
            Empresa empresa = db.Empresas.SingleOrDefault(e => e.Número == pedido.empresa);

            // NestoAPI#434: la validación de arriba solo mira que vengan rellenos; aquí comprobamos
            // que existan de verdad en la empresa. Antes, unos plazos de pago inexistentes reventaban
            // en el AddDays de la línea siguiente con una NRE sin ninguna pista de qué faltaba.
            string faltanMaestros = ValidarMaestrosPedido(pedido, plazoPago, empresa);
            if (faltanMaestros != null)
            {
                return BadRequest(faltanMaestros);
            }

            vencimientoPedido = pedido.fecha.Value.AddDays(plazoPago.DíasPrimerPlazo);
            vencimientoPedido = vencimientoPedido.AddMonths(plazoPago.MesesPrimerPlazo);
            _ = db.prdAjustarDíasPagoCliente(pedido.empresa, pedido.cliente, pedido.contacto, vencimientoPedido, primerVencimiento);

            // Pedido 929498 (28/10/26): el IVA del pedido es el del contacto de la ficha (la plantilla mandaba el del contacto
            // de la página de cliente aunque la entrega fuera a uno de recargo). Red de seguridad: nunca impide crear el pedido.
            // Excepción (Carlos 03/12/26): «IM»/«EX» con un prepago de canal externo (Amazon recauda el impuesto) se respeta.
            bool esClienteTiendaIva = Infraestructure.Seguridad.ValidadorAccesoCliente.EsClienteTienda(usuarioValidacion);
            if (Infraestructure.PedidosVenta.ReglaIvaContacto.RespetaIvaDelCanalExterno(pedido, esClienteTiendaIva))
            {
                _ = Infraestructure.PedidosVenta.ReglaIvaContacto.Ajustar(pedido, null, esClienteTiendaIva);
            }
            else
            try
            {
                string ivaContacto = db.Clientes
                    .Where(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto)
                    .Select(c => c.IVA).FirstOrDefault();
                string ivaQueVenia = Infraestructure.PedidosVenta.ReglaIvaContacto.Ajustar(pedido, ivaContacto, esClienteTiendaIva);
                if (ivaQueVenia != null)
                {
                    ElmahHelper.Log(new Exception(Infraestructure.PedidosVenta.ReglaIvaContacto.MensajeElmah(pedido, ivaQueVenia)));
                }
            }
            catch (Exception)
            {
                // sin ficha legible (tests con db falsa, cliente raro): se graba con lo que venga, como hasta ahora
            }

            if (pedido.ParametrosIva == null)
            {
                var parametros = db.ParametrosIVA
                    .Where(p => p.Empresa == pedido.empresa && p.IVA_Cliente_Prov == pedido.iva)
                    .Select(p => new ParametrosIvaBase
                    {
                        CodigoIvaProducto = p.IVA_Producto.Trim(),
                        PorcentajeIvaProducto = (decimal)p.C__IVA / 100,
                        PorcentajeRecargoEquivalencia = (decimal)p.C__RE / 100
                    });

                pedido.ParametrosIva = await parametros.ToListAsync().ConfigureAwait(false);
            }

            // Novedad 1453 (Laura, 26/11/26): una línea de cuenta contable que llega sin Tipo de IVA toma el de su cuenta
            // (PlanCuentas.IVA); en Nesto no hay dónde escribirlo.
            CompletarIvaLineasDeCuenta(pedido, cuenta => IvaDeLaCuentaSinFallar(pedido.empresa, cuenta));

            // Carlos 03/12/26: con el IVA «IM»/«EX» de un canal externo, las líneas tienen que salir al 0 % (lo cobra Amazon).
            string faltaIva = Infraestructure.PedidosVenta.ReglaIvaContacto.MotivoIvaCanalExterno(pedido, pedido.ParametrosIva, esClienteTiendaIva)
                ?? ValidarIvaLineas(pedido, pedido.ParametrosIva);
            if (faltaIva != null)
            {
                return BadRequest(faltaIva);
            }
            crono.Marcar("permisos, plazos de pago e IVA");

            // El número que vamos a dar al pedido hay que leerlo de ContadoresGlobales.
            // Issue #275: la reserva del número es ATÓMICA (UPDATE ... OUTPUT) para que dos
            // peticiones concurrentes no cojan el mismo y una pierda el pedido por PK duplicada.
            // El contador se sigue leyendo para el resto de campos (Oferta).
            ContadorGlobal contador = db.ContadoresGlobales.SingleOrDefault();
            bool numeroReservadoAqui = false;
            if (pedido.numero == 0)
            {
                pedido.numero = db.TomarSiguienteNumeroPedido();
                numeroReservadoAqui = true;
            }

            // NestoAPI#277: garantizar el vendedor base en la cabecera (ningún trigger lo rellena, así que
            // sin esto un DTO sin vendedor se guardaría con vendedor NULL) y calcular el vendedor de las
            // líneas de cuenta contable (portes/reembolso) por grupo predominante.
            pedido.vendedor = this.gestor.ResolverVendedorBase(pedido);
            string vendedorContable = this.gestor.CalcularVendedorCuentaContable(pedido);

            // NestoAPI#200: normalizar el DTO antes de construir la cabecera para que el
            // correo (que lee del DTO) y la BD muestren los mismos valores cuando iva=null.
            NormalizarPedidoSiIvaNull(pedido, empresa);

            CabPedidoVta cabecera = new CabPedidoVta
            {
                Empresa = pedido.empresa,
                Número = pedido.numero,
                Nº_Cliente = pedido.cliente,
                Contacto = pedido.contacto,
                Fecha = pedido.fecha,
                Forma_Pago = pedido.formaPago,
                PlazosPago = pedido.plazosPago,
                Primer_Vencimiento = (DateTime)primerVencimiento.Value,
                IVA = pedido.iva,
                Vendedor = pedido.vendedor,
                Periodo_Facturacion = pedido.periodoFacturacion,
                Ruta = pedido.ruta,
                Serie = pedido.serie,
                CCC = CccOVacia(pedido.ccc),
                Origen = pedido.origen != null && pedido.origen.Trim() != "" ? pedido.origen : pedido.empresa,
                ContactoCobro = pedido.contactoCobro,
                NoComisiona = pedido.noComisiona,
                MantenerJunto = pedido.mantenerJunto,
                ModoFacturacion = pedido.modoFacturacion, // #542: ya normalizado
                ServirJunto = pedido.servirJunto,
                ModoServicio = pedido.modoServicio, // #482: ya normalizado
                ComentarioPicking = pedido.comentarioPicking,
                AvisarConImporteAlCogerPicking = pedido.avisarConImporteAlCogerPicking,
                Comentarios = pedido.comentarios,
                SuPedido = pedido.suPedido,
                NoCobrarComisionReembolso = pedido.NoCobrarComisionReembolso,
                NotaEntrega = pedido.notaEntrega, // NestoAPI#757: solo true si PrepararAlCrear lo ha dejado
                Usuario = pedido.Usuario
            };

            _ = db.CabPedidoVtas.Add(cabecera);
            GestorComisiones.CrearVendedorPedidoGrupoProducto(db, cabecera, pedido);


            // Guardamos el parámetro de pedido, para que al abrir la ventana el usuario vea el pedido.
            // NestoAPI#434: UltNumPedidoVta es una comodidad de la UI de escritorio (reabrir el último
            // pedido); que no exista NO puede impedir crear el pedido. Antes se le asignaba .Valor al
            // resultado de un SingleOrDefault sin comprobar, así que reventaba con cualquier usuario
            // sin esa fila: un empleado nuevo, o un cliente final creando su pedido desde la app.
            // El gancho que excluía a los usuarios cuyo nombre empezaba por "Cliente" era legacy (hoy
            // no lo cumple nadie) y sobra: la guarda de null cubre ese caso y todos los demás.
            string usuarioParametro = UsuarioSinDominio(pedido.Usuario);
            ParametroUsuario parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p =>
                p.Empresa == pedido.empresa && p.Usuario == usuarioParametro && p.Clave == "UltNumPedidoVta");
            GuardarUltimoNumeroPedido(parametroUsuario, pedido.numero);

            // Declaramos las variables que se van a utilizar en el bucle de insertar líneas
            LinPedidoVta linPedido;
            int? maxNumeroOferta = 0;

            List<LinPedidoVta> lineasPedidoInsertar = new List<LinPedidoVta>();
            // Pedido 932043: la fila de cada línea del cliente, por si sus portes no pueden valer menos que los de la API (abajo)
            var filasLineasCliente = new List<KeyValuePair<LineaPedidoVentaDTO, LinPedidoVta>>();
            // Bucle de insertar líneas
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                if (linea.oferta != null && linea.oferta != 0)
                {
                    if (linea.oferta > maxNumeroOferta)
                    {
                        maxNumeroOferta = linea.oferta;
                    }
                    linea.oferta += contador.Oferta;
                }
                if (pedido.EsPresupuesto)
                {
                    linea.estado = Constantes.EstadosLineaVenta.PRESUPUESTO;
                }
                // Issue #45: VistoBueno siempre true -> ahora lo pone GestorPedidosVenta.CrearLineaVta
                // para todos los caminos (POST, PUT, portes...), NestoAPI#98.
                // NestoAPI#249: se pasa el usuario que mete el pedido para resolver el grupo
                // comisionable de los productos marcados (guantes COS/PEL).
                linPedido = this.gestor.CrearLineaVta(linea, pedido.numero, pedido.empresa, pedido.iva, plazoPago, pedido.cliente, pedido.contacto, pedido.ruta, pedido.vendedor, pedido.Usuario);
                //linea.BaseImponible = linPedido.Base_Imponible;
                if (linea.GrupoProducto != linPedido.Grupo)
                {
                    linea.GrupoProducto = linPedido.Grupo;
                }
                if (linea.SubgrupoProducto != linPedido.SubGrupo)
                {
                    linea.SubgrupoProducto = linPedido.SubGrupo;
                }
                if (pedido.ParametrosIva.Any())
                {
                    // Novedades 1314: una línea sin tipo de IVA (las de texto) se queda con 0 %, no rompe el alta.
                    var parametroIvaLinea = PorcentajesIvaLinea.Buscar(pedido.ParametrosIva, linea.iva);
                    linea.PorcentajeIva = parametroIvaLinea?.PorcentajeIvaProducto ?? 0;
                    linea.PorcentajeRecargoEquivalencia = parametroIvaLinea?.PorcentajeRecargoEquivalencia ?? 0;
                }
                //linea.Total = linPedido.Total;
                //db.LinPedidoVtas.Add(linPedido);
                lineasPedidoInsertar.Add(linPedido);
                filasLineasCliente.Add(new KeyValuePair<LineaPedidoVentaDTO, LinPedidoVta>(linea, linPedido));
            }
            crono.Marcar("número, cabecera y líneas");



            // Carlos: 18/01/19: insertamos en la agencia si es necesario
            if (pedido.ruta == Constantes.Pedidos.RUTA_GLOVO && !pedido.notaEntrega) // NestoAPI#757: una nota no lleva portes
            {
                IServicioAgencias servicioAgencias = new ServicioAgencias();
                string codigoPostal = servicioAgencias.LeerCodigoPostal(pedido);
                RespuestaAgencia respuestaMaps = GestorAgenciasGlovo.PortesPorCodigoPostal(codigoPostal);

                if (pedido.Lineas.Sum(b => b.BaseImponible) < GestorImportesMinimos.IMPORTE_MINIMO_URGENTE)
                {
                    LineaPedidoVentaDTO lineaPortes = new LineaPedidoVentaDTO
                    {
                        tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                        almacen = pedido.Lineas.FirstOrDefault().almacen,
                        Producto = Constantes.Cuentas.CUENTA_PORTES_GLOVO,
                        Cantidad = 1,
                        delegacion = pedido.Lineas.FirstOrDefault().delegacion,
                        formaVenta = pedido.Lineas.FirstOrDefault().formaVenta,
                        estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        texto = "Portes entrega en 2 horas",
                        PrecioUnitario = respuestaMaps.Coste,
                        iva = pedido.iva,
                        vistoBueno = true,
                        usuario = pedido.Lineas.FirstOrDefault().usuario
                    };
                    if (pedido.ParametrosIva.Any())
                    {
                        var parametroIvaPortes = PorcentajesIvaLinea.Buscar(pedido.ParametrosIva, lineaPortes.iva);
                        lineaPortes.PorcentajeIva = parametroIvaPortes?.PorcentajeIvaProducto ?? 0;
                        lineaPortes.PorcentajeRecargoEquivalencia = parametroIvaPortes?.PorcentajeRecargoEquivalencia ?? 0;
                    }
                    linPedido = this.gestor.CrearLineaVta(lineaPortes, pedido.numero, pedido.empresa, pedido.iva, plazoPago, pedido.cliente, pedido.contacto, pedido.ruta, vendedorContable);
                    //lineaPortes.BaseImponible = linPedido.Base_Imponible;
                    //lineaPortes.Total = linPedido.Total;
                    //pedido.LineasPedido.Add(lineaPortes);
                    pedido.Lineas.Add(lineaPortes);
                    lineasPedidoInsertar.Add(linPedido);
                }
            }

            // Añadir portes automáticos (si no es Glovo ni canal externo)
            // Glovo tiene su propia lógica arriba.
            // Canales externos (Amazon, TiendaOnline, etc.) gestionan sus propios portes:
            // si los traen se respetan, no debemos añadir ni quitar.
            bool esCanalExternoPost = pedido.Lineas.Any(l => Constantes.FormasVenta.EsCanalExterno(l.formaVenta));
            if (pedido.ruta != Constantes.Pedidos.RUTA_GLOVO && !esCanalExternoPost)
            {
                string codigoPostalPortes = "";
                try
                {
                    var clientePortes = db.Clientes.SingleOrDefault(c =>
                        c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto);
                    codigoPostalPortes = clientePortes?.CodPostal?.Trim() ?? "";
                }
                catch { }

                // NestoAPI#211: con servir junto toda la base cuenta (una entrega); sin servir junto se
                // excluyen las líneas sobre pedido (EstadoProducto != 0 sin stock en el almacén).
                // NestoAPI#299: EstadoProducto no viene del cliente; se rellena de la ficha del producto.
                this.gestor.RellenarEstadoProducto(pedido);
                decimal baseImponibleProductos = GestorPortes.CalcularBaseImponibleProductos(pedido.Lineas, Constantes.Pedidos.ModosServicio.EsEntregaUnica(Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto)), new GestorStocks());
                // NestoAPI#436: el input lo monta GestorPortes, que es de donde lo lee también el
                // carrito de la app, para que el envío que se le enseña sea el que va a pagar.
                bool anadirPortesPost = DebeAnadirPortes(UsuarioPuedeSuprimirPortes(), pedido.AnadirPortes, pedido.Lineas.FirstOrDefault()?.almacen?.Trim());
                // Sugerencia 1340: en modo 6, el mínimo sobre lo que viaja junto y los portes una sola vez
                baseImponibleProductos = BasePortesConLoPendiente(pedido, baseImponibleProductos, ref anadirPortesPost);
                var inputPortes = GestorPortes.ConstruirInput(pedido, codigoPostalPortes, baseImponibleProductos, anadirPortesPost);
                var resultadoPortes = GestorPortes.CalcularPortes(inputPortes);
                var resultadoGestionPortes = GestorPortes.GestionarLineasPortes(pedido.Lineas, resultadoPortes, pedido.iva, pedido.ParametrosIva);
                // Pedido 932043 (Carlos 30/11/26): los portes que trae el pedido no valen menos que los que calcula la API si quien lo
                // mete no puede suprimirlos. Solo la rebaja: el carrito de la app de clientes ya trae la línea de la API (TNV#68).
                if (DebeProtegerImportePortes(UsuarioPuedeSuprimirPortes(), pedido.Lineas.FirstOrDefault()?.almacen?.Trim(), pedido.ruta, esCanalExternoPost))
                {
                    foreach (var fila in filasLineasCliente.Where(f => pedido.Lineas.Contains(f.Key) && GestorPortes.AplicarImportePortesDeLaApi(f.Key, resultadoPortes)))
                    {
                        GestorPortes.CopiarImporteALinea(fila.Key, fila.Value);
                        this.gestor.CalcularImportesLinea(fila.Value, pedido.iva);
                    }
                }

                if (resultadoGestionPortes.ImportePortesEliminados > 0)
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"[Portes eliminados] Pedido {pedido.numero} cliente {pedido.cliente?.Trim()}: " +
                        $"se eliminaron portes de {resultadoGestionPortes.ImportePortesEliminados:N2}€ " +
                        $"porque el importe ({inputPortes.BaseImponibleProductos:N2}€) " +
                        $"supera el umbral de portes gratis ({resultadoPortes.ImporteMinimoPedidoSinPortes:N2}€)")));
                }

                if (resultadoGestionPortes.Modificado)
                {
                    // Crear las LinPedidoVta para las líneas nuevas de portes/reembolso
                    foreach (var lineaNueva in pedido.Lineas.Where(l => l.id == 0 &&
                        l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                        l.Producto != null &&
                        (l.Producto.Trim().StartsWith("624") || l.texto?.Contains("reembolso") == true) &&
                        !lineasPedidoInsertar.Any(li => li.Producto?.Trim() == l.Producto?.Trim())))
                    {
                        linPedido = this.gestor.CrearLineaVta(lineaNueva, pedido.numero, pedido.empresa, pedido.iva, plazoPago, pedido.cliente, pedido.contacto, pedido.ruta, vendedorContable);
                        lineasPedidoInsertar.Add(linPedido);
                    }
                }

                // NestoAPI#918 corte 2 (Carlos 11/12/26): los portes del club, en una línea de condonación aparte (la de portes no se toca).
                // Apagada salvo Club.Activo, Club.FechaVigor y Club.CondonacionPortes; nunca lanza.
                LineaPedidoVentaDTO lineaCondonacionClub = Infraestructure.Club.CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, codigoPostalPortes);
                if (lineaCondonacionClub != null)
                {
                    linPedido = this.gestor.CrearLineaVta(lineaCondonacionClub, pedido.numero, pedido.empresa, pedido.iva, plazoPago, pedido.cliente, pedido.contacto, pedido.ruta, vendedorContable);
                    lineasPedidoInsertar.Add(linPedido);
                }
            }

            _ = db.LinPedidoVtas.AddRange(lineasPedidoInsertar);
            crono.Marcar("portes");

            // Actualizamos el contador de ofertas
            if ((int)maxNumeroOferta != 0)
            {
                contador.Oferta += (int)maxNumeroOferta;
            }

            FechasCobroPrepagosAGuardar fechasCobroPrepagos = new FechasCobroPrepagosAGuardar();
            OrigenesPrepagosAGuardar origenesPrepagos = new OrigenesPrepagosAGuardar();
            foreach (var prepago in pedido.Prepagos)
            {
                Prepago prepagoNuevo = new Prepago
                {
                    Importe = prepago.Importe,
                    Factura = prepago.Factura,
                    CuentaContable = prepago.CuentaContable,
                    ConceptoAdicional = prepago.ConceptoAdicional,
                    // NestoAPI#456: ya no lo tapa el valor por defecto de la BD
                    Usuario = UsuarioAuditoriaHelper.ParaAuditoria(pedido.Usuario)
                };
                cabecera.Prepagos.Add(prepagoNuevo);
                // NestoAPI#860: la fecha real del cobro, si viene (validada al principio de PostPedidoVenta)
                fechasCobroPrepagos.Apuntar(prepagoNuevo, prepago.FechaCobro);
                // Medida 3 de los prepagos (01/12/26): de dónde viene (CanalesExternos de Nesto manda «CANAL_EXTERNO»)
                origenesPrepagos.Apuntar(prepagoNuevo, prepago.Origen);
            }

            // Issue #326: cuadrar efectos antes de guardar y enviar correo
            pedido.CuadrarEfectos();

            // Carlos 20/07/22: guardamos los efectos manuales
            if (pedido.crearEfectosManualmente)
            {
                foreach (var efecto in pedido.Efectos)
                {
                    cabecera.EfectosPedidoVentas.Add(new EfectoPedidoVenta
                    {
                        FechaVencimiento = efecto.FechaVencimiento,
                        Importe = efecto.Importe,
                        FormaPago = FormaPagoDelEfecto(efecto.FormaPago, pedido.formaPago),
                        CCC = efecto.Ccc,
                        Usuario = pedido.Usuario
                    });
                }
            }

            // Carlos 07/10/15:
            // ahora ya tenemos el importe del pedido, hay que mirar si los plazos de pago cambian

            // NestoAPI#593 (c4): el cheque regalo es regla dura, FUERA del pipeline de validación (que se puede saltar)
            Infraestructure.ChequesRegalo.PlanCanjeChequeRegalo planChequeRegalo = await ServicioCanje.Comprobar(
                pedido.empresa, pedido.numero, pedido.cliente, lineasPedidoInsertar, pedido.iva,
                l => this.gestor.CalcularImportesLinea(l, pedido.iva), pedido.Usuario, pedidoNuevo: true,
                momentoCanje: MomentoCanjeChequeRegalo(pedido)).ConfigureAwait(true);
            // Sugerencia 462: un pedido que solo lleva cursos va en CV o no se puede facturar. Después del cheque, que en un
            // pedido de solo cursos pasa a grupo CUR (Novedades 1166) y si no, lo dejaría en NV.
            cabecera.Serie = SerieSegunLineas.Resolver(cabecera.Serie, cabecera.Empresa, lineasPedidoInsertar);
            pedido.serie = cabecera.Serie;
            // NestoAPI#613: el cupón de evento, también regla dura (si no se puede usar, el pedido no se crea y el número vuelve, #636)
            Infraestructure.Cupones.PlanCanjeCupon planCupon;
            try
            {
                planCupon = await ServicioCupones.Comprobar(
                    pedido.empresa, pedido.numero, pedido.cliente, lineasPedidoInsertar, pedido.iva,
                    l => this.gestor.CalcularImportesLinea(l, pedido.iva), pedido.Usuario, pedidoNuevo: true, teniaLineaCupon: false).ConfigureAwait(true);
            }
            catch (NestoBusinessException)
            {
                DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);
                throw;
            }
            crono.Marcar("cheque regalo y cupón (comprobar)");

            // Carlos 04/01/18: comprobamos que las ofertas del pedido sean todas válidas
            // Siempre calculamos la validación para incluirla en el correo, aunque no la bloqueemos
            // Feria online 11/26: con el día del pedido solo si lo pasa la tienda online o Dirección (VigenciaPedidoTienda).
            RespuestaValidacion respuestaValidacion = GestorPrecios.EsPedidoValido(pedido,
                VigenciaPedidoTienda.PuedeValidarConDiaDelPedido(usuarioValidacion));
            crono.Marcar("validación de precios y ofertas");

            // Carlos 12/01/25: Permitir omitir validación si:
            // - Tiene rol Dirección o Almacén (sin importar almacenes), O
            // - Tiene rol Tiendas Y todas las líneas están en su almacén
            // NestoAPI#501: y, si la denegación exige un permiso propio, tenerlo también.
            bool puedeOmitirValidacion = Infraestructure.PedidosVenta.Autorizaciones.ReglaOmitirValidacionPedido.PuedeOmitir(
                grupoPermitidoSinValidacion || grupoTiendasConAlmacenCorrecto, respuestaValidacion?.PermisoNecesario,
                () => PuedeSaltarseEstaDenegacion(respuestaValidacion, pedido.empresa, usuarioPermisosValidacion));

            if (!pedido.CreadoSinPasarValidacion || !puedeOmitirValidacion)
            {
                if (!respuestaValidacion.ValidacionSuperada)
                {
                    // Carlos 21/11/24: Usar PedidoValidacionException en lugar de ValidationException
                    // para que GlobalExceptionFilter lo maneje correctamente y el frontend pueda
                    // detectarlo por código de error "PEDIDO_VALIDACION_FALLO"
                    // NestoAPI#636: el pedido no se crea, así que el número vuelve al contador (sin hueco).
                    DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);
                    throw new PedidoValidacionException(
                        respuestaValidacion.Motivo,
                        respuestaValidacion,
                        pedido);
                }
            }

            // Validación: verificar que ninguna línea tenga TipoLinea NULL
            var lineasConTipoNull = lineasPedidoInsertar.Where(l => l.TipoLinea == null).ToList();
            if (lineasConTipoNull.Any())
            {
                var errores = string.Join(", ", lineasConTipoNull.Select(l => $"línea {l.Nº_Orden}"));
                DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);
                throw new InvalidOperationException(
                    $"No se puede crear el pedido {pedido.numero} porque tiene {lineasConTipoNull.Count} línea(s) con tipo de línea en blanco (NULL). " +
                    $"Esto indica un error en la creación de las líneas. Líneas afectadas: {errores}");
            }

            // Pedido 931479 (25/11/26): UNA verdad para el IVA de las líneas, la cabecera tal como se guarda (sin IVA, todo a 0).
            AplicarIvaCabeceraAlGuardar(cabecera.IVA, lineasPedidoInsertar, pedido.empresa, pedido.numero, "POST", pedido.Usuario);
            // Incidencia 1460: el rastro de las muestras quitadas, con el número ya puesto y en el mismo guardado que el pedido
            AnotarMuestrasQuitadasTienda(muestrasQuitadasTienda, pedido.empresa, pedido.numero, pedido.Usuario);

            try
            {
                await GuardarConChequeRegalo(planChequeRegalo, planCupon).ConfigureAwait(true);
            }
            catch (NestoBusinessException)
            {
                DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);
                throw; // NestoAPI#593: el cheque lo ha cogido otro pedido a la vez (400 con su código)
            }
            catch (DbUpdateException e)
            {
                // Issue #95: Loguear JSON del pedido en ELMAH para diagnóstico
                LoguearPedidoEnElmah(pedido, e, "DbUpdateException al guardar pedido");
                // NestoAPI#636: si el pedido ya existe (Conflict), la propia SQL no devuelve el número.
                DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);

                if (CabPedidoVtaExists(cabecera.Empresa, cabecera.Número))
                {
                    return Conflict();
                }
                else
                {
                    string message = e.Message;
                    Exception recorremosExcepcion = e;
                    while (recorremosExcepcion.InnerException != null)
                    {
                        message = recorremosExcepcion.Message + ". " + recorremosExcepcion.InnerException.Message;
                        recorremosExcepcion = recorremosExcepcion.InnerException;
                    }
                    throw new HttpResponseException(Request.CreateErrorResponse(HttpStatusCode.NotAcceptable, message));
                }
            }
            catch (Exception e)
            {
                // Issue #95: Loguear JSON del pedido en ELMAH para diagnóstico
                LoguearPedidoEnElmah(pedido, e, "Exception al guardar pedido");
                DevolverNumeroPedidoNoGuardado(db, pedido.numero, numeroReservadoAqui);

                string message = e.Message;
                // faltaría recorrer el InnerException
                throw new HttpResponseException(Request.CreateErrorResponse(HttpStatusCode.NotAcceptable, message));
            }
            crono.Marcar("guardar (SaveChanges)");

            // NestoAPI#688: la casilla «¿Servir lo pendiente en cuanto haya stock?» (columna fuera del EDMX). Nunca lanza.
            GuardarServirPendiente(pedido, servirPendienteAGuardar);
            // NestoAPI#860: la fecha real del cobro de los prepagos (columna fuera del EDMX). Nunca lanza.
            GuardarFechasCobroPrepagos(pedido.numero, fechasCobroPrepagos);
            // Medida 3 de los prepagos: el origen (columna fuera del EDMX), después de la fecha. Nunca lanza.
            GuardarOrigenesPrepagos(pedido.numero, origenesPrepagos);
            // Incidencia 1796: pedido de cursos cobrado con prepagos: sus inscripciones quedan pagadas ahora. Nunca lanza.
            await ComprobarPrepagosPedidoCursos(pedido).ConfigureAwait(true);
            // NestoAPI#891 (en sombra): el abono de lo que el cliente no ha comprado, solo a ELMAH. Nunca lanza.
            await ApuntarSombraAbonoSoloLoComprado(pedido).ConfigureAwait(true);

            // NestoAPI#757: el tipo y los bultos de la nota (tabla fuera del EDMX). Nunca lanza.
            await ServicioNotasEntregaCabecera.GuardarAlCrear(pedido, UsuarioAuditoriaHelper.ParaAuditoria(pedido.Usuario)).ConfigureAwait(true);

            // NestoAPI#606: la fecha de entrega a la agencia que se le da al usuario al crear el pedido, para medir después si
            // acertamos (frente a la del albarán). Se escribe UNA vez y no se toca más. Todos los caminos de creación pasan
            // por aquí (Nesto, NestoApp y TiendasNuevaVision vía PedidosClienteController). Los presupuestos no: no van al
            // picking. Nunca lanza: si falla (o la columna aún no existe), el pedido se crea igual.
            // 09/10: ANTES del correo, que enseña esa misma fecha y su desglose (si el cálculo falla, el correo sale sin ella).
            crono.Marcar("datos fuera del EDMX y nota de entrega");
            FechaEntregaAgenciaDTO fechaEntregaAgencia = null;
            if (!pedido.EsPresupuesto)
            {
                fechaEntregaAgencia = await ServicioFechaEntregaAgencia.CalcularYGuardarPrometidaAlCrear(pedido.empresa, pedido.numero);
            }
            crono.Marcar("fecha de entrega prometida");

            // NestoAPI#670: la sesión de sugerencias de la plantilla, con el pedido (y qué sugerencias entraron). Sin
            // IdSesionSugerencias no hace nada; nunca lanza.
            await Infraestructure.SugerenciasProductos.ServicioSugerenciasProductos.EnlazarPedidoSinFallar(pedido);

            // NestoAPI#889 (Black Friday 2026): líneas con el descuento de una campaña «solo en stock» que hoy no se pueden servir
            // con lo que hay. Solo avisa (respuesta y correo): ni bloquea ni quita el descuento; nunca lanza. Si ya se le preguntó
            // (CampanaSoloEnStock «QuitarDescuento»/«MantenerDescuento»), no se vuelve a avisar; con «QuitarDescuento», lo hecho.
            AvisoPedidoDTO avisoSoloEnStock = Infraestructure.PedidosVenta.CondicionesCampana.OpcionesCampanaSoloEnStock.YaContestada(pedido.CampanaSoloEnStock)
                ? avisoSoloEnStockAplicado
                : await Infraestructure.PedidosVenta.CondicionesCampana.AvisoCampanaSoloEnStock.Calcular(pedido, DateTime.Today).ConfigureAwait(true);

            GestorPresupuestos gestor = new GestorPresupuestos(pedido, respuestaValidacion)
            {
                FechaEntregaAgencia = fechaEntregaAgencia,
                FechaEntregaAgenciaRecienPrometida = true
            };
            if (avisoSoloEnStock != null)
            {
                gestor.Avisos.Add(avisoSoloEnStock.Mensaje);
            }
            // Incidencia 1460: las muestras sin stock que se han quitado de un pedido de tienda (correo y respuesta)
            AvisoPedidoDTO avisoMuestrasQuitadas = Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.Aviso(
                muestrasQuitadasTienda.FirstOrDefault()?.Linea?.almacen, muestrasQuitadasTienda);
            if (avisoMuestrasQuitadas != null)
            {
                gestor.Avisos.Add(avisoMuestrasQuitadas.Mensaje);
            }
            crono.Marcar("sugerencias y aviso de campaña solo en stock");
            // Pedidos lentos (Carlos 01/12/26): el correo se monta aquí y sale por Hangfire (interruptor PedidoVenta.CorreoPorHangfire);
            // la fase pasa a ser «encolar». Un fallo del correo nunca rompe el alta.
            await EnviarCorreoPedidoSinFallar(gestor, null).ConfigureAwait(true);
            crono.Marcar(gestor.CorreoEncolado ? "correo del pedido (montar y encolar)"
                : gestor.CorreoEsperaATransaccion ? "correo del pedido (montar; se encola al confirmar)" : "correo del pedido");

            AvisoPedidoDTO avisoRetencionNif = null;
            // NestoAPI#327: al meter un pedido de un cliente sin validar, se valida su NIF
            // contra el censo de la AEAT (una sola vez; queda cacheado en ValidacionesNif).
            // Si acaba de resultar INCORRECTO: correo al vendedor (CC administración) pidiendo
            // el NIF correcto — hay margen hasta facturar; a partir del 01/12/2026 la factura
            // se bloquearía (#328). Best-effort: nunca rompe la creación del pedido.
            // EXCEPCIÓN (caso cliente 9093, 22/07/26): los pedidos SIN IVA acaban traspasados a
            // la empresa espejo, que factura en serie GB y NO tramita Verifactu — no hay que
            // validar el NIF ni marcar la ficha por ellos.
            if (!Infraestructure.Traspasos.ServicioTraspasoEmpresa.VaAEmpresaEspejo(pedido.iva))
            try
            {
                var servicioNif = new Infraestructure.Clientes.ServicioValidacionNif(db);
                var validacionNif = await servicioNif.ValidarPrincipal(pedido.cliente, pedido.Usuario);
                // Retención por NIF incorrecto (Carlos 16/12/26): con el NIF incorrecto y el interruptor encendido, el pedido queda
                // RETENIDO (no sale ni se factura hasta que se corrija). Nunca rompe el alta.
                avisoRetencionNif = await Infraestructure.PedidosVenta.Retencion.ServicioRetencionNif.Crear()
                    .RetenerTrasGuardar(pedido.empresa, pedido.numero, validacionNif, pedido.Usuario).ConfigureAwait(true);
                if (validacionNif.Estado == Infraestructure.Clientes.EstadoValidacionNif.Correcto)
                {
                    // NestoAPI#330: con el principal validado, unificar los contactos que tengan
                    // otro NIF (erratas de tecleo). A Verifactu siempre viaja el del principal,
                    // pero la ficha debe quedar coherente.
                    int contactosUnificados = await servicioNif.UnificarNifContactos(pedido.cliente, pedido.Usuario);
                    if (contactosUnificados > 0)
                    {
                        ElmahHelper.Log(new Exception(
                            $"[NIF unificado] Cliente {pedido.cliente?.Trim()}: {contactosUnificados} contacto(s) " +
                            $"tenían un NIF distinto al del principal (validado AEAT) y se han corregido (#330)."));
                    }
                }
                if (validacionNif.AcabaDeResultarIncorrecto)
                {
                    await new Infraestructure.Clientes.NotificadorNifIncorrecto(db,
                        notificaciones: new Infraestructure.Notificaciones.ServicioNotificacionesPush()).Enviar(
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, pedido.cliente,
                        $"el pedido {pedido.numero}", esFactura: false,
                        nif: validacionNif.Nif, nombre: validacionNif.Nombre,
                        resultadoAeat: validacionNif.ResultadoAeat,
                        usuario: pedido.Usuario, pedido: pedido.numero, pedidoRetenido: avisoRetencionNif != null);
                    ElmahHelper.Log(new Exception(
                        $"[NIF incorrecto] Cliente {pedido.cliente?.Trim()} en el pedido {pedido.numero}: " +
                        $"NIF '{validacionNif.Nif}' no registrado en la AEAT ({validacionNif.ResultadoAeat}). " +
                        "Correo enviado al vendedor con copia a administración (#327)."));
                }
            }
            catch (Exception exNif)
            {
                ElmahHelper.Log(new Exception(
                    $"ValidacionNif: fallo best-effort al validar el NIF del cliente {pedido.cliente?.Trim()} " +
                    $"tras crear el pedido {pedido.numero}: {exNif.Message}", exNif));
            }
            crono.Marcar("NIF (AEAT)");

            // NestoAPI#563: sombra del sugeridor por causas con el pedido recién creado (en segundo plano; apagada salvo
            // parámetro; nunca cambia la respuesta ni la retrasa). Excluye sus propias líneas de los pendientes.
            SombraModoServicio.Registrar(SombraModoServicio.ORIGEN_CREAR, pedido, pedido.modoServicio);

            // NestoAPI#704 (caso 929152): de dónde salió el modo con el que se ha grabado (lo que mandó el cliente, el que sugería el
            // servidor y el que ha quedado), en segundo plano y best-effort: ni cambia la respuesta ni la retrasa.
            Infraestructure.PedidosVenta.RegistroOrigenModoServicio.Registrar(Infraestructure.PedidosVenta.RegistroOrigenModoServicio.OPERACION_CREAR,
                pedido, envioModoServicio, SugerenciaAlCrear, null,
                Infraestructure.PedidosVenta.Anomalias.AplicacionesOrigen.DesdeCabecera(Request), PrincipalParaValidacion()?.Identity?.Name);

            // NestoAPI#715: señales de anomalía en sombra (interruptor Anomalias:Modo), en segundo plano y best-effort: ni cambia la
            // respuesta ni la retrasa. Deja también la fila de contexto del pedido (aplicación, deuda, forma de pago; #716).
            Infraestructure.PedidosVenta.Anomalias.RegistroAnomaliasPedido.Registrar(
                Infraestructure.PedidosVenta.Anomalias.OperacionesAnomalia.CREAR, pedido, null, respuestaValidacion,
                Infraestructure.PedidosVenta.Anomalias.AplicacionesOrigen.DesdeCabecera(Request), PrincipalParaValidacion()?.Identity?.Name);

            // NestoAPI#764: va por ruta interna y el cliente cierra justo su día de reparto (no bloquea; nunca lanza)
            string codigoPostalRutaInterna = this.gestor.CodigoPostalSiRutaInterna(pedido.empresa, pedido.cliente, pedido.contacto, pedido.ruta);
            AvisoPedidoDTO avisoCierreDiaReparto = AvisoCierreDiaReparto(pedido, codigoPostalRutaInterna);
            if (avisoCierreDiaReparto != null)
            {
                pedido.AvisosGrabacion = new List<AvisoPedidoDTO> { avisoCierreDiaReparto };
            }

            // Carlos 15/12/26: el resto al contado, ya creado el pedido: la aceptación (con su número) o el aviso de que no se ha aceptado.
            AvisoPedidoDTO avisoRestoAlContado = restoAlContadoAlCrear?.Aviso
                ?? ServicioDelRestoAlContado().GuardarAceptacion(restoAlContadoAlCrear, pedido.numero);
            if (avisoRestoAlContado != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoRestoAlContado);
            }

            // NestoAPI#889: el aviso «solo en stock» calculado antes del correo, también en la respuesta
            if (avisoSoloEnStock != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoSoloEnStock);
            }
            if (avisoMuestrasQuitadas != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoMuestrasQuitadas);
            }

            // NestoAPI#808: cheque regalo disponible que el pedido podría usar y no lleva (no bloquea; nunca lanza)
            AvisoPedidoDTO avisoChequeSinUsar = await AvisoChequeRegaloSinUsar(pedido).ConfigureAwait(true);
            if (avisoChequeSinUsar != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoChequeSinUsar);
            }

            if (avisoRetencionNif != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Insert(0, avisoRetencionNif);
            }

            // 19/11/26 (caso 33895): el curso de un evento vivo vendido a mano en un pedido normal (no bloquea; nunca lanza)
            AvisoPedidoDTO avisoCurso = await Infraestructure.Eventos.AvisoCursoVendidoAMano.Calcular(db, pedido.empresa, pedido.Lineas, DateTime.Today).ConfigureAwait(true);
            if (avisoCurso != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoCurso);
            }

            // 30/12/26: el cliente ya tiene hoy un envío etiquetado (no bloquea ni pregunta; nunca lanza)
            AvisoPedidoDTO avisoEnvioTramitado = await Infraestructure.PedidosVenta.AvisoEnvioTramitadoHoy.Calcular(db, pedido, DateTime.Today).ConfigureAwait(true);
            if (avisoEnvioTramitado != null)
            {
                pedido.AvisosGrabacion = pedido.AvisosGrabacion ?? new List<AvisoPedidoDTO>();
                pedido.AvisosGrabacion.Add(avisoEnvioTramitado);
            }

            // Nesto#588: «fechas futuras» del pedido tal como se ha grabado, con la regla de la lista
            pedido.tieneFechasFuturas = TieneFechasFuturasGrabado(pedido, codigoPostalRutaInterna);

            // NestoAPI#873: la versión del pedido recién creado (para que el cliente pueda modificarlo sin recargar) y el aviso
            // «pedidoCambiado» (en segundo plano; nunca lanza).
            DatosVersionPedido datosNuevos = LeerDatosVersionSinFallar(pedido.empresa, pedido.numero);
            pedido.Version = VersionPedidoVenta.Calcular(datosNuevos);
            pedido.UltimaModificacion = VersionPedidoVenta.UltimaModificacion(datosNuevos)?.Fecha; // Carlos 04/12/26
            // Ampliación: con ?devolverPedido=true, además el pedido tal como ha quedado (con los Nº de orden de sus líneas) y su
            // versión, en «PedidoGuardado» (el cuerpo de siempre no cambia: los clientes viejos leen numero y tieneFechasFuturas).
            if (QuiereElPedidoGuardado())
            {
                pedido.PedidoGuardado = await LeerPedidoConVersionCoherente(pedido.empresa, pedido.numero).ConfigureAwait(true);
                if (pedido.PedidoGuardado != null)
                {
                    pedido.Version = pedido.PedidoGuardado.Version;
                }
            }
            AvisoPedidoCambiado.EnSegundoPlano(pedido.empresa, pedido.numero, pedido.Usuario, pedido.Version,
                pedido.PedidoGuardado == null ? datosNuevos : null);
            crono.Marcar("avisos de la respuesta y versión");
            AvisarSiPedidoLento(crono, pedido);

            // esto no sé si está muy bien, porque ponía empresa y lo he cambiado a número. Deberían ir los dos
            return CreatedAtRoute("DefaultApi", new { id = pedido.numero }, pedido);
        }

        /// <summary>NestoAPI#764: los días de servir del contacto del pedido. Sustituible en los tests.</summary>
        internal Func<string, string, string, string> LeerDiasEnServirContacto { get; set; }

        /// <summary>
        /// NestoAPI#764: el aviso «El cliente cierra el martes, que es su día de reparto por nuestra ruta…» si el pedido va por
        /// ruta interna, su código postal tiene día de reparto y el cliente cierra ese día; si no, null. Nunca lanza: un fallo
        /// aquí no puede tumbar la grabación del pedido.
        /// </summary>
        internal AvisoPedidoDTO AvisoCierreDiaReparto(PedidoVentaDTO pedido, string codigoPostal)
        {
            try
            {
                if (pedido == null || !DiasRepartoCodigosPostales.DiaRutaInterna(pedido.ruta, codigoPostal, pedido.empresa, pedido.cliente, pedido.contacto).HasValue)
                {
                    return null;
                }
                Func<string, string, string, string> leer = LeerDiasEnServirContacto ?? ((empresa, cliente, contacto) => db.Clientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                    .Select(c => c.DiasEnServir)
                    .FirstOrDefault());
                return AvisoClienteCierraDiaReparto.Crear(pedido.ruta, codigoPostal, leer(pedido.empresa, pedido.cliente, pedido.contacto),
                    pedido.empresa, pedido.cliente, pedido.contacto);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#764: no se ha podido comprobar si el cliente del pedido {pedido?.numero} cierra su día de reparto: {ex.Message}", ex));
                return null;
            }
        }

        // DELETE: api/PedidosVenta?empresa=1&numero=5[&anularInscripcionesEventos=true]
        /// <summary>
        /// NestoAPI#732: si el pedido justifica inscripciones gratuitas por compra a eventos (vivas), sin
        /// <paramref name="anularInscripcionesEventos"/> contesta 409 PEDIDO_JUSTIFICA_INSCRIPCIONES_EVENTO con la pregunta y las
        /// inscripciones (error.details.inscripciones) y no borra nada; con true borra el pedido, anula esas inscripciones y avisa
        /// a la tienda del evento.
        /// </summary>
        [Authorize]
        [ResponseType(typeof(CabPedidoVta))]
        public async Task<IHttpActionResult> DeleteCabPedidoVta(string empresa, int numero, bool anularInscripcionesEventos = false)
        {
            // NestoAPI#538: EL camino de borrar un pedido, el mismo que el PUT que se queda sin líneas con SiQuedaSinLineas = «Borrar»
            CabPedidoVta cabPedidoVta = await ServicioBorrar().Borrar(empresa, numero, anularInscripcionesEventos, PrincipalParaValidacion(), User).ConfigureAwait(true);
            if (cabPedidoVta == null)
            {
                return NotFound();
            }
            return Ok(cabPedidoVta);
        }

        /// <summary>Incidencia 1479: el borrado de líneas y cabecera (ahora en <see cref="ServicioBorrarPedidoVenta"/>, todo o nada).</summary>
        internal const string SQL_BORRAR_LINEAS_PEDIDO = ServicioBorrarPedidoVenta.SQL_BORRAR_LINEAS_PEDIDO;

        /// <summary>
        /// Incidencia 1479: borra las líneas y la cabecera en UNA transacción. Sustituible en los tests (sin base de datos).
        /// </summary>
        internal Func<CabPedidoVta, Task> BorrarPedidoConLineas { get; set; }

        /// <summary>
        /// NestoAPI#538: null si el PUT no deja el pedido sin ninguna línea (o no aplica: nota de entrega, llamada interna, ya vacío). Si lo
        /// deja: sin SiQuedaSinLineas, 409 PEDIDO_SIN_LINEAS (si se puede borrar o por qué no), sin guardar nada; con «Borrar», el DELETE de
        /// siempre (sus comprobaciones, sus 409) y la respuesta del PUT con PedidoBorrado.
        /// </summary>
        internal async Task<IHttpActionResult> ComprobarPedidoSinLineas(PedidoVentaDTO pedido, CabPedidoVta cabPedidoVta)
        {
            if (!ReglaPedidoSinLineas.SeQuedaSinLineas(cabPedidoVta.LinPedidoVtas.Select(LineaPedidoSinLineas.De),
                ReglaPedidoSinLineas.QuedanTrasElPut(pedido, cabPedidoVta.LinPedidoVtas), cabPedidoVta.NotaEntrega, pedido.PermitirQuedarSinLineas))
            {
                return null;
            }
            ServicioBorrarPedidoVenta servicioBorrar = ServicioBorrar();
            if (!ReglaPedidoSinLineas.PideBorrar(pedido))
            {
                string causas = await servicioBorrar.CausasNoSePuedeBorrar(pedido.empresa, pedido.numero).ConfigureAwait(true);
                throw ReglaPedidoSinLineas.Error(pedido.empresa, pedido.numero, causas);
            }
            // Lo que impide borrarlo, ANTES de soltar nada (el servicio lo vuelve a mirar: es el camino del DELETE)
            NestoBusinessException noSePuedeBorrar = await servicioBorrar.NoSePuedeBorrar(pedido.empresa, pedido.numero).ConfigureAwait(true);
            if (noSePuedeBorrar != null)
            {
                throw noSePuedeBorrar;
            }
            // Lo que este PUT ya ha cargado o apuntado en el contexto (la cabecera con sus líneas, prepagos y plazos, el rastro en
            // Modificaciones) se suelta: el borrado va por SQL y con EF solo la cabecera, como el DELETE (si no, EF querría borrar otra vez
            // las líneas que ya ha borrado el SQL).
            (SoltarContextoAntesDeBorrar ?? SoltarContexto)();
            CabPedidoVta borrado = await servicioBorrar.Borrar(pedido.empresa, pedido.numero, pedido.ConfirmarAnularInscripcionesEventos == true,
                PrincipalParaValidacion(), User).ConfigureAwait(true);
            if (borrado == null)
            {
                return NotFound();
            }
            return Ok(new RespuestaModificacionPedidoDTO
            {
                PedidoBorrado = true,
                Avisos = new List<AvisoPedidoDTO>
                {
                    new AvisoPedidoDTO { Tipo = "PedidoBorrado", Mensaje = $"El pedido {pedido.numero} se ha quedado sin líneas y se ha borrado." }
                }
            });
        }

        /// <summary>NestoAPI#538: para los tests (sin BD): qué hacer con el contexto antes de borrar. Null = soltarlo todo.</summary>
        internal Action SoltarContextoAntesDeBorrar { get; set; }

        private void SoltarContexto()
        {
            foreach (DbEntityEntry entrada in db.ChangeTracker.Entries().ToList())
            {
                entrada.State = EntityState.Detached;
            }
        }

        /// <summary>NestoAPI#538: el servicio común de borrar pedidos, con las dependencias del controlador (las que sustituyen los tests).</summary>
        internal ServicioBorrarPedidoVenta ServicioBorrar()
        {
            return new ServicioBorrarPedidoVenta(db, LectorBorrar)
            {
                Permisos = PermisosPedido,
                Inscripciones = InscripcionesPorCompra,
                Canje = ServicioCanje,
                Cupones = ServicioCupones,
                PagoAPlazos = ServicioPagoAPlazos,
                BorrarConLineas = BorrarPedidoConLineas
            };
        }

        // GET: api/PonerDescuentoTodasLasLineas
        [HttpGet]
        [ResponseType(typeof(string))]
        public async Task<IHttpActionResult> PonerDescuentoTodasLasLineas(string empresa, int pedido, decimal descuento)
        {
            IQueryable<LinPedidoVta> lineas = db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Número == pedido && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado < Constantes.EstadosLineaVenta.FACTURA);
            await Task.Run(() => gestor.CalcularDescuentoTodasLasLineas(lineas.ToList(), descuento));

            return Ok(lineas);
        }

        /// <summary>
        /// Novedades 1314: el 400 de ModelState de siempre (Message + ModelState) pero con un Message que dice qué falta
        /// («Faltan los plazos de pago del pedido») en vez de «La solicitud no es válida.».
        /// </summary>
        internal IHttpActionResult ModelStateNoValido()
        {
            bool incluirDetalle = RequestContext?.IncludeErrorDetail ?? false;
            HttpError error = new HttpError(ModelState, incluirDetalle)
            {
                Message = MensajeModelStatePedido.Mensaje(ModelState)
            };
            return Content(HttpStatusCode.BadRequest, error);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool CabPedidoVtaExists(string empresa, int id)
        {
            return db.CabPedidoVtas.Count(e => e.Empresa == empresa && e.Número == id) > 0;
        }

        public LinPedidoVta dividirLinea(LinPedidoVta lineaActual, short cantidad)
        {
            return dividirLinea(db, lineaActual, cantidad);
        }

        public LinPedidoVta dividirLinea(NVEntities db, LinPedidoVta linea, short cantidad)
        {
            return gestor.DividirLinea(db, linea, cantidad);
        }

        [HttpPost]
        [EnableCors(origins: "*", headers: "*", methods: "*", SupportsCredentials = true)]
        [Route("api/PedidosVenta/SePuedeServirPorAgencia")]
        public async Task<RespuestaAgencia> SePuedeServirPorAgencia(PedidoVentaDTO pedido)
        {
            IGestorAgencias gestor = new GestorAgenciasGlovo();
            // NestoAPI#691: los cursos van en un pedido aparte (no se envían)
            _ = Infraestructure.Eventos.ReglasCursosPlantilla.QuitarLineasCurso(pedido);

            return await gestor.SePuedeServirPedido(pedido, new ServicioAgencias(), new GestorStocks());
        }

        [HttpPost]
        [EnableCors(origins: "*", headers: "*", methods: "*", SupportsCredentials = true)]
        [Route("api/PedidosVenta/UnirPedidos")]
        public async Task<PedidoVentaDTO> UnirPedidos(JObject parametro)
        {
            ParametroStringIntInt parametroStringIntInt = parametro.ToObject<ParametroStringIntInt>();
            ParametroStringIntPedido parametroStringIntPedido = parametro.ToObject<ParametroStringIntPedido>();

            if (parametroStringIntInt == null && parametroStringIntPedido == null)
            {
                throw new Exception("No se han pasado parametros");
            }
            // NestoAPI#691: un curso va siempre en un pedido nuevo (CV, prepago): no se amplía un pedido con él
            if (parametroStringIntPedido?.PedidoAmpliacion?.Lineas?.Any(Infraestructure.Eventos.ReglasCursosPlantilla.EsLineaConEvento) == true)
            {
                throw new NestoBusinessException(Infraestructure.Eventos.ReglasCursosPlantilla.MENSAJE_CURSO_EN_PEDIDO_EXISTENTE);
            }
            // NestoAPI#712: las líneas de la ampliación (plantilla) son todas nuevas; mismo aviso de fecha lejana que al crear
            AvisoFechaEntregaLejana.Comprobar(parametroStringIntPedido?.PedidoAmpliacion, null, DateTime.Today);

            PedidoVentaDTO pedidoUnido = parametroStringIntPedido == null || parametroStringIntPedido.PedidoAmpliacion == null
                ? await gestor.UnirPedidos(parametroStringIntInt.Empresa, parametroStringIntInt.NumeroPedidoOriginal, parametroStringIntInt.NumeroPedidoAmpliacion, parametroStringIntInt.SinPasarValidacion).ConfigureAwait(false)
                : await gestor.UnirPedidos(parametroStringIntPedido.Empresa, parametroStringIntPedido.NumeroPedidoOriginal, parametroStringIntPedido.PedidoAmpliacion).ConfigureAwait(false);

            // NestoAPI#670 (Nesto#537): la ampliación de la plantilla trae la sesión de sugerencias; se enlaza con el pedido
            // que queda, ya fuera de la transacción de la unión. Sin IdSesionSugerencias no hace nada; nunca lanza.
            await Infraestructure.SugerenciasProductos.ServicioSugerenciasProductos.EnlazarUnionSinFallar(
                pedidoUnido, parametroStringIntPedido?.PedidoAmpliacion).ConfigureAwait(false);
            return pedidoUnido;
        }

        [HttpGet]
        [ResponseType(typeof(DateTime))]
        [Route("api/PedidosVenta/FechaAjustada")]
        public IHttpActionResult CalcularFechaEntrega(DateTime fecha, string ruta, string almacen, string codigoPostal = null,
            string empresa = null, string cliente = null, string contacto = null)
        {
            // NestoAPI#764: con el código postal de entrega (opcional), las rutas internas dan el próximo día de su reparto.
            // NestoAPI#799: con el cliente y contacto (opcionales), su excepción de día de reparto manda sobre el código postal.
            var fechaAjustada = gestor.FechaEntregaAjustada(fecha, ruta, almacen, codigoPostal, empresa, cliente, contacto);
            return Ok(fechaAjustada);
        }

        [HttpGet]
        [ResponseType(typeof(decimal))]
        [Route("api/PedidosVenta/ImporteReembolso")]
        public IHttpActionResult ImporteReembolso(string empresa, int pedido)
        {
            // NestoAPI#718: si se ha corregido porque el pedido se factura por Global (sin IVA) con líneas al 21 %, sale lo que
            // cobrará la factura y se deja en ELMAH (no se impide la etiqueta: decisión de Carlos).
            var reembolso = gestor.CalcularReembolso(empresa, pedido);
            if (reembolso.Corregido)
            {
                ElmahHelper.Log(new Exception($"[Reembolso corregido #718] Pedido {empresa?.Trim()}/{pedido}: {reembolso.Explicacion}"));
            }
            return Ok(reembolso.Importe);
        }

        // GET: api/PedidosVenta/AvisoReembolso?empresa=1&pedido=928220
        /// <summary>
        /// NestoAPI#686: si la etiqueta del pedido sale con reembolso 0 porque es al contado con «Mantener junto» y aún le
        /// quedan líneas pendientes, el texto del aviso (y queda en ELMAH); si no, vacío. Agencias de Nesto lo pregunta al
        /// insertar un envío sin reembolso (por la API, DesdePedido lo pide confirmar con el aviso ContadoMantenerJunto).
        /// </summary>
        [HttpGet]
        [ResponseType(typeof(string))]
        [Route("api/PedidosVenta/AvisoReembolso")]
        public IHttpActionResult AvisoReembolso(string empresa, int pedido)
        {
            return Ok(gestor.AvisoReembolsoMantenerJunto(empresa, pedido) ?? string.Empty);
        }

        // GET: api/PedidosVenta/PrepagosPendientes?empresa=1&pedido=927700
        /// <summary>
        /// NestoAPI#569: lo ya pagado por adelantado en el pedido (prepagos sin facturar). El reembolso
        /// (ImporteReembolso) NO lo descuenta: Agencias de Nesto avisa y quien hace la etiqueta decide.
        /// NestoAPI#679: incluye lo cobrado con enlaces de pago del pedido (se tratan como un prepago).
        /// </summary>
        [HttpGet]
        [ResponseType(typeof(decimal))]
        [Route("api/PedidosVenta/PrepagosPendientes")]
        public IHttpActionResult PrepagosPendientes(string empresa, int pedido)
        {
            return Ok(gestor.ImportePrepagosPendientes(empresa, pedido));
        }

        // GET: api/PedidosVenta/PorReferenciaCanal
        // Nesto#340: nº del pedido Nesto cuyos Comentarios EMPIEZAN por la referencia del canal
        // externo (Prestashop la escribe en la primera línea al crear el pedido). Antes
        // PrestashopService lo consultaba con EF desde el cliente de escritorio. 0 = no hay.
        [HttpGet]
        [ResponseType(typeof(int))]
        [Route("api/PedidosVenta/PorReferenciaCanal")]
        public async Task<IHttpActionResult> GetPedidoPorReferenciaCanal(string referencia)
        {
            referencia = referencia?.Trim();
            if (string.IsNullOrEmpty(referencia) || referencia.Length < 4)
            {
                // una referencia residual con StartsWith barrería la tabla entera
                return Ok(0);
            }
            int numero = await db.CabPedidoVtas
                .Where(c => c.Comentarios.StartsWith(referencia))
                .OrderByDescending(c => c.Número) // determinista: el más reciente si hay varios
                .Select(c => c.Número)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            return Ok(numero);
        }

        /// <summary>
        /// Sugerencia 1130 (Laura, 09/11/26): el momento con el que se mira el plazo del cheque regalo. Un pedido de la tienda
        /// online (todas las líneas con forma de venta WEB) se importa en Nesto con la fecha del pedido de PrestaShop (date_add),
        /// y esa es la prueba de que el cliente lo hizo con la campaña abierta aunque se importe después (fin de semana): se
        /// usa su fecha. El resto de canales externos (Amazon, Perfumes Club, Miravia) no llevan cheque, y un pedido tecleado
        /// en Nesto (cualquier otra forma de venta, o mezcla) se mira con ahora para que nadie se salte el plazo poniéndole
        /// una fecha atrasada. Null = ahora. El servicio, además, ignora una fecha que no sea anterior a ahora.
        /// </summary>
        internal static DateTime? MomentoCanjeChequeRegalo(PedidoVentaDTO pedido)
        {
            if (pedido?.fecha == null || pedido.Lineas == null)
            {
                return null;
            }
            List<string> formasVenta = pedido.Lineas.Select(l => l.formaVenta?.Trim()).Where(f => !string.IsNullOrEmpty(f)).ToList();
            return formasVenta.Any() && formasVenta.All(f => f == Constantes.FormasVenta.TIENDA_ONLINE) ? pedido.fecha : null;
        }

        [HttpPost]
        /// <summary>
        /// Si el pedido cuenta como canal externo al calcular los portes: serie de tienda online (NV, o EV de la tienda de
        /// Eva Visnú desde Nesto#520) y ruta Glovo o alguna línea con forma de venta de canal externo.
        /// </summary>
        internal static bool EsCanalExternoParaPortes(string serie, string ruta, IEnumerable<string> formasVenta)
        {
            string serieLimpia = serie?.Trim();
            bool serieDeTienda = serieLimpia == Constantes.Series.SERIE_POR_DEFECTO || serieLimpia == Constantes.Series.SERIE_EVA_VISNU;
            return serieDeTienda &&
                (ruta?.Trim() == Constantes.Pedidos.RUTA_GLOVO ||
                 (formasVenta ?? Enumerable.Empty<string>()).Any(Constantes.FormasVenta.EsCanalExterno));
        }

        [ResponseType(typeof(ResultadoPortes))]
        [Route("api/PedidosVenta/CalcularPortes")]
        [Infraestructure.Seguridad.AbiertoAClientesTienda] // NestoAPI#190: lo usa TNV (PortesService); no lee datos de ningún cliente
        public IHttpActionResult CalcularPortes(PedidoPortesInput input)
        {
            if (input == null)
            {
                return BadRequest("Se requiere la información del pedido");
            }
            var resultado = GestorPortes.CalcularPortes(input);
            return Ok(resultado);
        }

        /// <summary>
        /// Pedidos lentos (01/12/26): el correo interno del pedido (alta: <paramref name="tipoCorreo"/> null; modificación: «Modificación»).
        /// Si falla algo al montarlo, ELMAH y el pedido sigue: ya está guardado.
        /// </summary>
        private static async Task EnviarCorreoPedidoSinFallar(GestorPresupuestos gestor, string tipoCorreo)
        {
            try
            {
                if (tipoCorreo == null)
                {
                    await gestor.EnviarCorreo().ConfigureAwait(true);
                }
                else
                {
                    await gestor.EnviarCorreo(tipoCorreo).ConfigureAwait(true);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Correo del pedido] No se ha podido montar o mandar el correo interno ({tipoCorreo ?? "Nuevo"}); " +
                    $"el pedido está guardado. {ex.Message}", ex));
            }
        }

        [HttpGet]
        [ResponseType(typeof(ResultadoPortes))]
        [Route("api/PedidosVenta/CalcularPortes")]
        public IHttpActionResult CalcularPortesPedido(string empresa, int pedido, bool anadirPortes = true)
        {
            var cabecera = db.CabPedidoVtas.Include(c => c.LinPedidoVtas)
                .SingleOrDefault(c => c.Empresa == empresa && c.Número == pedido);
            if (cabecera == null)
            {
                return NotFound();
            }

            var cliente = db.Clientes.SingleOrDefault(c =>
                c.Empresa == empresa && c.Nº_Cliente == cabecera.Nº_Cliente && c.Contacto == cabecera.Contacto);
            string codigoPostal = cliente?.CodPostal?.Trim() ?? "";

            bool esCanalExterno = EsCanalExternoParaPortes(cabecera.Serie, cabecera.Ruta, cabecera.LinPedidoVtas.Select(l => l.Forma_Venta));

            // Excluir líneas sobre-pedido (EstadoProducto != 0 y no parcial) y las que no cuentan para los portes (portes, reembolso,
            // cupón y cheque regalo). Incidencia 1537 (pedido 931694, 01/12/26): antes el cupón restaba y el detalle decía «faltan…».
            string productoCupon = Infraestructure.Cupones.ReglasCupon.ProductoCupon;
            decimal baseImponibleProductos = GestorPortes.BaseImponibleProductosGuardado(cabecera.LinPedidoVtas, productoCupon,
                ProductosChequeParaPortes(cabecera.LinPedidoVtas),
                CuponReduceBasePortes(cabecera.LinPedidoVtas, cabecera.Número, productoCupon));

            var input = new PedidoPortesInput
            {
                CodigoPostal = codigoPostal,
                Ruta = cabecera.Ruta?.Trim(),
                FormaPago = cabecera.Forma_Pago?.Trim(),
                PlazosPago = cabecera.PlazosPago?.Trim(),
                CCC = cabecera.CCC,
                PeriodoFacturacion = cabecera.Periodo_Facturacion?.Trim(),
                NotaEntrega = cabecera.NotaEntrega,
                EsCanalExterno = esCanalExterno,
                EsPrecioPublicoFinal = esCanalExterno &&
                    cliente?.Estado == Constantes.Clientes.Estados.PUBLICO_FINAL && cabecera.Vendedor?.Trim() == Constantes.Vendedores.VENDEDOR_GENERAL,
                Iva = cabecera.IVA?.Trim(),
                BaseImponibleProductos = baseImponibleProductos,
                AnadirPortes = DebeAnadirPortes(UsuarioPuedeSuprimirPortes(), anadirPortes, cabecera.LinPedidoVtas.FirstOrDefault()?.Almacén?.Trim()),
                NoCobrarComisionReembolso = cabecera.NoCobrarComisionReembolso,
                FechaPedido = cabecera.Fecha
            };

            var resultado = GestorPortes.CalcularPortes(input);
            return Ok(resultado);
        }

        /// <summary>
        /// Incidencia 1537: los productos de cheque regalo de las campañas, solo si el pedido lleva alguna línea de producto con importe
        /// negativo (la del cheque); si no, ni se leen. Si falla la lectura, ninguno (y ELMAH): el cálculo sigue como antes.
        /// </summary>
        private List<string> ProductosChequeParaPortes(IEnumerable<LinPedidoVta> lineas)
        {
            if (lineas == null || !lineas.Any(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Base_Imponible < 0))
            {
                return new List<string>();
            }
            try
            {
                return (new Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo(db).LeerCampanasSincrono()
                        ?? new List<Infraestructure.ChequesRegalo.CampanaCanjeChequeRegalo>())
                    .Select(c => c.Producto?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"[Portes, incidencia 1537] No se han podido leer los productos del cheque regalo: {ex.Message}", ex));
                return new List<string>();
            }
        }

        /// <summary>
        /// Incidencia 1537: el cupón del pedido reduce la base de los portes (Cupones.ReduceBasePortes). Solo se lee si el pedido lleva la
        /// línea del cupón; sin ella, sin la columna o si falla, no (lo de por defecto).
        /// </summary>
        private bool CuponReduceBasePortes(IEnumerable<LinPedidoVta> lineas, int pedido, string productoCupon)
        {
            if (lineas == null || !lineas.Any(l => Infraestructure.Cupones.ReglasCupon.EsLineaCupon(l.TipoLinea, l.Producto, productoCupon)))
            {
                return false;
            }
            try
            {
                return Models.Picking.RellenadorPickingService.LeerCuponUsado(db, pedido)?.ReduceBasePortes ?? false;
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"[Portes, incidencia 1537] No se ha podido leer el cupón del pedido {pedido}: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>Incidencia 1790: el cambio de entrega de una nota, con lo que ya sabe hacer el controlador.</summary>
        private Infraestructure.NotasEntrega.ServicioCambioEntregaNota ServicioDelCambioEntregaNota()
            => new Infraestructure.NotasEntrega.ServicioCambioEntregaNota(db, gestor)
            {
                LeerUsuario = principal => PermisosPedido.Usuario(principal),
                LeerPickingEnCurso = LeerPickingEnCurso ?? LeerPickingEnCursoDeBD,
                LeerAlmacenes = LeerAlmacenesPedido,
                EsCanalExterno = nota => EsCanalExternoParaPortes(nota.Serie, nota.Ruta, nota.LinPedidoVtas.Select(l => l.Forma_Venta)),
                BasePortes = (nota, vivas) =>
                {
                    string productoCupon = Infraestructure.Cupones.ReglasCupon.ProductoCupon;
                    List<string> productosCheque = ProductosChequeParaPortes(vivas);
                    bool cuponReduce = CuponReduceBasePortes(vivas, nota.Número, productoCupon);
                    return vivas.Where(l => ReglaBasePortes.Cuenta(l, productoCupon, productosCheque, cuponReduce)).Sum(l => l.Base_Imponible);
                }
            };

        /// <summary>
        /// NestoAPI#571: en el PUT, si «Recoge en tienda» cambia respecto a la ruta guardada, pone en el DTO la ruta nueva
        /// (las reglas, en <see cref="RecogeEnTienda"/>). Devuelve el texto del 400, o null. Solo lee el pedido (líneas,
        /// envíos, picking en curso) cuando hay cambio: sin la marca o con la misma, no cuesta nada.
        /// </summary>
        private async Task<string> AplicarRecogeEnTiendaAlModificar(PedidoVentaDTO pedido, CabPedidoVta cabPedidoVta)
        {
            bool? marcar = RecogeEnTienda.CambioAlModificar(pedido.RecogeEnTiendaRecibido,
                cabPedidoVta.NotaEntrega || pedido.notaEntrega, cabPedidoVta.Ruta);
            if (marcar == null)
            {
                return null;
            }
            List<LinPedidoVta> lineasGuardadas = db.LinPedidoVtas
                .Where(l => l.Empresa == pedido.empresa && l.Número == pedido.numero).ToList();
            List<EnviosAgencia> enviosPedido = db.EnviosAgencias
                .Where(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero).ToList();
            int? pickingEnCurso = await (LeerPickingEnCurso ?? LeerPickingEnCursoDeBD)(pedido.empresa, pedido.numero).ConfigureAwait(true);
            string motivoBloqueo = CambioAlmacenPedido.Motivo(lineasGuardadas, cabPedidoVta.NotaEntrega, enviosPedido, pickingEnCurso,
                RecogeEnTienda.PREFIJO_BLOQUEO);
            RecogeEnTienda.Resultado resultado = RecogeEnTienda.AlModificar(marcar.Value, pedido.Lineas, motivoBloqueo,
                () => RutaQueVale.Leer(db, pedido.empresa, pedido.cliente, pedido.contacto));
            if (resultado.Error != null)
            {
                return resultado.Error;
            }
            pedido.ruta = resultado.Ruta;
            return null;
        }

        /// <summary>
        /// Issue #218: decide si añadir portes combinando autorización, intención del cliente
        /// y regla de almacén. Lógica pura y testeable (la autorización se resuelve fuera).
        /// </summary>
        /// <param name="puedeSuprimirPortes">El usuario pertenece a Almacén o Compras (puede desmarcar).</param>
        /// <param name="anadirPortesSolicitado">Valor de la casilla "Añadir portes" enviado por el cliente.</param>
        /// <param name="almacen">Almacén de la primera línea del pedido.</param>
        internal static bool DebeAnadirPortes(bool puedeSuprimirPortes, bool anadirPortesSolicitado, string almacen)
        {
            // Si el usuario no está autorizado a suprimirlos, se fuerza a true (ignora el desmarcado del cliente).
            bool quiereAnadirPortes = !puedeSuprimirPortes || anadirPortesSolicitado;
            // REI/ALC nunca llevan portes aunque se pidan: la regla de almacén manda.
            return quiereAnadirPortes && !EsAlmacenSinPortes(almacen);
        }

        /// <summary>
        /// Pedido 932043 (Carlos 30/11/26: «Sí, crea esa regla»): ¿se protege el importe de la línea de portes de lo que mande quien
        /// guarda? Sí, salvo que pueda suprimir los portes (Almacén y Compras, la misma regla que <see cref="DebeAnadirPortes"/>) o
        /// que sea un pedido que no pasa por los portes automáticos: Reina y Alcobendas, Glovo o un canal externo (sus portes son suyos).
        /// </summary>
        internal static bool DebeProtegerImportePortes(bool puedeSuprimirPortes, string almacen, string ruta, bool esCanalExterno)
        {
            return !puedeSuprimirPortes && !EsAlmacenSinPortes(almacen) && ruta != Constantes.Pedidos.RUTA_GLOVO && !esCanalExterno;
        }

        /// <summary>
        /// NestoAPI#434: quita el dominio del usuario que mete el pedido ("NUEVAVISION\carlos" →
        /// "carlos"), que es como se guardan las claves en ParametrosUsuario. Null-safe, y si el
        /// usuario no lleva dominio devuelve el nombre entero (que es lo que se quiere): el
        /// IndexOf/Substring que había hacía lo mismo pero reventaba con usuario null.
        /// </summary>
        internal static string UsuarioSinDominio(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            int posicionBarra = usuario.IndexOf("\\");
            return posicionBarra >= 0 ? usuario.Substring(posicionBarra + 1) : usuario;
        }

        /// <summary>
        /// NestoAPI#434: guarda el último número de pedido del usuario, si tiene esa fila.
        /// UltNumPedidoVta es una comodidad de la UI de escritorio (reabrir el último pedido), así
        /// que el parámetro puede no existir y eso NO puede impedir crear el pedido.
        /// </summary>
        /// <summary>
        /// NestoAPI#636: devuelve al contador el número que este POST reservó si el pedido no se ha
        /// guardado. Solo si lo reservó él (un número que trae el DTO no es suyo). Nunca lanza: si la
        /// devolución falla, queda el hueco de siempre y el error original es el que manda.
        /// </summary>
        internal static bool DevolverNumeroPedidoNoGuardado(NVEntities db, int numero, bool numeroReservadoAqui)
        {
            if (!numeroReservadoAqui || numero <= 0)
            {
                return false;
            }
            try
            {
                return db.DevolverNumeroPedido(numero);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[NestoAPI#636] No se ha podido devolver el número de pedido {numero} al contador: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>
        /// 15/10/26 (Magan, pedido 928499): un efecto manual sin forma de pago (Nesto pone al primero la del cliente y, si
        /// no la tiene cargada, sale vacía; los siguientes copian del anterior) reventaba al guardar con una
        /// DbEntityValidationException («El campo FormaPago es obligatorio»). Sin forma de pago, la del pedido.
        /// </summary>
        internal static string FormaPagoDelEfecto(string formaPagoEfecto, string formaPagoPedido)
            => string.IsNullOrWhiteSpace(formaPagoEfecto) ? formaPagoPedido : formaPagoEfecto;

        internal static void GuardarUltimoNumeroPedido(ParametroUsuario parametroUsuario, int numeroPedido)
        {
            if (parametroUsuario == null)
            {
                return;
            }
            parametroUsuario.Valor = numeroPedido.ToString();
        }

        /// <summary>
        /// NestoAPI#434: datos sin los que PostPedidoVenta no puede funcionar. Devuelve null si el
        /// pedido está completo, o el mensaje de qué falta para responder un BadRequest.
        /// El método estaba escrito para un usuario empleado con ficha y daba por hechos todos
        /// estos campos; cuando alguno faltaba (un cliente final creando su pedido desde la app,
        /// un DTO mal construido) reventaba con una NullReferenceException a mitad del proceso,
        /// que ni dice qué falta ni distingue el fallo de datos del fallo del sistema.
        /// </summary>
        internal static string ValidarDatosObligatoriosPedido(PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return "No se ha recibido ningún pedido";
            }
            if (string.IsNullOrWhiteSpace(pedido.empresa))
            {
                return "El pedido tiene que llevar empresa";
            }
            if (string.IsNullOrWhiteSpace(pedido.cliente))
            {
                return "El pedido tiene que llevar cliente";
            }
            if (string.IsNullOrWhiteSpace(pedido.Usuario))
            {
                return "El pedido tiene que llevar el usuario que lo crea";
            }
            if (pedido.fecha == null)
            {
                return "El pedido tiene que llevar fecha";
            }
            // Carlos 11/08/23 (movido aquí en #434, junto al resto de datos obligatorios)
            if (string.IsNullOrWhiteSpace(pedido.formaPago) || string.IsNullOrWhiteSpace(pedido.plazosPago))
            {
                return "El pedido tiene que tener formas y plazos de pago";
            }
            if (pedido.Lineas == null || !pedido.Lineas.Any())
            {
                return "El pedido tiene que llevar alguna línea";
            }
            // El tipo de línea lo necesita CrearLineaVta para saber qué está insertando; si viene
            // nulo se detectaba mucho después, ya con las líneas construidas, y en el picking.
            LineaPedidoVentaDTO lineaSinTipo = pedido.Lineas.FirstOrDefault(l => l.tipoLinea == null);
            if (lineaSinTipo != null)
            {
                return $"La línea del producto {lineaSinTipo.Producto?.Trim()} no lleva tipo de línea";
            }
            // NestoAPI#684: fecha de entrega no anterior al 01/01/2000 (en el PUT se mira al principio del método)
            return ValidadorFechaEntrega.Validar(pedido.Lineas) ?? ValidarRangosLineas(pedido);
        }

        /// <summary>
        /// NestoAPI#449: los rangos que exige CK_LinPedidoVta (descuentos entre 0 y 1), comprobados
        /// antes de guardar. Un descuento del 500 % (DescuentoLinea = 5) acababa en un SqlException
        /// con el texto crudo de la restricción; ahora es un BadRequest que dice qué línea y cuánto.
        /// Devuelve null si todo está en rango. La usan el POST (vía ValidarDatosObligatoriosPedido)
        /// y el PUT.
        /// </summary>
        internal static string ValidarRangosLineas(PedidoVentaDTO pedido)
        {
            if (pedido?.Lineas == null)
            {
                return null;
            }
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                string error = ValidarRangoDescuento(linea, linea.DescuentoLinea, "un descuento")
                    ?? ValidarRangoDescuento(linea, linea.DescuentoProducto, "un descuento de producto")
                    ?? ValidarRangoDescuento(linea, linea.DescuentoEntidad, "un descuento de cliente")
                    ?? ValidarRangoDescuento(linea, linea.DescuentoPP, "un descuento por pronto pago");
                if (error != null)
                {
                    return error;
                }
            }
            return null;
        }

        private static string ValidarRangoDescuento(LineaPedidoVentaDTO linea, decimal descuento, string queDescuento)
        {
            if (descuento > 1)
            {
                return $"La línea del producto {linea.Producto?.Trim()} tiene {queDescuento} del {descuento:P0}: el máximo es el 100 %";
            }
            if (descuento < 0)
            {
                return $"La línea del producto {linea.Producto?.Trim()} tiene {queDescuento} negativo ({descuento:P0})";
            }
            return null;
        }

        /// <summary>
        /// NestoAPI#434: los maestros que se leen de la base de datos y luego se usan sin comprobar.
        /// Devuelve null si están todos, o el mensaje de cuál no existe.
        /// </summary>
        internal static string ValidarMaestrosPedido(PedidoVentaDTO pedido, PlazoPago plazoPago, Empresa empresa)
        {
            if (empresa == null)
            {
                return $"No existe la empresa {pedido.empresa?.Trim()}";
            }
            if (plazoPago == null)
            {
                return $"No existen los plazos de pago {pedido.plazosPago?.Trim()} en la empresa {pedido.empresa?.Trim()}";
            }
            return null;
        }

        /// <summary>
        /// Sugerencia 777: cada línea que no sea de texto necesita un Tipo de IVA que tenga el cliente. Antes, una línea
        /// de cuenta contable sin IVA (ingresos de YouTube, 70500009) reventaba en el Single de ParametrosIva con «La
        /// secuencia no contiene ningún elemento coincidente». Sin parámetros de IVA (cliente exento) no hay nada que validar.
        /// </summary>
        /// <summary>
        /// Novedad 1453 (Laura, 26/11/26, ingresos de YouTube): a cada línea de cuenta contable que llega SIN Tipo de IVA se le
        /// pone el de su cuenta en el plan de cuentas, si lo tiene. La que ya lo trae no se toca. Devuelve cuántas ha completado.
        /// </summary>
        internal static int CompletarIvaLineasDeCuenta(PedidoVentaDTO pedido, Func<string, string> ivaDeLaCuenta)
        {
            if (pedido?.Lineas == null || ivaDeLaCuenta == null)
            {
                return 0;
            }
            int completadas = 0;
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas.Where(l => l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE
                && string.IsNullOrWhiteSpace(l.iva) && !string.IsNullOrWhiteSpace(l.Producto)))
            {
                string iva = ivaDeLaCuenta(linea.Producto.Trim());
                if (!string.IsNullOrWhiteSpace(iva))
                {
                    linea.iva = iva.Trim();
                    completadas++;
                }
            }
            return completadas;
        }

        private string IvaDeLaCuentaSinFallar(string empresa, string cuenta)
        {
            try
            {
                return db.PlanCuentas.Where(c => c.Empresa == empresa && c.Nº_Cuenta == cuenta).Select(c => c.IVA).FirstOrDefault();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Novedad 1453] No se ha podido leer el Tipo de IVA de la cuenta {cuenta}: {ex.Message}", ex));
                return null;
            }
        }

        internal static string ValidarIvaLineas(PedidoVentaDTO pedido, IEnumerable<ParametrosIvaBase> parametrosIva)
        {
            if (pedido?.Lineas == null || parametrosIva == null || !parametrosIva.Any())
            {
                return null;
            }
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas.Where(l => l.tipoLinea != Constantes.TiposLineaVenta.TEXTO))
            {
                string queLinea = linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                    ? $"La línea del producto {linea.Producto?.Trim()}"
                    : $"La línea de la cuenta {linea.Producto?.Trim()}";
                if (!string.IsNullOrWhiteSpace(linea.texto))
                {
                    queLinea += $" («{linea.texto.Trim()}»)";
                }
                if (string.IsNullOrWhiteSpace(linea.iva))
                {
                    return linea.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE
                        ? $"{queLinea} no tiene Tipo de IVA, y la cuenta tampoco lo tiene puesto en el plan de cuentas. Avise a Informática para que se lo ponga a la cuenta y vuelva a crear el pedido."
                        : $"{queLinea} no tiene Tipo de IVA. Póngale el que corresponda (por ejemplo, G21) y vuelva a crear el pedido.";
                }
                if (!parametrosIva.Any(p => p.CodigoIvaProducto == linea.iva.Trim()))
                {
                    return $"{queLinea} tiene el Tipo de IVA {linea.iva.Trim()}, que no existe para el IVA de este cliente. Corríjalo y vuelva a crear el pedido.";
                }
            }
            return null;
        }

        /// <summary>
        /// Issue #218: ¿el usuario actual (Almacén o Compras) está autorizado a suprimir portes?
        /// </summary>
        private bool UsuarioPuedeSuprimirPortes()
        {
            return User.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS);
        }

        private static bool EsAlmacenSinPortes(string almacen)
        {
            return almacen == Constantes.Almacenes.REINA ||
                   almacen == Constantes.Almacenes.ALCOBENDAS;
        }

        /// <summary>
        /// Issue Nesto#349 Fase 3a: pedidos de venta originados en un canal externo (Amazon,
        /// TiendaOnline…) en un rango de fechas. El cliente desktop guarda el identificador
        /// del pedido del canal en la primera línea del campo Comentarios; aquí se extrae
        /// con <see cref="ExtraerAmazonOrderId"/> y se expone como <c>CanalOrderId</c> en el
        /// DTO para que el cliente de cuadre lo pueda usar como clave de matching.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/PorCanalExterno")]
        [ResponseType(typeof(List<Models.PedidosVenta.ResumenPedidoVentaCanalExternoDTO>))]
        public async Task<IHttpActionResult> GetPedidosPorCanalExterno(
            string empresa, string canal, DateTime desde, DateTime hasta)
        {
            if (string.IsNullOrWhiteSpace(canal) ||
                !string.Equals(canal, "Amazon", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest($"Canal '{canal}' no soportado todavía. Solo 'Amazon'.");
            }

            // Cliente Amazon en Nesto: 32624.
            const string CLIENTE_AMAZON = "32624";

            var pedidos = await db.CabPedidoVtas
                .Where(p => p.Empresa == empresa
                    && p.Nº_Cliente == CLIENTE_AMAZON
                    && p.Fecha.HasValue
                    && p.Fecha >= desde
                    && p.Fecha <= hasta)
                .Select(p => new { p.Empresa, p.Número, p.Fecha, p.Nº_Cliente, p.Comentarios })
                .ToListAsync();

            var resultado = pedidos
                .Select(p => new Models.PedidosVenta.ResumenPedidoVentaCanalExternoDTO
                {
                    Empresa = p.Empresa?.Trim(),
                    Numero = p.Número,
                    Fecha = p.Fecha ?? DateTime.MinValue,
                    Cliente = p.Nº_Cliente?.Trim(),
                    CanalOrderId = ExtraerAmazonOrderId(p.Comentarios)
                })
                .ToList();

            return Ok(resultado);
        }

        /// <summary>
        /// Extrae el AmazonOrderId (formato 123-4567890-1234567) del texto indicado. Devuelve
        /// <c>null</c> si no se encuentra ningún identificador con el patrón esperado. El helper
        /// real vive en ServicioFacturasAmazon (NestoAPI#366); aquí solo se delega.
        /// </summary>
        public static string ExtraerAmazonOrderId(string texto)
            => Infraestructure.CanalesExternos.Amazon.ServicioFacturasAmazon.ExtraerAmazonOrderId(texto);

        /// <summary>
        /// Obtiene los documentos de impresión para un pedido ya facturado.
        /// Genera PDFs con las copias y bandeja apropiadas según el tipo de ruta.
        /// Endpoint para ser usado desde AgenciasViewModel y otros lugares donde se necesite
        /// imprimir documentos con la misma lógica que la facturación de rutas.
        /// </summary>
        /// <param name="empresa">Empresa del pedido</param>
        /// <param name="numeroPedido">Número del pedido</param>
        /// <param name="numeroFactura">Número de factura (opcional, null o "FDM" si es fin de mes)</param>
        /// <param name="numeroAlbaran">Número de albarán (opcional)</param>
        /// <returns>Documentos listos para imprimir con PDFs, copias y bandeja</returns>
        [HttpGet]
        [ResponseType(typeof(DocumentosImpresionPedidoDTO))]
        [Route("api/PedidosVenta/{empresa}/{numeroPedido}/DocumentosImpresion")]
        public async Task<IHttpActionResult> ObtenerDocumentosImpresion(
            string empresa,
            int numeroPedido,
            string numeroFactura = null,
            int? numeroAlbaran = null)
        {
            try
            {
                // Carlos 25/11/26: «No se puede imprimir en ningún caso». Ni la empresa espejo, ni un pedido sin IVA, ni una factura
                // de una serie sin descarga (LA REGLA de los documentos que no salen): 200 sin documentos y el mensaje único, para
                // que el cobro en caja de Nesto siga (solo deja de imprimirse). El packing (PasosDocumentosEnPapelApi) no pasa por aquí.
                string noSeImprime = ReglaDocumentoNoDescargable.EsEmpresaEspejo(empresa)
                    ? ReglaDocumentoNoDescargable.DocumentoQueNoSeImprime(empresa, true, numeroPedido, numeroFactura, numeroAlbaran)
                    : await DocumentoQueNoSeImprimeAsync(empresa, numeroPedido, numeroFactura, numeroAlbaran).ConfigureAwait(false);
                if (noSeImprime != null)
                {
                    return Ok(new DocumentosImpresionPedidoDTO { Mensaje = ReglaDocumentoNoDescargable.Mensaje(noSeImprime) });
                }

                // Crear el gestor con todas sus dependencias
                var servicioAlbaranes = new ServicioAlbaranesVenta();
                var servicioFacturas = new ServicioFacturas();  // No recibe parámetros, crea su propio NVEntities
                var gestorFacturas = new GestorFacturas(servicioFacturas);  // Recibe IServicioFacturas, no db
                var servicioTraspaso = new ServicioTraspasoEmpresa(db);
                var servicioNotasEntrega = new ServicioNotasEntrega(db);
                var servicioExtractoRuta = new ServicioExtractoRuta(db);

                var gestorFacturacionRutas = new GestorFacturacionRutas(
                    db,
                    servicioAlbaranes,
                    servicioFacturas,
                    gestorFacturas,
                    servicioTraspaso,
                    servicioNotasEntrega,
                    servicioExtractoRuta
                );

                var documentos = await gestorFacturacionRutas.ObtenerDocumentosImpresion(
                    empresa,
                    numeroPedido,
                    numeroFactura,
                    numeroAlbaran);

                return Ok(documentos);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error en ObtenerDocumentosImpresion: {ex.Message}");
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter
                return InternalServerError(ex);
            }
        }

        /// <summary>El IVA guardado de la cabecera (sustituible en tests). Null si el pedido no existe.</summary>
        internal Func<string, int, Task<CabPedidoVta>> LeerCabeceraDocumentosImpresion
        {
            get => leerCabeceraDocumentosImpresion ?? (async (e, n) => await db.CabPedidoVtas.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Empresa == e && p.Número == n).ConfigureAwait(false));
            set => leerCabeceraDocumentosImpresion = value;
        }
        private Func<string, int, Task<CabPedidoVta>> leerCabeceraDocumentosImpresion;

        private async Task<string> DocumentoQueNoSeImprimeAsync(string empresa, int numeroPedido, string numeroFactura, int? numeroAlbaran)
        {
            CabPedidoVta cab = await LeerCabeceraDocumentosImpresion(empresa, numeroPedido).ConfigureAwait(false);
            // Sin pedido no se da por «sin IVA»: sigue su camino y da su 400 de siempre («No se encontró el pedido…»)
            bool pedidoNoSale = cab != null && ReglaDocumentoNoDescargable.NoSeSirvePedido(empresa, cab.IVA);
            return ReglaDocumentoNoDescargable.DocumentoQueNoSeImprime(empresa, pedidoNoSale, numeroPedido, numeroFactura, numeroAlbaran);
        }

        /// <summary>
        /// Verifica si los comentarios de un pedido indican que se debe imprimir documento físico.
        /// Útil para auto-marcar el checkbox de impresión en AgenciasViewModel.
        /// Busca frases como "factura física", "factura en papel", "albarán físico".
        /// </summary>
        /// <param name="comentarios">Comentarios del pedido</param>
        /// <returns>True si los comentarios indican impresión física</returns>
        [HttpGet]
        [Route("api/PedidosVenta/DebeImprimirDocumento")]
        public IHttpActionResult DebeImprimirDocumento(string comentarios)
        {
            // Crear una instancia temporal del gestor para usar su método
            var servicioAlbaranes = new ServicioAlbaranesVenta();
            var servicioFacturas = new ServicioFacturas();
            var gestorFacturas = new GestorFacturas(servicioFacturas);
            var servicioTraspaso = new ServicioTraspasoEmpresa(db);
            var servicioNotasEntrega = new ServicioNotasEntrega(db);
            var servicioExtractoRuta = new ServicioExtractoRuta(db);

            var gestorFacturacionRutas = new GestorFacturacionRutas(
                db,
                servicioAlbaranes,
                servicioFacturas,
                gestorFacturas,
                servicioTraspaso,
                servicioNotasEntrega,
                servicioExtractoRuta
            );

            bool debeImprimir = gestorFacturacionRutas.DebeImprimirDocumento(comentarios);
            return Ok(debeImprimir);
        }

        /// <summary>
        /// Decide si el PUT puede modificar el pedido. Permitido en dos casos:
        ///  1) Hay líneas plenamente modificables (pendientes): modificación normal de siempre.
        ///  2) Es un cambio SOLO de cabecera (p.ej. el CCC de un pedido Recibo) sobre un pedido
        ///     cuyas líneas están todas en albarán. Las líneas en albarán NO se pueden tocar.
        /// </summary>
        internal static bool PuedeModificarsePedido(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido)
        {
            return PedidoTieneLineasPendientes(cabPedidoVta.LinPedidoVtas)
                || EsCambioSoloCabeceraEnAlbaran(cabPedidoVta, pedido)
                // Novedad 1365: una nota de entrega ya procesada (líneas -2) admite cambios solo de cabecera (nunca si hay algo facturado)
                || (cabPedidoVta.NotaEntrega
                    && cabPedidoVta.LinPedidoVtas.All(l => l.Estado < Constantes.EstadosLineaVenta.FACTURA)
                    && EsCambioSoloCabeceraEnNotaEntrega(cabPedidoVta, pedido));
        }

        /// <summary>
        /// Novedad 1365 (Carlos 19/11/26): ¿el PUT de una NOTA DE ENTREGA solo toca la cabecera? Ni cliente, contacto, IVA ni DescuentoPP
        /// (se propagan a las líneas), ni líneas nuevas, ni líneas que faltan (las de albarán o factura que no vienen se conservan, como
        /// siempre), ni cambios de producto, texto, precio, cantidad, descuentos, aplicar descuento o fecha de entrega. Lo que un cliente
        /// viejo manda vacío no cuenta como cambio: la fecha sin informar (default) ni el almacén vacío. PURA.
        /// </summary>
        internal static bool EsCambioSoloCabeceraEnNotaEntrega(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido)
            => Infraestructure.NotasEntrega.ReglaCambioEntregaNota.CambioNoAdmitido(cabPedidoVta, pedido, toleraEntrega: false) == null;

        /// <summary>
        /// Conjunto de líneas que SIEMPRE permitió modificar el pedido (sin cambios respecto al
        /// comportamiento histórico): presupuesto, pendiente y en curso. NO incluye nota de
        /// entrega (-2), albarán (2) ni factura (4).
        /// </summary>
        internal static bool PedidoTieneLineasPendientes(IEnumerable<LinPedidoVta> lineas)
        {
            return lineas.Any(l =>
                (l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                || l.Estado == Constantes.EstadosLineaVenta.PRESUPUESTO);
        }

        /// <summary>
        /// Indica si el cambio es SOLO de cabecera sobre un pedido totalmente en albarán, lo
        /// único que añadimos respecto al comportamiento anterior. Se exige que TODAS las líneas
        /// estén en albarán (ni pendientes, ni nota de entrega, ni factura) y que el cambio NO
        /// afecte a las líneas: no puede cambiar cliente, contacto ni IVA (se propagan a las
        /// líneas) ni añadir líneas nuevas. Las bajas y los cambios de cantidad sobre líneas en
        /// albarán ya los rechaza el bucle de líneas con su propio mensaje.
        /// </summary>
        internal static bool EsCambioSoloCabeceraEnAlbaran(CabPedidoVta cabPedidoVta, PedidoVentaDTO pedido)
        {
            var lineas = cabPedidoVta.LinPedidoVtas;
            if (lineas == null || !lineas.Any())
            {
                return false;
            }
            if (!lineas.All(l => l.Estado == Constantes.EstadosLineaVenta.ALBARAN))
            {
                return false;
            }

            if ((cabPedidoVta.Nº_Cliente ?? "").Trim() != (pedido.cliente ?? "").Trim())
            {
                return false;
            }
            if ((cabPedidoVta.Contacto ?? "").Trim() != (pedido.contacto ?? "").Trim())
            {
                return false;
            }
            if (IvaCambia(cabPedidoVta.IVA, pedido.iva))
            {
                return false;
            }
            // No se permite añadir líneas nuevas a un pedido en albarán.
            if (pedido.Lineas != null && pedido.Lineas.Any(l => l.id == 0))
            {
                return false;
            }

            return true;
        }

        private static bool IvaCambia(string ivaCabecera, string ivaPedido)
        {
            return (ivaCabecera == null && ivaPedido != null) ||
                   (ivaCabecera != null && ivaPedido == null) ||
                   (ivaCabecera != null && ivaPedido != null && ivaCabecera.Trim() != ivaPedido.Trim());
        }

        private void errorPersonalizado(string mensajePersonalizado)
        {
            var message = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent(mensajePersonalizado)
            };
            var ex = new HttpResponseException(message);
            throw ex;
        }

        // Carlos 09/12/25: Issue #253/#52 - Endpoint para obtener lista de almacenes desde la BD
        // GET: api/PedidosVenta/Almacenes
        [HttpGet]
        [Route("api/PedidosVenta/Almacenes")]
        public async Task<IHttpActionResult> GetAlmacenes(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            return Ok(await LeerAlmacenesPedido(empresa).ConfigureAwait(false));
        }

        /// <summary>Los almacenes que se pueden elegir en un pedido.</summary>
        private async Task<List<AlmacenDTO>> LeerAlmacenesPedido(string empresa)
        {
            string consulta = @"
                SELECT
                    RTRIM(Número) AS Codigo,
                    RTRIM(Descripción) AS Nombre,
                    ISNULL(AlmacénFicticio, 0) AS EsFicticio,
                    ISNULL(PermitirNegativo, 0) AS PermiteNegativo
                FROM Almacenes
                WHERE Empresa = @p0 AND Estado >= 0
                ORDER BY AlmacénFicticio, PermitirNegativo, Número";

            var almacenes = await db.Database.SqlQuery<AlmacenDTO>(consulta, empresa).ToListAsync().ConfigureAwait(false);
            // NestoAPI#902: el almacén de incompletos no se elige en un pedido (sus unidades se mueven desde Productos incompletos)
            return QuitarAlmacenIncompletos(almacenes, Infraestructure.ProductosIncompletos.GuardaAlmacenIncompletos.Codigo());
        }

        /// <summary>NestoAPI#902 (pura): la lista sin el almacén de incompletos.</summary>
        internal static List<AlmacenDTO> QuitarAlmacenIncompletos(List<AlmacenDTO> almacenes, string codigoIncompletos)
        {
            return (almacenes ?? new List<AlmacenDTO>())
                .Where(a => !Infraestructure.ProductosIncompletos.GuardaAlmacenIncompletos.EsElDeIncompletos(a?.Codigo, codigoIncompletos))
                .ToList();
        }

        // Carlos 09/12/25: Issue #245 - Endpoint para obtener lista de series de facturación
        // GET: api/PedidosVenta/Series
        // Verifactu #39 (20/08/26): series OFRECIDAS para pedidos nuevos. VC eliminada (nunca
        // llegó a existir en la BD) y DV retirada (deja de usarse; sus abonos futuros van por
        // la serie rectificativa RV). Los pedidos/facturas DV históricos no se tocan: esta
        // lista solo gobierna qué series se pueden ELEGIR al crear un pedido. Las series
        // rectificativas (RV/RC) tampoco se ofrecen: se asignan solas al copiar en negativo.
        [HttpGet]
        [Route("api/PedidosVenta/Series")]
        public IHttpActionResult GetSeries()
        {
            var series = new List<SerieDTO>
            {
                new SerieDTO { Codigo = "NV", Nombre = "Nueva Visión" },
                new SerieDTO { Codigo = "CV", Nombre = "Cursos" },
                new SerieDTO { Codigo = "UL", Nombre = "Unión Láser" }
            };

            return Ok(series);
        }

        // NestoAPI#352: grupos de producto para elegir por cuál comisiona una línea de
        // inmovilizado (Nesto lo pregunta al guardar el pedido). Salen de la tabla
        // GruposProducto (no está en el EDMX): si mañana hay un grupo nuevo, aparece solo.
        [HttpGet]
        [Route("api/PedidosVenta/GruposProducto")]
        [ResponseType(typeof(List<GrupoProductoDTO>))]
        public async Task<IHttpActionResult> GetGruposProducto(string empresa = "1")
        {
            List<GrupoProductoDTO> grupos = await db.Database.SqlQuery<GrupoProductoDTO>(
                "SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Nombre " +
                "FROM GruposProducto WHERE Empresa = @p0 ORDER BY [Número]",
                new System.Data.SqlClient.SqlParameter("@p0", empresa)).ToListAsync().ConfigureAwait(false);
            return Ok(grupos);
        }

        // NestoAPI#176: validación server-side de servirJunto al crear/modificar pedido.
        // Cierra los agujeros de "orden de operaciones" que el validador cliente no puede
        // cubrir: desmarcar servirJunto primero y luego añadir MMP/bonificado, o bypass
        // en pedido-venta de NestoApp. Sólo se ejecuta si servirJunto=false; si está
        // marcado no hay nada que validar.
        //
        // Devuelve null si la validación es irrelevante o pasa; un ValidarServirJuntoResponse
        // con PuedeDesmarcar=false si hay que rechazar la operación.
        /// <summary>NestoAPI#482: lector del parámetro ModoServicioPorDefecto (sustituible en tests).</summary>
        internal ILectorParametrosUsuario LectorParametros { get; set; } = new LectorParametrosUsuario();

        /// <summary>
        /// El modo con el que nace un pedido que no lo informa: el parámetro ModoServicioPorDefecto del
        /// usuario que crea el pedido (hereda de «(defecto)») o, si falta o falla, ModosServicio.POR_DEFECTO.
        /// </summary>
        internal byte ModoServicioPorDefecto()
        {
            return ModoServicioForzadoPorParametro() ?? Constantes.Pedidos.ModosServicio.POR_DEFECTO;
        }

        /// <summary>
        /// NestoAPI#506: el modo que el usuario FUERZA con el parámetro ModoServicioPorDefecto (1..4), o
        /// null si el parámetro falta, vale "0" (según stock) o no es válido. Un fallo al leerlo cuenta
        /// como «según stock».
        /// </summary>
        internal byte? ModoServicioForzadoPorParametro()
        {
            try
            {
                string usuario = User?.Identity?.Name;
                if (string.IsNullOrWhiteSpace(usuario))
                {
                    usuario = Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO;
                }
                string valor = LectorParametros?.LeerParametro(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, Constantes.ParametrosUsuario.MODO_SERVICIO_POR_DEFECTO);
                return Constantes.Pedidos.ModosServicio.ParsearModoForzado(valor);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>NestoAPI#506: lector de stocks para la sugerencia de modo (sustituible en tests).</summary>
        internal Func<IGestorStocks> Stocks { get; set; } = () => new GestorStocks();

        /// <summary>
        /// NestoAPI#606 (kits, Carlos 13/10/26): de dónde lee la sugerencia del modo de servicio los kits que se pueden
        /// desmontar en Algete (sustituible en tests). Sin sustituir, solo con el lector de stocks real: con un doble de
        /// <see cref="Stocks"/> (tests) no se va a la BD a por los kits.
        /// </summary>
        internal Func<IFuenteKitsModoServicio> FuenteKits { get; set; }

        private IFuenteKitsModoServicio KitsParaSugerir()
            => FuenteKits != null ? FuenteKits() : (Stocks() is GestorStocks ? new FuenteKitsModoServicioSql() : null);

        /// <summary>
        /// NestoAPI#506: el modo con el que nace un pedido que no lo informa: el que fuerce el parámetro
        /// del usuario o, si no hay, el que dicta el stock real del pedido (<see cref="SugeridorModoServicio"/>).
        /// </summary>
        /// <summary>NestoAPI#518: rechaza el modo elegido al crear si no tiene sentido; un fallo al leer el stock no bloquea.</summary>
        internal void ComprobarModoServicioAlCrear(PedidoVentaDTO pedido)
        {
            try
            {
                byte? corregido = ValidadorModoServicio.ComprobarAlCrear(pedido, Stocks());
                if (corregido.HasValue)
                {
                    AplicarModoCorregido(pedido, corregido.Value);
                }
                // Sugerencia 1340: el modo 6 solo con algo pendiente con lo que juntarse (y con el script lanzado).
                if (Constantes.Pedidos.ModosServicio.EsJuntoConLoPendiente(pedido.modoServicio))
                {
                    ComprobarJuntoConPendiente(pedido, Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE, null);
                }
            }
            catch (ModoServicioNoPermitidoException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#518: no se pudo comprobar el modo de servicio al crear; se deja pasar ({ex.Message})", ex));
            }
        }

        /// <summary>NestoAPI#518: rechaza un CAMBIO de modo que no tiene sentido; un fallo al leer el stock no bloquea.</summary>
        internal void ComprobarModoServicioAlModificar(PedidoVentaDTO pedido, byte modoEfectivoAnterior)
        {
            try
            {
                byte nuevo = Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto);
                byte? corregido = ValidadorModoServicio.ComprobarAlModificar(pedido, modoEfectivoAnterior, nuevo, Stocks());
                if (corregido.HasValue)
                {
                    AplicarModoCorregido(pedido, corregido.Value);
                }
                // Sugerencia 1340: solo al ENTRAR en el 6 (quien devuelve el 6 que leyó no se rechaza aunque ya no quede nada).
                ComprobarJuntoConPendiente(pedido, Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto), modoEfectivoAnterior);
            }
            catch (ModoServicioNoPermitidoException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#518: no se pudo comprobar el modo de servicio al modificar; se deja pasar ({ex.Message})", ex));
            }
        }

        /// <summary>Sugerencia 1340: 400 (MODO_SERVICIO_NO_PERMITIDO, con «Todo junto» como alternativa) si el pedido no puede entrar en el modo 6.</summary>
        private void ComprobarJuntoConPendiente(PedidoVentaDTO pedido, byte modoEfectivoNuevo, byte? modoEfectivoAnterior)
        {
            string motivo = JuntoConPendiente.MotivoAlEntrar(pedido, modoEfectivoNuevo, modoEfectivoAnterior);
            if (motivo != null)
            {
                byte alternativa = Constantes.Pedidos.ModosServicio.TODO_JUNTO;
                throw new ModoServicioNoPermitidoException(motivo, alternativa, Constantes.Pedidos.ModosServicio.Nombre(alternativa),
                    new[] { alternativa }, pedido.empresa, pedido.numero == 0 ? (int?)null : pedido.numero);
            }
        }

        /// <summary>
        /// Sugerencia 1340 (decisión 7): en modo 6 los portes se miran sobre lo que viaja junto. La base de lo pendiente con lo que se junta
        /// se suma a la del pedido para el mínimo; si lo pendiente ya lleva portes, este pedido no los añade (se cobran una vez). Lo que ya
        /// lleva lo pendiente no se toca (ni se devuelve ni se duplica). Fuera del modo 6, la base tal cual.
        /// </summary>
        private decimal BasePortesConLoPendiente(PedidoVentaDTO pedido, decimal baseImponibleProductos, ref bool anadirPortes)
        {
            (decimal basePendiente, bool yaLlevaPortes) = JuntoConPendiente.PortesDeLoPendiente(pedido);
            if (yaLlevaPortes)
            {
                anadirPortes = false;
            }
            return baseImponibleProductos + basePendiente;
        }

        /// <summary>NestoAPI#518: en tienda el modo no se rechaza, se corrige al único permitido (2).</summary>
        private static void AplicarModoCorregido(PedidoVentaDTO pedido, byte modo)
        {
            pedido.modoServicio = modo;
            pedido.servirJunto = Constantes.Pedidos.ModosServicio.EsTodoJunto(modo);
            // Incidencia 1460: para que, si luego falla «Servir junto», el mensaje no hable como si el usuario hubiera elegido este modo.
            pedido.ModoCorregidoPorTienda = true;
        }

        /// <summary>
        /// NestoAPI#704: la última sugerencia que calculó <see cref="ModoServicioAlCrear"/> (ya con el parámetro forzado aplicado), para
        /// registrarla con el pedido recién creado. Null si no se ha calculado o falló.
        /// </summary>
        internal SugeridorModoServicio.Sugerencia SugerenciaAlCrear { get; private set; }

        internal byte ModoServicioAlCrear(PedidoVentaDTO pedido)
        {
            byte? forzado = ModoServicioForzadoPorParametro();
            SugerenciaAlCrear = null;
            try
            {
                SugeridorModoServicio.Sugerencia sugerencia = SugeridorModoServicio.Sugerir(pedido, Stocks(), KitsParaSugerir());
                // NestoAPI#518: el modo forzado por parámetro solo si tiene sentido para el pedido (en tienda, siempre 2).
                SugerenciaAlCrear = forzado.HasValue ? SugeridorModoServicio.AplicarForzado(sugerencia, forzado.Value) : sugerencia;
                return SugerenciaAlCrear.Modo;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#506: no se pudo sugerir el modo de servicio del pedido; se aplica el defecto ({ex.Message})", ex));
                return forzado ?? Constantes.Pedidos.ModosServicio.POR_DEFECTO;
            }
        }

        internal async Task<ValidarServirJuntoResponse> ValidarServirJuntoDesdePedidoAsync(
            PedidoVentaDTO pedido, CabPedidoVta pedidoGuardado = null)
        {
            if (pedido == null || pedido.servirJunto || pedido.Lineas == null)
            {
                return null;
            }

            // Sólo miramos líneas no despachadas: presupuesto, pendiente o en curso.
            // Las ya albaranadas/facturadas están servidas, no pueden "quedar pendientes".
            var lineasRelevantes = pedido.Lineas
                .Where(l => l.tipoLinea == TIPO_LINEA_PRODUCTO
                         && !string.IsNullOrWhiteSpace(l.Producto)
                         && l.Cantidad > 0
                         && l.estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .ToList();

            if (!lineasRelevantes.Any())
            {
                return null;
            }

            var almacen = lineasRelevantes.First().almacen?.Trim();
            if (string.IsNullOrEmpty(almacen))
            {
                return null;
            }

            // Marcamos como candidato a bonificado Ganavisiones toda línea a 0€ sin
            // oferta. El servicio confirma contra la tabla Ganavision y descarta los
            // falsos positivos (MMP, regalos por importe, etc.).
            var lineasRequest = lineasRelevantes.Select(l => new ProductoBonificadoConCantidadRequest
            {
                ProductoId = l.Producto.Trim(),
                Cantidad = l.Cantidad,
                EsBonificadoGanavisiones = l.BaseImponible == 0 && (l.oferta == null || l.oferta == 0)
            }).ToList();

            // NestoAPI#470: si el pedido YA estaba con "servir junto" desmarcado, solo se comprueba
            // lo que empeora la situacion. Antes se revalidaba el pedido entero en cada guardado, y
            // uno que ya llevaba dentro una muestra sin stock quedaba bloqueado para cualquier
            // cambio, tuviera o no que ver (pedido 925807: la casilla llevaba desmarcada desde las
            // 11:12 y cada intento de ampliar volvia a chocar con ella).
            // El agujero de #176 sigue cerrado: la muestra anadida DESPUES de desmarcar es una
            // linea nueva y si se valida. Y cuando el guardado cambia la casilla, se comprueba todo.
            if (pedidoGuardado != null && !pedidoGuardado.ServirJunto)
            {
                lineasRequest = LineasQueEmpeoranElServirJunto(lineasRequest, pedidoGuardado.LinPedidoVtas);
                if (!lineasRequest.Any())
                {
                    return null;
                }
            }

            var request = new ValidarServirJuntoRequest
            {
                Almacen = almacen,
                // NestoAPI#469: sin el número de pedido, CalcularStockBase cuenta como pendiente de
                // entregar las líneas del propio pedido y la muestra que se quiere servir compite
                // contra su propia reserva (pedido 925807: stock 26, pendiente 26, de los cuales 4
                // eran suyos → disponible 0 y denegado con stock de sobra). La pantalla sí mandaba
                // el número, así que validaba OK y luego el guardado lo rechazaba. Al CREAR todavía
                // no hay número: va null y no se excluye nada, como antes (NestoAPI#262).
                Pedido = pedido.numero != 0 ? pedido.numero : (int?)null,
                LineasPedido = lineasRequest,
                // NestoAPI#482: el mensaje nombra el modo al que se quiere pasar el pedido (ya normalizado)
                ModoServicio = pedido.modoServicio,
                // Incidencia 1460: el modo lo cambió la API por ser de tienda; el mensaje lo dice.
                ModoCorregidoPorTienda = pedido.ModoCorregidoPorTienda
            };

            var resultado = await servicioValidarServirJunto.Validar(request).ConfigureAwait(false);
            return resultado.PuedeDesmarcar ? null : resultado;
        }

        /// <summary>
        /// Incidencia 1460 (Sancho; OK de Carlos 25/11/26): la validación de «Servir junto» del guardado y, si la deniega
        /// <c>ValidadorMaterialPromocional</c> en un pedido de TIENDA (interruptor <see cref="GestorMuestrasSinStock.CLAVE"/> encendido, ni
        /// presupuesto ni nota), quita del DTO lo que no hay (<see cref="Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda"/>, la regla del
        /// picking) y vuelve a validar (los regalos sin stock siguen frenando como siempre). Lo quitado va a <paramref name="quitadas"/> para el
        /// aviso y el rastro. Devuelve lo mismo que <see cref="ValidarServirJuntoDesdePedidoAsync"/>: null si se puede guardar.
        /// </summary>
        internal async Task<ValidarServirJuntoResponse> ValidarServirJuntoQuitandoMuestrasDeTiendaAsync(PedidoVentaDTO pedido, CabPedidoVta pedidoGuardado,
            Func<LineaPedidoVentaDTO, bool> sePuedeTocar, List<Infraestructure.PedidosVenta.MuestraQuitadaTienda> quitadas)
        {
            ValidarServirJuntoResponse falla = await ValidarServirJuntoDesdePedidoAsync(pedido, pedidoGuardado).ConfigureAwait(false);
            if (falla == null || !falla.DenegadoPorMuestras)
            {
                return falla;
            }
            // El almacén que ha validado: el de la primera línea que cuenta (como ValidarServirJuntoDesdePedidoAsync)
            string almacen = pedido.Lineas.Where(Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.LineaCuenta)
                .Select(l => l.almacen?.Trim()).FirstOrDefault();
            if (!Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.SeAplica(pedido, almacen, GestorMuestrasSinStock.Activo))
            {
                return falla;
            }
            HashSet<string> muestras = await ProductosMuestraDelPedido(pedido).ConfigureAwait(false);
            Infraestructure.PedidosVenta.ResultadoMuestrasSinStockTienda resultado = Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda
                .Decidir(pedido.Lineas, falla.ProductosProblematicos, muestras, sePuedeTocar);
            if (resultado.Motivo != null)
            {
                if (resultado.SoloMuestras)
                {
                    falla.Mensaje = $"{falla.Mensaje} {resultado.Motivo}";
                }
                return falla;
            }
            Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.Aplicar(pedido, resultado);
            ValidarServirJuntoResponse otra = await ValidarServirJuntoDesdePedidoAsync(pedido, pedidoGuardado).ConfigureAwait(false);
            if (otra != null)
            {
                return otra; // p. ej. un regalo sin stock: el 400 de siempre (no se guarda nada, el DTO da igual)
            }
            quitadas?.AddRange(resultado.Quitadas);
            return null;
        }

        /// <summary>Incidencia 1460: en el PUT solo se quita o reduce una muestra nueva o pendiente sin picking, en un pedido sin picking.</summary>
        internal static bool SePuedeQuitarMuestraAlModificar(LineaPedidoVentaDTO linea, IEnumerable<LinPedidoVta> lineasGuardadas)
        {
            if (linea == null)
            {
                return false;
            }
            List<LinPedidoVta> guardadas = (lineasGuardadas ?? Enumerable.Empty<LinPedidoVta>()).ToList();
            if (guardadas.Any(l => l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && (l.Picking ?? 0) > 0))
            {
                return linea.id == 0; // con picking en el pedido, solo lo que se está añadiendo ahora
            }
            if (linea.id == 0)
            {
                return true;
            }
            LinPedidoVta guardada = guardadas.FirstOrDefault(l => l.Nº_Orden == linea.id);
            return guardada != null && guardada.Estado == Constantes.EstadosLineaVenta.PENDIENTE && (guardada.Picking ?? 0) == 0
                && linea.estado == Constantes.EstadosLineaVenta.PENDIENTE && linea.picking == 0;
        }

        /// <summary>Incidencia 1460: los productos MMP del pedido (una consulta), para saber si queda algo más que muestras.</summary>
        private async Task<HashSet<string>> ProductosMuestraDelPedido(PedidoVentaDTO pedido)
        {
            List<string> ids = pedido.Lineas.Where(Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.LineaCuenta)
                .Select(l => l.Producto.Trim()).Distinct().ToList();
            List<string> mmp = await db.Productos
                .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && ids.Contains(p.Número) && p.SubGrupo == Constantes.Productos.SUBGRUPO_MUESTRAS)
                .Select(p => p.Número)
                .ToListAsync().ConfigureAwait(false);
            return new HashSet<string>(mmp.Select(n => n.Trim()));
        }

        /// <summary>
        /// Incidencia 1460: el rastro de las muestras quitadas al guardar un pedido de tienda (Modificaciones, como el picking; se guarda con
        /// el pedido) y una línea en ELMAH. Nunca lanza.
        /// </summary>
        private void AnotarMuestrasQuitadasTienda(List<Infraestructure.PedidosVenta.MuestraQuitadaTienda> quitadas, string empresa, int numero, string usuario)
        {
            if (quitadas == null || !quitadas.Any())
            {
                return;
            }
            try
            {
                string almacen = quitadas[0].Linea?.almacen?.Trim();
                DateTime ahora = DateTime.Now;
                foreach (Infraestructure.PedidosVenta.MuestraQuitadaTienda quitada in quitadas)
                {
                    _ = db.Modificaciones.Add(Infraestructure.PedidosVenta.ReglaMuestrasSinStockTienda.Modificacion(empresa, numero, almacen, usuario, quitada, ahora));
                }
                ElmahHelper.Log(new Exception(
                    $"[Pedido de tienda: muestras sin stock quitadas] Pedido {empresa?.Trim()}/{numero} ({almacen}, usuario {usuario?.Trim()}): " +
                    string.Join(", ", quitadas.Select(q => $"{q.Producto} {q.Quedan} de {q.Pedidas}")) +
                    $" (incidencia 1460, interruptor {GestorMuestrasSinStock.CLAVE})."), usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pedido de tienda: muestras sin stock quitadas] No se pudo dejar el rastro del pedido {numero}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#470: de las lineas propuestas, las que empeoran la situacion respecto a lo que ya
        /// habia guardado: producto que no estaba entre las lineas vivas del pedido, o cuya cantidad
        /// total sube. Se devuelven con su cantidad TOTAL, no con el incremento, porque el stock
        /// disponible se calcula excluyendo el propio pedido (#262): las unidades que ya estaban no
        /// cuentan como pendiente, asi que hay que comprobar que hay stock para todas.
        ///
        /// Solo cuentan como "ya guardadas" las lineas aun no despachadas: una que esta en albaran
        /// ya no reserva stock pendiente, asi que volver a pedirla es una peticion nueva.
        /// </summary>
        internal static List<ProductoBonificadoConCantidadRequest> LineasQueEmpeoranElServirJunto(
            List<ProductoBonificadoConCantidadRequest> lineasPropuestas,
            IEnumerable<LinPedidoVta> lineasGuardadas)
        {
            Dictionary<string, int> cantidadGuardadaPorProducto = (lineasGuardadas ?? new List<LinPedidoVta>())
                .Where(l => l.TipoLinea == TIPO_LINEA_PRODUCTO
                         && !string.IsNullOrWhiteSpace(l.Producto)
                         && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .GroupBy(l => l.Producto.Trim())
                .ToDictionary(g => g.Key, g => g.Sum(l => (int)(l.Cantidad ?? 0)));

            var cantidadPropuestaPorProducto = lineasPropuestas
                .GroupBy(l => l.ProductoId?.Trim())
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Cantidad));

            return cantidadPropuestaPorProducto
                .Where(propuesta => propuesta.Value >
                    (cantidadGuardadaPorProducto.TryGetValue(propuesta.Key, out int guardada) ? guardada : 0))
                .Select(propuesta => new ProductoBonificadoConCantidadRequest
                {
                    ProductoId = propuesta.Key,
                    Cantidad = propuesta.Value,
                    EsBonificadoGanavisiones = lineasPropuestas
                        .Where(l => l.ProductoId?.Trim() == propuesta.Key)
                        .Any(l => l.EsBonificadoGanavisiones)
                })
                .ToList();
        }

        /// <summary>
        /// NestoAPI#324: principal con el que evaluar los roles que permiten omitir la validación.
        /// UnirPedidos llama a PutPedidoVenta con un controller instanciado a mano (PersistirUnion),
        /// y ahí <c>User</c> (RequestContext.Principal) es null: los roles Dirección/Almacén/Tiendas
        /// se perdían y el usuario autorizado no podía "unir de todas formas". HttpContext.Current.User
        /// sí lleva el usuario real (lo sincroniza UserSyncHandler, ver #286), así que sirve de
        /// respaldo; Thread.CurrentPrincipal cubre el resto de casos fuera de IIS.
        /// </summary>
        private IPrincipal PrincipalParaValidacion()
        {
            return User
                ?? System.Web.HttpContext.Current?.User
                ?? System.Threading.Thread.CurrentPrincipal;
        }

        private bool TieneParametroPermitirOmitirValidacion(string empresa, string usuario)
        {
            return TieneParametroActivado(empresa, usuario, Constantes.ParametrosUsuario.PERMITIR_CREAR_PEDIDO_CON_ERRORES);
        }

        /// <summary>
        /// NestoAPI#501: hay denegaciones que no puede levantar cualquiera que tenga el permiso
        /// general de forzar pedidos. Si la validación pide un permiso propio (familias
        /// restringidas), el usuario tiene que tenerlo ADEMÁS del general.
        /// </summary>
        private bool PuedeSaltarseEstaDenegacion(RespuestaValidacion respuesta, string empresa, string usuario)
        {
            string permiso = respuesta?.PermisoNecesario;
            return string.IsNullOrWhiteSpace(permiso) || TieneParametroActivado(empresa, usuario, permiso);
        }

        private bool TieneParametroActivado(string empresa, string usuario, string clave)
        {
            return Infraestructure.PedidosVenta.Autorizaciones.ReglaOmitirValidacionPedido.ValorActivado(
                ParametrosUsuarioController.LeerParametro(empresa, usuario, clave));
        }

        /// <summary>
        /// Novedades 1258: al crear el pedido de una autorización (POST api/PedidosVenta/Autorizaciones/{id}/Autorizar), el pedido va a
        /// nombre del SOLICITANTE (pedido.Usuario) pero los parámetros que permiten crearlo de todos modos son los de quien lo autoriza
        /// (el principal de la petición). Null (siempre, salvo ahí) = los de pedido.Usuario, como hasta ahora.
        /// </summary>
        internal string UsuarioPermisosValidacion { get; set; }

        // Carlos 28/01/26: Issue #85 - Endpoint para copiar facturas y crear rectificativas
        // POST: api/PedidosVenta/CopiarFactura
        /// <summary>
        /// Copia las líneas de una factura a un pedido nuevo o existente.
        /// Útil para crear rectificativas rápidas o traspasar facturas entre clientes.
        /// </summary>
        /// <param name="request">Parámetros de la copia</param>
        /// <returns>Resultado con los números de documentos creados</returns>
        [HttpPost]
        [Route("api/PedidosVenta/CopiarFactura")]
        [ResponseType(typeof(CopiarFacturaResponse))]
        public async Task<IHttpActionResult> PostCopiarFactura(CopiarFacturaRequest request)
        {
            if (request == null)
            {
                return BadRequest("El request no puede ser nulo");
            }

            try
            {
                // Obtener usuario del contexto
                string usuario = UsuarioAuditoriaHelper.Resolver(User, "API"); // NestoAPI#823: va al SP de facturar (FechasPermitidas)

                // Crear el gestor con las dependencias
                var servicioAlbaranes = new ServicioAlbaranesVenta(db);
                var servicioFacturas = new ServicioFacturas(db);
                var gestorCopia = new GestorCopiaPedidos(
                    db,
                    servicio,
                    servicioAlbaranes,
                    servicioFacturas);

                // Ejecutar la copia
                var response = await gestorCopia.CopiarFactura(request, usuario);

                if (response.Exitoso)
                {
                    return Ok(response);
                }
                else
                {
                    return BadRequest(response.Mensaje);
                }
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                Elmah.ErrorSignal.FromCurrentContext().Raise(ex);
                return InternalServerError(ex);
            }
        }

        // GET: api/PedidosVenta/ClientePorFactura?empresa=1&numeroFactura=NV26/001234
        /// <summary>
        /// Obtiene el cliente y empresa asociados a una factura o pedido.
        /// Busca primero como número de factura, si no encuentra intenta como número de pedido.
        /// Issue #85
        /// </summary>
        /// <param name="empresa">Empresa preferida para buscar</param>
        /// <param name="numeroFactura">Número de factura (ej: NV26/001234) o de pedido (ej: 908101)</param>
        /// <returns>ClienteFacturaDTO con empresa y cliente, o NotFound si no existe</returns>
        [HttpGet]
        [Route("api/PedidosVenta/ClientePorFactura")]
        [ResponseType(typeof(ClienteFacturaDTO))]
        public async Task<IHttpActionResult> GetClientePorFactura(string empresa, string numeroFactura)
        {
            if (string.IsNullOrWhiteSpace(numeroFactura))
            {
                return BadRequest("Número de factura o pedido es requerido");
            }

            try
            {
                // Buscar primero como número de factura en la empresa especificada
                var resultado = await db.LinPedidoVtas
                    .Where(l => l.Empresa == empresa
                        && l.Nº_Factura.Trim() == numeroFactura.Trim()
                        && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                    .Select(l => new { l.Empresa, l.Nº_Cliente })
                    .FirstOrDefaultAsync();

                // Si no encuentra en la empresa especificada, buscar en cualquier empresa
                if (resultado == null)
                {
                    resultado = await db.LinPedidoVtas
                        .Where(l => l.Nº_Factura.Trim() == numeroFactura.Trim()
                            && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                        .Select(l => new { l.Empresa, l.Nº_Cliente })
                        .FirstOrDefaultAsync();
                }

                // Si no encuentra como factura, intentar buscar como número de pedido
                if (resultado == null && int.TryParse(numeroFactura.Trim(), out int numeroPedido))
                {
                    // Buscar primero en la empresa especificada
                    resultado = await db.LinPedidoVtas
                        .Where(l => l.Empresa == empresa
                            && l.Número == numeroPedido
                            && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                        .Select(l => new { l.Empresa, l.Nº_Cliente })
                        .FirstOrDefaultAsync();

                    // Si no encuentra en la empresa especificada, buscar en cualquier empresa
                    if (resultado == null)
                    {
                        resultado = await db.LinPedidoVtas
                            .Where(l => l.Número == numeroPedido
                                && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                            .Select(l => new { l.Empresa, l.Nº_Cliente })
                            .FirstOrDefaultAsync();
                    }
                }

                if (resultado == null || string.IsNullOrWhiteSpace(resultado.Nº_Cliente))
                {
                    return NotFound();
                }

                return Ok(new ClienteFacturaDTO
                {
                    Empresa = resultado.Empresa?.Trim(),
                    Cliente = resultado.Nº_Cliente?.Trim()
                });
            }
            catch (Exception ex)
            {
                Elmah.ErrorSignal.FromCurrentContext().Raise(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Permisos de los pedidos (Carlos 02/12/26): buscar pedidos por número de cliente exacto, teléfono de la ficha (sin espacios ni
        /// prefijo) o trozo del nombre (mínimo 3 letras), en <paramref name="empresa"/>. Los ReglaBusquedaPedidos.MAXIMO_RESULTADOS (50) más
        /// recientes, con el mismo resumen que la lista. El alcance lo decide el servidor con el token (no hay parámetro vendedor): Tiendas
        /// y Almacén, Facturación, Administración, Dirección e Informática, los de cualquiera; los demás (también la centralita), solo los
        /// suyos (su vendedor o su equipo, por cabecera o grupo, o creados por él). 400 de usted si el texto no vale.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/Buscar")]
        [ResponseType(typeof(List<ResumenPedidoVentaDTO>))]
        public async Task<IHttpActionResult> GetBuscarPedidos(string texto, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            Infraestructure.PedidosVenta.Permisos.CriterioBusquedaPedidos criterio = Infraestructure.PedidosVenta.Permisos.ReglaBusquedaPedidos.Clasificar(texto);
            if (criterio.Tipo == Infraestructure.PedidosVenta.Permisos.TipoBusquedaPedidos.NoValida)
            {
                return BadRequest(criterio.Motivo);
            }
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            Infraestructure.PedidosVenta.Permisos.UsuarioAccesoPedido usuario;
            try
            {
                usuario = await PermisosPedido.Usuario(User).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // Sin su vendedor, al menos los grupos del token y los que creó
                ElmahHelper.Log(new Exception($"[Permisos de pedidos] Búsqueda: no se ha podido saber el vendedor de {User?.Identity?.Name}. {ex.Message}", ex));
                usuario = Infraestructure.PedidosVenta.Permisos.ServicioPermisosPedido.UsuarioDelToken(User);
            }

            return Ok(await BuscarPedidos(empresaPedido, criterio, usuario).ConfigureAwait(true));
        }

        /// <summary>El núcleo de <see cref="GetBuscarPedidos"/> (también lo mide la medición nocturna de consultas).</summary>
        internal async Task<List<ResumenPedidoVentaDTO>> BuscarPedidos(string empresaPedido, Infraestructure.PedidosVenta.Permisos.CriterioBusquedaPedidos criterio,
            Infraestructure.PedidosVenta.Permisos.UsuarioAccesoPedido usuario)
        {
            List<string> clientes = await Infraestructure.PedidosVenta.Permisos.ReglaBusquedaPedidos.Clientes(db.Clientes, empresaPedido, criterio)
                .Take(Infraestructure.PedidosVenta.Permisos.ReglaBusquedaPedidos.MAXIMO_CLIENTES).ToListAsync().ConfigureAwait(true);
            if (clientes.Count == 0)
            {
                return new List<ResumenPedidoVentaDTO>();
            }
            IQueryable<CabPedidoVta> cabeceras = db.CabPedidoVtas.Where(c => c.Empresa == empresaPedido && clientes.Contains(c.Nº_Cliente));
            List<int> creados = Infraestructure.PedidosVenta.Permisos.ReglaAccesoPedido.PuedeConCualquierPedido(usuario) ? null
                : Infraestructure.PedidosVenta.Permisos.PedidosCreadosPorUsuario.DeClientes(db, usuario?.Usuario, empresaPedido, clientes);
            cabeceras = Infraestructure.PedidosVenta.Permisos.ReglaBusquedaPedidos.Alcance(cabeceras, db.VendedoresPedidosGruposProductos, usuario, creados);
            if (cabeceras == null)
            {
                return new List<ResumenPedidoVentaDTO>();
            }
            return ResumirCabeceras(cabeceras, soloLineasPendientes: false, maximo: Infraestructure.PedidosVenta.Permisos.ReglaBusquedaPedidos.MAXIMO_RESULTADOS);
        }

        /// <summary>
        /// Busca líneas de pedido de venta por texto para un cliente.
        /// Issue Nesto#308: Buscar producto comprado por cliente desde el selector de facturas.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/BuscarLineas")]
        [ResponseType(typeof(List<LineaPedidoVentaBusquedaDTO>))]
        public async Task<IHttpActionResult> GetBuscarLineas(string cliente, string texto)
        {
            if (string.IsNullOrWhiteSpace(texto) || texto.Trim().Length < 3)
            {
                return BadRequest("El texto de búsqueda debe tener al menos 3 caracteres");
            }

            string textoTrimmed = texto.Trim();

            var lineas = await db.LinPedidoVtas
                .Where(l => l.Nº_Cliente == cliente
                    && (l.Producto == textoTrimmed || l.Texto.Contains(textoTrimmed))
                    && l.Estado >= Constantes.EstadosLineaVenta.EN_CURSO)
                .OrderByDescending(l => l.Fecha_Entrega)
                .Take(100)
                .Select(l => new LineaPedidoVentaBusquedaDTO
                {
                    Empresa = l.Empresa,
                    Pedido = l.Número,
                    Factura = l.Nº_Factura,
                    FechaFactura = l.Fecha_Factura,
                    Producto = l.Producto,
                    Texto = l.Texto,
                    Cantidad = l.Cantidad,
                    BaseImponible = l.Base_Imponible
                })
                .ToListAsync()
                .ConfigureAwait(false);

            return Ok(lineas);
        }

        /// <summary>
        /// Loguea el JSON del pedido en ELMAH cuando falla la creación.
        /// Issue #95: Borradores de PlantillaVenta
        ///
        /// Esto permite copiar el JSON desde ELMAH y pegarlo en la PlantillaVenta
        /// para reproducir el error exactamente como ocurrió.
        /// </summary>
        internal static string MensajeElmahPedido(string contexto, string pedidoJson, Exception excepcionOriginal)
        {
            string mensaje = $@"{contexto}

===== JSON DEL PEDIDO (para copiar y pegar en PlantillaVenta) =====

{pedidoJson}

===== FIN JSON DEL PEDIDO =====

Error original: {excepcionOriginal.Message}";
            string detalle = DetalleValidacion(excepcionOriginal);
            return detalle == null ? mensaje : mensaje + Environment.NewLine + Environment.NewLine + detalle;
        }

        /// <summary>
        /// ELMAH 01/10/26 (pedido 927471): «Validation failed for one or more entities» no dice qué
        /// campo falla. El PUT loguea él mismo (no pasa por el GlobalExceptionFilter de #309), así
        /// que el detalle (entidad, propiedad, motivo) se añade aquí. Null si no es de validación.
        /// </summary>
        internal static string DetalleValidacion(Exception excepcion)
        {
            var validacion = Infraestructure.Filters.GlobalExceptionFilter.BuscarValidationException(excepcion);
            return validacion == null ? null : Infraestructure.Filters.GlobalExceptionFilter.ResumenErroresValidacion(validacion);
        }

        private void LoguearPedidoEnElmah(PedidoVentaDTO pedido, Exception excepcionOriginal, string contexto)
        {
            try
            {
                var pedidoJson = JsonConvert.SerializeObject(pedido, Formatting.Indented, new JsonSerializerSettings
                {
                    ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                    NullValueHandling = NullValueHandling.Include
                });

                var mensajeCompleto = MensajeElmahPedido(contexto, pedidoJson, excepcionOriginal);

                var excepcionConPedido = new Exception(mensajeCompleto, excepcionOriginal);
                excepcionConPedido.Data["Cliente"] = pedido?.cliente;
                excepcionConPedido.Data["Empresa"] = pedido?.empresa;
                excepcionConPedido.Data["NumeroLineas"] = pedido?.Lineas?.Count ?? 0;
                excepcionConPedido.Data["Usuario"] = pedido?.Usuario;
                excepcionConPedido.Data["PedidoJSON"] = pedidoJson;

                // NestoAPI#182: este método se ejecuta DENTRO del TransactionScope cuando el PUT
                // viene de UnirPedidos (PersistirUnion), y ahí la conexión de ELMAH se alistaba en
                // la transacción ambiente y petaba con "The underlying provider failed on Open",
                // perdiendo el JSON del pedido que es justo lo que sirve para reproducir el fallo.
                ElmahHelper.Notificar(excepcionConPedido);
            }
            catch
            {
                // Si falla el logging, no queremos que afecte al flujo principal
                // El error original ya se propaga
            }
        }
    }
}