using Elmah;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.Entity;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Hosting;

namespace NestoAPI.Infraestructure.Notificaciones
{
    public class ServicioNotificacionesPush : IServicioNotificacionesPush
    {
        /// <summary>NotificacionesBuzon.Titulo es nvarchar(200).</summary>
        internal const int LONGITUD_TITULO_BUZON = 200;

        // ELMAH 16/10/26: «Enrique ha comentado en «<título largo de la sugerencia>»» pasaba de 200 y el aviso se perdía
        // (DbEntityValidationException al guardar el buzón). El comentario sí se guardaba.
        internal static string RecortarTitulo(string titulo)
            => titulo == null || titulo.Length <= LONGITUD_TITULO_BUZON ? titulo : titulo.Substring(0, LONGITUD_TITULO_BUZON - 1) + "…";

        private static readonly object _lockInit = new object();
        private static bool _firebaseInitialized = false;
        private static readonly Dictionary<string, FirebaseApp> _firebaseApps = new Dictionary<string, FirebaseApp>();

        public static bool EstaInicializado => _firebaseInitialized;

        private static readonly Dictionary<string, string> _credencialesPorAplicacion = new Dictionary<string, string>
        {
            { Constantes.Aplicaciones.NESTO_APP, "firebase-adminsdk-nestoapp.json" },
            { Constantes.Aplicaciones.NESTO_TIENDAS, "firebase-adminsdk-nestotiendas.json" },
            // NestoAPI#575: Ariadna está en el proyecto Firebase de NestoTiendas (misma credencial, otra app Android)
            { Constantes.Aplicaciones.ARIADNA, "firebase-adminsdk-nestotiendas.json" }
        };

        private readonly Func<NVEntities> _crearContexto;

        public ServicioNotificacionesPush() : this(() => new NVEntities())
        {
        }

        /// <summary>NestoAPI#536: el aviso en tiempo real a Nesto (SignalR). Sustituible en tests.</summary>
        internal IAvisosTiempoReal AvisosTiempoReal { get; set; } = new AvisosTiempoReal();

        /// <summary>
        /// NestoAPI#575: manda una push SOLO de datos (tokens, datos, aplicación) y devuelve cuántas salieron. Sustituible
        /// en tests (Firebase no se inicializa en ellos).
        /// </summary>
        internal Func<IReadOnlyList<string>, Dictionary<string, string>, string, Task<int>> EnviadorDatos { get; set; }

        // Internal para tests (InternalsVisibleTo("NestoAPI.Tests")): permite inyectar un contexto
        // falso y comprobar que el buzón se guarda y se lee bien sin tocar la base de datos.
        internal ServicioNotificacionesPush(Func<NVEntities> crearContexto)
        {
            _crearContexto = crearContexto;
            EnviadorDatos = EnviarDatosConFirebase;
            InicializarFirebase();
        }

        private static void InicializarFirebase()
        {
            if (_firebaseInitialized)
            {
                return;
            }

            lock (_lockInit)
            {
                if (_firebaseInitialized)
                {
                    return;
                }

                bool alMenosUnoInicializado = false;

                foreach (var kvp in _credencialesPorAplicacion)
                {
                    try
                    {
                        string credentialPath = BuscarCredenciales(kvp.Value);
                        if (credentialPath != null)
                        {
                            var app = FirebaseApp.Create(new AppOptions
                            {
                                Credential = GoogleCredential.FromFile(credentialPath)
                            }, kvp.Key);
                            _firebaseApps[kvp.Key] = app;
                            alMenosUnoInicializado = true;
                        }
                        else
                        {
                            LogearEnElmah(new FileNotFoundException(
                                $"No se encontró credenciales Firebase para {kvp.Key}: {kvp.Value}"));
                        }
                    }
                    catch (Exception ex)
                    {
                        LogearEnElmah(new Exception(
                            $"Error inicializando Firebase para {kvp.Key}: {ex.Message}", ex));
                    }
                }

                _firebaseInitialized = alMenosUnoInicializado;
            }
        }

        private static string BuscarCredenciales(string nombreFichero)
        {
            string baseDir = HostingEnvironment.MapPath("~/Secrets");
            if (baseDir != null)
            {
                string ruta = Path.Combine(baseDir, nombreFichero);
                if (File.Exists(ruta))
                {
                    return ruta;
                }
            }

            return null;
        }

        private static FirebaseMessaging ObtenerMessaging(string aplicacion)
        {
            if (_firebaseApps.TryGetValue(aplicacion, out FirebaseApp app))
            {
                return FirebaseMessaging.GetMessaging(app);
            }

            // Fallback: intentar con la primera app disponible
            if (_firebaseApps.Count > 0)
            {
                return FirebaseMessaging.GetMessaging(_firebaseApps.Values.First());
            }

            return null;
        }

