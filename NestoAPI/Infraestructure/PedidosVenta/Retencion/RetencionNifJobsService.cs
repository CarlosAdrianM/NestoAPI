using Hangfire;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Retencion
{
    /// <summary>
    /// Retención por NIF incorrecto (16/12/26): lo que va por Hangfire (nada de temporizadores). La red de seguridad cada 15 minutos
    /// y la liberación al momento cuando cambia el NIF (CorregirNif, MarcarIdentificacionExtranjera, la ficha) o se apaga el interruptor.
    /// </summary>
    public static class RetencionNifJobsService
    {
        public const string ID_JOB = "retencion-nif-liberar";
        public const string CRON = "*/15 * * * *";

        /// <summary>La red: todas las retenidas por el NIF que ya pueden salir.</summary>
        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 600)]
        public static async Task Pasada()
        {
            try
            {
                _ = await ServicioRetencionNif.Crear().LiberarLasQueYaPueden().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] Error en la pasada de liberación: {ex.Message}", ex), ReglaRetencionNif.USUARIO);
            }
        }

        /// <summary>Las de un cliente (tras cambiar su NIF o su país).</summary>
        [AutomaticRetry(Attempts = 0)]
        public static async Task LiberarCliente(string cliente)
        {
            try
            {
                _ = await ServicioRetencionNif.Crear().LiberarLasQueYaPueden(cliente).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] Error al liberar los pedidos del cliente {cliente?.Trim()}: {ex.Message}", ex), ReglaRetencionNif.USUARIO);
            }
        }

        /// <summary>Un pedido guardado dentro de una transacción de fuera, ya confirmada: se retiene si toca.</summary>
        [AutomaticRetry(Attempts = 2)]
        public static async Task RetenerPedido(string empresa, int pedido)
        {
            try
            {
                CabeceraPedidoRetencion cabecera = await new RepositorioPedidosRetenidos().LeerCabecera(empresa, pedido).ConfigureAwait(false);
                if (cabecera != null)
                {
                    _ = await ServicioRetencionNif.Crear().RetenerTrasModificar(cabecera.Empresa, pedido, cabecera.Cliente, ReglaRetencionNif.USUARIO).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] Error al retener el pedido {pedido} tras su transacción: {ex.Message}", ex), ReglaRetencionNif.USUARIO);
            }
        }

        /// <summary>Para los tests: sustituye el encolado (null = Hangfire).</summary>
        internal static Action<string> EncolarSustituto { get; set; }

        /// <summary>
        /// Encola la liberación de un cliente (o de todos, con null) ya. Nunca lanza: si no hay Hangfire (tests) o falla, lo hará la
        /// pasada de cada 15 minutos.
        /// </summary>
        public static void EncolarLiberacion(string cliente)
        {
            try
            {
                if (EncolarSustituto != null)
                {
                    EncolarSustituto(cliente);
                    return;
                }
                if (string.IsNullOrWhiteSpace(cliente))
                {
                    _ = BackgroundJob.Enqueue(() => Pasada());
                }
                else
                {
                    string limpio = cliente.Trim();
                    _ = BackgroundJob.Enqueue(() => LiberarCliente(limpio));
                }
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"[Retención por NIF] No se ha podido encolar la liberación de {cliente?.Trim() ?? "todos"} (la hará la pasada de cada 15 minutos): {ex.Message}", ex));
                }
                catch
                {
                    // Sin ELMAH (tests): nada.
                }
            }
        }
    }

    /// <summary>
    /// C (16/12/26): en el picking, los candidatos de un cliente con el NIF INCORRECTO no salen y quedan retenidos. Una sola consulta
    /// para todos (<see cref="ILectorEstadoNifClientes.LeerIncorrectos"/>); el pedido pasa a modo 5 en memoria (la decisión la toma
    /// <see cref="PedidoPicking.saleEnPicking"/> con el motivo Retenido de siempre) y se le cuelga la retención para que el picking de UN
    /// pedido lo explique con el NIF. La fila de PedidosRetenidos se escribe después, por su lado: si falla, el pedido no sale igual.
    /// </summary>
    public static class RetencionNifPicking
    {
        /// <summary>Para los tests: el lector, el interruptor y quién escribe la retención (null = producción).</summary>
        internal static Func<ILectorEstadoNifClientes> CrearLector { get; set; }
        internal static Func<bool> Interruptor { get; set; }
        internal static Action<string, int, string, ResultadoValidacionNif> Retener { get; set; }

        /// <summary>Los candidatos que se quedan fuera por el NIF. Nunca lanza: si no se puede leer, el picking sigue como antes.</summary>
        public static List<PedidoPicking> Aplicar(List<PedidoPicking> pedidos, Func<DateTime> reloj = null)
        {
            var retenidos = new List<PedidoPicking>();
            try
            {
                if (pedidos == null || pedidos.Count == 0 || !(Interruptor ?? InterruptorRetencionNif.Encendido)())
                {
                    return retenidos;
                }
                List<PedidoPicking> candidatos = pedidos.Where(EsCandidato).ToList();
                if (candidatos.Count == 0)
                {
                    return retenidos;
                }
                Dictionary<string, ResultadoValidacionNif> incorrectos = (CrearLector ?? (() => new LectorEstadoNifClientes()))()
                    .LeerIncorrectos(candidatos.Select(p => p.Cliente));
                DateTime ahora = (reloj ?? (() => DateTime.Now))();
                foreach (PedidoPicking pedido in candidatos)
                {
                    if (!incorrectos.TryGetValue(pedido.Cliente?.Trim() ?? string.Empty, out ResultadoValidacionNif estado))
                    {
                        continue;
                    }
                    pedido.ModoServicio = Constantes.Pedidos.ModosServicio.RETENIDO;
                    pedido.Retencion = new RetencionPedidoDTO
                    {
                        Empresa = pedido.Empresa?.Trim(),
                        Pedido = pedido.Id,
                        Motivo = ReglaRetencionNif.MotivoRetencion(pedido.Cliente, estado.Nif, estado.ResultadoAeat),
                        Usuario = ReglaRetencionNif.USUARIO,
                        Fecha = ahora
                    };
                    retenidos.Add(pedido);
                    try
                    {
                        (Retener ?? RetenerEnProduccion)(pedido.Empresa, pedido.Id, pedido.Cliente, estado);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Retención por NIF] El pedido {pedido.Id} no sale en el picking por el NIF, pero no se ha podido guardar su retención: {ex.Message}", ex), ReglaRetencionNif.USUARIO);
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] No se ha podido mirar el NIF de los pedidos del picking (salen como antes; el albarán los frena): {ex.Message}", ex), ReglaRetencionNif.USUARIO);
            }
            return retenidos;
        }

        /// <summary>¿Puede quedarse fuera por el NIF? LA regla sin el NIF: empresa, simplificada, IVA, nota de entrega y algo que sacar.</summary>
        internal static bool EsCandidato(PedidoPicking pedido)
            => pedido != null
                && !Constantes.Pedidos.ModosServicio.EsRetenido(pedido.ModoServicio)
                && ReglaRetencionNif.AplicaAlPedido(pedido.Empresa, pedido.Cliente, pedido.Iva, pedido.EsNotaEntrega, false,
                    pedido.Lineas != null && pedido.Lineas.Count > 0, pedido.Lineas != null && pedido.Lineas.Sum(l => l.BaseImponible) < 0);

        private static void RetenerEnProduccion(string empresa, int pedido, string cliente, ResultadoValidacionNif estado)
        {
            // El picking es síncrono; la retención de #698, asíncrona y con ConfigureAwait(false): sin el contexto de la petición.
            ResultadoRetencion resultado = Task.Run(() => ServicioRetencionNif.Crear((r, c, p) => Task.CompletedTask)
                .RetenerSinComprobar(empresa, pedido, cliente, estado)).GetAwaiter().GetResult();
            if (resultado?.Error != null && !resultado.Error.StartsWith("El pedido ya está retenido", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(resultado.Error);
            }
        }
    }
}
