using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;

namespace NestoAPI.Infraestructure.Cupones
{
    /// <summary>NestoAPI#613: estados de un cupón (Cupones.Estado).</summary>
    public static class EstadosCupon
    {
        /// <summary>Emitido antes del día del evento: el cliente ya lo ve, pero todavía no vale.</summary>
        public const string EMITIDO = "Emitido";
        /// <summary>Se puede usar (desde el día del evento hasta la caducidad).</summary>
        public const string ACTIVO = "Activo";
        /// <summary>Aplicado en un pedido (UsadoEnPedido). Si se quita la línea o se borra el pedido antes de servirlo, vuelve.</summary>
        public const string USADO = "Usado";
        /// <summary>No asistió al evento, o anulado a mano.</summary>
        public const string ANULADO = "Anulado";
        /// <summary>Pasó la caducidad sin usarse.</summary>
        public const string CADUCADO = "Caducado";
    }

    public static class OrigenesCupon
    {
        public const string EVENTO = "Evento";
        public const string MANUAL = "Manual";
    }

    /// <summary>NestoAPI#613: un cupón tal como sale de la tabla, con lo que hace falta para decidir si se puede usar.</summary>
    public class CuponLeido
    {
        public int Id { get; set; }
        public string Codigo { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>IVA incluido.</summary>
        public decimal Importe { get; set; }
        public string Origen { get; set; }
        public int? EventoInscripcionId { get; set; }
        public int? EventoId { get; set; }
        public string Evento { get; set; }
        public string EmpresaFacturaOrigen { get; set; }
        public string FacturaOrigen { get; set; }
        public string Motivo { get; set; }
        public DateTime FechaEmision { get; set; }
        public DateTime ValidoDesde { get; set; }
        public DateTime Caducidad { get; set; }
        public string Estado { get; set; }
        public string EmpresaUso { get; set; }
        public int? UsadoEnPedido { get; set; }
        public string EmpresaFacturaUso { get; set; }
        public string FacturaUso { get; set; }
        public DateTime? FechaUso { get; set; }
        public string CanalUso { get; set; }
        public string MotivoAnulacion { get; set; }
        public string Usuario { get; set; }
        /// <summary>El pedido donde está usado todavía tiene la línea del cupón. Si no (se borró fuera de la API), el cupón
        /// está libre aunque ponga Usado: se cura solo al volver a usarlo.</summary>
        public bool PedidoUsoTieneLaLinea { get; set; }
        /// <summary>La línea del cupón del pedido de uso ya está en albarán o factura (ya no se suelta).</summary>
        public bool LineaUsoServida { get; set; }
        /// <summary>
        /// NestoAPI#613 (Carlos, 29/10/26): el pedido mínimo guardado al emitirlo (Cupones.PedidoMinimo, del evento). Null: cupón de
        /// antes del script Issue613_CuponPedidoMinimoPorEvento.sql (o manual de antes del 29/10/26), con la regla de antes. Decide
        /// <see cref="ReglasCupon.PedidoMinimo(CuponLeido)"/>.
        /// </summary>
        public decimal? PedidoMinimo { get; set; }
        /// <summary>
        /// Incidencia 1537 (Carlos 01/12/26): el cupón SÍ reduce la base con la que se mira el mínimo de portes (Cupones.ReduceBasePortes,
        /// script Incidencia1537_CuponesReduceBasePortes.sql). Por defecto, y sin la columna, false: el cupón no cuenta para los portes
        /// (si sin él el pedido llega al mínimo, no hay portes). Lo decide quien emite cada tipo de cupón; hoy ninguno lo pone.
        /// </summary>
        public bool ReduceBasePortes { get; set; }
    }

