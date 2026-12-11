using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>Lo que el pago de un efecto liquidado necesita de la base de datos (dbo.CobrosReservados está fuera del EDMX).</summary>
    public partial interface IRepositorioEfectosLiquidados
    {
        /// <summary>Existe dbo.CobrosReservados (Scripts/CobrosReservados.sql).</summary>
        Task<bool> ExisteTabla();

        /// <summary>Los efectos (tipo 1 y 2) del cliente ya liquidados (pendiente 0), de las empresas 1 y 3, desde esa fecha. UNA consulta.</summary>
        Task<List<EfectoLiquidadoLeido>> LeerLiquidados(string cliente, DateTime desde);
    }

    public partial class RepositorioEfectosLiquidadosSql : IRepositorioEfectosLiquidados
    {
        internal const string SQL_EXISTE_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        /// <summary>Las columnas de <see cref="EfectoLiquidadoLeido"/>, con su remesa, si ya se devolvió y si tiene una reserva viva.</summary>
        internal const string SQL_COLUMNAS_EFECTO = @"
SELECT e.[Nº Orden] AS Id, RTRIM(e.Empresa) AS Empresa, RTRIM(e.[Número]) AS Cliente, RTRIM(ISNULL(e.Contacto, '')) AS Contacto,
       RTRIM(e.TipoApunte) AS TipoApunte, RTRIM(ISNULL(e.[Nº Documento], '')) AS Documento, RTRIM(ISNULL(e.Efecto, '')) AS Efecto,
       e.Importe, e.ImportePdte, e.Fecha, e.FechaVto AS Vencimiento, RTRIM(ISNULL(e.FormaPago, '')) AS FormaPago, e.Remesa,
       CAST(r.Fecha AS datetime) AS FechaGiro, RTRIM(ISNULL(e.[Delegación], '')) AS Delegacion, RTRIM(ISNULL(e.FormaVenta, '')) AS FormaVenta,
       RTRIM(ISNULL(e.Vendedor, '')) AS Vendedor, RTRIM(ISNULL(e.Ruta, '')) AS Ruta,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM ExtractoCliente i
                              WHERE i.Empresa = e.Empresa AND i.[Número] = e.[Número] AND i.[Nº Documento] = e.[Nº Documento]
                                AND ISNULL(i.Efecto, '') = ISNULL(e.Efecto, '') AND i.TipoApunte = '4' AND i.Importe > 0
                                AND i.Concepto NOT LIKE 'Gastos Impagado %' AND i.Fecha >= e.Fecha)
            THEN 1 ELSE 0 END AS bit) AS YaDevuelto,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.CobrosReservados cr
                              WHERE cr.Empresa = e.Empresa AND cr.NumOrdenEfecto = e.[Nº Orden] AND cr.Estado IN ('Reservado', 'Avisado'))
            THEN 1 ELSE 0 END AS bit) AS ReservaViva
FROM ExtractoCliente e
LEFT JOIN Remesas r ON r.Empresa = e.Empresa AND r.[Número] = e.Remesa";

        internal const string SQL_LIQUIDADOS = SQL_COLUMNAS_EFECTO + @"
WHERE e.[Número] = @cliente AND e.Empresa IN (@empresa, @espejo) AND e.TipoApunte IN ('1', '2')
  AND e.ImportePdte = 0 AND e.Importe > 0 AND e.Fecha >= @desde
ORDER BY e.Fecha DESC, e.[Nº Orden] DESC";

        private readonly NVEntities db;

        public RepositorioEfectosLiquidadosSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<bool> ExisteTabla()
            => (await db.Database.SqlQuery<bool>(SQL_EXISTE_TABLA).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public Task<List<EfectoLiquidadoLeido>> LeerLiquidados(string cliente, DateTime desde)
            => db.Database.SqlQuery<EfectoLiquidadoLeido>(SQL_LIQUIDADOS,
                    new SqlParameter("@cliente", cliente?.Trim() ?? string.Empty),
                    new SqlParameter("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO),
                    new SqlParameter("@espejo", Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO),
                    new SqlParameter("@desde", desde.Date))
                .ToListAsync();
    }
}
