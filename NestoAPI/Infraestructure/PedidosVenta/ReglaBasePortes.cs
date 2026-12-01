using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Una línea guardada del pedido, tal como la necesita el picking para los importes «originales» de los portes
    /// (<see cref="PedidoPicking.ImporteOriginalSobrePedido"/> y <see cref="PedidoPicking.ImporteOriginalNoSobrePedido"/>).
    /// </summary>
    public class LineaOriginalPortes
    {
        public byte? TipoLinea { get; set; }
        public string Producto { get; set; }
        /// <summary>EstadoProducto distinto de 0 y no es línea parcial (la misma partición de siempre del picking).</summary>
        public bool EsSobrePedido { get; set; }
        public decimal BaseImponible { get; set; }
    }

    /// <summary>
    /// Incidencia 1537 (pedido 931694, Carlos 01/12/26): LA REGLA de qué líneas cuentan para el mínimo de portes. Antes había
    /// tres implementaciones que no decían lo mismo: la del guardado (<see cref="GestorPortes.CalcularBaseImponibleProductos(IEnumerable{LineaPedidoVentaDTO})"/>,
    /// que ya sacaba el cupón y el cheque regalo), la de la consulta del detalle (GET api/PedidosVenta/CalcularPortes, que sumaba
    /// el cupón) y la del picking (<see cref="GestorImportesMinimos"/> y los importes originales, que sumaban el cupón, el cheque
    /// y hasta los portes ya guardados). Ahora las tres preguntan aquí.
    /// <para>Cuentan: las líneas de producto y las de cuenta contable que no son portes ni comisión contra reembolso (cuentas 624… y
    /// la de portes de venta). NO cuentan: la línea del cheque regalo (NestoAPI#593) ni la del cupón (NestoAPI#613), salvo un cupón
    /// marcado como que SÍ reduce la base de los portes (<see cref="CuponLeido.ReduceBasePortes"/>, columna
    /// Cupones.ReduceBasePortes, por defecto no). Decisión de Carlos (01/12/26): «el cupón no debe afectar a los portes: si sin el
    /// cupón el pedido llega al mínimo, no debería haber portes».</para>
    /// </summary>
    public static class ReglaBasePortes
    {
        /// <summary>La decisión, sin nada de dónde viene la línea.</summary>
        public static bool Cuenta(byte? tipoLinea, string producto, bool esCupon, bool cuponReduceBasePortes, bool esChequeRegalo)
        {
            if (esChequeRegalo)
            {
                return false;
            }
            if (esCupon)
            {
                return cuponReduceBasePortes;
            }
            if (tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
            {
                return true;
            }
            return tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE && producto != null && !EsCuentaPortesOReembolso(producto);
        }

        /// <summary>Cuentas de portes (624…, la de portes de venta) y de comisión contra reembolso (también 624…).</summary>
        public static bool EsCuentaPortesOReembolso(string producto)
        {
            string p = producto?.Trim();
            return p != null && (p.StartsWith("624") || p == Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL);
        }

        /// <summary>
        /// Sobre el DTO (guardado, carrito de la app). La línea del cupón se reconoce por la marca que pone
        /// <see cref="ReglasCupon.Normalizar(LineaPedidoVentaDTO, CuponLeido, string, string, bool, PorcentajesIvaCupon)"/>, por traer
        /// el código o por ser el producto del cupón (por si se pregunta antes de normalizar); la del cheque, por su marca.
        /// </summary>
        public static bool Cuenta(LineaPedidoVentaDTO linea, string productoCupon = null)
        {
            if (linea == null)
            {
                return false;
            }
            bool esCupon = linea.EsCupon || !string.IsNullOrWhiteSpace(linea.CodigoCupon)
                || ReglasCupon.EsLineaCupon(linea.tipoLinea, linea.Producto, productoCupon ?? ReglasCupon.ProductoCupon);
            return Cuenta(linea.tipoLinea, linea.Producto, esCupon, linea.CuponReduceBasePortes, linea.EsChequeRegalo);
        }

        /// <summary>Sobre las líneas guardadas (la consulta del detalle del pedido).</summary>
        /// <param name="productosCheque">Los productos de cheque regalo de las campañas (sin ellos, ninguna línea es de cheque).</param>
        /// <param name="cuponReduceBasePortes">El cupón usado en el pedido reduce la base de los portes (por defecto, no).</param>
        public static bool Cuenta(LinPedidoVta linea, string productoCupon, ICollection<string> productosCheque, bool cuponReduceBasePortes)
        {
            if (linea == null)
            {
                return false;
            }
            return Cuenta(linea.TipoLinea, linea.Producto,
                ReglasCupon.EsLineaCupon(linea.TipoLinea, linea.Producto, productoCupon ?? ReglasCupon.ProductoCupon),
                cuponReduceBasePortes,
                EsProductoCheque(linea.TipoLinea, linea.Producto, productosCheque));
        }

        /// <summary>
        /// Sobre las líneas del picking. El cupón y el cheque los marca el rellenador (<see cref="CuponesPicking"/>,
        /// <see cref="ChequesRegaloPicking"/>); el cupón también se reconoce por su producto, por si esa preparación falló.
        /// </summary>
        public static bool Cuenta(LineaPedidoPicking linea, bool cuponReduceBasePortes, string productoCupon = null)
        {
            if (linea == null)
            {
                return false;
            }
            bool esCupon = linea.EsCupon
                || ReglasCupon.EsLineaCupon(linea.TipoLinea, linea.Producto, productoCupon ?? ReglasCupon.ProductoCupon);
            return Cuenta(linea.TipoLinea, linea.Producto, esCupon, cuponReduceBasePortes, linea.EsChequeRegalo);
        }

        /// <summary>
        /// Los importes «originales» del picking (todo el pedido guardado, servido o no), partidos en sobre pedido y no sobre pedido,
        /// con la misma regla.
        /// </summary>
        public static (decimal sobrePedido, decimal noSobrePedido) ImportesOriginales(IEnumerable<LineaOriginalPortes> lineas,
            string productoCupon, ICollection<string> productosCheque, bool cuponReduceBasePortes)
        {
            string cupon = productoCupon ?? ReglasCupon.ProductoCupon;
            List<LineaOriginalPortes> cuentan = (lineas ?? Enumerable.Empty<LineaOriginalPortes>())
                .Where(l => l != null && Cuenta(l.TipoLinea, l.Producto, ReglasCupon.EsLineaCupon(l.TipoLinea, l.Producto, cupon),
                    cuponReduceBasePortes, EsProductoCheque(l.TipoLinea, l.Producto, productosCheque)))
                .ToList();
            return (cuentan.Where(l => l.EsSobrePedido).Sum(l => l.BaseImponible), cuentan.Where(l => !l.EsSobrePedido).Sum(l => l.BaseImponible));
        }

        private static bool EsProductoCheque(byte? tipoLinea, string producto, ICollection<string> productosCheque)
            => productosCheque != null && productosCheque.Count > 0
                && (tipoLinea == null || tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                && !string.IsNullOrWhiteSpace(producto)
                && productosCheque.Any(c => string.Equals(c?.Trim(), producto.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
