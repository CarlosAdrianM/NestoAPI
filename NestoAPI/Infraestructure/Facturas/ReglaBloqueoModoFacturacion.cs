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

        /// <summary>El nombre del botón o la acción que factura lo que ya está en albarán (POST api/Facturas/FacturarLoServido).</summary>
        public const string FACTURAR_LO_SERVIDO = "Facturar lo servido";

        /// <summary>
        /// Lo que ve el usuario. Con el número de líneas sin albarán si se sabe (mayor que 0); si no, genérico.
        /// Carlos 01/12/26: el camino que se ofrece es el real. Con plazos de pago distintos de los de la ficha «Por entregas» no se
        /// puede elegir (<see cref="PedidosVenta.ModosFacturacionPermitidos"/>), así que solo se recomienda cuando se sabe que está
        /// permitido (<paramref name="porEntregasPermitido"/>). Quien tiene el permiso <c>PermitirFacturarLoServido</c> puede facturar
        /// lo servido él mismo; los demás se lo piden a Facturación.
        /// </summary>
        /// <param name="puedeFacturarLoServido">El usuario tiene el permiso PermitirFacturarLoServido.</param>
        /// <param name="porEntregasPermitido">Se sabe que el pedido puede pasar a «Por entregas» (false si no se sabe).</param>
        public static string Mensaje(int? lineasSinAlbaran, bool puedeFacturarLoServido = false, bool porEntregasPermitido = false)
        {
            string alCompletar = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR);
            string porEntregas = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS);
            string quedan = lineasSinAlbaran == 1
                ? "le queda 1 línea sin albarán"
                : lineasSinAlbaran > 1
                    ? $"le quedan {lineasSinAlbaran} líneas sin albarán"
                    : "le quedan líneas sin albarán";
            string camino;
            if (puedeFacturarLoServido)
            {
                camino = porEntregasPermitido
                    ? $"Para facturar solo lo servido, puede usar «{FACTURAR_LO_SERVIDO}» o cambiar el modo de facturación a «{porEntregas}»."
                    : $"Para facturar solo lo servido, puede usar «{FACTURAR_LO_SERVIDO}».";
            }
            else
            {
                camino = porEntregasPermitido
                    ? $"Para facturar solo lo servido, cambie el modo de facturación a «{porEntregas}» o pídaselo a Facturación («{FACTURAR_LO_SERVIDO}»)."
                    : $"Para facturar solo lo servido, pídaselo a Facturación («{FACTURAR_LO_SERVIDO}»).";
            }
            return $"No se puede facturar todavía: el pedido está en modo de facturación «{alCompletar}» y {quedan}. {camino}";
        }

        /// <summary>
        /// ¿Se puede pasar el pedido a «Por entregas»? La regla de <see cref="PedidosVenta.ModosFacturacionPermitidos"/>: con unos plazos
        /// que no son de la ficha (salvo contado, CR y fin de mes) se factura de una vez. <paramref name="plazosSonDeLaFicha"/> null = no
        /// se sabe: entonces solo es seguro si los plazos no exigen una sola factura ni siendo de fuera de la ficha.
        /// </summary>
        public static bool PorEntregasPermitido(CabPedidoVta pedido, bool? plazosSonDeLaFicha)
        {
            if (pedido == null || pedido.NotaEntrega)
            {
                return false;
            }
            return !PedidosVenta.ModosFacturacionPermitidos.PlazosExigenUnaSolaFactura(pedido.PlazosPago, pedido.Periodo_Facturacion,
                plazosSonDeLaFicha == true);
        }
    }
}
