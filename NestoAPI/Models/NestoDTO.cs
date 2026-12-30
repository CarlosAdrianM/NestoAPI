using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;

namespace NestoAPI.Models
{
    public class ClienteDTO
    {
        public string empresa { get; set; }
        public string cliente { get; set; }
        public string contacto { get; set; }
        // Nesto#340: lo necesita CanalExternoPedidosAmazon para crear el pedido sin EF
        public string contactoCobro { get; set; }
        // Nesto#340: lo necesita CanalExternoPedidosPrestashopNuevaVision (el pedido web
        // se crea sobre el contacto por defecto del cliente encontrado por NIF)
        public string contactoDefecto { get; set; }
        public bool clientePrincipal { get; set; }
        public string nombre { get; set; }
        public string direccion { get; set; }
        /// <summary>
        /// NestoAPI#879: lo que se ENSEÑA de la dirección = Dirección + «, » + Dirección 2 (#874), sin truncar
        /// (<see cref="Infraestructure.Clientes.DireccionCompletaCliente"/>). Solo lectura: en el PUT se ignora. Sin Dirección 2 (o sin
        /// las columnas), la Dirección tal cual. <c>direccion</c> sigue siendo solo la calle y el número.
        /// </summary>
        public string direccionCompleta { get; set; }
        public string poblacion { get; set; }
        public string telefono { get; set; }
        public string vendedor { get; set; }
        public string comentarios { get; set; }
        public string codigoPostal { get; set; }
        public string cifNif { get; set; }
        public string provincia { get; set; }
        public Nullable<short> estado { get; set; }
        /// <summary>
        /// Nesto#656 / NestoApp#303 (Carlos 30/11/26): el nombre del <c>estado</c> («Visita de comercial», «Escuela»…, tabla
        /// EstadosCliente, <see cref="Infraestructure.Clientes.NombresEstadoCliente"/>), para pintarlo en pequeño en el buscador. Solo
        /// lectura; null si no se conoce o si la tabla no se puede leer.
        /// </summary>
        public string nombreEstado { get; set; }
        public string iva { get; set; }
        public string grupo { get; set; }
        public string periodoFacturacion { get; set; }
        public string ccc { get; set; }
        public string ruta { get; set; }
        public byte copiasAlbaran { get; set; }
        public byte copiasFactura { get; set; }
        public string comentarioRuta { get; set; }
        public string comentarioPicking { get; set; }
        public string web { get; set; }
        public bool albaranValorado { get; set; }
        public string cadena { get; set; }
        public decimal noComisiona { get; set; }
        public bool servirJunto { get; set; }
        public bool mantenerJunto { get; set; }
        /// <summary>NestoAPI#723: el cliente exige el P.O. («Su pedido») en todos sus pedidos (tabla ClientesSuPedidoObligatorio).</summary>
        public bool suPedidoObligatorio { get; set; }
        /// <summary>NestoAPI#623: código del origen del cliente (tabla ClientesOrigen), o null si no tiene. Solo en GET api/Clientes.</summary>
        public string Origen { get; set; }
        /// <summary>NestoAPI#623: descripción del origen («Lead de Meta · campaña Harmonia»), o null.</summary>
        public string OrigenDescripcion { get; set; }
        /// <summary>NestoAPI#876: el número de cliente anterior (cambio de forma fiscal), o null. Solo en GET api/Clientes.</summary>
        public string ClienteAnterior { get; set; }
        public string usuario { get; set; }

        // NestoAPI#464: 0 = sin empleados, 1..4, 5 = "5 o más"; null = no se ha preguntado.
        public byte? empleados { get; set; }
        public DateTime? empleadosFecha { get; set; }
        // NestoAPI#471: 5 posiciones lunes..viernes, '1' abre y '0' cierra (Clientes.DiasEnServir)
        public string diasEnServir { get; set; }
        // Nesto#429: país FISCAL del cliente (Clientes.Pais, ISO-2; NestoAPI#355). No es el país del
        // CCC/IBAN. En el PUT de ClienteComercial, null = no tocar (llamantes que aún no lo mandan).
        public string pais { get; set; }
        /// <summary>
        /// NestoAPI#716: por qué cambia el estado (solo se usa si el PUT de ClienteComercial cambia <c>estado</c>).
        /// Un código de <see cref="Infraestructure.Clientes.MotivoCambioEstadoCliente"/> (Cierre, Traspaso, Competencia,
        /// Impago, SinActividad, Duplicado, CambioTitular, PeticionCliente, Distribuidor, PublicoFinal, Reactivacion,
        /// Otro). Opcional: null no guarda motivo; fuera del catálogo es un 400.
        /// </summary>
        public string motivoCambioEstado { get; set; }
        /// <summary>NestoAPI#716: texto libre que acompaña al motivo (200 caracteres como mucho). Opcional.</summary>
        public string comentarioCambioEstado { get; set; }
        /// <summary>
        /// Nesto#644 (5): solo de entrada en el PUT de ClienteComercial. Lo que había al abrir la ficha; si lo que el PUT cambia
        /// ya no vale eso en la base de datos, 409 CLIENTE_CAMBIADO sin escribir nada. Null = como antes. Al leer, no viaja.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public OriginalClienteComercialDTO original { get; set; }
        /// <summary>
        /// Si la pantalla de rapport tiene que preguntar (o enseñar ya relleno) el número de
        /// empleados. La regla vive en el servidor (PoliticaEmpleadosCliente): Nesto y NestoApp
        /// solo pintan la combo cuando esto es true.
        /// </summary>
        public bool preguntarEmpleados => Infraestructure.Clientes.PoliticaEmpleadosCliente.PreguntarEmpleados(codigoPostal);

