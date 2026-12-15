using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace NestoAPI.Infraestructure.Clientes.Demostracion
{
    /// <summary>Un producto REAL del catálogo para los ejemplos (código, nombre y clasificación de verdad; cantidades y fechas inventadas).</summary>
    public class ProductoEjemploDemostracion
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string Subgrupo { get; set; }
        public string Grupo { get; set; }
        public short? Tamanno { get; set; }
        public string UnidadMedida { get; set; }
        public string CodigoBarras { get; set; }
        public string Iva { get; set; }
        public decimal Precio { get; set; }
    }

    /// <summary>
    /// Cuenta de demostración (revisión de Apple, 15/12/26): LA ÚNICA clase de datos de ejemplo. Productos REALES del catálogo (leídos una vez
    /// al día, una consulta corta) con pedidos, facturas, extracto, comprados y avisos INVENTADOS y con fechas relativas a hoy. Nada se lee
    /// del cliente ni de otro cliente, y nada se escribe. Las facturas en PDF son de ejemplo y llevan «SIN VALOR».
    /// </summary>
    public static class EjemplosCuentaDemostracion
    {
        public const int NUMERO_PEDIDO_EJEMPLO = 990004;
        public const string AVISO_PEDIDO_NO_GUARDADO = "Estás en la cuenta de demostración: el pedido no se ha guardado ni se va a servir.";
        public const string SIN_VALOR = "SIN VALOR";
        internal const string EMPRESA = Constantes.Empresas.EMPRESA_POR_DEFECTO;

        private const int PEDIDO_ENTREGADO = 990001;
        private const int PEDIDO_ENVIADO = 990002;
        private const int PEDIDO_EN_PREPARACION = 990003;
        internal const string FACTURA_ENTREGADO = "DEMO-0001";
        internal const string FACTURA_ENVIADO = "DEMO-0002";

        /// <summary>Para los tests: los productos (null = los del catálogo).</summary>
        internal static Func<IList<ProductoEjemploDemostracion>> ProductosSustitutos { get; set; }

        private static readonly object cerrojo = new object();
        private static IList<ProductoEjemploDemostracion> productosCache;
        private static DateTime productosLeidos;

        /// <summary>Hasta 6 productos activos de cosmética del catálogo con precio (una consulta, en caché el día). Sin catálogo: lista vacía.</summary>
        internal static IList<ProductoEjemploDemostracion> Productos()
        {
            if (ProductosSustitutos != null)
            {
                return ProductosSustitutos() ?? new List<ProductoEjemploDemostracion>();
            }
            lock (cerrojo)
            {
                if (productosCache != null && productosLeidos == DateTime.Today)
                {
                    return productosCache;
                }
                try
                {
                    using (NVEntities db = new NVEntities())
                    {
                        db.Configuration.LazyLoadingEnabled = false;
                        db.Configuration.ProxyCreationEnabled = false;
                        productosCache = db.Productos
                            .Where(p => p.Empresa == EMPRESA && p.Estado == 0 && !p.Ficticio && p.Grupo == "COS" && p.PVP > 0)
                            .OrderBy(p => p.Número)
                            .Take(6)
                            .Select(p => new ProductoEjemploDemostracion
                            {
                                Producto = p.Número,
                                Nombre = p.Nombre,
                                Familia = p.Familia,
                                Subgrupo = p.SubGrupo,
                                Grupo = p.Grupo,
                                Tamanno = p.Tamaño,
                                UnidadMedida = p.UnidadMedida,
                                CodigoBarras = p.CodBarras,
                                Iva = p.IVA_Repercutido,
                                Precio = p.PVP ?? 0
                            })
                            .ToList();
                        foreach (ProductoEjemploDemostracion p in productosCache)
                        {
                            p.Producto = p.Producto?.Trim();
                            p.Nombre = p.Nombre?.Trim();
                            p.Familia = p.Familia?.Trim();
                            p.Subgrupo = p.Subgrupo?.Trim();
                            p.Grupo = p.Grupo?.Trim();
                            p.UnidadMedida = p.UnidadMedida?.Trim();
                            p.CodigoBarras = p.CodigoBarras?.Trim();
                            p.Iva = p.Iva?.Trim();
                        }
                    }
                }
                catch (Exception ex)
                {
                    productosCache = new List<ProductoEjemploDemostracion>();
                    try { Elmah.ErrorSignal.FromCurrentContext()?.Raise(new Exception("[Cuenta de demostración] No se han podido leer los productos de ejemplo", ex)); }
                    catch { /* sin contexto: nada */ }
                }
                productosLeidos = DateTime.Today;
                return productosCache;
            }
        }

        private static ProductoEjemploDemostracion Producto(int i)
        {
            IList<ProductoEjemploDemostracion> productos = Productos();
            return productos.Count == 0 ? null : productos[i % productos.Count];
        }

        private class PedidoEjemplo
        {
            public int Numero;
            public int DiasAtras;
            public EstadoPedidoCliente Estado;
            public string Factura;
            public int DiasFactura;
            public List<Tuple<ProductoEjemploDemostracion, int>> Lineas;
            public decimal Total => Math.Round(Lineas.Sum(l => l.Item1.Precio * l.Item2) * 1.21m, 2, MidpointRounding.AwayFromZero);
        }

        private static List<PedidoEjemplo> PedidosEjemplo()
        {
            List<PedidoEjemplo> pedidos = new List<PedidoEjemplo>
            {
                new PedidoEjemplo { Numero = PEDIDO_ENTREGADO, DiasAtras = 14, Estado = EstadoPedidoCliente.Entregado, Factura = FACTURA_ENTREGADO, DiasFactura = 13,
                    Lineas = Lineas((0, 2), (1, 1), (2, 3)) },
                new PedidoEjemplo { Numero = PEDIDO_ENVIADO, DiasAtras = 2, Estado = EstadoPedidoCliente.Enviado, Factura = FACTURA_ENVIADO, DiasFactura = 1,
                    Lineas = Lineas((3, 1), (4, 2)) },
                new PedidoEjemplo { Numero = PEDIDO_EN_PREPARACION, DiasAtras = 0, Estado = EstadoPedidoCliente.EnPreparacion,
                    Lineas = Lineas((5, 4), (0, 1)) }
            };
            return pedidos;
        }

        private static List<Tuple<ProductoEjemploDemostracion, int>> Lineas(params (int Producto, int Cantidad)[] lineas)
        {
            List<Tuple<ProductoEjemploDemostracion, int>> resultado = new List<Tuple<ProductoEjemploDemostracion, int>>();
            HashSet<string> vistos = new HashSet<string>();
            foreach ((int indice, int cantidad) in lineas)
            {
                ProductoEjemploDemostracion p = Producto(indice);
                if (p == null || !vistos.Add(p.Producto))
                {
                    continue;
                }
                resultado.Add(Tuple.Create(p, cantidad));
            }
            return resultado;
        }

        /// <summary>GET api/Pedidos/Cliente: uno entregado, uno enviado y uno en preparación.</summary>
        public static object Pedidos(ContextoEjemploDemostracion c)
        {
            return PedidosEjemplo().Select(p => new PedidoClienteResumenDTO
            {
                Numero = p.Numero,
                Fecha = c.Hoy.AddDays(-p.DiasAtras),
                Total = p.Total,
                NumeroArticulos = p.Lineas.Sum(l => l.Item2),
                Articulos = p.Lineas.Select(l => l.Item1.Nombre).ToList(),
                Estado = p.Estado,
                EstadoTexto = ResumidorPedidosCliente.TextoDe(p.Estado),
                PendienteDePago = false,
                ImportePendiente = 0,
                FormaPago = "TRN",
                PlazosPago = "CONTADO",
                Envio = p.Estado == EstadoPedidoCliente.EnPreparacion ? null : new UltimoEnvioClienteDTO
                {
                    Pedido = p.Numero,
                    Fecha = c.Hoy.AddDays(-p.DiasAtras + 1),
                    FechaEntrega = p.Estado == EstadoPedidoCliente.Entregado ? c.Hoy.AddDays(-p.DiasAtras + 2) : (DateTime?)null,
                    AgenciaNombre = "Reparto propio",
                    Estado = 2,
                    Bultos = 1
                },
                Lineas = p.Lineas.Select(l => new LineaPedidoClienteResumenDTO
                {
                    Producto = l.Item1.Producto,
                    Nombre = l.Item1.Nombre,
                    Cantidad = l.Item2,
                    CantidadEnviada = p.Estado == EstadoPedidoCliente.EnPreparacion ? 0 : l.Item2
                }).ToList()
            }).ToList();
        }

        /// <summary>GET api/Pedidos/Cliente/Habituales.</summary>
        public static object Habituales(ContextoEjemploDemostracion c)
        {
            return Productos().Take(4).Select((p, i) => new HabitualClienteDTO
            {
                Producto = p.Producto,
                Nombre = p.Nombre,
                CantidadHabitual = 1 + i % 3,
                UltimaCompra = c.Hoy.AddDays(-14 - 7 * i),
                TocaReponer = i % 2 == 0,
                Orden = i + 1
            }).ToList();
        }

        /// <summary>GET api/Pedidos/Cliente/{pedido}/PagoAPlazos: ninguno (404, como un pedido sin pago a plazos).</summary>
        public static object SinPagoAPlazos(ContextoEjemploDemostracion c)
            => throw new RespuestaDemostracionException(HttpStatusCode.NotFound, "Este pedido no tiene pago a plazos.");

        /// <summary>GET api/PlantillaVentas?empresa=1&amp;cliente=: lo comprado.</summary>
        public static object ProductosComprados(ContextoEjemploDemostracion c)
        {
            return Productos().Select((p, i) => new LineaPlantillaVenta
            {
                producto = p.Producto,
                texto = p.Nombre,
                familia = p.Familia,
                subGrupo = p.Subgrupo,
                grupo = p.Grupo,
                tamanno = p.Tamanno,
                unidadMedida = p.UnidadMedida,
                codigoBarras = p.CodigoBarras,
                estado = 0,
                yaFacturado = true,
                cantidadVendida = 2 + i,
                fechaUltimaVenta = c.Hoy.AddDays(-14 - 7 * i),
                iva = p.Iva,
                precio = p.Precio,
                stocks = new List<StockAlmacenDTO>()
            }).ToList();
        }

        private static List<ExtractoClienteDTO> Movimientos(ContextoEjemploDemostracion c, string cliente)
        {
            List<ExtractoClienteDTO> movimientos = new List<ExtractoClienteDTO>();
            int id = -1;
            foreach (PedidoEjemplo p in PedidosEjemplo().Where(p => p.Factura != null))
            {
                bool pagada = p.Numero == PEDIDO_ENTREGADO;
                DateTime fecha = c.Hoy.AddDays(-p.DiasFactura);
                movimientos.Add(new ExtractoClienteDTO
                {
                    id = id--,
                    empresa = EMPRESA,
                    cliente = cliente,
                    contacto = "0",
                    fecha = fecha,
                    tipo = Constantes.ExtractosCliente.TiposApunte.FACTURA,
                    documento = p.Factura,
                    efecto = "1",
                    concepto = $"Factura {p.Factura} (ejemplo)",
                    importe = p.Total,
                    importePendiente = pagada ? 0 : p.Total,
                    vencimiento = fecha.AddDays(30),
                    formaPago = "TRN",
                    estado = "",
                    tieneFactura = true
                });
                if (pagada)
                {
                    movimientos.Add(new ExtractoClienteDTO
                    {
                        id = id--,
                        empresa = EMPRESA,
                        cliente = cliente,
                        contacto = "0",
                        fecha = fecha.AddDays(3),
                        tipo = Constantes.ExtractosCliente.TiposApunte.PAGO,
                        documento = p.Factura,
                        efecto = "1",
                        concepto = $"Pago de la factura {p.Factura} (ejemplo)",
                        importe = -p.Total,
                        importePendiente = 0,
                        formaPago = "TRN",
                        estado = ""
                    });
                }
            }
            return movimientos;
        }

        /// <summary>
        /// GET api/ExtractosCliente: sin fechas, lo pendiente; con tipoApunte, ese tipo (1 facturas, 3 pagos) entre las fechas; con fechas y sin
        /// tipo, todos los movimientos entre ellas.
        /// </summary>
        public static object Extracto(ContextoEjemploDemostracion c)
        {
            string cliente = CuentaDemostracion.ClienteDelToken(c.Contexto?.RequestContext?.Principal) ?? c.Parametro("cliente");
            List<ExtractoClienteDTO> movimientos = Movimientos(c, cliente);
            string tipo = c.Parametro("tipoApunte");
            DateTime? desde = Fecha(c.Parametro("fechaDesde"));
            DateTime? hasta = Fecha(c.Parametro("fechaHasta"));
            if (string.IsNullOrWhiteSpace(tipo) && !desde.HasValue && !hasta.HasValue)
            {
                return movimientos.Where(m => m.importePendiente != 0).ToList();
            }
            return movimientos
                .Where(m => string.IsNullOrWhiteSpace(tipo) || m.tipo == tipo.Trim())
                .Where(m => !desde.HasValue || m.fecha >= desde.Value.Date)
                .Where(m => !hasta.HasValue || m.fecha <= hasta.Value.Date.AddDays(1).AddTicks(-1))
                .ToList();
        }

        private static DateTime? Fecha(string texto)
            => DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime f)
                || DateTime.TryParse(texto, new CultureInfo("es-ES"), DateTimeStyles.None, out f) ? f : (DateTime?)null;

        /// <summary>GET api/Facturas?empresa=1&amp;numeroFactura=: el PDF de una factura de ejemplo, con «SIN VALOR». Otra: 404.</summary>
        public static object FacturaPdf(ContextoEjemploDemostracion c)
        {
            string numero = c.Parametro("numeroFactura")?.Trim();
            PedidoEjemplo pedido = PedidosEjemplo().FirstOrDefault(p => p.Factura != null && string.Equals(p.Factura, numero, StringComparison.OrdinalIgnoreCase));
            if (pedido == null)
            {
                throw new RespuestaDemostracionException(HttpStatusCode.NotFound, "Esa factura no existe en la cuenta de demostración.");
            }
            byte[] pdf = PdfSinValor($"Factura {pedido.Factura}", c.Hoy.AddDays(-pedido.DiasFactura),
                pedido.Lineas.Select(l => $"{l.Item2} x {l.Item1.Producto} {l.Item1.Nombre}  {l.Item1.Precio * l.Item2:N2} €").ToList(),
                $"Total con IVA: {pedido.Total:N2} €");
            return Pdf(c, pdf, pedido.Factura);
        }

        /// <summary>GET api/ExtractosCliente/Modelo347Pdf: un documento de ejemplo con «SIN VALOR».</summary>
        public static object Modelo347Pdf(ContextoEjemploDemostracion c)
        {
            decimal total = PedidosEjemplo().Where(p => p.Factura != null).Sum(p => p.Total);
            byte[] pdf = PdfSinValor("Operaciones con terceros (modelo 347)", c.Hoy, new List<string> { $"Total del año: {total:N2} €" }, null);
            return Pdf(c, pdf, "Modelo347");
        }

        private static HttpResponseMessage Pdf(ContextoEjemploDemostracion c, byte[] pdf, string nombre)
        {
            HttpResponseMessage respuesta = c.Peticion != null ? c.Peticion.CreateResponse(HttpStatusCode.OK) : new HttpResponseMessage(HttpStatusCode.OK);
            respuesta.Content = new ByteArrayContent(pdf);
            respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            respuesta.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileName = nombre + ".pdf" };
            return respuesta;
        }

        /// <summary>Un PDF de ejemplo: título, «SIN VALOR» bien grande, «Documento de ejemplo de la cuenta de demostración» y las líneas.</summary>
        internal static byte[] PdfSinValor(string titulo, DateTime fecha, IList<string> lineas, string pie)
        {
            Document documento = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontSize(11).FontFamily("Verdana"));
                    page.Content().Column(columna =>
                    {
                        columna.Spacing(10);
                        columna.Item().Text(SIN_VALOR).FontSize(48).Bold().FontColor(Colors.Red.Medium);
                        columna.Item().Text("Documento de ejemplo de la cuenta de demostración. No es una factura ni tiene validez fiscal.").Italic();
                        columna.Item().Text(titulo).FontSize(16).Bold();
                        columna.Item().Text(fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
                        foreach (string linea in lineas ?? new List<string>())
                        {
                            columna.Item().Text(linea);
                        }
                        if (!string.IsNullOrEmpty(pie))
                        {
                            columna.Item().PaddingTop(8).Text(pie).Bold();
                        }
                        columna.Item().PaddingTop(16).Text(SIN_VALOR).FontSize(48).Bold().FontColor(Colors.Red.Medium);
                    });
                });
            }).WithMetadata(new DocumentMetadata { Title = $"{titulo} - {SIN_VALOR}", Author = "Nueva Visión" });
            return documento.GeneratePdf();
        }

        /// <summary>GET api/Notificaciones/Buzon: dos avisos de ejemplo (ya leídos).</summary>
        public static object Buzon(ContextoEjemploDemostracion c)
        {
            string aplicacion = c.Parametro("aplicacion");
            return new List<NotificacionBuzonDTO>
            {
                new NotificacionBuzonDTO
                {
                    Id = -1,
                    Titulo = "Tu pedido va de camino",
                    Cuerpo = $"El pedido {PEDIDO_ENVIADO} ha salido de nuestro almacén.",
                    Datos = new Dictionary<string, string>(),
                    FechaCreacion = c.Hoy.AddDays(-1).AddHours(10),
                    Leida = true,
                    Aplicacion = aplicacion
                },
                new NotificacionBuzonDTO
                {
                    Id = -2,
                    Titulo = "Ofertas para ti",
                    Cuerpo = "Tienes ofertas nuevas en los productos que sueles comprar.",
                    Datos = new Dictionary<string, string>(),
                    FechaCreacion = c.Hoy.AddDays(-5).AddHours(11),
                    Leida = true,
                    Aplicacion = aplicacion
                }
            };
        }

        /// <summary>GET api/Notificaciones/Buzon/NoLeidas: 0 (los de ejemplo están leídos; marcar leído no guarda nada).</summary>
        public static object NoLeidas(ContextoEjemploDemostracion c) => 0;

        /// <summary>Lo simulado: 200 como si se hubiera hecho, sin escribir nada.</summary>
        public static object Hecho(ContextoEjemploDemostracion c) => new { Demostracion = true, Mensaje = "Hecho (cuenta de demostración: no se guarda nada)." };
    }
}
