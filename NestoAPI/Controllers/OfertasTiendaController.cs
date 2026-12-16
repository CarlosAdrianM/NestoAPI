using Hangfire;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Respuesta del reenvío completo de las ofertas a la tienda.</summary>
    public class RespuestaReenvioOfertasTiendaDTO
    {
        public bool Ensayo { get; set; }
        public bool PublicacionEncendida { get; set; }
        public int Total { get; set; }
        public int Activas { get; set; }
        public int Retiradas { get; set; }
        /// <summary>Los Id de cada trozo: un job de Hangfire por trozo.</summary>
        public List<List<int>> Trozos { get; set; } = new List<List<int>>();
        /// <summary>De verdad: los id de los jobs encolados.</summary>
        public List<string> Jobs { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>GET api/OfertasTienda/Repaso: lo que mandaría hoy el repaso nocturno.</summary>
    public class RepasoOfertasTiendaDTO
    {
        public bool PublicacionEncendida { get; set; }
        public bool HayTabla { get; set; }
        /// <summary>Ofertas apuntadas como enviadas en dbo.OfertasTiendaEnviadas.</summary>
        public int Apuntadas { get; set; }
        public List<MensajeRepasoOfertaTienda> Mensajes { get; set; } = new List<MensajeRepasoOfertaTienda>();
        public string Aviso { get; set; }
    }

    /// <summary>Petición de la carga inicial de audiencias (Manuel, 09/12/26): las vigentes que acaban el día <see cref="FechaHasta"/>.</summary>
    public class PeticionAudienciaBloqueDTO
    {
        public DateTime? FechaHasta { get; set; }
        /// <summary>1 (solo profesionales, por defecto) o 2 (todos). 0 las quita de la web.</summary>
        public byte? Audiencia { get; set; }
    }

    public class OfertaAudienciaBloqueDTO
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Familia { get; set; }
        public string Nombre { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        public byte AudienciaAnterior { get; set; }
        /// <summary>Ofertas para profesionales (16/12/26): el «Para quién» antes del cambio (null sin elegir). Con 1/2 pasa a ser la audiencia.</summary>
        public byte? DestinatariosAnterior { get; set; }
        /// <summary>False si ya tenía esa audiencia (y ese «Para quién») (no se toca).</summary>
        public bool Cambia { get; set; }
    }

    public class RespuestaAudienciaBloqueDTO
    {
        public bool Ensayo { get; set; }
        public DateTime FechaHasta { get; set; }
        public byte Audiencia { get; set; }
        public int Total { get; set; }
        public int Cambian { get; set; }
        /// <summary>De verdad: las filas que se han cambiado en la BD.</summary>
        public int Cambiadas { get; set; }
        /// <summary>De verdad y con Tienda.PublicarOfertas encendido: cuántas publicaciones se han programado.</summary>
        public int PublicacionesProgramadas { get; set; }
        public bool PublicacionEncendida { get; set; }
        public List<OfertaAudienciaBloqueDTO> Ofertas { get; set; } = new List<OfertaAudienciaBloqueDTO>();
    }

    /// <summary>
    /// NestoAPI#877 (sugerencia 1618, Carlos 09/12/26): las ofertas N+M (OfertasPermitidas) que viajan a la tienda online. Vista previa
    /// (solo lectura), reenvío completo troceado (Dirección e Informática) y la carga inicial de la audiencia en bloque (Compras y
    /// Dirección, como guardar ofertas). Ensayo por defecto en todo lo que escribe o publica.
    /// </summary>
    [Authorize]
    public class OfertasTiendaController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO_REENVIO = "El reenvío de las ofertas a la tienda solo lo pueden lanzar Dirección e Informática.";
        public const string MENSAJE_APAGADO = "La publicación de ofertas en la tienda está apagada (ParametrosUsuario «(defecto)» Tienda.PublicarOfertas): no se publica nada. Puede verlo con ensayo=true o en GET api/OfertasTienda/VistaPrevia.";
        public const string MENSAJE_SIN_COLUMNA = "Falta lanzar Scripts/Issue877_OfertasPermitidas_Audiencia.sql: la columna OfertasPermitidas.Audiencia no existe.";
        public const string MENSAJE_SIN_FECHA = "Indique FechaHasta: se marcan las ofertas vigentes cuya vigencia termina ese día.";
        public const int TAMANO_TROZO_POR_DEFECTO = 50;

        private readonly NVEntities db;
        private readonly IFuenteOfertasTienda fuente;
        private readonly IRepositorioAudienciaOferta audiencias;
        private readonly IProgramadorOfertasTienda programador;
        private readonly Func<string, List<int>, string, string> encolarTrozo;
        private readonly Func<bool> publicacionEncendida;

        public OfertasTiendaController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            fuente = new FuenteOfertasTiendaSql(db);
            audiencias = new RepositorioAudienciaOferta();
            programador = new ProgramadorOfertasTiendaHangfire();
            encolarTrozo = (empresa, ids, usuario) => BackgroundJob.Enqueue(() => OfertasTiendaJobs.ReenviarTrozo(empresa, ids, usuario));
            publicacionEncendida = InterruptorPublicarOfertasTienda.Encendido;
            try
            {
                enviadas = RepositorioOfertasTiendaEnviadasSql.DesdeConfiguracion();
            }
            catch (Exception)
            {
                enviadas = null;
            }
        }

        /// <param name="encolarTrozo">(empresa, ids, usuario) → id del job de Hangfire de ese trozo.</param>
        /// <param name="enviadas">Lo último enviado de cada oferta (repaso nocturno); null = sin tabla.</param>
        internal OfertasTiendaController(NVEntities db, IFuenteOfertasTienda fuente, IRepositorioAudienciaOferta audiencias,
            IProgramadorOfertasTienda programador, Func<string, List<int>, string, string> encolarTrozo, Func<bool> publicacionEncendida,
            IRepositorioOfertasTiendaEnviadas enviadas = null)
        {
            this.db = db;
            this.fuente = fuente;
            this.audiencias = audiencias;
            this.programador = programador;
            this.encolarTrozo = encolarTrozo ?? ((e, i, u) => "0");
            this.publicacionEncendida = publicacionEncendida ?? (() => false);
            this.enviadas = enviadas;
        }

        private readonly IRepositorioOfertasTiendaEnviadas enviadas;

        // GET api/OfertasTienda/Repaso
        /// <summary>
        /// Sincronización sin repetidos (Carlos 09/12/26): lo que mandaría HOY el repaso nocturno (job «ofertas-tienda-repaso», 1:15): solo lo
        /// que difiere de lo último enviado y la retirada de lo que consta activo y ya no sale. Solo lectura (no manda ni apunta nada), también
        /// con la publicación apagada. Sin la tabla dbo.OfertasTiendaEnviadas, vacío con el aviso.
        /// </summary>
        [HttpGet]
        [Route("api/OfertasTienda/Repaso")]
        [ResponseType(typeof(RepasoOfertasTiendaDTO))]
        public async Task<IHttpActionResult> GetRepaso()
        {
            RepasoOfertasTiendaDTO respuesta = new RepasoOfertasTiendaDTO
            {
                PublicacionEncendida = publicacionEncendida(),
                HayTabla = enviadas != null && enviadas.HayTabla()
            };
            if (!respuesta.HayTabla)
            {
                respuesta.Aviso = MENSAJE_SIN_TABLA_ENVIADAS;
                return Ok(respuesta);
            }
            List<OfertaTiendaEnviada> lista = await enviadas.LeerTodas(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
            respuesta.Apuntadas = lista.Count;
            respuesta.Mensajes = await new ConstructorOfertasTienda(fuente)
                .Repaso(Constantes.Empresas.EMPRESA_POR_DEFECTO, Hoy(), Usuario(), lista).ConfigureAwait(false);
            return Ok(respuesta);
        }

        public const string MENSAJE_SIN_TABLA_ENVIADAS = "Falta lanzar Scripts/Sync_ProductosPublicados.sql: sin dbo.OfertasTiendaEnviadas el repaso nocturno no hace nada.";

        /// <summary>Hoy (sustituible en las pruebas).</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        // GET api/OfertasTienda/VistaPrevia
        /// <summary>
        /// Los mensajes «Ofertas» que se mandarían HOY a la tienda en un reenvío completo (solo lectura, también con la publicación
        /// apagada): activas, retiradas (con audiencia pero caducadas o sin productos publicables) con su motivo y los productos que se
        /// quedan fuera; en <c>NoSeMandan</c>, las demás ofertas generales y por qué (audiencia 0, denegación…).
        /// </summary>
        [HttpGet]
        [Route("api/OfertasTienda/VistaPrevia")]
        [ResponseType(typeof(VistaPreviaOfertasTiendaDTO))]
        public async Task<IHttpActionResult> GetVistaPrevia()
        {
            VistaPreviaOfertasTiendaDTO vista = await new ConstructorOfertasTienda(fuente)
                .VistaPrevia(Constantes.Empresas.EMPRESA_POR_DEFECTO, Hoy(), Usuario()).ConfigureAwait(false);
            vista.PublicacionEncendida = publicacionEncendida();
            vista.HayColumnaAudiencia = audiencias.HayColumna(db);
            return Ok(vista);
        }

        // POST api/OfertasTienda/Reenviar?ensayo=true&tamanoTrozo=50
        /// <summary>
        /// Reenvío completo (carga inicial de la tienda o tras un cambio hecho fuera de la API, p. ej. desde Nesto viejo): lo mismo que la
        /// vista previa, en trozos de <paramref name="tamanoTrozo"/> ofertas, un job de Hangfire por trozo (cada uno vuelve a leer el
        /// estado de ese momento). Ensayo por defecto. Solo Dirección e Informática (403). De verdad con Tienda.PublicarOfertas apagado:
        /// 409 y nada encolado.
        /// </summary>
        [HttpPost]
        [Route("api/OfertasTienda/Reenviar")]
        [ResponseType(typeof(RespuestaReenvioOfertasTiendaDTO))]
        public async Task<IHttpActionResult> PostReenviar(bool ensayo = true, int tamanoTrozo = TAMANO_TROZO_POR_DEFECTO)
        {
            if (!PuedeReenviar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_REENVIO);
            }
            bool encendida = publicacionEncendida();
            if (!ensayo && !encendida)
            {
                return Content(HttpStatusCode.Conflict, MENSAJE_APAGADO);
            }
            string usuario = Usuario();
            VistaPreviaOfertasTiendaDTO vista = await new ConstructorOfertasTienda(fuente)
                .VistaPrevia(Constantes.Empresas.EMPRESA_POR_DEFECTO, Hoy(), usuario).ConfigureAwait(false);
            RespuestaReenvioOfertasTiendaDTO respuesta = new RespuestaReenvioOfertasTiendaDTO
            {
                Ensayo = ensayo,
                PublicacionEncendida = encendida,
                Total = vista.Mensajes.Count,
                Activas = vista.Activas,
                Retiradas = vista.Retiradas,
                Trozos = ReglaOfertaTienda.Trocear(vista.Mensajes.Select(m => m.Mensaje.Id), tamanoTrozo)
            };
            if (ensayo)
            {
                respuesta.Mensaje = $"Ensayo: se mandarían {respuesta.Total} ofertas ({respuesta.Activas} activas y {respuesta.Retiradas} retiradas) en {respuesta.Trozos.Count} trozos.";
                return Ok(respuesta);
            }
            foreach (List<int> trozo in respuesta.Trozos)
            {
                respuesta.Jobs.Add(encolarTrozo(Constantes.Empresas.EMPRESA_POR_DEFECTO, trozo, usuario));
            }
            respuesta.Mensaje = $"Encolados {respuesta.Jobs.Count} trozos con {respuesta.Total} ofertas.";
            return Ok(respuesta);
        }

        // POST api/OfertasTienda/Audiencia/Bloque?ensayo=true
        /// <summary>
        /// Carga inicial autorizada por Manuel (09/12/26): pone la audiencia (1 por defecto) a las ofertas generales, no denegadas y
        /// vigentes hoy cuya vigencia termina el día <c>FechaHasta</c> (productos y familias). Ensayo por defecto: devuelve cuántas y
        /// cuáles. De verdad: UNA sentencia (con Usuario y FechaModificación) y, con la publicación encendida, la publicación de cada
        /// una que cambia. Quién: los mismos que guardan ofertas (<see cref="PermisoOfertas"/>, 403). Sin la columna, 503.
        /// </summary>
        [HttpPost]
        [Route("api/OfertasTienda/Audiencia/Bloque")]
        [ResponseType(typeof(RespuestaAudienciaBloqueDTO))]
        public async Task<IHttpActionResult> PostAudienciaBloque([FromBody] PeticionAudienciaBloqueDTO peticion, bool ensayo = true)
        {
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }
            if (peticion?.FechaHasta == null)
            {
                return BadRequest(MENSAJE_SIN_FECHA);
            }
            byte audiencia = peticion.Audiencia ?? AudienciasOferta.PROFESIONALES;
            if (!AudienciasOferta.EsValida(audiencia))
            {
                return BadRequest(AudienciasOferta.MENSAJE_NO_VALIDA);
            }
            if (!ensayo && !audiencias.HayColumna(db))
            {
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_COLUMNA);
            }

            List<FilaOfertaTienda> filas = await fuente.LeerOfertas(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
            List<FilaOfertaTienda> elegidas = ReglaOfertaTienda.ParaMarcarEnBloque(filas, peticion.FechaHasta.Value, Hoy());
            RespuestaAudienciaBloqueDTO respuesta = new RespuestaAudienciaBloqueDTO
            {
                Ensayo = ensayo,
                FechaHasta = peticion.FechaHasta.Value.Date,
                Audiencia = audiencia,
                PublicacionEncendida = publicacionEncendida(),
                Ofertas = elegidas.Select(f => new OfertaAudienciaBloqueDTO
                {
                    Id = f.NOrden,
                    Producto = f.Numero,
                    Familia = f.EsDeFamilia ? f.Familia : null,
                    Nombre = ReglaOfertaTienda.Etiqueta(f.CantidadConPrecio, f.CantidadRegalo),
                    FechaDesde = f.FechaDesde,
                    FechaHasta = f.FechaHasta,
                    AudienciaAnterior = f.Audiencia,
                    DestinatariosAnterior = ReglaDestinatariosOferta.Efectivos(f.Destinatarios, f.Audiencia),
                    Cambia = CambiaEnBloque(f, audiencia)
                }).ToList()
            };
            respuesta.Total = respuesta.Ofertas.Count;
            respuesta.Cambian = respuesta.Ofertas.Count(o => o.Cambia);
            if (ensayo || respuesta.Cambian == 0)
            {
                return Ok(respuesta);
            }

            string usuario = Usuario();
            List<OfertaAudienciaBloqueDTO> cambian = respuesta.Ofertas.Where(o => o.Cambia).ToList();
            respuesta.Cambiadas = await audiencias.MarcarAsync(db, cambian.Select(o => o.Id).ToList(), audiencia, usuario).ConfigureAwait(false);
            OfertasSoloProfesionales.Invalidar();
            foreach (OfertaAudienciaBloqueDTO oferta in cambian.Where(o => ReglaOfertaTienda.HayQueAvisar(o.AudienciaAnterior, audiencia)))
            {
                // El programador mira el interruptor y nunca lanza.
                programador.Programar(Constantes.Empresas.EMPRESA_POR_DEFECTO, oferta.Id, oferta.AudienciaAnterior, usuario);
                if (respuesta.PublicacionEncendida)
                {
                    respuesta.PublicacionesProgramadas++;
                }
            }
            return Ok(respuesta);
        }

        /// <summary>
        /// Ofertas para profesionales (16/12/26): si el marcado en bloque cambia la fila. La audiencia distinta, siempre; con 1/2, también si
        /// el «Para quién» efectivo es otro (la sentencia pone los dos a la vez, <see cref="RepositorioAudienciaOferta.SqlMarcar"/>: la
        /// audiencia es siempre 0 o igual al «Para quién»).
        /// </summary>
        internal static bool CambiaEnBloque(FilaOfertaTienda fila, byte audiencia)
            => fila.Audiencia != audiencia
               || (audiencia > AudienciasOferta.NINGUNA && ReglaDestinatariosOferta.Efectivos(fila.Destinatarios, fila.Audiencia) != audiencia);

        /// <summary>Dirección e Informática (como la push de campaña).</summary>
        internal static bool PuedeReenviar(IPrincipal usuario)
            => usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        private string Usuario() => UsuarioAuditoriaHelper.Resolver(User, null);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
