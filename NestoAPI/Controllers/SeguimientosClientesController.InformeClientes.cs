using Hangfire;
using NestoAPI.Infraestructure.Rapports;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Sugerencia 1795 (Sancho; Carlos 28/12/26): el informe completo de clientes. LA REGLA: <see cref="ReglaInformeClientes"/>.</summary>
    public partial class SeguimientosClientesController
    {
        // POST api/SeguimientosClientes/InformeClientes/Correo?vendedor=&desde=2026-01-01&hasta=2026-12-29
        /// <summary>
        /// Encola el informe y contesta 202 con <see cref="InformeClientesPedidoDTO"/>: el Excel llega ADJUNTO al CorreoDefecto del usuario. El
        /// mismo alcance que las fichas sin contactar (con el TOKEN; 403 de usted): su equipo, o todos los de calle si puede ver los de todos;
        /// con <paramref name="vendedor"/>, solo ese. Fechas yyyy-MM-dd; sin ellas, del 1 de enero a hoy. 400 si no valen o si no tiene correo.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/SeguimientosClientes/InformeClientes/Correo")]
        [ResponseType(typeof(InformeClientesPedidoDTO))]
        public async Task<IHttpActionResult> PostInformeClientesCorreo(string vendedor = null, string desde = null, string hasta = null)
        {
            DateTime hoy = HoyInformeClientes().Date;
            (DateTime inicio, DateTime fin, string error) = ReglaInformeClientes.Periodo(desde, hasta, hoy);
            if (error != null)
            {
                return BadRequest(error);
            }
            (List<string> vendedores, _, string motivo) = await FichasSinContactar.Alcance(User, vendedor).ConfigureAwait(false);
            if (motivo != null)
            {
                return Content(HttpStatusCode.Forbidden, new
                {
                    Message = motivo == ReglaFichasSinContactar.MOTIVO_SIN_VENDEDOR ? ReglaInformeClientes.MOTIVO_SIN_VENDEDOR : ReglaInformeClientes.MOTIVO_SIN_PERMISO
                });
            }
            string correo = DestinatarioDelUsuario(out string sinCorreo);
            if (correo == null)
            {
                return BadRequest(sinCorreo);
            }
            string trabajo = EncolarInformeClientes(correo, vendedores, inicio, fin, hoy);
            return Content(HttpStatusCode.Accepted, new InformeClientesPedidoDTO
            {
                JobId = trabajo,
                Correo = correo,
                Desde = inicio,
                Hasta = fin,
                Mensaje = $"Estamos preparando el informe. Le llegará por correo a {correo} en unos minutos."
            });
        }

        internal delegate string EncoladorInformeClientes(string correo, List<string> vendedores, DateTime desde, DateTime hasta, DateTime hoy);

        /// <summary>Sustituible en los tests.</summary>
        internal EncoladorInformeClientes EncolarInformeClientes { get; set; } = (correo, vendedores, desde, hasta, hoy)
            => BackgroundJob.Enqueue(() => InformeClientesJobsService.Enviar(correo, vendedores, desde, hasta, hoy));

        internal Func<DateTime> HoyInformeClientes { get; set; }
            = () => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular());
    }
}
