using NestoAPI.Models;
using NestoAPI.Models.ApuntesBanco;
using NestoAPI.Models.Bancos;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Contabilidad
{
    public interface IContabilidadService
    {
        Task ContabilizarComisionesTarjetas(List<MovimientoTPVDTO> movimientosTPV);
        Task<int> ContabilizarDiario(string empresa, string diario, string usuario);
        Task<int> ContabilizarDiario(NVEntities db, string empresa, string diario, string usuario);
        Task<int> CrearLineas(List<PreContabilidad> lineas);
        Task<int> CrearLineas(NVEntities db, List<PreContabilidad> lineas);
        Task<int> CrearLineasYContabilizarDiario(List<PreContabilidad> lineas);
        Task<int> CrearLineasYContabilizarDiario(List<PreContabilidad> lineas, NVEntities db);
        // Issue #284: formas de pago existentes de la empresa, para validar ANTES de llamar a
        // prdContabilizar (una FormaPago inválida en una línea de cliente revienta la FK de
        // ExtractoCliente dentro del SP y deja el trancount descuadrado).
        Task<HashSet<string>> LeerFormasPago(string empresa);
        // Carlos 28/12/26: las fichas (todas las empresas y contactos) de esos clientes, para no apuntar cobros en una anulada.
        Task<List<FichaClienteEstado>> LeerEstadoFichasCliente(List<string> clientes);
        Task<string> LeerProveedorPorNif(string nifProveedor);
        Task<string> LeerProveedorPorNombre(string nombreProveedor);
        Task<ExtractoProveedorDTO> PagoPendienteUnico(string proveedor, decimal importe);
        Task<bool> PersistirCuaderno43(ContenidoCuaderno43 contenido);
        Task<bool> PersistirMovimientosTPV(List<MovimientoTPVDTO> movimientosTPV);
        // Fichero de tarjetas repetido (04/12/26): con la transacción ambiente, toma el sp_getapplock «FicheroTarjetas» (dos
        // cargas a la vez van una detrás de otra) y devuelve los MovimientoTPV ya guardados con esas fechas de captura
        // (solo FechaCaptura y Terminal).
        Task<List<MovimientoTPVDTO>> BloquearYLeerMovimientosTPVCargados(List<DateTime> fechasCaptura);
        Task<bool> PuntearPorImporte(string empresa, string cuenta, decimal importe);
        Task<int> NumeroRecibosRemesa(int remesa);
        Task<decimal> SaldoFinal(string entidad, string oficina, string cuenta, DateTime fecha);
        Task<decimal> SaldoInicial(string entidad, string oficina, string cuenta, DateTime fecha);
    }
}
