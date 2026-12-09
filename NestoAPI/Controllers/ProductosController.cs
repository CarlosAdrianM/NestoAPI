using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Kits;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.Productos;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class ProductosController : ApiController
    {
        private readonly NVEntities db;
        private readonly IProductoService productoService = new ProductoService();
        private readonly IGestorSincronizacion _gestorSincronizacion;
        private readonly IGestorProductos _gestorProductos;

        public ProductosController()
        {
            db = new NVEntities();
            _gestorSincronizacion = new GestorSincronizacion(db);
            // Sincronización sin repetidos (09/12/26): por el punto único de los mensajes de producto (lo pedido a demanda, forzado).
            _gestorProductos = PublicadorProductosTienda.Produccion(new GestorProductos(new SincronizacionEventWrapper(new GooglePubSubEventPublisher())));
            _productosPublicados = CrearRepositorioPublicados();
        }

        /// <param name="productosPublicados">Sincronización sin repetidos: donde Republicar marca «forzar». null = no se marca nada.</param>
        public ProductosController(NVEntities db, IGestorSincronizacion gestorSincronizacion = null, IGestorProductos gestorProductos = null,
            IServicioEstadoProductos servicioEstado = null, IRepositorioProductosPublicados productosPublicados = null)
        {
            this.db = db;
            _gestorSincronizacion = gestorSincronizacion ?? new GestorSincronizacion(db);
            _gestorProductos = gestorProductos;
            _servicioEstado = servicioEstado;
            _productosPublicados = productosPublicados;
        }

        private readonly IRepositorioProductosPublicados _productosPublicados;

        private static IRepositorioProductosPublicados CrearRepositorioPublicados()
        {
            try
            {
                return RepositorioProductosPublicadosSql.DesdeConfiguracion();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private IServicioEstadoProductos _servicioEstado;

        /// <summary>NestoAPI#738: se crea al usarlo (el resto de endpoints no necesitan el motor de las propuestas de stock).</summary>
        private IServicioEstadoProductos ServicioEstado => _servicioEstado ?? (_servicioEstado = new ServicioEstadoProductos(new RepositorioEstadoProductos(db)));

        /*
        // GET: api/Productos
        public IQueryable<Producto> GetProductos()
        {
            return db.Productos;
        }
        */

        // GET: api/Productos/5
        [ResponseType(typeof(ProductoPlantillaDTO))]
        public async Task<IHttpActionResult> GetProducto(string empresa, string id)
        {
            Producto producto = await db.Productos.SingleOrDefaultAsync(p => p.Empresa == empresa && p.Número == id);
            if (producto == null)
            {
                return NotFound();
            }

            ProductoPlantillaDTO productoDTO = new ProductoPlantillaDTO()
            {
                producto = producto.Número,
                nombre = producto.Nombre,
                precio = (decimal)producto.PVP,
                aplicarDescuento = producto.Aplicar_Dto,
                // NestoAPI#583: la importación de PrestaShop toma de aquí el IVA de la ficha (los cursos son EX)
                iva = producto.IVA_Repercutido?.Trim()
            };

            return Ok(productoDTO);
        }

        // GET: api/Productos/5
        [ResponseType(typeof(List<ClienteProductoDTO>))]
        public async Task<IHttpActionResult> GetProducto(string empresa, string id, string vendedor)
        {
            var lineasVenta = db.LinPedidoVtas.Include("Cliente").Where(l => l.Empresa == empresa && l.Producto == id);
            if (lineasVenta != null && !string.IsNullOrWhiteSpace(vendedor))
            {
                IServicioVendedores _servicioVendedores = new ServicioVendedores();
                var listaVendedores = (await _servicioVendedores.VendedoresEquipo(empresa, vendedor)).Select(v => v.vendedor);
                lineasVenta = lineasVenta
                    .Where(l => listaVendedores.Contains(l.Cliente.Vendedor) ||
                        (l.Cliente.VendedoresClienteGrupoProductoes
                            .FirstOrDefault() != null &&
                         listaVendedores.Contains(l.Cliente.VendedoresClienteGrupoProductoes
                            .FirstOrDefault().Vendedor))
                );
            }

            if (lineasVenta == null)
            {
                return NotFound();
            }

            var clienteProductoDTO = lineasVenta
                .Select(l => new ClienteProductoDTO
                {
                    Vendedor = l.Cliente.Vendedor.Trim(),
                    Cliente = l.Nº_Cliente.Trim(),
                    Contacto = l.Contacto.Trim(),
                    Nombre = l.Cliente.Nombre.Trim(),
                    Direccion = l.Cliente.Dirección.Trim(),
                    CodigoPostal = l.Cliente.CodPostal.Trim(),
                    Poblacion = l.Cliente.Población.Trim(),
                    Cantidad = (int)l.Cantidad,
                    EstadoMaximo = l.Estado,
                    EstadoMinimo = l.Estado,
                    UltimaCompra = l.Fecha_Modificación
                });

            clienteProductoDTO = clienteProductoDTO.GroupBy(g => new
            {
                g.Vendedor,
                g.Cliente,
                g.Contacto,
                g.Nombre,
                g.Direccion,
                g.CodigoPostal,
                g.Poblacion
            })
            .Select(x => new ClienteProductoDTO
            {
                Vendedor = x.Key.Vendedor,
                Cliente = x.Key.Cliente,
                Contacto = x.Key.Contacto,
                Nombre = x.Key.Nombre,
                Direccion = x.Key.Direccion,
                CodigoPostal = x.Key.CodigoPostal,
                Poblacion = x.Key.Poblacion,
                Cantidad = x.Sum(c => c.Cantidad),
                EstadoMaximo = x.Max(c => c.EstadoMaximo),
                EstadoMinimo = x.Min(c => c.EstadoMinimo),
                UltimaCompra = x.Max(c => c.UltimaCompra)
            });

            return Ok(clienteProductoDTO.OrderByDescending(c => c.Cantidad));
        }

        // GET: api/Productos/5
        [ResponseType(typeof(ProductoDTO))]
        public async Task<IHttpActionResult> GetProducto(string empresa, string id, bool fichaCompleta)
        {
            Producto producto = await db.Productos.Include(p => p.Kits).SingleOrDefaultAsync(p => p.Empresa == empresa && p.Número == id).ConfigureAwait(false);
            if (producto == null)
            {
                return NotFound();
            }

            // NestoAPI#369: un producto a medio dar de alta (sin familia, subgrupo o PVP) no puede
            // tirar la ficha con un NRE: se mapea null-safe y el que lo consulta ve lo que haya
            ProductoDTO productoDTO = new ProductoDTO()
            {
                UrlFoto = fichaCompleta ? await ProductoDTO.RutaImagen(id).ConfigureAwait(false) : null,
                PrecioPublicoFinal = fichaCompleta ? await ProductoDTO.LeerPrecioPublicoFinal(id, db).ConfigureAwait(false) : 0,
                UrlEnlace = fichaCompleta ? EnlacesTienda.ParaPantallaNesto(await ProductoDTO.RutaEnlace(id).ConfigureAwait(false)) : null,
                Producto = producto.Número?.Trim(),
                Nombre = producto.Nombre?.Trim(),
                Tamanno = producto.Tamaño,
                UnidadMedida = producto.UnidadMedida?.Trim(),
                Familia = producto.Familia1?.Descripción?.Trim(),
                PrecioProfesional = producto.PVP ?? 0,
                Estado = producto.Estado ?? 0,
                Grupo = producto.Grupo,
                SubgrupoCodigo = producto.SubGrupo?.Trim(),
                Subgrupo = producto.SubGruposProducto?.Descripción?.Trim(),
                RoturaStockProveedor = producto.RoturaStockProveedor,
                ExclusivoProfesional = producto.ExclusivoProfesional,   // NestoAPI#421
                CodigoBarras = producto.CodBarras?.Trim()
            };

            // NestoAPI#681 (Ariadna#49): la referencia del proveedor principal, para distinguir productos que se parecen
            if (fichaCompleta)
            {
                Dictionary<string, string> referencias = await ProductoDTO.LeerReferenciasProveedor(db, producto.Empresa, new[] { producto.Número }).ConfigureAwait(false);
                productoDTO.ReferenciaProveedor = producto.Número != null && referencias.TryGetValue(producto.Número.Trim(), out string referencia) ? referencia : null;
            }

            // NestoAPI#644: este DTO es el que se publica por Nesto_sync, y el campo viajaba
            // siempre a 0. Sin clasificación se queda en 0 (= sin clasificar, como en el buscador).
            productoDTO.ClasificacionMasVendidos = await db.ClasificacionMasVendidos
                .Where(c => c.Empresa == empresa && c.Producto == id)
                .Select(c => (int?)c.Posicion)
                .FirstOrDefaultAsync().ConfigureAwait(false) ?? 0;

            // NestoAPI#446: la tarifa profesional también es "el precio al que compra" para
            // quien hace pedidos sin ver los precios. El PVP público se queda: es el de la web.
            if (PoliticaPreciosOcultos.EsUsuarioSinPrecios(User?.Identity))
            {
                productoDTO.PrecioProfesional = 0;
            }

            foreach (var kit in producto.Kits)
            {
                productoDTO.ProductosKit.Add(new ProductoKit
                {
                    ProductoId = kit.NúmeroAsociado.Trim(),
                    Cantidad = kit.Cantidad
                });
            }
            // Lo dejo medio-hardcoded porque no quiero que los vendedores vean otros almacenes
            if (!producto.Ficticio && fichaCompleta)
            {
                productoDTO.Stocks.Add(await productoService.CalcularStockProducto(id, Constantes.Productos.ALMACEN_POR_DEFECTO));
                productoDTO.Stocks.Add(await productoService.CalcularStockProducto(id, Constantes.Productos.ALMACEN_TIENDA));
                productoDTO.Stocks.Add(await productoService.CalcularStockProducto(id, Constantes.Almacenes.ALCOBENDAS));
            }

            return Ok(productoDTO);
        }

        // GET: api/Productos/5
        public async Task<ICollection<ProductoDTO>> GetProducto(string empresa, string filtroNombre, string filtroFamilia, string filtroSubgrupo, string almacen = "")
        {
            IQueryable<Producto> productos = db.Productos.Where(p => p.Empresa == empresa && p.Estado >= Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO && p.Grupo != Constantes.Productos.GRUPO_MATERIAS_PRIMAS);
            if (filtroNombre != null && filtroNombre.Trim() != "")
            {
                productos = productos.Where(p => p.Nombre.Contains(filtroNombre));
            }
            if (filtroFamilia != null && filtroFamilia.Trim() != "")
            {
                productos = productos.Where(p => p.Familia1.Descripción.Contains(filtroFamilia));
            }
            if (filtroSubgrupo != null && filtroSubgrupo?.Trim() != "")
            {
                productos = productos.Where(p => p.SubGruposProducto.Descripción.Contains(filtroSubgrupo));
            }

            var productosDTO = await productos.Select(x => new ProductoDTO
            {
                Producto = x.Número.Trim(),
                Nombre = x.Nombre.Trim(),
                Familia = x.Familia1.Descripción.Trim(),
                Subgrupo = x.SubGruposProducto.Descripción.Trim(),
                // 13/11/26: un producto con el PVP sin rellenar tumbaba toda la búsqueda («The cast to value type 'System.Decimal' failed»)
                PrecioProfesional = x.PVP ?? 0,
                Estado = (short)x.Estado
            }).ToListAsync();

            if (almacen != string.Empty)
            {
                foreach (var productoDTO in productosDTO)
                {
                    productoDTO.Stocks.Add(await productoService.CalcularStockProducto(productoDTO.Producto, almacen));
                }
            }

            return productosDTO;
        }

        /// <summary>
        /// NestoAPI#524: el cálculo del precio de cliente. Es GestorPrecios, que abre su propia
        /// conexión a la base de datos; los tests lo sustituyen.
        /// </summary>
        internal Action<PrecioDescuentoProducto> CalcularDescuentoProducto { get; set; } = GestorPrecios.calcularDescuentoProducto;

        // GET: api/Productos/5
        [ResponseType(typeof(ProductoPlantillaDTO))]
        public async Task<IHttpActionResult> GetProducto(string empresa, string id, string cliente, string contacto, short cantidad)
        {
            // NestoAPI#446: quien hace pedidos sin ver los precios (o sin ver los descuentos) no
            // ve el precio de cliente.
            return await ObtenerProductoCliente(empresa, id, cliente, contacto, cantidad,
                PoliticaPreciosOcultos.NivelDe(User?.Identity));
        }

        /// <summary>
        /// NestoAPI#524: el precio REAL de cliente, con el que se construye su pedido. No mira quién
        /// ha iniciado sesión: ocultarle el precio a una persona no puede cambiar lo que paga su
        /// empresa. OJO: no vale con llamar a GetProducto desde otro controller creyendo que "no
        /// lleva usuario". Un ApiController creado con new tiene un RequestBackedHttpRequestContext
        /// cuyo Principal cae a Thread.CurrentPrincipal, que es el usuario del JWT. Así salió el
        /// pedido 926936 sin descuentos (cargo 31), y con el cargo 30 habría salido a precio cero.
        /// </summary>
        internal Task<IHttpActionResult> GetProductoPrecioReal(string empresa, string id, string cliente, string contacto, short cantidad)
        {
            return ObtenerProductoCliente(empresa, id, cliente, contacto, cantidad, PoliticaPreciosOcultos.NivelPrecios.Completo);
        }

        private async Task<IHttpActionResult> ObtenerProductoCliente(string empresa, string id, string cliente, string contacto,
            short cantidad, PoliticaPreciosOcultos.NivelPrecios nivelPrecios)
        {
            Producto producto = await db.Productos.SingleOrDefaultAsync(p => p.Empresa == empresa && p.Número == id);
            if (producto == null)
            {
                // El código de barras puede estar compartido por varios productos: en ese caso
                // devolvemos la lista (409) para que el cliente deje elegir, en vez de lanzar 500.
                List<Producto> porCodigoBarras = await BuscarPorCodigoBarras(empresa, id, incluirNumero: false).ConfigureAwait(false);
                if (porCodigoBarras.Count == 0)
                {
                    return NotFound();
                }
                if (porCodigoBarras.Count > 1)
                {
                    return Content(HttpStatusCode.Conflict, await ListarDuplicadosCodigoBarras(porCodigoBarras).ConfigureAwait(false));
                }
                producto = porCodigoBarras[0];
            }

            ProductoPlantillaDTO productoDTO = new ProductoPlantillaDTO()
            {
                producto = producto.Número.Trim(),
                nombre = producto.Nombre.Trim(),
                precio = (decimal)producto.PVP,
                aplicarDescuento = producto.Aplicar_Dto,
                iva = producto.IVA_Repercutido
            };

            PrecioDescuentoProducto precio = new PrecioDescuentoProducto
            {
                precioCalculado = 0, //lo recalcula el gestor de precios
                descuentoCalculado = 0, //lo recalcula el gestor de precios
                producto = producto,
                cliente = cliente,
                contacto = contacto,
                cantidad = cantidad,
                aplicarDescuento = producto.Aplicar_Dto || cliente == Constantes.ClientesEspeciales.EL_EDEN
            };

            if (cliente == Constantes.ClientesEspeciales.PUBLICO_FINAL)
            {
                var porcentajeIVA = 1.21M;
                if (producto.IVA_Repercutido == Constantes.Empresas.IVA_REDUCIDO)
                {
                    porcentajeIVA = 1.1m;
                }
                precio.precioCalculado = await ProductoDTO.LeerPrecioPublicoFinal(producto.Número.Trim(), db) / porcentajeIVA;
            }
            else
            {
                CalcularDescuentoProducto(precio);
            }

            productoDTO.precio = precio.precioCalculado;
            productoDTO.aplicarDescuento = precio.aplicarDescuento;
            productoDTO.descuento = precio.descuentoCalculado;

            PoliticaPreciosOcultos.AplicarNivel(productoDTO, nivelPrecios, producto.PVP ?? 0);
            // Caso Cazcarra COS/OUM (01/12/26): de dónde sale el descuento que la API pone sola. Después de AplicarNivel: si a quien
            // pregunta se le tapa el descuento (queda 0), tampoco se le dice de dónde sale.
            MotivoDescuentoProducto motivoDescuento = ReglaMotivoDescuento.De(precio, productoDTO.descuento);
            productoDTO.MotivoDescuento = motivoDescuento.Texto;
            productoDTO.OrigenDescuento = motivoDescuento.Origen;

            return Ok(productoDTO);
        }

        // GET: api/Productos/ClasificacionMasVendidos?empresa=1
        /// <summary>
        /// NestoAPI#644: la clasificación de más vendidos COMPLETA, para que la tienda la descargue
        /// cada noche y ordene sus listados por «Relevancia». Va por endpoint y no por Nesto_sync
        /// porque un cambio de posición no republica el producto.
        ///
        /// La tabla la rellena prdActualizarClasificacionProductos (job del Agente SQL
        /// «Actualizar estados productos», diario a las 20:00, tarda unos 6 minutos).
        ///
        /// Lo llama la tienda por cron: API key de PrestaShop en la cabecera X-API-KEY, como
        /// prestashop-login. Sin ella o con una mala, 401.
        /// </summary>
        [HttpGet]
        [ApiKey("ApiKeyPrestashop", "X-API-KEY")]
        [ResponseType(typeof(List<ClasificacionMasVendidosDTO>))]
        [Route("api/Productos/ClasificacionMasVendidos")]
        public async Task<IHttpActionResult> GetClasificacionMasVendidos(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            List<ClasificacionMasVendidosDTO> filas = await db.ClasificacionMasVendidos
                .AsNoTracking()
                .Where(c => c.Empresa == empresa)
                .OrderBy(c => c.Posicion)
                .Select(c => new ClasificacionMasVendidosDTO
                {
                    Producto = c.Producto,
                    Posicion = c.Posicion
                })
                .ToListAsync().ConfigureAwait(false);

            // El Trim en memoria: dentro de la proyección EF lo traduciría a LTRIM(RTRIM()) igual,
            // pero así no depende del proveedor y los tests con datos en memoria lo cubren.
            foreach (ClasificacionMasVendidosDTO fila in filas)
            {
                fila.Producto = fila.Producto?.Trim();
            }

            return Ok(filas);
        }

        // GET: api/Productos/Relacionados/5
        [ResponseType(typeof(List<ProductoDTO>))]
        [Route("api/Productos/Relacionados")]
        public async Task<IHttpActionResult> GetProductosRelacionados(string id)
        {
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            // Obtener el producto base
            Producto productoBase = db.Productos.SingleOrDefault(p => p.Empresa == empresa && p.Número == id);
            if (productoBase == null)
            {
                return NotFound();
            }

            // Obtener productos relacionados que cumplen con los criterios
            var productosRelacionados = db.Productos
                .Where(p => p.Empresa == empresa && p.Grupo == productoBase.Grupo && p.SubGrupo == productoBase.SubGrupo && p.PVP > productoBase.PVP && p.Estado == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
                .OrderBy(p => p.PVP);

            // Obtener los tres productos con menor posición en ClasificacionMasVendidos
            var productosOrdenados = db.ClasificacionMasVendidos
                .Where(cm => productosRelacionados.Any(pr => pr.Número == cm.Producto && pr.Empresa == cm.Empresa))
                .OrderBy(cm => cm.Posicion)
                .Take(3)
                .Select(cm => new
                {
                    Producto = productosRelacionados.FirstOrDefault(pr => pr.Número == cm.Producto && pr.Empresa == cm.Empresa)
                })
                .ToList();

            // Mapear los productos a DTO
            var productosDTO = await Task.WhenAll(productosOrdenados.Select(async p => new ProductoDTO
            {
                UrlFoto = await ProductoDTO.RutaImagen(id).ConfigureAwait(false),
                //UrlEnlace = await ProductoDTO.RutaEnlace(id).ConfigureAwait(false),
                Producto = p.Producto.Número?.Trim(),
                Nombre = p.Producto.Nombre?.Trim(),
                PrecioProfesional = (decimal)p.Producto.PVP,
                Estado = (short)p.Producto.Estado
            })).ConfigureAwait(false);

            return Content(HttpStatusCode.OK, productosDTO.ToList(), Configuration.Formatters.JsonFormatter);
        }


        // GET: api/Productos/Relacionados/5
        [ResponseType(typeof(List<SubgrupoProductoDTO>))]
        [Route("api/Productos/Subgrupos")]
        public async Task<IHttpActionResult> GetSubgrupos()
        {
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            // Obtener el producto base
            var subgrupos = db.SubGruposProductoes
                .Where(s => s.Empresa == empresa)
                .OrderBy(s => s.Grupo)
                .ThenBy(s => s.Descripción)
                .Select(s => new SubgrupoProductoDTO
                {
                    Grupo = s.Grupo.Trim(),
                    Subgrupo = s.Número.Trim(),
                    Nombre = s.Descripción.Trim()
                });

            return Content(HttpStatusCode.OK, subgrupos.ToList(), Configuration.Formatters.JsonFormatter);
        }


        // NestoAPI#249: grupos alternativos por los que puede comisionar un producto marcado
        // (además del de su ficha). Los mantiene Nesto desde la ficha del producto.
        [ResponseType(typeof(List<string>))]
        [Route("api/Productos/GruposComisionables")]
        public async Task<IHttpActionResult> GetGruposComisionables(string empresa, string producto)
        {
            List<string> grupos = await db.ProductosGruposComisionablesAlternativos
                .Where(g => g.Empresa == empresa && g.Producto == producto)
                .OrderBy(g => g.Id)
                .Select(g => g.GrupoAlternativo)
                .ToListAsync()
                .ConfigureAwait(false);
            return Ok(grupos.Select(g => g.Trim()).ToList());
        }

        // NestoAPI#249: sustituye el conjunto de grupos alternativos del producto por el recibido
        // (lista vacía = desmarcar el producto). El usuario de auditoría sale del Identity.
        [HttpPut]
        [Authorize]
        [Route("api/Productos/GruposComisionables")]
        public async Task<IHttpActionResult> PutGruposComisionables([FromBody] ProductoGruposComisionablesDTO dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Empresa) || string.IsNullOrWhiteSpace(dto.Producto))
            {
                return BadRequest("Empresa y Producto son obligatorios");
            }
            List<string> gruposNuevos = (dto.Grupos ?? new List<string>())
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(g => g.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string empresa = dto.Empresa.Trim();
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            var actuales = await db.ProductosGruposComisionablesAlternativos
                .Where(g => g.Empresa == empresa && g.Producto == dto.Producto)
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var actual in actuales.Where(a => !gruposNuevos.Contains(a.GrupoAlternativo.Trim(), StringComparer.OrdinalIgnoreCase)))
            {
                _ = db.ProductosGruposComisionablesAlternativos.Remove(actual);
            }
            foreach (string grupo in gruposNuevos.Where(g => !actuales.Any(a => a.GrupoAlternativo.Trim().Equals(g, StringComparison.OrdinalIgnoreCase))))
            {
                _ = db.ProductosGruposComisionablesAlternativos.Add(new ProductoGrupoComisionableAlternativo
                {
                    Empresa = empresa,
                    Producto = dto.Producto,
                    GrupoAlternativo = grupo,
                    Usuario = usuario,
                    FechaModificacion = DateTime.Now
                });
            }

            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            return Ok(gruposNuevos);
        }

        /// <summary>
        /// NestoAPI#421: marca o desmarca "exclusivo profesional" en la ficha del producto. El
        /// producto sigue viéndose en la tienda, pero sin precio ni botón de compra para quien no
        /// sea del grupo profesional.
        ///
        /// Es un dato propio de la ficha a propósito: antes se pretendía deducir de las categorías
        /// secundarias (patrones */EP*, APA/EXP, PEL/EXP) y la premisa era falsa — esos subgrupos
        /// son categorías navegables normales y sus productos SÍ se venden al público.
        /// </summary>
        [HttpPut]
        [Authorize]
        [Route("api/Productos/ExclusivoProfesional")]
        public async Task<IHttpActionResult> PutExclusivoProfesional([FromBody] ProductoExclusivoProfesionalDTO dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Producto))
            {
                return BadRequest("Hay que indicar el producto.");
            }

            string empresa = string.IsNullOrWhiteSpace(dto.Empresa)
                ? Constantes.Empresas.EMPRESA_POR_DEFECTO
                : dto.Empresa.Trim();
            string numero = dto.Producto.Trim();

            Producto producto = await db.Productos
                .FirstOrDefaultAsync(p => p.Empresa == empresa && p.Número == numero)
                .ConfigureAwait(false);

            if (producto == null)
            {
                return NotFound();
            }

            if (producto.ExclusivoProfesional == dto.ExclusivoProfesional)
            {
                return Ok(ADtoExclusivoProfesional(producto));   // no hay cambio: ni se toca la auditoría
            }

            producto.ExclusivoProfesional = dto.ExclusivoProfesional;
            producto.Usuario = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            producto.Fecha_Modificación = DateTime.Now;

            _ = await db.SaveChangesAsync().ConfigureAwait(false);

            // Hay que encolarlo a mano: el bloque de sincronización de trgProductosUpd no mira esta
            // columna y, además, se salta al usuario del API (NUEVAVISION\RDS2016$). Mismo patrón
            // que el mantenimiento de familias de #406.
            _ = await db.EncolarProductoSync(numero, "Mantenimiento exclusivo profesional").ConfigureAwait(false);

            return Ok(ADtoExclusivoProfesional(producto));
        }

        private static ProductoExclusivoProfesionalDTO ADtoExclusivoProfesional(Producto p)
        {
            return new ProductoExclusivoProfesionalDTO
            {
                Empresa = p.Empresa?.Trim(),
                Producto = p.Número?.Trim(),
                ExclusivoProfesional = p.ExclusivoProfesional
            };
        }

        [ResponseType(typeof(List<KitContienePerteneceModel>))]
        [Route("api/Productos/KitsProducto")]
        public async Task<IHttpActionResult> GetKitsProducto(string empresa, string producto)
        {
            var kits = await db.Kits
                .Where(k => k.Empresa == empresa && k.Número == producto)
                .Select(k => new KitContienePerteneceModel
                {
                    ContienePertenece = "Contiene",
                    ProductoId = k.NúmeroAsociado.Trim(),
                    Cantidad = k.Cantidad,
                    Nombre = k.Producto1.Nombre.Trim(),
                })
                .ToListAsync()
                .ConfigureAwait(false);
            var pertenece = await db.Kits
                .Where(k => k.Empresa == empresa && k.NúmeroAsociado == producto)
                .Select(k => new KitContienePerteneceModel
                {
                    ContienePertenece = "Pertenece",
                    ProductoId = k.Número.Trim(),
                    Cantidad = k.Cantidad,
                    Nombre = k.Producto.Nombre.Trim(),
                })
                .ToListAsync()
                .ConfigureAwait(false);
            kits.AddRange(pertenece);

            return Ok(kits);
        }

        [HttpPost]
        [ResponseType(typeof(Task<int>))]
        [Route("api/Productos/MontarKit")]
        public async Task<IHttpActionResult> PostMontarKit([FromBody] dynamic data)
        {
            // Verificar si las propiedades necesarias existen en el objeto dynamic
            if (data == null || data.empresa == null || data.almacen == null || data.producto == null || data.cantidad == null || data.usuario == null)
            {
                return BadRequest("Parámetros no válidos");
            }

            // Asignar los valores correctos
            string empresa = data.empresa;
            string almacen = data.almacen;
            string producto = data.producto;
            int cantidad = data.cantidad;
            string usuario = data.usuario;

            IUbicacionService ubicacionService = new UbicacionService();
            GestorKits gestorKits = new GestorKits(productoService, ubicacionService);
            try
            {
                int traspaso = await gestorKits.MontarKit(empresa, almacen, producto, cantidad, usuario);
                return Ok(traspaso);
            }
            catch (NestoBusinessException ex)
            {
                // Nesto#479: "no hay cantidad suficiente" es un motivo de negocio, no un 500:
                // 400 con el texto, que es lo que Nesto enseña al usuario (y no ensucia ELMAH).
                return BadRequest(ex.Message);
            }
        }

        /*
        // PUT: api/Productos/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutProducto(string id, Producto producto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (id != producto.Empresa)
            {
                return BadRequest();
            }

            db.Entry(producto).State = EntityState.Modified;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!ProductoExists(id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            return StatusCode(HttpStatusCode.NoContent);
        }

        // POST: api/Productos
        [ResponseType(typeof(Producto))]
        public async Task<IHttpActionResult> PostProducto(Producto producto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            db.Productos.Add(producto);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                if (ProductoExists(producto.Empresa))
                {
                    return Conflict();
                }
                else
                {
                    throw;
                }
            }

            return CreatedAtRoute("DefaultApi", new { id = producto.Empresa }, producto);
        }

        // DELETE: api/Productos/5
        [ResponseType(typeof(Producto))]
        public async Task<IHttpActionResult> DeleteProducto(string id)
        {
            Producto producto = await db.Productos.FindAsync(id);
            if (producto == null)
            {
                return NotFound();
            }

            db.Productos.Remove(producto);
            await db.SaveChangesAsync();

            return Ok(producto);
        }
        */



        // GET: api/Productos/5
        [ResponseType(typeof(ProductoDTO))]
        public async Task<IHttpActionResult> GetProducto(string codigoBarras)
        {
            if (codigoBarras == null)
            {
                throw new Exception("Código de barras no puede ser nulo");
            }

            codigoBarras = codigoBarras.Trim();
            // Etiquetas de inmovilizado (25/11/26): «I/1823» no es un producto (y nunca el 1823). 404 con Codigo ES_INMOVILIZADO y el
            // motivo: un 409 aquí lleva la LISTA de candidatos y la app de clientes y Ariadna la deserializan como lista.
            Infraestructure.Inmovilizados.EsInmovilizadoDTO inmovilizado = await Infraestructure.Inmovilizados.ReglasInmovilizados
                .Reconocer(Inmovilizados, Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoBarras).ConfigureAwait(false);
            if (inmovilizado != null)
            {
                return Content(HttpStatusCode.NotFound, inmovilizado);
            }
            List<Producto> coincidencias = await BuscarPorCodigoBarras(Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoBarras, incluirNumero: true).ConfigureAwait(false);
            if (coincidencias.Count == 0)
            {
                return NotFound();
            }
            coincidencias = CoincidenciasAConsiderarLector(coincidencias);
            if (coincidencias.Count > 1)
            {
                // Código de barras compartido por varios productos: devolvemos la lista (409).
                return Content(HttpStatusCode.Conflict, await ListarDuplicadosCodigoBarras(coincidencias).ConfigureAwait(false));
            }

            Producto producto = coincidencias[0];
            IHttpActionResult actionResult = await GetProducto(producto.Empresa, producto.Número, true);

            return actionResult;
        }

        private Infraestructure.Inmovilizados.IRepositorioInmovilizados inmovilizados;

        /// <summary>Etiquetas de inmovilizado: de dónde se leen al reconocer «I/1823» (los tests lo sustituyen).</summary>
        internal Infraestructure.Inmovilizados.IRepositorioInmovilizados Inmovilizados
        {
            get => inmovilizados ?? (inmovilizados = new Infraestructure.Inmovilizados.RepositorioInmovilizadosEf());
            set => inmovilizados = value;
        }

        /// <summary>
        /// LA REGLA (pura) del lector de la app de clientes (registros de IIS 25/11/26: 8436538394380 en el 44967
        /// anulado y el 45931 vivo): con varias coincidencias, las anuladas (Estado &lt; 0 o null) no cuentan si queda
        /// alguna viva; con una sola viva, esa; con varias vivas, solo las vivas (409); todas anuladas, todas (409 como
        /// antes). Solo para <c>GetProducto(codigoBarras)</c>: los flujos de almacén siguen preguntando siempre.
        /// </summary>
        internal static List<Producto> CoincidenciasAConsiderarLector(List<Producto> coincidencias)
        {
            if (coincidencias == null || coincidencias.Count <= 1)
            {
                return coincidencias;
            }
            List<Producto> vivas = coincidencias.Where(p => p.Estado >= 0).ToList();
            return vivas.Count > 0 ? vivas : coincidencias;
        }

        /// <summary>
        /// NestoAPI#605: los productos con ese código, en la ficha (el principal) o en ProductosCodigosBarras (cualquier
        /// código activo). Si salen varios y solo uno lo tiene de principal (o es su número), ese: primero el principal.
        /// Si no, todos (el llamante devuelve 409 con la lista para que se elija).
        /// </summary>
        internal async Task<List<Producto>> BuscarPorCodigoBarras(string empresa, string codigo, bool incluirNumero)
        {
            // NestoAPI#674: por código de barras solo casa un GTIN válido; la referencia (incluirNumero) se sigue buscando tal cual
            bool esGtin = Infraestructure.Productos.ValidadorGtin.EsCodigoValido(codigo);
            if (!esGtin && !incluirNumero)
            {
                return new List<Producto>();
            }
            List<Producto> coincidencias = await db.Productos
                .Where(p => p.Empresa == empresa && ((esGtin && p.CodBarras == codigo) || (incluirNumero && p.Número.Trim() == codigo)))
                .ToListAsync().ConfigureAwait(false);
            if (esGtin && codigo.Length <= Infraestructure.Productos.ServicioCodigosBarras.LONGITUD_MAXIMA && db.ProductosCodigosBarras != null)
            {
                List<string> alternativos = (await db.ProductosCodigosBarras
                        .Where(c => c.Empresa == empresa && c.Codigo == codigo && c.Activo)
                        .Select(c => c.Producto)
                        .ToListAsync().ConfigureAwait(false))
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim())
                    .Where(p => !coincidencias.Any(c => string.Equals(c.Número?.Trim(), p, StringComparison.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (alternativos.Count > 0)
                {
                    coincidencias.AddRange(await db.Productos
                        .Where(p => p.Empresa == empresa && alternativos.Contains(p.Número) && p.Estado >= 0)
                        .ToListAsync().ConfigureAwait(false));
                }
            }
            if (coincidencias.Count > 1)
            {
                List<Producto> principales = coincidencias
                    .Where(p => string.Equals(p.CodBarras?.Trim(), codigo, StringComparison.OrdinalIgnoreCase)
                        || (incluirNumero && string.Equals(p.Número?.Trim(), codigo, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (principales.Count == 1)
                {
                    return principales;
                }
            }
            return coincidencias;
        }

        /// <summary>NestoAPI#681: con la referencia del proveedor principal de cada uno (una consulta para todos).</summary>
        private async Task<List<ProductoCodigoBarrasDuplicadoDTO>> ListarDuplicadosCodigoBarras(IEnumerable<Producto> productos)
        {
            List<Producto> lista = productos.ToList();
            string empresa = lista.Select(p => p.Empresa).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e)) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            Dictionary<string, string> referencias = await ProductoDTO.LeerReferenciasProveedor(db, empresa, lista.Select(p => p.Número)).ConfigureAwait(false);
            return lista
                .Select(p => new ProductoCodigoBarrasDuplicadoDTO
                {
                    producto = p.Número?.Trim(),
                    nombre = p.Nombre?.Trim(),
                    referenciaProveedor = p.Número != null && referencias.TryGetValue(p.Número.Trim(), out string referencia) ? referencia : null
                })
                .ToList();
        }

        /// <summary>
        /// Encola en Nesto_sync una lista concreta de productos para que el job los vuelva a publicar
        /// (tienda y Odoo). Lo pidió el equipo de Odoo (odoo-custom-addons#23, punto 5) para los 263
        /// atascados en su cola de fallidos; hasta ahora se hacía con un INSERT a mano. No publica nada
        /// aquí: cada producto pasa por la puerta de publicación cuando el job lo procese. Devuelve
        /// cuántos ha encolado (los que ya estaban pendientes no se repiten).
        /// POST: api/Productos/Republicar  body: ["45129","44605",...]
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Productos/Republicar")]
        [ResponseType(typeof(int))]
        public async Task<IHttpActionResult> PostRepublicar([FromBody] List<string> productos)
        {
            List<string> limpios = (productos ?? new List<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct()
                .ToList();
            if (!limpios.Any())
            {
                return BadRequest("Hay que indicar al menos un producto.");
            }
            if (limpios.Count > 2000)
            {
                return BadRequest("Como mucho 2.000 productos por llamada.");
            }
            string usuario = $"Republicar ({User?.Identity?.Name ?? "API"})";
            // Sincronización sin repetidos (09/12/26): Republicar FUERZA el envío (lo usa Odoo para vaciar su cola de fallidos): se marca
            // ANTES de encolar, para que la pasada que lo coja ya lo vea. Si no se puede marcar, se encola igual (con la huella en sombra
            // sale igual; encendida, sale si ha cambiado o por la red de seguridad).
            await MarcarForzar(limpios).ConfigureAwait(false);
            int encolados = await db.EncolarProductosSync(limpios, usuario).ConfigureAwait(false);
            return Ok(encolados);
        }

        /// <summary>
        /// NestoAPI#738 (sugerencia 793, Manuel): los estados que se pueden poner (tabla EstadosProducto), para el desplegable
        /// de la ficha y de la ventana de cambio masivo.
        /// GET: api/Productos/Estados?empresa=1
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Productos/Estados")]
        [ResponseType(typeof(List<EstadoProductoDTO>))]
        public async Task<IHttpActionResult> GetEstadosProducto(string empresa = null)
        {
            return Ok(await ServicioEstado.Estados(empresa).ConfigureAwait(false));
        }

        /// <summary>
        /// NestoAPI#738: vista previa del cambio de estado (masivo o de un solo producto, con una lista de uno): estado actual →
        /// nuevo, stock por almacén, pendiente de recibir, pedidos pendientes, controles de stock y los sugeridos al volver a
        /// Disponible. No cambia nada; la puede pedir cualquiera (<c>PuedeCambiar</c> dice si puede aplicarla).
        /// POST: api/Productos/Estado/VistaPrevia
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Productos/Estado/VistaPrevia")]
        [ResponseType(typeof(VistaPreviaEstadoProductosDTO))]
        public async Task<IHttpActionResult> PostEstadoVistaPrevia([FromBody] VistaPreviaEstadoProductosPeticion peticion)
        {
            try
            {
                return Ok(await ServicioEstado.VistaPrevia(peticion, ReglasEstadoProducto.PuedeCambiar(User)).ConfigureAwait(false));
            }
            catch (PeticionEstadoProductosNoValidaException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        /// <summary>
        /// NestoAPI#738: cambia el estado de los productos (solo Compras y Dirección). Los que salen de Disponible con controles
        /// de stock se omiten salvo que venga <c>QuitarControlesStock</c> (la pantalla pregunta una vez por lote y repite con
        /// true); los que vuelven a Disponible reciben los controles de stock sugeridos. Todo en una transacción.
        /// POST: api/Productos/Estado
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Productos/Estado")]
        [ResponseType(typeof(ResultadoCambioEstadoProductosDTO))]
        public async Task<IHttpActionResult> PostEstado([FromBody] CambioEstadoProductosPeticion peticion)
        {
            if (!ReglasEstadoProducto.PuedeCambiar(User))
            {
                return Content(HttpStatusCode.Forbidden, ReglasEstadoProducto.MENSAJE_SIN_PERMISO);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, peticion?.Usuario);
            try
            {
                return Ok(await ServicioEstado.Cambiar(peticion, usuario).ConfigureAwait(false));
            }
            catch (PeticionEstadoProductosNoValidaException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (System.Data.Entity.Infrastructure.DbUpdateException ex)
            {
                Exception interna = ex;
                while (interna.InnerException != null)
                {
                    interna = interna.InnerException;
                }
                ElmahHelper.Log(ex);
                return Content(HttpStatusCode.InternalServerError, $"No se ha cambiado el estado de ningún producto: {interna.Message}");
            }
        }

        /// <summary>
        /// Endpoint para sincronizar productos pendientes desde la tabla nesto_sync
        /// GET: api/Productos/Sync
        /// </summary>
        [HttpGet]
        [Route("api/Productos/Sync")]
        [ResponseType(typeof(bool))]
        public async Task<IHttpActionResult> GetProductosSync()
        {
            // Sincronización sin repetidos (09/12/26): el mismo candado que el job «sincronizar-productos»; si está en marcha, 409 y nada.
            bool resultado = false;
            bool corrio = await SincronizacionJobsService.IntentarConCandadoDeProductos(async () =>
            {
                resultado = await PasadaSync().ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (!corrio)
            {
                return Content(HttpStatusCode.Conflict, MENSAJE_SYNC_EN_MARCHA);
            }
            return Ok(resultado);
        }

        internal const string MENSAJE_SYNC_EN_MARCHA = "La pasada de sincronización de productos ya está en marcha (job sincronizar-productos): los pendientes los publica ella.";

        private async Task MarcarForzar(List<string> productos)
        {
            if (_productosPublicados == null)
            {
                return;
            }
            try
            {
                if (_productosPublicados.HayTablas())
                {
                    _ = await _productosPublicados.MarcarForzar(Constantes.Empresas.EMPRESA_POR_DEFECTO, productos).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                PublicadorProductosTienda.LogConFreno(new Exception($"[Huella de productos] Republicar: no se han podido marcar para forzar {productos.Count} productos: {ex.Message}", ex));
            }
        }

        private async Task<bool> PasadaSync()
        {
            bool resultado = await _gestorSincronizacion.ProcesarTabla(
                tabla: "Productos",
                obtenerEntidades: async (registro) =>
                {
                    // Buscar el producto en la base de datos
                    Producto producto = await db.Productos
                        .Include(p => p.Kits)
                        .Include(p => p.Familia1)
                        .Include(p => p.SubGruposProducto)
                        .SingleOrDefaultAsync(p => p.Número == registro.ModificadoId && p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO);

                    if (producto == null)
                    {
                        return new List<ProductoDTO>();
                    }

                    // NestoAPI#432: la puerta de publicación (con la comprobación de referencia
                    // reservada dentro). Si no pasa, el registro se da por procesado.
                    ResultadoPuertaPublicacion puerta = await PuertaPublicacionTienda
                        .ConstruirParaPublicarSiPasa(producto, db, productoService).ConfigureAwait(false);
                    if (!puerta.Publicable)
                    {
                        Console.WriteLine($"⛔ Producto {registro.ModificadoId} no publicable: {puerta.Motivo}");
                        return new List<ProductoDTO>();
                    }

                    return new List<ProductoDTO> { puerta.Dto };
                },
                publicarEntidad: async (productoDTO, usuario) =>
                {
                    await _gestorProductos.PublicarProductoSincronizar(productoDTO, "Nesto viejo", usuario);
                }
            );

            if (_gestorProductos is PublicadorProductosTienda publicador)
            {
                await publicador.Volcar().ConfigureAwait(false);
            }
            return resultado;
        }

        /// <summary>
        /// GET: api/Productos/Publicar/17404
        /// Publica inmediatamente un producto en Google Pub/Sub (para pruebas rápidas)
        /// </summary>
        [HttpGet]
        [Route("api/Productos/Publicar/{id}")]
        [ResponseType(typeof(ProductoDTO))]
        public async Task<IHttpActionResult> GetProductoPublicar(string id)
        {
            try
            {
                // Buscar el producto en la base de datos
                Producto producto = await db.Productos
                    .Include(p => p.Kits)
                    .Include(p => p.Familia1)
                    .Include(p => p.SubGruposProducto)
                    .SingleOrDefaultAsync(p => p.Número == id && p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO);

                if (producto == null)
                {
                    return NotFound();
                }

                // NestoAPI#432: la publicación manual también pasa por la puerta. Si el producto
                // no debe estar en la tienda, aquí se cuenta el motivo en vez de publicarlo.
                ResultadoPuertaPublicacion resultado = await PuertaPublicacionTienda
                    .ConstruirParaPublicarSiPasa(producto, db, productoService).ConfigureAwait(false);
                if (!resultado.Publicable)
                {
                    return BadRequest($"El producto {id} no es publicable: {resultado.Motivo}");
                }

                // Publicar en Google Pub/Sub
                // A demanda: se manda sí o sí (y se actualiza la huella).
                await _gestorProductos.PublicarForzado(resultado.Dto, "Test manual", "PRUEBA");

                return Ok(resultado.Dto);
            }
            catch (Exception ex)
            {
                return BadRequest($"Error al publicar producto: {ex.Message}");
            }
        }

        /// <summary>
        /// POST: api/Productos/PublicarTodos
        /// Publica en Google Pub/Sub todos los productos con stock positivo (actualización inicial masiva).
        /// Construye el DTO completo de cada producto (UrlFoto, UrlEnlace, PrecioPublicoFinal, stocks, kits).
        /// Procesa por lotes de 50 con pausa de 5 segundos entre lotes para no saturar el servidor.
        /// </summary>
        [HttpPost]
        [Route("api/Productos/PublicarTodos")]
        public async Task<IHttpActionResult> PostPublicarProductosConStock()
        {
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            string empresaEspejo = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;

            // 1. Obtener los números de producto con stock positivo
            var productosConStockIds = await db.ExtractosProducto
                .Where(e => e.Empresa == empresa || e.Empresa == empresaEspejo)
                .GroupBy(e => e.Número)
                .Where(g => g.Sum(e => (int)e.Cantidad) > 0)
                .Select(g => g.Key)
                .ToListAsync()
                .ConfigureAwait(false);

            // 2. Cargar los productos con sus relaciones
            var productos = await db.Productos
                .Include(p => p.Kits)
                .Include(p => p.Familia1)
                .Include(p => p.SubGruposProducto)
                .Where(p => p.Empresa == empresa && productosConStockIds.Contains(p.Número) && !p.Ficticio)
                .ToListAsync()
                .ConfigureAwait(false);

            // 3. Publicar por lotes
            bool todosOK = true;
            int batchSize = 50;
            int totalProductos = productos.Count;
            int delayMs = 5000;
            string usuario = User?.Identity?.Name;

            for (int i = 0; i < totalProductos; i += batchSize)
            {
                List<Producto> lote = productos.Skip(i).Take(batchSize).ToList();

                foreach (Producto producto in lote)
                {
                    try
                    {
                        string productoId = producto.Número?.Trim();

                        // NestoAPI#432: la carga masiva también pasa por la puerta.
                        ResultadoPuertaPublicacion resultado = await PuertaPublicacionTienda
                            .ConstruirParaPublicarSiPasa(producto, db, productoService).ConfigureAwait(false);
                        if (!resultado.Publicable)
                        {
                            Console.WriteLine($"⛔ Producto {productoId} no publicable: {resultado.Motivo}");
                            continue;
                        }

                        // Carga masiva a demanda: forzada (y actualiza la huella).
                        await _gestorProductos.PublicarForzado(resultado.Dto, "PublicarTodos", usuario);
                    }
                    catch
                    {
                        todosOK = false;
                    }
                }

                // Esperar antes de procesar el siguiente lote (si no es el último)
                if (i + batchSize < totalProductos)
                {
                    await Task.Delay(delayMs);
                }
            }

            return Ok(todosOK);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool ProductoExists(string id)
        {
            return db.Productos.Count(e => e.Empresa == id) > 0;
        }
    }
}