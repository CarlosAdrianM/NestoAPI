using NestoAPI.Infraestructure.Exceptions;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>Lecturas y escritura de «Desliquidar» (sugerencia 1714). El de SQL: <see cref="RepositorioDesliquidarSql"/>.</summary>
    public interface IRepositorioDesliquidar
    {
        /// <summary>El movimiento pedido, sus liquidaciones, los otros movimientos, los asientos y las reservas (null si el movimiento no existe).</summary>
        Task<DatosDesliquidar> Leer(string empresa, int movimiento);

        /// <summary>«Todo o nada» (UnidadDeTrabajo.TodoONadaAsync): el cuerpo y la postcondición, dentro de la misma transacción.</summary>
        Task TodoONada(string operacion, Func<Task> cuerpo, Func<Task<string>> postcondicion);

        /// <summary>sp_getapplock por cada Nº Orden (en orden), de la transacción.</summary>
        Task Bloquear(string empresa, IEnumerable<int> numOrdenes);

        /// <summary>Lanza el procedimiento de desliquidar por EL núcleo <see cref="ProcedimientoDesliquidar"/>.</summary>
        Task Desliquidar(string empresa, int numOrden);

        /// <summary>Filas que quedan de la pareja y los dos movimientos, para la postcondición.</summary>
        Task<int> FilasDeLaPareja(string empresa, int uno, int otro);

        Task<MovimientoDesliquidar> LeerMovimiento(string empresa, int numOrden);

        /// <summary>El rastro en Modificaciones (en la misma transacción).</summary>
        Task ApuntarRastro(string anterior, string nuevo, string usuario);
    }

    /// <summary>
    /// Sugerencia 1714 (Laura; Carlos 17/12/26): «Desliquidar» del Extracto de Cliente. Deshace UNA liquidación entre dos movimientos con
    /// prdDesliquidar (el procedimiento de siempre, por su único call site), con todo lo que el procedimiento no comprueba adelantado en
    /// <see cref="ReglaDesliquidar"/>, en ensayo por defecto, todo o nada con postcondición y con rastro en Modificaciones.
    /// </summary>
    public class ServicioDesliquidarEfectos
    {
        public const string PREFIJO = "[Desliquidar]";

        private readonly IRepositorioDesliquidar repositorio;

        public ServicioDesliquidarEfectos(IRepositorioDesliquidar repositorio)
        {
            this.repositorio = repositorio;
        }

        public async Task<ResultadoDesliquidarDTO> Desliquidar(DesliquidarRequest peticion, string usuario)
        {
            string empresa = peticion.Empresa?.Trim();
            DatosDesliquidar datos = await repositorio.Leer(empresa, peticion.Movimiento).ConfigureAwait(false);
            if (datos == null || !datos.Movimientos.TryGetValue(peticion.Movimiento, out MovimientoDesliquidar movimiento))
            {
                throw new NestoBusinessException($"No existe el movimiento {peticion.Movimiento} en el extracto de la empresa {empresa}.")
                { StatusCode = HttpStatusCode.NotFound };
            }
            List<LiquidacionDeshacerDTO> liquidaciones = ReglaDesliquidar.Analizar(datos);
            var resultado = new ResultadoDesliquidarDTO
            {
                Ensayo = peticion.Ensayo,
                Empresa = empresa,
                Movimiento = peticion.Movimiento,
                Documento = movimiento.Documento,
                Concepto = movimiento.Concepto,
                Importe = movimiento.Importe,
                ImportePendiente = movimiento.ImportePdte,
                Liquidaciones = liquidaciones
            };
            LiquidacionDeshacerDTO elegida = ReglaDesliquidar.Elegir(peticion.Movimiento, liquidaciones, peticion.Con, out string codigo, out string mensaje);
            resultado.Elegida = elegida?.Con;
            resultado.HayQueElegir = codigo == ReglaDesliquidar.CODIGO_HAY_QUE_ELEGIR;

            if (peticion.Ensayo)
            {
                resultado.Mensaje = elegida == null ? mensaje
                    : elegida.SePuede ? elegida.Resumen
                    : $"No se puede deshacer la liquidación con el movimiento {elegida.Con}: {elegida.Motivo}";
                return resultado;
            }

            if (elegida == null)
            {
                throw Conflicto(codigo, mensaje);
            }
            if (!elegida.SePuede)
            {
                throw Conflicto(ReglaDesliquidar.CODIGO_NO_SE_PUEDE,
                    $"No se puede deshacer la liquidación del movimiento {elegida.Movimiento} con el {elegida.Con}: {elegida.Motivo}");
            }

            LiquidacionDeshacerDTO hecha = null;
            try
            {
                await repositorio.TodoONada($"Desliquidar {elegida.Movimiento} y {elegida.Con} (empresa {empresa})", async () =>
                {
                    await repositorio.Bloquear(empresa, new[] { elegida.Movimiento, elegida.Con }).ConfigureAwait(false);
                    // Otra vez, ya con el bloqueo: si otra persona ha cambiado algo desde el ensayo, no se hace.
                    DatosDesliquidar ahora = await repositorio.Leer(empresa, elegida.Movimiento).ConfigureAwait(false);
                    LiquidacionDeshacerDTO otraVez = ahora == null ? null
                        : ReglaDesliquidar.Analizar(ahora).FirstOrDefault(l => l.Con == elegida.Con);
                    if (otraVez == null || !otraVez.SePuede || !ReglaDesliquidar.MismaLiquidacion(elegida, otraVez))
                    {
                        throw Conflicto(ReglaDesliquidar.CODIGO_HA_CAMBIADO, otraVez != null && !otraVez.SePuede
                            ? $"No se puede deshacer la liquidación del movimiento {elegida.Movimiento} con el {elegida.Con}: {otraVez.Motivo}"
                            : $"La liquidación del movimiento {elegida.Movimiento} con el {elegida.Con} ha cambiado mientras tanto. Recargue el extracto y vuelva a intentarlo.");
                    }
                    await repositorio.Desliquidar(empresa, otraVez.LlamarPor.Value).ConfigureAwait(false);
                    hecha = otraVez;
                    await repositorio.ApuntarRastro(Anterior(empresa, otraVez), Nuevo(otraVez), usuario).ConfigureAwait(false);
                }, async () =>
                {
                    int quedan = await repositorio.FilasDeLaPareja(empresa, hecha.Movimiento, hecha.Con).ConfigureAwait(false);
                    MovimientoDesliquidar mov = await repositorio.LeerMovimiento(empresa, hecha.Movimiento).ConfigureAwait(false);
                    MovimientoDesliquidar con = await repositorio.LeerMovimiento(empresa, hecha.Con).ConfigureAwait(false);
                    return ReglaDesliquidar.MotivoPostcondicion(hecha, quedan, mov, con);
                }).ConfigureAwait(false);
            }
            catch (SqlException ex)
            {
                // El RAISERROR del procedimiento llega con el ruido de su «rollback commit» (3902/266): solo la causa.
                // (ComponerMensajeSinRuidoDeTransacciones antepone «Error al contabilizar el diario»: aquí, el mismo filtro de EL núcleo.)
                string motivo = MotivoSinRuido(ex.Errors.Cast<SqlError>().Select(e => new KeyValuePair<int, string>(e.Number, e.Message)));
                throw Conflicto(ReglaDesliquidar.CODIGO_NO_SE_PUEDE,
                    $"No se ha podido desliquidar: {(string.IsNullOrWhiteSpace(motivo) ? "el procedimiento ha fallado" : motivo.TrimEnd('.'))}. No se ha cambiado nada.");
            }

            resultado.Liquidaciones = new List<LiquidacionDeshacerDTO> { hecha };
            resultado.Elegida = hecha.Con;
            resultado.HayQueElegir = false;
            resultado.ImportePendiente = hecha.PendienteMovimientoDespues;
            resultado.Hecho = true;
            resultado.Mensaje = $"Liquidación deshecha: el movimiento {hecha.Movimiento} queda con {ReglaDesliquidar.Euros(hecha.PendienteMovimientoDespues)} " +
                $"pendientes y el {hecha.Con} con {ReglaDesliquidar.Euros(hecha.PendienteConDespues ?? 0)}." +
                (hecha.Asiento.HasValue && hecha.ApuntesAsiento > 0 ? $" Se ha borrado el asiento {hecha.Asiento}." : string.Empty);
            return resultado;
        }

        /// <summary>Los mensajes del procedimiento sin el ruido de transacciones ni repetidos (<see cref="MensajesErrorSql.EsRuido"/>).</summary>
        internal static string MotivoSinRuido(IEnumerable<KeyValuePair<int, string>> errores)
            => string.Join(" ", errores
                .Where(e => !MensajesErrorSql.EsRuido(e.Key, e.Value))
                .Select(e => e.Value.Trim())
                .Distinct());

        private static NestoBusinessException Conflicto(string codigo, string mensaje)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo }) { StatusCode = HttpStatusCode.Conflict };

        internal static string Anterior(string empresa, LiquidacionDeshacerDTO l) => JsonConvert.SerializeObject(new
        {
            Empresa = empresa,
            l.Movimiento,
            l.Con,
            l.Fecha,
            l.Importe,
            l.Asiento,
            l.ApuntesAsiento,
            l.ImporteAsiento,
            PendienteMovimiento = l.PendienteMovimientoAntes,
            PendienteCon = l.PendienteConAntes
        });

        internal static string Nuevo(LiquidacionDeshacerDTO l) => JsonConvert.SerializeObject(new
        {
            PendienteMovimiento = l.PendienteMovimientoDespues,
            PendienteCon = l.PendienteConDespues,
            AsientoBorrado = l.ApuntesAsiento > 0 ? l.Asiento : null,
            l.LlamarPor
        });
    }
}
