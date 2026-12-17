using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // NestoAPI#931 (épica Nesto#660, Carlos 17/12/26): las últimas facturas y pedidos de compra de un proveedor y la propuesta para una
    // factura nueva sacada de la última (para repetir la factura anual sin buscarla a mano por los asientos). Detalle en docs/claude/compras.md.

    public class LineaFacturaAnteriorDTO
    {
        public int Pedido { get; set; }
        public int Id { get; set; }
        public string TipoLinea { get; set; }
        /// <summary>El producto, o la cuenta contable en las líneas de tipo 2.</summary>
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        public string CodigoIva { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
    }

    public class FacturaAnteriorProveedorDTO
    {
        public string Factura { get; set; }
        public DateTime Fecha { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public string CodigoIvaProveedor { get; set; }
        public int? Asiento { get; set; }
        public List<int> Pedidos { get; set; } = new List<int>();
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        public List<LineaFacturaAnteriorDTO> Lineas { get; set; } = new List<LineaFacturaAnteriorDTO>();
    }

    public class PedidoCompraAnteriorDTO
    {
        public int Pedido { get; set; }
        public DateTime? Fecha { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        /// <summary>Líneas sin facturar (estado −1 a 2).</summary>
        public int LineasSinFacturar { get; set; }
    }

    public class LineaPropuestaFacturaDTO
    {
        public string TipoLinea { get; set; }
        public string Cuenta { get; set; }
        public string Texto { get; set; }
        public string CodigoIva { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
        /// <summary>La base de esa línea en la factura de la que sale (orientativa).</summary>
        public decimal BaseImponibleAnterior { get; set; }
    }

    public class PropuestaFacturaProveedorDTO
    {
        /// <summary>De qué factura sale la propuesta (null si no hay ninguna).</summary>
        public string DeLaFactura { get; set; }
        public string DeLaFacturaProveedor { get; set; }
        public DateTime? DeFecha { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public List<LineaPropuestaFacturaDTO> Lineas { get; set; } = new List<LineaPropuestaFacturaDTO>();
        /// <summary>True si las facturas anteriores llevan las mismas cuentas, departamentos, centros de coste, delegación, forma de venta, IVA y forma y plazos de pago.</summary>
        public bool AnterioresCoinciden { get; set; }
        /// <summary>En qué no coinciden (de usted), una por factura distinta.</summary>
        public List<string> Diferencias { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    public class FacturasAnterioresProveedorDTO
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public List<FacturaAnteriorProveedorDTO> Facturas { get; set; } = new List<FacturaAnteriorProveedorDTO>();
        public List<PedidoCompraAnteriorDTO> PedidosSinFacturar { get; set; } = new List<PedidoCompraAnteriorDTO>();
        public PropuestaFacturaProveedorDTO Propuesta { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de la propuesta: de la ÚLTIMA factura (la primera de la lista, ordenada de la más reciente a la más antigua), sus líneas de
    /// cuenta contable o inmovilizado (tipo 2 o 3) con cuenta, texto, IVA, delegación, forma de venta, departamento y centro de coste, y su forma
    /// y plazos de pago. Las anteriores se comparan con ella por su «firma» (lo de arriba sin textos ni importes).
    /// </summary>
    public static class ReglaPropuestaFacturaProveedor
    {
        public const int MAXIMO_POR_DEFECTO = 5;
        public const int MAXIMO = 20;
        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");

        public static int Maximo(int? pedido) => pedido.HasValue && pedido.Value > 0 ? Math.Min(pedido.Value, MAXIMO) : MAXIMO_POR_DEFECTO;

        private static bool EsDeCuenta(LineaFacturaAnteriorDTO l)
            => l.TipoLinea == Constantes.TiposLineaCompra.CUENTA_CONTABLE || l.TipoLinea == Constantes.TiposLineaCompra.INMOVILIZADO;

        public static PropuestaFacturaProveedorDTO Proponer(IReadOnlyList<FacturaAnteriorProveedorDTO> facturas)
        {
            var propuesta = new PropuestaFacturaProveedorDTO();
            FacturaAnteriorProveedorDTO ultima = facturas?.FirstOrDefault();
            if (ultima == null)
            {
                propuesta.AnterioresCoinciden = true;
                propuesta.Mensaje = "Este proveedor no tiene facturas anteriores: no hay nada que proponer.";
                return propuesta;
            }
            propuesta.DeLaFactura = ultima.Factura;
            propuesta.DeLaFacturaProveedor = ultima.NumeroDocumentoProv;
            propuesta.DeFecha = ultima.Fecha;
            propuesta.FormaPago = ultima.FormaPago;
            propuesta.PlazosPago = ultima.PlazosPago;
            propuesta.Lineas = ultima.Lineas.Where(EsDeCuenta).Select(l => new LineaPropuestaFacturaDTO
            {
                TipoLinea = l.TipoLinea,
                Cuenta = l.Producto,
                Texto = l.Texto,
                CodigoIva = l.CodigoIva,
                Delegacion = l.Delegacion,
                FormaVenta = l.FormaVenta,
                Departamento = l.Departamento,
                CentroCoste = l.CentroCoste,
                BaseImponibleAnterior = l.BaseImponible
            }).ToList();

            string firma = Firma(ultima);
            foreach (FacturaAnteriorProveedorDTO f in facturas.Skip(1))
            {
                if (Firma(f) != firma)
                {
                    propuesta.Diferencias.Add(Diferencia(ultima, f));
                }
            }
            propuesta.AnterioresCoinciden = !propuesta.Diferencias.Any();
            string de = $"la factura {ultima.Factura}{(string.IsNullOrEmpty(ultima.NumeroDocumentoProv) ? string.Empty : $" ({ultima.NumeroDocumentoProv})")} del {ultima.Fecha.ToString("dd/MM/yyyy", es)}";
            propuesta.Mensaje = !propuesta.Lineas.Any()
                ? $"La última factura, {de}, no tiene líneas de cuenta contable (es de mercancía): solo se proponen la forma y los plazos de pago."
                : facturas.Count == 1
                    ? $"Propuesta sacada de {de}, la única que hay."
                    : propuesta.AnterioresCoinciden
                        ? $"Propuesta sacada de {de}; las {facturas.Count - 1} anteriores coinciden con ella."
                        : $"Propuesta sacada de {de}; OJO: {propuesta.Diferencias.Count} de las anteriores no coinciden con ella.";
            return propuesta;
        }

        internal static string Firma(FacturaAnteriorProveedorDTO f)
            => $"{f.FormaPago}|{f.PlazosPago}#" + string.Join("#", f.Lineas.Where(EsDeCuenta)
                .Select(l => $"{l.Producto}|{l.CodigoIva}|{l.Delegacion}|{l.FormaVenta}|{l.Departamento}|{l.CentroCoste}")
                .Distinct().OrderBy(x => x, StringComparer.Ordinal));

        private static string Diferencia(FacturaAnteriorProveedorDTO ultima, FacturaAnteriorProveedorDTO f)
        {
            var partes = new List<string>();
            if (f.FormaPago != ultima.FormaPago || f.PlazosPago != ultima.PlazosPago)
            {
                partes.Add($"forma y plazos de pago {f.FormaPago}/{f.PlazosPago} en vez de {ultima.FormaPago}/{ultima.PlazosPago}");
            }
            List<string> cuentasUltima = ultima.Lineas.Where(EsDeCuenta).Select(l => l.Producto).Distinct().ToList();
            List<string> cuentasF = f.Lineas.Where(EsDeCuenta).Select(l => l.Producto).Distinct().ToList();
            if (!cuentasF.OrderBy(x => x).SequenceEqual(cuentasUltima.OrderBy(x => x)))
            {
                partes.Add($"cuentas {(cuentasF.Any() ? string.Join(", ", cuentasF) : "(ninguna)")} en vez de {(cuentasUltima.Any() ? string.Join(", ", cuentasUltima) : "(ninguna)")}");
            }
            if (!partes.Any())
            {
                partes.Add("otro departamento, centro de coste, delegación, forma de venta o IVA en alguna línea");
            }
            return $"La factura {f.Factura} del {f.Fecha.ToString("dd/MM/yyyy", es)} lleva {string.Join(" y ", partes)}.";
        }
    }

    public interface IRepositorioFacturasAnterioresProveedor
    {
        /// <summary>Las <paramref name="maximo"/> últimas facturas del proveedor con sus líneas (de la más reciente a la más antigua).</summary>
        Task<List<FacturaAnteriorProveedorDTO>> LeerFacturas(string empresa, string proveedor, int maximo);
        Task<List<PedidoCompraAnteriorDTO>> LeerPedidosSinFacturar(string empresa, string proveedor, int maximo);
    }

    public class ServicioFacturasAnterioresProveedor
    {
        private readonly IRepositorioFacturasAnterioresProveedor repositorio;

        public ServicioFacturasAnterioresProveedor(IRepositorioFacturasAnterioresProveedor repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        public async Task<FacturasAnterioresProveedorDTO> Consultar(string empresa, string proveedor, int? maximo)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            proveedor = proveedor?.Trim();
            int n = ReglaPropuestaFacturaProveedor.Maximo(maximo);
            List<FacturaAnteriorProveedorDTO> facturas = await repositorio.LeerFacturas(empresa, proveedor, n).ConfigureAwait(false);
            List<PedidoCompraAnteriorDTO> pedidos = await repositorio.LeerPedidosSinFacturar(empresa, proveedor, n).ConfigureAwait(false);
            return new FacturasAnterioresProveedorDTO
            {
                Empresa = empresa,
                Proveedor = proveedor,
                Facturas = facturas,
                PedidosSinFacturar = pedidos,
                Propuesta = ReglaPropuestaFacturaProveedor.Proponer(facturas)
            };
        }
    }

    /// <summary>
    /// SQL directo. SIN MEDIR contra la base real (Carlos 17/12/26): ver «Consultas sin medir» en docs/claude/compras.md. Pensadas para ir
    /// por el proveedor: CabFacturaCmp (Empresa, NºProveedor) con TOP y orden por fecha; LinPedidoCmp por (Empresa, NºProveedor, NºFactura)
    /// solo de esas facturas; ExtractoProveedor por (Empresa, Número, TipoApunte, NºDocumento).
    /// </summary>
    internal class RepositorioFacturasAnterioresProveedorSql : IRepositorioFacturasAnterioresProveedor
    {
        private readonly NVEntities db;

        internal RepositorioFacturasAnterioresProveedorSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal const string SQL_FACTURAS = @"
WITH f AS (
    SELECT TOP (@p2) c.Empresa, c.[Número], c.Fecha, c.[NºDocumentoProv], c.FormaPago, c.PlazosPago, c.IVA
    FROM CabFacturaCmp c
    WHERE c.Empresa = @p0 AND c.[NºProveedor] = @p1
    ORDER BY c.Fecha DESC, c.[Número] DESC
)
SELECT RTRIM(f.[Número]) AS Factura, f.Fecha AS Fecha, RTRIM(f.[NºDocumentoProv]) AS NumeroDocumentoProv, RTRIM(f.FormaPago) AS FormaPago,
       RTRIM(f.PlazosPago) AS PlazosPago, RTRIM(f.IVA) AS CodigoIvaProveedor,
       (SELECT TOP 1 e.Asiento FROM ExtractoProveedor e
        WHERE e.Empresa = f.Empresa AND e.[Número] = @p1 AND e.TipoApunte = '1' AND e.[NºDocumento] = f.[Número]) AS Asiento,
       l.[Número] AS Pedido, l.[NºOrden] AS Id, RTRIM(l.[TipoLínea]) AS TipoLinea, RTRIM(l.Producto) AS Producto, RTRIM(l.Texto) AS Texto,
       CAST(ISNULL(l.Cantidad, 0) AS int) AS Cantidad, CAST(l.BaseImponible AS decimal(19, 4)) AS BaseImponible, CAST(l.Total AS decimal(19, 4)) AS Total,
       RTRIM(l.IVA) AS CodigoIva, RTRIM(l.[Delegación]) AS Delegacion, RTRIM(l.FormaVenta) AS FormaVenta, RTRIM(l.Departamento) AS Departamento,
       RTRIM(l.CentroCoste) AS CentroCoste
FROM f
LEFT JOIN LinPedidoCmp l ON l.Empresa = f.Empresa AND l.[NºProveedor] = @p1 AND l.[NºFactura] = f.[Número]
ORDER BY f.Fecha DESC, f.[Número] DESC, l.[NºOrden]";

        internal const string SQL_PEDIDOS = @"
SELECT TOP (@p2) c.[Número] AS Pedido, c.Fecha AS Fecha, RTRIM(c.[NºDocumentoProv]) AS NumeroDocumentoProv,
       CAST(SUM(l.BaseImponible) AS decimal(19, 4)) AS BaseImponible, CAST(SUM(l.Total) AS decimal(19, 4)) AS Total, COUNT(*) AS LineasSinFacturar
FROM CabPedidoCmp c
JOIN LinPedidoCmp l ON l.Empresa = c.Empresa AND l.[Número] = c.[Número]
WHERE c.Empresa = @p0 AND c.[NºProveedor] = @p1 AND l.Estado BETWEEN -1 AND 2
GROUP BY c.[Número], c.Fecha, c.[NºDocumentoProv]
ORDER BY c.[Número] DESC";

        private class Fila
        {
            public string Factura { get; set; }
            public DateTime Fecha { get; set; }
            public string NumeroDocumentoProv { get; set; }
            public string FormaPago { get; set; }
            public string PlazosPago { get; set; }
            public string CodigoIvaProveedor { get; set; }
            public int? Asiento { get; set; }
            public int? Pedido { get; set; }
            public int? Id { get; set; }
            public string TipoLinea { get; set; }
            public string Producto { get; set; }
            public string Texto { get; set; }
            public int? Cantidad { get; set; }
            public decimal? BaseImponible { get; set; }
            public decimal? Total { get; set; }
            public string CodigoIva { get; set; }
            public string Delegacion { get; set; }
            public string FormaVenta { get; set; }
            public string Departamento { get; set; }
            public string CentroCoste { get; set; }
        }

        public async Task<List<FacturaAnteriorProveedorDTO>> LeerFacturas(string empresa, string proveedor, int maximo)
        {
            List<Fila> filas = await db.Database.SqlQuery<Fila>(SQL_FACTURAS, Parametros(empresa, proveedor, maximo)).ToListAsync().ConfigureAwait(false);
            return Agrupar(filas);
        }

        /// <summary>Una factura por número, en el orden de la consulta, con sus líneas. PURA.</summary>
        private static List<FacturaAnteriorProveedorDTO> Agrupar(List<Fila> filas)
        {
            var facturas = new List<FacturaAnteriorProveedorDTO>();
            foreach (IGrouping<string, Fila> g in filas.GroupBy(f => f.Factura))
            {
                Fila c = g.First();
                var factura = new FacturaAnteriorProveedorDTO
                {
                    Factura = c.Factura,
                    Fecha = c.Fecha,
                    NumeroDocumentoProv = c.NumeroDocumentoProv,
                    FormaPago = c.FormaPago,
                    PlazosPago = c.PlazosPago,
                    CodigoIvaProveedor = c.CodigoIvaProveedor,
                    Asiento = c.Asiento,
                    Lineas = g.Where(f => f.Id.HasValue).Select(f => new LineaFacturaAnteriorDTO
                    {
                        Pedido = f.Pedido ?? 0,
                        Id = f.Id.Value,
                        TipoLinea = f.TipoLinea,
                        Producto = f.Producto,
                        Texto = f.Texto,
                        Cantidad = f.Cantidad ?? 0,
                        BaseImponible = f.BaseImponible ?? 0,
                        Total = f.Total ?? 0,
                        CodigoIva = f.CodigoIva,
                        Delegacion = f.Delegacion,
                        FormaVenta = f.FormaVenta,
                        Departamento = f.Departamento,
                        CentroCoste = f.CentroCoste
                    }).ToList()
                };
                factura.Pedidos = factura.Lineas.Select(l => l.Pedido).Distinct().ToList();
                factura.BaseImponible = factura.Lineas.Sum(l => l.BaseImponible);
                factura.Total = RoundingHelper.DosDecimalesRound(factura.Lineas.Sum(l => l.Total));
                facturas.Add(factura);
            }
            return facturas;
        }

        public Task<List<PedidoCompraAnteriorDTO>> LeerPedidosSinFacturar(string empresa, string proveedor, int maximo)
            => db.Database.SqlQuery<PedidoCompraAnteriorDTO>(SQL_PEDIDOS, Parametros(empresa, proveedor, maximo)).ToListAsync();

        private static object[] Parametros(string empresa, string proveedor, int maximo) => new object[]
        {
            new SqlParameter("@p0", SqlDbType.Char, 3) { Value = empresa },
            new SqlParameter("@p1", SqlDbType.Char, 10) { Value = (object)proveedor ?? DBNull.Value },
            new SqlParameter("@p2", SqlDbType.Int) { Value = maximo }
        };
    }
}
