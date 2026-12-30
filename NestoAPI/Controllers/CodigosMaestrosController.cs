using NestoAPI.Infraestructure.Maestros;
using NestoAPI.Infraestructure.Seguridad;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Nesto#669: los códigos de las tablas maestras (centros de coste, delegaciones, departamentos, formas de venta y de pago, vendedores…)
    /// para elegirlos o comprobarlos en las ventanas de Nesto. Solo empleados.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    [RoutePrefix("api/CodigosMaestros")]
    public class CodigosMaestrosController : ApiController
    {
        private readonly IServicioCodigosMaestros servicio;

        public CodigosMaestrosController() : this(new ServicioCodigosMaestros())
        {
        }

        internal CodigosMaestrosController(IServicioCodigosMaestros servicio)
        {
            this.servicio = servicio;
        }

        /// <summary>
        /// GET api/CodigosMaestros?empresa=1&amp;campos=CentroCoste,Delegacion,Departamento. Los campos que no están en el catálogo
        /// (<see cref="ReglaCodigosMaestros.CAMPOS"/>) van en NoConocidos, con 200; sin empresa o sin campos, 400.
        /// </summary>
        [HttpGet, Route("")]
        [ResponseType(typeof(CodigosMaestrosDTO))]
        public async Task<IHttpActionResult> GetCodigosMaestros(string empresa = null, string campos = null)
        {
            string motivo = ReglaCodigosMaestros.MotivoPeticionNoValida(empresa, campos);
            return motivo != null
                ? BadRequest(motivo)
                : (IHttpActionResult)Ok(await servicio.Leer(empresa, campos).ConfigureAwait(false));
        }
    }
}
