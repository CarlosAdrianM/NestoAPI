using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Models.Picking
{
    public class GestorReservasStock
    {
        
        public static void Reservar(List<StockProducto> stocks, List<PedidoPicking> candidatos, List<LineaPedidoPicking> todasLasLineas)
        {
            // Excluimos las notas de entrega, porque los ya facturados los metemos como pedido normal
            List<LineaPedidoPicking> lineas = AdjudicacionPorAntiguedad.Ordenar(candidatos.Where(c => !c.EsNotaEntrega).SelectMany(l => l.Lineas)).ToList();

            foreach (LineaPedidoPicking linea in todasLasLineas.Where(l=> l.Cantidad != 0 && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)) // no pongo > 0 por las bonificaciones
            {
                int cantidadReservadaTienda = 0;
                StockProducto stock = stocks.Where(s => s.Producto == linea.Producto).SingleOrDefault();
                if ((linea.Almacen == Constantes.Productos.ALMACEN_TIENDA || linea.Almacen == Constantes.Almacenes.ALCOBENDAS)&& stock.StockTienda > 0)
                {
                    if (stock.StockTienda >= linea.Cantidad)
                    {
                        linea.CantidadReservada = linea.Cantidad;
                    } else
                    {
                        linea.CantidadReservada = stock.StockTienda;
                    }
                    stock.StockTienda -= linea.CantidadReservada;
                    cantidadReservadaTienda = linea.CantidadReservada;
                } 
                if (linea.CantidadReservada != linea.Cantidad)
                {                    
                    linea.CantidadReservada += linea.Cantidad - linea.CantidadReservada > stock.StockDisponible ? stock.StockDisponible : linea.Cantidad - linea.CantidadReservada;
                    stock.StockDisponible -= linea.CantidadReservada - cantidadReservadaTienda;
                }

                if (lineas.SingleOrDefault(l => l.Id == linea.Id) != null)
                {
                    lineas.SingleOrDefault(l => l.Id == linea.Id).CantidadReservada = linea.CantidadReservada;
                }
            }

            // Si es cuenta contable o línea de texto que no sea pedido especial, asignamos toda la cantidad
            foreach (LineaPedidoPicking linea in lineas.Where(l => l.Cantidad != 0 && (l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE || (l.TipoLinea == Constantes.TiposLineaVenta.TEXTO && !l.EsPedidoEspecial) || l.TipoLinea == Constantes.TiposLineaVenta.INMOVILIZADO)))
            {
                linea.CantidadReservada = linea.Cantidad;
            }

            // Miramos las notas de entrega, para asignar las cuentas contables
            List<LineaPedidoPicking> lineasContables = AdjudicacionPorAntiguedad.Ordenar(candidatos.Where(c => c.EsNotaEntrega).SelectMany(l => l.Lineas)).ToList();
            // Si es cuenta contable o línea de texto que no sea pedido especial, asignamos toda la cantidad
            foreach (LineaPedidoPicking lineaContable in lineasContables.Where(l => l.Cantidad != 0 && (l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE || (l.TipoLinea == Constantes.TiposLineaVenta.TEXTO && !l.EsPedidoEspecial))))
            {
                lineaContable.CantidadReservada = lineaContable.Cantidad;
            }
        }

        /// <summary>
        /// NestoAPI#593 (c4), pedido servido por partes (decisión del tablero): el cheque regalo se descuenta en la entrega
        /// con la que lo entregado del pedido SUPERA el mínimo de la campaña (base computable: sin cuentas contables,
        /// ficticios, «PACK 26» ni peluquería). Lo entregado = lo ya albaranado o facturado, más lo que tiene picking de
        /// una pasada anterior, más lo que sale en esta (lo reservado y, en «facturar todo ahora», lo que pasa a Recoger,
        /// que también se factura ahora). Si no lo supera, la línea −1 sale de este picking y se queda en el pedido como
        /// estaba, para la siguiente entrega; si el pedido nunca llega, el cheque no se descuenta. Si lo supera, sale
        /// entera aunque esta entrega sea pequeña: su factura puede quedar en negativo.
        ///
        /// <para>Hasta ahora una línea con cantidad −1 se reservaba siempre en el primer picking (Reservar la da por
        /// servida porque no necesita stock). Va DESPUÉS de BorrarLineasQueNoDebenSalir y de GestorFacturarTodoAhora,
        /// para mirar solo lo que de verdad sale, y ANTES de decidir qué pedidos salen, para que el prepago y los portes
        /// vean la entrega sin el cheque cuando no toca.</para>
        /// </summary>
        public static void ReservarChequesRegalo(List<PedidoPicking> candidatos)
        {
            foreach (PedidoPicking pedido in candidatos.Where(p => !p.EsNotaEntrega && p.ChequeRegalo != null && p.Lineas != null))
            {
                if (!pedido.Lineas.Any(l => l.EsChequeRegalo))
                {
                    continue;
                }
                decimal entregado = pedido.ChequeRegalo.BaseComputableYaEntregada
                    + pedido.Lineas.Where(l => l.ComputaMinimoChequeRegalo && !l.EsChequeRegalo).Sum(BaseComputableQueSale);
                pedido.ChequeRegalo.BaseComputableConEstaEntrega = entregado;
                if (entregado > pedido.ChequeRegalo.MinimoCanje)
                {
                    foreach (LineaPedidoPicking cheque in pedido.Lineas.Where(l => l.EsChequeRegalo))
                    {
                        cheque.CantidadReservada = cheque.Cantidad;
                    }
                    pedido.ChequeRegalo.Retenido = false;
                }
                else
                {
                    _ = pedido.Lineas.RemoveAll(l => l.EsChequeRegalo);
                    pedido.ChequeRegalo.Retenido = true;
                }
            }
        }

        /// <summary>
        /// NestoAPI#613: la línea (−1) del cupón de evento solo sale en la entrega con la que lo entregado del pedido LLEGA al
        /// pedido mínimo del cupón (el doble, IVA incluido, solo productos que computan: ni cursos ni cuentas contables). Si no
        /// llega, sale de este picking y se queda en el pedido para la siguiente entrega: así un pedido servido por partes nunca
        /// factura el cupón contra una primera entrega pequeña. Mismo patrón que <see cref="ReservarChequesRegalo"/>.
        /// </summary>
        public static void ReservarCupones(List<PedidoPicking> candidatos)
        {
            foreach (PedidoPicking pedido in candidatos.Where(p => !p.EsNotaEntrega && p.Cupon != null && p.Lineas != null))
            {
                if (!pedido.Lineas.Any(l => l.EsCupon))
                {
                    continue;
                }
                decimal entregado = pedido.Cupon.TotalComputableYaEntregado
                    + pedido.Lineas.Where(l => l.ComputaMinimoCupon && !l.EsCupon).Sum(TotalQueSale);
                pedido.Cupon.TotalComputableConEstaEntrega = entregado;
                if (Math.Round(entregado, 2, MidpointRounding.AwayFromZero) >= pedido.Cupon.PedidoMinimo)
                {
                    foreach (LineaPedidoPicking cupon in pedido.Lineas.Where(l => l.EsCupon))
                    {
                        cupon.CantidadReservada = cupon.Cantidad;
                    }
                    pedido.Cupon.Retenido = false;
                }
                else
                {
                    _ = pedido.Lineas.RemoveAll(l => l.EsCupon);
                    pedido.Cupon.Retenido = true;
                }
            }
        }

        /// <summary>
        /// NestoAPI#613: la parte del total (IVA incluido) de la línea que sale (y se factura) en esta pasada. Lo que sale
        /// es lo reservado más TODO lo recogido (<see cref="LineaPedidoPicking.CantidadRecogida"/>): lo que ya estaba «a
        /// recoger» de una pasada anterior se factura con este albarán, y CantidadRecogida ya incluye lo que
        /// <see cref="GestorFacturarTodoAhora"/> pasa a recoger en esta (por eso no se suma CantidadARecoger, que lo
        /// contaría dos veces). Incidencia 1129, pedido 930110 (09/11/26). Igual que <see cref="BaseComputableQueSale"/>.
        /// </summary>
        internal static decimal TotalQueSale(LineaPedidoPicking linea)
        {
            int unidadesLinea = linea.Cantidad + linea.CantidadRecogida;
            int unidadesQueSalen = linea.CantidadReservada + linea.CantidadRecogida;
            if (unidadesLinea == 0 || unidadesQueSalen == 0)
            {
                return 0;
            }
            return linea.Total * unidadesQueSalen / unidadesLinea;
        }

        /// <summary>
        /// NestoAPI#593: la parte de la base de la línea que sale (y se factura) en esta pasada: lo reservado más TODO lo
        /// recogido. Una línea que pasó a «a recoger» (producto en carpeta, #542) en una pasada anterior y ya no tiene
        /// picking llega con Cantidad 0 y CantidadRecogida &gt; 0; Reservar no la toca, pero esas unidades se facturan con
        /// este albarán, así que cuentan para el mínimo del cheque (incidencia 1129, pedido 930110, 09/11/26: se contaron
        /// 267,78 − 122,10 y el cheque se retuvo). CantidadRecogida ya incluye lo que <see cref="GestorFacturarTodoAhora"/>
        /// pasa a recoger en esta pasada, así que no se suma CantidadARecoger (lo contaría dos veces).
        /// </summary>
        internal static decimal BaseComputableQueSale(LineaPedidoPicking linea)
        {
            int unidadesLinea = linea.Cantidad + linea.CantidadRecogida;
            int unidadesQueSalen = linea.CantidadReservada + linea.CantidadRecogida;
            if (unidadesLinea == 0 || unidadesQueSalen == 0)
            {
                return 0;
            }
            return linea.BaseImponible * unidadesQueSalen / unidadesLinea;
        }

        public static void BorrarLineasQueNoDebenSalir(List<PedidoPicking> candidatos, DateTime fechaPicking)
        {
            BorrarLineasEntregaFutura(candidatos, fechaPicking);
            BorrarLineasTextoSinOtroProducto(candidatos);
        }

        private static void BorrarLineasEntregaFutura(List<PedidoPicking> candidatos, DateTime fechaPicking)
        {
            foreach (PedidoPicking pedido in candidatos)
            {
                // NestoAPI#608: se apunta la primera, para poder decir cuándo sale si se queda sin nada.
                // Carlos 21/12/26: en los pedidos con día de reparto por nuestra ruta, con la fecha que CUENTA (una línea del jueves
                // 24/12 entra el miércoles 23/12 si la ruta de ese jueves se ha adelantado). Sin excepciones, la misma fecha.
                DayOfWeek? diaRuta = GestorRutaInternaPicking.DiaReparto(pedido);
                List<LineaPedidoPicking> futuras = pedido.Lineas.Where(l => (diaRuta.HasValue
                    ? CalendarioRutasDia.FechaQueCuenta(diaRuta.Value, l.FechaEntrega, GestorFestivos.EsFestivoRepartoPropio)
                    : l.FechaEntrega) > fechaPicking).ToList();
                if (futuras.Count > 0)
                {
                    pedido.PrimeraEntregaFuturaQuitada = futuras.Min(l => l.FechaEntrega);
                }
                pedido.Lineas.RemoveAll(l => futuras.Contains(l));
            }
        }

        private static void BorrarLineasTextoSinOtroProducto(List<PedidoPicking> candidatos)
        {
            foreach (PedidoPicking pedido in candidatos.Where(c => !c.EsNotaEntrega))
            {
                foreach (LineaPedidoPicking linea in pedido.Lineas.Where(l => l.TipoLinea == Constantes.TiposLineaVenta.TEXTO))
                {
                    linea.Borrar = pedido.Lineas.FirstOrDefault(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.CantidadReservada > 0) == null;
                }
                pedido.Lineas.RemoveAll(l => l.Borrar);
            }
        }
    }
}