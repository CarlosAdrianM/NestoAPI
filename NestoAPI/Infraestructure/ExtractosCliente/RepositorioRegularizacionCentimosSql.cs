using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>Novedad 1659 (Carlos 11/12/26): lecturas y escritura de la regularización de céntimos del extracto.</summary>
    public class RepositorioRegularizacionCentimosSql : IRepositorioRegularizacionCentimos
    {
        internal const string COLUMNAS = @"SELECT RTRIM(e.Empresa) AS Empresa, e.[Nº Orden] AS NumOrden, RTRIM(e.[Número]) AS Cliente, RTRIM(e.Contacto) AS Contacto,
       RTRIM(e.[Nº Documento]) AS Documento, RTRIM(e.Efecto) AS Efecto, e.ImportePdte, RTRIM(e.[Delegación]) AS Delegacion,
       RTRIM(e.FormaVenta) AS FormaVenta, RTRIM(e.FormaPago) AS FormaPago, RTRIM(e.Vendedor) AS Vendedor, RTRIM(e.Ruta) AS Ruta,
       RTRIM(e.TipoApunte) AS TipoApunte, e.Importe, e.Fecha, RTRIM(e.Concepto) AS Concepto
FROM dbo.ExtractoCliente e";

        internal const string SQL_APUNTES_FACTURA = COLUMNAS + @"
WHERE e.Empresa = @empresa AND e.[Nº Documento] = @documento AND e.TipoApunte IN ('2', '3')
ORDER BY e.[Nº Orden]";

        internal const string SQL_APUNTES_CENTIMO = @"SELECT TOP (@maximo) x.* FROM (" + COLUMNAS + @"
WHERE e.Empresa = @empresa AND e.[Número] = @cliente AND e.ImportePdte <> 0 AND ABS(e.ImportePdte) <= 0.01) x
ORDER BY x.NumOrden";

        internal const string SQL_TOTAL_PREPAGOS = "SELECT ISNULL(SUM(Importe), 0) FROM dbo.Prepagos WHERE Empresa = @empresa AND Factura = @factura";

        /// <summary>
        /// NestoAPI#928: una fila por prepago facturado en la factura, con su origen (columna fuera del EDMX, Scripts/Prepagos_Origen.sql) y su
        /// concepto, y en cada fila las unidades facturadas: |Cantidad| de las líneas de producto (TipoLinea 1) de esa factura con Total distinto
        /// de cero (un regalo a 0 no redondea nada). Solo se lanza con una diferencia de más de un céntimo y no más de 0,10 €.
        /// </summary>
        internal const string SQL_DATOS_TOLERANCIA = @"SELECT RTRIM(p.Origen) AS Origen, p.ConceptoAdicional AS Concepto, u.Unidades
FROM dbo.Prepagos p
CROSS JOIN (SELECT ISNULL(SUM(ABS(CAST(l.Cantidad AS int))), 0) AS Unidades
            FROM dbo.LinPedidoVta l
            WHERE l.Empresa = @empresa AND l.[Nº Factura] = @factura AND l.TipoLinea = @tipoProducto AND l.Total <> 0) u
