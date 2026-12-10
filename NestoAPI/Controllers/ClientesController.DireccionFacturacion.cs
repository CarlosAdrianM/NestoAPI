using NestoAPI.Infraestructure.Clientes;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Sugerencia 1518 (Carlos 10/12/26): cambiar la dirección de facturación (ClientePrincipal) de un cliente desde Nesto nuevo, lo que hasta hoy
    /// solo hacía el icono de los contactos de Nesto viejo. LA REGLA: <see cref="ReglaDireccionFacturacion"/>; el servicio,
    /// <see cref="ServicioDireccionFacturacion"/>. Solo Administración, Dirección e Informática.
    /// </summary>
    public partial class ClientesController
    {
        /// <summary>Sustituible en los tests.</summary>
        internal IRepositorioDireccionFacturacion RepositorioDireccionFacturacion { get; set; } = new RepositorioDireccionFacturacion();

        // GET api/Clientes/DireccionFacturacion/PuedeCambiar
        /// <summary>Si quien llama puede cambiar la dirección de facturación (Nesto enseña el botón según esto) y, si no, por qué.</summary>
        [HttpGet]
        [Authorize]
        [Route("api/Clientes/DireccionFacturacion/PuedeCambiar")]
        [ResponseType(typeof(PermisoDireccionFacturacionDTO))]
        public IHttpActionResult GetPuedeCambiarDireccionFacturacion()
        {
            return Ok(ServicioDireccionFacturacion.Permiso(User));
        }

        // POST api/Clientes/1/42143/DireccionFacturacion?ensayo=true   { "Contacto": "1" }
        /// <summary>
        /// El contacto pasa a ser la dirección de facturación (ClientePrincipal = 1) y la(s) que lo eran dejan de serlo, en una transacción con
        /// rastro en Modificaciones (Tabla ClienteDireccionFacturacion) y publicando a Odoo. Con <paramref name="ensayo"/> (por defecto) no escribe:
        /// dice qué cambiaría. Ya lo era (sola) → 200 con HayCambios false. 403 sin permiso, 404 cliente o contacto, 400 contacto anulado.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Clientes/{empresa}/{cliente}/DireccionFacturacion")]
        [ResponseType(typeof(ResultadoDireccionFacturacionDTO))]
        public async Task<IHttpActionResult> PostDireccionFacturacion(string empresa, string cliente, [FromBody] PeticionDireccionFacturacionDTO peticion, bool ensayo = true)
        {
            return TraducirCondiciones(await new ServicioDireccionFacturacion(RepositorioDireccionFacturacion)
                .Cambiar(empresa, cliente, peticion, ensayo, User, PublicarCliente ?? PublicarClienteTrasCopia).ConfigureAwait(true));
        }
    }
}
