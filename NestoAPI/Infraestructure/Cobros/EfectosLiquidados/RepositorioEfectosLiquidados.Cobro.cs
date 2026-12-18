using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Contabilidad;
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

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>Una fila de dbo.CobrosReservados.</summary>
    public class CobroReservadoDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public int NumOrdenCobro { get; set; }
        public int Asiento { get; set; }
        public int NumOrdenEfecto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public int? Remesa { get; set; }
        public string Estrategia { get; set; }
        public decimal ImporteCobro { get; set; }
        public decimal ImporteEfecto { get; set; }
        public decimal ImporteGastos { get; set; }
        public DateTime FechaCobro { get; set; }
        public DateTime? FechaGiro { get; set; }
        public DateTime? FechaLimiteAviso { get; set; }
        public string Estado { get; set; }
        public DateTime? FechaResolucion { get; set; }
        public int? NumOrdenImpagado { get; set; }
        public int? NumOrdenGastos { get; set; }
        public string Detalle { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public Guid Clave { get; set; }
    }

    /// <summary>Lo que se graba de verdad en el cobro (A2).</summary>
    public class RegistroCobroReservado
    {
        public int Asiento { get; set; }
        public int NumOrdenCobro { get; set; }
        public int ReservaId { get; set; }
    }

    /// <summary>La reserva ya estaba viva cuando se iba a grabar (otra persona a la vez).</summary>
    public class ReservaYaVivaException : Exception
    {
        public ReservaYaVivaException() : base("El efecto ya tiene un cobro reservado.") { }
    }

    public partial interface IRepositorioEfectosLiquidados
    {
        /// <summary>El efecto por empresa y Nº Orden (cualquier tipo y pendiente), o null.</summary>
        Task<EfectoLiquidadoLeido> LeerEfecto(string empresa, int numOrden);

        /// <summary>La reserva grabada con esa clave, o null.</summary>
        Task<CobroReservadoDTO> LeerPorClave(Guid clave);

        /// <summary>Las reservas del cliente grabadas desde esa hora (para el cobro repetido).</summary>
        Task<List<CobroReservadoDTO>> LeerRecientes(string cliente, DateTime desde);

        /// <summary>NestoAPI#937: todas las filas (cualquier estado) de ese efecto, para no cobrarlo dos veces sin querer.</summary>
        Task<List<CobroReservadoDTO>> LeerDelEfecto(string empresa, int numOrdenEfecto);

        /// <summary>
        /// En UNA unidad de trabajo (<see cref="UnidadDeTrabajo.TodoONadaAsync"/>), bajo un bloqueo por efecto: la clave no puede estar
        /// ya (<see cref="ClaveIdempotenciaRepetidaException"/>) ni haber otra reserva viva del efecto (<see cref="ReservaYaVivaException"/>);
        /// contabiliza las líneas (prdContabilizar, el núcleo de siempre), busca el apunte de pago y graba la reserva. Postcondición:
        /// el apunte del cobro existe con pendiente = -importe y la reserva también.
        /// </summary>
        Task<RegistroCobroReservado> Registrar(List<PreContabilidad> lineas, CobroReservadoDTO reserva, string usuario);
    }

    public partial class RepositorioEfectosLiquidadosSql
    {
        internal const string OPERACION_REGISTRAR = "Cobro de un efecto liquidado";

        internal const string SQL_EFECTO = SQL_COLUMNAS_EFECTO + @"
WHERE e.Empresa = @empresa AND e.[Nº Orden] = @numOrden";

        internal const string SQL_COLUMNAS_RESERVA = @"
SELECT Id, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, RTRIM(Contacto) AS Contacto, NumOrdenCobro, Asiento, NumOrdenEfecto,
       RTRIM(Documento) AS Documento, RTRIM(Efecto) AS Efecto, Remesa, Estrategia, ImporteCobro, ImporteEfecto, ImporteGastos,
       CAST(FechaCobro AS datetime) AS FechaCobro, CAST(FechaGiro AS datetime) AS FechaGiro, CAST(FechaLimiteAviso AS datetime) AS FechaLimiteAviso,
       Estado, FechaResolucion, NumOrdenImpagado, NumOrdenGastos, Detalle, Usuario, Fecha, Clave
FROM dbo.CobrosReservados";

        internal const string SQL_INSERTAR_RESERVA = @"
INSERT INTO dbo.CobrosReservados (Empresa, Cliente, Contacto, NumOrdenCobro, Asiento, NumOrdenEfecto, Documento, Efecto, Remesa, Estrategia,
    ImporteCobro, ImporteEfecto, ImporteGastos, FechaCobro, FechaGiro, FechaLimiteAviso, Estado, FechaResolucion, Detalle, Usuario, Clave)
OUTPUT INSERTED.Id
VALUES (@Empresa, @Cliente, @Contacto, @NumOrdenCobro, @Asiento, @NumOrdenEfecto, @Documento, @Efecto, @Remesa, @Estrategia,
    @ImporteCobro, @ImporteEfecto, @ImporteGastos, @FechaCobro, @FechaGiro, @FechaLimiteAviso, @Estado, @FechaResolucion, @Detalle, @Usuario, @Clave)";

        /// <summary>NestoAPI#937: las filas de un efecto, en cualquier estado (la tabla es pequeña: una fila por cobro de Cajas o enlace).</summary>
        internal const string SQL_DEL_EFECTO = SQL_COLUMNAS_RESERVA + " WHERE Empresa = @empresa AND NumOrdenEfecto = @efecto";

        /// <summary>El apunte de pago que acaba de crear prdContabilizar en ese asiento (el último si hubiera varios).</summary>
        internal const string SQL_APUNTE_COBRO = @"
SELECT TOP 1 e.[Nº Orden] FROM ExtractoCliente e
WHERE e.Empresa = @empresa AND e.Asiento = @asiento AND e.[Número] = @cliente AND e.TipoApunte = '3'
  AND e.[Nº Documento] = @documento AND ISNULL(e.Efecto, '') = @efecto
ORDER BY e.[Nº Orden] DESC";

        private readonly IContabilidadService contabilidad;

        public RepositorioEfectosLiquidadosSql(NVEntities db, IContabilidadService contabilidad) : this(db)
        {
            this.contabilidad = contabilidad;
        }

        private IContabilidadService Contabilidad => contabilidad ?? new ContabilidadService();

        public async Task<EfectoLiquidadoLeido> LeerEfecto(string empresa, int numOrden)
            => (await db.Database.SqlQuery<EfectoLiquidadoLeido>(SQL_EFECTO,
                    new SqlParameter("@empresa", empresa?.Trim() ?? string.Empty), new SqlParameter("@numOrden", numOrden))
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<CobroReservadoDTO> LeerPorClave(Guid clave)
            => (await db.Database.SqlQuery<CobroReservadoDTO>(SQL_COLUMNAS_RESERVA + " WHERE Clave = @clave", new SqlParameter("@clave", clave))
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public Task<List<CobroReservadoDTO>> LeerRecientes(string cliente, DateTime desde)
            => db.Database.SqlQuery<CobroReservadoDTO>(SQL_COLUMNAS_RESERVA + " WHERE Cliente = @cliente AND Fecha >= @desde",
                    new SqlParameter("@cliente", cliente?.Trim() ?? string.Empty), new SqlParameter("@desde", desde))
                .ToListAsync();

        public Task<List<CobroReservadoDTO>> LeerDelEfecto(string empresa, int numOrdenEfecto)
            => db.Database.SqlQuery<CobroReservadoDTO>(SQL_DEL_EFECTO,
                    new SqlParameter("@empresa", empresa?.Trim() ?? string.Empty), new SqlParameter("@efecto", numOrdenEfecto))
                .ToListAsync();

        public async Task<RegistroCobroReservado> Registrar(List<PreContabilidad> lineas, CobroReservadoDTO reserva, string usuario)
        {
            db.Database.CommandTimeout = 120;
            var registro = new RegistroCobroReservado();
            decimal esperado = -reserva.ImporteCobro;
            await UnidadDeTrabajo.TodoONadaAsync(db, OPERACION_REGISTRAR, async u =>
            {
                var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
                _ = await db.Database.ExecuteSqlCommandAsync(
                    "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000",
                    bloqueo, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = $"CobroReservado:{reserva.Empresa?.Trim()}:{reserva.NumOrdenEfecto}" })
                    .ConfigureAwait(false);
                if (bloqueo.Value is int r && r < 0)
                {
                    throw new NestoBusinessException("Otra persona está cobrando ahora mismo este efecto. Espere un momento y vuelva a intentarlo.")
                    { StatusCode = HttpStatusCode.Conflict };
                }
                bool claveYaEsta = (await db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.CobrosReservados WHERE Clave = @clave",
                    new SqlParameter("@clave", reserva.Clave)).ToListAsync().ConfigureAwait(false)).FirstOrDefault() > 0;
                if (claveYaEsta)
                {
                    throw new ClaveIdempotenciaRepetidaException(null);
                }
                bool viva = (await db.Database.SqlQuery<int>(
                    "SELECT COUNT(*) FROM dbo.CobrosReservados WHERE Empresa = @empresa AND NumOrdenEfecto = @efecto AND Estado IN ('Reservado', 'Avisado')",
                    new SqlParameter("@empresa", reserva.Empresa), new SqlParameter("@efecto", reserva.NumOrdenEfecto))
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault() > 0;
                if (viva)
                {
                    throw new ReservaYaVivaException();
                }

                _ = await Contabilidad.CrearLineas(db, lineas).ConfigureAwait(false);
                int asiento = await ContabilidadService.ContabilizarPorEmpresaYDiario(lineas,
                    (e, d) => Contabilidad.ContabilizarDiario(db, e, d, usuario)).ConfigureAwait(false);
                if (asiento <= 0)
                {
                    throw new NestoBusinessException("No se ha podido contabilizar el cobro.");
                }
                int numOrden = (await db.Database.SqlQuery<int>(SQL_APUNTE_COBRO,
                    new SqlParameter("@empresa", reserva.Empresa), new SqlParameter("@asiento", asiento),
                    new SqlParameter("@cliente", reserva.Cliente), new SqlParameter("@documento", reserva.Documento ?? string.Empty),
                    new SqlParameter("@efecto", reserva.Efecto ?? string.Empty)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (numOrden <= 0)
                {
                    throw new NestoBusinessException($"Se ha contabilizado el asiento {asiento} pero no aparece el apunte del cobro en el extracto del cliente.");
                }
                reserva.Asiento = asiento;
                reserva.NumOrdenCobro = numOrden;
                registro.Asiento = asiento;
                registro.NumOrdenCobro = numOrden;
                registro.ReservaId = (await db.Database.SqlQuery<int>(SQL_INSERTAR_RESERVA, ParametrosReserva(reserva, usuario))
                    .ToListAsync().ConfigureAwait(false)).First();
            }, async () =>
            {
                decimal? pendiente = (await db.Database.SqlQuery<decimal?>(
                    "SELECT ImportePdte FROM ExtractoCliente WHERE Empresa = @empresa AND [Nº Orden] = @numOrden",
                    new SqlParameter("@empresa", reserva.Empresa), new SqlParameter("@numOrden", registro.NumOrdenCobro))
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (pendiente != esperado)
                {
                    return $"el apunte del cobro {registro.NumOrdenCobro} tiene pendiente {pendiente} y debería tener {esperado}";
                }
                int reservas = (await db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.CobrosReservados WHERE Id = @id",
                    new SqlParameter("@id", registro.ReservaId)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                return reservas == 1 ? null : $"la reserva {registro.ReservaId} no está grabada";
            }).ConfigureAwait(false);
            return registro;
        }

        internal static SqlParameter[] ParametrosReserva(CobroReservadoDTO r, string usuario)
        {
            object Nulo(object valor) => valor ?? DBNull.Value;
            return new[]
            {
                new SqlParameter("@Empresa", r.Empresa?.Trim() ?? string.Empty),
                new SqlParameter("@Cliente", r.Cliente?.Trim() ?? string.Empty),
                new SqlParameter("@Contacto", r.Contacto?.Trim() ?? string.Empty),
                new SqlParameter("@NumOrdenCobro", r.NumOrdenCobro),
                new SqlParameter("@Asiento", r.Asiento),
                new SqlParameter("@NumOrdenEfecto", r.NumOrdenEfecto),
                new SqlParameter("@Documento", r.Documento?.Trim() ?? string.Empty),
                new SqlParameter("@Efecto", r.Efecto?.Trim() ?? string.Empty),
                new SqlParameter("@Remesa", Nulo(r.Remesa)),
                new SqlParameter("@Estrategia", r.Estrategia ?? ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO),
                new SqlParameter("@ImporteCobro", r.ImporteCobro),
                new SqlParameter("@ImporteEfecto", r.ImporteEfecto),
                new SqlParameter("@ImporteGastos", r.ImporteGastos),
                new SqlParameter("@FechaCobro", SqlDbType.Date) { Value = r.FechaCobro.Date },
                new SqlParameter("@FechaGiro", SqlDbType.Date) { Value = Nulo(r.FechaGiro?.Date) },
                new SqlParameter("@FechaLimiteAviso", SqlDbType.Date) { Value = Nulo(r.FechaLimiteAviso?.Date) },
                new SqlParameter("@Estado", r.Estado ?? ReglasEfectosLiquidados.ESTADO_RESERVADO),
                new SqlParameter("@FechaResolucion", SqlDbType.DateTime) { Value = Nulo(r.FechaResolucion) },
                new SqlParameter("@Detalle", SqlDbType.NVarChar, 1000) { Value = Nulo(r.Detalle != null && r.Detalle.Length > 1000 ? r.Detalle.Substring(0, 1000) : r.Detalle) },
                new SqlParameter("@Usuario", SqlDbType.NVarChar, 50) { Value = (usuario ?? string.Empty).Length > 50 ? usuario.Substring(0, 50) : (usuario ?? string.Empty) },
                new SqlParameter("@Clave", r.Clave)
            };
        }
    }
}
