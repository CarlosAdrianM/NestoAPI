using System;

namespace NestoAPI.Models.OfertasCombinadas
{
    public class OfertaPermitidaFamiliaDTO
    {
        public int NOrden { get; set; }
        public string Empresa { get; set; }
        public string Familia { get; set; }
        public string FamiliaDescripcion { get; set; }
        public short CantidadConPrecio { get; set; }
        public short CantidadRegalo { get; set; }
        public string FiltroProducto { get; set; }
        // NestoAPI#564: subgrupo al que se limita la regla (null = toda la familia) y si es una
        // denegación (prohíbe el N+M en vez de permitirlo).
        public string SubGrupo { get; set; }
        public bool Denegar { get; set; }
        // Sugerencia 643 (Manuel): caducidad de la oferta. Nulas = sin límite por ese lado
        // (sin FechaHasta = permanente). Inclusivas: hasta el 30/09 vale todo el día 30.
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        /// <summary>Calculado por el servidor: si la oferta está en vigor hoy.</summary>
        public bool Vigente { get; set; }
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

        public string Usuario { get; set; }
        public DateTime FechaModificacion { get; set; }
    }

    public class OfertaPermitidaFamiliaCreateDTO
    {
        public string Empresa { get; set; }
        public string Familia { get; set; }
        public short CantidadConPrecio { get; set; }
        public short CantidadRegalo { get; set; }
        public string FiltroProducto { get; set; }
        // NestoAPI#564: los dos campos son opcionales para que los Nesto antiguos (que no los
        // mandan) sigan funcionando.
        // - POST: null → SubGrupo sin informar (toda la familia) y Denegar = false.
        // - PUT: null → se CONSERVA lo que ya tenga la fila (un Nesto antiguo no borra una
        //   denegación ni su subgrupo al editar la cantidad). Para quitar el subgrupo hay que
        //   mandar la cadena vacía "".
        public string SubGrupo { get; set; }
        public bool? Denegar { get; set; }

        // Sugerencia 643: vigencia de la oferta (null = sin límite por ese lado).
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }

        /// <summary>
        /// Sugerencia 643: en el PUT, las fechas solo se tocan si llega a true. Un Nesto antiguo no
        /// manda fechas ni este campo, y sin él no se distinguiría «no las conozco» de «quítalas»:
        /// editar la cantidad desde un Nesto viejo dejaría permanente una oferta que caduca.
        /// En el POST da igual: las fechas que lleguen (o null) son las de la oferta nueva.
        /// </summary>
        public bool ActualizarFechas { get; set; }

        /// <summary>
        /// NestoAPI#877: 0, 1 o 2. null (Nesto que no manda el campo) = en el PUT no se toca y en el POST queda en 0.
        /// Desde el 16/12/26, para los Nesto que aún no mandan <see cref="Destinatarios"/> y <see cref="EnLaWeb"/> (mismas reglas que en las de producto).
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
