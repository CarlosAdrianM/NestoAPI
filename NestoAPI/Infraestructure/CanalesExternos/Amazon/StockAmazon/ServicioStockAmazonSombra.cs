using NestoAPI.Infraestructure.Productos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>La ficha de un producto, lo justo para la regla.</summary>
    public class FichaProductoAmazon
    {
        public string Producto { get; set; }
        public short? Estado { get; set; }
        public bool Ficticio { get; set; }
    }

    /// <summary>Un componente de un kit (tabla Kits, empresa 1).</summary>
    public class ComponenteKitAmazon
    {
        public string Kit { get; set; }
        public string Componente { get; set; }
        public int Cantidad { get; set; }
    }

    /// <summary>Lo que se lee de Nesto para calcular. Solo lectura.</summary>
    public interface ILectorDatosStockAmazon
    {
        /// <summary>Las fichas de la empresa 1 de esos productos (las que no vienen, no existen).</summary>
        List<FichaProductoAmazon> LeerFichas(IReadOnlyList<string> productos);
        /// <summary>Los componentes de los que sean kits.</summary>
        List<ComponenteKitAmazon> LeerComponentes(IReadOnlyList<string> productos);
        /// <summary>Al revés: los kits (no ficticios) que contienen alguno de esos productos.</summary>
        List<ComponenteKitAmazon> LeerKitsQueContienen(IReadOnlyList<string> componentes);
        /// <summary>Stock, pendiente de entregar y de reposición por producto y almacén, empresas 1 y 3 (el lector de #818/1555).</summary>
        List<CantidadesStockAlmacen> LeerStocks(IReadOnlyList<string> productos, IReadOnlyList<string> almacenes);
    }

    /// <summary>
    /// Solo lectura (NOLOCK). El stock va por <see cref="LectorDisponiblesProductosSql"/> (las mismas cuentas que la ficha y la pestaña
    /// «Kit»), por tandas de <see cref="TANDA"/> productos (un parámetro por producto; SQL Server admite 2.100).
    /// </summary>
    public class LectorDatosStockAmazonSql : ILectorDatosStockAmazon
    {
        public const int TANDA = ReglaDisponiblesProductos.MAXIMO_PRODUCTOS;

        internal const string SQL_FICHAS = @"
SELECT RTRIM(p.[Número]) AS Producto, p.Estado, p.Ficticio
FROM Productos p WITH (NOLOCK)
WHERE p.Empresa = @empresa AND p.[Número] IN ({PRODUCTOS})";

        internal const string SQL_KITS = @"
SELECT RTRIM(k.[Número]) AS Kit, RTRIM(k.[NúmeroAsociado]) AS Componente, CAST(k.Cantidad AS int) AS Cantidad
FROM Kits k WITH (NOLOCK)
WHERE k.Empresa = @empresa AND k.[Número] IN ({PRODUCTOS})";

        /// <summary>Sin filtrar el estado del kit: uno anulado con unidades montadas es justo el que se desmonta (29/12/26).</summary>
        internal const string SQL_KITS_QUE_CONTIENEN = @"
SELECT RTRIM(k.[Número]) AS Kit, RTRIM(k.[NúmeroAsociado]) AS Componente, CAST(k.Cantidad AS int) AS Cantidad
FROM Kits k WITH (NOLOCK)
INNER JOIN Productos p WITH (NOLOCK) ON p.Empresa = k.Empresa AND p.[Número] = k.[Número]
WHERE k.Empresa = @empresa AND k.[NúmeroAsociado] IN ({PRODUCTOS}) AND p.Ficticio = 0";

        private readonly string cadenaConexion;
        private readonly ILectorDisponiblesProductos lectorStocks;

        public LectorDatosStockAmazonSql(string cadenaConexion, ILectorDisponiblesProductos lectorStocks = null)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
            this.lectorStocks = lectorStocks ?? new LectorDisponiblesProductosSql(cadenaConexion);
        }

        public static LectorDatosStockAmazonSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new LectorDatosStockAmazonSql(origen.ConnectionString);
        }

        internal static IEnumerable<List<string>> Tandas(IReadOnlyList<string> productos)
        {
            for (int i = 0; i < (productos?.Count ?? 0); i += TANDA)
            {
                yield return productos.Skip(i).Take(TANDA).ToList();
            }
        }

        internal static string ConstruirSql(string plantilla, int numeroProductos)
            => plantilla.Replace("{PRODUCTOS}", string.Join(", ", Enumerable.Range(0, numeroProductos).Select(i => "@p" + i)));

        public List<FichaProductoAmazon> LeerFichas(IReadOnlyList<string> productos)
        {
            var fichas = new List<FichaProductoAmazon>();
            foreach (List<string> tanda in Tandas(productos))
            {
                Leer(SQL_FICHAS, tanda, lector => fichas.Add(new FichaProductoAmazon
                {
                    Producto = lector.GetString(0),
                    Estado = lector.IsDBNull(1) ? (short?)null : lector.GetInt16(1),
                    Ficticio = !lector.IsDBNull(2) && lector.GetBoolean(2)
                }));
            }
            return fichas;
        }

        public List<ComponenteKitAmazon> LeerComponentes(IReadOnlyList<string> productos) => LeerKits(SQL_KITS, productos);

        public List<ComponenteKitAmazon> LeerKitsQueContienen(IReadOnlyList<string> componentes) => LeerKits(SQL_KITS_QUE_CONTIENEN, componentes);

        private List<ComponenteKitAmazon> LeerKits(string sql, IReadOnlyList<string> productos)
        {
            var componentes = new List<ComponenteKitAmazon>();
            foreach (List<string> tanda in Tandas(productos))
            {
                Leer(sql, tanda, lector => componentes.Add(new ComponenteKitAmazon
                {
                    Kit = lector.GetString(0),
                    Componente = lector.GetString(1),
                    Cantidad = lector.GetInt32(2)
                }));
            }
            return componentes;
        }

        public List<CantidadesStockAlmacen> LeerStocks(IReadOnlyList<string> productos, IReadOnlyList<string> almacenes)
        {
            var filas = new List<CantidadesStockAlmacen>();
            foreach (List<string> tanda in Tandas(productos))
            {
                filas.AddRange(lectorStocks.Leer(tanda, almacenes));
            }
            return filas;
        }

        private void Leer(string plantilla, List<string> tanda, Action<SqlDataReader> fila)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(ConstruirSql(plantilla, tanda.Count), conexion))
            {
                comando.CommandTimeout = 120;
                comando.Parameters.AddWithValue("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO);
                for (int i = 0; i < tanda.Count; i++)
                {
                    comando.Parameters.AddWithValue("@p" + i, tanda[i]);
                }
                conexion.Open();
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        fila(lector);
                    }
                }
            }
        }
    }

    /// <summary>El resultado de una pasada en sombra.</summary>
    public class ResultadoStockAmazonSombra
    {
        public DateTime Calculado { get; set; }
        public string InformeAmazon { get; set; }
        public DateTime? FechaInformeAmazonUtc { get; set; }
        public string EstrategiaDuplicados { get; set; }
        public ResumenStockAmazonDTO Resumen { get; set; } = new ResumenStockAmazonDTO();
        public List<DiferenciaStockAmazonDTO> Diferencias { get; set; } = new List<DiferenciaStockAmazonDTO>();
        /// <summary>Enrique 03/12/26: todos los SKU de envío propio con sufijo «/N», cuadren o no (<see cref="ComparadorStockAmazon.ConSufijo"/>).</summary>
        public List<DiferenciaStockAmazonDTO> ConSufijo { get; set; } = new List<DiferenciaStockAmazonDTO>();
        /// <summary>Todos los listados del informe con lo calculado, cuadren o no (<see cref="ComparadorStockAmazon.Todos"/>): lo que consume la
        /// subida (corte 3). No sale en el GET de la sombra.</summary>
        public List<DiferenciaStockAmazonDTO> Todos { get; set; } = new List<DiferenciaStockAmazonDTO>();
        /// <summary>Lo que ha hecho la subida automática en esta pasada, para el correo; null si está apagada.</summary>
        public InformeSubidaStockAmazon Subida { get; set; }
    }

    /// <summary>
    /// NestoAPI#917 corte 2, EN SOMBRA Y DE SOLO LECTURA: lee los listados de Amazon, calcula con <see cref="ReglaStockAmazon"/> la
    /// cantidad que mandaría a cada SKU y saca las diferencias. No escribe nada en Amazon ni en Nesto.
    /// </summary>
    public class ServicioStockAmazonSombra
    {
        private readonly ILectorListadosAmazon listados;
        private readonly ILectorDatosStockAmazon datos;
        private readonly ReglaStockAmazon regla;
        private readonly Func<DateTime> ahora;

        public ServicioStockAmazonSombra(ILectorListadosAmazon listados, ILectorDatosStockAmazon datos, ReglaStockAmazon regla = null,
            Func<DateTime> ahora = null)
        {
            this.listados = listados ?? throw new ArgumentNullException(nameof(listados));
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.regla = regla ?? new ReglaStockAmazon();
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public static ServicioStockAmazonSombra Crear(NVEntities db)
        {
            return new ServicioStockAmazonSombra(
                new LectorListadosAmazonSpApi(new AmazonInformesGateway(new AmazonCredencialStore(db))),
                LectorDatosStockAmazonSql.DesdeConfiguracion());
        }

        public async Task<ResultadoStockAmazonSombra> CalcularAsync(bool refrescarInforme)
        {
            InformeListadosAmazon informe = await listados.LeerAsync(refrescarInforme).ConfigureAwait(false);
            List<ListadoAmazon> todos = informe?.Listados ?? new List<ListadoAmazon>();
            List<CantidadSkuAmazon> calculadas = Calcular(todos);
            (ResumenStockAmazonDTO resumen, List<DiferenciaStockAmazonDTO> diferencias) = ComparadorStockAmazon.Comparar(todos, calculadas);
            return new ResultadoStockAmazonSombra
            {
                Calculado = ahora(),
                InformeAmazon = informe?.ReportId,
                FechaInformeAmazonUtc = informe?.FechaInformeUtc,
                EstrategiaDuplicados = regla.Estrategia.Nombre,
                Resumen = resumen,
                Diferencias = diferencias,
                ConSufijo = ComparadorStockAmazon.ConSufijo(todos, calculadas),
                Todos = ComparadorStockAmazon.Todos(todos, calculadas)
            };
        }

        /// <summary>Lo que se mandaría a cada SKU (los de FBA y los no reconocidos, con cantidad null).</summary>
        internal List<CantidadSkuAmazon> Calcular(IReadOnlyList<ListadoAmazon> todos)
        {
            List<SkuAmazon> skus = todos.Select(l => InterpreteSkuAmazon.Interpretar(l.Sku, l.EsFba)).ToList();
            List<string> productos = skus
                .Where(s => s.Tipo != TipoSkuAmazon.Fba && s.Tipo != TipoSkuAmazon.NoReconocido && !string.IsNullOrEmpty(s.Producto))
                .SelectMany(s => s.Tipo == TipoSkuAmazon.Lote ? s.Piezas.Select(p => p.Producto) : new[] { s.Producto })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var fichas = (productos.Count == 0 ? new List<FichaProductoAmazon>() : datos.LeerFichas(productos))
                .GroupBy(f => f.Producto?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            List<string> existentes = productos.Where(fichas.ContainsKey).ToList();
            var componentesPorKit = (existentes.Count == 0 ? new List<ComponenteKitAmazon>() : datos.LeerComponentes(existentes))
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Kit))
                .GroupBy(c => c.Kit.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            // Los kits que contienen cada producto, estén o no en Amazon: de ellos solo se mira su propio stock (un nivel, sin recursión).
            var kitsPorComponente = (existentes.Count == 0 ? new List<ComponenteKitAmazon>() : datos.LeerKitsQueContienen(existentes))
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Kit) && !string.IsNullOrWhiteSpace(c.Componente))
                .GroupBy(c => c.Componente.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            List<string> conStock = existentes
                .Concat(componentesPorKit.Values.SelectMany(l => l).Select(c => c.Componente?.Trim()).Where(c => !string.IsNullOrEmpty(c)))
                .Concat(kitsPorComponente.Values.SelectMany(l => l).Select(c => c.Kit.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            IReadOnlyList<string> almacenes = ReglaDisponiblesProductos.ALMACENES;
            List<DisponibleProductoDTO> disponibles = ReglaDisponiblesProductos.Montar(conStock, almacenes,
                conStock.Count == 0 ? new List<CantidadesStockAlmacen>() : datos.LeerStocks(conStock, almacenes));
            var stockPorProducto = disponibles.ToDictionary(d => d.Producto, StringComparer.OrdinalIgnoreCase);

            EntradaStockAmazon EntradaDe(string producto, List<SkuAmazon> skusProducto)
                => Entrada(producto, skusProducto, fichas, componentesPorKit, kitsPorComponente, stockPorProducto);

            List<SkuAmazon> lotes = skus.Where(s => s.Tipo == TipoSkuAmazon.Lote).ToList();
            Dictionary<string, DisponibleAmazon> disponiblePorPieza = lotes
                .SelectMany(l => l.Piezas)
                .Select(p => p.Producto)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(p => p, p => ReglaStockAmazon.Disponible(EntradaDe(p, new List<SkuAmazon>())), StringComparer.OrdinalIgnoreCase);

            List<CantidadSkuAmazon> resultado = lotes.Select(l => ReglaStockAmazon.CalcularLote(l, disponiblePorPieza)).ToList();
            foreach (IGrouping<string, SkuAmazon> grupo in skus.Where(s => s.Tipo != TipoSkuAmazon.Lote).GroupBy(s => s.Producto ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                List<SkuAmazon> skusProducto = grupo.ToList();
                if (string.IsNullOrEmpty(grupo.Key) || skusProducto.All(s => s.Tipo == TipoSkuAmazon.Fba || s.Tipo == TipoSkuAmazon.NoReconocido))
                {
                    resultado.AddRange(skusProducto.Select(s => new CantidadSkuAmazon
                    {
                        Sku = s.Sku,
                        Producto = s.Producto,
                        Tipo = s.Tipo,
                        UnidadesPorPack = s.UnidadesPorPack,
                        DiasTramitacion = ReglaStockAmazon.DIAS_TRAMITACION_ALGETE,
                        Origen = OrigenStockAmazon.SinStock
                    }));
                    continue;
                }
                resultado.AddRange(regla.Calcular(EntradaDe(grupo.Key, skusProducto)));
            }
            return resultado;
        }

        private static EntradaStockAmazon Entrada(string producto, List<SkuAmazon> skus, Dictionary<string, FichaProductoAmazon> fichas,
            Dictionary<string, List<ComponenteKitAmazon>> componentesPorKit, Dictionary<string, List<ComponenteKitAmazon>> kitsPorComponente,
            Dictionary<string, DisponibleProductoDTO> stockPorProducto)
        {
            var entrada = new EntradaStockAmazon { Producto = producto, Skus = skus };
            if (!fichas.TryGetValue(producto, out FichaProductoAmazon ficha))
            {
                entrada.Existe = false;
                return entrada;
            }
            entrada.Estado = ficha.Estado;
            entrada.Ficticio = ficha.Ficticio;
            entrada.Stocks = StocksDe(producto, stockPorProducto);
            if (componentesPorKit.TryGetValue(producto, out List<ComponenteKitAmazon> componentes))
            {
                foreach (ComponenteKitAmazon c in componentes)
                {
                    string componente = c.Componente?.Trim() ?? string.Empty;
                    entrada.Componentes.Add(new ProductoKit { ProductoId = componente, Cantidad = c.Cantidad });
                    ProductoDTO.StockProducto alg = StocksDe(componente, stockPorProducto)
                        .FirstOrDefault(s => string.Equals(s.Almacen, Constantes.Productos.ALMACEN_POR_DEFECTO, StringComparison.OrdinalIgnoreCase));
                    entrada.DisponibleAlgeteComponentes[componente] = alg?.CantidadDisponible ?? 0;
                }
            }
            if (kitsPorComponente.TryGetValue(producto, out List<ComponenteKitAmazon> kits))
            {
                entrada.KitsQueLoContienen = kits
                    .Select(k => new KitQueContieneAmazon { Kit = k.Kit.Trim(), Cantidad = k.Cantidad, Stocks = StocksDe(k.Kit.Trim(), stockPorProducto) })
                    .ToList();
            }
            return entrada;
        }

        private static List<ProductoDTO.StockProducto> StocksDe(string producto, Dictionary<string, DisponibleProductoDTO> stockPorProducto)
        {
            if (!stockPorProducto.TryGetValue(producto ?? string.Empty, out DisponibleProductoDTO d))
            {
                return new List<ProductoDTO.StockProducto>();
            }
            return d.Almacenes.Select(a => new ProductoDTO.StockProducto
            {
                Almacen = a.Almacen,
                Stock = a.Stock,
                PendienteEntregar = a.PendienteEntregar,
                PendienteReposicion = a.PendienteReposicion
            }).ToList();
        }
    }

    /// <summary>
    /// El interruptor: ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. Sin fila o con cualquier valor que no sea «0»,
    /// ENCENDIDO (es solo lectura). «0»: ni el job ni el endpoint calculan nada. Caché de 5 minutos (<see cref="InterruptorCacheado"/>).
    /// </summary>
    public static class InterruptorStockAmazonSombra
    {
        public const string CLAVE = "CanalesExternos.Amazon.StockSombra";
        internal const string USUARIO_DEFECTO = "(defecto)";

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<bool> Sustituto { get; set; }

        private static readonly InterruptorCacheado interruptor = new InterruptorCacheado(
            () => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE),
            TimeSpan.FromMinutes(5));

        public static bool Encendido() => Sustituto != null ? Sustituto() : interruptor.EstaActivo();
    }

    /// <summary>
    /// La última pasada, en memoria, para que el endpoint no relance el cálculo (unos 37.000 listados y ~75 tandas de stock) en cada
    /// llamada. Una sola pasada a la vez.
    /// </summary>
    public static class CacheStockAmazonSombra
    {
        public const int HORAS_VALIDEZ = 12;
        private static readonly SemaphoreSlim unaALaVez = new SemaphoreSlim(1, 1);
        private static ResultadoStockAmazonSombra ultimo;

        internal static void Vaciar() => ultimo = null;

        public static async Task<ResultadoStockAmazonSombra> ObtenerAsync(Func<Task<ResultadoStockAmazonSombra>> calcular, bool recalcular,
            DateTime ahora)
        {
            ResultadoStockAmazonSombra actual = ultimo;
            if (!recalcular && actual != null && ahora - actual.Calculado < TimeSpan.FromHours(HORAS_VALIDEZ))
            {
                return actual;
            }
            await unaALaVez.WaitAsync().ConfigureAwait(false);
            try
            {
                actual = ultimo;
                if (!recalcular && actual != null && ahora - actual.Calculado < TimeSpan.FromHours(HORAS_VALIDEZ))
                {
                    return actual;
                }
                ResultadoStockAmazonSombra nuevo = await calcular().ConfigureAwait(false);
                ultimo = nuevo;
                return nuevo;
            }
            finally
            {
                unaALaVez.Release();
            }
        }
    }

    /// <summary>
    /// El job diario (Hangfire): una pasada en sombra con un informe de Amazon nuevo y el resumen a ELMAH con la etiqueta
    /// <see cref="ETIQUETA"/> (informativo, no es un error). Apagado con el interruptor, no hace nada.
    /// </summary>
    public static class StockAmazonSombraJobsService
    {
        public const string JOB_ID = "amazon-stock-sombra";
        /// <summary>Todos los días a las 6:40 de Madrid (antes de que se mire y fuera de horario).</summary>
        public const string CRON = "40 6 * * *";
        public const string ETIQUETA = "[Stock Amazon en sombra]";
        public const int DIFERENCIAS_EN_ELMAH = 25;

        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            if (!InterruptorStockAmazonSombra.Encendido())
            {
                return;
            }
            try
            {
                using (var db = new NVEntities())
                {
                    ServicioStockAmazonSombra servicio = ServicioStockAmazonSombra.Crear(db);
                    ResultadoStockAmazonSombra resultado = await CacheStockAmazonSombra
                        .ObtenerAsync(() => servicio.CalcularAsync(refrescarInforme: true), recalcular: true, DateTime.Now)
                        .ConfigureAwait(false);
                    ElmahHelper.Log(new Exception(Resumen(resultado)));
                    resultado.Subida = await SubidaStockAmazonJobsService.TrasLaSombra(resultado).ConfigureAwait(false);
                    MandarCorreoDelDia(resultado);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ETIQUETA} La pasada diaria ha fallado: {ex.Message}", ex));
                SubidaStockAmazonJobsService.SombraFallida();
            }
        }

        /// <summary>
        /// El correo diario con las diferencias para Enrique (Carlos 03/12/26), dentro de este mismo job de Hangfire y solo si la pasada ha ido
        /// bien (si falla, ya va a ELMAH y no hay correo). Apagado sin direcciones; un correo al día; solo laborables. Un fallo del correo no
        /// tumba la pasada: va a ELMAH.
        /// </summary>
        internal static void MandarCorreoDelDia(ResultadoStockAmazonSombra resultado, ServicioCorreoStockAmazonSombra servicio = null,
            Func<DateTime> ahora = null)
        {
            try
            {
                RespuestaCorreoStockAmazonSombraDTO r = (servicio ?? new ServicioCorreoStockAmazonSombra()).EnviarDiario(resultado, (ahora ?? (() => DateTime.Now))());
                if (r.Estado == nameof(EstadoCorreoStockAmazonSombra.Fallo))
                {
                    ElmahHelper.Log(new Exception($"{ETIQUETA} Correo diario: {r.Mensaje}"));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ETIQUETA} El correo diario ha fallado: {ex.Message}", ex));
            }
        }

        /// <summary>El texto que va a ELMAH: cifras, motivos y las primeras diferencias.</summary>
        public static string Resumen(ResultadoStockAmazonSombra r)
        {
            var sb = new StringBuilder();
            ResumenStockAmazonDTO s = r?.Resumen ?? new ResumenStockAmazonDTO();
            sb.Append($"{ETIQUETA} (informativo) Informe {r?.InformeAmazon ?? "-"}: {s.Listados} listados, {s.EnvioPropio} de envío propio " +
                $"({s.Fba} de FBA sin tocar); coinciden {s.Coinciden}, diferencias {s.Diferencias}; con 3 días {s.ConTresDias}. " +
                $"Duplicados: {r?.EstrategiaDuplicados}. Con sufijo «/N» {s.ConSufijo} (no cuadran {s.ConSufijoDiferencias}).");
            if (s.PorMotivo.Count > 0)
            {
                sb.Append(" Por motivo: ").Append(string.Join(", ", s.PorMotivo.OrderBy(m => m.Key).Select(m => $"{m.Key} {m.Value}"))).Append('.');
            }
            List<DiferenciaStockAmazonDTO> primeras = (r?.Diferencias ?? new List<DiferenciaStockAmazonDTO>()).Take(DIFERENCIAS_EN_ELMAH).ToList();
            if (primeras.Count > 0)
            {
                sb.Append(" Primeras: ").Append(string.Join("; ", primeras.Select(d =>
                    $"{d.Sku} Amazon {(d.CantidadAmazon?.ToString() ?? "-")} / NestoAPI {(d.CantidadCalculada?.ToString() ?? "-")} ({d.Motivo})")));
                sb.Append(". El resto, en GET api/CanalesExternos/Amazon/Stock/Sombra.");
            }
            return sb.ToString();
        }
    }
}
