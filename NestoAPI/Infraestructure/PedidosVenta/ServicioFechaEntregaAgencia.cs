using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>NestoAPI#606: lo que hace falta de un pedido grabado para calcular su fecha de entrega a la agencia.</summary>
    public class PedidoFechaEntregaAgencia
    {
        public string Empresa { get; set; }
        public int Numero { get; set; }
        public string Ruta { get; set; }
        public byte? ModoServicio { get; set; }
        public bool ServirJunto { get; set; }
        public byte? ModoFacturacion { get; set; }
        public bool MantenerJunto { get; set; }
        public string DiasEnServir { get; set; }
        /// <summary>NestoAPI#764: el código postal de entrega (el del contacto del pedido), para el día de reparto de nuestra ruta.</summary>
        public string CodigoPostal { get; set; }
        /// <summary>NestoAPI#799: el cliente y contacto del pedido, por si el contacto tiene excepción de día de reparto.</summary>
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>Alguna línea ya en albarán o factura.</summary>
        public bool TieneLineasServidas { get; set; }
        /// <summary>Las líneas de producto pendientes (-1 y 1), en el orden del picking.</summary>
        public List<LineaPedidoFechaEntregaAgencia> Lineas { get; set; } = new List<LineaPedidoFechaEntregaAgencia>();
    }

    /// <summary>NestoAPI#606: acceso a datos de <see cref="ServicioFechaEntregaAgencia"/> (sustituible en los tests).</summary>
    public interface IRepositorioFechaEntregaAgencia
    {
        /// <summary>Null si el pedido no existe.</summary>
        Task<PedidoFechaEntregaAgencia> LeerPedido(string empresa, int numero);
        Task<string> LeerDiasEnServir(string empresa, string cliente, string contacto);
        /// <summary>NestoAPI#764: el código postal del contacto (el principal o el primero si no está), o null.</summary>
        Task<string> LeerCodigoPostal(string empresa, string cliente, string contacto);
        /// <summary>Stock de los productos, con los pendientes SIN las líneas de <paramref name="pedidoExcluir"/>.</summary>
        DatosSombraModoServicio LeerStock(string empresa, int? pedidoExcluir, IEnumerable<string> productos);
        Task<List<ReposicionCalendario>> LeerCalendario(string empresa);
        TimeSpan LeerHoraCorte(string empresa);
        /// <summary>Null si no hay, o si la columna aún no existe.</summary>
        Task<DateTime?> LeerPrometida(string empresa, int numero);
        /// <summary>Solo si estaba a NULL (se escribe una vez). True si la ha escrito.</summary>
        Task<bool> GuardarPrometida(string empresa, int numero, DateTime fecha);
        /// <summary>Sugerencia 832: la sustituye tenga lo que tenga. True si ha escrito.</summary>
        Task<bool> ReemplazarPrometida(string empresa, int numero, DateTime fecha);
    }

    public interface IServicioFechaEntregaAgencia
    {
        /// <summary>La del pedido grabado (detalle del pedido), con la prometida. Null si el pedido no existe.</summary>
        Task<FechaEntregaAgenciaDTO> CalcularPedido(string empresa, int numero);
        /// <summary>La de la plantilla, sin pedido creado (o modificándolo: sus líneas no cuentan como pendientes de otros).</summary>
        Task<FechaEntregaAgenciaDTO> CalcularPlantilla(PedidoVentaDTO pedido);
        /// <summary>Al crear el pedido: calcula y guarda la prometida. NUNCA lanza (crear el pedido no puede fallar por esto).</summary>
        Task<DateTime?> GuardarPrometidaAlCrear(string empresa, int numero);
        /// <summary>
        /// NestoAPI#606 (correo del pedido, 09/10): lo mismo que <see cref="GuardarPrometidaAlCrear"/>, pero devuelve el cálculo
        /// entero (fecha, desglose y, si se ha podido guardar, la prometida) para enseñarlo en el correo del alta. Si el cálculo
        /// falla devuelve null; si solo falla al guardar, el cálculo sin prometida. NUNCA lanza.
        /// </summary>
        Task<FechaEntregaAgenciaDTO> CalcularYGuardarPrometidaAlCrear(string empresa, int numero);
        /// <summary>
        /// NestoAPI#606 (correo del pedido, 09/10): <see cref="CalcularPedido"/> para el correo de la modificación (con la
        /// prometida de la columna). Null si falla (a ELMAH, como mucho una vez cada media hora). NUNCA lanza.
        /// </summary>
        Task<FechaEntregaAgenciaDTO> CalcularPedidoParaCorreo(string empresa, int numero);
        /// <summary>
        /// Sugerencia 832 (Lidia, 28/10/26; OK de Carlos): el usuario ha ADELANTADO la fecha de entrega de un pedido sin picking.
        /// Se recalcula y, si la nueva fecha de entrega a la agencia es anterior a la prometida (o no había), la prometida pasa a
        /// ser la nueva. Devuelve el cálculo (con la prometida que queda) para el correo; null si falla. NUNCA lanza.
        /// </summary>
        Task<FechaEntregaAgenciaDTO> AdelantarPrometida(string empresa, int numero);
    }

    /// <summary>
    /// NestoAPI#606: orquesta <see cref="RepartidorStockFechaEntregaAgencia"/> y <see cref="CalculadoraFechaEntregaAgencia"/>
    /// con los datos de la BD (pedido, stock, calendario de reposiciones, hora de corte y días que cierra el cliente).
    /// </summary>
    public class ServicioFechaEntregaAgencia : IServicioFechaEntregaAgencia
    {
        private readonly IRepositorioFechaEntregaAgencia repositorio;
        private readonly Func<DateTime> reloj;
        private readonly Func<DateTime, string, bool> esFestivo;
        private readonly Action<Exception> registrar;
        private readonly IAvisadorProveedorVencido avisadorProveedorVencido;
        private readonly Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPedidoGrabado;
        /// <summary>NestoAPI#730: el reparto del stock de Algete por antigüedad, el MISMO del picking.</summary>
        private readonly IRepartoStockPorAntiguedad repartoStock;

        /// <summary>NestoAPI#853: lo que se lee para la certeza (seguimiento de la agencia, plazos). Null = sin certeza (los tests de siempre).</summary>
        private readonly ILectorCertezaFechaEntrega lectorCerteza;

        /// <summary>Sugerencia 1340: lo pendiente del cliente para el modo 6. Null = sin modo 6 (los tests de siempre).</summary>
        private readonly IRepositorioJuntoConPendiente juntoConPendiente;

        /// <summary>
        /// Carlos (03/12/26): las horas de llegada aprendidas de las reposiciones (<see cref="HorasLlegadaReposiciones.PorDefecto"/>), una vez por
        /// cálculo. Null = las del calendario (los tests de siempre).
        /// </summary>
        private readonly Func<DateTime, HorasLlegadaReposiciones> horasLlegada;

        /// <summary>
        /// Incidencia 1750 (corte 1): el interruptor de la adjudicación por antigüedad (<see cref="InterruptorAdjudicacionPorAntiguedad"/>). Null =
        /// Apagado (los tests de siempre).
        /// </summary>
        private readonly Func<ModoAdjudicacionPorAntiguedad> modoAdjudicacion;

        /// <summary>Incidencia 1750: dónde se apunta la diferencia (Hangfire, <see cref="SombraAdjudicacionJobs.Encolar"/>). Null = en ningún sitio.</summary>
        private readonly Action<FilaSombraAdjudicacionDTO> apuntarSombraAdjudicacion;

        public ServicioFechaEntregaAgencia(NVEntities db)
            : this(new RepositorioFechaEntregaAgencia(db), () => DateTime.Now, GestorFestivos.EsFestivo,
                  ex => ElmahHelper.Log(ex), new AvisadorProveedorVencido(), lectorCerteza: LectorCertezaPorDefecto(),
                  juntoConPendiente: new RepositorioJuntoConPendiente(), horasLlegada: HorasLlegadaReposiciones.PorDefecto,
                  modoAdjudicacion: InterruptorAdjudicacionPorAntiguedad.Modo, apuntarSombraAdjudicacion: SombraAdjudicacionJobs.Encolar)
        {
        }

        /// <summary>NestoAPI#853: el lector de la BD; si no se puede crear (sin cadena de conexión), sin certeza.</summary>
        internal static ILectorCertezaFechaEntrega LectorCertezaPorDefecto()
        {
            try
            {
                return new LectorCertezaFechaEntregaSql();
            }
            catch
            {
                return null;
            }
        }

        internal ServicioFechaEntregaAgencia(IRepositorioFechaEntregaAgencia repositorio, Func<DateTime> reloj,
            Func<DateTime, string, bool> esFestivo, Action<Exception> registrar, IAvisadorProveedorVencido avisadorProveedorVencido = null,
            Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPedidoGrabado = null,
            IRepartoStockPorAntiguedad repartoStock = null, ILectorCertezaFechaEntrega lectorCerteza = null,
            IRepositorioJuntoConPendiente juntoConPendiente = null, Func<DateTime, HorasLlegadaReposiciones> horasLlegada = null,
            Func<ModoAdjudicacionPorAntiguedad> modoAdjudicacion = null, Action<FilaSombraAdjudicacionDTO> apuntarSombraAdjudicacion = null)
        {
            this.modoAdjudicacion = modoAdjudicacion;
            this.apuntarSombraAdjudicacion = apuntarSombraAdjudicacion;
            this.horasLlegada = horasLlegada;
            this.lectorCerteza = lectorCerteza;
            this.juntoConPendiente = juntoConPendiente;
            this.anotarPedidoGrabado = anotarPedidoGrabado ?? EventosPromesaRiesgo.Anotar;
            this.repartoStock = repartoStock ?? RepartoStockPorAntiguedad.PorDefecto();
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.reloj = reloj ?? (() => DateTime.Now);
            this.esFestivo = esFestivo ?? GestorFestivos.EsFestivo;
            this.registrar = registrar ?? (_ => { });
            this.avisadorProveedorVencido = avisadorProveedorVencido;
        }

        public async Task<FechaEntregaAgenciaDTO> CalcularPedido(string empresa, int numero)
        {
            return (await CalcularPedidoConLineas(empresa, numero).ConfigureAwait(false)).dto;
        }

        private async Task<(FechaEntregaAgenciaDTO dto, PedidoFechaEntregaAgencia pedido)> CalcularPedidoConLineas(string empresa, int numero,
            bool juntarConLoPendiente = true)
        {
            string empresaLimpia = Empresa(empresa);
            PedidoFechaEntregaAgencia pedido = await repositorio.LeerPedido(empresaLimpia, numero).ConfigureAwait(false);
            if (pedido == null)
            {
                return (null, null);
            }
            byte modoServicio = Constantes.Pedidos.ModosServicio.Efectivo(pedido.ModoServicio, pedido.ServirJunto);
            FechaEntregaAgenciaDTO dto = await Calcular(empresaLimpia, numero, pedido.Ruta,
                ModoParaElMotor(modoServicio),
                Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.ModoFacturacion, pedido.MantenerJunto),
                pedido.DiasEnServir, pedido.TieneLineasServidas, pedido.Lineas, $"el pedido {numero}", pedido.CodigoPostal,
                pedido.Cliente, pedido.Contacto).ConfigureAwait(false);
            if (juntarConLoPendiente && modoServicio == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE)
            {
                dto = await JuntarConLoPendiente(empresaLimpia, numero, pedido.Cliente, pedido.Contacto, dto).ConfigureAwait(false);
            }
            dto.FechaPrometida = await repositorio.LeerPrometida(empresaLimpia, numero).ConfigureAwait(false);
            return (dto, pedido);
        }

        /// <summary>Sugerencia 1340: el motor calcula el modo 6 como «Todo junto» (sale entero); lo de esperar se suma después.</summary>
        private static byte ModoParaElMotor(byte modoServicio)
            => modoServicio == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE ? Constantes.Pedidos.ModosServicio.TODO_JUNTO : modoServicio;

        /// <summary>
        /// Sugerencia 1340 (decisión 6): el pedido en modo 6 sale el día del peor entre él y lo pendiente con lo que se junta, cada uno con
        /// su propio cálculo (<see cref="ReglaFechaJuntoConPendiente"/>). Si falla la lectura, la del pedido como «Todo junto» (ELMAH con límite).
        /// </summary>
        private async Task<FechaEntregaAgenciaDTO> JuntarConLoPendiente(string empresa, int? numero, string cliente, string contacto,
            FechaEntregaAgenciaDTO propio)
        {
            if (juntoConPendiente == null || propio == null || string.IsNullOrWhiteSpace(cliente))
            {
                return propio;
            }
            List<PendienteDelCliente> conLoQueSeJunta;
            try
            {
                using (SinTransaccion())
                {
                    if (!juntoConPendiente.ModoAdmitido())
                    {
                        return propio;
                    }
                    List<PendienteDelCliente> leidos = juntoConPendiente.LeerPendientes(empresa,
                        new[] { new ClaveClienteContacto { Cliente = cliente.Trim(), Contacto = contacto?.Trim() } });
                    conLoQueSeJunta = ReglaJuntoConPendiente.ConLoQueSeJunta(leidos, empresa, numero ?? 0, cliente, contacto);
                }
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido leer lo pendiente del cliente {cliente?.Trim()}/{contacto?.Trim()} para la fecha del pedido en modo 6 " +
                    "(sale con la suya, como «Todo junto»)", ex);
                return propio;
            }
            var calculos = new List<CalculoPendienteDelCliente>();
            foreach (PendienteDelCliente pendiente in conLoQueSeJunta)
            {
                FechaEntregaAgenciaDTO calculo;
                try
                {
                    // Lo pendiente nunca está en modo 6 (la regla los deja fuera); aun así no se junta otra vez: nada de recursión.
                    calculo = (await CalcularPedidoConLineas(empresa, pendiente.Pedido, juntarConLoPendiente: false).ConfigureAwait(false)).dto;
                }
                catch (Exception ex)
                {
                    Registrar($"no se ha podido calcular la fecha de {ReglaJuntoConPendiente.Documento(pendiente)} para el pedido en modo 6", ex);
                    calculo = null;
                }
                calculos.Add(new CalculoPendienteDelCliente { Pendiente = pendiente, Calculo = calculo });
            }
            return ReglaFechaJuntoConPendiente.Combinar(propio, calculos);
        }

        public async Task<FechaEntregaAgenciaDTO> CalcularPlantilla(PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                throw new ArgumentNullException(nameof(pedido));
            }
            string empresa = Empresa(pedido.empresa);
            string diasEnServir = string.IsNullOrWhiteSpace(pedido.cliente)
                ? null
                : await repositorio.LeerDiasEnServir(empresa, pedido.cliente.Trim(), pedido.contacto?.Trim()).ConfigureAwait(false);
            List<LineaPedidoFechaEntregaAgencia> lineas = (pedido.Lineas ?? new List<LineaPedidoVentaDTO>())
                .Where(l => l != null && (l.tipoLinea == null || l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                    && l.estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .Select(l => new LineaPedidoFechaEntregaAgencia
                {
                    Producto = l.Producto,
                    Almacen = string.IsNullOrWhiteSpace(l.almacen) ? Constantes.Almacenes.ALGETE : l.almacen,
                    Cantidad = l.Cantidad - l.recoger,
                    BaseImponible = l.BaseImponible,
                    FechaEntrega = l.fechaEntrega > DateTime.MinValue ? l.fechaEntrega : (DateTime?)null,
                    YaEnPicking = l.picking > 0,
                    // NestoAPI#730: la línea ya grabada conserva su turno si no ha cambiado de cantidad (la nueva va al final)
                    Id = l.id > 0 ? l.id : (int?)null
                })
                .ToList();
            bool tieneLineasServidas = (pedido.Lineas ?? new List<LineaPedidoVentaDTO>())
                .Any(l => l != null && l.estado >= Constantes.EstadosLineaVenta.ALBARAN);
            // Como ModosServicio/ModosFacturacion.Normalizar al grabar: el modo informado manda; sin él, el bit.
            byte modoServicio = pedido.modoServicio.HasValue && Constantes.Pedidos.ModosServicio.EsElegible(pedido.modoServicio.Value)
                ? pedido.modoServicio.Value
                : Constantes.Pedidos.ModosServicio.Efectivo(null, pedido.servirJunto);
            byte modoFacturacion = pedido.modoFacturacion.HasValue && Constantes.Pedidos.ModosFacturacion.EsValido(pedido.modoFacturacion.Value)
                ? pedido.modoFacturacion.Value
                : Constantes.Pedidos.ModosFacturacion.Efectivo(null, pedido.mantenerJunto);
            // NestoAPI#764: el código postal solo hace falta si va por ruta interna (día de reparto)
            string codigoPostal = string.IsNullOrWhiteSpace(pedido.cliente) || !DiasRepartoCodigosPostales.PuedeTenerDia(pedido.ruta)
                ? null
                : await repositorio.LeerCodigoPostal(empresa, pedido.cliente.Trim(), pedido.contacto?.Trim()).ConfigureAwait(false);
            // Novedad 1745: con la casilla «Recoge en tienda» marcada se calcula con la ruta de recogida, como quedará al grabar
            string ruta = ReglaDestinoFechaEntrega.RutaParaCalcular(pedido.ruta, pedido.RecogeEnTiendaRecibido, pedido.Lineas);
            FechaEntregaAgenciaDTO dto = await Calcular(empresa, pedido.numero > 0 ? pedido.numero : (int?)null, ruta, ModoParaElMotor(modoServicio),
                modoFacturacion, diasEnServir, tieneLineasServidas, lineas, QuienEspera(pedido), codigoPostal, pedido.cliente?.Trim(), pedido.contacto?.Trim()).ConfigureAwait(false);
            // Sugerencia 1340: en modo 6, el día del peor entre el pedido y lo pendiente con lo que se junta
            return modoServicio == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE
                ? await JuntarConLoPendiente(empresa, pedido.numero > 0 ? pedido.numero : (int?)null, pedido.cliente, pedido.contacto, dto).ConfigureAwait(false)
                : dto;
        }

        public async Task<DateTime?> GuardarPrometidaAlCrear(string empresa, int numero)
        {
            (FechaEntregaAgenciaDTO dto, bool fallo) = await CalcularYGuardar(empresa, numero).ConfigureAwait(false);
            return fallo ? null : dto?.FechaEntregaAgencia;
        }

        public async Task<FechaEntregaAgenciaDTO> CalcularYGuardarPrometidaAlCrear(string empresa, int numero)
        {
            return (await CalcularYGuardar(empresa, numero).ConfigureAwait(false)).dto;
        }

        public async Task<FechaEntregaAgenciaDTO> AdelantarPrometida(string empresa, int numero)
        {
            FechaEntregaAgenciaDTO dto;
            try
            {
                PedidoFechaEntregaAgencia pedido;
                (dto, pedido) = await CalcularPedidoConLineas(empresa, numero).ConfigureAwait(false);
                AnotarPedidoGrabado(empresa, numero, pedido);
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido recalcular la fecha de entrega a la agencia prometida del pedido {numero} al adelantar la entrega", ex);
                return null;
            }
            DateTime? fecha = dto?.FechaEntregaAgencia;
            if (!fecha.HasValue || (dto.FechaPrometida.HasValue && fecha.Value.Date >= dto.FechaPrometida.Value.Date))
            {
                return dto; // sin fecha, o no mejora la promesa: se queda la que había
            }
            try
            {
                if (await repositorio.ReemplazarPrometida(Empresa(empresa), numero, fecha.Value.Date).ConfigureAwait(false))
                {
                    dto.FechaPrometida = fecha.Value.Date;
                }
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido sustituir la fecha de entrega a la agencia prometida del pedido {numero} al adelantar la entrega", ex);
            }
            return dto;
        }

        public async Task<FechaEntregaAgenciaDTO> CalcularPedidoParaCorreo(string empresa, int numero)
        {
            try
            {
                (FechaEntregaAgenciaDTO dto, PedidoFechaEntregaAgencia pedido) = await CalcularPedidoConLineas(empresa, numero).ConfigureAwait(false);
                AnotarPedidoGrabado(empresa, numero, pedido);
                return dto;
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido calcular la fecha de entrega a la agencia del pedido {numero} para el correo de la modificación " +
                    "(el correo sale sin ella)", ex);
                return null;
            }
        }

        /// <summary>
        /// Calcula y guarda la prometida (una sola vez: el UPDATE lleva IS NULL). <c>fallo</c> = algo ha ido mal (calcular o
        /// guardar); si solo ha fallado al guardar, el cálculo se devuelve igual (sin prometida) para el correo.
        /// </summary>
        private async Task<(FechaEntregaAgenciaDTO dto, bool fallo)> CalcularYGuardar(string empresa, int numero)
        {
            FechaEntregaAgenciaDTO dto;
            try
            {
                PedidoFechaEntregaAgencia pedido;
                (dto, pedido) = await CalcularPedidoConLineas(empresa, numero).ConfigureAwait(false);
                AnotarPedidoGrabado(empresa, numero, pedido);
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido calcular ni guardar la fecha de entrega a la agencia prometida del pedido {numero}", ex);
                return (null, true);
            }
            DateTime? fecha = dto?.FechaEntregaAgencia;
            if (!fecha.HasValue)
            {
                return (dto, false);
            }
            try
            {
                if (await repositorio.GuardarPrometida(Empresa(empresa), numero, fecha.Value.Date).ConfigureAwait(false))
                {
                    dto.FechaPrometida = fecha.Value.Date;
                }
                return (dto, false);
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido guardar la fecha de entrega a la agencia prometida del pedido {numero}", ex);
                return (dto, true);
            }
        }

        /// <summary>
        /// NestoAPI#693: un pedido grabado (creado o modificado; todos los caminos pasan por aquí: Nesto, NestoApp, la tienda y
        /// UnirPedidos) cambia lo pendiente de sus productos: se recalculan los pedidos con promesa que los llevan, él incluido.
        /// Con el interruptor apagado no hace nada; nunca lanza.
        /// </summary>
        private void AnotarPedidoGrabado(string empresa, int numero, PedidoFechaEntregaAgencia pedido)
        {
            try
            {
                List<string> productos = (pedido?.Lineas ?? new List<LineaPedidoFechaEntregaAgencia>())
                    .Where(l => l != null && l.Cantidad > 0 && !string.IsNullOrWhiteSpace(l.Producto))
                    .Select(l => l.Producto.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (!productos.Any())
                {
                    return;
                }
                anotarPedidoGrabado(Empresa(empresa), productos, $"pedido {numero} grabado",
                    productos.ToDictionary(p => p, p => new CausaPromesaRiesgo { PedidoOrigen = numero }, StringComparer.OrdinalIgnoreCase));
            }
            catch
            {
                // Ni el aviso puede romper la creación del pedido ni su correo.
            }
        }

        private HorasLlegadaReposiciones LeerHorasLlegada(DateTime ahora)
        {
            if (horasLlegada == null)
            {
                return null;
            }
            try
            {
                using (SinTransaccion())
                {
                    return horasLlegada(ahora);
                }
            }
            catch
            {
                return null;
            }
        }

        private static TransactionScope SinTransaccion()
            => new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);

        /// <summary>A ELMAH como mucho una vez cada <see cref="INTERVALO_AVISOS"/>. Nunca lanza.</summary>
        private void Registrar(string que, Exception ex)
        {
            try
            {
                if (TocaRegistrar(reloj()))
                {
                    registrar(new Exception($"NestoAPI#606: {que} (se avisa como mucho una vez cada {INTERVALO_AVISOS.TotalMinutes:0} minutos): {ex.Message}", ex));
                }
            }
            catch
            {
                // Ni el registro puede romper la creación del pedido ni su correo.
            }
        }

        /// <summary>Si la columna aún no existe, fallaría al crear CADA pedido: a ELMAH, como mucho una vez cada media hora.</summary>
        internal static readonly TimeSpan INTERVALO_AVISOS = TimeSpan.FromMinutes(30);
        private static readonly object cerrojoAvisos = new object();
        private static DateTime ultimoAviso = DateTime.MinValue;

        internal static bool TocaRegistrar(DateTime ahora)
        {
            lock (cerrojoAvisos)
            {
                if (ahora - ultimoAviso < INTERVALO_AVISOS && ahora >= ultimoAviso)
                {
                    return false;
                }
                ultimoAviso = ahora;
                return true;
            }
        }

        /// <summary>Solo para tests.</summary>
        internal static void OlvidarAvisos()
        {
            lock (cerrojoAvisos)
            {
                ultimoAviso = DateTime.MinValue;
            }
        }

        private async Task<FechaEntregaAgenciaDTO> Calcular(string empresa, int? pedidoExcluir, string ruta, byte modoServicio, byte modoFacturacion,
            string diasEnServir, bool tieneLineasServidas, List<LineaPedidoFechaEntregaAgencia> lineas, string quienEspera, string codigoPostal,
            string cliente = null, string contacto = null)
        {
            DateTime ahora = reloj();
            List<LineaPedidoFechaEntregaAgencia> deAlgete = (lineas ?? new List<LineaPedidoFechaEntregaAgencia>())
                .Where(l => l != null && l.Cantidad > 0 && RepartidorStockFechaEntregaAgencia.EsDeAlgete(l.Almacen))
                .ToList();
            List<string> productos = deAlgete.Select(l => l.Producto?.Trim()).Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Sugerencia 579 (Marta, 09/10): dentro del TransactionScope de UnirPedidos (PutPedidoVenta → correo de la
            // modificación), el stock y la hora de corte se leían con conexiones propias (NestoConnection, otro NVEntities)
            // que se alistaban en la transacción y la escalaban a distribuida; MSDTC está deshabilitado, la transacción
            // quedaba muerta y la unión fallaba entera. Son lecturas de apoyo (el stock con NOLOCK): fuera de la transacción.
            DatosSombraModoServicio datos;
            TimeSpan horaCorte;
            Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock> adjudicadas;
            using (SinTransaccion())
            {
                datos = productos.Any()
                    ? repositorio.LeerStock(empresa, pedidoExcluir, productos)
                    : new DatosSombraModoServicio();
                horaCorte = repositorio.LeerHoraCorte(empresa);
                adjudicadas = productos.Any()
                    ? AdjudicarPorAntiguedad(empresa, pedidoExcluir, lineas, ahora)
                    : new Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock>();
            }
            Dictionary<LineaPedidoFechaEntregaAgencia, int> enAlgete = adjudicadas.ToDictionary(a => a.Key, a => a.Value?.EnAlgete ?? 0);
            List<ReposicionCalendario> calendario = await repositorio.LeerCalendario(empresa).ConfigureAwait(false) ?? new List<ReposicionCalendario>();

            // Carlos (03/12/26): una lectura de las horas aprendidas por cálculo (con caché de 10 minutos detrás); si falla, el calendario
            HorasLlegadaReposiciones horas = LeerHorasLlegada(ahora);
            List<string> tiendasPorOrden = TiendasPorOrden(new CalculadoraFechaReposicion(esFestivo),
                horas != null ? horas.Aplicar(calendario) : calendario, horaCorte, ahora, empresa);

            List<LineaFechaEntregaAgencia> repartidas = RepartidorStockFechaEntregaAgencia.Repartir(deAlgete, datos, tiendasPorOrden, ahora.Date, enAlgete);
            // Incidencia 1750 (corte 1): tiendas y proveedor por antigüedad. En Sombra se calcula y se apunta la diferencia, pero se usa lo de antes.
            ModoAdjudicacionPorAntiguedad modoAntiguedad = LeerModoAdjudicacion();
            List<LineaFechaEntregaAgencia> reglaDeAntes = repartidas;
            List<LineaFechaEntregaAgencia> porAntiguedad = modoAntiguedad != ModoAdjudicacionPorAntiguedad.Apagado && productos.Any()
                ? RepartirPorAntiguedad(deAlgete, datos, tiendasPorOrden, ahora.Date, enAlgete, adjudicadas)
                : null;
            if (modoAntiguedad == ModoAdjudicacionPorAntiguedad.Encendido && porAntiguedad != null)
            {
                repartidas = porAntiguedad;
            }
            CompletarCerteza(repartidas, empresa, ahora.Date);

            var entrada = new EntradaFechaEntregaAgencia
            {
                Empresa = empresa,
                Lineas = repartidas,
                ModoServicio = modoServicio,
                ModoFacturacion = modoFacturacion,
                Ruta = ruta?.Trim(),
                // NestoAPI#799: la excepción del contacto manda sobre el código postal
                DiaRutaInterna = DiasRepartoCodigosPostales.DiaRutaInterna(ruta, codigoPostal, empresa, cliente, contacto),
                DiasEnServir = diasEnServir,
                TieneLineasServidas = tieneLineasServidas,
                Ahora = ahora,
                HoraCorte = horaCorte,
                Calendario = calendario,
                HorasLlegada = horas
            };
            ResultadoFechaEntregaAgencia resultado = new CalculadoraFechaEntregaAgencia(esFestivo).Calcular(entrada);
            if (porAntiguedad != null && pedidoExcluir.HasValue)
            {
                ApuntarSombraAdjudicacion(empresa, pedidoExcluir.Value, modoAntiguedad, quienEspera, reglaDeAntes, porAntiguedad, entrada, resultado);
            }

            // Decisión de Carlos (08/10): si la fecha depende de un pedido a proveedor con la fecha prevista vencida, aviso en la
            // campana a Compras (deduplicado por línea y día; nunca lanza).
            if (avisadorProveedorVencido != null && resultado.ProveedorVencido.Any())
            {
                // El aviso escribe en el buzón de Compras con sus propias conexiones: tampoco va en la transacción de quien llama.
                using (SinTransaccion())
                {
                    await avisadorProveedorVencido.Avisar(empresa, resultado.ProveedorVencido, quienEspera).ConfigureAwait(false);
                }
            }

            return new FechaEntregaAgenciaDTO
            {
                PrimeraEntrega = resultado.PrimeraEntrega,
                EntregaCompleta = resultado.EntregaCompleta,
                FechaEntregaAgencia = resultado.FechaQueAplica,
                Aplica = resultado.AplicaCompleta ? FechaEntregaAgenciaDTO.APLICA_COMPLETA : FechaEntregaAgenciaDTO.APLICA_PRIMERA,
                Entregas = resultado.Entregas,
                Motivo = resultado.Motivo,
                Aviso = resultado.Aviso,
                Desglose = resultado.Desglose,
                NoAntesDeFechaEntrega = resultado.NoAntesDeFechaEntrega,
                // Novedad 1745: con «Recoge en tienda» no va a la agencia
                Destino = ReglaDestinoFechaEntrega.Destino(entrada.Ruta, CalculadoraFechaEntregaAgencia.PorNuestraRuta(entrada)),
                AlmacenRecogida = ReglaDestinoFechaEntrega.AlmacenRecogida(entrada.Ruta)
            };
        }

        /// <summary>
        /// NestoAPI#853: el seguimiento de la agencia de los pedidos a proveedor y la llegada orientativa de lo no pedido. Fuera de la
        /// transacción de quien llama (lecturas de apoyo) y sin romper nunca el cálculo: ante un fallo, sin certeza (y ELMAH con su límite).
        /// </summary>
        private void CompletarCerteza(List<LineaFechaEntregaAgencia> lineas, string empresa, DateTime hoy)
        {
            if (lectorCerteza == null)
            {
                return;
            }
            try
            {
                using (SinTransaccion())
                {
                    CertezaFechaEntrega.Completar(lineas, lectorCerteza, empresa, hoy);
                }
            }
            catch (Exception ex)
            {
                foreach (LineaFechaEntregaAgencia linea in lineas ?? new List<LineaFechaEntregaAgencia>())
                {
                    linea.ConSeguimientoAgencia = false;
                    linea.AgenciaSeguimiento = null;
                    linea.LlegadaOrientativaSinPedir = null;
                }
                Registrar("no se ha podido leer la certeza de la fecha de NestoAPI#853 (seguimiento de la agencia o plazos de los proveedores); " +
                    "la fecha sale sin ella", ex);
            }
        }

        /// <summary>Incidencia 1750: el interruptor; sin lector (tests) o si falla, Apagado.</summary>
        private ModoAdjudicacionPorAntiguedad LeerModoAdjudicacion()
        {
            try
            {
                return modoAdjudicacion?.Invoke() ?? ModoAdjudicacionPorAntiguedad.Apagado;
            }
            catch
            {
                return ModoAdjudicacionPorAntiguedad.Apagado;
            }
        }

        /// <summary>Incidencia 1750: el reparto con la adjudicación por antigüedad. Si falla, null (se queda lo de antes) y ELMAH con su límite.</summary>
        private List<LineaFechaEntregaAgencia> RepartirPorAntiguedad(List<LineaPedidoFechaEntregaAgencia> deAlgete, DatosSombraModoServicio datos,
            List<string> tiendasPorOrden, DateTime hoy, Dictionary<LineaPedidoFechaEntregaAgencia, int> enAlgete,
            Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock> adjudicadas)
        {
            try
            {
                return RepartidorStockFechaEntregaAgencia.Repartir(deAlgete, datos, tiendasPorOrden, hoy, enAlgete, adjudicadas);
            }
            catch (Exception ex)
            {
                Registrar("no se ha podido repartir con la adjudicación por antigüedad (incidencia 1750); la fecha sale con la regla de antes", ex);
                return null;
            }
        }

        /// <summary>
        /// Incidencia 1750: si el reparto de antes y el nuevo no coinciden, calcula la fecha que no se ha usado (con su certeza: solo entonces se
        /// lee) y deja la fila para Hangfire. Nunca rompe ni cambia el resultado.
        /// </summary>
        private void ApuntarSombraAdjudicacion(string empresa, int pedido, ModoAdjudicacionPorAntiguedad modo, string quienEspera,
            List<LineaFechaEntregaAgencia> antes, List<LineaFechaEntregaAgencia> nuevo, EntradaFechaEntregaAgencia entrada, ResultadoFechaEntregaAgencia resultado)
        {
            if (apuntarSombraAdjudicacion == null)
            {
                return;
            }
            try
            {
                FilaSombraAdjudicacionDTO fila = ReglaSombraAdjudicacion.Comparar(empresa, pedido, modo, quienEspera, antes, nuevo, entrada.Ahora);
                if (fila == null)
                {
                    return;
                }
                bool usadaLaNueva = ReferenceEquals(entrada.Lineas, nuevo);
                List<LineaFechaEntregaAgencia> otra = usadaLaNueva ? antes : nuevo;
                CompletarCerteza(otra, empresa, entrada.Ahora.Date);
                ResultadoFechaEntregaAgencia resultadoOtra = new CalculadoraFechaEntregaAgencia(esFestivo).Calcular(new EntradaFechaEntregaAgencia
                {
                    Empresa = entrada.Empresa,
                    Lineas = otra,
                    ModoServicio = entrada.ModoServicio,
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
                ResultadoFechaEntregaAgencia deAntes = usadaLaNueva ? resultadoOtra : resultado;
                ResultadoFechaEntregaAgencia delNuevo = usadaLaNueva ? resultado : resultadoOtra;
                ReglaSombraAdjudicacion.ConFechas(fila, deAntes.FechaQueAplica, deAntes.Motivo, delNuevo.FechaQueAplica, delNuevo.Motivo);
                apuntarSombraAdjudicacion(fila);
            }
            catch (Exception ex)
            {
                Registrar("no se ha podido apuntar la sombra de la adjudicación por antigüedad (incidencia 1750); no afecta a la fecha", ex);
            }
        }

        /// <summary>
        /// NestoAPI#730 (sugerencia 861): lo que el picking le daría ahora de Algete a cada línea del pedido, repartiendo por
        /// antigüedad con TODAS las líneas pendientes de sus productos (<see cref="IRepartoStockPorAntiguedad"/>). Van todas las
        /// líneas del pedido, también las de tienda: en el picking compiten igual. Incidencia 1750: con la MISMA lectura, lo que le
        /// corresponde fuera de Algete y la deuda de las anteriores (<see cref="IRepartoStockPorAntiguedad.Adjudicar"/>).
        /// </summary>
        private Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock> AdjudicarPorAntiguedad(string empresa, int? pedido,
            List<LineaPedidoFechaEntregaAgencia> lineas, DateTime ahora)
        {
            List<LineaPedidoFechaEntregaAgencia> conCantidad = (lineas ?? new List<LineaPedidoFechaEntregaAgencia>())
                .Where(l => l != null && l.Cantidad != 0 && !string.IsNullOrWhiteSpace(l.Producto))
                .ToList();
            AdjudicacionLineaStock[] reservadas = repartoStock.Adjudicar(empresa, pedido, conCantidad
                .Select(l => new LineaRepartoStock
                {
                    Id = l.Id,
                    Producto = l.Producto,
                    Almacen = l.Almacen,
                    Cantidad = l.Cantidad,
                    FechaModificacion = l.FechaModificacion
                })
                .ToList(), ahora) ?? new AdjudicacionLineaStock[0];
            var resultado = new Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock>();
            for (int i = 0; i < conCantidad.Count; i++)
            {
                resultado[conCantidad[i]] = i < reservadas.Length && reservadas[i] != null ? reservadas[i] : new AdjudicacionLineaStock();
            }
            return resultado;
        }

        /// <summary>
        /// Decisión de Carlos (08/10): las unidades de las tiendas se cogen primero de la tienda cuya reposición deja salir antes
        /// el pedido y, a igualdad de día, de la que LLEGA antes a Algete (cada fila del calendario tiene su hora de llegada).
        /// Una tienda sin calendario va la última.
        /// </summary>
        internal static List<string> TiendasPorOrden(CalculadoraFechaReposicion calculadora, IEnumerable<ReposicionCalendario> calendario,
            TimeSpan horaCorte, DateTime ahora, string empresa)
        {
            return RepartidorStockFechaEntregaAgencia.TIENDAS
                .Select((tienda, indice) => new
                {
                    Tienda = tienda,
                    Indice = indice,
                    Reposicion = calculadora.Calcular(calendario, tienda, Constantes.Almacenes.ALGETE, horaCorte, ahora, empresa)
                })
                .OrderBy(t => t.Reposicion?.PedidoSaleEl ?? DateTime.MaxValue)
                .ThenBy(t => t.Reposicion?.LlegaEl ?? DateTime.MaxValue)
                .ThenBy(t => t.Indice)
                .Select(t => t.Tienda)
                .ToList();
        }

        private static string QuienEspera(PedidoVentaDTO pedido)
        {
            if (pedido.numero > 0)
            {
                return $"el pedido {pedido.numero}, que se está modificando en la plantilla";
            }
            return string.IsNullOrWhiteSpace(pedido.cliente)
                ? "un pedido que se está montando en la plantilla de venta"
                : $"un pedido del cliente {pedido.cliente.Trim()} que se está montando en la plantilla de venta";
        }

        private static string Empresa(string empresa) =>
            string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
    }
}
