using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// NestoAPI#915 (01/12/26): prdCrearFacturaVta no factura un pedido con MantenerJunto = 1 (modo de facturación «Al completar
    /// el pedido») al que le quedan líneas sin albarán, y lo dice así: «[WARNING] No se puede facturar porque tiene marcado el
    /// servir junto y hay líneas que no tienen el albarán creado». Es engañoso: «Servir junto» es el modo de SERVICIO; lo que
    /// bloquea es el modo de FACTURACIÓN. El procedimiento no se toca: la API traduce el mensaje (CrearFactura y Facturar rutas).
    /// Pura: sin BD.
    /// </summary>
    public static class ReglaBloqueoModoFacturacion
    {
        public const string CODIGO = "FACTURACION_AL_COMPLETAR_CON_PENDIENTES";

        /// <summary>El trozo del mensaje del procedimiento que lo identifica.</summary>
        internal const string FRASE_PROCEDIMIENTO = "tiene marcado el servir junto";

        /// <summary>¿Es el mensaje del procedimiento que bloquea por «Al completar el pedido»?</summary>
        public static bool EsBloqueoAlCompletar(string mensajeProcedimiento)
            => mensajeProcedimiento != null && mensajeProcedimiento.IndexOf(FRASE_PROCEDIMIENTO, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Las líneas que bloquean: las que el procedimiento mira (estado menor que albarán).</summary>
        public static int LineasSinAlbaran(IEnumerable<LinPedidoVta> lineas)
            => (lineas ?? Enumerable.Empty<LinPedidoVta>()).Count(l => l != null && l.Estado < Constantes.EstadosLineaVenta.ALBARAN);

        /// <summary>
        /// Lo que ve el usuario. Con el número de líneas sin albarán si se sabe (mayor que 0); si no, genérico.
        /// </summary>
        public static string Mensaje(int? lineasSinAlbaran)
        {
            string alCompletar = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR);
            string porEntregas = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS);
            string quedan = lineasSinAlbaran == 1
                ? "le queda 1 línea sin albarán"
                : lineasSinAlbaran > 1
                    ? $"le quedan {lineasSinAlbaran} líneas sin albarán"
                    : "le quedan líneas sin albarán";
            return $"No se puede facturar todavía: el pedido está en modo de facturación «{alCompletar}» y {quedan}. " +
                $"Para facturar solo lo servido, cambie el modo de facturación a «{porEntregas}».";
        }
    }
}
