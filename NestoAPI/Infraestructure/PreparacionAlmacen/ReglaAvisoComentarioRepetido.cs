using System;
using System.Collections.Generic;
using System.Globalization;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// Sugerencia 1696 (Manuel, 16/12/26): el comentario de picking de la cabecera (CabPedidoVta.ComentarioPicking) se vuelve a imprimir en
    /// cada entrega del pedido, así que en la segunda el preparador puede mandar otra vez lo que ya se mandó («meter un regalo», «enviar el
    /// catálogo»). Si el pedido ya tuvo una entrega anterior, junto al comentario: «Este comentario ya salió en la entrega del 25/11.
    /// Compruebe si ya se envió.» NO dice que se ignore: puede que aquello no estuviera en el almacén la primera vez y haya que mandarlo ahora.
    ///
    /// <para>Siempre que haya entrega anterior: no se puede saber de forma fiable y barata si el comentario se escribió después (Nesto
    /// viejo no deja rastro y en Modificaciones solo está el JSON entero de cada PUT). LA regla para el papel y para Ariadna.</para>
    /// </summary>
    public static class ReglaAvisoComentarioRepetido
    {
        /// <summary>El texto del aviso, o null si no hay comentario o no hubo entrega anterior.</summary>
        /// <param name="tieneEntregaAnterior">El pedido ya tuvo una entrega en otro picking (<see cref="PedidosVenta.ReglaEntregaAnterior"/>).</param>
        /// <param name="fechaUltimaEntrega">La de la última entrega anterior; null si la línea no tiene fecha (se dice sin fecha).</param>
        public static string Texto(string comentario, bool tieneEntregaAnterior, DateTime? fechaUltimaEntrega)
        {
            if (string.IsNullOrWhiteSpace(comentario) || !tieneEntregaAnterior)
            {
                return null;
            }
            string cuando = fechaUltimaEntrega.HasValue
                ? "en la entrega del " + fechaUltimaEntrega.Value.ToString("dd/MM", CultureInfo.InvariantCulture)
                : "en una entrega anterior";
            return $"Este comentario ya salió {cuando}. Compruebe si ya se envió.";
        }

        /// <summary>Con lo leído por <see cref="PedidosVenta.ReglaEntregaAnterior.LeerUltimasEntregasAsync"/> (pedido → fecha).</summary>
        public static string Texto(string comentario, int pedido, IReadOnlyDictionary<int, DateTime?> ultimasEntregas)
        {
            if (ultimasEntregas == null || !ultimasEntregas.TryGetValue(pedido, out DateTime? fecha))
            {
                return null;
            }
            return Texto(comentario, true, fecha);
        }
    }
}
