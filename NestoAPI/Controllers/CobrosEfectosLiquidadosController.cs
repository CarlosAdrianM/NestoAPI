using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// «Pago de un efecto liquidado» en Cajas (Carlos 11/12/26). La lista y el cobro, cualquier empleado que cobre en Cajas (Administración
    /// con «_Caja», las tiendas con su DiarioCaja); las reservas (ver, liberar, liquidar), solo Administración, Dirección e Informática.
    /// Sin dbo.CobrosReservados
    /// (Scripts/CobrosReservados.sql) todo contesta 503 COBROS_RESERVADOS_SIN_TABLA. Ver docs/claude/facturacion-contabilidad.md.
    /// </summary>
    [Authorize]
    [Infraestructure.Seguridad.CerradoAClientesTienda]
    public partial class CobrosEfectosLiquidadosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Administración, Dirección o Informática pueden ver, liberar o liquidar los cobros reservados.";

        /// <summary>Para los tests: el servicio con dobles (null = el de la base de datos).</summary>
        internal Func<ServicioCobroEfectoLiquidado> Servicio { get; set; }

        /// <summary>Las reservas: Administración, Dirección e Informática.</summary>
        internal static bool PuedeGestionarReservas(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        // GET api/Cobros/EfectosLiquidados?cliente=&meses=3
        [HttpGet]
        [Route("api/Cobros/EfectosLiquidados")]
        [ResponseType(typeof(List<EfectoLiquidadoDTO>))]
        public Task<IHttpActionResult> GetEfectosLiquidados(string cliente, int? meses = null)
            => Ejecutar(async s => Ok(await s.Liquidados(cliente, meses).ConfigureAwait(false)));

        // POST api/Cobros/EfectoLiquidado (Ensayo = true por defecto)
        [HttpPost]
        [Route("api/Cobros/EfectoLiquidado")]
        [ResponseType(typeof(ResultadoCobroEfectoLiquidadoDTO))]
        public Task<IHttpActionResult> PostEfectoLiquidado([FromBody] CobroEfectoLiquidadoDTO peticion)
            => Ejecutar(async s => Ok(await s.Cobrar(peticion, User).ConfigureAwait(false)));

        // POST api/Cobros/Reservados/Liquidar?ensayo=true (por defecto, ensayo)
        [HttpPost]
        [Route("api/Cobros/Reservados/Liquidar")]
        [ResponseType(typeof(ResultadoLiquidarReservasDTO))]
        public Task<IHttpActionResult> PostLiquidarReservados(bool ensayo = true)
            => Ejecutar(async s => Ok(await s.LiquidarReservas(ensayo, User.Identity.Name).ConfigureAwait(false)), soloReservas: true);

        // GET api/Cobros/Reservados?estado= (Reservado, Avisado, Liquidado, LiquidadoEnParte, Liberado; sin estado, todas: las vivas primero)
        [HttpGet]
        [Route("api/Cobros/Reservados")]
        [ResponseType(typeof(List<CobroReservadoDTO>))]
        public Task<IHttpActionResult> GetReservados(string estado = null)
            => Ejecutar(async s => Ok(await s.Reservas(estado).ConfigureAwait(false)), soloReservas: true);

        // POST api/Cobros/Reservados/{id}/Liberar?ensayo=true&motivo= (ensayo por defecto)
        [HttpPost]
        [Route("api/Cobros/Reservados/{id:int}/Liberar")]
        [ResponseType(typeof(CobroReservadoDTO))]
        public Task<IHttpActionResult> PostLiberar(int id, bool ensayo = true, string motivo = null)
            => Ejecutar(async s => Ok(await s.Liberar(id, ensayo, motivo, User.Identity.Name).ConfigureAwait(false)), soloReservas: true);

        /// <summary>Permisos, el servicio (con su contexto) y el 503 sin tabla sin llenar ELMAH. Los demás errores, al filtro global.</summary>
        internal async Task<IHttpActionResult> Ejecutar(Func<ServicioCobroEfectoLiquidado, Task<IHttpActionResult>> accion, bool soloReservas = false)
        {
            if (User?.Identity?.IsAuthenticated != true || (soloReservas && !PuedeGestionarReservas(User)))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            NVEntities db = Servicio == null ? new NVEntities() : null;
            try
            {
                ServicioCobroEfectoLiquidado servicio = Servicio != null ? Servicio() : ServicioCobroEfectoLiquidado.Crear(db);
                return await accion(servicio).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (ex.GetErrorCode() == ReglasEfectosLiquidados.CODIGO_SIN_TABLA)
            {
                return Content(HttpStatusCode.ServiceUnavailable, new Dictionary<string, object>
                {
                    ["error"] = new Dictionary<string, object> { ["code"] = ReglasEfectosLiquidados.CODIGO_SIN_TABLA, ["message"] = ex.Message }
                });
            }
            finally
            {
                db?.Dispose();
            }
        }
    }
}
