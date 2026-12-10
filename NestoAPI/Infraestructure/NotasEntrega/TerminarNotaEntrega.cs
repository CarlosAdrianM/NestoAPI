using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>Incidencia 1629: una baja de stock `_EntregFac` pendiente de una línea de la nota (PreExtrProducto con su LinPedido).</summary>
    public class LineaNotaAMedias
    {
        /// <summary>PreExtrProducto.[Nº Orden].</summary>
        public int NumeroOrdenPre { get; set; }
        public int LinPedido { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public string Almacen { get; set; }
        /// <summary>PreExtrProducto.Cantidad (negativa: sale del almacén).</summary>
        public int Cantidad { get; set; }
        public int EstadoPre { get; set; }
        public int? NumeroTraspaso { get; set; }
        /// <summary>LinPedidoVta.Estado de la línea (−2 si la nota ya consta como entregada).</summary>
        public int EstadoLinea { get; set; }
        /// <summary>¿Ya hay en ExtractoProducto un apunte `_EntregFac` de esa línea? Si lo hay, dar otra baja la duplicaría.</summary>
        public bool YaEnExtracto { get; set; }
        /// <summary>Cuántas filas del diario `_EntregFac` llevan el mismo traspaso (tienen que ser solo las de la nota).</summary>
        public int LineasDelTraspasoEnDiario { get; set; }
    }

    public class LineaTerminadaNotaDTO
    {
        public int LinPedido { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public string Almacen { get; set; }
        /// <summary>Unidades que salen del almacén.</summary>
        public int Unidades { get; set; }
    }

    /// <summary>Respuesta de POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega.</summary>
    public class TerminarNotaEntregaDTO
    {
        public string Empresa { get; set; }
        public int Nota { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>True si se ha dado de baja el stock ahora (nunca en ensayo).</summary>
        public bool Terminada { get; set; }
        /// <summary>True si no había nada pendiente (otra llamada ya la terminó, o nunca estuvo a medias): no se ha hecho nada.</summary>
        public bool NadaPendiente { get; set; }
        public string Mensaje { get; set; }
        public List<LineaTerminadaNotaDTO> Lineas { get; set; } = new List<LineaTerminadaNotaDTO>();
        /// <summary>El stock leído antes de la baja, por almacén y producto (null = el almacén admite negativos).</summary>
        public List<SalidaStockNota> Stock { get; set; } = new List<SalidaStockNota>();
    }

    public interface IRepositorioNotasAMedias
    {
        /// <summary>Las bajas `_EntregFac` pendientes (en PreExtrProducto) de las líneas de la nota; bloqueadas si se pide.</summary>
        Task<List<LineaNotaAMedias>> Leer(NVEntities db, string empresa, int nota, bool bloquear);
    }

    public class RepositorioNotasAMediasSql : IRepositorioNotasAMedias
    {
        internal const string SQL_LINEAS_A_MEDIAS = @"
SELECT p.[Nº Orden] AS NumeroOrdenPre, p.LinPedido AS LinPedido, RTRIM(p.[Número]) AS Producto, RTRIM(l.Texto) AS Descripcion,
       RTRIM(p.[Almacén]) AS Almacen, CAST(p.Cantidad AS int) AS Cantidad, CAST(p.Estado AS int) AS EstadoPre,
       p.[NºTraspaso] AS NumeroTraspaso, CAST(l.Estado AS int) AS EstadoLinea,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM ExtractoProducto e
                              WHERE e.Empresa = p.Empresa AND e.[Número] = p.[Número] AND e.[Almacén] = p.[Almacén]
                                AND e.Diario = p.Diario AND e.LinPedido = p.LinPedido)
                 THEN 1 ELSE 0 END AS bit) AS YaEnExtracto,
       (SELECT COUNT(*) FROM PreExtrProducto o
        WHERE o.Empresa = p.Empresa AND o.Diario = p.Diario AND o.[NºTraspaso] = p.[NºTraspaso]) AS LineasDelTraspasoEnDiario
FROM PreExtrProducto p{0}
     INNER JOIN LinPedidoVta l ON l.Empresa = p.Empresa AND l.[Nº Orden] = p.LinPedido
WHERE p.Empresa = @p0 AND p.Diario = @p2 AND l.[Número] = @p1
ORDER BY p.[Nº Orden]";

        public Task<List<LineaNotaAMedias>> Leer(NVEntities db, string empresa, int nota, bool bloquear)
        {
            string sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, SQL_LINEAS_A_MEDIAS, bloquear ? " WITH (UPDLOCK, HOLDLOCK)" : string.Empty);
            return db.Database.SqlQuery<LineaNotaAMedias>(sql,
                new SqlParameter("@p0", SqlDbType.Char, 3) { Value = empresa?.Trim() ?? (object)DBNull.Value },
                new SqlParameter("@p1", SqlDbType.Int) { Value = nota },
                new SqlParameter("@p2", SqlDbType.Char, 10) { Value = Constantes.DiariosProducto.ENTREGA_FACTURADA }).ToListAsync();
        }
    }

    /// <summary>
    /// Incidencia 1629: cuándo se puede terminar una nota a medias (líneas en −2 con su baja `_EntregFac` pendiente en PreExtrProducto y
    /// sin apunte en ExtractoProducto). Pura. Devuelve el motivo (de usted) si NO se puede, o null.
    /// </summary>
    public static class ReglaTerminarNotaAMedias
    {
        public static string Motivo(IReadOnlyCollection<LineaNotaAMedias> filas, int nota)
        {
            if (filas == null || filas.Count == 0)
            {
                return null;
            }
            LineaNotaAMedias noEntregada = filas.FirstOrDefault(f => f.EstadoLinea != Constantes.EstadosLineaVenta.NOTA_ENTREGA);
            if (noEntregada != null)
            {
                return $"La línea {noEntregada.LinPedido} de la nota {nota} no consta como entregada (estado {noEntregada.EstadoLinea}): " +
                    "no es una nota a medias. Entréguela por su camino. No se ha hecho nada.";
            }
            LineaNotaAMedias duplicada = filas.FirstOrDefault(f => f.YaEnExtracto);
            if (duplicada != null)
            {
                return $"La línea {duplicada.LinPedido} ({duplicada.Producto}) de la nota {nota} ya tiene su baja en el extracto del producto: " +
                    "otra baja la duplicaría. Hay que revisarla a mano. No se ha hecho nada.";
            }
            LineaNotaAMedias apartada = filas.FirstOrDefault(f => f.EstadoPre < 0);
            if (apartada != null)
            {
                return $"La baja pendiente de la línea {apartada.LinPedido} de la nota {nota} está apartada (estado {apartada.EstadoPre}): " +
                    "hay que revisarla a mano. No se ha hecho nada.";
            }
            List<int?> traspasos = filas.Select(f => f.NumeroTraspaso).Distinct().ToList();
            if (traspasos.Count != 1 || !traspasos[0].HasValue || traspasos[0].Value <= 0)
            {
                return $"Las bajas pendientes de la nota {nota} no llevan un único número de traspaso: hay que revisarlas a mano. No se ha hecho nada.";
            }
            if (filas.Any(f => f.LineasDelTraspasoEnDiario != filas.Count))
            {
                return $"En el diario {Constantes.DiariosProducto.ENTREGA_FACTURADA} hay líneas del traspaso {traspasos[0]} que no son de la nota {nota}: " +
                    "hay que revisarlas a mano. No se ha hecho nada.";
            }
            return null;
        }

        /// <summary>Lo que sale de cada almacén y producto (las filas llevan la cantidad en negativo).</summary>
        public static List<SalidaStockNota> Salidas(IEnumerable<LineaNotaAMedias> filas)
        {
            return (filas ?? Enumerable.Empty<LineaNotaAMedias>())
                .GroupBy(f => new { Almacen = f.Almacen?.Trim().ToUpperInvariant(), Producto = f.Producto?.Trim() })
                .Select(g => new SalidaStockNota
                {
                    Almacen = g.Key.Almacen,
                    Producto = g.Key.Producto,
                    Descripcion = g.Select(f => f.Descripcion?.Trim()).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
                    Unidades = -g.Sum(f => f.Cantidad)
                })
                .Where(s => s.Unidades > 0)
                .ToList();
        }

        public static string MensajeTerminada(int nota, int lineas)
            => $"Nota {nota} terminada: se ha dado de baja del stock lo de {(lineas == 1 ? "1 línea" : $"{lineas} líneas")} que se había quedado pendiente.";

        public static string MensajeEnsayo(int nota, int lineas)
            => $"Ensayo: se daría de baja del stock lo de {(lineas == 1 ? "1 línea" : $"{lineas} líneas")} de la nota {nota} que se quedó pendiente. " +
                "No se ha cambiado nada; para hacerlo, repita con ensayo=false.";

        public static string MensajeNadaPendiente(int nota)
            => $"La nota {nota} no tiene ninguna baja de stock pendiente: no hay nada que terminar.";
    }

    /// <summary>
    /// Incidencia 1629: termina una nota que se quedó a medias (líneas en −2 y su baja `_EntregFac` pendiente en PreExtrProducto, sin
    /// apunte en ExtractoProducto). Solo las bajas de ESA nota (su traspaso; el resto del diario se aparta), con el stock comprobado
    /// antes, por el único punto de llamada a prdExtrProducto y en una transacción. Idempotente: lo que ya está contabilizado no está en
    /// PreExtrProducto (el procedimiento lo borra), así que la segunda llamada no encuentra nada y no hace nada.
    /// </summary>
    public interface IServicioTerminarNotaEntrega
    {
        Task<TerminarNotaEntregaDTO> Terminar(string empresa, int nota, bool ensayo, string usuario);
    }

    public class ServicioTerminarNotaEntrega : IServicioTerminarNotaEntrega
    {
        internal const string TABLA_MODIFICACIONES = "NotaEntregaTerminada";

        private readonly NVEntities db;
        private readonly IRepositorioNotasAMedias repositorio;
        private readonly IServicioExtractoProducto extractos;
        private readonly IBdNotaEntrega bd;

        public ServicioTerminarNotaEntrega(NVEntities db, IRepositorioNotasAMedias repositorio = null, IServicioExtractoProducto extractos = null,
            IBdNotaEntrega bd = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.repositorio = repositorio ?? new RepositorioNotasAMediasSql();
            this.extractos = extractos ?? new ServicioExtractoProducto();
            this.bd = bd ?? new BdNotaEntregaSql();
        }

        public async Task<TerminarNotaEntregaDTO> Terminar(string empresa, int nota, bool ensayo, string usuario)
        {
            var respuesta = new TerminarNotaEntregaDTO { Empresa = empresa, Nota = nota, Ensayo = ensayo };
            using (IAmbitoTransaccionNota transaccion = bd.Abrir(db))
            {
                try
                {
                    List<LineaNotaAMedias> filas = await repositorio.Leer(db, empresa, nota, bloquear: true).ConfigureAwait(false) ?? new List<LineaNotaAMedias>();
                    if (!filas.Any())
                    {
                        transaccion.Deshacer();
                        respuesta.NadaPendiente = true;
                        respuesta.Mensaje = ReglaTerminarNotaAMedias.MensajeNadaPendiente(nota);
                        return respuesta;
                    }
                    string motivo = ReglaTerminarNotaAMedias.Motivo(filas, nota);
                    if (motivo != null)
                    {
                        throw new NestoBusinessException(motivo) { StatusCode = HttpStatusCode.Conflict };
                    }
                    respuesta.Lineas = filas.Select(f => new LineaTerminadaNotaDTO
                    {
                        LinPedido = f.LinPedido,
                        Producto = f.Producto,
                        Descripcion = f.Descripcion,
                        Almacen = f.Almacen,
                        Unidades = -f.Cantidad
                    }).ToList();

                    List<SalidaStockNota> salidas = ReglaTerminarNotaAMedias.Salidas(filas);
                    if (salidas.Any() && ReglaBajaStockNota.SeComprueba(empresa))
                    {
                        _ = await ReglaBajaStockNota.LeerStock(bd, db, empresa, salidas).ConfigureAwait(false);
                        List<SalidaStockNota> sinStock = ReglaBajaStockNota.SinStock(salidas);
                        if (sinStock.Any())
                        {
                            throw new NestoBusinessException(ReglaBajaStockNota.MensajeSinStock(nota, sinStock)) { IsWarning = true };
                        }
                    }
                    respuesta.Stock = salidas;

                    if (ensayo)
                    {
                        transaccion.Deshacer();
                        respuesta.Mensaje = ReglaTerminarNotaAMedias.MensajeEnsayo(nota, filas.Count);
                        return respuesta;
                    }

                    int traspaso = filas[0].NumeroTraspaso.Value;
                    int resultado;
                    try
                    {
                        resultado = await extractos.ContabilizarDiarioDelTraspaso(db, empresa, Constantes.DiariosProducto.ENTREGA_FACTURADA, traspaso, null)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception(ReglaBajaStockNota.MensajeFalloBaja(nota, ex, salidas), ex);
                    }
                    if (resultado <= 0)
                    {
                        throw new Exception(ReglaBajaStockNota.MensajeFalloBaja(nota, new Exception(
                            $"prdExtrProducto no ha contabilizado el diario {Constantes.DiariosProducto.ENTREGA_FACTURADA} (devuelve {resultado})"), salidas));
                    }

                    _ = db.Modificaciones.Add(new Modificacion
                    {
                        Tabla = TABLA_MODIFICACIONES,
                        Anterior = $"Nota {nota} (empresa {empresa}): {filas.Count} línea(s) en nota de entrega con la baja de stock pendiente " +
                            $"en PreExtrProducto ({Constantes.DiariosProducto.ENTREGA_FACTURADA}, traspaso {traspaso}, sin apunte en ExtractoProducto)",
                        Nuevo = "Baja de stock terminada (incidencia 1629): " + string.Join("; ", respuesta.Lineas.Select(l =>
                            $"línea {l.LinPedido}, {l.Producto} en {l.Almacen}, {l.Unidades} ud.")),
                        Usuario = usuario?.Length > 50 ? usuario.Substring(0, 50) : usuario
                    });
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    transaccion.Confirmar();
                    respuesta.Terminada = true;
                    respuesta.Mensaje = ReglaTerminarNotaAMedias.MensajeTerminada(nota, filas.Count);
                    return respuesta;
                }
                catch
                {
                    transaccion.Deshacer();
                    if (transaccion.EsPropia)
                    {
                        bd.OlvidarCambiosSinGuardar(db, null);
                    }
                    throw;
                }
            }
        }
    }
}
