using System;
using System.Collections.Generic;
using System.Globalization;

namespace NestoAPI.Infraestructure.CorreosPostCompra
{
    /// <summary>Los estados del veredicto del recordatorio de reposición (Carlos 10/12/26).</summary>
    public static class EstadosVeredictoReposicion
    {
        /// <summary>Menos de <see cref="ReglaVeredictoRecordatorioReposicion.MINIMO_PRODUCTOS"/> productos en algún grupo.</summary>
        public const string SIN_DATOS = "SinDatos";
        /// <summary>Lo «defendible ante los vendedores»: va a mejor, pero todavía no está demostrado.</summary>
        public const string TENDENCIA_POSITIVA = "TendenciaPositiva";
        public const string MEJORA_CLARA = "MejoraClara";
        public const string CONTRAPRODUCENTE = "Contraproducente";
        /// <summary>Muestra de sobra y, como mucho, una mejora por debajo de lo que merece la pena.</summary>
        public const string SIN_EFECTO = "SinEfecto";
        public const string SIN_CONCLUIR = "SinConcluir";

        /// <summary>Los que merecen un correo aparte a Carlos cuando se llega a ellos.</summary>
        public static readonly IReadOnlyCollection<string> AVISABLES = new[] { TENDENCIA_POSITIVA, MEJORA_CLARA, CONTRAPRODUCENTE, SIN_EFECTO };

        public static bool EsAvisable(string estado) => estado != null && ((ICollection<string>)AVISABLES).Contains(estado);
    }

    /// <summary>El veredicto de la conversión del recordatorio de reposición, con los números en los que se apoya.</summary>
    public class VeredictoRecordatorioReposicionDTO
    {
        /// <summary>Uno de <see cref="EstadosVeredictoReposicion"/>.</summary>
        public string Estado { get; set; }
        /// <summary>La frase para Carlos (con los números y sin presumir de más certeza de la que hay).</summary>
        public string Explicacion { get; set; }
        public int EnviadoProductos { get; set; }
        public int EnviadoRecomprados { get; set; }
        public int ControlProductos { get; set; }
        public int ControlRecomprados { get; set; }
        public decimal? EnviadoPorcentaje { get; set; }
        public decimal? ControlPorcentaje { get; set; }
        /// <summary>Enviado − Control, en puntos (un decimal).</summary>
        public decimal? DiferenciaPuntos { get; set; }
        /// <summary>Test exacto de Fisher, bilateral (4 decimales). Null sin productos en algún grupo.</summary>
        public double? PValorBilateral { get; set; }
        /// <summary>Test exacto de Fisher, unilateral «Enviado recompra más que Control» (4 decimales).</summary>
        public double? PValorUnilateral { get; set; }
        /// <summary>Intervalo de confianza del 95 % de la diferencia, en puntos (Newcombe, con los de Wilson de cada grupo).</summary>
        public decimal? IntervaloInferiorPuntos { get; set; }
        public decimal? IntervaloSuperiorPuntos { get; set; }
        /// <summary>
        /// Cuántos productos de control más harían falta, más o menos, para poder concluir si la diferencia observada se mantuviera
        /// (y al mismo ritmo de enviados por cada uno de control). 0 si ya está concluido; null si no se puede calcular.
        /// </summary>
        public int? FaltanControlParaConcluir { get; set; }
    }

