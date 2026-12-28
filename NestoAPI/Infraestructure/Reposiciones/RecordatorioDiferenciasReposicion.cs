using Hangfire;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Models.PreparacionAlmacen;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Reposiciones
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#634, lo último que quedaba (01/12/26): «Si pasan N días sin resolver, recordatorio (configurable)».
    //
    // Cada mañana laborable (job reposiciones-diferencias-sin-resolver, L-V 8:50, no en festivos de Algete) las diferencias
    // PENDIENTES que llevan N días laborables enteros sin resolver se recuerdan a los mismos que el aviso de la recepción
    // (AvisadorReposiciones: el grupo Almacén, quien preparó la reposición y, si el origen es una tienda, su gente), por los
    // mismos buzones (campana de Nesto y Ariadna) y con la misma vista (la lista de diferencias). UN aviso por persona con todas
    // las suyas, no uno por diferencia. Como el recordatorio de autorizaciones (Nesto#657): cada diferencia, una vez por día
    // mientras siga pendiente (rastro en Modificaciones). Las que están «En discusión» (NestoAPI#906) no entran: tienen su plazo,
    // su recordatorio y su decisión automática.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Una diferencia que toca recordar hoy (lo que decide la regla).</summary>
    public class DiferenciaARecordar
    {
        public DiferenciaReposicionDTO Fila { get; set; }
        public int DiasLaborables { get; set; }
    }

    /// <summary>NestoAPI#634: LA REGLA del recordatorio de diferencias de reposición sin resolver. Pura.</summary>
    public static class ReglaRecordatorioDiferenciasReposicion
    {
        /// <summary>Días laborables enteros sin resolver por defecto (la issue dice «N días, configurable» y no da el número).</summary>
        public const int DIAS_POR_DEFECTO = 2;
        /// <summary>ParametrosUsuario, usuario «(defecto)», empresa 1: los días (1 a 30). Sin fila o mal escrito, <see cref="DIAS_POR_DEFECTO"/>.</summary>
        public const string CLAVE_DIAS = "Reposiciones.DiferenciasRecordatorioDias";
        public const int DIAS_MAXIMO = 30;
        /// <summary>Modificaciones.Tabla del rastro de cada diferencia recordada; Anterior = <see cref="Clave"/>.</summary>
        public const string TABLA_RASTRO = "DiferenciaReposicionRecordada";
        public const string TIPO_NOTIFICACION = "RecordatorioDiferenciasReposicion";
        private const string DOMINIO = "NUEVAVISION\\";

        /// <summary>«Diferencia 12 2026-12-01».</summary>
        public static string Clave(int id, DateTime dia)
            => "Diferencia " + id.ToString(CultureInfo.InvariantCulture) + " " + dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>El valor del parámetro, o el de por defecto si no vale.</summary>
        public static int Dias(string valor)
            => int.TryParse(valor?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dias) && dias >= 1 && dias <= DIAS_MAXIMO
                ? dias : DIAS_POR_DEFECTO;

        /// <summary>
        /// Días laborables ENTEROS entre la recepción y hoy, sin contar ninguno de los dos (sin sábados, domingos ni festivos de Algete;
        /// <see cref="JobsFestivos.EsLaborable"/>). Recibida el lunes: el miércoles, 1; el jueves, 2.
        /// </summary>
        public static int DiasLaborablesSinResolver(DateTime recepcion, DateTime hoy, Func<DateTime, bool> esFestivo)
        {
            int dias = 0;
            DateTime dia = recepcion.Date.AddDays(1);
            for (int i = 0; dia < hoy.Date && i < 3660; i++, dia = dia.AddDays(1))
            {
                if (JobsFestivos.EsLaborable(dia, esFestivo))
                {
                    dias++;
                }
            }
            return dias;
        }

        /// <summary>Pendiente y no en discusión abierta. Las que cuentan para el recordatorio (antes de mirar los días).</summary>
        public static bool Cuenta(DiferenciaReposicionDTO fila)
            => fila != null && fila.Estado == EstadosDiferenciaReposicion.PENDIENTE && !EnDiscusion(fila);

        public static bool EnDiscusion(DiferenciaReposicionDTO fila)
            => fila != null && fila.Estado == EstadosDiferenciaReposicion.PENDIENTE
                && string.Equals(fila.EstadoDiscusion, EstadosDiscusionDiferencia.ABIERTA, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Las pendientes (sin discusión abierta) con <paramref name="dias"/> o más días laborables enteros sin resolver que no se han
        /// recordado ya hoy, de la más antigua a la más nueva.
        /// </summary>
        public static List<DiferenciaARecordar> ARecordar(IEnumerable<DiferenciaReposicionDTO> filas, DateTime hoy, int dias,
            Func<DateTime, bool> esFestivo, IEnumerable<string> yaRecordadas)
        {
            HashSet<string> hechas = Hechas(yaRecordadas);
            return Vencidas(filas, hoy, dias, esFestivo)
                .Where(d => !hechas.Contains(Clave(d.Fila.Id, hoy.Date)))
                .ToList();
        }

        /// <summary>Las que entrarían hoy aunque ya se hayan recordado.</summary>
        public static List<DiferenciaARecordar> Vencidas(IEnumerable<DiferenciaReposicionDTO> filas, DateTime hoy, int dias, Func<DateTime, bool> esFestivo)
        {
            return (filas ?? Enumerable.Empty<DiferenciaReposicionDTO>())
                .Where(Cuenta)
                .GroupBy(f => f.Id)
                .Select(g => g.First())
                .Select(f => new DiferenciaARecordar { Fila = f, DiasLaborables = DiasLaborablesSinResolver(f.FechaRecepcion, hoy, esFestivo) })
                .Where(d => d.DiasLaborables >= Math.Max(1, dias))
                .OrderBy(d => d.Fila.FechaRecepcion).ThenBy(d => d.Fila.Id)
                .ToList();
        }

        internal static HashSet<string> Hechas(IEnumerable<string> yaRecordadas)
            => new HashSet<string>((yaRecordadas ?? Enumerable.Empty<string>()).Where(c => c != null).Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A quién se recuerda una diferencia: los mismos que el aviso de la recepción (<see cref="PreparacionAlmacen.AvisadorReposiciones"/>):
        /// quien la preparó, el grupo Almacén y, si el origen es una tienda, su gente. Con dominio, sin repetir y sin los «(…)».
        /// </summary>
        public static List<string> Destinatarios(DiferenciaReposicionDTO fila, IEnumerable<string> usuariosAlmacen, IEnumerable<string> usuariosTienda)
        {
            var candidatos = new List<string>();
            if (!string.IsNullOrWhiteSpace(fila?.Preparador))
            {
                candidatos.Add(fila.Preparador);
            }
            candidatos.AddRange(usuariosAlmacen ?? Enumerable.Empty<string>());
            if (EsTienda(fila?.Origen))
            {
                candidatos.AddRange(usuariosTienda ?? Enumerable.Empty<string>());
            }
            return candidatos
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u) && !u.StartsWith("(", StringComparison.Ordinal))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>El origen es un almacén conocido distinto de Algete (allí comprueba Almacén, que ya va siempre).</summary>
        public static bool EsTienda(string origen)
        {
            string o = origen?.Trim().ToUpperInvariant();
            return !string.IsNullOrEmpty(o) && o != Constantes.Almacenes.ALGETE;
        }

        /// <summary>UN aviso por persona con todas las diferencias que le tocan, en el orden de la lista.</summary>
        public static List<AvisoRecordatorioDiferenciasDTO> Avisos(IEnumerable<DiferenciaARecordar> diferencias, IEnumerable<string> usuariosAlmacen,
            Func<string, IEnumerable<string>> usuariosTienda, int dias, out Dictionary<int, List<string>> destinatariosPorDiferencia)
        {
            List<string> almacen = (usuariosAlmacen ?? Enumerable.Empty<string>()).ToList();
            var porUsuario = new Dictionary<string, List<DiferenciaARecordar>>(StringComparer.OrdinalIgnoreCase);
            var orden = new List<string>();
            destinatariosPorDiferencia = new Dictionary<int, List<string>>();
            foreach (DiferenciaARecordar d in diferencias ?? Enumerable.Empty<DiferenciaARecordar>())
            {
                IEnumerable<string> tienda = EsTienda(d.Fila.Origen) ? usuariosTienda?.Invoke(d.Fila.Origen.Trim().ToUpperInvariant()) : null;
                List<string> quienes = Destinatarios(d.Fila, almacen, tienda);
                destinatariosPorDiferencia[d.Fila.Id] = quienes;
                foreach (string usuario in quienes)
                {
                    if (!porUsuario.TryGetValue(usuario, out List<DiferenciaARecordar> suyas))
                    {
                        suyas = new List<DiferenciaARecordar>();
                        porUsuario[usuario] = suyas;
                        orden.Add(usuario);
                    }
                    suyas.Add(d);
                }
            }
            return orden.Select(u => new AvisoRecordatorioDiferenciasDTO
            {
                Usuario = u,
                Titulo = Titulo(porUsuario[u].Count, dias),
                Cuerpo = Cuerpo(porUsuario[u]),
                Diferencias = porUsuario[u].Select(d => d.Fila.Id).ToList()
            }).ToList();
        }

        /// <summary>«Tiene 3 diferencias de reposición sin resolver desde hace 2 días laborables o más».</summary>
        public static string Titulo(int cuantas, int dias)
        {
            string diasTexto = dias == 1 ? "1 día laborable" : $"{dias} días laborables";
            return cuantas == 1
                ? $"Tiene 1 diferencia de reposición sin resolver desde hace {diasTexto} o más"
                : $"Tiene {cuantas} diferencias de reposición sin resolver desde hace {diasTexto} o más";
        }

        public const string PIE = "Compruébelas en el almacén de origen y resuélvalas en la lista «Diferencias de reposición» de Nesto o de Ariadna.";

        public static string Cuerpo(IEnumerable<DiferenciaARecordar> diferencias)
            => string.Join(Environment.NewLine, (diferencias ?? Enumerable.Empty<DiferenciaARecordar>()).Select(Linea).Concat(new[] { PIE }));

        /// <summary>
        /// «Reposición 80915 de Algete a Alcobendas, CONTORNO DE OJOS 38631: se recibieron 0 de 1 el 08/10/26 (falta 1 ud.).
        /// Lleva 5 días laborables sin resolver; se comprueba en Algete.»
        /// </summary>
        public static string Linea(DiferenciaARecordar d)
        {
            DiferenciaReposicionDTO f = d.Fila;
            string descripcion = string.IsNullOrWhiteSpace(f.Descripcion) ? null : f.Descripcion.Trim();
            string producto = descripcion == null ? f.Producto?.Trim() : $"{descripcion} {f.Producto?.Trim()}";
            string origen = string.IsNullOrWhiteSpace(f.Origen) ? null : ServicioDiferenciasReposicion.NombreAlmacen(f.Origen);
            string ruta = origen == null ? $"a {ServicioDiferenciasReposicion.NombreAlmacen(f.Destino)}"
                : $"de {origen} a {ServicioDiferenciasReposicion.NombreAlmacen(f.Destino)}";
            int unidades = Math.Abs(f.Diferencia);
            string tipo = f.Diferencia < 0 ? "falta" : "sobra";
            string dias = d.DiasLaborables == 1 ? "1 día laborable" : $"{d.DiasLaborables} días laborables";
            string donde = origen == null ? "no se sabe de qué almacén salió" : $"se comprueba en {origen}";
            return $"Reposición {f.Traspaso} {ruta}, {producto}: se recibieron {f.Leido} de {f.Enviado} el " +
                $"{f.FechaRecepcion.ToString("dd/MM/yy", CultureInfo.InvariantCulture)} ({tipo} {unidades} ud.). Lleva {dias} sin resolver; {donde}.";
        }
    }

    /// <summary>El rastro de los recordatorios en Modificaciones (mismo SQL que el de autorizaciones de pedidos, Nesto#657).</summary>
    public interface IRastrosRecordatorioDiferencias
    {
        Task<List<string>> Desde(DateTime desde);
        Task Apuntar(string clave, string detalle, string usuario);
    }

    public class RastrosRecordatorioDiferenciasSql : IRastrosRecordatorioDiferencias
    {
        private readonly NVEntities db;

        public RastrosRecordatorioDiferenciasSql(NVEntities db)
        {
            this.db = db;
        }

        public async Task<List<string>> Desde(DateTime desde)
        {
            return await db.Database.SqlQuery<string>(RepositorioAutorizacionesPedido.SQL_RASTROS_DESDE,
                new SqlParameter("@tabla", SqlDbType.NVarChar, 50) { Value = ReglaRecordatorioDiferenciasReposicion.TABLA_RASTRO },
                new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde })
                .ToListAsync().ConfigureAwait(false);
        }

        public async Task Apuntar(string clave, string detalle, string usuario)
        {
            _ = await db.Database.ExecuteSqlCommandAsync(RepositorioAutorizacionesPedido.SQL_RASTRO,
                new SqlParameter("@tabla", SqlDbType.NVarChar, 50) { Value = ReglaRecordatorioDiferenciasReposicion.TABLA_RASTRO },
                new SqlParameter("@anterior", SqlDbType.NVarChar, -1) { Value = (object)clave ?? DBNull.Value },
                new SqlParameter("@nuevo", SqlDbType.NVarChar, -1) { Value = (object)detalle ?? DBNull.Value },
                new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = (object)UsuarioAuditoriaHelper.ParaAuditoria(usuario) ?? DBNull.Value })
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// NestoAPI#634: calcula (GET, sin escribir nada) y manda (job) el recordatorio de las diferencias de reposición sin resolver.
    /// </summary>
    public class ServicioRecordatorioDiferenciasReposicion
    {
        internal const string USUARIO_SISTEMA = "Sistema (diferencias de reposición)";

        private readonly IRepositorioDiferenciasReposicion repositorio;
        private readonly Func<string, IReadOnlyCollection<DiferenciaReposicionDTO>, Task> completarDiscusion;
        private readonly Func<List<string>> usuariosAlmacen;
        private readonly Func<string, string, Task<List<string>>> usuariosTienda;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly IRastrosRecordatorioDiferencias rastros;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Func<int> dias;
        private readonly ServicioDiferenciasReposicion permisos;

        internal ServicioRecordatorioDiferenciasReposicion(IRepositorioDiferenciasReposicion repositorio,
            Func<string, IReadOnlyCollection<DiferenciaReposicionDTO>, Task> completarDiscusion, Func<List<string>> usuariosAlmacen,
            Func<string, string, Task<List<string>>> usuariosTienda, IServicioNotificacionesPush notificaciones, IRastrosRecordatorioDiferencias rastros,
            Func<DateTime, bool> esFestivo, Func<int> dias, ServicioDiferenciasReposicion permisos)
        {
            this.repositorio = repositorio;
            this.completarDiscusion = completarDiscusion;
            this.usuariosAlmacen = usuariosAlmacen ?? (() => new List<string>());
            this.usuariosTienda = usuariosTienda;
            this.notificaciones = notificaciones;
            this.rastros = rastros;
            this.esFestivo = esFestivo;
            this.dias = dias ?? (() => ReglaRecordatorioDiferenciasReposicion.DIAS_POR_DEFECTO);
            this.permisos = permisos;
        }

        /// <summary>Todo sobre el mismo contexto (que cierra quien lo crea).</summary>
        public static ServicioRecordatorioDiferenciasReposicion DeProduccion(NVEntities db)
        {
            var repositorio = new RepositorioDiferenciasReposicionSql(db);
            ServicioDiscusionesDiferencias discusiones = ServicioDiscusionesDiferencias.Crear(db);
            return new ServicioRecordatorioDiferenciasReposicion(repositorio,
                (empresa, filas) => discusiones.Completar(empresa, filas),
                () => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ALMACEN),
                (empresa, almacen) => AvisadorReposicionAutomatica.UsuariosDelAlmacen(db, empresa, almacen),
                new ServicioNotificacionesPush(),
                new RastrosRecordatorioDiferenciasSql(db),
                JobsFestivos.EsFestivoAlgete,
                LeerDias,
                new ServicioDiferenciasReposicion(repositorio));
        }

        private static int LeerDias()
        {
            try
            {
                return ReglaRecordatorioDiferenciasReposicion.Dias(Controllers.ParametrosUsuarioController.LeerParametroSinDefecto(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", ReglaRecordatorioDiferenciasReposicion.CLAVE_DIAS));
            }
            catch
            {
                return ReglaRecordatorioDiferenciasReposicion.DIAS_POR_DEFECTO;
            }
        }

        /// <summary>
        /// GET: lo que mandaría hoy, con los permisos de la lista de diferencias (Almacén y Dirección, todas o las de un almacén; los
        /// demás, solo las de su almacén; otro, <see cref="UnauthorizedAccessException"/>). No manda ni apunta nada.
        /// </summary>
        public Task<RecordatorioDiferenciasReposicionDTO> Consultar(string empresa, string almacen, IPrincipal usuario, DateTime ahora)
        {
            string origen = permisos.AlmacenQuePuedeVer(usuario, empresa, almacen);
            return Calcular(empresa, origen, ahora);
        }

        internal async Task<RecordatorioDiferenciasReposicionDTO> Calcular(string empresa, string origen, DateTime ahora)
        {
            int n = dias();
            var resultado = new RecordatorioDiferenciasReposicionDTO
            {
                Fecha = ahora.Date,
                DiasLaborables = n,
                EsLaborable = JobsFestivos.EsLaborable(ahora.Date, esFestivo)
            };
            List<DiferenciaReposicionDTO> pendientes = await repositorio.Listar(empresa, EstadosDiferenciaReposicion.PENDIENTE, origen).ConfigureAwait(false)
                ?? new List<DiferenciaReposicionDTO>();
            if (pendientes.Count == 0)
            {
                return resultado;
            }
            if (completarDiscusion != null)
            {
                await completarDiscusion(empresa, pendientes).ConfigureAwait(false);
            }
            resultado.EnDiscusion = pendientes.Count(ReglaRecordatorioDiferenciasReposicion.EnDiscusion);

            List<string> yaRecordadas = rastros == null ? new List<string>() : (await rastros.Desde(ahora.Date).ConfigureAwait(false) ?? new List<string>());
            List<DiferenciaARecordar> vencidas = ReglaRecordatorioDiferenciasReposicion.Vencidas(pendientes, ahora, n, esFestivo);
            List<DiferenciaARecordar> aRecordar = ReglaRecordatorioDiferenciasReposicion.ARecordar(pendientes, ahora, n, esFestivo, yaRecordadas);
            resultado.YaRecordadasHoy = vencidas.Count - aRecordar.Count;
            if (aRecordar.Count == 0)
            {
                return resultado;
            }

            // La gente de cada tienda de origen, una lectura por tienda
            var tiendas = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string tienda in aRecordar.Select(d => d.Fila.Origen).Where(ReglaRecordatorioDiferenciasReposicion.EsTienda)
                .Select(o => o.Trim().ToUpperInvariant()).Distinct())
            {
                tiendas[tienda] = usuariosTienda == null ? new List<string>()
                    : (await usuariosTienda(empresa?.Trim(), tienda).ConfigureAwait(false) ?? new List<string>());
            }
            resultado.Avisos = ReglaRecordatorioDiferenciasReposicion.Avisos(aRecordar, usuariosAlmacen() ?? new List<string>(),
                t => tiendas.TryGetValue(t, out List<string> gente) ? gente : null, n, out Dictionary<int, List<string>> destinatarios);
            resultado.Diferencias = aRecordar.Select(d => new DiferenciaARecordarDTO
            {
                Id = d.Fila.Id,
                Traspaso = d.Fila.Traspaso,
                Origen = d.Fila.Origen,
                Destino = d.Fila.Destino,
                Producto = d.Fila.Producto,
                Descripcion = d.Fila.Descripcion,
                Enviado = d.Fila.Enviado,
                Leido = d.Fila.Leido,
                Diferencia = d.Fila.Diferencia,
                FechaRecepcion = d.Fila.FechaRecepcion,
                Preparador = d.Fila.Preparador,
                DiasLaborablesSinResolver = d.DiasLaborables,
                Linea = ReglaRecordatorioDiferenciasReposicion.Linea(d),
                Destinatarios = destinatarios.TryGetValue(d.Fila.Id, out List<string> quienes) ? quienes : new List<string>()
            }).ToList();
            return resultado;
        }

        /// <summary>
        /// El job: todas las de la empresa. Cada aviso a la campana de Nesto y al buzón de Ariadna (sin dominio), con la vista de la
        /// lista de diferencias; después, el rastro de cada diferencia para no repetirla hoy. Lo que falle va a <paramref name="registrar"/>
        /// y sigue. No mira si hoy es festivo (eso lo hace el job).
        /// </summary>
        public async Task<RecordatorioDiferenciasReposicionDTO> Enviar(string empresa, DateTime ahora, Action<Exception> registrar)
        {
            RecordatorioDiferenciasReposicionDTO resultado = await Calcular(empresa, null, ahora).ConfigureAwait(false);
            if (resultado.Diferencias.Count == 0)
            {
                return resultado;
            }
            foreach (DiferenciaARecordarDTO sinNadie in resultado.Diferencias.Where(d => d.Destinatarios.Count == 0))
            {
                registrar?.Invoke(new Exception($"[Diferencias de reposición #634] La diferencia {sinNadie.Id} (reposición {sinNadie.Traspaso}, " +
                    $"{sinNadie.Producto}) lleva {sinNadie.DiasLaborablesSinResolver} días laborables sin resolver y no hay a quién recordárselo."));
            }
            foreach (AvisoRecordatorioDiferenciasDTO aviso in resultado.Avisos)
            {
                try
                {
                    var notificacion = new NotificacionPushDTO
                    {
                        Titulo = aviso.Titulo,
                        Cuerpo = aviso.Cuerpo,
                        Tipo = ReglaRecordatorioDiferenciasReposicion.TIPO_NOTIFICACION,
                        Datos = new Dictionary<string, string>
                        {
                            ["tipo"] = ReglaRecordatorioDiferenciasReposicion.TIPO_NOTIFICACION,
                            ["vista"] = PreparacionAlmacen.AvisadorReposiciones.VISTA_DIFERENCIAS
                        },
                        // Novedad 1797: si alguna la preparó él, lo recibe aunque no quiera los del grupo
                        PorSuNombre = resultado.Diferencias.Select(d => d.Preparador).ToList()
                    };
                    await notificaciones.GuardarEnBuzonDeUsuario(aviso.Usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                    await notificaciones.GuardarEnBuzonDeUsuario(aviso.Usuario.Substring(aviso.Usuario.LastIndexOf('\\') + 1),
                        Constantes.Aplicaciones.ARIADNA, notificacion).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    registrar?.Invoke(new Exception($"[Diferencias de reposición #634] No se ha podido recordar a {aviso.Usuario} sus diferencias sin resolver: {ex.Message}", ex));
                }
            }
            foreach (DiferenciaARecordarDTO d in resultado.Diferencias)
            {
                try
                {
                    await rastros.Apuntar(ReglaRecordatorioDiferenciasReposicion.Clave(d.Id, ahora.Date),
                        JsonConvert.SerializeObject(new { Diferencia = d.Id, d.Traspaso, d.Producto, d.DiasLaborablesSinResolver, Avisados = d.Destinatarios }),
                        USUARIO_SISTEMA).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    registrar?.Invoke(new Exception($"[Diferencias de reposición #634] No se ha podido apuntar el recordatorio de la diferencia {d.Id}: {ex.Message}", ex));
                }
            }
            resultado.Enviado = true;
            return resultado;
        }
    }

    /// <summary>
    /// NestoAPI#634: job <c>reposiciones-diferencias-sin-resolver</c>, de lunes a viernes a las 8:50 (hora local, Madrid; en los festivos
    /// de Algete no hace nada, <see cref="JobsFestivos"/>). Nunca rompe: lo que falle va a ELMAH y no se reintenta.
    /// </summary>
    public static class RecordatorioDiferenciasReposicionJobsService
    {
        public const string ID_JOB = "reposiciones-diferencias-sin-resolver";
        public const string CRON = "50 8 * * 1-5";

        [AutomaticRetry(Attempts = 0)]
        [DisableConcurrentExecution(timeoutInSeconds: 600)]
        public static async Task Avisar()
        {
            const string usuario = ServicioRecordatorioDiferenciasReposicion.USUARIO_SISTEMA;
            try
            {
                if (JobsFestivos.SaltarSiFestivo("[Diferencias de reposición #634] Hoy es festivo en Algete: no se recuerdan las diferencias sin resolver.",
                    usuario, JobsFestivos.EsFestivoAlgete, () => DateTime.Now))
                {
                    return;
                }
                using (var db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    _ = await ServicioRecordatorioDiferenciasReposicion.DeProduccion(db)
                        .Enviar(Constantes.Empresas.EMPRESA_POR_DEFECTO, DateTime.Now, ex => ElmahHelper.Log(ex, usuario))
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Diferencias de reposición #634] Error en el recordatorio de las diferencias sin resolver: {ex.Message}", ex), usuario);
            }
        }
    }
}
