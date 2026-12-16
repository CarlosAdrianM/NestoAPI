using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26): el mismo servicio de precios, pero el cliente cuenta siempre como profesional. Lo usa
    /// <see cref="ValidadorOfertasPermitidas"/> para saber si una oferta rechazada a un público final se habría aceptado a un profesional
    /// y, entonces, decir que es solo para profesionales en vez del motivo genérico. Todo lo demás pasa tal cual (con su caché).
    /// </summary>
    internal class ServicioPreciosComoProfesional : IServicioPrecios
    {
        private readonly IServicioPrecios servicio;

        public ServicioPreciosComoProfesional(IServicioPrecios servicio)
        {
            this.servicio = servicio ?? throw new ArgumentNullException(nameof(servicio));
        }

        public bool EsPublicoFinal(string cliente, string contacto) => false;

        public Producto BuscarProducto(string producto) => servicio.BuscarProducto(producto);
        public List<OfertaPermitida> BuscarOfertasPermitidas(string producto) => servicio.BuscarOfertasPermitidas(producto);
        public List<DescuentosProducto> BuscarDescuentosPermitidos(string numeroProducto, string numeroCliente, string contactoCliente)
            => servicio.BuscarDescuentosPermitidos(numeroProducto, numeroCliente, contactoCliente);
        public List<OfertaCombinada> BuscarOfertasCombinadas(string numeroProducto) => servicio.BuscarOfertasCombinadas(numeroProducto);
        public List<OfertaEscalonada> BuscarOfertasEscalonadas(string numeroProducto) => servicio.BuscarOfertasEscalonadas(numeroProducto);
        public decimal CalcularImporteGrupo(PedidoVentaDTO pedido, string grupo, string subGrupo) => servicio.CalcularImporteGrupo(pedido, grupo, subGrupo);
        public List<LineaPedidoVentaDTO> FiltrarLineas(PedidoVentaDTO pedido, string filtroProducto, string familia)
            => servicio.FiltrarLineas(pedido, filtroProducto, familia);
        public List<LineaPedidoVentaDTO> FiltrarLineas(PedidoVentaDTO pedido, string filtroProducto, string familia, string grupo, string subgrupo)
            => servicio.FiltrarLineas(pedido, filtroProducto, familia, grupo, subgrupo);
        public List<RegaloImportePedido> BuscarRegaloPorImportePedido(string numeroProducto) => servicio.BuscarRegaloPorImportePedido(numeroProducto);
        public List<RegaloImportePedido> BuscarRegalosPorImportePedidoVigentes() => servicio.BuscarRegalosPorImportePedidoVigentes();
        public int? BuscarGanavisionesProducto(string numeroProducto) => servicio.BuscarGanavisionesProducto(numeroProducto);
        public int BuscarStockDisponibleParaRegalar(string numeroProducto, string almacen) => servicio.BuscarStockDisponibleParaRegalar(numeroProducto, almacen);
        public List<FamiliaIncompatibilidad> BuscarIncompatibilidadesFamilia(string familia) => servicio.BuscarIncompatibilidadesFamilia(familia);
        public DateTime? UltimaCompraDeFamilia(string cliente, string familia, int meses) => servicio.UltimaCompraDeFamilia(cliente, familia, meses);
    }
}
