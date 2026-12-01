using NestoAPI.Models;
using System;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Carlos 30/10/26 (fin de mes) y 01/12/26 («Facturar lo servido»): facturar SOLO lo que está en albarán de un pedido «al completar»
    /// (MantenerJunto = 1, modo de facturación 2, también el que ponen los triggers por plazos distintos de la ficha). prdCrearFacturaVta
    /// se niega si le quedan líneas sin albarán («tiene marcado el servir junto…»), así que se le quita la marca para esa factura
    /// (<see cref="Quitar"/>, en memoria: se guarda con el rastro) y se le vuelve a poner después (<see cref="Restaurar"/>), también si la
    /// factura falla. Lo que queda en el pedido sigue con su modo tal como estaba. trgCabPedidoVtaModoFacturacion acompaña el bit
    /// (2 → 1 al quitar, 1 → 2 al poner) porque EF solo manda MantenerJunto. Una sola pieza para los dos procesos.
    /// </summary>
    public static class MantenerJuntoTemporal
    {
        /// <summary>Quita la marca EN MEMORIA (la guarda el SaveChanges del llamador). true si estaba puesta (hay que restaurarla).</summary>
        public static bool Quitar(CabPedidoVta pedido)
        {
            if (pedido == null || !pedido.MantenerJunto)
            {
                return false;
            }
            pedido.MantenerJunto = false;
            return true;
        }

        /// <summary>Vuelve a poner «al completar» (MantenerJunto) y lo guarda. Nunca lanza: devuelve un aviso si no se ha podido (y ELMAH).</summary>
        /// <param name="proceso">Para el registro en ELMAH («Fin de mes #727», «Facturar lo servido»).</param>
        public static string Restaurar(NVEntities db, string empresa, int numero, string proceso)
        {
            try
            {
                CabPedidoVta cabecera = db.CabPedidoVtas.FirstOrDefault(c => c.Empresa == empresa && c.Número == numero);
                if (cabecera != null && !cabecera.MantenerJunto)
                {
                    cabecera.MantenerJunto = true;
                    _ = db.SaveChanges();
                }
                return null;
            }
            catch (Exception ex)
            {
                string aviso = MensajeNoRestaurado(numero, ex.Message);
                ElmahHelper.Log(new Exception($"[{proceso}] {aviso}", ex));
                return aviso;
            }
        }

        internal static string MensajeNoRestaurado(int numero, string error)
            => $"Al pedido {numero} se le quitó «facturar al completar» para facturar lo albaraneado y no se le ha podido volver a poner ({error}): póngaselo a mano.";
    }
}
