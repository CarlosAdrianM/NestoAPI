using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.ExtractosRuta;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.Pedidos;
using NestoAPI.Infraestructure.Traspasos;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Controller para facturación masiva de pedidos por rutas.
    /// Permite facturar pedidos de rutas propias (16, AT) o rutas de agencias (FW, 00).
    /// Requiere permisos de Almacén o Dirección.
    /// </summary>
    [Authorize]
    [RoutePrefix("api/FacturacionRutas")]
    public class FacturacionRutasController : ApiController
    {
        private readonly NVEntities db;
        private readonly IServicioPedidosParaFacturacion servicioPedidos;
        private readonly IServicioAgruparPorPO servicioAgruparPorPO;
        private readonly IServicioFacturarFinDeMes servicioFinDeMes;

        /// <summary>
        /// Constructor por defecto (usado en producción)
        /// </summary>
        public FacturacionRutasController()
        {
            db = new NVEntities();
            servicioPedidos = new ServicioPedidosParaFacturacion(db);
            servicioAgruparPorPO = CrearServicioAgruparPorPO(db);
            servicioFinDeMes = CrearServicioFinDeMes(db);
            // NestoAPI#828: solo en producción (en los tests no se toca la BD si no se ponen)
            MarcasPapel = new RepositorioDocumentosPapelPacking();
            EnviosDePedidos = LeerEnviosDePedidos;
        }

        /// <summary>
        /// Constructor para testing (permite inyección de dependencias)
        /// </summary>
        internal FacturacionRutasController(
            NVEntities db,
            IServicioPedidosParaFacturacion servicioPedidos,
            IServicioAgruparPorPO servicioAgruparPorPO = null,
            Func<IGestorFacturacionRutas> fabricaGestor = null,
            IServicioFacturarFinDeMes servicioFinDeMes = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.servicioPedidos = servicioPedidos ?? throw new ArgumentNullException(nameof(servicioPedidos));
            this.servicioAgruparPorPO = servicioAgruparPorPO ?? CrearServicioAgruparPorPO(db);
            this.fabricaGestor = fabricaGestor;
            this.servicioFinDeMes = servicioFinDeMes ?? CrearServicioFinDeMes(db);
        }

        /// <summary>NestoAPI#727: interruptor Facturacion:FinDeMesPorApi (se fakea en los tests).</summary>
        internal Func<bool> FinDeMesPorApi { get; set; } = InterruptorFinDeMesPorApi.EstaActivo;

        /// <summary>NestoAPI#727: hoy, para la fecha de corte por defecto (se fakea en los tests).</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>
        /// NestoAPI#765: la nota de entrega que no ha pasado por el packing no se procesa sin confirmación. Por defecto lee del db del
        /// controller; se sustituye en los tests.
        /// </summary>
        internal IGuardiaNotaSinPacking GuardiaNotas
        {
            get => guardiaNotas ?? (guardiaNotas = new GuardiaNotaSinPacking(new RepositorioEstadoNotaPacking(db)));
            set => guardiaNotas = value;
        }
        private IGuardiaNotaSinPacking guardiaNotas;

        /// <summary>NestoAPI#810: los reembolsos del reparto propio desfasados tras facturar. Lee del db del controller; se sustituye en los tests.</summary>
        internal Infraestructure.Agencias.RepartoPropio.IDetectorReembolsosDesfasados DetectorReembolsos
        {
            get => detectorReembolsos ?? (detectorReembolsos = new Infraestructure.Agencias.RepartoPropio.DetectorReembolsosDesfasados(db));
            set => detectorReembolsos = value;
        }
        private Infraestructure.Agencias.RepartoPropio.IDetectorReembolsosDesfasados detectorReembolsos;

        /// <summary>
        /// NestoAPI#810: tras facturar, los envíos del reparto propio sin entregar de los pedidos facturados cuyo reembolso no es lo
        /// facturado van en <see cref="FacturarRutasResponseDTO.ReembolsosDesfasados"/>. No cambia nada (pregunta el cliente) y nunca
        /// hace fallar la facturación: si algo falla, la lista sale vacía y a ELMAH.
        /// </summary>
        internal async Task AnotarReembolsosDesfasados(FacturarRutasResponseDTO response)
        {
            if (response?.Facturas == null || !response.Facturas.Any())
            {
                return;
            }
            try
            {
                var desfasados = await DetectorReembolsos.Detectar(response.Facturas.Select(f => f.NumeroPedido)).ConfigureAwait(true);
                if (desfasados != null && desfasados.Any())
                {
                    if (response.ReembolsosDesfasados == null)
                    {
                        response.ReembolsosDesfasados = new System.Collections.Generic.List<ReembolsoDesfasadoDTO>();
                    }
                    response.ReembolsosDesfasados.AddRange(desfasados);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#810: no se han podido comprobar los reembolsos del reparto propio de los pedidos " +
                    $"{string.Join(", ", response.Facturas.Select(f => f.NumeroPedido).Distinct())}: {ex.Message}", ex));
            }
        }

        /// <summary>NestoAPI#828: las marcas del papel del packing (null = no se miran; en los tests, si no se ponen).</summary>
        internal IRepositorioDocumentosPapelPacking MarcasPapel { get; set; }

        /// <summary>NestoAPI#828: pedidos → su último envío (null = no se miran; en los tests, si no se pone).</summary>
        internal Func<System.Collections.Generic.List<int>, Task<System.Collections.Generic.Dictionary<int, int>>> EnviosDePedidos { get; set; }

        private async Task<System.Collections.Generic.Dictionary<int, int>> LeerEnviosDePedidos(System.Collections.Generic.List<int> pedidos)
        {
            var envios = await System.Data.Entity.QueryableExtensions.ToListAsync(db.EnviosAgencias
                .Where(e => e.Pedido.HasValue && pedidos.Contains(e.Pedido.Value))
                .Select(e => new { Pedido = e.Pedido.Value, e.Numero })).ConfigureAwait(true);
            return envios.GroupBy(e => e.Pedido).ToDictionary(g => g.Key, g => g.Max(e => e.Numero));
        }

        /// <summary>
        /// NestoAPI#828 (S4): en Facturar rutas de agencias, lo del packing de hoy (lo ya impreso y lo pendiente) y el envío de cada
        /// documento que sale en papel en esta tanda (para localizar la caja), con su resumen. Nunca hace fallar la facturación.
        /// </summary>
        internal async Task AnotarPapelDelPacking(FacturarRutasResponseDTO response, string tipoRuta)
        {
            if (response == null)
            {
                return;
            }
            try
            {
                ITipoRuta tipo = TipoRutaFactory.ObtenerTodosLosTipos()
                    .FirstOrDefault(t => string.Equals(t.Id, tipoRuta?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (tipo?.CuentaPapelDelPackingEnFacturarRutas == true && MarcasPapel != null)
                {
                    System.Collections.Generic.List<DocumentoEnPapelDTO> marcas = await MarcasPapel.LeerDesde(Hoy().Date).ConfigureAwait(true);
                    // Las cartas del cheque no son documentos de la facturación: no cuentan en «N facturas ya impresas»
                    response.ImpresosEnPacking.AddRange(marcas.Where(m => m.Estado == EstadosDocumentoEnPapel.IMPRESO && m.Tipo != TiposDocumentoEnPapel.CARTA_CHEQUE));
                    response.PendientesEnPacking.AddRange(marcas.Where(m => m.Estado == EstadosDocumentoEnPapel.PENDIENTE));
                }
                System.Collections.Generic.List<DocumentoImprimibleDTO> enPapel = DocumentosEnPapelDeLaTanda(response);
                if (enPapel.Any() && EnviosDePedidos != null)
                {
                    System.Collections.Generic.Dictionary<int, int> envios = await EnviosDePedidos(enPapel.Select(d => d.NumeroPedido).Distinct().ToList()).ConfigureAwait(true);
                    foreach (DocumentoImprimibleDTO documento in enPapel)
                    {
                        if (envios != null && envios.TryGetValue(documento.NumeroPedido, out int envio))
                        {
                            documento.Envio = envio;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"NestoAPI#828: no se ha podido anotar el papel del packing en Facturar rutas: {ex.Message}", ex));
            }
            response.ResumenPapelPacking = ResumenPapelPacking(response);
        }

        /// <summary>Los documentos de la tanda que salen en papel (con copias).</summary>
        internal static System.Collections.Generic.List<DocumentoImprimibleDTO> DocumentosEnPapelDeLaTanda(FacturarRutasResponseDTO response)
            => (response.Facturas ?? new System.Collections.Generic.List<FacturaCreadaDTO>()).Cast<DocumentoImprimibleDTO>()
                .Concat(response.Albaranes ?? new System.Collections.Generic.List<AlbaranCreadoDTO>())
                .Concat(response.NotasEntrega ?? new System.Collections.Generic.List<NotaEntregaCreadaDTO>())
                .Where(d => d?.DatosImpresion != null && d.DatosImpresion.NumeroCopias > 0)
                .ToList();

        /// <summary>
        /// NestoAPI#828 (decisión 3): «3 facturas en papel ya impresas en el packing.», lo pendiente del packing y lo que sale en esta
        /// tanda, cada uno con su pedido y su envío. Null si no hay nada que decir.
        /// </summary>
        internal static string ResumenPapelPacking(FacturarRutasResponseDTO response)
        {
            var lineas = new System.Collections.Generic.List<string>();
            System.Collections.Generic.List<DocumentoEnPapelDTO> impresos = response.ImpresosEnPacking ?? new System.Collections.Generic.List<DocumentoEnPapelDTO>();
            if (impresos.Any())
            {
                bool facturas = impresos.All(d => d.Tipo == TiposDocumentoEnPapel.FACTURA);
                lineas.Add(impresos.Count == 1
                    ? (facturas ? "1 factura en papel ya impresa en el packing." : "1 documento en papel ya impreso en el packing.")
                    : (facturas ? $"{impresos.Count} facturas en papel ya impresas en el packing." : $"{impresos.Count} documentos en papel ya impresos en el packing."));
            }
            System.Collections.Generic.List<DocumentoEnPapelDTO> pendientes = response.PendientesEnPacking ?? new System.Collections.Generic.List<DocumentoEnPapelDTO>();
            if (pendientes.Any())
            {
                lineas.Add($"Sin imprimir en el packing ({pendientes.Count}): " +
                    string.Join("; ", pendientes.Select(d => $"{d.Descripcion} ({DondeEsta(d.Pedido, d.Envio)})")) +
                    ". Repita la etiqueta del envío o «Reintentar impresión» en Ariadna, o imprímalas desde Nesto.");
            }
            System.Collections.Generic.List<DocumentoImprimibleDTO> tanda = DocumentosEnPapelDeLaTanda(response);
            if (tanda.Any())
            {
                lineas.Add($"En papel en esta facturación ({tanda.Count}): " + string.Join("; ", tanda.Select(d =>
                    $"{DescripcionDe(d)} ({DondeEsta(d.NumeroPedido, d.Envio)})")) + ".");
            }
            return lineas.Any() ? string.Join(Environment.NewLine, lineas) : null;
        }

        private static string DondeEsta(int pedido, int? envio)
            => envio.HasValue && envio.Value > 0 ? $"pedido {pedido}, envío {envio.Value}" : $"pedido {pedido}, sin envío";

        private static string DescripcionDe(DocumentoImprimibleDTO documento)
        {
            switch (documento)
            {
                case FacturaCreadaDTO f:
                    return TiposDocumentoEnPapel.Descripcion(TiposDocumentoEnPapel.FACTURA, f.NumeroFactura);
                case AlbaranCreadoDTO a:
                    return TiposDocumentoEnPapel.Descripcion(TiposDocumentoEnPapel.ALBARAN, a.NumeroAlbaran.ToString(CultureInfo.InvariantCulture));
                default:
                    return TiposDocumentoEnPapel.Descripcion(TiposDocumentoEnPapel.NOTA_ENTREGA, documento.NumeroPedido.ToString(CultureInfo.InvariantCulture));
            }
        }

        // Para tests: sustituye el gestor real (con sus servicios) por uno falso.
        private readonly Func<IGestorFacturacionRutas> fabricaGestor;

        /// <summary>
        /// El gestor de facturación de rutas con TODOS sus servicios sobre el MISMO db (si cada servicio
        /// tuviera su contexto, los SPs y los cambios de EF chocarían). Lo comparten «Facturar» (rutas) y
        /// «FacturarPedido» (Agencias): el mismo núcleo para los dos caminos.
        /// </summary>
        private IGestorFacturacionRutas CrearGestor()
        {
            if (fabricaGestor != null)
            {
                return fabricaGestor();
            }
            var servicioFacturas = new ServicioFacturas(db);
            return new GestorFacturacionRutas(
                db,
                new ServicioAlbaranesVenta(db),
                servicioFacturas,
                new GestorFacturas(servicioFacturas),
                new ServicioTraspasoEmpresa(db),
                new ServicioNotasEntrega(db),
                new ServicioExtractoRuta(db));
        }

        // NestoAPI#195 (Fase 3): construye el orquestador de agrupación por PO con el mismo
        // db compartido (igual patrón que FacturarRutas, para evitar conflictos de concurrencia).
        private static IServicioAgruparPorPO CrearServicioAgruparPorPO(NVEntities db)
        {
            return new ServicioAgruparPorPO(
                db,
                new EstrategiaAgrupacionPO(db),
                new MotorAgrupacionPedidos(db),
                new ServicioFacturas(db));
        }

        // NestoAPI#727: el fin de mes, con el mismo db compartido y el mismo motor que la agrupación por P.O.
        private static IServicioFacturarFinDeMes CrearServicioFinDeMes(NVEntities db)
        {
            return new ServicioFacturarFinDeMes(
                db,
                new EstrategiaAgrupacionFinDeMes(db),
                new MotorAgrupacionPedidos(db),
                new ServicioFacturas(db));
        }

        // NestoAPI#195 (Fase 3): vuelca el resultado de la agrupación por PO en la respuesta de
        // facturación de rutas (números de factura creados y errores por grupo).
        private static void VolcarResultadoPO(ResultadoAgrupacionPO resultadoPO, FacturarRutasResponseDTO response)
        {
            if (resultadoPO == null)
            {
                return;
            }
            foreach (var factura in resultadoPO.Facturas)
            {
                response.FacturasPorPO.Add(factura.NumeroFactura);
            }
            foreach (var error in resultadoPO.Errores)
            {
                response.ErroresPorPO.Add($"PO {error.SuPedido} (cliente {error.Cliente}): {error.Mensaje}");
            }
        }

        /// <summary>
        /// Obtiene la lista de tipos de ruta disponibles para facturación.
        /// Retorna información dinámica desde TipoRutaFactory para que la UI
        /// pueda generar los controles dinámicamente sin hardcodear rutas.
        /// </summary>
        /// <returns>Lista de tipos de ruta con sus propiedades (Id, Nombre, Descripción, Rutas)</returns>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Almacén o Dirección
        ///
        /// USO: El frontend llama a este endpoint al abrir el diálogo de facturación
        /// para generar dinámicamente los RadioButtons con los tipos disponibles.
        ///
        /// EXTENSIBILIDAD: Si se agrega un nuevo tipo de ruta a TipoRutaFactory,
        /// automáticamente aparecerá en la UI sin modificar código frontend.
        /// </remarks>
        [HttpGet]
        [Route("TiposRuta")]
        public IHttpActionResult ObtenerTiposRuta()
        {
            // Validar autorización (Almacén o Dirección)
            if (!TienePermisosFacturacion())
                return StatusCode(HttpStatusCode.Forbidden);

            try
            {
                // Obtener todos los tipos de ruta registrados en el factory
                var tipos = TipoRutaFactory.ObtenerTodosLosTipos()
                    .Select(t => new TipoRutaInfoDTO
                    {
                        Id = t.Id,
                        NombreParaMostrar = t.NombreParaMostrar,
                        Descripcion = t.Descripcion,
                        RutasContenidas = t.RutasContenidas.ToList()
                    })
                    .ToList();

                return Ok(tipos);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Factura pedidos por rutas (propia o agencias) listos para facturar.
        /// Procesa pedidos con líneas en curso, picking realizado y visto bueno.
        /// </summary>
        /// <param name="request">Parámetros de facturación (tipo ruta, fecha desde)</param>
        /// <returns>Resultado con contadores y lista de errores</returns>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Almacén o Dirección
        ///
        /// PROCESO:
        /// 1. Obtiene pedidos que cumplen criterios (ruta, estado, fecha, visto bueno)
        /// 2. Para cada pedido:
        ///    - Crea albarán
        ///    - Traspasa a empresa 3 si corresponde (actualmente desactivado)
        ///    - Si NRM: crea factura y genera PDF si tiene "factura física" en comentarios
        ///    - Si FDM: genera PDF del albarán si tiene "factura física" o "albarán físico" en comentarios
        /// 3. Retorna lista de albaranes/facturas creados (algunos con bytes de PDF para imprimir)
        ///
        /// VALIDACIONES:
        /// - MantenerJunto: Si el pedido tiene MantenerJunto=true y hay líneas sin albarán (Estado<2),
        ///   NO se crea factura y se genera PDF del albarán si corresponde
        ///
        /// NOTA: El servidor NO imprime directamente. Genera bytes del PDF que el cliente WPF
        /// usa con PdfiumViewer para enviar a la impresora.
        /// </remarks>
        [HttpPost]
        [Route("Facturar")]
        public async Task<IHttpActionResult> FacturarRutas([FromBody] FacturarRutasRequestDTO request)
        {
            // Validar request
            if (request == null)
                return BadRequest("Request no puede ser null");

            // Validar autorización (Almacén o Dirección)
            if (!TienePermisosFacturacion())
                return StatusCode(HttpStatusCode.Forbidden);

            try
            {
                // Obtener el usuario autenticado
                string usuario = ObtenerUsuarioActual();
                if (string.IsNullOrEmpty(usuario))
                    return Unauthorized();

                var fechaDesde = request.FechaEntregaDesde ?? DateTime.Today;

                // NestoAPI#195 (Fase 3): ANTES de la facturación normal, agrupamos y facturamos
                // los grupos de PO completos (mismo SuPedido, con o sin MantenerJunto, todos en albarán; NestoAPI#727).
                // Tiene que ir primero para que la facturación normal no facture esos pedidos por
                // separado: tras agrupar, sus líneas viven en el pedido destino (ya facturado) y
                // ObtenerPedidosParaFacturar ya no los devuelve.
                ResultadoAgrupacionPO resultadoPO = await servicioAgruparPorPO.EvaluarYProcesar(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);

                // 1. Obtener pedidos (después de agrupar PO, para no incluir los ya facturados)
                var pedidos = await servicioPedidos.ObtenerPedidosParaFacturar(
                    request.TipoRuta,
                    fechaDesde);

                // Si no hay pedidos de ruta, devolvemos el resultado de la agrupación por PO igualmente
                if (!pedidos.Any())
                {
                    var responseVacio = new FacturarRutasResponseDTO();
                    VolcarResultadoPO(resultadoPO, responseVacio);
                    await AnotarPapelDelPacking(responseVacio, request.TipoRuta);
                    return Ok(responseVacio);
                }

                // 2. Procesar facturación
                var response = await CrearGestor().FacturarRutas(pedidos, usuario, fechaDesde);
                VolcarResultadoPO(resultadoPO, response);
                await AnotarReembolsosDesfasados(response);
                await AnotarPapelDelPacking(response, request.TipoRuta);

                return Ok(response);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Factura UN pedido exactamente igual que la facturación de rutas (mismo núcleo,
        /// GestorFacturacionRutas.ProcesarPedido): visto bueno, nota de entrega (estado -2 y baja de stock
        /// de lo «de carpeta»), albarán, traspaso, factura según el periodo, extracto de ruta y documentos
        /// para imprimir. Lo usa «Facturar al imprimir etiqueta» de Agencias en Nesto: si un pedido se
        /// factura al imprimir la etiqueta ya no lo coge la facturación de rutas, y al revés.
        /// </summary>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Almacén, Tiendas, Administración o Dirección. Son los grupos que Nesto deja
        /// facturar desde el detalle del pedido (EsGrupoQuePuedeFacturar). Antes la etiqueta llamaba a
        /// CrearAlbaran/CrearFactura, que no miran el grupo, y Aida (Administración) factura desde ahí.
        /// Si el pedido no tiene nada que facturar (líneas en curso o en albarán con picking y fecha de
        /// entrega hasta hoy) se devuelve con un error en PedidosConErrores, no un 500.
        /// </remarks>
        [HttpPost]
        [Route("FacturarPedido")]
        public async Task<IHttpActionResult> FacturarPedido([FromBody] FacturarPedidoRequestDTO request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Empresa) || request.Pedido <= 0)
                return BadRequest("Hay que indicar la empresa y el pedido");

            if (!TienePermisosFacturarPedido())
                return StatusCode(HttpStatusCode.Forbidden);

            try
            {
                string usuario = ObtenerUsuarioActual();
                if (string.IsNullOrEmpty(usuario))
                    return Unauthorized();

                var fechaDesde = request.FechaEntregaDesde ?? DateTime.Today;
                var pedido = await servicioPedidos.ObtenerPedidoParaFacturar(request.Empresa, request.Pedido, fechaDesde);

                // NestoAPI#765: una nota de ENTREGA sin picking o sin envío no se procesa sin confirmar (se saltaría el packing). Solo
                // se mira si es nota o si no hay nada con picking (puede ser una nota que aún no ha entrado en el picking).
                if (!request.SaltarPacking && (pedido == null || pedido.NotaEntrega))
                {
                    string motivo = await GuardiaNotas.Motivo(request.Empresa.Trim(), request.Pedido);
                    if (!string.IsNullOrWhiteSpace(motivo))
                    {
                        var sinPacking = new FacturarRutasResponseDTO();
                        sinPacking.PedidosConErrores.Add(new PedidoConErrorDTO
                        {
                            Empresa = request.Empresa.Trim(),
                            NumeroPedido = request.Pedido,
                            Ruta = pedido?.Ruta?.Trim(),
                            TipoError = GuardiaNotaSinPacking.TIPO_ERROR,
                            Codigo = GuardiaNotaSinPacking.CODIGO,
                            MensajeError = motivo,
                            FechaEntrega = fechaDesde
                        });
                        return Ok(sinPacking);
                    }
                }
                if (pedido == null && request.SaltarPacking)
                {
                    pedido = await servicioPedidos.ObtenerNotaEntregaSinPicking(request.Empresa, request.Pedido, fechaDesde);
                }

                if (pedido == null)
                {
                    var sinNada = new FacturarRutasResponseDTO();
                    sinNada.PedidosConErrores.Add(new PedidoConErrorDTO
                    {
                        Empresa = request.Empresa.Trim(),
                        NumeroPedido = request.Pedido,
                        TipoError = "Sin líneas para facturar",
                        MensajeError = $"El pedido {request.Pedido} no tiene líneas para facturar: tienen que estar en curso o en albarán, con picking y con fecha de entrega hasta el {fechaDesde:dd/MM/yy}.",
                        FechaEntrega = fechaDesde
                    });
                    return Ok(sinNada);
                }

                var response = await CrearGestor().FacturarRutas(
                    new System.Collections.Generic.List<CabPedidoVta> { pedido }, usuario, fechaDesde);
                await AnotarReembolsosDesfasados(response);
                return Ok(response);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1608 (incidencia 1607, Carlos 04/12/26): «Entregar ahora» una nota de ENTREGA que se da en mano (la tienda), sin
        /// picking ni packing. En un paso: la fecha de entrega de hoy a sus líneas en curso (el núcleo de
        /// <see cref="GestorFechaEntregaNotas.PonerFecha"/>) y el proceso de la nota de siempre (<see cref="FacturarPedido"/> con la nota
        /// sin packing: estado −2 y baja del stock de lo ya facturado). La fecha no se guarda aparte: va en el mismo SaveChanges que
        /// el proceso de la nota (<see cref="ServicioNotasEntrega"/>), así que si no se procesa, la nota se queda como estaba.
        /// </summary>
        /// <remarks>Mismos permisos que FacturarPedido. 400 de usted con el motivo si no se puede (<see cref="ReglaEntregarNotaAhora"/>)
        /// o si el proceso falla; 200 con la respuesta de FacturarPedido. No imprime: Nesto imprime la nota después.</remarks>
        [HttpPost]
        [Route("~/api/PedidosVenta/{empresa}/{nota:int}/EntregarAhora")]
        public async Task<IHttpActionResult> EntregarNotaAhora(string empresa, int nota)
        {
            if (nota <= 0)
                return BadRequest("Hay que indicar la nota de entrega.");

            if (!TienePermisosFacturarPedido())
                return StatusCode(HttpStatusCode.Forbidden);

            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();

            string empresaNota = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            try
            {
                string motivo = await GuardiaNotas.MotivoNoEntregarAhora(empresaNota, nota);
                if (!string.IsNullOrWhiteSpace(motivo))
                    return BadRequest(motivo);

                // La misma búsqueda que FacturarPedido con la nota sin packing, con cualquier fecha (la nota nace a 31/12/2099).
                CabPedidoVta pedido = await servicioPedidos.ObtenerNotaEntregaSinPicking(empresaNota, nota, CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR);
                if (pedido == null)
                    return BadRequest($"La nota {nota} no tiene nada en curso que entregar.");

                DateTime hoy = Hoy();
                GestorFechaEntregaNotas.AplicarFecha(pedido,
                    (pedido.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(l => l.Estado == Constantes.EstadosLineaVenta.EN_CURSO).ToList(),
                    hoy, usuario);

                FacturarRutasResponseDTO response = await CrearGestor().FacturarRutas(new List<CabPedidoVta> { pedido }, usuario, hoy);
                if (response?.NotasEntrega?.Any(n => n.NumeroPedido == nota && n.NumeroLineas > 0) != true)
                {
                    return BadRequest(MensajeNoEntregada(nota, response));
                }
                return Ok(response);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// El 400 de «Entregar ahora» cuando la nota no se procesa. Incidencia 1629: si el mensaje ya es el de la nota (sin stock o la
        /// baja que falla, de <see cref="ReglaBajaStockNota"/>), va tal cual y sin los « | Inner: …» técnicos (esos van a ELMAH).
        /// </summary>
        internal static string MensajeNoEntregada(int nota, FacturarRutasResponseDTO response)
        {
            List<string> errores = (response?.PedidosConErrores ?? new List<PedidoConErrorDTO>())
                .Select(e => e.MensajeError).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
            string deLaNota = errores.FirstOrDefault(m => m.StartsWith($"No se puede dar por entregada la nota {nota}", StringComparison.Ordinal)
                || m.StartsWith($"No se ha podido dar de baja el stock de la nota {nota}", StringComparison.Ordinal));
            if (deLaNota != null)
            {
                int inner = deLaNota.IndexOf(" | Inner:", StringComparison.Ordinal);
                return inner > 0 ? deLaNota.Substring(0, inner) : deLaNota;
            }
            return $"No se ha podido dar por entregada la nota {nota}." + (errores.Any() ? " " + string.Join(" ", errores) : string.Empty);
        }

        /// <summary>
        /// Incidencia 1629 (10/12/26): termina una nota de entrega que se quedó A MEDIAS (líneas ya en nota de entrega, −2, con su baja
        /// de stock `_EntregFac` pendiente en PreExtrProducto y sin apunte en ExtractoProducto), como la de «Entregar ahora» del 10/12/26
        /// cuando prdExtrProducto falló después de guardar. Por defecto ENSAYO (no cambia nada: dice qué daría de baja y el stock que hay).
        /// Solo las bajas de ESA nota (su traspaso; lo demás del diario se aparta), stock comprobado antes y el único punto de llamada a
        /// prdExtrProducto, en una transacción; nunca duplica: si una línea ya tiene su apunte en el extracto, 409 y no se toca nada.
        /// Idempotente: la segunda llamada responde NadaPendiente. Rastro en Modificaciones («NotaEntregaTerminada»).
        /// </summary>
        /// <remarks>Mismos permisos que FacturarPedido y «Entregar ahora». 200 <see cref="TerminarNotaEntregaDTO"/>; 400 sin stock (de usted:
        /// «reciba antes la reposición») o si el procedimiento falla (sin cambiar nada); 409 si la nota no está a medias de la forma esperada.</remarks>
        [HttpPost]
        [Route("~/api/PedidosVenta/{empresa}/{nota:int}/TerminarEntrega")]
        public async Task<IHttpActionResult> TerminarEntregaNota(string empresa, int nota, bool ensayo = true)
        {
            if (nota <= 0)
                return BadRequest("Hay que indicar la nota de entrega.");

            if (!TienePermisosFacturarPedido())
                return StatusCode(HttpStatusCode.Forbidden);

            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();

            string empresaNota = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            try
            {
                return Ok(await CrearTerminarNota().Terminar(empresaNota, nota, ensayo, usuario));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return Content(ex.StatusCode == 0 ? HttpStatusCode.BadRequest : ex.StatusCode, ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"Incidencia 1629: no se ha podido terminar la nota {nota}: {ex.Message}", ex));
                // El mensaje ya es de usted (ReglaBajaStockNota.MensajeFalloBaja) y nada ha cambiado
                return BadRequest(ex.Message);
            }
        }

        /// <summary>Incidencia 1629: el servicio que termina una nota a medias (se sustituye en los tests).</summary>
        internal Func<IServicioTerminarNotaEntrega> CrearTerminarNota
        {
            get => crearTerminarNota ?? (() => new ServicioTerminarNotaEntrega(db));
            set => crearTerminarNota = value;
        }
        private Func<IServicioTerminarNotaEntrega> crearTerminarNota;

        /// <summary>NestoAPI#828: los pasos del papel del packing (usuario, saltar el packing). Se sustituyen en los tests.</summary>
        internal Func<System.Security.Principal.IPrincipal, bool, IPasosDocumentosEnPapel> CrearPasosPapel { get; set; }
            = (usuario, saltarPacking) => new PasosDocumentosEnPapelApi(usuario, saltarPacking);

        /// <summary>
        /// NestoAPI#828 (S5): «Facturar al imprimir etiqueta» de Agencias de Nesto, con EL MISMO núcleo que F8 en Ariadna
        /// (<see cref="DocumentosEnPapelDelEnvio"/>, estrategia «Nesto imprime en local»): factura el pedido del envío como
        /// FacturarPedido (también la ruta propia, como antes del #828: Carlos 10/11/26), deja cada documento en papel marcado «Pendiente» y lo
        /// devuelve con su PDF para que Nesto lo imprima y lo confirme (POST DocumentosEnPapel/Impresion). Si ya estaba facturado y su
        /// papel pendiente (Nesto no llegó a imprimirlo), lo devuelve otra vez sin volver a facturar.
        /// </summary>
        /// <remarks>Mismos permisos que FacturarPedido. 200 <see cref="FacturarEtiquetaResponseDTO"/> (la respuesta de FacturarPedido
        /// con DocumentosEnPapel y AvisosPapel).</remarks>
        [HttpPost]
        [Route("FacturarEtiqueta")]
        public async Task<IHttpActionResult> FacturarEtiqueta([FromBody] FacturarEtiquetaRequestDTO request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Empresa) || request.Pedido <= 0)
                return BadRequest("Hay que indicar la empresa y el pedido");

            if (!TienePermisosFacturarPedido())
                return StatusCode(HttpStatusCode.Forbidden);

            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();

            IPasosDocumentosEnPapel pasos = CrearPasosPapel(User, request.SaltarPacking);
            try
            {
                ResultadoDocumentosEnPapel papel = await new DocumentosEnPapelDelEnvio(pasos, new ImpresoraPapelPackingLocal()).Procesar(new PeticionDocumentosEnPapel
                {
                    Empresa = request.Empresa.Trim(),
                    Pedidos = new System.Collections.Generic.List<int> { request.Pedido },
                    Envio = request.Envio,
                    Usuario = usuario
                });
                return Ok(FacturarEtiquetaResponseDTO.De(papel));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
            finally
            {
                (pasos as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// NestoAPI#828 (S5): Nesto dice si ha impreso en local un documento en papel de la etiqueta (Impreso true) o no (false, con el
        /// motivo): la marca queda «Impreso» (Facturar rutas lo cuenta) o «Pendiente» (repetir la etiqueta lo devuelve otra vez).
        /// 204; 400 sin pedido o documento, o si el documento no es del papel del packing de ese pedido (no tiene su marca). Mismos
        /// permisos que FacturarPedido.
        /// </summary>
        [HttpPost]
        [Route("DocumentosEnPapel/Impresion")]
        public async Task<IHttpActionResult> ImpresionDocumentoEnPapel([FromBody] ImpresionDocumentoEnPapelDTO impresion)
        {
            if (impresion == null || impresion.Pedido <= 0 || string.IsNullOrWhiteSpace(impresion.Documento))
                return BadRequest("Hay que indicar el pedido y el documento");

            if (!TienePermisosFacturarPedido())
                return StatusCode(HttpStatusCode.Forbidden);

            IPasosDocumentosEnPapel pasos = CrearPasosPapel(User, false);
            try
            {
                if (!await new DocumentosEnPapelDelEnvio(pasos, new ImpresoraPapelPackingLocal()).MarcarImpresionLocal(impresion))
                {
                    return BadRequest($"El documento {impresion.Documento.Trim()} no es del papel del packing del pedido {impresion.Pedido}.");
                }
                return StatusCode(HttpStatusCode.NoContent);
            }
            finally
            {
                (pasos as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// NestoAPI#195 (Fase 3): agrupa y factura los pedidos que comparten P.O. (Purchase Order)
        /// con MantenerJunto cuyos grupos están completos (todas las líneas en albarán), para la
        /// empresa por defecto. Cada grupo se convierte en UNA factura con el deudor del cliente
        /// principal, conservando el P.O. y las direcciones de entrega por línea.
        /// </summary>
        /// <returns>Facturas creadas y grupos que fallaron (cada grupo se procesa aislado)</returns>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Almacén o Dirección
        ///
        /// Endpoint dedicado y a demanda, separado del batch de FacturarRutas: permite verificar
        /// la agrupación por PO de forma controlada antes de automatizarla. El gate de
        /// PuedeFacturarPedido ya impide que FacturarRutas facture pedidos con hermanos de PO
        /// incompletos; este endpoint procesa los grupos que ya están listos.
        /// </remarks>
        [HttpPost]
        [Route("AgruparPorPO")]
        public async Task<IHttpActionResult> AgruparPorPO()
        {
            // Validar autorización (Almacén o Dirección)
            if (!TienePermisosFacturacion())
                return StatusCode(HttpStatusCode.Forbidden);

            try
            {
                string usuario = ObtenerUsuarioActual();
                if (string.IsNullOrEmpty(usuario))
                    return Unauthorized();

                ResultadoAgrupacionPO resultado = await servicioAgruparPorPO.EvaluarYProcesar(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);

                return Ok(resultado);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// NestoAPI#727: facturación de FIN DE MES (lo que hacían prdAgruparAlbaranesVta y el Nesto viejo). Para cada cliente
        /// con pedidos de periodo FDM sin P.O., reúne en un pedido los albaranes hasta la fecha de corte y lo factura.
        /// Sugerencia 1522 (30/11/26): por defecto UNA FACTURA POR CONTACTO; los clientes marcados para juntar (PUT
        /// FinDeMes/Clientes/{cliente}) reúnen todos sus contactos en el del cliente principal. Los pedidos con P.O. no entran
        /// (van por AgruparPorPO). Un error en un grupo no para a los demás.
        /// </summary>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Administración, Facturación, Dirección o Informática. Detrás de Facturacion:FinDeMesPorApi (apagado: 400).
        /// Body: { Empresa, FechaCorte (yyyy-MM-dd; por defecto HOY: entran todos los albaranes, no puede haberlos con fecha futura), Cliente?, Contacto?,
        /// ClientesExcluidos? (lista), GruposConfirmados? ([{Clave, Huella}] de la vista previa), PlazoLegalAceptado? (claves de los
        /// grupos que superan los 60 días desde la entrega, Ley 3/2004, y se aceptan; sin aceptar → Saltados con Codigo
        /// PLAZO_LEGAL_SIN_ACEPTAR), FacturarLoServidoDe? (novedad 1811: pedidos «Al completar» de los que se decide facturar lo servido) }. Las facturas por encima del plazo legal se avisan a Administración (correo y campana).
        /// </remarks>
        [HttpPost]
        [Route("FinDeMes")]
        public async Task<IHttpActionResult> FacturarFinDeMes([FromBody] FacturarFinDeMesRequestDTO request)
        {
            IHttpActionResult error = ValidarFinDeMes(request, true, out OpcionesFinDeMes opciones);
            if (error != null)
                return error;

            try
            {
                string usuario = ObtenerUsuarioActual();
                if (string.IsNullOrEmpty(usuario))
                    return Unauthorized();

                ResultadoFacturacionFinDeMes resultado = await servicioFinDeMes.Facturar(opciones, usuario);
                return Ok(resultado);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1522 (Alfredo, 30/11/26): VISTA PREVIA del fin de mes, SIN escribir nada: por cliente y contacto (según
        /// cada cliente junte o no sus contactos), los pedidos y albaranes que se reunirían, el destino, la base y el total,
        /// el IVA, la forma y plazos de pago y la dirección a la que saldría la factura, más los saltados con su motivo (P.O.,
        /// excluidos, P.O. obligatorio, sin IVA, albaranes posteriores) y los avisos. Es el MISMO código que la ejecución.
        /// Para facturar exactamente lo revisado, mandar a POST FinDeMes los mismos parámetros y GruposConfirmados = [{Clave, Huella}].
        /// </summary>
        /// <remarks>Mismos permisos, interruptor y body que POST FinDeMes (GruposConfirmados se ignora).</remarks>
        [HttpPost]
        [Route("FinDeMes/Previa")]
        public IHttpActionResult PreviaFinDeMes([FromBody] FacturarFinDeMesRequestDTO request)
        {
            IHttpActionResult error = ValidarFinDeMes(request, false, out OpcionesFinDeMes opciones);
            if (error != null)
                return error;

            try
            {
                return Ok(servicioFinDeMes.Previa(opciones));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1522: los clientes con la preferencia del fin de mes puesta (en un sentido o en otro). Los que no salen,
        /// una factura por contacto (por defecto).
        /// </summary>
        [HttpGet]
        [Route("FinDeMes/Clientes")]
        public async Task<IHttpActionResult> GetClientesFinDeMes(string empresa = null)
        {
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            try
            {
                return Ok(await PreferenciasFinDeMes.Listar(LimpiarEmpresa(empresa)));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1522: cómo factura el fin de mes a este cliente (JuntarContactos; PorDefecto = true si no tiene fila, que
        /// es una factura por contacto). 404 si el cliente no existe.
        /// </summary>
        [HttpGet]
        [Route("FinDeMes/Clientes/{cliente}")]
        public async Task<IHttpActionResult> GetClienteFinDeMes(string cliente, string empresa = null)
        {
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            string empresaLimpia = LimpiarEmpresa(empresa);
            string clienteLimpio = cliente?.Trim();
            if (string.IsNullOrEmpty(clienteLimpio) || ClientesQueNoExisten(empresaLimpia, new[] { clienteLimpio }).Any())
                return Content(HttpStatusCode.NotFound, $"No existe el cliente {clienteLimpio} en la empresa {empresaLimpia}.");
            try
            {
                return Ok(await PreferenciasFinDeMes.Leer(empresaLimpia, clienteLimpio));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Sugerencia 1522: cambia cómo factura el fin de mes a este cliente. Body: { Empresa?, JuntarContactos }. Devuelve la
        /// preferencia guardada. 404 si el cliente no existe; 400 si falta la tabla (Scripts/Issue1522_ClientesFinDeMes.sql).
        /// </summary>
        [HttpPut]
        [Route("FinDeMes/Clientes/{cliente}")]
        public async Task<IHttpActionResult> PutClienteFinDeMes(string cliente, [FromBody] ClienteFinDeMesRequestDTO request)
        {
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            if (request == null)
                return BadRequest("Falta el cuerpo: { Empresa, JuntarContactos }.");
            string empresaLimpia = LimpiarEmpresa(request.Empresa);
            string clienteLimpio = cliente?.Trim();
            if (string.IsNullOrEmpty(clienteLimpio) || ClientesQueNoExisten(empresaLimpia, new[] { clienteLimpio }).Any())
                return Content(HttpStatusCode.NotFound, $"No existe el cliente {clienteLimpio} en la empresa {empresaLimpia}.");
            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();
            try
            {
                await PreferenciasFinDeMes.Guardar(empresaLimpia, clienteLimpio, request.JuntarContactos, usuario);
                return Ok(await PreferenciasFinDeMes.Leer(empresaLimpia, clienteLimpio));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>Sugerencia 1522: la tabla dbo.ClientesFinDeMes (se fakea en los tests).</summary>
        internal IRepositorioClientesFinDeMes PreferenciasFinDeMes
        {
            get => preferenciasFinDeMes ?? (preferenciasFinDeMes = new RepositorioClientesFinDeMesSql());
            set => preferenciasFinDeMes = value;
        }
        private IRepositorioClientesFinDeMes preferenciasFinDeMes;

        private static string LimpiarEmpresa(string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        /// <summary>Los de la lista que no existen en Clientes de la empresa (recortados, sin repetir).</summary>
        private List<string> ClientesQueNoExisten(string empresa, IEnumerable<string> clientes)
        {
            List<string> buscados = clientes.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!buscados.Any())
                return new List<string>();
            var existentes = new HashSet<string>(
                db.Clientes.Where(c => c.Empresa == empresa && buscados.Contains(c.Nº_Cliente)).Select(c => c.Nº_Cliente).Distinct().ToList()
                    .Select(c => (c ?? string.Empty).Trim()),
                StringComparer.OrdinalIgnoreCase);
            return buscados.Where(c => !existentes.Contains(c)).ToList();
        }

        /// <summary>Permisos, interruptor y parámetros del fin de mes (comunes a la ejecución y a la vista previa).</summary>
        private IHttpActionResult ValidarFinDeMes(FacturarFinDeMesRequestDTO request, bool facturar, out OpcionesFinDeMes opciones)
        {
            opciones = null;
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);

            if (!FinDeMesPorApi())
                return BadRequest(InterruptorFinDeMesPorApi.MOTIVO_APAGADO);

            request = request ?? new FacturarFinDeMesRequestDTO();
            string empresa = LimpiarEmpresa(request.Empresa);
            string cliente = string.IsNullOrWhiteSpace(request.Cliente) ? null : request.Cliente.Trim();
            string contacto = string.IsNullOrWhiteSpace(request.Contacto) ? null : request.Contacto.Trim();
            if (contacto != null && cliente == null)
                return BadRequest("Para facturar un solo contacto indique también el cliente.");

            string errorFecha = LeerFechaCorte(request.FechaCorte, out DateTime fechaCorte);
            if (errorFecha != null)
                return BadRequest(errorFecha);

            // Sugerencia 1522: excluidos, todos los que no existen en una sola respuesta.
            List<string> excluidos = (request.ClientesExcluidos ?? new List<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (excluidos.Any())
            {
                List<string> noExisten = ClientesQueNoExisten(empresa, excluidos);
                if (noExisten.Any())
                    return BadRequest(noExisten.Count == 1
                        ? $"El cliente excluido {noExisten[0]} no existe en la empresa {empresa}."
                        : $"Los clientes excluidos {string.Join(", ", noExisten)} no existen en la empresa {empresa}.");
            }

            if (facturar && request.GruposConfirmados != null
                && !request.GruposConfirmados.Any(g => g != null && !string.IsNullOrWhiteSpace(g.Clave)))
                return BadRequest("No ha confirmado ningún grupo de la vista previa: no hay nada que facturar.");

            opciones = new OpcionesFinDeMes
            {
                Empresa = empresa,
                FechaCorte = fechaCorte.Date,
                Cliente = cliente,
                Contacto = contacto,
                ClientesExcluidos = excluidos,
                GruposConfirmados = facturar ? request.GruposConfirmados : null,
                // Carlos 01/12/26: solo cuenta con GruposConfirmados (el servicio lo ignora sin ellos).
                PlazoLegalAceptado = facturar ? request.PlazoLegalAceptado : null,
                FacturarLoServidoDe = request.FacturarLoServidoDe
            };
            return null;
        }

        // ----- Novedad 1811 (Carlos 30/12/26): pedidos «Al completar» sin completar, con límite de tiempo -----

        /// <summary>La tabla dbo.FinDeMesAlCompletarValidaciones (se fakea en los tests).</summary>
        internal IRepositorioAlCompletarFinDeMes ValidacionesAlCompletar
        {
            get => validacionesAlCompletar ?? (validacionesAlCompletar = new RepositorioAlCompletarFinDeMesSql());
            set => validacionesAlCompletar = value;
        }
        private IRepositorioAlCompletarFinDeMes validacionesAlCompletar;

        /// <summary>
        /// Novedad 1811: valida que un pedido «Al completar el pedido» en su SEGUNDO cierre sin completarse se quede otro mes sin facturar. Vale
        /// solo para ese cierre y queda quién y cuándo. Body opcional { Cierre (yyyy-MM, AlCompletar.Cierre de la previa) }. Devuelve el pedido
        /// como en AlCompletar.Pedidos. Permisos del fin de mes. 404 si no existe; 409 AL_COMPLETAR_YA_SE_FACTURA (tercer cierre o más),
        /// AL_COMPLETAR_NO_HACE_FALTA (el primero), AL_COMPLETAR_NO_ESTA_SIN_COMPLETAR o AL_COMPLETAR_LIMITE_NO_APLICA; 503 AL_COMPLETAR_SIN_TABLA.
        /// </summary>
        [HttpPut]
        [Route("FinDeMes/AlCompletar/{empresa}/{pedido:int}/SeQuedaOtroMes")]
        public async Task<IHttpActionResult> PutSeQuedaOtroMes(string empresa, int pedido, [FromBody] SeQuedaOtroMesRequestDTO request)
        {
            IHttpActionResult error = ValidarAlCompletar(request?.Cierre, out DateTime cierre, out string usuario);
            if (error != null)
                return error;
            return Ok(await new ServicioAlCompletarFinDeMes(db, ValidacionesAlCompletar, Hoy).SeQuedaOtroMes(LimpiarEmpresa(empresa), pedido, cierre, usuario).ConfigureAwait(true));
        }

        /// <summary>Novedad 1811: quita esa validación (vuelve a estar pendiente de decidir). ?cierre=yyyy-MM. 404 si no la tenía; 503 sin la tabla.</summary>
        [HttpDelete]
        [Route("FinDeMes/AlCompletar/{empresa}/{pedido:int}/SeQuedaOtroMes")]
        public async Task<IHttpActionResult> DeleteSeQuedaOtroMes(string empresa, int pedido, string cierre = null)
        {
            IHttpActionResult error = ValidarAlCompletar(cierre, out DateTime mes, out string usuario);
            if (error != null)
                return error;
            await new ServicioAlCompletarFinDeMes(db, ValidacionesAlCompletar, Hoy).Quitar(LimpiarEmpresa(empresa), pedido, mes, usuario).ConfigureAwait(true);
            return Ok($"El pedido {pedido} vuelve a estar pendiente de decidir en el cierre de {ReglaRetencionFinDeMes.NombreMes(mes)}.");
        }

        private IHttpActionResult ValidarAlCompletar(string textoCierre, out DateTime cierre, out string usuario)
        {
            cierre = default(DateTime);
            usuario = null;
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            string errorMes = LeerMes(textoCierre, ReglaAlCompletarConLimite.CierreDe(Hoy().Date), out cierre);
            if (errorMes != null)
                return BadRequest(errorMes);
            usuario = ObtenerUsuarioActual();
            return string.IsNullOrEmpty(usuario) ? Unauthorized() : null;
        }

        // ----- Carlos 01/12/26: retenciones del fin de mes (tope el día 15 del mes siguiente) y albaranes del mes anterior sin facturar -----

        /// <summary>La tabla dbo.RetencionesFinDeMes (se fakea en los tests).</summary>
        internal IRepositorioRetencionesFinDeMes RetencionesFinDeMes
        {
            get => retencionesFinDeMes ?? (retencionesFinDeMes = new RepositorioRetencionesFinDeMesSql());
            set => retencionesFinDeMes = value;
        }
        private IRepositorioRetencionesFinDeMes retencionesFinDeMes;

        /// <summary>Los albaranes sin facturar de un mes (lee del db del controller; se fakea en los tests).</summary>
        internal ILectorAlbaranesSinFacturar LectorAlbaranesSinFacturar
        {
            get => lectorAlbaranesSinFacturar ?? (lectorAlbaranesSinFacturar = new LectorAlbaranesSinFacturarEf(db));
            set => lectorAlbaranesSinFacturar = value;
        }
        private ILectorAlbaranesSinFacturar lectorAlbaranesSinFacturar;

        /// <summary>El vendedor del usuario (claim «Vendedor» o ParametrosUsuario), como Nesto#458. Se fakea en los tests.</summary>
        internal Func<string> VendedorDelUsuario { get; set; }

        /// <summary>El equipo de un vendedor (EquiposVenta a hoy; vacío si no es jefe). Se fakea en los tests.</summary>
        internal Func<string, string, Task<List<string>>> EquipoDelVendedor { get; set; } =
            (empresa, vendedor) => new Infraestructure.Vendedores.ServicioVendedores().VendedoresEquipoString(empresa, vendedor);

        private ConsultaAlbaranesSinFacturar ConsultaAlbaranes() => new ConsultaAlbaranesSinFacturar(LectorAlbaranesSinFacturar, RetencionesFinDeMes);

        /// <summary>
        /// Carlos 01/12/26: las retenciones vivas del fin de mes de un mes (por defecto: hasta el día 15, el mes anterior; después, el
        /// actual), cada una con los albaranes de ese mes que el cliente tiene sin facturar (número, fecha, pedido, base), su FechaTope
        /// (día 15 del mes siguiente) y los días que quedan. mes = yyyy-MM (o yyyy-MM-dd). Permisos: los del fin de mes o tener vendedor.
        /// </summary>
        [HttpGet]
        [Route("FinDeMes/Retenciones")]
        public IHttpActionResult GetRetencionesFinDeMes(string empresa = null, string mes = null)
        {
            if (!TienePermisosFinDeMes() && string.IsNullOrWhiteSpace(LeerVendedorDelUsuario()))
                return StatusCode(HttpStatusCode.Forbidden);
            DateTime hoy = Hoy().Date;
            string errorMes = LeerMes(mes, ReglaRetencionFinDeMes.MesPorDefecto(hoy), out DateTime primero);
            if (errorMes != null)
                return BadRequest(errorMes);
            try
            {
                return Ok(ConsultaAlbaranes().Retenciones(LimpiarEmpresa(empresa), primero, hoy));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Carlos 01/12/26: retiene (o cambia el motivo de) los albaranes de un mes de un cliente: el fin de mes no lo factura (en Saltados
        /// con «Retenido por X hasta el DD/MM: motivo» y en Retenidos de la previa). Body: { Empresa?, Mes? (yyyy-MM; por defecto como el
        /// GET), Motivo }. Tope: el día 15 del mes siguiente (pasado, 400). Quién: Facturación, Administración, Dirección, Informática, el
        /// vendedor del cliente (de alguno de sus contactos) o su jefe de ventas. 404 si el cliente no existe; 400 si falta la tabla.
        /// Devuelve la retención con sus albaranes.
        /// </summary>
        [HttpPut]
        [Route("FinDeMes/Retenciones/{cliente}")]
        public async Task<IHttpActionResult> PutRetencionFinDeMes(string cliente, [FromBody] RetencionFinDeMesRequestDTO request)
        {
            if (request == null)
                return BadRequest("Falta el cuerpo: { Empresa, Mes, Motivo }.");
            string empresaLimpia = LimpiarEmpresa(request.Empresa);
            string clienteLimpio = cliente?.Trim();
            DateTime hoy = Hoy().Date;
            string errorMes = LeerMes(request.Mes, ReglaRetencionFinDeMes.MesPorDefecto(hoy), out DateTime primero);
            if (errorMes != null)
                return BadRequest(errorMes);
            IHttpActionResult denegado = await ComprobarPermisoRetencion(empresaLimpia, clienteLimpio).ConfigureAwait(true);
            if (denegado != null)
                return denegado;
            string noSePuede = ReglaRetencionFinDeMes.MotivoNoSePuedeRetener(hoy, primero, request.Motivo);
            if (noSePuede != null)
                return BadRequest(noSePuede);
            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();
            try
            {
                await RetencionesFinDeMes.Guardar(empresaLimpia, clienteLimpio, primero, request.Motivo.Trim(), usuario).ConfigureAwait(true);
                return Ok(ConsultaAlbaranes().Retenciones(empresaLimpia, primero, hoy)
                    .FirstOrDefault(r => string.Equals(r.Cliente, clienteLimpio, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Carlos 01/12/26: levanta la retención del cliente para ese mes (el siguiente fin de mes lo factura). Mismos permisos que el PUT.
        /// 404 si no había ninguna viva.
        /// </summary>
        [HttpDelete]
        [Route("FinDeMes/Retenciones/{cliente}")]
        public async Task<IHttpActionResult> DeleteRetencionFinDeMes(string cliente, string empresa = null, string mes = null)
        {
            string empresaLimpia = LimpiarEmpresa(empresa);
            string clienteLimpio = cliente?.Trim();
            DateTime hoy = Hoy().Date;
            string errorMes = LeerMes(mes, ReglaRetencionFinDeMes.MesPorDefecto(hoy), out DateTime primero);
            if (errorMes != null)
                return BadRequest(errorMes);
            IHttpActionResult denegado = await ComprobarPermisoRetencion(empresaLimpia, clienteLimpio).ConfigureAwait(true);
            if (denegado != null)
                return denegado;
            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();
            try
            {
                bool levantada = await RetencionesFinDeMes.Levantar(empresaLimpia, clienteLimpio, primero, usuario).ConfigureAwait(true);
                if (!levantada)
                    return Content(HttpStatusCode.NotFound, $"El cliente {clienteLimpio} no tenía retenidos los albaranes de {ReglaRetencionFinDeMes.NombreMes(primero)}.");
                return Ok($"Levantada la retención del cliente {clienteLimpio} ({ReglaRetencionFinDeMes.NombreMes(primero)}): entrará en el próximo fin de mes.");
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Carlos 01/12/26: lo mismo que el aviso diario del 8 al 15, cuando se quiera: los albaranes de un mes (por defecto, el anterior)
        /// que siguen sin facturar, separando retenidos (con quién y por qué) y no retenidos, y aparte los de 0 €, con la FechaTope y los
        /// días que quedan. empresa vacía = la 1 y la 3. Solo lectura. Permisos del fin de mes.
        /// </summary>
        [HttpGet]
        [Route("AlbaranesMesAnteriorSinFacturar")]
        public IHttpActionResult GetAlbaranesMesAnteriorSinFacturar(string empresa = null, string mes = null)
        {
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            DateTime hoy = Hoy().Date;
            string errorMes = LeerMes(mes, ReglaRetencionFinDeMes.MesAnterior(hoy), out DateTime primero);
            if (errorMes != null)
                return BadRequest(errorMes);
            try
            {
                IEnumerable<string> empresas = string.IsNullOrWhiteSpace(empresa) ? ConsultaAlbaranesSinFacturar.EMPRESAS_AVISO : new[] { empresa.Trim() };
                return Ok(ConsultaAlbaranes().Informe(empresas, primero, hoy));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>El mes (yyyy-MM o yyyy-MM-dd; vacío = el de por defecto), como primer día. Devuelve el error o null.</summary>
        private static string LeerMes(string texto, DateTime porDefecto, out DateTime primero)
        {
            primero = ReglaRetencionFinDeMes.PrimerDiaDelMes(porDefecto);
            if (string.IsNullOrWhiteSpace(texto))
                return null;
            if (DateTime.TryParseExact(texto.Trim(), new[] { "yyyy-MM", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime leido))
            {
                primero = ReglaRetencionFinDeMes.PrimerDiaDelMes(leido);
                return null;
            }
            return $"El mes «{texto}» no es válido: use el formato yyyy-MM.";
        }

        private string LeerVendedorDelUsuario()
        {
            try
            {
                return VendedorDelUsuario != null
                    ? VendedorDelUsuario()
                    : Infraestructure.Clientes.ValidadorCambioClienteComercial.VendedorDelUsuario(User, new Infraestructure.Seguridad.ServicioUsuarioVendedor());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, retenciones] No se ha podido leer el vendedor del usuario: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>404 si el cliente no existe; 403 si el usuario no puede retenerlo (<see cref="ReglaRetencionFinDeMes.PuedeRetener"/>).</summary>
        private async Task<IHttpActionResult> ComprobarPermisoRetencion(string empresa, string cliente)
        {
            if (string.IsNullOrEmpty(cliente))
                return Content(HttpStatusCode.NotFound, "Falta el cliente.");
            List<string> vendedoresCliente = db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente).Select(c => c.Vendedor).ToList();
            if (!vendedoresCliente.Any())
                return Content(HttpStatusCode.NotFound, $"No existe el cliente {cliente} en la empresa {empresa}.");
            if (TienePermisosFinDeMes())
                return null;
            string vendedor = LeerVendedorDelUsuario();
            List<string> equipo = new List<string>();
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                try
                {
                    equipo = await EquipoDelVendedor(empresa, vendedor.Trim()).ConfigureAwait(true) ?? new List<string>();
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Fin de mes, retenciones] No se ha podido leer el equipo de {vendedor}: {ex.Message}", ex));
                }
            }
            return ReglaRetencionFinDeMes.PuedeRetener(false, vendedor, equipo, vendedoresCliente)
                ? null
                : Content(HttpStatusCode.Forbidden, $"Solo pueden retener los albaranes del cliente {cliente} Facturación, Administración, Dirección, su vendedor o su jefe de ventas.");
        }

        /// <summary>La fecha de corte del fin de mes (yyyy-MM-dd; vacía = hoy). Devuelve el error o null.</summary>
        private string LeerFechaCorte(string texto, out DateTime fechaCorte)
        {
            DateTime hoy = Hoy().Date;
            if (string.IsNullOrWhiteSpace(texto))
            {
                // Carlos 30/10/26: el fin de mes se hace el último día laborable y entran TODOS los albaranes (no puede
                // haberlos con fecha futura). Antes era el último día del mes anterior y había que cambiarlo a mano.
                fechaCorte = hoy;
            }
            else if (!DateTime.TryParseExact(texto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fechaCorte))
            {
                return $"La fecha de corte «{texto}» no es válida: use el formato yyyy-MM-dd.";
            }
            if (fechaCorte.Date > hoy)
                return $"La fecha de corte ({fechaCorte:dd/MM/yyyy}) no puede ser posterior a hoy.";
            fechaCorte = fechaCorte.Date;
            return null;
        }

        /// <summary>
        /// Carlos 01/12/26 (Facturación): cambia la forma y los plazos de pago de TODOS los pedidos de un grupo de la vista previa,
        /// para que la factura salga con ellos sea cual sea el destino (o, con Ensayo, dice cómo quedaría, sobre todo el PlazoLegal).
        /// Body: { Empresa?, FechaCorte? (la de la previa), Clave, Huella, FormaPago? (null = no cambia), PlazosPago, Ensayo }.
        /// Devuelve { Ensayo, Grupo (como en la previa, con Huella nueva y PlazoLegal), Pedidos [{Pedido, FormaPagoAnterior,
        /// PlazosPagoAnterior, PrimerVencimientoAnterior, FormaPago, PlazosPago, PrimerVencimiento, CccCambiada}], Avisos }.
        /// 400: forma o plazos que no existen, forma que exige CCC y un pedido sin él (ni en la ficha), vencimientos a mano.
        /// 409: el grupo ha cambiado desde la previa (huella) o ya no está. Mismos permisos e interruptor que el fin de mes.
        /// </summary>
        [HttpPut]
        [Route("FinDeMes/Grupos/Plazos")]
        public IHttpActionResult PutPlazosGrupoFinDeMes([FromBody] CambiarPlazosGrupoFinDeMesRequestDTO request)
        {
            if (!TienePermisosFinDeMes())
                return StatusCode(HttpStatusCode.Forbidden);
            if (!FinDeMesPorApi())
                return BadRequest(InterruptorFinDeMesPorApi.MOTIVO_APAGADO);
            if (request == null || string.IsNullOrWhiteSpace(request.Clave) || string.IsNullOrWhiteSpace(request.PlazosPago))
                return BadRequest("Falta el cuerpo: { Empresa, FechaCorte, Clave, Huella, FormaPago, PlazosPago, Ensayo } (Clave y PlazosPago obligatorios).");
            string errorFecha = LeerFechaCorte(request.FechaCorte, out DateTime fechaCorte);
            if (errorFecha != null)
                return BadRequest(errorFecha);
            string usuario = ObtenerUsuarioActual();
            if (string.IsNullOrEmpty(usuario))
                return Unauthorized();
            try
            {
                return Ok(servicioFinDeMes.CambiarPlazosGrupo(new OpcionesCambioPlazosFinDeMes
                {
                    Empresa = LimpiarEmpresa(request.Empresa),
                    FechaCorte = fechaCorte,
                    Clave = request.Clave.Trim(),
                    Huella = request.Huella?.Trim(),
                    FormaPago = string.IsNullOrWhiteSpace(request.FormaPago) ? null : request.FormaPago.Trim(),
                    PlazosPago = request.PlazosPago.Trim(),
                    Ensayo = request.Ensayo
                }, usuario));
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return Content(ex.StatusCode == 0 ? HttpStatusCode.BadRequest : ex.StatusCode, ex.Message);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex);
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Genera un preview (simulación) de facturación de rutas SIN crear nada en la BD.
        /// Muestra qué albaranes, facturas y notas de entrega se crearían, con sus importes.
        /// Útil para validar contra el sistema legacy antes de facturar.
        /// </summary>
        /// <param name="request">Parámetros de facturación (tipo ruta, fecha desde)</param>
        /// <returns>Preview con contadores, bases imponibles y muestra de pedidos</returns>
        /// <remarks>
        /// PERMISOS REQUERIDOS: Almacén o Dirección
        ///
        /// PROCESO:
        /// 1. Obtiene pedidos que cumplen criterios (MISMA lógica que Facturar)
        /// 2. Para cada pedido:
        ///    - Calcula si se crearía albarán, factura o nota de entrega
        ///    - Acumula base imponible de cada tipo
        /// 3. Retorna resumen SIN tocar la BD
        ///
        /// USO: Comparar contra sistema legacy para validar antes de facturar.
        /// </remarks>
        [HttpPost]
        [Route("Preview")]
        public async Task<IHttpActionResult> PreviewFacturarRutas([FromBody] FacturarRutasRequestDTO request)
        {
            // Validar request
            if (request == null)
                return BadRequest("Request no puede ser null");

            // Validar autorización (Almacén o Dirección)
            if (!TienePermisosFacturacion())
                return StatusCode(HttpStatusCode.Forbidden);

            try
            {
                // 1. Obtener pedidos (misma lógica que Facturar)
                var fechaDesde = request.FechaEntregaDesde ?? DateTime.Today;
                var pedidos = await servicioPedidos.ObtenerPedidosParaFacturar(
                    request.TipoRuta,
                    fechaDesde);

                // Si no hay pedidos, retornar preview vacío
                if (!pedidos.Any())
                {
                    return Ok(new PreviewFacturacionRutasResponseDTO());
                }

                // 2. Generar preview (NO crea nada)
                // IMPORTANTE: Pasar el db a TODOS los servicios para consistencia con FacturarRutas
                var servicioAlbaranes = new ServicioAlbaranesVenta(db);
                var servicioFacturas = new ServicioFacturas(db);
                var gestorFacturas = new GestorFacturas(servicioFacturas);
                var servicioTraspaso = new ServicioTraspasoEmpresa(db);
                var servicioNotasEntrega = new ServicioNotasEntrega(db);
                var servicioExtractoRuta = new ServicioExtractoRuta(db);

                var gestor = new GestorFacturacionRutas(
                    db,
                    servicioAlbaranes,
                    servicioFacturas,
                    gestorFacturas,
                    servicioTraspaso,
                    servicioNotasEntrega,
                    servicioExtractoRuta
                );

                var preview = gestor.PreviewFacturarRutas(pedidos, fechaDesde);

                return Ok(preview);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(ex); // 28/09/26: InternalServerError se salta el GlobalExceptionFilter
                return InternalServerError(ex);
            }
        }

        /// <summary>
        /// Facturar UN pedido (FacturarPedido): los grupos que pueden facturar desde el detalle del pedido
        /// en Nesto, más Dirección.
        /// </summary>
        private bool TienePermisosFacturarPedido()
        {
            var user = User as ClaimsPrincipal;
            if (user == null)
                return false;

            return TienePermisosFacturacion() ||
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS) ||
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION);
        }

        /// <summary>
        /// NestoAPI#727: el fin de mes es cosa de Administración (más Dirección e Informática).
        /// </summary>
        private bool TienePermisosFinDeMes()
        {
            var user = User as ClaimsPrincipal;
            if (user == null)
                return false;

            return user.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION) ||
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.FACTURACION) || // Carlos 30/10/26: Alfredo (Facturación) lanza el fin de mes
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) ||
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA);
        }

        /// <summary>
        /// Verifica si el usuario tiene permisos para facturar rutas.
        /// Requiere estar en grupo Almacén o Dirección.
        /// </summary>
        private bool TienePermisosFacturacion()
        {
            var user = User as ClaimsPrincipal;
            if (user == null)
                return false;

            // Usar IsInRoleSinDominio para comparar sin el prefijo del dominio (ej: NUEVAVISION\)
            return user.IsInRoleSinDominio(Constantes.GruposSeguridad.ALMACEN) ||
                   user.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION);
        }

        /// <summary>
        /// Obtiene el nombre del usuario autenticado desde los Claims CON DOMINIO (ej: NUEVAVISION\Carlos).
        /// Este método se usa para INSERT en tablas de auditoría (ExtractoRuta, PreExtrProducto, etc.)
        /// </summary>
        private string ObtenerUsuarioActual()
        {
            if (User?.Identity?.IsAuthenticated != true)
                return null;

            // Intentar obtener el nombre de usuario desde User.Identity.Name
            if (!string.IsNullOrEmpty(User.Identity.Name))
            {
                // Devolver el nombre completo CON dominio (ej: NUEVAVISION\Carlos). NestoAPI#823: y si viene sin dominio
                // (Ariadna/NestoApp) con gemelo, el de dominio: va al SP de facturar, que mira FechasPermitidas.
                return UsuarioAuditoriaHelper.Resolver(User, User.Identity.Name);
            }

            // Si no está en Identity.Name, buscar en claims
            var user = User as ClaimsPrincipal;
            if (user != null)
            {
                var nombreClaim = user.FindFirst(ClaimTypes.Name) ?? user.FindFirst("sub");
                if (nombreClaim != null)
                {
                    // Devolver el nombre completo CON dominio (ej: NUEVAVISION\Carlos)
                    return nombreClaim.Value;
                }
            }

            return null;
        }

        /// <summary>
        /// Extrae el usuario SIN dominio de un nombre completo (ej: "NUEVAVISION\Carlos" -> "Carlos").
        /// Este método se usa para SELECT en ParametrosUsuario y otras búsquedas.
        /// </summary>
        /// <param name="usuarioConDominio">Usuario con formato DOMINIO\Usuario</param>
        /// <returns>Usuario sin el prefijo del dominio</returns>
        private string ExtraerUsuarioSinDominio(string usuarioConDominio)
        {
            if (string.IsNullOrEmpty(usuarioConDominio))
                return usuarioConDominio;

            var index = usuarioConDominio.LastIndexOf('\\');
            return index >= 0 ? usuarioConDominio.Substring(index + 1) : usuarioConDominio;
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
