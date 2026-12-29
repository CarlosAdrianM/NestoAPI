using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Contabilidad.Diario
{
    /// <summary>
    /// Nesto#669 (Carlos 29/12/26): la ventana «Diario» es de momento SOLO para quien tenga en ParametrosUsuario su fila PROPIA de
    /// <see cref="CLAVE"/> = «1» (Scripts/Nesto669_DiarioContable_Permiso.sql). Ni Dirección ni Informática la ven por el grupo, y la fila
    /// «(defecto)» no da permiso a nadie. Cuando se abra a Administración, Dirección e Informática, se cambia aquí.
    /// </summary>
    public static class PermisoDiarioContable
    {
        public const string CLAVE = Constantes.ParametrosUsuario.CONTABILIDAD_USAR_DIARIO;
        public const string MENSAJE_SIN_PERMISO = "Todavía no tiene acceso a la ventana de Diario.";

        public static bool PuedeUsar(IPrincipal usuario, Func<string, string> leerParametroPropio)
        {
            if (usuario?.Identity == null || !usuario.Identity.IsAuthenticated || string.IsNullOrWhiteSpace(usuario.Identity.Name)
                || ValidadorAccesoCliente.EsClienteTienda(usuario))
            {
                return false;
            }
            string nombre = usuario.Identity.Name;
            return leerParametroPropio(nombre.Substring(nombre.LastIndexOf('\\') + 1).Trim())?.Trim() == "1";
        }

        public static string LeerParametroPropio(string usuario)
            => ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, CLAVE);
    }
}
