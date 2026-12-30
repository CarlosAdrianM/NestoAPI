using NestoAPI.Models.PedidosBase;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Runtime.Serialization;

namespace NestoAPI.Models.PedidosVenta
{
    public class PedidoVentaDTO : PedidoBase<LineaPedidoVentaDTO>
    {
        public PedidoVentaDTO() : base()
        {
            Lineas = new HashSet<LineaPedidoVentaDTO>();
            Prepagos = new HashSet<PrepagoDTO>();
            Efectos = new List<EfectoPedidoVentaDTO>();
        }
        public bool Agrupada { get; set; }
        public string ccc { get; set; }
        public string cliente { get; set; }
        public string comentarios { get; set; }
        public string comentarioPicking { get; set; }
        // NestoAPI#253: casilla "Avisar con importe cuando coja picking" (Nesto#389, NestoApp#140)
        public bool avisarConImporteAlCogerPicking { get; set; }
        public string contacto { get; set; }
        public string contactoCobro { get; set; }
        public bool crearEfectosManualmente { get; set; }
        public decimal DescuentoCliente
        {
            get => DescuentoEntidad;
            set => DescuentoEntidad = value;
        }
        public string empresa { get; set; }
        public bool EsPresupuesto { get; set; }
        public Nullable<System.DateTime> fecha { get; set; }
        public string formaPago { get; set; }
        public string iva { get; set; }
        public bool mantenerJunto { get; set; }
        public decimal noComisiona { get; set; }
        public bool notaEntrega { get; set; }
        /// <summary>
        /// NestoAPI#757: en una nota de entrega, "Entrega" o "Recogida" (NotasEntregaCabecera; sin fila, "Entrega"); null si no es
        /// nota. Al leer, de solo lectura: el PUT del pedido lo ignora (se cambia con PUT api/NotasEntrega/{empresa}/{pedido}/Cabecera).
        /// Al crear (POST), lo honra para Almacén, Administración, Dirección e Informática.
        /// </summary>
        public string tipoNotaEntrega { get; set; }
        /// <summary>NestoAPI#757: los bultos de la nota (solo cuentan en Recogida; sin fila, 1); null si no es nota. Como tipoNotaEntrega.</summary>
        public short? bultosNota { get; set; }
        /// <summary>NestoAPI#757: la factura que se devuelve en una nota de recogida, o null. Como tipoNotaEntrega.</summary>
        public string facturaOriginalNota { get; set; }
        /// <summary>
        /// NestoAPI#881: SOLO al crear (POST) una nota de entrega o de recogida: el tipo de servicio técnico (por Id, o por nombre: si no
        /// existe se crea) y, opcional, los minutos tecleados. Al leer van a null: se leen y se cambian con GET/PUT
        /// api/NotasEntrega/{empresa}/{pedido}/ServicioTecnico.
        /// </summary>
        public int? tipoServicioTecnicoId { get; set; }
        /// <summary>NestoAPI#881: ver <see cref="tipoServicioTecnicoId"/>.</summary>
        public string tipoServicioTecnicoNombre { get; set; }
        /// <summary>NestoAPI#881: ver <see cref="tipoServicioTecnicoId"/> (1..600).</summary>
        public int? minutosServicio { get; set; }
        public int numero { get; set; }
        public string origen { get; set; }
        public string periodoFacturacion { get; set; }
        [Required]
        public string plazosPago { get; set; }
        public Nullable<System.DateTime> primerVencimiento { get; set; }
        public string ruta { get; set; }

