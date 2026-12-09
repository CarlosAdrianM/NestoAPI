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
    /// Adjuntos de los pedidos de compra, de cualquier proveedor (Carlos 09/12/26; ver <see cref="RepositorioAdjuntosPedidosCompraSql"/>). Leer
    /// y subir, cualquier empleado; borrar, Administración, Compras, Dirección e Informática (con rastro en Modificaciones). Sin la tabla,
    /// 503 SIN_TABLA. El contenido nunca viaja en el listado.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class PedidosCompraAdjuntosController : ApiController
    {
        public const string MENSAJE_SIN_TABLA = "Todavía no existen los adjuntos de los pedidos de compra: hay que lanzar Scripts/PedidosCompraAdjuntos_FacturasMeta.sql.";

        /// <summary>Sustituible en los tests.</summary>
        internal IRepositorioAdjuntosPedidosCompra Repositorio { get; set; } = new RepositorioAdjuntosPedidosCompraSql();

        // GET api/PedidosCompra/1/221012/Adjuntos → [{ Id, Nombre, TipoContenido, Tamano, Huella, Origen, NumeroFacturaProveedor, Usuario, Fecha }]
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos")]
        [ResponseType(typeof(List<AdjuntoPedidoCompraDTO>))]
        public IHttpActionResult GetAdjuntos(string empresa, int pedido)
        {
            if (!Repositorio.ExisteTabla())
            {
                return SinTabla();
            }
            return Ok(Repositorio.Listar(empresa, pedido) ?? new List<AdjuntoPedidoCompraDTO>());
        }

        // GET api/PedidosCompra/1/221012/Adjuntos/7 → el fichero
        [HttpGet]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos/{id:int}")]
        public HttpResponseMessage GetAdjunto(string empresa, int pedido, int id)
        {
            if (!Repositorio.ExisteTabla())
            {
                return Request.CreateResponse(HttpStatusCode.ServiceUnavailable, new { Codigo = "SIN_TABLA", Mensaje = MENSAJE_SIN_TABLA });
            }
            AdjuntoPedidoCompraContenido adjunto = Repositorio.Leer(empresa, pedido, id);
            if (adjunto?.Contenido == null)
            {
                return Request.CreateResponse(HttpStatusCode.NotFound);
            }
            var respuesta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(adjunto.Contenido) };
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(adjunto.TipoContenido) ? "application/octet-stream" : adjunto.TipoContenido.Trim());
            string nombre = string.IsNullOrWhiteSpace(adjunto.Nombre) ? "adjunto" : adjunto.Nombre.Trim();
            respuesta.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"" + ReglasAdjuntosNovedades.NombreAscii(nombre) + "\"",
                FileNameStar = nombre
            };
            respuesta.Content.Headers.ContentLength = adjunto.Contenido.Length;
            return respuesta;
        }

        // POST api/PedidosCompra/1/221012/Adjuntos  multipart/form-data, campo «fichero» (uno o varios; PDF o imagen, 10 MB) → 201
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
            if (!Repositorio.ExisteTabla())
            {
                return SinTabla();
            }
            if (!Repositorio.ExistePedido(empresa, pedido))
            {
                return NotFound();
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
            ValidacionAdjuntosNovedad validacion = ReglasAdjuntosNovedades.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.TipoNoPermitido
                    ? Content(HttpStatusCode.UnsupportedMediaType, new HttpError(validacion.Error))
                    : (IHttpActionResult)BadRequest(validacion.Error);
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            List<AdjuntoPedidoCompraDTO> creados = validacion.Adjuntos.Select(a => Repositorio.Crear(new AdjuntoPedidoCompraNuevo
            {
                Empresa = empresa,
                Pedido = pedido,
                Nombre = a.Nombre,
                TipoContenido = a.Tipo,
                Contenido = a.Contenido,
                Origen = OrigenesAdjuntoPedidoCompra.MANUAL,
                Usuario = usuario
            })).ToList();
            return Content(HttpStatusCode.Created, creados);
        }

        // DELETE api/PedidosCompra/1/221012/Adjuntos/7 → 204 (rastro en Modificaciones, Tabla «PedidoCompraAdjunto»)
        [HttpDelete]
        [Route("api/PedidosCompra/{empresa}/{pedido:int}/Adjuntos/{id:int}")]
        public IHttpActionResult DeleteAdjunto(string empresa, int pedido, int id)
        {
            if (!PuedeBorrar(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError("Los adjuntos de los pedidos de compra los borran Administración, Compras, Dirección e Informática."));
            }
            if (!Repositorio.ExisteTabla())
            {
                return SinTabla();
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            return Repositorio.Borrar(empresa, pedido, id, usuario) != null ? (IHttpActionResult)StatusCode(HttpStatusCode.NoContent) : NotFound();
        }

        internal static bool PuedeBorrar(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        private IHttpActionResult SinTabla() =>
            Content(HttpStatusCode.ServiceUnavailable, new { Codigo = "SIN_TABLA", Mensaje = MENSAJE_SIN_TABLA });
    }
}
