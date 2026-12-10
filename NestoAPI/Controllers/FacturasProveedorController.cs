using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Facturas de proveedores a partir de su PDF (Carlos 09/12/26). Por ahora, las de Meta Ads (proveedor 1252): ver
    /// <see cref="ServicioFacturasMeta"/> y docs/claude/compras.md, «Facturas de Meta Ads a partir de su PDF».
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class FacturasProveedorController : ApiController
    {
        public const string CAMPO_ENSAYO = "Ensayo";

        /// <summary>Sustituible en los tests.</summary>
        internal Func<ServicioFacturasMeta> CrearServicio { get; set; } = () => new ServicioFacturasMeta(
            new RepositorioFacturasMetaSql(), new LectorTextoPdfPig(), LeerParametros);

        internal static ParametrosFacturasMeta LeerParametros() => ParametrosFacturasMeta.Leer(clave =>
            new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, ParametrosFacturasMeta.USUARIO_DEFECTO, clave));

        /// <summary>
        /// POST api/FacturasProveedor/Meta?ensayo=true — multipart/form-data con uno o varios PDF en el campo «fichero» (y, si se quiere, el
        /// campo «Ensayo»). Ensayo por defecto (sin valor o null = true): lee cada PDF y dice lo que haría, sin tocar nada. Con Ensayo=false y el
        /// interruptor Compras.FacturasMeta = «1», registra cada factura registrable (pedido del 1252 facturado y pendiente de pago, PDF adjunto).
        /// Administración, Dirección e Informática. 200 con una fila por PDF; 409 FACTURA_YA_REGISTRADA si, de verdad, TODAS ya estaban.
        /// </summary>
        [HttpPost]
        [Route("api/FacturasProveedor/Meta")]
        [ResponseType(typeof(RespuestaFacturasMetaDTO))]
        public async Task<IHttpActionResult> PostMeta(bool? ensayo = null)
        {
            if (!ServicioFacturasMeta.PuedeRegistrar(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError("Las facturas de Meta las registran Administración, Dirección e Informática."));
            }
            if (Request.Content == null || !Request.Content.IsMimeMultipartContent())
            {
                return Content(HttpStatusCode.UnsupportedMediaType, new HttpError(
                    $"Envíe los PDF como multipart/form-data en el campo «{ReglasAdjuntosNovedades.CAMPO_FICHERO}»."));
            }
            MultipartMemoryStreamProvider partes = await Request.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            string ensayoFormulario = null;
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (string.Equals(campo, CAMPO_ENSAYO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    ensayoFormulario = (await parte.ReadAsStringAsync().ConfigureAwait(false))?.Trim();
                    continue;
                }
                if (!string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(nombre))
                {
                    continue;
                }
                ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, await parte.ReadAsByteArrayAsync().ConfigureAwait(false)));
            }

            bool esEnsayo = EsEnsayo(ensayo, ensayoFormulario);
            string errorFicheros = ValidarPdfs(ficheros, out List<PdfFacturaMeta> pdfs);
            if (errorFicheros != null)
            {
                return BadRequest(errorFicheros);
            }

            ServicioFacturasMeta servicio = CrearServicio();
            if (!esEnsayo)
            {
                ParametrosFacturasMeta p = servicio.Parametros();
                if (p == null || !p.Encendido)
                {
                    return Content(HttpStatusCode.Conflict, new ErrorFacturasMetaDTO
                    {
                        Codigo = "REGISTRO_APAGADO",
                        Mensaje = $"El registro de las facturas de Meta está apagado (ParametrosUsuario «(defecto)» {ParametrosFacturasMeta.CLAVE_INTERRUPTOR} " +
                            "distinto de «1»): solo se puede ensayar."
                    });
                }
                if (!servicio.HayTablaAdjuntos())
                {
                    return Content(HttpStatusCode.ServiceUnavailable, new ErrorFacturasMetaDTO { Codigo = "SIN_TABLA", Mensaje = ServicioFacturasMeta.MENSAJE_SIN_TABLA });
                }
                // Documentos de proveedor en el blob (10/12/26): con el script A el PDF va al blob; sin cadena o sin contenedor, 503 claro
                string sinAlmacenamiento = await servicio.MotivoSinAlmacenamiento().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(sinAlmacenamiento))
                {
                    return Content(HttpStatusCode.ServiceUnavailable, new ErrorFacturasMetaDTO { Codigo = PreparadorContenidoDocumento.CODIGO_SIN_BLOB, Mensaje = sinAlmacenamiento });
                }
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            RespuestaFacturasMetaDTO respuesta = await servicio.Procesar(pdfs, esEnsayo, usuario).ConfigureAwait(false);
            if (!esEnsayo && respuesta.Facturas.Count > 0 && respuesta.Facturas.All(f => f.Codigo == ServicioFacturasMeta.CODIGO_YA_REGISTRADA))
            {
                return Content(HttpStatusCode.Conflict, new ErrorFacturasMetaDTO
                {
                    Codigo = ServicioFacturasMeta.CODIGO_YA_REGISTRADA,
                    Mensaje = string.Join(" ", respuesta.Facturas.Select(f => f.Mensaje)),
                    Pedido = respuesta.Facturas.Count == 1 ? respuesta.Facturas[0].Pedido : null,
                    Respuesta = respuesta
                });
            }
            return Ok(respuesta);
        }

        /// <summary>Ensayo salvo que digan «false» (en la consulta o en el formulario); sin valor o null, ensayo.</summary>
        internal static bool EsEnsayo(bool? consulta, string formulario)
        {
            if (consulta.HasValue)
            {
                return consulta.Value;
            }
            if (bool.TryParse(formulario, out bool valor))
            {
                return valor;
            }
            return formulario != "0";
        }

        /// <summary>Solo PDF, hasta 10 MB cada uno y como mucho <see cref="ServicioFacturasMeta.MAXIMO_PDFS"/> (las reglas de los adjuntos).</summary>
        internal static string ValidarPdfs(List<(string Nombre, string Tipo, byte[] Contenido)> ficheros, out List<PdfFacturaMeta> pdfs)
        {
            pdfs = new List<PdfFacturaMeta>();
            if (ficheros.Count > ServicioFacturasMeta.MAXIMO_PDFS)
            {
                return $"Como mucho {ServicioFacturasMeta.MAXIMO_PDFS} PDF por petición.";
            }
            ValidacionAdjuntosNovedad validacion = ReglasAdjuntosNovedades.Validar(ficheros);
            if (validacion.Error != null)
            {
                return validacion.Error;
            }
            foreach (AdjuntoNovedadAGrabar a in validacion.Adjuntos)
            {
                if (a.Tipo != ReglasAdjuntosNovedades.TIPO_PDF)
                {
                    return $"«{a.Nombre}» no es un PDF: las facturas de Meta se leen de su PDF.";
                }
                pdfs.Add(new PdfFacturaMeta { Nombre = a.Nombre, Contenido = a.Contenido });
            }
            return null;
        }
    }

    /// <summary>Cuerpo de los 409/503 de api/FacturasProveedor/Meta.</summary>
    public class ErrorFacturasMetaDTO
    {
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public int? Pedido { get; set; }
        public RespuestaFacturasMetaDTO Respuesta { get; set; }
    }
}
