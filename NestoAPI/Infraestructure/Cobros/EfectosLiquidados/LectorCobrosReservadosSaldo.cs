using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>
    /// A5 (Carlos 11/12/26): las reservas VIVAS de unos clientes, en UNA consulta, para que el picking (saldo a favor) y el extracto
    /// del cliente sepan qué cobros están reservados a un efecto. Sin la tabla, ninguna (todo como hoy). Nunca lanza.
    /// </summary>
    public static class LectorCobrosReservadosSaldo
    {
        /// <summary>
        /// Sin la tabla devuelve un conjunto vacío con las mismas columnas (no un error: la tabla que falta no se resuelve hasta ejecutar
        /// la rama, y esa no se ejecuta). {0} = la lista de parámetros de los clientes (la BD no tiene STRING_SPLIT).
        /// </summary>
        internal const string SQL = SQL_VIVAS + " AND Cliente IN ({0})";

        /// <summary>Todas las reservas vivas, sean de quien sean (son pocas).</summary>
        internal const string SQL_VIVAS = @"
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NULL
    SELECT CAST('' AS varchar(3)) AS Empresa, CAST('' AS varchar(10)) AS Cliente, CAST(0 AS int) AS NumOrdenCobro,
           CAST('' AS varchar(20)) AS Documento, CAST('' AS varchar(40)) AS Referencia WHERE 1 = 0
ELSE
    SELECT RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, NumOrdenCobro, RTRIM(Documento) AS Documento,
           RTRIM(Documento) + CASE WHEN RTRIM(Efecto) = '' THEN '' ELSE '/' + RTRIM(Efecto) END AS Referencia
    FROM dbo.CobrosReservados
    WHERE Estado IN ('Reservado', 'Avisado')";

        internal static string Sql(int clientes) => string.Format(SQL, string.Join(", ", Enumerable.Range(0, clientes).Select(i => "@c" + i)));

        public static List<CobroReservadoSaldo> Leer(NVEntities db, IEnumerable<string> clientes)
        {
            List<string> lista = (clientes ?? Enumerable.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (db == null || lista.Count == 0 || lista.Count > 200)
            {
                return new List<CobroReservadoSaldo>();
            }
            try
            {
                return db.Database.SqlQuery<CobroReservadoSaldo>(Sql(lista.Count), lista.Select((c, i) => (object)new SqlParameter("@c" + i, c)).ToArray()).ToList();
            }
            catch (Exception ex)
            {
                try
                {
                    ElmahHelper.Log(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se han podido leer los cobros reservados de {string.Join(", ", lista.Take(5))}: {ex.Message}", ex));
                }
                catch (Exception)
                {
                    // Nunca lanza
                }
                return new List<CobroReservadoSaldo>();
            }
        }
    }
}
