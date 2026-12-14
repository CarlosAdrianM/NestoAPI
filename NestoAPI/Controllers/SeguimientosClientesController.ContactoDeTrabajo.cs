using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Vendedores;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Sugerencia 1610 (jefe de ventas; Carlos 04/12/26): antes de guardar un rapport NUEVO, Nesto pregunta en qué contacto «de trabajo»
    /// se registra. El guardado no cambia: Nesto manda el contacto elegido como siempre. LA REGLA: <see cref="ReglaContactoDeTrabajo"/>.
    /// </summary>
    public partial class SeguimientosClientesController
    {
        // GET api/SeguimientosClientes/ContactoDeTrabajo?empresa=1&cliente=39617&contacto=1
        /// <summary>
        /// { Accion: Nada | Proponer | Elegir | Avisar, Contactos: [{ Contacto, Nombre, Direccion, Estado, Vendedor }], ContactoActual,
        /// EstadoDeTrabajo, Mensaje } para el usuario del TOKEN (su vendedor y su Vendedores.Estado: 0 calle → contactos en estado 0;
        /// 9 teléfono → en estado 9; cualquier otro, Nada). Solo lectura. 400 si falta un parámetro; 404 si el contacto no existe.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/SeguimientosClientes/ContactoDeTrabajo")]
        [ResponseType(typeof(RespuestaContactoDeTrabajo))]
        public async Task<IHttpActionResult> GetContactoDeTrabajo(string empresa = null, string cliente = null, string contacto = null)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente) || contacto == null)
            {
                return BadRequest("Indique la empresa, el cliente y el contacto.");
            }
            RespuestaContactoDeTrabajo respuesta = await ContactoDeTrabajo.Calcular(User, empresa.Trim(), cliente.Trim(), contacto.Trim()).ConfigureAwait(false);
            if (respuesta == null)
            {
                return Content(HttpStatusCode.NotFound, $"No existe el cliente {empresa.Trim()}/{cliente.Trim()}/{contacto.Trim()}");
            }
            return Ok(respuesta);
        }

        /// <summary>Sugerencia 1610 (sustituible en los tests).</summary>
        internal ServicioContactoDeTrabajo ContactoDeTrabajo
        {
            get => contactoDeTrabajo ?? (contactoDeTrabajo = new ServicioContactoDeTrabajo(
                new ServicioPermisosPedido(db, new ServicioVendedores()).Usuario,
                (empresa, cliente, vendedor) => ServicioContactoDeTrabajo.LeerDeBD(db, empresa, cliente, vendedor)));
            set => contactoDeTrabajo = value;
        }
        private ServicioContactoDeTrabajo contactoDeTrabajo;
    }
}
