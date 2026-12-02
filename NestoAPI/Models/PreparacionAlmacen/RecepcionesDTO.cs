using System;
using System.Collections.Generic;

namespace NestoAPI.Models.PreparacionAlmacen
{
    // NestoAPI#559 / #553: recibir mercancía con un solo contrato para todos los tipos (compras de proveedor,
    // reposiciones entre almacenes y lo que venga). Lo usan Ariadna y Nesto (por ejemplo, las tiendas al
    // recibir sus reposiciones): nada de esto depende de la app.

    /// <summary>Algo que está por recibir en un almacén.</summary>
    public class RecepcionPendienteDTO
    {
        /// <summary>COMP (pedidos de compra de un proveedor) o REPO (reposición entre almacenes).</summary>
        public string Tipo { get; set; }
        /// <summary>Ariadna#63: el tipo para enseñarlo y filtrar («Compra», «Reposición»). Siempre viene (sin nombre, su código).</summary>
        public string NombreTipo { get; set; }
        /// <summary>COMP: el proveedor. REPO: el número de traspaso.</summary>
        public string Documento { get; set; }
        /// <summary>Lo que se enseña: el nombre del proveedor o «Reposición 80841 desde Alcobendas». Siempre viene.</summary>
        public string Titulo { get; set; }
        /// <summary>
        /// NestoAPI#600: la línea de debajo del título, ya resuelta por el tipo («Proveedor 65 · 2 pedidos · 40 ud. · 01/10»,
        /// «1 línea · 1 ud. · 06/10»). Siempre viene: la app la enseña tal cual.
        /// </summary>
        public string Detalle { get; set; }
        /// <summary>
        /// Sugerencia 581: REPO que una tienda ha mandado aparte a Algete con solo unos productos (ReposicionesTraspasos.Herramienta
        /// «Puntual»), no la del calendario. Ya va en el título («Reposición puntual 80951 desde Alcobendas»); esto es para
        /// marcarla además. False en los demás tipos.
        /// </summary>
        public bool EsPuntual { get; set; }
        public DateTime? Fecha { get; set; }
        /// <summary>COMP: los pedidos de compra que tiene pendientes. REPO: vacío.</summary>
        public List<int> Pedidos { get; set; } = new List<int>();
        /// <summary>Lo que queda por recibir (en una REPO recibida en parte, solo lo pendiente).</summary>
        public int Lineas { get; set; }
        public int Unidades { get; set; }

        // NestoAPI#673: una REPO de la que ya se ha dado de alta una parte (lo leído) y el resto sigue pendiente.

        /// <summary>REPO: ya se ha dado de alta una parte (una o varias recepciones parciales). False en los demás tipos.</summary>
        public bool RecibidaEnParte { get; set; }
        /// <summary>REPO recibida en parte: productos distintos dados de alta en las parciales.</summary>
        public int LineasRecibidas { get; set; }
        /// <summary>REPO recibida en parte: unidades dadas de alta en las parciales.</summary>
        public int UnidadesRecibidas { get; set; }
        /// <summary>REPO recibida en parte: cuándo se hizo la primera parcial.</summary>
        public DateTime? FechaPrimeraParcial { get; set; }
        /// <summary>«Recibido en parte: 1 línea, 2 ud.». Null si no se ha recibido nada en parte. Ya va en <see cref="Detalle"/>.</summary>
        public string TextoRecibidaEnParte { get; set; }
        /// <summary>
        /// Decisión de Carlos (19/10/26): lleva más de 2 días recibida en parte y sin terminar. Las apps lo señalan en la lista y
        /// en el inicio (con <see cref="AvisoRecibidaEnParte"/>).
        /// </summary>
        public bool AvisarRecibidaEnParte { get; set; }
        /// <summary>El aviso para enseñar tal cual si <see cref="AvisarRecibidaEnParte"/>; null si no.</summary>
        public string AvisoRecibidaEnParte { get; set; }
    }

