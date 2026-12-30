using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>
    /// Carlos 17/12/26: «Pedir autorización» también al MODIFICAR un pedido que ya existe. Lo que se pide es el pedido tal como quedaría
    /// (el cuerpo del PUT o, al ampliar desde la plantilla, el original con lo añadido) con la Version (#873) de entonces; al autorizar, el
    /// PUT de siempre y solo si el pedido no ha cambiado (o lo que han cambiado otros no choca, sugerencia 1775). Mientras está pendiente, el pedido sigue como estaba y se puede modificar.
    /// </summary>
    public partial class ServicioAutorizacionesPedido
    {
        private readonly ILectorPedidoExistente lectorPedido;
        private readonly Func<IPrincipal, EstadoPedidoExistente, Task> comprobarPermisoModificar;
        private readonly Func<PedidoVentaDTO, DateTime?, IPrincipal, RespuestaValidacion> validarModificacion;

        /// <summary>Lo que sale de preparar unos cambios al pedirlos: el pedido que se guarda, su número y Version, la validación o el error.</summary>
        internal class PreparacionModificacion
        {
            public int Numero { get; set; }
            public string Version { get; set; }
            public PedidoVentaDTO Pedido { get; set; }
            /// <summary>Sugerencia 1775: el pedido GUARDADO en ese momento (JSON); null sin la columna.</summary>
            public string PedidoAntes { get; set; }
            public RespuestaValidacion Validacion { get; set; }
            public ResultadoAutorizacionPedido Error { get; set; }

            public static PreparacionModificacion Falla(HttpStatusCode codigo, string mensaje, string codigoApi = null)
                => new PreparacionModificacion { Error = new ResultadoAutorizacionPedido { Codigo = codigo, Mensaje = mensaje, CodigoApi = codigoApi } };
        }

        /// <summary>
        /// PermisosModificar (Carlos 02/12/26) para quien PIDE los cambios: la misma comprobación que el PUT (en sombra solo apunta; con el
        /// interruptor a «1», 403 PEDIDO_AJENO).
        /// </summary>
        private static async Task ComprobarPermisoModificarDeProduccion(IPrincipal principal, EstadoPedidoExistente estado)
        {
            using (var db = new NVEntities())
            {
                await new ServicioPermisosPedido(db, null).Comprobar(principal, estado.Empresa, estado.Numero, AccionPedido.Modificar,
                    estado.Pedido?.vendedor ?? string.Empty).ConfigureAwait(true);
            }
        }

        internal async Task<PreparacionModificacion> PrepararModificacion(IPrincipal principal, SolicitarAutorizacionPedidoRequest peticion, PedidoVentaDTO pedido)
        {
            int ampliar = peticion?.AmpliarPedido ?? 0;
            if (pedido.numero > 0 && ampliar > 0 && ampliar != pedido.numero)
            {
                return PreparacionModificacion.Falla(HttpStatusCode.BadRequest, TextosModificacionAutorizacion.ERROR_AMPLIAR_Y_NUMERO);
            }
            // Con AmpliarPedido es SIEMPRE una ampliación (lo que trae son solo las líneas nuevas), aunque el pedido traiga ese mismo
            // número: tomarlo por el pedido entero haría que el PUT quitase las demás.
            bool esAmpliacion = ampliar > 0;
            int numero = esAmpliacion ? ampliar : pedido.numero;
            if (!repositorio.ColumnasModificacionExisten())
            {
                return PreparacionModificacion.Falla(HttpStatusCode.ServiceUnavailable, TextosModificacionAutorizacion.ERROR_SIN_COLUMNAS);
            }
            // 30/12/26: «Ampliar» (picking del día cerrado) es guardar en el mismo pedido, sin más: se autoriza como cualquier cambio
            pedido.AvisaPickingCerrado = null;
            if (OpcionesAmpliacionEnPreparacion.Normalizar(pedido.AmpliacionEnPreparacion, out _) == OpcionesAmpliacionEnPreparacion.AMPLIAR)
            {
                pedido.AmpliacionEnPreparacion = null;
            }
            // Caso 931007: lo añadido a un pedido en preparación (pedido nuevo o pedírselo a Almacén) no se autoriza por aquí
            if (!string.IsNullOrWhiteSpace(pedido.AmpliacionEnPreparacion))
            {
                return PreparacionModificacion.Falla(HttpStatusCode.BadRequest, TextosModificacionAutorizacion.ERROR_AMPLIACION_EN_PREPARACION);
            }
            EstadoPedidoExistente estado = await lectorPedido.Leer(pedido.empresa, numero).ConfigureAwait(true);
            string motivo = ReglaModificacionAutorizable.MotivoNoAplicable(numero, estado, esAmpliacion ? null : pedido.Version, alPedir: true);
            if (motivo != null)
            {
                return PreparacionModificacion.Falla(HttpStatusCode.Conflict, motivo, TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO);
            }
            if (!string.Equals(estado.Pedido.cliente?.Trim(), pedido.cliente?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return PreparacionModificacion.Falla(HttpStatusCode.BadRequest, TextosModificacionAutorizacion.OtroCliente(numero));
            }
            // PermisosModificar sigue mandando para quien lo pide (lanza el 403 de siempre si está encendido)
            await comprobarPermisoModificar(principal, estado).ConfigureAwait(true);

            // Sugerencia 1775: el pedido como está ahora, para poder fundir los cambios si otro lo toca antes de autorizarla. ANTES de componer
            // la ampliación, que completa ese mismo objeto. Sin la columna, como antes.
            string pedidoAntes = repositorio.ColumnaPedidoAntesExiste() ? SerializarPedido(estado.Pedido) : null;

            DateTime? fechaPedido = estado.Pedido.fecha;
            PedidoVentaDTO aGuardar = pedido;
            if (esAmpliacion)
            {
                // Lo mismo que hace POST api/PedidosVenta/UnirPedidos con una ampliación de la plantilla antes de juntar
                AvisoFechaEntregaLejana.Comprobar(pedido, null, ahora().Date);
                // Lo que la unión no deja juntar (curso, P.O. distintas, presupuesto sobre pedido), con su motivo, antes de tocar nada
                string motivoUnir = AmpliacionAutorizacion.MotivoNoSePuede(estado.Pedido, pedido);
                if (motivoUnir != null)
                {
                    return PreparacionModificacion.Falla(HttpStatusCode.BadRequest, motivoUnir);
                }
                aGuardar = AmpliacionAutorizacion.Componer(estado.Pedido, pedido);
                aGuardar.Usuario = pedido.Usuario;
                aGuardar.Version = null; // la del pedido va en la columna; el PUT de la unión tampoco la manda
            }
            aGuardar.numero = numero;
            aGuardar.VincularLineas();
            return new PreparacionModificacion
            {
                Numero = numero,
                Version = estado.Version,
                Pedido = aGuardar,
                PedidoAntes = pedidoAntes,
                Validacion = validarModificacion(aGuardar, fechaPedido, principal)
            };
        }

        /// <summary>
        /// La nueva petición de cambios en un pedido sustituye a las del mismo solicitante sobre ese pedido que sigan pendientes: se anulan
        /// («Sustituida por la solicitud N») y se quitan de la campana de los demás, sin más avisos (les llega la nueva). Nunca rompe la nueva.
        /// </summary>
        private async Task<List<int>> SustituirPendientesDelMismoPedido(FilaAutorizacionPedido nueva)
        {
            var sustituidas = new List<int>();
            try
            {
                List<FilaAutorizacionPedido> pendientes = await repositorio.Listado(ahora().Date.AddDays(-ReglasAutorizacionPedido.DIAS_LISTADO), true)
                    .ConfigureAwait(true) ?? new List<FilaAutorizacionPedido>();
                foreach (FilaAutorizacionPedido vieja in ReglaSustitucionAutorizacionPedido.ASustituir(pendientes, nueva))
                {
                    DateTime cuando = ahora();
                    string motivo = TextosModificacionAutorizacion.Sustituida(nueva.Id);
                    if (!await repositorio.Resolver(vieja.Id, EstadosAutorizacionPedido.ANULADA, nueva.Solicitante, cuando, motivo, null).ConfigureAwait(true))
                    {
                        continue;
                    }
                    vieja.Estado = EstadosAutorizacionPedido.ANULADA;
                    vieja.UsuarioResolucion = nueva.Solicitante;
                    vieja.FechaResolucion = cuando;
                    vieja.MotivoResolucion = motivo;
                    sustituidas.Add(vieja.Id);
                    List<string> todos = await destinatarios.Leer(vieja.Empresa, vieja.ListaAlmacenes(), vieja.PermisoNecesario, vieja.Solicitante)
                        .ConfigureAwait(true) ?? new List<string>();
                    avisos.QuitarDeLosDemas(ReglasAutorizacionPedido.DemasAlResolver(todos, nueva.Solicitante, vieja.Solicitante),
                        TextosAutorizacionPedido.NotificacionResuelta(vieja));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, cambios en un pedido] Solicitud {nueva.Id}: no se han podido anular las anteriores " +
                    $"del pedido {nueva.PedidoExistente}: {ex.Message}", ex));
            }
            return sustituidas;
        }

        /// <summary>Otra pendiente de cambios en el mismo pedido (de otra persona: las suyas ya se han sustituido). Con las filas ya leídas.</summary>
        internal static AutorizacionPedidoDTO ConOtraPendienteMismoPedido(AutorizacionPedidoDTO dto, IEnumerable<FilaAutorizacionPedido> filas)
        {
            if (dto == null || !dto.PedidoExistente.HasValue || dto.Estado != EstadosAutorizacionPedido.PENDIENTE)
            {
                return dto;
            }
            FilaAutorizacionPedido otra = (filas ?? Enumerable.Empty<FilaAutorizacionPedido>())
                .Where(f => f != null && f.Id != dto.Id && f.Estado == EstadosAutorizacionPedido.PENDIENTE && f.PedidoExistente == dto.PedidoExistente
                    && string.Equals(f.Empresa?.Trim(), dto.Empresa?.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.FechaSolicitud)
                .FirstOrDefault();
            if (otra != null)
            {
                dto.TextoOtraPendienteMismoPedido = TextosModificacionAutorizacion.OtraPendienteMismoPedido(dto.PedidoExistente.Value, otra.Id,
                    ReglaOmitirValidacionPedido.SinDominio(otra.Solicitante));
            }
            return dto;
        }

        /// <summary>
        /// El detalle de una de cambios PENDIENTE: qué cambia respecto al pedido de AHORA y, si ya no se puede aplicar, por qué. Si el
        /// pedido no se puede leer: ELMAH y sin esto (el detalle no se rompe).
        /// </summary>
        private async Task ConCambios(AutorizacionPedidoDTO detalle, FilaAutorizacionPedido fila)
        {
            if (fila.Estado != EstadosAutorizacionPedido.PENDIENTE || !fila.PedidoExistente.HasValue)
            {
                return;
            }
            try
            {
                EstadoPedidoExistente estado = await lectorPedido.Leer(fila.Empresa, fila.PedidoExistente.Value).ConfigureAwait(true);
                (string motivo, ResultadoFusionPedido fusion) = SePuedeAplicar(fila, estado, PedidoParaModificar(fila));
                detalle.TextoNoAplicable = motivo;
                detalle.TextoFusion = fusion == null ? null : ReglaFusionModificacionPedido.TextoFusion(fusion.CambiosDeOtros);
                if (estado?.Pedido != null && detalle.Pedido != null)
                {
                    detalle.Cambios = ReglaCambiosModificacionPedido.Calcular(estado.Pedido, detalle.Pedido);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, cambios en un pedido] Solicitud {fila.Id}: no se ha podido leer el pedido " +
                    $"{fila.PedidoExistente}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Si se pueden aplicar los cambios al pedido de ahora: <see cref="ReglaModificacionAutorizable"/> y, si lo ÚNICO que lo impide es que
        /// ha cambiado y se guardó cómo estaba (sugerencia 1775), <see cref="ReglaFusionModificacionPedido"/>. Motivo null = se puede; con
        /// Fusion, por el pedido fusionado. Sin PedidoAntes (sin la columna, o solicitudes de antes), como siempre.
        /// </summary>
        private static (string Motivo, ResultadoFusionPedido Fusion) SePuedeAplicar(FilaAutorizacionPedido fila, EstadoPedidoExistente estado, PedidoVentaDTO solicitado)
        {
            int numero = fila.PedidoExistente.Value;
            string motivo = ReglaModificacionAutorizable.MotivoNoAplicable(numero, estado, fila.VersionPedido, alPedir: false);
            if (motivo == null || ReglaModificacionAutorizable.Causa(estado, fila.VersionPedido, alPedir: false) != CausaNoAplicable.HaCambiado)
            {
                return (motivo, null);
            }
            PedidoVentaDTO antes = LeerJson(fila.PedidoAntes);
            if (antes == null || solicitado == null)
            {
                return (motivo, null);
            }
            ResultadoFusionPedido fusion = ReglaFusionModificacionPedido.Fusionar(antes, solicitado, estado.Pedido, estado.Version);
            return (fusion.MotivoNoSePuede, fusion.SePuede ? fusion : null);
        }

        /// <summary>Null si no hay JSON o no se lee.</summary>
        private static PedidoVentaDTO LeerJson(string json)
        {
            try
            {
                return string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<PedidoVentaDTO>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Con el bloqueo de la solicitud cogido: el pedido tiene que ser el mismo que al pedirla (Version) o poderse fundir con lo que han
        /// cambiado otros (sugerencia 1775), no estar en preparación, servido ni borrado; si no, 409 de usted y sigue Pendiente. Si lo es, el PUT de siempre con el principal de quien autoriza,
        /// Usuario = solicitante y CreadoSinPasarValidacion. Lo que diga el PUT si no lo guarda, tal cual (y sigue Pendiente).
        /// </summary>
        private async Task<ResultadoAutorizacionPedido> AutorizarModificacion(FilaAutorizacionPedido fila, string autorizador, AutorizarPedidoRequest peticion,
            Func<PedidoVentaDTO, string, Task<IHttpActionResult>> modificarPedido)
        {
            if (modificarPedido == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.ServiceUnavailable, TextosModificacionAutorizacion.ERROR_SIN_LECTOR);
            }
            int numero = fila.PedidoExistente.Value;
            EstadoPedidoExistente estado = await lectorPedido.Leer(fila.Empresa, numero).ConfigureAwait(true);
            PedidoVentaDTO pedido = PedidoParaModificar(fila);
            (string motivo, ResultadoFusionPedido fusion) = SePuedeAplicar(fila, estado, pedido);
            if (motivo != null)
            {
                return new ResultadoAutorizacionPedido
                {
                    Codigo = HttpStatusCode.Conflict,
                    Mensaje = motivo,
                    CodigoApi = TextosModificacionAutorizacion.CODIGO_PEDIDO_CAMBIADO
                };
            }
            if (pedido == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_PEDIDO_ILEGIBLE);
            }
            pedido = fusion?.PedidoFusionado ?? pedido;
            pedido.AutorizadoPor = ReglaOmitirValidacionPedido.SinDominio(autorizador);
            IHttpActionResult guardado = await modificarPedido(pedido, autorizador).ConfigureAwait(true);
            if (GestorPedidosVenta.MensajeDeErrorDelGuardado(guardado) != null)
            {
                // Lo que diga el PUT de siempre; la solicitud sigue pendiente
                return new ResultadoAutorizacionPedido { Codigo = HttpStatusCode.BadRequest, RespuestaAlta = guardado };
            }
            return await MarcarAutorizada(fila, autorizador, peticion, numero, fusion).ConfigureAwait(true);
        }

        /// <summary>El pedido de la solicitud listo para el PUT: su número, a nombre del solicitante y «de todos modos». Null si no se lee.</summary>
        internal static PedidoVentaDTO PedidoParaModificar(FilaAutorizacionPedido fila)
        {
            if (fila?.PedidoExistente == null)
            {
                return null;
            }
            PedidoVentaDTO pedido = LeerJson(fila.PedidoJson);
            if (pedido == null)
            {
                return null;
            }
            pedido.numero = fila.PedidoExistente.Value;
            pedido.Usuario = fila.Solicitante;
            pedido.CreadoSinPasarValidacion = true;
            pedido.VincularLineas();
            return pedido;
        }
    }

    /// <summary>
    /// LA REGLA (pura) de qué solicitudes sustituye una nueva petición de cambios: las Pendientes de cambios en el MISMO pedido (empresa y
    /// número) del MISMO solicitante (con o sin dominio). Las de otras personas se quedan (se avisa en la lista: al autorizar una, la otra
    /// ya no se podrá aplicar porque cambia la Version).
    /// </summary>
    public static class ReglaSustitucionAutorizacionPedido
    {
        public static List<FilaAutorizacionPedido> ASustituir(IEnumerable<FilaAutorizacionPedido> pendientes, FilaAutorizacionPedido nueva)
        {
            if (nueva?.PedidoExistente == null)
            {
                return new List<FilaAutorizacionPedido>();
            }
            return (pendientes ?? Enumerable.Empty<FilaAutorizacionPedido>())
                .Where(f => f != null && f.Id != nueva.Id && f.Estado == EstadosAutorizacionPedido.PENDIENTE
                    && f.PedidoExistente == nueva.PedidoExistente
                    && string.Equals(f.Empresa?.Trim(), nueva.Empresa?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && ReglasAutorizacionPedido.EsDe(f.Solicitante, nueva.Solicitante))
                .GroupBy(f => f.Id)
                .Select(g => g.First())
                .ToList();
        }
    }
}
