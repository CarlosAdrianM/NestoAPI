using Hangfire;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Ubicaciones;
using NestoAPI.Models;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Inventarios
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#883 (corte 2): lo que pasa la víspera y la mañana del inventario.
    //  - La VÍSPERA (el laborable anterior, ReglasFechasInventario.Vispera): si queda alguna reposición sin decidir, el
    //    recordatorio por la misma campana y a la misma gente que el aviso de tres laborables antes (corte 1).
    //  - La MAÑANA del inventario: la comprobación automática de lo que el 20/11/26 se revisó a mano antes de contar
    //    (Scripts/OneShot_20261120_Ubicaciones_ReservasHuerfanasAntesInventario.sql): reservas de reposición (estado 4)
    //    vivas, «pendiente de ubicar» (estado 2), reservas huérfanas (picking cuya línea ya está facturada o no existe;
    //    reposición cuyo NºOrdenRepo ya no está en PreExtrProducto), descuadres stock/ubicado (el cuadre de #594) y filas
    //    de inventario pendientes de otros días. SOLO LECTURA: no corrige nada, informa (lo encontrado o «todo limpio»).
    // Idempotente: cada envío deja una fila en dbo.Modificaciones (Tabla «InventarioFechaAviso») y no se repite el mismo día.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Una fila de Ubicaciones que la comprobación enseña.</summary>
    public class UbicacionComprobacionInventario
    {
        public int NumeroOrden { get; set; }
        public string Empresa { get; set; }
        public string Producto { get; set; }
        public int Cantidad { get; set; }
        public string Pasillo { get; set; }
        public string Fila { get; set; }
        public string Columna { get; set; }
        public int Estado { get; set; }
        public int? PedidoVta { get; set; }
        public int? NumeroOrdenVta { get; set; }
        public int? NumeroOrdenRepo { get; set; }
        public int? NumeroTraspasoRepo { get; set; }
        public DateTime FechaCreacion { get; set; }
        /// <summary>Estado 3: hay una línea de venta sin facturar (Estado &lt; 4) con ese NºOrdenVta.</summary>
        public bool LineaViva { get; set; }
        /// <summary>Estado 4: su NºOrdenRepo sigue en PreExtrProducto.</summary>
        public bool ReposicionViva { get; set; }
        /// <summary>«001-006-015» o «sin hueco».</summary>
        public string Hueco { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>Filas de inventario pendientes (Estado 1, sin traspaso) de un día que no es el del inventario, por usuario.</summary>
    public class FilasInventarioOtroDia
    {
        public DateTime Dia { get; set; }
        public string Usuario { get; set; }
        public int Filas { get; set; }
    }

    /// <summary>GET api/Inventarios/Fechas/Comprobacion y la comprobación de la mañana del inventario.</summary>
    public class ComprobacionDiaInventarioDTO
    {
        public string Empresa { get; set; }
        public string Almacen { get; set; }
        public string NombreAlmacen { get; set; }
        /// <summary>El día del inventario (las filas de inventario de los demás días son «de otros días»).</summary>
        public DateTime Fecha { get; set; }
        /// <summary>Cuándo se ha comprobado.</summary>
        public DateTime Momento { get; set; }
        /// <summary>Almacenes.ControlUbicaciones (null si no se ha podido leer). Sin ubicaciones solo se miran las filas de inventario.</summary>
        public bool? ControlUbicaciones { get; set; }
        /// <summary>Se ha hecho el cuadre stock/ubicado del almacén entero (consulta pesada).</summary>
        public bool DescuadresComprobados { get; set; }
        public List<UbicacionComprobacionInventario> ReservasReposicionVivas { get; set; } = new List<UbicacionComprobacionInventario>();
        public List<UbicacionComprobacionInventario> PendienteDeUbicar { get; set; } = new List<UbicacionComprobacionInventario>();
        public List<UbicacionComprobacionInventario> ReservasHuerfanas { get; set; } = new List<UbicacionComprobacionInventario>();
        public List<CuadreUbicacionProducto> Descuadres { get; set; } = new List<CuadreUbicacionProducto>();
        public List<FilasInventarioOtroDia> FilasDeOtrosDias { get; set; } = new List<FilasInventarioOtroDia>();
        /// <summary>Lo que no se ha podido leer (el resto sale igual).</summary>
        public List<string> NoComprobado { get; set; } = new List<string>();
        /// <summary>Nada encontrado y nada sin comprobar.</summary>
        public bool TodoLimpio { get; set; }
        /// <summary>El texto del aviso (el mismo que la campana).</summary>
        public string Resumen { get; set; }
    }

    /// <summary>LAS REGLAS (puras) de la víspera y de la mañana del inventario.</summary>
    public static class ReglasDiaInventario
    {
        public const string TIPO_NOTIFICACION_COMPROBACION = "InventarioComprobacion";
        /// <summary>Lo que se enseña de cada apartado en la campana (el resto, «… y N más»; todo en el GET).</summary>
        public const int MAXIMO_POR_APARTADO = 10;
        public const string SIN_HUECO = "sin hueco";
        public const string MOTIVO_REPOSICION_VIVA = "Reservada para una reposición viva";
        public const string MOTIVO_PENDIENTE_DE_UBICAR = "Pendiente de ubicar";
        public const string MOTIVO_PICKING_HUERFANA = "Reserva de picking sin línea de venta viva (facturada o inexistente)";
        public const string MOTIVO_REPOSICION_HUERFANA = "Reserva de reposición sin reposición viva (su NºOrdenRepo ya no está en PreExtrProducto)";

        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        /// <summary>
        /// El recordatorio de la víspera: hoy es la víspera (el laborable anterior), el aviso de tres laborables antes ya salió OTRO día
        /// (si sale hoy, el aviso ya lo cuenta todo) y queda alguna reposición sin decidir.
        /// </summary>
        public static bool TocaRecordar(FechaInventarioDTO fecha, DateTime hoy, Func<DateTime, string, bool> esFestivo)
            => fecha != null && fecha.Pendientes > 0
               && fecha.AvisoEnviado.HasValue && fecha.AvisoEnviado.Value.Date < hoy.Date
               && hoy.Date == ReglasFechasInventario.Vispera(fecha.Fecha, fecha.Almacen, esFestivo);

        /// <summary>La comprobación sale la mañana del propio inventario.</summary>
        public static bool TocaComprobar(FechaInventarioDTO fecha, DateTime hoy) => fecha != null && fecha.Fecha.Date == hoy.Date;

        /// <summary>Lo que va en Modificaciones.Anterior (idempotencia).</summary>
        public static string ClaveRecordatorio(FechaInventarioDTO fecha)
            => $"Recordatorio {fecha.Id ?? 0} {fecha.Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        public static string ClaveComprobacion(FechaInventarioDTO fecha)
            => $"Comprobacion {fecha.Id ?? 0} {fecha.Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        public static string TituloRecordatorio(FechaInventarioDTO fecha)
            => $"Recordatorio: inventario en {ReglasFechasInventario.NombreAlmacen(fecha.Almacen)} {ReglasFechasInventario.ElDia(fecha.Fecha)}: reposiciones por decidir";

        public static string CuerpoRecordatorio(FechaInventarioDTO fecha, IEnumerable<ReposicionAfectadaInventarioDTO> pendientes)
            => "Recordatorio. " + ReglasFechasInventario.Cuerpo(fecha, pendientes);

        public static string Hueco(string pasillo, string fila, string columna)
            => string.IsNullOrWhiteSpace(pasillo) && string.IsNullOrWhiteSpace(fila) && string.IsNullOrWhiteSpace(columna)
                ? SIN_HUECO
                : $"{pasillo?.Trim()}-{fila?.Trim()}-{columna?.Trim()}";

        /// <summary>
        /// Monta la comprobación con lo leído. Estado 2 → pendiente de ubicar; estado 4 con reposición viva → reserva de reposición viva, sin
        /// ella → huérfana; estado 3 sin línea viva → huérfana (las de picking con su línea viva no se enseñan: se van con el albarán).
        /// </summary>
        public static ComprobacionDiaInventarioDTO Construir(string empresa, string almacen, DateTime fecha, DateTime momento, bool? controlUbicaciones,
            IEnumerable<UbicacionComprobacionInventario> ubicaciones, bool descuadresComprobados, IEnumerable<CuadreUbicacionProducto> descuadres,
            IEnumerable<FilasInventarioOtroDia> filasOtrosDias, IEnumerable<string> noComprobado)
        {
            var dto = new ComprobacionDiaInventarioDTO
            {
                Empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(),
                Almacen = ReglasFechasInventario.Almacen(almacen) ?? almacen?.Trim(),
                NombreAlmacen = ReglasFechasInventario.NombreAlmacen(almacen),
                Fecha = fecha.Date,
                Momento = momento,
                ControlUbicaciones = controlUbicaciones,
                DescuadresComprobados = descuadresComprobados,
                NoComprobado = (noComprobado ?? Enumerable.Empty<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).ToList()
            };
            foreach (UbicacionComprobacionInventario u in (ubicaciones ?? Enumerable.Empty<UbicacionComprobacionInventario>())
                .Where(u => u != null).OrderBy(u => u.Producto, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.NumeroOrden))
            {
                u.Producto = u.Producto?.Trim();
                u.Hueco = Hueco(u.Pasillo, u.Fila, u.Columna);
                switch (u.Estado)
                {
                    case EstadosUbicacion.PENDIENTE_DE_UBICAR:
                        u.Motivo = MOTIVO_PENDIENTE_DE_UBICAR;
                        dto.PendienteDeUbicar.Add(u);
                        break;
                    case EstadosUbicacion.RESERVA_REPOSICION:
                        u.Motivo = u.ReposicionViva ? MOTIVO_REPOSICION_VIVA : MOTIVO_REPOSICION_HUERFANA;
                        (u.ReposicionViva ? dto.ReservasReposicionVivas : dto.ReservasHuerfanas).Add(u);
                        break;
                    case EstadosUbicacion.RESERVA_PICKING:
                        if (!u.LineaViva)
                        {
                            u.Motivo = MOTIVO_PICKING_HUERFANA;
                            dto.ReservasHuerfanas.Add(u);
                        }
                        break;
                }
            }
            dto.Descuadres = (descuadres ?? Enumerable.Empty<CuadreUbicacionProducto>()).Where(d => d != null && !d.Cuadra).ToList();
            dto.FilasDeOtrosDias = (filasOtrosDias ?? Enumerable.Empty<FilasInventarioOtroDia>())
                .Where(f => f != null && f.Filas > 0 && f.Dia.Date != fecha.Date)
                .OrderBy(f => f.Dia).ThenBy(f => f.Usuario, StringComparer.OrdinalIgnoreCase).ToList();
            dto.TodoLimpio = !dto.ReservasReposicionVivas.Any() && !dto.PendienteDeUbicar.Any() && !dto.ReservasHuerfanas.Any()
                && !dto.Descuadres.Any() && !dto.FilasDeOtrosDias.Any() && !dto.NoComprobado.Any();
            dto.Resumen = Cuerpo(dto);
            return dto;
        }

        public static string Titulo(ComprobacionDiaInventarioDTO c)
            => $"Inventario en {c.NombreAlmacen} {ReglasFechasInventario.ElDia(c.Fecha)}: " +
               (c.TodoLimpio ? "todo limpio" : "hay cosas que revisar antes de contar");

        /// <summary>El texto de la campana (de usted).</summary>
        public static string Cuerpo(ComprobacionDiaInventarioDTO c)
        {
            var texto = new StringBuilder();
            _ = texto.Append($"Comprobación del inventario de {c.NombreAlmacen} {ReglasFechasInventario.ElDia(c.Fecha)} ({c.Momento:H:mm}): ");
            if (c.TodoLimpio)
            {
                _ = texto.Append("todo limpio.");
                if (c.ControlUbicaciones == true && !c.DescuadresComprobados)
                {
                    _ = texto.Append(" No se ha hecho el cuadre de stock contra ubicaciones.");
                }
                else if (c.ControlUbicaciones == false)
                {
                    _ = texto.Append(" Es un almacén sin ubicaciones: solo se miran las filas de inventario de otros días.");
                }
                return texto.ToString();
            }
            _ = texto.Append("revise esto antes de empezar a contar.");
            Apartado(texto, c.ReservasReposicionVivas, "reserva de reposición viva", "reservas de reposición vivas",
                u => $"{u.Producto} ×{u.Cantidad} en {u.Hueco}" + (u.NumeroTraspasoRepo.HasValue ? $" (traspaso {u.NumeroTraspasoRepo})" : string.Empty));
            Apartado(texto, c.PendienteDeUbicar, "fila pendiente de ubicar", "filas pendientes de ubicar",
                u => $"{u.Producto} ×{u.Cantidad}" + (u.PedidoVta.HasValue ? $" (pedido {u.PedidoVta})" : string.Empty));
            Apartado(texto, c.ReservasHuerfanas, "reserva huérfana", "reservas huérfanas",
                u => $"{u.Producto} ×{u.Cantidad} en {u.Hueco} (" + (u.Estado == EstadosUbicacion.RESERVA_PICKING
                    ? "picking" + (u.PedidoVta.HasValue ? $" del pedido {u.PedidoVta}" : string.Empty)
                    : "reposición") + ")");
            if (c.Descuadres.Any())
            {
                _ = texto.Append(Environment.NewLine).Append(c.Descuadres.Count == 1 ? "- 1 producto descuadrado" : $"- {c.Descuadres.Count} productos descuadrados")
                    .Append(" (stock distinto de lo ubicado): ")
                    .Append(Lista(c.Descuadres, d => $"{d.Producto} (stock {d.Stock}, ubicado {d.Ubicaciones})"));
            }
            if (c.FilasDeOtrosDias.Any())
            {
                int filas = c.FilasDeOtrosDias.Sum(f => f.Filas);
                _ = texto.Append(Environment.NewLine).Append(filas == 1 ? "- 1 fila de inventario pendiente de otro día: " : $"- {filas} filas de inventario pendientes de otros días: ")
                    .Append(Lista(c.FilasDeOtrosDias, f => $"{f.Filas} de {(string.IsNullOrWhiteSpace(f.Usuario) ? "(sin usuario)" : f.Usuario.Trim())} del {f.Dia:dd/MM}"));
            }
            if (c.NoComprobado.Any())
            {
                _ = texto.Append(Environment.NewLine).Append("- No se ha podido comprobar: ").Append(string.Join("; ", c.NoComprobado)).Append('.');
            }
            if (c.ReservasReposicionVivas.Any() || c.PendienteDeUbicar.Any() || c.ReservasHuerfanas.Any())
            {
                _ = texto.Append(Environment.NewLine).Append("Lo reservado y lo pendiente de ubicar no entra en el recuento. Esta comprobación no corrige nada.");
            }
            return texto.ToString();
        }

        private static void Apartado(StringBuilder texto, List<UbicacionComprobacionInventario> filas, string singular, string plural,
            Func<UbicacionComprobacionInventario, string> linea)
        {
            if (!filas.Any())
            {
                return;
            }
            int unidades = filas.Sum(f => f.Cantidad);
            _ = texto.Append(Environment.NewLine)
                .Append(filas.Count == 1 ? $"- 1 {singular}" : $"- {filas.Count} {plural}")
                .Append(unidades == 1 ? " (1 unidad): " : $" ({unidades} unidades): ")
                .Append(Lista(filas, linea));
        }

        private static string Lista<T>(List<T> elementos, Func<T, string> linea)
        {
            string lista = string.Join("; ", elementos.Take(MAXIMO_POR_APARTADO).Select(linea));
            return elementos.Count > MAXIMO_POR_APARTADO ? $"{lista}… y {elementos.Count - MAXIMO_POR_APARTADO} más" : lista;
        }
    }

    /// <summary>Lo que la comprobación lee de la BD. Solo lectura (NOLOCK).</summary>
    public interface IRepositorioComprobacionInventario
    {
        /// <summary>Almacenes.ControlUbicaciones (null si el almacén no existe en esa empresa).</summary>
        Task<bool?> TieneControlUbicaciones(string empresa, string almacen);
        /// <summary>Las filas de Ubicaciones del almacén en estado 2, 3 y 4 (empresa y espejo), con si su línea o su reposición siguen vivas.</summary>
        Task<List<UbicacionComprobacionInventario>> LeerUbicaciones(string empresa, string espejo, string almacen);
        /// <summary>Filas de Inventarios pendientes (Estado 1, sin traspaso) del almacén de cualquier día que no sea <paramref name="fecha"/>, por día y usuario.</summary>
        Task<List<FilasInventarioOtroDia>> LeerFilasDeOtrosDias(string empresa, string espejo, string almacen, DateTime fecha);
    }

    public class RepositorioComprobacionInventarioSql : IRepositorioComprobacionInventario
    {
        /// <summary>Recorre Ubicaciones del almacén (sin índice por Almacén ni Estado): más que la espera de siempre.</summary>
        internal const int TIMEOUT_SEGUNDOS = 300;

        // Los mismos criterios que el OneShot del 20/11/26: picking vivo = una línea de venta con ese [Nº Orden] y Estado < 4;
        // reposición viva = su NºOrdenRepo sigue en PreExtrProducto.
        internal const string SQL_UBICACIONES = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT u.[NºOrden] AS NumeroOrden, RTRIM(u.Empresa) AS Empresa, RTRIM(u.[Número]) AS Producto, u.Cantidad,
       RTRIM(u.Pasillo) AS Pasillo, RTRIM(u.Fila) AS Fila, RTRIM(u.Columna) AS Columna, CAST(u.Estado AS int) AS Estado,
       u.PedidoVta, u.[NºOrdenVta] AS NumeroOrdenVta, u.[NºOrdenRepo] AS NumeroOrdenRepo, u.[NºTraspasoRepo] AS NumeroTraspasoRepo,
       u.[FechaCreación] AS FechaCreacion,
       CAST(CASE WHEN u.Estado = 3 AND EXISTS (SELECT 1 FROM LinPedidoVta l WITH (NOLOCK) WHERE l.[Nº Orden] = u.[NºOrdenVta] AND l.Estado < 4)
            THEN 1 ELSE 0 END AS bit) AS LineaViva,
       CAST(CASE WHEN u.Estado = 4 AND EXISTS (SELECT 1 FROM PreExtrProducto p WITH (NOLOCK) WHERE p.[Nº Orden] = u.[NºOrdenRepo])
            THEN 1 ELSE 0 END AS bit) AS ReposicionViva
FROM Ubicaciones u WITH (NOLOCK)
WHERE u.Empresa IN (@p0, @p1) AND u.[Almacén] = @p2 AND u.Estado IN (2, 3, 4)
ORDER BY u.[Número], u.[NºOrden]";

        internal const string SQL_FILAS_OTROS_DIAS = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT CAST(t.Dia AS datetime) AS Dia, t.Usuario, COUNT(*) AS Filas
FROM (SELECT CAST(i.Fecha AS date) AS Dia, RTRIM(i.Usuario) AS Usuario
      FROM Inventarios i WITH (NOLOCK)
      WHERE i.Empresa IN (@p0, @p1) AND i.[Almacén] = @p2 AND i.Estado = 1 AND i.[NºTraspaso] IS NULL
        AND (i.Fecha < @p3 OR i.Fecha >= @p4)) t
GROUP BY t.Dia, t.Usuario
ORDER BY t.Dia, t.Usuario";

        private readonly NVEntities db;

        public RepositorioComprobacionInventarioSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        /// <summary>Lo que trae la consulta (EF exige una columna por cada propiedad simple del tipo).</summary>
        private class FilaUbicacion
        {
            public int NumeroOrden { get; set; }
            public string Empresa { get; set; }
            public string Producto { get; set; }
            public int Cantidad { get; set; }
            public string Pasillo { get; set; }
            public string Fila { get; set; }
            public string Columna { get; set; }
            public int Estado { get; set; }
            public int? PedidoVta { get; set; }
            public int? NumeroOrdenVta { get; set; }
            public int? NumeroOrdenRepo { get; set; }
            public int? NumeroTraspasoRepo { get; set; }
            public DateTime FechaCreacion { get; set; }
            public bool LineaViva { get; set; }
            public bool ReposicionViva { get; set; }
        }

        public async Task<bool?> TieneControlUbicaciones(string empresa, string almacen)
            => await db.Database.SqlQuery<bool?>(RepositorioCuadreUbicacionesSql.SQL_CONTROL_UBICACIONES, Char("@p0", empresa, 3), Char("@p1", almacen, 3))
                .FirstOrDefaultAsync().ConfigureAwait(false);

        public async Task<List<UbicacionComprobacionInventario>> LeerUbicaciones(string empresa, string espejo, string almacen)
        {
            db.Database.CommandTimeout = Math.Max(db.Database.CommandTimeout ?? 0, TIMEOUT_SEGUNDOS);
            List<FilaUbicacion> filas = await db.Database.SqlQuery<FilaUbicacion>(SQL_UBICACIONES,
                Char("@p0", empresa, 3), Char("@p1", espejo ?? empresa, 3), Char("@p2", almacen, 3)).ToListAsync().ConfigureAwait(false);
            return filas.Select(f => new UbicacionComprobacionInventario
            {
                NumeroOrden = f.NumeroOrden, Empresa = f.Empresa, Producto = f.Producto, Cantidad = f.Cantidad, Pasillo = f.Pasillo, Fila = f.Fila,
                Columna = f.Columna, Estado = f.Estado, PedidoVta = f.PedidoVta, NumeroOrdenVta = f.NumeroOrdenVta, NumeroOrdenRepo = f.NumeroOrdenRepo,
                NumeroTraspasoRepo = f.NumeroTraspasoRepo, FechaCreacion = f.FechaCreacion, LineaViva = f.LineaViva, ReposicionViva = f.ReposicionViva
            }).ToList();
        }

        public Task<List<FilasInventarioOtroDia>> LeerFilasDeOtrosDias(string empresa, string espejo, string almacen, DateTime fecha)
            => db.Database.SqlQuery<FilasInventarioOtroDia>(SQL_FILAS_OTROS_DIAS,
                Char("@p0", empresa, 3), Char("@p1", espejo ?? empresa, 3), Char("@p2", almacen, 3),
                new SqlParameter("@p3", SqlDbType.DateTime) { Value = fecha.Date },
                new SqlParameter("@p4", SqlDbType.DateTime) { Value = fecha.Date.AddDays(1) }).ToListAsync();

        private static SqlParameter Char(string nombre, string valor, int largo) => new SqlParameter(nombre, SqlDbType.Char, largo) { Value = (object)valor?.Trim() ?? DBNull.Value };
    }

    public interface IServicioComprobacionInventario
    {
        /// <summary>
        /// La comprobación de un almacén para el inventario de <paramref name="fecha"/>. Solo lectura. <paramref name="conDescuadres"/>: además el
        /// cuadre stock/ubicado del almacén entero (PESADO: fuera de horario). Lo que no se puede leer va a NoComprobado y el resto sale igual.
        /// </summary>
        Task<ComprobacionDiaInventarioDTO> Comprobar(string empresa, string almacen, DateTime fecha, bool conDescuadres);
    }

    public class ServicioComprobacionInventario : IServicioComprobacionInventario
    {
        private readonly IRepositorioComprobacionInventario repositorio;
        private readonly IServicioCuadreUbicaciones cuadre;
        private readonly Func<DateTime> reloj;
        private readonly string espejo;

        public ServicioComprobacionInventario(NVEntities db)
            : this(new RepositorioComprobacionInventarioSql(db), new ServicioCuadreUbicaciones(new RepositorioCuadreUbicacionesSql(db)), () => DateTime.Now)
        {
        }

        internal ServicioComprobacionInventario(IRepositorioComprobacionInventario repositorio, IServicioCuadreUbicaciones cuadre, Func<DateTime> reloj,
            string espejo = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.cuadre = cuadre;
            this.reloj = reloj ?? (() => DateTime.Now);
            this.espejo = espejo;
        }

        public async Task<ComprobacionDiaInventarioDTO> Comprobar(string empresa, string almacen, DateTime fecha, bool conDescuadres)
        {
            string a = ReglasFechasInventario.Almacen(almacen)
                ?? throw new NestoBusinessException($"El almacén tiene que ser {string.Join(", ", ReglasFechasInventario.ALMACENES)}.") { StatusCode = HttpStatusCode.BadRequest };
            string e = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            var noComprobado = new List<string>();

            // Secuencial: el mismo contexto no admite dos consultas a la vez
            bool? control = await Leer(() => repositorio.TieneControlUbicaciones(e, a), "si el almacén lleva ubicaciones", noComprobado).ConfigureAwait(false);
            List<UbicacionComprobacionInventario> ubicaciones = null;
            List<CuadreUbicacionProducto> descuadres = null;
            bool descuadresComprobados = false;
            if (control == true)
            {
                ubicaciones = await Leer(() => repositorio.LeerUbicaciones(e, espejo, a), "las reservas y lo pendiente de ubicar", noComprobado).ConfigureAwait(false);
                if (conDescuadres && cuadre != null)
                {
                    descuadres = await Leer(() => cuadre.Cuadrar(e, a, null), "el cuadre de stock contra ubicaciones", noComprobado).ConfigureAwait(false);
                    descuadresComprobados = descuadres != null;
                }
            }
            List<FilasInventarioOtroDia> otrosDias = await Leer(() => repositorio.LeerFilasDeOtrosDias(e, espejo, a, fecha.Date),
                "las filas de inventario de otros días", noComprobado).ConfigureAwait(false);

            return ReglasDiaInventario.Construir(e, a, fecha, reloj(), control, ubicaciones, descuadresComprobados, descuadres, otrosDias, noComprobado);
        }

        private static async Task<T> Leer<T>(Func<Task<T>> lectura, string que, List<string> noComprobado)
        {
            try
            {
                return await lectura().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                noComprobado.Add(que);
                ElmahHelper.Log(new Exception($"[Comprobación del inventario #883] No se ha podido leer {que}: {ex.Message}", ex));
                return default;
            }
        }
    }

    /// <summary>Dónde se apunta que un recordatorio o una comprobación ya salieron: dbo.Modificaciones (nada nuevo que crear).</summary>
    public interface IRegistroAvisosInventario
    {
        /// <summary>Ya hay una fila con esa clave desde <paramref name="desde"/>.</summary>
        Task<bool> YaApuntado(string clave, DateTime desde);
        Task Apuntar(string clave, string nuevo);
    }

    public class RegistroAvisosInventarioSql : IRegistroAvisosInventario
    {
        public const string TABLA = "InventarioFechaAviso";
        public const string USUARIO = "Sistema (inventario #883)";

        internal const string SQL_YA_APUNTADO = @"
SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @Tabla AND m.Fecha >= @Desde AND m.Anterior = @Clave)
            THEN 1 ELSE 0 END AS bit)";

        internal const string SQL_APUNTAR = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Clave, @Nuevo, @Usuario);";

        private readonly NVEntities db;

        public RegistroAvisosInventarioSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public Task<bool> YaApuntado(string clave, DateTime desde)
            => db.Database.SqlQuery<bool>(SQL_YA_APUNTADO,
                new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = TABLA },
                new SqlParameter("@Desde", SqlDbType.DateTime) { Value = desde },
                new SqlParameter("@Clave", SqlDbType.NVarChar, 100) { Value = clave }).FirstAsync();

        public Task Apuntar(string clave, string nuevo)
            => db.Database.ExecuteSqlCommandAsync(SQL_APUNTAR,
                new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = TABLA },
                new SqlParameter("@Clave", SqlDbType.NVarChar, 100) { Value = clave },
                new SqlParameter("@Nuevo", SqlDbType.NVarChar, -1) { Value = (object)nuevo ?? DBNull.Value },
                new SqlParameter("@Usuario", SqlDbType.NVarChar, 50) { Value = USUARIO });
    }

    /// <summary>Lo que ha hecho el job de un día.</summary>
    public class ResultadoDiaInventario
    {
        public int Recordatorios { get; set; }
        public int Comprobaciones { get; set; }
    }

    /// <summary>NestoAPI#883 (corte 2): el recordatorio de la víspera y la comprobación de la mañana del inventario. Nunca rompe (ELMAH).</summary>
    public class ServicioDiaInventario
    {
        private readonly IRepositorioFechasInventario repositorio;
        private readonly ServicioFechasInventario fechas;
        private readonly IServicioComprobacionInventario comprobacion;
        private readonly IAvisadorFechasInventario avisador;
        private readonly IRegistroAvisosInventario registro;
        private readonly Func<DateTime, string, bool> esFestivo;
        private readonly Func<DateTime> reloj;

        public ServicioDiaInventario(NVEntities db)
            : this(new RepositorioFechasInventarioSql(db), new ServicioFechasInventario(db), new ServicioComprobacionInventario(db),
                  new AvisadorFechasInventario(new ServicioNotificacionesPush()), new RegistroAvisosInventarioSql(db), GestorFestivos.EsFestivo, () => DateTime.Now)
        {
        }

        internal ServicioDiaInventario(IRepositorioFechasInventario repositorio, ServicioFechasInventario fechas, IServicioComprobacionInventario comprobacion,
            IAvisadorFechasInventario avisador, IRegistroAvisosInventario registro, Func<DateTime, string, bool> esFestivo, Func<DateTime> reloj)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.fechas = fechas ?? throw new ArgumentNullException(nameof(fechas));
            this.comprobacion = comprobacion;
            this.avisador = avisador;
            this.registro = registro ?? throw new ArgumentNullException(nameof(registro));
            this.esFestivo = esFestivo ?? GestorFestivos.EsFestivo;
            this.reloj = reloj ?? (() => DateTime.Now);
        }

        public async Task<ResultadoDiaInventario> Ejecutar(string empresa)
        {
            var resultado = new ResultadoDiaInventario();
            if (!await repositorio.TablaCreada().ConfigureAwait(false))
            {
                return resultado;
            }
            DateTime ahora = reloj();
            string empresaLimpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            List<FechaInventarioDTO> lista = await fechas.Leer(empresaLimpia, null, ahora.Date).ConfigureAwait(false) ?? new List<FechaInventarioDTO>();

            foreach (FechaInventarioDTO fecha in lista.Where(f => ReglasDiaInventario.TocaRecordar(f, ahora, esFestivo)))
            {
                if (await Hacer(fecha, ReglasDiaInventario.ClaveRecordatorio(fecha), ahora, () => Recordar(empresaLimpia, fecha)).ConfigureAwait(false))
                {
                    resultado.Recordatorios++;
                }
            }
            foreach (FechaInventarioDTO fecha in lista.Where(f => ReglasDiaInventario.TocaComprobar(f, ahora)))
            {
                if (await Hacer(fecha, ReglasDiaInventario.ClaveComprobacion(fecha), ahora, () => Comprobar(empresaLimpia, fecha)).ConfigureAwait(false))
                {
                    resultado.Comprobaciones++;
                }
            }
            return resultado;
        }

        /// <summary>Una vez al día por clave: si ya está apuntado, nada; si sale, se apunta después. Un fallo, a ELMAH (y se reintenta otro día que corra).</summary>
        private async Task<bool> Hacer(FechaInventarioDTO fecha, string clave, DateTime ahora, Func<Task<string>> enviar)
        {
            try
            {
                if (await registro.YaApuntado(clave, ahora.Date).ConfigureAwait(false))
                {
                    return false;
                }
                string nuevo = await enviar().ConfigureAwait(false);
                if (nuevo == null)
                {
                    return false;
                }
                await registro.Apuntar(clave, nuevo).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fecha de inventario #883] {clave}: {ex.Message}", ex));
                return false;
            }
        }

        private async Task<string> Recordar(string empresa, FechaInventarioDTO fecha)
        {
            List<ReposicionAfectadaInventarioDTO> pendientes = fecha.Reposiciones.Where(r => r.Estado == ReposicionAfectadaInventarioDTO.PENDIENTE).ToList();
            if (!pendientes.Any() || avisador == null)
            {
                return null;
            }
            await avisador.Avisar(empresa, ReglasFechasInventario.AlmacenesAAvisar(fecha, pendientes), ReglasDiaInventario.TituloRecordatorio(fecha),
                ReglasDiaInventario.CuerpoRecordatorio(fecha, pendientes), fecha.Id ?? 0).ConfigureAwait(false);
            return Newtonsoft.Json.JsonConvert.SerializeObject(new { fecha.Id, fecha.Almacen, fecha.Fecha, Pendientes = pendientes.Count });
        }

        private async Task<string> Comprobar(string empresa, FechaInventarioDTO fecha)
        {
            if (comprobacion == null || avisador == null)
            {
                return null;
            }
            ComprobacionDiaInventarioDTO c = await comprobacion.Comprobar(empresa, fecha.Almacen, fecha.Fecha, conDescuadres: true).ConfigureAwait(false);
            await avisador.AvisarConTipo(empresa, new[] { Constantes.Almacenes.ALGETE, fecha.Almacen }, ReglasDiaInventario.Titulo(c), c.Resumen, fecha.Id ?? 0,
                ReglasDiaInventario.TIPO_NOTIFICACION_COMPROBACION).ConfigureAwait(false);
            return Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                fecha.Id, fecha.Almacen, fecha.Fecha, c.TodoLimpio,
                ReservasReposicionVivas = c.ReservasReposicionVivas.Count, PendienteDeUbicar = c.PendienteDeUbicar.Count,
                ReservasHuerfanas = c.ReservasHuerfanas.Count, Descuadres = c.Descuadres.Count,
                FilasDeOtrosDias = c.FilasDeOtrosDias.Sum(f => f.Filas), c.NoComprobado
            });
        }
    }

    /// <summary>NestoAPI#883 (corte 2): el job de la víspera y de la mañana del inventario (Hangfire). Nunca rompe (ELMAH).</summary>
    public static class DiaInventarioJobsService
    {
        public const string ID_JOB = "inventario-fechas-dia";
        /// <summary>Todos los días a las 7:00 de Madrid (el inventario puede ser en sábado; la víspera siempre es laborable).</summary>
        public const string CRON = "0 7 * * *";

        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 900)]
        public static async Task Ejecutar()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    _ = await new ServicioDiaInventario(db).Ejecutar(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fecha de inventario #883] Job de la víspera y la mañana del inventario: {ex.Message}", ex));
            }
        }
    }
}
