using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Models.Picking
{
    public interface IRellenadorPickingService
    {
        List<PedidoPicking> Rellenar();
        List<PedidoPicking> Rellenar(List<Ruta> rutas);
        List<PedidoPicking> Rellenar(string cliente);
        List<PedidoPicking> Rellenar(string empresa, int numeroPedido);
        /// <summary>Picking «solo online» (30/12/26): los de <see cref="Rellenar()"/> cuyas líneas vivas de producto son todas de esas formas de venta.</summary>
        List<PedidoPicking> RellenarOnline(ICollection<string> formasVentaOnline);
        /// <summary>Tandas (30/12/26): exactamente esos pedidos (los que sigan existiendo), sin añadir ninguno más.</summary>
        List<PedidoPicking> Rellenar(List<Infraestructure.Picking.Tandas.ClavePedido> claves);
        List<LineaPedidoPicking> RellenarTodasLasLineas(List<PedidoPicking> candidatos);
    }
}
