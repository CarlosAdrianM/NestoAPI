using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>NestoAPI#693: una fila sin resolver para el listado (corte 2), con el cliente y el vendedor del pedido.</summary>
    public class RiesgoPromesaListado : RiesgoPromesa
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        /// <summary>CabPedidoVta.Vendedor (estética).</summary>
        public string Vendedor { get; set; }
        /// <summary>El de peluquería del pedido (VendedoresPedidosGruposProductos, grupo PEL), si lo tiene.</summary>
        public string VendedorPeluqueria { get; set; }
        public string Ruta { get; set; }
        /// <summary>NestoAPI#925: CabPedidoVta.NotaEntrega.</summary>
        public bool NotaEntrega { get; set; }
    }

    /// <summary>NestoAPI#693: la tabla PedidosPromesaRiesgo y las lecturas de pedidos con promesa.</summary>
    public interface IRepositorioPromesaRiesgo
    {
        /// <summary>¿Existe la tabla (Scripts/Issue693_PedidosPromesaRiesgo.sql lanzado)? Sin ella no se hace nada.</summary>
        bool TablaExiste();

        /// <summary>
        /// Los pedidos con algo pendiente y con fecha prometida de hoy o futura (o con un riesgo sin resolver, aunque la
        /// prometida ya haya pasado) que llevan alguno de <paramref name="productos"/>. Con <paramref name="productos"/> null,
        /// todos (pasada nocturna).
        /// </summary>
        Task<List<PedidoConPromesa>> LeerCandidatos(string empresa, IEnumerable<string> productos, DateTime hoy);

        /// <summary>Los riesgos sin resolver (de esos pedidos; con null, todos los de la empresa).</summary>
        Task<List<RiesgoPromesa>> LeerSinResolver(string empresa, IEnumerable<int> pedidos);

        /// <summary>La prometida de ahora (null si no tiene) y si le queda algo pendiente.</summary>
        Task<(DateTime? prometida, bool quedaPendiente)> LeerEstadoPedido(string empresa, int pedido);

        Task<Dictionary<string, string>> LeerNombresProductos(string empresa, IEnumerable<string> productos);

        Task<int> Insertar(RiesgoPromesa riesgo);
        /// <summary>FechaNueva, Motivo, Evento, Actualizado, AvisadoCampana y AvisadoCorreo.</summary>
        Task Actualizar(RiesgoPromesa riesgo);
        Task Resolver(int id, DateTime cuando, string motivo);
        Task MarcarAvisadoCampana(int id, DateTime cuando);
        Task MarcarAvisadoCorreo(IEnumerable<int> ids, DateTime cuando);

        /// <summary>Sin resolver y aún no en un correo resumen.</summary>
        Task<List<RiesgoPromesa>> LeerSinCorreo(string empresa);

        /// <summary>
        /// Carlos (18/11/26): las buenas noticias pendientes de correo: resueltos con <see cref="EvaluadorPromesaRiesgo.RESUELTO_LLEGO"/>
        /// desde <paramref name="desde"/> y con AvisadoCorreo a null (la mala noticia sí salió en un correo).
        /// </summary>
        Task<List<RiesgoPromesa>> LeerYaSalenSinCorreo(string empresa, DateTime desde);

        /// <summary>
        /// ¿Existen las columnas CausaOriginal, TodoListoDesde y EnObservacion (Scripts/PromesaRiesgo_CausaOriginal.sql)? Sin ellas no se
        /// guarda la causa original ni se observan los pedidos con todo en Algete (no se avisa de ellos, como antes).
        /// </summary>
        bool ColumnasNuevasExisten();

        /// <summary>Lo barato que explica por qué un pedido con todo en Algete no sale (prepago, retenido por falta #858). Nunca null.</summary>
        Task<TextosPromesaRiesgo.CausasSinSalir> LeerCausasSinSalir(string empresa, int pedido);

        /// <summary>
        /// Sin resolver y con algo pendiente, con cliente y vendedores (para el listado). Con <paramref name="incluirResueltos"/>,
        /// detrás van también los resueltos de los últimos <see cref="RepositorioPromesaRiesgo.DIAS_RESUELTOS"/> días (Nesto#546:
        /// el filtro «Resueltos» de la pantalla), del más reciente al más antiguo.
        /// </summary>
        Task<List<RiesgoPromesaListado>> LeerListado(string empresa, bool incluirResueltos = false);
    }

    /// <summary>
    /// NestoAPI#693: SQL a mano, fuera del EDMX, como las tablas recientes (DiferenciasReposiciones #634, la prometida #606):
    /// si el script no se ha lanzado, la API no se cae; simplemente no registra nada. Las lecturas de pedidos, con NOLOCK y
    /// entrando por LinPedidoVta.Producto (el mismo camino que la lectura de pendientes de la sombra del modo de servicio).
    /// <para>NestoAPI#698: los pedidos retenidos (ModoServicio 5) no son candidatos: un retenido no es una promesa incumplida.
    /// Al retener, ServicioRetencionPedidos resuelve el riesgo abierto con «Pedido retenido».</para>
    /// </summary>
    public class RepositorioPromesaRiesgo : IRepositorioPromesaRiesgo
    {
        internal const string SQL_EXISTE = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.PedidosPromesaRiesgo', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_CANDIDATOS = @"SELECT DISTINCT RTRIM(c.Empresa) AS Empresa, c.Número AS Pedido, c.FechaEntregaAgenciaPrometida AS FechaPrometida
FROM dbo.LinPedidoVta l WITH (NOLOCK)
INNER JOIN dbo.CabPedidoVta c WITH (NOLOCK) ON c.Empresa = l.Empresa AND c.Número = l.Número
WHERE l.Empresa = @empresa AND l.Estado >= -1 AND l.Estado <= 1 AND l.TipoLinea = 1{0}
  AND ISNULL(c.ModoServicio, 0) <> 5
  AND c.FechaEntregaAgenciaPrometida IS NOT NULL
  AND (c.FechaEntregaAgenciaPrometida >= @hoy
       OR EXISTS (SELECT 1 FROM dbo.PedidosPromesaRiesgo r WHERE r.Empresa = c.Empresa AND r.Pedido = c.Número AND r.Resuelto IS NULL))
UNION
SELECT RTRIM(c.Empresa) AS Empresa, c.Número AS Pedido, c.FechaEntregaAgenciaPrometida AS FechaPrometida
FROM dbo.CabPedidoVta c WITH (NOLOCK)
INNER JOIN dbo.LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.[Nº Cliente] = c.[Nº Cliente] AND l.Contacto = c.Contacto AND l.Número <> c.Número
WHERE c.Empresa = @empresa AND c.ModoServicio = 6 AND c.ServirJunto = 1
  AND l.Estado >= -1 AND l.Estado <= 1 AND l.TipoLinea = 1{0}
  AND EXISTS (SELECT 1 FROM dbo.LinPedidoVta p WITH (NOLOCK) WHERE p.Empresa = c.Empresa AND p.Número = c.Número AND p.Estado >= -1 AND p.Estado <= 1 AND p.TipoLinea = 1)
  AND c.FechaEntregaAgenciaPrometida IS NOT NULL
  AND (c.FechaEntregaAgenciaPrometida >= @hoy
       OR EXISTS (SELECT 1 FROM dbo.PedidosPromesaRiesgo r WHERE r.Empresa = c.Empresa AND r.Pedido = c.Número AND r.Resuelto IS NULL))";

        internal const string COLUMNAS = "Id, RTRIM(Empresa) AS Empresa, Pedido, FechaPrometida, FechaNueva, Motivo, Evento, Detectado, Actualizado, " +
            "AvisadoCampana, AvisadoCorreo, Resuelto, MotivoResolucion";

        /// <summary>{0} = las columnas nuevas si existen; {1} = filtro de pedidos. Incluye las filas en observación (las usa el servicio).</summary>
        internal const string SQL_SIN_RESOLVER = "SELECT " + COLUMNAS + "{0} FROM dbo.PedidosPromesaRiesgo WHERE Empresa = @empresa AND Resuelto IS NULL{1}";

        /// <summary>{1} = sin las filas en observación (no salen en el correo).</summary>
        internal const string SQL_SIN_CORREO = "SELECT " + COLUMNAS + "{0} FROM dbo.PedidosPromesaRiesgo WHERE Empresa = @empresa AND Resuelto IS NULL AND AvisadoCorreo IS NULL{1}";

        internal const string SQL_YA_SALEN_SIN_CORREO = "SELECT " + COLUMNAS + "{0} FROM dbo.PedidosPromesaRiesgo WHERE Empresa = @empresa " +
            "AND Resuelto IS NOT NULL AND Resuelto >= @desde AND MotivoResolucion = @motivo AND AvisadoCorreo IS NULL{1}";

        internal const string SQL_EXISTEN_COLUMNAS_NUEVAS = "SELECT CAST(CASE WHEN COL_LENGTH('dbo.PedidosPromesaRiesgo', 'CausaOriginal') IS NULL " +
            "OR COL_LENGTH('dbo.PedidosPromesaRiesgo', 'TodoListoDesde') IS NULL OR COL_LENGTH('dbo.PedidosPromesaRiesgo', 'EnObservacion') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string COLUMNAS_NUEVAS = ", CausaOriginal, TodoListoDesde, EnObservacion";
        internal const string SIN_OBSERVACION = " AND EnObservacion = 0";

        internal const string SQL_INSERTAR_NUEVAS = @"INSERT INTO dbo.PedidosPromesaRiesgo (Empresa, Pedido, FechaPrometida, FechaNueva, Motivo, Evento, Detectado, Actualizado, AvisadoCampana, AvisadoCorreo,
  CausaOriginal, TodoListoDesde, EnObservacion)