        private bool? recogeEnTiendaRecibido;
        /// <summary>
        /// NestoAPI#571: «Recoge en tienda». No hay columna: la ruta es la verdad (AM, ALC o REI, <see
        /// cref="Infraestructure.PedidosVenta.TiendasRecogida.EsRutaDeRecogida"/>).
        /// <para>Al LEER siempre trae valor, calculado de <see cref="ruta"/> (GET, respuesta del POST y del PUT y cualquier
        /// otro sitio que devuelva el DTO). Al ESCRIBIR, lo que manda el cliente se guarda aparte (<see
        /// cref="RecogeEnTiendaRecibido"/>): null = el cliente no sabe nada del dato y no se toca nada (Nesto y la NestoApp
        /// publicadas). Con valor, el POST y el PUT lo traducen a ruta (<see cref="Infraestructure.PedidosVenta.RecogeEnTienda"/>).</para>
        /// </summary>
        public bool? RecogeEnTienda
        {
            get => Infraestructure.PedidosVenta.TiendasRecogida.EsRutaDeRecogida(ruta);
            set => recogeEnTiendaRecibido = value;
        }

        /// <summary>NestoAPI#571: lo que mandó el cliente en <see cref="RecogeEnTienda"/> (null si no lo mandó).</summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool? RecogeEnTiendaRecibido => recogeEnTiendaRecibido;

