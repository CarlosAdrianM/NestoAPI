using NestoAPI.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure.Interception;
using System.Linq;
using System.Web;
using System.Web.Http;
using System.Web.Mvc;
using System.Web.Optimization;
using System.Web.Routing;

namespace NestoAPI
{
    public class WebApiApplication : System.Web.HttpApplication
    {
        protected void Application_Start()
        {
            AreaRegistration.RegisterAllAreas();
            GlobalConfiguration.Configure(WebApiConfig.Register);
            FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);
            RouteConfig.RegisterRoutes(RouteTable.Routes);
            BundleConfig.RegisterBundles(BundleTable.Bundles);
            // Issue #286: usuario real en CONTEXT_INFO en TODAS las conexiones de EF (punto único).
            DbInterception.Add(new UsuarioContextInfoInterceptor());
            // Incidencia 1629: red de seguridad contra datos a medias, capa 1 (solo registra; ver docs/claude/plataforma-avisos.md).
            DbInterception.Add(new Infraestructure.Diagnostico.EscriturasAMedias.InterceptorEscriturasAMedias());
        }

        protected void Application_BeginRequest(object sender, EventArgs e)
        {
            /*
            HttpContext.Current.Response.AddHeader("Access-Control-Allow-Origin", "*");
            if (HttpContext.Current.Request.HttpMethod == "OPTIONS")
            {
                HttpContext.Current.Response.AddHeader("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE");
                HttpContext.Current.Response.AddHeader("Access-Control-Allow-Headers", "Content-Type, Accept");
                HttpContext.Current.Response.AddHeader("Access-Control-Max-Age", "1728000");
                HttpContext.Current.Response.End();
            }
            */
        }
    }
}
