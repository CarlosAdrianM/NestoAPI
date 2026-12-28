using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Calidad.PedidoPerfecto;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    // NestoAPI#914 (decisiones de Carlos del 04/12/26 y del 23/12/26): los ERRORES del reparto y a quién se imputa cada uno. LA REGLA es
    // pura (ReglaErroresReparto); lo que no está decidido NO se imputa a nadie: sale como informativo. Definiciones y preguntas abiertas en
    // docs/claude/calidad-kpi.md, «Errores del reparto y a quién se imputan».

    /// <summary>Un bulto que alguien cargó cuando constaba en la furgoneta de otro (su movimiento anterior es de otro y lo dejaba encima).</summary>
    public class CargaDeOtroKpi
    {
        public DateTime Fecha { get; set; }
        public string Codigo { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string CargadoPor { get; set; }
        /// <summary>Quien constaba que lo llevaba y no lo descargó.</summary>
        public string LoLlevaba { get; set; }
        public DateTime LoLlevabaDesde { get; set; }
    }

    /// <summary>Una señal de dbo.CalidadEventos del reparto.</summary>
    public class SenalRepartoKpi
    {
        public DateTime Fecha { get; set; }
        public string Tipo { get; set; }
        public string Usuario { get; set; }
        public string Imputado { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string Documento { get; set; }
        public string Detalle { get; set; }
        public decimal? Importe { get; set; }
    }

    /// <summary>Un cobro del reparto (Modificaciones, «CobroReparto»): en qué caja entró.</summary>
    public class CobroRepartoKpi
    {
        public DateTime Fecha { get; set; }
        public int Asiento { get; set; }
        public string Cliente { get; set; }
        public string Caja { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>Un apunte de la cuenta de la caja de un repartidor (Contabilidad).</summary>
    public class ApunteCajaRepartoKpi
    {
        public string Cuenta { get; set; }
        /// <summary>El día contable (sin hora).</summary>
        public DateTime Fecha { get; set; }
        /// <summary>Cuándo se grabó (Fecha Modificación): ordena los del mismo día.</summary>
        public DateTime? Grabado { get; set; }
        public int Asiento { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Documento { get; set; }
    }

    /// <summary>Un bulto que faltaba al entregar (dbo.RepartoBultosPendientes).</summary>
    public class BultoDeMenosKpi
    {
        public DateTime Fecha { get; set; }
        public string Codigo { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string Situacion { get; set; }
        /// <summary>Quien hizo la entrega.</summary>
        public string Repartidor { get; set; }
    }

    /// <summary>Una jornada terminada y los bultos que quedaban en la furgoneta, 0 si ninguno (dbo.RepartoJornadas).</summary>
    public class JornadaConBultosKpi
    {
        public DateTime Fecha { get; set; }
        public string Repartidor { get; set; }
        public int Bultos { get; set; }
    }

    /// <summary>Todo lo que lee la fuente para un periodo.</summary>
    public class LecturaErroresReparto
    {
        /// <summary>False sin la furgoneta (Scripts/Issue772_FurgonetaBultos.sql) ni las señales (Scripts/Issue914_CalidadEventos.sql).</summary>
        public bool Disponible { get; set; }
        /// <summary>Quién ha repartido en el periodo: quien no tiene errores también sale, con 0.</summary>
        public List<string> Repartidores { get; set; } = new List<string>();
        public List<CargaDeOtroKpi> CargasDeOtro { get; set; } = new List<CargaDeOtroKpi>();
        public List<SenalRepartoKpi> Senales { get; set; } = new List<SenalRepartoKpi>();
        public List<CobroRepartoKpi> Cobros { get; set; } = new List<CobroRepartoKpi>();
        public List<ApunteCajaRepartoKpi> ApuntesCaja { get; set; } = new List<ApunteCajaRepartoKpi>();
        public List<BultoDeMenosKpi> BultosDeMenos { get; set; } = new List<BultoDeMenosKpi>();
        public List<JornadaConBultosKpi> Jornadas { get; set; } = new List<JornadaConBultosKpi>();
    }

    /// <summary>Qué ha pasado. Qué es error y qué informativo lo dice <see cref="ErrorRepartoDTO.EsError"/>.</summary>
    public static class TiposErrorReparto
    {
        public const string BULTO_SIN_DESCARGAR = "BultoSinDescargar";
        /// <summary>El bulto cambia de furgoneta el mismo día: no es un error (Carlos 23/12/26).</summary>
        public const string CAMBIO_DE_REPARTO = "CambioDeReparto";
        public const string COBRO_REPETIDO_REGULARIZADO = "CobroRepetidoRegularizado";
        public const string COBRO_REPETIDO = "CobroRepetido";
        public const string COBRO_TODO_A_CUENTA = "CobroTodoACuenta";
        public const string COBRO_DE_MAS = "CobroDeMas";
        public const string BULTO_DE_MENOS = "BultoDeMenos";
        public const string JORNADA_CON_BULTOS = "JornadaConBultos";
        public const string RECOGIDA_SIN_MARCAR = "RecogidaSinMarcar";
        public const string ENTREGA_DESDE_OFICINA = "EntregaDesdeOficina";
    }

    /// <summary>Un hecho del reparto en la sección de errores.</summary>
    public class ErrorRepartoDTO
    {
        public DateTime Fecha { get; set; }
        /// <summary><see cref="TiposErrorReparto"/>.</summary>
        public string Tipo { get; set; }
        /// <summary>True: es un error y suma en el KPI. False: informativo, no se imputa a nadie.</summary>
        public bool EsError { get; set; }
        /// <summary>A quién se le imputa; null en lo informativo.</summary>
        public string Imputado { get; set; }
        /// <summary>En qué repartidor se enseña: el imputado o, si es informativo, el que hizo la entrega o el cobro. Null si no se sabe.</summary>
        public string Repartidor { get; set; }
        /// <summary>El código del bulto, «Envio N» o «Asiento N».</summary>
        public string Documento { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public decimal? Importe { get; set; }
        /// <summary>True solo en CambioDeReparto: el otro lo tenía desde el mismo día.</summary>
        public bool MismoDia { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>Los de un repartidor.</summary>
    public class ErroresRepartidorDTO
    {
        public string Repartidor { get; set; }
        public int Errores { get; set; }
        public int Informativos { get; set; }
        /// <summary>Errores e informativos, el más reciente primero.</summary>
        public List<ErrorRepartoDTO> Hechos { get; set; } = new List<ErrorRepartoDTO>();
    }

    /// <summary>GET api/Calidad/Reparto/Errores.</summary>
    public class ErroresRepartoDTO
    {
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Errores { get; set; }
        public List<ErroresRepartidorDTO> Repartidores { get; set; } = new List<ErroresRepartidorDTO>();
        /// <summary>Informativos sin repartidor conocido.</summary>
        public List<ErrorRepartoDTO> SinRepartidor { get; set; } = new List<ErrorRepartoDTO>();
    }

    /// <summary>Qué pasó después con un cobro repetido.</summary>
    public enum DestinoCobroRepetido
    {
        /// <summary>No se encuentra el cobro o su caja: no se puede saber.</summary>
        SinComprobar,
        /// <summary>El asiento sigue y no hay regularización: el cobro era bueno.</summary>
        SigueIgual,
        AsientoDeshecho,
        Regularizado
    }

    /// <summary>
    /// LA REGLA (pura) de qué es un error del reparto y a quién se imputa (Carlos 04/12/26 y 23/12/26):
    /// <list type="bullet">
    /// <item>Un bulto que se carga cuando constaba en la furgoneta de otro: «Al que está cargando no se le puede imputar error alguno, es el otro
    /// el que no descargó». Si cambia de furgoneta el MISMO día es un cambio de reparto, no un error.</item>
    /// <item>Cobrar dos veces la misma deuda: «si luego hay una regularización en su caja o se deshace el asiento, sí es un error»; si no, no.</item>
    /// <item>Terminar la jornada con bultos encima, no marcar una recogida y dejar una entrega sin cerrar (la cierra la oficina): del repartidor
    /// que terminó, recogió o llevaba el envío. Si no consta quién era, informativo.</item>
    /// <item>Cobrar de más: no es un error, informativo.</item>
    /// </list>
    /// Lo demás (bultos de menos, «todo a cuenta») no se imputa a nadie.
    /// </summary>
    public static class ReglaErroresReparto
    {
        /// <summary>Hasta cuántos días después del cobro un apunte de su caja cuenta como su regularización.</summary>
        public const int DIAS_REGULARIZACION = 14;

        public static List<ErrorRepartoDTO> Hechos(LecturaErroresReparto lectura)
        {
            var hechos = new List<ErrorRepartoDTO>();
            if (lectura == null || !lectura.Disponible)
            {
                return hechos;
            }
            hechos.AddRange(lectura.CargasDeOtro.Select(DeCarga).Where(h => h != null));
            hechos.AddRange(lectura.Senales.Select(s => DeSenal(s, lectura.Cobros, lectura.ApuntesCaja)).Where(h => h != null));
            hechos.AddRange(lectura.BultosDeMenos.Select(DeBultoDeMenos));
            hechos.AddRange(UltimasDelDia(lectura.Jornadas).Where(j => j.Bultos > 0).Select(DeJornada));
            return hechos.Where(h => !ReglaClientesFueraDeCalidad.Excluido(h.Cliente)).OrderByDescending(h => h.Fecha).ToList();
        }

        /// <summary>Quien termina la jornada dos veces el mismo día (descarga y vuelve a terminar) solo responde de cómo quedó la última.</summary>
        private static IEnumerable<JornadaConBultosKpi> UltimasDelDia(IEnumerable<JornadaConBultosKpi> jornadas) =>
            jornadas.GroupBy(j => new { Repartidor = ReglaRepartidorReparto.Normalizar(j.Repartidor), j.Fecha.Date })
                .Select(g => g.OrderByDescending(j => j.Fecha).First());

        /// <summary>
        /// El bulto lo cargó otro sin que quien lo llevaba lo descargara: error de QUIEN LO LLEVABA si es de un día posterior; el mismo día es un
        /// cambio de reparto, informativo. Null si es la misma persona.
        /// </summary>
        public static ErrorRepartoDTO DeCarga(CargaDeOtroKpi c)
        {
            string culpable = ReglaRepartidorReparto.Normalizar(c.LoLlevaba);
            string carga = ReglaRepartidorReparto.Normalizar(c.CargadoPor);
            if (culpable == null || culpable == carga)
            {
                return null;
            }
            bool mismoDia = c.LoLlevabaDesde.Date == c.Fecha.Date;
            var hecho = new ErrorRepartoDTO
            {
                Fecha = c.Fecha,
                Tipo = mismoDia ? TiposErrorReparto.CAMBIO_DE_REPARTO : TiposErrorReparto.BULTO_SIN_DESCARGAR,
                Documento = c.Codigo?.Trim(),
                Pedido = c.Pedido,
                Cliente = c.Cliente?.Trim(),
                MismoDia = mismoDia,
                Texto = mismoDia
                    ? $"El bulto {c.Codigo?.Trim()} cambió de furgoneta el mismo día: lo llevaba desde las {c.LoLlevabaDesde:HH:mm} y lo cargó {carga ?? "otro"} a las {c.Fecha:HH:mm}."
                    : $"El bulto {c.Codigo?.Trim()} constaba en su furgoneta desde el {c.LoLlevabaDesde:dd/MM HH:mm} y no lo descargó: lo cargó {carga ?? "otro"} el {c.Fecha:dd/MM HH:mm}."
            };
            return mismoDia ? Informativo(hecho, culpable) : Error(hecho, culpable);
        }

        public static ErrorRepartoDTO DeSenal(SenalRepartoKpi s, IEnumerable<CobroRepartoKpi> cobros, IEnumerable<ApunteCajaRepartoKpi> apuntes)
        {
            string importe = (s.Importe ?? 0m).ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
            var hecho = new ErrorRepartoDTO
            {
                Fecha = s.Fecha,
                Documento = s.Documento?.Trim(),
                Pedido = s.Pedido,
                Cliente = s.Cliente?.Trim(),
                Importe = s.Importe
            };
            switch (s.Tipo?.Trim())
            {
                case TiposEventoCalidad.COBRO_DE_MAS_CONFIRMADO:
                    hecho.Tipo = TiposErrorReparto.COBRO_DE_MAS;
                    hecho.Texto = $"Cobró {importe} de más en una entrega y lo confirmó.";
                    return Informativo(hecho, s.Usuario);
                case TiposEventoCalidad.COBRO_REPETIDO_CONFIRMADO:
                    return DeCobroRepetido(hecho, s, importe, cobros, apuntes);
                case TiposEventoCalidad.RECOGIDA_SIN_MARCAR:
                    hecho.Tipo = TiposErrorReparto.RECOGIDA_SIN_MARCAR;
                    hecho.Texto = "No marcó «Recogido» en la parada: la recogida se cerró al descargar el bulto.";
                    // Sin lectura «Recogido», la señal lleva a quien descargó el bulto: no consta quién la recogió
                    return Campo(s.Detalle, "Recogido") == null ? Informativo(hecho, null) : ErrorSiConsta(hecho, s.Imputado);
                case TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA:
                    hecho.Tipo = TiposErrorReparto.ENTREGA_DESDE_OFICINA;
                    hecho.Texto = "El envío se entregó sin cerrarlo en la parada: lo dio por entregado la oficina.";
                    // El último que llevó sus bultos. Si no se llegó a leer ninguno, no consta quién era
                    return ErrorSiConsta(hecho, Campo(s.Detalle, "Repartidor"));
                default:
                    return null;
            }
        }

        private static ErrorRepartoDTO DeCobroRepetido(ErrorRepartoDTO hecho, SenalRepartoKpi s, string importe,
            IEnumerable<CobroRepartoKpi> cobros, IEnumerable<ApunteCajaRepartoKpi> apuntes)
        {
            DestinoCobroRepetido destino = Destino(CobroDe(s, cobros), apuntes);
            string despues = destino == DestinoCobroRepetido.AsientoDeshecho ? "Después se deshizo el asiento."
                : destino == DestinoCobroRepetido.Regularizado ? "Después se regularizó en su caja."
                : destino == DestinoCobroRepetido.SigueIgual ? "Ni se ha deshecho el asiento ni se ha regularizado en su caja."
                : "No se ha podido comprobar si después se regularizó.";
            if (Campo(s.Detalle, "Motivo") != ReglaCobroRepetidoReparto.CODIGO_REPETIDO)
            {
                // El «todo a cuenta» no es cobrar dos veces la misma deuda: sin decidir, informativo aunque se regularice
                hecho.Tipo = TiposErrorReparto.COBRO_TODO_A_CUENTA;
                hecho.Texto = $"Confirmó un cobro que quedaba a cuenta ({importe}). {despues}";
                return Informativo(hecho, s.Usuario);
            }
            hecho.Texto = $"Confirmó un segundo cobro de {importe} al mismo cliente. {despues}";
            if (destino == DestinoCobroRepetido.AsientoDeshecho || destino == DestinoCobroRepetido.Regularizado)
            {
                hecho.Tipo = TiposErrorReparto.COBRO_REPETIDO_REGULARIZADO;
                return Error(hecho, ReglaRepartidorReparto.Normalizar(s.Usuario));
            }
            hecho.Tipo = TiposErrorReparto.COBRO_REPETIDO;
            return Informativo(hecho, s.Usuario);
        }

        /// <summary>El cobro (con su caja) de una señal: el mismo asiento y cliente, el más cercano en el tiempo y como mucho a un día.</summary>
        public static CobroRepartoKpi CobroDe(SenalRepartoKpi s, IEnumerable<CobroRepartoKpi> cobros)
        {
            int? asiento = AsientoDe(s?.Documento);
            return !asiento.HasValue ? null : (cobros ?? Enumerable.Empty<CobroRepartoKpi>())
                .Where(c => c.Asiento == asiento.Value && c.Cliente?.Trim() == s.Cliente?.Trim() && Math.Abs((c.Fecha - s.Fecha).TotalDays) <= 1)
                .OrderBy(c => Math.Abs((c.Fecha - s.Fecha).Ticks))
                .FirstOrDefault();
        }

        /// <summary>
        /// Deshecho: su asiento ya no tiene ningún apunte en esa caja. Regularizado: otro asiento posterior (hasta <see cref="DIAS_REGULARIZACION"/>
        /// días) saca de la misma caja EXACTAMENTE lo cobrado, sin ser el cierre de caja (<see cref="ConstructorApuntesCierreCaja"/>).
        /// </summary>
        public static DestinoCobroRepetido Destino(CobroRepartoKpi cobro, IEnumerable<ApunteCajaRepartoKpi> apuntes)
        {
            string caja = cobro?.Caja?.Trim();
            if (string.IsNullOrEmpty(caja) || cobro.Asiento <= 0 || cobro.Importe <= 0)
            {
                return DestinoCobroRepetido.SinComprobar;
            }
            List<ApunteCajaRepartoKpi> suyos = (apuntes ?? Enumerable.Empty<ApunteCajaRepartoKpi>()).Where(a => a.Cuenta?.Trim() == caja).ToList();
            if (!suyos.Any(a => a.Asiento == cobro.Asiento))
            {
                return DestinoCobroRepetido.AsientoDeshecho;
            }
            return suyos.Any(a => a.Asiento != cobro.Asiento
                    && a.Haber - a.Debe == cobro.Importe
                    && !string.Equals(a.Documento?.Trim(), DOCUMENTO_CIERRE, StringComparison.OrdinalIgnoreCase)
                    && EsPosterior(a, cobro.Fecha)
                    && a.Fecha.Date <= cobro.Fecha.Date.AddDays(DIAS_REGULARIZACION))
                ? DestinoCobroRepetido.Regularizado
                : DestinoCobroRepetido.SigueIgual;
        }

        private const string DOCUMENTO_CIERRE = ConstructorApuntesCierreCaja.DOCUMENTO;

        private static bool EsPosterior(ApunteCajaRepartoKpi a, DateTime cobro) =>
            a.Fecha.Date > cobro.Date || (a.Fecha.Date == cobro.Date && a.Grabado > cobro);

        private static ErrorRepartoDTO DeBultoDeMenos(BultoDeMenosKpi b)
        {
            string donde;
            switch (b.Situacion?.Trim())
            {
                case nameof(SituacionBultoEntrega.LoLlevaOtro): donde = "lo llevaba otro repartidor"; break;
                case nameof(SituacionBultoEntrega.VolvioAlAlmacen): donde = "había vuelto al almacén"; break;
                case nameof(SituacionBultoEntrega.NoSeCargo): donde = "no se llegó a cargar"; break;
                default: donde = "no se leyó al entregar"; break;
            }
            return Informativo(new ErrorRepartoDTO
            {
                Fecha = b.Fecha,
                Tipo = TiposErrorReparto.BULTO_DE_MENOS,
                Documento = b.Codigo?.Trim(),
                Pedido = b.Pedido,
                Cliente = b.Cliente?.Trim(),
                Texto = $"Entregó sin el bulto {b.Codigo?.Trim()}: {donde}."
            }, b.Repartidor);
        }

        private static ErrorRepartoDTO DeJornada(JornadaConBultosKpi j) => ErrorSiConsta(new ErrorRepartoDTO
        {
            Fecha = j.Fecha,
            Tipo = TiposErrorReparto.JORNADA_CON_BULTOS,
            Texto = $"Terminó la jornada con {Plural(j.Bultos, "bulto", "bultos")} en la furgoneta."
        }, j.Repartidor);

        /// <summary>Error de ese repartidor; informativo si no se sabe quién era.</summary>
        private static ErrorRepartoDTO ErrorSiConsta(ErrorRepartoDTO hecho, string repartidor)
        {
            string quien = ReglaRepartidorReparto.Normalizar(repartidor);
            return quien == null ? Informativo(hecho, null) : Error(hecho, quien);
        }

        private static ErrorRepartoDTO Error(ErrorRepartoDTO hecho, string imputado)
        {
            hecho.EsError = true;
            hecho.Imputado = imputado;
            hecho.Repartidor = imputado;
            return hecho;
        }

        private static ErrorRepartoDTO Informativo(ErrorRepartoDTO hecho, string repartidor)
        {
            hecho.EsError = false;
            hecho.Imputado = null;
            hecho.Repartidor = ReglaRepartidorReparto.Normalizar(repartidor);
            return hecho;
        }

        internal static int? AsientoDe(string documento)
        {
            const string PREFIJO = "Asiento ";
            string d = documento?.Trim();
            return d != null && d.StartsWith(PREFIJO, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(d.Substring(PREFIJO.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
        }

        /// <summary>Un campo del Detalle (JSON) de la señal; null si no está o no se puede leer.</summary>
        internal static string Campo(string detalle, string campo)
        {
            if (string.IsNullOrWhiteSpace(detalle))
            {
                return null;
            }
            try
            {
                return (JToken.Parse(detalle) as JObject)?.Value<string>(campo)?.Trim();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal static string Plural(int n, string uno, string varios) => n + " " + (n == 1 ? uno : varios);

        /// <summary>La sección: cada repartidor con lo suyo, el que más errores tiene primero. <paramref name="solo"/>: solo ese (los demás no salen).</summary>
        public static ErroresRepartoDTO Seccion(LecturaErroresReparto lectura, DateTime desde, DateTime hasta, string solo = null)
        {
            List<ErrorRepartoDTO> hechos = Hechos(lectura);
            List<ErroresRepartidorDTO> repartidores = PorRepartidor(lectura, hechos)
                .Where(r => solo == null || r.Repartidor == solo)
                .OrderByDescending(r => r.Errores).ThenBy(r => r.Repartidor, StringComparer.Ordinal).ToList();
            return new ErroresRepartoDTO
            {
                Desde = desde,
                Hasta = hasta,
                Errores = repartidores.Sum(r => r.Errores),
                Repartidores = repartidores,
                SinRepartidor = solo == null ? hechos.Where(h => h.Repartidor == null).ToList() : new List<ErrorRepartoDTO>()
            };
        }

        /// <summary>
        /// ¿Ha repartido en el periodo leído (o tiene algo apuntado como repartidor)? Quien reparte ve solo lo suyo aunque sea de
        /// Almacén (Carlos 28/12/26). <paramref name="usuario"/> ya normalizado.
        /// </summary>
        public static bool HaRepartido(LecturaErroresReparto lectura, string usuario)
        {
            return usuario != null && lectura != null && PorRepartidor(lectura, Hechos(lectura)).Any(r => r.Repartidor == usuario);
        }

        private static List<ErroresRepartidorDTO> PorRepartidor(LecturaErroresReparto lectura, List<ErrorRepartoDTO> hechos)
        {
            ILookup<string, ErrorRepartoDTO> suyos = hechos.Where(h => h.Repartidor != null).ToLookup(h => h.Repartidor);
            return (lectura?.Repartidores ?? new List<string>()).Select(ReglaRepartidorReparto.Normalizar).Where(r => r != null)
                .Concat(suyos.Select(g => g.Key)).Distinct().OrderBy(r => r, StringComparer.Ordinal)
                .Select(r => new ErroresRepartidorDTO
                {
                    Repartidor = r,
                    Errores = suyos[r].Count(h => h.EsError),
                    Informativos = suyos[r].Count(h => !h.EsError),
                    Hechos = suyos[r].ToList()
                }).ToList();
        }

        /// <summary>Las filas del KPI: una por repartidor (con 0 si repartió sin errores) y la de la empresa. Sin nada de reparto, ninguna.</summary>
        public static List<ValorKpi> Valores(LecturaErroresReparto lectura)
        {
            List<ErrorRepartoDTO> hechos = Hechos(lectura);
            List<ErroresRepartidorDTO> repartidores = PorRepartidor(lectura, hechos);
            var valores = new List<ValorKpi>();
            if (lectura == null || !lectura.Disponible || repartidores.Count == 0)
            {
                return valores;
            }
            valores.AddRange(repartidores.Select(r => Valor(TipoDuenoKpi.Repartidor, r.Repartidor, r.Hechos)));
            valores.Add(Valor(TipoDuenoKpi.Empresa, Models.Constantes.Empresas.EMPRESA_POR_DEFECTO, hechos));
            return valores;
        }

        private static ValorKpi Valor(TipoDuenoKpi tipo, string dueno, List<ErrorRepartoDTO> hechos)
        {
            int errores = hechos.Count(h => h.EsError);
            return new ValorKpi
            {
                TipoDueno = tipo,
                Dueno = dueno,
                Valor = errores,
                Numerador = errores,
                Detalle = SemanaKpi.Recortar(DetalleDe(hechos))
            };
        }

        private static readonly (string Tipo, string Uno, string Varios)[] TEXTOS_ERROR =
        {
            (TiposErrorReparto.BULTO_SIN_DESCARGAR, "bulto sin descargar que cargó otro", "bultos sin descargar que cargó otro"),
            (TiposErrorReparto.JORNADA_CON_BULTOS, "jornada terminada con bultos en la furgoneta", "jornadas terminadas con bultos en la furgoneta"),
            (TiposErrorReparto.RECOGIDA_SIN_MARCAR, "recogida sin marcar", "recogidas sin marcar"),
            (TiposErrorReparto.ENTREGA_DESDE_OFICINA, "entrega que cerró la oficina", "entregas que cerró la oficina"),
            (TiposErrorReparto.COBRO_REPETIDO_REGULARIZADO, "cobro repetido que hubo que regularizar", "cobros repetidos que hubo que regularizar")
        };

        private static string DetalleDe(List<ErrorRepartoDTO> hechos)
        {
            List<string> partes = TEXTOS_ERROR
                .Select(t => new { t.Uno, t.Varios, Cuantos = hechos.Count(h => h.EsError && h.Tipo == t.Tipo) })
                .Where(t => t.Cuantos > 0).Select(t => Plural(t.Cuantos, t.Uno, t.Varios)).ToList();
            string texto = partes.Count == 0 ? "Sin errores."
                : (partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes.Last()) + ".";
            int informativos = hechos.Count(h => !h.EsError);
            return informativos == 0 ? texto : texto + $" Además, {Plural(informativos, "aviso informativo que no cuenta", "avisos informativos que no cuentan")} como error.";
        }
    }

    /// <summary>
    /// Errores del reparto por repartidor (Carlos 04/12/26: «Deben colgar del repartidor, para poder comparar unos con otros»): solo lo que está
    /// decidido que es un error (<see cref="ReglaErroresReparto"/>). Sin umbrales al nacer.
    /// </summary>
    public class KpiErroresReparto : IKpiTablero
    {
        public const string CLAVE = "ErroresReparto";

        public string Clave => CLAVE;
        public string Nombre => "Errores del reparto";
        public string Descripcion => "Errores de cada repartidor en la semana: bultos que constaban en su furgoneta, no descargó y cargó otro " +
            "otro día, jornadas terminadas con bultos encima, recogidas sin marcar, entregas que tuvo que cerrar la oficina y cobros repetidos que después hubo que deshacer o regularizar en su caja.";
        public IReadOnlyList<TipoDuenoKpi> TiposDueno { get; } = new[] { TipoDuenoKpi.Repartidor, TipoDuenoKpi.Empresa };
        public UnidadKpi Unidad => UnidadKpi.Unidades;
        public SentidoKpi Sentido => SentidoKpi.MenosEsMejor;
        public int DiasMaduracion => ReglaErroresReparto.DIAS_REGULARIZACION;
        public string PorQueMadura => "Un cobro repetido solo es un error si después se deshace o se regulariza: hay que dejar tiempo para que se haga.";
        public string AvisoProvisional => "Provisional: todavía puede subir si se regulariza algún cobro repetido de esa semana.";
        public bool TieneFuente => true;
        public int SemanasRecalcularSiempre => SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO;

        public List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes) =>
            ReglaErroresReparto.Valores(fuentes.ErroresReparto(periodo.Lunes, periodo.Hasta));
    }
}