    /// <summary>NestoAPI#613: lo que ven Nesto, NestoApp y TNV.</summary>
    public class CuponDTO
    {
        public int Id { get; set; }
        public string Codigo { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>IVA incluido: lo que se descuenta del pedido.</summary>
        public decimal Importe { get; set; }
        /// <summary>
        /// El pedido tiene que llevar al menos esto de productos (IVA incluido). NestoAPI#613 (29/10/26): lo define el evento (0 =
        /// cualquier importe); los cupones de antes, el doble del cupón. Desde el 27/11/26 nunca menos que el propio importe del
        /// cupón (<see cref="ReglasCupon.PedidoMinimo(decimal, decimal?)"/>).
        /// </summary>
        public decimal PedidoMinimo { get; set; }
        public string Origen { get; set; }
        public int? EventoId { get; set; }
        public string Evento { get; set; }
        public string Motivo { get; set; }
        public DateTime FechaEmision { get; set; }
        public DateTime ValidoDesde { get; set; }
        public DateTime Caducidad { get; set; }
        /// <summary>Emitido, Activo, Usado, Anulado o Caducado (el de hoy, aunque el job no haya pasado todavía).</summary>
        public string Estado { get; set; }
        public bool SePuedeUsar { get; set; }
        /// <summary>Frase para la plantilla («Tiene un cupón de 50,00 €…»).</summary>
        public string Mensaje { get; set; }
        /// <summary>El producto de la línea del cupón (para mandarla con CodigoCupon).</summary>
        public string Producto { get; set; }
        public string TextoLinea { get; set; }
        public int? UsadoEnPedido { get; set; }
        public string FacturaUso { get; set; }
        public DateTime? FechaUso { get; set; }
        public string FacturaOrigen { get; set; }
        /// <summary>
        /// NestoAPI#614 (para Nesto#518): la base de la línea del cupón al 21 % sin recargo (50 € → 41,32). Con recargo de
        /// equivalencia la línea lleva otra base (el servidor la calcula al grabar con el IVA y el RE del cliente).
        /// </summary>
        public decimal Base { get; set; }
        /// <summary>
        /// NestoAPI#614 (para Nesto#518), como el cheque regalo: lo que la línea del cupón resta de la base de Ganavisiones
        /// (<see cref="Base"/> si el grupo del producto del cupón genera Ganavisiones; si no, 0).
        /// </summary>
        public decimal RestaDeLaBaseGanavisiones { get; set; }
        /// <summary>
        /// NestoAPI#694: por dónde se usó (la forma de venta del pedido de Nesto, o «PrestaShop» si se gastó en la tienda). Null si
        /// no está usado.
        /// </summary>
        public string CanalUso { get; set; }
        /// <summary>
        /// NestoAPI#694: gastado en la tienda PrestaShop (POST api/Cupones/{codigo}/Usar del módulo nestocheques), la referencia del
        /// pedido de la tienda. Mientras ese pedido no entra en Nesto, <see cref="UsadoEnPedido"/> va a null. Solo en GET por código.
        /// </summary>
        public string PedidoCanal { get; set; }
        /// <summary>NestoAPI#694: lo que descontó la tienda (IVA incluido), si lo mandó al usarlo. Solo en GET por código.</summary>
        public decimal? ImporteDescontado { get; set; }
        /// <summary>
        /// NestoAPI#885: el cupón es de evento, todavía no vale (Emitido) y quien pregunta puede adelantarlo (POST
        /// api/Cupones/{codigo}/Adelantar). Solo en GET por código y en los del cliente; con la X-API-KEY de la tienda o un cliente, false.
        /// </summary>
        public bool SePuedeAdelantar { get; set; }
        /// <summary>
        /// NestoAPI#910 (para NestoApp#297): se adelantó por excepción (POST api/Cupones/{codigo}/Adelantar). Sale del rastro «CuponAdelantado»
        /// de Modificaciones, leído una vez por petición. Solo en GET por código y en los del cliente.
        /// </summary>
        public bool Adelantado { get; set; }
        /// <summary>NestoAPI#910: quién lo adelantó (usuario sin dominio). Null si no se adelantó.</summary>
        public string AdelantadoPor { get; set; }
        /// <summary>NestoAPI#910: cuándo se adelantó. Null si no se adelantó.</summary>
        public DateTime? AdelantadoEl { get; set; }
    }

    /// <summary>NestoAPI#694: lo que guarda dbo.Cupones del uso en la tienda (columnas del script Issue694, fuera de la lectura común).</summary>
    public class UsoTiendaCupon
    {
        public string PedidoCanal { get; set; }
        public decimal? ImporteDescontado { get; set; }
    }

    /// <summary>NestoAPI#694: el resultado del UPDATE condicionado del uso desde la tienda.</summary>
    public enum ResultadoUsoDesdeTienda
    {
        /// <summary>Usado, en otro pedido o anulado: no se ha tocado.</summary>
        NoLibre = 0,
        /// <summary>Queda Usado con la referencia de la tienda (sin pedido de Nesto todavía).</summary>
        Usado = 1,
        /// <summary>Ya estaba usado con esa misma referencia de la tienda: la segunda llamada no hace nada.</summary>
        YaConEstaReferencia = 2,
        /// <summary>Falta el script Issue694_CuponesTiendaPrestashop.sql (las columnas del uso en la tienda).</summary>
        SinColumnas = -1
    }

    /// <summary>NestoAPI#613: POST api/Cupones (cupón manual, solo Dirección).</summary>
    public class CrearCuponManualDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>IVA incluido.</summary>
        public decimal Importe { get; set; }
        /// <summary>Obligatorio.</summary>
        public string Motivo { get; set; }
        /// <summary>Opcional: si no viene, hoy.</summary>
        public DateTime? ValidoDesde { get; set; }
        /// <summary>
        /// NestoAPI#613 (Carlos, 29/10/26): pedido mínimo (IVA incluido, solo productos) para usar el cupón. Si no viene,
        /// <see cref="ReglasCupon.PEDIDO_MINIMO_MANUAL_POR_DEFECTO"/> (200 €); 0 = cualquier importe; negativo, 400.
        /// </summary>
        public decimal? PedidoMinimo { get; set; }
    }

    /// <summary>Lo que hace falta de la ficha del producto para el mínimo del cupón.</summary>
    public class ProductoParaCupon
    {
        public string Numero { get; set; }
        public string Grupo { get; set; }
        public bool Ficticio { get; set; }
        public string IvaRepercutido { get; set; }
    }

    /// <summary>
    /// NestoAPI#613: los porcentajes de IVA y de recargo de equivalencia (en tanto por cien, como ParametrosIVA: 21 y 5,20) con
    /// los que se saca la base de la línea del cupón para que descuente exactamente su importe al cliente (Carlos, 15/10/26).
    /// </summary>
    public class PorcentajesIvaCupon
    {
        public decimal Iva { get; set; }
        public decimal RecargoEquivalencia { get; set; }

        /// <summary>Lo de siempre si no se encuentra la combinación en ParametrosIVA: 21 % sin recargo.</summary>
        public static PorcentajesIvaCupon PorDefecto => new PorcentajesIvaCupon { Iva = ReglasCupon.PORCENTAJE_IVA, RecargoEquivalencia = 0 };
        /// <summary>Pedido sin IVA (la cabecera no lo lleva): la línea no lleva impuestos, así que la base es el importe.</summary>
        public static PorcentajesIvaCupon SinIva => new PorcentajesIvaCupon { Iva = 0, RecargoEquivalencia = 0 };
    }

