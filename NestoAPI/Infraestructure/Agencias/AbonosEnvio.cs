using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones (Carlos 02/12/26): cómo consta que un envío «para abonar» ya está abonado (o que no procede).
    /// </summary>
    public static class TiposAbonoEnvio
    {
        /// <summary>La rectificativa la ha hecho el circuito (POST api/EnviosAgencias/{id}/Abono, escaneando lo que ha vuelto).</summary>
        public const string CIRCUITO = "Circuito";
        /// <summary>Se abonó por fuera (Copiar factura de siempre, Nesto viejo…) y alguien lo apunta a mano con la rectificativa.</summary>
        public const string MANUAL = "Manual";
        /// <summary>No procede abonar (con su motivo): el envío deja de estar pendiente sin rectificativa.</summary>
        public const string NO_PROCEDE = "NoProcede";
    }

    /// <summary>Una fila de dbo.EnviosAgenciaAbonos (fuera del EDMX, Scripts/Issue1552b_CircuitoDevoluciones.sql).</summary>
    public class RegistroAbonoEnvio
    {
        public int Id { get; set; }
        public int Envio { get; set; }
        /// <summary><see cref="TiposAbonoEnvio"/>.</summary>
        public string Tipo { get; set; }
        /// <summary>La empresa de la rectificativa.</summary>
        public string Empresa { get; set; }
        /// <summary>El pedido de abono (el que crea Copiar factura).</summary>
        public int? PedidoAbono { get; set; }
        /// <summary>La factura rectificativa (null si el pedido de abono no llegó a facturarse).</summary>
        public string FacturaAbono { get; set; }
        /// <summary>La factura que se abona.</summary>
        public string FacturaOriginal { get; set; }
        /// <summary>Solo se abona una parte de lo que salió en el envío.</summary>
        public bool Parcial { get; set; }
        /// <summary>Unidades abonadas en esta rectificativa (null a mano si no se dice).</summary>
        public decimal? Unidades { get; set; }
        /// <summary>Base imponible abonada, en positivo (null a mano).</summary>
        public decimal? Importe { get; set; }
        public string Motivo { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>Cómo está el abono de un envío, resumido de sus filas (<see cref="ReglasAbonoEnvio.Resumir"/>).</summary>
    public class ResumenAbonoEnvio
    {
        public bool AbonoHecho { get; set; }
        public bool NoProcede { get; set; }
        public List<string> Facturas { get; set; } = new List<string>();
        public List<int> Pedidos { get; set; } = new List<int>();
        public DateTime? Fecha { get; set; }
        public string Usuario { get; set; }
        public bool Parcial { get; set; }
        public string Motivo { get; set; }
        /// <summary>Hecho o no procede: lo de «Abonar» está resuelto.</summary>
        public bool Resuelto => AbonoHecho || NoProcede;
    }

    /// <summary>Lo que se devuelve al apuntar un abono (a mano o por el circuito) y lo que trae cada fila de Devueltos.</summary>
    public class EstadoAbonoEnvioDTO
    {
        public int Envio { get; set; }
        /// <summary><see cref="DecisionesReenvio"/>.</summary>
        public string Decision { get; set; }
        /// <summary>Estaba «SinDecidir» y se ha apuntado «Abonar» en el mismo paso.</summary>
        public bool DecisionApuntada { get; set; }
        public bool AbonoHecho { get; set; }
        public bool AbonoNoProcede { get; set; }
        public List<string> FacturasAbono { get; set; } = new List<string>();
        public List<int> PedidosAbono { get; set; } = new List<int>();
        public DateTime? FechaAbono { get; set; }
        public string UsuarioAbono { get; set; }
        public bool AbonoParcial { get; set; }
        public string MotivoAbono { get; set; }
        public string Mensaje { get; set; }
        /// <summary>
        /// Sugerencia 1701 (corte 2, aditivo): en un incidentado de la 14, si el abono lo ha dejado devuelto (todos sus bultos en el almacén)
        /// o por qué no. Null si no aplica. Su mensaje va también al final de <see cref="Mensaje"/>.
        /// </summary>
        public RepartoPropio.ResultadoCierreAutomaticoRepartoDTO CierreRepartoPropio { get; set; }
    }

    /// <summary>POST api/EnviosAgencias/{id}/AbonoHecho: se abonó por fuera del circuito.</summary>
    public class AbonoHechoEnvioDTO
    {
        /// <summary>La factura rectificativa (obligatoria; tiene que existir).</summary>
        public string Factura { get; set; }
        /// <summary>Solo se ha abonado una parte de lo que salió en el envío.</summary>
        public bool Parcial { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>POST api/EnviosAgencias/{id}/NoProcedeAbonar.</summary>
    public class NoProcedeAbonarEnvioDTO
    {
        /// <summary>Obligatorio.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>Lo que se sabe de una factura por su número (para comprobar la rectificativa apuntada a mano).</summary>
    public class FacturaExistente
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        public string Cliente { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>Códigos de los errores de los endpoints del circuito de devoluciones ({ Message, Codigo }).</summary>
    public static class CodigosCircuitoDevoluciones
    {
        public const string SIN_SCRIPT = "SIN_SCRIPT";
        public const string DECISION_REENVIAR = "DECISION_REENVIAR";
        public const string DECISION_FINAL = "DECISION_FINAL";
        public const string NO_ES_ABONAR = "NO_ES_ABONAR";
        public const string ABONO_HECHO = "ABONO_HECHO";
        public const string CAJA_NO_HA_VUELTO = "CAJA_NO_HA_VUELTO";
        public const string CAJA_YA_HA_VUELTO = "CAJA_YA_HA_VUELTO";
        public const string REENVIO_CON_ETIQUETA = "REENVIO_CON_ETIQUETA";
        public const string SIN_PEDIDO = "SIN_PEDIDO";
        public const string SIN_FACTURA = "SIN_FACTURA";
        public const string FACTURA_NO_EXISTE = "FACTURA_NO_EXISTE";
        public const string PETICION_INVALIDA = "PETICION_INVALIDA";
        public const string LINEAS_INVALIDAS = "LINEAS_INVALIDAS";
        public const string COPIA_FALLIDA = "COPIA_FALLIDA";
        public const string FORZAR_SIN_PERMISO = "FORZAR_SIN_PERMISO";
        public const string NO_ADMITE_DECISION = "NO_ADMITE_DECISION";
    }

    public enum TipoResultadoCircuito
    {
        /// <summary>200.</summary>
        Correcto,
        /// <summary>400.</summary>
        Invalido,
        /// <summary>403.</summary>
        Prohibido,
        /// <summary>404.</summary>
        NoEncontrado,
        /// <summary>409.</summary>
        Conflicto,
        /// <summary>503: falta el script.</summary>
        SinScript
    }

    /// <summary>El resultado de un paso del circuito de devoluciones: el contenido (200) o el error { Message, Codigo }.</summary>
    public class ResultadoCircuito<T> where T : class
    {
        public TipoResultadoCircuito Tipo { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public T Contenido { get; set; }

        public static ResultadoCircuito<T> Correcto(T contenido) => new ResultadoCircuito<T> { Tipo = TipoResultadoCircuito.Correcto, Contenido = contenido };
        public static ResultadoCircuito<T> Error(TipoResultadoCircuito tipo, string codigo, string mensaje)
            => new ResultadoCircuito<T> { Tipo = tipo, Codigo = codigo, Mensaje = mensaje };
        public static ResultadoCircuito<T> NoEncontrado(int envio) => Error(TipoResultadoCircuito.NoEncontrado, null, $"No existe el envío {envio}.");
        public static ResultadoCircuito<T> SinScript() => Error(TipoResultadoCircuito.SinScript, CodigosCircuitoDevoluciones.SIN_SCRIPT, ReglasAbonoEnvio.MENSAJE_SIN_SCRIPT);
    }

    /// <summary>
    /// Circuito de devoluciones (Carlos 02/12/26): las reglas puras de «el abono consta». Un envío con decisión «Abonar» solo está
    /// resuelto cuando consta el abono (rectificativa del circuito o apuntada a mano) o que no procede.
    /// </summary>
    public static class ReglasAbonoEnvio
    {
        internal const string MENSAJE_SIN_SCRIPT = "Falta lanzar el script Scripts/Issue1552b_CircuitoDevoluciones.sql: todavía no se puede " +
            "apuntar el abono de un envío devuelto ni cambiar lo decidido.";

        /// <summary>El Campo de la línea de EnviosHistoria al apuntar un abono (ValorAnterior = el tipo).</summary>
        public const string CAMPO_HISTORIA = "Abono";

        /// <summary>Lo más largo que se guarda de un motivo.</summary>
        internal const int LARGO_MOTIVO = 255;

        /// <summary>Las filas de un envío, resumidas. La última (por fecha) manda en quién, cuándo, parcial y motivo.</summary>
        public static ResumenAbonoEnvio Resumir(IEnumerable<RegistroAbonoEnvio> filas)
        {
            List<RegistroAbonoEnvio> lista = (filas ?? Enumerable.Empty<RegistroAbonoEnvio>()).Where(f => f != null)
                .OrderBy(f => f.Fecha).ThenBy(f => f.Id).ToList();
            var resumen = new ResumenAbonoEnvio();
            if (lista.Count == 0)
            {
                return resumen;
            }
            List<RegistroAbonoEnvio> abonos = lista.Where(f => Tipo(f) == TiposAbonoEnvio.CIRCUITO || Tipo(f) == TiposAbonoEnvio.MANUAL).ToList();
            resumen.AbonoHecho = abonos.Any();
            resumen.NoProcede = !resumen.AbonoHecho && lista.Any(f => Tipo(f) == TiposAbonoEnvio.NO_PROCEDE);
            resumen.Facturas = abonos.Select(f => f.FacturaAbono?.Trim()).Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            resumen.Pedidos = abonos.Where(f => f.PedidoAbono.HasValue).Select(f => f.PedidoAbono.Value).Distinct().ToList();
            RegistroAbonoEnvio ultima = resumen.AbonoHecho ? abonos.Last() : lista.Last();
            resumen.Fecha = ultima.Fecha;
            resumen.Usuario = ultima.Usuario?.Trim();
            resumen.Parcial = resumen.AbonoHecho && ultima.Parcial;
            resumen.Motivo = string.IsNullOrWhiteSpace(ultima.Motivo) ? null : ultima.Motivo.Trim();
            return resumen;
        }

        private static string Tipo(RegistroAbonoEnvio f) => f.Tipo?.Trim();

        /// <summary>
        /// ¿Se puede apuntar el abono con esta decisión? Null si sí (Abonar o SinDecidir, que se apunta como Abonar en el mismo paso);
        /// si no, el código y el mensaje del 409.
        /// </summary>
        public static (string Codigo, string Mensaje)? MotivoNoAdmiteAbono(int envio, string decision)
        {
            switch (decision?.Trim())
            {
                case null:
                case "":
                case DecisionesReenvio.SIN_DECIDIR:
                case DecisionesReenvio.ABONAR:
                    return null;
                case DecisionesReenvio.REENVIAR:
                    return (CodigosCircuitoDevoluciones.DECISION_REENVIAR, $"El envío {envio} está decidido para volver a enviar, no para abonar. " +
                        "Si el cliente ya no lo quiere, cambie antes lo decidido («Cambiar decisión»).");
                default:
                    return (CodigosCircuitoDevoluciones.DECISION_FINAL, $"La agencia acabó entregando el envío {envio}: no hay nada que abonar.");
            }
        }

        public static string MensajeNoEsAbonar(int envio)
            => $"El envío {envio} no está marcado para abonar: «no procede abonar» solo se apunta en un envío marcado para abonar.";

        public static string MensajeYaResuelto(int envio, ResumenAbonoEnvio resumen)
            => resumen.NoProcede
                ? $"El envío {envio} ya consta como «no procede abonar»" + QuienYCuando(resumen) + "."
                : $"El envío {envio} ya consta como abonado" + (resumen.Facturas.Any() ? $" ({string.Join(", ", resumen.Facturas)})" : string.Empty) + QuienYCuando(resumen) + ".";

        /// <summary>La línea de EnviosHistoria al apuntar un abono.</summary>
        public static string TextoHistoria(RegistroAbonoEnvio r)
        {
            switch (r?.Tipo)
            {
                case TiposAbonoEnvio.NO_PROCEDE:
                    return $"No procede abonar: {r.Motivo?.Trim()}";
                case TiposAbonoEnvio.MANUAL:
                    return $"Abonado por fuera del circuito con la factura {r.FacturaAbono?.Trim()}" + (r.Parcial ? " (en parte)" : string.Empty) +
                        (string.IsNullOrWhiteSpace(r.Motivo) ? "." : $": {r.Motivo.Trim()}");
                default:
                    return $"Abonado {(r?.Parcial == true ? "en parte " : string.Empty)}con " +
                        (string.IsNullOrWhiteSpace(r?.FacturaAbono) ? $"el pedido {r?.PedidoAbono} (sin facturar)" : $"la rectificativa {r.FacturaAbono.Trim()} (pedido {r.PedidoAbono})") +
                        $" de la factura {r?.FacturaOriginal?.Trim()}" +
                        (r?.Unidades.HasValue == true ? $": {r.Unidades.Value.ToString("0.##", CultureInfo.InvariantCulture)} unidades" : string.Empty) +
                        (string.IsNullOrWhiteSpace(r?.Motivo) ? "." : $". {r.Motivo.Trim()}");
            }
        }

        public static string MensajeAbonoApuntado(RegistroAbonoEnvio r, bool decisionApuntada)
        {
            string cabeza = r.Tipo == TiposAbonoEnvio.NO_PROCEDE
                ? $"Envío {r.Envio}: apuntado que no procede abonar. Deja de estar pendiente en Agencias › Devueltos."
                : $"Envío {r.Envio}: apuntado el abono con la factura {r.FacturaAbono?.Trim()}{(r.Parcial ? " (en parte)" : string.Empty)}. Deja de estar pendiente en Agencias › Devueltos.";
            return cabeza + (decisionApuntada ? " Estaba sin decidir: queda apuntado «Abonar»." : string.Empty);
        }

        internal static string Recortar(string texto, int largo)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            string limpio = texto.Trim();
            return limpio.Length <= largo ? limpio : limpio.Substring(0, largo);
        }

        private static string QuienYCuando(ResumenAbonoEnvio r)
        {
            var partes = new List<string>();
            if (!string.IsNullOrWhiteSpace(r.Usuario))
            {
                partes.Add(r.Usuario.Trim());
            }
            if (r.Fecha.HasValue)
            {
                partes.Add(r.Fecha.Value.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
            }
            return partes.Count == 0 ? string.Empty : $" ({string.Join(", ", partes)})";
        }

        /// <summary>Copia el resumen en la fila de Devueltos (con la tabla: <see cref="EnvioDevueltoDTO.ConstanciaAbonos"/>).</summary>
        public static void Aplicar(EnvioDevueltoDTO d, ResumenAbonoEnvio r)
        {
            if (d == null)
            {
                return;
            }
            d.ConstanciaAbonos = true;
            if (r == null)
            {
                return;
            }
            d.AbonoHecho = r.AbonoHecho;
            d.AbonoNoProcede = r.NoProcede;
            d.FacturasAbono = r.Facturas;
            d.PedidosAbono = r.Pedidos;
            d.FechaAbono = r.Fecha;
            d.UsuarioAbono = r.Usuario;
            d.AbonoParcial = r.Parcial;
            d.MotivoAbono = r.Motivo;
        }

        public static EstadoAbonoEnvioDTO Estado(int envio, string decision, ResumenAbonoEnvio r, bool decisionApuntada)
        {
            r = r ?? new ResumenAbonoEnvio();
            return new EstadoAbonoEnvioDTO
            {
                Envio = envio,
                Decision = string.IsNullOrWhiteSpace(decision) ? DecisionesReenvio.SIN_DECIDIR : decision.Trim(),
                DecisionApuntada = decisionApuntada,
                AbonoHecho = r.AbonoHecho,
                AbonoNoProcede = r.NoProcede,
                FacturasAbono = r.Facturas,
                PedidosAbono = r.Pedidos,
                FechaAbono = r.Fecha,
                UsuarioAbono = r.Usuario,
                AbonoParcial = r.Parcial,
                MotivoAbono = r.Motivo
            };
        }
    }

    /// <summary>Acceso a dbo.EnviosAgenciaAbonos, por SQL y comprobando que existe.</summary>
    public interface IRepositorioAbonosEnvio
    {
        bool TablaDisponible();
        Task<List<RegistroAbonoEnvio>> LeerAsync(int envio);
        Task<Dictionary<int, List<RegistroAbonoEnvio>>> LeerAsync(IEnumerable<int> envios);
        /// <summary>En una transacción: la fila y su línea en EnviosHistoria (Campo «Abono»).</summary>
        Task InsertarAsync(RegistroAbonoEnvio registro, string observacionesHistoria);
    }

    public class RepositorioAbonosEnvio : IRepositorioAbonosEnvio
    {
        public const string TABLA = "EnviosAgenciaAbonos";
        private const string COLUMNAS = "Id, Envio, Tipo, Empresa, PedidoAbono, FacturaAbono, FacturaOriginal, Parcial, Unidades, Importe, Motivo, Usuario, Fecha";

        private readonly NVEntities db;

        public RepositorioAbonosEnvio(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool TablaDisponible() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public async Task<List<RegistroAbonoEnvio>> LeerAsync(int envio)
        {
            if (!TablaDisponible())
            {
                return new List<RegistroAbonoEnvio>();
            }
            return await db.Database.SqlQuery<RegistroAbonoEnvio>($"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE Envio = @p0", envio)
                .ToListAsync().ConfigureAwait(false);
        }

        public async Task<Dictionary<int, List<RegistroAbonoEnvio>>> LeerAsync(IEnumerable<int> envios)
        {
            List<int> numeros = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0 || !TablaDisponible())
            {
                return new Dictionary<int, List<RegistroAbonoEnvio>>();
            }
            // Enteros: van en el IN sin riesgo de inyección. Pocos (los de la lista de Devueltos).
            string lista = string.Join(",", numeros.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            List<RegistroAbonoEnvio> filas = await db.Database.SqlQuery<RegistroAbonoEnvio>(
                $"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE Envio IN ({lista})").ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.Envio).ToDictionary(g => g.Key, g => g.ToList());
        }

        public Task InsertarAsync(RegistroAbonoEnvio r, string observacionesHistoria)
        {
            string usuario = Usuario(r.Usuario);
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                $"INSERT INTO dbo.{TABLA} (Envio, Tipo, Empresa, PedidoAbono, FacturaAbono, FacturaOriginal, Parcial, Unidades, Importe, Motivo, Usuario, Fecha) " +
                "VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, GETDATE()); " +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p11, @p1, @p12, @p10, GETDATE()); " +
                "COMMIT TRANSACTION;";
            return db.Database.ExecuteSqlCommandAsync(sql,
                r.Envio, r.Tipo, Nulo(r.Empresa, 3), (object)r.PedidoAbono ?? DBNull.Value, Nulo(r.FacturaAbono, 20), Nulo(r.FacturaOriginal, 20),
                r.Parcial, (object)r.Unidades ?? DBNull.Value, (object)r.Importe ?? DBNull.Value, Nulo(r.Motivo, ReglasAbonoEnvio.LARGO_MOTIVO),
                usuario, ReglasAbonoEnvio.CAMPO_HISTORIA, observacionesHistoria ?? string.Empty);
        }

        private static object Nulo(string texto, int largo) => (object)ReglasAbonoEnvio.Recortar(texto, largo) ?? DBNull.Value;

        private static string Usuario(string usuario)
        {
            string u = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return u.Length <= 50 ? u : u.Substring(0, 50);
        }
    }

    /// <summary>Lo que lee el servicio de abonos a mano (sustituible en los tests).</summary>
    public interface IDatosAbonosEnvio
    {
        IRepositorioAbonosEnvio Abonos { get; }
        IRepositorioReenviosEnvio Reenvios { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int numero);
        /// <summary>Las facturas con ese número (una por empresa).</summary>
        Task<List<FacturaExistente>> BuscarFacturaAsync(string numero);
    }

    public class DatosAbonosEnvioEF : IDatosAbonosEnvio
    {
        private readonly NVEntities db;

        public DatosAbonosEnvioEF(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            Abonos = new RepositorioAbonosEnvio(db);
            Reenvios = new RepositorioReenviosEnvio(db);
        }

        public IRepositorioAbonosEnvio Abonos { get; }
        public IRepositorioReenviosEnvio Reenvios { get; }

        public async Task<EnviosAgencia> LeerEnvioAsync(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<List<FacturaExistente>> BuscarFacturaAsync(string numero)
        {
            string limpio = numero?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return new List<FacturaExistente>();
            }
            var filas = await db.CabsFacturasVtas.AsNoTracking().Where(c => c.Número == limpio)
                .Select(c => new { c.Empresa, c.Número, c.Nº_Cliente, c.Fecha }).ToListAsync().ConfigureAwait(false);
            return filas.Select(f => new FacturaExistente { Empresa = f.Empresa?.Trim(), Numero = f.Número?.Trim(), Cliente = f.Nº_Cliente?.Trim(), Fecha = f.Fecha }).ToList();
        }
    }

    public interface IServicioAbonosEnvio
    {
        Task<ResultadoCircuito<EstadoAbonoEnvioDTO>> AbonoHechoAsync(int envio, AbonoHechoEnvioDTO peticion, string usuario);
        Task<ResultadoCircuito<EstadoAbonoEnvioDTO>> NoProcedeAbonarAsync(int envio, NoProcedeAbonarEnvioDTO peticion, string usuario);
    }

    /// <summary>
    /// Circuito de devoluciones, punto 1 (Carlos 02/12/26): un envío «para abonar» no desaparece de Agencias › Devueltos hasta que
    /// consta el abono. Aquí, lo que se apunta a mano: el abono hecho por fuera del circuito (con su rectificativa, que tiene que
    /// existir) y «no procede abonar» (con su motivo). Lo del circuito (rectificativa escaneando) lo apunta el POST api/EnviosAgencias/{id}/Abono.
    /// </summary>
    public class ServicioAbonosEnvio : IServicioAbonosEnvio
    {
        private readonly IDatosAbonosEnvio datos;
        private readonly Func<int, string, Task<ResultadoReenvio>> apuntarAbonar;

        /// <param name="apuntarAbonar">(envío, usuario) → apunta «Abonar» (el POST …/Abonar de siempre) en un envío sin decidir.</param>
        public ServicioAbonosEnvio(IDatosAbonosEnvio datos, Func<int, string, Task<ResultadoReenvio>> apuntarAbonar)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.apuntarAbonar = apuntarAbonar;
        }

        public async Task<ResultadoCircuito<EstadoAbonoEnvioDTO>> AbonoHechoAsync(int id, AbonoHechoEnvioDTO peticion, string usuario)
        {
            string factura = peticion?.Factura?.Trim();
            if (string.IsNullOrEmpty(factura))
            {
                return Invalido("Indique la factura rectificativa con la que se abonó.");
            }
            if (!datos.Abonos.TablaDisponible() || !datos.Reenvios.TablaDisponible())
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.SinScript();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.NoEncontrado(id);
            }
            List<FacturaExistente> facturas = await datos.BuscarFacturaAsync(factura).ConfigureAwait(false);
            if (facturas.Count == 0)
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.FACTURA_NO_EXISTE,
                    $"No existe la factura {factura}: indique el número de la rectificativa tal como sale en Nesto.");
            }
            FacturaExistente existente = facturas.FirstOrDefault(f => f.Empresa == envio.Empresa?.Trim()) ?? facturas[0];

            var previo = await Previo(id, usuario).ConfigureAwait(false);
            if (previo.Error != null)
            {
                return previo.Error;
            }
            var registro = new RegistroAbonoEnvio
            {
                Envio = id,
                Tipo = TiposAbonoEnvio.MANUAL,
                Empresa = existente.Empresa,
                FacturaAbono = existente.Numero,
                Parcial = peticion.Parcial,
                Motivo = peticion.Motivo,
                Usuario = usuario
            };
            return await Apuntar(id, registro, previo.DecisionApuntada).ConfigureAwait(false);
        }

        public async Task<ResultadoCircuito<EstadoAbonoEnvioDTO>> NoProcedeAbonarAsync(int id, NoProcedeAbonarEnvioDTO peticion, string usuario)
        {
            if (string.IsNullOrWhiteSpace(peticion?.Motivo))
            {
                return Invalido("Indique por qué no procede abonar.");
            }
            if (!datos.Abonos.TablaDisponible() || !datos.Reenvios.TablaDisponible())
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.SinScript();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.NoEncontrado(id);
            }
            RegistroReenvioEnvio decision = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            if (decision?.Decision?.Trim() != DecisionesReenvio.ABONAR)
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.NO_ES_ABONAR,
                    ReglasAbonoEnvio.MensajeNoEsAbonar(id));
            }
            ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false));
            if (resumen.Resuelto)
            {
                return ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.ABONO_HECHO,
                    ReglasAbonoEnvio.MensajeYaResuelto(id, resumen));
            }
            var registro = new RegistroAbonoEnvio { Envio = id, Tipo = TiposAbonoEnvio.NO_PROCEDE, Motivo = peticion.Motivo, Usuario = usuario };
            return await Apuntar(id, registro, false).ConfigureAwait(false);
        }

        /// <summary>
        /// La decisión antes de apuntar un abono hecho: Abonar sigue; SinDecidir se apunta como Abonar; Reenviar o la agencia lo
        /// entregó, 409. «No procede» ya apuntado también da 409 (hay que decidir otra cosa antes).
        /// </summary>
        private async Task<(ResultadoCircuito<EstadoAbonoEnvioDTO> Error, bool DecisionApuntada)> Previo(int id, string usuario)
        {
            RegistroReenvioEnvio decision = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            var motivo = ReglasAbonoEnvio.MotivoNoAdmiteAbono(id, decision?.Decision);
            if (motivo.HasValue)
            {
                return (ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, motivo.Value.Codigo, motivo.Value.Mensaje), false);
            }
            ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false));
            if (resumen.NoProcede)
            {
                return (ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.ABONO_HECHO,
                    ReglasAbonoEnvio.MensajeYaResuelto(id, resumen)), false);
            }
            if (decision != null)
            {
                return (null, false);
            }
            if (apuntarAbonar == null)
            {
                return (Invalido("Apunte antes que el envío se abona («No lo quiere: abonar»)."), false);
            }
            ResultadoReenvio apuntado = await apuntarAbonar(id, usuario).ConfigureAwait(false);
            if (apuntado.Tipo == TipoResultadoReenvio.Correcto)
            {
                return (null, true);
            }
            // Otra sesión lo ha decidido a la vez: si es Abonar, adelante.
            RegistroReenvioEnvio ahora = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            if (ahora?.Decision?.Trim() == DecisionesReenvio.ABONAR)
            {
                return (null, false);
            }
            return (ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(
                apuntado.Tipo == TipoResultadoReenvio.Conflicto ? TipoResultadoCircuito.Conflicto : TipoResultadoCircuito.Invalido,
                CodigosCircuitoDevoluciones.NO_ADMITE_DECISION, apuntado.Mensaje), false);
        }

        private async Task<ResultadoCircuito<EstadoAbonoEnvioDTO>> Apuntar(int id, RegistroAbonoEnvio registro, bool decisionApuntada)
        {
            await datos.Abonos.InsertarAsync(registro, ReglasAbonoEnvio.TextoHistoria(registro)).ConfigureAwait(false);
            ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false));
            RegistroReenvioEnvio decision = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            EstadoAbonoEnvioDTO estado = ReglasAbonoEnvio.Estado(id, decision?.Decision, resumen, decisionApuntada);
            estado.Mensaje = ReglasAbonoEnvio.MensajeAbonoApuntado(registro, decisionApuntada);
            return ResultadoCircuito<EstadoAbonoEnvioDTO>.Correcto(estado);
        }

        private static ResultadoCircuito<EstadoAbonoEnvioDTO> Invalido(string mensaje)
            => ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.PETICION_INVALIDA, mensaje);
    }
}
