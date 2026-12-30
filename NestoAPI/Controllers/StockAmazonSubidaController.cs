using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class PasadaSubidaStockAmazonDTO
    {
        public string Pasada { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        /// <summary>Ensayo (no cambió nada en Amazon) o Real.</summary>
        public string Modo { get; set; }
        public List<RastroSubidaStockAmazon> Filas { get; set; } = new List<RastroSubidaStockAmazon>();
    }

    public class SubidaStockAmazonDTO
    {
        /// <summary>Apagado, Ensayo o Encendido.</summary>
        public string Interruptor { get; set; }
        public int TopePorSku { get; set; }
        public int MaximoPorPasada { get; set; }
        public int PorcentajeACero { get; set; }
        public int HorasInforme { get; set; }
        public bool TablaCreada { get; set; }
        /// <summary>De cuándo es el cálculo con el que se responde y el informe de Amazon con el que se compara.</summary>
        public DateTime? Calculado { get; set; }
        public DateTime? FechaInformeAmazonUtc { get; set; }
        /// <summary>Con texto: ahora no se subiría nada, y por qué.</summary>
        public string MotivoGeneral { get; set; }
        /// <summary>Los SKU de la lista: <c>Subir</c> y <c>Cantidad</c>, o el <c>Motivo</c> por el que no.</summary>
        public List<FilaSubidaStockAmazon> Skus { get; set; } = new List<FilaSubidaStockAmazon>();
        public List<PasadaSubidaStockAmazonDTO> UltimasPasadas { get; set; } = new List<PasadaSubidaStockAmazonDTO>();
    }

    public class EnsayoSubidaStockAmazonDTO
    {
        public string JobId { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// NestoAPI#917 corte 3: cómo está la subida automática del stock a Amazon y su ensayo a mano. Subir DE VERDAD no se puede desde aquí a
    /// propósito: solo lo hace el job de las 6:40 con el interruptor en «Encendido».
    /// </summary>
    public class StockAmazonSubidaController : ApiController
    {
        public const int PASADAS = 10;
        public const string MENSAJE_SIN_PERMISO = "Solo Dirección e Informática pueden ver o ensayar la subida del stock a Amazon.";

        private readonly Func<bool, Task<ResultadoStockAmazonSombra>> obtenerSombra;
        private readonly Func<bool> sombraEncendida;
        private readonly ILectorParametrosUsuario parametros;
        private readonly Func<IRepositorioSubidaStockAmazon> repositorio;
        private readonly Func<string, string> encolar;
        private readonly Func<DateTime> ahoraUtc;

        public StockAmazonSubidaController()
            : this(recalcular => CacheStockAmazonSombra.ObtenerAsync(() => StockAmazonSombraController.CalcularConInformeReciente(), recalcular, DateTime.Now),
                  InterruptorStockAmazonSombra.Encendido, new LectorParametrosUsuario(), () => RepositorioSubidaStockAmazonSql.DesdeConfiguracion(),
                  usuario => Hangfire.BackgroundJob.Enqueue(() => SubidaStockAmazonJobsService.EjecutarEnsayo(usuario)))
        {
        }

        internal StockAmazonSubidaController(Func<bool, Task<ResultadoStockAmazonSombra>> obtenerSombra, Func<bool> sombraEncendida,
            ILectorParametrosUsuario parametros, Func<IRepositorioSubidaStockAmazon> repositorio, Func<string, string> encolar, Func<DateTime> ahoraUtc = null)
        {
            this.obtenerSombra = obtenerSombra;
            this.sombraEncendida = sombraEncendida;
            this.parametros = parametros;
            this.repositorio = repositorio;
            this.encolar = encolar;
            this.ahoraUtc = ahoraUtc ?? (() => DateTime.UtcNow);
        }

        // GET api/CanalesExternos/Amazon/Stock/Subida?recalcular=false
        /// <summary>
        /// 200 <see cref="SubidaStockAmazonDTO"/>: el interruptor, qué subiría AHORA cada SKU de la lista o por qué no, y las últimas pasadas. Solo
        /// lectura. Con la última pasada de la sombra (hasta 12 horas); <paramref name="recalcular"/> la rehace. 403 los demás.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/CanalesExternos/Amazon/Stock/Subida")]
        [ResponseType(typeof(SubidaStockAmazonDTO))]
        public async Task<IHttpActionResult> GetSubida(bool recalcular = false)
        {
            if (!TienePermiso())
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            ParametrosSubidaStockAmazon p = ParametrosSubidaStockAmazon.Leer(parametros);
            ResultadoStockAmazonSombra sombra = null;
            if (sombraEncendida() && p.Skus.Count > 0)
            {
                try
                {
                    sombra = await obtenerSombra(recalcular).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Sin cálculo se responde igual (MotivoGeneral lo dice): el rastro de las pasadas tiene que poder verse
                    ElmahHelper.Log(new Exception($"{SubidaStockAmazonJobsService.ETIQUETA} No se ha podido calcular el stock para enseñarlo: {ex.Message}", ex));
                }
            }
            PlanSubidaStockAmazon plan = ReglaSubidaStockAmazon.Planificar(sombra, p, ahoraUtc());
            IRepositorioSubidaStockAmazon rastro = repositorio();
            bool tabla = rastro.TablaExiste();
            return Ok(new SubidaStockAmazonDTO
            {
                Interruptor = p.Modo.ToString(),
                TopePorSku = p.TopePorSku,
                MaximoPorPasada = p.MaximoPorPasada,
                PorcentajeACero = p.PorcentajeACero,
                HorasInforme = p.HorasInforme,
                TablaCreada = tabla,
                Calculado = sombra?.Calculado,
                FechaInformeAmazonUtc = sombra?.FechaInformeAmazonUtc,
                MotivoGeneral = !tabla ? ServicioSubidaStockAmazon.MOTIVO_SIN_TABLA
                    : !sombraEncendida() ? StockAmazonSombraController.MENSAJE_APAGADO
                    : plan.MotivoGeneral,
                Skus = plan.Filas,
                UltimasPasadas = tabla ? Agrupar(rastro.LeerUltimasPasadas(PASADAS)) : new List<PasadaSubidaStockAmazonDTO>()
            });
        }

        // POST api/CanalesExternos/Amazon/Stock/Subida/Ensayo
        /// <summary>
        /// 202: encola una pasada en ENSAYO (informe y cálculo nuevos; Amazon valida y no cambia nada), sin tocar el interruptor. El resultado, en
        /// el GET. 400 sin SKU en la lista; 403 los demás; 503 sin la tabla o con la sombra apagada.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/CanalesExternos/Amazon/Stock/Subida/Ensayo")]
        [ResponseType(typeof(EnsayoSubidaStockAmazonDTO))]
        public IHttpActionResult PostEnsayo()
        {
            if (!TienePermiso())
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO);
            }
            if (ParametrosSubidaStockAmazon.Leer(parametros).Skus.Count == 0)
            {
                return BadRequest($"{ReglaSubidaStockAmazon.MOTIVO_LISTA_VACIA} Póngalos en el parámetro {ParametrosSubidaStockAmazon.CLAVE_SKUS}, usuario «(defecto)».");
            }
            if (!sombraEncendida())
            {
                return Content(HttpStatusCode.ServiceUnavailable, StockAmazonSombraController.MENSAJE_APAGADO);
            }
            if (!repositorio().TablaExiste())
            {
                return Content(HttpStatusCode.ServiceUnavailable, ServicioSubidaStockAmazon.MOTIVO_SIN_TABLA);
            }
            return Content(HttpStatusCode.Accepted, new EnsayoSubidaStockAmazonDTO
            {
                JobId = encolar(User.Identity.Name),
                Mensaje = "Ensayo en marcha: no va a cambiar nada en Amazon. Puede tardar unos minutos; el resultado sale en GET api/CanalesExternos/Amazon/Stock/Subida."
            });
        }

        private static List<PasadaSubidaStockAmazonDTO> Agrupar(List<RastroSubidaStockAmazon> filas)
            => filas.GroupBy(f => f.Pasada).Select(g => new PasadaSubidaStockAmazonDTO
            {
                Pasada = g.Key,
                Fecha = g.First().Fecha,
                Usuario = g.First().Usuario,
                Modo = g.First().Modo,
                Filas = g.ToList()
            }).ToList();

        private bool TienePermiso()
            => User != null && !ValidadorAccesoCliente.EsClienteTienda(User) && (User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));
    }
}
