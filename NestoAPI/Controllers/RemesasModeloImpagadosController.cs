using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#896: el modelo de probabilidad de devolución de los recibos de una remesa, EN SOMBRA. Aquí solo se mira cómo va
    /// (Dirección e Informática) y se lanza el entrenamiento a mano; nada de esto se enseña todavía en Nesto ni en NestoApp.
    /// </summary>
    public class RemesasModeloImpagadosController : ApiController
    {
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección o Informática pueden ver el modelo de impagados de las remesas.";
        public const string MENSAJE_SIN_PERMISO_CANDIDATOS = "Solo Dirección, Administración o Informática pueden ver el riesgo de devolución de los recibos antes de girar.";
        public const string MENSAJE_SIN_PERMISO_ENTRENAR = "Solo Dirección o Informática pueden entrenar el modelo de impagados de las remesas.";

        private readonly Func<IRepositorioModeloImpagos> repositorio;
        private readonly IProgramadorModeloImpagos programador;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Func<AlmacenModeloImpagos> almacen;
        private readonly Func<bool> ensenar;
        private readonly Func<IRemesasService> remesas;
        private readonly Func<AlmacenModeloImpagos, IPredictorImpagos> predictor;
        private readonly Func<int> controlPorcentaje;

        public RemesasModeloImpagadosController() : this(null)
        {
        }

        internal RemesasModeloImpagadosController(Func<IRepositorioModeloImpagos> repositorio, IProgramadorModeloImpagos programador = null,
            Func<DateTime> ahoraMadrid = null, Func<AlmacenModeloImpagos> almacen = null, Func<bool> ensenar = null,
            Func<IRemesasService> remesas = null, Func<AlmacenModeloImpagos, IPredictorImpagos> predictor = null, Func<int> controlPorcentaje = null)
        {
            this.repositorio = repositorio ?? (() => RepositorioModeloImpagos.DesdeConfiguracion());
            this.programador = programador ?? new ProgramadorModeloImpagosHangfire();
            this.ahoraMadrid = ahoraMadrid ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()));
            this.almacen = almacen ?? (() => AlmacenModeloImpagos.Produccion());
            this.ensenar = ensenar ?? (() => InterruptorEnsenarImpagos.Encendido);
            this.remesas = remesas ?? (() => new RemesasService());
            this.predictor = predictor ?? (a => new PredictorImpagos(a));
            this.controlPorcentaje = controlPorcentaje ?? (() => PorcentajeControlImpagos.Porcentaje);
        }

        internal static bool PuedeVer(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        /// <summary>
        /// 01/12/26 (Carlos): el riesgo antes de girar (Candidatos) lo ve también Administración, que es quien llama o manda el WhatsApp.
        /// Solo ese endpoint: la comparación y el entrenamiento siguen siendo de Dirección e Informática.
        /// </summary>
        internal static bool PuedeVerCandidatos(IPrincipal usuario) =>
            PuedeVer(usuario) || (usuario != null && usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION));

        // GET api/Remesas/ModeloImpagados/Comparacion?semanas=12
        /// <summary>
        /// El último entrenamiento (métricas de validación del modelo y de LA REGLA simple), lo REAL de la sombra en las últimas
        /// <paramref name="semanas"/> (1-104; previsto frente a real por tramos), y si el modelo cumple «fiable» (AUC ≥ 0,80 y calibración
        /// dentro de ±25 % en los tramos altos durante 4 semanas seguidas) y desde cuándo. 503 sin el script.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Remesas/ModeloImpagados/Comparacion")]
        [ResponseType(typeof(ComparacionModeloImpagosDTO))]
        public IHttpActionResult GetComparacion(int semanas = ComparacionModeloImpagos.SEMANAS_POR_DEFECTO)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            IRepositorioModeloImpagos repo = repositorio();
            if (!repo.TablaEntrenamientosExiste() || !repo.TablaPrediccionesExiste())
            {
                return Content(HttpStatusCode.ServiceUnavailable, ModeloImpagosRemesasJobsService.MENSAJE_SIN_TABLA);
            }
            AlmacenModeloImpagos guardado = almacen();
            return Ok(ComparacionModeloImpagos.Construir(repo, ahoraMadrid().Date, semanas, guardado.HayModelo, guardado.HayRegla, ensenar()));
        }

        // GET api/Remesas/ModeloImpagados/Candidatos?empresa=1&hasta=2026-11-30
        /// <summary>
        /// NestoAPI#896 (27/11/26): el riesgo de devolución de los efectos candidatos a remesa ANTES de girar (Dirección, Informática y,
        /// desde el 01/12/26, Administración), con qué hacer con cada uno (llamar, WhatsApp o solo el correo; <see cref="ReglaAccionImpago"/>).
        /// Mismos parámetros y candidatos que GET api/Remesas/EfectosCandidatos; para cada uno, lo mismo que apuntaría la sombra si la
        /// remesa se creara hoy. No depende del interruptor de enseñar y no escribe nada. 503 sin el script.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Remesas/ModeloImpagados/Candidatos")]
        [ResponseType(typeof(CandidatosRiesgoImpagosDTO))]
        public async Task<IHttpActionResult> GetCandidatos(string empresa, DateTime? hasta = null)
        {
            if (!PuedeVerCandidatos(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CANDIDATOS);
            }
            IRepositorioModeloImpagos repo = repositorio();
            if (!repo.TablaEntrenamientosExiste() || !repo.TablaPrediccionesExiste())
            {
                return Content(HttpStatusCode.ServiceUnavailable, ModeloImpagosRemesasJobsService.MENSAJE_SIN_TABLA);
            }
            List<EfectoCandidatoDTO> candidatos = await remesas().LeerEfectosCandidatosSepaAsync(empresa, hasta).ConfigureAwait(false);
            // 02/12/26: la última gestión de cada recibo (si ya está el script Issue896g; si no, sin gestiones y nada más).
            Dictionary<int, ResumenGestionesImpago> gestiones = null;
            if (candidatos != null && candidatos.Count > 0 && repo.TablaGestionesExiste())
            {
                gestiones = repo.LeerGestiones(empresa, candidatos.Where(c => c != null).Select(c => c.Id).ToList());
            }
            return Ok(CandidatosRiesgoImpagos.Construir(repo, predictor(almacen()), empresa, candidatos, ahoraMadrid(), controlPorcentaje(), gestiones));
        }

        // POST api/Remesas/ModeloImpagados/Gestiones
        /// <summary>
        /// NestoAPI#896, corte gestiones (02/12/26): apunta lo que Administración ha hecho DE VERDAD con uno o varios recibos (una llamada
        /// vale para todos los del cliente): una fila por efecto en dbo.RemesasGestionesImpago, con la misma fecha (hora de Madrid) y el
        /// usuario sin dominio. Se pueden apuntar varias gestiones del mismo recibo (historial). Mismo permiso que Candidatos; 400 de usted
        /// si no valida (<see cref="ReglaGestionImpago"/>); 503 sin el script Issue896g. Devuelve las gestiones creadas.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Remesas/ModeloImpagados/Gestiones")]
        [ResponseType(typeof(List<GestionImpagoDTO>))]
        public IHttpActionResult PostGestiones([FromBody] PeticionGestionImpagoDTO peticion)
        {
            if (!PuedeVerCandidatos(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CANDIDATOS);
            }
            string error = ReglaGestionImpago.Validar(peticion);
            if (error != null)
            {
                return Content(HttpStatusCode.BadRequest, error);
            }
            IRepositorioModeloImpagos repo = repositorio();
            if (!repo.TablaGestionesExiste())
            {
                return Content(HttpStatusCode.ServiceUnavailable, ReglaGestionImpago.MENSAJE_SIN_TABLA);
            }
            DateTime fecha = ahoraMadrid();
            string usuario = PedidosVentaController.UsuarioSinDominio(User?.Identity?.Name);
            string canal = ReglaGestionImpago.NormalizarCanal(peticion.Canal);
            string resultado = ReglaGestionImpago.NormalizarResultado(peticion.Resultado);
            string nota = string.IsNullOrWhiteSpace(peticion.Nota) ? null : peticion.Nota.Trim();
            List<FilaGestionImpago> filas = peticion.Efectos.Where(e => e != null).Select(e => new FilaGestionImpago
            {
                Empresa = peticion.Empresa.Trim(),
                NumOrden = e.NumOrden,
                Cliente = e.Cliente?.Trim(),
                Contacto = e.Contacto?.Trim(),
                Documento = e.Documento?.Trim(),
                Efecto = e.Efecto?.Trim(),
                Importe = e.Importe,
                Fecha = fecha,
                Usuario = usuario,
                Canal = canal,
                Resultado = resultado,
                Nota = nota,
                Probabilidad = e.Probabilidad,
                AccionRecomendada = ReglaGestionImpago.NormalizarAccion(e.AccionRecomendada),
                GrupoControl = e.GrupoControl,
                VersionModelo = string.IsNullOrWhiteSpace(peticion.VersionModelo) ? null : peticion.VersionModelo.Trim()
            }).ToList();
            return Ok(repo.GuardarGestiones(filas));
        }

        // POST api/Remesas/ModeloImpagados/Entrenar?ahora=false
        /// <summary>
        /// Entrena el modelo de impagados (202). De lunes a viernes de 8 a 20 (Madrid) se programa para las 21:00, salvo
        /// <paramref name="ahora"/> = true. 503 sin el script.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Remesas/ModeloImpagados/Entrenar")]
        [ResponseType(typeof(LanzamientoModeloImpagosDTO))]
        public IHttpActionResult PostEntrenar(bool ahora = false)
        {
            if (!PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ENTRENAR);
            }
            if (!repositorio().TablaEntrenamientosExiste())
            {
                return Content(HttpStatusCode.ServiceUnavailable, ModeloImpagosRemesasJobsService.MENSAJE_SIN_TABLA);
            }
            string usuario = User?.Identity?.Name;
            DateTime madrid = ahoraMadrid();
            if (!ahora && HorarioHistoricoCorreos.EnHorario(madrid))
            {
                DateTime cuando = HorarioHistoricoCorreos.CuandoEmpezar(madrid);
                return Content(HttpStatusCode.Accepted, new LanzamientoModeloImpagosDTO
                {
                    JobId = programador.Programar(cuando, usuario),
                    Programado = true,
                    Mensaje = $"Es horario de trabajo: el modelo de impagados se entrenará a las {cuando:HH:mm} (hora de Madrid). El resultado, en GET api/Remesas/ModeloImpagados/Comparacion."
                });
            }
            return Content(HttpStatusCode.Accepted, new LanzamientoModeloImpagosDTO
            {
                JobId = programador.Encolar(usuario),
                Programado = false,
                Mensaje = "Entrenamiento del modelo de impagados encolado: en unos minutos, el resultado en GET api/Remesas/ModeloImpagados/Comparacion."
            });
        }
    }
}
