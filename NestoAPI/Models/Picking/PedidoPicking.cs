using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Picking
{
    
    /// <summary>NestoAPI#593 (c4): lo que necesita el picking para decidir si el cheque regalo sale en esta entrega.</summary>
    public class ChequeRegaloPicking
    {
        public string Campana { get; set; }
        /// <summary>Lo entregado tiene que SUPERARLO para que salga la línea del cheque.</summary>
        public decimal MinimoCanje { get; set; }
        /// <summary>Base computable de las líneas del pedido ya en albarán o factura, o con picking de una pasada anterior.</summary>
        public decimal BaseComputableYaEntregada { get; set; }
        /// <summary>Lo ya entregado más lo que sale en esta pasada (lo calcula ReservarChequesRegalo).</summary>
        public decimal BaseComputableConEstaEntrega { get; set; }
        /// <summary>True si en esta pasada no se ha llegado al mínimo y la línea del cheque se queda en el pedido.</summary>
        public bool Retenido { get; set; }
    }

    /// <summary>NestoAPI#613: lo que necesita el picking para decidir si el cupón sale en esta entrega.</summary>
    public class CuponPicking
    {
        public string Codigo { get; set; }
        /// <summary>Lo entregado (IVA incluido, solo productos que computan) tiene que LLEGAR a esto: el doble del cupón.</summary>
        public decimal PedidoMinimo { get; set; }
        /// <summary>Total computable de las líneas ya en albarán o factura, o con picking de una pasada anterior.</summary>
        public decimal TotalComputableYaEntregado { get; set; }
        public decimal TotalComputableConEstaEntrega { get; set; }
        /// <summary>True si en esta pasada no se llega al mínimo y la línea del cupón se queda en el pedido.</summary>
        public bool Retenido { get; set; }
        /// <summary>Incidencia 1537: el cupón SÍ reduce la base de los portes (por defecto no: no cuenta para el mínimo de portes).</summary>
        public bool ReduceBasePortes { get; set; }
    }

    public class PedidoPicking
    {
        private const decimal DESCUADRE_PERMITIDO = .25M;
        public IRellenadorPrepagosService rellenadorPrepagos { get; set; }

        public PedidoPicking()
        {
            rellenadorPrepagos = new RellenadorPrepagosService();
        }

        public PedidoPicking(IRellenadorPrepagosService rellenadorPrepagosService)
        {
            this.rellenadorPrepagos = rellenadorPrepagosService;
            Lineas = new List<LineaPedidoPicking>();
        }
                
        public string Empresa { get; set; }
        public int Id { get; set; }
        public bool ServirJunto { get; set; }
        public bool EsTiendaOnline { get; set; }
        public bool EsPrecioPublicoFinal { get; set; }
        public bool EsNotaEntrega { get; set; }
        public bool EsProductoYaFacturado { get; set; }
        public decimal ImporteOriginalSobrePedido { get; set; }
        public decimal ImporteOriginalNoSobrePedido { get; set; }
        /// <summary>
        /// Incidencia 1537: las líneas del pedido entero (servidas o no) con las que el rellenador saca
        /// <see cref="ImporteOriginalSobrePedido"/> y <see cref="ImporteOriginalNoSobrePedido"/> con la regla de los portes. Null fuera del rellenador.
        /// </summary>
        public System.Collections.Generic.List<Infraestructure.PedidosVenta.LineaOriginalPortes> LineasOriginalesPortes { get; set; }
        public string CodigoPostal { get; set; }
        /// <summary>NestoAPI#488: fecha del pedido (CabPedidoVta.Fecha), decide el importe de los portes provinciales.</summary>
        public System.DateTime? Fecha { get; set; }
        public string Ruta { get; set; }
        public string PlazosPago { get; set; }
        public bool Borrar { get; set; }
        public bool RetenidoPorPrepago { get; private set; }
        public string Iva { get; set; }
        //public bool EsContrareembolso { get; set; }
        public string Usuario { get; set; }
        // NestoAPI#253: casilla "Avisar con importe cuando coja picking" de la cabecera
        public bool AvisarConImporteAlCogerPicking { get; set; }
        public string Vendedor { get; set; }
        public string Cliente { get; set; }
        /// <summary>NestoAPI#799: el contacto (dirección de entrega), por si tiene excepción de día de reparto.</summary>
        public string Contacto { get; set; }
        /// <summary>NestoAPI#362: Clientes.DiasEnServir ("11111" = abre L-V, '0' = cierra ese
        /// día). Null o formato raro = abierto. Lo usa GestorDiasEnServir para no sacar picking
        /// de pedidos cuya entrega caería en día cerrado.</summary>
        public string DiasEnServir { get; set; }
        /// <summary>NestoAPI#588: el día de entrega con el que se ha retirado el pedido por el cierre del cliente
        /// (el de nuestra ruta si la ruta del pedido es propia, si no el de la agencia). Null = no se ha retirado.</summary>
        public DateTime? DiaEntregaRetiradoPorCierre { get; set; }
        /// <summary>NestoAPI#588: pedido retirado que va por agencia, pero que por nuestra ruta se entregaría este
        /// día, que el cliente abre. Es la pista para almacén: con una ruta propia en el pedido, sale.</summary>
        public DateTime? DiaEntregaSiVaPorNuestraRuta { get; set; }
        public List<PrepagoDTO> Prepagos { get; set; }
        public List<ExtractoClienteDTO> ExtractosPendientes { get; set; }
        public decimal ImporteTotalConIVA
        {
            get
            {
                return Lineas.Sum(l => l.Total);
            }
        }
        public decimal ImporteOriginalTotal
        {
            get
            {
                return ImporteOriginalNoSobrePedido + ImporteOriginalSobrePedido;
            }
        }
        
        public List<LineaPedidoPicking> Lineas { get; set; }
       

        /// <summary>NestoAPI#593 (c4): el pedido lleva la línea de un cheque regalo (null si no). Lo rellena
        /// RellenadorPickingService y lo usa GestorReservasStock.ReservarChequesRegalo.</summary>
        public ChequeRegaloPicking ChequeRegalo { get; set; }

        /// <summary>NestoAPI#613: el pedido lleva la línea de un cupón de evento (null si no). Lo rellena
        /// RellenadorPickingService y lo usa GestorReservasStock.ReservarCupones.</summary>
        public CuponPicking Cupon { get; set; }

        /// <summary>NestoAPI#482: modo de servicio informado (null = manda ServirJunto).</summary>
        public byte? ModoServicio { get; set; }

        /// <summary>NestoAPI#482: el pedido ya tuvo una primera entrega (alguna línea en albarán o
        /// factura). En el modo 4 es lo que convierte "ahora lo que hay" en "el resto de una vez".</summary>
        public bool TieneLineasServidas { get; set; }

        /// <summary>Sugerencia 1696: el pedido ya tuvo una entrega anterior según LA regla
        /// (<see cref="Infraestructure.PedidosVenta.ReglaEntregaAnterior"/>: alguna línea de producto con cantidad positiva en albarán
        /// o factura). Para el aviso al coger picking de lo que quedaba pendiente (GestorAvisosPicking).</summary>
        public bool TieneEntregaAnterior { get; set; }

        /// <summary>NestoAPI#482 (modo 3): lo marca GestorReposicionTiendas tras repartir el stock.
        /// True = a alguna línea le va a llegar stock suyo que aún no está en Algete (en una tienda o
        /// en camino), así que el pedido no sale en esta pasada.</summary>
        public bool EsperaReposicionDeTiendas { get; set; }

        public byte ModoServicioEfectivo => Constantes.Pedidos.ModosServicio.Efectivo(ModoServicio, ServirJunto);

        /// <summary>NestoAPI#542: MantenerJunto de la cabecera (manda cuando ModoFacturacion es null).</summary>
        public bool MantenerJunto { get; set; }
        /// <summary>NestoAPI#542: modo de facturación informado (null = manda MantenerJunto).</summary>
        public byte? ModoFacturacion { get; set; }
        public byte ModoFacturacionEfectivo => Constantes.Pedidos.ModosFacturacion.Efectivo(ModoFacturacion, MantenerJunto);
        /// <summary>NestoAPI#542: «todo ahora, lo pendiente después»: el pedido se factura entero con el primer
        /// albarán y lo que no sale en esta pasada va a Recoger (GestorFacturarTodoAhora).</summary>
        public bool FacturaTodoAhora => Constantes.Pedidos.ModosFacturacion.EsTodoAhora(ModoFacturacionEfectivo);

        /// <summary>
        /// NestoAPI#482: una estrategia por modo, en vez de un if más.
        /// 1: siempre hace falta stock de todo. 2: nunca. 4: solo a partir de la segunda entrega
        /// (la primera saca lo que hay; el resto va de una vez). 3: nunca exige stock de todo, pero
        /// no sale mientras le quede stock suyo por llegar de las tiendas (EsperaReposicionDeTiendas,
        /// que decide GestorReposicionTiendas); cuando ya no queda nada que traer, sale con lo que hay.
        ///
        /// <para>NestoAPI#529: en los modos parciales, si lo único que se quedaría pendiente son
        /// regalos (base 0), no se sirve a medias: se espera a tenerlo todo, como en el 1. Si no,
        /// el regalo acaba saliendo solo en un envío de 0 € (pedido 926923).</para>
        ///
        /// <para>27/10/26 (Carlos, caso David): las MUESTRAS (MMP) ya no entran en esa espera cuando lo demás sale:
        /// GestorMuestrasSinStock las quita del pedido antes de llegar aquí. Si siguen en el pedido es porque también
        /// falta algo de pago (o un regalo que no es muestra), y entonces se comportan como siempre.</para>
        /// </summary>
        public bool ExigeStockDeTodo()
        {
            switch (ModoServicioEfectivo)
            {
                case Constantes.Pedidos.ModosServicio.TODO_JUNTO:
                case Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE: // sugerencia 1340: sale entero, como «Todo junto»
                    return true;
                case Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ:
                    return TieneLineasServidas || new GestorStocksPicking(this).LoPendienteSonSoloRegalos();
                default:
                    return new GestorStocksPicking(this).LoPendienteSonSoloRegalos();
            }
        }

        /// <summary>NestoAPI#608: por qué no ha salido en la última evaluación (lo rellenan saleEnPicking y GestorPicking).</summary>
        public MotivoNoSalePicking MotivoNoSale { get; set; }

        /// <summary>NestoAPI#608: la primera fecha de entrega de las líneas que se han quitado por ser posteriores al
        /// horizonte de este picking (GestorReservasStock.BorrarLineasEntregaFutura). Null = no se quitó ninguna.</summary>
        public DateTime? PrimeraEntregaFuturaQuitada { get; set; }

        /// <summary>NestoAPI#608: lo que había disponible para cubrir el prepago la última vez que se miró.</summary>
        public decimal ImporteDisponiblePrepago { get; private set; }
        /// <summary>NestoAPI#608: el total que había que cubrir con el prepago la última vez que se miró.</summary>
        public decimal ImporteTotalPrepago { get; private set; }

        /// <summary>NestoAPI#608: las líneas que no tenían todo su stock cuando se decidió que no sale. Se guardan
        /// entonces porque GeneradorPendientes quita después de <see cref="Lineas"/> las que no tienen nada reservado.</summary>
        public List<LineaPedidoPicking> LineasQueFaltanAlDecidir { get; set; }

        /// <summary>27/10/26 (Carlos, caso David): las muestras (MMP) sin stock que GestorMuestrasSinStock ha quitado del pedido
        /// en esta pasada para que salga con el resto. Vacía si ninguna. Viaja en la respuesta del picking.</summary>
        public List<MuestraQuitadaPicking> MuestrasQuitadas { get; set; } = new List<MuestraQuitadaPicking>();

        /// <summary>
        /// Sugerencia 1340 (modo 6): los pedidos y notas del mismo cliente y contacto con los que se junta (lo pendiente sin picking, ya
        /// filtrado por <see cref="Infraestructure.PedidosVenta.ReglaJuntoConPendiente"/>). Lo rellena RellenadorPickingService; vacía = no
        /// espera a nada (sale como «Todo junto»).
        /// </summary>
        public List<Infraestructure.PedidosVenta.PendienteDelCliente> JuntoCon { get; set; } = new List<Infraestructure.PedidosVenta.PendienteDelCliente>();

        /// <summary>Sugerencia 1340: de <see cref="JuntoCon"/>, los que NO salen en esta pasada (y por eso este pedido no sale). Lo pone JuntoConPendientePicking.</summary>
        public List<int> EsperandoA { get; set; } = new List<int>();

        /// <summary>Sugerencia 1340 (portes, decisión 7): lo que se factura en esta pasada de los demás pedidos del grupo que viaja junto.</summary>
        public decimal ImporteEntregaJunto { get; set; }

        /// <summary>Sugerencia 1340 (portes, decisión 7): el grupo que viaja junto ya paga portes (los lleva o se le han puesto a otro): este no los añade.</summary>
        public bool PortesYaEnElGrupo { get; set; }

        /// <summary>NestoAPI#698: la retención viva del pedido (quién, hasta cuándo, motivo) cuando está en modo 5. Lo rellena
        /// RellenadorPickingService; solo sirve para explicar (la decisión la toma el modo).</summary>
        public Infraestructure.PedidosVenta.Retencion.RetencionPedidoDTO Retencion { get; set; }

        public bool saleEnPicking()
        {
            MotivoNoSale = MotivoNoSalePicking.Ninguno;
            // NestoAPI#698: retenido hasta nuevo aviso. Antes que nada: ni stock ni prepago cambian la decisión.
            if (ModoServicioEfectivo == Constantes.Pedidos.ModosServicio.RETENIDO)
            {
                MotivoNoSale = MotivoNoSalePicking.Retenido;
                return false;
            }
            if (ModoServicioEfectivo == Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS && EsperaReposicionDeTiendas)
            {
                MotivoNoSale = MotivoNoSalePicking.EsperaReposicionDeTiendas;
                return false;
            }
            // Sugerencia 1340: modo 6 esperando a lo pendiente del cliente que no sale en esta pasada (lo marca JuntoConPendientePicking).
            if (ModoServicioEfectivo == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE && EsperandoA != null && EsperandoA.Any())
            {
                MotivoNoSale = MotivoNoSalePicking.EsperaPendienteDelCliente;
                return false;
            }
            if (this.Lineas == null || this.Lineas.Count == 0)
            {
                MotivoNoSale = MotivoNoSalePicking.SinLineas;
                return false;
            }
            GestorStocksPicking gestorStocks = new GestorStocksPicking(this);
            if (ExigeStockDeTodo() && !gestorStocks.HayStockDeTodo())
            {
                MotivoNoSale = MotivoPorFaltaDeStockDeTodo();
                return false;
            }

            if (!CubiertoPorPrepago())
            {
                MotivoNoSale = MotivoNoSalePicking.RetenidoPorPrepago;
                return false;
            }
            return true;
        }

        /// <summary>NestoAPI#608: el mismo orden que <see cref="ExigeStockDeTodo"/>, para decir cuál de sus reglas manda.</summary>
        private MotivoNoSalePicking MotivoPorFaltaDeStockDeTodo()
        {
            switch (ModoServicioEfectivo)
            {
                case Constantes.Pedidos.ModosServicio.TODO_JUNTO:
                case Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE:
                    return MotivoNoSalePicking.TodoJuntoSinStock;
                case Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ when TieneLineasServidas:
                    return MotivoNoSalePicking.RestoDeUnaVezSinStock;
                default:
                    return MotivoNoSalePicking.EsperaSoloRegalos;
            }
        }

        /// <summary>Novedades 1302: el reparto del saldo a favor entre los pedidos PRE del cliente en esta pasada de picking
        /// (lo pone GestorPicking con <see cref="RepartoSaldoAFavorPrepago.Preparar"/>). Null = pedido suelto: solo cuenta lo
        /// que consumen sus pedidos PRE en pickings anteriores.</summary>
        public RepartoSaldoAFavorPrepago RepartoSaldo { get; set; }

        /// <summary>Novedades 1302: lo que se llevan del saldo a favor los otros pedidos PRE del cliente (pickings anteriores sin
        /// facturar + los más antiguos que salen en esta pasada) la última vez que se miró.</summary>
        public decimal ImporteConsumidoPorOtrosPedidos { get; private set; }

        /// <summary>
        /// NestoAPI#542: la retención por prepago, separada de <see cref="saleEnPicking"/> para que «todo
        /// ahora» (GestorFacturarTodoAhora) pueda preguntarla ANTES de convertir lo que falta en Recoger:
        /// un pedido retenido por prepago se queda como está. Marca RetenidoPorPrepago si no está cubierto.
        ///
        /// <para>Novedades 1302: el saldo a favor del cliente se reparte una sola vez entre sus pedidos PRE
        /// (<see cref="ReglaSaldoAFavorPrepago"/>).</para>
        /// </summary>
        public bool CubiertoPorPrepago()
        {
            if (PlazosPago != Constantes.PlazosPago.PREPAGO)
            {
                return true;
            }
            bool cubierto = EvaluarPrepago();
            RetenidoPorPrepago = !cubierto;
            if (!cubierto)
            {
                // NestoAPI#202 (diagnóstico): si un pedido PREPAGO no sale en picking, dejamos traza en ELMAH con el
                // desglose (casos 916885 de mayo de 2026 y 930959 de noviembre: antes iba a Trace y no quedaba en ningún
                // sitio). Novedades 1013: una entrada por pedido y pasada (este objeto vive una pasada) y nunca rompe el picking.
                RegistrarDesgloseRetencion();
            }
            return cubierto;
        }

        /// <summary>Novedades 1013: dónde va el desglose de la retención por prepago (ELMAH; los tests lo sustituyen).</summary>
        internal Action<Exception> RegistrarEnElmah { get; set; } = ex => Infraestructure.ElmahHelper.Log(ex, "Sistema (picking)");

        private bool desgloseRetencionRegistrado;

        /// <summary>Novedades 1013: como mucho las deudas vencidas y los saldos a favor que se listan en la traza.</summary>
        internal const int MAXIMO_APUNTES_EN_TRAZA = 10;

        internal const string PREFIJO_TRAZA_RETENIDO = "[Picking: retenido por prepago]";

        private void RegistrarDesgloseRetencion()
        {
            if (desgloseRetencionRegistrado)
            {
                return;
            }
            desgloseRetencionRegistrado = true;
            try
            {
                RegistrarEnElmah?.Invoke(new Exception(TextoDesgloseRetencion()));
            }
            catch
            {
                // La traza nunca rompe el picking.
            }
        }

        /// <summary>Novedades 1013: el desglose de por qué el pedido no está cubierto, con las deudas que cuentan y los saldos a favor.</summary>
        internal string TextoDesgloseRetencion()
        {
            var extractosValidos = ExtractosValidos().ToList();
            var texto = new System.Text.StringBuilder();
            texto.Append($"{PREFIJO_TRAZA_RETENIDO} Pedido {Id} (empresa {Empresa?.Trim()}) del cliente {Cliente?.Trim()}. ");
            texto.Append($"Total={ImporteTotalPrepago:0.00}, Prepagos={importePrepagosEvaluado:0.00}, ");
            texto.Append($"SaldoAFavorLibre={saldoAFavorEvaluado:0.00}, SaldoReservadoAlPedido={saldoReservadoEvaluado:0.00}, ");
            texto.Append($"SaldoReservadoAOtros={SaldoReservadoAOtrosDocumentos():0.00}, DeudaVencida={deudaVencidaEvaluada:0.00}, ");
            texto.Append($"DeudaCompensadaConSuPedido={(compensacionesEvaluadas?.Sum(c => c.Importe) ?? 0M):0.00}, ");
            texto.Append($"ConsumidoPorOtrosPedidos={ImporteConsumidoPorOtrosPedidos:0.00}, Disponible={ImporteDisponiblePrepago:0.00}, ");
            texto.Append($"Extractos pendientes={ExtractosPendientes?.Count ?? 0} (válidos {extractosValidos.Count}).");
            texto.Append(TextoReembolsosPendientesDeEntrega(ExtractosPendientes));
            texto.Append(ReglaDeudaFacturasPedidoNombrado.Texto(compensacionesEvaluadas));

            var deudas = extractosValidos
                .Where(EsDeudaVencidaQueCuenta)
                .OrderBy(e => e.vencimiento)
                .ToList();
            if (deudas.Any())
            {
                texto.Append(" Deudas vencidas que cuentan: ");
                texto.Append(string.Join("; ", deudas.Take(MAXIMO_APUNTES_EN_TRAZA).Select(e =>
                    $"{e.documento?.Trim()} (empresa {e.empresa?.Trim()}) {e.importePendiente:0.00} vto. {e.vencimiento:dd/MM/yyyy}")));
                texto.Append(deudas.Count > MAXIMO_APUNTES_EN_TRAZA ? $" y {deudas.Count - MAXIMO_APUNTES_EN_TRAZA} más." : ".");
            }

            var saldos = extractosValidos.Where(e => e.importePendiente < 0).ToList();
            if (saldos.Any())
            {
                texto.Append(" Saldos a favor: ");
                texto.Append(string.Join("; ", saldos.Take(MAXIMO_APUNTES_EN_TRAZA).Select(e =>
                    $"{e.documento?.Trim()} (empresa {e.empresa?.Trim()}) {-e.importePendiente:0.00} {DestinoSaldo(e)}")));
                texto.Append(saldos.Count > MAXIMO_APUNTES_EN_TRAZA ? $" y {saldos.Count - MAXIMO_APUNTES_EN_TRAZA} más." : ".");
            }
            return texto.ToString();
        }

        private string DestinoSaldo(ExtractoClienteDTO extracto)
        {
            if (!string.IsNullOrEmpty(extracto.FacturaReservada))
            {
                return $"reservado a la factura {extracto.FacturaReservada.Trim()}";
            }
            if (!extracto.PedidoReservado.HasValue)
            {
                return "libre";
            }
            // Novedad 1658: a un pedido solo se le reserva hasta el total de sus líneas; el resto del apunte es libre.
            bool esteMismo = extracto.PedidoReservado == Id;
            string alPedido = esteMismo ? "a este pedido" : $"al pedido {extracto.PedidoReservado}";
            // Novedad 1676: el tope es lo que le falta por cubrir; la traza dice de dónde sale (o que no se sabe y vale el total).
            string tope = !string.IsNullOrEmpty(extracto.TopePedidoReservado) ? $" ({extracto.TopePedidoReservado})"
                : extracto.TotalPedidoReservado.HasValue ? $" (sus líneas suman {extracto.TotalPedidoReservado:0.00})" : string.Empty;
            decimal reservado = ClasificadorSaldoAFavor.ParteReservada(extracto);
            decimal libre = ClasificadorSaldoAFavor.ParteLibre(extracto);
            if (libre == 0)
            {
                return $"reservado {alPedido}{tope}";
            }
            return reservado == 0
                ? $"libre: nombra {(esteMismo ? "este pedido" : $"el pedido {extracto.PedidoReservado}")}, que no tiene nada por cubrir{tope}"
                : $"{reservado:0.00} reservado {alPedido}{tope} y {libre:0.00} libre";
        }

        private decimal importePrepagosEvaluado;
        private decimal saldoAFavorEvaluado;
        private decimal saldoReservadoEvaluado;
        private decimal deudaVencidaEvaluada;
        private List<CompensacionDeudaPedido> compensacionesEvaluadas;

        /// <summary>
        /// Deuda del cliente que retiene un prepago: apunte pendiente (positivo) y vencido. NestoAPI#815: la factura de un pedido
        /// contra reembolso que la agencia aún no ha entregado (reembolso diferido, #742) no es deuda. Pedido 934358 (Carlos 30/12/26): ni el
        /// recibo que la remesa no ha girado porque su envío sigue sin confirmar la entrega o tiene el retorno pendiente.
        /// </summary>
        private static bool EsDeudaVencidaQueCuenta(ExtractoClienteDTO e)
            => e != null && e.importePendiente > 0 && e.vencimiento.HasValue && e.vencimiento.Value < DateTime.Today && !e.ReembolsoPendienteDeEntrega
                && e.retenidoPorEntrega == null;

        /// <summary>Novedad 1747: lo que el saldo reservado a cada pedido paga de la deuda vencida de sus facturas.</summary>
        private List<CompensacionDeudaPedido> CompensacionesDeuda()
            => ReglaDeudaFacturasPedidoNombrado.Compensaciones(ExtractosValidos(), EsDeudaVencidaQueCuenta);

        private IEnumerable<ExtractoClienteDTO> ExtractosValidos()
        {
            return (ExtractosPendientes ?? new List<ExtractoClienteDTO>()).Where(e => e.estado == null || e.estado == "NRM");
        }

        /// <summary>
        /// Novedades 1302: la cuenta del prepago sin marcar RetenidoPorPrepago ni dejar traza (la usa también la primera vuelta
        /// de <see cref="RepartoSaldoAFavorPrepago.Preparar"/>). Si está cubierto, registra en el reparto lo que se lleva del
        /// saldo a favor; si no, lo suelta.
        /// </summary>
        internal bool EvaluarPrepago()
        {
            if (PlazosPago != Constantes.PlazosPago.PREPAGO || Lineas == null)
            {
                return true;
            }
            Prepagos = rellenadorPrepagos.Prepagos(Id) ?? new List<PrepagoDTO>();
            decimal total = Math.Round(ImporteTotalConIVA, 2, MidpointRounding.AwayFromZero);
            decimal importePrepagos = Prepagos.Sum(i => i.Importe);

            ExtractosPendientes = rellenadorPrepagos.ExtractosPendientes(Id) ?? new List<ExtractoClienteDTO>();
            var extractosValidos = ExtractosValidos();

            // Saldo a favor del cliente (importePendiente negativo). Novedades 1302: el que nombra un pedido o una factura del
            // cliente es de ese documento (ClasificadorSaldoAFavor): el de este pedido se suma entero y el de otro documento no
            // cuenta; el que no nombra nada es saldo libre y se reparte entre los pedidos PRE del cliente.
            // Novedad 1747: lo reservado a un pedido que paga la deuda vencida de sus facturas ya no cuenta como pagado del pedido
            List<CompensacionDeudaPedido> compensaciones = CompensacionesDeuda();
            decimal saldoReservado = ReglaDeudaFacturasPedidoNombrado.ReservadoQueQuedaAlPedido(extractosValidos, compensaciones, Id);
            decimal saldoAFavor = ClasificadorSaldoAFavor.Libre(extractosValidos);

            // Deuda del cliente (importePendiente positivo): solo se resta si está vencida.
            // NestoAPI#815: la factura de un pedido contra reembolso que la agencia aún no ha entregado (reembolso
            // diferido, #742) no es deuda: el reembolso se contabilizará al entregarse. Nunca retiene un pedido.
            // Novedad 1747 (31517, factura NV2620252 del pedido 933261): la deuda vencida de las facturas de un pedido se compensa
            // con el saldo a favor reservado a ese mismo pedido (ReglaDeudaFacturasPedidoNombrado).
            decimal deudaVencida = Math.Max(0, extractosValidos.Where(EsDeudaVencidaQueCuenta).Sum(e => e.importePendiente)
                - compensaciones.Sum(c => c.Importe));

            // Novedades 1302: lo que ya se llevan del saldo a favor los otros pedidos PRE del cliente
            decimal consumidoPorOtros = ConsumidoPorOtrosPedidos();

            decimal pagadoPropio = importePrepagos + saldoReservado;
            decimal importeTotalDisponible = ReglaSaldoAFavorPrepago.Disponible(pagadoPropio, saldoAFavor, deudaVencida, consumidoPorOtros);
            importePrepagosEvaluado = importePrepagos;
            saldoReservadoEvaluado = saldoReservado;
            saldoAFavorEvaluado = saldoAFavor;
            deudaVencidaEvaluada = deudaVencida;
            compensacionesEvaluadas = compensaciones;
            ImporteConsumidoPorOtrosPedidos = consumidoPorOtros;
            ImporteDisponiblePrepago = importeTotalDisponible;
            ImporteTotalPrepago = total;

            bool cubierto = importeTotalDisponible >= total - DESCUADRE_PERMITIDO;
            if (cubierto)
            {
                decimal saldoLibre = ReglaSaldoAFavorPrepago.SaldoLibre(saldoAFavor, deudaVencida, consumidoPorOtros);
                RepartoSaldo?.Registrar(Cliente, Id, ReglaSaldoAFavorPrepago.ConsumoAlSalir(total, pagadoPropio, saldoLibre));
            }
            else
            {
                RepartoSaldo?.Liberar(Cliente, Id);
            }
            return cubierto;
        }

        /// <summary>Novedades 1302: pickings anteriores sin facturar + (en una pasada) los más antiguos que ya salen.</summary>
        private decimal ConsumidoPorOtrosPedidos()
        {
            List<PedidoPrepagoEnPickingDTO> enPicking = RepartoSaldo != null
                ? RepartoSaldo.EnPickingsAnteriores(Cliente, () => rellenadorPrepagos.PedidosPrepagoEnPicking(Id))
                : rellenadorPrepagos.PedidosPrepagoEnPicking(Id);
            decimal anteriores = ReglaSaldoAFavorPrepago.ConsumoEnPickingsAnteriores(enPicking, Id,
                pedido => ReglaDeudaFacturasPedidoNombrado.ReservadoQueQuedaAlPedido(ExtractosValidos(), CompensacionesDeuda(), pedido));
            decimal enEstaPasada = RepartoSaldo?.ConsumidoEnEstaPasadaPorAnteriores(Cliente, Id) ?? 0;
            return anteriores + enEstaPasada;
        }

        /// <summary>Novedades 1302: el saldo a favor de otros pedidos o de facturas del cliente (para la traza).</summary>
        private decimal SaldoReservadoAOtrosDocumentos()
        {
            // Novedad 1658: solo la parte reservada de cada apunte (lo que sobra del tope de su pedido ya está en el libre)
            return ClasificadorSaldoAFavor.ReservadoAOtros(ExtractosValidos(), Id);
        }

        /// <summary>Novedades 1302: el pedido no sale (por lo que sea): lo que se llevaba del saldo a favor queda libre.</summary>
        internal void SoltarSaldoAFavor()
        {
            RepartoSaldo?.Liberar(Cliente, Id);
        }

        /// <summary>
        /// NestoAPI#815: « La NV2617724 está pendiente de que la agencia entregue el pedido 929773: no cuenta como deuda.»
        /// por cada factura contra reembolso pendiente de entrega; vacío si no hay ninguna.
        /// </summary>
        internal static string TextoReembolsosPendientesDeEntrega(IEnumerable<ExtractoClienteDTO> extractos)
        {
            if (extractos == null)
            {
                return string.Empty;
            }
            var textos = extractos
                .Where(e => e.ReembolsoPendienteDeEntrega)
                .Select(e => $" La {e.documento?.Trim()} está pendiente de que la agencia entregue el pedido {e.PedidoReembolsoPendiente}: no cuenta como deuda.")
                .Concat(extractos
                    .Where(e => e.retenidoPorEntrega != null && !e.ReembolsoPendienteDeEntrega)
                    .Select(e => $" El recibo de la {e.documento?.Trim()} no se ha girado porque " +
                        (e.retenidoPorEntrega == Infraestructure.ExtractosCliente.ReglaReciboRetenidoPorEntrega.TEXTO_RETORNO
                            ? "el pedido tiene un retorno pendiente" : "la agencia no ha confirmado la entrega") + ": no cuenta como deuda."))
                .Distinct();
            return string.Concat(textos);
        }

        public bool hayQueSumarPortes()
        {
            if (EsTiendaOnline)
            {
                return false;
            }

            // Carlos 21/12/26: una nota de entrega no se factura, así que no lleva portes (la misma regla que al guardar:
            // GestorPortes.CalcularPortes, «Nota de entrega no lleva portes ni reembolso»). Caso: las 52 notas del regalo de Navidad
            // cogieron picking el 18/12/26 y a 51 se les añadieron portes de 6,05 € u 8,47 €, que Almacén tuvo que borrar una a una.
            if (EsNotaEntrega)
            {
                return false;
            }

            bool yaLlevaPortes = LlevaPortes();

            // Sugerencia 1340: en el grupo que viaja junto (modo 6) los portes se cobran una sola vez
            if (yaLlevaPortes || EsProductoYaFacturado || PortesYaEnElGrupo)
            {
                return false;
            }
            
            GestorStocksPicking gestorStocks = new GestorStocksPicking(this);
            GestorImportesMinimos gestorImportesMinimos = new GestorImportesMinimos(this);
            if (!gestorStocks.HayStockDeAlgo())
            {
                return false;
            }

            if (gestorImportesMinimos.LaEntregaLlegaAlImporteMinimo())
            {
                return false;
            }

            if (gestorImportesMinimos.LosProductosDelPedidoOriginalLlegabanAlImporteSinPortes())
            {
                return false;
            }

            if (!gestorStocks.TodoLoQueTieneStockEsSobrePedido() && !gestorImportesMinimos.LosProductosNoSobrePedidoOriginalesLlegabanAlImporteMinimo())
            {
                return true;
            }

            if (gestorStocks.TodoLoQueTieneStockEsSobrePedido() && !gestorImportesMinimos.LosProductosSobrePedidoLleganAlImporteMinimo())
            {
                return true;
            }

            return false;
            
        }
        /// <summary>
        /// Lleva ya una línea de portes en esta pasada. NestoAPI#918 (11/12/26): con LA regla de GestorPortes, la línea de condonación del
        /// club no cuenta como portes (si no, un pedido con solo la condonación no llevaría portes en la entrega parcial). La comisión
        /// contra reembolso (también 624…) sigue contando como hasta ahora.
        /// </summary>
        public bool LlevaPortes()
            => Lineas != null && Lineas.Any(l => Infraestructure.PedidosVenta.GestorPortes.EsCuentaPortesSinCondonacion(l.TipoLinea, l.Producto, l.Texto));

        public string CorreoUsuarioPedido
        {
            get => rellenadorPrepagos.CorreoUsuario(Usuario);
        }
    }
}