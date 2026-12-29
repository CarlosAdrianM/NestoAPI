using NestoAPI.Controllers;
using NestoAPI.Models;
using System;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Seguridad
{
    /// <summary>
    /// El núcleo de los permisos de una ventana que solo ve quien tiene en ParametrosUsuario su fila PROPIA de la clave = «1»: el grupo no da
    /// acceso (ni Dirección ni Informática) y la fila «(defecto)» tampoco. Lo usan el Diario (Nesto#669) y «Factura de proveedor» (Nesto#660).
    /// </summary>
    public static class PermisoPorFilaPropia
    {
        /// <param name="leerFilaPropia">Del usuario SIN dominio al valor de su fila (null si no tiene).</param>
        public static bool Tiene(IPrincipal usuario, Func<string, string> leerFilaPropia)
        {
            if (usuario?.Identity == null || !usuario.Identity.IsAuthenticated || string.IsNullOrWhiteSpace(usuario.Identity.Name)
                || ValidadorAccesoCliente.EsClienteTienda(usuario))
            {
                return false;
            }
            string nombre = usuario.Identity.Name;
            return leerFilaPropia(nombre.Substring(nombre.LastIndexOf('\\') + 1).Trim())?.Trim() == "1";
        }

        public static string Leer(string usuario, string clave)
            => ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, clave);
    }
}