        public string serie { get; set; }
        public bool servirJunto { get; set; }
        /// <summary>NestoAPI#482: modo de servicio (1..4, ver Constantes.Pedidos.ModosServicio; 5 = retenido, #698). Null = el
        /// cliente no lo manda y se deriva de servirJunto. Al leer, siempre viene con valor.</summary>
        public byte? modoServicio { get; set; }
        /// <summary>
        /// NestoAPI#704 (caso 929152): de dónde sale el modoServicio que manda el cliente, para poder demostrar después si lo eligió el
        /// vendedor o venía puesto: «Usuario» (lo eligió en el selector), «Sugerido» (la sugerencia de ModoServicioSugerido aplicada sin
        /// tocarla), «PorDefecto» (parámetro o defecto del cliente) o «Corregido» (tras un rechazo de #518 o porque dejó de tener
        /// sentido, #187). Opcional; null = cliente antiguo. Solo se graba (PedidosModoServicioOrigen), no cambia nada del pedido.
        /// </summary>
        public string OrigenModoServicio { get; set; }
        /// <summary>
        /// NestoAPI#704: la sugerencia que el cliente tenía en pantalla al grabar (el Modo que le devolvió ModoServicioSugerido), si la
        /// manda. Opcional. Junto con la que calcula el servidor al grabar, dice si el stock cambió entre medias. Solo se graba.
        /// </summary>
        public byte? ModoServicioSugerido { get; set; }
        /// <summary>NestoAPI#698: la retención viva («hasta nuevo aviso») cuando modoServicio es 5; null si no está retenido. Solo lectura:
        /// se pone y se quita con POST …/Retener y …/Liberar, nunca en el PUT.</summary>
        public Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO retencion { get; set; }
        /// <summary>NestoAPI#542: modo de facturación (1 por entregas, 2 al completar el pedido, 3 todo ahora y lo
        /// pendiente después; ver Constantes.Pedidos.ModosFacturacion). Null = el cliente no lo manda y se
        /// deriva de mantenerJunto. Al leer, siempre viene con valor.</summary>
        public byte? modoFacturacion { get; set; }
        /// <summary>NestoAPI#542: en una nota de entrega creada por la API con lo pendiente de un pedido
        /// facturado entero, el número de ese pedido. Solo lectura.</summary>
        public int? pedidoOrigen { get; set; }
        /// <summary>NestoAPI#542: el albarán de ese pedido del que sale lo pendiente. Solo lectura.</summary>
        public int? albaranOrigen { get; set; }
        /// <summary>NestoAPI#688: «¿Servir lo pendiente en cuanto haya stock?» (solo con modoFacturacion 3). Al leer, el valor
        /// efectivo con «Todo ahora» (NULL guardado = sin marcar, como hasta ahora) y null cuando no aplica (otro modo de
        /// facturación), para que quien reenvía lo leído reciba la casilla marcada por defecto al pasar a «Todo ahora». Al grabar, null = no cambia; al elegir «Todo ahora» sin
        /// informarla, marcada. En una nota de entrega, si la nota sale sola en cuanto haya stock (la cambia
        /// POST api/PedidosVenta/{empresa}/{nota}/ServirPendienteAlHaberStock).</summary>
        public bool? servirPendienteAlHaberStock { get; set; }
        public string suPedido { get; set; }
        /// <summary>
        /// Nesto#588: ¿alguna línea pendiente o en curso se entrega después de la fecha de entrega mínima de hoy? La MISMA regla que
        /// la lista de pedidos (<see cref="Infraestructure.PedidosVenta.FechasFuturasPedido"/>; ruta interna con su día de reparto,
        /// NestoAPI#764). Solo de salida: lo rellenan GET, POST y PUT; null = no se ha podido calcular (el cliente, como antes).
        /// </summary>
        public bool? tieneFechasFuturas { get; set; }
        /// <summary>
        /// NestoAPI#873: la versión del pedido guardado (opaca, <see cref="Infraestructure.PedidosVenta.VersionPedidoVenta"/>). La
        /// rellenan GET y POST; el cliente la devuelve en el PUT y, si ya no es la del pedido guardado, 409 PEDIDO_CAMBIADO sin
        /// guardar nada. Null (NestoApp, TiendasNuevaVision, Nesto viejo) = como antes, pero sin poder quitar prepagos que no trae.
        /// </summary>
        public string Version { get; set; }
        /// <summary>
        /// Carlos 04/12/26 (aditivo): la fecha del último cambio CON NOMBRE del pedido (lo más reciente de cabecera, líneas, prepagos y
        /// efectos, <see cref="Infraestructure.PedidosVenta.VersionPedidoVenta.UltimaModificacion"/>) cuando se leyó con esta Version, en la
        /// hora del servidor. La rellenan el GET y el pedido guardado del PUT/POST («?devolverPedido=true»). El cliente la devuelve en el PUT:
        /// si da 409, solo se dice quién lo ha cambiado si ese cambio es posterior a esta fecha (si no, el cambio no tiene autor conocido:
        /// picking, procedimientos, jobs…). Null = como antes.
        /// </summary>
        public DateTime? UltimaModificacion { get; set; }
        /// <summary>
        /// Permisos de los pedidos (Carlos 02/12/26): si el usuario del token puede modificar (o borrar) este pedido. Solo de SALIDA, en el
        /// GET de un pedido: también en sombra (para que las pantallas lo vayan pintando aunque aún no se bloquee). Null = no calculado
        /// (interruptor apagado, cliente de la tienda, fallo al calcularlo o cualquier otra respuesta): tratarlo como «sí».
        /// </summary>
        public bool? PuedeModificar { get; set; }
        /// <summary>Permisos de los pedidos (02/12/26): por qué no puede (de usted), el mismo texto del 403 PEDIDO_AJENO. Null si puede.</summary>
        public string MotivoNoPuedeModificar { get; set; }
        /// <summary>
        /// NestoAPI#889 (Black Friday 2026, Carlos 24/11/26): qué ha contestado el vendedor a la pregunta de
        /// <c>POST api/PedidosVenta/AvisoCampanaSoloEnStock</c>. Solo de entrada (POST y PUT; al leer va null). Null o vacío = como
        /// siempre (se guarda y el aviso sale después). «QuitarDescuento» = lo que no hay en stock va sin el descuento de la campaña (la
        /// línea se parte si hace falta). «MantenerDescuento» = se guarda tal cual y no se vuelve a avisar.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string CampanaSoloEnStock { get; set; }
        /// <summary>
        /// NestoAPI#873 (ampliación): solo en la respuesta del POST con «?devolverPedido=true»: el pedido tal como ha quedado en la
        /// BD (el del GET, con los Nº de orden de sus líneas) y su Version, leídos de forma coherente. Null en lo demás (no viaja).
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public PedidoVentaDTO PedidoGuardado { get; set; }
        /// <summary>
        /// Caso 931007 (Carlos 18/11/26): qué hacer con lo que el PUT añade a un pedido EN PREPARACIÓN (picking vivo o albarán de hoy) que sale
        /// hoy. «PedidoNuevo» = lo añadido va en un pedido nuevo (lo crea la API; su número en RespuestaModificacionPedidoDTO.PedidoNuevo);
        /// «PedirAlmacen» = se guarda en el mismo pedido y se pregunta a Almacén si entra en el envío de hoy (solo si la agencia no lo tiene).
        /// «Ampliar» = la respuesta al 409 PICKING_DEL_DIA_CERRADO (<see cref="AvisaPickingCerrado"/>).
        /// Null (NestoApp, Nesto viejo) = si hace falta elegir, 409 PEDIDO_EN_PREPARACION sin guardar nada. Solo de entrada.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string AmpliacionEnPreparacion { get; set; }
        /// <summary>
        /// Carlos 30/12/26 (picking por tandas): el cliente sabe preguntar por el picking del día ya cerrado. Con true, un PUT que añade producto,
        /// pasado el corte, a un pedido de la lista de hoy que todavía no tiene picking contesta 409 PICKING_DEL_DIA_CERRADO (error.message y
        /// error.details.Opciones = «Ampliar» y «PedidoNuevo») sin guardar nada; se repite el PUT con la opción en AmpliacionEnPreparacion. Null o
        /// false (NestoApp, Nesto viejo): se guarda como siempre en el mismo pedido, con lo nuevo para el siguiente laborable. Solo de entrada.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? AvisaPickingCerrado { get; set; }
        /// <summary>
        /// Caso 931007: solo de salida, en el DTO que devuelve UnirPedidos cuando lo añadido ha ido a un pedido nuevo: su número.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? PedidoNuevoAmpliacion { get; set; }
        /// <summary>Caso 931007: la ampliación ya está decidida (el PUT interno del pedido nuevo): no se vuelve a mirar. Nunca viaja.</summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool AmpliacionResuelta { get; set; }
        /// <summary>
        /// Incidencia 1460: el modo que eligió el usuario se ha cambiado a «Según vaya entrando» por ser un pedido de tienda
        /// (<c>AplicarModoCorregido</c>). Solo para que el mensaje de «Servir junto» lo diga. Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool ModoCorregidoPorTienda { get; set; }
        /// <summary>
        /// Caso 931007: los Nº de orden de las líneas añadidas que salen hacia un pedido nuevo (el «No» de Almacén): el PUT las quita aunque
        /// el pedido tenga picking y sea después del corte. Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal HashSet<int> LineasQuePasanAPedidoNuevo { get; set; }
        public string vendedor { get; set; }
        public bool vistoBuenoPlazosPago { get; set; }
        public bool CreadoSinPasarValidacion { get; set; }
        /// <summary>
        /// Carlos 26/11/26: quién AUTORIZÓ el pedido cuando lo pidió otro (solicitud de autorización): sale en el correo «Pedido nuevo»,
        /// junto al aviso en rojo. Lo pone el servidor al autorizar; no viaja (ni se lee de lo que mande un cliente).
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public string AutorizadoPor { get; set; }
        /// <summary>
        /// Pedido 931846 (Carlos 27/11/26): el pedido nuevo lo ha creado el sistema al separar de este pedido lo que se le añadió cuando ya
        /// estaba en preparación (<c>AmpliacionPedidoEnPreparacion.ConstruirPedidoNuevo</c>). Solo para que el correo lo diga. Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal int? SeparadoDelPedido { get; set; }
        /// <summary>
        /// Pedido 931846: la marca <see cref="CreadoSinPasarValidacion"/> la ha puesto el sistema, no el usuario, porque las líneas ya pasaron la
        /// validación al añadirse al pedido original (el «No» de Almacén o el vencimiento). El correo no dice «creado sin pasar validación»;
        /// solo avisa si hoy no la pasaría. Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool ValidadoAlAnadirse { get; set; }
        /// <summary>
        /// NestoAPI#712: aviso de fecha de entrega lejana (más de 60 días). Null = el cliente no sabe preguntar y graba como
        /// siempre, sin aviso. False = la API comprueba y, si alguna línea nueva o con la fecha cambiada va a más de 60 días,
        /// rechaza con FECHA_ENTREGA_LEJANA (400) y la pregunta en el mensaje. True = el usuario ya ha dicho que sí.
        /// </summary>
        public bool? ConfirmarFechaEntregaLejana { get; set; }
        /// <summary>
        /// NestoAPI#715 (corte 4, AÚN SIN EFECTO): el equivalente de ConfirmarFechaEntregaLejana para las señales de anomalía
        /// (cantidad, precio, descuento, importe fuera de lo habitual). En el corte 1 el modo es Sombra: la API registra las
        /// señales en PedidosAnomalias y no mira este flag. Cuando Anomalias:Modo sea Activo: null = el cliente no sabe
        /// preguntar y graba como siempre; false = la API comprueba y rechaza con ANOMALIA_PEDIDO (400); true = el usuario ya
        /// ha dicho que sí.
        /// </summary>
        public bool? ConfirmarAnomalias { get; set; }
        /// <summary>
        /// NestoAPI#732: al quitar (o poner a 0, o cambiar de producto) la línea que justifica una inscripción gratuita por compra a
        /// un evento, el PUT contesta 409 PEDIDO_JUSTIFICA_INSCRIPCIONES_EVENTO con la pregunta en el mensaje y las inscripciones en
        /// error.details.inscripciones, sin guardar nada. True = el usuario ya ha dicho que sí: se guarda el pedido, se anulan esas
        /// inscripciones y se avisa a la tienda del evento (y la respuesta trae el aviso INSCRIPCIONES_EVENTO_ANULADAS). Null o
        /// false = se pregunta.
        /// </summary>
        public bool? ConfirmarAnularInscripcionesEventos { get; set; }
        /// <summary>
        /// NestoAPI#538 (Carlos 11/12/26): qué hacer si el PUT deja el pedido sin ninguna línea (sin contar portes ni la comisión de
        /// reembolso). Null = se pregunta: 409 PEDIDO_SIN_LINEAS sin guardar nada (error.details.puedeBorrarse y, si no se puede,
        /// error.details.motivo). «Borrar» = el pedido se borra por el mismo camino y con las mismas comprobaciones que el DELETE (si no se
        /// puede, 409 PEDIDO_NO_SE_PUEDE_BORRAR y no se vacía) y la respuesta lleva PedidoBorrado = true.
        /// </summary>
        public string SiQuedaSinLineas { get; set; }
        /// <summary>
        /// Carlos 11/12/26: el cliente sabe preguntar por los productos repetidos (el Nesto nuevo lo manda a true). Con true, un PUT con
        /// líneas nuevas (id 0) de productos que el pedido ya tenía contesta 409 PRODUCTOS_REPETIDOS (error.details.repetidos
        /// [{producto, nombre, cantidadQueYaTenia, cantidadQueSeAnade}] y error.details.puedeConfirmar = true) sin guardar nada. Null o
        /// false (NestoApp, Nesto viejo): se guarda como siempre. Ver ReglaProductosRepetidos.
        /// </summary>
        public bool? AvisaRepetidos { get; set; }
        /// <summary>Carlos 11/12/26: el usuario ya ha dicho que sí a los productos repetidos: el PUT se guarda como hoy.</summary>
        public bool? ConfirmarRepetidos { get; set; }
        /// <summary>
        /// Carlos 15/12/26: el cliente sabe preguntar por el resto al contado. Con true, un POST o PUT que deja el pedido «Por entregas» con
        /// plazos partidos que la ficha solo admite desde un importe (y eso es nuevo en este guardado) contesta 409 RESTO_AL_CONTADO_SIN_ACEPTAR
        /// (error.details.plazosPago, error.details.importeMinimo y error.details.puedeConfirmar = true) sin guardar nada. Null o false
        /// (NestoApp, Nesto viejo): se guarda como siempre, sin aceptación (el resto se factura con sus plazos) y con el aviso
        /// RestoAlContadoSinAceptar en los avisos. Ver ReglaRestoAlContado.
        /// </summary>
        public bool? AvisaRestoAlContado { get; set; }
        /// <summary>
        /// Carlos 15/12/26: el usuario acepta que, después de la primera factura, lo que le quede por facturar al pedido por debajo del mínimo
        /// de la ficha se facture al contado. Se guarda con su usuario y fecha al guardar el pedido (aviso RestoAlContadoAceptado).
        /// </summary>
        public bool? AceptaRestoAlContado { get; set; }
        /// <summary>
        /// Carlos 22/12/26 (pedido 933660): el cliente sabe preguntar por lo cobrado de más. Con true, un PUT que baja el total del pedido
        /// (líneas sin facturar) de forma que lo ya cobrado (prepagos sin facturar + enlaces de pago cobrados que aún no son un prepago) pasa a
        /// superarlo, o a superarlo en más que antes, contesta 409 COBRO_SUPERA_TOTAL (error.details.cobrado, totalAnterior, totalNuevo,
        /// sobra, sobraAntes y puedeConfirmar = true) sin guardar nada. Null o false (NestoApp, TiendasNuevaVision, Nesto viejo): se guarda
        /// como siempre, sin aviso. Ver ReglaCobroSuperaTotal.
        /// </summary>
        public bool? AvisaCobroSuperaTotal { get; set; }
        /// <summary>
        /// Carlos 22/12/26: el usuario sabe que sobra dinero y guarda igualmente: se guarda, campana a Administración (pedido, cliente y cuánto
        /// sobra) y rastro en Modificaciones (Tabla «CobroSuperaTotal»); en la respuesta, el aviso «CobroSuperaTotal».
        /// </summary>
        public bool? ConfirmarCobroSuperaTotal { get; set; }
        /// <summary>
        /// Incidencia 1790 (Carlos 29/12/26): el cliente sabe preguntar por los portes de una nota de entrega que pasa de recogerse a enviarse. Con
        /// true, si no llega al mínimo, el PUT contesta 409 NOTA_ENVIO_SIN_PORTES (error.details.portes, base, minimo, falta, puedeConfirmar y opciones
        /// [{Codigo, Texto}]) sin guardar nada. Null o false: 400, tampoco se guarda. Ver ReglaCambioEntregaNota.
        /// </summary>
        public bool? AvisaPortesNota { get; set; }
        /// <summary>
        /// Incidencia 1790: la opción elegida en ese 409. «FacturaSoloPortes»: se guarda la nota y se crea un pedido nuevo solo con los portes.
        /// </summary>
        public string PortesNota { get; set; }
        /// <summary>
        /// NestoAPI#538: el PUT lo hace la propia API (unir pedidos deja la ampliación vacía a propósito): no se pregunta por el pedido
        /// que se queda sin líneas. Nunca viaja.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool PermitirQuedarSinLineas { get; set; }
        /// <summary>
        /// Issue #159: permite al vendedor marcar un pedido para que no se le cobre la comisión
        /// por contra reembolso, aunque la forma de pago sea EFC. Solo tiene efecto si la fecha
        /// actual es anterior a <see cref="Constantes.Pedidos.FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO"/>;
        /// a partir de esa fecha el backend ignora el flag y siempre aplica la comisión si procede.
        /// </summary>
        public bool NoCobrarComisionReembolso { get; set; }
        /// <summary>
        /// Issue #218: casilla "Añadir portes al pedido" de PlantillaVenta. Default <c>true</c>
        /// por retrocompatibilidad (los clientes que no lo envíen se comportan como hasta ahora).
        /// Solo los grupos Almacén y Compras pueden desmarcarlo para suprimir portes; el resto de
        /// usuarios lo llevan siempre, y REI/ALC nunca añaden portes aunque venga <c>true</c>.
        /// La autorización real la hace el servidor (no fiarse de este flag).
        /// </summary>
        public bool AnadirPortes { get; set; } = true;
        /// <summary>
        /// NestoAPI#670: el Guid de la sesión de sugerencias de la plantilla (el IdSesion de api/SugerenciasProductos/Calcular).
        /// Opcional. Al guardar, se enlaza la sesión con el pedido y se marca qué sugerencias entraron en él.
        /// </summary>
        public Guid? IdSesionSugerencias { get; set; }

