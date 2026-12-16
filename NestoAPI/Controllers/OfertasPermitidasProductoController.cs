using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.OfertasCombinadas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Mantenimiento de las ofertas permitidas de un PRODUCTO: los "6+2" de toda la vida.
    ///
    /// Hasta ahora solo se metían desde Nesto viejo, y allí no se les puede poner fecha porque la
    /// tabla no tenía columnas de fecha: apagar una oferta era borrar la fila y acordarse. Caso que
    /// lo motivó: la petición por correo del 31/08/2026 de poner el 6+2 del producto 44724 — el
    /// mismo producto que ese día dejó dos errores en ELMAH ("No se encuentra autorización para la
    /// oferta del producto 44724") de pedidos rebotando antes de que la oferta existiera.
    ///
    /// Gestiona SOLO las ofertas generales. Las de un cliente concreto se quedan fuera a propósito:
    /// son otra cosa y su sitio es la ficha de ese cliente (decisión de Carlos, 31/08/2026). Si se
    /// colaran aquí, se podría borrar desde una pantalla general un acuerdo con un cliente.
    ///
    /// La vigencia la respeta <see cref="ServicioPrecios.BuscarOfertasPermitidas"/>, que es el
    /// único punto de lectura de la tabla: una oferta con la fecha pasada deja de autorizar el
    /// pedido. No hace falta republicar nada — esta tabla no viaja a la tienda, autoriza pedidos.
    /// NestoAPI#877 (09/12/26): SALVO las ofertas con Audiencia 1 o 2, que viajan a la tienda como mensaje «Ofertas»
    /// (Infraestructure/Sincronizacion/OfertasTienda, interruptor Tienda.PublicarOfertas). Al guardar o borrar una que tenía o tiene
    /// audiencia se programa su publicación (activa o retirada); la fecha de fin viaja en el mensaje y la tienda la respeta.
    /// </summary>
    [Authorize]
    public class OfertasPermitidasProductoController : ApiController
    {
        /// <summary>Decisión de Carlos (02/12/26): la casilla «Acumulable con precio especial» solo la cambian Compras y Dirección.</summary>
        public const string MENSAJE_SIN_PERMISO_ACUMULABLE = "Solo Compras o Dirección pueden marcar una oferta como acumulable con el precio especial.";

        private readonly NVEntities db;
        private readonly IRepositorioAcumulaPrecioEspecial acumulables;
        private readonly IRepositorioAudienciaOferta audiencias;
        private readonly IProgramadorOfertasTienda programador;

        public OfertasPermitidasProductoController()
            : this(new NVEntities())
        {
        }

        public OfertasPermitidasProductoController(NVEntities context)
            : this(context, new RepositorioAcumulaPrecioEspecial())
        {
        }

        /// <param name="acumulables">NestoAPI#589 corte 2: la casilla «Acumulable con precio especial», fuera del EDMX.</param>
        public OfertasPermitidasProductoController(NVEntities context, IRepositorioAcumulaPrecioEspecial acumulables)
            : this(context, acumulables, null, null)
        {
        }

        /// <param name="audiencias">NestoAPI#877: OfertasPermitidas.Audiencia (a quién se publica en la tienda), fuera del EDMX.</param>
        /// <param name="programador">NestoAPI#877: la publicación de la oferta en la tienda tras guardarla (Hangfire, con su interruptor).</param>
        public OfertasPermitidasProductoController(NVEntities context, IRepositorioAcumulaPrecioEspecial acumulables,
            IRepositorioAudienciaOferta audiencias, IProgramadorOfertasTienda programador)
        {
            db = context;
            this.acumulables = acumulables ?? new RepositorioAcumulaPrecioEspecial();
            this.audiencias = audiencias ?? new RepositorioAudienciaOferta();
            this.programador = programador ?? new ProgramadorOfertasTiendaHangfire();
        }

        /// <param name="incluirCaducadas">Las que ya pasaron su FechaHasta. Por defecto no salen.</param>
        [HttpGet]
        [Route("api/OfertasPermitidasProducto")]
        [ResponseType(typeof(List<OfertaPermitidaProductoDTO>))]
        public async Task<IHttpActionResult> GetOfertasPermitidasProducto(bool incluirCaducadas = false)
        {
            DateTime hoy = DateTime.Today;

            List<OfertaPermitida> ofertas = await Generales().OrderBy(o => o.Número).ToListAsync().ConfigureAwait(false);

            if (!incluirCaducadas)
            {
                ofertas = ofertas.Where(o => o.FechaHasta == null || o.FechaHasta >= hoy).ToList();
            }

            Dictionary<string, string> nombres = await NombresDe(ofertas).ConfigureAwait(false);
            // Una sola lectura para todas las filas (sin la columna, vacía: todas en false).
            HashSet<int> marcadas = await acumulables.MarcadasAsync(db).ConfigureAwait(false);
            // NestoAPI#877: también una sola lectura de las audiencias (sin la columna, todas 0), y desde el 16/12/26 con el «Para quién».
            Dictionary<int, PublicoOferta> publicos = await audiencias.LeerPublicoTodasAsync(db).ConfigureAwait(false);
            return Ok(ofertas.Select(o => ADto(o, nombres, hoy, marcadas.Contains(o.NºOrden),
                publicos.TryGetValue(o.NºOrden, out PublicoOferta p) ? p : PublicoOferta.Ninguno())).ToList());
        }

        /// <summary>
        /// Decisión de Carlos (02/12/26): si el usuario puede cambiar la casilla «Acumulable con precio especial»
        /// (Compras, Dirección o Informática). Para que Nesto la deshabilite a quien no puede.
        /// </summary>
        [HttpGet]
        [Route("api/OfertasPermitidasProducto/PuedeMarcarAcumulable")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeMarcarAcumulable()
        {
            return Ok(PuedeMarcarAcumulable(User));
        }

        /// <summary>
        /// Decisión de Carlos (02/12/26): si el usuario puede crear, cambiar o borrar ofertas (Compras, Dirección o Informática;
        /// <see cref="PermisoOfertas"/>). Para que Nesto apague los botones de guardar y borrar a quien no puede.
        /// </summary>
        [HttpGet]
        [Route("api/OfertasPermitidasProducto/PuedeGuardar")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeGuardar()
        {
            return Ok(PermisoOfertas.PuedeGuardar(User));
        }

        [HttpPost]
        [Route("api/OfertasPermitidasProducto")]
        [ResponseType(typeof(OfertaPermitidaProductoDTO))]
        public async Task<IHttpActionResult> PostOfertaPermitidaProducto([FromBody] OfertaPermitidaProductoCreateDTO dto)
        {
            // Carlos 02/12/26: las ofertas solo las guardan Compras y Dirección. Antes que nada (ni se valida).
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            // En una oferta nueva la casilla «guardada» es false: solo un true la cambia.
            if (dto != null && CambiaLaMarca(dto.AcumulaPrecioEspecial, false) && !PuedeMarcarAcumulable(User))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ACUMULABLE);
            }

            string error = await Validar(dto, null).ConfigureAwait(false);
            if (error != null)
            {
                return BadRequest(error);
            }
            // Ofertas para profesionales (Carlos 16/12/26): «Para quién» y «En la web» (o la audiencia de los clientes de antes), coherentes.
            ResultadoPublicoOferta publico = ReglaDestinatariosOferta.Resolver(PublicoOferta.Ninguno(), dto.Destinatarios, dto.EnLaWeb, dto.Audiencia, dto.Denegar);
            if (publico.Error != null)
            {
                return BadRequest(publico.Error);
            }

            OfertaPermitida oferta = new OfertaPermitida
            {
                Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Número = dto.Producto.Trim(),
                CantidadConPrecio = dto.CantidadConPrecio,
                CantidadRegalo = dto.CantidadRegalo,
                Denegar = dto.Denegar,
                FiltroProducto = string.IsNullOrWhiteSpace(dto.FiltroProducto) ? null : dto.FiltroProducto.Trim(),
                FechaDesde = dto.FechaDesde,
                FechaHasta = dto.FechaHasta,
                Usuario = UsuarioAuditoriaHelper.Resolver(User, null),
                FechaModificación = DateTime.Now
            };

            _ = db.OfertasPermitidas.Add(oferta);
            bool acumula = false;
            // NestoAPI#877: la audiencia (y desde el 16/12/26 el «Para quién») va en la MISMA transacción que la oferta y su casilla (la de
            // fuera abre la transacción). En el POST se escribe siempre (sin campos: sin elegir y fuera de la web).
            PublicoOferta guardado = await audiencias.GuardarPublicoAsync(db,
                async () => acumula = await acumulables.GuardarAsync(db, () => db.SaveChangesAsync(), () => oferta.NºOrden,
                    dto.AcumulaPrecioEspecial ?? false).ConfigureAwait(false),
                () => oferta.NºOrden, publico.Publico).ConfigureAwait(false);
            OfertasQueAcumulanPrecioEspecial.Invalidar();
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(oferta.Empresa, oferta.NºOrden, AudienciasOferta.NINGUNA, guardado.Audiencia);

            return Ok(ADto(oferta, await NombresDe(new List<OfertaPermitida> { oferta }).ConfigureAwait(false), DateTime.Today, acumula, guardado));
        }

        [HttpPut]
        [Route("api/OfertasPermitidasProducto/{nOrden:int}")]
        [ResponseType(typeof(OfertaPermitidaProductoDTO))]
        public async Task<IHttpActionResult> PutOfertaPermitidaProducto(int nOrden, [FromBody] OfertaPermitidaProductoCreateDTO dto)
        {
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            OfertaPermitida oferta = await Generales().FirstOrDefaultAsync(o => o.NºOrden == nOrden).ConfigureAwait(false);
            if (oferta == null)
            {
                return NotFound();
            }

            // null o el mismo valor que ya tiene: se guarda el resto como siempre. Solo leemos la marca si hace falta.
            if (dto != null && dto.AcumulaPrecioEspecial.HasValue && !PuedeMarcarAcumulable(User))
            {
                bool actual = (await acumulables.MarcadasAsync(db).ConfigureAwait(false)).Contains(nOrden);
                if (CambiaLaMarca(dto.AcumulaPrecioEspecial, actual))
                {
                    return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_ACUMULABLE);
                }
            }

            string error = await Validar(dto, nOrden).ConfigureAwait(false);
            if (error != null)
            {
                return BadRequest(error);
            }
            // NestoAPI#877: el público de antes, para retirar de la tienda la que deja de publicarse. Ofertas para profesionales (16/12/26):
            // lo que llega se resuelve contra lo guardado (null = no tocar).
            PublicoOferta anterior = await audiencias.LeerPublicoAsync(db, nOrden).ConfigureAwait(false);
            ResultadoPublicoOferta publico = ReglaDestinatariosOferta.Resolver(anterior, dto.Destinatarios, dto.EnLaWeb, dto.Audiencia, dto.Denegar);
            if (publico.Error != null)
            {
                return BadRequest(publico.Error);
            }

            oferta.Número = dto.Producto.Trim();
            oferta.CantidadConPrecio = dto.CantidadConPrecio;
            oferta.CantidadRegalo = dto.CantidadRegalo;
            oferta.Denegar = dto.Denegar;
            oferta.FiltroProducto = string.IsNullOrWhiteSpace(dto.FiltroProducto) ? null : dto.FiltroProducto.Trim();
            oferta.FechaDesde = dto.FechaDesde;
            oferta.FechaHasta = dto.FechaHasta;
            oferta.Usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            oferta.FechaModificación = DateTime.Now;

            // null = cliente que no manda el campo: la marca (y el público) se quedan como estén.
            bool acumula = false;
            PublicoOferta guardado = await audiencias.GuardarPublicoAsync(db,
                async () => acumula = await acumulables.GuardarAsync(db, () => db.SaveChangesAsync(), () => oferta.NºOrden,
                    dto.AcumulaPrecioEspecial).ConfigureAwait(false),
                () => oferta.NºOrden, publico.Cambia ? publico.Publico : null).ConfigureAwait(false);
            OfertasQueAcumulanPrecioEspecial.Invalidar();
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(oferta.Empresa, oferta.NºOrden, anterior.Audiencia, guardado.Audiencia);

            return Ok(ADto(oferta, await NombresDe(new List<OfertaPermitida> { oferta }).ConfigureAwait(false), DateTime.Today, acumula, guardado));
        }

        [HttpDelete]
        [Route("api/OfertasPermitidasProducto/{nOrden:int}")]
        public async Task<IHttpActionResult> DeleteOfertaPermitidaProducto(int nOrden)
        {
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            OfertaPermitida oferta = await Generales().FirstOrDefaultAsync(o => o.NºOrden == nOrden).ConfigureAwait(false);
            if (oferta == null)
            {
                return NotFound();
            }

            // NestoAPI#877: si estaba en la web, la tienda la retira.
            byte audienciaAnterior = await audiencias.LeerAsync(db, nOrden).ConfigureAwait(false);
            string empresa = oferta.Empresa;
            _ = db.OfertasPermitidas.Remove(oferta);
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            OfertasQueAcumulanPrecioEspecial.Invalidar();
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(empresa, nOrden, audienciaAnterior, AudienciasOferta.NINGUNA);

            return Ok();
        }

        /// <summary>
        /// NestoAPI#877: programa la publicación en la tienda si la oferta tenía o tiene audiencia (el job decide activa o retirada con
        /// el estado de ese momento). Con el interruptor Tienda.PublicarOfertas apagado no programa nada. Nunca lanza.
        /// </summary>
        private void AvisarTienda(string empresa, int nOrden, byte audienciaAnterior, byte audienciaActual)
        {
            if (ReglaOfertaTienda.HayQueAvisar(audienciaAnterior, audienciaActual))
            {
                programador.Programar(empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO, nOrden, audienciaAnterior,
                    UsuarioAuditoriaHelper.Resolver(User, null));
            }
        }

        // -----------------------------------------------------------------------------------

        /// <summary>
        /// Compras y Dirección (decisión de Carlos, 02/12/26); Informática, como en el resto del repo, para probar. La MISMA regla
        /// que guardar cualquier oferta (<see cref="PermisoOfertas.PuedeGuardar"/>): con el guardado entero cerrado a esos grupos,
        /// esta comprobación de la casilla ya no se alcanza sin permiso, pero se deja por si un día se separan.
        /// </summary>
        internal static bool PuedeMarcarAcumulable(IPrincipal usuario) => PermisoOfertas.PuedeGuardar(usuario);

        /// <summary>Si lo que llega cambia la casilla guardada. null (cliente viejo) nunca la cambia.</summary>
        internal static bool CambiaLaMarca(bool? pedido, bool guardado) => pedido.HasValue && pedido.Value != guardado;

        /// <summary>
        /// Las ofertas de producto GENERALES. El filtro de Cliente es lo que impide que desde esta
        /// pantalla se toque un acuerdo con un cliente concreto.
        /// </summary>
        private IQueryable<OfertaPermitida> Generales()
        {
            return db.OfertasPermitidas.Where(o => o.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                && o.Cliente == null
                && o.Número != null);
        }

        private async Task<Dictionary<string, string>> NombresDe(List<OfertaPermitida> ofertas)
        {
            List<string> numeros = ofertas.Select(o => o.Número).Distinct().ToList();
            if (!numeros.Any())
            {
                return new Dictionary<string, string>();
            }

            var filas = await db.Productos
                .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && numeros.Contains(p.Número))
                .Select(p => new { p.Número, p.Nombre })
                .ToListAsync().ConfigureAwait(false);

            // El diccionario va con la clave RECORTADA porque Número es char(15) y los valores que
            // llegan de una y otra tabla pueden traer relleno distinto.
            return filas.GroupBy(f => f.Número.Trim())
                        .ToDictionary(g => g.Key, g => g.First().Nombre?.Trim());
        }

        private async Task<string> Validar(OfertaPermitidaProductoCreateDTO dto, int? idQueSeEdita)
        {
            if (dto == null)
            {
                return "No ha llegado ninguna oferta";
            }
            if (string.IsNullOrWhiteSpace(dto.Producto))
            {
                return "El producto es obligatorio";
            }
            if (dto.CantidadConPrecio < 1)
            {
                return "La cantidad con precio tiene que ser al menos 1";
            }
            if (dto.CantidadRegalo < 1)
            {
                return "La cantidad de regalo tiene que ser al menos 1";
            }
            if (dto.Denegar && dto.AcumulaPrecioEspecial == true)
            {
                // Nesto#506: una oferta denegada no autoriza nada, así que no puede acumular el precio especial.
                return "Una oferta denegada no puede ser acumulable con precio especial";
            }
            if (!AudienciasOferta.EsValida(dto.Audiencia))
            {
                return AudienciasOferta.MENSAJE_NO_VALIDA;
            }
            if (!DestinatariosOferta.EsValidoEnEntrada(dto.Destinatarios))
            {
                return DestinatariosOferta.MENSAJE_NO_VALIDO;
            }
            if (dto.Denegar && (dto.Audiencia > AudienciasOferta.NINGUNA || dto.EnLaWeb == true))
            {
                // NestoAPI#877: una denegación no autoriza nada, así que no hay nada que publicar en la web. (El resto de la coherencia del
                // público, con lo guardado, en ReglaDestinatariosOferta.Resolver.)
                return AudienciasOferta.MENSAJE_DENEGADA;
            }
            string errorFechas = Vigencia.ErrorDeRango(dto.FechaDesde, dto.FechaHasta);
            if (errorFechas != null)
            {
                return errorFechas;
            }

            string producto = dto.Producto.Trim();
            bool existe = await db.Productos
                .AnyAsync(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Número == producto)
                .ConfigureAwait(false);
            if (!existe)
            {
                return $"El producto {producto} no existe";
            }

            return await ValidarDuplicada(dto, idQueSeEdita).ConfigureAwait(false);
        }

        /// <summary>
        /// Dos filas de la MISMA oferta (mismo producto, mismo filtro y mismo N+M) vigentes A LA VEZ
        /// son ambiguas: sobran o se contradicen (una autoriza y otra deniega el mismo N+M). Encadenarlas
        /// (una acaba, la siguiente empieza) sí vale, que es justo para lo que están las fechas.
        /// <para>Sugerencia 542 (Manuel): ofertas DISTINTAS del mismo producto sí conviven (44731 tiene un
        /// 6+1 denegado y un 10+1; 45305, un 6+1 y un 6+2): las reglas se combinan por N+M en
        /// ReglasOfertasPermitidas, así que no hay ambigüedad.</para>
        /// </summary>
        private async Task<string> ValidarDuplicada(OfertaPermitidaProductoCreateDTO dto, int? idQueSeEdita)
        {
            string producto = dto.Producto.Trim();
            string filtro = string.IsNullOrWhiteSpace(dto.FiltroProducto) ? null : dto.FiltroProducto.Trim();

            List<OfertaPermitida> mismas = await Generales().ToListAsync().ConfigureAwait(false);

            OfertaPermitida choca = mismas.FirstOrDefault(o =>
                o.NºOrden != (idQueSeEdita ?? 0)
                && o.Número?.Trim() == producto
                && (o.FiltroProducto?.Trim() ?? string.Empty) == (filtro ?? string.Empty)
                && o.CantidadConPrecio == dto.CantidadConPrecio
                && o.CantidadRegalo == dto.CantidadRegalo
                && SeSolapan(o.FechaDesde, o.FechaHasta, dto.FechaDesde, dto.FechaHasta));

            return choca == null
                ? null
                : $"Ya hay otra oferta {dto.CantidadConPrecio}+{dto.CantidadRegalo} del producto {producto} cuyas fechas se solapan (nº {choca.NºOrden}). " +
                  "La misma oferta dos veces vigente a la vez sobra o se contradice";
        }

        /// <summary>Dos rangos con extremos abiertos (null = sin límite) se solapan si cada uno
        /// empieza antes de que acabe el otro.</summary>
        internal static bool SeSolapan(DateTime? desdeA, DateTime? hastaA, DateTime? desdeB, DateTime? hastaB)
        {
            return Vigencia.SeSolapan(desdeA, hastaA, desdeB, hastaB);
        }

        private static OfertaPermitidaProductoDTO ADto(OfertaPermitida oferta, Dictionary<string, string> nombres, DateTime hoy, bool acumulaPrecioEspecial,
            PublicoOferta publico)
        {
            publico = publico ?? PublicoOferta.Ninguno();
            string producto = oferta.Número?.Trim();
            return new OfertaPermitidaProductoDTO
            {
                NOrden = oferta.NºOrden,
                Empresa = oferta.Empresa?.Trim(),
                Producto = producto,
                ProductoNombre = producto != null && nombres.ContainsKey(producto) ? nombres[producto] : null,
                CantidadConPrecio = oferta.CantidadConPrecio,
                CantidadRegalo = oferta.CantidadRegalo,
                Denegar = oferta.Denegar,
                FiltroProducto = oferta.FiltroProducto?.Trim(),
                AcumulaPrecioEspecial = acumulaPrecioEspecial,
                Audiencia = publico.Audiencia,
                Destinatarios = publico.Destinatarios,
                EnLaWeb = publico.EnLaWeb,
                FechaDesde = oferta.FechaDesde,
                FechaHasta = oferta.FechaHasta,
                Vigente = Vigencia.EsVigente(oferta, hoy),
                Usuario = oferta.Usuario?.Trim(),
                FechaModificacion = oferta.FechaModificación
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