VALUES (@empresa, @pedido, @prometida, @nueva, @motivo, @evento, @detectado, @actualizado, @avisadoCampana, @avisadoCorreo, @causa, @todoListoDesde, @enObservacion);
SELECT CAST(SCOPE_IDENTITY() AS int);";

        internal const string SQL_ACTUALIZAR_NUEVAS = @"UPDATE dbo.PedidosPromesaRiesgo SET FechaNueva = @nueva, Motivo = @motivo, Evento = @evento,
  Actualizado = @actualizado, AvisadoCampana = @avisadoCampana, AvisadoCorreo = @avisadoCorreo, Detectado = @detectado,
  CausaOriginal = @causa, TodoListoDesde = @todoListoDesde, EnObservacion = @enObservacion
WHERE Id = @id AND Resuelto IS NULL";

        /// <summary>
        /// Prepago (PlazosPago PRE) y retenido por falta (#858, si existe la tabla), del pedido. Novedad 1616 (09/12/26): en la misma
        /// consulta, lo que suman sus prepagos sin facturar, lo que suman sus líneas pendientes y cuándo se cobró (FechaCobro, #860, si
        /// existe la columna; si no, FechaModificacion).
        /// </summary>
        internal const string SQL_CAUSAS_SIN_SALIR = @"DECLARE @retenido bit = 0;
