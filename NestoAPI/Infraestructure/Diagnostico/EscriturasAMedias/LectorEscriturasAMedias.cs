using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Transactions;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    /// <summary>Una escritura a medias apuntada en ELMAH (sin el detalle: ábrase en ELMAH por su Id).</summary>
    public class EscrituraAMediasDTO
    {
        public Guid ErrorId { get; set; }
        public DateTime FechaUtc { get; set; }
        public string Usuario { get; set; }
        public string Mensaje { get; set; }
    }

    public interface ILectorEscriturasAMedias
    {
        List<EscrituraAMediasDTO> Leer(DateTime desdeUtc, int maximo);
    }

    /// <summary>
    /// Incidencia 1629: las entradas «[Escritura a medias]» de ELMAH. UNA consulta acotada por el índice de ELMAH (Application + TimeUtc) y el
    /// Type propio, NOLOCK y fuera de la transacción ambiente (es diagnóstico). Solo lectura.
    /// </summary>
    public class LectorEscriturasAMediasSql : ILectorEscriturasAMedias
    {
        internal const string APLICACION = "NestoAPI";

        internal const string SQL = "SELECT TOP (@maximo) ErrorId, TimeUtc AS FechaUtc, [User] AS Usuario, Message AS Mensaje " +
            "FROM dbo.ELMAH_Error WITH (NOLOCK) WHERE Application = @aplicacion AND TimeUtc >= @desde AND Type = @tipo ORDER BY TimeUtc DESC";

        public List<EscrituraAMediasDTO> Leer(DateTime desdeUtc, int maximo)
        {
            using (var sinTransaccion = new TransactionScope(TransactionScopeOption.Suppress))
            using (NVEntities db = new NVEntities())
            {
                db.Database.CommandTimeout = 15;
                List<EscrituraAMediasDTO> filas = db.Database.SqlQuery<EscrituraAMediasDTO>(SQL,
                    new SqlParameter("@maximo", SqlDbType.Int) { Value = maximo },
                    new SqlParameter("@aplicacion", SqlDbType.NVarChar, 60) { Value = APLICACION },
                    new SqlParameter("@desde", SqlDbType.DateTime) { Value = desdeUtc },
                    new SqlParameter("@tipo", SqlDbType.NVarChar, 100) { Value = ReglaEscrituraAMedias.TIPO_ELMAH }).ToList();
                sinTransaccion.Complete();
                return filas;
            }
        }
    }
}
