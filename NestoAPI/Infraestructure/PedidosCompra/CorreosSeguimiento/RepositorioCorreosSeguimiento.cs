using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>NestoAPI#857: una fila de dbo.ComprasCorreosSeguimiento.</summary>
    public class CorreoSeguimientoFila
    {
        public int Id { get; set; }
        public string MensajeId { get; set; }
        public DateTime Recibido { get; set; }
        public string RemitenteDireccion { get; set; }
        public string RemitenteDominio { get; set; }
        public string Asunto { get; set; }
        public string Agencia { get; set; }
        public string Codigo { get; set; }
        public string Url { get; set; }
        /// <summary>JSON con todos los seguimientos del correo (Codigo/Url es el primero).</summary>
        public string Seguimientos { get; set; }
        public string Extracto { get; set; }
        public string ProveedorPropuesto { get; set; }
        /// <summary>JSON con los <see cref="CandidatoPedidoCompra"/>.</summary>
        public string PedidosCandidatos { get; set; }
        public DateTime FechaCaptura { get; set; }
        public string EmpresaReal { get; set; }
        public int? PedidoReal { get; set; }
        public DateTime? FechaAlbaranReal { get; set; }
        /// <summary>Adjuntos de verdad (sin los incrustados de la firma); null = sin apuntar (sin las columnas de Issue857b o no se pudo).</summary>
        public int? NumAdjuntos { get; set; }
        /// <summary>JSON [{Nombre, Tipo, Tamano}] de los 10 primeros (<see cref="ResumenAdjuntos"/>).</summary>
        public string Adjuntos { get; set; }
        /// <summary>
        /// La entrega que anuncia el correo (<see cref="ExtractorEntregaEstimada"/>) y desde cuándo se podría servir
        /// (<see cref="ReglaDisponibleCompra"/>). Null = no lo dice, correo de antes o sin las columnas de Issue857c.
        /// </summary>
        public DateTime? EntregaEstimadaDia { get; set; }
        public TimeSpan? EntregaEstimadaDesde { get; set; }
        public TimeSpan? EntregaEstimadaHasta { get; set; }
        public DateTime? DisponibleEstimado { get; set; }
        /// <summary>Envío nuestro de salida en copia (<see cref="EnvioNuestroDeSalida"/>): sin asignación. Null = sin apuntar.</summary>
        public bool? EsSalidaNuestra { get; set; }
        /// <summary>Fase 3 (Scripts/Issue857d): quién expide el paquete (<see cref="ExtractorRemitentePaquete"/>), normalizado.</summary>
        public string RemitentePaquete { get; set; }
        /// <summary>Fase 3: el pedido al que se ha puesto la fecha de este correo (null = sin aplicar).</summary>
        public string EmpresaAplicada { get; set; }
        public int? PedidoAplicado { get; set; }
        public DateTime? FechaRecepcionAplicada { get; set; }
        public DateTime? AplicadoEl { get; set; }
        /// <summary>El usuario que lo asignó, o «(automático)».</summary>
        public string AplicadoPor { get; set; }
        /// <summary>Compras ha dicho que no es de ninguna compra.</summary>
        public bool? Descartado { get; set; }
        /// <summary>Cuándo se avisó a Compras de que su envío estaba por asignar (uno por envío).</summary>
        public DateTime? AvisadoPorAsignar { get; set; }
        /// <summary>Al asignarlo a mano: si se eligió el pedido sugerido (null = no había sugerido o automático).</summary>
        public bool? EligioSugerido { get; set; }
        /// <summary>
        /// NestoAPI#857e (Scripts/Issue857e): aviso de salida de un remitente marcado sin agencia (el propio proveedor). Null = sin apuntar.
        /// </summary>
        public bool? AvisoProveedor { get; set; }
        /// <summary>NestoAPI#857e: el pedido de compra que nombra el PDF adjunto (<see cref="ExtractorAvisoSalida"/>); null si ninguno.</summary>
        public int? PedidoEnAdjunto { get; set; }
        /// <summary>NestoAPI#857e: cómo fue la lectura de los PDF (<see cref="EstadoPdfAdjunto"/>); null = no se pidió leerlos.</summary>
        public string AdjuntoLeido { get; set; }
        /// <summary>
        /// NestoAPI#857f (Scripts/Issue857f): el estado del envío según la propia agencia (<see cref="EstadoEnvioAgencia"/>: EnCamino,
        /// EnReparto, Reprogramada, Entregado); null = no lo dice o sin la columna.
        /// </summary>
        public string EstadoEnvio { get; set; }
        /// <summary>NestoAPI#857f: de dónde sale la entrega estimada (<see cref="OrigenEntregaCorreo"/>: Agencia, Proveedor, Consulta); null = sin apuntar.</summary>
        public string OrigenEntrega { get; set; }
        /// <summary>NestoAPI#857f: cuándo se preguntó por última vez a la agencia (job «compras-consulta-entrega-agencias»); null = nunca.</summary>
        public DateTime? EntregaConsultadaEl { get; set; }
        /// <summary>
        /// 20/11/26 (Scripts/Issue857h): las líneas del aviso de salida del proveedor y las que casaron al analizarlo (JSON de
        /// <see cref="LineasAvisoCorreo"/>); null = el aviso no las da, correo de antes o sin la columna.
        /// </summary>
        public string LineasAviso { get; set; }
        /// <summary>20/11/26 (Scripts/Issue857h): las líneas a las que se puso la fecha (JSON de <see cref="LineaCasadaAviso"/>); null = todo el pedido.</summary>
        public string LineasAplicadas { get; set; }
        /// <summary>
        /// 30/11/26 (Scripts/Issue857k): con EstadoEnvio «IntentoFallido», el día que la agencia intentó entregarlo y el motivo que da
        /// («AUSENCIA»); null = no es un intento fallido, correo de antes o sin las columnas. El nuevo intento va en EntregaEstimadaDia.
        /// </summary>
        public DateTime? IntentoFallidoDia { get; set; }
        public string MotivoIntentoFallido { get; set; }
    }

    public interface IRepositorioCorreosSeguimiento
    {
        /// <summary>¿Se ha lanzado Scripts/Issue857_ComprasCorreosSeguimiento.sql? Sin las tablas no se hace nada.</summary>
        bool TablasExisten();
        /// <summary>¿Tiene ComprasCorreosSeguimiento las columnas NumAdjuntos y Adjuntos (Scripts/Issue857b)? Con caché.</summary>
        bool AdjuntosDisponibles();
        /// <summary>
        /// Histórico: los pedidos que estaban en el aire en algún momento desde <paramref name="desde"/> (los de ahora y los recibidos
        /// desde entonces), con su fecha y la del recibido entero, para quedarse con los de cada correo (<see cref="AsignadorPedidosCompra.EnAireEl"/>).
        /// </summary>
        Task<List<PedidoCompraEnAire>> LeerPedidosDesde(string empresa, DateTime desde);
        /// <summary>Medición del histórico, por lotes y por clave: los pendientes de medir recibidos desde <paramref name="desde"/> con Id mayor que <paramref name="despuesDeId"/>.</summary>
        Task<List<CorreoSeguimientoFila>> LeerPendientesDeMedirPorId(DateTime desde, int despuesDeId, int cuantos);
        Task<string> LeerEstado(string buzon);
        Task GuardarEstado(string buzon, string enlace, string ultimoError);
        /// <summary>Inserta si no está ya ese MensajeId. True si la ha insertado.</summary>
        Task<bool> Insertar(CorreoSeguimientoFila fila);
        Task<List<RemitenteMarcado>> LeerRemitentes();
        /// <summary>
        /// Alta (o reactivación / cambio de agencia si ya estaba ese remitente). Devuelve el Id. <paramref name="agencia"/> null (remitente de
        /// un proveedor), <paramref name="filtroTexto"/> y <paramref name="leerPdf"/> solo se guardan con Scripts/Issue857e
        /// (<see cref="AvisosProveedorDisponibles"/>); sin él, se ignoran.
        /// </summary>
        Task<int> GuardarRemitente(string agencia, string remitente, string usuario, string filtroTexto, bool leerPdf, bool ignorar);
        /// <summary>
        /// NestoAPI#857e: marca ese remitente (dirección exacta) como «Ignorar» (alta sin agencia si no estaba; si estaba, solo la marca) con
        /// rastro en Modificaciones, en una transacción. Devuelve el Id. Solo con <see cref="AvisosProveedorDisponibles"/>.
        /// </summary>
        Task<int> IgnorarRemitente(string remitente, string usuario, int correoId);
        /// <summary>
        /// NestoAPI#857e: ¿se ha lanzado Scripts/Issue857e_ComprasCorreosRemitentesPdf.sql (Agencia opcional, FiltroTexto y LeerPdf en los
        /// remitentes; AvisoProveedor, PedidoEnAdjunto y AdjuntoLeido en los correos)? Con caché. Sin él, como antes.
        /// </summary>
        bool AvisosProveedorDisponibles();
        /// <summary>Baja lógica (Activo = 0, con quién y cuándo). False si no existe.</summary>
        Task<bool> DesactivarRemitente(int id, string usuario);
        Task<List<PedidoCompraEnAire>> LeerPedidosEnAire(string empresa);
        Task<List<CorreoSeguimientoFila>> LeerPendientesDeMedir(DateTime desde);
        Task<List<AlbaranPedidoCompra>> LeerAlbaranes(IEnumerable<CandidatoPedidoCompra> pedidos);
        Task GuardarReal(int id, AlbaranPedidoCompra albaran);
        Task<List<CorreoSeguimientoFila>> LeerCorreos(DateTime desde);

        // Fase 3 (Scripts/Issue857d_ComprasCorreosAplicarFecha.sql)
        /// <summary>¿Están las columnas de la aplicación y la tabla de remitentes del paquete? Con caché. Sin ellas, como antes.</summary>
        bool AplicacionDisponible();
        /// <summary>El Id de un correo guardado por su MensajeId (null si no está).</summary>
        Task<int?> IdDe(string mensajeId);
        Task<CorreoSeguimientoFila> LeerCorreo(int id);
        /// <summary>
        /// En UNA transacción: bloquea el correo, comprueba a qué pedido está aplicado (<see cref="ReglaAplicacionCorreo.Bloqueo"/>), lee
        /// las líneas en el aire del pedido, cambia la fecha de las que no la tienen, deja el rastro en Modificaciones (si cambia alguna) y
        /// marca el correo como aplicado (también si no cambia ninguna: ya tenían esa fecha).
        /// </summary>
        Task<ResultadoAplicacionFecha> AplicarFecha(PeticionAplicacionFecha peticion);
        /// <summary>Descarta un correo sin aplicar (rastro en Modificaciones). Devuelve la fila como estaba (null si no existe).</summary>
        Task<CorreoSeguimientoFila> Descartar(int id, string usuario);
        Task<List<RemitentePaqueteRecordado>> LeerRemitentesPaquete();
        /// <summary>Alta o cambio de proveedor (único por remitente). Devuelve el Id.</summary>
        Task<int> GuardarRemitentePaquete(string remitente, string empresa, string proveedor, string usuario);
        Task<bool> BorrarRemitentePaquete(int id, string usuario);
        /// <summary>
        /// 27/11/26: POST …/RemitentesPaquete. En UNA transacción: crea o cambia la fila de ese remitente (ya normalizado) y deja el rastro en
        /// Modificaciones (Tabla <see cref="RepositorioCorreosSeguimiento.TABLA_RASTRO_REMITENTES_PAQUETE"/>); si ya apuntaba a ese mismo
        /// proveedor, no toca nada. Devuelve la fila y cómo estaba.
        /// </summary>
        Task<RemitentePaqueteEnsenado> EnsenarRemitentePaquete(string remitente, string empresa, string proveedor, string usuario);
        /// <summary>27/11/26: el nombre del proveedor (cadena vacía si no tiene); null si no existe.</summary>
        Task<string> LeerNombreProveedor(string empresa, string proveedor);
        /// <summary>27/11/26: cuántas líneas tiene el pedido y en qué estado, y sus días de albarán (Lineas = 0 si no existe).</summary>
        Task<EstadoPedidoCompraCorreo> LeerEstadoPedido(string empresa, int pedido);
        /// <summary>
        /// 27/11/26: Compras asigna el correo a un pedido que YA se ha recibido: el «pedido real» (EmpresaReal/PedidoReal/FechaAlbaranReal,
        /// como la medición) si aún no lo tenía, con rastro en Modificaciones (Tabla <see cref="RepositorioCorreosSeguimiento.TABLA_RASTRO_YA_RECIBIDO"/>),
        /// en una transacción. No toca ninguna fecha de compras. True si lo ha escrito.
        /// </summary>
        Task<bool> AsignarYaRecibido(int id, AlbaranPedidoCompra albaran, string usuario);
        /// <summary>NestoAPI#857i: ¿existe dbo.ComprasOrigenesAgencia (Scripts/Issue857i)? Con caché. Sin ella, ni se aprende ni se usa.</summary>
        bool OrigenesAgenciaDisponibles();
        /// <summary>NestoAPI#857i: la memoria «agencia + origen → proveedor» (con el nombre del proveedor).</summary>
        Task<List<OrigenAgenciaRecordado>> LeerOrigenesAgencia();
        /// <summary>NestoAPI#857i: apunta una vez más que desde ese origen de esa agencia mandó ese proveedor (crea la fila o suma Veces).</summary>
        Task GuardarOrigenAgencia(string agencia, string origen, string empresa, string proveedor, string usuario);
        /// <summary>NestoAPI#857i: olvida una fila (rastro en Modificaciones); false si no existe.</summary>
        Task<bool> BorrarOrigenAgencia(int id, string usuario);
        /// <summary>Reanálisis: actualiza SOLO lo derivado del análisis de un correo ya guardado, sin aplicar ni descartar. True si lo ha cambiado.</summary>
        Task<bool> ActualizarAnalisis(CorreoSeguimientoFila fila);
        /// <summary>Mismo envío: pone el proveedor propuesto y los candidatos de un correo sin aplicar ni descartar. True si lo ha cambiado.</summary>
        Task<bool> ActualizarAsignacion(int id, string proveedor, string candidatos);
        /// <summary>Apunta que ya se ha avisado a Compras de este envío por asignar (un aviso por envío).</summary>
        Task MarcarAvisado(int id);

        // NestoAPI#857f (Scripts/Issue857f_ComprasCorreosEstadoEnvio.sql)
        /// <summary>¿Tiene ComprasCorreosSeguimiento EstadoEnvio, OrigenEntrega y EntregaConsultadaEl? Con caché. Sin ellas, como antes.</summary>
        bool EstadoEnvioDisponible();
        /// <summary>
        /// Lo que ha contestado la agencia al consultarla: la entrega (si la da; origen Consulta), el estado y cuándo. También en un correo ya
        /// aplicado (es lo que se corrige). Solo con <see cref="EstadoEnvioDisponible"/>.
        /// </summary>
        Task GuardarConsulta(int id, EntregaAgencia respuesta, DateTime consultadaEl);

        // NestoAPI#857g (Scripts/Issue857g_ComprasConfirmacionesProveedor.sql)
        /// <summary>¿Existe dbo.ComprasConfirmacionesProveedor? Con caché. Sin ella, las confirmaciones ni se guardan ni enlazan (como antes).</summary>
        bool ConfirmacionesDisponibles();
        /// <summary>Guarda la confirmación (por MensajeId: si ya está, solo actualiza lo leído y los candidatos). True si ha escrito.</summary>
        Task<bool> GuardarConfirmacion(ConfirmacionPedidoProveedorFila fila);
        /// <summary>Las confirmaciones recibidas desde <paramref name="desde"/>.</summary>
        Task<List<ConfirmacionPedidoProveedorFila>> LeerConfirmaciones(DateTime desde);

        // 20/11/26 (Scripts/Issue857h_ComprasCorreosLineasAplicadas.sql)
        /// <summary>¿Tiene ComprasCorreosSeguimiento LineasAviso y LineasAplicadas? Con caché. Sin ellas, la fecha va a todo el pedido (como antes).</summary>
        bool LineasAvisoDisponibles();
        /// <summary>
        /// En UNA consulta: las líneas en el aire de los pedidos de esos proveedores (empresas 1 y espejo) y sus referencias de ProveedoresProducto.
        /// </summary>
        Task<DatosLineasAviso> LeerLineasAviso(IEnumerable<string> proveedores);
        /// <summary>En UNA consulta: las líneas en el aire de ese pedido y las referencias de su proveedor.</summary>
        Task<DatosLineasAviso> LeerLineasAvisoDelPedido(string empresa, int pedido);
    }

    public class RepositorioCorreosSeguimiento : IRepositorioCorreosSeguimiento
    {
        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.ComprasCorreosSeguimiento', 'U') IS NULL " +
            "OR OBJECT_ID('dbo.AgenciasEntradaRemitentes', 'U') IS NULL OR OBJECT_ID('dbo.ComprasCorreosSeguimientoEstado', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_LEER_ESTADO = "SELECT EnlaceDelta FROM dbo.ComprasCorreosSeguimientoEstado WHERE Buzon = @buzon";

        internal const string SQL_GUARDAR_ESTADO = @"
UPDATE dbo.ComprasCorreosSeguimientoEstado SET EnlaceDelta = @enlace, UltimoError = @error, FechaModificacion = GETDATE() WHERE Buzon = @buzon;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ComprasCorreosSeguimientoEstado (Buzon, EnlaceDelta, UltimoError, FechaModificacion) VALUES (@buzon, @enlace, @error, GETDATE());";

        // {0} = las columnas opcionales que haya; {1} = sus valores
        internal const string SQL_INSERTAR_BASE = @"
INSERT INTO dbo.ComprasCorreosSeguimiento (MensajeId, Recibido, RemitenteDireccion, RemitenteDominio, Asunto, Agencia, Codigo, Url, Seguimientos,
    Extracto, ProveedorPropuesto, PedidosCandidatos, FechaCaptura{0})
SELECT @mensajeId, @recibido, @remitente, @dominio, @asunto, @agencia, @codigo, @url, @seguimientos, @extracto, @proveedor, @candidatos, GETDATE(){1}
WHERE NOT EXISTS (SELECT 1 FROM dbo.ComprasCorreosSeguimiento WITH (UPDLOCK, HOLDLOCK) WHERE MensajeId = @mensajeId)";

        /// <summary>
        /// El INSERT con las columnas opcionales que existan (adjuntos de Issue857b, entrega estimada de Issue857c, remitente del
        /// paquete de Issue857d).
        /// </summary>
        internal static string SqlInsertar(bool conAdjuntos, bool conEntrega, bool conAplicacion = false, bool conAvisos = false, bool conEstado = false,
            bool conLineas = false, bool conIntento = false) => string.Format(SQL_INSERTAR_BASE,
            (conAdjuntos ? ", " + COLUMNAS_ADJUNTOS : string.Empty) + (conEntrega ? ", " + COLUMNAS_ENTREGA : string.Empty)
                + (conAplicacion ? ", RemitentePaquete" : string.Empty) + (conAvisos ? ", " + COLUMNAS_AVISOS : string.Empty)
                + (conEstado ? ", EstadoEnvio, OrigenEntrega" : string.Empty) + (conLineas ? ", LineasAviso" : string.Empty)
                + (conIntento ? ", " + COLUMNAS_INTENTO : string.Empty),
            (conAdjuntos ? ", @numAdjuntos, @adjuntos" : string.Empty)
                + (conEntrega ? ", @entregaDia, @entregaDesde, @entregaHasta, @disponible, @esSalida" : string.Empty)
                + (conAplicacion ? ", @remitentePaquete" : string.Empty)
                + (conAvisos ? ", @avisoProveedor, @pedidoEnAdjunto, @adjuntoLeido" : string.Empty)
                + (conEstado ? ", @estadoEnvio, @origenEntrega" : string.Empty) + (conLineas ? ", @lineasAviso" : string.Empty)
                + (conIntento ? ", @intentoDia, @intentoMotivo" : string.Empty));

        // 30/11/26: Scripts/Issue857k_ComprasCorreosIntentoFallido.sql (las dos van juntas)
        internal const string SQL_EXISTE_INTENTO = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'IntentoFallidoDia') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'MotivoIntentoFallido') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_INTENTO = "IntentoFallidoDia, MotivoIntentoFallido";
        internal const string COLUMNAS_INTENTO_NULAS = "CAST(NULL AS date) AS IntentoFallidoDia, CAST(NULL AS nvarchar(50)) AS MotivoIntentoFallido";
        internal const string SET_INTENTO = ", IntentoFallidoDia = @intentoDia, MotivoIntentoFallido = @intentoMotivo";

        // 20/11/26: Scripts/Issue857h_ComprasCorreosLineasAplicadas.sql (las dos van juntas)
        internal const string SQL_EXISTEN_LINEAS = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'LineasAviso') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'LineasAplicadas') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_LINEAS = "LineasAviso, LineasAplicadas";
        internal const string COLUMNAS_LINEAS_NULAS = "CAST(NULL AS nvarchar(max)) AS LineasAviso, CAST(NULL AS nvarchar(max)) AS LineasAplicadas";
        internal const string SET_LINEAS = ", LineasAviso = @lineasAviso";
        internal const string SET_LINEAS_APLICADAS = ", LineasAplicadas = @lineasAplicadas";

        // Las líneas en el aire (de producto) y las referencias del proveedor, en una consulta. {0} = filtro de las líneas; {1} = de las referencias
        internal const string SQL_LINEAS_AVISO = @"
