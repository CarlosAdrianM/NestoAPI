using System;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedido 932041 (Bellsur, Carlos 03/12/26: «Sí, corregir»): qué día puede salir de Algete lo que ya viene de camino en una reposición
    /// terminada y aún sin recibir (<see cref="Models.PedidosVenta.PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO"/>). Antes se daba SIEMPRE el
    /// laborable siguiente a hoy, así que la fecha se corría un día cada noche hasta que alguien leía la caja: el correo del jueves 03/12 a las
    /// 9:00 decía «viernes 04/12» por la 81764 (terminada el miércoles 02/12) y la caja se leyó a las 9:05 del jueves.
    /// <para>LA REGLA (pura):</para>
    /// <list type="number">
    /// <item>Terminada HOY (o sin fecha de terminación): como siempre, el laborable siguiente a hoy.</item>
    /// <item>Terminada ANTES de hoy: llega el día de llegada (hoy si es laborable en Algete; si no, el siguiente laborable) con el PRIMER
    /// viaje de esa ruta (tienda → Algete) que el calendario de reposiciones tenga ese día, a su hora de llegada. Si llega ANTES de la hora de
    /// corte del picking, sale ese día (como cualquier otra entrada de hoy, <see cref="Reposiciones.CalculadoraFechaReposicion"/>).</item>
    /// <item>Si no hay viaje de esa ruta ese día, se desconoce la tienda, o llega a la hora de corte o después: como siempre (el laborable
    /// siguiente a hoy). La regla solo ADELANTA: nunca da una fecha posterior a la de antes.</item>
    /// <item>Más de <see cref="LABORABLES_MAXIMOS_DE_CAMINO"/> laborables de camino sin leerse: algo pasa (caja perdida, recepción sin
    /// hacer). No se da por llegada hoy a ciegas: como siempre, el laborable siguiente a hoy. Es lo prudente porque esa fecha se sigue
    /// corriendo un día cada día, y ese corrimiento es lo que hace que la promesa en riesgo «empeore» y avise
    /// (<c>ReglaEsperarReposicion</c> / <c>EmpeoraLoEsperado</c>); dar «hoy» cada mañana la dejaría esperando en silencio para siempre.</item>
    /// </list>
    /// Laborables de camino = laborables de Algete desde el día siguiente a la terminación hasta el día de llegada, ambos incluidos
    /// (terminada el viernes y hoy lunes → 1; terminada el miércoles y hoy jueves → 1).
    /// <para>Sugerencia 1760 (Carlos, 22/12/26: «en cuanto Reina o Alcobendas rellenan la reposición para dar al repartidor, aunque no sea su
    /// día de ruta, tenemos que empezar a tener en cuenta esos productos […] porque llegarán a Algete antes de lo previsto»). Solo con una
    /// reposición PUNTUAL (<see cref="HoraPuntual"/>), que desde ese día solo se puede hacer si el repartidor pasa hoy por la tienda o la lleva
    /// un compañero:</para>
    /// <list type="bullet">
    /// <item>Terminada HOY, en un día laborable de Algete SIN viaje de su ruta en el calendario: llega hoy a la hora (a) de su ruta
    /// (<see cref="HoraPuntual.MismoDia"/>); si es antes de la hora de corte, sale hoy; si no, como siempre. Con viaje hoy, como siempre (no
    /// cambia nada de lo de antes).</item>
    /// <item>Terminada ANTES de hoy y sin viaje de su ruta el día de llegada: ya salió de la tienda, así que llega con la hora (b) de su ruta
    /// (<see cref="HoraPuntual.DiaPosterior"/>) en vez de esperar al siguiente viaje del calendario. El tope de laborables de camino, igual.</item>
    /// </list>
    /// </summary>
    public static class ReglaReposicionDeCamino
    {
        /// <summary>
        /// Sugerencia 1760: las horas de llegada a Algete de la ruta de una reposición PUNTUAL para un día sin viaje en el calendario (la
        /// aprendida o, sin ella, la más tardía del calendario de su ruta). Null en <see cref="SaleEl"/> = no es puntual.
        /// </summary>
        public class HoraPuntual
        {
            /// <summary>(a) La de lo que se lee el mismo día en que se preparó. Null: no se sabe (como siempre).</summary>
            public TimeSpan? MismoDia { get; set; }
            /// <summary>(b) La de lo que se lee un día posterior. Null: no se sabe (como siempre).</summary>
            public TimeSpan? DiaPosterior { get; set; }
        }

        /// <summary>
        /// Laborables de camino a partir de los cuales ya no se da por llegada «hoy» (3: lo normal es 1; 2 es un día de retraso de la
        /// recepción; con más, que lo mire alguien).
        /// </summary>
        public const int LABORABLES_MAXIMOS_DE_CAMINO = 3;

        /// <summary>Hasta dónde se buscan laborables (un calendario con todo festivo no debe colgar la llamada).</summary>
        private const int DIAS_MAXIMOS = 60;

        /// <param name="ahora">Momento del cálculo (solo cuenta el día).</param>
        /// <param name="terminada">Cuándo se terminó la reposición (PreExtrProducto.Fecha de la entrada en Algete). Null = no se sabe.</param>
        /// <param name="horaLlegada">Día → hora de llegada a Algete del primer viaje de esa ruta ese día; null si ese día no hay viaje (o no se
        /// sabe la tienda).</param>
        /// <param name="horaCorte">Hora de corte del picking de Algete.</param>
        /// <param name="esLaborable">Día → ¿es laborable en Algete?</param>
        /// <param name="puntual">Sugerencia 1760: las horas de su ruta si es una reposición puntual; null si no lo es (lo de siempre).</param>
        /// <returns>El día (sin hora) desde el que esas unidades pueden salir en un picking.</returns>
        public static DateTime SaleEl(DateTime ahora, DateTime? terminada, Func<DateTime, TimeSpan?> horaLlegada, TimeSpan horaCorte,
            Func<DateTime, bool> esLaborable, HoraPuntual puntual = null)
        {
            if (esLaborable == null)
            {
                throw new ArgumentNullException(nameof(esLaborable));
            }
            DateTime hoy = ahora.Date;
            DateTime comoSiempre = PrimerLaborableDesde(hoy.AddDays(1), esLaborable);
            if (!terminada.HasValue || terminada.Value.Date > hoy)
            {
                return comoSiempre;
            }
            if (terminada.Value.Date == hoy)
            {
                // Sugerencia 1760: la puntual de hoy en un día sin viaje de su ruta sale hoy de la tienda y llega hoy a Algete
                if (puntual?.MismoDia == null || !esLaborable(hoy) || horaLlegada?.Invoke(hoy) != null)
                {
                    return comoSiempre;
                }
                return puntual.MismoDia.Value < horaCorte && hoy < comoSiempre ? hoy : comoSiempre;
            }
            DateTime diaLlegada = PrimerLaborableDesde(hoy, esLaborable);
            if (LaborablesDeCamino(terminada.Value, diaLlegada, esLaborable) > LABORABLES_MAXIMOS_DE_CAMINO)
            {
                return comoSiempre;
            }
            // Sugerencia 1760: la puntual ya salió de la tienda; sin viaje ese día, con la hora (b) de su ruta
            TimeSpan? hora = horaLlegada?.Invoke(diaLlegada) ?? puntual?.DiaPosterior;
            if (!hora.HasValue || hora.Value >= horaCorte)
            {
                return comoSiempre;
            }
            return diaLlegada < comoSiempre ? diaLlegada : comoSiempre;
        }

        /// <summary>Laborables de Algete desde el día siguiente a <paramref name="terminada"/> hasta <paramref name="diaLlegada"/>, ambos incluidos.</summary>
        public static int LaborablesDeCamino(DateTime terminada, DateTime diaLlegada, Func<DateTime, bool> esLaborable)
        {
            int laborables = 0;
            for (DateTime dia = terminada.Date.AddDays(1); dia <= diaLlegada.Date; dia = dia.AddDays(1))
            {
                if (esLaborable(dia))
                {
                    laborables++;
                }
            }
            return laborables;
        }

        private static DateTime PrimerLaborableDesde(DateTime dia, Func<DateTime, bool> esLaborable)
        {
            DateTime fecha = dia.Date;
            for (int i = 0; i < DIAS_MAXIMOS && !esLaborable(fecha); i++)
            {
                fecha = fecha.AddDays(1);
            }
            return fecha;
        }
    }
}
