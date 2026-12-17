using NestoAPI.Models.PedidosCompra;
using NestoAPI.Models;
using System.Threading.Tasks;
using System;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    internal interface IPedidosCompraService
    {
        /// <summary>NestoAPI#668: <paramref name="fechaRecepcionAlbaran"/> null = ahora, como siempre. <paramref name="empresa"/> null = la 1
        /// (11/12/26: el albarán de un pedido existente, api/PedidosCompra/{empresa}/{pedido}/Albaran, pasa la suya).</summary>
        Task<int> CrearAlbaran(int pedidoId, NVEntities db, string usuario = null, DateTime? fechaRecepcionAlbaran = null, string empresa = null);
        Task<CrearFacturaCmpResponse> CrearAlbaranYFactura(int pedidoId, DateTime fecha, NVEntities db, string usuario = null, DateTime? fechaAlbaran = null);
        /// <summary>NestoAPI#929: <paramref name="empresa"/> null = la 1, como siempre.</summary>
        Task<CrearFacturaCmpResponse> CrearFactura(int pedidoId, DateTime fecha, NVEntities db, string usuario = null, string empresa = null);
        /// <summary>NestoAPI#668: <paramref name="fechaPago"/> null = la fecha del pedido.</summary>
        Task<int> CrearPagoFactura(CrearFacturaCmpRequest request, CrearFacturaCmpResponse respuesta, NVEntities db, DateTime? fechaPago = null);
        Task<CabPedidoCmp> CrearPedido(PedidoCompraDTO pedido, NVEntities db);
        /// <summary>NestoAPI#384: factura de compra ya contabilizada para ese proveedor y nº de
        /// factura del proveedor, o null si no existe. Es la guarda de idempotencia de
        /// CrearAlbaranYFactura (caso real: 88130 duplicada al reintentar tras un deadlock).</summary>
        Task<CrearFacturaCmpResponse> BuscarFacturaExistente(string proveedor, string facturaProveedor, NVEntities db, string empresa = null);
    }
}