SELECT CAST('L' AS char(1)) AS Tipo, RTRIM(c.Empresa) AS Empresa, c.[Número] AS Pedido, c.[NºOrden] AS NumeroOrden, RTRIM(c.Producto) AS Producto,
    CAST(ISNULL(c.Cantidad, 0) AS int) AS Cantidad, RTRIM(c.[NºProveedor]) AS Proveedor, CAST(NULL AS nvarchar(40)) AS Referencia
FROM dbo.LinPedidoCmp c WITH (NOLOCK)
WHERE c.Producto IS NOT NULL AND {0}
UNION ALL
SELECT CAST('R' AS char(1)), RTRIM(pp.Empresa), 0, 0, RTRIM(pp.[Nº Producto]), 0, RTRIM(pp.[Nº Proveedor]), CAST(RTRIM(pp.ReferenciaProv) AS nvarchar(40))
FROM dbo.ProveedoresProducto pp WITH (NOLOCK)
WHERE pp.ReferenciaProv IS NOT NULL AND RTRIM(pp.ReferenciaProv) <> '' AND {1}";
        internal const string FILTRO_LINEAS_AVISO_PROVEEDORES = "c.Empresa IN (@empresa, @espejo) AND " + LINEAS_EN_AIRE + " AND c.[NºProveedor] IN ({0})";
        internal const string FILTRO_REFERENCIAS_PROVEEDORES = "pp.Empresa IN (@empresa, @espejo) AND pp.[Nº Proveedor] IN ({0})";
        internal const string FILTRO_LINEAS_AVISO_PEDIDO = "c.Empresa = @empresaPedido AND c.[Número] = @pedido AND " + LINEAS_EN_AIRE;
        internal const string FILTRO_REFERENCIAS_PEDIDO = "pp.Empresa IN (@empresa, @espejo) AND pp.[Nº Proveedor] IN " +
            "(SELECT c.[NºProveedor] FROM dbo.LinPedidoCmp c WITH (NOLOCK) WHERE c.Empresa = @empresaPedido AND c.[Número] = @pedido)";

        // Scripts/Issue857e_ComprasCorreosRemitentesPdf.sql: remitentes de proveedor (Agencia opcional), filtro de texto y PDF, todo junto
        internal const string SQL_EXISTEN_AVISOS = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.AgenciasEntradaRemitentes', 'FiltroTexto') IS NULL " +
            "OR COL_LENGTH('dbo.AgenciasEntradaRemitentes', 'LeerPdf') IS NULL OR COL_LENGTH('dbo.AgenciasEntradaRemitentes', 'Ignorar') IS NULL " +
            "OR ISNULL(COLUMNPROPERTY(OBJECT_ID('dbo.AgenciasEntradaRemitentes'), 'Agencia', 'AllowsNull'), 0) = 0 " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AvisoProveedor') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'PedidoEnAdjunto') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AdjuntoLeido') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_AVISOS = "AvisoProveedor, PedidoEnAdjunto, AdjuntoLeido";
        internal const string COLUMNAS_AVISOS_NULAS = "CAST(NULL AS bit) AS AvisoProveedor, CAST(NULL AS int) AS PedidoEnAdjunto, CAST(NULL AS nvarchar(20)) AS AdjuntoLeido";
        internal const string SET_AVISOS = ", AvisoProveedor = @avisoProveedor, PedidoEnAdjunto = @pedidoEnAdjunto, AdjuntoLeido = @adjuntoLeido";
        internal const int LONGITUD_ADJUNTO_LEIDO = 20;

        // NestoAPI#857f: Scripts/Issue857f_ComprasCorreosEstadoEnvio.sql (las tres van juntas)
        internal const string SQL_EXISTE_ESTADO = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EstadoEnvio') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'OrigenEntrega') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EntregaConsultadaEl') IS NULL " +
            "THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_ESTADO = "EstadoEnvio, OrigenEntrega, EntregaConsultadaEl";
        internal const string COLUMNAS_ESTADO_NULAS = "CAST(NULL AS nvarchar(20)) AS EstadoEnvio, CAST(NULL AS nvarchar(20)) AS OrigenEntrega, " +
            "CAST(NULL AS datetime) AS EntregaConsultadaEl";
        internal const string SET_ESTADO = ", EstadoEnvio = @estadoEnvio, OrigenEntrega = @origenEntrega";
        internal const int LONGITUD_ESTADO_ENVIO = 20;
        // La consulta escribe aunque el correo esté aplicado (es lo que se corrige); la entrega, solo si la agencia la da
        internal const string SQL_GUARDAR_CONSULTA = @"
