using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Dónde está un bulto RP al ir a dar por cerrado su envío (sugerencia 1701).</summary>
    public static class SituacionesBultoCierre
    {
        /// <summary>Su último movimiento es «Descargado»: está de vuelta en el almacén. El único que deja cerrar.</summary>
        public const string EN_ALMACEN = "EnAlmacen";
        /// <summary>Último Cargado o Recogido, o una carga posterior a su último movimiento: lo lleva un repartidor.</summary>
        public const string EN_FURGONETA = "EnFurgoneta";
        /// <summary>Ni una lectura ni una carga: no consta que saliera ni que volviera.</summary>
        public const string SIN_LECTURAS = "SinLecturas";
        /// <summary>Último «Entregado»: consta en manos del cliente.</summary>
        public const string ENTREGADO = "Entregado";
        /// <summary>Un último movimiento que no dice dónde está.</summary>
        public const string SIN_SITUAR = "SinSituar";
    }

    /// <summary>Un bulto del envío y su última lectura, para el 409 y para la línea de trazabilidad del cierre.</summary>
    public class BultoCierreReparto
    {
        public string Codigo { get; set; }
        public int Bulto { get; set; }
        /// <summary><see cref="SituacionesBultoCierre"/>.</summary>
        public string Situacion { get; set; }
        /// <summary>El tipo de la última lectura (Cargado, Recogido, Entregado, Descargado; «Cargado» también para una carga sin movimiento). Null sin lecturas.</summary>
        public string UltimoMovimiento { get; set; }
        /// <summary>El usuario tal cual (con dominio) de la última lectura.</summary>
        public string Usuario { get; set; }
        /// <summary>«Miguel».</summary>
        public string Repartidor { get; set; }
        /// <summary>La hora (del aparato) de la última lectura.</summary>
        public DateTime? FechaHora { get; set; }
        /// <summary>«descargado en el almacén por Miguel el 27/11/26 a las 18:05», «no tiene ninguna lectura»…</summary>
        public string Texto { get; set; }
    }

    /// <summary>Lo que hace falta leer para decidir: el tipo de nota de la parada, la historia de sus bultos y las cargas.</summary>
    public class LecturaBultosCierre
    {
        public List<MovimientoBultoReparto> Historia { get; set; } = new List<MovimientoBultoReparto>();
        public List<CargaBultoReparto> Cargas { get; set; } = new List<CargaBultoReparto>();
    }

    /// <summary>Lo apuntado en Agencias › Devueltos para el envío (sugerencia 1552 y circuito de devoluciones).</summary>
    public class DecisionDevueltoCierre
    {
        /// <summary>Logística pidió la devolución a origen (EnviosAgenciaVuelve).</summary>
        public bool Vuelve { get; set; }
        /// <summary>Reenviar, Abonar, EntregadoPorLaAgencia o null (sin decidir).</summary>
        public string Decision { get; set; }
        /// <summary>Está la tabla de abonos (sin ella no se sabe si el abono está hecho: no se frena por eso).</summary>
        public bool ConstanciaAbonos { get; set; }
        /// <summary>Consta el abono hecho o que no procede.</summary>
        public bool AbonoResuelto { get; set; }
    }

    /// <summary>
    /// Sugerencia 1701 (Aida, Carlos 16/12/26: «Mientras no se nos despiste ningún bulto, y tengamos todos localizados y con trazabilidad
    /// completa, no veo problema en permitir darlos por cerrado»). En Agencias › Incidentados quedaban para siempre envíos de la 14 ya
    /// resueltos (reenviados con otro envío o abonados) con TODOS sus bultos «Descargado»: «Dar por cerrado» daba siempre CIERRE_NO_PERMITIDO.
    /// LA REGLA, pura: un envío del reparto propio se da por cerrado (Estado 5) solo si
    /// <list type="bullet">
    /// <item>está INCIDENTADO (lo mira <see cref="CierreManualEnvio.Validar"/>, con el motivo obligatorio);</item>
    /// <item>no es la parada de una nota de recogida ni de cobro (siguen sus caminos: <see cref="CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO"/>);</item>
    /// <item>ninguno de sus bultos va en una furgoneta (<see cref="CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA"/>, el 409 de siempre);</item>
    /// <item>TODOS sus bultos RP{envío}-1..Bultos constan de vuelta en el almacén: último movimiento «Descargado». Si alguno no tiene lecturas,
    /// consta entregado o su última lectura no dice dónde está: <see cref="CODIGO_BULTOS_SIN_LOCALIZAR"/> con cuáles y qué hacer.</item>
    /// <item>Si no se puede leer la historia de los bultos (o el tipo de nota): NO se cierra (<see cref="CODIGO_BULTOS_SIN_COMPROBAR"/>). Al
    /// revés que el candado de oficina, que sigue si no puede leer: aquí no se puede perder ningún bulto.</item>
    /// </list>
    /// </summary>
    public static class ReglaCierreAManoRepartoPropio
    {
        public const string CODIGO_BULTOS_SIN_LOCALIZAR = "BULTOS_SIN_LOCALIZAR";
        public const string CODIGO_BULTOS_SIN_COMPROBAR = "BULTOS_SIN_COMPROBAR";
        /// <summary>Hay algo pendiente en Agencias › Devueltos que, cerrado, dejaría de salir allí sin que nadie lo resuelva.</summary>
        public const string CODIGO_DECISION_PENDIENTE = "DECISION_PENDIENTE";
        /// <summary>El Campo de la línea de trazabilidad en EnviosHistoria (como la de la entrega incompleta).</summary>
        public const string CAMPO_HISTORIA = "Bultos";

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <summary>
        /// Cada bulto RP{envío}-1..<paramref name="bultos"/> con su situación, por su último movimiento (<see cref="NucleoFurgoneta.Ultimos"/>) y,
        /// si hay una carga registrada DESPUÉS de ese movimiento (o sin ningún movimiento), en la furgoneta de quien lo cargó: la carga se
        /// apunta antes que su movimiento «Cargado» y así no se escapa ninguna.
        /// </summary>
        public static List<BultoCierreReparto> Bultos(int envio, int bultos, IEnumerable<MovimientoBultoReparto> historia, IEnumerable<CargaBultoReparto> cargas)
        {
            List<MovimientoBultoReparto> movimientos = (historia ?? Enumerable.Empty<MovimientoBultoReparto>())
                .Where(m => m != null && m.TipoCodigo?.Trim() == CodigoBultoFurgoneta.RP && m.EnvioId == envio)
                .ToList();
            List<CargaBultoReparto> suyas = (cargas ?? Enumerable.Empty<CargaBultoReparto>()).Where(c => c != null && c.EnvioId == envio).ToList();
            var lista = new List<BultoCierreReparto>();
            for (int n = 1; n <= Math.Max(bultos, 1); n++)
            {
                string codigo = CodigoBultoFurgoneta.CodigoRp(envio, n);
                MovimientoBultoReparto ultimo = NucleoFurgoneta.Ultimo(movimientos, codigo);
                CargaBultoReparto cargaPosterior = suyas
                    .Where(c => c.Bulto == n && (ultimo == null || c.FechaRegistro > ultimo.FechaRegistro))
                    .OrderBy(c => c.FechaRegistro).ThenBy(c => c.Id)
                    .LastOrDefault();
                lista.Add(cargaPosterior != null && (ultimo == null || !TiposMovimientoBulto.DejaEnFurgoneta(ultimo.Tipo))
                    ? Bulto(codigo, n, TiposMovimientoBulto.CARGADO, cargaPosterior.Usuario, cargaPosterior.FechaHora)
                    : Bulto(codigo, n, ultimo?.Tipo?.Trim(), ultimo?.Usuario, ultimo?.FechaHora));
            }
            return lista;
        }

        private static BultoCierreReparto Bulto(string codigo, int n, string tipo, string usuario, DateTime? cuando)
        {
            var bulto = new BultoCierreReparto
            {
                Codigo = codigo,
                Bulto = n,
                UltimoMovimiento = tipo,
                Usuario = usuario?.Trim(),
                Repartidor = ServicioRepartoPropio.NombreRepartidor(usuario),
                FechaHora = cuando,
                Situacion = tipo == null ? SituacionesBultoCierre.SIN_LECTURAS
                    : tipo == TiposMovimientoBulto.DESCARGADO ? SituacionesBultoCierre.EN_ALMACEN
                    : TiposMovimientoBulto.DejaEnFurgoneta(tipo) ? SituacionesBultoCierre.EN_FURGONETA
                    : tipo == TiposMovimientoBulto.ENTREGADO ? SituacionesBultoCierre.ENTREGADO
                    : SituacionesBultoCierre.SIN_SITUAR
            };
            bulto.Texto = Texto(bulto);
            return bulto;
        }

        /// <summary>«el 27/11/26 a las 18:05».</summary>
        public static string Cuando(DateTime? cuando)
            => cuando.HasValue ? "el " + cuando.Value.ToString("dd/MM/yy", ES) + " a las " + cuando.Value.ToString("H:mm", ES) : "sin hora";

        private static string Quien(BultoCierreReparto b) => string.IsNullOrWhiteSpace(b.Repartidor) ? "alguien" : b.Repartidor;

        private static string Texto(BultoCierreReparto b)
        {
            switch (b.Situacion)
            {
                case SituacionesBultoCierre.EN_ALMACEN:
                    return $"descargado en el almacén por {Quien(b)} {Cuando(b.FechaHora)}";
                case SituacionesBultoCierre.EN_FURGONETA:
                    return $"en la furgoneta de {Quien(b)} desde {Cuando(b.FechaHora)}";
                case SituacionesBultoCierre.SIN_LECTURAS:
                    return "no tiene ninguna lectura: no consta que saliera ni que volviera";
                case SituacionesBultoCierre.ENTREGADO:
                    return $"consta entregado al cliente ({Quien(b)}, {Cuando(b.FechaHora)})";
                default:
                    return $"su última lectura («{b.UltimoMovimiento}», {Quien(b)}, {Cuando(b.FechaHora)}) no dice dónde está";
            }
        }

        /// <summary>Los que van en una furgoneta, como el candado (quién y desde cuándo el primero). Null si ninguno.</summary>
        public static BultosEnFurgoneta EnFurgoneta(IEnumerable<BultoCierreReparto> bultos)
        {
            List<BultoCierreReparto> encima = (bultos ?? Enumerable.Empty<BultoCierreReparto>())
                .Where(b => b.Situacion == SituacionesBultoCierre.EN_FURGONETA)
                .OrderBy(b => b.FechaHora ?? DateTime.MaxValue).ThenBy(b => b.Bulto)
                .ToList();
            if (encima.Count == 0)
            {
                return null;
            }
            return new BultosEnFurgoneta
            {
                Usuario = encima[0].Usuario,
                Repartidor = encima[0].Repartidor,
                Desde = encima[0].FechaHora ?? DateTime.MinValue,
                Codigos = encima.Select(b => b.Codigo).ToList()
            };
        }

        /// <summary>
        /// Null si se puede dar por cerrado; si no, (código del 409, mensaje de usted). <paramref name="tipoNota"/>: el de la nota de la
        /// parada (null si el envío no es de una nota). El estado y el motivo ya los ha mirado <see cref="CierreManualEnvio.Validar"/>.
        /// </summary>
        public static (string Codigo, string Mensaje)? MotivoNoCerrar(EnviosAgencia envio, string tipoNota, IReadOnlyList<BultoCierreReparto> bultos, DateTime ahora)
        {
            switch (TiposNotaEntrega.Normalizar(tipoNota))
            {
                case TiposNotaEntrega.RECOGIDA:
                    return (CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO, MensajeRecogida(envio));
                case TiposNotaEntrega.COBRO:
                    return (CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO, MensajeCobro(envio));
            }
            BultosEnFurgoneta furgoneta = EnFurgoneta(bultos);
            if (furgoneta != null)
            {
                return (CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, CandadoFurgonetaEnvio.MensajeEnvio(envio.Numero, furgoneta, ahora));
            }
            List<BultoCierreReparto> faltan = SinLocalizar(bultos);
            if (faltan.Count > 0)
            {
                return (CODIGO_BULTOS_SIN_LOCALIZAR, MensajeSinLocalizar(envio.Numero, faltan));
            }
            return null;
        }

        /// <summary>
        /// Lo que, cerrado, desaparecería de Agencias › Devueltos sin resolver (allí solo salen los devueltos y los incidentados con la
        /// devolución solicitada): «Abonar» sin constancia del abono (hecho o «no procede»), o la devolución solicitada sin decidir qué hacer.
        /// «Reenviar» no frena: el reenvío sigue su camino (el cierre de la 14 no lo anula). Null si no queda nada pendiente.
        /// </summary>
        public static string MotivoDecisionPendiente(int envio, DecisionDevueltoCierre d)
        {
            if (d == null)
            {
                return null;
            }
            string decision = d.Decision?.Trim();
            if (decision == DecisionesReenvio.ABONAR && d.ConstanciaAbonos && !d.AbonoResuelto)
            {
                return $"No se puede dar por cerrado el envío {envio}: tiene apuntado «Abonar» y aún no consta el abono. Cerrado, dejaría de " +
                    "salir en Agencias › Devueltos y el abono se quedaría sin hacer. Apunte allí el abono (o que no procede) y vuelva a intentarlo.";
            }
            if (d.Vuelve && (string.IsNullOrEmpty(decision) || decision == DecisionesReenvio.SIN_DECIDIR))
            {
                return $"No se puede dar por cerrado el envío {envio}: tiene solicitada la devolución a origen y nadie ha decidido qué hacer " +
                    "(reenviar o abonar). Cerrado, dejaría de salir en Agencias › Devueltos. Decídalo allí (o quite la devolución solicitada) y " +
                    "vuelva a intentarlo.";
            }
            return null;
        }

        /// <summary>Los que no constan de vuelta en el almacén (sin una lista de bultos, ninguno está localizado: no se cierra).</summary>
        public static List<BultoCierreReparto> SinLocalizar(IEnumerable<BultoCierreReparto> bultos)
            => (bultos ?? Enumerable.Empty<BultoCierreReparto>()).Where(b => b.Situacion != SituacionesBultoCierre.EN_ALMACEN).OrderBy(b => b.Bulto).ToList();

        public static string MensajeRecogida(EnviosAgencia envio)
            => $"El envío {envio.Numero} es la parada de la nota de recogida {envio.Pedido}: no se da por cerrado aquí. Si no se ha recogido, " +
               "ciérrela en «Recogidas no recogidas» (volver a mandarla o anularla) o con «Anular recogida»; si ya se recogió, se cierra sola al " +
               "descargar sus bultos NR en Algete.";

        public static string MensajeCobro(EnviosAgencia envio)
            => $"El envío {envio.Numero} es la parada de la nota de cobro {envio.Pedido}: no se da por cerrado. El cobro lo registra el " +
               "repartidor en Ariadna.";

        /// <summary>
        /// «No se puede dar por cerrado el envío 251300: falta por localizar RP251300-2 (no tiene ninguna lectura…). Para cerrarlo, todos sus
        /// bultos tienen que constar de vuelta en el almacén. Si lo tiene en el almacén, léalo en Ariadna con «Cargar furgoneta» y después
        /// «Descargar», y vuelva a intentarlo. Si no aparece, no lo cierre: avise a Almacén.»
        /// </summary>
        public static string MensajeSinLocalizar(int envio, IReadOnlyList<BultoCierreReparto> faltan)
        {
            bool uno = faltan.Count == 1;
            string lista = string.Join("; ", faltan.Take(10).Select(b => $"{b.Codigo} ({b.Texto})")) +
                (faltan.Count > 10 ? $" y {faltan.Count - 10} más" : string.Empty);
            return $"No se puede dar por cerrado el envío {envio}: " +
                (uno ? "falta por localizar el bulto " : "faltan por localizar los bultos ") + lista + ". " +
                "Para cerrarlo, todos sus bultos tienen que constar de vuelta en el almacén. " +
                (uno ? "Si lo tiene en el almacén, léalo" : "Si los tiene en el almacén, léalos") +
                " en Ariadna con «Cargar furgoneta» y después «Descargar», y vuelva a intentarlo. " +
                (uno ? "Si no aparece, no lo cierre: avise a Almacén." : "Si alguno no aparece, no lo cierre: avise a Almacén.");
        }

        public static string MensajeSinComprobar(int envio)
            => $"No se ha podido comprobar dónde están los bultos del envío {envio}, así que no se da por cerrado (no se ha cambiado nada). " +
               "Vuelva a intentarlo en un rato; si sigue igual, avise a Informática.";

        /// <summary>
        /// La línea de trazabilidad (EnviosHistoria, Campo «Bultos», el número de bultos en ValorAnterior): cada bulto con su última lectura,
        /// código, quién y cuándo. «Reparto propio: dado por cerrado con sus 2 bultos de vuelta en el almacén. RP251300-1: descargado en el
        /// almacén por Miguel el 27/11/26 a las 18:05; RP251300-2: …»
        /// </summary>
        public static EnvioHistoria Historia(EnviosAgencia envio, IReadOnlyList<BultoCierreReparto> bultos, string usuario, DateTime momento)
            => new EnvioHistoria
            {
                NumeroEnvio = envio.Numero,
                Campo = CAMPO_HISTORIA,
                ValorAnterior = envio.Bultos.ToString(CultureInfo.InvariantCulture),
                Observaciones = $"Reparto propio: dado por cerrado con {(bultos.Count == 1 ? "su bulto" : $"sus {bultos.Count} bultos")} de vuelta en el almacén. " +
                    string.Join("; ", bultos.OrderBy(b => b.Bulto).Select(b => $"{b.Codigo}: {b.Texto}")) + ".",
                Usuario = usuario,
                FechaModificacion = momento
            };

        /// <summary>El cuerpo de los 409: { error { code, message, details }, Message, Codigo } (el formato de los 409 del reparto).</summary>
        public static object Cuerpo409(string codigo, string mensaje, object detalles = null)
            => new
            {
                error = new { code = codigo, message = mensaje, details = detalles },
                Message = mensaje,
                Codigo = codigo
            };

        /// <summary>El 409 de los bultos sin localizar, con la lista en details.Bultos y en la raíz.</summary>
        public static object CuerpoSinLocalizar(string mensaje, IReadOnlyList<BultoCierreReparto> faltan)
        {
            var bultos = faltan.Select(b => new { b.Codigo, b.Bulto, b.Situacion, b.UltimoMovimiento, b.Repartidor, b.FechaHora, b.Texto }).ToList();
            return new
            {
                error = new { code = CODIGO_BULTOS_SIN_LOCALIZAR, message = mensaje, details = new { Bultos = bultos } },
                Message = mensaje,
                Codigo = CODIGO_BULTOS_SIN_LOCALIZAR,
                Bultos = bultos
            };
        }
    }

    /// <summary>Lo que devuelve el cierre a mano de un envío de la 14.</summary>
    public class ResultadoCierreAManoReparto
    {
        public bool Cerrado { get; set; }
        /// <summary>400 (estado o motivo): el mensaje; sin código.</summary>
        public string MensajeInvalido { get; set; }
        /// <summary>409: el código y el cuerpo listo para devolver.</summary>
        public string Codigo { get; set; }
        public object Cuerpo409 { get; set; }
        /// <summary>Los bultos tal como se evaluaron (vacío si no se llegó a leerlos).</summary>
        public List<BultoCierreReparto> Bultos { get; set; } = new List<BultoCierreReparto>();
    }

    /// <summary>
    /// Sugerencia 1701: el bloqueo de un envío de la 14 que comparten «Dar por cerrado» y «Cargar furgoneta»: el cierre comprueba los
    /// bultos y cambia el estado bajo él; la carga vuelve a mirar el estado bajo él antes de apuntarse. Así no hay carrera: o la carga
    /// queda apuntada antes (y el cierre la ve: EN_FURGONETA), o el cierre se confirma antes (y la carga ve el envío cerrado).
    /// </summary>
    public static class BloqueoEnvioRepartoPropio
    {
        public const int ESPERA_MS = 15000;

        public static string Recurso(int envio) => "RepartoPropioEnvio:" + envio.ToString(CultureInfo.InvariantCulture);

        /// <summary>sp_getapplock exclusivo de la TRANSACCIÓN en curso (hay que estar dentro de una). False si no se ha conseguido a tiempo.</summary>
        public static async Task<bool> Tomar(NVEntities db, int envio)
        {
            var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
            _ = await db.Database.ExecuteSqlCommandAsync(
                "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = " +
                ESPERA_MS.ToString(CultureInfo.InvariantCulture),
                bloqueo, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = Recurso(envio) }).ConfigureAwait(false);
            return !(bloqueo.Value is int r && r < 0);
        }

        /// <summary>El estado del envío tal como está en la base de datos (null si no existe).</summary>
        public static async Task<short?> LeerEstado(NVEntities db, int envio)
            => (await db.Database.SqlQuery<short>("SELECT Estado FROM dbo.EnviosAgencia WHERE Numero = @numero",
                new SqlParameter("@numero", SqlDbType.Int) { Value = envio }).ToListAsync().ConfigureAwait(false))
                .Select(e => (short?)e).FirstOrDefault();
    }

    /// <summary>La carga se ha encontrado el envío fuera de reparto al ir a apuntarse (bajo el bloqueo): no se ha apuntado nada.</summary>
    public class EnvioFueraDeRepartoException : Exception
    {
        public short Estado { get; }

        public EnvioFueraDeRepartoException(short estado) : base("El envío ya no está en reparto.")
        {
            Estado = estado;
        }
    }

    /// <summary>Lo que lee y escribe el cierre. Sustituible en los tests.</summary>
    public interface IDatosCierreAManoReparto
    {
        /// <summary>En UNA transacción y con el bloqueo del envío (<see cref="BloqueoEnvioRepartoPropio"/>). Lanza si no consigue el bloqueo.</summary>
        Task<T> EnBloqueo<T>(int envio, Func<Task<T>> trabajo);
        /// <summary>El estado del envío en la base de datos, ya bajo el bloqueo.</summary>
        Task<short?> LeerEstado(int envio);
        /// <summary>El tipo de nota del pedido (Entrega, Recogida, Cobro) o null si no es una nota. Lanza si no se puede leer.</summary>
        Task<string> TipoNota(int pedido);
        /// <summary>La historia de los bultos del envío y sus cargas. Null si faltan las tablas de la furgoneta. Lanza si no se puede leer.</summary>
        Task<LecturaBultosCierre> LeerBultos(EnviosAgencia envio);
        /// <summary>Lo apuntado en Devueltos para el envío. Null sin las tablas. Lanza si no se puede leer.</summary>
        Task<DecisionDevueltoCierre> LeerDecision(int envio);
        /// <summary>El envío (ya cambiado) y sus filas de historia, en la transacción del bloqueo.</summary>
        Task Guardar(EnviosAgencia envio, IReadOnlyList<EnvioHistoria> historia);
    }

    public class DatosCierreAManoRepartoSql : IDatosCierreAManoReparto
    {
        protected readonly NVEntities db;
        private readonly string operacion;

        /// <param name="operacion">Lo que se hace, para el rastro de «todo o nada» («Dar por cerrado» por defecto; {0} = el envío).</param>
        public DatosCierreAManoRepartoSql(NVEntities db, string operacion = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.operacion = string.IsNullOrWhiteSpace(operacion) ? "Dar por cerrado el envío {0} del reparto propio" : operacion;
        }

        public Task<T> EnBloqueo<T>(int envio, Func<Task<T>> trabajo)
            => UnidadDeTrabajo.TodoONadaAsync(db, string.Format(CultureInfo.InvariantCulture, operacion, envio), async u =>
            {
                if (!await BloqueoEnvioRepartoPropio.Tomar(db, envio).ConfigureAwait(false))
                {
                    throw new TimeoutException($"No se ha conseguido el bloqueo del envío {envio} del reparto propio.");
                }
                return await trabajo().ConfigureAwait(false);
            });

        public Task<short?> LeerEstado(int envio) => BloqueoEnvioRepartoPropio.LeerEstado(db, envio);

        public Task<string> TipoNota(int pedido) => new DatosAnulacionEnvioRepartoPropioEF(db).TipoNota(pedido);

        public async Task<LecturaBultosCierre> LeerBultos(EnviosAgencia envio)
        {
            var furgoneta = new RepositorioFurgoneta(db);
            if (!furgoneta.ScriptAplicado())
            {
                return null;
            }
            var lectura = new LecturaBultosCierre
            {
                Historia = await furgoneta.LeerHistoria(new ConsultaMovimientosBulto { Envios = new[] { envio.Numero } }).ConfigureAwait(false)
                    ?? new List<MovimientoBultoReparto>()
            };
            var cargas = new RepositorioCargaFurgoneta(db);
            if (cargas.ScriptAplicado())
            {
                lectura.Cargas = await cargas.LeerCargas(new[] { envio.Numero }).ConfigureAwait(false) ?? new List<CargaBultoReparto>();
            }
            return lectura;
        }

        public async Task<DecisionDevueltoCierre> LeerDecision(int envio)
        {
            var reenvios = new RepositorioReenviosEnvio(db);
            var vuelven = new RepositorioEnviosVuelven(db);
            var abonos = new RepositorioAbonosEnvio(db);
            if (!reenvios.TablaDisponible() && !vuelven.TablaDisponible())
            {
                return null;
            }
            RegistroReenvioEnvio fila = await reenvios.LeerAsync(envio).ConfigureAwait(false);
            RegistroVuelve vuelve = await vuelven.LeerAsync(envio).ConfigureAwait(false);
            var decision = new DecisionDevueltoCierre { Vuelve = vuelve != null, Decision = fila?.Decision?.Trim(), ConstanciaAbonos = abonos.TablaDisponible() };
            if (decision.ConstanciaAbonos && decision.Decision == DecisionesReenvio.ABONAR)
            {
                ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await abonos.LeerAsync(envio).ConfigureAwait(false));
                decision.AbonoResuelto = resumen.AbonoHecho || resumen.NoProcede;
            }
            return decision;
        }

        public async Task Guardar(EnviosAgencia envio, IReadOnlyList<EnvioHistoria> historia)
        {
            foreach (EnvioHistoria fila in historia ?? new List<EnvioHistoria>())
            {
                _ = db.EnviosHistorias.Add(fila);
            }
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sugerencia 1701: «Dar por cerrado» un envío de la 14 (<see cref="ReglaCierreAManoRepartoPropio"/>). Todo bajo el bloqueo del envío y en
    /// una transacción: vuelve a mirar el estado, lee el tipo de nota y los bultos, decide y, si se puede, lo pasa a «Cerrado a mano» con las
    /// filas de siempre (<see cref="CierreManualEnvio.Aplicar"/>) más la línea con cada bulto y su última lectura.
    /// </summary>
    public class ServicioCierreAManoRepartoPropio
    {
        private readonly IDatosCierreAManoReparto datos;
        private readonly Action<Exception> registrar;

        public ServicioCierreAManoRepartoPropio(IDatosCierreAManoReparto datos, Action<Exception> registrar = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.registrar = registrar;
        }

        /// <param name="envio">El envío (seguido por EF: se cambia y se guarda si se cierra). Ya validados el motivo y el estado.</param>
        public Task<ResultadoCierreAManoReparto> Cerrar(EnviosAgencia envio, string motivo, string usuario, DateTime ahora)
        {
            if (envio == null)
            {
                throw new ArgumentNullException(nameof(envio));
            }
            return CerrarBajoBloqueo(envio, motivo, usuario, ahora);
        }

        private async Task<ResultadoCierreAManoReparto> CerrarBajoBloqueo(EnviosAgencia envio, string motivo, string usuario, DateTime ahora)
        {
            try
            {
                return await EnBloqueo(envio, motivo, usuario, ahora).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                // Alguien carga un bulto de este envío justo ahora (o el bloqueo no llega): no se cierra
                registrar?.Invoke(ex);
                string mensaje = $"Ahora mismo se está leyendo un bulto del envío {envio.Numero} en Ariadna, así que no se da por cerrado (no se ha cambiado nada). " +
                    "Vuelva a intentarlo en un momento.";
                return new ResultadoCierreAManoReparto
                {
                    Codigo = ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR,
                    Cuerpo409 = ReglaCierreAManoRepartoPropio.Cuerpo409(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, mensaje)
                };
            }
        }

        private Task<ResultadoCierreAManoReparto> EnBloqueo(EnviosAgencia envio, string motivo, string usuario, DateTime ahora)
        {
            return datos.EnBloqueo(envio.Numero, async () =>
            {
                // Bajo el bloqueo: por si alguien lo cambió entre que se leyó y ahora
                short? estado = await datos.LeerEstado(envio.Numero).ConfigureAwait(false);
                if (estado != Constantes.Agencias.ESTADO_INCIDENTADO)
                {
                    return new ResultadoCierreAManoReparto
                    {
                        MensajeInvalido = CierreManualEnvio.Validar(new EnviosAgencia { Numero = envio.Numero, Pedido = envio.Pedido, Estado = estado ?? (short)-99 }, motivo)
                    };
                }

                string tipoNota;
                LecturaBultosCierre lectura;
                DecisionDevueltoCierre decision;
                try
                {
                    tipoNota = envio.Pedido.HasValue && envio.Pedido.Value > 0 ? await datos.TipoNota(envio.Pedido.Value).ConfigureAwait(false) : null;
                    lectura = await datos.LeerBultos(envio).ConfigureAwait(false);
                    decision = await datos.LeerDecision(envio.Numero).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    registrar?.Invoke(new Exception($"[Reparto propio, sugerencia 1701] No se han podido leer los bultos del envío {envio.Numero}: no se da por cerrado. {ex.Message}", ex));
                    lectura = null;
                    tipoNota = null;
                    decision = null;
                }
                if (lectura == null)
                {
                    string mensaje = ReglaCierreAManoRepartoPropio.MensajeSinComprobar(envio.Numero);
                    return new ResultadoCierreAManoReparto
                    {
                        Codigo = ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR,
                        Cuerpo409 = ReglaCierreAManoRepartoPropio.Cuerpo409(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, mensaje)
                    };
                }

                List<BultoCierreReparto> bultos = ReglaCierreAManoRepartoPropio.Bultos(envio.Numero, envio.Bultos, lectura.Historia, lectura.Cargas);
                (string Codigo, string Mensaje)? no = ReglaCierreAManoRepartoPropio.MotivoNoCerrar(envio, tipoNota, bultos, ahora);
                if (no.HasValue)
                {
                    return new ResultadoCierreAManoReparto
                    {
                        Codigo = no.Value.Codigo,
                        Bultos = bultos,
                        Cuerpo409 = no.Value.Codigo == CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA
                            ? CandadoFurgonetaEnvio.Cuerpo409(no.Value.Mensaje, ReglaCierreAManoRepartoPropio.EnFurgoneta(bultos))
                            : no.Value.Codigo == ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR
                                ? ReglaCierreAManoRepartoPropio.CuerpoSinLocalizar(no.Value.Mensaje, ReglaCierreAManoRepartoPropio.SinLocalizar(bultos))
                                : ReglaCierreAManoRepartoPropio.Cuerpo409(no.Value.Codigo, no.Value.Mensaje)
                    };
                }

                string pendiente = ReglaCierreAManoRepartoPropio.MotivoDecisionPendiente(envio.Numero, decision);
                if (pendiente != null)
                {
                    return new ResultadoCierreAManoReparto
                    {
                        Codigo = ReglaCierreAManoRepartoPropio.CODIGO_DECISION_PENDIENTE,
                        Bultos = bultos,
                        Cuerpo409 = ReglaCierreAManoRepartoPropio.Cuerpo409(ReglaCierreAManoRepartoPropio.CODIGO_DECISION_PENDIENTE, pendiente,
                            new { decision.Vuelve, decision.Decision, decision.AbonoResuelto })
                    };
                }

                List<EnvioHistoria> historia = CierreManualEnvio.Aplicar(envio, motivo, usuario, ahora);
                historia.Add(ReglaCierreAManoRepartoPropio.Historia(envio, bultos, usuario, ahora));
                await datos.Guardar(envio, historia).ConfigureAwait(false);
                return new ResultadoCierreAManoReparto { Cerrado = true, Bultos = bultos };
            });
        }
    }
}
