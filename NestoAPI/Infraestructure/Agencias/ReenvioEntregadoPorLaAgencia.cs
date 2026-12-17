using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>NestoAPI#699: qué ha hecho <see cref="ReenvioEntregadoPorLaAgencia"/> con un envío que la agencia acaba de entregar.</summary>
    public enum ResultadoReenvioEntregado
    {
        /// <summary>El envío no tenía decisión Reenviar (lo normal): nada.</summary>
        SinReenvio,
        /// <summary>El reenvío aún no tenía etiqueta: borrado, fila EntregadoPorLaAgencia y aviso.</summary>
        ReenvioAnulado,
        /// <summary>El reenvío ya estaba tramitado: no se toca nada y se avisa de que hay dos envíos vivos.</summary>
        DosEnviosVivos,
        /// <summary>
        /// Circuito de devoluciones (02/12/26): estaba para abonar (o con la devolución a origen solicitada) SIN abono hecho: la decisión
        /// pasa a EntregadoPorLaAgencia, se quita la marca «vuelve» y se avisa de que no hay que abonarlo.
        /// </summary>
        NoHayQueAbonar,
        /// <summary>Circuito de devoluciones: estaba YA abonado: aviso urgente a Administración (¿volver a facturarlo?).</summary>
        AbonadoYEntregado
    }

    /// <summary>
    /// NestoAPI#699 (Carlos 04/11/26): un envío incidentado que se decidió volver a enviar y que la agencia acaba ENTREGANDO.
    /// Cerrar a mano el viejo no sirve de nada si la agencia lo sigue teniendo; lo que hace falta es no mandarlo dos veces:
    /// <list type="bullet">
    /// <item>Si el envío nuevo aún no tiene etiqueta (Estado &lt; 1, en curso o pendiente), se BORRA (como el DELETE de Agencias),
    /// la fila de EnviosAgenciaReenvios pasa a <see cref="DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA"/>, queda constancia en la
    /// historia del viejo y se avisa al vendedor y a Logística.</item>
    /// <item>Si ya está tramitado (etiqueta impresa), no se toca nada: se avisa de que hay dos envíos vivos para que lo resuelvan
    /// a mano.</item>
    /// </list>
    /// Lo llaman el seguimiento (job y consulta a demanda) en la transición a ENTREGADO (<see cref="PasaAEntregado"/>).
    /// </summary>
    public class ReenvioEntregadoPorLaAgencia
    {
        /// <summary>Usuario de la historia y de la fila (lo hace el seguimiento, no una persona).</summary>
        public const string USUARIO = "SeguimientoEnvios";

        private readonly IDatosReenviosEnvio datos;
        private readonly Func<EnviosAgencia, RegistroReenvioEnvio, EnviosAgencia, bool, Task> avisar;
        private readonly IRepositorioAbonosEnvio abonos;
        private readonly IRepositorioEnviosVuelven vuelven;
        private readonly IAvisosEntregaTrasDevolucion avisosEntrega;
        private readonly Func<DateTime> ahora;

        /// <param name="avisar">(envío viejo, fila de la decisión, envío nuevo, anulado) → correo al vendedor y a Logística.</param>
        /// <param name="abonos">Circuito de devoluciones (02/12/26): los abonos apuntados (null = sin el caso «Abonar»).</param>
        /// <param name="vuelven">Circuito de devoluciones: las marcas «vuelve» (null = no se miran).</param>
        /// <param name="avisosEntrega">Circuito de devoluciones: los avisos de «no hay que abonarlo» y el urgente a Administración.</param>
        public ReenvioEntregadoPorLaAgencia(IDatosReenviosEnvio datos, Func<EnviosAgencia, RegistroReenvioEnvio, EnviosAgencia, bool, Task> avisar,
            IRepositorioAbonosEnvio abonos = null, IRepositorioEnviosVuelven vuelven = null, IAvisosEntregaTrasDevolucion avisosEntrega = null,
            Func<DateTime> ahora = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.avisar = avisar;
            this.abonos = abonos;
            this.vuelven = vuelven;
            this.avisosEntrega = avisosEntrega;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>
        /// ¿El envío acaba de pasar a ENTREGADO? Solo la transición. Desde DEVUELTO no cuenta: un devuelto «entregado» es la caja
        /// que vuelve a nosotros, y ahí el reenvío es justo lo que hay que mandar.
        /// </summary>
        public static bool PasaAEntregado(short estadoAnterior, EnviosAgencia envio) =>
            envio != null
            && estadoAnterior != Constantes.Agencias.ESTADO_ENTREGADO
            && estadoAnterior != Constantes.Agencias.ESTADO_DEVUELTO
            && envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO;

        /// <summary>
        /// Novedad 1366 (Carlos 18/11/26, «cerrado a mano = entregado»): LA REGLA de cuándo sobra el reenvío pendiente. El original está
        /// terminado si está Entregado (2) o Cerrado a mano (5), llegue como llegue (seguimiento, repartidor, «Dar por cerrado», PUT).
        /// </summary>
        public static bool EstaTerminado(short estado) => estado == Constantes.Agencias.ESTADO_ENTREGADO || estado == Constantes.Agencias.ESTADO_CERRADO_A_MANO;

        /// <summary>
        /// Novedad 1366: la transición de una PERSONA (repartidor, «Dar por cerrado», PUT) a terminado. Desde Devuelto también cuenta (lo
        /// cierra alguien a sabiendas); el seguimiento de la agencia sigue con <see cref="PasaAEntregado"/>.
        /// </summary>
        public static bool PasaATerminado(short estadoAnterior, short estadoNuevo) => EstaTerminado(estadoNuevo) && !EstaTerminado(estadoAnterior);

        /// <summary>La línea de la historia del envío viejo. Sin <paramref name="motivo"/>, la del seguimiento de la agencia.</summary>
        public static string TextoHistoria(int envioNuevo, string motivo = null)
            => $"{(string.IsNullOrWhiteSpace(motivo) ? "La agencia acabó entregándolo" : motivo.Trim())}: se anula el reenvío {envioNuevo}.";

        /// <summary>El motivo de la historia según cómo quedó el original (para los caminos que no son el seguimiento).</summary>
        public static string MotivoPorEstado(short estado)
            => estado == Constantes.Agencias.ESTADO_CERRADO_A_MANO ? "Se dio por cerrado" : "Ya está entregado";

        /// <param name="usuario">Quién lo hace (sin él, <see cref="USUARIO"/>, el seguimiento).</param>
        /// <param name="motivo">Para la historia (sin él, «La agencia acabó entregándolo»).</param>
        public async Task<ResultadoReenvioEntregado> ResolverAsync(EnviosAgencia origen, string usuario = null, string motivo = null)
        {
            if (origen == null || !EstaTerminado(origen.Estado) || !datos.Reenvios.TablaDisponible())
            {
                return ResultadoReenvioEntregado.SinReenvio;
            }
            RegistroReenvioEnvio fila = await datos.Reenvios.LeerAsync(origen.Numero).ConfigureAwait(false);
            if (fila == null || fila.Decision?.Trim() != DecisionesReenvio.REENVIAR || !fila.EnvioNuevo.HasValue)
            {
                // Circuito de devoluciones (02/12/26): «Abonar» o «vuelve» que la AGENCIA acaba entregando (solo el seguimiento: un cierre a
                // mano de una persona lo hace a sabiendas).
                bool esElSeguimiento = string.IsNullOrWhiteSpace(usuario) || usuario == USUARIO;
                return esElSeguimiento && origen.Estado == Constantes.Agencias.ESTADO_ENTREGADO
                    ? await ResolverAbonarOVuelveAsync(origen, fila).ConfigureAwait(false)
                    : ResultadoReenvioEntregado.SinReenvio;
            }
            int numeroNuevo = fila.EnvioNuevo.Value;
            EnviosAgencia nuevo = await datos.LeerEnvioAsync(numeroNuevo).ConfigureAwait(false);
            if (nuevo == null)
            {
                return ResultadoReenvioEntregado.SinReenvio;
            }

            ResultadoReenvioEntregado resultado;
            if (nuevo.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
            {
                ResultadoAnulacionReenvio anulacion = await datos.Reenvios
                    .AnularPorEntregaAsync(origen.Numero, numeroNuevo, string.IsNullOrWhiteSpace(usuario) ? USUARIO : usuario, TextoHistoria(numeroNuevo, motivo)).ConfigureAwait(false);
                if (anulacion == ResultadoAnulacionReenvio.SinReenvioPendiente)
                {
                    // Otra pasada (o la consulta a demanda) se ha adelantado: ya está hecho y avisado.
                    return ResultadoReenvioEntregado.SinReenvio;
                }
                if (anulacion == ResultadoAnulacionReenvio.Anulado)
                {
                    resultado = ResultadoReenvioEntregado.ReenvioAnulado;
                }
                else
                {
                    // Lo han tramitado entre la lectura y la anulación: se lee como esté ahora para el aviso.
                    nuevo = await datos.LeerEnvioAsync(numeroNuevo).ConfigureAwait(false) ?? nuevo;
                    resultado = ResultadoReenvioEntregado.DosEnviosVivos;
                }
            }
            else
            {
                resultado = ResultadoReenvioEntregado.DosEnviosVivos;
            }

            if (avisar != null)
            {
                try
                {
                    await avisar(origen, fila, nuevo, resultado == ResultadoReenvioEntregado.ReenvioAnulado).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Registrar(origen, ex);
                }
            }
            return resultado;
        }

        /// <summary>
        /// Circuito de devoluciones, punto 4 (Carlos 02/12/26): se apuntó «Abonar» (o Logística solicitó la devolución a origen) y la
        /// agencia acaba ENTREGANDO el paquete. Sin abono hecho: la decisión pasa a EntregadoPorLaAgencia (o se apunta, si estaba sin decidir),
        /// se quita la marca «vuelve» y se avisa (campana y push) a quien apuntó la decisión y a quien marcó la devolución: no hay que
        /// abonarlo. Con el abono YA hecho: la decisión se queda (con su abono), se quita la marca y aviso urgente a Administración (correo
        /// con prioridad alta y campana): ¿hay que volver a facturarlo? Cada paso por separado y nunca lanza (ELMAH).
        /// </summary>
        internal async Task<ResultadoReenvioEntregado> ResolverAbonarOVuelveAsync(EnviosAgencia origen, RegistroReenvioEnvio fila)
        {
            string decision = fila?.Decision?.Trim();
            bool esAbonar = decision == DecisionesReenvio.ABONAR;
            if (!esAbonar && !string.IsNullOrEmpty(decision))
            {
                return ResultadoReenvioEntregado.SinReenvio; // EntregadoPorLaAgencia ya, o un Reenviar raro: nada nuevo
            }
            RegistroVuelve marca = null;
            if (vuelven != null && vuelven.TablaDisponible())
            {
                marca = await Seguro(() => vuelven.LeerAsync(origen.Numero), origen, "leer la marca «vuelve»").ConfigureAwait(false);
            }
            if (!esAbonar && marca == null)
            {
                return ResultadoReenvioEntregado.SinReenvio;
            }
            bool conAbonos = abonos != null && abonos.TablaDisponible();
            ResumenAbonoEnvio resumen = conAbonos
                ? ReglasAbonoEnvio.Resumir(await Seguro(() => abonos.LeerAsync(origen.Numero), origen, "leer sus abonos").ConfigureAwait(false))
                : new ResumenAbonoEnvio();
            DateTime cuando = ahora();

            if (!resumen.AbonoHecho && conAbonos)
            {
                // Sin el script Issue1552b el CHECK no deja EntregadoPorLaAgencia sin reenvío anulado: la decisión se queda como estaba.
                await Seguro(() => datos.Reenvios.PasarAEntregadoPorLaAgenciaAsync(origen.Numero, esAbonar ? DecisionesReenvio.ABONAR : null, USUARIO,
                    TextosEntregaTrasDevolucion.Historia(origen.Numero, esAbonar, cuando)), origen, "pasar la decisión a EntregadoPorLaAgencia").ConfigureAwait(false);
            }
            if (marca != null)
            {
                await Seguro(() => vuelven.DesmarcarAsync(origen.Numero, USUARIO, TextosEntregaTrasDevolucion.HistoriaQuitarVuelve(marca)),
                    origen, "quitar la marca «vuelve»").ConfigureAwait(false);
            }

            if (avisosEntrega != null)
            {
                if (resumen.AbonoHecho)
                {
                    await Seguro(() => avisosEntrega.AvisarAdministracionAsync(origen,
                        TextosEntregaTrasDevolucion.NotificacionAbonado(origen, resumen, cuando),
                        TextosEntregaTrasDevolucion.CorreoAbonado(origen, resumen, cuando)), origen, "avisar a Administración").ConfigureAwait(false);
                }
                else
                {
                    var usuarios = new List<string>();
                    if (esAbonar && !string.IsNullOrWhiteSpace(fila.Usuario))
                    {
                        usuarios.Add(fila.Usuario.Trim());
                    }
                    if (!string.IsNullOrWhiteSpace(marca?.Usuario))
                    {
                        usuarios.Add(marca.Usuario.Trim());
                    }
                    await Seguro(() => avisosEntrega.AvisarPersonasAsync(usuarios, TextosEntregaTrasDevolucion.NotificacionNoAbonar(origen, esAbonar, cuando)),
                        origen, "avisar de que no hay que abonarlo").ConfigureAwait(false);
                }
            }
            return resumen.AbonoHecho ? ResultadoReenvioEntregado.AbonadoYEntregado : ResultadoReenvioEntregado.NoHayQueAbonar;
        }

        private static async Task<T> Seguro<T>(Func<Task<T>> paso, EnviosAgencia origen, string que)
        {
            try
            {
                return await paso().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RegistrarPaso(origen, que, ex);
                return default(T);
            }
        }

        private static async Task Seguro(Func<Task> paso, EnviosAgencia origen, string que)
        {
            try
            {
                await paso().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RegistrarPaso(origen, que, ex);
            }
        }

        private static void RegistrarPaso(EnviosAgencia origen, string que, Exception ex)
        {
            try
            {
                ElmahHelper.Log(new Exception($"[Circuito de devoluciones] El envío {origen?.Numero} (pedido {origen?.Pedido}) se dio por devuelto y la agencia " +
                    $"lo ha entregado: no se ha podido {que}. {ex.Message}", ex), "Sistema (seguimiento de envíos)");
            }
            catch
            {
                // nunca romper el seguimiento
            }
        }

        /// <summary>Punto de entrada del seguimiento: con su propio contexto, para no mezclarse con el de la pasada. Nunca lanza.</summary>
        public static Task ResolverConContextoPropioAsync(EnviosAgencia envio) => ResolverConContextoPropioAsync(envio, null, null);

        /// <summary>
        /// Novedad 1366: lo mismo desde los caminos de una persona (repartidor, «Dar por cerrado», PUT, borrar el reenvío que sobra), con
        /// quién y el motivo de la historia. Nunca lanza (si falla, SinReenvio y ELMAH).
        /// </summary>
        public static async Task<ResultadoReenvioEntregado> ResolverConContextoPropioAsync(EnviosAgencia envio, string usuario, string motivo)
        {
            // Envíos perdidos (17/12/26): si es la reposición de uno perdido, sus recibos vuelven; si es el perdido, aviso a Administración.
            // Con su propio contexto y sin lanzar nunca; no cambia nada de lo de abajo.
            await Perdidos.GanchoEnviosPerdidos.TrasEntregadoAsync(envio, usuario).ConfigureAwait(false);
            try
            {
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    var avisador = new AvisadorIncidenciasEnvio(db);
                    return await new ReenvioEntregadoPorLaAgencia(new DatosReenviosEnvioEF(db), avisador.AvisarReenvioEntregadoAsync,
                        new RepositorioAbonosEnvio(db), new RepositorioEnviosVuelven(db), new AvisosEntregaTrasDevolucion())
                        .ResolverAsync(envio, usuario, motivo).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Registrar(envio, ex);
                return ResultadoReenvioEntregado.SinReenvio;
            }
        }

        private static void Registrar(EnviosAgencia envio, Exception ex)
        {
            try
            {
                ElmahHelper.Log(new Exception(
                    $"[Reenvío #699] No se pudo resolver el reenvío del envío {envio?.Numero} (pedido {envio?.Pedido}), que la agencia ha entregado: " +
                    $"{ex.Message}. Revise en Agencias › Devueltos si hay dos envíos vivos del mismo pedido.", ex),
                    "Sistema (seguimiento de envíos)");
            }
            catch
            {
                // nunca romper el seguimiento
            }
        }
    }
}
