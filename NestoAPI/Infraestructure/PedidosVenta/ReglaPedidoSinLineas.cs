using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Lo que la regla necesita de una línea (grabada o del DTO).</summary>
    public class LineaPedidoSinLineas
    {
        public int? TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public short Estado { get; set; }

        public static LineaPedidoSinLineas De(LinPedidoVta l) => l == null ? null
            : new LineaPedidoSinLineas { TipoLinea = l.TipoLinea, Producto = l.Producto, Texto = l.Texto, Estado = l.Estado };

        public static LineaPedidoSinLineas De(LineaPedidoVentaDTO l) => l == null ? null
            : new LineaPedidoSinLineas { TipoLinea = l.tipoLinea, Producto = l.Producto, Texto = l.texto, Estado = l.estado };
    }

    /// <summary>
    /// NestoAPI#538 (Carlos 11/12/26): un pedido que TENÍA alguna línea y se queda sin NINGUNA al modificarlo no se guarda vacío: se avisa
    /// (409 PEDIDO_SIN_LINEAS) y se ofrece borrarlo (el cliente repite el PUT con SiQuedaSinLineas = «Borrar»). Las líneas automáticas de
    /// portes y la comisión contra reembolso (cuentas 624 vivas) no cuentan: si solo quedan esas, el pedido está vacío. Las líneas de texto
    /// y los presupuestos cuentan como cualquier otra. No aplica a las notas de entrega, cobro o recogida ni a las llamadas internas (unir
    /// pedidos deja la ampliación vacía a propósito). PURA.
    /// </summary>
    public static class ReglaPedidoSinLineas
    {
        public const string ERROR_CODE = "PEDIDO_SIN_LINEAS";
        /// <summary>El valor de <see cref="PedidoVentaDTO.SiQuedaSinLineas"/> que pide borrar el pedido.</summary>
        public const string BORRAR = "Borrar";

        /// <summary>¿El cliente ha contestado «bórrelo»? (sin distinguir mayúsculas)</summary>
        public static bool PideBorrar(PedidoVentaDTO pedido) =>
            string.Equals(pedido?.SiQuedaSinLineas?.Trim(), BORRAR, StringComparison.OrdinalIgnoreCase);

        /// <summary>Línea automática de portes o de la comisión contra reembolso (cuenta 624, viva): no cuenta como línea del pedido.</summary>
        public static bool EsAutomatica(LineaPedidoSinLineas l) =>
            l != null && l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE && l.Producto != null && l.Producto.Trim().StartsWith("624")
            && l.Estado >= Constantes.EstadosLineaVenta.PRESUPUESTO && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO;

        public static bool Cuenta(LineaPedidoSinLineas l) => l != null && !EsAutomatica(l);

        /// <summary>Tenía alguna línea (sin contar las automáticas) y no le queda ninguna. Nota de entrega o llamada interna: nunca.</summary>
        public static bool SeQuedaSinLineas(IEnumerable<LineaPedidoSinLineas> antes, IEnumerable<LineaPedidoSinLineas> despues, bool esNotaEntrega, bool esLlamadaInterna)
        {
            if (esNotaEntrega || esLlamadaInterna)
            {
                return false;
            }
            return (antes ?? Enumerable.Empty<LineaPedidoSinLineas>()).Any(Cuenta)
                && !(despues ?? Enumerable.Empty<LineaPedidoSinLineas>()).Any(Cuenta);
        }

        /// <summary>
        /// Las líneas con las que quedaría el pedido tras el PUT, ANTES de tocar nada, con el mismo criterio que el bucle de líneas del PUT:
        /// una grabada se borra si no viene, o si viene a 0 y no lo estaba; una servida (albarán o factura) que no viene se conserva tal cual
        /// (EvaluarLineaProtegida); las nuevas (id 0) se añaden.
        /// </summary>
        public static List<LineaPedidoSinLineas> QuedanTrasElPut(PedidoVentaDTO pedido, IEnumerable<LinPedidoVta> grabadas)
        {
            List<LineaPedidoVentaDTO> vienen = (pedido?.Lineas ?? new List<LineaPedidoVentaDTO>()).Where(l => l != null).ToList();
            var quedan = new List<LineaPedidoSinLineas>();
            foreach (LinPedidoVta grabada in (grabadas ?? Enumerable.Empty<LinPedidoVta>()).Where(l => l != null))
            {
                LineaPedidoVentaDTO enviada = vienen.FirstOrDefault(l => l.id != 0 && l.id == grabada.Nº_Orden);
                bool seConserva = enviada == null
                    ? grabada.Estado >= Constantes.EstadosLineaVenta.ALBARAN
                    : !(enviada.Cantidad == 0 && grabada.Cantidad != 0);
                if (seConserva)
                {
                    quedan.Add(LineaPedidoSinLineas.De(grabada));
                }
            }
            quedan.AddRange(vienen.Where(l => l.EsLineaNueva).Select(LineaPedidoSinLineas.De));
            return quedan;
        }

        /// <summary>
        /// El 409 PEDIDO_SIN_LINEAS (nada guardado). Con <paramref name="motivoNoSePuedeBorrar"/> null, se puede borrar (details
        /// puedeBorrarse = true); si no, lo dice con el motivo de <see cref="ReglaBorrarPedidoVenta"/> (puedeBorrarse = false, motivo).
        /// </summary>
        public static NestoBusinessException Error(string empresa, int pedido, string motivoNoSePuedeBorrar)
        {
            bool puedeBorrarse = string.IsNullOrWhiteSpace(motivoNoSePuedeBorrar);
            string mensaje = $"El pedido {pedido} se quedaría sin ninguna línea y no se ha guardado. " + (puedeBorrarse
                ? "Si quiere anularlo, bórrelo; si no, deje al menos una línea."
                : $"Tampoco se puede borrar: {motivoNoSePuedeBorrar.Trim()}");
            ErrorContext contexto = new ErrorContext { ErrorCode = ERROR_CODE, Empresa = empresa?.Trim(), Pedido = pedido }
                .WithData("puedeBorrarse", puedeBorrarse);
            if (!puedeBorrarse)
            {
                contexto = contexto.WithData("motivo", motivoNoSePuedeBorrar.Trim());
            }
            return new NestoBusinessException(mensaje, contexto) { StatusCode = HttpStatusCode.Conflict };
        }
    }
}
