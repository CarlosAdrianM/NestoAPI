using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Web.Http.Controllers;
using System.Web.Http.Filters;

namespace NestoAPI.Infraestructure.Seguridad
{
    /// <summary>
    /// NestoAPI#190 (01/12/26): la acción (o todas las de la clase) es interna: con un token de cliente de la tienda
    /// (claim «cliente», <see cref="ValidadorAccesoCliente.EsClienteTienda"/>) contesta 403 con
    /// <see cref="ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA"/> sin llegar a ejecutarse.
    ///
    /// A todos los demás (empleados de Nesto, vendedores de NestoApp, llamadas sin token) NO les cambia nada: el filtro deja
    /// pasar y deciden el [Authorize] (si lo hay) y la propia acción, como siempre.
    ///
    /// Puesto en la clase, las acciones que la app de clientes sí necesita se marcan con
    /// <see cref="AbiertoAClientesTiendaAttribute"/> (y comprueban ellas que el recurso sea del cliente). Así una acción nueva
    /// nace cerrada a los clientes de la tienda.
    ///
    /// Solo actúa en el pipeline de Web API: cuando otro controlador instancia el controlador y llama al método directamente
    /// (PedidosClienteController → PostPedidoVenta), el filtro no se ejecuta.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public class CerradoAClientesTiendaAttribute : AuthorizationFilterAttribute
    {
        /// <summary>LA REGLA (pura): ¿se le cierra la acción a quien llama?</summary>
        public static bool SeCierra(IPrincipal usuario, bool accionAbiertaAClientesTienda)
            => !accionAbiertaAClientesTienda && ValidadorAccesoCliente.EsClienteTienda(usuario);

        public override void OnAuthorization(HttpActionContext actionContext)
        {
            IPrincipal usuario = actionContext?.RequestContext?.Principal
                ?? actionContext?.ControllerContext?.RequestContext?.Principal;
            bool abierta = actionContext?.ActionDescriptor?.GetCustomAttributes<AbiertoAClientesTiendaAttribute>().Any() == true;
            if (SeCierra(usuario, abierta))
            {
                actionContext.Response = actionContext.Request.CreateErrorResponse(HttpStatusCode.Forbidden,
                    ValidadorAccesoCliente.MENSAJE_OPERACION_INTERNA);
                return;
            }
            base.OnAuthorization(actionContext);
        }
    }

    /// <summary>
    /// NestoAPI#190 (01/12/26): excepción a <see cref="CerradoAClientesTiendaAttribute"/> de la clase: la acción la puede pedir un
    /// cliente de la tienda. La acción es la que se asegura de que solo vea lo suyo
    /// (<see cref="ValidadorAccesoCliente.PuedeVerDatosDeCliente"/>), o de que no devuelva datos de ningún cliente.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public class AbiertoAClientesTiendaAttribute : Attribute
    {
    }
}
