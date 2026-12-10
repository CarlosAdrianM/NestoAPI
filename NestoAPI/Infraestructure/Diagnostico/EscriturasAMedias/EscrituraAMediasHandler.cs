using Hangfire.Server;
using Newtonsoft.Json;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Filters;
using System.Web.Http.Routing;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    /// <summary>
    /// Incidencia 1629: abre el contexto del detector al empezar la petición y lo cierra al terminar (registrado en WebApiConfig DESPUÉS de
    /// <see cref="UserSyncHandler"/>, así que ve el usuario). La respuesta no se toca: el cuerpo de un error solo se LEE (el objeto de un
    /// ObjectContent, sin tocar el flujo) y solo si hay que registrar. Nunca lanza más que lo que lanzaba la petición.
    /// </summary>
    public class EscrituraAMediasHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ContextoEscrituras contexto = DetectorEscriturasAMedias.Abrir(Origen(request));
            if (contexto == null)
            {
                return await base.SendAsync(request, cancellationToken);
            }
            HttpResponseMessage respuesta;
            try
            {
                respuesta = await base.SendAsync(request, cancellationToken);
            }
            catch (Exception ex)
            {
                CerrarPeticion(contexto, request, null, ex);
                throw;
            }
            CerrarPeticion(contexto, request, respuesta, null);
            return respuesta;
        }

        internal static EntradaEscrituraAMedias CerrarPeticion(ContextoEscrituras contexto, HttpRequestMessage request, HttpResponseMessage respuesta, Exception excepcion)
        {
            try
            {
                int? codigo = respuesta != null ? (int)respuesta.StatusCode : (int?)null;
                string resultado = codigo.HasValue ? codigo.Value.ToString() : "excepción";
                // El cuerpo solo se mira si de verdad puede registrarse (≥ 400 o excepción): el caso común (2xx) no paga nada
                bool puedeRegistrar = excepcion != null || (codigo ?? 0) >= 400;
                return DetectorEscriturasAMedias.Cerrar(contexto, contexto.Origen ?? Origen(request), codigo, resultado,
                    puedeRegistrar ? Usuario(request) : null, puedeRegistrar ? CuerpoError(respuesta) : null, excepcion,
                    puedeRegistrar ? PlantillaRuta(request) : null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>«POST api/PedidosVenta/1/931675/EntregarAhora» (sin la query, que puede llevar datos).</summary>
        internal static string Origen(HttpRequestMessage request)
        {
            try
            {
                return $"{request?.Method?.Method} {request?.RequestUri?.AbsolutePath?.TrimStart('/')}";
            }
            catch
            {
                return "(petición)";
            }
        }

        private static string Usuario(HttpRequestMessage request)
        {
            try
            {
                var principal = request?.GetRequestContext()?.Principal;
                return principal?.Identity?.IsAuthenticated == true ? principal.Identity.Name : null;
            }
            catch
            {
                return null;
            }
        }

        private static string PlantillaRuta(HttpRequestMessage request)
        {
            try
            {
                IHttpRouteData datos = request?.GetRouteData();
                return datos?.Route?.RouteTemplate;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>El cuerpo de la respuesta de error en texto: el objeto de un ObjectContent (HttpError, el de GlobalExceptionFilter…) en JSON.</summary>
        internal static string CuerpoError(HttpResponseMessage respuesta)
        {
            try
            {
                if (respuesta?.Content is ObjectContent objeto)
                {
                    return objeto.Value is string texto ? texto : JsonConvert.SerializeObject(objeto.Value, new JsonSerializerSettings
                    {
                        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                        MaxDepth = 6
                    });
                }
                // Otros contenidos (StringContent, flujos) no se leen: leerlos aquí podría consumirlos o bloquear
                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Incidencia 1629: la acción declara que su 4xx deja rastro A PROPÓSITO (fuera de las tablas que ya no cuentan), así que el detector de
    /// escrituras a medias no la registra. Úsese poco y con motivo.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
    public sealed class EscrituraParcialEsperadaAttribute : ActionFilterAttribute
    {
        public EscrituraParcialEsperadaAttribute(string motivo = null)
        {
            Motivo = motivo;
        }

        public string Motivo { get; }

        public override void OnActionExecuting(HttpActionContext actionContext)
        {
            DetectorEscriturasAMedias.MarcarEsperada();
        }
    }

    /// <summary>
    /// Incidencia 1629: lo mismo para los jobs de Hangfire (filtro de servidor, en GlobalJobFilters): job que FALLA habiendo confirmado
    /// escrituras que cuentan → ELMAH «[Escritura a medias] Hangfire Clase.Metodo (job N) → falló». Los jobs que se tragan sus errores no se
    /// ven. Nunca lanza.
    /// </summary>
    public sealed class FiltroEscrituraAMediasHangfire : IServerFilter
    {
        public void OnPerforming(PerformingContext filterContext)
        {
            try
            {
                _ = DetectorEscriturasAMedias.Abrir(OrigenJob(filterContext));
            }
            catch
            {
            }
        }

        public void OnPerformed(PerformedContext filterContext)
        {
            try
            {
                ContextoEscrituras contexto = DetectorEscriturasAMedias.Actual;
                Exception excepcion = filterContext?.ExceptionHandled == true ? null : filterContext?.Exception;
                CerrarJob(contexto, contexto?.Origen ?? "Hangfire", excepcion);
            }
            catch
            {
            }
        }

        internal static EntradaEscrituraAMedias CerrarJob(ContextoEscrituras contexto, string origen, Exception excepcion)
        {
            return DetectorEscriturasAMedias.Cerrar(contexto, origen, null, excepcion != null ? "falló" : "terminó", "Sistema (Hangfire)", null, excepcion);
        }

        private static string OrigenJob(PerformContext contexto)
        {
            try
            {
                var job = contexto?.BackgroundJob?.Job;
                return $"Hangfire {job?.Type?.Name}.{job?.Method?.Name} (job {contexto?.BackgroundJob?.Id})";
            }
            catch
            {
                return "Hangfire";
            }
        }
    }
}
