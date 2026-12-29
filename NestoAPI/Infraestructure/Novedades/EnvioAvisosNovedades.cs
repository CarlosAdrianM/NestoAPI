using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.Novedades;
using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Novedades
{
    /// <summary>
    /// Por dónde le llega un aviso de Novedades a cada persona (NestoAPI#936: estaba repetido en las menciones y en los
    /// recordatorios, y lo usan también los invitados). A quién se avisa lo decide <see cref="PrivacidadNovedades"/>.
    /// </summary>
    internal static class EnvioAvisosNovedades
    {
        /// <summary>A un mencionable (o invitado): NestoApp, push y buzón; Nesto, su campana.</summary>
        public static async Task AMencionable(IServicioNotificacionesPush notificaciones, MencionableDTO persona, NotificacionPushDTO notificacion)
        {
            if (string.Equals(persona.Aplicacion?.Trim(), Constantes.Aplicaciones.NESTO_APP, StringComparison.OrdinalIgnoreCase))
            {
                _ = await notificaciones.EnviarAUsuario(persona.Clave, Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
            }
            else
            {
                await notificaciones.GuardarEnBuzonDeUsuario(persona.Clave, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
            }
        }

        /// <summary>Al autor de una sugerencia, por el programa desde el que la hizo: Nesto o Ariadna, su campana; NestoApp, push.</summary>
        public static async Task AlAutor(IServicioNotificacionesPush notificaciones, string ambito, string sugeridaPor, string sugeridaNombre, NotificacionPushDTO notificacion)
        {
            ambito = ambito?.Trim();
            if (string.Equals(ambito, Constantes.Aplicaciones.NESTO_APP, StringComparison.OrdinalIgnoreCase))
            {
                // En la app los dispositivos van por el UserName, que es el nombre visible
                _ = await notificaciones.EnviarAUsuario(sugeridaNombre?.Trim(), Constantes.Aplicaciones.NESTO_APP, notificacion).ConfigureAwait(false);
            }
            else if (string.Equals(ambito, Constantes.Aplicaciones.ARIADNA, StringComparison.OrdinalIgnoreCase))
            {
                await notificaciones.GuardarEnBuzonDeUsuario(sugeridaNombre?.Trim(), Constantes.Aplicaciones.ARIADNA, notificacion).ConfigureAwait(false);
            }
            else
            {
                await notificaciones.GuardarEnBuzonDeUsuario(sugeridaPor?.Trim(), Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
            }
        }
    }
}
