using System;
using System.Globalization;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#764 (Carlos 30/10/26): el calendario de reparto de NUESTRA ruta (ruta interna) por código postal. Almacén
    /// (Alfredo) decide en última instancia qué pedidos van por ruta interna (las rutas de <c>RutasPropiasConfiguradas</c>,
    /// hoy AT y 16; la sugerencia 575 se lo propone). De los que van, el código postal de entrega dice qué día se sirven
    /// (<see cref="DiasRepartoCodigosPostales"/>: tabla <c>dbo.CodigosPostalesDiaReparto</c>, 01 = lunes … 05 = viernes).
    /// <list type="bullet">
    /// <item>Si ese día es festivo de Algete, el siguiente laborable (lunes y martes festivos → miércoles; viernes festivo →
    /// lunes).</item>
    /// <item>El picking se hace EL MISMO DÍA del reparto: la fecha de entrega de la línea es el día de reparto.</item>
    /// <item>El día de su ruta, antes de la hora de corte (<see cref="HORA_CORTE"/>, la del picking automático de las rutas
    /// internas) sale ese día; a partir de esa hora, el siguiente día de su ruta. Otro día, el próximo día de su ruta.</item>
    /// <item>Lo que se queda pendiente sin stock espera al siguiente día de su ruta (el picking solo saca estos pedidos el día
    /// que les toca, <see cref="EsDiaDeReparto"/>).</item>
    /// </list>
    /// Carlos 21/12/26: una fecha nominal concreta puede tener excepción (dbo.RutasDiaRepartoExcepciones,
    /// <see cref="ExcepcionesDiaRepartoRutas"/>): esa semana la ruta sale el día de la excepción, antes o después (Navidad 2026:
    /// la del jueves 24/12 el miércoles 23/12, la del viernes 25/12 el lunes 28/12…).
    /// Pura: los festivos y las excepciones llegan como función (las sobrecargas sin excepciones usan las de la tabla, en caché;
    /// sin tabla o en las pruebas, ninguna). Es el ÚNICO sitio con estas fechas.
    /// </summary>
    public static class CalendarioRutasDia
    {
        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <summary>
        /// La hora de corte de los pedidos de ruta interna con día de reparto: la del picking automático de rutas internas
        /// (<c>PickingRutasInternasJobsService</c>, cron <see cref="CRON_PICKING"/>), cuando sale la furgoneta. Es EN PUNTO: a
        /// esa hora ya no sale hoy. Distinta de <c>HoraCortePicking</c> (11:00), que es la de la agencia.
        /// </summary>
        public static readonly TimeSpan HORA_CORTE = new TimeSpan(9, 0, 0);

        /// <summary>El cron del picking automático de rutas internas: de lunes a viernes a la <see cref="HORA_CORTE"/>.</summary>
        public static string CRON_PICKING => $"{HORA_CORTE.Minutes} {HORA_CORTE.Hours} * * 1-5";

        /// <summary>Tope de seguridad al saltar festivos (un calendario roto que diga que todo es festivo no cuelga).</summary>
        private const int MAXIMO_DIAS_SALTO = 366;

        /// <summary>«01» → lunes … «05» → viernes (la columna Ruta de CodigosPostalesDiaReparto); cualquier otra cosa, null.</summary>
        public static DayOfWeek? DiaDeLaSemana(string codigoDia)
        {
            switch (codigoDia?.Trim())
            {
                case "01": return DayOfWeek.Monday;
                case "02": return DayOfWeek.Tuesday;
                case "03": return DayOfWeek.Wednesday;
                case "04": return DayOfWeek.Thursday;
                case "05": return DayOfWeek.Friday;
                default: return null;
            }
        }

        /// <summary>
        /// Las excepciones del día de reparto que usan las sobrecargas sin ellas: las de la tabla
        /// (<see cref="ExcepcionesDiaRepartoRutas.FechaRepartoDe"/>; sin tabla o en las pruebas, ninguna).
        /// </summary>
        private static readonly Func<DateTime, DateTime?> EXCEPCIONES_DE_LA_TABLA = ExcepcionesDiaRepartoRutas.FechaRepartoDe;

        /// <summary>Semanas que se siguen mirando tras el primer reparto encontrado: una de ellas pudo adelantarse antes.</summary>
        private const int SEMANAS_MAS_TRAS_ENCONTRAR = 2;

        /// <summary>
        /// El día de reparto en la semana (de lunes a domingo) que contiene <paramref name="fechaEnLaSemana"/>: su día nominal y,
        /// si es festivo, el siguiente laborable (que puede caer ya en la semana siguiente). Con las excepciones de la tabla.
        /// </summary>
        public static DateTime DiaRepartoDeLaSemana(DayOfWeek dia, DateTime fechaEnLaSemana, Func<DateTime, bool> esFestivo)
            => DiaRepartoDeLaSemana(dia, fechaEnLaSemana, esFestivo, EXCEPCIONES_DE_LA_TABLA);

        /// <summary>
        /// LA REGLA del día de reparto de una semana. Carlos 21/12/26: si la fecha nominal (el día de la ruta esa semana) tiene
        /// excepción (<paramref name="excepcion"/>: tabla dbo.RutasDiaRepartoExcepciones), sale ese día TAL CUAL (antes o después;
        /// no se vuelve a pasar por festivos: se valida al guardar). Si no, la nominal y, si es festivo, el siguiente laborable.
        /// </summary>
        /// <param name="excepcion">Fecha nominal → fecha en que sale, o null si no tiene. Null = sin excepciones.</param>
        public static DateTime DiaRepartoDeLaSemana(DayOfWeek dia, DateTime fechaEnLaSemana, Func<DateTime, bool> esFestivo,
            Func<DateTime, DateTime?> excepcion)
        {
            if (esFestivo == null)
            {
                throw new ArgumentNullException(nameof(esFestivo));
            }
            DateTime nominal = Lunes(fechaEnLaSemana).AddDays(((int)dia + 6) % 7);
            DateTime? movido = excepcion?.Invoke(nominal);
            return movido.HasValue ? movido.Value.Date : SiguienteLaborableDesde(nominal, esFestivo);
        }

        /// <summary>El primer día de reparto igual o posterior a <paramref name="desde"/> (sin hora). Con las excepciones de la tabla.</summary>
        public static DateTime ProximoDiaReparto(DayOfWeek dia, DateTime desde, Func<DateTime, bool> esFestivo)
            => ProximoDiaReparto(dia, desde, esFestivo, EXCEPCIONES_DE_LA_TABLA);

        /// <summary>
        /// El primer día de reparto igual o posterior a <paramref name="desde"/> (sin hora). Desde dos semanas antes: el reparto de
        /// una semana anterior pudo desplazarse hasta esta (festivos o una excepción que retrasa). Y, encontrado el primero, mira
        /// dos semanas más y se queda con el más temprano: la ruta de una semana posterior pudo adelantarse antes (excepción que
        /// adelanta). Sin excepciones los repartos van en orden, así que da lo mismo que antes.
        /// </summary>
        public static DateTime ProximoDiaReparto(DayOfWeek dia, DateTime desde, Func<DateTime, bool> esFestivo, Func<DateTime, DateTime?> excepcion)
        {
            DateTime inicio = desde.Date;
            DateTime? mejor = null;
            int semanasTrasEncontrar = 0;
            for (DateTime semana = Lunes(inicio).AddDays(-14); ; semana = semana.AddDays(7))
            {
                DateTime reparto = DiaRepartoDeLaSemana(dia, semana, esFestivo, excepcion);
                if (reparto >= inicio && (!mejor.HasValue || reparto < mejor.Value))
                {
                    mejor = reparto;
                }
                if (mejor.HasValue && semanasTrasEncontrar++ >= SEMANAS_MAS_TRAS_ENCONTRAR)
                {
                    return mejor.Value;
                }
            }
        }

        /// <summary>
        /// La fecha que CUENTA de una fecha de entrega ya guardada en un pedido con día de reparto <paramref name="dia"/>. Carlos
        /// 21/12/26: una línea guardada con el día de la ruta de una semana cuya ruta se ha movido por una excepción va con ese
        /// reparto. Se busca el último día <paramref name="dia"/> no posterior a la fecha (la nominal); si tiene excepción y la
        /// fecha está entre la nominal y el día en que habría salido sin la excepción (el siguiente laborable), cuenta la fecha
        /// de la excepción. Así una línea guardada el jueves 24/12, o el lunes 28/12 porque el 24 y el 25 eran festivos (como
        /// se calculaba antes de la excepción), sale el miércoles 23/12. En cualquier otro caso, la misma fecha.
        /// </summary>
        public static DateTime FechaQueCuenta(DayOfWeek dia, DateTime fecha, Func<DateTime, bool> esFestivo)
            => FechaQueCuenta(dia, fecha, esFestivo, EXCEPCIONES_DE_LA_TABLA);

        /// <summary>Ver <see cref="FechaQueCuenta(DayOfWeek, DateTime, Func{DateTime, bool})"/>, con las excepciones como dato.</summary>
        /// <returns>La fecha de la excepción (sin hora) o, si no se mueve, <paramref name="fecha"/> tal cual (con su hora, si la tiene).</returns>
        public static DateTime FechaQueCuenta(DayOfWeek dia, DateTime fecha, Func<DateTime, bool> esFestivo, Func<DateTime, DateTime?> excepcion)
        {
            DateTime f = fecha.Date;
            if (excepcion == null || f >= MAXIMA_FECHA_CON_EXCEPCION || f <= DateTime.MinValue.AddDays(7))
            {
                return fecha;
            }
            DateTime nominal = f.AddDays(-(((int)f.DayOfWeek - (int)dia + 7) % 7));
            DateTime? movido = excepcion(nominal);
            if (!movido.HasValue)
            {
                return fecha;
            }
            DateTime sinExcepcion = esFestivo == null ? nominal : SiguienteLaborableDesde(nominal, esFestivo);
            return f <= sinExcepcion ? movido.Value.Date : fecha;
        }

        /// <summary>Las fechas de retención (2099…) nunca se mueven.</summary>
        private static readonly DateTime MAXIMA_FECHA_CON_EXCEPCION = new DateTime(2099, 1, 1);

        /// <summary>
        /// La fecha de entrega (= día de picking) de una línea: el primer día de reparto que no sea antes de la fecha pedida ni
        /// de hoy; hoy solo si aún no ha llegado la hora de corte.
        /// </summary>
        /// <param name="fecha">La fecha de entrega que pide la línea (hoy o una futura).</param>
        /// <param name="ahora">El instante en que se calcula (con hora).</param>
        /// <param name="horaCorte">Normalmente <see cref="HORA_CORTE"/>. EN PUNTO: a esa hora ya no sale hoy.</param>
        public static DateTime ProximoDiaReparto(DayOfWeek dia, DateTime fecha, DateTime ahora, TimeSpan horaCorte, Func<DateTime, bool> esFestivo)
            => ProximoDiaReparto(dia, fecha, ahora, horaCorte, esFestivo, EXCEPCIONES_DE_LA_TABLA);

        /// <summary>
        /// Ver la sobrecarga sin excepciones. Carlos 21/12/26: la fecha pedida pasa antes por <see cref="FechaQueCuenta(DayOfWeek, DateTime, Func{DateTime, bool}, Func{DateTime, DateTime?})"/>,
        /// para que una línea guardada con la fecha de una ruta que se ha movido vaya con ese reparto.
        /// </summary>
        public static DateTime ProximoDiaReparto(DayOfWeek dia, DateTime fecha, DateTime ahora, TimeSpan horaCorte, Func<DateTime, bool> esFestivo,
            Func<DateTime, DateTime?> excepcion)
        {
            DateTime minimo = ahora.TimeOfDay < horaCorte ? ahora.Date : ahora.Date.AddDays(1);
            DateTime pedida = FechaQueCuenta(dia, fecha, esFestivo, excepcion).Date;
            DateTime desde = pedida > minimo ? pedida : minimo;
            return ProximoDiaReparto(dia, desde, esFestivo, excepcion);
        }

        /// <summary>¿<paramref name="fecha"/> es un día de reparto (su día, o al que se ha movido por festivo o por excepción)?</summary>
        public static bool EsDiaDeReparto(DayOfWeek dia, DateTime fecha, Func<DateTime, bool> esFestivo)
            => EsDiaDeReparto(dia, fecha, esFestivo, EXCEPCIONES_DE_LA_TABLA);

        public static bool EsDiaDeReparto(DayOfWeek dia, DateTime fecha, Func<DateTime, bool> esFestivo, Func<DateTime, DateTime?> excepcion)
        {
            return ProximoDiaReparto(dia, fecha, esFestivo, excepcion) == fecha.Date;
        }

        /// <summary>«hoy, martes 03/11», «mañana, martes 03/11» o «el martes 03/11».</summary>
        public static string Texto(DateTime dia, DateTime hoy)
        {
            string fecha = $"{dia.ToString("dddd", ES)} {dia:dd/MM}";
            if (dia.Date == hoy.Date)
            {
                return $"hoy, {fecha}";
            }
            if (dia.Date == hoy.Date.AddDays(1))
            {
                return $"mañana, {fecha}";
            }
            return $"el {fecha}";
        }

        /// <summary>«los martes».</summary>
        public static string NombrePlural(DayOfWeek dia)
        {
            string nombre = ES.DateTimeFormat.GetDayName(dia);
            return "los " + (nombre.EndsWith("s", StringComparison.Ordinal) ? nombre : nombre + "s");
        }

        /// <summary>«martes».</summary>
        public static string Nombre(DayOfWeek dia) => ES.DateTimeFormat.GetDayName(dia);

        private static DateTime Lunes(DateTime fecha)
        {
            DateTime dia = fecha.Date;
            return dia.AddDays(-(((int)dia.DayOfWeek + 6) % 7));
        }

        private static DateTime SiguienteLaborableDesde(DateTime dia, Func<DateTime, bool> esFestivo)
        {
            DateTime resultado = dia;
            for (int i = 0; i < MAXIMO_DIAS_SALTO && esFestivo(resultado); i++)
            {
                resultado = resultado.AddDays(1);
            }
            return resultado;
        }
    }
}
