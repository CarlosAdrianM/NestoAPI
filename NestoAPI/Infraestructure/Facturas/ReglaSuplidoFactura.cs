using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Suplidos en la factura (Carlos 22/12/26; IGIC de importación pagado en nombre y por cuenta de un organismo de Canarias,
    /// art. 78.Tres.3º LIVA: fuera de la base imponible y sin IVA). Un suplido se marca LÍNEA A LÍNEA por su tipo de IVA:
    /// <c>LinPedidoVta.IVA</c> = «SUP» (<see cref="Constantes.Empresas.IVA_SUPLIDO"/>), sin espacios ni mayúsculas. No depende del
    /// tipo de línea ni de la cuenta: en la práctica es una línea de cuenta contable contra una cuenta puente 555 cuyo IVA en el plan
    /// de cuentas es «SUP», que la línea hereda (Scripts/Suplidos_TipoIvaSUP.sql). Pura.
    /// <para>Hoy solo lo usa el Facturae (<see cref="Facturae.ConstructorModeloFacturae"/>). Verifactu y el PDF siguen tratando
    /// la línea como una más (dentro de la base, al 0 %): eso lo deciden Carlos y su asesor.</para>
    /// </summary>
    public static class ReglaSuplidoFactura
    {
        /// <summary>¿Es un suplido? Su tipo de IVA es «SUP» (comparando sin espacios y sin distinguir mayúsculas).</summary>
        public static bool EsSuplido(LinPedidoVta linea)
            => linea != null && EsTipoIvaSuplido(linea.IVA);

        /// <summary>¿El tipo de IVA de una línea es el de los suplidos?</summary>
        public static bool EsTipoIvaSuplido(string tipoIva)
            => string.Equals(tipoIva?.Trim(), Constantes.Empresas.IVA_SUPLIDO, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Por qué una línea «SUP» no puede ir como suplido (null si puede): un suplido no lleva IVA ni recargo. Si la fila de
        /// ParametrosIVA de «SUP» para el IVA del cliente no está al 0 %, la línea saldría con cuota y no sería un suplido.
        /// </summary>
        public static string MotivoNoValido(LinPedidoVta linea)
        {
            if (linea == null)
            {
                return null;
            }
            if (linea.PorcentajeIVA != 0 || linea.ImporteIVA != 0 || linea.PorcentajeRE != 0 || linea.ImporteRE != 0)
            {
                return $"La línea {linea.Nº_Orden} ({linea.Texto?.Trim()}) es un suplido (tipo de IVA {Constantes.Empresas.IVA_SUPLIDO}) pero lleva IVA del {linea.PorcentajeIVA} %"
                    + (linea.PorcentajeRE != 0 ? " y recargo de equivalencia" : string.Empty)
                    + ". Un suplido va sin IVA: revise el tipo «SUP» en los parámetros de IVA para el IVA de este cliente y rehaga la factura.";
            }
            return null;
        }
    }
}
