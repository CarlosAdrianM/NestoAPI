using Hangfire;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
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
        private readonly Func<ServicioBeneficiosClub> beneficios;
        private readonly Func<ServicioMaterialesClub> materiales;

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
            beneficios = () => new ServicioBeneficiosClub(servicio);
            materiales = () => ServicioMaterialesClub.Produccion(servicio);
        }

        internal ClubController(ServicioClub servicio, IServicioVendedoresVisibles visibles, IServicioVendedores vendedores,
            IProgramadorClub programador = null, Func<DateTime> ahoraMadrid = null, Func<ServicioAvisosClub> avisos = null,
            Func<ILectorNifsClub> lectorNifs = null, Func<ServicioMiClub> miClub = null, Func<ServicioBeneficiosClub> beneficios = null,
            Func<ServicioMaterialesClub> materiales = null)
        {
            this.materiales = materiales;
            this.miClub = miClub;
            this.beneficios = beneficios ?? (() => new ServicioBeneficiosClub(servicio));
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
            (ListadoMiembrosClubDTO listado, string prohibido) = await LeerMiembros(empresa, aprobador, vendedor).ConfigureAwait(false);
            return prohibido != null ? Content(HttpStatusCode.Forbidden, prohibido) : (IHttpActionResult)Ok(listado);
        }

        /// <summary>
        /// GET api/Club/Miembros y su Excel: el listado con los filtros y permisos de siempre y, desde el 14/12/26, la población de cada
        /// clienta (una lectura por llamada). Devuelve el texto del 403 si no puede.
        /// </summary>
        private async Task<(ListadoMiembrosClubDTO Listado, string Prohibido)> LeerMiembros(string empresa, string aprobador, string vendedor)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return (null, MENSAJE_CLIENTE_TIENDA);
            }
            (Func<string, bool> filtro, bool prohibido) = await Filtro(empresa, vendedor).ConfigureAwait(false);
            if (prohibido)
            {
                return (null, MENSAJE_SIN_PERMISO);
            }
            ListadoMiembrosClubDTO listado = servicio.Miembros(empresa, filtro, aprobador);
            if (!VeTodo(empresa) && !listado.Vigente)
            {
                // Antes de la entrada en vigor (o con el club apagado) los vendedores no ven a nadie como miembro.
                listado.Miembros.Clear();
            }
            servicio.CompletarDatos(empresa, listado.Miembros, null);
            return (listado, null);
        }

        // GET api/Club/Miembros/Excel?empresa=1&aprobador=Calle&vendedor=
        /// <summary>14/12/26: el mismo listado que GET api/Club/Miembros (mismos filtros y permisos) en Excel (.xlsx).</summary>
        [HttpGet]
        [Route("api/Club/Miembros/Excel")]
        public async Task<HttpResponseMessage> GetMiembrosExcel(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string aprobador = null, string vendedor = null)
        {
            (ListadoMiembrosClubDTO listado, string prohibido) = await LeerMiembros(empresa, aprobador, vendedor).ConfigureAwait(false);
            if (prohibido != null)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(prohibido) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneradorExcelMiembrosClub().GenerarExcel(listado, ahoraMadrid().Date)
            };
        }

        // GET api/Club/PuedeAprobar?empresa=1
        /// <summary>
        /// 14/12/26: qué puede aprobar el usuario del token, con LA MISMA regla que Aprobar/Rechazar/Excepciones
        /// (<see cref="ReglaPermisosClub.PuedeAprobar"/>): Dirección, los dos grupos; el resto, los de su lista. Motivo de usted si no puede.
        /// </summary>
        [HttpGet]
        [Route("api/Club/PuedeAprobar")]
        [ResponseType(typeof(PermisoAprobarClubDTO))]
        public IHttpActionResult GetPuedeAprobar(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            return Ok(ReglaPermisosClub.Permiso(Usuario, ReglaPermisosClub.EsDireccion(User), ReglaPermisosClub.EsGestor(User),
                servicio.Parametros(Empresa(empresa)), ahoraMadrid()));
        }

        // GET api/Club/Clientes/1/12345/Compras
        /// <summary>
        /// 14/12/26: el desglose de lo que cuenta para el club de una clienta (12 meses por mes y por ficha, aparatos aparte, impagados que
        /// cuentan), con las mismas definiciones que la foto. Mismos permisos de ver que el resto del club (quien ve todo; un vendedor, sus
        /// clientas; un jefe, las de su equipo). 400, 403, 404, 503.
        /// </summary>
        [HttpGet]
        [Route("api/Club/Clientes/{empresa}/{cliente}/Compras")]
        [ResponseType(typeof(ComprasClientaClubDTO))]
        public async Task<IHttpActionResult> GetComprasCliente(string empresa, string cliente)
        {
            empresa = Empresa(empresa);
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            Func<string, bool> filtro = (await Filtro(empresa, null).ConfigureAwait(false)).Filtro;
            ComprasClientaClubDTO r = servicio.Compras(empresa, cliente, filtro);
            return r.Http == 200 ? Ok(r) : (IHttpActionResult)Content((HttpStatusCode)r.Http, r.Aviso);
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
            ListadoPropuestasClubDTO listado = servicio.Propuestas(empresa, filtro, aprobador, Usuario, ReglaPermisosClub.EsDireccion(User));
            servicio.CompletarDatos(empresa, listado.Candidatas.Concat(listado.CercaDeOro), listado.Pendientes);
            return Ok(listado);
        }

        // POST api/Club/Propuestas/Aprobar   { "Ids": [15, 16], "Ensayo": false }
        /// <summary>
        /// 14/12/26: aprobar varias propuestas en una llamada, cada una por el mismo camino que la individual; una que falla no impide las
        /// demás. Ensayo por defecto (sin «Ensayo»: no se guarda nada). Como mucho 200 Ids (400). Resultado por propuesta.
        /// </summary>
        [HttpPost]
        [Route("api/Club/Propuestas/Aprobar")]
        [ResponseType(typeof(ResultadoLoteClubDTO))]
        public IHttpActionResult PostAprobarVarias([FromBody] PeticionLoteClubDTO peticion) => Lote(peticion, aprobar: true);

        // POST api/Club/Propuestas/Rechazar   { "Ids": [15, 16], "Motivo": "…", "Ensayo": false }
        /// <summary>14/12/26: rechazar varias propuestas en una llamada (con el mismo motivo), como <see cref="PostAprobarVarias"/>.</summary>
        [HttpPost]
        [Route("api/Club/Propuestas/Rechazar")]
        [ResponseType(typeof(ResultadoLoteClubDTO))]
        public IHttpActionResult PostRechazarVarias([FromBody] PeticionLoteClubDTO peticion) => Lote(peticion, aprobar: false);

        private IHttpActionResult Lote(PeticionLoteClubDTO peticion, bool aprobar)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            string error = ReglaLoteClub.Validar(peticion, aprobar);
            if (error != null)
            {
                return BadRequest(error);
            }
            return Ok(servicio.ResolverLote(peticion.Ids, Usuario, peticion.Motivo, aprobar, peticion.Ensayo ?? true, ReglaPermisosClub.EsDireccion(User)));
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
            IHttpActionResult error = ClienteDeLaApp(cliente, out string pedido);
            if (error != null)
            {
                return error;
            }
            ServicioMiClub mi = miClub?.Invoke() ?? ServicioMiClub.Produccion(servicio);
            return Ok(mi.Leer(Empresa(empresa), pedido));
        }

        /// <summary>
        /// La clienta de las pantallas del club de la app (Mi club, materiales): SIEMPRE la del token (claim «cliente»); un
        /// <paramref name="cliente"/> distinto del suyo, 403. Sin token de cliente, solo Dirección e Informática y con <paramref name="cliente"/>
        /// (para probar; sin él, 400); el resto, 403. Devuelve el error o null con <paramref name="pedido"/> relleno.
        /// </summary>
        private IHttpActionResult ClienteDeLaApp(string cliente, out string pedido)
        {
            pedido = null;
            string delToken = ClienteDelToken;
            if (!string.IsNullOrEmpty(delToken))
            {
                if (!string.IsNullOrWhiteSpace(cliente) && !string.Equals(delToken, cliente.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
                }
                pedido = delToken;
                return null;
            }
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Indique el cliente.");
            }
            pedido = cliente.Trim();
            return null;
        }

        private ServicioMaterialesClub Materiales() => materiales?.Invoke() ?? ServicioMaterialesClub.Produccion(servicio);

        // GET api/Club/Materiales   (empleados de Dirección e Informática, para probar: ?cliente=12345)
        /// <summary>
        /// NestoAPI#918 (22/12/26): los materiales de difusión para redes de las clientas Oro y Platino, por mes (el en curso y los anteriores,
        /// nunca los futuros) y familia. La clienta, como en «Mi club». Siempre 200: con el interruptor Club.MaterialesDifusion apagado, sin
        /// nivel, en pausa o si SharePoint no contesta, Disponible = false con el Estado y el Motivo de usted. Nunca un 500.
        /// </summary>
        [HttpGet]
        [Route("api/Club/Materiales")]
        [ResponseType(typeof(MaterialesClubDTO))]
        public async Task<IHttpActionResult> GetMateriales(string cliente = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            IHttpActionResult error = ClienteDeLaApp(cliente, out string pedido);
            if (error != null)
            {
                return error;
            }
            return Ok(await Materiales().Leer(Empresa(empresa), pedido).ConfigureAwait(false));
        }

        // GET api/Club/Materiales/Descargar?ruta=2027-02%20Febrero/Marca/foto.jpg
        /// <summary>
        /// NestoAPI#918 (22/12/26): un material, que pasa POR la API (nunca un enlace a SharePoint). La ruta tiene que ser exactamente una de
        /// las que da GET api/Club/Materiales a esa clienta (400 si la forma no vale, 404 si no está entre las suyas). 403 con el club o el
        /// interruptor apagados, sin nivel o en pausa; 503 si SharePoint no contesta.
        /// </summary>
        [HttpGet]
        [Route("api/Club/Materiales/Descargar")]
        public async Task<IHttpActionResult> GetDescargarMaterial(string ruta = null, string cliente = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            IHttpActionResult error = ClienteDeLaApp(cliente, out string pedido);
            if (error != null)
            {
                return error;
            }
            ResultadoDescargaMaterialClub r = await Materiales().Descargar(Empresa(empresa), pedido, ruta).ConfigureAwait(false);
            if (r.Http != 200 || r.Descarga == null)
            {
                return Content((HttpStatusCode)(r.Http == 200 ? 503 : r.Http), r.Mensaje ?? ServicioMaterialesClub.MENSAJE_DESCARGA_FALLA);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(r.Descarga.Contenido) };
            respuesta.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(r.Descarga.Mime ?? "application/octet-stream");
            if (r.Descarga.Tamano.HasValue)
            {
                respuesta.Content.Headers.ContentLength = r.Descarga.Tamano;
            }
            respuesta.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"" + ReglaMaterialesClub.NombreAscii(r.Nombre) + "\"",
                FileNameStar = r.Nombre
            };
            Request?.RegisterForDispose(r.Descarga);
            return ResponseMessage(respuesta);
        }

        // GET api/Club/Materiales/Miniatura?ruta=2027-02%20Febrero/Marca/foto.jpg&tamano=mediana
        /// <summary>
        /// La miniatura de un material (Carlos 23/12/26; imágenes, vídeos y PDF): la misma ruta y las mismas comprobaciones que Descargar, pero no
        /// cuenta como descarga ni como beneficio. <paramref name="tamano"/>: «pequena» (por defecto) o «mediana»; otro, 400. 404 si no
        /// tiene miniatura, no está entre las suyas o SharePoint no contesta (nunca 500 ni 503); 403 como Descargar.
        /// </summary>
        [HttpGet]
        [Route("api/Club/Materiales/Miniatura")]
        public async Task<IHttpActionResult> GetMiniaturaMaterial(string ruta = null, string tamano = null, string cliente = null,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            IHttpActionResult error = ClienteDeLaApp(cliente, out string pedido);
            if (error != null)
            {
                return error;
            }
            ResultadoMiniaturaMaterialClub r = await Materiales().Miniatura(Empresa(empresa), pedido, ruta, tamano).ConfigureAwait(false);
            if (r.Http != 200)
            {
                return Content((HttpStatusCode)r.Http, r.Mensaje);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(r.Contenido) };
            respuesta.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(r.Mime);
            respuesta.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { Private = true, MaxAge = ServicioMaterialesClub.DURACION_CACHE };
            return ResponseMessage(respuesta);
        }

        // GET api/Club/Materiales/Diagnostico?empresa=1&refrescar=false
        /// <summary>
        /// NestoAPI#918 (22/12/26), Dirección e Informática: estado del permiso de SharePoint, meses encontrados (también los futuros que se
        /// están preparando), carpetas que no casan con ninguna familia (para renombrarlas), lo ignorado y lo que casa. Funciona con el
        /// interruptor apagado. <paramref name="refrescar"/> = true lee SharePoint sin esperar a la caché. Con <paramref name="cliente"/>
        /// (22/12/26, aditivo): lo que ha comprado por familia, el mínimo y qué marcas ve y por qué (Clienta); sin él, como antes.
        /// </summary>
        [HttpGet]
        [Route("api/Club/Materiales/Diagnostico")]
        [ResponseType(typeof(DiagnosticoMaterialesClubDTO))]
        public async Task<IHttpActionResult> GetDiagnosticoMateriales(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, bool refrescar = false,
            string cliente = null)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            return Ok(await Materiales().Diagnostico(Empresa(empresa), refrescar, cliente).ConfigureAwait(false));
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

        // ------------------------------------------------------------------------------------------------ registro de beneficios (10/12/26)

        public const string MENSAJE_SIN_PERMISO_BENEFICIOS = "Solo Dirección, Informática y quienes aprueban el club pueden apuntar o consultar beneficios del club.";
        public const string MENSAJE_SIN_TABLA_BENEFICIOS = "Falta la tabla de beneficios del club (Scripts/Issue918_ClubBeneficios.sql).";

        /// <summary>Apuntan, anulan y consultan: Dirección, Informática y quienes aprueban (Club.AprobadoresCalle / Club.AprobadoresTelefono).</summary>
        private bool GestionaBeneficios(string empresa) => ClienteDelToken == null && VeTodo(empresa);

        /// <summary>El coste para la empresa: solo Dirección e Informática (nunca vendedores ni la app).</summary>
        private bool VeCoste => ClienteDelToken == null && ReglaPermisosClub.EsGestor(User);

        // POST api/Club/Beneficios?ensayo=true   { "Cliente": "12345", "Clave": "PrestamoAparato", "Fecha": "2027-03-03", "Importe": 120, "Detalle": "…", "Referencia": "…" }
        /// <summary>
        /// Apunta a mano un beneficio dado fuera del sistema (préstamo de un aparato, curso de Moodle…). Ensayo por defecto. Valida que la ficha
        /// es socia vigente por EL punto de consulta del club, la clave del catálogo, importe ≥ 0, detalle obligatorio y la fecha. Con la misma
        /// clave y referencia no se duplica (YaRegistrado). 400, 403, 409 (CLUB_NO_VIGENTE, NO_ES_SOCIA), 503 sin tabla.
        /// </summary>
        [HttpPost]
        [Route("api/Club/Beneficios")]
        [ResponseType(typeof(ResultadoBeneficioClubDTO))]
        public IHttpActionResult PostBeneficio([FromBody] PeticionBeneficioClubDTO peticion, bool ensayo = true)
        {
            string empresa = Empresa(peticion?.Empresa);
            if (!GestionaBeneficios(empresa))
            {
                return Content(HttpStatusCode.Forbidden, ClienteDelToken != null ? MENSAJE_CLIENTE_TIENDA : MENSAJE_SIN_PERMISO_BENEFICIOS);
            }
            ResultadoBeneficioClubDTO r = beneficios().Apuntar(peticion, Usuario, ensayo, VeCoste);
            return Content((HttpStatusCode)r.Http, r);
        }

        // DELETE api/Club/Beneficios/15?motivo=Apuntado%20dos%20veces
        /// <summary>Anula (no borra) un beneficio con motivo: deja de contar en «Mi club» y en el resumen y su referencia queda libre.</summary>
        [HttpDelete]
        [Route("api/Club/Beneficios/{id:int}")]
        [ResponseType(typeof(ResultadoBeneficioClubDTO))]
        public IHttpActionResult DeleteBeneficio(int id, string motivo = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (!GestionaBeneficios(Empresa(empresa)))
            {
                return Content(HttpStatusCode.Forbidden, ClienteDelToken != null ? MENSAJE_CLIENTE_TIENDA : MENSAJE_SIN_PERMISO_BENEFICIOS);
            }
            ResultadoBeneficioClubDTO r = beneficios().Anular(id, motivo, Usuario, VeCoste);
            return Content((HttpStatusCode)r.Http, r);
        }

        // GET api/Club/Beneficios?cliente=12345&desde=2027-01-01&hasta=2027-03-31&incluirAnulados=false
        /// <summary>Lo apuntado (por defecto, el año en curso; <paramref name="hasta"/> incluido), de lo más reciente a lo más antiguo, hasta 1.000.</summary>
        [HttpGet]
        [Route("api/Club/Beneficios")]
        [ResponseType(typeof(ListadoBeneficiosClubDTO))]
        public IHttpActionResult GetBeneficios(string cliente = null, DateTime? desde = null, DateTime? hasta = null, bool incluirAnulados = false,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            empresa = Empresa(empresa);
            if (!GestionaBeneficios(empresa))
            {
                return Content(HttpStatusCode.Forbidden, ClienteDelToken != null ? MENSAJE_CLIENTE_TIENDA : MENSAJE_SIN_PERMISO_BENEFICIOS);
            }
            if (desde.HasValue && hasta.HasValue && hasta.Value.Date < desde.Value.Date)
            {
                return BadRequest("La fecha «hasta» no puede ser anterior a «desde».");
            }
            ListadoBeneficiosClubDTO listado;
            try
            {
                listado = beneficios().Listar(empresa, cliente, desde, hasta, incluirAnulados, VeCoste);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} No se han podido leer los beneficios: {ex.Message}", ex));
                return Content(HttpStatusCode.ServiceUnavailable, "No se han podido leer los beneficios del club. Inténtelo de nuevo en unos minutos.");
            }
            return listado == null ? Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_TABLA_BENEFICIOS) : (IHttpActionResult)Ok(listado);
        }

        // GET api/Club/Beneficios/Resumen?desde=2027-01-01&hasta=2027-12-31
        /// <summary>
        /// Para decidir si merece la pena (solo Dirección e Informática): por nivel y por beneficio, tal como estén en los datos, socias que lo
        /// han usado, veces, importe y coste conocido; total por nivel, por miembro y por socia con beneficio, y las compras de 12 meses de la
        /// última foto para comparar. Dos consultas ligeras (registro agrupado y portes de la tienda de las fichas de los miembros).
        /// </summary>
        [HttpGet]
        [Route("api/Club/Beneficios/Resumen")]
        [ResponseType(typeof(ResumenBeneficiosClubDTO))]
        public IHttpActionResult GetResumenBeneficios(DateTime? desde = null, DateTime? hasta = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (ClienteDelToken != null)
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_CLIENTE_TIENDA);
            }
            if (!ReglaPermisosClub.EsGestor(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_GESTION);
            }
            if (desde.HasValue && hasta.HasValue && hasta.Value.Date < desde.Value.Date)
            {
                return BadRequest("La fecha «hasta» no puede ser anterior a «desde».");
            }
            ResumenBeneficiosClubDTO resumen;
            try
            {
                resumen = beneficios().Resumen(Empresa(empresa), desde, hasta);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} No se ha podido calcular el resumen de beneficios: {ex.Message}", ex));
                return Content(HttpStatusCode.ServiceUnavailable, "No se ha podido calcular el resumen de beneficios del club. Inténtelo de nuevo en unos minutos.");
            }
            return resumen == null ? Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_TABLA_BENEFICIOS) : (IHttpActionResult)Ok(resumen);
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
