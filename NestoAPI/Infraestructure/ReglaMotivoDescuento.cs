using NestoAPI.Infraestructure.Outlet;
using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure
{
    /// <summary>De dónde sale el descuento que la API pone sola, listo para enseñarlo en la plantilla de venta.</summary>
    public class MotivoDescuentoProducto
    {
        public static readonly MotivoDescuentoProducto NINGUNO = new MotivoDescuentoProducto(null, null);

        public MotivoDescuentoProducto(string texto, string origen)
        {
            Texto = texto;
            Origen = origen;
        }

        /// <summary>«Descuento por Outlet», «Descuento de la campaña Black Friday»… Null: el normal del cliente o la familia, o ninguno.</summary>
        public string Texto { get; }
        /// <summary>Código estable: <see cref="ReglaMotivoDescuento.ORIGEN_OUTLET"/>, <see cref="ReglaMotivoDescuento.ORIGEN_CAMPANA"/> o null.</summary>
        public string Origen { get; }
    }

    /// <summary>
    /// Caso del 01/12/26: a un vendedor le salió en NestoApp un 20 % en un producto de Cazcarra «que yo no le he puesto» y pidió que se lo
    /// quitaran. Era correcto: el producto está en estado 4, el cuadre del Outlet (#643) lo tiene en la categoría secundaria COS/OUM, y la
    /// fila de DescuentosProducto «familia Cazcarra + COS/OUM, 20 %, Campana = Outlet, sin cliente» la aplica el motor solo (#467). Nada le
    /// decía por qué.
    /// LA REGLA (pura) del texto: con la fila de DescuentosProducto que ha dado el descuento FINAL (la que el motor ya ha leído,
    /// <see cref="PrecioDescuentoProducto.filaDescuento"/>):
    /// <list type="bullet">
    /// <item>Sin descuento (0) o sin fila → nada.</item>
    /// <item>Fila de categoría (subgrupo) de una de las tres categorías Outlet (<see cref="ReglasOutlet.TODAS"/>), o con Campana «Outlet» →
    /// «Descuento por Outlet» (Outlet).</item>
    /// <item>Otra fila con Campana → «Descuento de la campaña {Campana}» (Campana).</item>
    /// <item>Lo demás (el normal del cliente, la familia, el producto) → nada.</item>
    /// </list>
    /// No cambia ningún precio, descuento ni validación: solo lo explica.
    /// </summary>
    public static class ReglaMotivoDescuento
    {
        public const string ORIGEN_OUTLET = "Outlet";
        public const string ORIGEN_CAMPANA = "Campana";
        public const string TEXTO_OUTLET = "Descuento por Outlet";
        private const string CAMPANA_OUTLET = "Outlet";

        public static MotivoDescuentoProducto Decidir(DescuentosProducto fila, decimal descuentoFinal)
            => fila == null ? MotivoDescuentoProducto.NINGUNO : Decidir(fila.Campana, fila.GrupoProducto, fila.SubGrupoProducto, descuentoFinal);

        public static MotivoDescuentoProducto Decidir(string campana, string grupo, string subgrupo, decimal descuentoFinal)
        {
            if (descuentoFinal <= 0)
            {
                return MotivoDescuentoProducto.NINGUNO;
            }
            string nombre = campana?.Trim();
            if ((!string.IsNullOrWhiteSpace(subgrupo) && ReglasOutlet.EsCategoriaOutlet(grupo, subgrupo))
                || string.Equals(nombre, CAMPANA_OUTLET, StringComparison.OrdinalIgnoreCase))
            {
                return new MotivoDescuentoProducto(TEXTO_OUTLET, ORIGEN_OUTLET);
            }
            if (!string.IsNullOrEmpty(nombre))
            {
                return new MotivoDescuentoProducto($"Descuento de la campaña {nombre}", ORIGEN_CAMPANA);
            }
            return MotivoDescuentoProducto.NINGUNO;
        }

        /// <summary>El de un cálculo del motor (<see cref="GestorPrecios.calcularDescuentoProducto(PrecioDescuentoProducto)"/>) con el descuento que de verdad se devuelve.</summary>
        public static MotivoDescuentoProducto De(PrecioDescuentoProducto datos, decimal descuentoDevuelto)
            => datos == null ? MotivoDescuentoProducto.NINGUNO : Decidir(datos.filaDescuento, descuentoDevuelto);
    }
}
