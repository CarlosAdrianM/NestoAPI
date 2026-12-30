using Hangfire.Client;
using System;
using System.Transactions;

namespace NestoAPI.Infraestructure
{
    /// <summary>
    /// Red general (30/12/26, pedido 934283): Hangfire guarda el job con SU conexión. Si quien encola está dentro de un TransactionScope
    /// (unir pedidos, cambio de cliente, cargar el fichero de tarjetas…), esa segunda conexión se alista en la transacción ambiente, escala
    /// a MSDTC (deshabilitado) y la transacción ENTERA muere: el 29/12/26 la sombra de la adjudicación por antigüedad (incidencia 1750)
    /// impidió cuatro veces unir un pedido; el 01/12/26 pasó lo mismo con el correo del pedido. Este filtro de cliente, en
    /// GlobalJobFilters, hace que TODO job se cree fuera de la transacción ambiente (Suppress mientras Hangfire lo guarda), lo encole quien
    /// lo encole.
    /// <para>
    /// Lo que NO hace: esperar a que la transacción se confirme. El job sale aunque después se deshaga y puede empezar antes del commit.
    /// Quien necesite «solo si se confirma» sigue usando <see cref="UnidadDeTrabajo.TrasConfirmar"/> (o AlConfirmar de la unidad); por eso
    /// cada vez que el filtro actúa lo dice en ELMAH, «[Hangfire dentro de una transacción]», para revisar ese sitio.
    /// </para>
    /// Con BeginTransaction de EF no hay transacción ambiente y el filtro no hace nada. Nunca lanza.
    /// </summary>
    public sealed class FiltroEncolarFueraDeTransaccion : IClientFilter
    {
        internal const string CLAVE = "NestoAPI.EncolarFueraDeTransaccion";
        public const string PREFIJO = "[Hangfire dentro de una transacción]";

        /// <summary>Dónde se dice que el filtro ha actuado (tests). Null = ELMAH.</summary>
        internal static Action<Exception> Registrador { get; set; }

        public void OnCreating(CreatingContext filterContext)
        {
            try
            {
                IDisposable sinTransaccion = Abrir();
                if (sinTransaccion != null && filterContext != null)
                {
                    filterContext.Items[CLAVE] = sinTransaccion;
                    Avisar(filterContext);
                }
                else
                {
                    sinTransaccion?.Dispose();
                }
            }
            catch
            {
            }
        }

        public void OnCreated(CreatedContext filterContext)
        {
            try
            {
                if (filterContext != null && filterContext.Items.TryGetValue(CLAVE, out object valor))
                {
                    _ = filterContext.Items.Remove(CLAVE);
                    (valor as IDisposable)?.Dispose();
                }
            }
            catch
            {
            }
        }

        /// <summary>Con transacción ambiente, la aparta hasta que se libere lo devuelto; sin ella, null (no hay nada que apartar).</summary>
        internal static IDisposable Abrir()
        {
            return Transaction.Current == null ? null : new TransactionScope(TransactionScopeOption.Suppress);
        }

        private static void Avisar(CreatingContext filterContext)
        {
            try
            {
                string job = filterContext.Job == null ? "(job desconocido)" : $"{filterContext.Job.Type?.Name}.{filterContext.Job.Method?.Name}";
                var aviso = new Exception($"{PREFIJO} {job} se ha encolado dentro de una transacción ambiente: se ha guardado fuera de ella " +
                    "para no tumbarla (MSDTC). Si el job solo debe salir cuando la transacción se confirme, use UnidadDeTrabajo.TrasConfirmar.");
                if (Registrador != null)
                {
                    Registrador(aviso);
                }
                else
                {
                    ElmahHelper.Log(aviso);
                }
            }
            catch
            {
            }
        }
    }
}
