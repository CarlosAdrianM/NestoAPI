using System;
using System.Data.Common;
using System.Data.Entity.Infrastructure.Interception;
using System.Runtime.CompilerServices;
using System.Transactions;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    /// <summary>
    /// Incidencia 1629: interceptor de EF6 (registrado UNA vez en Global.asax, junto al de CONTEXT_INFO) que apunta en el contexto de la
    /// petición (<see cref="DetectorEscriturasAMedias.Actual"/>) cada comando de ESCRITURA de EF: tabla o procedimiento y tipo, nunca los valores
    /// de los parámetros. Sin contexto (o cerrado) no hace nada más que leer el AsyncLocal. Lo que se sabe al EMPEZAR el comando (contexto,
    /// transacción de EF y transacción ambiente, que tras un await en otro hilo ya no se vería) se guarda junto al comando y se usa al TERMINAR:
    /// bien → escritura (confirmada o pendiente de su transacción); mal → fallo con el mensaje del error SQL. Las transacciones de EF se siguen
    /// por <see cref="IDbTransactionInterceptor"/> (Committed / RolledBack / Disposed). Nunca lanza.
    /// No ve lo que no pasa por EF (ADO.NET propio con <c>new SqlConnection</c>, ELMAH, Hangfire).
    /// </summary>
    public sealed class InterceptorEscriturasAMedias : IDbCommandInterceptor, IDbTransactionInterceptor
    {
        private sealed class Captura
        {
            public ContextoEscrituras Contexto;
            public ComandoClasificado Comando;
            public DbTransaction Transaccion;
            public Transaction Ambiente;
        }

        private static readonly ConditionalWeakTable<DbCommand, Captura> capturas = new ConditionalWeakTable<DbCommand, Captura>();
        private static readonly ConditionalWeakTable<DbTransaction, ContextoEscrituras> transacciones = new ConditionalWeakTable<DbTransaction, ContextoEscrituras>();

        #region Comandos

        public void NonQueryExecuting(DbCommand command, DbCommandInterceptionContext<int> interceptionContext) => AlEmpezar(command);
        public void NonQueryExecuted(DbCommand command, DbCommandInterceptionContext<int> interceptionContext) => AlTerminar(command, interceptionContext?.Exception);
        public void ReaderExecuting(DbCommand command, DbCommandInterceptionContext<DbDataReader> interceptionContext) => AlEmpezar(command);
        public void ReaderExecuted(DbCommand command, DbCommandInterceptionContext<DbDataReader> interceptionContext) => AlTerminar(command, interceptionContext?.Exception);
        public void ScalarExecuting(DbCommand command, DbCommandInterceptionContext<object> interceptionContext) => AlEmpezar(command);
        public void ScalarExecuted(DbCommand command, DbCommandInterceptionContext<object> interceptionContext) => AlTerminar(command, interceptionContext?.Exception);

        internal static void AlEmpezar(DbCommand command)
        {
            try
            {
                ContextoEscrituras contexto = DetectorEscriturasAMedias.Actual;
                if (contexto == null || contexto.Cerrado || command == null)
                {
                    return;
                }
                ComandoClasificado comando = ClasificadorComandosSql.Clasificar(command.CommandText, command.CommandType);
                if (!comando.EsEscritura)
                {
                    return;
                }
                var captura = new Captura
                {
                    Contexto = contexto,
                    Comando = comando,
                    Transaccion = command.Transaction,
                    Ambiente = AmbienteActual()
                };
                capturas.Remove(command);
                capturas.Add(command, captura);
            }
            catch
            {
                // El detector nunca molesta a la petición
            }
        }

        internal static void AlTerminar(DbCommand command, Exception excepcion)
        {
            try
            {
                if (command == null)
                {
                    return;
                }
                if (!capturas.TryGetValue(command, out Captura captura))
                {
                    if (excepcion != null)
                    {
                        // Un comando que no es de escritura y falla: su mensaje también ayuda (el contexto, el del hilo)
                        ContextoEscrituras contexto = DetectorEscriturasAMedias.Actual;
                        if (contexto != null && !contexto.Cerrado)
                        {
                            contexto.Fallo(ClasificadorComandosSql.Clasificar(command.CommandText, command.CommandType), MensajeSql(excepcion));
                        }
                    }
                    return;
                }
                capturas.Remove(command);
                if (excepcion != null)
                {
                    captura.Contexto.Fallo(captura.Comando, MensajeSql(excepcion));
                    return;
                }
                if (captura.Transaccion != null)
                {
                    try
                    {
                        _ = transacciones.GetValue(captura.Transaccion, _ => captura.Contexto);
                    }
                    catch
                    {
                    }
                }
                captura.Contexto.Escritura(captura.Comando, captura.Transaccion, captura.Ambiente);
            }
            catch
            {
            }
        }

        private static Transaction AmbienteActual()
        {
            try
            {
                return Transaction.Current;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>El mensaje del error SQL de verdad (el más interno), no el envoltorio de EF.</summary>
        internal static string MensajeSql(Exception excepcion)
        {
            Exception actual = excepcion;
            for (int k = 0; k < 10 && actual?.InnerException != null; k++)
            {
                actual = actual.InnerException;
            }
            return actual?.Message ?? excepcion?.Message;
        }

        #endregion

        #region Transacciones

        public void Committed(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext)
        {
            Resolver(transaction, interceptionContext?.Exception == null, quitar: false);
        }

        public void RolledBack(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext)
        {
            Resolver(transaction, false, quitar: false);
        }

        public void Disposed(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext)
        {
            // Lo que siga pendiente al deshacerse sin commit, descartado (lo confirmado ya no está pendiente)
            Resolver(transaction, false, quitar: true);
        }

        internal static void Resolver(DbTransaction transaction, bool confirmada, bool quitar)
        {
            try
            {
                if (transaction == null || !transacciones.TryGetValue(transaction, out ContextoEscrituras contexto))
                {
                    return;
                }
                if (confirmada)
                {
                    contexto.TransaccionConfirmada(transaction);
                }
                else
                {
                    contexto.TransaccionDescartada(transaction);
                }
                if (quitar)
                {
                    transacciones.Remove(transaction);
                }
            }
            catch
            {
            }
        }

        public void Committing(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }
        public void ConnectionGetting(DbTransaction transaction, DbTransactionInterceptionContext<DbConnection> interceptionContext) { }
        public void ConnectionGot(DbTransaction transaction, DbTransactionInterceptionContext<DbConnection> interceptionContext) { }
        public void Disposing(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }
        public void IsolationLevelGetting(DbTransaction transaction, DbTransactionInterceptionContext<System.Data.IsolationLevel> interceptionContext) { }
        public void IsolationLevelGot(DbTransaction transaction, DbTransactionInterceptionContext<System.Data.IsolationLevel> interceptionContext) { }
        public void RollingBack(DbTransaction transaction, DbTransactionInterceptionContext interceptionContext) { }

        #endregion
    }
}
