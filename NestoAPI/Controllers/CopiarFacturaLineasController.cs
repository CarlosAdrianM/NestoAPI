using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.Rectificativas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#899/#863: para copiar o abonar SOLO unos albaranes o unas líneas de una factura (POST api/PedidosVenta/CopiarFactura con
    /// Albaranes/Lineas), Nesto necesita ver las líneas con lo que ya se ha abonado de cada una. Aparte de PedidosVentaController (no
    /// engordarlo). Solo lectura; los mismos usuarios que copian facturas (cualquier empleado autenticado); un cliente de la tienda, 403.
    /// </summary>
    [Authorize]
    public class CopiarFacturaLineasController : ApiController
    {
        private readonly NVEntities db;
        private IGestorCopiaPedidos gestor;
        private readonly Func<string, IEnumerable<Models.PreparacionAlmacen.IConCodigosBarras>, Task> completarCodigos;

        public CopiarFacturaLineasController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            completarCodigos = (empresa, lineas) => Infraestructure.Productos.CompletadorCodigosBarras.Completar(
                new Infraestructure.Productos.RepositorioCodigosBarras(db), empresa, lineas);
        }

        /// <param name="completarCodigos">NestoAPI#863: los códigos de barras de las líneas (una lectura para todas). Null: no se ponen.</param>
        internal CopiarFacturaLineasController(IGestorCopiaPedidos gestor,
            Func<string, IEnumerable<Models.PreparacionAlmacen.IConCodigosBarras>, Task> completarCodigos = null)
        {
            this.gestor = gestor ?? throw new ArgumentNullException(nameof(gestor));
            this.completarCodigos = completarCodigos;
        }

        internal IGestorCopiaPedidos Gestor => gestor ?? (gestor = new GestorCopiaPedidos(
            db, new ServicioPedidosVenta(), new ServicioAlbaranesVenta(db), new ServicioFacturas(db)));

        // GET api/PedidosVenta/CopiarFactura/Lineas?empresa=1&factura=NV2616046
        /// <summary>
        /// Las líneas de la factura (o del pedido de una sola factura) con su albarán, cantidad, lo ya abonado y lo que queda por abonar.
        /// 400 sin empresa o factura; 404 si no hay factura.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/CopiarFactura/Lineas")]
        [ResponseType(typeof(LineasFacturaParaCopiarDTO))]
        public async Task<IHttpActionResult> GetLineas(string empresa = null, string factura = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError(ValidadorAccesoCliente.MENSAJE_SOLO_INTERNO));
            }
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(factura))
            {
                return BadRequest("Indique la empresa y la factura.");
            }
            LineasFacturaParaCopiarDTO lineas = await Gestor.LineasParaCopiar(empresa, factura).ConfigureAwait(false);
            if (lineas == null)
            {
                return Content(HttpStatusCode.NotFound, new HttpError($"No se ha encontrado la factura {factura.Trim()}."));
            }
            await CompletarCodigos(empresa.Trim(), lineas).ConfigureAwait(false);
            return Ok(lineas);
        }

        /// <summary>
        /// NestoAPI#863: los códigos de barras de cada producto (no de las de cuenta contable), en UNA lectura para todas las líneas
        /// (<see cref="Infraestructure.Productos.CompletadorCodigosBarras"/>, el mismo que usa Ariadna). Si falla, ELMAH y las líneas sin
        /// códigos: no se deja sin la lista por no poder leerlos.
        /// </summary>
        internal async Task CompletarCodigos(string empresa, LineasFacturaParaCopiarDTO lineas)
        {
            List<LineaFacturaParaCopiarDTO> conProducto = (lineas?.Lineas ?? new List<LineaFacturaParaCopiarDTO>())
                .Where(l => l != null && !l.EsCuentaContable && !string.IsNullOrWhiteSpace(l.Producto))
                .ToList();
            if (completarCodigos == null || conProducto.Count == 0)
            {
                return;
            }
            try
            {
                await completarCodigos(empresa, conProducto).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"[Copiar factura #863] No se han podido leer los códigos de barras de la factura {lineas.Factura}: {ex.Message}", ex));
                conProducto.ForEach(l => l.CodigosBarras = new List<string>());
            }
        }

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
