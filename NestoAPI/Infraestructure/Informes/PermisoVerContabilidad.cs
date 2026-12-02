using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Informes
{
    /// <summary>
    /// Carlos 02/12/26: la cuenta de explotación por sedes, «con los mismos permisos que el balance»: en Nesto el balance lo ven Dirección y
    /// UN usuario concreto (Alfredo, que no es de Dirección ni de Administración: Tiendas, Facturación, Comerciales y Almacén). Así que:
    /// los grupos Dirección e Informática, MÁS quien tenga en ParametrosUsuario su fila PROPIA de <see cref="CLAVE"/> = «1» (como
    /// <c>PermitirFacturarLoServido</c>: la fila «(defecto)» no da permiso a nadie y leer no crea filas). Administración ya no lo ve.
    /// Lo concede Scripts/Informes_VerContabilidad_Permiso.sql. Es una clave de permiso (<c>ReglaCambioParametroUsuario.CLAVES_PERMISO</c>):
    /// solo Dirección o Informática la pueden cambiar por la API.
    /// </summary>
    public static class PermisoVerContabilidad
    {
        public const string CLAVE = Constantes.ParametrosUsuario.INFORMES_VER_CONTABILIDAD;

        public const string MENSAJE_SIN_PERMISO = "La cuenta de explotación por sedes solo la puede ver Dirección.";

        /// <summary>Caché corta de la fila propia (el botón de Nesto pregunta y luego pide el informe): 2 minutos por usuario.</summary>
        internal static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(2);

        private static readonly ConcurrentDictionary<string, (bool Tiene, DateTime Hasta)> cache =
            new ConcurrentDictionary<string, (bool, DateTime)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// LA REGLA (pura): usuario de la casa (nunca un cliente de la tienda) de Dirección o Informática (las dos grafías), o con su fila
        /// propia del permiso. <paramref name="tienePermisoPropio"/> solo se llama si no basta el grupo.
        /// </summary>
        public static bool PuedeVer(IPrincipal usuario, Func<string, bool> tienePermisoPropio)
        {
            if (usuario?.Identity == null || !usuario.Identity.IsAuthenticated || ValidadorAccesoCliente.EsClienteTienda(usuario))
            {
                return false;
            }
            if (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                || usuario.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA))
            {
                return true;
            }
            string nombre = usuario.Identity.Name;
            return !string.IsNullOrWhiteSpace(nombre) && tienePermisoPropio != null && tienePermisoPropio(nombre);
        }

        /// <summary>
        /// La fila PROPIA del usuario (con o sin dominio) vale «1». Sin fila, «(defecto)» no cuenta. Con caché corta. Si la lectura falla,
        /// sin permiso (y no se guarda en la caché).
        /// </summary>
        public static bool TienePermisoPropio(string usuario) => TienePermisoPropio(usuario,
            u => ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, u, CLAVE), DateTime.Now);

        internal static bool TienePermisoPropio(string usuario, Func<string, string> leer, DateTime ahora)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return false;
            }
            string clave = usuario.Substring(usuario.LastIndexOf('\\') + 1).Trim();
            if (cache.TryGetValue(clave, out (bool Tiene, DateTime Hasta) guardado) && guardado.Hasta > ahora)
            {
                return guardado.Tiene;
            }
            bool tiene;
            try
            {
                tiene = EsActivo(leer(clave));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cuenta de explotación por sedes] No se ha podido leer el permiso {CLAVE} de {clave}: {ex.Message}", ex));
                return false;
            }
            cache[clave] = (tiene, ahora.Add(DURACION_CACHE));
            return tiene;
        }

        internal static bool EsActivo(string valor) => valor?.Trim() == "1";

        /// <summary>Para los tests.</summary>
        internal static void VaciarCache() => cache.Clear();
    }
}
