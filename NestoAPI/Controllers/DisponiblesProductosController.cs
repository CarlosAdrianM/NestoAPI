using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Collections.Generic;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Sugerencia 1555 (Carlos, 02/12/26): las unidades disponibles por almacén (ALG, REI, ALC) de VARIOS productos de una vez, para la
    /// pestaña «Kit» de la ficha de producto de Nesto (un componente por línea). Solo lectura; aparte de GET api/Productos, como los vecinos.
    /// </summary>
    public class DisponiblesProductosController : ApiController
    {
        public const string MENSAJE_SIN_PRODUCTOS = "Faltan los productos.";
        public const string MENSAJE_DEMASIADOS = "Son demasiados productos para una sola consulta.";
        public const string MENSAJE_SOLO_EMPLEADOS = "Esta consulta es solo para empleados.";

        private readonly Func<ILectorDisponiblesProductos> crearLector;

        public DisponiblesProductosController()
            : this(() => LectorDisponiblesProductosSql.DesdeConfiguracion())
        {
        }

        internal DisponiblesProductosController(Func<ILectorDisponiblesProductos> crearLector)
        {
            this.crearLector = crearLector ?? throw new ArgumentNullException(nameof(crearLector));
        }

        // GET api/Productos/Disponibles?productos=17404,30225,41521
        /// <summary>
        /// 200 [{Producto, CantidadDisponibleTotal, Almacenes [{Almacen, Stock, PendienteEntregar, PendienteReposicion, CantidadDisponible}]}],
        /// uno por producto pedido y en su orden (sin repetir); 400 sin productos o con más de <see cref="ReglaDisponiblesProductos.MAXIMO_PRODUCTOS"/>.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/Productos/Disponibles")]
        [ResponseType(typeof(List<DisponibleProductoDTO>))]
        public IHttpActionResult GetDisponibles(string productos)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return Content(System.Net.HttpStatusCode.Forbidden, MENSAJE_SOLO_EMPLEADOS);
            }
            List<string> lista = ReglaDisponiblesProductos.Normalizar((productos ?? string.Empty).Split(','));
            if (lista.Count == 0)
            {
                return BadRequest(MENSAJE_SIN_PRODUCTOS);
            }
            if (lista.Count > ReglaDisponiblesProductos.MAXIMO_PRODUCTOS)
            {
                return BadRequest(MENSAJE_DEMASIADOS);
            }
            IReadOnlyList<string> almacenes = ReglaDisponiblesProductos.ALMACENES;
            List<CantidadesStockAlmacen> filas = crearLector().Leer(lista, almacenes);
            return Ok(ReglaDisponiblesProductos.Montar(lista, almacenes, filas));
        }
    }
}
