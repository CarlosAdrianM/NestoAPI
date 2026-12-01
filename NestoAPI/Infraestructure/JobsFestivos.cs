using NestoAPI.Models;
using NestoAPI.Models.RecursosHumanos;
using System;

namespace NestoAPI.Infraestructure
{
    /// <summary>
    /// NestoAPI#780: la puerta de los festivos de los jobs recurrentes de lunes a viernes. El cron de Hangfire solo sabe de días
    /// de la semana, así que un festivo de Algete (el 02/11/2026, p. ej.) cae como un día más: los jobs que avisan a personas o
    /// actúan sobre el almacén tienen que preguntarlo ellos. Una sola implementación para todos (DRY).
    /// </summary>
    public static class JobsFestivos
    {
        /// <summary>El calendario de la oficina y el almacén (Algete), el mismo que usan la remesa y los recordatorios.</summary>
        public static bool EsFestivoAlgete(DateTime dia) => GestorFestivos.EsFestivo(dia, Constantes.Almacenes.ALGETE);

        /// <summary>
        /// True si hoy (fecha local de <paramref name="ahora"/>) es festivo y el job no debe hacer nada: deja la traza
        /// informativa <paramref name="mensaje"/> en ELMAH con <paramref name="usuarioSistema"/>. Si no se puede saber (falla
        /// el calendario o faltan las funciones), el job sigue como siempre: antes trabajar de más que dejar algo sin hacer.
        /// </summary>
        public static bool SaltarSiFestivo(string mensaje, string usuarioSistema, Func<DateTime, bool> esFestivo, Func<DateTime> ahora,
            Action<Exception, string> trazar = null)
        {
            Action<Exception, string> traza = trazar ?? ElmahHelper.Log;
            if (esFestivo == null || ahora == null)
            {
                return false;
            }
            try
            {
                if (!esFestivo(ahora().Date))
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                traza(new Exception($"[Festivos #780] No se ha podido comprobar si hoy es festivo y el job sigue como en un laborable ({ex.Message}). En festivo habría sido: {mensaje}", ex), usuarioSistema);
                return false;
            }
            traza(new Exception(mensaje), usuarioSistema);
            return true;
        }

        /// <summary>
        /// True si desde <paramref name="desde"/> ha pasado más de un día laborable (sin sábados, domingos ni festivos): ya es (o ha
        /// pasado) la misma hora del siguiente día laborable. Miércoles a las 8:38 → desde el jueves a las 8:38; viernes a las 12:00 →
        /// desde el lunes a las 12:00. La usan el recordatorio de consultas de reembolso (#734) y el de autorizaciones de pedidos
        /// (Nesto#657). Si el calendario falla, el día cuenta como laborable (antes avisar un día antes que no avisar).
        /// </summary>
        public static bool MasDeUnDiaLaborable(DateTime desde, DateTime ahora, Func<DateTime, bool> esFestivo)
        {
            DateTime dia = desde.Date.AddDays(1);
            for (int i = 0; i < 30 && !EsLaborable(dia, esFestivo); i++)
            {
                dia = dia.AddDays(1);
            }
            return ahora >= dia + desde.TimeOfDay;
        }

        /// <summary>De lunes a viernes y no festivo; si el calendario falla, laborable.</summary>
        public static bool EsLaborable(DateTime dia, Func<DateTime, bool> esFestivo)
        {
            if (dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday)
            {
                return false;
            }
            try
            {
                return esFestivo == null || !esFestivo(dia.Date);
            }
            catch
            {
                return true;
            }
        }
    }
}
