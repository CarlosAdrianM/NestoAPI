using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Los ejemplos de preguntas para el texto de fondo del buscador (Carlos 30/12/26; docs/claude/buscador.md).</summary>
    public partial class BuscadorAsesorController
    {
        /// <summary>El servicio de los ejemplos (sustituible en las pruebas).</summary>
        internal Func<ServicioEjemplosAsesor> Ejemplos { get; set; } =
            () => new ServicioEjemplosAsesor(() => RepositorioJuegoAsesorSql.DesdeConfiguracion());

        // GET api/Buscador/Asesor/Ejemplos?maximo=20
        /// <summary>
        /// Preguntas reales al azar. SIEMPRE 200: quien no puede usar el asesor (y cualquier cliente de la tienda) recibe la lista vacía, y
        /// sin tablas o si falla la lectura también, para que el buscador no falle nunca por esto.
        /// </summary>
        [HttpGet]
        [Route("api/Buscador/Asesor/Ejemplos")]
        [ResponseType(typeof(EjemplosAsesorDTO))]
        [AbiertoAClientesTienda]
        public async Task<IHttpActionResult> GetEjemplos(int? maximo = null)
        {
            try
            {
                return Ok(!EsTokenTienda && Puede().Puede
                    ? await Ejemplos().EjemplosAsync(maximo).ConfigureAwait(false)
                    : new EjemplosAsesorDTO());
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] Ejemplos: " + ex.Message, ex));
                return Ok(new EjemplosAsesorDTO());
            }
        }
    }
}
