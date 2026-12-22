using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#606: una línea de producto de Algete con el reparto de sus unidades según de dónde van a salir. Lo que no
    /// cubren <see cref="EnAlgete"/>, <see cref="EnTiendas"/>, <see cref="EnCaminoDeTiendas"/> y <see cref="DelProveedor"/>
    /// no tiene fecha.
    /// </summary>
    public class LineaFechaEntregaAgencia
    {
        public string Producto { get; set; }
        public int Cantidad { get; set; }
        /// <summary>0 = regalo (Ganavisiones, regalo por importe, material promocional): NestoAPI#529.</summary>
        public decimal BaseImponible { get; set; }
        /// <summary>Fecha de entrega de la línea (entrega futura). Null = la de hoy.</summary>
        public DateTime? FechaEntrega { get; set; }
        /// <summary>La línea ya tiene picking: sale con él, hoy.</summary>
        public bool YaEnPicking { get; set; }
        /// <summary>Unidades libres en Algete (stock − lo que deben los demás pedidos).</summary>
        public int EnAlgete { get; set; }
        /// <summary>
        /// NestoAPI#606 (kits, 13/10/26): unidades que salen desmontando un kit libre en Algete (código del kit → unidades). Salen
        /// el mismo día que las libres: almacén desmonta con el informe de kits que saca antes de cada picking.
        /// </summary>
        public Dictionary<string, int> DeKits { get; set; } = new Dictionary<string, int>();
        /// <summary>Unidades que hay que traer de cada tienda (código de almacén → unidades).</summary>
        public Dictionary<string, int> EnTiendas { get; set; } = new Dictionary<string, int>();
        /// <summary>Unidades que ya vienen de camino a Algete en una reposición generada y sin recibir.</summary>
        public int EnCaminoDeTiendas { get; set; }
        /// <summary>
        /// Promesa en riesgo (pedido 930942, 19/11/26): de <see cref="EnCaminoDeTiendas"/>, las que se sabe en qué reposición y de qué tienda
        /// vienen (para decir «viene de camino en la reposición 81463 de Alcobendas»). El resto de <see cref="EnCaminoDeTiendas"/>, sin dato.
        /// </summary>
        public List<ReposicionEnCaminoAlgete> EnCaminoReposiciones { get; set; } = new List<ReposicionEnCaminoAlgete>();
        /// <summary>
        /// Incidencia 1688 (pedido 933092, 15/12/26): unidades que van de camino A una tienda (Algete → Reina) en una reposición terminada: salen
        /// como lo de esa tienda (<see cref="PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA"/>), con la siguiente reposición tienda → Algete
        /// POSTERIOR a su llegada a la tienda. Antes iban en <see cref="EnCaminoDeTiendas"/> y salían «el laborable siguiente».
        /// </summary>
        public List<ReposicionHaciaTienda> HaciaTiendas { get; set; } = new List<ReposicionHaciaTienda>();
        /// <summary>Unidades de un pedido a proveedor enviado (LinPedidoCmp) con su fecha prevista.</summary>
        public int DelProveedor { get; set; }
        public DateTime? FechaProveedor { get; set; }
        /// <summary>NestoAPI#606 (correo del pedido): número del pedido a proveedor de esa fecha prevista. Opcional.</summary>
        public int? PedidoProveedor { get; set; }
        /// <summary>Texto que acompaña a lo que no tiene fecha (p. ej. «sobre pedido»). Opcional.</summary>
        public string MotivoSinFecha { get; set; }
        /// <summary>NestoAPI#853: empresa del pedido a proveedor de <see cref="PedidoProveedor"/> (la 1 o la espejo).</summary>
        public string EmpresaProveedor { get; set; }
        /// <summary>NestoAPI#853: ese pedido a proveedor tiene un correo de seguimiento de la agencia aplicado y vigente.</summary>
        public bool ConSeguimientoAgencia { get; set; }
        public string AgenciaSeguimiento { get; set; }
        /// <summary>
        /// NestoAPI#853: hay un pedido a proveedor enviado que cubre lo que falta, pero con la prevista a más de
        /// <see cref="ClasificadorCausasModoServicio.DIAS_MAXIMOS_EN_CAMINO"/> días (no cuenta como «llega en días»: va sin fecha).
        /// </summary>
        public DateTime? FechaProveedorLejana { get; set; }
        public int? PedidoProveedorLejano { get; set; }
        /// <summary>NestoAPI#853 (caso 1): cuándo podría LLEGAR lo que aún no se ha pedido (<c>ReglaFechaOrientativaSinPedir</c>). Orientativa.</summary>
        public DateTime? LlegadaOrientativaSinPedir { get; set; }
        /// <summary>
        /// NestoAPI#606 (packs montables, 18/11/26): unidades de un pack (titular de un kit) que se montan YA en Algete con sus componentes
        /// libres. Salen como las libres: almacén las monta con el informe de kits de antes del picking (<see cref="BolsaMontajeAlgete"/>).
        /// </summary>
        public int Montaje { get; set; }
        /// <summary>
        /// NestoAPI#606 (packs montables): unidades del pack que se montarán en Algete cuando lleguen los componentes que faltan
        /// (<see cref="ComponentesMontaje"/>): su fecha es la del peor componente.
        /// </summary>
        public int MontajeConComponentes { get; set; }
        /// <summary>NestoAPI#606 (packs montables): lo que falta de cada componente, ya repartido con las reglas de cualquier producto (un nivel).</summary>
        public List<LineaFechaEntregaAgencia> ComponentesMontaje { get; set; }
        /// <summary>NestoAPI#606 (packs montables): Productos.Nombre (solo en los componentes, para el texto).</summary>
        public string Nombre { get; set; }
    }

    /// <summary>NestoAPI#606: todo lo que necesita <see cref="CalculadoraFechaEntregaAgencia"/>.</summary>
    public class EntradaFechaEntregaAgencia
    {
        public string Empresa { get; set; } = Constantes.Empresas.EMPRESA_POR_DEFECTO;
        public List<LineaFechaEntregaAgencia> Lineas { get; set; } = new List<LineaFechaEntregaAgencia>();
        /// <summary>Modo de servicio EFECTIVO (<see cref="Constantes.Pedidos.ModosServicio"/>).</summary>
        public byte ModoServicio { get; set; } = Constantes.Pedidos.ModosServicio.POR_DEFECTO;
        /// <summary>Modo de facturación EFECTIVO (<see cref="Constantes.Pedidos.ModosFacturacion"/>).</summary>
        public byte ModoFacturacion { get; set; } = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS;
        public string Ruta { get; set; }
        /// <summary>
        /// NestoAPI#764: el día de reparto del pedido por nuestra ruta (<see cref="DiasRepartoCodigosPostales.DiaRutaInterna"/>):
        /// solo sale ese día (si es festivo, el siguiente laborable) y se entrega el mismo día. Null = como siempre.
        /// </summary>
        public DayOfWeek? DiaRutaInterna { get; set; }
        /// <summary>Clientes.DiasEnServir ("11111"): el picking no saca un pedido cuya entrega cae en un día que cierra (#362).</summary>
        public string DiasEnServir { get; set; }
        /// <summary>El pedido ya tuvo alguna entrega (en el modo 4, lo que queda va de una vez).</summary>
        public bool TieneLineasServidas { get; set; }
        public DateTime Ahora { get; set; }
        public TimeSpan HoraCorte { get; set; } = HoraCortePicking.POR_DEFECTO;
        /// <summary>Calendario de reposiciones (ReposicionesCalendario).</summary>
        public IEnumerable<ReposicionCalendario> Calendario { get; set; } = new List<ReposicionCalendario>();
        /// <summary>
        /// Carlos (03/12/26): las horas de llegada aprendidas de las lecturas reales (<see cref="ReglaHoraLlegadaReposicion"/>), leídas UNA vez
        /// por ejecución. Null = las del calendario (los tests de siempre, el interruptor apagado o si no se pudieron leer).
        /// </summary>
        public HorasLlegadaReposiciones HorasLlegada { get; set; }
    }

    /// <summary>NestoAPI#606: cuándo entregamos el pedido a la agencia.</summary>
    public class ResultadoFechaEntregaAgencia
    {
        /// <summary>Día (sin hora) de la primera entrega a la agencia. Null = no se sabe (o no sale nada por agencia).</summary>
        public DateTime? PrimeraEntrega { get; set; }
        /// <summary>Día de la entrega con la que queda todo servido. Null = algo no tiene fecha.</summary>
        public DateTime? EntregaCompleta { get; set; }
        /// <summary>Todos los días en que sale algo, en orden.</summary>
        public List<DateTime> Entregas { get; set; } = new List<DateTime>();
        /// <summary>La que se enseña según el modo: «Todo junto» → la completa; el resto → la primera.</summary>
        public bool AplicaCompleta { get; set; }
        public DateTime? FechaQueAplica => AplicaCompleta ? EntregaCompleta : PrimeraEntrega;
        /// <summary>Por qué, en castellano, para el tooltip.</summary>
        public string Motivo { get; set; }
        /// <summary>
        /// NestoAPI#606 (08/10): aviso para la plantilla cuando la combinación de modos deja el pedido sin salir («Todo junto» +
        /// «todo ahora» con algo que falta), con la alternativa. Null si no hay nada que avisar.
        /// </summary>
        public string Aviso { get; set; }
        /// <summary>
        /// NestoAPI#606 (08/10): productos cuyo pedido al proveedor tiene la fecha prevista VENCIDA (ya pasó y no ha llegado):
        /// se ha supuesto que llegan el laborable siguiente a hoy. Quien llama avisa a Compras.
        /// </summary>
        public List<ProveedorVencidoFechaEntregaAgencia> ProveedorVencido { get; set; } = new List<ProveedorVencidoFechaEntregaAgencia>();
        /// <summary>
        /// NestoAPI#606 (correo del pedido, 09/10): de dónde sale cada producto (stock, reposición de tienda, proveedor, sin
        /// fecha), agrupado como las frases de <see cref="Motivo"/>, para que quien lo enseñe no tenga que recalcular nada.
        /// </summary>
        public List<PartidaFechaEntregaAgenciaDTO> Desglose { get; set; } = new List<PartidaFechaEntregaAgenciaDTO>();
        /// <summary>
        /// Pedido 931105: la fecha que se da (<see cref="FechaQueAplica"/>) cuando es posterior a la que daría la mercancía solo porque el pedido
        /// tiene una fecha de entrega posterior. Null en los demás casos.
        /// </summary>
        public DateTime? NoAntesDeFechaEntrega { get; set; }
    }

    /// <summary>NestoAPI#606 (08/10): un producto que espera un pedido a proveedor con la fecha prevista ya pasada.</summary>
    public class ProveedorVencidoFechaEntregaAgencia
    {
        public string Producto { get; set; }
        public DateTime FechaPrevista { get; set; }
        /// <summary>El día que se ha supuesto que llega (el laborable siguiente a hoy).</summary>
        public DateTime LlegadaSupuesta { get; set; }
    }

    /// <summary>
    /// NestoAPI#606: qué día entregamos el pedido a la agencia (el día del picking que lo saca: el picking de cierre es a la
    /// hora de corte y la agencia recoge esa tarde). Pura: sin BD ni reloj. REPLICA las reglas del picking
    /// (<see cref="GestorPicking"/>), no las inventa: se simula una pasada por cada día laborable de Algete.
    /// <list type="number">
    /// <item>Primer día posible de cada línea: <c>GestorPedidosVenta.FechaEntregaAjustada</c> (hora de corte, ruta con o sin
    /// portes, festivos de Algete, su fecha de entrega si es futura). Antes de ese día la línea no está en el picking
    /// (<c>BorrarLineasEntregaFutura</c>).</item>
    /// <item>Cuándo está cada unidad en Algete: libres → ya; en una tienda → el día en que sale el pedido que espera la
    /// próxima reposición de esa tienda (<see cref="CalculadoraFechaReposicion"/>: sale ese mismo día si la fila del
    /// calendario llega a Algete ANTES de la hora de corte del picking, <see cref="HoraCortePicking"/>; si no, el laborable
    /// siguiente); en camino desde una tienda → el laborable siguiente a hoy, salvo la reposición terminada antes de hoy, que llega hoy
    /// con el viaje del calendario (<see cref="ReglaReposicionDeCamino"/>, pedido 932041); del proveedor → el laborable siguiente a su
    /// fecha prevista (la fecha no tiene hora; si la prevista cae en sábado, domingo o festivo, cuenta como el siguiente
    /// laborable, NestoAPI#627); con la fecha prevista vencida, se supone que llega el laborable siguiente a
    /// hoy y sale el laborable siguiente a ese (<see cref="ResultadoFechaEntregaAgencia.ProveedorVencido"/>); el resto, sin
    /// fecha.</item>
    /// <item>Cada día: si la entrega (el laborable siguiente) cae en un día que el cliente cierra, no sale
    /// (<see cref="GestorDiasEnServir"/>). Por nuestra ruta (AT/16, con día de reparto o sin él) la entrega es el MISMO día del
    /// picking (NestoAPI#588, <see cref="GestorDiasEnServir.CalcularDiaEntregaRutaPropia"/>) y un día sin reparto propio no
    /// sale (NestoAPI#841). Modo 3: no sale mientras le quede algo por llegar de las tiendas
    /// (<see cref="GestorReposicionTiendas"/>). Exige tenerlo todo el modo 1, el 4 tras la primera entrega y cualquier
    /// modo si lo único que falta son regalos (<see cref="PedidoPicking.ExigeStockDeTodo"/>, #529). Si tiene productos de
    /// pago, tiene que salir alguno de pago (<see cref="GestorStocksPicking.HayStockDeAlgo"/>).</item>
    /// <item>Facturación «todo ahora» (<see cref="GestorFacturarTodoAhora"/>): en su primera pasada sale lo que hay (nada, si
    /// el modo exige tenerlo todo y falta algo) y lo demás se va a la nota de entrega, que nace SIN fecha
    /// (<c>CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR</c>). «Por entregas» y «al completar» no cambian
    /// cuándo sale la mercancía, solo cuándo se factura.</item>
    /// </list>
    /// No modela la retención por prepago ni el importe mínimo de portes (no retienen: solo añaden portes).
    /// </summary>
    public class CalculadoraFechaEntregaAgencia
    {
        private const int DIAS_MARGEN_HORIZONTE = 31;
        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        private readonly Func<DateTime, string, bool> esFestivo;
        private readonly CalculadoraFechaReposicion calculadoraReposicion;

        public CalculadoraFechaEntregaAgencia() : this(GestorFestivos.EsFestivo)
        {
        }

        /// <param name="esFestivo">(día, almacén) → true si ese almacén no trabaja ese día.</param>
        public CalculadoraFechaEntregaAgencia(Func<DateTime, string, bool> esFestivo)
        {
            this.esFestivo = esFestivo ?? throw new ArgumentNullException(nameof(esFestivo));
            calculadoraReposicion = new CalculadoraFechaReposicion(esFestivo);
        }

        public ResultadoFechaEntregaAgencia Calcular(EntradaFechaEntregaAgencia entrada)
        {
            if (entrada == null)
            {
                throw new ArgumentNullException(nameof(entrada));
            }
            byte servicio = entrada.ModoServicio;
            bool todoAhora = Constantes.Pedidos.ModosFacturacion.EsTodoAhora(entrada.ModoFacturacion);
            DateTime hoy = entrada.Ahora.Date;
            var resultado = new ResultadoFechaEntregaAgencia
            {
                AplicaCompleta = Constantes.Pedidos.ModosServicio.EsTodoJunto(servicio)
            };
            var avisos = new List<string>();

            List<Lote> lotes = CrearLotes(entrada, hoy, avisos);
            var entregas = new SortedSet<DateTime>();

            // Lo que ya tiene picking sale con él, hoy.
            List<Lote> enPicking = lotes.Where(l => l.YaEnPicking).ToList();
            if (enPicking.Any())
            {
                _ = entregas.Add(hoy);
                enPicking.ForEach(l => l.Enviado = true);
            }
            bool servido = entrada.TieneLineasServidas || enPicking.Any();

            if (!lotes.Any())
            {
                resultado.Motivo = "El pedido no tiene productos pendientes que salgan de Algete por agencia.";
                return resultado;
            }

            DateTime inicio = lotes.Where(l => !l.Enviado).Select(l => l.Elegible).DefaultIfEmpty(hoy).Min();
            DateTime ultimaConocida = lotes.Select(l => l.Elegible)
                .Concat(lotes.Where(l => l.Disponible.HasValue).Select(l => l.Disponible.Value))
                .DefaultIfEmpty(hoy).Max();
            DateTime horizonte = ultimaConocida.AddDays(DIAS_MARGEN_HORIZONTE);
            bool esperoTiendas = false;
            bool esperoRegalos = false;
            bool fueANota = false;
            bool todoANota = false;
            var diasCerrados = new List<DateTime>();
            bool porNuestraRuta = PorNuestraRuta(entrada);

            for (DateTime dia = inicio; dia <= horizonte && lotes.Any(l => l.Pendiente); dia = dia.AddDays(1))
            {
                if (!EsLaborable(dia))
                {
                    continue;
                }
                List<Lote> pendientes = lotes.Where(l => l.Pendiente).ToList();
                List<Lote> considerados = pendientes.Where(l => l.Elegible <= dia).ToList();
                if (!considerados.Any())
                {
                    continue;
                }

                // NestoAPI#764: por nuestra ruta con día de reparto, solo sale el día de su ruta y se entrega ese mismo día.
                if (entrada.DiaRutaInterna.HasValue && !CalendarioRutasDia.EsDiaDeReparto(entrada.DiaRutaInterna.Value, dia, SinRepartoPropio))
                {
                    continue;
                }

                // NestoAPI#588/#841 (09/11/26): por nuestra ruta sin día de reparto (la 16 de Algete, CP fuera de la tabla) sale
                // cualquier día con reparto propio; un día sin él, como el picking (CalcularDiaEntregaRutaPropia), no.
                if (porNuestraRuta && !entrada.DiaRutaInterna.HasValue && SinRepartoPropio(dia))
                {
                    continue;
                }

                // #362: si la entrega (el laborable siguiente a la salida) cae en un día que el cliente cierra, no sale. Por nuestra
                // ruta (con día o sin él) se entrega el mismo día del picking (NestoAPI#588), como mira GestorPicking.
                DateTime diaEntrega = porNuestraRuta ? dia : GestorDiasEnServir.CalcularDiaEntrega(dia, f => !EsLaborable(f));
                if (!GestorDiasEnServir.EstaAbierto(entrada.DiasEnServir, diaEntrega))
                {
                    diasCerrados.Add(diaEntrega);
                    continue;
                }

                // Modo 3 (GestorReposicionTiendas.MarcarEsperas, sobre TODAS sus líneas): no sale mientras le quede algo
                // suyo por llegar de las tiendas.
                if (servicio == Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS
                    && pendientes.Any(l => l.DeTienda && !EstaEnAlgete(l, dia)))
                {
                    esperoTiendas = true;
                    continue;
                }

                List<Lote> disponibles = considerados.Where(l => EstaEnAlgete(l, dia)).ToList();
                List<Lote> faltan = considerados.Where(l => !EstaEnAlgete(l, dia)).ToList();
                bool loQueFaltaSonRegalos = faltan.Any() && faltan.All(l => l.EsRegalo);
                bool exigeTodo = servicio == Constantes.Pedidos.ModosServicio.TODO_JUNTO
                    || (servicio == Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ && servido)
                    || loQueFaltaSonRegalos;

                if (todoAhora)
                {
                    // GestorFacturarTodoAhora: se factura todo en esta pasada; lo que no sale va a la nota (sin fecha).
                    if (exigeTodo && faltan.Any())
                    {
                        considerados.ForEach(l => l.ANota = true);
                        todoANota = true;
                    }
                    else
                    {
                        if (disponibles.Any())
                        {
                            _ = entregas.Add(dia);
                            disponibles.ForEach(l => l.Enviado = true);
                            servido = true;
                        }
                        faltan.ForEach(l => l.ANota = true);
                    }
                    fueANota |= considerados.Any(l => l.ANota);
                    continue;
                }

                if (exigeTodo && faltan.Any())
                {
                    esperoRegalos |= loQueFaltaSonRegalos && servicio != Constantes.Pedidos.ModosServicio.TODO_JUNTO;
                    continue;
                }
                if (!disponibles.Any())
                {
                    continue;
                }
                // HayStockDeAlgo: con productos de pago en el pedido, tiene que salir alguno de pago.
                if (considerados.Any(l => !l.EsRegalo) && !disponibles.Any(l => !l.EsRegalo))
                {
                    continue;
                }
                _ = entregas.Add(dia);
                disponibles.ForEach(l => l.Enviado = true);
                servido = true;
            }

            resultado.Entregas = entregas.ToList();
            resultado.PrimeraEntrega = entregas.Any() ? entregas.Min : (DateTime?)null;
            resultado.EntregaCompleta = entregas.Any() && lotes.All(l => l.Enviado) ? entregas.Max : (DateTime?)null;
            resultado.Motivo = Motivo(entrada, resultado, lotes, avisos, esperoTiendas, esperoRegalos, fueANota, todoANota, diasCerrados);
            resultado.Desglose = Desglose(lotes);
            // NestoAPI#606 (packs montables): el vencido de un componente se avisa con el componente, no con el pack
            resultado.ProveedorVencido = lotes
                .Concat(lotes.SelectMany(l => l.LotesComponentes))
                .Where(l => l.Origen != ORIGEN_MONTAJE && l.LlegadaSupuesta.HasValue && l.FechaProveedor.HasValue)
                .GroupBy(l => l.Producto, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ProveedorVencidoFechaEntregaAgencia
                {
                    Producto = g.Key,
                    FechaPrevista = g.Min(l => l.FechaProveedor.Value),
                    LlegadaSupuesta = g.Min(l => l.LlegadaSupuesta.Value)
                })
                .ToList();
            if (todoANota && servicio == Constantes.Pedidos.ModosServicio.TODO_JUNTO)
            {
                resultado.Aviso = AvisoTodoJuntoYTodoAhora(entrada);
            }
            // Pedido 931105: si lo que retrasa la fecha es la fecha de entrega del pedido, se dice (una vez). Solo el texto: la fecha no cambia.
            resultado.NoAntesDeFechaEntrega = FechaPorLaFechaDeEntrega(entrada, resultado);
            if (resultado.NoAntesDeFechaEntrega.HasValue)
            {
                string frase = TextosCertezaFechaEntrega.FechaEntregaDelPedido(resultado.NoAntesDeFechaEntrega.Value, d => Dia(d, hoy));
                resultado.Motivo = string.IsNullOrWhiteSpace(resultado.Motivo) ? frase : resultado.Motivo.TrimEnd() + " " + frase;
            }
            return resultado;
        }

        /// <summary>
        /// Pedido 931105: la fecha que se da, si sin las fechas de entrega de las líneas (todas «hoy») saldría antes. El mismo cálculo sin BD
        /// (como <see cref="AvisoTodoJuntoYTodoAhora"/>); las fechas de las líneas se restauran siempre.
        /// </summary>
        private DateTime? FechaPorLaFechaDeEntrega(EntradaFechaEntregaAgencia entrada, ResultadoFechaEntregaAgencia resultado)
        {
            DateTime hoy = entrada.Ahora.Date;
            List<LineaFechaEntregaAgencia> conFecha = (entrada.Lineas ?? new List<LineaFechaEntregaAgencia>())
                .Where(l => l != null && l.Cantidad > 0 && l.FechaEntrega.HasValue && l.FechaEntrega.Value.Date > hoy)
                .ToList();
            if (!resultado.FechaQueAplica.HasValue || conFecha.Count == 0)
            {
                return null;
            }
            var originales = conFecha.Select(l => l.FechaEntrega).ToList();
            try
            {
                conFecha.ForEach(l => l.FechaEntrega = null);
                ResultadoFechaEntregaAgencia sinFechas = Calcular(entrada);
                return sinFechas.FechaQueAplica.HasValue && sinFechas.FechaQueAplica.Value.Date < resultado.FechaQueAplica.Value.Date
                    ? resultado.FechaQueAplica.Value.Date
                    : (DateTime?)null;
            }
            finally
            {
                for (int i = 0; i < conFecha.Count; i++)
                {
                    conFecha[i].FechaEntrega = originales[i];
                }
            }
        }

        /// <summary>
        /// NestoAPI#606 (08/10): con «Todo junto» y «todo ahora», si falta algo no sale nada (todo pasa a la nota de entrega, que
        /// nace sin fecha). Se calcula la alternativa con «Ahora lo que hay, el resto de una vez» (misma facturación) para
        /// decirle al usuario cuándo saldría la primera parte. Barato: el mismo cálculo sin BD.
        /// </summary>
        private string AvisoTodoJuntoYTodoAhora(EntradaFechaEntregaAgencia entrada)
        {
            const byte alternativo = Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ;
            string inicio = $"Con «{Constantes.Pedidos.ModosServicio.Nombre(Constantes.Pedidos.ModosServicio.TODO_JUNTO)}» el pedido no sale " +
                "hasta que esté todo";
            ResultadoFechaEntregaAgencia otro = Calcular(new EntradaFechaEntregaAgencia
            {
                Empresa = entrada.Empresa,
                Lineas = entrada.Lineas,
                ModoServicio = alternativo,
                ModoFacturacion = entrada.ModoFacturacion,
                Ruta = entrada.Ruta,
                DiaRutaInterna = entrada.DiaRutaInterna,
                DiasEnServir = entrada.DiasEnServir,
                TieneLineasServidas = entrada.TieneLineasServidas,
                Ahora = entrada.Ahora,
                HoraCorte = entrada.HoraCorte,
                Calendario = entrada.Calendario,
                HorasLlegada = entrada.HorasLlegada
            });
            string nombre = Constantes.Pedidos.ModosServicio.Nombre(alternativo);
            return otro.PrimeraEntrega.HasValue
                ? $"{inicio}; si elige «{nombre}», la primera parte sale el {Dia(otro.PrimeraEntrega.Value, entrada.Ahora)}."
                : $"{inicio}; si elige «{nombre}», sale una primera parte en cuanto haya algo (ahora mismo no hay nada que pueda salir).";
        }

        /// <summary>
        /// NestoAPI#606 (correo del pedido): los lotes agrupados por producto y origen, en el orden en que se explican. Puede
        /// salir el = el día en que está en Algete, pero nunca antes de que la línea entre en el picking.
        /// </summary>
        private static List<PartidaFechaEntregaAgenciaDTO> Desglose(List<Lote> lotes)
        {
            return lotes
                .Select(l => new
                {
                    Lote = l,
                    PuedeSalirEl = l.Disponible.HasValue ? (l.Disponible.Value > l.Elegible ? l.Disponible.Value : l.Elegible) : (DateTime?)null
                })
                .GroupBy(x => new
                {
                    x.Lote.Origen, x.Lote.Producto, x.Lote.Tienda, x.Lote.Kit, x.PuedeSalirEl, x.Lote.LlegaAAlgete, x.Lote.FechaProveedor, x.Lote.LlegadaSupuesta,
                    x.Lote.PedidoProveedor, x.Lote.MotivoSinFecha, x.Lote.ANota, x.Lote.ConSeguimientoAgencia, x.Lote.AgenciaSeguimiento, x.Lote.FechaOrientativa,
                    x.Lote.PedidoProveedorOrientativo, x.Lote.FechaPrevistaOrientativa, x.Lote.ComponenteQueFalta, x.Lote.NombreComponente, x.Lote.OrigenComponente,
                    x.Lote.TraspasoEnCamino, x.Lote.TiendaEnCamino, x.Lote.TraspasoHaciaTienda, x.Lote.LlegaATienda
                })
                .Select(g => new PartidaFechaEntregaAgenciaDTO
                {
                    Origen = g.Key.Origen,
                    Producto = g.Key.Producto,
                    Unidades = g.Sum(x => x.Lote.Unidades),
                    Tienda = g.Key.Tienda,
                    Kit = g.Key.Kit,
                    LlegaAAlgete = g.Key.LlegaAAlgete,
                    PuedeSalirEl = g.Key.PuedeSalirEl,
                    FechaPrevistaProveedor = g.Key.FechaProveedor,
                    LlegadaSupuesta = g.Key.LlegadaSupuesta,
                    PedidoProveedor = g.Key.PedidoProveedor,
                    MotivoSinFecha = g.Key.MotivoSinFecha,
                    ANotaDeEntrega = g.Key.ANota,
                    ConSeguimientoAgencia = g.Key.ConSeguimientoAgencia,
                    AgenciaSeguimiento = g.Key.AgenciaSeguimiento,
                    FechaOrientativa = g.Key.FechaOrientativa,
                    PedidoProveedorOrientativo = g.Key.PedidoProveedorOrientativo,
                    FechaPrevistaProveedorOrientativo = g.Key.FechaPrevistaOrientativa,
                    ComponenteQueFalta = g.Key.ComponenteQueFalta,
                    NombreComponente = g.Key.NombreComponente,
                    OrigenComponente = g.Key.OrigenComponente,
                    TraspasoEnCamino = g.Key.TraspasoEnCamino,
                    TiendaEnCamino = g.Key.TiendaEnCamino,
                    TraspasoHaciaTienda = g.Key.TraspasoHaciaTienda,
                    LlegaATienda = g.Key.LlegaATienda
                })
                .Select(p =>
                {
                    // NestoAPI#853: el grado de certeza, con la misma regla que usan los textos
                    p.Certeza = TextosCertezaFechaEntrega.Certeza(p);
                    return p;
                })
                .OrderBy(p => Array.IndexOf(PartidaFechaEntregaAgenciaDTO.ORDEN_ORIGENES, p.Origen))
                .ThenBy(p => p.PuedeSalirEl ?? DateTime.MaxValue)
                .ThenBy(p => p.Producto, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool EstaEnAlgete(Lote lote, DateTime dia) => lote.Disponible.HasValue && lote.Disponible.Value <= dia;

        private List<Lote> CrearLotes(EntradaFechaEntregaAgencia entrada, DateTime hoy, List<string> avisos)
        {
            var lotes = new List<Lote>();
            var reposicionPorTienda = new Dictionary<string, ProximaReposicionDTO>(StringComparer.OrdinalIgnoreCase);
            foreach (LineaFechaEntregaAgencia linea in (entrada.Lineas ?? new List<LineaFechaEntregaAgencia>()).Where(l => l != null && l.Cantidad > 0))
            {
                DateTime fechaLinea = linea.FechaEntrega.HasValue && linea.FechaEntrega.Value > DateTime.MinValue ? linea.FechaEntrega.Value : hoy;
                DateTime elegible = GestorPedidosVenta.FechaEntregaAjustada(fechaLinea, entrada.Ruta, Constantes.Almacenes.ALGETE,
                    entrada.Ahora, entrada.HoraCorte, esFestivo, entrada.DiaRutaInterna);
                lotes.AddRange(LotesDeLinea(linea, elegible, entrada, hoy, reposicionPorTienda));
            }
            return lotes;
        }

        /// <summary>
        /// Los lotes de una línea, en el orden de siempre: picking; libres en Algete; desmontando kits; montando el pack en Algete
        /// (NestoAPI#606, packs montables); tiendas; en camino; proveedor; el pack que espera a sus componentes; sin fecha. Lo usan también los
        /// componentes de un pack (la misma regla para cualquier producto).
        /// </summary>
        private List<Lote> LotesDeLinea(LineaFechaEntregaAgencia linea, DateTime elegible, EntradaFechaEntregaAgencia entrada, DateTime hoy,
            Dictionary<string, ProximaReposicionDTO> reposicionPorTienda)
        {
            var lotes = new List<Lote>();
            {
                bool regalo = linea.BaseImponible == 0;
                string producto = linea.Producto?.Trim();

                Lote Nuevo(int unidades, DateTime? disponible, string origen, string tienda = null, string sinFecha = null)
                {
                    return new Lote
                    {
                        Producto = producto,
                        Unidades = unidades,
                        Elegible = elegible,
                        Disponible = disponible,
                        Origen = origen,
                        Tienda = tienda,
                        EsRegalo = regalo,
                        MotivoSinFecha = sinFecha
                    };
                }

                if (linea.YaEnPicking)
                {
                    Lote lote = Nuevo(linea.Cantidad, hoy, ORIGEN_PICKING);
                    lote.YaEnPicking = true;
                    lotes.Add(lote);
                    return lotes;
                }

                int resto = linea.Cantidad;
                int Tomar(int unidades)
                {
                    int tomadas = Math.Min(resto, Math.Max(0, unidades));
                    resto -= tomadas;
                    return tomadas;
                }

                int algete = Tomar(linea.EnAlgete);
                if (algete > 0)
                {
                    lotes.Add(Nuevo(algete, hoy, ORIGEN_ALGETE));
                }
                foreach (KeyValuePair<string, int> kit in (linea.DeKits ?? new Dictionary<string, int>()).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    int unidades = Tomar(kit.Value);
                    if (unidades > 0)
                    {
                        Lote lote = Nuevo(unidades, hoy, ORIGEN_KIT);
                        lote.Kit = kit.Key?.Trim();
                        lotes.Add(lote);
                    }
                }
                // NestoAPI#606 (packs montables): se monta en Algete con sus componentes libres: sale como lo libre
                int montaje = Tomar(linea.Montaje);
                if (montaje > 0)
                {
                    lotes.Add(Nuevo(montaje, hoy, ORIGEN_MONTAJE));
                }
                foreach (KeyValuePair<string, int> tienda in (linea.EnTiendas ?? new Dictionary<string, int>()).OrderBy(t => t.Key))
                {
                    int unidades = Tomar(tienda.Value);
                    if (unidades <= 0)
                    {
                        continue;
                    }
                    string codigo = tienda.Key?.Trim().ToUpperInvariant();
                    if (!reposicionPorTienda.TryGetValue(codigo, out ProximaReposicionDTO reposicion))
                    {
                        // Carlos (03/12/26): con la hora de llegada aprendida de su ruta (la (a), la del mismo día), si la hay
                        reposicion = calculadoraReposicion.Calcular(CalendarioConHorasAprendidas(entrada), codigo, Constantes.Almacenes.ALGETE, entrada.HoraCorte,
                            entrada.Ahora, entrada.Empresa);
                        reposicionPorTienda[codigo] = reposicion;
                    }
                    DateTime? sale = reposicion?.PedidoSaleEl.Date;
                    Lote lote = Nuevo(unidades, sale, ORIGEN_TIENDA, codigo,
                        sale.HasValue ? null : $"no hay calendario de reposición desde {NombreAlmacen(codigo)}");
                    lote.DeTienda = true;
                    lote.LlegaAAlgete = reposicion?.LlegaEl;
                    lotes.Add(lote);
                }
                // Promesa en riesgo (pedido 930942): lo que se sabe en qué reposición viene, con su número y su tienda; el resto, sin dato.
                int enCaminoConDato = 0;
                foreach (ReposicionEnCaminoAlgete reposicion in (linea.EnCaminoReposiciones ?? new List<ReposicionEnCaminoAlgete>())
                    .Where(r => r != null && r.Unidades > 0))
                {
                    int unidades = Tomar(Math.Min(reposicion.Unidades, linea.EnCaminoDeTiendas - enCaminoConDato));
                    if (unidades <= 0)
                    {
                        continue;
                    }
                    enCaminoConDato += unidades;
                    // Pedido 932041 (03/12/26): la terminada antes de hoy llega hoy, con el viaje del calendario (ReglaReposicionDeCamino)
                    Lote lote = Nuevo(unidades, SaleDeCamino(reposicion, entrada), ORIGEN_EN_CAMINO);
                    lote.DeTienda = true;
                    lote.TraspasoEnCamino = reposicion.Traspaso;
                    lote.TiendaEnCamino = reposicion.Tienda?.Trim().ToUpperInvariant();
                    lotes.Add(lote);
                }
                // Incidencia 1688 (pedido 933092): lo que va de camino A una tienda llega a la tienda y vuelve a Algete con la siguiente
                // reposición de esa tienda cuyo cierre es posterior a su llegada.
                foreach (ReposicionHaciaTienda haciaTienda in (linea.HaciaTiendas ?? new List<ReposicionHaciaTienda>()).Where(r => r != null && r.Unidades > 0))
                {
                    int unidades = Tomar(haciaTienda.Unidades);
                    if (unidades <= 0)
                    {
                        continue;
                    }
                    string codigo = haciaTienda.Tienda?.Trim().ToUpperInvariant();
                    DateTime llegaATienda = LlegadaATienda(haciaTienda, entrada);
                    ProximaReposicionDTO vuelta = calculadoraReposicion.Calcular(CalendarioConHorasAprendidas(entrada), codigo, Constantes.Almacenes.ALGETE,
                        entrada.HoraCorte, llegaATienda, entrada.Empresa);
                    DateTime? sale = vuelta?.PedidoSaleEl.Date;
                    Lote lote = Nuevo(unidades, sale, ORIGEN_TIENDA, codigo,
                        sale.HasValue ? null : $"va camino de {NombreAlmacen(codigo)} y no hay calendario de reposición desde {NombreAlmacen(codigo)}");
                    lote.DeTienda = true;
                    lote.LlegaAAlgete = vuelta?.LlegaEl;
                    lote.TraspasoHaciaTienda = haciaTienda.Traspaso;
                    lote.LlegaATienda = llegaATienda;
                    lotes.Add(lote);
                }
                // Incidencia 1688: lo que cuenta en el disponible pero no se sabe en qué reposición viene ni a dónde va NO tiene fecha (antes,
                // «el laborable siguiente» sin saber de dónde: una fecha inventada que se presentaba como prácticamente segura).
                int enCamino = Tomar(linea.EnCaminoDeTiendas - enCaminoConDato);
                if (enCamino > 0)
                {
                    Lote lote = Nuevo(enCamino, null, ORIGEN_SIN_STOCK, sinFecha: MOTIVO_TRASPASO_SIN_SITUAR);
                    lotes.Add(lote);
                }
                int proveedor = Tomar(linea.DelProveedor);
                if (proveedor > 0)
                {
                    // NestoAPI#627 (Carlos 14/10/26): si la prevista cae en sábado, domingo o festivo de Algete, ese día no se
                    // puede dar de alta la mercancía: cuenta como el siguiente laborable, en el cálculo y en los textos.
                    DateTime? prevista = linea.FechaProveedor.HasValue ? RecepcionPrevistaEfectiva(linea.FechaProveedor.Value) : (DateTime?)null;
                    if (prevista.HasValue && prevista.Value >= hoy)
                    {
                        // Decisión de Carlos (08/10): LinPedidoCmp.FechaRecepción es solo FECHA (sin hora), así que lo que
                        // llega del proveedor el día F sale en el picking del laborable SIGUIENTE a F, nunca el mismo F
                        // (no sabemos si llega antes de la hora de corte).
                        Lote lote = Nuevo(proveedor, SiguienteLaborable(prevista.Value), ORIGEN_PROVEEDOR);
                        lote.FechaProveedor = prevista;
                        lote.PedidoProveedor = linea.PedidoProveedor;
                        lote.ConSeguimientoAgencia = linea.ConSeguimientoAgencia;
                        lote.AgenciaSeguimiento = linea.AgenciaSeguimiento;
                        lotes.Add(lote);
                    }
                    else if (prevista.HasValue)
                    {
                        // Decisión de Carlos (08/10): fecha prevista VENCIDA (ya pasó y no ha llegado) → se supone que llega
                        // mañana (el laborable siguiente a hoy) y sale en el picking del laborable siguiente a ese. El motivo
                        // lo advierte y quien llama avisa a Compras.
                        DateTime llegada = SiguienteLaborable(hoy);
                        Lote lote = Nuevo(proveedor, SiguienteLaborable(llegada), ORIGEN_PROVEEDOR);
                        lote.FechaProveedor = prevista;
                        lote.LlegadaSupuesta = llegada;
                        lote.PedidoProveedor = linea.PedidoProveedor;
                        lote.ConSeguimientoAgencia = linea.ConSeguimientoAgencia;
                        lote.AgenciaSeguimiento = linea.AgenciaSeguimiento;
                        lotes.Add(lote);
                    }
                    else
                    {
                        lotes.Add(Nuevo(proveedor, null, ORIGEN_PROVEEDOR, sinFecha: "el pedido al proveedor no tiene fecha prevista"));
                    }
                }
                // NestoAPI#606 (packs montables): lo que se monta cuando lleguen los componentes que faltan
                int conComponentes = Tomar(linea.MontajeConComponentes);
                if (conComponentes > 0)
                {
                    lotes.Add(LoteMontajeConComponentes(Nuevo(conComponentes, null, ORIGEN_MONTAJE), linea, elegible, entrada, hoy, reposicionPorTienda));
                }
                if (resto > 0)
                {
                    Lote lote = Nuevo(resto, null, ORIGEN_SIN_STOCK, sinFecha: string.IsNullOrWhiteSpace(linea.MotivoSinFecha)
                        ? "no hay stock ni fecha de llegada" : linea.MotivoSinFecha.Trim());
                    Orientar(lote, linea);
                    lotes.Add(lote);
                }
            }
            return lotes;
        }

        /// <summary>
        /// NestoAPI#606 (packs montables, 18/11/26): el pack que espera componentes sale el día del PEOR componente, calculado con las reglas de
        /// cualquier producto (<see cref="LotesDeLinea"/>: tienda → reposición, proveedor → su llegada, sin stock → sin fecha y orientativa). Con
        /// fecha: <see cref="ORIGEN_MONTAJE"/> con el componente que manda y su origen; sin fecha: <see cref="ORIGEN_SIN_STOCK"/> nombrando el
        /// componente. Un solo nivel.
        /// </summary>
        private Lote LoteMontajeConComponentes(Lote lote, LineaFechaEntregaAgencia linea, DateTime elegible, EntradaFechaEntregaAgencia entrada, DateTime hoy,
            Dictionary<string, ProximaReposicionDTO> reposicionPorTienda)
        {
            var componentes = (linea.ComponentesMontaje ?? new List<LineaFechaEntregaAgencia>())
                .Where(c => c != null && c.Cantidad > 0)
                .Select(c =>
                {
                    List<Lote> suyos = LotesDeLinea(c, elegible, entrada, hoy, reposicionPorTienda);
                    bool sinFecha = suyos.Any(l => !l.Disponible.HasValue);
                    Lote manda = sinFecha
                        ? suyos.First(l => !l.Disponible.HasValue)
                        : suyos.OrderByDescending(l => l.Disponible.Value).ThenByDescending(l => Array.IndexOf(PartidaFechaEntregaAgenciaDTO.ORDEN_ORIGENES, l.Origen)).First();
                    return new { Linea = c, Lotes = suyos, SinFecha = sinFecha, Manda = manda };
                })
                .ToList();
            lote.LotesComponentes = componentes.SelectMany(c => c.Lotes).ToList();
            lote.DeTienda = lote.LotesComponentes.Any(l => l.DeTienda);
            if (!componentes.Any())
            {
                lote.Origen = ORIGEN_SIN_STOCK;
                lote.MotivoSinFecha = "no hay stock ni fecha de llegada";
                return lote;
            }
            var peor = componentes.FirstOrDefault(c => c.SinFecha)
                ?? componentes.OrderByDescending(c => c.Manda.Disponible.Value).First();
            lote.ComponenteQueFalta = peor.Linea.Producto?.Trim();
            lote.NombreComponente = peor.Linea.Nombre;
            lote.OrigenComponente = peor.Manda.Origen;
            if (peor.SinFecha)
            {
                lote.Origen = ORIGEN_SIN_STOCK;
                lote.Disponible = null;
                lote.MotivoSinFecha = $"para montarlo en Algete falta {MontajeKits.Componente(new PartidaFechaEntregaAgenciaDTO { ComponenteQueFalta = lote.ComponenteQueFalta, NombreComponente = lote.NombreComponente })}" +
                    $": {peor.Manda.MotivoSinFecha ?? "no hay stock ni fecha de llegada"}";
                // Orientativa: la peor de los componentes, solo si todos tienen alguna (fecha u orientativa)
                DateTime? Orientativa(List<Lote> suyos)
                {
                    List<Lote> sinFecha = suyos.Where(l => !l.Disponible.HasValue).ToList();
                    return sinFecha.All(l => l.FechaOrientativa.HasValue) ? sinFecha.Max(l => l.FechaOrientativa) : null;
                }
                List<DateTime?> fechas = componentes.Select(c => c.SinFecha ? Orientativa(c.Lotes) : c.Manda.Disponible).ToList();
                lote.FechaOrientativa = fechas.All(f => f.HasValue) ? fechas.Max() : null;
                return lote;
            }
            lote.Disponible = peor.Manda.Disponible;
            lote.Tienda = peor.Manda.Tienda;
            lote.LlegaAAlgete = peor.Manda.LlegaAAlgete;
            lote.FechaProveedor = peor.Manda.FechaProveedor;
            lote.LlegadaSupuesta = peor.Manda.LlegadaSupuesta;
            lote.PedidoProveedor = peor.Manda.PedidoProveedor;
            lote.ConSeguimientoAgencia = peor.Manda.ConSeguimientoAgencia;
            lote.AgenciaSeguimiento = peor.Manda.AgenciaSeguimiento;
            return lote;
        }

        /// <summary>
        /// NestoAPI#853: la fecha ORIENTATIVA de lo que se queda sin fecha: la de un pedido a proveedor previsto a más de 15 días o la
        /// llegada estimada de lo que aún no se ha pedido, con la misma regla del motor (llega F → sale el laborable siguiente a F, y una
        /// prevista en festivo cuenta como el siguiente laborable) y nunca antes de que la línea entre en el picking. El lote sigue SIN fecha
        /// (<see cref="Lote.Disponible"/> null): no cambia la primera entrega, la completa ni la prometida.
        /// </summary>
        private void Orientar(Lote lote, LineaFechaEntregaAgencia linea)
        {
            DateTime? llegada = null;
            if (linea.FechaProveedorLejana.HasValue)
            {
                llegada = RecepcionPrevistaEfectiva(linea.FechaProveedorLejana.Value);
                lote.PedidoProveedorOrientativo = linea.PedidoProveedorLejano;
                lote.FechaPrevistaOrientativa = llegada;
            }
            else if (linea.LlegadaOrientativaSinPedir.HasValue)
            {
                llegada = RecepcionPrevistaEfectiva(linea.LlegadaOrientativaSinPedir.Value);
            }
            if (llegada.HasValue)
            {
                DateTime sale = SiguienteLaborable(llegada.Value);
                lote.FechaOrientativa = sale < lote.Elegible ? lote.Elegible : sale;
            }
        }

        private string Motivo(EntradaFechaEntregaAgencia entrada, ResultadoFechaEntregaAgencia resultado, List<Lote> lotes, List<string> avisos,
            bool esperoTiendas, bool esperoRegalos, bool fueANota, bool todoANota, List<DateTime> diasCerrados)
        {
            var frases = new List<string>();
            DateTime hoy = entrada.Ahora.Date;
            // NestoAPI#764: con día de reparto no va a la agencia: lo reparte nuestra ruta el mismo día en que se prepara.
            // NestoAPI#588: sin día de reparto, también (AT/16).
            bool porNuestraRuta = PorNuestraRuta(entrada);
            // Novedad 1745: con «Recoge en tienda» no va a la agencia: la fecha es cuando está listo para recoger
            string almacenRecogida = ReglaDestinoFechaEntrega.AlmacenRecogida(entrada.Ruta);
            if (almacenRecogida != null)
            {
                string tienda = ReglaDestinoFechaEntrega.NombreTienda(almacenRecogida);
                if (resultado.PrimeraEntrega.HasValue && resultado.EntregaCompleta == resultado.PrimeraEntrega)
                {
                    frases.Add($"Se recoge en {tienda}: estará listo entero el {Dia(resultado.PrimeraEntrega.Value, hoy)}.");
                }
                else if (resultado.PrimeraEntrega.HasValue)
                {
                    frases.Add($"Se recoge en {tienda}: la primera parte estará lista el {Dia(resultado.PrimeraEntrega.Value, hoy)}; " +
                        (resultado.EntregaCompleta.HasValue
                            ? $"todo, el {Dia(resultado.EntregaCompleta.Value, hoy)} ({resultado.Entregas.Count} partes)."
                            : "todo, sin fecha."));
                }
                else
                {
                    frases.Add($"Se recoge en {tienda}: todavía no hay fecha para recogerlo.");
                }
            }
            else
            {
                string destino = porNuestraRuta ? "por nuestra ruta" : "a la agencia";
                if (resultado.PrimeraEntrega.HasValue && resultado.EntregaCompleta == resultado.PrimeraEntrega)
                {
                    frases.Add($"Sale entero {destino} el {Dia(resultado.PrimeraEntrega.Value, hoy)}.");
                }
                else if (resultado.PrimeraEntrega.HasValue)
                {
                    frases.Add($"Primera entrega {destino} el {Dia(resultado.PrimeraEntrega.Value, hoy)}; " +
                        (resultado.EntregaCompleta.HasValue
                            ? $"entrega completa el {Dia(resultado.EntregaCompleta.Value, hoy)} ({resultado.Entregas.Count} entregas)."
                            : "la entrega completa no tiene fecha."));
                }
                else
                {
                    frases.Add(porNuestraRuta ? "Sin fecha de reparto por nuestra ruta." : "Sin fecha de entrega a la agencia.");
                }
            }
            if (entrada.DiaRutaInterna.HasValue)
            {
                frases.Add($"Por nuestra ruta, su código postal se reparte {CalendarioRutasDia.NombrePlural(entrada.DiaRutaInterna.Value)} " +
                    "(si es festivo, el siguiente laborable) y se prepara ese mismo día.");
            }
            else if (porNuestraRuta)
            {
                frases.Add("Por nuestra ruta se entrega el mismo día en que sale el picking (si ese día no hay reparto propio, el siguiente que lo haya).");
            }

            frases.Add($"Modo «{Constantes.Pedidos.ModosServicio.Nombre(entrada.ModoServicio)}»: {ExplicacionModo(entrada.ModoServicio)}");

            DateTime primerPicking = GestorPedidosVenta.FechaEntregaAjustada(hoy, entrada.Ruta, Constantes.Almacenes.ALGETE, entrada.Ahora,
                entrada.HoraCorte, esFestivo, entrada.DiaRutaInterna);
            List<Lote> porSalir = lotes.Where(l => !l.YaEnPicking).ToList();
            DateTime? primeraElegible = porSalir.Any() ? porSalir.Min(l => l.Elegible) : (DateTime?)null;
            if (primeraElegible.HasValue && primeraElegible.Value > primerPicking)
            {
                frases.Add($"Tiene fecha de entrega el {Dia(primeraElegible.Value, hoy)}: no entra en el picking hasta ese día.");
            }
            else if (primeraElegible.HasValue && primerPicking > hoy && entrada.DiaRutaInterna.HasValue)
            {
                // NestoAPI#764: hoy le tocaba pero ya pasó el corte de nuestra ruta → su próximo día; otro día → su próximo día
                bool hoyLeToca = CalendarioRutasDia.EsDiaDeReparto(entrada.DiaRutaInterna.Value, hoy, SinRepartoPropio);
                frases.Add(hoyLeToca
                    ? $"Pasada la hora de corte de nuestra ruta ({CalendarioRutasDia.HORA_CORTE:hh\\:mm}), ya no sale hoy: el próximo reparto es el {Dia(primerPicking, hoy)}."
                    : $"El próximo reparto de nuestra ruta es el {Dia(primerPicking, hoy)}.");
            }
            else if (primeraElegible.HasValue && primerPicking > hoy)
            {
                frases.Add(entrada.Ahora.TimeOfDay >= entrada.HoraCorte && EsLaborable(hoy)
                    ? $"Pasada la hora de corte ({entrada.HoraCorte:hh\\:mm}), el primer picking es el {Dia(primerPicking, hoy)}."
                    : $"El primer picking es el {Dia(primerPicking, hoy)}.");
            }
            if (primeraElegible.HasValue && porSalir.Any(l => l.Elegible > primeraElegible.Value))
            {
                frases.Add("Alguna línea tiene una fecha de entrega posterior: no entra en el picking hasta ese día.");
            }
            if (lotes.Any(l => l.YaEnPicking))
            {
                frases.Add("Lo que ya tiene picking sale hoy.");
            }
            if (lotes.Any(l => l.Origen == ORIGEN_ALGETE))
            {
                frases.Add("Lo que hay en Algete está listo.");
            }
            // Una frase por producto, origen y día (dos líneas del mismo producto no repiten frase).
            var grupos = lotes.Where(l => l.Origen != ORIGEN_ALGETE && l.Origen != ORIGEN_PICKING)
                .GroupBy(l => new
                {
                    l.Origen, l.Producto, l.Tienda, l.Kit, l.Disponible, l.FechaProveedor, l.LlegadaSupuesta, l.MotivoSinFecha, l.PedidoProveedor,
                    l.ConSeguimientoAgencia, l.AgenciaSeguimiento, l.FechaOrientativa, l.PedidoProveedorOrientativo, l.FechaPrevistaOrientativa,
                    l.ComponenteQueFalta, l.NombreComponente, l.OrigenComponente, l.LlegaAAlgete, l.TraspasoEnCamino, l.TiendaEnCamino,
                    l.TraspasoHaciaTienda, l.LlegaATienda
                })
                .Select(g => new
                {
                    g.Key.Origen, g.Key.Producto, g.Key.Tienda, g.Key.Kit, g.Key.Disponible, g.Key.FechaProveedor, g.Key.LlegadaSupuesta, g.Key.MotivoSinFecha,
                    Unidades = g.Sum(l => l.Unidades),
                    // NestoAPI#853: la partida tal como la ve el desglose, para los textos de certeza (la misma pieza que el correo)
                    Partida = new PartidaFechaEntregaAgenciaDTO
                    {
                        Origen = g.Key.Origen,
                        Unidades = g.Sum(l => l.Unidades),
                        PuedeSalirEl = g.Key.Disponible,
                        FechaPrevistaProveedor = g.Key.FechaProveedor,
                        LlegadaSupuesta = g.Key.LlegadaSupuesta,
                        PedidoProveedor = g.Key.PedidoProveedor,
                        ConSeguimientoAgencia = g.Key.ConSeguimientoAgencia,
                        AgenciaSeguimiento = g.Key.AgenciaSeguimiento,
                        FechaOrientativa = g.Key.FechaOrientativa,
                        PedidoProveedorOrientativo = g.Key.PedidoProveedorOrientativo,
                        FechaPrevistaProveedorOrientativo = g.Key.FechaPrevistaOrientativa,
                        Producto = g.Key.Producto,
                        MotivoSinFecha = g.Key.MotivoSinFecha,
                        Tienda = g.Key.Tienda,
                        LlegaAAlgete = g.Key.LlegaAAlgete,
                        ComponenteQueFalta = g.Key.ComponenteQueFalta,
                        NombreComponente = g.Key.NombreComponente,
                        OrigenComponente = g.Key.OrigenComponente,
                        TraspasoEnCamino = g.Key.TraspasoEnCamino,
                        TiendaEnCamino = g.Key.TiendaEnCamino,
                        TraspasoHaciaTienda = g.Key.TraspasoHaciaTienda,
                        LlegaATienda = g.Key.LlegaATienda
                    }
                })
                .ToList();
            string DiaHoy(DateTime d) => Dia(d, hoy);
            string DiaCortoHoy(DateTime d) => DiaCorto(d, hoy);
            foreach (var g in grupos.Where(g => g.Disponible.HasValue))
            {
                string n = g.Unidades == 1 ? string.Empty : "n";
                string cuantas = $"{g.Unidades} {Unidades(g.Unidades)} de {g.Producto}";
                switch (g.Origen)
                {
                    case ORIGEN_KIT:
                        frases.Add($"{cuantas} desmontando el kit {g.Kit} en Algete: puede{n} salir el {Dia(g.Disponible.Value, hoy)}.");
                        break;
                    case ORIGEN_MONTAJE when string.IsNullOrWhiteSpace(g.Partida.ComponenteQueFalta):
                        // NestoAPI#606 (packs montables): almacén lo monta con el informe de kits de antes del picking
                        frases.Add($"{cuantas} se monta{n} en Algete con sus componentes: puede{n} salir el {Dia(g.Disponible.Value, hoy)}.");
                        break;
                    case ORIGEN_MONTAJE:
                        string calificativo = TextosCertezaFechaEntrega.Calificativo(g.Partida);
                        frases.Add($"{cuantas} se monta{n} en Algete cuando llegue {MontajeKits.Componente(g.Partida)}, que " +
                            $"{MontajeKits.LlegadaComponente(g.Partida, DiaCortoHoy)}: puede{n} salir el {Dia(g.Disponible.Value, hoy)}" +
                            (calificativo == null ? "." : $" ({calificativo})."));
                        break;
                    case ORIGEN_TIENDA when g.Partida.VaHaciaTienda:
                        // Incidencia 1688 (pedido 933092): va camino de la tienda y tiene que volver a Algete
                        frases.Add($"{cuantas} {TextosCertezaFechaEntrega.HaciaTienda(g.Partida, g.Unidades != 1)}: puede{n} salir el {Dia(g.Disponible.Value, hoy)} " +
                            $"({TextosCertezaFechaEntrega.Calificativo(g.Partida)}).");
                        break;
                    case ORIGEN_TIENDA:
                        frases.Add($"{cuantas} en {NombreAlmacen(g.Tienda)}: llega{n} con la reposición y puede{n} salir el {Dia(g.Disponible.Value, hoy)} " +
                            $"({TextosCertezaFechaEntrega.Calificativo(g.Partida)}).");
                        break;
                    case ORIGEN_EN_CAMINO:
                        frases.Add($"{cuantas} ya viene{n} de camino {DeCamino(g.Partida)}: puede{n} salir el {Dia(g.Disponible.Value, hoy)} " +
                            $"({TextosCertezaFechaEntrega.Calificativo(g.Partida)}).");
                        break;
                    case ORIGEN_PROVEEDOR when g.LlegadaSupuesta.HasValue:
                        frases.Add($"{cuantas} del proveedor: la fecha prevista del proveedor ({DiaCorto(g.FechaProveedor.Value, hoy)}) " +
                            $"ya pasó y no ha llegado; suponemos que llega{n} el {Dia(g.LlegadaSupuesta.Value, hoy)} y puede{n} salir el {Dia(g.Disponible.Value, hoy)}, " +
                            "pero puede retrasarse.");
                        break;
                    case ORIGEN_PROVEEDOR when g.Partida.ConSeguimientoAgencia:
                        // NestoAPI#853: con seguimiento de la agencia, fecha prácticamente segura
                        frases.Add($"{cuantas} {DelPedido(g.Partida)}, {TextosCertezaFechaEntrega.LlegadaProveedor(g.Partida, DiaCortoHoy)} " +
                            $"({TextosCertezaFechaEntrega.Calificativo(g.Partida)}): puede{n} salir el {Dia(g.Disponible.Value, hoy)}.");
                        break;
                    case ORIGEN_PROVEEDOR:
                        frases.Add($"{cuantas} {DelPedido(g.Partida)} (prevista el {DiaCorto(g.FechaProveedor.Value, hoy)}; " +
                            $"{TextosCertezaFechaEntrega.Calificativo(g.Partida)}): puede{n} salir el {Dia(g.Disponible.Value, hoy)}.");
                        break;
                }
            }
            foreach (var g in grupos.Where(g => !g.Disponible.HasValue))
            {
                // NestoAPI#853: sin fecha, pero con una estimación orientativa (no cambia ninguna fecha del pedido)
                string orientativa = TextosCertezaFechaEntrega.SinFechaOrientativa(g.Partida, DiaHoy);
                frases.Add(orientativa == null
                    ? $"{g.Unidades} {Unidades(g.Unidades)} de {g.Producto} sin fecha: {g.MotivoSinFecha}."
                    : $"{g.Unidades} {Unidades(g.Unidades)} de {g.Producto} sin fecha todavía: {orientativa}.");
            }
            if (esperoTiendas)
            {
                frases.Add("Espera a que llegue lo de las tiendas antes de salir.");
            }
            if (esperoRegalos)
            {
                frases.Add("Lo que falta son solo regalos: no se sirve a medias, se espera a tenerlo todo.");
            }
            if (diasCerrados.Any())
            {
                string dias = string.Join(", ", diasCerrados.Distinct().Select(d => Dia(d, hoy)));
                frases.Add($"El cliente cierra el {dias}: ese picking no lo saca.");
            }
            if (todoANota)
            {
                frases.Add("Se factura todo ahora y, como falta algo y el pedido va todo junto, lo pendiente pasa entero a una nota de entrega que nace sin fecha (la pone almacén).");
            }
            else if (fueANota)
            {
                frases.Add("Se factura todo ahora: lo que no sale en la primera entrega pasa a una nota de entrega que nace sin fecha (la pone almacén).");
            }
            frases.AddRange(avisos);
            return string.Join(" ", frases);
        }

        private static string ExplicacionModo(byte modo)
        {
            switch (modo)
            {
                case Constantes.Pedidos.ModosServicio.TODO_JUNTO:
                    return "sale cuando esté todo.";
                case Constantes.Pedidos.ModosServicio.SEGUN_VAYA_ENTRANDO:
                    return "sale lo que hay y el resto en cuanto llegue.";
                case Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS:
                    return "espera a la reposición de las tiendas y luego sale lo que haya.";
                case Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ:
                    return "sale lo que hay y el resto en una sola entrega más.";
                default:
                    return "modo desconocido.";
            }
        }

        private static string Unidades(int n) => n == 1 ? "ud." : "uds.";

        /// <summary>«del pedido a proveedor 220513» o, sin número, «del proveedor».</summary>
        private static string DelPedido(PartidaFechaEntregaAgenciaDTO p) =>
            p.PedidoProveedor.HasValue ? $"del pedido a proveedor {p.PedidoProveedor.Value}" : "del proveedor";

        /// <summary>
        /// Promesa en riesgo (pedido 930942): de dónde viene lo que está de camino: «en la reposición 81463 de Alcobendas», «en la reposición
        /// 81463» (sin tienda), «desde Alcobendas» (sin número) o «desde una tienda» (sin dato).
        /// </summary>
        internal static string DeCamino(PartidaFechaEntregaAgenciaDTO p)
        {
            string tienda = string.IsNullOrWhiteSpace(p?.TiendaEnCamino) ? null : NombreAlmacen(p.TiendaEnCamino);
            if (p?.TraspasoEnCamino != null)
            {
                return tienda == null ? $"en la reposición {p.TraspasoEnCamino.Value}" : $"en la reposición {p.TraspasoEnCamino.Value} de {tienda}";
            }
            return tienda == null ? "desde una tienda" : $"desde {tienda}";
        }

        internal static string NombreAlmacen(string codigo)
        {
            switch (codigo?.Trim().ToUpperInvariant())
            {
                case Constantes.Almacenes.REINA: return "Reina";
                case Constantes.Almacenes.ALCOBENDAS: return "Alcobendas";
                case Constantes.Almacenes.ALGETE: return "Algete";
                default: return codigo?.Trim();
            }
        }

        /// <summary>«miércoles 28/10»; con el año si no es el de <paramref name="hoy"/> (NestoAPI#708: «miércoles 27/10/2027»,
        /// que sin año parecía de este año).</summary>
        internal static string Dia(DateTime dia, DateTime hoy) => dia.ToString(dia.Year == hoy.Year ? "dddd dd/MM" : "dddd dd/MM/yyyy", castellano);

        /// <summary>«28/10»; con el año si no es el de <paramref name="hoy"/> (NestoAPI#708).</summary>
        internal static string DiaCorto(DateTime dia, DateTime hoy) => dia.ToString(dia.Year == hoy.Year ? "dd/MM" : "dd/MM/yyyy", castellano);

        private bool EsLaborable(DateTime dia) => GestorFestivos.EsLaborable(dia, Constantes.Almacenes.ALGETE, esFestivo);

        /// <summary>
        /// ¿Lo reparte nuestra ruta? Con día de reparto (NestoAPI#764) o con una ruta propia (AT/16, <see cref="Models.Facturas.RutasPropiasConfiguradas"/>),
        /// el mismo criterio que el picking (<see cref="GestorDiasEnServir.RetirarPedidosDeClientesCerrados(List{PedidoPicking}, DateTime, DateTime, DateTime?, bool)"/>).
        /// </summary>
        internal static bool PorNuestraRuta(EntradaFechaEntregaAgencia entrada) =>
            entrada.DiaRutaInterna.HasValue || GestorDiasEnServir.EsRutaPropia(entrada.Ruta);

        /// <summary>NestoAPI#841: ¿ese día no sale nuestra ruta? No laborable en Algete o día sin reparto propio.</summary>
        private bool SinRepartoPropio(DateTime dia) => !EsLaborable(dia) || GestorFestivos.EsFestivoRepartoPropio(dia, esFestivo);

        /// <summary>
        /// Pedido 932041 (03/12/26): el día en que puede salir lo que viene de camino en esa reposición (<see cref="ReglaReposicionDeCamino"/>):
        /// la hora de llegada es la del primer viaje de su ruta (tienda → Algete, misma empresa) que el calendario tenga ese día, con las
        /// excepciones por fecha (#867) y los días sin furgoneta (#841) de <see cref="CalculadoraFechaReposicion.CortesQueLleganElDia"/>.
        /// </summary>
        private DateTime SaleDeCamino(ReposicionEnCaminoAlgete reposicion, EntradaFechaEntregaAgencia entrada)
        {
            string tienda = reposicion.Tienda?.Trim().ToUpperInvariant();
            string empresa = string.IsNullOrWhiteSpace(entrada.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : entrada.Empresa.Trim();
            TimeSpan? HoraLlegada(DateTime dia)
            {
                if (string.IsNullOrEmpty(tienda))
                {
                    return null;
                }
                List<CorteReposicion> viajes = calculadoraReposicion.CortesQueLleganElDia(entrada.Calendario, dia)
                    .Where(c => c.Origen == tienda && c.Destino == Constantes.Almacenes.ALGETE && c.Empresa == empresa)
                    .ToList();
                if (!viajes.Any())
                {
                    return null;
                }
                TimeSpan calendario = viajes.Min(c => c.Llegada).TimeOfDay;
                // Carlos (03/12/26): la hora aprendida (b), la de las cajas que se leen un día posterior al de su preparación
                return entrada.HorasLlegada?.DiaPosterior(tienda, Constantes.Almacenes.ALGETE, calendario) ?? calendario;
            }
            return ReglaReposicionDeCamino.SaleEl(entrada.Ahora, reposicion.Terminada, HoraLlegada, entrada.HoraCorte, EsLaborable,
                reposicion.Puntual ? HoraPuntual(tienda, empresa, entrada) : null);
        }

        /// <summary>
        /// Sugerencia 1760: las horas de llegada de la ruta de una puntual para un día sin viaje en el calendario. Ese día no hay fila: la
        /// hora del calendario es la MÁS TARDÍA de las filas activas de su ruta (tienda → Algete, misma empresa; la prudente: adelantar
        /// una promesa es lo arriesgado), y sobre ella la aprendida (a) y (b) con sus límites de siempre. Sin filas de esa ruta, null.
        /// Sin consultas: el calendario y las horas aprendidas ya están en la entrada.
        /// </summary>
        internal static ReglaReposicionDeCamino.HoraPuntual HoraPuntual(string tienda, string empresa, EntradaFechaEntregaAgencia entrada)
        {
            if (string.IsNullOrEmpty(tienda))
            {
                return null;
            }
            List<TimeSpan> horas = (entrada.Calendario ?? Enumerable.Empty<ReposicionCalendario>())
                .Where(f => f != null && f.Activo
                    && string.Equals(f.AlmacenOrigen?.Trim(), tienda, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(f.AlmacenDestino?.Trim(), Constantes.Almacenes.ALGETE, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(string.IsNullOrWhiteSpace(f.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : f.Empresa.Trim(), empresa, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.HoraLlegadaHabitual)
                .ToList();
            if (!horas.Any())
            {
                return null;
            }
            TimeSpan calendario = horas.Max();
            return new ReglaReposicionDeCamino.HoraPuntual
            {
                MismoDia = entrada.HorasLlegada?.MismoDia(tienda, Constantes.Almacenes.ALGETE, calendario) ?? calendario,
                DiaPosterior = entrada.HorasLlegada?.DiaPosterior(tienda, Constantes.Almacenes.ALGETE, calendario) ?? calendario
            };
        }

        /// <summary>
        /// Incidencia 1688: por qué no tiene fecha lo que cuenta en el disponible de las sedes (PendienteReposicion) pero no viene a Algete ni va
        /// a una tienda en ninguna reposición conocida (un traspaso a otro almacén, o datos que no cuadran). No se inventa una fecha.
        /// </summary>
        public const string MOTIVO_TRASPASO_SIN_SITUAR = "está en un traspaso entre almacenes que no sabemos situar";

        /// <summary>
        /// Incidencia 1688 (pedido 933092): cuándo llega a la tienda lo que va de camino hacia ella: el primer viaje de su ruta (origen → tienda,
        /// misma empresa; con las horas aprendidas, las excepciones #867 y los días sin furgoneta #841) que llega DESPUÉS de terminarse la
        /// reposición; nunca antes de ahora (si ya debería haber llegado y no se ha recibido, puede llegar en cualquier momento). Sin terminación,
        /// sin origen o sin viaje en 14 días: ahora (lo más pronto posible; la vuelta a Algete sigue siendo la del calendario de la tienda).
        /// </summary>
        private DateTime LlegadaATienda(ReposicionHaciaTienda reposicion, EntradaFechaEntregaAgencia entrada)
        {
            DateTime ahora = entrada.Ahora;
            string origen = reposicion.Origen?.Trim().ToUpperInvariant();
            string tienda = reposicion.Tienda?.Trim().ToUpperInvariant();
            if (!reposicion.Terminada.HasValue || string.IsNullOrEmpty(origen) || string.IsNullOrEmpty(tienda))
            {
                return ahora;
            }
            string empresa = string.IsNullOrWhiteSpace(entrada.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : entrada.Empresa.Trim();
            DateTime terminada = reposicion.Terminada.Value;
            IEnumerable<ReposicionCalendario> calendario = CalendarioConHorasAprendidas(entrada);
            for (int i = 0; i <= DIAS_BUSQUEDA_LLEGADA_TIENDA; i++)
            {
                DateTime dia = terminada.Date.AddDays(i);
                List<DateTime> viajes = calculadoraReposicion.CortesQueLleganElDia(calendario, dia)
                    .Where(c => c.Origen == origen && c.Destino == tienda && c.Empresa == empresa && c.Llegada > terminada)
                    .Select(c => c.Llegada)
                    .ToList();
                if (viajes.Any())
                {
                    DateTime llegada = viajes.Min();
                    return llegada > ahora ? llegada : ahora;
                }
            }
            return ahora;
        }

        private const int DIAS_BUSQUEDA_LLEGADA_TIENDA = 14;

        /// <summary>Carlos (03/12/26): el calendario con las horas aprendidas (<see cref="HorasLlegadaReposiciones.Aplicar"/>); sin ellas, el de siempre.</summary>
        private static IEnumerable<ReposicionCalendario> CalendarioConHorasAprendidas(EntradaFechaEntregaAgencia entrada)
        {
            return entrada.HorasLlegada != null ? entrada.HorasLlegada.Aplicar(entrada.Calendario) : entrada.Calendario;
        }

        /// <summary>El primer laborable de Algete POSTERIOR a <paramref name="dia"/>: lo que se recibe un día sale en el picking del siguiente.</summary>
        private DateTime SiguienteLaborable(DateTime dia) => GestorFestivos.PrimerLaborableDesde(dia.Date.AddDays(1), Constantes.Almacenes.ALGETE, esFestivo);

        /// <summary>
        /// NestoAPI#627: el día en que cuenta que llega a Algete lo de un pedido a proveedor con esa fecha prevista: ella misma si
        /// es laborable; si no (sábado, domingo o festivo), el siguiente laborable.
        /// </summary>
        private DateTime RecepcionPrevistaEfectiva(DateTime prevista) => GestorFestivos.PrimerLaborableDesde(prevista, Constantes.Almacenes.ALGETE, esFestivo);

        private const string ORIGEN_PICKING = PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING;
        private const string ORIGEN_ALGETE = PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE;
        private const string ORIGEN_KIT = PartidaFechaEntregaAgenciaDTO.ORIGEN_KIT;
        private const string ORIGEN_MONTAJE = PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE;
        private const string ORIGEN_TIENDA = PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA;
        private const string ORIGEN_EN_CAMINO = PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO;
        private const string ORIGEN_PROVEEDOR = PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR;
        private const string ORIGEN_SIN_STOCK = PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK;

        /// <summary>Unidades de una línea que llegan a Algete el mismo día.</summary>
        private class Lote
        {
            public string Producto { get; set; }
            public int Unidades { get; set; }
            /// <summary>Primer día en que la línea entra en el picking (hora de corte, ruta, fecha de entrega).</summary>
            public DateTime Elegible { get; set; }
            /// <summary>Día de picking a partir del cual las unidades están en Algete. Null = sin fecha.</summary>
            public DateTime? Disponible { get; set; }
            public string Origen { get; set; }
            public string Tienda { get; set; }
            /// <summary>Solo <see cref="ORIGEN_KIT"/>: el kit que se desmonta.</summary>
            public string Kit { get; set; }
            public bool DeTienda { get; set; }
            public bool EsRegalo { get; set; }
            public bool YaEnPicking { get; set; }
            public DateTime? FechaProveedor { get; set; }
            /// <summary>Solo si la fecha prevista del proveedor está vencida: el día que se supone que llega.</summary>
            public DateTime? LlegadaSupuesta { get; set; }
            public int? PedidoProveedor { get; set; }
            /// <summary>Solo de una tienda: día y hora a la que suele llegar a Algete su próxima reposición.</summary>
            public DateTime? LlegaAAlgete { get; set; }
            /// <summary>Solo <see cref="ORIGEN_EN_CAMINO"/> (pedido 930942): la reposición en la que viene y la tienda de la que salió.</summary>
            public int? TraspasoEnCamino { get; set; }
            public string TiendaEnCamino { get; set; }
            /// <summary>Incidencia 1688: solo <see cref="ORIGEN_TIENDA"/> de lo que va de camino A la tienda: su reposición y cuándo llega a la tienda.</summary>
            public int? TraspasoHaciaTienda { get; set; }
            public DateTime? LlegaATienda { get; set; }
            public string MotivoSinFecha { get; set; }
            /// <summary>NestoAPI#853: solo del proveedor: su pedido tiene seguimiento de la agencia vigente.</summary>
            public bool ConSeguimientoAgencia { get; set; }
            public string AgenciaSeguimiento { get; set; }
            /// <summary>NestoAPI#853: solo sin fecha: cuándo estimamos que podría salir (no entra en ninguna fecha del cálculo).</summary>
            public DateTime? FechaOrientativa { get; set; }
            public int? PedidoProveedorOrientativo { get; set; }
            public DateTime? FechaPrevistaOrientativa { get; set; }
            /// <summary>NestoAPI#606 (packs montables): el componente del que depende la fecha del pack, su nombre y su origen.</summary>
            public string ComponenteQueFalta { get; set; }
            public string NombreComponente { get; set; }
            public string OrigenComponente { get; set; }
            /// <summary>NestoAPI#606 (packs montables): los lotes de los componentes que faltan (no son del pedido: solo explican la fecha).</summary>
            public List<Lote> LotesComponentes { get; set; } = new List<Lote>();
            public bool Enviado { get; set; }
            /// <summary>Facturado «todo ahora» y pasado a la nota de entrega sin fecha.</summary>
            public bool ANota { get; set; }
            public bool Pendiente => !Enviado && !ANota;
        }
    }
}
