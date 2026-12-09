using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Sincronizacion
{
    /// <summary>
    /// NestoAPI#877 (sugerencia 1618, Carlos 09/12/26): una oferta N+M de Nesto (fila de OfertasPermitidas) tal y como viaja a la
    /// tienda online por el bus <c>sincronizacion-tablas</c>, con <see cref="SyncMessageBase.Tabla"/> = «Ofertas», para que el carrito
    /// la pinte. Clave en la tienda: <see cref="Empresa"/> + <see cref="Tipo"/> + <see cref="Id"/>.
    /// <para>Con <see cref="Estado"/> «retirada» la tienda desactiva la regla (audiencia 0, caducada, borrada, denegada o sin ningún
    /// producto publicable); entonces <see cref="Productos"/> va vacío. Lo construye <c>ReglaOfertaTienda.Mensaje</c>.</para>
    /// </summary>
    public class OfertaSyncMessage : SyncMessageBase
    {
        public const string TABLA = "Ofertas";
        public const string TIPO_NM = "NM";
        public const string ESTADO_ACTIVA = "activa";
        public const string ESTADO_RETIRADA = "retirada";

        /// <summary>La empresa de la oferta («1»).</summary>
        public string Empresa { get; set; }

        /// <summary>«NM»: una oferta de OfertasPermitidas (N unidades cobradas + M de regalo). Otros tipos, si algún día viajan, llevarán otro.</summary>
        public string Tipo { get; set; }

        /// <summary>El NºOrden de la fila de OfertasPermitidas.</summary>
        public int Id { get; set; }

        /// <summary>«activa» o «retirada».</summary>
        public string Estado { get; set; }

        /// <summary>Primer día de la oferta (inclusive); null = sin límite.</summary>
        public DateTime? FechaDesde { get; set; }

        /// <summary>Último día de la oferta (inclusive, vale todo el día); null = sin límite.</summary>
        public DateTime? FechaHasta { get; set; }

        /// <summary>0 = no se publica en la web, 1 = solo profesionales, 2 = todos.</summary>
        public int Audiencia { get; set; }

        /// <summary>Unidades que se cobran (en un 6+1, el 6).</summary>
        public int N { get; set; }

        /// <summary>Unidades de regalo (en un 6+1, el 1).</summary>
        public int M { get; set; }

        /// <summary>
        /// Las referencias a las que aplica, ordenadas. Una oferta de producto, su producto; una de familia, los productos de la familia
        /// (con su subgrupo y su filtro de nombre) que la tienda publica, sin los nulos ni los que tienen ese N+M denegado.
        /// Vacía en una retirada.
        /// </summary>
        public List<string> Productos { get; set; }

        /// <summary>
        /// La oferta es de una familia: se pueden mezclar referencias de la lista para llegar al N+M (NestoAPI#904, regla de Manuel:
        /// se regala la de MENOR precio). False en una oferta de producto.
        /// </summary>
        public bool Mezclable { get; set; }

        /// <summary>Novedades 1263 / #589: las unidades cobradas pueden ir a su precio especial (si no, a precio de tarifa y sin descuento).</summary>
        public bool AcumulaPrecioEspecial { get; set; }

        /// <summary>La misma etiqueta que enseña la plantilla de venta de Nesto para un N+M: «6+1».</summary>
        public string Nombre { get; set; }

        /// <summary>Última modificación de la fila (en una borrada, el momento del borrado): la tienda puede descartar lo más viejo.</summary>
        public DateTime FechaModificacion { get; set; }
    }
}
