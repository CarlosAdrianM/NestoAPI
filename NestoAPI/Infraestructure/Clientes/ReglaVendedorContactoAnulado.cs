using NestoAPI.Models;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Sugerencia 1691 de Manuel (Carlos 15/12/26): un contacto que se ANULA (pasa a <see cref="Constantes.Clientes.Estados.NULO"/>) se
    /// queda en el vendedor genérico <see cref="Constantes.Vendedores.VENDEDOR_GENERAL"/>, mande lo que mande quien lo guarda. Antes se
    /// quedaba a nombre de su vendedor, que seguía «teniéndolo» en sus listas y en el correo «Cambio de Vendedor» nunca salía.
    /// <para>UNA regla pura para todos los caminos de la API que anulan (PUT api/Clientes/ClienteComercial y «Dejar de visitar» con
    /// «pasar a nulo»); Nesto viejo, que escribe directo en la tabla, lo hace el disparador trgClientesUpd
    /// (Scripts/Sugerencia1691_trgClientesUpd_NuloAlGenerico.sql).</para>
    /// <list type="bullet">
    /// <item>Solo al PASAR a nulo: un contacto que ya era nulo y se guarda sin cambiar de estado conserva su vendedor.</item>
    /// <item>Al recuperarlo (de nulo a otro estado) manda lo que elige el usuario, como siempre.</item>
    /// <item>Las filas de vendedor por grupo de producto (peluquería, VendedoresClienteGrupoProducto) del contacto también pasan a NV
    /// (Manuel 15/12/26: «sí, todos a NV»); solo el vendedor, el estado de la fila no, y no se crea ninguna fila que no exista.</item>
    /// <item>Los otros estados negativos no entran (solo existe el -1 en la práctica).</item>
    /// </list>
    /// </summary>
    public static class ReglaVendedorContactoAnulado
    {
        /// <summary>¿El guardado anula el contacto? (estado nuevo nulo y el anterior no lo era; sin estado nuevo, no).</summary>
        public static bool SeAnula(short? estadoAnterior, short? estadoNuevo)
        {
            return estadoNuevo == Constantes.Clientes.Estados.NULO && estadoAnterior != Constantes.Clientes.Estados.NULO;
        }

        /// <summary>
        /// El vendedor con el que se queda el contacto: el genérico si se anula; si no, el que pide quien guarda (tal cual, también null
        /// = «no lo toco»).
        /// </summary>
        public static string VendedorQueQueda(short? estadoAnterior, short? estadoNuevo, string vendedorPedido)
        {
            return SeAnula(estadoAnterior, estadoNuevo) ? Constantes.Vendedores.VENDEDOR_GENERAL : vendedorPedido;
        }

        /// <summary>
        /// Si se anula, las filas de grupo de producto del contacto que no estén ya en el genérico pasan a él (solo el vendedor; el usuario
        /// de auditoría, si viene). Sin anulación, no toca nada. Devuelve cuántas ha cambiado.
        /// </summary>
        public static int AplicarAGrupos(short? estadoAnterior, short? estadoNuevo, IEnumerable<VendedorClienteGrupoProducto> filas, string usuario)
        {
            if (!SeAnula(estadoAnterior, estadoNuevo) || filas == null)
            {
                return 0;
            }
            int cambiadas = 0;
            foreach (VendedorClienteGrupoProducto fila in filas)
            {
                if (fila == null || fila.Vendedor?.Trim() == Constantes.Vendedores.VENDEDOR_GENERAL)
                {
                    continue;
                }
                fila.Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
                if (!string.IsNullOrWhiteSpace(usuario))
                {
                    fila.Usuario = usuario;
                }
                cambiadas++;
            }
            return cambiadas;
        }
    }
}
