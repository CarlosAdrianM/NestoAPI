using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Picking
{
    public class LineaPedidoPicking
    {
        public int Id { get; set; }
        public int NumeroPedido { get; set; }
        /// <summary>NestoAPI#730: la empresa del pedido. Solo la rellena <see cref="Infraestructure.Stocks.ILectorRepartoStock"/>
        /// (para apartar las líneas del propio pedido al repartir uno solo); el picking no la usa.</summary>
        public string Empresa { get; set; }
        public byte TipoLinea { get; set; }
        public string Almacen { get; set; }
        public string Producto { get; set; }
        /// <summary>NestoAPI#918 (11/12/26): el texto de la línea, para reconocer la condonación de portes del club (misma cuenta que los portes).</summary>
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public int CantidadRecogida { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        public int CantidadReservada { get; set; }
        public DateTime FechaEntrega { get; set; }
        public bool EsSobrePedido { get; set; } = true;
        public bool Borrar { get; set; } = false;
        public DateTime FechaModificacion { get; set; }
        public bool EsPedidoEspecial { get; set; }
        /// <summary>
        /// NestoAPI#542: unidades que en esta pasada NO tienen stock y que, porque el pedido se factura «todo
        /// ahora», pasan a Recoger en vez de a pendiente. Lo pone GestorFacturarTodoAhora en memoria y lo
        /// escribe GeneradorPendientes en LinPedidoVta.Recoger si el pedido sale.
        /// </summary>
        public int CantidadARecoger { get; set; }
        /// <summary>NestoAPI#593 (c4): es la línea (−1) del cheque regalo de una campaña. Lo pone el rellenador.</summary>
        public bool EsChequeRegalo { get; set; }
        /// <summary>NestoAPI#593 (c4): suma para el mínimo del cheque regalo (producto no ficticio, sin los prefijos ni
        /// los grupos excluidos de la campaña). Solo se rellena en los pedidos que llevan cheque.</summary>
        public bool ComputaMinimoChequeRegalo { get; set; }
        /// <summary>NestoAPI#613: es la línea (−1) de un cupón de evento. Lo pone el rellenador.</summary>
        public bool EsCupon { get; set; }
        /// <summary>NestoAPI#613: suma para el mínimo del cupón (producto no ficticio y que no es curso). Solo en los pedidos con cupón.</summary>
        public bool ComputaMinimoCupon { get; set; }
        /// <summary>27/10/26 (Carlos): es una muestra (LinPedidoVta.SubGrupo = MMP, 100 % de descuento). Lo pone el rellenador
        /// y lo usa GestorMuestrasSinStock: una muestra sin stock no retiene el pedido ni se queda pendiente, se quita.</summary>
        public bool EsMuestra { get; set; }
        public decimal BaseImponibleEntrega {
            get
            {
                if (Cantidad != 0)
                {
                    return BaseImponible / Cantidad * CantidadReservada;
                }
                else
                {
                    return 0;
                }
            }
        }

        /// <summary>
        /// NestoAPI#314: total CON IVA (y recargo de equivalencia, que Total ya incluye) de lo que
        /// sale en esta tanda, prorrateado por la cantidad reservada igual que BaseImponibleEntrega.
        /// El aviso de picking lo usa para decir cuánto dinero tiene que preparar el cliente.
        /// </summary>
        public decimal TotalEntrega
        {
            get
            {
                return Cantidad != 0 ? Total / Cantidad * CantidadReservada : 0;
            }
        }

        /// <summary>
        /// NestoAPI#485: cuando el picking parte la línea en BD (lo reservado se queda en la fila
        /// original y el resto pasa a una fila nueva pendiente), esta línea tiene que reflejar la
        /// parte servida ENTERA: cantidad, base y total, que dividirLinea acaba de recalcular
        /// para esa fila. Antes solo se actualizaba la cantidad y el aviso con importe (#253/#314)
        /// prorrateaba la base de las 15 uds sobre 2 reservadas de 2: importe de 15 (pedido 925872).
        /// </summary>
        public void AjustarALineaServida(LinPedidoVta lineaServida)
        {
            Cantidad = CantidadReservada;
            if (lineaServida == null)
            {
                return;
            }
            BaseImponible = lineaServida.Base_Imponible;
            Total = lineaServida.Total;
        }
    }
}