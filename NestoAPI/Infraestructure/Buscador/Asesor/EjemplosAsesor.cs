using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    public class EjemplosAsesorDTO
    {
        public List<string> Ejemplos { get; set; } = new List<string>();
    }

    /// <summary>
    /// LA REGLA de los ejemplos del texto de fondo del buscador (pura; Carlos 30/12/26): preguntas reales que se pueden enseñar a otros con la
    /// misma privacidad que los retos (<see cref="ReglaRetoAsesor.MotivoNoApta"/>), que son preguntas de verdad
    /// (<see cref="ReglaPuntosAsesor.MotivoNoPuntua"/>), que caben en la caja y que el asesor supo contestar. Las cuentas de prueba SÍ valen
    /// como origen: aquí no se puntúa a nadie.
    /// </summary>
    public static class ReglaEjemplosAsesor
    {
        public const int LARGO_MAXIMO = 90;
        public const int MAXIMO = 50;
        public const int MAXIMO_POR_DEFECTO = 20;

        public static int Cuantos(int? maximo) => Math.Max(1, Math.Min(MAXIMO, maximo ?? MAXIMO_POR_DEFECTO));

        /// <summary>El texto en una línea, sin espacios repetidos.</summary>
        internal static string EnUnaLinea(string s) => string.Join(" ", (s ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>Para no repetir: sin mayúsculas, tildes, signos ni espacios.</summary>
        internal static string Huella(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in ReglaRetoAsesor.SinTildes(s).Where(char.IsLetterOrDigit))
            {
                b.Append(char.ToLowerInvariant(c));
            }
            return b.ToString();
        }

        public static bool EsApto(MensajeJuegoAsesor m)
        {
            if (m == null || m.EsContinuacion || !string.IsNullOrWhiteSpace(m.Cliente) || m.AptoForzado == false)
            {
                return false;
            }
            string corte = RespuestaGuardadaAsesor.Corte(m.Detalle);
            string pregunta = EnUnaLinea(m.Pregunta);
            if (corte != null || pregunta.Length > LARGO_MAXIMO || !ReglaRetoAsesor.EsApta(pregunta) || ReglaPuntosAsesor.MotivoNoPuntua(pregunta, corte) != null)
            {
                return false;
            }
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(m.Respuesta);
            return r.Tipo == TiposPreguntaAsesor.RECOMENDAR ? r.Opciones.Count > 0
                : r.Tipo == TiposPreguntaAsesor.DUDA && !string.IsNullOrWhiteSpace(r.Respuesta) && r.Sabe != "no";
        }

        /// <summary>Las preguntas aptas, sin repetidas (se queda la primera que viene).</summary>
        public static List<string> Aptas(IEnumerable<MensajeJuegoAsesor> mensajes) =>
            (mensajes ?? Enumerable.Empty<MensajeJuegoAsesor>()).Where(EsApto).Select(m => EnUnaLinea(m.Pregunta))
                .GroupBy(Huella).Select(g => g.First()).ToList();

        /// <summary>Una muestra al azar, sin repetir (Fisher-Yates parcial).</summary>
        public static List<string> Muestra(IReadOnlyList<string> aptas, int cuantas, Random azar)
        {
            List<string> r = (aptas ?? new List<string>()).ToList();
            int n = Math.Min(Math.Max(0, cuantas), r.Count);
            for (int i = 0; i < n; i++)
            {
                int j = azar.Next(i, r.Count);
                string t = r[i];
                r[i] = r[j];
                r[j] = t;
            }
            return r.Take(n).ToList();
        }
    }

    /// <summary>Las preguntas aptas en memoria (compartidas por todas las peticiones).</summary>
    public class CacheEjemplosAsesor
    {
        public static readonly CacheEjemplosAsesor Instancia = new CacheEjemplosAsesor();

        internal readonly SemaphoreSlim Turno = new SemaphoreSlim(1, 1);
        internal volatile IReadOnlyList<string> Aptas;
        internal DateTime Caduca = DateTime.MinValue;
    }

    /// <summary>
    /// Los ejemplos: de las aptas en memoria (<see cref="MINUTOS_CACHE"/> minutos), una muestra al azar en cada llamada. Nunca lanza: si no se
    /// pueden leer, los que hubiera o ninguno, y no se vuelve a intentar hasta dentro de <see cref="MINUTOS_TRAS_FALLO"/> minuto.
    /// </summary>
    public class ServicioEjemplosAsesor
    {
        public const int MINUTOS_CACHE = 15;
        public const int MINUTOS_TRAS_FALLO = 1;

        private static int semilla = Environment.TickCount;

        private readonly Func<IRepositorioJuegoAsesor> repositorio;
        private readonly CacheEjemplosAsesor cache;
        private readonly Func<DateTime> ahora;
        private readonly Random azar;
        private readonly Action<Exception> registrar;

        public ServicioEjemplosAsesor(Func<IRepositorioJuegoAsesor> repositorio, CacheEjemplosAsesor cache = null, Func<DateTime> ahora = null, Random azar = null,
            Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.cache = cache ?? CacheEjemplosAsesor.Instancia;
            this.ahora = ahora ?? (() => DateTime.UtcNow);
            this.azar = azar ?? new Random(Interlocked.Increment(ref semilla));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, "Sistema (asesor)"));
        }

        public async Task<EjemplosAsesorDTO> EjemplosAsync(int? maximo) => new EjemplosAsesorDTO
        {
            Ejemplos = ReglaEjemplosAsesor.Muestra(await Aptas().ConfigureAwait(false), ReglaEjemplosAsesor.Cuantos(maximo), azar)
        };

        private async Task<IReadOnlyList<string>> Aptas()
        {
            await cache.Turno.WaitAsync().ConfigureAwait(false);
            try
            {
                if (cache.Aptas == null || ahora() >= cache.Caduca)
                {
                    try
                    {
                        cache.Aptas = ReglaEjemplosAsesor.Aptas(await repositorio().LeerCandidatosEjemplosAsync().ConfigureAwait(false));
                        cache.Caduca = ahora().AddMinutes(MINUTOS_CACHE);
                    }
                    catch (Exception ex)
                    {
                        cache.Aptas = cache.Aptas ?? new List<string>();
                        cache.Caduca = ahora().AddMinutes(MINUTOS_TRAS_FALLO);
                        if (!(ex is AsesorSinTablasException) && !(ex is AsesorJuegoSinTablasException))
                        {
                            registrar(new Exception("[Buscador asesor] No se han podido leer los ejemplos: " + ex.Message, ex));
                        }
                    }
                }
                return cache.Aptas;
            }
            finally
            {
                _ = cache.Turno.Release();
            }
        }
    }
}
