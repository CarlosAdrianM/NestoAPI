using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Anular una ficha cuando deje de tener deuda (Carlos 28/12/26): con deuda no se puede anular, y se apuntaba en un papel. Aquí se pide,
    /// se cancela y se ven las pendientes; las anula <see cref="AnulacionPendienteJobsService"/>. El servicio,
    /// <see cref="ServicioAnulacionPendiente"/>. Sin Scripts/ClientesAnulacionPendiente.sql: 503 ANULACION_PENDIENTE_SIN_TABLA.
    /// </summary>
    public partial class ClientesController
    {
        /// <summary>Sustituible en los tests.</summary>
        internal IRepositorioAnulacionPendiente RepositorioAnulacionPendiente { get; set; } = new RepositorioAnulacionPendienteSql();

        /// <summary>Quién pregunta (del token, con su vendedor y su equipo). Sustituible en los tests.</summary>
        internal Func<IPrincipal, Task<UsuarioAccesoPedido>> UsuarioParaAnulaciones
        {
            get => usuarioParaAnulaciones ?? (usuarioParaAnulaciones = new ServicioPermisosPedido(db, servicioVendedores).Usuario);
            set => usuarioParaAnulaciones = value;
        }
        private Func<IPrincipal, Task<UsuarioAccesoPedido>> usuarioParaAnulaciones;

        // GET api/Clientes/AnulacionesPendientes[?empresa=1&cliente=12345&contacto=0]
        /// <summary>
        /// Las peticiones vivas, con el nombre, la deuda de hoy y lo que hoy impide anular. Los filtros son opcionales. Sin cliente, cada uno ve
        /// las de las fichas de su equipo (el vendedor, las suyas) y Administración, Dirección e Informática, todas; quien no tiene vendedor ni
        /// es de esos grupos, 403 ANULACIONES_PENDIENTES_SIN_PERMISO (<see cref="ReglaVerAnulacionesPendientes"/>). Con cliente, cualquier
        /// empleado: es la marca de la ficha que tiene abierta.
        /// </summary>
        [HttpGet]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Clientes/AnulacionesPendientes")]
        [ResponseType(typeof(List<AnulacionPendienteDTO>))]
        public async Task<IHttpActionResult> GetAnulacionesPendientes(string empresa = null, string cliente = null, string contacto = null)
        {
            return TraducirAnulacionPendiente(await new ServicioAnulacionPendiente(RepositorioAnulacionPendiente)
                .Listar(empresa, cliente, contacto, () => UsuarioParaAnulaciones(User)).ConfigureAwait(true));
        }

        // POST api/Clientes/1/12345/AnulacionPendiente   { "Contacto": "0", "Motivo": "Duplicado", "Comentario": "ahora es el cliente X" }
        /// <summary>
        /// Pide que el contacto se anule solo la noche en que ya no tenga deuda ni productos sin servir. Mismo permiso que anularlo a mano.
        /// Si ya estaba pedido, 200 con YaEstaba = true y no se crea otra. 400 ya anulado o motivo fuera del catálogo, 403, 404,
        /// 409 CLIENTE_SE_PUEDE_ANULAR_YA (nada lo impide) o ANULACION_PENDIENTE_APAGADA.
        /// </summary>
        [HttpPost]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Clientes/{empresa}/{cliente}/AnulacionPendiente")]
        [ResponseType(typeof(RespuestaAnulacionPendienteDTO))]
        public async Task<IHttpActionResult> PostAnulacionPendiente(string empresa, string cliente, [FromBody] PeticionAnulacionPendienteDTO peticion)
        {
            return TraducirAnulacionPendiente(await new ServicioAnulacionPendiente(RepositorioAnulacionPendiente)
                .Pedir(empresa, cliente, peticion, UsuarioAuditoriaHelper.Resolver(User, null), contacto => MotivoSinPermisoParaAnular(empresa, cliente, contacto)).ConfigureAwait(true));
        }

        // DELETE api/Clientes/1/12345/AnulacionPendiente/7
        /// <summary>Cancela la petición: quien la pidió o quien podría anular la ficha. 409 si la ficha ya se ha anulado.</summary>
        [HttpDelete]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Clientes/{empresa}/{cliente}/AnulacionPendiente/{id:int}")]
        [ResponseType(typeof(AnulacionPendienteFila))]
        public async Task<IHttpActionResult> DeleteAnulacionPendiente(string empresa, string cliente, int id)
        {
            return TraducirAnulacionPendiente(await new ServicioAnulacionPendiente(RepositorioAnulacionPendiente)
                .Cancelar(empresa, cliente, id, UsuarioAuditoriaHelper.Resolver(User, null), contacto => MotivoSinPermisoParaAnular(empresa, cliente, contacto)).ConfigureAwait(true));
        }

        /// <summary>El mismo permiso que el PUT de ClienteComercial con estado nulo. Null = puede.</summary>
        private async Task<string> MotivoSinPermisoParaAnular(string empresa, string cliente, string contacto)
        {
            Cliente ficha = await db.Clientes.FirstOrDefaultAsync(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto).ConfigureAwait(false);
            if (ficha == null)
            {
                return null; // la ficha ya no existe: no hay nada que proteger (al pedirla, el servicio ya ha dado el 404)
            }
            ResultadoPermisoClienteComercial permiso = await ValidadorCambioClienteComercial.EvaluarAsync(User, db, ficha,
                new ClienteDTO { empresa = ficha.Empresa, cliente = ficha.Nº_Cliente, contacto = ficha.Contacto, estado = Constantes.Clientes.Estados.NULO },
                servicioVendedores, new ServicioUsuarioVendedor()).ConfigureAwait(false);
            return permiso.Permitido ? null : permiso.Motivo;
        }

        /// <summary>
        /// El 400 de la guardia. Lo que la impide (deuda, productos sin servir) se resuelve con el tiempo, así que se dice además —aditivo— que
        /// se puede pedir para cuando no deba y, si se sabe, para qué contacto. Sin la tabla o apagado, exactamente el 400 de siempre.
        /// </summary>
        private IHttpActionResult ClienteNoAnulable(string mensaje, string contacto)
        {
            if (!new ServicioAnulacionPendiente(RepositorioAnulacionPendiente).SeOfrece())
            {
                return BadRequest(mensaje);
            }
            return Content<object>(HttpStatusCode.BadRequest, new
            {
                Message = mensaje,
                Codigo = ReglaAnulacionPendiente.CODIGO_NO_ANULABLE,
                details = new { puedeAnularCuandoNoDeba = true, contacto = contacto?.Trim() }
            });
        }

        private IHttpActionResult TraducirAnulacionPendiente<T>(ResultadoCondicionesCliente<T> r)
        {
            return r.Estado == 200 ? (IHttpActionResult)Ok(r.Datos)
                : Content<object>((HttpStatusCode)r.Estado, new { Message = r.Motivo, r.Codigo });
        }
    }
}
