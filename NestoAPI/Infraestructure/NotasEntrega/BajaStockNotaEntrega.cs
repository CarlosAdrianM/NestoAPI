using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Infraestructure.Inventarios;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>
    /// Incidencia 1629 (10/12/26): la transacción de la nota. Si el llamante ya tiene una abierta en el mismo contexto (la recogida del
    /// vendedor, #855), es la suya: ni se confirma ni se deshace aquí.
    /// </summary>
    public interface IAmbitoTransaccionNota : IDisposable
    {
        /// <summary>True si la ha abierto la nota (y la confirma o la deshace ella); false si es la del llamante.</summary>
        bool EsPropia { get; }
        void Confirmar();
        void Deshacer();
    }

    /// <summary>Incidencia 1629: lo que la baja de stock de una nota necesita de la base de datos (se sustituye en los tests).</summary>
    public interface IBdNotaEntrega
    {
        IAmbitoTransaccionNota Abrir(NVEntities db);
        /// <summary>El de <see cref="ILectorStockAlmacen"/>: null si el almacén admite negativos; bloqueado hasta el final.</summary>
        Task<int?> LeerStockSiNoAdmiteNegativo(NVEntities db, string empresa, string almacen, string producto);
        /// <summary>
        /// Tras deshacer la transacción: EF olvida lo que tenía pendiente (sin esto, el siguiente SaveChanges del mismo contexto lo
        /// guardaría). Lo mismo que <c>GestorFacturacionRutas.LimpiarContextoDespuesDeError</c>: la nota, sus líneas y todo lo pendiente.
        /// Nunca lanza.
        /// </summary>
        void OlvidarCambiosSinGuardar(NVEntities db, CabPedidoVta pedido);
    }

    public class BdNotaEntregaSql : IBdNotaEntrega
    {
        private readonly ILectorStockAlmacen lectorStock;

        public BdNotaEntregaSql(ILectorStockAlmacen lectorStock = null)
        {
            this.lectorStock = lectorStock ?? new LectorStockAlmacenSql();
        }

        public IAmbitoTransaccionNota Abrir(NVEntities db)
        {
            return db.Database.CurrentTransaction != null
                ? (IAmbitoTransaccionNota)new AmbitoDelLlamante()
                : new AmbitoPropio(db.Database.BeginTransaction());
        }

        public Task<int?> LeerStockSiNoAdmiteNegativo(NVEntities db, string empresa, string almacen, string producto)
            => lectorStock.LeerStockSiNoAdmiteNegativo(db, empresa, almacen, producto);

        public void OlvidarCambiosSinGuardar(NVEntities db, CabPedidoVta pedido)
        {
            try
            {
                // La nota y sus líneas pueden estar «sin cambios» en EF (el SaveChanges fue bien) pero ya no son lo que hay en la BD
                foreach (object entidad in (pedido?.LinPedidoVtas ?? new List<LinPedidoVta>()).Cast<object>().Concat(new object[] { pedido }).Where(e => e != null).ToList())
                {
                    System.Data.Entity.Infrastructure.DbEntityEntry entrada = db.Entry(entidad);
                    if (entrada.State != EntityState.Detached)
                    {
                        entrada.State = EntityState.Detached;
                    }
                }
                foreach (System.Data.Entity.Infrastructure.DbEntityEntry entrada in db.ChangeTracker.Entries()
                    .Where(e => e.State != EntityState.Unchanged && e.State != EntityState.Detached).ToList())
                {
                    entrada.State = EntityState.Detached;
                }
            }
            catch (Exception ex)
            {
                // La limpieza no debe tapar el error de la nota
                System.Diagnostics.Debug.WriteLine($"[Incidencia 1629] No se ha podido limpiar el contexto: {ex.Message}");
            }
        }

        private sealed class AmbitoPropio : IAmbitoTransaccionNota
        {
            private readonly DbContextTransaction transaccion;
            public AmbitoPropio(DbContextTransaction transaccion) { this.transaccion = transaccion; }
            public bool EsPropia => true;
            public void Confirmar() => transaccion.Commit();
            // Si prdExtrProducto ya hizo su ROLLBACK, la transacción está muerta: RollbackSeguro no tapa el error original
            public void Deshacer() => transaccion.RollbackSeguro();
            public void Dispose() => transaccion.Dispose();
        }

        private sealed class AmbitoDelLlamante : IAmbitoTransaccionNota
        {
            public bool EsPropia => false;
            public void Confirmar() { }
            public void Deshacer() { }
            public void Dispose() { }
        }
    }

    /// <summary>Una salida de stock de una nota (lo ya facturado que se entrega), sumada por almacén y producto.</summary>
    public class SalidaStockNota
    {
        public string Almacen { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        /// <summary>Unidades que salen (positivas).</summary>
        public int Unidades { get; set; }
        /// <summary>El stock leído antes (null = el almacén admite negativos o no se ha mirado).</summary>
        public int? Stock { get; set; }
    }

    /// <summary>
    /// Incidencia 1629 (10/12/26): la nota de entrega NE de una tienda (ALC, tres líneas ya facturadas, sin picking) se quedó a medias
    /// con «Entregar ahora»: las líneas en −2 y sus PreExtrProducto `_EntregFac` guardados, y prdExtrProducto falló después (la tienda
    /// tenía 0 de los tres productos: la reposición estaba entrando en ese mismo minuto). Las reglas puras: qué sale, si llega el stock
    /// y qué se le dice al usuario.
    /// </summary>
    public static class ReglaBajaStockNota
    {
        /// <summary>
        /// Lo que sale de cada almacén y producto con las líneas YA facturadas (las que dan de baja stock). Solo salidas: una línea en
        /// negativo (devolución) entra y no hace falta comprobarla.
        /// </summary>
        public static List<SalidaStockNota> Salidas(IEnumerable<LinPedidoVta> lineas)
        {
            return (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l != null && l.YaFacturado && !string.IsNullOrWhiteSpace(l.Producto) && !string.IsNullOrWhiteSpace(l.Almacén))
                .GroupBy(l => new { Almacen = l.Almacén.Trim().ToUpperInvariant(), Producto = l.Producto.Trim() })
                .Select(g => new SalidaStockNota
                {
                    Almacen = g.Key.Almacen,
                    Producto = g.Key.Producto,
                    Descripcion = g.Select(l => l.Texto?.Trim()).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
                    Unidades = g.Sum(l => (int)l.Cantidad.GetValueOrDefault())
                })
                .Where(s => s.Unidades > 0)
                .ToList();
        }

        /// <summary>
        /// La comprobación previa solo en la empresa por defecto: su stock en ExtractoProducto nunca es menor que el físico (la empresa
        /// 3 vende del mismo almacén con apuntes negativos), así que nunca para algo que prdExtrProducto dejaría pasar. En otra empresa
        /// decide el procedimiento (y si falla, se deshace todo igual).
        /// </summary>
        public static bool SeComprueba(string empresa)
            => string.Equals(empresa?.Trim(), Constantes.Empresas.EMPRESA_POR_DEFECTO, StringComparison.Ordinal);

        /// <summary>Las salidas a las que no les llega el stock leído (las de stock null no se comprueban).</summary>
        public static List<SalidaStockNota> SinStock(IEnumerable<SalidaStockNota> salidas)
            => (salidas ?? Enumerable.Empty<SalidaStockNota>()).Where(s => s.Stock.HasValue && s.Stock.Value < s.Unidades).ToList();

        /// <summary>«No se puede dar por entregada la nota N: en Alcobendas no hay stock de Champú (12345). Reciba antes …».</summary>
        public static string MensajeSinStock(int nota, IReadOnlyCollection<SalidaStockNota> sinStock)
        {
            string detalle = string.Join("; ", (sinStock ?? new List<SalidaStockNota>()).Select(DetalleSinStock));
            return $"No se puede dar por entregada la nota {nota}: {detalle}. Reciba antes la reposición (o el producto) en el almacén y " +
                "vuelva a intentarlo. No se ha cambiado nada.";
        }

        /// <summary>
        /// prdExtrProducto ha fallado (todo se ha deshecho). Si es el stock negativo, lo mismo que la comprobación previa con los
        /// productos de la nota; si no, el error del procedimiento.
        /// </summary>
        public static string MensajeFalloBaja(int nota, Exception error, IReadOnlyCollection<SalidaStockNota> salidas)
        {
            if (ServicioExtractoProducto.EsErrorStockNegativo(error))
            {
                string productos = string.Join(", ", (salidas ?? new List<SalidaStockNota>())
                    .Select(s => $"{Producto(s)} en {ReglasFechasInventario.NombreAlmacen(s.Almacen)} ({Unidades(s.Unidades)})"));
                return $"No se puede dar por entregada la nota {nota}: no hay stock suficiente para dar de baja " +
                    (string.IsNullOrEmpty(productos) ? "lo que lleva" : productos) +
                    ". Reciba antes la reposición (o el producto) en el almacén y vuelva a intentarlo. No se ha cambiado nada.";
            }
            string motivo = error?.Message?.Trim().TrimEnd('.');
            return $"No se ha podido dar de baja el stock de la nota {nota}" + (string.IsNullOrEmpty(motivo) ? "" : $": {motivo}") +
                ". No se ha cambiado nada: puede volver a intentarlo.";
        }

        private static string DetalleSinStock(SalidaStockNota s)
        {
            string almacen = ReglasFechasInventario.NombreAlmacen(s.Almacen);
            return s.Stock.GetValueOrDefault() > 0
                ? $"en {almacen} solo hay {Unidades(s.Stock.Value)} de {Producto(s)} y hacen falta {Unidades(s.Unidades)}"
                : $"en {almacen} no hay stock de {Producto(s)} (hacen falta {Unidades(s.Unidades)})";
        }

        private static string Producto(SalidaStockNota s)
            => string.IsNullOrWhiteSpace(s.Descripcion) ? s.Producto : $"{s.Descripcion} ({s.Producto})";

        private static string Unidades(int n) => n == 1 ? "1 unidad" : $"{n.ToString(CultureInfo.InvariantCulture)} unidades";

        /// <summary>Lee el stock de cada salida (dentro de la transacción: queda bloqueado hasta el apunte).</summary>
        public static async Task<List<SalidaStockNota>> LeerStock(IBdNotaEntrega bd, NVEntities db, string empresa, List<SalidaStockNota> salidas)
        {
            foreach (SalidaStockNota salida in salidas)
            {
                salida.Stock = await bd.LeerStockSiNoAdmiteNegativo(db, empresa, salida.Almacen, salida.Producto).ConfigureAwait(false);
            }
            return salidas;
        }
    }
}
