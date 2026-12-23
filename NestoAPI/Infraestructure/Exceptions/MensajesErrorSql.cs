using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Exceptions
{
    /// <summary>
    /// Novedad 1678 (14/12/26): EL núcleo que quita del mensaje al usuario el ruido de los procedimientos almacenados. Un
    /// RAISERROR dentro de un SP con transacción llega mezclado con el «recuento de transacciones» (error 266, y 3902/3903),
    /// con el «Correo (Id.: N) en cola» de sp_send_dbmail y con las mismas líneas repetidas; la causa de verdad queda enterrada.
    /// Puro: el texto completo sigue yendo a ELMAH tal cual, esto solo decide lo que se enseña. Lo usa también
    /// <see cref="Contabilidad.ContabilidadService.ComponerMensajeSinRuidoDeTransacciones"/> (#296).
    /// </summary>
    public static class MensajesErrorSql
    {
        /// <summary>266 = BEGIN/COMMIT no coincidentes; 3902/3903 = COMMIT/ROLLBACK sin BEGIN: síntomas del aborto, no la causa.</summary>
        private static readonly HashSet<int> NumerosRuido = new HashSet<int> { 266, 3902, 3903 };

        private static readonly Regex RegexRecuentoTransacciones = new Regex(
            @"recuento de transacciones despu[eé]s de EXECUTE|Transaction count after EXECUTE",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RegexCorreoEnCola = new Regex(
            @"^\s*(Correo\s*\(Id\.?:?\s*\d+\)\s*en cola|Mail\s*\(Id:?\s*\d+\)\s*queued)\.?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RegexProductoStockNegativo = new Regex(
            @"El producto\s+(?<producto>[^\s(]+)\s*(?:\((?<descripcion>.*)\))?\s*se quedar[ií]a en stock negativo",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RegexStockNegativo = new Regex(@"\bstock negativo\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RegexEspacios = new Regex(@"\s+", RegexOptions.CultureInvariant);

        /// <summary>¿Es una línea (o un error con su número) que no dice nada al usuario?</summary>
        public static bool EsRuido(int? numero, string mensaje)
        {
            if (numero.HasValue && NumerosRuido.Contains(numero.Value))
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(mensaje))
            {
                return true;
            }
            return RegexRecuentoTransacciones.IsMatch(mensaje) || RegexCorreoEnCola.IsMatch(mensaje);
        }

        /// <summary>
        /// El texto sin las líneas de ruido ni las repetidas (mismas palabras, sin mirar espacios ni mayúsculas), en su orden.
        /// Vacío si no queda nada.
        /// </summary>
        public static string Limpiar(string texto)
        {
            return string.Join(Environment.NewLine, LineasUtiles(texto));
        }

        /// <summary>Las líneas útiles de <paramref name="texto"/>, sin ruido ni repetidas, recortadas y en su orden.</summary>
        public static List<string> LineasUtiles(string texto)
        {
            List<string> resultado = new List<string>();
            HashSet<string> vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(texto))
            {
                return resultado;
            }
            foreach (string linea in texto.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string recortada = linea.Trim();
                if (EsRuido(null, recortada))
                {
                    continue;
                }
                if (vistas.Add(RegexEspacios.Replace(recortada, " ")))
                {
                    resultado.Add(recortada);
                }
            }
            return resultado;
        }

        /// <summary>
        /// Los mensajes de la cadena de excepciones, uno por línea (como los junta Nesto con ExceptionMessage + InnerException).
        /// </summary>
        public static string TextoDeLaCadena(Exception ex)
        {
            List<string> partes = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (!string.IsNullOrEmpty(e.Message))
                {
                    partes.Add(e.Message);
                }
            }
            return string.Join(Environment.NewLine, partes);
        }

        /// <summary>Un producto que el procedimiento dice que se quedaría en stock negativo.</summary>
        public class ProductoStockNegativo
        {
            public string Producto { get; set; }
            public string Descripcion { get; set; }
        }

        /// <summary>
        /// Los productos de las líneas «El producto X [(DESCRIPCIÓN)] se quedaría en stock negativo», sin repetir y con la
        /// descripción de la línea que la traiga. Vacía si el texto no nombra ninguno.
        /// </summary>
        public static List<ProductoStockNegativo> ProductosEnStockNegativo(string texto)
        {
            List<ProductoStockNegativo> productos = new List<ProductoStockNegativo>();
            if (string.IsNullOrEmpty(texto))
            {
                return productos;
            }
            foreach (Match m in RegexProductoStockNegativo.Matches(texto))
            {
                string producto = m.Groups["producto"].Value.Trim();
                string descripcion = m.Groups["descripcion"].Success ? m.Groups["descripcion"].Value.Trim() : null;
                ProductoStockNegativo existente = productos.FirstOrDefault(p => string.Equals(p.Producto, producto, StringComparison.OrdinalIgnoreCase));
                if (existente == null)
                {
                    productos.Add(new ProductoStockNegativo { Producto = producto, Descripcion = string.IsNullOrEmpty(descripcion) ? null : descripcion });
                }
                else if (string.IsNullOrEmpty(existente.Descripcion) && !string.IsNullOrEmpty(descripcion))
                {
                    existente.Descripcion = descripcion;
                }
            }
            return productos;
        }

        /// <summary>
        /// El mensaje al usuario cuando no se ha podido crear el albarán de un pedido de venta. Si la causa es el stock negativo y
        /// el procedimiento nombra los productos: «No se puede crear el albarán del pedido N: el producto X (DESCRIPCIÓN) se
        /// quedaría en stock negativo.» (varios, se listan). Si no, el texto de la cadena sin ruido.
        /// </summary>
        public static string MensajeAlbaranVenta(int pedido, Exception ex)
        {
            string texto = TextoDeLaCadena(ex);
            List<ProductoStockNegativo> productos = ProductosEnStockNegativo(texto);
            if (productos.Any())
            {
                return MensajeStockNegativoAlbaran(pedido, productos);
            }
            string limpio = Limpiar(texto);
            return string.IsNullOrEmpty(limpio) ? $"No se ha podido crear el albarán del pedido {pedido}." : limpio;
        }

        /// <summary>¿La causa es que algún producto se quedaría en stock negativo?</summary>
        public static bool EsStockNegativo(Exception ex) => RegexStockNegativo.IsMatch(TextoDeLaCadena(ex));

        internal static string MensajeStockNegativoAlbaran(int pedido, IList<ProductoStockNegativo> productos)
        {
            List<string> nombres = productos
                .Select(p => string.IsNullOrEmpty(p.Descripcion) ? p.Producto : $"{p.Producto} ({p.Descripcion})")
                .ToList();
            string lista = nombres.Count == 1
                ? nombres[0]
                : string.Join(", ", nombres.Take(nombres.Count - 1)) + " y " + nombres.Last();
            return nombres.Count == 1
                ? $"No se puede crear el albarán del pedido {pedido}: el producto {lista} se quedaría en stock negativo."
                : $"No se puede crear el albarán del pedido {pedido}: los productos {lista} se quedarían en stock negativo.";
        }
    }
}
