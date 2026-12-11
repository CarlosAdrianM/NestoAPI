using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    /// <summary>
    /// NestoAPI#914 (encuestas, corte E1): EL GOBERNADOR. Toda encuesta pasa por aquí. PURO: dado el historial de encuestas de un cliente, su
    /// situación y las candidatas de un día, elige como mucho UNA y dice por qué las demás no. Reglas (Carlos 27/11/26 y 04/12/26):
    /// <list type="number">
    /// <item>Fuera quien tenga baja de comunicaciones (<see cref="MotivoDescarteEncuesta.Baja"/>) o un impago en gestión (<see cref="MotivoDescarteEncuesta.Impago"/>).</item>
    /// <item>Días desde la última encuesta según si la contestó (<see cref="Intervalo"/>): contestada, <c>diasEntre</c> (60; nunca menos de
    /// <see cref="ParametrosEncuestas.DIAS_ENTRE_MINIMO"/>); sin contestar, <c>diasEntreSinRespuesta</c> (30); con
    /// <see cref="SIN_CONTESTAR_PARA_FRENO"/> o más enviadas seguidas sin contestar, <see cref="INTERVALO_FRENO_DIAS"/>.</item>
    /// <item>Nunca el mismo tema dos veces seguidas ni el mismo tema en menos de 12 meses (en el de Vendedor, por vendedor: <see cref="CandidataEncuesta.ClaveTema"/>).</item>
    /// <item>Sin canal (ni push ni correo válido), fuera.</item>
    /// <item>Entre las que quedan: problema resuelto &gt; un cambio &gt; una primera vez &gt; el resto; a igualdad, el tema por el que hace más
    /// tiempo que no se le pregunta (nunca = el que más); después, el evento más reciente.</item>
    /// <item>Y en el día entero, como mucho el tope diario (<see cref="ReglaTopeDiarioEncuestas"/>), con el mismo orden de prioridad.</item>
    /// </list>
    /// </summary>
    public static class GobernadorEncuestas
    {
        public const int MESES_SIN_REPETIR_TEMA = 12;
        /// <summary>
        /// FRENO (decisión del agente, 04/12/26, NO de Carlos): con tantas encuestas ENVIADAS seguidas sin contestar (las de sombra no cuentan
        /// ni cortan la racha; una contestada la corta), el intervalo pasa a <see cref="INTERVALO_FRENO_DIAS"/>. Sustituye a la duplicación por
        /// ignoradas del 27/11.
        /// </summary>
        public const int SIN_CONTESTAR_PARA_FRENO = 4;
        /// <summary>El intervalo del freno (decisión del agente). Nunca por debajo del de contestada.</summary>
        public const int INTERVALO_FRENO_DIAS = 90;

        /// <summary>El intervalo de contestada con el suelo aplicado (ningún valor lo baja de 30).</summary>
        public static int ConSuelo(int diasEntre) => Math.Max(diasEntre, ParametrosEncuestas.DIAS_ENTRE_MINIMO);

        /// <summary>El intervalo sin respuesta con sus límites: nunca menos de 14 ni más que el de contestada (con su suelo).</summary>
        public static int SinRespuestaConLimites(int diasEntreSinRespuesta, int diasEntre) =>
            Math.Min(Math.Max(diasEntreSinRespuesta, ParametrosEncuestas.DIAS_ENTRE_SIN_RESPUESTA_MINIMO), ConSuelo(diasEntre));

        /// <summary>
        /// El intervalo que toca con ese historial (Carlos 04/12/26: «depende de si ha contestado o no»):
        /// <list type="bullet">
        /// <item>Sin historial o la ÚLTIMA contestada: el de contestada (<paramref name="diasEntre"/>, con suelo).</item>
        /// <item>La última sin contestar (también las de sombra, que nunca se contestan: así la simulación da el volumen máximo): el sin
        /// respuesta (<paramref name="diasEntreSinRespuesta"/>, con sus límites).</item>
        /// <item>Con <see cref="SIN_CONTESTAR_PARA_FRENO"/> o más ENVIADAS seguidas sin contestar: <see cref="INTERVALO_FRENO_DIAS"/> (o el de
        /// contestada si es mayor).</item>
        /// </list>
        /// </summary>
        public static int Intervalo(IEnumerable<EncuestaHistorial> historial, int diasEntre, int diasEntreSinRespuesta)
        {
            int contestada = ConSuelo(diasEntre);
            List<EncuestaHistorial> previas = (historial ?? Enumerable.Empty<EncuestaHistorial>()).Where(h => h != null)
                .OrderByDescending(h => h.Dia).ToList();
            EncuestaHistorial ultima = previas.FirstOrDefault();
            if (ultima == null || ultima.Contestada)
            {
                return contestada;
            }
            int sinContestarSeguidas = 0;
            foreach (EncuestaHistorial h in previas)
            {
                if (h.Contestada)
                {
                    break;
                }
                if (h.Enviada)
                {
                    sinContestarSeguidas++;
                }
            }
            return sinContestarSeguidas >= SIN_CONTESTAR_PARA_FRENO
                ? Math.Max(INTERVALO_FRENO_DIAS, contestada)
                : SinRespuestaConLimites(diasEntreSinRespuesta, diasEntre);
        }

        /// <summary>Las candidatas de UN cliente para UN día.</summary>
        public static DecisionEncuestaCliente Decidir(DateTime dia, IReadOnlyCollection<EncuestaHistorial> historial,
            SituacionClienteEncuesta situacion, IReadOnlyCollection<CandidataEncuesta> candidatas, int diasEntre, int diasEntreSinRespuesta)
        {
            dia = dia.Date;
            List<EncuestaHistorial> previas = (historial ?? new List<EncuestaHistorial>()).Where(h => h != null && h.Dia.Date <= dia)
                .OrderByDescending(h => h.Dia).ToList();
            var decision = new DecisionEncuestaCliente { IntervaloDias = Intervalo(previas, diasEntre, diasEntreSinRespuesta) };
            EncuestaHistorial ultima = previas.FirstOrDefault();
            bool enTope = ultima != null && (dia - ultima.Dia.Date).TotalDays < decision.IntervaloDias;
            DateTime haceUnAno = dia.AddMonths(-MESES_SIN_REPETIR_TEMA);

            var validas = new List<CandidataEncuesta>();
            foreach (CandidataEncuesta c in (candidatas ?? new List<CandidataEncuesta>()).Where(c => c != null))
            {
                MotivoDescarteEncuesta? motivo = null;
                if (situacion?.DeBaja == true)
                {
                    motivo = MotivoDescarteEncuesta.Baja;
                }
                else if (situacion?.ImpagoEnGestion == true)
                {
                    motivo = MotivoDescarteEncuesta.Impago;
                }
                else if (enTope)
                {
                    motivo = MotivoDescarteEncuesta.TopeEntreEncuestas;
                }
                else if (EsTemaRepetido(c.ClaveTema, ultima, previas, haceUnAno))
                {
                    motivo = MotivoDescarteEncuesta.TemaRepetido;
                }
                else if (string.IsNullOrWhiteSpace(c.Canal) || c.Canal == CanalesEncuesta.SIN_CANAL)
                {
                    motivo = MotivoDescarteEncuesta.SinCanal;
                }
                if (motivo.HasValue)
                {
                    decision.Descartes.Add(new KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>(c, motivo.Value));
                }
                else
                {
                    validas.Add(c);
                }
            }

            List<CandidataEncuesta> ordenadas = Ordenar(validas, previas);
            decision.Elegida = ordenadas.FirstOrDefault();
            if (decision.Elegida != null)
            {
                decision.UltimaVezTemaElegida = UltimaDelTema(previas, decision.Elegida.Tema);
            }
            foreach (CandidataEncuesta otra in ordenadas.Skip(1))
            {
                decision.Descartes.Add(new KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>(otra, MotivoDescarteEncuesta.OtraCandidataElegida));
            }
            return decision;
        }

        internal static bool EsTemaRepetido(string clave, EncuestaHistorial ultima, IEnumerable<EncuestaHistorial> previas, DateTime haceUnAno)
        {
            if (ultima != null && string.Equals(ultima.ClaveTema, clave, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return previas.Any(h => string.Equals(h.ClaveTema, clave, StringComparison.OrdinalIgnoreCase) && h.Dia.Date > haceUnAno);
        }

        private static DateTime UltimaDelTema(IEnumerable<EncuestaHistorial> previas, TemaEncuesta tema) =>
            previas.Where(h => h.Tema == tema).Select(h => h.Dia).DefaultIfEmpty(DateTime.MinValue).Max();

        /// <summary>Por prioridad (la primera gana). Determinista.</summary>
        internal static List<CandidataEncuesta> Ordenar(IEnumerable<CandidataEncuesta> candidatas, IReadOnlyCollection<EncuestaHistorial> previas)
        {
            return candidatas
                .OrderBy(c => (int)c.Clase)
                .ThenBy(c => UltimaDelTema(previas, c.Tema))
                .ThenByDescending(c => c.FechaEvento)
                .ThenBy(c => (int)c.Tema)
                .ThenBy(c => c.Origen, StringComparer.Ordinal)
                .ThenBy(c => c.Pedido ?? int.MaxValue)
                .ThenBy(c => c.Vendedor ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(c => c.Contacto ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Un día entero: agrupa las candidatas por cliente, decide cada uno con su historial (el de <paramref name="historial"/>, que NO se
        /// modifica: quien llama añade las elegidas si sigue simulando) y, al final, aplica el tope diario (<see cref="ReglaTopeDiarioEncuestas"/>).
        /// </summary>
        public static List<DecisionEncuestaCliente> DecidirDia(DateTime dia, IEnumerable<CandidataEncuesta> candidatas,
            IReadOnlyDictionary<string, List<EncuestaHistorial>> historial, Func<string, SituacionClienteEncuesta> situacion, int diasEntre,
            int diasEntreSinRespuesta, int topeDiario)
        {
            var decisiones = new List<DecisionEncuestaCliente>();
            foreach (IGrouping<string, CandidataEncuesta> cliente in (candidatas ?? Enumerable.Empty<CandidataEncuesta>())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Cliente))
                .Where(c => !ReglaClientesFueraDeCalidad.Excluido(c.Cliente)) // El Edén no es candidata (Carlos 11/12/26)
                .GroupBy(c => c.Cliente.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                List<EncuestaHistorial> suyo = null;
                _ = historial != null && historial.TryGetValue(cliente.Key, out suyo);
                decisiones.Add(Decidir(dia, suyo, situacion?.Invoke(cliente.Key), cliente.ToList(), diasEntre, diasEntreSinRespuesta));
            }
            _ = ReglaTopeDiarioEncuestas.Aplicar(decisiones, topeDiario);
            return decisiones;
        }
    }

    /// <summary>
    /// NestoAPI#914 (encuestas): TOPE DIARIO (Carlos 04/12/26: «70 no lo veo excesivo, si ponemos tope que sea por encima de eso, cuando pueda
    /// dar problemas de spam»; parámetro Calidad.EncuestasTopeDiario, 150 sin fila, nunca menos de 70). Con las encuestas del día ya decididas
    /// cliente a cliente, si pasan del tope se quedan las de más prioridad (EL MISMO orden que usa el gobernador entre candidatas: clase, el
    /// tema por el que hace más que no se le pregunta a ESE cliente, el evento más reciente, tema, fuente, pedido, vendedor, contacto; y, para
    /// que sea determinista entre clientes, el cliente) y las demás pasan a descartes con <see cref="MotivoDescarteEncuesta.TopeDiario"/>. PURA.
    /// </summary>
    public static class ReglaTopeDiarioEncuestas
    {
        /// <summary>Deja como mucho <paramref name="tope"/> elegidas (tope ≤ 0 = sin tope). Devuelve cuántas ha quitado.</summary>
        public static int Aplicar(IList<DecisionEncuestaCliente> decisiones, int tope)
        {
            if (decisiones == null || tope <= 0)
            {
                return 0;
            }
            List<DecisionEncuestaCliente> fuera = decisiones.Where(d => d?.Elegida != null)
                .OrderBy(d => (int)d.Elegida.Clase)
                .ThenBy(d => d.UltimaVezTemaElegida)
                .ThenByDescending(d => d.Elegida.FechaEvento)
                .ThenBy(d => (int)d.Elegida.Tema)
                .ThenBy(d => d.Elegida.Origen, StringComparer.Ordinal)
                .ThenBy(d => d.Elegida.Pedido ?? int.MaxValue)
                .ThenBy(d => d.Elegida.Vendedor ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(d => d.Elegida.Contacto ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(d => d.Elegida.Cliente ?? string.Empty, StringComparer.Ordinal)
                .Skip(tope)
                .ToList();
            foreach (DecisionEncuestaCliente d in fuera)
            {
                d.Descartes.Add(new KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>(d.Elegida, MotivoDescarteEncuesta.TopeDiario));
                d.Elegida = null;
            }
            return fuera.Count;
        }
    }
}
