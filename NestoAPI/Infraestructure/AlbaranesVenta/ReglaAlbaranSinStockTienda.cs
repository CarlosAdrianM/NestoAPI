using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.ValidadoresServirJunto;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.AlbaranesVenta
{
    /// <summary>
    /// Pedido 933820 (Carlos 23/12/26): en una tienda, con «Todo ahora, lo pendiente se entrega después», crear el albarán sin stock da stock
    /// negativo, porque ese modo solo actúa en el picking de Algete. LA REGLA (pura) de qué se le dice al usuario además del error: qué hacer.
    /// No cambia lo que se puede hacer.
    /// </summary>
    public static class ReglaAlbaranSinStockTienda
    {
        /// <summary>La guía, de usted; null si no es un pedido de UNA tienda con «Todo ahora» (o es una nota de entrega).</summary>
        public static string Guia(PedidoRecogerTienda pedido)
        {
            if (pedido == null || pedido.NotaEntrega || !Constantes.Pedidos.ModosFacturacion.EsTodoAhora(pedido.ModoFacturacion ?? 0))
            {
                return null;
            }
            // Las mismas líneas y el mismo almacén que exige «Pagar todo y servir lo que falta»
            List<string> almacenes = (pedido.Lineas ?? new List<LineaRecogerTienda>()).Where(ReglaRecogerTienda.LineaViva)
                .Select(l => l.Almacen?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (almacenes.Count != 1 || !TextosServirJuntoTienda.EsTienda(almacenes[0]))
            {
                return null;
            }
            string modo = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.TODO_AHORA_Y_LO_PENDIENTE_DESPUES);
            return $"En la tienda de {TextosServirJuntoTienda.Sede(almacenes[0])}, el modo «{modo}» no factura lo que no hay. Use «Pagar todo y servir lo que " +
                "falta» en el pedido y vuelva a crear el albarán: así se cobra y se factura todo, y lo que falta queda en una nota de entrega.";
        }
    }
}
