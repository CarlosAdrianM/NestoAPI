using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System.Net;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Infraestructure
{
    /// <summary>
    /// Quién guarda ofertas (decisión de Carlos, 02/12/26): crear, modificar y borrar ofertas solo Compras y Dirección (e Informática,
    /// como en el resto del repositorio, para probar). UN ÚNICO PUNTO para todo lo de ofertas: la casilla «Acumulable con precio
    /// especial» (#589) y el guardado de las ofertas de producto, de familia, combinadas y escalonadas (pantalla de Ofertas de Nesto).
    /// Los GET siguen abiertos como siempre.
    /// </summary>
    public static class PermisoOfertas
    {
        public const string MENSAJE_SIN_PERMISO = "Las ofertas solo las pueden crear o cambiar Compras y Dirección.";

        public static bool PuedeGuardar(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        /// <summary>null si puede; si no, el 403 con <see cref="MENSAJE_SIN_PERMISO"/> para devolver tal cual desde el controlador.</summary>
        public static IHttpActionResult Comprobar(ApiController controlador)
            => PuedeGuardar(controlador?.User)
                ? null
                : new NegotiatedContentResult<string>(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO, controlador);
    }
}
