using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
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
    /// <summary>Sugerencia 1714: lecturas y escritura de «Desliquidar» contra la BD (listas de Nº Orden enteros: van en el texto, sin riesgo).</summary>
    public class RepositorioDesliquidarSql : IRepositorioDesliquidar
    {
        internal const string SQL_MOVIMIENTOS = @"SELECT e.[Nº Orden] AS NumOrden, RTRIM(e.[Número]) AS Cliente, RTRIM(e.Contacto) AS Contacto, e.Fecha,
       RTRIM(e.TipoApunte) AS TipoApunte, RTRIM(e.[Nº Documento]) AS Documento, RTRIM(e.Efecto) AS Efecto, RTRIM(e.Concepto) AS Concepto,
       e.Importe, e.ImportePdte, e.Remesa
FROM dbo.ExtractoCliente e
WHERE e.Empresa = @empresa AND e.[Nº Orden] IN ({0})";

        internal const string SQL_FILAS = @"SELECT [Nº Orden] AS NumOrden, [Nº Orden Liq] AS NumOrdenLiq, Fecha, Importe, Asiento
FROM dbo.LiquidacionesClientes
WHERE Empresa = @empresa AND ([Nº Orden] IN ({0}) OR [Nº Orden Liq] IN ({0}))";

        internal const string SQL_FILAS_ASIENTOS = @"SELECT [Nº Orden] AS NumOrden, [Nº Orden Liq] AS NumOrdenLiq, Fecha, Importe, Asiento
FROM dbo.LiquidacionesClientes
WHERE Empresa = @empresa AND Asiento IN ({0})";

        internal const string SQL_APUNTES = @"SELECT c.Asiento, RTRIM(c.Diario) AS Diario, RTRIM(c.[Nº Cuenta]) AS Cuenta, c.Debe, c.Haber, c.Fecha
FROM dbo.Contabilidad c
WHERE c.Empresa = @empresa AND c.Asiento IN ({0})";

        /// <summary>Sin la tabla (Scripts/CobrosReservados.sql sin lanzar), ninguna reserva.</summary>
        internal const string SQL_RESERVAS = @"
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NULL
    SELECT CAST(0 AS int) AS Id, CAST('' AS varchar(20)) AS Estado, CAST(0 AS int) AS NumOrdenCobro, CAST(0 AS int) AS NumOrdenEfecto,
           CAST(NULL AS int) AS NumOrdenImpagado, CAST(NULL AS int) AS NumOrdenGastos WHERE 1 = 0
ELSE
    SELECT Id, RTRIM(Estado) AS Estado, NumOrdenCobro, NumOrdenEfecto, NumOrdenImpagado, NumOrdenGastos
    FROM dbo.CobrosReservados
    WHERE Empresa = @empresa AND (NumOrdenCobro IN ({0}) OR NumOrdenEfecto IN ({0}) OR NumOrdenImpagado IN ({0}) OR NumOrdenGastos IN ({0}))";

        internal const string SQL_FILAS_PAREJA = @"SELECT COUNT(*) FROM dbo.LiquidacionesClientes
WHERE Empresa = @empresa AND (([Nº Orden] = @uno AND [Nº Orden Liq] = @otro) OR ([Nº Orden] = @otro AND [Nº Orden Liq] = @uno))";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario)";

        private readonly NVEntities db;

        public RepositorioDesliquidarSql(NVEntities db)
        {
            this.db = db;
        }

        internal static string Lista(IEnumerable<int> numeros) => string.Join(", ", numeros.Distinct().OrderBy(n => n));

        private Task<List<T>> Consultar<T>(string plantilla, string empresa, IEnumerable<int> numeros)
            => db.Database.SqlQuery<T>(string.Format(plantilla, Lista(numeros)), new SqlParameter("@empresa", empresa ?? string.Empty)).ToListAsync();

        public async Task<DatosDesliquidar> Leer(string empresa, int movimiento)
        {
            List<FilaLiquidacionCliente> delMovimiento = await Consultar<FilaLiquidacionCliente>(SQL_FILAS, empresa, new[] { movimiento }).ConfigureAwait(false);
            var implicados = new HashSet<int> { movimiento };
            foreach (FilaLiquidacionCliente f in delMovimiento)
            {
                _ = implicados.Add(f.NumOrden);
                _ = implicados.Add(f.NumOrdenLiq);
            }
            List<MovimientoDesliquidar> movimientos = await Consultar<MovimientoDesliquidar>(SQL_MOVIMIENTOS, empresa, implicados).ConfigureAwait(false);
            if (!movimientos.Any(m => m.NumOrden == movimiento))
            {
                return null;
            }
            var datos = new DatosDesliquidar
            {
                Empresa = empresa,
                Movimiento = movimiento,
                Movimientos = movimientos.GroupBy(m => m.NumOrden).ToDictionary(g => g.Key, g => g.First()),
                Hoy = DateTime.Today
            };
            if (delMovimiento.Count == 0)
            {
                return datos;
            }
            // Todas las filas de cualquiera de los implicados (para saber por qué extremo resuelve el procedimiento sin ambigüedad).
            datos.Filas = await Consultar<FilaLiquidacionCliente>(SQL_FILAS, empresa, implicados).ConfigureAwait(false);
            List<int> asientos = datos.Filas.Where(f => f.Asiento.HasValue).Select(f => f.Asiento.Value).Distinct().ToList();
            if (asientos.Count > 0)
            {
                datos.FilasDeLosAsientos = await Consultar<FilaLiquidacionCliente>(SQL_FILAS_ASIENTOS, empresa, asientos).ConfigureAwait(false);
                datos.Apuntes = await Consultar<ApunteAsientoLiquidacion>(SQL_APUNTES, empresa, asientos).ConfigureAwait(false);
            }
            datos.Reservas = await Consultar<ReservaCobroDesliquidar>(SQL_RESERVAS, empresa, implicados).ConfigureAwait(false);
            return datos;
        }

        public Task TodoONada(string operacion, Func<Task> cuerpo, Func<Task<string>> postcondicion)
            => UnidadDeTrabajo.TodoONadaAsync(db, operacion, _ => cuerpo(), postcondicion);

        public async Task Bloquear(string empresa, IEnumerable<int> numOrdenes)
        {
            foreach (int numOrden in numOrdenes.Distinct().OrderBy(n => n))
            {
                var r = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
                _ = await db.Database.ExecuteSqlCommandAsync(
                    "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000",
                    r, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = $"ExtractoCliente/{empresa?.Trim()}/{numOrden}" }).ConfigureAwait(false);
                if (r.Value is int resultado && resultado < 0)
                {
                    throw new NestoBusinessException("Otra persona está tocando ahora mismo estos movimientos. Espere un momento y vuelva a intentarlo.")
                    { StatusCode = HttpStatusCode.Conflict };
                }
            }
        }

        public Task Desliquidar(string empresa, int numOrden) => ProcedimientoDesliquidar.EjecutarAsync(db, empresa, numOrden);

        public async Task<int> FilasDeLaPareja(string empresa, int uno, int otro)
            => (await db.Database.SqlQuery<int>(SQL_FILAS_PAREJA, new SqlParameter("@empresa", empresa ?? string.Empty),
                new SqlParameter("@uno", uno), new SqlParameter("@otro", otro)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<MovimientoDesliquidar> LeerMovimiento(string empresa, int numOrden)
            => (await Consultar<MovimientoDesliquidar>(SQL_MOVIMIENTOS, empresa, new[] { numOrden }).ConfigureAwait(false)).FirstOrDefault();

        public Task ApuntarRastro(string anterior, string nuevo, string usuario)
        {
            string corto = string.IsNullOrEmpty(usuario) || usuario.Length <= 50 ? usuario : usuario.Substring(0, 50);
            return db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                new SqlParameter("@Tabla", ReglaDesliquidar.TABLA_RASTRO), new SqlParameter("@Anterior", anterior),
                new SqlParameter("@Nuevo", nuevo), new SqlParameter("@Usuario", (object)corto ?? DBNull.Value));
        }
    }
}
