using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Picking
{
    public class RellenadorPickingService : IRellenadorPickingService
    {
        // Esta clase no la testamos porque lee de la base de datos
        // Haremos las pruebas una vez esté creada la clase GestorPicking, ejecutando el programa completo

        private NVEntities db = new NVEntities();
        private List<CabPedidoVta> pedidos = new List<CabPedidoVta>();
        private readonly Infraestructure.Stocks.ILectorRepartoStock lectorRepartoStock;

        public RellenadorPickingService()
        {
            lectorRepartoStock = new Infraestructure.Stocks.LectorRepartoStock(db);
        }

        private void rellenarSinParametros()
        {
            // Ordenamos por fecha modificación para que se asignen antes los más viejos
            IQueryable<LinPedidoVta> numerosPedidos = db.LinPedidoVtas.Where(l =>
                (l.Estado == Constantes.EstadosLineaVenta.PENDIENTE || l.Estado == Constantes.EstadosLineaVenta.EN_CURSO) &&
                l.Almacén == Constantes.Productos.ALMACEN_POR_DEFECTO &&
                (l.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || l.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO)
            ).OrderBy(l => l.Fecha_Modificación).ThenBy(l => l.Nº_Orden);
            pedidos = db.CabPedidoVtas.Where(c => numerosPedidos.Any(n => n.Número == c.Número)).ToList();
        }

        private void rellenarConParametroRuta(List<Ruta> rutas)
        {
            this.rellenarSinParametros();
            pedidos = pedidos.Where(p => rutas.Any(r => r.Número == p.Ruta)).ToList();
        }
        
        public List<PedidoPicking> Rellenar(List<Ruta> rutas)
        {
            rellenarConParametroRuta(rutas);
            return Ejecutar();
        }

        /// <summary>
        /// 30/12/26: qué pedidos pueden entrar. Null = todos, como siempre. Se vuelve a pasar después de añadir los que se juntan con uno en
        /// modo 6, para que por ahí no entre ninguno que no toca.
        /// </summary>
        private Func<CabPedidoVta, bool> filtroPedidos;

        public List<PedidoPicking> RellenarOnline(ICollection<string> formasVentaOnline)
        {
            filtroPedidos = p => Infraestructure.Picking.Tandas.ReglasPickingTandas.EsOnline(p.LinPedidoVtas, formasVentaOnline);
            return Rellenar();
        }

        public List<PedidoPicking> Rellenar(List<Infraestructure.Picking.Tandas.ClavePedido> claves)
        {
            var pedidas = new HashSet<Infraestructure.Picking.Tandas.ClavePedido>(claves);
            List<int> numeros = claves.Select(c => c.Pedido).Distinct().ToList();
            filtroPedidos = p => pedidas.Contains(new Infraestructure.Picking.Tandas.ClavePedido(p.Empresa, p.Número));
            pedidos = db.CabPedidoVtas.Where(c => numeros.Contains(c.Número)).ToList().Where(filtroPedidos).ToList();
            return Ejecutar();
        }

        public List<PedidoPicking> Rellenar()
        {
            List<Ruta> rutasPorDefecto;
            rutasPorDefecto = db.Rutas.Where(r => r.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && ( r.Número == "AT" || r.Número == "OT" || r.Número == "16" || r.Número == "00" || r.Número == "FW")).ToList();
            rellenarConParametroRuta(rutasPorDefecto);
            if (filtroPedidos != null)
            {
                pedidos = pedidos.Where(filtroPedidos).ToList();
            }
            return Ejecutar();
        }

        public List<PedidoPicking> Rellenar(string empresa, int numeroPedido)
        {
            CabPedidoVta pedido = db.CabPedidoVtas.SingleOrDefault(p => p.Empresa == empresa && p.Número == numeroPedido);
            pedidos.Add(ValidarPedidoExiste(pedido, empresa, numeroPedido));
            return Ejecutar();
        }

        /// <summary>
        /// Si el pedido no existe (número que no está, o empresa que no casa), SingleOrDefault
        /// devuelve null. Antes se metía ese null en la lista y Ejecutar() reventaba con un
        /// NullReferenceException al hacer p.LinPedidoVtas — un 500 sin ninguna pista de qué
        /// pedido se había pedido. Se convierte en un error de NEGOCIO (400) con el número
        /// dentro, que es lo que necesita quien está sacando el picking.
        /// </summary>
        internal static CabPedidoVta ValidarPedidoExiste(CabPedidoVta pedido, string empresa, int numeroPedido)
        {
            if (pedido == null)
            {
                throw new Infraestructure.Exceptions.NestoBusinessException(
                    $"No existe el pedido {numeroPedido} en la empresa {empresa?.Trim()}",
                    new Infraestructure.Exceptions.ErrorContext
                    {
                        ErrorCode = "PICKING_PEDIDO_NO_EXISTE",
                        Empresa = empresa?.Trim(),
                        Pedido = numeroPedido
                    });
            }

            return pedido;
        }

        public List<PedidoPicking> Rellenar(string cliente)
        {
            rellenarSinParametros();
            pedidos = pedidos.Where(p => p.Nº_Cliente != null && p.Nº_Cliente.Trim() == cliente.Trim()).ToList();

            return Ejecutar();
        }

        public List<LineaPedidoPicking> RellenarTodasLasLineas(List<PedidoPicking> candidatos)
        {
            // No ordenamos por Id porque el campo que determina la antigüedad es la fecha de modificacion (y ya viene ordenado por fecha de modificacion)
            IEnumerable<LineaPedidoPicking> lineas = candidatos.Where(c => !c.EsNotaEntrega).SelectMany(l => l.Lineas);
            var productos = lineas.Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO).GroupBy(g => g.Producto);

            // VALIDACIÓN: Detectar líneas con TipoLinea NULL antes de intentar materializarlas
            var lineasConTipoNull = db.LinPedidoVtas
                .Where(l => l.TipoLinea == null
                    && (l.Estado == Constantes.EstadosLineaVenta.PENDIENTE || l.Estado == Constantes.EstadosLineaVenta.EN_CURSO)
                    && (l.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || l.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO))
                .Select(l => new { l.Número, l.Nº_Orden })
                .ToList();

            if (lineasConTipoNull.Any())
            {
                var errores = string.Join(", ", lineasConTipoNull.Select(l => $"Pedido {l.Número} línea {l.Nº_Orden}"));
                throw new InvalidOperationException(
                    $"No se puede generar el picking porque hay {lineasConTipoNull.Count} línea(s) con tipo de línea en blanco (NULL). " +
                    $"Esto indica que el pedido tiene datos incorrectos y debe corregirse manualmente antes de continuar. " +
                    $"Líneas afectadas: {errores}");
            }

            // NestoAPI#730: la lectura de las líneas que compiten por el stock es la MISMA que usa el reparto de un solo pedido
            // (fecha de entrega a la agencia, avisos de riesgo). Se filtra por producto en la BD y, además, con la comparación
            // exacta de siempre en memoria, para que el picking no cambie ni en los casos raros (mayúsculas, espacios).
            return lectorRepartoStock.LeerLineasPendientes(productos.Select(p => p.Key))
                .Where(l => productos.Any(p => p.Key == l.Producto))
                .ToList();
        }

        /// <summary>
        /// Sugerencia 1340 (modo 6, «Junto con lo pendiente del cliente»): para que salgan en la misma pasada, se añaden a los pedidos del
        /// picking (1) los pedidos en modo 6 del mismo cliente y contacto que alguno de ellos y (2) lo pendiente con lo que se juntan los
        /// pedidos en modo 6 que ya estaban (o que se han añadido): así el picking de UN pedido, de un cliente o de unas rutas saca también
        /// lo que tiene que ir con él. Todos pasan después por las reglas de siempre (stock, prepago, fechas, cierre del cliente…).
        /// Devuelve lo pendiente leído (para <see cref="RellenarJuntoConPendiente"/>). Sin el script, o si falla, nada (ELMAH).
        /// </summary>
        private List<Infraestructure.PedidosVenta.PendienteDelCliente> PrepararJuntoConPendiente()
        {
            var pendientes = new List<Infraestructure.PedidosVenta.PendienteDelCliente>();
            try
            {
                if (!pedidos.Any() || !RepositorioJuntoConPendiente.ModoAdmitido())
                {
                    return pendientes;
                }
                byte modo6 = Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE;
                string almacen = Constantes.Productos.ALMACEN_POR_DEFECTO;
                List<string> clientes = pedidos.Where(p => p.Nº_Cliente != null).Select(p => p.Nº_Cliente).Distinct().ToList();
                List<int> numeros = pedidos.Select(p => p.Número).ToList();
                List<CabPedidoVta> enModo6 = db.CabPedidoVtas
                    .Where(c => c.ModoServicio == modo6 && c.ServirJunto && clientes.Contains(c.Nº_Cliente) && !numeros.Contains(c.Número)
                        && c.LinPedidoVtas.Any(l => l.Almacén == almacen && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                            && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && (l.Picking == null || l.Picking == 0)))
                    .ToList();
                pedidos.AddRange(enModo6.Where(c => pedidos.Any(p => MismaDireccion(p, c))));

                foreach (IGrouping<string, CabPedidoVta> grupo in pedidos
                    .Where(p => Constantes.Pedidos.ModosServicio.Efectivo(p.ModoServicio, p.ServirJunto) == modo6)
                    .GroupBy(p => p.Empresa?.Trim())
                    .ToList())
                {
                    List<Infraestructure.PedidosVenta.PendienteDelCliente> leidos = RepositorioJuntoConPendiente.LeerPendientes(grupo.Key,
                        grupo.Select(p => new Infraestructure.PedidosVenta.ClaveClienteContacto { Cliente = p.Nº_Cliente?.Trim(), Contacto = p.Contacto?.Trim() }).ToList());
                    pendientes.AddRange(leidos);
                    List<int> aTraer = grupo
                        .SelectMany(p => Infraestructure.PedidosVenta.ReglaJuntoConPendiente.ConLoQueSeJunta(leidos, p.Empresa, p.Número, p.Nº_Cliente, p.Contacto))
                        .Select(j => j.Pedido)
                        .Where(n => !pedidos.Any(p => p.Número == n && p.Empresa?.Trim() == grupo.Key))
                        .Distinct()
                        .ToList();
                    if (aTraer.Any())
                    {
                        string empresa = grupo.Key;
                        pedidos.AddRange(db.CabPedidoVtas.Where(c => c.Empresa == empresa && aTraer.Contains(c.Número)).ToList());
                    }
                }
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception(
                    $"[Junto con lo pendiente, sugerencia 1340] No se ha podido preparar el modo 6 en el picking (esos pedidos salen como «Todo junto»): {ex.Message}", ex),
                    "Sistema (picking)");
            }
            return pendientes;
        }

        /// <summary>Sugerencia 1340: a cada pedido en modo 6, con qué se junta (la regla, sobre lo leído en <see cref="PrepararJuntoConPendiente"/>).</summary>
        private static void RellenarJuntoConPendiente(List<PedidoPicking> pedidosPicking, List<Infraestructure.PedidosVenta.PendienteDelCliente> pendientes)
        {
            foreach (PedidoPicking pedido in pedidosPicking.Where(p => p.ModoServicioEfectivo == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE))
            {
                pedido.JuntoCon = Infraestructure.PedidosVenta.ReglaJuntoConPendiente.ConLoQueSeJunta(pendientes, pedido.Empresa, pedido.Id, pedido.Cliente, pedido.Contacto);
            }
        }

        private static bool MismaDireccion(CabPedidoVta a, CabPedidoVta b)
            => a.Empresa?.Trim() == b.Empresa?.Trim() && a.Nº_Cliente?.Trim() == b.Nº_Cliente?.Trim() && a.Contacto?.Trim() == b.Contacto?.Trim();

        /// <summary>Sugerencia 1340: lo pendiente del cliente para el modo 6. Sustituible (tests).</summary>
        internal Infraestructure.PedidosVenta.IRepositorioJuntoConPendiente RepositorioJuntoConPendiente { get; set; } = new Infraestructure.PedidosVenta.RepositorioJuntoConPendiente();

        private List<PedidoPicking> Ejecutar()
        {
            List<Infraestructure.PedidosVenta.PendienteDelCliente> pendientesDelCliente = PrepararJuntoConPendiente();
            if (filtroPedidos != null)
            {
                pedidos = pedidos.Where(filtroPedidos).ToList();
            }

            // VALIDACIÓN: Verificar que ninguna línea de los pedidos seleccionados tenga TipoLinea NULL
            var lineasConTipoNull = pedidos
                .SelectMany(p => p.LinPedidoVtas
                    .Where(l => l.TipoLinea == null
                        && l.Almacén == Constantes.Productos.ALMACEN_POR_DEFECTO
                        && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                        && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO
                        && (l.Picking == null || l.Picking == 0))
                    .Select(l => new { Pedido = p.Número, Linea = l.Nº_Orden }))
                .ToList();

            if (lineasConTipoNull.Any())
            {
                var errores = string.Join(", ", lineasConTipoNull.Select(l => $"Pedido {l.Pedido} línea {l.Linea}"));
                throw new InvalidOperationException(
                    $"No se puede generar el picking porque hay {lineasConTipoNull.Count} línea(s) con tipo de línea en blanco (NULL). " +
                    $"Esto indica que el pedido tiene datos incorrectos y debe corregirse manualmente antes de continuar. " +
                    $"Líneas afectadas: {errores}");
            }

            List<PedidoPicking> resultado = pedidos.Select(p => new PedidoPicking
            {
                Empresa = p.Empresa,
                Id = p.Número,
                ServirJunto = p.ServirJunto,
                // NestoAPI#482: el modo informado y si ya hubo una primera entrega (modo 4)
                ModoServicio = p.ModoServicio,
                TieneLineasServidas = p.LinPedidoVtas.Any(l => l.Estado >= Constantes.EstadosLineaVenta.ALBARAN),
                // Sugerencia 1696: la entrega anterior con LA regla (líneas de producto con cantidad), sobre las mismas líneas ya leídas
                TieneEntregaAnterior = p.LinPedidoVtas.Any(l => Infraestructure.PedidosVenta.ReglaEntregaAnterior.EsLineaEntregada(l.Estado, l.TipoLinea, l.Cantidad)),
                // NestoAPI#542: el modo de facturación (3 = lo que falte va a Recoger, no a pendiente)
                MantenerJunto = p.MantenerJunto,
                ModoFacturacion = p.ModoFacturacion,
                // NestoAPI#435: las formas de venta salen de Constantes (antes estaban escritas a
                // mano aqui y en media docena de sitios mas). La app (APP) se prepara y se envia
                // como un pedido de tienda online, pero su albaran NO va a precio de publico
                // final: sus clientes son mayoritariamente profesionales.
                EsTiendaOnline = p.LinPedidoVtas.FirstOrDefault(l => Constantes.FormasVenta.PREPARACION_TIENDA_ONLINE.Contains(l.Forma_Venta)) != null,
                EsPrecioPublicoFinal = (p.LinPedidoVtas.FirstOrDefault(l => Constantes.FormasVenta.PRECIO_PUBLICO_FINAL.Contains(l.Forma_Venta)) != null) && p.Cliente.Estado == Constantes.Clientes.Estados.PUBLICO_FINAL && p.Vendedor != null &&  p.Vendedor.Trim() == "NV",
                EsProductoYaFacturado = p.LinPedidoVtas.FirstOrDefault(l => l.YaFacturado) != null,
                EsNotaEntrega = p.NotaEntrega && p.LinPedidoVtas.FirstOrDefault(l => l.YaFacturado) == null,
                // Incidencia 1537 (01/12/26): las líneas del pedido entero, para sacar los importes originales con LA regla de los
                // portes (RellenarImportesOriginales, cuando ya se sabe cuál es el cupón y cuáles los cheques). Antes se sumaba aquí
                // la base de TODAS las líneas, cupón, cheque y portes incluidos.
                LineasOriginalesPortes = db.LinPedidoVtas.Where(l => l.Número == p.Número)
                    .Select(l => new Infraestructure.PedidosVenta.LineaOriginalPortes
                    {
                        TipoLinea = l.TipoLinea,
                        Producto = l.Producto,
                        EsSobrePedido = l.EstadoProducto != Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO && !l.LineaParcial,
                        BaseImponible = l.Base_Imponible
                    }).ToList(),
                CodigoPostal = p.Cliente.CodPostal,
                Fecha = p.Fecha,
                Ruta = p.Ruta,
                PlazosPago = p.PlazosPago?.Trim(),
                Iva = p.IVA,
                Usuario = p.Usuario?.Trim(),
                AvisarConImporteAlCogerPicking = p.AvisarConImporteAlCogerPicking,
                Vendedor = p.Vendedor?.Trim(),
                Cliente = p.Nº_Cliente?.Trim(),
                Contacto = p.Contacto, // NestoAPI#799
                // NestoAPI#362: los días que el cliente cierra, para no entregarle en día cerrado
                DiasEnServir = p.Cliente.DiasEnServir,
                Lineas = p.LinPedidoVtas.Where(l => l.Almacén == Constantes.Productos.ALMACEN_POR_DEFECTO && l.Empresa == p.Empresa && l.Número == p.Número && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && (l.Picking == null || l.Picking == 0))
                .Select(l => new LineaPedidoPicking
                {
                    Id = l.Nº_Orden,
                    NumeroPedido = p.Número,
                    TipoLinea = (byte)l.TipoLinea,
                    Almacen = l.Almacén,
                    Producto = l.Producto,
                    Texto = l.Texto,
                    Cantidad = (int)l.Cantidad - l.Recoger,
                    CantidadRecogida = l.Recoger,
                    BaseImponible = l.Base_Imponible,
                    Total = l.Total,
                    CantidadReservada = 0,
                    FechaEntrega = l.Fecha_Entrega,
                    EsSobrePedido = l.EstadoProducto != Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO && !l.LineaParcial,
                    FechaModificacion = l.Fecha_Modificación,
                    EsPedidoEspecial = l.TipoLinea == Constantes.TiposLineaVenta.TEXTO && db.PedidosEspeciales.FirstOrDefault(e => e.NºOrdenVta == l.Nº_Orden) != null,
                    // 27/10/26 (Carlos): muestra = SubGrupo MMP de la línea (el mismo que GestorPrecios usa para el 100 % de descuento)
                    EsMuestra = l.SubGrupo != null && l.SubGrupo.Trim() == Constantes.Productos.SUBGRUPO_MUESTRAS
                }).ToList()
            }).ToList();

            RellenarChequesRegalo(resultado);
            RellenarCupones(resultado);
            RellenarImportesOriginales(resultado, productosChequeCampanas);
            RellenarRetenciones(resultado);
            // Retención por NIF incorrecto (16/12/26): los de un cliente con el NIF incorrecto no salen y quedan retenidos (una consulta).
            _ = Infraestructure.PedidosVenta.Retencion.RetencionNifPicking.Aplicar(resultado);
            RellenarJuntoConPendiente(resultado, pendientesDelCliente);
            return resultado;
        }

        /// <summary>
        /// NestoAPI#698: a los pedidos en modo 5 («Retenido») se les cuelga su retención viva (quién, hasta cuándo, motivo) para
        /// que el picking de UN pedido lo explique. La decisión de no salir la toma el modo, no esto: si falla, el pedido
        /// sigue retenido igual y queda en ELMAH.
        /// </summary>
        private void RellenarRetenciones(List<PedidoPicking> pedidosPicking)
        {
            try
            {
                foreach (IGrouping<string, PedidoPicking> grupo in pedidosPicking
                    .Where(p => p.ModoServicioEfectivo == Constantes.Pedidos.ModosServicio.RETENIDO)
                    .GroupBy(p => p.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO))
                {
                    List<Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO> retenciones =
                        new Infraestructure.PedidosVenta.Retencion.RepositorioPedidosRetenidos().LeerActivasSincrono(grupo.Key, grupo.Select(p => p.Id));
                    foreach (PedidoPicking pedido in grupo)
                    {
                        pedido.Retencion = retenciones.FirstOrDefault(r => r.Pedido == pedido.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception(
                    $"[Retenidos #698] No se pudo leer la retención de los pedidos del picking: {ex.Message}", ex), "Sistema (picking)");
            }
        }

        /// <summary>Incidencia 1537: los productos de cheque regalo de las campañas leídas en <see cref="RellenarChequesRegalo"/>.</summary>
        private List<string> productosChequeCampanas = new List<string>();

        /// <summary>
        /// Incidencia 1537 (pedido 931694, Carlos 01/12/26): los importes originales del pedido (los que miran «los productos del pedido
        /// original llegaban al importe sin portes» y «al mínimo»), con LA regla de los portes (<see cref="Infraestructure.PedidosVenta.ReglaBasePortes"/>):
        /// sin el cupón (salvo uno que reduzca la base), sin el cheque regalo y sin las cuentas de portes y reembolso.
        /// </summary>
        internal static void RellenarImportesOriginales(List<PedidoPicking> pedidosPicking, ICollection<string> productosCheque)
        {
            string productoCupon = Infraestructure.Cupones.ReglasCupon.ProductoCupon;
            foreach (PedidoPicking pedido in pedidosPicking.Where(p => p.LineasOriginalesPortes != null))
            {
                (decimal sobrePedido, decimal noSobrePedido) = Infraestructure.PedidosVenta.ReglaBasePortes.ImportesOriginales(
                    pedido.LineasOriginalesPortes, productoCupon, productosCheque, pedido.Cupon?.ReduceBasePortes ?? false);
                pedido.ImporteOriginalSobrePedido = sobrePedido;
                pedido.ImporteOriginalNoSobrePedido = noSobrePedido;
            }
        }

        /// <summary>
        /// NestoAPI#593 (c4): marca la línea del cheque regalo y lo que suma para su mínimo en los pedidos que lo llevan, y
        /// lee lo que ya se les ha entregado. Si falla, el picking sigue como antes (la línea saldría en esta pasada) y
        /// queda en ELMAH.
        /// </summary>
        private void RellenarChequesRegalo(List<PedidoPicking> pedidosPicking)
        {
            try
            {
                List<Infraestructure.ChequesRegalo.CampanaCanjeChequeRegalo> campanas =
                    new Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo(db).LeerCampanasSincrono();
                productosChequeCampanas = (campanas ?? new List<Infraestructure.ChequesRegalo.CampanaCanjeChequeRegalo>())
                    .Select(c => c.Producto?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                ChequesRegaloPicking.Rellenar(pedidosPicking, campanas, LeerProductosChequeRegalo, LeerLineasYaEntregadas);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception(
                    $"[Cheque regalo #593] No se pudo preparar el cheque regalo en el picking: {ex.Message}", ex), "Sistema (picking)");
            }
        }

        /// <summary>
        /// NestoAPI#613: marca la línea del cupón de evento y lo que suma para su mínimo en los pedidos que lo llevan, y lee lo ya
        /// entregado y el importe del cupón. Sin pedidos con cupón no consulta nada. Si falla, el picking sigue como antes y queda en ELMAH.
        /// </summary>
        private void RellenarCupones(List<PedidoPicking> pedidosPicking)
        {
            try
            {
                string productoCupon = Infraestructure.Cupones.ReglasCupon.ProductoCupon;
                if (!pedidosPicking.Any(p => p.Lineas != null && p.Lineas.Any(l => Infraestructure.Cupones.ReglasCupon.EsProductoCupon(l.Producto, productoCupon))))
                {
                    return;
                }
                CuponesPicking.Rellenar(pedidosPicking, productoCupon, LeerProductosCupon, LeerLineasYaEntregadasCupon, LeerCuponUsado);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception(
                    $"[Cupones #613] No se pudo preparar el cupón en el picking: {ex.Message}", ex), "Sistema (picking)");
            }
        }

        private Dictionary<string, Infraestructure.Cupones.ProductoParaCupon> LeerProductosCupon(string empresa, List<string> productos)
            => ProductosCupon(db, empresa, productos);

        /// <summary>NestoAPI#900: la misma lectura para la línea de cupón añadida a un pedido con picking vivo.</summary>
        internal static Dictionary<string, Infraestructure.Cupones.ProductoParaCupon> ProductosCupon(NVEntities db, string empresa, List<string> productos)
        {
            return db.Productos
                .Where(p => p.Empresa == empresa && productos.Contains(p.Número))
                .Select(p => new { p.Número, p.Grupo, p.Ficticio })
                .ToList()
                .Where(p => p.Número != null)
                .GroupBy(p => p.Número.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new Infraestructure.Cupones.ProductoParaCupon { Numero = g.Key, Grupo = g.First().Grupo?.Trim(), Ficticio = g.First().Ficticio },
                    StringComparer.OrdinalIgnoreCase);
        }

        private List<LineaEntregadaCupon> LeerLineasYaEntregadasCupon(PedidoPicking pedido)
        {
            return db.LinPedidoVtas
                .Where(l => l.Número == pedido.Id && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                    && (l.Estado >= Constantes.EstadosLineaVenta.ALBARAN
                        || (l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && l.Picking > 0)))
                .Select(l => new LineaEntregadaCupon { Producto = l.Producto, Total = l.Total })
                .ToList();
        }

        private CuponUsadoPicking LeerCuponUsado(int pedido) => LeerCuponUsado(db, pedido);

        /// <summary>
        /// El cupón usado en el pedido. NestoAPI#613 (29/10/26): con su pedido mínimo (APPLY_PEDIDO_MINIMO: NULL si todavía no existe la
        /// columna). Incidencia 1537 (01/12/26): y si reduce la base de los portes (sin la columna, no); también la usa la consulta de
        /// portes del detalle del pedido.
        /// </summary>
        internal static CuponUsadoPicking LeerCuponUsado(NVEntities db, int pedido)
        {
            return db.Database.SqlQuery<CuponUsadoPicking>(
                "IF OBJECT_ID('dbo.Cupones') IS NULL SELECT CAST(0 AS decimal(10,2)) AS Importe, CAST(NULL AS decimal(10,2)) AS PedidoMinimo, CAST(NULL AS datetime) AS FechaUso, CAST(0 AS bit) AS ReduceBasePortes WHERE 1 = 0 " +
                "ELSE SELECT TOP 1 c.Importe, pmc.Valor AS PedidoMinimo, c.FechaUso, CAST(ISNULL(rpc.Valor, 0) AS bit) AS ReduceBasePortes FROM dbo.Cupones c" +
                Infraestructure.Cupones.RepositorioCupones.APPLY_PEDIDO_MINIMO + Infraestructure.Cupones.RepositorioCupones.APPLY_REDUCE_BASE_PORTES +
                " WHERE c.UsadoEnPedido = @p0 AND c.Estado = 'Usado'",
                new System.Data.SqlClient.SqlParameter("@p0", pedido)).FirstOrDefault();
        }

        private Dictionary<string, Infraestructure.ChequesRegalo.ProductoParaChequeRegalo> LeerProductosChequeRegalo(string empresa, List<string> productos)
            => ProductosChequeRegalo(db, empresa, productos);

        /// <summary>NestoAPI#900: la misma lectura para la línea de cheque añadida a un pedido con picking vivo.</summary>
        internal static Dictionary<string, Infraestructure.ChequesRegalo.ProductoParaChequeRegalo> ProductosChequeRegalo(NVEntities db, string empresa, List<string> productos)
        {
            var filas = db.Productos
                .Where(p => p.Empresa == empresa && productos.Contains(p.Número))
                .Select(p => new { p.Número, p.Nombre, p.Grupo, p.Ficticio })
                .ToList();
            return Infraestructure.ChequesRegalo.RepositorioCanjeChequesRegalo.Diccionario(filas.Select(p =>
                new Infraestructure.ChequesRegalo.ProductoParaChequeRegalo
                {
                    Numero = p.Número?.Trim(),
                    Nombre = p.Nombre?.Trim(),
                    Grupo = p.Grupo?.Trim(),
                    Ficticio = p.Ficticio
                }));
        }

        /// <summary>Líneas de producto del pedido ya en albarán o factura, o con picking de una pasada anterior.</summary>
        private List<LineaEntregadaChequeRegalo> LeerLineasYaEntregadas(PedidoPicking pedido)
        {
            return db.LinPedidoVtas
                .Where(l => l.Número == pedido.Id && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                    && (l.Estado >= Constantes.EstadosLineaVenta.ALBARAN
                        || (l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO && l.Picking > 0)))
                .Select(l => new LineaEntregadaChequeRegalo { Empresa = l.Empresa, Producto = l.Producto, BaseImponible = l.Base_Imponible })
                .ToList();
        }
    }
}