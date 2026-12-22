using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>NestoAPI#857 (fase 3): una línea en el aire del pedido de compra al que se aplica la fecha de un correo.</summary>
    public class LineaCompraCorreo
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public short Estado { get; set; }
        public bool Enviado { get; set; }
        public int Cantidad { get; set; }
        public DateTime? FechaRecepcion { get; set; }
        public string Proveedor { get; set; }
    }

    /// <summary>NestoAPI#857 (fase 3): lo que se pide al repositorio para poner la fecha de un correo en un pedido, en una transacción.</summary>
    public class PeticionAplicacionFecha
    {
        public int CorreoId { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>El día de llegada (<see cref="ReglaFechaRecepcionPorCorreo"/>).</summary>
        public DateTime Fecha { get; set; }
        public bool Reasignar { get; set; }
        public bool Automatico { get; set; }
        /// <summary>Para el correo (AplicadoPor) y Modificaciones: el usuario o «(automático)».</summary>
        public string AplicadoPor { get; set; }
        /// <summary>Para LinPedidoCmp.Usuario (varchar(30)).</summary>
        public string UsuarioLineas { get; set; }
        public string Agencia { get; set; }
        public string Codigo { get; set; }
        /// <summary>Asignado a mano: si se eligió el pedido sugerido (null = no había sugerido, o automático).</summary>
        public bool? EligioSugerido { get; set; }
        /// <summary>
        /// NestoAPI#857f: corregir la fecha de un correo YA aplicado a este mismo pedido (la agencia ha dicho otra cosa: su correo o su
        /// consulta). Sin esto, un correo aplicado al mismo pedido no toca nada.
        /// </summary>
        public bool Corregir { get; set; }
        /// <summary>NestoAPI#857f: de dónde sale la fecha (<see cref="ReglaFechaRecepcionPorCorreo.Origen"/>), para el rastro.</summary>
        public string OrigenFecha { get; set; }
        /// <summary>
        /// 20/11/26: los nº de orden de las líneas del aviso que casan con este pedido (<see cref="ReglaLineasAvisoSalida"/>): la fecha va SOLO a
        /// esas. Null = sin líneas del aviso (o ninguna casa): a todas las líneas en el aire del pedido, como antes.
        /// </summary>
        public List<int> Ordenes { get; set; }
        /// <summary>Las líneas casadas (con las unidades del envío y si es parcial), para el rastro y la marca del correo.</summary>
        public List<LineaCasadaAviso> LineasCasadas { get; set; }
        /// <summary>NestoAPI#897: por qué se eligió el pedido (control de pendientes), para el rastro; null si no hay nada que decir.</summary>
        public string PorQuePedido { get; set; }
        /// <summary>
        /// 30/11/26: la fecha del envío sale de un INTENTO DE ENTREGA FALLIDO (<see cref="ReglaIntentoEntregaFallido"/>): una línea solo se
        /// retrasa si su fecha de ahora es una de estas (las que puso el propio envío en ese pedido); las demás se respetan. Null = lo de
        /// siempre (se pone la fecha a todas las que cambian).
        /// </summary>
        public List<DateTime> SoloRetrasarFechasDelEnvio { get; set; }
        /// <summary>30/11/26: el intento fallido que manda (para el rastro): su correo, el día del intento y el motivo.</summary>
        public int? CorreoIntentoFallido { get; set; }
        public DateTime? IntentoFallidoDia { get; set; }
        public string MotivoIntentoFallido { get; set; }
        /// <summary>
        /// 30/11/26: el envío estaba descartado y se le quita el descarte porque hoy es evidente de qué pedido es (<see cref="ReglaDescarteEnvio"/>):
        /// desde cuándo, por quién y por qué. Null = no estaba descartado (o se asigna a mano).
        /// </summary>
        public string DescarteQuitado { get; set; }
        /// <summary>
        /// 03/12/26 (<see cref="ReglaEntregaConfirmada"/>): la agencia dice que ya está entregado y <see cref="Fecha"/> es hoy: solo se ADELANTAN
        /// las líneas con fecha posterior a hoy que no son de otro envío vivo (<see cref="OtrosEnvios"/>); si no hay ninguna, no se escribe nada
        /// (ni se marca el correo: <see cref="EstadoAplicacionFecha.SinAdelantar"/>).
        /// </summary>
        public bool EntregaConfirmada { get; set; }
        /// <summary>03/12/26: con <see cref="EntregaConfirmada"/>, las fechas que puso este mismo envío en el pedido (lo suyo).</summary>
        public List<DateTime> FechasDelEnvio { get; set; }
        /// <summary>03/12/26: con <see cref="EntregaConfirmada"/>, los otros envíos vivos del mismo pedido (lo suyo no se toca).</summary>
        public List<EnvioVivoDelPedido> OtrosEnvios { get; set; }
    }

    public enum EstadoAplicacionFecha
    {
        /// <summary>Puesta (con <see cref="ResultadoAplicacionFecha.LineasCambiadas"/> líneas cambiadas; 0 si ya tenían esa fecha).</summary>
        Aplicada,
        /// <summary>El correo ya estaba aplicado a ese mismo pedido: no se toca nada.</summary>
        YaAplicadoAlMismo,
        /// <summary>El correo ya estaba aplicado a OTRO pedido y no se ha pedido reasignar.</summary>
        AplicadoAOtro,
        /// <summary>El pedido no tiene ninguna línea en el aire (-1/1 con Enviado).</summary>
        NoEnElAire,
        NoExisteCorreo,
        /// <summary>
        /// 03/12/26: con <see cref="PeticionAplicacionFecha.EntregaConfirmada"/>, ninguna línea del envío tenía fecha posterior a hoy (o eran de
        /// otro envío): no se ha escrito nada ni se ha marcado el correo.
        /// </summary>
        SinAdelantar
    }

    public class ResultadoAplicacionFecha
    {
        public EstadoAplicacionFecha Estado { get; set; }
        /// <summary>Las líneas en el aire del pedido, como estaban ANTES.</summary>
        public List<LineaCompraCorreo> LineasAntes { get; set; } = new List<LineaCompraCorreo>();
        public int LineasCambiadas { get; set; }
        public string Proveedor { get; set; }
        /// <summary>A qué pedido estaba aplicado antes el correo (al reasignar o si ya lo estaba).</summary>
        public string EmpresaAnterior { get; set; }
        public int? PedidoAnterior { get; set; }
        /// <summary>30/11/26: con un intento fallido, las líneas que tenían otra fecha y NO se han retrasado (no la puso este envío).</summary>
        public List<LineaCompraCorreo> LineasRespetadas { get; set; } = new List<LineaCompraCorreo>();
        /// <summary>03/12/26: con una entrega confirmada, las líneas con fecha futura que son de otro envío vivo del pedido (no se adelantan).</summary>
        public List<LineaCompraCorreo> LineasDeOtroEnvio { get; set; } = new List<LineaCompraCorreo>();
    }

    /// <summary>
    /// NestoAPI#857 (fase 3, decisión de Carlos 12/11/26): ¿a qué pedido se puede poner la fecha SIN preguntar? Solo si la asignación es
    /// inequívoca: el correo no es una salida nuestra y tiene EXACTAMENTE un pedido candidato (su número en el texto, o el proveedor
    /// reconocido tiene un único pedido en el aire). Con 0 o con varios, queda por asignar. PURA.
    /// </summary>
    public static class ReglaAsignacionInequivoca
    {
        public static CandidatoPedidoCompra Pedido(bool? esSalidaNuestra, IEnumerable<CandidatoPedidoCompra> candidatos)
        {
            if (esSalidaNuestra == true)
            {
                return null;
            }
            List<CandidatoPedidoCompra> distintos = (candidatos ?? Enumerable.Empty<CandidatoPedidoCompra>())
                .Where(c => c != null && c.Pedido > 0)
                .GroupBy(c => AsignadorPedidosCompra.Clave(c.Empresa, c.Pedido))
                .Select(g => g.First())
                .ToList();
            return distintos.Count == 1 ? distintos[0] : null;
        }

        public static CandidatoPedidoCompra Pedido(CorreoSeguimientoFila fila) =>
            fila == null ? null : Pedido(fila.EsSalidaNuestra, AsignadorPedidosCompra.Deserializar(fila.PedidosCandidatos));
    }

    /// <summary>
    /// NestoAPI#857 (fase 3): la fecha de recepción que se escribe es el DÍA DE LLEGADA, no el disponible (el cálculo de la fecha de
    /// entrega al cliente ya saca lo que llega el día F en el picking del laborable siguiente). = la entrega estimada que dice el correo;
    /// si no dice ninguna, el día de (recibido + las horas de la agencia: 24 paquetería, 48 grupaje; sin agencia conocida, 48). Nunca
    /// antes de hoy. PURA.
    /// </summary>
    /// <summary>
    /// NestoAPI#857g: el día que llega lo que una agencia tiene «sin noticias» (recibido + su plazo). Por defecto en horas naturales
    /// (recibido + 24/48 h); si la agencia lo pide (<see cref="IAgenciaEntrada.PlazoEnLaborables"/>: DB Schenker, 72 h = 3 laborables), en días
    /// LABORABLES de Algete: sin sábados, domingos ni <paramref name="esFestivo"/> (sin él, solo fines de semana). PURA.
    /// </summary>
    public static class PlazoAgenciaEntrada
    {
        private const int TOPE_DIAS = 400;

        public static DateTime DiaDeLlegada(DateTime recibido, int horas, bool enLaborables, Func<DateTime, bool> esFestivo = null)
        {
            if (!enLaborables)
            {
                return recibido.AddHours(horas).Date;
            }
            int dias = Math.Max(1, (int)Math.Ceiling(horas / 24.0));
            DateTime dia = recibido.Date;
            for (int i = 0; i < TOPE_DIAS && dias > 0; i++)
            {
                dia = dia.AddDays(1);
                if (dia.DayOfWeek != DayOfWeek.Saturday && dia.DayOfWeek != DayOfWeek.Sunday && (esFestivo == null || !esFestivo(dia)))
                {
                    dias--;
                }
            }
            return dia;
        }

        /// <summary>Por el nombre de la agencia guardado en el correo; sin agencia conocida, <see cref="ReglaFechaRecepcionPorCorreo.HORAS_SIN_AGENCIA"/> naturales.</summary>
        public static DateTime DiaDeLlegada(DateTime recibido, string agencia, Func<DateTime, bool> esFestivo = null)
        {
            IAgenciaEntrada conocida = AgenciasEntradaRegistradas.PorNombre(agencia);
            return DiaDeLlegada(recibido, conocida?.HorasHastaEntrega ?? ReglaFechaRecepcionPorCorreo.HORAS_SIN_AGENCIA, conocida?.PlazoEnLaborables == true, esFestivo);
        }
    }

    public static class ReglaFechaRecepcionPorCorreo
    {
        public const int HORAS_SIN_AGENCIA = AgenciaEntradaPorPatrones.HORAS_GRUPAJE;
        /// <summary>El job solo escribe con correos de los últimos días (los viejos ya no dicen nada de la llegada).</summary>
        public const int DIAS_APLICACION_AUTOMATICA = 3;

        public static DateTime Calcular(DateTime? entregaEstimadaDia, DateTime recibido, int? horasHastaEntrega, DateTime hoy)
        {
            DateTime dia = entregaEstimadaDia?.Date ?? recibido.AddHours(horasHastaEntrega ?? HORAS_SIN_AGENCIA).Date;
            return dia < hoy.Date ? hoy.Date : dia;
        }

        /// <summary>Las horas de la agencia guardada en el correo (por su nombre); null si no es una conocida.</summary>
        public static int? HorasDe(string agencia) => AgenciasEntradaRegistradas.PorNombre(agencia)?.HorasHastaEntrega;

        /// <param name="esFestivo">NestoAPI#857g: festivos de Algete para las agencias con plazo en laborables (sin él, solo fines de semana).</param>
        public static DateTime Calcular(CorreoSeguimientoFila fila, DateTime hoy, Func<DateTime, bool> esFestivo = null)
        {
            DateTime dia = fila.EntregaEstimadaDia?.Date ?? PlazoAgenciaEntrada.DiaDeLlegada(fila.Recibido, fila.Agencia, esFestivo);
            return dia < hoy.Date ? hoy.Date : dia;
        }

        /// <summary>
        /// La fecha de un ENVÍO (correos que comparten código, <see cref="MismoEnvio"/>). Carlos 14/11/26: por cada seguimiento (bulto),
        /// manda su ÚLTIMO correo con fecha (una reprogramación corrige a la anterior; uno sin fecha no la borra) y, si alguno dice que
        /// se ha entregado, el día de la entrega (<see cref="EntregaConfirmadaCorreo"/>); entre bultos, el que llegue más tarde (el pedido
        /// no está hasta que llega el último). Un correo sin código es su propio bulto. Si ningún bulto tiene fecha, el plazo de la agencia
        /// desde el PRIMER correo de cada bulto (30/11/26, <see cref="LlegadaSinFecha"/>; antes, desde el más reciente). La misma para todos sus correos. Caso real 13/11/26 (Weelko): con la más tardía de todos los correos
        /// salía el 16/11 de UPS aunque luego lo reprogramó al 13/11 y entregó ese día.
        /// </summary>
        /// <param name="diaAunAbierto">30/11/26: si un día sigue abierto para el almacén (<see cref="ReglaIntentoEntregaFallido.DiaAunAbierto"/>);
        /// null = ninguno (un «hoy» posterior a un intento fallido no lo corrige).</param>
        public static DateTime Calcular(IEnumerable<CorreoSeguimientoFila> envio, DateTime hoy, Func<DateTime, bool> esFestivo = null,
            Func<DateTime, bool> diaAunAbierto = null)
        {
            DateTime? dia = DiaDeLlegada(envio, esFestivo, diaAunAbierto);
            DateTime fecha = !dia.HasValue || dia.Value < hoy.Date ? hoy.Date : dia.Value;
            // El suelo de «hoy» también puede caer en un día cerrado
            return Origen(envio, diaAunAbierto) == ORIGEN_ENTREGADO ? fecha : DiaQueSeRecibe(fecha, esFestivo);
        }

        private const int TOPE_DIAS_CERRADOS = 30;

        /// <summary>
        /// Carlos 22/12/26 (Tevian → 221050: «lo recibirá a partir de mañana» en un correo del 22/12 daba el 24/12, Nochebuena, con el almacén
        /// cerrado; hasta el 28 no se puede recibir): una llegada PREVISTA nunca cae en un día en que Algete no recibe (sábado, domingo o
        /// festivo de Algete, los de empresa incluidos): pasa al siguiente laborable. Lo diga quien lo diga (agencia, proveedor o el plazo
        /// en horas): el camión no puede entregar con el almacén cerrado. Lo ya ENTREGADO no se mueve (es un hecho). Sin
        /// <paramref name="esFestivo"/>, solo fines de semana. PURA.
        /// </summary>
        public static DateTime DiaQueSeRecibe(DateTime dia, Func<DateTime, bool> esFestivo = null)
        {
            DateTime d = dia.Date;
            for (int i = 0; i < TOPE_DIAS_CERRADOS && (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday || (esFestivo != null && esFestivo(d))); i++)
            {
                d = d.AddDays(1);
            }
            return d;
        }

        /// <summary>
        /// NestoAPI#865: el día de llegada que dicen los correos del envío SIN el suelo de hoy (puede ser pasado: la fecha vencida
        /// recalculada lo trata entonces como «sin noticias»). Null sin correos. Las mismas reglas que <see cref="Calcular(IEnumerable{CorreoSeguimientoFila}, DateTime)"/>.
        /// </summary>
        public static DateTime? DiaDeLlegada(IEnumerable<CorreoSeguimientoFila> envio, Func<DateTime, bool> esFestivo = null,
            Func<DateTime, bool> diaAunAbierto = null)
        {
            List<CorreoSeguimientoFila> correos = (envio ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f != null).ToList();
            CorreoSeguimientoFila ultimo = correos.OrderByDescending(f => f.Recibido).ThenByDescending(f => f.Id).FirstOrDefault();
            if (ultimo == null)
            {
                return null;
            }
            DateTime? llegada = LlegadaDelEnvio(correos, diaAunAbierto) ?? LlegadaSinFecha(correos, esFestivo);
            // Carlos 22/12/26: lo previsto nunca en un día cerrado; lo entregado, el día que fue
            return !llegada.HasValue || Origen(correos, diaAunAbierto) == ORIGEN_ENTREGADO ? llegada : DiaQueSeRecibe(llegada.Value, esFestivo);
        }

        /// <summary>
        /// 30/11/26 (Carlos; caso DHL 4313144860 → 220993): ningún bulto trae fecha. El plazo de la agencia se cuenta desde el PRIMER correo de
        /// cada bulto (el aviso de salida), no desde el último: un correo posterior sin fecha del mismo bulto no reinicia la cuenta (antes, el
        /// 30/11 8:00 + 48 h = 02/12 pisó el 27/11 del aviso del 26/11 19:56). La agencia: la primera conocida del bulto (un correo sin agencia
        /// no cambia las 24 h de DHL por las 48 h «sin agencia»); si ninguna, la del primero. Entre bultos, el que llegue más tarde (el pedido
        /// no está hasta que llega el último). Null sin correos. PURA.
        /// </summary>
        internal static DateTime? LlegadaSinFecha(IEnumerable<CorreoSeguimientoFila> correos, Func<DateTime, bool> esFestivo = null) =>
            Bultos(correos ?? Enumerable.Empty<CorreoSeguimientoFila>()).Select(bulto =>
            {
                List<CorreoSeguimientoFila> enOrden = bulto.OrderBy(f => f.Recibido).ThenBy(f => f.Id).ToList();
                CorreoSeguimientoFila primero = enOrden[0];
                string agencia = enOrden.Select(f => f.Agencia).FirstOrDefault(a => AgenciasEntradaRegistradas.PorNombre(a) != null) ?? primero.Agencia;
                return (DateTime?)PlazoAgenciaEntrada.DiaDeLlegada(primero.Recibido, agencia, esFestivo);
            }).Max();

        public const string ORIGEN_ENTREGADO = "Entregado";
        public const string ORIGEN_HORAS = "Horas";

        /// <summary>
        /// NestoAPI#857f: de dónde sale la fecha del envío, para el rastro: «Entregado» (algún bulto entregado manda), «Agencia»/«Consulta» (lo
        /// dice la agencia), «Proveedor» (su aviso), o «Horas» (recibido + 24/48 h). Las mismas reglas que <see cref="DiaDeLlegada"/>.
        /// </summary>
        /// <remarks>30/11/26: «IntentoFallido» (<see cref="ReglaIntentoEntregaFallido.ORIGEN"/>) si manda el nuevo intento de un intento fallido.</remarks>
        public static string Origen(IEnumerable<CorreoSeguimientoFila> envio, Func<DateTime, bool> diaAunAbierto = null)
        {
            List<CorreoSeguimientoFila> correos = (envio ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f != null).ToList();
            List<(DateTime Dia, string Origen)> bultos = Bultos(correos).Select(b => LlegadaYOrigenDelBulto(b, diaAunAbierto)).Where(b => b.HasValue).Select(b => b.Value).ToList();
            return bultos.Any() ? bultos.OrderByDescending(b => b.Dia).First().Origen : ORIGEN_HORAS;
        }

        /// <summary>El día que llega el último bulto con fecha, o null si ningún bulto la tiene. PURA.</summary>
        internal static DateTime? LlegadaDelEnvio(IEnumerable<CorreoSeguimientoFila> correos, Func<DateTime, bool> diaAunAbierto = null) =>
            Bultos(correos).Select(b => LlegadaYOrigenDelBulto(b, diaAunAbierto)).Where(d => d.HasValue).Select(d => (DateTime?)d.Value.Dia).Max();

        /// <summary>Los correos por bulto (código); un correo sin código es su propio bulto.</summary>
        private static IEnumerable<List<CorreoSeguimientoFila>> Bultos(IEnumerable<CorreoSeguimientoFila> correos)
        {
            var porBulto = new Dictionary<string, List<CorreoSeguimientoFila>>(StringComparer.OrdinalIgnoreCase);
            foreach (CorreoSeguimientoFila correo in correos.Where(f => f != null))
            {
                HashSet<string> codigos = MismoEnvio.Codigos(correo);
                if (!codigos.Any())
                {
                    _ = codigos.Add("#correo-" + correo.Id + "-" + correo.Recibido.Ticks);
                }
                foreach (string codigo in codigos)
                {
                    if (!porBulto.TryGetValue(codigo, out List<CorreoSeguimientoFila> lista))
                    {
                        porBulto[codigo] = lista = new List<CorreoSeguimientoFila>();
                    }
                    lista.Add(correo);
                }
            }
            return porBulto.Values;
        }

        /// <summary>
        /// Un bulto: entregado → el día de la entrega; si no, NestoAPI#857f, la entrega estimada del último correo DE LA AGENCIA que la dé
        /// (su correo o su consulta: <see cref="OrigenEntregaCorreo.Prioridad"/>) y, si la agencia no ha dicho ninguna, la del último que la dé
        /// (el aviso del proveedor, o correos de antes de #857f sin origen); si ninguno, null.
        /// 30/11/26: tras un intento fallido, un correo posterior que dé un día anterior al nuevo intento no lo corrige salvo que ese día siga
        /// abierto (<see cref="ReglaIntentoEntregaFallido.PuedeCorregirlo"/>).
        /// </summary>
        private static (DateTime Dia, string Origen)? LlegadaYOrigenDelBulto(List<CorreoSeguimientoFila> correos, Func<DateTime, bool> diaAunAbierto)
        {
            CorreoSeguimientoFila entregado = correos.Where(EntregaConfirmadaCorreo.Es).OrderBy(f => f.Recibido).FirstOrDefault();
            if (entregado != null)
            {
                return (entregado.Recibido.Date, ORIGEN_ENTREGADO);
            }
            Func<CorreoSeguimientoFila, DateTime> cuando = f => f.EntregaConsultadaEl.HasValue && f.EntregaConsultadaEl > f.Recibido ? f.EntregaConsultadaEl.Value : f.Recibido;
            CorreoSeguimientoFila mejor = correos.Where(f => f.EntregaEstimadaDia.HasValue)
                .OrderByDescending(f => OrigenEntregaCorreo.Prioridad(f.OrigenEntrega))
                .ThenByDescending(cuando)
                .ThenByDescending(f => f.Id)
                .FirstOrDefault();
            if (mejor == null)
            {
                return null;
            }
            // 30/11/26 (PV26-58844: «no hemos podido entregar» a las 16:57 y «será entregado hoy» a las 17:04): el último intento fallido de
            // antes del que manda sigue mandando si el posterior da un día anterior a su nuevo intento que ya no está abierto
            CorreoSeguimientoFila fallido = correos.Where(f => f != mejor && ReglaIntentoEntregaFallido.Es(f) && f.EntregaEstimadaDia.HasValue
                    && OrigenEntregaCorreo.Prioridad(f.OrigenEntrega) >= OrigenEntregaCorreo.Prioridad(mejor.OrigenEntrega) && cuando(f) <= cuando(mejor))
                .OrderByDescending(cuando).ThenByDescending(f => f.Id)
                .FirstOrDefault();
            if (fallido != null && !ReglaIntentoEntregaFallido.PuedeCorregirlo(mejor, fallido, diaAunAbierto))
            {
                mejor = fallido;
            }
            if (ReglaIntentoEntregaFallido.Es(mejor))
            {
                return (mejor.EntregaEstimadaDia.Value.Date, ReglaIntentoEntregaFallido.ORIGEN);
            }
            return (mejor.EntregaEstimadaDia.Value.Date, string.IsNullOrWhiteSpace(mejor.OrigenEntrega) ? OrigenEntregaCorreo.PROVEEDOR : mejor.OrigenEntrega);
        }

        /// <summary>¿Lo bastante reciente para que el job escriba (o avise) solo?</summary>
        public static bool Reciente(DateTime recibido, DateTime ahora) => recibido >= ahora.AddDays(-DIAS_APLICACION_AUTOMATICA);
    }

    /// <summary>
    /// NestoAPI#857 (Carlos 14/11/26): ¿dice el correo que el paquete YA se ha entregado? Por el asunto o el extracto («Paquete
    /// entregado», «Tu paquete se ha entregado», «has been delivered»…). Una entrega futura («será entregado», «Entrega estimada») no
    /// cuenta. PURA.
    /// </summary>
    public static class EntregaConfirmadaCorreo
    {
        private static readonly Regex PATRON = new Regex(
            @"\b(se\s+ha\s+entregado|ha\s+sido\s+entregad[oa]|(paquete|env[ií]o|pedido|bulto)\s+entregado|has\s+been\s+delivered|was\s+delivered)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <remarks>NestoAPI#857f: también si la agencia lo ha dicho como estado (EstadoEnvio «Entregado»: su correo o su consulta).</remarks>
        public static bool Es(CorreoSeguimientoFila fila) =>
            fila != null && (string.Equals(fila.EstadoEnvio, nameof(EstadoEnvioAgencia.Entregado), StringComparison.OrdinalIgnoreCase)
                || PATRON.IsMatch(fila.Asunto ?? string.Empty) || PATRON.IsMatch(fila.Extracto ?? string.Empty));
    }

    /// <summary>
    /// 30/11/26 (Carlos; caso DHL 4313144860 → 220993: un correo del mismo envío SIN fecha movió la recepción del 27/11 —ya recalculada al
    /// 30/11 por #865— al 02/12). LA REGLA (pura): un correo nuevo de un envío YA aplicado a un pedido solo vuelve a poner la fecha del envío
    /// si APORTA algo: una entrega estimada (la de la agencia, la del proveedor, la consulta, el «hoy» de un reparto o el nuevo intento de un
    /// intento fallido, que la clase deja como entrega estimada), un intento fallido, una entrega confirmada o un bulto (código) que el envío
    /// aplicado aún no tenía (el pedido no está hasta que llega el último). Un estado sin día («EnCamino» tras un «Admitido») no aporta: no
    /// mueve nada. Si nada aporta, la fecha que tenga el pedido se respeta (la del envío, la recalculada por #865 o la puesta a mano) y el correo
    /// se queda sin aplicar (cuenta en el envío como siempre; el siguiente que aporte lo aplica con él).
    /// </summary>
    public static class ReglaCorreoSinNovedad
    {
        /// <summary>¿Aporta algo <paramref name="correo"/> frente a los códigos de los correos ya aplicados al pedido?</summary>
        public static bool Aporta(CorreoSeguimientoFila correo, ISet<string> codigosAplicados) =>
            correo != null && (correo.EntregaEstimadaDia.HasValue || EntregaConfirmadaCorreo.Es(correo) || ReglaIntentoEntregaFallido.Es(correo)
                || MismoEnvio.Codigos(correo).Any(c => codigosAplicados == null || !codigosAplicados.Contains(c)));

        /// <summary>
        /// True = no se toca la fecha: algún correo del envío está aplicado a ese pedido y ninguno de los <paramref name="pendientes"/> (sin
        /// aplicar) aporta nada. Sin correos aplicados a ese pedido (primera vez, descarte que se quita, otro pedido), false: lo de siempre.
        /// </summary>
        public static bool NoMueve(IEnumerable<CorreoSeguimientoFila> envio, IEnumerable<CorreoSeguimientoFila> pendientes, string empresa, int pedido)
        {
            string clave = AsignadorPedidosCompra.Clave(empresa, pedido);
            List<CorreoSeguimientoFila> aplicados = (envio ?? Enumerable.Empty<CorreoSeguimientoFila>())
                .Where(f => f?.PedidoAplicado != null && AsignadorPedidosCompra.Clave(f.EmpresaAplicada, f.PedidoAplicado.Value) == clave)
                .ToList();
            List<CorreoSeguimientoFila> sinAplicar = (pendientes ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f != null).ToList();
            if (!aplicados.Any() || !sinAplicar.Any())
            {
                return false;
            }
            var codigos = new HashSet<string>(aplicados.SelectMany(MismoEnvio.Codigos), StringComparer.OrdinalIgnoreCase);
            return !sinAplicar.Any(f => Aporta(f, codigos));
        }
    }

    /// <summary>NestoAPI#857 (fase 3): qué hacer con un correo según a qué pedido está ya aplicado. PURA.</summary>
    public static class ReglaAplicacionCorreo
    {
        /// <param name="corregir">NestoAPI#857f: aplicado al MISMO pedido no bloquea (se corrige su fecha).</param>
        public static EstadoAplicacionFecha? Bloqueo(string empresaAplicada, int? pedidoAplicado, string empresa, int pedido, bool reasignar, bool corregir = false)
        {
            if (!pedidoAplicado.HasValue)
            {
                return null;
            }
            if (AsignadorPedidosCompra.Clave(empresaAplicada, pedidoAplicado.Value) == AsignadorPedidosCompra.Clave(empresa, pedido))
            {
                return corregir ? (EstadoAplicacionFecha?)null : EstadoAplicacionFecha.YaAplicadoAlMismo;
            }
            return reasignar ? (EstadoAplicacionFecha?)null : EstadoAplicacionFecha.AplicadoAOtro;
        }

        /// <summary>20/11/26: con <paramref name="ordenes"/> (las líneas del aviso), solo esas; con null, todas. PURA.</summary>
        public static List<LineaCompraCorreo> DelAviso(IEnumerable<LineaCompraCorreo> lineas, IEnumerable<int> ordenes)
        {
            List<LineaCompraCorreo> todas = (lineas ?? Enumerable.Empty<LineaCompraCorreo>()).Where(l => l != null).ToList();
            if (ordenes == null)
            {
                return todas;
            }
            var elegidas = new HashSet<int>(ordenes);
            return todas.Where(l => elegidas.Contains(l.NumeroOrden)).ToList();
        }

        /// <summary>Las líneas a las que hay que cambiar la fecha (las que no tienen ya ese día).</summary>
        public static List<LineaCompraCorreo> QueCambian(IEnumerable<LineaCompraCorreo> lineas, DateTime fecha) =>
            (lineas ?? Enumerable.Empty<LineaCompraCorreo>())
                .Where(l => l != null && (!l.FechaRecepcion.HasValue || l.FechaRecepcion.Value.Date != fecha.Date))
                .ToList();
    }

    /// <summary>NestoAPI#857 (fase 3): el rastro en Modificaciones (una fila por pedido y aplicación). PURA.</summary>
    public static class RastroAplicacionFecha
    {
        public const string TABLA = "CompraFechaPorCorreo";
        /// <summary>30/11/26: un correo descartado que se asigna porque hoy es evidente de qué pedido es (siempre, cambie o no alguna fecha).</summary>
        public const string TABLA_DESCARTE_QUITADO = "CompraCorreoDescarteQuitado";

        public static string AnteriorDescarte(PeticionAplicacionFecha peticion) => JsonConvert.SerializeObject(new { peticion.CorreoId, Descartado = true });

        public static string NuevoDescarte(PeticionAplicacionFecha peticion) => JsonConvert.SerializeObject(new
        {
            peticion.CorreoId,
            peticion.Empresa,
            peticion.Pedido,
            FechaRecepcion = peticion.Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            peticion.AplicadoPor,
            peticion.DescarteQuitado
        });

        public static string Anterior(PeticionAplicacionFecha peticion, IEnumerable<LineaCompraCorreo> cambian) => JsonConvert.SerializeObject(new
        {
            peticion.Empresa,
            peticion.Pedido,
            Lineas = (cambian ?? Enumerable.Empty<LineaCompraCorreo>()).Select(l => new
            {
                l.NumeroOrden,
                l.Producto,
                FechaRecepcion = l.FechaRecepcion?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            })
        });

        public static string Nuevo(PeticionAplicacionFecha peticion, int lineasCambiadas, string empresaAnterior, int? pedidoAnterior) => JsonConvert.SerializeObject(new
        {
            peticion.Empresa,
            peticion.Pedido,
            FechaRecepcion = peticion.Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            LineasCambiadas = lineasCambiadas,
            peticion.CorreoId,
            peticion.Agencia,
            peticion.Codigo,
            peticion.Automatico,
            peticion.AplicadoPor,
            peticion.EligioSugerido,
            peticion.OrigenFecha,
            Corregida = peticion.Corregir ? true : (bool?)null,
            // 20/11/26: solo las líneas del aviso (con las unidades del envío y si es parcial); sin ellas, todo el pedido
            LineasAviso = peticion.Ordenes == null ? null : (peticion.LineasCasadas ?? new List<LineaCasadaAviso>())
                .Select(l => new { l.NumeroOrden, l.Producto, l.ReferenciaProveedor, l.Unidades, Pendiente = l.Cantidad, Parcial = l.Parcial ? true : (bool?)null }),
            EnvioParcial = peticion.Ordenes != null && (peticion.LineasCasadas ?? new List<LineaCasadaAviso>()).Any(l => l.Parcial) ? true : (bool?)null,
            ReasignadoDe = pedidoAnterior.HasValue ? AsignadorPedidosCompra.Clave(empresaAnterior, pedidoAnterior.Value) : null,
            peticion.PorQuePedido,
            peticion.DescarteQuitado,
            // 30/11/26: el intento de entrega fallido que manda (solo retrasa lo que puso su propio envío)
            IntentoFallido = peticion.SoloRetrasarFechasDelEnvio == null ? null : new
            {
                Correo = peticion.CorreoIntentoFallido,
                Dia = peticion.IntentoFallidoDia?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Motivo = peticion.MotivoIntentoFallido,
                FechasDelEnvio = peticion.SoloRetrasarFechasDelEnvio.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList()
            },
            // 03/12/26: la agencia dice que ya está entregado: lo futuro de este envío pasa a hoy
            EntregaConfirmada = peticion.EntregaConfirmada ? new
            {
                Motivo = ReglaEntregaConfirmada.MOTIVO_RASTRO,
                FechasDelEnvio = (peticion.FechasDelEnvio ?? new List<DateTime>()).Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList(),
                OtrosEnviosVivos = peticion.OtrosEnvios?.Count ?? 0
            } : null
        });
    }

    /// <summary>NestoAPI#857 (fase 3): el texto de la campana a Compras de un correo que se queda por asignar. PURA.</summary>
    public static class AvisoCorreoPorAsignar
    {
        public static string Titulo(CorreoSeguimientoFila fila) =>
            "Envío de un proveedor sin pedido asignado" + (string.IsNullOrWhiteSpace(fila?.Agencia) ? string.Empty : $" ({fila.Agencia.Trim()})");

        public static List<string> Lineas(CorreoSeguimientoFila fila, int candidatos)
        {
            var lineas = new List<string>();
            if (fila == null)
            {
                return lineas;
            }
            string seguimiento = string.IsNullOrWhiteSpace(fila.Codigo) ? "sin código de seguimiento" : $"seguimiento {fila.Codigo.Trim()}";
            lineas.Add($"Correo del {fila.Recibido.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)} de {fila.RemitenteDireccion}, {seguimiento}.");
            if (!string.IsNullOrWhiteSpace(fila.RemitentePaquete))
            {
                lineas.Add($"Lo envía: {fila.RemitentePaquete}.");
            }
            lineas.Add(candidatos == 0
                ? "No se ha reconocido a qué pedido de compra corresponde."
                : $"Puede ser de {candidatos} pedidos de compra distintos.");
            lineas.Add("Indique de qué pedido es (o descártelo) en Correos de seguimiento por asignar.");
            return lineas;
        }

        public static Dictionary<string, string> Datos(CorreoSeguimientoFila fila, string tipo) => new Dictionary<string, string>
        {
            ["tipo"] = tipo,
            ["correo"] = fila.Id.ToString(CultureInfo.InvariantCulture),
            ["agencia"] = fila.Agencia ?? string.Empty,
            ["codigo"] = fila.Codigo ?? string.Empty
        };
    }

    /// <summary>NestoAPI#857 (fase 3): ¿es un correo por asignar (para la lista de Compras)? PURA.</summary>
    public static class CorreosPorAsignar
    {
        public static bool Es(CorreoSeguimientoFila fila) =>
            fila != null && fila.EsSalidaNuestra != true && !fila.PedidoAplicado.HasValue && fila.Descartado != true;
    }
}
