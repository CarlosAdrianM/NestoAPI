using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Incidencia 1750 (corte 1): la sombra de la adjudicación por antigüedad en la fecha de entrega. Lo apuntado cuando el reparto de un pedido
    /// con la regla de antes (el disponible de todas las sedes) y con la nueva (por antigüedad, como el picking) no coincide, con las dos fechas.
    /// Solo Dirección e Informática (la misma regla que <see cref="FechasEntregaErrorController"/>). Solo lectura.
    /// </summary>
    [Authorize]
    public class FechasEntregaAdjudicacionSombraController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden ver la sombra de la adjudicación por antigüedad.";
        public const int DIAS_MAXIMOS = 92;

        private readonly IRepositorioSombraAdjudicacion repositorio;
        private readonly Func<ModoAdjudicacionPorAntiguedad> modo;

        public FechasEntregaAdjudicacionSombraController() : this(new RepositorioSombraAdjudicacion(), InterruptorAdjudicacionPorAntiguedad.Modo)
        {
        }

        internal FechasEntregaAdjudicacionSombraController(IRepositorioSombraAdjudicacion repositorio, Func<ModoAdjudicacionPorAntiguedad> modo)
        {
            this.repositorio = repositorio;
            this.modo = modo;
        }

        // GET api/PedidosVenta/FechasEntrega/AdjudicacionSombra?desde=2026-12-22&hasta=2026-12-29&pedido=933092
        /// <summary>
        /// Las diferencias apuntadas entre dos días (por defecto, los últimos 7; como mucho 92), opcionalmente de un pedido, con el modo del
        /// interruptor, cuántas cambian la fecha y en qué sentido. Sin el script de la tabla: vacío y TablaDisponible = false.
        /// </summary>
        [HttpGet]
        [Route("api/PedidosVenta/FechasEntrega/AdjudicacionSombra")]
        [ResponseType(typeof(SombraAdjudicacionDTO))]
        public async Task<IHttpActionResult> GetSombra(DateTime? desde = null, DateTime? hasta = null, int? pedido = null)
        {
            if (!FechasEntregaErrorController.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            DateTime fin = (hasta ?? DateTime.Today).Date;
            DateTime inicio = (desde ?? fin.AddDays(-6)).Date;
            if (inicio > fin)
            {
                return BadRequest("La fecha «desde» no puede ser posterior a «hasta».");
            }
            if ((fin - inicio).TotalDays > DIAS_MAXIMOS)
            {
                return BadRequest($"Pida como mucho {DIAS_MAXIMOS} días de una vez.");
            }
            bool tabla = repositorio.TablaDisponible();
            List<FilaSombraAdjudicacionDTO> filas = tabla
                ? await repositorio.ListarAsync(inicio, fin, pedido).ConfigureAwait(false)
                : new List<FilaSombraAdjudicacionDTO>();
            return Ok(ReglaSombraAdjudicacion.Resumir(filas, modo(), tabla, inicio, fin));
        }
    }
}
