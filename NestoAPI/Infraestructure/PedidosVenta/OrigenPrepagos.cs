using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Medida 3 de los prepagos (Carlos, Dirección, 01/12/26): de dónde viene un prepago (<c>Prepagos.Origen</c>, varchar(20) NULL, fuera
    /// del EDMX, <c>Scripts/Prepagos_Origen.sql</c>). NULL = puesto a mano. Los demás son AUTOMÁTICOS: lo que viene de ahí es lo que hay en
    /// el banco y el cuadre es exacto, así que no se cambian importe, fecha de cobro ni cuenta, ni se borran.
    /// </summary>
    public static class OrigenesPrepago
    {
        /// <summary>Cobro de la app o de la tienda de clientes (TNV) con tarjeta o con Aplázame (#436, #663): ServicioPagos.</summary>
        public const string APP = "APP";
        /// <summary>Cobro de un enlace de pago (TPV virtual) de un pedido sin facturar (#849): ServicioPagos.</summary>
        public const string ENLACE_TPV = "ENLACE_TPV";
        /// <summary>Pago a plazos con una financiera (#864): RepositorioPagoAPlazos.</summary>
        public const string PAGO_PLAZOS = "PAGO_PLAZOS";
        /// <summary>Pedido de un canal externo (Amazon, Miravia, la tienda online): lo manda Nesto (CanalesExternos) en el POST.</summary>
        public const string CANAL_EXTERNO = "CANAL_EXTERNO";

        public static readonly IReadOnlyCollection<string> TODOS = new[] { APP, ENLACE_TPV, PAGO_PLAZOS, CANAL_EXTERNO };

        /// <summary>El origen en mayúsculas si es uno de los conocidos; null si no (un valor desconocido se trata como «a mano»).</summary>
        public static string Normalizar(string origen)
        {
            string limpio = origen?.Trim().ToUpperInvariant();
            return string.IsNullOrEmpty(limpio) || !TODOS.Contains(limpio) ? null : limpio;
        }
    }

    /// <summary>Medida 3: LA REGLA (pura) de qué no se puede hacer con un prepago automático y con qué mensaje.</summary>
    public static class ReglaPrepagoAutomatico
    {
        public const string CODIGO_ERROR = "PREPAGO_AUTOMATICO";

        public static bool EsAutomatico(string origen) => OrigenesPrepago.Normalizar(origen) != null;

        /// <summary>El mensaje de usted para un prepago automático que se intenta tocar.</summary>
        public static string Mensaje(string origen)
        {
            switch (OrigenesPrepago.Normalizar(origen))
            {
                case OrigenesPrepago.CANAL_EXTERNO:
                    return "Este prepago viene de un canal externo (Amazon, la tienda online…) y no se puede modificar: es lo que hay en el banco. " +
                        "Si hay que devolver el dinero, haga la devolución en ese canal.";
                case OrigenesPrepago.PAGO_PLAZOS:
                    return "Este prepago viene de un pago a plazos con una financiera y no se puede modificar: es lo que hay en el banco. " +
                        "Si hay que devolver el dinero, cancele o ajuste el pago a plazos.";
                default:
                    return "Este prepago viene de un cobro con tarjeta y no se puede modificar: es lo que hay en el banco. " +
                        "Si hay que devolver el dinero, haga la devolución del cobro.";
            }
        }

        /// <summary>
        /// El motivo para rechazar que un guardado cambie un prepago (o null si se puede): solo cuenta si es automático y cambia el importe,
        /// la cuenta (sin espacios de relleno) o la fecha de cobro (solo si el guardado trae una y es otro día que la guardada; sin fecha no
        /// se toca la guardada, #860). El concepto no se compara: es la clave con la que se empareja.
        /// </summary>
        public static string MotivoNoSeModifica(string origen, decimal importeGuardado, decimal importeNuevo, string cuentaGuardada, string cuentaNueva,
            DateTime? fechaGuardada, DateTime? fechaNueva)
        {
            if (!EsAutomatico(origen))
            {
                return null;
            }
            bool cambiaImporte = importeGuardado != importeNuevo;
            bool cambiaCuenta = !string.Equals(cuentaGuardada?.Trim() ?? string.Empty, cuentaNueva?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            bool cambiaFecha = fechaNueva.HasValue && fechaNueva.Value.Date != fechaGuardada?.Date;
            return cambiaImporte || cambiaCuenta || cambiaFecha ? Mensaje(origen) : null;
        }

        /// <summary>El motivo para rechazar que se quite un prepago (o null si se puede quitar).</summary>
        public static string MotivoNoSeBorra(string origen) => EsAutomatico(origen) ? Mensaje(origen) : null;

        /// <summary>
        /// El PUT del pedido (<c>AplicarPrepagosAlModificar</c>) con los prepagos SIN FACTURAR guardados: si el guardado trae prepagos, cada
        /// uno se empareja por concepto con el guardado y, si es automático, no puede cambiar importe, cuenta ni fecha; si no trae ninguno y la
        /// versión está comprobada (#873: es entonces cuando se quitan los que no vienen), no puede haber ninguno automático. Motivo o null.
        /// </summary>
        public static string MotivoAlGuardarPedido(IEnumerable<PrepagoGuardado> guardadosSinFactura, IEnumerable<PrepagoDTO> delGuardado,
            bool versionComprobada)
        {
            List<PrepagoGuardado> guardados = (guardadosSinFactura ?? Enumerable.Empty<PrepagoGuardado>()).Where(g => g != null).ToList();
            if (!guardados.Any(g => EsAutomatico(g.Origen)))
            {
                return null;
            }
            List<PrepagoDTO> nuevos = (delGuardado ?? Enumerable.Empty<PrepagoDTO>())
                .Where(p => p != null && p.Factura == null).ToList();
            if (nuevos.Any())
            {
                foreach (PrepagoDTO nuevo in nuevos)
                {
                    PrepagoGuardado guardado = guardados.FirstOrDefault(g => g.ConceptoAdicional == nuevo.ConceptoAdicional);
                    string motivo = guardado == null ? null : MotivoNoSeModifica(guardado.Origen, guardado.Importe, nuevo.Importe,
                        guardado.CuentaContable, nuevo.CuentaContable, guardado.FechaCobro, ReglasFechaCobroPrepago.Normalizar(nuevo.FechaCobro));
                    if (motivo != null)
                    {
                        return motivo;
                    }
                }
                return null;
            }
            if (!versionComprobada)
            {
                return null; // sin versión no se quita nada (#873): se conservan con aviso
            }
            PrepagoGuardado automatico = guardados.First(g => EsAutomatico(g.Origen));
            return MotivoNoSeBorra(automatico.Origen);
        }
    }

    /// <summary>Medida 3: un prepago guardado sin facturar, con su fecha de cobro (#860) y su origen (columnas fuera del EDMX).</summary>
    public class PrepagoGuardado
    {
        public int Id { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string ConceptoAdicional { get; set; }
        public DateTime? FechaCobro { get; set; }
        public string Origen { get; set; }
        /// <summary>Solo para los facturados (<see cref="ReglasFechaCobroPrepago.MotivoFacturado"/>); null en los sin facturar.</summary>
        public string Factura { get; set; }
    }

    /// <summary>Medida 3: los orígenes que hay que escribir tras el SaveChanges (las filas nuevas aún no tienen Id).</summary>
    public class OrigenesPrepagosAGuardar
    {
        private readonly List<KeyValuePair<Prepago, string>> pendientes = new List<KeyValuePair<Prepago, string>>();

        public void Apuntar(Prepago prepago, string origen)
        {
            string normalizado = OrigenesPrepago.Normalizar(origen);
            if (prepago != null && normalizado != null)
            {
                pendientes.Add(new KeyValuePair<Prepago, string>(prepago, normalizado));
            }
        }

        public bool HayAlgo => pendientes.Count > 0;

        public Dictionary<int, string> PorId()
        {
            var resultado = new Dictionary<int, string>();
            foreach (KeyValuePair<Prepago, string> par in pendientes.Where(p => p.Key.Id > 0))
            {
                resultado[par.Key.Id] = par.Value;
            }
            return resultado;
        }
    }

    /// <summary>Medida 3: la columna Prepagos.Origen, fuera del EDMX.</summary>
    public interface IRepositorioOrigenPrepagos
    {
        bool ColumnaDisponible();
        /// <summary>Los orígenes (no nulos) de los prepagos del pedido, por Id. Vacío sin columna.</summary>
        Dictionary<int, string> Leer(string empresa, int pedido);
        /// <summary>Pone el origen a los que aún no lo tienen (nunca cambia uno puesto). No hace nada sin columna.</summary>
        void Marcar(IDictionary<int, string> origenesPorId);
    }

    /// <summary>
    /// Medida 3: como <see cref="RepositorioFechaCobroPrepagos"/>: la columna NO está en el EDMX (si estuviera y el script no se hubiera
    /// lanzado, tumbaría todas las lecturas de Prepagos); SQL parametrizado con el contexto de quien llama y antes se mira si existe.
    /// </summary>
    public class RepositorioOrigenPrepagos : IRepositorioOrigenPrepagos
    {
        internal const string TABLA = "Prepagos";
        internal const string COLUMNA = "Origen";

        internal const string SQL_LEER =
            "SELECT Id, Origen FROM dbo.Prepagos WHERE Empresa = @empresa AND Pedido = @pedido AND Origen IS NOT NULL";

        /// <summary>Solo si aún no tiene: un origen puesto no se cambia nunca (tampoco lo deja el disparador opcional).</summary>
        internal const string SQL_MARCAR =
            "UPDATE dbo.Prepagos SET Origen = @origen WHERE Id = @id AND Origen IS NULL";

        private readonly NVEntities db;

        public RepositorioOrigenPrepagos(NVEntities db)
        {
            this.db = db;
        }

        public bool ColumnaDisponible() => ColumnasOpcionales.Existen(db, TABLA, COLUMNA);

        public Dictionary<int, string> Leer(string empresa, int pedido)
        {
            if (!ColumnaDisponible())
            {
                return new Dictionary<int, string>();
            }
            return db.Database.SqlQuery<FilaOrigen>(SQL_LEER,
                    new SqlParameter("@empresa", empresa ?? string.Empty),
                    new SqlParameter("@pedido", pedido))
                .ToList()
                .Where(f => !string.IsNullOrWhiteSpace(f.Origen))
                .ToDictionary(f => f.Id, f => f.Origen.Trim());
        }

        public void Marcar(IDictionary<int, string> origenesPorId)
        {
            if (origenesPorId == null || origenesPorId.Count == 0 || !ColumnaDisponible())
            {
                return;
            }
            foreach (KeyValuePair<int, string> par in origenesPorId)
            {
                string origen = OrigenesPrepago.Normalizar(par.Value);
                if (origen == null || par.Key <= 0)
                {
                    continue;
                }
                _ = db.Database.ExecuteSqlCommand(SQL_MARCAR, new SqlParameter("@origen", origen), new SqlParameter("@id", par.Key));
            }
        }

        /// <summary>Marca un prepago y nunca lanza (el dinero ya está apuntado: lo que sigue no puede hacer que se reintente).</summary>
        public static void MarcarSinLanzar(NVEntities db, int id, string origen)
        {
            try
            {
                new RepositorioOrigenPrepagos(db).Marcar(new Dictionary<int, string> { { id, origen } });
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Origen del prepago] Prepago {id} apuntado, pero sin su origen {origen}: {ex.Message}", ex));
            }
        }

        public class FilaOrigen
        {
            public int Id { get; set; }
            public string Origen { get; set; }
        }
    }

    /// <summary>
    /// Medida 3: el permiso que la API pone en SU conexión para que el disparador opcional <c>trgPrepagosProteger</c>
    /// (<c>Scripts/Prepagos_Disparador_Proteger.sql</c>) deje pasar lo que el propio camino automático hace con su prepago (cancelar o
    /// ajustar un pago a plazos). SESSION_CONTEXT (SQL Server 2016+): la conexión se abre a mano para que el permiso y la escritura vayan
    /// en la MISMA sesión, y se quita al terminar (el pool la reinicia de todas formas). Sin el disparador, no cambia nada.
    /// </summary>
    public static class PermisoPrepagosAutomaticos
    {
        public const string CLAVE = "NestoAPI.PrepagoAutomatico";
        internal const string SQL_PERMITIR = "EXEC sys.sp_set_session_context @key = N'" + CLAVE + "', @value = 1;";
        internal const string SQL_QUITAR = "EXEC sys.sp_set_session_context @key = N'" + CLAVE + "', @value = NULL;";

        public static async Task<T> ConPermisoAsync<T>(NVEntities db, Func<Task<T>> accion)
        {
            System.Data.Common.DbConnection conexion = db.Database.Connection;
            bool abiertaAqui = conexion.State != System.Data.ConnectionState.Open;
            if (abiertaAqui)
            {
                await conexion.OpenAsync().ConfigureAwait(false);
            }
            try
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_PERMITIR).ConfigureAwait(false);
                try
                {
                    return await accion().ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync(SQL_QUITAR).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Origen del prepago] No se ha podido quitar el permiso de la sesión: {ex.Message}", ex));
                    }
                }
            }
            finally
            {
                if (abiertaAqui)
                {
                    conexion.Close();
                }
            }
        }
    }
}