    /// <summary>Un producto que se espera recibir.</summary>
    public class LineaRecepcionDTO : IConFichaProducto, IConCodigosBarras
    {
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public string Familia { get; set; }
        public string Subgrupo { get; set; }
        public short? Tamano { get; set; }
        public string UnidadMedida { get; set; }
        public string UrlFoto { get; set; }
        /// <summary>NestoAPI#681: la referencia del proveedor principal (ProveedoresProducto.ReferenciaProv con Orden = 1), recortada. Null si no hay.</summary>
        public string ReferenciaProveedor { get; set; }
        public string CodigoBarras { get; set; }
        /// <summary>NestoAPI#605: todos los códigos activos del producto (el principal, el primero). Vacía si no tiene.</summary>
        public List<string> CodigosBarras { get; set; } = new List<string>();
        public bool SinCodigo { get; set; }
        /// <summary>
        /// NestoAPI#797: sin código y muestra (subgrupo MMP): se prepara, envía y recibe tecleando, sin etiqueta y sin avisos.
        /// Nunca true con código. Ver <see cref="Infraestructure.PreparacionAlmacen.MuestrasSinCodigo"/>.
        /// </summary>
        public bool SinCodigoAdmitido { get; set; }
        /// <summary>
        /// NestoAPI#884: es una muestra (MMP): una lectura de su código (la etiqueta de su cajón o gaveta, o el envase) NO es una
        /// unidad: la app pide SIEMPRE la cantidad. Ver <see cref="Infraestructure.PreparacionAlmacen.MuestrasSinCodigo.PideCantidad"/>.
        /// </summary>
        public bool PideCantidad { get; set; }
        public bool CodigoDuplicado { get; set; }
        /// <summary>Unidades que se esperan de ese producto (sumadas de todas sus líneas).</summary>
        public int Cantidad { get; set; }
        /// <summary>
        /// Lo que se dio por no servido hace poco (-99) y entra con su pedido si llega, en vez de contar como exceso
        /// (compras de proveedores sin control de pendientes).
        /// </summary>
        public List<RecuperableRecepcionDTO> Recuperables { get; set; } = new List<RecuperableRecepcionDTO>();
    }

    /// <summary>Ariadna#51: lo que ya entró en una recepción en parte (Cantidad = unidades que entraron).</summary>
    public class LineaYaRecibidaDTO : LineaRecepcionDTO
    {
        /// <summary>Quién lo dio de alta (con dominio, como se guarda).</summary>
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    public class RecuperableRecepcionDTO
    {
        public int Pedido { get; set; }
        public int Cantidad { get; set; }
        public DateTime FechaNoServido { get; set; }
    }

    /// <summary>Lo que ha llegado de algo que se había dado por no servido y entra con su pedido.</summary>
    public class LineaRecuperadaDTO
    {
        public int Pedido { get; set; }
        public string Producto { get; set; }
        public int Cantidad { get; set; }
        public DateTime FechaNoServido { get; set; }
        /// <summary>Para enseñarlo tal cual: «3 ud. de 45915 eran del pedido 220396, que se dio por no servido el 28/09…».</summary>
        public string Texto { get; set; }
    }

    public class RecepcionDTO
    {
        public string Tipo { get; set; }
        public string Documento { get; set; }
        public string Titulo { get; set; }
        /// <summary>
        /// Sugerencia 581: REPO que una tienda ha mandado aparte a Algete con solo unos productos (ReposicionesTraspasos.Herramienta
        /// «Puntual»), no la del calendario. Ya va en el título («Reposición puntual 80951 desde Alcobendas»); esto es para
        /// marcarla además. False en los demás tipos.
        /// </summary>
        public bool EsPuntual { get; set; }
        public string Empresa { get; set; }
        public string Almacen { get; set; }
        /// <summary>Si quien pregunta puede terminar esta recepción (depende del tipo).</summary>
        public bool PuedeTerminar { get; set; }
        /// <summary>Hay tipos que de momento solo se pueden leer y comparar (sin terminar).</summary>
        public bool SeTerminaDesdeAqui { get; set; }
        public List<LineaRecepcionDTO> Lineas { get; set; } = new List<LineaRecepcionDTO>();

