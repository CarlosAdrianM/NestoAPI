using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Informes
{
    // Carlos 02/12/26: «que esto salga como un informe en Nesto, como el balance y la cuenta de explotación». NO se reimplementa el
    // cálculo: la API ejecuta EL MISMO SQL (CuentaExplotacionSedes.sql, recurso incrustado) como un único lote parametrizado y lee sus
    // cuatro rejillas. El SQL es la fuente de verdad: cuenta nueva = una línea en #Regla de ese fichero. Ver docs/claude/facturacion-contabilidad.md.

    /// <summary>El texto del SQL (recurso incrustado) y su preparación para la API.</summary>
    public static class CuentaExplotacionSedesSql
    {
        public const string RECURSO = "NestoAPI.Informes.CuentaExplotacionSedes.sql";
        public const string MARCA_INICIO = "-- <parametros-manuales>";
        public const string MARCA_FIN = "-- </parametros-manuales>";
        /// <summary>Los cuatro parámetros que pone la API (y que el bloque manual declara para SSMS).</summary>
        public static readonly string[] PARAMETROS = { "@FechaDesde", "@FechaHasta", "@SepararCursos", "@CuentaSubvencionCursos" };
        public const string CUENTA_SUBVENCION_CURSOS = "74000005";

        private static readonly Regex SEPARADOR_LOTE = new Regex(@"^\s*GO\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        private static readonly Regex USE = new Regex(@"^\s*USE\s", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        private static readonly Regex DECLARE_PARAMETRO = new Regex(
            @"DECLARE\b[^\n]*@(FechaDesde|FechaHasta|SepararCursos|CuentaSubvencionCursos)\b", RegexOptions.IgnoreCase);

        private static readonly Lazy<string> lote = new Lazy<string>(() => Preparar(TextoRecurso()));

        /// <summary>El fichero tal cual (con el bloque manual).</summary>
        public static string TextoRecurso()
        {
            using (Stream stream = typeof(CuentaExplotacionSedesSql).Assembly.GetManifestResourceStream(RECURSO))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException($"No está el recurso incrustado {RECURSO} (CuentaExplotacionSedes.sql como EmbeddedResource).");
                }
                using (var lector = new StreamReader(stream, Encoding.UTF8, true))
                {
                    return lector.ReadToEnd();
                }
            }
        }

        /// <summary>El lote que ejecuta la API (preparado una vez).</summary>
        public static string Lote() => lote.Value;

        /// <summary>
        /// Quita el bloque entre <see cref="MARCA_INICIO"/> y <see cref="MARCA_FIN"/> (las dos líneas de marca incluidas) y deja el resto
        /// igual, carácter a carácter. Exige exactamente una marca de cada y en orden, y que no queden GO, USE ni DECLARE de los parámetros.
        /// </summary>
        public static string Preparar(string sql)
        {
            if (sql == null)
            {
                throw new ArgumentNullException(nameof(sql));
            }
            List<(int Inicio, int Fin)> inicios = Lineas(sql, MARCA_INICIO);
            List<(int Inicio, int Fin)> fines = Lineas(sql, MARCA_FIN);
            if (inicios.Count != 1 || fines.Count != 1 || fines[0].Inicio < inicios[0].Fin)
            {
                throw new InvalidOperationException($"El SQL de la cuenta de explotación por sedes debe tener una línea «{MARCA_INICIO}» y, " +
                    $"después, una «{MARCA_FIN}» (tiene {inicios.Count} y {fines.Count}).");
            }
            string preparado = sql.Substring(0, inicios[0].Inicio) + sql.Substring(fines[0].Fin);
            if (SEPARADOR_LOTE.IsMatch(preparado))
            {
                throw new InvalidOperationException("El SQL de la cuenta de explotación por sedes tiene un GO: tiene que ser un solo lote.");
            }
            if (USE.IsMatch(preparado))
            {
                throw new InvalidOperationException("El SQL de la cuenta de explotación por sedes tiene un USE: la base de datos la pone la conexión.");
            }
            Match declare = DECLARE_PARAMETRO.Match(preparado);
            if (declare.Success)
            {
                throw new InvalidOperationException($"El SQL de la cuenta de explotación por sedes declara @{declare.Groups[1].Value} fuera del bloque manual.");
            }
            return preparado;
        }

        /// <summary>Las líneas cuyo texto (sin espacios a los lados) es <paramref name="marca"/>: del primer carácter al siguiente al salto.</summary>
        private static List<(int Inicio, int Fin)> Lineas(string sql, string marca)
        {
            var lineas = new List<(int, int)>();
            int inicio = 0;
            while (inicio < sql.Length)
            {
                int salto = sql.IndexOf('\n', inicio);
                int fin = salto < 0 ? sql.Length : salto + 1;
                if (string.Equals(sql.Substring(inicio, fin - inicio).Trim(), marca, StringComparison.Ordinal))
                {
                    lineas.Add((inicio, fin));
                }
                inicio = fin;
            }
            return lineas;
        }
    }

    /// <summary>LA REGLA (pura) de cómo se pinta cada fila del informe.</summary>
    public static class ReglaFilaCuentaExplotacion
    {
        /// <summary>
        /// Línea importante (negrita): el concepto va en MAYÚSCULAS. Cuentan las palabras de dos o más letras y todas tienen que ir en
        /// mayúsculas; las abreviaturas de una letra no cuentan («BENEFICIO/(PERDIDA) a/i» sí es total; «I.A.E.» o «% s/ ventas netas», no).
        /// </summary>
        public static bool EsTotal(string concepto)
        {
            if (string.IsNullOrWhiteSpace(concepto))
            {
                return false;
            }
            List<string> palabras = Regex.Split(concepto, @"[^\p{L}]+").Where(p => p.Length >= 2).ToList();
            return palabras.Count > 0 && palabras.All(p => p == p.ToUpperInvariant());
        }

        /// <summary>Los porcentajes del informe son los conceptos que empiezan por «%» (los mismos que el SQL marca con Porcentaje = 1).</summary>
        public static bool EsPorcentaje(string concepto) => concepto != null && concepto.TrimStart().StartsWith("%", StringComparison.Ordinal);
    }

    /// <summary>Una rejilla tal cual la devuelve el SQL: nombres de columna y filas (DBNull ya convertido en null).</summary>
    public class RejillaLeida
    {
        public List<string> Columnas { get; set; } = new List<string>();
        public List<object[]> Filas { get; set; } = new List<object[]>();

        public object Valor(object[] fila, string columna)
        {
            int i = Columnas.FindIndex(c => string.Equals(c, columna, StringComparison.OrdinalIgnoreCase));
            if (i < 0)
            {
                throw new InvalidOperationException($"La rejilla no tiene la columna «{columna}» (tiene: {string.Join(", ", Columnas)}).");
            }
            return fila[i];
        }

        public string Texto(object[] fila, string columna) => Valor(fila, columna)?.ToString().Trim();

        public decimal? Importe(object[] fila, string columna)
        {
            object v = Valor(fila, columna);
            return v == null ? (decimal?)null : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
        }
    }

    public interface ILectorCuentaExplotacionSedes
    {
        /// <summary>Las rejillas del SQL, en orden (son cuatro).</summary>
        Task<List<RejillaLeida>> Leer(DateTime desde, DateTime hasta, bool separarCursos, string cuentaSubvencionCursos);
    }

    /// <summary>Ejecuta el lote en UNA conexión (las tablas temporales viven en ella) y lee las rejillas con NextResult.</summary>
    public class LectorCuentaExplotacionSedesSql : ILectorCuentaExplotacionSedes
    {
        public const int TIEMPO_ESPERA = 120;
        private const string APLICACION = "NestoAPI CuentaExplotacionSedes";
        private readonly string cadenaConexion;

        /// <param name="cadenaConexion">Null: la de NestoConnection, leída al ejecutar.</param>
        public LectorCuentaExplotacionSedesSql(string cadenaConexion = null)
        {
            this.cadenaConexion = cadenaConexion;
        }

        private static string CadenaConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = APLICACION, Enlist = false }.ConnectionString;
        }

        public async Task<List<RejillaLeida>> Leer(DateTime desde, DateTime hasta, bool separarCursos, string cuentaSubvencionCursos)
        {
            var rejillas = new List<RejillaLeida>();
            using (var conexion = new SqlConnection(cadenaConexion ?? CadenaConfiguracion()))
            {
                await conexion.OpenAsync().ConfigureAwait(false);
                using (var comando = new SqlCommand(CuentaExplotacionSedesSql.Lote(), conexion) { CommandTimeout = TIEMPO_ESPERA })
                {
                    comando.Parameters.Add("@FechaDesde", SqlDbType.DateTime).Value = desde.Date;
                    comando.Parameters.Add("@FechaHasta", SqlDbType.DateTime).Value = hasta.Date;
                    comando.Parameters.Add("@SepararCursos", SqlDbType.Bit).Value = separarCursos;
                    comando.Parameters.Add("@CuentaSubvencionCursos", SqlDbType.VarChar, 10).Value = cuentaSubvencionCursos;
                    using (SqlDataReader lector = await comando.ExecuteReaderAsync().ConfigureAwait(false))
                    {
                        do
                        {
                            var rejilla = new RejillaLeida();
                            for (int i = 0; i < lector.FieldCount; i++)
                            {
                                rejilla.Columnas.Add(lector.GetName(i));
                            }
                            while (await lector.ReadAsync().ConfigureAwait(false))
                            {
                                var fila = new object[lector.FieldCount];
                                _ = lector.GetValues(fila);
                                for (int i = 0; i < fila.Length; i++)
                                {
                                    if (fila[i] == DBNull.Value)
                                    {
                                        fila[i] = null;
                                    }
                                }
                                rejilla.Filas.Add(fila);
                            }
                            rejillas.Add(rejilla);
                        } while (await lector.NextResultAsync().ConfigureAwait(false));
                    }
                }
            }
            return rejillas;
        }
    }

    public interface IServicioCuentaExplotacionSedes
    {
        Task<CuentaExplotacionSedesDTO> Leer(DateTime desde, DateTime hasta, bool separarCursos);
    }

    public class ServicioCuentaExplotacionSedes : IServicioCuentaExplotacionSedes
    {
        public const int ANNOS_MAXIMOS = 3;
        public const int CUENTAS_EN_AVISO = 10;
        public static readonly string[] SEDES = { "Algete", "Reina", "Alcobendas" };

        // Los nombres de columna, tal cual el SQL.
        internal const string COL_CONCEPTO = "Concepto";
        internal const string COL_TOTAL = "Total";
        internal const string COL_RESULTADO_CONTABILIDAD = "Resultado contabilidad (6 y 7)";
        internal const string COL_RESULTADO_INFORME = "BENEFICIO d/i del informe";
        internal const string COL_DIFERENCIA = "Diferencia";
        internal const string COL_ESTADO = "Estado";
        internal const string COL_CUENTA = "Cuenta";
        internal const string COL_NOMBRE = "Nombre";
        internal const string COL_VECES = "Veces";
        internal const string COL_CONCEPTOS = "Conceptos";
        internal const string ESTADO_CUADRA = "CUADRA";

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");
        private readonly ILectorCuentaExplotacionSedes lector;

        public ServicioCuentaExplotacionSedes(ILectorCuentaExplotacionSedes lector)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
        }

        /// <summary>Null si las fechas valen; si no, la frase del 400.</summary>
        public static string Validar(DateTime? desde, DateTime? hasta)
        {
            if (!desde.HasValue || !hasta.HasValue)
            {
                return "Indique las dos fechas del informe (desde y hasta).";
            }
            if (desde.Value.Date > hasta.Value.Date)
            {
                return "La fecha desde no puede ser posterior a la fecha hasta.";
            }
            if (hasta.Value.Date > desde.Value.Date.AddYears(ANNOS_MAXIMOS))
            {
                return $"El periodo no puede pasar de {ANNOS_MAXIMOS} años: pida un periodo más corto.";
            }
            return null;
        }

        public async Task<CuentaExplotacionSedesDTO> Leer(DateTime desde, DateTime hasta, bool separarCursos)
        {
            Stopwatch reloj = Stopwatch.StartNew();
            List<RejillaLeida> rejillas = await lector.Leer(desde.Date, hasta.Date, separarCursos, CuentaExplotacionSedesSql.CUENTA_SUBVENCION_CURSOS)
                .ConfigureAwait(false);
            reloj.Stop();
            CuentaExplotacionSedesDTO informe = Construir(rejillas, desde.Date, hasta.Date, separarCursos);
            informe.MilisegundosConsulta = reloj.ElapsedMilliseconds;
            return informe;
        }

        /// <summary>El mapeo (puro) de las cuatro rejillas al DTO, con sus avisos.</summary>
        public static CuentaExplotacionSedesDTO Construir(IList<RejillaLeida> rejillas, DateTime desde, DateTime hasta, bool separarCursos)
        {
            if (rejillas == null || rejillas.Count != 4)
            {
                throw new InvalidOperationException($"El SQL de la cuenta de explotación por sedes tiene que devolver 4 rejillas y ha devuelto {rejillas?.Count ?? 0}.");
            }
            var informe = new CuentaExplotacionSedesDTO
            {
                FechaDesde = desde,
                FechaHasta = hasta,
                SepararCursos = separarCursos,
                Sedes = SEDES.ToList()
            };

            RejillaLeida r1 = rejillas[0];
            int orden = 0;
            foreach (object[] fila in r1.Filas)
            {
                string concepto = r1.Texto(fila, COL_CONCEPTO);
                informe.Filas.Add(new FilaCuentaExplotacionSedesDTO
                {
                    Orden = ++orden,
                    Concepto = concepto,
                    EsTotal = ReglaFilaCuentaExplotacion.EsTotal(concepto),
                    EsPorcentaje = ReglaFilaCuentaExplotacion.EsPorcentaje(concepto),
                    Algete = r1.Importe(fila, SEDES[0]),
                    Reina = r1.Importe(fila, SEDES[1]),
                    Alcobendas = r1.Importe(fila, SEDES[2]),
                    Total = r1.Importe(fila, COL_TOTAL)
                });
            }

            RejillaLeida r2 = rejillas[1];
            if (r2.Filas.Count != 1)
            {
                throw new InvalidOperationException($"La rejilla del cuadre tiene que tener una fila y tiene {r2.Filas.Count}.");
            }
            object[] cuadre = r2.Filas[0];
            string estado = r2.Texto(cuadre, COL_ESTADO);
            informe.Cuadre = new CuadreCuentaExplotacionSedesDTO
            {
                ResultadoContabilidad = r2.Importe(cuadre, COL_RESULTADO_CONTABILIDAD),
                ResultadoInforme = r2.Importe(cuadre, COL_RESULTADO_INFORME),
                Diferencia = r2.Importe(cuadre, COL_DIFERENCIA),
                Texto = estado,
                Cuadra = string.Equals(estado, ESTADO_CUADRA, StringComparison.Ordinal)
            };

            RejillaLeida r3 = rejillas[2];
            informe.CuentasSinClasificar = r3.Filas.Select(f => new CuentaSinClasificarDTO
            {
                Cuenta = r3.Texto(f, COL_CUENTA),
                Nombre = r3.Texto(f, COL_NOMBRE),
                Algete = r3.Importe(f, SEDES[0]),
                Reina = r3.Importe(f, SEDES[1]),
                Alcobendas = r3.Importe(f, SEDES[2]),
                Total = r3.Importe(f, COL_TOTAL)
            }).ToList();

            RejillaLeida r4 = rejillas[3];
            informe.CuentasRepetidas = r4.Filas.Select(f => new CuentaRepetidaDTO
            {
                Cuenta = r4.Texto(f, COL_CUENTA),
                Nombre = r4.Texto(f, COL_NOMBRE),
                Veces = Convert.ToInt32(r4.Valor(f, COL_VECES) ?? 0, CultureInfo.InvariantCulture),
                Total = r4.Importe(f, COL_TOTAL),
                Conceptos = r4.Texto(f, COL_CONCEPTOS)
            }).ToList();

            informe.Avisos = Avisos(informe);
            return informe;
        }

        /// <summary>Las frases de usted para enseñar encima del informe.</summary>
        public static List<string> Avisos(CuentaExplotacionSedesDTO informe)
        {
            var avisos = new List<string>();
            if (informe.Cuadre != null && !informe.Cuadre.Cuadra)
            {
                avisos.Add(string.Format(ES, "El informe NO cuadra con la contabilidad: diferencia de {0:N2} €.", informe.Cuadre.Diferencia ?? 0));
            }
            int n = informe.CuentasSinClasificar.Count;
            if (n > 0)
            {
                string lista = Lista(informe.CuentasSinClasificar.Select(c => Cuenta(c.Cuenta, c.Nombre, c.Total)).ToList());
                avisos.Add(n == 1
                    ? $"Hay 1 cuenta con saldo sin clasificar: {lista}. Pida a Informática que la añada a la cuenta de explotación."
                    : $"Hay {n} cuentas con saldo sin clasificar: {lista}. Pida a Informática que las añada a la cuenta de explotación.");
            }
            int m = informe.CuentasRepetidas.Count;
            if (m > 0)
            {
                string lista = Lista(informe.CuentasRepetidas.Select(c => $"{c.Cuenta} ({c.Conceptos})").ToList());
                avisos.Add(m == 1
                    ? $"Hay 1 cuenta que entra en más de un concepto y cuenta dos veces: {lista}. Pida a Informática que la corrija."
                    : $"Hay {m} cuentas que entran en más de un concepto y cuentan dos veces: {lista}. Pida a Informática que las corrija.");
            }
            return avisos;
        }

        private static string Cuenta(string cuenta, string nombre, decimal? total) =>
            string.Format(ES, "{0}{1} ({2:N2} €)", cuenta, string.IsNullOrWhiteSpace(nombre) ? string.Empty : " " + nombre, total ?? 0);

        private static string Lista(List<string> elementos)
        {
            string lista = string.Join(", ", elementos.Take(CUENTAS_EN_AVISO));
            return elementos.Count > CUENTAS_EN_AVISO ? $"{lista} y {elementos.Count - CUENTAS_EN_AVISO} más" : lista;
        }
    }
}
