using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.OfertasAutorizadas;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.OfertasCombinadas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class OfertasPermitidasFamiliaController : ApiController
    {
        private NVEntities db;
        private readonly IRepositorioAudienciaOferta audiencias;
        private readonly IProgramadorOfertasTienda programador;

        public OfertasPermitidasFamiliaController()
            : this(new NVEntities())
        {
        }

        public OfertasPermitidasFamiliaController(NVEntities context)
            : this(context, null, null)
        {
        }

        /// <param name="audiencias">NestoAPI#877: OfertasPermitidas.Audiencia (a quién se publica en la tienda), fuera del EDMX.</param>
        /// <param name="programador">NestoAPI#877: la publicación de la oferta en la tienda tras guardarla (Hangfire, con su interruptor).</param>
        public OfertasPermitidasFamiliaController(NVEntities context, IRepositorioAudienciaOferta audiencias, IProgramadorOfertasTienda programador)
        {
            db = context;
            this.audiencias = audiencias ?? new RepositorioAudienciaOferta();
            this.programador = programador ?? new ProgramadorOfertasTiendaHangfire();
        }

        [HttpGet]
        [Route("api/OfertasPermitidasFamilia")]
        [ResponseType(typeof(List<OfertaPermitidaFamiliaDTO>))]
        public async Task<IHttpActionResult> GetOfertasPermitidasFamilia(string empresa)
        {
            string empresaPadded = empresa.PadRight(3);
            var ofertas = await db.OfertasPermitidas
                .Where(o => o.Empresa == empresaPadded
                    && o.Cliente == null
                    && o.Número == null
                    && o.Familia != null)
                .OrderBy(o => o.NºOrden)
                .ToListAsync()
                .ConfigureAwait(false);

            // Cargar familias para enriquecer descripción
            var familiaIds = ofertas.Select(o => o.Familia).Distinct().ToList();
            var familias = await db.Familias
                .Where(f => f.Empresa == empresaPadded && familiaIds.Contains(f.Número))
                .ToDictionaryAsync(f => f.Número, f => f.Descripción)
                .ConfigureAwait(false);

            // NestoAPI#877: una sola lectura de las audiencias (sin la columna, todas 0), y desde el 16/12/26 con el «Para quién».
            Dictionary<int, PublicoOferta> publicos = await audiencias.LeerPublicoTodasAsync(db).ConfigureAwait(false);
            var dtos = ofertas.Select(o => MapToDTO(o, familias, publicos.TryGetValue(o.NºOrden, out PublicoOferta p) ? p : PublicoOferta.Ninguno())).ToList();
            return Ok(dtos);
        }

        [HttpGet]
        [Route("api/OfertasPermitidasFamilia/{nOrden:int}")]
        [ResponseType(typeof(OfertaPermitidaFamiliaDTO))]
        public async Task<IHttpActionResult> GetOfertaPermitidaFamilia(int nOrden)
        {
            var oferta = await db.OfertasPermitidas
                .FirstOrDefaultAsync(o => o.NºOrden == nOrden
                    && o.Cliente == null
                    && o.Número == null
                    && o.Familia != null)
                .ConfigureAwait(false);

            if (oferta == null)
            {
                return NotFound();
            }

            var familias = await db.Familias
                .Where(f => f.Empresa == oferta.Empresa && f.Número == oferta.Familia)
                .ToDictionaryAsync(f => f.Número, f => f.Descripción)
                .ConfigureAwait(false);

            return Ok(MapToDTO(oferta, familias, await audiencias.LeerPublicoAsync(db, nOrden).ConfigureAwait(false)));
        }

        [HttpPost]
        [Route("api/OfertasPermitidasFamilia")]
        [ResponseType(typeof(OfertaPermitidaFamiliaDTO))]
        public async Task<IHttpActionResult> PostOfertaPermitidaFamilia([FromBody] OfertaPermitidaFamiliaCreateDTO dto, [FromUri] string usuario)
        {
            // Carlos 02/12/26: las ofertas solo las guardan Compras y Dirección (PermisoOfertas, el mismo punto que la casilla Acumulable).
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var error = ValidarDTO(dto);
            if (error != null)
            {
                return BadRequest(error);
            }

            string empresaPadded = dto.Empresa.PadRight(3);

            // Validar que la familia existe. NestoAPI#481: se busca sin distinguir mayúsculas
            // (SQL ya lo hacía) y se graba el Número tal como está en Familias, no como lo tecleó
            // el usuario ("staleks" → "Staleks"): así lo que se ve en la pantalla de ofertas y en
            // los informes es siempre el nombre canónico de la familia.
            string familiaBuscada = dto.Familia.Trim().ToUpper();
            string familia = await db.Familias
                .Where(f => f.Empresa == empresaPadded && f.Número.Trim().ToUpper() == familiaBuscada)
                .Select(f => f.Número)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            if (familia == null)
            {
                return BadRequest($"La familia '{dto.Familia}' no existe en la empresa '{dto.Empresa}'");
            }

            // NestoAPI#564: un Nesto antiguo no manda SubGrupo ni Denegar → toda la familia y autorización.
            string subGrupo = NormalizarSubGrupo(dto.SubGrupo);
            bool denegar = dto.Denegar ?? false;

            var errorSubGrupo = await ValidarSubGrupo(empresaPadded, subGrupo).ConfigureAwait(false);
            if (errorSubGrupo != null)
            {
                return BadRequest(errorSubGrupo);
            }

            // Validar que no existe ya una oferta con misma Familia + FiltroProducto + SubGrupo + Denegar
            // vigente a la vez (sugerencia 643: con fechas que no se solapan sí se pueden encadenar).
            string filtro = dto.FiltroProducto?.Trim();
            if (await ExisteDuplicada(empresaPadded, null, familia, filtro, subGrupo, denegar, dto.FechaDesde, dto.FechaHasta).ConfigureAwait(false))
            {
                return BadRequest(MensajeDuplicada(dto.Familia, denegar));
            }

            // Ofertas para profesionales (Carlos 16/12/26): «Para quién» y «En la web» (o la audiencia de los Nesto de antes), coherentes.
            ResultadoPublicoOferta publico = ReglaDestinatariosOferta.Resolver(PublicoOferta.Ninguno(), dto.Destinatarios, dto.EnLaWeb, dto.Audiencia, denegar);
            if (publico.Error != null)
            {
                return BadRequest(publico.Error);
            }

            var oferta = new OfertaPermitida
            {
                Empresa = empresaPadded,
                Familia = familia,
                CantidadConPrecio = dto.CantidadConPrecio,
                CantidadRegalo = dto.CantidadRegalo,
                FiltroProducto = string.IsNullOrWhiteSpace(dto.FiltroProducto) ? null : dto.FiltroProducto.Trim(),
                SubGrupo = subGrupo,
                Denegar = denegar,
                FechaDesde = dto.FechaDesde?.Date,
                FechaHasta = dto.FechaHasta?.Date,
                Usuario = UsuarioAuditoriaHelper.Resolver(User, usuario),
                FechaModificación = DateTime.Now
            };

            db.OfertasPermitidas.Add(oferta);
            // NestoAPI#877: la audiencia (y el «Para quién»), en la misma transacción que la oferta.
            PublicoOferta guardado = await audiencias.GuardarPublicoAsync(db, () => db.SaveChangesAsync(), () => oferta.NºOrden, publico.Publico)
                .ConfigureAwait(false);
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(oferta.Empresa, oferta.NºOrden, AudienciasOferta.NINGUNA, guardado.Audiencia, usuario);

            var familias = await db.Familias
                .Where(f => f.Empresa == empresaPadded && f.Número == familia)
                .ToDictionaryAsync(f => f.Número, f => f.Descripción)
                .ConfigureAwait(false);

            return Ok(MapToDTO(oferta, familias, guardado));
        }

        [HttpPut]
        [Route("api/OfertasPermitidasFamilia/{nOrden:int}")]
        [ResponseType(typeof(OfertaPermitidaFamiliaDTO))]
        public async Task<IHttpActionResult> PutOfertaPermitidaFamilia(int nOrden, [FromBody] OfertaPermitidaFamiliaCreateDTO dto, [FromUri] string usuario)
        {
            // Carlos 02/12/26: las ofertas solo las guardan Compras y Dirección (PermisoOfertas, el mismo punto que la casilla Acumulable).
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var error = ValidarDTO(dto);
            if (error != null)
            {
                return BadRequest(error);
            }

            var oferta = await db.OfertasPermitidas
                .FirstOrDefaultAsync(o => o.NºOrden == nOrden
                    && o.Cliente == null
                    && o.Número == null
                    && o.Familia != null)
                .ConfigureAwait(false);

            if (oferta == null)
            {
                return NotFound();
            }

            string empresaPadded = dto.Empresa.PadRight(3);

            // Validar que la familia existe. NestoAPI#481: se busca sin distinguir mayúsculas
            // (SQL ya lo hacía) y se graba el Número tal como está en Familias, no como lo tecleó
            // el usuario ("staleks" → "Staleks"): así lo que se ve en la pantalla de ofertas y en
            // los informes es siempre el nombre canónico de la familia.
            string familiaBuscada = dto.Familia.Trim().ToUpper();
            string familia = await db.Familias
                .Where(f => f.Empresa == empresaPadded && f.Número.Trim().ToUpper() == familiaBuscada)
                .Select(f => f.Número)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            if (familia == null)
            {
                return BadRequest($"La familia '{dto.Familia}' no existe en la empresa '{dto.Empresa}'");
            }

            // NestoAPI#564: si el cliente no manda SubGrupo/Denegar (Nesto antiguo) se conserva lo
            // que ya tenga la fila; así editar la cantidad no convierte una denegación en una
            // autorización ni la extiende a toda la familia. SubGrupo = "" sí lo quita.
            string subGrupo = dto.SubGrupo == null ? NormalizarSubGrupo(oferta.SubGrupo) : NormalizarSubGrupo(dto.SubGrupo);
            bool denegar = dto.Denegar ?? oferta.Denegar;

            var errorSubGrupo = await ValidarSubGrupo(empresaPadded, subGrupo).ConfigureAwait(false);
            if (errorSubGrupo != null)
            {
                return BadRequest(errorSubGrupo);
            }

            // Sugerencia 643: un Nesto antiguo no manda fechas (ActualizarFechas = false) y se conservan.
            DateTime? fechaDesde = dto.ActualizarFechas ? dto.FechaDesde?.Date : oferta.FechaDesde;
            DateTime? fechaHasta = dto.ActualizarFechas ? dto.FechaHasta?.Date : oferta.FechaHasta;

            // Validar duplicado (excluyendo el registro actual)
            string filtro = dto.FiltroProducto?.Trim();
            if (await ExisteDuplicada(empresaPadded, nOrden, familia, filtro, subGrupo, denegar, fechaDesde, fechaHasta).ConfigureAwait(false))
            {
                return BadRequest(MensajeDuplicada(dto.Familia, denegar));
            }

            // Ofertas para profesionales (Carlos 16/12/26): lo que llega se resuelve contra lo guardado (null = no tocar). El público de
            // antes también sirve para retirar de la tienda la que deja de publicarse (NestoAPI#877).
            PublicoOferta anterior = await audiencias.LeerPublicoAsync(db, nOrden).ConfigureAwait(false);
            ResultadoPublicoOferta publico = ReglaDestinatariosOferta.Resolver(anterior, dto.Destinatarios, dto.EnLaWeb, dto.Audiencia, denegar);
            if (publico.Error != null)
            {
                return BadRequest(publico.Error);
            }

            oferta.Familia = familia;
            oferta.CantidadConPrecio = dto.CantidadConPrecio;
            oferta.CantidadRegalo = dto.CantidadRegalo;
            oferta.FiltroProducto = string.IsNullOrWhiteSpace(dto.FiltroProducto) ? null : dto.FiltroProducto.Trim();
            oferta.SubGrupo = subGrupo;
            oferta.Denegar = denegar;
            oferta.FechaDesde = fechaDesde;
            oferta.FechaHasta = fechaHasta;
            oferta.Usuario = UsuarioAuditoriaHelper.Resolver(User, usuario);
            oferta.FechaModificación = DateTime.Now;

            // NestoAPI#877: null = Nesto que no manda el campo, la audiencia (y el «Para quién») se quedan como estén.
            PublicoOferta guardado = await audiencias.GuardarPublicoAsync(db, () => db.SaveChangesAsync(), () => oferta.NºOrden,
                publico.Cambia ? publico.Publico : null).ConfigureAwait(false);
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(oferta.Empresa, oferta.NºOrden, anterior.Audiencia, guardado.Audiencia, usuario);

            var familias = await db.Familias
                .Where(f => f.Empresa == empresaPadded && f.Número == familia)
                .ToDictionaryAsync(f => f.Número, f => f.Descripción)
                .ConfigureAwait(false);

            return Ok(MapToDTO(oferta, familias, guardado));
        }

        [HttpDelete]
        [Route("api/OfertasPermitidasFamilia/{nOrden:int}")]
        [ResponseType(typeof(OfertaPermitidaFamiliaDTO))]
        public async Task<IHttpActionResult> DeleteOfertaPermitidaFamilia(int nOrden)
        {
            // Carlos 02/12/26: las ofertas solo las guardan Compras y Dirección (PermisoOfertas, el mismo punto que la casilla Acumulable).
            IHttpActionResult sinPermiso = PermisoOfertas.Comprobar(this);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }

            var oferta = await db.OfertasPermitidas
                .FirstOrDefaultAsync(o => o.NºOrden == nOrden
                    && o.Cliente == null
                    && o.Número == null
                    && o.Familia != null)
                .ConfigureAwait(false);

            if (oferta == null)
            {
                return NotFound();
            }

            // NestoAPI#877: si estaba en la web, la tienda la retira.
            PublicoOferta anterior = await audiencias.LeerPublicoAsync(db, nOrden).ConfigureAwait(false);
            var dto = MapToDTO(oferta, new Dictionary<string, string>(), anterior);
            db.OfertasPermitidas.Remove(oferta);
            await db.SaveChangesAsync().ConfigureAwait(false);
            OfertasSoloProfesionales.Invalidar();
            AvisarTienda(oferta.Empresa, nOrden, anterior.Audiencia, AudienciasOferta.NINGUNA, null);

            return Ok(dto);
        }

        /// <summary>
        /// NestoAPI#877: programa la publicación en la tienda si la oferta tenía o tiene audiencia (el job decide activa o retirada con
        /// el estado de ese momento). Con el interruptor Tienda.PublicarOfertas apagado no programa nada. Nunca lanza.
        /// </summary>
        private void AvisarTienda(string empresa, int nOrden, byte audienciaAnterior, byte audienciaActual, string usuario)
        {
            if (ReglaOfertaTienda.HayQueAvisar(audienciaAnterior, audienciaActual))
            {
                programador.Programar(empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO, nOrden, audienciaAnterior,
                    UsuarioAuditoriaHelper.Resolver(User, usuario));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private string ValidarDTO(OfertaPermitidaFamiliaCreateDTO dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Familia))
            {
                return "La familia es obligatoria";
            }

            if (dto.CantidadConPrecio < 1)
            {
                return "La cantidad con precio debe ser al menos 1";
            }

            if (dto.CantidadRegalo < 1)
            {
                return "La cantidad de regalo debe ser al menos 1";
            }

            if (!AudienciasOferta.EsValida(dto.Audiencia))
            {
                return AudienciasOferta.MENSAJE_NO_VALIDA;
            }

            if (!DestinatariosOferta.EsValidoEnEntrada(dto.Destinatarios))
            {
                return DestinatariosOferta.MENSAJE_NO_VALIDO;
            }

            if (dto.Denegar == true && (dto.Audiencia > AudienciasOferta.NINGUNA || dto.EnLaWeb == true))
            {
                // NestoAPI#877: una denegación no autoriza nada, así que no hay nada que publicar en la web.
                return AudienciasOferta.MENSAJE_DENEGADA;
            }

            if (dto.SubGrupo != null && dto.SubGrupo.Trim().Length > 3)
            {
                return $"El subgrupo '{dto.SubGrupo.Trim()}' no es válido: tiene como máximo 3 caracteres";
            }

            // Sugerencia 643: Hasta no puede ser anterior a Desde.
            return Vigencia.ErrorDeRango(dto.FechaDesde, dto.FechaHasta);
        }

        // NestoAPI#564: el subgrupo se guarda recortado y en mayúsculas; vacío = toda la familia.
        internal static string NormalizarSubGrupo(string subGrupo)
        {
            return string.IsNullOrWhiteSpace(subGrupo) ? null : subGrupo.Trim().ToUpper();
        }

        // NestoAPI#564: el subgrupo tiene que existir en SubGruposProducto. Se busca en cualquier grupo
        // porque la regla no guarda el grupo (el filtro compara solo con Productos.SubGrupo).
        private async Task<string> ValidarSubGrupo(string empresaPadded, string subGrupo)
        {
            if (subGrupo == null)
            {
                return null;
            }

            bool existe = await db.SubGruposProductoes
                .AnyAsync(s => s.Empresa == empresaPadded && s.Número.Trim().ToUpper() == subGrupo)
                .ConfigureAwait(false);

            return existe ? null : $"El subgrupo '{subGrupo}' no existe en la empresa '{empresaPadded.Trim()}'";
        }

        // NestoAPI#564: la autorización y la denegación de una misma familia (p. ej. Genéricos 6+1 y
        // Genéricos + DES 6+1 Denegar) conviven, así que el duplicado compara también SubGrupo y Denegar.
        // Sugerencia 643: y solo choca si las dos están vigentes a la vez; encadenarlas (una acaba,
        // la siguiente empieza) es justo para lo que están las fechas.
        private async Task<bool> ExisteDuplicada(string empresaPadded, int? nOrdenExcluido, string familia, string filtro, string subGrupo, bool denegar,
            DateTime? fechaDesde, DateTime? fechaHasta)
        {
            List<OfertaPermitida> mismas = await db.OfertasPermitidas
                .Where(o => o.Empresa == empresaPadded
                    && (nOrdenExcluido == null || o.NºOrden != nOrdenExcluido)
                    && o.Cliente == null
                    && o.Número == null
                    && o.Familia == familia
                    && (filtro == null || filtro == ""
                        ? (o.FiltroProducto == null || o.FiltroProducto.Trim() == "")
                        : o.FiltroProducto == filtro)
                    && (subGrupo == null
                        ? (o.SubGrupo == null || o.SubGrupo.Trim() == "")
                        : (o.SubGrupo != null && o.SubGrupo.Trim() == subGrupo))
                    && o.Denegar == denegar)
                .ToListAsync()
                .ConfigureAwait(false);

            return mismas.Any(o => Vigencia.SeSolapan(o.FechaDesde, o.FechaHasta, fechaDesde, fechaHasta));
        }

        private static string MensajeDuplicada(string familia, bool denegar)
        {
            string tipo = denegar ? "denegación" : "oferta";
            return $"Ya existe una {tipo} para la familia '{familia}' con el mismo filtro y subgrupo";
        }

        private static OfertaPermitidaFamiliaDTO MapToDTO(OfertaPermitida oferta, Dictionary<string, string> familias, PublicoOferta publico)
        {
            publico = publico ?? PublicoOferta.Ninguno();
            OfertaPermitidaFamiliaDTO dto = MapeadorOfertas.Familia(oferta, familias);
            dto.Audiencia = publico.Audiencia;
            dto.Destinatarios = publico.Destinatarios;
            dto.EnLaWeb = publico.EnLaWeb;
            return dto;
        }
    }
}
