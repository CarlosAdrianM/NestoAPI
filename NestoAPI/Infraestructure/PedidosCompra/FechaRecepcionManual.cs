using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>NestoAPI#857 (Carlos 30/11/26): el cuerpo de PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion.</summary>
    public class PeticionFechaRecepcionCompraDTO
    {
        /// <summary>El día de recepción (yyyy-MM-dd; la hora no cuenta).</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Los nº de orden de las líneas; sin ellos (null o vacío), todas las pendientes de recibir del pedido.</summary>
        public List<int> Lineas { get; set; }
        /// <summary>Obligatorio: por qué se cambia (va al rastro).</summary>
        public string Motivo { get; set; }
        /// <summary>true = dice lo que haría sin escribir nada.</summary>
        public bool Ensayo { get; set; }
    }

    public class LineaFechaRecepcionCambiadaDTO
    {
        public int Orden { get; set; }
        public string Producto { get; set; }
        public DateTime? FechaAnterior { get; set; }
        public DateTime FechaNueva { get; set; }
    }

    public class LineaFechaRecepcionNoTocadaDTO
    {
        public int Orden { get; set; }
        public string Producto { get; set; }
        public string Motivo { get; set; }
    }

    public class RespuestaFechaRecepcionCompraDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public DateTime Fecha { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>Las que cambian (con ensayo, las que cambiarían).</summary>
        public List<LineaFechaRecepcionCambiadaDTO> LineasCambiadas { get; set; } = new List<LineaFechaRecepcionCambiadaDTO>();
        public List<LineaFechaRecepcionNoTocadaDTO> LineasNoTocadas { get; set; } = new List<LineaFechaRecepcionNoTocadaDTO>();
        /// <summary>Si la fecha cae en un día no laborable de Algete, el siguiente laborable (se acepta igual); si no, null.</summary>
        public DateTime? SiguienteLaborable { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Una línea del pedido de compra tal como está (todas, pendientes o no).</summary>
    public class LineaPedidoCompraFecha
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public short Estado { get; set; }
        public bool Enviado { get; set; }
        public int Cantidad { get; set; }
        public DateTime? FechaRecepcion { get; set; }

        /// <summary>
        /// Pendiente de recibir: el MISMO criterio que la aplicación por correo (<see cref="RepositorioCorreosSeguimiento.LINEAS_EN_AIRE"/>:
        /// Estado -1 o 1 y Enviado).
        /// </summary>
        /// (Método y no propiedad: la clase se materializa con SqlQuery.)
        public bool EsPendiente() => Enviado && (Estado == -1 || Estado == 1);
    }

    /// <summary>
    /// NestoAPI#857 (Carlos 30/11/26: «Añadir la llamada a la API»; se quiso corregir el 220956 y el 220993 y no había cómo). LA REGLA (pura)
    /// de la fecha de recepción puesta A MANO en un pedido de compra.
    /// <list type="bullet">
    /// <item>Motivo obligatorio (hasta <see cref="LONGITUD_MOTIVO"/>); fecha obligatoria, nunca anterior a hoy, ni a más de
    /// <see cref="DIAS_MAXIMOS"/> días (no hay otra regla de «fecha lejana» para compras: los correos admiten 60 días; una compra de fuera
    /// puede tardar más).</item>
    /// <item>Día no laborable de Algete: se ACEPTA (como las fechas de los correos, que ponen el día de llegada aunque sea sábado; el motor de
    /// #606 ya lo saca en el picking del siguiente laborable) y la respuesta dice cuál es el siguiente laborable.</item>
    /// <item>Solo las líneas pendientes de recibir (<see cref="LineaPedidoCompraFecha.EsPendiente"/>); sin líneas pedidas, todas las pendientes.
    /// Las pedidas que no se pueden tocar van a LineasNoTocadas con su motivo (y las pendientes que ya tienen esa fecha, siempre).</item>
    /// </list>
    /// </summary>
    public static class ReglaFechaRecepcionManual
    {
        public const int LONGITUD_MOTIVO = 200;
        public const int DIAS_MAXIMOS = 365;
        /// <summary>El rastro en Modificaciones (junto a CompraFechaPorCorreo y CompraFechaRecalculada).</summary>
        public const string TABLA_RASTRO = "CompraFechaAMano";

        public const string NO_EXISTE_EN_EL_PEDIDO = "No existe esa línea en el pedido.";
        public const string YA_RECIBIDA = "Ya está recibida.";
        public const string SIN_ENVIAR = "El pedido aún no se ha enviado al proveedor: la fecha se pone al enviarlo.";
        public const string NO_PENDIENTE = "No está pendiente de recibir.";
        public const string MISMA_FECHA = "Ya tenía esa fecha.";
        public const string CAMBIADA_MIENTRAS = "Ha cambiado mientras tanto (recibida o con otra fecha): vuelva a intentarlo.";

        private static readonly CultureInfo es = new CultureInfo("es-ES");

        public static string Dia(DateTime fecha) => fecha.ToString("dd/MM/yyyy", es);

        /// <summary>El error de validación de la petición (para un 400, de usted), o null si es válida.</summary>
        public static string Validar(PeticionFechaRecepcionCompraDTO peticion, DateTime hoy)
        {
            if (peticion == null)
            {
                return "Falta el cuerpo de la petición: { Fecha, Lineas, Motivo, Ensayo }.";
            }
            if (!peticion.Fecha.HasValue)
            {
                return "Falta la fecha de recepción (yyyy-MM-dd).";
            }
            if (string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                return "Indique el motivo del cambio de fecha (queda en el rastro).";
            }
            if (peticion.Motivo.Trim().Length > LONGITUD_MOTIVO)
            {
                return $"El motivo es demasiado largo: como mucho {LONGITUD_MOTIVO} caracteres.";
            }
            DateTime fecha = peticion.Fecha.Value.Date;
            if (fecha < hoy.Date)
            {
                return $"No se puede poner una fecha de recepción anterior a hoy ({Dia(hoy.Date)}).";
            }
            if (fecha > hoy.Date.AddDays(DIAS_MAXIMOS))
            {
                return $"La fecha {Dia(fecha)} está a más de un año: revísela.";
            }
            if (peticion.Lineas != null && peticion.Lineas.Any(o => o <= 0))
            {
                return "Los números de orden de las líneas tienen que ser positivos.";
            }
            return null;
        }

        /// <summary>Qué líneas cambian y cuáles no (con su motivo). PURA.</summary>
        public static (List<LineaPedidoCompraFecha> Cambian, List<LineaFechaRecepcionNoTocadaDTO> NoTocadas) Decidir(
            IEnumerable<LineaPedidoCompraFecha> lineasDelPedido, IEnumerable<int> ordenes, DateTime fecha)
        {
            List<LineaPedidoCompraFecha> todas = (lineasDelPedido ?? Enumerable.Empty<LineaPedidoCompraFecha>()).Where(l => l != null).ToList();
            List<int> pedidas = ordenes?.Distinct().ToList();
            bool conLineas = pedidas != null && pedidas.Any();
            var cambian = new List<LineaPedidoCompraFecha>();
            var noTocadas = new List<LineaFechaRecepcionNoTocadaDTO>();
            IEnumerable<LineaPedidoCompraFecha> elegidas = conLineas ? todas.Where(l => pedidas.Contains(l.NumeroOrden)) : todas;
            foreach (LineaPedidoCompraFecha linea in elegidas.OrderBy(l => l.NumeroOrden))
            {
                string motivo = null;
                if (!linea.EsPendiente())
                {
                    if (!conLineas)
                    {
                        continue; // sin líneas pedidas solo cuentan las pendientes: lo recibido no se nombra
                    }
                    motivo = linea.Estado >= 2 ? YA_RECIBIDA : !linea.Enviado && (linea.Estado == -1 || linea.Estado == 1) ? SIN_ENVIAR : NO_PENDIENTE;
                }
                else if (linea.FechaRecepcion.HasValue && linea.FechaRecepcion.Value.Date == fecha.Date)
                {
                    motivo = MISMA_FECHA;
                }
                if (motivo == null)
                {
                    cambian.Add(linea);
                }
                else
                {
                    noTocadas.Add(new LineaFechaRecepcionNoTocadaDTO { Orden = linea.NumeroOrden, Producto = linea.Producto?.Trim(), Motivo = motivo });
                }
            }
            if (conLineas)
            {
                var existen = new HashSet<int>(todas.Select(l => l.NumeroOrden));
                noTocadas.AddRange(pedidas.Where(o => !existen.Contains(o)).Select(o => new LineaFechaRecepcionNoTocadaDTO { Orden = o, Motivo = NO_EXISTE_EN_EL_PEDIDO }));
            }
            return (cambian, noTocadas.OrderBy(n => n.Orden).ToList());
        }

        /// <summary>El mensaje de la respuesta (de usted).</summary>
        public static string Mensaje(int pedido, DateTime fecha, int cambiadas, bool ensayo, bool hayPendientes, DateTime? siguienteLaborable)
        {
            string lineas = cambiadas == 1 ? "1 línea" : $"{cambiadas} líneas";
            string texto;
            if (cambiadas == 0)
            {
                texto = hayPendientes
                    ? $"No hay nada que cambiar en el pedido de compra {pedido}: las líneas pendientes de recibir ya tenían la fecha {Dia(fecha)} o no se pueden tocar."
                    : $"No hay nada que cambiar en el pedido de compra {pedido}: no tiene ninguna línea pendiente de recibir.";
            }
            else if (ensayo)
            {
                texto = $"Ensayo: se pondría la fecha de recepción {Dia(fecha)} en {lineas} del pedido de compra {pedido}. No se ha cambiado nada.";
            }
            else
            {
                texto = $"Puesta la fecha de recepción {Dia(fecha)} en {lineas} del pedido de compra {pedido}.";
            }
            if (siguienteLaborable.HasValue)
            {
                texto += $" El {Dia(fecha)} no es laborable en Algete: se acepta igual (como las fechas de los correos); el siguiente laborable es el {Dia(siguienteLaborable.Value)}.";
            }
            return texto;
        }

        /// <summary>El siguiente laborable de Algete si <paramref name="fecha"/> no lo es (sábado, domingo o festivo); si lo es, null.</summary>
        public static DateTime? SiguienteLaborableSiNoLoEs(DateTime fecha, Func<DateTime, bool> esFestivo)
        {
            DateTime dia = fecha.Date;
            bool laborable = dia.DayOfWeek != DayOfWeek.Saturday && dia.DayOfWeek != DayOfWeek.Sunday && (esFestivo == null || !esFestivo(dia));
            return laborable ? (DateTime?)null : ReglaDisponibleCompra.Calcular(dia, null, TimeSpan.Zero, esFestivo);
        }

        public static string RastroAnterior(string empresa, int pedido, IEnumerable<LineaPedidoCompraFecha> cambian) => JsonConvert.SerializeObject(new
        {
            Empresa = empresa,
            Pedido = pedido,
            Lineas = (cambian ?? Enumerable.Empty<LineaPedidoCompraFecha>()).Select(l => new
            {
                l.NumeroOrden,
                l.Producto,
                FechaRecepcion = l.FechaRecepcion?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            })
        });

        public static string RastroNuevo(string empresa, int pedido, DateTime fecha, IEnumerable<int> ordenes, string motivo, string usuario) => JsonConvert.SerializeObject(new
        {
            Empresa = empresa,
            Pedido = pedido,
            FechaRecepcion = fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Ordenes = (ordenes ?? Enumerable.Empty<int>()).ToList(),
            LineasCambiadas = (ordenes ?? Enumerable.Empty<int>()).Count(),
            Origen = "A mano",
            Motivo = motivo,
            Usuario = usuario
        });
    }

    public interface IRepositorioFechaRecepcionManual
    {
        /// <summary>Todas las líneas del pedido (pendientes o no); null si el pedido no existe (CabPedidoCmp).</summary>
        Task<List<LineaPedidoCompraFecha>> LeerLineas(string empresa, int pedido);

        /// <summary>
        /// En una transacción: pone la fecha (LinPedidoCmp.FechaRecepción, Usuario = <paramref name="usuario"/>, [Fecha Modificación]) a cada
        /// línea SOLO si sigue pendiente de recibir y con la fecha leída, y si alguna cambia, una fila en Modificaciones
        /// (<see cref="ReglaFechaRecepcionManual.TABLA_RASTRO"/>) con antes/después y el motivo. Devuelve los nº de orden cambiados.
        /// </summary>
        Task<List<int>> GuardarFechas(string empresa, int pedido, List<LineaPedidoCompraFecha> cambian, DateTime fecha, string usuario, string motivo);
    }

    public class RepositorioFechaRecepcionManualSql : IRepositorioFechaRecepcionManual
    {
        internal const string SQL_EXISTE = "SELECT COUNT(*) FROM dbo.CabPedidoCmp WITH (NOLOCK) WHERE Empresa = @empresa AND [Número] = @pedido";

        internal const string SQL_LINEAS = @"
SELECT c.[NºOrden] AS NumeroOrden, RTRIM(c.Producto) AS Producto, c.Estado, c.Enviado, CAST(ISNULL(c.Cantidad, 0) AS int) AS Cantidad,
    c.[FechaRecepción] AS FechaRecepcion
FROM dbo.LinPedidoCmp c WITH (NOLOCK)
WHERE c.Empresa = @empresa AND c.[Número] = @pedido
ORDER BY c.[NºOrden]";

        // Lo mismo que la aplicación por correo (SQL_CAMBIAR_FECHA): sin disparador que toque FechaRecepción, Usuario y [Fecha Modificación] aquí
        internal const string SQL_CAMBIAR = @"
UPDATE c SET [FechaRecepción] = @fecha, Usuario = @usuario, [Fecha Modificación] = GETDATE()
FROM dbo.LinPedidoCmp c
WHERE c.Empresa = @empresa AND c.[Número] = @pedido AND c.[NºOrden] = @orden AND " + RepositorioCorreosSeguimiento.LINEAS_EN_AIRE + @"
  AND ((@antes IS NULL AND c.[FechaRecepción] IS NULL) OR CAST(c.[FechaRecepción] AS date) = CAST(@antes AS date))";

        private readonly Func<NVEntities> crearContexto;

        public RepositorioFechaRecepcionManualSql(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        private static SqlParameter[] Pedido(string empresa, int pedido) => new[]
        {
            new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa },
            new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido }
        };

        public async Task<List<LineaPedidoCompraFecha>> LeerLineas(string empresa, int pedido)
        {
            using (NVEntities db = crearContexto())
            {
                int existe = (await db.Database.SqlQuery<int>(SQL_EXISTE, Pedido(empresa, pedido)).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
                if (existe == 0)
                {
                    return null;
                }
                return await db.Database.SqlQuery<LineaPedidoCompraFecha>(SQL_LINEAS, Pedido(empresa, pedido)).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<int>> GuardarFechas(string empresa, int pedido, List<LineaPedidoCompraFecha> cambian, DateTime fecha, string usuario, string motivo)
        {
            var cambiadas = new List<int>();
            using (NVEntities db = crearContexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                foreach (LineaPedidoCompraFecha linea in cambian ?? new List<LineaPedidoCompraFecha>())
                {
                    int filas = await db.Database.ExecuteSqlCommandAsync(SQL_CAMBIAR, Pedido(empresa, pedido).Concat(new[]
                    {
                        new SqlParameter("@orden", SqlDbType.Int) { Value = linea.NumeroOrden },
                        new SqlParameter("@fecha", SqlDbType.DateTime) { Value = fecha.Date },
                        new SqlParameter("@antes", SqlDbType.DateTime) { Value = (object)linea.FechaRecepcion?.Date ?? DBNull.Value },
                        new SqlParameter("@usuario", SqlDbType.VarChar, 30) { Value = Recortar(usuario, 30) ?? "DESCONOCIDO" }
                    }).ToArray()).ConfigureAwait(false);
                    if (filas > 0)
                    {
                        cambiadas.Add(linea.NumeroOrden);
                    }
                }
                if (cambiadas.Any())
                {
                    _ = await db.Database.ExecuteSqlCommandAsync(RepositorioCorreosSeguimiento.SQL_RASTRO,
                        new SqlParameter("@tabla", SqlDbType.NVarChar, 100) { Value = ReglaFechaRecepcionManual.TABLA_RASTRO },
                        new SqlParameter("@anterior", SqlDbType.NVarChar, -1) { Value = ReglaFechaRecepcionManual.RastroAnterior(empresa, pedido, cambian.Where(l => cambiadas.Contains(l.NumeroOrden))) },
                        new SqlParameter("@nuevo", SqlDbType.NVarChar, -1) { Value = ReglaFechaRecepcionManual.RastroNuevo(empresa, pedido, fecha, cambiadas, motivo, usuario) },
                        new SqlParameter("@usuarioRastro", SqlDbType.NVarChar, 100) { Value = (object)Recortar(usuario, 100) ?? DBNull.Value }).ConfigureAwait(false);
                }
                transaccion.Commit();
            }
            return cambiadas;
        }

        private static string Recortar(string texto, int maximo)
        {
            string limpio = texto?.Trim();
            return limpio == null || limpio.Length <= maximo ? limpio : limpio.Substring(0, maximo);
        }
    }

    public enum CodigoFechaRecepcionManual
    {
        Ok,
        Invalida,
        NoExiste
    }

    public class ResultadoFechaRecepcionManual
    {
        public CodigoFechaRecepcionManual Codigo { get; set; }
        public string Mensaje { get; set; }
        public RespuestaFechaRecepcionCompraDTO Respuesta { get; set; }
    }

    /// <summary>
    /// NestoAPI#857 (Carlos 30/11/26): pone A MANO la fecha de recepción de las líneas pendientes de un pedido de compra. Los efectos son los
    /// del cambio de fecha por correo (#857 fase 3) y de la vencida (#865), por las MISMAS piezas: LinPedidoCmp con Usuario (la persona) y
    /// [Fecha Modificación], rastro en Modificaciones y, si retrasa algo con lo que contaban pedidos de venta, la promesa en riesgo (#693) con
    /// <see cref="CambiosCompraPromesaRiesgo.AnotarCambioFecha"/>. Con ensayo no escribe ni anota nada.
    /// </summary>
    public class ServicioFechaRecepcionManual
    {
        private readonly IRepositorioFechaRecepcionManual repositorio;
        private readonly Func<DateTime> hoy;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPromesaRiesgo;
        private readonly Action<Exception> registrar;

        public ServicioFechaRecepcionManual(IRepositorioFechaRecepcionManual repositorio, Func<DateTime> hoy, Func<DateTime, bool> esFestivo = null,
            Action<string, IEnumerable<string>, string, IDictionary<string, CausaPromesaRiesgo>> anotarPromesaRiesgo = null, Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.hoy = hoy ?? (() => DateTime.Today);
            this.esFestivo = esFestivo ?? (d => NestoAPI.Models.RecursosHumanos.GestorFestivos.EsFestivo(d, Constantes.Almacenes.ALGETE));
            this.anotarPromesaRiesgo = anotarPromesaRiesgo ?? EventosPromesaRiesgo.Anotar;
            this.registrar = registrar ?? (_ => { });
        }

        public async Task<ResultadoFechaRecepcionManual> Cambiar(string empresa, int pedido, PeticionFechaRecepcionCompraDTO peticion, string usuario)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string error = ReglaFechaRecepcionManual.Validar(peticion, hoy());
            if (error != null)
            {
                return new ResultadoFechaRecepcionManual { Codigo = CodigoFechaRecepcionManual.Invalida, Mensaje = error };
            }
            DateTime fecha = peticion.Fecha.Value.Date;
            string motivo = peticion.Motivo.Trim();
            List<LineaPedidoCompraFecha> lineas = await repositorio.LeerLineas(empresa, pedido).ConfigureAwait(false);
            if (lineas == null)
            {
                return new ResultadoFechaRecepcionManual
                {
                    Codigo = CodigoFechaRecepcionManual.NoExiste, Mensaje = $"No existe el pedido de compra {pedido} en la empresa {empresa}."
                };
            }
            (List<LineaPedidoCompraFecha> cambian, List<LineaFechaRecepcionNoTocadaDTO> noTocadas) = ReglaFechaRecepcionManual.Decidir(lineas, peticion.Lineas, fecha);
            var respuesta = new RespuestaFechaRecepcionCompraDTO
            {
                Empresa = empresa,
                Pedido = pedido,
                Fecha = fecha,
                Ensayo = peticion.Ensayo,
                LineasNoTocadas = noTocadas,
                SiguienteLaborable = ReglaFechaRecepcionManual.SiguienteLaborableSiNoLoEs(fecha, esFestivo)
            };
            List<LineaPedidoCompraFecha> hechas = cambian;
            if (!peticion.Ensayo && cambian.Any())
            {
                List<int> cambiadas = await repositorio.GuardarFechas(empresa, pedido, cambian, fecha, usuario, motivo).ConfigureAwait(false) ?? new List<int>();
                hechas = cambian.Where(l => cambiadas.Contains(l.NumeroOrden)).ToList();
                respuesta.LineasNoTocadas.AddRange(cambian.Where(l => !cambiadas.Contains(l.NumeroOrden)).Select(l => new LineaFechaRecepcionNoTocadaDTO
                {
                    Orden = l.NumeroOrden, Producto = l.Producto?.Trim(), Motivo = ReglaFechaRecepcionManual.CAMBIADA_MIENTRAS
                }));
                respuesta.LineasNoTocadas = respuesta.LineasNoTocadas.OrderBy(n => n.Orden).ToList();
                if (hechas.Any())
                {
                    // 03/12/26: poner la fecha a mano CONFIRMA un pedido de compra viejo (ReglaPedidoCompraViejo): que cuente ya, sin esperar a la caché
                    ConfirmacionesPedidoCompra.Olvidar();
                    AnotarPromesaRiesgo(empresa, pedido, hechas, fecha);
                }
            }
            respuesta.LineasCambiadas = hechas.Select(l => new LineaFechaRecepcionCambiadaDTO
            {
                Orden = l.NumeroOrden, Producto = l.Producto?.Trim(), FechaAnterior = l.FechaRecepcion?.Date, FechaNueva = fecha
            }).ToList();
            respuesta.Mensaje = ReglaFechaRecepcionManual.Mensaje(pedido, fecha, respuesta.LineasCambiadas.Count, peticion.Ensayo,
                lineas.Any(l => l.EsPendiente()), respuesta.SiguienteLaborable);
            return new ResultadoFechaRecepcionManual { Codigo = CodigoFechaRecepcionManual.Ok, Mensaje = respuesta.Mensaje, Respuesta = respuesta };
        }

        /// <summary>NestoAPI#693: la misma pieza que la fecha de un correo y la vencida. Nunca rompe la petición.</summary>
        private void AnotarPromesaRiesgo(string empresa, int pedido, List<LineaPedidoCompraFecha> hechas, DateTime fecha)
        {
            try
            {
                _ = CambiosCompraPromesaRiesgo.AnotarCambioFecha(empresa, pedido, hechas.Select(l => new LineaCompraPromesaRiesgo
                {
                    Id = l.NumeroOrden, Producto = l.Producto?.Trim(), Estado = l.Estado, Enviado = l.Enviado, Cantidad = l.Cantidad, FechaRecepcion = l.FechaRecepcion
                }), _ => fecha, $"pedido a proveedor {pedido}: fecha de recepción puesta a mano", anotarPromesaRiesgo);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Fecha de recepción a mano #857] No se ha podido anotar el cambio del pedido {pedido} para la promesa en riesgo: {ex.Message}", ex));
            }
        }
    }
}
