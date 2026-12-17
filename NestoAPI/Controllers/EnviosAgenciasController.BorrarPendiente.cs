using NestoAPI.Infraestructure.Agencias.Gls;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Configuration;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// 17/12/26 (envío 251983): ¿se puede borrar un envío PENDIENTE que ya tiene código de barras? En GLS el código lo calcula Nesto al
    /// crearlo, así que el servidor lo comprueba (grabación aceptada y la consulta GetExpCli de solo lectura) antes de que Nesto lo borre.
    /// Aditivo: el DELETE no cambia; un Nesto que no conoce esta ruta se comporta como siempre.
    /// </summary>
    public partial class EnviosAgenciasController
    {
        /// <summary>Días hacia atrás en los que se busca el envío de control (uno nuestro de la misma agencia que GLS ya tiene).</summary>
        internal const int DIAS_ENVIO_CONTROL_GLS = 30;

        private ComprobacionBorradoPendienteGls comprobacionBorradoGls;

        /// <summary>Perezoso e inyectable para los tests (no se llama a GLS desde los tests).</summary>
        internal ComprobacionBorradoPendienteGls ComprobacionBorradoGls
        {
            get => comprobacionBorradoGls ?? (comprobacionBorradoGls = new ComprobacionBorradoPendienteGls(
                CambiosGrabacionGls.DesdeLaBD(db),
                new ConsultaExpedicionGls(new ClienteTrackingGls(ConfigurationManager.AppSettings["GLS:UidSeguimiento"])),
                CodigoEnvioControlGls));
            set => comprobacionBorradoGls = value;
        }

        /// <summary>El código del envío tramitado más reciente de la misma agencia (en vuelo o terminado), sin contar el propio. Solo lee.</summary>
        private async Task<string> CodigoEnvioControlGls(EnviosAgencia envio)
        {
            DateTime desde = DateTime.Today.AddDays(-DIAS_ENVIO_CONTROL_GLS);
            int agencia = envio.Agencia;
            int numero = envio.Numero;
            short desdeEstado = Constantes.Agencias.ESTADO_TRAMITADO;
            short hastaEstado = Constantes.Agencias.ESTADO_DEVUELTO;
            return (await db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Agencia == agencia && e.Numero != numero && e.Estado >= desdeEstado && e.Estado <= hastaEstado
                    && e.CodigoBarras != null && e.CodigoBarras != "" && e.Fecha >= desde)
                .OrderByDescending(e => e.Numero)
                .Select(e => e.CodigoBarras)
                .Take(1)
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault()?.Trim();
        }

        /// <summary>
        /// Si un envío pendiente con código de barras se puede borrar: sin código, sí; de GLS, solo si no consta grabación aceptada y GLS
        /// contesta que no lo tiene (con un envío de control que sí devuelve, para no confundir una cuenta equivocada con «no lo tiene»);
        /// si GLS no responde o no se puede saber, no. De otras agencias sin anulación remota, no (como hasta ahora). 404 si no existe.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/EnviosAgencias/{id:int}/PuedeBorrarPendiente")]
        [ResponseType(typeof(PuedeBorrarPendienteDTO))]
        public async Task<IHttpActionResult> GetPuedeBorrarPendiente(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }
            return Ok(await ComprobacionBorradoGls.ComprobarAsync(envio));
        }
    }
}
