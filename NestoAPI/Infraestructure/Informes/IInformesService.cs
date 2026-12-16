using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NestoAPI.Models.Informes;
using NestoAPI.Models.Informes.SaldoCuenta555;

namespace NestoAPI.Infraestructure.Informes
{
    public interface IInformesService
    {
        Task<List<ResumenVentasDTO>> LeerResumenVentasAsync(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas);
        /// <summary>Sugerencia 1533: solo la parte de Unión Láser del resumen de ventas, con las reglas del procedimiento oficial
        /// (ver <see cref="GestorResumenVentasUnionLaser"/>).</summary>
        Task<List<VentaUnionLaserDTO>> LeerResumenVentasUnionLaserAsync(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas);
        Task<List<ControlPedidosDTO>> LeerControlPedidosAsync();
        Task<List<DetalleRapportsDTO>> LeerDetalleRapportsAsync(DateTime fechaDesde, DateTime fechaHasta, string listaVendedores);
        Task<List<ExtractoContableDTO>> LeerExtractoContableAsync(string empresa, string cuenta, DateTime fechaDesde, DateTime fechaHasta);
        /// <summary>NestoAPI#739: el saldo (Debe − Haber) de la cuenta antes de esa fecha.</summary>
        Task<decimal> LeerSaldoContableAnteriorAsync(string empresa, string cuenta, DateTime fecha);
        Task<List<UbicacionesInventarioDTO>> LeerUbicacionesInventarioAsync(string empresa);
        Task<List<KitsQueSePuedenMontarDTO>> LeerKitsQueSePuedenMontarAsync(string empresa, string fecha, string almacen, string filtroRutas);
        Task<List<MontarKitProductosDTO>> LeerMontarKitProductosAsync(int traspaso);
        Task<List<PickingDTO>> LeerPickingAsync(int picking, string empresa = "1", int personas = 1);
        Task<int> LeerUltimoPickingAsync();
        Task<List<PackingDTO>> LeerPackingAsync(int picking, int personas = 1);
        /// <summary>
        /// Sugerencia 1696: pedido → «Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.» para los pedidos del
        /// packing con comentario de picking que ya tuvieron una entrega anterior. Nunca lanza (sin avisos si falla).
        /// </summary>
        Task<Dictionary<int, string>> LeerAvisosComentarioPackingAsync(int picking, List<PackingDTO> lineas);
        Task<List<ManifiestoAgenciaDTO>> LeerManifiestoAgenciaAsync(string empresa, int agencia, DateTime fecha);

        /// <summary>Nombre de la agencia de transporte (para la cabecera del PDF del manifiesto).</summary>
        Task<string> LeerNombreAgenciaAsync(int agencia);

        /// <summary>NestoAPI#353: informe de remesa (relación de efectos remitidos al banco).
        /// Null si la remesa no existe.</summary>
        Task<RemesaInformeDTO> LeerRemesaAsync(string empresa, int remesa);

        /// <summary>NestoAPI#350: balance o cuenta de resultados definido en Balances/LinBalance
        /// (BPY, PGP...), calculado para el periodo y su año anterior. Null si no existe.</summary>
        Task<BalanceInformeDTO> LeerBalanceAsync(string empresa, string numero, DateTime desde, DateTime hasta);
        Task<PedidoCompraInformeDTO> LeerPedidoCompraAsync(string empresa, int pedido);
        Task<List<ExtractoProveedorDTO>> LeerExtractoProveedorAsync(string empresa, string proveedor, DateTime fechaDesde, DateTime fechaHasta);
        Task<SaldoCuenta555ResultadoDto> LeerSaldoCuenta555Async(string empresa, string cuenta, DateTime fechaCorte);
        Task<List<EtiquetasTiendaDTO>> LeerEtiquetasTiendaAsync(List<string> productos);

        /// <summary>NestoAPI#658: lo facturado en la tienda (líneas con almacén REI o ALC) entre las dos fechas (incluidas), cursos incluidos.
        /// Lo calcula <see cref="GestorFacturacionTienda"/>.</summary>
        Task<FacturacionTiendaDTO> LeerFacturacionTiendaAsync(string tienda, DateTime desde, DateTime hasta);

        /// <summary>NestoAPI#719: lo facturado en la tienda de enero a <paramref name="hasta"/> por mes y, si <paramref name="aniosAnteriores"/>
        /// es mayor que 0, el mismo periodo de esos años anteriores (tipo «Comparativo»). Lo calcula <see cref="GestorFacturacionTienda"/>.</summary>
        Task<FacturacionTiendaAnualDTO> LeerFacturacionTiendaAnualAsync(string tienda, DateTime hasta, int aniosAnteriores);

        /// <summary>NestoAPI#886: lo dado de alta y de baja en el stock de la tienda (inventarios y errores de reposición) entre las dos
        /// fechas (incluidas), valorado a PVP. Una consulta de solo lectura; lo calcula <see cref="GestorAltasBajasTienda"/>.</summary>
        Task<AltasBajasTiendaDTO> LeerAltasBajasTiendaAsync(string almacen, DateTime desde, DateTime hasta);

        /// <summary>NestoAPI#893: la pérdida desconocida de ALG, REI y ALC del 1 de enero a <paramref name="hasta"/>, mes a mes y acumulada,
        /// a coste. Una consulta agregada de solo lectura; lo calcula <see cref="GestorPerdidaDesconocida"/>.</summary>
        Task<PerdidaDesconocidaDTO> LeerPerdidaDesconocidaAsync(DateTime hasta);
    }
}
