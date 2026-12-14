using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>NestoAPI#849 (corte 2): qué se hace con el cobro de un enlace de pago de un pedido sin facturar.</summary>
    public enum ModoCobroEnlaceAlPrepago
    {
        /// <summary>Como siempre: el cobro va al extracto del cliente (a cuenta, o liquidando la factura del pedido, #824).</summary>
        Apagado,
        /// <summary>Como siempre, pero deja rastro (Modificaciones) de los cobros que habrían ido al prepago del pedido.</summary>
        Sombra,
        /// <summary>El cobro de un enlace de un pedido sin facturar entra como prepago de ese pedido.</summary>
        Activo
    }

    /// <summary>
    /// NestoAPI#849 (corte 2): el interruptor ParametrosUsuario «(defecto)» <see cref="CLAVE"/>. Sin fila (o un valor que no se
    /// entiende) = <see cref="ModoCobroEnlaceAlPrepago.Sombra"/>: el dinero sigue yendo donde siempre hasta que Administración lo
    /// encienda («1»). «0» lo apaga del todo (ni siquiera deja rastro).
    /// </summary>
    public static class InterruptorCobroEnlaceAlPrepago
    {
        public const string CLAVE = "Pagos.EnlacesPedidoAlPrepago";

        public static ModoCobroEnlaceAlPrepago Interpretar(string valor)
        {
            string v = valor?.Trim().ToLowerInvariant();
            switch (v)
            {
                case "1":
                case "true":
                case "si":
                case "sí":
                case "on":
                case "activo":
                case "encendido":
                    return ModoCobroEnlaceAlPrepago.Activo;
                case "0":
                case "false":
                case "no":
                case "off":
                case "apagado":
                    return ModoCobroEnlaceAlPrepago.Apagado;
                default:
                    return ModoCobroEnlaceAlPrepago.Sombra;
            }
        }
    }

    /// <summary>NestoAPI#849 (corte 2): lo que hace falta saber del pedido guardado en el enlace para decidir.</summary>
    public class DatosPedidoCobroEnlace
    {
        /// <summary>El pedido guardado en el enlace (PagosTPV.Pedido); null si no lo tiene (o no está la columna).</summary>
        public int? Pedido { get; set; }
        public string Empresa { get; set; }
        /// <summary>El enlace paga efectos del extracto (PagosTPV_Efectos o ExtractoClienteId): va contra ellos.</summary>
        public bool PagaEfectos { get; set; }
        public bool PedidoExiste { get; set; }
        public string ClientePedido { get; set; }
        public List<short> EstadosLineas { get; set; } = new List<short>();
        /// <summary>Total (con IVA) de las líneas pendientes, en curso o en albarán (lo que queda por facturar).</summary>
        public decimal TotalSinFacturar { get; set; }
        /// <summary>Lo que ya tiene en prepagos (sin facturar).</summary>
        public decimal Prepagos { get; set; }
    }

    public class DecisionCobroEnlace
    {
        /// <summary>true = el cobro va al prepago de <see cref="Pedido"/>.</summary>
        public bool AlPrepago { get; set; }
        public int? Pedido { get; set; }
        public string Motivo { get; set; }

        internal static DecisionCobroEnlace ComoSiempre(int? pedido, string motivo) => new DecisionCobroEnlace { Pedido = pedido, Motivo = motivo };
    }

    /// <summary>
    /// NestoAPI#849 (corte 2, idea de Carlos del 11/11/26; caso del 30/11/26: enlace F32B71C40222 del cliente 40222, 197,31 €, que
    /// Administración acabó poniendo a mano como prepago del pedido 932185): LA REGLA (pura) de si el cobro de un enlace de pago va al
    /// prepago de su pedido en vez de al extracto del cliente. Solo con el pedido GUARDADO en el enlace (nunca adivinado del concepto
    /// al cobrar), sin efectos, del mismo cliente, sin ninguna línea facturada, con algo por facturar y sin pasarse de lo que queda por
    /// pagar. En cualquier otro caso, como siempre (<see cref="ServicioPagos"/>.ContabilizarCobro).
    /// </summary>
    public static class ReglaCobroEnlaceAlPrepago
    {
        /// <summary>Margen de redondeo al comparar el cobro con lo que queda por pagar del pedido.</summary>
        public const decimal MARGEN = 0.01m;

        public static DecisionCobroEnlace Decidir(PagoTPV pago, DatosPedidoCobroEnlace datos)
        {
            if (pago == null || !string.Equals(pago.Tipo?.Trim(), Constantes.TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase))
            {
                return DecisionCobroEnlace.ComoSiempre(null, "No es un enlace de pago.");
            }
            if (datos == null || !datos.Pedido.HasValue || datos.Pedido.Value <= 0)
            {
                return DecisionCobroEnlace.ComoSiempre(null, "El enlace no tiene el pedido guardado.");
            }
            int pedido = datos.Pedido.Value;
            if (datos.PagaEfectos)
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, "El enlace paga efectos del extracto: se liquidan, como siempre.");
            }
            if (pago.Importe <= 0)
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, "El cobro no tiene importe.");
            }
            if (!datos.PedidoExiste)
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, $"El pedido {pedido} ya no existe: el cobro queda a cuenta del cliente.");
            }
            if (!string.Equals(datos.ClientePedido?.Trim(), pago.Cliente?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, $"El pedido {pedido} es de otro cliente.");
            }
            List<short> estados = datos.EstadosLineas ?? new List<short>();
            if (estados.Contains(Constantes.EstadosLineaVenta.FACTURA))
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, $"El pedido {pedido} ya está facturado (entero o en parte).");
            }
            bool porFacturar = estados.Any(e => e == Constantes.EstadosLineaVenta.PENDIENTE || e == Constantes.EstadosLineaVenta.EN_CURSO
                || e == Constantes.EstadosLineaVenta.ALBARAN);
            if (!porFacturar)
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, $"El pedido {pedido} no tiene nada por facturar.");
            }
            decimal queda = Math.Round(datos.TotalSinFacturar - datos.Prepagos, 2, MidpointRounding.AwayFromZero);
            if (Math.Round(pago.Importe, 2, MidpointRounding.AwayFromZero) > queda + MARGEN)
            {
                return DecisionCobroEnlace.ComoSiempre(pedido, string.Format(CultureInfo.GetCultureInfo("es-ES"),
                    "El cobro ({0:N2} €) es mayor que lo que queda por pagar del pedido {1} ({2:N2} €).", pago.Importe, pedido, Math.Max(0, queda)));
            }
            return new DecisionCobroEnlace { AlPrepago = true, Pedido = pedido, Motivo = $"El pedido {pedido} está sin facturar: el cobro va a su prepago." };
        }

        /// <summary>El concepto del prepago de un enlace («Enlace pago pedido 932185 F32B71C40222», 50 caracteres): lleva la orden de Redsys,
        /// que lo hace único (idempotencia, como el de la app).</summary>
        public static string ConceptoPrepago(int pedido, string numeroOrden)
        {
            string concepto = $"Enlace pago pedido {pedido.ToString(CultureInfo.InvariantCulture)} {numeroOrden?.Trim()}".Trim();
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }
    }

    /// <summary>
    /// Carlos 14/12/26 (cobro de un enlace en un pedido vacío; casos 927599/927600, 926042 y 931624): LA REGLA (pura) de cuándo el cobro de un
    /// enlace llega a un pedido que existe pero no tiene NINGUNA línea, y el texto para ELMAH. Solo avisa: la contabilización no cambia.
    /// </summary>
    public static class ReglaCobroPedidoVacio
    {
        public const string PREFIJO = "[Cobro de pedido vacío]";

        /// <summary>¿El pedido guardado en el enlace existe y no tiene ninguna línea (de ningún estado)?</summary>
        public static bool EsPedidoVacio(DatosPedidoCobroEnlace datos)
            => datos != null && datos.Pedido.HasValue && datos.Pedido.Value > 0 && datos.PedidoExiste
            && (datos.EstadosLineas == null || datos.EstadosLineas.Count == 0);

        /// <summary>La línea de ELMAH (pedido, cliente, importe y orden del pago), o null si el pedido no está vacío.</summary>
        public static string Texto(PagoTPV pago, DatosPedidoCobroEnlace datos)
        {
            if (pago == null || !EsPedidoVacio(datos))
            {
                return null;
            }
            return string.Format(CultureInfo.GetCultureInfo("es-ES"),
                "{0} Se ha cobrado el enlace {1} (orden {2}) de {3:N2} € del cliente {4} a nombre del pedido {5} (empresa {6}), que no tiene " +
                "ninguna línea. El cobro se contabiliza igual (a cuenta del cliente); mire hoy a qué pedido se fueron sus líneas o si hay que devolverlo.",
                PREFIJO, pago.Id, pago.NumeroOrden?.Trim(), pago.Importe, pago.Cliente?.Trim(), datos.Pedido.Value,
                datos.Empresa?.Trim() ?? pago.Empresa?.Trim());
        }
    }

    /// <summary>NestoAPI#849 (corte 2): la lectura de BD para <see cref="ReglaCobroEnlaceAlPrepago"/>.</summary>
    public static class LectorPedidoCobroEnlace
    {
        public static async Task<DatosPedidoCobroEnlace> Leer(PagoTPV pago, NVEntities db)
        {
            var datos = new DatosPedidoCobroEnlace();
            if (pago == null || db == null)
            {
                return datos;
            }
            datos.PagaEfectos = pago.ExtractoClienteId.HasValue
                || (pago.PagosTPV_Efectos != null && pago.PagosTPV_Efectos.Any())
                || await db.PagosTPV_Efectos.AnyAsync(e => e.IdPago == pago.Id).ConfigureAwait(false);
            PedidoGuardadoEnlace guardado = ColumnaPedidoPagosTPV.PedidoDe(db, pago.Id);
            if (guardado == null)
            {
                return datos;
            }
            datos.Pedido = guardado.Pedido;
            datos.Empresa = guardado.Empresa;
            string empresa = guardado.Empresa;
            int pedido = guardado.Pedido;
            var cab = await db.CabPedidoVtas.AsNoTracking()
                .Where(c => c.Empresa == empresa && c.Número == pedido)
                .Select(c => new { c.Nº_Cliente })
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (cab == null)
            {
                return datos;
            }
            datos.PedidoExiste = true;
            datos.ClientePedido = cab.Nº_Cliente?.Trim();
            var lineas = await db.LinPedidoVtas.AsNoTracking()
                .Where(l => l.Empresa == empresa && l.Número == pedido)
                .Select(l => new { l.Estado, l.Total })
                .ToListAsync().ConfigureAwait(false);
            datos.EstadosLineas = lineas.Select(l => l.Estado).ToList();
            datos.TotalSinFacturar = lineas
                .Where(l => l.Estado == Constantes.EstadosLineaVenta.PENDIENTE || l.Estado == Constantes.EstadosLineaVenta.EN_CURSO
                    || l.Estado == Constantes.EstadosLineaVenta.ALBARAN)
                .Sum(l => l.Total);
            datos.Prepagos = await db.Prepagos
                .Where(p => p.Empresa == empresa && p.Pedido == pedido && p.Factura == null)
                .Select(p => p.Importe)
                .DefaultIfEmpty(0)
                .SumAsync().ConfigureAwait(false);
            return datos;
        }
    }
}
