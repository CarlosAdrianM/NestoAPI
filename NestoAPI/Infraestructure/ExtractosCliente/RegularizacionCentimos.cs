using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>
    /// Un apunte del extracto del cliente con algo pendiente, con lo que hace falta para liquidarlo con un apunte de redondeo. Lo comparten el
    /// céntimo de «Pasar el curso a cupón» (<see cref="Eventos.EfectoPendienteCursoACupon"/>), el del prepago al facturar y la limpieza de
    /// céntimos del extracto (novedad 1659, 11/12/26).
    /// </summary>
    public class ApunteRedondeo
    {
        public string Empresa { get; set; }
        public int NumOrden { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal ImportePdte { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string FormaPago { get; set; }
        public string Vendedor { get; set; }
        public string Ruta { get; set; }
        // Solo lectura (no hacen falta para las líneas): para la regla del prepago y para contestar.
        public string TipoApunte { get; set; }
        public decimal Importe { get; set; }
        public DateTime Fecha { get; set; }
        public string Concepto { get; set; }
    }

    /// <summary>
    /// EL núcleo de la regularización de un pendiente como redondeo (#824, «Pasar el curso a cupón» del 02/12/26 y novedad 1659): dos líneas
    /// de PreContabilidad, la del cliente (tipo 3, PAGO) que LIQUIDA el apunte (<c>Liquidado</c> = su Nº Orden; al Haber si el pendiente es
    /// positivo, al Debe si es negativo) y la de Regularización de saldo en el lado contrario: Debe de 65900004 (gasto) si quedaba a cobrar al
    /// cliente, Haber de 75900004 (ingreso) si quedaba a su favor.
    /// </summary>
    public static class RegularizacionRedondeoExtracto
    {
        /// <summary>Pendiente positivo (le falta un céntimo por pagar): gasto 65900004. Negativo (a su favor): ingreso 75900004.</summary>
        public static string CuentaRegularizacion(decimal pendiente) =>
            pendiente < 0 ? Constantes.Cuentas.REGULARIZACION_SALDO_INGRESO : Constantes.Cuentas.REGULARIZACION_SALDO;

        public static List<PreContabilidad> Lineas(ApunteRedondeo apunte, string concepto, string diario, string usuario, DateTime hoy, DateTime ahora)
        {
            decimal pendiente = RoundingHelper.DosDecimalesRound(apunte.ImportePdte);
            decimal importe = Math.Abs(pendiente);
            string empresa = apunte.Empresa?.Trim();
            string documento = apunte.Documento?.Trim();
            var cliente = new PreContabilidad
            {
                Empresa = empresa,
                Nº_Cuenta = apunte.Cliente?.Trim(),
                Contacto = apunte.Contacto?.Trim(),
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                Debe = pendiente < 0 ? importe : 0,
                Haber = pendiente > 0 ? importe : 0,
                Concepto = concepto,
                Nº_Documento = documento,
                Efecto = apunte.Efecto?.Trim(),
                Diario = diario,
                Fecha = hoy,
                FechaVto = hoy,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = apunte.Delegacion?.Trim(),
                FormaVenta = apunte.FormaVenta?.Trim(),
                FormaPago = apunte.FormaPago?.Trim(),
                Vendedor = apunte.Vendedor?.Trim(),
                Ruta = apunte.Ruta?.Trim(),
                Liquidado = apunte.NumOrden,
                Origen = empresa,
                Usuario = usuario,
                Fecha_Modificación = ahora
            };
            var regularizacion = new PreContabilidad
            {
                Empresa = empresa,
                Nº_Cuenta = CuentaRegularizacion(pendiente),
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                Debe = pendiente > 0 ? importe : 0,
                Haber = pendiente < 0 ? importe : 0,
                Concepto = concepto,
                Nº_Documento = documento,
                Diario = diario,
                Fecha = hoy,
                FechaVto = hoy,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = apunte.Delegacion?.Trim(),
                FormaVenta = apunte.FormaVenta?.Trim(),
                FormaPago = apunte.FormaPago?.Trim(),
                Origen = empresa,
                Usuario = usuario,
                Fecha_Modificación = ahora
            };
            return new List<PreContabilidad> { cliente, regularizacion };
        }

        /// <summary>Concepto de 50 caracteres como mucho.</summary>
        internal static string Recortar(string concepto) => concepto == null || concepto.Length <= 50 ? concepto : concepto.Substring(0, 50);

        internal static string Euros(decimal importe) => importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES"));
    }

    /// <summary>
    /// Novedad 1659 (Carlos 11/12/26): el céntimo entre la factura y lo cobrado por prepagos. Desde #860 el prepago se contabiliza en un asiento
    /// aparte por SU importe y se liquida contra el efecto; si la factura (redondeo línea a línea) sale un céntimo por encima o por debajo de lo
    /// cobrado en la tienda, queda +0,01 en el efecto o −0,01 en el pago (NV2619913 / NV2619916, cliente 31517).
    /// </summary>
    public static class ReglaCentimoPrepagoFactura
    {
        /// <summary>Solo el céntimo: una diferencia mayor no es de redondeo de la tienda y no se toca.</summary>
        public const decimal MAXIMA = 0.01m;
        /// <summary>El diario de la factura: así prdDeshacerFacturaVta (tramo de #860) lo deshace junto al cobro del prepago.</summary>
        public const string DIARIO = "_FRAVTA";
        public const string TABLA_RASTRO = "ExtractoClienteCentimoPrepago";

        /// <summary>
        /// Pura. El apunte que hay que regularizar, o null. Solo si la factura (efectos, tipo 2, en positivo) está pagada entera con prepagos
        /// salvo el céntimo: total de efectos − prepagos = ±0,01 (distinto de 0) y, de los efectos y pagos (tipo 3) del documento, UNO solo
        /// tiene pendiente y es exactamente esa diferencia (+0,01 en el efecto o −0,01 en el pago).
        /// </summary>
        public static ApunteRedondeo QueRegularizar(IEnumerable<ApunteRedondeo> apuntesFactura, decimal totalPrepagos)
        {
            List<ApunteRedondeo> apuntes = (apuntesFactura ?? Enumerable.Empty<ApunteRedondeo>()).Where(a => a != null).ToList();
            if (totalPrepagos <= 0)
            {
                return null;
            }
            List<ApunteRedondeo> efectos = apuntes.Where(a => a.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.CARTERA).ToList();
            decimal totalEfectos = RoundingHelper.DosDecimalesRound(efectos.Sum(e => e.Importe));
            if (efectos.Count == 0 || totalEfectos <= 0)
            {
                return null;
            }
            decimal diferencia = RoundingHelper.DosDecimalesRound(totalEfectos - totalPrepagos);
            if (diferencia == 0 || Math.Abs(diferencia) > MAXIMA)
            {
                return null;
            }
            List<ApunteRedondeo> pendientes = apuntes
                .Where(a => (a.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.CARTERA || a.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.PAGO)
                    && RoundingHelper.DosDecimalesRound(a.ImportePdte) != 0)
                .ToList();
            return pendientes.Count == 1 && RoundingHelper.DosDecimalesRound(pendientes[0].ImportePdte) == diferencia ? pendientes[0] : null;
        }

        /// <summary>«Redondeo prepago NV2619913» (el «Redondeo …» de «Pasar el curso a cupón»).</summary>
        public static string Concepto(string factura) => RegularizacionRedondeoExtracto.Recortar($"Redondeo prepago {factura?.Trim()}");
    }

    /// <summary>
    /// Novedad 1659 (Carlos 11/12/26): la limpieza de los apuntes de ±0,01 € de un cliente (POST api/ExtractosCliente/RegularizarCentimos).
    /// </summary>
    public static class ReglaCentimosExtracto
    {
        /// <summary>Tope fijo por apunte, en valor absoluto: un apunte de más no se toca.</summary>
        public const decimal TOPE = 0.01m;
        /// <summary>Como mucho los apuntes de una vez (si hay más, se repite).</summary>
        public const int MAXIMO_APUNTES = 500;
        /// <summary>El de los redondeos de #824 y de «Pasar el curso a cupón».</summary>
        public const string DIARIO = "_CobrosTPV";
        public const string TABLA_RASTRO = "ExtractoClienteCentimos";

        public static bool EsCentimo(decimal pendiente)
        {
            decimal p = RoundingHelper.DosDecimalesRound(pendiente);
            return p != 0 && Math.Abs(p) <= TOPE;
        }

        /// <summary>«Redondeo céntimo NV2619913».</summary>
        public static string Concepto(ApunteRedondeo apunte) => RegularizacionRedondeoExtracto.Recortar($"Redondeo céntimo {apunte?.Documento?.Trim()}".TrimEnd());
    }

    public class RegularizarCentimosRequest
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>Por defecto, ensayo: no escribe nada.</summary>
        public bool Ensayo { get; set; } = true;
    }

    public class ApunteCentimoDTO
    {
        public string Empresa { get; set; }
        public int NumOrden { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public DateTime Fecha { get; set; }
        public string Concepto { get; set; }
        public decimal ImportePendiente { get; set; }
        /// <summary>65900004 (gasto) si el pendiente es positivo, 75900004 (ingreso) si es negativo.</summary>
        public string CuentaRegularizacion { get; set; }
    }

    public class ResultadoRegularizarCentimosDTO
    {
        public bool Ensayo { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public List<ApunteCentimoDTO> Apuntes { get; set; } = new List<ApunteCentimoDTO>();
        /// <summary>Suma de los pendientes regularizados (positivo: gasto; negativo: ingreso).</summary>
        public decimal Neto { get; set; }
        public int? Asiento { get; set; }
        /// <summary>Hay más de <see cref="ReglaCentimosExtracto.MAXIMO_APUNTES"/>: vuelva a lanzarlo.</summary>
        public bool QuedanMas { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Lo que se ha regularizado de verdad (null si al ir a hacerlo ya no quedaba nada).</summary>
    public class RegularizacionHecha
    {
        public int Asiento { get; set; }
        public List<ApunteRedondeo> Apuntes { get; set; } = new List<ApunteRedondeo>();
    }

    public interface IRepositorioRegularizacionCentimos
    {
        /// <summary>Lo cobrado por prepagos facturados en esa factura (Prepagos.Factura); 0 si no tiene.</summary>
        Task<decimal> TotalPrepagosFactura(string empresa, string factura);
        /// <summary>Los efectos (tipo 2) y pagos (tipo 3) del documento.</summary>
        Task<List<ApunteRedondeo>> ApuntesFactura(string empresa, string factura);
        /// <summary>Los apuntes del cliente con pendiente de ±0,01 € (como mucho <paramref name="maximo"/>), por Nº Orden.</summary>
        Task<List<ApunteRedondeo>> ApuntesCentimo(string empresa, string cliente, int maximo);
        /// <summary>¿Hay una transacción abierta (del contexto o ambiente)? Entonces el céntimo de la factura no se toca (no puede tumbarla).</summary>
        bool HayTransaccionAbierta();
        /// <summary>
        /// Todo o nada, bajo un bloqueo por <paramref name="clave"/>: vuelve a leer los apuntes, deja los que siguen con el mismo pendiente,
        /// contabiliza sus líneas en UN asiento y apunta el rastro en Modificaciones; postcondición: todos a 0. Null si ya no queda ninguno.
        /// </summary>
        Task<RegularizacionHecha> Regularizar(string clave, List<ApunteRedondeo> apuntes, Func<ApunteRedondeo, string> concepto, string diario,
            string usuario, string tablaRastro);
    }

    /// <summary>
    /// Novedad 1659 (Carlos 11/12/26): el céntimo del prepago al facturar (tras prdCrearFacturaVta, en C#) y la limpieza de céntimos del
    /// extracto, con EL núcleo <see cref="RegularizacionRedondeoExtracto"/>.
    /// </summary>
    public class ServicioRegularizacionCentimos
    {
        public const string PREFIJO = "[Céntimo del extracto]";
        private readonly IRepositorioRegularizacionCentimos repositorio;

        public ServicioRegularizacionCentimos(IRepositorioRegularizacionCentimos repositorio)
        {
            this.repositorio = repositorio;
        }

        /// <summary>Para los tests: dónde se registra (null = ELMAH).</summary>
        internal Action<Exception> Registrar { get; set; }

        private void Log(Exception ex)
        {
            try
            {
                (Registrar ?? ElmahHelper.Log)(ex);
            }
            catch (Exception)
            {
                // Nunca lanza
            }
        }

        /// <summary>
        /// Tras crear la factura: si se queda un céntimo entre la factura y sus prepagos, se regulariza como redondeo en el diario de la
        /// factura. NUNCA lanza: si no aplica, hay una transacción abierta o falla, la factura sigue como hoy (lo recogen la invariante
        /// «extracto-tienda-con-pendiente» y POST api/ExtractosCliente/RegularizarCentimos). Devuelve lo regularizado o null.
        /// </summary>
        public async Task<RegularizacionHecha> RegularizarCentimoPrepago(string empresa, string factura, string usuario)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(factura))
            {
                return null;
            }
            try
            {
                decimal prepagos = await repositorio.TotalPrepagosFactura(empresa.Trim(), factura.Trim()).ConfigureAwait(false);
                if (prepagos <= 0)
                {
                    return null;
                }
                ApunteRedondeo apunte = ReglaCentimoPrepagoFactura.QueRegularizar(
                    await repositorio.ApuntesFactura(empresa.Trim(), factura.Trim()).ConfigureAwait(false), prepagos);
                if (apunte == null)
                {
                    return null;
                }
                if (repositorio.HayTransaccionAbierta())
                {
                    Log(new Exception($"{PREFIJO} La factura {factura.Trim()} se queda con {RegularizacionRedondeoExtracto.Euros(apunte.ImportePdte)} € " +
                        "pendientes frente a su prepago, pero se ha facturado dentro de otra transacción y no se regulariza aquí: hágalo con " +
                        "POST api/ExtractosCliente/RegularizarCentimos."));
                    return null;
                }
                return await repositorio.Regularizar($"Centimos:{empresa.Trim()}:{apunte.Cliente?.Trim()}", new List<ApunteRedondeo> { apunte },
                    a => ReglaCentimoPrepagoFactura.Concepto(factura), ReglaCentimoPrepagoFactura.DIARIO, usuario,
                    ReglaCentimoPrepagoFactura.TABLA_RASTRO).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log(new Exception($"{PREFIJO} No se ha podido regularizar el céntimo del prepago de la factura {factura.Trim()} (empresa " +
                    $"{empresa.Trim()}); la factura está bien hecha y el céntimo queda en el extracto: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// POST api/ExtractosCliente/RegularizarCentimos: cada apunte pendiente de ±0,01 € del cliente, con su línea de redondeo, todo en UN
        /// asiento (todo o nada). Idempotente: lo ya regularizado no tiene pendiente y no vuelve a salir.
        /// </summary>
        public async Task<ResultadoRegularizarCentimosDTO> RegularizarCentimos(string empresa, string cliente, bool ensayo, string usuario)
        {
            string e = empresa?.Trim();
            string c = cliente?.Trim();
            List<ApunteRedondeo> leidos = await repositorio.ApuntesCentimo(e, c, ReglaCentimosExtracto.MAXIMO_APUNTES + 1).ConfigureAwait(false)
                ?? new List<ApunteRedondeo>();
            List<ApunteRedondeo> apuntes = leidos.Where(a => ReglaCentimosExtracto.EsCentimo(a.ImportePdte))
                .OrderBy(a => a.NumOrden).Take(ReglaCentimosExtracto.MAXIMO_APUNTES).ToList();
            var resultado = new ResultadoRegularizarCentimosDTO
            {
                Ensayo = ensayo,
                Empresa = e,
                Cliente = c,
                QuedanMas = leidos.Count(a => ReglaCentimosExtracto.EsCentimo(a.ImportePdte)) > ReglaCentimosExtracto.MAXIMO_APUNTES
            };
            if (apuntes.Count == 0)
            {
                resultado.Mensaje = $"El cliente {c} no tiene ningún apunte de un céntimo pendiente en la empresa {e}: no hay nada que regularizar.";
                return resultado;
            }
            if (!ensayo)
            {
                RegularizacionHecha hecha = await repositorio.Regularizar($"Centimos:{e}:{c}", apuntes, ReglaCentimosExtracto.Concepto,
                    ReglaCentimosExtracto.DIARIO, usuario, ReglaCentimosExtracto.TABLA_RASTRO).ConfigureAwait(false);
                if (hecha == null)
                {
                    resultado.Mensaje = $"Al ir a regularizarlos ya no quedaba ningún apunte de un céntimo pendiente del cliente {c}: no se ha hecho nada.";
                    return resultado;
                }
                apuntes = hecha.Apuntes;
                resultado.Asiento = hecha.Asiento;
            }
            resultado.Apuntes = apuntes.Select(a => new ApunteCentimoDTO
            {
                Empresa = a.Empresa?.Trim(),
                NumOrden = a.NumOrden,
                TipoApunte = a.TipoApunte?.Trim(),
                Documento = a.Documento?.Trim(),
                Efecto = a.Efecto?.Trim(),
                Fecha = a.Fecha,
                Concepto = a.Concepto?.Trim(),
                ImportePendiente = RoundingHelper.DosDecimalesRound(a.ImportePdte),
                CuentaRegularizacion = RegularizacionRedondeoExtracto.CuentaRegularizacion(a.ImportePdte)
            }).ToList();
            resultado.Neto = resultado.Apuntes.Sum(a => a.ImportePendiente);
            string cuantos = resultado.Apuntes.Count == 1 ? "1 apunte" : $"{resultado.Apuntes.Count} apuntes";
            resultado.Mensaje = ensayo
                ? $"Ensayo: se regularizarían como redondeo {cuantos} de un céntimo del cliente {c} (neto {RegularizacionRedondeoExtracto.Euros(resultado.Neto)} €). No se ha escrito nada."
                : $"Se han regularizado como redondeo {cuantos} de un céntimo del cliente {c} (neto {RegularizacionRedondeoExtracto.Euros(resultado.Neto)} €, asiento {resultado.Asiento}).";
            if (resultado.QuedanMas)
            {
                resultado.Mensaje += $" Hay más de {ReglaCentimosExtracto.MAXIMO_APUNTES}: vuelva a lanzarlo.";
            }
            return resultado;
        }
    }
}