    /// <summary>
    /// Carlos (10/12/26): ¿demuestra ya el recordatorio de reposición algo? Pura: a partir de los productos de ventana cerrada de
    /// Enviado y Control (los de <see cref="InformeConversionRecordatorioReposicion"/>) da un estado de
    /// <see cref="EstadosVeredictoReposicion"/> y la frase que lo explica.
    ///
    /// OJO con la certeza: la unidad son los PRODUCTOS recordados, no los clientes, y un cliente puede tener varios en el mismo
    /// correo (hasta <see cref="CalculadoraReposicion.MAXIMO_PRODUCTOS_POR_CORREO"/>) y en semanas distintas. No son independientes
    /// (si un cliente vuelve a pedir, suele pedir varios a la vez), así que el p-valor y el intervalo salen algo más optimistas de lo
    /// que son. Por eso los umbrales son conservadores y el texto lo dice. Tampoco se corrige por mirar los datos cada semana: un
    /// «MejoraClara» que aparece una semana y desaparece la siguiente no es una prueba.
    ///
    /// Estadística: test exacto de Fisher (hipergeométrica con logaritmos de factoriales, sin librerías; el bilateral suma las
    /// tablas no más probables que la observada, como R) e intervalo de la diferencia de Newcombe (método 10, con los intervalos de
    /// Wilson de cada grupo), que se porta bien con muestras pequeñas y porcentajes cerca de 0.
    /// </summary>
    public static class ReglaVeredictoRecordatorioReposicion
    {
        /// <summary>Por debajo, en cualquiera de los dos grupos: <see cref="EstadosVeredictoReposicion.SIN_DATOS"/>.</summary>
        public const int MINIMO_PRODUCTOS = 30;
        /// <summary>Diferencia mínima (en puntos) para hablar de tendencia positiva, y la mejora mínima que merece la pena.</summary>
        public const decimal DIFERENCIA_MINIMA_PUNTOS = 5m;
        /// <summary>p unilateral máximo de la tendencia positiva: un indicio, no una prueba.</summary>
        public const double P_TENDENCIA = 0.15;
        /// <summary>p bilateral por debajo del cual se da por demostrado (a mejor o a peor).</summary>
        public const double P_CLARO = 0.05;
        /// <summary>Productos en cada grupo para poder decir que no hace nada.</summary>
        public const int MINIMO_PRODUCTOS_SIN_EFECTO = 150;
        /// <summary>z del 95 % bilateral.</summary>
        internal const double Z_95 = 1.959963984540054;
        /// <summary>Por encima, «faltan» no es una cifra útil: null.</summary>
        internal const int MAXIMO_FALTAN = 1000000;

        internal const string ADVERTENCIA = " Ojo: se cuentan productos y un cliente puede tener varios, así que la certeza real es algo menor que la que indica el p-valor.";

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        /// <param name="enviadoProductos">Productos recordados (grupo Enviado) con la ventana cerrada.</param>
        /// <param name="enviadoRecomprados">De ellos, los que el cliente volvió a pedir en la ventana.</param>
        /// <param name="controlProductos">Productos del grupo de control con la ventana cerrada.</param>
        /// <param name="controlRecomprados">De ellos, los que el cliente volvió a pedir.</param>
        public static VeredictoRecordatorioReposicionDTO Evaluar(int enviadoProductos, int enviadoRecomprados, int controlProductos, int controlRecomprados)
        {
            int n1 = Math.Max(0, enviadoProductos);
            int n2 = Math.Max(0, controlProductos);
            int a = Math.Min(Math.Max(0, enviadoRecomprados), n1);
            int c = Math.Min(Math.Max(0, controlRecomprados), n2);

            var v = new VeredictoRecordatorioReposicionDTO
            {
                EnviadoProductos = n1,
                EnviadoRecomprados = a,
                ControlProductos = n2,
                ControlRecomprados = c,
                EnviadoPorcentaje = Porcentaje(a, n1),
                ControlPorcentaje = Porcentaje(c, n2)
            };
            if (n1 > 0 && n2 > 0)
            {
                double p1 = (double)a / n1;
                double p2 = (double)c / n2;
                v.DiferenciaPuntos = Math.Round((decimal)((p1 - p2) * 100), 1, MidpointRounding.AwayFromZero);
                FisherExacto(a, n1, c, n2, out double bilateral, out double mayor);
                v.PValorBilateral = Math.Round(bilateral, 4, MidpointRounding.AwayFromZero);
                v.PValorUnilateral = Math.Round(mayor, 4, MidpointRounding.AwayFromZero);
                IntervaloNewcombe(a, n1, c, n2, out double inferior, out double superior);
                v.IntervaloInferiorPuntos = Math.Round((decimal)(inferior * 100), 1, MidpointRounding.AwayFromZero);
                v.IntervaloSuperiorPuntos = Math.Round((decimal)(superior * 100), 1, MidpointRounding.AwayFromZero);
            }

            v.Estado = Estado(v);
            v.FaltanControlParaConcluir = FaltanControl(v.Estado, a, n1, c, n2);
            v.Explicacion = Explicar(v);
            return v;
        }

