using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>NestoAPI#765: lo que hace falta de un pedido para saber si es una nota de entrega que no ha pasado por el packing.</summary>
    public class EstadoNotaPacking
    {
        public bool NotaEntrega { get; set; }
        public string Ruta { get; set; }
        /// <summary>El de NotasEntregaCabecera; null = sin fila = Entrega (decisión 1 de #755).</summary>
        public string Tipo { get; set; }
        /// <summary>Alguna línea en curso (Estado 1) con picking.</summary>
        public bool TienePicking { get; set; }
        /// <summary>Algún envío del pedido grabado (EnviosAgencia.Estado &gt;= 0: en curso, tramitado, entregado...).</summary>
        public bool TieneEnvio { get; set; }
        /// <summary>Sugerencia 1608: alguna línea en curso (Estado 1), con o sin picking.</summary>
        public bool TieneLineasEnCurso { get; set; }
        /// <summary>
        /// Incidencia 1629: líneas ya en nota de entrega (−2) con su baja de stock `_EntregFac` todavía en PreExtrProducto (la nota se
        /// quedó a medias: se terminan con POST …/TerminarEntrega).
        /// </summary>
        public int LineasAMedias { get; set; }
    }

    public interface IRepositorioEstadoNotaPacking
    {
        /// <summary>Null si el pedido no existe.</summary>
        Task<EstadoNotaPacking> Leer(string empresa, int pedido);
    }

    public class RepositorioEstadoNotaPacking : IRepositorioEstadoNotaPacking
    {
        internal const string SQL_ESTADO = @"
SELECT CAST(c.NotaEntrega AS bit) AS NotaEntrega, RTRIM(c.Ruta) AS Ruta, RTRIM(n.Tipo) AS Tipo,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM LinPedidoVta l
                              WHERE l.Empresa = c.Empresa AND l.[Número] = c.[Número] AND l.Estado = 1 AND l.Picking > 0)
                 THEN 1 ELSE 0 END AS bit) AS TienePicking,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM EnviosAgencia e WHERE e.Pedido = c.[Número] AND e.Estado >= 0)
                 THEN 1 ELSE 0 END AS bit) AS TieneEnvio,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM LinPedidoVta l
                              WHERE l.Empresa = c.Empresa AND l.[Número] = c.[Número] AND l.Estado = 1)
                 THEN 1 ELSE 0 END AS bit) AS TieneLineasEnCurso,
       (SELECT COUNT(*) FROM LinPedidoVta l
             INNER JOIN PreExtrProducto p ON p.Empresa = l.Empresa AND p.LinPedido = l.[Nº Orden] AND p.Diario = '_EntregFac'
        WHERE l.Empresa = c.Empresa AND l.[Número] = c.[Número] AND l.Estado = -2) AS LineasAMedias
FROM CabPedidoVta c
     LEFT JOIN NotasEntregaCabecera n ON n.Empresa = c.Empresa AND n.Pedido = c.[Número]
WHERE c.Empresa = @p0 AND c.[Número] = @p1";

        private readonly NVEntities db;

        public RepositorioEstadoNotaPacking(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<EstadoNotaPacking> Leer(string empresa, int pedido)
        {
            List<EstadoNotaPacking> filas = await db.Database.SqlQuery<EstadoNotaPacking>(SQL_ESTADO, empresa?.Trim(), pedido)
                .ToListAsync().ConfigureAwait(false);
            return filas.FirstOrDefault();
        }
    }

    public interface IGuardiaNotaSinPacking
    {
        /// <summary>
        /// Por qué no se puede procesar la nota sin preguntar (es de ENTREGA y no tiene picking o no tiene envío), o null si se puede
        /// (no es nota, es de recogida o ya ha pasado por el packing).
        /// </summary>
        Task<string> Motivo(string empresa, int pedido);

        /// <summary>¿Es una nota (de entrega o de recogida) de una ruta de reparto propio? Esas las procesa Facturar rutas.</summary>
        Task<bool> EsNotaDeRepartoPropio(string empresa, int pedido);

        /// <summary>Sugerencia 1608: por qué no se puede «Entregar ahora» la nota (<see cref="ReglaEntregarNotaAhora"/>), o null si se puede.</summary>
        Task<string> MotivoNoEntregarAhora(string empresa, int nota);
    }

    /// <summary>
    /// NestoAPI#765 (decisión 4 de #755): TODA nota de ENTREGA, también la de solo texto, pasa por picking y packing; los bultos, la
    /// etiqueta y el reembolso salen del packing. Procesar la nota (FacturarPedido: «Crear albarán» del detalle de Nesto) antes la pasa a
    /// −2 y ya no sale en ningún sitio, así que una nota de entrega sin picking o sin envío necesita la confirmación de quien la procesa
    /// (<see cref="Models.Facturas.FacturarPedidoRequestDTO.SaltarPacking"/>). Las de RECOGIDA no pasan por packing: nunca se para.
    /// </summary>
    public class GuardiaNotaSinPacking : IGuardiaNotaSinPacking
    {
        /// <summary>El código de <see cref="Models.Facturas.PedidoConErrorDTO.Codigo"/> con el que Nesto pregunta y reintenta.</summary>
        public const string CODIGO = "NOTA_SIN_PACKING";
        public const string TIPO_ERROR = "Nota sin packing";

        private readonly IRepositorioEstadoNotaPacking repositorio;

        public GuardiaNotaSinPacking(IRepositorioEstadoNotaPacking repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        public async Task<string> Motivo(string empresa, int pedido)
            => MotivoSinPacking(await repositorio.Leer(empresa, pedido).ConfigureAwait(false), pedido);

        public async Task<bool> EsNotaDeRepartoPropio(string empresa, int pedido)
            => EsNotaDeRepartoPropio(await repositorio.Leer(empresa, pedido).ConfigureAwait(false));

        public async Task<string> MotivoNoEntregarAhora(string empresa, int nota)
            => ReglaEntregarNotaAhora.Motivo(await repositorio.Leer(empresa, nota).ConfigureAwait(false), nota);

        internal static string MotivoSinPacking(EstadoNotaPacking estado, int pedido)
        {
            // Las de recogida no pasan por packing y las de cobro (NestoAPI#786) ni tienen líneas ni bultos.
            string tipo = TiposNotaEntrega.Normalizar(estado?.Tipo);
            if (estado == null || !estado.NotaEntrega || tipo == TiposNotaEntrega.RECOGIDA || tipo == TiposNotaEntrega.COBRO)
            {
                return null;
            }
            if (!estado.TienePicking)
            {
                return $"La nota de entrega {pedido} no ha pasado por el picking ni por el packing: no tiene bultos, etiqueta ni reembolso.";
            }
            if (!estado.TieneEnvio)
            {
                return $"La nota de entrega {pedido} no ha pasado por el packing: no tiene envío (los bultos, la etiqueta y el reembolso salen del packing).";
            }
            return null;
        }

        internal static bool EsNotaDeRepartoPropio(EstadoNotaPacking estado)
            => estado != null && estado.NotaEntrega && RutasRepartoPropio.EsRutaPropia(estado.Ruta);
    }
}