    /// <summary>
    /// NestoAPI#613: las reglas del cupón, todas aquí y sin base de datos (decisiones de la épica #610, 08/10/26): de una vez,
    /// uno por pedido, pedido mínimo IVA incluido sin contar cursos ni portes (el del evento desde el 29/10/26, 0 por defecto; el
    /// doble del cupón en los de antes; desde el 27/11/26, nunca menos que el propio cupón), solo productos, convive con ofertas y descuentos (va sobre el neto), válido desde el día
    /// del evento y durante 6 meses, del mismo cliente.
    /// </summary>
    public static class ReglasCupon
    {
        /// <summary>
        /// El cupón es un descuento comercial en producto al 21 %: 50 € → base −41,32 (Carlos, 08/10/26). Con recargo de
        /// equivalencia la base sale del IVA + RE del cliente, para que descuente siempre el importe exacto (Carlos, 15/10/26).
        /// </summary>
        public const decimal PORCENTAJE_IVA = 21M;
        public const int MESES_VALIDEZ = 6;
        /// <summary>Solo para los cupones sin pedido mínimo guardado (Cupones.PedidoMinimo NULL): la regla de antes del 29/10/26.</summary>
        public const decimal MULTIPLO_PEDIDO_MINIMO = 2M;
        /// <summary>NestoAPI#613 (Carlos, 29/10/26): el pedido mínimo de un cupón manual cuando no se indica.</summary>
        public const decimal PEDIDO_MINIMO_MANUAL_POR_DEFECTO = 200M;
        public const string CLAVE_PRODUCTO = "Cupones:Producto";
        /// <summary>El producto ficticio de la línea de descuento (script Issue613_Cupones.sql).</summary>
        public const string PRODUCTO_POR_DEFECTO = "CUPONEVENTO";
        public const int LONGITUD_TEXTO_LINEA = 50;

        public const string ERROR_NO_EXISTE = "CUPON_NO_EXISTE";
        public const string ERROR_SIN_CODIGO = "CUPON_SIN_CODIGO";
        public const string ERROR_OTRO_CLIENTE = "CUPON_OTRO_CLIENTE";
        public const string ERROR_TODAVIA_NO = "CUPON_TODAVIA_NO_VALE";
        public const string ERROR_CADUCADO = "CUPON_CADUCADO";
        public const string ERROR_ANULADO = "CUPON_ANULADO";
        public const string ERROR_YA_USADO = "CUPON_YA_USADO";
        public const string ERROR_VARIOS = "CUPON_VARIOS_EN_EL_PEDIDO";
        public const string ERROR_MINIMO = "CUPON_PEDIDO_MINIMO";
        /// <summary>NestoAPI#694: ComprobarCarrito sin código y el cliente no tiene ningún cupón que se pueda usar ni que vaya a valer.</summary>
        public const string ERROR_SIN_CUPON = "CUPON_SIN_CUPON";
        /// <summary>NestoAPI#696: el pedido lleva también la línea del cheque regalo (no son acumulables).</summary>
        public const string ERROR_CON_CHEQUE_REGALO = "CUPON_CON_CHEQUE_REGALO";

        /// <summary>
        /// NestoAPI#696 (Carlos, 22/10/26): el cheque regalo y los cupones de eventos NO son acumulables. Lo lee el módulo nestocheques
        /// de la tienda (0.4.1): con false, el que elige el cliente sustituye al otro. En Nesto, NestoApp y TNV lo impone
        /// <see cref="LlevaChequeRegalo(IEnumerable{LinPedidoVta}, IEnumerable{string})"/> al guardar el pedido (#694 lo dejó en true
        /// provisionalmente).
        /// </summary>
        public const bool COMBINABLE_CON_CHEQUE_REGALO = false;