        private static string Estado(VeredictoRecordatorioReposicionDTO v)
        {
            if (v.EnviadoProductos < MINIMO_PRODUCTOS || v.ControlProductos < MINIMO_PRODUCTOS || !v.PValorBilateral.HasValue)
            {
                return EstadosVeredictoReposicion.SIN_DATOS;
            }
            double p1 = (double)v.EnviadoRecomprados / v.EnviadoProductos;
            double p2 = (double)v.ControlRecomprados / v.ControlProductos;
            if (p1 > p2 && v.PValorBilateral.Value < P_CLARO)
            {
                return EstadosVeredictoReposicion.MEJORA_CLARA;
            }
            if (p1 < p2 && v.PValorBilateral.Value < P_CLARO)
            {
                return EstadosVeredictoReposicion.CONTRAPRODUCENTE;
            }
            if (v.EnviadoProductos >= MINIMO_PRODUCTOS_SIN_EFECTO && v.ControlProductos >= MINIMO_PRODUCTOS_SIN_EFECTO
                && v.IntervaloSuperiorPuntos.HasValue && v.IntervaloSuperiorPuntos.Value < DIFERENCIA_MINIMA_PUNTOS)
            {
                return EstadosVeredictoReposicion.SIN_EFECTO;
            }
            if (v.DiferenciaPuntos >= DIFERENCIA_MINIMA_PUNTOS && v.PValorUnilateral.HasValue && v.PValorUnilateral.Value <= P_TENDENCIA)
            {
                return EstadosVeredictoReposicion.TENDENCIA_POSITIVA;
            }
            return EstadosVeredictoReposicion.SIN_CONCLUIR;
        }

        /// <summary>
        /// Estimación gruesa y honesta: con la varianza conjunta (p̄) y la proporción actual de enviados por cada uno de control,
        /// el tamaño de control con el que la diferencia observada, si se mantuviera EXACTAMENTE, saldría justo significativa al
        /// 5 % (z = 1,96). Es la mitad de las veces que haría falta en la práctica (potencia del 50 %) y el test exacto es algo más
        /// exigente: es un orden de magnitud, no una promesa. Nunca menos de lo que falta para <see cref="MINIMO_PRODUCTOS"/>.
        /// </summary>
        internal static int? FaltanControl(string estado, int a, int n1, int c, int n2)
        {
            if (estado == EstadosVeredictoReposicion.MEJORA_CLARA || estado == EstadosVeredictoReposicion.CONTRAPRODUCENTE
                || estado == EstadosVeredictoReposicion.SIN_EFECTO)
            {
                return 0;
            }
            if (n1 <= 0 || n2 <= 0)
            {
                return null;
            }
            double p1 = (double)a / n1;
            double p2 = (double)c / n2;
            double diferencia = p1 - p2;
            double pBarra = (double)(a + c) / (n1 + n2);
            double varianza = pBarra * (1 - pBarra);
            if (Math.Abs(diferencia) < 1e-9 || varianza <= 0)
            {
                return null;
            }
            double ritmo = (double)n1 / n2; // enviados por cada uno de control
            double necesarios = Z_95 * Z_95 * varianza * (1 / ritmo + 1) / (diferencia * diferencia);
            if (double.IsNaN(necesarios) || double.IsInfinity(necesarios) || necesarios > MAXIMO_FALTAN)
            {
                return null;
            }
            int faltan = Math.Max((int)Math.Ceiling(necesarios) - n2, MINIMO_PRODUCTOS - n2);
            return Math.Max(0, faltan);
        }

