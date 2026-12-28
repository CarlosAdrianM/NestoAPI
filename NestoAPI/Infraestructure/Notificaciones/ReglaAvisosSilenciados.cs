using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Models;
using System;
using System.Linq;

namespace NestoAPI.Infraestructure.Notificaciones
{
    /// <summary>
    /// Novedad 1797 (Carlos 28/12/26): un empleado puede dejar de recibir un tipo de aviso de los que van a su grupo, sin tocar el grupo ni las
    /// listas de correo. Parámetro de usuario <see cref="PARAMETRO"/>, con los tipos separados por coma o punto y coma. Solo los de
    /// <see cref="TIPOS_SILENCIABLES"/> (cualquier otro se ignora) y nunca los que le llegan por su nombre.
    /// </summary>
    public static class ReglaAvisosSilenciados
    {
        public const string PARAMETRO = "Avisos.NoRecibir";

        /// <summary>Lista cerrada: solo avisos informativos que van a un grupo entero.</summary>
        public static readonly string[] TIPOS_SILENCIABLES =
        {
            AvisadorSinEtiqueta.TIPO_NOTIFICACION,
            AvisadorReposiciones.TIPO_NOTIFICACION,
            ReglaRecordatorioDiferenciasReposicion.TIPO_NOTIFICACION
        };

        public static bool EsSilenciable(string tipo)
            => !string.IsNullOrWhiteSpace(tipo) && TIPOS_SILENCIABLES.Contains(tipo.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>Si con ese valor del parámetro no quiere los de ese tipo.</summary>
        public static bool NoLoQuiere(string valor, string tipo)
            => EsSilenciable(tipo) && (valor ?? string.Empty).Split(',', ';').Any(t => string.Equals(t.Trim(), tipo.Trim(), StringComparison.OrdinalIgnoreCase));

        public static bool VaPorSuNombre(string usuario, NotificacionPushDTO notificacion)
            => notificacion?.PorSuNombre != null && notificacion.PorSuNombre.Any(n => !string.IsNullOrWhiteSpace(n)
                && string.Equals(Nombre(n), Nombre(usuario), StringComparison.OrdinalIgnoreCase));

        /// <summary>Como está en ParametrosUsuario: la persona, sin dominio.</summary>
        public static string Nombre(string usuario) => UsuarioAuditoriaHelper.SinDominio(UsuarioAuditoriaHelper.Persona(usuario?.Trim()));
    }
}
