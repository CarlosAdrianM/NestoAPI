using NestoAPI.Infraestructure.Facturas;
using System;

namespace NestoAPI.Infraestructure.Verifactu
{
    /// <summary>
    /// Suplidos en el registro de Verifactu (Carlos 22/12/26: «mañana terminas Verifactu y PDF»). Las líneas que
    /// <see cref="ReglaSuplidoFactura.Separar"/> deja en <see cref="LineasSeparadasSuplidos.SuplidosValidos"/> NO van en el desglose
    /// por tipo de IVA (no son base imponible: art. 78.Tres.3º LIVA), salvo que la factura sea SOLO de suplidos: entonces el registro
    /// lleva una única línea NO SUJETA por su total (Carlos 30/12/26; docs/claude/facturacion-contabilidad.md, «Suplidos en la factura y en
    /// el Facturae»). Pura.
    /// </summary>
    public static class ReglaSuplidosVerifactu
    {
        /// <summary>
        /// Pregunta (a): ¿el <c>importe_total</c> del registro incluye los suplidos? NO (23/12/26). Criterio de la AEAT (preguntas
        /// frecuentes de los sistemas de facturación, actualizadas a 27/11/2026): los suplidos «no son importes propios del registro de
        /// facturación»; incluirlos en «Importe total factura» es voluntario y, si se incluyen, hay que consignarlos además en el
        /// desglose como no sujetos o a tipo 0 %. Como aquí van FUERA del desglose, el total del registro es el del desglose (base +
        /// cuotas), sin suplidos: así cuadra consigo mismo. El QR sale de ese mismo importe. El PDF y el cobro siguen con el total de la
        /// factura, suplidos incluidos. Pendiente de que Verifacti o el asesor lo confirmen; si dicen lo contrario, true aquí.
        /// </summary>
        public const bool IMPORTE_TOTAL_INCLUYE_SUPLIDOS = false;

        /// <summary>
        /// Calificación AEAT (L9) de la línea de una factura SOLO de suplidos: «no sujeta» (art. 7, 14, otros). La AEAT exige al menos una
        /// línea de desglose; su API en Verifacti es base_imponible + calificacion_operacion, SIN tipo ni cuota, y el importe_total igual a
        /// esa base (OpenAPI de Verifacti, ejemplo «Operación no sujeta»; validaciones AEAT §15.4). N2 es solo para la localización (OSS).
        /// </summary>
        public const string CALIFICACION_SOLO_SUPLIDOS = "N1";

        /// <summary>El <c>importe_total</c> del registro: lo del desglose más, según la pregunta (a), los suplidos.</summary>
        public static decimal ImporteTotal(decimal totalDesglose, decimal totalSuplidos)
            => IMPORTE_TOTAL_INCLUYE_SUPLIDOS ? totalDesglose + totalSuplidos : totalDesglose;

        /// <summary>
        /// La única línea del registro de una factura SOLO de suplidos: no sujeta, por el total de los suplidos y sin cuota. Null si la
        /// factura no es solo de suplidos (el desglose de siempre, sin ellos).
        /// </summary>
        public static VerifactuDesgloseIva LineaSoloSuplidos(LineasSeparadasSuplidos separadas)
            => separadas?.SoloSuplidos == true
                ? new VerifactuDesgloseIva
                {
                    BaseImponible = Math.Round(separadas.TotalSuplidos, 2, MidpointRounding.AwayFromZero),
                    CalificacionOperacion = CALIFICACION_SOLO_SUPLIDOS
                }
                : null;
    }
}