UPDATE dbo.ComprasCorreosSeguimiento SET EstadoEnvio = ISNULL(@estadoEnvio, EstadoEnvio), EntregaConsultadaEl = @consultadaEl,
    EntregaEstimadaDia = CASE WHEN @entregaDia IS NULL THEN EntregaEstimadaDia ELSE @entregaDia END,
    EntregaEstimadaDesde = CASE WHEN @entregaDia IS NULL THEN EntregaEstimadaDesde ELSE @entregaDesde END,
    EntregaEstimadaHasta = CASE WHEN @entregaDia IS NULL THEN EntregaEstimadaHasta ELSE @entregaHasta END,
    OrigenEntrega = CASE WHEN @entregaDia IS NULL THEN OrigenEntrega ELSE @origenEntrega END
WHERE Id = @id";

        // Scripts/Issue857d_ComprasCorreosAplicarFecha.sql (fase 3): siete columnas y la tabla de remitentes del paquete, todo junto
        internal const string SQL_EXISTE_APLICACION = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.ComprasRemitentesPaquete', 'U') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'RemitentePaquete') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EmpresaAplicada') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'PedidoAplicado') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'FechaRecepcionAplicada') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AplicadoEl') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AplicadoPor') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'Descartado') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'AvisadoPorAsignar') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EligioSugerido') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_APLICACION = "RemitentePaquete, RTRIM(EmpresaAplicada) AS EmpresaAplicada, PedidoAplicado, " +
            "CAST(FechaRecepcionAplicada AS datetime) AS FechaRecepcionAplicada, AplicadoEl, AplicadoPor, Descartado, AvisadoPorAsignar, EligioSugerido";
        internal const string COLUMNAS_APLICACION_NULAS = "CAST(NULL AS nvarchar(100)) AS RemitentePaquete, CAST(NULL AS varchar(3)) AS EmpresaAplicada, " +
            "CAST(NULL AS int) AS PedidoAplicado, CAST(NULL AS datetime) AS FechaRecepcionAplicada, CAST(NULL AS datetime) AS AplicadoEl, " +
            "CAST(NULL AS nvarchar(50)) AS AplicadoPor, CAST(NULL AS bit) AS Descartado, CAST(NULL AS datetime) AS AvisadoPorAsignar, " +
            "CAST(NULL AS bit) AS EligioSugerido";

        /// <summary>Las líneas de compra que cuentan como «en el aire» (el mismo criterio que la asignación: -1/1 con Enviado).</summary>
        internal const string LINEAS_EN_AIRE = "c.Estado IN (-1, 1) AND c.Enviado = 1";

        internal const string SQL_BLOQUEAR_CORREO = "SELECT RTRIM(EmpresaAplicada) AS EmpresaAplicada, PedidoAplicado FROM dbo.ComprasCorreosSeguimiento " +
            "WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id";

        internal const string SQL_LINEAS_PEDIDO_EN_AIRE = @"
SELECT c.[NºOrden] AS NumeroOrden, RTRIM(c.Producto) AS Producto, c.Estado, c.Enviado, CAST(ISNULL(c.Cantidad, 0) AS int) AS Cantidad,
    c.[FechaRecepción] AS FechaRecepcion, RTRIM(c.[NºProveedor]) AS Proveedor
FROM dbo.LinPedidoCmp c WITH (UPDLOCK, ROWLOCK)
WHERE c.Empresa = @empresa AND c.[Número] = @pedido AND " + LINEAS_EN_AIRE;

        // LinPedidoCmp no tiene disparador que toque FechaRecepción (trgLinPedidoCmpUpd mira VistoBueno, descuentos, Estado, Enviado y
        // FechaAlbarán): Usuario y [Fecha Modificación] se ponen aquí, como en TransaccionRecepcionCompras.
        internal const string SQL_CAMBIAR_FECHA = @"
UPDATE c SET [FechaRecepción] = @fecha, Usuario = @usuario, [Fecha Modificación] = GETDATE()
FROM dbo.LinPedidoCmp c
WHERE c.Empresa = @empresa AND c.[Número] = @pedido AND " + LINEAS_EN_AIRE + @"
  AND (c.[FechaRecepción] IS NULL OR CAST(c.[FechaRecepción] AS date) <> CAST(@fecha AS date))";
        /// <summary>20/11/26: solo las líneas del aviso (por su nº de orden). {0} = los parámetros.</summary>
        internal const string FILTRO_ORDENES = " AND c.[NºOrden] IN ({0})";

        internal const string SQL_MARCAR_APLICADO = "UPDATE dbo.ComprasCorreosSeguimiento SET EmpresaAplicada = @empresa, PedidoAplicado = @pedido, " +
            "FechaRecepcionAplicada = @fecha, AplicadoEl = GETDATE(), AplicadoPor = @aplicadoPor, Descartado = 0, EligioSugerido = @eligioSugerido{0} WHERE Id = @id";

        internal const string SQL_ACTUALIZAR_ASIGNACION = "UPDATE dbo.ComprasCorreosSeguimiento SET ProveedorPropuesto = @proveedor, PedidosCandidatos = @candidatos " +
            "WHERE Id = @id AND PedidoAplicado IS NULL AND ISNULL(Descartado, 0) = 0";

        internal const string SQL_MARCAR_AVISADO = "UPDATE dbo.ComprasCorreosSeguimiento SET AvisadoPorAsignar = GETDATE() WHERE Id = @id";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuarioRastro)";

        internal const string SQL_DESCARTAR = "UPDATE dbo.ComprasCorreosSeguimiento SET Descartado = 1, AplicadoPor = @usuario, AplicadoEl = GETDATE() " +
            "WHERE Id = @id AND PedidoAplicado IS NULL";

        // 27/11/26: con el nombre del proveedor (el principal), como la memoria de orígenes
        internal const string SQL_REMITENTES_PAQUETE = "SELECT r.Id, r.RemitentePaquete, RTRIM(r.Empresa) AS Empresa, RTRIM(r.Proveedor) AS Proveedor, r.Usuario, r.FechaModificacion, " +
            "(SELECT TOP 1 RTRIM(p.Nombre) FROM dbo.Proveedores p WITH (NOLOCK) WHERE p.Empresa = r.Empresa AND p.Número = r.Proveedor ORDER BY p.ProveedorPrincipal DESC) AS NombreProveedor " +
            "FROM dbo.ComprasRemitentesPaquete r WITH (NOLOCK) ORDER BY r.RemitentePaquete";

        internal const string SQL_GUARDAR_REMITENTE_PAQUETE = @"SET NOCOUNT ON;
DECLARE @id int = (SELECT TOP 1 Id FROM dbo.ComprasRemitentesPaquete WITH (UPDLOCK, HOLDLOCK) WHERE RemitentePaquete = @remitente);
IF @id IS NULL
BEGIN
    INSERT INTO dbo.ComprasRemitentesPaquete (RemitentePaquete, Empresa, Proveedor, Usuario, FechaModificacion) VALUES (@remitente, @empresa, @proveedor, @usuario, GETDATE());
    SET @id = CAST(SCOPE_IDENTITY() AS int);
END
ELSE
    UPDATE dbo.ComprasRemitentesPaquete SET Empresa = @empresa, Proveedor = @proveedor, Usuario = @usuario, FechaModificacion = GETDATE() WHERE Id = @id;
SELECT @id;";

        internal const string SQL_REMITENTE_PAQUETE_POR_ID = "SELECT Id, RemitentePaquete, RTRIM(Empresa) AS Empresa, RTRIM(Proveedor) AS Proveedor, Usuario, FechaModificacion, " +
            "CAST(NULL AS nvarchar(100)) AS NombreProveedor FROM dbo.ComprasRemitentesPaquete WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id";
        // 27/11/26: POST …/RemitentesPaquete (enseñar a mano): la fila de ese remitente, bloqueada, antes de cambiarla
        internal const string SQL_REMITENTE_PAQUETE_POR_REMITENTE = "SELECT Id, RemitentePaquete, RTRIM(Empresa) AS Empresa, RTRIM(Proveedor) AS Proveedor, Usuario, " +
            "FechaModificacion, CAST(NULL AS nvarchar(100)) AS NombreProveedor FROM dbo.ComprasRemitentesPaquete WITH (UPDLOCK, HOLDLOCK) WHERE RemitentePaquete = @remitente";
        // 27/11/26: el proveedor existe (su nombre; '' si no tiene): para enseñar un remitente del paquete
        internal const string SQL_NOMBRE_PROVEEDOR = "SELECT TOP 1 ISNULL(RTRIM(p.Nombre), '') FROM dbo.Proveedores p WITH (NOLOCK) " +
            "WHERE p.Empresa = @empresa AND p.Número = @proveedor ORDER BY p.ProveedorPrincipal DESC";

        // 27/11/26: cómo está un pedido al que se asigna un correo y no tiene líneas en el aire (por la clave de LinPedidoCmp)
        internal const string SQL_ESTADO_PEDIDO = @"
SELECT RTRIM(MAX(c.[NºProveedor])) AS Proveedor, COUNT(*) AS Lineas,
    ISNULL(SUM(CASE WHEN c.Estado IN (-1, 1) AND c.Enviado = 1 THEN 1 ELSE 0 END), 0) AS LineasEnAire,
    ISNULL(SUM(CASE WHEN c.Estado IN (-1, 1) AND ISNULL(c.Enviado, 0) = 0 THEN 1 ELSE 0 END), 0) AS LineasSinEnviar,
    ISNULL(SUM(CASE WHEN c.Estado >= 2 THEN 1 ELSE 0 END), 0) AS LineasRecibidas
FROM dbo.LinPedidoCmp c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.[Número] = @pedido";
        internal const string SQL_ALBARANES_PEDIDO = @"
SELECT DISTINCT CAST(CAST(c.FechaAlbarán AS date) AS datetime)
FROM dbo.LinPedidoCmp c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.[Número] = @pedido AND c.Estado >= 2 AND c.FechaAlbarán IS NOT NULL";
        public const string TABLA_RASTRO_YA_RECIBIDO = "CompraCorreoYaRecibido";
        internal const string SQL_BORRAR_REMITENTE_PAQUETE = "DELETE FROM dbo.ComprasRemitentesPaquete WHERE Id = @id";
        public const string TABLA_RASTRO_REMITENTES_PAQUETE = "ComprasRemitentesPaquete";

        // NestoAPI#857i: Scripts/Issue857i_ComprasOrigenesAgencia.sql
        internal const string SQL_EXISTEN_ORIGENES = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.ComprasOrigenesAgencia', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_ORIGENES_AGENCIA = @"
SELECT o.Id, o.Agencia, o.Origen, RTRIM(o.Empresa) AS Empresa, RTRIM(o.Proveedor) AS Proveedor,
    (SELECT TOP 1 RTRIM(p.Nombre) FROM dbo.Proveedores p WITH (NOLOCK) WHERE p.Empresa = o.Empresa AND p.Número = o.Proveedor ORDER BY p.ProveedorPrincipal DESC) AS NombreProveedor,
    o.Veces, o.UltimaVez, o.Usuario
FROM dbo.ComprasOrigenesAgencia o WITH (NOLOCK)
ORDER BY o.Agencia, o.Origen, o.Veces DESC";
        internal const string SQL_GUARDAR_ORIGEN_AGENCIA = @"SET NOCOUNT ON;
UPDATE dbo.ComprasOrigenesAgencia WITH (UPDLOCK, HOLDLOCK) SET Veces = Veces + 1, UltimaVez = GETDATE(), Usuario = @usuario
WHERE Agencia = @agencia AND Origen = @origen AND Empresa = @empresa AND Proveedor = @proveedor;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ComprasOrigenesAgencia (Agencia, Origen, Empresa, Proveedor, Veces, UltimaVez, Usuario)
    VALUES (@agencia, @origen, @empresa, @proveedor, 1, GETDATE(), @usuario);";
        internal const string SQL_ORIGEN_AGENCIA_POR_ID = "SELECT Id, Agencia, Origen, RTRIM(Empresa) AS Empresa, RTRIM(Proveedor) AS Proveedor, " +
            "CAST(NULL AS nvarchar(100)) AS NombreProveedor, Veces, UltimaVez, Usuario FROM dbo.ComprasOrigenesAgencia WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id";
        internal const string SQL_BORRAR_ORIGEN_AGENCIA = "DELETE FROM dbo.ComprasOrigenesAgencia WHERE Id = @id";
        public const string TABLA_RASTRO_ORIGENES_AGENCIA = "ComprasOrigenesAgencia";
        public const int LONGITUD_ORIGEN = 10;
        public const string TABLA_RASTRO_DESCARTE = "CompraCorreoDescartado";

        // Reanálisis: solo lo derivado del análisis; {0} = las columnas de la entrega estimada si existen (Issue857c)
        internal const string SQL_ACTUALIZAR_ANALISIS = @"
UPDATE dbo.ComprasCorreosSeguimiento SET Agencia = @agencia, Codigo = @codigo, Url = @url, Seguimientos = @seguimientos, Extracto = @extracto,
    ProveedorPropuesto = @proveedor, PedidosCandidatos = @candidatos, RemitentePaquete = @remitentePaquete{0}
