using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // NestoAPI#929 (épica Nesto#660, Carlos 17/12/26): facturar un pedido de compra que YA tiene albarán. Calca el albarán de un pedido
    // existente (AlbaranPedidoCompra.cs): ensayo por defecto, mismos permisos, todo o nada y la factura por el único camino que ya llama al
    // procedimiento (CreadorFacturaCompra → PedidosCompraService.CrearFactura → prdCrearFacturaCmp). Detalle en docs/claude/compras.md.

    /// <summary>Cuerpo de POST api/PedidosCompra/{empresa}/{pedido}/Factura.</summary>
    public class PeticionFacturaCompraDTO
    {
        /// <summary>Por defecto true: dice cómo quedaría la factura sin escribir nada.</summary>
        public bool Ensayo { get; set; } = true;
        /// <summary>El número de la factura del proveedor (obligatorio, como mucho 20 caracteres): se guarda en el pedido y lo copia la factura.</summary>
        public string NumeroFactura { get; set; }
        /// <summary>La fecha de la factura del proveedor. Null = hoy.</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Opcional: el total que espera quien llama (el del PDF). En el ensayo avisa; en la real, 409 TOTAL_NO_COINCIDE si no coincide.</summary>
        public decimal? TotalEsperado { get; set; }
        /// <summary>
        /// NestoAPI#939, opcional: el banco (Bancos.Número) por el que se paga la factura en este mismo paso, con <see cref="FechaApunte"/>. Sin él
        /// ni <see cref="LiquidarConOrden"/>, la factura queda como siempre. Excluyente con <see cref="LiquidarConOrden"/>.
        /// </summary>
        public string Banco { get; set; }
        /// <summary>NestoAPI#939: la fecha del apunte del banco (obligatoria con <see cref="Banco"/>); puede no ser la de la factura.</summary>
        public DateTime? FechaApunte { get; set; }
        /// <summary>
        /// NestoAPI#939, opcional: nº de orden de un movimiento del extracto del proveedor con importe pendiente. No se contabiliza otro pago: se
        /// liquida la factura con él, hasta donde llegue.
        /// </summary>
        public int? LiquidarConOrden { get; set; }
    }

    public class ResultadoFacturaCompraDTO
    {
        public bool Ensayo { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public string NumeroFactura { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>La factura creada (null en el ensayo).</summary>
        public int? Factura { get; set; }
        public int? Asiento { get; set; }
        public decimal ImporteFactura { get; set; }
        public PrevisualizacionFacturaCompraDTO Previsualizacion { get; set; }
        /// <summary>NestoAPI#939: lo pagado por banco o liquidado de verdad (null si no se pidió; en el ensayo, en <c>Previsualizacion.Pago</c>).</summary>
        public PagoFacturaCompraDTO Pago { get; set; }
        /// <summary>Líneas del pedido que aún no tienen albarán: no entran en la factura (informativo).</summary>
        public int LineasSinAlbaran { get; set; }
        public bool PuedeCrearse { get; set; }
        public string Mensaje { get; set; }
    }

    public class CabeceraPedidoCompraFactura
    {
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public string Iva { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public DateTime? PrimerVencimiento { get; set; }
        public string NumeroDocumentoProv { get; set; }
    }

    public class LineaPedidoCompraFactura
    {
        public int Id { get; set; }
        public string TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Grupo { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public short Estado { get; set; }
        public decimal BaseImponible { get; set; }
        /// <summary>Para el asiento como el procedimiento: el bruto a la cuenta de compras y los descuentos a sus cuentas.</summary>
        public decimal Bruto { get; set; }
        public decimal DescuentoProducto { get; set; }
        public decimal DescuentoProveedor { get; set; }
        public decimal DescuentoLinea { get; set; }
        public decimal DescuentoPP { get; set; }
        public decimal PorcentajeIrpf { get; set; }
        public string Iva { get; set; }
        public decimal PorcentajeIva { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
        public string Factura { get; set; }
    }

    /// <summary>LA REGLA (pura) de facturar un pedido de compra con albarán.</summary>
    public static class ReglaFacturaPedidoCompra
    {
        public const string CODIGO_PEDIDO_NO_EXISTE = ReglaAlbaranCompra.CODIGO_PEDIDO_NO_EXISTE;
        public const string CODIGO_PETICION = "PETICION_FACTURA_COMPRA_INVALIDA";
        public const string CODIGO_SIN_ALBARAN = "PEDIDO_SIN_LINEAS_ALBARANADAS";
        public const string CODIGO_YA_REGISTRADA = ReglaPrevisualizacionFacturaCompra.FACTURA_YA_REGISTRADA;
        public const string CODIGO_FECHA = ReglaPrevisualizacionFacturaCompra.FECHA_COMPRAS_CERRADA;
        public const string CODIGO_TOTAL = "TOTAL_NO_COINCIDE";
        public const string CODIGO_NO_CONTABILIZABLE = "FACTURA_COMPRA_NO_CONTABILIZABLE";
        public const int LONGITUD_NUMERO = 20;
        public const short ESTADO_ALBARAN = 2;

        public static string Validar(PeticionFacturaCompraDTO peticion)
        {
            string numero = ReglaPrevisualizacionFacturaCompra.Limpia(peticion?.NumeroFactura);
            if (numero == null)
            {
                return "Indique el número de la factura del proveedor.";
            }
            if (numero.Length > LONGITUD_NUMERO)
            {
                return $"El número de la factura del proveedor es demasiado largo: como mucho {LONGITUD_NUMERO} caracteres.";
            }
            return null;
        }

        /// <summary>Las que factura el procedimiento: con albarán (estado 2) y sin factura.</summary>
        public static List<LineaPedidoCompraFactura> Entran(IEnumerable<LineaPedidoCompraFactura> lineas)
            => (lineas ?? Enumerable.Empty<LineaPedidoCompraFactura>())
                .Where(l => l != null && l.Estado == ESTADO_ALBARAN && ReglaPrevisualizacionFacturaCompra.Limpia(l.Factura) == null).ToList();

        /// <summary>Las que aún no tienen albarán (estado menor que 2): se quedan pendientes.</summary>
        public static int SinAlbaran(IEnumerable<LineaPedidoCompraFactura> lineas)
            => (lineas ?? Enumerable.Empty<LineaPedidoCompraFactura>()).Count(l => l != null && l.Estado >= -1 && l.Estado < ESTADO_ALBARAN);

        public static EntradaPrevisualizacionFacturaCompra Entrada(string empresa, CabeceraPedidoCompraFactura cabecera, IEnumerable<LineaPedidoCompraFactura> entran,
            string numero, DateTime fecha, decimal? totalEsperado)
            => new EntradaPrevisualizacionFacturaCompra
            {
                Empresa = empresa,
                Pedido = cabecera.Pedido,
                Proveedor = cabecera.Proveedor,
                FacturaProveedor = numero,
                Fecha = fecha,
                FormaPago = cabecera.FormaPago,
                Plazo = cabecera.PlazosPago,
                PrimerVencimiento = cabecera.PrimerVencimiento,
                TotalEsperado = totalEsperado,
                Lineas = entran.Select(l => new LineaEntradaFacturaCompra
                {
                    Id = l.Id,
                    TipoLinea = l.TipoLinea,
                    Producto = l.Producto,
                    Grupo = l.Grupo,
                    Texto = l.Texto,
                    Cantidad = l.Cantidad,
                    BaseImponible = l.BaseImponible,
                    CodigoIva = l.Iva,
                    PorcentajeIva = l.PorcentajeIva,
                    Bruto = l.Bruto,
                    DescuentoProducto = l.DescuentoProducto,
                    DescuentoProveedor = l.DescuentoProveedor,
                    DescuentoLinea = l.DescuentoLinea,
                    DescuentoPP = l.DescuentoPP,
                    PorcentajeIrpf = l.PorcentajeIrpf,
                    Delegacion = l.Delegacion,
                    FormaVenta = l.FormaVenta,
                    Departamento = l.Departamento,
                    CentroCoste = l.CentroCoste
                }).ToList()
            };

        public static NestoBusinessException Error(HttpStatusCode estado, string codigo, string mensaje, string empresa, int pedido)
            => ReglaAlbaranCompra.Error(estado, codigo, mensaje, empresa, pedido);
    }

    public interface IRepositorioFacturaPedidoCompra
    {
        Task<CabeceraPedidoCompraFactura> LeerPedido(string empresa, int pedido);
        Task<List<LineaPedidoCompraFactura>> LeerLineas(string empresa, int pedido, bool bloqueando);
        Task<CrearFacturaCmpResponse> BuscarFacturaExistente(string empresa, string proveedor, string numero);
        Task<ComprobacionFechaCompra> ComprobarFecha(string empresa, DateTime fecha, string usuario);
        ILectorDatosFacturaCompra Lector { get; }
        /// <summary>NestoAPI#939: el pago por banco o la liquidación, en el mismo contexto (y transacción) que la factura.</summary>
        IRepositorioPagoFacturaCompra Pago { get; }
        /// <summary>«Todo o nada» (UnidadDeTrabajo.TodoONadaAsync) con su postcondición y lo que se hace solo tras confirmar.</summary>
        Task<T> TodoONada<T>(string operacion, Func<Action<Action>, Task<T>> cuerpo, Func<Task<string>> postcondicion);
        Task FijarNumeroDocumentoProv(string empresa, int pedido, string numero);
        /// <summary>prdCrearFacturaCmp por su único camino (CreadorFacturaCompra.FacturarPedidoExistente).</summary>
        Task<CrearFacturaCmpResponse> CrearFactura(string empresa, int pedido, DateTime fecha, string usuario);
        /// <summary>El usuario como lo reciben los procedimientos de contabilizar.</summary>
        string UsuarioContable(string usuario);
        /// <summary>El motivo si las líneas que entraban no han quedado en esa factura (null si bien).</summary>
        Task<string> Comprobar(string empresa, int pedido, int factura, IReadOnlyCollection<int> entran);
        /// <summary>Tras confirmar: el recálculo del precio medio (NestoAPI#547). Nunca lanza.</summary>
        void TrasFacturar(string empresa, int pedido);
        /// <summary>Tras confirmar: la factura y el asiento en sus documentos ya guardados (NestoAPI#934). Nunca lanza.</summary>
        void EnlazarDocumentos(FacturaCompraDocumento factura);
    }

    public class ServicioFacturaPedidoCompra
    {
        private readonly IRepositorioFacturaPedidoCompra repositorio;
        private readonly Func<DateTime> hoy;

        public ServicioFacturaPedidoCompra(IRepositorioFacturaPedidoCompra repositorio, Func<DateTime> hoy = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.hoy = hoy ?? (() => DateTime.Today);
        }

        public async Task<ResultadoFacturaCompraDTO> Crear(string empresa, int pedido, PeticionFacturaCompraDTO peticion, string usuario)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            peticion = peticion ?? new PeticionFacturaCompraDTO();
            string error = ReglaFacturaPedidoCompra.Validar(peticion);
            if (error != null)
            {
                throw ReglaFacturaPedidoCompra.Error(HttpStatusCode.BadRequest, ReglaFacturaPedidoCompra.CODIGO_PETICION, error, empresa, pedido);
            }
            OpcionesPagoFacturaCompra pago = OpcionesPagoFacturaCompra.De(peticion.Banco, peticion.FechaApunte, peticion.LiquidarConOrden);
            CabeceraPedidoCompraFactura cabecera = await repositorio.LeerPedido(empresa, pedido).ConfigureAwait(false);
            if (cabecera == null)
            {
                throw ReglaFacturaPedidoCompra.Error(HttpStatusCode.NotFound, ReglaFacturaPedidoCompra.CODIGO_PEDIDO_NO_EXISTE,
                    $"No existe el pedido de compra {pedido} en la empresa {empresa}.", empresa, pedido);
            }
            string numero = peticion.NumeroFactura.Trim();
            DateTime fecha = (peticion.Fecha ?? hoy()).Date;

            // Primero sin bloquear: el ensayo es esto y la real no abre transacción para un rechazo que ya se ve
            ResultadoFacturaCompraDTO resultado = await Calcular(empresa, cabecera, numero, fecha, peticion.TotalEsperado, usuario, pago, bloqueando: false).ConfigureAwait(false);
            resultado.Ensayo = peticion.Ensayo;
            if (peticion.Ensayo)
            {
                resultado.Mensaje = resultado.PuedeCrearse
                    ? $"Se crearía la factura {numero} del pedido de compra {pedido} por {ReglaPrevisualizacionFacturaCompra.Euros(resultado.ImporteFactura)}."
                        + (pago == null ? string.Empty : " " + resultado.Previsualizacion.Pago.Mensaje)
                    : "No se podría crear la factura: " + string.Join(" ", resultado.Previsualizacion.Avisos.Where(a => a.Bloquea).Select(a => a.Mensaje));
                return resultado;
            }
            LanzarSiNoPuede(empresa, pedido, resultado, peticion.TotalEsperado);

            List<int> entran = new List<int>();
            int facturaCreada = 0;
            return await repositorio.TodoONada($"Factura del pedido de compra {pedido}", async alConfirmar =>
            {
                ResultadoFacturaCompraDTO dentro = await Calcular(empresa, cabecera, numero, fecha, peticion.TotalEsperado, usuario, pago, bloqueando: true).ConfigureAwait(false);
                LanzarSiNoPuede(empresa, pedido, dentro, peticion.TotalEsperado);
                entran = dentro.Previsualizacion.Lineas.Select(l => l.Id).ToList();
                if (!string.Equals(ReglaPrevisualizacionFacturaCompra.Limpia(cabecera.NumeroDocumentoProv), numero, StringComparison.Ordinal))
                {
                    await repositorio.FijarNumeroDocumentoProv(empresa, pedido, numero).ConfigureAwait(false);
                }
                CrearFacturaCmpResponse factura = await repositorio.CrearFactura(empresa, pedido, fecha, usuario).ConfigureAwait(false);
                if (factura == null || !factura.Exito || factura.Factura <= 0)
                {
                    throw new InvalidOperationException($"El procedimiento no ha creado la factura del pedido de compra {pedido} (resultado {factura?.Factura}).");
                }
                facturaCreada = factura.Factura;
                if (pago != null)
                {
                    // En la misma transacción: si falla, tampoco queda la factura
                    dentro.Pago = await new ServicioPagoFacturaCompra(repositorio.Pago)
                        .Aplicar(empresa, cabecera.Proveedor, factura, pago, repositorio.UsuarioContable(usuario)).ConfigureAwait(false);
                }
                alConfirmar(() => repositorio.TrasFacturar(empresa, pedido));
                alConfirmar(() => repositorio.EnlazarDocumentos(RepositorioDocumentosFacturaCompraSql.De(empresa, cabecera.Proveedor, numero, factura.Factura,
                    factura.AsientoFactura, pedido)));
                dentro.Ensayo = false;
                dentro.Factura = factura.Factura;
                dentro.Asiento = factura.AsientoFactura;
                dentro.ImporteFactura = factura.ImporteFactura;
                dentro.Mensaje = $"Creada la factura {factura.Factura} (asiento {factura.AsientoFactura}) del pedido de compra {pedido}, " +
                    $"factura del proveedor {numero}, por {ReglaPrevisualizacionFacturaCompra.Euros(factura.ImporteFactura)}."
                    + (dentro.Pago == null ? string.Empty : $" {dentro.Pago.Mensaje}" + (dentro.Pago.AsientoPago.HasValue ? $" Asiento {dentro.Pago.AsientoPago}." : string.Empty));
                return dentro;
            }, () => repositorio.Comprobar(empresa, pedido, facturaCreada, entran)).ConfigureAwait(false);
        }

        private async Task<ResultadoFacturaCompraDTO> Calcular(string empresa, CabeceraPedidoCompraFactura cabecera, string numero, DateTime fecha,
            decimal? totalEsperado, string usuario, OpcionesPagoFacturaCompra pago, bool bloqueando)
        {
            int pedido = cabecera.Pedido;
            List<LineaPedidoCompraFactura> lineas = await repositorio.LeerLineas(empresa, pedido, bloqueando).ConfigureAwait(false);
            List<LineaPedidoCompraFactura> entran = ReglaFacturaPedidoCompra.Entran(lineas);
            if (!entran.Any())
            {
                throw ReglaFacturaPedidoCompra.Error(HttpStatusCode.Conflict, ReglaFacturaPedidoCompra.CODIGO_SIN_ALBARAN,
                    $"El pedido de compra {pedido} no tiene líneas con albarán pendientes de facturar: cree antes el albarán.", empresa, pedido);
            }
            EntradaPrevisualizacionFacturaCompra entrada = ReglaFacturaPedidoCompra.Entrada(empresa, cabecera, entran, numero, fecha, totalEsperado);
            entrada.YaRegistrada = await repositorio.BuscarFacturaExistente(empresa, cabecera.Proveedor, numero).ConfigureAwait(false);
            entrada.ComprobacionFecha = await repositorio.ComprobarFecha(empresa, fecha, usuario).ConfigureAwait(false);
            PrevisualizacionFacturaCompraDTO previsualizacion = await PrevisualizadorFacturaCompra.Previsualizar(repositorio.Lector, entrada, cabecera.Iva).ConfigureAwait(false);
            if (pago != null)
            {
                await new ServicioPagoFacturaCompra(repositorio.Pago).Prever(empresa, pago, previsualizacion).ConfigureAwait(false);
            }
            return new ResultadoFacturaCompraDTO
            {
                Empresa = empresa,
                Pedido = pedido,
                Proveedor = ReglaPrevisualizacionFacturaCompra.Limpia(cabecera.Proveedor),
                NumeroFactura = numero,
                Fecha = fecha,
                ImporteFactura = previsualizacion.Total,
                Previsualizacion = previsualizacion,
                LineasSinAlbaran = ReglaFacturaPedidoCompra.SinAlbaran(lineas),
                PuedeCrearse = previsualizacion.PuedeContabilizarse
            };
        }

        private static void LanzarSiNoPuede(string empresa, int pedido, ResultadoFacturaCompraDTO r, decimal? totalEsperado)
        {
            PrevisualizacionFacturaCompraDTO p = r.Previsualizacion;
            AvisoFacturaCompraDTO yaRegistrada = p.Avisos.FirstOrDefault(a => a.Codigo == ReglaFacturaPedidoCompra.CODIGO_YA_REGISTRADA);
            if (yaRegistrada != null)
            {
                throw ReglaFacturaPedidoCompra.Error(HttpStatusCode.Conflict, ReglaFacturaPedidoCompra.CODIGO_YA_REGISTRADA,
                    yaRegistrada.Mensaje + " No se ha creado nada.", empresa, pedido);
            }
            AvisoFacturaCompraDTO fecha = p.Avisos.FirstOrDefault(a => a.Codigo == ReglaFacturaPedidoCompra.CODIGO_FECHA);
            if (fecha != null)
            {
                var ex = ReglaFacturaPedidoCompra.Error(HttpStatusCode.Conflict, ReglaFacturaPedidoCompra.CODIGO_FECHA, fecha.Mensaje + " No se ha creado nada.", empresa, pedido);
                ex.Context.WithData("fecha", r.Fecha).WithData("fechaPropuesta", p.FechaPropuesta);
                throw ex;
            }
            if (totalEsperado.HasValue && !ReglaPrevisualizacionFacturaCompra.CoincideTotal(p, totalEsperado.Value))
            {
                var ex = ReglaFacturaPedidoCompra.Error(HttpStatusCode.Conflict, ReglaFacturaPedidoCompra.CODIGO_TOTAL,
                    ReglaPrevisualizacionFacturaCompra.MensajeTotalDistinto(p.Total, totalEsperado.Value) + " No se ha creado nada.", empresa, pedido);
                ex.Context.WithData("total", p.Total).WithData("totalEsperado", totalEsperado.Value);
                throw ex;
            }
            List<AvisoFacturaCompraDTO> bloquean = p.Avisos.Where(a => a.Bloquea).ToList();
            if (bloquean.Any())
            {
                var ex = ReglaFacturaPedidoCompra.Error(HttpStatusCode.Conflict, ReglaFacturaPedidoCompra.CODIGO_NO_CONTABILIZABLE,
                    "No se puede crear la factura: " + string.Join(" ", bloquean.Select(a => a.Mensaje)) + " No se ha creado nada.", empresa, pedido);
                ex.Context.WithData("avisos", bloquean);
                throw ex;
            }
        }
    }

    /// <summary>La BD de verdad; la factura, por <see cref="CreadorFacturaCompra.FacturarPedidoExistente"/>.</summary>
    internal class RepositorioFacturaPedidoCompraSql : IRepositorioFacturaPedidoCompra
    {
        private readonly NVEntities db;
        private readonly IPedidosCompraService pedidosCompra;
        private readonly ComprobadorFechaFacturaCompra comprobadorFechas;

        internal RepositorioFacturaPedidoCompraSql(NVEntities db, IPedidosCompraService pedidosCompra, ComprobadorFechaFacturaCompra comprobadorFechas)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.pedidosCompra = pedidosCompra ?? throw new ArgumentNullException(nameof(pedidosCompra));
            this.comprobadorFechas = comprobadorFechas ?? throw new ArgumentNullException(nameof(comprobadorFechas));
            Lector = new LectorDatosFacturaCompraSql(db);
            Pago = new RepositorioPagoFacturaCompraSql(db);
        }

        public ILectorDatosFacturaCompra Lector { get; }

        public IRepositorioPagoFacturaCompra Pago { get; }

        public string UsuarioContable(string usuario) => UsuarioAuditoriaHelper.ParaAuditoria(usuario);

        internal const string SQL_PEDIDO = @"
SELECT c.[Número] AS Pedido, RTRIM(c.[NºProveedor]) AS Proveedor, RTRIM(c.IVA) AS Iva, RTRIM(c.FormaPago) AS FormaPago, RTRIM(c.PlazosPago) AS PlazosPago,
       c.PrimerVencimiento AS PrimerVencimiento, RTRIM(c.[NºDocumentoProv]) AS NumeroDocumentoProv
FROM CabPedidoCmp c WHERE c.Empresa = @p0 AND c.[Número] = @p1";

        internal const string SQL_LINEAS = @"
SELECT l.[NºOrden] AS Id, RTRIM(l.[TipoLínea]) AS TipoLinea, RTRIM(l.Producto) AS Producto, RTRIM(l.Grupo) AS Grupo, RTRIM(l.Texto) AS Texto,
       CAST(ISNULL(l.Cantidad, 0) AS int) AS Cantidad, l.Estado AS Estado, CAST(l.BaseImponible AS decimal(19, 4)) AS BaseImponible,
       CAST(l.Bruto AS decimal(19, 4)) AS Bruto, CAST(l.DescuentoProducto AS decimal(19, 4)) AS DescuentoProducto,
       CAST(l.DescuentoProveedor AS decimal(19, 4)) AS DescuentoProveedor, CAST(l.Descuento AS decimal(19, 4)) AS DescuentoLinea,
       CAST(l.DescuentoPP AS decimal(19, 4)) AS DescuentoPP, CAST(l.[% IRPF] AS decimal(19, 4)) AS PorcentajeIrpf,
       RTRIM(l.IVA) AS Iva, CAST(0 AS decimal(19, 4)) AS PorcentajeIva, RTRIM(l.[Delegación]) AS Delegacion, RTRIM(l.FormaVenta) AS FormaVenta,
       RTRIM(l.Departamento) AS Departamento, RTRIM(l.CentroCoste) AS CentroCoste, RTRIM(l.[NºFactura]) AS Factura
FROM LinPedidoCmp l{BLOQUEO}
WHERE l.Empresa = @p0 AND l.[Número] = @p1
ORDER BY l.[NºOrden]";

        internal const string SQL_DOCUMENTO = @"UPDATE CabPedidoCmp SET [NºDocumentoProv] = @p2 WHERE Empresa = @p0 AND [Número] = @p1";

        internal const string SQL_COMPROBAR = @"
SELECT COUNT(*) FROM LinPedidoCmp
WHERE Empresa = @p0 AND [Número] = @p1 AND [NºOrden] IN ({ENTRAN}) AND ISNULL(RTRIM([NºFactura]), '') <> @p2";

        public Task<CabeceraPedidoCompraFactura> LeerPedido(string empresa, int pedido)
            => db.Database.SqlQuery<CabeceraPedidoCompraFactura>(SQL_PEDIDO, Char("@p0", empresa, 3), Int("@p1", pedido)).FirstOrDefaultAsync();

        public Task<List<LineaPedidoCompraFactura>> LeerLineas(string empresa, int pedido, bool bloqueando)
            => db.Database.SqlQuery<LineaPedidoCompraFactura>(SQL_LINEAS.Replace("{BLOQUEO}", bloqueando ? " WITH (UPDLOCK, ROWLOCK)" : string.Empty),
                Char("@p0", empresa, 3), Int("@p1", pedido)).ToListAsync();

        public Task<CrearFacturaCmpResponse> BuscarFacturaExistente(string empresa, string proveedor, string numero)
            => pedidosCompra.BuscarFacturaExistente(proveedor, numero, db, empresa);

        public Task<ComprobacionFechaCompra> ComprobarFecha(string empresa, DateTime fecha, string usuario)
            => comprobadorFechas.Comprobar(empresa, fecha, UsuarioAuditoriaHelper.ParaAuditoria(usuario), db);

        public Task<T> TodoONada<T>(string operacion, Func<Action<Action>, Task<T>> cuerpo, Func<Task<string>> postcondicion)
            => UnidadDeTrabajo.TodoONadaAsync(db, operacion, unidad => cuerpo(efecto => unidad.AlConfirmar(efecto)), postcondicion);

        public async Task FijarNumeroDocumentoProv(string empresa, int pedido, string numero)
        {
            int filas = await db.Database.ExecuteSqlCommandAsync(SQL_DOCUMENTO, Char("@p0", empresa, 3), Int("@p1", pedido),
                new SqlParameter("@p2", SqlDbType.Char, ReglaFacturaPedidoCompra.LONGITUD_NUMERO) { Value = numero }).ConfigureAwait(false);
            if (filas != 1)
            {
                throw new InvalidOperationException($"No se ha podido guardar el número de la factura del proveedor en el pedido {pedido}.");
            }
        }

        public Task<CrearFacturaCmpResponse> CrearFactura(string empresa, int pedido, DateTime fecha, string usuario)
            => new CreadorFacturaCompra(pedidosCompra, comprobadorFechas).FacturarPedidoExistente(db, empresa, pedido, fecha, UsuarioAuditoriaHelper.ParaAuditoria(usuario));

        public async Task<string> Comprobar(string empresa, int pedido, int factura, IReadOnlyCollection<int> entran)
        {
            string lista = RepositorioAlbaranCompraSql.Lista(entran);
            int mal = await db.Database.SqlQuery<int>(SQL_COMPROBAR.Replace("{ENTRAN}", lista), Char("@p0", empresa, 3), Int("@p1", pedido),
                new SqlParameter("@p2", SqlDbType.VarChar, 10) { Value = factura.ToString() }).FirstOrDefaultAsync().ConfigureAwait(false);
            return mal > 0 ? $"{mal} línea(s) del pedido {pedido} no han quedado en la factura {factura}." : null;
        }

        public void EnlazarDocumentos(FacturaCompraDocumento factura) => RepositorioDocumentosFacturaCompraSql.EnlazarTrasFacturar(db, factura);

        public void TrasFacturar(string empresa, int pedido)
            => PreciosMedios.PreciosMediosIncrementalJobsService.EncolarTrasFacturarCompra(empresa, pedido);

        private static SqlParameter Char(string nombre, string valor, int longitud)
            => new SqlParameter(nombre, SqlDbType.Char, longitud) { Value = (object)valor?.Trim() ?? DBNull.Value };

        private static SqlParameter Int(string nombre, int valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = valor };
    }
}
