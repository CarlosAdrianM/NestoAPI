using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Un producto que el PUT vuelve a añadir (línea nueva) cuando el pedido ya lo tenía.</summary>
    public class ProductoRepetidoDTO
    {
        [JsonProperty("producto")]
        public string Producto { get; set; }
        [JsonProperty("nombre")]
        public string Nombre { get; set; }
        [JsonProperty("cantidadQueYaTenia")]
        public int CantidadQueYaTenia { get; set; }
        [JsonProperty("cantidadQueSeAnade")]
        public int CantidadQueSeAnade { get; set; }
    }

    /// <summary>
    /// Carlos 11/12/26: al MODIFICAR un pedido, una línea nueva (id 0) de un producto que el pedido ya tenía suele ser un despiste (se añade
    /// otra vez en vez de cambiar la cantidad). Se pregunta con un 409 PRODUCTOS_REPETIDOS confirmable, sin guardar nada.
    /// <para>Solo si el cliente sabe preguntar: <see cref="PedidoVentaDTO.AvisaRepetidos"/> = true (el Nesto nuevo). Con
    /// <see cref="PedidoVentaDTO.ConfirmarRepetidos"/> = true se guarda como hoy. Quien no manda el campo (NestoApp, Nesto viejo, llamadas
    /// internas como unir pedidos) guarda como siempre.</para>
    /// <para>Solo líneas de producto. No cuentan las líneas nuevas que repiten a propósito: las de una oferta (<c>oferta</c> informada: la
    /// parte gratis de un N+M o el mismo producto a otro precio dentro de la oferta) ni los regalos (precio 0 o descuento del 100 %). El Edén
    /// (<see cref="Constantes.ClientesEspeciales.EL_EDEN"/>) no pregunta nunca. PURA.</para>
    /// </summary>
    public static class ReglaProductosRepetidos
    {
        public const string ERROR_CODE = "PRODUCTOS_REPETIDOS";

        /// <summary>Lanza el 409 si hay que preguntar.</summary>
        public static void Comprobar(PedidoVentaDTO pedido, IEnumerable<LinPedidoVta> grabadas)
        {
            if (pedido == null || pedido.AvisaRepetidos != true || pedido.ConfirmarRepetidos == true || EsElEden(pedido.cliente))
            {
                return;
            }
            List<ProductoRepetidoDTO> repetidos = Repetidos(pedido, grabadas);
            if (repetidos.Count > 0)
            {
                throw Error(pedido.empresa, pedido.numero, repetidos);
            }
        }

        internal static bool EsElEden(string cliente) =>
            string.Equals(cliente?.Trim(), Constantes.ClientesEspeciales.EL_EDEN, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Los productos de las líneas nuevas que cuentan (ver la clase) que ya estaban en líneas de producto que se QUEDAN tras el PUT: las
        /// que vienen en el cuerpo con cantidad (con lo que traen) y las de albarán o factura que no vienen (se conservan). En el orden en que
        /// se añaden.
        /// </summary>
        public static List<ProductoRepetidoDTO> Repetidos(PedidoVentaDTO pedido, IEnumerable<LinPedidoVta> grabadas)
        {
            List<LineaPedidoVentaDTO> lineas = pedido?.Lineas?.Where(l => l != null).ToList() ?? new List<LineaPedidoVentaDTO>();
            List<LinPedidoVta> guardadas = (grabadas ?? Enumerable.Empty<LinPedidoVta>()).Where(l => l != null).ToList();
            Dictionary<int, LinPedidoVta> guardadasPorId = guardadas.GroupBy(l => l.Nº_Orden).ToDictionary(g => g.Key, g => g.First());
            var idsQueVienen = new HashSet<int>(lineas.Where(l => l.id != 0).Select(l => l.id));

            // Lo que ya tenía y se queda: producto → (cantidad, nombre)
            var yaTenia = new Dictionary<string, Tuple<int, string>>(StringComparer.OrdinalIgnoreCase);
            void Sumar(string producto, int cantidad, string nombre)
            {
                string clave = producto?.Trim();
                if (string.IsNullOrEmpty(clave) || cantidad <= 0)
                {
                    return;
                }
                yaTenia[clave] = yaTenia.TryGetValue(clave, out Tuple<int, string> antes)
                    ? Tuple.Create(antes.Item1 + cantidad, antes.Item2 ?? nombre)
                    : Tuple.Create(cantidad, nombre);
            }
            foreach (LineaPedidoVentaDTO l in lineas.Where(l => l.id != 0 && guardadasPorId.ContainsKey(l.id) && EsProducto(l.tipoLinea)))
            {
                Sumar(l.Producto, l.Cantidad, Nombre(guardadasPorId[l.id].Texto) ?? Nombre(l.texto));
            }
            foreach (LinPedidoVta g in guardadas.Where(g => !idsQueVienen.Contains(g.Nº_Orden) && g.Estado >= Constantes.EstadosLineaVenta.ALBARAN
                && EsProducto(g.TipoLinea)))
            {
                Sumar(g.Producto, g.Cantidad ?? 0, Nombre(g.Texto));
            }
            if (yaTenia.Count == 0)
            {
                return new List<ProductoRepetidoDTO>();
            }

            var repetidos = new List<ProductoRepetidoDTO>();
            foreach (IGrouping<string, LineaPedidoVentaDTO> nuevas in lineas.Where(CuentaLaNueva)
                .GroupBy(l => l.Producto.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                if (yaTenia.TryGetValue(nuevas.Key, out Tuple<int, string> tenia))
                {
                    repetidos.Add(new ProductoRepetidoDTO
                    {
                        Producto = nuevas.Key,
                        Nombre = tenia.Item2 ?? Nombre(nuevas.First().texto),
                        CantidadQueYaTenia = tenia.Item1,
                        CantidadQueSeAnade = nuevas.Sum(l => l.Cantidad)
                    });
                }
            }
            return repetidos;
        }

        /// <summary>Una línea nueva de producto que no repite a propósito (ni de oferta ni regalo).</summary>
        internal static bool CuentaLaNueva(LineaPedidoVentaDTO l) =>
            l != null && l.id == 0 && EsProducto(l.tipoLinea) && !string.IsNullOrWhiteSpace(l.Producto) && l.Cantidad > 0
            && l.oferta == null && l.PrecioUnitario > 0 && l.SumaDescuentos < 1;

        private static bool EsProducto(byte? tipoLinea) => tipoLinea == Constantes.TiposLineaVenta.PRODUCTO;

        private static string Nombre(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

        /// <summary>
        /// «El pedido 932900 ya tenía el producto 17404 (CHAMPÚ…, 2 unidades) y se vuelve a añadir (1 unidad). ¿Lo añade igualmente?»;
        /// con varios, la lista.
        /// </summary>
        internal static string Mensaje(int pedido, IReadOnlyList<ProductoRepetidoDTO> repetidos)
        {
            string Uno(ProductoRepetidoDTO r) =>
                $"{r.Producto}{(r.Nombre == null ? string.Empty : " (" + r.Nombre + ")")}: tenía {Unidades(r.CantidadQueYaTenia)} y se añaden {Unidades(r.CantidadQueSeAnade)}";
            return repetidos.Count == 1
                ? $"El pedido {pedido} ya tenía el producto {Uno(repetidos[0])}. ¿Lo añade igualmente en otra línea?"
                : $"El pedido {pedido} ya tenía estos productos y se vuelven a añadir: {string.Join("; ", repetidos.Select(Uno))}. ¿Los añade igualmente en otra línea?";
        }

        private static string Unidades(int n) => n.ToString(CultureInfo.InvariantCulture) + (n == 1 ? " unidad" : " unidades");

        /// <summary>El 409 (nada guardado): details.repetidos y details.puedeConfirmar = true. Sí → repetir el PUT con ConfirmarRepetidos = true.</summary>
        public static NestoBusinessException Error(string empresa, int pedido, List<ProductoRepetidoDTO> repetidos)
        {
            var contexto = new ErrorContext { ErrorCode = ERROR_CODE, Empresa = empresa?.Trim(), Pedido = pedido }
                .WithData("repetidos", repetidos)
                .WithData("puedeConfirmar", true);
            return new NestoBusinessException(Mensaje(pedido, repetidos), contexto) { StatusCode = HttpStatusCode.Conflict };
        }
    }
}
