using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Reposiciones
{
    /// <summary>Una reposición leída en el destino (dbo.ReposicionesTraspasos, Omitida NULL): cuándo se preparó y cuándo se leyó su caja.</summary>
    public class LecturaReposicion
    {
        public string Origen { get; set; }
        public string Destino { get; set; }
        /// <summary>FechaPreparada: cuando el origen la terminó de preparar.</summary>
        public DateTime Preparada { get; set; }
        /// <summary>FechaRecibida: cuando se LEYÓ la caja en el destino (no cuando llegó la furgoneta).</summary>
        public DateTime Recibida { get; set; }
    }

    /// <summary>Lo aprendido de una ruta (origen → destino), sin los límites (dependen de la hora del calendario de cada fila).</summary>
    public class HoraAprendidaRuta
    {
        public string Origen { get; set; }
        public string Destino { get; set; }
        /// <summary>(a) Percentil 80 de la hora de lectura de las leídas EL MISMO DÍA en que se prepararon, al cuarto de hora hacia arriba. Null: pocas lecturas.</summary>
        public TimeSpan? MismoDia { get; set; }
        /// <summary>(b) Igual, de las leídas un día POSTERIOR al de preparación (la hora de lectura de ese día). Null: pocas lecturas.</summary>
        public TimeSpan? DiaPosterior { get; set; }
        public int LecturasMismoDia { get; set; }
        public int LecturasDiaPosterior { get; set; }
        /// <summary>La lectura más antigua de la ventana (null si no hay ninguna).</summary>
        public DateTime? PrimeraLectura { get; set; }
    }

    /// <summary>Una fila del GET api/Reposiciones/HorasLlegada: la hora del calendario y las que usa el motor de fechas de entrega.</summary>
    public class HoraLlegadaRutaDTO
    {
        public string Origen { get; set; }
        public string Destino { get; set; }
        /// <summary>La hora de llegada del calendario (la más temprana de las filas activas de la ruta; null si la ruta no está en el calendario).</summary>
        public TimeSpan? HoraCalendario { get; set; }
        /// <summary>(a) La que usa el motor para la llegada del mismo día (con los límites aplicados). Sin datos suficientes, la del calendario.</summary>
        public TimeSpan? HoraMismoDia { get; set; }
        public bool MismoDiaAprendida { get; set; }
        public int LecturasMismoDia { get; set; }
        /// <summary>(b) La que usa el motor para lo terminado antes de hoy que llega hoy. Sin datos suficientes, la del calendario.</summary>
        public TimeSpan? HoraDiaPosterior { get; set; }
        public bool DiaPosteriorAprendida { get; set; }
        public int LecturasDiaPosterior { get; set; }
        /// <summary>El primer día de la ventana (hoy menos <see cref="ReglaHoraLlegadaReposicion.DIAS_VENTANA"/>).</summary>
        public DateTime Desde { get; set; }
        /// <summary>La lectura más antigua dentro de la ventana.</summary>
        public DateTime? PrimeraLectura { get; set; }
        /// <summary>El interruptor (<see cref="InterruptorHoraLlegadaAprendida.CLAVE"/>): apagado, el motor usa el calendario aunque aquí salgan otras.</summary>
        public bool Encendido { get; set; }
    }

    /// <summary>
    /// Carlos (03/12/26): la hora de llegada de las reposiciones deja de ser la fija del calendario y se aprende de las lecturas reales de cada
    /// ruta (origen → destino, sin mirar la empresa: la furgoneta es la misma). Regla pura (sin BD).
    /// <para>De las reposiciones de los últimos <see cref="DIAS_VENTANA"/> días naturales (por la fecha de lectura) se separan (a) las leídas el
    /// mismo día en que se prepararon y (b) las leídas un día posterior (la hora de lectura de ese día). De cada grupo, el percentil
    /// <see cref="PERCENTIL"/> (interpolado, como PERCENTILE_CONT, que la BD no tiene) redondeado HACIA ARRIBA al cuarto de hora. Con menos de
    /// <see cref="LECTURAS_MINIMAS"/> lecturas en el grupo, la del calendario (que es también el valor inicial y el de respaldo).</para>
    /// <para>Límites: nunca después de <see cref="HORA_CIERRE_ALMACEN"/> (salvo que el propio calendario diga más tarde); (a) nunca antes de la
    /// hora del calendario menos <see cref="MARGEN_ANTES_CALENDARIO"/> (adelantar una promesa es lo arriesgado); (b) nunca antes de
    /// <see cref="HORA_APERTURA_ALMACEN"/> (es la lectura de por la mañana de lo que llegó tarde o vino en otro viaje: no tiene que ver con la
    /// hora del calendario, que para las tiendas es la de la tarde, y un suelo «calendario menos X» la anularía).</para>
    /// </summary>
    public static class ReglaHoraLlegadaReposicion
    {
        public const int DIAS_VENTANA = 60;
        public const int LECTURAS_MINIMAS = 8;
        public const double PERCENTIL = 0.80;
        public static readonly TimeSpan CUARTO_DE_HORA = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan MARGEN_ANTES_CALENDARIO = TimeSpan.FromHours(1);
        public static readonly TimeSpan HORA_APERTURA_ALMACEN = new TimeSpan(8, 0, 0);
        public static readonly TimeSpan HORA_CIERRE_ALMACEN = new TimeSpan(19, 0, 0);

        /// <summary>El primer día que cuenta (hoy menos <see cref="DIAS_VENTANA"/>).</summary>
        public static DateTime Desde(DateTime ahora) => ahora.Date.AddDays(-DIAS_VENTANA);

        /// <summary>Percentil interpolado (como PERCENTILE_CONT): null sin valores.</summary>
        public static TimeSpan? Percentil(IEnumerable<TimeSpan> valores, double percentil)
        {
            List<TimeSpan> ordenados = (valores ?? Enumerable.Empty<TimeSpan>()).OrderBy(v => v).ToList();
            if (!ordenados.Any())
            {
                return null;
            }
            double posicion = percentil * (ordenados.Count - 1);
            int abajo = (int)Math.Floor(posicion);
            int arriba = (int)Math.Ceiling(posicion);
            double fraccion = posicion - abajo;
            double ticks = ordenados[abajo].Ticks + (ordenados[arriba].Ticks - ordenados[abajo].Ticks) * fraccion;
            return new TimeSpan((long)Math.Round(ticks));
        }

        /// <summary>Al cuarto de hora HACIA ARRIBA (14:30 se queda; 14:30:01 → 14:45).</summary>
        public static TimeSpan RedondearArribaCuarto(TimeSpan hora)
        {
            long cuarto = CUARTO_DE_HORA.Ticks;
            long cuartos = (hora.Ticks + cuarto - 1) / cuarto;
            return new TimeSpan(cuartos * cuarto);
        }

        /// <summary>La de un grupo de lecturas: null con menos de <see cref="LECTURAS_MINIMAS"/>.</summary>
        public static TimeSpan? Aprender(IReadOnlyCollection<TimeSpan> horas)
        {
            if (horas == null || horas.Count < LECTURAS_MINIMAS)
            {
                return null;
            }
            return RedondearArribaCuarto(Percentil(horas, PERCENTIL).Value);
        }

        /// <summary>Lo aprendido de cada ruta con lecturas en la ventana. Descarta las leídas antes de prepararse (datos rotos).</summary>
        public static List<HoraAprendidaRuta> Aprender(IEnumerable<LecturaReposicion> lecturas, DateTime ahora)
        {
            DateTime desde = Desde(ahora);
            return (lecturas ?? Enumerable.Empty<LecturaReposicion>())
                .Where(l => l != null && Limpiar(l.Origen) != null && Limpiar(l.Destino) != null
                    && l.Recibida >= desde && l.Recibida >= l.Preparada)
                .GroupBy(l => new { Origen = Limpiar(l.Origen), Destino = Limpiar(l.Destino) })
                .Select(g =>
                {
                    List<TimeSpan> mismoDia = g.Where(l => l.Recibida.Date == l.Preparada.Date).Select(l => l.Recibida.TimeOfDay).ToList();
                    List<TimeSpan> diaPosterior = g.Where(l => l.Recibida.Date > l.Preparada.Date).Select(l => l.Recibida.TimeOfDay).ToList();
                    return new HoraAprendidaRuta
                    {
                        Origen = g.Key.Origen,
                        Destino = g.Key.Destino,
                        MismoDia = Aprender(mismoDia),
                        DiaPosterior = Aprender(diaPosterior),
                        LecturasMismoDia = mismoDia.Count,
                        LecturasDiaPosterior = diaPosterior.Count,
                        PrimeraLectura = g.Min(l => l.Recibida)
                    };
                })
                .OrderBy(r => r.Origen).ThenBy(r => r.Destino)
                .ToList();
        }

        /// <summary>(a) La que usa el motor para una fila del calendario con hora <paramref name="calendario"/>.</summary>
        public static TimeSpan EfectivaMismoDia(TimeSpan? aprendida, TimeSpan calendario)
        {
            return aprendida.HasValue
                ? Acotar(aprendida.Value, calendario - MARGEN_ANTES_CALENDARIO, Maximo(HORA_CIERRE_ALMACEN, calendario))
                : calendario;
        }

        /// <summary>(b) La que usa el motor para lo terminado antes de hoy que llega hoy con un viaje de hora <paramref name="calendario"/>.</summary>
        public static TimeSpan EfectivaDiaPosterior(TimeSpan? aprendida, TimeSpan calendario)
        {
            return aprendida.HasValue
                ? Acotar(aprendida.Value, HORA_APERTURA_ALMACEN, Maximo(HORA_CIERRE_ALMACEN, calendario))
                : calendario;
        }

        /// <summary>El listado del GET: las rutas del calendario (filas activas) y las que solo tienen lecturas.</summary>
        public static List<HoraLlegadaRutaDTO> Listar(IEnumerable<ReposicionCalendario> calendario, IEnumerable<HoraAprendidaRuta> aprendidas,
            DateTime ahora, bool encendido)
        {
            Dictionary<string, TimeSpan> horaCalendario = (calendario ?? Enumerable.Empty<ReposicionCalendario>())
                .Where(f => f != null && f.Activo && Limpiar(f.AlmacenOrigen) != null && Limpiar(f.AlmacenDestino) != null)
                .GroupBy(f => Clave(f.AlmacenOrigen, f.AlmacenDestino))
                .ToDictionary(g => g.Key, g => g.Min(f => f.HoraLlegadaHabitual));
            Dictionary<string, HoraAprendidaRuta> porRuta = (aprendidas ?? Enumerable.Empty<HoraAprendidaRuta>())
                .Where(a => a != null)
                .GroupBy(a => Clave(a.Origen, a.Destino))
                .ToDictionary(g => g.Key, g => g.First());

            return horaCalendario.Keys.Union(porRuta.Keys)
                .Select(clave =>
                {
                    string[] partes = clave.Split('|');
                    porRuta.TryGetValue(clave, out HoraAprendidaRuta a);
                    TimeSpan? cal = horaCalendario.TryGetValue(clave, out TimeSpan h) ? h : (TimeSpan?)null;
                    return new HoraLlegadaRutaDTO
                    {
                        Origen = partes[0],
                        Destino = partes[1],
                        HoraCalendario = cal,
                        HoraMismoDia = cal.HasValue ? EfectivaMismoDia(a?.MismoDia, cal.Value) : a?.MismoDia,
                        MismoDiaAprendida = a?.MismoDia != null,
                        LecturasMismoDia = a?.LecturasMismoDia ?? 0,
                        HoraDiaPosterior = cal.HasValue ? EfectivaDiaPosterior(a?.DiaPosterior, cal.Value) : a?.DiaPosterior,
                        DiaPosteriorAprendida = a?.DiaPosterior != null,
                        LecturasDiaPosterior = a?.LecturasDiaPosterior ?? 0,
                        Desde = Desde(ahora),
                        PrimeraLectura = a?.PrimeraLectura,
                        Encendido = encendido
                    };
                })
                .OrderBy(r => r.Origen).ThenBy(r => r.Destino)
                .ToList();
        }

        internal static string Clave(string origen, string destino) => Limpiar(origen) + "|" + Limpiar(destino);

        private static TimeSpan Acotar(TimeSpan valor, TimeSpan minimo, TimeSpan maximo)
        {
            if (valor < minimo)
            {
                return minimo;
            }
            return valor > maximo ? maximo : valor;
        }

        private static TimeSpan Maximo(TimeSpan a, TimeSpan b) => a > b ? a : b;

        internal static string Limpiar(string valor)
        {
            string limpio = valor?.Trim().ToUpperInvariant();
            return string.IsNullOrEmpty(limpio) ? null : limpio;
        }
    }

    /// <summary>
    /// Las horas aprendidas que usa el motor de fechas de entrega (#606) en UNA ejecución. Sin ruta aprendida, la del calendario.
    /// </summary>
    public class HorasLlegadaReposiciones
    {
        private readonly Dictionary<string, HoraAprendidaRuta> porRuta;

        public HorasLlegadaReposiciones(IEnumerable<HoraAprendidaRuta> aprendidas)
        {
            porRuta = (aprendidas ?? Enumerable.Empty<HoraAprendidaRuta>())
                .Where(a => a != null)
                .GroupBy(a => ReglaHoraLlegadaReposicion.Clave(a.Origen, a.Destino))
                .ToDictionary(g => g.Key, g => g.First());
        }

        /// <summary>
        /// El calendario con la hora aprendida en cada fila (copias: el original no se toca). Las filas que cierran el mismo día de la llegada
        /// (LaborablesAntelacionCierre 0, las de las tiendas a Algete) llevan la (a); las que cierran un día antes, la (b), porque su caja se
        /// prepara un día anterior al de la lectura.
        /// </summary>
        public List<ReposicionCalendario> Aplicar(IEnumerable<ReposicionCalendario> calendario)
        {
            return (calendario ?? Enumerable.Empty<ReposicionCalendario>())
                .Select(f =>
                {
                    if (f == null || !porRuta.TryGetValue(ReglaHoraLlegadaReposicion.Clave(f.AlmacenOrigen, f.AlmacenDestino), out HoraAprendidaRuta a))
                    {
                        return f;
                    }
                    TimeSpan hora = f.LaborablesAntelacionCierre == 0
                        ? ReglaHoraLlegadaReposicion.EfectivaMismoDia(a.MismoDia, f.HoraLlegadaHabitual)
                        : ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(a.DiaPosterior, f.HoraLlegadaHabitual);
                    return hora == f.HoraLlegadaHabitual ? f : Copia(f, hora);
                })
                .ToList();
        }

        /// <summary>
        /// Sugerencia 1760: (a) la hora de llegada de lo que se prepara y se lee el mismo día (hora del calendario <paramref name="calendario"/>),
        /// para la puntual de un día sin viaje del calendario.
        /// </summary>
        public TimeSpan MismoDia(string origen, string destino, TimeSpan calendario)
        {
            porRuta.TryGetValue(ReglaHoraLlegadaReposicion.Clave(origen, destino), out HoraAprendidaRuta a);
            return ReglaHoraLlegadaReposicion.EfectivaMismoDia(a?.MismoDia, calendario);
        }

        /// <summary>(b) La hora de llegada de lo terminado antes de hoy que viene en el viaje de hoy (hora del calendario <paramref name="calendario"/>).</summary>
        public TimeSpan DiaPosterior(string origen, string destino, TimeSpan calendario)
        {
            porRuta.TryGetValue(ReglaHoraLlegadaReposicion.Clave(origen, destino), out HoraAprendidaRuta a);
            return ReglaHoraLlegadaReposicion.EfectivaDiaPosterior(a?.DiaPosterior, calendario);
        }

        private static ReposicionCalendario Copia(ReposicionCalendario f, TimeSpan hora)
        {
            return new ReposicionCalendario
            {
                Id = f.Id,
                Empresa = f.Empresa,
                AlmacenOrigen = f.AlmacenOrigen,
                AlmacenDestino = f.AlmacenDestino,
                DiaSemana = f.DiaSemana,
                HoraCierre = f.HoraCierre,
                HoraLlegadaHabitual = hora,
                LaborablesAntelacionCierre = f.LaborablesAntelacionCierre,
                Activo = f.Activo,
                Usuario = f.Usuario,
                FechaModificacion = f.FechaModificacion
            };
        }

        /// <summary>
        /// Las del motor: null (= el calendario) con el interruptor apagado. Lecturas con caché de <see cref="CacheLecturasReposicion.DURACION"/>:
        /// una lectura de la BD como mucho cada 10 minutos, por muchos pedidos que calcule el job de promesa en riesgo.
        /// </summary>
        public static HorasLlegadaReposiciones PorDefecto(DateTime ahora)
        {
            try
            {
                if (!InterruptorHoraLlegadaAprendida.Encendido())
                {
                    return null;
                }
                return new HorasLlegadaReposiciones(ReglaHoraLlegadaReposicion.Aprender(CacheLecturasReposicion.Actuales(ahora), ahora));
            }
            catch
            {
                return null; // nunca rompe el cálculo de la fecha: el calendario
            }
        }
    }

    /// <summary>
    /// El interruptor: ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. Sin fila o con cualquier valor que no sea «0», ENCENDIDO
    /// (Carlos lo quiere encendido; los límites de <see cref="ReglaHoraLlegadaReposicion"/> y el respaldo del calendario lo hacen seguro). «0»: el
    /// motor vuelve a la hora fija del calendario. Caché de 5 minutos; si no se puede leer, el último valor (o encendido).
    /// </summary>
    public static class InterruptorHoraLlegadaAprendida
    {
        public const string CLAVE = "FechasEntrega.HoraLlegadaReposicionAprendida";
        internal const string USUARIO_DEFECTO = "(defecto)";

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<bool> Sustituto { get; set; }

        private static readonly InterruptorCacheado interruptor = new InterruptorCacheado(
            () => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE),
            TimeSpan.FromMinutes(5));

        public static bool Encendido() => Sustituto != null ? Sustituto() : interruptor.EstaActivo();
    }

    /// <summary>Las lecturas de dbo.ReposicionesTraspasos de la ventana, con caché de 10 minutos. Si fallan: ELMAH y ninguna (= el calendario).</summary>
    public static class CacheLecturasReposicion
    {
        public static readonly TimeSpan DURACION = TimeSpan.FromMinutes(10);
        private static readonly object cerrojo = new object();
        private static List<LecturaReposicion> enCache;
        private static DateTime leidasUtc;

        /// <summary>Para los tests (null = la BD).</summary>
        internal static Func<DateTime, List<LecturaReposicion>> Sustituto { get; set; }

        internal const string SQL_LECTURAS = @"
SELECT RTRIM(Origen) AS Origen, RTRIM(Destino) AS Destino, FechaPreparada, FechaRecibida
FROM dbo.ReposicionesTraspasos WITH (NOLOCK)
WHERE Omitida IS NULL AND FechaPreparada IS NOT NULL AND FechaRecibida IS NOT NULL AND FechaRecibida >= @desde";

        public static List<LecturaReposicion> Actuales(DateTime ahora)
        {
            if (Sustituto != null)
            {
                return Sustituto(ahora);
            }
            lock (cerrojo)
            {
                if (enCache != null && DateTime.UtcNow - leidasUtc < DURACION)
                {
                    return enCache;
                }
            }
            List<LecturaReposicion> leidas;
            try
            {
                leidas = Leer(ReglaHoraLlegadaReposicion.Desde(ahora));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Hora de llegada de las reposiciones] No se han podido leer las lecturas; se usa el calendario: " + ex.Message, ex));
                leidas = new List<LecturaReposicion>();
            }
            lock (cerrojo)
            {
                enCache = leidas;
                leidasUtc = DateTime.UtcNow;
            }
            return leidas;
        }

        public static void Olvidar()
        {
            lock (cerrojo)
            {
                enCache = null;
            }
        }

        private static List<LecturaReposicion> Leer(DateTime desde)
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            string cadena = new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = "NestoAPI-HoraLlegadaReposiciones", Enlist = false }.ConnectionString;
            var lecturas = new List<LecturaReposicion>();
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(SQL_LECTURAS, conexion) { CommandTimeout = 15 })
            {
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                conexion.Open();
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        if (lector.IsDBNull(0) || lector.IsDBNull(1) || lector.IsDBNull(2) || lector.IsDBNull(3))
                        {
                            continue;
                        }
                        lecturas.Add(new LecturaReposicion
                        {
                            Origen = lector.GetString(0),
                            Destino = lector.GetString(1),
                            Preparada = lector.GetDateTime(2),
                            Recibida = lector.GetDateTime(3)
                        });
                    }
                }
            }
            return lecturas;
        }
    }
}