        public async Task<DispositivoNotificacion> RegistrarDispositivo(RegistrarDispositivoDTO registro, string usuario)
        {
            if (string.IsNullOrWhiteSpace(registro?.Token))
            {
                throw new ArgumentException("El token del dispositivo es obligatorio");
            }
            if (string.IsNullOrWhiteSpace(registro.Plataforma))
            {
                throw new ArgumentException("La plataforma es obligatoria");
            }
            if (string.IsNullOrWhiteSpace(registro.Aplicacion))
            {
                throw new ArgumentException("La aplicación es obligatoria");
            }

            using (NVEntities db = _crearContexto())
            {
                void ActualizarDatos(DispositivoNotificacion dispositivo)
                {
                    dispositivo.Usuario = usuario;
                    dispositivo.Empresa = registro.Empresa;
                    dispositivo.Vendedor = registro.Vendedor;
                    dispositivo.Cliente = registro.Cliente;
                    dispositivo.Contacto = registro.Contacto;
                    dispositivo.Plataforma = registro.Plataforma;
                    dispositivo.Aplicacion = registro.Aplicacion;
                    dispositivo.FechaUltimaActividad = DateTime.Now;
                    dispositivo.Activo = true;
                    // NestoAPI#662: sin valor en la petición (versiones de la app que no lo mandan), se queda como estaba
                    if (registro.RecibirConsejos.HasValue)
                    {
                        dispositivo.RecibirConsejos = registro.RecibirConsejos.Value;
                    }
                }

                // NestoAPI#575: en Ariadna el token es del aparato y lo comparten los mozos de la PDA (una fila por
                // mozo). En el resto, un token es de un solo usuario y el último en entrar se lo queda (como siempre).
                bool compartido = TokenCompartidoPorVariosUsuarios(registro.Aplicacion);
                System.Linq.Expressions.Expression<Func<DispositivoNotificacion, bool>> suyo = compartido
                    ? (d => d.Token == registro.Token && d.Usuario == usuario)
                    : (System.Linq.Expressions.Expression<Func<DispositivoNotificacion, bool>>)(d => d.Token == registro.Token);

                var existente = await db.DispositivosNotificaciones
                    .FirstOrDefaultAsync(suyo)
                    .ConfigureAwait(false);

                if (existente != null)
                {
                    ActualizarDatos(existente);
                    await db.SaveChangesAsync().ConfigureAwait(false);
                    return existente;
                }

                var nuevo = new DispositivoNotificacion
                {
                    Token = registro.Token,
                    FechaRegistro = DateTime.Now,
                    RecibirConsejos = true // NestoAPI#662: nace queriendo consejos (como el DEFAULT de la columna)
                };
                ActualizarDatos(nuevo);

                db.DispositivosNotificaciones.Add(nuevo);
                try
                {
                    await db.SaveChangesAsync().ConfigureAwait(false);
                    return nuevo;
                }
                catch (System.Data.Entity.Infrastructure.DbUpdateException)
                {
                    // NestoAPI#389: carrera — dos registros simultáneos del mismo token (la app
                    // registra en el arranque y en el login casi a la vez) leen ambos "no existe"
                    // y el segundo insert viola UQ_DispositivosNotificaciones_Token. La fila ya
                    // existe (la creó la otra petición): se actualiza y en paz.
                    db.Entry(nuevo).State = System.Data.Entity.EntityState.Detached;
                    var ganador = await db.DispositivosNotificaciones
                        .FirstOrDefaultAsync(suyo)
                        .ConfigureAwait(false);
                    if (ganador == null && compartido)
                    {
                        // Sin Scripts/Issue575_DispositivosVariosUsuarios.sql la base de datos sigue con un usuario
                        // por token: el mozo se queda el token (como en NestoApp) y se avisa para lanzar el script.
                        ganador = await db.DispositivosNotificaciones
                            .FirstOrDefaultAsync(d => d.Token == registro.Token)
                            .ConfigureAwait(false);
                        LogearEnElmah(new Exception(
                            "[Push] Ariadna: el token de esta PDA ya era de otro mozo y la base de datos no deja compartirlo. " +
                            "Falta lanzar Scripts/Issue575_DispositivosVariosUsuarios.sql: hasta entonces, solo el último mozo recibe avisos."));
                    }
                    if (ganador == null)
                    {
                        throw; // no era la carrera del token duplicado
                    }
                    ActualizarDatos(ganador);
                    await db.SaveChangesAsync().ConfigureAwait(false);
                    return ganador;
                }
            }
        }

        public async Task<bool> DesregistrarDispositivo(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            using (NVEntities db = _crearContexto())
            {
                // NestoAPI#575: en una PDA de Ariadna el token tiene una fila por mozo. Si el token ya no vale
                // (Firebase dice Unregistered, o se desinstala la app), no vale para ninguno.
                List<DispositivoNotificacion> filas = await db.DispositivosNotificaciones
                    .Where(d => d.Token == token)
                    .ToListAsync()
                    .ConfigureAwait(false);

                if (filas.Count == 0)
                {
                    return false;
                }

                foreach (DispositivoNotificacion dispositivo in filas)
                {
                    dispositivo.Activo = false;
                }
                await db.SaveChangesAsync().ConfigureAwait(false);
                return true;
            }
        }

        public async Task<bool> DesregistrarDispositivoDeUsuario(string token, string usuario)
        {
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(usuario))
            {
                return false;
            }

