using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Documentos de proveedor (antes «adjuntos de los pedidos de compra»; Carlos 09/12/26 y 10/12/26; ver <see cref="ServicioDocumentosProveedor"/>).
    /// Quién ve, sube y quita cada documento lo decide su ámbito (<see cref="ReglaAmbitoDocumento"/>): Administración, Dirección e Informática,
    /// todos; Compras, «Compras»; el resto, lo que digan los parámetros Compras.Documentos.Ambito.{Ambito}. Nunca se borra nada: se quita
    /// (borrado lógico con motivo). El contenido nunca viaja en los listados y lo del blob lo sirve la API (nunca un enlace hacia fuera).
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PedidosCompraAdjuntosController : ApiController
    {
        public const string CAMPO_AMBITO = "ambito";
        public const string CAMPO_NUMERO = "numeroDocumentoProv";
        public const string CAMPO_TIPO = "tipo";
        public const string CAMPO_MOTIVO = "motivo";

        /// <summary>Sustituibles en los tests.</summary>
        internal IRepositorioAdjuntosPedidosCompra Repositorio { get; set; } = new RepositorioAdjuntosPedidosCompraSql();
        internal IAlmacenDocumentosProveedor Almacen { get; set; } = new AlmacenDocumentosProveedorAzure();
        internal ILectorAmbitosDocumentos Ambitos { get; set; } = new LectorAmbitosDocumentosSql();
        internal Func<DateTime> Ahora { get; set; } = () => DateTime.Now;

        private ServicioDocumentosProveedor Servicio() => new ServicioDocumentosProveedor(Repositorio, Almacen, Ambitos, Ahora);

        private UsuarioDocumentos Quien() => UsuarioDocumentos.Desde(User);

        // GET api/PedidosCompra/Adjuntos/PuedeGestionar → { PuedeVer, Ambitos, AmbitoPorDefecto, PuedeSubir, PuedeQuitar, Estado }
        [HttpGet]
        [Route("api/PedidosCompra/Adjuntos/PuedeGestionar")]
        [ResponseType(typeof(PermisosDocumentosProveedorDTO))]
        public IHttpActionResult GetPuedeGestionar() => Ok(Servicio().Permisos(Quien()));

        // GET api/PedidosCompra/1/221012/Adjuntos → [{ Id, Nombre, …, Ambito, Proveedor, NumeroDocumentoProv, Tipo, PuedeQuitar }] (solo los que ve)
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public IHttpActionResult GetAdjuntos(string empresa, int pedido) => Responder(Servicio().Listar(Quien(), empresa, pedido));

        // GET api/PedidosCompra/1/221012/Adjuntos/7 → el fichero
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos/{id:int}")]
        public async Task<HttpResponseMessage> GetAdjunto(string empresa, int pedido, int id) =>
            Fichero(await Servicio().Descargar(Quien(), empresa, pedido, null, id).ConfigureAwait(false));

        // GET api/Proveedores/1/1252/Documentos?numero=FBADS-… → los documentos de ese proveedor (y ese número entero, si se dice) que ve
        [HttpGet]
        [Route("api/Proveedores/{empresa}/{proveedor}/Documentos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public IHttpActionResult GetDocumentosProveedor(string empresa, string proveedor, string numero = null) =>
            Responder(Servicio().Buscar(Quien(), empresa, proveedor, numero));

        // GET api/Proveedores/1/1252/Documentos/7 → el fichero (aunque no tenga pedido)
        [HttpGet]
        [Route("api/Proveedores/{empresa}/{proveedor}/Documentos/{id:int}")]
        public async Task<HttpResponseMessage> GetDocumentoProveedor(string empresa, string proveedor, int id) =>
            Fichero(await Servicio().Descargar(Quien(), empresa, null, proveedor, id).ConfigureAwait(false));

        // POST api/PedidosCompra/1/221012/Adjuntos  multipart/form-data: «fichero» (uno o varios; PDF o imagen, 10 MB) y, opcionales,
        // «ambito», «numeroDocumentoProv» y «tipo» (Factura, Rectificativa, Albaran, Otro) → 201
        [HttpPost]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public async Task<IHttpActionResult> PostAdjuntos(string empresa, int pedido)
        {
            if (Request.Content == null || !Request.Content.IsMimeMultipartContent())
            {
                return Content(HttpStatusCode.UnsupportedMediaType, new HttpError(
                    $"Envíe los ficheros como multipart/form-data en el campo «{ReglasAdjuntosNovedades.CAMPO_FICHERO}»."));
            }
            UsuarioDocumentos quien = Quien();
            ServicioDocumentosProveedor servicio = Servicio();
            if (!servicio.Permisos(quien).PuedeVer)
            {
                return Content(HttpStatusCode.Forbidden, new { Codigo = ServicioDocumentosProveedor.CODIGO_SIN_PERMISO, Mensaje = "Usted no puede subir documentos de proveedor." });
            }
            MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            string ambito = null, numero = null, tipo = null;
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (string.IsNullOrEmpty(nombre) && !string.IsNullOrEmpty(campo))
                {
                    if (string.Equals(campo, CAMPO_AMBITO, StringComparison.OrdinalIgnoreCase))
                    {
                        ambito = (await parte.ReadAsStringAsync().ConfigureAwait(false))?.Trim();
                        continue;
                    }
                    if (string.Equals(campo, CAMPO_NUMERO, StringComparison.OrdinalIgnoreCase))
                    {
                        numero = (await parte.ReadAsStringAsync().ConfigureAwait(false))?.Trim();
                        continue;
                    }
                    if (string.Equals(campo, CAMPO_TIPO, StringComparison.OrdinalIgnoreCase))
                    {
                        tipo = (await parte.ReadAsStringAsync().ConfigureAwait(false))?.Trim();
                        continue;
                    }
                }
                if (!string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    continue;
                }
                ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, await parte.ReadAsByteArrayAsync().ConfigureAwait(false)));
            }
            ValidacionAdjuntosNovedad validacion = ReglasAdjuntosNovedades.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.TipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(validacion.Error))
                    : (IHttpActionResult)BadRequest(validacion.Error);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            List<FicheroDocumento> validos = validacion.Adjuntos.Select(a => new FicheroDocumento { Nombre = a.Nombre, Tipo = a.Tipo, Contenido = a.Contenido }).ToList();
            return Responder(await servicio.Subir(quien, usuario, empresa, pedido, validos, ambito, numero, tipo).ConfigureAwait(false));
        }

        // ---- NestoAPI#934 (29/12/26): los documentos de una factura de compra y de su asiento

        /// <summary>Sustituible en los tests.</summary>
        internal IRepositorioDocumentosFacturaCompra RepositorioFactura { get; set; } = new RepositorioDocumentosFacturaCompraSql();

        private ServicioDocumentosFacturaCompra ServicioFactura() => new ServicioDocumentosFacturaCompra(RepositorioFactura, Almacen, Ambitos, Ahora);

        // GET api/PedidosCompra/1/Facturas/88130/Documentos → los que ve (para descargarlos, api/Proveedores/{empresa}/{proveedor}/Documentos/{id})
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/Facturas/{factura}/Documentos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public IHttpActionResult GetDocumentosFactura(string empresa, string factura) => Responder(ServicioFactura().DeFactura(Quien(), empresa, factura));

        // GET api/PedidosCompra/1/Asientos/123456/Documentos
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/Asientos/{asiento:int}/Documentos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public IHttpActionResult GetDocumentosAsiento(string empresa, int asiento) => Responder(ServicioFactura().DeAsiento(Quien(), empresa, asiento));

        // POST api/PedidosCompra/1/Facturas/88130/Documentos  multipart/form-data con UN PDF en «fichero» → 201 (guardado) o 200 (ya estaba: solo se
        // enlaza). El proveedor, su número, el asiento y el pedido los pone la API de la factura. 503 { Codigo, Mensaje } si no se puede guardar.
        [HttpPost]
        [Route("api/PedidosCompra/{empresa}/Facturas/{factura}/Documentos")]
        [ResponseType(typeof(AdjuntoPedidoCompraDTO))]
        public async Task<IHttpActionResult> PostDocumentoFactura(string empresa, string factura)
        {
            (string error, AdjuntoNovedadAGrabar pdf) = await Infraestructure.PedidosCompra.FacturasCorreo.LectorPdfPeticion.LeerUno(Request).ConfigureAwait(false);
            if (error != null)
            {
                return Error(400, ServicioDocumentosProveedor.CODIGO_DATOS, error);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            return Responder(await ServicioFactura().Adjuntar(Quien(), usuario, empresa, factura,
                new FicheroDocumento { Nombre = pdf.Nombre, Tipo = pdf.Tipo, Contenido = pdf.Contenido }).ConfigureAwait(false));
        }

        // DELETE api/PedidosCompra/1/221012/Adjuntos/7?motivo=… → 204. Borrado LÓGICO (el documento y su fichero se conservan) con rastro en
        // Modificaciones, Tabla «PedidoCompraAdjunto».
        [HttpDelete]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos/{id:int}")]
        public IHttpActionResult DeleteAdjunto(string empresa, int pedido, int id, string motivo = null)
        {
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            ResultadoDocumentos<AdjuntoPedidoCompraDTO> r = Servicio().Quitar(Quien(), usuario, empresa, pedido, id, motivo);
            return r.Http == 204 ? StatusCode(HttpStatusCode.NoContent) : Error(r.Http, r.Codigo, r.Mensaje);
        }

        // POST api/PedidosCompra/Adjuntos/Migrar?aplicar=false&maximo=25  (Dirección / Informática; fuera de horario)
        // Pasa el contenido de la columna al blob, de uno en uno, comprobado byte a byte; idempotente. Sin aplicar, solo mira.
        [HttpPost]
        [Route("api/PedidosCompra/Adjuntos/Migrar")]
        [ResponseType(typeof(MigracionDocumentosProveedorDTO))]
        public async Task<IHttpActionResult> PostMigrar(bool aplicar = false, int? maximo = null)
        {
            if (!PuedeMigrar(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Codigo = ServicioDocumentosProveedor.CODIGO_SIN_PERMISO, Mensaje = "La migración de los documentos la lanzan Dirección e Informática." });
            }
            return Ok(await Servicio().Migrar(aplicar, maximo).ConfigureAwait(false));
        }

        internal static bool PuedeMigrar(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        // ------------------------------------------------------------------ respuestas

        private IHttpActionResult Responder<T>(ResultadoDocumentos<T> r)
        {
            if (r.Http == 200)
            {
                return Ok(r.Datos);
            }
            if (r.Http == 201)
            {
                return Content(HttpStatusCode.Created, r.Datos);
            }
            return Error(r.Http, r.Codigo, r.Mensaje);
        }

        private IHttpActionResult Error(int http, string codigo, string mensaje) =>
            Content((HttpStatusCode)http, new { Codigo = codigo, Mensaje = mensaje });

        private HttpResponseMessage Fichero(ResultadoDocumentos<DescargaDocumento> r)
        {
            if (r.Http != 200 || r.Datos?.Contenido == null)
            {
                return Request.CreateResponse((HttpStatusCode)(r.Http == 200 ? 404 : r.Http), new { Codigo = r.Codigo, Mensaje = r.Mensaje });
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(r.Datos.Contenido) };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(r.Datos.TipoContenido);
            respuesta.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"" + ReglasAdjuntosNovedades.NombreAscii(r.Datos.Nombre) + "\"",
                FileNameStar = r.Datos.Nombre
            };
            respuesta.Content.Headers.ContentLength = r.Datos.Contenido.Length;
            // Privado: que no lo guarde ningún proxy
            respuesta.Headers.CacheControl = new CacheControlHeaderValue { Private = true, NoStore = true };
            return respuesta;
        }
    }
}
