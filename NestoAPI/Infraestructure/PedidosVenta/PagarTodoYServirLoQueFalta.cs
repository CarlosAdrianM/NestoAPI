using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.ValidadoresServirJunto;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1564 (Carlos 10/12/26): en una tienda, la clienta paga TODO el pedido, se lleva lo que hay y lo que falta se le sirve
    /// cuando haya: por ruta desde Algete o recogiéndolo en la tienda. Las dos formas de entrega.
    /// </summary>
    public static class EntregasLoQueFalta
    {
        /// <summary>Se le envía por ruta desde Algete: la nota de entrega nace en ALG, con fecha y «servir en cuanto haya stock».</summary>
        public const string RUTA = "Ruta";

        /// <summary>Lo recoge en la tienda: la nota de entrega se queda en el almacén de la tienda y le llega en la reposición de Algete.</summary>
        public const string RECOGE_EN_TIENDA = "RecogeEnTienda";

        /// <summary>«Ruta» o «RecogeEnTienda» (sin distinguir mayúsculas); null si no es ninguna.</summary>
        public static string Normalizar(string entrega)
        {
            string limpia = entrega?.Trim();
            if (string.Equals(limpia, RUTA, StringComparison.OrdinalIgnoreCase))
            {
                return RUTA;
            }
            return string.Equals(limpia, RECOGE_EN_TIENDA, StringComparison.OrdinalIgnoreCase) ? RECOGE_EN_TIENDA : null;
        }
    }

    /// <summary>Novedad 1564: cuerpo de POST api/PedidosVenta/{empresa}/{pedido}/PagarTodoYServirLoQueFalta.</summary>
    public class PeticionPagarTodoYServirLoQueFaltaDTO
    {
        /// <summary>«Ruta» o «RecogeEnTienda».</summary>
        public string Entrega { get; set; }

        /// <summary>Null o true (por defecto): solo calcula y dice qué pasaría. False: lo escribe.</summary>
        public bool? Ensayo { get; set; }

        /// <summary>
        /// Novedad 1711 (Carlos 17/12/26), opcional y aditiva: las líneas (o unidades) que la clienta NO se lleva hoy aunque haya stock en
        /// la tienda. Se suman a lo que falta por stock sin contar dos veces (Queda = máximo entre lo que falta y lo que no se lleva). Sin
        /// ella (null o vacía), exactamente lo de antes.
        /// </summary>
        public List<LineaNoSeLlevaHoyDTO> NoSeLlevaHoy { get; set; }
    }

    /// <summary>Novedad 1711: una línea que la clienta no se lleva hoy.</summary>
    public class LineaNoSeLlevaHoyDTO
    {
        /// <summary>El Nº de orden de la línea (viva) del pedido.</summary>
        public int NumeroOrden { get; set; }

        /// <summary>Las unidades que no se lleva (entre 1 y la cantidad de la línea); null = toda la línea.</summary>
        public int? Unidades { get; set; }
    }

    /// <summary>Novedad 1564: una línea del pedido, con lo que se lleva hoy y lo que queda.</summary>
    public class LineaPagarTodoYServirLoQueFaltaDTO
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        /// <summary>Lo disponible en la tienda para esta línea (después de lo que ya gastan las anteriores del mismo producto).</summary>
        public int Disponible { get; set; }
        /// <summary>Lo que se lleva hoy (se entrega con el albarán).</summary>
        public int SeLleva { get; set; }
        /// <summary>Lo que queda (= el Recoger de la línea: se factura, no se entrega con el albarán).</summary>
        public int Queda { get; set; }
        /// <summary>
        /// Novedad 1711: de lo que queda, las unidades que la clienta no se lleva hoy aunque HAY stock en la tienda (0 sin la lista). Con
        /// «Recoge en tienda» se quedan en la tienda para cuando venga; con «Ruta» salen de Algete con lo demás, todo junto.
        /// </summary>
        public int NoSeLleva { get; set; }
        /// <summary>Novedad 1711: de lo que queda, lo que falta porque no hay stock en la tienda (= Queda − NoSeLleva; sin la lista, = Queda).</summary>
        public int Falta => Queda - NoSeLleva;
        /// <summary>El Recoger que tenía la línea antes.</summary>
        public int RecogerAntes { get; set; }
        /// <summary>
        /// Novedad 1711, solo «RecogeEnTienda» y si queda algo: true si en Algete hay disponible para lo que queda del producto (llega en la
        /// siguiente reposición), false si no; null si no aplica o no se pudo comprobar.
        /// </summary>
        public bool? EnAlgete { get; set; }
        /// <summary>Novedad 1711: lo que queda no está en Algete: depende de una compra.</summary>
        public bool PendienteDeCompra { get; set; }
        /// <summary>Novedad 1711: la llegada prevista a Algete del pedido de compra (aproximada); null sin compra con fecha.</summary>
        public DateTime? LlegadaCompraAlgete { get; set; }
    }

    /// <summary>Novedad 1564: respuesta del ensayo y de la escritura.</summary>
    public class ResultadoPagarTodoYServirLoQueFaltaDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public bool Ensayo { get; set; }
        public string Entrega { get; set; }
        /// <summary>El almacén de la tienda (ALC, REI).</summary>
        public string Almacen { get; set; }
        /// <summary>«Alcobendas», «Reina».</summary>
        public string Tienda { get; set; }
        /// <summary>La ruta con la que saldrá la nota de entrega (solo por ruta: la de la ficha del cliente).</summary>
        public string RutaNota { get; set; }
        /// <summary>
        /// Solo «RecogeEnTienda»: el día previsto en que llega a la tienda TODO lo que falta = la próxima reposición de Algete a la tienda.
        /// Novedad 1711: null si no se sabe, si algo depende de una compra (no está en Algete) o si no se pudo comprobar el stock de Algete.
        /// </summary>
        public DateTime? LlegadaEstimada { get; set; }
        /// <summary>Novedad 1711, solo «RecogeEnTienda»: la próxima reposición de Algete a la tienda, la haya para todo o no (null si no se sabe).</summary>
        public DateTime? ProximaReposicion { get; set; }
        /// <summary>Novedad 1711: algo de lo que falta no está en Algete y depende de una compra.</summary>
        public bool HayPendienteDeCompra { get; set; }
        public int UnidadesSeLleva { get; set; }
        public int UnidadesQuedan { get; set; }
        public List<LineaPagarTodoYServirLoQueFaltaDTO> Lineas { get; set; } = new List<LineaPagarTodoYServirLoQueFaltaDTO>();
        /// <summary>De usted: en el ensayo, para confirmar; de verdad, lo que se ha hecho y qué hacer después.</summary>
        public string Mensaje { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>Novedad 1564: una línea tal como se lee de la BD (lo que necesita la regla).</summary>
    public class LineaRecogerTienda
    {
        public int NumeroOrden { get; set; }
        public byte? TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public short? Cantidad { get; set; }
        public short Estado { get; set; }
        public int? Picking { get; set; }
        public int? Albaran { get; set; }
        public bool YaFacturado { get; set; }
        public string Almacen { get; set; }
        public int Recoger { get; set; }
    }

    /// <summary>Novedad 1564: el pedido tal como se lee de la BD.</summary>
    public class PedidoRecogerTienda
    {
        public string Empresa { get; set; }
        public int Numero { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public bool NotaEntrega { get; set; }
        public string Ruta { get; set; }
        public byte? ModoFacturacion { get; set; }
        public List<LineaRecogerTienda> Lineas { get; set; } = new List<LineaRecogerTienda>();
    }

    /// <summary>
    /// Novedad 1564: el stock de un producto en el almacén de la tienda y lo pendiente de entregar allí (TODOS los pedidos vivos, también
    /// este), los dos números del criterio de <see cref="GestorStocks.ColorStock(string, string)"/>.
    /// </summary>
    public class StockTiendaProducto
    {
        public int Stock { get; set; }
        public int PendientesAlmacen { get; set; }
    }

    /// <summary>Novedad 1564: lo que decide la regla. Estado 200 = se puede (con las líneas), otro = error con su motivo.</summary>
    public class DecisionRecogerTienda
    {
        public int Estado { get; set; } = 200;
        public string Motivo { get; set; }
        public string Almacen { get; set; }
        public List<LineaPagarTodoYServirLoQueFaltaDTO> Lineas { get; set; } = new List<LineaPagarTodoYServirLoQueFaltaDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
        /// <summary>
        /// Novedad 1711 (<see cref="ReglaLoQueFaltaEnAlgete"/>): null = no se ha mirado Algete (por ruta, o quien no lo clasifica: texto de
        /// siempre), true = comprobado, false = no se pudo leer (no se promete fecha).
        /// </summary>
        public bool? AlgeteComprobado { get; set; }
        public int UnidadesSeLleva => Lineas.Sum(l => l.SeLleva);
        public int UnidadesQuedan => Lineas.Sum(l => l.Queda);
        /// <summary>Novedad 1711: lo que no se lleva hoy habiendo stock en la tienda.</summary>
        public int UnidadesNoSeLleva => Lineas.Sum(l => l.NoSeLleva);
        /// <summary>Novedad 1711: la lista de la petición ya validada, con las unidades de cada línea (para el rastro); vacía sin ella.</summary>
        public List<LineaNoSeLlevaHoyDTO> NoSeLlevaPedido { get; set; } = new List<LineaNoSeLlevaHoyDTO>();
    }

    /// <summary>
    /// Novedad 1564: la entrega elegida, guardada en el rastro de Modificaciones (Tabla «PedidoRecogerTienda»). La lee
    /// <see cref="CreadorNotaEntregaPendiente"/> al hacer el albarán para crear la nota donde toca.
    /// </summary>
    public class EntregaGuardadaRecogerTienda
    {
        public string Entrega { get; set; }
        public string Almacen { get; set; }
        public string RutaNota { get; set; }
        /// <summary>Novedad 1711: null en las elecciones anteriores (la nota, como antes); true comprobado; false no se pudo comprobar.</summary>
        public bool? AlgeteComprobado { get; set; }
        /// <summary>Novedad 1711: lo que no estaba en Algete al pagarlo, con la llegada prevista de su compra.</summary>
        public List<PendienteCompraRecogerTienda> PendientesCompra { get; set; } = new List<PendienteCompraRecogerTienda>();
        /// <summary>
        /// Novedad 1711 («No se lo lleva hoy»): lo que la clienta no se llevó habiendo stock en la tienda, por producto. Vacía en las
        /// elecciones anteriores o sin la lista: la nota, como antes.
        /// </summary>
        public List<NoSeLlevaRecogerTienda> NoSeLleva { get; set; } = new List<NoSeLlevaRecogerTienda>();
    }

    /// <summary>Novedad 1711: un producto que la clienta no se llevó habiendo stock en la tienda (en el rastro, para la nota).</summary>
    public class NoSeLlevaRecogerTienda
    {
        public string Producto { get; set; }
        /// <summary>Las unidades con stock en la tienda que no se llevó.</summary>
        public int Unidades { get; set; }
        /// <summary>Las unidades del mismo producto que faltaban por stock (las que llegan de Algete o de una compra).</summary>
        public int Falta { get; set; }
    }

    /// <summary>
    /// Novedad 1564 (Carlos 10/12/26), LA REGLA (pura). En una tienda, la clienta compra más de lo que hay: se factura y se cobra todo, se
    /// lleva lo que hay y el resto se le sirve cuando haya. La API calcula el <c>Recoger</c> de cada línea (el cliente no manda números):
    /// Recoger = Cantidad − min(Cantidad, disponible en el almacén de la tienda).
    /// <list type="bullet">
    /// <item>PERMITIDO: sin stock suficiente en la tienda, pagar todo, llevarse lo que hay y servir el resto desde Algete por ruta o recogiéndolo
    /// en la tienda.</item>
    /// <item>PROHIBIDO: facturar una cantidad y retenerla para ir sirviéndola cuando la clienta la pida (la regla nunca deja en Recoger lo que
    /// hay en la tienda), y, habiendo stock en la tienda para todo, mandarlo por ruta: eso es un pedido normal de Algete (400).</item>
    /// </list>
    /// Disponible = el criterio de <see cref="GestorStocks.ColorStock(string, string)"/> con un pedido ya grabado: stock del almacén menos lo
    /// pendiente de entregar allí de OTROS pedidos (lo de este se suma de vuelta). Si el pedido lleva el producto en varias líneas, el
    /// disponible lo gastan por orden.
    /// </summary>
    public static class ReglaRecogerTienda
    {
        public const string TABLA_MODIFICACIONES = "PedidoRecogerTienda";

        public const string MENSAJE_HAY_STOCK =
            "Hay stock en la tienda para todo el pedido. Si hay que enviarlo por ruta, hágalo como un pedido del almacén de Algete.";

        public const string MOTIVO_SIN_PERMISO =
            "Usted no puede hacer esto: solo Tiendas, Almacén, Administración, Dirección e Informática.";

        public const string MOTIVO_ENTREGA =
            "Indique cómo se le sirve lo que falta: «Ruta» (se le envía desde Algete) o «RecogeEnTienda» (lo recoge en la tienda).";

        public const string MOTIVO_NOTA_APAGADA =
            "La nota de entrega automática está apagada (parámetro NotaEntregaAutomatica): lo que falta se facturaría y no se crearía la nota " +
            "para entregarlo. Avise a Informática.";

        private static readonly string[] GRUPOS =
        {
            Constantes.GruposSeguridad.TIENDAS,
            Constantes.GruposSeguridad.ALMACEN,
            Constantes.GruposSeguridad.ADMINISTRACION,
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>Los que crean albaranes y facturas en el detalle del pedido (más Dirección e Informática).</summary>
        public static bool PuedeUsar(IPrincipal usuario)
            => usuario != null && GRUPOS.Any(g => usuario.IsInRoleSinDominio(g));

        /// <summary>Línea de producto viva: −1 o 1, cantidad positiva, sin picking, sin albarán y sin facturar.</summary>
        public static bool LineaViva(LineaRecogerTienda l)
            => l != null && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && !string.IsNullOrWhiteSpace(l.Producto)
               && (l.Cantidad ?? 0) > 0
               && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO
               && (l.Picking ?? 0) == 0 && l.Albaran == null && !l.YaFacturado;

        /// <summary>Cuenta en lo pendiente de entregar del almacén (UnidadesPendientesEntregarAlmacen): −1..1 en ese almacén.</summary>
        private static bool CuentaEnPendientes(LineaRecogerTienda l, string almacen)
            => l != null && !string.IsNullOrWhiteSpace(l.Producto)
               && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO
               && string.Equals(l.Almacen?.Trim(), almacen, StringComparison.OrdinalIgnoreCase);

        public static string Clave(string producto) => producto?.Trim().ToUpperInvariant() ?? string.Empty;

        /// <summary>
        /// LA REGLA. <paramref name="stocks"/>: por producto (<see cref="Clave"/>), su stock y lo pendiente en el almacén de la tienda;
        /// un producto que no está = sin stock.
        /// </summary>
        public static DecisionRecogerTienda Decidir(PedidoRecogerTienda pedido, IDictionary<string, StockTiendaProducto> stocks)
            => Decidir(pedido, stocks, null);

        /// <summary>
        /// Novedad 1711: con <paramref name="noSeLlevaHoy"/> (opcional), lo que la clienta no se lleva hoy aunque haya stock: Queda de cada
        /// línea = máximo entre lo que falta por stock y lo que no se lleva (el disponible se reparte como siempre). Cada línea de la lista
        /// tiene que ser una línea viva de ESTE pedido, una sola vez, con entre 1 y su cantidad (sin unidades, toda la línea). Con algo
        /// marcado, el 400 de «hay stock para todo» no aplica. Sin la lista (null o vacía), exactamente lo de antes.
        /// </summary>
        public static DecisionRecogerTienda Decidir(PedidoRecogerTienda pedido, IDictionary<string, StockTiendaProducto> stocks,
            IEnumerable<LineaNoSeLlevaHoyDTO> noSeLlevaHoy)
        {
            if (pedido == null)
            {
                return Error(404, "No existe el pedido.");
            }
            if (pedido.NotaEntrega)
            {
                return Error(400, $"El pedido {pedido.Numero} es una nota de entrega: no se factura. Hágalo en el pedido original.");
            }
            List<LineaRecogerTienda> todas = pedido.Lineas ?? new List<LineaRecogerTienda>();
            List<LineaRecogerTienda> vivas = todas.Where(LineaViva).OrderBy(l => l.NumeroOrden).ToList();
            if (!vivas.Any())
            {
                bool esPresupuesto = todas.Any(l => l?.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Estado == Constantes.EstadosLineaVenta.PRESUPUESTO);
                return Error(400, esPresupuesto
                    ? $"El pedido {pedido.Numero} es un presupuesto: páselo antes a pedido."
                    : $"El pedido {pedido.Numero} no tiene líneas de producto pendientes de servir sin picking ni albarán.");
            }
            List<string> almacenes = vivas.Select(l => l.Almacen?.Trim().ToUpperInvariant()).Distinct().ToList();
            if (almacenes.Count != 1 || !TextosServirJuntoTienda.EsTienda(almacenes[0]))
            {
                return Error(400, $"Esto solo se puede hacer en un pedido de tienda: todas sus líneas pendientes tienen que ser de Alcobendas o de " +
                    $"Reina, y este tiene {string.Join(", ", almacenes.Select(a => string.IsNullOrEmpty(a) ? "(sin almacén)" : a))}.");
            }
            string almacen = almacenes[0];
            string motivoNoSeLleva = ValidarNoSeLlevaHoy(vivas, noSeLlevaHoy, out Dictionary<int, int> noSeLlevaPorLinea);
            if (motivoNoSeLleva != null)
            {
                return Error(400, motivoNoSeLleva);
            }
            var decision = new DecisionRecogerTienda
            {
                Almacen = almacen,
                NoSeLlevaPedido = noSeLlevaPorLinea.OrderBy(kv => kv.Key)
                    .Select(kv => new LineaNoSeLlevaHoyDTO { NumeroOrden = kv.Key, Unidades = kv.Value }).ToList()
            };
            stocks = stocks ?? new Dictionary<string, StockTiendaProducto>();

            foreach (IGrouping<string, LineaRecogerTienda> grupo in vivas.GroupBy(l => Clave(l.Producto)))
            {
                stocks.TryGetValue(grupo.Key, out StockTiendaProducto stock);
                int propias = todas.Where(l => CuentaEnPendientes(l, almacen) && Clave(l.Producto) == grupo.Key).Sum(l => (int)(l.Cantidad ?? 0));
                // Lo que se queda a este pedido: lo que hay menos lo que esperan los demás pedidos de la tienda (las notas de entrega ya hechas,
                // por ejemplo). Las líneas propias que no son vivas (con picking) gastan primero.
                int deOtros = Math.Max(0, (stock?.PendientesAlmacen ?? 0) - propias); // nunca negativo (lecturas en momentos distintos)
                int restante = (stock?.Stock ?? 0) - deOtros;
                restante -= todas.Where(l => CuentaEnPendientes(l, almacen) && !LineaViva(l) && Clave(l.Producto) == grupo.Key)
                    .Sum(l => (int)(l.Cantidad ?? 0));
                foreach (LineaRecogerTienda linea in grupo.OrderBy(l => l.NumeroOrden))
                {
                    int cantidad = linea.Cantidad ?? 0;
                    int disponible = Math.Max(0, restante);
                    int seLleva = Math.Min(cantidad, disponible);
                    restante -= seLleva;
                    // Novedad 1711: lo que no se lleva hoy se suma a lo que falta sin contar dos veces
                    int falta = cantidad - seLleva;
                    noSeLlevaPorLinea.TryGetValue(linea.NumeroOrden, out int noSeLlevaPedido);
                    int queda = Math.Max(falta, noSeLlevaPedido);
                    decision.Lineas.Add(new LineaPagarTodoYServirLoQueFaltaDTO
                    {
                        NumeroOrden = linea.NumeroOrden,
                        Producto = linea.Producto?.Trim(),
                        Texto = linea.Texto?.Trim(),
                        Cantidad = cantidad,
                        Disponible = disponible,
                        SeLleva = cantidad - queda,
                        Queda = queda,
                        NoSeLleva = queda - falta,
                        RecogerAntes = linea.Recoger
                    });
                    if (linea.Estado == Constantes.EstadosLineaVenta.PENDIENTE)
                    {
                        decision.Avisos.Add($"La línea {linea.NumeroOrden} ({linea.Producto?.Trim()}) está pendiente, no en curso: no entrará en el " +
                            "albarán hasta que pase a en curso.");
                    }
                }
            }
            decision.Lineas = decision.Lineas.OrderBy(l => l.NumeroOrden).ToList();
            if (decision.UnidadesQuedan == 0)
            {
                return Error(400, MENSAJE_HAY_STOCK);
            }
            return decision;
        }

        /// <summary>
        /// Novedad 1711: valida la lista de «no se lo lleva hoy». Null si vale (y <paramref name="porLinea"/> con las unidades de cada Nº de
        /// orden; sin unidades, la cantidad entera); si no, el motivo de usted.
        /// </summary>
        internal static string ValidarNoSeLlevaHoy(IEnumerable<LineaRecogerTienda> vivas, IEnumerable<LineaNoSeLlevaHoyDTO> noSeLlevaHoy,
            out Dictionary<int, int> porLinea)
        {
            porLinea = new Dictionary<int, int>();
            var vivasPorOrden = new Dictionary<int, LineaRecogerTienda>();
            foreach (LineaRecogerTienda viva in vivas ?? Enumerable.Empty<LineaRecogerTienda>())
            {
                vivasPorOrden[viva.NumeroOrden] = viva;
            }
            foreach (LineaNoSeLlevaHoyDTO pedida in noSeLlevaHoy ?? Enumerable.Empty<LineaNoSeLlevaHoyDTO>())
            {
                if (pedida == null)
                {
                    continue;
                }
                if (!vivasPorOrden.TryGetValue(pedida.NumeroOrden, out LineaRecogerTienda linea))
                {
                    return $"La línea {pedida.NumeroOrden} no es una línea de producto pendiente de este pedido (sin picking ni albarán): no se " +
                        "puede marcar como «No se lo lleva hoy». Recargue el pedido y vuelva a intentarlo.";
                }
                if (porLinea.ContainsKey(pedida.NumeroOrden))
                {
                    return $"La línea {pedida.NumeroOrden} ({linea.Producto?.Trim()}) está dos veces en «No se lo lleva hoy».";
                }
                int cantidad = linea.Cantidad ?? 0;
                int unidades = pedida.Unidades ?? cantidad;
                if (unidades < 1 || unidades > cantidad)
                {
                    return $"En la línea {pedida.NumeroOrden} ({linea.Producto?.Trim()}) indique entre 1 y {cantidad} unidades que no se lleva hoy.";
                }
                porLinea[pedida.NumeroOrden] = unidades;
            }
            return null;
        }

        public const string MENSAJE_NADA_POR_RUTA =
            "La clienta no se lleva nada y en la tienda hay stock de todo: para enviárselo por ruta, hágalo como un pedido del almacén de Algete. " +
            "Si lo va a recoger en la tienda cuando quiera, elija «Recoge en tienda».";

        /// <summary>
        /// Novedad 1711: por ruta, si la clienta no se lleva NADA y en la tienda hay stock de todo, es un pedido de Algete pagado en la tienda:
        /// lo mismo que el 400 de <see cref="MENSAJE_HAY_STOCK"/> (Carlos 10/12/26). Con algo que falte por stock (como hasta hoy sin stock
        /// ninguno) o con «Recoge en tienda» («pagar todo e ir a recogerlo cuando quiera», Carlos 17/12/26), vale.
        /// </summary>
        public static string MotivoNadaPorRuta(DecisionRecogerTienda d, string entrega)
            => entrega == EntregasLoQueFalta.RUTA && d != null && d.Lineas.Any() && d.UnidadesSeLleva == 0 && d.Lineas.All(l => l.Falta == 0)
                ? MENSAJE_NADA_POR_RUTA
                : null;

        /// <summary>
        /// Por ruta: la ruta de la ficha del cliente es la de la nota. Null si vale; si no, el motivo (sin ruta o de recogida en tienda, que no
        /// es «por ruta»).
        /// </summary>
        public static string MotivoRutaNota(string rutaFicha)
        {
            string ruta = rutaFicha?.Trim();
            if (string.IsNullOrEmpty(ruta))
            {
                return "La ficha del cliente no tiene ruta: para enviárselo por ruta, póngasela antes. Si lo va a recoger en la tienda, elija " +
                    "«Recoge en tienda».";
            }
            if (TiendasRecogida.EsRutaDeRecogida(ruta))
            {
                return $"La ficha del cliente tiene la ruta «{ruta}», que es de recogida en tienda: para enviárselo por ruta, ponga antes en la " +
                    "ficha su ruta de reparto. Si lo va a recoger en la tienda, elija «Recoge en tienda».";
            }
            return null;
        }

        /// <summary>
        /// Lo que se le dice a quien lo hace. En el ensayo, para confirmar; de verdad, lo hecho y el paso siguiente (el albarán y la factura de
        /// siempre).
        /// </summary>
        public static string Mensaje(int pedido, DecisionRecogerTienda d, string entrega, string rutaNota, DateTime? llegada, bool ensayo)
        {
            string tienda = TextosServirJuntoTienda.Sede(d.Almacen);
            string lineas = string.Join("\r\n", d.Lineas.Select(LineaMensaje));
            // Novedad 1711: con «Recoge en tienda», la siguiente reposición solo para lo que hay en Algete (llegada = la próxima reposición).
            // Lo que no se lleva hoy habiendo stock se dice aparte («No se lo lleva hoy»); sin la lista, los textos de antes.
            string loQueFalta = entrega == EntregasLoQueFalta.RUTA
                ? ReglaNoSeLlevaHoy.TextoRuta(d, rutaNota)
                : ReglaNoSeLlevaHoy.TextoRecogeEnTienda(d, llegada);
            if (ensayo)
            {
                return $"Se facturará y se cobrará todo el pedido {pedido}, pero hoy se entregan {d.UnidadesSeLleva} unidades y quedan " +
                    $"{d.UnidadesQuedan} por servir:\r\n{lineas}\r\n{loQueFalta}\r\nAl crear el albarán se hará la nota de entrega con lo que " +
                    "falta. ¿Continuar?";
            }
            string separador = loQueFalta.Contains("\r\n") ? "\r\n" : " ";
            return $"Hecho: en el pedido {pedido} quedan {d.UnidadesQuedan} unidades por servir. {loQueFalta}{separador}Ahora cree el albarán y la " +
                "factura como siempre: se cobra todo y se entrega lo que hay.";
        }

        /// <summary>Una viñeta del mensaje. Sin «No se lo lleva hoy», la de antes.</summary>
        private static string LineaMensaje(LineaPagarTodoYServirLoQueFaltaDTO l)
        {
            if (l.Queda == 0)
            {
                return $"  · {l.Producto}: se lleva las {l.Cantidad}.";
            }
            if (l.NoSeLleva == 0)
            {
                return $"  · {l.Producto}: se lleva {l.SeLleva} de {l.Cantidad}; quedan {l.Queda}.";
            }
            string noSeLleva = l.NoSeLleva == 1
                ? "1 no se la lleva hoy aunque hay en la tienda"
                : $"{l.NoSeLleva} no se las lleva hoy aunque hay en la tienda";
            string falta = l.Falta == 0 ? string.Empty : $" y {l.Falta} {(l.Falta == 1 ? "falta" : "faltan")} en la tienda";
            return $"  · {l.Producto}: se lleva {l.SeLleva} de {l.Cantidad}; quedan {l.Queda} ({noSeLleva}{falta}).";
        }

        /// <summary>La clave del rastro: «Empresa 1 · pedido 931000». Con ella lee la entrega <see cref="CreadorNotaEntregaPendiente"/>.</summary>
        public static string RastroAnterior(string empresa, int pedido) => $"Empresa {empresa?.Trim()} · pedido {pedido}";

        /// <summary>
        /// El JSON del rastro: la entrega (para la nota) y las unidades (para medir). Novedad 1711: si se miró Algete, AlgeteComprobado y lo
        /// pendiente de compra (lo lee la nota); <paramref name="llegada"/> es la LlegadaEstimada (null si algo depende de una compra).
        /// </summary>
        public static string RastroNuevo(DecisionRecogerTienda d, string entrega, string rutaNota, DateTime? llegada)
        {
            var rastro = Newtonsoft.Json.Linq.JObject.FromObject(new
            {
                Entrega = entrega,
                Almacen = d.Almacen,
                RutaNota = rutaNota,
                LlegadaEstimada = llegada?.ToString("yyyy-MM-dd"),
                d.AlgeteComprobado,
                PendientesCompra = d.AlgeteComprobado == true ? ReglaLoQueFaltaEnAlgete.PendientesCompra(d) : null,
                UnidadesSeLleva = d.UnidadesSeLleva,
                UnidadesQuedan = d.UnidadesQuedan,
                Lineas = d.Lineas.Select(l => new { l.NumeroOrden, l.Producto, l.Cantidad, l.SeLleva, l.Queda, l.RecogerAntes })
            });
            // Novedad 1711: solo con la lista de «No se lo lleva hoy» (sin ella, el JSON de antes, campo por campo)
            if (d.NoSeLlevaPedido.Any())
            {
                rastro["NoSeLlevaHoy"] = Newtonsoft.Json.Linq.JToken.FromObject(d.NoSeLlevaPedido);
                rastro["NoSeLleva"] = Newtonsoft.Json.Linq.JToken.FromObject(ReglaNoSeLlevaHoy.PorProducto(d));
            }
            return rastro.ToString(Formatting.None);
        }

        /// <summary>Lee la entrega del JSON del rastro; null si no se entiende.</summary>
        public static EntregaGuardadaRecogerTienda LeerEntregaGuardada(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                EntregaGuardadaRecogerTienda guardada = JsonConvert.DeserializeObject<EntregaGuardadaRecogerTienda>(json);
                if (guardada == null || EntregasLoQueFalta.Normalizar(guardada.Entrega) == null)
                {
                    return null;
                }
                guardada.Entrega = EntregasLoQueFalta.Normalizar(guardada.Entrega);
                return guardada;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Al cambiar la cantidad de una línea sin facturar (PUT del pedido), lo que se deja a recoger nunca puede ser más que la cantidad: con
        /// más, el albarán facturaría la cantidad y la nota llevaría unidades que no se han cobrado. Si no hay que tocarlo, el mismo valor.
        /// </summary>
        public static int RecogerTrasCambiarCantidad(int recoger, short? cantidadNueva, bool yaFacturado)
        {
            if (yaFacturado || recoger <= 0)
            {
                return recoger;
            }
            int cantidad = cantidadNueva ?? 0;
            if (cantidad <= 0)
            {
                return 0;
            }
            return Math.Min(recoger, cantidad);
        }

        private static DecisionRecogerTienda Error(int estado, string motivo) => new DecisionRecogerTienda { Estado = estado, Motivo = motivo };
    }

    /// <summary>Novedad 1564: el pedido ha cambiado entre la lectura y la escritura (otra línea, picking, albarán…): no se escribe nada.</summary>
    public class PedidoRecogerTiendaCambiadoException : Exception
    {
        public PedidoRecogerTiendaCambiadoException(string mensaje) : base(mensaje)
        {
        }
    }

    /// <summary>Novedad 1564: lecturas y escritura (sustituible en los tests).</summary>
    public interface IRepositorioRecogerTienda
    {
        Task<PedidoRecogerTienda> LeerPedido(string empresa, int pedido);

        /// <summary>Stock y pendientes de entregar en el almacén, por <see cref="ReglaRecogerTienda.Clave"/> de producto.</summary>
        Task<Dictionary<string, StockTiendaProducto>> LeerStocks(IEnumerable<string> productos, string almacen);

        /// <summary>La ruta que vale para el contacto (<see cref="RutaQueVale.Leer"/>).</summary>
        Task<string> LeerRutaFicha(string empresa, string cliente, string contacto);

        /// <summary>El día de llegada de la próxima reposición de <paramref name="origen"/> a <paramref name="destino"/>; null si no se sabe.</summary>
        Task<DateTime?> LeerProximaLlegada(string origen, string destino);

        /// <summary>
        /// Novedad 1711: las líneas de compra en el aire de Algete (empresas 1 + 3) de cada producto, por <see cref="ReglaRecogerTienda.Clave"/>:
        /// la misma lectura que «Próxima entrada» (<see cref="RepositorioProximaEntradaSql.EnElAire"/>). Puede lanzar: el servicio lo recoge.
        /// </summary>
        Task<Dictionary<string, List<LineaCompraEnElAire>>> LeerComprasAlgete(IEnumerable<string> productos);

        /// <summary>
        /// En UNA transacción: Recoger de cada línea (solo si sigue viva y con la cantidad leída; si no, <see cref="PedidoRecogerTiendaCambiadoException"/>
        /// y nada a medias) y una fila en Modificaciones.
        /// </summary>
        Task Guardar(string empresa, int pedido, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> lineas, string usuario, string rastroAnterior,
            string rastroNuevo);
    }

    public class RepositorioRecogerTienda : IRepositorioRecogerTienda
    {
        // Solo si la línea sigue como se leyó: viva, sin picking, sin albarán, sin facturar y con la misma cantidad. El disparador de LinPedidoVta
        // no deja cambiar Recoger con picking; aquí ni se intenta.
        internal const string SQL_RECOGER = @"
            UPDATE dbo.LinPedidoVta SET Recoger = @p3, Usuario = @p4
            WHERE Empresa = @p0 AND Número = @p1 AND [Nº Orden] = @p2 AND ISNULL(Picking, 0) = 0 AND [Nº Albarán] IS NULL
              AND YaFacturado = 0 AND Estado BETWEEN -1 AND 1 AND Cantidad = @p5";

        internal const string SQL_RASTRO = @"
            INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p0, @p1, @p2, @p3)";

        public async Task<PedidoRecogerTienda> LeerPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                var cabecera = await db.CabPedidoVtas.Where(c => c.Empresa == empresa && c.Número == pedido)
                    .Select(c => new { c.Nº_Cliente, c.Contacto, c.NotaEntrega, c.Ruta, c.ModoFacturacion })
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                if (cabecera == null)
                {
                    return null;
                }
                List<LineaRecogerTienda> lineas = await db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Número == pedido)
                    .Select(l => new LineaRecogerTienda
                    {
                        NumeroOrden = l.Nº_Orden,
                        TipoLinea = l.TipoLinea,
                        Producto = l.Producto,
                        Texto = l.Texto,
                        Cantidad = l.Cantidad,
                        Estado = l.Estado,
                        Picking = l.Picking,
                        Albaran = l.Nº_Albarán,
                        YaFacturado = l.YaFacturado,
                        Almacen = l.Almacén,
                        Recoger = l.Recoger
                    })
                    .ToListAsync().ConfigureAwait(false);
                return new PedidoRecogerTienda
                {
                    Empresa = empresa,
                    Numero = pedido,
                    Cliente = cabecera.Nº_Cliente?.Trim(),
                    Contacto = cabecera.Contacto?.Trim(),
                    NotaEntrega = cabecera.NotaEntrega,
                    Ruta = cabecera.Ruta?.Trim(),
                    ModoFacturacion = cabecera.ModoFacturacion,
                    Lineas = lineas
                };
            }
        }

        public Task<Dictionary<string, StockTiendaProducto>> LeerStocks(IEnumerable<string> productos, string almacen)
        {
            List<string> lista = (productos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
            // El mismo criterio (y las mismas consultas) que GestorStocks.ColorStock: stock del almacén y pendientes de entregar en él.
            IGestorStocks stocks = new GestorStocks().PrecargarParaProductos(lista);
            var resultado = new Dictionary<string, StockTiendaProducto>();
            foreach (string producto in lista)
            {
                resultado[ReglaRecogerTienda.Clave(producto)] = new StockTiendaProducto
                {
                    Stock = stocks.Stock(producto, almacen),
                    PendientesAlmacen = stocks.UnidadesPendientesEntregarAlmacen(producto, almacen)
                };
            }
            return Task.FromResult(resultado);
        }

        public Task<string> LeerRutaFicha(string empresa, string cliente, string contacto)
        {
            using (var db = new NVEntities())
            {
                return Task.FromResult(RutaQueVale.Leer(db, empresa, cliente, contacto));
            }
        }

        public async Task<DateTime?> LeerProximaLlegada(string origen, string destino)
        {
            return await LectorProximaReposicionTienda.Leer(origen, destino).ConfigureAwait(false);
        }

        public Task<Dictionary<string, List<LineaCompraEnElAire>>> LeerComprasAlgete(IEnumerable<string> productos)
        {
            var resultado = new Dictionary<string, List<LineaCompraEnElAire>>();
            List<string> lista = (productos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!lista.Any())
            {
                return Task.FromResult(resultado);
            }
            // Solo los productos que no están en Algete (casi siempre uno o dos): una consulta corta por producto, la de «Próxima entrada»
            RepositorioProximaEntradaSql compras = RepositorioProximaEntradaSql.DesdeConfiguracion();
            foreach (string producto in lista)
            {
                resultado[ReglaRecogerTienda.Clave(producto)] = compras.EnElAire(Constantes.Empresas.EMPRESA_POR_DEFECTO, producto, Constantes.Almacenes.ALGETE)
                    ?? new List<LineaCompraEnElAire>();
            }
            return Task.FromResult(resultado);
        }

        public async Task Guardar(string empresa, int pedido, IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> lineas, string usuario,
            string rastroAnterior, string rastroNuevo)
        {
            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            using (var db = new NVEntities())
            using (var transaccion = db.Database.BeginTransaction())
            {
                foreach (LineaPagarTodoYServirLoQueFaltaDTO linea in lineas ?? Enumerable.Empty<LineaPagarTodoYServirLoQueFaltaDTO>())
                {
                    int filas = await db.Database.ExecuteSqlCommandAsync(SQL_RECOGER, empresa, pedido, linea.NumeroOrden, linea.Queda, quien,
                        (short)linea.Cantidad).ConfigureAwait(false);
                    if (filas != 1)
                    {
                        throw new PedidoRecogerTiendaCambiadoException($"La línea {linea.NumeroOrden} del pedido {pedido} ha cambiado mientras tanto " +
                            "(cantidad, picking o albarán). Recargue el pedido y vuelva a intentarlo: no se ha cambiado nada.");
                    }
                }
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO, ReglaRecogerTienda.TABLA_MODIFICACIONES, rastroAnterior, rastroNuevo, quien)
                    .ConfigureAwait(false);
                transaccion.Commit();
            }
        }
    }

    /// <summary>
    /// Novedad 1564: el día de llegada de la próxima reposición de un almacén a otro, con el calendario de reposiciones de la empresa 1
    /// (<see cref="ServicioCalendarioReposiciones.LeerProximaLlegada"/>: festivos, días sin furgoneta, excepciones y hora de cierre). Null si no
    /// hay calendario o si falla: nunca lanza.
    /// </summary>
    public static class LectorProximaReposicionTienda
    {
        public static async Task<DateTime?> Leer(string origen, string destino)
        {
            try
            {
                using (var db = new NVEntities())
                {
                    ProximaReposicionDTO proxima = await new ServicioCalendarioReposiciones(db)
                        .LeerProximaLlegada(Constantes.Empresas.EMPRESA_POR_DEFECTO, origen, destino).ConfigureAwait(false);
                    return proxima?.LlegaEl.Date;
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pagar todo y servir lo que falta] No se ha podido calcular la próxima reposición de {origen} a " +
                    $"{destino}: {ex.Message}", ex));
                return null;
            }
        }
    }

    /// <summary>Novedad 1564: el resultado del servicio (Estado HTTP, motivo y código para el 409).</summary>
    public class ResultadoServicioRecogerTienda
    {
        public int Estado { get; set; } = 200;
        public string Motivo { get; set; }
        public string Codigo { get; set; }
        public ResultadoPagarTodoYServirLoQueFaltaDTO Datos { get; set; }

        public static ResultadoServicioRecogerTienda Error(int estado, string motivo, string codigo = null)
            => new ResultadoServicioRecogerTienda { Estado = estado, Motivo = motivo, Codigo = codigo };
    }

    /// <summary>
    /// Novedad 1564: «Pagar todo y servir lo que falta». Calcula con <see cref="ReglaRecogerTienda"/>; en el ensayo (por defecto) no escribe;
    /// de verdad, el Recoger de cada línea y el rastro en una transacción. La nota de entrega la crea después <see cref="CreadorNotaEntregaPendiente"/>
    /// al hacer el albarán, leyendo la entrega del rastro.
    /// </summary>
    public class ServicioPagarTodoYServirLoQueFalta
    {
        public const string CODIGO_PEDIDO_CAMBIADO = "PEDIDO_CAMBIADO";

        private readonly IRepositorioRecogerTienda repositorio;
        private readonly Func<ModoNotaEntregaAutomatica> modoNota;

        /// <summary>Novedad 1711: hoy (para las fechas de compra). Sustituible en tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>Novedad 1711: los pedidos de compra confirmados a mano (<see cref="ConfirmacionesPedidoCompra.Actuales"/>). Sustituible en tests.</summary>
        internal Func<IReadOnlyDictionary<string, DateTime>> Confirmaciones { get; set; } = ConfirmacionesPedidoCompra.Actuales;

        /// <summary>Novedad 1711: a ELMAH lo que no se pudo leer (no bloquea). Sustituible en tests.</summary>
        internal Action<Exception> Registrar { get; set; } = ElmahHelper.Log;

        public ServicioPagarTodoYServirLoQueFalta(IRepositorioRecogerTienda repositorio, Func<ModoNotaEntregaAutomatica> modoNota = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.modoNota = modoNota ?? (() => CreadorNotaEntregaPendiente.LeerModo(new LectorParametrosUsuario()));
        }

        public async Task<ResultadoServicioRecogerTienda> Ejecutar(string empresa, int pedido, PeticionPagarTodoYServirLoQueFaltaDTO peticion,
            IPrincipal usuario, string usuarioAuditoria)
        {
            if (!ReglaRecogerTienda.PuedeUsar(usuario))
            {
                return ResultadoServicioRecogerTienda.Error(403, ReglaRecogerTienda.MOTIVO_SIN_PERMISO);
            }
            string entrega = EntregasLoQueFalta.Normalizar(peticion?.Entrega);
            if (pedido <= 0 || entrega == null)
            {
                return ResultadoServicioRecogerTienda.Error(400, pedido <= 0 ? "Indique el pedido." : ReglaRecogerTienda.MOTIVO_ENTREGA);
            }
            bool ensayo = peticion?.Ensayo ?? true;
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

            if (modoNota() != ModoNotaEntregaAutomatica.Encendido)
            {
                return ResultadoServicioRecogerTienda.Error(400, ReglaRecogerTienda.MOTIVO_NOTA_APAGADA);
            }

            PedidoRecogerTienda leido = await repositorio.LeerPedido(emp, pedido).ConfigureAwait(false);
            if (leido == null)
            {
                return ResultadoServicioRecogerTienda.Error(404, $"No existe el pedido {pedido}.");
            }
            List<string> productos = (leido.Lineas ?? new List<LineaRecogerTienda>()).Where(ReglaRecogerTienda.LineaViva)
                .Select(l => l.Producto?.Trim()).Distinct().ToList();
            string almacenTienda = (leido.Lineas ?? new List<LineaRecogerTienda>()).Where(ReglaRecogerTienda.LineaViva)
                .Select(l => l.Almacen?.Trim()).FirstOrDefault();
            Dictionary<string, StockTiendaProducto> stocks = productos.Any() && TextosServirJuntoTienda.EsTienda(almacenTienda)
                ? await repositorio.LeerStocks(productos, almacenTienda).ConfigureAwait(false)
                : new Dictionary<string, StockTiendaProducto>();

            DecisionRecogerTienda decision = ReglaRecogerTienda.Decidir(leido, stocks, peticion?.NoSeLlevaHoy);
            if (decision.Estado != 200)
            {
                return ResultadoServicioRecogerTienda.Error(decision.Estado, decision.Motivo);
            }
            string motivoNada = ReglaRecogerTienda.MotivoNadaPorRuta(decision, entrega);
            if (motivoNada != null)
            {
                return ResultadoServicioRecogerTienda.Error(400, motivoNada);
            }

            string rutaNota = null;
            DateTime? llegada = null;
            if (entrega == EntregasLoQueFalta.RUTA)
            {
                rutaNota = (await repositorio.LeerRutaFicha(emp, leido.Cliente, leido.Contacto).ConfigureAwait(false))?.Trim();
                string motivo = ReglaRecogerTienda.MotivoRutaNota(rutaNota);
                if (motivo != null)
                {
                    return ResultadoServicioRecogerTienda.Error(400, motivo);
                }
            }
            else
            {
                llegada = await repositorio.LeerProximaLlegada(Constantes.Almacenes.ALGETE, decision.Almacen).ConfigureAwait(false);
                if (!llegada.HasValue)
                {
                    decision.Avisos.Add("No se sabe cuándo es la próxima reposición de Algete a la tienda: la nota de entrega nacerá sin fecha.");
                }
                await ClasificarEnAlgete(pedido, decision).ConfigureAwait(false);
            }
            DateTime? llegadaEstimada = entrega == EntregasLoQueFalta.RECOGE_EN_TIENDA
                ? ReglaNoSeLlevaHoy.LlegadaEstimada(decision, llegada, Hoy())
                : null;

            var resultado = new ResultadoPagarTodoYServirLoQueFaltaDTO
            {
                Empresa = emp,
                Pedido = pedido,
                Ensayo = ensayo,
                Entrega = entrega,
                Almacen = decision.Almacen,
                Tienda = TextosServirJuntoTienda.Sede(decision.Almacen),
                RutaNota = rutaNota,
                LlegadaEstimada = llegadaEstimada,
                ProximaReposicion = llegada,
                HayPendienteDeCompra = decision.Lineas.Any(l => l.Queda > 0 && l.PendienteDeCompra),
                UnidadesSeLleva = decision.UnidadesSeLleva,
                UnidadesQuedan = decision.UnidadesQuedan,
                Lineas = decision.Lineas,
                Avisos = decision.Avisos,
                Mensaje = ReglaRecogerTienda.Mensaje(pedido, decision, entrega, rutaNota, llegada, ensayo)
            };
            if (ensayo)
            {
                return new ResultadoServicioRecogerTienda { Datos = resultado };
            }

            try
            {
                await repositorio.Guardar(emp, pedido, decision.Lineas, usuarioAuditoria,
                    ReglaRecogerTienda.RastroAnterior(emp, pedido), ReglaRecogerTienda.RastroNuevo(decision, entrega, rutaNota, llegadaEstimada)).ConfigureAwait(false);
            }
            catch (PedidoRecogerTiendaCambiadoException ex)
            {
                return ResultadoServicioRecogerTienda.Error(409, ex.Message, CODIGO_PEDIDO_CAMBIADO);
            }
            return new ResultadoServicioRecogerTienda { Datos = resultado };
        }

        /// <summary>
        /// Novedad 1711: ¿hay en Algete lo que queda? Dos lecturas cortas (el stock de ALG con la misma lectura que el de la tienda y, solo
        /// para lo que no está, sus compras). Si falla una, a ELMAH, un aviso y sin fecha: nunca bloquea.
        /// </summary>
        private async Task ClasificarEnAlgete(int pedido, DecisionRecogerTienda decision)
        {
            // Novedad 1711: lo que no se lleva hoy habiendo stock se queda en la tienda: a Algete solo se le pregunta por lo que falta
            List<string> quedan = decision.Lineas.Where(l => l.Falta > 0).Select(l => l.Producto?.Trim()).Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!quedan.Any())
            {
                return; // AlgeteComprobado null: nada que mirar en Algete (el texto lo dice ReglaNoSeLlevaHoy)
            }
            Dictionary<string, StockTiendaProducto> stocksAlgete = null;
            try
            {
                stocksAlgete = await repositorio.LeerStocks(quedan, Constantes.Almacenes.ALGETE).ConfigureAwait(false)
                    ?? new Dictionary<string, StockTiendaProducto>();
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Pagar todo y servir lo que falta] No se ha podido leer el stock de Algete del pedido {pedido}: {ex.Message}. " +
                    "Se sigue sin prometer fecha.", ex));
                decision.Avisos.Add(ReglaLoQueFaltaEnAlgete.AVISO_SIN_STOCK_ALGETE);
            }
            Dictionary<string, List<LineaCompraEnElAire>> compras = null;
            List<string> sinStock = ReglaLoQueFaltaEnAlgete.ProductosSinStockEnAlgete(decision.Lineas, stocksAlgete);
            if (sinStock.Any())
            {
                try
                {
                    compras = await repositorio.LeerComprasAlgete(sinStock).ConfigureAwait(false) ?? new Dictionary<string, List<LineaCompraEnElAire>>();
                }
                catch (Exception ex)
                {
                    Registrar(new Exception($"[Pagar todo y servir lo que falta] No se han podido leer las compras de Algete del pedido {pedido}: " +
                        $"{ex.Message}. Lo que no hay en Algete sale sin fecha.", ex));
                    decision.Avisos.Add(ReglaLoQueFaltaEnAlgete.AVISO_SIN_COMPRAS);
                }
            }
            ReglaLoQueFaltaEnAlgete.Clasificar(decision, stocksAlgete, compras, Hoy(), Confirmaciones);
        }
    }

    /// <summary>
    /// Novedad 1564: la entrega elegida con «Pagar todo y servir lo que falta» para un pedido (la última del rastro), para
    /// <see cref="CreadorNotaEntregaPendiente"/>. Null si no hay (Recoger escrito en Nesto viejo o por el picking) o si falla: nunca lanza.
    /// </summary>
    public static class LectorEntregaRecogerTienda
    {
        public static async Task<EntregaGuardadaRecogerTienda> Leer(NVEntities db, string empresa, int pedido)
        {
            try
            {
                string clave = ReglaRecogerTienda.RastroAnterior(empresa, pedido);
                string json = await db.Modificaciones
                    .Where(m => m.Tabla == ReglaRecogerTienda.TABLA_MODIFICACIONES && m.Anterior == clave)
                    .OrderByDescending(m => m.id)
                    .Select(m => m.Nuevo)
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                return ReglaRecogerTienda.LeerEntregaGuardada(json);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pagar todo y servir lo que falta] No se ha podido leer la entrega elegida del pedido {pedido}: " +
                    $"{ex.Message}. La nota se crea como siempre.", ex));
                return null;
            }
        }
    }
}