        internal static string Explicar(VeredictoRecordatorioReposicionDTO v)
        {
            string numeros = Numeros(v);
            string faltan = v.FaltanControlParaConcluir.HasValue && v.FaltanControlParaConcluir.Value > 0
                ? $" Si la diferencia se mantuviera, harían falta unos {v.FaltanControlParaConcluir.Value} productos más en el grupo de control para poder concluir (estimación gruesa)."
                : string.Empty;
            switch (v.Estado)
            {
                case EstadosVeredictoReposicion.SIN_DATOS:
                    return "Todavía no se puede decir: " + Cortos(v) + numeros + faltan;
                case EstadosVeredictoReposicion.TENDENCIA_POSITIVA:
                    return $"Hay una tendencia positiva, todavía sin demostrar: los productos recordados se vuelven a pedir {Puntos(v.DiferenciaPuntos)} " +
                        $"puntos más que los del grupo de control, y la probabilidad de ver algo así por casualidad es de {P(v.PValorUnilateral)} " +
                        "(unilateral). Sirve como indicio, no como prueba. " + numeros + faltan + ADVERTENCIA;
                case EstadosVeredictoReposicion.MEJORA_CLARA:
                    return "El correo funciona: los productos recordados se vuelven a pedir claramente más que los del grupo de control y es difícil " +
                        "que sea casualidad. " + numeros + ADVERTENCIA;
                case EstadosVeredictoReposicion.CONTRAPRODUCENTE:
                    return "El correo parece contraproducente: los productos recordados se vuelven a pedir claramente menos que los del grupo de " +
                        "control y es difícil que sea casualidad. " + numeros + ADVERTENCIA;
                case EstadosVeredictoReposicion.SIN_EFECTO:
                    return $"El correo no parece hacer nada: con {v.EnviadoProductos} productos recordados y {v.ControlProductos} de control, la mejora, " +
                        $"como mucho, sería de {Puntos(v.IntervaloSuperiorPuntos)} puntos (límite superior del intervalo del 95 %), por debajo de los " +
                        $"{DIFERENCIA_MINIMA_PUNTOS.ToString("0", ES)} que se piden. " + numeros + ADVERTENCIA;
                default:
                    return $"Sin concluir: la diferencia de {Puntos(v.DiferenciaPuntos)} puntos puede ser casualidad. " + numeros + faltan + ADVERTENCIA;
            }
        }

        private static string Cortos(VeredictoRecordatorioReposicionDTO v)
        {
            var cortos = new List<string>();
            if (v.ControlProductos < MINIMO_PRODUCTOS)
            {
                cortos.Add($"el grupo de control tiene {v.ControlProductos} productos");
            }
            if (v.EnviadoProductos < MINIMO_PRODUCTOS)
            {
                cortos.Add($"el grupo con correo tiene {v.EnviadoProductos} productos");
            }
            return string.Join(" y ", cortos) + $" y hacen falta al menos {MINIMO_PRODUCTOS} en cada grupo. ";
        }

        /// <summary>«Con correo 20,3 % (13 de 64 productos) frente a control 7,7 % (1 de 13): +12,6 puntos; p = 0,4418 (Fisher bilateral).»</summary>
        internal static string Numeros(VeredictoRecordatorioReposicionDTO v)
        {
            string texto = $"Con correo {Pct(v.EnviadoPorcentaje)} ({v.EnviadoRecomprados} de {v.EnviadoProductos} productos) frente a control " +
                $"{Pct(v.ControlPorcentaje)} ({v.ControlRecomprados} de {v.ControlProductos})";
            if (v.DiferenciaPuntos.HasValue)
            {
                texto += $": {Puntos(v.DiferenciaPuntos)} puntos; p = {P(v.PValorBilateral)} (Fisher bilateral)";
            }
            return texto + ".";
        }