        public virtual ICollection<VendedorGrupoProductoDTO> VendedoresGrupoProducto { get; set; }
        public virtual ICollection<PersonaContactoDTO> PersonasContacto { get; set; }
    }
    /// <summary>NestoAPI#723: cuerpo y respuesta de PUT api/Clientes/{empresa}/{cliente}/SuPedidoObligatorio.</summary>
    public class SuPedidoObligatorioDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public bool Exige { get; set; }
    }

    public class ClienteProductoDTO
    {
        public string Vendedor { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public int Cantidad { get; set; }
        public DateTime UltimaCompra { get; set; }
        public int EstadoMinimo { get; set; }
        public int EstadoMaximo { get; set; }
    }
    public class CCCDTO
    {
        public string empresa { get; set; }
        public string cliente { get; set; }
        public string contacto { get; set; }
        public string numero { get; set; }
        public string pais { get; set; }
        public string entidad { get; set; }
        public string oficina { get; set; }
        public string bic { get; set; }
        public short estado { get; set; }
        public short? tipoMandato { get; set; }
        public DateTime? fechaMandato { get; set; }
        public string ibanFormateado { get; set; }
        public string nombreEntidad { get; set; }
        // 1C.8 slice 5: campos editables que faltaban para el CRUD desde ClientesViewModel
        public string dcIban { get; set; }
        public string dc { get; set; }
        public string numeroCuenta { get; set; }
        public string secuencia { get; set; }

        // Nesto#486 / NestoApp#189: si el recibo se puede mandar al banco con esta cuenta. Es la
        // MISMA regla que usa la remesa para retener un efecto (SelectorEfectosCobrables), para que
        // Nesto y NestoApp no la repitan cada uno a su manera.
        public bool validoParaRecibo { get; set; }
        /// <summary>Por qué no vale (el texto de la remesa), o null si vale.</summary>
        public string motivoNoValido { get; set; }
        /// <summary>Es la cuenta de la ficha del contacto: la que se pone en el pedido si no se elige otra.</summary>
        public bool esDeLaFicha { get; set; }
    }

    public class EstadoCCCDTO
    {
        public short numero { get; set; }
        public string descripcion { get; set; }
    }

    public class GuardarCCCsRequest
    {
        public string empresa { get; set; }
        public string cliente { get; set; }
        public string contacto { get; set; }
        // Número del CCC seleccionado en la ficha: los avisos de la respuesta se
        // calculan respecto a él (efectos/pedidos que apuntan a OTRO CCC)
        public string cccActivo { get; set; }
        public List<CCCDTO> cccs { get; set; }
        // Carlos 17/11/26 (cliente 37480/2): con true, además del upsert, cccActivo pasa a ser la cuenta de la
        // ficha (Clientes.CCC, la de los recibos). Sin él (o false), como siempre: la ficha no se toca.
        // Con true, cccs puede ir vacío (solo cambiar la cuenta del cliente).
        public bool establecerComoCuentaDelCliente { get; set; }
    }

    public class ExtractoCCCDTO
    {
        public DateTime? fechaVencimiento { get; set; }
        public string concepto { get; set; }
        public decimal importePendiente { get; set; }
        public string ccc { get; set; }
    }

    public class PedidoCCCDTO
    {
        public DateTime? fecha { get; set; }
        public int numero { get; set; }
        public string ccc { get; set; }
    }

    public class GuardarCCCsRespuesta
    {
        public List<ExtractoCCCDTO> extractoOtroCCC { get; set; } = new List<ExtractoCCCDTO>();
        public List<PedidoCCCDTO> pedidosOtroCCC { get; set; } = new List<PedidoCCCDTO>();
        // Carlos 17/11/26: la cuenta que ha quedado en la ficha (Clientes.CCC, sin espacios) cuando se pidió
        // establecerComoCuentaDelCliente; null si no se pidió.
        public string cccCliente { get; set; }
    }
    public class DireccionesEntregaClienteDTO
    {
        public string contacto { get; set; }
        public bool clientePrincipal { get; set; }
        public string nombre { get; set; }
        public string direccion { get; set; }
        /// <summary>NestoAPI#879: Dirección + «, » + Dirección 2, para pantalla (ver <see cref="ClienteDTO.direccionCompleta"/>).</summary>
        public string direccionCompleta { get; set; }
        public bool esDireccionPorDefecto { get; set; }
        public string poblacion { get; set; }
        public string comentarios { get; set; }
        public string codigoPostal { get; set; }
        public string provincia { get; set; }
        public Nullable<short> estado { get; set; }
        public string iva { get; set; }
        public string comentarioRuta { get; set; }
        public string comentarioPicking { get; set; }
        public decimal noComisiona { get; set; }
        public bool servirJunto { get; set; }
        public bool mantenerJunto { get; set; }
        public string vendedor { get; set; }
        public string periodoFacturacion { get; set; }
        public string ccc { get; set; }
        public string ruta { get; set; }
        public string formaPago { get; set; }
        public string plazosPago { get; set; }
        public bool tieneCorreoElectronico { get; set; }
        public bool tieneFacturacionElectronica { get; set; }
        public string nif { get; set; }
    }
    /// <summary>
    /// Nesto#505: lo que el cliente tiene a su favor en el extracto (apuntes con importe pendiente
    /// negativo). Es para INFORMAR a quien va a cobrar: puede ser una entrega a cuenta de otro
    /// pedido o una reserva para un evento, así que nunca se descuenta solo.
    /// </summary>
    public class SaldoAFavorClienteDTO
    {
        /// <summary>La suma de lo que hay a favor, en positivo. Cero si no hay nada.</summary>
        public decimal Total { get; set; }
        /// <summary>
        /// Lo que el cliente tiene pendiente de pago en esas mismas empresas. Si no es cero, parte de
        /// lo que hay «a favor» puede ser un cobro todavía sin casar con su factura.
        /// </summary>
        public decimal PendienteDePago { get; set; }
        public List<MovimientoAFavorDTO> Movimientos { get; set; } = new List<MovimientoAFavorDTO>();
    }

    public class MovimientoAFavorDTO
    {
        /// <summary>ExtractoCliente.[Nº Orden].</summary>
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public string FormaPago { get; set; }
        /// <summary>Lo que queda a favor del cliente en este apunte, en positivo.</summary>
        public decimal Importe { get; set; }
    }

    public class ExtractoClienteDTO
    {
        public int id { get; set; }
        public string empresa { get; set; }
        public int asiento { get; set; }
        public string cliente { get; set; }
        public string nombre { get; set; }
        public string contacto { get; set; }
        public System.DateTime fecha { get; set; }
        public string tipo { get; set; }
        public string documento { get; set; }
        public string efecto { get; set; }
        public string concepto { get; set; }
        public decimal importe { get; set; }
        public decimal importePendiente { get; set; }
        public string vendedor { get; set; }
        public Nullable<System.DateTime> vencimiento { get; set; }
        public string ccc { get; set; }
        public string ruta { get; set; }
        public string estado { get; set; }
        public string formaPago { get; set; }
        public string formaVenta { get; set; }
        public string delegacion { get; set; }
        public string usuario { get; set; }
        /// <summary>NestoAPI#492: el nº de documento es una factura existente (CabFacturaVta, misma empresa). Nesto abre la factura desde el Extracto Cliente.</summary>
        public bool tieneFactura { get; set; }
        /// <summary>NestoAPI#815: el apunte es la factura de un pedido que salió contra reembolso con el reembolso diferido
        /// (#742) y la agencia aún no lo ha entregado: el reembolso se contabilizará al entregarse. Para el prepago del
        /// picking (<c>PedidoPicking.CubiertoPorPrepago</c>) no cuenta como deuda vencida. Solo lo rellena el picking.</summary>
        public bool ReembolsoPendienteDeEntrega { get; set; }
        /// <summary>NestoAPI#815: el pedido de esa factura (el del envío con el reembolso pendiente), para explicarlo.</summary>
        public int? PedidoReembolsoPendiente { get; set; }
        /// <summary>Novedades 1302: saldo a favor cuyo concepto (o nº de documento) nombra este pedido del cliente: solo cubre
        /// ese pedido. Solo lo rellena el picking (<c>ClasificadorSaldoAFavor</c>).</summary>
        public int? PedidoReservado { get; set; }
        /// <summary>Novedades 1302: saldo a favor cuyo concepto nombra esta factura del cliente: no cubre ningún pedido.</summary>
        public string FacturaReservada { get; set; }
        /// <summary>Novedad 1658 (Carlos 11/12/26): de este saldo a favor, lo reservado a <see cref="PedidoReservado"/> (positivo):
        /// como mucho el total de las líneas del pedido (con IVA), repartido entre los saldos que lo nombran por nº de orden. El
        /// resto del apunte es saldo libre. Solo lo rellena el picking.</summary>
        public decimal ImporteReservado { get; set; }
        /// <summary>Novedad 1658: el total de las líneas de <see cref="PedidoReservado"/> (el tope), para explicarlo en la traza.</summary>
        public decimal? TotalPedidoReservado { get; set; }
        /// <summary>Novedad 1676 (Carlos 14/12/26): lo que a <see cref="PedidoReservado"/> aún le falta por cubrir (sin facturar −
        /// prepagos + facturas pendientes de cobro), que es el tope de lo reservado; null si no se sabe (tope = total de las líneas).
        /// Solo lo rellena el picking.</summary>
        public decimal? FaltaPorCubrirPedidoReservado { get; set; }
        /// <summary>Novedad 1676: de dónde sale el tope, para la traza del picking. Solo lo rellena el picking.</summary>
        public string TopePedidoReservado { get; set; }
        /// <summary>Novedad 1747 (21/12/26): las facturas de <see cref="PedidoReservado"/> (de su cobertura, novedad 1676), para
        /// compensar con este saldo la deuda vencida de esas mismas facturas (<c>ReglaDeudaFacturasPedidoNombrado</c>). Null si no
        /// se sabe. Solo lo rellena el picking; no se manda.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<string> FacturasPedidoReservado { get; set; }
        /// <summary>Pago de un efecto liquidado (Carlos 11/12/26): este cobro está reservado (dbo.CobrosReservados, reserva viva) al efecto
        /// «NV2619417/1»: no es saldo libre ni cubre pedidos. Null si no. Lo rellenan el picking y GET api/ExtractosCliente?cliente=.</summary>
        public string reservadoA { get; set; }
        /// <summary>Pedido 934358 (Carlos 30/12/26): recibo vencido que la remesa no ha girado porque el envío sigue sin confirmar la entrega
        /// o tiene el retorno pendiente
        /// (<c>ReglaReciboRetenidoPorEntrega.TEXTO</c> o <c>TEXTO_RETORNO</c>): sigue pendiente, pero no cuenta como deuda vencida. Null si no. Lo rellenan el
        /// picking y GET api/ExtractosCliente?cliente=.</summary>
        public string retenidoPorEntrega { get; set; }
    }
    public class FormaPagoDTO
    {
        public string formaPago { get; set; }
        public string descripcion { get; set; }
        public bool bloquearPagos { get; set; }
        public bool cccObligatorio { get; set; }
    }
    public class StockAlmacenDTO
    {
        public string almacen { get; set; }
        public int stock { get; set; }
        public int cantidadDisponible { get; set; }
        /// <summary>
        /// NestoAPI#938: de <see cref="cantidadDisponible"/>, las unidades que están ya en este almacén. Con <see cref="disponibleDeCamino"/>
        /// suma siempre cantidadDisponible (<see cref="Infraestructure.Stocks.ReglaStockDeCamino"/>). Solo lo rellena la lista de Ganavisiones:
        /// donde no se sabe (PonerStock de la plantilla, que no cuenta las reposiciones) es null y no sale en el JSON.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? disponibleEnAlmacen { get; set; }
        /// <summary>
        /// NestoAPI#938: de <see cref="cantidadDisponible"/>, las que aún no están aquí: vienen en una reposición sin recibir.
        /// Null, y fuera del JSON, donde no se sabe.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? disponibleDeCamino { get; set; }
    }
    public class LineaPlantillaVenta
    {
        public string producto { get; set; }
        public string texto { get; set; }
        public short cantidad { get; set; }
        public short cantidadOferta { get; set; }
        public Nullable<short> tamanno { get; set; }
        public string unidadMedida { get; set; }
        public string familia { get; set; }
        public string subGrupo { get; set; }
        /// <summary>
        /// Grupo del producto (ej: COS, ACC, PEL, APA).
        /// Issue #94: Sistema Ganavisiones - necesario para calcular base imponible bonificable.
        /// </summary>
        public string grupo { get; set; }
        public string codigoBarras { get; set; }
        public Nullable<short> estado { get; set; }
        public bool yaFacturado { get; set; }
        public int cantidadVendida { get; set; }
        public int cantidadAbonada { get; set; }
        public Nullable<System.DateTime> fechaUltimaVenta { get; set; }
        public string iva { get; set; }
        public decimal precio { get; set; }
        public decimal descuento { get; set; }
        public bool aplicarDescuento { get; set; }
        public short stock { get; set; }
        public short cantidadDisponible { get; set; }
        public int clasificacionMasVendidos { get; set; }
        public List<StockAlmacenDTO> stocks { get; set; }
        public int StockDisponibleTodosLosAlmacenes { get; set; }
        /// <summary>
        /// NestoAPI#691 (Nesto#543): es un curso (grupo CUR) de algún evento futuro activo con plazas libres. Al meterlo, la
        /// plantilla pide el evento y la modalidad (GET api/Eventos/PorProducto).
        /// </summary>
        public bool EsCurso { get; set; }
        /// <summary>
        /// Incidencia 1398 (Pilar, Carlos 20/11/26): formación sin evento (grupo CUR que no es de ningún evento: 90324 «PRÁCTICAS DE
        /// TRABAJOS DE ESTÉTICA», las MF…). Se vende como una línea normal (sin evento, inscripción ni señal); al guardar va sola a un
        /// pedido aparte de la serie CV. Con EsFormacion, EsCurso es false (no se pide evento).
        /// </summary>
        public bool EsFormacion { get; set; }
    }
    public class PersonaContactoDTO
    {
        public int Numero { get; set; }
        // NestoAPI#819: los límites son los de PersonasContactoCliente (Nombre y CorreoElectrónico char(50), Teléfono char(29)).
        [StringLength(50, ErrorMessage = "El nombre de la persona de contacto no puede superar {1} caracteres.")]
        public string Nombre { get; set; }
        [EmailAddress(ErrorMessage = "El correo electrónico de la persona de contacto no es válido.")]
        [StringLength(50, ErrorMessage = "El correo electrónico de la persona de contacto no puede superar {1} caracteres.")]
        public string CorreoElectronico { get; set; }
        public bool FacturacionElectronica { get; set; }

        /// <summary>
        /// NestoAPI#446: la persona hace pedidos sin ver los precios (cargo 30). La app lo lee
        /// en el login para no pintar importes; la garantía está en el servidor (claim SinPrecios).
        /// </summary>
        public bool PedidosSinPrecios { get; set; }

        /// <summary>NestoAPI#446: ve la tarifa pero no descuentos ni importes (cargo 31).</summary>
        public bool PedidosSinDescuentos { get; set; }
        [StringLength(29, ErrorMessage = "El teléfono de la persona de contacto no puede superar {1} caracteres.")]
        public string Telefono { get; set; }
        // Nesto#340 (1C.8, slice 4): campos que la ficha comercial de Nesto mostraba a través de
        // la entidad EF (grid de personas de contacto) y que el DTO no exponía. Cargo permite a
        // los clientes aplicar las reglas de CorreoCliente (26 = agencia, 22 = factura por correo)
        // sin reconstruirlo desde FacturacionElectronica.
        public short? Cargo { get; set; }
        public string CargoDescripcion { get; set; }
        public string Comentarios { get; set; }
        public bool EnviarBoletin { get; set; }
        public string Saludo { get; set; }
        public short? Estado { get; set; }
    }
    public class PlazoPagoDTO
    {
        public string plazoPago { get; set; }
        public string descripcion { get; set; }
        public short numeroPlazos { get; set; }
        public short diasPrimerPlazo { get; set; }
        public short diasEntrePlazos { get; set; }
        public short mesesPrimerPlazo { get; set; }
        public short mesesEntrePlazos { get; set; }
        public decimal descuentoPP { get; set; }
        public decimal? financiacion { get; set; }
    }

    public class PlazosPagoResponse
    {
        public List<PlazoPagoDTO> PlazosPago { get; set; }
        public InfoDeudaClienteDTO InfoDeuda { get; set; }
        public string PlazoPagoRecomendado { get; set; }
    }

    public class CondicionesPagoResponse
    {
        public List<PlazoPagoDTO> PlazosPago { get; set; }
        public List<FormaPagoDTO> FormasPago { get; set; }
        public InfoDeudaClienteDTO InfoDeuda { get; set; }
        public string PlazoPagoRecomendado { get; set; }
        public string FormaPagoRecomendada { get; set; }
    }

    public class InfoDeudaClienteDTO
    {
        public bool TieneDeudaVencida { get; set; }
        public decimal? ImporteDeudaVencida { get; set; }
        public int? DiasVencimiento { get; set; }
        public bool TieneImpagados { get; set; }
        public decimal? ImporteImpagados { get; set; }
        public string MotivoRestriccion { get; set; }  // "Impagados", "Deuda vencida", null
    }

    public class PrecioProductoDTO
    {
        public decimal precio { get; set; }
        public decimal descuento { get; set; }
        public bool aplicarDescuento { get; set; }
        public string motivo { get; set; }
        /// <summary>
        /// Caso Cazcarra COS/OUM (01/12/26): de dónde sale el descuento que la API ha puesto sola, de usted y listo para enseñar
        /// («Descuento por Outlet», «Descuento de la campaña Black Friday»). Null si es el normal del cliente o la familia, o no hay
        /// (<see cref="Infraestructure.ReglaMotivoDescuento"/>).
        /// </summary>
        public string MotivoDescuento { get; set; }
        /// <summary>Código estable del mismo motivo: «Outlet», «Campana» o null.</summary>
        public string OrigenDescuento { get; set; }
    }
    public class ProductoPlantillaDTO
    {
        private readonly NVEntities db;
        public ProductoPlantillaDTO() { }

        // TO DO: cambiar db por gestorStocks

        public ProductoPlantillaDTO(string producto, NVEntities db)
        {
            this.producto = producto;
            this.db = db;
        }
        public string producto { get; set; }
        public string nombre { get; set; }
        public decimal precio { get; set; }
        public bool aplicarDescuento { get; set; }
        public decimal descuento { get; set; }
        public string iva { get; set; }

        /// <summary>
        /// NestoAPI#446: el precio se ha tapado porque quien pregunta hace pedidos sin ver los
        /// precios. precio y descuento van a 0: no hay que enseñarlos.
        /// </summary>
        public bool precioOculto { get; set; }

        /// <summary>
        /// NestoAPI#446: precio = tarifa profesional, sin el descuento ni el precio especial del
        /// cliente, porque quien pregunta hace pedidos sin ver descuentos (cargo 31).
        /// </summary>
        public bool descuentoOculto { get; set; }

        /// <summary>
        /// Caso Cazcarra COS/OUM (01/12/26): de dónde sale el descuento que la API ha puesto sola, de usted y listo para enseñar
        /// («Descuento por Outlet», «Descuento de la campaña Black Friday»). Null si es el normal del cliente o la familia, o no hay
        /// (<see cref="Infraestructure.ReglaMotivoDescuento"/>).
        /// </summary>
        public string MotivoDescuento { get; set; }
        /// <summary>Código estable del mismo motivo: «Outlet», «Campana» o null.</summary>
        public string OrigenDescuento { get; set; }

        public int Stock()
        {
            return db == null
                ? 0
                : db.ExtractosProducto.Where(e => (e.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || e.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO) && e.Almacén == Constantes.Productos.ALMACEN_POR_DEFECTO && e.Número == producto).Select(e => (int)e.Cantidad).DefaultIfEmpty(0).Sum();
        }
        public int Stock(string almacen)
        {
            return db == null
                ? 0
                : db.ExtractosProducto.Where(e => (e.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || e.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO) && e.Almacén == almacen && e.Número == producto).Select(e => (int)e.Cantidad).DefaultIfEmpty(0).Sum();
        }
        public int CantidadReservada()
        {
            return db == null
                ? 0
                : db.LinPedidoVtas.Where(e => (e.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || e.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO) && e.Almacén == Constantes.Productos.ALMACEN_POR_DEFECTO && e.Producto == producto && (e.Estado == Constantes.EstadosLineaVenta.EN_CURSO || e.Estado == Constantes.EstadosLineaVenta.PENDIENTE)).Select(e => (int)e.Cantidad).DefaultIfEmpty(0).Sum();
        }
        public int CantidadReservada(string almacen)
        {
            return db == null
                ? 0
                : db.LinPedidoVtas.Where(e => (e.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || e.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO) && e.Almacén == almacen && e.Producto == producto && (e.Estado == Constantes.EstadosLineaVenta.EN_CURSO || e.Estado == Constantes.EstadosLineaVenta.PENDIENTE)).Select(e => (int)e.Cantidad).DefaultIfEmpty(0).Sum();
        }
        public int CantidadDisponible()
        {
            return db == null ? 0 : Stock() - CantidadReservada();
        }
        public int CantidadDisponible(string almacen)
        {
            return db == null ? 0 : Stock(almacen) - CantidadReservada(almacen);
        }
        public int CantidadPendienteRecibir()
        {
            return db == null
                ? 0
                : db.LinPedidoCmps.Where(e => (e.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO || e.Empresa == Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO) && e.Producto == producto && (e.Estado == Constantes.EstadosLineaVenta.EN_CURSO || e.Estado == Constantes.EstadosLineaVenta.PENDIENTE)).Select(e => (int)e.Cantidad).DefaultIfEmpty(0).Sum();
        }
    }
    public class SeguimientoClienteDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string Tipo { get; set; }
        public string Vendedor { get; set; }
        public bool Pedido { get; set; }
        public bool ClienteNuevo { get; set; }
        public bool Aviso { get; set; }
        public bool Aparatos { get; set; }
        public bool GestionAparatos { get; set; }
        public bool PrimeraVisita { get; set; }
        public string Comentarios { get; set; }
        public EstadoSeguimientoDTO Estado { get; set; }
        public string Usuario { get; set; }
        public TiposCentro TipoCentro { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public int? NumOrdenExtracto { get; set; }
        /// <summary>
        /// NestoAPI#464: lo que contestó el cliente (0 = sin empleados, 1..4, 5 = "5 o más").
        /// Opcional: con null la ficha no se toca. Con valor, la API lo guarda en la ficha del
        /// cliente principal al crear o modificar el rapport.
        /// </summary>
        public byte? Empleados { get; set; }
        /// <summary>
        /// NestoAPI#716: resultado del rapport / motivo de no compra, un código del catálogo
        /// <see cref="Infraestructure.Rapports.ResultadoRapport"/> (Pedido, PediraMasTarde, NoNecesita, Precio,
        /// Competencia, CerradoTraspaso, SinStock, NoDecide, SoloInformacion, Otro). Opcional: null no toca nada;
        /// un valor fuera del catálogo es un 400.
        /// </summary>
        public string Resultado { get; set; }
        /// <summary>NestoAPI#716: cuándo toca volver a contactar (solo la fecha). Opcional.</summary>
        public DateTime? ProximoContacto { get; set; }

        public enum TiposCentro
        {
            NoSeSabe,
            SoloEstetica,
            SoloPeluqueria,
            EsteticaYPeluqueria
        }

        public enum EstadoSeguimientoDTO
        {
            Nulo = -1,
            Vigente,
            No_Contactado,
            Gestion_Administrativa
        }

        public class TipoSeguimientoDTO
        {
            public const string TELEFONO = "T";
            public const string VISITA = "V";
        }
    }
    public class ResumenPedidoVentaDTO
    {
        public string empresa { get; set; }
        public int numero { get; set; }
        public string cliente { get; set; }
        public string contacto { get; set; }
        public string nombre { get; set; }
        public string direccion { get; set; }
        /// <summary>NestoAPI#874: Dirección + «, » + Dirección 2 del contacto del pedido, para enseñar (solo lectura; sin Dirección 2, la Dirección).</summary>
        public string direccionCompleta { get; set; }
        public string codPostal { get; set; }
        public string poblacion { get; set; }
        public string provincia { get; set; }
        public Nullable<System.DateTime> fecha { get; set; }
        public bool tieneProductos { get; set; }
        public bool tienePendientes { get; set; }
        public bool tienePicking { get; set; }
        public bool tieneFechasFuturas { get; set; }
        public bool tienePresupuesto { get; set; }
        public decimal baseImponible { get; set; }
        public decimal total { get; set; }
        public string vendedor { get; set; }
        public string ruta { get; set; }
        public string ultimoSeguimiento { get; set; }
        /// <summary>Sugerencia 1184: el pedido tiene una retención viva en dbo.PedidosRetenidos (NestoAPI#698).</summary>
        public bool estaRetenido { get; set; }
        /// <summary>Sugerencia 1551: cuántas líneas (sin las de texto) hay en cada estado.</summary>
        public RecuentoEstadosLineasDTO lineasPorEstado { get; set; }
        /// <summary>Sugerencia 1551: los días de albarán de lo ya servido (líneas en estado 2 o 4), en orden, con sus líneas; sugerencia
        /// 1665: y el día en que se procesó la nota de entrega de sus líneas en −2 (fecha de NotasEntrega).
        /// Solo en la lista con cliente (ficha); en la de pendientes, vacía.</summary>
        public List<DiaSalidaPedidoDTO> diasSalida { get; set; }
        /// <summary>Sugerencia 1551: «Facturado», o con mezcla «Facturado (15) · En curso (1) · Pendiente (1)».</summary>
        public string textoEstado { get; set; }
        /// <summary>Sugerencia 1551: «27/11/26», «27/11 y 01/12» o «27/11, 28/11, … y 05/12»; vacío si no ha salido nada.</summary>
        public string textoSalio { get; set; }
        /// <summary>Sugerencia 1551: para el tooltip, «27/11/26: 15 líneas · 01/12/26: 1 línea».</summary>
        public string detalleSalio { get; set; }
        /// <summary>NestoAPI#925: el pedido es una nota de entrega (CabPedidoVta.NotaEntrega).</summary>
        public bool notaEntrega { get; set; }
        /// <summary>
        /// NestoAPI#925: «Entrega», «Recogida» o «Cobro» (NestoAPI#786) si es nota, con la regla del detalle (sin fila, «Entrega»); null si no
        /// lo es. En la lista por estado (GET api/PedidosVenta?vendedor=&amp;estado=) solo viene notaEntrega: el tipo, null.
        /// </summary>
        public string tipoNotaEntrega { get; set; }
    }

    /// <summary>Sugerencia 1551: líneas de un pedido por estado (Constantes.EstadosLineaVenta), sin las de texto.</summary>
    public class RecuentoEstadosLineasDTO
    {
        public int presupuesto { get; set; }
        public int notaEntrega { get; set; }
        public int pendiente { get; set; }
        public int enCurso { get; set; }
        public int albaran { get; set; }
        public int factura { get; set; }

        public int De(int estado)
        {
            switch (estado)
            {
                case Constantes.EstadosLineaVenta.PRESUPUESTO: return presupuesto;
                case Constantes.EstadosLineaVenta.NOTA_ENTREGA: return notaEntrega;
                case Constantes.EstadosLineaVenta.PENDIENTE: return pendiente;
                case Constantes.EstadosLineaVenta.EN_CURSO: return enCurso;
                case Constantes.EstadosLineaVenta.ALBARAN: return albaran;
                case Constantes.EstadosLineaVenta.FACTURA: return factura;
                default: return 0;
            }
        }
    }

    /// <summary>Sugerencia 1551: un día de salida (fecha de albarán) de un pedido y cuántas de sus líneas salieron ese día.</summary>
    public class DiaSalidaPedidoDTO
    {
        public DateTime fecha { get; set; }
        public int lineas { get; set; }
    }
    public class StockProductoPlantillaDTO
    {
        public int stock { get; set; }
        public int cantidadDisponible { get; set; }
        public int cantidadPendienteRecibir { get; set; }
        public string urlImagen { get; set; }
        public int StockDisponibleTodosLosAlmacenes { get; set; }
    }
    public class Mod347DTO
    {
        public Mod347DTO()
        {
            MovimientosMayor = new HashSet<ExtractoClienteDTO>();
        }

        public decimal[] trimestre { get; set; }
        public decimal total => trimestre[0] + trimestre[1] + trimestre[2] + trimestre[3];
        public string nombre { get; set; }
        public string cifNif { get; set; }
        public string direccion { get; set; }
        public string codigoPostal { get; set; }

        public virtual ICollection<ExtractoClienteDTO> MovimientosMayor { get; set; }
    }
    public class UltimasVentasProductoClienteDTO
    {
        public DateTime fecha { get; set; }
        public short cantidad { get; set; }
        public decimal precioBruto { get; set; }
        public decimal descuentos { get; set; }
        public decimal precioNeto { get; set; }
        // Sugerencia 1660 (abonos en tienda), aditivos: de qué pedido, albarán y factura sale y cómo se llegó al precio
        public int pedido { get; set; }
        public int? albaran { get; set; }
        public string factura { get; set; }
        /// <summary>LinPedidoVta.Precio (la tarifa de la línea, antes de descuentos).</summary>
        public decimal? precio { get; set; }
        public decimal descuentoCliente { get; set; }
        public decimal descuentoProducto { get; set; }
        /// <summary>LinPedidoVta.Descuento (el de la línea).</summary>
        public decimal descuentoLinea { get; set; }
        public decimal descuentoPP { get; set; }
        /// <summary>LinPedidoVta.Aplicar_Dto.</summary>
        public bool aplicarDescuento { get; set; }
    }
    public class VendedorDTO
    {
        public string vendedor { get; set; }
        public string nombre { get; set; }
        public int estado { get; set; }
    }
    public class VendedorGrupoProductoDTO
    {
        /// <summary>Nesto#644 (6): en el PUT de ClienteComercial, null = no tocar el vendedor de la fila.</summary>
        public string vendedor { get; set; }
        /// <summary>
        /// Nesto#644 (6): en el PUT de ClienteComercial, null = no tocar el estado de la fila (al crearla, el que llega o, sin él,
        /// VISITA_PRESENCIAL). Al leer no viaja si no se sabe (los vendedores del pedido no tienen estado): un cliente que lo
        /// lee como short no-anulable sigue recibiendo lo de siempre (0 al faltar).
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public short? estado { get; set; }
        public string grupoProducto { get; set; }
        public string usuario { get; set; }
    }

    /// <summary>
    /// Nesto#644 (5): lo que la ficha comercial tenía al ABRIRLA, para que el PUT de ClienteComercial no pise lo que otro
    /// cambió entre medias (<see cref="Infraestructure.Clientes.ReglaClienteComercialCambiado"/>). Opcional: sin él, como antes.
    /// Los textos a null o en blanco son «vacío»; los estados a null no se comparan.
    /// </summary>
    public class OriginalClienteComercialDTO
    {
        public short? estado { get; set; }
        public string vendedor { get; set; }
        public string pais { get; set; }
        public string vendedorPeluqueria { get; set; }
        public short? estadoPeluqueria { get; set; }
    }
}