IF OBJECT_ID('dbo.PedidosRetenidosPorFalta', 'U') IS NOT NULL
    EXEC sp_executesql N'SELECT @r = CASE WHEN EXISTS (SELECT 1 FROM dbo.PedidosRetenidosPorFalta WITH (NOLOCK) WHERE Empresa = @e AND Pedido = @p AND Estado = ''Pendiente'') THEN 1 ELSE 0 END',
        N'@e varchar(3), @p int, @r bit OUTPUT', @e = @empresa, @p = @pedido, @r = @retenido OUTPUT;
DECLARE @pagadoEl datetime = NULL;
IF COL_LENGTH('dbo.Prepagos', 'FechaCobro') IS NOT NULL
    EXEC sp_executesql N'SELECT @f = MAX(ISNULL(FechaCobro, FechaModificacion)) FROM dbo.Prepagos WITH (NOLOCK) WHERE Empresa = @e AND Pedido = @p AND Factura IS NULL AND Importe <> 0',
        N'@e varchar(3), @p int, @f datetime OUTPUT', @e = @empresa, @p = @pedido, @f = @pagadoEl OUTPUT;
ELSE
    SELECT @pagadoEl = MAX(FechaModificacion) FROM dbo.Prepagos WITH (NOLOCK) WHERE Empresa = @empresa AND Pedido = @pedido AND Factura IS NULL AND Importe <> 0;
