using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

        /// <summary>
        /// 17/12/26 (GET de api/ExtractosCliente): si quien llama trae un token de cliente de la tienda y pide datos de OTRO cliente
        /// (alguno de <paramref name="clientes"/> no es el suyo), lo apunta: «[Otro cliente] {ruta} desde {IP}, User-Agent {…}», sin los
        /// números de cliente y como mucho una vez al día por endpoint e IP. No bloquea, no cambia la respuesta y nunca lanza.
        /// </summary>
        public static void ApuntarSiOtroCliente(HttpRequestMessage request, IPrincipal usuario, string ruta, IEnumerable<string> clientes)
        {
            try
            {
                if (!Seguridad.ValidadorAccesoCliente.EsClienteTienda(usuario) || clientes == null
                    || clientes.Where(c => !string.IsNullOrWhiteSpace(c)).All(c => Seguridad.ValidadorAccesoCliente.PuedeVerDatosDeCliente(usuario, c)))
                {
                    return;
                }
                string ip = IpDe(request);
                if (!memoria.DebeApuntar(PREFIJO_OTRO_CLIENTE + ruta, ip, DateTime.Now))
                {
                    return;
                }
                string userAgent = request?.Headers?.UserAgent?.ToString();
                Registrador(new Exception(Texto(ruta, ip, userAgent, PREFIJO_OTRO_CLIENTE)));
            }
            catch
            {
                // El rastro nunca rompe la llamada
            }
        }

        private const string PREFIJO_OTRO_CLIENTE = "[Otro cliente] ";

        /// <summary>«[Sin token] PUT api/ParametrosUsuario desde 10.0.0.5, User-Agent Nesto/1.0».</summary>
        internal static string Texto(string ruta, string ip, string userAgent, string prefijo = "[Sin token] ")
        {
            string agente = string.IsNullOrWhiteSpace(userAgent) ? "(sin User-Agent)" : userAgent.Trim();
            string desde = string.IsNullOrWhiteSpace(ip) ? "(IP desconocida)" : ip.Trim();
            return $"{prefijo}{ruta} desde {desde}, User-Agent {agente}";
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
    /// 17/12/26: en los GET de api/ExtractosCliente; si la acción recibe «cliente», también apunta al cliente de la tienda que pide otro
    /// (<see cref="RastroLlamadasSinToken.ApuntarSiOtroCliente"/>).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public class RastroSinTokenAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(HttpActionContext actionContext)
        {
            try
            {
                string ruta = Ruta(actionContext);
                IPrincipal usuario = actionContext?.RequestContext?.Principal;
                RastroLlamadasSinToken.Apuntar(actionContext?.Request, usuario, ruta);
                // 17/12/26: la acción que recibe «cliente» (GET api/ExtractosCliente?cliente=…), también el cliente de la tienda que pide otro
                if (actionContext?.ActionArguments != null && actionContext.ActionArguments.TryGetValue("cliente", out object cliente) && cliente is string pedido)
                {
                    RastroLlamadasSinToken.ApuntarSiOtroCliente(actionContext.Request, usuario, ruta, new[] { pedido });
                }
            }
            catch
            {
                // El rastro nunca rompe la llamada
            }
            base.OnActionExecuting(actionContext);
        }

        /// <summary>La ruta del rastro de la acción en curso (también para el rastro que se apunta desde la acción).</summary>
        internal static string Ruta(HttpActionContext actionContext)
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
