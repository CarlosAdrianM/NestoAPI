using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Novedad 1564 (Carlos 10/12/26): en una tienda, la clienta paga todo, se lleva lo que hay y lo que falta se le sirve cuando haya, por
    /// ruta desde Algete o recogiéndolo en la tienda. LA REGLA: <see cref="ReglaRecogerTienda"/>; el servicio,
    /// <see cref="ServicioPagarTodoYServirLoQueFalta"/>. Aparte de PedidosVentaController para no engordarlo.
    /// </summary>
    [Authorize]
    [Infraestructure.Seguridad.CerradoAClientesTienda]
    [RoutePrefix("api/PedidosVenta")]
    public class PedidosVentaRecogerTiendaController : ApiController
    {
        /// <summary>Sustituibles en los tests.</summary>
        internal IRepositorioRecogerTienda Repositorio { get; set; } = new RepositorioRecogerTienda();
        internal Func<Infraestructure.NotasEntrega.ModoNotaEntregaAutomatica> ModoNotaEntrega { get; set; }
        internal Func<int, Task<List<RecogerNestoViejoDTO>>> LeerRecogerNestoViejo { get; set; } = LectorRecogerNestoViejo.Leer;

        // POST api/PedidosVenta/1/931000/PagarTodoYServirLoQueFalta   { "Entrega": "RecogeEnTienda", "Ensayo": true }
        /// <summary>
        /// La API calcula cuánto se lleva hoy la clienta y cuánto queda (el <c>Recoger</c> de cada línea) con el disponible de la tienda; el
        /// cliente no manda números. Con Ensayo (por defecto) no escribe: dice qué pasará, con un Mensaje de usted para confirmar. De verdad:
        /// Recoger de cada línea y rastro en Modificaciones (Tabla «PedidoRecogerTienda», con la entrega) en una transacción; al crear el albarán,
        /// la nota de entrega de lo que falta nace en Algete con fecha y «en cuanto haya stock» (Ruta) o en la tienda con la fecha de la próxima
        /// reposición (RecogeEnTienda). 400 de usted si no se puede (también «Hay stock en la tienda para todo el pedido…»), 403 sin permiso,
        /// 404 sin pedido, 409 PEDIDO_CAMBIADO si una línea cambió entre la lectura y la escritura (no se escribe nada).
        /// </summary>
        [HttpPost]
        [Route("{empresa}/{pedido:int}/PagarTodoYServirLoQueFalta")]
        [ResponseType(typeof(ResultadoPagarTodoYServirLoQueFaltaDTO))]
        public async Task<IHttpActionResult> PostPagarTodoYServirLoQueFalta(string empresa, int pedido, [FromBody] PeticionPagarTodoYServirLoQueFaltaDTO peticion)
        {
            try
            {
                string usuario = UsuarioAuditoriaHelper.Resolver(User, User?.Identity?.Name);
                ResultadoServicioRecogerTienda r = await new ServicioPagarTodoYServirLoQueFalta(Repositorio, ModoNotaEntrega)
                    .Ejecutar(empresa, pedido, peticion, User, usuario).ConfigureAwait(true);
                switch (r.Estado)
                {
                    case 200: return Ok(r.Datos);
                    case 403: return Content(HttpStatusCode.Forbidden, new { Message = r.Motivo });
                    case 404: return Content(HttpStatusCode.NotFound, new { Message = r.Motivo });
                    case 409: return Content(HttpStatusCode.Conflict, new { Message = r.Motivo, r.Codigo });
                    default: return Content(HttpStatusCode.BadRequest, new { Message = r.Motivo });
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        // GET api/PedidosVenta/RecogerNestoViejo?dias=30
        /// <summary>
        /// Novedad 1564 (solo lectura): los cambios de «recoger» hechos a mano en Nesto viejo que apunta el disparador de
        /// Scripts/Issue1564_LinPedidoVta_RecogerNestoViejo.sql (dbo.NestoViejoSombra, Operacion «RecogerLinea»), los más recientes primero, de
        /// los últimos <paramref name="dias"/> (1..365, por defecto 30). Sin el script lanzado, lista vacía. Dirección e Informática.
        /// </summary>
        [HttpGet]
        [Route("RecogerNestoViejo")]
        [ResponseType(typeof(List<RecogerNestoViejoDTO>))]
        public async Task<IHttpActionResult> GetRecogerNestoViejo(int dias = 30)
        {
            if (!(User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Dirección e Informática pueden ver este registro." });
            }
            int limitados = Math.Max(1, Math.Min(365, dias));
            return Ok(await LeerRecogerNestoViejo(limitados).ConfigureAwait(true));
        }
    }

    /// <summary>Novedad 1564: un cambio de «recoger» de Nesto viejo (fila de dbo.NestoViejoSombra).</summary>
    public class RecogerNestoViejoDTO
    {
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        /// <summary>«Sombra» (se dejó hacer), «Permitido» (usuario con excepción) o «Bloqueado».</summary>
        public string Resultado { get; set; }
        /// <summary>«empresa/pedido/nº orden».</summary>
        public string Clave { get; set; }
        /// <summary>Producto, recoger antes → después, cantidad, almacén y lo que mandó Nesto viejo.</summary>
        public string Detalle { get; set; }
    }

    /// <summary>Novedad 1564: lectura de dbo.NestoViejoSombra (fuera del EDMX). Sin la tabla (script sin lanzar), lista vacía.</summary>
    public static class LectorRecogerNestoViejo
    {
        public const string OPERACION = "RecogerLinea";

        internal const string SQL = @"
            SELECT TOP (2000) CAST(Fecha AS datetime) AS Fecha, Usuario, Resultado, Clave, Detalle
            FROM dbo.NestoViejoSombra WITH (NOLOCK)
            WHERE Operacion = @p0 AND Fecha >= @p1
            ORDER BY Id DESC";

        public static async Task<List<RecogerNestoViejoDTO>> Leer(int dias)
        {
            using (var db = new NVEntities())
            {
                try
                {
                    return await db.Database.SqlQuery<RecogerNestoViejoDTO>(SQL, OPERACION, DateTime.Today.AddDays(-dias))
                        .ToListAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (EsTablaQueNoExiste(ex))
                {
                    return new List<RecogerNestoViejoDTO>(); // dbo.NestoViejoSombra no existe todavía
                }
            }
        }

        private static bool EsTablaQueNoExiste(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is SqlException sql && sql.Number == 208)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