        /// <summary>
        /// NestoAPI#645: REPO cerrada con etiquetas de bulto (tiene filas en ReposicionesBultos): hay que leer la etiqueta de un
        /// bulto antes de recibirla y mandarla en <see cref="TerminarRecepcionDTO.CodigosBulto"/>. False en las cerradas sin
        /// etiquetas (las de antes) y en los demás tipos: se reciben como siempre.
        /// </summary>
        public bool ExigeEtiqueta { get; set; }
        /// <summary>NestoAPI#645: cuántos bultos lleva (0 si no tiene etiquetas).</summary>
        public int Bultos { get; set; }
        /// <summary>
        /// NestoAPI#645 (decisión de Carlos, 02/12/26): REPO con bultos que se quedó SIN caja física: todo lo leído vigente llegó movido
        /// desde otra reposición (…/Lecturas/Mover) y no se ha leído ninguna etiqueta suya. Se puede terminar sin leer su etiqueta (la
        /// app no la pide, aunque <see cref="ExigeEtiqueta"/> siga a true). Solo en el GET de la recepción; false en todo lo demás.
        /// </summary>
        public bool SinCajaFisica { get; set; }
        /// <summary>NestoAPI#645 (02/12/26): con <see cref="SinCajaFisica"/>, «Esta reposición no tiene caja propia: todo su contenido llegó
        /// en la caja de la reposición 81010. Se puede terminar sin leer su etiqueta.». Null si no.</summary>
        public string TextoSinCajaFisica { get; set; }
        /// <summary>NestoAPI#645 (02/12/26): con <see cref="SinCajaFisica"/>, las reposiciones en cuya caja llegó («81010»). Null si no.</summary>
        public List<string> ContenidoEnReposiciones { get; set; }

        /// <summary>
        /// NestoAPI#673: se puede dar de alta solo lo leído (<see cref="TerminarRecepcionDTO.Parcial"/>) y dejar el resto pendiente.
        /// True en las REPO. Una app solo debe ofrecerlo si viene a true: una API anterior ignoraría Parcial y la terminaría entera.
        /// </summary>
        public bool AdmiteRecibirEnParte { get; set; }

        /// <summary>
        /// NestoAPI#762 (sugerencia 909, Carlos 30/10/26): se recibe SOLO escaneando: nada de cantidades tecleadas. Lo que llegue
        /// sin etiqueta se cuenta unidad a unidad con «Sin etiqueta» (POST …/SinEtiqueta), que avisa al origen y a Compras. True
        /// en las REPO (el origen etiqueta lo que no lleva código); false en las compras de proveedor.
        /// </summary>
        public bool SoloEscaneando { get; set; }
        /// <summary>NestoAPI#673: «Recibido en parte: 1 línea, 2 ud.» si ya se ha dado de alta una parte; null si no.</summary>
        public string TextoRecibidaEnParte { get; set; }
        /// <summary>
        /// Ariadna#51 (reposición 81028, 23/10/26): lo ya dado de alta en recepciones en parte, para que siga en la lista como
        /// «Recibido el 22/10 (Alfredo)» en vez de desaparecer (el almacén creía que se había borrado y lo volvía a leer). Una
        /// fila por recepción parcial y producto, con su ficha y sus códigos como las demás líneas. Null si no está recibida en parte.
        /// </summary>
        public List<LineaYaRecibidaDTO> YaRecibidas { get; set; }

