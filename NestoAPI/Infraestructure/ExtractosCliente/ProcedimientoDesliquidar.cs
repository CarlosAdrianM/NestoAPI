using NestoAPI.Models;
using System.Data;
using System.Data.SqlClient;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>
    /// Sugerencia 1714 (17/12/26): EL ÚNICO sitio de NestoAPI que lanza prdDesliquidar (regla de la casa: un call site por procedimiento).
    /// Lo usan la modificación del reembolso de un envío (<see cref="Agencias.ProcedimientosExtractoCliente.DesliquidarAsync"/>, que después
    /// recarga lo que EF tenga en memoria, como siempre) y «Desliquidar» del extracto (<see cref="ServicioDesliquidarEfectos"/>, que antes
    /// comprueba que el procedimiento no se pueda equivocar de liquidación: <see cref="ReglaDesliquidar"/>).
    ///
    /// Lo que hace el procedimiento (copia en los tests, DesliquidarLocalDbTests): busca UNA fila de LiquidacionesClientes por [Nº Orden] y,
    /// si no hay, por [Nº Orden Liq]; devuelve su importe a los dos pendientes; borra las filas de esa pareja (en los dos sentidos) y, si la
    /// fila tiene Asiento, TODO ese asiento de Contabilidad. Abre y confirma su propia transacción (anidada en la del llamante, si la hay).
    /// </summary>
    public static class ProcedimientoDesliquidar
    {
        internal const string SQL = "EXEC prdDesliquidar @Empresa, @NumOrden";

        public static Task<int> EjecutarAsync(NVEntities db, string empresa, int numOrden)
            => db.Database.ExecuteSqlCommandAsync(SQL,
                new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = empresa },
                new SqlParameter("@NumOrden", SqlDbType.Int) { Value = numOrden });
    }
}
