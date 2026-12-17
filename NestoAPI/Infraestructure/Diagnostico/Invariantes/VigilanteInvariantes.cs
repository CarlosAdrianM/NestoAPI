using Hangfire;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Diagnostico.Invariantes
{
    // Incidencia 1629, capa 3 (Carlos 10/12/26): el vigilante nocturno de invariantes. Ver docs/claude/plataforma-avisos.md.

    /// <summary>Interruptor <see cref="ConfiguracionInvariantes.CLAVE_MODO"/>: Apagado, Sombra (sin fila) o Avisos.</summary>
    public enum ModoInvariantes
    {
        Apagado,
        Sombra,
        Avisos
    }

    /// <summary>ParametrosUsuario empresa 1 «(defecto)». Tolerante: sin fila o si no se puede leer, Sombra y sin destinatarios.</summary>
    public static class ConfiguracionInvariantes
    {
        public const string CLAVE_MODO = "Diagnostico.Invariantes";
        /// <summary>Destinatarios del correo en modo Avisos, separados por «;» o «,». Vacío = no se envía nada.</summary>
        public const string CLAVE_CORREO = "Diagnostico.Invariantes.Correo";
        internal const string USUARIO_DEFECTO = "(defecto)";

        /// <summary>«Apagado»/«0», «Avisos»/«2»; cualquier otra cosa (o sin fila), Sombra.</summary>
        public static ModoInvariantes InterpretarModo(string valor)
        {
            switch (valor?.Trim().ToUpperInvariant())
            {
                case "APAGADO":
                case "0":
                    return ModoInvariantes.Apagado;
                case "AVISOS":
                case "2":
                    return ModoInvariantes.Avisos;
                default:
                    return ModoInvariantes.Sombra;
            }
        }

        public static List<string> InterpretarCorreos(string valor) => (valor ?? string.Empty)
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Trim())
            .Where(c => c.Contains("@"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        /// <summary>Nunca lanza.</summary>
        public static ModoInvariantes LeerModo(ILectorParametrosUsuario lector = null)
        {
            try
            {
                return InterpretarModo((lector ?? new LectorParametrosUsuario()).LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE_MODO));
            }
            catch
            {
                return ModoInvariantes.Sombra;
            }
        }

        /// <summary>Nunca lanza.</summary>
        public static List<string> LeerCorreos(ILectorParametrosUsuario lector = null)
        {
            try
            {
                return InterpretarCorreos((lector ?? new LectorParametrosUsuario()).LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE_CORREO));
            }
            catch
            {
                return new List<string>();
            }
        }
    }

    public class EjemploInvarianteDTO
    {
        public string Referencia { get; set; }
        public string Detalle { get; set; }
    }

    public class ResultadoInvarianteDTO
    {
        public string Clave { get; set; }
        public string Nombre { get; set; }
        public string Area { get; set; }
        public DateTime Desde { get; set; }
        public string QueHacer { get; set; }
        /// <summary>Cuándo se midió (null: todavía nunca).</summary>
        public DateTime? Cuando { get; set; }
        /// <summary>Filas que incumplen la regla (null: no se pudo medir o nunca se ha medido).</summary>
        public int? Total { get; set; }
        /// <summary>Hasta <see cref="CatalogoInvariantes.TOPE_EJEMPLOS"/>.</summary>
        public List<EjemploInvarianteDTO> Ejemplos { get; set; } = new List<EjemploInvarianteDTO>();
        /// <summary>En modo Avisos, los ejemplos que no se habían avisado nunca.</summary>
        public int Nuevos { get; set; }
        public long Milisegundos { get; set; }
        /// <summary>Null si se midió bien.</summary>
        public string Error { get; set; }
        public bool NoSePudoMedir => Error != null;
    }

    /// <summary>Una pasada (lo que se guarda en Modificaciones, Tabla <see cref="InvariantesJobsService.TABLA"/>).</summary>
    public class PasadaInvariantesDTO
    {
        public DateTime Inicio { get; set; }
        public DateTime Fin { get; set; }
        public string Modo { get; set; }
        /// <summary>Quién la lanzó a mano (null: el job de la noche).</summary>
        public string Usuario { get; set; }
        /// <summary>Null: todas.</summary>
        public string Clave { get; set; }
        public List<ResultadoInvarianteDTO> Resultados { get; set; } = new List<ResultadoInvarianteDTO>();
        public List<string> CorreoA { get; set; } = new List<string>();
        public string Texto { get; set; }
    }

    /// <summary>GET api/Diagnostico/Invariantes: lo último medido de cada invariante.</summary>
    public class EstadoInvariantesDTO
    {
        public string Modo { get; set; }
        public DateTime? UltimaPasada { get; set; }
        public List<ResultadoInvarianteDTO> Invariantes { get; set; } = new List<ResultadoInvarianteDTO>();
    }

    /// <summary>POST api/Diagnostico/Invariantes/Medir.</summary>
    public class LanzamientoInvariantesDTO
    {
        public string JobId { get; set; }
        public string Clave { get; set; }
        public List<string> Invariantes { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    public interface IEjecutorInvariantes
    {
        List<FilaInvariante> Ejecutar(Invariante invariante, DateTime ahora, int tope);
    }

    /// <summary>Cada consulta con su contexto y <see cref="TIEMPO_ESPERA"/> s; solo SqlQuery (SELECT), nunca SaveChanges.</summary>
    public class EjecutorInvariantesSql : IEjecutorInvariantes
    {
        public const int TIEMPO_ESPERA = 120;

        public List<FilaInvariante> Ejecutar(Invariante invariante, DateTime ahora, int tope)
        {
            if (invariante.Medir != null)
            {
                return invariante.Medir(ahora, tope);
            }
            using (var db = new NVEntities())
            {
                db.Database.CommandTimeout = TIEMPO_ESPERA;
                return db.Database.SqlQuery<FilaInvariante>(invariante.Sql,
                    new SqlParameter("@Desde", invariante.Desde),
                    new SqlParameter("@Ahora", ahora),
                    new SqlParameter("@Tope", tope)).ToList();
            }
        }
    }

    /// <summary>Mide una detrás de otra; el fallo de una nunca para a las demás. Pura salvo por el ejecutor.</summary>
    public static class MedidorInvariantes
    {
        public static string Prefijo(DateTime dia) => $"[Invariantes {dia:dd/MM/yy}]";

        public static List<ResultadoInvarianteDTO> Medir(IEnumerable<Invariante> invariantes, IEjecutorInvariantes ejecutor, Func<DateTime> ahora, int tope)
        {
            var resultados = new List<ResultadoInvarianteDTO>();
            foreach (Invariante invariante in invariantes ?? Enumerable.Empty<Invariante>())
            {
                var r = new ResultadoInvarianteDTO
                {
                    Clave = invariante.Clave,
                    Nombre = invariante.Nombre,
                    Area = invariante.Area,
                    Desde = invariante.Desde,
                    QueHacer = invariante.QueHacer
                };
                Stopwatch reloj = Stopwatch.StartNew();
                try
                {
                    DateTime momento = ahora();
                    r.Cuando = momento;
                    List<FilaInvariante> filas = ejecutor.Ejecutar(invariante, momento, tope) ?? new List<FilaInvariante>();
                    r.Total = filas.Count == 0 ? 0 : Math.Max(filas.Max(f => f.Total), filas.Count);
                    r.Ejemplos = filas.Take(tope).Select(f => new EjemploInvarianteDTO { Referencia = f.Referencia?.Trim(), Detalle = f.Detalle?.Trim() }).ToList();
                }
                catch (Exception ex)
                {
                    r.Total = null;
                    r.Error = MedidorConsultas.MensajeCompleto(ex);
                }
                reloj.Stop();
                r.Milisegundos = reloj.ElapsedMilliseconds;
                resultados.Add(r);
            }
            return resultados;
        }

        public static string Huella(string clave, string referencia) => (clave ?? string.Empty).Trim() + "|" + (referencia ?? string.Empty).Trim();

        public static string Linea(ResultadoInvarianteDTO r)
        {
            if (r.NoSePudoMedir)
            {
                return $"- {r.Clave} ({r.Area}): NO SE PUDO MEDIR tras {r.Milisegundos} ms: {r.Error}";
            }
            string linea = $"- {r.Clave} ({r.Area}): {r.Total} en {r.Milisegundos} ms.";
            if (r.Total > 0 && r.Ejemplos.Any())
            {
                linea += " Ej.: " + r.Ejemplos.First().Detalle;
            }
            return linea;
        }

        public static string Texto(PasadaInvariantesDTO p)
        {
            int conFilas = p.Resultados.Count(r => r.Total > 0);
            int sinMedir = p.Resultados.Count(r => r.NoSePudoMedir);
            string quien = string.IsNullOrWhiteSpace(p.Usuario) ? string.Empty : $", lanzada por {p.Usuario}";
            string cabecera = $"{Prefijo(p.Inicio)} {p.Resultados.Count} invariantes del {p.Inicio:dd/MM/yyyy HH:mm} a las {p.Fin:HH:mm}, modo {p.Modo}{quien}: " +
                (conFilas == 0 ? "ninguna con filas" : $"{conFilas} con filas ({p.Resultados.Where(r => r.Total > 0).Sum(r => r.Total)} en total)") +
                (sinMedir == 0 ? "." : $", {sinMedir} sin poder medir.") +
                (p.CorreoA.Any() ? $" Correo con lo nuevo a {string.Join(", ", p.CorreoA)}." : string.Empty);
            return cabecera + Environment.NewLine + string.Join(Environment.NewLine, p.Resultados.Select(Linea));
        }
    }

    /// <summary>
    /// El vigilante: mide, deja UNA entrada en ELMAH con el resumen y guarda la pasada; en modo Avisos (solo el job programado), además,
    /// correo a los destinatarios con las filas NUEVAS (huella «clave|referencia» en Modificaciones, Tabla
    /// <see cref="InvariantesJobsService.TABLA_AVISADOS"/>). Nunca lanza.
    /// </summary>
    public class VigilanteInvariantes
    {
        internal const string REMITENTE = "nesto@nuevavision.es";
        internal const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";

        private readonly IEjecutorInvariantes ejecutor;
        private readonly Func<DateTime> ahora;
        private readonly Func<ModoInvariantes> modo;
        private readonly Func<List<string>> destinatarios;
        private readonly Func<HashSet<string>> yaAvisados;
        private readonly Action<IEnumerable<string>> apuntarAvisados;
        private readonly IServicioCorreoElectronico correo;
        private readonly Action<Exception> registrar;
        private readonly Action<PasadaInvariantesDTO> guardar;

        internal VigilanteInvariantes(IEjecutorInvariantes ejecutor, Func<DateTime> ahora, Func<ModoInvariantes> modo, Func<List<string>> destinatarios,
            Func<HashSet<string>> yaAvisados, Action<IEnumerable<string>> apuntarAvisados, IServicioCorreoElectronico correo,
            Action<Exception> registrar, Action<PasadaInvariantesDTO> guardar)
        {
            this.ejecutor = ejecutor ?? throw new ArgumentNullException(nameof(ejecutor));
            this.ahora = ahora ?? (() => DateTime.Now);
            this.modo = modo ?? (() => ModoInvariantes.Sombra);
            this.destinatarios = destinatarios ?? (() => new List<string>());
            this.yaAvisados = yaAvisados ?? (() => new HashSet<string>());
            this.apuntarAvisados = apuntarAvisados ?? (_ => { });
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.registrar = registrar ?? (_ => { });
            this.guardar = guardar ?? (_ => { });
        }

        /// <param name="programado">True: el job de la noche (respeta Apagado y puede avisar). False: a mano (mide siempre, en sombra).</param>
        /// <returns>Null si está apagado (y es el job) o si la medición entera ha fallado.</returns>
        public PasadaInvariantesDTO Ejecutar(IList<Invariante> invariantes, bool programado, string usuario, string clave)
        {
            try
            {
                ModoInvariantes modoActual = programado ? modo() : ModoInvariantes.Sombra;
                if (modoActual == ModoInvariantes.Apagado)
                {
                    return null;
                }
                var pasada = new PasadaInvariantesDTO { Inicio = ahora(), Modo = modoActual.ToString(), Usuario = usuario, Clave = clave };
                pasada.Resultados = MedidorInvariantes.Medir(invariantes, ejecutor, ahora, CatalogoInvariantes.TOPE_EJEMPLOS);
                pasada.Fin = ahora();
                if (modoActual == ModoInvariantes.Avisos)
                {
                    Avisar(pasada, new HashSet<string>(invariantes.Where(i => i.SinCorreo).Select(i => i.Clave)));
                }
                pasada.Texto = MedidorInvariantes.Texto(pasada);
                registrar(new Exception(pasada.Texto));
                try
                {
                    guardar(pasada);
                }
                catch (Exception ex)
                {
                    registrar(new Exception($"{MedidorInvariantes.Prefijo(pasada.Inicio)} No se ha podido guardar la pasada en Modificaciones: {ex.Message}", ex));
                }
                return pasada;
            }
            catch (Exception ex)
            {
                try
                {
                    registrar(new Exception($"{MedidorInvariantes.Prefijo(DateTime.Now)} El vigilante ha fallado: {ex.Message}", ex));
                }
                catch
                {
                    // nunca lanza
                }
                return null;
            }
        }

        /// <param name="sinCorreo">Las claves que se miden pero no se avisan (<see cref="Invariante.SinCorreo"/>).</param>
        private void Avisar(PasadaInvariantesDTO pasada, HashSet<string> sinCorreo)
        {
            List<string> para = destinatarios() ?? new List<string>();
            if (!para.Any())
            {
                return;
            }
            HashSet<string> avisados = yaAvisados() ?? new HashSet<string>();
            var nuevos = new List<(ResultadoInvarianteDTO Resultado, List<EjemploInvarianteDTO> Filas)>();
            foreach (ResultadoInvarianteDTO r in pasada.Resultados.Where(r => r.Total > 0 && !sinCorreo.Contains(r.Clave)))
            {
                List<EjemploInvarianteDTO> filas = r.Ejemplos.Where(e => !avisados.Contains(MedidorInvariantes.Huella(r.Clave, e.Referencia))).ToList();
                r.Nuevos = filas.Count;
                if (filas.Any())
                {
                    nuevos.Add((r, filas));
                }
            }
            if (!nuevos.Any())
            {
                return;
            }
            using (MailMessage mail = ConstruirCorreo(pasada, nuevos, para))
            {
                if (!correo.EnviarCorreoSMTP(mail))
                {
                    registrar(new Exception($"{MedidorInvariantes.Prefijo(pasada.Inicio)} No se ha podido mandar el correo a {string.Join(", ", para)}: se volverá a intentar la próxima noche."));
                    return;
                }
            }
            pasada.CorreoA = para;
            try
            {
                apuntarAvisados(nuevos.SelectMany(n => n.Filas.Select(f => MedidorInvariantes.Huella(n.Resultado.Clave, f.Referencia))).ToList());
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{MedidorInvariantes.Prefijo(pasada.Inicio)} No se ha podido dejar el rastro de lo avisado: {ex.Message}", ex));
            }
        }

        internal static MailMessage ConstruirCorreo(PasadaInvariantesDTO pasada, IList<(ResultadoInvarianteDTO Resultado, List<EjemploInvarianteDTO> Filas)> nuevos, IEnumerable<string> para)
        {
            int total = nuevos.Sum(n => n.Filas.Count);
            var mail = new MailMessage
            {
                From = new MailAddress(REMITENTE, NOMBRE_REMITENTE),
                Subject = $"{MedidorInvariantes.Prefijo(pasada.Inicio)} {total} {(total == 1 ? "dato a medias nuevo" : "datos a medias nuevos")} en {nuevos.Count} {(nuevos.Count == 1 ? "regla" : "reglas")}",
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            foreach (string direccion in para)
            {
                mail.To.Add(direccion);
            }
            var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<p>El vigilante de invariantes de la noche ha encontrado datos que incumplen reglas que siempre deberían cumplirse. Solo van las filas " +
                $"que no se habían avisado antes; el estado completo, en GET api/Diagnostico/Invariantes.</p>");
            foreach ((ResultadoInvarianteDTO r, List<EjemploInvarianteDTO> filas) in nuevos)
            {
                _ = sb.AppendLine($"<h3>{H(r.Nombre)} ({H(r.Area)}): {filas.Count} nuevas de {r.Total}</h3>");
                _ = sb.AppendLine($"<p><b>Qué hacer:</b> {H(r.QueHacer)}</p><ul>");
                foreach (EjemploInvarianteDTO f in filas)
                {
                    _ = sb.AppendLine($"<li>{H(f.Detalle)}</li>");
                }
                _ = sb.AppendLine("</ul>");
            }
            List<ResultadoInvarianteDTO> sinMedir = pasada.Resultados.Where(r => r.NoSePudoMedir).ToList();
            if (sinMedir.Any())
            {
                _ = sb.AppendLine("<p><b>No se pudieron medir:</b> " + H(string.Join(", ", sinMedir.Select(r => r.Clave))) + " (el error, en ELMAH).</p>");
            }
            _ = sb.AppendLine("</body></html>");
            mail.Body = sb.ToString();
            return mail;
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }

    public interface IProgramadorInvariantes
    {
        /// <summary>Encola YA la medición (todas o la de <paramref name="clave"/>) en Hangfire; devuelve el JobId.</summary>
        string Encolar(string clave, string usuario);
    }

    public class ProgramadorInvariantesHangfire : IProgramadorInvariantes
    {
        public string Encolar(string clave, string usuario) => BackgroundJob.Enqueue(() => InvariantesJobsService.Medir(clave, usuario));
    }

    /// <summary>Los trabajos de Hangfire (sin reintentos: es una medición; se relanza a mano si hace falta).</summary>
    public static class InvariantesJobsService
    {
        public const string JOB_ID = "invariantes-vigilante";
        /// <summary>Todos los días a las 0:50 (ningún otro job nocturno a esa hora).</summary>
        public const string CRON = "50 0 * * *";
        public const string TABLA = "Invariantes";
        public const string TABLA_AVISADOS = "InvariantesAvisados";
        public const string COLA = MedicionConsultasJobsService.COLA;
        internal const string USUARIO_ELMAH = "Sistema (invariantes)";
        /// <summary>Las pasadas se buscan en los últimos 30 días; lo avisado, en los últimos 180.</summary>
        internal const int DIAS_PASADAS = 30;
        internal const int DIAS_AVISADOS = 180;
        internal const int MAXIMO_PASADAS_LEIDAS = 60;

        /// <summary>El job de la noche: respeta el interruptor (Apagado / Sombra / Avisos).</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static Task Vigilar()
        {
            _ = Crear().Ejecutar(CatalogoInvariantes.Crear(), true, null, null);
            return Task.CompletedTask;
        }

        /// <summary>A mano (POST api/Diagnostico/Invariantes/Medir): una o todas, siempre en sombra (nunca manda correo).</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static Task Medir(string clave, string usuario)
        {
            List<Invariante> invariantes = Filtrar(CatalogoInvariantes.Crear(), clave);
            _ = Crear().Ejecutar(invariantes, false, usuario, string.IsNullOrWhiteSpace(clave) ? null : clave.Trim());
            return Task.CompletedTask;
        }

        internal static List<Invariante> Filtrar(List<Invariante> catalogo, string clave) => string.IsNullOrWhiteSpace(clave)
            ? catalogo
            : catalogo.Where(i => string.Equals(i.Clave, clave.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        internal static VigilanteInvariantes Crear() => new VigilanteInvariantes(
            new EjecutorInvariantesSql(),
            () => DateTime.Now,
            () => ConfiguracionInvariantes.LeerModo(),
            () => ConfiguracionInvariantes.LeerCorreos(),
            LeerAvisados,
            ApuntarAvisados,
            new ServicioCorreoElectronico(),
            ex => ElmahHelper.Log(ex, USUARIO_ELMAH),
            Guardar);

        internal static HashSet<string> LeerAvisados()
        {
            using (var db = new NVEntities())
            {
                DateTime desde = DateTime.Now.Date.AddDays(-DIAS_AVISADOS);
                return new HashSet<string>(db.Modificaciones
                    .Where(m => m.Fecha >= desde && m.Tabla == TABLA_AVISADOS)
                    .Select(m => m.Anterior)
                    .ToList()
                    .Where(a => a != null)
                    .Select(a => a.Trim()), StringComparer.OrdinalIgnoreCase);
            }
        }

        internal static void ApuntarAvisados(IEnumerable<string> huellas)
        {
            using (var db = new NVEntities())
            {
                foreach (string huella in huellas)
                {
                    _ = db.Modificaciones.Add(new Modificacion { Tabla = TABLA_AVISADOS, Anterior = huella, Nuevo = "Avisado por correo", Usuario = "NestoAPI" });
                }
                _ = db.SaveChanges();
            }
        }

        internal static void Guardar(PasadaInvariantesDTO pasada)
        {
            using (var db = new NVEntities())
            {
                _ = db.Modificaciones.Add(new Modificacion
                {
                    Tabla = TABLA,
                    Anterior = $"{pasada.Inicio:yyyy-MM-dd HH:mm}" + (pasada.Clave == null ? string.Empty : " " + pasada.Clave),
                    Nuevo = JsonConvert.SerializeObject(pasada),
                    Usuario = "NestoAPI"
                });
                _ = db.SaveChanges();
            }
        }

        /// <summary>Las pasadas guardadas de los últimos <see cref="DIAS_PASADAS"/> días, la más reciente primero.</summary>
        public static List<PasadaInvariantesDTO> LeerPasadas()
        {
            using (var db = new NVEntities())
            {
                DateTime desde = DateTime.Now.Date.AddDays(-DIAS_PASADAS);
                return db.Modificaciones
                    .Where(m => m.Fecha >= desde && m.Tabla == TABLA)
                    .OrderByDescending(m => m.id)
                    .Select(m => m.Nuevo)
                    .Take(MAXIMO_PASADAS_LEIDAS)
                    .ToList()
                    .Where(j => !string.IsNullOrWhiteSpace(j))
                    .Select(j => JsonConvert.DeserializeObject<PasadaInvariantesDTO>(j))
                    .ToList();
            }
        }

        /// <summary>LA REGLA (pura) del GET: por cada invariante del catálogo, su medida más reciente (la pasada puede ser de una sola).</summary>
        public static EstadoInvariantesDTO Estado(IEnumerable<Invariante> catalogo, IEnumerable<PasadaInvariantesDTO> pasadas, ModoInvariantes modo)
        {
            List<PasadaInvariantesDTO> lista = (pasadas ?? Enumerable.Empty<PasadaInvariantesDTO>()).Where(p => p != null).ToList();
            var estado = new EstadoInvariantesDTO { Modo = modo.ToString(), UltimaPasada = lista.Any() ? lista.Max(p => p.Inicio) : (DateTime?)null };
            foreach (Invariante i in catalogo)
            {
                ResultadoInvarianteDTO ultimo = lista
                    .SelectMany(p => p.Resultados ?? new List<ResultadoInvarianteDTO>())
                    .Where(r => string.Equals(r.Clave, i.Clave, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.Cuando ?? DateTime.MinValue)
                    .FirstOrDefault();
                estado.Invariantes.Add(ultimo ?? new ResultadoInvarianteDTO { Clave = i.Clave, Nombre = i.Nombre, Area = i.Area, Desde = i.Desde, QueHacer = i.QueHacer });
                if (ultimo != null)
                {
                    // El nombre y el «qué hacer» de hoy (pueden haber cambiado desde la pasada)
                    ultimo.Nombre = i.Nombre;
                    ultimo.Area = i.Area;
                    ultimo.Desde = i.Desde;
                    ultimo.QueHacer = i.QueHacer;
                }
            }
            return estado;
        }
    }
}