        private static string Pct(decimal? valor) => valor.HasValue ? valor.Value.ToString("0.0", ES) + " %" : "—";
        internal static string Puntos(decimal? valor) => valor.HasValue ? valor.Value.ToString("+0.0;-0.0;0.0", ES) : "—";
        internal static string P(double? valor) => valor.HasValue ? valor.Value.ToString("0.0000", ES) : "—";

        private static decimal? Porcentaje(int parte, int total)
            => total == 0 ? (decimal?)null : Math.Round(100m * parte / total, 1, MidpointRounding.AwayFromZero);

        /// <summary>
        /// Test exacto de Fisher de la tabla [a, n1−a; c, n2−c]. <paramref name="bilateral"/>: suma de las probabilidades de las
        /// tablas con los mismos márgenes no más probables que la observada (tolerancia relativa 1e-7, como R).
        /// <paramref name="mayor"/>: P(X ≥ a), la hipótesis «el primer grupo tiene más».
        /// </summary>
        public static void FisherExacto(int a, int n1, int c, int n2, out double bilateral, out double mayor)
        {
            int k = a + c;
            int n = n1 + n2;
            double[] logFactorial = LogFactoriales(n);
            int minimo = Math.Max(0, k - n2);
            int maximo = Math.Min(n1, k);
            double logTotal = LogCombinaciones(logFactorial, n, k);
            double observada = Math.Exp(LogCombinaciones(logFactorial, n1, a) + LogCombinaciones(logFactorial, n2, k - a) - logTotal);
            bilateral = 0;
            mayor = 0;
            for (int x = minimo; x <= maximo; x++)
            {
                double p = Math.Exp(LogCombinaciones(logFactorial, n1, x) + LogCombinaciones(logFactorial, n2, k - x) - logTotal);
                if (p <= observada * (1 + 1e-7))
                {
                    bilateral += p;
                }
                if (x >= a)
                {
                    mayor += p;
                }
            }
            bilateral = Math.Min(1, bilateral);
            mayor = Math.Min(1, mayor);
        }

        private static double[] LogFactoriales(int n)
        {
            var logs = new double[n + 1];
            for (int i = 2; i <= n; i++)
            {
                logs[i] = logs[i - 1] + Math.Log(i);
            }
            return logs;
        }

        private static double LogCombinaciones(double[] logFactorial, int n, int k)
            => logFactorial[n] - logFactorial[k] - logFactorial[n - k];

        /// <summary>Intervalo de Wilson del 95 % de una proporción.</summary>
        internal static void IntervaloWilson(int x, int n, out double inferior, out double superior)
        {
            double p = (double)x / n;
            double z2 = Z_95 * Z_95;
            double denominador = 1 + z2 / n;
            double centro = (p + z2 / (2 * n)) / denominador;
            double mitad = Z_95 / denominador * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n));
            inferior = Math.Max(0, centro - mitad);
            superior = Math.Min(1, centro + mitad);
        }

        /// <summary>Intervalo del 95 % de p1 − p2 de Newcombe (híbrido de Wilson, método 10).</summary>
        internal static void IntervaloNewcombe(int a, int n1, int c, int n2, out double inferior, out double superior)
        {
            double p1 = (double)a / n1;
            double p2 = (double)c / n2;
            IntervaloWilson(a, n1, out double l1, out double u1);
            IntervaloWilson(c, n2, out double l2, out double u2);
            double d = p1 - p2;
            inferior = d - Math.Sqrt((p1 - l1) * (p1 - l1) + (u2 - p2) * (u2 - p2));
            superior = d + Math.Sqrt((u1 - p1) * (u1 - p1) + (p2 - l2) * (p2 - l2));
        }
    }
}
