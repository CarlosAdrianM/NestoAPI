using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados;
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
    /// Sincronización sin repetidos (Carlos 09/12/26): lo que ha pasado por el punto único de los mensajes de producto, por día, para decidir
    /// cuándo encender la huella (Tienda.HuellaProductos). Solo lectura; Dirección e Informática.
    /// </summary>
    [Authorize]
    public class ProductosPublicadosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "El resumen de envíos de productos a la tienda y a Odoo solo lo pueden ver Dirección e Informática.";
        public const int DIAS_POR_DEFECTO = 14;
        public const int DIAS_MAXIMO = 120;

        private readonly IRepositorioProductosPublicados repositorio;
        private readonly Func<ConfiguracionHuellaProductos> configuracion;

        public ProductosPublicadosController()
        {
            repositorio = RepositorioProductosPublicadosSql.DesdeConfiguracion();
            configuracion = () => InterruptorHuellaProductos.Leer(repositorio);
        }

        internal ProductosPublicadosController(IRepositorioProductosPublicados repositorio, Func<ConfiguracionHuellaProductos> configuracion)
        {
            this.repositorio = repositorio;
            this.configuracion = configuracion ?? ConfiguracionHuellaProductos.PorDefecto;
        }

        /// <summary>Hoy (sustituible en las pruebas).</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        // GET api/ProductosPublicados/Resumen?desde=2026-12-01&hasta=2026-12-09
        /// <summary>
        /// Por día (y por Source): mensajes de producto, enviados, omitidos, idénticos (lo que la huella ahorra o, en sombra, habría ahorrado),
        /// los que salieron por la red de seguridad, forzados, cambios y nuevos. Sin fechas, los últimos 14 días; como mucho 120. Incluye lo
        /// contado y aún no volcado a la BD. Sin las tablas, vacío con el aviso.
        /// </summary>
        [HttpGet]
        [Route("api/ProductosPublicados/Resumen")]
        [ResponseType(typeof(ResumenEnviosProductosDTO))]
        public async Task<IHttpActionResult> GetResumen(DateTime? desde = null, DateTime? hasta = null)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            DateTime h = (hasta ?? Hoy()).Date;
            DateTime d = (desde ?? h.AddDays(-(DIAS_POR_DEFECTO - 1))).Date;
            if (d > h)
            {
                return BadRequest("La fecha desde no puede ser posterior a la fecha hasta.");
            }
            if ((h - d).TotalDays >= DIAS_MAXIMO)
            {
                return BadRequest($"Como mucho {DIAS_MAXIMO} días.");
            }
            bool hayTablas = repositorio?.HayTablas() == true;
            List<FilaResumenEnviosProductos> volcadas = hayTablas
                ? await repositorio.LeerResumen(d, h).ConfigureAwait(false)
                : new List<FilaResumenEnviosProductos>();
            return Ok(ResumenEnviosProductos.Construir(volcadas, ContadorEnviosProductos.Pendientes(), configuracion(), hayTablas, d, h));
        }

        internal static bool PuedeVer(IPrincipal usuario)
            => usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));
    }
}
