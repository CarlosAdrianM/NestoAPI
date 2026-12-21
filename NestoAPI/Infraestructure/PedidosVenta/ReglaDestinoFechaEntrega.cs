using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1745 (Alberto Sancho, 21/12/26): un pedido de Algete con «Recoge en tienda» marcada decía a la vez «Se entrega a la
    /// agencia hoy». LA REGLA (pura) de a dónde va el pedido cuando sale, para la fecha de entrega (NestoAPI#606):
    /// <list type="bullet">
    /// <item>Ruta de recogida (AM, ALC, REI, <see cref="TiendasRecogida.EsRutaDeRecogida"/>) → «Recogida», en el almacén de esa tienda.</item>
    /// <item>Con día de reparto o ruta propia → «NuestraRuta» (el mismo criterio que el motor, NestoAPI#764 y #588).</item>
    /// <item>Lo demás → «Agencia».</item>
    /// </list>
    /// En la plantilla el pedido aún no tiene la ruta de recogida (la pone la API al grabar): con la marca <c>RecogeEnTienda</c> = true
    /// se calcula como lo guardará (<see cref="RutaParaCalcular"/>).
    /// </summary>
    public static class ReglaDestinoFechaEntrega
    {
        public static string Destino(string ruta, bool porNuestraRuta)
        {
            if (TiendasRecogida.EsRutaDeRecogida(ruta))
            {
                return FechaEntregaAgenciaDTO.DESTINO_RECOGIDA;
            }
            return porNuestraRuta ? FechaEntregaAgenciaDTO.DESTINO_NUESTRA_RUTA : FechaEntregaAgenciaDTO.DESTINO_AGENCIA;
        }

        /// <summary>Con «Recogida», el almacén de la tienda (ALG, ALC, REI); null en los demás.</summary>
        public static string AlmacenRecogida(string ruta)
        {
            if (!TiendasRecogida.EsRutaDeRecogida(ruta))
            {
                return null;
            }
            string limpia = ruta.Trim();
            return TiendasRecogida.Todas.First(t => string.Equals(t.Ruta, limpia, StringComparison.OrdinalIgnoreCase)).Almacen;
        }

        /// <summary>«Algete», «Alcobendas» o «Reina», para las frases del motivo.</summary>
        public static string NombreTienda(string almacen)
        {
            switch (almacen?.Trim().ToUpperInvariant())
            {
                case Constantes.Almacenes.ALGETE: return "Algete";
                case Constantes.Almacenes.ALCOBENDAS: return "Alcobendas";
                case Constantes.Almacenes.REINA: return "Reina";
                default: return string.IsNullOrWhiteSpace(almacen) ? "la tienda" : almacen.Trim();
            }
        }

        /// <summary>
        /// La ruta con la que se calcula la fecha de la plantilla: con la casilla marcada (<paramref name="recogeEnTienda"/> = true),
        /// la de recogida del almacén del pedido, como al grabar (<see cref="RecogeEnTienda.AlCrear"/>); si no, la que trae.
        /// </summary>
        public static string RutaParaCalcular(string ruta, bool? recogeEnTienda, IEnumerable<LineaPedidoVentaDTO> lineas)
        {
            if (recogeEnTienda != true)
            {
                return ruta;
            }
            string almacen = RecogeEnTienda.AlmacenDelPedido(lineas, out _);
            return TiendasRecogida.Buscar(almacen)?.Ruta ?? ruta;
        }
    }
}
