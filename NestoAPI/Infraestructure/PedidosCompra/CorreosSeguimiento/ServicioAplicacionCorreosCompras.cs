using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>NestoAPI#857 (fase 3): cuerpo de POST api/Compras/AgenciasEntrada/Correos/{id}/Asignar.</summary>
    public class PeticionAsignarCorreoCompraDTO
    {
        /// <summary>Empresa del pedido de compra (vacía = «1»).</summary>
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>Guardar quién expide el paquete (RemitentePaquete del correo) como de este proveedor para la próxima vez.</summary>
        public bool RecordarRemitente { get; set; }
    }

    /// <summary>NestoAPI#857 (fase 3): lo que ha pasado al poner la fecha de un correo en un pedido de compra.</summary>
    public class RespuestaAsignacionCorreoCompraDTO
    {
        public int CorreoId { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        /// <summary>Líneas enviadas y sin recibir del pedido.</summary>
        public int LineasPendientes { get; set; }
        /// <summary>Las que tenían otra fecha y se han cambiado (0 = ya la tenían todas).</summary>
        public int LineasCambiadas { get; set; }
        /// <summary>Las fechas que tenían las líneas cambiadas (null = sin fecha), sin repetir.</summary>
        public List<DateTime?> FechasAnteriores { get; set; } = new List<DateTime?>();
        public DateTime FechaNueva { get; set; }
        /// <summary>El correo ya estaba aplicado a este mismo pedido: no se ha tocado nada.</summary>
        public bool YaEstabaAplicado { get; set; }
        /// <summary>Al reasignar: el pedido al que estaba aplicado (su fecha NO se deshace).</summary>
        public string EmpresaAnterior { get; set; }
        public int? PedidoAnterior { get; set; }
        public string RemitentePaquete { get; set; }
        public bool RemitenteRecordado { get; set; }
        /// <summary>Correos más del mismo envío (comparten código) a los que también se ha puesto este pedido.</summary>
        public int CorreosDelMismoEnvio { get; set; }
        /// <summary>Si el pedido elegido era el sugerido (null = no había sugerido).</summary>
        public bool? EligioSugerido { get; set; }
        /// <summary>20/11/26: las líneas del aviso a las que se ha puesto la fecha (null = a todo el pedido, como antes).</summary>
        public List<LineaCasadaAviso> LineasAviso { get; set; }
        /// <summary>20/11/26: alguna línea del aviso trae menos unidades de las pendientes.</summary>
        public bool EnvioParcial { get; set; }
        /// <summary>NestoAPI#857i: el origen de la agencia que se ha apuntado para este proveedor («Vic»); null si ninguno.</summary>
        public string OrigenAgenciaAprendido { get; set; }
        /// <summary>
        /// 27/11/26: el pedido ya estaba recibido: no se ha cambiado ninguna fecha (LineasPendientes y LineasCambiadas a 0) y el envío queda
        /// asignado a él como «pedido real» (PedidoReal). FechaNueva es entonces el día de su albarán.
        /// </summary>
        public bool YaRecibido { get; set; }
        /// <summary>27/11/26: con <see cref="YaRecibido"/>, el día del albarán que se toma por el de este envío; null si no.</summary>
        public DateTime? FechaAlbaran { get; set; }
        /// <summary>
        /// 30/11/26: con la fecha de un intento de entrega fallido, las líneas que tenían una fecha anterior que no puso este envío (a mano u
        /// otra) y no se han retrasado; 0 si ninguna.
        /// </summary>
        public int LineasRespetadas { get; set; }
        /// <summary>
        /// Carlos 02/12/26: otros correos de agencia del mismo proveedor que esperaban «por asignar» y que, al asignar este, han quedado con su
        /// pedido por una regla fuerte (albarán en la referencia o la misma orden del proveedor). Vacía si ninguno.
        /// </summary>
        public List<EnvioEnlazadoTrasAsignarDTO> OtrosEnviosEnlazados { get; set; } = new List<EnvioEnlazadoTrasAsignarDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>Carlos 02/12/26: un correo de agencia enlazado al asignar otro a mano.</summary>
    public class EnvioEnlazadoTrasAsignarDTO
    {
        public int CorreoId { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary><see cref="AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA"/> o <see cref="AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR"/>.</summary>
        public string Motivo { get; set; }
        public string Explicacion { get; set; }
        /// <summary>Se le ha puesto la fecha (el mismo camino e interruptor que el job); false = queda con el pedido propuesto, sin aplicar.</summary>
        public bool Aplicado { get; set; }
        /// <summary>El código de la agencia (para la frase del mensaje).</summary>
        public string Codigo { get; set; }
    }

    /// <summary>
    /// Carlos 02/12/26: cuándo asignar a mano relanza las reglas fuertes sobre los envíos que esperaban, y la frase de la respuesta (puras).
    /// </summary>
    public static class ReglaRelanzarTrasAsignar
    {
        /// <summary>
        /// Sí en una asignación normal (también si ya estaba aplicado al mismo pedido: es idempotente y sirve para «empujar»). No al
        /// REASIGNAR a otro pedido (lo que se enlazó con el anterior no se deshace y las reglas verían dos pedidos para la misma orden: que
        /// lo mire una persona) ni con el pedido ya recibido (fuera del aire: las reglas no deciden).
        /// </summary>
        public static bool Relanzar(RespuestaAsignacionCorreoCompraDTO respuesta) =>
            respuesta != null && !respuesta.YaRecibido && !respuesta.PedidoAnterior.HasValue;

        public const string FRASE_REASIGNADO =
            " Al cambiar de pedido no se relanzan las reglas sobre otros envíos de este proveedor: revise si alguno se enlazó con el anterior.";

        public static string Frase(IReadOnlyCollection<EnvioEnlazadoTrasAsignarDTO> enlazados)
        {
            if (enlazados == null || !enlazados.Any())
            {
                return string.Empty;
            }
            string Uno(EnvioEnlazadoTrasAsignarDTO e)
            {
                string envio = string.IsNullOrWhiteSpace(e.Codigo) ? $"el correo {e.CorreoId}" : $"el envío {e.Codigo.Trim()}";
                string porque = e.Motivo == AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA ? "el albarán va en su referencia" : "lleva la misma orden del proveedor";
                return $"{envio} ({porque}) queda con el pedido {e.Pedido}" + (e.Aplicado ? " y con su fecha puesta" : ", sin aplicar");
            }
            return " Además, " + string.Join("; ", enlazados.Select(Uno)) + ".";
        }
    }

    public enum CodigoOperacionCorreoCompra
    {
        Ok,
        /// <summary>503: falta Scripts/Issue857_… o Scripts/Issue857d_….</summary>
        SinTabla,
        /// <summary>404.</summary>
        NoExiste,
        /// <summary>400.</summary>
        PeticionIncorrecta,
        /// <summary>400: el pedido no tiene líneas enviadas y sin recibir.</summary>
        NoEnElAire,
        /// <summary>409: ya aplicado a otro pedido (sin reasignar) o, al descartar, ya aplicado.</summary>
        Conflicto
    }

    public class ResultadoOperacionCorreoCompra
    {
        public CodigoOperacionCorreoCompra Codigo { get; set; }
        public string Mensaje { get; set; }
        public RespuestaAsignacionCorreoCompraDTO Respuesta { get; set; }
        /// <summary>Al descartar: cuántos correos más del mismo envío se han descartado.</summary>
        public int CorreosDelMismoEnvio { get; set; }
        /// <summary>NestoAPI#857e: al descartar con ignorarRemitente, el remitente que ha quedado ignorado (null si no se ha marcado).</summary>
        public string RemitenteIgnorado { get; set; }
        /// <summary>27/11/26: al enseñar un remitente del paquete, la fila guardada y lo que ha cambiado.</summary>
        public RespuestaRemitentePaqueteDTO RemitentePaquete { get; set; }
        /// <summary>03/12/26: lo que devolvió el repositorio al aplicar (para explicar una entrega confirmada que no adelanta nada); null si no se aplicó.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public ResultadoAplicacionFecha Aplicacion { get; set; }
    }

    /// <summary>NestoAPI#857 (fase 3): la campana a Compras de un correo que se queda por asignar.</summary>
    public interface IAvisadorCorreosPorAsignar
    {
        Task Avisar(CorreoSeguimientoFila fila, int candidatos);
    }

    /// <summary>Al buzón de Nesto de cada miembro de Compras (el mismo camino que las faltas del picking, <see cref="AvisadorCompras"/>).</summary>
    public class AvisadorCorreosPorAsignar : IAvisadorCorreosPorAsignar
    {
        public const string TIPO = "CompraSeguimientoPorAsignar";
        private readonly AvisadorCompras compras;

        public AvisadorCorreosPorAsignar(AvisadorCompras compras = null)
        {
            this.compras = compras ?? new AvisadorCompras(new ServicioNotificacionesPush());
        }

        public Task Avisar(CorreoSeguimientoFila fila, int candidatos) => compras.Avisar(AvisoCorreoPorAsignar.Titulo(fila),
            AvisoCorreoPorAsignar.Lineas(fila, candidatos), TIPO, AvisoCorreoPorAsignar.Datos(fila, TIPO));
    }

    /// <summary>
    /// NestoAPI#857 (fase 3, decisión de Carlos 12/11/26): el correo de seguimiento pone la fecha de recepción del pedido de compra.
    /// <list type="bullet">
    /// <item>El job, al guardar correos NUEVOS (uno de ellos de los últimos <see cref="ReglaFechaRecepcionPorCorreo.DIAS_APLICACION_AUTOMATICA"/>
    /// días): los junta por mismo envío (<see cref="MismoEnvio"/>) y, si el envío es inequívoco y el interruptor está encendido, pone el día de
    /// llegada (<see cref="ReglaFechaRecepcionPorCorreo"/>) a TODAS las líneas enviadas y sin recibir del pedido; si no, UNA campana a Compras
    /// por envío (<see cref="AvisarPendientes"/>). El histórico NUNCA escribe en compras.</item>
    /// <item>Compras: asignar a mano (también con el interruptor apagado y sin límite de días), reasignar, descartar y la memoria de
    /// remitentes del paquete.</item>
    /// </list>
    /// Sin Scripts/Issue857d no hace nada (el job, como antes; los endpoints, 503).
    /// </summary>
    public class ServicioAplicacionCorreosCompras
    {
        public const string CLAVE_INTERRUPTOR = "Compras.CorreosSeguimientoAplicar";
        public const string USUARIO_DEFECTO = "(defecto)";
        public const string APLICADO_POR_AUTOMATICO = "(automático)";
        /// <summary>LinPedidoCmp.Usuario de lo que cambia el job (varchar(30)).</summary>
        public const string USUARIO_LINEAS_AUTOMATICO = "Correo de seguimiento";
        public const string MENSAJE_SIN_SCRIPT = "Todavía no se puede: hay que lanzar Scripts/Issue857d_ComprasCorreosAplicarFecha.sql.";

        private readonly IRepositorioCorreosSeguimiento repositorio;
        private readonly Func<bool> interruptor;
        private readonly IAvisadorCorreosPorAsignar avisador;
        private readonly Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPromesaRiesgo;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Func<TimeSpan> horaCorte;

        /// <summary>
        /// 30/11/26: si un día aún está abierto para el almacén ahora (hoy, laborable y antes de la hora de corte del picking): un «será entregado
        /// hoy» posterior a un intento fallido solo corrige al nuevo intento si es así (<see cref="ReglaIntentoEntregaFallido.DiaAunAbierto"/>).
        /// </summary>
        private Func<DateTime, bool> DiaAunAbierto() => ReglaIntentoEntregaFallido.DiaAunAbierto(ahora(), horaCorte, esFestivo);

        /// <param name="horaCorte">30/11/26: la hora de corte del picking (por defecto, <see cref="NestoAPI.Models.Picking.HoraCortePicking.Leer"/>
        /// de la empresa 1); solo se lee si un correo posterior a un intento fallido da un día anterior al nuevo intento.</param>
        /// <param name="esFestivo">NestoAPI#857g: festivo de Algete (plazos en laborables); por defecto, <see cref="GestorFestivos.EsFestivo"/> con ALG.</param>
        /// <param name="interruptor">Por defecto, ParametrosUsuario «(defecto)» <see cref="CLAVE_INTERRUPTOR"/> = «1».</param>
        /// <param name="anotarPromesaRiesgo">Por defecto, <see cref="EventosPromesaRiesgo.Anotar"/> (como el PUT de PedidosCompra).</param>
        public ServicioAplicacionCorreosCompras(IRepositorioCorreosSeguimiento repositorio, Func<bool> interruptor = null,
            IAvisadorCorreosPorAsignar avisador = null,
            Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPromesaRiesgo = null,
            Func<DateTime> ahora = null, Action<Exception> registrar = null, Func<DateTime, bool> esFestivo = null, Func<TimeSpan> horaCorte = null)
        {
            this.horaCorte = horaCorte ?? (() => NestoAPI.Models.Picking.HoraCortePicking.Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO));
            this.esFestivo = esFestivo ?? (d => NestoAPI.Models.RecursosHumanos.GestorFestivos.EsFestivo(d, Constantes.Almacenes.ALGETE));
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.registrar = registrar ?? (_ => { });
            this.interruptor = interruptor ?? (() => InterruptorEncendido(this.registrar));
            this.avisador = avisador;
            this.anotarPromesaRiesgo = anotarPromesaRiesgo ?? EventosPromesaRiesgo.Anotar;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Encendido SOLO con «1» (sin fila, vacío u otro valor = apagado). Se lee cada vez, sin caché. Si no se puede leer, apagado.</summary>
        internal static bool Interpretar(string valor) => valor?.Trim() == "1";

        internal static bool InterruptorEncendido(Action<Exception> registrar)
        {
            try
            {
                return Interpretar(NestoAPI.Controllers.ParametrosUsuarioController.LeerParametroSinDefecto(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE_INTERRUPTOR));
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857] No se ha podido leer el interruptor {CLAVE_INTERRUPTOR}: no se aplica. {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>¿Están las tablas de #857 y lo de Scripts/Issue857d?</summary>
        public bool Disponible => repositorio.TablasExisten() && repositorio.AplicacionDisponible();

        /// <summary>
        /// El job, tras guardar una tanda de correos NUEVOS (nunca el histórico): los junta con los de su mismo envío (<see cref="MismoEnvio"/>),
        /// les pone los candidatos del envío a los que no tienen, y por envío: si es inequívoco (y el interruptor está encendido y alguno de los
        /// nuevos es reciente), pone la fecha del envío en el pedido y marca todos sus correos; si no, UNA campana a Compras por envío (no si ya
        /// se avisó por otro de sus correos). Se hace al final de la tanda para que los correos de un mismo envío que llegan juntos (UPS + MBE)
        /// se decidan juntos. Nunca lanza: un fallo se apunta y el correo queda por asignar.
        /// NestoAPI#865 (corte 3): devuelve, por MensajeId de cada correo NUEVO, qué se ha hecho con él (para la cabecera del reenvío a Compras).
        /// </summary>
        public async Task<Dictionary<string, ResultadoCorreoGuardado>> AlGuardar(IReadOnlyCollection<CorreoSeguimientoFila> nuevas)
        {
            var desenlaces = new Dictionary<string, ResultadoCorreoGuardado>(StringComparer.Ordinal);
            foreach (CorreoSeguimientoFila salida in (nuevas ?? new List<CorreoSeguimientoFila>()).Where(f => f?.MensajeId != null && f.EsSalidaNuestra == true))
            {
                desenlaces[salida.MensajeId] = new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.SalidaNuestra };
            }
            List<CorreoSeguimientoFila> lista = (nuevas ?? new List<CorreoSeguimientoFila>()).Where(f => f != null && f.EsSalidaNuestra != true).ToList();
            if (!lista.Any())
            {
                return desenlaces;
            }
            try
            {
                if (!repositorio.AplicacionDisponible())
                {
                    return desenlaces;
                }
                DateTime desde = lista.Min(f => f.Recibido).AddDays(-MismoEnvio.DIAS);
                List<CorreoSeguimientoFila> guardados = await repositorio.LeerCorreos(desde).ConfigureAwait(false) ?? new List<CorreoSeguimientoFila>();
                var claves = new HashSet<string>(lista.Select(f => f.MensajeId));
                List<CorreoSeguimientoFila> nuevasGuardadas = guardados.Where(g => claves.Contains(g.MensajeId)).ToList();
                foreach (List<CorreoSeguimientoFila> grupo in MismoEnvio.Agrupar(guardados).Where(g => g.Any(nuevasGuardadas.Contains)).ToList())
                {
                    try
                    {
                        _ = await ProcesarEnvio(grupo, grupo.Where(nuevasGuardadas.Contains).ToList(), true, desenlaces, guardados).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Anotar(desenlaces, grupo.Where(nuevasGuardadas.Contains), new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Error });
                        registrar(new Exception("[Correos de seguimiento de compras #857] No se ha podido enlazar, aplicar o avisar el envío de los correos " +
                            string.Join(", ", grupo.Select(f => f.Id)) + ": " + ex.Message, ex));
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857] No se han podido aplicar o avisar los correos nuevos: " + ex.Message, ex));
            }
            return desenlaces;
        }

        /// <summary>NestoAPI#865: apunta el desenlace de esos correos (cada uno con su copia), sin pisar uno ya apuntado.</summary>
        private static void Anotar(Dictionary<string, ResultadoCorreoGuardado> desenlaces, IEnumerable<CorreoSeguimientoFila> filas, ResultadoCorreoGuardado resultado)
        {
            if (desenlaces == null)
            {
                return;
            }
            foreach (CorreoSeguimientoFila fila in (filas ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f?.MensajeId != null))
            {
                if (!desenlaces.ContainsKey(fila.MensajeId))
                {
                    desenlaces[fila.MensajeId] = new ResultadoCorreoGuardado
                    {
                        Desenlace = resultado.Desenlace, Empresa = resultado.Empresa, Pedido = resultado.Pedido, FechasAntes = resultado.FechasAntes.ToList(),
                        FechaNueva = resultado.FechaNueva, LineasCambiadas = resultado.LineasCambiadas, Candidatos = resultado.Candidatos, Detalle = resultado.Detalle,
                        Lineas = resultado.Lineas, PorQueNoSeAdelanta = resultado.PorQueNoSeAdelanta, LineasDeOtroEnvio = resultado.LineasDeOtroEnvio
                    };
                }
            }
        }

        /// <summary>
        /// Reanálisis: rehace los enlaces por mismo envío de lo guardado desde <paramref name="desde"/> (candidatos heredados), sin aplicar ni
        /// avisar. Devuelve cuántos correos han cambiado.
        /// </summary>
        public async Task<int> Reenlazar(DateTime desde)
        {
            int cambiados = 0;
            try
            {
                if (!repositorio.AplicacionDisponible())
                {
                    return 0;
                }
                List<CorreoSeguimientoFila> guardados = await repositorio.LeerCorreos(desde.AddDays(-MismoEnvio.DIAS)).ConfigureAwait(false)
                    ?? new List<CorreoSeguimientoFila>();
                foreach (List<CorreoSeguimientoFila> grupo in MismoEnvio.Agrupar(guardados).Where(g => g.Count > 1 && g.Any(f => f.Recibido >= desde)).ToList())
                {
                    cambiados += await ProcesarEnvio(grupo, new List<CorreoSeguimientoFila>(), false).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857, reanálisis] No se han podido rehacer los enlaces por mismo envío: " + ex.Message, ex));
            }
            return cambiados;
        }

        /// <summary>Un envío: hereda candidatos y, si <paramref name="decidir"/>, aplica o avisa. Devuelve cuántos correos han heredado.</summary>
        /// <param name="todos">03/12/26: todo lo leído en la tanda (para ver otros envíos vivos del mismo pedido con una entrega confirmada).</param>
        private async Task<int> ProcesarEnvio(List<CorreoSeguimientoFila> grupo, List<CorreoSeguimientoFila> nuevas, bool decidir,
            Dictionary<string, ResultadoCorreoGuardado> desenlaces = null, List<CorreoSeguimientoFila> todos = null)
        {
            DecisionEnvio decision = MismoEnvio.Decidir(grupo);
            int heredados = 0;
            string json = AsignadorPedidosCompra.Serializar(decision.Candidatos);
            foreach (CorreoSeguimientoFila fila in decision.Correos.Where(f => MismoEnvio.Hereda(f, decision) && f.PedidosCandidatos != json).ToList())
            {
                if (await repositorio.ActualizarAsignacion(fila.Id, decision.ProveedorPropuesto, json).ConfigureAwait(false))
                {
                    fila.PedidosCandidatos = json;
                    fila.ProveedorPropuesto = decision.ProveedorPropuesto;
                    heredados++;
                }
            }
            DateTime momento = ahora();
            if (!decidir || !nuevas.Any(f => ReglaFechaRecepcionPorCorreo.Reciente(f.Recibido, momento)))
            {
                Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Antiguo });
                return heredados;
            }

            List<CorreoSeguimientoFila> pendientes = decision.Correos.Where(f => !f.PedidoAplicado.HasValue && f.Descartado != true).ToList();
            string descarteQuitado = null;
            if (decision.Descartado)
            {
                // 30/11/26: si hoy es evidente de qué pedido es y ese pedido se creó después del descarte, se quita; si hay pedidos nuevos pero
                // no uno solo, vuelve a «por asignar» con una nota (ReglaDescarteEnvio)
                ResultadoDescarteEnvio descarte = await DecidirDescarte(decision).ConfigureAwait(false);
                if (descarte.Decision == DecisionDescarteEnvio.PorAsignarConNota
                    || (descarte.Decision == DecisionDescarteEnvio.Quitar && !interruptor()))
                {
                    Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado
                    {
                        Desenlace = DesenlaceCorreoSeguimiento.PorAsignar, Candidatos = decision.Candidatos.Count, Detalle = descarte.Texto
                    });
                    return heredados;
                }
                if (descarte.Decision == DecisionDescarteEnvio.Quitar)
                {
                    descarteQuitado = descarte.Texto;
                    pendientes = decision.Correos.Where(f => !f.PedidoAplicado.HasValue).ToList();
                }
            }
            if (decision.Descartado && descarteQuitado == null)
            {
                // Compras ya dijo que este envío no es de ninguna compra: lo que llega después, igual
                foreach (CorreoSeguimientoFila fila in pendientes)
                {
                    _ = await repositorio.Descartar(fila.Id, APLICADO_POR_AUTOMATICO).ConfigureAwait(false);
                }
                Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Descartado });
                return heredados;
            }
            if (decision.YaLlego)
            {
                // Un candidato del envío ya tiene albarán: el envío ha llegado (era ese pedido). Ni se pone fecha a los que quedan en el
                // aire (que el que quede sea uno solo no lo hace suyo) ni se avisa a Compras.
                Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.YaRecibido, Pedido = decision.Llegado?.PedidoReal });
                return heredados;
            }
            // NestoAPI#857f: un correo «entregado» de la agencia no pone la fecha del envío (la recepción de verdad la marca el albarán); se guarda
            // su estado. 03/12/26 (Carlos, caso 221028): pero si las líneas de ese envío siguen en el aire con fecha FUTURA, pasan a hoy
            if (nuevas.Any() && nuevas.All(EntregaConfirmadaCorreo.Es))
            {
                ResultadoCorreoGuardado entregado = await AdelantarPorEntrega(decision, nuevas, momento, todos).ConfigureAwait(false);
                Anotar(desenlaces, nuevas, entregado);
                return heredados;
            }
            CandidatoPedidoCompra unico = decision.Unico;
            if (unico != null)
            {
                if (!interruptor())
                {
                    Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.AplicarApagado, Empresa = unico.Empresa, Pedido = unico.Pedido });
                    return heredados; // inequívoco con el interruptor apagado: ni se escribe ni se avisa (queda en la lista por asignar)
                }
                // 30/11/26 (DHL 4313144860 → 220993): un correo más del envío ya aplicado que no trae fecha, estado con día ni bulto nuevo no
                // vuelve a poner la fecha (se respeta la que haya: la del envío, la recalculada por #865 o la puesta a mano)
                if (ReglaCorreoSinNovedad.NoMueve(decision.Correos, pendientes, unico.Empresa, unico.Pedido))
                {
                    Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado
                    {
                        Desenlace = DesenlaceCorreoSeguimiento.SinNovedad, Empresa = unico.Empresa, Pedido = unico.Pedido
                    });
                    return heredados;
                }
                // PENDIENTE DE DECIDIR (Carlos, 30/11/26): un correo que SÍ aporta pisa cualquier fecha, también la puesta a mano con
                // PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion (Modificaciones «CompraFechaAMano», LinPedidoCmp.Usuario = la persona).
                // Solo la guarda del intento fallido no RETRASA lo que no puso el envío. Política sin cambiar: ver docs/claude/compras.md.
                Func<DateTime, bool> abierto = DiaAunAbierto();
                DateTime fecha = ReglaFechaRecepcionPorCorreo.Calcular(decision.Correos, momento.Date, esFestivo, abierto);
                string origen = ReglaFechaRecepcionPorCorreo.Origen(decision.Correos, abierto);
                // 20/11/26: los correos de la agencia heredan las líneas del aviso del proveedor de su mismo envío
                List<LineaAvisoSalida> lineasAviso = LineasAvisoCorreo.DelEnvio(decision.Correos);
                // NestoAPI#897: si el pedido se eligió por el control de pendientes, el porqué va al rastro
                string porQue = decision.Correos.Select(f => ReglaControlPendientes.ExplicacionDe(f, unico)).FirstOrDefault(t => t != null);
                bool algunoAplicado = false;
                foreach (CorreoSeguimientoFila fila in pendientes)
                {
                    ResultadoOperacionCorreoCompra resultado = await Aplicar(fila, unico.Empresa, unico.Pedido, false, APLICADO_POR_AUTOMATICO,
                        USUARIO_LINEAS_AUTOMATICO, true, fecha, origenFecha: origen, lineasAviso: lineasAviso, porQuePedido: porQue,
                        envioIntentoFallido: origen == ReglaIntentoEntregaFallido.ORIGEN ? decision.Correos : null, descarteQuitado: descarteQuitado).ConfigureAwait(false);
                    if (resultado.Codigo != CodigoOperacionCorreoCompra.Ok)
                    {
                        registrar(new Exception($"[Correos de seguimiento de compras #857] (informativo) No se ha aplicado el correo {fila.Id} al pedido {unico.Pedido}: {resultado.Mensaje}"));
                    }
                    algunoAplicado |= resultado.Codigo == CodigoOperacionCorreoCompra.Ok;
                    ResultadoCorreoGuardado desenlace = DesenlaceAplicacion(resultado, unico, fecha);
                    if (descarteQuitado != null && desenlace.Detalle == null)
                    {
                        desenlace.Detalle = descarteQuitado;
                    }
                    Anotar(desenlaces, new[] { fila }.Where(nuevas.Contains), desenlace);
                }
                if (algunoAplicado)
                {
                    await RecordarRemitenteAcertado(decision.Correos, unico).ConfigureAwait(false);
                    // NestoAPI#857i: el origen de la agencia se aprende solo de un criterio fuerte (nunca de lo que asignó su propia regla)
                    if (ReglaOrigenAgencia.EnsenaAutomatico(decision.Correos, unico))
                    {
                        _ = await AprenderOrigenes(decision.Correos, unico.Empresa, unico.Proveedor, APLICADO_POR_AUTOMATICO).ConfigureAwait(false);
                    }
                }
                // Los nuevos que ya estaban aplicados (no pendientes): misma fecha
                Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado
                {
                    Desenlace = DesenlaceCorreoSeguimiento.MismaFecha, Empresa = unico.Empresa, Pedido = unico.Pedido, FechaNueva = fecha
                });
                return heredados;
            }
            Anotar(desenlaces, nuevas, new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.PorAsignar, Candidatos = decision.Candidatos.Count });
            return heredados; // por asignar: el aviso lo da AvisarPendientes, cuando el envío lleva un rato sin correos nuevos
        }

        /// <summary>
        /// 03/12/26 (Carlos: «En el caso en que la agencia diga que ya está entregado, pero en Nesto el pedido tenga una fecha de recepción futura,
        /// sí habría que actualizarla.»; caso 221028, DHL 0879493413). Los correos NUEVOS «entregado» de un envío: si es inequívoco y el interruptor
        /// de aplicar está encendido, las líneas del envío en el aire con fecha posterior a hoy pasan a hoy (<see cref="ReglaEntregaConfirmada"/>:
        /// solo las del aviso si las hay, nunca las de otro envío vivo del pedido, nada si otro bulto del envío aún no ha llegado), por el mismo
        /// núcleo que el resto (rastro «CompraFechaPorCorreo» con origen «Entregado» y su motivo, correo marcado, promesa en riesgo). Si no hay nada
        /// que adelantar, no se escribe ni se marca nada (como antes) y el desenlace dice por qué.
        /// </summary>
        private async Task<ResultadoCorreoGuardado> AdelantarPorEntrega(DecisionEnvio decision, List<CorreoSeguimientoFila> nuevas, DateTime momento,
            List<CorreoSeguimientoFila> todos)
        {
            CandidatoPedidoCompra unico = decision.Unico;
            var resultado = new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Entregado, Empresa = unico?.Empresa, Pedido = unico?.Pedido };
            if (unico == null)
            {
                resultado.PorQueNoSeAdelanta = decision.Candidatos.Count > 1
                    ? $"puede ser de {decision.Candidatos.Count} pedidos de compra distintos: no se pone ninguna fecha"
                    : "no se sabe de qué pedido de compra es: no se pone ninguna fecha";
                return resultado;
            }
            if (!interruptor())
            {
                resultado.PorQueNoSeAdelanta = "poner la fecha de los correos está apagado: no se ha cambiado ninguna fecha";
                return resultado;
            }
            DateTime hoy = momento.Date;
            DateTime? otroBulto = ReglaEntregaConfirmada.FaltaOtroBulto(decision.Correos, hoy);
            if (otroBulto.HasValue)
            {
                resultado.PorQueNoSeAdelanta = ReglaEntregaConfirmada.PorQueNoOtroBulto(otroBulto.Value);
                return resultado;
            }
            List<LineaAvisoSalida> lineasAviso = LineasAvisoCorreo.DelEnvio(decision.Correos);
            List<DateTime> fechasDelEnvio = ReglaIntentoEntregaFallido.FechasPuestasPorElEnvio(decision.Correos, unico.Empresa, unico.Pedido);
            List<EnvioVivoDelPedido> otros = ReglaEntregaConfirmada.OtrosEnviosVivos(todos, decision.Correos, unico.Empresa, unico.Pedido);
            string porQue = decision.Correos.Select(f => ReglaControlPendientes.ExplicacionDe(f, unico)).FirstOrDefault(t => t != null);
            foreach (CorreoSeguimientoFila fila in nuevas.Where(f => !f.PedidoAplicado.HasValue && f.Descartado != true)
                .OrderBy(f => f.Recibido).ThenBy(f => f.Id).ToList())
            {
                ResultadoOperacionCorreoCompra r = await Aplicar(fila, unico.Empresa, unico.Pedido, false, APLICADO_POR_AUTOMATICO, USUARIO_LINEAS_AUTOMATICO,
                    true, hoy, origenFecha: ReglaFechaRecepcionPorCorreo.ORIGEN_ENTREGADO, lineasAviso: lineasAviso, porQuePedido: porQue,
                    entregaConfirmada: true, fechasDelEnvio: fechasDelEnvio, otrosEnvios: otros).ConfigureAwait(false);
                if (r.Codigo == CodigoOperacionCorreoCompra.NoEnElAire)
                {
                    resultado.PorQueNoSeAdelanta = $"el pedido de compra {unico.Pedido} ya no tiene nada enviado y sin recibir: no se cambia ninguna fecha";
                    continue;
                }
                if (r.Codigo != CodigoOperacionCorreoCompra.Ok)
                {
                    registrar(new Exception($"[Correos de seguimiento de compras #857] (informativo) No se ha adelantado por la entrega el correo {fila.Id} " +
                        $"en el pedido {unico.Pedido}: {r.Mensaje}"));
                    return new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Error, Empresa = unico.Empresa, Pedido = unico.Pedido, Detalle = r.Mensaje };
                }
                if (r.Aplicacion?.Estado == EstadoAplicacionFecha.SinAdelantar)
                {
                    if (resultado.PorQueNoSeAdelanta == null)
                    {
                        resultado.PorQueNoSeAdelanta = r.Respuesta?.Mensaje;
                    }
                    continue;
                }
                resultado.LineasCambiadas += r.Respuesta?.LineasCambiadas ?? 0;
                resultado.FechasAntes = (r.Respuesta?.FechasAnteriores ?? new List<DateTime?>()).ToList();
                resultado.FechaNueva = hoy;
                resultado.Lineas = r.Respuesta?.LineasAviso;
                resultado.LineasDeOtroEnvio = r.Aplicacion?.LineasDeOtroEnvio?.Count ?? 0;
            }
            if (resultado.LineasCambiadas > 0)
            {
                resultado.PorQueNoSeAdelanta = null;
            }
            return resultado;
        }

        /// <summary>
        /// NestoAPI#905: el envío se ha aplicado a un pedido de un proveedor que un correo suyo reconoció (por el nombre del remitente del paquete o,
        /// desde el 25/11/26, por cualquier otro criterio propio): su remitente del paquete, si aún no está, pasa a la memoria
        /// (dbo.ComprasRemitentesPaquete), como si Compras lo hubiera asignado con «recordar» (<see cref="ReglaRecordarRemitentePaquete"/>). Nunca lanza.
        /// </summary>
        private async Task RecordarRemitenteAcertado(List<CorreoSeguimientoFila> correos, CandidatoPedidoCompra pedido)
        {
            try
            {
                List<RemitentePaqueteRecordado> memoria = await repositorio.LeerRemitentesPaquete().ConfigureAwait(false);
                string remitente = ReglaRecordarRemitentePaquete.QueRecordar(correos, pedido, memoria);
                if (remitente == null)
                {
                    return;
                }
                _ = await repositorio.GuardarRemitentePaquete(remitente, pedido.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    pedido.Proveedor.Trim(), APLICADO_POR_AUTOMATICO).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #905] No se ha podido recordar el remitente del paquete " +
                    $"para el proveedor {pedido.Proveedor}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#857i: apunta en dbo.ComprasOrigenesAgencia que lo que sale de los orígenes de este envío (los que su agencia pone en el código)
        /// era de ese proveedor. Sin Scripts/Issue857i, nada. Devuelve los orígenes apuntados. Nunca lanza.
        /// </summary>
        private async Task<List<OrigenEnvioAgencia>> AprenderOrigenes(IEnumerable<CorreoSeguimientoFila> correos, string empresa, string proveedor, string usuario)
        {
            var apuntados = new List<OrigenEnvioAgencia>();
            try
            {
                List<OrigenEnvioAgencia> origenes = OrigenesAgenciaCorreo.DelEnvio(correos);
                if (!origenes.Any() || string.IsNullOrWhiteSpace(proveedor) || !repositorio.OrigenesAgenciaDisponibles())
                {
                    return apuntados;
                }
                foreach (OrigenEnvioAgencia origen in origenes)
                {
                    await repositorio.GuardarOrigenAgencia(origen.Agencia, origen.Origen,
                        string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(), proveedor.Trim(), usuario).ConfigureAwait(false);
                    apuntados.Add(origen);
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857i] No se ha podido apuntar el origen de la agencia para el proveedor {proveedor}: {ex.Message}", ex));
            }
            return apuntados;
        }

        /// <summary>NestoAPI#865: qué ha pasado al aplicar un correo nuevo, para la cabecera del reenvío. PURA.</summary>
        internal static ResultadoCorreoGuardado DesenlaceAplicacion(ResultadoOperacionCorreoCompra resultado, CandidatoPedidoCompra pedido, DateTime fecha)
        {
            var desenlace = new ResultadoCorreoGuardado { Empresa = pedido?.Empresa, Pedido = pedido?.Pedido, FechaNueva = fecha };
            RespuestaAsignacionCorreoCompraDTO r = resultado?.Respuesta;
            switch (resultado?.Codigo)
            {
                case CodigoOperacionCorreoCompra.Ok:
                    desenlace.LineasCambiadas = r?.LineasCambiadas ?? 0;
                    desenlace.FechasAntes = r?.FechasAnteriores?.ToList() ?? new List<DateTime?>();
                    desenlace.Lineas = r?.LineasAviso;
                    desenlace.Desenlace = desenlace.LineasCambiadas > 0 ? DesenlaceCorreoSeguimiento.FechaCambiada : DesenlaceCorreoSeguimiento.MismaFecha;
                    break;
                case CodigoOperacionCorreoCompra.NoEnElAire:
                    desenlace.Desenlace = DesenlaceCorreoSeguimiento.NoEnElAire;
                    break;
                default:
                    desenlace.Desenlace = DesenlaceCorreoSeguimiento.Error;
                    desenlace.Detalle = resultado?.Mensaje;
                    break;
            }
            return desenlace;
        }

        /// <summary>Lo que se espera desde el último correo de un envío antes de avisar (sus otros correos suelen llegar a la vez).</summary>
        public static readonly TimeSpan ESPERA_AVISO = TimeSpan.FromMinutes(20);
        /// <summary>Solo se avisa de envíos con algún correo capturado en este plazo (al publicar, no se avisa de todo lo de antes).</summary>
        public static readonly TimeSpan CAPTURA_AVISO = TimeSpan.FromDays(1);

        /// <summary>
        /// El job, en cada pasada: UNA campana a Compras por envío que se queda por asignar (0 o varios candidatos, ninguno de sus correos
        /// aplicado ni descartado, y sin aviso aún), cuando su último correo tiene al menos <see cref="ESPERA_AVISO"/> (así los correos de un
        /// mismo envío que llegan seguidos —UPS y MBE— se juntan antes) y alguno es de los últimos 3 días. Nunca lanza.
        /// </summary>
        public async Task<int> AvisarPendientes()
        {
            int avisados = 0;
            ProximoAvisoPendiente = null;
            try
            {
                if (avisador == null || !repositorio.AplicacionDisponible())
                {
                    return 0;
                }
                DateTime momento = ahora();
                List<CorreoSeguimientoFila> guardados = await repositorio.LeerCorreos(
                    momento.AddDays(-ReglaFechaRecepcionPorCorreo.DIAS_APLICACION_AUTOMATICA - MismoEnvio.DIAS)).ConfigureAwait(false)
                    ?? new List<CorreoSeguimientoFila>();
                List<PedidoCompraEnAire> enAire = null;
                bool enAireLeido = false;
                foreach (List<CorreoSeguimientoFila> grupo in MismoEnvio.Agrupar(guardados))
                {
                    DecisionEnvio decision = MismoEnvio.Decidir(grupo);
                    if (decision.Avisado || decision.Aplicado != null || decision.Descartado || decision.YaLlego || decision.Unico != null
                        || !decision.Correos.Any(CorreosPorAsignar.Es)
                        || !decision.Correos.Any(f => ReglaFechaRecepcionPorCorreo.Reciente(f.Recibido, momento))
                        || !decision.Correos.Any(f => f.FechaCaptura >= momento - CAPTURA_AVISO))
                    {
                        continue;
                    }
                    // La espera cuenta desde que se RECIBIÓ el último correo del envío (no desde que se capturó): si al guardarlo ya han pasado,
                    // se avisa en esta misma pasada; si no, se apunta cuándo toca para que el job lo programe sin esperar a la siguiente pasada.
                    DateTime cuando = decision.Correos.Max(f => f.Recibido) + ESPERA_AVISO;
                    if (momento < cuando)
                    {
                        ProximoAvisoPendiente = ProximoAvisoPendiente.HasValue && ProximoAvisoPendiente.Value < cuando ? ProximoAvisoPendiente : cuando;
                        continue;
                    }
                    // 25/11/26: un envío que ya no está pendiente (entregado, o sin ningún candidato en el aire) no avisa; los pedidos, una vez por pasada
                    if (!enAireLeido)
                    {
                        enAireLeido = true;
                        enAire = await LeerEnAireSinRomper().ConfigureAwait(false);
                    }
                    if (ReglaEnvioYaNoPendiente.Motivo(grupo, enAire) != null)
                    {
                        continue;
                    }
                    CorreoSeguimientoFila ultimo = decision.Correos.OrderByDescending(f => f.Recibido).ThenByDescending(f => f.Id).First();
                    try
                    {
                        await avisador.Avisar(ultimo, decision.Candidatos.Count).ConfigureAwait(false);
                        await repositorio.MarcarAvisado(ultimo.Id).ConfigureAwait(false);
                        avisados++;
                    }
                    catch (Exception ex)
                    {
                        registrar(new Exception($"[Correos de seguimiento de compras #857] No se ha podido avisar a Compras del correo {ultimo.Id}: {ex.Message}", ex));
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857] No se han podido revisar los avisos por asignar: " + ex.Message, ex));
            }
            return avisados;
        }

        /// <summary>
        /// 25/11/26: tras <see cref="AvisarPendientes"/>, la primera hora a la que un envío por asignar cumple la espera (null si ninguno espera).
        /// El job la usa para programar un aviso suelto en vez de esperar a su siguiente pasada (cada 30 min).
        /// </summary>
        public DateTime? ProximoAvisoPendiente { get; private set; }

        /// <summary>
        /// 30/11/26: qué hacer con un envío descartado (<see cref="ReglaDescarteEnvio"/>), con los pedidos en el aire de ahora y los remitentes
        /// ignorados. Si no se pueden leer, se respeta el descarte (lo de siempre). Nunca lanza.
        /// </summary>
        private async Task<ResultadoDescarteEnvio> DecidirDescarte(DecisionEnvio decision)
        {
            try
            {
                List<PedidoCompraEnAire> enAire = await LeerEnAireSinRomper().ConfigureAwait(false);
                if (enAire == null)
                {
                    return new ResultadoDescarteEnvio { Decision = DecisionDescarteEnvio.Respetar };
                }
                List<RemitenteMarcado> ignorados = ((await repositorio.LeerRemitentes().ConfigureAwait(false)) ?? new List<RemitenteMarcado>())
                    .Where(r => r != null && r.Activo && r.Ignorar).ToList();
                return ReglaDescarteEnvio.Decidir(decision, enAire, d => ignorados.Any(r => r.Casa(d)));
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857] No se ha podido revisar el descarte del envío: se respeta. " + ex.Message, ex));
                return new ResultadoDescarteEnvio { Decision = DecisionDescarteEnvio.Respetar };
            }
        }

        /// <summary>Los pedidos en el aire; null si no se pueden leer (entonces no se descarta nada por ellos). Nunca lanza.</summary>
        private async Task<List<PedidoCompraEnAire>> LeerEnAireSinRomper()
        {
            try
            {
                return await repositorio.LeerPedidosEnAire(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857] No se han podido leer los pedidos en el aire para el aviso por asignar: " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>Los correos del envío de <paramref name="fila"/> (ella incluida), de lo guardado en su ventana.</summary>
        private async Task<List<CorreoSeguimientoFila>> EnvioDe(CorreoSeguimientoFila fila)
        {
            List<CorreoSeguimientoFila> guardados = await repositorio.LeerCorreos(fila.Recibido.AddDays(-MismoEnvio.DIAS)).ConfigureAwait(false)
                ?? new List<CorreoSeguimientoFila>();
            return MismoEnvio.Grupo(fila, guardados);
        }

        /// <summary>El núcleo común (job y asignación a mano): la fecha del correo en las líneas en el aire del pedido, en una transacción.</summary>
        internal async Task<ResultadoOperacionCorreoCompra> Aplicar(CorreoSeguimientoFila fila, string empresa, int pedido, bool reasignar,
            string aplicadoPor, string usuarioLineas, bool automatico, DateTime fecha, bool? eligioSugerido = null, bool corregir = false,
            string origenFecha = null, List<LineaAvisoSalida> lineasAviso = null, string porQuePedido = null,
            List<CorreoSeguimientoFila> envioIntentoFallido = null, string descarteQuitado = null, bool entregaConfirmada = false,
            List<DateTime> fechasDelEnvio = null, List<EnvioVivoDelPedido> otrosEnvios = null)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            List<LineaCasadaAviso> casadas = await CasadasDelPedido(lineasAviso, empresa, pedido).ConfigureAwait(false);
            // 30/11/26: la fecha sale de un intento fallido: solo se retrasa lo que puso este mismo envío en este pedido
            CorreoSeguimientoFila fallido = envioIntentoFallido?.Where(ReglaIntentoEntregaFallido.Es)
                .OrderByDescending(f => f.Recibido).ThenByDescending(f => f.Id).FirstOrDefault();
            var peticion = new PeticionAplicacionFecha
            {
                SoloRetrasarFechasDelEnvio = envioIntentoFallido == null ? null : ReglaIntentoEntregaFallido.FechasPuestasPorElEnvio(envioIntentoFallido, empresa, pedido),
                CorreoIntentoFallido = fallido?.Id,
                IntentoFallidoDia = fallido?.IntentoFallidoDia ?? fallido?.Recibido.Date,
                MotivoIntentoFallido = fallido?.MotivoIntentoFallido,
                DescarteQuitado = descarteQuitado,
                EligioSugerido = eligioSugerido,
                CorreoId = fila.Id,
                Empresa = empresa,
                Pedido = pedido,
                Fecha = fecha,
                Reasignar = reasignar,
                Automatico = automatico,
                AplicadoPor = aplicadoPor,
                UsuarioLineas = usuarioLineas,
                Agencia = fila.Agencia,
                Codigo = fila.Codigo,
                Corregir = corregir,
                OrigenFecha = origenFecha,
                Ordenes = casadas?.Select(c => c.NumeroOrden).Distinct().ToList(),
                LineasCasadas = casadas,
                PorQuePedido = porQuePedido,
                EntregaConfirmada = entregaConfirmada,
                FechasDelEnvio = entregaConfirmada ? fechasDelEnvio ?? new List<DateTime>() : null,
                OtrosEnvios = entregaConfirmada ? otrosEnvios ?? new List<EnvioVivoDelPedido>() : null
            };
            ResultadoAplicacionFecha r = await repositorio.AplicarFecha(peticion).ConfigureAwait(false)
                ?? new ResultadoAplicacionFecha { Estado = EstadoAplicacionFecha.NoExisteCorreo };
            var respuesta = new RespuestaAsignacionCorreoCompraDTO
            {
                CorreoId = fila.Id,
                Empresa = empresa,
                Pedido = pedido,
                Proveedor = r.Proveedor,
                LineasPendientes = r.LineasAntes?.Count ?? 0,
                FechaNueva = fecha,
                RemitentePaquete = fila.RemitentePaquete
            };
            switch (r.Estado)
            {
                case EstadoAplicacionFecha.NoExisteCorreo:
                    return Error(CodigoOperacionCorreoCompra.NoExiste, $"No existe el correo {fila.Id}.");
                case EstadoAplicacionFecha.NoEnElAire:
                    return Error(CodigoOperacionCorreoCompra.NoEnElAire,
                        $"El pedido de compra {pedido} no tiene líneas enviadas y sin recibir: no se le puede poner la fecha del correo.");
                case EstadoAplicacionFecha.AplicadoAOtro:
                    return new ResultadoOperacionCorreoCompra
                    {
                        Codigo = CodigoOperacionCorreoCompra.Conflicto,
                        Mensaje = $"Este correo ya está aplicado al pedido de compra {r.PedidoAnterior}. Si es de otro pedido, vuelva a asignarlo " +
                            "indicando que quiere reasignarlo (la fecha que se puso en el anterior no se deshace).",
                        Respuesta = respuesta
                    };
                case EstadoAplicacionFecha.YaAplicadoAlMismo:
                    respuesta.YaEstabaAplicado = true;
                    respuesta.Mensaje = $"Este correo ya estaba aplicado al pedido de compra {pedido}: no se ha cambiado nada.";
                    return Ok(respuesta);
                case EstadoAplicacionFecha.SinAdelantar:
                    // 03/12/26: entrega confirmada sin nada futuro que adelantar: ni se escribe ni se marca el correo
                    respuesta.Mensaje = ReglaEntregaConfirmada.PorQueNo(r.LineasAntes, r.LineasDeOtroEnvio?.Count ?? 0, fecha, pedido);
                    ResultadoOperacionCorreoCompra sinAdelantar = Ok(respuesta);
                    sinAdelantar.Aplicacion = r;
                    return sinAdelantar;
            }

            // 30/11/26: las respetadas por el intento fallido no han cambiado (ni cuentan para la promesa en riesgo)
            var respetadas = new HashSet<int>((r.LineasRespetadas ?? new List<LineaCompraCorreo>()).Where(l => l != null).Select(l => l.NumeroOrden));
            List<LineaCompraCorreo> lineasTocadas = (r.LineasAntes ?? new List<LineaCompraCorreo>()).Where(l => l != null && !respetadas.Contains(l.NumeroOrden)).ToList();
            if (entregaConfirmada)
            {
                // 03/12/26: solo las adelantadas (fecha posterior a hoy y no de otro envío vivo)
                var deOtro = new HashSet<int>((r.LineasDeOtroEnvio ?? new List<LineaCompraCorreo>()).Where(l => l != null).Select(l => l.NumeroOrden));
                lineasTocadas = lineasTocadas.Where(l => l.FechaRecepcion.HasValue && l.FechaRecepcion.Value.Date > fecha.Date && !deOtro.Contains(l.NumeroOrden)).ToList();
            }
            List<LineaCompraCorreo> cambian = ReglaAplicacionCorreo.QueCambian(lineasTocadas, fecha);
            respuesta.LineasCambiadas = r.LineasCambiadas;
            respuesta.FechasAnteriores = cambian.Select(l => l.FechaRecepcion?.Date).Distinct().OrderBy(f => f ?? DateTime.MinValue).ToList();
            if (reasignar && r.PedidoAnterior.HasValue)
            {
                respuesta.EmpresaAnterior = r.EmpresaAnterior;
                respuesta.PedidoAnterior = r.PedidoAnterior;
            }
            string dia = fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            respuesta.LineasAviso = casadas;
            respuesta.EnvioParcial = casadas?.Any(c => c.Parcial) == true;
            respuesta.Mensaje = r.LineasCambiadas > 0
                ? $"Puesta la fecha de recepción {dia} en {r.LineasCambiadas} línea(s) del pedido de compra {pedido}."
                : $"Las líneas del pedido de compra {pedido} ya tenían la fecha {dia}: no se ha cambiado nada.";
            if (casadas != null)
            {
                respuesta.Mensaje += $" Solo las del aviso del proveedor: {TextosLineasAviso.Lista(casadas)}.";
                string parcial = TextosLineasAviso.Parcial(casadas);
                if (parcial != null)
                {
                    respuesta.Mensaje += " " + parcial;
                }
            }
            if (respuesta.PedidoAnterior.HasValue)
            {
                respuesta.Mensaje += $" Estaba aplicado al pedido {respuesta.PedidoAnterior}: su fecha no se ha deshecho.";
            }
            if (respetadas.Any())
            {
                respuesta.LineasRespetadas = respetadas.Count;
                respuesta.Mensaje += " " + ReglaIntentoEntregaFallido.TextoRespetadas(respetadas.Count);
            }
            if (r.LineasCambiadas > 0)
            {
                AnotarPromesaRiesgo(empresa, pedido, lineasTocadas, fecha);
            }
            ResultadoOperacionCorreoCompra aplicada = Ok(respuesta);
            aplicada.Aplicacion = r;
            return aplicada;
        }

        /// <summary>
        /// 20/11/26: las líneas de ESE pedido que casan con las del aviso (<see cref="ReglaLineasAvisoSalida"/>), leídas en una consulta; null si el
        /// envío no trae líneas, si no casa ninguna, sin Scripts/Issue857h o si falla la lectura (entonces, todo el pedido, como antes).
        /// </summary>
        private async Task<List<LineaCasadaAviso>> CasadasDelPedido(List<LineaAvisoSalida> lineasAviso, string empresa, int pedido)
        {
            if (lineasAviso == null || !lineasAviso.Any() || !repositorio.LineasAvisoDisponibles())
            {
                return null;
            }
            try
            {
                DatosLineasAviso datos = await repositorio.LeerLineasAvisoDelPedido(empresa, pedido).ConfigureAwait(false) ?? new DatosLineasAviso();
                List<LineaCasadaAviso> casadas = ReglaLineasAvisoSalida.DelPedido(ReglaLineasAvisoSalida.Casar(lineasAviso, datos.Referencias, datos.Lineas), empresa, pedido);
                return casadas.Any() ? casadas : null;
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857] No se han podido leer las líneas del pedido {pedido} para el aviso: se pone la fecha a todo el pedido. {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#857f: vuelve a poner la fecha del envío de un correo YA aplicado (la agencia ha contestado otra cosa al consultarla), al mismo
        /// pedido y por el mismo camino (rastro, promesa en riesgo; nunca antes de hoy). Solo con el interruptor de aplicar encendido. Nunca lanza.
        /// </summary>
        public async Task<ResultadoCorreoGuardado> Corregir(CorreoSeguimientoFila fila)
        {
            try
            {
                if (fila?.PedidoAplicado == null || !Disponible)
                {
                    return new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.SinAplicar };
                }
                if (!interruptor())
                {
                    return new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.AplicarApagado, Empresa = fila.EmpresaAplicada, Pedido = fila.PedidoAplicado };
                }
                List<CorreoSeguimientoFila> envio = await EnvioDe(fila).ConfigureAwait(false);
                Func<DateTime, bool> abierto = DiaAunAbierto();
                DateTime fecha = ReglaFechaRecepcionPorCorreo.Calcular(envio, ahora().Date, esFestivo, abierto);
                string origen = ReglaFechaRecepcionPorCorreo.Origen(envio, abierto);
                ResultadoOperacionCorreoCompra resultado = await Aplicar(fila, fila.EmpresaAplicada, fila.PedidoAplicado.Value, false, APLICADO_POR_AUTOMATICO,
                    USUARIO_LINEAS_AUTOMATICO, true, fecha, corregir: true, origenFecha: origen,
                    lineasAviso: LineasAvisoCorreo.DelEnvio(envio), envioIntentoFallido: origen == ReglaIntentoEntregaFallido.ORIGEN ? envio : null).ConfigureAwait(false);
                return DesenlaceAplicacion(resultado, new CandidatoPedidoCompra { Empresa = fila.EmpresaAplicada, Pedido = fila.PedidoAplicado.Value }, fecha);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857f] No se ha podido corregir la fecha del correo {fila?.Id}: {ex.Message}", ex));
                return new ResultadoCorreoGuardado { Desenlace = DesenlaceCorreoSeguimiento.Error, Detalle = ex.Message };
            }
        }

        /// <summary>NestoAPI#693: si la nueva fecha retrasa líneas con las que contaban pedidos de venta, se recalculan (como el PUT de PedidosCompra).</summary>
        private void AnotarPromesaRiesgo(string empresa, int pedido, IEnumerable<LineaCompraCorreo> lineasAntes, DateTime fecha)
        {
            try
            {
                List<LineaCompraPromesaRiesgo> antes = (lineasAntes ?? Enumerable.Empty<LineaCompraCorreo>()).Select(l => new LineaCompraPromesaRiesgo
                {
                    Id = l.NumeroOrden, Producto = l.Producto, Estado = l.Estado, Enviado = l.Enviado, Cantidad = l.Cantidad, FechaRecepcion = l.FechaRecepcion
                }).ToList();
                _ = CambiosCompraPromesaRiesgo.AnotarCambioFecha(empresa, pedido, antes, _ => fecha,
                    $"pedido a proveedor {pedido}: fecha de un correo de seguimiento", anotarPromesaRiesgo);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857] No se ha podido anotar el cambio del pedido {pedido} para la promesa en riesgo: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Compras dice de qué pedido es un correo: valida que esté en el aire y pone la fecha como el job (sin límite de días y con el
        /// interruptor apagado: lo pide una persona). Con <paramref name="reasignar"/> se puede cambiar de pedido (la del anterior no se deshace).
        /// </summary>
        public async Task<ResultadoOperacionCorreoCompra> Asignar(int id, PeticionAsignarCorreoCompraDTO peticion, bool reasignar, string usuario)
        {
            if (!Disponible)
            {
                return Error(CodigoOperacionCorreoCompra.SinTabla, MENSAJE_SIN_SCRIPT);
            }
            if (peticion == null || peticion.Pedido <= 0)
            {
                return Error(CodigoOperacionCorreoCompra.PeticionIncorrecta, "Falta el pedido de compra.");
            }
            string empresa = string.IsNullOrWhiteSpace(peticion.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : peticion.Empresa.Trim();
            if (empresa.Length > 3)
            {
                return Error(CodigoOperacionCorreoCompra.PeticionIncorrecta, "La empresa no es válida.");
            }
            CorreoSeguimientoFila fila = await repositorio.LeerCorreo(id).ConfigureAwait(false);
            if (fila == null)
            {
                return Error(CodigoOperacionCorreoCompra.NoExiste, $"No existe el correo {id}.");
            }
            // El envío entero: su fecha (la entrega más tardía de sus correos) y los demás correos, que van al mismo pedido
            List<CorreoSeguimientoFila> envio = await EnvioDe(fila).ConfigureAwait(false);
            DecisionEnvio decision = MismoEnvio.Decidir(envio);
            // 30/11/26: lo pide una persona: la fecha del envío (también la de un intento fallido), sin la guarda del retraso automático
            DateTime fecha = ReglaFechaRecepcionPorCorreo.Calcular(envio, ahora().Date, esFestivo, DiaAunAbierto());
            bool? eligioSugerido = await EligioSugerido(envio, decision, empresa, peticion.Pedido).ConfigureAwait(false);
            string auditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            // 20/11/26: con líneas del aviso (del correo o de su envío), solo las que casan con ESTE pedido; si ninguna, todo el pedido
            List<LineaAvisoSalida> lineasAviso = LineasAvisoCorreo.DelEnvio(envio);

            ResultadoOperacionCorreoCompra resultado = await Aplicar(fila, empresa, peticion.Pedido, reasignar, usuario, auditoria, false, fecha,
                eligioSugerido, lineasAviso: lineasAviso).ConfigureAwait(false);
            if (resultado.Codigo == CodigoOperacionCorreoCompra.NoEnElAire && !fila.PedidoAplicado.HasValue)
            {
                // 27/11/26: quizá el pedido ya llegó antes de que nadie asignara el correo (caso Iberocel 220985)
                return await AsignarYaRecibido(fila, envio, empresa, peticion, usuario).ConfigureAwait(false);
            }
            if (resultado.Codigo != CodigoOperacionCorreoCompra.Ok)
            {
                return resultado;
            }
            RespuestaAsignacionCorreoCompraDTO respuesta = resultado.Respuesta;
            respuesta.EligioSugerido = eligioSugerido;
            foreach (CorreoSeguimientoFila otro in envio.Where(f => f.Id != fila.Id && !f.PedidoAplicado.HasValue && f.Descartado != true))
            {
                ResultadoOperacionCorreoCompra delEnvio = await Aplicar(otro, empresa, peticion.Pedido, false, usuario, auditoria, false, fecha,
                    eligioSugerido, lineasAviso: lineasAviso).ConfigureAwait(false);
                if (delEnvio.Codigo == CodigoOperacionCorreoCompra.Ok)
                {
                    respuesta.CorreosDelMismoEnvio++;
                    respuesta.LineasCambiadas += delEnvio.Respuesta?.LineasCambiadas ?? 0;
                }
            }
            if (respuesta.CorreosDelMismoEnvio > 0)
            {
                respuesta.Mensaje += $" También se han asignado {respuesta.CorreosDelMismoEnvio} correo(s) más del mismo envío.";
            }
            await AprenderDeLaPersona(respuesta, fila, envio, empresa, peticion, usuario).ConfigureAwait(false);
            // Carlos 02/12/26: lo asignado a mano relanza las dos reglas fuertes sobre los envíos de su proveedor que esperaban
            if (ReglaRelanzarTrasAsignar.Relanzar(respuesta))
            {
                respuesta.OtrosEnviosEnlazados = await RelanzarReglasSinFallar(fila).ConfigureAwait(false);
                respuesta.Mensaje += ReglaRelanzarTrasAsignar.Frase(respuesta.OtrosEnviosEnlazados);
            }
            else if (respuesta.PedidoAnterior.HasValue)
            {
                respuesta.Mensaje += ReglaRelanzarTrasAsignar.FRASE_REASIGNADO;
            }
            resultado.Mensaje = respuesta.Mensaje;
            return resultado;
        }

        /// <summary>
        /// Carlos 02/12/26: el núcleo del job con el que se relanzan las reglas fuertes tras asignar a mano (sin buzón: solo lee y escribe en
        /// la base de datos). Sustituible en los tests.
        /// </summary>
        internal Func<ServicioAplicacionCorreosCompras, ServicioCorreosSeguimientoCompras> CrearNucleo { get; set; }

        /// <summary>
        /// Carlos 02/12/26: tras asignar a mano, los correos de agencia pendientes (sin aplicar ni descartar) del mismo proveedor que, por
        /// <see cref="ReglaReferenciaContieneAlbaran"/> o <see cref="ReglaMismaOrdenProveedor"/>, quedan con UN pedido, se deciden por
        /// <see cref="AlGuardar"/>: el mismo camino e interruptor (<see cref="CLAVE_INTERRUPTOR"/>) que el job. NUNCA hace fallar la asignación:
        /// si algo falla, a ELMAH y lista vacía.
        /// </summary>
        private async Task<List<EnvioEnlazadoTrasAsignarDTO>> RelanzarReglasSinFallar(CorreoSeguimientoFila asignado)
        {
            var enlazados = new List<EnvioEnlazadoTrasAsignarDTO>();
            try
            {
                // El correo y los de su envío tal como han quedado (con el pedido aplicado)
                CorreoSeguimientoFila releido = await repositorio.LeerCorreo(asignado.Id).ConfigureAwait(false) ?? asignado;
                List<CorreoSeguimientoFila> envio = await EnvioDe(releido).ConfigureAwait(false);
                List<CorreoSeguimientoFila> asignados = envio.Any(f => f.Id == releido.Id) ? envio : envio.Concat(new[] { releido }).ToList();
                ServicioCorreosSeguimientoCompras nucleo = CrearNucleo != null
                    ? CrearNucleo(this)
                    : new ServicioCorreosSeguimientoCompras(null, repositorio, registrar, aplicacion: this, esFestivo: esFestivo, horaCorte: horaCorte);
                List<CorreoSeguimientoFila> pendientes = await nucleo.EnlazarTrasAsignar(asignados).ConfigureAwait(false)
                    ?? new List<CorreoSeguimientoFila>();
                if (!pendientes.Any())
                {
                    return enlazados;
                }
                _ = await AlGuardar(pendientes).ConfigureAwait(false); // nunca lanza
                foreach (CorreoSeguimientoFila pendiente in pendientes)
                {
                    CorreoSeguimientoFila ahoraFila = await repositorio.LeerCorreo(pendiente.Id).ConfigureAwait(false) ?? pendiente;
                    CandidatoPedidoCompra candidato = AsignadorPedidosCompra.Deserializar(ahoraFila.PedidosCandidatos).FirstOrDefault();
                    if (candidato == null)
                    {
                        continue;
                    }
                    enlazados.Add(new EnvioEnlazadoTrasAsignarDTO
                    {
                        CorreoId = ahoraFila.Id,
                        Empresa = (ahoraFila.EmpresaAplicada ?? candidato.Empresa)?.Trim(),
                        Pedido = ahoraFila.PedidoAplicado ?? candidato.Pedido,
                        Motivo = candidato.Motivo,
                        Explicacion = candidato.Explicacion,
                        Aplicado = ahoraFila.PedidoAplicado.HasValue,
                        Codigo = string.IsNullOrWhiteSpace(ahoraFila.Codigo) ? MismoEnvio.Codigos(ahoraFila).FirstOrDefault() : ahoraFila.Codigo.Trim()
                    });
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Correos de seguimiento de compras #857] Asignado el correo {asignado?.Id} a mano, no se han podido relanzar las " +
                    "reglas sobre los envíos de su proveedor que esperaban (la asignación sí se ha hecho): " + ex.Message, ex));
            }
            return enlazados;
        }

        /// <summary>
        /// Lo que enseña una asignación hecha por una persona (también la de un pedido ya recibido): el origen de la agencia (NestoAPI#857i) y,
        /// si lo pide, quién expide el paquete. Lo va diciendo en el mensaje de la respuesta.
        /// </summary>
        private async Task AprenderDeLaPersona(RespuestaAsignacionCorreoCompraDTO respuesta, CorreoSeguimientoFila fila, List<CorreoSeguimientoFila> envio,
            string empresa, PeticionAsignarCorreoCompraDTO peticion, string usuario)
        {
            // NestoAPI#857i: lo que asigna una persona enseña de qué proveedor es lo que sale de ese origen de la agencia
            if (!respuesta.YaEstabaAplicado && !string.IsNullOrWhiteSpace(respuesta.Proveedor))
            {
                List<OrigenEnvioAgencia> aprendidos = await AprenderOrigenes(envio, empresa, respuesta.Proveedor, usuario).ConfigureAwait(false);
                if (aprendidos.Any())
                {
                    respuesta.OrigenAgenciaAprendido = OrigenesAgenciaCorreo.Texto(aprendidos);
                    respuesta.Mensaje += $" Apuntado que lo que manda {aprendidos[0].Agencia} desde {respuesta.OrigenAgenciaAprendido} es del proveedor {respuesta.Proveedor.Trim()}.";
                }
            }
            if (peticion.RecordarRemitente)
            {
                string remitente = ExtractorRemitentePaquete.Normalizar(fila.RemitentePaquete
                    ?? envio.Select(f => f.RemitentePaquete).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)));
                if (remitente == null || string.IsNullOrWhiteSpace(respuesta.Proveedor))
                {
                    respuesta.Mensaje += " No se ha podido recordar quién lo envía: el correo no lo dice.";
                }
                else
                {
                    _ = await repositorio.GuardarRemitentePaquete(remitente, empresa, respuesta.Proveedor.Trim(), usuario).ConfigureAwait(false);
                    respuesta.RemitenteRecordado = true;
                    respuesta.Mensaje += $" Desde ahora, lo que envíe «{remitente}» se propondrá para el proveedor {respuesta.Proveedor.Trim()}.";
                }
            }
        }

        /// <summary>
        /// 27/11/26 (caso real SEUR Id 38, Iberocel, pedido 220985 recibido entero antes de asignar el correo): el pedido no tiene líneas en el
        /// aire. Si ya se recibió en el plazo del envío (<see cref="ReglaPedidoYaRecibido"/>), el correo y los demás de su envío sin aplicar quedan
        /// con ese pedido como «pedido real» (lo mismo que apunta la medición del job; así <see cref="ReglaEnvioYaNoPendiente"/> lo saca de «por
        /// asignar» y el job no vuelve a poner fechas con ellos) SIN tocar ninguna fecha de compras, y se aprende como en una asignación normal.
        /// Si no existe, 400 «No existe…»; si no se envió nunca (u otra causa), el 400 de siempre.
        /// </summary>
        private async Task<ResultadoOperacionCorreoCompra> AsignarYaRecibido(CorreoSeguimientoFila fila, List<CorreoSeguimientoFila> envio, string empresa,
            PeticionAsignarCorreoCompraDTO peticion, string usuario)
        {
            int pedido = peticion.Pedido;
            DateTime primero = envio.Any() ? envio.Min(f => f.Recibido) : fila.Recibido;
            EstadoPedidoCompraCorreo estado = await repositorio.LeerEstadoPedido(empresa, pedido).ConfigureAwait(false);
            SituacionPedidoAsignado situacion = ReglaPedidoYaRecibido.Clasificar(estado, primero);
            if (situacion != SituacionPedidoAsignado.YaRecibido)
            {
                // El mismo código de siempre (400): un pedido que no existe tampoco está en el aire; el mensaje dice el porqué
                return Error(CodigoOperacionCorreoCompra.NoEnElAire, ReglaPedidoYaRecibido.MensajeNoSeAsigna(situacion, estado, pedido));
            }
            CorreoSeguimientoFila otroReal = envio.FirstOrDefault(f => f.PedidoReal.HasValue
                && AsignadorPedidosCompra.Clave(f.EmpresaReal, f.PedidoReal.Value) != AsignadorPedidosCompra.Clave(empresa, pedido));
            if (otroReal != null)
            {
                return Error(CodigoOperacionCorreoCompra.Conflicto,
                    $"Este envío ya consta como recibido con el pedido de compra {otroReal.PedidoReal}: no se puede asignar también al {pedido}.");
            }
            DateTime albaran = ReglaPedidoYaRecibido.AlbaranDelEnvio(estado, primero).Value;
            var real = new AlbaranPedidoCompra { Empresa = empresa, Pedido = pedido, FechaAlbaran = albaran };
            var respuesta = new RespuestaAsignacionCorreoCompraDTO
            {
                CorreoId = fila.Id,
                Empresa = empresa,
                Pedido = pedido,
                Proveedor = estado.Proveedor?.Trim(),
                FechaNueva = albaran,
                FechaAlbaran = albaran,
                YaRecibido = true,
                RemitentePaquete = fila.RemitentePaquete,
                Mensaje = ReglaPedidoYaRecibido.MensajeAsignado(pedido)
            };
            if (!fila.PedidoReal.HasValue)
            {
                _ = await repositorio.AsignarYaRecibido(fila.Id, real, usuario).ConfigureAwait(false);
            }
            foreach (CorreoSeguimientoFila otro in envio.Where(f => f.Id != fila.Id && !f.PedidoAplicado.HasValue && f.Descartado != true && !f.PedidoReal.HasValue))
            {
                if (await repositorio.AsignarYaRecibido(otro.Id, real, usuario).ConfigureAwait(false))
                {
                    respuesta.CorreosDelMismoEnvio++;
                }
            }
            if (respuesta.CorreosDelMismoEnvio > 0)
            {
                respuesta.Mensaje += $" También se han asignado {respuesta.CorreosDelMismoEnvio} correo(s) más del mismo envío.";
            }
            await AprenderDeLaPersona(respuesta, fila, envio, empresa, peticion, usuario).ConfigureAwait(false);
            return Ok(respuesta);
        }

        /// <summary>
        /// 27/11/26: POST api/Compras/AgenciasEntrada/RemitentesPaquete. Compras dice a mano de qué proveedor es quien expide el paquete
        /// (normalizado como lo lee el job). El proveedor tiene que existir; si ya apuntaba a otro, se cambia y se dice. Rastro en Modificaciones.
        /// </summary>
        public async Task<ResultadoOperacionCorreoCompra> EnsenarRemitentePaquete(PeticionRemitentePaqueteDTO peticion, string usuario)
        {
            if (!Disponible)
            {
                return Error(CodigoOperacionCorreoCompra.SinTabla, MENSAJE_SIN_SCRIPT);
            }
            string error = ReglaEnsenarRemitentePaquete.Validar(peticion, out string remitente, out string empresa, out string proveedor);
            if (error != null)
            {
                return Error(CodigoOperacionCorreoCompra.PeticionIncorrecta, error);
            }
            string nombre = await repositorio.LeerNombreProveedor(empresa, proveedor).ConfigureAwait(false);
            if (nombre == null)
            {
                return Error(CodigoOperacionCorreoCompra.PeticionIncorrecta, $"No existe el proveedor {proveedor} en la empresa {empresa}.");
            }
            RemitentePaqueteEnsenado ensenado = await repositorio.EnsenarRemitentePaquete(remitente, empresa, proveedor, usuario).ConfigureAwait(false);
            RespuestaRemitentePaqueteDTO respuesta = ReglaEnsenarRemitentePaquete.Respuesta(ensenado, remitente, empresa, proveedor, nombre, usuario);
            return new ResultadoOperacionCorreoCompra { Codigo = CodigoOperacionCorreoCompra.Ok, Mensaje = respuesta.Mensaje, RemitentePaquete = respuesta };
        }

        /// <summary>
        /// Para medir la sugerencia: ¿el pedido elegido es el sugerido (<see cref="ReglaPedidoSugerido"/>) entre los candidatos del envío?
        /// Null si no había sugerido (o no se han podido leer los pedidos).
        /// </summary>
        private async Task<bool?> EligioSugerido(List<CorreoSeguimientoFila> envio, DecisionEnvio decision, string empresa, int pedido)
        {
            try
            {
                List<CandidatoPedidoCompra> candidatos = decision.Aplicado == null ? decision.Candidatos : new List<CandidatoPedidoCompra>();
                if (!candidatos.Any() || !envio.Any())
                {
                    return null;
                }
                List<PedidoCompraEnAire> enAire = await repositorio.LeerPedidosEnAire(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
                PedidoCompraEnAire sugerido = ReglaPedidoSugerido.Sugerido(ReglaPedidoSugerido.DelEnvio(enAire, candidatos), envio.Min(f => f.Recibido));
                return sugerido == null ? (bool?)null
                    : AsignadorPedidosCompra.Clave(sugerido.Empresa, sugerido.Pedido) == AsignadorPedidosCompra.Clave(empresa, pedido);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Correos de seguimiento de compras #857] No se ha podido calcular el pedido sugerido: " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>
        /// Compras dice que el correo no es de ninguna compra (sale de la lista por asignar), y con él los demás de su envío que no estén
        /// aplicados. 409 si ya está aplicado. NestoAPI#857e: con <paramref name="ignorarRemitente"/>, además deja su remitente (la dirección
        /// exacta) como «Ignorar» (<see cref="IRepositorioCorreosSeguimiento.IgnorarRemitente"/>); el mensaje dice lo que se ha hecho.
        /// </summary>
        public async Task<ResultadoOperacionCorreoCompra> Descartar(int id, string usuario, bool ignorarRemitente = false)
        {
            ResultadoOperacionCorreoCompra resultado = await DescartarCorreo(id, usuario).ConfigureAwait(false);
            if (!ignorarRemitente || resultado.Codigo != CodigoOperacionCorreoCompra.Ok)
            {
                return resultado;
            }
            CorreoSeguimientoFila fila = await repositorio.LeerCorreo(id).ConfigureAwait(false);
            string remitente = ReglaIgnorarRemitente.Remitente(fila?.RemitenteDireccion);
            if (remitente == null)
            {
                resultado.Mensaje += " No se ha podido dejar de mirar su remitente: no tiene una dirección válida (o es de Nueva Visión).";
            }
            else if (!repositorio.AvisosProveedorDisponibles())
            {
                resultado.Mensaje += $" No se ha podido dejar de mirar {remitente}: hay que lanzar antes Scripts/Issue857e_ComprasCorreosRemitentesPdf.sql.";
            }
            else
            {
                _ = await repositorio.IgnorarRemitente(remitente, usuario, id).ConfigureAwait(false);
                resultado.RemitenteIgnorado = remitente;
                resultado.Mensaje += $" Desde ahora no se mirarán los correos de {remitente}.";
            }
            return resultado;
        }

        private async Task<ResultadoOperacionCorreoCompra> DescartarCorreo(int id, string usuario)
        {
            if (!Disponible)
            {
                return Error(CodigoOperacionCorreoCompra.SinTabla, MENSAJE_SIN_SCRIPT);
            }
            CorreoSeguimientoFila fila = await repositorio.Descartar(id, usuario).ConfigureAwait(false);
            if (fila == null)
            {
                return Error(CodigoOperacionCorreoCompra.NoExiste, $"No existe el correo {id}.");
            }
            if (fila.PedidoAplicado.HasValue)
            {
                return Error(CodigoOperacionCorreoCompra.Conflicto,
                    $"Este correo ya está aplicado al pedido de compra {fila.PedidoAplicado}: no se puede descartar.");
            }
            int delEnvio = 0;
            foreach (CorreoSeguimientoFila otro in (await EnvioDe(fila).ConfigureAwait(false))
                .Where(f => f.Id != fila.Id && !f.PedidoAplicado.HasValue && f.Descartado != true))
            {
                CorreoSeguimientoFila antes = await repositorio.Descartar(otro.Id, usuario).ConfigureAwait(false);
                if (antes != null && !antes.PedidoAplicado.HasValue && antes.Descartado != true)
                {
                    delEnvio++;
                }
            }
            string mensaje = fila.Descartado == true ? "Este correo ya estaba descartado." : "Descartado: no es de ninguna compra.";
            if (delEnvio > 0)
            {
                mensaje += $" También se han descartado {delEnvio} correo(s) más del mismo envío.";
            }
            return new ResultadoOperacionCorreoCompra { Codigo = CodigoOperacionCorreoCompra.Ok, Mensaje = mensaje, CorreosDelMismoEnvio = delEnvio };
        }
        private static ResultadoOperacionCorreoCompra Ok(RespuestaAsignacionCorreoCompraDTO respuesta) =>
            new ResultadoOperacionCorreoCompra { Codigo = CodigoOperacionCorreoCompra.Ok, Mensaje = respuesta.Mensaje, Respuesta = respuesta };

        private static ResultadoOperacionCorreoCompra Error(CodigoOperacionCorreoCompra codigo, string mensaje) =>
            new ResultadoOperacionCorreoCompra { Codigo = codigo, Mensaje = mensaje };
    }
}
