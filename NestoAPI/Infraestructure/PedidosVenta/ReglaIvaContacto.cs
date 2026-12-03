using NestoAPI.Models;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedido 929498 (MariaJose, 28/10/26): la plantilla de Nesto mandó IVA G21 con la entrega al contacto 1, que es de
    /// recargo de equivalencia (E52). La cabecera, las líneas y el correo salieron sin recargo y lo tuvo que arreglar
    /// Alfredo a mano. El régimen de IVA es del CONTACTO del pedido (cada contacto es una ficha con su IVA), así que al
    /// crear el pedido manda el de la ficha: si el cliente manda otro, se sustituye y se deja constancia en ELMAH para ver
    /// qué aplicación lo hace. Null (sin IVA) se respeta: es una decisión explícita del usuario (botón «Cambiar IVA»).
    ///
    /// EXCEPCIÓN (Carlos, Dirección, 03/12/26, caso 932434 de Nesto: «Sí, abrir la excepción»): los pedidos de Amazon en
    /// los que Amazon recauda el impuesto del destino llegan de Nesto (CanalesExternos, ReglaFiscalImpuestoRecaudadoAmazon)
    /// con «IM» (Reino Unido) o «EX» (Suiza, Noruega, resto) y el cliente genérico de Amazon tiene G21 en la ficha. Ese IVA
    /// se respeta SOLO si es «IM» o «EX», el pedido trae un prepago con <c>Origen = CANAL_EXTERNO</c> (lo pone Nesto en los
    /// prepagos de los canales externos desde el 01/12/26; es la marca de que el pedido lo crea la importación, no una
    /// persona) y quien lo crea no es un cliente de la tienda. Cualquier otro caso, como siempre.
    /// </summary>
    public static class ReglaIvaContacto
    {
        public const string IVA_IMPORTACION = "IM";
        public const string IVA_EXENTO = "EX";

        /// <summary>IVA de cabecera que pone Nesto cuando Amazon recauda el impuesto del destino.</summary>
        public static readonly IReadOnlyCollection<string> IVAS_IMPUESTO_RECAUDADO_POR_CANAL = new[] { IVA_IMPORTACION, IVA_EXENTO };

        /// <summary>
        /// La excepción del 03/12/26: ¿se respeta el IVA que trae el pedido aunque no sea el de la ficha? Solo «IM»/«EX» con un
        /// prepago de canal externo y sin token de cliente de la tienda.
        /// </summary>
        public static bool RespetaIvaDelCanalExterno(PedidoVentaDTO pedido, bool esClienteTienda)
        {
            if (pedido == null || esClienteTienda || string.IsNullOrWhiteSpace(pedido.iva))
            {
                return false;
            }
            string iva = pedido.iva.Trim();
            return IVAS_IMPUESTO_RECAUDADO_POR_CANAL.Any(i => string.Equals(i, iva, StringComparison.OrdinalIgnoreCase))
                && pedido.Prepagos != null
                && pedido.Prepagos.Any(p => p != null && OrigenesPrepago.Normalizar(p.Origen) == OrigenesPrepago.CANAL_EXTERNO);
        }

        /// <summary>Si hay que cambiar el IVA del pedido por el del contacto, lo cambia (y vacía ParametrosIva, que eran del
        /// otro régimen) y devuelve el que venía; null si no hay nada que cambiar.</summary>
        public static string Ajustar(PedidoVentaDTO pedido, string ivaContacto) => Ajustar(pedido, ivaContacto, false);

        /// <summary>Como <see cref="Ajustar(PedidoVentaDTO, string)"/>, con la excepción de los canales externos
        /// (<see cref="RespetaIvaDelCanalExterno"/>): entonces no cambia el IVA, pero vacía ParametrosIva si no eran de ese IVA
        /// (Nesto puede mandar los de la ficha) para que el POST cargue los buenos.</summary>
        public static string Ajustar(PedidoVentaDTO pedido, string ivaContacto, bool esClienteTienda)
        {
            if (RespetaIvaDelCanalExterno(pedido, esClienteTienda))
            {
                pedido.iva = pedido.iva.Trim().ToUpperInvariant();
                pedido.ParametrosIva = null; // el POST los vuelve a leer de ParametrosIVA para «IM»/«EX»
                return null;
            }
            if (pedido == null || string.IsNullOrWhiteSpace(pedido.iva) || string.IsNullOrWhiteSpace(ivaContacto))
            {
                return null;
            }
            string venia = pedido.iva.Trim();
            string ficha = ivaContacto.Trim();
            if (string.Equals(venia, ficha, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            pedido.iva = ficha;
            pedido.ParametrosIva = null; // el POST los vuelve a cargar para el IVA bueno
            return venia;
        }

        public static string MensajeElmah(PedidoVentaDTO pedido, string venia)
            => $"[IVA del contacto] El pedido del cliente {pedido?.cliente?.Trim()}/{pedido?.contacto?.Trim()} venía con IVA {venia} y la ficha del contacto tiene {pedido?.iva}: se graba con el de la ficha. Usuario {pedido?.Usuario}, origen {pedido?.origen}.";

        /// <summary>
        /// Con la excepción aplicada, el pedido tiene que salir SIN IVA (el impuesto ya lo ha cobrado Amazon): cada línea que no sea
        /// de texto necesita su combinación (IVA de cabecera, tipo de la línea) en ParametrosIVA y al 0 % (IVA y recargo). Si falta o
        /// lleva un porcentaje, el motivo (400, de usted) para no grabar un pedido con IVA de más o sin poder facturarse; null si todo
        /// está bien o si la excepción no se aplica.
        /// </summary>
        public static string MotivoIvaCanalExterno(PedidoVentaDTO pedido, IEnumerable<ParametrosIvaBase> parametrosIva, bool esClienteTienda)
        {
            if (!RespetaIvaDelCanalExterno(pedido, esClienteTienda) || pedido.Lineas == null)
            {
                return null;
            }
            string ivaCabecera = pedido.iva.Trim();
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas.Where(l => l != null && l.tipoLinea != Constantes.TiposLineaVenta.TEXTO))
            {
                string queLinea = $"La línea {linea.Producto?.Trim()}";
                string ivaLinea = linea.iva?.Trim();
                if (string.IsNullOrEmpty(ivaLinea))
                {
                    return $"{queLinea} del pedido del canal externo no tiene Tipo de IVA. Con el IVA {ivaCabecera} (el impuesto lo recauda Amazon) " +
                        $"las líneas tienen que ir con el tipo {IVA_EXENTO}. Avise a Informática.";
                }
                ParametrosIvaBase parametro = PorcentajesIvaLinea.Buscar(parametrosIva, ivaLinea);
                if (parametro == null)
                {
                    return $"{queLinea} del pedido del canal externo tiene el Tipo de IVA {ivaLinea}, pero la combinación {ivaCabecera} + {ivaLinea} " +
                        $"no está en los parámetros de IVA (ParametrosIVA) de la empresa {pedido.empresa?.Trim()}. Avise a Informática para que la dé de alta " +
                        "al 0 % y vuelva a crear el pedido.";
                }
                if (parametro.PorcentajeIvaProducto != 0 || parametro.PorcentajeRecargoEquivalencia != 0)
                {
                    return $"{queLinea} del pedido del canal externo saldría con IVA: la combinación {ivaCabecera} + {ivaLinea} de los parámetros de IVA " +
                        $"tiene un {parametro.PorcentajeIvaProducto * 100:0.##} % de IVA y un {parametro.PorcentajeRecargoEquivalencia * 100:0.##} % de recargo, " +
                        "y el impuesto de este pedido ya lo ha cobrado Amazon. Avise a Informática.";
                }
            }
            return null;
        }
    }
}
