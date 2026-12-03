using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#912: la línea de regalo de bienvenida que Nesto (plantilla de venta y pedido nuevo) y NestoApp (plantilla) PROPONEN en el
    /// primer pedido de un cliente. Lo que devuelve GET api/PedidosVenta/RegaloPrimerPedido; null (204) si no aplica.
    /// </summary>
    public class RegaloPrimerPedidoDTO
    {
        public string Producto { get; set; }
        /// <summary>El nombre del producto (el texto de la línea).</summary>
        public string Texto { get; set; }
        public int Cantidad { get; set; } = 1;
        /// <summary>El PVP de la ficha (el precio de la línea, como el de una muestra).</summary>
        public decimal Precio { get; set; }
        /// <summary>En tanto por uno: 1 = 100 %. Es el descuento de producto que el motor ya pone a las muestras (MMP).</summary>
        public decimal Descuento { get; set; } = 1;
        public bool AplicarDescuento { get; set; } = true;
        /// <summary>El IVA repercutido de la ficha (G21, R10…).</summary>
        public string Iva { get; set; }
        public string Familia { get; set; }
        public string Grupo { get; set; }
        public string Subgrupo { get; set; }
        /// <summary>De usted, listo para enseñar junto a la línea.</summary>
        public string Motivo { get; set; }
        /// <summary>El almacén por el que se ha preguntado el stock (null = todas las sedes).</summary>
        public string Almacen { get; set; }
        /// <summary>Lo que se puede regalar (el mismo cálculo que el validador de regalos sin stock); 0 si no hay.</summary>
        public int Disponible { get; set; }
        public bool HayStock { get; set; }
        /// <summary>Si no hay stock: qué pasará al guardar (de usted). Null si hay stock.</summary>
        public string AvisoStock { get; set; }
    }

    /// <summary>NestoAPI#912: LA REGLA (pura) del regalo de bienvenida en el primer pedido de un cliente.</summary>
    public static class ReglaRegaloPrimerPedido
    {
        public const string MOTIVO = "Regalo de bienvenida por su primer pedido";

        /// <summary>El producto de bienvenida del parámetro, sin relleno; null si está vacío (función apagada).</summary>
        public static string ProductoConfigurado(string valor)
        {
            string limpio = valor?.Trim();
            return string.IsNullOrEmpty(limpio) ? null : limpio;
        }

        /// <summary>Vendible = la ficha existe y su estado es 0 o más (null o negativo, no se propone).</summary>
        public static bool EsVendible(Producto ficha) => ficha != null && ficha.Estado.HasValue && ficha.Estado.Value >= 0;

        /// <summary>
        /// Unidades del producto que van de regalo en el pedido: líneas de producto, con cantidad, a base imponible 0 y sin oferta (la misma
        /// definición de «regalo» que <see cref="ValidadorRegaloSinStock.EsRegalo"/>).
        /// </summary>
        public static int UnidadesDeRegalo(PedidoVentaDTO pedido, string producto)
        {
            string buscado = producto?.Trim();
            if (pedido?.Lineas == null || string.IsNullOrEmpty(buscado))
            {
                return 0;
            }
            return pedido.Lineas
                .Where(l => l != null && ValidadorRegaloSinStock.EsRegalo(l)
                    && string.Equals(l.Producto.Trim(), buscado, StringComparison.OrdinalIgnoreCase))
                .Sum(l => l.Cantidad);
        }

        /// <summary>
        /// Las unidades que NO cuentan para el 5 % de material promocional: UNA, si el pedido lleva de regalo el producto de bienvenida y es
        /// de verdad el primer pedido del cliente; 0 en cualquier otro caso. La segunda unidad y siguientes cuentan como siempre.
        /// <paramref name="esPrimerPedido"/> solo se pregunta si el pedido lleva el regalo (es la consulta a la base de datos).
        /// </summary>
        public static int UnidadesExentas(PedidoVentaDTO pedido, string productoBienvenida, Func<bool> esPrimerPedido)
        {
            if (string.IsNullOrWhiteSpace(productoBienvenida) || esPrimerPedido == null)
            {
                return 0;
            }
            return UnidadesDeRegalo(pedido, productoBienvenida) > 0 && esPrimerPedido() ? 1 : 0;
        }

        /// <summary>
        /// La propuesta: null si no hay producto configurado, no es el primer pedido o la ficha no es vendible. Sin stock se propone igual,
        /// con <see cref="RegaloPrimerPedidoDTO.AvisoStock"/> (salvo producto ficticio, que no lleva stock).
        /// </summary>
        public static RegaloPrimerPedidoDTO Proponer(string productoBienvenida, Producto ficha, bool esPrimerPedido, int disponible, string almacen)
        {
            if (string.IsNullOrWhiteSpace(productoBienvenida) || !esPrimerPedido || !EsVendible(ficha))
            {
                return null;
            }
            string producto = productoBienvenida.Trim();
            bool hayStock = ficha.Ficticio || disponible >= 1;
            return new RegaloPrimerPedidoDTO
            {
                Producto = producto,
                Texto = ficha.Nombre?.Trim(),
                Cantidad = 1,
                Precio = ficha.PVP ?? 0,
                Descuento = 1,
                AplicarDescuento = true,
                Iva = ficha.IVA_Repercutido?.Trim(),
                Familia = ficha.Familia?.Trim(),
                Grupo = ficha.Grupo?.Trim(),
                Subgrupo = ficha.SubGrupo?.Trim(),
                Motivo = MOTIVO,
                Almacen = string.IsNullOrWhiteSpace(almacen) ? null : almacen.Trim(),
                Disponible = Math.Max(0, disponible),
                HayStock = hayStock,
                AvisoStock = hayStock ? null : TextoSinStock(producto, ficha.Nombre, almacen)
            };
        }

        public static string TextoSinStock(string producto, string nombre, string almacen)
        {
            string quien = string.IsNullOrWhiteSpace(nombre) ? producto?.Trim() : $"{producto?.Trim()} {nombre.Trim()}";
            string donde = string.IsNullOrWhiteSpace(almacen) ? "en ningún almacén" : $"en {almacen.Trim()}";
            return $"Ahora mismo no hay stock del regalo de bienvenida ({quien}) {donde}: si lo deja en el pedido, al guardarlo le dirá " +
                "que no se puede regalar sin stock. Quítelo del pedido si no quiere esperar.";
        }
    }

    /// <summary>NestoAPI#912: lo que se lee de la base de datos para el regalo de bienvenida (sustituible en los tests).</summary>
    public interface IRepositorioRegaloPrimerPedido
    {
        /// <summary>El valor de ParametrosUsuario empresa 1, «(defecto)», <see cref="RegaloPrimerPedido.CLAVE"/>; null sin fila o vacío.</summary>
        string LeerProductoBienvenida();
        /// <summary>El cliente y todas sus fichas equivalentes (cambio de forma fiscal, duplicados: #876). Nunca vacía.</summary>
        IReadOnlyList<string> ClientesEquivalentes(string empresa, string cliente);
        /// <summary>
        /// ¿Alguna de esas fichas tiene alguna línea de producto que no sea presupuesto (Estado &gt;= -1, TipoLinea 1) en la empresa o en
        /// su espejo, de un pedido anterior a <paramref name="pedido"/> (0 = pedido nuevo: cualquiera)?
        /// </summary>
        bool TieneLineasAnteriores(string empresa, IReadOnlyList<string> clientes, int pedido);
    }

    public class RepositorioRegaloPrimerPedidoSql : IRepositorioRegaloPrimerPedido
    {
        /// <summary>
        /// UNA consulta que corta en la primera línea (TOP 1, sin ORDER BY) por Empresa + Nº Cliente, sin bloqueos. Clientes con
        /// parámetros (char 10, como la columna, para que use el índice por cliente).
        /// </summary>
        internal static string Sql(int clientes, bool conPedido)
        {
            string lista = string.Join(", ", Enumerable.Range(0, Math.Max(1, clientes)).Select(i => "@c" + i));
            return "SELECT TOP (1) 1 FROM LinPedidoVta WITH (NOLOCK) " +
                "WHERE Empresa IN (@empresa, @espejo) AND [Nº Cliente] IN (" + lista + ") " +
                "AND TipoLinea = @tipoLinea AND Estado >= @pendiente" +
                (conPedido ? " AND [Número] < @pedido" : string.Empty);
        }

        public string LeerProductoBienvenida()
        {
            // Como el interruptor del correo del pedido: la lectura va fuera de la transacción de quien guarda (si no, MSDTC).
            using (new TransactionScope(TransactionScopeOption.Suppress))
            {
                return new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, RegaloPrimerPedido.CLAVE);
            }
        }

        public IReadOnlyList<string> ClientesEquivalentes(string empresa, string cliente)
        {
            using (new TransactionScope(TransactionScopeOption.Suppress))
            {
                // ClientesEquivalentes nunca lanza (sin tabla o con fallo: solo el cliente) y cachea los enlaces 5 min por empresa
                return Task.Run(() => new ClientesEquivalentes().Todas(empresa, cliente)).GetAwaiter().GetResult();
            }
        }

        public bool TieneLineasAnteriores(string empresa, IReadOnlyList<string> clientes, int pedido)
        {
            List<string> lista = (clientes ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!lista.Any())
            {
                return false;
            }
            using (new TransactionScope(TransactionScopeOption.Suppress))
            using (var db = new NVEntities())
            {
                var parametros = new List<object>
                {
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() },
                    new SqlParameter("@espejo", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO },
                    new SqlParameter("@tipoLinea", SqlDbType.TinyInt) { Value = (byte)Constantes.TiposLineaVenta.PRODUCTO },
                    new SqlParameter("@pendiente", SqlDbType.SmallInt) { Value = Constantes.EstadosLineaVenta.PENDIENTE }
                };
                for (int i = 0; i < lista.Count; i++)
                {
                    parametros.Add(new SqlParameter("@c" + i, SqlDbType.Char, 10) { Value = lista[i] });
                }
                if (pedido > 0)
                {
                    parametros.Add(new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido });
                }
                return db.Database.SqlQuery<int>(Sql(lista.Count, pedido > 0), parametros.ToArray()).ToList().Any();
            }
        }
    }

    /// <summary>
    /// NestoAPI#912: el producto de bienvenida (por DATO) y «¿es el primer pedido?», con cachés cortas. Lo usan el GET de la propuesta, el
    /// validador de aceptación <see cref="ValidadorRegaloPrimerPedido"/> y el 5 % de <see cref="ValidadorMuestrasYMaterialPromocional"/>.
    /// Nunca lanza: si no se puede leer, la función queda apagada (el planning cuenta para el 5 % como cualquier muestra) y va a ELMAH.
    /// </summary>
    public static class RegaloPrimerPedido
    {
        /// <summary>ParametrosUsuario empresa 1, «(defecto)». Vacío o sin fila = apagado. Carlos lo enciende con «39322» (PLANNING NV).</summary>
        public const string CLAVE = "PedidoVenta.ProductoBienvenida";
        internal static readonly TimeSpan CACHE_PRODUCTO = TimeSpan.FromSeconds(60);
        /// <summary>
        /// Solo para no repetir la consulta dentro de la misma validación (las sugerencias validan el pedido una vez por candidata). Corta a
        /// propósito: un segundo pedido creado justo después del primero no debe heredar el «es el primero».
        /// </summary>
        internal static readonly TimeSpan CACHE_PRIMER_PEDIDO = TimeSpan.FromSeconds(10);

        /// <summary>Sustituible en los tests.</summary>
        internal static IRepositorioRegaloPrimerPedido Repositorio { get; set; } = new RepositorioRegaloPrimerPedidoSql();
        internal static Func<DateTime> Ahora { get; set; } = () => DateTime.UtcNow;

        private static readonly object candado = new object();
        private static string productoEnCache;
        private static DateTime productoCaduca = DateTime.MinValue;
        private static bool errorProductoAvisado;
        private static readonly Dictionary<string, (bool EsPrimero, DateTime Caduca)> primerosEnCache =
            new Dictionary<string, (bool, DateTime)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Tira las cachés (tests).</summary>
        internal static void Invalidar()
        {
            lock (candado)
            {
                productoEnCache = null;
                productoCaduca = DateTime.MinValue;
                primerosEnCache.Clear();
            }
        }

        /// <summary>El producto de bienvenida; null = función apagada.</summary>
        public static string ProductoBienvenida()
        {
            DateTime ahora = Ahora();
            lock (candado)
            {
                if (ahora < productoCaduca)
                {
                    return productoEnCache;
                }
            }
            string leido;
            try
            {
                leido = ReglaRegaloPrimerPedido.ProductoConfigurado(Repositorio.LeerProductoBienvenida());
                errorProductoAvisado = false;
            }
            catch (Exception ex)
            {
                leido = null;
                if (!errorProductoAvisado)
                {
                    errorProductoAvisado = true;
                    RegistrarError(new Exception($"[Regalo primer pedido #912] No se ha podido leer {CLAVE}; queda apagado: {ex.Message}", ex));
                }
            }
            lock (candado)
            {
                productoEnCache = leido;
                productoCaduca = ahora.Add(CACHE_PRODUCTO);
            }
            return leido;
        }

        /// <summary>
        /// ¿El pedido <paramref name="pedido"/> (0 = nuevo) es el primero del cliente, contando todos sus contactos y sus fichas equivalentes?
        /// Si no se puede saber, false (lo prudente: el regalo cuenta como siempre y no se propone). <paramref name="usarCache"/> false (la
        /// propuesta del GET): siempre a la base de datos.
        /// </summary>
        public static bool EsPrimerPedido(string empresa, string cliente, int pedido, bool usarCache = true)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return false;
            }
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string clave = $"{emp}|{cliente.Trim()}|{pedido}";
            DateTime ahora = Ahora();
            lock (candado)
            {
                if (usarCache && primerosEnCache.TryGetValue(clave, out var guardado) && ahora < guardado.Caduca)
                {
                    return guardado.EsPrimero;
                }
            }
            bool esPrimero;
            try
            {
                IReadOnlyList<string> clientes = Repositorio.ClientesEquivalentes(emp, cliente.Trim());
                if (clientes == null || !clientes.Any())
                {
                    clientes = new List<string> { cliente.Trim() };
                }
                esPrimero = !Repositorio.TieneLineasAnteriores(emp, clientes, pedido);
            }
            catch (Exception ex)
            {
                RegistrarError(new Exception($"[Regalo primer pedido #912] No se ha podido saber si el pedido {pedido} es el primero del " +
                    $"cliente {cliente.Trim()}; se trata como si no lo fuera: {ex.Message}", ex));
                return false;
            }
            lock (candado)
            {
                if (primerosEnCache.Count > 500)
                {
                    primerosEnCache.Clear();
                }
                primerosEnCache[clave] = (esPrimero, ahora.Add(CACHE_PRIMER_PEDIDO));
            }
            return esPrimero;
        }

        /// <summary>
        /// Las unidades del producto de bienvenida que no cuentan para el 5 % en este pedido (0 o 1) y el producto. Solo consulta la base de
        /// datos si el pedido lleva ese producto de regalo.
        /// </summary>
        public static (string Producto, int Unidades) Exencion(PedidoVentaDTO pedido)
        {
            if (pedido?.Lineas == null || !pedido.Lineas.Any(l => l != null && ValidadorRegaloSinStock.EsRegalo(l)))
            {
                return (null, 0);
            }
            string producto = ProductoBienvenida();
            int unidades = ReglaRegaloPrimerPedido.UnidadesExentas(pedido, producto,
                () => EsPrimerPedido(pedido.empresa, pedido.cliente, pedido.numero));
            return (unidades > 0 ? producto : null, unidades);
        }

        private static void RegistrarError(Exception ex)
        {
            try
            {
                ElmahHelper.Log(ex);
            }
            catch
            {
                // Sin ELMAH (tests): no pasa nada
            }
        }
    }

    /// <summary>NestoAPI#912: la propuesta para el GET (solo lectura).</summary>
    public static class ServicioRegaloPrimerPedido
    {
        /// <summary>
        /// La línea de regalo que proponer o null. <paramref name="servicio"/>: el de precios (ficha y stock, el mismo núcleo que los
        /// validadores). <paramref name="almacen"/> opcional: sin él, el stock de todas las sedes.
        /// </summary>
        public static RegaloPrimerPedidoDTO Consultar(string empresa, string cliente, int pedido, string almacen, IServicioPrecios servicio)
        {
            string producto = RegaloPrimerPedido.ProductoBienvenida();
            if (producto == null || string.IsNullOrWhiteSpace(cliente) || servicio == null)
            {
                return null;
            }
            Producto ficha;
            try
            {
                ficha = servicio.BuscarProducto(producto);
            }
            catch (InvalidOperationException)
            {
                ficha = null; // el producto del parámetro no existe
            }
            if (!ReglaRegaloPrimerPedido.EsVendible(ficha) || !RegaloPrimerPedido.EsPrimerPedido(empresa, cliente, pedido, usarCache: false))
            {
                return null;
            }
            int disponible = ficha.Ficticio ? 0 : servicio.BuscarStockDisponibleParaRegalar(producto, string.IsNullOrWhiteSpace(almacen) ? null : almacen.Trim());
            return ReglaRegaloPrimerPedido.Proponer(producto, ficha, true, disponible, almacen);
        }
    }
}