        /// <summary>
        /// NestoAPI#695: lo que quien recibe tiene que saber antes de leer, una cosa por línea, para enseñar tal cual. Hoy, los
        /// productos de la reposición regularizados por inventario en el destino DESPUÉS del envío («El 42267 se regularizó por
        /// inventario el 26/10 a las 14:19 (+1, Paloma), después de enviar la reposición: compruebe que no se cuenta dos veces.»):
        /// la caja estaba allí sin recibir y es probable que ya se contara. Es Almacén quien decide. Vacía si nada que avisar.
        /// </summary>
        public List<string> Avisos { get; set; } = new List<string>();

        // NestoAPI#600: los textos de la confirmación antes de terminar, de su tipo, para que la app no mire el código del
        // tipo. La app sabe lo que se ha leído y elige el caso; el texto es del servidor. Cómo se monta la confirmación:
        // TituloConfirmacion de encabezado; después el resumen de lo leído (de la app); después AvisoCoincide si no falta ni
        // sobra nada ni hay productos que no tocan, o AvisoNoCoincide si no; y, por este orden, AvisoConFaltas si falta algo,
        // AvisoConRecuperadas si algo de lo que sobra es lo dado por no servido, AvisoConSobras si sobra algo más y
        // AvisoConAjenos si se ha leído algo que no se esperaba. Los Aviso* null no se enseñan.

        /// <summary>El encabezado de la confirmación: «¿Terminar la recepción con esto?», «¿Terminar la reposición 80905 con esto?».</summary>
        public string TituloConfirmacion { get; set; }
        /// <summary>Lo leído coincide con lo esperado. Siempre viene.</summary>
        public string AvisoCoincide { get; set; }
        /// <summary>Lo leído no coincide (faltas, sobras o productos que no tocan). Siempre viene.</summary>
        public string AvisoNoCoincide { get; set; }
        /// <summary>Además, si falta algo. Null: nada que añadir.</summary>
        public string AvisoConFaltas { get; set; }
        /// <summary>Además, si sobra algo que no es recuperado. Null: nada que añadir.</summary>
        public string AvisoConSobras { get; set; }
        /// <summary>Además, si algo de lo que sobra es lo dado por no servido hace poco (entra con su pedido). Null: nada que añadir.</summary>
        public string AvisoConRecuperadas { get; set; }
        /// <summary>Además, si se ha leído algo que no se esperaba. Null: nada que añadir.</summary>
        public string AvisoConAjenos { get; set; }
    }

    public class ResultadoCasarRecepcionDTO
    {
        public string Tipo { get; set; }
        public string Documento { get; set; }
        /// <summary>Lo leído coincide con lo esperado: sin faltas, sobras ni productos que no tocan.</summary>
        public bool Cuadra { get; set; }
        /// <summary>Esperado frente a leído por producto. Ajeno = no se esperaba (no pedido / no enviado).</summary>
        public List<DiferenciaPreparacionDTO> Productos { get; set; } = new List<DiferenciaPreparacionDTO>();
        /// <summary>Lo que sobra y en realidad es lo que se dio por no servido hace poco: entrará con su pedido.</summary>
        public List<string> Recuperadas { get; set; } = new List<string>();
    }

    /// <summary>Lo que se manda para terminar una recepción. Vale igual desde Ariadna o desde Nesto.</summary>
    public class TerminarRecepcionDTO
    {
        /// <summary>
        /// Lo genera quien llama, una vez por recepción. Si la respuesta se pierde y se reenvía, no se recibe dos
        /// veces: se contesta que ya estaba terminada.
        /// </summary>
        public Guid IdRecepcion { get; set; }
        /// <summary>Lo contado de cada producto (leído o tecleado).</summary>
        public List<LecturaRecepcionDTO> Lecturas { get; set; } = new List<LecturaRecepcionDTO>();
        public string Dispositivo { get; set; }
        /// <summary>
        /// NestoAPI#645: las etiquetas de bulto leídas («R81010-1», …). Opcional; hace falta al menos una del traspaso si la
        /// recepción dice <see cref="RecepcionDTO.ExigeEtiqueta"/>.
        /// </summary>
        public List<string> CodigosBulto { get; set; } = new List<string>();
        /// <summary>
        /// NestoAPI#673 (solo REPO): dar de alta SOLO lo leído (como mucho lo enviado de cada producto, y nada que no viniera)
        /// y dejar el resto de la reposición pendiente, sin diferencias ni faltas: se comparan al terminarla después. Si lo
        /// leído es exactamente lo enviado, es la recepción entera. IdRecepcion nuevo en cada parcial y en la final.
        /// </summary>
        public bool Parcial { get; set; }
    }

