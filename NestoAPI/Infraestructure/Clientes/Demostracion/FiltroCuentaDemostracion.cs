using System;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Web.Http.Controllers;
using System.Web.Http.Filters;
using System.Web.Http.Routing;

namespace NestoAPI.Infraestructure.Clientes.Demostracion
{
    /// <summary>
    /// Cuenta de demostración (revisión de Apple, 15/12/26): EL punto global (registrado en WebApiConfig) que decide qué puede hacer un token con
    /// la marca <see cref="CuentaDemostracion.CLAIM"/>. A cualquier otro token no le cambia nada.
    /// <list type="number">
    /// <item>Cuenta apagada → 401 (los tokens ya emitidos con la marca dejan de valer).</item>
    /// <item>La acción no está en <see cref="ReglaCuentaDemostracion"/> → 403 «Estás en la cuenta de demostración: esto no se guarda.». CERRADO
    /// POR DEFECTO, también los GET: una acción nueva nace cerrada para la cuenta de demostración.</item>
    /// <item>Real: pasa (catálogo, precios, ofertas, vídeos, eventos, cálculos sin escritura comprobados uno a uno).</item>
    /// <item>Ejemplo o Simulado: contesta <see cref="EjemplosCuentaDemostracion"/> sin ejecutar la acción (nada se lee del cliente ni se escribe).</item>
    /// </list>
    /// Es un filtro de autorización global: corre antes que los de la clase y de la acción ([Authorize], [CerradoAClientesTienda]).
    /// </summary>
    public class FiltroCuentaDemostracion : AuthorizationFilterAttribute
    {
        public override bool AllowMultiple => false;

        public override void OnAuthorization(HttpActionContext actionContext)
        {
            IPrincipal usuario = actionContext?.RequestContext?.Principal ?? actionContext?.ControllerContext?.RequestContext?.Principal;
            if (!CuentaDemostracion.EsTokenDemostracion(usuario))
            {
                return;
            }
            HttpRequestMessage peticion = actionContext.Request;
            if (!CuentaDemostracion.Activa())
            {
                actionContext.Response = peticion.CreateErrorResponse(HttpStatusCode.Unauthorized, CuentaDemostracion.MENSAJE_APAGADA);
                return;
            }
            string controlador = actionContext.ActionDescriptor?.ControllerDescriptor?.ControllerName;
            string accion = actionContext.ActionDescriptor?.ActionName;
            DecisionCuentaDemostracion decision = ReglaCuentaDemostracion.Decidir(controlador, accion, peticion.Method?.Method);
            switch (decision.Tipo)
            {
                case TipoDecisionDemostracion.Real:
                    ContextoEjemploDemostracion parametros = new ContextoEjemploDemostracion(actionContext, DateTime.Now);
                    string motivo = ReglaCuentaDemostracion.ComprobarReal(decision, CuentaDemostracion.ClienteDelToken(usuario),
                        parametros.Parametro("cliente"), parametros.Parametro("email"), CuentaDemostracion.EsCorreoActivo);
                    if (motivo != null)
                    {
                        actionContext.Response = peticion.CreateErrorResponse(HttpStatusCode.Forbidden, motivo);
                    }
                    return;
                case TipoDecisionDemostracion.Respuesta:
                    object contenido;
                    try
                    {
                        contenido = decision.Responder(new ContextoEjemploDemostracion(actionContext, DateTime.Now));
                    }
                    catch (RespuestaDemostracionException ex)
                    {
                        actionContext.Response = peticion.CreateErrorResponse(ex.Estado, ex.Message);
                        return;
                    }
                    if (contenido is HttpResponseMessage hecha)
                    {
                        actionContext.Response = hecha;
                        return;
                    }
                    actionContext.Response = contenido == null
                        ? peticion.CreateResponse(HttpStatusCode.NoContent)
                        : peticion.CreateResponse(decision.Estado, contenido);
                    return;
                default:
                    actionContext.Response = peticion.CreateErrorResponse(HttpStatusCode.Forbidden, decision.Mensaje ?? CuentaDemostracion.MENSAJE_NO_SE_GUARDA);
                    return;
            }
        }
    }

    /// <summary>Lo que una respuesta de ejemplo necesita de la petición: los parámetros de la ruta y de la consulta, y la hora.</summary>
    public class ContextoEjemploDemostracion
    {
        public ContextoEjemploDemostracion(HttpActionContext contexto, DateTime ahora)
        {
            Contexto = contexto;
            Ahora = ahora;
        }

        internal ContextoEjemploDemostracion(DateTime ahora, Func<string, string> parametro)
        {
            Ahora = ahora;
            parametroSustituto = parametro;
        }

        private readonly Func<string, string> parametroSustituto;

        public HttpActionContext Contexto { get; }
        public DateTime Ahora { get; }
        public DateTime Hoy => Ahora.Date;

        /// <summary>El valor de un parámetro de la ruta o de la consulta (null si no viene).</summary>
        public string Parametro(string nombre)
        {
            if (parametroSustituto != null)
            {
                return parametroSustituto(nombre);
            }
            foreach (IHttpRouteData datos in DatosDeRuta())
            {
                if (datos?.Values != null && datos.Values.TryGetValue(nombre, out object valor) && valor != null)
                {
                    return valor.ToString();
                }
            }
            foreach (System.Collections.Generic.KeyValuePair<string, string> par in Contexto?.Request?.GetQueryNameValuePairs()
                ?? new System.Collections.Generic.KeyValuePair<string, string>[0])
            {
                if (string.Equals(par.Key, nombre, StringComparison.OrdinalIgnoreCase))
                {
                    return par.Value;
                }
            }
            return null;
        }

        public HttpRequestMessage Peticion => Contexto?.Request;

        /// <summary>Los datos de la ruta: los del controlador y, con rutas por atributo, las subrutas (MS_SubRoutes).</summary>
        private System.Collections.Generic.IEnumerable<IHttpRouteData> DatosDeRuta()
        {
            IHttpRouteData[] raices = { Contexto?.ControllerContext?.RouteData, Contexto?.Request?.GetRouteData() };
            foreach (IHttpRouteData raiz in raices)
            {
                if (raiz == null)
                {
                    continue;
                }
                yield return raiz;
                foreach (IHttpRouteData sub in raiz.GetSubRoutes() ?? new IHttpRouteData[0])
                {
                    yield return sub;
                }
            }
        }
    }

    /// <summary>Para contestar desde un ejemplo con un error (404 de una factura que no es de ejemplo, por ejemplo).</summary>
    public class RespuestaDemostracionException : Exception
    {
        public RespuestaDemostracionException(HttpStatusCode estado, string mensaje) : base(mensaje)
        {
            Estado = estado;
        }

        public HttpStatusCode Estado { get; }
    }
}
