using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Informes
{
    /// <summary>
    /// Sugerencia 1533 (jefe de ventas, Carlos 01/12/26): variante del «Resumen de ventas» con los aparatos de Unión Láser aparte.
    /// El informe oficial (prdInformeResumenVentas → prdInformeResumenVentas2022) NO se toca: se llama igual que siempre y aparte
    /// una consulta calcula SOLO la parte de Unión Láser con las MISMAS reglas del procedimiento; las columnas «sin Unión Láser» se
    /// obtienen restando esa parte del oficial (<see cref="Separar"/>), así que (sin UL) + (UL) = oficial por construcción.
    /// </summary>
    public static class GestorResumenVentasUnionLaser
    {
        // Los filtros de venta del informe oficial, en trozos: los comparte el informe completo de clientes (sugerencia 1795). Alias: c = la
        // cabecera (factura, albarán o pedido), l = LinPedidoVta.

        /// <summary>La empresa 1 y lo de la 3 que es suyo (origen 1).</summary>
        internal const string EMPRESAS_DE_VENTA = "(c.Empresa = '1' OR (c.Empresa = '3' AND c.Origen = '1'))";
        /// <summary>Los clientes que el informe oficial no cuenta.</summary>
        internal const string SIN_CLIENTES_EXCLUIDOS = "c.[Nº Cliente] NOT IN ('3433', '11736', '11948')";
        /// <summary>Lo facturado que es venta: c = CabFacturaVta.</summary>
        internal const string FILTRO_FACTURAS = "l.Grupo IS NOT NULL AND " + EMPRESAS_DE_VENTA + " AND " + SIN_CLIENTES_EXCLUIDOS;
        /// <summary>Lo servido y sin facturar de fin de mes que es venta: c = CabAlbaránVta.</summary>
        internal const string FILTRO_ALBARANES = "c.PeriodoFacturación = 'FDM' AND l.Estado = 2 AND l.Grupo IS NOT NULL AND c.Empresa = '1' AND "
            + SIN_CLIENTES_EXCLUIDOS;
        /// <summary>La línea l es de Unión Láser.</summary>
        internal const string ES_UNION_LASER = @"EXISTS (SELECT 1 FROM dbo.vstLinPedidoVtaComisiones AS u
                  WHERE u.[Nº Orden] = l.[Nº Orden]
                    AND LOWER(u.Familia) = N'unionlaser'
                    AND (u.Grupo IS NULL OR LOWER(u.Grupo) <> N'otros aparatos'))";

        /// <summary>
        /// La parte de Unión Láser con las reglas de prdInformeResumenVentas2022:
        /// - Facturas: LinPedidoVta + CabFacturaVta + VendedorLinPedidoVta (vendedor de la línea), empresa 1 y la 3 con origen 1,
        ///   periodo y mismo periodo un año antes (cada uno por separado, como el procedimiento, que lo repite entero).
        /// - Albaranes (solo si @SoloFacturas = 0, y solo el año actual): CabAlbaránVta + LinPedidoVta + CabPedidoVta +
        ///   VendedoresPedidoGrupoProducto (o el vendedor del pedido), FDM, estado 2, empresa 1 (el procedimiento guarda como origen la
        ///   empresa del albarán, así que de la 3 no entra ninguno).
        /// - Mismos clientes excluidos (3433, 11736, 11948), línea con grupo y suma por documento convertida a money como #Ventas.
        /// - «Unión Láser» = el criterio de las comisiones (EtiquetaUnionLaser.PredicadoFiltro) sobre la misma vista
        ///   vstLinPedidoVtaComisiones: familia «unionlaser» y grupo distinto de «otros aparatos» (un grupo NULL cuenta, como en EF6 con
        ///   la semántica de nulos de C#). SIN el renting al 75 % de las comisiones.
        /// Sin medir contra datos reales: Carlos la mide y la contrasta con un mes real contra el oficial.
        /// </summary>
        internal const string SQL_UNION_LASER = @"
SELECT RTRIM(d.Vendedor) AS Vendedor, d.Grupo, d.Anterior, SUM(d.Venta) AS Venta
FROM (
    SELECT v.Vendedor AS Vendedor, 'FAC' AS Grupo, p.Anterior, CAST(SUM(l.[Base Imponible]) AS money) AS Venta
    FROM (VALUES (CAST(0 AS bit), @Desde, @Hasta), (CAST(1 AS bit), @DesdeAnterior, @HastaAnterior)) AS p(Anterior, Desde, Hasta)
    INNER JOIN dbo.CabFacturaVta AS c ON c.Fecha BETWEEN p.Desde AND p.Hasta
    INNER JOIN dbo.LinPedidoVta AS l ON l.Empresa = c.Empresa AND l.[Nº Factura] = c.Número
    INNER JOIN dbo.VendedorLinPedidoVta AS v ON l.[Nº Orden] = v.Id
    WHERE " + FILTRO_FACTURAS + @"
      AND " + ES_UNION_LASER + @"
    GROUP BY p.Anterior, c.Empresa, c.Origen, v.Vendedor, c.Número

    UNION ALL

    SELECT ISNULL(v.Vendedor, cp.Vendedor) AS Vendedor, 'ALB' AS Grupo, CAST(0 AS bit) AS Anterior,
           CAST(SUM(l.[Base Imponible]) AS money) AS Venta
    FROM dbo.CabAlbaránVta AS c
    INNER JOIN dbo.LinPedidoVta AS l ON l.Empresa = c.Empresa AND l.[Nº Albarán] = c.Número
    INNER JOIN dbo.CabPedidoVta AS cp ON l.Empresa = cp.Empresa AND l.Número = cp.Número
    LEFT JOIN dbo.VendedoresPedidoGrupoProducto AS v ON v.Empresa = l.Empresa AND v.Pedido = l.Número AND v.GrupoProducto = l.Grupo
    WHERE @SoloFacturas = 0
      AND c.Fecha BETWEEN @Desde AND @Hasta
      AND " + FILTRO_ALBARANES + @"
      AND " + ES_UNION_LASER + @"
    GROUP BY c.Empresa, cp.Origen, ISNULL(v.Vendedor, cp.Vendedor), l.[Nº Albarán]
) AS d
GROUP BY RTRIM(d.Vendedor), d.Grupo, d.Anterior";

        /// <summary>
        /// Las fechas como las pone el procedimiento: día completo (00:00:00 a 23:59:59) y el año anterior con DATEADD(yy, -1) de
        /// esas mismas (un 29/02 pasa a 28/02, igual en C# que en SQL).
        /// </summary>
        internal static (DateTime Desde, DateTime Hasta, DateTime DesdeAnterior, DateTime HastaAnterior) Periodos(DateTime fechaDesde, DateTime fechaHasta)
        {
            DateTime desde = fechaDesde.Date;
            DateTime hasta = fechaHasta.Date.AddDays(1).AddSeconds(-1);
            return (desde, hasta, desde.AddYears(-1), hasta.AddYears(-1));
        }

        internal static object[] Parametros(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas)
        {
            var periodos = Periodos(fechaDesde, fechaHasta);
            return new object[]
            {
                new SqlParameter("@Desde", SqlDbType.DateTime) { Value = periodos.Desde },
                new SqlParameter("@Hasta", SqlDbType.DateTime) { Value = periodos.Hasta },
                new SqlParameter("@DesdeAnterior", SqlDbType.DateTime) { Value = periodos.DesdeAnterior },
                new SqlParameter("@HastaAnterior", SqlDbType.DateTime) { Value = periodos.HastaAnterior },
                new SqlParameter("@SoloFacturas", SqlDbType.Bit) { Value = soloFacturas }
            };
        }

        /// <summary>
        /// LA REGLA (pura): a cada fila oficial le resta su parte de Unión Láser (mismo vendedor y grupo). Las columnas oficiales se
        /// copian tal cual. La parte de Unión Láser de un vendedor y grupo que no tiene fila en el oficial se descarta: el oficial no la
        /// cuenta (pasa con la fila del año anterior de un vendedor que este año solo tiene albaranes) y restarla rompería el cuadre.
        /// </summary>
        public static List<ResumenVentasUnionLaserDTO> Separar(IEnumerable<ResumenVentasDTO> oficial, IEnumerable<VentaUnionLaserDTO> unionLaser)
        {
            var partes = (unionLaser ?? Enumerable.Empty<VentaUnionLaserDTO>())
                .GroupBy(u => Clave(u.Vendedor, u.Grupo), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key,
                    g => (Actual: g.Where(u => !u.Anterior).Sum(u => u.Venta), Anterior: g.Where(u => u.Anterior).Sum(u => u.Venta)),
                    StringComparer.OrdinalIgnoreCase);

            var resultado = new List<ResumenVentasUnionLaserDTO>();
            foreach (ResumenVentasDTO fila in oficial ?? Enumerable.Empty<ResumenVentasDTO>())
            {
                partes.TryGetValue(Clave(fila.Vendedor, fila.Grupo), out var parte);
                ResumenVentasComparativaDTO comparativa = GeneradorPdfResumenVentas.Comparar(fila);

                decimal ulDiferencia = parte.Actual - parte.Anterior;
                decimal actual = comparativa.AnnoActual - parte.Actual;
                decimal anterior = comparativa.AnnoAnterior - parte.Anterior;

                resultado.Add(new ResumenVentasUnionLaserDTO
                {
                    Grupo = fila.Grupo,
                    Vendedor = fila.Vendedor,
                    NombreVendedor = fila.NombreVendedor,
                    VtaNV = fila.VtaNV,
                    VtaCV = fila.VtaCV,
                    VtaVC = fila.VtaVC,
                    VtaUL = fila.VtaUL,
                    VtaTotal = fila.VtaTotal,
                    AnnoActual = actual,
                    AnnoAnterior = anterior,
                    DiferenciaEuros = comparativa.DiferenciaEuros - ulDiferencia,
                    DiferenciaPorcentaje = GeneradorPdfResumenVentas.CalcularDiferenciaPorcentaje(actual, anterior),
                    UnionLaserActual = parte.Actual,
                    UnionLaserAnterior = parte.Anterior,
                    UnionLaserDiferencia = ulDiferencia
                });
            }
            return resultado;
        }

        private static string Clave(string vendedor, string grupo) => (vendedor ?? "").Trim() + "|" + (grupo ?? "").Trim();
    }
}
