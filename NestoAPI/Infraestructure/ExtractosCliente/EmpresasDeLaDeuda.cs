using NestoAPI.Models;
using System;
using System.Linq;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>
    /// Decisión de Carlos (11/12/26): la deuda de un cliente (lo pendiente de su extracto: impagados, cartera vencida, saldos a favor)
    /// se mira SOLO en las empresas 1 y 3, y la 3 (la empresa espejo) cuenta igual que la 1: la ficha del cliente es la de la 1 aunque el
    /// pedido o la factura sean de la 3. Lo que quede pendiente en cualquier otra empresa (apuntes viejos de la 4, por ejemplo) NO cuenta
    /// nunca. UNA regla para todos los sitios (LINQ con <see cref="Todas"/>, SQL con <see cref="SQL_LISTA"/>, en memoria con
    /// <see cref="Cuenta"/>). La tabla sitio → qué hace está en docs/claude/facturacion-contabilidad.md.
    /// </summary>
    public static class EmpresasDeLaDeuda
    {
        /// <summary>Las empresas cuya deuda es deuda del cliente: la 1 y su espejo, la 3. Para LINQ: <c>EmpresasDeLaDeuda.Todas.Contains(e.Empresa)</c>.</summary>
        public static readonly string[] Todas =
        {
            Constantes.Empresas.EMPRESA_POR_DEFECTO,
            Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO
        };

        /// <summary>Para SQL: <c>e.Empresa IN (" + SQL_LISTA + ")</c> → <c>'1', '3'</c>.</summary>
        public const string SQL_LISTA = "'" + Constantes.Empresas.EMPRESA_POR_DEFECTO + "', '" + Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO + "'";

        /// <summary>¿Cuenta lo pendiente de esa empresa como deuda del cliente? (Recorta el relleno del char de la BD.)</summary>
        public static bool Cuenta(string empresa)
        {
            string limpia = empresa?.Trim();
            return !string.IsNullOrEmpty(limpia) && Todas.Contains(limpia, StringComparer.Ordinal);
        }

        /// <summary>
        /// Las empresas en las que se mira la deuda dada la empresa de entrada (la del pedido, la de la ficha, la del job): si es la 1 o
        /// la 3, las dos; si es otra (no debería), solo esa, para no mezclar la deuda de una empresa ajena con la de la 1.
        /// </summary>
        public static string[] QueCuentan(string empresa)
        {
            string limpia = empresa?.Trim();
            if (string.IsNullOrEmpty(limpia) || Cuenta(limpia))
            {
                return Todas.ToArray();
            }
            return new[] { limpia };
        }
    }
}
