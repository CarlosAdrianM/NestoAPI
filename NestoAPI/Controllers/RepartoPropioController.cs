using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using NestoAPI.Infraestructure;
using NestoAPI.Infrastructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#739: el reparto propio desde Ariadna (lista del día, escanear un bulto, entregar con prueba de entrega,
    /// incidencias) y la prueba de entrega para Nesto. Contrato en el comentario de la issue del 29/10/26. Lo usan Almacén,
    /// Administración, Dirección e Informática; la prueba de entrega (firma, DNI) solo los grupos de
    /// <see cref="PermisosRepartoPropio.GRUPOS_DATOS_PERSONALES"/>.
    /// </summary>
    [Authorize]
    [RoutePrefix("api/RepartoPropio")]
    [ApuntarLecturasRechazadas] // Carlos 20/11/26: los 4xx de las lecturas del repartidor se guardan (punto único)
    public class RepartoPropioController : ApiController
    {
        private readonly NVEntities db;
        private readonly ServicioRepartoPropio servicio;

        public RepartoPropioController() : this(new NVEntities())
        {
        }

        internal RepartoPropioController(NVEntities db)
            : this(db, new ServicioRepartoPropio(new RepositorioRepartoPropio(db), avisarIncidencia: AvisadorIncidenciasEnvio.AvisarConContextoPropioAsync,
                informes: () => new Infraestructure.Informes.InformesService(db), carga: new RepositorioCargaFurgoneta(db),
                paradas: DependenciasParadasReparto.DeLaBaseDeDatos(db, new Infraestructure.Notificaciones.AvisosAlmacenSignalR()),
                firmas: DependenciasFirmasReparto.DeProduccion()))
        {
            // NestoAPI#773: tarjeta pagada y autorización para no cobrar al entregar
            servicio.CobroEntrega = new ComprobadorCobroEntrega(new RepositorioCobrosTarjetaReparto(db), new RepositorioAutorizacionesReembolso(db));
            // NestoAPI#786: el efectivo de una nota de cobro liquida sus efectos como «Cobrar una deuda»
            servicio.CobrosDeuda = new ServicioCobrosReparto(new RepositorioCobrosReparto(db));
            // NestoAPI#844: la caja sin cerrar bloquea terminar la jornada y empezar el día siguiente (cargar, recoger, cobrar)
            servicio.ControlCaja = NuevoControlCaja(db);
            // Novedad 1366: entregado el original, su reenvío sin tramitar sobra
            servicio.ResolverReenvioSobrante = ReenvioEntregadoPorLaAgencia.ResolverConContextoPropioAsync;
            // Punto 5 (20/11/26): «No se ha recogido», comentario de la recogida y «Anular recogida»
            servicio.Recogidas = new RecogidasParadaRepartoSql();
        }

        private static ControlCajaReparto NuevoControlCaja(NVEntities db)
            => new ControlCajaReparto(informes: () => new Infraestructure.Informes.InformesService(db));

        // GET api/RepartoPropio/MisCobros?fecha=2026-10-29
        /// <summary>El extracto del día de la caja del usuario (su CajaDefecto). Sin caja, 400.</summary>
        [HttpGet]
        [Route("MisCobros")]
        [ResponseType(typeof(MisCobrosRepartoDTO))]
        public async Task<IHttpActionResult> GetMisCobros(DateTime? fecha = null)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.MisCobros(fecha, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        internal RepartoPropioController(NVEntities db, ServicioRepartoPropio servicio)
        {
            this.db = db;
            this.servicio = servicio;
        }

        private ServicioCobrosReparto servicioCobros;

        /// <summary>NestoAPI#766: el cobro de deudas en efectivo (sustituible en tests).</summary>
        internal ServicioCobrosReparto ServicioCobros
        {
            get
            {
                if (servicioCobros == null)
                {
                    var repositorio = new RepositorioCobrosReparto(db);
                    // Caso del 20/11/26: un cobro repetido o entero a cuenta se confirma (409 COBRO_REPETIDO / COBRO_TODO_A_CUENTA)
                    servicioCobros = new ServicioCobrosReparto(repositorio) { ControlCaja = NuevoControlCaja(db), CobrosRecientes = repositorio };
                }
                return servicioCobros;
            }
            set => servicioCobros = value;
        }

        // POST api/RepartoPropio/Cobros { Cliente, Contacto, Efectos, Importe, ClaveIdempotencia, FechaHora }
        /// <summary>
        /// NestoAPI#766 (Ariadna#67): el repartidor cobra en EFECTIVO a un cliente algo que debía, como en la caja de Nesto: los
        /// efectos elegidos (o ninguno) y el importe; lo que sobra queda a cuenta. Contra su caja (CajaDefecto de su fila; sin ella,
        /// 400). Idempotente por ClaveIdempotencia (Ariadna lo manda por su cola sin cobertura).
        /// </summary>
        [HttpPost]
        [Route("Cobros")]
        [ResponseType(typeof(ResultadoCobroDeudaDTO))]
        public async Task<IHttpActionResult> Cobrar([FromBody] CobroDeudaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await ServicioCobros.Cobrar(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        private ServicioCierreCajaReparto servicioCierreCaja;

        /// <summary>NestoAPI#802: el cierre de caja del repartidor (sustituible en tests).</summary>
        internal ServicioCierreCajaReparto ServicioCierreCaja
        {
            get => servicioCierreCaja ?? (servicioCierreCaja = new ServicioCierreCajaReparto(new RepositorioCierresCajaReparto(db),
                informes: () => new Infraestructure.Informes.InformesService(db),
                avisador: new AvisadorCierreCaja())); // NestoAPI#844: si no cuadra, aviso urgente a Administración
            set => servicioCierreCaja = value;
        }

        // POST api/RepartoPropio/Caja/Cierre { Importe, ClaveIdempotencia, FechaHora }
        /// <summary>
        /// NestoAPI#802 (Ariadna#85): el repartidor cierra su caja (CajaDefecto de su fila; sin ella, 400) con lo que lleva. Si cuadra con
        /// el saldo de la caja en las empresas 1 y 3, un traspaso por empresa a la 57000016 como Nesto → Cajas → Traspasar de las
        /// tiendas (y punteo por importe). 400 si la caja está a cero; 409 si alguna empresa está en negativo o no cuadra.
        /// Idempotente por ClaveIdempotencia.
        /// </summary>
        [HttpPost]
        [Route("Caja/Cierre")]
        [ResponseType(typeof(ResultadoCierreCajaDTO))]
        public async Task<IHttpActionResult> CerrarCaja([FromBody] CierreCajaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await ServicioCierreCaja.Cerrar(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        // GET api/RepartoPropio/Envios?fecha=2026-10-29&soloMios=true
        /// <summary>
        /// Ariadna#63: con Repartidor y BultosCargados. NestoAPI#759: las paradas (envíos, notas y reposiciones) por Orden; con
        /// soloMios, las del usuario y las que no ha cargado nadie. Punto 6 (20/11/26): con soloMios y soloCargados, SOLO las del usuario.
        /// </summary>
        [HttpGet]
        [Route("Envios")]
        [ResponseType(typeof(List<EnvioRepartoDTO>))]
        public async Task<IHttpActionResult> GetEnvios(DateTime? fecha = null, bool soloMios = false, bool soloCargados = false)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Envios(fecha, soloMios, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), soloCargados));
        }

        // POST api/RepartoPropio/Carga/Terminar { Fecha? }
        /// <summary>
        /// Punto 6 (Carlos 20/11/26): el repartidor ha terminado de cargar. Devuelve las paradas de ese día que no ha cargado NADIE
        /// { SinCargar: [{ EnvioId, CodigoDocumento, Nombre, Poblacion, Bultos, BultosSinCargar }], Total, Mensaje } y, si hay alguna,
        /// avisa a Almacén en la campana (tipo RepartoSinCargar; como mucho cada 30 min por el mismo conjunto). No guarda nada.
        /// </summary>
        [HttpPost]
        [Route("Carga/Terminar")]
        [ResponseType(typeof(ResultadoTerminarCargaDTO))]
        public async Task<IHttpActionResult> TerminarCarga([FromBody] TerminarCargaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.TerminarCarga(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        private ServicioRepartidores repartidores;

        /// <summary>NestoAPI#786: los repartidores (sustituible en los tests).</summary>
        internal ServicioRepartidores Repartidores
        {
            get => repartidores ?? (repartidores = new ServicioRepartidores(new RepositorioRepartidores(db)));
            set => repartidores = value;
        }

        // GET api/RepartoPropio/Repartidores
        /// <summary>
        /// NestoAPI#786: a quién se puede asignar una nota de cobro (Nesto, «Nueva nota de cobro»): los que han movido o cargado bultos
        /// de la furgoneta en los últimos 90 días y el que lo pide, sin dominio y por nombre. [{ Usuario, Nombre }].
        /// </summary>
        [HttpGet]
        [Route("Repartidores")]
        [ResponseType(typeof(List<RepartidorDTO>))]
        public async Task<IHttpActionResult> GetRepartidores()
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Ok(await Repartidores.Lista(UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        // POST api/RepartoPropio/Cargar { Codigo, ClaveIdempotencia, FechaHora, Reasignar }
        /// <summary>
        /// Ariadna#63: el repartidor escanea un bulto al cargarlo en la furgoneta. 409 ENVIO_DE_OTRO_REPARTIDOR (error.details.repartidor)
        /// si lo lleva otro y no se pide Reasignar; 409 si el envío no está en reparto; 400 sin Scripts/Issue739_CargaFurgoneta.sql.
        /// </summary>
        [HttpPost]
        [Route("Cargar")]
        [ResponseType(typeof(ResultadoCargaBultoDTO))]
        public async Task<IHttpActionResult> Cargar([FromBody] CargaBultoRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Cargar(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // GET api/RepartoPropio/Furgoneta?usuario=&todos=false
        /// <summary>
        /// NestoAPI#772: lo que lleva encima el usuario (los bultos cuyo último movimiento es Cargado o Recogido suyo). Con
        /// <paramref name="usuario"/> (otro) o <paramref name="todos"/>, solo Almacén y Dirección. 400 sin Scripts/Issue772_FurgonetaBultos.sql.
        /// </summary>
        [HttpGet]
        [Route("Furgoneta")]
        [ResponseType(typeof(FurgonetaRepartoDTO))]
        public async Task<IHttpActionResult> GetFurgoneta(string usuario = null, bool todos = false)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            string yo = UsuarioAuditoriaHelper.Resolver(User, "NestoAPI");
            bool otro = !string.IsNullOrWhiteSpace(usuario) && !ServicioRepartoPropio.MismoUsuario(usuario, yo);
            if ((otro || todos) && !PermisosRepartoPropio.PuedeVerOtrasFurgonetas(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Almacén y Dirección pueden ver la furgoneta de otro repartidor." });
            }
            return Responder(await servicio.Furgoneta(otro ? usuario.Trim() : yo, todos));
        }

        // POST api/RepartoPropio/Recoger { Codigo, ClaveIdempotencia, FechaHora, Latitud, Longitud }
        /// <summary>
        /// NestoAPI#772: el repartidor lee un bulto que se trae (NR{pedido}-{N} de una nota de recogida o R{traspaso}-{N} de una
        /// reposición de una tienda a Algete) y pasa a su furgoneta. Con el último bulto de la reposición, queda «Recogida».
        /// </summary>
        [HttpPost]
        [Route("Recoger")]
        [ResponseType(typeof(ResultadoMovimientoBultoDTO))]
        public async Task<IHttpActionResult> Recoger([FromBody] MovimientoBultoRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Recoger(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen(), User));
        }

        /// <summary>NestoAPI#859: el servicio de las recogidas imprevistas (sustituible en los tests).</summary>
        internal Func<ServicioRecogidasImprevistas> CrearServicioImprevistas { get; set; }

        private ServicioRecogidasImprevistas ServicioImprevistas() =>
            CrearServicioImprevistas?.Invoke() ?? new ServicioRecogidasImprevistas(new RepositorioRecogidasImprevistasSql(db),
                new RefrescoSeguimientoEnvio(db, new FabricaAgenciasRemotas(db)), new AvisosRecogidaImprevista(),
                new Infraestructure.PreparacionAlmacen.AlmacenFotosBultosAzure());

        // POST api/RepartoPropio/RecogidasImprevistas/Comprobar { EnvioParada? | Empresa?, Cliente, Contacto }
        /// <summary>
        /// NestoAPI#859: antes de llevarse algo que no esperaba, ¿tiene el cliente un envío de agencia (no la 14) con retorno todavía sin
        /// entregar? Refresca su seguimiento con un límite corto (si la agencia no contesta, el último estado conocido y se dice en Mensaje).
        /// 400 sin parada ni cliente; 403; 404 si no existe el envío o el cliente; 503 sin el script.
        /// </summary>
        [HttpPost]
        [Route("RecogidasImprevistas/Comprobar")]
        [ResponseType(typeof(ComprobacionRecogidaImprevistaDTO))]
        public async Task<IHttpActionResult> ComprobarRecogidaImprevista([FromBody] ComprobarRecogidaImprevistaDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return ResponderImprevista(await ServicioImprevistas().Comprobar(peticion).ConfigureAwait(false));
        }

        // POST api/RepartoPropio/RecogidasImprevistas { Clave, FechaHora, EnvioParada? | Empresa?, Cliente, Contacto, Bultos, Texto, FotoBase64?, AceptaRetornoVivo }
        /// <summary>
        /// NestoAPI#859: «Me dan algo que no esperaba». En UNA transacción crea la nota de recogida NR{pedido} (como una recogida solicitada
        /// que nace confirmada, Origen «Repartidor», sin parada ni picking) y apunta sus bultos como «Recogido» en la furgoneta de quien
        /// llama. 201 (repetir con la misma Clave devuelve lo mismo); 400; 403; 404; 409 { Message, Codigo: "RETORNO_VIVO", RetornosVivos }
        /// si hay un retorno vivo y no se acepta (no crea nada); 503 sin el script.
        /// </summary>
        [HttpPost]
        [Route("RecogidasImprevistas")]
        [ResponseType(typeof(RecogidaImprevistaDTO))]
        public async Task<IHttpActionResult> CrearRecogidaImprevista([FromBody] CrearRecogidaImprevistaDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return ResponderImprevista(await ServicioImprevistas().Crear(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")).ConfigureAwait(false));
        }

        private IHttpActionResult ResponderImprevista<T>(ResultadoRecogidaImprevista<T> resultado)
        {
            if (resultado.Codigo == HttpStatusCode.OK || resultado.Codigo == HttpStatusCode.Created)
            {
                return Content(resultado.Codigo, resultado.Contenido);
            }
            if (resultado.CodigoError != null)
            {
                return Content(resultado.Codigo, new { Message = resultado.Mensaje, Codigo = resultado.CodigoError, resultado.RetornosVivos });
            }
            return Content(resultado.Codigo, new { Message = resultado.Mensaje });
        }

        // POST api/RepartoPropio/Descargar { Codigo, ClaveIdempotencia, FechaHora, SinLeer? }
        /// <summary>
        /// NestoAPI#772: por la tarde, cada bulto que sale de la furgoneta. 409 NO_EN_FURGONETA si no está en ninguna. Desde el
        /// 11/11/26 (incidencias 1189/1190): también el papel NE{pedido} (todos los bultos de su envío que estén en una furgoneta) y,
        /// con una NR, el RP sin bulto de la parada de esa recogida. Con SinLeer = true, Codigo es el de un bulto de GET Furgoneta y
        /// se quita sin leerlo solo de la furgoneta del que lo pide (409 EN_OTRA_FURGONETA si lo lleva otro), con rastro y aviso a
        /// Almacén. La respuesta trae Descargados (todo lo que ha salido con esta lectura) y SinLeer.
        /// </summary>
        [HttpPost]
        [Route("Descargar")]
        [ResponseType(typeof(ResultadoMovimientoBultoDTO))]
        public async Task<IHttpActionResult> Descargar([FromBody] MovimientoBultoRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Descargar(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Jornada/Terminar { ClaveIdempotencia, FechaHora, Confirmar }
        /// <summary>
        /// NestoAPI#772: terminar la jornada. Vacía, termina; con bultos y sin Confirmar, la lista (sin guardar nada); con Confirmar,
        /// queda apuntada y avisa a Almacén, Dirección y al repartidor en la campana de Nesto.
        /// </summary>
        [HttpPost]
        [Route("Jornada/Terminar")]
        [ResponseType(typeof(ResultadoJornadaRepartoDTO))]
        public async Task<IHttpActionResult> TerminarJornada([FromBody] TerminarJornadaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.TerminarJornada(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // GET api/RepartoPropio/SinCargar?fecha=2026-10-29
        /// <summary>Ariadna#63: los envíos Tramitados de ese día con algún bulto sin cargar.</summary>
        [HttpGet]
        [Route("SinCargar")]
        [ResponseType(typeof(List<EnvioSinCargarDTO>))]
        public async Task<IHttpActionResult> GetSinCargar(DateTime? fecha = null)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.SinCargar(fecha));
        }

        // GET api/RepartoPropio/Bulto/RP123456-2
        // Incidencia 1793: 404 con Codigo BULTO_SE_RECOGE si es de una reposición que va a Algete (Ariadna llama entonces a POST Recoger)
        [HttpGet]
        [Route("Bulto/{codigo}")]
        [ResponseType(typeof(EnvioRepartoBultoDTO))]
        public async Task<IHttpActionResult> GetBulto(string codigo)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Bulto(codigo));
        }

        // PUT api/RepartoPropio/Orden { FechaHora, Envios: [251300, -12, 251301] }
        /// <summary>
        /// NestoAPI#759: el orden de las paradas del repartidor (posición 1..n). Último gana por FechaHora; se ignoran las que no
        /// están en reparto, las de otro repartidor y las repetidas. 400 sin Scripts/Issue759_ParadasReparto.sql.
        /// </summary>
        [HttpPut]
        [Route("Orden")]
        [ResponseType(typeof(ResultadoOrdenRepartoDTO))]
        public async Task<IHttpActionResult> PutOrden([FromBody] OrdenRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.GuardarOrden(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/OrdenSugerido { FechaHora, Fecha, Latitud, Longitud, DestinoLatitud, DestinoLongitud }
        /// <summary>
        /// NestoAPI#767 (Ariadna#68): reordena las paradas PENDIENTES del repartidor por el recorrido más corto desde su posición
        /// (Latitud/Longitud de la PDA; sin ellas, desde Algete) hasta Algete o el destino que mande (DestinoLatitud/DestinoLongitud), con OSRM o, si no responde en 5 s, con una
        /// heurística local. Lo guarda como PUT Orden (último gana; avisa «repartoCambiado» con Motivo «Orden»). 400 sin
        /// Scripts/Issue759_ParadasReparto.sql o con una posición no válida.
        /// </summary>
        [HttpPost]
        [Route("OrdenSugerido")]
        [ResponseType(typeof(OrdenSugeridoRepartoDTO))]
        public async Task<IHttpActionResult> PostOrdenSugerido([FromBody] PeticionOrdenSugeridoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.OrdenSugerido(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Estimacion { FechaHora, Fecha, Latitud, Longitud, DestinoLatitud, DestinoLongitud }
        /// <summary>
        /// NestoAPI#881: el fin previsto de la ruta con el orden VIGENTE de las paradas pendientes del repartidor (la misma petición que
        /// OrdenSugerido). No reordena ni guarda nada. Siempre da un dato (sin coordenadas o sin OSRM, aproximado). 400 con una posición o
        /// un destino no válidos.
        /// </summary>
        [HttpPost]
        [Route("Estimacion")]
        [ResponseType(typeof(EstimacionFinRutaDTO))]
        public async Task<IHttpActionResult> PostEstimacion([FromBody] PeticionOrdenSugeridoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Estimacion(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        // POST api/RepartoPropio/Envios/123456/Entregar (las de reposición, con su EnvioId negativo: Envios/-12/Entregar)
        [HttpPost]
        [Route("Envios/{envioId:int}/Entregar")]
        [ResponseType(typeof(EstadoEnvioRepartoDTO))]
        public async Task<IHttpActionResult> Entregar(int envioId, [FromBody] EntregaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Entregar(envioId, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Envios/123456/Incidencia
        [HttpPost]
        [Route("Envios/{envioId:int}/Incidencia")]
        [ResponseType(typeof(EstadoEnvioRepartoDTO))]
        public async Task<IHttpActionResult> Incidencia(int envioId, [FromBody] IncidenciaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.Incidencia(envioId, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Envios/123456/NoRecogida { ClaveIdempotencia, FechaHora?, Motivo, Latitud?, Longitud?, FechaHoraLlegada?, FechaHoraIr? }
        /// <summary>
        /// Punto 5 (Carlos 19/11/26): la parada de una NOTA DE RECOGIDA que no se ha podido recoger (motivo obligatorio, hasta 500). Sale del
        /// reparto del repartidor, sin bultos NR; aviso a quien pidió la recogida si viene de una solicitud. Carlos 20/11/26: con
        /// Scripts/RepartoRecogidasNoRecogidas.sql NO se cierra: queda Incidentada, fuera de todos los días, pendiente de que Almacén decida
        /// (Recogidas/NoRecogidas, Reprogramar o Anular) y con campana a Almacén (RecogidaNoRecogida); sin él, Cerrado a mano como antes. 200 { EnvioId, Estado: "NoRecogido" } (misma clave = misma respuesta); 400; 404; 409 (ya recogida,
        /// no en reparto, o RECOGIDA_YA_RECOGIDA si hay bultos NR en una furgoneta o está abonada).
        /// </summary>
        [HttpPost]
        [Route("Envios/{envioId:int}/NoRecogida")]
        [ResponseType(typeof(EstadoEnvioRepartoDTO))]
        public async Task<IHttpActionResult> NoRecogida(int envioId, [FromBody] NoRecogidaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.NoRecogida(envioId, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Envios/251511/DarPorEntregado { Motivo, FechaEntrega?, ClaveIdempotencia? }
        /// <summary>
        /// Sugerencia 1560 (02/12/26): la oficina da por ENTREGADO un envío del reparto propio que se entregó (o se recogió) sin cerrarlo en la
        /// parada y sigue saliendo en Retrasados y en el manifiesto. Almacén, Dirección e Informática (403 de usted a los demás); motivo
        /// obligatorio. Queda como una entrega del repartidor (prueba, historia, Estado 2) más una «Nota» en la historia con quién y por qué.
        /// 200 EstadoEnvioRepartoDTO; 400; 404; 409 (ya entregado, no en reparto, nota de cobro, CON_REEMBOLSO, RECOGIDA_PENDIENTE_DECIDIR,
        /// EN_FURGONETA con el cuerpo del candado).
        /// </summary>
        [HttpPost]
        [Route("Envios/{envioId:int}/DarPorEntregado")]
        [ResponseType(typeof(EstadoEnvioRepartoDTO))]
        public async Task<IHttpActionResult> DarPorEntregado(int envioId, [FromBody] DarPorEntregadoRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeDarPorEntregado(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = PermisosRepartoPropio.MENSAJE_SIN_PERMISO_DAR_POR_ENTREGADO });
            }
            return Responder(await servicio.DarPorEntregado(envioId, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // POST api/RepartoPropio/Recogidas/930553/Anular { Motivo }
        /// <summary>
        /// Punto 5 (Carlos 19/11/26): anular una nota de recogida YA en reparto que ya no hace falta (Almacén, Administración, Dirección e
        /// Informática; motivo obligatorio). La parada sale del reparto (Cerrado a mano, «Recogida anulada: motivo») con historia y rastro en
        /// Modificaciones (RecogidaAnulada); si viene de una solicitud, queda Anulada. 200 ResultadoAnularRecogidaDTO; 400; 403; 404 si no es una
        /// nota de recogida; 409 si no tiene parada en reparto, ya está hecha, o RECOGIDA_YA_RECOGIDA (bultos NR en una furgoneta o abonada).
        /// Caso 930553 (Carlos 26/11/26): también si la parada ya está Entregada (marcada «Recogido» por error), solo Almacén o Dirección (403 a
        /// los demás) y sin abono (409 RECOGIDA_ABONADA): «Recogida anulada (marcada por error): motivo» y sus bultos NR en furgoneta, Descargado.
        /// </summary>
        [HttpPost]
        [Route("Recogidas/{pedido:int}/Anular")]
        [ResponseType(typeof(ResultadoAnularRecogidaDTO))]
        public async Task<IHttpActionResult> AnularRecogida(int pedido, [FromBody] AnularRecogidaRepartoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.AnularRecogida(pedido, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen(),
                PermisosRepartoPropio.PuedeAnularRecogidaMarcada(User)));
        }

        // GET api/RepartoPropio/Recogidas/NoRecogidas
        /// <summary>
        /// Carlos 20/11/26: las recogidas que el repartidor no ha podido hacer («No se ha recogido») y esperan a que Almacén decida si vuelven
        /// al reparto (Reprogramar) o se cierran (Anular). [{ Pedido, CodigoDocumento, EnvioId, Cliente, Contacto, Nombre, Direccion, Poblacion,
        /// Motivo, Repartidor, FechaHora }]. 503 sin Scripts/RepartoRecogidasNoRecogidas.sql.
        /// </summary>
        [HttpGet]
        [Route("Recogidas/NoRecogidas")]
        [ResponseType(typeof(List<RecogidaNoRecogidaDTO>))]
        public async Task<IHttpActionResult> GetRecogidasNoRecogidas()
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.RecogidasNoRecogidas());
        }

        // POST api/RepartoPropio/Recogidas/930553/Reprogramar { Fecha? }
        /// <summary>
        /// Carlos 20/11/26: la MISMA nota y la misma parada vuelven al reparto el día pedido o, sin él, el siguiente día de reparto propio del
        /// cliente, sin repartidor (hay que leer el papel al cargar). 200 { Pedido, CodigoDocumento, EnvioId, FechaEntrega, Mensaje }; 400 con una
        /// fecha pasada; 409 si no está pendiente de decidir; 503 sin el script.
        /// </summary>
        [HttpPost]
        [Route("Recogidas/{pedido:int}/Reprogramar")]
        [ResponseType(typeof(ResultadoReprogramarRecogidaDTO))]
        public async Task<IHttpActionResult> ReprogramarRecogida(int pedido, [FromBody] ReprogramarRecogidaDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.ReprogramarRecogida(pedido, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"), Origen()));
        }

        // ---------------------------------------------------------------- sugerencia 1277: envíos internos entre sedes

        /// <summary>Sugerencia 1277: el servicio de los envíos internos (sustituible en los tests).</summary>
        internal ServicioEnviosInternos ServicioEnviosInternos { get; set; }

        private ServicioEnviosInternos EnviosInternos()
            => ServicioEnviosInternos ?? new ServicioEnviosInternos(new RepositorioEnviosInternosSql(db), new RepositorioFurgoneta(db),
                new Infraestructure.PreparacionAlmacen.ImpresoraEtiquetasWindows(),
                usuario => Infraestructure.PreparacionAlmacen.ServicioEtiquetasHueco.ImpresoraDelUsuario(new LectorParametrosUsuario(),
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, ImpresorasAgencia.Parametro(Constantes.Agencias.AGENCIA_REPARTO_PROPIO)));

        private IHttpActionResult ProhibidoEnviosInternos()
            => Content(HttpStatusCode.Forbidden, new { Message = ReglasEnviosInternos.MENSAJE_SIN_PERMISO });

        // POST api/RepartoPropio/EnviosInternos { Origen, Destino, Descripcion, Bultos, Impresora? }
        /// <summary>
        /// Sugerencia 1277: un envío interno entre sedes (no es stock: ni almacenes ni ExtractoProducto). Imprime una etiqueta por bulto
        /// (EI{id}-{n}) en la impresora pedida o la de agencia del usuario; si no se puede, se crea igual y EtiquetasImpresas = false.
        /// 201 { Id, Origen, Destino, Descripcion, Bultos, Estado, Codigos, EtiquetasImpresas }; 400; 403 (Almacén, Dirección, Informática);
        /// 503 sin Scripts/RepartoEnviosInternos.sql.
        /// </summary>
        [HttpPost]
        [Route("EnviosInternos")]
        [ResponseType(typeof(EnvioInternoCreadoDTO))]
        public async Task<IHttpActionResult> CrearEnvioInterno([FromBody] CrearEnvioInternoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeGestionarEnviosInternos(User))
            {
                return ProhibidoEnviosInternos();
            }
            ResultadoReparto<EnvioInternoCreadoDTO> resultado = await EnviosInternos().Crear(peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI"));
            return resultado.Tipo == TipoResultadoReparto.Ok ? Content(HttpStatusCode.Created, resultado.Contenido) : Responder(resultado);
        }

        // POST api/RepartoPropio/EnviosInternos/12/ImprimirEtiquetas { Impresora? }
        [HttpPost]
        [Route("EnviosInternos/{id:int}/ImprimirEtiquetas")]
        [ResponseType(typeof(EtiquetasEnvioInternoDTO))]
        public async Task<IHttpActionResult> ImprimirEtiquetasEnvioInterno(int id, [FromBody] ImprimirEtiquetasEnvioInternoDTO peticion)
        {
            if (!PermisosRepartoPropio.PuedeGestionarEnviosInternos(User))
            {
                return ProhibidoEnviosInternos();
            }
            return Responder(await EnviosInternos().ImprimirEtiquetas(id, peticion?.Impresora, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        // GET api/RepartoPropio/EnviosInternos?dias=7&soloVivos=true
        /// <summary>Sugerencia 1277: los envíos internos con su estado y, por bulto, dónde está. Grupos del reparto.</summary>
        [HttpGet]
        [Route("EnviosInternos")]
        [ResponseType(typeof(List<EnvioInternoDTO>))]
        public async Task<IHttpActionResult> GetEnviosInternos(int dias = 7, bool soloVivos = true)
        {
            if (!PermisosRepartoPropio.PuedeRepartir(User))
            {
                return Prohibido();
            }
            return Responder(await EnviosInternos().Lista(dias, soloVivos));
        }

        // DELETE api/RepartoPropio/EnviosInternos/12?motivo=
        /// <summary>Sugerencia 1277: anula un envío interno vivo. 409 EN_FURGONETA si algún bulto va en una furgoneta; 409 si ya está entregado.</summary>
        [HttpDelete]
        [Route("EnviosInternos/{id:int}")]
        [ResponseType(typeof(EnvioInternoDTO))]
        public async Task<IHttpActionResult> AnularEnvioInterno(int id, string motivo = null)
        {
            if (!PermisosRepartoPropio.PuedeGestionarEnviosInternos(User))
            {
                return ProhibidoEnviosInternos();
            }
            return Responder(await EnviosInternos().Anular(id, motivo, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        // GET api/RepartoPropio/Envios/123456/PruebaEntrega
        [HttpGet]
        [Route("Envios/{envioId:int}/PruebaEntrega")]
        [ResponseType(typeof(PruebaEntregaDTO))]
        public async Task<IHttpActionResult> GetPruebaEntrega(int envioId)
        {
            if (!PermisosRepartoPropio.PuedeVerDatosPersonales(User))
            {
                return Prohibido();
            }
            return Responder(await servicio.PruebaEntrega(envioId));
        }

        // GET api/RepartoPropio/Envios/123456/PruebaEntrega/Firma
        [HttpGet]
        [Route("Envios/{envioId:int}/PruebaEntrega/Firma")]
        public async Task<IHttpActionResult> GetFirma(int envioId)
        {
            if (!PermisosRepartoPropio.PuedeVerDatosPersonales(User))
            {
                return Prohibido();
            }
            ResultadoReparto<byte[]> resultado = await servicio.Firma(envioId);
            if (resultado.Tipo != TipoResultadoReparto.Ok)
            {
                return Responder(resultado);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(resultado.Contenido) };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            // Dato personal: que no se quede en ninguna caché.
            respuesta.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, Private = true };
            return ResponseMessage(respuesta);
        }

        // POST api/RepartoPropio/PruebasEntrega/MigrarFirmas?aplicar=false&maximo=100
        /// <summary>
        /// NestoAPI#770: sube al contenedor «firmas» las firmas que siguen en la columna Firma (en lotes de <paramref name="maximo"/>,
        /// hasta 500). Con aplicar=false solo cuenta y lista (Id, envío, fecha, bytes y la ruta que tendría): no escribe nada.
        /// Solo Dirección e Informática (no devuelve ninguna firma).
        /// </summary>
        [HttpPost]
        [Route("PruebasEntrega/MigrarFirmas")]
        [ResponseType(typeof(ResultadoMigracionFirmasDTO))]
        public async Task<IHttpActionResult> MigrarFirmas(bool aplicar = false, int maximo = 100)
        {
            if (!PermisosRepartoPropio.PuedeMigrarFirmas(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Dirección e Informática pueden migrar las firmas." });
            }
            return Responder(await servicio.MigrarFirmas(aplicar, maximo));
        }

        /// <summary>Carlos 20/11/26: las lecturas rechazadas (sustituible en los tests).</summary>
        internal IRepositorioLecturasRechazadas LecturasRechazadas { get; set; }

        // GET api/RepartoPropio/LecturasRechazadas?dias=2&usuario=
        /// <summary>
        /// Carlos 20/11/26: lo que Ariadna leyó y la API rechazó (4xx de GET Bulto, Cargar, Entregar, Incidencia, Recoger, Descargar y
        /// NoRecogida), lo más reciente primero, como mucho 500. Almacén, Dirección e Informática. 503 sin Scripts/RepartoLecturasRechazadas.sql.
        /// </summary>
        [HttpGet]
        [Route("LecturasRechazadas")]
        [ResponseType(typeof(List<LecturaRechazadaReparto>))]
        public async Task<IHttpActionResult> GetLecturasRechazadas(int dias = 2, string usuario = null)
        {
            if (!PermisosRepartoPropio.PuedeVerLecturasRechazadas(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Almacén, Dirección e Informática pueden ver las lecturas rechazadas del reparto." });
            }
            IRepositorioLecturasRechazadas repositorio = LecturasRechazadas ?? new RepositorioLecturasRechazadasSql(db);
            if (!repositorio.ScriptAplicado())
            {
                return Content(HttpStatusCode.ServiceUnavailable, new { Message = "Falta lanzar Scripts/RepartoLecturasRechazadas.sql. Avise a Informática." });
            }
            int d = Math.Max(1, Math.Min(dias, 60));
            return Ok(await repositorio.Leer(DateTime.Today.AddDays(1 - d), usuario, ReglaLecturasRechazadas.MAXIMO_FILAS));
        }

        private IHttpActionResult Responder<T>(ResultadoReparto<T> resultado)
        {
            switch (resultado.Tipo)
            {
                case TipoResultadoReparto.Ok:
                    return Ok(resultado.Contenido);
                case TipoResultadoReparto.SinContenido:
                    return StatusCode(HttpStatusCode.NoContent);
                case TipoResultadoReparto.NoEncontrado:
                    // Incidencia 1793: con código (BULTO_SE_RECOGE), también Codigo; sin él, el cuerpo de siempre
                    return resultado.Codigo == null
                        ? Content(HttpStatusCode.NotFound, new { Message = resultado.Mensaje })
                        : (IHttpActionResult)Content(HttpStatusCode.NotFound, new { Message = resultado.Mensaje, resultado.Codigo });
                case TipoResultadoReparto.Conflicto:
                    if (resultado.Codigo == CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA && resultado.Detalles is BultosEnFurgoneta furgoneta)
                    {
                        // El mismo cuerpo que el candado de los envíos (punto 1): { error, Message, Codigo, Repartidor, Desde }
                        return Content(HttpStatusCode.Conflict, CandadoFurgonetaEnvio.Cuerpo409(resultado.Mensaje, furgoneta));
                    }
                    if (resultado.Codigo != null)
                    {
                        // Ariadna#63: el formato de GlobalExceptionFilter ({ error: { code, message, details } }), y Message como siempre.
                        return Content(HttpStatusCode.Conflict, new
                        {
                            error = new { code = resultado.Codigo, message = resultado.Mensaje, details = resultado.Detalles },
                            Message = resultado.Mensaje,
                            Codigo = resultado.Codigo // REEMBOLSO_PARCIAL (19/11/26): también arriba, como lo lee Ariadna
                        });
                    }
                    return Content(HttpStatusCode.Conflict, new { Message = resultado.Mensaje });
                case TipoResultadoReparto.NoDisponible:
                    return Content(HttpStatusCode.ServiceUnavailable, new { Message = resultado.Mensaje });
                case TipoResultadoReparto.Prohibido:
                    return Content(HttpStatusCode.Forbidden, new { Message = resultado.Mensaje });
                default:
                    return Content(HttpStatusCode.BadRequest, new { Message = resultado.Mensaje });
            }
        }

        /// <summary>NestoAPI#759: la conexión de SignalR y el dispositivo de la PDA (para no avisarle de su propio cambio).</summary>
        private OrigenPeticionReparto Origen()
            => new OrigenPeticionReparto
            {
                Conexion = Cabecera(Infraestructure.Notificaciones.AvisosAlmacen.CABECERA_CONEXION),
                Dispositivo = Cabecera(Infraestructure.Notificaciones.AvisosAlmacen.CABECERA_DISPOSITIVO)
            };

        private string Cabecera(string nombre)
            => Request != null && Request.Headers.TryGetValues(nombre, out IEnumerable<string> valores)
                ? valores.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim()
                : null;

        private IHttpActionResult Prohibido()
            => Content(HttpStatusCode.Forbidden, new { Message = "Su usuario no tiene permiso para el reparto propio." });

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>NestoAPI#739: quién puede usar el reparto propio y quién ve la prueba de entrega (datos personales).</summary>
    public static class PermisosRepartoPropio
    {
        /// <summary>Los endpoints de reparto: lista, bulto, entregar, incidencia.</summary>
        public static readonly IReadOnlyList<string> GRUPOS_REPARTO = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.ADMINISTRACION,
            Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>
        /// La prueba de entrega (firma y DNI): Almacén (y Logística, que hoy está dentro de Almacén: si llega a tener grupo
        /// propio, se añade AQUÍ), Administración y Dirección. Sin Informática: son datos personales (decisión del 29/10/26).
        /// </summary>
        public static readonly IReadOnlyList<string> GRUPOS_DATOS_PERSONALES = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.DIRECCION
        };

        /// <summary>NestoAPI#770: la migración de las firmas al almacenamiento (mantenimiento; no ve ninguna firma).</summary>
        public static readonly IReadOnlyList<string> GRUPOS_MIGRAR_FIRMAS = new[]
        {
            Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
        };

        public static bool PuedeRepartir(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_REPARTO);

        public static bool PuedeMigrarFirmas(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_MIGRAR_FIRMAS);

        public static bool PuedeVerDatosPersonales(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_DATOS_PERSONALES);

        /// <summary>NestoAPI#772: la furgoneta de otro repartidor (o la de todos): Almacén y Dirección.</summary>
        public static readonly IReadOnlyList<string> GRUPOS_OTRAS_FURGONETAS = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION
        };

        public static bool PuedeVerOtrasFurgonetas(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_OTRAS_FURGONETAS);

        /// <summary>Carlos 20/11/26: las lecturas rechazadas del reparto: Almacén, Dirección e Informática.</summary>
        public static readonly IReadOnlyList<string> GRUPOS_LECTURAS_RECHAZADAS = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
        };

        public static bool PuedeVerLecturasRechazadas(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_LECTURAS_RECHAZADAS);

        /// <summary>Sugerencia 1277: dar de alta, imprimir y anular envíos internos: Almacén, Dirección e Informática.</summary>
        public static bool PuedeGestionarEnviosInternos(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_LECTURAS_RECHAZADAS);

        /// <summary>Caso 930553 (Carlos 26/11/26): anular una recogida que ya figura como recogida (marcada por error): Almacén y Dirección.</summary>
        public static bool PuedeAnularRecogidaMarcada(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_OTRAS_FURGONETAS);

        /// <summary>NestoAPI#880 corte 2 (decisión 9): cerrar a mano un bulto pendiente de una entrega incompleta: Almacén, Dirección e Informática.</summary>
        public static bool PuedeCerrarBultoPendiente(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_LECTURAS_RECHAZADAS);

        /// <summary>Sugerencia 1560 (02/12/26): dar por entregado desde la oficina un envío del reparto propio: Almacén, Dirección e Informática.</summary>
        public static bool PuedeDarPorEntregado(System.Security.Principal.IPrincipal usuario) => EnAlguno(usuario, GRUPOS_LECTURAS_RECHAZADAS);

        public const string MENSAJE_SIN_PERMISO_DAR_POR_ENTREGADO =
            "Dar por entregado un envío del reparto propio desde la oficina solo lo pueden hacer Almacén, Dirección e Informática.";

        private static bool EnAlguno(System.Security.Principal.IPrincipal usuario, IEnumerable<string> grupos)
            => usuario != null && grupos.Any(g => usuario.IsInRoleSinDominio(g));
    }
}
