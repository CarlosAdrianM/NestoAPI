using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infrastructure;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>NestoAPI#699 (corte 2): las decisiones sobre un envío devuelto o incidentado.</summary>
    public static class DecisionesReenvio
    {
        /// <summary>Nadie ha dicho aún si el cliente lo sigue queriendo (no hay fila en la tabla).</summary>
        public const string SIN_DECIDIR = "SinDecidir";
        /// <summary>El cliente lo sigue queriendo: se ha creado un envío nuevo del mismo pedido.</summary>
        public const string REENVIAR = "Reenviar";
        /// <summary>El cliente no lo quiere: el almacén lo abona con Copiar factura.</summary>
        public const string ABONAR = "Abonar";
        /// <summary>
        /// Se decidió reenviar, pero la agencia acabó entregando el envío original: el reenvío, que aún no tenía etiqueta, se
        /// ha borrado (su número queda en EnvioAnulado). Lo pone el seguimiento, no una persona.
        /// </summary>
        public const string ENTREGADO_POR_LA_AGENCIA = "EntregadoPorLaAgencia";
    }

    /// <summary>
    /// Quién decide sobre un envío devuelto o incidentado. EL ÚNICO SITIO de estos permisos. PURA.
    /// <list type="bullet">
    /// <item>Reenviar y Abonar (también apuntados antes de que llegue) y marcar «vuelve» (sugerencia 1552): quien hizo el pedido, su
    /// vendedor (NestoApp o Nesto) y Almacén, Dirección, Informática y Administración (Logística). Carlos 19/11/26 sin Administración;
    /// la incidencia 1431 (24/11/26) le abrió Abonar; la sugerencia 1552 (Aida, Carlos 02/12/26) le abre también Reenviar y «vuelve».</item>
    /// <item>«Ya está aquí» (HaVuelto): Almacén, Dirección e Informática (quien tiene la caja en la mano).</item>
    /// </list>
    /// Mismo núcleo que «Retenido por falta» (<see cref="PreparacionAlmacen.ServicioRetencionesPorFalta.PuedeDecidir(System.Security.Principal.IPrincipal, ComercialesPedido, IEnumerable{string})"/>).
    /// </summary>
    public static class PermisosDevueltos
    {
        public static readonly IReadOnlyList<string> GRUPOS_DECIDEN = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA,
            Constantes.GruposSeguridad.ADMINISTRACION
        };
        public static readonly IReadOnlyList<string> GRUPOS_HA_VUELTO = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
        };

        public const string MENSAJE_DECIDIR = "Solo pueden decidir qué se hace con un envío devuelto o incidentado quien hizo el pedido, " +
            "su vendedor, Logística (Administración), Almacén o Dirección. Pídaselo a alguno de ellos.";
        public const string MENSAJE_VUELVE = "Solo pueden solicitar la devolución a origen de un envío incidentado quien hizo el " +
            "pedido, su vendedor, Logística (Administración), Almacén o Dirección. Pídaselo a alguno de ellos.";
        public const string MENSAJE_HA_VUELTO = "Solo Almacén (o Dirección) puede marcar que un paquete ha vuelto: es quien lo tiene en la mano.";

        public static bool EsDeLosGruposQueDeciden(System.Security.Principal.IPrincipal usuario)
            => usuario != null && GRUPOS_DECIDEN.Any(g => usuario.IsInRoleSinDominio(g));

        public static bool PuedeDecidir(System.Security.Principal.IPrincipal usuario, ComercialesPedido comerciales)
            => PreparacionAlmacen.ServicioRetencionesPorFalta.PuedeDecidir(usuario, comerciales, GRUPOS_DECIDEN);

        /// <summary>
        /// Incidencia 1431 (24/11/26): «No lo quiere: abonar» también Administración. Desde la sugerencia 1552 (02/12/26)
        /// Administración está en <see cref="GRUPOS_DECIDEN"/> y esto es lo mismo que <see cref="EsDeLosGruposQueDeciden"/>.
        /// </summary>
        public static bool PuedeMarcarAbonar(System.Security.Principal.IPrincipal usuario) => EsDeLosGruposQueDeciden(usuario);

        /// <summary>Sugerencia 1552: marcar (o quitar) «vuelve» en un incidentado: los mismos que deciden.</summary>
        public static bool PuedeMarcarVuelve(System.Security.Principal.IPrincipal usuario, ComercialesPedido comerciales)
            => PuedeDecidir(usuario, comerciales);

        public static bool PuedeMarcarHaVuelto(System.Security.Principal.IPrincipal usuario)
            => usuario?.Identity?.IsAuthenticated == true && GRUPOS_HA_VUELTO.Any(g => usuario.IsInRoleSinDominio(g));

        /// <summary>
        /// Circuito de devoluciones (Carlos 02/12/26): abonar un envío (la rectificativa escaneando, apuntar el abono hecho a mano o
        /// «no procede abonar»): Almacén, Dirección, Informática y Administración, los mismos grupos que deciden «Abonar» hoy
        /// (<see cref="GRUPOS_DECIDEN"/>). El vendedor y quien hizo el pedido deciden, pero no hacen la rectificativa.
        /// </summary>
        public static bool PuedeAbonarEnvio(System.Security.Principal.IPrincipal usuario)
            => usuario?.Identity?.IsAuthenticated == true && EsDeLosGruposQueDeciden(usuario);

        /// <summary>Circuito de devoluciones: abonar sin que conste que la caja ha vuelto (forzar=true) solo Almacén y Dirección.</summary>
        public static readonly IReadOnlyList<string> GRUPOS_FORZAR_ABONO = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION
        };

        public static bool PuedeForzarAbono(System.Security.Principal.IPrincipal usuario)
            => usuario?.Identity?.IsAuthenticated == true && GRUPOS_FORZAR_ABONO.Any(g => usuario.IsInRoleSinDominio(g));

        public const string MENSAJE_ABONAR = "Solo Almacén, Administración (Logística) o Dirección pueden abonar un envío devuelto o apuntar su abono.";
        public const string MENSAJE_FORZAR_ABONO = "La caja de este envío no consta como vuelta: solo Almacén o Dirección pueden abonarlo sin ella (forzar).";
    }

    /// <summary>NestoAPI#699: una fila de EnviosAgenciaReenvios (fuera del EDMX).</summary>
    public class RegistroReenvioEnvio
    {
        public int Id { get; set; }
        public int EnvioOrigen { get; set; }
        public string Decision { get; set; }
        public int? EnvioNuevo { get; set; }
        /// <summary>Con <see cref="DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA"/>: el número del reenvío que se borró (sin FK).</summary>
        public int? EnvioAnulado { get; set; }
        public string Direccion { get; set; }
        public string CodPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
        public string Observaciones { get; set; }
        public bool IncluirPortes { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>NestoAPI#699: qué pasó al intentar anular el reenvío de un envío que la agencia acabó entregando.</summary>
    public enum ResultadoAnulacionReenvio
    {
        /// <summary>Borrado el envío nuevo y la fila pasada a EntregadoPorLaAgencia, con su historia en el viejo.</summary>
        Anulado = 0,
        /// <summary>El envío nuevo ya está tramitado (o ya no existe en curso): no se ha tocado nada.</summary>
        YaTramitado = 1,
        /// <summary>La fila ya no es un Reenviar con ese envío nuevo (otra pasada se ha adelantado): nada que hacer.</summary>
        SinReenvioPendiente = 2
    }

    /// <summary>NestoAPI#699: POST api/EnviosAgencias/{id}/Reenviar. Lo que no venga (null) se copia del envío devuelto.</summary>
    public class ReenviarEnvioDTO
    {
        public string Direccion { get; set; }
        public string CodPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
        public string Observaciones { get; set; }
        /// <summary>Carlos 23/10/26: los portes del reenvío «nos los comemos» por defecto; true añade una línea de portes al pedido.</summary>
        public bool IncluirPortes { get; set; }
    }

    /// <summary>NestoAPI#699: la respuesta de Reenviar y de Abonar.</summary>
    public class DecisionReenvioDTO
    {
        public int EnvioOrigen { get; set; }
        public int? Pedido { get; set; }
        public string Decision { get; set; }
        public int? EnvioNuevo { get; set; }
        /// <summary>El código de barras del envío nuevo si la agencia lo calcula al grabar (GLS); vacío si lo da al tramitar.</summary>
        public string CodigoBarras { get; set; }
        public bool PortesIncluidos { get; set; }
        public decimal Reembolso { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#699: GET api/EnviosAgencias/Devueltos. El listado de siempre con la decisión.</summary>
    public class EnvioDevueltoDTO : EnvioAgenciaListadoDTO
    {
        /// <summary><see cref="DecisionesReenvio"/>: SinDecidir, Reenviar, Abonar o EntregadoPorLaAgencia.</summary>
        public string Decision { get; set; }
        public int? EnvioNuevo { get; set; }
        /// <summary>Con EntregadoPorLaAgencia: el reenvío que se borró porque la agencia acabó entregando el original.</summary>
        public int? EnvioAnulado { get; set; }
        /// <summary>El estado del envío nuevo (0 en curso, 1 tramitado...).</summary>
        public short? EstadoEnvioNuevo { get; set; }
        /// <summary>El envío nuevo ya está tramitado con la agencia (tiene su etiqueta).</summary>
        public bool EnvioNuevoConEtiqueta { get; set; }
        public bool PortesIncluidos { get; set; }
        public string UsuarioDecision { get; set; }
        public DateTime? FechaDecision { get; set; }
        /// <summary>NestoAPI#870: la caja ha vuelto al almacén (leída en Ariadna, «Ya está aquí» en Nesto o forzado al imprimir).</summary>
        public bool HaVuelto { get; set; }
        public DateTime? FechaHaVuelto { get; set; }
        public string UsuarioHaVuelto { get; set; }
        /// <summary><see cref="ComoHaVuelto"/>.</summary>
        public string ComoHaVuelto { get; set; }
        /// <summary>NestoAPI#870: decisión Reenviar, el reenvío sin tramitar y la caja sin volver: el reenvío no puede salir.</summary>
        public bool ReenvioEsperandoCaja { get; set; }
        /// <summary>
        /// Sugerencia 1552 (02/12/26): un incidentado que Logística ha marcado «vuelve» (la agencia lo trae de vuelta). Siempre false
        /// sin el script Issue1552.
        /// </summary>
        public bool Vuelve { get; set; }
        public DateTime? FechaVuelve { get; set; }
        public string UsuarioVuelve { get; set; }
        /// <summary>
        /// Circuito de devoluciones (02/12/26): consta el abono (rectificativa del circuito o apuntada a mano). Siempre false sin el
        /// script Issue1552b.
        /// </summary>
        public bool AbonoHecho { get; set; }
        /// <summary>Las facturas rectificativas del abono (vacía si no hay).</summary>
        public List<string> FacturasAbono { get; set; } = new List<string>();
        /// <summary>Los pedidos de abono (también el que no llegó a facturarse).</summary>
        public List<int> PedidosAbono { get; set; } = new List<int>();
        public DateTime? FechaAbono { get; set; }
        public string UsuarioAbono { get; set; }
        /// <summary>Solo se ha abonado una parte de lo que salió en el envío.</summary>
        public bool AbonoParcial { get; set; }
        /// <summary>Se apuntó «no procede abonar» (con <see cref="MotivoAbono"/>): resuelto sin rectificativa.</summary>
        public bool AbonoNoProcede { get; set; }
        public string MotivoAbono { get; set; }
        /// <summary>
        /// Circuito de devoluciones (02/12/26): se puede cambiar lo decidido (POST/PUT …/{id}/CambiarDecision): Abonar o Reenviar (con el
        /// reenvío aún pendiente), la caja sin volver y sin abono hecho (<see cref="ReglasCambioDecision.PuedeCambiar(EnvioDevueltoDTO)"/>).
        /// Siempre false sin el script Issue1552b.
        /// </summary>
        public bool PuedeCambiarDecision => ReglasCambioDecision.PuedeCambiar(this);
        /// <summary>
        /// Interno (no va en el JSON): la tabla de abonos está, así que «Abonar» solo está resuelto si consta el abono. Sin ella, como
        /// antes (la caja ha vuelto basta).
        /// </summary>
        internal bool ConstanciaAbonos { get; set; }

        /// <summary>
        /// Sugerencia 1329: no queda nada por hacer con él (<see cref="ReglaDevueltoResuelto"/>). Solo lectura; la lista sigue
        /// trayéndolos todos y es Nesto quien oculta los resueltos por defecto.
        /// </summary>
        public bool Resuelto => ReglaDevueltoResuelto.EstaResuelto(this);
    }

    /// <summary>
    /// Sugerencia 1329 (18/11/26): un devuelto o incidentado de Agencias › Devueltos está RESUELTO cuando la caja ha vuelto (hay
    /// marca de #870), hay decisión tomada (no SinDecidir) y, si la decisión es Reenviar, el envío nuevo ya está tramitado
    /// (<see cref="EnvioDevueltoDTO.EnvioNuevoConEtiqueta"/>). Todo lo demás tiene algo por hacer. Sin la tabla de «ha vuelto»
    /// nada consta como vuelto y, por tanto, nada está resuelto (se ve todo, como antes).
    /// </summary>
    public static class ReglaDevueltoResuelto
    {
        public static bool EstaResuelto(bool haVuelto, string decision, bool envioNuevoConEtiqueta)
            => EstaResuelto(haVuelto, decision, envioNuevoConEtiqueta, false, false);

        /// <param name="constanciaAbonos">Circuito de devoluciones (02/12/26): la tabla de abonos está (sin ella, como antes).</param>
        /// <param name="abonoResuelto">Consta el abono o que no procede.</param>
        /// <remarks>
        /// Circuito de devoluciones (Carlos 02/12/26): con la tabla de abonos, «Abonar» está resuelto SOLO cuando consta el abono (hecho o
        /// «no procede»), haya vuelto la caja o no (si se abonó forzando antes de que llegue, ya no queda nada que decidir; la caja se lee
        /// igual en Ariadna al llegar). Sin la tabla, como antes: la caja ha vuelto basta.
        /// </remarks>
        public static bool EstaResuelto(bool haVuelto, string decision, bool envioNuevoConEtiqueta, bool constanciaAbonos, bool abonoResuelto)
        {
            string d = decision?.Trim();
            // Carlos (18/11/26): si la agencia acabó entregando el original, ya no se espera ninguna caja ni queda nada por
            // hacer (su reenvío se borró al pasar a esta decisión): fuera de la lista, haya «vuelto» o no.
            if (d == DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA)
            {
                return true;
            }
            if (d == DecisionesReenvio.ABONAR && constanciaAbonos)
            {
                return abonoResuelto;
            }
            if (!haVuelto || string.IsNullOrEmpty(d) || d == DecisionesReenvio.SIN_DECIDIR)
            {
                return false;
            }
            return d != DecisionesReenvio.REENVIAR || envioNuevoConEtiqueta;
        }

        public static bool EstaResuelto(EnvioDevueltoDTO devuelto)
            => devuelto != null && EstaResuelto(devuelto.HaVuelto, devuelto.Decision, devuelto.EnvioNuevoConEtiqueta,
                devuelto.ConstanciaAbonos, devuelto.AbonoHecho || devuelto.AbonoNoProcede);
    }

    /// <summary>
    /// Circuito de devoluciones, punto 5 (Carlos 02/12/26): Agencias › Devueltos enseña lo de los últimos <see cref="ServicioReenviosEnvio.DIAS_LISTADO"/>
    /// días como siempre y, de antes, SOLO lo pendiente: con la devolución a origen solicitada («vuelve») o con una decisión apuntada
    /// (Abonar o Reenviar) sin resolver (<see cref="ReglaDevueltoResuelto"/>). Los resueltos y los incidentados sin marcar, con su límite
    /// de siempre. PURA.
    /// </summary>
    public static class ReglaDevueltosSinLimite
    {
        public static bool Sale(EnvioDevueltoDTO d, DateTime desde)
        {
            if (d == null)
            {
                return false;
            }
            if (d.Fecha >= desde)
            {
                return true;
            }
            if (d.Resuelto)
            {
                return false;
            }
            string decision = d.Decision?.Trim();
            return d.Vuelve || decision == DecisionesReenvio.ABONAR || decision == DecisionesReenvio.REENVIAR;
        }
    }

    /// <summary>
    /// Circuito de devoluciones, punto 5: los envíos que pueden estar pendientes FUERA de la ventana de Devueltos, leídos SOLO de las
    /// tablas pequeñas (EnviosAgenciaReenvios y EnviosAgenciaVuelve), sin recorrer EnviosAgencia (que luego se lee por su clave). Quita ya
    /// en SQL lo que se sabe resuelto (mismo criterio que <see cref="ReglaDevueltoResuelto"/>; la regla en memoria sigue mandando). Cada
    /// tabla opcional se mira antes: sin la de «vuelve», sin «ha vuelto» o sin la de abonos, la consulta se arma sin ellas.
    /// </summary>
    public class LectorDevueltosPendientes
    {
        private readonly NVEntities db;

        public LectorDevueltosPendientes(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        /// <summary>El SQL según las tablas que hay (público para la medición nocturna y los tests).</summary>
        public static string Sql(bool conVuelve, bool conHaVuelto, bool conAbonos)
        {
            string haVuelto = $"EXISTS (SELECT 1 FROM dbo.{RepositorioEnviosHaVuelto.TABLA} h WHERE h.Envio = r.EnvioOrigen)";
            string abonarResuelto = conAbonos
                ? $"EXISTS (SELECT 1 FROM dbo.{RepositorioAbonosEnvio.TABLA} a WHERE a.Envio = r.EnvioOrigen)"
                : (conHaVuelto ? haVuelto : "1 = 0");
            string reenviarResuelto = conHaVuelto
                ? $"{haVuelto} AND EXISTS (SELECT 1 FROM dbo.EnviosAgencia n WHERE n.Numero = r.EnvioNuevo AND n.Estado >= {Constantes.Agencias.ESTADO_TRAMITADO})"
                : "1 = 0";
            string sql =
                $"SELECT r.EnvioOrigen FROM dbo.{RepositorioReenviosEnvio.TABLA} r " +
                $"WHERE (r.Decision = '{DecisionesReenvio.ABONAR}' AND NOT ({abonarResuelto})) " +
                $"OR (r.Decision = '{DecisionesReenvio.REENVIAR}' AND NOT ({reenviarResuelto}))";
            if (conVuelve)
            {
                sql += $" UNION SELECT v.Envio FROM dbo.{RepositorioEnviosVuelven.TABLA} v";
            }
            return sql;
        }

        /// <summary>Vacía sin la tabla de #699.</summary>
        public async Task<List<int>> LeerAsync()
        {
            if (!ColumnasOpcionales.ExisteTabla(db, RepositorioReenviosEnvio.TABLA))
            {
                return new List<int>();
            }
            string sql = Sql(ColumnasOpcionales.ExisteTabla(db, RepositorioEnviosVuelven.TABLA),
                ColumnasOpcionales.ExisteTabla(db, RepositorioEnviosHaVuelto.TABLA),
                ColumnasOpcionales.ExisteTabla(db, RepositorioAbonosEnvio.TABLA));
            return await db.Database.SqlQuery<int>(sql).ToListAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// NestoAPI#699: acceso a EnviosAgenciaReenvios, por SQL y comprobando que existe (patrón de
    /// <see cref="RegistroReembolsosAlEntregar"/>). Sin el script, <see cref="TablaDisponible"/> es false y los endpoints dan 400.
    /// </summary>
    public interface IRepositorioReenviosEnvio
    {
        bool TablaDisponible();
        Task<RegistroReenvioEnvio> LeerAsync(int envioOrigen);
        Task<Dictionary<int, RegistroReenvioEnvio>> LeerAsync(IEnumerable<int> enviosOrigen);
        /// <summary>Inserta la decisión si el envío no tenía ninguna. False si ya la tenía (otra sesión se ha adelantado).</summary>
        Task<bool> InsertarAsync(RegistroReenvioEnvio registro);
        /// <summary>Los envíos de origen con esa decisión (para enseñar en Devueltos los que la agencia acabó entregando).</summary>
        Task<List<int>> LeerOrigenesConDecisionAsync(string decision);
        /// <summary>
        /// En una transacción: si la fila sigue siendo Reenviar con ese envío nuevo y el envío nuevo sigue sin tramitar
        /// (Estado &lt; 1), la pasa a EntregadoPorLaAgencia (EnvioAnulado = el nuevo), borra el envío nuevo con su historia y
        /// deja constancia en la historia del viejo. Si no, no toca nada.
        /// </summary>
        Task<ResultadoAnulacionReenvio> AnularPorEntregaAsync(int envioOrigen, int envioNuevo, string usuario, string observaciones);
        /// <summary>
        /// Circuito de devoluciones (02/12/26), «Cambiar decisión»: lo mismo que <see cref="AnularPorEntregaAsync"/> (borra el reenvío y su
        /// historia en una transacción) pero SOLO si el reenvío sigue PENDIENTE (Estado &lt; 0: sin etiqueta ni salido) y la fila pasa a
        /// <paramref name="decisionNueva"/> (Abonar, con EnvioAnulado = el reenvío y quién y cuándo de ahora) o se borra (SinDecidir). La
        /// historia del viejo lleva Campo «Decision» y ValorAnterior «Reenviar». Si no, no toca nada.
        /// </summary>
        Task<ResultadoAnulacionReenvio> AnularReenvioPorCambioAsync(int envioOrigen, int envioNuevo, string decisionNueva, string usuario, string observaciones);
        /// <summary>Circuito de devoluciones: borra la fila si sigue con <paramref name="decisionActual"/> (vuelve a «SinDecidir») y deja la historia. False si ya no estaba.</summary>
        Task<bool> QuitarDecisionAsync(int envioOrigen, string decisionActual, string usuario, string observaciones);
        /// <summary>
        /// Circuito de devoluciones: pasa a Reenviar (con su envío nuevo y sus datos) la fila que sigue con <paramref name="decisionAnterior"/>.
        /// Va dentro de la transacción de Reenviar. False si ya no estaba con esa decisión.
        /// </summary>
        Task<bool> SustituirPorReenvioAsync(RegistroReenvioEnvio registro, string decisionAnterior);
        /// <summary>
        /// Circuito de devoluciones (02/12/26): la agencia ENTREGA un envío dado por devuelto. Con <paramref name="decisionActual"/> (Abonar),
        /// la fila que siga con ella pasa a EntregadoPorLaAgencia (sin reenvío anulado: hace falta el CHECK del script Issue1552b); sin ella
        /// (estaba sin decidir, con la devolución a origen solicitada), se inserta la fila EntregadoPorLaAgencia si no hay ninguna. Con su
        /// línea en EnviosHistoria (Campo «Decision»). False si no se ha tocado nada.
        /// </summary>
        Task<bool> PasarAEntregadoPorLaAgenciaAsync(int envioOrigen, string decisionActual, string usuario, string observaciones);
    }

    public class RepositorioReenviosEnvio : IRepositorioReenviosEnvio
    {
        public const string TABLA = "EnviosAgenciaReenvios";
        internal const string COLUMNAS = "Id, EnvioOrigen, Decision, EnvioNuevo, EnvioAnulado, Direccion, CodPostal, Poblacion, Provincia, Telefono, Movil, " +
            "Observaciones, IncluirPortes, Usuario, Fecha";

        private readonly NVEntities db;

        public RepositorioReenviosEnvio(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool TablaDisponible() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public async Task<RegistroReenvioEnvio> LeerAsync(int envioOrigen)
        {
            if (!TablaDisponible())
            {
                return null;
            }
            List<RegistroReenvioEnvio> filas = await db.Database.SqlQuery<RegistroReenvioEnvio>(
                $"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE EnvioOrigen = @p0", envioOrigen).ToListAsync().ConfigureAwait(false);
            return filas.FirstOrDefault();
        }

        public async Task<Dictionary<int, RegistroReenvioEnvio>> LeerAsync(IEnumerable<int> enviosOrigen)
        {
            List<int> numeros = (enviosOrigen ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0 || !TablaDisponible())
            {
                return new Dictionary<int, RegistroReenvioEnvio>();
            }
            // Son enteros: van en el IN sin riesgo de inyección. Pocos (los devueltos de 60 días).
            string lista = string.Join(",", numeros.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            List<RegistroReenvioEnvio> filas = await db.Database.SqlQuery<RegistroReenvioEnvio>(
                $"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE EnvioOrigen IN ({lista})").ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.EnvioOrigen).ToDictionary(g => g.Key, g => g.First());
        }

        public async Task<bool> InsertarAsync(RegistroReenvioEnvio r)
        {
            int filas = await db.Database.ExecuteSqlCommandAsync(
                $"IF NOT EXISTS (SELECT 1 FROM dbo.{TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE EnvioOrigen = @p0) " +
                $"INSERT INTO dbo.{TABLA} (EnvioOrigen, Decision, EnvioNuevo, Direccion, CodPostal, Poblacion, Provincia, Telefono, Movil, " +
                "Observaciones, IncluirPortes, Usuario, Fecha) VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, GETDATE())",
                r.EnvioOrigen, r.Decision, (object)r.EnvioNuevo ?? DBNull.Value,
                Nulo(r.Direccion, 100), Nulo(r.CodPostal, 20), Nulo(r.Poblacion, 100), Nulo(r.Provincia, 100),
                Nulo(r.Telefono, 50), Nulo(r.Movil, 50), Nulo(r.Observaciones, 255), r.IncluirPortes,
                Nulo(string.IsNullOrWhiteSpace(r.Usuario) ? "NestoAPI" : r.Usuario.Trim(), 50)).ConfigureAwait(false);
            return filas == 1;
        }

        public async Task<List<int>> LeerOrigenesConDecisionAsync(string decision)
        {
            if (string.IsNullOrWhiteSpace(decision) || !TablaDisponible())
            {
                return new List<int>();
            }
            return await db.Database.SqlQuery<int>($"SELECT EnvioOrigen FROM dbo.{TABLA} WHERE Decision = @p0", decision)
                .ToListAsync().ConfigureAwait(false);
        }

        /// <summary>El Campo de la fila de EnviosHistoria que deja la anulación en el envío viejo (ValorAnterior = el reenvío).</summary>
        public const string CAMPO_HISTORIA = "Reenvio";

        /// <summary>Circuito de devoluciones: el Campo de la línea de EnviosHistoria de un cambio de decisión (ValorAnterior = la de antes).</summary>
        public const string CAMPO_HISTORIA_DECISION = "Decision";

        public Task<ResultadoAnulacionReenvio> AnularPorEntregaAsync(int envioOrigen, int envioNuevo, string usuario, string observaciones)
            // Como siempre: el reenvío sin tramitar (Estado < 1); la fila, a EntregadoPorLaAgencia sin tocar quién ni cuándo.
            => AnularReenvioAsync(envioOrigen, envioNuevo, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, Constantes.Agencias.ESTADO_TRAMITADO,
                $"UPDATE dbo.{TABLA} SET Decision = @p3, EnvioAnulado = @p1, EnvioNuevo = NULL WHERE EnvioOrigen = @p0; ",
                CAMPO_HISTORIA, envioNuevo.ToString(CultureInfo.InvariantCulture), usuario, observaciones);

        public Task<ResultadoAnulacionReenvio> AnularReenvioPorCambioAsync(int envioOrigen, int envioNuevo, string decisionNueva, string usuario, string observaciones)
        {
            // Solo un reenvío aún PENDIENTE (Estado < 0): en curso ya tiene la etiqueta impresa.
            string cambio = decisionNueva == DecisionesReenvio.SIN_DECIDIR
                ? $"DELETE FROM dbo.{TABLA} WHERE EnvioOrigen = @p0; "
                : $"UPDATE dbo.{TABLA} SET Decision = @p3, EnvioAnulado = @p1, EnvioNuevo = NULL, Usuario = @p7, Fecha = GETDATE() WHERE EnvioOrigen = @p0; ";
            return AnularReenvioAsync(envioOrigen, envioNuevo, decisionNueva, Constantes.Agencias.ESTADO_EN_CURSO, cambio,
                CAMPO_HISTORIA_DECISION, DecisionesReenvio.REENVIAR, usuario, observaciones);
        }

        private async Task<ResultadoAnulacionReenvio> AnularReenvioAsync(int envioOrigen, int envioNuevo, string decisionNueva, int estadoTope,
            string cambioFila, string campoHistoria, string valorAnterior, string usuario, string observaciones)
        {
            // Todo o nada, en un solo lote: la FK de EnvioNuevo obliga a soltarlo antes de borrar el envío, y el borrado solo
            // vale si el envío nuevo sigue por debajo del tope (Estado < tope) en ese momento.
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                $"IF NOT EXISTS (SELECT 1 FROM dbo.{TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE EnvioOrigen = @p0 AND Decision = @p2 AND EnvioNuevo = @p1) " +
                $"BEGIN ROLLBACK TRANSACTION; SELECT {(int)ResultadoAnulacionReenvio.SinReenvioPendiente}; RETURN; END; " +
                $"IF NOT EXISTS (SELECT 1 FROM dbo.EnviosAgencia WITH (UPDLOCK, HOLDLOCK) WHERE Numero = @p1 AND Estado < {estadoTope.ToString(CultureInfo.InvariantCulture)}) " +
                $"BEGIN ROLLBACK TRANSACTION; SELECT {(int)ResultadoAnulacionReenvio.YaTramitado}; RETURN; END; " +
                cambioFila +
                "DELETE FROM dbo.EnviosHistoria WHERE NumeroEnvio = @p1; " +
                "DELETE FROM dbo.EnviosAgencia WHERE Numero = @p1; " +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p4, @p5, @p6, @p7, GETDATE()); " +
                "COMMIT TRANSACTION; " +
                $"SELECT {(int)ResultadoAnulacionReenvio.Anulado};";
            List<int> resultado = await db.Database.SqlQuery<int>(sql,
                envioOrigen, envioNuevo, DecisionesReenvio.REENVIAR, decisionNueva,
                campoHistoria, valorAnterior, observaciones ?? string.Empty,
                Nulo(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim(), 50)).ToListAsync().ConfigureAwait(false);
            return resultado.Any() ? (ResultadoAnulacionReenvio)resultado.First() : ResultadoAnulacionReenvio.SinReenvioPendiente;
        }

        public async Task<bool> QuitarDecisionAsync(int envioOrigen, string decisionActual, string usuario, string observaciones)
        {
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                $"DELETE FROM dbo.{TABLA} WHERE EnvioOrigen = @p0 AND Decision = @p1; " +
                "IF @@ROWCOUNT = 0 BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END; " +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p2, @p1, @p3, @p4, GETDATE()); " +
                "COMMIT TRANSACTION; SELECT 1;";
            List<int> resultado = await db.Database.SqlQuery<int>(sql, envioOrigen, decisionActual, CAMPO_HISTORIA_DECISION,
                observaciones ?? string.Empty, Nulo(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim(), 50))
                .ToListAsync().ConfigureAwait(false);
            return resultado.FirstOrDefault() == 1;
        }

        public async Task<bool> PasarAEntregadoPorLaAgenciaAsync(int envioOrigen, string decisionActual, string usuario, string observaciones)
        {
            string cambio = string.IsNullOrWhiteSpace(decisionActual)
                ? $"IF EXISTS (SELECT 1 FROM dbo.{TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE EnvioOrigen = @p0) BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END; " +
                  $"INSERT INTO dbo.{TABLA} (EnvioOrigen, Decision, IncluirPortes, Usuario, Fecha) VALUES (@p0, @p2, 0, @p4, GETDATE()); "
                : $"UPDATE dbo.{TABLA} SET Decision = @p2 WHERE EnvioOrigen = @p0 AND Decision = @p1; " +
                  "IF @@ROWCOUNT = 0 BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END; ";
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                cambio +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p3, @p5, @p6, @p4, GETDATE()); " +
                "COMMIT TRANSACTION; SELECT 1;";
            List<int> resultado = await db.Database.SqlQuery<int>(sql, envioOrigen, decisionActual ?? string.Empty, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA,
                CAMPO_HISTORIA_DECISION, Nulo(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim(), 50),
                string.IsNullOrWhiteSpace(decisionActual) ? DecisionesReenvio.SIN_DECIDIR : decisionActual.Trim(), observaciones ?? string.Empty)
                .ToListAsync().ConfigureAwait(false);
            return resultado.FirstOrDefault() == 1;
        }

        public async Task<bool> SustituirPorReenvioAsync(RegistroReenvioEnvio r, string decisionAnterior)
        {
            int filas = await db.Database.ExecuteSqlCommandAsync(
                $"UPDATE dbo.{TABLA} SET Decision = @p1, EnvioNuevo = @p2, Direccion = @p3, CodPostal = @p4, Poblacion = @p5, Provincia = @p6, " +
                "Telefono = @p7, Movil = @p8, Observaciones = @p9, IncluirPortes = @p10, Usuario = @p11, Fecha = GETDATE() " +
                "WHERE EnvioOrigen = @p0 AND Decision = @p12",
                r.EnvioOrigen, DecisionesReenvio.REENVIAR, (object)r.EnvioNuevo ?? DBNull.Value,
                Nulo(r.Direccion, 100), Nulo(r.CodPostal, 20), Nulo(r.Poblacion, 100), Nulo(r.Provincia, 100),
                Nulo(r.Telefono, 50), Nulo(r.Movil, 50), Nulo(r.Observaciones, 255), r.IncluirPortes,
                Nulo(string.IsNullOrWhiteSpace(r.Usuario) ? "NestoAPI" : r.Usuario.Trim(), 50), decisionAnterior).ConfigureAwait(false);
            return filas == 1;
        }

        private static object Nulo(string texto, int longitud)
        {
            if (texto == null)
            {
                return DBNull.Value;
            }
            string limpio = texto.Trim();
            return limpio.Length <= longitud ? limpio : limpio.Substring(0, longitud);
        }
    }

    /// <summary>NestoAPI#699: lo que el servicio de reenvíos necesita de la BD (sustituible en los tests).</summary>
    public interface IDatosReenviosEnvio
    {
        IRepositorioReenviosEnvio Reenvios { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int numero);
        Task<AgenciaTransporte> LeerAgenciaAsync(int agencia);
        /// <summary>El reembolso que el seguimiento le quitó al envío al pasar a devuelto (Sugerencia 544), o null.</summary>
        Task<decimal?> ReembolsoQuitadoPorDevueltoAsync(int envio);
        /// <param name="pedido">Sugerencia 1356 (19/11/26): solo los de ese pedido (null = todos los de la empresa).</param>
        Task<List<EnvioAgenciaListadoDTO>> LeerDevueltosEIncidentadosAsync(string empresa, DateTime desde, int? pedido);
        /// <summary>Sugerencia 1552: los incidentados (3) de la empresa, sin filtro de fecha (como GET api/EnviosAgencias/Incidentados).</summary>
        Task<List<EnvioAgenciaListadoDTO>> LeerIncidentadosAsync(string empresa);
        Task<Dictionary<int, short>> LeerEstadosAsync(IEnumerable<int> envios);
        void Anadir(EnviosAgencia envio);
        Task GuardarCambios();
        Task<T> EnTransaccion<T>(Func<Task<T>> cuerpo);
        /// <summary>Añade al pedido la línea de portes del reenvío (pendiente de facturar). Devuelve el importe.</summary>
        decimal AnadirLineaPortes(EnviosAgencia envio, string usuario);
    }

    public enum TipoResultadoReenvio
    {
        Correcto,
        NoEncontrado,
        /// <summary>400: falta el script, o datos incorrectos.</summary>
        Invalido,
        /// <summary>409: ya decidido, entregado o en un estado en el que no cabe.</summary>
        Conflicto
    }

    public class ResultadoReenvio
    {
        public TipoResultadoReenvio Tipo { get; set; }
        public string Mensaje { get; set; }
        public DecisionReenvioDTO Decision { get; set; }

        public static ResultadoReenvio Correcto(DecisionReenvioDTO d) => new ResultadoReenvio { Tipo = TipoResultadoReenvio.Correcto, Decision = d, Mensaje = d?.Mensaje };
        public static ResultadoReenvio NoEncontrado(int id) => new ResultadoReenvio { Tipo = TipoResultadoReenvio.NoEncontrado, Mensaje = $"No existe el envío {id}." };
        public static ResultadoReenvio Invalido(string m) => new ResultadoReenvio { Tipo = TipoResultadoReenvio.Invalido, Mensaje = m };
        public static ResultadoReenvio Conflicto(string m) => new ResultadoReenvio { Tipo = TipoResultadoReenvio.Conflicto, Mensaje = m };
    }

    public interface IServicioReenviosEnvio
    {
        Task<ResultadoReenvio> ReenviarAsync(int envioOrigen, ReenviarEnvioDTO datos, string usuario);
        /// <summary>
        /// Circuito de devoluciones («Cambiar decisión» de Abonar a Reenviar): el Reenviar de siempre, pero sustituyendo en la misma
        /// transacción la fila que sigue con <paramref name="decisionAnterior"/> (en vez de exigir que no haya ninguna).
        /// </summary>
        Task<ResultadoReenvio> ReenviarSustituyendoAsync(int envioOrigen, ReenviarEnvioDTO datos, string usuario, string decisionAnterior);
        Task<ResultadoReenvio> AbonarAsync(int envioOrigen, string usuario);
        /// <summary>Null si no está la tabla.</summary>
        /// <param name="pedido">Sugerencia 1356 (19/11/26): solo los de ese pedido (Nesto, pestaña Entrega); null = todos, como siempre.</param>
        /// <param name="soloVuelven">Sugerencia 1552: solo los devueltos y los incidentados marcados «vuelve» (o cuya caja ya ha
        /// vuelto); sin el script de «vuelve» se ignora (salen todos, como siempre).</param>
        Task<List<EnvioDevueltoDTO>> LeerDevueltosAsync(string empresa, int? pedido = null, bool soloVuelven = false);
        /// <summary>Sugerencia 1552: los incidentados de la empresa con su marca «vuelve» y lo apuntado para cuando llegue. Null sin la tabla de #699.</summary>
        Task<List<EnvioDevueltoDTO>> LeerIncidentadosConDecisionAsync(string empresa);
        /// <summary>
        /// Carlos 03/12/26 (NestoApp 2.30.0, seis «Reenviar» de David en un minuto): ¿es un INCIDENTADO sin la devolución a origen solicitada
        /// y cuya caja no ha vuelto (<see cref="ReglasVuelve.DevolucionSinSolicitar"/>)? False si no existe, si no es incidentado o sin el
        /// script de «vuelve» (nadie podría marcarlo: como antes).
        /// </summary>
        Task<bool> DevolucionSinSolicitarAsync(int envio);
    }

    /// <summary>
    /// NestoAPI#699 (corte 2, «Volver a enviar»): la agencia devuelve un envío (o lo deja incidentado) y alguien (almacén o
    /// vendedor) decide si el cliente lo sigue queriendo.
    /// <list type="bullet">
    /// <item><b>Reenviar</b>: un envío NUEVO del mismo pedido, clonado del devuelto (dirección y teléfonos corregibles), en
    /// Pendientes (etiqueta por imprimir, #870) y sin etiqueta: el almacén imprime su etiqueta y lo tramita cuando llega la caja. Sin abono, sin stock, sin
    /// picking ni factura. Portes solo si se pide (por defecto, no).</item>
    /// <item><b>Abonar</b>: solo queda la decisión; el abono lo hace el almacén con Copiar factura, como hoy.</item>
    /// </list>
    /// Cada envío tiene como mucho UNA decisión (EnviosAgenciaReenvios, fuera del EDMX): es la constancia y la estadística.
    /// </summary>
    public class ServicioReenviosEnvio : IServicioReenviosEnvio
    {
        /// <summary>Los devueltos e incidentados del listado: los de los últimos N días.</summary>
        public const int DIAS_LISTADO = 60;

        internal const string MENSAJE_SIN_TABLA = "Falta lanzar el script Scripts/Issue699_EnviosAgenciaReenvios.sql: " +
            "todavía no se pueden registrar reenvíos.";

        private readonly IDatosReenviosEnvio datos;
        private readonly RegistroPlazasAgencias plazas;
        private readonly Func<DateTime> hoy;
        private readonly IRepositorioEnviosHaVuelto haVuelto;
        private readonly IRepositorioEnviosVuelven vuelven;
        private readonly IRepositorioAbonosEnvio abonos;

        /// <param name="haVuelto">NestoAPI#870: las marcas de «ha vuelto» (null = sin ellas, como antes).</param>
        /// <param name="vuelven">Sugerencia 1552: las marcas «vuelve» de los incidentados (null = sin ellas, como antes).</param>
        /// <param name="abonos">Circuito de devoluciones (02/12/26): los abonos apuntados (null o sin la tabla = como antes).</param>
        public ServicioReenviosEnvio(IDatosReenviosEnvio datos, RegistroPlazasAgencias plazas, Func<DateTime> hoy = null,
            IRepositorioEnviosHaVuelto haVuelto = null, IRepositorioEnviosVuelven vuelven = null, IRepositorioAbonosEnvio abonos = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.plazas = plazas ?? throw new ArgumentNullException(nameof(plazas));
            this.hoy = hoy ?? (() => DateTime.Today);
            this.haVuelto = haVuelto;
            this.vuelven = vuelven;
            this.abonos = abonos;
        }

        /// <summary>
        /// Incidencia 1328: (envío original, reenvío, usuario) → copia al reenvío los pickings del original
        /// (<see cref="IRepositorioPickingsEnvio.CopiarAsync"/>). Sin él, el reenvío queda sin dato.
        /// </summary>
        internal Func<int, int, string, Task> CopiarPickings { get; set; }

        /// <summary>Solo los devueltos (4) y los incidentados (3) admiten decisión.</summary>
        internal static bool AdmiteDecision(EnviosAgencia envio) =>
            envio != null && (envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO || envio.Estado == Constantes.Agencias.ESTADO_INCIDENTADO);

        private async Task<ResultadoReenvio> Comprobar(int id, EnviosAgencia envio, string sustituye = null)
        {
            if (envio == null)
            {
                return ResultadoReenvio.NoEncontrado(id);
            }
            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return ResultadoReenvio.Conflicto($"El envío {id} ya está entregado: no hay nada que reenviar ni abonar.");
            }
            if (!AdmiteDecision(envio))
            {
                return ResultadoReenvio.Conflicto($"El envío {id} no está devuelto ni incidentado: solo se puede volver a enviar o " +
                    "abonar un envío que la agencia ha devuelto o tiene con incidencia.");
            }
            RegistroReenvioEnvio anterior = await datos.Reenvios.LeerAsync(id);
            if (anterior != null && (sustituye == null || anterior.Decision?.Trim() != sustituye))
            {
                return ResultadoReenvio.Conflicto(TextoYaDecidido(id, anterior));
            }
            if (anterior == null && sustituye != null)
            {
                return ResultadoReenvio.Conflicto($"El envío {id} ya no está decidido como «{sustituye}»: vuelva a cargar la lista.");
            }
            return null;
        }

        internal static string TextoYaDecidido(int id, RegistroReenvioEnvio anterior)
        {
            string quien = string.IsNullOrWhiteSpace(anterior.Usuario) ? string.Empty : $" ({anterior.Usuario.Trim()}, {anterior.Fecha:dd/MM/yyyy HH:mm})";
            return anterior.Decision == DecisionesReenvio.REENVIAR
                ? $"El envío {id} ya se volvió a enviar en el envío {anterior.EnvioNuevo}{quien}."
                : $"El envío {id} ya está marcado para abonar{quien}. Si el cliente lo quiere, rehaga el pedido con Copiar factura " +
                  "(«El cliente lo sigue queriendo: rehacer el pedido»).";
        }

        public Task<ResultadoReenvio> ReenviarAsync(int id, ReenviarEnvioDTO peticion, string usuario)
            => ReenviarAsync(id, peticion, usuario, null);

        public Task<ResultadoReenvio> ReenviarSustituyendoAsync(int id, ReenviarEnvioDTO peticion, string usuario, string decisionAnterior)
            => ReenviarAsync(id, peticion, usuario, string.IsNullOrWhiteSpace(decisionAnterior) ? null : decisionAnterior.Trim());

        private async Task<ResultadoReenvio> ReenviarAsync(int id, ReenviarEnvioDTO peticion, string usuario, string sustituye)
        {
            if (!datos.Reenvios.TablaDisponible())
            {
                return ResultadoReenvio.Invalido(MENSAJE_SIN_TABLA);
            }
            peticion = peticion ?? new ReenviarEnvioDTO();
            EnviosAgencia origen = await datos.LeerEnvioAsync(id);
            ResultadoReenvio error = await Comprobar(id, origen, sustituye);
            if (error != null)
            {
                return error;
            }

            var avisos = new List<string>();
            decimal reembolso = origen.Reembolso;
            if (reembolso <= 0m && origen.Estado == Constantes.Agencias.ESTADO_DEVUELTO)
            {
                // Sugerencia 544: al pasar a devuelto el seguimiento le quita el reembolso (no se cobrará). El reenvío tiene que
                // cobrar lo que no se cobró: se recupera de la historia del envío.
                decimal? quitado = await datos.ReembolsoQuitadoPorDevueltoAsync(id);
                if (quitado.HasValue && quitado.Value > 0m)
                {
                    reembolso = quitado.Value;
                    avisos.Add($"El reenvío lleva el reembolso de {reembolso:N2} € que se le quitó al envío {id} al venir devuelto.");
                }
            }

            EnviosAgencia nuevo = Clonar(origen, peticion, reembolso, hoy(), usuario);
            if (string.IsNullOrWhiteSpace(nuevo.Direccion) || string.IsNullOrWhiteSpace(nuevo.CodPostal))
            {
                return ResultadoReenvio.Invalido("Falta la dirección o el código postal del reenvío.");
            }
            string demasiadoLargo = CampoDemasiadoLargo(nuevo);
            if (demasiadoLargo != null)
            {
                return ResultadoReenvio.Invalido(demasiadoLargo);
            }

            // La plaza, fuera de la transacción (GLS puede tardar hasta 15 s). Mismo CP: la del envío devuelto.
            IPlazaYCodigoBarrasAgencia agencia = plazas.Soporta(nuevo.Agencia) ? plazas.Para(nuevo.Agencia) : null;
            bool cambiaCp = !string.Equals(origen.CodPostal?.Trim(), nuevo.CodPostal?.Trim(), StringComparison.OrdinalIgnoreCase);
            if (agencia != null && (cambiaCp || string.IsNullOrWhiteSpace(origen.Nemonico)))
            {
                PlazaAgencia plaza = await agencia.CalcularPlazaAsync(nuevo.CodPostal, nuevo.Pais) ?? PlazaAgencia.Vacia();
                if (!plaza.EsVacia)
                {
                    nuevo.Nemonico = plaza.Nemonico;
                    nuevo.NombrePlaza = plaza.Nombre;
                    nuevo.TelefonoPlaza = PlazaAgencia.RecortarTelefono(plaza.Telefono);
                    nuevo.EmailPlaza = plaza.Email;
                }
                else if (cambiaCp && agencia.PlazaConsultaLaAgencia)
                {
                    avisos.Add($"La agencia no ha dado la plaza del CP {nuevo.CodPostal}: el envío se graba sin plaza.");
                    nuevo.Nemonico = nuevo.NombrePlaza = nuevo.TelefonoPlaza = nuevo.EmailPlaza = string.Empty;
                }
            }
            AgenciaTransporte filaAgencia = agencia != null ? await datos.LeerAgenciaAsync(nuevo.Agencia) : null;

            decimal portes = 0m;
            bool insertado = false;
            try
            {
                await datos.EnTransaccion(async () =>
                {
                    datos.Anadir(nuevo);
                    await datos.GuardarCambios();
                    if (agencia != null)
                    {
                        string codigo = agencia.CalcularCodigoBarras(nuevo, filaAgencia?.PrefijoCodigoBarras);
                        if (codigo == null)
                        {
                            throw new SinCodigoBarrasReenvioException(nuevo.Agencia);
                        }
                        nuevo.CodigoBarras = codigo;
                    }
                    if (peticion.IncluirPortes && nuevo.Pedido.HasValue)
                    {
                        portes = datos.AnadirLineaPortes(nuevo, usuario);
                    }
                    await datos.GuardarCambios();
                    var registro = new RegistroReenvioEnvio
                    {
                        EnvioOrigen = id,
                        Decision = DecisionesReenvio.REENVIAR,
                        EnvioNuevo = nuevo.Numero,
                        Direccion = nuevo.Direccion,
                        CodPostal = nuevo.CodPostal,
                        Poblacion = nuevo.Poblacion,
                        Provincia = nuevo.Provincia,
                        Telefono = nuevo.Telefono,
                        Movil = nuevo.Movil,
                        Observaciones = nuevo.Observaciones,
                        IncluirPortes = peticion.IncluirPortes && nuevo.Pedido.HasValue,
                        Usuario = usuario
                    };
                    // Circuito de devoluciones: de Abonar a Reenviar, la fila se sustituye en la misma transacción.
                    insertado = sustituye == null
                        ? await datos.Reenvios.InsertarAsync(registro)
                        : await datos.Reenvios.SustituirPorReenvioAsync(registro, sustituye);
                    if (!insertado)
                    {
                        // Otra sesión ha decidido a la vez: se deshace todo (el envío nuevo y los portes).
                        throw new DecisionYaTomadaException();
                    }
                    return true;
                });
            }
            catch (DecisionYaTomadaException)
            {
                RegistroReenvioEnvio anterior = await datos.Reenvios.LeerAsync(id);
                return ResultadoReenvio.Conflicto(anterior != null ? TextoYaDecidido(id, anterior) : $"El envío {id} ya tiene una decisión.");
            }
            catch (SinCodigoBarrasReenvioException ex)
            {
                return ResultadoReenvio.Invalido(ex.Message);
            }

            // Incidencia 1328: el reenvío lleva la misma caja que el original, así que los mismos pickings (nunca lanza).
            if (CopiarPickings != null)
            {
                try
                {
                    await CopiarPickings(origen.Numero, nuevo.Numero, usuario);
                }
                catch (Exception ex)
                {
                    try
                    {
                        ElmahHelper.Log(new Exception($"[Pickings del envío, incidencia 1328] Reenvío {nuevo.Numero} del {origen.Numero}: {ex.Message}", ex));
                    }
                    catch
                    {
                        // El registro nunca rompe el reenvío.
                    }
                }
            }

            if (peticion.IncluirPortes && !nuevo.Pedido.HasValue)
            {
                avisos.Add("El envío no tiene pedido: no se han añadido portes.");
            }
            bool cajaYaAqui = await CajaHaVueltoAsync(origen.Numero);
            return ResultadoReenvio.Correcto(new DecisionReenvioDTO
            {
                EnvioOrigen = id,
                Pedido = origen.Pedido,
                Decision = DecisionesReenvio.REENVIAR,
                EnvioNuevo = nuevo.Numero,
                CodigoBarras = nuevo.CodigoBarras?.Trim(),
                PortesIncluidos = portes > 0m,
                Reembolso = nuevo.Reembolso,
                Avisos = avisos,
                Mensaje = TextoReenvioCreado(nuevo.Numero, origen.Numero, cajaYaAqui)
            });
        }

        /// <summary>NestoAPI#870: el mensaje del reenvío recién creado, según la caja haya vuelto ya o no.</summary>
        internal static string TextoReenvioCreado(int envioNuevo, int envioOrigen, bool cajaYaAqui) => cajaYaAqui
            ? $"Envío nuevo {envioNuevo} creado en Pendientes (etiqueta por imprimir). La caja del envío {envioOrigen} ya ha vuelto al " +
              "almacén: puede imprimir su etiqueta."
            : $"Envío nuevo {envioNuevo} creado en Pendientes (etiqueta por imprimir): imprima la etiqueta cuando la caja " +
              $"del envío {envioOrigen} esté de vuelta en el almacén; hasta entonces no se tramita. Al llegar, léala en Ariadna " +
              "(«Ha vuelto un paquete») o pulse «Ya está aquí» en Agencias › Devueltos.";

        /// <summary>NestoAPI#870: best-effort (sin la tabla o si falla, false).</summary>
        private async Task<bool> CajaHaVueltoAsync(int envio)
        {
            try
            {
                return haVuelto != null && haVuelto.TablaDisponible() && await haVuelto.LeerAsync(envio) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<ResultadoReenvio> AbonarAsync(int id, string usuario)
        {
            if (!datos.Reenvios.TablaDisponible())
            {
                return ResultadoReenvio.Invalido(MENSAJE_SIN_TABLA);
            }
            EnviosAgencia origen = await datos.LeerEnvioAsync(id);
            ResultadoReenvio error = await Comprobar(id, origen);
            if (error != null)
            {
                return error;
            }
            bool insertado = await datos.Reenvios.InsertarAsync(new RegistroReenvioEnvio
            {
                EnvioOrigen = id,
                Decision = DecisionesReenvio.ABONAR,
                Usuario = usuario
            });
            if (!insertado)
            {
                RegistroReenvioEnvio anterior = await datos.Reenvios.LeerAsync(id);
                return ResultadoReenvio.Conflicto(anterior != null ? TextoYaDecidido(id, anterior) : $"El envío {id} ya tiene una decisión.");
            }
            return ResultadoReenvio.Correcto(new DecisionReenvioDTO
            {
                EnvioOrigen = id,
                Pedido = origen.Pedido,
                Decision = DecisionesReenvio.ABONAR,
                Mensaje = "Marcado para abonar: hágalo con Copiar factura (abono + rehacer si hiciera falta)."
            });
        }

        public async Task<bool> DevolucionSinSolicitarAsync(int envio)
        {
            if (vuelven == null || !vuelven.TablaDisponible())
            {
                return false;
            }
            EnviosAgencia origen = await datos.LeerEnvioAsync(envio);
            if (origen == null || origen.Estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return false;
            }
            bool vuelve = await vuelven.LeerAsync(envio) != null;
            bool haVueltoYa = haVuelto != null && haVuelto.TablaDisponible() && await haVuelto.LeerAsync(envio) != null;
            return ReglasVuelve.DevolucionSinSolicitar(origen.Estado, vuelve, haVueltoYa);
        }

        public async Task<List<EnvioDevueltoDTO>> LeerDevueltosAsync(string empresa, int? pedido = null, bool soloVuelven = false)
        {
            if (!datos.Reenvios.TablaDisponible())
            {
                return null;
            }
            DateTime desde = hoy().Date.AddDays(-DIAS_LISTADO);
            List<EnvioAgenciaListadoDTO> envios = await datos.LeerDevueltosEIncidentadosAsync(empresa, desde, pedido);
            // Circuito de devoluciones (02/12/26): lo de antes de la ventana solo sigue si está pendiente (LA REGLA).
            List<EnvioDevueltoDTO> lista = (await ConDecisiones(envios)).Where(d => ReglaDevueltosSinLimite.Sale(d, desde)).ToList();
            // Sugerencia 1552: sin el script de «vuelve» nadie puede marcar, así que no se esconde nada (como siempre).
            bool hayMarcas = vuelven != null && vuelven.TablaDisponible();
            return soloVuelven && hayMarcas ? lista.Where(ReglasVuelve.SaleEnDevueltos).ToList() : lista;
        }

        public async Task<List<EnvioDevueltoDTO>> LeerIncidentadosConDecisionAsync(string empresa)
        {
            if (!datos.Reenvios.TablaDisponible())
            {
                return null;
            }
            return await ConDecisiones(await datos.LeerIncidentadosAsync(empresa));
        }

        /// <summary>El listado con la decisión de #699, la marca de #870 y la marca «vuelve» (sugerencia 1552) de cada envío.</summary>
        private async Task<List<EnvioDevueltoDTO>> ConDecisiones(List<EnvioAgenciaListadoDTO> envios)
        {
            envios = envios ?? new List<EnvioAgenciaListadoDTO>();
            Dictionary<int, RegistroReenvioEnvio> decisiones = await datos.Reenvios.LeerAsync(envios.Select(e => e.Numero));
            Dictionary<int, short> estadosNuevos = await datos.LeerEstadosAsync(
                decisiones.Values.Where(d => d.EnvioNuevo.HasValue).Select(d => d.EnvioNuevo.Value));
            Dictionary<int, RegistroHaVuelto> vueltas = haVuelto != null && haVuelto.TablaDisponible()
                ? await haVuelto.LeerAsync(envios.Select(e => e.Numero))
                : null;
            Dictionary<int, RegistroVuelve> marcasVuelve = vuelven != null && vuelven.TablaDisponible()
                ? await vuelven.LeerAsync(envios.Select(e => e.Numero))
                : null;
            Dictionary<int, List<RegistroAbonoEnvio>> filasAbono = abonos != null && abonos.TablaDisponible()
                ? await abonos.LeerAsync(envios.Select(e => e.Numero))
                : null;
            return Combinar(envios, decisiones, estadosNuevos, vueltas, marcasVuelve, filasAbono);
        }

        internal static List<EnvioDevueltoDTO> Combinar(IEnumerable<EnvioAgenciaListadoDTO> envios,
            IDictionary<int, RegistroReenvioEnvio> decisiones, IDictionary<int, short> estadosNuevos)
            => Combinar(envios, decisiones, estadosNuevos, null);

        /// <param name="vueltas">NestoAPI#870: las marcas de «ha vuelto» por envío (null = sin la tabla: nada esperando la caja).</param>
        internal static List<EnvioDevueltoDTO> Combinar(IEnumerable<EnvioAgenciaListadoDTO> envios,
            IDictionary<int, RegistroReenvioEnvio> decisiones, IDictionary<int, short> estadosNuevos, IDictionary<int, RegistroHaVuelto> vueltas)
            => Combinar(envios, decisiones, estadosNuevos, vueltas, null);

        /// <param name="marcasVuelve">Sugerencia 1552: las marcas «vuelve» por envío (null = sin la tabla: ninguno marcado).</param>
        internal static List<EnvioDevueltoDTO> Combinar(IEnumerable<EnvioAgenciaListadoDTO> envios,
            IDictionary<int, RegistroReenvioEnvio> decisiones, IDictionary<int, short> estadosNuevos, IDictionary<int, RegistroHaVuelto> vueltas,
            IDictionary<int, RegistroVuelve> marcasVuelve)
            => Combinar(envios, decisiones, estadosNuevos, vueltas, marcasVuelve, null);

        /// <param name="filasAbono">Circuito de devoluciones (02/12/26): los abonos apuntados por envío (null = sin la tabla: «Abonar» se
        /// resuelve como antes, con la caja).</param>
        internal static List<EnvioDevueltoDTO> Combinar(IEnumerable<EnvioAgenciaListadoDTO> envios,
            IDictionary<int, RegistroReenvioEnvio> decisiones, IDictionary<int, short> estadosNuevos, IDictionary<int, RegistroHaVuelto> vueltas,
            IDictionary<int, RegistroVuelve> marcasVuelve, IDictionary<int, List<RegistroAbonoEnvio>> filasAbono)
        {
            var resultado = new List<EnvioDevueltoDTO>();
            foreach (EnvioAgenciaListadoDTO e in envios ?? Enumerable.Empty<EnvioAgenciaListadoDTO>())
            {
                EnvioDevueltoDTO d = CopiarListado(e);
                if (decisiones != null && decisiones.TryGetValue(e.Numero, out RegistroReenvioEnvio decision))
                {
                    d.Decision = decision.Decision?.Trim();
                    d.EnvioNuevo = decision.EnvioNuevo;
                    d.EnvioAnulado = decision.EnvioAnulado;
                    d.PortesIncluidos = decision.IncluirPortes;
                    d.UsuarioDecision = decision.Usuario?.Trim();
                    d.FechaDecision = decision.Fecha;
                    if (decision.EnvioNuevo.HasValue && estadosNuevos != null && estadosNuevos.TryGetValue(decision.EnvioNuevo.Value, out short estado))
                    {
                        d.EstadoEnvioNuevo = estado;
                        d.EnvioNuevoConEtiqueta = estado >= Constantes.Agencias.ESTADO_TRAMITADO;
                    }
                }
                else
                {
                    d.Decision = DecisionesReenvio.SIN_DECIDIR;
                }
                if (vueltas != null)
                {
                    if (vueltas.TryGetValue(e.Numero, out RegistroHaVuelto vuelta))
                    {
                        d.HaVuelto = true;
                        d.FechaHaVuelto = vuelta.Fecha;
                        d.UsuarioHaVuelto = vuelta.Usuario?.Trim();
                        d.ComoHaVuelto = vuelta.Como?.Trim();
                    }
                    d.ReenvioEsperandoCaja = !d.HaVuelto && d.Decision == DecisionesReenvio.REENVIAR && d.EnvioNuevo.HasValue
                        && d.EstadoEnvioNuevo.HasValue && d.EstadoEnvioNuevo.Value < Constantes.Agencias.ESTADO_TRAMITADO;
                }
                if (marcasVuelve != null && marcasVuelve.TryGetValue(e.Numero, out RegistroVuelve marca))
                {
                    d.Vuelve = true;
                    d.FechaVuelve = marca.Fecha;
                    d.UsuarioVuelve = marca.Usuario?.Trim();
                }
                if (filasAbono != null)
                {
                    ReglasAbonoEnvio.Aplicar(d, filasAbono.TryGetValue(e.Numero, out List<RegistroAbonoEnvio> suyas)
                        ? ReglasAbonoEnvio.Resumir(suyas) : null);
                }
                resultado.Add(d);
            }
            // Primero lo que falta decidir; dentro, lo más reciente arriba.
            return resultado
                .OrderBy(d => d.Decision == DecisionesReenvio.SIN_DECIDIR ? 0 : 1)
                .ThenByDescending(d => d.Fecha)
                .ThenByDescending(d => d.Numero)
                .ToList();
        }

        private static EnvioDevueltoDTO CopiarListado(EnvioAgenciaListadoDTO e)
        {
            var d = new EnvioDevueltoDTO();
            foreach (System.Reflection.PropertyInfo p in typeof(EnvioAgenciaListadoDTO).GetProperties())
            {
                if (p.CanRead && p.CanWrite)
                {
                    p.SetValue(d, p.GetValue(e));
                }
            }
            return d;
        }

        /// <summary>
        /// El envío nuevo: mismo pedido, cliente, contacto, agencia, bultos, peso, servicio, horario, retorno, reembolso, nombre y
        /// vendedor; la dirección y los teléfonos, los corregidos si vienen. En curso, con fecha de hoy y sin código de barras ni
        /// estado de la agencia, como un envío recién creado.
        /// </summary>
        internal static EnviosAgencia Clonar(EnviosAgencia o, ReenviarEnvioDTO c, decimal reembolso, DateTime hoy, string usuario)
        {
            var n = new EnviosAgencia
            {
                Empresa = o.Empresa,
                Agencia = o.Agencia,
                Cliente = o.Cliente,
                Contacto = o.Contacto,
                Pedido = o.Pedido,
                // NestoAPI#870 (novedad 1280, 16/11/26): nace PENDIENTE (etiqueta por imprimir), no en curso. En curso, «Tramitar
                // todos» se llevó el 250950 (reenvío del 250875 incidentado, con el paquete aún en CTT) y salió en el manifiesto sin
                // estar aquí. En Pendientes solo pasa a en curso al imprimir su etiqueta, que se imprime con la caja en la mano.
                Estado = (short)Constantes.Agencias.ESTADO_PENDIENTE,
                Fecha = hoy.Date,
                FechaEntrega = hoy.Date.AddDays(1),
                Servicio = o.Servicio,
                Horario = o.Horario,
                Bultos = o.Bultos,
                Retorno = o.Retorno,
                Nombre = o.Nombre,
                Direccion = Corregido(c.Direccion, o.Direccion),
                CodPostal = Corregido(c.CodPostal, o.CodPostal),
                Poblacion = Corregido(c.Poblacion, o.Poblacion),
                Provincia = Corregido(c.Provincia, o.Provincia),
                Pais = o.Pais,
                Telefono = Corregido(c.Telefono, o.Telefono),
                Movil = Corregido(c.Movil, o.Movil),
                Email = o.Email,
                Observaciones = Corregido(c.Observaciones, o.Observaciones),
                Atencion = o.Atencion,
                Reembolso = reembolso,
                Vendedor = o.Vendedor,
                ImporteGasto = o.ImporteGasto,
                ImporteAsegurado = o.ImporteAsegurado,
                Peso = o.Peso,
                Nemonico = o.Nemonico,
                NombrePlaza = o.NombrePlaza,
                TelefonoPlaza = o.TelefonoPlaza,
                EmailPlaza = o.EmailPlaza,
                CodigoBarras = string.Empty,
                Usuario = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario,
                FechaModificacion = DateTime.Now
            };
            // Como el POST, el PUT y DesdePedido: CP canónico (#596) y textos libres recortados.
            n.CodPostal = EnviosAgenciasController.CodigoPostalEnvio(n.CodPostal, Direcciones.CodigoPostal.PaisIso(n.Pais));
            EnviosAgenciasController.RecortarTextosLibres(n);
            // NestoAPI#778: el reembolso del reparto propio nace pagado (lo cobra el repartidor).
            RepartoPropio.ReembolsoRepartoPropio.AplicarFechaPago(n);
            return n;
        }

        /// <summary>Las columnas de EnviosAgencia: un texto más largo reventaría al grabar.</summary>
        internal static string CampoDemasiadoLargo(EnviosAgencia e)
        {
            var limites = new (string Nombre, string Valor, int Maximo)[]
            {
                ("La dirección", e.Direccion, 80),
                ("El código postal", e.CodPostal, 20),
                ("La población", e.Poblacion, 80),
                ("La provincia", e.Provincia, 80),
                ("El teléfono", e.Telefono, 15),
                ("El móvil", e.Movil, 15)
            };
            foreach (var l in limites)
            {
                if (l.Valor != null && l.Valor.Length > l.Maximo)
                {
                    return $"{l.Nombre} no puede pasar de {l.Maximo} caracteres.";
                }
            }
            return null;
        }

        private static string Corregido(string corregido, string original) => corregido != null ? corregido.Trim() : original;

        /// <summary>El valor que deja en la historia ModificarDatos («147,09 €», en castellano) a número.</summary>
        internal static decimal? LeerImporteHistoria(string valor)
        {
            if (string.IsNullOrWhiteSpace(valor))
            {
                return null;
            }
            string limpio = valor.Replace("€", string.Empty).Replace(" ", " ").Trim();
            return decimal.TryParse(limpio, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, new CultureInfo("es-ES"), out decimal importe)
                ? importe
                : (decimal?)null;
        }

        private sealed class DecisionYaTomadaException : Exception
        {
        }

        private sealed class SinCodigoBarrasReenvioException : Exception
        {
            public SinCodigoBarrasReenvioException(int agencia)
                : base($"La agencia {agencia} no tiene prefijo de código de barras: no se puede crear el reenvío.")
            {
            }
        }
    }

    /// <summary>NestoAPI#699: los datos del servicio de reenvíos contra la BD.</summary>
    public class DatosReenviosEnvioEF : IDatosReenviosEnvio
    {
        private readonly NVEntities db;
        private readonly IAmbitoTransaccion transaccion;
        private readonly Func<GestorPedidosVenta> gestorPedidos;

        public DatosReenviosEnvioEF(NVEntities db, IRepositorioReenviosEnvio reenvios = null, IAmbitoTransaccion transaccion = null,
            Func<GestorPedidosVenta> gestorPedidos = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            Reenvios = reenvios ?? new RepositorioReenviosEnvio(db);
            this.transaccion = transaccion ?? new AmbitoTransaccionDb();
            this.gestorPedidos = gestorPedidos ?? (() => new GestorPedidosVenta(new ServicioPedidosVenta()));
        }

        public IRepositorioReenviosEnvio Reenvios { get; }

        // Where + ToListAsync (no FindAsync): el envío se lee fresco, sin el que pudiera tener ya el contexto.
        public async Task<EnviosAgencia> LeerEnvioAsync(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync()).FirstOrDefault();

        public async Task<AgenciaTransporte> LeerAgenciaAsync(int agencia)
            => (await db.AgenciasTransportes.AsNoTracking().Where(a => a.Numero == agencia).ToListAsync()).FirstOrDefault();

        public async Task<decimal?> ReembolsoQuitadoPorDevueltoAsync(int envio)
        {
            string observaciones = TramitacionEnviosService.OBSERVACIONES_REEMBOLSO_DEVUELTO;
            List<EnvioHistoria> filas = await db.EnviosHistorias.AsNoTracking()
                .Where(h => h.NumeroEnvio == envio && h.Campo == "Reembolso" && h.Observaciones != null && h.Observaciones.Contains(observaciones))
                .OrderByDescending(h => h.FechaModificacion).ThenByDescending(h => h.Numero)
                .ToListAsync();
            return ServicioReenviosEnvio.LeerImporteHistoria(filas.FirstOrDefault()?.ValorAnterior);
        }

        public async Task<List<EnvioAgenciaListadoDTO>> LeerDevueltosEIncidentadosAsync(string empresa, DateTime desde, int? pedido)
        {
            // Más los que la agencia acabó entregando tras decidir reenviarlos: ya no están devueltos ni incidentados, pero el
            // almacén tiene que ver que su reenvío se anuló.
            List<int> entregados = await Reenvios.LeerOrigenesConDecisionAsync(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA);
            IQueryable<EnviosAgencia> consulta = db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Fecha >= desde
                    && (e.Estado == Constantes.Agencias.ESTADO_DEVUELTO || e.Estado == Constantes.Agencias.ESTADO_INCIDENTADO
                        || entregados.Contains(e.Numero)));
            if (pedido.HasValue)
            {
                // Sugerencia 1356: desde el pedido, solo los suyos (antes Nesto bajaba los 60 días y filtraba).
                int numeroPedido = pedido.Value;
                consulta = consulta.Where(e => e.Pedido == numeroPedido);
            }
            List<EnvioAgenciaListadoDTO> envios = await EnviosAgenciasController.ProyectarListado(consulta).ToListAsync();

            // Circuito de devoluciones (02/12/26): lo pendiente de antes de la ventana entra por las tablas pequeñas y se lee por la clave.
            List<int> pendientes = await LeerPendientesSeguro();
            if (pendientes.Count > 0)
            {
                IQueryable<EnviosAgencia> antiguos = db.EnviosAgencias.Where(e => pendientes.Contains(e.Numero) && e.Empresa == empresa && e.Fecha < desde);
                if (pedido.HasValue)
                {
                    int numeroPedido = pedido.Value;
                    antiguos = antiguos.Where(e => e.Pedido == numeroPedido);
                }
                HashSet<int> ya = new HashSet<int>(envios.Select(e => e.Numero));
                envios.AddRange((await EnviosAgenciasController.ProyectarListado(antiguos).ToListAsync()).Where(e => !ya.Contains(e.Numero)));
            }
            return envios;
        }

        /// <summary>Lo pendiente sin límite de fecha; si no se puede leer, ELMAH y la ventana de siempre.</summary>
        private async Task<List<int>> LeerPendientesSeguro()
        {
            try
            {
                return await new LectorDevueltosPendientes(db).LeerAsync() ?? new List<int>();
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"[Circuito de devoluciones] No se ha podido leer lo pendiente de antes de {ServicioReenviosEnvio.DIAS_LISTADO} días " +
                        $"para Devueltos: {ex.Message}. Sale solo la ventana de siempre.", ex));
                }
                catch
                {
                    // nunca romper la lista
                }
                return new List<int>();
            }
        }

        public Task<List<EnvioAgenciaListadoDTO>> LeerIncidentadosAsync(string empresa)
            => EnviosAgenciasController.ProyectarListado(db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Estado == Constantes.Agencias.ESTADO_INCIDENTADO)
                .OrderByDescending(e => e.Fecha))
                .ToListAsync();

        public async Task<Dictionary<int, short>> LeerEstadosAsync(IEnumerable<int> envios)
        {
            List<int> numeros = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0)
            {
                return new Dictionary<int, short>();
            }
            var filas = await db.EnviosAgencias.AsNoTracking().Where(e => numeros.Contains(e.Numero))
                .Select(e => new { e.Numero, e.Estado }).ToListAsync();
            return filas.ToDictionary(f => f.Numero, f => f.Estado);
        }

        public void Anadir(EnviosAgencia envio) => db.EnviosAgencias.Add(envio);

        public Task GuardarCambios() => db.SaveChangesAsync();

        public Task<T> EnTransaccion<T>(Func<Task<T>> cuerpo) => transaccion.EjecutarAsync(db, cuerpo);

        /// <summary>
        /// La línea de portes como la del picking (<see cref="Models.Picking.GeneradorPortes"/>): cuenta e importe según el CP
        /// del reenvío, en curso y sin picking, para que se facture con el pedido.
        /// </summary>
        public decimal AnadirLineaPortes(EnviosAgencia envio, string usuario)
        {
            bool esProvincial = GestorPortes.EsProvincial(envio.CodPostal);
            string cuenta = esProvincial ? Constantes.Cuentas.CUENTA_PORTES_ONTIME : Constantes.Cuentas.CUENTA_PORTES_CEX;
            decimal portes = esProvincial ? Constantes.Portes.Provincial(DateTime.Today) : Constantes.Portes.PENINSULAR;
            // La empresa del envío puede ser la de la agencia (la espejo); la línea va en la del pedido.
            string empresaPedido = EmpresaDelPedido(envio);
            LinPedidoVta linea = gestorPedidos().CrearLineaVta(empresaPedido, envio.Pedido.Value,
                PedidosVentaController.TIPO_LINEA_CUENTA_CONTABLE, cuenta, 1, portes, UsuarioSinDominio(usuario));
            _ = db.LinPedidoVtas.Add(linea);
            return portes;
        }

        /// <summary>CrearLineaVta le antepone el dominio: «NUEVAVISION\Alfredo» llega como «Alfredo».</summary>
        internal static string UsuarioSinDominio(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return string.Empty;
            }
            int barra = usuario.LastIndexOf('\\');
            return (barra >= 0 ? usuario.Substring(barra + 1) : usuario).Trim();
        }

        private string EmpresaDelPedido(EnviosAgencia envio)
        {
            int pedido = envio.Pedido.Value;
            List<string> empresas = db.CabPedidoVtas.AsNoTracking().Where(c => c.Número == pedido).Select(c => c.Empresa).ToList();
            string propia = empresas.FirstOrDefault(e => e?.Trim() == envio.Empresa?.Trim());
            return (propia ?? empresas.FirstOrDefault() ?? envio.Empresa)?.Trim();
        }
    }
}
