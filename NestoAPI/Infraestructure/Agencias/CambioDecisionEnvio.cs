using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// POST o PUT api/EnviosAgencias/{id}/CambiarDecision. Con «Reenviar» admite además los datos de siempre del Reenviar (dirección,
    /// teléfonos, observaciones, IncluirPortes): lo que no venga se copia del envío devuelto.
    /// </summary>
    public class CambiarDecisionEnvioDTO : ReenviarEnvioDTO
    {
        /// <summary>«Abonar», «Reenviar» o «SinDecidir» (sin distinguir mayúsculas).</summary>
        public string Decision { get; set; }
        /// <summary>Obligatorio: queda en la historia del envío.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>La respuesta de CambiarDecision.</summary>
    public class CambioDecisionEnvioDTO
    {
        public int Envio { get; set; }
        public int? Pedido { get; set; }
        public string DecisionAnterior { get; set; }
        public string Decision { get; set; }
        /// <summary>No ha cambiado nada (ya estaba así).</summary>
        public bool SinCambios { get; set; }
        /// <summary>Con «Reenviar»: el envío nuevo (en Pendientes).</summary>
        public int? EnvioNuevo { get; set; }
        /// <summary>Al dejar de reenviar: el reenvío que se ha anulado (borrado).</summary>
        public int? EnvioAnulado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// Circuito de devoluciones, punto 3 (Carlos 02/12/26): las reglas puras de CAMBIAR lo decidido sobre un envío devuelto mientras la
    /// caja no ha llegado.
    /// </summary>
    public static class ReglasCambioDecision
    {
        public static readonly IReadOnlyList<string> DECISIONES = new[] { DecisionesReenvio.ABONAR, DecisionesReenvio.REENVIAR, DecisionesReenvio.SIN_DECIDIR };

        /// <summary>«abonar» → «Abonar»; null si no es una de <see cref="DECISIONES"/>.</summary>
        public static string Normalizar(string decision)
            => DECISIONES.FirstOrDefault(d => string.Equals(d, decision?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// ¿Se puede cambiar? Hay decisión Abonar o Reenviar (sin decidir no hay nada que cambiar: se decide con Reenviar o Abonar), la
        /// caja no ha vuelto, no consta abono (ni «no procede») y, si es Reenviar, su reenvío sigue pendiente (sin etiqueta ni salido).
        /// </summary>
        public static bool PuedeCambiar(string decision, bool haVuelto, bool abonoResuelto, short? estadoEnvioNuevo)
        {
            string d = decision?.Trim();
            if (haVuelto || abonoResuelto)
            {
                return false;
            }
            if (d == DecisionesReenvio.ABONAR)
            {
                return true;
            }
            return d == DecisionesReenvio.REENVIAR && ReenvioSinEtiqueta(estadoEnvioNuevo);
        }

        /// <summary>Sin el script Issue1552b (sin constancia de abonos), nunca: no se puede borrar la fila ni comprobar el abono.</summary>
        public static bool PuedeCambiar(EnvioDevueltoDTO d)
            => d != null && d.ConstanciaAbonos && PuedeCambiar(d.Decision, d.HaVuelto, d.AbonoHecho || d.AbonoNoProcede, d.EstadoEnvioNuevo);

        /// <summary>El reenvío sigue PENDIENTE (Estado &lt; 0): sin etiqueta impresa ni tramitado. Al imprimir su etiqueta pasa a en curso.</summary>
        public static bool ReenvioSinEtiqueta(short? estado) => estado.HasValue && estado.Value < Constantes.Agencias.ESTADO_EN_CURSO;

        public static string TextoHistoria(string anterior, string nueva, string motivo, int? reenvioAnulado = null, int? reenvioNuevo = null)
            => $"Cambio de decisión: de {Nombre(anterior)} a {Nombre(nueva)}" +
               (reenvioAnulado.HasValue ? $" (se anula el reenvío {reenvioAnulado}, que no tenía etiqueta)" : string.Empty) +
               (reenvioNuevo.HasValue ? $" (reenvío {reenvioNuevo} en Pendientes)" : string.Empty) +
               $". Motivo: {motivo?.Trim()}";

        public static string Nombre(string decision)
        {
            switch (decision?.Trim())
            {
                case DecisionesReenvio.ABONAR:
                    return "abonar";
                case DecisionesReenvio.REENVIAR:
                    return "volver a enviar";
                case DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA:
                    return "entregado por la agencia";
                default:
                    return "sin decidir";
            }
        }

        public static string MensajeCajaYaHaVuelto(int envio)
            => $"La caja del envío {envio} ya ha vuelto al almacén: ya no se puede cambiar lo decidido desde aquí. Si hace falta, hable con Almacén.";

        public static string MensajeReenvioConEtiqueta(int envio, int envioNuevo)
            => $"El reenvío {envioNuevo} del envío {envio} ya tiene la etiqueta impresa o ha salido: no se puede anular desde aquí. " +
               "Avise a Logística para que lo anule con la agencia.";

        public static string MensajeAbonoHecho(int envio)
            => $"El envío {envio} ya consta como abonado (o «no procede abonar»): no se puede cambiar lo decidido.";

        public static string MensajeFinal(int envio)
            => $"La agencia acabó entregando el envío {envio}: no hay nada que decidir.";

        public static string MensajeHecho(CambioDecisionEnvioDTO d)
        {
            if (d.SinCambios)
            {
                return $"El envío {d.Envio} ya estaba {(d.Decision == DecisionesReenvio.SIN_DECIDIR ? "sin decidir" : $"para {Nombre(d.Decision)}")}: no se ha cambiado nada." +
                    (d.Decision == DecisionesReenvio.REENVIAR && d.EnvioNuevo.HasValue
                        ? $" Para cambiar la dirección, modifique el reenvío {d.EnvioNuevo} en Agencias › Pendientes."
                        : string.Empty);
            }
            string cabeza = $"Envío {d.Envio}: de {Nombre(d.DecisionAnterior)} a {Nombre(d.Decision)}.";
            if (d.EnvioAnulado.HasValue)
            {
                cabeza += $" Se ha anulado el reenvío {d.EnvioAnulado}.";
            }
            if (d.Decision == DecisionesReenvio.REENVIAR && d.EnvioNuevo.HasValue)
            {
                cabeza += $" Reenvío {d.EnvioNuevo} creado en Pendientes: no sale hasta que la caja esté de vuelta.";
            }
            return cabeza;
        }
    }

    /// <summary>Lo que lee y escribe el cambio de decisión (sustituible en los tests).</summary>
    public interface IDatosCambioDecision
    {
        IRepositorioReenviosEnvio Reenvios { get; }
        IRepositorioEnviosHaVuelto HaVuelto { get; }
        IRepositorioAbonosEnvio Abonos { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int numero);
        Task<short?> LeerEstadoAsync(int envio);
        Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario);
    }

    public class DatosCambioDecisionEF : IDatosCambioDecision
    {
        private readonly NVEntities db;

        public DatosCambioDecisionEF(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            Reenvios = new RepositorioReenviosEnvio(db);
            HaVuelto = new RepositorioEnviosHaVuelto(db);
            Abonos = new RepositorioAbonosEnvio(db);
        }

        public IRepositorioReenviosEnvio Reenvios { get; }
        public IRepositorioEnviosHaVuelto HaVuelto { get; }
        public IRepositorioAbonosEnvio Abonos { get; }

        public async Task<EnviosAgencia> LeerEnvioAsync(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<short?> LeerEstadoAsync(int envio)
        {
            List<short> estados = await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == envio).Select(e => e.Estado).ToListAsync().ConfigureAwait(false);
            return estados.Count == 0 ? (short?)null : estados[0];
        }

        public Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario)
            => HistoriaEnvios.AnotarAsync(db, envio, campo, valorAnterior, observaciones, usuario);
    }

    public interface IServicioCambioDecisionEnvio
    {
        Task<ResultadoCircuito<CambioDecisionEnvioDTO>> CambiarAsync(int envio, CambiarDecisionEnvioDTO peticion, string usuario);
    }

    /// <summary>
    /// Circuito de devoluciones, punto 3 (Carlos 02/12/26): cambiar lo decidido sobre un envío devuelto o incidentado MIENTRAS la caja no
    /// ha vuelto y no hay abono hecho.
    /// <list type="bullet">
    /// <item>De Reenviar a otra cosa: el reenvío se ANULA por el mismo camino que la anulación de <see cref="ReenvioEntregadoPorLaAgencia"/>
    /// (<see cref="IRepositorioReenviosEnvio.AnularReenvioPorCambioAsync"/>: borra el envío nuevo y su historia en una transacción), SOLO si
    /// sigue pendiente (sin etiqueta ni salido); si no, 409 REENVIO_CON_ETIQUETA (hay que avisar a Logística).</item>
    /// <item>De Abonar (o sin decidir) a Reenviar: por el camino de <see cref="IServicioReenviosEnvio.ReenviarAsync"/> de siempre (con sus
    /// datos), sustituyendo la fila en la misma transacción.</item>
    /// <item>De Abonar a sin decidir: se borra la fila.</item>
    /// </list>
    /// Rastro en EnviosHistoria (Campo «Decision»: quién, cuándo, de qué a qué y por qué). Sin decidir no es un cambio: va por Reenviar o
    /// Abonar de siempre (sin la condición de la caja).
    /// </summary>
    public class ServicioCambioDecisionEnvio : IServicioCambioDecisionEnvio
    {
        private readonly IDatosCambioDecision datos;
        private readonly IServicioReenviosEnvio reenvios;

        public ServicioCambioDecisionEnvio(IDatosCambioDecision datos, IServicioReenviosEnvio reenvios)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.reenvios = reenvios ?? throw new ArgumentNullException(nameof(reenvios));
        }

        public async Task<ResultadoCircuito<CambioDecisionEnvioDTO>> CambiarAsync(int id, CambiarDecisionEnvioDTO peticion, string usuario)
        {
            string nueva = ReglasCambioDecision.Normalizar(peticion?.Decision);
            if (nueva == null)
            {
                return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.PETICION_INVALIDA,
                    "Indique la decisión: «Abonar», «Reenviar» o «SinDecidir».");
            }
            if (string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.PETICION_INVALIDA, "Indique por qué se cambia lo decidido.");
            }
            if (!datos.Reenvios.TablaDisponible() || !datos.Abonos.TablaDisponible())
            {
                return ResultadoCircuito<CambioDecisionEnvioDTO>.SinScript();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<CambioDecisionEnvioDTO>.NoEncontrado(id);
            }
            RegistroReenvioEnvio fila = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            string actual = string.IsNullOrWhiteSpace(fila?.Decision) ? DecisionesReenvio.SIN_DECIDIR : fila.Decision.Trim();
            var dto = new CambioDecisionEnvioDTO { Envio = id, Pedido = envio.Pedido, DecisionAnterior = actual, Decision = nueva, EnvioNuevo = fila?.EnvioNuevo };
            string motivo = peticion.Motivo.Trim();

            if (actual == DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.DECISION_FINAL, ReglasCambioDecision.MensajeFinal(id));
            }
            if (actual == nueva)
            {
                dto.SinCambios = true;
                dto.Mensaje = ReglasCambioDecision.MensajeHecho(dto);
                return ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(dto);
            }
            if (actual == DecisionesReenvio.SIN_DECIDIR)
            {
                // No es un cambio: se decide por los caminos de siempre.
                return await Decidir(id, nueva, peticion, usuario, motivo, dto).ConfigureAwait(false);
            }

            if (datos.HaVuelto.TablaDisponible() && await datos.HaVuelto.LeerAsync(id).ConfigureAwait(false) != null)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.CAJA_YA_HA_VUELTO, ReglasCambioDecision.MensajeCajaYaHaVuelto(id));
            }
            if (ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false)).Resuelto)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.ABONO_HECHO, ReglasCambioDecision.MensajeAbonoHecho(id));
            }

            if (actual == DecisionesReenvio.REENVIAR)
            {
                return await DejarDeReenviar(id, fila, nueva, peticion, usuario, motivo, dto).ConfigureAwait(false);
            }

            // Abonar → SinDecidir o Reenviar
            if (nueva == DecisionesReenvio.SIN_DECIDIR)
            {
                bool quitada = await datos.Reenvios.QuitarDecisionAsync(id, actual, usuario,
                    ReglasCambioDecision.TextoHistoria(actual, nueva, motivo) + QuienLoHace(usuario)).ConfigureAwait(false);
                if (!quitada)
                {
                    return OtraSesion(id);
                }
                dto.EnvioNuevo = null;
                dto.Mensaje = ReglasCambioDecision.MensajeHecho(dto);
                return ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(dto);
            }
            ResultadoReenvio reenviado = await reenvios.ReenviarSustituyendoAsync(id, peticion, usuario, actual).ConfigureAwait(false);
            return await TrasReenviar(id, reenviado, actual, motivo, usuario, dto).ConfigureAwait(false);
        }

        private async Task<ResultadoCircuito<CambioDecisionEnvioDTO>> Decidir(int id, string nueva, CambiarDecisionEnvioDTO peticion, string usuario,
            string motivo, CambioDecisionEnvioDTO dto)
        {
            if (nueva == DecisionesReenvio.REENVIAR)
            {
                return await TrasReenviar(id, await reenvios.ReenviarAsync(id, peticion, usuario).ConfigureAwait(false),
                    DecisionesReenvio.SIN_DECIDIR, motivo, usuario, dto).ConfigureAwait(false);
            }
            ResultadoReenvio abonado = await reenvios.AbonarAsync(id, usuario).ConfigureAwait(false);
            if (abonado.Tipo != TipoResultadoReenvio.Correcto)
            {
                return DeReenvio(abonado);
            }
            await Anotar(id, DecisionesReenvio.SIN_DECIDIR, ReglasCambioDecision.TextoHistoria(DecisionesReenvio.SIN_DECIDIR, nueva, motivo), usuario).ConfigureAwait(false);
            dto.EnvioNuevo = null;
            dto.Mensaje = ReglasCambioDecision.MensajeHecho(dto);
            return ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(dto);
        }

        private async Task<ResultadoCircuito<CambioDecisionEnvioDTO>> TrasReenviar(int id, ResultadoReenvio reenviado, string anterior, string motivo, string usuario,
            CambioDecisionEnvioDTO dto)
        {
            if (reenviado.Tipo != TipoResultadoReenvio.Correcto)
            {
                return DeReenvio(reenviado);
            }
            dto.EnvioNuevo = reenviado.Decision?.EnvioNuevo;
            dto.Avisos.AddRange(reenviado.Decision?.Avisos ?? new List<string>());
            await Anotar(id, anterior, ReglasCambioDecision.TextoHistoria(anterior, DecisionesReenvio.REENVIAR, motivo, reenvioNuevo: dto.EnvioNuevo), usuario).ConfigureAwait(false);
            dto.Mensaje = ReglasCambioDecision.MensajeHecho(dto);
            return ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(dto);
        }

        private async Task<ResultadoCircuito<CambioDecisionEnvioDTO>> DejarDeReenviar(int id, RegistroReenvioEnvio fila, string nueva, CambiarDecisionEnvioDTO peticion,
            string usuario, string motivo, CambioDecisionEnvioDTO dto)
        {
            if (!fila.EnvioNuevo.HasValue)
            {
                return OtraSesion(id);
            }
            int envioNuevo = fila.EnvioNuevo.Value;
            short? estado = await datos.LeerEstadoAsync(envioNuevo).ConfigureAwait(false);
            if (estado.HasValue && !ReglasCambioDecision.ReenvioSinEtiqueta(estado))
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.REENVIO_CON_ETIQUETA, ReglasCambioDecision.MensajeReenvioConEtiqueta(id, envioNuevo));
            }
            ResultadoAnulacionReenvio anulacion = await datos.Reenvios.AnularReenvioPorCambioAsync(id, envioNuevo, nueva, usuario,
                ReglasCambioDecision.TextoHistoria(DecisionesReenvio.REENVIAR, nueva, motivo, reenvioAnulado: envioNuevo) + QuienLoHace(usuario)).ConfigureAwait(false);
            if (anulacion == ResultadoAnulacionReenvio.YaTramitado)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.REENVIO_CON_ETIQUETA, ReglasCambioDecision.MensajeReenvioConEtiqueta(id, envioNuevo));
            }
            if (anulacion != ResultadoAnulacionReenvio.Anulado)
            {
                return OtraSesion(id);
            }
            dto.EnvioNuevo = null;
            dto.EnvioAnulado = envioNuevo;
            if (fila.IncluirPortes)
            {
                dto.Avisos.Add($"El reenvío añadió una línea de portes al pedido {dto.Pedido}: quítela si no se debe cobrar.");
            }
            dto.Mensaje = ReglasCambioDecision.MensajeHecho(dto);
            return ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(dto);
        }

        private async Task Anotar(int envio, string valorAnterior, string observaciones, string usuario)
        {
            try
            {
                await datos.AnotarHistoriaAsync(envio, RepositorioReenviosEnvio.CAMPO_HISTORIA_DECISION, valorAnterior, observaciones + QuienLoHace(usuario), usuario)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"[Circuito de devoluciones] Envío {envio}: cambiada la decisión, pero no se ha podido dejar en la historia: {ex.Message}", ex));
                }
                catch
                {
                    // el rastro nunca deshace el cambio
                }
            }
        }

        private static string QuienLoHace(string usuario) => string.IsNullOrWhiteSpace(usuario) ? string.Empty : $" ({usuario.Trim()})";

        private static ResultadoCircuito<CambioDecisionEnvioDTO> OtraSesion(int id)
            => Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.NO_ADMITE_DECISION,
                $"Lo decidido sobre el envío {id} ha cambiado mientras tanto: vuelva a cargar la lista.");

        private static ResultadoCircuito<CambioDecisionEnvioDTO> DeReenvio(ResultadoReenvio r)
        {
            switch (r.Tipo)
            {
                case TipoResultadoReenvio.NoEncontrado:
                    return Error(TipoResultadoCircuito.NoEncontrado, null, r.Mensaje);
                case TipoResultadoReenvio.Conflicto:
                    return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.NO_ADMITE_DECISION, r.Mensaje);
                default:
                    return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.PETICION_INVALIDA, r.Mensaje);
            }
        }

        private static ResultadoCircuito<CambioDecisionEnvioDTO> Error(TipoResultadoCircuito tipo, string codigo, string mensaje)
            => ResultadoCircuito<CambioDecisionEnvioDTO>.Error(tipo, codigo, mensaje);
    }
}
