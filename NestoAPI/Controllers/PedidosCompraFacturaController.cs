using NestoAPI.Infraestructure;
using NestoAPI.Infrastructure;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#929 (épica Nesto#660, Carlos 17/12/26): facturar un pedido de compra que ya tiene albarán, desde Nesto. Calca
    /// <see cref="PedidosCompraAlbaranController"/>: mismos permisos, ensayo por defecto y los errores de negocio (400/404/409 con código y
    /// detalle) por el filtro global con la NestoBusinessException del servicio. Solo empleados identificados; los clientes de la tienda, 403.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PedidosCompraFacturaController : ApiController
    {
        public const string MENSAJE_SIN_SESION = "Inicie sesión para crear la factura de un pedido de compra.";
        public const string MENSAJE_SIN_PERMISO = "La factura de un pedido de compra solo la pueden crear Compras, Administración y Dirección.";

        /// <summary>Null = el de verdad, con su contexto (los tests ponen uno sin BD).</summary>
        private readonly Func<ServicioFacturaPedidoCompra> crearServicio;

        public PedidosCompraFacturaController()
        {
        }

        internal PedidosCompraFacturaController(Func<ServicioFacturaPedidoCompra> crearServicio)
        {
            this.crearServicio = crearServicio ?? throw new ArgumentNullException(nameof(crearServicio));
        }

        /// <summary>NestoAPI#931: null = el de verdad (los tests ponen uno sin BD).</summary>
        internal Func<ServicioFacturasAnterioresProveedor> CrearServicioAnteriores { get; set; }

        /// <summary>Los mismos que crear el albarán: Compras, Administración, Dirección e Informática.</summary>
        internal static bool PuedeCrear(System.Security.Principal.IPrincipal usuario) => PedidosCompraAlbaranController.PuedeCrear(usuario);

        // GET api/PedidosCompra/Factura/PuedeCrear
        /// <summary>Para que Nesto oculte o deshabilite el botón «Crear factura»: true si quien llama puede crearla.</summary>
        [HttpGet]
        [Route("api/PedidosCompra/Factura/PuedeCrear")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeCrear() => Ok(PuedeCrear(User));

        // GET api/PedidosCompra/1/Proveedores/1252/FacturasAnteriores?maximo=5
        /// <summary>
        /// NestoAPI#931: las últimas facturas del proveedor (número, fecha, nº del proveedor, importes, asiento, pedidos y líneas), sus pedidos sin
        /// facturar y la propuesta para una factura nueva sacada de la última (cuenta, texto, IVA, departamento, centro de coste, delegación,
        /// forma de venta, forma y plazos de pago), diciendo de cuál sale y si las anteriores no coinciden. <c>maximo</c>: 5 por defecto, hasta 20.
        /// Los mismos permisos que crear la factura.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/Proveedores/{proveedor}/FacturasAnteriores")]
        [ResponseType(typeof(FacturasAnterioresProveedorDTO))]
        public async Task<IHttpActionResult> GetFacturasAnteriores(string empresa, string proveedor, int? maximo = null)
        {
            if (!PuedeCrear(User))
            {
                return Content(HttpStatusCode.Forbidden, "Las facturas anteriores de un proveedor solo las pueden ver Compras, Administración y Dirección.");
            }
            if (string.IsNullOrWhiteSpace(proveedor))
            {
                return BadRequest("Indique el proveedor.");
            }
            if (CrearServicioAnteriores != null)
            {
                return Ok(await CrearServicioAnteriores().Consultar(empresa, proveedor, maximo).ConfigureAwait(false));
            }
            using (var db = new NVEntities())
            {
                var servicio = new ServicioFacturasAnterioresProveedor(new RepositorioFacturasAnterioresProveedorSql(db));
                return Ok(await servicio.Consultar(empresa, proveedor, maximo).ConfigureAwait(false));
            }
        }

        // POST api/PedidosCompra/1/221022/Factura   { "Ensayo": true, "NumeroFactura": "F-2026-77", "Fecha": "2026-12-17", "TotalEsperado": 121.00 }
        /// <summary>
        /// Factura de las líneas con albarán del pedido. Con <c>Ensayo</c> (por defecto) devuelve la previsión (líneas con su cuenta, IVA por tipo,
        /// total, vencimientos, asiento y avisos) sin escribir nada. 400 sin número de factura; 404 si el pedido no existe; 409
        /// PEDIDO_SIN_LINEAS_ALBARANADAS, FACTURA_YA_REGISTRADA, FECHA_COMPRAS_CERRADA (con details.fechaPropuesta), TOTAL_NO_COINCIDE o
        /// FACTURA_COMPRA_NO_CONTABILIZABLE (cuentas). Todo o nada. NestoAPI#939: con <c>Banco</c> y <c>FechaApunte</c>, además pagada por ese banco;
        /// con <c>LiquidarConOrden</c>, liquidada con ese movimiento del extracto del proveedor (excluyentes: 400).
        /// </summary>
        [HttpPost]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Factura")]
        [ResponseType(typeof(ResultadoFacturaCompraDTO))]
        public async Task<IHttpActionResult> PostFactura(string empresa, int pedido, [FromBody] PeticionFacturaCompraDTO peticion)
        {
            if (!PedidosCompraAlbaranController.EstaIdentificado(User))
            {
                return Content(HttpStatusCode.Unauthorized, MENSAJE_SIN_SESION);
            }
            if (!PuedeCrear(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            if (crearServicio != null)
            {
                return Ok(await crearServicio().Crear(empresa, pedido, peticion, usuario).ConfigureAwait(false));
            }
            using (var db = new NVEntities())
            {
                var servicio = new ServicioFacturaPedidoCompra(new RepositorioFacturaPedidoCompraSql(db, new PedidosCompraService(),
                    new ComprobadorFechaFacturaCompra(new FechasPermitidasComprasSql())));
                return Ok(await servicio.Crear(empresa, pedido, peticion, usuario).ConfigureAwait(false));
            }
        }
    }
}
