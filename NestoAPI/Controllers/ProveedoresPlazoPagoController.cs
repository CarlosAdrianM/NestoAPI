using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosCompra.PlazoLegalPago;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>NestoAPI#923 (épica #919): el indicador del plazo de pago a proveedores. Solo lectura.</summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class ProveedoresPlazoPagoController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección, Administración o Informática pueden ver el plazo de pago a proveedores.";

        private readonly Func<ServicioPlazoPagoProveedores> crearServicio;

        public ProveedoresPlazoPagoController()
            : this(() => new ServicioPlazoPagoProveedores(LectorPlazoPagoProveedoresSql.DesdeConfiguracion()))
        {
        }

        internal ProveedoresPlazoPagoController(Func<ServicioPlazoPagoProveedores> crearServicio)
        {
            this.crearServicio = crearServicio ?? throw new ArgumentNullException(nameof(crearServicio));
        }

        internal static bool PuedeVer(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION));

        // GET api/Proveedores/PlazoPago?empresa=1&desde=2027-01-01&hasta=2027-12-31&detalle=true&criterio=FacturaTodos
        /// <summary>
        /// El % de facturas PAGADAS en el periodo a 60 días o menos, con los cuatro criterios y cuál sale mejor. Sin fechas, lo que va del año.
        /// Con <paramref name="detalle"/>, las facturas y el resumen por proveedor con <paramref name="criterio"/> (sin él, el mejor).
        /// </summary>
        [HttpGet]
        [Route("api/Proveedores/PlazoPago")]
        [ResponseType(typeof(PlazoPagoProveedoresDTO))]
        public async Task<IHttpActionResult> GetPlazoPago(string empresa = null, DateTime? desde = null, DateTime? hasta = null, bool detalle = false, string criterio = null)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            (PlazoPagoProveedoresDTO resultado, string error) = await crearServicio().Calcular(empresa, desde, hasta, detalle, criterio).ConfigureAwait(false);
            return error != null ? (IHttpActionResult)BadRequest(error) : Ok(resultado);
        }
    }
}