            using (NVEntities db = _crearContexto())
            {
                List<DispositivoNotificacion> filas = await db.DispositivosNotificaciones
                    .Where(d => d.Token == token && d.Usuario == usuario)
                    .ToListAsync()
                    .ConfigureAwait(false);

                if (filas.Count == 0)
                {
                    return false;
                }

                foreach (DispositivoNotificacion dispositivo in filas)
                {
                    dispositivo.Activo = false;
                }
                await db.SaveChangesAsync().ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// NestoAPI#575: la PDA de Ariadna la comparten varios mozos, así que su token puede estar a nombre de varios a la
        /// vez. En NestoApp y TNV el móvil es de una persona: un token, un usuario.
        /// </summary>
        internal static bool TokenCompartidoPorVariosUsuarios(string aplicacion)
            => string.Equals(aplicacion?.Trim(), Constantes.Aplicaciones.ARIADNA, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// NestoAPI#823 (Carlos 05/11/26): una persona, una identidad. Los dispositivos se registran con el usuario del token
        /// («Alfredo» en Ariadna y NestoApp), pero quien avisa ya pasa la persona resuelta («NUEVAVISION\Alfredo»): se buscan
        /// por todos sus nombres (<see cref="UsuarioAuditoriaHelper.NombresDeLaPersona"/>).
        /// </summary>
        public async Task<List<DispositivoNotificacion>> ObtenerDispositivosUsuario(string usuario, string aplicacion)
        {
            List<string> nombres = UsuarioAuditoriaHelper.NombresDeLaPersona(usuario);
            using (NVEntities db = _crearContexto())
            {
                return await db.DispositivosNotificaciones
                    .Where(d => nombres.Contains(d.Usuario) && d.Aplicacion == aplicacion && d.Activo)
                    .ToListAsync()
                    .ConfigureAwait(false);
            }
        }

        public async Task<List<DispositivoNotificacion>> ObtenerDispositivosVendedor(string empresa, string vendedor, string aplicacion)
        {
            using (NVEntities db = _crearContexto())
            {
                return await db.DispositivosNotificaciones
                    .Where(d => (d.Empresa == null || d.Empresa == empresa) && d.Vendedor == vendedor && d.Aplicacion == aplicacion && d.Activo) // 03/11/26: los dispositivos se registran sin empresa (NULL)
                    .ToListAsync()
                    .ConfigureAwait(false);
            }
        }

        public async Task<List<DispositivoNotificacion>> ObtenerDispositivosCliente(string empresa, string cliente, string aplicacion)
        {
            using (NVEntities db = _crearContexto())
            {
                return await db.DispositivosNotificaciones
                    .Where(d => (d.Empresa == null || d.Empresa == empresa) && d.Cliente == cliente && d.Aplicacion == aplicacion && d.Activo) // 03/11/26: idem
                    .ToListAsync()
                    .ConfigureAwait(false);
            }
        }

        public async Task GuardarEnBuzonDeUsuario(string usuario, string aplicacion, NotificacionPushDTO notificacion)
        {
            if (string.IsNullOrWhiteSpace(usuario) || string.IsNullOrWhiteSpace(aplicacion) || notificacion == null)
            {
                return;
            }
            // Un destinatario "virtual" para reutilizar el guardado de siempre (una fila por usuario)
            List<DispositivoNotificacion> loReciben = await GuardarEnBuzon(new List<DispositivoNotificacion>
            {
                new DispositivoNotificacion { Usuario = usuario.Trim(), Aplicacion = aplicacion }
            }, notificacion, aplicacion).ConfigureAwait(false);
            if (loReciben.Count == 0)
            {
                return; // novedad 1797: no quiere los de este tipo (tampoco en la PDA)
            }

            // NestoAPI#575: a Ariadna, además, una push de DATOS que despierta la PDA. El buzón sigue siendo la verdad.
            if (TokenCompartidoPorVariosUsuarios(aplicacion))
            {
                await AvisarDispositivosDeAriadna(usuario.Trim(), notificacion, null).ConfigureAwait(false);
            }
            // NestoAPI#833 (Carlos 05/11/26): de lo que nace para Nesto, a la PDA de la misma persona SOLO lo urgente y lo que va a
            // Dirección o Informática (los mozos no reciben el ruido de Nesto). Sin segunda fila: el buzón ya es uno por persona.
            else if (string.Equals(aplicacion.Trim(), Constantes.Aplicaciones.NESTO, StringComparison.OrdinalIgnoreCase))
            {
                await AvisarDispositivosDeAriadna(usuario.Trim(), notificacion, VaTambienALaPdaDesdeNesto).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// NestoAPI#833: si un aviso nacido para Nesto le llega también a la PDA (Ariadna) de la persona: los urgentes
        /// (<see cref="NotificacionesUrgentes.EsUrgente(NotificacionPushDTO)"/>) y los de las personas de Dirección o Informática.
        /// </summary>
        internal bool VaTambienALaPdaDesdeNesto(string usuario, NotificacionPushDTO notificacion)
            => NotificacionesUrgentes.EsUrgente(notificacion) || EsDeDireccionOInformatica(usuario);

        /// <summary>
        /// NestoAPI#833: si la persona es de Dirección o Informática (miembro directo del grupo del dominio, sin dominio, como
        /// <see cref="Verifactu.MiembrosGrupoDominio"/>). Sustituible en tests (sin dominio).
        /// </summary>
        internal Func<string, bool> EsDeDireccionOInformatica { get; set; } = PersonaDeDireccionOInformatica;

        /// <summary>NestoAPI#833: los grupos cuyos avisos de Nesto llegan también a la PDA.</summary>
        internal static readonly string[] GRUPOS_CON_PUSH_DESDE_NESTO =
        {
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>Los miembros se leen del dominio como mucho cada 10 minutos (cada aviso no puede ir al directorio).</summary>
        private static readonly TimeSpan DURACION_CACHE_GRUPOS = TimeSpan.FromMinutes(10);
        private static readonly object candadoGrupos = new object();
        private static HashSet<string> miembrosConPushDesdeNesto;
        private static DateTime miembrosLeidosEn = DateTime.MinValue;

        /// <summary>Quién lee los miembros de un grupo del dominio (sustituible en tests).</summary>
        internal static Func<string, List<string>> LectorMiembrosGrupo { get; set; } = Verifactu.MiembrosGrupoDominio.Leer;

        internal static void InvalidarCacheGrupos()
        {
            lock (candadoGrupos)
            {
                miembrosConPushDesdeNesto = null;
                miembrosLeidosEn = DateTime.MinValue;
            }
        }

        internal static bool PersonaDeDireccionOInformatica(string usuario)
        {
            string sinDominio = UsuarioAuditoriaHelper.SinDominio(UsuarioAuditoriaHelper.Persona(usuario));
            if (string.IsNullOrWhiteSpace(sinDominio))
            {
                return false;
            }
            HashSet<string> miembros;
            lock (candadoGrupos)
            {
                if (miembrosConPushDesdeNesto == null || DateTime.Now - miembrosLeidosEn > DURACION_CACHE_GRUPOS)
                {
                    var leidos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string grupo in GRUPOS_CON_PUSH_DESDE_NESTO)
                    {
                        foreach (string miembro in LectorMiembrosGrupo(grupo) ?? new List<string>())
                        {
                            if (!string.IsNullOrWhiteSpace(miembro))
                            {
                                _ = leidos.Add(UsuarioAuditoriaHelper.SinDominio(miembro));
                            }
                        }
                    }
                    miembrosConPushDesdeNesto = leidos;
                    // Si el dominio no contestó (lista vacía), se vuelve a mirar en el siguiente aviso.
                    miembrosLeidosEn = leidos.Count > 0 ? DateTime.Now : DateTime.MinValue;
                }
                miembros = miembrosConPushDesdeNesto;
            }
            return miembros.Contains(sinDominio);
        }

        /// <summary>
        /// NestoAPI#833: lo último que se mandó a la PDA de cada persona. Muchos avisadores graban el mismo aviso para Nesto y para
        /// Ariadna seguidos con el mismo servicio: si la persona es además de Dirección, la PDA no debe sonar dos veces.
        /// </summary>
        private readonly Dictionary<string, DateTime> pushesRecientesAriadna = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private bool YaSeMandoALaPda(string usuario, NotificacionPushDTO notificacion)
        {
            string datos = notificacion.Datos != null && notificacion.Datos.Any()
                ? Newtonsoft.Json.JsonConvert.SerializeObject(notificacion.Datos)
                : string.Empty;
            string clave = string.Join("\u0001", UsuarioAuditoriaHelper.SinDominio(UsuarioAuditoriaHelper.Persona(usuario)),
                notificacion.Titulo ?? string.Empty, notificacion.Cuerpo ?? string.Empty, datos);
            DateTime ahora = DateTime.Now;
            lock (pushesRecientesAriadna)
            {
                foreach (string vieja in pushesRecientesAriadna.Where(p => ahora - p.Value > MARGEN_AVISO_REPETIDO).Select(p => p.Key).ToList())
                {
                    _ = pushesRecientesAriadna.Remove(vieja);
                }
                if (pushesRecientesAriadna.ContainsKey(clave))
                {
                    return true;
                }
                pushesRecientesAriadna[clave] = ahora;
                return false;
            }
        }

        /// <param name="condicion">Null = siempre; si no, solo si se cumple (se mira después de ver que tiene PDA, para no ir
        /// al dominio por quien no la tiene).</param>
        private async Task AvisarDispositivosDeAriadna(string usuario, NotificacionPushDTO notificacion, Func<string, NotificacionPushDTO, bool> condicion)
        {
            try
            {
                List<DispositivoNotificacion> dispositivos = await ObtenerDispositivosUsuario(usuario, Constantes.Aplicaciones.ARIADNA).ConfigureAwait(false);
                List<string> tokens = dispositivos.Select(d => d.Token).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                if (tokens.Count == 0)
                {
                    return;
                }
                if (condicion != null && !condicion(usuario, notificacion))
                {
                    return;
                }
                if (YaSeMandoALaPda(usuario, notificacion))
                {
                    return;
                }
                // NestoAPI#823: la PDA compara «usuarioDestino» con el mozo que está dentro (el usuario de Identity, sin dominio).
                _ = await EnviadorDatos(tokens, DatosPushAriadna(UsuarioAuditoriaHelper.SinDominio(usuario), notificacion), Constantes.Aplicaciones.ARIADNA).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // La push es un extra: el aviso ya está en el buzón y la PDA lo verá al abrir o al volver a la app.
                LogearEnElmah(new Exception($"[Push] Ariadna: no se pudo avisar a {usuario}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#575: lo que lleva la push de Ariadna. Es SOLO de datos (sin el bloque de notificación) para que la PDA
        /// decida: si el mozo que está dentro es <c>usuarioDestino</c>, la enseña; si no, se la guarda a ese mozo.
        /// FCM no admite valores nulos, así que lo que falte va vacío.
        /// </summary>
        internal static Dictionary<string, string> DatosPushAriadna(string usuario, NotificacionPushDTO notificacion)
        {
            var datos = new Dictionary<string, string>();
            if (notificacion?.Datos != null)
            {
                foreach (KeyValuePair<string, string> par in notificacion.Datos)
                {
                    datos[par.Key] = par.Value ?? string.Empty;
                }
            }
            datos["usuarioDestino"] = usuario ?? string.Empty;
            datos["titulo"] = notificacion?.Titulo ?? string.Empty;
            datos["cuerpo"] = notificacion?.Cuerpo ?? string.Empty;
            if (!datos.ContainsKey("tipo") || string.IsNullOrEmpty(datos["tipo"]))
            {
                datos["tipo"] = notificacion?.Tipo ?? string.Empty;
            }
            return datos;
        }

        /// <summary>
        /// NestoAPI#575: push SOLO de datos (prioridad alta para que llegue con la PDA en reposo). Si Firebase dice que un
        /// token ya no existe, se apaga en todas sus filas.
        /// </summary>
        private async Task<int> EnviarDatosConFirebase(IReadOnlyList<string> tokens, Dictionary<string, string> datos, string aplicacion)
        {
            if (tokens == null || tokens.Count == 0 || !_firebaseInitialized)
            {
                return 0;
            }

            FirebaseMessaging messaging = ObtenerMessaging(aplicacion);
            if (messaging == null)
            {
                LogearEnElmah(new Exception($"[Push] No hay instancia Firebase para aplicación: {aplicacion}"));
                return 0;
            }

            var mensaje = new MulticastMessage
            {
                Tokens = tokens.ToList(),
                Data = datos,
                Android = new AndroidConfig { Priority = Priority.High }
            };
            BatchResponse respuesta = await messaging.SendEachForMulticastAsync(mensaje).ConfigureAwait(false);
            for (int i = 0; i < respuesta.Responses.Count; i++)
            {
                if (!respuesta.Responses[i].IsSuccess && respuesta.Responses[i].Exception?.MessagingErrorCode == MessagingErrorCode.Unregistered)
                {
                    _ = await DesregistrarDispositivo(tokens[i]).ConfigureAwait(false);
                }
            }
            return respuesta.SuccessCount;
        }

        public async Task<int> EnviarAUsuario(string usuario, string aplicacion, NotificacionPushDTO notificacion)
        {
            var dispositivos = await ObtenerDispositivosUsuario(usuario, aplicacion).ConfigureAwait(false);
            return await EnviarYGuardar(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
        }

        public async Task<int> EnviarAVendedor(string empresa, string vendedor, NotificacionPushDTO notificacion)
        {
            string aplicacion = Constantes.Aplicaciones.NESTO_APP;
            var dispositivos = await ObtenerDispositivosVendedor(empresa, vendedor, aplicacion).ConfigureAwait(false);
            return await EnviarYGuardar(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
        }

        public async Task<int> EnviarACliente(string empresa, string cliente, NotificacionPushDTO notificacion)
        {
            string aplicacion = Constantes.Aplicaciones.NESTO_TIENDAS;
            var dispositivos = await ObtenerDispositivosCliente(empresa, cliente, aplicacion).ConfigureAwait(false);
            return await EnviarYGuardar(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
        }

        public async Task<int> EnviarConsejoACliente(string empresa, string cliente, NotificacionPushDTO notificacion)
        {
            string aplicacion = Constantes.Aplicaciones.NESTO_TIENDAS;
            List<DispositivoNotificacion> dispositivos = (await ObtenerDispositivosCliente(empresa, cliente, aplicacion).ConfigureAwait(false))
                .Where(d => d.RecibirConsejos)
                .ToList();
            return await EnviarYGuardar(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
        }

        public async Task<int> EnviarATodosDeAplicacion(string aplicacion, NotificacionPushDTO notificacion)
        {
            List<DispositivoNotificacion> dispositivos;

            using (NVEntities db = _crearContexto())
            {
                dispositivos = await db.DispositivosNotificaciones
                    .Where(d => d.Aplicacion == aplicacion && d.Activo)
                    .ToListAsync()
                    .ConfigureAwait(false);
            }

            return await EnviarYGuardar(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
        }

        public async Task<List<string>> UsuariosConDispositivoActivo(string aplicacion)
        {
            using (NVEntities db = _crearContexto())
            {
                List<string> usuarios = await db.DispositivosNotificaciones
                    .Where(d => d.Aplicacion == aplicacion && d.Activo && d.Usuario != null)
                    .Select(d => d.Usuario)
                    .Distinct()
                    .ToListAsync()
                    .ConfigureAwait(false);
                return usuarios.Select(u => u.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u).ToList();
            }
        }

        /// <summary>
        /// Guarda SIEMPRE en el buzón antes de enviar: si FCM falla o el usuario descarta la
        /// notificación del sistema, el buzón es la red de seguridad (#387).
        /// </summary>
        private async Task<int> EnviarYGuardar(List<DispositivoNotificacion> dispositivos, NotificacionPushDTO notificacion, string aplicacion)
        {
            List<DispositivoNotificacion> loReciben = await GuardarEnBuzon(dispositivos, notificacion, aplicacion).ConfigureAwait(false);
            return await EnviarADispositivos(loReciben, notificacion, aplicacion).ConfigureAwait(false);
        }

        /// <summary>
        /// Una fila por destinatario (no por dispositivo): si alguien tiene el móvil y la tablet,
        /// la notificación es una sola y su estado de leída también.
        /// Es el único sitio que graba el buzón, y por eso aquí se quitan los que no quieren avisos de este tipo (novedad 1797,
        /// <see cref="ReglaAvisosSilenciados"/>). Devuelve los que sí lo reciben, para que la push vaya solo a ellos.
        /// </summary>
        private async Task<List<DispositivoNotificacion>> GuardarEnBuzon(List<DispositivoNotificacion> dispositivos, NotificacionPushDTO notificacion, string aplicacion)
        {
            dispositivos = QuitarLosQueNoLoQuieren(dispositivos, notificacion, aplicacion);
            if (dispositivos == null || !dispositivos.Any() || notificacion == null)
            {
                return dispositivos ?? new List<DispositivoNotificacion>();
            }

            try
            {
                string datos = notificacion.Datos != null && notificacion.Datos.Any()
                    ? Newtonsoft.Json.JsonConvert.SerializeObject(notificacion.Datos)
                    : null;

                // NestoAPI#823 (Carlos 05/11/26): una persona, una identidad. La fila del buzón va a nombre de la persona
                // resuelta («Alfredo» de Ariadna → «NUEVAVISION\Alfredo»), la escriba quien la escriba; al leer se busca por
                // el mismo nombre resuelto (y por el sin dominio, lo grabado antes de #823). La Aplicacion separa los buzones.
                List<string> usuariosAvisados = dispositivos.Select(d => UsuarioAuditoriaHelper.Persona(d.Usuario)?.Trim()).ToList();
                string titulo = RecortarTitulo(notificacion.Titulo);
                bool deEmpleados = EsAplicacionDeEmpleados(aplicacion);
                using (NVEntities db = _crearContexto())
                {
                    var destinatarios = dispositivos
                        .GroupBy(d => new { Usuario = UsuarioAuditoriaHelper.Persona(d.Usuario)?.Trim(), d.Empresa, d.Vendedor, d.Cliente, d.Contacto })
                        .Select(g => g.Key)
                        .ToList();

                    foreach (var destinatario in destinatarios)
                    {
                        // NestoAPI#822: el buzón de un empleado es uno solo para Nesto, Ariadna y NestoApp. Muchos avisos se
                        // graban a la vez para Nesto y para Ariadna (o NestoApp): si la persona ya tiene ese mismo aviso de
                        // hace un momento en otra de sus aplicaciones, no se repite (la push sale igual).
                        if (deEmpleados && await YaLoTiene(db, destinatario.Usuario, titulo, notificacion.Cuerpo, datos).ConfigureAwait(false))
                        {
                            continue;
                        }
                        _ = db.NotificacionesBuzon.Add(new NotificacionBuzon
                        {
                            Usuario = destinatario.Usuario,
                            Empresa = destinatario.Empresa,
                            Vendedor = destinatario.Vendedor,
                            Cliente = destinatario.Cliente,
                            Contacto = destinatario.Contacto,
                            Aplicacion = aplicacion,
                            Titulo = titulo,
                            Cuerpo = notificacion.Cuerpo,
                            Datos = datos,
                            FechaCreacion = DateTime.Now
                        });
                    }

                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }

                // NestoAPI#536: Nesto no recibe push; se le avisa por SignalR para que refresque la campana.
                // NestoAPI#822: también si el aviso es de Ariadna o NestoApp, porque sale en la misma campana.
                if (deEmpleados)
                {
                    AvisosTiempoReal.HayNotificacionesNuevas(usuariosAvisados);
                }
                if (aplicacion == Constantes.Aplicaciones.NESTO)
                {
                    // NestoAPI#775: y si es urgente (lista blanca por tipo), además la ventana roja con pitido
                    if (NotificacionesUrgentes.EsUrgente(notificacion))
                    {
                        AvisosTiempoReal.HayNotificacionUrgente(usuariosAvisados);
                    }
                }
            }
            catch (Exception ex)
            {
                // El buzón es un extra: si falla, la push tiene que salir igualmente.
                LogearEnElmah(new Exception($"[Buzón] No se pudo guardar la notificación '{notificacion.Titulo}': {ex.Message}", ex));
            }
            return dispositivos;
        }

        /// <summary>
        /// Novedad 1797: lee el parámetro <see cref="ReglaAvisosSilenciados.PARAMETRO"/> de una persona (solo su fila). Sustituible en tests.
        /// </summary>
        internal Func<string, string> LectorAvisosQueNoQuiere { get; set; } = usuario => new LectorParametrosUsuario()
            .LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, ReglaAvisosSilenciados.PARAMETRO);

        /// <summary>
        /// Lo leído de cada persona: el mismo aviso se graba para Nesto y para Ariadna seguidos, y se lee una vez. Caduca con el margen de los
        /// avisos repetidos, por si el servicio vive más que un envío.
        /// </summary>
        private readonly Dictionary<string, (string Valor, DateTime Leido)> noQuiere = new Dictionary<string, (string Valor, DateTime Leido)>(StringComparer.OrdinalIgnoreCase);

        private List<DispositivoNotificacion> QuitarLosQueNoLoQuieren(List<DispositivoNotificacion> dispositivos, NotificacionPushDTO notificacion, string aplicacion)
            => dispositivos == null || !EsAplicacionDeEmpleados(aplicacion) || !ReglaAvisosSilenciados.EsSilenciable(notificacion?.Tipo)
                ? dispositivos
                : dispositivos.Where(d => string.IsNullOrWhiteSpace(d.Usuario) || ReglaAvisosSilenciados.VaPorSuNombre(d.Usuario, notificacion)
                    || !ReglaAvisosSilenciados.NoLoQuiere(LeerNoQuiere(ReglaAvisosSilenciados.Nombre(d.Usuario)), notificacion.Tipo)).ToList();

        /// <summary>Si no se puede leer, null: lo recibe, como siempre.</summary>
        private string LeerNoQuiere(string usuario)
        {
            lock (noQuiere)
            {
                if (noQuiere.TryGetValue(usuario, out (string Valor, DateTime Leido) previo) && DateTime.Now - previo.Leido <= MARGEN_AVISO_REPETIDO)
                {
                    return previo.Valor;
                }
            }
            string valor = null;
            try
            {
                valor = LectorAvisosQueNoQuiere(usuario);
            }
            catch (Exception ex)
            {
                LogearEnElmah(new Exception($"[Buzón] No se ha podido leer {ReglaAvisosSilenciados.PARAMETRO} de {usuario}: {ex.Message}", ex));
            }
            lock (noQuiere)
            {
                noQuiere[usuario] = (valor, DateTime.Now);
            }
            return valor;
        }

        public async Task<List<NotificacionBuzonDTO>> ObtenerBuzon(string usuario, string aplicacion, bool soloNoLeidas, int pagina, int tamanoPagina)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return new List<NotificacionBuzonDTO>();
            }

            if (pagina < 1)
            {
                pagina = 1;
            }

            if (tamanoPagina < 1 || tamanoPagina > 100)
            {
                tamanoPagina = 20;
            }

            using (NVEntities db = _crearContexto())
            {
                var consulta = ConsultaDelUsuario(db, usuario, aplicacion);

                if (soloNoLeidas)
                {
                    consulta = consulta.Where(n => n.FechaLeida == null);
                }

                List<NotificacionBuzon> notificaciones = await consulta
                    .OrderByDescending(n => n.FechaCreacion)
                    .ThenByDescending(n => n.Id)
                    .Skip((pagina - 1) * tamanoPagina)
                    .Take(tamanoPagina)
                    .ToListAsync()
                    .ConfigureAwait(false);

                return notificaciones.Select(AConvertirDTO).ToList();
            }
        }

        public async Task<int> ContarNoLeidas(string usuario, string aplicacion)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return 0;
            }

            using (NVEntities db = _crearContexto())
            {
                return await ConsultaDelUsuario(db, usuario, aplicacion)
                    .CountAsync(n => n.FechaLeida == null)
                    .ConfigureAwait(false);
            }
        }

        public async Task<bool> MarcarLeida(int id, string usuario)
        {
            List<string> nombres = UsuarioAuditoriaHelper.NombresDeLaPersona(usuario);
            using (NVEntities db = _crearContexto())
            {
                // El filtro por usuario NO es decorativo: sin él, cualquiera podría marcar por id
                // las notificaciones de otro. NestoAPI#823: por los nombres de la persona, como al leer.
                NotificacionBuzon notificacion = await db.NotificacionesBuzon
                    .FirstOrDefaultAsync(n => n.Id == id && nombres.Contains(n.Usuario) && n.FechaEliminada == null)
                    .ConfigureAwait(false);

                if (notificacion == null)
                {
                    return false;
                }

                if (notificacion.FechaLeida == null)
                {
                    notificacion.FechaLeida = DateTime.Now;
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    AvisarCambioEnElBuzon(nombres);
                }

                return true;
            }
        }

        public async Task<int> MarcarTodasLeidas(string usuario, string aplicacion)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return 0;
            }

            using (NVEntities db = _crearContexto())
            {
                List<NotificacionBuzon> pendientes = await ConsultaDelUsuario(db, usuario, aplicacion)
                    .Where(n => n.FechaLeida == null)
                    .ToListAsync()
                    .ConfigureAwait(false);

                if (!pendientes.Any())
                {
                    return 0;
                }

                DateTime ahora = DateTime.Now;
                foreach (NotificacionBuzon notificacion in pendientes)
                {
                    notificacion.FechaLeida = ahora;
                }

                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                AvisarCambioEnElBuzon(UsuarioAuditoriaHelper.NombresDeLaPersona(usuario));
                return pendientes.Count;
            }
        }

        public async Task<bool> EliminarDelBuzon(int id, string usuario)
        {
            List<string> nombres = UsuarioAuditoriaHelper.NombresDeLaPersona(usuario);
            using (NVEntities db = _crearContexto())
            {
                NotificacionBuzon notificacion = await db.NotificacionesBuzon
                    .FirstOrDefaultAsync(n => n.Id == id && nombres.Contains(n.Usuario) && n.FechaEliminada == null)
                    .ConfigureAwait(false);

                if (notificacion == null)
                {
                    return false;
                }

                // Borrado lógico: la fila se conserva para poder auditar qué se envió.
                notificacion.FechaEliminada = DateTime.Now;
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                AvisarCambioEnElBuzon(nombres);
                return true;
            }
        }

        /// <summary>
        /// NestoAPI#822: las aplicaciones de los empleados (Nesto, Ariadna y NestoApp) comparten buzón: la persona ve lo mismo
        /// en la campana de las tres. La tienda (NestoTiendas, clientes) sigue con el suyo.
        /// </summary>
        internal static readonly string[] APLICACIONES_DE_EMPLEADOS =
        {
            Constantes.Aplicaciones.NESTO,
            Constantes.Aplicaciones.ARIADNA,
            Constantes.Aplicaciones.NESTO_APP
        };

        /// <summary>NestoAPI#822: si el buzón de esa aplicación es el compartido de los empleados.</summary>
        internal static bool EsAplicacionDeEmpleados(string aplicacion)
            => APLICACIONES_DE_EMPLEADOS.Contains(aplicacion?.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>NestoAPI#822: las aplicaciones cuyo buzón se lee al pedir el de <paramref name="aplicacion"/>.</summary>
        internal static List<string> AplicacionesDelBuzon(string aplicacion)
            => EsAplicacionDeEmpleados(aplicacion) ? APLICACIONES_DE_EMPLEADOS.ToList() : new List<string> { aplicacion };

        /// <summary>
        /// NestoAPI#822: margen para considerar que un aviso igual (título, cuerpo y datos) para la misma persona es el mismo
        /// grabado para otra aplicación (los avisadores graban Nesto y Ariadna, o Nesto y NestoApp, seguidos).
        /// </summary>
        internal static readonly TimeSpan MARGEN_AVISO_REPETIDO = TimeSpan.FromMinutes(2);

        private static async Task<bool> YaLoTiene(NVEntities db, string usuario, string titulo, string cuerpo, string datos)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return false;
            }
            List<string> nombres = UsuarioAuditoriaHelper.NombresDeLaPersona(usuario);
            List<string> aplicaciones = APLICACIONES_DE_EMPLEADOS.ToList();
            DateTime desde = DateTime.Now - MARGEN_AVISO_REPETIDO;
            try
            {
                return await db.NotificacionesBuzon
                    .AnyAsync(n => nombres.Contains(n.Usuario) && aplicaciones.Contains(n.Aplicacion) && n.FechaEliminada == null
                        && n.FechaCreacion >= desde && n.Titulo == titulo && n.Cuerpo == cuerpo && n.Datos == datos)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Mirar si está repetido es un extra: si falla, mejor un aviso dos veces que ninguno.
                LogearEnElmah(new Exception($"[Buzón] No se pudo mirar si {usuario} ya tenía «{titulo}»: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>
        /// NestoAPI#822: marcar leída o borrar desde una aplicación cambia la campana de las otras: a los Nesto abiertos de la
        /// persona (por todos sus nombres) se les manda «hayNotificacionesNuevas» para que la refresquen. Nunca lanza.
        /// </summary>
        private void AvisarCambioEnElBuzon(List<string> nombres)
        {
            try
            {
                AvisosTiempoReal.HayNotificacionesNuevas(nombres);
            }
            catch (Exception ex)
            {
                LogearEnElmah(ex);
            }
        }

        /// <summary>
        /// NestoAPI#823: las del buzón de la persona, por todos sus nombres: el resuelto (con el que se graba desde #823) y el
        /// sin dominio si es un gemelo (lo grabado antes, hasta que pase Scripts/Issue823_UsuariosAriadnaADominio.sql).
        /// NestoAPI#822: y en cualquiera de las aplicaciones de los empleados (Nesto, Ariadna, NestoApp): lo que llega a
        /// «NUEVAVISION\Carlos» en Nesto lo ve «Carlos» en Ariadna y al revés. Crear, leer, contar, marcar y borrar usan lo mismo.
        /// </summary>
        private static IQueryable<NotificacionBuzon> ConsultaDelUsuario(NVEntities db, string usuario, string aplicacion)
        {
            List<string> nombres = UsuarioAuditoriaHelper.NombresDeLaPersona(usuario);
            List<string> aplicaciones = AplicacionesDelBuzon(aplicacion);
            return db.NotificacionesBuzon
                .Where(n => nombres.Contains(n.Usuario) && aplicaciones.Contains(n.Aplicacion) && n.FechaEliminada == null);
        }

        private static NotificacionBuzonDTO AConvertirDTO(NotificacionBuzon notificacion)
        {
            Dictionary<string, string> datos = null;

            if (!string.IsNullOrWhiteSpace(notificacion.Datos))
            {
                try
                {
                    datos = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(notificacion.Datos);
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    // Un JSON corrupto no puede tumbar el buzón entero: se devuelve sin datos.
                    datos = null;
                }
            }

            return new NotificacionBuzonDTO
            {
                Id = notificacion.Id,
                Titulo = notificacion.Titulo,
                Cuerpo = notificacion.Cuerpo,
                Datos = datos,
                FechaCreacion = notificacion.FechaCreacion,
                Leida = notificacion.FechaLeida != null,
                Aplicacion = notificacion.Aplicacion
            };
        }

        /// <summary>
        /// El mensaje de FCM. Con <c>imagenUrl</c> en los datos, la imagen va en <c>notification.image</c> (Android la pinta
        /// sola) y, para iOS, en <c>apns.fcm_options.image</c> con <c>mutable-content</c> (NestoAPI#532: sin eso iOS no la
        /// descarga; además la app necesita una Notification Service Extension). Con o sin imagen, <c>apns.aps.sound</c> «default»: sin él iOS la enseña muda.
        /// </summary>
        internal static MulticastMessage ConstruirMensaje(List<string> tokens, NotificacionPushDTO notificacion)
        {
            string imagen = notificacion.Datos != null && notificacion.Datos.TryGetValue("imagenUrl", out string url)
                && !string.IsNullOrWhiteSpace(url)
                ? url
                : null;
            return new MulticastMessage
            {
                Tokens = tokens,
                Notification = new Notification
                {
                    Title = notificacion.Titulo,
                    Body = notificacion.Cuerpo,
                    ImageUrl = imagen
                },
                // iOS no hace sonar una notificación si el mensaje no trae «sound» (Android usa el de su canal): va siempre.
                Apns = new ApnsConfig
                {
                    Aps = new Aps { Sound = "default", MutableContent = imagen != null },
                    FcmOptions = imagen == null ? null : new ApnsFcmOptions { ImageUrl = imagen }
                },
                Data = notificacion.Datos
            };
        }

        private async Task<int> EnviarADispositivos(List<DispositivoNotificacion> dispositivos, NotificacionPushDTO notificacion, string aplicacion)
        {
            if (dispositivos == null || !dispositivos.Any())
            {
                return 0;
            }

            if (!_firebaseInitialized)
            {
                return 0;
            }

            var tokens = dispositivos.Select(d => d.Token).ToList();
            int enviados = 0;

            MulticastMessage message = ConstruirMensaje(tokens, notificacion);

            try
            {
                var messaging = ObtenerMessaging(aplicacion);
                if (messaging == null)
                {
                    LogearEnElmah(new Exception($"[Push] No hay instancia Firebase para aplicación: {aplicacion}"));
                    return 0;
                }

                var response = await messaging
                    .SendEachForMulticastAsync(message)
                    .ConfigureAwait(false);

                enviados = response.SuccessCount;

                // Log detallado de cada respuesta para diagnóstico
                for (int i = 0; i < response.Responses.Count; i++)
                {
                    if (!response.Responses[i].IsSuccess)
                    {
                        var ex = response.Responses[i].Exception;
                        LogearEnElmah(new Exception(
                            $"[Push] Token {i} falló. ErrorCode: {ex?.MessagingErrorCode}, " +
                            $"Message: {ex?.Message}, Token: {tokens[i]?.Substring(0, Math.Min(20, tokens[i]?.Length ?? 0))}..."));

                        if (ex?.MessagingErrorCode == MessagingErrorCode.Unregistered)
                        {
                            await DesregistrarDispositivo(tokens[i]).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogearEnElmah(ex);
            }

            return enviados;
        }

        private static void LogearEnElmah(Exception ex)
        {
            try
            {
                ErrorSignal.FromCurrentContext()?.Raise(ex);
            }
            catch
            {
                System.Diagnostics.Debug.WriteLine($"Firebase Push: {ex.Message}");
            }
        }
    }
}
