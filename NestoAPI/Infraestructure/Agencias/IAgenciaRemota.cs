using System.Collections.Generic;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Agencias.Innovatrans;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Datos de un envío a tramitar con una agencia remota, independientes de la agencia concreta.
    /// Cada estrategia (<see cref="IAgenciaRemota"/>) los traduce a su propio formato. El
    /// <see cref="Reembolso"/> usa el centinela de EnviosAgencia (&lt; 0 = no cobrar). Las dimensiones
    /// son opcionales: si vienen a 0, la estrategia aplica un tamaño estándar.
    /// </summary>
    public class DatosEnvioRemoto
    {
        /// <summary>NestoAPI#739: EnviosAgencia.Numero. El reparto propio numera sus bultos con él (RP{envío}-{N}); las agencias de fuera lo ignoran.</summary>
        public int NumeroEnvio { get; set; }
        public string Referencia { get; set; }
        public string Nombre { get; set; }
        public string Telefono { get; set; }
        public string Movil { get; set; }
        /// <summary>NestoAPI#493: email del destinatario para los avisos de la agencia (entrega prevista, entrega hoy, incidencia, punto de recogida). CTT lo usa; Innovatrans lo ignora.</summary>
        public string Email { get; set; }
        public string CodigoPostal { get; set; }
        /// <summary>
        /// NestoAPI#596: EnviosAgencia.Pais tal cual (34 España, 351 Portugal; 0 = no informado). CTT lo
        /// usa para saber que es Portugal aunque el CP venga en otro formato; Innovatrans lo ignora (su
        /// país va en la petición de DataTrans).
        /// </summary>
        public int Pais { get; set; }
        public string Poblacion { get; set; }
        public string Direccion { get; set; }
        public decimal Peso { get; set; }
        public int Bultos { get; set; }
        public decimal Reembolso { get; set; }
        public string Observaciones { get; set; }
        public decimal Largo { get; set; }
        public decimal Alto { get; set; }
        public decimal Ancho { get; set; }
        /// <summary>
        /// NestoAPI#505: EnviosAgencia.Servicio tal cual (cada agencia tiene sus códigos). CTT: 0 o 48 =
        /// 48 h (defecto), 24 = urgente forzado a mano. Innovatrans lo ignora (su servicio va por CP).
        /// </summary>
        public short Servicio { get; set; }
        /// <summary>
        /// NestoAPI#494: EnviosAgencia.Retorno tal cual (cada agencia tiene sus tipos). CTT: 0 = sin
        /// retorno, 1 = envío con retorno (adicional RET), 2 = recogida en origen (el remitente es el
        /// cliente/proveedor y el destinatario nuestro almacén). Innovatrans lo ignora.
        /// </summary>
        public short Retorno { get; set; }
        /// <summary>NestoAPI#494: día pedido para la recogida (EnviosAgencia.Fecha). Si es pasado, hoy.</summary>
        public System.DateTime? FechaRecogida { get; set; }
        /// <summary>NestoAPI#831: EnviosAgencia.FechaEntrega. En el reparto propio es el día de reparto (el que lleva su etiqueta).</summary>
        public System.DateTime? FechaEntrega { get; set; }

        /// <summary>
        /// Los datos remotos de un envío de nuestra BD, tal cual están grabados. Un único mapeo para
        /// /Modificar (#317, dirección) y ModificarDatos (NestoAPI#597, retorno/reembolso/servicio).
        /// </summary>
        public static DatosEnvioRemoto DesdeEnvio(EnviosAgencia envio) => new DatosEnvioRemoto
        {
            NumeroEnvio = envio.Numero,
            Referencia = envio.Pedido?.ToString(),
            Nombre = envio.Nombre?.Trim(),
            Telefono = envio.Telefono?.Trim(),
            Movil = envio.Movil?.Trim(),
            Email = envio.Email?.Trim(),
            CodigoPostal = envio.CodPostal?.Trim(),
            Pais = envio.Pais,
            Poblacion = envio.Poblacion?.Trim(),
            Direccion = envio.Direccion?.Trim(),
            Peso = envio.Peso,
            Bultos = envio.Bultos,
            Reembolso = envio.Reembolso,
            Observaciones = envio.Observaciones?.Trim(),
            Servicio = envio.Servicio,
            Retorno = envio.Retorno,
            FechaRecogida = envio.Fecha,
            FechaEntrega = envio.FechaEntrega
        };
    }

    /// <summary>
    /// Resultado de tramitar un envío con la agencia remota: el albarán que asigna la agencia, los
    /// bultos y la etiqueta (ZPL para la Zebra). <see cref="Exito"/> false trae el <see cref="Error"/>.
    /// </summary>
    public class ResultadoTramitacionRemota
    {
        public bool Exito { get; set; }
        public string Albaran { get; set; }
        public int Bultos { get; set; }
        public EtiquetaDataTrans Etiqueta { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Resultado de una operación remota sin etiqueta (hoy: anular un envío, #316). Si
    /// <see cref="Exito"/> es false, <see cref="Error"/> trae el motivo DE LA AGENCIA tal cual
    /// (p. ej. "excedido el tiempo de borrado" cuando la ventana de edición del día ya cerró):
    /// el usuario necesita saber que llegó tarde y que toca abrir incidencia con la agencia.
    /// </summary>
    public class ResultadoOperacionRemota
    {
        public bool Exito { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Estado de seguimiento de un envío, NORMALIZADO e independiente de la agencia. Los valores
    /// coinciden con <c>EnviosAgencia.Estado</c> (#247), de modo que persistir es un cast directo
    /// (sin mapas ni switches): <c>envio.Estado = (short)seguimiento.Estado</c>.
    /// </summary>
    public enum EstadoEnvioSeguimiento : short
    {
        // NestoAPI#264: la agencia no pudo determinar el estado (p. ej. GLS devuelve "no se encuentra la
        // expedición": uid de seguimiento incorrecta, o envío aún no registrado en la agencia). NO es un
        // estado real y NUNCA debe persistirse: AplicarSeguimiento lo trata como "sin cambio" para no
        // pisar un Incidentado/Entregado existente con un Tramitado falso. Valor fuera del rango 0-4.
        Desconocido = -1,
        EnCurso = 0,
        Tramitado = 1,
        Entregado = 2,
        Incidentado = 3,
        // Devuelto a origen: la agencia no pudo entregar y el paquete ha vuelto. Terminal y distinto
        // de Entregado (no llegó al cliente) y de Incidentado (eso es un problema aún en curso).
        Devuelto = 4
    }

    /// <summary>
    /// Resultado de consultar el seguimiento de un envío en la agencia, ya traducido al modelo común.
    /// Cada agencia interpreta SU propio servicio (códigos/estados/incidencias) y devuelve esto;
    /// el job y la persistencia no saben de agencias. <see cref="FechaEntrega"/> solo viene informada
    /// cuando hay entrega real; <see cref="Detalle"/> es el texto de la agencia (auditoría/diagnóstico).
    /// </summary>
    public class SeguimientoEnvioRemoto
    {
        public EstadoEnvioSeguimiento Estado { get; set; }
        public System.DateTime? FechaEntrega { get; set; }
        public string Detalle { get; set; }
    }

    /// <summary>
    /// SEGUIMIENTO remoto de una agencia (solo lectura): consultar el estado de un envío por su albarán.
    /// Lo cumplen tanto las agencias con tramitación server-side (Innovatrans) como las que SOLO
    /// exponen seguimiento (GLS/ASM, vía su web de tracking). Interfaz separado de la tramitación para
    /// que una agencia que solo sigue (GLS) no tenga que implementar Insertar/Reimprimir.
    /// </summary>
    public interface ISeguimientoAgenciaRemota
    {
        /// <summary>Consulta el seguimiento del envío (por su albarán) y lo devuelve normalizado.</summary>
        Task<SeguimientoEnvioRemoto> ConsultarSeguimientoAsync(string albaran);

        /// <summary>
        /// Si es true, la agencia emite logging DETALLADO en ELMAH (estados no contemplados, bultos
        /// discrepantes, fallos de tramitación...). Pensado para vigilar de cerca una agencia recién
        /// integrada (hoy Innovatrans): se pone a false cuando ya está rodada y a true en la siguiente
        /// agencia que se integre. No afecta a la operativa, solo a la verbosidad del log (NestoAPI#259).
        /// </summary>
        bool LoggingDetallado { get; }
    }

    /// <summary>
    /// Novedad 1743 (21/12/26): un paso del seguimiento de un envío tal como lo cuenta la agencia, ya en el modelo común.
    /// <see cref="Detalle"/> es la incidencia u otra aclaración de la agencia (null si no hay); <see cref="Lugar"/>, la
    /// delegación o el punto si la agencia lo da (null si no); <see cref="Estado"/>, el nuestro si ese paso se traduce a
    /// uno (null si no: p. ej. un evento informativo).
    /// </summary>
    public class EventoSeguimientoRemoto
    {
        public System.DateTime? Fecha { get; set; }
        public string Codigo { get; set; }
        public string Descripcion { get; set; }
        public string Detalle { get; set; }
        public string Lugar { get; set; }
        public EstadoEnvioSeguimiento? Estado { get; set; }
    }

    /// <summary>
    /// Novedad 1743 (21/12/26): el HISTORIAL del seguimiento de un envío (todos sus pasos), opcional. Es lo ÚNICO que
    /// implementa una agencia nueva para que su seguimiento se vea dentro de Nesto (GET api/EnviosAgencias/{id}/Seguimiento,
    /// ventana «Seguimiento del envío»): el endpoint, los mensajes y la ventana son comunes y no saben de agencias. Las que no
    /// lo implementan siguen abriendo su página en el navegador. Si la agencia sale por un decorador (reintentos), el decorador
    /// también lo tiene que reenviar (lo comprueban con «as»).
    /// </summary>
    public interface IEventosSeguimientoAgenciaRemota
    {
        /// <summary>
        /// Los pasos del envío (por su albarán), del más reciente al más antiguo. Lista vacía = la agencia no encuentra el
        /// envío o aún no tiene ningún paso. Lanza <see cref="CupoAgenciaAgotadoException"/> si la agencia corta por cupo y
        /// <see cref="AgenciaRemotaException"/> si falla. Solo lectura: no cambia nada ni en la agencia ni en nuestra BD.
        /// </summary>
        Task<IReadOnlyList<EventoSeguimientoRemoto>> ConsultarEventosAsync(string albaran);
    }

    /// <summary>
    /// 23/09/26: seguimiento POR LOTES, opcional. Una agencia que puede devolver el estado de muchos
    /// envíos en una sola llamada (CTT: listado por fechas) lo implementa además de
    /// <see cref="ISeguimientoAgenciaRemota"/>, y el poll la usa en vez de preguntar envío a envío: con
    /// CTT, 20 consultas sueltas cada 2 h agotaban su cupo (429). Las que no lo implementan siguen igual.
    /// </summary>
    public interface ISeguimientoPorLotes
    {
        /// <summary>
        /// Estado de los envíos de la agencia con fecha de envío entre <paramref name="desde"/> y
        /// <paramref name="hasta"/> (ambos incluidos), por albarán (clave sin espacios). Un envío que no
        /// viene en el diccionario es que la agencia no lo devolvió: quien llama decide (Desconocido).
        /// Lanza <see cref="CupoAgenciaAgotadoException"/> si la agencia corta por cupo.
        /// NestoAPI#602: con <paramref name="buscados"/> (los albaranes que interesan) la agencia deja de
        /// pedir páginas en cuanto los tiene todos; null = todas las páginas, hasta el tope de la agencia.
        /// Cada página es una llamada que gasta cupo de su API.
        /// </summary>
        Task<IReadOnlyDictionary<string, SeguimientoEnvioRemoto>> ConsultarSeguimientosAsync(System.DateTime desde, System.DateTime hasta, IReadOnlyCollection<string> buscados);
    }

    /// <summary>
    /// Estrategia de gestión remota de una agencia (server-side): tramitar un envío contra la API de
    /// la agencia y obtener/reimprimir su etiqueta (ADEMÁS de su seguimiento, vía
    /// <see cref="ISeguimientoAgenciaRemota"/>). Hoy solo la implementa Innovatrans (DataTrans). Las
    /// agencias sin integración de tramitación (GLS, Canteras…) NO la implementan: la factory devuelve
    /// null en <c>Crear</c> y el flujo común sigue siendo solo BD (GLS sí hace seguimiento por su lado).
    /// </summary>
    /// <summary>
    /// NestoAPI#494 (Carlos 28/09/26): la etiqueta en PDF, para mandársela al cliente en una recogida
    /// en origen (la pega él en el paquete). Solo las agencias que la dan en PDF (CTT).
    /// </summary>
    public interface IEtiquetaPdfRemota
    {
        /// <summary>El PDF con la etiqueta de cada bulto del albarán, o null si la agencia no lo da.</summary>
        Task<byte[]> ObtenerEtiquetaPdfAsync(string albaran);
    }

    /// <summary>
    /// NestoAPI#552 (fase 3): capacidad de ANULAR en la agencia un envío ya registrado, separada de la tramitación
    /// completa. La cumplen todas las <see cref="IAgenciaRemota"/> (Innovatrans, CTT) y, por su lado, GLS, que todavía
    /// no tramita entera en el servidor (detrás de Agencias:GlsAnularPorApi). POST api/EnviosAgencias/{id}/Anular
    /// trabaja con esto, sin saber de qué agencia se trata.
    /// </summary>
    public interface IAnulacionAgenciaRemota
    {
        /// <summary>
        /// Anula en la agencia un envío YA registrado, por su albarán (#316). Tras el éxito, el
        /// albarán deja de existir en la agencia (no se recoge ni se factura). La regla del llamante
        /// es API primero, BD después: solo si la agencia confirma se toca nuestra BD. Las agencias
        /// suelen limitar la ventana de anulación (Innovatrans: hasta el cierre del día).
        /// </summary>
        Task<ResultadoOperacionRemota> AnularAsync(string albaran);

        /// <summary>
        /// Intercambios crudos (petición + respuesta) hechos contra la API de la agencia durante las
        /// operaciones de esta instancia. Para auditar/depurar (sobre todo el primer envío real).
        /// </summary>
        IReadOnlyList<IntercambioRemoto> Intercambios { get; }
    }

    /// <summary>
    /// NestoAPI#726: la dirección nueva de entrega de un envío que ya viaja (cambio de dirección en tránsito).
    /// <see cref="Pais"/> en ISO2 (por defecto ES). Cada agencia decide qué es obligatorio (CTT: teléfono y correo).
    /// </summary>
    public class DireccionEntregaRemota
    {
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Pais { get; set; } = "ES";
        public string Telefono { get; set; }
        public string Correo { get; set; }
    }

    /// <summary>
    /// NestoAPI#726: gestión de un envío que YA tiene la agencia (recogido, en tránsito, en reparto, en incidencia o
    /// entregado), sin anularlo ni volver a etiquetar: parar en vuelo, logística inversa (retorno), cambiar la fecha
    /// o la dirección de entrega. Opcional: hoy solo la implementa CTT (Management API). Cada operación lanza
    /// <see cref="AgenciaRemotaException"/> con el motivo de la agencia si la rechaza (p. ej. 403 por el estado) y
    /// <see cref="System.ArgumentException"/> si faltan datos que la agencia exige (antes de llamar).
    /// </summary>
    public interface IGestionEnTransitoAgenciaRemota
    {
        /// <summary>Para el envío en vuelo: entra en incidencia y vuelve a origen (CTT: tiene coste de ida y vuelta).</summary>
        Task<ResultadoOperacionRemota> PararEnVueloAsync(string albaran);

        /// <summary>Crea el envío de retorno (logística inversa) de un envío ENTREGADO y devuelve su código (albarán nuevo).</summary>
        Task<string> CrearRetornoAsync(string albaran);

        /// <summary>Cambia la fecha de entrega de un envío que ya viaja (conserva el código y el reembolso).</summary>
        Task<ResultadoOperacionRemota> CambiarFechaEntregaAsync(string albaran, System.DateTime fecha);

        /// <summary>Cambia la dirección de entrega de un envío que ya viaja (conserva el código y el reembolso).</summary>
        Task<ResultadoOperacionRemota> CambiarDireccionEntregaAsync(string albaran, DireccionEntregaRemota direccion);
    }

    public interface IAgenciaRemota : ISeguimientoAgenciaRemota, IAnulacionAgenciaRemota
    {
        /// <summary>Inserta el envío en la agencia (asigna albarán) y obtiene su etiqueta. Crea envío REAL.</summary>
        Task<ResultadoTramitacionRemota> InsertarYEtiquetarAsync(DatosEnvioRemoto envio);

        /// <summary>Reimprime la etiqueta de un albarán ya insertado (no reinserta). Idempotente.</summary>
        Task<EtiquetaDataTrans> ReimprimirAsync(string albaran, int? desdeBulto = null, int? hastaBulto = null);

        // AnularAsync e Intercambios vienen de IAnulacionAgenciaRemota (NestoAPI#552, fase 3).

        /// <summary>
        /// Modifica en la agencia un envío YA registrado (por su albarán) con los datos corregidos
        /// y devuelve la etiqueta REIMPRESA (#317): la etiqueta lleva CP/población impresos, así que
        /// modificar obliga a re-etiquetar. API primero, BD después, como en AnularAsync.
        /// </summary>
        Task<ResultadoTramitacionRemota> ModificarYEtiquetarAsync(DatosEnvioRemoto envio, string albaran);

        /// <summary>
        /// Sugerencia 507 (13/10/26): true si <see cref="ModificarYEtiquetarAsync"/> no modifica el envío sino que anula
        /// el albarán y registra uno NUEVO (CTT, NestoAPI#597). Con un timeout la agencia pudo crearlo sin que llegara la
        /// respuesta, igual que en el alta, y el aviso dice que se compruebe en su web antes de reintentar. Innovatrans
        /// modifica el mismo albarán: false.
        /// </summary>
        bool ModificarCreaEnvioNuevo { get; }
    }
}
