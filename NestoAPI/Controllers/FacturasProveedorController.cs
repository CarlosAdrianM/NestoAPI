using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo;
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

        /// <summary>Sustituible en los tests.</summary>
        internal Func<string, string> LeerParametroPropio { get; set; } =
            usuario => PermisoPorFilaPropia.Leer(usuario, Constantes.ParametrosUsuario.COMPRAS_USAR_FACTURA_PROVEEDOR);

        /// <summary>
        /// GET api/FacturasProveedor/PuedeUsar → bool: quién VE la ventana «Factura de proveedor» de Nesto (Nesto#660; de momento, solo Carlos).
        /// Los endpoints de compras siguen con sus permisos de siempre.
        /// </summary>
        [HttpGet]
        [Route("api/FacturasProveedor/PuedeUsar")]
        [ResponseType(typeof(bool))]
        public IHttpActionResult GetPuedeUsar() => Ok(PermisoPorFilaPropia.Tiene(User, LeerParametroPropio));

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

        // ------------------------------------------------------------------ facturas del buzón de Compras en sombra (corte 2, 10/12/26)

        public const int DIAS_SOMBRA_DEFECTO = 7;
        public const int DIAS_SOMBRA_MAXIMO = 60;
        public const int DIAS_LECTURA_MAXIMO = 30;

        /// <summary>Sustituible en los tests.</summary>
        internal Func<ServicioFacturasCorreoSombra> CrearServicioCorreo { get; set; } = FacturasCorreoSombraJobsService.Crear;

        /// <summary>Encola la lectura en Hangfire y devuelve el id del job. Sustituible en los tests.</summary>
        internal Func<int, string, string> EncolarLectura { get; set; } = (dias, usuario) =>
            Hangfire.BackgroundJob.Enqueue(() => FacturasCorreoSombraJobsService.LeerAMano(dias, usuario));

        private const string SIN_PERMISO_CORREO = "Lo reconocido del buzón de Compras lo ven Compras, Administración, Dirección e Informática.";

        /// <summary>
        /// GET api/FacturasProveedor/Correo/Sombra?dias=7&amp;certeza=Segura,Probable — lo reconocido EN SOMBRA en los adjuntos del buzón de
        /// Compras (recibidos en los últimos 1-60 días; filtro opcional por certeza: Segura, Probable, Dudosa, NoEsFactura, YaEsta). Solo
        /// lectura. Sin la tabla, 200 con Estado «SinTabla». Compras, Administración, Dirección e Informática.
        /// </summary>
        [HttpGet]
        [Route("api/FacturasProveedor/Correo/Sombra")]
        [ResponseType(typeof(RespuestaFacturasCorreoSombraDTO))]
        public IHttpActionResult GetCorreoSombra(int dias = DIAS_SOMBRA_DEFECTO, string certeza = null)
        {
            if (!ServicioFacturasCorreoSombra.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError(SIN_PERMISO_CORREO));
            }
            if (dias < 1 || dias > DIAS_SOMBRA_MAXIMO)
            {
                return BadRequest($"Los días van de 1 a {DIAS_SOMBRA_MAXIMO}.");
            }
            var certezas = new List<CertezaFacturaCorreo>();
            foreach (string valor in (certeza ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(v => v.Trim()))
            {
                if (!Enum.TryParse(valor, true, out CertezaFacturaCorreo c) || int.TryParse(valor, out _))
                {
                    return BadRequest($"Certeza «{valor}» desconocida: use Segura, Probable, Dudosa, NoEsFactura o YaEsta.");
                }
                certezas.Add(c);
            }
            return Ok(CrearServicioCorreo().Consultar(dias, certezas));
        }

        /// <summary>
        /// POST api/FacturasProveedor/Correo/Sombra/Leer?dias=7 — encola en Hangfire UNA lectura del buzón de los últimos 1-30 días (aunque el
        /// job esté apagado: solo apunta en la sombra, nunca adjunta). 202 con el id del job. Compras, Administración, Dirección e Informática.
        /// </summary>
        [HttpPost]
        [Route("api/FacturasProveedor/Correo/Sombra/Leer")]
        public IHttpActionResult PostCorreoSombraLeer(int dias = DIAS_SOMBRA_DEFECTO)
        {
            if (!ServicioFacturasCorreoSombra.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError(SIN_PERMISO_CORREO));
            }
            if (dias < 1 || dias > DIAS_LECTURA_MAXIMO)
            {
                return BadRequest($"Los días van de 1 a {DIAS_LECTURA_MAXIMO}.");
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            string job = EncolarLectura(dias, usuario);
            return Content(HttpStatusCode.Accepted, new LecturaFacturasCorreoEncoladaDTO
            {
                JobId = job,
                Dias = dias,
                Mensaje = $"Lectura de los últimos {dias} día(s) encolada. El resultado aparecerá en GET api/FacturasProveedor/Correo/Sombra " +
                    $"y, si hay algo nuevo, en ELMAH «{ServicioFacturasCorreoSombra.ETIQUETA}»."
            });
        }

        // ------------------------------------------------------------------ adjuntar las facturas del correo (corte 3, 23/12/26)

        /// <summary>Sustituible en los tests.</summary>
        internal Func<ServicioAdjuntarFacturasCorreo> CrearServicioAdjuntar { get; set; } = ServicioAdjuntarFacturasCorreo.Crear;

        /// <summary>
        /// GET api/FacturasProveedor/Correo/Adjuntar?dias=7&amp;todas=false — cada factura reconocida en el buzón de Compras (1-60 días) con el
        /// documento de proveedor en que se guardó, o lo que se haría con ella (sola, a mano o nada, y por qué). «todas» añade lo que no son
        /// facturas. Solo lectura. Quien ve los documentos del ámbito «Compras».
        /// </summary>
        [HttpGet]
        [Route("api/FacturasProveedor/Correo/Adjuntar")]
        [ResponseType(typeof(RespuestaAdjuntarFacturasCorreoDTO))]
        public IHttpActionResult GetCorreoAdjuntar(int dias = DIAS_SOMBRA_DEFECTO, bool todas = false)
        {
            ServicioAdjuntarFacturasCorreo servicio = CrearServicioAdjuntar();
            if (!servicio.PuedeAdjuntar(UsuarioDocumentos.Desde(User)))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError("Usted no puede ver los documentos de Compras."));
            }
            if (dias < 1 || dias > DIAS_SOMBRA_MAXIMO)
            {
                return BadRequest($"Los días van de 1 a {DIAS_SOMBRA_MAXIMO}.");
            }
            return Ok(servicio.Consultar(dias, todas));
        }

        /// <summary>
        /// POST api/FacturasProveedor/Correo/Sombra/{id}/Adjuntar?ensayo=true — guarda A MANO, como documento de proveedor del ámbito
        /// «Compras», una factura reconocida que usted ha comprobado (las Probable, que nunca van solas). Ensayo por defecto. No depende del
        /// interruptor del job. 200 en ensayo; 201 guardada; 409 si ya está o no se puede; 404, 403 y 503. Siempre con el mismo cuerpo.
        /// </summary>
        [HttpPost]
        [Route("api/FacturasProveedor/Correo/Sombra/{id:int}/Adjuntar")]
        [ResponseType(typeof(ResultadoAdjuntarFacturaCorreoDTO))]
        public async Task<IHttpActionResult> PostCorreoAdjuntar(int id, bool? ensayo = null)
        {
            string usuario = UsuarioAuditoriaHelper.Resolver(User, UsuarioAuditoriaHelper.DESCONOCIDO);
            ResultadoDocumentos<ResultadoAdjuntarFacturaCorreoDTO> r = await CrearServicioAdjuntar()
                .AdjuntarAMano(UsuarioDocumentos.Desde(User), usuario, id, ensayo ?? true).ConfigureAwait(false);
            return Content((HttpStatusCode)r.Http, r.Datos);
        }

        // ------------------------------------------------------------------ leer un PDF suelto (NestoAPI#935, 29/12/26)

        /// <summary>Sustituible en los tests.</summary>
        internal Func<ServicioLeerFacturaPdf> CrearServicioLeer { get; set; } = ServicioLeerFacturaPdf.Crear;

        /// <summary>
        /// POST api/FacturasProveedor/Leer — multipart/form-data con UN PDF en el campo «fichero». Lee la factura con el mismo lector que el buzón
        /// de Compras y devuelve la propuesta: proveedor, número, fecha, bases e IVA por tipo y total, lo seguro que es cada dato, si ya está
        /// registrada y si hay un pedido que cuadra. Solo lectura: NO guarda el PDF. 200 siempre que haya un PDF (aunque no se lea nada); 400 si
        /// no es exactamente un PDF. Compras, Administración, Dirección e Informática.
        /// </summary>
        [HttpPost]
        [Route("api/FacturasProveedor/Leer")]
        [ResponseType(typeof(PropuestaFacturaPdfDTO))]
        public async Task<IHttpActionResult> PostLeer()
        {
            if (!ServicioFacturasCorreoSombra.PuedeVer(User))
            {
                return Content(HttpStatusCode.Forbidden, new HttpError("Las facturas de proveedor las leen Compras, Administración, Dirección e Informática."));
            }
            (string error, AdjuntoNovedadAGrabar pdf) = await LectorPdfPeticion.LeerUno(Request).ConfigureAwait(false);
            if (error != null)
            {
                return BadRequest(error);
            }
            return Ok(CrearServicioLeer().Leer(pdf.Nombre, pdf.Contenido));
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

    /// <summary>Cuerpo del 202 de POST api/FacturasProveedor/Correo/Sombra/Leer.</summary>
    public class LecturaFacturasCorreoEncoladaDTO
    {
        public string JobId { get; set; }
        public int Dias { get; set; }
        public string Mensaje { get; set; }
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
