using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>NestoAPI#606: una línea del pedido (o de la plantilla) tal como la necesita el repartidor.</summary>
    public class LineaPedidoFechaEntregaAgencia
    {
        public string Producto { get; set; }
        public string Almacen { get; set; }
        public int Cantidad { get; set; }
        public decimal BaseImponible { get; set; }
        public DateTime? FechaEntrega { get; set; }
        public bool YaEnPicking { get; set; }
        /// <summary>NestoAPI#730: Nº_Orden de la línea (null o 0 si aún no está grabada).</summary>
        public int? Id { get; set; }
        /// <summary>NestoAPI#730: su Fecha_Modificación, que decide su turno en el reparto por antigüedad (null si es nueva).</summary>
        public DateTime? FechaModificacion { get; set; }
    }

    /// <summary>
    /// NestoAPI#606: de dónde sale cada unidad de las líneas de Algete, con el stock leído para la sombra del modo de
    /// servicio (<see cref="DatosSombraModoServicio"/>, pendientes SIN el propio pedido) y el MISMO reparto por causas que
    /// usa el sugeridor (<see cref="ClasificadorCausasModoServicio.ClasificarLinea"/>, #563): libres en Algete → desmontando un
    /// kit libre en Algete que lo lleve (<see cref="BolsaKitsAlgete"/>, 13/10/26) → montando el pack en Algete con sus componentes
    /// libres (<see cref="BolsaMontajeAlgete"/>, 18/11/26) → tiendas →
    /// pedido a proveedor enviado (con su fecha prevista, si no pasa de
    /// <see cref="ClasificadorCausasModoServicio.DIAS_MAXIMOS_EN_CAMINO"/> días) → (de un pack) cuando lleguen los componentes que
    /// faltan, repartidos con estas mismas reglas (<see cref="LineaFechaEntregaAgencia.ComponentesMontaje"/>) → sobre pedido / sin fecha.
    ///
    /// <para>Lo de las tiendas se reparte entre Reina y Alcobendas según las unidades libres de cada una (stock − sus
    /// pendientes), empezando por la tienda cuya reposición deja salir antes el pedido (la que se lo lleva primero); lo
    /// que las tiendas no tienen libre es lo que ya viene de camino (reposiciones generadas y sin recibir). Varias líneas
    /// del mismo producto se reparten en orden: primero las que ya tienen picking.</para>
    /// </summary>
    public static class RepartidorStockFechaEntregaAgencia
    {
        /// <summary>
        /// Incidencia 1750 (corte 1, solo con la adjudicación por antigüedad encendida): lo que falta de la línea no tiene fecha porque lo que hay
        /// en las tiendas, lo que viene de camino o lo pedido al proveedor ya es de pedidos metidos antes.
        /// </summary>
        public const string MOTIVO_PARA_PEDIDOS_ANTERIORES = "lo que hay y lo que viene ya es para pedidos anteriores";

        public static readonly IReadOnlyList<string> TIENDAS = new[] { Constantes.Almacenes.REINA, Constantes.Almacenes.ALCOBENDAS };

        public static bool EsDeAlgete(string almacen) =>
            string.Equals(almacen?.Trim(), Constantes.Almacenes.ALGETE, StringComparison.OrdinalIgnoreCase);

        /// <param name="tiendasPorOrden">Las tiendas en el orden en que se cogen sus unidades.</param>
        /// <param name="enAlgetePorAntiguedad">NestoAPI#730: las unidades que salen de Algete en cada línea según el reparto por
        /// antigüedad del picking (<see cref="Stocks.IRepartoStockPorAntiguedad"/>). Es lo que usa siempre
        /// <see cref="ServicioFechaEntregaAgencia"/>; sin él (solo los tests del resto del reparto) las libres son stock −
        /// pendientes de los demás, la regla de antes.</param>
        /// <param name="adjudicacion">Incidencia 1750 (corte 1): lo que le corresponde a cada línea por antigüedad fuera de Algete y la deuda de
        /// las anteriores (<see cref="Stocks.IRepartoStockPorAntiguedad.Adjudicar"/>). Null = la regla de antes (el disponible de todas las sedes,
        /// que resta lo pendiente de TODOS los demás sin mirar quién va antes). Ver <see cref="AdjudicacionGrupo"/>.</param>
        public static List<LineaFechaEntregaAgencia> Repartir(IEnumerable<LineaPedidoFechaEntregaAgencia> lineas, DatosSombraModoServicio datos,
            IEnumerable<string> tiendasPorOrden, DateTime hoy, IReadOnlyDictionary<LineaPedidoFechaEntregaAgencia, int> enAlgetePorAntiguedad = null,
            IReadOnlyDictionary<LineaPedidoFechaEntregaAgencia, Stocks.AdjudicacionLineaStock> adjudicacion = null)
        {
            return Repartir(lineas, datos, tiendasPorOrden, hoy, enAlgetePorAntiguedad, conKits: true, descontarDisponible: null, adjudicacion: adjudicacion);
        }

        /// <param name="conKits">False en los componentes de un pack que faltan: un solo nivel (ni se desmonta ni se monta nada para ellos).</param>
        /// <param name="descontarDisponible">Producto → unidades que se quitan de su disponible de todas las sedes (las libres de Algete de un
        /// componente, que ya se han contado para montar: lo que falta no puede «estar en las tiendas» por tenerlo Algete).</param>
        private static List<LineaFechaEntregaAgencia> Repartir(IEnumerable<LineaPedidoFechaEntregaAgencia> lineas, DatosSombraModoServicio datos,
            IEnumerable<string> tiendasPorOrden, DateTime hoy, IReadOnlyDictionary<LineaPedidoFechaEntregaAgencia, int> enAlgetePorAntiguedad,
            bool conKits, IReadOnlyDictionary<string, int> descontarDisponible,
            IReadOnlyDictionary<LineaPedidoFechaEntregaAgencia, Stocks.AdjudicacionLineaStock> adjudicacion = null)
        {
            datos = datos ?? new DatosSombraModoServicio();
            List<string> tiendas = (tiendasPorOrden ?? TIENDAS).ToList();
            var fuente = new FuenteDatosCausasSombra(datos);
            List<LineaPedidoFechaEntregaAgencia> deAlgete = (lineas ?? Enumerable.Empty<LineaPedidoFechaEntregaAgencia>())
                .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto) && l.Cantidad > 0 && EsDeAlgete(l.Almacen))
                .ToList();
            var repartidas = new Dictionary<LineaPedidoFechaEntregaAgencia, LineaFechaEntregaAgencia>();
            BolsaKitsAlgete kits = conKits ? new BolsaKitsAlgete(datos, deAlgete) : null;
            // NestoAPI#606 (packs montables, 18/11/26): los packs del pedido que se montan en Algete con sus componentes
            BolsaMontajeAlgete montaje = conKits ? new BolsaMontajeAlgete(datos, deAlgete) : null;

            foreach (IGrouping<string, LineaPedidoFechaEntregaAgencia> grupo in deAlgete.GroupBy(l => ResumenStocksProductos.Clave(l.Producto)))
            {
                string producto = grupo.First().Producto.Trim();
                int cantidad = grupo.Sum(l => l.Cantidad);
                DatosStockCausaModoServicio datosProducto = fuente.Leer(producto, Constantes.Almacenes.ALGETE);
                if (enAlgetePorAntiguedad != null)
                {
                    // NestoAPI#730: las libres de Algete son las que el picking le daría a estas líneas por antigüedad; el resto
                    // de causas (kits, tiendas, proveedor, sobre pedido) se clasifica igual que antes.
                    datosProducto = ConLibresEnAlgete(datosProducto, grupo.Sum(l => EnAlgete(enAlgetePorAntiguedad, l)));
                }
                if (descontarDisponible != null && descontarDisponible.TryGetValue(ResumenStocksProductos.Clave(producto), out int descontar) && descontar > 0)
                {
                    datosProducto = ConDisponibleTodos(datosProducto, datosProducto.DisponibleTodos - descontar);
                }
                // Incidencia 1750 (corte 1): tiendas y proveedor por antigüedad, si hay adjudicación de TODAS las líneas del grupo.
                AdjudicacionGrupo porAntiguedad = enAlgetePorAntiguedad != null && adjudicacion != null && grupo.All(adjudicacion.ContainsKey)
                    ? AdjudicacionGrupo.De(grupo.Select(l => adjudicacion[l]), datosProducto.StockAlmacen - datosProducto.PendientesAlmacen)
                    : null;
                if (porAntiguedad != null)
                {
                    datosProducto = ConDisponibleTodos(datosProducto, porAntiguedad.DisponibleTodosEquivalente);
                }
                CausasLineaModoServicio causas = ClasificadorCausasModoServicio.ClasificarLinea(producto, Constantes.Almacenes.ALGETE,
                    cantidad, datosProducto, hoy);

                // NestoAPI#606 (kits, Carlos 13/10/26, pedido 928288): lo que falta en Algete puede salir desmontando un kit que
                // lo lleve y esté libre en Algete, antes que de las tiendas o del proveedor. El resto se vuelve a clasificar sin
                // esas unidades (las libres no cambian: el kit solo cubre lo que faltaba).
                Dictionary<string, int> deKitsGrupo = causas.Faltan > 0 && kits != null ? kits.Tomar(producto, causas.Faltan) : new Dictionary<string, int>();
                int deKits = deKitsGrupo.Values.Sum();
                if (deKits > 0)
                {
                    causas = ClasificadorCausasModoServicio.ClasificarLinea(producto, Constantes.Almacenes.ALGETE, cantidad - deKits, datosProducto, hoy);
                }
                List<KeyValuePair<string, int>> porKit = deKitsGrupo.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList();

                // NestoAPI#606 (packs montables, 18/11/26, caso 44376): lo que sigue faltando de un pack se MONTA en Algete si sus componentes
                // están libres allí (antes que traer el pack de una tienda). El resto se vuelve a clasificar sin esas unidades.
                bool esPack = montaje != null && montaje.EsMontable(producto);
                int montados = esPack ? montaje.Montar(producto, causas.Faltan) : 0;
                if (montados > 0)
                {
                    causas = ClasificadorCausasModoServicio.ClasificarLinea(producto, Constantes.Almacenes.ALGETE, cantidad - deKits - montados, datosProducto, hoy);
                }
                // Lo que de un pack queda sin fecha depende de sus componentes: cada uno con sus propias reglas (tienda, proveedor, sin stock).
                int conComponentes = 0;
                List<LineaFechaEntregaAgencia> componentesQueFaltan = null;
                int packsSinFecha = causas.SobrePedido + causas.SinFecha;
                if (esPack && packsSinFecha > 0)
                {
                    List<ComponenteKitFechaEntregaAgencia> faltanComponentes = montaje.Faltan(producto, packsSinFecha);
                    if (faltanComponentes.Any())
                    {
                        conComponentes = packsSinFecha;
                        componentesQueFaltan = RepartirComponentes(faltanComponentes, datos, tiendas, hoy, grupo.First().FechaEntrega);
                    }
                }

                int libres = causas.Libres;
                int paraTiendas = causas.Tiendas;
                // Promesa en riesgo, pedido 930942 (19/11/26): lo que YA viene de camino a Algete en una reposición terminada va antes que lo
                // libre de las tiendas (llega antes que cualquier reposición nueva: «ya vienen de camino y salen el laborable siguiente»,
                // Carlos 13/10/26). Antes se cogía primero lo libre de las tiendas y la unidad que Alcobendas acababa de mandar se daba por
                // «tiene que venir de Reina» con la siguiente reposición de Reina.
                List<ReposicionEnCaminoAlgete> porReposicion = TomarEnCaminoAAlgete(datos, producto, causas.Libres, ref paraTiendas);
                var porTienda = new List<KeyValuePair<string, int>>();
                foreach (string tienda in tiendas)
                {
                    string clave = ResumenStocksProductos.Clave(producto, tienda);
                    int libresTienda = Math.Max(0, ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, clave)
                        - ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, clave));
                    int unidades = Math.Min(paraTiendas, libresTienda);
                    if (unidades > 0)
                    {
                        porTienda.Add(new KeyValuePair<string, int>(tienda, unidades));
                        paraTiendas -= unidades;
                    }
                }
                // Incidencia 1688 (pedido 933092, 15/12/26): lo que va de camino A una tienda (Algete → Reina) no está «de camino a Algete»:
                // tiene que llegar a la tienda y volver con su reposición. Solo lo que la tienda no necesita para lo suyo.
                List<ReposicionHaciaTienda> haciaTiendas = TomarHaciaTiendas(datos, producto, tiendas, ref paraTiendas);
                // Lo que queda no se sabe situar (no viene a Algete ni va a una tienda): el motor lo deja sin fecha.
                int enCamino = paraTiendas;
                int delProveedor = causas.EnCamino;
                string motivoSinFecha = causas.SobrePedido > 0
                    ? "es un producto sobre pedido y aún no hay pedido al proveedor que lo cubra"
                    : null;
                // NestoAPI#853: lo que va sin fecha porque el pedido a proveedor que lo cubre está previsto a más de 15 días
                // (ClasificadorCausasModoServicio.DIAS_MAXIMOS_EN_CAMINO: esa regla NO cambia, decide el modo de servir). Antes decía
                // «no hay stock ni fecha de llegada» (o «aún no hay pedido»), que era falso: ahora lo dice y lleva una fecha orientativa.
                DateTime? previstaLejana = PrevistaLejana(datosProducto, causas, hoy);
                int? pedidoLejano = previstaLejana.HasValue ? PedidoProveedor(datos, producto, previstaLejana) : null;
                if (previstaLejana.HasValue)
                {
                    motivoSinFecha = TextosCertezaFechaEntrega.MotivoPedidoLejano(pedidoLejano, previstaLejana.Value,
                        d => CalculadoraFechaEntregaAgencia.Dia(d, hoy));
                }
                string empresaProveedor = EmpresaProveedor(datos, producto, previstaLejana ?? causas.FechaPrevista);
                // Incidencia 1750: lo que hay (o viene) se lo llevan pedidos anteriores; solo con la adjudicación por antigüedad.
                if (porAntiguedad != null && motivoSinFecha == null && causas.SinFecha > 0
                    && porAntiguedad.HayParaAnteriores(datosProducto, causas))
                {
                    motivoSinFecha = MOTIVO_PARA_PEDIDOS_ANTERIORES;
                }

                foreach (LineaPedidoFechaEntregaAgencia linea in grupo.OrderByDescending(l => l.YaEnPicking))
                {
                    int resto = linea.Cantidad;
                    int Tomar(ref int bolsa)
                    {
                        int tomadas = Math.Min(resto, bolsa);
                        bolsa -= tomadas;
                        resto -= tomadas;
                        return tomadas;
                    }
                    int TomarPropias(int unidades)
                    {
                        return Tomar(ref unidades);
                    }

                    var repartida = new LineaFechaEntregaAgencia
                    {
                        Producto = producto,
                        Cantidad = linea.Cantidad,
                        BaseImponible = linea.BaseImponible,
                        FechaEntrega = linea.FechaEntrega,
                        YaEnPicking = linea.YaEnPicking,
                        EnAlgete = enAlgetePorAntiguedad == null ? Tomar(ref libres) : TomarPropias(EnAlgete(enAlgetePorAntiguedad, linea)),
                        FechaProveedor = causas.FechaPrevista,
                        PedidoProveedor = PedidoProveedor(datos, producto, causas.FechaPrevista),
                        MotivoSinFecha = motivoSinFecha,
                        EmpresaProveedor = empresaProveedor,
                        FechaProveedorLejana = previstaLejana,
                        PedidoProveedorLejano = pedidoLejano
                    };
                    for (int i = 0; i < porKit.Count && resto > 0; i++)
                    {
                        int bolsa = porKit[i].Value;
                        int unidades = Tomar(ref bolsa);
                        porKit[i] = new KeyValuePair<string, int>(porKit[i].Key, bolsa);
                        if (unidades > 0)
                        {
                            repartida.DeKits[porKit[i].Key] = unidades;
                        }
                    }
                    repartida.Montaje = Tomar(ref montados);
                    int deReposiciones = 0;
                    for (int i = 0; i < porReposicion.Count && resto > 0; i++)
                    {
                        int bolsa = porReposicion[i].Unidades;
                        int unidades = Tomar(ref bolsa);
                        porReposicion[i].Unidades = bolsa;
                        if (unidades > 0)
                        {
                            repartida.EnCaminoReposiciones.Add(new ReposicionEnCaminoAlgete
                            {
                                Producto = producto,
                                Traspaso = porReposicion[i].Traspaso,
                                Tienda = porReposicion[i].Tienda,
                                Unidades = unidades,
                                Terminada = porReposicion[i].Terminada,
                                Puntual = porReposicion[i].Puntual
                            });
                            deReposiciones += unidades;
                        }
                    }
                    for (int i = 0; i < porTienda.Count && resto > 0; i++)
                    {
                        int bolsa = porTienda[i].Value;
                        int unidades = Tomar(ref bolsa);
                        porTienda[i] = new KeyValuePair<string, int>(porTienda[i].Key, bolsa);
                        if (unidades > 0)
                        {
                            repartida.EnTiendas[porTienda[i].Key] = unidades;
                        }
                    }
                    for (int i = 0; i < haciaTiendas.Count && resto > 0; i++)
                    {
                        int bolsa = haciaTiendas[i].Unidades;
                        int unidades = Tomar(ref bolsa);
                        haciaTiendas[i].Unidades = bolsa;
                        if (unidades > 0)
                        {
                            repartida.HaciaTiendas.Add(new ReposicionHaciaTienda
                            {
                                Producto = producto,
                                Traspaso = haciaTiendas[i].Traspaso,
                                Origen = haciaTiendas[i].Origen,
                                Tienda = haciaTiendas[i].Tienda,
                                Unidades = unidades,
                                Terminada = haciaTiendas[i].Terminada
                            });
                        }
                    }
                    repartida.EnCaminoDeTiendas = deReposiciones + Tomar(ref enCamino);
                    repartida.DelProveedor = Tomar(ref delProveedor);
                    repartida.MontajeConComponentes = Tomar(ref conComponentes);
                    if (repartida.MontajeConComponentes > 0)
                    {
                        repartida.ComponentesMontaje = componentesQueFaltan;
                    }
                    repartidas[linea] = repartida;
                }
            }

            return deAlgete.Select(l => repartidas[l]).ToList();
        }

        /// <summary>
        /// NestoAPI#606 (kits, Carlos 13/10/26): los kits libres en Algete que se pueden desmontar para cubrir lo que falta.
        /// <list type="bullet">
        /// <item>Cuenta CUALQUIER kit que lleve el producto (no solo las cajas de individuales), aunque al desmontarlo queden
        /// sueltos otros componentes (decisión de Carlos).</item>
        /// <item>Kits libres = stock del kit en Algete − lo que deben del kit los demás pedidos − lo que pide del kit este mismo
        /// pedido (lo mismo que las libres de cualquier producto).</item>
        /// <item>Los demás pedidos van primero: lo que ya deben de un componente por encima de su stock en Algete (como la
        /// «deuda previa» del proveedor en <see cref="ClasificadorCausasModoServicio"/>) se cubre antes con los kits.</item>
        /// <item>Al desmontar un kit salen TODOS sus componentes: lo que sobre de un kit ya desmontado se usa antes de desmontar
        /// otro (dos productos del pedido que van en el mismo kit no desmontan dos).</item>
        /// <item>Entre varios kits, primero el que más unidades del producto lleva (menos kits que desmontar).</item>
        /// </list>
        /// </summary>
        internal class BolsaKitsAlgete
        {
            private readonly Dictionary<string, List<ComponenteKitFechaEntregaAgencia>> componentesPorKit;
            private readonly Dictionary<string, int> kitsLibres = new Dictionary<string, int>();
            private readonly Dictionary<string, int> sueltos = new Dictionary<string, int>();

            public BolsaKitsAlgete(DatosSombraModoServicio datos, IEnumerable<LineaPedidoFechaEntregaAgencia> lineasAlgete)
            {
                List<ComponenteKitFechaEntregaAgencia> filas = (datos.Kits ?? new List<ComponenteKitFechaEntregaAgencia>())
                    .Where(k => k != null && !string.IsNullOrWhiteSpace(k.Kit) && !string.IsNullOrWhiteSpace(k.Componente) && k.Cantidad > 0)
                    .ToList();
                componentesPorKit = filas
                    .GroupBy(k => ResumenStocksProductos.Clave(k.Kit))
                    .ToDictionary(g => g.Key, g => g.ToList());
                List<LineaPedidoFechaEntregaAgencia> lineas = lineasAlgete.ToList();
                foreach (string kit in componentesPorKit.Keys)
                {
                    string clave = ResumenStocksProductos.Clave(kit, Constantes.Almacenes.ALGETE);
                    int delPedido = lineas.Where(l => ResumenStocksProductos.Clave(l.Producto) == kit).Sum(l => l.Cantidad);
                    kitsLibres[kit] = Math.Max(0, ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, clave)
                        - ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, clave) - delPedido);
                }
                foreach (string producto in lineas.Select(l => ResumenStocksProductos.Clave(l.Producto)).Distinct())
                {
                    string clave = ResumenStocksProductos.Clave(producto, Constantes.Almacenes.ALGETE);
                    int deudaPrevia = ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, clave)
                        - ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, clave);
                    if (deudaPrevia > 0)
                    {
                        _ = Tomar(producto, deudaPrevia);
                    }
                }
            }

            /// <summary>Hasta <paramref name="unidades"/> del producto sacadas de kits: kit → unidades.</summary>
            public Dictionary<string, int> Tomar(string producto, int unidades)
            {
                var tomadas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                string claveProducto = ResumenStocksProductos.Clave(producto);
                List<ComponenteKitFechaEntregaAgencia> conProducto = componentesPorKit.Values
                    .SelectMany(c => c)
                    .Where(c => ResumenStocksProductos.Clave(c.Componente) == claveProducto && ResumenStocksProductos.Clave(c.Kit) != claveProducto)
                    .OrderByDescending(c => c.Cantidad)
                    .ThenBy(c => c.Kit, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                int resto = unidades;

                void Usar(string kit, int disponibles)
                {
                    int usadas = Math.Min(resto, disponibles);
                    if (usadas <= 0)
                    {
                        return;
                    }
                    string claveSuelto = ResumenStocksProductos.Clave(kit, claveProducto);
                    sueltos[claveSuelto] = ResumenStocksProductos.Valor(sueltos, claveSuelto) - usadas;
                    tomadas[kit] = (tomadas.TryGetValue(kit, out int ya) ? ya : 0) + usadas;
                    resto -= usadas;
                }

                // Primero lo que sobró de kits ya desmontados.
                foreach (ComponenteKitFechaEntregaAgencia componente in conProducto)
                {
                    Usar(componente.Kit.Trim(), ResumenStocksProductos.Valor(sueltos, ResumenStocksProductos.Clave(componente.Kit, claveProducto)));
                }
                foreach (ComponenteKitFechaEntregaAgencia componente in conProducto)
                {
                    if (resto <= 0)
                    {
                        break;
                    }
                    string kit = ResumenStocksProductos.Clave(componente.Kit);
                    int libres = ResumenStocksProductos.Valor(kitsLibres, kit);
                    int aDesmontar = Math.Min(libres, (resto + componente.Cantidad - 1) / componente.Cantidad);
                    if (aDesmontar <= 0)
                    {
                        continue;
                    }
                    kitsLibres[kit] = libres - aDesmontar;
                    foreach (ComponenteKitFechaEntregaAgencia otro in componentesPorKit[kit])
                    {
                        string claveSuelto = ResumenStocksProductos.Clave(kit, otro.Componente);
                        sueltos[claveSuelto] = ResumenStocksProductos.Valor(sueltos, claveSuelto) + aDesmontar * otro.Cantidad;
                    }
                    Usar(componente.Kit.Trim(), ResumenStocksProductos.Valor(sueltos, ResumenStocksProductos.Clave(componente.Kit, claveProducto)));
                }
                return tomadas;
            }
        }

        /// <summary>
        /// NestoAPI#606 (packs montables): los componentes que faltan en Algete para montar un pack, repartidos con las MISMAS reglas que
        /// cualquier producto (tiendas, en camino, proveedor, sin fecha), sin nada libre en Algete (lo libre ya cuenta para el montaje) y sin
        /// kits (un solo nivel). Con su nombre, para el texto.
        /// </summary>
        private static List<LineaFechaEntregaAgencia> RepartirComponentes(List<ComponenteKitFechaEntregaAgencia> faltan, DatosSombraModoServicio datos,
            List<string> tiendas, DateTime hoy, DateTime? fechaEntrega)
        {
            List<LineaPedidoFechaEntregaAgencia> virtuales = faltan
                .Select(c => new LineaPedidoFechaEntregaAgencia
                {
                    Producto = c.Componente,
                    Almacen = Constantes.Almacenes.ALGETE,
                    Cantidad = c.Cantidad,
                    BaseImponible = 1,
                    FechaEntrega = fechaEntrega
                })
                .ToList();
            var sinNadaEnAlgete = virtuales.ToDictionary(v => v, v => 0);
            var libresAlgete = new Dictionary<string, int>();
            foreach (LineaPedidoFechaEntregaAgencia v in virtuales)
            {
                string clave = ResumenStocksProductos.Clave(v.Producto, Constantes.Almacenes.ALGETE);
                libresAlgete[ResumenStocksProductos.Clave(v.Producto)] = Math.Max(0, ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, clave)
                    - ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, clave));
            }
            List<LineaFechaEntregaAgencia> repartidas = Repartir(virtuales, datos, tiendas, hoy, sinNadaEnAlgete, conKits: false, descontarDisponible: libresAlgete);
            foreach (LineaFechaEntregaAgencia componente in repartidas)
            {
                componente.Nombre = datos.Nombres.TryGetValue(ResumenStocksProductos.Clave(componente.Producto), out string nombre) ? nombre?.Trim() : null;
            }
            return repartidas;
        }

        /// <summary>
        /// Promesa en riesgo (pedido 930942, 19/11/26): de lo que hay que traer de fuera de Algete (<paramref name="paraTiendas"/>, que ya
        /// cuenta lo de camino en el disponible de todas las sedes), lo que cubren las reposiciones terminadas que vienen de camino a Algete,
        /// por traspaso (la más antigua primero) y con su tienda. Antes se lo llevan los demás pedidos que ya deben en Algete más de lo que hay
        /// (lo pendiente de los demás − lo que queda en Algete tras las libres de este pedido): para ellos se generaron las reposiciones más
        /// antiguas. Descuenta lo cubierto de <paramref name="paraTiendas"/>. Puro: no toca <paramref name="datos"/>.
        /// </summary>
        internal static List<ReposicionEnCaminoAlgete> TomarEnCaminoAAlgete(DatosSombraModoServicio datos, string producto, int libresDelPedido,
            ref int paraTiendas)
        {
            var tomadas = new List<ReposicionEnCaminoAlgete>();
            if (paraTiendas <= 0 || datos?.EnCaminoAAlgete == null || !datos.EnCaminoAAlgete.Any())
            {
                return tomadas;
            }
            string claveProducto = ResumenStocksProductos.Clave(producto);
            string claveAlgete = ResumenStocksProductos.Clave(producto, Constantes.Almacenes.ALGETE);
            int quedaEnAlgete = Math.Max(0, ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, claveAlgete) - Math.Max(0, libresDelPedido));
            int deudaOtros = Math.Max(0, ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, claveAlgete) - quedaEnAlgete);
            foreach (ReposicionEnCaminoAlgete reposicion in datos.EnCaminoAAlgete
                .Where(r => r != null && r.Unidades > 0 && ResumenStocksProductos.Clave(r.Producto) == claveProducto)
                .OrderBy(r => r.Traspaso))
            {
                if (paraTiendas <= 0)
                {
                    break;
                }
                int unidades = reposicion.Unidades;
                int deOtros = Math.Min(unidades, deudaOtros);
                deudaOtros -= deOtros;
                unidades -= deOtros;
                int paraEste = Math.Min(unidades, paraTiendas);
                if (paraEste <= 0)
                {
                    continue;
                }
                paraTiendas -= paraEste;
                tomadas.Add(new ReposicionEnCaminoAlgete
                {
                    Producto = reposicion.Producto?.Trim(),
                    Traspaso = reposicion.Traspaso,
                    Tienda = reposicion.Tienda?.Trim(),
                    Unidades = paraEste,
                    Terminada = reposicion.Terminada,
                    Puntual = reposicion.Puntual
                });
            }
            return tomadas;
        }

        /// <summary>
        /// Incidencia 1688 (pedido 933092, 15/12/26): de lo que hay que traer de fuera de Algete y no está libre en las tiendas
        /// (<paramref name="paraTiendas"/>), lo que va de camino A una tienda en una reposición terminada (<see cref="DatosSombraModoServicio.EnCaminoATiendas"/>),
        /// tienda a tienda en el orden dado y por traspaso. De cada tienda, solo lo que no necesita para lo suyo: libres con lo que le llega
        /// (stock + de camino − sus pendientes) menos las libres que ya tenía (esas ya se han cogido). Descuenta lo cubierto. Puro: no toca
        /// <paramref name="datos"/>.
        /// </summary>
        internal static List<ReposicionHaciaTienda> TomarHaciaTiendas(DatosSombraModoServicio datos, string producto, IEnumerable<string> tiendas,
            ref int paraTiendas)
        {
            var tomadas = new List<ReposicionHaciaTienda>();
            if (paraTiendas <= 0 || datos?.EnCaminoATiendas == null || !datos.EnCaminoATiendas.Any())
            {
                return tomadas;
            }
            string claveProducto = ResumenStocksProductos.Clave(producto);
            foreach (string tienda in tiendas ?? TIENDAS)
            {
                if (paraTiendas <= 0)
                {
                    break;
                }
                string codigo = tienda?.Trim().ToUpperInvariant();
                List<ReposicionHaciaTienda> deLaTienda = datos.EnCaminoATiendas
                    .Where(r => r != null && r.Unidades > 0 && ResumenStocksProductos.Clave(r.Producto) == claveProducto
                        && string.Equals(r.Tienda?.Trim(), codigo, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r => r.Traspaso)
                    .ToList();
                if (!deLaTienda.Any())
                {
                    continue;
                }
                string clave = ResumenStocksProductos.Clave(producto, codigo);
                int stock = ResumenStocksProductos.Valor(datos.Resumen.StockAlmacen, clave);
                int pendientes = ResumenStocksProductos.Valor(datos.Resumen.PendienteEntregarAlmacen, clave);
                int libresConCamino = Math.Max(0, stock + deLaTienda.Sum(r => r.Unidades) - pendientes);
                int libresAntes = Math.Max(0, stock - pendientes);
                int libres = Math.Min(paraTiendas, libresConCamino - libresAntes);
                foreach (ReposicionHaciaTienda reposicion in deLaTienda)
                {
                    if (libres <= 0)
                    {
                        break;
                    }
                    int unidades = Math.Min(libres, reposicion.Unidades);
                    libres -= unidades;
                    paraTiendas -= unidades;
                    tomadas.Add(new ReposicionHaciaTienda
                    {
                        Producto = reposicion.Producto?.Trim(),
                        Traspaso = reposicion.Traspaso,
                        Origen = reposicion.Origen?.Trim(),
                        Tienda = codigo,
                        Unidades = unidades,
                        Terminada = reposicion.Terminada
                    });
                }
            }
            return tomadas;
        }

        /// <summary>
        /// Incidencia 1750 (corte 1): la adjudicación por antigüedad de las líneas de un grupo (mismo producto, Algete) traducida a lo que
        /// <see cref="ClasificadorCausasModoServicio.ClasificarLinea"/> sabe leer. El clasificador da a las tiendas «disponible de todas las sedes −
        /// libres» y al proveedor lo que llega menos «−disponible» (la deuda de los demás). Antes ese disponible restaba lo pendiente de TODOS los
        /// demás sin orden: con una unidad en una tienda y dos pedidos de Algete, a los dos les salía 0 y «sin fecha» (1750); con una compra de 1
        /// y dos pedidos esperando, igual. Ahora el disponible equivalente es:
        /// <list type="bullet">
        /// <item>si le corresponde algo fuera de Algete: libres + lo que le corresponde fuera (tiendas y de camino; deuda 0);</item>
        /// <item>si no, y las anteriores necesitan más de lo que hay: −deuda de las anteriores (lo primero que llegue es para ellas);</item>
        /// <item>si no: las libres (ni tiendas ni deuda).</item>
        /// </list>
        /// Las dos cosas no pueden pasar a la vez: si a la primera línea le toca algo del montón, las anteriores ya están cubiertas. La deuda es la
        /// de la línea más antigua del grupo (la que menos tiene delante). Puro.
        /// </summary>
        internal class AdjudicacionGrupo
        {
            public int Pool { get; private set; }
            public int Libres { get; private set; }
            public int FueraDeAlgete { get; private set; }
            public int DeudaAnteriores { get; private set; }

            public int DisponibleTodosEquivalente =>
                FueraDeAlgete > 0 ? Libres + FueraDeAlgete
                : DeudaAnteriores > 0 ? -DeudaAnteriores
                : Libres;

            public static AdjudicacionGrupo De(IEnumerable<Stocks.AdjudicacionLineaStock> lineas, int libres)
            {
                List<Stocks.AdjudicacionLineaStock> lista = (lineas ?? Enumerable.Empty<Stocks.AdjudicacionLineaStock>()).Where(a => a != null).ToList();
                return new AdjudicacionGrupo
                {
                    Pool = lista.Any() ? lista.Max(a => a.Pool) : 0,
                    Libres = Math.Max(0, libres),
                    FueraDeAlgete = lista.Sum(a => a.FueraDeAlgete),
                    DeudaAnteriores = lista.Any() ? lista.Min(a => a.DeudaAnteriores) : 0
                };
            }

            /// <summary>
            /// Si lo que falta sin fecha es porque se lo llevan las anteriores: había en el montón más de lo que le ha tocado a este grupo, o hay
            /// pedido al proveedor (cerca) que se comen las anteriores.
            /// </summary>
            public bool HayParaAnteriores(DatosStockCausaModoServicio datos, CausasLineaModoServicio causas)
            {
                return Pool > Libres + FueraDeAlgete || (DeudaAnteriores > 0 && (datos?.PendienteRecibir ?? 0) > causas.EnCamino);
            }
        }

        private static DatosStockCausaModoServicio ConDisponibleTodos(DatosStockCausaModoServicio datos, int disponibleTodos)
        {
            return new DatosStockCausaModoServicio
            {
                StockAlmacen = datos.StockAlmacen,
                PendientesAlmacen = datos.PendientesAlmacen,
                DisponibleTodos = disponibleTodos,
                EstadoProducto = datos.EstadoProducto,
                PendienteRecibir = datos.PendienteRecibir,
                FechaPrevista = datos.FechaPrevista
            };
        }

        /// <summary>NestoAPI#730: lo que le toca a la línea en Algete por antigüedad (nunca más que su cantidad).</summary>
        private static int EnAlgete(IReadOnlyDictionary<LineaPedidoFechaEntregaAgencia, int> enAlgete, LineaPedidoFechaEntregaAgencia linea)
        {
            return enAlgete.TryGetValue(linea, out int unidades) ? Math.Max(0, Math.Min(linea.Cantidad, unidades)) : 0;
        }

        /// <summary>
        /// NestoAPI#730: los datos del producto con las libres de Algete fijadas a <paramref name="libres"/> (stock = libres, sin
        /// pendientes), para que <see cref="ClasificadorCausasModoServicio.ClasificarLinea"/> las dé tal cual. El disponible de
        /// todas las sedes, lo pedido al proveedor y el estado del producto no cambian.
        /// </summary>
        private static DatosStockCausaModoServicio ConLibresEnAlgete(DatosStockCausaModoServicio datos, int libres)
        {
            datos = datos ?? new DatosStockCausaModoServicio();
            return new DatosStockCausaModoServicio
            {
                StockAlmacen = libres,
                PendientesAlmacen = 0,
                DisponibleTodos = datos.DisponibleTodos,
                EstadoProducto = datos.EstadoProducto,
                PendienteRecibir = datos.PendienteRecibir,
                FechaPrevista = datos.FechaPrevista
            };
        }

        /// <summary>
        /// NestoAPI#853: la prevista del pedido a proveedor enviado que cubriría lo que falta pero no cuenta como «llega en días» por estar a
        /// más de <see cref="ClasificadorCausasModoServicio.DIAS_MAXIMOS_EN_CAMINO"/> días. Null si no hay, si no cubre nada (lo que llega lo
        /// consumen antes los pedidos que ya esperan) o si no queda nada sin fecha.
        /// </summary>
        internal static DateTime? PrevistaLejana(DatosStockCausaModoServicio datos, CausasLineaModoServicio causas, DateTime hoy)
        {
            if (datos?.FechaPrevista == null || causas == null || causas.EnCamino > 0 || causas.SobrePedido + causas.SinFecha <= 0)
            {
                return null;
            }
            if (datos.FechaPrevista.Value.Date <= hoy.Date.AddDays(ClasificadorCausasModoServicio.DIAS_MAXIMOS_EN_CAMINO))
            {
                return null;
            }
            int deudaPrevia = Math.Max(0, -datos.DisponibleTodos);
            return datos.PendienteRecibir - deudaPrevia > 0 ? datos.FechaPrevista.Value.Date : (DateTime?)null;
        }

        /// <summary>NestoAPI#853: la empresa del pedido a proveedor de esa fecha prevista (la 1 o la espejo).</summary>
        private static string EmpresaProveedor(DatosSombraModoServicio datos, string producto, DateTime? fechaPrevista)
        {
            return fechaPrevista.HasValue
                && datos.EmpresaCompraPrevista.TryGetValue(ResumenStocksProductos.Clave(producto, Constantes.Almacenes.ALGETE), out string empresa)
                ? empresa?.Trim()
                : null;
        }

        /// <summary>NestoAPI#606 (correo del pedido): el pedido a proveedor de la fecha prevista más temprana de Algete.</summary>
        private static int? PedidoProveedor(DatosSombraModoServicio datos, string producto, DateTime? fechaPrevista)
        {
            return fechaPrevista.HasValue
                && datos.PedidoCompraPrevisto.TryGetValue(ResumenStocksProductos.Clave(producto, Constantes.Almacenes.ALGETE), out int pedido)
                ? pedido
                : (int?)null;
        }
    }
}
