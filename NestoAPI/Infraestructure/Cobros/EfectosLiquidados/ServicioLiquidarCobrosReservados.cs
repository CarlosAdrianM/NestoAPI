using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>Una reserva viva de un recibo girado cuyo impagado ya ha llegado, con lo pendiente de cada apunte.</summary>
    public class ReservaConImpagado
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public int NumOrdenCobro { get; set; }
        /// <summary>Negativo (saldo a favor del cliente).</summary>
        public decimal PendienteCobro { get; set; }
        public int NumOrdenImpagado { get; set; }
        public decimal PendienteImpagado { get; set; }
        public int? NumOrdenGastos { get; set; }
        public decimal? PendienteGastos { get; set; }
    }

    /// <summary>Lo que se ha hecho (o se haría, en ensayo) con una reserva.</summary>
    public class LiquidacionReservaDTO
    {
        public int ReservaId { get; set; }
        public string Cliente { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public int NumOrdenCobro { get; set; }
        public int NumOrdenImpagado { get; set; }
        public int? NumOrdenGastos { get; set; }
        /// <summary>Lo que queda pendiente de cada uno después (en ensayo, lo previsto).</summary>
        public decimal PendienteCobro { get; set; }
        public decimal PendienteImpagado { get; set; }
        public decimal PendienteGastos { get; set; }
        /// <summary>Liquidado o LiquidadoEnParte (null si ha fallado).</summary>
        public string Estado { get; set; }
        public string Error { get; set; }
    }

    public class ResultadoLiquidarReservasDTO
    {
        public bool Ensayo { get; set; }
        public List<LiquidacionReservaDTO> Reservas { get; set; } = new List<LiquidacionReservaDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de la liquidación de un cobro reservado cuando llega la devolución: el cobro contra el impagado y, si sobra, contra
    /// los «Gastos Impagado …». prdLiquidar liquida en parte (el menor queda a 0 y el mayor con la diferencia), así que se simula igual.
    /// Liquidado si los tres quedan a 0; si no (sobra cobro o faltan gastos), LiquidadoEnParte, y lo que queda lo resuelve Administración.
    /// </summary>
    public static class ReglaLiquidacionReserva
    {
        public static LiquidacionReservaDTO Simular(ReservaConImpagado r)
        {
            decimal cobro = -r.PendienteCobro;
            decimal impagado = r.PendienteImpagado;
            decimal gastos = r.PendienteGastos ?? 0;
            decimal x = Math.Min(cobro, impagado);
            cobro -= x;
            impagado -= x;
            if (cobro > 0 && gastos > 0)
            {
                decimal y = Math.Min(cobro, gastos);
                cobro -= y;
                gastos -= y;
            }
            return Resultado(r, -cobro, impagado, gastos);
        }

        /// <summary>Si hay que liquidar también contra los gastos tras el impagado (queda cobro y hay gastos pendientes).</summary>
        public static bool HayQueLiquidarGastos(decimal pendienteCobroTrasImpagado, ReservaConImpagado r)
            => pendienteCobroTrasImpagado < 0 && r.NumOrdenGastos.HasValue && (r.PendienteGastos ?? 0) > 0;

        public static string Estado(decimal pendienteCobro, decimal pendienteImpagado, decimal pendienteGastos)
            => pendienteCobro == 0 && pendienteImpagado == 0 && pendienteGastos == 0
                ? ReglasEfectosLiquidados.ESTADO_LIQUIDADO
                : ReglasEfectosLiquidados.ESTADO_LIQUIDADO_EN_PARTE;

        public static LiquidacionReservaDTO Resultado(ReservaConImpagado r, decimal cobro, decimal impagado, decimal gastos) => new LiquidacionReservaDTO
        {
            ReservaId = r.Id,
            Cliente = r.Cliente,
            Documento = r.Documento,
            Efecto = r.Efecto,
            NumOrdenCobro = r.NumOrdenCobro,
            NumOrdenImpagado = r.NumOrdenImpagado,
            NumOrdenGastos = r.NumOrdenGastos,
            PendienteCobro = cobro,
            PendienteImpagado = impagado,
            PendienteGastos = gastos,
            Estado = Estado(cobro, impagado, gastos)
        };

        public static string Detalle(LiquidacionReservaDTO l, DateTime cuando)
            => $" {cuando:dd/MM/yyyy HH:mm}: liquidado con el impagado {l.NumOrdenImpagado}" +
               (l.NumOrdenGastos.HasValue ? $" y los gastos {l.NumOrdenGastos}" : string.Empty) +
               $"; queda cobro {ReglasEfectosLiquidados.Importe(-l.PendienteCobro)} €, impagado {ReglasEfectosLiquidados.Importe(l.PendienteImpagado)} €" +
               $", gastos {ReglasEfectosLiquidados.Importe(l.PendienteGastos)} €.";
    }

    public interface IRepositorioLiquidarReservas
    {
        /// <summary>Las reservas vivas de recibos girados con su impagado pendiente (y sus gastos, si los hay). UNA consulta.</summary>
        Task<List<ReservaConImpagado>> LeerReservasConImpagado();

        /// <summary>En UNA unidad de trabajo: prdLiquidar (cobro contra impagado y, si queda, contra gastos) y el estado de la reserva.</summary>
        Task<LiquidacionReservaDTO> Liquidar(ReservaConImpagado reserva, string usuario);
    }

    /// <summary>
    /// A3 (Carlos 11/12/26): cuando el banco devuelve un recibo cuyo cobro estaba reservado, liquida el impagado y sus gastos contra ese
    /// cobro. Cada reserva en su propia unidad de trabajo: un fallo deja esa reserva como estaba (ELMAH «[Cobros reservados]») y sigue
    /// con las demás. Se lanza por Hangfire tras contabilizar el fichero de impagados y en el job diario «cobros-reservados».
    /// </summary>
    public class ServicioLiquidarCobrosReservados
    {
        public const string PREFIJO = "[Cobros reservados]";
        internal const string USUARIO_SISTEMA = "NestoAPI";

        private readonly IRepositorioLiquidarReservas repositorio;
        private readonly Action<Exception> registrador;

        public ServicioLiquidarCobrosReservados(IRepositorioLiquidarReservas repositorio, Action<Exception> registrador = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.registrador = registrador ?? (e => ElmahHelper.Log(e));
        }

        public async Task<ResultadoLiquidarReservasDTO> Liquidar(bool ensayo, string usuario)
        {
            List<ReservaConImpagado> reservas = await repositorio.LeerReservasConImpagado().ConfigureAwait(false);
            var resultado = new ResultadoLiquidarReservasDTO { Ensayo = ensayo };
            foreach (ReservaConImpagado reserva in reservas)
            {
                if (ensayo)
                {
                    resultado.Reservas.Add(ReglaLiquidacionReserva.Simular(reserva));
                    continue;
                }
                try
                {
                    resultado.Reservas.Add(await repositorio.Liquidar(reserva, usuario ?? USUARIO_SISTEMA).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    var fallo = ReglaLiquidacionReserva.Resultado(reserva, reserva.PendienteCobro, reserva.PendienteImpagado, reserva.PendienteGastos ?? 0);
                    fallo.Estado = null;
                    fallo.Error = ex.Message;
                    resultado.Reservas.Add(fallo);
                    try
                    {
                        registrador(new Exception($"{PREFIJO} No se ha podido liquidar la reserva {reserva.Id} (cliente {reserva.Cliente}, " +
                            $"{ReglasEfectosLiquidados.Referencia(reserva.Documento, reserva.Efecto)}, cobro {reserva.NumOrdenCobro}, impagado {reserva.NumOrdenImpagado}): {ex.Message}", ex));
                    }
                    catch (Exception)
                    {
                        // El rastro nunca para el resto
                    }
                }
            }
            int liquidadas = resultado.Reservas.Count(r => r.Estado == ReglasEfectosLiquidados.ESTADO_LIQUIDADO);
            int enParte = resultado.Reservas.Count(r => r.Estado == ReglasEfectosLiquidados.ESTADO_LIQUIDADO_EN_PARTE);
            int fallos = resultado.Reservas.Count(r => r.Error != null);
            resultado.Mensaje = resultado.Reservas.Count == 0
                ? "No hay ningún cobro reservado con su devolución pendiente de liquidar."
                : (ensayo ? "Ensayo: " : string.Empty) + $"{liquidadas} liquidados del todo, {enParte} en parte" + (fallos > 0 ? $" y {fallos} con error (ver ELMAH)" : string.Empty) + ".";
            return resultado;
        }

        /// <summary>Punto de entrada de Hangfire (tras el fichero de impagados). Nunca lanza.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task EjecutarJob()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    var repo = new RepositorioEfectosLiquidadosSql(db);
                    if (!await repo.ExisteTabla().ConfigureAwait(false))
                    {
                        return;
                    }
                    _ = await new ServicioLiquidarCobrosReservados(repo).Liquidar(false, USUARIO_SISTEMA).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} La liquidación de los cobros reservados ha fallado: {ex.Message}", ex));
            }
        }
    }

    public partial class RepositorioEfectosLiquidadosSql : IRepositorioLiquidarReservas
    {
        internal const string OPERACION_LIQUIDAR = "Liquidar un cobro reservado";

        /// <summary>
        /// El impagado: tipo 4 del mismo cliente, documento y efecto, pendiente y que no es de gastos. Los gastos: «Gastos Impagado …» del
        /// mismo cliente y documento (y efecto), pendientes (prdContabilizarImpagadosSepa los apunta así).
        /// </summary>
        internal const string SQL_RESERVAS_CON_IMPAGADO = @"
SELECT cr.Id, RTRIM(cr.Empresa) AS Empresa, RTRIM(cr.Cliente) AS Cliente, RTRIM(cr.Documento) AS Documento, RTRIM(cr.Efecto) AS Efecto,
       cr.NumOrdenCobro, c.ImportePdte AS PendienteCobro, imp.NumOrden AS NumOrdenImpagado, imp.ImportePdte AS PendienteImpagado,
       g.NumOrden AS NumOrdenGastos, g.ImportePdte AS PendienteGastos
FROM dbo.CobrosReservados cr
INNER JOIN ExtractoCliente c ON c.Empresa = cr.Empresa AND c.[Nº Orden] = cr.NumOrdenCobro
CROSS APPLY (SELECT TOP 1 i.[Nº Orden] AS NumOrden, i.ImportePdte FROM ExtractoCliente i
             WHERE i.Empresa = cr.Empresa AND i.[Número] = cr.Cliente AND i.[Nº Documento] = cr.Documento AND ISNULL(i.Efecto, '') = cr.Efecto
               AND i.TipoApunte = '4' AND i.ImportePdte > 0 AND i.Concepto NOT LIKE 'Gastos Impagado %'
             ORDER BY i.[Nº Orden]) imp
OUTER APPLY (SELECT TOP 1 x.[Nº Orden] AS NumOrden, x.ImportePdte FROM ExtractoCliente x
             WHERE x.Empresa = cr.Empresa AND x.[Número] = cr.Cliente AND x.[Nº Documento] = cr.Documento AND ISNULL(x.Efecto, '') = cr.Efecto
               AND x.ImportePdte > 0 AND x.Concepto LIKE 'Gastos Impagado %'
             ORDER BY x.[Nº Orden]) g
WHERE cr.Estado IN ('Reservado', 'Avisado') AND cr.Estrategia = 'ReciboGirado' AND c.ImportePdte < 0
ORDER BY cr.Id";

        internal const string SQL_ACTUALIZAR_LIQUIDADA = @"
UPDATE dbo.CobrosReservados
SET Estado = @estado, FechaResolucion = GETDATE(), NumOrdenImpagado = @impagado, NumOrdenGastos = @gastos,
    Detalle = LEFT(ISNULL(Detalle, N'') + @mas, 1000)
WHERE Id = @id AND Estado IN ('Reservado', 'Avisado')";

        public Task<List<ReservaConImpagado>> LeerReservasConImpagado()
            => db.Database.SqlQuery<ReservaConImpagado>(SQL_RESERVAS_CON_IMPAGADO).ToListAsync();

        public async Task<LiquidacionReservaDTO> Liquidar(ReservaConImpagado reserva, string usuario)
        {
            db.Database.CommandTimeout = 120;
            LiquidacionReservaDTO resultado = null;
            var liquidador = new ServicioLiquidarEfectos(db);
            await UnidadDeTrabajo.TodoONadaAsync(db, OPERACION_LIQUIDAR, async u =>
            {
                ResultadoLiquidacionEfectos primera = await liquidador.Liquidar(reserva.Empresa, reserva.NumOrdenCobro, reserva.NumOrdenImpagado, usuario).ConfigureAwait(false);
                if (!primera.Exito)
                {
                    throw new InvalidOperationException("Cobro contra impagado: " + string.Join(" ", primera.Errores));
                }
                decimal cobro = primera.ImportePdteOrigen;
                decimal impagado = primera.ImportePdteDestino;
                decimal gastos = reserva.PendienteGastos ?? 0;
                if (ReglaLiquidacionReserva.HayQueLiquidarGastos(cobro, reserva))
                {
                    ResultadoLiquidacionEfectos segunda = await liquidador.Liquidar(reserva.Empresa, reserva.NumOrdenCobro, reserva.NumOrdenGastos.Value, usuario).ConfigureAwait(false);
                    if (!segunda.Exito)
                    {
                        throw new InvalidOperationException("Cobro contra gastos: " + string.Join(" ", segunda.Errores));
                    }
                    cobro = segunda.ImportePdteOrigen;
                    gastos = segunda.ImportePdteDestino;
                }
                resultado = ReglaLiquidacionReserva.Resultado(reserva, cobro, impagado, gastos);
                int filas = await db.Database.ExecuteSqlCommandAsync(SQL_ACTUALIZAR_LIQUIDADA,
                    new SqlParameter("@estado", resultado.Estado),
                    new SqlParameter("@impagado", reserva.NumOrdenImpagado),
                    new SqlParameter("@gastos", (object)reserva.NumOrdenGastos ?? DBNull.Value),
                    new SqlParameter("@mas", ReglaLiquidacionReserva.Detalle(resultado, DateTime.Now)),
                    new SqlParameter("@id", reserva.Id)).ConfigureAwait(false);
                if (filas != 1)
                {
                    throw new InvalidOperationException($"La reserva {reserva.Id} ya no estaba viva.");
                }
            }).ConfigureAwait(false);
            return resultado;
        }
    }
}

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    public partial interface IRepositorioEfectosLiquidados : IRepositorioLiquidarReservas
    {
    }

    public partial class ServicioCobroEfectoLiquidado
    {
        /// <summary>A3: POST api/Cobros/Reservados/Liquidar?ensayo=true (Administración, Dirección e Informática).</summary>
        public async Task<ResultadoLiquidarReservasDTO> LiquidarReservas(bool ensayo, string usuario)
        {
            await ComprobarTabla().ConfigureAwait(false);
            return await new ServicioLiquidarCobrosReservados(repositorio, Registrador).Liquidar(ensayo, usuario).ConfigureAwait(false);
        }
    }
}
