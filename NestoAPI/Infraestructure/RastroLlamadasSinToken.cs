using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Web;
using System.Web.Http.Controllers;
using System.Web.Http.Filters;
using System.Web.Http.Routing;

namespace NestoAPI.Infraestructure
{
    /// <summary>
    /// 26/11/26: endpoints que todavía aceptan llamadas SIN token (<c>GET api/ExtractosCliente/EnviarCorreoDomiciliacionDia</c> y
    /// <c>PUT api/ParametrosUsuario</c>). Antes de cerrarlos hay que saber quién los usa: cada llamada sin token deja UNA línea en ELMAH
    /// («[Sin token] {ruta} desde {IP}, User-Agent {…}») como mucho una vez al día por endpoint e IP (en memoria: tras reiniciar el
    /// sitio se vuelve a apuntar). No cambia la respuesta ni lanza nunca.
    /// </summary>
    public static class RastroLlamadasSinToken
    {
        private static readonly MemoriaRastroSinToken memoria = new MemoriaRastroSinToken();

        /// <summary>Dónde se apunta (los tests lo cambian).</summary>
        internal static Action<Exception> Registrador { get; set; } = ex => ElmahHelper.Log(ex);

        /// <summary>Si la llamada viene sin token, la apunta (una vez al día por ruta e IP). Nunca lanza.</summary>
        public static void Apuntar(HttpRequestMessage request, IPrincipal usuario, string ruta)
        {
            try
            {
                if (usuario?.Identity?.IsAuthenticated == true)
                {
                    return;
                }
                string ip = IpDe(request);
                if (!memoria.DebeApuntar(ruta, ip, DateTime.Now))
                {
                    return;
                }
                string userAgent = request?.Headers?.UserAgent?.ToString();
                Registrador(new Exception(Texto(ruta, ip, userAgent)));
            }
            catch
            {
                // El rastro nunca rompe la llamada
            }
        }

        /// <summary>«[Sin token] PUT api/ParametrosUsuario desde 10.0.0.5, User-Agent Nesto/1.0».</summary>
        internal static string Texto(string ruta, string ip, string userAgent)
        {
            string agente = string.IsNullOrWhiteSpace(userAgent) ? "(sin User-Agent)" : userAgent.Trim();
            string desde = string.IsNullOrWhiteSpace(ip) ? "(IP desconocida)" : ip.Trim();
            return $"[Sin token] {ruta} desde {desde}, User-Agent {agente}";
        }

        private static string IpDe(HttpRequestMessage request)
        {
            if (request == null)
            {
                return null;
            }
            if (request.Properties.TryGetValue("MS_HttpContext", out object contexto) && contexto is HttpContextBase http)
            {
                string reenviada = http.Request?.Headers?["X-Forwarded-For"];
                if (!string.IsNullOrWhiteSpace(reenviada))
                {
                    return reenviada.Split(',').First().Trim();
                }
                return http.Request?.UserHostAddress;
            }
            return null;
        }
    }

    /// <summary>
    /// 02/12/26 (decisión de Carlos): el MISMO rastro que <see cref="RastroLlamadasSinToken"/>, puesto en un controlador entero que todavía no
    /// lleva [Authorize] (hoy, <c>PlantillaVentasController</c>), unos días antes de cerrarlo. Es un filtro de ACCIÓN: corre después de los
    /// de autorización, así que solo ve las llamadas que la acción admite hoy (una acción con [Authorize] ya ha contestado 401 a quien no
    /// trae token; el [CerradoAClientesTienda] solo cierra a clientes de la tienda, que traen token). La ruta es la plantilla de la acción
    /// (no la URL: un id distinto no es otro endpoint), así que el tope de una línea al día es por endpoint e IP. No cambia la respuesta.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public class RastroSinTokenAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(HttpActionContext actionContext)
        {
            try
            {
                RastroLlamadasSinToken.Apuntar(actionContext?.Request, actionContext?.RequestContext?.Principal, Ruta(actionContext));
            }
            catch
            {
                // El rastro nunca rompe la llamada
            }
            base.OnActionExecuting(actionContext);
        }

        private static string Ruta(HttpActionContext actionContext)
        {
            IHttpRouteData datos = actionContext?.ControllerContext?.RouteData;
            string plantilla = datos?.GetSubRoutes()?.FirstOrDefault()?.Route?.RouteTemplate ?? datos?.Route?.RouteTemplate;
            return Ruta(actionContext?.Request?.Method?.Method, plantilla,
                actionContext?.ControllerContext?.ControllerDescriptor?.ControllerName, actionContext?.ActionDescriptor?.ActionName);
        }

        /// <summary>
        /// «GET api/PlantillaVentas/Buscar (GetBuscarProductoContextual)»; con la ruta por convenio, «GET api/PlantillaVentas/{id} (GetCargarPrecio)».
        /// </summary>
        internal static string Ruta(string metodo, string plantilla, string controlador, string accion)
        {
            string ruta = string.IsNullOrWhiteSpace(plantilla) ? $"api/{controlador}" : plantilla.Trim();
            if (!string.IsNullOrWhiteSpace(controlador))
            {
                ruta = ruta.Replace("{controller}", controlador);
            }
            string texto = $"{(string.IsNullOrWhiteSpace(metodo) ? "?" : metodo.Trim().ToUpperInvariant())} {ruta}";
            return string.IsNullOrWhiteSpace(accion) ? texto : $"{texto} ({accion.Trim()})";
        }
    }

    /// <summary>LA REGLA de «una vez al día por endpoint e IP» (en memoria; el día es el natural).</summary>
    internal class MemoriaRastroSinToken
    {
        private readonly ConcurrentDictionary<string, DateTime> ultimaVez = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public bool DebeApuntar(string ruta, string ip, DateTime ahora)
        {
            string clave = (ruta ?? string.Empty).Trim() + "|" + (ip ?? string.Empty).Trim();
            bool apuntar = false;
            _ = ultimaVez.AddOrUpdate(clave,
                _ => { apuntar = true; return ahora.Date; },
                (_, dia) =>
                {
                    if (dia < ahora.Date)
                    {
                        apuntar = true;
                        return ahora.Date;
                    }
                    apuntar = false;
                    return dia;
                });
            return apuntar;
        }
    }
}
