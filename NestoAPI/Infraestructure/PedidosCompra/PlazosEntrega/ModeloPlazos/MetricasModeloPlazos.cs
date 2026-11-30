using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega.ModeloPlazos
{
    /// <summary>NestoAPI#853: cómo acierta una forma de prever el plazo (regla o modelo) en un conjunto de pedidos.</summary>
    public class MetricasPlazos
    {
        public int Pedidos { get; set; }
        /// <summary>Media de |real − previsto| en días.</summary>
        public double ErrorMedio { get; set; }
        /// <summary>% de pedidos que llegaron DESPUÉS de lo previsto (se quedó corto), de 0 a 100.</summary>
        public double PorcentajeCorto { get; set; }
        /// <summary>Cuando se pasa de largo (llegó antes de lo previsto), días de más de media. Null si nunca se pasa.</summary>
        public double? DiasDeMasMedio { get; set; }

        /// <summary>PURA. Pares (días reales, días previstos).</summary>
        public static MetricasPlazos Calcular(IEnumerable<(int Real, int Previsto)> pares)
        {
            List<(int Real, int Previsto)> lista = (pares ?? Enumerable.Empty<(int, int)>()).ToList();
            if (lista.Count == 0)
            {
                return new MetricasPlazos();
            }
            List<int> deMas = lista.Where(p => p.Previsto > p.Real).Select(p => p.Previsto - p.Real).ToList();
            return new MetricasPlazos
            {
                Pedidos = lista.Count,
                ErrorMedio = Math.Round(lista.Average(p => (double)Math.Abs(p.Real - p.Previsto)), 2),
                PorcentajeCorto = Math.Round(100.0 * lista.Count(p => p.Real > p.Previsto) / lista.Count, 2),
                DiasDeMasMedio = deMas.Any() ? Math.Round(deMas.Average(), 2) : (double?)null
            };
        }
    }

    public class DecisionPuertaPlazos
    {
        public bool Promover { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>
    /// NestoAPI#853, 30/11/26: el modelo activo (zip + datos guardados, con su mapa de proveedores y su margen, como al predecir) y el
    /// candidato medidos esta noche en los MISMOS pedidos de la validación. El activo se entrenó con TODO lo recibido hasta su fecha, así
    /// que en la validación de esta noche jugaría en casa: si es posterior al inicio de la validación (<see cref="SoloNoVistos"/>), solo
    /// cuentan los pedidos con primer albarán DESPUÉS de su fecha (no los vio) y el candidato es el mismo proceso de hoy entrenado con
    /// lo que se sabía ese día (los dos fuera de muestra y con datos hasta la misma fecha, como el modelo de llamadas). Si es anterior,
    /// no vio nada de la validación y se compara con el candidato de esta noche en toda ella.
    /// </summary>
    public class MedicionActivoPlazos
    {
        /// <summary>Se pudo cargar y puntuar el activo. Si no, <see cref="Motivo"/> dice por qué y la puerta usa las métricas guardadas.</summary>
        public bool Medido { get; set; }
        public string Motivo { get; set; }
        /// <summary>Pedidos en los que se comparan los dos.</summary>
        public int Pedidos { get; set; }
        public MetricasPlazos Activo { get; set; }
        public MetricasPlazos Candidato { get; set; }
        /// <summary>Día en que se entrenó el activo (sabía los albaranes anteriores a ese día).</summary>
        public DateTime CorteActivo { get; set; }
        public bool SoloNoVistos { get; set; }
        /// <summary>Con <see cref="SoloNoVistos"/>: primer albarán desde este día (el siguiente al del activo).</summary>
        public DateTime? Desde { get; set; }

        public static MedicionActivoPlazos NoMedido(string motivo) => new MedicionActivoPlazos { Medido = false, Motivo = motivo };
    }

    /// <summary>
    /// NestoAPI#853: puerta de calidad del modelo de plazos. PURA. El nuevo solo sustituye al guardado si no empeora en validación:
    /// % de veces que se queda corto (lo que más importa: la fecha es prudente a propósito) como mucho <see cref="TOLERANCIA_CORTO"/>
    /// puntos peor y error medio como mucho <see cref="TOLERANCIA_ERROR"/> días peor (las ventanas de validación de dos noches
    /// seguidas no son idénticas: esa holgura es su ruido, no un permiso para empeorar). Sin modelo guardado, pasa el primero.
    /// <para>30/11/26: el activo y el candidato se miden la MISMA noche en los MISMOS pedidos (<see cref="MedicionActivoPlazos"/>); las
    /// métricas guardadas del activo solo son la caída si no se puede puntuar. Las holguras no cambian: en la comparación pareada el
    /// ruido de la ventana desaparece y ya no hacen falta más.</para>
    /// </summary>
    public static class PuertaCalidadPlazos
    {
        public const int MINIMO_VALIDACION = 30;
        public const double TOLERANCIA_CORTO = 1.0;
        public const double TOLERANCIA_ERROR = 0.25;

        /// <summary>Comparación con las métricas GUARDADAS del activo (las de su noche). Desde el 30/11/26 solo es la caída de <see cref="Decidir(MetricasPlazos, bool, MetricasPlazos, MedicionActivoPlazos)"/>.</summary>
        public static DecisionPuertaPlazos Decidir(MetricasPlazos activo, bool hayModeloGuardado, MetricasPlazos nuevo)
        {
            if (nuevo == null || nuevo.Pedidos < MINIMO_VALIDACION)
            {
                return new DecisionPuertaPlazos { Promover = false, Motivo = $"pocos pedidos en validación ({nuevo?.Pedidos ?? 0}; hacen falta {MINIMO_VALIDACION})" };
            }
            if (!hayModeloGuardado || activo == null || activo.Pedidos == 0)
            {
                return new DecisionPuertaPlazos { Promover = true, Motivo = "no había modelo guardado: " + Texto(nuevo) };
            }
            return Comparar(activo, nuevo);
        }

        /// <summary>
        /// NestoAPI#853, 30/11/26 (el trinquete): manzanas con manzanas. Con <paramref name="medicion"/> medida, se comparan el activo y el
        /// candidato medidos ESTA noche en los MISMOS pedidos (<see cref="MedicionActivoPlazos"/>); las métricas guardadas del activo (de la
        /// validación de su noche) ya no cuentan, porque con ~280 pedidos bailan 2-4 puntos de una noche a otra y el activo se quedaba
        /// congelado en una noche «de suerte». Si no se pudo medir, la comparación de siempre con las guardadas, y el motivo lo dice.
        /// <paramref name="nuevo"/> son las métricas del candidato de esta noche en su validación (el mínimo de pedidos se exige siempre).
        /// </summary>
        public static DecisionPuertaPlazos Decidir(MetricasPlazos guardadas, bool hayModeloGuardado, MetricasPlazos nuevo, MedicionActivoPlazos medicion)
        {
            if (nuevo == null || nuevo.Pedidos < MINIMO_VALIDACION || !hayModeloGuardado || medicion == null)
            {
                return Decidir(guardadas, hayModeloGuardado, nuevo);
            }
            if (!medicion.Medido)
            {
                DecisionPuertaPlazos vieja = Decidir(guardadas, hayModeloGuardado, nuevo);
                vieja.Motivo += $" (no se pudo medir el activo esta noche: {(string.IsNullOrWhiteSpace(medicion.Motivo) ? "sin detalle" : medicion.Motivo)}; " +
                    "comparado con sus métricas guardadas)";
                return vieja;
            }
            if (medicion.Pedidos < MINIMO_VALIDACION || medicion.Activo == null || medicion.Candidato == null)
            {
                return new DecisionPuertaPlazos
                {
                    Promover = false,
                    Motivo = $"pocos pedidos que el activo no vio para compararlo ({medicion.Pedidos} con primer albarán desde el " +
                        $"{medicion.Desde:dd/MM/yyyy}; hacen falta {MINIMO_VALIDACION})"
                };
            }
            DecisionPuertaPlazos decision = Comparar(medicion.Activo, medicion.Candidato);
            decision.Motivo += "; " + TextoMedicion(medicion);
            return decision;
        }

        /// <summary>«activo medido esta noche: corto X %, error Y días, en N pedidos …» (va en el Motivo de la fila).</summary>
        internal static string TextoMedicion(MedicionActivoPlazos m)
            => $"activo medido esta noche: corto {Num(m.Activo.PorcentajeCorto)} %, error {Num(m.Activo.ErrorMedio)} días, en {m.Pedidos} pedidos " +
               (m.SoloNoVistos
                   ? $"que no vio (primer albarán desde el {m.Desde:dd/MM/yyyy}), frente a un candidato entrenado con lo que se sabía el {m.CorteActivo:dd/MM/yyyy}"
                   : $"de la validación de esta noche (el activo es del {m.CorteActivo:dd/MM/yyyy}, anterior a ella), frente al candidato de esta noche");

        private static DecisionPuertaPlazos Comparar(MetricasPlazos activo, MetricasPlazos nuevo)
        {
            var fallos = new List<string>();
            if (nuevo.PorcentajeCorto > activo.PorcentajeCorto + TOLERANCIA_CORTO + 1e-9)
            {
                fallos.Add($"se queda corto más veces ({Num(activo.PorcentajeCorto)} % → {Num(nuevo.PorcentajeCorto)} %)");
            }
            if (nuevo.ErrorMedio > activo.ErrorMedio + TOLERANCIA_ERROR + 1e-9)
            {
                fallos.Add($"más error medio ({Num(activo.ErrorMedio)} → {Num(nuevo.ErrorMedio)} días)");
            }
            return fallos.Any()
                ? new DecisionPuertaPlazos { Promover = false, Motivo = "empeora: " + string.Join(" y ", fallos) }
                : new DecisionPuertaPlazos { Promover = true, Motivo = $"no empeora (corto {Num(activo.PorcentajeCorto)} % → {Num(nuevo.PorcentajeCorto)} %, error {Num(activo.ErrorMedio)} → {Num(nuevo.ErrorMedio)} días)" };
        }

        internal static string Texto(MetricasPlazos m) => $"corto {Num(m.PorcentajeCorto)} %, error medio {Num(m.ErrorMedio)} días";

        internal static string Num(double v) => v.ToString("0.##", CultureInfo.GetCultureInfo("es-ES"));
    }

    /// <summary>Un envío ya recibido con las dos fechas (de dbo.vPedidosCompraEnviosError).</summary>
    public class EnvioRecibidoPlazos
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public DateTime FechaEnvio { get; set; }
        public DateTime FechaRegla { get; set; }
        public DateTime FechaModelo { get; set; }
        public DateTime PrimerAlbaran { get; set; }
    }

    /// <summary>Regla contra modelo con lo que ha pasado de verdad.</summary>
    public class ComparacionRealPlazos
    {
        public int Pedidos { get; set; }
        public MetricasPlazos Regla { get; set; }
        public MetricasPlazos Modelo { get; set; }
        public string Veredicto { get; set; }
    }

    /// <summary>NestoAPI#853: la comparación real y su veredicto. PURA.</summary>
    public static class ComparacionPlazos
    {
        public const int MINIMO_PEDIDOS = 50;
        public const string REGLA = "la regla del P80";
        public const string MODELO = "el modelo";

        public static ComparacionRealPlazos Comparar(IEnumerable<EnvioRecibidoPlazos> envios)
        {
            List<EnvioRecibidoPlazos> lista = (envios ?? Enumerable.Empty<EnvioRecibidoPlazos>()).Where(e => e != null).ToList();
            MetricasPlazos regla = MetricasPlazos.Calcular(lista.Select(e => (Real: Dias(e.FechaEnvio, e.PrimerAlbaran), Previsto: Dias(e.FechaEnvio, e.FechaRegla))));
            MetricasPlazos modelo = MetricasPlazos.Calcular(lista.Select(e => (Real: Dias(e.FechaEnvio, e.PrimerAlbaran), Previsto: Dias(e.FechaEnvio, e.FechaModelo))));
            return new ComparacionRealPlazos { Pedidos = lista.Count, Regla = regla, Modelo = modelo, Veredicto = Veredicto(lista.Count, regla, modelo) };
        }

        public static string Veredicto(int pedidos, MetricasPlazos regla, MetricasPlazos modelo)
        {
            if (pedidos < MINIMO_PEDIDOS || regla == null || modelo == null)
            {
                return $"Aún no hay datos suficientes: {pedidos} pedidos recibidos con las dos fechas (hacen falta {MINIMO_PEDIDOS}).";
            }
            string corto = Ganador(regla.PorcentajeCorto, modelo.PorcentajeCorto);
            string error = Ganador(regla.ErrorMedio, modelo.ErrorMedio);
            string textoCorto = corto == null
                ? $"Se quedan cortos las mismas veces ({PuertaCalidadPlazos.Num(regla.PorcentajeCorto)} %)."
                : $"Se queda corto menos veces {corto} ({PuertaCalidadPlazos.Num(corto == MODELO ? modelo.PorcentajeCorto : regla.PorcentajeCorto)} % frente a " +
                  $"{PuertaCalidadPlazos.Num(corto == MODELO ? regla.PorcentajeCorto : modelo.PorcentajeCorto)} %).";
            string textoError = error == null
                ? $"Mismo error medio ({PuertaCalidadPlazos.Num(regla.ErrorMedio)} días)."
                : $"Menos error medio {error} ({PuertaCalidadPlazos.Num(error == MODELO ? modelo.ErrorMedio : regla.ErrorMedio)} días frente a " +
                  $"{PuertaCalidadPlazos.Num(error == MODELO ? regla.ErrorMedio : modelo.ErrorMedio)}).";
            return $"{textoCorto} {textoError} Medido con {pedidos} pedidos recibidos.";
        }

        /// <summary>El que tiene el valor más bajo; null si empatan.</summary>
        private static string Ganador(double regla, double modelo)
            => Math.Abs(regla - modelo) < 1e-9 ? null : (modelo < regla ? MODELO : REGLA);

        private static int Dias(DateTime desde, DateTime hasta) => (hasta.Date - desde.Date).Days;
    }
}