WHERE MensajeId = @mensajeId AND PedidoAplicado IS NULL AND ISNULL(Descartado, 0) = 0";
        // {0} = las de la entrega (Issue857c) seguidas de las del aviso del proveedor (Issue857e), las que existan
        internal const string SET_ENTREGA = ", EntregaEstimadaDia = @entregaDia, EntregaEstimadaDesde = @entregaDesde, EntregaEstimadaHasta = @entregaHasta, " +
            "DisponibleEstimado = @disponible, EsSalidaNuestra = @esSalida";

        internal static readonly string SQL_INSERTAR = SqlInsertar(false, false);

        internal const string SQL_EXISTEN_ADJUNTOS = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'NumAdjuntos') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'Adjuntos') IS NULL THEN 0 ELSE 1 END AS bit)";

        // Con las columnas de Scripts/Issue857b_ComprasCorreosHistoricoYAdjuntos.sql
        internal static readonly string SQL_INSERTAR_CON_ADJUNTOS = SqlInsertar(true, false);

        internal const string COLUMNAS_ADJUNTOS = "NumAdjuntos, Adjuntos";
        internal const string COLUMNAS_ADJUNTOS_NULAS = "CAST(NULL AS int) AS NumAdjuntos, CAST(NULL AS nvarchar(2000)) AS Adjuntos";

        // Scripts/Issue857c_ComprasCorreosEntregaEstimada.sql (las cinco van juntas)
        internal const string SQL_EXISTEN_ENTREGA = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EntregaEstimadaDia') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EntregaEstimadaDesde') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EntregaEstimadaHasta') IS NULL " +
            "OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'DisponibleEstimado') IS NULL OR COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'EsSalidaNuestra') IS NULL " +
            "THEN 0 ELSE 1 END AS bit)";
        internal const string COLUMNAS_ENTREGA = "EntregaEstimadaDia, EntregaEstimadaDesde, EntregaEstimadaHasta, DisponibleEstimado, EsSalidaNuestra";
        internal const string COLUMNAS_ENTREGA_NULAS = "CAST(NULL AS date) AS EntregaEstimadaDia, CAST(NULL AS time(0)) AS EntregaEstimadaDesde, " +
            "CAST(NULL AS time(0)) AS EntregaEstimadaHasta, CAST(NULL AS date) AS DisponibleEstimado, CAST(NULL AS bit) AS EsSalidaNuestra";

        /// <summary>Tras la comprobación de las columnas, cuánto vale lo sabido (así, lanzado el script, se nota sin reiniciar).</summary>
        internal static readonly TimeSpan CACHE_ADJUNTOS = TimeSpan.FromMinutes(10);
        private static readonly ColumnasOpcionales columnasAdjuntos = new ColumnasOpcionales(SQL_EXISTEN_ADJUNTOS);
        private static readonly ColumnasOpcionales columnasEntrega = new ColumnasOpcionales(SQL_EXISTEN_ENTREGA);
        private static readonly ColumnasOpcionales columnasAplicacion = new ColumnasOpcionales(SQL_EXISTE_APLICACION);
        private static readonly ColumnasOpcionales columnasAvisos = new ColumnasOpcionales(SQL_EXISTEN_AVISOS);
        private static readonly ColumnasOpcionales columnasEstado = new ColumnasOpcionales(SQL_EXISTE_ESTADO);
        private static readonly ColumnasOpcionales tablaConfirmaciones = new ColumnasOpcionales(SQL_EXISTEN_CONFIRMACIONES);
        private static readonly ColumnasOpcionales columnasLineas = new ColumnasOpcionales(SQL_EXISTEN_LINEAS);
        private static readonly ColumnasOpcionales columnasIntento = new ColumnasOpcionales(SQL_EXISTE_INTENTO);
        private static readonly ColumnasOpcionales tablaOrigenes = new ColumnasOpcionales(SQL_EXISTEN_ORIGENES);

        // NestoAPI#857g: Scripts/Issue857g_ComprasConfirmacionesProveedor.sql
        internal const string SQL_EXISTEN_CONFIRMACIONES = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.ComprasConfirmacionesProveedor', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";
        internal const string SQL_GUARDAR_CONFIRMACION = @"
UPDATE dbo.ComprasConfirmacionesProveedor WITH (UPDLOCK, HOLDLOCK)
SET Formato = @formato, PedidoProveedor = @pedidoProveedor, ReferenciaCliente = @referencia, Agencia = @agencia, ProveedorPropuesto = @proveedor,
    PedidosCandidatos = @candidatos, FechaModificacion = GETDATE()
WHERE MensajeId = @mensajeId;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ComprasConfirmacionesProveedor (MensajeId, Recibido, RemitenteDireccion, Formato, PedidoProveedor, ReferenciaCliente, Agencia,
        ProveedorPropuesto, PedidosCandidatos, FechaCaptura, FechaModificacion)
    VALUES (@mensajeId, @recibido, @remitente, @formato, @pedidoProveedor, @referencia, @agencia, @proveedor, @candidatos, GETDATE(), GETDATE());";
        internal const string SQL_LEER_CONFIRMACIONES = "SELECT Id, MensajeId, Recibido, RemitenteDireccion, Formato, PedidoProveedor, ReferenciaCliente, Agencia, " +
            "RTRIM(ProveedorPropuesto) AS ProveedorPropuesto, PedidosCandidatos FROM dbo.ComprasConfirmacionesProveedor WITH (NOLOCK) WHERE Recibido >= @desde ORDER BY Recibido, Id";

        /// <summary>Si existen unas columnas opcionales, con caché de <see cref="CACHE_ADJUNTOS"/>. Ante cualquier fallo, que no.</summary>
        private sealed class ColumnasOpcionales
        {
            private readonly string sql;
            private readonly object bloqueo = new object();
            private bool? existen;
            private DateTime comprobadasUtc;

            public ColumnasOpcionales(string sql)
            {
                this.sql = sql;
            }

            public bool Existen(Func<NVEntities> crearContexto)
            {
                lock (bloqueo)
                {
                    if (existen.HasValue && DateTime.UtcNow - comprobadasUtc < CACHE_ADJUNTOS)
                    {
                        return existen.Value;
                    }
                }
                bool resultado;
                try
                {
                    using (NVEntities db = crearContexto())
                    {
                        resultado = db.Database.SqlQuery<bool>(sql).FirstOrDefault();
                    }
                }
                catch (Exception)
                {
                    resultado = false;
                }
                lock (bloqueo)
                {
                    existen = resultado;
                    comprobadasUtc = DateTime.UtcNow;
                }
                return resultado;
            }
        }

        // {0} = FiltroTexto y LeerPdf (Issue857e) o sus valores por defecto
        internal const string SQL_REMITENTES_BASE = "SELECT Id, RTRIM(Agencia) AS Agencia, RTRIM(Remitente) AS Remitente, Activo, Usuario, FechaModificacion, {0} " +
            "FROM dbo.AgenciasEntradaRemitentes WITH (NOLOCK) ORDER BY Agencia, Remitente";
        internal const string COLUMNAS_REMITENTE_PDF = "FiltroTexto, LeerPdf, Ignorar";
        internal const string COLUMNAS_REMITENTE_PDF_NULAS = "CAST(NULL AS nvarchar(500)) AS FiltroTexto, CAST(0 AS bit) AS LeerPdf, CAST(0 AS bit) AS Ignorar";
        internal static readonly string SQL_REMITENTES = string.Format(SQL_REMITENTES_BASE, COLUMNAS_REMITENTE_PDF_NULAS);

        internal const string SQL_GUARDAR_REMITENTE = @"SET NOCOUNT ON;
DECLARE @id int = (SELECT TOP 1 Id FROM dbo.AgenciasEntradaRemitentes WHERE Remitente = @remitente);
IF @id IS NULL
BEGIN
    INSERT INTO dbo.AgenciasEntradaRemitentes (Agencia, Remitente, Activo, Usuario, FechaModificacion) VALUES (@agencia, @remitente, 1, @usuario, GETDATE());
    SET @id = CAST(SCOPE_IDENTITY() AS int);
END
ELSE
    UPDATE dbo.AgenciasEntradaRemitentes SET Agencia = @agencia, Activo = 1, Usuario = @usuario, FechaModificacion = GETDATE() WHERE Id = @id;
SELECT @id;";

        // NestoAPI#857e: con Scripts/Issue857e (Agencia puede ir a NULL: remitente de un proveedor)
        internal const string SQL_GUARDAR_REMITENTE_CON_PDF = @"SET NOCOUNT ON;
DECLARE @id int = (SELECT TOP 1 Id FROM dbo.AgenciasEntradaRemitentes WHERE Remitente = @remitente);
IF @id IS NULL
BEGIN
    INSERT INTO dbo.AgenciasEntradaRemitentes (Agencia, Remitente, Activo, Usuario, FechaModificacion, FiltroTexto, LeerPdf, Ignorar)
    VALUES (@agencia, @remitente, 1, @usuario, GETDATE(), @filtro, @leerPdf, @ignorar);
    SET @id = CAST(SCOPE_IDENTITY() AS int);
END
ELSE
    UPDATE dbo.AgenciasEntradaRemitentes SET Agencia = @agencia, Activo = 1, Usuario = @usuario, FechaModificacion = GETDATE(),
        FiltroTexto = @filtro, LeerPdf = @leerPdf, Ignorar = @ignorar WHERE Id = @id;
SELECT @id;";

        // NestoAPI#857e: al descartar un correo con ignorarRemitente=true. Si el remitente ya estaba, solo se marca Ignorar (lo demás no se toca);
        // si no, se da de alta sin agencia. Rastro en Modificaciones. Todo en una transacción (la del repositorio).
        internal const string SQL_IGNORAR_REMITENTE = @"SET NOCOUNT ON;
DECLARE @id int = (SELECT TOP 1 Id FROM dbo.AgenciasEntradaRemitentes WITH (UPDLOCK, HOLDLOCK) WHERE Remitente = @remitente);
IF @id IS NULL
BEGIN
    INSERT INTO dbo.AgenciasEntradaRemitentes (Agencia, Remitente, Activo, Usuario, FechaModificacion, FiltroTexto, LeerPdf, Ignorar)
    VALUES (NULL, @remitente, 1, @usuario, GETDATE(), NULL, 0, 1);
    SET @id = CAST(SCOPE_IDENTITY() AS int);
END
ELSE
    UPDATE dbo.AgenciasEntradaRemitentes SET Activo = 1, Ignorar = 1, Usuario = @usuario, FechaModificacion = GETDATE() WHERE Id = @id;
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario);
SELECT @id;";
        public const string TABLA_RASTRO_REMITENTE_IGNORADO = "CompraCorreoRemitenteIgnorado";

        internal const string SQL_DESACTIVAR_REMITENTE = "UPDATE dbo.AgenciasEntradaRemitentes SET Activo = 0, Usuario = @usuario, FechaModificacion = GETDATE() WHERE Id = @id";

        // El mismo filtro que la sombra del modo de servicio y el aviso de proveedor vencido: líneas -1/1 con Enviado.
        internal const string FILTRO_EN_AIRE = "c.Empresa IN (@empresa, @espejo) AND " + LINEAS_EN_AIRE;

        /// <summary>
        /// Histórico: los en el aire de ahora y los que se han recibido (alguna línea con albarán) desde @desde. Una consulta por
        /// lanzamiento del histórico, fuera de horario.
        /// </summary>
        internal const string FILTRO_DESDE = "c.Empresa IN (@empresa, @espejo) AND ((c.Estado IN (-1, 1) AND c.Enviado = 1) " +
            "OR (c.Estado >= 2 AND c.FechaAlbarán >= @desde))";

        // {0} = el filtro. FechaPedido/FechaRecibidoEntero solo hacen falta en el histórico (en el job, NULL).
        internal const string SQL_PEDIDOS = @"
SELECT RTRIM(c.Empresa) AS Empresa, c.Número AS Pedido, RTRIM(MAX(c.NºProveedor)) AS Proveedor, MAX(cab.[Fecha Modificación]) AS FechaEnvio,
    COUNT(*) AS LineasPendientes,
    (SELECT COUNT(*) FROM dbo.LinPedidoCmp r WITH (NOLOCK) WHERE r.Empresa = c.Empresa AND r.Número = c.Número AND r.Estado >= 2) AS LineasYaRecibidas,
    {1}
