using System;
using System.Security.Claims;

namespace NestoAPI.Infraestructure.Seguridad
{
    /// <summary>
    /// Valida si un usuario tiene acceso a recursos de un cliente específico.
    /// </summary>
    public static class ValidadorAccesoCliente
    {
        /// <summary>
        /// Resultado de la validación de acceso.
        /// </summary>
        public class ResultadoValidacion
        {
            public bool Autorizado { get; set; }
            public string Motivo { get; set; }

            public static ResultadoValidacion Permitido(string motivo = null) =>
                new ResultadoValidacion { Autorizado = true, Motivo = motivo };

            public static ResultadoValidacion Denegado(string motivo) =>
                new ResultadoValidacion { Autorizado = false, Motivo = motivo };
        }

        /// <summary>
        /// Un cliente de la tienda online (TiendasNuevaVision: JWT con claim "cliente" con valor). Empleados (Nesto) y vendedores
        /// (NestoApp) no lo llevan. Para cerrar a los clientes los endpoints internos sin tocar los permisos de los demás.
        /// </summary>
        public static bool EsClienteTienda(System.Security.Principal.IPrincipal usuario)
            => !string.IsNullOrWhiteSpace((usuario?.Identity as ClaimsIdentity)?.FindFirst("cliente")?.Value);

        /// <summary>
        /// NestoAPI#190 (01/12/26): ¿puede quien llama ver un pedido de <paramref name="clienteDelPedido"/>? Un cliente de la tienda
        /// (token con claim "cliente") solo los suyos; empleados y vendedores, como siempre (esta regla no les cambia nada).
        /// Antes, GET api/PedidosVenta?empresa&numero devolvía cualquier pedido a cualquier token válido.
        /// </summary>
        public static bool PuedeVerPedidoDe(System.Security.Principal.IPrincipal usuario, string clienteDelPedido)
            => PuedeVerDatosDeCliente(usuario, clienteDelPedido);

        /// <summary>
        /// NestoAPI#190 (01/12/26): ¿puede quien llama ver los datos de <paramref name="cliente"/> (su plantilla, sus direcciones,
        /// sus pedidos)? Un cliente de la tienda, solo los de su cliente; empleados, vendedores y llamadas sin token, como siempre.
        /// </summary>
        public static bool PuedeVerDatosDeCliente(System.Security.Principal.IPrincipal usuario, string cliente)
        {
            if (!EsClienteTienda(usuario))
            {
                return true;
            }
            string suyo = (usuario.Identity as ClaimsIdentity)?.FindFirst("cliente")?.Value?.Trim();
            return !string.IsNullOrWhiteSpace(cliente)
                && string.Equals(suyo, cliente.Trim(), System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// NestoAPI#190 (01/12/26): mensaje del 403 de una acción interna (listados, guardar, borrar, autorizar, documentos…)
        /// pedida con un token de cliente de la tienda. Lo pone <see cref="CerradoAClientesTiendaAttribute"/>.
        /// </summary>
        public const string MENSAJE_OPERACION_INTERNA = "Esta operación no está disponible para clientes de la tienda. " +
            "Si necesita algo de un pedido, póngase en contacto con nosotros.";

        /// <summary>NestoAPI#190 (01/12/26): mensaje del 403 cuando un cliente de la tienda pide los datos de otro cliente.</summary>
        public const string MENSAJE_OTRO_CLIENTE = "Solo puede consultar los datos de su propio cliente.";

        /// <summary>Mensaje del 403 de un endpoint interno pedido con un token de cliente de la tienda.</summary>
        public const string MENSAJE_SOLO_INTERNO = "Esta consulta no está disponible para clientes de la tienda.";

        /// <summary>
        /// Valida si el usuario puede acceder a recursos del cliente especificado.
        ///
        /// Reglas de acceso:
        /// 1. Empleados (IsEmployee = "true"): acceso total
        /// 2. Clientes (claim "cliente"): solo a sus propios recursos
        /// 3. Vendedores (IsVendedor = "true"): con esta sobrecarga (sin comprobador), denegado. Para dejarles sus
        ///    clientes, la sobrecarga con <c>clienteDelVendedor</c>.
        /// 4. Otros: denegado
        /// </summary>
        /// <param name="identity">Identidad del usuario autenticado</param>
        /// <param name="clienteSolicitado">Código del cliente al que se quiere acceder</param>
        /// <returns>Resultado indicando si está autorizado y el motivo</returns>
        public static ResultadoValidacion ValidarAcceso(ClaimsIdentity identity, string clienteSolicitado)
            => ValidarAcceso(identity, clienteSolicitado, null);

        /// <summary>
        /// Como <see cref="ValidarAcceso(ClaimsIdentity, string)"/>, pero un vendedor de NestoApp (IsVendedor = "true" y claim
        /// "Vendedor" con su código) accede a un cliente si <paramref name="clienteDelVendedor"/>(vendedor, cliente) es true (la
        /// regla está en <see cref="ClientesDelVendedor"/>). Sin comprobador (null), el vendedor queda denegado como siempre.
        /// </summary>
        public static ResultadoValidacion ValidarAcceso(ClaimsIdentity identity, string clienteSolicitado,
            Func<string, string, bool> clienteDelVendedor)
        {
            if (identity == null)
            {
                return ResultadoValidacion.Denegado("Usuario no autenticado");
            }

            if (string.IsNullOrWhiteSpace(clienteSolicitado))
            {
                return ResultadoValidacion.Denegado("Cliente no especificado");
            }

            // 1. Empleados (Nesto WPF via Windows Auth): acceso total
            var isEmployee = identity.FindFirst("IsEmployee")?.Value;
            if (isEmployee == "true")
            {
                return ResultadoValidacion.Permitido("Empleado autorizado");
            }

            // 2. Clientes (TiendasNuevaVision): solo sus propios recursos
            var clienteClaim = identity.FindFirst("cliente")?.Value;
            if (!string.IsNullOrEmpty(clienteClaim))
            {
                if (clienteClaim.Trim() == clienteSolicitado.Trim())
                {
                    return ResultadoValidacion.Permitido("Cliente accediendo a sus propios recursos");
                }
                return ResultadoValidacion.Denegado("Cliente no puede acceder a recursos de otro cliente");
            }

            // 3. Vendedores (NestoApp): solo sus clientes, si quien llama sabe comprobarlo
            var isVendedor = identity.FindFirst("IsVendedor")?.Value;
            if (isVendedor == "true")
            {
                var vendedor = identity.FindFirst("Vendedor")?.Value?.Trim();
                if (clienteDelVendedor == null)
                {
                    return ResultadoValidacion.Denegado(
                        $"Vendedor {vendedor}: acceso a clientes no implementado. " +
                        "FUTURO: verificar que el cliente esté asignado al vendedor");
                }
                if (string.IsNullOrEmpty(vendedor))
                {
                    return ResultadoValidacion.Denegado("Vendedor sin código de vendedor en el token");
                }
                return clienteDelVendedor(vendedor, clienteSolicitado.Trim())
                    ? ResultadoValidacion.Permitido("Vendedor accediendo a un cliente suyo")
                    : ResultadoValidacion.Denegado($"Vendedor {vendedor}: el cliente {clienteSolicitado.Trim()} no es suyo");
            }

            // 4. Cualquier otro caso: denegado
            return ResultadoValidacion.Denegado("Usuario sin permisos suficientes");
        }
    }
}
