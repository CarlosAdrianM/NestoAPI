using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Calidad
{
    /// <summary>
    /// Carlos 11/12/26: los clientes que NO cuentan para el KPI ni para la calidad (pedido perfecto, indicadores de Almacén, tablero, correo
    /// semanal y candidatas a encuesta). Hoy solo El Edén (<see cref="Constantes.ClientesEspeciales.EL_EDEN"/>): sus pedidos no son de un
    /// cliente de verdad y ya se salta todas las validaciones. UN solo punto: el predicado para C# y el filtro para SQL salen de aquí.
    /// </summary>
    public static class ReglaClientesFueraDeCalidad
    {
        /// <summary>El cliente de El Edén.</summary>
        public const string EL_EDEN = Constantes.ClientesEspeciales.EL_EDEN;

        /// <summary>True si los pedidos de ese cliente no cuentan para la calidad (espacios de relleno de la BD ignorados).</summary>
        public static bool Excluido(string cliente) =>
            !string.IsNullOrWhiteSpace(cliente) && string.Equals(cliente.Trim(), EL_EDEN, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// La misma lista para SQL, para «col NOT IN (" + SQL_LISTA + ")» dentro de las consultas que ya había (sin consultas nuevas). Las
        /// columnas de cliente son char con relleno: SQL Server ignora los espacios finales al comparar, sin RTRIM (el índice sirve).
        /// </summary>
        public const string SQL_LISTA = "'" + EL_EDEN + "'";
    }
}
