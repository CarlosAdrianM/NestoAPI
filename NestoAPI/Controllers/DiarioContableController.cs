using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad.Diario;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Nesto#669: la ventana «Diario» de Nesto (asientos manuales; sustituye a «Diario Contable» de Nesto viejo). Todo menos PuedeUsar es
    /// solo para quien tiene el permiso (<see cref="PermisoDiarioContable"/>). Los errores previsibles, { error: { code, message } } de usted.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    [RoutePrefix("api/DiarioContable")]
    public class DiarioContableController : ApiController
    {
        private readonly IServicioDiarioContable servicio;

        public DiarioContableController() : this(new ServicioDiarioContable())
        {
        }

        internal DiarioContableController(IServicioDiarioContable servicio)
        {
            this.servicio = servicio;
        }

        internal Func<string, string> LeerParametroPropio { get; set; } = PermisoDiarioContable.LeerParametroPropio;

        private bool Puede() => PermisoDiarioContable.PuedeUsar(User, LeerParametroPropio);

        private string Usuario() => UsuarioAuditoriaHelper.Resolver(User, null);

        private async Task<IHttpActionResult> SiPuede<T>(Func<Task<T>> accion) => Puede()
            ? Ok(await accion().ConfigureAwait(false))
            : (IHttpActionResult)Content(HttpStatusCode.Forbidden, PermisoDiarioContable.MENSAJE_SIN_PERMISO);

        [HttpGet, Route("PuedeUsar")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeUsar() => Ok(Puede());

        /// <summary>Los diarios de la empresa sin los anulados, con sus marcas Predefinido, Caja y Sistema.</summary>
        [HttpGet, Route("Diarios")]
        [ResponseType(typeof(List<DiarioContableDTO>))]
        public Task<IHttpActionResult> GetDiarios(string empresa) => SiPuede(() => servicio.LeerDiarios(empresa));

        [HttpGet, Route("Lineas")]
        [ResponseType(typeof(List<LineaDiarioDTO>))]
        public Task<IHttpActionResult> GetLineas(string empresa, string diario) => SiPuede(() => servicio.LeerLineas(empresa, diario));

        [HttpPost, Route("Lineas")]
        [ResponseType(typeof(LineaDiarioDTO))]
        public Task<IHttpActionResult> PostLinea([FromBody] LineaDiarioDTO linea) => SiPuede(() => servicio.CrearLinea(linea, Usuario()));

        [HttpPut, Route("Lineas/{numeroOrden:int}")]
        [ResponseType(typeof(LineaDiarioDTO))]
        public Task<IHttpActionResult> PutLinea(int numeroOrden, [FromBody] LineaDiarioDTO linea)
            => SiPuede(() => servicio.ModificarLinea(numeroOrden, linea, Usuario()));

        [HttpDelete, Route("Lineas/{numeroOrden:int}")]
        [ResponseType(typeof(bool))]
        public Task<IHttpActionResult> DeleteLinea(int numeroOrden, string empresa) => SiPuede(async () =>
        {
            await servicio.BorrarLinea(empresa, numeroOrden).ConfigureAwait(false);
            return true;
        });

        /// <summary>El nombre y el estado de varias cuentas, clientes o proveedores de una vez (al teclear una o al pegar de Excel).</summary>
        [HttpPost, Route("Cuentas")]
        [ResponseType(typeof(List<CuentaDiarioDTO>))]
        public Task<IHttpActionResult> PostCuentas([FromBody] PeticionCuentasDiario peticion) => SiPuede(() => servicio.LeerCuentas(peticion));

        /// <summary>
        /// Valida (Ensayo, por defecto) o contabiliza el diario entero. El ensayo siempre es 200 con lo que haya que corregir; si se pide
        /// contabilizar y no se puede, 409 con el mismo cuerpo y no se contabiliza nada.
        /// </summary>
        [HttpPost, Route("Contabilizar")]
        [ResponseType(typeof(ResultadoContabilizarDiario))]
        public async Task<IHttpActionResult> PostContabilizar([FromBody] PeticionContabilizarDiario peticion)
        {
            if (!Puede())
            {
                return Content(HttpStatusCode.Forbidden, PermisoDiarioContable.MENSAJE_SIN_PERMISO);
            }
            if (string.IsNullOrWhiteSpace(peticion?.Empresa) || string.IsNullOrWhiteSpace(peticion.Diario))
            {
                return BadRequest("Indique la empresa y el diario que quiere contabilizar.");
            }
            ResultadoContabilizarDiario resultado = await servicio.Contabilizar(peticion, Usuario()).ConfigureAwait(false);
            return !peticion.Ensayo && !resultado.Contabilizado
                ? Content(HttpStatusCode.Conflict, resultado)
                : (IHttpActionResult)Ok(resultado);
        }
    }
}