SELECT CAST(CASE WHEN RTRIM(c.PlazosPago) = 'PRE' THEN 1 ELSE 0 END AS bit) AS Prepago, @retenido AS RetenidoPorFalta,
  CAST(ISNULL((SELECT SUM(p.Importe) FROM dbo.Prepagos p WITH (NOLOCK) WHERE p.Empresa = c.Empresa AND p.Pedido = c.Número AND p.Factura IS NULL), 0) AS decimal(18, 2)) AS ImportePrepagos,
  CAST(ISNULL((SELECT SUM(l.Total) FROM dbo.LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = c.Empresa AND l.Número = c.Número AND l.Estado >= -1 AND l.Estado <= 1), 0) AS decimal(18, 2)) AS ImportePendiente,
  @pagadoEl AS PagadoEl
FROM dbo.CabPedidoVta c WITH (NOLOCK) WHERE c.Empresa = @empresa AND c.Número = @pedido";

        private static string Columnas(bool nuevas) => nuevas ? COLUMNAS_NUEVAS : string.Empty;
        private static string SinObservacion(bool nuevas) => nuevas ? SIN_OBSERVACION : string.Empty;

        internal const string SQL_ESTADO_PEDIDO = @"SELECT c.FechaEntregaAgenciaPrometida AS Prometida,
  CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = c.Empresa AND l.Número = c.Número
       AND l.Estado >= -1 AND l.Estado <= 1 AND l.TipoLinea = 1) THEN 1 ELSE 0 END AS bit) AS QuedaPendiente
FROM dbo.CabPedidoVta c WITH (NOLOCK) WHERE c.Empresa = @empresa AND c.Número = @pedido";

        internal const string SQL_INSERTAR = @"INSERT INTO dbo.PedidosPromesaRiesgo (Empresa, Pedido, FechaPrometida, FechaNueva, Motivo, Evento, Detectado, Actualizado, AvisadoCampana, AvisadoCorreo)
VALUES (@empresa, @pedido, @prometida, @nueva, @motivo, @evento, @detectado, @actualizado, @avisadoCampana, @avisadoCorreo);
SELECT CAST(SCOPE_IDENTITY() AS int);";

        internal const string SQL_ACTUALIZAR = @"UPDATE dbo.PedidosPromesaRiesgo SET FechaNueva = @nueva, Motivo = @motivo, Evento = @evento,
  Actualizado = @actualizado, AvisadoCampana = @avisadoCampana, AvisadoCorreo = @avisadoCorreo
