using NestoAPI.Infraestructure;
using NestoAPI.Infrastructure;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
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
    public class FacturasController : ApiController
    {
        private readonly IServicioFacturas servicio;
        private readonly IGestorFacturas gestor;

        public FacturasController()
        {
            servicio = new ServicioFacturas();
            // Sugerencia 1167: las facturas mandadas a mano salen a nombre de quien las manda
            gestor = new GestorFacturas(servicio)
            {
                // NestoAPI#854: con el vendedor del token (NestoApp), como EnvioDocumentosCorreoController. Se lee al enviar
                // (dentro de la petición), no al construir el controlador.
                RemitenteDelUsuario = usuario => new Infraestructure.EnvioDocumentosCorreo.ProveedorDocumentosCorreo().DatosRemitenteUsuario(usuario, VendedorDelToken())
            };
        }

        /// <summary>El claim «Vendedor» de quien llama (NestoApp), o null.</summary>
        internal string VendedorDelToken()
        {
            string vendedor = (User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("Vendedor")?.Value?.Trim();
            return string.IsNullOrEmpty(vendedor) ? null : vendedor;
        }

        internal FacturasController(IServicioFacturas servicio, IGestorFacturas gestor)
        {
            this.servicio = servicio;
            this.gestor = gestor;
        }

        /// <summary>25/11/26: LA REGLA de los documentos que no salen (<see cref="ReglaDocumentoNoDescargable"/>), con la cabecera del pedido.</summary>
        internal ComprobadorDocumentoDescargable Comprobador
        {
            get => comprobador ?? (comprobador = new ComprobadorDocumentoDescargable(servicio));
            set => comprobador = value;
        }
        private ComprobadorDocumentoDescargable comprobador;

        internal const string MOTIVO_SOLO_EMPLEADOS_CORREO ="Solo los empleados pueden enviar facturas por correo.";

        /// <summary>NestoAPI#723: cambia el P.O. de una factura emitida (empresa, número, P.O., usuario) → el anterior. Sustituible en los tests.</summary>
        internal Func<string, string, string, string, Task<string>> CambiarSuPedidoFactura { get; set; } = async (empresa, numero, suPedido, usuario) =>
        {
            using (var db = new NVEntities())
            {
                return await Infraestructure.Clientes.SuPedidoFactura.Cambiar(db, empresa, numero, suPedido, usuario).ConfigureAwait(false);
            }
        };

        public const string MOTIVO_SIN_PERMISO_SUPEDIDO = "Solo Administración, Dirección o Informática pueden cambiar el P.O. de una factura emitida.";

        // PUT api/Facturas/1/NV2616075/SuPedido   { "SuPedido": "4500123456" }
        /// <summary>
        /// NestoAPI#723: pone o cambia el P.O. («Su pedido») de una factura ya emitida, y el de su pedido. No hace falta abonar y
        /// facturar de nuevo: el P.O. no forma parte del registro de facturación de Verifactu. Queda en Modificaciones.
        /// </summary>
        [HttpPut]
        [Authorize]
        [Route("api/Facturas/{empresa}/{numero}/SuPedido")]
        public async Task<IHttpActionResult> PutSuPedido(string empresa, string numero, [FromBody] SuPedidoFacturaDTO peticion)
        {
            var principal = User as System.Security.Claims.ClaimsPrincipal;
            if (principal == null || !(principal.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION) || principal.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || principal.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SIN_PERMISO_SUPEDIDO);
            }
            string motivo = Infraestructure.Clientes.SuPedidoFactura.Normalizar(peticion?.SuPedido, out string limpio);
            if (motivo != null)
            {
                return BadRequest(motivo);
            }
            try
            {
                string anterior = await CambiarSuPedidoFactura(empresa, numero, limpio, User.Identity?.Name).ConfigureAwait(false);
                return Ok(new SuPedidoFacturaDTO { Empresa = empresa, Numero = numero?.Trim(), SuPedido = limpio, SuPedidoAnterior = anterior });
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return Content(ex.StatusCode, ex.Message);
            }
        }
        // (TNV 07/10/26: y el cliente de la tienda, solo las suyas; ver ComprobarEnvioDelCliente)

        /// <summary>
        /// Nesto#259: mandar facturas a una dirección cualquiera (y ver el correo de facturas de un cliente) es solo para
        /// empleados (token de Nesto con IsEmployee=true). Una clienta de TNV o un vendedor de NestoApp no puede.
        /// </summary>
        private bool EsEmpleado()
            => (User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("IsEmployee")?.Value == "true";

        /// <summary>Vendedores de NestoApp (06/11/26): (empresa, usuario, vendedor, cliente) → si el cliente es suyo. Sustituible en los tests.</summary>
        internal Func<string, string, string, string, bool> EsClienteDelVendedor { get; set; } = Infraestructure.Seguridad.ClientesDelVendedor.EsDelVendedor;

        /// <summary>Vendedor de NestoApp (IsVendedor con su código; ni empleado ni cliente de la tienda).</summary>
        private bool EsVendedor()
            => Infraestructure.Seguridad.ClientesDelVendedor.EsVendedorDeNestoApp(User?.Identity as System.Security.Claims.ClaimsIdentity);

        /// <summary>
        /// Vendedores de NestoApp (06/11/26): si la factura es de un cliente del vendedor (CabFacturaVta.Nº_Cliente, regla de
        /// <see cref="Infraestructure.Seguridad.ClientesDelVendedor"/>). Inexistente = no es suya, para no desvelar qué facturas existen.
        /// </summary>
        private bool FacturaEsDeClienteDelVendedor(string empresa, string numeroFactura)
        {
            if (string.IsNullOrWhiteSpace(numeroFactura))
            {
                return false;
            }
            string empresaFactura = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            CabFacturaVta cab = servicio.CargarCabFactura(empresaFactura, numeroFactura.Trim());
            return cab != null && Infraestructure.Seguridad.ClientesDelVendedor.PuedeElVendedor(
                User?.Identity as System.Security.Claims.ClaimsIdentity, empresaFactura, cab.Nº_Cliente?.Trim(), EsClienteDelVendedor);
        }

        // GET api/Facturas
        // NestoAPI#601: exige token y un cliente de la tienda solo ve las suyas (antes era anónimo)
        [HttpGet]
        [Authorize]
        [Route("api/Facturas/FacturaJson")]
        [ResponseType(typeof(Factura))]
        public async Task<IHttpActionResult> GetFacturaJson(string empresa, string numeroFactura)
        {
            string clienteTienda = ClienteDelToken();
            if (clienteTienda != null && !FacturaEsDelCliente(clienteTienda, empresa, numeroFactura))
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SOLO_FACTURAS_PROPIAS_VER);
            }

            // CONTROL DE SEGURIDAD (25/11/26): LA REGLA de lo que no sale (empresa espejo, serie sin descarga como GB, o un
            // pedido que va a la espejo: IVA de la cabecera NULL)
            try
            {
                Comprobador.ComprobarDocumento(empresa, numeroFactura);
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                return Content(HttpStatusCode.Forbidden, ex.Message);
            }

            Factura factura = gestor.LeerFactura(empresa, numeroFactura);

            return Ok(factura);
        }

        // GET api/Facturas
        // NestoAPI#601: exige token y un cliente de la tienda solo descarga las suyas (antes cualquiera con la URL
        // descargaba cualquier factura cambiando el número, que es correlativo)
        [HttpGet]
        [Authorize]
        public async Task<HttpResponseMessage> GetFactura(string empresa, string numeroFactura, bool papelConMembrete = false, bool mostrarImagenes = false)
        {
            string clienteTienda = ClienteDelToken();
            if (clienteTienda != null && !FacturaEsDelCliente(clienteTienda, empresa, numeroFactura))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent(MOTIVO_SOLO_FACTURAS_PROPIAS_VER)
                };
            }

            try
            {
                // CONTROL DE SEGURIDAD (25/11/26): LA REGLA de lo que no sale (empresa espejo, serie sin descarga como GB, o
                // el PDF de un pedido —proforma, presupuesto, nota— que va a la espejo: IVA de la cabecera NULL)
                try
                {
                    Comprobador.ComprobarDocumento(empresa, numeroFactura);
                }
                catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = new StringContent(ex.Message),
                        ReasonPhrase = "Documento no descargable"
                    };
                }

                FacturaLookup factura = new FacturaLookup { Empresa = empresa, Factura = numeroFactura };
                List<FacturaLookup> lista = new List<FacturaLookup>
                {
                    factura
                };
                List<Factura> facturas = gestor.LeerFacturas(lista);

                // TiendasNuevaVision#15: los clientes de la tienda online (token con claim "cliente")
                // no tienen ParametrosUsuario (desde NestoAPI#735 ya no hay RDLC: todo es QuestPDF)
                bool esClienteTienda = (User as System.Security.Claims.ClaimsPrincipal)?.HasClaim(c => c.Type == "cliente") == true;

                var result = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = gestor.FacturasEnPDF(facturas, papelConMembrete, User.Identity.Name, mostrarImagenes, esClienteTienda)
                };
                //result.Content.Headers.ContentDisposition =
                //    new ContentDispositionHeaderValue("attachment")
                //    {
                //        FileName = factura.Item2 + ".pdf"
                //    };
                result.Content.Headers.ContentType =
                    new MediaTypeHeaderValue("application/pdf");

                return result;
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex) when ((int)ex.StatusCode < 500)
            {
                // NestoAPI#573: pedir una factura que no existe es un aviso, no un fallo: sin ficha en ELMAH
                return new HttpResponseMessage(ex.StatusCode)
                {
                    Content = new StringContent(ex.Message),
                    ReasonPhrase = "Factura no encontrada"
                };
            }
            catch (Exception ex)
            {
                // NestoAPI#453: sin esto el fallo no dejaba rastro en ningún sitio. El PDF del
                // pedido 925368 llevaba dos días fallando ("No cuadran los vencimientos con el
                // total de la factura") y en ELMAH no había ni una línea, porque el error se
                // convertía en un BadRequest y ahí se acababa. Un error que no se registra
                // cuesta el doble: hay que reproducirlo para poder verlo.
                ElmahHelper.Log(new Exception(
                    $"[Facturas] No se ha podido generar el PDF de {numeroFactura} " +
                    $"(empresa {empresa}): {ex.Message}", ex));

                var errorResponse = new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(ex.Message),
                    ReasonPhrase = "Error al generar la factura"
                };
                return errorResponse;
            }
        }

        // Sin [Authorize] a propósito (NestoAPI#601): no tienen llamante en Nesto, NestoApp ni TNV ni job de Hangfire;
        // si se lanzan solas será desde fuera del repo (Task Scheduler de RDS2016) y sin token. Confirmarlo antes de
        // protegerlas (#402 / #190).
        [HttpGet]
        [Route("api/Facturas/EnviarFacturasDia")]
        // GET: api/Clientes/5
        [ResponseType(typeof(List<FacturaCorreo>))]
        public async Task<IHttpActionResult> EnviarFacturasDia()
        {
            GestorFacturas gestor = new GestorFacturas();
            
            IEnumerable<FacturaCorreo> respuesta = await gestor.EnviarFacturasPorCorreo(DateTime.Today);

            return Ok(respuesta.ToList());
        }

        // POST api/Facturas/EnviarFacturasDia/Reenviar?dia=2026-12-23&ensayo=true
        /// <summary>
        /// 28/12/26: el envío diario solo manda las facturas de hoy; si un día falla entero (el 23/12/26, por un correo
        /// con un salto de línea en la ficha del 14040), esto lo repite para ese día. Solo Dirección e Informática.
        /// Con ensayo (por defecto) no manda nada: dice qué facturas saldrían y a qué correos. NO sabe si el envío de
        /// ese día ya salió: repetir un día que salió bien manda las facturas dos veces.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Facturas/EnviarFacturasDia/Reenviar")]
        public async Task<IHttpActionResult> ReenviarFacturasDia(DateTime dia, bool ensayo = true)
        {
            if (User == null || !(User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Content(HttpStatusCode.Forbidden, "Solo Dirección e Informática pueden repetir el envío de las facturas de un día.");
            }
            string motivo = MotivoNoReenviarFacturasDia(dia, DateTime.Today);
            if (motivo != null)
            {
                return BadRequest(motivo);
            }
            if (!ensayo)
            {
                IEnumerable<FacturaCorreo> enviadas = await new GestorFacturas(servicio).EnviarFacturasPorCorreo(dia.Date);
                return Ok(new { Dia = dia.Date, Ensayo = false, Facturas = enviadas.ToList() });
            }
            List<FacturaCorreo> saldrian = servicio.LeerFacturasDia(dia.Date)
                .Where(f => !ReglaDocumentoNoDescargable.EsEmpresaEspejo(f.Empresa)).ToList();
            return Ok(new { Dia = dia.Date, Ensayo = true, Facturas = saldrian });
        }

        /// <summary>Solo un día ya pasado y de los últimos 15: null si se puede repetir, o el motivo (de usted).</summary>
        internal static string MotivoNoReenviarFacturasDia(DateTime dia, DateTime hoy)
        {
            if (dia.Date >= hoy.Date)
            {
                return "Solo se puede repetir el envío de un día ya pasado: las facturas de hoy salen con el envío de esta noche.";
            }
            return dia.Date < hoy.Date.AddDays(-15)
                ? "Solo se puede repetir el envío de los últimos 15 días."
                : null;
        }

        // POST api/Facturas/EnviarPorCorreo   { "Empresa": "1", "Facturas": ["NV2616199"], "Correos": ["cliente@correo.es"] }
        /// <summary>
        /// Nesto#259 (Manuel, 05/10/26): las facturas marcadas en la ficha comercial del cliente, en un solo correo, a
        /// los correos que escribe el usuario («;» o «,» para varios). Todas del mismo cliente y como mucho
        /// <see cref="GestorFacturas.MAXIMO_FACTURAS_POR_CORREO"/>. 400 con el motivo si lo pedido no vale; 502 si el
        /// servidor de correo no lo acepta (con el mensaje para el usuario).
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/Facturas/EnviarPorCorreo")]
        [ResponseType(typeof(ResultadoEnvioFacturasCorreoDTO))]
        public async Task<IHttpActionResult> EnviarPorCorreo([FromBody] EnvioFacturasCorreoDTO envio)
        {
            // TNV (07/10/26): el cliente de la tienda (token con claim "cliente") también se puede mandar sus facturas a
            // donde quiera (su gestoría), pero SOLO las suyas. Empleados, como hasta ahora. Vendedores de NestoApp (06/11/26),
            // solo las de sus clientes. Los demás, no.
            string clienteTienda = ClienteDelToken();
            bool vendedor = clienteTienda == null && !EsEmpleado() && EsVendedor();
            if (clienteTienda == null && !EsEmpleado() && !vendedor)
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SOLO_EMPLEADOS_CORREO);
            }
            if (envio == null)
            {
                return BadRequest("Faltan las facturas y el correo.");
            }
            // 25/11/26: nada de la empresa espejo sale por correo (las de una serie sin descarga, como hoy, las omite el gestor)
            if (ReglaDocumentoNoDescargable.EsEmpresaEspejo(envio.Empresa))
            {
                string primera = envio.Facturas?.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
                return Content(HttpStatusCode.Forbidden, ReglaDocumentoNoDescargable.Mensaje(primera));
            }
            if (clienteTienda != null)
            {
                IHttpActionResult rechazo = ComprobarEnvioDelCliente(clienteTienda, envio);
                if (rechazo != null)
                {
                    return rechazo;
                }
            }
            if (vendedor)
            {
                IHttpActionResult rechazo = ComprobarEnvioDelVendedor(envio);
                if (rechazo != null)
                {
                    return rechazo;
                }
            }
            try
            {
                ResultadoEnvioFacturasCorreoDTO resultado = await gestor.EnviarFacturasACorreo(envio.Empresa, envio.Facturas,
                    envio.Correos, User?.Identity?.Name).ConfigureAwait(false);
                return resultado.Enviado ? (IHttpActionResult)Ok(resultado) : Content(HttpStatusCode.BadGateway, resultado);
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex) when ((int)ex.StatusCode < 500)
            {
                return BadRequest(ex.Message);
            }
        }

        internal const string MOTIVO_SOLO_FACTURAS_PROPIAS = "Solo puedes enviar por correo tus propias facturas.";
        internal const string MOTIVO_SOLO_FACTURAS_PROPIAS_VER = "Solo puedes ver tus propias facturas.";
        internal const string MOTIVO_DEMASIADOS_ENVIOS = "Has enviado muchas facturas por correo en poco rato. Vuelve a intentarlo más tarde.";

        /// <summary>TNV: el número de cliente del token de la tienda (claim "cliente"), o null si no es un cliente.</summary>
        private string ClienteDelToken()
        {
            string cliente = (User?.Identity as System.Security.Claims.ClaimsIdentity)?.FindFirst("cliente")?.Value?.Trim();
            return string.IsNullOrEmpty(cliente) ? null : cliente;
        }

        /// <summary>
        /// TNV (07/10/26): un cliente solo manda facturas suyas. Si alguna no es suya (o no existe) → 403 con el mismo
        /// texto, sin decir cuál, para no desvelar qué facturas existen. Además, un tope de envíos por hora y cliente
        /// (<see cref="LimitadorEnviosFacturasCliente"/>). Null si se puede seguir. Lo demás (máximo de facturas,
        /// correos bien escritos, mismo cliente…) lo sigue validando <see cref="IGestorFacturas.EnviarFacturasACorreo"/>.
        /// </summary>
        private IHttpActionResult ComprobarEnvioDelCliente(string cliente, EnvioFacturasCorreoDTO envio)
        {
            List<string> numeros = (envio.Facturas ?? Enumerable.Empty<string>())
                .Select(f => f?.Trim())
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (numeros.Count > GestorFacturas.MAXIMO_FACTURAS_POR_CORREO)
            {
                // El gestor lo rechaza (400) antes de leer nada: no hace falta mirar de quién son
                return null;
            }
            foreach (string numero in numeros)
            {
                if (!FacturaEsDelCliente(cliente, envio.Empresa, numero))
                {
                    return Content(HttpStatusCode.Forbidden, MOTIVO_SOLO_FACTURAS_PROPIAS);
                }
            }
            if (numeros.Any() && !LimitadorEnviosFacturasCliente.Permitir(cliente))
            {
                return Content((HttpStatusCode)429, MOTIVO_DEMASIADOS_ENVIOS);
            }
            return null;
        }

        /// <summary>
        /// Vendedores de NestoApp (06/11/26): todas las facturas tienen que ser de clientes suyos; si alguna no lo es (o no
        /// existe), 403 sin mandar nada. Null si se puede seguir. Lo demás lo valida el gestor, como con TNV.
        /// </summary>
        private IHttpActionResult ComprobarEnvioDelVendedor(EnvioFacturasCorreoDTO envio)
        {
            List<string> numeros = (envio.Facturas ?? Enumerable.Empty<string>())
                .Select(f => f?.Trim())
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (numeros.Count > GestorFacturas.MAXIMO_FACTURAS_POR_CORREO)
            {
                // El gestor lo rechaza (400) antes de leer nada
                return null;
            }
            foreach (string numero in numeros)
            {
                if (!FacturaEsDeClienteDelVendedor(envio.Empresa, numero))
                {
                    return Content(HttpStatusCode.Forbidden, Infraestructure.Seguridad.ClientesDelVendedor.MOTIVO_SOLO_SUS_CLIENTES);
                }
            }
            return null;
        }

        /// <summary>
        /// TNV / NestoAPI#601: si la factura es de ese cliente (CabFacturaVta.Nº_Cliente). Inexistente = no es suya, para
        /// no desvelar qué facturas existen.
        /// </summary>
        private bool FacturaEsDelCliente(string cliente, string empresa, string numeroFactura)
        {
            if (string.IsNullOrWhiteSpace(numeroFactura))
            {
                return false;
            }
            string empresaFactura = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            CabFacturaVta cab = servicio.CargarCabFactura(empresaFactura, numeroFactura.Trim());
            return cab != null && string.Equals(cab.Nº_Cliente?.Trim(), cliente, StringComparison.OrdinalIgnoreCase);
        }

        // GET api/Facturas/CorreoFacturas?empresa=1&numeroFactura=NV2616199
        /// <summary>Nesto#259: el correo de facturas del cliente de esa factura, para proponerlo al mandarla. Vacío si no tiene.</summary>
        [HttpGet]
        [Authorize]
        [Route("api/Facturas/CorreoFacturas")]
        [ResponseType(typeof(CorreoFacturasDTO))]
        public IHttpActionResult GetCorreoFacturas(string empresa, string numeroFactura)
        {
            // Vendedores de NestoApp (06/11/26): solo el de facturas de sus clientes
            bool vendedor = !EsEmpleado() && ClienteDelToken() == null && EsVendedor();
            if (!EsEmpleado() && !vendedor)
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SOLO_EMPLEADOS_CORREO);
            }
            if (string.IsNullOrWhiteSpace(numeroFactura))
            {
                return BadRequest("Falta la factura.");
            }
            if (vendedor && !FacturaEsDeClienteDelVendedor(empresa, numeroFactura))
            {
                return Content(HttpStatusCode.Forbidden, Infraestructure.Seguridad.ClientesDelVendedor.MOTIVO_SOLO_SUS_CLIENTES);
            }
            string correo = servicio.LeerCorreoFacturas(string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(),
                numeroFactura.Trim());
            return Ok(new CorreoFacturasDTO { Correo = correo?.Trim() ?? string.Empty });
        }

        // Sin [Authorize] a propósito (NestoAPI#601): no tienen llamante en Nesto, NestoApp ni TNV ni job de Hangfire;
        // si se lanzan solas será desde fuera del repo (Task Scheduler de RDS2016) y sin token. Confirmarlo antes de
        // protegerlas (#402 / #190).
        [HttpGet]
        [Route("api/Facturas/EnviarFacturasTrimestre")]
        // GET: api/Clientes/5
        [ResponseType(typeof(List<FacturaCorreo>))]
        public async Task<IHttpActionResult> EnviarFacturasTrimestre()
        {
            GestorFacturas gestor = new GestorFacturas();
            DateTime hoy = DateTime.Today;
            int quarterNumber = (hoy.Month - 1) / 3 + 1;
            int anno = hoy.Year;
            if (quarterNumber != 1)
            {
                quarterNumber--;
            } else
            {
                quarterNumber = 4;
                anno--;
            }
            DateTime firstDayOfQuarter = new DateTime(anno, (quarterNumber - 1) * 3 + 1, 1);
            DateTime lastDayOfQuarter = firstDayOfQuarter.AddMonths(3).AddDays(-1);

            List<ClienteCorreoFactura> respuesta = gestor.EnviarFacturasTrimestrePorCorreo(firstDayOfQuarter, lastDayOfQuarter);

            return Ok(respuesta.ToList());
        }


        // NestoAPI#171: [Authorize] para que ELMAH registre el usuario del JWT en caso
        // de auto-fix de descuadre. Sin este atributo, UserSyncHandler no propaga el
        // principal a HttpContext.Current.User y los errores quedan anónimos.
        [Authorize]
        [HttpPost]
        [Route("api/Facturas/CrearFactura")]
        public async Task<IHttpActionResult> CrearFactura([FromBody] dynamic parametros)
        {
            string empresa = parametros.Empresa;
            int pedido = parametros.Pedido;
            string usuario = parametros.Usuario;
            // Capturado en el controller (donde el principal del JWT es de fiar) para
            // poder usarlo como identidad autenticada en los logs de ELMAH y evitar
            // que el `usuario` del cuerpo —que el cliente puede falsear— se use como
            // si fuera la identidad real.
            string usuarioAutenticado = User.Identity?.Name;
            if (empresa == null)
            {
                return BadRequest("No se ha especificado la empresa");
            }
            if (pedido == 0)
            {
                return BadRequest("No se ha especificado el pedido");
            }

            // Carlos 01/12/26 (Ley 3/2004): PlazoLegalAceptado (aditivo, opcional). Sin él (Nesto 1.10.70.0, NestoApp) se factura como
            // siempre y, si supera los 60 días desde la entrega, va al resumen del día a Administración «sin confirmación»; false = 409
            // PLAZO_LEGAL_SIN_ACEPTAR sin facturar; true = se factura y consta como aceptado.
            bool? plazoLegalAceptado = LeerBoolOpcional((object)parametros, "PlazoLegalAceptado");

            // Las excepciones se propagan automáticamente al GlobalExceptionFilter
            // que las formatea con información rica de contexto
            var resultado = plazoLegalAceptado.HasValue
                ? await gestor.CrearFactura(empresa, pedido, usuario, usuarioAutenticado,
                    OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, plazoLegalAceptado))
                : await gestor.CrearFactura(empresa, pedido, usuario, usuarioAutenticado);

            // NestoAPI#806: la factura en papel, con la misma regla que Facturar rutas (DatosImpresion) y, con el interruptor
            // Facturacion:ImprimirDocumentosEnServidor, impresa ya en la impresora de documentos del usuario. Nunca lanza.
            await DocumentoDetalle.Completar(resultado, UsuarioAuditoriaHelper.Resolver(User, usuario));
            return Ok(resultado);
        }

        // POST api/Facturas/FacturarLoServido   { "Empresa": "1", "Pedido": 931412, "Ensayo": true, "PlazoLegalAceptado": null }
        /// <summary>
        /// Carlos 01/12/26: factura lo que ya está en albarán de un pedido que no está completo (modo «Al completar el pedido» o plazos
        /// distintos de la ficha) y deja el resto en el pedido con su modo de facturación. Solo con el permiso PermitirFacturarLoServido
        /// (si no, 403). Ensayo = true no escribe nada: qué albaranes y líneas entran, qué se queda, forma y plazos de pago, vencimientos
        /// previstos y el plazo legal (60 días desde la entrega). Errores con el sobre de GlobalExceptionFilter: 400
        /// FACTURAR_LO_SERVIDO_NO_SE_PUEDE / FACTURACION_PO_NO_ENTERA (y los de «Crear factura»), 404 si no existe, 409
        /// PLAZO_LEGAL_SIN_ACEPTAR (con PlazoLegalAceptado = false y por encima de 60 días; el bloque en error.details.PlazoLegal).
        /// </summary>
        [Authorize]
        [HttpPost]
        [Route("api/Facturas/FacturarLoServido")]
        [ResponseType(typeof(FacturarLoServidoDTO))]
        public async Task<IHttpActionResult> FacturarLoServido([FromBody] FacturarLoServidoRequestDTO peticion)
        {
            string usuario = UsuarioAuditoriaHelper.Resolver(User, User?.Identity?.Name);
            if (!TienePermisoFacturarLoServido(usuario))
            {
                return Content(HttpStatusCode.Forbidden, Infraestructure.Facturas.FacturarLoServido.PermisoFacturarLoServido.MOTIVO_SIN_PERMISO);
            }
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa) || peticion.Pedido <= 0)
            {
                return BadRequest("Indique la empresa y el pedido.");
            }
            return Ok(await EjecutarFacturarLoServido(peticion, usuario));
        }

        /// <summary>Un booleano opcional del cuerpo dinámico (JObject): null si no viene, es null o no se entiende.</summary>
        internal static bool? LeerBoolOpcional(object parametros, string nombre)
        {
            if (!(parametros is Newtonsoft.Json.Linq.JObject cuerpo))
            {
                return null;
            }
            Newtonsoft.Json.Linq.JToken valor = cuerpo.GetValue(nombre, StringComparison.OrdinalIgnoreCase);
            if (valor == null || valor.Type == Newtonsoft.Json.Linq.JTokenType.Null)
            {
                return null;
            }
            if (valor.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
            {
                return (bool)valor;
            }
            return bool.TryParse(valor.ToString(), out bool leido) ? leido : (bool?)null;
        }

        /// <summary>Carlos 01/12/26: el permiso de «Facturar lo servido» (usuario → si lo tiene). Sustituible en los tests.</summary>
        internal Func<string, bool> TienePermisoFacturarLoServido { get; set; } =
            usuario => Infraestructure.Facturas.FacturarLoServido.PermisoFacturarLoServido.Tiene(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);

        /// <summary>Carlos 01/12/26: «Facturar lo servido» con su propio contexto (el mismo para el servicio y CrearFactura, como el fin de mes). Sustituible en los tests.</summary>
        internal Func<FacturarLoServidoRequestDTO, string, Task<FacturarLoServidoDTO>> EjecutarFacturarLoServido { get; set; } = async (peticion, usuario) =>
        {
            using (var db = new NVEntities())
            {
                var servicioLoServido = new Infraestructure.Facturas.FacturarLoServido.ServicioFacturarLoServido(db, new ServicioFacturas(db));
                return await servicioLoServido.Ejecutar(peticion, usuario);
            }
        };

        /// <summary>NestoAPI#806: el documento en papel de «Crear factura» (sustituible en los tests).</summary>
        internal DocumentoFacturaDetalle DocumentoDetalle
        {
            get => documentoDetalle ?? (documentoDetalle = new DocumentoFacturaDetalle(gestor));
            set => documentoDetalle = value;
        }
        private DocumentoFacturaDetalle documentoDetalle;
    }
}