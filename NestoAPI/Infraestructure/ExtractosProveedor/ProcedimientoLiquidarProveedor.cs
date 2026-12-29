using NestoAPI.Infraestructure.Contabilidad;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosProveedor
{
    /// <summary>
    /// NestoAPI#939: el ÚNICO sitio de la API que llama a prdLiquidarProv (liquidar dos movimientos del extracto de un proveedor). Siempre
    /// dentro de la transacción de quien llama. Varios rechazos del procedimiento van con severidad 1 y NO llegan como excepción (solo se notan
    /// en su −1), así que aquí se mira el valor devuelto y que la transacción siga viva: si algo no va bien, lanza.
    /// Con movimientos de tipo 0 o 1 el procedimiento contabiliza además un asiento _LIQ sin usuario: quien llama no debe pasárselos.
    /// </summary>
    internal static class ProcedimientoLiquidarProveedor
    {
        internal const string SQL = "EXEC @Resultado = prdLiquidarProv @Empresa, @Origen, @Destino; SET @Transacciones = @@TRANCOUNT;";

        internal static async Task Liquidar(DbContext db, string empresa, int origen, int destino)
        {
            if (db.Database.CurrentTransaction == null)
            {
                throw new InvalidOperationException("prdLiquidarProv solo se llama dentro de una transacción.");
            }
            string operacion = $"Liquidar el movimiento {origen} con el {destino} del extracto del proveedor";
            var resultado = new SqlParameter("@Resultado", SqlDbType.Int) { Direction = ParameterDirection.Output };
            var transacciones = new SqlParameter("@Transacciones", SqlDbType.Int) { Direction = ParameterDirection.Output };
            try
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL, resultado, transacciones,
                    new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = empresa },
                    new SqlParameter("@Origen", SqlDbType.Int) { Value = origen },
                    new SqlParameter("@Destino", SqlDbType.Int) { Value = destino }).ConfigureAwait(false);
            }
            catch (SqlException ex)
            {
                // El motivo de verdad, sin el ruido del recuento de transacciones; dentro va la original (el reintento por interbloqueo la busca)
                throw new Exception($"{operacion}: " + ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(
                    ex.Errors.Cast<SqlError>().Select(e => new KeyValuePair<int, string>(e.Number, e.Message))), ex);
            }
            if (!(transacciones.Value is int vivas) || vivas <= 0)
            {
                throw new TransaccionPerdidaException(operacion, "@@TRANCOUNT = 0");
            }
            if (!(resultado.Value is int r) || r != 0)
            {
                throw new InvalidOperationException($"{operacion}: el procedimiento no la ha hecho (resultado {resultado.Value}).");
            }
        }
    }
}
