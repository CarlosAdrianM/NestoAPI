using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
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
    /// <summary>
    /// NestoAPI#693: los pedidos con la fecha prometida en riesgo (lo registrado sin resolver), para la pantalla del corte 2
    /// (Nesto y NestoApp). Controlador propio para no tocar PedidosVentaController.
    /// </summary>
    [Authorize]
    public class PedidosVentaPromesaRiesgoController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo puede ver los pedidos de su vendedor o de los vendedores de su equipo.";

        private readonly NVEntities db;
        private readonly IRepositorioPromesaRiesgo repositorio;
        private readonly IServicioVendedoresVisibles visibles;
        private readonly IServicioVendedores vendedores;

        public PedidosVentaPromesaRiesgoController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            repositorio = new RepositorioPromesaRiesgo();
            vendedores = new ServicioVendedores();
            visibles = new ServicioVendedoresVisibles(db, vendedores);
        }

        internal PedidosVentaPromesaRiesgoController(IRepositorioPromesaRiesgo repositorio, IServicioVendedoresVisibles visibles, IServicioVendedores vendedores)
        {
            this.repositorio = repositorio;
            this.visibles = visibles;
            this.vendedores = vendedores;
        }

        /// <summary>Carlos (28/10/26): lo que recibe el usuario (parámetro AvisosPedidosEnRiesgo). Sustituibles en los tests.</summary>
        internal Func<string, string> LeerPreferencia { get; set; }
        internal Func<string, string, string> GuardarPreferencia { get; set; }
        /// <summary>Sugerencia 1585 (03/12/26): de qué pedidos (parámetro AvisosPedidosEnRiesgoAlcance). Sustituibles en los tests.</summary>
        internal Func<string, string> LeerAlcance { get; set; }
        internal Func<string, string, string> GuardarAlcance { get; set; }

        // GET api/PedidosVenta/PromesaEnRiesgo/Avisos
        /// <summary>Qué avisos de pedidos en riesgo recibe el usuario (Todo | SoloCorreo | SoloCampana | Nada) y las opciones.</summary>
        [HttpGet]
        [Route("api/PedidosVenta/PromesaEnRiesgo/Avisos")]
        [ResponseType(typeof(AvisosPromesaRiesgoDTO))]
        public IHttpActionResult GetAvisos()
        {
            string usuario = User?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return Unauthorized();
            }
            Func<string, string> leer = LeerPreferencia ?? (u => PreferenciaAvisosPromesaRiesgo.Leer(db, u));
            Func<string, string> leerAlcance = LeerAlcance ?? (u => AlcanceAvisosPromesaRiesgo.Leer(db, u));
            return Ok(AvisosPromesaRiesgoDTO.De(leer(usuario), leerAlcance(usuario)));
        }

        // PUT api/PedidosVenta/PromesaEnRiesgo/Avisos   { "Valor": "SoloCorreo" }  y/o  { "Alcance": "SoloMios" }
        /// <summary>
        /// Cambia lo que recibe el usuario. 400 si el valor no es uno de los cuatro. Sugerencia 1585 (03/12/26): «Alcance» (Todos | SoloMios),
        /// independiente; cada campo es opcional (el que no viene no se toca), pero tiene que venir alguno.
        /// </summary>
        [HttpPut]
        [Route("api/PedidosVenta/PromesaEnRiesgo/Avisos")]
        [ResponseType(typeof(AvisosPromesaRiesgoDTO))]
        public IHttpActionResult PutAvisos([FromBody] AvisosPromesaRiesgoDTO peticion)
        {
            string usuario = User?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return Unauthorized();
            }
            bool conValor = !string.IsNullOrWhiteSpace(peticion?.Valor);
            bool conAlcance = !string.IsNullOrWhiteSpace(peticion?.Alcance);
            if (!conAlcance && !PreferenciaAvisosPromesaRiesgo.EsValido(peticion?.Valor) || conValor && !PreferenciaAvisosPromesaRiesgo.EsValido(peticion.Valor))
            {
                return BadRequest($"El valor tiene que ser uno de: {string.Join(", ", PreferenciaAvisosPromesaRiesgo.OPCIONES)}.");
            }
            if (conAlcance && !AlcanceAvisosPromesaRiesgo.EsValido(peticion.Alcance))
            {
                return BadRequest($"El alcance tiene que ser uno de: {string.Join(", ", AlcanceAvisosPromesaRiesgo.OPCIONES)}.");
            }
            Func<string, string, string> guardar = GuardarPreferencia ?? ((u, v) => PreferenciaAvisosPromesaRiesgo.Guardar(db, u, v));
            Func<string, string> leer = LeerPreferencia ?? (u => PreferenciaAvisosPromesaRiesgo.Leer(db, u));
            Func<string, string, string> guardarAlcance = GuardarAlcance ?? ((u, v) => AlcanceAvisosPromesaRiesgo.Guardar(db, u, v));
            Func<string, string> leerAlcance = LeerAlcance ?? (u => AlcanceAvisosPromesaRiesgo.Leer(db, u));
            string valor = conValor ? guardar(usuario, peticion.Valor) : leer(usuario);
            string alcance = conAlcance ? guardarAlcance(usuario, peticion.Alcance) : leerAlcance(usuario);
            return Ok(AvisosPromesaRiesgoDTO.De(valor, alcance));
        }

        // GET api/PedidosVenta/PromesaEnRiesgo?empresa=1&vendedor=JGP&resueltos=true
        /// <summary>
        /// NestoAPI#693: los pedidos registrados en PedidosPromesaRiesgo sin resolver y con algo pendiente, de la fecha prometida
        /// más próxima a la más lejana. Como los demás listados de pedidos del vendedor: con <paramref name="vendedor"/>, los
        /// suyos y, si es jefe de equipo, los de su equipo (403 si el usuario no puede verlo); sin vendedor, Dirección ve todos y
        /// el resto, los de su vendedor y su equipo. Cuenta el vendedor de la cabecera y el de peluquería del pedido. Lista vacía
        /// si aún no se ha lanzado Scripts/Issue693_PedidosPromesaRiesgo.sql. Nesto#546: con <paramref name="resueltos"/>,
        /// detrás van también los resueltos de los últimos <see cref="RepositorioPromesaRiesgo.DIAS_RESUELTOS"/> días (mismas
        /// reglas de visibilidad), para el filtro «Resueltos» de la pantalla.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/PromesaEnRiesgo")]
        [ResponseType(typeof(List<PedidoPromesaRiesgoDTO>))]
        public async Task<IHttpActionResult> GetPromesaEnRiesgo(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string vendedor = null, bool resueltos = false)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            if ((User?.Identity as ClaimsIdentity)?.FindFirst("cliente") != null)
            {
                return Prohibido();
            }

            HashSet<string> filtro;
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                if (!await visibles.PuedeVer(User, empresa, vendedor).ConfigureAwait(false))
                {
                    return Prohibido();
                }
                List<string> equipo = await vendedores.VendedoresEquipoString(empresa, vendedor.Trim()).ConfigureAwait(false) ?? new List<string>();
                filtro = new HashSet<string>(equipo.Select(v => v?.Trim()).Where(v => !string.IsNullOrEmpty(v)), StringComparer.OrdinalIgnoreCase)
                {
                    vendedor.Trim()
                };
            }
            else if (ServicioVendedoresVisibles.EsDireccion(User))
            {
                filtro = null;
            }
            else
            {
                List<VendedorVisibleDTO> suyos = await visibles.LeerVisibles(User, empresa).ConfigureAwait(false) ?? new List<VendedorVisibleDTO>();
                filtro = new HashSet<string>(suyos.Select(v => v.Vendedor?.Trim()).Where(v => !string.IsNullOrEmpty(v)), StringComparer.OrdinalIgnoreCase);
            }

            if (filtro != null && !filtro.Any())
            {
                return Ok(new List<PedidoPromesaRiesgoDTO>());
            }
            if (!repositorio.TablaExiste())
            {
                return Ok(new List<PedidoPromesaRiesgoDTO>());
            }
            List<RiesgoPromesaListado> filas = await repositorio.LeerListado(empresa, resueltos).ConfigureAwait(false) ?? new List<RiesgoPromesaListado>();
            List<PedidoPromesaRiesgoDTO> lista = Filtrar(filas, filtro).Select(PedidoPromesaRiesgoDTO.De).ToList();
            // NestoAPI#925: el tipo de las notas, una lectura para todas (los que no son nota ni se preguntan)
            Infraestructure.NotasEntrega.TipoNotaEntregaListas.Rellenar(db, lista, p => p.Empresa, p => p.Pedido, p => p.NotaEntrega,
                (p, t) => p.TipoNotaEntrega = t);
            return Ok(lista);
        }

        /// <summary>Con <paramref name="vendedores"/> null, todos; si no, los del vendedor de la cabecera o el de peluquería.</summary>
        internal static IEnumerable<RiesgoPromesaListado> Filtrar(IEnumerable<RiesgoPromesaListado> filas, ISet<string> vendedores)
        {
            return (filas ?? Enumerable.Empty<RiesgoPromesaListado>())
                .Where(f => vendedores == null
                    || (!string.IsNullOrWhiteSpace(f.Vendedor) && vendedores.Contains(f.Vendedor.Trim()))
                    || (!string.IsNullOrWhiteSpace(f.VendedorPeluqueria) && vendedores.Contains(f.VendedorPeluqueria.Trim())));
        }

        private IHttpActionResult Prohibido() =>
            ResponseMessage(Request != null
                ? Request.CreateErrorResponse(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO)
                : new HttpResponseMessage(HttpStatusCode.Forbidden));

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
