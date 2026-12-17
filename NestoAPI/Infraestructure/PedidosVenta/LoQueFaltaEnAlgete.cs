using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega;
using NestoAPI.Infraestructure.ValidadoresServirJunto;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Novedad 1711: un producto que quedó pendiente de compra al pagarlo todo (en el rastro, para la nota de entrega).</summary>
    public class PendienteCompraRecogerTienda
    {
        public string Producto { get; set; }
        /// <summary>La llegada prevista a Algete del pedido de compra (aproximada); null si no hay compra con fecha.</summary>
        public DateTime? LlegadaCompra { get; set; }
    }

    /// <summary>
    /// Novedad 1711 (pedido 933411 de Reina, Carlos 17/12/26: «hay que cambiar el mensaje, no puede dar esa fecha»). Con «Recoge en tienda», lo
    /// que falta en la tienda le llega en la siguiente reposición de Algete SOLO si en Algete hay disponible para ello. Si no, está pendiente
    /// de compra: se dice la llegada prevista a Algete del pedido de compra (aproximada; después tiene que ir a la tienda) o «sin fecha
    /// prevista». PURA.
    /// <list type="bullet">
    /// <item>Disponible en Algete: el criterio de <see cref="GestorStocks.ColorStock(string, string, int)"/> para unidades que aún no están en
    /// ALG: stock de ALG (empresas 1 + 3) − lo pendiente de entregar en ALG ≥ lo que queda del producto (todas sus líneas).</item>
    /// <item>Compra: las líneas en el aire de ALG (las de «Próxima entrada», #869) que cuentan para fechas (<see cref="ReglaPedidoCompraViejo"/>:
    /// las de más de 6 meses no dan fecha), con fecha de hoy en adelante; la primera fecha en la que lo que llega cubre lo que falta (lo que
    /// queda menos el disponible, que puede ser negativo si otros pedidos ya esperan esa compra). Si no llega a cubrirlo, sin fecha.</item>
    /// <item>Lectura del stock de Algete fallida: nada se comprueba y no se promete fecha. Lectura de compras fallida: pendiente de compra sin
    /// fecha.</item>
    /// </list>
    /// Si todo tiene disponible en Algete, el mensaje es EXACTAMENTE el de antes.
    /// </summary>
    public static class ReglaLoQueFaltaEnAlgete
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public const string AVISO_SIN_STOCK_ALGETE =
            "No se ha podido comprobar el stock de Algete: lo que falta sale sin fecha prevista.";

        public const string AVISO_SIN_COMPRAS =
            "No se han podido leer los pedidos de compra: lo que no hay en Algete sale sin fecha prevista.";

        /// <summary>Disponible en Algete para <paramref name="queda"/> unidades (stock − pendientes de entregar en ALG).</summary>
        public static bool HayStockEnAlgete(StockTiendaProducto algete, int queda)
            => Disponible(algete) >= queda;

        private static int Disponible(StockTiendaProducto algete) => (algete?.Stock ?? 0) - (algete?.PendientesAlmacen ?? 0);

        /// <summary>Los productos que quedan y no tienen disponible en Algete (para leer solo sus compras). Vacía si no se pudo leer el stock.</summary>
        public static List<string> ProductosSinStockEnAlgete(IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> lineas,
            IDictionary<string, StockTiendaProducto> stocksAlgete)
        {
            if (stocksAlgete == null)
            {
                return new List<string>();
            }
            return QuedanPorProducto(lineas)
                .Where(g => !HayStockEnAlgete(Stock(stocksAlgete, g.Key), g.Sum(l => l.Falta)))
                .Select(g => g.First().Producto?.Trim())
                .ToList();
        }

        /// <summary>
        /// Marca cada línea que queda: <see cref="LineaPagarTodoYServirLoQueFaltaDTO.EnAlgete"/>, <c>PendienteDeCompra</c> y
        /// <c>LlegadaCompraAlgete</c>, y la decisión (<see cref="DecisionRecogerTienda.AlgeteComprobado"/>). <paramref name="stocksAlgete"/> null =
        /// no se pudo leer; <paramref name="compras"/> null = no se pudieron leer (por <see cref="ReglaRecogerTienda.Clave"/> de producto).
        /// </summary>
        public static void Clasificar(DecisionRecogerTienda decision, IDictionary<string, StockTiendaProducto> stocksAlgete,
            IDictionary<string, List<LineaCompraEnElAire>> compras, DateTime hoy, Func<IReadOnlyDictionary<string, DateTime>> confirmaciones)
        {
            if (decision == null)
            {
                return;
            }
            decision.AlgeteComprobado = stocksAlgete != null;
            if (stocksAlgete == null)
            {
                return;
            }
            foreach (IGrouping<string, LineaPagarTodoYServirLoQueFaltaDTO> grupo in QuedanPorProducto(decision.Lineas))
            {
                StockTiendaProducto algete = Stock(stocksAlgete, grupo.Key);
                int queda = grupo.Sum(l => l.Falta);
                bool hay = HayStockEnAlgete(algete, queda);
                DateTime? llegada = null;
                if (!hay && compras != null && compras.TryGetValue(grupo.Key, out List<LineaCompraEnElAire> lineasCompra))
                {
                    llegada = LlegadaCompra(lineasCompra, queda - Disponible(algete), hoy, confirmaciones);
                }
                foreach (LineaPagarTodoYServirLoQueFaltaDTO linea in grupo)
                {
                    linea.EnAlgete = hay;
                    linea.PendienteDeCompra = !hay;
                    linea.LlegadaCompraAlgete = llegada;
                }
            }
        }

        /// <summary>
        /// La primera fecha (de hoy en adelante) en la que las compras en el aire que cuentan para fechas cubren <paramref name="falta"/>
        /// unidades; null si no la hay.
        /// </summary>
        public static DateTime? LlegadaCompra(IEnumerable<LineaCompraEnElAire> lineas, int falta, DateTime hoy,
            Func<IReadOnlyDictionary<string, DateTime>> confirmaciones)
        {
            hoy = hoy.Date;
            int acumulado = 0;
            foreach (IGrouping<DateTime, LineaCompraEnElAire> dia in (lineas ?? Enumerable.Empty<LineaCompraEnElAire>())
                .Where(l => l != null && l.Cantidad > 0 && l.FechaRecepcion.HasValue && l.FechaRecepcion.Value.Date >= hoy)
                .Where(l => ReglaPedidoCompraViejo.CuentaParaFechas(l.Empresa, l.Pedido, l.FechaPedido, hoy, confirmaciones))
                .GroupBy(l => l.FechaRecepcion.Value.Date)
                .OrderBy(g => g.Key))
            {
                acumulado += dia.Sum(l => l.Cantidad);
                if (acumulado >= Math.Max(1, falta))
                {
                    return dia.Key;
                }
            }
            return null;
        }

        /// <summary>
        /// «Lo que falta lo recogerá en la tienda de …», de usted. Sin nada pendiente de compra (y con el stock de Algete comprobado o sin
        /// mirar), el texto de siempre.
        /// </summary>
        public static string TextoRecogeEnTienda(DecisionRecogerTienda d, DateTime? proximaReposicion)
        {
            string tienda = TextosServirJuntoTienda.Sede(d.Almacen);
            List<LineaPagarTodoYServirLoQueFaltaDTO> quedan = d.Lineas.Where(l => l.Falta > 0).ToList();
            if (d.AlgeteComprobado == false)
            {
                return $"Lo que falta lo recogerá en la tienda de {tienda}: le llegará en una reposición de Algete a {tienda}, sin fecha prevista " +
                    "(no se ha podido comprobar el stock de Algete).";
            }
            if (!quedan.Any(l => l.PendienteDeCompra))
            {
                return $"Lo que falta lo recogerá en la tienda de {tienda}: le llegará en la siguiente reposición de Algete a {tienda}" +
                    (proximaReposicion.HasValue ? $" (prevista el {Fecha(proximaReposicion.Value)})." : ".");
            }
            var partes = new List<string>();
            List<string> conStock = Productos(quedan.Where(l => !l.PendienteDeCompra));
            if (conStock.Any())
            {
                partes.Add($"  · {Referencias(conStock)}: {(conStock.Count == 1 ? "le llegará" : "le llegarán")} en la siguiente reposición de " +
                    $"Algete a {tienda}" + (proximaReposicion.HasValue ? $" (prevista el {Fecha(proximaReposicion.Value)})." : "."));
            }
            foreach (IGrouping<DateTime?, LineaPagarTodoYServirLoQueFaltaDTO> porFecha in quedan.Where(l => l.PendienteDeCompra)
                .GroupBy(l => l.LlegadaCompraAlgete).OrderBy(g => g.Key.HasValue ? 0 : 1).ThenBy(g => g.Key))
            {
                List<string> productos = Productos(porFecha);
                string pendiente = productos.Count == 1 ? "pendiente" : "pendientes";
                partes.Add(porFecha.Key.HasValue
                    ? $"  · {Referencias(productos)}: sin stock en Algete, {pendiente} de compra; llegada a Algete prevista hacia el " +
                      $"{Fecha(porFecha.Key.Value)} (fecha aproximada) y, después, a {tienda} en la siguiente reposición."
                    : $"  · {Referencias(productos)}: sin stock en Algete, {pendiente} de compra y sin fecha prevista.");
            }
            return $"Lo que falta lo recogerá en la tienda de {tienda}:\r\n" + string.Join("\r\n", partes);
        }

        /// <summary>
        /// La llegada que se puede prometer para TODO lo que falta: la siguiente reposición solo si todo tiene disponible en Algete comprobado;
        /// si algo depende de una compra o no se pudo comprobar, null.
        /// </summary>
        public static DateTime? LlegadaEstimada(DecisionRecogerTienda d, DateTime? proximaReposicion)
            => d != null && d.AlgeteComprobado != false && !d.Lineas.Any(l => l.Falta > 0 && l.PendienteDeCompra) ? proximaReposicion : null;

        /// <summary>Lo pendiente de compra, para el rastro (un producto una vez).</summary>
        public static List<PendienteCompraRecogerTienda> PendientesCompra(DecisionRecogerTienda d)
            => (d?.Lineas ?? new List<LineaPagarTodoYServirLoQueFaltaDTO>()).Where(l => l.Falta > 0 && l.PendienteDeCompra)
                .GroupBy(l => ReglaRecogerTienda.Clave(l.Producto))
                .Select(g => new PendienteCompraRecogerTienda { Producto = g.First().Producto?.Trim(), LlegadaCompra = g.First().LlegadaCompraAlgete })
                .ToList();

        /// <summary>
        /// El aviso del comentario de la nota de entrega (en mayúsculas el principio, como el de siempre). Null si vale el de siempre
        /// (<see cref="NotasEntrega.CreadorNotaEntregaPendiente"/>.AvisoRecogeEnTienda): elección antigua sin comprobar Algete o todo con stock.
        /// </summary>
        public static string AvisoNota(string almacenTienda, IEnumerable<string> productosNota, EntregaGuardadaRecogerTienda guardada,
            DateTime? llegada, string avisoSinFecha)
        {
            if (guardada?.AlgeteComprobado == null)
            {
                return null;
            }
            string tienda = TextosServirJuntoTienda.Sede(almacenTienda?.Trim());
            string inicio = $"SE RECOGE EN LA TIENDA DE {tienda.ToUpperInvariant()}: ";
            string sinFecha = llegada.HasValue ? string.Empty : "\r\n" + avisoSinFecha;
            if (guardada.AlgeteComprobado == false)
            {
                return inicio + "llega en una reposición de Algete (no se pudo comprobar el stock de Algete: sin fecha prevista)." + sinFecha;
            }
            List<string> enNota = (productosNota ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
                .GroupBy(ReglaRecogerTienda.Clave).Select(g => g.First()).ToList();
            Dictionary<string, PendienteCompraRecogerTienda> compra = (guardada.PendientesCompra ?? new List<PendienteCompraRecogerTienda>())
                .Where(p => !string.IsNullOrWhiteSpace(p?.Producto))
                .GroupBy(p => ReglaRecogerTienda.Clave(p.Producto))
                .ToDictionary(g => g.Key, g => g.First());
            List<string> deCompra = enNota.Where(p => compra.ContainsKey(ReglaRecogerTienda.Clave(p))).ToList();
            if (!deCompra.Any())
            {
                return null;
            }
            var partes = new List<string>();
            List<string> conStock = enNota.Except(deCompra).ToList();
            if (conStock.Any())
            {
                string verbo = conStock.Count == 1 ? "llega" : "llegan";
                partes.Add(llegada.HasValue
                    ? $"{Referencias(conStock)} {verbo} en la reposición de Algete del {llegada.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} (prevista)."
                    : $"{Referencias(conStock)} {verbo} en una reposición de Algete.");
            }
            foreach (string producto in deCompra)
            {
                DateTime? fecha = compra[ReglaRecogerTienda.Clave(producto)].LlegadaCompra;
                partes.Add(fecha.HasValue
                    ? $"{producto}: NO HAY STOCK EN ALGETE, pendiente de compra (llegada a Algete hacia el " +
                      $"{fecha.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, aproximada); después irá a la tienda en una reposición."
                    : $"{producto}: NO HAY STOCK EN ALGETE, pendiente de compra sin fecha prevista; después irá a la tienda en una reposición.");
            }
            // Las líneas de la nota llevan la fecha de la reposición (no se cambia: ver docs); sin ella nacen sin fecha y va el aviso de siempre.
            return inicio + string.Join(" ", partes) + sinFecha;
        }

        /// <summary>«43748», «43748 y 40400», «43748, 40400 y 43951».</summary>
        public static string Referencias(IList<string> productos)
        {
            List<string> lista = (productos ?? new List<string>()).ToList();
            if (lista.Count <= 1)
            {
                return lista.FirstOrDefault() ?? string.Empty;
            }
            return string.Join(", ", lista.Take(lista.Count - 1)) + " y " + lista.Last();
        }

        private static string Fecha(DateTime dia) => dia.ToString("dd/MM/yyyy", ES);

        private static List<string> Productos(IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> lineas)
            => lineas.OrderBy(l => l.NumeroOrden).Select(l => l.Producto?.Trim()).Where(p => !string.IsNullOrEmpty(p))
                .GroupBy(ReglaRecogerTienda.Clave).Select(g => g.First()).ToList();

        private static IEnumerable<IGrouping<string, LineaPagarTodoYServirLoQueFaltaDTO>> QuedanPorProducto(IEnumerable<LineaPagarTodoYServirLoQueFaltaDTO> lineas)
            => (lineas ?? Enumerable.Empty<LineaPagarTodoYServirLoQueFaltaDTO>()).Where(l => l != null && l.Falta > 0)
                .GroupBy(l => ReglaRecogerTienda.Clave(l.Producto));

        private static StockTiendaProducto Stock(IDictionary<string, StockTiendaProducto> stocks, string clave)
            => stocks != null && stocks.TryGetValue(clave, out StockTiendaProducto s) ? s : null;
    }
}
