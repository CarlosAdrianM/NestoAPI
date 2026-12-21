using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Models.Picking
{
    /// <summary>
    /// Novedades 1302 (Carlos, 17/11/26): un pago es de UN documento. Cada apunte de saldo a favor (ImportePdte &lt; 0) se mira
    /// por su concepto (y su nº de documento): si nombra un pedido o una factura DEL MISMO CLIENTE, ese saldo queda reservado a
    /// él. Reservado a un pedido = solo cuenta para ese pedido (aunque no salga o ya esté facturado); reservado a una factura =
    /// no cubre ningún pedido. Lo que no nombra nada del cliente (fechas, importes, pedidos de otro cliente) es saldo libre.
    /// Puro: los pedidos y facturas del cliente los lee el rellenador.
    /// </summary>
    public static class ClasificadorSaldoAFavor
    {
        private static readonly Regex DIGITOS = new Regex(@"\d+", RegexOptions.Compiled);
        private static readonly Regex REFERENCIAS = new Regex(@"[A-Za-z0-9]+", RegexOptions.Compiled);

        /// <summary>Los números del texto, en orden («S/Pago a cuenta a Paloma Pedido 930831» → 930831). Los de más de 9 cifras, fuera.</summary>
        public static List<int> Numeros(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return new List<int>();
            }
            return DIGITOS.Matches(texto).Cast<Match>()
                .Where(m => m.Value.Length <= 9)
                .Select(m => int.Parse(m.Value))
                .ToList();
        }

        /// <summary>Las palabras con alguna cifra, en mayúsculas y en orden («Factura NV2617724» → NV2617724): candidatas a factura.</summary>
        public static List<string> Referencias(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return new List<string>();
            }
            return REFERENCIAS.Matches(texto).Cast<Match>()
                .Select(m => m.Value.ToUpperInvariant())
                .Where(r => r.Any(char.IsDigit))
                .ToList();
        }

        internal static IEnumerable<ExtractoClienteDTO> SaldosAFavor(IEnumerable<ExtractoClienteDTO> extractos)
            => (extractos ?? Enumerable.Empty<ExtractoClienteDTO>()).Where(e => e != null && e.importePendiente < 0);

        /// <summary>Los números que podrían ser pedidos (de concepto y documento de los saldos a favor), para una sola consulta.</summary>
        public static HashSet<int> PedidosCandidatos(IEnumerable<ExtractoClienteDTO> extractos)
        {
            return new HashSet<int>(SaldosAFavor(extractos).SelectMany(e => Numeros(e.concepto).Concat(Numeros(e.documento))));
        }

        /// <summary>Las referencias que podrían ser facturas (solo del concepto), para una sola consulta.</summary>
        public static HashSet<string> FacturasCandidatas(IEnumerable<ExtractoClienteDTO> extractos)
        {
            return new HashSet<string>(SaldosAFavor(extractos).SelectMany(e => Referencias(e.concepto)));
        }

        /// <summary>
        /// Sin totales de los pedidos: cada pedido nombrado se queda el saldo entero, sin tope (como antes de la novedad 1658).
        /// Solo para tests y llamadas que no conocen los totales; el picking usa la sobrecarga con <c>totalesPorPedido</c>.
        /// </summary>
        public static void Clasificar(IEnumerable<ExtractoClienteDTO> extractos, ICollection<int> pedidosDelCliente, ICollection<string> facturasDelCliente)
            => Clasificar(extractos, (pedidosDelCliente ?? new List<int>()).Distinct().ToDictionary(p => p, p => decimal.MaxValue), facturasDelCliente);

        /// <summary>
        /// Marca <see cref="ExtractoClienteDTO.PedidoReservado"/> o <see cref="ExtractoClienteDTO.FacturaReservada"/> en cada saldo
        /// a favor. Orden: el primer pedido del cliente que nombra el concepto; si no, el del nº de documento; si no, la primera
        /// factura del cliente que nombra el concepto. El nº de documento no se mira como factura: el de un abono es el propio
        /// abono, no el documento al que se paga.
        ///
        /// <para>Novedad 1658 (Carlos 11/12/26): a un pedido se le reserva COMO MUCHO el total de sus líneas
        /// (<paramref name="totalesPorPedido"/>: pedido del cliente → suma de Total de LinPedidoVta, con IVA). Si varios saldos lo
        /// nombran, el tope es para la suma de todos y se reparte por nº de orden del extracto (<see cref="ExtractoClienteDTO.id"/>);
        /// lo que sobra de cada apunte es saldo LIBRE. Un pedido sin líneas reserva 0: su pago es todo libre (caso 932837 / 931624).
        /// Con solo los totales no se sabe lo que le falta (novedad 1676): el tope es el total de las líneas. El picking usa la
        /// sobrecarga con <see cref="CoberturaPedidoNombrado"/>, que reserva solo lo que le falta por cubrir.</para>
        /// </summary>
        public static void Clasificar(IEnumerable<ExtractoClienteDTO> extractos, IDictionary<int, decimal> totalesPorPedido, ICollection<string> facturasDelCliente,
            IEnumerable<CobroReservadoSaldo> cobrosReservados = null)
            => Clasificar(extractos, (totalesPorPedido ?? new Dictionary<int, decimal>())
                    .Select(t => new CoberturaPedidoNombrado { Pedido = t.Key, TotalLineas = t.Value }),
                facturasDelCliente, cobrosReservados);

        /// <summary>
        /// Novedad 1676 (Carlos 14/12/26): a un pedido se le reserva como mucho lo que AÚN LE FALTA POR CUBRIR
        /// (<see cref="FaltaPorCubrir"/>): lo que tiene sin facturar menos sus prepagos sin facturar, más lo pendiente de cobro de
        /// sus facturas (los apuntes de deuda de <paramref name="extractos"/> cuyo documento es una de ellas). Facturado y cobrado
        /// entero = 0: el saldo que lo nombra es todo LIBRE (caso 931083 / 933066 del 4312). Sin líneas = 0 (caso 932837 / 931624).
        /// Si lo que le falta no se sabe (<see cref="CoberturaPedidoNombrado.Conocida"/> false: lectura que falló), el tope es el
        /// total de sus líneas, como en la novedad 1658, y la traza lo dice. El reparto entre varios saldos que lo nombran no cambia.
        /// </summary>
        public static void Clasificar(IEnumerable<ExtractoClienteDTO> extractos, IEnumerable<CoberturaPedidoNombrado> coberturas, ICollection<string> facturasDelCliente,
            IEnumerable<CobroReservadoSaldo> cobrosReservados = null)
        {
            List<ExtractoClienteDTO> todos = (extractos ?? Enumerable.Empty<ExtractoClienteDTO>()).Where(e => e != null).ToList();
            List<CobroReservadoSaldo> reservados = (cobrosReservados ?? Enumerable.Empty<CobroReservadoSaldo>()).Where(r => r != null).ToList();
            Dictionary<int, CoberturaPedidoNombrado> porPedido = (coberturas ?? Enumerable.Empty<CoberturaPedidoNombrado>())
                .Where(c => c != null).GroupBy(c => c.Pedido).ToDictionary(g => g.Key, g => g.First());
            var totales = porPedido;
            var facturas = new HashSet<string>((facturasDelCliente ?? new List<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().ToUpperInvariant()));
            List<ExtractoClienteDTO> saldos = SaldosAFavor(todos).ToList();
            foreach (ExtractoClienteDTO extracto in saldos)
            {
                extracto.PedidoReservado = null;
                extracto.FacturaReservada = null;
                extracto.ImporteReservado = 0;
                extracto.TotalPedidoReservado = null;
                extracto.FaltaPorCubrirPedidoReservado = null;
                extracto.TopePedidoReservado = null;
                extracto.FacturasPedidoReservado = null;
                extracto.reservadoA = null;
                // Pago de un efecto liquidado (Carlos 11/12/26): el cobro reservado a un efecto es entero de ese efecto (como una factura):
                // ni cubre pedidos ni es libre. Liberado ya no viene aquí: vuelve a ser libre.
                CobroReservadoSaldo reservado = reservados.FirstOrDefault(r => r.EsEste(extracto));
                if (reservado != null)
                {
                    extracto.FacturaReservada = reservado.Referencia;
                    extracto.reservadoA = reservado.Referencia;
                    continue;
                }
                int? pedido = Numeros(extracto.concepto).Concat(Numeros(extracto.documento))
                    .Where(totales.ContainsKey).Select(n => (int?)n).FirstOrDefault();
                if (pedido.HasValue)
                {
                    extracto.PedidoReservado = pedido;
                    continue;
                }
                // Un abono o rectificativa suele nombrarse a sí mismo («Efecto 1/1 factura RV2600154»): su propio documento no
                // lo reserva (sería reservarlo a sí mismo y dejaría de cubrir pedidos, como hacía antes).
                string propio = extracto.documento?.Trim().ToUpperInvariant();
                extracto.FacturaReservada = Referencias(extracto.concepto).FirstOrDefault(f => facturas.Contains(f) && f != propio);
            }

            // Novedad 1658: el tope de cada pedido, repartido por nº de orden entre los apuntes que lo nombran.
            // Novedad 1676: el tope es lo que le falta por cubrir (o el total de sus líneas si eso no se sabe).
            foreach (IGrouping<int, ExtractoClienteDTO> grupo in saldos.Where(e => e.PedidoReservado.HasValue).GroupBy(e => e.PedidoReservado.Value))
            {
                CoberturaPedidoNombrado cobertura = totales[grupo.Key];
                decimal? falta = FaltaPorCubrir(cobertura, todos);
                decimal tope = falta ?? cobertura.TotalLineas;
                decimal quedaPorReservar = Math.Max(0, tope);
                string textoTope = TextoTope(cobertura, todos);
                foreach (ExtractoClienteDTO extracto in grupo.OrderBy(e => e.id))
                {
                    decimal importe = -extracto.importePendiente;
                    extracto.ImporteReservado = Math.Min(importe, quedaPorReservar);
                    extracto.TotalPedidoReservado = cobertura.TotalLineas == decimal.MaxValue ? (decimal?)null : cobertura.TotalLineas;
                    extracto.FaltaPorCubrirPedidoReservado = falta;
                    extracto.TopePedidoReservado = textoTope;
                    // Novedad 1747: para compensar la deuda vencida de sus facturas con lo reservado (ReglaDeudaFacturasPedidoNombrado)
                    extracto.FacturasPedidoReservado = cobertura.Facturas?.ToList();
                    quedaPorReservar -= extracto.ImporteReservado;
                }
            }
        }

        /// <summary>
        /// Novedad 1676: lo pendiente de cobro de las facturas del pedido: la suma de los apuntes de deuda (ImportePdte &gt; 0) de
        /// <paramref name="extractos"/> cuyo nº de documento es una de <see cref="CoberturaPedidoNombrado.Facturas"/>. Una factura
        /// de varios pedidos cuenta entera en cada uno (se reserva de más, nunca de menos).
        /// </summary>
        public static decimal PendienteFacturas(CoberturaPedidoNombrado cobertura, IEnumerable<ExtractoClienteDTO> extractos)
        {
            if (cobertura?.Facturas == null || cobertura.Facturas.Count == 0)
            {
                return 0;
            }
            var facturas = new HashSet<string>(cobertura.Facturas.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().ToUpperInvariant()));
            return (extractos ?? Enumerable.Empty<ExtractoClienteDTO>())
                .Where(e => e != null && e.importePendiente > 0 && !string.IsNullOrWhiteSpace(e.documento)
                    && facturas.Contains(e.documento.Trim().ToUpperInvariant()))
                .Sum(e => e.importePendiente);
        }

        /// <summary>
        /// Novedad 1676 (Carlos 14/12/26): lo que al pedido AÚN le falta por cubrir = max(0, sin facturar − sus prepagos sin
        /// facturar) + lo pendiente de cobro de sus facturas. Los prepagos solo se descuentan de lo sin facturar: al facturar se
        /// quedan en la factura, así que nunca pagan una factura ya hecha. Null si no se sabe (lectura que falló): el llamador
        /// usa entonces el total de las líneas.
        /// </summary>
        public static decimal? FaltaPorCubrir(CoberturaPedidoNombrado cobertura, IEnumerable<ExtractoClienteDTO> extractos)
        {
            if (cobertura == null || !cobertura.Conocida)
            {
                return null;
            }
            return Math.Max(0, cobertura.SinFacturar.Value - cobertura.PrepagosSinFacturar) + PendienteFacturas(cobertura, extractos);
        }

        /// <summary>Para la traza: de dónde sale el tope («le falta por cubrir F: …; sus líneas suman T» o el total si no se sabe).</summary>
        internal static string TextoTope(CoberturaPedidoNombrado cobertura, IEnumerable<ExtractoClienteDTO> extractos)
        {
            if (cobertura == null || cobertura.TotalLineas == decimal.MaxValue)
            {
                return null;
            }
            decimal? falta = FaltaPorCubrir(cobertura, extractos);
            if (!falta.HasValue)
            {
                // Facturas null = la lectura falló (Coberturas); sin más datos (solo totales) es el texto de la novedad 1658.
                return $"sus líneas suman {cobertura.TotalLineas:0.00}"
                    + (cobertura.Facturas == null ? "; no se pudo leer lo que le falta por cubrir, se reserva hasta el total" : string.Empty);
            }
            return $"le falta por cubrir {falta.Value:0.00}: sin facturar {cobertura.SinFacturar.Value:0.00}, prepagos {cobertura.PrepagosSinFacturar:0.00}, "
                + $"facturas pendientes de cobro {PendienteFacturas(cobertura, extractos):0.00}; sus líneas suman {cobertura.TotalLineas:0.00}";
        }

        /// <summary>
        /// Novedad 1676: las coberturas de los pedidos nombrados, de las filas de UNA consulta (una por cabecera: la 1 y la espejo
        /// se suman) y de sus facturas (<paramref name="facturasPorPedido"/>, otra lectura corta; null = no se pudo leer: los
        /// pedidos con líneas facturadas quedan sin saber lo que les falta y reservan hasta el total, como antes).
        /// </summary>
        public static List<CoberturaPedidoNombrado> Coberturas(IEnumerable<FilaCoberturaPedido> filas, IEnumerable<KeyValuePair<int, string>> facturasPorPedido)
        {
            List<KeyValuePair<int, string>> facturas = facturasPorPedido?.ToList();
            return (filas ?? Enumerable.Empty<FilaCoberturaPedido>())
                .Where(f => f != null)
                .GroupBy(f => f.Pedido)
                .Select(g =>
                {
                    bool conFacturadas = g.Any(f => f.TieneLineasFacturadas);
                    bool seSabe = !conFacturadas || facturas != null;
                    return new CoberturaPedidoNombrado
                    {
                        Pedido = g.Key,
                        TotalLineas = g.Sum(f => f.TotalLineas),
                        SinFacturar = seSabe ? g.Sum(f => f.SinFacturar) : (decimal?)null,
                        PrepagosSinFacturar = g.Sum(f => f.PrepagosSinFacturar),
                        Facturas = !seSabe ? null
                            : (facturas ?? new List<KeyValuePair<int, string>>()).Where(f => f.Key == g.Key && !string.IsNullOrWhiteSpace(f.Value))
                                .Select(f => f.Value.Trim()).Distinct().ToList()
                    };
                })
                .ToList();
        }

        /// <summary>
        /// Novedad 1658: el total de las líneas de cada pedido del cliente, de las filas de UNA consulta (pedido, total de sus
        /// líneas en una empresa). Un número con cabecera en varias empresas (la 1 y la espejo) suma las dos; una cabecera
        /// sin líneas da 0.
        /// </summary>
        public static Dictionary<int, decimal> TotalesPorPedido(IEnumerable<KeyValuePair<int, decimal>> filas)
            => (filas ?? Enumerable.Empty<KeyValuePair<int, decimal>>())
                .GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.Sum(f => f.Value));

        /// <summary>Lo reservado de este apunte (positivo): a una factura, el apunte entero; a un pedido, su parte hasta el tope.</summary>
        public static decimal ParteReservada(ExtractoClienteDTO extracto)
        {
            if (extracto == null || extracto.importePendiente >= 0)
            {
                return 0;
            }
            if (!string.IsNullOrEmpty(extracto.FacturaReservada))
            {
                return -extracto.importePendiente;
            }
            return extracto.PedidoReservado.HasValue ? extracto.ImporteReservado : 0;
        }

        /// <summary>Lo libre de este apunte (positivo): lo que no está reservado a ningún documento.</summary>
        public static decimal ParteLibre(ExtractoClienteDTO extracto)
            => extracto == null || extracto.importePendiente >= 0 ? 0 : -extracto.importePendiente - ParteReservada(extracto);

        /// <summary>El apunte es entero libre (nada reservado a ningún documento).</summary>
        public static bool EsLibre(ExtractoClienteDTO extracto)
            => extracto != null && ParteReservada(extracto) == 0;

        /// <summary>El saldo a favor reservado a ese pedido (positivo; como mucho lo que le falta por cubrir, novedad 1676).</summary>
        public static decimal ReservadoA(IEnumerable<ExtractoClienteDTO> extractos, int pedido)
            => SaldosAFavor(extractos).Where(e => e.PedidoReservado == pedido).Sum(ParteReservada);

        /// <summary>El saldo a favor reservado a documentos distintos de ese pedido (positivo; para la traza).</summary>
        public static decimal ReservadoAOtros(IEnumerable<ExtractoClienteDTO> extractos, int pedido)
            => SaldosAFavor(extractos).Where(e => e.PedidoReservado != pedido).Sum(ParteReservada);

        /// <summary>El saldo a favor libre (sin documento del cliente o lo que sobra del tope de su pedido; positivo).</summary>
        public static decimal Libre(IEnumerable<ExtractoClienteDTO> extractos)
            => SaldosAFavor(extractos).Sum(ParteLibre);
    }

    /// <summary>
    /// Novedad 1676: lo que se sabe de un pedido nombrado por un saldo a favor para calcular lo que le falta por cubrir.
    /// </summary>
    public class CoberturaPedidoNombrado
    {
        public int Pedido { get; set; }
        /// <summary>Suma de Total de todas sus líneas, con IVA (el tope de la novedad 1658, el de reserva cuando no se sabe más).</summary>
        public decimal TotalLineas { get; set; }
        /// <summary>Suma de Total de sus líneas pendientes, en curso o en albarán (Estado -1 a 2), con IVA. Null = no se sabe.</summary>
        public decimal? SinFacturar { get; set; }
        /// <summary>Sus prepagos sin facturar (Prepagos.Factura null).</summary>
        public decimal PrepagosSinFacturar { get; set; }
        /// <summary>Las facturas de sus líneas facturadas. Null = no se sabe (lectura que falló).</summary>
        public List<string> Facturas { get; set; } = new List<string>();
        /// <summary>Se sabe lo que le falta: se conoce lo sin facturar y la lista de sus facturas.</summary>
        public bool Conocida => SinFacturar.HasValue && Facturas != null;
    }

    /// <summary>Novedad 1676: una fila de la consulta de los pedidos nombrados (una por cabecera: empresa 1 y espejo van aparte).</summary>
    public class FilaCoberturaPedido
    {
        public int Pedido { get; set; }
        public decimal TotalLineas { get; set; }
        public decimal SinFacturar { get; set; }
        public decimal PrepagosSinFacturar { get; set; }
        public bool TieneLineasFacturadas { get; set; }
    }

    /// <summary>Un cobro reservado vivo (dbo.CobrosReservados) del cliente: el apunte de pago y el efecto al que está reservado.</summary>
    public class CobroReservadoSaldo
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public int NumOrdenCobro { get; set; }
        public string Documento { get; set; }
        /// <summary>«NV2619417/1».</summary>
        public string Referencia { get; set; }

        /// <summary>El apunte es este cobro: mismo Nº Orden y documento (y empresa y cliente si el apunte los trae).</summary>
        public bool EsEste(ExtractoClienteDTO e)
            => e != null && e.id == NumOrdenCobro
                && string.Equals(e.documento?.Trim(), Documento?.Trim(), System.StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(e.empresa) || string.Equals(e.empresa.Trim(), Empresa?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(e.cliente) || string.Equals(e.cliente.Trim(), Cliente?.Trim(), System.StringComparison.OrdinalIgnoreCase));
    }
}
