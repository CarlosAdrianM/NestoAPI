using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Domiciliaciones;
using NestoAPI.Models;
using NestoAPI.Models.Domiciliaciones;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class ExtractosClienteController : ApiController
    {
        private readonly NVEntities db;
        private readonly IServicioCorreoElectronico _servicioCorreo;

        // Carlos 25/01/16: lo pongo para desactivar el Lazy Loading
        public ExtractosClienteController(IServicioCorreoElectronico servicioCorreo)
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            _servicioCorreo = servicioCorreo;
        }

        // Internal para tests (InternalsVisibleTo("NestoAPI.Tests")). El caller decide
        // si hay que desactivar LazyLoading: en tests con NVEntities mockeado no tiene
        // sentido tocar Configuration (FakeItEasy no lo puede construir).
        internal ExtractosClienteController(IServicioCorreoElectronico servicioCorreo, NVEntities db,
            Infraestructure.ExtractosCliente.IServicioLiquidarEfectos servicioLiquidar = null)
        {
            this.db = db;
            _servicioCorreo = servicioCorreo;
            _servicioLiquidar = servicioLiquidar;
        }

        private Infraestructure.ExtractosCliente.IServicioLiquidarEfectos _servicioLiquidar;

        // NestoAPI#333 (v1 de Nesto#419, prerrequisito de #332): liquidar dos movimientos del
        // extracto. Validaciones del SP adelantadas en C# (varios raiserror van con severidad 1
        // = silenciosos desde EF); liquidación parcial nativa (el mayor absorbe, el menor a 0);
        // usuario de auditoría del JWT server-side.
        // Carlos 17/12/26: cerrado a los clientes de la tienda (un token con claim «cliente» pasaba el [Authorize]), como Desliquidar. Los
        // empleados, igual que antes.
        [Authorize]
        [Infraestructure.Seguridad.CerradoAClientesTienda]
        [HttpPost]
        [Route("api/ExtractosCliente/Liquidar")]
        [ResponseType(typeof(Infraestructure.ExtractosCliente.ResultadoLiquidacionEfectos))]
        public async Task<IHttpActionResult> Liquidar([FromBody] LiquidarEfectosRequest peticion)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa)
                || peticion.Origen == 0 || peticion.Destino == 0)
            {
                return BadRequest("Hay que indicar empresa, origen y destino.");
            }

            string usuario = Infraestructure.UsuarioAuditoriaHelper.Resolver(User, null);
            var servicio = _servicioLiquidar
                ?? new Infraestructure.ExtractosCliente.ServicioLiquidarEfectos(db);
            Infraestructure.ExtractosCliente.ResultadoLiquidacionEfectos resultado =
                await servicio.Liquidar(peticion.Empresa, peticion.Origen, peticion.Destino, usuario);

            if (!resultado.Exito)
            {
                return BadRequest(string.Join(" ", resultado.Errores));
            }
            return Ok(resultado);
        }

        /// <summary>Sugerencia 1714 (solo tests): sustituye las lecturas y la escritura de «Desliquidar». Null = SQL con este contexto.</summary>
        internal Infraestructure.ExtractosCliente.IRepositorioDesliquidar RepositorioDesliquidar { get; set; }

        /// <summary>
        /// Sugerencia 1714 (Laura; Carlos 17/12/26): «Desliquidar» del Extracto de Cliente: deshace UNA liquidación entre dos movimientos con
        /// prdDesliquidar. Ensayo por defecto: la lista de liquidaciones del movimiento con lo que se desharía, cómo quedarían los pendientes, el
        /// asiento que se borraría y, si no se puede, por qué. De verdad: todo o nada, con rastro en Modificaciones. Los mismos permisos que
        /// Liquidar (cualquier empleado) y cerrado a los clientes de la tienda. 404 si no existe el movimiento; 409 con el motivo de usted.
        /// </summary>
        [Authorize]
        [Infraestructure.Seguridad.CerradoAClientesTienda]
        [HttpPost]
        [Route("api/ExtractosCliente/Desliquidar")]
        [ResponseType(typeof(Infraestructure.ExtractosCliente.ResultadoDesliquidarDTO))]
        public async Task<IHttpActionResult> Desliquidar([FromBody] Infraestructure.ExtractosCliente.DesliquidarRequest peticion)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa) || peticion.Movimiento <= 0)
            {
                return BadRequest("Indique la empresa y el movimiento.");
            }
            if (peticion.Con.HasValue && (peticion.Con.Value <= 0 || peticion.Con.Value == peticion.Movimiento))
            {
                return BadRequest("El otro movimiento de la liquidación no es válido.");
            }
            string usuario = Infraestructure.UsuarioAuditoriaHelper.Resolver(User, null);
            var servicio = new Infraestructure.ExtractosCliente.ServicioDesliquidarEfectos(
                RepositorioDesliquidar ?? new Infraestructure.ExtractosCliente.RepositorioDesliquidarSql(db));
            try
            {
                return Ok(await servicio.Desliquidar(peticion, usuario).ConfigureAwait(true));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return Content(ex.StatusCode, new ErrorDesliquidar { Message = ex.Message, Codigo = ex.Context?.ErrorCode });
            }
            catch (Exception ex) when (ex is Infraestructure.PostcondicionIncumplidaException || ex is Infraestructure.TransaccionPerdidaException)
            {
                // Ya en ELMAH por el núcleo («[Todo o nada] …»); su texto ya dice que no se ha guardado nada.
                return Content(HttpStatusCode.InternalServerError, new ErrorDesliquidar { Message = "No se ha desliquidado. " + ex.Message });
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{Infraestructure.ExtractosCliente.ServicioDesliquidarEfectos.PREFIJO} Movimiento {peticion.Movimiento} " +
                    $"(empresa {peticion.Empresa?.Trim()}): {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError, new ErrorDesliquidar
                {
                    Message = "No se ha podido desliquidar: no se ha cambiado nada (todo o nada). El detalle está en ELMAH."
                });
            }
        }

        /// <summary>El error de Desliquidar: «Message» como los de Web API (lo lee Nesto) y el código.</summary>
        public class ErrorDesliquidar
        {
            public string Message { get; set; }
            public string Codigo { get; set; }
        }

        public class LiquidarEfectosRequest
        {
            public string Empresa { get; set; }
            public int Origen { get; set; }
            public int Destino { get; set; }
        }

        /// <summary>Novedad 1659 (solo tests): sustituye las lecturas y la escritura de los céntimos. Null = SQL con este contexto.</summary>
        internal Infraestructure.ExtractosCliente.IRepositorioRegularizacionCentimos RepositorioCentimos { get; set; }

        internal const string MOTIVO_SIN_PERMISO_REGULARIZAR_CENTIMOS =
            "Solo Administración, Dirección o Informática pueden regularizar los céntimos del extracto del cliente.";

        /// <summary>
        /// Novedad 1659 (Carlos 11/12/26): regulariza como redondeo cada apunte pendiente de ±0,01 € del cliente (65900004 si le faltaba un
        /// céntimo por pagar, 75900004 si lo tenía a su favor), todo en UN asiento del diario _CobrosTPV, todo o nada, con rastro en
        /// Modificaciones. Ensayo por defecto. Idempotente: lo ya regularizado no tiene pendiente. Apuntes de más de 0,01 € no se tocan.
        /// Solo Administración, Dirección e Informática.
        /// </summary>
        [Authorize]
        [HttpPost]
        [Route("api/ExtractosCliente/RegularizarCentimos")]
        [ResponseType(typeof(Infraestructure.ExtractosCliente.ResultadoRegularizarCentimosDTO))]
        public async Task<IHttpActionResult> RegularizarCentimos([FromBody] Infraestructure.ExtractosCliente.RegularizarCentimosRequest peticion)
        {
            if (!PuedeModificarEfecto(User))
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SIN_PERMISO_REGULARIZAR_CENTIMOS);
            }
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa) || string.IsNullOrWhiteSpace(peticion.Cliente))
            {
                return BadRequest("Indique la empresa y el cliente.");
            }
            string usuario = Infraestructure.UsuarioAuditoriaHelper.Resolver(User, null);
            var servicio = new Infraestructure.ExtractosCliente.ServicioRegularizacionCentimos(
                RepositorioCentimos ?? new Infraestructure.ExtractosCliente.RepositorioRegularizacionCentimosSql(db));
            try
            {
                return Ok(await servicio.RegularizarCentimos(peticion.Empresa, peticion.Cliente, peticion.Ensayo, usuario).ConfigureAwait(true));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                return Content(HttpStatusCode.Conflict, ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{Infraestructure.ExtractosCliente.ServicioRegularizacionCentimos.PREFIJO} Cliente {peticion.Cliente?.Trim()} " +
                    $"(empresa {peticion.Empresa?.Trim()}): {ex.Message}", ex));
                return Content(HttpStatusCode.InternalServerError,
                    "No se han podido regularizar los céntimos: no se ha cambiado nada (todo o nada). El detalle está en ELMAH.");
            }
        }


        /// <summary>
        /// Nesto#340 (1C.8, slice 2): deuda vencida del cliente (suma de ImportePdte con
        /// vencimiento pasado, empresas 1 y 3) para la ficha de cliente de Nesto. Replica la
        /// consulta EF que hacía ClientesViewModel sobre ExtractoCliente.
        /// </summary>
        // Auditoría de seguridad (26/11/26): [Authorize]; su único llamante (Nesto, ficha de cliente) va por ClienteApiFactory con token.
        [HttpGet]
        [Authorize]
        [Route("api/ExtractosCliente/DeudaVencida")]
        [ResponseType(typeof(decimal))]
        public IHttpActionResult GetDeudaVencida(string cliente, string contacto)
        {
            DateTime ahora = DateTime.Now;
            List<ExtractoCliente> vencidos = db.ExtractosCliente
                .Where(e => Infraestructure.ExtractosCliente.EmpresasDeLaDeuda.Todas.Contains(e.Empresa)
                    && e.Número == cliente && e.Contacto == contacto
                    && e.FechaVto < ahora && e.ImportePdte != 0)
                .ToList();
            // Pedido 934358 (Carlos 30/12/26): el recibo que la remesa retiene por la entrega no es deuda vencida
            return Ok(RecibosRetenidos.SinRetenidos(vencidos).Sum(e => e.ImportePdte));
        }

        /// <summary>Pedido 934358: qué recibos vencidos no cuentan porque la remesa los retiene por la entrega. Sustituible en los tests.</summary>
        internal Infraestructure.ExtractosCliente.RecibosRetenidosPorEntrega RecibosRetenidos
        {
            get => recibosRetenidos ?? (recibosRetenidos = new Infraestructure.ExtractosCliente.RecibosRetenidosPorEntrega(db));
            set => recibosRetenidos = value;
        }
        private Infraestructure.ExtractosCliente.RecibosRetenidosPorEntrega recibosRetenidos;

        /// <summary>
        /// Pedido 934358 (Carlos 30/12/26): el recibo vencido que la remesa retiene por la entrega sigue en la lista de lo pendiente y lo dice
        /// en «retenidoPorEntrega», para que nadie lo cuente como vencido. Aditivo.
        /// </summary>
        private void MarcarRetenidosPorEntrega(List<ExtractoClienteDTO> extracto)
        {
            DateTime hoy = Hoy();
            foreach (KeyValuePair<ExtractoClienteDTO, string> retenido in RecibosRetenidos.Retenidos(extracto.Where(e => e.vencimiento < hoy),
                e => new Infraestructure.ExtractosCliente.EfectoVencido
                {
                    Empresa = e.empresa,
                    Cliente = e.cliente,
                    Documento = e.documento,
                    FormaPago = e.formaPago,
                    TipoApunte = e.tipo,
                    ImportePendiente = e.importePendiente,
                    Vencimiento = e.vencimiento
                }))
            {
                retenido.Key.retenidoPorEntrega = retenido.Value;
            }
        }

        // GET api/ExtractosCliente/SaldoAFavor?cliente=15191
        /// <summary>
        /// Nesto#505 (sugerencia de Paloma, 30/09/26): lo que el cliente tiene a su favor (apuntes con
        /// importe pendiente negativo, empresas 1 y 3, todos sus contactos), para avisar a quien va a
        /// mandarle un cobro. Solo informa: el porqué de cada apunte lo mira el usuario en el extracto
        /// y decide si lo descuenta. Los apuntes retenidos o en deuda vencida no cuentan.
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/ExtractosCliente/SaldoAFavor")]
        [ResponseType(typeof(SaldoAFavorClienteDTO))]
        public IHttpActionResult GetSaldoAFavor(string cliente)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Falta el cliente.");
            }
            List<MovimientoAFavorDTO> movimientos = db.ExtractosCliente
                .Where(e => Infraestructure.ExtractosCliente.EmpresasDeLaDeuda.Todas.Contains(e.Empresa)
                    && e.Número == cliente && e.ImportePdte < 0
                    && (e.Estado == null || (e.Estado != Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA
                        && e.Estado != Constantes.ExtractosCliente.Estados.RETENIDO)))
                .OrderBy(e => e.Fecha).ThenBy(e => e.Nº_Orden)
                .Select(e => new MovimientoAFavorDTO
                {
                    Id = e.Nº_Orden,
                    Empresa = e.Empresa.Trim(),
                    Contacto = e.Contacto.Trim(),
                    Fecha = e.Fecha,
                    Documento = e.Nº_Documento.Trim(),
                    Concepto = e.Concepto.Trim(),
                    FormaPago = e.FormaPago.Trim(),
                    Importe = -e.ImportePdte
                })
                .ToList();
            decimal pendienteDePago = movimientos.Count == 0 ? 0 : db.ExtractosCliente
                .Where(e => Infraestructure.ExtractosCliente.EmpresasDeLaDeuda.Todas.Contains(e.Empresa)
                    && e.Número == cliente && e.ImportePdte > 0)
                .Select(e => (decimal?)e.ImportePdte)
                .DefaultIfEmpty(0)
                .Sum() ?? 0;
            return Ok(new SaldoAFavorClienteDTO
            {
                Total = movimientos.Sum(m => m.Importe),
                PendienteDePago = pendienteDePago,
                Movimientos = movimientos
            });
        }

        /// <summary>
        /// Carlos 27/11/26 (NestoAPI#876): las fichas equivalentes del cliente (duplicadas o de un cambio de forma fiscal), para
        /// <c>incluirEquivalentes</c>. SOLO EN LECTURA: nada que escriba ni calcule deuda o riesgo las mira. Sustituible en los tests.
        /// </summary>
        internal IClientesEquivalentes ClientesEquivalentes
        {
            get => clientesEquivalentes ?? (clientesEquivalentes = new ClientesEquivalentes());
            set => clientesEquivalentes = value;
        }
        private IClientesEquivalentes clientesEquivalentes;

        /// <summary>Los movimientos del cliente o, con <paramref name="incluirEquivalentes"/>, de todas sus fichas equivalentes (cada uno con su <c>cliente</c>).</summary>
        private IQueryable<ExtractoCliente> DelCliente(string empresa, string cliente, bool incluirEquivalentes)
        {
            if (!incluirEquivalentes)
            {
                return db.ExtractosCliente.Where(e => e.Número == cliente);
            }
            List<string> clientes = ConsultaConEquivalentes.Clientes(ClientesEquivalentes, empresa, cliente, true).ToList();
            return db.ExtractosCliente.Where(e => clientes.Contains(e.Número));
        }

        /// <summary>
        /// Pago de un efecto liquidado, A5 (Carlos 11/12/26): «reservadoA» en los cobros reservados vivos a un efecto (una consulta para los
        /// clientes del extracto; sin la tabla o si falla, nada). Aditivo.
        /// </summary>
        internal Func<IEnumerable<string>, List<CobroReservadoSaldo>> LeerCobrosReservados { get; set; }

        private void MarcarCobrosReservados(List<ExtractoClienteDTO> extracto)
        {
            List<ExtractoClienteDTO> negativos = extracto.Where(e => e.importePendiente < 0).ToList();
            if (!negativos.Any())
            {
                return;
            }
            IEnumerable<string> clientes = negativos.Select(e => e.cliente).Distinct();
            List<CobroReservadoSaldo> reservados = LeerCobrosReservados != null
                ? LeerCobrosReservados(clientes)
                : Infraestructure.Cobros.EfectosLiquidados.LectorCobrosReservadosSaldo.Leer(db, clientes);
            foreach (ExtractoClienteDTO e in negativos)
            {
                e.reservadoA = reservados.FirstOrDefault(r => r.EsEste(e))?.Referencia;
            }
        }

        // GET: api/ExtractosCliente
        // Carlos 27/11/26 (NestoAPI#876): incluirEquivalentes opcional, false por defecto (Nesto, NestoApp y TNV no cambian): con true,
        // también lo pendiente de sus fichas equivalentes; cada movimiento dice de qué ficha es en «cliente».
        // Sugerencia 1714 (17/12/26): incluirLiquidados opcional, false por defecto (la respuesta de siempre): con true, además los
        // movimientos ya liquidados (pendiente 0) desde liquidadosDesde (por defecto, 3 meses), los más recientes y como mucho 500
        // (ReglaExtractoLiquidados), detrás de los pendientes. Solo para empleados: un token de cliente de la tienda (o sin token) ve lo
        // de siempre aunque lo pida.
        // 17/12/26 (decisión de Carlos: registrar y luego cerrar): sin [Authorize] todavía; [RastroSinToken] apunta en ELMAH quién lo llama
        // sin token y el cliente de la tienda que pide el extracto de otro cliente. La respuesta no cambia.
        [Infraestructure.RastroSinToken]
        public IQueryable<ExtractoClienteDTO> GetExtractosCliente(string cliente, bool incluirEquivalentes = false, bool incluirLiquidados = false,
            DateTime? liquidadosDesde = null)
        {
            // Carlos 11/12/26: la cartera pendiente es la de las empresas 1 y 3 (EmpresasDeLaDeuda): lo que quede en otras (la 4) no sale.
            string[] empresasDeuda = Infraestructure.ExtractosCliente.EmpresasDeLaDeuda.Todas;
            IQueryable<ExtractoCliente> delCliente = DelCliente(Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente, incluirEquivalentes);
            List<ExtractoClienteDTO> extracto = ProyectarCartera(delCliente
                .Where(e => e.ImportePdte != 0 && e.Estado != Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA && empresasDeuda.Contains(e.Empresa)))
                .ToList();
            if (incluirLiquidados && PuedeVerLiquidados(User))
            {
                DateTime desde = Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.Desde(liquidadosDesde, Hoy());
                extracto.AddRange(ProyectarCartera(delCliente
                    .Where(e => e.ImportePdte == 0 && e.Fecha >= desde && e.Estado != Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA
                        && empresasDeuda.Contains(e.Empresa))
                    .OrderByDescending(e => e.Fecha).ThenByDescending(e => e.Nº_Orden)
                    .Take(Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.TOPE))
                    .ToList());
            }
            MarcarCobrosReservados(extracto);
            MarcarRetenidosPorEntrega(extracto);
            return extracto.AsQueryable();
        }

        /// <summary>Sugerencia 1714: hoy (para la fecha por defecto de los liquidados). Sustituible en los tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>Sugerencia 1714: los liquidados, solo para un empleado identificado (ni sin token ni con el de un cliente de la tienda).</summary>
        internal static bool PuedeVerLiquidados(System.Security.Principal.IPrincipal usuario)
            => usuario?.Identity?.IsAuthenticated == true && !Infraestructure.Seguridad.ValidadorAccesoCliente.EsClienteTienda(usuario);

        /// <summary>La proyección de la cartera (la de siempre de GET api/ExtractosCliente?cliente=), para los pendientes y los liquidados.</summary>
        private IQueryable<ExtractoClienteDTO> ProyectarCartera(IQueryable<ExtractoCliente> movimientos)
        {
            return movimientos
                .Select(extractoEncontrado => new ExtractoClienteDTO
                {
                    id = extractoEncontrado.Nº_Orden,
                    empresa = extractoEncontrado.Empresa.Trim(),
                    asiento = extractoEncontrado.Asiento,
                    cliente = extractoEncontrado.Número.Trim(),
                    contacto = extractoEncontrado.Contacto.Trim(),
                    fecha = extractoEncontrado.Fecha,
                    tipo = extractoEncontrado.TipoApunte.Trim(),
                    documento = extractoEncontrado.Nº_Documento.Trim(),
                    efecto = extractoEncontrado.Efecto.Trim(),
                    concepto = extractoEncontrado.Concepto.Trim(),
                    importe = extractoEncontrado.Importe,
                    importePendiente = extractoEncontrado.ImportePdte,
                    vendedor = extractoEncontrado.Vendedor.Trim(),
                    vencimiento = extractoEncontrado.FechaVto ?? extractoEncontrado.Fecha,
                    ccc = extractoEncontrado.CCC.Trim(),
                    ruta = extractoEncontrado.Ruta.Trim(),
                    estado = extractoEncontrado.Estado.Trim(),
                    formaPago = extractoEncontrado.FormaPago.Trim(),
                    delegacion = extractoEncontrado.Delegación.Trim(),
                    formaVenta = extractoEncontrado.FormaVenta.Trim(),
                    usuario = extractoEncontrado.Usuario.Trim(),
                    // NestoAPI#492: una subconsulta correlacionada, sin N+1.
                    tieneFactura = db.CabsFacturasVtas.Any(f => f.Empresa == extractoEncontrado.Empresa && f.Número == extractoEncontrado.Nº_Documento)
                });
        }

        // GET: api/ExtractosCliente
        // Issue NestoAPI#168 (TiendasNuevaVision#29): filtrarPorEmpresa opcional, default false
        // para no romper llamadas existentes (Nesto, NestoApp). TiendasNuevaVision lo envía a
        // true para ver solo movimientos de la empresa 1.
        // Carlos 27/11/26 (NestoAPI#876): incluirEquivalentes opcional, false por defecto: con true, también los movimientos de sus fichas
        // equivalentes (cada uno con su «cliente»).
        // 17/12/26 (decisión de Carlos: registrar y luego cerrar): sin [Authorize] todavía; [RastroSinToken] apunta en ELMAH quién lo llama
        // sin token y el cliente de la tienda que pide el extracto de otro cliente. La respuesta no cambia.
        [Infraestructure.RastroSinToken]
        public IQueryable<ExtractoClienteDTO> GetExtractosCliente(string empresa, string cliente, string tipoApunte, DateTime fechaDesde, DateTime fechaHasta, bool filtrarPorEmpresa = false,
            bool incluirEquivalentes = false)
        {
            IQueryable<ExtractoCliente> baseQuery = DelCliente(empresa, cliente, incluirEquivalentes)
                .Where(e => e.TipoApunte == tipoApunte && e.Fecha >= fechaDesde && e.Fecha <= fechaHasta);
            if (filtrarPorEmpresa)
            {
                baseQuery = baseQuery.Where(e => e.Empresa == empresa);
            }
            IQueryable<ExtractoClienteDTO> extracto = baseQuery.OrderBy(e => e.Fecha)
                .Select(extractoEncontrado => new ExtractoClienteDTO
                {
                    id = extractoEncontrado.Nº_Orden,
                    empresa = extractoEncontrado.Empresa.Trim(),
                    asiento = extractoEncontrado.Asiento,
                    cliente = extractoEncontrado.Número.Trim(),
                    contacto = extractoEncontrado.Contacto.Trim(),
                    fecha = extractoEncontrado.Fecha,
                    tipo = extractoEncontrado.TipoApunte.Trim(),
                    documento = extractoEncontrado.Nº_Documento.Trim(),
                    efecto = extractoEncontrado.Efecto.Trim(),
                    concepto = extractoEncontrado.Concepto.Trim(),
                    importe = extractoEncontrado.Importe,
                    importePendiente = extractoEncontrado.ImportePdte,
                    vendedor = extractoEncontrado.Vendedor.Trim(),
                    vencimiento = extractoEncontrado.FechaVto,
                    ccc = extractoEncontrado.CCC.Trim(),
                    ruta = extractoEncontrado.Ruta.Trim(),
                    estado = extractoEncontrado.Estado.Trim(),
                    formaPago = extractoEncontrado.FormaPago.Trim(),
                    // NestoAPI#492: una subconsulta correlacionada, sin N+1.
                    tieneFactura = db.CabsFacturasVtas.Any(f => f.Empresa == extractoEncontrado.Empresa && f.Número == extractoEncontrado.Nº_Documento)
                });
            return extracto;
        }

        internal const string MODELO_347 = "Modelo 347";

        /// <summary>
        /// Carlos 25/11/26: «No entra en el 347 nada de la empresa 3». Pedirlo de la empresa espejo da el 403 de LA REGLA de los
        /// documentos que no salen (<see cref="Infraestructure.Facturas.ReglaDocumentoNoDescargable"/>), sin leer nada; como GET
        /// api/Facturas: texto plano en el PDF y el mensaje en el JSON.
        /// </summary>
        internal static bool NoSaleModelo347(string empresa) => Infraestructure.Facturas.ReglaDocumentoNoDescargable.EsEmpresaEspejo(empresa);

        internal static string MensajeModelo347NoSale => Infraestructure.Facturas.ReglaDocumentoNoDescargable.Mensaje(MODELO_347);

        /// <summary>
        /// Los movimientos que suman en el 347 (los mismos de siempre, en los dos endpoints): SOLO los de la empresa pedida (nunca se
        /// mezclan empresas: con la 1 no entra nada de la 3), facturas (TipoApunte 1) del ejercicio y sin la deuda vencida.
        /// </summary>
        internal static IQueryable<ExtractoCliente> MovimientosModelo347(IQueryable<ExtractoCliente> extractos, string empresa, string cliente,
            DateTime fechaDesde, DateTime fechaHasta)
            => extractos.Where(e => e.Empresa == empresa && e.Número == cliente && e.TipoApunte == "1" && e.Fecha >= fechaDesde
                && e.Fecha < fechaHasta && e.Estado != Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA);

        // GET: api/ExtractosCliente
        [Authorize]
        [ResponseType(typeof(Mod347DTO))]
        public async Task<IHttpActionResult> GetModelo347(string empresa, string cliente, string NIF)
        {
            if (NoSaleModelo347(empresa))
            {
                return Content(HttpStatusCode.Forbidden, MensajeModelo347NoSale);
            }
            Mod347DTO modelo = new Mod347DTO();

            // NestoAPI#500: BuscarPrincipalAsync tolera que haya más de una ficha principal.
            Cliente clienteComprobacion = await db.Clientes.BuscarPrincipalAsync(empresa, cliente);
            if (clienteComprobacion.CIF_NIF != null && clienteComprobacion.CIF_NIF.Trim() != NIF.Trim())
            {
                throw new Exception("El NIF no es correcto");
            }

            modelo.nombre = clienteComprobacion.Nombre != null ? clienteComprobacion.Nombre.Trim() : "";
            // NestoAPI#874 (bloque 4a): la fiscal con la Dirección 2 si cabe entera
            modelo.direccion = Infraestructure.Clientes.DireccionCompletaCliente.ParaFiscal(clienteComprobacion.Dirección,
                Infraestructure.Clientes.Direccion2ClienteSql.Leer(db, empresa, clienteComprobacion.Nº_Cliente, clienteComprobacion.Contacto)) ?? "";
            modelo.codigoPostal = clienteComprobacion.CodPostal != null ? clienteComprobacion.CodPostal.Trim() : "";

            DateTime hoy = System.DateTime.Today;
            DateTime fechaDesde = new DateTime(hoy.AddYears(-1).Year, 1, 1);
            DateTime fechaHasta = new DateTime(hoy.Year, 1, 1);

            List<ExtractoClienteDTO> extracto = await MovimientosModelo347(db.ExtractosCliente, empresa, cliente, fechaDesde, fechaHasta)
                .Select(extractoEncontrado => new ExtractoClienteDTO
                {
                    id = extractoEncontrado.Nº_Orden,
                    empresa = extractoEncontrado.Empresa,
                    asiento = extractoEncontrado.Asiento,
                    cliente = extractoEncontrado.Número,
                    contacto = extractoEncontrado.Contacto,
                    fecha = extractoEncontrado.Fecha,
                    tipo = extractoEncontrado.TipoApunte,
                    documento = extractoEncontrado.Nº_Documento,
                    efecto = extractoEncontrado.Efecto,
                    concepto = extractoEncontrado.Concepto,
                    importe = extractoEncontrado.Importe,
                    importePendiente = extractoEncontrado.ImportePdte,
                    vendedor = extractoEncontrado.Vendedor,
                    vencimiento = extractoEncontrado.FechaVto,
                    ccc = extractoEncontrado.CCC,
                    ruta = extractoEncontrado.Ruta,
                    estado = extractoEncontrado.Estado
                })
                .OrderBy(e => e.fecha)
                .ToListAsync();


            modelo.trimestre = new decimal[4];
            for (int i = 0; i <= 3; i++)
            {
                modelo.trimestre[i] = extracto.Where(e => (e.fecha.Month + 2) / 3 == i + 1).Sum(e => e.importe);
            }


            modelo.MovimientosMayor = extracto;

            return Ok(modelo);
        }

        /// <summary>
        /// Descarga el certificado del Modelo 347 en formato PDF.
        /// Issue #69: Endpoint para que los clientes no tengan que generar el PDF cada uno.
        /// </summary>
        /// <param name="empresa">Código de empresa</param>
        /// <param name="cliente">Código de cliente</param>
        /// <param name="anno">Año del ejercicio (opcional, por defecto año anterior)</param>
        /// <returns>PDF del certificado del Modelo 347</returns>
        [HttpGet]
        [Authorize]
        [Route("api/ExtractosCliente/Modelo347Pdf")]
        public async Task<HttpResponseMessage> GetModelo347Pdf(string empresa, string cliente, int? anno = null)
        {
            if (NoSaleModelo347(empresa))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent(MensajeModelo347NoSale),
                    ReasonPhrase = "Documento no descargable"
                };
            }
            int ejercicio = anno ?? DateTime.Today.AddYears(-1).Year;
            DateTime fechaDesde = new DateTime(ejercicio, 1, 1);
            DateTime fechaHasta = new DateTime(ejercicio + 1, 1, 1);

            // Cargar datos del cliente
            // NestoAPI#500: BuscarPrincipalAsync tolera que haya más de una ficha principal.
            Cliente clienteDb = await db.Clientes.BuscarPrincipalAsync(empresa, cliente);
            if (clienteDb == null)
            {
                return Request.CreateErrorResponse(HttpStatusCode.NotFound, "Cliente no encontrado");
            }

            // Cargar datos del extracto
            List<ExtractoClienteDTO> extracto = await MovimientosModelo347(db.ExtractosCliente, empresa, cliente, fechaDesde, fechaHasta)
                .Select(extractoEncontrado => new ExtractoClienteDTO
                {
                    id = extractoEncontrado.Nº_Orden,
                    fecha = extractoEncontrado.Fecha,
                    importe = extractoEncontrado.Importe
                })
                .OrderBy(e => e.fecha)
                .ToListAsync();

            // Crear DTO con datos del modelo 347
            Mod347DTO modelo = new Mod347DTO
            {
                nombre = clienteDb.Nombre?.Trim() ?? "",
                cifNif = clienteDb.CIF_NIF?.Trim() ?? "",
                direccion = Infraestructure.Clientes.DireccionCompletaCliente.ParaFiscal(clienteDb.Dirección, // NestoAPI#874 (bloque 4a)
                    Infraestructure.Clientes.Direccion2ClienteSql.Leer(db, clienteDb.Empresa, clienteDb.Nº_Cliente, clienteDb.Contacto)) ?? "",
                codigoPostal = clienteDb.CodPostal?.Trim() ?? "",
                trimestre = new decimal[4]
            };

            for (int i = 0; i <= 3; i++)
            {
                modelo.trimestre[i] = extracto.Where(e => (e.fecha.Month + 2) / 3 == i + 1).Sum(e => e.importe);
            }

            // Cargar datos de la empresa declarante
            Empresa empresaDeclarante = await db.Empresas.SingleOrDefaultAsync(e => e.Número == empresa);
            if (empresaDeclarante == null)
            {
                return Request.CreateErrorResponse(HttpStatusCode.NotFound, "Empresa no encontrada");
            }

            // Generar PDF
            GeneradorPdfModelo347 generador = new GeneradorPdfModelo347();
            byte[] pdfBytes = generador.Generar(modelo, empresaDeclarante, ejercicio);

            // Devolver PDF
            HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pdfBytes)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = $"Modelo347_{cliente}_{ejercicio}.pdf"
            };

            return response;
        }

        // GET: api/ExtractosCliente/5
        // 17/12/26 (decisión de Carlos: registrar y luego cerrar): sin [Authorize] todavía; [RastroSinToken] apunta en ELMAH quién lo llama
        // sin token y el cliente de la tienda que pide el extracto de otro cliente. La respuesta no cambia.
        [Infraestructure.RastroSinToken]
        [ResponseType(typeof(ExtractoCliente))]
        public async Task<IHttpActionResult> GetExtractoCliente(int id)
        {
            ExtractoCliente extractoCliente = await db.ExtractosCliente.FindAsync(id);
            Infraestructure.RastroLlamadasSinToken.ApuntarSiOtroCliente(Request, User, Infraestructure.RastroSinTokenAttribute.Ruta(ActionContext),
                new[] { extractoCliente?.Número });
            return extractoCliente == null ? NotFound() : (IHttpActionResult)Ok(extractoCliente);
        }

        // GET: api/ExtractosCliente?empresa=1&asiento=123
        // 17/12/26 (decisión de Carlos: registrar y luego cerrar): sin [Authorize] todavía; [RastroSinToken] apunta en ELMAH quién lo llama
        // sin token y el cliente de la tienda que pide el extracto de otro cliente. La respuesta no cambia.
        [Infraestructure.RastroSinToken]
        [ResponseType(typeof(List<ExtractoClienteDTO>))]
        public async Task<IHttpActionResult> GetExtractoCliente(string empresa, int asiento)
        {
            List<ExtractoClienteDTO> extractoCliente = await db.ExtractosCliente
                .Where(e => e.Empresa == empresa && e.Asiento == asiento)
                .Select(e => new ExtractoClienteDTO
                {
                    id = e.Nº_Orden,
                    empresa = e.Empresa.Trim(),
                    asiento = e.Asiento,
                    cliente = e.Número.Trim(),
                    nombre = e.Cliente != null ? e.Cliente.Nombre.Trim() : e.Número.Trim(),
                    contacto = e.Contacto.Trim(),
                    fecha = e.Fecha,
                    tipo = e.TipoApunte.Trim(),
                    documento = e.Nº_Documento.Trim(),
                    efecto = e.Efecto.Trim(),
                    concepto = e.Concepto.Trim(),
                    importe = e.Importe,
                    importePendiente = e.ImportePdte,
                    vendedor = e.Vendedor.Trim(),
                    vencimiento = e.FechaVto ?? e.Fecha,
                    ccc = e.CCC.Trim(),
                    ruta = e.Ruta.Trim(),
                    estado = e.Estado.Trim(),
                    formaPago = e.FormaPago.Trim()
                })
                .ToListAsync();
            Infraestructure.RastroLlamadasSinToken.ApuntarSiOtroCliente(Request, User, Infraestructure.RastroSinTokenAttribute.Ruta(ActionContext),
                extractoCliente?.Select(x => x.cliente));

            if (extractoCliente == null || !extractoCliente.Any())
            {
                return Ok(new List<ExtractoClienteDTO>());
            }

            return Ok(extractoCliente);
        }

        // Auditoría de seguridad (26/11/26): SIN [Authorize] a propósito. Ningún repositorio (Nesto, NestoApp, TNV, Ariadna) ni job
        // de Hangfire lo llama: lo lanza una tarea programada de fuera, que puede no llevar token. Cerrarlo cuando se sepa cuál es.
        [HttpGet]
        [Route("api/ExtractosCliente/EnviarCorreoDomiciliacionDia")]
        // GET: api/Clientes/5
        [ResponseType(typeof(List<EfectoDomiciliado>))]
        public IHttpActionResult EnviarCorreoDomiciliacionDia()
        {
            // 26/11/26: antes de cerrarlo (sin [Authorize] todavía), rastro de quién lo llama sin token (una vez al día por IP)
            Infraestructure.RastroLlamadasSinToken.Apuntar(Request, User, "GET api/ExtractosCliente/EnviarCorreoDomiciliacionDia");
            IServicioDomiciliaciones servicio = new ServicioDomiciliaciones();
            GestorDomiciliaciones gestor = new GestorDomiciliaciones(servicio, _servicioCorreo);
            DateTime fechaMovimientos = DateTime.Today;

            IEnumerable<EfectoDomiciliado> respuesta = gestor.EnviarCorreoDomiciliacion(fechaMovimientos);

            return Ok(respuesta.ToList());
        }

        // POST api/ExtractosCliente/EnviarCorreoDomiciliacionDia/Reenviar?dia=2026-12-28&ensayo=true
        /// <summary>
        /// 29/12/26: el aviso diario solo manda los efectos de las remesas de hoy; si un día falla entero (el 28/12/26, por
        /// un correo con un salto de línea en la ficha del 14040), esto lo repite para ese día. Solo Dirección e Informática.
        /// Con ensayo (por defecto) no manda nada: dice a quién se avisaría y de qué efectos. NO sabe si el aviso de ese día
        /// ya salió: repetir un día que salió bien avisa dos veces.
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/ExtractosCliente/EnviarCorreoDomiciliacionDia/Reenviar")]
        public IHttpActionResult ReenviarCorreoDomiciliacionDia(DateTime dia, bool ensayo = true)
        {
            if (User == null || !(Infrastructure.PrincipalExtensions.IsInRoleSinDominio(User, Constantes.GruposSeguridad.DIRECCION)
                || Infrastructure.PrincipalExtensions.IsInRoleSinDominio(User, Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Content(HttpStatusCode.Forbidden, "Solo Dirección e Informática pueden repetir el aviso de domiciliaciones de un día.");
            }
            string motivo = MotivoNoReenviarDomiciliacionesDia(dia, DateTime.Today);
            if (motivo != null)
            {
                return BadRequest(motivo);
            }
            IServicioDomiciliaciones servicio = new ServicioDomiciliaciones();
            if (!ensayo)
            {
                List<EfectoDomiciliado> enviados = new GestorDomiciliaciones(servicio, _servicioCorreo).EnviarCorreoDomiciliacion(dia.Date).ToList();
                return Ok(new { Dia = dia.Date, Ensayo = false, Efectos = enviados });
            }
            var saldrian = servicio.LeerDomiciliacionesDia(dia.Date)
                .Where(e => !string.IsNullOrEmpty(e.Correo))
                .Select(e => new
                {
                    e.Empresa,
                    e.Cliente,
                    e.Contacto,
                    Correo = Infraestructure.Facturas.GestorFacturas.CorreosSinSaltos(e.Correo),
                    e.Concepto,
                    e.Importe,
                    e.FechaVencimiento
                }).ToList();
            return Ok(new { Dia = dia.Date, Ensayo = true, Efectos = saldrian });
        }

        /// <summary>Solo un día ya pasado y de los últimos 15: null si se puede repetir, o el motivo (de usted).</summary>
        internal static string MotivoNoReenviarDomiciliacionesDia(DateTime dia, DateTime hoy)
        {
            if (dia.Date >= hoy.Date)
            {
                return "Solo se puede repetir el aviso de un día ya pasado: los efectos de hoy salen con el aviso de esta tarde.";
            }
            return dia.Date < hoy.Date.AddDays(-15)
                ? "Solo se puede repetir el aviso de los últimos 15 días."
                : null;
        }


        /// <summary>Nesto#644 (hallazgo 8): quién puede cambiar vencimiento, CCC, estado y forma de pago de un efecto.</summary>
        internal const string MOTIVO_SIN_PERMISO_MODIFICAR_EFECTO =
            "Solo Administración, Dirección o Informática pueden modificar los efectos del extracto del cliente.";

        /// <summary>
        /// Nesto#644 (hallazgo 8): el PUT no llevaba [Authorize] ni miraba el grupo (Nesto solo enseña el botón a Administración).
        /// Administración, como en Nesto, y Dirección e Informática, como el resto de cambios de administración del repo.
        /// </summary>
        internal static bool PuedeModificarEfecto(System.Security.Principal.IPrincipal usuario)
        {
            return usuario != null
                && (Infrastructure.PrincipalExtensions.IsInRoleSinDominio(usuario, Constantes.GruposSeguridad.ADMINISTRACION)
                    || Infrastructure.PrincipalExtensions.IsInRoleSinDominio(usuario, Constantes.GruposSeguridad.DIRECCION)
                    || Infrastructure.PrincipalExtensions.IsInRoleSinDominio(usuario, Constantes.GruposSeguridad.INFORMATICA));
        }

        /// <summary>Nesto#644: compara dos textos del extracto como los ve el usuario (sin relleno, null = vacío, sin mayúsculas).</summary>
        internal static bool MismoTexto(string guardado, string pedido)
        {
            return string.Equals((guardado ?? string.Empty).Trim(), (pedido ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Nesto#644: ¿el vencimiento pedido es distinto del guardado? Un apunte sin FechaVto se enseña con su Fecha (GET por
        /// cliente): volver con esa misma fecha no es un cambio.
        /// </summary>
        internal static bool CambiaVencimiento(DateTime? guardado, DateTime fechaApunte, DateTime? pedido)
        {
            DateTime? comoSeVe = guardado ?? fechaApunte;
            return !(guardado == pedido || (guardado == null && comoSeVe == pedido));
        }

        // PUT: api/ExtractosCliente
        // Nesto#644 (hallazgo 8): [Authorize] + Administración/Dirección/Informática (403). Solo se escribe lo que de verdad cambia
        // respecto a lo guardado (los textos se comparan sin relleno ni mayúsculas: antes un CCC o estado con espacios o un null
        // frente a "" se reescribía aunque el usuario no lo hubiera tocado).
        [Authorize]
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutExtractoCliente(ExtractoClienteDTO extractoCliente)
        {
            if (!PuedeModificarEfecto(User))
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SIN_PERMISO_MODIFICAR_EFECTO);
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (extractoCliente == null)
            {
                return BadRequest();
            }

            ExtractoCliente extractoActual = db.ExtractosCliente.SingleOrDefault(e => e.Nº_Orden == extractoCliente.id);
            if (extractoActual == null)
            {
                return NotFound();
            }
            bool enviarCorreoDelCambio = false;
            MailMessage correo = new MailMessage();
            bool hayCambios = false;

            if (CambiaVencimiento(extractoActual.FechaVto, extractoActual.Fecha, extractoCliente.vencimiento))
            {
                hayCambios = true;
                extractoActual.FechaVto = extractoCliente.vencimiento;
            }

            if (!MismoTexto(extractoActual.CCC, extractoCliente.ccc))
            {
                hayCambios = true;
                extractoActual.CCC = string.IsNullOrWhiteSpace(extractoCliente.ccc) ? null : extractoCliente.ccc.Trim();
            }

            if (!MismoTexto(extractoActual.Estado, extractoCliente.estado))
            {
                hayCambios = true;
                if (extractoActual.Estado?.Trim().ToUpper() == Constantes.ExtractosCliente.Estados.RETENIDO || extractoCliente.estado?.Trim().ToUpper() == Constantes.ExtractosCliente.Estados.RETENIDO)
                {
                    enviarCorreoDelCambio = true;
                }

                try
                {
                    correo.From = new MailAddress(Constantes.Correos.CORREO_ADMON, "NUEVA VISIÓN (Administración)");
                    IQueryable<SeguimientoCliente> seguimientos = db.SeguimientosClientes.Where(s => s.NumOrdenExtracto == extractoActual.Nº_Orden);
                    IQueryable<ParametroUsuario> correosPara = db.ParametrosUsuario.Where(p => p.Empresa == extractoActual.Empresa && seguimientos.Where(s => s.Usuario != extractoCliente.usuario).Select(s => s.Usuario.Substring(s.Usuario.IndexOf("\\") + 1).Trim()).Contains(p.Usuario) && p.Clave == Parametros.Claves.CorreoDefecto);
                    foreach (string correoPara in correosPara.Select(c => c.Valor).Distinct())
                    {
                        correo.To.Add(correoPara);
                    }
                    correo.Subject = $"Cambio de estado retenido en extracto cliente (cliente {extractoActual.Número.Trim()})";
                    correo.Bcc.Add("carlosadrian@nuevavision.es");
                    correo.IsBodyHtml = true;
                    correo.Body = GenerarCorreoCambioEstado(seguimientos, extractoActual, extractoCliente);
                }
                catch
                {
                    correo.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                    correo.Subject = $"[ERROR {extractoActual.Número.Trim()}] Cambio de estado retenido en extracto cliente";
                }

                extractoActual.Estado = string.IsNullOrWhiteSpace(extractoCliente.estado) ? null : extractoCliente.estado.Trim().ToUpper();
            }

            if (!MismoTexto(extractoActual.FormaPago, extractoCliente.formaPago))
            {
                hayCambios = true;
                extractoActual.FormaPago = extractoCliente.formaPago?.Trim().ToUpper();
            }

            if (!hayCambios)
            {
                return BadRequest("No hay ningún cambio que guardar: el efecto ya tiene esos datos.");
            }

            // #297: CK_ExtractoCliente = un IMPAGADO (TipoApunte 4) no puede tener CCC. Antes
            // la combinación llegaba al CHECK de la BD y salía como 500 crudo sin explicación.
            if (extractoActual.TipoApunte?.Trim() == Constantes.ExtractosCliente.TiposApunte.IMPAGADO
                && !string.IsNullOrWhiteSpace(extractoActual.CCC))
            {
                return BadRequest("Un impagado no puede tener CCC: quite el CCC o cambie el tipo de apunte.");
            }

            try
            {
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                if (enviarCorreoDelCambio)
                {
                    _ = _servicioCorreo.EnviarCorreoSMTP(correo);
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!ExtractoClienteExists(extractoCliente.id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }
            catch (DbUpdateException ex) when ((ex.GetBaseException() as System.Data.SqlClient.SqlException)?.Number == 547)
            {
                // #297: cinturón para cualquier otra CHECK/FK que rechace el cambio: error del
                // usuario (400 con el detalle), no 500.
                return Content(HttpStatusCode.BadRequest,
                    "El cambio no cumple las reglas del extracto: " + ex.GetBaseException().Message);
            }
            catch (Exception ex)
            {
                throw new Exception("Se ha producido un error al actualizar el extracto del cliente", ex);
            }

            return StatusCode(HttpStatusCode.NoContent);
        }

        private string GenerarCorreoCambioEstado(IQueryable<SeguimientoCliente> seguimientos, ExtractoCliente extractoAnterior, ExtractoClienteDTO extractoNuevo)
        {
            StringBuilder s = new StringBuilder();

            _ = s.AppendLine("<!DOCTYPE html>");
            _ = s.AppendLine("<html lang='es'>");
            _ = s.AppendLine("<head>");
            _ = s.AppendLine("<meta http-equiv='Content-Type' content='text/html; charset=utf-8' />");
            _ = s.AppendLine("<meta name='viewport' content='width=device-width'>");
            _ = s.AppendLine("<title>Cambio de estado</title>");
            _ = s.AppendLine("<style></style>");
            _ = s.AppendLine("</head>");

            _ = s.AppendLine("<body>");

            //<!-- Header --> 
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td width=\"50%\" align='left'><img src=\"http://www.productosdeesteticaypeluqueriaprofesional.com/logofra.jpg\"></td>");
            _ = s.AppendLine("</tr>");
            _ = s.AppendLine("</table>");

            //<!-- Body --> 
            _ = s.AppendLine("<p>Se ha modificado un estado retenido.</p>");
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td align='left' style='border: 1px solid black;color:#333;padding:3px'>Datos de los efectos</td>");
            _ = s.AppendLine("</tr>");
            foreach (SeguimientoCliente seg in seguimientos.OrderBy(e => e.NºOrden))
            {
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine("<td style='border: 1px solid black;color:#333;padding:3px'>");
                _ = s.AppendLine("<ul>");
                _ = s.AppendLine("<li>Fecha: " + seg.Fecha_Modificación.ToString() + "</li>");
                _ = s.AppendLine($"<li>{seg.Comentarios}</li>");
                _ = s.AppendLine("</ul>");
                _ = s.AppendLine("</td>");
                _ = s.AppendLine("</tr>");
            }
            _ = s.AppendLine("</table>");


            //<!-- Footer -->
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("</table>");
            //s.AppendLine("</div>");
            _ = s.AppendLine("</body>");


            return s.ToString();
        }

        /*

   // POST: api/ExtractosCliente
   [ResponseType(typeof(ExtractoCliente))]
   public async Task<IHttpActionResult> PostExtractoCliente(ExtractoCliente extractoCliente)
   {
       if (!ModelState.IsValid)
       {
           return BadRequest(ModelState);
       }

       db.ExtractosCliente.Add(extractoCliente);

       try
       {
           await db.SaveChangesAsync();
       }
       catch (DbUpdateException)
       {
           if (ExtractoClienteExists(extractoCliente.Empresa))
           {
               return Conflict();
           }
           else
           {
               throw;
           }
       }

       return CreatedAtRoute("DefaultApi", new { id = extractoCliente.Empresa }, extractoCliente);
   }

   // DELETE: api/ExtractosCliente/5
   [ResponseType(typeof(ExtractoCliente))]
   public async Task<IHttpActionResult> DeleteExtractoCliente(string id)
   {
       ExtractoCliente extractoCliente = await db.ExtractosCliente.FindAsync(id);
       if (extractoCliente == null)
       {
           return NotFound();
       }

       db.ExtractosCliente.Remove(extractoCliente);
       await db.SaveChangesAsync();

       return Ok(extractoCliente);
   }
   */

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool ExtractoClienteExists(int id)
        {
            return db.ExtractosCliente.Any(e => e.Nº_Orden == id);
        }
    }
}