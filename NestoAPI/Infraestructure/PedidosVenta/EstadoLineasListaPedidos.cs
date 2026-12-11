using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 1551 (Paloma, aprobada por Carlos 02/12/26): en la lista de pedidos de la ficha del cliente, sin abrir cada pedido,
    /// el estado de sus líneas («Estado») y el día en que salió lo ya servido («Salió»), siguiendo una sola línea por pedido. La regla
    /// es pura: recibe los recuentos (sacados en la misma consulta agregada por pedido de la lista) y los días de albarán, y compone los
    /// textos, para que valgan igual a Nesto que a cualquier otro cliente de la API.
    /// <list type="bullet">
    /// <item>Estado: si todas las líneas están igual, su nombre («Facturado», «Albarán», «En curso», «Pendiente», «Nota de entrega»,
    /// «Presupuesto»); si hay mezcla, de más avanzado a menos con el número de líneas: «Facturado (15) · En curso (1) · Pendiente (1)».</item>
    /// <item>Salió: la fecha de ALBARÁN de las líneas en estado 2 o 4 (y, en una nota de entrega, el día en que se procesó). Un día: «27/11/26»; varios: «27/11 y 01/12» (más de tres: los dos
    /// primeros, «…» y el último); nada servido: vacío. El detalle por día va aparte para el tooltip («27/11/26: 15 líneas · 01/12/26: 1 línea»).</item>
    /// <item>Solo cuentan las líneas reales del pedido: las de texto no.</item>
    /// <item>Sugerencia 1665 (Paloma, aprobada por Carlos 11/12/26): una nota de entrega no tiene albarán. Sus líneas ya procesadas
    /// (estado −2, NOTA_ENTREGA) salieron el día en que se procesó la nota: la fecha de su fila en NotasEntrega, la que escribe
    /// <c>ServicioNotasEntrega</c> al pasarlas a −2 (Facturar rutas, el picking o la etiqueta con nota, «Entregar ahora», la recogida
    /// del vendedor). Sin esa fila no se inventa nada; las líneas de una nota que aún no ha salido (en curso o pendientes) no cuentan.
    /// Ver <see cref="FechaSalida"/>.</item>
    /// </list>
    /// </summary>
    public static class EstadoLineasListaPedidos
    {
        public const string SEPARADOR = " · ";

        /// <summary>
        /// El día en que salió una línea, o null si no ha salido: albarán o factura (2 o 4) → su fecha de albarán; nota de entrega ya
        /// procesada (−2) → la fecha de su fila en NotasEntrega (sugerencia 1665); cualquier otro estado → null.
        /// </summary>
        public static DateTime? FechaSalida(int estado, DateTime? fechaAlbaran, DateTime? fechaNotaEntrega)
        {
            if (estado == Constantes.EstadosLineaVenta.ALBARAN || estado == Constantes.EstadosLineaVenta.FACTURA)
            {
                return fechaAlbaran;
            }
            return estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA ? fechaNotaEntrega : null;
        }

        private static readonly CultureInfo Cultura = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>De más avanzado a menos.</summary>
        private static readonly (int Estado, string Nombre)[] Estados =
        {
            (Constantes.EstadosLineaVenta.FACTURA, "Facturado"),
            (Constantes.EstadosLineaVenta.ALBARAN, "Albarán"),
            (Constantes.EstadosLineaVenta.EN_CURSO, "En curso"),
            (Constantes.EstadosLineaVenta.PENDIENTE, "Pendiente"),
            (Constantes.EstadosLineaVenta.NOTA_ENTREGA, "Nota de entrega"),
            (Constantes.EstadosLineaVenta.PRESUPUESTO, "Presupuesto")
        };

        public static string TextoEstado(RecuentoEstadosLineasDTO recuento)
        {
            if (recuento == null)
            {
                return string.Empty;
            }
            List<(string Nombre, int Lineas)> conLineas = Estados
                .Select(e => (e.Nombre, Lineas: recuento.De(e.Estado)))
                .Where(e => e.Lineas > 0)
                .ToList();
            if (conLineas.Count == 0)
            {
                return string.Empty;
            }
            return conLineas.Count == 1
                ? conLineas[0].Nombre
                : string.Join(SEPARADOR, conLineas.Select(e => $"{e.Nombre} ({e.Lineas})"));
        }

        public static string TextoSalio(IEnumerable<DiaSalidaPedidoDTO> dias)
        {
            List<DateTime> fechas = Ordenados(dias).Select(d => d.fecha.Date).ToList();
            if (fechas.Count == 0)
            {
                return string.Empty;
            }
            if (fechas.Count == 1)
            {
                return fechas[0].ToString("dd/MM/yy", Cultura);
            }
            List<string> cortas = fechas.Select(f => f.ToString("dd/MM", Cultura)).ToList();
            if (cortas.Count > 3)
            {
                return $"{cortas[0]}, {cortas[1]}, … y {cortas[cortas.Count - 1]}";
            }
            return string.Join(", ", cortas.Take(cortas.Count - 1)) + " y " + cortas[cortas.Count - 1];
        }

        public static string DetalleSalio(IEnumerable<DiaSalidaPedidoDTO> dias)
            => string.Join(SEPARADOR, Ordenados(dias)
                .Select(d => $"{d.fecha.ToString("dd/MM/yy", Cultura)}: {d.lineas} {(d.lineas == 1 ? "línea" : "líneas")}"));

        /// <summary>Junta los días repetidos (la misma fecha con distinta hora) y los ordena; fuera los días sin líneas.</summary>
        public static List<DiaSalidaPedidoDTO> Ordenados(IEnumerable<DiaSalidaPedidoDTO> dias)
            => (dias ?? Enumerable.Empty<DiaSalidaPedidoDTO>())
                .Where(d => d != null && d.lineas > 0)
                .GroupBy(d => d.fecha.Date)
                .OrderBy(g => g.Key)
                .Select(g => new DiaSalidaPedidoDTO { fecha = g.Key, lineas = g.Sum(d => d.lineas) })
                .ToList();

        /// <summary>Pone los datos crudos y los tres textos en el resumen del pedido.</summary>
        public static void Rellenar(ResumenPedidoVentaDTO resumen, RecuentoEstadosLineasDTO recuento, IEnumerable<DiaSalidaPedidoDTO> dias)
        {
            if (resumen == null)
            {
                return;
            }
            resumen.lineasPorEstado = recuento ?? new RecuentoEstadosLineasDTO();
            resumen.diasSalida = Ordenados(dias);
            resumen.textoEstado = TextoEstado(resumen.lineasPorEstado);
            resumen.textoSalio = TextoSalio(resumen.diasSalida);
            resumen.detalleSalio = DetalleSalio(resumen.diasSalida);
        }
    }
}
