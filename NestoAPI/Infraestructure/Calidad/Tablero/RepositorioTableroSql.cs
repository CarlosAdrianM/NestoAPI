using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    /// <summary>Una fila de dbo.CalidadKpiSemanas: el valor de un KPI para un dueño en una semana cerrada.</summary>
    public class SemanaKpiGuardada
    {
        public string Kpi { get; set; }
        public TipoDuenoKpi TipoDueno { get; set; }
        public string Dueno { get; set; }
        public DateTime Semana { get; set; }
        public decimal? Valor { get; set; }
        public decimal? Numerador { get; set; }
        public decimal? Denominador { get; set; }
        public string Detalle { get; set; }
        public DateTime CalculadoEl { get; set; }
    }

    public interface IRepositorioTablero
    {
        /// <summary>Existen dbo.CalidadKpiSemanas y dbo.CalidadKpiUmbrales (Scripts/Issue914t_CalidadTablero.sql).</summary>
        bool TablasExisten();

        /// <summary>Sustituye las filas del KPI en esa semana por estas (en una transacción): un dueño que ya no sale, desaparece.</summary>
        void GuardarSemana(string kpi, DateTime lunes, IReadOnlyList<ValorKpi> valores, DateTime calculadoEl);

        /// <summary>Las semanas guardadas en [desde, hasta), del KPI (null = todos), del tipo (null = todos) y del dueño (null = todos).</summary>
        List<SemanaKpiGuardada> LeerSemanas(string kpi, TipoDuenoKpi? tipo, string dueno, DateTime desde, DateTime hasta);

        /// <summary>Los lunes que ya tienen alguna fila del KPI desde <paramref name="desde"/>.</summary>
        HashSet<DateTime> SemanasGuardadas(string kpi, DateTime desde);

        /// <summary>Todos los umbrales (con su histórico), del KPI o de todos.</summary>
        List<UmbralesKpi> LeerUmbrales(string kpi = null);

        /// <summary>Guarda el umbral (si ya hay uno con el mismo VigenteDesde, lo cambia) y deja el rastro en Modificaciones, en una transacción.</summary>
        void AprobarUmbrales(UmbralesKpi umbrales, string rastroAnterior, string rastroNuevo);
    }

    /// <summary>
    /// Tipos de dueño que los CHECK de las tablas del tablero (Scripts/Issue914t) no admitían al nacer: hace falta Scripts/Issue914u (Carlos
    /// 04/12/26, el repartidor). Sin ese script, el INSERT de una de esas filas choca con el CHECK y, como la semana se guarda en una transacción,
    /// se perderían también las demás: el repositorio las deja fuera y guarda el resto (puro, para los tests).
    /// </summary>
    public static class ReglaTiposDuenoGuardables
    {
        public const string SCRIPT = "Scripts/Issue914u_CalidadTablero_TipoDuenoRepartidor.sql";
        /// <summary>El de la agencia (17/12/26): amplía los mismos CHECK con 'Agencia' (y 'Repartidor' si faltaba).</summary>
        public const string SCRIPT_AGENCIA = "Scripts/CalidadTablero_TipoDuenoAgencia.sql";
        public const string CHECK_SEMANAS = "CK_CalidadKpiSemanas_TipoDueno";
        public const string CHECK_UMBRALES = "CK_CalidadKpiUmbrales_TipoDueno";
        /// <summary>Número de error de SQL Server de un conflicto con una restricción (CHECK, FOREIGN KEY…).</summary>
        public const int ERROR_RESTRICCION = 547;

        /// <summary>Los tipos que necesitan <see cref="SCRIPT"/>.</summary>
        public static readonly IReadOnlyList<TipoDuenoKpi> NUEVOS = new[] { TipoDuenoKpi.Repartidor, TipoDuenoKpi.Agencia };

        /// <summary>El script que admite ese tipo nuevo.</summary>
        public static string ScriptDe(TipoDuenoKpi tipo) => tipo == TipoDuenoKpi.Agencia ? SCRIPT_AGENCIA : SCRIPT;

        /// <summary>Los tipos nuevos que lleva una semana (los sospechosos cuando el CHECK la rechaza).</summary>
        public static List<TipoDuenoKpi> NuevosEn(IEnumerable<ValorKpi> valores) =>
            (valores ?? Enumerable.Empty<ValorKpi>()).Where(v => v != null && NecesitaScript(v.TipoDueno)).Select(v => v.TipoDueno).Distinct().ToList();

        /// <summary>Las filas sin los tipos de <paramref name="excluidos"/>; en <paramref name="fuera"/>, cuántas se quedan fuera.</summary>
        public static List<ValorKpi> Sin(IEnumerable<ValorKpi> valores, ICollection<TipoDuenoKpi> excluidos, out int fuera)
        {
            List<ValorKpi> todas = (valores ?? Enumerable.Empty<ValorKpi>()).ToList();
            List<ValorKpi> guardables = todas.Where(v => v == null || excluidos == null || !excluidos.Contains(v.TipoDueno)).ToList();
            fuera = todas.Count - guardables.Count;
            return guardables;
        }

        public static bool NecesitaScript(TipoDuenoKpi tipo) => NUEVOS.Contains(tipo);

        /// <summary>¿El error es el CHECK del tipo de dueño de esa restricción (la tabla todavía sin el script)?</summary>
        public static bool EsCheckTipoDueno(int numero, string mensaje, string restriccion) =>
            numero == ERROR_RESTRICCION && mensaje != null && mensaje.IndexOf(restriccion, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Las filas que se pueden guardar con el CHECK viejo (sin los tipos nuevos); en <paramref name="fuera"/>, cuántas se quedan fuera.</summary>
        public static List<ValorKpi> ConCheckViejo(IEnumerable<ValorKpi> valores, out int fuera)
        {
            List<ValorKpi> todas = (valores ?? Enumerable.Empty<ValorKpi>()).ToList();
            List<ValorKpi> guardables = todas.Where(v => v == null || !NecesitaScript(v.TipoDueno)).ToList();
            fuera = todas.Count - guardables.Count;
            return guardables;
        }

        public static string MensajeFilasFuera(string kpi, DateTime lunes, int fuera) => MensajeFilasFuera(kpi, lunes, fuera, new[] { TipoDuenoKpi.Repartidor });

        public static string MensajeFilasFuera(string kpi, DateTime lunes, int fuera, IEnumerable<TipoDuenoKpi> tipos)
        {
            List<TipoDuenoKpi> lista = (tipos ?? NUEVOS).ToList();
            return $"[Tablero #914] {kpi} de la semana del {lunes:dd/MM/yyyy}: {fuera} filas de tipo {string.Join("/", lista)} no se han guardado porque el CHECK " +
                $"de dbo.CalidadKpiSemanas todavía no las admite; las demás sí. Hay que lanzar {string.Join(" y ", lista.Select(ScriptDe).Distinct())} (como sa) y recalcular. " +
                "Este aviso sale una vez por proceso y tipo.";
        }

        public static string MensajeUmbrales(TipoDuenoKpi tipo) =>
            $"Todavía no se pueden guardar umbrales de tipo {tipo}: falta lanzar {ScriptDe(tipo)} en la base de datos. Avise a Informática.";
    }

    /// <summary>NestoAPI#914: dbo.CalidadKpiSemanas y dbo.CalidadKpiUmbrales (fuera del EDMX). Lecturas con NOLOCK; escrituras, en transacción.</summary>
    public class RepositorioTableroSql : IRepositorioTablero
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (tablero de KPI #914)";
        internal const int TIMEOUT_SEGUNDOS = 60;
        public const string TABLA_SEMANAS = "dbo.CalidadKpiSemanas";
        public const string TABLA_UMBRALES = "dbo.CalidadKpiUmbrales";

        /// <summary>El aviso de «falta el script» sale una vez por proceso y tipo.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<TipoDuenoKpi, bool> sinScriptTiposAvisado =
            new System.Collections.Concurrent.ConcurrentDictionary<TipoDuenoKpi, bool>();
        /// <summary>
        /// En esta instancia (una por ejecución del job o por petición) ya se ha visto que el CHECK no admite los tipos nuevos: no se vuelve a
        /// intentar. Al ser por instancia, tras lanzar el script la siguiente ejecución vuelve a guardarlos sin reiniciar nada.
        /// </summary>
        private readonly HashSet<TipoDuenoKpi> tiposSinCheck = new HashSet<TipoDuenoKpi>();
        private readonly Action<Exception> registrar;

        internal const string SQL_TABLAS = @"
SELECT CAST(CASE WHEN OBJECT_ID('dbo.CalidadKpiSemanas', 'U') IS NULL OR OBJECT_ID('dbo.CalidadKpiUmbrales', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_BORRAR_SEMANA = "DELETE FROM dbo.CalidadKpiSemanas WHERE Kpi = @Kpi AND Semana = @Semana;";

        internal const string SQL_INSERTAR_SEMANA = @"
INSERT INTO dbo.CalidadKpiSemanas (Kpi, TipoDueno, Dueno, Semana, Valor, Numerador, Denominador, Detalle, CalculadoEl)
VALUES (@Kpi, @TipoDueno, @Dueno, @Semana, @Valor, @Numerador, @Denominador, @Detalle, @CalculadoEl);";

        internal const string SQL_LEER_SEMANAS = @"
SELECT Kpi, TipoDueno, Dueno, Semana, Valor, Numerador, Denominador, Detalle, CalculadoEl
FROM dbo.CalidadKpiSemanas WITH (NOLOCK)
WHERE Semana >= @Desde AND Semana < @Hasta
  AND (@Kpi IS NULL OR Kpi = @Kpi) AND (@TipoDueno IS NULL OR TipoDueno = @TipoDueno) AND (@Dueno IS NULL OR Dueno = @Dueno)
ORDER BY Kpi, TipoDueno, Dueno, Semana DESC";

        internal const string SQL_SEMANAS_GUARDADAS = "SELECT DISTINCT Semana FROM dbo.CalidadKpiSemanas WITH (NOLOCK) WHERE Kpi = @Kpi AND Semana >= @Desde";

        internal const string SQL_LEER_UMBRALES = @"
SELECT Kpi, TipoDueno, CortePoorFair, CorteFairGood, CorteGoodFantastic, VigenteDesde, Usuario, FechaModificacion
FROM dbo.CalidadKpiUmbrales WITH (NOLOCK)
WHERE (@Kpi IS NULL OR Kpi = @Kpi)
ORDER BY Kpi, TipoDueno, VigenteDesde";

        internal const string SQL_GUARDAR_UMBRAL = @"
IF EXISTS (SELECT 1 FROM dbo.CalidadKpiUmbrales WHERE Kpi = @Kpi AND TipoDueno = @TipoDueno AND VigenteDesde = @VigenteDesde)
    UPDATE dbo.CalidadKpiUmbrales
    SET CortePoorFair = @CortePoorFair, CorteFairGood = @CorteFairGood, CorteGoodFantastic = @CorteGoodFantastic, Usuario = @Usuario, FechaModificacion = GETDATE()
    WHERE Kpi = @Kpi AND TipoDueno = @TipoDueno AND VigenteDesde = @VigenteDesde;
ELSE
    INSERT INTO dbo.CalidadKpiUmbrales (Kpi, TipoDueno, CortePoorFair, CorteFairGood, CorteGoodFantastic, VigenteDesde, Usuario, FechaModificacion)
    VALUES (@Kpi, @TipoDueno, @CortePoorFair, @CorteFairGood, @CorteGoodFantastic, @VigenteDesde, @Usuario, GETDATE());
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario);";

        private readonly string cadenaConexion;

        public RepositorioTableroSql(string cadenaConexion, Action<Exception> registrar = null)
        {
            this.cadenaConexion = cadenaConexion;
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, TableroKpiJobsService.USUARIO_ELMAH));
        }

        public static RepositorioTableroSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioTableroSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public bool TablasExisten()
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_TABLAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                conexion.Open();
                return Convert.ToBoolean(comando.ExecuteScalar());
            }
        }

        public void GuardarSemana(string kpi, DateTime lunes, IReadOnlyList<ValorKpi> valores, DateTime calculadoEl)
        {
            List<ValorKpi> filas = (valores ?? new List<ValorKpi>()).Where(x => x != null && !string.IsNullOrWhiteSpace(x.Dueno)).ToList();
            try
            {
                Guardar(kpi, lunes, ReglaTiposDuenoGuardables.Sin(filas, tiposSinCheck, out _), calculadoEl);
            }
            catch (SqlException ex) when (ReglaTiposDuenoGuardables.EsCheckTipoDueno(ex.Number, ex.Message, ReglaTiposDuenoGuardables.CHECK_SEMANAS))
            {
                // La transacción ya se ha deshecho: los tipos nuevos de ESTA semana son los que el CHECK no admite (cada KPI lleva como mucho uno);
                // se guardan las demás filas y, en esta instancia, ya no se intentan esos tipos (los de otros KPI, sí).
                List<TipoDuenoKpi> sospechosos = ReglaTiposDuenoGuardables.NuevosEn(filas).Where(t => !tiposSinCheck.Contains(t)).ToList();
                if (sospechosos.Count == 0)
                {
                    throw;
                }
                tiposSinCheck.UnionWith(sospechosos);
                List<ValorKpi> guardables = ReglaTiposDuenoGuardables.Sin(filas, tiposSinCheck, out int fuera);
                Guardar(kpi, lunes, guardables, calculadoEl);
                List<TipoDuenoKpi> nuevosAvisos = sospechosos.Where(t => sinScriptTiposAvisado.TryAdd(t, true)).ToList();
                if (nuevosAvisos.Count > 0)
                {
                    registrar(new Exception(ReglaTiposDuenoGuardables.MensajeFilasFuera(kpi, lunes, fuera, nuevosAvisos), ex));
                }
            }
        }

        private void Guardar(string kpi, DateTime lunes, List<ValorKpi> filas, DateTime calculadoEl)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                using (SqlTransaction transaccion = conexion.BeginTransaction())
                {
                    using (var borrar = new SqlCommand(SQL_BORRAR_SEMANA, conexion, transaccion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        _ = borrar.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = kpi });
                        _ = borrar.Parameters.Add(new SqlParameter("@Semana", SqlDbType.Date) { Value = lunes.Date });
                        _ = borrar.ExecuteNonQuery();
                    }
                    foreach (ValorKpi v in filas)
                    {
                        using (var insertar = new SqlCommand(SQL_INSERTAR_SEMANA, conexion, transaccion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                        {
                            _ = insertar.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = kpi });
                            _ = insertar.Parameters.Add(new SqlParameter("@TipoDueno", SqlDbType.VarChar, 12) { Value = v.TipoDueno.ToString() });
                            _ = insertar.Parameters.Add(new SqlParameter("@Dueno", SqlDbType.VarChar, 30) { Value = Recortar(v.Dueno.Trim(), 30) });
                            _ = insertar.Parameters.Add(new SqlParameter("@Semana", SqlDbType.Date) { Value = lunes.Date });
                            _ = insertar.Parameters.Add(Decimal("@Valor", v.Valor));
                            _ = insertar.Parameters.Add(Decimal("@Numerador", v.Numerador));
                            _ = insertar.Parameters.Add(Decimal("@Denominador", v.Denominador));
                            _ = insertar.Parameters.Add(new SqlParameter("@Detalle", SqlDbType.NVarChar, 400) { Value = (object)Recortar(v.Detalle, 400) ?? DBNull.Value });
                            _ = insertar.Parameters.Add(new SqlParameter("@CalculadoEl", SqlDbType.DateTime) { Value = calculadoEl });
                            _ = insertar.ExecuteNonQuery();
                        }
                    }
                    transaccion.Commit();
                }
            }
        }

        public List<SemanaKpiGuardada> LeerSemanas(string kpi, TipoDuenoKpi? tipo, string dueno, DateTime desde, DateTime hasta)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_LEER_SEMANAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add(new SqlParameter("@Desde", SqlDbType.Date) { Value = desde.Date });
                _ = comando.Parameters.Add(new SqlParameter("@Hasta", SqlDbType.Date) { Value = hasta.Date });
                _ = comando.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = (object)kpi ?? DBNull.Value });
                _ = comando.Parameters.Add(new SqlParameter("@TipoDueno", SqlDbType.VarChar, 12) { Value = (object)tipo?.ToString() ?? DBNull.Value });
                _ = comando.Parameters.Add(new SqlParameter("@Dueno", SqlDbType.VarChar, 30) { Value = (object)dueno?.Trim() ?? DBNull.Value });
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerFilasSemanas(r);
                }
            }
        }

        public HashSet<DateTime> SemanasGuardadas(string kpi, DateTime desde)
        {
            var semanas = new HashSet<DateTime>();
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_SEMANAS_GUARDADAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = kpi });
                _ = comando.Parameters.Add(new SqlParameter("@Desde", SqlDbType.Date) { Value = desde.Date });
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        _ = semanas.Add(r.GetDateTime(0).Date);
                    }
                }
            }
            return semanas;
        }

        public List<UmbralesKpi> LeerUmbrales(string kpi = null)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_LEER_UMBRALES, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = (object)kpi ?? DBNull.Value });
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerFilasUmbrales(r);
                }
            }
        }

        public void AprobarUmbrales(UmbralesKpi u, string rastroAnterior, string rastroNuevo)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                using (SqlTransaction transaccion = conexion.BeginTransaction())
                using (var comando = new SqlCommand(SQL_GUARDAR_UMBRAL, conexion, transaccion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                {
                    _ = comando.Parameters.Add(new SqlParameter("@Kpi", SqlDbType.VarChar, 40) { Value = u.Kpi });
                    _ = comando.Parameters.Add(new SqlParameter("@TipoDueno", SqlDbType.VarChar, 12) { Value = u.TipoDueno.ToString() });
                    _ = comando.Parameters.Add(Decimal("@CortePoorFair", u.CortePoorFair));
                    _ = comando.Parameters.Add(Decimal("@CorteFairGood", u.CorteFairGood));
                    _ = comando.Parameters.Add(Decimal("@CorteGoodFantastic", u.CorteGoodFantastic));
                    _ = comando.Parameters.Add(new SqlParameter("@VigenteDesde", SqlDbType.Date) { Value = u.VigenteDesde.Date });
                    _ = comando.Parameters.Add(new SqlParameter("@Usuario", SqlDbType.NVarChar, 50) { Value = Recortar(u.Usuario, 50) ?? UsuarioAuditoriaHelper.DESCONOCIDO });
                    _ = comando.Parameters.Add(new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = "CalidadKpiUmbrales" });
                    _ = comando.Parameters.Add(new SqlParameter("@Anterior", SqlDbType.NVarChar, -1) { Value = (object)rastroAnterior ?? DBNull.Value });
                    _ = comando.Parameters.Add(new SqlParameter("@Nuevo", SqlDbType.NVarChar, -1) { Value = (object)rastroNuevo ?? DBNull.Value });
                    try
                    {
                        _ = comando.ExecuteNonQuery();
                    }
                    catch (SqlException ex) when (ReglaTiposDuenoGuardables.EsCheckTipoDueno(ex.Number, ex.Message, ReglaTiposDuenoGuardables.CHECK_UMBRALES))
                    {
                        throw new ErrorTableroException(ReglaTiposDuenoGuardables.MensajeUmbrales(u.TipoDueno));
                    }
                    transaccion.Commit();
                }
            }
        }

        internal static List<SemanaKpiGuardada> LeerFilasSemanas(IDataReader r)
        {
            var filas = new List<SemanaKpiGuardada>();
            while (r.Read())
            {
                if (!Enum.TryParse(Convert.ToString(r["TipoDueno"])?.Trim(), true, out TipoDuenoKpi tipo))
                {
                    continue;
                }
                filas.Add(new SemanaKpiGuardada
                {
                    Kpi = Convert.ToString(r["Kpi"])?.Trim(),
                    TipoDueno = tipo,
                    Dueno = Convert.ToString(r["Dueno"])?.Trim(),
                    Semana = Convert.ToDateTime(r["Semana"]).Date,
                    Valor = DecimalONulo(r["Valor"]),
                    Numerador = DecimalONulo(r["Numerador"]),
                    Denominador = DecimalONulo(r["Denominador"]),
                    Detalle = r["Detalle"] is DBNull ? null : Convert.ToString(r["Detalle"]),
                    CalculadoEl = Convert.ToDateTime(r["CalculadoEl"])
                });
            }
            return filas;
        }

        internal static List<UmbralesKpi> LeerFilasUmbrales(IDataReader r)
        {
            var filas = new List<UmbralesKpi>();
            while (r.Read())
            {
                if (!Enum.TryParse(Convert.ToString(r["TipoDueno"])?.Trim(), true, out TipoDuenoKpi tipo))
                {
                    continue;
                }
                filas.Add(new UmbralesKpi
                {
                    Kpi = Convert.ToString(r["Kpi"])?.Trim(),
                    TipoDueno = tipo,
                    CortePoorFair = Convert.ToDecimal(r["CortePoorFair"]),
                    CorteFairGood = Convert.ToDecimal(r["CorteFairGood"]),
                    CorteGoodFantastic = Convert.ToDecimal(r["CorteGoodFantastic"]),
                    VigenteDesde = Convert.ToDateTime(r["VigenteDesde"]).Date,
                    Usuario = r["Usuario"] is DBNull ? null : Convert.ToString(r["Usuario"])?.Trim(),
                    FechaModificacion = r["FechaModificacion"] is DBNull ? (DateTime?)null : Convert.ToDateTime(r["FechaModificacion"])
                });
            }
            return filas;
        }

        private static decimal? DecimalONulo(object valor) => valor is DBNull || valor == null ? (decimal?)null : Convert.ToDecimal(valor);

        private static SqlParameter Decimal(string nombre, decimal? valor) =>
            new SqlParameter(nombre, SqlDbType.Decimal) { Precision = 19, Scale = 4, Value = (object)valor ?? DBNull.Value };

        private static string Recortar(string texto, int maximo) =>
            string.IsNullOrEmpty(texto) || texto.Length <= maximo ? texto : texto.Substring(0, maximo);
    }
}
