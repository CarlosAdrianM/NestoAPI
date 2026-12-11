using Hangfire;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.Clientes.Bienvenida;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    // NestoAPI#914, encuestas a clientes, corte E2 (Carlos 09/12/26). Definiciones en docs/claude/calidad-kpi.md.

    public class ResultadoEnvioEncuestasDTO
    {
        public bool Encendido { get; set; }
        public int TopeDiario { get; set; }
        public int YaEnviadasHoy { get; set; }
        public int Pendientes { get; set; }
        public int Enviadas { get; set; }
        public int Fallidas { get; set; }
        /// <summary>Motivo → cuántas no se han mandado hoy (de baja, impago en gestión, sin canal…). Se quedan sin mandar.</summary>
        public Dictionary<string, int> Saltadas { get; set; } = new Dictionary<string, int>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class EnsayoEncuestaRequest
    {
        public string Para { get; set; }
        /// <summary>La fuente de E1 de la muestra (EntregaPedido por defecto; VendedorCambioFicha, TecnicaAsistenciaEvento…).</summary>
        public string Origen { get; set; }
    }

    public class EnsayoEncuestaDTO
    {
        public string Para { get; set; }
        public string Asunto { get; set; }
        public string Pregunta { get; set; }
        public string Origen { get; set; }
        public bool Enviado { get; set; }
        /// <summary>La página de la encuesta del ensayo (funciona de verdad si existen las tablas: se puede contestar y comentar).</summary>
        public string Url { get; set; }
        public NotificacionPushDTO Push { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class NotasEncuestaDTO
    {
        public int Mal { get; set; }
        public int Regular { get; set; }
        public int Bien { get; set; }
        public int Excelente { get; set; }
    }

    public class GrupoResultadoEncuestaDTO
    {
        /// <summary>El vendedor o la fuente (el evento que la disparó).</summary>
        public string Clave { get; set; }
        public string Nombre { get; set; }
        public int Enviadas { get; set; }
        public int Contestadas { get; set; }
        public decimal? PorcentajeRespuesta { get; set; }
        public NotasEncuestaDTO Notas { get; set; } = new NotasEncuestaDTO();
        /// <summary>% de Bien + Excelente sobre las contestadas (la base del futuro KPI).</summary>
        public decimal? PorcentajeBienOExcelente { get; set; }
        public int Comentarios { get; set; }
    }

    public class ComentarioEncuestaDTO
    {
        public DateTime EnviadaEl { get; set; }
        public string Cliente { get; set; }
        public string Vendedor { get; set; }
        public string Origen { get; set; }
        public int? Pedido { get; set; }
        public string Nota { get; set; }
        public string Comentario { get; set; }
        public bool Dudosa { get; set; }
    }

    public class ResultadosEncuestasDTO
    {
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public GrupoResultadoEncuestaDTO Total { get; set; }
        /// <summary>No se pudieron entregar (el correo o la push fallaron): fuera de las enviadas.</summary>
        public int Fallidas { get; set; }
        /// <summary>Respuestas que cambiaron de nota en segundos (antivirus del correo): fuera de las contestadas.</summary>
        public int Dudosas { get; set; }
        public List<GrupoResultadoEncuestaDTO> PorVendedor { get; set; } = new List<GrupoResultadoEncuestaDTO>();
        public List<GrupoResultadoEncuestaDTO> PorOrigen { get; set; } = new List<GrupoResultadoEncuestaDTO>();
        public List<ComentarioEncuestaDTO> ComentariosRecibidos { get; set; } = new List<ComentarioEncuestaDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>Por qué canal va de verdad una encuesta. PURA.</summary>
    public static class ReglaCanalEnvioEncuesta
    {
        /// <summary>
        /// El canal previsto, salvo la push mientras <see cref="ParametrosEnvioEncuestas.ENVIO_PUSH"/> no valga «1» (la app de clientes aún no
        /// abre el enlace de una push de tipo Encuesta): entonces, por correo si tiene; si no, sin canal.
        /// </summary>
        public static string Canal(string canalPrevisto, string correo, bool pushEncendida)
        {
            if (canalPrevisto == CanalesEncuesta.PUSH && pushEncendida)
            {
                return CanalesEncuesta.PUSH;
            }
            return string.IsNullOrWhiteSpace(correo) ? CanalesEncuesta.SIN_CANAL : CanalesEncuesta.CORREO;
        }
    }

    /// <summary>Los resultados (solo lectura) a partir de los envíos. PURA.</summary>
    public static class ReglaResultadosEncuestas
    {
        public static ResultadosEncuestasDTO Resumir(IReadOnlyCollection<FilaResultadoEncuesta> filas, DateTime desde, DateTime hasta)
        {
            List<FilaResultadoEncuesta> entregadas = (filas ?? new List<FilaResultadoEncuesta>()).Where(f => string.IsNullOrEmpty(f.Error)).ToList();
            var r = new ResultadosEncuestasDTO
            {
                Desde = desde,
                Hasta = hasta,
                Total = Grupo("Total", "Todas", entregadas),
                Fallidas = (filas?.Count ?? 0) - entregadas.Count,
                Dudosas = entregadas.Count(f => f.Nota.HasValue && f.Dudosa),
                PorVendedor = entregadas.GroupBy(f => f.Vendedor ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .Select(g => Grupo(g.Key, g.Select(f => f.NombreVendedor).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? g.Key, g.ToList()))
                    .OrderByDescending(g => g.Enviadas).ThenBy(g => g.Clave).ToList(),
                PorOrigen = entregadas.GroupBy(f => f.Origen ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .Select(g => Grupo(g.Key, g.First().Tema, g.ToList()))
                    .OrderByDescending(g => g.Enviadas).ThenBy(g => g.Clave).ToList(),
                ComentariosRecibidos = entregadas.Where(f => !string.IsNullOrWhiteSpace(f.Comentario)).OrderByDescending(f => f.EnviadaEl)
                    .Select(f => new ComentarioEncuestaDTO
                    {
                        EnviadaEl = f.EnviadaEl,
                        Cliente = f.Cliente,
                        Vendedor = f.Vendedor,
                        Origen = f.Origen,
                        Pedido = f.Pedido,
                        Nota = f.Nota.HasValue ? ReglaNotaEncuesta.Texto(f.Nota.Value) : null,
                        Comentario = f.Comentario,
                        Dudosa = f.Dudosa
                    }).ToList()
            };
            return r;
        }

        /// <summary>Contestada = con nota y no dudosa (la misma definición que lee el gobernador).</summary>
        public static bool Contestada(FilaResultadoEncuesta f) => f.Nota.HasValue && !f.Dudosa;

        private static GrupoResultadoEncuestaDTO Grupo(string clave, string nombre, List<FilaResultadoEncuesta> filas)
        {
            List<FilaResultadoEncuesta> contestadas = filas.Where(Contestada).ToList();
            var g = new GrupoResultadoEncuestaDTO
            {
                Clave = clave,
                Nombre = nombre,
                Enviadas = filas.Count,
                Contestadas = contestadas.Count,
                PorcentajeRespuesta = Porcentaje(contestadas.Count, filas.Count),
                Comentarios = filas.Count(f => !string.IsNullOrWhiteSpace(f.Comentario))
            };
            g.Notas.Mal = contestadas.Count(f => f.Nota == NotaEncuesta.Mal);
            g.Notas.Regular = contestadas.Count(f => f.Nota == NotaEncuesta.Regular);
            g.Notas.Bien = contestadas.Count(f => f.Nota == NotaEncuesta.Bien);
            g.Notas.Excelente = contestadas.Count(f => f.Nota == NotaEncuesta.Excelente);
            g.PorcentajeBienOExcelente = Porcentaje(g.Notas.Bien + g.Notas.Excelente, contestadas.Count);
            return g;
        }

        private static decimal? Porcentaje(int parte, int total) =>
            total == 0 ? (decimal?)null : Math.Round(100m * parte / total, 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// NestoAPI#914 E2: el envío de las encuestas que decidió el gobernador (job), el ensayo, la vista del correo y los resultados. Con el
    /// interruptor <see cref="ParametrosEnvioEncuestas.ENVIO"/> distinto de «1» (o sin fila) el job no manda NADA.
    /// </summary>
    public class ServicioEnvioEncuestas
    {
        private const string PREFIJO = "[Encuestas #914 E2]";
        public const string MENSAJE_SIN_TABLAS = "Faltan las tablas del envío de encuestas (Scripts/Issue914v_CalidadEncuestasEnvios.sql).";
        public const string MENSAJE_DESTINO_EXTERNO = "El ensayo de la encuesta solo se manda a direcciones @nuevavision.es: nunca a un cliente.";
        /// <summary>El enlace de los botones en la vista previa: no es válido (la página dice que no encuentra la encuesta).</summary>
        public const string ENLACE_DE_MUESTRA = "vista-previa-sin-validez-0000000";
        public const string USUARIO_JOB = "Encuestas (job)";

        private readonly Func<IRepositorioEnvioEncuestas> repositorio;
        private readonly Func<ILectorEncuestas> lector;
        private readonly ILectorParametrosUsuario parametros;
        private readonly IServicioCorreoElectronico correo;
        private readonly IServicioNotificacionesPush push;
        private readonly Func<DateTime> ahora;
        private readonly Func<byte[]> secreto;
        private readonly Action<Exception> registrarError;

        public ServicioEnvioEncuestas(Func<IRepositorioEnvioEncuestas> repositorio = null, Func<ILectorEncuestas> lector = null,
            ILectorParametrosUsuario parametros = null, IServicioCorreoElectronico correo = null, IServicioNotificacionesPush push = null,
            Func<DateTime> ahora = null, Func<byte[]> secreto = null, Action<Exception> registrarError = null)
        {
            this.repositorio = repositorio ?? (() => RepositorioEnvioEncuestasSql.DesdeConfiguracion());
            this.lector = lector ?? (() => LectorEncuestasSql.DesdeConfiguracion());
            this.parametros = parametros ?? new LectorParametrosUsuario();
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.push = push ?? new ServicioNotificacionesPush();
            this.ahora = ahora ?? (() => DateTime.Now);
            this.secreto = secreto ?? EnlaceEncuesta.Secreto;
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex));
        }

        private string Parametro(string clave)
        {
            try
            {
                return parametros.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, clave);
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"{PREFIJO} No se ha podido leer el parámetro {clave}: se da por apagado. {ex.Message}", ex));
                return null;
            }
        }

        public bool EnvioEncendido() => ParametrosEncuestas.Encendido(Parametro(ParametrosEnvioEncuestas.ENVIO));

        public bool PushEncendida() => ParametrosEncuestas.Encendido(Parametro(ParametrosEnvioEncuestas.ENVIO_PUSH));

        /// <summary>Los datos de la plantilla de una encuesta (asunto, pregunta y por qué).</summary>
        public static DatosCorreoEncuesta Datos(CandidataEncuesta c, string enlace) => new DatosCorreoEncuesta
        {
            Asunto = ReglaPreguntaEncuesta.Asunto(c.Tema.ToString(), c.Origen, c.Pedido, c.NombreVendedor),
            Pregunta = ReglaPreguntaEncuesta.Pregunta(c.Tema.ToString(), c.Origen, c.Pedido, c.NombreVendedor, c.NombreProducto),
            Motivo = c.Motivo,
            Enlace = enlace
        };

        /// <summary>El HTML del correo de muestra de esa fuente (los botones llevan un enlace que no vale).</summary>
        public string HtmlCorreo(string origen) => PlantillaCorreoEncuesta.Generar(Datos(MuestrasEncuesta.De(origen), ENLACE_DE_MUESTRA));

        // ------------------------------------------------------------ job

        /// <summary>
        /// Lo que hace el job: si el envío está encendido, manda las encuestas decididas en los últimos
        /// <see cref="ParametrosEnvioEncuestas.DIAS_PENDIENTE"/> días que no se han mandado, hasta el tope diario (menos lo ya mandado hoy),
        /// volviendo a mirar ese día las bajas, el impago y el canal. Una por una: primero se apunta el envío (y la encuesta como enviada),
        /// después se manda; si falla, se apunta el error y la encuesta vuelve a no enviada (sin reintento). Nunca lanza.
        /// </summary>
        public async Task<ResultadoEnvioEncuestasDTO> EnviarPendientes(string empresa)
        {
            var resultado = new ResultadoEnvioEncuestasDTO { Encendido = EnvioEncendido() };
            if (!resultado.Encendido)
            {
                return resultado;
            }
            try
            {
                IRepositorioEnvioEncuestas repo = repositorio();
                if (!repo.ExistenTablas())
                {
                    resultado.Avisos.Add(MENSAJE_SIN_TABLAS);
                    registrarError(new Exception($"{PREFIJO} {MENSAJE_SIN_TABLAS} El envío está encendido pero no manda nada."));
                    return resultado;
                }
                byte[] clave = secreto();
                if (clave == null)
                {
                    resultado.Avisos.Add("No hay secreto para firmar los enlaces (Calidad:SecretoEncuestas ni as:AudienceSecret): no se manda nada.");
                    registrarError(new Exception($"{PREFIJO} {resultado.Avisos.Last()}"));
                    return resultado;
                }
                DateTime momento = ahora();
                DateTime hoy = momento.Date;
                resultado.TopeDiario = ParametrosEncuestas.TopeDiarioDesdeParametro(Parametro(ParametrosEncuestas.TOPE_DIARIO), out string aviso);
                if (aviso != null)
                {
                    resultado.Avisos.Add(aviso);
                }
                resultado.YaEnviadasHoy = repo.EnviadasDesde(empresa, hoy);
                int restantes = resultado.TopeDiario - resultado.YaEnviadasHoy;
                if (restantes <= 0)
                {
                    return resultado;
                }
                // Carlos 11/12/26: una de El Edén apuntada en la sombra antes de excluirlo no se manda (ReglaClientesFueraDeCalidad)
                List<EncuestaPendienteEnvio> pendientes = repo.LeerPendientes(empresa, hoy.AddDays(-ParametrosEnvioEncuestas.DIAS_PENDIENTE), hoy, restantes)
                    .Where(p => !ReglaClientesFueraDeCalidad.Excluido(p.Candidata?.Cliente)).ToList();
                resultado.Pendientes = pendientes.Count;
                if (pendientes.Count == 0)
                {
                    return resultado;
                }
                List<string> clientes = pendientes.Select(p => p.Candidata.Cliente).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                ContextoClientesEncuesta ctx = lector().LeerContexto(empresa, clientes);
                if (ctx?.Bajas == null)
                {
                    resultado.Avisos.Add("No se han podido leer las bajas de comunicaciones: hoy no se manda ninguna encuesta.");
                    registrarError(new Exception($"{PREFIJO} {resultado.Avisos.Last()} {string.Join(" ", ctx?.Avisos ?? new List<string>())}"));
                    return resultado;
                }
                Dictionary<string, string> vendedores = repo.VendedoresFicha(empresa, clientes);
                bool pushEncendida = PushEncendida();
                foreach (EncuestaPendienteEnvio p in pendientes)
                {
                    string motivo = await EnviarUna(repo, ctx, vendedores, pushEncendida, clave, p).ConfigureAwait(false);
                    if (motivo == null)
                    {
                        resultado.Enviadas++;
                    }
                    else if (motivo == MOTIVO_FALLO)
                    {
                        resultado.Fallidas++;
                    }
                    else
                    {
                        resultado.Saltadas[motivo] = resultado.Saltadas.TryGetValue(motivo, out int n) ? n + 1 : 1;
                    }
                }
            }
            catch (Exception ex)
            {
                resultado.Avisos.Add("Error al mandar las encuestas: " + ex.Message);
                registrarError(new Exception($"{PREFIJO} Error al mandar las encuestas: {ex.Message}", ex));
            }
            return resultado;
        }

        internal const string MOTIVO_FALLO = "Fallo al entregar";
        internal const string MOTIVO_BAJA = "De baja de comunicaciones o de encuestas";
        internal const string MOTIVO_IMPAGO = "Impago en gestión";
        internal const string MOTIVO_SIN_CANAL = "Sin canal (ni correo ni push)";

        /// <summary>Null si se ha mandado; si no, el motivo.</summary>
        private async Task<string> EnviarUna(IRepositorioEnvioEncuestas repo, ContextoClientesEncuesta ctx, Dictionary<string, string> vendedores,
            bool pushEncendida, byte[] clave, EncuestaPendienteEnvio p)
        {
            CandidataEncuesta c = p.Candidata;
            DateTime momento = ahora();
            SituacionClienteEncuesta situacion = ReglaCanalEncuesta.Situacion(ctx, c.Cliente, momento.Date);
            if (situacion.DeBaja)
            {
                return MOTIVO_BAJA;
            }
            if (situacion.ImpagoEnGestion)
            {
                return MOTIVO_IMPAGO;
            }
            string direccion = ReglaCanalEncuesta.Correo(ctx, c.Cliente, c.Contacto);
            string canal = ReglaCanalEnvioEncuesta.Canal(ReglaCanalEncuesta.Canal(ctx, c.Cliente, c.Contacto), direccion, pushEncendida);
            if (canal == CanalesEncuesta.SIN_CANAL)
            {
                return MOTIVO_SIN_CANAL;
            }
            if (canal == CanalesEncuesta.CORREO && ctx.Bajas.Incluye(c.Cliente, direccion, ParametrosEnvioEncuestas.TIPO_BAJA))
            {
                return MOTIVO_BAJA;
            }
            string enlace = EnlaceEncuesta.Crear(clave, out string huella);
            DatosCorreoEncuesta datos = Datos(c, enlace);
            _ = vendedores.TryGetValue(ReglaCanalEncuesta.Clave(c.Cliente, c.Contacto), out string vendedorFicha);
            var envio = new EnvioEncuestaGuardado
            {
                EncuestaId = p.Id,
                Empresa = c.Empresa,
                Cliente = c.Cliente,
                Contacto = c.Contacto,
                Tema = c.Tema.ToString(),
                Origen = c.Origen,
                Pedido = c.Pedido,
                Vendedor = ReglaVendedorResultadoEncuesta.Vendedor(c.Tema.ToString(), c.Vendedor, vendedorFicha),
                VendedorFicha = vendedorFicha,
                Canal = canal,
                Destino = canal == CanalesEncuesta.CORREO ? direccion : null,
                Pregunta = datos.Pregunta,
                Huella = huella,
                EnviadaEl = momento,
                Caduca = momento.AddDays(EnlaceEncuesta.DIAS_VALIDEZ),
                Usuario = USUARIO_JOB
            };
            envio.Id = repo.Registrar(envio);
            bool entregada;
            string error = null;
            try
            {
                entregada = canal == CanalesEncuesta.PUSH
                    ? await push.EnviarACliente(c.Empresa, c.Cliente, PlantillaPushEncuesta.Generar(datos)).ConfigureAwait(false) > 0
                    : MandarCorreo(direccion, datos.Asunto, PlantillaCorreoEncuesta.Generar(datos));
            }
            catch (Exception ex)
            {
                entregada = false;
                error = ex.Message;
            }
            if (entregada)
            {
                return null;
            }
            repo.MarcarFallo(envio.Id, p.Id, error ?? (canal == CanalesEncuesta.PUSH ? "La push no ha llegado a ningún dispositivo" : "El servidor de correo no lo ha aceptado"));
            return MOTIVO_FALLO;
        }

        private bool MandarCorreo(string para, string asunto, string html)
        {
            using (var mail = new MailMessage())
            {
                mail.From = new MailAddress(PlantillaCorreoEncuesta.REMITENTE, PlantillaCorreoEncuesta.NOMBRE_REMITENTE);
                mail.To.Add(para);
                mail.Subject = asunto;
                mail.Body = html;
                mail.IsBodyHtml = true;
                mail.BodyEncoding = Encoding.UTF8;
                mail.SubjectEncoding = Encoding.UTF8;
                return correo.EnviarCorreoSMTP(mail);
            }
        }

        // ------------------------------------------------------------ ensayo

        /// <summary>Null si el destino no vale (con el motivo en <paramref name="motivo"/>).</summary>
        public EnsayoEncuestaDTO Ensayo(EnsayoEncuestaRequest request, string usuario, out string motivo)
        {
            motivo = ReglaDestinoEnsayoBienvenida.Motivo(request?.Para, MENSAJE_DESTINO_EXTERNO);
            if (motivo != null)
            {
                return null;
            }
            CandidataEncuesta muestra = MuestrasEncuesta.De(request.Origen);
            var respuesta = new EnsayoEncuestaDTO { Para = request.Para.Trim(), Origen = muestra.Origen };
            string enlace = ENLACE_DE_MUESTRA;
            byte[] clave = secreto();
            DateTime momento = ahora();
            try
            {
                IRepositorioEnvioEncuestas repo = repositorio();
                if (clave != null && repo.ExistenTablas())
                {
                    enlace = EnlaceEncuesta.Crear(clave, out string huella);
                    _ = repo.Registrar(new EnvioEncuestaGuardado
                    {
                        Empresa = muestra.Empresa,
                        Cliente = muestra.Cliente,
                        Contacto = muestra.Contacto,
                        Tema = muestra.Tema.ToString(),
                        Origen = muestra.Origen,
                        Pedido = muestra.Pedido,
                        Canal = CanalesEncuesta.CORREO,
                        Destino = respuesta.Para,
                        Pregunta = Datos(muestra, enlace).Pregunta,
                        Huella = huella,
                        EnviadaEl = momento,
                        Caduca = momento.AddDays(EnlaceEncuesta.DIAS_VALIDEZ),
                        Ensayo = true,
                        Usuario = usuario
                    });
                }
                else
                {
                    respuesta.Avisos.Add(clave == null
                        ? "No hay secreto para firmar los enlaces: los botones del ensayo llevan a una página de enlace no válido."
                        : MENSAJE_SIN_TABLAS + " Los botones del ensayo llevan a una página de enlace no válido.");
                }
            }
            catch (Exception ex)
            {
                enlace = ENLACE_DE_MUESTRA;
                respuesta.Avisos.Add("No se ha podido apuntar el envío de ensayo (el motivo está en ELMAH): los botones llevan a una página de enlace no válido.");
                registrarError(new Exception($"{PREFIJO} Ensayo: {ex.Message}", ex));
            }
            DatosCorreoEncuesta datos = Datos(muestra, enlace);
            respuesta.Asunto = "[ENSAYO] " + datos.Asunto;
            respuesta.Pregunta = datos.Pregunta;
            respuesta.Url = EnlaceEncuesta.Url(enlace);
            respuesta.Push = PlantillaPushEncuesta.Generar(datos);
            respuesta.Enviado = MandarCorreo(respuesta.Para, respuesta.Asunto, PlantillaCorreoEncuesta.Generar(datos));
            if (!respuesta.Enviado)
            {
                respuesta.Avisos.Add("El servidor de correo no ha aceptado el ensayo (el motivo está en ELMAH).");
            }
            return respuesta;
        }

        // ------------------------------------------------------------ resultados

        public ResultadosEncuestasDTO Resultados(string empresa, DateTime desde, DateTime hasta)
        {
            IRepositorioEnvioEncuestas repo = repositorio();
            if (!repo.ExistenTablas())
            {
                var vacio = ReglaResultadosEncuestas.Resumir(new List<FilaResultadoEncuesta>(), desde, hasta);
                vacio.Avisos.Add(MENSAJE_SIN_TABLAS);
                return vacio;
            }
            ResultadosEncuestasDTO r = ReglaResultadosEncuestas.Resumir(repo.LeerResultados(empresa, desde, hasta), desde, hasta);
            if (!EnvioEncendido())
            {
                r.Avisos.Add($"El envío está apagado (ParametrosUsuario «(defecto)» {ParametrosEnvioEncuestas.ENVIO} distinto de «1»): no se manda ninguna encuesta a clientes.");
            }
            return r;
        }
    }

    /// <summary>Lo que devuelve la parte pública: el código HTTP y la página.</summary>
    public class PaginaEncuestaResultado
    {
        public HttpStatusCode Estado { get; set; } = HttpStatusCode.OK;
        public string Html { get; set; }
    }

    /// <summary>Los topes de la parte pública (el limitador en memoria del acceso a la app).</summary>
    public static class LimitesEncuestas
    {
        public static readonly LimitadorPeticiones PorIp = new LimitadorPeticiones(60, TimeSpan.FromHours(1));

        internal static void Reiniciar() => PorIp.Reiniciar();
    }

    /// <summary>
    /// NestoAPI#914 E2: la parte PÚBLICA (anónima) de una encuesta: abrir, pulsar una nota, comentar y darse de baja. Nunca devuelve un error
    /// técnico: siempre una página amable. El enlace se comprueba (forma y firma en tiempo constante) antes de ir a la BD.
    /// </summary>
    public class ServicioRespuestaEncuestas
    {
        private const string PREFIJO = "[Encuestas #914 E2]";
        public const string USUARIO_BAJA = "Encuesta";

        private readonly Func<IRepositorioEnvioEncuestas> repositorio;
        private readonly Func<DateTime> ahora;
        private readonly Func<byte[]> secreto;
        private readonly Action<Exception> registrarError;

        public ServicioRespuestaEncuestas(Func<IRepositorioEnvioEncuestas> repositorio = null, Func<DateTime> ahora = null, Func<byte[]> secreto = null,
            Action<Exception> registrarError = null)
        {
            this.repositorio = repositorio ?? (() => RepositorioEnvioEncuestasSql.DesdeConfiguracion());
            this.ahora = ahora ?? (() => DateTime.Now);
            this.secreto = secreto ?? EnlaceEncuesta.Secreto;
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex));
        }

        public PaginaEncuestaResultado Abrir(string enlace, string ip)
            => Con(enlace, ip, (repo, envio, respuesta) => Ok(PaginaEncuesta.Pregunta(envio, respuesta, enlace)));

        /// <summary>Un botón del correo: apunta la nota (o la cambia). Idempotente. Con un navegador automático, solo enseña la pregunta.</summary>
        public PaginaEncuestaResultado Responder(string enlace, string nota, string agente, string ip)
            => Con(enlace, ip, (repo, envio, respuesta) =>
            {
                NotaEncuesta? leida = ReglaNotaEncuesta.Leer(nota);
                if (!leida.HasValue || ReglaAgenteAutomatico.EsAutomatico(agente))
                {
                    return Ok(PaginaEncuesta.Pregunta(envio, respuesta, enlace));
                }
                RespuestaEncuestaGuardada nueva = ReglaRespuestaEncuesta.AplicarNota(respuesta, envio.Id, leida.Value, ahora(), out bool cambia);
                if (cambia)
                {
                    repo.GuardarRespuesta(nueva);
                }
                return Ok(PaginaEncuesta.Gracias(envio, nueva, enlace));
            });

        public PaginaEncuestaResultado Comentar(string enlace, string comentario, string ip)
            => Con(enlace, ip, (repo, envio, respuesta) =>
            {
                if (respuesta == null)
                {
                    return Ok(PaginaEncuesta.ComentarioSinNota(envio, enlace));
                }
                _ = repo.GuardarComentario(envio.Id, ReglaRespuestaEncuesta.LimpiarComentario(comentario), ahora());
                return Ok(PaginaEncuesta.ComentarioGuardado());
            });

        public PaginaEncuestaResultado DarDeBaja(string enlace, string ip)
            => Con(enlace, ip, (repo, envio, respuesta) =>
            {
                if (!envio.Ensayo)
                {
                    repo.DarDeBaja(envio.Empresa, envio.Cliente, $"Desde la encuesta (envío {envio.Id})", USUARIO_BAJA);
                }
                return Ok(PaginaEncuesta.BajaHecha());
            }, permitirCaducado: true);

        private PaginaEncuestaResultado Con(string enlace, string ip, Func<IRepositorioEnvioEncuestas, EnvioEncuestaGuardado, RespuestaEncuestaGuardada,
            PaginaEncuestaResultado> accion, bool permitirCaducado = false)
        {
            if (!LimitesEncuestas.PorIp.Permitir(string.IsNullOrWhiteSpace(ip) ? "?" : ip.Trim()))
            {
                return new PaginaEncuestaResultado { Estado = (HttpStatusCode)429, Html = PaginaEncuesta.Demasiadas() };
            }
            if (!EnlaceEncuesta.Leer(enlace, secreto(), out string huella))
            {
                return new PaginaEncuestaResultado { Estado = HttpStatusCode.NotFound, Html = PaginaEncuesta.NoValido() };
            }
            try
            {
                IRepositorioEnvioEncuestas repo = repositorio();
                EnvioEncuestaGuardado envio = repo.LeerEnvio(huella);
                switch (ReglaRespuestaEncuesta.Estado(envio, ahora()))
                {
                    case EstadoEnlaceEncuesta.NoValido:
                        return new PaginaEncuestaResultado { Estado = HttpStatusCode.NotFound, Html = PaginaEncuesta.NoValido() };
                    case EstadoEnlaceEncuesta.Caducado:
                        if (!permitirCaducado)
                        {
                            return new PaginaEncuestaResultado { Estado = HttpStatusCode.Gone, Html = PaginaEncuesta.Caducado() };
                        }
                        break;
                }
                return accion(repo, envio, repo.LeerRespuesta(envio.Id));
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"{PREFIJO} Página pública de la encuesta: {ex.Message}", ex));
                return new PaginaEncuestaResultado { Estado = HttpStatusCode.ServiceUnavailable, Html = PaginaEncuesta.NoDisponible() };
            }
        }

        private static PaginaEncuestaResultado Ok(string html) => new PaginaEncuestaResultado { Html = html };
    }

    /// <summary>
    /// NestoAPI#914 E2: el job que MANDA las encuestas (laborables a las 10:15, cola «indicadores»). Con el interruptor
    /// <see cref="ParametrosEnvioEncuestas.ENVIO"/> distinto de «1» (nace apagado, sin fila) no hace nada.
    /// </summary>
    public static class EncuestasEnvioJobsService
    {
        public const string ID_JOB = "calidad-encuestas-envio";
        public const string CRON = "15 10 * * 1-5";

        [Queue(IndicadoresStock.IndicadoresStockJobsService.COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static async Task Procesar()
        {
            _ = await new ServicioEnvioEncuestas().EnviarPendientes(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
        }
    }
}
