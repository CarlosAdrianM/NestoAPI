using System;

namespace NestoAPI.Models.OfertasCombinadas
{
    /// <summary>
    /// Una oferta permitida de un PRODUCTO concreto: el clásico "6+2".
    ///
    /// Hasta ahora solo se podían meter desde Nesto viejo, y allí no se les puede poner fecha
    /// —la tabla no tenía columnas de fecha—, así que la única forma de apagar una oferta era
    /// borrar la fila y acordarse de hacerlo.
    ///
    /// Deja fuera a propósito las ofertas de un CLIENTE concreto: esas son otra cosa y su sitio
    /// natural es la ficha de ese cliente, no una pantalla de mantenimiento general (decisión de
    /// Carlos, 31/08/2026).
    /// </summary>
    public class OfertaPermitidaProductoDTO
    {
        public int NOrden { get; set; }
        public string Empresa { get; set; }
        public string Producto { get; set; }

        /// <summary>Solo lectura, para no tener que mirar la referencia en otra ventana.</summary>
        public string ProductoNombre { get; set; }

        /// <summary>Las unidades que se cobran. En un 6+2, el 6.</summary>
        public short CantidadConPrecio { get; set; }

        /// <summary>Las que van de regalo. En un 6+2, el 2.</summary>
        public short CantidadRegalo { get; set; }

        /// <summary>
        /// Prohíbe expresamente la oferta en vez de permitirla. Existe desde siempre en la tabla
        /// pero no se veía en ninguna pantalla.
        /// </summary>
        public bool Denegar { get; set; }

        public string FiltroProducto { get; set; }

        /// <summary>
        /// NestoAPI#589 corte 2 (01/12/26): «Acumulable con precio especial» (OfertasPermitidas.AcumulaPrecioEspecial):
        /// el N+M admite además el precio especial del producto. False si la columna no existe.
        /// </summary>
        public bool AcumulaPrecioEspecial { get; set; }

        /// <summary>
        /// NestoAPI#877 (09/12/26): a quién se publica en la tienda online (OfertasPermitidas.Audiencia, fuera del EDMX): 0 = no se
        /// publica en la web, 1 = solo profesionales, 2 = todos. 0 si la columna no existe.
        /// </summary>
        public byte Audiencia { get; set; }

        /// <summary>
        /// Ofertas para profesionales (Carlos 16/12/26): «Para quién» (OfertasPermitidas.Destinatarios, fuera del EDMX): 1 = solo
        /// profesionales, 2 = profesionales y público, null = sin elegir (vale para todos, como hoy). Cuenta en la validación del pedido, en
        /// las sugerencias y en la web. Sin la columna, el de la audiencia de la web (1/2) o null.
        /// </summary>
        public byte? Destinatarios { get; set; }

        /// <summary>Ofertas para profesionales: si la oferta va a la web (= Audiencia &gt; 0; la audiencia es entonces igual a <see cref="Destinatarios"/>).</summary>
        public bool EnLaWeb { get; set; }

        /// <summary>Nulas = sin límite por ese lado. Inclusivas: hasta el 30/09 vale todo el día 30.</summary>
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }

        /// <summary>Calculado por el servidor: si la oferta está en vigor hoy.</summary>
        public bool Vigente { get; set; }

        public string Usuario { get; set; }
        public DateTime FechaModificacion { get; set; }
    }

    public class OfertaPermitidaProductoCreateDTO
    {
        public string Empresa { get; set; }
        public string Producto { get; set; }
        public short CantidadConPrecio { get; set; }
        public short CantidadRegalo { get; set; }
        public bool Denegar { get; set; }
        public string FiltroProducto { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }

        /// <summary>
        /// NestoAPI#589 corte 2: null (cliente que no manda el campo) = en el PUT no se toca la marca y en el POST
        /// queda en false. No puede ir a true con Denegar.
        /// </summary>
        public bool? AcumulaPrecioEspecial { get; set; }

        /// <summary>
        /// NestoAPI#877: 0, 1 o 2 (ver <see cref="OfertaPermitidaProductoDTO.Audiencia"/>). null (cliente que no manda el campo) = en el PUT
        /// no se toca y en el POST queda en 0. Una oferta denegada no puede llevar audiencia.
        /// Desde el 16/12/26 es para los clientes que aún no mandan <see cref="Destinatarios"/> y <see cref="EnLaWeb"/>: 1/2 pone el «Para
        /// quién» y la pone en la web; 0 la quita de la web sin borrar el «Para quién»; si contradice a los otros dos campos, 400.
        /// </summary>
        public byte? Audiencia { get; set; }

        /// <summary>
        /// Ofertas para profesionales (Carlos 16/12/26): «Para quién». null = no tocar (en el POST, sin elegir); 0 = quitarlo (sin elegir);
        /// 1 = solo profesionales; 2 = profesionales y público. Una denegación no puede llevarlo (400).
        /// </summary>
        public byte? Destinatarios { get; set; }

        /// <summary>
        /// Ofertas para profesionales: poner o quitar la oferta de la web. null = no tocar (en el POST, no va a la web). true exige
        /// «Para quién» (400 si no lo tiene). Los clientes nuevos mandan esto y <see cref="Destinatarios"/> y NO mandan Audiencia.
        /// </summary>
        public bool? EnLaWeb { get; set; }
    }
}