    public class DocumentoRecepcionDTO
    {
        /// <summary>COMP: el pedido de compra.</summary>
        public int Pedido { get; set; }
        /// <summary>COMP: el albarán de compra creado.</summary>
        public int Albaran { get; set; }
    }

    public class ResultadoTerminarRecepcionDTO
    {
        public string Tipo { get; set; }
        public string Documento { get; set; }
        /// <summary>Esta recepción (IdRecepcion) ya se había terminado: no se ha vuelto a hacer nada.</summary>
        public bool YaEstabaTerminada { get; set; }
        /// <summary>
        /// NestoAPI#645 (02/12/26): REPO terminada sin leer su etiqueta porque todo su contenido llegó en la caja de otra reposición
        /// (queda apuntado en Modificaciones «ReposicionSinCajaFisica»; el aviso va en <see cref="Avisos"/>).
        /// </summary>
        public bool SinCajaFisica { get; set; }
        /// <summary>
        /// NestoAPI#673: se ha dado de alta solo lo leído y el resto sigue pendiente (<see cref="LineasPendientes"/>,
        /// <see cref="UnidadesPendientes"/>). False si se ha terminado entera (también si la parcial lo completaba todo).
        /// </summary>
        public bool Parcial { get; set; }
        /// <summary>NestoAPI#673: tras una parcial, los productos que siguen pendientes de recibir.</summary>
        public int LineasPendientes { get; set; }
        /// <summary>NestoAPI#673: tras una parcial, las unidades que siguen pendientes de recibir.</summary>
        public int UnidadesPendientes { get; set; }
        public List<DocumentoRecepcionDTO> Documentos { get; set; } = new List<DocumentoRecepcionDTO>();
        /// <summary>Productos leídos que no estaban en lo esperado: no han entrado.</summary>
        public List<DiferenciaPreparacionDTO> NoEsperados { get; set; } = new List<DiferenciaPreparacionDTO>();
        /// <summary>Lo que tiene que saber quien recibe (y, en compras, lo que se ha avisado a Compras).</summary>
        public List<string> Avisos { get; set; } = new List<string>();
        /// <summary>Lo que ha entrado con un pedido que se había dado por no servido (no es exceso).</summary>
        public List<LineaRecuperadaDTO> Recuperadas { get; set; } = new List<LineaRecuperadaDTO>();
        /// <summary>
        /// REPO (#553): los productos en que lo leído NO coincide con lo enviado. Ha entrado en el destino lo leído, también
        /// lo que no venía; la salida del origen no se ha tocado. Esperado = enviado, Leido = lo que ha entrado, Diferencia =
        /// Leido − Esperado (negativo: falta; positivo: sobra) y Ajeno = no venía en la reposición. Vacía si coincide.
        /// </summary>
        public List<DiferenciaPreparacionDTO> Diferencias { get; set; } = new List<DiferenciaPreparacionDTO>();
        /// <summary>
        /// REPO (#553): a quién se ha informado de las diferencias (quien creó el traspaso, p. ej. «NUEVAVISION\Andre», o
        /// «Almacén» si no se sabe). Null si no había diferencias (o en un ensayo: no se avisa a nadie).
        /// </summary>
        public string AvisadoA { get; set; }
        /// <summary>NestoAPI#600: qué va a aparecer en Ubicar («Lo recibido ya aparece en Ubicar»). Null si el tipo no dice nada.</summary>
        public string AvisoUbicar { get; set; }
        /// <summary>
        /// NestoAPI#600: todo lo que hay que enseñar al mozo al terminar, ya montado (lo que ha entrado, lo que no, las
        /// diferencias, lo recuperado, los avisos y <see cref="AvisoUbicar"/>), una cosa por línea. La app lo enseña tal cual.
        /// </summary>
        public string Mensaje { get; set; }

