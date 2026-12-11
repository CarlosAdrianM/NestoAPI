using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Infrastructure.Interception;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure
{
    // Incidencia 1629, capa 2 de la red de seguridad contra datos a medias (Carlos 10/12/26): EL núcleo «todo o nada». Una operación que
    // escribe en varios pasos (SaveChanges, procedimientos, otro SaveChanges…) se hace entera o no se hace: nada de datos a medias.
    // Hoy NO lo usa ningún camino existente (la migración, por pasos y con su prioridad, en docs/claude/plataforma-avisos.md); el test de
    // trinquete (ArquitecturaTransaccionesTests) impide que aparezcan caminos nuevos con su propia transacción o que devuelvan el mensaje de la excepción tal cual.

    /// <summary>La postcondición de una operación «todo o nada» no se cumple: se ha deshecho todo.</summary>
    public class PostcondicionIncumplidaException : InvalidOperationException
    {
        public string Operacion { get; }
        public string Motivo { get; }

        public PostcondicionIncumplidaException(string operacion, string motivo)
            : base($"{operacion}: {motivo} No se ha guardado nada.")
        {
            Operacion = operacion;
            Motivo = motivo;
        }
    }

    /// <summary>
    /// La transacción ya no estaba viva al ir a confirmar: un procedimiento hizo ROLLBACK por dentro sin lanzar (@@TRANCOUNT = 0) o la
    /// conexión murió. El servidor ya ha deshecho lo de la transacción; lo que el procedimiento hiciera DESPUÉS de su ROLLBACK se habría
    /// confirmado solo (fuera de toda transacción): por eso se dice claro y no se da por bueno.
    /// </summary>
    public class TransaccionPerdidaException : InvalidOperationException
    {
        public string Operacion { get; }

        public TransaccionPerdidaException(string operacion, string detalle, Exception interna = null)
            : base($"{operacion}: la transacción se ha perdido antes de confirmar ({detalle}). Un procedimiento la ha deshecho por dentro: " +
                  "no se ha confirmado nada desde la API; revise si el procedimiento dejó algo hecho después de su ROLLBACK.", interna)
        {
            Operacion = operacion;
        }
    }

    /// <summary>Lo que recibe el cuerpo de una operación «todo o nada».</summary>
    public interface IUnidadDeTrabajo
    {
        string Operacion { get; }
        /// <summary>True si esta unidad abrió la transacción (y la confirmará); false si se ha unido a una de fuera.</summary>
        bool EsPropia { get; }
        /// <summary>Un efecto que solo debe ocurrir si TODO se confirma (SignalR, encolar en Hangfire, correos). Nunca dentro de la transacción.</summary>
        void AlConfirmar(Action efecto);
        void AlConfirmar(Func<Task> efecto);
    }

    /// <summary>
    /// EL núcleo «todo o nada» sobre un DbContext de EF6 (NVEntities o cualquiera).
    /// <list type="number">
    /// <item>Si el contexto YA tiene transacción (<c>db.Database.CurrentTransaction</c>) o hay una ambiente (TransactionScope), se UNE a ella
    ///   y no confirma: confirma quien la abrió. Compatible con los patrones que ya hay (AmbitoTransaccionDb, IBdNotaEntrega/AmbitoDelLlamante,
    ///   los ternarios <c>CurrentTransaction == null</c>): si lo llama un camino con su transacción, se une.</item>
    /// <item>Si no, abre una, ejecuta el cuerpo, evalúa la postcondición DENTRO (si devuelve un motivo, deshace y lanza
    ///   <see cref="PostcondicionIncumplidaException"/>), comprueba que la transacción sigue viva (@@TRANCOUNT &gt; 0; si no,
    ///   <see cref="TransaccionPerdidaException"/>) y confirma.</item>
    /// <item>Ante cualquier excepción (siendo propia): <see cref="TransaccionesSeguras.RollbackSeguro"/>, descarta del contexto lo pendiente
    ///   (Added/Modified/Deleted pasan a Detached: un SaveChanges posterior no lo graba), ELMAH «[Todo o nada] {operación} deshecho: …» y
    ///   RELANZA la excepción original.</item>
    /// <item>Los efectos de <see cref="IUnidadDeTrabajo.AlConfirmar(Func{Task})"/> se ejecutan DESPUÉS de confirmar, en orden, cada uno en su
    ///   try/catch (su fallo va a ELMAH y no deshace nada). Si la unidad se unió: a otra «todo o nada» del mismo contexto → cuando confirme
    ///   esa; a una transacción de EF de fuera → cuando EF avise de su Committed (interceptor); a una ambiente → en su TransactionCompleted
    ///   con estado Committed. Si la de fuera se deshace, los efectos se descartan.</item>
    /// </list>
    /// </summary>
    public static class UnidadDeTrabajo
    {
        public const string PREFIJO = "[Todo o nada]";

        /// <summary>Para los tests: dónde se registra (null = ELMAH).</summary>
        internal static Action<Exception> Registrador { get; set; }

        private static readonly ConditionalWeakTable<DbContext, Unidad> activas = new ConditionalWeakTable<DbContext, Unidad>();

        public static Task TodoONadaAsync(DbContext db, string operacion, Func<IUnidadDeTrabajo, Task> cuerpo, Func<Task<string>> postcondicion = null)
        {
            if (cuerpo == null)
            {
                throw new ArgumentNullException(nameof(cuerpo));
            }
            return TodoONadaAsync<bool>(db, operacion, async u => { await cuerpo(u).ConfigureAwait(false); return true; }, postcondicion);
        }

        public static async Task<T> TodoONadaAsync<T>(DbContext db, string operacion, Func<IUnidadDeTrabajo, Task<T>> cuerpo, Func<Task<string>> postcondicion = null)
        {
            Validar(db, operacion, cuerpo);
            Unidad unidad = Abrir(db, operacion);
            T resultado;
            try
            {
                resultado = await cuerpo(unidad).ConfigureAwait(false);
                if (postcondicion != null)
                {
                    string motivo = await postcondicion().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(motivo))
                    {
                        throw new PostcondicionIncumplidaException(unidad.Operacion, motivo.Trim());
                    }
                }
                if (unidad.EsPropia)
                {
                    unidad.ComprobarViva();
                    unidad.Transaccion.Commit();
                    unidad.Confirmada = true;
                }
                else
                {
                    unidad.EntregarEfectosAFuera();
                }
            }
            catch (Exception ex)
            {
                unidad.Fallar(ex);
                throw;
            }
            finally
            {
                unidad.Cerrar();
            }
            if (unidad.Confirmada)
            {
                await unidad.EjecutarEfectosAsync().ConfigureAwait(false);
            }
            return resultado;
        }

        public static void TodoONada(DbContext db, string operacion, Action<IUnidadDeTrabajo> cuerpo, Func<string> postcondicion = null)
        {
            if (cuerpo == null)
            {
                throw new ArgumentNullException(nameof(cuerpo));
            }
            _ = TodoONada<bool>(db, operacion, u => { cuerpo(u); return true; }, postcondicion);
        }

        public static T TodoONada<T>(DbContext db, string operacion, Func<IUnidadDeTrabajo, T> cuerpo, Func<string> postcondicion = null)
        {
            Validar(db, operacion, cuerpo);
            Unidad unidad = Abrir(db, operacion);
            T resultado;
            try
            {
                resultado = cuerpo(unidad);
                if (postcondicion != null)
                {
                    string motivo = postcondicion();
                    if (!string.IsNullOrWhiteSpace(motivo))
                    {
                        throw new PostcondicionIncumplidaException(unidad.Operacion, motivo.Trim());
                    }
                }
                if (unidad.EsPropia)
                {
                    unidad.ComprobarViva();
                    unidad.Transaccion.Commit();
                    unidad.Confirmada = true;
                }
                else
                {
                    unidad.EntregarEfectosAFuera();
                }
            }
            catch (Exception ex)
            {
                unidad.Fallar(ex);
                throw;
            }
            finally
            {
                unidad.Cerrar();
            }
            if (unidad.Confirmada)
            {
                unidad.EjecutarEfectos();
            }
            return resultado;
        }

        private static void Validar(DbContext db, string operacion, object cuerpo)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }
            if (string.IsNullOrWhiteSpace(operacion))
            {
                throw new ArgumentException("La operación necesita un nombre (sale en ELMAH).", nameof(operacion));
            }
            if (cuerpo == null)
            {
                throw new ArgumentNullException(nameof(cuerpo));
            }
        }

        private static Unidad Abrir(DbContext db, string operacion)
        {
            DbContextTransaction deFuera = db.Database.CurrentTransaction;
            if (deFuera != null)
            {
                Unidad exterior = activas.TryGetValue(db, out Unidad u) && u.Transaccion == deFuera ? u : null;
                return new Unidad(db, operacion.Trim(), null, exterior, deFuera, null);
            }
            Transaction ambiente = Transaction.Current;
            if (ambiente != null)
            {
                return new Unidad(db, operacion.Trim(), null, null, null, ambiente);
            }
            DbContextTransaction propia = db.Database.BeginTransaction();
            var unidad = new Unidad(db, operacion.Trim(), propia, null, null, null);
            activas.Remove(db);
            activas.Add(db, unidad);
            return unidad;
        }

        /// <summary>
        /// Un efecto (encolar en Hangfire, un aviso…) que solo debe ocurrir si se confirma la transacción en la que está el contexto, sin
        /// que quien escribe tenga la unidad a mano (p. ej. ServicioExtractoProducto.ContabilizarDiario, que lo llaman caminos con su propia
        /// transacción y caminos por el núcleo). Mismo criterio que <see cref="IUnidadDeTrabajo.AlConfirmar(Action)"/>:
        /// <list type="bullet">
        /// <item>Transacción abierta por una «todo o nada» de este contexto → con sus efectos, tras su Commit.</item>
        /// <item>Otra transacción de EF (BeginTransaction del llamante) → cuando EF avise de su Committed; si se deshace o se libera sin
        ///   confirmar, se descarta.</item>
        /// <item>Transacción ambiente (TransactionScope) → en su TransactionCompleted con estado Committed.</item>
        /// <item>Sin transacción → al momento, como siempre.</item>
        /// </list>
        /// Los efectos diferidos van cada uno en su try/catch (su fallo a ELMAH). Sin transacción, el efecto se ejecuta tal cual.
        /// </summary>
        public static void TrasConfirmar(DbContext db, string operacion, Action efecto)
        {
            if (efecto == null)
            {
                throw new ArgumentNullException(nameof(efecto));
            }
            operacion = string.IsNullOrWhiteSpace(operacion) ? "Efecto tras confirmar" : operacion.Trim();
            DbContextTransaction deFuera = db?.Database.CurrentTransaction;
            if (deFuera != null)
            {
                if (activas.TryGetValue(db, out Unidad unidad) && unidad.Transaccion == deFuera)
                {
                    unidad.AlConfirmar(efecto);
                    return;
                }
                EfectosTrasConfirmar.Registrar(deFuera.UnderlyingTransaction, operacion,
                    new List<Func<Task>> { () => { efecto(); return Task.CompletedTask; } });
                return;
            }
            Transaction ambiente = Transaction.Current;
            if (ambiente != null)
            {
                var pendientes = new List<Func<Task>> { () => { efecto(); return Task.CompletedTask; } };
                ambiente.TransactionCompleted += (s, e) =>
                {
                    if (e.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
                    {
                        EfectosTrasConfirmar.EjecutarBloqueando(operacion, pendientes);
                    }
                };
                return;
            }
            efecto();
        }

        internal static void Registrar(Exception ex)
        {
            try
            {
                if (Registrador != null)
                {
                    Registrador(ex);
                }
                else
                {
                    ElmahHelper.Log(ex);
                }
            }
            catch
            {
                // registrar nunca rompe la operación
            }
        }

        /// <summary>Lo que hay pendiente en el contexto (Added/Modified/Deleted) pasa a Detached: un SaveChanges posterior no lo graba.</summary>
        internal static int DescartarPendiente(DbContext db)
        {
            int descartadas = 0;
            try
            {
                foreach (DbEntityEntry entrada in db.ChangeTracker.Entries()
                    .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified || e.State == EntityState.Deleted).ToList())
                {
                    entrada.State = EntityState.Detached;
                    descartadas++;
                }
            }
            catch
            {
                // si el contexto ya no se puede tocar, no hay nada que un SaveChanges posterior pueda grabar con él
            }
            return descartadas;
        }

        private sealed class Unidad : IUnidadDeTrabajo
        {
            private readonly DbContext db;
            private readonly Unidad exterior;
            private readonly DbContextTransaction deFuera;
            private readonly Transaction ambiente;
            private readonly List<Func<Task>> efectos = new List<Func<Task>>();

            public Unidad(DbContext db, string operacion, DbContextTransaction propia, Unidad exterior, DbContextTransaction deFuera, Transaction ambiente)
            {
                this.db = db;
                Operacion = operacion;
                Transaccion = propia;
                this.exterior = exterior;
                this.deFuera = deFuera;
                this.ambiente = ambiente;
            }

            public string Operacion { get; }
            public DbContextTransaction Transaccion { get; }
            public bool EsPropia => Transaccion != null;
            public bool Confirmada { get; set; }

            public void AlConfirmar(Action efecto)
            {
                if (efecto == null)
                {
                    throw new ArgumentNullException(nameof(efecto));
                }
                efectos.Add(() => { efecto(); return Task.CompletedTask; });
            }

            public void AlConfirmar(Func<Task> efecto)
            {
                efectos.Add(efecto ?? throw new ArgumentNullException(nameof(efecto)));
            }

            /// <summary>Antes del Commit: la transacción sigue viva en el servidor.</summary>
            public void ComprobarViva()
            {
                if (Transaccion.UnderlyingTransaction?.Connection == null)
                {
                    throw new TransaccionPerdidaException(Operacion, "la conexión de la transacción ya no existe");
                }
                int nivel;
                try
                {
                    nivel = db.Database.SqlQuery<int>("SELECT @@TRANCOUNT").FirstOrDefault();
                }
                catch (Exception ex)
                {
                    throw new TransaccionPerdidaException(Operacion, "no se ha podido comprobar: " + ex.Message, ex);
                }
                if (nivel <= 0)
                {
                    throw new TransaccionPerdidaException(Operacion, "@@TRANCOUNT = 0");
                }
            }

            public void Fallar(Exception ex)
            {
                efectos.Clear();
                if (!EsPropia)
                {
                    // Deshace quien abrió la transacción. Si es otra «todo o nada», ella lo registra al fallar; si no, se registra aquí.
                    if (exterior == null)
                    {
                        Registrar(new Exception($"{PREFIJO} {Operacion} ha fallado dentro de una transacción de fuera (la deshace quien la abrió): {ex.Message}", ex));
                    }
                    return;
                }
                Transaccion.RollbackSeguro();
                int descartadas = DescartarPendiente(db);
                Registrar(new Exception($"{PREFIJO} {Operacion} deshecho: {ex.Message}" +
                    (descartadas > 0 ? $" ({descartadas} cambios pendientes descartados del contexto)" : string.Empty), ex));
            }

            public void Cerrar()
            {
                if (!EsPropia)
                {
                    return;
                }
                try
                {
                    Transaccion.Dispose();
                }
                catch
                {
                    // ya confirmada o deshecha
                }
                if (activas.TryGetValue(db, out Unidad u) && ReferenceEquals(u, this))
                {
                    activas.Remove(db);
                }
            }

            /// <summary>Unida a una de fuera y sin errores: sus efectos esperan a que confirme la de fuera.</summary>
            public void EntregarEfectosAFuera()
            {
                if (!efectos.Any())
                {
                    return;
                }
                List<Func<Task>> pendientes = efectos.ToList();
                efectos.Clear();
                if (exterior != null)
                {
                    exterior.efectos.AddRange(pendientes);
                }
                else if (deFuera != null)
                {
                    EfectosTrasConfirmar.Registrar(deFuera.UnderlyingTransaction, Operacion, pendientes);
                }
                else if (ambiente != null)
                {
                    string operacion = Operacion;
                    ambiente.TransactionCompleted += (s, e) =>
                    {
                        if (e.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
                        {
                            EfectosTrasConfirmar.EjecutarBloqueando(operacion, pendientes);
                        }
                    };
                }
            }

            public async Task EjecutarEfectosAsync()
            {
                foreach (Func<Task> efecto in efectos.ToList())
                {
                    try
                    {
                        await efecto().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Registrar(new Exception($"{PREFIJO} {Operacion}: confirmado, pero ha fallado un efecto posterior: {ex.Message}", ex));
                    }
                }
                efectos.Clear();
            }

            public void EjecutarEfectos() => EfectosTrasConfirmar.EjecutarBloqueando(Operacion, efectos.ToList());
        }
    }

    /// <summary>
    /// Los efectos de una «todo o nada» que se unió a una transacción de EF de FUERA: se ejecutan cuando EF avisa de su Committed (sin error)
    /// y se descartan si se deshace o se libera sin confirmar. El interceptor se registra la primera vez que hace falta (no cambia nada de
    /// las transacciones que no tienen efectos apuntados).
    /// </summary>
    internal sealed class EfectosTrasConfirmar : IDbTransactionInterceptor
    {
        private sealed class Apuntados
        {
            public string Operacion;
            public List<Func<Task>> Efectos;
        }

        private static readonly ConditionalWeakTable<DbTransaction, List<Apuntados>> pendientes = new ConditionalWeakTable<DbTransaction, List<Apuntados>>();
        private static readonly object bloqueo = new object();
        private static bool registrado;

        internal static void Registrar(DbTransaction transaccion, string operacion, List<Func<Task>> efectos)
        {
            if (transaccion == null)
            {
                UnidadDeTrabajo.Registrar(new Exception($"{UnidadDeTrabajo.PREFIJO} {operacion}: la transacción de fuera no está disponible; sus efectos posteriores se descartan."));
                return;
            }
            lock (bloqueo)
            {
                if (!registrado)
                {
                    DbInterception.Add(new EfectosTrasConfirmar());
                    registrado = true;
                }
                pendientes.GetOrCreateValue(transaccion).Add(new Apuntados { Operacion = operacion, Efectos = efectos });
            }
        }

        private static List<Apuntados> Sacar(DbTransaction transaccion)
        {
            lock (bloqueo)
            {
                if (transaccion == null || !pendientes.TryGetValue(transaccion, out List<Apuntados> lista))
                {
                    return null;
                }
                pendientes.Remove(transaccion);
                return lista;
            }
        }

        /// <summary>En orden, cada uno en su try/catch; los asíncronos se esperan fuera del contexto de sincronización.</summary>
        internal static void EjecutarBloqueando(string operacion, IEnumerable<Func<Task>> efectos)
        {
            foreach (Func<Task> efecto in efectos)
            {
                try
                {
                    Task.Run(efecto).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    UnidadDeTrabajo.Registrar(new Exception($"{UnidadDeTrabajo.PREFIJO} {operacion}: confirmado, pero ha fallado un efecto posterior: {ex.Message}", ex));
                }
            }
        }

        public void Committed(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext)
        {
            List<Apuntados> lista = Sacar(transaction);
            if (lista == null || interceptionContext?.Exception != null)
            {
                return;
            }
            foreach (Apuntados a in lista)
            {
                EjecutarBloqueando(a.Operacion, a.Efectos);
            }
        }

        public void RolledBack(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) => _ = Sacar(transaction);

        public void Disposed(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) => _ = Sacar(transaction);

        public void ConnectionGetting(DbTransaction transaction, DbTransactionInterceptionContext<DbConnection> interceptionContext) { }
        public void ConnectionGot(DbTransaction transaction, DbTransactionInterceptionContext<DbConnection> interceptionContext) { }
        public void IsolationLevelGetting(DbTransaction transaction, DbTransactionInterceptionContext<System.Data.IsolationLevel> interceptionContext) { }
        public void IsolationLevelGot(DbTransaction transaction, DbTransactionInterceptionContext<System.Data.IsolationLevel> interceptionContext) { }
        public void Committing(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }
        public void RollingBack(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }
        public void Disposing(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }
    }
}
