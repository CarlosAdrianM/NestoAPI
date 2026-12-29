using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Transactions;
using System.Web.Http;
using System.Web.Http.Cors;
using System.Web.Http.Description;
using Nesto.Modulos.PedidoCompra.Models;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosCompra;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Carlos 17/12/26: solo empleados identificados. Nesto manda el token en todas sus llamadas (PedidoCompraService, la conciliación del
    /// banco y las facturas de Amazon); ningún otro programa usa este controlador. Los clientes de la tienda, 403.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PedidosCompraController : ApiController
    {
        private readonly IServicioFacturas _servicioFacturas;
        private readonly IGestorFacturas _gestor;
        private readonly IPedidosCompraService _servicio;
        private readonly ComprobadorFechaFacturaCompra _comprobadorFechas; // NestoAPI#668

        private NVEntities db = new NVEntities();

        private ServicioFechaRecepcionAlEnviar fechaRecepcionAlEnviar;
        /// <summary>NestoAPI#853: la fecha de recepción al enviar (sustituible en tests).</summary>
        internal ServicioFechaRecepcionAlEnviar FechaRecepcionAlEnviar
        {
            get => fechaRecepcionAlEnviar ?? (fechaRecepcionAlEnviar = new ServicioFechaRecepcionAlEnviar());
            set => fechaRecepcionAlEnviar = value;
        }

        public PedidosCompraController()
        {
            _servicioFacturas = new ServicioFacturas();
            _gestor = new GestorFacturas(_servicioFacturas);
            _servicio = new PedidosCompraService();
            _comprobadorFechas = new ComprobadorFechaFacturaCompra(new FechasPermitidasComprasSql());
        }

        internal PedidosCompraController(NVEntities db)
        {
            this.db = db;
            _servicioFacturas = new ServicioFacturas();
            _gestor = new GestorFacturas(_servicioFacturas);
            _servicio = new PedidosCompraService();
            _comprobadorFechas = new ComprobadorFechaFacturaCompra(new FechasPermitidasComprasSql());
        }
        /*
        // GET: api/PedidosCompra
        public IQueryable<CabFacturaCmp> GetCabFacturasCmp()
        {
            return db.CabFacturasCmp;
        }
        */
        // GET: api/PedidosCompra/5
        [ResponseType(typeof(PedidoCompraDTO))]
        public async Task<IHttpActionResult> GetPedidoCompra(string empresa, int pedido)
        {
            try
            {
                PedidoCompraDTO pedidoCompra = await db.CabPedidosCmp.Where(p => p.Empresa == empresa && p.Número == pedido).Select(p => new PedidoCompraDTO
                {
                    Id = p.Número,
                    Empresa = p.Empresa.Trim(),
                    Proveedor = p.NºProveedor.Trim(),
                    Contacto = p.Contacto.Trim(),
                    Comentarios = p.Comentarios,
                    DiasEnServir = p.DíasEnServir,
                    FacturaProveedor = p.NºDocumentoProv != null ? p.NºDocumentoProv.Trim() : string.Empty,
                    Fecha = (DateTime)p.Fecha,
                    FormaPago = p.FormaPago != null ? p.FormaPago.Trim() : string.Empty,
                    CodigoIvaProveedor = p.IVA != null ? p.IVA.Trim() : null,
                    PlazosPago = p.PlazosPago != null ? p.PlazosPago.Trim() : string.Empty,
                    PrimerVencimiento = (DateTime)p.PrimerVencimiento,
                    PeriodoFacturacion = p.PeriodoFacturación
                }).SingleAsync().ConfigureAwait(false);

                if (pedidoCompra == null)
                {
                    return NotFound();
                }

                var parametros = db.ParametrosIVA
                    .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == pedidoCompra.CodigoIvaProveedor)
                    .Select(p => new ParametrosIvaBase
                    {
                        CodigoIvaProducto = p.IVA_Producto.Trim(),
                        PorcentajeIvaProducto = (decimal)p.C__IVA / 100
                    });

                pedidoCompra.Lineas = await db.LinPedidoCmps.Where(l => l.Empresa == empresa && l.Número == pedido).Select(l => new LineaPedidoCompraDTO
                {
                    Id = l.NºOrden,
                    Producto = l.Producto != null ? l.Producto.Trim() : string.Empty,
                    Grupo = l.Grupo,
                    Subgrupo = l.Subgrupo,
                    Texto = l.Texto != null ? l.Texto.Trim() : string.Empty,
                    TipoLinea = l.TipoLínea != null ? l.TipoLínea.Trim() : string.Empty,
                    Estado = l.Estado,
                    FechaRecepcion = (DateTime)l.FechaRecepción,
                    Cantidad = (int)l.Cantidad,
                    PrecioUnitario = l.Precio,
                    AplicarDescuento = l.AplicarDto,
                    DescuentoLinea = l.Descuento,
                    DescuentoProducto = l.DescuentoProducto,
                    DescuentoProveedor = l.DescuentoProveedor,
                    DescuentoPP = l.DescuentoPP, // NestoAPI#510
                    PorcentajeIrpf = l.C__IRPF, // NestoAPI#933
                    // 29/12/26: sin estos cuatro, quien guardaba con lo que le dio este GET los borraba (PUT …/Cambios los compara y los escribe)
                    Delegacion = l.Delegación != null ? l.Delegación.Trim() : null,
                    FormaVenta = l.FormaVenta != null ? l.FormaVenta.Trim() : null,
                    Departamento = l.Departamento != null ? l.Departamento.Trim() : null,
                    CentroCoste = l.CentroCoste != null ? l.CentroCoste.Trim() : null,
                    CodigoIvaProducto = l.IVA,
                    PorcentajeIva = parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault() != null ? parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault().PorcentajeIvaProducto : 0,
                    PrecioTarifa = (decimal)(l.PrecioTarifa == null ? 0 : l.PrecioTarifa),
                    EstadoProducto = (int)(l.EstadoProducto == null ? 0 : l.EstadoProducto)
                }).ToListAsync().ConfigureAwait(false);

                pedidoCompra.ParametrosIva = await parametros.ToListAsync().ConfigureAwait(false);
                // NestoAPI#510: el pronto pago es de cabecera (viene del plazo de pago) aunque la BD lo
                // guarde en cada línea; el setter de PedidoBase lo vuelve a propagar a las líneas.
                pedidoCompra.DescuentoPP = pedidoCompra.Lineas.Any() ? pedidoCompra.Lineas.Max(l => l.DescuentoPP) : 0;

                pedidoCompra.CorreoRecepcionPedidos = (await db.PersonasContactoProveedores.FirstOrDefaultAsync(
                    p => p.Empresa == pedidoCompra.Empresa && 
                    p.NºProveedor == pedidoCompra.Proveedor && 
                    p.Contacto == pedidoCompra.Contacto && 
                    p.Cargo == Constantes.Proveedores.PersonasContacto.RECEPCION_PEDIDOS
                ).ConfigureAwait(false))?.CorreoElectrónico?.Trim();

                // NestoAPI#932: la versión que hay que devolver al guardar los cambios (PUT …/{empresa}/{pedido}/Cambios)
                pedidoCompra.Version = await LeerVersion(db, empresa, pedido).ConfigureAwait(false);

                return Ok(pedidoCompra);
            } catch (Exception ex)
            {
                throw ex;
            }
            
        }

        [ResponseType(typeof(List<PedidoCompraLookup>))]
        public async Task<IHttpActionResult> GetPedidosCompra()
        {
            var pedidos = db.CabPedidosCmp.Include((p) => p.LinPedidoCmps).Include((p)=> p.Proveedore)
                .Where(p => p.LinPedidoCmps.Where(l => l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado < Constantes.EstadosLineaVenta.FACTURA).Any())
                .Select(r => new PedidoCompraLookup
                {
                    Empresa = r.Empresa.Trim(),
                    Pedido = r.Número,
                    Proveedor = r.NºProveedor.Trim(),
                    Contacto = r.Contacto.Trim(),
                    Fecha = (DateTime)r.Fecha,
                    Nombre = r.Proveedore.Nombre != null ? r.Proveedore.Nombre.Trim() : string.Empty,
                    Direccion = r.Proveedore.Dirección != null ? r.Proveedore.Dirección.Trim() : string.Empty,
                    CodigoPostal = r.Proveedore.CodPostal != null ? r.Proveedore.CodPostal.Trim() : string.Empty,
                    Poblacion = r.Proveedore.Población != null ? r.Proveedore.Población.Trim() : string.Empty,
                    Provincia = r.Proveedore.Provincia != null ? r.Proveedore.Provincia.Trim() : string.Empty,
                    TieneEnviado = r.LinPedidoCmps.Where(l => l.Enviado).Any(),
                    TieneAlbaran = r.LinPedidoCmps.Where(l => l.Estado == Constantes.EstadosLineaVenta.ALBARAN).Any(),
                    TieneVistoBueno = r.LinPedidoCmps.Where(l => l.VistoBueno).Any(),
                    BaseImponible = r.LinPedidoCmps.Sum(l => l.BaseImponible),
                    Total = r.LinPedidoCmps.Sum(l => l.Total)
                })
                .OrderByDescending(p => p.Pedido);

            return Ok(await pedidos.ToListAsync().ConfigureAwait(false));
        }

        // Un solo cálculo de pedidos automáticos a la vez en este proceso (ver comentario de dentro)
        private static readonly System.Threading.SemaphoreSlim _semaforoPedidosAutomaticos = new System.Threading.SemaphoreSlim(1, 1);

        [ResponseType(typeof(List<PedidoCompraDTO>))]
        public async Task<IHttpActionResult> GetPedidosCompraAutomaticos(string empresa)
        {
            List<PedidoCompraDTO> lista;
            List<LineaPedidoCompraDTO> listaLineas;
            // 03/09/26 (ELMAH): "Ya hay un objeto con el nombre '##CabeceraAuto'": prdCrearPedidoCmpAuto
            // deja sus resultados en tablas temporales GLOBALES, así que dos peticiones a la vez
            // (dos usuarios, o un doble clic) chocan. Una a una, y la conexión se cierra siempre,
            // también si el SP falla, para que la ## no sobreviva a la petición.
            await _semaforoPedidosAutomaticos.WaitAsync().ConfigureAwait(false);
            try
            {
                db.Database.Connection.Open(); // para que no cierre la sesión y siga existiendo la tabla temporal

                await db.Database.ExecuteSqlCommandAsync("prdCrearPedidoCmpAuto @Empresa, @Proveedor, @ProveedoresAInsertar",
                    new SqlParameter("Empresa", empresa),
                    new SqlParameter("Proveedor", string.Empty),
                    new SqlParameter("ProveedoresAInsertar", string.Empty)
                ).ConfigureAwait(false);
                
                string consulta = "select Empresa, Número as Id, rtrim(NºProveedor) as Proveedor, Contacto, Fecha, FormaPago, PlazosPago, PrimerVencimiento, DiasEnServir, IVA as CodigoIvaProveedor, Nombre, Direccion, PeriodoFacturacion from ##CabeceraAuto";
                lista = await db.Database.SqlQuery<PedidoCompraDTO>(consulta).ToListAsync().ConfigureAwait(false);

                string consultaLineas = "select Número as Id, rtrim(TipoLinea) TipoLinea, rtrim(Producto) Producto, FechaRecepcion, Texto, Cantidad, Cantidad as CantidadBruta, Precio as PrecioUnitario, StockMaximo, PendienteEntregar, PendienteRecibir, Stock, Multiplos, Iva as CodigoIvaProducto, Grupo, Subgrupo, AplicarDto as AplicarDescuentos, PrecioTarifa, EstadoProducto from ##LineasAuto";
                listaLineas = await db.Database.SqlQuery<LineaPedidoCompraDTO>(consultaLineas).ToListAsync().ConfigureAwait(false);
            }
            finally
            {
                if (db.Database.Connection.State != System.Data.ConnectionState.Closed)
                {
                    db.Database.Connection.Close();
                }
                _ = _semaforoPedidosAutomaticos.Release();
            }


            foreach (var pedido in lista)
            {
                pedido.ParametrosIva = await db.ParametrosIVA
                    .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == pedido.CodigoIvaProveedor)
                    .Select(p => new ParametrosIvaBase
                    {
                        CodigoIvaProducto = p.IVA_Producto.Trim(),
                        PorcentajeIvaProducto = (decimal)p.C__IVA / 100
                    }).ToListAsync().ConfigureAwait(false);
                pedido.Lineas = listaLineas.Where(l => l.Id == pedido.Id).ToList();
                // NestoAPI#510: el pronto pago del plazo del proveedor, para que el pedido propuesto ya
                // lo enseñe y lo grabe (CrearPedido lo vuelve a resolver si llega a 0).
                if (!string.IsNullOrWhiteSpace(pedido.PlazosPago))
                {
                    string numeroPlazo = pedido.PlazosPago.Trim();
                    PlazoPago plazo = await db.PlazosPago
                        .FirstOrDefaultAsync(p => p.Empresa == empresa && p.Número == numeroPlazo)
                        .ConfigureAwait(false);
                    pedido.DescuentoPP = plazo?.DtoProntoPago ?? 0;
                }
                /*
                foreach (var linea in pedido.Lineas.Where(l => l.TipoLinea == Constantes.TiposLineaCompra.PRODUCTO && pedido.ParametrosIva.Where(p => p.CodigoIvaProducto == l.CodigoIvaProducto).Any()))
                {
                    linea.PorcentajeIva = pedido.ParametrosIva.Single(p => p.CodigoIvaProducto == linea.CodigoIvaProducto).PorcentajeIvaProducto;
                }
                */
                pedido.Id = 0;
            }

            return Ok(lista);
        }

        [ResponseType(typeof(LineaPedidoCompraDTO))]
        public async Task<IHttpActionResult> GetProductoCompra(string empresa, string producto, string proveedor, string ivaCabecera)
        {
            try
            {
                var productos = db.Productos.Include(p => p.ProveedoresProductoes)
                .Where(p =>
                    p.Empresa == empresa &&
                    p.Número == producto &&
                    p.Estado >= Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO &&
                    p.ProveedoresProductoes.Any(v => v.Nº_Proveedor == proveedor)
                );
                LineaPedidoCompraDTO lineaProducto;
                var lista = DatosProductosProcesados(productos, empresa, proveedor, DateTime.Now).ToList();
                if (lista.Any())
                {
                    lineaProducto = lista.Single();
                }
                else
                {
                    lineaProducto = await db.Productos.
                    Where(p => p.Empresa == empresa && p.Número == producto).
                    Select(p => new LineaPedidoCompraDTO
                    {
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        TipoLinea = Constantes.TiposLineaCompra.PRODUCTO,
                        Texto = p.Nombre != null ? p.Nombre.Trim() : string.Empty,
                        CodigoIvaProducto = p.IVA_Soportado
                    }).FirstOrDefaultAsync().ConfigureAwait(false);
                }
                
                if (lineaProducto != null && !string.IsNullOrWhiteSpace(lineaProducto.CodigoIvaProducto) && lineaProducto.PorcentajeIva == 0)
                {
                    var parametroIVA = await db.ParametrosIVA.SingleAsync(
                        p => p.Empresa == empresa && p.IVA_Cliente_Prov == ivaCabecera && p.IVA_Producto == lineaProducto.CodigoIvaProducto
                        ).ConfigureAwait(false);
                    lineaProducto.PorcentajeIva = (decimal)parametroIVA.C__IVA / 100;
                }                
                
                return Ok(lineaProducto);
            } 
            catch (Exception ex)
            {
                throw ex;
            }            
        }

        [HttpPost]
        [EnableCors(origins: "*", headers: "*", methods: "*", SupportsCredentials = true)]
        [Route("api/PedidosCompra/AmpliarPedidoAlStockMaximo")]
        [ResponseType(typeof(PedidoCompraDTO))]
        public async Task<IHttpActionResult> AmpliarPedidoAlStockMaximo(PedidoCompraDTO pedido)
        {
            if (pedido == null)
            {
                return null;
            }


            try
            {
                var productos = db.Productos.Include(p => p.ProveedoresProductoes)
                .Where(p =>
                    p.Empresa == pedido.Empresa &&
                    p.Estado == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO &&
                    p.ProveedoresProductoes.Any(v => v.Nº_Proveedor == pedido.Proveedor)
                );
                IEnumerable<LineaPedidoCompraDTO> productosInsertar = DatosProductosProcesados(productos, pedido.Empresa, pedido.Proveedor, pedido.Lineas.Any() ? pedido.Lineas.FirstOrDefault().FechaRecepcion : pedido.Fecha);
                productosInsertar = productosInsertar.Where(p => !pedido.Lineas.Select(l => l.Producto).Contains(p.Producto));
                var pedidoAmpliado = productosInsertar.Where(p => p.Cantidad > 0 || p.StockMaximo > 0);
                pedido.Lineas = pedido.Lineas.Concat(pedidoAmpliado).ToList();
            }
            catch (Exception ex)
            {
                throw ex;
            }
            

            return Ok(pedido);
        }

        /// <summary>
        /// NestoAPI#367: los datos de compra de cada producto (necesidad hasta el stock máximo,
        /// pendientes, descuentos y ofertas) se calculan con UNA consulta agregada sencilla por
        /// tabla y se componen en memoria. La versión anterior (GroupJoin + subconsultas
        /// correladas por producto + colecciones anidadas) generaba un único SQL de ~69K
        /// caracteres que tardaba 8-30+ segundos y agotaba el timeout; esta forma baja de 100 ms.
        /// </summary>
        private IEnumerable<LineaPedidoCompraDTO> DatosProductosProcesados(IQueryable<Producto> productos, string empresa, string proveedor, DateTime fechaRecepcion)
        {
            var datosProductos = productos
                .Select(p => new { p.Número, p.Grupo, p.SubGrupo, p.IVA_Soportado, p.Nombre, p.PVP, p.Estado })
                .ToList();
            if (!datosProductos.Any())
            {
                return new List<LineaPedidoCompraDTO>();
            }
            List<string> numeros = datosProductos.Select(p => p.Número).ToList();

            Dictionary<string, ControlStock> controles = db.ControlesStocks
                .Where(c => c.Empresa == empresa && c.Almacén == Constantes.Almacenes.ALGETE && numeros.Contains(c.Número))
                .ToList()
                .GroupBy(c => c.Número)
                .ToDictionary(g => g.Key, g => g.First());

            Dictionary<string, int> stocks = db.ExtractosProducto
                .Where(e => e.Almacén == Constantes.Almacenes.ALGETE && numeros.Contains(e.Número))
                .GroupBy(e => e.Número)
                .Select(g => new { Producto = g.Key, Cantidad = g.Sum(e => (int)e.Cantidad) })
                .ToDictionary(x => x.Producto, x => x.Cantidad);

            Dictionary<string, int> pendientesEntregar = db.LinPedidoVtas
                .Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO &&
                    l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO &&
                    numeros.Contains(l.Producto))
                .GroupBy(l => l.Producto)
                .Select(g => new { Producto = g.Key, Cantidad = g.Sum(l => (int)l.Cantidad) })
                .ToDictionary(x => x.Producto, x => x.Cantidad);

            Dictionary<string, int> pendientesRecibir = db.LinPedidoCmps
                .Where(l => l.TipoLínea == Constantes.TiposLineaCompra.PRODUCTO &&
                    l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO &&
                    numeros.Contains(l.Producto))
                .GroupBy(l => l.Producto)
                .Select(g => new { Producto = g.Key, Cantidad = g.Sum(l => (int)l.Cantidad) })
                .ToDictionary(x => x.Producto, x => x.Cantidad);

            // Issue #423: también en compras. Un precio pactado con el proveedor con fecha de fin
            // (una promoción de campaña suya) deja de aplicarse solo, sin tener que acordarse.
            Dictionary<string, List<DescuentosProducto>> descuentos = Infraestructure.Vigencia.Vigentes(db.DescuentosProductoes)
                .Where(d => d.Empresa == empresa && d.NºProveedor == proveedor && numeros.Contains(d.Nº_Producto))
                .ToList()
                .GroupBy(d => d.Nº_Producto)
                .ToDictionary(g => g.Key, g => g.ToList());

            Dictionary<string, List<OfertaProveedor>> ofertas = db.OfertasProveedores
                .Where(o => o.Empresa == empresa && o.NºProveedor == proveedor &&
                    o.CantidadOferta != 0 && o.CantidadRegalo != 0 && numeros.Contains(o.Producto))
                .ToList()
                .GroupBy(o => o.Producto)
                .ToDictionary(g => g.Key, g => g.ToList());

            var productosInsertar = new List<LineaPedidoCompraDTO>();
            foreach (var prod in datosProductos)
            {
                _ = controles.TryGetValue(prod.Número, out ControlStock control);
                int stockMaximo = control?.StockMáximo ?? 0;
                int stock = stocks.TryGetValue(prod.Número, out int s) ? s : 0;
                int pendienteEntregar = pendientesEntregar.TryGetValue(prod.Número, out int pe) ? pe : 0;
                int pendienteRecibir = pendientesRecibir.TryGetValue(prod.Número, out int pr) ? pr : 0;
                int cantidadBruta = stockMaximo - stock + pendienteEntregar - pendienteRecibir;
                int cantidadNecesaria = cantidadBruta > 0 ? cantidadBruta : 0;
                // Sin control de stock el múltiplo es 1; un múltiplo 0 en la tabla también se
                // trata como 1 (antes petaba con división por cero al calcular el módulo).
                int multiplos = control == null || control.Múltiplos == 0 ? 1 : control.Múltiplos;

                productosInsertar.Add(new LineaPedidoCompraDTO
                {
                    Id = -1, // si ponemos id = 0 piensa que viene del datagrid y da error
                    Producto = prod.Número.Trim(),
                    Grupo = prod.Grupo,
                    Subgrupo = prod.SubGrupo,
                    // Descuentos debe asignarse ANTES que Cantidad: el setter de Cantidad aplica
                    // el descuento por cantidad (precio y descuento del tramo alcanzado).
                    Descuentos = (descuentos.TryGetValue(prod.Número, out List<DescuentosProducto> dtos) ? dtos : new List<DescuentosProducto>())
                        .Select(d => new DescuentoCantidadCompra
                        {
                            CantidadMinima = d.CantidadMínima,
                            Descuento = d.Descuento,
                            Precio = (decimal)(d.Precio ?? prod.PVP ?? 0)
                        }).ToList(),
                    Ofertas = (ofertas.TryGetValue(prod.Número, out List<OfertaProveedor> ofs) ? ofs : new List<OfertaProveedor>())
                        .Select(o => new OfertaCompra
                        {
                            CantidadCobrada = o.CantidadOferta,
                            CantidadRegalo = o.CantidadRegalo
                        }).ToList(),
                    Cantidad = cantidadNecesaria % multiplos == 0 ? cantidadNecesaria : (int)(Math.Ceiling((double)cantidadNecesaria / multiplos) * multiplos),
                    CantidadBruta = cantidadBruta,
                    Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                    FechaRecepcion = fechaRecepcion,
                    CodigoIvaProducto = prod.IVA_Soportado?.Trim(),
                    TipoLinea = Constantes.TiposLineaCompra.PRODUCTO,
                    Texto = prod.Nombre?.Trim(),
                    Stock = stock,
                    StockMaximo = stockMaximo,
                    PendienteEntregar = pendienteEntregar,
                    PendienteRecibir = pendienteRecibir,
                    Multiplos = multiplos,
                    PrecioTarifa = prod.PVP ?? 0,
                    EstadoProducto = prod.Estado ?? 0
                });
            }

            return productosInsertar;
        }

        
        // PUT: api/PedidosCompra/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutPedidoCompra(PedidoCompraDTO pedido)
        {
            if (!ModelState.IsValid || pedido == null)
            {
                return BadRequest(ModelState);
            }

            CabPedidoCmp cabPedidoCmp = db.CabPedidosCmp.Include(c => c.LinPedidoCmps).Single(c => c.Empresa == pedido.Empresa && c.Número == pedido.Id);
            // NestoAPI#693: cómo estaban las líneas, para saber si el cambio retrasa pedidos de venta que contaban con ellas
            List<LineaCompraPromesaRiesgo> lineasAntes = cabPedidoCmp.LinPedidoCmps.Select(LineaCompraPromesaRiesgo.De).ToList();

            // NestoAPI#853 (corte 2): al enviar, la fecha de recepción por el plazo real del proveedor (solo con el interruptor
            // Compras.FechaRecepcionPorPlazoReal = «1» y la tabla de plazos con datos; si no, hoy + DíasEnServir, como siempre). Nunca lanza.
            FechaRecepcionEstimada fechaAlEnviar = AplicarEnvio(cabPedidoCmp, pedido.PathPedido);

            db.Entry(cabPedidoCmp).State = EntityState.Modified;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!CabPedidoCmpExists(pedido.Empresa, pedido.Id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            if (fechaAlEnviar != null)
            {
                // NestoAPI#853: registro del envío (con el interruptor encendido o apagado) para medir quién acierta. Nunca lanza.
                FechaRecepcionAlEnviar.Registrar(cabPedidoCmp.Empresa, cabPedidoCmp.Número, cabPedidoCmp.NºProveedor, cabPedidoCmp.DíasEnServir,
                    fechaAlEnviar, UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO));
            }

            // NestoAPI#693: si retrasa la fecha, baja la cantidad o quita líneas, se recalculan los pedidos de venta afectados
            // (en un job, un minuto después). Con el interruptor apagado no hace nada; nunca lanza.
            Dictionary<string, CausaPromesaRiesgo> empeoran = CambiosCompraPromesaRiesgo.QueEmpeora(cabPedidoCmp.Número, lineasAntes,
                cabPedidoCmp.LinPedidoCmps.Select(LineaCompraPromesaRiesgo.De));
            if (empeoran.Any())
            {
                EventosPromesaRiesgo.Anotar(cabPedidoCmp.Empresa, empeoran.Keys, $"pedido a proveedor {cabPedidoCmp.Número} modificado", empeoran);
            }

            return StatusCode(HttpStatusCode.NoContent);
        }
        


        /// <summary>
        /// Al enviar el pedido (llega PathPedido y aún no lo tenía): todas las líneas, enviadas y con la fecha de recepción (NestoAPI#853: por el
        /// plazo real del proveedor con el interruptor Compras.FechaRecepcionPorPlazoReal = «1» y la tabla de plazos con datos; si no, hoy +
        /// DíasEnServir, como siempre; también la del modelo ML.NET en sombra, que solo manda con Compras.FechaRecepcionQuienManda = «Modelo»).
        /// Null si no es un envío. Nunca lanza. Lo usan el PUT de siempre y el de los cambios (NestoAPI#932).
        /// </summary>
        private FechaRecepcionEstimada AplicarEnvio(CabPedidoCmp cabPedidoCmp, string pathPedido)
        {
            if (!string.IsNullOrEmpty(cabPedidoCmp.PathPedido) || string.IsNullOrEmpty(pathPedido))
            {
                return null;
            }
            cabPedidoCmp.PathPedido = pathPedido;
            List<LinPedidoCmp> deProducto = cabPedidoCmp.LinPedidoCmps.Where(l => l.TipoLínea?.Trim() == "1").ToList();
            FechaRecepcionEstimada fechaAlEnviar = FechaRecepcionAlEnviar.Calcular(cabPedidoCmp.Empresa, cabPedidoCmp.NºProveedor, cabPedidoCmp.DíasEnServir,
                deProducto.Count, (double)deProducto.Sum(l => l.BaseImponible), cabPedidoCmp.Número);
            foreach (var linea in cabPedidoCmp.LinPedidoCmps)
            {
                linea.Enviado = true;
                linea.FechaRecepción = fechaAlEnviar.Fecha;
            }
            return fechaAlEnviar;
        }

        /// <summary>NestoAPI#932: 404 si el pedido no existe; 409 PEDIDO_COMPRA_CAMBIADO si no está como cuando se cargó.</summary>
        private static void ComprobarVersion(string empresa, int pedido, string versionActual, string versionPedida)
        {
            if (versionActual == null)
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.NotFound, ReglaAlbaranCompra.CODIGO_PEDIDO_NO_EXISTE,
                    $"No existe el pedido de compra {pedido} en la empresa {empresa}.", empresa, pedido);
            }
            if (!string.Equals(versionActual, versionPedida?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.Conflict, ReglaGuardarPedidoCompra.CODIGO_CAMBIADO,
                    $"El pedido de compra {pedido} ha cambiado desde que lo abrió: vuelva a cargarlo y repita los cambios. No se ha guardado nada.", empresa, pedido);
            }
        }

        /// <summary>NestoAPI#932: la huella del pedido tal como está en la BD (sin seguimiento de EF), o null si no existe.</summary>
        private static async Task<string> LeerVersion(NVEntities contexto, string empresa, int pedido)
        {
            CabPedidoCmp cabecera = await contexto.CabPedidosCmp.AsNoTracking().FirstOrDefaultAsync(c => c.Empresa == empresa && c.Número == pedido).ConfigureAwait(false);
            if (cabecera == null)
            {
                return null;
            }
            List<LinPedidoCmp> lineas = await contexto.LinPedidoCmps.AsNoTracking().Where(l => l.Empresa == empresa && l.Número == pedido).ToListAsync().ConfigureAwait(false);
            return HuellaPedidoCompra.Calcular(cabecera, lineas);
        }

        // PUT api/PedidosCompra/1/221022/Cambios   { "Pedido": { …el DTO del GET… }, "Version": "…la del GET…" }
        /// <summary>
        /// NestoAPI#932: guarda los cambios de la cabecera (nº de documento del proveedor, fecha, forma y plazos de pago, primer vencimiento y
        /// comentarios) y de las líneas (añadir, cambiar y borrar las que no tienen albarán; las que lo tienen no se tocan y se dice por qué en
        /// LineasNoModificables). 409 PEDIDO_COMPRA_CAMBIADO si el pedido no está como en la Version que dio el GET. Todo o nada. El usuario, el
        /// del token. Si llega PathPedido y el pedido aún no estaba enviado, hace lo mismo que el PUT de siempre al enviar. El PUT de siempre
        /// (api/PedidosCompra) no cambia.
        /// </summary>
        [HttpPut]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Cambios")]
        [ResponseType(typeof(ResultadoGuardarPedidoCompraDTO))]
        public async Task<IHttpActionResult> PutCambiosPedidoCompra(string empresa, int pedido, [FromBody] PeticionGuardarPedidoCompraDTO peticion)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string error = ReglaGuardarPedidoCompra.Validar(peticion, empresa, pedido);
            if (error != null)
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.BadRequest, ReglaGuardarPedidoCompra.CODIGO_PETICION, error, empresa, pedido);
            }
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO));
            DateTime ahora = DateTime.Now;
            // Primero sin bloquear: el 404 y el 409 previsibles no abren transacción (ni llenan ELMAH)
            ComprobarVersion(empresa, pedido, await LeerVersion(db, empresa, pedido).ConfigureAwait(false), peticion.Version);
            FechaRecepcionEstimada fechaAlEnviar = null;
            CabPedidoCmp cabecera = null;
            List<LineaCompraPromesaRiesgo> lineasAntes = null;

            ResultadoGuardarPedidoCompraDTO resultado = await UnidadDeTrabajo.TodoONadaAsync(db, $"Cambios del pedido de compra {pedido}", async unidad =>
            {
                // Bloquea el pedido hasta el final: nadie lo cambia entre la comprobación de la versión y el guardado
                _ = await db.Database.SqlQuery<int>("SELECT [Número] FROM CabPedidoCmp WITH (UPDLOCK, ROWLOCK) WHERE Empresa = @p0 AND [Número] = @p1",
                    new SqlParameter("@p0", SqlDbType.Char, 3) { Value = empresa }, new SqlParameter("@p1", SqlDbType.Int) { Value = pedido })
                    .ToListAsync().ConfigureAwait(false);
                ComprobarVersion(empresa, pedido, await LeerVersion(db, empresa, pedido).ConfigureAwait(false), peticion.Version);
                cabecera = await db.CabPedidosCmp.Include(c => c.LinPedidoCmps).SingleAsync(c => c.Empresa == empresa && c.Número == pedido).ConfigureAwait(false);
                lineasAntes = cabecera.LinPedidoCmps.Select(LineaCompraPromesaRiesgo.De).ToList();
                PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(cabecera, peticion.Pedido, usuario, ahora);
                foreach (LinPedidoCmp borrar in plan.Borrar)
                {
                    _ = db.LinPedidoCmps.Remove(borrar); // EF la quita también de la colección de la cabecera
                }
                foreach (LinPedidoCmp nueva in plan.Nuevas)
                {
                    cabecera.LinPedidoCmps.Add(nueva);
                }
                fechaAlEnviar = AplicarEnvio(cabecera, peticion.Pedido.PathPedido);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                return new ResultadoGuardarPedidoCompraDTO
                {
                    Empresa = empresa,
                    Pedido = pedido,
                    // Leída de la BD (los desencadenadores recalculan importes): la que daría ahora el GET
                    Version = await LeerVersion(db, empresa, pedido).ConfigureAwait(false),
                    CabeceraCambiada = plan.CabeceraCambiada,
                    LineasNuevas = plan.Nuevas.Count,
                    LineasCambiadas = plan.Cambiadas.Count,
                    LineasBorradas = plan.Borrar.Count,
                    LineasNoModificables = plan.NoModificables,
                    Mensaje = plan.NoModificables.Any()
                        ? $"Guardado el pedido de compra {pedido}. No se han tocado {plan.NoModificables.Count} línea(s): " +
                          string.Join(" ", plan.NoModificables.Select(n => $"{n.Id}: {n.Motivo}"))
                        : $"Guardado el pedido de compra {pedido}."
                };
            }).ConfigureAwait(false);

            if (fechaAlEnviar != null)
            {
                FechaRecepcionAlEnviar.Registrar(cabecera.Empresa, cabecera.Número, cabecera.NºProveedor, cabecera.DíasEnServir,
                    fechaAlEnviar, UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO));
            }
            // NestoAPI#693: si retrasa la fecha, baja la cantidad o quita líneas, se recalculan los pedidos de venta afectados (nunca lanza)
            Dictionary<string, CausaPromesaRiesgo> empeoran = CambiosCompraPromesaRiesgo.QueEmpeora(cabecera.Número, lineasAntes,
                cabecera.LinPedidoCmps.Select(LineaCompraPromesaRiesgo.De));
            if (empeoran.Any())
            {
                EventosPromesaRiesgo.Anotar(cabecera.Empresa, empeoran.Keys, $"pedido a proveedor {cabecera.Número} modificado", empeoran);
            }
            return Ok(resultado);
        }

        // POST: api/PedidosCompra
        [ResponseType(typeof(int))]
        public async Task<IHttpActionResult> PostPedidoCompra(PedidoCompraDTO pedido)
        {
            if (!ModelState.IsValid || pedido == null)
            {
                return BadRequest(ModelState);
            }

            var cabecera = await _servicio.CrearPedido(pedido, db);

            return Ok(cabecera.Número);
            //return CreatedAtRoute("DefaultApi", new { empresa = cabFacturaCmp.Empresa, id = cabFacturaCmp.Número }, cabFacturaCmp);
        }

        [HttpPost]
        [EnableCors(origins: "*", headers: "*", methods: "*", SupportsCredentials = true)]
        [Route("api/PedidosCompra/CrearAlbaranYFactura")]
        [ResponseType(typeof(CrearFacturaCmpResponse))]
        public async Task<IHttpActionResult> CrearAlbaranYFactura(CrearFacturaCmpRequest request)
        {
            if (request == null)
            {
                return null;
            }

            // NestoAPI#939: 400 de usted si se piden a la vez pago por banco y liquidación. prdContabilizar necesita el usuario: si el pedido
            // no lo trae, el del token (solo cuando se pide pago; sin él, todo como siempre).
            if (OpcionesPagoFacturaCompra.De(request) != null && request.Pedido != null && string.IsNullOrWhiteSpace(request.Pedido.Usuario))
            {
                request.Pedido.Usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            }

            // NestoAPI#668: las fechas se fijan UNA vez, antes de los reintentos (AplicarAlPedido cambia
            // la fecha del pedido y el pago tiene que seguir con la del movimiento).
            FechasFacturaCompra fechas = FechasFacturaCompra.Calcular(request.Pedido?.Fecha ?? DateTime.Today, request.FechaFactura);

            if (request.Ensayo)
            {
                // NestoAPI#930: no escribe nada; sin Ensayo (lo de siempre) sigue abajo, igual que antes
                return Ok(await new CreadorFacturaCompra(_servicio, _comprobadorFechas).Ensayar(request, fechas).ConfigureAwait(false));
            }

            try
            {
                // NestoAPI#384: reintento ante deadlock de la operación COMPLETA (transacción y
                // contexto NUEVOS en cada intento, patrón #273: la víctima 1205 se revierte entera).
                // Caso real 17/08/26: los gastos de remesa deadlockeaban a las y cuarto contra el
                // job de Verifactu y el usuario veía el 500 con la mitad contabilizada.
                CrearFacturaCmpResponse resultado = await Infraestructure.Contabilidad.ContabilidadService
                    .ReintentarSiDeadlock(() => CrearAlbaranYFacturaUnaVez(request, fechas));
                return Ok(resultado);
            }
            catch (FechaCompraNoPermitidaException ex)
            {
                // NestoAPI#668: no se ha creado nada; el cliente puede reenviar con FechaFactura = FechaPropuesta
                return Content(HttpStatusCode.Conflict, ex.ToDTO());
            }
        }

        // El camino de siempre, en CreadorFacturaCompra (también lo usa el registro de las facturas de Meta, Carlos 09/12/26).
        private Task<CrearFacturaCmpResponse> CrearAlbaranYFacturaUnaVez(CrearFacturaCmpRequest request, FechasFacturaCompra fechas)
            => new CreadorFacturaCompra(_servicio, _comprobadorFechas).CrearUnaVez(request, fechas);

        /*
        // DELETE: api/PedidosCompra/5
        [ResponseType(typeof(CabFacturaCmp))]
        public async Task<IHttpActionResult> DeleteCabFacturaCmp(string id)
        {
            CabFacturaCmp cabFacturaCmp = await db.CabFacturasCmp.FindAsync(id);
            if (cabFacturaCmp == null)
            {
                return NotFound();
            }

            db.CabFacturasCmp.Remove(cabFacturaCmp);
            await db.SaveChangesAsync();

            return Ok(cabFacturaCmp);
        }
        */

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool CabPedidoCmpExists(string empresa, int id)
        {
            return db.CabPedidosCmp.Any(e => e.Empresa == empresa && e.Número == id);
        }

        [HttpGet]
        [Route("api/PedidosCompra/FacturasContabilizadasProveedor")]
        [ResponseType(typeof(List<Models.PedidosCompra.FacturaContabilizadaProveedorDTO>))]
        public async Task<IHttpActionResult> GetFacturasContabilizadasProveedor(string proveedor, DateTime desde, DateTime hasta)
        {
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            var facturas = await db.CabFacturasCmp
                .Where(f => f.Empresa == empresa
                    && f.NºProveedor == proveedor
                    && f.Fecha >= desde && f.Fecha <= hasta
                    && f.NºDocumentoProv != null)
                .ToListAsync();
            var resultado = facturas
                .Where(f => f.NºDocumentoProv != null && f.NºDocumentoProv.Trim().Length > 0)
                .GroupBy(f => f.NºDocumentoProv.Trim())
                .Select(g => new Models.PedidosCompra.FacturaContabilizadaProveedorDTO
                {
                    NumeroDocumentoProv = g.Key,
                    NumeroFactura = int.TryParse(g.First().Número?.Trim(), out int n) ? n : 0
                })
                .ToList();
            return Ok(resultado);
        }
    }
}