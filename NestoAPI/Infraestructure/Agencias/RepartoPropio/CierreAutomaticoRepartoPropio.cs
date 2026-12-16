using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Hangfire;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Sugerencia 1701, corte 2 (Carlos 16/12/26): lo que pasa con un envío de la 14 incidentado cuando se resuelve sin que nadie lo cierre.
    /// Va en las respuestas (aditivo) y en el rastro. Null en las respuestas cuando no aplica (otra agencia, no incidentado, apagado…).
    /// </summary>
    public class ResultadoCierreAutomaticoRepartoDTO
    {
        /// <summary>El envío incidentado de la 14 del que se habla.</summary>
        public int Envio { get; set; }
        /// <summary>Ha pasado a Devuelto (4).</summary>
        public bool Cerrado { get; set; }
        /// <summary>El estado con el que queda.</summary>
        public short Estado { get; set; }
        /// <summary><see cref="MotivosCierreAutomatico"/>: por qué se ha intentado (abono, envío nuevo o descarga).</summary>
        public string Motivo { get; set; }
        /// <summary>Con <see cref="MotivosCierreAutomatico.ENVIO_NUEVO"/>: el envío nuevo con el que se enlaza (o se intentó).</summary>
        public int? EnvioNuevo { get; set; }
        /// <summary>Sin cerrar: por qué (BULTOS_SIN_LOCALIZAR, EN_FURGONETA, BULTOS_SIN_COMPROBAR, SUSTITUCION_DUDOSA, DECISION_ABONAR). Null si se cerró.</summary>
        public string Codigo { get; set; }
        /// <summary>Para el usuario, de usted.</summary>
        public string Mensaje { get; set; }
        /// <summary>Cerrado: todos sus bultos con su última lectura. Sin cerrar por los bultos: los que no constan en el almacén.</summary>
        public List<BultoCierreReparto> Bultos { get; set; } = new List<BultoCierreReparto>();
    }

    public static class MotivosCierreAutomatico
    {
        /// <summary>Ha quedado apuntado el abono (o que no procede) de un envío con «Abonar».</summary>
        public const string ABONO = "Abono";
        /// <summary>Se ha tramitado otro envío del mismo pedido que lo sustituye.</summary>
        public const string ENVIO_NUEVO = "EnvioNuevo";
    }

    /// <summary>¿El envío nuevo sustituye al incidentado? Ver <see cref="ReglaCierreAutomaticoRepartoPropio.Sustituye"/>.</summary>
    public enum SustitucionEnvio
    {
        /// <summary>Nada que ver (otra agencia, otro pedido, ya tiene su propio reenvío…): ni se cierra ni se avisa.</summary>
        NoAplica = 0,
        /// <summary>Lleva lo mismo: se cierra si todos sus bultos están en el almacén.</summary>
        Sustituye = 1,
        /// <summary>No se puede saber (otra mercancía, sin dato de pickings): se avisa y no se cierra.</summary>
        NoSeSabe = 2,
        /// <summary>El viejo tiene «Abonar» apuntado: lo cierra el abono, no el envío nuevo. Se avisa.</summary>
        Abonar = 3
    }

    /// <summary>
    /// Sugerencia 1701, corte 2 (Carlos 16/12/26, con su principio: «Mientras no se nos despiste ningún bulto, y tengamos todos localizados y
    /// con trazabilidad completa»). LAS REGLAS, puras, para que un incidentado de la 14 ya resuelto no se quede para siempre en Incidentados:
    /// <list type="bullet">
    /// <item><b>Abono</b>: con «Abonar» apuntado y el abono hecho (o «no procede»), pasa a Devuelto (4) si TODOS sus bultos constan de vuelta en
    /// el almacén (el MISMO núcleo que «Dar por cerrado»: <see cref="ReglaCierreAManoRepartoPropio.Bultos"/> y
    /// <see cref="ReglaCierreAManoRepartoPropio.MotivoNoCerrar"/>). Si falta alguno, no se cierra y se dice cuál; se cierra solo al descargarse
    /// el último.</item>
    /// <item><b>Envío nuevo</b>: un envío posterior del mismo pedido que pasa a Tramitado y que lo sustituye (<see cref="Sustituye"/>) lo cierra
    /// (Devuelto, enlazado como su reenvío) con la misma condición de los bultos. Si no se sabe si lo sustituye, se avisa y no se cierra.</item>
    /// </list>
    /// Devuelto (4) y no «Cerrado a mano» (5): la mercancía ha vuelto de verdad (es lo que dice el 4) y nadie lo ha cerrado a mano.
    /// </summary>
    public static class ReglaCierreAutomaticoRepartoPropio
    {
        /// <summary>Interruptor en ParametrosUsuario «(defecto)»: sin fila, encendido; «0» lo apaga (ni cierra ni avisa).</summary>
        public const string PARAMETRO = "RepartoPropio.CierreAutomaticoDevueltos";
        public const string CODIGO_SUSTITUCION_DUDOSA = "SUSTITUCION_DUDOSA";
        public const string CODIGO_DECISION_ABONAR = "DECISION_ABONAR";
        /// <summary>DetalleEstado (varchar 100) del que se cierra solo.</summary>
        public const string DETALLE_DEVUELTO = "Devuelto: sus bultos están de vuelta en el almacén (reparto propio)";
        /// <summary>El Campo de la línea del envío nuevo que lo enlaza con el viejo (ValorAnterior = el viejo).</summary>
        public const string CAMPO_SUSTITUYE = "Sustituye";
        public const int LARGO_USUARIO = 50;

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <summary>Sin fila (null o vacío): encendido. «0», «no», «false» o «apagado»: apagado.</summary>
        public static bool Encendido(string valor)
        {
            string v = valor?.Trim().ToLowerInvariant();
            return string.IsNullOrEmpty(v) || !(v == "0" || v == "no" || v == "false" || v == "apagado");
        }

        public static bool EsIncidentadoRepartoPropio(EnviosAgencia envio)
            => envio != null && envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO && envio.Estado == Constantes.Agencias.ESTADO_INCIDENTADO;

        /// <summary>¿El abono apuntado cierra el envío? Con «Abonar» y consta el abono hecho o que no procede (lo mismo que deja Devueltos «Resuelto»).</summary>
        public static bool AplicaPorAbono(DecisionDevueltoCierre decision)
            => decision != null && decision.Decision?.Trim() == DecisionesReenvio.ABONAR && decision.ConstanciaAbonos && decision.AbonoResuelto;

        /// <summary>¿Puede el envío <paramref name="nuevo"/> sustituir al <paramref name="viejo"/>? Mismo pedido y empresa, posterior, y el viejo incidentado de la 14.</summary>
        public static bool EsCandidato(EnviosAgencia viejo, EnviosAgencia nuevo)
            => EsIncidentadoRepartoPropio(viejo) && nuevo != null
               && viejo.Numero != nuevo.Numero && viejo.Numero < nuevo.Numero
               && nuevo.Pedido.HasValue && nuevo.Pedido.Value > 0 && viejo.Pedido == nuevo.Pedido
               && string.Equals(viejo.Empresa?.Trim(), nuevo.Empresa?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// ¿El envío nuevo sustituye al incidentado? En este orden:
        /// <list type="number">
        /// <item>Es su reenvío («Reenviar» con ese envío nuevo): sí.</item>
        /// <item>Ya tiene otro reenvío, o la agencia lo entregó: no aplica (sin aviso).</item>
        /// <item>Tiene «Abonar»: lo cierra el abono (aviso).</item>
        /// <item>Por los pickings (EnviosAgenciaPickings): sustituye solo si los dos tienen dato y llevan EXACTAMENTE los mismos pickings. Los
        /// pickings de un envío nuevo son los de todas las líneas del pedido en curso o en albarán (de más, nunca de menos): con alguno más,
        /// puede llevar otra mercancía del pedido, y con alguno menos, solo una parte; sin dato, no se sabe. En esos casos se avisa y no se cierra.</item>
        /// </list>
        /// </summary>
        public static (SustitucionEnvio Tipo, string Motivo) Sustituye(EnviosAgencia viejo, EnviosAgencia nuevo, RegistroReenvioEnvio decision,
            IEnumerable<int> pickingsViejo, IEnumerable<int> pickingsNuevo)
        {
            if (!EsCandidato(viejo, nuevo))
            {
                return (SustitucionEnvio.NoAplica, null);
            }
            string d = decision?.Decision?.Trim();
            if (d == DecisionesReenvio.REENVIAR)
            {
                return decision.EnvioNuevo == nuevo.Numero
                    ? (SustitucionEnvio.Sustituye, $"es el reenvío que se pidió para el {viejo.Numero}")
                    : (SustitucionEnvio.NoAplica, null);
            }
            if (d == DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA)
            {
                return (SustitucionEnvio.NoAplica, null);
            }
            if (d == DecisionesReenvio.ABONAR)
            {
                return (SustitucionEnvio.Abonar, "tiene apuntado «Abonar»");
            }
            List<int> pv = Pickings(pickingsViejo);
            List<int> pn = Pickings(pickingsNuevo);
            if (pv.Count == 0)
            {
                return (SustitucionEnvio.NoSeSabe, $"no consta qué picking llevaba el envío {viejo.Numero}");
            }
            if (pn.Count == 0)
            {
                return (SustitucionEnvio.NoSeSabe, $"no consta qué picking lleva el envío {nuevo.Numero}");
            }
            if (pv.SequenceEqual(pn))
            {
                return (SustitucionEnvio.Sustituye, pv.Count == 1 ? $"lleva el mismo picking ({pv[0]})" : $"lleva los mismos pickings ({string.Join(", ", pv)})");
            }
            return (SustitucionEnvio.NoSeSabe, $"el envío {nuevo.Numero} lleva {TextoPickings(pn)} y el {viejo.Numero} llevaba {TextoPickings(pv)}: " +
                "puede ser otra mercancía del pedido o solo una parte");
        }

        private static List<int> Pickings(IEnumerable<int> pickings)
            => (pickings ?? Enumerable.Empty<int>()).Where(p => p > ReglasPickingsEnvio.SIN_MERCANCIA).Distinct().OrderBy(p => p).ToList();

        private static string TextoPickings(IReadOnlyList<int> p) => p.Count == 1 ? $"el picking {p[0]}" : $"los pickings {string.Join(", ", p)}";

        private static string SusBultos(int n) => n == 1 ? "su bulto está" : $"sus {n} bultos están";

        // ------------------------------------------------------------------ mensajes

        public static string MensajeCerradoPorAbono(int envio, int bultos)
            => $"El envío {envio} pasa a devuelto: consta el abono y {SusBultos(bultos)} de vuelta en el almacén.";

        public static string MensajeCerradoPorEnvioNuevo(int viejo, int nuevo, int bultos)
            => $"El envío {viejo} del mismo pedido, que estaba incidentado, pasa a devuelto y queda enlazado con el envío {nuevo}: " +
               $"{SusBultos(bultos)} de vuelta en el almacén.";

        /// <summary>
        /// Por qué no se cierra por los bultos (furgoneta, sin localizar o sin poder comprobarlo). <paramref name="porEnvioNuevo"/>: el envío
        /// nuevo con el que se intentó (null por el abono).
        /// </summary>
        public static string MensajeNoCerrado(int envio, int? porEnvioNuevo, string codigo, IReadOnlyList<BultoCierreReparto> bultos)
        {
            string inicio = porEnvioNuevo.HasValue
                ? $"El envío {envio} del mismo pedido sigue incidentado y no se ha enlazado con el envío {porEnvioNuevo.Value}: "
                : $"El envío {envio} sigue incidentado aunque conste el abono: ";
            string despues = porEnvioNuevo.HasValue
                ? "Se dará por devuelto solo cuando todos sus bultos se descarguen en el almacén."
                : "Se dará por devuelto solo cuando se descargue en el almacén el último de sus bultos.";
            switch (codigo)
            {
                case CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA:
                    BultosEnFurgoneta furgoneta = ReglaCierreAManoRepartoPropio.EnFurgoneta(bultos);
                    string quien = string.IsNullOrWhiteSpace(furgoneta?.Repartidor) ? "un repartidor" : furgoneta.Repartidor;
                    return inicio + $"lo lleva {quien} en la furgoneta ({string.Join(", ", furgoneta?.Codigos ?? new List<string>())}). " + despues;
                case ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR:
                    List<BultoCierreReparto> faltan = ReglaCierreAManoRepartoPropio.SinLocalizar(bultos);
                    string lista = string.Join("; ", faltan.Take(10).Select(b => $"{b.Codigo} ({b.Texto})")) +
                        (faltan.Count > 10 ? $" y {faltan.Count - 10} más" : string.Empty);
                    return inicio + (faltan.Count == 1 ? "falta por localizar el bulto " : "faltan por localizar los bultos ") + lista + ". " + despues +
                        " Si alguno no aparece, avise a Almacén.";
                default:
                    return inicio + "no se ha podido comprobar dónde están sus bultos. Si sigue así, dé por cerrado el envío en Agencias › Incidentados " +
                        "cuando sus bultos estén en el almacén.";
            }
        }

        public static string MensajeSustitucionDudosa(int viejo, int nuevo, string motivo)
            => $"El envío {viejo} del mismo pedido sigue incidentado: no se sabe si el envío {nuevo} lo sustituye ({motivo}). Si lo sustituye, " +
               "dé por cerrado el envío " + viejo + " en Agencias › Incidentados; si lleva otra cosa, no hay que hacer nada.";

        public static string MensajeDecisionAbonar(int viejo, int nuevo)
            => $"El envío {viejo} del mismo pedido sigue incidentado con «Abonar» apuntado: se dará por devuelto al apuntar su abono, no con el envío {nuevo}.";

        // ------------------------------------------------------------------ trazabilidad

        /// <summary>
        /// Pasa el envío a Devuelto (4) y devuelve sus filas de EnviosHistoria: Estado y DetalleEstado (valor anterior, como siempre) y la
        /// línea «Bultos» con cada bulto, quién y cuándo lo dejó en el almacén, y por qué se ha cerrado solo.
        /// </summary>
        public static List<EnvioHistoria> Aplicar(EnviosAgencia envio, IReadOnlyList<BultoCierreReparto> bultos, string porQue, string usuario, DateTime momento)
        {
            string quien = Usuario(usuario);
            string observaciones = $"Devuelto sin cerrarlo nadie a mano (sugerencia 1701): {porQue}";
            var historia = new List<EnvioHistoria>
            {
                Fila(envio.Numero, "Estado", envio.Estado.ToString(CultureInfo.InvariantCulture), observaciones, quien, momento),
                Fila(envio.Numero, "DetalleEstado", envio.DetalleEstado?.Trim() ?? string.Empty, observaciones, quien, momento),
                Fila(envio.Numero, ReglaCierreAManoRepartoPropio.CAMPO_HISTORIA, envio.Bultos.ToString(CultureInfo.InvariantCulture),
                    $"Reparto propio: dado por devuelto ({porQue}) con {(bultos.Count == 1 ? "su bulto" : $"sus {bultos.Count} bultos")} de vuelta en el almacén. " +
                    string.Join("; ", bultos.OrderBy(b => b.Bulto).Select(b => $"{b.Codigo}: {b.Texto}")) + ".", quien, momento)
            };
            envio.Estado = Constantes.Agencias.ESTADO_DEVUELTO;
            envio.DetalleEstado = DETALLE_DEVUELTO;
            envio.Usuario = quien;
            envio.FechaModificacion = momento;
            return historia;
        }

        /// <summary>La línea en el envío nuevo que dice a cuál sustituye (ValorAnterior = el viejo).</summary>
        public static EnvioHistoria HistoriaSustituye(int nuevo, int viejo, string porQue, string usuario, DateTime momento)
            => Fila(nuevo, CAMPO_SUSTITUYE, viejo.ToString(CultureInfo.InvariantCulture),
                $"Sustituye al envío {viejo} del reparto propio, que estaba incidentado ({porQue}): queda devuelto con sus bultos en el almacén.",
                Usuario(usuario), momento);

        /// <summary>La línea en el viejo cuando un envío nuevo NO lo ha cerrado (para que se sepa por qué sigue ahí).</summary>
        public static EnvioHistoria HistoriaNoCerrado(int viejo, int nuevo, string mensaje, string usuario, DateTime momento)
            => Fila(viejo, "Nota", nuevo.ToString(CultureInfo.InvariantCulture), mensaje, Usuario(usuario), momento);

        public static string Usuario(string usuario)
        {
            string u = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return u.Length <= LARGO_USUARIO ? u : u.Substring(0, LARGO_USUARIO);
        }

        private static EnvioHistoria Fila(int envio, string campo, string valorAnterior, string observaciones, string usuario, DateTime momento)
            => new EnvioHistoria
            {
                NumeroEnvio = envio,
                Campo = campo,
                ValorAnterior = valorAnterior.Length <= 50 ? valorAnterior : valorAnterior.Substring(0, 50),
                Observaciones = observaciones,
                Usuario = usuario,
                FechaModificacion = momento
            };

        /// <summary>«(el envío 252100 pasa a devuelto…)»: para añadir al Mensaje de las respuestas que ya existen.</summary>
        public static string AnadirAlMensaje(string mensaje, IEnumerable<ResultadoCierreAutomaticoRepartoDTO> cierres)
        {
            List<string> textos = (cierres ?? Enumerable.Empty<ResultadoCierreAutomaticoRepartoDTO>())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Mensaje)).Select(c => c.Mensaje.Trim()).ToList();
            if (textos.Count == 0)
            {
                return mensaje;
            }
            return string.IsNullOrWhiteSpace(mensaje) ? string.Join(" ", textos) : mensaje.TrimEnd() + " " + string.Join(" ", textos);
        }
    }

    /// <summary>Lo que lee y escribe el cierre automático, además de lo del cierre a mano. Sustituible en los tests.</summary>
    public interface IDatosCierreAutomaticoReparto : IDatosCierreAManoReparto
    {
        /// <summary>El interruptor <see cref="ReglaCierreAutomaticoRepartoPropio.PARAMETRO"/>. Lanza si no se puede leer.</summary>
        Task<string> LeerInterruptor();
        /// <summary>El envío, seguido (se cambia y se guarda con <see cref="IDatosCierreAManoReparto.Guardar"/>). Null si no existe.</summary>
        Task<EnviosAgencia> LeerEnvio(int numero);
        /// <summary>Los incidentados de la 14 del mismo pedido y empresa, anteriores al envío (sin seguir).</summary>
        Task<List<EnviosAgencia>> IncidentadosAnteriores(string empresa, int pedido, int antesDe);
        /// <summary>Los envíos del mismo pedido y empresa posteriores a <paramref name="despuesDe"/> que ya han salido (Tramitado o más, no devueltos).</summary>
        Task<List<EnviosAgencia>> EnviosPosterioresSalidos(string empresa, int pedido, int despuesDe);
        /// <summary>La fila de EnviosAgenciaReenvios del envío (null si no tiene o falta la tabla).</summary>
        Task<RegistroReenvioEnvio> LeerReenvio(int envioOrigen);
        /// <summary>Los pickings de cada envío (sin la tabla o si falla: vacío = sin dato).</summary>
        Task<Dictionary<int, List<int>>> LeerPickings(IEnumerable<int> envios);
        /// <summary>
        /// En la transacción: la fila «Reenviar» con el envío nuevo si el viejo no tenía decisión (así sale «Resuelto» en Devueltos y nadie lo
        /// vuelve a reenviar) y la marca «ha vuelto» (Como «Lectura»: sus bultos se leyeron al descargarlos). Cada una solo si está su tabla.
        /// </summary>
        Task ApuntarSustitucion(int viejo, int nuevo, string usuario, string observaciones);
        /// <summary>En la transacción: la marca «ha vuelto» del envío si no la tiene (con su tabla). True si la ha puesto.</summary>
        Task<bool> MarcarHaVuelto(int envio, string codigo, string usuario);
    }

    public class DatosCierreAutomaticoRepartoSql : DatosCierreAManoRepartoSql, IDatosCierreAutomaticoReparto
    {
        public DatosCierreAutomaticoRepartoSql(NVEntities db) : base(db, "Dar por devuelto el envío {0} del reparto propio (sugerencia 1701)")
        {
        }

        public Task<string> LeerInterruptor()
            => Task.FromResult(new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, ReglaCierreAutomaticoRepartoPropio.PARAMETRO));

        public async Task<EnviosAgencia> LeerEnvio(int numero)
        {
            // Si el contexto ya lo sigue, una consulta no pisaría sus valores con los de la BD: se recarga (bajo el bloqueo, lo de ahora).
            EnviosAgencia local = db.EnviosAgencias.Local.FirstOrDefault(e => e.Numero == numero);
            if (local != null)
            {
                await db.Entry(local).ReloadAsync().ConfigureAwait(false);
                return local;
            }
            return (await db.EnviosAgencias.Where(e => e.Numero == numero).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
        }

        public Task<List<EnviosAgencia>> IncidentadosAnteriores(string empresa, int pedido, int antesDe)
        {
            string emp = empresa?.Trim();
            int agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            short incidentado = Constantes.Agencias.ESTADO_INCIDENTADO;
            return db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Pedido == pedido && e.Empresa == emp && e.Agencia == agencia && e.Estado == incidentado && e.Numero < antesDe)
                .OrderBy(e => e.Numero)
                .ToListAsync();
        }

        public Task<List<EnviosAgencia>> EnviosPosterioresSalidos(string empresa, int pedido, int despuesDe)
        {
            string emp = empresa?.Trim();
            short tramitado = Constantes.Agencias.ESTADO_TRAMITADO;
            short devuelto = Constantes.Agencias.ESTADO_DEVUELTO;
            return db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Pedido == pedido && e.Empresa == emp && e.Numero > despuesDe && e.Estado >= tramitado && e.Estado != devuelto)
                .OrderBy(e => e.Numero)
                .ToListAsync();
        }

        public Task<RegistroReenvioEnvio> LeerReenvio(int envioOrigen) => new RepositorioReenviosEnvio(db).LeerAsync(envioOrigen);

        public Task<Dictionary<int, List<int>>> LeerPickings(IEnumerable<int> envios) => new RepositorioPickingsEnvio(db).LeerAsync(envios);

        public async Task ApuntarSustitucion(int viejo, int nuevo, string usuario, string observaciones)
        {
            var reenvios = new RepositorioReenviosEnvio(db);
            if (reenvios.TablaDisponible())
            {
                // IF NOT EXISTS: si ya tenía su fila (p. ej. «Reenviar» con este mismo envío), se queda como está.
                _ = await reenvios.InsertarAsync(new RegistroReenvioEnvio
                {
                    EnvioOrigen = viejo,
                    Decision = DecisionesReenvio.REENVIAR,
                    EnvioNuevo = nuevo,
                    Observaciones = observaciones,
                    Usuario = usuario
                }).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Sin BEGIN/ROLLBACK propios (va dentro de la transacción del bloqueo: el ROLLBACK de <see cref="RepositorioEnviosHaVuelto.MarcarAsync"/>
        /// desharía también lo de fuera). La línea de la historia la añade quien llama.
        /// </summary>
        internal const string SQL_MARCAR_HA_VUELTO =
            "IF NOT EXISTS (SELECT 1 FROM dbo." + RepositorioEnviosHaVuelto.TABLA + " WITH (UPDLOCK, HOLDLOCK) WHERE Envio = @p0) " +
            "INSERT INTO dbo." + RepositorioEnviosHaVuelto.TABLA + " (Envio, Fecha, Usuario, Como, Codigo) VALUES (@p0, GETDATE(), @p1, @p2, @p3)";

        public async Task<bool> MarcarHaVuelto(int envio, string codigo, string usuario)
        {
            if (!ColumnasOpcionales.ExisteTabla(db, RepositorioEnviosHaVuelto.TABLA))
            {
                return false;
            }
            int filas = await db.Database.ExecuteSqlCommandAsync(SQL_MARCAR_HA_VUELTO, envio, ReglaCierreAutomaticoRepartoPropio.Usuario(usuario),
                ComoHaVuelto.LECTURA, string.IsNullOrWhiteSpace(codigo) ? (object)DBNull.Value : codigo.Trim()).ConfigureAwait(false);
            return filas > 0;
        }
    }

    /// <summary>
    /// Sugerencia 1701, corte 2: el cierre automático de los incidentados de la 14 ya resueltos. Cada envío bajo SU bloqueo
    /// (<see cref="BloqueoEnvioRepartoPropio"/>, el mismo que «Dar por cerrado» y «Cargar furgoneta») y en UNA transacción: vuelve a mirar el
    /// estado, lee sus bultos y decide con LA regla de «Dar por cerrado». Nunca lanza: un fallo va a ELMAH y el envío se queda como estaba
    /// (no se cierra), sin tirar el abono, la descarga ni la tramitación que lo han llamado.
    /// </summary>
    public class ServicioCierreAutomaticoRepartoPropio
    {
        public const string PREFIJO = "[Reparto propio, sugerencia 1701]";

        private readonly IDatosCierreAutomaticoReparto datos;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime> ahora;

        public ServicioCierreAutomaticoRepartoPropio(IDatosCierreAutomaticoReparto datos, Action<Exception> registrar = null, Func<DateTime> ahora = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex));
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Con su propio contexto (no mezcla nada con el de quien llama). Nunca lanza.</summary>
        public static async Task<ResultadoCierreAutomaticoRepartoDTO> TrasAbonoConContextoPropio(int envio, string usuario)
        {
            try
            {
                using (var db = new NVEntities())
                {
                    return await new ServicioCierreAutomaticoRepartoPropio(new DatosCierreAutomaticoRepartoSql(db)).TrasAbono(envio, usuario).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} Envío {envio}: no se ha podido mirar si el abono lo cierra: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>Con su propio contexto. Nunca lanza.</summary>
        public static async Task<List<ResultadoCierreAutomaticoRepartoDTO>> TrasTramitarConContextoPropio(int envioNuevo, string usuario)
        {
            try
            {
                using (var db = new NVEntities())
                {
                    return await new ServicioCierreAutomaticoRepartoPropio(new DatosCierreAutomaticoRepartoSql(db)).TrasTramitar(envioNuevo, usuario).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} Envío {envioNuevo}: no se ha podido mirar si sustituye a un incidentado del reparto propio: {ex.Message}", ex));
                return new List<ResultadoCierreAutomaticoRepartoDTO>();
            }
        }

        /// <summary>Punto de entrada de Hangfire tras descargar bultos de un envío. Sin reintentos (el siguiente intento es la siguiente descarga).</summary>
        [AutomaticRetry(Attempts = 0)]
        public static async Task TrasDescargaJob(int envio, string usuario)
        {
            try
            {
                using (var db = new NVEntities())
                {
                    _ = await new ServicioCierreAutomaticoRepartoPropio(new DatosCierreAutomaticoRepartoSql(db)).TrasDescarga(envio, usuario).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} Envío {envio}: no se ha podido mirar si la descarga lo cierra: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Encola <see cref="TrasDescargaJob"/> por cada envío RP de los códigos descargados (lo diferido, por Hangfire: no frena Ariadna). Nunca lanza.
        /// </summary>
        public static void EncolarTrasDescarga(IEnumerable<string> codigos, string usuario)
        {
            foreach (int envio in EnviosDeCodigos(codigos))
            {
                try
                {
                    _ = BackgroundJob.Enqueue(() => TrasDescargaJob(envio, usuario));
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"{PREFIJO} No se ha podido encolar la comprobación del envío {envio} tras la descarga: {ex.Message}", ex));
                }
            }
        }

        /// <summary>Los envíos de los bultos RP{envío}-{n} (los demás códigos no son de un envío de agencia). Pura.</summary>
        public static List<int> EnviosDeCodigos(IEnumerable<string> codigos)
            => (codigos ?? Enumerable.Empty<string>())
                .Select(CodigoBultoFurgoneta.Leer)
                .Where(c => c != null && c.TipoCodigo == CodigoBultoFurgoneta.RP && c.EnvioId.HasValue && c.EnvioId.Value > 0)
                .Select(c => c.EnvioId.Value)
                .Distinct().OrderBy(e => e).ToList();

        // ------------------------------------------------------------------ casos

        /// <summary>
        /// Mejora 1: tras apuntar el abono (o «no procede») de un envío. Null si no aplica (no es un incidentado de la 14 con «Abonar»
        /// resuelto, o está apagado). Nunca lanza.
        /// </summary>
        public async Task<ResultadoCierreAutomaticoRepartoDTO> TrasAbono(int envio, string usuario)
        {
            try
            {
                if (!await Encendido().ConfigureAwait(false))
                {
                    return null;
                }
                return await datos.EnBloqueo(envio, () => CerrarPorAbonoBajoBloqueo(envio, usuario)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} Envío {envio}: el abono no lo ha cerrado (sigue incidentado) porque ha fallado la comprobación: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// Mejora 2: un envío que acaba de pasar a Tramitado. Para cada incidentado de la 14 anterior del mismo pedido, lo cierra si este lo
        /// sustituye y todos sus bultos están en el almacén; si no, el aviso. Vacía si no hay ninguno. Nunca lanza.
        /// </summary>
        public async Task<List<ResultadoCierreAutomaticoRepartoDTO>> TrasTramitar(int envioNuevo, string usuario)
        {
            var resultado = new List<ResultadoCierreAutomaticoRepartoDTO>();
            try
            {
                EnviosAgencia nuevo = await datos.LeerEnvio(envioNuevo).ConfigureAwait(false);
                if (nuevo == null || !nuevo.Pedido.HasValue || nuevo.Pedido.Value <= 0 || nuevo.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
                {
                    return resultado;
                }
                List<EnviosAgencia> viejos = await datos.IncidentadosAnteriores(nuevo.Empresa, nuevo.Pedido.Value, nuevo.Numero).ConfigureAwait(false)
                    ?? new List<EnviosAgencia>();
                if (viejos.Count == 0 || !await Encendido().ConfigureAwait(false))
                {
                    return resultado;
                }
                foreach (EnviosAgencia viejo in viejos)
                {
                    ResultadoCierreAutomaticoRepartoDTO r = await SustituirSeguro(viejo.Numero, nuevo, usuario, true).ConfigureAwait(false);
                    if (r != null)
                    {
                        resultado.Add(r);
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} Envío {envioNuevo}: no se ha podido mirar si sustituye a un incidentado del reparto propio: {ex.Message}", ex));
            }
            return resultado;
        }

        /// <summary>
        /// Al descargar bultos de un envío: si ya consta su abono, o si ya salió otro envío del pedido que lo sustituye, se cierra ahora que
        /// han vuelto sus bultos. Null si no aplica. Nunca lanza.
        /// </summary>
        public async Task<ResultadoCierreAutomaticoRepartoDTO> TrasDescarga(int envio, string usuario)
        {
            try
            {
                EnviosAgencia viejo = await datos.LeerEnvio(envio).ConfigureAwait(false);
                if (!ReglaCierreAutomaticoRepartoPropio.EsIncidentadoRepartoPropio(viejo) || !await Encendido().ConfigureAwait(false))
                {
                    return null;
                }
                ResultadoCierreAutomaticoRepartoDTO porAbono = await datos.EnBloqueo(envio, () => CerrarPorAbonoBajoBloqueo(envio, usuario)).ConfigureAwait(false);
                if (porAbono != null || !viejo.Pedido.HasValue || viejo.Pedido.Value <= 0)
                {
                    return porAbono;
                }
                List<EnviosAgencia> posteriores = await datos.EnviosPosterioresSalidos(viejo.Empresa, viejo.Pedido.Value, viejo.Numero).ConfigureAwait(false)
                    ?? new List<EnviosAgencia>();
                foreach (EnviosAgencia nuevo in posteriores)
                {
                    ResultadoCierreAutomaticoRepartoDTO r = await SustituirSeguro(envio, nuevo, usuario, false).ConfigureAwait(false);
                    if (r?.Cerrado == true)
                    {
                        return r;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} Envío {envio}: no se ha podido mirar si la descarga lo cierra (sigue incidentado): {ex.Message}", ex));
                return null;
            }
        }

        // ------------------------------------------------------------------ bajo el bloqueo

        private async Task<bool> Encendido()
        {
            try
            {
                return ReglaCierreAutomaticoRepartoPropio.Encendido(await datos.LeerInterruptor().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                // Sin saber si está encendido, no se cierra nada (lo prudente).
                registrar(new Exception($"{PREFIJO} No se ha podido leer el interruptor {ReglaCierreAutomaticoRepartoPropio.PARAMETRO}: no se cierra nada solo. {ex.Message}", ex));
                return false;
            }
        }

        private async Task<ResultadoCierreAutomaticoRepartoDTO> CerrarPorAbonoBajoBloqueo(int numero, string usuario)
        {
            short? estado = await datos.LeerEstado(numero).ConfigureAwait(false);
            if (estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return null;
            }
            EnviosAgencia envio = await datos.LeerEnvio(numero).ConfigureAwait(false);
            if (!ReglaCierreAutomaticoRepartoPropio.EsIncidentadoRepartoPropio(envio))
            {
                return null;
            }
            DecisionDevueltoCierre decision;
            try
            {
                decision = await datos.LeerDecision(numero).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} Envío {numero}: no se ha podido leer su decisión de Devueltos; no se cierra. {ex.Message}", ex));
                return null;
            }
            if (!ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(decision))
            {
                return null;
            }
            (List<BultoCierreReparto> Bultos, string Codigo) evaluacion = await EvaluarBultos(envio).ConfigureAwait(false);
            if (evaluacion.Codigo == CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO)
            {
                return null; // nota de recogida o de cobro: siguen sus caminos
            }
            if (evaluacion.Codigo != null)
            {
                return NoCerrado(numero, MotivosCierreAutomatico.ABONO, null, evaluacion.Codigo, evaluacion.Bultos);
            }
            DateTime momento = ahora();
            string ultimo = evaluacion.Bultos.OrderBy(b => b.Bulto).LastOrDefault()?.Codigo;
            List<EnvioHistoria> historia = ReglaCierreAutomaticoRepartoPropio.Aplicar(envio, evaluacion.Bultos, "consta el abono", usuario, momento);
            await MarcarHaVuelto(numero, ultimo, usuario, momento, historia).ConfigureAwait(false);
            await datos.Guardar(envio, historia).ConfigureAwait(false);
            return new ResultadoCierreAutomaticoRepartoDTO
            {
                Envio = numero,
                Cerrado = true,
                Estado = Constantes.Agencias.ESTADO_DEVUELTO,
                Motivo = MotivosCierreAutomatico.ABONO,
                Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeCerradoPorAbono(numero, evaluacion.Bultos.Count),
                Bultos = evaluacion.Bultos
            };
        }

        private async Task<ResultadoCierreAutomaticoRepartoDTO> SustituirSeguro(int viejo, EnviosAgencia nuevo, string usuario, bool apuntarSiNoSeCierra)
        {
            try
            {
                return await datos.EnBloqueo(viejo, () => SustituirBajoBloqueo(viejo, nuevo, usuario, apuntarSiNoSeCierra)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} Envío {viejo}: no se ha podido mirar si el envío {nuevo.Numero} lo sustituye (sigue incidentado): {ex.Message}", ex));
                return new ResultadoCierreAutomaticoRepartoDTO
                {
                    Envio = viejo,
                    Estado = Constantes.Agencias.ESTADO_INCIDENTADO,
                    Motivo = MotivosCierreAutomatico.ENVIO_NUEVO,
                    EnvioNuevo = nuevo.Numero,
                    Codigo = ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR,
                    Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeNoCerrado(viejo, nuevo.Numero, ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, null)
                };
            }
        }

        private async Task<ResultadoCierreAutomaticoRepartoDTO> SustituirBajoBloqueo(int numero, EnviosAgencia nuevo, string usuario, bool apuntarSiNoSeCierra)
        {
            short? estado = await datos.LeerEstado(numero).ConfigureAwait(false);
            if (estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return null;
            }
            EnviosAgencia viejo = await datos.LeerEnvio(numero).ConfigureAwait(false);
            if (!ReglaCierreAutomaticoRepartoPropio.EsCandidato(viejo, nuevo))
            {
                return null;
            }
            RegistroReenvioEnvio decision = await datos.LeerReenvio(numero).ConfigureAwait(false);
            Dictionary<int, List<int>> pickings = await datos.LeerPickings(new[] { numero, nuevo.Numero }).ConfigureAwait(false)
                ?? new Dictionary<int, List<int>>();
            (SustitucionEnvio Tipo, string Motivo) sustitucion = ReglaCierreAutomaticoRepartoPropio.Sustituye(viejo, nuevo, decision,
                pickings.TryGetValue(numero, out List<int> pv) ? pv : null, pickings.TryGetValue(nuevo.Numero, out List<int> pn) ? pn : null);
            DateTime momento = ahora();
            ResultadoCierreAutomaticoRepartoDTO aviso;
            switch (sustitucion.Tipo)
            {
                case SustitucionEnvio.NoAplica:
                    return null;
                case SustitucionEnvio.Abonar:
                    // Lo cierra el abono: ni línea en la historia (no hay nada nuevo que contar en el viejo).
                    return new ResultadoCierreAutomaticoRepartoDTO
                    {
                        Envio = numero,
                        Estado = Constantes.Agencias.ESTADO_INCIDENTADO,
                        Motivo = MotivosCierreAutomatico.ENVIO_NUEVO,
                        EnvioNuevo = nuevo.Numero,
                        Codigo = ReglaCierreAutomaticoRepartoPropio.CODIGO_DECISION_ABONAR,
                        Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeDecisionAbonar(numero, nuevo.Numero)
                    };
                case SustitucionEnvio.NoSeSabe:
                    aviso = new ResultadoCierreAutomaticoRepartoDTO
                    {
                        Envio = numero,
                        Estado = Constantes.Agencias.ESTADO_INCIDENTADO,
                        Motivo = MotivosCierreAutomatico.ENVIO_NUEVO,
                        EnvioNuevo = nuevo.Numero,
                        Codigo = ReglaCierreAutomaticoRepartoPropio.CODIGO_SUSTITUCION_DUDOSA,
                        Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeSustitucionDudosa(numero, nuevo.Numero, sustitucion.Motivo)
                    };
                    await ApuntarAviso(viejo, nuevo.Numero, aviso, usuario, momento, apuntarSiNoSeCierra).ConfigureAwait(false);
                    return aviso;
            }

            (List<BultoCierreReparto> Bultos, string Codigo) evaluacion = await EvaluarBultos(viejo).ConfigureAwait(false);
            if (evaluacion.Codigo == CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO)
            {
                return null;
            }
            if (evaluacion.Codigo != null)
            {
                aviso = NoCerrado(numero, MotivosCierreAutomatico.ENVIO_NUEVO, nuevo.Numero, evaluacion.Codigo, evaluacion.Bultos);
                await ApuntarAviso(viejo, nuevo.Numero, aviso, usuario, momento, apuntarSiNoSeCierra).ConfigureAwait(false);
                return aviso;
            }

            string porQue = $"el envío {nuevo.Numero} del mismo pedido lo sustituye: {sustitucion.Motivo}";
            string ultimo = evaluacion.Bultos.OrderBy(b => b.Bulto).LastOrDefault()?.Codigo;
            List<EnvioHistoria> historia = ReglaCierreAutomaticoRepartoPropio.Aplicar(viejo, evaluacion.Bultos, porQue, usuario, momento);
            historia.Add(ReglaCierreAutomaticoRepartoPropio.HistoriaSustituye(nuevo.Numero, numero, sustitucion.Motivo, usuario, momento));
            await datos.ApuntarSustitucion(numero, nuevo.Numero, ReglaCierreAutomaticoRepartoPropio.Usuario(usuario),
                $"Envío nuevo hecho sin «Reenviar» que sustituye al incidentado (sugerencia 1701): {sustitucion.Motivo}").ConfigureAwait(false);
            await MarcarHaVuelto(numero, ultimo, usuario, momento, historia).ConfigureAwait(false);
            await datos.Guardar(viejo, historia).ConfigureAwait(false);
            return new ResultadoCierreAutomaticoRepartoDTO
            {
                Envio = numero,
                Cerrado = true,
                Estado = Constantes.Agencias.ESTADO_DEVUELTO,
                Motivo = MotivosCierreAutomatico.ENVIO_NUEVO,
                EnvioNuevo = nuevo.Numero,
                Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeCerradoPorEnvioNuevo(numero, nuevo.Numero, evaluacion.Bultos.Count),
                Bultos = evaluacion.Bultos
            };
        }

        /// <summary>
        /// Los bultos del envío y, si no se puede cerrar, el código (CIERRE_NO_PERMITIDO para las notas de recogida y cobro, EN_FURGONETA,
        /// BULTOS_SIN_LOCALIZAR o BULTOS_SIN_COMPROBAR si no se puede leer: un fallo al leer = NO se cierra).
        /// </summary>
        private async Task<(List<BultoCierreReparto> Bultos, string Codigo)> EvaluarBultos(EnviosAgencia envio)
        {
            string tipoNota;
            LecturaBultosCierre lectura;
            try
            {
                tipoNota = envio.Pedido.HasValue && envio.Pedido.Value > 0 ? await datos.TipoNota(envio.Pedido.Value).ConfigureAwait(false) : null;
                lectura = await datos.LeerBultos(envio).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{PREFIJO} No se han podido leer los bultos del envío {envio.Numero}: no se cierra. {ex.Message}", ex));
                return (new List<BultoCierreReparto>(), ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR);
            }
            if (lectura == null)
            {
                return (new List<BultoCierreReparto>(), ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR);
            }
            List<BultoCierreReparto> bultos = ReglaCierreAManoRepartoPropio.Bultos(envio.Numero, envio.Bultos, lectura.Historia, lectura.Cargas);
            (string Codigo, string Mensaje)? no = ReglaCierreAManoRepartoPropio.MotivoNoCerrar(envio, tipoNota, bultos, ahora());
            return (bultos, no?.Codigo);
        }

        private static ResultadoCierreAutomaticoRepartoDTO NoCerrado(int envio, string motivo, int? envioNuevo, string codigo, List<BultoCierreReparto> bultos)
            => new ResultadoCierreAutomaticoRepartoDTO
            {
                Envio = envio,
                Estado = Constantes.Agencias.ESTADO_INCIDENTADO,
                Motivo = motivo,
                EnvioNuevo = envioNuevo,
                Codigo = codigo,
                Mensaje = ReglaCierreAutomaticoRepartoPropio.MensajeNoCerrado(envio, envioNuevo, codigo, bultos),
                Bultos = codigo == CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA
                    ? (bultos ?? new List<BultoCierreReparto>()).Where(b => b.Situacion == SituacionesBultoCierre.EN_FURGONETA).ToList()
                    : ReglaCierreAManoRepartoPropio.SinLocalizar(bultos)
            };

        private async Task MarcarHaVuelto(int envio, string codigo, string usuario, DateTime momento, List<EnvioHistoria> historia)
        {
            if (await datos.MarcarHaVuelto(envio, codigo, usuario).ConfigureAwait(false))
            {
                historia.Add(new EnvioHistoria
                {
                    NumeroEnvio = envio,
                    Campo = ReglasHaVuelto.CAMPO_HISTORIA,
                    ValorAnterior = ComoHaVuelto.LECTURA,
                    Observaciones = $"Ha vuelto: sus bultos constan descargados en el almacén (último, {codigo}).",
                    Usuario = ReglaCierreAutomaticoRepartoPropio.Usuario(usuario),
                    FechaModificacion = momento
                });
            }
        }

        /// <summary>Al tramitar (no en la descarga, que se repetiría en cada bulto): una línea en el viejo con por qué sigue incidentado.</summary>
        private async Task ApuntarAviso(EnviosAgencia viejo, int nuevo, ResultadoCierreAutomaticoRepartoDTO aviso, string usuario, DateTime momento, bool apuntar)
        {
            if (!apuntar)
            {
                return;
            }
            await datos.Guardar(viejo, new List<EnvioHistoria>
            {
                ReglaCierreAutomaticoRepartoPropio.HistoriaNoCerrado(viejo.Numero, nuevo, aviso.Mensaje, usuario, momento)
            }).ConfigureAwait(false);
        }
    }
}
