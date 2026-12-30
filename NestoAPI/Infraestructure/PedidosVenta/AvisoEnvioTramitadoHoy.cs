using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Carlos 30/12/26: al crear un pedido (POST de siempre: Nesto, NestoApp, Canales Externos…) de un cliente y contacto que HOY ya tiene un envío
    /// etiquetado desde Algete, un aviso de que este puede salir en otro envío con coste extra. Solo informa: ni bloquea ni pide confirmar. Solo con
    /// el picking por tandas encendido (<see cref="PickingTandas.Encendido"/>). Nunca lanza.
    /// </summary>
    public static class AvisoEnvioTramitadoHoy
    {
        public const string TIPO = "EnvioTramitadoHoy";

        // Etiquetado y sin devolver ni cerrar a mano: en curso, tramitado, entregado o incidentado (el pendiente, -1, no tiene etiqueta)
        internal const string SQL = "SELECT TOP 1 e.Pedido FROM dbo.EnviosAgencia e WHERE e.Cliente = @cliente AND e.Contacto = @contacto AND e.Fecha = @hoy " +
            "AND e.Estado BETWEEN 0 AND 3 AND e.Pedido IS NOT NULL AND e.Pedido <> @pedido " +
            "AND EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WHERE l.[Número] = e.Pedido AND l.Empresa IN ('1', '3') AND l.[Almacén] = @almacen) " +
            "ORDER BY e.[Numero] DESC";

        /// <summary>
        /// ¿Hay que mirarlo? Solo si algo del pedido sale de Algete. No en presupuestos, ni en el que crea el sistema al separar una ampliación (ya se
        /// ha avisado), ni en los clientes genéricos (Amazon, tienda online…): bajo la misma ficha hay compradores y direcciones distintos.
        /// </summary>
        internal static bool HayQueMirar(PedidoVentaDTO pedido)
            => pedido != null && !pedido.SeparadoDelPedido.HasValue && !string.IsNullOrWhiteSpace(pedido.cliente)
                && !Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(pedido.cliente)
                && pedido.Lineas != null && pedido.Lineas.Any(l => l != null && l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Cantidad > 0
                    && l.estado >= Constantes.EstadosLineaVenta.PENDIENTE
                    && string.Equals(l.almacen?.Trim(), Constantes.Productos.ALMACEN_POR_DEFECTO, StringComparison.OrdinalIgnoreCase));

        internal static AvisoPedidoDTO Aviso(int? pedidoConEnvio)
            => pedidoConEnvio.HasValue
                ? new AvisoPedidoDTO
                {
                    Tipo = TIPO,
                    Mensaje = $"Este cliente ya tiene hoy un envío tramitado a la agencia (pedido {pedidoConEnvio}). Si este pedido no cabe en el mismo " +
                        "bulto, saldrá en un envío independiente con coste extra.",
                    Datos = new { Pedido = pedidoConEnvio.Value }
                }
                : null;

        public static Task<AvisoPedidoDTO> Calcular(NVEntities db, PedidoVentaDTO pedido, DateTime hoy)
            => Calcular(pedido, hoy, () => db.Database.SqlQuery<int?>(SQL,
                new SqlParameter("@cliente", SqlDbType.Char, 10) { Value = pedido.cliente.Trim() },
                new SqlParameter("@contacto", SqlDbType.Char, 3) { Value = pedido.contacto?.Trim() ?? string.Empty },
                new SqlParameter("@hoy", SqlDbType.Date) { Value = hoy.Date },
                new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido.numero },
                new SqlParameter("@almacen", SqlDbType.Char, 3) { Value = Constantes.Productos.ALMACEN_POR_DEFECTO }).FirstOrDefaultAsync());

        internal static async Task<AvisoPedidoDTO> Calcular(PedidoVentaDTO pedido, DateTime hoy, Func<Task<int?>> leerPedidoConEnvio)
        {
            try
            {
                return PickingTandas.Encendido(hoy) && HayQueMirar(pedido) ? Aviso(await leerPedidoConEnvio().ConfigureAwait(true)) : null;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío tramitado hoy] No se ha podido mirar si el cliente del pedido {pedido?.numero} ya tiene un envío hoy: {ex.Message}", ex));
                return null;
            }
        }
    }
}
