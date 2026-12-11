using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Core.Objects;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// NestoAPI#729: el movimiento de líneas en la BD, por SQL. Hasta el 29/10/26 el motor cambiaba <c>linea.Número</c> en la
    /// entidad seguida: EF6 no lo admite («The property 'Número' is part of the object's key information and cannot be
    /// modified») y, como el fallo se quedaba en el contexto compartido, tumbaba después la facturación de rutas entera
    /// (Alfredo, 09:18: 7 pedidos sin albarán ni factura por el grupo de P.O. de Chanel).
    /// </summary>
    internal class PersistenciaMovimientoLineasSql : IPersistenciaMovimientoLineas
    {
        /// <summary>Órdenes por UPDATE (SQL Server admite 2100 parámetros por comando).</summary>
        internal const int TAMANO_LOTE = 500;

        internal const string SQL_MARCAR_AGRUPADA =
            "UPDATE CabPedidoVta SET Agrupada = 1 WHERE Empresa = @empresa AND Número = @destino;";

        private readonly NVEntities db;

        public PersistenciaMovimientoLineasSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public void Mover(string empresa, int destino, IReadOnlyCollection<int> ordenes, IEnumerable<CabPedidoVta> pedidosDelGrupo)
        {
            // Lo que la estrategia haya cambiado en memoria (el contacto del destino) se guarda antes de soltar nada: aquí el
            // contexto aún está sano (ninguna clave tocada).
            _ = db.SaveChanges();
            // Medida 1 de los prepagos (Carlos 01/12/26): de qué pedidos salen líneas, ANTES de soltarlos (después ya no hay grafo).
            List<int> origenes = PedidosOrigen(destino, ordenes, pedidosDelGrupo);
            Soltar(pedidosDelGrupo);

            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                foreach (List<int> lote in Lotes(ordenes))
                {
                    _ = db.Database.ExecuteSqlCommand(SqlMoverLineas(lote.Count), Parametros(empresa, destino, lote));
                }
                _ = db.Database.ExecuteSqlCommand(SQL_MARCAR_AGRUPADA, Parametros(empresa, destino, new List<int>()));
                // Medida 1 de los prepagos: el origen que se queda sin líneas vivas pasa sus prepagos sin facturar al destino, en la
                // MISMA transacción (si falla, no se mueve nada y el grupo da error como cualquier otro fallo del motor).
                string usuario = System.Threading.Thread.CurrentPrincipal?.Identity?.Name;
                foreach (int origen in origenes)
                {
                    _ = NestoAPI.Infraestructure.PedidosVenta.TrasladoPrepagos.SiQuedaSinLineas(db, empresa, origen, destino,
                        string.IsNullOrWhiteSpace(usuario) ? "Agrupación" : usuario, NestoAPI.Infraestructure.PedidosVenta.TrasladoPrepagos.MOTIVO_AGRUPAR);
                }
                // NestoAPI#538 (B3): el origen que se ha quedado sin NINGUNA línea se borra en esta misma transacción, si la regla de borrar lo
                // permite (con prepago, enlace cobrado o envío se queda: lo ve el vigilante). Fuera del contexto de sincronización (Mover es síncrono).
                _ = BorrarOrigenesVacios(new NestoAPI.Infraestructure.PedidosVenta.ServicioBorrarPedidoVenta(db, null), empresa, destino, origenes);
                transaccion.Commit();
            }
        }

        /// <summary>NestoAPI#538 (B3): borra los pedidos de origen que se han quedado vacíos (si se puede). Devuelve los borrados.</summary>
        internal static List<int> BorrarOrigenesVacios(NestoAPI.Infraestructure.PedidosVenta.ServicioBorrarPedidoVenta servicio, string empresa, int destino, IEnumerable<int> origenes)
        {
            var borrados = new List<int>();
            foreach (int origen in (origenes ?? Enumerable.Empty<int>()).Where(o => o != destino).Distinct())
            {
                bool borrado = System.Threading.Tasks.Task.Run(() => servicio.BorrarCabeceraVacia(empresa, origen, $"Agrupar en el pedido {destino}"))
                    .GetAwaiter().GetResult();
                if (borrado)
                {
                    borrados.Add(origen);
                }
            }
            return borrados;
        }

        /// <summary>
        /// Medida 1 de los prepagos (01/12/26): los pedidos del grupo (distintos del destino) de los que sale alguna de las
        /// <paramref name="ordenes"/>. Pura, para los tests.
        /// </summary>
        internal static List<int> PedidosOrigen(int destino, IReadOnlyCollection<int> ordenes, IEnumerable<CabPedidoVta> pedidosDelGrupo)
        {
            HashSet<int> movidas = new HashSet<int>(ordenes ?? new List<int>());
            return (pedidosDelGrupo ?? Enumerable.Empty<CabPedidoVta>())
                .Where(p => p != null && p.Número != destino
                    && (p.LinPedidoVtas ?? Enumerable.Empty<LinPedidoVta>()).Any(l => movidas.Contains(l.Nº_Orden)))
                .Select(p => p.Número)
                .Distinct()
                .OrderBy(n => n)
                .ToList();
        }

        /// <summary>
        /// Las mismas tres actualizaciones que prdAgruparAlbaranesVta: la línea cambia de pedido (solo si sigue en albarán, como la
        /// vista) y PedidosEspeciales y Ubicaciones, que apuntan a la línea por su Nº Orden, repuntan al destino.
        /// </summary>
        internal static string SqlMoverLineas(int numeroOrdenes)
        {
            if (numeroOrdenes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(numeroOrdenes));
            }
            string lista = string.Join(", ", Enumerable.Range(0, numeroOrdenes).Select(i => "@o" + i));
            return
                $"UPDATE LinPedidoVta SET Número = @destino WHERE Empresa = @empresa AND Estado = {Constantes.EstadosLineaVenta.ALBARAN} AND [Nº Orden] IN ({lista});\r\n" +
                $"UPDATE PedidosEspeciales SET NºPedidoVta = @destino WHERE Empresa = @empresa AND NºOrdenVta IN ({lista});\r\n" +
                $"UPDATE Ubicaciones SET PedidoVta = @destino WHERE Empresa = @empresa AND NºOrdenVta IN ({lista});";
        }

        internal static IEnumerable<List<int>> Lotes(IReadOnlyCollection<int> ordenes)
        {
            List<int> distintas = (ordenes ?? new List<int>()).Distinct().ToList();
            for (int i = 0; i < distintas.Count; i += TAMANO_LOTE)
            {
                yield return distintas.Skip(i).Take(TAMANO_LOTE).ToList();
            }
        }

        private static object[] Parametros(string empresa, int destino, List<int> lote)
        {
            var parametros = new List<object>
            {
                new SqlParameter("@empresa", empresa),
                new SqlParameter("@destino", destino)
            };
            parametros.AddRange(lote.Select((orden, i) => new SqlParameter("@o" + i, orden)));
            return parametros.ToArray();
        }

        /// <summary>
        /// Suelta del contexto los pedidos del grupo y sus líneas. Con ObjectContext.Detach (no con DbContext.Entry, que llama a
        /// DetectChanges). Primero las líneas y luego la cabecera, para que ninguna entidad seguida siga apuntando a una suelta:
        /// si quedara alguna, el siguiente DetectChanges la volvería a enganchar como nueva.
        /// </summary>
        private void Soltar(IEnumerable<CabPedidoVta> pedidos)
        {
            ObjectContext contexto = ((IObjectContextAdapter)db).ObjectContext;
            foreach (CabPedidoVta pedido in (pedidos ?? Enumerable.Empty<CabPedidoVta>()).Where(p => p != null).Distinct().ToList())
            {
                foreach (LinPedidoVta linea in (pedido.LinPedidoVtas ?? Enumerable.Empty<LinPedidoVta>()).ToList())
                {
                    Soltar(contexto, linea);
                }
                Soltar(contexto, pedido);
            }
        }

        private static void Soltar(ObjectContext contexto, object entidad)
        {
            if (contexto.ObjectStateManager.TryGetObjectStateEntry(entidad, out ObjectStateEntry entrada)
                && entrada.State != EntityState.Detached)
            {
                contexto.Detach(entidad);
            }
        }
    }
}
