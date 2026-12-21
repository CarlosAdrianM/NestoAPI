using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Novedad 1743 (21/12/26): el seguimiento de un envío DENTRO de Nesto, leído aquí. Nesto se usa por escritorio remoto y la web
    /// pública de CTT no enseña nada a la IP del servidor; la API sí habla con la agencia con sus credenciales. Común a todas las
    /// agencias: lo propio de cada una está en <see cref="IEventosSeguimientoAgenciaRemota"/>, y los mensajes en
    /// <see cref="ReglaSeguimientoEnvio"/>. Solo lectura: no cambia el estado del envío ni escribe historia.
    /// </summary>
    public partial class EnviosAgenciasController
    {
        /// <summary>
        /// GET api/EnviosAgencias/{id}/Seguimiento: los pasos del envío según su agencia (del más reciente al más antiguo), su
        /// enlace y, si no hay pasos que enseñar, por qué. 200 siempre (un fallo de la agencia no es un error de la API: va a ELMAH
        /// y al Mensaje), 404 si el envío no existe y 403 a los clientes de la tienda.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/{id:int}/Seguimiento")]
        [ResponseType(typeof(SeguimientoEnvioDTO))]
        public async Task<IHttpActionResult> GetSeguimientoEnvio(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno(); // datos de otros clientes, como …/Historia
            }
            EnviosAgencia envio = await db.EnviosAgencias.FindAsync(id);
            if (envio == null)
            {
                return NotFound();
            }

            (string url, string nombreAgencia) = await EnlaceSeguimientoDe(envio);
            var seguimiento = new SeguimientoEnvioDTO
            {
                Numero = envio.Numero,
                Agencia = envio.Agencia,
                NombreAgencia = nombreAgencia ?? await NombreAgenciaDe(envio),
                CodigoSeguimiento = envio.CodigoBarras,
                Estado = envio.Estado,
                Url = url
            };

            IEventosSeguimientoAgenciaRemota agencia = null;
            try
            {
                agencia = fabricaAgenciasRemotas?.CrearSeguimiento(envio.Agencia) as IEventosSeguimientoAgenciaRemota;
            }
            catch (Exception ex)
            {
                // Sin poder montar la agencia (configuración), se enseña su página como antes.
                RegistrarErrorSeguimiento(new Exception($"No se pudo preparar la agencia {envio.Agencia} para el seguimiento del envío {envio.Numero}: {ex.Message}", ex));
            }

            return Ok(await ConsultaSeguimientoEnvio.ConsultarAsync(seguimiento, agencia, RegistrarErrorSeguimiento));
        }

        private static void RegistrarErrorSeguimiento(Exception ex)
        {
            try
            {
                ElmahHelper.Log(ex, "Sistema (seguimiento de envíos)");
            }
            catch
            {
                // el diagnóstico nunca tumba la respuesta
            }
        }
    }
}