        /// <summary>
        /// NestoAPI#691 (Nesto#543): solo en la respuesta del POST. Los pedidos que la API ha creado aparte al guardar: cada curso
        /// va en su propio pedido (serie CV, prepago), con Motivo «Cursos». Null si no hay ninguno.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<Infraestructure.Eventos.PedidoAdicionalDTO> PedidosAdicionales { get; set; }

        /// <summary>
        /// NestoAPI#691: solo en la respuesta del POST. Los cursos que NO se han podido crear después de crear el pedido (y por qué),
        /// para que el vendedor inscriba a la clienta desde el evento. Null si no ha fallado ninguno.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> AvisosCursos { get; set; }

        /// <summary>
        /// NestoAPI#764: solo en la respuesta del POST. Avisos NO bloqueantes del pedido recién grabado, con la misma forma que los
        /// del PUT (RespuestaModificacionPedidoDTO.Avisos), p. ej. «ClienteCierraDiaReparto». Null si no hay ninguno.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<AvisoPedidoDTO> AvisosGrabacion { get; set; }

        /// <summary>
        /// Sugerencia 899 (Nesto pregunta al grabar): si se le manda a la clienta el correo de sus cursos (con el enlace de tarjeta,
        /// los datos de la transferencia o «páguela en su tienda», según la forma de pago del pedido). Null = sí, como hasta ahora
        /// (NestoApp y TNV no lo mandan); false = no se manda nada.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? EnviarCorreoCursos { get; set; }