FROM dbo.LinPedidoCmp c WITH (NOLOCK)
LEFT JOIN dbo.CabPedidoCmp cab WITH (NOLOCK) ON cab.Empresa = c.Empresa AND cab.Número = c.Número
WHERE {0}
GROUP BY c.Empresa, c.Número";

        internal const string FECHAS_SIN_HISTORICO = "CAST(NULL AS datetime) AS FechaPedido, CAST(NULL AS datetime) AS FechaRecibidoEntero";
        internal const string FECHAS_HISTORICO = "MAX(cab.Fecha) AS FechaPedido, " +
            "CASE WHEN SUM(CASE WHEN c.Estado IN (-1, 1) THEN 1 ELSE 0 END) > 0 THEN NULL ELSE MAX(c.FechaAlbarán) END AS FechaRecibidoEntero";

        internal static readonly string SQL_PEDIDOS_EN_AIRE = string.Format(SQL_PEDIDOS, FILTRO_EN_AIRE, FECHAS_SIN_HISTORICO);
        internal static readonly string SQL_PEDIDOS_DESDE = string.Format(SQL_PEDIDOS, FILTRO_DESDE, FECHAS_HISTORICO);

        internal const string SQL_PROVEEDORES = @"
SELECT RTRIM(p.Empresa) AS Empresa, RTRIM(p.Número) AS Proveedor, RTRIM(p.Nombre) AS Nombre, RTRIM(p.Web) AS Web, p.ProveedorPrincipal,
    CAST(ISNULL(p.ControlPendientes, 0) AS bit) AS ControlPendientes
FROM dbo.Proveedores p WITH (NOLOCK)
WHERE p.Empresa IN (@empresa, @espejo)
  AND p.Número IN (SELECT DISTINCT c.NºProveedor FROM dbo.LinPedidoCmp c WITH (NOLOCK) WHERE {0})";

        internal const string SQL_CONTACTOS = @"
SELECT RTRIM(pc.Empresa) AS Empresa, RTRIM(pc.NºProveedor) AS Proveedor, RTRIM(pc.CorreoElectrónico) AS Correo
FROM dbo.PersonasContactoProveedor pc WITH (NOLOCK)
WHERE pc.Empresa IN (@empresa, @espejo) AND pc.CorreoElectrónico IS NOT NULL AND pc.CorreoElectrónico LIKE '%@%'
  AND pc.NºProveedor IN (SELECT DISTINCT c.NºProveedor FROM dbo.LinPedidoCmp c WITH (NOLOCK) WHERE {0})";

        internal static readonly string SQL_PROVEEDORES_EN_AIRE = string.Format(SQL_PROVEEDORES, FILTRO_EN_AIRE);

        /// <summary>
        /// NestoAPI#897: el primer envío de cada pedido (dbo.PedidosCompraEnvios, Scripts/Issue853). Sin la tabla, ninguna fila (la sentencia que la
        /// nombra no se compila si no se ejecuta). {0} = el filtro de los pedidos.
        /// </summary>
        internal const string SQL_PRIMEROS_ENVIOS = @"
IF OBJECT_ID(N'dbo.PedidosCompraEnvios', N'U') IS NOT NULL
    SELECT RTRIM(e.Empresa) AS Empresa, e.Pedido AS Pedido, e.FechaEnvio AS FechaEnvio
    FROM dbo.PedidosCompraEnvios e WITH (NOLOCK)
    WHERE e.Empresa IN (@empresa, @espejo)
      AND e.Pedido IN (SELECT DISTINCT c.Número FROM dbo.LinPedidoCmp c WITH (NOLOCK) WHERE {0})
ELSE
    SELECT CAST(NULL AS varchar(3)) AS Empresa, CAST(0 AS int) AS Pedido, CAST(NULL AS datetime) AS FechaEnvio WHERE 1 = 0";

        internal static readonly string SQL_PRIMEROS_ENVIOS_EN_AIRE = string.Format(SQL_PRIMEROS_ENVIOS, FILTRO_EN_AIRE);
        internal static readonly string SQL_CONTACTOS_EN_AIRE = string.Format(SQL_CONTACTOS, FILTRO_EN_AIRE);

        internal const string COLUMNAS_FILA = "Id, MensajeId, Recibido, RemitenteDireccion, RemitenteDominio, Asunto, Agencia, Codigo, Url, Seguimientos, " +
            "Extracto, ProveedorPropuesto, PedidosCandidatos, FechaCaptura, EmpresaReal, PedidoReal, FechaAlbaranReal";

        internal const string SQL_PENDIENTES_MEDIR = @"
SELECT TOP 500 " + COLUMNAS_FILA + ", " + COLUMNAS_ADJUNTOS_NULAS + ", " + COLUMNAS_ENTREGA_NULAS + ", " + COLUMNAS_APLICACION_NULAS + ", " + COLUMNAS_AVISOS_NULAS + ", " + COLUMNAS_ESTADO_NULAS + ", " + COLUMNAS_LINEAS_NULAS + ", " + COLUMNAS_INTENTO_NULAS + @"
FROM dbo.ComprasCorreosSeguimiento WITH (NOLOCK)
WHERE PedidoReal IS NULL AND PedidosCandidatos IS NOT NULL AND Recibido >= @desde
ORDER BY Recibido";

        // Por la clave (Id, el índice agrupado), de @cuantos en @cuantos
        internal const string SQL_PENDIENTES_MEDIR_POR_ID = @"
SELECT TOP (@cuantos) " + COLUMNAS_FILA + ", " + COLUMNAS_ADJUNTOS_NULAS + ", " + COLUMNAS_ENTREGA_NULAS + ", " + COLUMNAS_APLICACION_NULAS + ", " + COLUMNAS_AVISOS_NULAS + ", " + COLUMNAS_ESTADO_NULAS + ", " + COLUMNAS_LINEAS_NULAS + ", " + COLUMNAS_INTENTO_NULAS + @"
FROM dbo.ComprasCorreosSeguimiento WITH (NOLOCK)
WHERE Id > @despues AND PedidoReal IS NULL AND PedidosCandidatos IS NOT NULL AND Recibido >= @desde
ORDER BY Id";

        // Por la clave de LinPedidoCmp (Empresa, Número): un día de albarán por fila (un pedido recibido en dos veces da dos).
        internal const string SQL_ALBARANES = @"
SELECT RTRIM(l.Empresa) AS Empresa, l.Número AS Pedido, CAST(CAST(l.FechaAlbarán AS date) AS datetime) AS FechaAlbaran
FROM dbo.LinPedidoCmp l WITH (NOLOCK)
WHERE l.Empresa IN (@empresa, @espejo) AND l.Número IN ({0}) AND l.Estado >= 2 AND l.FechaAlbarán IS NOT NULL
GROUP BY l.Empresa, l.Número, CAST(l.FechaAlbarán AS date)";

        internal const string SQL_GUARDAR_REAL = "UPDATE dbo.ComprasCorreosSeguimiento SET EmpresaReal = @empresa, PedidoReal = @pedido, FechaAlbaranReal = @fecha " +
            "WHERE Id = @id AND PedidoReal IS NULL";

        // {0} = las columnas de los adjuntos (o NULL sin el script Issue857b); {1} = las de la entrega estimada (o NULL sin Issue857c)
        internal const string SQL_CORREOS = @"