        /// <summary>
        /// Ensayo (?ensayo=true, solo Admin o Dirección): el mismo código que al terminar de verdad, dentro de una
        /// transacción que se deshace SIEMPRE. No se ha guardado nada ni se ha avisado a nadie.
        /// </summary>
        public bool Ensayo { get; set; }
        /// <summary>Las filas implicadas antes de terminar (solo en un ensayo).</summary>
        public List<FilaEnsayoDTO> FilasAntes { get; set; }
        /// <summary>Las mismas filas justo antes de deshacer (solo en un ensayo que ha ido bien).</summary>
        public List<FilaEnsayoDTO> FilasDespues { get; set; }
        /// <summary>
        /// REPO con diferencias (solo en un ensayo): las mismas filas después de ajustar el diario de entrada a lo leído y
        /// antes de contabilizarlo (después de contabilizar ya no están en PreExtrProducto).
        /// </summary>
        public List<FilaEnsayoDTO> FilasTrasAjustar { get; set; }
        /// <summary>El error real (procedimiento, trigger, restricción o motivo de negocio) si el ensayo ha fallado.</summary>
        public string ErrorEnsayo { get; set; }
    }

    /// <summary>
    /// Ariadna#51 (corte 2): lo leído de una recepción en curso, guardado en el servidor y sumado (Nesto y Ariadna, en
    /// cualquier equipo, ven lo mismo). Es la respuesta de GET, POST y DELETE de …/Recepciones/{tipo}/{documento}/Lecturas.
    /// </summary>
    public class LecturasRecepcionEnCursoDTO
    {
        /// <summary>El de la recepción en curso, el mismo para todos los equipos: el que se manda al Terminar.</summary>
        public Guid IdRecepcion { get; set; }
        /// <summary>Lo leído de cada producto, ya sumado (solo lo que queda en más de cero), en el orden en que se leyó.</summary>
        public List<LecturaRecepcionDTO> Lecturas { get; set; } = new List<LecturaRecepcionDTO>();
        /// <summary>Las etiquetas de bulto leídas (sin las quitadas), en el orden en que se leyeron.</summary>
        public List<string> CodigosBulto { get; set; } = new List<string>();
        /// <summary>Quién ha leído algo en esta recepción y cuándo por última vez (lo más reciente primero).</summary>
        public List<EquipoRecepcionDTO> Equipos { get; set; } = new List<EquipoRecepcionDTO>();
        /// <summary>
        /// NestoAPI#645 corte 2 (mezclas): SOLO en la respuesta del POST …/REPO/{traspaso}/Lecturas. Si un producto leído en ese POST no
        /// es de esta reposición pero sí está pendiente en otra del MISMO origen y destino, cuál («¿lo cuento en esa?»). Null si no.
        /// La lectura YA está apuntada en esta reposición: para contarla en la otra, POST …/Lecturas/Mover.
        /// </summary>
        public OtraReposicionDTO OtraReposicion { get; set; }
    }

