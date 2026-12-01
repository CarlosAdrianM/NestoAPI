using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#613 (cupones, corte 3 de #610): los cupones de descuento de los eventos. Consultar puede cualquiera de la casa y el
    /// cliente de la tienda online (solo los suyos); emitir uno sin evento, solo Dirección (403 si no). Los errores de negocio
    /// salen como 400 por el filtro global. Aplicarlo en un pedido va por api/PedidosVenta (línea con CodigoCupon).
    /// <para>NestoAPI#694: la credencial va en cada método. GET de los cupones del cliente, ComprobarCarrito y Usar admiten también
    /// la X-API-KEY de PrestaShop (módulo nestocheques, de servidor a servidor), como el cheque regalo (#652); sin ninguna de las
    /// dos, 401 siempre. [Authorize] en la clase no vale: se sumaría al atributo y la tienda (solo API key) no pasaría.</para>
    /// </summary>
    public class CuponesController : ApiController
    {
        private const string API_KEY_PRESTASHOP = "ApiKeyPrestashop";
        private const string CABECERA_API_KEY = "X-API-KEY";

        private readonly NVEntities db;
        private readonly IServicioCupones servicio;
        private IServicioCanjeCupones servicioCanje;

        /// <summary>NestoAPI#694: el canje (las reglas de POST api/PedidosVenta) para ComprobarCarrito. Inyectable en los tests.</summary>
        internal IServicioCanjeCupones ServicioCanje
        {
            get => servicioCanje ?? (servicioCanje = new ServicioCanjeCupones(new RepositorioCupones(db)));
            set => servicioCanje = value;
        }

        public CuponesController() : this(new NVEntities())
        {
        }

        internal CuponesController(NVEntities db, IServicioCupones servicio = null)
        {
            this.db = db;
            db.Configuration.LazyLoadingEnabled = false;
            this.servicio = servicio ?? new ServicioCupones(db);
        }

        // GET api/Clientes/1/15191/Cupones?todos=false
        /// <summary>
        /// Los cupones del cliente: por defecto, los que se pueden usar (Activo) y los que valdrán (Emitido), el que se puede
        /// usar primero; con todos=true, también los usados, anulados y caducados. Para que la plantilla avise «tiene un cupón».
        /// </summary>
        [HttpGet]
        [AutorizadoOApiKey(API_KEY_PRESTASHOP, CABECERA_API_KEY, ExigirSiempre = true)]
        [Route("api/Clientes/{empresa}/{cliente}/Cupones")]
        [ResponseType(typeof(List<CuponDTO>))]
        public async Task<IHttpActionResult> GetCuponesCliente(string empresa, string cliente, bool todos = false)
        {
            return Ok(await servicio.LeerDelCliente(empresa, cliente, todos, User).ConfigureAwait(false));
        }

        // GET api/Cupones/EV-2610-7K3Q
        /// <summary>Un cupón por su código (404 si no existe o, para un cliente de la tienda, si no es suyo).</summary>
        [HttpGet]
        [Authorize]
        [Route("api/Cupones/{codigo}")]
        [ResponseType(typeof(CuponDTO))]
        public async Task<IHttpActionResult> GetCupon(string codigo)
        {
            return Ok(await servicio.LeerPorCodigo(codigo, User).ConfigureAwait(false));
        }

        internal Func<DateTime> Ahora { get; set; } = () => DateTime.Now;

        private ServicioEstadisticaCupones servicioEstadistica;
        /// <summary>Sugerencia 1539: resumen y pendientes por vendedor. Inyectable en los tests.</summary>
        internal ServicioEstadisticaCupones ServicioEstadistica
        {
            get => servicioEstadistica ?? (servicioEstadistica = new ServicioEstadisticaCupones(new RepositorioEstadisticaCupones(db)));
            set => servicioEstadistica = value;
        }

        private IServicioVendedoresVisibles vendedoresVisibles;
        internal IServicioVendedoresVisibles VendedoresVisibles
        {
            get => vendedoresVisibles ?? (vendedoresVisibles = new ServicioVendedoresVisibles(db));
            set => vendedoresVisibles = value;
        }

        public const string MENSAJE_SIN_PERMISO_ESTADISTICA = "Solo puedes ver los cupones de tu vendedor o de los vendedores de tu equipo.";

        // GET api/Cupones/Resumen?vendedor=JGP&desde=2026-10-01&origen=Evento&empresa=1
        /// <summary>
        /// Sugerencia 1539 (01/12/26), calcando GET api/ChequesRegalo/Resumen: por vendedor (el de estética de la ficha del cliente
        /// del cupón: su contacto o el principal), cuántos cupones se han emitido, usado (en pedido o ya servidos), quedan
        /// pendientes (los que aún no valen incluidos) y han caducado, con el importe pendiente y el total. Sin vendedor: Dirección
        /// ve todos; un jefe de ventas, el suyo y los de su equipo; el resto, el suyo (<see cref="IServicioVendedoresVisibles"/>).
        /// Con un vendedor que no puede ver, o un cliente de la tienda, 403. <c>desde</c> (FechaEmision) y <c>origen</c> (Evento/Manual) opcionales.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Cupones/Resumen")]
        [ResponseType(typeof(ResumenCuponesDTO))]
        public async Task<IHttpActionResult> GetResumen(string vendedor = null, DateTime? desde = null, string origen = null,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            empresa = EmpresaOPorDefecto(empresa);
            List<VendedorVisibleDTO> visibles = null;
            if (!await LeerAlcance(empresa, vendedor, v => visibles = v).ConfigureAwait(false))
            {
                return ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ESTADISTICA));
            }
            return Ok(await ServicioEstadistica.LeerResumen(empresa, visibles, desde, origen, Ahora()).ConfigureAwait(false));
        }

        // GET api/Cupones/Pendientes?vendedor=JGP&todos=false&desde=&origen=&empresa=1
        /// <summary>
        /// Sugerencia 1539, calcando GET api/ChequesRegalo/Pendientes: los cupones sin usar (los que valen y los que aún no valen,
        /// marcados con AunNoVale) para llamar a esos clientes, el que caduca antes primero. Con todos=true, todos con su estado.
        /// Mismas reglas de visibilidad que <see cref="GetResumen"/>.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Cupones/Pendientes")]
        [ResponseType(typeof(List<CuponPendienteDTO>))]
        public async Task<IHttpActionResult> GetPendientes(string vendedor = null, bool todos = false, DateTime? desde = null, string origen = null,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            empresa = EmpresaOPorDefecto(empresa);
            List<VendedorVisibleDTO> visibles = null;
            if (!await LeerAlcance(empresa, vendedor, v => visibles = v).ConfigureAwait(false))
            {
                return ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ESTADISTICA));
            }
            ISet<string> vendedores = visibles == null
                ? null
                : new HashSet<string>(visibles.Select(v => ReglasEstadisticaCupones.Vendedor(v.Vendedor)), StringComparer.OrdinalIgnoreCase);
            return Ok(await ServicioEstadistica.LeerPendientes(empresa, vendedores, todos, desde, origen, Ahora()).ConfigureAwait(false));
        }

        /// <summary>
        /// Las mismas reglas que ChequesRegaloController: false si no puede ver lo que pide (o es un cliente de la tienda). Si puede,
        /// devuelve los vendedores visibles (null = todos, Dirección sin pedir vendedor).
        /// </summary>
        private async Task<bool> LeerAlcance(string empresa, string vendedor, Action<List<VendedorVisibleDTO>> visibles)
        {
            if ((User?.Identity as ClaimsIdentity)?.FindFirst("cliente") != null)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                if (!await VendedoresVisibles.PuedeVer(User, empresa, vendedor).ConfigureAwait(false))
                {
                    return false;
                }
                visibles(new List<VendedorVisibleDTO> { new VendedorVisibleDTO { Vendedor = ReglasEstadisticaCupones.Vendedor(vendedor) } });
                return true;
            }
            if (ServicioVendedoresVisibles.EsDireccion(User))
            {
                visibles(null);
                return true;
            }
            visibles(await VendedoresVisibles.LeerVisibles(User, empresa).ConfigureAwait(false) ?? new List<VendedorVisibleDTO>());
            return true;
        }

        private static string EmpresaOPorDefecto(string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        // POST api/Cupones   { Empresa, Cliente, Contacto?, Importe, Motivo, ValidoDesde?, PedidoMinimo? }
        /// <summary>
        /// Cupón sin evento: solo Dirección, con motivo obligatorio. Mismas reglas de uso; caduca a los 6 meses. PedidoMinimo: si no
        /// viene, 200 €; 0, cualquier importe; negativo, 400 (NestoAPI#613, 29/10/26).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Cupones")]
        [ResponseType(typeof(CuponDTO))]
        public async Task<IHttpActionResult> PostCupon([FromBody] CrearCuponManualDTO peticion)
        {
            return Ok(await servicio.CrearManual(peticion, User).ConfigureAwait(false));
        }

        // POST api/Cupones/EV-2610-7K3Q/Anular   { Motivo? }
        /// <summary>
        /// Devolución del curso (la factura se rectifica a mano): anula el cupón si no se ha usado. Si ya se usó, 409 con el
        /// pedido donde se usó y no se toca. Solo Administración y Dirección.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Cupones/{codigo}/Anular")]
        [ResponseType(typeof(CuponDTO))]
        public async Task<IHttpActionResult> PostAnularCupon(string codigo, [FromBody] AnularCuponDTO peticion)
        {
            return Ok(await servicio.Anular(codigo, peticion, User).ConfigureAwait(false));
        }

        // POST api/Cupones/EV-2610-7K3Q/Adelantar   { Motivo }
        /// <summary>
        /// NestoAPI#885: por excepción, el cupón de evento vale desde hoy en vez de desde el día del evento. Motivo obligatorio (1..500;
        /// 400). Dirección, o ParametrosUsuario «Cupones.PuedeAdelantar» = «1» (cualquier cliente) o «Equipo» (clientes de su equipo); si
        /// no, 403. 404 si no existe; 409 si no es de evento o ya no está Emitido (ya vale, usado, anulado, caducado). 200 con el cupón.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Cupones/{codigo}/Adelantar")]
        [ResponseType(typeof(CuponDTO))]
        public async Task<IHttpActionResult> PostAdelantarCupon(string codigo, [FromBody] AdelantarCuponDTO peticion)
        {
            return Ok(await servicio.Adelantar(codigo, peticion, User).ConfigureAwait(false));
        }

        // POST api/Cupones/EV-2610-7K3Q/Usar   { Empresa, Pedido?, PedidoCanal?, ImporteDescontado?, Canal? }
        /// <summary>
        /// El cupón se ha gastado en la tienda PrestaShop. Resultado Usado o YaEnEstePedido (idempotente); si ya estaba usado en otro
        /// pedido o anulado, Conflicto (200): el pedido entra igual y se avisa a Administración. 404 si no existe el cupón; 403 para el
        /// cliente de la tienda con JWT.
        /// <para>NestoAPI#694, desde el módulo nestocheques (X-API-KEY de PrestaShop) al validar el pedido en la tienda: sin Pedido,
        /// con <c>PedidoCanal</c> = referencia del pedido de la tienda, <c>Canal = "PrestaShop"</c> e <c>ImporteDescontado</c>. Queda
        /// Usado sin pedido de Nesto hasta que CanalesExternos lo importa. No depende del interruptor del espejo.</para>
        /// <para>NestoAPI#614, desde Nesto al importar el pedido (CanalesExternos), con Pedido: con el interruptor
        /// Cupones:EspejoPrestashop apagado, 400, salvo que el módulo ya lo apuntara con esa misma referencia (YaEnEstePedido).</para>
        /// </summary>
        [HttpPost]
        [AutorizadoOApiKey(API_KEY_PRESTASHOP, CABECERA_API_KEY, ExigirSiempre = true)]
        [Route("api/Cupones/{codigo}/Usar")]
        [ResponseType(typeof(UsoCuponTiendaDTO))]
        public async Task<IHttpActionResult> PostUsarCupon(string codigo, [FromBody] UsarCuponTiendaDTO peticion)
        {
            return Ok(await servicio.UsarEnTienda(codigo, peticion, User, conApiKey: ConApiKey()).ConfigureAwait(false));
        }

        // POST api/Cupones/ComprobarCarrito   { empresa, cliente, codigo?, lineas: [{ producto, cantidad, baseImponible }] }
        /// <summary>
        /// NestoAPI#694: ¿puede el cliente usar su cupón con este carrito de la tienda PrestaShop (módulo nestocheques)? Sin código, el
        /// cupón del cliente que mejor encaja (<see cref="ReglasCupon.ElegirParaPedido"/>, la regla de Nesto). Las reglas son las de
        /// POST api/PedidosVenta (<see cref="IServicioCanjeCupones"/>): mínimo el doble del cupón IVA incluido, sin cursos ni portes.
        /// No reserva nada. 200 con <see cref="ComprobacionCarritoCuponDTO"/>; un JWT de cliente solo puede preguntar por el suyo (403).
        /// </summary>
        [HttpPost]
        [AutorizadoOApiKey(API_KEY_PRESTASHOP, CABECERA_API_KEY, ExigirSiempre = true)]
        [Route("api/Cupones/ComprobarCarrito")]
        [ResponseType(typeof(ComprobacionCarritoCuponDTO))]
        public async Task<IHttpActionResult> ComprobarCarrito([FromBody] ComprobarCarritoCuponDTO carrito)
        {
            if (carrito == null || string.IsNullOrWhiteSpace(carrito.Cliente))
            {
                return BadRequest("Falta el cliente");
            }
            string clienteDelToken = (User?.Identity as ClaimsIdentity)?.FindFirst("cliente")?.Value;
            if (clienteDelToken != null && clienteDelToken.Trim() != carrito.Cliente.Trim())
            {
                return StatusCode(HttpStatusCode.Forbidden);
            }
            return Ok(await ServicioCanje.ComprobarCarritoTienda(carrito).ConfigureAwait(false));
        }

        /// <summary>El filtro ya ha dejado pasar la petición: sin JWT, es que traía la X-API-KEY de PrestaShop.</summary>
        private bool ConApiKey() => User?.Identity?.IsAuthenticated != true;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
