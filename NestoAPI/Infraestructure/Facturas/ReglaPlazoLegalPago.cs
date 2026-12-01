using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>Un albarán que va en la factura, con la fecha en que se entregó (la del albarán).</summary>
    public class AlbaranEntregado
    {
        public int? Albaran { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>
    /// Plazo legal de pago de una factura (Ley 3/2004, art. 4; Carlos 01/12/26): lo que calcula <see cref="ReglaPlazoLegalPago"/>.
    /// </summary>
    public class PlazoLegalPago
    {
        /// <summary>false = sin albaranes con fecha o sin vencimientos calculables: no se comprueba (no bloquea).</summary>
        public bool Calculable { get; set; }
        /// <summary>true = el último vencimiento cae a más de <see cref="DiasMaximos"/> días naturales de la entrega más antigua.</summary>
        public bool Supera { get; set; }
        public int DiasMaximos { get; set; } = ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES;
        /// <summary>El albarán más antiguo de la factura (o null si no se sabe el número).</summary>
        public int? AlbaranMasAntiguo { get; set; }
        public DateTime? FechaEntregaMasAntigua { get; set; }
        public DateTime? UltimoVencimiento { get; set; }
        /// <summary>Días naturales entre la entrega más antigua y el último vencimiento (0 si no es calculable).</summary>
        public int Dias { get; set; }
        /// <summary>Dias − 60 si supera; 0 si no.</summary>
        public int DiasDeExceso { get; set; }
        /// <summary>Todos los vencimientos previstos, en orden.</summary>
        public IList<DateTime> Vencimientos { get; set; } = new List<DateTime>();
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        /// <summary>Texto para el usuario (de usted).</summary>
        public string Texto { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26 (Ley 3/2004 de morosidad, art. 4): el plazo de pago no puede pasar de 60 días naturales desde la entrega de
    /// la mercancía, ni por acuerdo. El fin de mes agrupa albaranes de todo el mes y admite cualquier plazo de pago pactado, así que
    /// una factura puede vencer a más de 60 días de la entrega: se permite, pero el usuario lo tiene que aceptar y Administración lo
    /// tiene que saber.
    /// CRITERIO (prudente): desde el albarán MÁS ANTIGUO de la factura hasta el ÚLTIMO vencimiento. La ley, para facturas agrupadas en
    /// periodos de hasta 15 días, cuenta desde la mitad del periodo, pero el fin de mes agrupa un mes entero.
    /// Contado (CONTADO, CR, PRE) y vencimientos que no pasan de la fecha de la factura no superan nunca. Sin albaranes con fecha o sin
    /// vencimientos: no calculable (no bloquea). Pura.
    /// </summary>
    public static class ReglaPlazoLegalPago
    {
        public const int DIAS_MAXIMOS_LEGALES = 60;
        public const string CODIGO_SIN_ACEPTAR = "PLAZO_LEGAL_SIN_ACEPTAR";

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        public static bool EsContado(string plazosPago)
        {
            string p = (plazosPago ?? string.Empty).Trim();
            return string.Equals(p, Constantes.PlazosPago.CONTADO, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, Constantes.PlazosPago.CONTADO_RIGUROSO, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, Constantes.PlazosPago.PREPAGO, StringComparison.OrdinalIgnoreCase);
        }

        /// <param name="cliente">Para el texto: «cliente/contacto».</param>
        /// <param name="albaranes">Los albaranes que van en la factura (las líneas que entran).</param>
        /// <param name="vencimientos">Los vencimientos previstos (null o vacío = no calculables).</param>
        /// <param name="fechaFactura">La fecha de la factura: un vencimiento que no pasa de ella no supera.</param>
        public static PlazoLegalPago Evaluar(string cliente, string contacto, IEnumerable<AlbaranEntregado> albaranes,
            IEnumerable<DateTime> vencimientos, DateTime fechaFactura, string plazosPago = null, string formaPago = null)
        {
            string quien = $"{(cliente ?? string.Empty).Trim()}/{(contacto ?? string.Empty).Trim()}";
            var resultado = new PlazoLegalPago
            {
                PlazosPago = plazosPago?.Trim(),
                FormaPago = formaPago?.Trim(),
                Vencimientos = (vencimientos ?? Enumerable.Empty<DateTime>()).Select(v => v.Date).OrderBy(v => v).ToList()
            };

            AlbaranEntregado masAntiguo = (albaranes ?? Enumerable.Empty<AlbaranEntregado>())
                .Where(a => a != null)
                .OrderBy(a => a.Fecha.Date)
                .ThenBy(a => a.Albaran ?? int.MaxValue)
                .FirstOrDefault();
            if (masAntiguo != null)
            {
                resultado.AlbaranMasAntiguo = masAntiguo.Albaran;
                resultado.FechaEntregaMasAntigua = masAntiguo.Fecha.Date;
            }
            if (resultado.Vencimientos.Any())
            {
                resultado.UltimoVencimiento = resultado.Vencimientos.Last();
            }

            if (EsContado(plazosPago))
            {
                resultado.Calculable = true;
                resultado.Dias = DiasEntre(resultado.FechaEntregaMasAntigua, resultado.UltimoVencimiento);
                resultado.Texto = $"El cliente {quien} paga al contado ({resultado.PlazosPago}): no aplica el máximo legal de {DIAS_MAXIMOS_LEGALES} días.";
                return resultado;
            }
            if (masAntiguo == null || !resultado.UltimoVencimiento.HasValue)
            {
                resultado.Calculable = false;
                resultado.Texto = masAntiguo == null
                    ? $"No se ha podido calcular el plazo legal de pago del cliente {quien}: no hay albaranes con fecha. No se comprueba."
                    : $"No se ha podido calcular el plazo legal de pago del cliente {quien}: no se pueden calcular sus vencimientos (plazos de pago «{resultado.PlazosPago}»). No se comprueba.";
                return resultado;
            }

            resultado.Calculable = true;
            resultado.Dias = DiasEntre(resultado.FechaEntregaMasAntigua, resultado.UltimoVencimiento);
            bool vencenConLaFactura = resultado.UltimoVencimiento.Value <= fechaFactura.Date;
            resultado.Supera = !vencenConLaFactura && resultado.Dias > DIAS_MAXIMOS_LEGALES;
            resultado.DiasDeExceso = resultado.Supera ? resultado.Dias - DIAS_MAXIMOS_LEGALES : 0;

            string detalle = $"({DescribirAlbaran(resultado)} del {Fecha(resultado.FechaEntregaMasAntigua.Value)}, último vencimiento {Fecha(resultado.UltimoVencimiento.Value)})";
            resultado.Texto = resultado.Supera
                ? $"El cliente {quien} pagaría a {resultado.Dias} días de la entrega más antigua {detalle}: supera en {resultado.DiasDeExceso} {Dias(resultado.DiasDeExceso)} el máximo legal de {DIAS_MAXIMOS_LEGALES} días desde la entrega (Ley 3/2004)."
                : vencenConLaFactura
                    ? $"El cliente {quien} paga con la factura {detalle}: dentro del máximo legal de {DIAS_MAXIMOS_LEGALES} días desde la entrega."
                    : $"El cliente {quien} pagaría a {resultado.Dias} {Dias(resultado.Dias)} de la entrega más antigua {detalle}: dentro del máximo legal de {DIAS_MAXIMOS_LEGALES} días desde la entrega.";
            return resultado;
        }

        /// <summary>
        /// Carlos 01/12/26: el 409 PLAZO_LEGAL_SIN_ACEPTAR de un pedido suelto o de «Facturar lo servido» (PlazoLegalAceptado = false y
        /// por encima): el sobre de GlobalExceptionFilter con el bloque en <c>error.details.PlazoLegal</c>. Warning (no es un error).
        /// </summary>
        public static Exceptions.FacturacionException SinAceptar(PlazoLegalPago plazoLegal, string empresa, int pedido, string usuario)
        {
            return new Exceptions.FacturacionException(
                    $"{plazoLegal?.Texto} No se ha facturado: para facturarlo igualmente, acéptelo y vuelva a facturar.".TrimStart(),
                    CODIGO_SIN_ACEPTAR, empresa: empresa, pedido: pedido, usuario: usuario)
                .WithData("PlazoLegal", plazoLegal)
                .WithStatusCode(System.Net.HttpStatusCode.Conflict)
                .AsWarning();
        }

        private static string DescribirAlbaran(PlazoLegalPago p) => p.AlbaranMasAntiguo.HasValue ? $"albarán {p.AlbaranMasAntiguo}" : "albarán";

        private static int DiasEntre(DateTime? desde, DateTime? hasta)
            => desde.HasValue && hasta.HasValue ? (int)(hasta.Value.Date - desde.Value.Date).TotalDays : 0;

        private static string Dias(int n) => n == 1 || n == -1 ? "día" : "días";

        internal static string Fecha(DateTime fecha) => fecha.ToString("dd/MM/yyyy", ES);
    }

    /// <summary>Lo que hace falta de unos plazos de pago (tabla PlazosPago) para calcular los vencimientos.</summary>
    public class DatosPlazosPago
    {
        public string Numero { get; set; }
        public int NumeroPlazos { get; set; }
        public int DiasPrimerPlazo { get; set; }
        public int MesesPrimerPlazo { get; set; }
        public int DiasEntrePlazos { get; set; }
        public int MesesEntrePlazos { get; set; }
        public bool Senal { get; set; }

        public static DatosPlazosPago De(PlazoPago p) => p == null ? null : new DatosPlazosPago
        {
            Numero = p.Número?.Trim(),
            NumeroPlazos = p.Nº_Plazos,
            DiasPrimerPlazo = p.DíasPrimerPlazo,
            MesesPrimerPlazo = p.MesesPrimerPlazo,
            DiasEntrePlazos = p.DíasEntrePlazos,
            MesesEntrePlazos = p.MesesEntrePlazos,
            Senal = p.Señal
        };
    }

    /// <summary>Un efecto puesto a mano en el pedido (EfectosPedidoVenta).</summary>
    public class EfectoPrevisto
    {
        public DateTime Vencimiento { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26: los vencimientos que tendría la factura de un pedido, SIN crearla. Es una reimplementación en C# de lo que hace
    /// prdCrearFacturaVta (no hay un equivalente fiable en C#: los vencimientos los genera el procedimiento). Contrastada el 01/12/26
    /// con las definiciones REALES de prdCrearFacturaVta, prdCalcularFechaPrimerVto y prdAjustarDíasPagoCliente:
    /// (1) si el pedido tiene efectos a mano (EfectosPedidoVenta) que suman el total de la factura, sus fechas;
    /// (2) si no, el primer vencimiento: con FijarPrimerVto, o en las empresas 2, 5 y 6, el «Primer vencimiento» del pedido; si no,
    /// prdCalcularFechaPrimerVto con la fecha de la factura (hoy): PRIMERO los meses y DESPUÉS los días del primer plazo, ajustado a
    /// los días de pago del contacto de cobro de la FICHA (Clientes.ContactoCobro); con «señal», la propia fecha SIN sumar ni ajustar.
    /// Un primer vencimiento anterior a la fecha de la factura pasa a ser la fecha de la factura. El primer efecto lleva ese
    /// vencimiento tal cual (sin volver a ajustarlo); los siguientes suman MesesEntrePlazos y después DíasEntrePlazos al anterior SIN
    /// ajustar (con «señal», el segundo no suma nada) y se ajustan a los días de pago del contacto de cobro del PEDIDO. Pura.
    /// </summary>
    public static class CalculadoraVencimientosPrevistos
    {
        private static readonly string[] EMPRESAS_SIN_RECALCULO = { "2", "5", "6" };

        /// <param name="diasPago">Días de pago del contacto de cobro del pedido (CabPedidoVta.ContactoCobro, o su contacto).</param>
        /// <param name="diasPagoPrimerVencimiento">Días de pago con los que prdCalcularFechaPrimerVto ajusta el primero: los del
        /// contacto de cobro de la ficha (Clientes.ContactoCobro del cliente y contacto del pedido). Null = los de <paramref name="diasPago"/>.</param>
        /// <returns>Los vencimientos, o una lista vacía si no se pueden calcular (sin plazos de pago o sin primer vencimiento).</returns>
        public static List<DateTime> Calcular(string empresa, DateTime fechaFactura, DatosPlazosPago plazos, bool fijarPrimerVto,
            DateTime? primerVencimientoPedido, IEnumerable<int> diasPago, decimal total = 0, IEnumerable<EfectoPrevisto> efectosAMano = null,
            IEnumerable<int> diasPagoPrimerVencimiento = null)
        {
            List<EfectoPrevisto> efectos = (efectosAMano ?? Enumerable.Empty<EfectoPrevisto>()).Where(e => e != null).ToList();
            if (efectos.Any() && efectos.Sum(e => e.Importe) == total)
            {
                return efectos.Select(e => e.Vencimiento.Date).OrderBy(v => v).ToList();
            }
            if (plazos == null || plazos.NumeroPlazos < 1)
            {
                return new List<DateTime>();
            }
            List<int> dias = (diasPago ?? Enumerable.Empty<int>()).ToList();
            DateTime fecha = fechaFactura.Date;

            DateTime primero;
            bool recalcular = !fijarPrimerVto && !EMPRESAS_SIN_RECALCULO.Contains((empresa ?? string.Empty).Trim());
            if (recalcular)
            {
                primero = PrimerVencimiento(fecha, plazos, diasPagoPrimerVencimiento ?? dias);
            }
            else if (primerVencimientoPedido.HasValue)
            {
                primero = primerVencimientoPedido.Value.Date;
            }
            else
            {
                return new List<DateTime>();
            }
            // prdCrearFacturaVta: «if @PrimerVto < @Fecha set @PrimerVto = @Fecha».
            if (primero < fecha)
            {
                primero = fecha;
            }

            var vencimientos = new List<DateTime> { primero };
            DateTime fechaEfecto = primero;
            for (int i = 1; i < plazos.NumeroPlazos; i++)
            {
                if (!(i == 1 && plazos.Senal))
                {
                    fechaEfecto = fechaEfecto.AddMonths(plazos.MesesEntrePlazos).AddDays(plazos.DiasEntrePlazos);
                }
                vencimientos.Add(AjustarDiasPago(fechaEfecto, dias));
            }
            return vencimientos;
        }

        /// <summary>
        /// prdCalcularFechaPrimerVto: fecha + MesesPrimerPlazo y DESPUÉS + DíasPrimerPlazo («para que no se nos fastidie el 28 de
        /// febrero»), ajustado a los días de pago. Con «señal» (una entrada) el primer vencimiento es la propia fecha: ni suma ni ajusta.
        /// </summary>
        public static DateTime PrimerVencimiento(DateTime fecha, DatosPlazosPago plazos, IEnumerable<int> diasPago)
        {
            if (plazos == null)
            {
                return fecha.Date;
            }
            if (plazos.Senal)
            {
                return fecha.Date;
            }
            return AjustarDiasPago(fecha.Date.AddMonths(plazos.MesesPrimerPlazo).AddDays(plazos.DiasPrimerPlazo), diasPago);
        }

        /// <summary>
        /// prdAjustarDíasPagoCliente, paso a paso (contrastado con su definición real el 01/12/26). Con los días de pago ordenados:
        /// <list type="bullet">
        /// <item>Si el primer día de pago es mayor que los días del mes de la fecha (30 en febrero), se toma el último día del mes;
        /// SOLO el primero (los demás no se recortan).</item>
        /// <item>Se busca el intervalo (día de pago anterior, día de pago] en el que cae el día de la fecha y se avanza día a día hasta
        /// el día de pago SIN salir del mes. Si el día de pago no existe en ese mes (31 en noviembre, siendo el segundo o posterior),
        /// se llega al día 1 del mes siguiente y la fecha no queda ajustada.</item>
        /// <item>Si no ha quedado ajustada (cae después del último día de pago, o pasó al mes siguiente), se avanza día a día hasta el
        /// PRIMER día de pago, sin recortar: con el 30 como primer día y la fecha en enero después del 30, se salta febrero y cae el
        /// 30 de marzo.</item>
        /// </list>
        /// Sin días de pago, la misma fecha. Los días fuera de 1..31 se ignoran (el procedimiento se quedaría dando vueltas).
        /// </summary>
        public static DateTime AjustarDiasPago(DateTime fecha, IEnumerable<int> diasPago)
        {
            List<int> dias = (diasPago ?? Enumerable.Empty<int>()).Where(d => d >= 1 && d <= 31).Distinct().OrderBy(d => d).ToList();
            DateTime resultado = fecha.Date;
            if (!dias.Any())
            {
                return resultado;
            }
            int mes = resultado.Month;
            int diasDelMes = DateTime.DaysInMonth(resultado.Year, resultado.Month);
            bool ajustado = false;
            int diaAnterior = 0;
            for (int k = 0; k < dias.Count && !ajustado; k++)
            {
                int numero = dias[k];
                if (k == 0 && diasDelMes < numero)
                {
                    numero = diasDelMes;
                }
                if (resultado.Day > diaAnterior && resultado.Day <= numero)
                {
                    while (resultado.Day != numero && resultado.Month == mes)
                    {
                        resultado = resultado.AddDays(1);
                    }
                }
                if (resultado.Day == numero)
                {
                    ajustado = true;
                }
                diaAnterior = numero;
            }
            if (!ajustado)
            {
                while (resultado.Day != dias[0])
                {
                    resultado = resultado.AddDays(1);
                }
            }
            return resultado;
        }
    }
}
