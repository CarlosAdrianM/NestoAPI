using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models.Facturas;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Controllers
{
    public class AlbaranesVentaController : ApiController
    {
        private readonly IGestorAlbaranesVenta _gestor;
        public readonly IServicioAlbaranesVenta _servicio;
        private readonly IServicioFacturas _servicioFacturas;
        private readonly IGestorFacturas _gestorFacturas;

        public AlbaranesVentaController(IGestorAlbaranesVenta gestor, IServicioAlbaranesVenta servicio)
        {
            _gestor = gestor;
            _servicio = servicio;
            _servicioFacturas = new ServicioFacturas();
            _gestorFacturas = new GestorFacturas(_servicioFacturas);
        }

        // GET api/AlbaranesVenta
        // Auditoría de seguridad (26/11/26): [Authorize]; su único llamante (Nesto, PedidoVentaService.CargarAlbaran) manda el token.
        [HttpGet]
        [Authorize]
        public async Task<HttpResponseMessage> GetAlbaran(string empresa, int numeroAlbaran, bool papelConMembrete = false, bool mostrarImagenes = false)
        {
            // 25/11/26: LA REGLA de los documentos que no salen (empresa espejo o albarán de un pedido con IVA NULL)
            try
            {
                new ComprobadorDocumentoDescargable(_servicioFacturas).ComprobarAlbaran(empresa, numeroAlbaran);
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent(ex.Message),
                    ReasonPhrase = "Documento no descargable"
                };
            }

            FacturaLookup albaran = new FacturaLookup { Empresa = empresa, Factura = numeroAlbaran.ToString() };
            List<FacturaLookup> lista = new List<FacturaLookup>
            {
                albaran
            };
            List<Factura> albaranes = _gestorFacturas.LeerAlbaranes(lista);

            var result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = _gestorFacturas.FacturasEnPDF(albaranes, papelConMembrete, User.Identity.Name, mostrarImagenes)
            };
            result.Content.Headers.ContentType =
                new MediaTypeHeaderValue("application/pdf");

            return result;
        }

        [HttpPost]
        [Route("api/AlbaranesVenta/CrearAlbaran")]
        public async Task<IHttpActionResult> CrearAlbaran([FromBody] dynamic parametros)
        {
            string empresa = parametros.Empresa;
            int pedido = parametros.Pedido;
            string usuario = parametros.Usuario;
            if (empresa == null)
            {
                return BadRequest("No se ha especificado la empresa");
            }
            if (pedido == 0)
            {
                return BadRequest("No se ha especificado el pedido");
            }
            try
            {
                int albaran = await _gestor.CrearAlbaran(empresa, pedido, usuario);
                return Ok(albaran);
            }
            catch (Infraestructure.Exceptions.NestoBusinessException)
            {
                // Nesto#508 (faltas de Ariadna sin quitar…): lo formatea GlobalExceptionFilter con su código y su
                // mensaje, para que Nesto lo enseñe tal cual.
                throw;
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter. El texto completo, aquí.
                // Novedad 1678 (14/12/26): al usuario, sin el ruido del procedimiento («recuento de transacciones…», «Correo (Id.:
                // …) en cola», líneas repetidas) y, si es stock negativo, una frase con los productos. Mismo 500 y misma forma del
                // JSON (ExceptionMessage), sin la cadena de InnerException que Nesto pegaría línea a línea.
                string mensaje = MensajesErrorSql.MensajeAlbaranVenta(pedido, ex);
                string guia = MensajesErrorSql.EsStockNegativo(ex) ? await GuiaSinStockTienda(empresa, pedido).ConfigureAwait(false) : null;
                return InternalServerError(new System.Exception(guia == null ? mensaje : mensaje + " " + guia));
            }
        }

        /// <summary>La lectura de la cabecera y las líneas, solo cuando falla por stock negativo (sustituible en los tests).</summary>
        internal System.Func<string, int, Task<PedidoRecogerTienda>> LeerPedido { get; set; } = (empresa, pedido) => new RepositorioRecogerTienda().LeerPedido(empresa, pedido);

        /// <summary>Pedido 933820 (23/12/26): qué hacer si es de tienda con «Todo ahora». Si no se puede leer, el mensaje de siempre.</summary>
        private async Task<string> GuiaSinStockTienda(string empresa, int pedido)
        {
            try
            {
                return ReglaAlbaranSinStockTienda.Guia(await LeerPedido(empresa, pedido).ConfigureAwait(false));
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(new System.Exception($"No se ha podido leer el pedido {pedido} para decir qué hacer sin stock: {ex.Message}", ex));
                return null;
            }
        }
    }
}
