using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    // «Pago de un efecto liquidado» en Cajas (Carlos 11/12/26). Ver docs/claude/facturacion-contabilidad.md.

    /// <summary>Un efecto del extracto del cliente tal como lo leen la lista (A1) y el cobro (A2).</summary>
    public class EfectoLiquidadoLeido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePdte { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime? Vencimiento { get; set; }
        public string FormaPago { get; set; }
        public int? Remesa { get; set; }
        public DateTime? FechaGiro { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Vendedor { get; set; }
        public string Ruta { get; set; }
        /// <summary>Hay un impagado (tipo 4, no de gastos) de ese mismo documento y efecto del cliente, de la fecha del efecto en adelante.</summary>
        public bool YaDevuelto { get; set; }
        /// <summary>Ya hay un cobro reservado vivo (Reservado o Avisado) a este efecto.</summary>
        public bool ReservaViva { get; set; }
    }

    /// <summary>GET api/Cobros/EfectosLiquidados: una fila por efecto liquidado del cliente.</summary>
    public class EfectoLiquidadoDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime? Vencimiento { get; set; }
        public string FormaPago { get; set; }
        public int? Remesa { get; set; }
        public DateTime? FechaGiro { get; set; }
        /// <summary>«ReciboGirado» o «Defecto».</summary>
        public string Estrategia { get; set; }
        public bool YaDevuelto { get; set; }
        public bool ReservaViva { get; set; }
        /// <summary>3,00 € en un recibo girado sin devolver (los gastos que cobrará el banco si lo devuelve); 0 en los demás.</summary>
        public decimal GastosPrevistos { get; set; }
        /// <summary>Solo en un recibo girado: el giro + N días laborables (Cobros.EfectoLiquidado.DiasAviso, 10 sin fila).</summary>
        public DateTime? FechaLimiteDevolucion { get; set; }
    }

    /// <summary>Las reglas puras (sin base de datos) del pago de un efecto liquidado.</summary>
    public static class ReglasEfectosLiquidados
    {
        public const string ESTRATEGIA_RECIBO_GIRADO = "ReciboGirado";
        public const string ESTRATEGIA_DEFECTO = "Defecto";

        public const string ESTADO_RESERVADO = "Reservado";
        public const string ESTADO_AVISADO = "Avisado";
        public const string ESTADO_LIQUIDADO = "Liquidado";
        public const string ESTADO_LIQUIDADO_EN_PARTE = "LiquidadoEnParte";
        public const string ESTADO_LIBERADO = "Liberado";

        /// <summary>Las reservas «vivas»: el cobro sigue apartado para su efecto.</summary>
        public static readonly string[] ESTADOS_VIVOS = { ESTADO_RESERVADO, ESTADO_AVISADO };

        public static readonly string[] ESTADOS = { ESTADO_RESERVADO, ESTADO_AVISADO, ESTADO_LIQUIDADO, ESTADO_LIQUIDADO_EN_PARTE, ESTADO_LIBERADO };

        /// <summary>Lo que cobra el banco por devolver un recibo (los «Gastos Impagado» de prdContabilizarImpagadosSepa).</summary>
        public const decimal GASTOS_DEVOLUCION_PREVISTOS = 3.00M;

        public const int MESES_POR_DEFECTO = 3;
        public const int MESES_MAXIMO = 24;

        public const string PARAMETRO_DIAS_AVISO = "Cobros.EfectoLiquidado.DiasAviso";
        public const int DIAS_AVISO_POR_DEFECTO = 10;

        public const string CODIGO_SIN_TABLA = "COBROS_RESERVADOS_SIN_TABLA";
        public const string MENSAJE_SIN_TABLA = "Todavía no se pueden reservar cobros a efectos liquidados: falta la tabla dbo.CobrosReservados " +
            "(Scripts/CobrosReservados.sql). Avise a Informática.";

        public static readonly string[] EMPRESAS = { Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO };

        public static bool EsViva(string estado) => ESTADOS_VIVOS.Contains(estado?.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>Los meses de la lista entre 1 y <see cref="MESES_MAXIMO"/> (null o fuera de rango: 3).</summary>
        public static int Meses(int? meses) => meses.HasValue && meses.Value >= 1 && meses.Value <= MESES_MAXIMO ? meses.Value : MESES_POR_DEFECTO;

        /// <summary>El parámetro de días del aviso: un entero entre 1 y 60; si no, 10.</summary>
        public static int DiasAviso(string valor)
            => int.TryParse(valor?.Trim(), out int dias) && dias >= 1 && dias <= 60 ? dias : DIAS_AVISO_POR_DEFECTO;

        /// <summary>
        /// Recibo girado: un efecto de cartera (tipo 2) en recibo bancario (RCB) que ya ha ido en una remesa. Es el que el banco puede
        /// devolver después, aunque el cliente lo haya pagado también por otro lado.
        /// </summary>
        public static bool EsReciboGirado(EfectoLiquidadoLeido e)
            => e != null && e.TipoApunte?.Trim() == Constantes.ExtractosCliente.TiposApunte.CARTERA && e.Remesa.HasValue
                && string.Equals(e.FormaPago?.Trim(), Constantes.FormasPago.RECIBO_BANCARIO, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// La fecha <paramref name="dias"/> días laborables después de <paramref name="desde"/> (sin sábados, domingos ni festivos de
        /// Algete). Si el calendario falla, el día cuenta como laborable.
        /// </summary>
        public static DateTime SumarLaborables(DateTime desde, int dias, Func<DateTime, bool> esFestivo)
        {
            DateTime dia = desde.Date;
            int contados = 0;
            for (int i = 0; contados < dias && i < 400; i++)
            {
                dia = dia.AddDays(1);
                if (JobsFestivos.EsLaborable(dia, esFestivo))
                {
                    contados++;
                }
            }
            return dia;
        }

        /// <summary>El concepto, recortado a los 50 caracteres de la columna.</summary>
        public static string Recortar(string texto)
        {
            string limpio = (texto ?? string.Empty).Trim();
            return limpio.Length <= Agencias.RepartoPropio.ConstructorApuntesCobroDeuda.MAXIMO_CONCEPTO
                ? limpio
                : limpio.Substring(0, Agencias.RepartoPropio.ConstructorApuntesCobroDeuda.MAXIMO_CONCEPTO).TrimEnd();
        }

        /// <summary>«NV2619417/1» (sin efecto, solo el documento).</summary>
        public static string Referencia(string documento, string efecto)
        {
            string d = documento?.Trim() ?? string.Empty;
            string e = efecto?.Trim();
            return string.IsNullOrEmpty(e) ? d : $"{d}/{e}";
        }

        public static string Importe(decimal importe) => importe.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("es-ES"));

        /// <summary>
        /// NestoAPI#937 (18/12/26): LA regla de si el cobro de un efecto ya liquidado se RESERVA. Solo tiene sentido con un recibo girado
        /// que el banco puede devolver (estrategia <see cref="ESTRATEGIA_RECIBO_GIRADO"/>): hay una devolución que esperar y con la que
        /// liquidarlo. Con cualquier otro (pagado en caja o con tarjeta, compensado…) no hay nada que esperar: el cobro nace como saldo a
        /// favor del cliente, libre (su fila de dbo.CobrosReservados nace ya en <see cref="ESTADO_LIBERADO"/>, como rastro).
        /// </summary>
        public static bool SeReserva(string estrategia)
            => string.Equals(estrategia?.Trim(), ESTRATEGIA_RECIBO_GIRADO, StringComparison.OrdinalIgnoreCase);

        /// <summary>NestoAPI#937: qué va a pasar (o ha pasado) con el cobro, de usted, para quien cobra.</summary>
        public static string TextoReserva(bool reservado, string referencia, bool yaDevuelto)
            => !reservado
                ? $"El {referencia} no es un recibo domiciliado que pueda venir devuelto: el cobro queda como saldo a favor del cliente, libre para descontar de otros efectos o pedidos."
                : yaDevuelto
                    ? $"El {referencia} ya se ha devuelto: el cobro se liquida enseguida con el impagado y sus gastos."
                    : $"El {referencia} es un recibo domiciliado ya girado al banco que puede venir devuelto: el cobro queda reservado a ese recibo hasta que llegue su devolución, y entonces se liquidan uno con otro.";
    }

    /// <summary>
    /// Lo que se hace con el cobro de un efecto liquidado según cómo se liquidó. El núcleo (<see cref="ServicioCobroEfectoLiquidado"/>)
    /// es el mismo para todas: contabiliza el pago sin liquidar y, solo si <see cref="ReglasEfectosLiquidados.SeReserva"/> (NestoAPI#937),
    /// lo reserva al efecto; cada estrategia dice los gastos previstos, el concepto y el plazo del aviso.
    /// </summary>
    public interface IEstrategiaEfectoLiquidado
    {
        string Nombre { get; }
        bool Aplica(EfectoLiquidadoLeido efecto);
        decimal GastosPrevistos(EfectoLiquidadoLeido efecto);
        DateTime? FechaLimiteAviso(EfectoLiquidadoLeido efecto);
        PlanCobroEfectoLiquidado Planear(EfectoLiquidadoLeido efecto, decimal importe);
    }

    /// <summary>El plan del cobro (sin tocar la base de datos).</summary>
    public class PlanCobroEfectoLiquidado
    {
        public string Estrategia { get; set; }
        public decimal ImporteEfecto { get; set; }
        public decimal ImporteGastos { get; set; }
        /// <summary>Concepto del apunte del cliente (50 como mucho).</summary>
        public string Concepto { get; set; }
        /// <summary>El texto largo, para dbo.CobrosReservados.Detalle.</summary>
        public string Detalle { get; set; }
        public DateTime? FechaLimiteAviso { get; set; }
    }

    /// <summary>
    /// Recibo girado y sin devolver: el cliente lo paga también por otro lado (normalmente porque lo va a devolver o ya ha dado la
    /// orden). Lo cobrado puede llevar los gastos de la devolución (3,00 €). Se avisa si pasan N laborables desde el giro sin devolución.
    /// </summary>
    public class EstrategiaReciboGirado : IEstrategiaEfectoLiquidado
    {
        private readonly int diasAviso;
        private readonly Func<DateTime, bool> esFestivo;

        public EstrategiaReciboGirado(int diasAviso, Func<DateTime, bool> esFestivo)
        {
            this.diasAviso = diasAviso <= 0 ? ReglasEfectosLiquidados.DIAS_AVISO_POR_DEFECTO : diasAviso;
            this.esFestivo = esFestivo;
        }

        public string Nombre => ReglasEfectosLiquidados.ESTRATEGIA_RECIBO_GIRADO;

        public bool Aplica(EfectoLiquidadoLeido efecto) => ReglasEfectosLiquidados.EsReciboGirado(efecto) && !efecto.YaDevuelto;

        public decimal GastosPrevistos(EfectoLiquidadoLeido efecto) => ReglasEfectosLiquidados.GASTOS_DEVOLUCION_PREVISTOS;

        public DateTime? FechaLimiteAviso(EfectoLiquidadoLeido efecto)
            => efecto?.FechaGiro.HasValue == true ? ReglasEfectosLiquidados.SumarLaborables(efecto.FechaGiro.Value, diasAviso, esFestivo) : (DateTime?)null;

        public PlanCobroEfectoLiquidado Planear(EfectoLiquidadoLeido efecto, decimal importe)
        {
            decimal gastos = Math.Max(0, Math.Round(importe - efecto.Importe, 2, MidpointRounding.AwayFromZero));
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            string conGastos = gastos > 0 ? $" (+{ReglasEfectosLiquidados.Importe(gastos)} gtos)" : string.Empty;
            if (efecto.YaDevuelto)
            {
                // NestoAPI#937: solo el enlace de pago (A6) llega aquí con el recibo ya devuelto: se reserva y se liquida enseguida (A3)
                return new PlanCobroEfectoLiquidado
                {
                    Estrategia = Nombre,
                    ImporteEfecto = efecto.Importe,
                    ImporteGastos = gastos,
                    Concepto = ReglasEfectosLiquidados.Recortar($"Pago recibo {referencia} devuelto{conGastos}"),
                    Detalle = $"Pago del recibo {referencia} ({ReglasEfectosLiquidados.Importe(efecto.Importe)} €), girado en la remesa {efecto.Remesa}" +
                        " y ya devuelto cuando se cobró" +
                        (gastos > 0 ? $", con {ReglasEfectosLiquidados.Importe(gastos)} € de gastos de la devolución" : string.Empty) +
                        ". Reservado a ese recibo: se liquida enseguida con el impagado y sus gastos.",
                    // La de siempre (ya pasada, normalmente): si la liquidación no sale, el job de las 8:40 avisa a Administración
                    FechaLimiteAviso = FechaLimiteAviso(efecto)
                };
            }
            DateTime? limite = FechaLimiteAviso(efecto);
            return new PlanCobroEfectoLiquidado
            {
                Estrategia = Nombre,
                ImporteEfecto = efecto.Importe,
                ImporteGastos = gastos,
                Concepto = ReglasEfectosLiquidados.Recortar($"Pago recibo {referencia} pdte devol.{conGastos}"),
                Detalle = $"Pago del recibo {referencia} ({ReglasEfectosLiquidados.Importe(efecto.Importe)} €), girado en la remesa {efecto.Remesa}" +
                    $"{(efecto.FechaGiro.HasValue ? " el " + efecto.FechaGiro.Value.ToString("dd/MM/yyyy") : string.Empty)} y todavía sin devolver" +
                    (gastos > 0 ? $", con {ReglasEfectosLiquidados.Importe(gastos)} € de gastos de la devolución" : string.Empty) +
                    ". Reservado a ese recibo: se liquidará con el impagado cuando el banco lo devuelva" +
                    (limite.HasValue ? $"; si el {limite.Value:dd/MM/yyyy} no ha vuelto, se avisa a Administración." : "."),
                FechaLimiteAviso = limite
            };
        }
    }

    /// <summary>
    /// Cualquier otro efecto ya liquidado (pagado, compensado o un recibo ya devuelto y pagado): no hay a qué esperar. Desde NestoAPI#937
    /// (18/12/26) el cobro NO se reserva: queda como saldo a favor del cliente (con el documento del efecto) y su fila de
    /// dbo.CobrosReservados nace ya «Liberado», como rastro. Deja rastro en ELMAH para ver qué casos hay.
    /// </summary>
    public class EstrategiaDefectoEfectoLiquidado : IEstrategiaEfectoLiquidado
    {
        public string Nombre => ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO;

        public bool Aplica(EfectoLiquidadoLeido efecto) => true;

        public decimal GastosPrevistos(EfectoLiquidadoLeido efecto) => 0;

        public DateTime? FechaLimiteAviso(EfectoLiquidadoLeido efecto) => null;

        public PlanCobroEfectoLiquidado Planear(EfectoLiquidadoLeido efecto, decimal importe)
        {
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            return new PlanCobroEfectoLiquidado
            {
                Estrategia = Nombre,
                ImporteEfecto = efecto.Importe,
                ImporteGastos = Math.Max(0, Math.Round(importe - efecto.Importe, 2, MidpointRounding.AwayFromZero)),
                Concepto = ReglasEfectosLiquidados.Recortar($"Pago {referencia} ya liquidado"),
                Detalle = $"No se reserva: el efecto no es un recibo girado que pueda venir devuelto (pago duplicado o ya liquidado por otro lado). " +
                    $"Pago de {referencia} ({ReglasEfectosLiquidados.Importe(efecto.Importe)} €), que ya estaba liquidado" +
                    $" (tipo {efecto.TipoApunte?.Trim()}, forma de pago {efecto.FormaPago?.Trim()}" +
                    $"{(efecto.Remesa.HasValue ? ", remesa " + efecto.Remesa : string.Empty)}{(efecto.YaDevuelto ? ", ya devuelto" : string.Empty)})." +
                    " El cobro queda como saldo a favor del cliente, libre para descontar de otros efectos o pedidos.",
                FechaLimiteAviso = null
            };
        }
    }

    /// <summary>Elige la estrategia: la primera que aplica (la de por defecto, siempre la última).</summary>
    public static class SelectorEstrategiaEfectoLiquidado
    {
        public static List<IEstrategiaEfectoLiquidado> Crear(int diasAviso, Func<DateTime, bool> esFestivo)
            => new List<IEstrategiaEfectoLiquidado> { new EstrategiaReciboGirado(diasAviso, esFestivo), new EstrategiaDefectoEfectoLiquidado() };

        public static IEstrategiaEfectoLiquidado Elegir(IEnumerable<IEstrategiaEfectoLiquidado> estrategias, EfectoLiquidadoLeido efecto)
            => (estrategias ?? Enumerable.Empty<IEstrategiaEfectoLiquidado>()).FirstOrDefault(e => e.Aplica(efecto)) ?? new EstrategiaDefectoEfectoLiquidado();

        /// <summary>
        /// La del cobro (A2 y A6). Como <see cref="Elegir"/>, salvo el recibo girado que ya se ha devuelto cuando el enlace de pago (A6,
        /// <paramref name="admitirYaDevuelto"/>) se cobra: sigue siendo un recibo girado (se reserva y A3 lo liquida enseguida con el
        /// impagado y sus gastos; A3 solo liquida las de «ReciboGirado»). NestoAPI#937, 18/12/26: antes caía en la de por defecto y su
        /// reserva no se liquidaba nunca.
        /// </summary>
        public static IEstrategiaEfectoLiquidado ElegirParaCobrar(IEnumerable<IEstrategiaEfectoLiquidado> estrategias, EfectoLiquidadoLeido efecto, bool admitirYaDevuelto)
        {
            if (admitirYaDevuelto && efecto?.YaDevuelto == true && ReglasEfectosLiquidados.EsReciboGirado(efecto))
            {
                IEstrategiaEfectoLiquidado girado = (estrategias ?? Enumerable.Empty<IEstrategiaEfectoLiquidado>())
                    .FirstOrDefault(e => e.Nombre == ReglasEfectosLiquidados.ESTRATEGIA_RECIBO_GIRADO);
                if (girado != null)
                {
                    return girado;
                }
            }
            return Elegir(estrategias, efecto);
        }

        /// <summary>La fila de la lista (A1), con su estrategia, gastos previstos y fecha límite.</summary>
        public static EfectoLiquidadoDTO Fila(IEnumerable<IEstrategiaEfectoLiquidado> estrategias, EfectoLiquidadoLeido e)
        {
            IEstrategiaEfectoLiquidado estrategia = Elegir(estrategias, e);
            return new EfectoLiquidadoDTO
            {
                Id = e.Id,
                Empresa = e.Empresa?.Trim(),
                Contacto = e.Contacto?.Trim(),
                Documento = e.Documento?.Trim(),
                Efecto = e.Efecto?.Trim(),
                Importe = e.Importe,
                Fecha = e.Fecha,
                Vencimiento = e.Vencimiento,
                FormaPago = e.FormaPago?.Trim(),
                Remesa = e.Remesa,
                FechaGiro = e.FechaGiro,
                Estrategia = estrategia.Nombre,
                YaDevuelto = e.YaDevuelto,
                ReservaViva = e.ReservaViva,
                GastosPrevistos = estrategia.GastosPrevistos(e),
                FechaLimiteDevolucion = estrategia.FechaLimiteAviso(e)
            };
        }
    }
}
