using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1673 (Carlos, Dirección, 21/12/26): un pedido de un canal externo (la tienda online, Amazon, Miravia…) no se puede importar
    /// dos veces mientras el primero siga vivo en Nesto (su cabecera existe, tenga o no líneas); si el primero se borró, sí. Caso real: el
    /// pedido OLQKFLPZS de la tienda se importó a las 10:07 como 933080 (con otro cliente) y a las 10:53 como 933097, cada uno con su prepago
    /// automático del MISMO cobro con tarjeta. Se corta en el POST con un 409 <see cref="ERROR_CODE"/>, sin opción de confirmar. PURA.
    /// <para>La referencia del canal es lo que el canal escribe al principio de los comentarios (la primera línea). Solo se reconoce cuando
    /// el pedido viene de verdad de un canal externo, para que un pedido tecleado a mano nunca caiga en la regla: ver
    /// <see cref="ReferenciaCanal"/>.</para>
    /// </summary>
    public static class ReglaPedidoCanalYaImportado
    {
        public const string ERROR_CODE = "PEDIDO_CANAL_YA_IMPORTADO";

        /// <summary>Hasta cuántos meses atrás se busca el pedido ya importado (por la fecha del pedido).</summary>
        public const int MESES_BUSQUEDA = 12;

        public const int LONGITUD_MINIMA = 6;
        public const int LONGITUD_MAXIMA = 40;

        /// <summary>Formato de la referencia de PrestaShop: 9 letras mayúsculas.</summary>
        private static readonly Regex REFERENCIA_PRESTASHOP = new Regex("^[A-Z]{9}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// La referencia del canal externo del pedido, o null. Hay referencia si la PRIMERA línea no vacía de los comentarios (sin espacios
        /// alrededor) es un único token sin espacios de <see cref="LONGITUD_MINIMA"/> a <see cref="LONGITUD_MAXIMA"/> caracteres y además:
        /// (a) el pedido trae algún prepago con origen <see cref="OrigenesPrepago.CANAL_EXTERNO"/>, o (b) tiene líneas, todas con forma de
        /// venta de la tienda online, y el token son exactamente 9 letras mayúsculas (referencia de PrestaShop).
        /// </summary>
        public static string ReferenciaCanal(PedidoVentaDTO pedido)
        {
            string token = PrimeraLinea(pedido?.comentarios);
            if (token == null || token.Length < LONGITUD_MINIMA || token.Length > LONGITUD_MAXIMA || token.Any(char.IsWhiteSpace))
            {
                return null;
            }
            bool prepagoCanalExterno = pedido.Prepagos != null && pedido.Prepagos
                .Any(p => p != null && OrigenesPrepago.Normalizar(p.Origen) == OrigenesPrepago.CANAL_EXTERNO);
            if (prepagoCanalExterno)
            {
                return token;
            }
            List<LineaPedidoVentaDTO> lineas = pedido.Lineas?.Where(l => l != null).ToList() ?? new List<LineaPedidoVentaDTO>();
            bool todasDeTiendaOnline = lineas.Count > 0
                && lineas.All(l => string.Equals(l.formaVenta?.Trim(), Constantes.FormasVenta.TIENDA_ONLINE, StringComparison.Ordinal));
            return todasDeTiendaOnline && REFERENCIA_PRESTASHOP.IsMatch(token) ? token : null;
        }

        private static string PrimeraLinea(string comentarios)
        {
            if (string.IsNullOrWhiteSpace(comentarios))
            {
                return null;
            }
            return comentarios.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None)
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0);
        }

        /// <summary>Desde qué fecha se busca el pedido ya importado.</summary>
        public static DateTime Desde(DateTime hoy) => hoy.Date.AddMonths(-MESES_BUSQUEDA);

        public static string Mensaje(string referencia, int numero, string cliente) =>
            $"El pedido {referencia} del canal externo ya está en Nesto: es el pedido {numero} (cliente {cliente?.Trim()}). " +
            "No se ha creado otra vez. Si aquel pedido está mal, corríjalo o bórrelo antes de volver a importarlo.";

        /// <summary>El 409 (nada creado, sin confirmar): details.empresa, details.pedido y details.cliente del que ya existe y details.referencia.</summary>
        public static NestoBusinessException Error(string empresa, string referencia, int numero, string cliente)
        {
            ErrorContext contexto = new ErrorContext { ErrorCode = ERROR_CODE, Empresa = empresa?.Trim(), Pedido = numero, Cliente = cliente?.Trim() }
                .WithData("referencia", referencia);
            return new NestoBusinessException(Mensaje(referencia, numero, cliente), contexto) { StatusCode = HttpStatusCode.Conflict };
        }
    }

    /// <summary>
    /// Novedad 1673: la comprobación de <see cref="ReglaPedidoCanalYaImportado"/> en el POST de pedidos (antes de grabar nada). Los clientes
    /// de la tienda (app TNV) no pasan por ella. Una sola consulta y solo si el pedido trae referencia de un canal externo.
    /// </summary>
    public static class ComprobacionPedidoCanalYaImportado
    {
        /// <summary>Lanza el 409 <see cref="ReglaPedidoCanalYaImportado.ERROR_CODE"/> si el pedido ya está importado en la misma empresa.</summary>
        public static async Task Comprobar(Func<IQueryable<CabPedidoVta>> leerCabeceras, PedidoVentaDTO pedido, IPrincipal usuario, DateTime hoy)
        {
            if (pedido == null || ValidadorAccesoCliente.EsClienteTienda(usuario) || string.IsNullOrWhiteSpace(pedido.empresa))
            {
                return;
            }
            string referencia = ReglaPedidoCanalYaImportado.ReferenciaCanal(pedido);
            IQueryable<CabPedidoVta> cabeceras = referencia == null ? null : leerCabeceras?.Invoke();
            if (cabeceras == null)
            {
                return;
            }
            string empresa = pedido.empresa.Trim();
            DateTime desde = ReglaPedidoCanalYaImportado.Desde(hoy);
            var existente = await cabeceras
                .Where(c => c.Empresa == empresa && c.Fecha >= desde && c.Comentarios != null && c.Comentarios.StartsWith(referencia))
                .OrderByDescending(c => c.Número)
                .Select(c => new { c.Número, c.Nº_Cliente })
                .FirstOrDefaultAsync().ConfigureAwait(true);
            if (existente != null)
            {
                throw ReglaPedidoCanalYaImportado.Error(empresa, referencia, existente.Número, existente.Nº_Cliente);
            }
        }
    }
}