SELECT TOP 2000 " + COLUMNAS_FILA + @", {0}, {1}
FROM dbo.ComprasCorreosSeguimiento WITH (NOLOCK)
WHERE Recibido >= @desde
ORDER BY Recibido DESC";

        private const int TAMANO_LOTE_IN = 200;

        private class FilaPedido
        {
            public string Empresa { get; set; }
            public int Pedido { get; set; }
            public string Proveedor { get; set; }
            public DateTime? FechaEnvio { get; set; }
            public DateTime? FechaPedido { get; set; }
            public DateTime? FechaRecibidoEntero { get; set; }
            public int LineasPendientes { get; set; }
            public int LineasYaRecibidas { get; set; }
        }

        private class FilaProveedor
        {
            public string Empresa { get; set; }
            public string Proveedor { get; set; }
            public string Nombre { get; set; }
            public string Web { get; set; }
            public bool ProveedorPrincipal { get; set; }
            public bool ControlPendientes { get; set; }
        }

        private class FilaPrimerEnvio
        {
            public string Empresa { get; set; }
            public int Pedido { get; set; }
            public DateTime? FechaEnvio { get; set; }
        }

        private class FilaContacto
        {
            public string Empresa { get; set; }
            public string Proveedor { get; set; }
            public string Correo { get; set; }
        }

        private readonly Func<NVEntities> crearContexto;

        public RepositorioCorreosSeguimiento(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public bool TablasExisten()
        {
            try
            {
                using (NVEntities db = crearContexto())
                {
                    return db.Database.SqlQuery<bool>(SQL_EXISTE).FirstOrDefault();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool AdjuntosDisponibles() => columnasAdjuntos.Existen(crearContexto);

        /// <summary>¿Tiene ComprasCorreosSeguimiento las columnas de la entrega estimada y EsSalidaNuestra (Scripts/Issue857c)? Con caché.</summary>
        public bool EntregaEstimadaDisponible() => columnasEntrega.Existen(crearContexto);

        public async Task<string> LeerEstado(string buzon)
        {
            using (NVEntities db = crearContexto())
            {
                return (await db.Database.SqlQuery<string>(SQL_LEER_ESTADO, Texto("@buzon", buzon, 100)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            }
        }

        public async Task GuardarEstado(string buzon, string enlace, string ultimoError)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_ESTADO, Texto("@buzon", buzon, 100), Texto("@enlace", enlace, -1),
                    Texto("@error", TextoCorreo.Recortar(ultimoError, 500), 500)).ConfigureAwait(false);
            }
        }

        public async Task<bool> Insertar(CorreoSeguimientoFila fila)
        {
            bool conAdjuntos = AdjuntosDisponibles();
            bool conEntrega = EntregaEstimadaDisponible();
            bool conAplicacion = AplicacionDisponible();
            using (NVEntities db = crearContexto())
            {
                var parametros = new List<SqlParameter>
                {
                    Texto("@mensajeId", fila.MensajeId, 450),
                    new SqlParameter("@recibido", SqlDbType.DateTime) { Value = fila.Recibido },
                    Texto("@remitente", fila.RemitenteDireccion, 255),
                    Texto("@dominio", fila.RemitenteDominio, 255),
                    Texto("@asunto", fila.Asunto, 255)
                };
                parametros.AddRange(ParametrosAnalisis(fila));
                if (conAdjuntos)
                {
                    parametros.Add(new SqlParameter("@numAdjuntos", SqlDbType.Int) { Value = (object)fila.NumAdjuntos ?? DBNull.Value });
                    parametros.Add(Texto("@adjuntos", fila.Adjuntos, ResumenAdjuntos.LONGITUD_JSON));
                }
                if (conEntrega)
                {
                    parametros.AddRange(ParametrosEntrega(fila));
                }
                if (conAplicacion)
                {
                    parametros.Add(Texto("@remitentePaquete", fila.RemitentePaquete, ExtractorRemitentePaquete.LONGITUD));
                }
                bool conAvisos = AvisosProveedorDisponibles();
                if (conAvisos)
                {
                    parametros.AddRange(ParametrosAvisos(fila));
                }
                bool conEstado = EstadoEnvioDisponible();
                if (conEstado)
                {
                    parametros.AddRange(ParametrosEstado(fila));
                }
                bool conLineas = LineasAvisoDisponibles();
                if (conLineas)
                {
                    parametros.Add(Texto("@lineasAviso", fila.LineasAviso, -1));
                }
                bool conIntento = IntentoFallidoDisponible();
                if (conIntento)
                {
                    parametros.AddRange(ParametrosIntento(fila));
                }
                int filas = await db.Database.ExecuteSqlCommandAsync(SqlInsertar(conAdjuntos, conEntrega, conAplicacion, conAvisos, conEstado, conLineas, conIntento), parametros.ToArray())
                    .ConfigureAwait(false);
                return filas > 0;
            }
        }

        private static IEnumerable<SqlParameter> ParametrosAvisos(CorreoSeguimientoFila fila) => new[]
        {
            new SqlParameter("@avisoProveedor", SqlDbType.Bit) { Value = (object)fila.AvisoProveedor ?? DBNull.Value },
            new SqlParameter("@pedidoEnAdjunto", SqlDbType.Int) { Value = (object)fila.PedidoEnAdjunto ?? DBNull.Value },
            Texto("@adjuntoLeido", fila.AdjuntoLeido, LONGITUD_ADJUNTO_LEIDO)
        };

        public bool AvisosProveedorDisponibles() => columnasAvisos.Existen(crearContexto);

        public bool EstadoEnvioDisponible() => columnasEstado.Existen(crearContexto);

        public bool ConfirmacionesDisponibles() => tablaConfirmaciones.Existen(crearContexto);

        public bool LineasAvisoDisponibles() => columnasLineas.Existen(crearContexto);

        /// <summary>30/11/26: ¿tiene ComprasCorreosSeguimiento IntentoFallidoDia y MotivoIntentoFallido (Scripts/Issue857k)? Con caché. Sin ellas, como antes.</summary>
        public bool IntentoFallidoDisponible() => columnasIntento.Existen(crearContexto);

        private static IEnumerable<SqlParameter> ParametrosIntento(CorreoSeguimientoFila fila) => new[]
        {
            new SqlParameter("@intentoDia", SqlDbType.Date) { Value = (object)fila.IntentoFallidoDia?.Date ?? DBNull.Value },
            Texto("@intentoMotivo", fila.MotivoIntentoFallido, ReglaIntentoEntregaFallido.LONGITUD_MOTIVO)
        };

        private class FilaLineaAviso
        {
            public string Tipo { get; set; }
            public string Empresa { get; set; }
            public int Pedido { get; set; }
            public int NumeroOrden { get; set; }
            public string Producto { get; set; }
            public int Cantidad { get; set; }
            public string Proveedor { get; set; }
            public string Referencia { get; set; }
        }

        public async Task<DatosLineasAviso> LeerLineasAviso(IEnumerable<string> proveedores)
        {
            List<string> lista = (proveedores ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(TAMANO_LOTE_IN).ToList();
            if (!lista.Any())
            {
                return new DatosLineasAviso();
            }
            var parametros = new List<SqlParameter>(Empresas(Constantes.Empresas.EMPRESA_POR_DEFECTO));
            var nombres = new List<string>();
            for (int i = 0; i < lista.Count; i++)
            {
                nombres.Add("@pv" + i);
                parametros.Add(new SqlParameter("@pv" + i, SqlDbType.Char, 10) { Value = lista[i] });
            }
            string enLista = string.Join(", ", nombres);
            string sql = string.Format(SQL_LINEAS_AVISO, string.Format(FILTRO_LINEAS_AVISO_PROVEEDORES, enLista), string.Format(FILTRO_REFERENCIAS_PROVEEDORES, enLista));
            return await LeerFilasLineasAviso(sql, parametros.ToArray()).ConfigureAwait(false);
        }

        public Task<DatosLineasAviso> LeerLineasAvisoDelPedido(string empresa, int pedido)
        {
            var parametros = new List<SqlParameter>(Empresas(Constantes.Empresas.EMPRESA_POR_DEFECTO))
            {
                new SqlParameter("@empresaPedido", SqlDbType.Char, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() },
                new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido }
            };
            return LeerFilasLineasAviso(string.Format(SQL_LINEAS_AVISO, FILTRO_LINEAS_AVISO_PEDIDO, FILTRO_REFERENCIAS_PEDIDO), parametros.ToArray());
        }

        private async Task<DatosLineasAviso> LeerFilasLineasAviso(string sql, SqlParameter[] parametros)
        {
            using (NVEntities db = crearContexto())
            {
                List<FilaLineaAviso> filas = await db.Database.SqlQuery<FilaLineaAviso>(sql, parametros).ToListAsync().ConfigureAwait(false);
                return new DatosLineasAviso
                {
                    Lineas = filas.Where(f => f.Tipo == "L").Select(f => new LineaEnAireAviso
                    {
                        Empresa = f.Empresa, Pedido = f.Pedido, NumeroOrden = f.NumeroOrden, Producto = f.Producto, Cantidad = f.Cantidad, Proveedor = f.Proveedor
                    }).ToList(),
                    Referencias = filas.Where(f => f.Tipo == "R").Select(f => new ReferenciaProductoProveedor
                    {
                        Proveedor = f.Proveedor, Producto = f.Producto, ReferenciaProveedor = f.Referencia
                    }).ToList()
                };
            }
        }

        public async Task<bool> GuardarConfirmacion(ConfirmacionPedidoProveedorFila fila)
        {
            if (fila == null || string.IsNullOrWhiteSpace(fila.MensajeId) || string.IsNullOrWhiteSpace(fila.PedidoProveedor))
            {
                return false;
            }
            using (NVEntities db = crearContexto())
            {
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_CONFIRMACION,
                    Texto("@mensajeId", fila.MensajeId, 450),
                    new SqlParameter("@recibido", SqlDbType.DateTime) { Value = fila.Recibido },
                    Texto("@remitente", fila.RemitenteDireccion, 255),
                    Texto("@formato", fila.Formato, 50),
                    Texto("@pedidoProveedor", fila.PedidoProveedor, 40),
                    Texto("@referencia", fila.ReferenciaCliente, 40),
                    Texto("@agencia", fila.Agencia, 50),
                    Texto("@proveedor", fila.ProveedorPropuesto, 10),
                    Texto("@candidatos", fila.PedidosCandidatos, 2000)).ConfigureAwait(false);
                return filas > 0;
            }
        }

        public async Task<List<ConfirmacionPedidoProveedorFila>> LeerConfirmaciones(DateTime desde)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<ConfirmacionPedidoProveedorFila>(SQL_LEER_CONFIRMACIONES,
                    new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde }).ToListAsync().ConfigureAwait(false);
            }
        }

        private static IEnumerable<SqlParameter> ParametrosEstado(CorreoSeguimientoFila fila) => new[]
        {
            Texto("@estadoEnvio", fila.EstadoEnvio, LONGITUD_ESTADO_ENVIO),
            Texto("@origenEntrega", fila.OrigenEntrega, OrigenEntregaCorreo.LONGITUD)
        };

        public async Task GuardarConsulta(int id, EntregaAgencia respuesta, DateTime consultadaEl)
        {
            EntregaEstimada entrega = respuesta?.Estado == EstadoEnvioAgencia.Entregado ? null : respuesta?.Entrega;
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_CONSULTA,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    Texto("@estadoEnvio", respuesta?.Estado?.ToString(), LONGITUD_ESTADO_ENVIO),
                    new SqlParameter("@consultadaEl", SqlDbType.DateTime) { Value = consultadaEl },
                    new SqlParameter("@entregaDia", SqlDbType.Date) { Value = (object)entrega?.Dia.Date ?? DBNull.Value },
                    new SqlParameter("@entregaDesde", SqlDbType.Time) { Scale = 0, Value = (object)entrega?.Desde ?? DBNull.Value },
                    new SqlParameter("@entregaHasta", SqlDbType.Time) { Scale = 0, Value = (object)entrega?.Hasta ?? DBNull.Value },
                    Texto("@origenEntrega", OrigenEntregaCorreo.CONSULTA, OrigenEntregaCorreo.LONGITUD)).ConfigureAwait(false);
            }
        }

        private static IEnumerable<SqlParameter> ParametrosEntrega(CorreoSeguimientoFila fila) => new[]
        {
            new SqlParameter("@entregaDia", SqlDbType.Date) { Value = (object)fila.EntregaEstimadaDia?.Date ?? DBNull.Value },
            new SqlParameter("@entregaDesde", SqlDbType.Time) { Scale = 0, Value = (object)fila.EntregaEstimadaDesde ?? DBNull.Value },
            new SqlParameter("@entregaHasta", SqlDbType.Time) { Scale = 0, Value = (object)fila.EntregaEstimadaHasta ?? DBNull.Value },
            new SqlParameter("@disponible", SqlDbType.Date) { Value = (object)fila.DisponibleEstimado?.Date ?? DBNull.Value },
            new SqlParameter("@esSalida", SqlDbType.Bit) { Value = (object)fila.EsSalidaNuestra ?? DBNull.Value }
        };

        /// <summary>Lo derivado del análisis (lo mismo que el INSERT, sin MensajeId, Recibido, remitente ni asunto).</summary>
        private static IEnumerable<SqlParameter> ParametrosAnalisis(CorreoSeguimientoFila fila) => new[]
        {
            Texto("@agencia", fila.Agencia, 50),
            Texto("@codigo", fila.Codigo, 50),
            Texto("@url", fila.Url, 1000),
            Texto("@seguimientos", fila.Seguimientos, 4000),
            Texto("@extracto", fila.Extracto, 600),
            Texto("@proveedor", fila.ProveedorPropuesto, 10),
            Texto("@candidatos", fila.PedidosCandidatos, 2000)
        };

        public bool AplicacionDisponible() => columnasAplicacion.Existen(crearContexto);

        public async Task<int?> IdDe(string mensajeId)
        {
            using (NVEntities db = crearContexto())
            {
                return (await db.Database.SqlQuery<int>("SELECT Id FROM dbo.ComprasCorreosSeguimiento WITH (NOLOCK) WHERE MensajeId = @mensajeId",
                    Texto("@mensajeId", mensajeId, 450)).ToListAsync().ConfigureAwait(false)).Cast<int?>().FirstOrDefault();
            }
        }

        public async Task<CorreoSeguimientoFila> LeerCorreo(int id)
        {
            using (NVEntities db = crearContexto())
            {
                string sql = "SELECT " + COLUMNAS_FILA + ", " + ColumnasOpcionalesSelect() + " FROM dbo.ComprasCorreosSeguimiento WITH (NOLOCK) WHERE Id = @id";
                return (await db.Database.SqlQuery<CorreoSeguimientoFila>(sql, new SqlParameter("@id", SqlDbType.Int) { Value = id })
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            }
        }

        private class FilaBloqueo
        {
            public string EmpresaAplicada { get; set; }
            public int? PedidoAplicado { get; set; }
        }

        public async Task<ResultadoAplicacionFecha> AplicarFecha(PeticionAplicacionFecha peticion)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                var resultado = new ResultadoAplicacionFecha();
                SqlParameter Id() => new SqlParameter("@id", SqlDbType.Int) { Value = peticion.CorreoId };
                SqlParameter[] Pedido() => new[]
                {
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = peticion.Empresa },
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = peticion.Pedido }
                };

                FilaBloqueo correo = (await db.Database.SqlQuery<FilaBloqueo>(SQL_BLOQUEAR_CORREO, Id()).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (correo == null)
                {
                    resultado.Estado = EstadoAplicacionFecha.NoExisteCorreo;
                    return resultado;
                }
                resultado.EmpresaAnterior = correo.EmpresaAplicada;
                resultado.PedidoAnterior = correo.PedidoAplicado;
                resultado.LineasAntes = await db.Database.SqlQuery<LineaCompraCorreo>(SQL_LINEAS_PEDIDO_EN_AIRE, Pedido()).ToListAsync().ConfigureAwait(false);
                // 20/11/26: con líneas del aviso, solo esas (por su nº de orden); sin ellas, todo el pedido (como antes)
                resultado.LineasAntes = ReglaAplicacionCorreo.DelAviso(resultado.LineasAntes, peticion.Ordenes);
                resultado.Proveedor = resultado.LineasAntes.Select(l => l.Proveedor).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

                // Ya aplicado (a ese pedido, o a otro sin pedir reasignar): no se toca nada
                EstadoAplicacionFecha? bloqueo = ReglaAplicacionCorreo.Bloqueo(correo.EmpresaAplicada, correo.PedidoAplicado, peticion.Empresa, peticion.Pedido, peticion.Reasignar, peticion.Corregir);
                if (bloqueo.HasValue)
                {
                    resultado.Estado = bloqueo.Value;
                    return resultado;
                }
                if (!resultado.LineasAntes.Any())
                {
                    resultado.Estado = EstadoAplicacionFecha.NoEnElAire;
                    return resultado;
                }

                // 30/11/26: con un intento de entrega fallido, solo se retrasa lo que puso el propio envío (las demás líneas, respetadas)
                (List<LineaCompraCorreo> cambian, List<LineaCompraCorreo> respetadas) = ReglaIntentoEntregaFallido.Filtrar(
                    ReglaAplicacionCorreo.QueCambian(resultado.LineasAntes, peticion.Fecha), peticion);
                resultado.LineasRespetadas = respetadas;
                // 03/12/26: la agencia dice que ya está entregado: solo lo futuro de este envío pasa a hoy; si no hay nada, ni se escribe ni se marca
                (cambian, resultado.LineasDeOtroEnvio) = ReglaEntregaConfirmada.Filtrar(cambian, peticion);
                if (peticion.EntregaConfirmada && !cambian.Any())
                {
                    resultado.Estado = EstadoAplicacionFecha.SinAdelantar;
                    return resultado;
                }
                if (cambian.Any())
                {
                    var parametrosCambio = Pedido().Concat(new[]
                    {
                        new SqlParameter("@fecha", SqlDbType.DateTime) { Value = peticion.Fecha.Date },
                        new SqlParameter("@usuario", SqlDbType.VarChar, 30) { Value = TextoCorreo.Recortar(peticion.UsuarioLineas, 30) ?? "DESCONOCIDO" }
                    }).ToList();
                    string sqlCambio = SQL_CAMBIAR_FECHA;
                    // Con líneas respetadas, el UPDATE solo a las que se pueden cambiar (por su nº de orden)
                    // 03/12/26: con una entrega confirmada, siempre por nº de orden (solo las que se adelantan)
                    List<int> filtroOrdenes = respetadas.Any() || peticion.EntregaConfirmada ? cambian.Select(l => l.NumeroOrden).ToList() : peticion.Ordenes;
                    if (filtroOrdenes != null)
                    {
                        List<int> ordenes = filtroOrdenes.Distinct().ToList();
                        sqlCambio += string.Format(FILTRO_ORDENES, string.Join(", ", ordenes.Select((o, i) => "@o" + i)));
                        parametrosCambio.AddRange(ordenes.Select((o, i) => new SqlParameter("@o" + i, SqlDbType.Int) { Value = o }));
                    }
                    resultado.LineasCambiadas = await db.Database.ExecuteSqlCommandAsync(sqlCambio, parametrosCambio.ToArray()).ConfigureAwait(false);
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                        Texto("@tabla", RastroAplicacionFecha.TABLA, 100),
                        Texto("@anterior", RastroAplicacionFecha.Anterior(peticion, cambian), -1),
                        Texto("@nuevo", RastroAplicacionFecha.Nuevo(peticion, resultado.LineasCambiadas, correo.EmpresaAplicada, correo.PedidoAplicado), -1),
                        Texto("@usuarioRastro", peticion.AplicadoPor, 100)).ConfigureAwait(false);
                }
                bool conLineas = LineasAvisoDisponibles();
                var parametrosMarca = Pedido().Concat(new[]
                {
                    Id(),
                    new SqlParameter("@fecha", SqlDbType.Date) { Value = peticion.Fecha.Date },
                    Texto("@aplicadoPor", peticion.AplicadoPor, 50),
                    new SqlParameter("@eligioSugerido", SqlDbType.Bit) { Value = (object)peticion.EligioSugerido ?? DBNull.Value }
                }).ToList();
                if (conLineas)
                {
                    // Sin líneas del aviso, NULL (todo el pedido; también al reasignar a un pedido con el que no casa)
                    parametrosMarca.Add(Texto("@lineasAplicadas", peticion.Ordenes == null ? null : LineasAvisoCorreo.SerializarAplicadas(peticion.LineasCasadas), -1));
                }
                _ = await db.Database.ExecuteSqlCommandAsync(string.Format(SQL_MARCAR_APLICADO, conLineas ? SET_LINEAS_APLICADAS : string.Empty),
                    parametrosMarca.ToArray()).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(peticion.DescarteQuitado))
                {
                    // 30/11/26: constancia de que estaba descartado (y por quién), cambie o no alguna fecha
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                        Texto("@tabla", RastroAplicacionFecha.TABLA_DESCARTE_QUITADO, 100),
                        Texto("@anterior", RastroAplicacionFecha.AnteriorDescarte(peticion), -1),
                        Texto("@nuevo", RastroAplicacionFecha.NuevoDescarte(peticion), -1),
                        Texto("@usuarioRastro", peticion.AplicadoPor, 100)).ConfigureAwait(false);
                }
                transaccion.Commit();
                // Carlos 03/12/26: un correo aplicado rehabilita el pedido de compra viejo: que la siguiente lectura vaya a la BD
                ConfirmacionesPedidoCompra.Olvidar();
                resultado.Estado = EstadoAplicacionFecha.Aplicada;
                return resultado;
            }
        }

        public async Task<bool> ActualizarAsignacion(int id, string proveedor, string candidatos)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.ExecuteSqlCommandAsync(SQL_ACTUALIZAR_ASIGNACION, new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    Texto("@proveedor", proveedor, 10), Texto("@candidatos", candidatos, 2000)).ConfigureAwait(false) > 0;
            }
        }

        public async Task MarcarAvisado(int id)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_MARCAR_AVISADO, new SqlParameter("@id", SqlDbType.Int) { Value = id }).ConfigureAwait(false);
            }
        }

        public async Task<CorreoSeguimientoFila> Descartar(int id, string usuario)
        {
            CorreoSeguimientoFila fila = await LeerCorreo(id).ConfigureAwait(false);
            if (fila == null || fila.PedidoAplicado.HasValue || fila.Descartado == true)
            {
                return fila;
            }
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_DESCARTAR, new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    Texto("@usuario", usuario, 50)).ConfigureAwait(false);
                if (filas > 0)
                {
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                        Texto("@tabla", TABLA_RASTRO_DESCARTE, 100),
                        Texto("@anterior", Newtonsoft.Json.JsonConvert.SerializeObject(new { CorreoId = id, fila.Agencia, fila.Codigo, fila.RemitenteDireccion, fila.Asunto }), -1),
                        Texto("@nuevo", "Descartado: no es de ninguna compra", -1),
                        Texto("@usuarioRastro", usuario, 100)).ConfigureAwait(false);
                }
                transaccion.Commit();
            }
            return fila;
        }

        public async Task<List<RemitentePaqueteRecordado>> LeerRemitentesPaquete()
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<RemitentePaqueteRecordado>(SQL_REMITENTES_PAQUETE).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<int> GuardarRemitentePaquete(string remitente, string empresa, string proveedor, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                return (await db.Database.SqlQuery<int>(SQL_GUARDAR_REMITENTE_PAQUETE, Texto("@remitente", remitente, ExtractorRemitentePaquete.LONGITUD),
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa }, Texto("@proveedor", proveedor, 10),
                    Texto("@usuario", usuario, 50)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            }
        }

        public async Task<bool> BorrarRemitentePaquete(int id, string usuario)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                RemitentePaqueteRecordado actual = (await db.Database.SqlQuery<RemitentePaqueteRecordado>(SQL_REMITENTE_PAQUETE_POR_ID,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (actual == null)
                {
                    return false;
                }
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_BORRAR_REMITENTE_PAQUETE, new SqlParameter("@id", SqlDbType.Int) { Value = id }).ConfigureAwait(false);
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                    Texto("@tabla", TABLA_RASTRO_REMITENTES_PAQUETE, 100),
                    Texto("@anterior", Newtonsoft.Json.JsonConvert.SerializeObject(new { actual.Id, actual.RemitentePaquete, actual.Empresa, actual.Proveedor, actual.Usuario }), -1),
                    Texto("@nuevo", "(borrado)", -1),
                    Texto("@usuarioRastro", usuario, 100)).ConfigureAwait(false);
                transaccion.Commit();
                return true;
            }
        }

        public async Task<RemitentePaqueteEnsenado> EnsenarRemitentePaquete(string remitente, string empresa, string proveedor, string usuario)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                RemitentePaqueteRecordado anterior = (await db.Database.SqlQuery<RemitentePaqueteRecordado>(SQL_REMITENTE_PAQUETE_POR_REMITENTE,
                    Texto("@remitente", remitente, ExtractorRemitentePaquete.LONGITUD)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                var resultado = new RemitentePaqueteEnsenado { Anterior = anterior };
                if (ReglaEnsenarRemitentePaquete.Igual(anterior, empresa, proveedor))
                {
                    resultado.Fila = anterior;
                    transaccion.Commit();
                    return resultado;
                }
                int id = (await db.Database.SqlQuery<int>(SQL_GUARDAR_REMITENTE_PAQUETE, Texto("@remitente", remitente, ExtractorRemitentePaquete.LONGITUD),
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa }, Texto("@proveedor", proveedor, 10),
                    Texto("@usuario", usuario, 50)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                    Texto("@tabla", TABLA_RASTRO_REMITENTES_PAQUETE, 100),
                    Texto("@anterior", anterior == null ? "(nuevo)"
                        : Newtonsoft.Json.JsonConvert.SerializeObject(new { anterior.Id, anterior.RemitentePaquete, anterior.Empresa, anterior.Proveedor, anterior.Usuario }), -1),
                    Texto("@nuevo", Newtonsoft.Json.JsonConvert.SerializeObject(new { Id = id, RemitentePaquete = remitente, Empresa = empresa, Proveedor = proveedor, Usuario = usuario, Origen = "A mano" }), -1),
                    Texto("@usuarioRastro", usuario, 100)).ConfigureAwait(false);
                resultado.Fila = (await db.Database.SqlQuery<RemitentePaqueteRecordado>(SQL_REMITENTE_PAQUETE_POR_ID,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                transaccion.Commit();
                return resultado;
            }
        }

        public async Task<string> LeerNombreProveedor(string empresa, string proveedor)
        {
            using (NVEntities db = crearContexto())
            {
                return (await db.Database.SqlQuery<string>(SQL_NOMBRE_PROVEEDOR, new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa },
                    Texto("@proveedor", proveedor, 10)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            }
        }

        private class FilaEstadoPedido
        {
            public string Proveedor { get; set; }
            public int Lineas { get; set; }
            public int LineasEnAire { get; set; }
            public int LineasSinEnviar { get; set; }
            public int LineasRecibidas { get; set; }
        }

        public async Task<EstadoPedidoCompraCorreo> LeerEstadoPedido(string empresa, int pedido)
        {
            SqlParameter[] Parametros() => new[]
            {
                new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa },
                new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido }
            };
            using (NVEntities db = crearContexto())
            {
                FilaEstadoPedido fila = (await db.Database.SqlQuery<FilaEstadoPedido>(SQL_ESTADO_PEDIDO, Parametros()).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                var estado = new EstadoPedidoCompraCorreo
                {
                    Empresa = empresa, Pedido = pedido, Proveedor = fila?.Proveedor, Lineas = fila?.Lineas ?? 0, LineasEnAire = fila?.LineasEnAire ?? 0,
                    LineasSinEnviar = fila?.LineasSinEnviar ?? 0, LineasRecibidas = fila?.LineasRecibidas ?? 0
                };
                if (estado.LineasRecibidas > 0)
                {
                    estado.Albaranes = await db.Database.SqlQuery<DateTime>(SQL_ALBARANES_PEDIDO, Parametros()).ToListAsync().ConfigureAwait(false);
                }
                return estado;
            }
        }

        public async Task<bool> AsignarYaRecibido(int id, AlbaranPedidoCompra albaran, string usuario)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_REAL,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = albaran.Empresa },
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = albaran.Pedido },
                    new SqlParameter("@fecha", SqlDbType.DateTime) { Value = albaran.FechaAlbaran.Date }).ConfigureAwait(false);
                if (filas > 0)
                {
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                        Texto("@tabla", TABLA_RASTRO_YA_RECIBIDO, 100),
                        Texto("@anterior", Newtonsoft.Json.JsonConvert.SerializeObject(new { CorreoId = id }), -1),
                        Texto("@nuevo", Newtonsoft.Json.JsonConvert.SerializeObject(new
                        {
                            albaran.Empresa, albaran.Pedido, FechaAlbaran = albaran.FechaAlbaran.Date,
                            Motivo = "Asignado a mano a un pedido ya recibido: no se cambia ninguna fecha"
                        }), -1),
                        Texto("@usuarioRastro", usuario, 100)).ConfigureAwait(false);
                }
                transaccion.Commit();
                return filas > 0;
            }
        }

        public bool OrigenesAgenciaDisponibles() => tablaOrigenes.Existen(crearContexto);

        public async Task<List<OrigenAgenciaRecordado>> LeerOrigenesAgencia()
        {
            using (NVEntities db = crearContexto())
            {
                List<OrigenAgenciaRecordado> filas = await db.Database.SqlQuery<OrigenAgenciaRecordado>(SQL_ORIGENES_AGENCIA).ToListAsync().ConfigureAwait(false);
                foreach (OrigenAgenciaRecordado f in filas)
                {
                    f.NombreOrigen = AgenciasEntradaRegistradas.Todas
                        .FirstOrDefault(a => string.Equals(a.Nombre, f.Agencia?.Trim(), StringComparison.OrdinalIgnoreCase))?.NombreOrigen(f.Origen);
                }
                return filas;
            }
        }

        public async Task GuardarOrigenAgencia(string agencia, string origen, string empresa, string proveedor, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_ORIGEN_AGENCIA, Texto("@agencia", agencia, 50), Texto("@origen", origen, LONGITUD_ORIGEN),
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa }, Texto("@proveedor", proveedor, 10),
                    Texto("@usuario", usuario, 50)).ConfigureAwait(false);
            }
        }

        public async Task<bool> BorrarOrigenAgencia(int id, string usuario)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                OrigenAgenciaRecordado actual = (await db.Database.SqlQuery<OrigenAgenciaRecordado>(SQL_ORIGEN_AGENCIA_POR_ID,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (actual == null)
                {
                    return false;
                }
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_BORRAR_ORIGEN_AGENCIA, new SqlParameter("@id", SqlDbType.Int) { Value = id }).ConfigureAwait(false);
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                    Texto("@tabla", TABLA_RASTRO_ORIGENES_AGENCIA, 100),
                    Texto("@anterior", Newtonsoft.Json.JsonConvert.SerializeObject(new { actual.Id, actual.Agencia, actual.Origen, actual.Empresa, actual.Proveedor, actual.Veces, actual.UltimaVez, actual.Usuario }), -1),
                    Texto("@nuevo", "(borrado)", -1),
                    Texto("@usuarioRastro", usuario, 100)).ConfigureAwait(false);
                transaccion.Commit();
                return true;
            }
        }

        public async Task<bool> ActualizarAnalisis(CorreoSeguimientoFila fila)
        {
            bool conEntrega = EntregaEstimadaDisponible();
            using (NVEntities db = crearContexto())
            {
                var parametros = new List<SqlParameter>(ParametrosAnalisis(fila))
                {
                    Texto("@mensajeId", fila.MensajeId, 450),
                    Texto("@remitentePaquete", fila.RemitentePaquete, ExtractorRemitentePaquete.LONGITUD)
                };
                if (conEntrega)
                {
                    parametros.AddRange(ParametrosEntrega(fila));
                }
                bool conAvisos = AvisosProveedorDisponibles();
                if (conAvisos)
                {
                    parametros.AddRange(ParametrosAvisos(fila));
                }
                bool conEstado = EstadoEnvioDisponible();
                if (conEstado)
                {
                    parametros.AddRange(ParametrosEstado(fila));
                }
                bool conLineas = LineasAvisoDisponibles();
                if (conLineas)
                {
                    parametros.Add(Texto("@lineasAviso", fila.LineasAviso, -1));
                }
                bool conIntento = IntentoFallidoDisponible();
                if (conIntento)
                {
                    parametros.AddRange(ParametrosIntento(fila));
                }
                return await db.Database.ExecuteSqlCommandAsync(string.Format(SQL_ACTUALIZAR_ANALISIS,
                        (conEntrega ? SET_ENTREGA : string.Empty) + (conAvisos ? SET_AVISOS : string.Empty) + (conEstado ? SET_ESTADO : string.Empty)
                        + (conLineas ? SET_LINEAS : string.Empty) + (conIntento ? SET_INTENTO : string.Empty)),
                    parametros.ToArray()).ConfigureAwait(false) > 0;
            }
        }

        /// <summary>Las columnas opcionales del SELECT de una fila (las que haya, o NULL con su nombre).</summary>
        private string ColumnasOpcionalesSelect() =>
            (AdjuntosDisponibles() ? COLUMNAS_ADJUNTOS : COLUMNAS_ADJUNTOS_NULAS) + ", "
            + (EntregaEstimadaDisponible() ? COLUMNAS_ENTREGA : COLUMNAS_ENTREGA_NULAS) + ", "
            + (AplicacionDisponible() ? COLUMNAS_APLICACION : COLUMNAS_APLICACION_NULAS) + ", "
            + (AvisosProveedorDisponibles() ? COLUMNAS_AVISOS : COLUMNAS_AVISOS_NULAS) + ", "
            + (EstadoEnvioDisponible() ? COLUMNAS_ESTADO : COLUMNAS_ESTADO_NULAS) + ", "
            + (LineasAvisoDisponibles() ? COLUMNAS_LINEAS : COLUMNAS_LINEAS_NULAS) + ", "
            + (IntentoFallidoDisponible() ? COLUMNAS_INTENTO : COLUMNAS_INTENTO_NULAS);

        public async Task<List<RemitenteMarcado>> LeerRemitentes()
        {
            using (NVEntities db = crearContexto())
            {
                string sql = AvisosProveedorDisponibles() ? string.Format(SQL_REMITENTES_BASE, COLUMNAS_REMITENTE_PDF) : SQL_REMITENTES;
                return await db.Database.SqlQuery<RemitenteMarcado>(sql).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<int> GuardarRemitente(string agencia, string remitente, string usuario, string filtroTexto, bool leerPdf, bool ignorar)
        {
            bool conPdf = AvisosProveedorDisponibles();
            using (NVEntities db = crearContexto())
            {
                var parametros = new List<SqlParameter>
                {
                    Texto("@agencia", agencia, 50), Texto("@remitente", remitente, 255), Texto("@usuario", usuario, 50)
                };
                if (conPdf)
                {
                    parametros.Add(Texto("@filtro", filtroTexto, FiltroRemitente.LONGITUD));
                    parametros.Add(new SqlParameter("@leerPdf", SqlDbType.Bit) { Value = leerPdf });
                    parametros.Add(new SqlParameter("@ignorar", SqlDbType.Bit) { Value = ignorar });
                }
                return (await db.Database.SqlQuery<int>(conPdf ? SQL_GUARDAR_REMITENTE_CON_PDF : SQL_GUARDAR_REMITENTE, parametros.ToArray())
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            }
        }

        public async Task<int> IgnorarRemitente(string remitente, string usuario, int correoId)
        {
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                int id = (await db.Database.SqlQuery<int>(SQL_IGNORAR_REMITENTE,
                    Texto("@remitente", remitente, 255), Texto("@usuario", usuario, 50),
                    Texto("@tabla", TABLA_RASTRO_REMITENTE_IGNORADO, 100),
                    Texto("@anterior", Newtonsoft.Json.JsonConvert.SerializeObject(new { CorreoId = correoId, Remitente = remitente }), -1),
                    Texto("@nuevo", "Ignorar: no se vuelven a mirar sus correos (al descartar un correo)", -1))
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                transaccion.Commit();
                return id;
            }
        }

        public async Task<bool> DesactivarRemitente(int id, string usuario)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.ExecuteSqlCommandAsync(SQL_DESACTIVAR_REMITENTE, new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    Texto("@usuario", usuario, 50)).ConfigureAwait(false) > 0;
            }
        }

        public Task<List<PedidoCompraEnAire>> LeerPedidosEnAire(string empresa) =>
            LeerPedidos(SQL_PEDIDOS_EN_AIRE, SQL_PROVEEDORES_EN_AIRE, SQL_CONTACTOS_EN_AIRE, () => Empresas(empresa), SQL_PRIMEROS_ENVIOS_EN_AIRE);

        public Task<List<PedidoCompraEnAire>> LeerPedidosDesde(string empresa, DateTime desde) =>
            LeerPedidos(SQL_PEDIDOS_DESDE, string.Format(SQL_PROVEEDORES, FILTRO_DESDE), string.Format(SQL_CONTACTOS, FILTRO_DESDE),
                () => Empresas(empresa).Concat(new[] { new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde } }).ToArray());

        private async Task<List<PedidoCompraEnAire>> LeerPedidos(string sqlPedidos, string sqlProveedores, string sqlContactos, Func<SqlParameter[]> parametros,
            string sqlPrimerosEnvios = null)
        {
            using (NVEntities db = crearContexto())
            {
                List<PedidoCompraEnAire> pedidos = (await db.Database.SqlQuery<FilaPedido>(sqlPedidos, parametros())
                    .ToListAsync().ConfigureAwait(false))
                    .Select(f => new PedidoCompraEnAire
                    {
                        Empresa = f.Empresa, Pedido = f.Pedido, Proveedor = f.Proveedor, FechaEnvio = f.FechaEnvio,
                        FechaPedido = f.FechaPedido, FechaRecibidoEntero = f.FechaRecibidoEntero,
                        LineasPendientes = f.LineasPendientes, LineasYaRecibidas = f.LineasYaRecibidas
                    })
                    .ToList();
                if (!pedidos.Any())
                {
                    return pedidos;
                }
                List<FilaProveedor> proveedores = await db.Database.SqlQuery<FilaProveedor>(sqlProveedores, parametros())
                    .ToListAsync().ConfigureAwait(false);
                List<FilaContacto> contactos = await db.Database.SqlQuery<FilaContacto>(sqlContactos, parametros())
                    .ToListAsync().ConfigureAwait(false);
                foreach (PedidoCompraEnAire pedido in pedidos)
                {
                    FilaProveedor ficha = proveedores
                        .Where(p => p.Empresa == pedido.Empresa && p.Proveedor == pedido.Proveedor)
                        .OrderByDescending(p => p.ProveedorPrincipal)
                        .FirstOrDefault();
                    pedido.NombreProveedor = ficha?.Nombre;
                    pedido.ControlPendientes = ficha?.ControlPendientes ?? false;
                    pedido.Web = proveedores.Where(p => p.Empresa == pedido.Empresa && p.Proveedor == pedido.Proveedor)
                        .Select(p => p.Web).FirstOrDefault(w => !string.IsNullOrWhiteSpace(w));
                    pedido.Correos = contactos.Where(c => c.Empresa == pedido.Empresa && c.Proveedor == pedido.Proveedor)
                        .Select(c => c.Correo?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                if (sqlPrimerosEnvios != null)
                {
                    await CompletarPrimerosEnvios(db, sqlPrimerosEnvios, parametros, pedidos).ConfigureAwait(false);
                }
                return pedidos;
            }
        }

        /// <summary>NestoAPI#897: el primer envío de cada pedido. Si falla, sin él (se usa [Fecha Modificación], como antes).</summary>
        private static async Task CompletarPrimerosEnvios(NVEntities db, string sql, Func<SqlParameter[]> parametros, List<PedidoCompraEnAire> pedidos)
        {
            try
            {
                List<FilaPrimerEnvio> envios = await db.Database.SqlQuery<FilaPrimerEnvio>(sql, parametros()).ToListAsync().ConfigureAwait(false);
                var porPedido = envios.Where(e => e.FechaEnvio.HasValue)
                    .GroupBy(e => AsignadorPedidosCompra.Clave(e.Empresa, e.Pedido))
                    .ToDictionary(g => g.Key, g => g.Min(e => e.FechaEnvio));
                foreach (PedidoCompraEnAire pedido in pedidos)
                {
                    if (porPedido.TryGetValue(AsignadorPedidosCompra.Clave(pedido.Empresa, pedido.Pedido), out DateTime? fecha))
                    {
                        pedido.FechaPrimerEnvio = fecha;
                    }
                }
            }
            catch (Exception)
            {
                // Sin el primer envío: la regla de #897 usa CabPedidoCmp.[Fecha Modificación]
            }
        }

        public async Task<List<CorreoSeguimientoFila>> LeerPendientesDeMedir(DateTime desde)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<CorreoSeguimientoFila>(SQL_PENDIENTES_MEDIR,
                    new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde }).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<CorreoSeguimientoFila>> LeerPendientesDeMedirPorId(DateTime desde, int despuesDeId, int cuantos)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<CorreoSeguimientoFila>(SQL_PENDIENTES_MEDIR_POR_ID,
                    new SqlParameter("@cuantos", SqlDbType.Int) { Value = Math.Max(1, cuantos) },
                    new SqlParameter("@despues", SqlDbType.Int) { Value = despuesDeId },
                    new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde }).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<AlbaranPedidoCompra>> LeerAlbaranes(IEnumerable<CandidatoPedidoCompra> pedidos)
        {
            var resultado = new List<AlbaranPedidoCompra>();
            List<int> numeros = (pedidos ?? Enumerable.Empty<CandidatoPedidoCompra>()).Select(p => p.Pedido).Distinct().ToList();
            using (NVEntities db = crearContexto())
            {
                for (int i = 0; i < numeros.Count; i += TAMANO_LOTE_IN)
                {
                    List<int> lote = numeros.Skip(i).Take(TAMANO_LOTE_IN).ToList();
                    var parametros = new List<SqlParameter>(Empresas(Constantes.Empresas.EMPRESA_POR_DEFECTO));
                    var nombres = new List<string>();
                    for (int j = 0; j < lote.Count; j++)
                    {
                        nombres.Add("@n" + j);
                        parametros.Add(new SqlParameter("@n" + j, SqlDbType.Int) { Value = lote[j] });
                    }
                    resultado.AddRange(await db.Database.SqlQuery<AlbaranPedidoCompra>(string.Format(SQL_ALBARANES, string.Join(", ", nombres)),
                        parametros.ToArray()).ToListAsync().ConfigureAwait(false));
                }
            }
            return resultado;
        }

        public async Task GuardarReal(int id, AlbaranPedidoCompra albaran)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR_REAL,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = albaran.Empresa },
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = albaran.Pedido },
                    new SqlParameter("@fecha", SqlDbType.DateTime) { Value = albaran.FechaAlbaran }).ConfigureAwait(false);
            }
        }

        public async Task<List<CorreoSeguimientoFila>> LeerCorreos(DateTime desde)
        {
            using (NVEntities db = crearContexto())
            {
                // {1} lleva también las de la fase 3 (Issue857d) y las del aviso del proveedor (Issue857e), o NULL con su nombre
                return await db.Database.SqlQuery<CorreoSeguimientoFila>(
                    string.Format(SQL_CORREOS, AdjuntosDisponibles() ? COLUMNAS_ADJUNTOS : COLUMNAS_ADJUNTOS_NULAS,
                        (EntregaEstimadaDisponible() ? COLUMNAS_ENTREGA : COLUMNAS_ENTREGA_NULAS) + ", "
                        + (AplicacionDisponible() ? COLUMNAS_APLICACION : COLUMNAS_APLICACION_NULAS) + ", "
                        + (AvisosProveedorDisponibles() ? COLUMNAS_AVISOS : COLUMNAS_AVISOS_NULAS) + ", "
                        + (EstadoEnvioDisponible() ? COLUMNAS_ESTADO : COLUMNAS_ESTADO_NULAS) + ", "
                        + (LineasAvisoDisponibles() ? COLUMNAS_LINEAS : COLUMNAS_LINEAS_NULAS) + ", "
                        + (IntentoFallidoDisponible() ? COLUMNAS_INTENTO : COLUMNAS_INTENTO_NULAS)),
                    new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde }).ToListAsync().ConfigureAwait(false);
            }
        }

        private static SqlParameter[] Empresas(string empresa) => new[]
        {
            new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() },
            new SqlParameter("@espejo", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO }
        };

        private static SqlParameter Texto(string nombre, string valor, int longitud)
        {
            string recortado = valor == null ? null : longitud > 0 && valor.Length > longitud ? valor.Substring(0, longitud) : valor;
            return new SqlParameter(nombre, SqlDbType.NVarChar, longitud) { Value = (object)recortado ?? DBNull.Value };
        }
    }
}
