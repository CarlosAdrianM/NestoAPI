using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Carlos 04/12/26 («Bloquearlo»), el hueco que quedó tras <see cref="TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado"/>:
    /// el reembolso de un envío se contabiliza (o se deja pendiente para la entrega, #742) SOLO en el camino normal de tramitar
    /// (POST …/Tramitar, …/ConfirmarTramitacion, TramitarTodos: <c>ReembolsoAlTramitarAsync</c>). Si el Estado pasa de sin tramitar
    /// (&lt; <see cref="Constantes.Agencias.ESTADO_TRAMITADO"/>) a tramitado o más por el PUT de EnviosAgencias o por «Modificar datos», el
    /// reembolso no se contabiliza nunca (y «Modificar datos» tampoco lo hace después, porque mira el estado ANTERIOR). Con reembolso, no
    /// se deja: 400 de usted y no se guarda nada.
    /// <para>No aplica al reparto propio (agencia 14): su reembolso no se contabiliza al tramitar sino al entregar, contra la caja del
    /// repartidor (<see cref="MomentosContabilizarReembolso"/>), así que el salto no le quita nada que el camino normal le diera.</para>
    /// </summary>
    public static class ReglaTramitarAManoConReembolso
    {
        /// <summary>Null si se puede; si no, el motivo de usted.</summary>
        public static string Motivo(int numeroEnvio, short estadoAnterior, short estadoNuevo, decimal reembolso, int agencia)
        {
            bool pasaATramitado = estadoAnterior < Constantes.Agencias.ESTADO_TRAMITADO && estadoNuevo >= Constantes.Agencias.ESTADO_TRAMITADO;
            if (!pasaATramitado || reembolso <= 0m || MomentosContabilizarReembolso.De(agencia) != MomentoContabilizarReembolso.AlTramitar)
            {
                return null;
            }
            return $"El envío {numeroEnvio} lleva un reembolso de {reembolso.ToString("N2", new System.Globalization.CultureInfo("es-ES"))} €: " +
                "no se puede pasar a tramitado cambiando el estado a mano, porque así el reembolso no se contabiliza nunca. " +
                "Tramítelo por el camino normal (Tramitar) para que se contabilice.";
        }
    }
}
