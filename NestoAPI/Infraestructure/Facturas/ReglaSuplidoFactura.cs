using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Suplidos en la factura (Carlos 22/12/26; IGIC de importación pagado en nombre y por cuenta de un organismo de Canarias,
    /// art. 78.Tres.3º LIVA: fuera de la base imponible y sin IVA). Un suplido es una línea de CUENTA CONTABLE (TipoLinea 2)
    /// contra la cuenta puente de suplidos, configurada en ParametrosUsuario «(defecto)» de la empresa 1 con la clave
    /// <see cref="CLAVE_CUENTA_SUPLIDOS"/>. Sin fila o vacía = no hay suplidos y todo sigue como siempre. Pura.
    /// <para>Hoy solo lo usa el Facturae (<see cref="Facturae.ConstructorModeloFacturae"/>). Verifactu y el PDF siguen tratando
    /// la línea como una más (dentro de la base, al tipo que le salga): eso lo deciden Carlos y su asesor.</para>
    /// </summary>
    public static class ReglaSuplidoFactura
    {
        /// <summary>ParametrosUsuario (empresa 1, usuario «(defecto)»): la cuenta contable puente de los suplidos.</summary>
        public const string CLAVE_CUENTA_SUPLIDOS = "Facturacion.CuentaSuplidos";

        /// <summary>La cuenta configurada sin espacios, o null si no hay ninguna (= no hay suplidos).</summary>
        public static string Normalizar(string cuentaSuplidos)
        {
            string limpia = cuentaSuplidos?.Trim();
            return string.IsNullOrEmpty(limpia) ? null : limpia;
        }

        /// <summary>¿Es un suplido? Línea de cuenta contable cuya cuenta (LinPedidoVta.Producto) es la configurada, comparando sin espacios.</summary>
        public static bool EsSuplido(LinPedidoVta linea, string cuentaSuplidos)
        {
            string cuenta = Normalizar(cuentaSuplidos);
            return cuenta != null && linea != null
                && linea.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE
                && string.Equals(linea.Producto?.Trim(), cuenta, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Por qué una línea de suplido no puede ir como suplido (null si puede): un suplido no lleva IVA ni recargo. Con un
        /// cliente «EX» la línea sale al 0 %; con otro IVA saldría con cuota y no sería un suplido.
        /// </summary>
        public static string MotivoNoValido(LinPedidoVta linea)
        {
            if (linea == null)
            {
                return null;
            }
            if (linea.PorcentajeIVA != 0 || linea.ImporteIVA != 0 || linea.PorcentajeRE != 0 || linea.ImporteRE != 0)
            {
                return $"La línea {linea.Nº_Orden} ({linea.Texto?.Trim()}) es un suplido (cuenta {linea.Producto?.Trim()}) pero lleva IVA del {linea.PorcentajeIVA} %"
                    + (linea.PorcentajeRE != 0 ? " y recargo de equivalencia" : string.Empty)
                    + ". Un suplido va sin IVA: revise el IVA de la línea (o de la cuenta) y rehaga la factura.";
            }
            return null;
        }
    }
}
