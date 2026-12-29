using NestoAPI.Infraestructure.Kits;
using NestoAPI.Infraestructure.ServirJunto;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;
using NestoAPI.Models.Ganavisiones;
using NestoAPI.Models.PedidosVenta.ServirJunto;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Controlador para gestionar los puntos Ganavisiones asignados a productos.
    /// Los Ganavisiones determinan el importe maximo bonificable para cada producto.
    /// Issue #94: Sistema Ganavisiones - Backend
    /// </summary>
    public class GanavisionesController : ApiController
    {
        private NVEntities db;
        private readonly IProductoService productoService;

        public GanavisionesController()
        {
            db = new NVEntities();
            productoService = new ProductoService();
        }

        public GanavisionesController(NVEntities context)
        {
            db = context;
            productoService = new ProductoService();
        }

        public GanavisionesController(NVEntities context, IProductoService productoService)
        {
            db = context;
            this.productoService = productoService;
        }

        /// <summary>
        /// Obtiene los registros de Ganavisiones filtrados por empresa y opcionalmente por producto.
        /// </summary>
        /// <param name="empresa">Codigo de empresa</param>
        /// <param name="productoId">ID del producto (opcional)</param>
        /// <param name="soloActivos">Si es true, solo devuelve registros vigentes (FechaDesde <= hoy y FechaHasta == null o >= hoy)</param>
        /// <returns>Lista de GanavisionDTO</returns>
        [HttpGet]
        [Route("api/Ganavisiones")]
        [ResponseType(typeof(List<GanavisionDTO>))]
        public async Task<IHttpActionResult> GetGanavisiones(string empresa, string productoId = null, bool soloActivos = false)
        {
            var query = db.Ganavisiones.Include("Producto").AsQueryable();

            // Filtrar por empresa (con padding para comparar con CHAR(3))
            string empresaPadded = empresa.PadRight(3);
            query = query.Where(g => g.Empresa == empresaPadded);

            // Filtrar por producto si se especifica
            if (!string.IsNullOrEmpty(productoId))
            {
                query = query.Where(g => g.ProductoId == productoId);
            }

            // Filtrar solo activos si se solicita
            if (soloActivos)
            {
                var hoy = DateTime.Today;
                query = query.Where(g => g.FechaDesde <= hoy && (g.FechaHasta == null || g.FechaHasta >= hoy));
            }

            var ganavisiones = await query
                .OrderBy(g => g.Id)
                .ToListAsync()
                .ConfigureAwait(false);

            var dtos = ganavisiones.Select(g => MapToDTO(g)).ToList();

            // Enriquecer con Stock y CantidadRegalada
            var productosIds = dtos.Select(d => d.ProductoId.PadRight(15)).ToList();

            // Stock: suma de extractos en todas las sedes
            var stocks = await db.ExtractosProducto
                .Where(e => productosIds.Contains(e.Número) && Constantes.Sedes.ListaSedes.Contains(e.Almacén))
                .GroupBy(e => e.Número)
                .Select(g => new { ProductoId = g.Key, Stock = g.Sum(e => (int)e.Cantidad) })
                .ToListAsync().ConfigureAwait(false);

            // CantidadRegalada: líneas con Base_Imponible = 0 y Cantidad != 0 (albaraneadas)
            var lineasRegaladas = await db.LinPedidoVtas
                .Where(l => productosIds.Contains(l.Producto)
                    && l.Cantidad != 0
                    && l.Base_Imponible == 0
                    && l.Fecha_Albarán != null)
                .Select(l => new { l.Producto, l.Cantidad, l.Fecha_Albarán })
                .ToListAsync().ConfigureAwait(false);

            foreach (var dto in dtos)
            {
                var prodPadded = dto.ProductoId.PadRight(15);
                dto.Stock = stocks
                    .Where(s => s.ProductoId == prodPadded)
                    .Select(s => s.Stock)
                    .FirstOrDefault();
                dto.CantidadRegalada = lineasRegaladas
                    .Where(l => l.Producto == prodPadded
                        && l.Fecha_Albarán >= dto.FechaDesde
                        && (dto.FechaHasta == null || l.Fecha_Albarán <= dto.FechaHasta))
                    .Sum(l => (int)(l.Cantidad ?? 0));
            }

            return Ok(dtos);
        }

        /// <summary>
        /// Obtiene un registro de Ganavision por su ID.
        /// </summary>
        /// <param name="id">ID del registro</param>
        /// <returns>GanavisionDTO</returns>
        [HttpGet]
        [Route("api/Ganavisiones/{id:int}")]
        [ResponseType(typeof(GanavisionDTO))]
        public async Task<IHttpActionResult> GetGanavision(int id)
        {
            var ganavision = await db.Ganavisiones.FindAsync(id).ConfigureAwait(false);

            if (ganavision == null)
            {
                return NotFound();
            }

            return Ok(MapToDTO(ganavision));
        }

        /// <summary>
        /// Obtiene los Ganavisiones activos para un producto especifico.
        /// Util para validaciones en tiempo real durante la creacion de pedidos.
        /// </summary>
        /// <param name="empresa">Codigo de empresa</param>
        /// <param name="productoId">ID del producto</param>
        /// <returns>Numero de Ganavisiones o null si no tiene</returns>
        [HttpGet]
        [Route("api/Ganavisiones/Activo")]
        [ResponseType(typeof(int?))]
        public async Task<IHttpActionResult> GetGanavisionesActivoProducto(string empresa, string productoId)
        {
            string empresaPadded = empresa.PadRight(3);
            var hoy = DateTime.Today;

            var ganavision = await db.Ganavisiones
                .Where(g => g.Empresa == empresaPadded &&
                            g.ProductoId == productoId &&
                            g.FechaDesde <= hoy &&
                            (g.FechaHasta == null || g.FechaHasta >= hoy))
                .OrderByDescending(g => g.FechaDesde)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            return Ok(ganavision?.Ganavisiones);
        }

        /// <summary>
        /// Obtiene la lista de IDs de productos que estan en la tabla Ganavisiones (activos).
        /// Issue #94: Sistema Ganavisiones - FASE 6
        /// Util para cachear en el cliente y mostrar notificacion cuando el usuario selecciona un producto bonificable.
        /// </summary>
        /// <param name="empresa">Codigo de empresa</param>
        /// <returns>Lista de ProductoIds bonificables</returns>
        /// <summary>
        /// NestoAPI#466: los grupos de producto que generan Ganavisiones. Es la misma lista que usa
        /// el validador del pedido, para que los clientes (Nesto, NestoApp, la app y la tienda) la
        /// lean de aquí en vez de copiarla. Hoy: COS y ACC (la peluquería quedó fuera el 09/09/26).
        /// </summary>
        [HttpGet]
        [Route("api/Ganavisiones/GruposBonificables")]
        [ResponseType(typeof(string[]))]
        public IHttpActionResult GetGruposBonificables()
        {
            return Ok(Constantes.Productos.GRUPOS_BONIFICABLES_CON_GANAVISIONES);
        }

        [HttpGet]
        [Route("api/Ganavisiones/ProductosIds")]
        [ResponseType(typeof(List<string>))]
        public async Task<IHttpActionResult> GetProductosBonificablesIds(string empresa)
        {
            string empresaPadded = empresa.PadRight(3);
            var hoy = DateTime.Today;

            var productosIds = await db.Ganavisiones
                .Where(g => g.Empresa == empresaPadded &&
                            g.FechaDesde <= hoy &&
                            (g.FechaHasta == null || g.FechaHasta >= hoy))
                .Select(g => g.ProductoId.Trim())
                .Distinct()
                .ToListAsync()
                .ConfigureAwait(false);

            return Ok(productosIds);
        }

        /// <summary>
        /// Obtiene los productos que se pueden bonificar dado un importe de base imponible bonificable.
        /// Issue #94: Sistema Ganavisiones - FASE 2/3
        /// </summary>
        /// <param name="empresa">Codigo de empresa</param>
        /// <param name="baseImponibleBonificable">Importe en EUR de la base imponible de grupos bonificables (ver GET api/Ganavisiones/GruposBonificables: COS y ACC; PEL no desde #466)</param>
        /// <param name="almacen">Almacen del pedido (opcional). Si se especifica junto con servirJunto=false, solo devuelve productos con stock en ese almacen</param>
        /// <param name="servirJunto">Si es true (default), devuelve productos con stock en cualquier almacen. Si es false, solo con stock en el almacen especificado</param>
        /// <param name="cliente">Numero de cliente. Si se especifica, excluye productos que el cliente haya comprado (BaseImponible != 0)</param>
        /// <param name="incluirBloqueados">Si es true (Nesto#370), devuelve tambien los regalos que todavia no se pueden canjear, marcados con Bloqueado e ImporteParaDesbloquear</param>
        /// <param name="maximoBloqueados">Cuantos regalos bloqueados como maximo se devuelven, los mas cercanos a desbloquearse. Null (default) los devuelve todos. TNV#65: el carrito de la app solo quiere los siguientes, y calcular el stock de todo el catalogo en cada refresco sale caro</param>
        /// <param name="incluirFotos">Si es false no se busca la foto de cada regalo (UrlFoto va null). Por defecto true, como siempre: lo manda en false la tienda online, que pinta la suya</param>
        /// <param name="pedido">Novedades 1744/1746 (pedido 933707, 21/12/26): el pedido que se está MODIFICANDO, si lo hay. Las unidades que
        /// ese mismo pedido ya tiene reservadas cuentan como disponibles para él (CalcularStockProducto con pedidoExcluir, NestoAPI#262):
        /// si no, el regalo que ya lleva, con la única unidad del almacén, salía sin disponible y se caía de la plantilla. Sin él, como siempre</param>
        /// <returns>Lista de productos bonificables con sus Ganavisiones y stocks, ordenados por Ganavisiones ascendente</returns>
        [HttpGet]
        [Route("api/Ganavisiones/ProductosBonificables")]
        [ResponseType(typeof(ProductosBonificablesResponse))]
        public async Task<IHttpActionResult> GetProductosBonificables(string empresa, decimal baseImponibleBonificable, string almacen = null, bool servirJunto = true, string cliente = null, string productosExcluir = null, bool incluirBloqueados = false, int? maximoBloqueados = null, bool incluirFotos = true, int? pedido = null)
        {
            int? pedidoExcluir = pedido.HasValue && pedido.Value > 0 ? pedido : null;
            if (baseImponibleBonificable < 0)
            {
                return BadRequest("La base imponible bonificable no puede ser negativa");
            }

            string empresaPadded = empresa.PadRight(3);
            var hoy = DateTime.Today;

            // Calcular Ganavisiones disponibles (truncado, no redondeado)
            int ganavisionesDisponibles = (int)(baseImponibleBonificable / Constantes.Productos.VALOR_GANAVISION_EN_EUROS);

            // Sin incluirBloqueados (comportamiento clásico): si no hay puntos, no hay nada que mostrar.
            // Con incluirBloqueados (Nesto#370) seguimos, porque queremos mostrar también los bloqueados.
            if (ganavisionesDisponibles <= 0 && !incluirBloqueados)
            {
                return Ok(new ProductosBonificablesResponse
                {
                    GanavisionesDisponibles = 0,
                    BaseImponibleBonificable = baseImponibleBonificable,
                    Productos = new List<ProductoBonificableDTO>()
                });
            }

            // Obtener productos con Ganavisiones activos. Sin incluirBloqueados se filtran a los
            // canjeables (puntos suficientes y se alcanza el importe mínimo); con incluirBloqueados
            // se traen todos los activos y se marca cada uno como bloqueado o no (Nesto#370).
            var ganavisionesQuery = await db.Ganavisiones
                .Include("Producto")
                .Where(g => g.Empresa == empresaPadded &&
                            g.FechaDesde <= hoy &&
                            (g.FechaHasta == null || g.FechaHasta >= hoy) &&
                            (incluirBloqueados ||
                             (g.Ganavisiones <= ganavisionesDisponibles &&
                              g.ImporteMinimoPedido <= baseImponibleBonificable)))
                .OrderBy(g => g.Ganavisiones)
                .ThenBy(g => g.Producto.Nombre)
                .ToListAsync()
                .ConfigureAwait(false);

            // Obtener IDs de productos para consultar stocks
            var productosIds = ganavisionesQuery.Select(g => g.ProductoId).ToList();

            // Excluir productos que el cliente haya comprado (BaseImponible != 0)
            // Si solo los ha recibido como bonificacion (BaseImponible = 0), SI puede volver a recibirlos
            if (!string.IsNullOrEmpty(cliente))
            {
                var productosComprados = await db.LinPedidoVtas
                    .Where(l => l.Empresa == empresaPadded &&
                                l.Nº_Cliente == cliente &&
                                productosIds.Contains(l.Producto) &&
                                l.Base_Imponible != 0)
                    .Select(l => l.Producto)
                    .Distinct()
                    .ToListAsync()
                    .ConfigureAwait(false);

                if (productosComprados.Any())
                {
                    ganavisionesQuery = ganavisionesQuery
                        .Where(g => !productosComprados.Contains(g.ProductoId))
                        .ToList();
                    productosIds = ganavisionesQuery.Select(g => g.ProductoId).ToList();
                }
            }

            // Issue #122: Excluir productos que ya están en el pedido actual
            if (!string.IsNullOrEmpty(productosExcluir))
            {
                var productosExcluirList = productosExcluir
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim().PadRight(15))
                    .ToList();

                ganavisionesQuery = ganavisionesQuery
                    .Where(g => !productosExcluirList.Contains(g.ProductoId))
                    .ToList();
            }

            // Obtener disponibilidad (stock - pendientes entregar) via IProductoService
            // Issue #117: Usar disponibilidad real en vez de stock bruto
            //
            // TNV#65: se calculan en dos tandas para poder cortar por maximoBloqueados. Los
            // seleccionables se devuelven todos; de los bloqueados basta con los mas cercanos,
            // que son los que empujan a ampliar el pedido. Calcular el stock de todo el catalogo
            // de Ganavisiones (x3 sedes) en cada refresco del carrito sale caro y no aporta.
            var candidatos = ganavisionesQuery
                .Select(g => new
                {
                    Ganavision = g,
                    ImporteParaDesbloquear = CalcularImporteParaDesbloquear(g, baseImponibleBonificable)
                })
                .ToList();

            var productosBonificables = new List<ProductoBonificableDTO>();

            // Los seleccionables mantienen el orden por Ganavisiones/Nombre que trae la consulta.
            // Se calculan en paralelo (como mucho PRODUCTOS_STOCK_A_LA_VEZ) y se añaden en ese
            // mismo orden, que es el de la lista de entrada, no el de llegada.
            var seleccionables = candidatos.Where(c => c.ImporteParaDesbloquear <= 0m).ToList();
            var dtosSeleccionables = await ConstruirProductosBonificables(
                seleccionables, c => ConstruirProductoBonificable(c.Ganavision, c.ImporteParaDesbloquear, pedidoExcluir))
                .ConfigureAwait(false);
            productosBonificables.AddRange(dtosSeleccionables.Where(dto => HayDisponibilidad(dto, almacen, servirJunto)));

            // Nesto#370: los bloqueados van detras, ordenados por lo que falta para desbloquearlos
            // (lo mas cercano arriba). El filtro de stock se aplica tambien a ellos: no tiene
            // sentido mostrar un producto que, aunque se desbloquee, no se podria dar por falta de
            // stock (confundiria al cliente: amplia el pedido y luego no puede entregarse).
            //
            // Por tandas en ese orden: cada tanda es, como mucho, lo que falta para llegar a
            // maximoBloqueados, así que nunca se calcula el stock de uno que el bucle en serie
            // no habría calculado y el resultado es el mismo.
            var bloqueados = candidatos
                .Where(c => c.ImporteParaDesbloquear > 0m)
                .OrderBy(c => c.ImporteParaDesbloquear)
                .ThenBy(c => c.Ganavision.Producto?.Nombre)
                .ToList();
            int bloqueadosAnadidos = 0;
            int siguienteBloqueado = 0;
            while (siguienteBloqueado < bloqueados.Count)
            {
                int tamanoTanda = PRODUCTOS_STOCK_A_LA_VEZ;
                if (maximoBloqueados.HasValue)
                {
                    int faltan = maximoBloqueados.Value - bloqueadosAnadidos;
                    if (faltan <= 0)
                    {
                        break;
                    }
                    tamanoTanda = Math.Min(faltan, PRODUCTOS_STOCK_A_LA_VEZ);
                }

                var tanda = bloqueados.Skip(siguienteBloqueado).Take(tamanoTanda).ToList();
                siguienteBloqueado += tanda.Count;

                var dtosTanda = await ConstruirProductosBonificables(
                    tanda, c => ConstruirProductoBonificable(c.Ganavision, c.ImporteParaDesbloquear, pedidoExcluir))
                    .ConfigureAwait(false);
                foreach (var dto in dtosTanda)
                {
                    if (maximoBloqueados.HasValue && bloqueadosAnadidos >= maximoBloqueados.Value)
                    {
                        break;
                    }
                    if (HayDisponibilidad(dto, almacen, servirJunto))
                    {
                        productosBonificables.Add(dto);
                        bloqueadosAnadidos++;
                    }
                }
            }

            // Foto para el carrito de TiendasNuevaVision. Después del filtro de stock, para no
            // consultar la tienda por productos que no se van a devolver.
            // incluirFotos = false (20/12/26): la tienda online pinta la foto que ya tiene y no hace falta
            // preguntársela a ella misma, una llamada por regalo en cada refresco del carrito.
            if (incluirFotos)
            {
                await Task.WhenAll(productosBonificables.Select(async p =>
                    p.UrlFoto = await productoService.ObtenerRutaImagen(p.ProductoId).ConfigureAwait(false)))
                    .ConfigureAwait(false);
            }

            return Ok(new ProductosBonificablesResponse
            {
                GanavisionesDisponibles = ganavisionesDisponibles,
                BaseImponibleBonificable = baseImponibleBonificable,
                Productos = productosBonificables
            });
        }

        /// <summary>
        /// Endpoint obsoleto para validar "Servir junto". Se mantiene temporalmente para
        /// que NestoApp (y otros clientes que aún apuntan a esta URL) sigan funcionando
        /// mientras no se actualicen. Los clientes nuevos deben usar
        /// <c>POST /api/PedidosVenta/ValidarServirJunto</c>.
        /// Issue NestoAPI#161.
        /// </summary>
        [Obsolete("Usa POST /api/PedidosVenta/ValidarServirJunto (ServirJuntoController). Este endpoint se eliminará cuando NestoApp esté migrado.")]
        [HttpPost]
        [Route("api/Ganavisiones/ValidarServirJunto")]
        [ResponseType(typeof(ValidarServirJuntoResponse))]
        public async Task<IHttpActionResult> ValidarServirJunto([FromBody] ValidarServirJuntoRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.Almacen))
            {
                return BadRequest("Debe especificar el almacen del pedido");
            }

            IServicioValidarServirJunto servicio = new ServicioValidarServirJunto(db, productoService);
            var resultado = await servicio.Validar(request).ConfigureAwait(false);
            return Ok(resultado);
        }

        /// <summary>
        /// Crea un nuevo registro de Ganavision.
        /// Si no se especifica el valor de Ganavisiones, se calcula como Ceiling(PVP del producto).
        /// </summary>
        /// <param name="dto">Datos del Ganavision a crear</param>
        /// <param name="usuario">Usuario que realiza la operacion</param>
        /// <returns>GanavisionDTO del registro creado</returns>
        [HttpPost]
        [Route("api/Ganavisiones")]
        [ResponseType(typeof(GanavisionDTO))]
        public async Task<IHttpActionResult> PostGanavision([FromBody] GanavisionCreateDTO dto, [FromUri] string usuario)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            // Verificar que el producto existe
            string empresaPadded = dto.Empresa.PadRight(3);
            var producto = await db.Productos
                .FirstOrDefaultAsync(p => p.Empresa == empresaPadded && p.Número == dto.ProductoId)
                .ConfigureAwait(false);

            if (producto == null)
            {
                return BadRequest($"El producto '{dto.ProductoId}' no existe en la empresa '{dto.Empresa}'");
            }

            // Verificar que no existe ya un Ganavision para este producto
            var existente = await db.Ganavisiones
                .AnyAsync(g => g.Empresa == empresaPadded && g.ProductoId == dto.ProductoId)
                .ConfigureAwait(false);

            if (existente)
            {
                return BadRequest($"Ya existe un registro de Ganavisiones para el producto '{dto.ProductoId}'. Modifique el registro existente en la lista.");
            }

            // Calcular Ganavisiones por defecto si no se especifica
            int ganavisiones;
            if (dto.Ganavisiones.HasValue)
            {
                ganavisiones = dto.Ganavisiones.Value;
            }
            else
            {
                // Por defecto: precio al alza (Ceiling)
                ganavisiones = (int)Math.Ceiling(producto.PVP ?? 0m);
            }

            var ganavision = new Ganavision
            {
                Empresa = empresaPadded,
                ProductoId = dto.ProductoId,
                Ganavisiones = ganavisiones,
                FechaDesde = dto.FechaDesde,
                FechaHasta = dto.FechaHasta,
                ImporteMinimoPedido = dto.ImporteMinimoPedido,
                FechaCreacion = DateTime.Now,
                FechaModificacion = DateTime.Now,
                Usuario = usuario
            };

            db.Ganavisiones.Add(ganavision);
            await db.SaveChangesAsync().ConfigureAwait(false);

            // Asignar el producto para que MapToDTO pueda obtener el nombre
            ganavision.Producto = producto;

            return Ok(MapToDTO(ganavision));
        }

        /// <summary>
        /// Actualiza un registro de Ganavision existente.
        /// </summary>
        /// <param name="id">ID del registro a actualizar</param>
        /// <param name="dto">Nuevos datos</param>
        /// <param name="usuario">Usuario que realiza la modificacion</param>
        /// <returns>GanavisionDTO actualizado</returns>
        [HttpPut]
        [Route("api/Ganavisiones/{id:int}")]
        [ResponseType(typeof(GanavisionDTO))]
        public async Task<IHttpActionResult> PutGanavision(int id, [FromBody] GanavisionCreateDTO dto, [FromUri] string usuario)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var ganavision = await db.Ganavisiones.FindAsync(id).ConfigureAwait(false);

            if (ganavision == null)
            {
                return NotFound();
            }

            // Actualizar campos
            if (dto.Ganavisiones.HasValue)
            {
                ganavision.Ganavisiones = dto.Ganavisiones.Value;
            }
            ganavision.FechaDesde = dto.FechaDesde;
            ganavision.FechaHasta = dto.FechaHasta;
            ganavision.ImporteMinimoPedido = dto.ImporteMinimoPedido;
            ganavision.FechaModificacion = DateTime.Now;
            ganavision.Usuario = usuario;

            await db.SaveChangesAsync().ConfigureAwait(false);

            return Ok(MapToDTO(ganavision));
        }

        /// <summary>
        /// Elimina un registro de Ganavision.
        /// </summary>
        /// <param name="id">ID del registro a eliminar</param>
        /// <returns>GanavisionDTO del registro eliminado</returns>
        [HttpDelete]
        [Route("api/Ganavisiones/{id:int}")]
        [ResponseType(typeof(GanavisionDTO))]
        public async Task<IHttpActionResult> DeleteGanavision(int id)
        {
            var ganavision = await db.Ganavisiones.FindAsync(id).ConfigureAwait(false);

            if (ganavision == null)
            {
                return NotFound();
            }

            var dto = MapToDTO(ganavision);
            db.Ganavisiones.Remove(ganavision);
            await db.SaveChangesAsync().ConfigureAwait(false);

            return Ok(dto);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// Nesto#370: cuanto falta (en base imponible bonificable) para poder canjear este regalo.
        /// Un regalo esta bloqueado si faltan puntos o si no se alcanza su importe minimo de
        /// pedido: el umbral es el mayor de los dos. 0 o menos = ya se puede canjear.
        /// </summary>
        private static decimal CalcularImporteParaDesbloquear(Ganavision ganavision, decimal baseImponibleBonificable)
        {
            decimal importeNecesario = Math.Max(
                ganavision.Ganavisiones * Constantes.Productos.VALOR_GANAVISION_EN_EUROS,
                ganavision.ImporteMinimoPedido);

            return Math.Max(0m, importeNecesario - baseImponibleBonificable);
        }

        /// <summary>
        /// Cuántos regalos se calculan a la vez en GetProductosBonificables. Cada uno lanza a su
        /// vez una consulta de stock por sede (3), así que son 4 x 3 llamadas abiertas como mucho.
        /// El servidor de BD tiene 2 núcleos: no subirlo sin medir.
        /// </summary>
        private const int PRODUCTOS_STOCK_A_LA_VEZ = 4;

        /// <summary>
        /// Construye los DTO de los candidatos con, como mucho, PRODUCTOS_STOCK_A_LA_VEZ a la vez.
        /// Devuelve los resultados en el MISMO orden que la lista de entrada, terminen cuando
        /// terminen. No usa <c>db</c>: cada consulta de stock abre su propio contexto.
        /// </summary>
        private static async Task<ProductoBonificableDTO[]> ConstruirProductosBonificables<T>(
            IList<T> candidatos, Func<T, Task<ProductoBonificableDTO>> construir)
        {
            if (candidatos.Count == 0)
            {
                return new ProductoBonificableDTO[0];
            }

            using (var semaforo = new SemaphoreSlim(PRODUCTOS_STOCK_A_LA_VEZ))
            {
                var tareas = candidatos.Select(async candidato =>
                {
                    await semaforo.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        return await construir(candidato).ConfigureAwait(false);
                    }
                    finally
                    {
                        _ = semaforo.Release();
                    }
                }).ToList();

                return await Task.WhenAll(tareas).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Monta el DTO de un regalo consultando su disponibilidad real en las tres sedes
        /// (Issue #117: disponible, no stock bruto). Es la parte cara: una consulta por sede.
        /// </summary>
        private async Task<ProductoBonificableDTO> ConstruirProductoBonificable(Ganavision ganavision, decimal importeParaDesbloquear, int? pedidoExcluir = null)
        {
            // Las tres sedes a la vez: cada llamada abre su propio contexto. Stocks conserva el
            // orden de ListaSedes (Task.WhenAll devuelve los resultados en el orden pedido).
            // Novedades 1744/1746: con pedidoExcluir, lo que ese pedido ya tiene reservado cuenta como disponible para él.
            var sedes = Constantes.Sedes.ListaSedes.ToList();
            var stocksProducto = await Task.WhenAll(
                sedes.Select(sede => productoService.CalcularStockProducto(ganavision.ProductoId, sede, pedidoExcluir)))
                .ConfigureAwait(false);

            var stocks = new List<StockAlmacenDTO>();
            for (int i = 0; i < sedes.Count; i++)
            {
                // NestoAPI#938: el disponible de siempre, partido en lo que ya está y lo que viene en una reposición. Sin consultas nuevas.
                DisponibleSegunDondeEsta reparto = ReglaStockDeCamino.Repartir(stocksProducto[i]);
                stocks.Add(new StockAlmacenDTO
                {
                    almacen = sedes[i],
                    stock = stocksProducto[i].Stock,
                    cantidadDisponible = stocksProducto[i].CantidadDisponible,
                    disponibleEnAlmacen = reparto.EnAlmacen,
                    disponibleDeCamino = reparto.DeCamino
                });
            }

            return new ProductoBonificableDTO
            {
                ProductoId = ganavision.ProductoId?.Trim(),
                ProductoNombre = ganavision.Producto?.Nombre?.Trim(),
                Ganavisiones = ganavision.Ganavisiones,
                PVP = ganavision.Producto?.PVP ?? 0,
                Iva = ganavision.Producto?.IVA_Repercutido?.Trim(),
                Stocks = stocks,
                Bloqueado = importeParaDesbloquear > 0m,
                ImporteParaDesbloquear = importeParaDesbloquear,
                ImporteMinimoPedido = ganavision.ImporteMinimoPedido
            };
        }

        /// <summary>
        /// Issue #117: se ofrece lo que hay disponible de verdad (stock menos pendiente de
        /// entregar). Con "servir junto" vale cualquier sede; si el pedido sale de un almacen
        /// concreto, solo cuenta ese.
        /// </summary>
        private static bool HayDisponibilidad(ProductoBonificableDTO producto, string almacen, bool servirJunto)
        {
            if (!servirJunto && !string.IsNullOrEmpty(almacen))
            {
                return producto.Stocks.Any(s => s.almacen == almacen && s.cantidadDisponible > 0);
            }

            return producto.DisponibleTotal > 0;
        }

        private GanavisionDTO MapToDTO(Ganavision ganavision)
        {
            return new GanavisionDTO
            {
                Id = ganavision.Id,
                Empresa = ganavision.Empresa?.Trim(),
                ProductoId = ganavision.ProductoId?.Trim(),
                ProductoNombre = ganavision.Producto?.Nombre?.Trim(),
                Familia = ganavision.Producto?.Familia?.Trim(),
                Ganavisiones = ganavision.Ganavisiones,
                FechaDesde = ganavision.FechaDesde,
                FechaHasta = ganavision.FechaHasta,
                FechaCreacion = ganavision.FechaCreacion,
                FechaModificacion = ganavision.FechaModificacion,
                Usuario = ganavision.Usuario,
                ImporteMinimoPedido = ganavision.ImporteMinimoPedido
            };
        }
    }
}