    /// <summary>
    /// NestoAPI#645 corte 2 (decisión 4 de Carlos, 15/10/26): el producto leído al recibir es de otra reposición pendiente del mismo origen
    /// (caso: Paloma metió los productos de la puntual dentro de la caja de la automática).
    /// </summary>
    public class OtraReposicionDTO
    {
        /// <summary>El número de traspaso de la otra reposición («81011»): el Documento que se manda a …/Lecturas/Mover.</summary>
        public string Documento { get; set; }
        /// <summary>«Puntual», «Automatica» u otra herramienta de ReposicionesTraspasos; null si no consta (las de Nesto viejo).</summary>
        public string Tipo { get; set; }
        public bool EsPuntual { get; set; }
        /// <summary>El almacén de origen (el mismo que el de la reposición que se está recibiendo).</summary>
        public string Origen { get; set; }
        /// <summary>El almacén que recibe.</summary>
        public string Destino { get; set; }
        public string Producto { get; set; }
        /// <summary>Lo pendiente de ese producto en la otra: lo enviado que sigue en el diario menos lo ya leído en su recepción en curso.</summary>
        public int CantidadPendiente { get; set; }
        /// <summary>El IdCliente de la lectura que lo ha hecho saltar (el que se manda a …/Lecturas/Mover).</summary>
        public Guid IdCliente { get; set; }
        /// <summary>«Este producto es de la reposición puntual 81011; ¿lo cuento en esa?».</summary>
        public string Texto { get; set; }
    }

    /// <summary>NestoAPI#645 corte 2: POST …/REPO/{traspaso}/Lecturas/Mover. «Cuéntalo en esa».</summary>
    public class MoverLecturaRecepcionDTO
    {
        /// <summary>El IdCliente de la lectura ya apuntada en esta reposición (el de <see cref="OtraReposicionDTO.IdCliente"/>).</summary>
        public Guid IdCliente { get; set; }
        /// <summary>El traspaso de la otra reposición (<see cref="OtraReposicionDTO.Documento"/>).</summary>
        public string Documento { get; set; }
        /// <summary>Opcional: el equipo que lo pide (si no, la cabecera X-Dispositivo).</summary>
        public string Dispositivo { get; set; }
    }

    /// <summary>NestoAPI#645 corte 2: la respuesta de …/Lecturas/Mover.</summary>
    public class ResultadoMoverLecturaRecepcionDTO
    {
        /// <summary>False si ya estaba movida (un reintento): no se ha vuelto a mover nada.</summary>
        public bool Movida { get; set; }
        public string Producto { get; set; }
        public int Cantidad { get; set; }
        /// <summary>El traspaso donde ahora cuenta.</summary>
        public string Documento { get; set; }
        /// <summary>«Contado en la reposición puntual 81011.»</summary>
        public string Texto { get; set; }
        /// <summary>Lo leído en curso de ESTA reposición, después de mover (lo mismo que el GET …/Lecturas).</summary>
        public LecturasRecepcionEnCursoDTO Lecturas { get; set; }
        /// <summary>Lo leído en curso de la OTRA reposición, después de mover.</summary>
        public LecturasRecepcionEnCursoDTO LecturasOtra { get; set; }
    }

    /// <summary>Ariadna#51: un usuario en un dispositivo que ha leído algo en la recepción en curso.</summary>
    public class EquipoRecepcionDTO
    {
        public string Usuario { get; set; }
        public string Dispositivo { get; set; }
        public DateTime Ultima { get; set; }
    }

    /// <summary>
    /// Ariadna#51: un apunte de lo leído (POST …/Lecturas). Producto o CodigoBulto; Cantidad positiva al leer y negativa al
    /// quitar. IdCliente lo genera el dispositivo: reenviarlo no lo apunta dos veces.
    /// </summary>
    public class LecturaRecepcionEnCursoDTO
    {
        public Guid IdCliente { get; set; }
        public string Producto { get; set; }
        public string CodigoBulto { get; set; }
        public int Cantidad { get; set; }
        public string Dispositivo { get; set; }
        /// <summary>Cuándo se leyó en el dispositivo. Sin ella, la hora del servidor.</summary>
        public DateTime? Fecha { get; set; }
    }
}
