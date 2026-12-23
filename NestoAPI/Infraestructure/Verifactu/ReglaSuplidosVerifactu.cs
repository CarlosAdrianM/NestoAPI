using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Verifactu
{
    /// <summary>
    /// Suplidos en el registro de Verifactu (Carlos 22/12/26: «mañana terminas Verifactu y PDF»). Las líneas que
    /// <see cref="ReglaSuplidoFactura.Separar"/> deja en <see cref="LineasSeparadasSuplidos.SuplidosValidos"/> NO van en el desglose
    /// por tipo de IVA (no son base imponible: art. 78.Tres.3º LIVA). Quedan dos preguntas fiscales SIN DECIDIR, que debe contestar
    /// el asesor fiscal; mientras tanto, aquí está el valor más conservador de cada una (docs/claude/facturacion-contabilidad.md,
    /// «Suplidos en la factura y en el Facturae»). Pura.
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
        /// Pregunta (b), PENDIENTE DEL ASESOR: una factura SOLO de suplidos se queda sin desglose, y la AEAT exige al menos una línea.
        /// No se inventa ninguna: esa factura no se manda a Verifactu, se queda sin declarar con este motivo (visible en la ventana de
        /// facturas pendientes y, una vez, en el correo del job) y se manda sola en cuanto la regla cambie.
        /// </summary>
        public const string MOTIVO_SOLO_SUPLIDOS = "Factura solo de suplidos: pendiente de decidir con el asesor cómo se registra en Verifactu. No se ha enviado; no hay que hacer nada hasta que Informática lo diga.";

        /// <summary>El <c>importe_total</c> del registro: lo del desglose más, según la pregunta (a), los suplidos.</summary>
        public static decimal ImporteTotal(decimal totalDesglose, decimal totalSuplidos)
            => IMPORTE_TOTAL_INCLUYE_SUPLIDOS ? totalDesglose + totalSuplidos : totalDesglose;

        /// <summary>Por qué la factura no puede mandarse a Verifactu por sus suplidos (null si puede).</summary>
        public static string MotivoNoSeEnvia(IEnumerable<LinPedidoVta> lineas)
            => ReglaSuplidoFactura.Separar(lineas).SoloSuplidos ? MOTIVO_SOLO_SUPLIDOS : null;
    }
}
