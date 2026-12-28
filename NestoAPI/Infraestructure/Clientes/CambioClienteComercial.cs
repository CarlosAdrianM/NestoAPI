using NestoAPI.Models;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// EL camino por el que la ficha comercial cambia el estado, el vendedor y el país de un contacto (y por tanto EL camino de anularlo):
    /// aplicar los cambios, los vendedores por grupo, guardar y anotar el motivo. Lo usan el PUT de ClienteComercial (a mano) y el job de
    /// las anulaciones pendientes (Carlos 28/12/26). Los permisos, la copia vieja y la <see cref="GuardiaAnulacionCliente"/> son de quien llama.
    /// </summary>
    internal static class CambioClienteComercial
    {
        /// <summary>Lo que lance SaveChanges sale tal cual. <paramref name="clienteDB"/> tiene que estar seguida por <paramref name="db"/>.</summary>
        internal static async Task AplicarYGuardarAsync(NVEntities db, Cliente clienteDB, ClienteDTO cliente, string usuarioAuditoria)
        {
            short? estadoAnterior = clienteDB.Estado;
            Aplicar(clienteDB, cliente, usuarioAuditoria);

            // Nesto#644 (15): ya no se marca toda la fila como modificada (db.Entry(...).State = Modified escribía TODAS las
            // columnas con lo leído y pisaba lo que otro cambiara entre medias): la entidad está seguida y EF solo escribe lo cambiado.

            // Carlos 02/03/17: gestionamos el vendedor por grupo de producto
            // Sugerencia 1691: al anular, también las filas de peluquería del contacto a NV (sin crear ninguna)
            GestorComisiones.ActualizarVendedorClienteGrupoProducto(db, clienteDB, cliente, usuarioAuditoria,
                ReglaVendedorContactoAnulado.SeAnula(estadoAnterior, cliente.estado));

            _ = await db.SaveChangesAsync().ConfigureAwait(false);

            // NestoAPI#716: el trigger acaba de apuntar el cambio en SeguimientoCambiosEstadoCliente; le ponemos el porqué.
            if (clienteDB.Estado.HasValue && clienteDB.Estado != estadoAnterior)
            {
                _ = RegistroMotivoCambioEstado.Anotar(db, clienteDB.Empresa, clienteDB.Nº_Cliente, clienteDB.Contacto, clienteDB.Estado.Value,
                    cliente.motivoCambioEstado, cliente.comentarioCambioEstado, usuarioAuditoria);
            }
        }

        /// <summary>
        /// NestoAPI#393: cambios que aplica el PUT de ClienteComercial (Vendedores → Clientes).
        /// El ESTADO se actualiza con independencia del vendedor — antes su asignación vivía
        /// DENTRO del if del cambio de vendedor, y cambiar solo el estado se descartaba EN
        /// SILENCIO (204 + "guardado correctamente" en Nesto, pero sin cambiar nada).
        /// Pura y estática para testear sin BD.
        /// </summary>
        /// <param name="usuarioAuditoria">Nesto#644 (15): el del token (<see cref="UsuarioAuditoriaHelper.Resolver"/>); null = el del DTO.</param>
        internal static void Aplicar(Cliente clienteDB, ClienteDTO cliente, string usuarioAuditoria)
        {
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(string.IsNullOrWhiteSpace(usuarioAuditoria) ? cliente.usuario : usuarioAuditoria);
            short? estadoAnterior = clienteDB.Estado;
            // estado es nullable en el DTO: un llamante que no lo envíe no debe machacarlo
            if (cliente.estado != null && clienteDB.Estado != cliente.estado)
            {
                clienteDB.Estado = cliente.estado;
                clienteDB.Usuario = usuario;
            }

            // Sugerencia 1691: al anular el contacto, el vendedor genérico, mande lo que mande el DTO (también si la ficha no tenía vendedor)
            bool seAnula = ReglaVendedorContactoAnulado.SeAnula(estadoAnterior, cliente.estado);
            string vendedorNuevo = ReglaVendedorContactoAnulado.VendedorQueQueda(estadoAnterior, cliente.estado, cliente.vendedor);
            if ((clienteDB.Vendedor != null || seAnula) && vendedorNuevo != null && clienteDB.Vendedor?.Trim() != vendedorNuevo.Trim())
            {
                clienteDB.Vendedor = vendedorNuevo;
                clienteDB.Usuario = usuario;
            }

            // Nesto#429: país fiscal desde la ficha comercial. Null o vacío = no tocar (el Nesto y la
            // NestoApp que aún no lo mandan no deben dejarlo en blanco).
            if (!string.IsNullOrWhiteSpace(cliente.pais)
                && !string.Equals(clienteDB.Pais?.Trim(), cliente.pais.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                clienteDB.Pais = cliente.pais.Trim().ToUpperInvariant();
                clienteDB.Usuario = usuario;
            }
        }
    }
}
