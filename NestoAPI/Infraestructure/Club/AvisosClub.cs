using Hangfire;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918, corte 4 (parte de la API): los avisos del club, por la campana de Nesto (buzón) y la push de NestoApp al vendedor.
    // Todos APAGADOS con el club (Club.Activo); los de los vendedores, además, solo con el club en vigor. Sin repetir: cada aviso deja
    // su clave en dbo.Modificaciones (Tabla «ClubAviso»), como el recordatorio de autorizaciones (Nesto#657).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Un aviso a mandar: a los usuarios del buzón y, si es para un vendedor, también a su NestoApp.</summary>
    public class AvisoClubDTO
    {
        public string Tipo { get; set; }
        /// <summary>El vendedor (avisos a vendedores) o el grupo que aprueba (Calle / Telefono).</summary>
        public string Para { get; set; }
        public List<string> Usuarios { get; set; } = new List<string>();
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
        /// <summary>Las claves del rastro (Modificaciones.Anterior) que se apuntan al mandarlo.</summary>
        public List<string> Claves { get; set; } = new List<string>();
    }

    public class ResultadoAvisosClubDTO
    {
        public DateTime Fecha { get; set; }
        public bool Activo { get; set; }
        public bool Vigente { get; set; }
        public bool Enviado { get; set; }
        public List<AvisoClubDTO> Avisos { get; set; } = new List<AvisoClubDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#918 corte 4: qué avisar y cuándo. Pura.</summary>
    public static class ReglaAvisosClub
    {
        public const string TABLA_RASTRO = "ClubAviso";
        public const string TIPO_ZONA = "ClubZonaAviso";
        public const string TIPO_IMPAGADO = "ClubImpagado";
        public const string TIPO_PROPUESTAS = "ClubPropuestas";
        public const string TIPO_CERCA_DE_ORO = "ClubCercaDeOro";
        public const string VISTA = "ClubOroPlatino";

        /// <summary>
        /// La lista de miembros que no llegan al mínimo, al vendedor: una vez al mes (el primer lunes); el último mes de cada trimestre (marzo,
        /// junio, septiembre), todos los lunes; en diciembre (cierre del año, cuando se baja), lunes y jueves.
        /// </summary>
        public static bool TocaListaZona(DateTime hoy)
        {
            DayOfWeek dia = hoy.DayOfWeek;
            if (hoy.Month == 12)
            {
                return dia == DayOfWeek.Monday || dia == DayOfWeek.Thursday;
            }
            if (hoy.Month % 3 == 0)
            {
                return dia == DayOfWeek.Monday;
            }
            return dia == DayOfWeek.Monday && hoy.Day <= 7;
        }

        public static string ClaveZona(string vendedor, DateTime hoy) => $"Zona {vendedor?.Trim()} {hoy:yyyy-MM-dd}";
        public static string ClaveImpagado(string cliente, DateTime desde) => $"Impagado {cliente?.Trim()} {desde:yyyy-MM-dd}";
        public static string ClavePropuesta(int id) => "Propuesta " + id.ToString(CultureInfo.InvariantCulture);
        public static string ClaveCercaDeOro(string cliente, DateTime hoy) => $"CercaDeOro {cliente?.Trim()} {hoy.Year}-T{(hoy.Month - 1) / 3 + 1}";

        private static HashSet<string> Hechas(IEnumerable<string> claves) =>
            new HashSet<string>((claves ?? Enumerable.Empty<string>()).Where(c => c != null).Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);

        /// <summary>Al vendedor: sus miembros por debajo del mínimo de su nivel, de lo que más le falta a lo que menos. Una lista por vendedor.</summary>
        public static List<AvisoClubDTO> ListaZona(IEnumerable<MiembroClubDTO> miembros, DateTime hoy, ParametrosClub p, IEnumerable<string> yaHechas)
        {
            if (!TocaListaZona(hoy))
            {
                return new List<AvisoClubDTO>();
            }
            HashSet<string> hechas = Hechas(yaHechas);
            return (miembros ?? Enumerable.Empty<MiembroClubDTO>())
                .Where(m => !m.SinFoto && m.Falta > 0 && !string.IsNullOrWhiteSpace(m.Vendedor))
                .GroupBy(m => m.Vendedor.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => !hechas.Contains(ClaveZona(g.Key, hoy)))
                .Select(g => new AvisoClubDTO
                {
                    Tipo = TIPO_ZONA,
                    Para = g.Key,
                    Titulo = g.Count() == 1 ? "1 clienta del club Oro y Platino no llega al mínimo de su nivel"
                        : $"{g.Count()} clientas del club Oro y Platino no llegan al mínimo de su nivel",
                    Cuerpo = string.Join(Environment.NewLine, g.OrderByDescending(m => m.PorcentajeFalta).ThenBy(m => m.Cliente).Select(LineaZona)
                        .Concat(new[] { PieZona(p) })),
                    Claves = new List<string> { ClaveZona(g.Key, hoy) }
                }).ToList();
        }

        /// <summary>«12345 NOMBRE (Oro): 1.900,00 € de 2.500,00 €; le faltan 600,00 € (24 %).»</summary>
        public static string LineaZona(MiembroClubDTO m) =>
            $"{m.Cliente} {m.Nombre} ({m.Nivel}): {TextosClub.Euros(m.Compras12Meses)} de {TextosClub.Euros(m.Minimo)} en 12 meses; le faltan " +
            $"{TextosClub.Euros(m.Falta)} ({m.PorcentajeFalta.ToString("0.#", CultureInfo.GetCultureInfo("es-ES"))} %)" +
            (m.BajoUmbralSalida ? $". Está por debajo de {TextosClub.Euros(m.UmbralSalida)}: al cierre del año se propondría bajarla." : ".");

        public static string PieZona(ParametrosClub p) =>
            $"Los niveles se revisan al cierre del año: por debajo del {(100m - p.PorcentajeSalida).ToString("0.#", CultureInfo.GetCultureInfo("es-ES"))} % " +
            "del mínimo se propone bajar de nivel. Las compras de aparatos no cuentan.";

        /// <summary>Al vendedor: un miembro con un impagado sin liquidar desde hace los días de aviso o más, antes de la suspensión. Una vez por impagado.</summary>
        public static List<AvisoClubDTO> Impagados(IEnumerable<MiembroClubDTO> miembros, DateTime hoy, ParametrosClub p, IEnumerable<string> yaHechas)
        {
            HashSet<string> hechas = Hechas(yaHechas);
            var avisos = new List<AvisoClubDTO>();
            foreach (MiembroClubDTO m in (miembros ?? Enumerable.Empty<MiembroClubDTO>())
                .Where(m => m.DiasImpagado.HasValue && !string.IsNullOrWhiteSpace(m.Vendedor)))
            {
                DateTime desde = hoy.Date.AddDays(-m.DiasImpagado.Value);
                if (!ReglaNivelClub.AvisarImpagado(desde, hoy, p) || hechas.Contains(ClaveImpagado(m.Cliente, desde)))
                {
                    continue;
                }
                int quedan = Math.Max(0, p.DiasSuspension - m.DiasImpagado.Value);
                avisos.Add(new AvisoClubDTO
                {
                    Tipo = TIPO_IMPAGADO,
                    Para = m.Vendedor.Trim(),
                    Titulo = $"Impagado de una clienta {m.Nivel}: {m.Cliente} {m.Nombre}",
                    Cuerpo = $"La clienta {m.Cliente} {m.Nombre} ({m.Nivel}) tiene un impagado sin liquidar desde el {desde:dd/MM/yyyy} " +
                        $"({m.DiasImpagado.Value} días). Si pasa de {p.DiasSuspension} días{(quedan > 0 ? $" (dentro de {quedan})" : string.Empty)}, " +
                        "sus beneficios del club quedarán suspendidos hasta que pague.",
                    Claves = new List<string> { ClaveImpagado(m.Cliente, desde) }
                });
            }
            return avisos;
        }

        /// <summary>A quien aprueba: las propuestas pendientes que aún no se le han avisado, una lista por grupo.</summary>
        public static List<AvisoClubDTO> Propuestas(IEnumerable<PropuestaClub> pendientes, IEnumerable<string> yaHechas)
        {
            HashSet<string> hechas = Hechas(yaHechas);
            return (pendientes ?? Enumerable.Empty<PropuestaClub>())
                .Where(x => x.Estado == EstadosPropuestaClub.PENDIENTE && !hechas.Contains(ClavePropuesta(x.Id)))
                .GroupBy(x => AprobadoresClub.Normalizar(x.Aprobador) ?? AprobadoresClub.CALLE)
                .Select(g => new AvisoClubDTO
                {
                    Tipo = TIPO_PROPUESTAS,
                    Para = g.Key,
                    Titulo = g.Count() == 1 ? "1 propuesta del club Oro y Platino espera su visto bueno"
                        : $"{g.Count()} propuestas del club Oro y Platino esperan su visto bueno",
                    Cuerpo = string.Join(Environment.NewLine, g.OrderBy(x => x.Id).Select(x => $"{x.Cliente} {x.Nombre}: {TextosClub.Propuesta(x)}")
                        .Concat(new[] { "Ningún nivel cambia sin su visto bueno." })),
                    Claves = g.Select(x => ClavePropuesta(x.Id)).ToList()
                }).ToList();
        }

        /// <summary>A quien aprueba: clientas que han llegado a «cerca de Oro» (una vez por trimestre cada una), una lista por grupo.</summary>
        public static List<AvisoClubDTO> CercaDeOro(IEnumerable<FotoClientaClub> clientas, DateTime hoy, ParametrosClub p, IEnumerable<string> yaHechas)
        {
            HashSet<string> hechas = Hechas(yaHechas);
            return (clientas ?? Enumerable.Empty<FotoClientaClub>())
                .Where(c => ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, c.Compras12Meses, p) && !hechas.Contains(ClaveCercaDeOro(c.Cliente, hoy)))
                .GroupBy(c => AprobadoresClub.Normalizar(c.Aprobador) ?? AprobadoresClub.CALLE)
                .Select(g => new AvisoClubDTO
                {
                    Tipo = TIPO_CERCA_DE_ORO,
                    Para = g.Key,
                    Titulo = g.Count() == 1 ? "1 clienta está cerca de Oro" : $"{g.Count()} clientas están cerca de Oro",
                    Cuerpo = string.Join(Environment.NewLine, g.OrderByDescending(c => c.Compras12Meses).Select(c =>
                        $"{c.Cliente} {c.Nombre} ({c.Vendedor}): {TextosClub.Euros(c.Compras12Meses)} en 12 meses; le faltan " +
                        $"{TextosClub.Euros(ReglaNivelClub.Falta(c.Compras12Meses, p.MinimoOro))} para Oro.")),
                    Claves = g.Select(c => ClaveCercaDeOro(c.Cliente, hoy)).ToList()
                }).ToList();
        }
    }

    /// <summary>NestoAPI#918 corte 4: calcula (GET, sin escribir) y manda (job) los avisos del club.</summary>
    public class ServicioAvisosClub
    {
        public const string USUARIO_JOB = "Club Oro y Platino (avisos)";
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly ServicioClub club;
        private readonly Func<IRepositorioClub> repositorio;
        private readonly Func<string, string, List<string>> usuariosVendedor;
        private readonly IServicioNotificacionesPush push;
        private readonly Func<DateTime> ahora;

        public ServicioAvisosClub(ServicioClub club, Func<IRepositorioClub> repositorio, Func<string, string, List<string>> usuariosVendedor,
            IServicioNotificacionesPush push, Func<DateTime> ahora = null)
        {
            this.club = club;
            this.repositorio = repositorio;
            this.usuariosVendedor = usuariosVendedor ?? ((e, v) => new List<string>());
            this.push = push;
            this.ahora = ahora ?? ServicioClub.AhoraMadrid;
        }

        public ResultadoAvisosClubDTO Calcular(string empresa)
        {
            DateTime hoy = ahora().Date;
            List<MiembroClubDTO> miembros = club.MiembrosConCifras(empresa, out ParametrosClub p, out DateTime? _);
            var resultado = new ResultadoAvisosClubDTO
            {
                Fecha = hoy,
                Activo = p.Activo,
                Vigente = ReglaVigenciaClub.Vigente(p, hoy)
            };
            if (!p.Activo)
            {
                resultado.Mensaje = ReglaVigenciaClub.MOTIVO_APAGADO;
                return resultado;
            }
            IRepositorioClub repo = repositorio();
            if (!repo.ExistenTablas())
            {
                resultado.Mensaje = ServicioClub.MENSAJE_SIN_TABLAS;
                return resultado;
            }
            List<string> hechas = repo.LeerRastros(ReglaAvisosClub.TABLA_RASTRO, hoy.AddDays(-400)) ?? new List<string>();
            if (resultado.Vigente)
            {
                resultado.Avisos.AddRange(ReglaAvisosClub.ListaZona(miembros, hoy, p, hechas));
                resultado.Avisos.AddRange(ReglaAvisosClub.Impagados(miembros, hoy, p, hechas));
                foreach (AvisoClubDTO a in resultado.Avisos)
                {
                    a.Usuarios = (usuariosVendedor(empresa, a.Para) ?? new List<string>()).ToList();
                }
            }
            var deAprobadores = new List<AvisoClubDTO>();
            deAprobadores.AddRange(ReglaAvisosClub.Propuestas(repo.LeerPropuestas(empresa, EstadosPropuestaClub.PENDIENTE, null), hechas));
            deAprobadores.AddRange(ReglaAvisosClub.CercaDeOro(club.CercaDeOro(empresa), hoy, p, hechas));
            foreach (AvisoClubDTO a in deAprobadores)
            {
                a.Usuarios = p.Aprobadores(a.Para).Select(u => DOMINIO + u).ToList();
            }
            resultado.Avisos.AddRange(deAprobadores);
            resultado.Mensaje = resultado.Vigente ? null : ReglaVigenciaClub.MotivoNoVigente(p, hoy) + " Solo se avisa a quien aprueba.";
            return resultado;
        }

        /// <summary>El job: manda cada aviso y apunta sus claves. Un aviso sin destinatarios no se apunta (se intentará otro día) y va a ELMAH.</summary>
        public ResultadoAvisosClubDTO Enviar(string empresa, Action<Exception> registrar)
        {
            ResultadoAvisosClubDTO resultado = Calcular(empresa);
            if (!resultado.Activo || resultado.Avisos.Count == 0)
            {
                return resultado;
            }
            IRepositorioClub repo = repositorio();
            foreach (AvisoClubDTO aviso in resultado.Avisos)
            {
                bool esVendedor = aviso.Tipo == ReglaAvisosClub.TIPO_ZONA || aviso.Tipo == ReglaAvisosClub.TIPO_IMPAGADO;
                if (!aviso.Usuarios.Any() && !esVendedor)
                {
                    registrar?.Invoke(new Exception($"{ServicioClub.PREFIJO} No hay a quién mandar «{aviso.Titulo}» (grupo {aviso.Para}): " +
                        ReglaPermisosClub.MensajeSinAprobador(aviso.Para, new ParametrosClub())));
                    continue;
                }
                var notificacion = new NotificacionPushDTO
                {
                    Titulo = aviso.Titulo,
                    Cuerpo = aviso.Cuerpo,
                    Tipo = aviso.Tipo,
                    Datos = new Dictionary<string, string> { ["tipo"] = aviso.Tipo, ["vista"] = ReglaAvisosClub.VISTA }
                };
                bool mandado = false;
                foreach (string usuario in aviso.Usuarios)
                {
                    try
                    {
                        push.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).GetAwaiter().GetResult();
                        mandado = true;
                    }
                    catch (Exception ex)
                    {
                        registrar?.Invoke(new Exception($"{ServicioClub.PREFIJO} No se ha podido dejar en la campana de {usuario} «{aviso.Titulo}»: {ex.Message}", ex));
                    }
                }
                if (esVendedor)
                {
                    try
                    {
                        mandado |= push.EnviarAVendedor(empresa, aviso.Para, notificacion).GetAwaiter().GetResult() > 0;
                    }
                    catch (Exception ex)
                    {
                        registrar?.Invoke(new Exception($"{ServicioClub.PREFIJO} No se ha podido mandar a NestoApp del vendedor {aviso.Para}: {ex.Message}", ex));
                    }
                }
                if (!mandado)
                {
                    registrar?.Invoke(new Exception($"{ServicioClub.PREFIJO} «{aviso.Titulo}» no ha llegado a nadie ({aviso.Para}); se intentará otro día."));
                    continue;
                }
                foreach (string clave in aviso.Claves)
                {
                    try
                    {
                        repo.Apuntar(ReglaAvisosClub.TABLA_RASTRO, clave, $"{aviso.Tipo} a {aviso.Para}: {aviso.Titulo}", USUARIO_JOB);
                    }
                    catch (Exception ex)
                    {
                        registrar?.Invoke(new Exception($"{ServicioClub.PREFIJO} No se ha podido apuntar el aviso {clave}: {ex.Message}", ex));
                    }
                }
            }
            resultado.Enviado = true;
            return resultado;
        }
    }

    /// <summary>NestoAPI#918 corte 4: job <c>club-avisos</c>, laborables a las 9:10 (no en festivos de Algete). APAGADO con el club.</summary>
    public static class AvisosClubJobsService
    {
        public const string ID_JOB = "club-avisos";
        public const string CRON = "10 9 * * 1-5";

        public static ServicioAvisosClub DeProduccion(NVEntities db) =>
            new ServicioAvisosClub(new ServicioClub(), () => RepositorioClubSql.DesdeConfiguracion(),
                (empresa, vendedor) => new LectorComercialesPedido(db).LeerDeVendedor(empresa, vendedor, null).UsuariosBuzon(),
                new ServicioNotificacionesPush());

        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 600)]
        public static void Avisar()
        {
            const string usuario = ServicioAvisosClub.USUARIO_JOB;
            try
            {
                if (JobsFestivos.SaltarSiFestivo($"{ServicioClub.PREFIJO} Hoy es festivo en Algete: no se mandan los avisos del club.",
                    usuario, JobsFestivos.EsFestivoAlgete, () => DateTime.Now))
                {
                    return;
                }
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    _ = DeProduccion(db).Enviar(Constantes.Empresas.EMPRESA_POR_DEFECTO, ex => ElmahHelper.Log(ex, usuario));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} Error en los avisos del club: {ex.Message}", ex), usuario);
            }
        }
    }
}
