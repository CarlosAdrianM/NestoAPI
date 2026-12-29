using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosProveedor
{
    /// <summary>
    /// Nesto#668: un movimiento con importe pendiente del extracto de un proveedor. Positivo = se le debe; negativo = a nuestro favor (pago o
    /// abono). Nesto lo lee con los mismos nombres (MovimientoExtractoProveedor): no cambiarlos.
    /// </summary>
    public class MovimientoPendienteProveedorDTO
    {
        /// <summary>El nº de orden: lo que va en LiquidarConOrden al crear la factura (NestoAPI#939).</summary>
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Asiento { get; set; }
        public string Proveedor { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string DocumentoProveedor { get; set; }
        public string Efecto { get; set; }
        public string Concepto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePendiente { get; set; }
        public DateTime? Vencimiento { get; set; }
        public string Estado { get; set; }
        public string FormaPago { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
    }

    public interface ILectorPendientesProveedor
    {
        /// <summary>Por fecha y nº de orden. Sin empresa, los de la 1 y la 3.</summary>
        Task<List<MovimientoPendienteProveedorDTO>> Leer(string proveedor, string empresa);
    }

    internal class LectorPendientesProveedorSql : ILectorPendientesProveedor
    {
        private readonly NVEntities db;

        internal LectorPendientesProveedorSql(NVEntities db)
        {
            this.db = db;
        }

        private const string SELECT = @"
SELECT e.[NºOrden] AS Id, RTRIM(e.Empresa) AS Empresa, e.Asiento AS Asiento, RTRIM(e.[Número]) AS Proveedor, RTRIM(e.Contacto) AS Contacto, e.Fecha AS Fecha,
       RTRIM(e.TipoApunte) AS TipoApunte, RTRIM(e.[NºDocumento]) AS Documento, RTRIM(e.[NºDocumentoProv]) AS DocumentoProveedor, RTRIM(e.Efecto) AS Efecto,
       RTRIM(e.Concepto) AS Concepto, CAST(e.Importe AS decimal(19, 4)) AS Importe, CAST(e.ImportePdte AS decimal(19, 4)) AS ImportePendiente,
       e.FechaVto AS Vencimiento, RTRIM(e.Estado) AS Estado, RTRIM(e.FormaPago) AS FormaPago, RTRIM(e.[Delegación]) AS Delegacion, RTRIM(e.FormaVenta) AS FormaVenta
FROM ExtractoProveedor e WITH (NOLOCK)
WHERE e.[Número] = @Proveedor AND e.ImportePdte <> 0 AND e.Empresa ";

        private const string ORDEN = @"
ORDER BY e.Fecha, e.[NºOrden]";

        internal const string SQL_TODAS = SELECT + "IN (" + EmpresasDeLaDeuda.SQL_LISTA + ")" + ORDEN;
        internal const string SQL_UNA_EMPRESA = SELECT + "= @Empresa" + ORDEN;

        public Task<List<MovimientoPendienteProveedorDTO>> Leer(string proveedor, string empresa)
        {
            var elProveedor = new SqlParameter("@Proveedor", SqlDbType.Char, 10) { Value = proveedor };
            return string.IsNullOrWhiteSpace(empresa)
                ? db.Database.SqlQuery<MovimientoPendienteProveedorDTO>(SQL_TODAS, elProveedor).ToListAsync()
                : db.Database.SqlQuery<MovimientoPendienteProveedorDTO>(SQL_UNA_EMPRESA, elProveedor,
                    new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = empresa }).ToListAsync();
        }
    }
}
