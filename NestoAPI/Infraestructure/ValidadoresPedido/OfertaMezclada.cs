using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// NestoAPI#904 (sugerencia 583 de Paloma; regla de Manuel, 24/11/26): lo que el pedido lleva de UN producto, para ver si
    /// forma parte de un N+M mezclado con otros productos de su familia.
    /// </summary>
    public sealed class ProductoOfertaMezclada
    {
        public Producto Ficha { get; set; }
        /// <summary>Unidades cobradas (líneas con base imponible por unidad distinta de 0).</summary>
        public int Cobradas { get; set; }
        /// <summary>Unidades regaladas (líneas a base 0: precio 0 o 100 % de descuento).</summary>
        public int Regaladas { get; set; }
        /// <summary>Alguna línea del producto con cantidad negativa: no entra en ninguna mezcla.</summary>
        public bool TieneCantidadNegativa { get; set; }
        /// <summary>Media del precio de las cobradas, como <see cref="GestorOfertasPedido.MontarOfertaPedido"/>.</summary>
        public decimal PrecioCobrado { get; set; }
        /// <summary>Media del descuento de las cobradas, como <see cref="GestorOfertasPedido.MontarOfertaPedido"/>.</summary>
        public decimal DescuentoCobrado { get; set; }
        /// <summary>
        /// Las autorizaciones N+M que le aplican: las propias del producto si tiene, si no las de su familia (la misma
        /// precedencia que <see cref="ValidadorOfertasPermitidas"/>); sin denegadas, sin filtro de nombre y ya filtradas
        /// por cliente, vigencia y subgrupo.
        /// </summary>
        public List<OfertaPermitida> Autorizaciones { get; set; } = new List<OfertaPermitida>();

        public string Numero => Ficha?.Número?.Trim();
        public string Familia => Ficha?.Familia?.Trim();
        public decimal Pvp => Ficha?.PVP ?? 0;
    }

    /// <summary>Incidencia 1715: las unidades de un producto que quedan para la mezcla tras apartar sus N+M completos.</summary>
    public sealed class RestoOfertaMezclada
    {
        public ProductoOfertaMezclada Producto { get; set; }
        public int Cobradas { get; set; }
        public int Regaladas { get; set; }
    }

    /// <summary>Resultado de <see cref="ReglaOfertaMezclada.Evaluar"/>.</summary>
    public sealed class ResultadoOfertaMezclada
    {
        public bool Admitida { get; set; }
        /// <summary>
        /// Con <see cref="Admitida"/>, el motivo de la autorización; si no, el motivo del rechazo solo cuando la mezcla
        /// es correcta en todo menos en qué se regala (<see cref="MotivoEspecifico"/>); en los demás casos null (manda el
        /// motivo de siempre del validador).
        /// </summary>
        public string Motivo { get; set; }
        public bool MotivoEspecifico { get; set; }
        public short CantidadConPrecio { get; set; }
        public short CantidadRegalo { get; set; }
        public int Cobradas { get; set; }
        public int Regaladas { get; set; }
        public List<string> Productos { get; set; } = new List<string>();

        internal static ResultadoOfertaMezclada NoAplica() => new ResultadoOfertaMezclada();
    }

    /// <summary>
    /// NestoAPI#904: un N+M MEZCLANDO productos (3+1 de Eva Visnú con 2 tónicos 40396 y 1 gel 40400 cobrados y 1 de regalo).
    /// Pura. LA REGLA:
    /// <list type="bullet">
    /// <item>Grupo = los productos del pedido de la MISMA familia que tienen autorizado el MISMO N+M (mismo N y mismo M; por
    /// su fila de familia o por una propia equivalente). Ni familias distintas ni ofertas distintas (un 3+1 con un 6+2).</item>
    /// <item>Se cuentan las unidades del grupo: cobradas C y regaladas R. Vale si C·M ≥ R·N y R ≥ M (el mismo criterio con el
    /// que se da por buena una oferta autorizada de un solo producto: el N+M, un múltiplo, o más cobradas de las que pide).
    /// Tiene que haber al menos dos productos: un solo producto ya lo resuelve la validación de siempre.</item>
    /// <item>Las cobradas, como siempre: a precio de ficha y sin descuento (<see cref="ReglasOfertasPermitidas.MotivoCobradoFueraDeTarifa"/>,
    /// con la excepción por dato de AcumulaPrecioEspecial). Un producto del grupo que solo lleva cobradas con su descuento o su
    /// precio especial no forma parte de la oferta (no cuenta); uno que además lleva regalo, tumba la mezcla.</item>
    /// <item>Se regala el de MENOR valor: el PVP de ficha más alto de lo regalado no puede pasar del más bajo de lo cobrado,
    /// mirado solo en el RESTO, tras apartar los N+M completos que cada producto cumple él solo (incidencia 1715, <see cref="Resto"/>).</item>
    /// </list>
    /// </summary>
    public static class ReglaOfertaMezclada
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>
        /// ¿El <paramref name="producto"/> va en un N+M mezclado válido? <paramref name="precioEspecialAdmitido"/> (opcional):
        /// el precio especial que se admite junto con la oferta para un producto del grupo, dadas la autorización y las unidades
        /// cobradas y regaladas del grupo (Novedades 1263); null = precio de ficha.
        /// </summary>
        public static ResultadoOfertaMezclada Evaluar(string producto, IEnumerable<ProductoOfertaMezclada> productos,
            Func<ProductoOfertaMezclada, OfertaPermitida, int, int, decimal?> precioEspecialAdmitido = null)
        {
            List<ProductoOfertaMezclada> lista = (productos ?? Enumerable.Empty<ProductoOfertaMezclada>()).Where(p => p?.Ficha != null).ToList();
            string referencia = producto?.Trim();
            ProductoOfertaMezclada objetivo = lista.FirstOrDefault(p => string.Equals(p.Numero, referencia, StringComparison.OrdinalIgnoreCase));
            if (objetivo == null || string.IsNullOrWhiteSpace(objetivo.Familia) || !Participa(objetivo))
            {
                return ResultadoOfertaMezclada.NoAplica();
            }

            ResultadoOfertaMezclada especifico = null;
            foreach (OfertaPermitida clave in Claves(objetivo))
            {
                ResultadoOfertaMezclada resultado = EvaluarOferta(objetivo, clave, lista, precioEspecialAdmitido);
                if (resultado.Admitida)
                {
                    return resultado;
                }
                if (resultado.MotivoEspecifico && especifico == null)
                {
                    especifico = resultado;
                }
            }
            return especifico ?? ResultadoOfertaMezclada.NoAplica();
        }

        private static bool Participa(ProductoOfertaMezclada p) => !p.TieneCantidadNegativa && (p.Cobradas + p.Regaladas) > 0;

        private static bool EsLaMisma(OfertaPermitida a, OfertaPermitida b)
            => a.CantidadConPrecio == b.CantidadConPrecio && a.CantidadRegalo == b.CantidadRegalo;

        private static IEnumerable<OfertaPermitida> Claves(ProductoOfertaMezclada p)
        {
            List<OfertaPermitida> claves = new List<OfertaPermitida>();
            foreach (OfertaPermitida o in p.Autorizaciones ?? new List<OfertaPermitida>())
            {
                if (o != null && !o.Denegar && o.CantidadConPrecio > 0 && o.CantidadRegalo > 0 && !claves.Any(c => EsLaMisma(c, o)))
                {
                    claves.Add(o);
                }
            }
            return claves;
        }

        private static OfertaPermitida SuAutorizacion(ProductoOfertaMezclada p, OfertaPermitida clave)
            => (p.Autorizaciones ?? new List<OfertaPermitida>()).FirstOrDefault(o => o != null && !o.Denegar && EsLaMisma(o, clave));

        private static ResultadoOfertaMezclada EvaluarOferta(ProductoOfertaMezclada objetivo, OfertaPermitida clave,
            List<ProductoOfertaMezclada> lista, Func<ProductoOfertaMezclada, OfertaPermitida, int, int, decimal?> precioEspecialAdmitido)
        {
            List<ProductoOfertaMezclada> miembros = lista
                .Where(p => Participa(p) && string.Equals(p.Familia, objetivo.Familia, StringComparison.OrdinalIgnoreCase)
                    && SuAutorizacion(p, clave) != null)
                .ToList();

            // Fuera de tarifa: el que solo lleva cobradas con su descuento no es de la oferta (sale y se recuenta); el que
            // además lleva regalo, tumba la mezcla. Quitar uno baja las cobradas y puede cambiar el precio especial admitido.
            bool hayCambios = true;
            while (hayCambios)
            {
                hayCambios = false;
                int c = miembros.Sum(p => p.Cobradas);
                int r = miembros.Sum(p => p.Regaladas);
                foreach (ProductoOfertaMezclada p in miembros.Where(m => m.Cobradas > 0).ToList())
                {
                    decimal? especial = precioEspecialAdmitido?.Invoke(p, SuAutorizacion(p, clave), c, r);
                    var oferta = new PrecioDescuentoProducto
                    {
                        producto = p.Ficha,
                        cantidad = (short)p.Cobradas,
                        cantidadOferta = (short)Math.Max(1, r),
                        precioCalculado = p.PrecioCobrado,
                        descuentoCalculado = p.DescuentoCobrado
                    };
                    if (ReglasOfertasPermitidas.MotivoCobradoFueraDeTarifa(oferta, p.Ficha, especial) == null)
                    {
                        continue;
                    }
                    if (p.Regaladas > 0)
                    {
                        return ResultadoOfertaMezclada.NoAplica();
                    }
                    _ = miembros.Remove(p);
                    hayCambios = true;
                    break;
                }
            }

            if (!miembros.Contains(objetivo) || miembros.Count < 2)
            {
                return ResultadoOfertaMezclada.NoAplica();
            }

            int cobradas = miembros.Sum(p => p.Cobradas);
            int regaladas = miembros.Sum(p => p.Regaladas);
            if (cobradas <= 0 || regaladas < clave.CantidadRegalo
                || cobradas * clave.CantidadRegalo < regaladas * clave.CantidadConPrecio)
            {
                return ResultadoOfertaMezclada.NoAplica();
            }

            List<string> productos = miembros.Select(p => p.Numero).OrderBy(n => n, StringComparer.Ordinal).ToList();
            // Incidencia 1715 (Carlos 17/12/26): antes de mirar qué se regala, se apartan los grupos N+M completos que cada producto
            // cumple él solo (sus cobradas con sus regaladas); lo que sobra vuelve al resto y solo en el resto se mira el «menor precio».
            List<RestoOfertaMezclada> resto = Resto(miembros, clave);
            RestoOfertaMezclada regaloMasCaro = resto.Where(p => p.Regaladas > 0).OrderByDescending(p => p.Producto.Pvp).FirstOrDefault();
            RestoOfertaMezclada cobradoMasBarato = resto.Where(p => p.Cobradas > 0).OrderBy(p => p.Producto.Pvp).FirstOrDefault();
            if (regaloMasCaro != null && cobradoMasBarato != null && regaloMasCaro.Producto.Pvp > cobradoMasBarato.Producto.Pvp)
            {
                return new ResultadoOfertaMezclada
                {
                    Admitida = false,
                    MotivoEspecifico = true,
                    Motivo = "En una oferta mezclada se regala el producto de menor precio: el " + regaloMasCaro.Producto.Numero + " ("
                        + Euros(regaloMasCaro.Producto.Pvp) + ") vale más que el " + cobradoMasBarato.Producto.Numero + " (" + Euros(cobradoMasBarato.Producto.Pvp)
                        + "), que se cobra. Regale el de menor precio.",
                    CantidadConPrecio = clave.CantidadConPrecio,
                    CantidadRegalo = clave.CantidadRegalo,
                    Cobradas = cobradas,
                    Regaladas = regaladas,
                    Productos = productos
                };
            }

            return new ResultadoOfertaMezclada
            {
                Admitida = true,
                Motivo = "Se permite el " + cobradas + "+" + regaladas + " mezclando los productos " + Lista(productos)
                    + " (oferta " + clave.CantidadConPrecio + "+" + clave.CantidadRegalo + " de la familia " + objetivo.Familia + ")",
                CantidadConPrecio = clave.CantidadConPrecio,
                CantidadRegalo = clave.CantidadRegalo,
                Cobradas = cobradas,
                Regaladas = regaladas,
                Productos = productos
            };
        }

        /// <summary>
        /// Incidencia 1715: lo que queda de cada miembro tras apartar sus grupos N+M completos (k = mín(cobradas / N, regaladas / M)
        /// grupos con SUS unidades; ninguna cobrada se usa dos veces y las que sobran vuelven al resto). Apartar todos los grupos
        /// posibles es siempre lo más favorable y no depende del orden: cada grupo usa solo unidades de su producto, quitar N
        /// cobradas y M regaladas no cambia cobradas·M − regaladas·N (la cuenta de cantidades del total es la misma que la del
        /// resto) y quitar productos del resto solo puede bajar el regalo más caro o subir el cobrado más barato.
        /// </summary>
        internal static List<RestoOfertaMezclada> Resto(IEnumerable<ProductoOfertaMezclada> miembros, OfertaPermitida clave)
        {
            List<RestoOfertaMezclada> resto = new List<RestoOfertaMezclada>();
            foreach (ProductoOfertaMezclada p in miembros)
            {
                int grupos = Math.Min(p.Cobradas / clave.CantidadConPrecio, p.Regaladas / clave.CantidadRegalo);
                resto.Add(new RestoOfertaMezclada
                {
                    Producto = p,
                    Cobradas = p.Cobradas - (grupos * clave.CantidadConPrecio),
                    Regaladas = p.Regaladas - (grupos * clave.CantidadRegalo)
                });
            }
            return resto;
        }

        private static string Euros(decimal importe) => importe.ToString("N2", ES) + " €";

        private static string Lista(List<string> productos)
            => productos.Count <= 1 ? string.Join("", productos)
                : string.Join(", ", productos.Take(productos.Count - 1)) + " y " + productos.Last();
    }

    /// <summary>
    /// NestoAPI#904: lee del pedido y del servicio de precios lo que necesita <see cref="ReglaOfertaMezclada"/>. Solo se llama
    /// cuando el producto ya ha fallado producto a producto (ValidadorOfertasPermitidas y, para el producto que solo va de
    /// regalo, ValidadorDescuentosPermitidos), así que no cuesta nada a los pedidos que ya pasan.
    /// </summary>
    public static class OfertaMezcladaPedido
    {
        public static ResultadoOfertaMezclada Evaluar(Producto producto, PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            string familia = producto?.Familia?.Trim();
            if (string.IsNullOrWhiteSpace(familia) || pedido?.Lineas == null || servicio == null)
            {
                return ResultadoOfertaMezclada.NoAplica();
            }

            List<ProductoOfertaMezclada> productos = new List<ProductoOfertaMezclada>();
            IEnumerable<string> referencias = pedido.Lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && !string.IsNullOrWhiteSpace(l.Producto))
                .Select(l => l.Producto.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string referencia in referencias)
            {
                Producto ficha = servicio.BuscarProducto(referencia);
                if (ficha == null || !string.Equals(ficha.Familia?.Trim(), familia, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (ficha.Ficticio && ficha.Familia != null && ficha.Familia.Trim() == Constantes.Productos.FAMILIA_BONIFICACION)
                {
                    continue;
                }
                // Ofertas para profesionales (Carlos 16/12/26): las mismas reglas que producto a producto (sin las solo para profesionales
                // si el cliente es de público final).
                productos.Add(Leer(ficha, pedido, ReglaDestinatariosOferta.ParaElPedido(servicio.BuscarOfertasPermitidas(referencia), pedido, servicio)));
            }

            return ReglaOfertaMezclada.Evaluar(producto.Número, productos, (p, autorizacion, cobradas, regaladas) =>
                p.Autorizaciones.Any(OfertasQueAcumulanPrecioEspecial.LaAcumula)
                    ? ReglasOfertasPermitidas.PrecioEspecialAdmitido(p.Autorizaciones, p.Ficha, cobradas, regaladas,
                        servicio.BuscarDescuentosPermitidos(p.Ficha.Número, pedido.cliente, pedido.contacto),
                        OfertasQueAcumulanPrecioEspecial.LaAcumula)
                    : null);
        }

        internal static ProductoOfertaMezclada Leer(Producto ficha, PedidoVentaDTO pedido, IEnumerable<OfertaPermitida> ofertas)
        {
            string referencia = ficha.Número.Trim();
            List<LineaPedidoVentaDTO> lineas = pedido.Lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Producto != null
                    && string.Equals(l.Producto.Trim(), referencia, StringComparison.OrdinalIgnoreCase))
                .ToList();
            // La misma clasificación que GestorOfertasPedido.MontarOfertaPedido: cobrada = base por unidad distinta de 0.
            List<LineaPedidoVentaDTO> cobradas = lineas.Where(l => l.Cantidad > 0 && l.BaseImponible / l.Cantidad != 0).ToList();
            List<LineaPedidoVentaDTO> regaladas = lineas.Where(l => l.Cantidad > 0 && l.BaseImponible / l.Cantidad == 0).ToList();
            return new ProductoOfertaMezclada
            {
                Ficha = ficha,
                Cobradas = cobradas.Sum(l => l.Cantidad),
                Regaladas = regaladas.Sum(l => l.Cantidad),
                TieneCantidadNegativa = lineas.Any(l => l.Cantidad < 0),
                PrecioCobrado = Math.Round(cobradas.Select(l => l.PrecioUnitario).DefaultIfEmpty().Average(), 2, MidpointRounding.AwayFromZero),
                DescuentoCobrado = cobradas.Select(l => 1 - ((1 - l.DescuentoLinea) * (1 - l.DescuentoProducto))).DefaultIfEmpty().Average(),
                Autorizaciones = Autorizaciones(ofertas, pedido, ficha)
            };
        }

        /// <summary>
        /// Las autorizaciones N+M que le aplican al producto, con los mismos filtros que <see cref="ValidadorOfertasPermitidas"/>:
        /// cliente y contacto, denegaciones (#564) y la propia del producto por delante de la de familia. Sin las de filtro de
        /// nombre, que ya mezclan a su manera.
        /// </summary>
        internal static List<OfertaPermitida> Autorizaciones(IEnumerable<OfertaPermitida> ofertas, PedidoVentaDTO pedido, Producto ficha)
        {
            List<OfertaPermitida> delCliente = (ofertas ?? Enumerable.Empty<OfertaPermitida>()).Where(o => o != null &&
                (o.Cliente == null || o.Cliente == pedido.cliente) &&
                (o.Contacto == null || (o.Cliente == pedido.cliente && o.Contacto == pedido.contacto))).ToList();
            List<OfertaPermitida> efectivas = ReglasOfertasPermitidas.AutorizacionesEfectivas(delCliente, ficha);
            string referencia = ficha.Número.Trim();
            List<OfertaPermitida> propias = efectivas.Where(o => o.Número?.Trim() == referencia).ToList();
            // Sin propias, solo las de familia (sin producto): la fila propia de OTRO producto no autoriza a este.
            List<OfertaPermitida> deFamilia = efectivas.Where(o => string.IsNullOrWhiteSpace(o.Número)).ToList();
            return (propias.Any() ? propias : deFamilia)
                .Where(o => string.IsNullOrWhiteSpace(o.FiltroProducto))
                .ToList();
        }
    }
}