WHERE Id = @id AND Resuelto IS NULL";

        internal const string SQL_RESOLVER = "UPDATE dbo.PedidosPromesaRiesgo SET Resuelto = @cuando, MotivoResolucion = @motivo, Actualizado = @cuando WHERE Id = @id AND Resuelto IS NULL";

        internal const string SQL_AVISADO_CAMPANA = "UPDATE dbo.PedidosPromesaRiesgo SET AvisadoCampana = @cuando WHERE Id = @id";

        internal const string SQL_AVISADO_CORREO = "UPDATE dbo.PedidosPromesaRiesgo SET AvisadoCorreo = @cuando WHERE Id IN ({0})";

        /// <summary>Nesto#546: cuántos días atrás se enseñan los riesgos ya resueltos en el listado.</summary>
        public const int DIAS_RESUELTOS = 30;

        private const string SQL_LISTADO_SELECT = @"SELECT r.Id, RTRIM(r.Empresa) AS Empresa, r.Pedido, r.FechaPrometida, r.FechaNueva, r.Motivo, r.Evento, r.Detectado,
  r.Actualizado, r.AvisadoCampana, r.AvisadoCorreo, r.Resuelto, r.MotivoResolucion,
  RTRIM(c.[Nº Cliente]) AS Cliente, RTRIM(c.Contacto) AS Contacto, RTRIM(cl.Nombre) AS NombreCliente, RTRIM(c.Vendedor) AS Vendedor,
  (SELECT TOP 1 RTRIM(v.Vendedor) FROM dbo.VendedoresPedidoGrupoProducto v WITH (NOLOCK)
   WHERE v.Empresa = c.Empresa AND v.Pedido = c.Número AND v.GrupoProducto = 'PEL') AS VendedorPeluqueria,
  RTRIM(c.Ruta) AS Ruta, CAST(c.NotaEntrega AS bit) AS NotaEntrega
FROM dbo.PedidosPromesaRiesgo r
INNER JOIN dbo.CabPedidoVta c WITH (NOLOCK) ON c.Empresa = r.Empresa AND c.Número = r.Pedido
LEFT JOIN dbo.Clientes cl WITH (NOLOCK) ON cl.Empresa = c.Empresa AND cl.[Nº Cliente] = c.[Nº Cliente] AND cl.Contacto = c.Contacto
WHERE r.Empresa = @empresa AND ";

        internal const string SQL_LISTADO = SQL_LISTADO_SELECT + @"r.Resuelto IS NULL
  AND EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = c.Empresa AND l.Número = c.Número
              AND l.Estado >= -1 AND l.Estado <= 1 AND l.TipoLinea = 1)
ORDER BY r.FechaPrometida, r.Pedido";

        /// <summary>Nesto#546: los resueltos desde @desde, del más reciente al más antiguo (ya no hace falta que quede algo pendiente).</summary>
        internal const string SQL_LISTADO_RESUELTOS = SQL_LISTADO_SELECT + @"r.Resuelto IS NOT NULL AND r.Resuelto >= @desde
