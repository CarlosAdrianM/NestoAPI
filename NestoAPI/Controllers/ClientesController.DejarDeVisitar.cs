using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models.Clientes;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Sugerencia 752 (Alberto Sancho) y caso del 39617 (11/12/26; Carlos 14/12/26): «Quitar de mi listado» con más contactos de la misma
    /// ficha. Nunca se quitan solos: Nesto pregunta con la lista de este GET y, si el usuario dice que sí, los manda en
    /// <see cref="ClienteCrear.OtrosContactos"/> del PUT api/Clientes/DejarDeVisitar. LA REGLA: <see cref="ReglaOtrosContactosDejarDeVisitar"/>;
    /// el servicio, <see cref="Infraestructure.Clientes.ServicioDejarDeVisitar"/>.
    /// </summary>
    public partial class ClientesController
    {
        private IServicioDejarDeVisitar servicioDejarDeVisitar;

        /// <summary>Sustituible en los tests.</summary>
        internal IServicioDejarDeVisitar ServicioDejarDeVisitar
        {
            get => servicioDejarDeVisitar ?? (servicioDejarDeVisitar = new ServicioDejarDeVisitar(db, _gestorClientes));
            set => servicioDejarDeVisitar = value;
        }

        /// <summary>Si el PUT trae otros contactos (alguno no vacío). Sin ellos, el PUT es exactamente el de siempre.</summary>
        internal static bool PideOtrosContactos(ClienteCrear cliente)
        {
            return cliente?.OtrosContactos != null && cliente.OtrosContactos.Any(c => !string.IsNullOrWhiteSpace(c));
        }

        // GET api/Clientes/DejarDeVisitar/OtrosContactos?empresa=1&cliente=39617&contacto=1&vendedor=DLO
        /// <summary>
        /// Los OTROS contactos del cliente que lleva el mismo vendedor (en la ficha o en peluquería) y que quedarían con él al quitar el del
        /// rapport: [{ Contacto, Nombre, Direccion }]. Lista vacía si no hay más o si el vendedor no lleva el del rapport (el PUT no quitaría
        /// nada). Sin anulados ni estado 7. 400 si falta algún parámetro; 404 si el contacto del rapport no existe.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Clientes/DejarDeVisitar/OtrosContactos")]
        [ResponseType(typeof(List<OtroContactoDejarDeVisitarDTO>))]
        public async Task<IHttpActionResult> GetOtrosContactosDejarDeVisitar(string empresa = null, string cliente = null, string contacto = null, string vendedor = null)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente) || contacto == null || string.IsNullOrWhiteSpace(vendedor))
            {
                return BadRequest("Indique la empresa, el cliente, el contacto y el vendedor.");
            }
            List<OtroContactoDejarDeVisitarDTO> otros = await ServicioDejarDeVisitar.OtrosContactos(empresa.Trim(), cliente.Trim(), contacto.Trim(), vendedor.Trim()).ConfigureAwait(true);
            if (otros == null)
            {
                return Content(HttpStatusCode.NotFound, $"No existe el cliente {empresa.Trim()}/{cliente.Trim()}/{contacto.Trim()}");
            }
            return Ok(otros);
        }
    }
}
