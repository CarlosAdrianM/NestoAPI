using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.PlazoLegalPago
{
    public interface ILectorPlazoPagoProveedores
    {
        /// <summary>Las facturas de proveedor contabilizadas entre los dos días (incluidos), con sus efectos y pagos resumidos.</summary>
        Task<List<FacturaProveedorPlazo>> Leer(string empresa, DateTime facturasDesde, DateTime facturasHasta);
    }

    /// <summary>
    /// NestoAPI#923: UNA consulta de solo lectura (NOLOCK), adaptada del script de control de Carlos. Factura = ExtractoProveedor TipoApunte 1;
    /// sus efectos = TipoApunte 2 del mismo proveedor y NºDocumento; el pago = el TipoApunte 3 con el que LiquidacionesProveedores los liquida
    /// (se guarda la pareja en los dos sentidos: basta buscar por [Nº Orden]). Trae también lo que se excluye, para poder contarlo.
    /// SIN MEDIR contra la base real (ver docs/claude/compras.md).
    /// </summary>
    public class LectorPlazoPagoProveedoresSql : ILectorPlazoPagoProveedores
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (plazo de pago a proveedores)";
        internal const int TIMEOUT_SEGUNDOS = 60;
        /// <summary>Un resto de hasta 5 céntimos es redondeo, no deuda.</summary>
        internal const decimal TOLERANCIA = 0.05M;

        internal const string SQL_FACTURAS = @"
WITH Efectos AS (
    SELECT e.[Número], e.[NºDocumento], COUNT(*) AS Efectos,
           SUM(CASE WHEN ABS(e.ImportePdte) > @tolerancia THEN 1 ELSE 0 END) AS EfectosPendientes,
           SUM(CASE WHEN p.UltimoPago IS NOT NULL THEN 1 ELSE 0 END) AS EfectosPagados,
           MAX(p.UltimoPago) AS UltimoPago
    FROM ExtractoProveedor e WITH (NOLOCK)
    LEFT JOIN (SELECT lp.[Nº Orden] AS Efecto, MAX(pago.Fecha) AS UltimoPago
               FROM LiquidacionesProveedores lp WITH (NOLOCK)
               INNER JOIN ExtractoProveedor pago WITH (NOLOCK)
                       ON pago.Empresa = lp.Empresa AND pago.[NºOrden] = lp.[Nº Orden Liq] AND pago.TipoApunte = @pago
               WHERE lp.Empresa = @empresa
               GROUP BY lp.[Nº Orden]) p ON p.Efecto = e.[NºOrden]
    WHERE e.Empresa = @empresa AND e.TipoApunte = @cartera AND e.Fecha >= @desde
    GROUP BY e.[Número], e.[NºDocumento]
), Albaranes AS (
    SELECT l.[NºProveedor], l.[NºFactura], MAX(l.[FechaAlbarán]) AS FechaAlbaran
    FROM LinPedidoCmp l WITH (NOLOCK)
    WHERE l.Empresa = @empresa AND l.[NºFactura] IS NOT NULL AND l.[FechaAlbarán] IS NOT NULL
    GROUP BY l.[NºProveedor], l.[NºFactura]
)
SELECT RTRIM(f.[Número]) AS Proveedor, RTRIM(pr.Nombre) AS Nombre, RTRIM(ISNULL(pr.[CIF/NIF], f.[CIF/NIF])) AS Nif, RTRIM(pr.IVA) AS IvaProveedor, RTRIM(pr.CodPostal) AS CodPostalProveedor,
       RTRIM(pr.Grupo) AS GrupoProveedor, RTRIM(f.[NºDocumento]) AS Documento, RTRIM(f.[NºDocumentoProv]) AS DocumentoProveedor,
       f.Fecha AS FechaContable, ISNULL(f.FechaProveedor, f.Fecha) AS FechaFactura, a.FechaAlbaran, f.Importe,
       ISNULL(e.Efectos, 0) AS Efectos, ISNULL(e.EfectosPendientes, 0) AS EfectosPendientes, ISNULL(e.EfectosPagados, 0) AS EfectosPagados, e.UltimoPago
FROM ExtractoProveedor f WITH (NOLOCK)
LEFT JOIN Proveedores pr WITH (NOLOCK) ON pr.Empresa = f.Empresa AND pr.[Número] = f.[Número] AND pr.Contacto = f.Contacto
LEFT JOIN Efectos e ON e.[Número] = f.[Número] AND e.[NºDocumento] = f.[NºDocumento]
LEFT JOIN Albaranes a ON a.[NºProveedor] = f.[Número] AND a.[NºFactura] = f.[NºDocumento]
WHERE f.Empresa = @empresa AND f.TipoApunte = @factura AND f.Fecha >= @desde AND f.Fecha < @hastaExclusivo";

        private readonly string cadenaConexion;

        public LectorPlazoPagoProveedoresSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static LectorPlazoPagoProveedoresSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorPlazoPagoProveedoresSql(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public async Task<List<FacturaProveedorPlazo>> Leer(string empresa, DateTime facturasDesde, DateTime facturasHasta)
        {
            var facturas = new List<FacturaProveedorPlazo>();
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_FACTURAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa });
                _ = comando.Parameters.Add(new SqlParameter("@factura", SqlDbType.Char, 3) { Value = "1" });
                _ = comando.Parameters.Add(new SqlParameter("@cartera", SqlDbType.Char, 3) { Value = Constantes.TiposExtractoCliente.CARTERA });
                _ = comando.Parameters.Add(new SqlParameter("@pago", SqlDbType.Char, 3) { Value = Constantes.TiposExtractoCliente.PAGO });
                _ = comando.Parameters.Add(new SqlParameter("@tolerancia", SqlDbType.Money) { Value = TOLERANCIA });
                _ = comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = facturasDesde.Date });
                _ = comando.Parameters.Add(new SqlParameter("@hastaExclusivo", SqlDbType.DateTime) { Value = facturasHasta.Date.AddDays(1) });
                await conexion.OpenAsync().ConfigureAwait(false);
                using (SqlDataReader r = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await r.ReadAsync().ConfigureAwait(false))
                    {
                        facturas.Add(new FacturaProveedorPlazo
                        {
                            Proveedor = Texto(r["Proveedor"]),
                            Nombre = Texto(r["Nombre"]),
                            Nif = Texto(r["Nif"]),
                            IvaProveedor = Texto(r["IvaProveedor"]),
                            CodPostalProveedor = Texto(r["CodPostalProveedor"]),
                            GrupoProveedor = Texto(r["GrupoProveedor"]),
                            Documento = Texto(r["Documento"]),
                            DocumentoProveedor = Texto(r["DocumentoProveedor"]),
                            FechaContable = Convert.ToDateTime(r["FechaContable"]),
                            FechaFactura = Convert.ToDateTime(r["FechaFactura"]),
                            FechaAlbaran = Fecha(r["FechaAlbaran"]),
                            Importe = Convert.ToDecimal(r["Importe"]),
                            Efectos = Convert.ToInt32(r["Efectos"]),
                            EfectosPendientes = Convert.ToInt32(r["EfectosPendientes"]),
                            EfectosPagados = Convert.ToInt32(r["EfectosPagados"]),
                            UltimoPago = Fecha(r["UltimoPago"])
                        });
                    }
                }
            }
            return facturas;
        }

        private static string Texto(object valor) => valor == DBNull.Value ? null : Convert.ToString(valor).Trim();
        private static DateTime? Fecha(object valor) => valor == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(valor);
    }

    public class ServicioPlazoPagoProveedores
    {
        /// <summary>Una factura puede haberse contabilizado mucho antes de pagarse: se leen las de estos meses antes del periodo.</summary>
        internal const int MESES_ANTES = 36;
        internal const int MESES_MAXIMO = 36;
        public const string MENSAJE_FECHAS = "La fecha «desde» no puede ser posterior a la fecha «hasta».";
        public const string MENSAJE_FUTURO = "El periodo todavía no ha empezado: elija una fecha «desde» que no sea futura.";
        public static readonly string MENSAJE_PERIODO = $"El periodo no puede pasar de {MESES_MAXIMO} meses.";
        public static readonly string MENSAJE_CRITERIO = $"El criterio indicado no existe. Puede usar: {ReglaPlazoPagoProveedores.ClavesDeCriterio}.";

        private readonly ILectorPlazoPagoProveedores lector;
        private readonly Func<DateTime> hoy;

        public ServicioPlazoPagoProveedores(ILectorPlazoPagoProveedores lector, Func<DateTime> hoy = null)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.hoy = hoy ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()).Date);
        }

        /// <summary>El indicador (con Error = null) o por qué no se puede calcular (400). Sin fechas, lo que va del año.</summary>
        public async Task<(PlazoPagoProveedoresDTO Resultado, string Error)> Calcular(string empresa, DateTime? desde, DateTime? hasta, bool detalle, string criterio)
        {
            DateTime dia = hoy().Date;
            DateTime fin = (hasta ?? dia).Date;
            DateTime inicio = (desde ?? new DateTime(fin.Year, 1, 1)).Date;
            string error = inicio > fin ? MENSAJE_FECHAS
                : inicio > dia ? MENSAJE_FUTURO
                : fin >= inicio.AddMonths(MESES_MAXIMO) ? MENSAJE_PERIODO
                : !string.IsNullOrWhiteSpace(criterio) && ReglaPlazoPagoProveedores.NormalizarCriterio(criterio) == null ? MENSAJE_CRITERIO
                : null;
            if (error != null)
            {
                return (null, error);
            }
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            DateTime facturasDesde = inicio.AddMonths(-MESES_ANTES);
            List<FacturaProveedorPlazo> facturas = await lector.Leer(emp, facturasDesde, fin <= dia ? fin : dia).ConfigureAwait(false);
            PlazoPagoProveedoresDTO resultado = ReglaPlazoPagoProveedores.Calcular(facturas, inicio, fin, dia, detalle, criterio);
            resultado.Empresa = emp;
            resultado.Avisos.Add($"Se han leído las facturas contabilizadas desde el {facturasDesde:dd/MM/yyyy}: una anterior no sale, aunque se haya pagado en el periodo o siga pendiente.");
            return (resultado, null);
        }
    }
}
