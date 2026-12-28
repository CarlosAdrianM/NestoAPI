using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// NestoAPI#591 (MVP): eventos (cursos, masterclass…) con señal reembolsable. Leer basta con estar identificado; las señales
    /// las marca y desmarca Administración (y Dirección/Informática). 403 si no. Los errores de negocio (apunte ajeno, ya
    /// marcado…) salen como 400 por el filtro global.
    /// <para>NestoAPI#611: cada evento es de una tienda (REI o ALC) y lo mantiene esa tienda (grupo Tiendas con ese
    /// AlmacénPedidoVta) o Dirección: crear, modificar, marcar pagos y pasar lista. Inscribir (NestoAPI#741): cada comercial a
    /// sus clientes, el jefe de equipo a los de su equipo, Administración/Tiendas/Dirección a todos y el cliente de la tienda
    /// online a sí mismo (<see cref="PermisosEventos.PuedeInscribir"/>).</para>
    /// </summary>
    [Authorize]
    [RoutePrefix("api/Eventos")]
    public class EventosController : ApiController
    {
        private readonly NVEntities db;
        private readonly IServicioEventos servicio;
        private readonly IServicioInscripcionesEventos inscripciones;
        private readonly IServicioPropuestasSenales propuestas;

        public EventosController() : this(new NVEntities())
        {
        }

        internal EventosController(NVEntities db, IServicioEventos servicio = null, IServicioInscripcionesEventos inscripciones = null,
            IServicioPropuestasSenales propuestas = null)
        {
            this.db = db;
            this.servicio = servicio ?? new ServicioEventos(db);
            // NestoAPI#741: el de la petición de un usuario, que acota a quién puede inscribir cada uno
            this.inscripciones = inscripciones ?? ServicioInscripcionesEventos.ParaPeticionDeUsuario(db);
            this.propuestas = propuestas ?? new ServicioPropuestasSenales(db);
        }

        // GET api/Eventos?empresa=1&soloActivos=true
        /// <summary>Los eventos: de hoy en adelante primero (el más cercano antes) y luego los pasados.</summary>
        [HttpGet]
        [Route("")]
        [ResponseType(typeof(List<EventoDTO>))]
        public async Task<IHttpActionResult> GetEventos(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, bool soloActivos = true)
        {
            return Ok(SinEnlaceSiNoPuede(await servicio.LeerEventos(empresa, soloActivos).ConfigureAwait(false)));
        }

        /// <summary>
        /// NestoAPI#875: el enlace de la conexión online solo lo ven quienes <see cref="PermisosEventos.PuedeVerEnlaceOnline"/>
        /// (ni la tienda online ni la app de clientes ni los demás usuarios). Devuelve la misma lista.
        /// </summary>
        private List<EventoDTO> SinEnlaceSiNoPuede(List<EventoDTO> eventos)
        {
            if (eventos != null && !PermisosEventos.PuedeVerEnlaceOnline(User))
            {
                bool clienteTienda = PermisosEventos.ClienteDelToken(User) != null;
                foreach (EventoDTO evento in eventos.Where(e => e != null))
                {
                    evento.OcultarEnlaceOnline();
                    if (clienteTienda)
                    {
                        // Sugerencia 1332: el dosier (nombre, envío) es cosa de la casa
                        evento.Dosier = null;
                    }
                }
            }
            return eventos;
        }

        private EventoDTO SinEnlaceSiNoPuede(EventoDTO evento) =>
            evento == null ? null : SinEnlaceSiNoPuede(new List<EventoDTO> { evento }).Single();

        /// <summary>NestoAPI#691: los eventos de un curso que se pueden vender (sustituible en los tests).</summary>
        internal ICatalogoCursosPlantilla Catalogo
        {
            get => catalogo ?? (catalogo = new CatalogoCursosPlantilla(db));
            set => catalogo = value;
        }
        private ICatalogoCursosPlantilla catalogo;

        // GET api/Eventos/PorProducto?empresa=1&producto=90077
        /// <summary>
        /// NestoAPI#691 (Nesto#543): los eventos futuros activos de un curso con plazas libres, el más cercano antes, con las
        /// modalidades que se pueden vender («Con cupón de productos» / «Sin cupón») y su importe. Lista vacía si no hay ninguno.
        /// </summary>
        [HttpGet]
        [Route("PorProducto")]
        [ResponseType(typeof(List<EventoCursoDTO>))]
        public async Task<IHttpActionResult> GetEventosPorProducto(string producto, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (string.IsNullOrWhiteSpace(producto))
            {
                return BadRequest("Indique el producto del curso, por favor.");
            }
            return Ok(await Catalogo.EventosDeProducto(empresa, producto).ConfigureAwait(false));
        }

        // POST api/Eventos   { Empresa, Titulo, Fecha, ImporteSenal, Activo, Almacen?, ProductoCurso?, Plazas?, Lugar?, DescripcionLarga? }
        /// <summary>NestoAPI#611: con Almacen, esa tienda, Administración o Dirección; sin él, como en #591 (Tienda online, Dirección).</summary>
        [HttpPost]
        [Route("")]
        [ResponseType(typeof(EventoDTO))]
        public async Task<IHttpActionResult> PostEvento([FromBody] EventoDTO evento)
        {
            if (!PuedeMantener(evento?.Empresa, evento?.Almacen))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_EVENTOS);
            }
            // NestoAPI#875: quien no puede ver el enlace tampoco lo cambia (si lo manda, se ignora)
            SinEnlaceSiNoPuede(evento);
            EventoDTO creado = await servicio.CrearEvento(evento, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false);
            EncolarCandidatosSombra(creado?.Id ?? 0, ServicioCandidatosEventos.MOTIVO_ALTA);
            return Ok(SinEnlaceSiNoPuede(creado));
        }

        // PUT api/Eventos/5   { Titulo, Fecha, ImporteSenal, Activo, y solo los campos nuevos que vengan: Almacen, ProductoCurso, Plazas, Lugar, DescripcionLarga }
        // NestoAPI#732: también ProductosRequeridos: [{ Producto: "45363" }] (sustituye la lista; [] = deja de exigir compra; sin el campo, no se toca)
        //   y ProductosRequeridosModo: "Alguno" (basta con uno, por defecto) o "Todos" (hay que comprarlos todos); null o sin el campo, no se toca
        // NestoAPI#843: ImporteMinimoProductosRequeridos: 400 = hay que haber comprado 400 € (base imponible) de los requeridos por asistente; null o 0 lo quita; sin el campo, no se toca
        /// <summary>NestoAPI#611: quien mantiene el evento con la tienda de antes y con la nueva (si se cambia). Conserva los campos nuevos que no vengan.</summary>
        [HttpPut]
        [Route("{id:int}")]
        [ResponseType(typeof(EventoDTO))]
        public async Task<IHttpActionResult> PutEvento(int id, [FromBody] EventoDTO evento)
        {
            // NestoAPI#611: el Nesto de #591 no manda Almacen: entonces el evento se queda en la tienda que tuviera (o en ninguna).
            string almacenActual = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            string almacenNuevo = evento != null && evento.Trae(nameof(EventoDTO.Almacen)) ? evento.Almacen : almacenActual;
            if ((almacenActual != null && !PuedeMantener(evento?.Empresa, almacenActual)) || !PuedeMantener(evento?.Empresa, almacenNuevo))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_EVENTOS);
            }
            SinEnlaceSiNoPuede(evento);
            return Ok(SinEnlaceSiNoPuede(await servicio.ModificarEvento(id, evento, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false)));
        }

        // POST api/Eventos/5/ProductoCurso   { Modalidad: "Reembolsable" | "NoReembolsable" }
        /// <summary>
        /// Carlos (22/10/26, Nesto#517): da de alta, si no existe, la referencia del curso del evento para esa modalidad
        /// (EVENTO00005 la reembolsable, EVENTO00005NR la no reembolsable) copiando la ficha de un curso existente (90077: grupo
        /// CUR, ficticio, IVA del curso), con el título del evento y el importe de esa señal, y la liga al evento
        /// (Eventos.ProductoCurso). Idempotente. Los mismos que pueden crear y modificar el evento. Devuelve
        /// { Producto, Nombre, Creado }.
        /// </summary>
        [HttpPost]
        [Route("{id:int}/ProductoCurso")]
        [ResponseType(typeof(ProductoCursoDTO))]
        public async Task<IHttpActionResult> PostProductoCurso(int id, [FromBody] PeticionProductoCursoDTO peticion)
        {
            string almacenEvento = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            if (almacenEvento == null)
            {
                return NotFound();
            }
            if (!PuedeMantener(null, almacenEvento))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_EVENTOS);
            }
            return Ok(await servicio.CrearProductoCurso(id, peticion, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false));
        }

        // ---------------- NestoAPI#692: anunciar el evento en las apps ----------------

        /// <summary>NestoAPI#692: el anuncio (sustituible en los tests).</summary>
        internal IServicioAnunciosEventos Anuncios
        {
            get => anuncios ?? (anuncios = new ServicioAnunciosEventos(servicio, new RepositorioAnunciosEventosSql(db),
                new Infraestructure.Notificaciones.ServicioNotificacionesPush(),
                new Infraestructure.Notificaciones.RepositorioPreferenciasNotificacionesSql(db)));
            set => anuncios = value;
        }
        private IServicioAnunciosEventos anuncios;

        // POST api/Eventos/5/Anunciar?otraVez=true   { Reclamo? }
        /// <summary>
        /// NestoAPI#692: manda una push del evento a los vendedores (NestoApp) y a los clientes de la tienda online (TNV: los
        /// presenciales, solo a la zona de Madrid; cada cliente puede apagarlo). Fuera de 9:00-21:00 queda programado para las
        /// 9:00. Los mismos que pueden mantener el evento. 400 EVENTO_INCOMPLETO (details.queFalta) si no está completo; 409
        /// EVENTO_YA_ANUNCIADO si ya se anunció y no viene otraVez (para repetir hace falta un Reclamo de hasta 60 caracteres).
        /// Solo Tienda online o Dirección (Carlos, 29/10/26).
        /// </summary>
        [HttpPost]
        [Route("{id:int}/Anunciar")]
        [ResponseType(typeof(ResultadoAnuncioEventoDTO))]
        public async Task<IHttpActionResult> PostAnunciar(int id, [FromBody] PeticionAnuncioEventoDTO peticion, bool otraVez = false)
        {
            string almacenEvento = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            if (almacenEvento == null)
            {
                return NotFound();
            }
            if (!PermisosEventos.PuedeAnunciar(User))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_ANUNCIAR);
            }
            ResultadoAnuncioEventoDTO anunciado = await Anuncios.Anunciar(id, otraVez, peticion?.Reclamo, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false);
            EncolarCandidatosSombra(id, ServicioCandidatosEventos.MOTIVO_ANUNCIO);
            return Ok(anunciado);
        }

        // ---------------- Eventos: candidatos a invitar, en MODO SOMBRA (corte 1, Carlos 11/11/26) ----------------

        /// <summary>
        /// (evento, motivo) → calcula en segundo plano la foto de sus candidatos (Hangfire). Nunca lanza ni retrasa la respuesta.
        /// Sustituible en los tests.
        /// </summary>
        internal Action<int, string> EncolarCandidatos { get; set; } = (evento, motivo) =>
            Hangfire.BackgroundJob.Enqueue(() => CandidatosEventosJobsService.CalcularEvento(evento, motivo));

        private void EncolarCandidatosSombra(int evento, string motivo)
        {
            if (evento <= 0)
            {
                return;
            }
            try
            {
                EncolarCandidatos(evento, motivo);
            }
            catch (Exception ex)
            {
                // La sombra nunca tumba crear ni anunciar el evento
                ElmahHelper.Log(new Exception($"[Eventos candidatos (sombra)] No se ha podido encolar el cálculo del evento {evento}: {ex.Message}", ex));
            }
        }

        /// <summary>Los candidatos en sombra (sustituible en los tests).</summary>
        internal IRepositorioCandidatosEventos RepositorioCandidatos { get; set; } = new RepositorioCandidatosEventosSql();

        // GET api/Eventos/CandidatosSombra
        /// <summary>
        /// Eventos en modo sombra: el resumen del último cálculo de candidatos de cada evento (cuántos, control, puntuaciones). Solo
        /// Dirección e Informática; no se enseña a nadie más. Lista vacía sin el script de la tabla.
        /// </summary>
        [HttpGet]
        [Route("CandidatosSombra")]
        [ResponseType(typeof(List<ResumenCandidatosEventoDTO>))]
        public async Task<IHttpActionResult> GetCandidatosSombra()
        {
            if (!(NestoAPI.Infrastructure.PrincipalExtensions.IsInRoleSinDominio(User, Constantes.GruposSeguridad.DIRECCION) || NestoAPI.Infrastructure.PrincipalExtensions.IsInRoleSinDominio(User, Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Prohibido(MENSAJE_SOLO_DIRECCION_CANDIDATOS);
            }
            return Ok(await RepositorioCandidatos.Resumen().ConfigureAwait(false));
        }

        internal const string MENSAJE_SOLO_DIRECCION_CANDIDATOS = "Solo Dirección o Informática pueden ver los candidatos de los eventos.";

        // GET api/Eventos/5/Reclamos
        /// <summary>NestoAPI#692: los reclamos que se proponen para volver a anunciar el evento («¡Últimas plazas disponibles!»…).</summary>
        [HttpGet]
        [Route("{id:int}/Reclamos")]
        [ResponseType(typeof(List<string>))]
        public async Task<IHttpActionResult> GetReclamos(int id)
        {
            return Ok(await Anuncios.Reclamos(id).ConfigureAwait(false));
        }

        // ---------------- NestoAPI#690: imagen del evento ----------------

        // POST api/Eventos/5/Imagen   multipart/form-data, la imagen en el campo «fichero»
        /// <summary>
        /// NestoAPI#690: pone (o sustituye) la imagen del evento, para las campañas. PNG, JPEG, GIF o WebP hasta 10 MB (las
        /// reglas de los adjuntos de Novedades, #616, sin PDF). La tienda del evento, Tienda online y Dirección. Devuelve el
        /// evento con su ImagenUrl nueva.
        /// </summary>
        [HttpPost]
        [Route("{id:int}/Imagen")]
        [ResponseType(typeof(EventoDTO))]
        public async Task<IHttpActionResult> PostImagen(int id)
        {
            string almacenEvento = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            if (almacenEvento == null)
            {
                return NotFound();
            }
            if (!PermisosEventos.PuedeSubirImagen(User))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_IMAGEN);
            }
            if (Request.Content == null || !Request.Content.IsMimeMultipartContent())
            {
                return Content(HttpStatusCode.UnsupportedMediaType, new HttpError(
                    $"Envíe la imagen como multipart/form-data en el campo «{ReglasAdjuntosNovedades.CAMPO_FICHERO}»."));
            }
            MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (!string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    continue; // otros campos del formulario
                }
                byte[] contenido = await parte.ReadAsByteArrayAsync().ConfigureAwait(false);
                ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, contenido));
            }
            ReglasImagenesEventos.Validacion validacion = ReglasImagenesEventos.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.TipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(validacion.Error))
                    : (IHttpActionResult)BadRequest(validacion.Error);
            }
            return Ok(SinEnlaceSiNoPuede(await servicio.GuardarImagen(id, validacion.Imagen, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false)));
        }

        // DELETE api/Eventos/5/Imagen
        /// <summary>NestoAPI#690: quita la imagen del evento (204; 404 si no tenía). Los mismos que pueden ponerla.</summary>
        [HttpDelete]
        [Route("{id:int}/Imagen")]
        public async Task<IHttpActionResult> DeleteImagen(int id)
        {
            string almacenEvento = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            if (almacenEvento == null)
            {
                return NotFound();
            }
            if (!PermisosEventos.PuedeSubirImagen(User))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_IMAGEN);
            }
            return await servicio.BorrarImagen(id).ConfigureAwait(false)
                ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent)
                : NotFound();
        }

        // GET api/Eventos/5/Imagen?v=20261022101500
        /// <summary>
        /// NestoAPI#690: la imagen del evento. Anónima, porque la piden los correos y las campañas, y cacheable (pública, 7
        /// días, con ETag: la URL cambia al sustituirla). 404 si no tiene.
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        [Route("{id:int}/Imagen")]
        public async Task<IHttpActionResult> GetImagen(int id)
        {
            ImagenEvento imagen = await servicio.LeerImagen(id).ConfigureAwait(false);
            if (imagen?.Contenido == null || imagen.Contenido.Length == 0)
            {
                return NotFound();
            }
            var etag = new EntityTagHeaderValue("\"" + imagen.Fecha.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "\"");
            bool sinCambios = Request?.Headers.IfNoneMatch?.Any(e => e.Tag == "*" || e.Tag == etag.Tag) == true;
            HttpResponseMessage respuesta;
            if (sinCambios)
            {
                respuesta = new HttpResponseMessage(HttpStatusCode.NotModified);
            }
            else
            {
                respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(imagen.Contenido) };
                respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(
                    string.IsNullOrWhiteSpace(imagen.Tipo) ? "application/octet-stream" : imagen.Tipo.Trim());
                respuesta.Content.Headers.ContentLength = imagen.Contenido.Length;
            }
            respuesta.Headers.ETag = etag;
            respuesta.Headers.CacheControl = new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromDays(7) };
            return ResponseMessage(respuesta);
        }

        // ---------------- Sugerencia 1332: dosier del evento ----------------

        // POST api/Eventos/5/Dosier   multipart/form-data, el PDF en el campo «fichero»
        /// <summary>
        /// Sugerencia 1332 (Reina; Carlos 18/11/26): pone (o sustituye) el dosier del evento, un PDF de hasta 10 MB. Sale solo, por
        /// correo, a todas las inscritas formalizadas dos días antes, en el mismo correo que el recordatorio y el enlace (NestoAPI#895; y al
        /// momento a quien se inscriba o pague después); si se sube
        /// cuando ya es la hora, sale entonces a quien no lo tenga; con <paramref name="reenviar"/> = true (Carlos 18/11/26: Nesto lo
        /// pregunta al sustituirlo), también a las que ya tenían el anterior, como versión actualizada. Quien mantiene el evento.
        /// 415 si no es un PDF; 503 sin el script Scripts/EventosDosier.sql. Devuelve el dosier (nombre, fecha, cuándo sale y a
        /// cuántas ha llegado).
        /// </summary>
        [HttpPost]
        [Route("{id:int}/Dosier")]
        [ResponseType(typeof(DosierEventoDTO))]
        public async Task<IHttpActionResult> PostDosier(int id, bool reenviar = false)
        {
            IHttpActionResult sinPermiso = await ComprobarDosier(id).ConfigureAwait(false);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }
            if (Request.Content == null || !Request.Content.IsMimeMultipartContent())
            {
                return Content(HttpStatusCode.UnsupportedMediaType, new HttpError(
                    $"Envíe el dosier como multipart/form-data en el campo «{ReglasAdjuntosNovedades.CAMPO_FICHERO}»."));
            }
            MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (!string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    continue;
                }
                ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, await parte.ReadAsByteArrayAsync().ConfigureAwait(false)));
            }
            ReglasDosierEvento.Validacion validacion = ReglasDosierEvento.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.TipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(validacion.Error))
                    : (IHttpActionResult)BadRequest(validacion.Error);
            }
            return Ok(await servicio.GuardarDosier(id, validacion.Dosier, UsuarioAuditoriaHelper.Resolver(User, null), reenviar).ConfigureAwait(false));
        }

        // GET api/Eventos/5/Dosier
        /// <summary>Sugerencia 1332: el PDF del dosier (para abrirlo). Quien mantiene el evento. 404 si no tiene; 503 sin el script.</summary>
        [HttpGet]
        [Route("{id:int}/Dosier")]
        public async Task<IHttpActionResult> GetDosier(int id)
        {
            IHttpActionResult sinPermiso = await ComprobarDosier(id).ConfigureAwait(false);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }
            DosierEvento dosier = await servicio.LeerDosier(id).ConfigureAwait(false);
            if (dosier?.Contenido == null || dosier.Contenido.Length == 0)
            {
                return NotFound();
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(dosier.Contenido) };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(ReglasDosierEvento.TIPO_PDF);
            respuesta.Content.Headers.ContentLength = dosier.Contenido.Length;
            respuesta.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline")
            {
                FileName = ReglasAdjuntosNovedades.NombreAscii(dosier.Nombre),
                FileNameStar = dosier.Nombre
            };
            return ResponseMessage(respuesta);
        }

        // DELETE api/Eventos/5/Dosier
        /// <summary>Sugerencia 1332: quita el dosier (204; 404 si no tenía). Ya no se manda a nadie más. Quien mantiene el evento.</summary>
        [HttpDelete]
        [Route("{id:int}/Dosier")]
        public async Task<IHttpActionResult> DeleteDosier(int id)
        {
            IHttpActionResult sinPermiso = await ComprobarDosier(id).ConfigureAwait(false);
            if (sinPermiso != null)
            {
                return sinPermiso;
            }
            return await servicio.BorrarDosier(id).ConfigureAwait(false)
                ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent)
                : NotFound();
        }

        /// <summary>Sugerencia 1332: 404 si el evento no existe, 403 si no lo mantiene, 503 sin el script; null si se puede seguir.</summary>
        private async Task<IHttpActionResult> ComprobarDosier(int id)
        {
            string almacenEvento = await servicio.AlmacenDelEvento(id).ConfigureAwait(false);
            if (almacenEvento == null)
            {
                return NotFound();
            }
            if (!PuedeMantener(null, almacenEvento))
            {
                return Prohibido(PermisosEventos.MENSAJE_SIN_PERMISO_EVENTOS);
            }
            if (!servicio.DosierDisponible())
            {
                return ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.ServiceUnavailable, ServicioEventos.MENSAJE_FALTA_SCRIPT_DOSIER));
            }
            return null;
        }

        // ---------------- NestoAPI#611: inscripciones ----------------

        // POST api/Eventos/5/Inscripciones   { Empresa, Cliente, Contacto?, Origen, FormaPago?, GenerarEnlacePago?, Correo? }
        /// <summary>
        /// Inscribe al cliente (sin pedido). Con tarjeta (o sin forma de pago) y GenerarEnlacePago genera el enlace de pago, que
        /// viene en UrlPago. NestoAPI#741: cada comercial a sus clientes (jefe de equipo, a los de su equipo; Administración,
        /// Tiendas y Dirección, a todos); el cliente de la tienda online, solo a sí mismo. 403 si no.
        /// </summary>
        [HttpPost]
        [Route("{id:int}/Inscripciones")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PostInscripcion(int id, [FromBody] InscribirEventoDTO peticion)
        {
            return Ok(await inscripciones.Inscribir(id, peticion, User).ConfigureAwait(false));
        }

        // GET api/Eventos/5/Inscripciones
        /// <summary>
        /// Los inscritos del evento (todas, también caducadas y anuladas). Solo la casa: cualquier usuario de Nesto (Nesto#619,
        /// la pestaña Eventos es para todos), el cliente de la tienda online no. Cada inscrito trae sus Vendedores y si
        /// EsDeMisClientes (el vendedor del usuario o de su equipo), para el filtro «Solo mis clientes».
        /// </summary>
        [HttpGet]
        [Route("{id:int}/Inscripciones")]
        [ResponseType(typeof(List<InscripcionEventoDTO>))]
        public async Task<IHttpActionResult> GetInscripciones(int id)
        {
            return Ok(await inscripciones.LeerInscripcionesEvento(id, User).ConfigureAwait(false));
        }

        // DELETE api/Eventos/Inscripciones/7?anularEnlace=true
        /// <summary>
        /// Anula una inscripción sin pagar (Reservada). Devuelve cómo queda. Carlos 16/12/26 (aditivo): con <paramref name="anularEnlace"/> =
        /// true, también su enlace de pago pendiente, en la misma transacción (409 ENLACE_PAGO_PAGADO si acaban de pagarlo; compartido con
        /// otras inscripciones, no se anula y se dice). La respuesta trae ResultadoEnlacePago y la frase en Avisos. Sin el parámetro, como antes.
        /// </summary>
        [HttpDelete]
        [Route("Inscripciones/{id:int}")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> DeleteInscripcion(int id, bool anularEnlace = false)
        {
            return Ok(await inscripciones.Anular(id, User, anularEnlace).ConfigureAwait(false));
        }

        // PUT api/Eventos/Inscripciones/7/FormaPago   { FormaPago, GenerarEnlacePago?, Correo?, Ensayo? }
        /// <summary>
        /// Sugerencia 1777: cambia cómo va a pagar una inscripción SIN PAGAR (Reservada, de pago). Si tenía un enlace de pago pendiente, se
        /// anula en la misma transacción; con Tarjeta y GenerarEnlacePago se genera uno nuevo (UrlPago). Ensayo = true no cambia nada y
        /// dice en Avisos lo que pasaría. 409 INSCRIPCION_YA_PAGADA, ENLACE_PAGO_PAGADO o ENLACE_PAGO_COMPARTIDO (nada cambia). Cualquiera de
        /// la casa, como anularla; el cliente de la tienda online, 403.
        /// </summary>
        [HttpPut]
        [Route("Inscripciones/{id:int}/FormaPago")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PutFormaPagoInscripcion(int id, [FromBody] CambiarFormaPagoInscripcionDTO peticion)
        {
            return Ok(await inscripciones.CambiarFormaPago(id, peticion, User).ConfigureAwait(false));
        }

        // POST api/Eventos/Inscripciones/7/Pago   { FormaPago, Importe?, Fecha? }
        /// <summary>
        /// Marca la inscripción como pagada a mano (transferencia, tarjeta o efectivo). Pasa por el mismo enganche del corte 2 que
        /// el cobro por enlace. La API no contabiliza nada. Carlos (19/11/26): es la salida de emergencia, solo Administración y
        /// Dirección (e Informática); las tiendas reciben 403 y cobran la señal en Cajas (POST Inscripciones/{id}/CobroCaja).
        /// </summary>
        [HttpPost]
        [Route("Inscripciones/{id:int}/Pago")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PostPagoInscripcion(int id, [FromBody] MarcarPagoInscripcionDTO peticion)
        {
            return Ok(await inscripciones.MarcarPagada(id, peticion, User).ConfigureAwait(false));
        }

        // GET api/Eventos/Inscripciones/7/DatosTransferencia
        /// <summary>
        /// NestoAPI#887: IBAN y beneficiario de la empresa, concepto «Cliente NNNNN - INS7» (el documento del cobro en Cajas), la señal y
        /// el texto listo para pegar, de una reserva (Reservada) de pago. Solo la casa (el cliente de la tienda, 403). 404 sin inscripción,
        /// 409 si no es una reserva de pago, 400 si la empresa no tiene cuenta bancaria. Solo lectura.
        /// </summary>
        [HttpGet]
        [Route("Inscripciones/{id:int}/DatosTransferencia")]
        [ResponseType(typeof(DatosTransferenciaInscripcionDTO))]
        public async Task<IHttpActionResult> GetDatosTransferenciaInscripcion(int id)
        {
            return Ok(await DatosTransferencia.Leer(id, User).ConfigureAwait(false));
        }

        private IServicioDatosTransferenciaInscripcion datosTransferencia;

        /// <summary>NestoAPI#887: los tests lo inyectan; si no, el de la base de datos.</summary>
        internal IServicioDatosTransferenciaInscripcion DatosTransferencia
        {
            get => datosTransferencia ?? (datosTransferencia = new ServicioDatosTransferenciaInscripcion(db));
            set => datosTransferencia = value;
        }

        // GET api/Eventos/Inscripciones/SinPagar?empresa=1&cliente=33895
        /// <summary>
        /// 19/11/26: las reservas de eventos sin pagar del cliente (todos sus contactos) para cobrarlas en Cajas: Reservada o
        /// Caducada, de pago y de un evento de hoy en adelante. Cada una con su señal, si se puede cobrar (Cobrable) y, si no, el
        /// Motivo. Tiendas, Administración y Dirección; el resto recibe la lista vacía y el cliente de la tienda online, 403.
        /// </summary>
        [HttpGet]
        [Route("Inscripciones/SinPagar")]
        [ResponseType(typeof(List<ReservaEventoSinPagarDTO>))]
        public async Task<IHttpActionResult> GetReservasSinPagar(string cliente, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            return Ok(await inscripciones.LeerReservasSinPagar(empresa, cliente, User).ConfigureAwait(false));
        }

        // POST api/Eventos/Inscripciones/7/CobroCaja   { FormaPago, Importe, CuentaCobro?, Fecha?, Diario?, Delegacion?, FormaVenta?, ConceptoAdicional? }
        /// <summary>
        /// 19/11/26: cobra la señal de la reserva en Cajas y deja todo como cuando llega el enlace pagado: cobro contra la caja (o el
        /// banco), inscripción Pagada, pedido y factura exenta del curso con el cobro liquidado, y cupón. El importe tiene que ser la
        /// señal exacta (400). Tiendas en efectivo o tarjeta; Administración y Dirección, también transferencia (403). 409 si ya no
        /// está pendiente o hay señal por transferencia, propuesta de señal o enlace cobrado. Repetirlo no cobra dos veces.
        /// </summary>
        [HttpPost]
        [Route("Inscripciones/{id:int}/CobroCaja")]
        [ResponseType(typeof(ResultadoCobroSenalCajaDTO))]
        public async Task<IHttpActionResult> PostCobroCaja(int id, [FromBody] CobrarSenalCajaDTO peticion)
        {
            return Ok(await inscripciones.CobrarSenalEnCaja(id, peticion, User).ConfigureAwait(false));
        }

        // POST api/Eventos/5/Asistencia   { Asistentes: [7, 9] }
        /// <summary>
        /// Lista de asistencia (desde el día del evento): las pagadas que vienen en Asistentes pasan a Asistió y el resto a No
        /// asistió. La tienda del evento o Dirección. Se puede repetir para corregirla.
        /// </summary>
        [HttpPost]
        [Route("{id:int}/Asistencia")]
        [ResponseType(typeof(List<InscripcionEventoDTO>))]
        public async Task<IHttpActionResult> PostAsistencia(int id, [FromBody] AsistenciaEventoDTO peticion)
        {
            return Ok(await inscripciones.PasarLista(id, peticion, User).ConfigureAwait(false));
        }

        // POST api/Eventos/Inscripciones/7/ConfirmarAsistencia   { Respuesta: "Confirma" | "NoPodraIr" }
        /// <summary>
        /// NestoAPI#690: «Confirmo asistencia» / «No podré ir», independiente del pago. El cliente con su token de la tienda
        /// (solo las suyas) o la tienda del evento, Administración o Dirección. Hasta el día del evento.
        /// </summary>
        [HttpPost]
        [Route("Inscripciones/{id:int}/ConfirmarAsistencia")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PostConfirmarAsistencia(int id, [FromBody] ConfirmarAsistenciaDTO peticion)
        {
            return Ok(await inscripciones.ConfirmarAsistencia(id, peticion, User).ConfigureAwait(false));
        }

        // GET api/Eventos/Asistencia/{clave}?respuesta=Confirma
        /// <summary>
        /// NestoAPI#690: el botón del correo del recordatorio. Sin usuario: el enlace lleva la clave de la inscripción, que no se
        /// puede adivinar. Enseña el evento y un botón; NO apunta nada (los antivirus del correo abren los enlaces).
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        [Route("Asistencia/{clave:guid}")]
        public async Task<IHttpActionResult> GetAsistenciaEnlace(Guid clave, string respuesta = null)
        {
            ResultadoAsistenciaEnlace resultado = await inscripciones.LeerAsistenciaConClave(clave).ConfigureAwait(false);
            return Pagina(resultado, PaginasAsistenciaEvento.Pregunta(resultado, clave, respuesta));
        }

        // POST api/Eventos/Asistencia/{clave}   (formulario: respuesta=Confirma | NoPodraIr)
        /// <summary>NestoAPI#690: apunta la respuesta que llega por el enlace del correo (Origen Cliente).</summary>
        [HttpPost]
        [AllowAnonymous]
        [Route("Asistencia/{clave:guid}")]
        public async Task<IHttpActionResult> PostAsistenciaEnlace(Guid clave)
        {
            string respuesta = null;
            if (Request?.Content != null && Request.Content.IsFormData())
            {
                System.Collections.Specialized.NameValueCollection formulario = await Request.Content.ReadAsFormDataAsync().ConfigureAwait(false);
                respuesta = formulario?["respuesta"];
            }
            respuesta = respuesta ?? Request?.GetQueryNameValuePairs().FirstOrDefault(p => p.Key == "respuesta").Value;
            ResultadoAsistenciaEnlace resultado = await inscripciones.ConfirmarAsistenciaConClave(clave, respuesta).ConfigureAwait(false);
            return Pagina(resultado, PaginasAsistenciaEvento.Resultado(resultado));
        }

        private IHttpActionResult Pagina(ResultadoAsistenciaEnlace resultado, string html)
        {
            var respuesta = new HttpResponseMessage(resultado.Existe ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
            return ResponseMessage(respuesta);
        }

        // GET api/Eventos/PersonasContacto?empresa=1&cliente=15191&contacto=0
        /// <summary>
        /// NestoAPI#731: las personas de contacto del cliente, para el combo «Asiste» de la inscripción: [{ Contacto, Numero, Nombre,
        /// Correo, Telefono }]. Con contacto, solo las de esa dirección (las que se pueden elegir en una inscripción de ese
        /// contacto); sin él, las de todas. Solo la casa (403 con el token de la tienda online).
        /// </summary>
        [HttpGet]
        [Route("PersonasContacto")]
        [ResponseType(typeof(List<PersonaContactoEventoDTO>))]
        public async Task<IHttpActionResult> GetPersonasContacto(string cliente, string contacto = null, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            return Ok(await inscripciones.LeerPersonasContacto(empresa, cliente, contacto, User).ConfigureAwait(false));
        }

        // PUT api/Eventos/Inscripciones/7/PersonaContacto   { PersonaContacto: "2" }   (null o "" = quitarla)
        /// <summary>
        /// NestoAPI#731: cambia la persona que asiste (una persona de contacto del mismo cliente y contacto que la inscripción; 400
        /// si no). Quien mantiene el evento (la tienda del evento, Administración o Dirección). Devuelve la inscripción.
        /// </summary>
        [HttpPut]
        [Route("Inscripciones/{id:int}/PersonaContacto")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PutPersonaContactoInscripcion(int id, [FromBody] CambiarPersonaContactoInscripcionDTO peticion)
        {
            return Ok(await inscripciones.CambiarPersonaContacto(id, peticion, User).ConfigureAwait(false));
        }

        // PUT api/Eventos/Inscripciones/7/Asistentes   { Asistentes: 2 }
        /// <summary>
        /// NestoAPI#811: cambia cuántas personas vienen con la inscripción (mínimo 1; ocupa esas plazas). Si sube, revalida las
        /// plazas y, en un evento «gratuito por compra», que haya una unidad comprada por asistente (400 EVENTO_REQUIERE_COMPRA;
        /// Dirección se lo salta con un aviso en Avisos). Quien mantiene el evento (la tienda del evento, Administración o
        /// Dirección), como la persona que asiste. Devuelve la inscripción.
        /// </summary>
        [HttpPut]
        [Route("Inscripciones/{id:int}/Asistentes")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PutAsistentesInscripcion(int id, [FromBody] CambiarAsistentesInscripcionDTO peticion)
        {
            return Ok(await inscripciones.CambiarAsistentes(id, peticion, User).ConfigureAwait(false));
        }

        // PUT api/Eventos/Inscripciones/7/FormaAsistencia   { FormaAsistencia: "Online" }   (null o "" = sin indicar)
        /// <summary>
        /// NestoAPI#829 (Reina, sugerencia 1064): en un evento mixto (presencial y online a la vez), si la inscripción viene
        /// presencial u online. 400 si el evento no es mixto o el valor no es Presencial / Online. Quien mantiene el evento (la tienda
        /// del evento, Administración o Dirección), como la persona que asiste. Devuelve la inscripción.
        /// </summary>
        [HttpPut]
        [Route("Inscripciones/{id:int}/FormaAsistencia")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PutFormaAsistenciaInscripcion(int id, [FromBody] CambiarFormaAsistenciaInscripcionDTO peticion)
        {
            return Ok(await inscripciones.CambiarFormaAsistencia(id, peticion, User).ConfigureAwait(false));
        }

        // GET api/Clientes/1/15191/Inscripciones?contacto=0
        /// <summary>Las inscripciones de un cliente (de todos sus contactos si no se pide uno). El cliente de la tienda, solo las suyas.</summary>
        [HttpGet]
        [Route("~/api/Clientes/{empresa}/{cliente}/Inscripciones")]
        [ResponseType(typeof(List<InscripcionEventoDTO>))]
        public async Task<IHttpActionResult> GetInscripcionesCliente(string empresa, string cliente, string contacto = null)
        {
            return Ok(await inscripciones.LeerInscripcionesCliente(empresa, cliente, contacto, User).ConfigureAwait(false));
        }

        private bool PuedeMantener(string empresa, string almacenEvento)
        {
            if (PermisosEventos.EsDireccion(User))
            {
                return true;
            }
            return PermisosEventos.PuedeMantener(User, servicio.AlmacenDelUsuario(User, empresa), almacenEvento);
        }

        // GET api/Eventos/Senales?empresa=1&estado=Liberada&cliente=15191&eventoId=3
        /// <summary>Las señales con su estado calculado. estado: Pendiente, Liberada, SinCompra («Sin compra»), Consumida; vacío o «Todas» = todas.</summary>
        [HttpGet]
        [Route("Senales")]
        [ResponseType(typeof(List<SenalEventoDTO>))]
        public async Task<IHttpActionResult> GetSenales(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, string estado = null,
            string cliente = null, int? eventoId = null)
        {
            return Ok(await servicio.LeerSenales(empresa, estado, cliente, eventoId).ConfigureAwait(false));
        }

        // GET api/Eventos/Senales/Cliente?empresa=1&cliente=15191&contacto=0
        /// <summary>Las señales de un cliente (para pintar en su extracto qué apuntes son señal de un evento).</summary>
        [HttpGet]
        [Route("Senales/Cliente")]
        [ResponseType(typeof(List<SenalEventoDTO>))]
        public async Task<IHttpActionResult> GetSenalesCliente(string cliente, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
            string contacto = null)
        {
            return Ok(await servicio.LeerSenalesCliente(empresa, cliente, contacto).ConfigureAwait(false));
        }

        // POST api/Eventos/5/Senales   { Empresa, NumOrdenExtracto, Cliente?, Contacto? }
        /// <summary>Marca un apunte a favor del extracto como la señal del evento. 400 si no es del cliente, no está a favor o ya es señal.</summary>
        [HttpPost]
        [Route("{id:int}/Senales")]
        [ResponseType(typeof(SenalEventoDTO))]
        public async Task<IHttpActionResult> PostSenal(int id, [FromBody] MarcarSenalEventoDTO peticion)
        {
            if (!ServicioEventos.PuedeMarcarSenales(User))
            {
                return Prohibido(ServicioEventos.MENSAJE_SIN_PERMISO_SENALES);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            return Ok(await MarcarSenalYPagar(id, peticion, usuario, resolverPropuestas: ProponerSenales()).ConfigureAwait(false));
        }

        /// <summary>
        /// El camino único de «este apunte es la señal del evento»: lo usan el botón de #591 y la confirmación de una propuesta
        /// (NestoAPI#615), para que confirmar sea exactamente lo mismo que marcarla a mano.
        /// </summary>
        private async Task<SenalEventoDTO> MarcarSenalYPagar(int eventoId, MarcarSenalEventoDTO peticion, string usuario, bool resolverPropuestas)
        {
            SenalEventoDTO senal = await servicio.MarcarSenal(eventoId, peticion, usuario).ConfigureAwait(false);

            // NestoAPI#612: con la facturación de cursos encendida, la señal paga la inscripción del cliente (o la crea, con
            // origen Cobro) y de ahí sale sola la factura del curso con la señal liquidada. Si falla, la señal queda
            // marcada como hasta hoy (pendiente en la lista de #591) y el error va a ELMAH.
            if (FacturarCursoAlCobrar())
            {
                try
                {
                    _ = await inscripciones.InscribirDesdeTransferencia(senal.Id, usuario).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Cursos #612] La señal {senal.Id} está marcada, pero no se ha podido pagar con ella la " +
                        $"inscripción del cliente {senal.Cliente}: {ex.Message}", ex));
                }
            }

            // NestoAPI#615: las propuestas de ese apunte quedan resueltas (la del evento elegido, confirmada; las demás, descartadas).
            if (resolverPropuestas)
            {
                try
                {
                    await propuestas.Resolver(senal.Empresa ?? peticion?.Empresa, senal.NumOrdenExtracto, senal.EventoId, usuario).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Señales #615] La señal {senal.Id} está marcada, pero no se han podido cerrar las propuestas " +
                        $"del apunte {senal.NumOrdenExtracto}: {ex.Message}", ex));
                }
            }
            return senal;
        }

        /// <summary>NestoAPI#612: el interruptor (Web.config Eventos:FacturarCursoAlCobrar). Sustituible en tests.</summary>
        internal Func<bool> FacturarCursoAlCobrar { get; set; } = () => InterruptoresEventos.FacturarCursoAlCobrar;

        /// <summary>NestoAPI#615: el interruptor (Web.config Eventos:ProponerSenales). Sustituible en tests.</summary>
        internal Func<bool> ProponerSenales { get; set; } = () => InterruptorPropuestasSenales.Encendido;

        // ---------------- NestoAPI#615: señales propuestas ----------------

        // GET api/Eventos/Senales/Propuestas?empresa=1
        /// <summary>
        /// Los cobros a favor que pueden ser la señal de un evento, sin confirmar, con sus eventos candidatos (uno o varios).
        /// No salen los que ya son señal ni los que ya no tienen nada a favor.
        /// </summary>
        [HttpGet]
        [Route("Senales/Propuestas")]
        [ResponseType(typeof(List<PropuestaSenalDTO>))]
        public async Task<IHttpActionResult> GetPropuestasSenales(string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            return Ok(await propuestas.LeerPendientes(empresa).ConfigureAwait(false));
        }

        // POST api/Eventos/Senales/Propuestas/Buscar   { Empresa?, Dias? }
        /// <summary>
        /// Busca ahora (sin esperar al barrido de la mañana) en los cobros a cuenta de los últimos días (15 si no se dice) y
        /// devuelve las propuestas pendientes. Administración, Dirección e Informática. Funciona con el interruptor apagado:
        /// solo propone, no marca nada.
        /// </summary>
        [HttpPost]
        [Route("Senales/Propuestas/Buscar")]
        [ResponseType(typeof(List<PropuestaSenalDTO>))]
        public async Task<IHttpActionResult> PostBuscarPropuestasSenales([FromBody] BuscarPropuestasSenalesDTO peticion)
        {
            if (!ServicioEventos.PuedeMarcarSenales(User))
            {
                return Prohibido(ServicioEventos.MENSAJE_SIN_PERMISO_SENALES);
            }
            string empresa = string.IsNullOrWhiteSpace(peticion?.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : peticion.Empresa.Trim();
            int dias = peticion?.Dias ?? ServicioPropuestasSenales.DIAS_BARRIDO;
            if (dias < 1 || dias > 90)
            {
                throw new NestoBusinessException("Indique entre 1 y 90 días.");
            }
            _ = await propuestas.ProponerRecientes(empresa, Hoy().AddDays(-dias)).ConfigureAwait(false);
            return Ok(await propuestas.LeerPendientes(empresa).ConfigureAwait(false));
        }

        /// <summary>NestoAPI#615: sustituible en tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        // POST api/Eventos/Senales/Propuestas/12/Confirmar
        /// <summary>
        /// Confirma la propuesta: marca el apunte como señal de ese evento por el mismo camino que «Es la señal del evento…»
        /// (y, con el corte 2 encendido, paga la inscripción, factura el curso y emite el cupón). Las otras propuestas del mismo
        /// apunte quedan descartadas. Administración, Dirección e Informática. Devuelve la señal. 404 si no existe; 409 si ya
        /// estaba confirmada o descartada; 400 con el motivo si el apunte ya no puede ser señal.
        /// </summary>
        [HttpPost]
        [Route("Senales/Propuestas/{id:int}/Confirmar")]
        [ResponseType(typeof(SenalEventoDTO))]
        public async Task<IHttpActionResult> PostConfirmarPropuestaSenal(int id)
        {
            if (!ServicioEventos.PuedeMarcarSenales(User))
            {
                return Prohibido(ServicioEventos.MENSAJE_SIN_PERMISO_SENALES);
            }
            PropuestaSenalEvento propuesta = await LeerPropuestaPendiente(id).ConfigureAwait(false);
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            var peticion = new MarcarSenalEventoDTO
            {
                Empresa = propuesta.Empresa,
                NumOrdenExtracto = propuesta.NumOrdenExtracto,
                Cliente = propuesta.Cliente,
                Contacto = propuesta.Contacto
            };
            return Ok(await MarcarSenalYPagar(propuesta.EventoId, peticion, usuario, resolverPropuestas: true).ConfigureAwait(false));
        }

        // POST api/Eventos/Senales/Propuestas/12/Descartar
        /// <summary>No es la señal de ese evento: no se vuelve a proponer. Administración, Dirección e Informática. 204.</summary>
        [HttpPost]
        [Route("Senales/Propuestas/{id:int}/Descartar")]
        public async Task<IHttpActionResult> PostDescartarPropuestaSenal(int id)
        {
            if (!ServicioEventos.PuedeMarcarSenales(User))
            {
                return Prohibido(ServicioEventos.MENSAJE_SIN_PERMISO_SENALES);
            }
            _ = await LeerPropuestaPendiente(id).ConfigureAwait(false);
            if (!await propuestas.Descartar(id, UsuarioAuditoriaHelper.Resolver(User, null)).ConfigureAwait(false))
            {
                throw new NestoBusinessException("Otra persona acaba de confirmar o descartar esta propuesta.") { StatusCode = HttpStatusCode.Conflict };
            }
            return StatusCode(HttpStatusCode.NoContent);
        }

        private async Task<PropuestaSenalEvento> LeerPropuestaPendiente(int id)
        {
            PropuestaSenalEvento propuesta = await propuestas.LeerPropuesta(id).ConfigureAwait(false)
                ?? throw new NestoBusinessException($"No existe la propuesta {id}.") { StatusCode = HttpStatusCode.NotFound };
            string estado = propuesta.Estado?.Trim();
            if (estado != EstadosPropuestaSenal.PROPUESTA)
            {
                string como = estado == EstadosPropuestaSenal.CONFIRMADA ? "confirmada" : "descartada";
                string quien = string.IsNullOrWhiteSpace(propuesta.Usuario) ? string.Empty : " por " + propuesta.Usuario.Trim();
                throw new NestoBusinessException($"Esta propuesta ya está {como}{quien}.") { StatusCode = HttpStatusCode.Conflict };
            }
            return propuesta;
        }

        // POST api/Eventos/Inscripciones/7/Facturar
        /// <summary>
        /// NestoAPI#612: relanza la facturación del curso (pedido, factura exenta, liquidación de la señal) desde donde se
        /// quedó; lo hecho no se repite. La tienda del evento, Administración o Dirección. 400 con el motivo si no se puede
        /// automatizar o falla (o si el interruptor está apagado); 409 si la está haciendo otro proceso en ese momento.
        /// </summary>
        [HttpPost]
        [Route("Inscripciones/{id:int}/Facturar")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PostFacturarCurso(int id)
        {
            return Ok(await inscripciones.FacturarCurso(id, User).ConfigureAwait(false));
        }

        // POST api/Eventos/Inscripciones/7/PasarCursoACupon?ensayo=true
        /// <summary>
        /// Carlos 02/12/26: la clienta quiere desgravarse el IVA. Rectificativa de la factura exenta del curso (en su serie, CV → RC, por
        /// CopiarFactura) y factura en NV del producto del cupón en positivo por su base, con el IVA de la ficha; las dos se liquidan entre
        /// sí. El cupón NO se toca. ensayo=true (por defecto) no escribe nada y dice lo que haría. Facturación (Almacén), Administración,
        /// Dirección e Informática (403). 404 sin inscripción; 409 si no procede (sin factura del curso, sin cupón o cupón anulado/caducado,
        /// factura ya corregida, importes distintos, cliente sin IVA o de fin de mes, otro proceso a la vez, rectificativa a medias); 503 sin
        /// Scripts/EventosCursoACupon.sql. Repetirlo devuelve lo hecho (YaHecho) sin repetir nada; tras un fallo, sigue desde donde se quedó.
        /// </summary>
        [HttpPost]
        [Route("Inscripciones/{id:int}/PasarCursoACupon")]
        [ResponseType(typeof(ResultadoCursoACuponDTO))]
        public async Task<IHttpActionResult> PostPasarCursoACupon(int id, bool ensayo = true)
        {
            return Ok(await CursoACupon.Pasar(id, ensayo, User).ConfigureAwait(false));
        }

        private ServicioCursoACupon cursoACupon;

        /// <summary>Carlos 02/12/26: los tests lo inyectan; si no, el de la base de datos.</summary>
        internal ServicioCursoACupon CursoACupon
        {
            get => cursoACupon ?? (cursoACupon = new ServicioCursoACupon(db));
            set => cursoACupon = value;
        }

        // POST api/Eventos/CursoTienda   { Empresa, Cliente, Contacto?, Producto, Importe, Fecha?, ReferenciaTienda?, FormaPago? }
        /// <summary>
        /// NestoAPI#614: Nesto (CanalesExternos) ha importado de la tienda PrestaShop la compra de un curso. En vez de facturarla como
        /// pedido normal, paga la inscripción del cliente (la crea con origen PrestaShop si no la tenía) y sigue el corte 2. 400 con
        /// el interruptor Eventos:CursosDesdePrestashop apagado o con dos eventos con la misma referencia; 404 si no hay evento activo
        /// y por venir con esa referencia; 403 para el cliente de la tienda.
        /// </summary>
        [HttpPost]
        [Route("CursoTienda")]
        [ResponseType(typeof(InscripcionEventoDTO))]
        public async Task<IHttpActionResult> PostCursoTienda([FromBody] CursoTiendaDTO peticion)
        {
            return Ok(await inscripciones.InscribirDesdeTienda(peticion, User).ConfigureAwait(false));
        }

        // DELETE api/Eventos/Senales/7
        /// <summary>
        /// Quita la señal (el apunte vuelve a ser un cobro a cuenta normal). No toca el extracto. NestoAPI#612: si ya facturó el
        /// curso o emitió el cupón, 409 SENAL_EVENTO_YA_USADA diciendo qué falta (la rectificativa del curso, anular el cupón; si el
        /// cupón ya se usó, no se puede). Con la rectificativa hecha y el cupón anulado (o sin ellos), se quita. Si pagó una
        /// inscripción, se suelta de ella (vuelve a pendiente de pago) y se borra, en una transacción.
        /// </summary>
        [HttpDelete]
        [Route("Senales/{id:int}")]
        public async Task<IHttpActionResult> DeleteSenal(int id)
        {
            if (!ServicioEventos.PuedeMarcarSenales(User))
            {
                return Prohibido(ServicioEventos.MENSAJE_SIN_PERMISO_SENALES);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            await servicio.QuitarSenal(id, usuario).ConfigureAwait(false);
            return StatusCode(HttpStatusCode.NoContent);
        }

        /// <summary>Identificado pero sin permiso: 403, no 401 (con 401 el cliente intentaría refrescar el token).</summary>
        private IHttpActionResult Prohibido(string mensaje)
        {
            return ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Forbidden, mensaje));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
