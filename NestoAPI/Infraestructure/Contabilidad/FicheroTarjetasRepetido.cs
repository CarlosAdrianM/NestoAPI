using NestoAPI.Models.Bancos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Contabilidad
{
    /// <summary>
    /// Fichero de tarjetas repetido (04/12/26): el control antiguo comparaba la FechaOperacion del primer movimiento
    /// (con HORA, y a veces de otro día) con FechaCaptura (fecha sin hora), así que casi nunca saltaba: el 04/12/26 se
    /// cargó tres veces el mismo fichero (FechaCaptura 03/12/26) y quedaron 24 filas en MovimientoTPV y tres asientos
    /// de comisiones iguales.
    ///
    /// LA CLAVE de «ya cargado» es (fecha de captura, sin hora) + terminal: el fichero de Caixa trae todos los terminales
    /// de los comercios (web, Paygold, Bizum y datáfonos) y un terminal no se captura dos veces el mismo día. Con la fecha
    /// sola se bloquearía un fichero legítimo de otro comercio (otros terminales) del mismo día, si el banco lo mandara
    /// aparte; con fecha + terminal el fichero repetido salta igual (todos sus terminales ya están).
    /// </summary>
    public static class ReglaFicheroTarjetasRepetido
    {
        /// <summary>Las fechas de captura (sin hora) que trae el fichero, sin repetir.</summary>
        public static List<DateTime> FechasCaptura(IEnumerable<MovimientoTPVDTO> movimientos)
        {
            return (movimientos ?? Enumerable.Empty<MovimientoTPVDTO>())
                .Select(m => m.FechaCaptura.Date)
                .Distinct()
                .OrderBy(f => f)
                .ToList();
        }

        /// <summary>
        /// Las fechas de captura del fichero que ya están cargadas para alguno de sus terminales (vacía = se puede cargar).
        /// <paramref name="yaCargados"/>: los MovimientoTPV guardados de esas fechas (solo cuentan FechaCaptura y Terminal).
        /// </summary>
        public static List<DateTime> FechasYaCargadas(IEnumerable<MovimientoTPVDTO> fichero, IEnumerable<MovimientoTPVDTO> yaCargados)
        {
            HashSet<string> cargados = new HashSet<string>(
                (yaCargados ?? Enumerable.Empty<MovimientoTPVDTO>()).Select(Clave));
            return (fichero ?? Enumerable.Empty<MovimientoTPVDTO>())
                .Where(m => cargados.Contains(Clave(m)))
                .Select(m => m.FechaCaptura.Date)
                .Distinct()
                .OrderBy(f => f)
                .ToList();
        }

        public static string Mensaje(DateTime fechaCaptura)
        {
            return $"El fichero de tarjetas del día {fechaCaptura:dd'/'MM'/'yy} ya está cargado: no se vuelve a cargar ni a contabilizar.";
        }

        private static string Clave(MovimientoTPVDTO m)
        {
            return $"{m.FechaCaptura:yyyyMMdd}|{m.Terminal?.Trim()}";
        }
    }
}
