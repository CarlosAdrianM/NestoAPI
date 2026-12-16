using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Infraestructure
{
    public class ServicioPrecios : IServicioPrecios, IServicioPreciosConDiaVigencia
    {
        // Feria online 12-16/11/26: el día contra el que se mira la vigencia de lo que AUTORIZA un pedido
        // (DescuentosProducto, OfertasPermitidas, combinadas, escalonadas y regalos por importe).
        // null = hoy (lo de siempre). Solo lo fija ParaDia, que usa GestorPrecios.EsPedidoValido con los
        // pedidos de la tienda online (VigenciaPedidoTienda). Es de la instancia, no estático: cada
        // validación lleva el suyo y no hay estado compartido entre hilos.
        private readonly DateTime? _diaVigencia;
        // Black Friday 2026 (Carlos 18/11/26): días de margen por el FINAL de la vigencia (solo pedidos de la tienda online,
        // VigenciaPedidoTienda.DIAS_MARGEN_TIENDA). 0 = la regla de siempre.
        private readonly int _diasMargenFin;

        public ServicioPrecios()
        {
        }

        public ServicioPrecios(DateTime diaVigencia) : this(diaVigencia, 0)
        {
        }

        public ServicioPrecios(DateTime diaVigencia, int diasMargenFin)
        {
            _diaVigencia = diaVigencia.Date;
            _diasMargenFin = diasMargenFin > 0 ? diasMargenFin : 0;
        }

        /// <summary>El día de vigencia de esta instancia (null = hoy).</summary>
        public DateTime? DiaVigencia => _diaVigencia;

        /// <summary>Días de margen por el final de la vigencia (0 = ninguno).</summary>
        public int DiasMargenFin => _diasMargenFin;

        private DateTime Dia => _diaVigencia ?? DateTime.Today;

        public IServicioPrecios ParaDia(DateTime dia) => new ServicioPrecios(dia);

        public IServicioPrecios ParaDia(DateTime dia, int diasMargenFin) => new ServicioPrecios(dia, diasMargenFin);

        /// <summary>
        /// NestoAPI#501: familias que impiden vender esta. Solo las filas activas (Estado >= 0).
        /// </summary>
        public List<FamiliaIncompatibilidad> BuscarIncompatibilidadesFamilia(string familia)
        {
            if (string.IsNullOrWhiteSpace(familia))
            {
                return new List<FamiliaIncompatibilidad>();
            }

            string familiaBuscada = familia.Trim();
            using (NVEntities db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return db.FamiliasIncompatibles
                    .Where(f => f.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                             && f.Familia == familiaBuscada
                             && f.Estado >= 0)
                    .ToList();
            }
        }

        /// <summary>
        /// NestoAPI#501: la compra mas reciente de esa familia dentro de la ventana, o null.
        ///
        /// <para>La fecha de una linea es la del albaran cuando ya se ha servido y, si no, la de
        /// entrega prevista: asi un pedido pendiente cuenta desde que se mete, que es justo lo que
        /// se quiere (bloquea todo menos los presupuestos, Estado = -3).</para>
        /// </summary>
        public DateTime? UltimaCompraDeFamilia(string cliente, string familia, int meses)
        {
            if (string.IsNullOrWhiteSpace(cliente) || string.IsNullOrWhiteSpace(familia))
            {
                return null;
            }

            string clienteBuscado = cliente.Trim();
            string familiaBuscada = familia.Trim();
            DateTime? desde = meses > 0 ? DateTime.Today.AddMonths(-meses) : (DateTime?)null;

            using (NVEntities db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;

                IQueryable<LinPedidoVta> lineas = db.LinPedidoVtas
                    .Where(l => l.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                             && l.Nº_Cliente == clienteBuscado
                             && l.Familia == familiaBuscada
                             && l.Estado > Constantes.EstadosLineaVenta.PRESUPUESTO
                             && l.Cantidad > 0);

                if (desde.HasValue)
                {
                    lineas = lineas.Where(l => (l.Fecha_Albarán ?? l.Fecha_Entrega) >= desde.Value);
                }

                return lineas
                    .Select(l => (DateTime?)(l.Fecha_Albarán ?? l.Fecha_Entrega))
                    .OrderByDescending(f => f)
                    .FirstOrDefault();
            }
        }

        public Producto BuscarProducto(string producto)
        {
            using (NVEntities db = new NVEntities())
            {
                if (producto == null || producto.Trim() == "")
                {
                    return null;
                }
                
                return db.Productos.Single(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Número == producto.Trim());
            }
        }

        public List<OfertaPermitida> BuscarOfertasPermitidas(string numeroProducto)
        {
            using (NVEntities db = new NVEntities())
            {
                if (numeroProducto == null || numeroProducto.Trim() == "")
                {
                    return null;
                }

                Producto producto = db.Productos.SingleOrDefault(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Número == numeroProducto);

                if (producto == null)
                {
                    return null;
                }

                // El filtro de vigencia va DESPUÉS del ToList, en memoria, y es a propósito: EF6 no
                // sabe traducir el acceso a una propiedad de interfaz dentro de un árbol de
                // expresión, así que meterlo en el Where obligaría a duplicar la regla en vez de
                // reutilizar la de las campañas. Son unas 120 filas en toda la tabla: traerlas y
                // filtrarlas aquí no cuesta nada.
                //
                // Este es el ÚNICO punto de lectura de OfertasPermitidas, así que filtrando aquí
                // lo respetan de una vez los dos validadores que la consultan
                // (ValidadorOfertasPermitidas y ValidadorDescuentosPermitidos): una oferta con la
                // fecha pasada deja de autorizar el pedido, que es justo para lo que se le pone
                // fecha de fin.
                // NestoAPI#564: una regla con subgrupo solo aplica a los productos de ese subgrupo (Genéricos + DES).
                string subGrupo = producto.SubGrupo?.Trim();
                return db.OfertasPermitidas
                    .Where(o => o.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && (o.Número == numeroProducto.Trim() || o.Familia == producto.Familia))
                    .ToList()
                    .Where(o => Vigencia.EsVigente(o, Dia, _diasMargenFin))
                    .Where(o => string.IsNullOrWhiteSpace(o.SubGrupo) || string.Equals(o.SubGrupo.Trim(), subGrupo, System.StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        /// <summary>
        /// Ofertas para profesionales (Carlos 16/12/26): la regla única <see cref="Clientes.ReglaPublicoFinal"/> con el estado de la ficha
        /// (empresa por defecto; sin contacto, la principal). El 10458 no se lee. Nunca lanza: si falla, false (profesional, como hoy) y a ELMAH.
        /// </summary>
        public bool EsPublicoFinal(string cliente, string contacto)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return false;
            }
            if (Clientes.ReglaPublicoFinal.EsElClienteDeMostrador(cliente))
            {
                return true;
            }
            try
            {
                string numero = cliente.Trim();
                string deContacto = contacto?.Trim();
                using (NVEntities db = new NVEntities())
                {
                    short? estado = db.Clientes
                        .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Nº_Cliente == numero
                            && (string.IsNullOrEmpty(deContacto) ? c.ClientePrincipal : c.Contacto == deContacto))
                        .Select(c => c.Estado)
                        .FirstOrDefault();
                    return Clientes.ReglaPublicoFinal.EsPublicoFinal(numero, estado);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Ofertas solo para profesionales] No se ha podido leer el estado del cliente {cliente?.Trim()}/{contacto?.Trim()}: " +
                    "se trata como profesional. " + ex.Message, ex));
                return false;
            }
        }

        public List<DescuentosProducto> BuscarDescuentosPermitidos(string numeroProducto, string numeroCliente, string contactoCliente)
        {
            using (NVEntities db = new NVEntities())
            {
                if (numeroProducto == null || numeroProducto.Trim() == "")
                {
                    return null;
                }

                Producto producto = db.Productos.SingleOrDefault(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Número == numeroProducto);

                if (producto == null)
                {
                    return null;
                }

                // Issue #423: un descuento caducado ya no autoriza nada. Sin este filtro, la campaña
                // seguiría dando por bueno en el pedido un descuento que el motor de precios ya no
                // calcula, que es la peor de las dos incoherencias posibles.
                List<DescuentosProducto> filas = Vigencia.Vigentes(db.DescuentosProductoes, Dia, _diasMargenFin).Where(d => d.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO &&
                    d.NºProveedor == null &&
                    (d.Nº_Producto == numeroProducto.Trim() || d.Familia == producto.Familia || d.GrupoProducto == producto.Grupo || (d.Familia == producto.Familia && producto.Nombre.StartsWith(d.FiltroProducto))))
                    .Where(FiltroClienteContacto(numeroCliente, contactoCliente))
                    .ToList();

                // Carlos 25/11/26: la consulta de arriba es AMPLIA (cualquier fila de la familia o del grupo). Con el interruptor
                // Validacion.DescuentosCriteriosEstrictos encendido (sin fila o «1»), solo autorizan las filas de los niveles que aplica
                // el motor (ReglaFilaAutorizaProducto). Las categorías secundarias del producto solo se leen si hay alguna fila con subgrupo
                // (las del Outlet de su familia); todas sus filas ya vienen en la consulta amplia porque llevan la familia.
                if (!ValidadoresPedido.InterruptorDescuentosCriteriosEstrictos.Activo)
                {
                    return filas;
                }
                List<CategoriaProducto> secundarias = new List<CategoriaProducto>();
                if (filas.Any(f => !string.IsNullOrWhiteSpace(f.SubGrupoProducto)))
                {
                    secundarias = GestorPrecios.CategoriasDelProducto(db, producto);
                }
                return ValidadoresPedido.ReglaFilaAutorizaProducto.Filtrar(filas, producto, secundarias, numeroCliente);
            }
        }

        // Issue #278: una fila GLOBAL (Nº_Cliente == null) se aplica a todos los clientes
        // independientemente del Contacto, igual que hace el cálculo del precio
        // (GestorPrecios.calcularDescuentoProducto, que en las filas globales ignora el Contacto).
        // El filtro anterior exigía Nº_Cliente == numeroCliente cuando el Contacto no era null, así
        // que una fila global con un Contacto espurio (dato mal introducido, p. ej. Contacto='0' con
        // Nº_Cliente NULL) se usaba para CALCULAR el precio pero se descartaba al VALIDARLo → un pedido
        // correcto se denegaba con "No se encuentra autorizado el descuento". Se extrae a un método para
        // poder testearlo en memoria (la consulta real instancia NVEntities y no es unit-testable).
        internal static System.Linq.Expressions.Expression<Func<DescuentosProducto, bool>> FiltroClienteContacto(string numeroCliente, string contactoCliente)
        {
            return d =>
                (d.Nº_Cliente == null || d.Nº_Cliente == numeroCliente) &&
                (d.Nº_Cliente == null || d.Contacto == null || d.Contacto == contactoCliente);
        }

        public List<OfertaCombinada> BuscarOfertasCombinadas(string numeroProducto)
        {
            //TODO: comprobar con el SQL Profiler que hace lo que queremos
            using (NVEntities db = new NVEntities())
            {
                // Issue #282: además de las ofertas que llevan el producto concreto en el detalle,
                // hay que traer las que lo casan por FILTRO (fila con Producto NULL + Familia y/o
                // prefijo de nombre). Las candidatas con filtro se traen a memoria (las ofertas
                // activas son pocas) y se casan contra la familia/nombre del producto.
                DateTime dia = Dia;
                DateTime finMinimo = Vigencia.FinMinimo(dia, _diasMargenFin);
                List<OfertaCombinada> listaOfertas = db.OfertasCombinadas.Include("OfertasCombinadasDetalles")
                    .Where(o =>
                        o.OfertasCombinadasDetalles.Any(d => d.Producto == numeroProducto || d.Producto == null) &&
                        (o.FechaHasta == null || o.FechaHasta >= finMinimo) &&
                        (o.FechaDesde == null || o.FechaDesde <= dia)
                    ).ToList();

                if (!listaOfertas.Any(o => o.OfertasCombinadasDetalles.Any(d => d.Producto == null)))
                {
                    return listaOfertas;
                }

                Producto producto = db.Productos.SingleOrDefault(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Número == numeroProducto.Trim());

                return listaOfertas.Where(o => o.OfertasCombinadasDetalles.Any(d =>
                    (d.Producto != null && d.Producto.Trim() == numeroProducto.Trim())
                    || DetalleFiltroCasaConProducto(d, producto)
                )).ToList();
            }

        }

        // Issue #282: ¿la fila de filtro (Producto NULL) casa con este producto? Mismo matching que
        // FiltrarLineas: familia igual (si la fila la exige) y nombre que empiece por el prefijo.
        // Issue #289: y ademas grupo/subgrupo iguales, si la fila los exige.
        internal static bool DetalleFiltroCasaConProducto(OfertaCombinadaDetalle detalle, Producto producto)
        {
            if (detalle.Producto != null || producto == null)
            {
                return false;
            }
            bool familiaOk = detalle.Familia == null
                || (producto.Familia != null && producto.Familia.Trim().Equals(detalle.Familia.Trim(), StringComparison.OrdinalIgnoreCase));
            bool filtroOk = detalle.FiltroProducto == null
                || (producto.Nombre != null && producto.Nombre.StartsWith(detalle.FiltroProducto, StringComparison.OrdinalIgnoreCase));
            bool grupoOk = detalle.Grupo == null
                || (producto.Grupo != null && producto.Grupo.Trim().Equals(detalle.Grupo.Trim(), StringComparison.OrdinalIgnoreCase));
            bool subgrupoOk = detalle.Subgrupo == null
                || (producto.SubGrupo != null && producto.SubGrupo.Trim().Equals(detalle.Subgrupo.Trim(), StringComparison.OrdinalIgnoreCase));
            return familiaOk && filtroOk && grupoOk && subgrupoOk;
        }

        public List<OfertaEscalonada> BuscarOfertasEscalonadas(string numeroProducto)
        {
            DateTime dia = Dia;
            DateTime finMinimo = Vigencia.FinMinimo(dia, _diasMargenFin);
            using (NVEntities db = new NVEntities())
            {
                return db.OfertasEscalonadas
                    .Include("OfertasEscalonadasProductos")
                    .Include("OfertasEscalonadasTramos")
                    .Where(o =>
                        o.OfertasEscalonadasProductos.Any(p => p.Producto == numeroProducto) &&
                        (o.FechaHasta == null || o.FechaHasta >= finMinimo) &&
                        (o.FechaDesde == null || o.FechaDesde <= dia)
                    ).ToList();
            }
        }

        public decimal CalcularImporteGrupo(PedidoVentaDTO pedido, string grupo, string subGrupo)
        {
            using (NVEntities db = new NVEntities())
            {
                var listaProductosPedido = pedido.Lineas.Select(l => l.Producto);
                var importeGrupo = db.Productos.Where(p=>listaProductosPedido.Contains(p.Número))
                    .AsEnumerable()
                    .Join(pedido.Lineas,
                        prod => prod.Número?.Trim(),
                        lin => lin.Producto?.Trim(),
                        (prod, lin) => new { Producto = prod, LineaPedidoVentaDTO = lin})
                    .Where(r => r.Producto.Empresa?.Trim() == pedido.empresa
                        && r.Producto.Número?.Trim() == r.LineaPedidoVentaDTO.Producto
                        && r.Producto.Grupo == grupo
                        && r.Producto.SubGrupo == subGrupo
                        && (r.LineaPedidoVentaDTO.BaseImponible == 0 || r.LineaPedidoVentaDTO.BaseImponible != r.Producto.PVP * r.LineaPedidoVentaDTO.Cantidad)
                    );

                return (decimal)importeGrupo.Sum(r => r.Producto.PVP * r.LineaPedidoVentaDTO.Cantidad);
            }
        }

        public List<LineaPedidoVentaDTO> FiltrarLineas(PedidoVentaDTO pedido, string filtroProducto, string familia)
        {
            return FiltrarLineas(pedido, filtroProducto, familia, null, null);
        }

        // Issue #289: los criterios informados (prefijo del nombre, familia, grupo, subgrupo) se
        // combinan en AND; los que van a null no filtran, con lo que la sobrecarga corta se
        // comporta exactamente igual que antes.
        public List<LineaPedidoVentaDTO> FiltrarLineas(PedidoVentaDTO pedido, string filtroProducto, string familia, string grupo, string subgrupo)
        {
            using (NVEntities db = new NVEntities())
            {
                var listaProductosPedido = pedido.Lineas.Select(l => l.Producto);
                var consultaFiltrados = db.Productos.Where(p =>
                    p.Empresa == pedido.empresa
                    && listaProductosPedido.Contains(p.Número)
                    && p.Nombre.StartsWith(filtroProducto)
                );
                if (familia != null)
                {
                    consultaFiltrados = consultaFiltrados.Where(p => p.Familia == familia);
                }
                if (grupo != null)
                {
                    consultaFiltrados = consultaFiltrados.Where(p => p.Grupo == grupo);
                }
                if (subgrupo != null)
                {
                    consultaFiltrados = consultaFiltrados.Where(p => p.SubGrupo == subgrupo);
                }
                // NestoAPI#517: se materializa UNA vez. Antes el IQueryable se evaluaba dentro del Where en
                // memoria: una consulta a Productos por cada línea del pedido. Se compara como SQL Server
                // (sin el relleno del char y sin distinguir mayúsculas).
                var productosFiltrados = new HashSet<string>(
                    consultaFiltrados.Select(p => p.Número).ToList().Select(n => n.Trim()),
                    StringComparer.OrdinalIgnoreCase);

                var lineas = pedido.Lineas.Where(l => l.Producto != null && productosFiltrados.Contains(l.Producto.Trim())).ToList();
                return lineas;
            }
        }

        public List<RegaloImportePedido> BuscarRegaloPorImportePedido(string numeroProducto)
        {
            using (NVEntities db = new NVEntities())
            {
                if (_diaVigencia.HasValue)
                {
                    // Con el día del pedido se compara por DÍA (inclusive), no por instante.
                    DateTime dia = _diaVigencia.Value;
                    DateTime diaSiguiente = dia.AddDays(1);
                    DateTime finMinimo = Vigencia.FinMinimo(dia, _diasMargenFin);
                    return db.RegalosImportePedido.Where(
                        r => r.Producto == numeroProducto && (r.FechaInicio == null || r.FechaInicio < diaSiguiente) &&
                        (r.FechaFin == null || r.FechaFin >= finMinimo)
                    ).ToList();
                }
                return db.RegalosImportePedido.Where(
                    r => r.Producto == numeroProducto && (r.FechaInicio == null || r.FechaInicio < DateTime.Now) &&
                    (r.FechaFin == null || r.FechaFin > DateTime.Now)
                ).ToList();
            }
        }

        /// <summary>
        /// NestoAPI#457 (corte 2): los regalos por importe de pedido vigentes (mismas fechas que
        /// BuscarRegaloPorImportePedido, sin filtrar por producto). Son pocas filas.
        /// </summary>
        public List<RegaloImportePedido> BuscarRegalosPorImportePedidoVigentes()
        {
            using (NVEntities db = new NVEntities())
            {
                if (_diaVigencia.HasValue)
                {
                    DateTime dia = _diaVigencia.Value;
                    DateTime diaSiguiente = dia.AddDays(1);
                    DateTime finMinimo = Vigencia.FinMinimo(dia, _diasMargenFin);
                    return db.RegalosImportePedido.Where(
                        r => (r.FechaInicio == null || r.FechaInicio < diaSiguiente) &&
                        (r.FechaFin == null || r.FechaFin >= finMinimo)
                    ).ToList();
                }
                return db.RegalosImportePedido.Where(
                    r => (r.FechaInicio == null || r.FechaInicio < DateTime.Now) &&
                    (r.FechaFin == null || r.FechaFin > DateTime.Now)
                ).ToList();
            }
        }

        /// <summary>
        /// Stock que se puede regalar de un producto: el de <paramref name="almacen"/>, o el de todas
        /// las sedes si es null. Issue #117 (Ganavisiones) y NestoAPI#529 (regalos).
        ///
        /// <para>NestoAPI#528: antes era siempre el total de las sedes y sumaba los pedidos de compra
        /// enviados. Así se aceptaron 5 regalos del 40144 en ALG con 3 en ALG (y 2 repartidos en las
        /// tiendas), y un regalo contaba con mercancía que aún no ha llegado. Ahora los pedidos de
        /// compra no cuentan; las reposiciones en curso sí (la mercancía ya salió de la otra sede y
        /// solo suma en el almacén de destino).</para>
        /// </summary>
        public int BuscarStockDisponibleParaRegalar(string numeroProducto, string almacen)
        {
            if (string.IsNullOrWhiteSpace(numeroProducto))
            {
                return 0;
            }

            using (NVEntities db = new NVEntities())
            {
                string productoTrimmed = numeroProducto.Trim();
                string[] empresas = new[] { Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO };
                List<string> almacenes = string.IsNullOrWhiteSpace(almacen)
                    ? Constantes.Sedes.ListaSedes
                    : new List<string> { almacen.Trim() };

                int stock = db.ExtractosProducto
                    .Where(e => empresas.Contains(e.Empresa) && almacenes.Contains(e.Almacén) && e.Número == productoTrimmed)
                    .Select(e => (int)e.Cantidad)
                    .DefaultIfEmpty(0)
                    .Sum();

                int pendienteEntregar = db.LinPedidoVtas
                    .Where(e => empresas.Contains(e.Empresa) && almacenes.Contains(e.Almacén) && e.Producto == productoTrimmed
                        && (e.Estado == Constantes.EstadosLineaVenta.EN_CURSO || e.Estado == Constantes.EstadosLineaVenta.PENDIENTE))
                    .Select(e => (int)e.Cantidad)
                    .DefaultIfEmpty(0)
                    .Sum();

                int pendienteReposicion = db.PreExtrProductos
                    .Where(e => empresas.Contains(e.Empresa) && almacenes.Contains(e.Almacén) && e.Producto.Número == productoTrimmed
                        && e.NºTraspaso != null && e.NºTraspaso > 0)
                    .Select(e => (int)e.Cantidad)
                    .DefaultIfEmpty(0)
                    .Sum();

                return stock - pendienteEntregar + pendienteReposicion;
            }
        }

        /// <summary>
        /// Obtiene los Ganavisiones activos para un producto.
        /// Issue #94: Sistema Ganavisiones
        /// </summary>
        public int? BuscarGanavisionesProducto(string numeroProducto)
        {
            if (string.IsNullOrWhiteSpace(numeroProducto))
            {
                return null;
            }

            using (NVEntities db = new NVEntities())
            {
                var hoy = DateTime.Today;
                var ganavision = db.Ganavisiones
                    .Where(g => g.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO &&
                                g.ProductoId == numeroProducto.Trim() &&
                                g.FechaDesde <= hoy &&
                                (g.FechaHasta == null || g.FechaHasta >= hoy))
                    .OrderByDescending(g => g.FechaDesde)
                    .FirstOrDefault();

                return ganavision?.Ganavisiones;
            }
        }
    }
}