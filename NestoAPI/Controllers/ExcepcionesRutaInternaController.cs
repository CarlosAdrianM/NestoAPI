using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>Cuerpo del POST (alta, o cambio si ya hay una para esa fecha nominal).</summary>
    public class PeticionExcepcionRutaInternaDTO
    {
        /// <summary>El día en que tocaría la ruta (p. ej. el jueves 24/12/2026).</summary>
        public DateTime? FechaNominal { get; set; }
        /// <summary>El día en que sale de verdad (p. ej. el miércoles 23/12/2026).</summary>
        public DateTime? FechaReparto { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>
    /// Carlos 21/12/26: excepciones del día de reparto de nuestra ruta (tabla <c>dbo.RutasDiaRepartoExcepciones</c>,
    /// <c>Scripts/RutasDiaRepartoExcepciones.sql</c>): la ruta que tocaría un día concreto sale otro, antes o después. LA REGLA
    /// está en <see cref="CalendarioRutasDia"/>. Leer: cualquiera autenticado. Escribir: Dirección, Informática, Almacén o
    /// Administración; cada escritura invalida la caché de <see cref="ExcepcionesDiaRepartoRutas"/>. Sin tabla, 503.
    /// </summary>
    public class ExcepcionesRutaInternaController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección, Informática, Almacén o Administración pueden cambiar los días de reparto de nuestra ruta.";
        public const string MENSAJE_SIN_TABLA = "Todavía no existe la tabla RutasDiaRepartoExcepciones: hay que lanzar Scripts/RutasDiaRepartoExcepciones.sql.";

        private readonly IRepositorioExcepcionesDiaRepartoRutas repositorio;

        /// <summary>Hoy (sustituible en los tests).</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>Festivo de Algete, sin reparto propio o fin de semana (sustituible en los tests).</summary>
        internal Func<DateTime, bool> EsFestivoRepartoPropio { get; set; } = GestorFestivos.EsFestivoRepartoPropio;

        public ExcepcionesRutaInternaController() : this(new RepositorioExcepcionesDiaRepartoRutas())
        {
        }

        internal ExcepcionesRutaInternaController(IRepositorioExcepcionesDiaRepartoRutas repositorio)
        {
            this.repositorio = repositorio;
        }

        internal static bool PuedeCambiar(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION));

        // GET api/Festivos/RutaInterna?desde=2026-12-01
        /// <summary>Las excepciones de <paramref name="desde"/> (por defecto, hoy) en adelante, por fecha nominal.</summary>
        [HttpGet]
        [Authorize]
        [Route("api/Festivos/RutaInterna")]
        [ResponseType(typeof(List<ExcepcionDiaRepartoRutaDTO>))]
        public async Task<IHttpActionResult> GetExcepciones(DateTime? desde = null)
        {
            List<ExcepcionDiaRepartoRutaDTO> excepciones = await repositorio.Leer((desde ?? Hoy()).Date).ConfigureAwait(false);
            if (excepciones == null)
            {
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_TABLA);
            }
            return Ok(excepciones);
        }

        // POST api/Festivos/RutaInterna   { "FechaNominal": "2026-12-24", "FechaReparto": "2026-12-23", "Motivo": "Nochebuena" }
        /// <summary>Alta de una excepción (o cambio de la de esa fecha nominal).</summary>
        [HttpPost]
        [Authorize]
        [Route("api/Festivos/RutaInterna")]
        [ResponseType(typeof(ExcepcionDiaRepartoRutaDTO))]
        public async Task<IHttpActionResult> PostExcepcion([FromBody] PeticionExcepcionRutaInternaDTO peticion)
        {
            if (!PuedeCambiar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            string error = ReglaExcepcionDiaRepartoRuta.Validar(peticion?.FechaNominal, peticion?.FechaReparto, peticion?.Motivo, Hoy(),
                EsFestivoRepartoPropio);
            if (error != null)
            {
                return BadRequest(error);
            }
            string motivo = peticion.Motivo.Trim();
            if (motivo.Length > ReglaExcepcionDiaRepartoRuta.LONGITUD_MOTIVO)
            {
                motivo = motivo.Substring(0, ReglaExcepcionDiaRepartoRuta.LONGITUD_MOTIVO);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            var excepcion = new ExcepcionDiaRepartoRutaDTO
            {
                FechaNominal = peticion.FechaNominal.Value.Date,
                FechaReparto = peticion.FechaReparto.Value.Date,
                Motivo = motivo
            };
            ResultadoEscrituraExcepcionRuta resultado = await repositorio.Guardar(excepcion, usuario).ConfigureAwait(false);
            if (resultado == ResultadoEscrituraExcepcionRuta.SinTabla)
            {
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_TABLA);
            }
            ExcepcionesDiaRepartoRutas.Invalidar();
            excepcion.Usuario = usuario;
            excepcion.FechaModificacion = DateTime.Now;
            excepcion.Texto = ReglaExcepcionDiaRepartoRuta.Texto(excepcion.FechaNominal, excepcion.FechaReparto);
            return Ok(excepcion);
        }

        // DELETE api/Festivos/RutaInterna/2026-12-24
        /// <summary>Quita la excepción de esa fecha nominal: la ruta vuelve a salir como siempre.</summary>
        [HttpDelete]
        [Authorize]
        [Route("api/Festivos/RutaInterna/{fechaNominal:datetime}")]
        public async Task<IHttpActionResult> DeleteExcepcion(DateTime fechaNominal)
        {
            if (!PuedeCambiar(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            if (fechaNominal.Date < Hoy().Date)
            {
                return BadRequest($"El {ReglaExcepcionDiaRepartoRuta.Fecha(fechaNominal.Date)} ya ha pasado: la excepción se queda como constancia.");
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            ResultadoEscrituraExcepcionRuta resultado = await repositorio.Borrar(fechaNominal.Date, usuario).ConfigureAwait(false);
            switch (resultado)
            {
                case ResultadoEscrituraExcepcionRuta.SinTabla:
                    return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_SIN_TABLA);
                case ResultadoEscrituraExcepcionRuta.NoExiste:
                    return NotFound();
                default:
                    ExcepcionesDiaRepartoRutas.Invalidar();
                    return Ok();
            }
        }
    }
}
