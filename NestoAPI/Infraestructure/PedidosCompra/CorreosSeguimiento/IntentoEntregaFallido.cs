using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>
    /// 30/11/26 (Carlos, caso SEUR PV26-58844 de Postquam: «Se supone que nosotros ya habíamos adelantado la fecha de recepción a esa fecha
    /// y al recibir este correo hay que retrasarla al próximo día laborable»). LA REGLA (pura) del INTENTO DE ENTREGA FALLIDO que dice la
    /// propia agencia (<see cref="EstadoEnvioAgencia.IntentoFallido"/>; hoy solo lo lee la clase de SEUR):
    /// <list type="bullet">
    /// <item>Nuevo día previsto = el próximo día hábil de Algete después del día del intento (<see cref="NuevoIntento"/>: el mismo calendario
    /// que el disponible estimado, <see cref="ReglaDisponibleCompra"/>). Queda como la entrega estimada del correo (origen Agencia).</item>
    /// <item>Orden de los correos (<see cref="PuedeCorregirlo"/>): manda el más reciente, pero uno posterior que dé un día ANTERIOR al nuevo
    /// intento («será entregado hoy» siete minutos después del intento fallido) solo cuenta si ese día sigue abierto para el almacén cuando se
    /// procesa (<see cref="DiaAunAbierto"/>: hoy, laborable y antes de la hora de corte, lo mismo que la fecha vencida de #865); si no, sigue
    /// mandando el nuevo intento.</item>
    /// <item>Retraso acotado (<see cref="QueSePuedenCambiar"/>): con la fecha del envío salida de un intento fallido, una línea solo se RETRASA
    /// si su fecha de ahora la puso un correo de ESE MISMO envío aplicado a ese pedido (<see cref="FechasPuestasPorElEnvio"/>); las demás
    /// (puestas a mano, por el envío del pedido o por otra cosa) se respetan. Lo que no es retrasar (sin fecha, o una fecha posterior) va
    /// como siempre.</item>
    /// </list>
    /// </summary>
    public static class ReglaIntentoEntregaFallido
    {
        public const int LONGITUD_MOTIVO = 50;
        /// <summary>El origen de la fecha del envío para el rastro (<see cref="ReglaFechaRecepcionPorCorreo.Origen"/>).</summary>
        public const string ORIGEN = "IntentoFallido";

        /// <summary>El próximo día hábil de Algete después de <paramref name="dia"/> (sin sábados, domingos ni <paramref name="esFestivo"/>).</summary>
        public static DateTime NuevoIntento(DateTime dia, Func<DateTime, bool> esFestivo) =>
            ReglaDisponibleCompra.Calcular(dia.Date, null, TimeSpan.Zero, esFestivo);

        /// <summary>
        /// Pone en el análisis la entrega estimada del nuevo intento (origen Agencia), si la agencia ha dicho un intento fallido y no da ella
        /// otra fecha. Sin intento o en una salida nuestra, nada.
        /// </summary>
        public static void Completar(AnalisisCorreoSeguimiento analisis, Func<DateTime, bool> esFestivo)
        {
            if (analisis?.IntentoFallido == null || analisis.EsSalidaNuestra || analisis.EntregaEstimada != null)
            {
                return;
            }
            analisis.EntregaEstimada = new EntregaEstimada { Dia = NuevoIntento(analisis.IntentoFallido.Dia, esFestivo) };
            analisis.OrigenEntrega = OrigenEntregaCorreo.AGENCIA;
        }

        /// <summary>¿Es un correo de intento fallido (EstadoEnvio «IntentoFallido»)?</summary>
        public static bool Es(CorreoSeguimientoFila fila) =>
            fila != null && string.Equals(fila.EstadoEnvio?.Trim(), nameof(EstadoEnvioAgencia.IntentoFallido), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// ¿El correo <paramref name="posterior"/> (llegado después del intento fallido, en el mismo bulto) corrige al nuevo intento? Sí si da
        /// ese día o uno posterior; si da uno anterior, solo si ese día aún está abierto para el almacén (<paramref name="diaAunAbierto"/>; sin
        /// ella, nunca: así lo ve quien lo mire otro día, como la fecha vencida de #865).
        /// </summary>
        public static bool PuedeCorregirlo(CorreoSeguimientoFila posterior, CorreoSeguimientoFila fallido, Func<DateTime, bool> diaAunAbierto)
        {
            if (posterior?.EntregaEstimadaDia == null || fallido?.EntregaEstimadaDia == null)
            {
                return true;
            }
            DateTime dia = posterior.EntregaEstimadaDia.Value.Date;
            return dia >= fallido.EntregaEstimadaDia.Value.Date || (diaAunAbierto != null && diaAunAbierto(dia));
        }

        /// <summary>
        /// ¿Ese día aún puede llegar algo al almacén, visto en <paramref name="momento"/>? Solo si es el mismo día, laborable de Algete y antes de
        /// la hora de corte del picking (el mismo criterio que «la agencia aún puede entregar hoy» de la fecha vencida, #865).
        /// </summary>
        public static Func<DateTime, bool> DiaAunAbierto(DateTime momento, Func<TimeSpan> horaCorte, Func<DateTime, bool> esFestivo) => dia =>
        {
            if (dia.Date != momento.Date || dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday
                || (esFestivo != null && esFestivo(dia.Date)))
            {
                return false;
            }
            try
            {
                return horaCorte != null && momento.TimeOfDay < horaCorte();
            }
            catch (Exception)
            {
                return false; // sin hora de corte, el día se da por terminado (lo prudente: no adelantar)
            }
        };

        /// <summary>Las fechas de recepción que han puesto en ese pedido los correos del envío aplicados a él (sin repetir).</summary>
        public static List<DateTime> FechasPuestasPorElEnvio(IEnumerable<CorreoSeguimientoFila> envio, string empresa, int pedido)
        {
            string clave = AsignadorPedidosCompra.Clave(empresa, pedido);
            return (envio ?? Enumerable.Empty<CorreoSeguimientoFila>())
                .Where(f => f?.PedidoAplicado != null && f.FechaRecepcionAplicada.HasValue
                    && AsignadorPedidosCompra.Clave(f.EmpresaAplicada, f.PedidoAplicado.Value) == clave)
                .Select(f => f.FechaRecepcionAplicada.Value.Date)
                .Distinct()
                .OrderBy(d => d)
                .ToList();
        }

        /// <summary>
        /// De las líneas que cambiarían a <paramref name="fecha"/>, las que se pueden cambiar por un intento fallido: sin fecha o con una
        /// posterior (no es retrasar), o con una anterior que puso el propio envío (<paramref name="fechasDelEnvio"/>). PURA.
        /// </summary>
        public static List<LineaCompraCorreo> QueSePuedenCambiar(IEnumerable<LineaCompraCorreo> cambian, DateTime fecha, IEnumerable<DateTime> fechasDelEnvio)
        {
            var delEnvio = new HashSet<DateTime>((fechasDelEnvio ?? Enumerable.Empty<DateTime>()).Select(d => d.Date));
            return (cambian ?? Enumerable.Empty<LineaCompraCorreo>())
                .Where(l => l != null && (!l.FechaRecepcion.HasValue || l.FechaRecepcion.Value.Date >= fecha.Date || delEnvio.Contains(l.FechaRecepcion.Value.Date)))
                .ToList();
        }

        /// <summary>
        /// Lo que se cambia de verdad con esa petición: sin <see cref="PeticionAplicacionFecha.SoloRetrasarFechasDelEnvio"/>, todas las que
        /// cambian (lo de siempre); con ella, las de <see cref="QueSePuedenCambiar"/>, y las demás quedan respetadas. PURA (la usan el repositorio
        /// de verdad, dentro de su transacción, y el de las pruebas).
        /// </summary>
        public static (List<LineaCompraCorreo> Cambian, List<LineaCompraCorreo> Respetadas) Filtrar(List<LineaCompraCorreo> cambian, PeticionAplicacionFecha peticion)
        {
            List<LineaCompraCorreo> todas = cambian ?? new List<LineaCompraCorreo>();
            if (peticion?.SoloRetrasarFechasDelEnvio == null)
            {
                return (todas, new List<LineaCompraCorreo>());
            }
            List<LineaCompraCorreo> permitidas = QueSePuedenCambiar(todas, peticion.Fecha, peticion.SoloRetrasarFechasDelEnvio);
            return (permitidas, todas.Where(l => !permitidas.Contains(l)).ToList());
        }

        /// <summary>Para el mensaje de la aplicación (de usted).</summary>
        public static string TextoRespetadas(int lineas) => lineas == 1
            ? "Una línea con otra fecha no se ha retrasado: el intento de entrega fallido solo retrasa la fecha que puso este mismo envío."
            : $"{lineas} líneas con otra fecha no se han retrasado: el intento de entrega fallido solo retrasa la fecha que puso este mismo envío.";

        /// <summary>El texto del intento para el reenvío y la lista: «intento de entrega fallido el 27/11/2026 (AUSENCIA)».</summary>
        public static string Texto(DateTime? dia, string motivo)
        {
            string texto = "intento de entrega fallido";
            if (dia.HasValue)
            {
                texto += " el " + dia.Value.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrWhiteSpace(motivo))
            {
                texto += " (" + motivo.Trim() + ")";
            }
            return texto;
        }
    }
}
