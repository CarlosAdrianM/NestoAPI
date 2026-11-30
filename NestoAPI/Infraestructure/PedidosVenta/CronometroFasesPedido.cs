using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedidos 932041 y 932042 (30/11/26): el POST de un pedido de 16 líneas tardó 12 s. Para saber DÓNDE con datos de producción, el
    /// alta del pedido apunta cuánto se va en cada fase y, solo si el total pasa de <see cref="UMBRAL"/>, deja una línea informativa
    /// «[Pedido lento]» en ELMAH con el desglose. No cambia nada del pedido; medir cuesta lo que un Stopwatch.
    /// </summary>
    public sealed class CronometroFasesPedido
    {
        /// <summary>A partir de cuánto se apunta en ELMAH (fácil de cambiar).</summary>
        public static readonly TimeSpan UMBRAL = TimeSpan.FromSeconds(5);

        public const string PREFIJO_TRAZA = "[Pedido lento]";

        private readonly Func<TimeSpan> transcurrido;
        private readonly List<KeyValuePair<string, TimeSpan>> fases = new List<KeyValuePair<string, TimeSpan>>();
        private TimeSpan ultimaMarca = TimeSpan.Zero;

        public CronometroFasesPedido(Func<TimeSpan> transcurrido)
        {
            this.transcurrido = transcurrido ?? throw new ArgumentNullException(nameof(transcurrido));
        }

        public static CronometroFasesPedido Iniciar()
        {
            Stopwatch reloj = Stopwatch.StartNew();
            return new CronometroFasesPedido(() => reloj.Elapsed);
        }

        public TimeSpan Total => transcurrido();

        public IReadOnlyList<KeyValuePair<string, TimeSpan>> Fases => fases;

        /// <summary>Cierra la fase <paramref name="fase"/>: lo transcurrido desde la marca anterior. Si se repite, se suma.</summary>
        public void Marcar(string fase)
        {
            TimeSpan ahora = transcurrido();
            TimeSpan duracion = ahora - ultimaMarca;
            ultimaMarca = ahora;
            int i = fases.FindIndex(f => f.Key == fase);
            if (i >= 0)
            {
                fases[i] = new KeyValuePair<string, TimeSpan>(fase, fases[i].Value + duracion);
            }
            else
            {
                fases.Add(new KeyValuePair<string, TimeSpan>(fase, duracion));
            }
        }

        /// <summary>
        /// El mensaje para ELMAH si el total pasa del umbral; null si no. Pura (salvo el reloj). Las fases van en orden de ejecución y
        /// la más lenta se nombra al principio.
        /// </summary>
        public string MensajeSiLento(int numero, string cliente, string contacto, int lineas, string usuario, TimeSpan? umbral = null)
        {
            TimeSpan total = Total;
            if (total <= (umbral ?? UMBRAL))
            {
                return null;
            }
            CultureInfo es = CultureInfo.GetCultureInfo("es-ES");
            string Seg(TimeSpan t) => t.TotalSeconds.ToString("0.00", es) + " s";
            KeyValuePair<string, TimeSpan> peor = fases.OrderByDescending(f => f.Value).FirstOrDefault();
            string desglose = string.Join(" · ", fases.Select(f => $"{f.Key} {Seg(f.Value)}"));
            TimeSpan sinFase = total - ultimaMarca;
            if (sinFase > TimeSpan.FromMilliseconds(50))
            {
                desglose += $" · (resto) {Seg(sinFase)}";
            }
            return $"{PREFIJO_TRAZA} Pedido {numero} del cliente {cliente?.Trim()}/{contacto?.Trim()} ({lineas} líneas, usuario {usuario?.Trim()}): " +
                $"{Seg(total)} en crearse" + (peor.Key != null ? $"; lo más lento, {peor.Key} ({Seg(peor.Value)})" : "") + $". {desglose}";
        }
    }
}
