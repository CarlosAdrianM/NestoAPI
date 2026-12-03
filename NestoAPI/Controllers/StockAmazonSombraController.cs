using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Infraestructure.Seguridad;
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
    /// <summary>Lo que devuelve el endpoint: la pasada (cacheada) y la página de diferencias pedida.</summary>
    public class StockAmazonSombraDTO
    {
        public DateTime Calculado { get; set; }
        public string InformeAmazon { get; set; }
        public DateTime? FechaInformeAmazonUtc { get; set; }
        public string EstrategiaDuplicados { get; set; }
        public ResumenStockAmazonDTO Resumen { get; set; }
        /// <summary>Las diferencias que cumplen el filtro (antes de paginar).</summary>
        public int TotalFiltradas { get; set; }
        public int Desde { get; set; }
        public int Limite { get; set; }
        public List<DiferenciaStockAmazonDTO> Diferencias { get; set; } = new List<DiferenciaStockAmazonDTO>();
        /// <summary>
        /// Enrique 03/12/26: TODOS los SKU de envío propio con sufijo «/N» (cuadren o no: <c>Motivo</c> null si cuadran), sin paginar y con el
        /// filtro <c>sku</c> aplicado, para comparar con el stock que él les pone a mano (los recambios antiguos de Staleks).
        /// </summary>
        public List<DiferenciaStockAmazonDTO> ConSufijo { get; set; } = new List<DiferenciaStockAmazonDTO>();
    }

    /// <summary>
    /// NestoAPI#917 corte 2: el stock de Amazon EN SOMBRA. Solo lectura: lo que hay en cada listado de envío propio frente a lo que
    /// mandaría NestoAPI, y por qué no cuadra. No escribe nada en Amazon ni en Nesto.
    /// </summary>
    public class StockAmazonSombraController : ApiController
    {
        public const int LIMITE_POR_DEFECTO = 200;
        public const int LIMITE_MAXIMO = 2000;
        public const string MENSAJE_SOLO_EMPLEADOS = "Esta consulta es solo para empleados.";
        public const string MENSAJE_APAGADO = "La comparación del stock de Amazon está apagada (ParametrosUsuario «(defecto)» "
            + InterruptorStockAmazonSombra.CLAVE + " = 0).";
        public const string MENSAJE_MOTIVO_NO_VALIDO = "El motivo no es válido. Valores: SkuNoReconocido, ProductoNoExiste, SufijoSinActualizar, "
            + "ACeroConStock, MasEnAmazonQueEnAlmacen, MenosEnAmazonQueEnAlmacen.";

        private readonly Func<bool, Task<ResultadoStockAmazonSombra>> obtener;
        private readonly Func<bool> encendido;

        public StockAmazonSombraController()
            : this(recalcular => CacheStockAmazonSombra.ObtenerAsync(() => CalcularConInformeReciente(), recalcular, DateTime.Now),
                  InterruptorStockAmazonSombra.Encendido)
        {
        }

        internal StockAmazonSombraController(Func<bool, Task<ResultadoStockAmazonSombra>> obtener, Func<bool> encendido)
        {
            this.obtener = obtener ?? throw new ArgumentNullException(nameof(obtener));
            this.encendido = encendido ?? throw new ArgumentNullException(nameof(encendido));
        }

        private static async Task<ResultadoStockAmazonSombra> CalcularConInformeReciente()
        {
            using (var db = new NVEntities())
            {
                return await ServicioStockAmazonSombra.Crear(db).CalcularAsync(refrescarInforme: false).ConfigureAwait(false);
            }
        }

        // GET api/CanalesExternos/Amazon/Stock/Sombra?motivo=ACeroConStock&sku=&desde=0&limite=200&recalcular=false
        /// <summary>
        /// 200 {Calculado, InformeAmazon, FechaInformeAmazonUtc, EstrategiaDuplicados, Resumen {Listados, EnvioPropio, Fba, Coinciden,
        /// Diferencias, ConTresDias, PorMotivo}, TotalFiltradas, Desde, Limite, Diferencias [{Sku, Producto, Asin, Nombre, EstadoListado,
        /// Tipo, UnidadesPorPack, CantidadAmazon, CantidadCalculada, DiasTramitacion, Origen, Motivo}]}. Sin <paramref name="recalcular"/>
        /// devuelve la última pasada (la del job de las 6:40 o la de una llamada anterior, de menos de 12 horas); con él, recalcula con el
        /// informe de Amazon más reciente (de menos de 20 horas, o uno nuevo). 400 motivo no válido; 403 cliente de la tienda; 503 apagado.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/CanalesExternos/Amazon/Stock/Sombra")]
        [ResponseType(typeof(StockAmazonSombraDTO))]
        public async Task<IHttpActionResult> GetSombra(string motivo = null, string sku = null, int desde = 0, int limite = LIMITE_POR_DEFECTO,
            bool recalcular = false)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SOLO_EMPLEADOS);
            }
            if (!string.IsNullOrWhiteSpace(motivo) && !Enum.TryParse(motivo.Trim(), true, out MotivoDiferenciaStockAmazon _))
            {
                return BadRequest(MENSAJE_MOTIVO_NO_VALIDO);
            }
            if (!encendido())
            {
                return Content(HttpStatusCode.ServiceUnavailable, MENSAJE_APAGADO);
            }

            ResultadoStockAmazonSombra resultado = await obtener(recalcular).ConfigureAwait(false);
            return Ok(Filtrar(resultado, motivo, sku, desde, limite));
        }

        internal static StockAmazonSombraDTO Filtrar(ResultadoStockAmazonSombra resultado, string motivo, string sku, int desde, int limite)
        {
            int inicio = Math.Max(0, desde);
            int tope = limite <= 0 ? LIMITE_POR_DEFECTO : Math.Min(limite, LIMITE_MAXIMO);
            IEnumerable<DiferenciaStockAmazonDTO> filtradas = resultado?.Diferencias ?? new List<DiferenciaStockAmazonDTO>();
            if (!string.IsNullOrWhiteSpace(motivo))
            {
                filtradas = filtradas.Where(d => string.Equals(d.Motivo, motivo.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            IEnumerable<DiferenciaStockAmazonDTO> conSufijo = resultado?.ConSufijo ?? new List<DiferenciaStockAmazonDTO>();
            if (!string.IsNullOrWhiteSpace(sku))
            {
                string buscado = sku.Trim();
                filtradas = filtradas.Where(d => (d.Sku ?? string.Empty).IndexOf(buscado, StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(d.Producto, buscado, StringComparison.OrdinalIgnoreCase));
                conSufijo = conSufijo.Where(d => (d.Sku ?? string.Empty).IndexOf(buscado, StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(d.Producto, buscado, StringComparison.OrdinalIgnoreCase));
            }
            List<DiferenciaStockAmazonDTO> lista = filtradas.ToList();
            return new StockAmazonSombraDTO
            {
                Calculado = resultado?.Calculado ?? DateTime.MinValue,
                InformeAmazon = resultado?.InformeAmazon,
                FechaInformeAmazonUtc = resultado?.FechaInformeAmazonUtc,
                EstrategiaDuplicados = resultado?.EstrategiaDuplicados,
                Resumen = resultado?.Resumen ?? new ResumenStockAmazonDTO(),
                TotalFiltradas = lista.Count,
                Desde = inicio,
                Limite = tope,
                Diferencias = lista.Skip(inicio).Take(tope).ToList(),
                ConSufijo = conSufijo.ToList()
            };
        }
    }
}
