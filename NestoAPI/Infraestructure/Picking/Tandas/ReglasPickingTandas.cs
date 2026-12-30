using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Picking.Tandas
{
    /// <summary>Los estados de un pedido en la lista del día (columna Estado de dbo.PickingListaDia).</summary>
    public static class EstadosListaDia
    {
        public const string PENDIENTE = "Pendiente";
        /// <summary>En la tanda que se está sacando ahora mismo.</summary>
        public const string EN_TANDA = "EnTanda";
        public const string SACADO = "Sacado";
        /// <summary>Le tocaba en una tanda y el picking no lo sacó (con su motivo). No se reintenta solo.</summary>
        public const string SIN_SALIR = "SinSalir";
        /// <summary>No es un pedido (Pedido = 0): la marca de que la lista de ese día YA se ha hecho, aunque no hubiera nada que sacar.</summary>
        public const string CONGELADA = "Congelada";
    }

    /// <summary>Cómo está la lista de hoy (EstadoLista de ListaDia y SiguienteTanda): «terminada» y «no existe» no son lo mismo.</summary>
    public static class SituacionListaDia
    {
        /// <summary>Hoy (todavía) no tiene que haberla: apagado, antes del corte o festivo.</summary>
        public const string NO_TOCA = "NoToca";
        /// <summary>Tendría que estar hecha y no se ha podido hacer.</summary>
        public const string SIN_CREAR = "SinCrear";
        public const string EN_MARCHA = "EnMarcha";
        public const string TERMINADA = "Terminada";
    }

    /// <summary>Empresa y número de un pedido, comparables (la empresa sin espacios).</summary>
    public struct ClavePedido : IEquatable<ClavePedido>
    {
        public ClavePedido(string empresa, int pedido)
        {
            Empresa = empresa?.Trim() ?? string.Empty;
            Pedido = pedido;
        }

        public string Empresa { get; }
        public int Pedido { get; }

        public bool Equals(ClavePedido otra) => Pedido == otra.Pedido && string.Equals(Empresa, otra.Empresa, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is ClavePedido otra && Equals(otra);
        public override int GetHashCode() => Pedido;
    }

    /// <summary>Una fila de dbo.PickingListaDia.</summary>
    public class FilaListaDia
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public DateTime Dia { get; set; }
        public int Pedido { get; set; }
        public int Orden { get; set; }
        public int Unidades { get; set; }
        /// <summary>Los pedidos que tienen que ir en el mismo picking (modo 6, «Junto con lo pendiente del cliente»). Null = va por su cuenta.</summary>
        public int? Grupo { get; set; }
        public string Estado { get; set; }
        public int? Tanda { get; set; }
        public int? Picking { get; set; }
        public bool Urgente { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaAlta { get; set; }
        public DateTime? FechaTanda { get; set; }
        public string Motivo { get; set; }

        public ClavePedido Clave => new ClavePedido(Empresa, Pedido);
    }

    /// <summary>Un pedido que entra en la lista al congelarla.</summary>
    public class PedidoParaLista
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public int Orden { get; set; }
        public int Unidades { get; set; }
        public int? Grupo { get; set; }
    }

    /// <summary>Las formas de preparar que ofrece Nesto por defecto (GET api/Picking/ListaDia).</summary>
    public static class ModosPickingPorDefecto
    {
        public const string SOLO_ONLINE = "SoloOnline";
        public const string SIGUIENTE_TANDA = "SiguienteTanda";
        /// <summary>Interruptor apagado: el picking de siempre.</summary>
        public const string GENERAL = "General";
    }

    /// <summary>Las reglas puras de la lista del día y de las tandas (30/12/26). Sin base de datos.</summary>
    public static class ReglasPickingTandas
    {
        /// <summary>
        /// LA TANDA: los primeros pendientes en su orden (los urgentes de «Sale hoy», delante), ENTEROS, mientras la suma de unidades no pase
        /// del tope. El primero que no cabe CIERRA la tanda (no se salta para coger otro más pequeño) y el que él solo pasa del tope va en una
        /// tanda para él solo. Los de un mismo grupo (modo 6) cuentan como uno: van juntos o no van.
        /// </summary>
        public static List<FilaListaDia> SiguienteTanda(IEnumerable<FilaListaDia> filas, int tope)
        {
            List<FilaListaDia> pendientes = (filas ?? Enumerable.Empty<FilaListaDia>())
                .Where(f => f != null && f.Estado == EstadosListaDia.PENDIENTE)
                .OrderByDescending(f => f.Urgente).ThenBy(f => f.Orden).ThenBy(f => f.Id)
                .ToList();
            var tanda = new List<FilaListaDia>();
            int unidades = 0;
            // GroupBy conserva el orden de aparición: cada bloque entra donde entra su primer pedido
            foreach (IGrouping<string, FilaListaDia> bloque in pendientes.GroupBy(f => f.Grupo.HasValue ? $"G{f.Empresa?.Trim()}-{f.Grupo}" : $"P{f.Id}"))
            {
                int suyas = bloque.Sum(f => f.Unidades);
                if (tanda.Count > 0 && unidades + suyas > tope)
                {
                    break;
                }
                tanda.AddRange(bloque);
                unidades += suyas;
            }
            return tanda;
        }

        /// <summary>
        /// Los pedidos que el picking de cierre sacaría hoy, en el orden en que el gestor les adjudica el stock (la antigüedad de su línea más
        /// antigua: <see cref="AdjudicacionPorAntiguedad.Ordenar"/>), con las unidades de producto que saldrían.
        /// </summary>
        public static List<PedidoParaLista> ConstruirLista(IEnumerable<PedidoPicking> salen)
        {
            List<PedidoPicking> pedidos = (salen ?? Enumerable.Empty<PedidoPicking>()).Where(p => p?.Lineas != null)
                .GroupBy(p => new ClavePedido(p.Empresa, p.Id)).Select(g => g.First()).ToList();
            var posicion = new Dictionary<int, int>();
            foreach (LineaPedidoPicking linea in AdjudicacionPorAntiguedad.Ordenar(pedidos.SelectMany(p => p.Lineas)))
            {
                if (!posicion.ContainsKey(linea.Id))
                {
                    posicion.Add(linea.Id, posicion.Count);
                }
            }
            Dictionary<ClavePedido, int> grupos = Grupos(pedidos);
            int orden = 0;
            return pedidos
                .OrderBy(p => p.Lineas.Count == 0 ? int.MaxValue : p.Lineas.Min(l => posicion[l.Id])).ThenBy(p => p.Id)
                .Select(p => new PedidoParaLista
                {
                    Empresa = p.Empresa?.Trim(),
                    Pedido = p.Id,
                    Orden = ++orden,
                    Unidades = Unidades(p),
                    Grupo = grupos.TryGetValue(new ClavePedido(p.Empresa, p.Id), out int grupo) ? grupo : (int?)null
                })
                .ToList();
        }

        private static int Unidades(PedidoPicking pedido)
            => pedido.Lineas.Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .Sum(l => Math.Max(0, pedido.EsNotaEntrega ? l.Cantidad : l.CantidadReservada));

        /// <summary>Los pedidos en modo 6 y lo pendiente con lo que se juntan: el número menor de cada conjunto que sale junto.</summary>
        private static Dictionary<ClavePedido, int> Grupos(List<PedidoPicking> pedidos)
        {
            var estan = new HashSet<ClavePedido>(pedidos.Select(p => new ClavePedido(p.Empresa, p.Id)));
            var conjuntos = new List<HashSet<ClavePedido>>();
            foreach (PedidoPicking pedido in pedidos.Where(JuntoConPendientePicking.EsperaAlgo))
            {
                var nuevo = new HashSet<ClavePedido>(pedido.JuntoCon.Select(j => new ClavePedido(pedido.Empresa, j.Pedido)).Where(estan.Contains))
                {
                    new ClavePedido(pedido.Empresa, pedido.Id)
                };
                foreach (HashSet<ClavePedido> otro in conjuntos.Where(c => c.Overlaps(nuevo)).ToList())
                {
                    nuevo.UnionWith(otro);
                    _ = conjuntos.Remove(otro);
                }
                conjuntos.Add(nuevo);
            }
            return conjuntos.Where(c => c.Count > 1)
                .SelectMany(c => c.Select(p => new { Pedido = p, Grupo = c.Min(x => x.Pedido) }))
                .ToDictionary(x => x.Pedido, x => x.Grupo);
        }

        /// <summary>
        /// ¿Es un pedido online? TODAS sus líneas vivas de producto (pendientes o en curso) son de una de esas formas de venta. Con una sola de
        /// otra forma, no lo es; sin líneas vivas de producto, tampoco.
        /// </summary>
        public static bool EsOnline(IEnumerable<LinPedidoVta> lineas, ICollection<string> formasOnline)
        {
            List<LinPedidoVta> vivas = (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l != null && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .ToList();
            return vivas.Count > 0 && vivas.All(l => !string.IsNullOrWhiteSpace(l.Forma_Venta) && formasOnline.Contains(l.Forma_Venta.Trim()));
        }

        /// <summary>
        /// Lo que Nesto ofrece por defecto. Apagado, el de siempre; antes del corte, solo online; después, la siguiente tanda mientras quede
        /// algo en la lista de hoy y, terminada (o si hoy no hay lista), otra vez solo online.
        /// </summary>
        public static string ModoPorDefecto(bool activo, bool corteSuperado, IEnumerable<FilaListaDia> filas, bool sinCrear = false)
        {
            if (!activo)
            {
                return ModosPickingPorDefecto.GENERAL;
            }
            return sinCrear || corteSuperado && (filas ?? Enumerable.Empty<FilaListaDia>()).Any(f => f.Estado == EstadosListaDia.PENDIENTE)
                ? ModosPickingPorDefecto.SIGUIENTE_TANDA
                : ModosPickingPorDefecto.SOLO_ONLINE;
        }

        /// <summary>La lista de hoy ya se ha congelado: está su marca (un «Sale hoy» suelto no la congela).</summary>
        public static bool EstaCongelada(IEnumerable<FilaListaDia> filas) => (filas ?? Enumerable.Empty<FilaListaDia>()).Any(f => !f.Urgente);

        public static string TextoPedidos(int n) => n == 1 ? "1 pedido" : $"{n} pedidos";
        public static string TextoUnidades(int n) => n == 1 ? "1 unidad" : $"{n} unidades";
    }
}