ORDER BY r.Resuelto DESC, r.Pedido";

        private static readonly TimeSpan REINTENTO_SIN_TABLA = TimeSpan.FromMinutes(5);
        private static readonly object cerrojo = new object();
        private static bool existe;
        private static DateTime ultimaComprobacion = DateTime.MinValue;

        private readonly Func<NVEntities> crearContexto;

        public RepositorioPromesaRiesgo() : this(null)
        {
        }

        internal RepositorioPromesaRiesgo(Func<NVEntities> crearContexto)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public bool TablaExiste()
        {
            lock (cerrojo)
            {
                if (existe || DateTime.Now - ultimaComprobacion < REINTENTO_SIN_TABLA)
                {
                    return existe;
                }
            }
            bool ahora;
            try
            {
                using (NVEntities db = crearContexto())
                {
                    ahora = db.Database.SqlQuery<bool>(SQL_EXISTE).FirstOrDefault();
                }
            }
            catch (Exception)
            {
                ahora = false;
            }
            lock (cerrojo)
            {
                existe = ahora;
                ultimaComprobacion = DateTime.Now;
                return existe;
            }
        }

        public async Task<List<PedidoConPromesa>> LeerCandidatos(string empresa, IEnumerable<string> productos, DateTime hoy)
        {
            var parametros = new List<object> { ParametroEmpresa(empresa), new SqlParameter("@hoy", SqlDbType.DateTime) { Value = hoy.Date } };
            string filtro = string.Empty;
            if (productos != null)
            {
                List<string> lista = Limpios(productos);
                if (!lista.Any())
                {
                    return new List<PedidoConPromesa>();
                }
                filtro = " AND l.Producto IN (" + string.Join(", ", lista.Select((p, i) => "@p" + i)) + ")";
                parametros.AddRange(lista.Select((p, i) => new SqlParameter("@p" + i, SqlDbType.VarChar, 15) { Value = p }));
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<PedidoConPromesa>(string.Format(SQL_CANDIDATOS, filtro), parametros.ToArray())
                    .ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<RiesgoPromesa>> LeerSinResolver(string empresa, IEnumerable<int> pedidos)
        {
            var parametros = new List<object> { ParametroEmpresa(empresa) };
            string filtro = string.Empty;
            if (pedidos != null)
            {
                List<int> lista = pedidos.Distinct().ToList();
                if (!lista.Any())
                {
                    return new List<RiesgoPromesa>();
                }
                // Enteros: van en el texto sin riesgo de inyección.
                filtro = " AND Pedido IN (" + string.Join(", ", lista) + ")";
            }
            string sql = string.Format(SQL_SIN_RESOLVER, Columnas(ColumnasNuevasExisten()), filtro);
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<RiesgoPromesa>(sql, parametros.ToArray()).ToListAsync().ConfigureAwait(false);
            }
        }

        private class EstadoPedidoSql
        {
            public DateTime? Prometida { get; set; }
            public bool QuedaPendiente { get; set; }
        }

        public async Task<(DateTime? prometida, bool quedaPendiente)> LeerEstadoPedido(string empresa, int pedido)
        {
            using (NVEntities db = crearContexto())
            {
                EstadoPedidoSql estado = await db.Database.SqlQuery<EstadoPedidoSql>(SQL_ESTADO_PEDIDO, ParametroEmpresa(empresa),
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido }).FirstOrDefaultAsync().ConfigureAwait(false);
                return estado == null ? ((DateTime?)null, false) : (estado.Prometida, estado.QuedaPendiente);
            }
        }

        public async Task<Dictionary<string, string>> LeerNombresProductos(string empresa, IEnumerable<string> productos)
        {
            List<string> lista = Limpios(productos);
            var nombres = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!lista.Any())
            {
                return nombres;
            }
            using (NVEntities db = crearContexto())
            {
                var filas = await db.Productos.Where(p => p.Empresa == empresa && lista.Contains(p.Número))
                    .Select(p => new { p.Número, p.Nombre }).ToListAsync().ConfigureAwait(false);
                foreach (var fila in filas)
                {
                    nombres[fila.Número.Trim()] = fila.Nombre?.Trim();
                }
            }
            return nombres;
        }

        /// <summary>
        /// Con las columnas nuevas, en UNA sentencia (una fila en observación nunca debe quedar a medias, visible en el listado). Sin
        /// ellas, como antes; una fila en observación no se llega a pedir (el servicio no observa sin columnas).
        /// </summary>
        public async Task<int> Insertar(RiesgoPromesa riesgo)
        {
            bool nuevas = ColumnasNuevasExisten();
            var parametros = new List<SqlParameter>
            {
                ParametroEmpresa(riesgo.Empresa),
                new SqlParameter("@pedido", SqlDbType.Int) { Value = riesgo.Pedido },
                Fecha("@prometida", riesgo.FechaPrometida.Date),
                Fecha("@nueva", riesgo.FechaNueva?.Date),
                Texto("@motivo", riesgo.Motivo),
                Texto("@evento", Recortar(riesgo.Evento, 200)),
                Fecha("@detectado", riesgo.Detectado),
                Fecha("@actualizado", riesgo.Actualizado),
                Fecha("@avisadoCampana", riesgo.AvisadoCampana),
                Fecha("@avisadoCorreo", riesgo.AvisadoCorreo)
            };
            if (nuevas)
            {
                parametros.AddRange(ParametrosNuevos(riesgo));
            }
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<int>(nuevas ? SQL_INSERTAR_NUEVAS : SQL_INSERTAR, parametros.ToArray<object>())
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task Actualizar(RiesgoPromesa riesgo)
        {
            bool nuevas = ColumnasNuevasExisten();
            var parametros = new List<SqlParameter>
            {
                new SqlParameter("@id", SqlDbType.Int) { Value = riesgo.Id },
                Fecha("@nueva", riesgo.FechaNueva?.Date),
                Texto("@motivo", riesgo.Motivo),
                Texto("@evento", Recortar(riesgo.Evento, 200)),
                Fecha("@actualizado", riesgo.Actualizado),
                Fecha("@avisadoCampana", riesgo.AvisadoCampana),
                Fecha("@avisadoCorreo", riesgo.AvisadoCorreo)
            };
            if (nuevas)
            {
                parametros.Add(Fecha("@detectado", riesgo.Detectado));
                parametros.AddRange(ParametrosNuevos(riesgo));
            }
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(nuevas ? SQL_ACTUALIZAR_NUEVAS : SQL_ACTUALIZAR, parametros.ToArray<object>()).ConfigureAwait(false);
            }
        }

        private static IEnumerable<SqlParameter> ParametrosNuevos(RiesgoPromesa riesgo) => new[]
        {
            Texto("@causa", riesgo.CausaOriginal),
            Fecha("@todoListoDesde", riesgo.TodoListoDesde),
            new SqlParameter("@enObservacion", SqlDbType.Bit) { Value = riesgo.EnObservacion }
        };

        public async Task<TextosPromesaRiesgo.CausasSinSalir> LeerCausasSinSalir(string empresa, int pedido)
        {
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<TextosPromesaRiesgo.CausasSinSalir>(SQL_CAUSAS_SIN_SALIR, ParametroEmpresa(empresa),
                    new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido }).FirstOrDefaultAsync().ConfigureAwait(false)
                    ?? new TextosPromesaRiesgo.CausasSinSalir();
            }
        }

        public async Task Resolver(int id, DateTime cuando, string motivo)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_RESOLVER,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id },
                    Fecha("@cuando", cuando),
                    Texto("@motivo", Recortar(motivo, 200))).ConfigureAwait(false);
            }
        }

        public async Task MarcarAvisadoCampana(int id, DateTime cuando)
        {
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_AVISADO_CAMPANA,
                    new SqlParameter("@id", SqlDbType.Int) { Value = id }, Fecha("@cuando", cuando)).ConfigureAwait(false);
            }
        }

        public async Task MarcarAvisadoCorreo(IEnumerable<int> ids, DateTime cuando)
        {
            List<int> lista = (ids ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (!lista.Any())
            {
                return;
            }
            using (NVEntities db = crearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(string.Format(SQL_AVISADO_CORREO, string.Join(", ", lista)),
                    Fecha("@cuando", cuando)).ConfigureAwait(false);
            }
        }

        public async Task<List<RiesgoPromesa>> LeerSinCorreo(string empresa)
        {
            bool nuevas = ColumnasNuevasExisten();
            string sql = string.Format(SQL_SIN_CORREO, Columnas(nuevas), SinObservacion(nuevas));
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<RiesgoPromesa>(sql, ParametroEmpresa(empresa)).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<RiesgoPromesa>> LeerYaSalenSinCorreo(string empresa, DateTime desde)
        {
            bool nuevas = ColumnasNuevasExisten();
            string sql = string.Format(SQL_YA_SALEN_SIN_CORREO, Columnas(nuevas), SinObservacion(nuevas));
            using (NVEntities db = crearContexto())
            {
                return await db.Database.SqlQuery<RiesgoPromesa>(sql, ParametroEmpresa(empresa), Fecha("@desde", desde),
                    Texto("@motivo", EvaluadorPromesaRiesgo.RESUELTO_LLEGO)).ToListAsync().ConfigureAwait(false);
            }
        }

        private static readonly object cerrojoCausa = new object();
        private static bool causaExiste;
        private static DateTime causaComprobada = DateTime.MinValue;
        private static bool causaSinColumnaAvisada;

        /// <summary>
        /// Caché como <see cref="TablaExiste"/>: una vez vista, se da por buena; sin ella, se vuelve a mirar cada 5 minutos y se apunta en
        /// ELMAH una sola vez (los textos nuevos funcionan igual; se pierde la causa original y no se observan los que lo tienen todo en Algete).
        /// </summary>
        public bool ColumnasNuevasExisten()
        {
            lock (cerrojoCausa)
            {
                if (causaExiste || DateTime.Now - causaComprobada < REINTENTO_SIN_TABLA)
                {
                    return causaExiste;
                }
            }
            bool ahora;
            try
            {
                using (NVEntities db = crearContexto())
                {
                    ahora = db.Database.SqlQuery<bool>(SQL_EXISTEN_COLUMNAS_NUEVAS).FirstOrDefault();
                }
            }
            catch (Exception)
            {
                ahora = false;
            }
            bool avisar = false;
            lock (cerrojoCausa)
            {
                causaExiste = ahora;
                causaComprobada = DateTime.Now;
                if (!ahora && !causaSinColumnaAvisada)
                {
                    causaSinColumnaAvisada = true;
                    avisar = true;
                }
            }
            if (avisar)
            {
                try
                {
                    ElmahHelper.Log(new Exception("[Promesa en riesgo] Faltan las columnas CausaOriginal, TodoListoDesde y EnObservacion de " +
                        "PedidosPromesaRiesgo (Scripts/PromesaRiesgo_CausaOriginal.sql): no se guarda lo que faltaba, la buena noticia sale sin el " +
                        "producto y no se avisa de los pedidos que lo tienen todo en Algete y no salen."),
                        "Sistema (promesa en riesgo)");
                }
                catch
                {
                    // nunca romper
                }
            }
            return ahora;
        }

        public async Task<List<RiesgoPromesaListado>> LeerListado(string empresa, bool incluirResueltos = false)
        {
            // Las filas en observación no se enseñan nunca (ni vivas ni resueltas).
            bool nuevas = ColumnasNuevasExisten();
            string vivos = nuevas ? SinObservacionListado(SQL_LISTADO) : SQL_LISTADO;
            string resueltos = nuevas ? SinObservacionListado(SQL_LISTADO_RESUELTOS) : SQL_LISTADO_RESUELTOS;
            using (NVEntities db = crearContexto())
            {
                List<RiesgoPromesaListado> filas = await db.Database.SqlQuery<RiesgoPromesaListado>(vivos, ParametroEmpresa(empresa)).ToListAsync().ConfigureAwait(false);
                if (incluirResueltos)
                {
                    filas.AddRange(await db.Database.SqlQuery<RiesgoPromesaListado>(resueltos, ParametroEmpresa(empresa),
                        Fecha("@desde", DateTime.Today.AddDays(-DIAS_RESUELTOS))).ToListAsync().ConfigureAwait(false));
                }
                return filas;
            }
        }

        internal static string SinObservacionListado(string sql) =>
            sql.Replace("WHERE r.Empresa = @empresa AND ", "WHERE r.Empresa = @empresa AND r.EnObservacion = 0 AND ");

        internal static List<string> Limpios(IEnumerable<string> productos) => (productos ?? Enumerable.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        private static string Recortar(string texto, int maximo) =>
            texto == null || texto.Length <= maximo ? texto : texto.Substring(0, maximo);

        // VarChar e Int, no NVarChar: Empresa es char y un parámetro Unicode obligaría a convertir la columna.
        private static SqlParameter ParametroEmpresa(string empresa) =>
            new SqlParameter("@empresa", SqlDbType.VarChar, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() };

        private static SqlParameter Fecha(string nombre, DateTime? valor) =>
            new SqlParameter(nombre, SqlDbType.DateTime) { Value = valor.HasValue ? (object)valor.Value : DBNull.Value };

        private static SqlParameter Texto(string nombre, string valor) =>
            new SqlParameter(nombre, SqlDbType.NVarChar, -1) { Value = valor == null ? (object)DBNull.Value : valor };
    }
}
