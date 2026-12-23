using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Suplidos en la factura (Carlos 22/12/26; IGIC de importación pagado en nombre y por cuenta de un organismo de Canarias,
    /// art. 78.Tres.3º LIVA: fuera de la base imponible y sin IVA). Un suplido se marca LÍNEA A LÍNEA por su tipo de IVA:
    /// <c>LinPedidoVta.IVA</c> = «SUP» (<see cref="Constantes.Empresas.IVA_SUPLIDO"/>), sin espacios ni mayúsculas. No depende del
    /// tipo de línea ni de la cuenta: en la práctica es una línea de cuenta contable contra una cuenta puente 555 cuyo IVA en el plan
    /// de cuentas es «SUP», que la línea hereda (Scripts/Suplidos_TipoIvaSUP.sql). Pura.
    /// <para>La usan el Facturae (<see cref="Facturae.ConstructorModeloFacturae"/>), el PDF (<see cref="GestorFacturas.LeerFactura"/>)
    /// y Verifactu (<see cref="Verifactu.MapeadorFacturaVerifactu"/>), los tres por <see cref="Separar"/> (23/12/26).</para>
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

        /// <summary>
        /// EL punto que separa las líneas de una factura en las que llevan impuestos (base, IVA y recargo) y los suplidos, para el
        /// PDF, Verifactu y el Facturae (23/12/26). Sin líneas «SUP», <see cref="LineasSeparadasSuplidos.ConImpuestos"/> son todas, en el
        /// mismo orden: nada cambia (tampoco si las «SUP» están todas a cero).
        /// </summary>
        public static LineasSeparadasSuplidos Separar(IEnumerable<LinPedidoVta> lineas)
        {
            List<LinPedidoVta> todas = lineas?.Where(l => l != null).ToList() ?? new List<LinPedidoVta>();
            List<LinPedidoVta> validos = todas.Where(l => EsSuplido(l) && MotivoNoValido(l) == null).ToList();
            bool algunoConImporte = validos.Any(l => l.Base_Imponible != 0);
            return new LineasSeparadasSuplidos
            {
                Normales = todas.Where(l => !EsSuplido(l)).ToList(),
                Suplidos = todas.Where(EsSuplido).ToList(),
                // Sin ningún suplido con importe, TODAS (también una «SUP» a cero): la factura de siempre, sin tocar ni un grupo
                ConImpuestos = algunoConImporte ? todas.Except(validos).ToList() : todas,
                SuplidosValidos = algunoConImporte ? validos : new List<LinPedidoVta>()
            };
        }
    }

    /// <summary>Las líneas de una factura separadas por <see cref="ReglaSuplidoFactura.Separar"/>.</summary>
    public class LineasSeparadasSuplidos
    {
        /// <summary>Las que no son suplido (tipo de IVA distinto de «SUP»).</summary>
        public List<LinPedidoVta> Normales { get; set; }
        /// <summary>Todas las «SUP», válidas o no (el Facturae las aparta todas y da falta por las que llevan IVA).</summary>
        public List<LinPedidoVta> Suplidos { get; set; }
        /// <summary>
        /// Las que van en la base y en los impuestos del PDF y de Verifactu: las normales y, por prudencia, la «SUP» que lleva IVA
        /// o recargo (mal configurada): esa sigue como hoy, con su cuota, para no declarar ni cobrar menos impuesto del facturado.
        /// </summary>
        public List<LinPedidoVta> ConImpuestos { get; set; }
        /// <summary>Las «SUP» sin IVA ni recargo: van aparte, fuera de la base. Vacía si ninguna tiene importe.</summary>
        public List<LinPedidoVta> SuplidosValidos { get; set; }

        /// <summary>¿Hay algún suplido con importe que vaya aparte?</summary>
        public bool HaySuplidos => SuplidosValidos.Any(l => l.Base_Imponible != 0);

        /// <summary>
        /// Lo que suman los suplidos que van aparte (la base de cada línea, sin redondear: quien la suma al total redondea al final,
        /// como hacía con la línea dentro de la base al 0 %, para que el total no se mueva ni un céntimo).
        /// </summary>
        public decimal TotalSuplidos => SuplidosValidos.Sum(l => l.Base_Imponible);

        /// <summary>
        /// Factura SOLO de suplidos: hay suplidos con importe y ninguna otra línea tiene base, IVA ni recargo (las de texto no
        /// cuentan). Sin desglose de impuestos que declarar.
        /// </summary>
        public bool SoloSuplidos => HaySuplidos
            && !ConImpuestos.Any(l => l.Base_Imponible != 0 || l.ImporteIVA != 0 || l.ImporteRE != 0);
    }
}