        /// <summary>
        /// NestoAPI#696: el pedido lleva alguna línea de producto de cheque regalo (los productos de las campañas,
        /// <c>IServicioCanjeChequesRegalo.ProductosCheque</c>). Sin productos de cheque, no.
        /// </summary>
        public static bool LlevaChequeRegalo(IEnumerable<LinPedidoVta> lineas, IEnumerable<string> productosCheque)
        {
            HashSet<string> cheques = ConjuntoProductos(productosCheque);
            return cheques.Count > 0 && (lineas ?? Enumerable.Empty<LinPedidoVta>()).Any(l =>
                l != null && (l.TipoLinea == null || l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                && !string.IsNullOrWhiteSpace(l.Producto) && cheques.Contains(l.Producto.Trim()));
        }

        /// <summary>NestoAPI#696: lo mismo sobre el DTO (la línea del cheque también puede venir marcada con EsChequeRegalo).</summary>
        public static bool LlevaChequeRegalo(IEnumerable<LineaPedidoVentaDTO> lineas, IEnumerable<string> productosCheque)
        {
            HashSet<string> cheques = ConjuntoProductos(productosCheque);
            return (lineas ?? Enumerable.Empty<LineaPedidoVentaDTO>()).Any(l =>
                l != null && (l.EsChequeRegalo || (cheques.Count > 0 && (l.tipoLinea == null || l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                    && !string.IsNullOrWhiteSpace(l.Producto) && cheques.Contains(l.Producto.Trim()))));
        }

        /// <summary>NestoAPI#696: el mensaje del rechazo (para el vendedor, Nesto#518 al importar o el carrito de TNV).</summary>
        public static string MensajeConChequeRegalo(string codigo)
        {
            string cupon = string.IsNullOrWhiteSpace(codigo) ? "El cupón" : $"El cupón {codigo.Trim()}";
            return $"{cupon} y el cheque regalo no son acumulables: no se pueden usar los dos en el mismo pedido. Quite uno de los dos.";
        }

        private static HashSet<string> ConjuntoProductos(IEnumerable<string> productos) =>
            new HashSet<string>((productos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>NestoAPI#694: el canal con el que queda un cupón gastado en la tienda PrestaShop.</summary>
        public const string CANAL_TIENDA = ReglasEspejoPrestashop.CANAL_PRESTASHOP;

        /// <summary>
        /// NestoAPI#694: gastado en la tienda PrestaShop y todavía sin pedido de Nesto (POST api/Cupones/{codigo}/Usar del módulo,
        /// antes de que CanalesExternos importe el pedido). No está libre aunque no haya pedido con la línea.
        /// </summary>
        public static bool UsadoEnLaTiendaSinPedido(CuponLeido c) =>
            c != null && c.Estado?.Trim() == EstadosCupon.USADO && !c.UsadoEnPedido.HasValue;

        /// <summary>
        /// NestoAPI#694: el cupón se gastó en la tienda y este es (o va a ser) su pedido de Nesto: sin pedido todavía, o usado con el
        /// canal de la tienda en este mismo pedido. El pedido de la tienda ya lo cobró con sus reglas: no se vuelve a canjear ni se
        /// mira el mínimo.
        /// </summary>
        public static bool GastadoEnLaTienda(CuponLeido c, int pedido) =>
            UsadoEnLaTiendaSinPedido(c)
            || (c != null && c.Estado?.Trim() == EstadosCupon.USADO && pedido != 0 && c.UsadoEnPedido == pedido
                && string.Equals(c.CanalUso?.Trim(), CANAL_TIENDA, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// NestoAPI#694: el orden en el que se enseñan los cupones de un cliente (GET api/Clientes/{empresa}/{cliente}/Cupones): primero
        /// los que se pueden usar, luego los que valdrán, y dentro de cada uno el que caduca antes.
        /// </summary>
        public static List<CuponDTO> Ordenar(IEnumerable<CuponDTO> cupones) =>
            (cupones ?? Enumerable.Empty<CuponDTO>())
                .OrderBy(c => c.Estado == EstadosCupon.ACTIVO ? 0 : c.Estado == EstadosCupon.EMITIDO ? 1 : 2)
                .ThenBy(c => c.Caducidad)
                .ToList();

        /// <summary>
        /// NestoAPI#694: el cupón que se ofrece en un pedido (uno por pedido), la misma regla que Nesto#518
        /// (<c>ReglasCupon.ElegirParaPedido</c> de Nesto, que puede pasar a usar esta): el que ya lleva este pedido; si no, el primero
        /// que se puede usar (en el orden de <see cref="Ordenar"/>: el que caduca antes); si no, uno que valdrá más adelante (Emitido),
        /// solo para avisar. Los usados en otros pedidos, anulados y caducados, no.
        /// </summary>
        public static CuponDTO ElegirParaPedido(IEnumerable<CuponDTO> cupones, int? pedidoEnEdicion = null)
        {
            List<CuponDTO> lista = Ordenar((cupones ?? Enumerable.Empty<CuponDTO>()).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Codigo)));
            return lista.FirstOrDefault(c => pedidoEnEdicion.HasValue && pedidoEnEdicion.Value != 0 && c.Estado == EstadosCupon.USADO
                        && c.UsadoEnPedido == pedidoEnEdicion.Value)
                ?? lista.FirstOrDefault(c => c.SePuedeUsar)
                ?? lista.FirstOrDefault(c => c.Estado == EstadosCupon.EMITIDO);
        }

        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");
        private const string ALFABETO_CODIGO = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

        public static string ProductoCupon
        {
            get
            {
                string valor = ConfigurationManager.AppSettings[CLAVE_PRODUCTO]?.Trim();
                return string.IsNullOrEmpty(valor) ? PRODUCTO_POR_DEFECTO : valor;
            }
        }

        public static bool EsProductoCupon(string producto, string productoCupon) =>
            !string.IsNullOrWhiteSpace(producto) && string.Equals(producto.Trim(), productoCupon, StringComparison.OrdinalIgnoreCase);

        public static bool EsLineaCupon(byte? tipoLinea, string producto, string productoCupon) =>
            (tipoLinea == null || tipoLinea == Constantes.TiposLineaVenta.PRODUCTO) && EsProductoCupon(producto, productoCupon);

        /// <summary>Precio (base) de la línea −1 al 21 % sin recargo: el importe IVA incluido entre 1,21.</summary>
        public static decimal PrecioLinea(decimal importeIvaIncluido) => PrecioLinea(importeIvaIncluido, PorcentajesIvaCupon.PorDefecto);

        /// <summary>
        /// Precio (base) de la línea −1, a 4 decimales como LinPedidoVta.Precio: el importe entre (1 + IVA + RE) del cliente, para
        /// que el cupón descuente siempre su importe exacto (Carlos, 15/10/26): 50 € con RE (21 % + 5,2 %) → base 39,62, no 41,32
        /// (que serían 52,15 €). Sin porcentajes, los de siempre (21 %).
        /// </summary>
        public static decimal PrecioLinea(decimal importe, PorcentajesIvaCupon porcentajes)
        {
            PorcentajesIvaCupon p = porcentajes ?? PorcentajesIvaCupon.PorDefecto;
            return Math.Round(importe / (1 + (p.Iva + p.RecargoEquivalencia) / 100M), 4, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Carlos (27/11/26, cupón EV-2611-WGMB de 100 € en el pedido 931694 de 62,87 €, que quedaba en −28,65 €): «un cupón nunca
        /// puede superar al pedido». Los cupones que ya estaban aplicados en su pedido ANTES de este día (Cupones.FechaUso anterior)
        /// conservan en ESE pedido el mínimo de antes (<see cref="PedidoMinimoSinTope"/>), para no bloquear a Almacén al modificarlo.
        /// </summary>
        public static readonly DateTime INICIO_TOPE_IMPORTE_CUPON = new DateTime(2026, 11, 27);

        /// <summary>
        /// El mínimo guardado o el de la regla antigua, SIN el tope del importe del cupón: lo de antes del 27/11/26. Desde el
        /// 29/10/26 lo define el evento y se guarda en el cupón al emitirlo (<paramref name="pedidoMinimoGuardado"/>,
        /// Cupones.PedidoMinimo; 0 = cualquier importe). Los manuales lo guardan desde el 29/10/26 (200 € si no se indica). Sin él
        /// (NULL: cupones de antes del script), la regla de antes: el doble del cupón.
        /// </summary>
        public static decimal PedidoMinimoSinTope(decimal importe, decimal? pedidoMinimoGuardado) =>
            pedidoMinimoGuardado.HasValue
                ? Math.Max(0, Math.Round(pedidoMinimoGuardado.Value, 2, MidpointRounding.AwayFromZero))
                : Math.Round(importe * MULTIPLO_PEDIDO_MINIMO, 2, MidpointRounding.AwayFromZero);

        /// <summary>
        /// NestoAPI#613: EL ÚNICO SITIO que decide el pedido mínimo de un cupón (IVA incluido, solo productos: ni cursos ni portes).
        /// Es el mayor entre <see cref="PedidoMinimoSinTope"/> (el guardado, o el doble si es NULL) y EL PROPIO IMPORTE del cupón
        /// (Carlos, 27/11/26: un cupón se usa de una vez y entero, así que nunca puede superar al pedido; un cupón de 100 € exige
        /// al menos 100 € de productos, valga lo que valga el mínimo del evento).
        /// </summary>
        public static decimal PedidoMinimo(decimal importe, decimal? pedidoMinimoGuardado) =>
            Math.Max(PedidoMinimoSinTope(importe, pedidoMinimoGuardado), Math.Max(0, Math.Round(importe, 2, MidpointRounding.AwayFromZero)));

        /// <summary>
        /// El mínimo del cupón en el pedido donde está aplicado desde <paramref name="aplicadoEnSuPedidoEl"/> (Cupones.FechaUso):
        /// si se aplicó antes de <see cref="INICIO_TOPE_IMPORTE_CUPON"/>, el de antes (sin el tope); si no, o sin fecha, el de hoy.
        /// </summary>
        public static decimal PedidoMinimo(decimal importe, decimal? pedidoMinimoGuardado, DateTime? aplicadoEnSuPedidoEl) =>
            AplicadoAntesDelTope(aplicadoEnSuPedidoEl)
                ? PedidoMinimoSinTope(importe, pedidoMinimoGuardado)
                : PedidoMinimo(importe, pedidoMinimoGuardado);

        public static bool AplicadoAntesDelTope(DateTime? aplicadoEnSuPedidoEl) =>
            aplicadoEnSuPedidoEl.HasValue && aplicadoEnSuPedidoEl.Value < INICIO_TOPE_IMPORTE_CUPON;

        /// <summary>El mínimo de hoy de un cupón (el que se anuncia, el del espejo de PrestaShop y el de añadirlo a un pedido).</summary>
        public static decimal PedidoMinimo(CuponLeido cupon) => cupon == null ? 0 : PedidoMinimo(cupon.Importe, cupon.PedidoMinimo);

        /// <summary>
        /// Cuándo se aplicó el cupón en <paramref name="pedido"/> (FechaUso) si está Usado en él; si no, null (es nuevo en ese pedido).
        /// </summary>
        public static DateTime? AplicadoEnEstePedidoEl(CuponLeido cupon, int pedido) =>
            cupon != null && pedido != 0 && cupon.Estado?.Trim() == EstadosCupon.USADO && cupon.UsadoEnPedido == pedido ? cupon.FechaUso : null;

        /// <summary>
        /// El mínimo del cupón en <paramref name="pedido"/>: si ya estaba aplicado en él desde antes del 27/11/26, el de antes; si
        /// no, el de hoy (<see cref="PedidoMinimo(CuponLeido)"/>).
        /// </summary>
        public static decimal PedidoMinimoEnElPedido(CuponLeido cupon, int pedido) =>
            cupon == null ? 0 : PedidoMinimo(cupon.Importe, cupon.PedidoMinimo, AplicadoEnEstePedidoEl(cupon, pedido));

        /// <summary>El mínimo lo pone el propio importe del cupón (el del evento, o el doble, es menor).</summary>
        public static bool MinimoEsElImporte(decimal importe, decimal? pedidoMinimoGuardado, decimal minimo) =>
            minimo > 0 && minimo > PedidoMinimoSinTope(importe, pedidoMinimoGuardado);

        public static bool MinimoEsElImporte(CuponLeido cupon, decimal minimo) =>
            cupon != null && MinimoEsElImporte(cupon.Importe, cupon.PedidoMinimo, minimo);

        /// <summary>NestoAPI#613: «de al menos 200,00 € de productos» o, sin mínimo (0), «de productos» (los textos no hablan de mínimo).</summary>
        public static string TextoPedidoMinimo(decimal minimo) => minimo > 0 ? $"de al menos {Euros(minimo)} € de productos" : "de productos";

        /// <summary>
        /// Lo mismo con el porqué cuando el mínimo es el propio importe (27/11/26): «de al menos 100,00 € de productos (el cupón
        /// no puede superar al pedido)».
        /// </summary>
        public static string TextoPedidoMinimo(CuponLeido cupon)
        {
            decimal minimo = PedidoMinimo(cupon);
            return MinimoEsElImporte(cupon, minimo)
                ? $"{TextoPedidoMinimo(minimo)} (el cupón no puede superar al pedido)"
                : TextoPedidoMinimo(minimo);
        }

        public static DateTime Caducidad(DateTime validoDesde) => validoDesde.Date.AddMonths(MESES_VALIDEZ);

        /// <summary>«EV-2610-7K3Q»: prefijo (EV de evento, MN de manual), año y mes, y cuatro caracteres sin ambigüedades (ni 0/O ni 1/I).</summary>
        public static string NuevoCodigo(string origen, DateTime fecha, Func<int, int> aleatorio = null)
        {
            Func<int, int> azar = aleatorio ?? AleatorioSeguro;
            string prefijo = origen == OrigenesCupon.MANUAL ? "MN" : "EV";
            var sufijo = new char[4];
            for (int i = 0; i < sufijo.Length; i++)
            {
                sufijo[i] = ALFABETO_CODIGO[azar(ALFABETO_CODIGO.Length)];
            }
            return $"{prefijo}-{fecha:yyMM}-{new string(sufijo)}";
        }

        private static int AleatorioSeguro(int maximo)
        {
            byte[] b = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(b);
            }
            return (int)(BitConverter.ToUInt32(b, 0) % (uint)maximo);
        }

        /// <summary>El estado de hoy: el job lo pone cada mañana, pero un Emitido cuyo día ha llegado ya vale y uno caducado ya no.</summary>
        public static string EstadoEfectivo(CuponLeido c, DateTime hoy)
        {
            string estado = c.Estado?.Trim();
            // NestoAPI#694: usado en la tienda sin pedido de Nesto todavía (UsadoEnPedido null) NO está libre
            if (estado == EstadosCupon.USADO && c.UsadoEnPedido.HasValue && !c.PedidoUsoTieneLaLinea)
            {
                estado = EstadosCupon.ACTIVO; // su pedido ya no lo tiene: libre
            }
            if (estado == EstadosCupon.USADO || estado == EstadosCupon.ANULADO || estado == EstadosCupon.CADUCADO)
            {
                return estado;
            }
            if (hoy.Date > c.Caducidad.Date)
            {
                return EstadosCupon.CADUCADO;
            }
            return hoy.Date < c.ValidoDesde.Date ? EstadosCupon.EMITIDO : EstadosCupon.ACTIVO;
        }

        public static string TextoLinea(CuponLeido c)
        {
            string evento = string.IsNullOrWhiteSpace(c.Evento) ? null : c.Evento.Trim();
            string texto = evento == null ? $"Cupón {c.Codigo?.Trim()}" : $"Cupón {c.Codigo?.Trim()} ({evento})";
            return texto.Length > LONGITUD_TEXTO_LINEA ? texto.Substring(0, LONGITUD_TEXTO_LINEA) : texto;
        }

        /// <summary>
        /// La línea del cupón la pone el servidor, venga como venga: producto del cupón, cantidad −1, precio = importe / (1 + IVA + RE),
        /// sin descuentos de línea, de producto ni de cliente (el pronto pago de la cabecera sí le aplica, como al cheque regalo
        /// y a toda la factura) y el IVA del producto.
        /// </summary>
        public static void Normalizar(LineaPedidoVentaDTO linea, CuponLeido cupon, string productoCupon, string ivaProducto, bool pedidoConIva,
            PorcentajesIvaCupon porcentajes = null)
        {
            linea.tipoLinea = Constantes.TiposLineaVenta.PRODUCTO;
            linea.Producto = productoCupon;
            linea.Cantidad = -1;
            linea.DescuentoLinea = 0;
            linea.DescuentoProducto = 0;
            linea.DescuentoEntidad = 0;
            linea.AplicarDescuento = false;
            linea.oferta = null;
            linea.EsFicticio = true;
            linea.EsCupon = true;
            if (cupon != null)
            {
                linea.PrecioUnitario = PrecioLinea(cupon.Importe, porcentajes);
                linea.texto = TextoLinea(cupon);
            }
            if (pedidoConIva && !string.IsNullOrWhiteSpace(ivaProducto))
            {
                linea.iva = ivaProducto.Trim();
            }
        }

        /// <summary>Lo mismo sobre la línea ya creada, mientras se puede tocar. Devuelve si hay que recalcular importes.</summary>
        public static bool Normalizar(LinPedidoVta linea, CuponLeido cupon, string ivaProducto, bool pedidoConIva, PorcentajesIvaCupon porcentajes = null)
        {
            if ((linea.Picking ?? 0) != 0 || linea.Estado > Constantes.EstadosLineaVenta.EN_CURSO)
            {
                return false;
            }
            bool cambia = false;
            decimal precio = PrecioLinea(cupon.Importe, porcentajes);
            string texto = TextoLinea(cupon);
            if (linea.Cantidad != -1) { linea.Cantidad = -1; cambia = true; }
            if (linea.Precio != precio) { linea.Precio = precio; cambia = true; }
            if (linea.Descuento != 0) { linea.Descuento = 0; cambia = true; }
            if (linea.DescuentoProducto != 0) { linea.DescuentoProducto = 0; cambia = true; }
            if (linea.Aplicar_Dto) { linea.Aplicar_Dto = false; cambia = true; }
            if (linea.NºOferta != null) { linea.NºOferta = null; cambia = true; }
            if (linea.Texto?.Trim() != texto) { linea.Texto = texto; cambia = true; }
            if (pedidoConIva && !string.IsNullOrWhiteSpace(ivaProducto) && linea.IVA?.Trim() != ivaProducto.Trim())
            {
                linea.IVA = ivaProducto.Trim();
                cambia = true;
            }
            return cambia;
        }

        /// <summary>
        /// ¿Suma para el pedido mínimo? Solo productos de verdad: ni cuentas contables (portes, reembolso…), ni ficticios
        /// (cursos, el propio cupón, el cheque regalo), ni el grupo de cursos.
        /// </summary>
        public static bool ComputaParaMinimo(byte? tipoLinea, ProductoParaCupon producto)
        {
            if (tipoLinea != Constantes.TiposLineaVenta.PRODUCTO || producto == null || producto.Ficticio)
            {
                return false;
            }
            return !string.Equals(producto.Grupo?.Trim(), Constantes.Productos.GRUPO_CURSOS, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Total IVA incluido (después de descuentos: el cupón va sobre el neto) de lo que suma para el mínimo.</summary>
        public static decimal TotalComputable(IEnumerable<LinPedidoVta> lineas, IDictionary<string, ProductoParaCupon> productos) =>
            Math.Round(lineas.Where(l => ComputaParaMinimo(l.TipoLinea, Buscar(productos, l.Producto))).Sum(l => l.Total), 2, MidpointRounding.AwayFromZero);

        internal static ProductoParaCupon Buscar(IDictionary<string, ProductoParaCupon> productos, string producto) =>
            producto != null && productos != null && productos.TryGetValue(producto.Trim(), out ProductoParaCupon p) ? p : null;

        /// <summary>
        /// Las reglas duras de usar <paramref name="cupon"/> en el pedido. <paramref name="yaEnEstePedido"/>: ya estaba aplicado
        /// en este pedido (un PUT posterior): entonces no se vuelven a mirar las fechas ni el estado, pero sí el cliente y el mínimo.
        /// <paramref name="comprobarMinimo"/> false (NestoAPI#694): el cupón se gastó en la tienda PrestaShop, que ya aplicó sus reglas
        /// y cobró; su pedido de Nesto no se bloquea por el mínimo.
        /// </summary>
        public static void Comprobar(CuponLeido cupon, string empresa, int pedido, string cliente, DateTime hoy, bool yaEnEstePedido,
            decimal totalComputable, bool comprobarMinimo = true)
        {
            string clienteTrim = cliente?.Trim();
            string codigo = cupon.Codigo?.Trim();
            if (!string.Equals(cupon.Cliente?.Trim(), clienteTrim, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(cupon.Empresa?.Trim(), empresa?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw Error(ERROR_OTRO_CLIENTE, $"El cupón {codigo} es de otro cliente: solo lo puede usar el cliente {cupon.Cliente?.Trim()}.",
                    empresa, pedido, cliente);
            }
            if (!yaEnEstePedido)
            {
                string estado = EstadoEfectivo(cupon, hoy);
                switch (estado)
                {
                    case EstadosCupon.ANULADO:
                        throw Error(ERROR_ANULADO, $"El cupón {codigo} está anulado" +
                            (string.IsNullOrWhiteSpace(cupon.MotivoAnulacion) ? "." : $": {cupon.MotivoAnulacion.Trim()}."), empresa, pedido, cliente);
                    case EstadosCupon.CADUCADO:
                        throw Error(ERROR_CADUCADO, $"El cupón {codigo} se podía usar hasta el {Fecha(cupon.Caducidad)}.", empresa, pedido, cliente);
                    case EstadosCupon.USADO:
                        throw Error(ERROR_YA_USADO, $"El cupón {codigo} {DondeEstaUsado(cupon)}: solo se puede usar una vez.",
                            empresa, pedido, cliente, new Dictionary<string, object> { ["pedidoUso"] = cupon.UsadoEnPedido });
                    case EstadosCupon.EMITIDO:
                        throw Error(ERROR_TODAVIA_NO, $"El cupón {codigo} vale desde el {Fecha(cupon.ValidoDesde)}.", empresa, pedido, cliente);
                }
            }
            // 27/11/26: añadirlo (o un pedido nuevo), el mínimo de hoy (nunca menos que el cupón); si ya estaba en este pedido
            // desde antes del 27/11/26, el de entonces (el pedido 931694 se sigue pudiendo modificar)
            decimal minimo = yaEnEstePedido ? PedidoMinimoEnElPedido(cupon, pedido) : PedidoMinimo(cupon);
            if (comprobarMinimo && minimo > 0 && totalComputable < minimo)
            {
                decimal falta = minimo - totalComputable;
                bool superaAlPedido = MinimoEsElImporte(cupon, minimo);
                string mensaje = superaAlPedido
                    ? MensajeCuponSuperaAlPedido(codigo, cupon.Importe, totalComputable, minimo, cupon.Caducidad)
                    : $"Para usar el cupón {codigo} de {Euros(cupon.Importe)} € el pedido tiene que ser de al menos " +
                        $"{Euros(minimo)} € de productos (IVA incluido, sin contar cursos ni portes). Lleva {Euros(totalComputable)} €: " +
                        $"faltan {Euros(falta)} €.";
                throw Error(ERROR_MINIMO, mensaje, empresa, pedido, cliente,
                    new Dictionary<string, object>
                    {
                        ["minimo"] = minimo,
                        ["totalComputable"] = totalComputable,
                        ["falta"] = falta,
                        ["cuponSuperaAlPedido"] = superaAlPedido
                    });
            }
        }

        /// <summary>
        /// 27/11/26: el rechazo cuando el mínimo es el propio cupón, para el mostrador: «El cupón EV-2611-WGMB es de 100,00 € y este
        /// pedido lleva 62,87 € en productos (IVA incluido, sin contar cursos ni portes). El cupón se usa de una vez y no puede
        /// superar al pedido: guárdelo para un pedido de 100,00 € o más. No caduca hasta el 24/05/2027.»
        /// </summary>
        public static string MensajeCuponSuperaAlPedido(string codigo, decimal importe, decimal totalComputable, decimal minimo, DateTime caducidad) =>
            $"El cupón {codigo?.Trim()} es de {Euros(importe)} € y este pedido lleva {Euros(totalComputable)} € en productos " +
            "(IVA incluido, sin contar cursos ni portes). El cupón se usa de una vez y no puede superar al pedido: guárdelo para un " +
            $"pedido de {Euros(minimo)} € o más. No caduca hasta el {Fecha(caducidad)}.";

        public static string Mensaje(CuponLeido c, string estado)
        {
            switch (estado)
            {
                case EstadosCupon.ACTIVO:
                    return $"Tiene un cupón de {Euros(c.Importe)} € ({c.Codigo?.Trim()}) para un pedido {TextoPedidoMinimo(c)}, " +
                        $"hasta el {Fecha(c.Caducidad)}.";
                case EstadosCupon.EMITIDO:
                    return $"Tiene un cupón de {Euros(c.Importe)} € ({c.Codigo?.Trim()}) que vale desde el {Fecha(c.ValidoDesde)} hasta el {Fecha(c.Caducidad)}.";
                case EstadosCupon.USADO:
                    return $"El cupón {c.Codigo?.Trim()} {DondeEstaUsado(c)}.";
                case EstadosCupon.CADUCADO:
                    return $"El cupón {c.Codigo?.Trim()} se podía usar hasta el {Fecha(c.Caducidad)}.";
                default:
                    return $"El cupón {c.Codigo?.Trim()} está anulado.";
            }
        }

        /// <summary>«ya está aplicado en el pedido 930500» o, gastado en la tienda sin pedido de Nesto todavía (NestoAPI#694), «ya se ha usado en la tienda online».</summary>
        internal static string DondeEstaUsado(CuponLeido c) =>
            c.UsadoEnPedido.HasValue ? $"ya está aplicado en el pedido {c.UsadoEnPedido}" : "ya se ha usado en la tienda online";

        public static CuponDTO ADTO(CuponLeido c, DateTime hoy, string productoCupon)
        {
            string estado = EstadoEfectivo(c, hoy);
            return new CuponDTO
            {
                Id = c.Id,
                Codigo = c.Codigo?.Trim(),
                Empresa = c.Empresa?.Trim(),
                Cliente = c.Cliente?.Trim(),
                Contacto = c.Contacto?.Trim(),
                Importe = c.Importe,
                // Usado: el de su pedido (si se aplicó antes del 27/11/26, el de entonces); si no, el de hoy
                PedidoMinimo = estado == EstadosCupon.USADO ? PedidoMinimoEnElPedido(c, c.UsadoEnPedido ?? 0) : PedidoMinimo(c),
                Origen = c.Origen?.Trim(),
                EventoId = c.EventoId,
                Evento = c.Evento?.Trim(),
                Motivo = c.Motivo,
                FechaEmision = c.FechaEmision,
                ValidoDesde = c.ValidoDesde.Date,
                Caducidad = c.Caducidad.Date,
                Estado = estado,
                SePuedeUsar = estado == EstadosCupon.ACTIVO,
                Mensaje = Mensaje(c, estado),
                Producto = productoCupon,
                TextoLinea = TextoLinea(c),
                UsadoEnPedido = estado == EstadosCupon.USADO ? c.UsadoEnPedido : null,
                FacturaUso = c.FacturaUso?.Trim(),
                FechaUso = estado == EstadosCupon.USADO ? c.FechaUso : null,
                CanalUso = estado == EstadosCupon.USADO ? c.CanalUso?.Trim() : null,
                FacturaOrigen = c.FacturaOrigen?.Trim(),
                Base = Math.Round(PrecioLinea(c.Importe), 2, MidpointRounding.AwayFromZero)
            };
        }

        /// <summary>NestoAPI#614: la línea del cupón resta de la base de Ganavisiones si su producto es de un grupo que las genera.</summary>
        public static decimal RestaDeLaBaseGanavisiones(CuponDTO cupon, ProductoParaCupon productoCupon) =>
            cupon != null && productoCupon?.Grupo != null
                && Constantes.Productos.GRUPOS_BONIFICABLES_CON_GANAVISIONES.Contains(productoCupon.Grupo.Trim())
                ? cupon.Base
                : 0;

        internal static string Euros(decimal importe) => importe.ToString("N2", es);

        internal static string Fecha(DateTime fecha) => fecha.ToString("dd/MM/yyyy", es);

        internal static NestoBusinessException Error(string codigo, string mensaje, string empresa, int pedido, string cliente,
            Dictionary<string, object> datos = null)
        {
            var contexto = new ErrorContext
            {
                ErrorCode = codigo,
                Empresa = empresa?.Trim(),
                Pedido = pedido == 0 ? (int?)null : pedido,
                Cliente = cliente?.Trim()
            };
            if (datos != null)
            {
                foreach (KeyValuePair<string, object> dato in datos)
                {
                    contexto.AdditionalData[dato.Key] = dato.Value;
                }
            }
            return new NestoBusinessException(mensaje, contexto);
        }
    }
}
