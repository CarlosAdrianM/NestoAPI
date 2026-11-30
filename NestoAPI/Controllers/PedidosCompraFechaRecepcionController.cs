using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosCompra;
using System;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#857 (Carlos 30/11/26: «Añadir la llamada a la API»): corregir A MANO la fecha de recepción de un pedido de compra. Hasta
    /// ahora solo la cambiaban los correos de seguimiento (#857) y el job de vencidas (#865); el PUT de api/PedidosCompra solo la pone al
    /// enviar el pedido. Aparte de PedidosCompraController para poder probarlo sin BD.
    /// </summary>
    public class PedidosCompraFechaRecepcionController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Compras, Dirección o Informática pueden cambiar a mano la fecha de recepción de un pedido de compra.";
        private const string USUARIO_ELMAH = "Sistema (fecha de recepción a mano)";

        private readonly Func<ServicioFechaRecepcionManual> crearServicio;

        public PedidosCompraFechaRecepcionController()
            : this(() => new ServicioFechaRecepcionManual(new RepositorioFechaRecepcionManualSql(),
                () => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()).Date,
                registrar: ex => ElmahHelper.Log(ex, USUARIO_ELMAH)))
        {
        }

        internal PedidosCompraFechaRecepcionController(Func<ServicioFechaRecepcionManual> crearServicio)
        {
            this.crearServicio = crearServicio ?? throw new ArgumentNullException(nameof(crearServicio));
        }

        /// <summary>Los mismos grupos que asignan los correos de seguimiento de compras (<see cref="ComprasAgenciasEntradaController.PuedeVer"/>).</summary>
        internal static bool PuedeCambiar(IPrincipal usuario) => ComprasAgenciasEntradaController.PuedeVer(usuario);

        // PUT api/PedidosCompra/1/220956/FechaRecepcion   { "Fecha": "2026-11-30", "Lineas": [1, 2], "Motivo": "...", "Ensayo": true }
        /// <summary>
        /// Pone <c>Fecha</c> en las líneas pendientes de recibir del pedido (las de <c>Lineas</c>, o todas). 200 con lo cambiado y lo no tocado
        /// (también si no hay nada que cambiar); 400 si falta la fecha o el motivo, la fecha es anterior a hoy o está a más de un año; 403 si no es
        /// de Compras, Dirección o Informática; 404 si el pedido no existe. Con <c>Ensayo</c> no escribe nada.
        /// </summary>
        [HttpPut]
        [Authorize]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/FechaRecepcion")]
        [ResponseType(typeof(RespuestaFechaRecepcionCompraDTO))]
        public async Task<IHttpActionResult> PutFechaRecepcion(string empresa, int pedido, [FromBody] PeticionFechaRecepcionCompraDTO peticion)
        {
            if (!PuedeCambiar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            ResultadoFechaRecepcionManual resultado = await crearServicio().Cambiar(empresa, pedido, peticion, usuario).ConfigureAwait(false);
            switch (resultado.Codigo)
            {
                case CodigoFechaRecepcionManual.Invalida:
                    return Content(HttpStatusCode.BadRequest, resultado.Mensaje);
                case CodigoFechaRecepcionManual.NoExiste:
                    return Content(HttpStatusCode.NotFound, resultado.Mensaje);
                default:
                    return Ok(resultado.Respuesta);
            }
        }
    }
}
