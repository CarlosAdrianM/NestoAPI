using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    public interface IServicioPreparacionAlmacen
    {
        /// <summary>Hay almacenamiento para las fotos de los bultos (cadena de conexión puesta).</summary>
        bool FotosConfiguradas { get; }
        Task<PickingAlmacenDTO> LeerPicking(string empresa, int picking);
        Task<List<PickingEnCursoDTO>> LeerPickingsEnCurso(string empresa, string almacen);
        /// <summary>Cómo va el picking por ola. Null si el picking no tiene líneas.</summary>
        Task<EstadoPickingDTO> LeerEstadoPicking(string empresa, int picking);
        /// <summary>NestoAPI#574: lo que hay por recoger en un almacén, sea un picking o una reposición.</summary>
        Task<List<RecogidaPendienteDTO>> LeerRecogidasPendientes(string empresa, string almacen);
        /// <summary>El recorrido de una recogida con cómo va. Null si no existe (o es de un tipo que todavía no se ofrece).</summary>
        Task<RecogidaAlmacenDTO> LeerRecogida(string empresa, string tipo, int numero);
        /// <summary>NestoAPI#556: da por terminada una salida (picking o reposición) si no queda nada sin resolver.</summary>
        Task<ResultadoTerminarSalida> TerminarRecogida(string empresa, string tipo, int numero, System.Security.Principal.IPrincipal usuario, bool ensayo = false);
        /// <summary>Ariadna#6: anula todo lo que un mozo ha leído en una salida (solo Admin o Dirección, y sin terminar).</summary>
        Task<ResultadoAnularLecturas> AnularLecturasRecogida(string empresa, string tipo, int numero, string usuarioLecturas, System.Security.Principal.IPrincipal usuario);
        /// <summary>NestoAPI#646 / Ariadna#41: quita una falta o lo cogido de una parada, solo si sigue como la vio la app.</summary>
        Task<ResultadoCorreccionLectura> CorregirLectura(string empresa, CorregirEscaneoDTO correccion, System.Security.Principal.IPrincipal usuario);
        Task<PackingAlmacenDTO> LeerPacking(string empresa, int picking);
        /// <summary>Ariadna: los pickings del almacén con alguna entrega sin empaquetar (ver <see cref="PackingPendienteDTO"/>).</summary>
        Task<List<PackingPendienteDTO>> LeerPackingsPendientes(string empresa, string almacen);
        /// <summary>El packing de un solo pedido, con su picking en curso. Null si el pedido no tiene picking.</summary>
        Task<PackingAlmacenDTO> LeerPackingDePedido(string empresa, int pedido);
        Task<ResultadoEscaneosAlmacenDTO> GuardarEscaneos(string empresa, IEnumerable<EscaneoAlmacenDTO> escaneos, string usuario);
        Task<BultoAlmacenDTO> GuardarFotoBulto(FotoBultoAlmacen foto, string usuario);
        /// <summary>
        /// NestoAPI#771: cierra una caja SIN foto (las fotos del packing ya no van ligadas a los bultos). Mismas reglas que
        /// <see cref="GuardarFotoBulto"/> (renumerado entre PDA, otros pedidos de la caja, idempotente por IdCliente).
        /// </summary>
        Task<BultoAlmacenDTO> CerrarBultoSinFoto(FotoBultoAlmacen bulto, string usuario);
        /// <summary>NestoAPI#771: una foto libre del packing (sin bulto). Idempotente por IdCliente. <c>Bulto</c> no se mira.</summary>
        Task<FotoPackingAlmacenDTO> GuardarFotoPacking(FotoBultoAlmacen foto, string usuario);
        /// <summary>NestoAPI#771: las fotos libres del packing del pedido (de todos sus pickings).</summary>
        Task<List<FotoPackingAlmacenDTO>> LeerFotosPacking(string empresa, int pedido);
        /// <summary>NestoAPI#771: enlace temporal a una foto del packing. Null si no existe.</summary>
        Task<Uri> EnlaceFotoPacking(int idFoto);
        Task<List<BultoAlmacenDTO>> LeerBultos(string empresa, int pedido);
        /// <summary>Enlace temporal a la foto de un bulto. Null si el bulto no existe o no tiene foto.</summary>
        Task<Uri> EnlaceFotoBulto(int idBulto);
        /// <summary>
        /// Lo mismo, pero para quien llega con el enlace público (sin usuario). Null si el enlace no
        /// es bueno, el bulto no existe o no tiene foto: desde fuera no se distingue un caso de otro.
        /// </summary>
        Task<Uri> EnlaceFotoBultoPublico(string token);
        /// <summary>Lo pedido frente a lo metido en las cajas, y los bultos con su foto. Null si el pedido no tiene picking.</summary>
        Task<EstadoPreparacionPedidoDTO> LeerEstadoPedido(string empresa, int pedido, int? picking);
    }

    /// <summary>La foto de un bulto tal como llega del móvil.</summary>
    public class FotoBultoAlmacen
    {
        public Guid IdCliente { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>
        /// Otros pedidos del mismo cliente que van en la misma caja (dos pedidos para tener dos
        /// facturas, pero un solo bulto). La foto se sube una vez y cada pedido tiene su fila.
        /// </summary>
        public List<int> OtrosPedidos { get; set; }
        public int Picking { get; set; }
        public int Bulto { get; set; }
        public byte[] Imagen { get; set; }
        public DateTime? FechaFoto { get; set; }
        public string Dispositivo { get; set; }
    }

    /// <summary>
    /// NestoAPI#556: las reglas de la preparación de pedidos con Ariadna, la app de almacén. No toca
    /// nada de lo que hay en uso: lee el picking que ya saca Nesto y guarda la evidencia (escaneos y
    /// fotos de bultos) en sus dos tablas.
    /// </summary>
    public class ServicioPreparacionAlmacen : IServicioPreparacionAlmacen, IDisposable
    {
        /// <summary>Una foto de bulto ronda los 300 KB. Esto es un tope contra subidas absurdas.</summary>
        public const int TAMANO_MAXIMO_FOTO = 5 * 1024 * 1024;
        /// <summary>Lo que dura el enlace para ver una foto (NestoAPI#556).</summary>
        public static readonly TimeSpan VIGENCIA_ENLACE_FOTO = TimeSpan.FromMinutes(15);
        /// <summary>Un lote de la cola del móvil. Más que esto es que algo va mal en la app.</summary>
        public const int MAXIMO_ESCANEOS_POR_LOTE = 500;

        private readonly IRepositorioPreparacionAlmacen repositorio;
        private readonly IAlmacenFotosBultos fotos;
        private readonly NVEntities dbPropio;
        private readonly string claveEnlacesFotos;
        /// <summary>NestoAPI#556: a quién se avisa de un producto que no aparece en la mesa de packing (null = a nadie).</summary>
        private readonly IAvisadorCompras avisadorCompras;
        private ServicioSalidas salidas;

        /// <summary>NestoAPI#556: recoger es una salida de mercancía; el núcleo y sus estrategias, espejo de la recepción.</summary>
        private ServicioSalidas Salidas => salidas ?? (salidas = new ServicioSalidas(new IOrigenSalida[]
        {
            new OrigenSalidaPicking(repositorio),
            new OrigenSalidaReposicion(repositorio)
        }, escriturasSalida, anulacionesLecturas, ordenRecorrido, correcciones: correccionesLecturas, avisadorFaltas: avisadorFaltasPicking));

        /// <summary>Novedades 1228: el aviso de las faltas del picking a quien pasó el pedido (y a Compras). Null: a nadie.</summary>
        private readonly IAvisadorFaltasPicking avisadorFaltasPicking;

        /// <summary>NestoAPI#646 / Ariadna#41: dónde se corrige una parada (en las pruebas del servicio, nada).</summary>
        private readonly IRepositorioCorrecciones correccionesLecturas;

        /// <summary>NestoAPI#641: las calles de cada almacén (una lectura por almacén y petición). Null: el orden de siempre.</summary>
        private readonly ILectorOrdenRecorrido ordenRecorrido;

        /// <summary>NestoAPI#914 (30/11/26): pone en fila las subidas de una misma recogida para ver lo leído de más. Null (pruebas): sin cerrojo.</summary>
        private readonly ICerrojoRecogidas cerrojoRecogidas;

        /// <summary>Dónde escribe la salida al terminar (en las pruebas del servicio, nada: no termina salidas).</summary>
        private readonly IRepositorioSalidas escriturasSalida;
        /// <summary>Ariadna#6: dónde se anula lo leído por un mozo (en las pruebas del servicio, nada).</summary>
        private readonly IRepositorioAnulacionLecturas anulacionesLecturas;

        public ServicioPreparacionAlmacen()
        {
            dbPropio = new NVEntities();
            repositorio = new RepositorioPreparacionAlmacen(dbPropio);
            escriturasSalida = new RepositorioSalidasSql(dbPropio);
            anulacionesLecturas = new RepositorioAnulacionLecturasSql(dbPropio);
            correccionesLecturas = new RepositorioCorreccionesSql(dbPropio);
            ordenRecorrido = new LectorOrdenRecorridoSql(dbPropio.Database);
            cerrojoRecogidas = new CerrojoRecogidasSql(dbPropio.Database);
            fotos = new AlmacenFotosBultosAzure();
            claveEnlacesFotos = System.Configuration.ConfigurationManager.AppSettings[EnlacePublicoFotoBulto.CLAVE_CONFIGURACION];
        }

        /// <summary>El que usa la API (inyección de dependencias): con el buzón de Compras para las faltas del packing.</summary>
        public ServicioPreparacionAlmacen(IAvisadorCompras avisadorCompras) : this()
        {
            this.avisadorCompras = avisadorCompras;
            avisadorFaltasPicking = new AvisadorFaltasPicking(avisadorCompras);
        }

        /// <summary>NestoAPI#641: con el lector de calles de la petición (el mismo para todos los servicios de almacén).</summary>
        public ServicioPreparacionAlmacen(IAvisadorCompras avisadorCompras, ILectorOrdenRecorrido ordenRecorrido) : this(avisadorCompras)
        {
            this.ordenRecorrido = ordenRecorrido ?? this.ordenRecorrido;
        }

        internal ServicioPreparacionAlmacen(IRepositorioPreparacionAlmacen repositorio, IAlmacenFotosBultos fotos, string claveEnlacesFotos = null,
            IAvisadorCompras avisadorCompras = null, ILectorOrdenRecorrido ordenRecorrido = null, ICerrojoRecogidas cerrojoRecogidas = null)
        {
            this.cerrojoRecogidas = cerrojoRecogidas;
            this.ordenRecorrido = ordenRecorrido;
            this.repositorio = repositorio;
            this.fotos = fotos;
            this.claveEnlacesFotos = claveEnlacesFotos;
            this.avisadorCompras = avisadorCompras;
        }

        /// <summary>Pone a cada bulto con foto su enlace público (si hay clave para firmarlo).</summary>
        private BultoAlmacenDTO ConEnlacePublico(BultoAlmacenDTO bulto)
        {
            if (bulto != null)
            {
                bulto.RutaFotoPublica = string.IsNullOrWhiteSpace(bulto.RutaBlob) || !fotos.Configurado
                    ? null
                    : EnlacePublicoFotoBulto.Ruta(claveEnlacesFotos, bulto.Id, bulto.IdCliente);
            }
            return bulto;
        }

        private List<BultoAlmacenDTO> ConEnlacePublico(List<BultoAlmacenDTO> bultos)
        {
            bultos?.ForEach(b => ConEnlacePublico(b));
            return bultos;
        }

        /// <summary>NestoAPI#771: lo mismo para una foto del packing (token «p{id}-…»).</summary>
        private FotoPackingAlmacenDTO ConEnlacePublico(FotoPackingAlmacenDTO foto)
        {
            if (foto != null)
            {
                foto.TieneFoto = true;
                foto.IdFoto = IdFotoDeLaRuta(foto.RutaBlob) ?? foto.IdCliente;
                foto.RutaFotoPublica = string.IsNullOrWhiteSpace(foto.RutaBlob) || !fotos.Configurado
                    ? null
                    : EnlacePublicoFotoBulto.RutaFotoPacking(claveEnlacesFotos, foto.Id, foto.IdCliente);
            }
            return foto;
        }

        private List<FotoPackingAlmacenDTO> ConEnlacePublico(List<FotoPackingAlmacenDTO> lista)
        {
            lista?.ForEach(f => ConEnlacePublico(f));
            return lista;
        }

        public bool FotosConfiguradas => fotos.Configurado;

        public async Task<PickingAlmacenDTO> LeerPicking(string empresa, int picking)
        {
            List<LineaPickingAlmacenDTO> lineas = await repositorio.LeerLineasPicking(empresa, picking).ConfigureAwait(false);
            // Ariadna#47: el almacén también dice de qué huecos leer los demás productos (lo completa el controlador)
            string almacen = lineas == null || lineas.Count == 0
                ? null
                : await repositorio.LeerAlmacenPicking(empresa, picking).ConfigureAwait(false);
            return new PickingAlmacenDTO
            {
                Empresa = empresa,
                Picking = picking,
                Almacen = almacen,
                Lineas = CasadorEscaneos.OrdenarRecorrido(lineas, await OrdenDelAlmacen(empresa, almacen).ConfigureAwait(false))
            };
        }

        /// <summary>NestoAPI#641: las calles del almacén del picking (sin almacén o sin lector, el orden de siempre).</summary>
        private async Task<OrdenRecorrido> OrdenDelAlmacen(string empresa, string almacen)
        {
            return ordenRecorrido == null || string.IsNullOrWhiteSpace(almacen)
                ? OrdenRecorrido.ComoHoy
                : await ordenRecorrido.DelAlmacen(empresa, almacen).ConfigureAwait(false);
        }

        public Task<List<PickingEnCursoDTO>> LeerPickingsEnCurso(string empresa, string almacen)
        {
            return repositorio.LeerPickingsEnCurso(empresa, almacen);
        }

        public async Task<EstadoPickingDTO> LeerEstadoPicking(string empresa, int picking)
        {
            List<LineaPickingAlmacenDTO> lineas = await repositorio.LeerLineasPicking(empresa, picking).ConfigureAwait(false);
            if (!lineas.Any())
            {
                return null;
            }
            List<LecturaPickingAlmacen> lecturas = await repositorio.LeerLecturasDelPicking(empresa, picking).ConfigureAwait(false);
            return MontarEstadoPicking(empresa, picking, lineas, lecturas);
        }

        public Task<List<RecogidaPendienteDTO>> LeerRecogidasPendientes(string empresa, string almacen)
        {
            return Salidas.LeerPendientes(empresa, almacen);
        }

        public async Task<RecogidaAlmacenDTO> LeerRecogida(string empresa, string tipo, int numero)
        {
            RecogidaAlmacenDTO recogida = await Salidas.LeerRecogida(empresa, tipo, numero).ConfigureAwait(false);
            if (recogida != null)
            {
                // Ariadna: al volver a abrirla no se vuelve a pedir Terminar (y Empaquetar va directo al packing)
                recogida.Cerrada = await repositorio.SalidaTerminada(empresa, recogida.Tipo, numero).ConfigureAwait(false);
            }
            return recogida;
        }

        public async Task<List<PackingPendienteDTO>> LeerPackingsPendientes(string empresa, string almacen)
        {
            List<PackingPendienteDTO> pendientes = MontarPackingsPendientes(await repositorio.LeerEntregasPorEmpaquetar(empresa, almacen).ConfigureAwait(false));
            List<ActividadPackingAlmacen> actividad = await LeerActividadSinFallar(empresa, pendientes.Select(p => p.Picking).ToList()).ConfigureAwait(false);
            foreach (PackingPendienteDTO pendiente in pendientes)
            {
                pendiente.Actividad = actividad.Where(a => a.Picking == pendiente.Picking).ToList();
            }
            return pendientes;
        }

        /// <summary>NestoAPI#646: cuánto dura «lo está empaquetando»: lo hecho en el packing en estos últimos minutos.</summary>
        public static readonly TimeSpan VENTANA_EMPAQUETANDO = TimeSpan.FromMinutes(5);

        /// <summary>NestoAPI#646: quién está empaquetando no puede tirar el packing: si no se puede leer, sin aviso.</summary>
        private async Task<List<ActividadPackingAlmacen>> LeerActividadSinFallar(string empresa, IReadOnlyCollection<int> pickings)
        {
            try
            {
                return await repositorio.LeerActividadPacking(empresa, pickings, (int)VENTANA_EMPAQUETANDO.TotalSeconds).ConfigureAwait(false)
                    ?? new List<ActividadPackingAlmacen>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return new List<ActividadPackingAlmacen>();
            }
        }

        /// <summary>NestoAPI#646: a cada entrega, sus bultos en este picking y lo hecho en su packing estos últimos minutos.</summary>
        private async Task CompletarBultosYActividad(string empresa, int picking, PackingAlmacenDTO packing)
        {
            if (packing?.Entregas == null || packing.Entregas.Count == 0)
            {
                return;
            }
            List<BultoAlmacenDTO> bultos = ConEnlacePublico(await repositorio.LeerBultosDelPicking(empresa, picking).ConfigureAwait(false))
                ?? new List<BultoAlmacenDTO>();
            List<FotoPackingAlmacenDTO> fotosPacking = ConEnlacePublico(await LeerFotosPackingDelPickingSinFallar(empresa, picking).ConfigureAwait(false));
            List<ActividadPackingAlmacen> actividad = await LeerActividadSinFallar(empresa, new[] { picking }).ConfigureAwait(false);
            RepartirBultosYActividad(packing, bultos, actividad, fotosPacking);
        }

        /// <summary>
        /// Ariadna#95 (envío 929911): a cada entrega, lo dado por falta en el picking que era suyo y los otros pickings de sus
        /// pedidos con líneas sin servir. Dos consultas por packing. Si fallan, el packing sale igual, sin avisos.
        /// </summary>
        private async Task CompletarAvisosDelPicking(string empresa, int picking, int? pedido, PackingAlmacenDTO packing)
        {
            if (packing?.Entregas == null || packing.Entregas.Count == 0)
            {
                return;
            }
            try
            {
                List<FaltaPickingAlmacen> faltas = await repositorio.LeerFaltasDelPicking(empresa, picking).ConfigureAwait(false);
                List<LineaFueraDelPicking> fuera = await repositorio.LeerLineasFueraDelPicking(empresa, picking, pedido).ConfigureAwait(false);
                RepartirAvisosDelPicking(packing, faltas, fuera);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1696: «Este comentario ya salió en la entrega del 25/11. Compruebe si ya se envió.» en los pedidos con comentario de
        /// picking que ya tuvieron una entrega anterior. Una consulta corta y solo si algún pedido tiene comentario. Nunca rompe el packing.
        /// </summary>
        private async Task CompletarAvisosComentario(int picking, PackingAlmacenDTO packing)
        {
            List<PedidoPackingAlmacenDTO> conComentario = ConComentario(packing);
            if (conComentario.Count == 0)
            {
                return;
            }
            try
            {
                Dictionary<int, DateTime?> entregas = await repositorio
                    .LeerUltimasEntregasAnteriores(picking, conComentario.Select(p => p.Pedido)).ConfigureAwait(false);
                RepartirAvisosComentario(packing, entregas);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Packing 1696] Picking {picking}: no se ha podido leer si los comentarios ya salieron en otra entrega; el packing sale sin ese aviso. {ex.Message}", ex));
            }
        }

        private static List<PedidoPackingAlmacenDTO> ConComentario(PackingAlmacenDTO packing)
            => (packing?.Entregas ?? new List<EntregaPackingAlmacenDTO>())
                .SelectMany(e => e.Pedidos ?? new List<PedidoPackingAlmacenDTO>())
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.ComentarioPicking))
                .ToList();

        /// <summary>Sugerencia 1696 (pura): a cada pedido con comentario, su aviso con LA regla <see cref="ReglaAvisoComentarioRepetido"/>.</summary>
        internal static void RepartirAvisosComentario(PackingAlmacenDTO packing, IReadOnlyDictionary<int, DateTime?> ultimasEntregas)
        {
            foreach (PedidoPackingAlmacenDTO pedido in ConComentario(packing))
            {
                pedido.AvisoComentario = ReglaAvisoComentarioRepetido.Texto(pedido.ComentarioPicking, pedido.Pedido, ultimasEntregas);
            }
        }

        /// <summary>
        /// Ariadna#95. Otros pickings: las líneas en Estado 1 de otro picking de los pedidos de la entrega, agrupadas por picking.
        /// Faltas: el picking por ola no guarda el pedido de la falta, así que una falta va a las entregas con una línea de ese
        /// producto fuera del picking (pendiente o en otro picking: así la deja la falta al terminar); si no hay ninguna (el
        /// picking aún no se ha terminado), a las entregas que lo llevan en este picking.
        /// </summary>
        internal static void RepartirAvisosDelPicking(PackingAlmacenDTO packing, IEnumerable<FaltaPickingAlmacen> faltas,
            IEnumerable<LineaFueraDelPicking> lineasFuera)
        {
            if (packing?.Entregas == null)
            {
                return;
            }
            List<LineaFueraDelPicking> fuera = (lineasFuera ?? Enumerable.Empty<LineaFueraDelPicking>()).Where(l => l != null).ToList();
            List<FaltaPickingAlmacen> netas = (faltas ?? Enumerable.Empty<FaltaPickingAlmacen>())
                .Where(f => f != null && f.Cantidad > 0 && !string.IsNullOrWhiteSpace(f.Producto)).ToList();

            foreach (EntregaPackingAlmacenDTO entrega in packing.Entregas)
            {
                var pedidos = new HashSet<int>(entrega.Pedidos.Select(p => p.Pedido));
                entrega.OtrosPickingsPendientes = fuera
                    .Where(l => l.Estado == Constantes.EstadosLineaVenta.EN_CURSO && l.Picking > 0 && l.Picking != packing.Picking && pedidos.Contains(l.Pedido))
                    .GroupBy(l => l.Picking)
                    .OrderBy(g => g.Key)
                    .Select(g => new OtroPickingPendienteDTO
                    {
                        Picking = g.Key,
                        Lineas = g.Select(l => new LineaOtroPickingDTO
                        {
                            Pedido = l.Pedido,
                            Producto = l.Producto?.Trim(),
                            Descripcion = l.Descripcion?.Trim(),
                            Cantidad = l.Cantidad
                        }).ToList()
                    }).ToList();
                entrega.FaltasDelPicking = new List<FaltaPickingPackingDTO>();
            }

            foreach (FaltaPickingAlmacen falta in netas)
            {
                string producto = falta.Producto.Trim();
                List<EntregaPackingAlmacenDTO> suyas = packing.Entregas
                    .Where(e => fuera.Any(l => MismoProducto(l.Producto, producto) && e.Pedidos.Any(p => p.Pedido == l.Pedido)))
                    .ToList();
                if (suyas.Count == 0)
                {
                    suyas = packing.Entregas
                        .Where(e => e.Pedidos.Any(p => p.Lineas.Any(l => !l.EsTexto && MismoProducto(l.Producto, producto))))
                        .ToList();
                }
                foreach (EntregaPackingAlmacenDTO entrega in suyas)
                {
                    entrega.FaltasDelPicking.Add(new FaltaPickingPackingDTO
                    {
                        Producto = producto,
                        Descripcion = falta.Descripcion?.Trim(),
                        Cantidad = falta.Cantidad,
                        Usuario = SinDominio(falta.Usuario),
                        Fecha = falta.Fecha
                    });
                }
            }
        }

        private static bool MismoProducto(string uno, string otro)
            => string.Equals(uno?.Trim(), otro?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>NestoAPI#771: las fotos del packing de un picking; si fallan (p. ej. sin el script), ninguna: el packing sale igual.</summary>
        private async Task<List<FotoPackingAlmacenDTO>> LeerFotosPackingDelPickingSinFallar(string empresa, int picking)
        {
            try
            {
                return await repositorio.LeerFotosPackingDelPicking(empresa, picking).ConfigureAwait(false) ?? new List<FotoPackingAlmacenDTO>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return new List<FotoPackingAlmacenDTO>();
            }
        }

        internal static void RepartirBultosYActividad(PackingAlmacenDTO packing, IEnumerable<BultoAlmacenDTO> bultos, IEnumerable<ActividadPackingAlmacen> actividad,
            IEnumerable<FotoPackingAlmacenDTO> fotosPacking = null)
        {
            List<BultoAlmacenDTO> todos = (bultos ?? Enumerable.Empty<BultoAlmacenDTO>()).Where(b => b.Picking == packing.Picking).ToList();
            List<FotoPackingAlmacenDTO> todasLasFotos = (fotosPacking ?? Enumerable.Empty<FotoPackingAlmacenDTO>()).Where(f => f != null && f.Picking == packing.Picking).ToList();
            List<ActividadPackingAlmacen> hecho = (actividad ?? Enumerable.Empty<ActividadPackingAlmacen>()).Where(a => a.Picking == packing.Picking).ToList();
            foreach (EntregaPackingAlmacenDTO entrega in packing.Entregas)
            {
                var pedidos = new HashSet<int>(entrega.Pedidos.Select(p => p.Pedido));
                entrega.Bultos = todos.Where(b => pedidos.Contains(b.Pedido)).OrderBy(b => b.Bulto).ThenBy(b => b.Pedido).ToList();
                entrega.Fotos = todasLasFotos.Where(f => pedidos.Contains(f.Pedido)).OrderBy(f => f.FechaRegistro).ThenBy(f => f.Id).ToList();
                entrega.Actividad = hecho.Where(a => pedidos.Contains(a.Pedido)).ToList();
            }
        }

        /// <summary>NestoAPI#646: quién (que no sea <paramref name="usuario"/>) está empaquetando cada entrega del packing.</summary>
        public static void PonerQuienEmpaqueta(PackingAlmacenDTO packing, string usuario, DateTime ahora)
        {
            foreach (EntregaPackingAlmacenDTO entrega in packing?.Entregas ?? new List<EntregaPackingAlmacenDTO>())
            {
                QuienEmpaqueta quien = CalcularQuienEmpaqueta(entrega.Actividad, usuario, ahora);
                entrega.EmpaquetandoPor = quien?.Usuario;
                entrega.UltimaActividad = quien?.UltimaActividad;
                entrega.MinutosDesdeActividad = quien?.Minutos;
                entrega.AvisoEmpaquetando = quien?.Aviso;
            }
        }

        /// <summary>NestoAPI#646: quién (que no sea <paramref name="usuario"/>) está empaquetando algo de cada picking de la lista.</summary>
        public static void PonerQuienEmpaqueta(IEnumerable<PackingPendienteDTO> pendientes, string usuario, DateTime ahora)
        {
            foreach (PackingPendienteDTO pendiente in pendientes ?? Enumerable.Empty<PackingPendienteDTO>())
            {
                QuienEmpaqueta quien = CalcularQuienEmpaqueta(pendiente.Actividad, usuario, ahora);
                pendiente.EmpaquetandoPor = quien?.Usuario;
                pendiente.UltimaActividad = quien?.UltimaActividad;
                pendiente.MinutosDesdeActividad = quien?.Minutos;
                pendiente.AvisoEmpaquetando = quien?.Aviso;
            }
        }

        /// <summary>NestoAPI#646: el otro usuario que ha hecho algo más recientemente, dentro de la ventana.</summary>
        public class QuienEmpaqueta
        {
            public string Usuario { get; set; }
            public DateTime UltimaActividad { get; set; }
            public int Minutos { get; set; }
            public string Aviso { get; set; }
        }

        /// <summary>
        /// NestoAPI#646 (decisiones 4 y 6 de Carlos, 20/10/26): sin cerrojo, solo un aviso. De lo hecho en el packing (lecturas
        /// PACK y fotos de bulto), lo último de OTRO usuario en los últimos <see cref="VENTANA_EMPAQUETANDO"/>. Lo del propio
        /// usuario (en cualquier PDA) no cuenta. Null si no hay nadie.
        /// </summary>
        public static QuienEmpaqueta CalcularQuienEmpaqueta(IEnumerable<ActividadPackingAlmacen> actividad, string usuario, DateTime ahora)
        {
            string yo = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            ActividadPackingAlmacen ultima = (actividad ?? Enumerable.Empty<ActividadPackingAlmacen>())
                .Where(a => !string.IsNullOrWhiteSpace(a.Usuario)
                    && !string.Equals(a.Usuario.Trim(), yo, StringComparison.OrdinalIgnoreCase)
                    && a.Segundos >= 0 && a.Segundos <= VENTANA_EMPAQUETANDO.TotalSeconds)
                .OrderBy(a => a.Segundos)
                .FirstOrDefault();
            if (ultima == null)
            {
                return null;
            }
            string nombre = SinDominio(ultima.Usuario);
            int minutos = ultima.Segundos / 60;
            return new QuienEmpaqueta
            {
                Usuario = nombre,
                UltimaActividad = ahora.AddSeconds(-ultima.Segundos),
                Minutos = minutos,
                Aviso = minutos == 0
                    ? $"Lo está empaquetando {nombre} (ahora mismo)."
                    : $"Lo está empaquetando {nombre} (hace {minutos} min)."
            };
        }

        /// <summary>
        /// Una entrega está empaquetada si tiene algún bulto y todos con foto (lo mismo que «TodosConFoto» en la pantalla
        /// de packing de Ariadna); un picking está pendiente si le queda alguna entrega sin empaquetar.
        /// </summary>
        /// <summary>
        /// NestoAPI#720 (Andre, 28/10/26): una entrega está hecha con sus bultos fotografiados (packing de Ariadna) O con todos sus
        /// pedidos etiquetados (EnviosAgencia en curso o más allá, desde Ariadna o desde Nesto). Hasta hoy solo contaba lo primero y,
        /// como en Algete etiquetan desde Nesto, el picking seguía en la lista hasta el albarán aunque estuviera todo empaquetado.
        /// </summary>
        /// <summary>
        /// NestoAPI#771 (Carlos, 31/10/26): las fotos ya no van ligadas a las cajas. Empaquetada = al menos una caja y al menos una
        /// foto (de una caja, como las de antes, o libre del packing), sin mirar cuántas cajas tienen foto.
        /// </summary>
        internal static bool EntregaEmpaquetada(EntregaPorEmpaquetar e)
            => (e.BultosConFoto + e.BultosSinFoto > 0 && e.BultosConFoto + e.FotosPacking > 0) || (e.Pedidos > 0 && e.PedidosConEtiqueta >= e.Pedidos);

        internal static List<PackingPendienteDTO> MontarPackingsPendientes(IEnumerable<EntregaPorEmpaquetar> entregas)
        {
            bool Empaquetada(EntregaPorEmpaquetar e) => EntregaEmpaquetada(e);
            return (entregas ?? Enumerable.Empty<EntregaPorEmpaquetar>())
                .GroupBy(e => e.Picking)
                .Where(g => g.Any(e => !Empaquetada(e)))
                .OrderByDescending(g => g.Key)
                .Select(g => new PackingPendienteDTO
                {
                    Picking = g.Key,
                    Entregas = g.Count(),
                    EntregasSinEmpaquetar = g.Count(e => !Empaquetada(e)),
                    Pedidos = g.Sum(e => e.Pedidos),
                    Unidades = g.Sum(e => e.Unidades),
                    Bultos = g.Sum(e => e.BultosConFoto + e.BultosSinFoto),
                    Nombre = g.First(e => !Empaquetada(e)).Nombre?.Trim(),
                    RecogidoEnAriadna = g.Any(e => e.Terminado)
                })
                .ToList();
        }

        public Task<ResultadoTerminarSalida> TerminarRecogida(string empresa, string tipo, int numero, System.Security.Principal.IPrincipal usuario, bool ensayo = false)
        {
            return Salidas.Terminar(empresa, tipo, numero, usuario, ensayo);
        }

        public Task<ResultadoAnularLecturas> AnularLecturasRecogida(string empresa, string tipo, int numero, string usuarioLecturas, System.Security.Principal.IPrincipal usuario)
        {
            return Salidas.AnularLecturas(empresa, tipo, numero, usuarioLecturas, usuario);
        }

        public Task<ResultadoCorreccionLectura> CorregirLectura(string empresa, CorregirEscaneoDTO correccion, System.Security.Principal.IPrincipal usuario)
        {
            return Salidas.CorregirLectura(empresa, correccion, usuario);
        }

        internal static RecogidaAlmacenDTO MontarRecogida(string empresa, string tipo, int numero, string destino,
            List<LineaPickingAlmacenDTO> recorrido, List<LecturaPickingAlmacen> lecturas)
        {
            EstadoPickingDTO estado = MontarEstadoPicking(empresa, numero, recorrido, lecturas);
            // Las paradas como siempre (sin nada resuelto) y lo resuelto, cada lectura a su parada si se sabe (NestoAPI#812)
            List<LineaRecogidaDTO> lineas = CasadorEscaneos.RepartirLoResuelto(recorrido, null);
            RepartirLoResuelto(lineas, lecturas);
            // NestoAPI#914 (30/11/26): lo leído de más ya no desaparece en silencio: se dice por producto (y en su última parada)
            List<DeMasRecogidaDTO> deMas = ReglaLecturaDeMas.DeMas(recorrido, lecturas);
            ReglaLecturaDeMas.Marcar(lineas, deMas);
            return new RecogidaAlmacenDTO
            {
                Empresa = empresa,
                Tipo = tipo,
                Numero = numero,
                Destino = destino,
                Lineas = lineas,
                SiguienteOrden = lineas.Where(l => l.Pendiente > 0).Select(l => (int?)l.Orden).FirstOrDefault(),
                Terminada = estado.Terminado,
                Completa = estado.Completo,
                UnidadesEnFalta = estado.Productos.Sum(p => p.Faltas),
                DeMas = deMas,
                // Novedades 1719/1720 (18/12/26): en una reposición, lo leído de productos que ya no están en ella (no viaja si no hay)
                FueraDeLaRecogida = LecturasFuera(tipo, numero, recorrido, lecturas)
            };
        }

        private static List<LecturaFueraRecogidaDTO> LecturasFuera(string tipo, int numero, List<LineaPickingAlmacenDTO> recorrido, List<LecturaPickingAlmacen> lecturas)
        {
            if (!ReglaLecturaFueraDeReposicion.Aplica(tipo))
            {
                return null;
            }
            List<LecturaFueraRecogidaDTO> fuera = ReglaLecturaFueraDeReposicion.Fuera(numero, recorrido, lecturas);
            return fuera.Count == 0 ? null : fuera;
        }

        /// <summary>
        /// NestoAPI#812 (picking 100001, sugerencia 1010 de Alfredo, 04/11/26): lo resuelto de cada parada (cogido y en falta)
        /// y quién lo ha resuelto (NestoAPI#640, varias PDA en la misma salida). Las lecturas dicen el producto y el usuario,
        /// no el hueco; pero Ariadna manda con cada una cuánto tenía la parada desde la que se leyó
        /// (<see cref="LecturaPickingAlmacen.TotalParada"/>, NestoAPI#713), y eso basta casi siempre para saber de qué parada
        /// del producto era. Primero va cada lectura a su parada (la primera del producto con esa cantidad y sitio), y lo que
        /// no tenga pista o no quepa, en el orden del recorrido como siempre (y las faltas, detrás de lo cogido).
        /// <para>Sin la pista, lo que Pedro cogía en la parada «sin hueco» (pendiente de ubicar, la última del producto) se
        /// apuntaba a la parada CON hueco, que se daba por hecha sin que nadie la hubiera tocado, y la parada sin hueco seguía
        /// pendiente para las dos PDA: Andre cogía otra vez lo que ya había cogido Pedro.</para>
        /// <para>Nunca pasa de lo que hay en cada parada: lo leído de más no se apunta a ninguna. Ariadna «La encontré»
        /// (Carlos 13/10/26): las faltas van detrás de lo cogido, así que con lo leído de más se quedan las faltas (se pueden
        /// deshacer). Al terminar manda el total por producto (<see cref="PlanificadorFaltasSalida.AgruparFaltas"/>), así que
        /// la parada elegida aquí no cambia lo que se quita.</para>
        /// </summary>
        internal static void RepartirLoResuelto(List<LineaRecogidaDTO> lineas, IEnumerable<LecturaPickingAlmacen> lecturas)
        {
            foreach (LineaRecogidaDTO linea in lineas)
            {
                linea.Resuelto = 0;
                linea.Faltas = 0;
                linea.Lectores = new List<LectorLineaRecogidaDTO>();
            }
            foreach (IGrouping<string, LecturaPickingAlmacen> producto in (lecturas ?? Enumerable.Empty<LecturaPickingAlmacen>())
                .Where(l => l != null)
                .GroupBy(l => l.Producto?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                List<LineaRecogidaDTO> paradas = lineas
                    .Where(l => string.Equals(l.Producto?.Trim() ?? string.Empty, producto.Key, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(l => l.Orden)
                    .ToList();
                if (paradas.Count > 0)
                {
                    RepartirProducto(paradas, producto.ToList());
                }
            }
        }

        /// <summary>Lo leído (o en falta) por un usuario de un producto, con la cantidad de la parada desde la que se leyó.</summary>
        private class TrozoLeido
        {
            public string Usuario;
            public int? Pista;
            public int Unidades;
        }

        private static void RepartirProducto(List<LineaRecogidaDTO> paradas, List<LecturaPickingAlmacen> lecturas)
        {
            List<TrozoLeido> leido = Trozos(lecturas, l => l.Unidades);
            List<TrozoLeido> faltas = Trozos(lecturas, l => l.Faltas);
            Dictionary<LineaRecogidaDTO, int> sitio = paradas.ToDictionary(p => p, p => Math.Max(0, p.Cantidad));
            Dictionary<LineaRecogidaDTO, Dictionary<string, LectorLineaRecogidaDTO>> porUsuario = paradas.ToDictionary(p => p,
                p => new Dictionary<string, LectorLineaRecogidaDTO>(StringComparer.OrdinalIgnoreCase));

            void Apuntar(LineaRecogidaDTO parada, TrozoLeido trozo, int unidades, bool esFalta)
            {
                sitio[parada] -= unidades;
                trozo.Unidades -= unidades;
                parada.Resuelto += unidades;
                string clave = trozo.Usuario ?? string.Empty;
                if (!porUsuario[parada].TryGetValue(clave, out LectorLineaRecogidaDTO lector))
                {
                    lector = new LectorLineaRecogidaDTO { Usuario = trozo.Usuario };
                    porUsuario[parada][clave] = lector;
                }
                if (esFalta)
                {
                    parada.Faltas += unidades;
                    lector.Faltas += unidades;
                }
                else
                {
                    lector.Leido += unidades;
                }
            }

            // 1. Cada lectura con pista, a la parada desde la que se leyó (las faltas antes: con lo leído de más, se quedan)
            foreach ((List<TrozoLeido> trozos, bool esFalta) in new[] { (faltas, true), (leido, false) })
            {
                foreach (TrozoLeido trozo in trozos.Where(t => t.Pista.HasValue))
                {
                    foreach (LineaRecogidaDTO parada in paradas.Where(p => p.Cantidad == trozo.Pista.Value))
                    {
                        int unidades = Math.Min(trozo.Unidades, sitio[parada]);
                        if (unidades > 0)
                        {
                            Apuntar(parada, trozo, unidades, esFalta);
                        }
                    }
                }
            }

            // 2. Lo demás, en el orden del recorrido: primero lo cogido y detrás las faltas, que tienen su sitio guardado
            int sitioQueda = sitio.Values.Sum();
            int faltasQuedan = Math.Min(faltas.Sum(t => t.Unidades), sitioQueda);
            int leidoQueda = Math.Min(leido.Sum(t => t.Unidades), sitioQueda - faltasQuedan);
            foreach ((List<TrozoLeido> trozos, bool esFalta, int tope) in new[] { (leido, false, leidoQueda), (faltas, true, faltasQuedan) })
            {
                int quedan = tope;
                foreach (TrozoLeido trozo in trozos)
                {
                    foreach (LineaRecogidaDTO parada in paradas)
                    {
                        int unidades = Math.Min(Math.Min(trozo.Unidades, sitio[parada]), quedan);
                        if (unidades > 0)
                        {
                            Apuntar(parada, trozo, unidades, esFalta);
                            quedan -= unidades;
                        }
                    }
                }
            }

            foreach (LineaRecogidaDTO parada in paradas)
            {
                parada.Lectores = porUsuario[parada].Values
                    .Where(l => l.Leido > 0 || l.Faltas > 0)
                    .OrderBy(l => l.Usuario ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        /// <summary>
        /// Lo leído (o en falta) de un producto por usuario (en orden) y, dentro de cada uno, por la parada desde la que se
        /// leyó (lo que tiene pista, primero). Un «deshacer» resta de lo suyo; lo de cada usuario y lo del producto nunca
        /// bajan de 0 (si el producto suma menos que sus usuarios, se recorta por el final).
        /// </summary>
        private static List<TrozoLeido> Trozos(List<LecturaPickingAlmacen> lecturas, Func<LecturaPickingAlmacen, int> cantidad)
        {
            var trozos = new List<TrozoLeido>();
            foreach (IGrouping<string, LecturaPickingAlmacen> usuario in lecturas
                .GroupBy(l => l.Usuario?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .OrderBy(u => u.Key, StringComparer.OrdinalIgnoreCase))
            {
                string nombre = usuario.Key.Length == 0 ? null : usuario.Key;
                int total = Math.Max(0, usuario.Sum(cantidad));
                List<TrozoLeido> delUsuario = usuario
                    .Where(l => l.TotalParada.HasValue && l.TotalParada.Value > 0)
                    .GroupBy(l => l.TotalParada.Value)
                    .Select(g => new TrozoLeido { Usuario = nombre, Pista = g.Key, Unidades = g.Sum(cantidad) })
                    .Where(t => t.Unidades > 0)
                    .ToList();
                Recortar(delUsuario, total);
                delUsuario.Add(new TrozoLeido { Usuario = nombre, Unidades = total - delUsuario.Sum(t => t.Unidades) });
                trozos.AddRange(delUsuario);
            }
            Recortar(trozos, Math.Max(0, lecturas.Sum(cantidad)));
            return trozos.Where(t => t.Unidades > 0).ToList();
        }

        /// <summary>Deja la suma de los trozos en <paramref name="tope"/> como mucho, quitando de los últimos.</summary>
        private static void Recortar(List<TrozoLeido> trozos, int tope)
        {
            int sobra = trozos.Sum(t => t.Unidades) - tope;
            for (int i = trozos.Count - 1; i >= 0 && sobra > 0; i--)
            {
                int quita = Math.Min(sobra, trozos[i].Unidades);
                trozos[i].Unidades -= quita;
                sobra -= quita;
            }
        }

        /// <summary>
        /// Un producto puede estar en varios huecos: aquí se mira por producto. «Terminado» es que
        /// no queda nada por resolver (cogido o dado por falta); «completo», que además no hay
        /// faltas ni nada de más. Así dos mozos pueden repartirse un picking o retomarlo.
        /// </summary>
        internal static EstadoPickingDTO MontarEstadoPicking(string empresa, int picking,
            IEnumerable<LineaPickingAlmacenDTO> lineas, IEnumerable<LecturaPickingAlmacen> lecturas)
        {
            List<LecturaPickingAlmacen> leido = (lecturas ?? Enumerable.Empty<LecturaPickingAlmacen>()).ToList();
            List<DiferenciaPreparacionDTO> diferencias = CasadorEscaneos.Casar(
                (lineas ?? Enumerable.Empty<LineaPickingAlmacenDTO>())
                    .Select(l => new CasadorEscaneos.Cantidad { Producto = l.Producto, Descripcion = l.Descripcion, Unidades = l.Cantidad }),
                leido.Select(l => new CasadorEscaneos.Cantidad { Producto = l.Producto, Unidades = l.Unidades }));

            Dictionary<string, int> faltas = leido
                .GroupBy(l => l.Producto?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Faltas), StringComparer.OrdinalIgnoreCase);
            foreach (DiferenciaPreparacionDTO diferencia in diferencias)
            {
                diferencia.Faltas = faltas.TryGetValue(diferencia.Producto, out int unidades) ? unidades : 0;
            }

            return new EstadoPickingDTO
            {
                Empresa = empresa,
                Picking = picking,
                Productos = diferencias,
                Terminado = diferencias.Any() && diferencias.All(d => !d.Ajeno && d.Leido + d.Faltas >= d.Esperado),
                Completo = CasadorEscaneos.EstaCompleto(diferencias) && diferencias.All(d => d.Faltas == 0)
            };
        }

        public async Task<PackingAlmacenDTO> LeerPacking(string empresa, int picking)
        {
            List<FilaPackingAlmacen> filas = await repositorio.LeerLineasPacking(empresa, picking, null).ConfigureAwait(false);
            List<LecturaPackingAlmacen> lecturas = await repositorio.LeerLecturasPacking(empresa, picking, null).ConfigureAwait(false);
            PackingAlmacenDTO packing = MontarPacking(empresa, picking, filas, lecturas);
            await CompletarBultosYActividad(empresa, picking, packing).ConfigureAwait(false);
            await CompletarAvisosDelPicking(empresa, picking, null, packing).ConfigureAwait(false);
            await CompletarAvisosComentario(picking, packing).ConfigureAwait(false);
            await GuardiaRetencionPorFalta.MarcarPacking(packing).ConfigureAwait(false);
            return packing;
        }

        public async Task<PackingAlmacenDTO> LeerPackingDePedido(string empresa, int pedido)
        {
            int? picking = await repositorio.PickingEnCursoDelPedido(empresa, pedido).ConfigureAwait(false);
            if (!picking.HasValue)
            {
                return null;
            }
            List<FilaPackingAlmacen> filas = await repositorio.LeerLineasPacking(empresa, picking.Value, pedido).ConfigureAwait(false);
            List<LecturaPackingAlmacen> lecturas = await repositorio.LeerLecturasPacking(empresa, picking.Value, pedido).ConfigureAwait(false);
            PackingAlmacenDTO packing = MontarPacking(empresa, picking.Value, filas, lecturas);
            await CompletarBultosYActividad(empresa, picking.Value, packing).ConfigureAwait(false);
            await CompletarAvisosDelPicking(empresa, picking.Value, pedido, packing).ConfigureAwait(false);
            await CompletarAvisosComentario(picking.Value, packing).ConfigureAwait(false);
            await GuardiaRetencionPorFalta.MarcarPacking(packing).ConfigureAwait(false);
            return packing;
        }

        /// <summary>
        /// Agrupa las líneas como el packing list de hoy: por cliente y dirección de entrega, y dentro
        /// por pedido (NestoAPI#825: el pedido de un cliente de factura simplificada, solo; <see cref="PedidosQueVanSolos"/>). Un código es «duplicado» si lo comparten dos productos de la misma entrega. Cada línea lleva lo
        /// ya metido en la caja de su pedido y lo dado por falta (<paramref name="lecturas"/>, fase PACK).
        /// </summary>
        internal static PackingAlmacenDTO MontarPacking(string empresa, int picking, IEnumerable<FilaPackingAlmacen> filas,
            IEnumerable<LecturaPackingAlmacen> lecturas = null)
        {
            var packing = new PackingAlmacenDTO { Empresa = empresa, Picking = picking };

            // NestoAPI#825 (sugerencia 1056, Santiago; Carlos 05/11/26): el pedido de un cliente de factura simplificada (Amazon, tienda
            // online…) es un envío a otra persona: va solo, con sus cajas, aunque comparta cliente y contacto con otros del picking.
            foreach (var entrega in (filas ?? Enumerable.Empty<FilaPackingAlmacen>())
                .GroupBy(f => new { Cliente = f.Cliente?.Trim(), Contacto = f.Contacto?.Trim(), Solo = PedidosQueVanSolos.ClaveSolo(f.Cliente, f.Pedido) }))
            {
                FilaPackingAlmacen primera = entrega.First();
                HashSet<string> duplicados = CasadorEscaneos.CodigosDuplicados(
                    entrega.Select(f => new KeyValuePair<string, string>(f.Producto, f.CodigoBarras)));

                packing.Entregas.Add(new EntregaPackingAlmacenDTO
                {
                    Cliente = entrega.Key.Cliente,
                    Contacto = entrega.Key.Contacto,
                    Nombre = primera.Nombre?.Trim(),
                    Direccion = primera.Direccion?.Trim(),
                    CodigoPostal = primera.CodigoPostal?.Trim(),
                    Poblacion = primera.Poblacion?.Trim(),
                    Ruta = primera.Ruta?.Trim(),
                    Pedidos = entrega.GroupBy(f => f.Pedido).OrderBy(g => g.Key).Select(g => new PedidoPackingAlmacenDTO
                    {
                        Pedido = g.Key,
                        ComentarioPicking = string.IsNullOrWhiteSpace(g.First().ComentarioPicking) ? null : g.First().ComentarioPicking.Trim(),
                        Lineas = g.OrderBy(f => f.LineaPedido).Select(f =>
                        {
                            if (f.EsTexto)
                            {
                                // NestoAPI#765: nota de entrega de solo texto; no se escanea, cuenta como metida
                                return new LineaPackingAlmacenDTO
                                {
                                    LineaPedido = f.LineaPedido,
                                    Producto = string.Empty,
                                    Descripcion = f.Descripcion?.Trim(),
                                    Cantidad = f.Cantidad,
                                    Metidas = f.Cantidad,
                                    EsTexto = true
                                };
                            }
                            string codigo = Productos.ValidadorGtin.SoloSiValido(f.CodigoBarras); // NestoAPI#674: no GTIN = sin código
                            return new LineaPackingAlmacenDTO
                            {
                                LineaPedido = f.LineaPedido,
                                Producto = f.Producto?.Trim(),
                                Descripcion = f.Descripcion?.Trim(),
                                CodigoBarras = codigo,
                                SinCodigo = codigo == null,
                                SinCodigoAdmitido = MuestrasSinCodigo.Admitido(codigo == null, f.SubGrupo), // NestoAPI#797
                                PideCantidad = MuestrasSinCodigo.PideCantidad(f.SubGrupo), // NestoAPI#884
                                CodigoDuplicado = codigo != null && duplicados.Contains(codigo),
                                Cantidad = f.Cantidad
                            };
                        }).ToList()
                    }).ToList()
                });
            }
            RepartirLecturasPacking(packing, lecturas);
            return packing;
        }

        /// <summary>
        /// Lo leído va por pedido y producto: si el pedido lleva el producto en varias líneas, se llena cada una por
        /// orden hasta su cantidad y lo que sobre va a la última (así se ve que hay de más).
        /// </summary>
        private static void RepartirLecturasPacking(PackingAlmacenDTO packing, IEnumerable<LecturaPackingAlmacen> lecturas)
        {
            Dictionary<(int, string), LecturaPackingAlmacen> porPedidoYProducto = (lecturas ?? Enumerable.Empty<LecturaPackingAlmacen>())
                .GroupBy(l => (l.Pedido, l.Producto?.Trim().ToUpperInvariant() ?? string.Empty))
                .ToDictionary(g => g.Key, g => new LecturaPackingAlmacen
                {
                    Pedido = g.Key.Item1,
                    Producto = g.Key.Item2,
                    Metidas = g.Sum(l => l.Metidas),
                    Faltas = g.Sum(l => l.Faltas)
                });

            foreach (PedidoPackingAlmacenDTO pedido in packing.Entregas.SelectMany(e => e.Pedidos))
            {
                foreach (var lineasDelProducto in pedido.Lineas.Where(l => !l.EsTexto).GroupBy(l => l.Producto?.Trim().ToUpperInvariant() ?? string.Empty))
                {
                    if (!porPedidoYProducto.TryGetValue((pedido.Pedido, lineasDelProducto.Key), out LecturaPackingAlmacen lectura))
                    {
                        continue;
                    }
                    List<LineaPackingAlmacenDTO> lineas = lineasDelProducto.ToList();
                    int metidas = Math.Max(0, lectura.Metidas);
                    int faltas = Math.Max(0, lectura.Faltas);
                    for (int i = 0; i < lineas.Count; i++)
                    {
                        bool ultima = i == lineas.Count - 1;
                        int cabenMetidas = ultima ? metidas : Math.Min(metidas, Math.Max(0, lineas[i].Cantidad));
                        lineas[i].Metidas = cabenMetidas;
                        metidas -= cabenMetidas;
                        int cabenFaltas = ultima ? faltas : Math.Min(faltas, Math.Max(0, lineas[i].Cantidad - lineas[i].Metidas));
                        lineas[i].Faltas = cabenFaltas;
                        faltas -= cabenFaltas;
                    }
                }
            }
        }

        public async Task<ResultadoEscaneosAlmacenDTO> GuardarEscaneos(string empresa, IEnumerable<EscaneoAlmacenDTO> escaneos, string usuario)
        {
            List<EscaneoAlmacenDTO> lote = (escaneos ?? Enumerable.Empty<EscaneoAlmacenDTO>()).ToList();
            if (lote.Count > MAXIMO_ESCANEOS_POR_LOTE)
            {
                throw new NestoBusinessException(
                    $"No se pueden mandar más de {MAXIMO_ESCANEOS_POR_LOTE} escaneos de una vez (han llegado {lote.Count}).");
            }

            var resultado = new ResultadoEscaneosAlmacenDTO();
            var vistos = new HashSet<Guid>();
            var validos = new List<EscaneoAlmacenDTO>();
            foreach (EscaneoAlmacenDTO escaneo in lote)
            {
                // Uno malo no tira el lote: el móvil vacía su cola y reintenta solo los rechazados
                string motivo = CasadorEscaneos.MotivoDeRechazo(escaneo);
                if (motivo != null)
                {
                    resultado.Rechazados.Add(new EscaneoRechazadoDTO { IdCliente = escaneo?.IdCliente ?? Guid.Empty, Motivo = motivo });
                    continue;
                }
                if (!vistos.Add(escaneo.IdCliente))
                {
                    resultado.Repetidos++;
                    continue;
                }
                validos.Add(escaneo);
            }

            // NestoAPI#914 (30/11/26): las lecturas del recorrido de cada recogida en la que alguna puede pasarse se guardan juntas, bajo el
            // cerrojo de la recogida, mirando lo que ya había: lo leído de más se guarda IGUAL (es la evidencia) y se devuelve en Excesos.
            var enRecogida = new HashSet<Guid>();
            foreach (var recogida in validos.Where(ReglaLecturaDeMas.EsDelRecorrido)
                .GroupBy(e => (Tipo: CasadorEscaneos.TipoOrigenDe(e), Numero: CasadorEscaneos.NumeroOrigenDe(e)))
                .Where(g => g.Any(ReglaLecturaDeMas.PuedeExceder)))
            {
                List<EscaneoAlmacenDTO> suyos = recogida.ToList();
                suyos.ForEach(e => enRecogida.Add(e.IdCliente));
                await GuardarMirandoLoDeMas(empresa, recogida.Key.Tipo, recogida.Key.Numero, suyos, usuario, resultado).ConfigureAwait(false);
            }

            foreach (EscaneoAlmacenDTO escaneo in validos.Where(e => !enRecogida.Contains(e.IdCliente)))
            {
                await GuardarUno(empresa, escaneo, usuario, resultado).ConfigureAwait(false);
            }
            return resultado;
        }

        private async Task GuardarUno(string empresa, EscaneoAlmacenDTO escaneo, string usuario, ResultadoEscaneosAlmacenDTO resultado)
        {
            if (await repositorio.InsertarEscaneo(empresa, escaneo, UsuarioAuditoriaHelper.ParaAuditoria(usuario)).ConfigureAwait(false))
            {
                resultado.Guardados++;
                if (EsFaltaDePacking(escaneo))
                {
                    await AvisarFaltaDePacking(empresa, escaneo, UsuarioAuditoriaHelper.ParaAuditoria(usuario)).ConfigureAwait(false);
                }
            }
            else
            {
                resultado.Repetidos++;
            }
        }

        /// <summary>
        /// NestoAPI#914 (Carlos 30/11/26): guarda las lecturas del recorrido de UNA recogida con su cerrojo tomado: lee el recorrido (lo esperado,
        /// la misma fuente que <see cref="MontarRecogida"/>, y lo leído hasta ahora), inserta y calcula lo que pasa de lo esperado
        /// (<see cref="ReglaLecturaDeMas.Calcular"/>). Nunca rechaza nada: si no se puede mirar (sin cerrojo en 5 s, un fallo al leer), se guarda
        /// como siempre, sin Excesos, y queda en ELMAH. Un reenvío (mismo IdCliente) no se vuelve a insertar y no genera otro exceso.
        /// </summary>
        private async Task GuardarMirandoLoDeMas(string empresa, string tipo, int numero, List<EscaneoAlmacenDTO> escaneos, string usuario,
            ResultadoEscaneosAlmacenDTO resultado)
        {
            string paraAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            async Task<(List<EscaneoAlmacenDTO> Insertados, int Repetidos, List<ExcesoEscaneoDTO> Excesos)> Trabajo()
            {
                RecorridoSalida recorrido = await Salidas.LeerRecorridoSinOrden(empresa, tipo, numero).ConfigureAwait(false);
                var insertados = new List<EscaneoAlmacenDTO>();
                int repetidos = 0;
                foreach (EscaneoAlmacenDTO escaneo in escaneos)
                {
                    if (await repositorio.InsertarEscaneo(empresa, escaneo, paraAuditoria).ConfigureAwait(false))
                    {
                        insertados.Add(escaneo);
                    }
                    else
                    {
                        repetidos++;
                    }
                }
                List<ExcesoEscaneoDTO> excesos = recorrido == null
                    ? new List<ExcesoEscaneoDTO>()
                    : ReglaLecturaDeMas.Calcular(tipo, numero, recorrido.Lineas, recorrido.Lecturas, insertados, usuario);
                return (insertados, repetidos, excesos);
            }

            (List<EscaneoAlmacenDTO> Insertados, int Repetidos, List<ExcesoEscaneoDTO> Excesos) hecho;
            try
            {
                hecho = cerrojoRecogidas == null
                    ? await Trabajo().ConfigureAwait(false)
                    : await cerrojoRecogidas.EnCerrojo(empresa, tipo, numero, Trabajo).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Lo cogido ya está cogido: se guarda como siempre (lo hecho dentro del cerrojo se ha deshecho, y por IdCliente no se duplica)
                ElmahHelper.Log(new Exception($"[Lecturas de más #914] No se ha podido mirar lo leído de más en {tipo} {numero}; se guarda sin mirarlo: {ex.Message}", ex));
                foreach (EscaneoAlmacenDTO escaneo in escaneos)
                {
                    await GuardarUno(empresa, escaneo, usuario, resultado).ConfigureAwait(false);
                }
                return;
            }

            resultado.Guardados += hecho.Insertados.Count;
            resultado.Repetidos += hecho.Repetidos;
            if (hecho.Excesos.Count == 0)
            {
                return;
            }
            resultado.Excesos = resultado.Excesos ?? new List<ExcesoEscaneoDTO>();
            resultado.Excesos.AddRange(hecho.Excesos);
            foreach (ExcesoEscaneoDTO exceso in hecho.Excesos)
            {
                ApuntarLecturaDeMas(empresa, exceso, hecho.Insertados.FirstOrDefault(e => e.IdCliente == exceso.IdCliente), paraAuditoria);
            }
        }

        /// <summary>
        /// NestoAPI#914: la señal de calidad de cada lectura de más (informativa: no es culpa de uno solo, no cuenta en los indicadores oficiales
        /// del preparador). Usuario = quien subió tarde; Detalle con quién lo había cogido y la huella (retraso entre leer y subir).
        /// </summary>
        internal static void ApuntarLecturaDeMas(string empresa, ExcesoEscaneoDTO exceso, EscaneoAlmacenDTO escaneo, string usuario)
        {
            bool esReposicion = string.Equals(exceso.TipoOrigen, CasadorEscaneos.ORIGEN_REPOSICION, StringComparison.OrdinalIgnoreCase);
            Calidad.RegistroCalidad.Apuntar(Calidad.TiposEventoCalidad.LECTURA_DE_MAS, usuario, empresa,
                documento: $"{(esReposicion ? "Traspaso" : "Picking")} {exceso.NumeroOrigen}",
                detalle: new
                {
                    Tipo = exceso.TipoOrigen,
                    Numero = exceso.NumeroOrigen,
                    exceso.Producto,
                    exceso.Unidades,
                    exceso.Hueco,
                    exceso.LoHabiaCogido,
                    // Novedades 1719/1720: el producto ya no estaba en la reposición (dado por «No está» o quitado)
                    exceso.FueraDeLaRecogida,
                    exceso.IdCliente,
                    Dispositivo = escaneo?.Dispositivo,
                    FechaEscaneo = exceso.Cuando,
                    RetrasoSegundos = escaneo == null ? (int?)null : (int)Math.Max(0, Math.Round((DateTime.Now - escaneo.FechaEscaneo).TotalSeconds))
                });
        }

        private static bool EsFaltaDePacking(EscaneoAlmacenDTO escaneo)
        {
            return string.Equals(escaneo.Fase?.Trim(), CasadorEscaneos.FASE_PACKING, StringComparison.OrdinalIgnoreCase)
                && string.Equals(escaneo.Metodo?.Trim(), CasadorEscaneos.METODO_FALTA, StringComparison.OrdinalIgnoreCase)
                && escaneo.Pedido.HasValue;
        }

        /// <summary>
        /// NestoAPI#556 (Carlos): un producto que el picking dio por recogido y no aparece en la mesa de packing es raro y
        /// grave; el mozo lo busca (casi seguro está en la caja de otro cliente) y, si no aparece, decide Compras. Deshacer
        /// la falta (cantidad negativa) es que ha aparecido. El aviso nunca impide guardar el escaneo.
        /// </summary>
        private async Task AvisarFaltaDePacking(string empresa, EscaneoAlmacenDTO escaneo, string mozo)
        {
            if (avisadorCompras == null)
            {
                return;
            }
            try
            {
                int picking = CasadorEscaneos.NumeroOrigenDe(escaneo);
                int pedido = escaneo.Pedido.Value;
                string producto = escaneo.Producto.Trim();
                FilaPackingAlmacen linea = null;
                try
                {
                    linea = (await repositorio.LeerLineasPacking(empresa, picking, pedido).ConfigureAwait(false))?
                        .FirstOrDefault(l => string.Equals(l.Producto?.Trim(), producto, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    // Sin el nombre del cliente se avisa igual: con el pedido basta
                    ElmahHelper.Log(ex);
                }

                bool haAparecido = escaneo.Cantidad < 0;
                int unidades = Math.Abs(escaneo.Cantidad);
                string cliente = linea == null ? null : $"{linea.Nombre?.Trim()} ({linea.Cliente?.Trim()}/{linea.Contacto?.Trim()})";
                string descripcion = string.IsNullOrWhiteSpace(linea?.Descripcion) ? string.Empty : " " + linea.Descripcion.Trim();
                var avisos = new List<string>
                {
                    $"Picking {picking} · pedido {pedido}" + (cliente == null ? string.Empty : " · " + cliente),
                    $"Producto {producto}{descripcion}: {unidades} {(unidades == 1 ? "ud" : "uds")}",
                    haAparecido
                        ? $"Ha aparecido: {mozo} ha deshecho la falta en el packing. Ya no hace falta decidir nada sobre este producto."
                        : $"{mozo} lo ha buscado en la mesa de packing y no lo encuentra (lo más probable es que esté en la caja de otro cliente). Decidid cómo seguimos."
                };
                await avisadorCompras.Avisar(haAparecido ? "Packing: ha aparecido un producto" : "Packing: no aparece un producto",
                    avisos, AvisadorCompras.TIPO_PACKING_FALTA).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
            }
        }

        public Task<BultoAlmacenDTO> GuardarFotoBulto(FotoBultoAlmacen foto, string usuario) => GuardarBulto(foto, usuario, conFoto: true);

        public Task<BultoAlmacenDTO> CerrarBultoSinFoto(FotoBultoAlmacen bulto, string usuario) => GuardarBulto(bulto, usuario, conFoto: false);

        /// <summary>NestoAPI#771: cerrar una caja, con su foto (como siempre) o sin ella (las fotos del packing van aparte).</summary>
        private async Task<BultoAlmacenDTO> GuardarBulto(FotoBultoAlmacen foto, string usuario, bool conFoto)
        {
            string motivo = conFoto ? MotivoDeRechazoDeLaFoto(foto) : MotivoDeRechazoDelBulto(foto);
            if (motivo != null)
            {
                throw new NestoBusinessException(motivo);
            }

            List<int> otrosPedidos = (foto.OtrosPedidos ?? new List<int>())
                .Where(p => p > 0 && p != foto.Pedido).Distinct().ToList();
            string hash = conFoto ? HashSha256(foto.Imagen) : null;
            int tamano = conFoto ? foto.Imagen.Length : 0;
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);

            // Reenvío de la cola del móvil: la foto ya está guardada, no se sube otra vez
            BultoAlmacenDTO principal = await repositorio.LeerBultoPorIdCliente(foto.IdCliente).ConfigureAwait(false);
            if (principal == null)
            {
                // Todos los pedidos de la caja se comprueban ANTES de subir nada
                foreach (int pedido in new[] { foto.Pedido }.Concat(otrosPedidos))
                {
                    // NestoAPI#858 punto 4: «todo junto» retenido por falta: no se empaqueta (la Ariadna de antes no lo sabe pintar)
                    string retenido = await GuardiaRetencionPorFalta.Motivo(foto.Empresa, pedido).ConfigureAwait(false);
                    if (retenido != null)
                    {
                        throw new NestoBusinessException(retenido) { StatusCode = System.Net.HttpStatusCode.Conflict };
                    }
                    if (!await repositorio.ExistePedidoEnPicking(foto.Empresa, pedido, foto.Picking).ConfigureAwait(false))
                    {
                        throw new NestoBusinessException($"El pedido {pedido} no está en el picking {foto.Picking}.");
                    }
                }
                if (conFoto && !fotos.Configurado)
                {
                    throw new NestoBusinessException("El almacenamiento de las fotos de los bultos no está configurado.")
                    {
                        StatusCode = System.Net.HttpStatusCode.ServiceUnavailable
                    };
                }

                DateTime fechaFoto = foto.FechaFoto ?? DateTime.Now;
                // NestoAPI#646: el nombre es el de esta subida (su IdCliente), no el número de bulto: dos PDA nunca se pisan la
                // foto aunque pidan el mismo número, y un reenvío de la cola reutiliza el mismo blob
                string ruta = conFoto ? RutaDeLaFoto(foto.Empresa, foto.Pedido, foto.Picking, foto.IdCliente) : null;

                // Primero la foto y después la fila (fuera de la transacción): una fila sin foto diría que hay evidencia que no existe
                if (conFoto)
                {
                    await fotos.Subir(ruta, foto.Imagen, "image/jpeg").ConfigureAwait(false);
                }

                // NestoAPI#646: si otra PDA ya ha cerrado ese número en la entrega, el siguiente libre (no se pisa su foto)
                var bulto = new BultoAlmacenDTO
                {
                    IdCliente = foto.IdCliente,
                    Empresa = foto.Empresa,
                    Pedido = foto.Pedido,
                    Picking = foto.Picking,
                    Bulto = foto.Bulto,
                    RutaBlob = ruta,
                    Usuario = usuarioAuditoria,
                    FechaFoto = fechaFoto
                };
                principal = await GuardarBultoReintentandoAsync(bulto, hash, tamano, foto.Dispositivo).ConfigureAwait(false);
            }
            ExplicarRenumerado(principal, foto.Bulto);
            // Los otros pedidos de la caja van con el número que se ha quedado la caja, no con el que mandó la app
            int numeroDeLaCaja = principal?.Bulto > 0 ? principal.Bulto : foto.Bulto;

            // Los demás pedidos de la caja: la misma foto, cada uno con su fila. También en un reenvío,
            // por si la primera vez se quedó a medias.
            foreach (int pedido in otrosPedidos)
            {
                Guid idDerivado = IdParaOtroPedido(foto.IdCliente, pedido);
                if (await repositorio.LeerBultoPorIdCliente(idDerivado).ConfigureAwait(false) != null)
                {
                    continue;
                }
                _ = await repositorio.GuardarBulto(new BultoAlmacenDTO
                {
                    IdCliente = idDerivado,
                    Empresa = foto.Empresa,
                    Pedido = pedido,
                    Picking = foto.Picking,
                    Bulto = numeroDeLaCaja,
                    RutaBlob = principal?.RutaBlob,
                    Usuario = usuarioAuditoria,
                    FechaFoto = principal?.FechaFoto
                }, hash, tamano, foto.Dispositivo).ConfigureAwait(false);
            }

            return ConEnlacePublico(principal);
        }

        /// <summary>NestoAPI#646: lo que se espera antes de reintentar tras un interbloqueo (más algo al azar). En las pruebas, 0.</summary>
        internal int RetrasoReintentoBultoMs { get; set; } = 150;

        public const string MENSAJE_BULTO_INTERBLOQUEADO = "Ahora mismo hay mucho movimiento guardando bultos de esta entrega y no se ha " +
            "podido guardar el bulto (la foto ya está subida). Pulse Reintentar: no se duplica nada.";

        /// <summary>
        /// NestoAPI#646: guardar la fila del bulto, con hasta 3 intentos si SQL Server la elige víctima de un interbloqueo (1205: la
        /// transacción entera se deshace, así que repetirla es seguro). Si los tres chocan, un error claro (500: la app guarda la
        /// foto y la deja para Reintentar, con el mismo IdCliente y el mismo blob).
        /// </summary>
        private async Task<BultoAlmacenDTO> GuardarBultoReintentandoAsync(BultoAlmacenDTO bulto, string hash, int tamano, string dispositivo)
        {
            try
            {
                return await ReintentosSql.ReintentarSiDeadlockAsync(() => repositorio.GuardarBultoSinPisar(bulto, hash, tamano, dispositivo),
                    maxIntentos: 3, retrasoBaseMs: RetrasoReintentoBultoMs, aleatorio: true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ReintentosSql.EsVictimaDeDeadlock(ex))
            {
                throw new NestoBusinessException(MENSAJE_BULTO_INTERBLOQUEADO, ex) { StatusCode = System.Net.HttpStatusCode.InternalServerError };
            }
        }

        /// <summary>
        /// NestoAPI#646: si el bulto se ha guardado con otro número que el que mandó la app (otra PDA ya tenía ese en la
        /// entrega), lo dice para que la app siga con el bueno. También en un reenvío de la cola: la fila ya tiene el número real.
        /// </summary>
        internal static void ExplicarRenumerado(BultoAlmacenDTO bulto, int pedido)
        {
            if (bulto == null || bulto.Bulto <= 0 || bulto.Bulto == pedido)
            {
                return;
            }
            bulto.Renumerado = true;
            bulto.BultoPedido = pedido;
            bulto.OcupadoPor = SinDominio(bulto.OcupadoPor);
            bulto.AvisoRenumerado = string.IsNullOrEmpty(bulto.OcupadoPor)
                ? $"Esta caja es el bulto {bulto.Bulto}: el {pedido} ya estaba cerrado en otra PDA."
                : $"Esta caja es el bulto {bulto.Bulto}: el {pedido} ya lo había cerrado {bulto.OcupadoPor}.";
        }

        /// <summary>«NUEVAVISION\Pedro» → «Pedro». Null si no hay nadie.</summary>
        internal static string SinDominio(string usuario)
        {
            string limpio = usuario?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            int barra = limpio.LastIndexOf('\\');
            return barra >= 0 && barra < limpio.Length - 1 ? limpio.Substring(barra + 1) : limpio;
        }

        /// <summary>
        /// El identificador de la fila de otro pedido que comparte la caja: siempre el mismo para la
        /// misma foto y el mismo pedido, para que un reenvío tampoco la duplique.
        /// </summary>
        internal static Guid IdParaOtroPedido(Guid idCliente, int pedido)
        {
            using (MD5 md5 = MD5.Create())
            {
                return new Guid(md5.ComputeHash(idCliente.ToByteArray().Concat(BitConverter.GetBytes(pedido)).ToArray()));
            }
        }

        /// <summary>NestoAPI#771: lo que tiene que traer una caja que se cierra sin foto.</summary>
        internal static string MotivoDeRechazoDelBulto(FotoBultoAlmacen bulto)
        {
            if (bulto == null)
            {
                return "No ha llegado ninguna caja.";
            }
            if (bulto.IdCliente == Guid.Empty)
            {
                return "Falta el identificador de la caja (IdCliente).";
            }
            if (bulto.Pedido <= 0 || bulto.Picking <= 0)
            {
                return "Faltan el pedido o el picking del bulto.";
            }
            if (bulto.Bulto <= 0 || bulto.Bulto > short.MaxValue)
            {
                return "El número de bulto no es válido.";
            }
            return null;
        }

        /// <summary>NestoAPI#771: lo que tiene que traer una foto del packing (la del bulto, sin el número de bulto).</summary>
        internal static string MotivoDeRechazoDeLaFotoPacking(FotoBultoAlmacen foto)
        {
            if (foto == null)
            {
                return "No ha llegado ninguna foto.";
            }
            // Las mismas reglas que la foto de un bulto (JPEG, tamaño, pedido, picking), con un número de bulto cualquiera
            int bulto = foto.Bulto;
            try
            {
                foto.Bulto = 1;
                return MotivoDeRechazoDeLaFoto(foto);
            }
            finally
            {
                foto.Bulto = bulto;
            }
        }

        /// <summary>NestoAPI#771: el IdCliente de la subida original, que va en el nombre del blob («…/packing-{N}.jpg»).</summary>
        internal static Guid? IdFotoDeLaRuta(string rutaBlob)
        {
            string nombre = System.IO.Path.GetFileNameWithoutExtension(rutaBlob?.Trim() ?? string.Empty);
            return nombre.StartsWith("packing-", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(nombre.Substring("packing-".Length), out Guid id)
                ? id
                : (Guid?)null;
        }

        /// <summary>NestoAPI#771: dentro del contenedor, {empresa}/{pedido}/{picking}/packing-{IdCliente}.jpg.</summary>
        internal static string RutaDeLaFotoPacking(string empresa, int pedido, int picking, Guid idCliente)
        {
            return $"{empresa?.Trim()}/{pedido}/{picking}/packing-{idCliente:N}.jpg";
        }

        public const string MENSAJE_FALTA_SCRIPT_FOTOS_PACKING = "Las fotos del packing sin caja todavía no están activadas en el servidor " +
            "(falta lanzar Scripts/Issue771_FotosPackingYSeguimiento.sql). Avise a la oficina.";

        public async Task<FotoPackingAlmacenDTO> GuardarFotoPacking(FotoBultoAlmacen foto, string usuario)
        {
            string motivo = MotivoDeRechazoDeLaFotoPacking(foto);
            if (motivo != null)
            {
                throw new NestoBusinessException(motivo);
            }
            if (!await repositorio.ExisteTablaFotosPacking().ConfigureAwait(false))
            {
                throw new NestoBusinessException(MENSAJE_FALTA_SCRIPT_FOTOS_PACKING);
            }
            List<int> otrosPedidos = (foto.OtrosPedidos ?? new List<int>())
                .Where(p => p > 0 && p != foto.Pedido).Distinct().ToList();
            string hash = HashSha256(foto.Imagen);
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);

            // Reenvío de la cola del móvil: la foto ya está guardada, no se sube otra vez
            FotoPackingAlmacenDTO principal = await repositorio.LeerFotoPackingPorIdCliente(foto.IdCliente).ConfigureAwait(false);
            if (principal == null)
            {
                foreach (int pedido in new[] { foto.Pedido }.Concat(otrosPedidos))
                {
                    if (!await repositorio.ExistePedidoEnPicking(foto.Empresa, pedido, foto.Picking).ConfigureAwait(false))
                    {
                        throw new NestoBusinessException($"El pedido {pedido} no está en el picking {foto.Picking}.");
                    }
                }
                if (!fotos.Configurado)
                {
                    throw new NestoBusinessException("El almacenamiento de las fotos de los bultos no está configurado.")
                    {
                        StatusCode = System.Net.HttpStatusCode.ServiceUnavailable
                    };
                }
                string ruta = RutaDeLaFotoPacking(foto.Empresa, foto.Pedido, foto.Picking, foto.IdCliente);
                // Primero la foto y después la fila: una fila sin foto diría que hay evidencia que no existe
                await fotos.Subir(ruta, foto.Imagen, "image/jpeg").ConfigureAwait(false);
                principal = await repositorio.GuardarFotoPacking(new FotoPackingAlmacenDTO
                {
                    IdCliente = foto.IdCliente,
                    Empresa = foto.Empresa,
                    Pedido = foto.Pedido,
                    Picking = foto.Picking,
                    RutaBlob = ruta,
                    Usuario = usuarioAuditoria,
                    FechaFoto = foto.FechaFoto ?? DateTime.Now
                }, hash, foto.Imagen.Length, foto.Dispositivo).ConfigureAwait(false);
            }
            // Los demás pedidos de la entrega: la misma foto, cada uno con su fila (también en un reenvío, por si se quedó a medias)
            foreach (int pedido in otrosPedidos)
            {
                Guid idDerivado = IdParaOtroPedido(foto.IdCliente, pedido);
                if (await repositorio.LeerFotoPackingPorIdCliente(idDerivado).ConfigureAwait(false) != null)
                {
                    continue;
                }
                _ = await repositorio.GuardarFotoPacking(new FotoPackingAlmacenDTO
                {
                    IdCliente = idDerivado,
                    Empresa = foto.Empresa,
                    Pedido = pedido,
                    Picking = foto.Picking,
                    RutaBlob = principal?.RutaBlob,
                    Usuario = usuarioAuditoria,
                    FechaFoto = principal?.FechaFoto
                }, hash, foto.Imagen.Length, foto.Dispositivo).ConfigureAwait(false);
            }
            return ConEnlacePublico(principal);
        }

        public async Task<List<FotoPackingAlmacenDTO>> LeerFotosPacking(string empresa, int pedido)
        {
            return ConEnlacePublico(await repositorio.LeerFotosPacking(empresa, pedido).ConfigureAwait(false) ?? new List<FotoPackingAlmacenDTO>());
        }

        public async Task<Uri> EnlaceFotoPacking(int idFoto)
        {
            FotoPackingAlmacenDTO foto = await repositorio.LeerFotoPacking(idFoto).ConfigureAwait(false);
            if (foto == null || string.IsNullOrWhiteSpace(foto.RutaBlob) || !fotos.Configurado)
            {
                return null;
            }
            return fotos.EnlaceDeLectura(foto.RutaBlob.Trim(), VIGENCIA_ENLACE_FOTO);
        }

        internal static string MotivoDeRechazoDeLaFoto(FotoBultoAlmacen foto)
        {
            if (foto == null)
            {
                return "No ha llegado ninguna foto.";
            }
            if (foto.IdCliente == Guid.Empty)
            {
                return "Falta el identificador de la foto (IdCliente).";
            }
            if (foto.Pedido <= 0 || foto.Picking <= 0)
            {
                return "Faltan el pedido o el picking del bulto.";
            }
            if (foto.Bulto <= 0 || foto.Bulto > short.MaxValue)
            {
                return "El número de bulto no es válido.";
            }
            if (foto.Imagen == null || foto.Imagen.Length == 0)
            {
                return "La foto llega vacía.";
            }
            if (foto.Imagen.Length > TAMANO_MAXIMO_FOTO)
            {
                return $"La foto pesa {foto.Imagen.Length / 1024} KB y el máximo son {TAMANO_MAXIMO_FOTO / 1024} KB.";
            }
            // Los tres primeros bytes de cualquier JPEG
            if (foto.Imagen.Length < 3 || foto.Imagen[0] != 0xFF || foto.Imagen[1] != 0xD8 || foto.Imagen[2] != 0xFF)
            {
                return "La foto tiene que ser un JPEG.";
            }
            return null;
        }

        /// <summary>
        /// NestoAPI#646: dentro del contenedor, {empresa}/{pedido}/{picking}/bulto-{IdCliente}.jpg. El IdCliente es el de esa subida
        /// (lo genera la PDA para cada foto): dos PDA nunca se pisan aunque cierren el mismo número, repetir la foto no pisa la
        /// anterior (la fila apunta a la última y la primera sigue en el almacenamiento) y un reenvío de la cola va al mismo blob.
        /// El número del bulto ya no va en el nombre: lo dice la fila (puede cambiar al guardarla). Quien enseña la foto lee
        /// siempre RutaBlob de la fila, así que las de antes (bulto-{n}-{fecha}.jpg) se siguen viendo.
        /// </summary>
        internal static string RutaDeLaFoto(string empresa, int pedido, int picking, Guid idCliente)
        {
            return $"{empresa?.Trim()}/{pedido}/{picking}/bulto-{idCliente:N}.jpg";
        }

        internal static string HashSha256(byte[] contenido)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(contenido)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        public async Task<List<BultoAlmacenDTO>> LeerBultos(string empresa, int pedido)
        {
            return ConEnlacePublico(await repositorio.LeerBultos(empresa, pedido).ConfigureAwait(false));
        }

        public async Task<Uri> EnlaceFotoBultoPublico(string token)
        {
            // NestoAPI#771: «p{id}-…» es una foto del packing sin bulto
            if (EnlacePublicoFotoBulto.ClaveValida(claveEnlacesFotos) && EnlacePublicoFotoBulto.TryLeerIdFotoPacking(token, out int idFoto))
            {
                FotoPackingAlmacenDTO foto = await repositorio.LeerFotoPacking(idFoto).ConfigureAwait(false);
                if (foto == null || string.IsNullOrWhiteSpace(foto.RutaBlob) || !fotos.Configurado
                    || !EnlacePublicoFotoBulto.EsValidoFotoPacking(claveEnlacesFotos, token, foto.Id, foto.IdCliente))
                {
                    return null;
                }
                return fotos.EnlaceDeLectura(foto.RutaBlob.Trim(), VIGENCIA_ENLACE_FOTO);
            }
            if (!EnlacePublicoFotoBulto.ClaveValida(claveEnlacesFotos) || !EnlacePublicoFotoBulto.TryLeerId(token, out int idBulto))
            {
                return null;
            }
            BultoAlmacenDTO bulto = await repositorio.LeerBulto(idBulto).ConfigureAwait(false);
            if (bulto == null || string.IsNullOrWhiteSpace(bulto.RutaBlob) || !fotos.Configurado
                || !EnlacePublicoFotoBulto.EsValido(claveEnlacesFotos, token, bulto.Id, bulto.IdCliente))
            {
                return null;
            }
            return fotos.EnlaceDeLectura(bulto.RutaBlob.Trim(), VIGENCIA_ENLACE_FOTO);
        }

        public async Task<Uri> EnlaceFotoBulto(int idBulto)
        {
            BultoAlmacenDTO bulto = await repositorio.LeerBulto(idBulto).ConfigureAwait(false);
            if (bulto == null || string.IsNullOrWhiteSpace(bulto.RutaBlob) || !fotos.Configurado)
            {
                return null;
            }
            return fotos.EnlaceDeLectura(bulto.RutaBlob.Trim(), VIGENCIA_ENLACE_FOTO);
        }

        public async Task<EstadoPreparacionPedidoDTO> LeerEstadoPedido(string empresa, int pedido, int? picking)
        {
            int? pickingDelPedido = picking ?? await repositorio.PickingEnCursoDelPedido(empresa, pedido).ConfigureAwait(false);
            if (!pickingDelPedido.HasValue)
            {
                return null;
            }

            List<FilaPackingAlmacen> lineas = await repositorio.LeerLineasPacking(empresa, pickingDelPedido.Value, pedido).ConfigureAwait(false);
            List<LecturaProductoAlmacen> lecturas = await repositorio
                .LeerLecturas(empresa, pedido, pickingDelPedido.Value, CasadorEscaneos.FASE_PACKING).ConfigureAwait(false);
            List<BultoAlmacenDTO> bultos = ConEnlacePublico((await repositorio.LeerBultos(empresa, pedido).ConfigureAwait(false))
                .Where(b => b.Picking == pickingDelPedido.Value).ToList());
            List<FotoPackingAlmacenDTO> fotosPacking;
            try
            {
                fotosPacking = ConEnlacePublico((await repositorio.LeerFotosPacking(empresa, pedido).ConfigureAwait(false) ?? new List<FotoPackingAlmacenDTO>())
                    .Where(f => f != null && f.Picking == pickingDelPedido.Value).ToList());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                fotosPacking = new List<FotoPackingAlmacenDTO>();
            }

            // NestoAPI#765: las líneas de una nota de solo texto no se escanean (cuentan como metidas): no entran en el casado, y la
            // nota está completa si no se ha leído nada que no sea suyo.
            List<FilaPackingAlmacen> lineasProducto = lineas.Where(l => !l.EsTexto).ToList();
            bool soloTexto = lineas.Count > 0 && lineasProducto.Count == 0;
            List<DiferenciaPreparacionDTO> diferencias = CasadorEscaneos.Casar(
                lineasProducto.Select(l => new CasadorEscaneos.Cantidad { Producto = l.Producto, Descripcion = l.Descripcion, Unidades = l.Cantidad }),
                lecturas.Select(l => new CasadorEscaneos.Cantidad { Producto = l.Producto, Unidades = l.Unidades }));

            return new EstadoPreparacionPedidoDTO
            {
                Empresa = empresa,
                Pedido = pedido,
                Picking = pickingDelPedido.Value,
                Productos = diferencias,
                Completo = soloTexto ? diferencias.All(d => !d.Ajeno) : CasadorEscaneos.EstaCompleto(diferencias),
                Bultos = bultos,
                TodosLosBultosConFoto = bultos.Any() && bultos.All(b => b.TieneFoto),
                Fotos = fotosPacking,
                TieneAlgunaFoto = fotosPacking.Count > 0 || bultos.Any(b => b.TieneFoto)
            };
        }

        public void Dispose()
        {
            dbPropio?.Dispose();
        }
    }
}
