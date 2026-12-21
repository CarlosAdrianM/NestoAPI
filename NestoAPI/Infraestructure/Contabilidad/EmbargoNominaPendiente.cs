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
    /// GET api/Bancos/EmbargoNominaPendiente (Carlos 21/12/26): el embargo de nómina de un empleado que la nómina dejó al Haber de la
    /// 46500004 («Embargo Miguel (Ayto. Torrejón)», documento «NOMINA») y que el banco todavía no ha saldado, para que la regla del
    /// cuadre de banco de Nesto (ReglaEmbargo) reconozca el cargo con el formato nuevo del banco (17/016, «01600054DIS / TRIBUTOS», sin
    /// nombre ni expediente). Solo lectura.
    /// </summary>
    public class EmbargoNominaPendienteDTO
    {
        public string Empresa { get; set; }
        public string Cuenta { get; set; }
        /// <summary>Siempre en positivo (el valor absoluto del cargo).</summary>
        public decimal Importe { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>La ventana mirada, con los dos días incluidos.</summary>
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        /// <summary>Hay UN embargo pendiente de ese importe (sin ambigüedad): se puede contabilizar con <see cref="Concepto"/>.</summary>
        public bool Encontrado { get; set; }
        /// <summary>Hay pendiente, pero de empleados distintos (conceptos distintos) con el mismo importe: a mano.</summary>
        public bool Dudoso { get; set; }
        /// <summary>Cuántos apuntes de nómina de embargo de ese importe quedan sin saldar en la ventana (Haber − Debe, nunca negativo).</summary>
        public int Pendientes { get; set; }
        /// <summary>El concepto del apunte de nómina («Embargo Miguel (Ayto. Torrejón)»), para el texto del asiento. Null si no se encuentra.</summary>
        public string Concepto { get; set; }
        /// <summary>El «Nº Documento» del apunte de nómina («NOMINA»). Null si no se encuentra.</summary>
        public string Documento { get; set; }
        public DateTime? FechaNomina { get; set; }
        /// <summary>Los apuntes de nómina que pueden estar sin saldar, del más reciente al más antiguo.</summary>
        public List<ApunteEmbargoNomina> Candidatos { get; set; } = new List<ApunteEmbargoNomina>();
        /// <summary>De usted.</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Un apunte de la 46500004 tal como lo lee <see cref="LectorEmbargoNominaSql"/>.</summary>
    public class ApunteEmbargoNomina
    {
        public int NumOrden { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura), Carlos 21/12/26. Desde noviembre de 2026 el banco carga el embargo de nómina como un tributo municipal (17/016,
    /// «01600054DIS / TRIBUTOS»), igual que el IAE, el IBI o las basuras de la empresa: el texto NO lo distingue. Lo único que lo distingue
    /// es la contabilidad: la nómina deja cada mes en la 46500004 un apunte al Haber «Embargo …» y el cargo del banco lo salda con un Debe
    /// del mismo importe. Un cargo es el embargo si hay en la ventana MÁS apuntes al Haber «Embargo…» de ese importe que apuntes al Debe de
    /// ese importe, y todos los que pueden estar sin saldar son del mismo empleado (mismo concepto). Si no, a mano.
    /// </summary>
    public static class ReglaEmbargoNominaPendiente
    {
        public const string CUENTA_EMBARGOS = "46500004";
        /// <summary>
        /// La nómina se contabiliza a fin de mes o el día del pago y el banco carga ese mismo mes: 60 días hacia atrás cubren el embargo del
        /// mes y el del anterior (si el banco cargase con retraso) sin llegar a meses ya cerrados de los que se haya perdido el apunte del Debe.
        /// </summary>
        public const int DIAS_ANTES = 60;
        /// <summary>Por si la nómina del mes se contabiliza unos días DESPUÉS del cargo (y para ver un Debe ya hecho con fecha posterior).</summary>
        public const int DIAS_DESPUES = 5;
        public const string PREFIJO_CONCEPTO = "Embargo";

        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");
        private static readonly Regex ESPACIOS = new Regex(@"\s+", RegexOptions.Compiled);

        public static DateTime Desde(DateTime fecha) => fecha.Date.AddDays(-DIAS_ANTES);
        public static DateTime Hasta(DateTime fecha) => fecha.Date.AddDays(DIAS_DESPUES);

        private static decimal Redondear(decimal importe) => Math.Round(importe, 2, MidpointRounding.AwayFromZero);

        /// <summary>Sin mayúsculas ni espacios de más: para casar el Debe que ya puso esta regla con su apunte de nómina.</summary>
        internal static string Normalizar(string concepto) => ESPACIOS.Replace((concepto ?? string.Empty).Trim(), " ").ToUpperInvariant();

        internal static bool EsNominaEmbargo(ApunteEmbargoNomina a, decimal importe)
            => a != null && a.Haber > 0 && Redondear(a.Haber) == importe
                && (a.Concepto ?? string.Empty).TrimStart().StartsWith(PREFIJO_CONCEPTO, StringComparison.OrdinalIgnoreCase);

        internal static bool EsSaldo(ApunteEmbargoNomina a, decimal importe) => a != null && a.Debe > 0 && Redondear(a.Debe) == importe;

        /// <summary>
        /// LA DECISIÓN. <paramref name="apuntes"/>: los de la 46500004 de la empresa en la ventana (la consulta de
        /// <see cref="LectorEmbargoNominaSql"/>); lo que no sea de ese importe o esté fuera de la ventana se ignora.
        /// </summary>
        public static EmbargoNominaPendienteDTO Decidir(string empresa, decimal importe, DateTime fecha, IEnumerable<ApunteEmbargoNomina> apuntes)
        {
            decimal buscado = Redondear(Math.Abs(importe));
            DateTime desde = Desde(fecha);
            DateTime hasta = Hasta(fecha);
            var r = new EmbargoNominaPendienteDTO
            {
                Empresa = empresa,
                Cuenta = CUENTA_EMBARGOS,
                Importe = buscado,
                Fecha = fecha.Date,
                Desde = desde,
                Hasta = hasta
            };
            List<ApunteEmbargoNomina> enVentana = (apuntes ?? Enumerable.Empty<ApunteEmbargoNomina>())
                .Where(a => a != null && a.Fecha.Date >= desde && a.Fecha.Date <= hasta)
                .ToList();
            List<ApunteEmbargoNomina> nominas = enVentana.Where(a => EsNominaEmbargo(a, buscado)).ToList();
            List<ApunteEmbargoNomina> saldos = enVentana.Where(a => EsSaldo(a, buscado)).ToList();
            string euros = buscado.ToString("N2", es);
            string ventana = $"entre el {desde:dd/MM/yyyy} y el {hasta:dd/MM/yyyy}";

            r.Pendientes = Math.Max(0, nominas.Count - saldos.Count);
            if (nominas.Count == 0)
            {
                r.Mensaje = $"No hay ningún embargo de nómina de {euros} € en la cuenta {CUENTA_EMBARGOS} {ventana}: no es un embargo, contabilícelo a mano.";
                return r;
            }
            if (r.Pendientes == 0)
            {
                r.Mensaje = $"Los embargos de nómina de {euros} € de la cuenta {CUENTA_EMBARGOS} {ventana} ya están saldados: contabilícelo a mano.";
                return r;
            }

            // Primero se casa cada Debe con una nómina del mismo concepto (los que puso esta regla); lo que queda sin casar es lo que puede
            // estar pendiente. Si queda algún Debe sin casar (puesto a mano con otro texto), no se sabe a cuál salda: cuentan todas las que quedan.
            List<ApunteEmbargoNomina> libres = nominas.OrderBy(n => n.Fecha).ThenBy(n => n.NumOrden).ToList();
            int sinCasar = 0;
            foreach (ApunteEmbargoNomina saldo in saldos)
            {
                ApunteEmbargoNomina casada = libres.FirstOrDefault(n => Normalizar(n.Concepto) == Normalizar(saldo.Concepto));
                if (casada != null)
                {
                    libres.Remove(casada);
                }
                else
                {
                    sinCasar++;
                }
            }
            // Los Debe con otro texto (formato antiguo del banco, «Embargo {nombre del juzgado}», o hechos a mano) saldan la nómina más
            // antigua que quede: cada mes se salda el embargo de ese mes. Caso real 21/12/26: nóminas «Embargo Miguel» de septiembre y
            // octubre saldadas con «Embargo Sotillos Bugidos Victor Miguel» y la de noviembre, «Embargo Miguel (Ayto. Torrejón)», pendiente:
            // con otro texto en el concepto no son empleados distintos. Solo si la más antigua comparte día con otra de concepto distinto
            // (dos empleados en la misma nómina) no se sabe a cuál salda y se dejan todas como candidatas.
            for (int i = 0; i < sinCasar && libres.Count > 0; i++)
            {
                ApunteEmbargoNomina masAntigua = libres[0];
                bool otraElMismoDia = libres.Any(n => n.Fecha.Date == masAntigua.Fecha.Date && Normalizar(n.Concepto) != Normalizar(masAntigua.Concepto));
                if (otraElMismoDia)
                {
                    break;
                }
                libres.RemoveAt(0);
            }
            r.Candidatos = libres.OrderByDescending(n => n.Fecha).ThenByDescending(n => n.NumOrden).ToList();
            List<string> conceptos = r.Candidatos.Select(c => Normalizar(c.Concepto)).Distinct().ToList();
            if (conceptos.Count > 1)
            {
                r.Dudoso = true;
                r.Mensaje = $"Hay embargos de nómina de {euros} € sin saldar de empleados distintos " +
                    $"({string.Join(", ", r.Candidatos.Select(c => c.Concepto?.Trim()).Distinct())}): contabilícelo a mano.";
                return r;
            }
            ApunteEmbargoNomina elegido = r.Candidatos[0];
            r.Encontrado = true;
            r.Concepto = elegido.Concepto?.Trim();
            r.Documento = elegido.Documento?.Trim();
            r.FechaNomina = elegido.Fecha.Date;
            r.Mensaje = $"«{r.Concepto}» de {euros} € del {elegido.Fecha:dd/MM/yyyy}" +
                $"{(elegido.Asiento.HasValue ? $" (asiento {elegido.Asiento})" : string.Empty)}, sin saldar.";
            return r;
        }
    }

    /// <summary>Lo que lee la regla (sustituible en los tests).</summary>
    public interface ILectorEmbargoNomina
    {
        Task<List<ApunteEmbargoNomina>> Leer(string empresa, string cuenta, decimal importe, DateTime desde, DateTime hasta);
    }

    /// <summary>UNA consulta parametrizada sobre Contabilidad: los apuntes de la cuenta en la ventana con ese importe al Debe o al Haber.</summary>
    public class LectorEmbargoNominaSql : ILectorEmbargoNomina
    {
        internal const string SQL = @"
SELECT c.[Nº Orden] AS NumOrden, c.Fecha, c.Debe, c.Haber, RTRIM(c.[Nº Documento]) AS Documento, RTRIM(c.Concepto) AS Concepto, c.Asiento
FROM dbo.Contabilidad c
WHERE c.Empresa = @Empresa AND c.[Nº Cuenta] = @Cuenta AND c.Fecha >= @Desde AND c.Fecha < @Hasta
  AND (c.Debe = @Importe OR c.Haber = @Importe)
ORDER BY c.Fecha, c.[Nº Orden]";

        private readonly Func<NVEntities> contexto;

        public LectorEmbargoNominaSql(Func<NVEntities> contexto = null)
        {
            this.contexto = contexto ?? (() => new NVEntities());
        }

        /// <summary><paramref name="hasta"/> incluido (se pasa a la consulta como el día siguiente, sin incluir).</summary>
        public async Task<List<ApunteEmbargoNomina>> Leer(string empresa, string cuenta, decimal importe, DateTime desde, DateTime hasta)
        {
            using (NVEntities db = contexto())
            {
                return await db.Database.SqlQuery<ApunteEmbargoNomina>(SQL,
                        new SqlParameter("@Empresa", System.Data.SqlDbType.Char, 3) { Value = empresa },
                        new SqlParameter("@Cuenta", System.Data.SqlDbType.Char, 10) { Value = cuenta },
                        new SqlParameter("@Desde", System.Data.SqlDbType.DateTime) { Value = desde.Date },
                        new SqlParameter("@Hasta", System.Data.SqlDbType.DateTime) { Value = hasta.Date.AddDays(1) },
                        new SqlParameter("@Importe", System.Data.SqlDbType.Money) { Value = Math.Abs(importe) })
                    .ToListAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>GET api/Bancos/EmbargoNominaPendiente: lee y decide (<see cref="ReglaEmbargoNominaPendiente"/>).</summary>
    public class ServicioEmbargoNominaPendiente
    {
        private readonly ILectorEmbargoNomina lector;

        public ServicioEmbargoNominaPendiente(ILectorEmbargoNomina lector = null)
        {
            this.lector = lector ?? new LectorEmbargoNominaSql();
        }

        public async Task<EmbargoNominaPendienteDTO> Buscar(string empresa, decimal importe, DateTime fecha)
        {
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            decimal buscado = Math.Round(Math.Abs(importe), 2, MidpointRounding.AwayFromZero);
            List<ApunteEmbargoNomina> apuntes = await lector.Leer(emp, ReglaEmbargoNominaPendiente.CUENTA_EMBARGOS, buscado,
                ReglaEmbargoNominaPendiente.Desde(fecha), ReglaEmbargoNominaPendiente.Hasta(fecha)).ConfigureAwait(false);
            return ReglaEmbargoNominaPendiente.Decidir(emp, importe, fecha, apuntes);
        }
    }
}