WHERE p.Empresa = @empresa AND p.Factura = @factura";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario)";

        private readonly NVEntities db;
        private readonly IContabilidadService contabilidad;

        public RepositorioRegularizacionCentimosSql(NVEntities db, IContabilidadService contabilidad = null)
        {
            this.db = db;
            this.contabilidad = contabilidad;
        }

        private IContabilidadService Contabilidad => contabilidad ?? new ContabilidadService();

        public async Task<decimal> TotalPrepagosFactura(string empresa, string factura)
            => (await db.Database.SqlQuery<decimal>(SQL_TOTAL_PREPAGOS,
                    new SqlParameter("@empresa", empresa ?? string.Empty), new SqlParameter("@factura", factura ?? string.Empty))
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<DatosToleranciaPrepago> DatosToleranciaFactura(string empresa, string factura)
        {
            List<FilaDatosTolerancia> filas = await db.Database.SqlQuery<FilaDatosTolerancia>(SQL_DATOS_TOLERANCIA,
                    new SqlParameter("@empresa", empresa ?? string.Empty), new SqlParameter("@factura", factura ?? string.Empty),
                    new SqlParameter("@tipoProducto", Constantes.TiposLineaVenta.PRODUCTO))
                .ToListAsync().ConfigureAwait(false);
            return new DatosToleranciaPrepago
            {
                Prepagos = filas.Select(f => new PrepagoOrigen { Origen = f.Origen, Concepto = f.Concepto }).ToList(),
                Unidades = filas.Count == 0 ? 0 : filas[0].Unidades
            };
        }

        internal class FilaDatosTolerancia
        {
            public string Origen { get; set; }
            public string Concepto { get; set; }
            public int Unidades { get; set; }
        }

        public Task<List<ApunteRedondeo>> ApuntesFactura(string empresa, string factura)
            => db.Database.SqlQuery<ApunteRedondeo>(SQL_APUNTES_FACTURA,
                    new SqlParameter("@empresa", empresa ?? string.Empty), new SqlParameter("@documento", factura ?? string.Empty))
                .ToListAsync();

        public Task<List<ApunteRedondeo>> ApuntesCentimo(string empresa, string cliente, int maximo)
            => db.Database.SqlQuery<ApunteRedondeo>(SQL_APUNTES_CENTIMO,
                    new SqlParameter("@maximo", maximo), new SqlParameter("@empresa", empresa ?? string.Empty),
                    new SqlParameter("@cliente", cliente ?? string.Empty))
                .ToListAsync();

        /// <summary>Si quien lo crea usa otro contexto: si ESE tiene una transacción abierta (además de la de este y la ambiente).</summary>
        public Func<bool> TransaccionDeFuera { get; set; }

        public bool HayTransaccionAbierta() => (TransaccionDeFuera?.Invoke() ?? false)
            || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null;

        /// <summary>Los pendientes actuales de esos Nº Orden (una consulta, un parámetro por apunte).</summary>
        private async Task<Dictionary<int, decimal>> Pendientes(string empresa, IList<int> numOrdenes)
        {
            if (numOrdenes.Count == 0)
            {
                return new Dictionary<int, decimal>();
            }
            string lista = string.Join(", ", numOrdenes.Select((n, i) => "@n" + i));
            var parametros = new List<object> { new SqlParameter("@empresa", empresa ?? string.Empty) };
            parametros.AddRange(numOrdenes.Select((n, i) => (object)new SqlParameter("@n" + i, n)));
            List<PendienteApunte> filas = await db.Database.SqlQuery<PendienteApunte>(
                $"SELECT [Nº Orden] AS NumOrden, ImportePdte FROM dbo.ExtractoCliente WHERE Empresa = @empresa AND [Nº Orden] IN ({lista})",
                parametros.ToArray()).ToListAsync().ConfigureAwait(false);
            return filas.ToDictionary(f => f.NumOrden, f => f.ImportePdte);
        }

        internal class PendienteApunte
        {
            public int NumOrden { get; set; }
            public decimal ImportePdte { get; set; }
        }

        public async Task<RegularizacionHecha> Regularizar(string clave, List<ApunteRedondeo> apuntes, Func<ApunteRedondeo, string> concepto,
            string diario, string usuario, string tablaRastro)
        {
            if (apuntes == null || apuntes.Count == 0)
            {
                return null;
            }
            db.Database.CommandTimeout = 120;
            string usuarioCorto = string.IsNullOrEmpty(usuario) || usuario.Length <= 30 ? usuario : usuario.Substring(0, 30);
            // Una sola empresa por llamada (prdContabilizar va por empresa y diario; las dos llamadas de hoy son de una empresa).
            string empresa = apuntes[0].Empresa?.Trim();
            RegularizacionHecha hecha = null;
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Regularizar céntimos ({clave})", async u =>
            {
                var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
                _ = await db.Database.ExecuteSqlCommandAsync(
                    "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000",
                    bloqueo, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = clave }).ConfigureAwait(false);
                if (bloqueo.Value is int r && r < 0)
                {
                    throw new NestoBusinessException("Otra persona está regularizando ahora mismo los céntimos de este cliente. Espere un momento y vuelva a intentarlo.")
                    { StatusCode = HttpStatusCode.Conflict };
                }
                // Vuelve a leer: solo los que siguen con el mismo pendiente (otra petición o un cobro pueden haberlos cambiado).
                Dictionary<int, decimal> ahora = await Pendientes(empresa, apuntes.Select(a => a.NumOrden).ToList()).ConfigureAwait(false);
                List<ApunteRedondeo> siguen = apuntes.Where(a => a.Empresa?.Trim() == empresa
                    && ahora.TryGetValue(a.NumOrden, out decimal p) && RoundingHelper.DosDecimalesRound(p) == RoundingHelper.DosDecimalesRound(a.ImportePdte)).ToList();
                if (siguen.Count == 0)
                {
                    return null;
                }
                DateTime hoy = DateTime.Today, momento = DateTime.Now;
                List<PreContabilidad> lineas = siguen.SelectMany(a => RegularizacionRedondeoExtracto.Lineas(a, concepto(a), diario, usuarioCorto, hoy, momento)).ToList();
                int asiento = await Contabilidad.CrearLineasYContabilizarDiario(lineas, db).ConfigureAwait(false);
                if (asiento <= 0)
                {
                    throw new InvalidOperationException($"prdContabilizar no ha dado asiento para el redondeo ({clave}).");
                }
                string anterior = JsonConvert.SerializeObject(siguen.Select(a => new { a.Empresa, a.NumOrden, a.Cliente, a.Documento, a.Efecto, a.TipoApunte, a.ImportePdte }));
                string nuevo = JsonConvert.SerializeObject(new
                {
                    Asiento = asiento,
                    Diario = diario,
                    Neto = siguen.Sum(a => RoundingHelper.DosDecimalesRound(a.ImportePdte)),
                    Cuentas = siguen.Select(a => RegularizacionRedondeoExtracto.CuentaRegularizacion(a.ImportePdte)).Distinct()
                });
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                    new SqlParameter("@Tabla", tablaRastro), new SqlParameter("@Anterior", anterior),
                    new SqlParameter("@Nuevo", nuevo), new SqlParameter("@Usuario", (object)usuarioCorto ?? DBNull.Value)).ConfigureAwait(false);
                hecha = new RegularizacionHecha { Asiento = asiento, Apuntes = siguen };
                return hecha;
            }, async () =>
            {
                if (hecha == null)
                {
                    return null;
                }
                Dictionary<int, decimal> despues = await Pendientes(empresa, hecha.Apuntes.Select(a => a.NumOrden).ToList()).ConfigureAwait(false);
                List<int> conPendiente = hecha.Apuntes.Where(a => !despues.TryGetValue(a.NumOrden, out decimal p) || p != 0).Select(a => a.NumOrden).ToList();
                return conPendiente.Count == 0 ? null : $"tras el asiento {hecha.Asiento} siguen con pendiente los apuntes {string.Join(", ", conPendiente.Take(10))}";
            }).ConfigureAwait(false);
        }
    }
}
