using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Contabilidad
{
    /// <summary>
    /// Carlos 02/12/26: datos para la regla de contabilización (en Nesto, cuadre de banco) de los cobros de las subvenciones de cursos de la
    /// Comunidad de Madrid. GET api/Bancos/SubvencionExpediente. Solo lectura.
    /// </summary>
    public class SubvencionExpedienteDTO
    {
        /// <summary>Normalizado («2026/9543»).</summary>
        public string Expediente { get; set; }
        /// <summary>Hay pagos anteriores del expediente o, para el primero, una concesión que casa con el importe.</summary>
        public bool Encontrado { get; set; }
        /// <summary>«MPE0210» (del concepto de un pago anterior o, en el primer pago, de la concesión).</summary>
        public string Curso { get; set; }
        public string CuentaSubvencion { get; set; }
        public string Delegacion { get; set; }
        /// <summary>Anticipo / 0,25 (contrastado con la concesión del curso si es inequívoca). Null si no se puede saber.</summary>
        public decimal? ImporteSubvencion { get; set; }
        public List<PagoSubvencionDTO> PagosAnteriores { get; set; } = new List<PagoSubvencionDTO>();
        /// <summary>El siguiente al último contabilizado (1 si no hay ninguno).</summary>
        public int NumeroPago { get; set; }
        /// <summary>0,25 | 0,35 | null si el importe no casa con ninguno.</summary>
        public decimal? Porcentaje { get; set; }
        /// <summary>«Pago 35% inicio curso MPE0210 2026». Null si no es contabilizable por la regla.</summary>
        public string ConceptoPropuesto { get; set; }
        /// <summary>Lo que quedaría por cobrar del expediente tras este pago (null sin subvención).</summary>
        public decimal? PendienteExpediente { get; set; }
        public bool Contabilizable { get; set; }
        /// <summary>De usted; null si es contabilizable.</summary>
        public string MotivoNoContabilizable { get; set; }
        /// <summary>Primer pago: la concesión que se propone (null si hay pagos anteriores o ninguna casa).</summary>
        public ConcesionSubvencionDTO Concesion { get; set; }
        /// <summary>Lo que conviene saber aunque sea contabilizable (concesiones equivalentes elegidas al azar…). Null si nada.</summary>
        public string Aviso { get; set; }
    }

    public class PagoSubvencionDTO
    {
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
    }

    public class ConcesionSubvencionDTO
    {
        public DateTime Fecha { get; set; }
        public string Curso { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
    }

    /// <summary>Un apunte de la cuenta 47080001 tal como lo lee <see cref="LectorSubvencionesCursoSql"/>.</summary>
    public class ApunteSubvencionCurso
    {
        public int NumOrden { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
        public string Delegacion { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura), Carlos 02/12/26. La Comunidad de Madrid paga cada subvención de un curso en tres pagos: 25 % de anticipo, 35 % al
    /// empezar y el resto al final. En la empresa 1, la concesión es 47080001 al DEBE por el total con «Nº Documento» = código del curso
    /// («MPE0210»); cada cobro, 47080001 al HABER con «Nº Documento» = expediente («2026/9543»), delegación ALC y concepto «Pago 25% anticipo
    /// curso MPE0210 2026». Solo se automatizan los pagos 1 (25 %) y 2 (35 %); el final (40 % menos descuentos), SIEMPRE a mano.
    /// </summary>
    public static class ReglaPagoSubvencionCurso
    {
        public const string CUENTA_SUBVENCION = "47080001";
        /// <summary>Los cobros de las subvenciones de cursos van a Alcobendas (los de agosto).</summary>
        public const string DELEGACION_POR_DEFECTO = "ALC";
        public const decimal PORCENTAJE_ANTICIPO = 0.25M;
        public const decimal PORCENTAJE_INICIO = 0.35M;
        public const decimal TOLERANCIA = 0.01M;

        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");

        private static readonly Regex EXPEDIENTE = new Regex(@"(?<anno>(19|20)\d{2})\s*/\s*(?<numero>\d{1,8})", RegexOptions.Compiled);
        /// <summary>Tolerante: «curso MPE0210», «Curso  MPE 0210», «CURSO mpe0210».</summary>
        private static readonly Regex CURSO_EN_CONCEPTO = new Regex(@"curso\s+(?<curso>[A-Za-z]{2,6})\s*(?<num>\d{2,6})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CODIGO_CURSO = new Regex(@"^(?<curso>[A-Za-z]{2,6})\s*(?<num>\d{2,6})$", RegexOptions.Compiled);
        private static readonly Regex CURSO_EN_SUBVENCION = new Regex(@"subvenci[oó]n\s+(?<curso>[A-Za-z]{2,6})\s*(?<num>\d{2,6})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>«2026/9543» (también de «FCCC/2026/9543 - L2 - …», el texto del banco). Null si no hay expediente.</summary>
        public static string NormalizarExpediente(string texto)
        {
            Match m = string.IsNullOrWhiteSpace(texto) ? null : EXPEDIENTE.Match(texto);
            return m == null || !m.Success ? null : $"{m.Groups["anno"].Value}/{m.Groups["numero"].Value}";
        }

        public static int? AnnoExpediente(string expediente)
        {
            Match m = string.IsNullOrWhiteSpace(expediente) ? null : EXPEDIENTE.Match(expediente);
            return m == null || !m.Success ? (int?)null : int.Parse(m.Groups["anno"].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>El código del curso del concepto de un pago («Pago 25% anticipo curso MPE0210 2026» → «MPE0210»). Null si no lo lleva.</summary>
        public static string CursoDelConcepto(string concepto)
        {
            Match m = string.IsNullOrWhiteSpace(concepto) ? null : CURSO_EN_CONCEPTO.Match(concepto);
            return m == null || !m.Success ? null : (m.Groups["curso"].Value + m.Groups["num"].Value).ToUpperInvariant();
        }

        /// <summary>El curso de una concesión: su «Nº Documento» («MPE0210») o, si no lo es, «Subvención MPE0210 …» del concepto.</summary>
        public static string CursoDeConcesion(ApunteSubvencionCurso a)
        {
            Match m = string.IsNullOrWhiteSpace(a?.Documento) ? null : CODIGO_CURSO.Match(a.Documento.Trim());
            if (m != null && m.Success)
            {
                return (m.Groups["curso"].Value + m.Groups["num"].Value).ToUpperInvariant();
            }
            Match c = string.IsNullOrWhiteSpace(a?.Concepto) ? null : CURSO_EN_SUBVENCION.Match(a.Concepto);
            return c == null || !c.Success ? null : (c.Groups["curso"].Value + c.Groups["num"].Value).ToUpperInvariant();
        }

        public static bool Casa(decimal a, decimal b) => Math.Abs(Redondear(a) - Redondear(b)) <= TOLERANCIA;

        private static decimal Redondear(decimal importe) => Math.Round(importe, 2, MidpointRounding.AwayFromZero);

        /// <summary>0,25, 0,35 o null: qué parte de la subvención es el importe (con 1 céntimo de tolerancia).</summary>
        public static decimal? Porcentaje(decimal importe, decimal subvencion)
        {
            if (subvencion <= 0)
            {
                return null;
            }
            if (Casa(importe, subvencion * PORCENTAJE_ANTICIPO))
            {
                return PORCENTAJE_ANTICIPO;
            }
            if (Casa(importe, subvencion * PORCENTAJE_INICIO))
            {
                return PORCENTAJE_INICIO;
            }
            return null;
        }

        /// <summary>Calca el de agosto («Pago 25% anticipo curso MPE0210 2026») con el año del expediente.</summary>
        public static string Concepto(decimal porcentaje, string curso, int? anno)
        {
            string que = porcentaje == PORCENTAJE_ANTICIPO ? "Pago 25% anticipo" : "Pago 35% inicio";
            string concepto = $"{que} curso {curso}{(anno.HasValue ? " " + anno.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)}";
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }

        private static bool EsPago(ApunteSubvencionCurso a) => a != null && a.Haber > 0 && NormalizarExpediente(a.Documento) != null;

        private static bool EsConcesion(ApunteSubvencionCurso a) => a != null && a.Debe > 0 && NormalizarExpediente(a.Documento) == null
            && CursoDeConcesion(a) != null;

        internal static string Euros(decimal importe) => importe.ToString("N2", es);

        /// <summary>
        /// LA DECISIÓN. <paramref name="apuntes"/>: los de la cuenta 47080001 de la empresa del ejercicio del expediente, más todos los del
        /// expediente (la consulta de <see cref="LectorSubvencionesCursoSql"/>).
        /// </summary>
        public static SubvencionExpedienteDTO Decidir(string expediente, decimal importe, IEnumerable<ApunteSubvencionCurso> apuntes)
        {
            string exp = NormalizarExpediente(expediente) ?? expediente?.Trim();
            int? anno = AnnoExpediente(exp);
            List<ApunteSubvencionCurso> todos = (apuntes ?? Enumerable.Empty<ApunteSubvencionCurso>()).Where(a => a != null).ToList();
            List<ApunteSubvencionCurso> pagos = todos.Where(a => EsPago(a) && NormalizarExpediente(a.Documento) == exp)
                .OrderBy(a => a.Fecha).ThenBy(a => a.Asiento ?? 0).ThenBy(a => a.NumOrden).ToList();
            List<ApunteSubvencionCurso> concesiones = todos.Where(EsConcesion).ToList();
            var r = new SubvencionExpedienteDTO
            {
                Expediente = exp,
                CuentaSubvencion = CUENTA_SUBVENCION,
                PagosAnteriores = pagos.Select(p => new PagoSubvencionDTO { Fecha = p.Fecha, Importe = Redondear(p.Haber - p.Debe), Concepto = p.Concepto?.Trim(), Asiento = p.Asiento }).ToList(),
                NumeroPago = pagos.Count + 1,
                Delegacion = pagos.Select(p => p.Delegacion?.Trim()).LastOrDefault(d => !string.IsNullOrEmpty(d)) ?? DELEGACION_POR_DEFECTO
            };

            // Ya contabilizado
            ApunteSubvencionCurso repetido = pagos.FirstOrDefault(p => Casa(p.Haber, importe));
            if (pagos.Any())
            {
                r.Encontrado = true;
                r.Curso = pagos.Select(p => CursoDelConcepto(p.Concepto)).FirstOrDefault(c => c != null);
                decimal anticipo = Redondear(pagos[0].Haber);
                r.ImporteSubvencion = Redondear(anticipo / PORCENTAJE_ANTICIPO);
                // El contraste con la concesión del curso, si es inequívoca (todas las del curso por el mismo importe)
                List<decimal> delCurso = r.Curso == null ? new List<decimal>()
                    : concesiones.Where(c => CursoDeConcesion(c) == r.Curso).Select(c => Redondear(c.Debe)).Distinct().ToList();
                if (delCurso.Count == 1 && Math.Abs(delCurso[0] - r.ImporteSubvencion.Value) > TOLERANCIA * 4)
                {
                    return NoContabilizable(r, importe, $"La subvención deducida del anticipo ({Euros(r.ImporteSubvencion.Value)} €) no coincide con la " +
                        $"concesión del curso {r.Curso} ({Euros(delCurso[0])} €): contabilícelo a mano.");
                }
                r.Porcentaje = Porcentaje(importe, r.ImporteSubvencion.Value);
                r.PendienteExpediente = Redondear(r.ImporteSubvencion.Value - r.PagosAnteriores.Sum(p => p.Importe) - importe);
                if (repetido != null)
                {
                    return NoContabilizable(r, importe, $"Ese importe ya está contabilizado en el asiento {repetido.Asiento}.");
                }
                if (r.Curso == null)
                {
                    return NoContabilizable(r, importe, $"No se ha podido sacar el código del curso del concepto de los pagos anteriores del expediente {exp}: " +
                        "contabilícelo a mano.");
                }
                if (r.Porcentaje == null)
                {
                    return NoContabilizable(r, importe, $"El importe no es el 25 % ni el 35 % de la subvención ({Euros(r.ImporteSubvencion.Value)} €): es el pago " +
                        "final o lleva descuentos; contabilícelo a mano.");
                }
                if (r.Porcentaje != PORCENTAJE_INICIO || r.NumeroPago != 2)
                {
                    return NoContabilizable(r, importe, $"Ya hay {pagos.Count} pago(s) del expediente {exp}: este sería el pago {r.NumeroPago}, que no es el " +
                        "35 % de inicio; contabilícelo a mano.");
                }
                r.ConceptoPropuesto = Concepto(r.Porcentaje.Value, r.Curso, anno);
                r.Contabilizable = true;
                return r;
            }

            // Primer pago: una concesión del ejercicio, sin pagos todavía, cuyo 25 % sea el importe
            List<ApunteSubvencionCurso> otrosPagos = todos.Where(a => EsPago(a) && NormalizarExpediente(a.Documento) != exp).ToList();
            var ocupadas = otrosPagos.GroupBy(p => NormalizarExpediente(p.Documento))
                .Select(g =>
                {
                    List<ApunteSubvencionCurso> suyos = g.OrderBy(p => p.Fecha).ThenBy(p => p.Asiento ?? 0).ThenBy(p => p.NumOrden).ToList();
                    return new
                    {
                        Curso = suyos.Select(p => CursoDelConcepto(p.Concepto)).FirstOrDefault(c => c != null),
                        Subvencion = Redondear(suyos[0].Haber / PORCENTAJE_ANTICIPO)
                    };
                }).ToList();
            List<ApunteSubvencionCurso> casan = concesiones.Where(c => Casa(importe, c.Debe * PORCENTAJE_ANTICIPO)).ToList();
            var libres = casan
                .GroupBy(c => new { Curso = CursoDeConcesion(c), Importe = Redondear(c.Debe) })
                .Select(g => new
                {
                    g.Key.Curso,
                    g.Key.Importe,
                    Concesiones = g.OrderBy(c => c.Fecha).ThenBy(c => c.NumOrden).ToList(),
                    Ocupadas = ocupadas.Count(o => o.Curso == g.Key.Curso && Math.Abs(o.Subvencion - g.Key.Importe) <= TOLERANCIA * 4)
                })
                .Where(g => g.Concesiones.Count > g.Ocupadas)
                .ToList();
            if (libres.Count == 0)
            {
                return NoContabilizable(r, importe, $"No hay ningún pago anterior del expediente {exp} en la cuenta {CUENTA_SUBVENCION}: contabilícelo a mano.");
            }
            if (libres.Count > 1)
            {
                return NoContabilizable(r, importe, $"No hay ningún pago anterior del expediente {exp} y el importe es el 25 % de concesiones de cursos " +
                    $"distintos ({string.Join(", ", libres.Select(l => $"{l.Curso} por {Euros(l.Importe)} €"))}): contabilícelo a mano.");
            }
            var elegida = libres[0];
            ApunteSubvencionCurso concesion = elegida.Concesiones[elegida.Ocupadas]; // la primera libre (son equivalentes)
            int quedan = elegida.Concesiones.Count - elegida.Ocupadas;
            r.Encontrado = true;
            r.Curso = elegida.Curso;
            r.ImporteSubvencion = elegida.Importe;
            r.Concesion = new ConcesionSubvencionDTO
            {
                Fecha = concesion.Fecha, Curso = elegida.Curso, Importe = elegida.Importe, Concepto = concesion.Concepto?.Trim(), Asiento = concesion.Asiento
            };
            r.Porcentaje = PORCENTAJE_ANTICIPO;
            r.PendienteExpediente = Redondear(elegida.Importe - importe);
            r.ConceptoPropuesto = Concepto(PORCENTAJE_ANTICIPO, elegida.Curso, anno);
            r.Contabilizable = true;
            r.Aviso = quedan > 1
                ? $"Primer pago del expediente {exp}: hay {quedan} concesiones sin pagos del curso {elegida.Curso} por {Euros(elegida.Importe)} €, " +
                  "equivalentes; se propone una cualquiera de ellas."
                : $"Primer pago del expediente {exp}: se casa con la concesión del curso {elegida.Curso} por {Euros(elegida.Importe)} €" +
                  $"{(concesion.Asiento.HasValue ? $" (asiento {concesion.Asiento})" : string.Empty)}, la única sin pagos cuyo 25 % es este importe.";
            return r;
        }

        private static SubvencionExpedienteDTO NoContabilizable(SubvencionExpedienteDTO r, decimal importe, string motivo)
        {
            r.Contabilizable = false;
            r.ConceptoPropuesto = null;
            r.MotivoNoContabilizable = motivo;
            return r;
        }
    }

    /// <summary>Lo que lee la regla (sustituible en los tests).</summary>
    public interface ILectorSubvencionesCurso
    {
        Task<List<ApunteSubvencionCurso>> Leer(string empresa, string cuenta, string expediente, DateTime desde);
    }

    /// <summary>
    /// UNA consulta parametrizada sobre Contabilidad: los apuntes de la cuenta en la empresa desde el 1 de enero del año del expediente (las
    /// concesiones y los pagos de los demás expedientes, para el primer pago) más todos los del expediente, de la fecha que sean.
    /// </summary>
    public class LectorSubvencionesCursoSql : ILectorSubvencionesCurso
    {
        internal const string SQL = @"
SELECT c.[Nº Orden] AS NumOrden, c.Fecha, c.Debe, c.Haber, RTRIM(c.[Nº Documento]) AS Documento, RTRIM(c.Concepto) AS Concepto, c.Asiento,
       RTRIM(c.[Delegación]) AS Delegacion
FROM dbo.Contabilidad c
WHERE c.Empresa = @Empresa AND c.[Nº Cuenta] = @Cuenta AND (c.Fecha >= @Desde OR c.[Nº Documento] = @Expediente)
ORDER BY c.Fecha, c.[Nº Orden]";

        private readonly Func<NVEntities> contexto;

        public LectorSubvencionesCursoSql(Func<NVEntities> contexto = null)
        {
            this.contexto = contexto ?? (() => new NVEntities());
        }

        public async Task<List<ApunteSubvencionCurso>> Leer(string empresa, string cuenta, string expediente, DateTime desde)
        {
            using (NVEntities db = contexto())
            {
                return await db.Database.SqlQuery<ApunteSubvencionCurso>(SQL,
                        new SqlParameter("@Empresa", System.Data.SqlDbType.Char, 3) { Value = empresa },
                        new SqlParameter("@Cuenta", System.Data.SqlDbType.Char, 10) { Value = cuenta },
                        new SqlParameter("@Desde", System.Data.SqlDbType.DateTime) { Value = desde },
                        new SqlParameter("@Expediente", System.Data.SqlDbType.Char, 10) { Value = (object)expediente ?? DBNull.Value })
                    .ToListAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>GET api/Bancos/SubvencionExpediente: lee y decide (<see cref="ReglaPagoSubvencionCurso"/>).</summary>
    public class ServicioSubvencionesCurso
    {
        private readonly ILectorSubvencionesCurso lector;
        private readonly Func<DateTime> hoy;

        public ServicioSubvencionesCurso(ILectorSubvencionesCurso lector = null, Func<DateTime> hoy = null)
        {
            this.lector = lector ?? new LectorSubvencionesCursoSql();
            this.hoy = hoy ?? (() => DateTime.Today);
        }

        /// <summary>Null si el expediente no se entiende (sin «AAAA/NNNN»).</summary>
        public async Task<SubvencionExpedienteDTO> Leer(string empresa, string expediente, decimal importe)
        {
            string exp = ReglaPagoSubvencionCurso.NormalizarExpediente(expediente);
            if (exp == null)
            {
                return null;
            }
            int anno = ReglaPagoSubvencionCurso.AnnoExpediente(exp) ?? hoy().Year;
            List<ApunteSubvencionCurso> apuntes = await lector.Leer(string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(),
                ReglaPagoSubvencionCurso.CUENTA_SUBVENCION, exp, new DateTime(anno, 1, 1)).ConfigureAwait(false);
            return ReglaPagoSubvencionCurso.Decidir(exp, importe, apuntes);
        }
    }
}
