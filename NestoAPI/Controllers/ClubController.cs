using Hangfire;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Lanza la foto del club por Hangfire (sustituible en los tests).</summary>
    public interface IProgramadorClub
    {
        string Encolar(string usuario);
        string Programar(DateTime cuandoMadrid, string usuario);
    }

    public class ProgramadorClubHangfire : IProgramadorClub
    {
        public string Encolar(string usuario) => BackgroundJob.Enqueue(() => ClubJobsService.CalcularFoto(usuario));

        public string Programar(DateTime cuandoMadrid, string usuario)
        {
            DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(cuandoMadrid, DateTimeKind.Unspecified), Startup.ZonaHorariaPeninsular());
            return BackgroundJob.Schedule(() => ClubJobsService.CalcularFoto(usuario), new DateTimeOffset(utc, TimeSpan.Zero));
        }
    }

    /// <summary>
    /// NestoAPI#918 (club Oro y Platino, corte 1): registro, candidatas, visto bueno y excepciones. Quién ve: Dirección e Informática y quienes
    /// aprueban (Club.AprobadoresCalle / Club.AprobadoresTelefono), todo; los vendedores, solo sus clientas, y el jefe de ventas las de su equipo.
    /// Solo quien aprueba el grupo de la clienta da el visto bueno. Los clientes de la tienda (TNV), solo su propio nivel.
    /// </summary>
    [Authorize]
    public class ClubController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "No tiene permiso para ver el club Oro y Platino de ese vendedor.";
        public const string MENSAJE_SOLO_GESTION = "Solo Dirección e Informática pueden hacer esto.";
        public const string MENSAJE_CLIENTE_TIENDA = "Solo puede consultar su propio nivel del club.";

        private readonly ServicioClub servicio;
        private readonly IServicioVendedoresVisibles visibles;
        private readonly IServicioVendedores vendedores;
        private readonly IProgramadorClub programador;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Func<ServicioAvisosClub> avisos;
        private readonly NVEntities db;
        private readonly Func<ILectorNifsClub> lectorNifs;
        private readonly Func<ServicioMiClub> miClub;

        public ClubController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            servicio = new ServicioClub();
            vendedores = new ServicioVendedores();
            visibles = new ServicioVendedoresVisibles(db, vendedores);
            programador = new ProgramadorClubHangfire();
            ahoraMadrid = ServicioClub.AhoraMadrid;
            avisos = () => AvisosClubJobsService.DeProduccion(db);
            lectorNifs = () => LectorNifsClubSql.DesdeConfiguracion();
        }

        internal ClubController(ServicioClub servicio, IServicioVendedoresVisibles visibles, IServicioVendedores vendedores,
            IProgramadorClub programador = null, Func<DateTime> ahoraMadrid = null, Func<ServicioAvisosClub> avisos = null,
            Func<ILectorNifsClub> lectorNifs = null, Func<ServicioMiClub> miClub = null)
        {
            this.miClub = miClub;
            this.avisos = avisos;
            this.lectorNifs = lectorNifs;
            this.servicio = servicio;
            this.visibles = visibles;
            this.vendedores = vendedores;
            this.programador = programador;
            this.ahoraMadrid = ahoraMadrid ?? ServicioClub.AhoraMadrid;
        }

        private string Usuario => User?.Identity?.Name;

        private string ClienteDelToken => (User?.Identity as ClaimsIdentity)?.FindFirst("cliente")?.Value?.Trim();

        private bool VeTodo(string empresa) =>
            ReglaPermisosClub.EsGestor(User) || ReglaPermisosClub.EsAprobadorDeAlguno(Usuario, servicio.Parametros(empresa));

        /// <summary>
        /// El filtro por vendedor de la clienta: null = todas. Con <paramref name="vendedor"/>, ese y su equipo (403 si no puede verlo); sin él,
        /// quien ve todo, todas; el resto, los suyos y los de su equipo. <paramref name="prohibido"/> = true si no puede.
        /// </summary>
        private async Task<(Func<string, bool> Filtro, bool Prohibido)> Filtro(string empresa, string vendedor)
        {
            bool todo = VeTodo(empresa);
            HashSet<string> lista;
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                if (!todo && !await visibles.PuedeVer(User, empresa, vendedor).ConfigureAwait(false))
                {
                    return (null, true);
                }
                List<string> equipo = await vendedores.VendedoresEquipoString(empresa, vendedor.Trim()).ConfigureAwait(false) ?? new List<string>();
                lista = new HashSet<string>(equipo.Select(v => v?.Trim()).Where(v => !string.IsNullOrEmpty(v)), StringComparer.OrdinalIgnoreCase) { vendedor.Trim() };
            }
            else if (todo)
            {
                return (null, false);
            }
            else
            {
                List<VendedorVisibleDTO> suyos = await visibles.LeerVisibles(User, empresa).ConfigureAwait(false) ?? new List<VendedorVisibleDTO>();
                lista = new HashSet<string>(suyos.Select(v => v.Vendedor?.Trim()).Where(v => !string.IsNullOrEmpty(v)), StringComparer.OrdinalIgnoreCase);
            }
            return (v => !string.IsNullOrWhiteSpace(v) && lista.Contains(v.Trim()), false);
        }

        private static string Empresa(string empresa) => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        // GET api/Club/Miembros?empresa=1&aprobador=Calle&vendedor=
        [HttpGet]
        [Route("api/Club/Miembros")]
        [ResponseType(typeof(ListadoMiembrosClubDTO))]
        public async Task<IHttpActionResult> GetMiembros(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string aprobador = null, string vendedor = null)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            (Func<string, bool> filtro, bool prohibido) = await Filtro(empresa, vendedor).ConfigureAwait(false);
            if (prohibido)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            ListadoMiembrosClubDTO listado = servicio.Miembros(empresa, filtro, aprobador);
            if (!VeTodo(empresa) && !listado.Vigente)
            {
                // Antes de la entrada en vigor (o con el club apagado) los vendedores no ven a nadie como miembro.
                listado.Miembros.Clear();
            }
            return Ok(listado);
        }

        // GET api/Club/Propuestas?empresa=1&aprobador=Telefono&vendedor=
        [HttpGet]
        [Route("api/Club/Propuestas")]
        [ResponseType(typeof(ListadoPropuestasClubDTO))]
        public async Task<IHttpActionResult> GetPropuestas(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string aprobador = null, string vendedor = null)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            (Func<string, bool> filtro, bool prohibido) = await Filtro(empresa, vendedor).ConfigureAwait(false);
            if (prohibido)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            return Ok(servicio.Propuestas(empresa, filtro, aprobador));
        }

        // POST api/Club/Propuestas/15/Aprobar?ensayo=false
        [HttpPost]
        [Route("api/Club/Propuestas/{id:int}/Aprobar")]
        [ResponseType(typeof(ResultadoCambioClubDTO))]
        public IHttpActionResult PostAprobar(int id, bool ensayo = false)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            ResultadoCambioClubDTO r = servicio.Aprobar(id, Usuario, ensayo, ReglaPermisosClub.EsDireccion(User));
            return Content((HttpStatusCode)r.Http, r);
        }

        // POST api/Club/Propuestas/15/Rechazar?ensayo=false   { "Motivo": "…" }
        [HttpPost]
        [Route("api/Club/Propuestas/{id:int}/Rechazar")]
        [ResponseType(typeof(ResultadoCambioClubDTO))]
        public IHttpActionResult PostRechazar(int id, [FromBody] PeticionRechazoClubDTO peticion, bool ensayo = false)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            ResultadoCambioClubDTO r = servicio.Rechazar(id, Usuario, peticion?.Motivo, ensayo, ReglaPermisosClub.EsDireccion(User));
            return Content((HttpStatusCode)r.Http, r);
        }

        // POST api/Club/Excepciones?ensayo=true   { "Empresa": "1", "Cliente": "12345", "Nivel": "Oro", "Motivo": "…" }
        [HttpPost]
        [Route("api/Club/Excepciones")]
        [ResponseType(typeof(ResultadoCambioClubDTO))]
        public IHttpActionResult PostExcepcion([FromBody] PeticionExcepcionClubDTO peticion, bool ensayo = true)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            ResultadoCambioClubDTO r = servicio.Excepcion(peticion, Usuario, ensayo, ReglaPermisosClub.EsDireccion(User));
            return Content((HttpStatusCode)r.Http, r);
        }

        // GET api/Club/Clientes/12345?empresa=1
        /// <summary>El nivel de un cliente (cualquiera de sus fichas). Para Nesto, NestoApp y la app de clientes (esta, solo el suyo).</summary>
        [HttpGet]
        [Route("api/Club/Clientes/{cliente}")]
        [ResponseType(typeof(NivelClienteClubDTO))]
        public IHttpActionResult GetNivelCliente(string cliente, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            string delToken = ClienteDelToken;
            if (delToken != null && !string.Equals(delToken, cliente?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Indique el cliente.");
            }
            return Ok(servicio.NivelCliente(Empresa(empresa), cliente.Trim()));
        }

        // GET api/Club/MiClub   (empleados de Dirección e Informática, para probar: ?cliente=12345)
        /// <summary>
        /// «Mi club» de la app de clientes (TNV), Carlos 10/12/26: nivel, pausa por impagado, aviso, desde cuándo, su vendedor y lo que YA ha
        /// disfrutado en el año en euros, con el total. El cliente sale SIEMPRE del token (claim «cliente»); un <paramref name="cliente"/>
        /// distinto del suyo, 403. Sin token de cliente, solo Dirección e Informática y con <paramref name="cliente"/>; el resto, 403 (la app
        /// lo lee como «sin club»). Con el club apagado, antes de la fecha de vigor, sin tablas o si algo falla: 200 con EnVigor = false,
        /// nunca un 500.
        /// </summary>
        [HttpGet]
        [Route("api/Club/MiClub")]
        [ResponseType(typeof(MiClubDTO))]
        public IHttpActionResult GetMiClub(string cliente = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            string delToken = ClienteDelToken;
            string pedido;
            if (!string.IsNullOrEmpty(delToken))
            {
                if (!string.IsNullOrWhiteSpace(cliente) && !string.Equals(delToken, cliente.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
                }
                pedido = delToken;
            }
            else
            {
                if (!ReglaPermisosClub.EsGestor(User))
                {
                    return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
                }
                if (string.IsNullOrWhiteSpace(cliente))
                {
                    return BadRequest("Indique el cliente.");
                }
                pedido = cliente.Trim();
            }
            ServicioMiClub mi = miClub?.Invoke() ?? ServicioMiClub.Produccion(servicio);
            return Ok(mi.Leer(Empresa(empresa), pedido));
        }

        // GET api/Club/Tienda/Miembros?empresa=1
        /// <summary>
        /// NestoAPI#918: la carga inicial de la tienda, de solo lectura: una fila por ficha (la titular y sus equivalentes de la foto) y NIF
        /// normalizado como en el login, con su nivel y si está suspendida (según la foto de la noche). Vigente = false con el club apagado o
        /// antes de la entrada en vigor: la tienda no debe aplicar nada todavía. Solo Dirección e Informática. Una consulta (los NIF, por
        /// trozos de 500 fichas).
        /// </summary>
        [HttpGet]
        [Route("api/Club/Tienda/Miembros")]
        [ResponseType(typeof(CargaInicialTiendaClubDTO))]
        public IHttpActionResult GetMiembrosTienda(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            ListadoMiembrosClubDTO listado = servicio.Miembros(empresa, null, null);
            List<string> fichas = listado.Miembros.SelectMany(m => new[] { m.Cliente }.Concat(m.Fichas ?? new List<string>()))
                .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Dictionary<string, List<string>> nifs;
            try
            {
                nifs = fichas.Count == 0 || lectorNifs == null
                    ? new Dictionary<string, List<string>>()
                    : lectorNifs().LeerNifs(empresa, fichas);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception("[Club Oro y Platino] No se han podido leer los NIF de la carga inicial de la tienda: " + ex.Message, ex));
                return Content(HttpStatusCode.ServiceUnavailable, "No se han podido leer los NIF de las clientas del club. Inténtelo de nuevo en unos minutos.");
            }
            return Ok(ReglaCargaInicialTiendaClub.Construir(listado, nifs, servicio.Parametros(empresa).FechaVigor));
        }

        // GET api/Club/Vendedores/JGP?empresa=1
        /// <summary>Los miembros de un vendedor con el porcentaje que le falta a cada uno (el suyo, su equipo si es jefe, o quien ve todo).</summary>
        [HttpGet]
        [Route("api/Club/Vendedores/{vendedor}")]
        [ResponseType(typeof(VendedorClubDTO))]
        public async Task<IHttpActionResult> GetVendedor(string vendedor, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                return BadRequest("Indique el vendedor.");
            }
            if (!VeTodo(empresa) && !await visibles.PuedeVer(User, empresa, vendedor).ConfigureAwait(false))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            return Ok(servicio.DeVendedor(empresa, vendedor.Trim()));
        }

        // POST api/Club/Foto/Calcular?ahora=false
        /// <summary>
        /// Calcula la foto del club (la consulta de 12 y 24 meses) por Hangfire (202). De lunes a viernes de 8 a 20 (Madrid) se programa para las
        /// 21:00, salvo <paramref name="ahora"/> = true. Funciona con el club apagado (para preparar la lista inicial). Dirección e Informática.
        /// </summary>
        [HttpPost]
        [Route("api/Club/Foto/Calcular")]
        [ResponseType(typeof(LanzamientoFotoClubDTO))]
        public IHttpActionResult PostCalcularFoto(bool ahora = false)
        {
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            DateTime madrid = ahoraMadrid();
            if (!ahora && HorarioHistoricoCorreos.EnHorario(madrid))
            {
                DateTime cuando = HorarioHistoricoCorreos.CuandoEmpezar(madrid);
                return Content(HttpStatusCode.Accepted, new LanzamientoFotoClubDTO
                {
                    JobId = programador.Programar(cuando, Usuario),
                    Programado = true,
                    Mensaje = $"Es horario de trabajo: la foto del club se calculará a las {cuando:HH:mm} (hora de Madrid). El resultado, en GET api/Club/Propuestas."
                });
            }
            return Content(HttpStatusCode.Accepted, new LanzamientoFotoClubDTO
            {
                JobId = programador.Encolar(Usuario),
                Mensaje = "Cálculo de la foto del club encolado: en unos minutos, el resultado en GET api/Club/Propuestas."
            });
        }

        // POST api/Club/Revision?tipo=Trimestral&ensayo=true
        /// <summary>
        /// La revisión a mano (la lista inicial; la de cada trimestre la hace el job): genera las PROPUESTAS desde la última foto. Ningún nivel
        /// cambia sin el visto bueno. Ensayo por defecto. Dirección e Informática.
        /// </summary>
        [HttpPost]
        [Route("api/Club/Revision")]
        [ResponseType(typeof(ResultadoRevisionClubDTO))]
        public IHttpActionResult PostRevision(string tipo = RevisionesClub.TRIMESTRAL, bool ensayo = true, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            ResultadoRevisionClubDTO r = servicio.Revisar(Empresa(empresa), tipo, Usuario, ensayo);
            return Content((HttpStatusCode)r.Http, r);
        }

        // GET api/Club/Avisos?empresa=1
        /// <summary>Corte 4: los avisos que mandaría hoy el job club-avisos (no manda ni apunta nada). Dirección e Informática.</summary>
        [HttpGet]
        [Route("api/Club/Avisos")]
        [ResponseType(typeof(ResultadoAvisosClubDTO))]
        public IHttpActionResult GetAvisos(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            return Ok(avisos().Calcular(Empresa(empresa)));
        }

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
