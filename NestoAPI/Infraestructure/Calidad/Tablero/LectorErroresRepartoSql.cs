using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    /// <summary>
    /// NestoAPI#914 (23/12/26): lo que necesita <see cref="ReglaErroresReparto"/>, de solo lectura y con NOLOCK. Cada tabla es opcional: sin
    /// ella, su parte sale vacía. Las cajas solo se leen si en el periodo hay algún cobro repetido o «a cuenta» confirmado (casi nunca).
    /// </summary>
    public class LectorErroresRepartoSql
    {
        /// <summary>
        /// Los movimientos se buscan por FechaRegistro (tiene índice) y se filtran por FechaHora (la del aparato): lo hecho sin cobertura se
        /// registra después, y se admite hasta este número de días de retraso.
        /// </summary>
        internal const string DIAS_REGISTRO_TARDIO = "7";

        internal const string SQL_TABLAS = @"
SELECT CAST(CASE WHEN OBJECT_ID('dbo.RepartoBultosMovimientos', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Movimientos,
       CAST(CASE WHEN OBJECT_ID('dbo.RepartoJornadas', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Jornadas,
       CAST(CASE WHEN OBJECT_ID('dbo.CalidadEventos', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Senales,
       CAST(CASE WHEN OBJECT_ID('dbo.RepartoBultosPendientes', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS BultosPendientes";

        private const string PERIODO_MOVIMIENTOS = @"m.FechaRegistro >= DATEADD(day, -1, @desde) AND m.FechaRegistro < DATEADD(day, " + DIAS_REGISTRO_TARDIO + @", @hasta)
  AND m.FechaHora >= @desde AND m.FechaHora < @hasta";

        /// <summary>Quién ha repartido: ha cargado, recogido o entregado algún bulto (no quien descarga en el almacén).</summary>
        internal const string SQL_REPARTIDORES = @"
SELECT DISTINCT RTRIM(m.Usuario) AS Usuario
FROM dbo.RepartoBultosMovimientos m WITH (NOLOCK)
WHERE " + PERIODO_MOVIMIENTOS + @"
  AND m.Origen = '" + OrigenesMovimientoBulto.REPARTIDOR + @"' AND m.Tipo <> '" + TiposMovimientoBulto.DESCARGADO + "'";

        /// <summary>
        /// Los «Cargado» cuyo movimiento anterior del mismo bulto lo dejaba en la furgoneta de otro (Cargado o Recogido). El anterior, por
        /// IX_RepartoBultosMovimientos_Codigo (Codigo, FechaHora, Id).
        /// </summary>
        internal const string SQL_CARGAS_DE_OTRO = @"
SELECT m.FechaHora AS Fecha, RTRIM(m.Codigo) AS Codigo, ISNULL(m.Pedido, e.Pedido) AS Pedido, RTRIM(e.Cliente) AS Cliente,
       RTRIM(m.Usuario) AS CargadoPor, RTRIM(a.Usuario) AS LoLlevaba, a.FechaHora AS LoLlevabaDesde
FROM dbo.RepartoBultosMovimientos m WITH (NOLOCK)
CROSS APPLY (SELECT TOP 1 x.Tipo, x.Usuario, x.FechaHora
             FROM dbo.RepartoBultosMovimientos x WITH (NOLOCK)
             WHERE x.Codigo = m.Codigo AND (x.FechaHora < m.FechaHora OR (x.FechaHora = m.FechaHora AND x.Id < m.Id))
             ORDER BY x.FechaHora DESC, x.Id DESC) a
LEFT JOIN dbo.EnviosAgencia e WITH (NOLOCK) ON e.Numero = m.EnvioId
WHERE " + PERIODO_MOVIMIENTOS + @"
  AND m.Tipo = '" + TiposMovimientoBulto.CARGADO + @"'
  AND a.Tipo IN ('" + TiposMovimientoBulto.CARGADO + "', '" + TiposMovimientoBulto.RECOGIDO + @"') AND a.Usuario <> m.Usuario";

        internal const string SQL_SENALES = @"
SELECT c.Fecha, RTRIM(c.Tipo) AS Tipo, RTRIM(c.Usuario) AS Usuario, RTRIM(c.Imputado) AS Imputado, c.Pedido, RTRIM(c.Cliente) AS Cliente,
       RTRIM(c.Documento) AS Documento, c.Detalle, c.Importe
FROM dbo.CalidadEventos c WITH (NOLOCK)
WHERE c.Tipo IN ('" + TiposEventoCalidad.COBRO_DE_MAS_CONFIRMADO + "', '" + TiposEventoCalidad.COBRO_REPETIDO_CONFIRMADO + "', '"
            + TiposEventoCalidad.RECOGIDA_SIN_MARCAR + "', '" + TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA + @"')
  AND c.Fecha >= @desde AND c.Fecha < @hasta";

        internal const string SQL_BULTOS_DE_MENOS = @"
SELECT p.FechaEntrega AS Fecha, RTRIM(p.Codigo) AS Codigo, p.Pedido, RTRIM(p.Cliente) AS Cliente, RTRIM(p.SituacionAlEntregar) AS Situacion,
       RTRIM(p.Repartidor) AS Repartidor
FROM dbo.RepartoBultosPendientes p WITH (NOLOCK)
WHERE p.FechaEntrega >= @desde AND p.FechaEntrega < @hasta";

        /// <summary>También las que terminaron sin bultos: si se termina dos veces el mismo día, cuenta la última.</summary>
        internal const string SQL_JORNADAS = @"
SELECT j.FechaFin AS Fecha, RTRIM(j.Usuario) AS Repartidor, j.BultosPendientes AS Bultos
FROM dbo.RepartoJornadas j WITH (NOLOCK)
WHERE j.Fecha >= @desde AND j.Fecha < @hasta";

        /// <summary>El JSON (AuditoriaCobroDeuda) de los cobros del reparto, con un día de margen por cada lado de las señales.</summary>
        internal const string SQL_COBROS = @"
SELECT m.Fecha, m.Nuevo
FROM dbo.Modificaciones m WITH (NOLOCK)
WHERE m.Fecha >= @desde AND m.Fecha < @hasta AND m.Tabla = '" + RepositorioCobrosReparto.TABLA_MODIFICACIONES + "'";

        /// <summary>Los apuntes de una caja, en las empresas de la caja (la 1 y la espejo).</summary>
        internal static readonly string SQL_APUNTES_CAJA = @"
SELECT RTRIM(c.[Nº Cuenta]) AS Cuenta, c.Fecha, c.[Fecha Modificación] AS Grabado, ISNULL(c.Asiento, 0) AS Asiento, c.Debe, c.Haber,
       RTRIM(c.[Nº Documento]) AS Documento
FROM dbo.Contabilidad c WITH (NOLOCK)
WHERE c.Empresa IN ('" + string.Join("', '", CajaReparto.EMPRESAS) + @"') AND c.[Nº Cuenta] = @cuenta AND c.Fecha >= @desde AND c.Fecha < @hasta";

        private readonly string cadenaConexion;
        private readonly int timeoutSegundos;

        public LectorErroresRepartoSql(string cadenaConexion, int timeoutSegundos)
        {
            this.cadenaConexion = cadenaConexion;
            this.timeoutSegundos = timeoutSegundos;
        }

        public LecturaErroresReparto Leer(DateTime desde, DateTime hasta)
        {
            DateTime d = desde.Date, h = hasta.Date;
            var lectura = new LecturaErroresReparto();
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                bool movimientos = false, jornadas = false, senales = false, pendientes = false;
                _ = Filas(conexion, SQL_TABLAS, null, null, r =>
                {
                    movimientos = Convert.ToBoolean(r["Movimientos"]);
                    jornadas = Convert.ToBoolean(r["Jornadas"]);
                    senales = Convert.ToBoolean(r["Senales"]);
                    pendientes = Convert.ToBoolean(r["BultosPendientes"]);
                    return 0;
                });
                lectura.Disponible = movimientos || senales;
                if (movimientos)
                {
                    lectura.Repartidores = Filas(conexion, SQL_REPARTIDORES, d, h, r => Texto(r, "Usuario"));
                    lectura.CargasDeOtro = Filas(conexion, SQL_CARGAS_DE_OTRO, d, h, LeerCarga);
                }
                if (jornadas)
                {
                    lectura.Jornadas = Filas(conexion, SQL_JORNADAS, d, h, LeerJornada);
                }
                if (pendientes)
                {
                    lectura.BultosDeMenos = Filas(conexion, SQL_BULTOS_DE_MENOS, d, h, LeerBultoDeMenos);
                }
                if (senales)
                {
                    lectura.Senales = Filas(conexion, SQL_SENALES, d, h, LeerSenal);
                    LeerCajas(conexion, lectura);
                }
            }
            return lectura;
        }

        /// <summary>Solo los cobros de las señales y, de cada caja suya, sus apuntes hasta que se cierra el plazo de regularización.</summary>
        private void LeerCajas(SqlConnection conexion, LecturaErroresReparto lectura)
        {
            List<SenalRepartoKpi> repetidos = lectura.Senales.Where(s => s.Tipo == TiposEventoCalidad.COBRO_REPETIDO_CONFIRMADO).ToList();
            if (repetidos.Count == 0)
            {
                return;
            }
            List<CobroRepartoKpi> cobros = Filas(conexion, SQL_COBROS, repetidos.Min(s => s.Fecha).Date.AddDays(-1), repetidos.Max(s => s.Fecha).Date.AddDays(2),
                r => LeerCobro(Convert.ToDateTime(r["Fecha"]), Texto(r, "Nuevo")));
            lectura.Cobros = repetidos.Select(s => ReglaErroresReparto.CobroDe(s, cobros.Where(c => c != null))).Where(c => c != null).Distinct().ToList();
            foreach (IGrouping<string, CobroRepartoKpi> caja in lectura.Cobros.Where(c => !string.IsNullOrWhiteSpace(c.Caja)).GroupBy(c => c.Caja.Trim()))
            {
                lectura.ApuntesCaja.AddRange(Filas(conexion, SQL_APUNTES_CAJA, caja.Min(c => c.Fecha).Date.AddDays(-1),
                    caja.Max(c => c.Fecha).Date.AddDays(ReglaErroresReparto.DIAS_REGULARIZACION + 1), LeerApunte,
                    new SqlParameter("@cuenta", SqlDbType.Char, 10) { Value = caja.Key }));
            }
        }

        private List<T> Filas<T>(SqlConnection conexion, string sql, DateTime? desde, DateTime? hasta, Func<IDataRecord, T> leer, params SqlParameter[] otros)
        {
            using (var comando = new SqlCommand(sql, conexion) { CommandTimeout = timeoutSegundos })
            {
                if (desde.HasValue)
                {
                    _ = comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde.Value });
                    _ = comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.DateTime) { Value = hasta.Value });
                }
                comando.Parameters.AddRange(otros);
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    var filas = new List<T>();
                    while (r.Read())
                    {
                        filas.Add(leer(r));
                    }
                    return filas;
                }
            }
        }

        internal static CargaDeOtroKpi LeerCarga(IDataRecord r) => new CargaDeOtroKpi
        {
            Fecha = Convert.ToDateTime(r["Fecha"]),
            Codigo = Texto(r, "Codigo"),
            Pedido = Entero(r, "Pedido"),
            Cliente = Texto(r, "Cliente"),
            CargadoPor = Texto(r, "CargadoPor"),
            LoLlevaba = Texto(r, "LoLlevaba"),
            LoLlevabaDesde = Convert.ToDateTime(r["LoLlevabaDesde"])
        };

        internal static SenalRepartoKpi LeerSenal(IDataRecord r) => new SenalRepartoKpi
        {
            Fecha = Convert.ToDateTime(r["Fecha"]),
            Tipo = Texto(r, "Tipo"),
            Usuario = Texto(r, "Usuario"),
            Imputado = Texto(r, "Imputado"),
            Pedido = Entero(r, "Pedido"),
            Cliente = Texto(r, "Cliente"),
            Documento = Texto(r, "Documento"),
            Detalle = Texto(r, "Detalle"),
            Importe = r["Importe"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Importe"])
        };

        internal static BultoDeMenosKpi LeerBultoDeMenos(IDataRecord r) => new BultoDeMenosKpi
        {
            Fecha = Convert.ToDateTime(r["Fecha"]),
            Codigo = Texto(r, "Codigo"),
            Pedido = Entero(r, "Pedido"),
            Cliente = Texto(r, "Cliente"),
            Situacion = Texto(r, "Situacion"),
            Repartidor = Texto(r, "Repartidor")
        };

        internal static JornadaConBultosKpi LeerJornada(IDataRecord r) => new JornadaConBultosKpi
        {
            Fecha = Convert.ToDateTime(r["Fecha"]),
            Repartidor = Texto(r, "Repartidor"),
            Bultos = Convert.ToInt32(r["Bultos"])
        };

        internal static ApunteCajaRepartoKpi LeerApunte(IDataRecord r) => new ApunteCajaRepartoKpi
        {
            Cuenta = Texto(r, "Cuenta"),
            Fecha = Convert.ToDateTime(r["Fecha"]),
            Grabado = r["Grabado"] is DBNull ? (DateTime?)null : Convert.ToDateTime(r["Grabado"]),
            Asiento = Convert.ToInt32(r["Asiento"]),
            Debe = Convert.ToDecimal(r["Debe"]),
            Haber = Convert.ToDecimal(r["Haber"]),
            Documento = Texto(r, "Documento")
        };

        /// <summary>El cobro que cuenta el JSON de Modificaciones; null si no se puede leer.</summary>
        internal static CobroRepartoKpi LeerCobro(DateTime fecha, string json)
        {
            try
            {
                AuditoriaCobroDeuda a = string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<AuditoriaCobroDeuda>(json);
                return a == null ? null : new CobroRepartoKpi
                {
                    Fecha = fecha,
                    Asiento = a.Asiento,
                    Cliente = a.Cliente?.Trim(),
                    Caja = a.Caja?.Trim(),
                    Importe = a.Importe
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static int? Entero(IDataRecord r, string columna) => r[columna] is DBNull ? (int?)null : Convert.ToInt32(r[columna]);

        private static string Texto(IDataRecord r, string columna) => r[columna] is DBNull ? null : Convert.ToString(r[columna])?.Trim();
    }
}
