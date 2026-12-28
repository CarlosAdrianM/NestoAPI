using NestoAPI.Controllers;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>Lo que devuelve cada operación: el código HTTP y su cuerpo (el controlador solo lo traduce).</summary>
    public class ResultadoAutorizacionPedido
    {
        public HttpStatusCode Codigo { get; set; } = HttpStatusCode.OK;
        /// <summary>El mensaje de error (de usted) si no es 2xx.</summary>
        public string Mensaje { get; set; }
        /// <summary>Solo con 409 YA_SOLICITADA: la que ya hay.</summary>
        public int? IdExistente { get; set; }
        /// <summary>Incidencia 1556: solo con 409 AUTORIZACION_POSIBLE_DUPLICADA, la autorizada de la que parece la misma petición.</summary>
        public PosibleDuplicadaDTO PosibleDuplicadaDe { get; set; }
        /// <summary>17/12/26: con un error, su código para el cuerpo ({ Message, Codigo }); null = solo { Message }.</summary>
        public string CodigoApi { get; set; }
        public object Cuerpo { get; set; }
        /// <summary>Al autorizar, si el alta del pedido no ha ido bien: la respuesta tal cual del POST de PedidosVenta.</summary>
        public IHttpActionResult RespuestaAlta { get; set; }

        public static ResultadoAutorizacionPedido Error(HttpStatusCode codigo, string mensaje) => new ResultadoAutorizacionPedido { Codigo = codigo, Mensaje = mensaje };
        public static ResultadoAutorizacionPedido Bien(object cuerpo, HttpStatusCode codigo = HttpStatusCode.OK) => new ResultadoAutorizacionPedido { Codigo = codigo, Cuerpo = cuerpo };
    }

    /// <summary>
    /// Novedades 1258 (Carlos 20/11/26): el vendedor pide desde el propio aviso de «no pasa la validación» que le autoricen el pedido; a
    /// quien puede autorizarlo (LA REGLA: <see cref="ReglaOmitirValidacionPedido"/>, la del «¿Desea crearlo de todos modos?») le llega por
    /// la campana con el pedido listo, y al autorizarlo se crea por el MISMO POST de PedidosVenta, a nombre del solicitante.
    /// </summary>
    /// <remarks>ConfigureAwait(true): el alta del pedido (PostPedidoVenta) usa HttpContext.Current.</remarks>
    public partial class ServicioAutorizacionesPedido
    {
        private readonly IRepositorioAutorizacionesPedido repositorio;
        private readonly IDestinatariosAutorizacionPedido destinatarios;
        private readonly IAvisosAutorizacionPedido avisos;
        private readonly Func<PedidoVentaDTO, IPrincipal, RespuestaValidacion> validar;
        private readonly Func<string, string, string, string> leerParametro;
        private readonly Func<IPrincipal, string, string> usuarioDe;
        private readonly Func<DateTime> ahora;

        /// <param name="lectorPedido">17/12/26: el pedido que ya existe y su Version (cambios en un pedido).</param>
        /// <param name="comprobarPermisoModificar">17/12/26: PermisosModificar para quien PIDE los cambios (lanza el 403 PEDIDO_AJENO si toca).</param>
        /// <param name="validarModificacion">17/12/26: la validación del PUT (con la fecha del pedido guardado).</param>
        public ServicioAutorizacionesPedido(IRepositorioAutorizacionesPedido repositorio, IDestinatariosAutorizacionPedido destinatarios,
            IAvisosAutorizacionPedido avisos, Func<PedidoVentaDTO, IPrincipal, RespuestaValidacion> validar = null,
            Func<string, string, string, string> leerParametro = null, Func<IPrincipal, string, string> usuarioDe = null, Func<DateTime> ahora = null,
            ILectorPedidoExistente lectorPedido = null, Func<IPrincipal, EstadoPedidoExistente, Task> comprobarPermisoModificar = null,
            Func<PedidoVentaDTO, DateTime?, IPrincipal, RespuestaValidacion> validarModificacion = null)
        {
            this.lectorPedido = lectorPedido ?? new LectorPedidoExistente();
            this.comprobarPermisoModificar = comprobarPermisoModificar ?? ComprobarPermisoModificarDeProduccion;
            this.validarModificacion = validarModificacion ?? ((p, fecha, u) => GestorPrecios.EsPedidoValidoConFechaDelPedido(p, fecha,
                VigenciaPedidoTienda.PuedeValidarConDiaDelPedido(u)));
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.destinatarios = destinatarios ?? throw new ArgumentNullException(nameof(destinatarios));
            this.avisos = avisos ?? throw new ArgumentNullException(nameof(avisos));
            this.validar = validar ?? ((p, u) => GestorPrecios.EsPedidoValido(p, VigenciaPedidoTienda.PuedeValidarConDiaDelPedido(u)));
            this.leerParametro = leerParametro ?? ParametrosUsuarioController.LeerParametro;
            this.usuarioDe = usuarioDe ?? UsuarioAuditoriaHelper.Resolver;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public static ServicioAutorizacionesPedido DeProduccion()
            => new ServicioAutorizacionesPedido(new RepositorioAutorizacionesPedido(), new DestinatariosAutorizacionPedido(), new AvisosAutorizacionPedido());

        public bool TablaExiste() => repositorio.TablaExiste();

        // ----- POST api/PedidosVenta/Autorizaciones -----

        public async Task<ResultadoAutorizacionPedido> Solicitar(IPrincipal principal, SolicitarAutorizacionPedidoRequest peticion)
        {
            PedidoVentaDTO pedido = peticion?.Pedido;
            if (pedido == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_SIN_PEDIDO);
            }
            if (string.IsNullOrWhiteSpace(pedido.cliente))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_SIN_CLIENTE);
            }
            if (pedido.Lineas == null || !pedido.Lineas.Any())
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_SIN_LINEAS);
            }
            string motivoComentario = ReglasAutorizacionPedido.MotivoTextoNoValido(peticion.Comentario, "El comentario");
            if (motivoComentario != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, motivoComentario);
            }
            if (string.IsNullOrWhiteSpace(pedido.empresa))
            {
                pedido.empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            }
            string solicitante = usuarioDe(principal, pedido.Usuario);
            pedido.Usuario = solicitante;
            pedido.VincularLineas();

            // 17/12/26: cambios en un pedido que ya existe (con número, o una ampliación desde la plantilla): sus comprobaciones, el pedido
            // tal como quedaría y la validación del PUT. Un pedido nuevo, como siempre.
            PreparacionModificacion modificacion = null;
            if (pedido.numero > 0 || (peticion.AmpliarPedido ?? 0) > 0)
            {
                modificacion = await PrepararModificacion(principal, peticion, pedido).ConfigureAwait(true);
                if (modificacion.Error != null)
                {
                    return modificacion.Error;
                }
                pedido = modificacion.Pedido;
            }

            RespuestaValidacion validacion = modificacion != null ? modificacion.Validacion : validar(pedido, principal);
            if (validacion == null || validacion.ValidacionSuperada)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_NO_NECESITA);
            }

            string huella = ReglasAutorizacionPedido.Huella(pedido);
            DateTime cuando = ahora();
            int? identica = await repositorio.PendienteIdentica(solicitante, huella, cuando - ReglasAutorizacionPedido.VENTANA_IDENTICA).ConfigureAwait(true);
            if (identica.HasValue)
            {
                return new ResultadoAutorizacionPedido
                {
                    Codigo = HttpStatusCode.Conflict,
                    Mensaje = TextosAutorizacionPedido.ERROR_YA_SOLICITADA,
                    IdExistente = identica
                };
            }

            MotivosAutorizacionPedido motivos = MotivosAutorizacionPedido.De(validacion);
            var fila = new FilaAutorizacionPedido
            {
                Empresa = pedido.empresa.Trim(),
                Cliente = pedido.cliente.Trim(),
                Contacto = pedido.contacto?.Trim(),
                Solicitante = solicitante,
                FechaSolicitud = cuando,
                PedidoJson = SerializarPedido(pedido),
                Motivos = motivos.AJson(),
                Comentario = string.IsNullOrWhiteSpace(peticion.Comentario) ? null : peticion.Comentario.Trim(),
                Estado = EstadosAutorizacionPedido.PENDIENTE,
                Huella = huella,
                PermisoNecesario = PermisoNecesario(validacion),
                Importe = ImporteSeguro(pedido),
                NumeroLineas = pedido.Lineas.Count,
                Vendedor = pedido.vendedor?.Trim(),
                Almacenes = ReglasAutorizacionPedido.Almacenes(pedido),
                PedidoExistente = modificacion?.Numero,
                VersionPedido = modificacion?.Version,
                PedidoAntes = modificacion?.PedidoAntes
            };
            fila.Id = await repositorio.Insertar(fila).ConfigureAwait(true);
            // 17/12/26: la nueva petición de cambios en el mismo pedido sustituye a la suya que siga pendiente
            List<int> sustituidas = modificacion != null
                ? await SustituirPendientesDelMismoPedido(fila).ConfigureAwait(true)
                : new List<int>();

            List<string> quienes = await destinatarios.Leer(fila.Empresa, fila.ListaAlmacenes(), fila.PermisoNecesario, solicitante).ConfigureAwait(true)
                ?? new List<string>();
            try
            {
                FilaAutorizacionPedido conNombre = await repositorio.Leer(fila.Id).ConfigureAwait(true);
                fila.NombreCliente = conNombre?.NombreCliente;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Novedades 1258] Solicitud {fila.Id}: no se ha podido leer el nombre del cliente: {ex.Message}", ex));
            }
            await avisos.Pedida(quienes, TextosAutorizacionPedido.Pedida(fila, motivos.Motivos)).ConfigureAwait(true);

            return ResultadoAutorizacionPedido.Bien(new SolicitudAutorizacionCreadaDTO
            {
                Id = fila.Id,
                Estado = EstadosAutorizacionPedido.PENDIENTE,
                Motivos = motivos.Motivos,
                Errores = motivos.Errores,
                Destinatarios = quienes.Select(ReglaOmitirValidacionPedido.SinDominio).ToList(),
                PedidoExistente = fila.PedidoExistente,
                Sustituye = sustituidas
            }, HttpStatusCode.Created);
        }

        // ----- GET -----

        public async Task<List<AutorizacionPedidoDTO>> Listado(IPrincipal principal, bool pendientes, bool mias)
        {
            string usuario = usuarioDe(principal, null);
            List<FilaAutorizacionPedido> filas = await repositorio.Listado(ahora().Date.AddDays(-ReglasAutorizacionPedido.DIAS_LISTADO), pendientes)
                .ConfigureAwait(true) ?? new List<FilaAutorizacionPedido>();
            Func<string, string, string, string> lector = Memorizado(leerParametro);
            List<AutorizacionPedidoDTO> lista = filas
                .Where(f => ReglasAutorizacionPedido.EsDe(f.Solicitante, usuario) || (!mias && PuedeAutorizar(principal, usuario, f, lector)))
                .Select(f => ConPermisos(ADto(f, conPedido: false), f, principal, usuario, lector))
                .ToList();
            // 17/12/26: otra pendiente de cambios en el mismo pedido (sin consultas: con las filas leídas)
            foreach (AutorizacionPedidoDTO dto in lista)
            {
                ConOtraPendienteMismoPedido(dto, filas);
            }
            if (lista.Any(d => d.Estado == EstadosAutorizacionPedido.PENDIENTE))
            {
                // Incidencia 1556: UNA consulta más para todo el listado (nunca una por fila), y solo si hay alguna pendiente
                Dictionary<int, SolicitudComparable> duplicadas = await Duplicadas(null).ConfigureAwait(true);
                foreach (AutorizacionPedidoDTO dto in lista)
                {
                    ConPosibleDuplicada(dto, duplicadas);
                }
            }
            return lista;
        }

        /// <summary>
        /// Incidencia 1556: las pendientes que parecen la misma petición que otra ya autorizada (<see cref="ReglaAutorizacionDuplicada"/>),
        /// todas o solo <paramref name="idPendiente"/>. Si no se puede leer, ELMAH y ninguna (el listado y el detalle no se rompen por esto).
        /// </summary>
        private async Task<Dictionary<int, SolicitudComparable>> Duplicadas(int? idPendiente)
        {
            try
            {
                List<FilaAutorizacionPedido> parejas = await repositorio.ParejasPosiblesDuplicadas(idPendiente).ConfigureAwait(true)
                    ?? new List<FilaAutorizacionPedido>();
                // 17/12/26: los cambios en un pedido que ya existe no son «el pedido dos veces» (los protege su Version): fuera
                return ReglaAutorizacionDuplicada.Duplicadas(parejas.Where(f => f != null && !f.PedidoExistente.HasValue).Select(SolicitudComparable.De));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, incidencia 1556] No se han podido buscar las peticiones duplicadas" +
                    (idPendiente.HasValue ? $" de la solicitud {idPendiente.Value}" : string.Empty) + $": {ex.Message}", ex));
                return new Dictionary<int, SolicitudComparable>();
            }
        }

        internal static AutorizacionPedidoDTO ConPosibleDuplicada(AutorizacionPedidoDTO dto, IReadOnlyDictionary<int, SolicitudComparable> duplicadas)
        {
            if (dto != null && dto.Estado == EstadosAutorizacionPedido.PENDIENTE && duplicadas != null
                && duplicadas.TryGetValue(dto.Id, out SolicitudComparable autorizada))
            {
                dto.PosibleDuplicadaDe = ReglaAutorizacionDuplicada.ADto(autorizada);
                dto.TextoPosibleDuplicada = ReglaAutorizacionDuplicada.Texto(dto.FechaSolicitud, dto.PosibleDuplicadaDe);
            }
            return dto;
        }

        public async Task<ResultadoAutorizacionPedido> Leer(IPrincipal principal, int id)
        {
            FilaAutorizacionPedido fila = await repositorio.Leer(id).ConfigureAwait(true);
            if (fila == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.NotFound, TextosAutorizacionPedido.ERROR_NO_ENCONTRADA);
            }
            string usuario = usuarioDe(principal, null);
            Func<string, string, string, string> lector = Memorizado(leerParametro);
            if (!ReglasAutorizacionPedido.EsDe(fila.Solicitante, usuario) && !PuedeAutorizar(principal, usuario, fila, lector))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Forbidden, TextosAutorizacionPedido.ERROR_SIN_PERMISO_VER);
            }
            AutorizacionPedidoDTO detalle = ConPermisos(ADto(fila, conPedido: true), fila, principal, usuario, lector);
            if (fila.Estado == EstadosAutorizacionPedido.PENDIENTE)
            {
                ConPosibleDuplicada(detalle, await Duplicadas(id).ConfigureAwait(true));
            }
            if (fila.PedidoExistente.HasValue)
            {
                await ConCambios(detalle, fila).ConfigureAwait(true);
            }
            return ResultadoAutorizacionPedido.Bien(detalle);
        }

        /// <summary>
        /// NestoAPI#909: PuedeAutorizar y PuedeAnular para quien pregunta. Con el lector memorizado de la petición, los parámetros del
        /// usuario se leen una vez por petición (no por fila); en las suyas o las ya resueltas ni se miran.
        /// </summary>
        internal static AutorizacionPedidoDTO ConPermisos(AutorizacionPedidoDTO dto, FilaAutorizacionPedido fila, IPrincipal principal, string usuario,
            Func<string, string, string, string> lector)
        {
            bool suya = ReglasAutorizacionPedido.EsDe(fila.Solicitante, usuario);
            bool pendiente = ReglasAutorizacionPedido.MotivoNoPendiente(fila) == null;
            dto.PuedeAutorizar = pendiente && !suya && PuedeAutorizar(principal, usuario, fila, lector);
            dto.PuedeAnular = pendiente && suya;
            return dto;
        }

        // ----- POST …/{id}/Autorizar -----

        /// <param name="crearPedido">El POST de PedidosVenta (el pedido, quien lo autoriza): el MISMO camino que «crearlo de todos modos».</param>
        /// <param name="modificarPedido">17/12/26: el PUT de PedidosVenta (el pedido, quien lo autoriza), para las solicitudes de cambios.</param>
        public async Task<ResultadoAutorizacionPedido> Autorizar(IPrincipal principal, int id, AutorizarPedidoRequest peticion,
            Func<PedidoVentaDTO, string, Task<IHttpActionResult>> crearPedido,
            Func<PedidoVentaDTO, string, Task<IHttpActionResult>> modificarPedido = null)
        {
            string motivoComentario = ReglasAutorizacionPedido.MotivoTextoNoValido(peticion?.Comentario, "El comentario");
            if (motivoComentario != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, motivoComentario);
            }
            FilaAutorizacionPedido fila = await repositorio.Leer(id).ConfigureAwait(true);
            if (fila == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.NotFound, TextosAutorizacionPedido.ERROR_NO_ENCONTRADA);
            }
            string autorizador = usuarioDe(principal, null);
            if (!PuedeAutorizar(principal, autorizador, fila, leerParametro))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Forbidden, TextosAutorizacionPedido.ERROR_SIN_PERMISO_AUTORIZAR);
            }
            string noPendiente = ReglasAutorizacionPedido.MotivoNoPendiente(fila);
            if (noPendiente != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, noPendiente);
            }
            // 17/12/26: unos cambios en un pedido que ya existe solo los autoriza quien sabe que lo son (un Nesto o una NestoApp de antes
            // lo enseñarían como un pedido nuevo)
            if (fila.PedidoExistente.HasValue && peticion?.ConfirmarModificacion != true)
            {
                return new ResultadoAutorizacionPedido
                {
                    Codigo = HttpStatusCode.Conflict,
                    Mensaje = TextosModificacionAutorizacion.EsModificacion(fila.PedidoExistente.Value),
                    CodigoApi = TextosModificacionAutorizacion.CODIGO_ES_MODIFICACION
                };
            }

            using (IDisposable bloqueo = repositorio.BloquearParaAutorizar(id))
            {
                if (bloqueo == null)
                {
                    return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, TextosAutorizacionPedido.ERROR_SE_ESTA_AUTORIZANDO);
                }
                // Con el bloqueo cogido, otra vez: puede haberla resuelto otro mientras tanto
                fila = await repositorio.Leer(id).ConfigureAwait(true);
                noPendiente = fila == null ? TextosAutorizacionPedido.ERROR_NO_ENCONTRADA : ReglasAutorizacionPedido.MotivoNoPendiente(fila);
                if (noPendiente != null)
                {
                    return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, noPendiente);
                }
                if (fila.PedidoExistente.HasValue)
                {
                    // 17/12/26: los cambios en un pedido que ya existe, por el PUT de siempre y solo si el pedido sigue siendo el de entonces
                    return await AutorizarModificacion(fila, autorizador, peticion, modificarPedido).ConfigureAwait(true);
                }
                // Incidencia 1556: si parece la misma petición que otra ya autorizada, no se crea nada sin la confirmación expresa
                if (peticion?.ConfirmarDuplicada != true)
                {
                    Dictionary<int, SolicitudComparable> duplicadas = await Duplicadas(id).ConfigureAwait(true);
                    if (duplicadas.TryGetValue(id, out SolicitudComparable autorizada))
                    {
                        PosibleDuplicadaDTO deCual = ReglaAutorizacionDuplicada.ADto(autorizada);
                        return new ResultadoAutorizacionPedido
                        {
                            Codigo = HttpStatusCode.Conflict,
                            Mensaje = ReglaAutorizacionDuplicada.Texto(fila.FechaSolicitud, deCual),
                            PosibleDuplicadaDe = deCual
                        };
                    }
                }
                PedidoVentaDTO pedido = PedidoParaCrear(fila);
                if (pedido == null)
                {
                    return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_PEDIDO_ILEGIBLE);
                }

                pedido.AutorizadoPor = ReglaOmitirValidacionPedido.SinDominio(autorizador);
                IHttpActionResult alta = await crearPedido(pedido, autorizador).ConfigureAwait(true);
                int? numero = NumeroCreado(alta);
                if (!numero.HasValue)
                {
                    // Stock, cliente, fecha lejana… lo que diga el POST de siempre; la solicitud sigue pendiente
                    return new ResultadoAutorizacionPedido { Codigo = HttpStatusCode.BadRequest, RespuestaAlta = alta };
                }

                return await MarcarAutorizada(fila, autorizador, peticion, numero.Value).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Tras crear el pedido (o aplicar los cambios, 17/12/26): la solicitud Autorizada con su número, el rastro y los avisos. Lo que falle
        /// aquí va a ELMAH: el pedido ya está.
        /// </summary>
        /// <param name="fusion">Sugerencia 1775: los cambios se han aplicado sobre un pedido que había cambiado; null si no.</param>
        private async Task<ResultadoAutorizacionPedido> MarcarAutorizada(FilaAutorizacionPedido fila, string autorizador, AutorizarPedidoRequest peticion, int numero,
            ResultadoFusionPedido fusion = null)
        {
            int id = fila.Id;
            string comentario = string.IsNullOrWhiteSpace(peticion?.Comentario) ? null : peticion.Comentario.Trim();
            DateTime cuando = ahora();
            try
            {
                if (!await repositorio.Resolver(id, EstadosAutorizacionPedido.AUTORIZADA, autorizador, cuando, comentario, numero).ConfigureAwait(true))
                {
                    ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Novedades 1258] Solicitud {id}: el pedido {numero} se ha creado (o cambiado) pero la " +
                        "solicitud ya no estaba pendiente al marcarla autorizada."));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Novedades 1258] Solicitud {id}: el pedido {numero} se ha creado pero no se ha " +
                    $"podido marcar autorizada: {ex.Message}", ex));
            }
            await repositorio.Rastro(RepositorioAutorizacionesPedido.TABLA_RASTRO,
                JsonConvert.SerializeObject(new { Solicitud = id, fila.Empresa, fila.Cliente, fila.Contacto, fila.Solicitante, Motivos = MotivosAutorizacionPedido.DeJson(fila.Motivos).Motivos }),
                JsonConvert.SerializeObject(new { Pedido = numero, Autorizo = autorizador, Comentario = comentario, EraModificacion = fila.PedidoExistente.HasValue }),
                autorizador).ConfigureAwait(true);
            if (fusion != null)
            {
                // Rastro nunca lanza (lo que falle, a ELMAH): el pedido ya está guardado
                await repositorio.Rastro(RepositorioAutorizacionesPedido.TABLA_RASTRO_FUSION,
                    JsonConvert.SerializeObject(new { Solicitud = id, Pedido = numero }),
                    JsonConvert.SerializeObject(new { CambiosDeOtros = fusion.CambiosDeOtros }), autorizador).ConfigureAwait(true);
            }

            fila.Estado = EstadosAutorizacionPedido.AUTORIZADA;
            fila.UsuarioResolucion = autorizador;
            fila.FechaResolucion = cuando;
            fila.MotivoResolucion = comentario;
            fila.PedidoCreado = numero;
            await AvisarResuelta(fila, autorizador).ConfigureAwait(true);
            return ResultadoAutorizacionPedido.Bien(new ResolucionAutorizacionPedidoDTO
            {
                Id = id,
                Estado = EstadosAutorizacionPedido.AUTORIZADA,
                Pedido = numero,
                EraModificacion = fila.PedidoExistente.HasValue ? true : (bool?)null,
                Fusionada = fusion != null,
                CambiosDeOtros = fusion?.CambiosDeOtros
            });
        }

        // ----- POST …/{id}/Denegar -----

        public async Task<ResultadoAutorizacionPedido> Denegar(IPrincipal principal, int id, DenegarPedidoRequest peticion)
        {
            string motivo = peticion?.Motivo?.Trim();
            if (string.IsNullOrEmpty(motivo))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, TextosAutorizacionPedido.ERROR_SIN_MOTIVO);
            }
            string largo = ReglasAutorizacionPedido.MotivoTextoNoValido(motivo, "El motivo");
            if (largo != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.BadRequest, largo);
            }
            FilaAutorizacionPedido fila = await repositorio.Leer(id).ConfigureAwait(true);
            if (fila == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.NotFound, TextosAutorizacionPedido.ERROR_NO_ENCONTRADA);
            }
            string usuario = usuarioDe(principal, null);
            if (!PuedeAutorizar(principal, usuario, fila, leerParametro))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Forbidden, TextosAutorizacionPedido.ERROR_SIN_PERMISO_AUTORIZAR);
            }
            return await Cerrar(fila, EstadosAutorizacionPedido.DENEGADA, usuario, motivo, avisarAlSolicitante: true).ConfigureAwait(true);
        }

        // ----- DELETE …/{id} -----

        public async Task<ResultadoAutorizacionPedido> Anular(IPrincipal principal, int id)
        {
            FilaAutorizacionPedido fila = await repositorio.Leer(id).ConfigureAwait(true);
            if (fila == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.NotFound, TextosAutorizacionPedido.ERROR_NO_ENCONTRADA);
            }
            string usuario = usuarioDe(principal, null);
            if (!ReglasAutorizacionPedido.EsDe(fila.Solicitante, usuario))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Forbidden, TextosAutorizacionPedido.ERROR_SIN_PERMISO_ANULAR);
            }
            return await Cerrar(fila, EstadosAutorizacionPedido.ANULADA, usuario, null, avisarAlSolicitante: false).ConfigureAwait(true);
        }

        private async Task<ResultadoAutorizacionPedido> Cerrar(FilaAutorizacionPedido fila, string estado, string usuario, string motivo, bool avisarAlSolicitante)
        {
            string noPendiente = ReglasAutorizacionPedido.MotivoNoPendiente(fila);
            if (noPendiente != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, noPendiente);
            }
            DateTime cuando = ahora();
            if (!await repositorio.Resolver(fila.Id, estado, usuario, cuando, motivo, null).ConfigureAwait(true))
            {
                FilaAutorizacionPedido releida = await repositorio.Leer(fila.Id).ConfigureAwait(true);
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict,
                    ReglasAutorizacionPedido.MotivoNoPendiente(releida) ?? "Esta solicitud ya no está pendiente.");
            }
            fila.Estado = estado;
            fila.UsuarioResolucion = usuario;
            fila.FechaResolucion = cuando;
            fila.MotivoResolucion = motivo;
            if (avisarAlSolicitante)
            {
                await AvisarResuelta(fila, usuario).ConfigureAwait(true);
            }
            else
            {
                await QuitarDeLosDemas(fila, usuario).ConfigureAwait(true);
            }
            return ResultadoAutorizacionPedido.Bien(new ResolucionAutorizacionPedidoDTO { Id = fila.Id, Estado = estado });
        }

        private async Task AvisarResuelta(FilaAutorizacionPedido fila, string quien)
        {
            try
            {
                await avisos.Resuelta(fila.Solicitante, fila.Empresa, fila.Vendedor, TextosAutorizacionPedido.Resuelta(fila)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Novedades 1258] Solicitud {fila.Id}: aviso a quien la pidió: {ex.Message}", ex));
            }
            await QuitarDeLosDemas(fila, quien).ConfigureAwait(true);
        }

        private async Task QuitarDeLosDemas(FilaAutorizacionPedido fila, string quien)
        {
            try
            {
                List<string> todos = await destinatarios.Leer(fila.Empresa, fila.ListaAlmacenes(), fila.PermisoNecesario, fila.Solicitante).ConfigureAwait(true)
                    ?? new List<string>();
                List<string> demas = ReglasAutorizacionPedido.DemasAlResolver(todos, quien, fila.Solicitante);
                avisos.QuitarDeLosDemas(demas, TextosAutorizacionPedido.NotificacionResuelta(fila));
                // Nesto#657 (Carlos 01/12/26): además, un aviso discreto en su campana; al guardarse, sus Nesto reciben «hayNotificacionesNuevas»
                // y el aviso de la lista de pedidos se corrige sin esperar a que vuelvan a entrar.
                if (demas.Count > 0)
                {
                    await avisos.Campana(demas, TextosAutorizacionPedido.CerradaParaLosDemas(fila)).ConfigureAwait(true);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Autorizaciones de pedidos, Novedades 1258] Solicitud {fila.Id}: notificacionResuelta: {ex.Message}", ex));
            }
        }

        // ----- Nesto#657: recordatorio de las pendientes (job autorizaciones-pedido-pendientes) -----

        /// <summary>
        /// Nesto#657 (sugerencia 1523, Carlos 01/12/26): a cada solicitud Pendiente desde hace más de un día laborable que no se haya
        /// recordado hoy (<see cref="ReglaRecordatorioAutorizacionPedido"/>), un recordatorio en la campana a los que pueden autorizarla
        /// (los mismos destinatarios del aviso inicial, <see cref="IDestinatariosAutorizacionPedido"/>) y otro a quien la pidió; y el
        /// rastro en Modificaciones (Tabla <see cref="RepositorioAutorizacionesPedido.TABLA_RASTRO_RECORDATORIO"/>) para no repetirlo
        /// ese día. Sin pendientes, no manda nada. Lo que falla en una solicitud va a <paramref name="registrar"/> y sigue con la siguiente.
        /// </summary>
        public async Task<ResultadoRecordatorioAutorizacionesPedido> RecordarPendientes(DateTime cuando, Func<DateTime, bool> esFestivo, Action<Exception> registrar)
        {
            var resultado = new ResultadoRecordatorioAutorizacionesPedido();
            if (!repositorio.TablaExiste())
            {
                return resultado;
            }
            List<FilaAutorizacionPedido> pendientes = await repositorio.Listado(cuando.Date.AddDays(-ReglasAutorizacionPedido.DIAS_LISTADO), true)
                .ConfigureAwait(false) ?? new List<FilaAutorizacionPedido>();
            if (pendientes.Count == 0)
            {
                return resultado;
            }
            List<string> yaRecordadas = await repositorio.RastrosDesde(RepositorioAutorizacionesPedido.TABLA_RASTRO_RECORDATORIO, cuando.Date)
                .ConfigureAwait(false) ?? new List<string>();

            foreach (FilaAutorizacionPedido fila in ReglaRecordatorioAutorizacionPedido.ARecordar(pendientes, cuando, esFestivo, yaRecordadas))
            {
                try
                {
                    List<string> quienes = await destinatarios.Leer(fila.Empresa, fila.ListaAlmacenes(), fila.PermisoNecesario, fila.Solicitante)
                        .ConfigureAwait(false) ?? new List<string>();
                    if (quienes.Count > 0)
                    {
                        await avisos.Campana(quienes, TextosAutorizacionPedido.Recordatorio(fila, cuando)).ConfigureAwait(false);
                    }
                    else
                    {
                        registrar?.Invoke(new Exception($"[Autorizaciones de pedidos, Nesto#657] Solicitud {fila.Id}: pendiente desde {fila.FechaSolicitud:dd/MM/yyyy HH:mm} " +
                            "y no hay nadie que pueda autorizarla."));
                    }
                    string solicitante = ReglasAutorizacionPedido.UsuarioDeNesto(fila.Solicitante);
                    if (solicitante != null)
                    {
                        await avisos.Campana(new List<string> { solicitante }, TextosAutorizacionPedido.RecordatorioAlSolicitante(fila, cuando, quienes.Count > 0))
                            .ConfigureAwait(false);
                    }
                    await repositorio.Rastro(RepositorioAutorizacionesPedido.TABLA_RASTRO_RECORDATORIO,
                        ReglaRecordatorioAutorizacionPedido.Clave(fila.Id, cuando.Date),
                        JsonConvert.SerializeObject(new { Solicitud = fila.Id, fila.Cliente, fila.Solicitante, fila.FechaSolicitud, Avisados = quienes }),
                        USUARIO_RECORDATORIO).ConfigureAwait(false);
                    resultado.Recordadas.Add(fila.Id);
                    resultado.Avisados += quienes.Count;
                }
                catch (Exception ex)
                {
                    registrar?.Invoke(new Exception($"[Autorizaciones de pedidos, Nesto#657] Solicitud {fila.Id}: no se ha podido recordar: {ex.Message}", ex));
                }
            }
            return resultado;
        }

        internal const string USUARIO_RECORDATORIO = "Sistema (autorizaciones de pedidos)";

        // ----- Sugerencia 1763: «Recordar» a mano -----

        /// <summary>
        /// Sugerencia 1763 (María José; Carlos 22/12/26): quien pidió la autorización se la recuerda a los que pueden autorizarla (los
        /// mismos destinatarios del aviso inicial), por la campana. Solo el solicitante (403), solo Pendiente (409) y con
        /// <see cref="ReglaRecordarAutorizacionAMano"/>: una hora desde que se pidió o desde el último, y tres como mucho (409 con código).
        /// El rastro va a Modificaciones ANTES de avisar: si no se puede apuntar no se manda, para que el tope se cumpla siempre.
        /// </summary>
        public async Task<ResultadoAutorizacionPedido> RecordarAMano(IPrincipal principal, int id)
        {
            FilaAutorizacionPedido fila = await repositorio.Leer(id).ConfigureAwait(false);
            if (fila == null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.NotFound, TextosAutorizacionPedido.ERROR_NO_ENCONTRADA);
            }
            string usuario = usuarioDe(principal, null);
            if (!ReglasAutorizacionPedido.EsDe(fila.Solicitante, usuario))
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Forbidden, TextosAutorizacionPedido.ERROR_SIN_PERMISO_RECORDAR);
            }
            string noPendiente = ReglasAutorizacionPedido.MotivoNoPendiente(fila);
            if (noPendiente != null)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, noPendiente);
            }
            DateTime cuando = ahora();
            List<string> rastros = await repositorio.RastrosDesde(RepositorioAutorizacionesPedido.TABLA_RASTRO_RECORDATORIO_A_MANO, fila.FechaSolicitud.Date)
                .ConfigureAwait(false) ?? new List<string>();
            List<DateTime> hechos = ReglaRecordarAutorizacionAMano.Hechos(fila.Id, rastros);
            (string Codigo, string Mensaje)? motivo = ReglaRecordarAutorizacionAMano.MotivoNoSePuede(fila.FechaSolicitud, cuando, hechos);
            if (motivo != null)
            {
                ResultadoAutorizacionPedido no = ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, motivo.Value.Mensaje);
                no.CodigoApi = motivo.Value.Codigo;
                return no;
            }
            List<string> quienes = await destinatarios.Leer(fila.Empresa, fila.ListaAlmacenes(), fila.PermisoNecesario, fila.Solicitante)
                .ConfigureAwait(false) ?? new List<string>();
            if (quienes.Count == 0)
            {
                return ResultadoAutorizacionPedido.Error(HttpStatusCode.Conflict, TextosAutorizacionPedido.ERROR_RECORDAR_SIN_NADIE);
            }
            await repositorio.Rastro(RepositorioAutorizacionesPedido.TABLA_RASTRO_RECORDATORIO_A_MANO,
                ReglaRecordarAutorizacionAMano.Clave(fila.Id, cuando),
                JsonConvert.SerializeObject(new { Solicitud = fila.Id, fila.Cliente, fila.Solicitante, fila.FechaSolicitud, Avisados = quienes }),
                usuario).ConfigureAwait(false);
            await avisos.Campana(quienes, TextosAutorizacionPedido.RecordatorioAMano(fila, cuando)).ConfigureAwait(false);
            int van = hechos.Count + 1;
            return ResultadoAutorizacionPedido.Bien(new RecordatorioAManoAutorizacionDTO
            {
                Id = fila.Id,
                Avisados = quienes.Select(ReglaOmitirValidacionPedido.SinDominio).Where(n => !string.IsNullOrWhiteSpace(n)).ToList(),
                Quedan = ReglaRecordarAutorizacionAMano.MAXIMO - van,
                Mensaje = ReglaRecordarAutorizacionAMano.MensajeHecho(quienes, van, cuando)
            });
        }

        // ----- piezas -----

        /// <summary>LA REGLA del pedido de la solicitud para quien pregunta (con sus parámetros).</summary>
        internal static bool PuedeAutorizar(IPrincipal principal, string usuario, FilaAutorizacionPedido fila, Func<string, string, string, string> lector)
            => ReglaOmitirValidacionPedido.PuedeOmitir(principal, usuario, fila.Empresa, fila.ListaAlmacenes(), fila.PermisoNecesario, lector);

        /// <summary>El pedido tal como se guardó, listo para el POST: a nombre del solicitante y «de todos modos». Null si el JSON no se lee.</summary>
        internal static PedidoVentaDTO PedidoParaCrear(FilaAutorizacionPedido fila)
        {
            PedidoVentaDTO pedido;
            try
            {
                pedido = string.IsNullOrWhiteSpace(fila?.PedidoJson) ? null : JsonConvert.DeserializeObject<PedidoVentaDTO>(fila.PedidoJson);
            }
            catch (JsonException)
            {
                return null;
            }
            if (pedido == null)
            {
                return null;
            }
            pedido.numero = 0;
            pedido.Usuario = fila.Solicitante;
            pedido.CreadoSinPasarValidacion = true;
            pedido.VincularLineas();
            return pedido;
        }

        /// <summary>El número del pedido creado si el POST ha ido bien (201 con el pedido); si no, null.</summary>
        internal static int? NumeroCreado(IHttpActionResult resultado)
        {
            PedidoVentaDTO pedido = (resultado as CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO>)?.Content
                ?? (resultado as CreatedNegotiatedContentResult<PedidoVentaDTO>)?.Content
                ?? (resultado as OkNegotiatedContentResult<PedidoVentaDTO>)?.Content;
            return pedido != null && pedido.numero > 0 ? pedido.numero : (int?)null;
        }

        private static string PermisoNecesario(RespuestaValidacion validacion)
        {
            string permiso = validacion?.PermisoNecesario;
            if (string.IsNullOrWhiteSpace(permiso))
            {
                permiso = validacion?.Errores?.Select(e => e?.PermisoNecesario).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            }
            return string.IsNullOrWhiteSpace(permiso) ? null : permiso.Trim();
        }

        private static decimal ImporteSeguro(PedidoVentaDTO pedido)
        {
            try
            {
                return pedido.BaseImponible;
            }
            catch
            {
                return 0;
            }
        }

        private static Func<string, string, string, string> Memorizado(Func<string, string, string, string> lector)
        {
            var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return (empresa, usuario, clave) =>
            {
                string k = string.Join("|", empresa, usuario, clave);
                if (!cache.TryGetValue(k, out string valor))
                {
                    valor = lector(empresa, usuario, clave);
                    cache[k] = valor;
                }
                return valor;
            };
        }

        internal static AutorizacionPedidoDTO ADto(FilaAutorizacionPedido f, bool conPedido)
        {
            MotivosAutorizacionPedido motivos = MotivosAutorizacionPedido.DeJson(f.Motivos);
            PedidoVentaDTO pedido = null;
            if (conPedido && !string.IsNullOrWhiteSpace(f.PedidoJson))
            {
                try
                {
                    pedido = JsonConvert.DeserializeObject<PedidoVentaDTO>(f.PedidoJson);
                }
                catch (JsonException)
                {
                    pedido = null;
                }
            }
            return new AutorizacionPedidoDTO
            {
                Id = f.Id,
                Estado = f.Estado,
                Empresa = f.Empresa,
                Cliente = f.Cliente,
                Contacto = f.Contacto,
                NombreCliente = f.NombreCliente,
                Solicitante = f.Solicitante,
                NombreSolicitante = ReglaOmitirValidacionPedido.SinDominio(f.Solicitante),
                FechaSolicitud = f.FechaSolicitud,
                Importe = f.Importe,
                NumeroLineas = f.NumeroLineas,
                Motivos = motivos.Motivos,
                Errores = motivos.Errores,
                Comentario = f.Comentario,
                UsuarioResolucion = f.UsuarioResolucion,
                FechaResolucion = f.FechaResolucion,
                MotivoResolucion = f.MotivoResolucion,
                PedidoCreado = f.PedidoCreado,
                Pedido = pedido,
                PedidoExistente = f.PedidoExistente,
                TextoPedidoExistente = TextosAutorizacionPedido.TextoPedidoExistente(f.PedidoExistente)
            };
        }

        /// <summary>
        /// El pedido tal como llegó. «RecogeEnTienda» se lee calculado de la ruta pero al escribir null es «no tocar» (NestoAPI#571): se
        /// guarda lo que mandó el cliente, no lo calculado, para que el POST de la autorización haga lo mismo que habría hecho el suyo.
        /// </summary>
        internal static string SerializarPedido(PedidoVentaDTO pedido)
        {
            Newtonsoft.Json.Linq.JObject o = Newtonsoft.Json.Linq.JObject.FromObject(pedido);
            o[nameof(PedidoVentaDTO.RecogeEnTienda)] = pedido.RecogeEnTiendaRecibido.HasValue
                ? new Newtonsoft.Json.Linq.JValue(pedido.RecogeEnTiendaRecibido.Value)
                : Newtonsoft.Json.Linq.JValue.CreateNull();
            return o.ToString(Formatting.None);
        }
    }
}