        public virtual ICollection<PrepagoDTO> Prepagos { get; set; }
        public virtual ICollection<VendedorGrupoProductoDTO> VendedoresGrupoProducto { get; set; }
        public virtual ICollection<EfectoPedidoVentaDTO> Efectos { get; set; }

        /// <summary>
        /// Ajusta el último efecto manual para que la suma de efectos coincida con el total del pedido.
        /// Evita descuadres por redondeo (ej: 100.01 / 2 = 50.005 → 50.01 + 50.01 = 100.02).
        /// </summary>
        public void CuadrarEfectos()
        {
            if (!crearEfectosManualmente || Efectos == null || !Efectos.Any())
            {
                return;
            }
            decimal sumaEfectos = Efectos.Sum(e => e.Importe);
            decimal diferencia = Total - sumaEfectos;
            if (diferencia != 0)
            {
                Efectos.Last().Importe += diferencia;
            }
        }

        [OnDeserialized]
        private void OnDeserializedMethod(StreamingContext context)
        {
            // Establecer la referencia Pedido en cada línea después de la deserialización
            VincularLineas();
        }

        /// <summary>
        /// Cada línea apunta a este pedido. Es lo que hace que su descuento (y con él la base y el total) lleve el
        /// pronto pago de la cabecera (<see cref="LineaPedidoVentaDTO.SumaDescuentos"/>). Lo hace solo la
        /// deserialización: un DTO montado en el servidor (el pedido de la app, NestoAPI#593) tiene que llamarlo, y
        /// otra vez tras añadirle líneas (los portes).
        /// </summary>
        public void VincularLineas()
        {
            foreach (LineaPedidoVentaDTO linea in Lineas)
            {
                linea.Pedido = this;
            }
        }
    }
}