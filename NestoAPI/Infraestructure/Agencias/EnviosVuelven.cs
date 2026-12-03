using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>Sugerencia 1552 (02/12/26): una fila de EnviosAgenciaVuelve (fuera del EDMX).</summary>
    public class RegistroVuelve
    {
        public int Envio { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>
    /// Sugerencia 1552: la respuesta de POST y DELETE api/EnviosAgencias/{id}/Vuelve.
    /// </summary>
    public class EnvioVuelveDTO
    {
        public int Envio { get; set; }
        public int? Pedido { get; set; }
        public short Estado { get; set; }
        /// <summary>Cómo queda: true = marcado «vuelve» (sale en Agencias › Devueltos).</summary>
        public bool Vuelve { get; set; }
        /// <summary>Con Vuelve: cuándo y quién lo marcó (la marca original si ya lo estaba).</summary>
        public DateTime? FechaVuelve { get; set; }
        public string UsuarioVuelve { get; set; }
        /// <summary>No ha cambiado nada: ya estaba marcado (POST) o ya no lo estaba (DELETE).</summary>
        public bool SinCambios { get; set; }
        /// <summary><see cref="DecisionesReenvio"/>: lo apuntado para cuando llegue (SinDecidir si nada).</summary>
        public string Decision { get; set; }
        public int? EnvioNuevo { get; set; }
        /// <summary>Para el usuario, de usted.</summary>
        public string Mensaje { get; set; }
    }

    public enum TipoResultadoVuelve
    {
        Correcto,
        /// <summary>404: no existe el envío.</summary>
        NoEncontrado,
        /// <summary>409: no está incidentado (o ya está devuelto).</summary>
        Conflicto,
        /// <summary>503: falta el script.</summary>
        SinTabla
    }

    public class ResultadoVuelve
    {
        public const string CODIGO_NO_INCIDENTADO = "NO_INCIDENTADO";
        public const string CODIGO_YA_DEVUELTO = "YA_DEVUELTO";

        public TipoResultadoVuelve Tipo { get; set; }
        public string Mensaje { get; set; }
        /// <summary>Con <see cref="TipoResultadoVuelve.Conflicto"/>: <see cref="CODIGO_NO_INCIDENTADO"/> o <see cref="CODIGO_YA_DEVUELTO"/>.</summary>
        public string Codigo { get; set; }
        public EnvioVuelveDTO Envio { get; set; }

        public static ResultadoVuelve Correcto(EnvioVuelveDTO e) => new ResultadoVuelve { Tipo = TipoResultadoVuelve.Correcto, Envio = e, Mensaje = e?.Mensaje };
        public static ResultadoVuelve NoEncontrado(int id) => new ResultadoVuelve { Tipo = TipoResultadoVuelve.NoEncontrado, Mensaje = $"No existe el envío {id}." };
        public static ResultadoVuelve Conflicto(string codigo, string m) => new ResultadoVuelve { Tipo = TipoResultadoVuelve.Conflicto, Codigo = codigo, Mensaje = m };
        public static ResultadoVuelve SinTabla() => new ResultadoVuelve { Tipo = TipoResultadoVuelve.SinTabla, Mensaje = ReglasVuelve.MENSAJE_SIN_TABLA };
    }

    /// <summary>
    /// Sugerencia 1552 (Aida, Carlos 02/12/26): las reglas puras de la marca «vuelve» y de qué sale en Agencias › Devueltos.
    /// </summary>
    public static class ReglasVuelve
    {
        internal const string MENSAJE_SIN_TABLA = "Falta lanzar el script Scripts/Issue1552_EnviosAgenciaVuelve.sql: todavía no se puede " +
            "solicitar la devolución a origen de un envío incidentado.";

        /// <summary>El Campo de las filas de EnviosHistoria (al marcar y al quitar la marca).</summary>
        public const string CAMPO_HISTORIA = "Vuelve";

        /// <summary>Solo se marca un incidentado (3): el devuelto (4) ya sale en Devueltos y lo demás no viene de vuelta.</summary>
        public static bool AdmiteMarca(EnviosAgencia envio) => envio != null && envio.Estado == Constantes.Agencias.ESTADO_INCIDENTADO;

        /// <summary>
        /// Sugerencia 1552: con «solo los que vuelven», en Agencias › Devueltos salen los DEVUELTOS (4) y los INCIDENTADOS (3) que
        /// Logística ha marcado «vuelve» o cuya caja ya ha vuelto (#870: si está aquí, hay que decidir aunque nadie lo marcara);
        /// además, como siempre, los que la agencia acabó entregando tras decidir reenviarlos (su reenvío se anuló). Los
        /// incidentados sin marcar se quedan solo en la pestaña Incidentados.
        /// </summary>
        public static bool SaleEnDevueltos(short estado, bool vuelve, bool haVuelto, string decision)
        {
            if (decision?.Trim() == DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA)
            {
                return true;
            }
            if (estado == Constantes.Agencias.ESTADO_DEVUELTO)
            {
                return true;
            }
            return estado == Constantes.Agencias.ESTADO_INCIDENTADO && (vuelve || haVuelto);
        }

        public static bool SaleEnDevueltos(EnvioDevueltoDTO d)
            => d != null && SaleEnDevueltos(d.Estado, d.Vuelve, d.HaVuelto, d.Decision);

        /// <summary>
        /// Carlos 03/12/26 (NestoApp 2.30.0 pedía Devueltos sin «soloVuelven» y el vendedor reenvió seis incidentados que nadie había
        /// pedido devolver): al vendedor solo se le pregunta qué hacer «cuando ya se ha decidido que venga devuelto». Un INCIDENTADO (3) sin
        /// la devolución a origen solicitada y cuya caja no ha vuelto sigue en reparto: el vendedor (o quien hizo el pedido) no puede
        /// apuntar Reenviar ni Abonar. Logística y los demás grupos que deciden sí (la decisión anticipada de la sugerencia 1552). Lo
        /// devuelto (4) no cambia.
        /// </summary>
        public static bool DevolucionSinSolicitar(short estado, bool vuelve, bool haVuelto)
            => estado == Constantes.Agencias.ESTADO_INCIDENTADO && !vuelve && !haVuelto;

        public const string CODIGO_DEVOLUCION_NO_SOLICITADA = "DEVOLUCION_NO_SOLICITADA";

        public static string MensajeDevolucionNoSolicitada(int envio) =>
            $"Este envío ({envio}) sigue en reparto con incidencia: Logística aún no ha solicitado su devolución a origen, así que todavía " +
            "no hay que decidir si se vuelve a enviar o se abona. Si el cliente necesita otra cosa, hable con Logística (Administración).";

        public static string MensajeNoIncidentado(int id)
            => $"El envío {id} no está incidentado: solo se solicita la devolución a origen de un envío incidentado.";

        public static string MensajeYaDevuelto(int id)
            => $"El envío {id} ya está devuelto por la agencia: ya sale en Agencias › Devueltos, no hace falta marcarlo.";

        /// <summary>Lo que se apuntó para cuando llegue, en una frase (o la invitación a apuntarlo).</summary>
        public static string TextoDecision(string decision, int? envioNuevo)
        {
            switch (decision?.Trim())
            {
                case DecisionesReenvio.REENVIAR:
                    return envioNuevo.HasValue
                        ? $" Al llegar se volverá a enviar: su reenvío es el envío {envioNuevo} (en Pendientes, no sale hasta que la caja esté aquí)."
                        : " Al llegar se volverá a enviar.";
                case DecisionesReenvio.ABONAR:
                    return " Al llegar se abonará.";
                case DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA:
                    return " La agencia lo dio por entregado y su reenvío se anuló.";
                default:
                    return " Apunte ya qué hacer cuando llegue: volver a enviarlo o abonarlo.";
            }
        }

        public static string MensajeMarcado(EnvioVuelveDTO d)
        {
            string cabeza = d.SinCambios
                ? $"El envío {d.Envio} ya tenía solicitada la devolución a origen" + QuienYCuando(d.UsuarioVuelve, d.FechaVuelve) + "."
                : $"Envío {d.Envio} marcado: solicitada la devolución a origen. Ya sale en Agencias › Devueltos.";
            return cabeza + TextoDecision(d.Decision, d.EnvioNuevo);
        }

        public static string MensajeDesmarcado(EnvioVuelveDTO d) => d.SinCambios
            ? $"El envío {d.Envio} no tenía solicitada la devolución a origen."
            : $"Quitada la devolución solicitada del envío {d.Envio}: deja de salir en Agencias › Devueltos mientras la agencia no lo devuelva " +
              "(lo apuntado para cuando llegue se mantiene).";

        /// <summary>La línea de EnviosHistoria al marcar.</summary>
        public const string HISTORIA_MARCAR = "Logística solicita la devolución a origen del envío incidentado (sale en Agencias › Devueltos).";

        /// <summary>La línea de EnviosHistoria al quitar la marca, con quién la puso.</summary>
        public static string HistoriaDesmarcar(RegistroVuelve anterior)
            => "Se quita la devolución a origen solicitada del envío incidentado" +
               (anterior == null ? "." : QuienYCuando(anterior.Usuario, anterior.Fecha, "solicitada por ") + ".");

        private static string QuienYCuando(string usuario, DateTime? fecha, string prefijo = "")
        {
            if (string.IsNullOrWhiteSpace(usuario) && !fecha.HasValue)
            {
                return string.Empty;
            }
            string quien = string.IsNullOrWhiteSpace(usuario) ? string.Empty : usuario.Trim();
            string cuando = fecha.HasValue ? fecha.Value.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : string.Empty;
            return $" ({prefijo}{string.Join(", ", new[] { quien, cuando }.Where(s => s.Length > 0))})";
        }
    }

    /// <summary>Sugerencia 1552: acceso a EnviosAgenciaVuelve, por SQL y comprobando que existe.</summary>
    public interface IRepositorioEnviosVuelven
    {
        bool TablaDisponible();
        Task<RegistroVuelve> LeerAsync(int envio);
        Task<Dictionary<int, RegistroVuelve>> LeerAsync(IEnumerable<int> envios);
        /// <summary>En una transacción: la fila y su línea en EnviosHistoria. False si ya estaba marcado (no toca nada).</summary>
        Task<bool> MarcarAsync(RegistroVuelve registro, string observacionesHistoria);
        /// <summary>En una transacción: borra la fila y deja la línea en EnviosHistoria. False si no estaba marcado.</summary>
        Task<bool> DesmarcarAsync(int envio, string usuario, string observacionesHistoria);
    }

    public class RepositorioEnviosVuelven : IRepositorioEnviosVuelven
    {
        public const string TABLA = "EnviosAgenciaVuelve";
        private const string COLUMNAS = "Envio, Fecha, Usuario";
        internal const string VALOR_MARCADO = "Vuelve";
        internal const string VALOR_SIN_MARCA = "NoVuelve";

        private readonly NVEntities db;

        public RepositorioEnviosVuelven(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool TablaDisponible() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public async Task<RegistroVuelve> LeerAsync(int envio)
        {
            if (!TablaDisponible())
            {
                return null;
            }
            List<RegistroVuelve> filas = await db.Database.SqlQuery<RegistroVuelve>(
                $"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE Envio = @p0", envio).ToListAsync().ConfigureAwait(false);
            return filas.FirstOrDefault();
        }

        public async Task<Dictionary<int, RegistroVuelve>> LeerAsync(IEnumerable<int> envios)
        {
            List<int> numeros = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (numeros.Count == 0 || !TablaDisponible())
            {
                return new Dictionary<int, RegistroVuelve>();
            }
            // Enteros: van en el IN sin riesgo de inyección. Pocos (devueltos de 60 días e incidentados).
            string lista = string.Join(",", numeros.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            List<RegistroVuelve> filas = await db.Database.SqlQuery<RegistroVuelve>(
                $"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE Envio IN ({lista})").ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.Envio).ToDictionary(g => g.Key, g => g.First());
        }

        public async Task<bool> MarcarAsync(RegistroVuelve r, string observacionesHistoria)
        {
            string usuario = Usuario(r.Usuario);
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                $"IF EXISTS (SELECT 1 FROM dbo.{TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE Envio = @p0) " +
                "BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END; " +
                $"INSERT INTO dbo.{TABLA} (Envio, Fecha, Usuario) VALUES (@p0, GETDATE(), @p1); " +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p2, @p3, @p4, @p1, GETDATE()); " +
                "COMMIT TRANSACTION; SELECT 1;";
            List<int> resultado = await db.Database.SqlQuery<int>(sql,
                r.Envio, usuario, ReglasVuelve.CAMPO_HISTORIA, VALOR_SIN_MARCA, observacionesHistoria ?? string.Empty)
                .ToListAsync().ConfigureAwait(false);
            return resultado.FirstOrDefault() == 1;
        }

        public async Task<bool> DesmarcarAsync(int envio, string usuario, string observacionesHistoria)
        {
            string sql =
                "SET XACT_ABORT ON; BEGIN TRANSACTION; " +
                $"IF NOT EXISTS (SELECT 1 FROM dbo.{TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE Envio = @p0) " +
                "BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END; " +
                $"DELETE FROM dbo.{TABLA} WHERE Envio = @p0; " +
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) " +
                "VALUES (@p0, @p2, @p3, @p4, @p1, GETDATE()); " +
                "COMMIT TRANSACTION; SELECT 1;";
            List<int> resultado = await db.Database.SqlQuery<int>(sql,
                envio, Usuario(usuario), ReglasVuelve.CAMPO_HISTORIA, VALOR_MARCADO, observacionesHistoria ?? string.Empty)
                .ToListAsync().ConfigureAwait(false);
            return resultado.FirstOrDefault() == 1;
        }

        private static string Usuario(string usuario)
        {
            string u = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return u.Length <= 50 ? u : u.Substring(0, 50);
        }
    }

    /// <summary>Sugerencia 1552: lo que lee el servicio de «vuelve» (sustituible en los tests).</summary>
    public interface IDatosEnviosVuelven
    {
        IRepositorioEnviosVuelven Vuelven { get; }
        IRepositorioReenviosEnvio Reenvios { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int numero);
    }

    public class DatosEnviosVuelvenEF : IDatosEnviosVuelven
    {
        private readonly NVEntities db;

        public DatosEnviosVuelvenEF(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            Vuelven = new RepositorioEnviosVuelven(db);
            Reenvios = new RepositorioReenviosEnvio(db);
        }

        public IRepositorioEnviosVuelven Vuelven { get; }
        public IRepositorioReenviosEnvio Reenvios { get; }

        public async Task<EnviosAgencia> LeerEnvioAsync(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
    }

    public interface IServicioEnviosVuelven
    {
        Task<ResultadoVuelve> MarcarAsync(int envio, string usuario);
        Task<ResultadoVuelve> DesmarcarAsync(int envio, string usuario);
    }

    /// <summary>
    /// Sugerencia 1552 (Aida, Carlos 02/12/26): Logística sabe que un envío INCIDENTADO vuelve (la agencia lo trae de vuelta) antes
    /// de que la agencia lo ponga en devuelto. Lo marca y sale ya en Agencias › Devueltos; lo que se haga con él al llegar se
    /// apunta con los Reenviar y Abonar de siempre (#699), que ya admiten un incidentado. Una fila por envío en
    /// EnviosAgenciaVuelve (quién y cuándo) y una línea en EnviosHistoria al marcar y al quitar la marca. Idempotente.
    /// </summary>
    public class ServicioEnviosVuelven : IServicioEnviosVuelven
    {
        private readonly IDatosEnviosVuelven datos;

        public ServicioEnviosVuelven(IDatosEnviosVuelven datos)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
        }

        public async Task<ResultadoVuelve> MarcarAsync(int id, string usuario)
        {
            if (!datos.Vuelven.TablaDisponible())
            {
                return ResultadoVuelve.SinTabla();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoVuelve.NoEncontrado(id);
            }
            RegistroVuelve marca = await datos.Vuelven.LeerAsync(id).ConfigureAwait(false);
            bool sinCambios = marca != null;
            if (marca == null)
            {
                if (envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO)
                {
                    return ResultadoVuelve.Conflicto(ResultadoVuelve.CODIGO_YA_DEVUELTO, ReglasVuelve.MensajeYaDevuelto(id));
                }
                if (!ReglasVuelve.AdmiteMarca(envio))
                {
                    return ResultadoVuelve.Conflicto(ResultadoVuelve.CODIGO_NO_INCIDENTADO, ReglasVuelve.MensajeNoIncidentado(id));
                }
                bool insertado = await datos.Vuelven.MarcarAsync(new RegistroVuelve { Envio = id, Usuario = usuario }, ReglasVuelve.HISTORIA_MARCAR)
                    .ConfigureAwait(false);
                sinCambios = !insertado;
                marca = await datos.Vuelven.LeerAsync(id).ConfigureAwait(false);
            }
            EnvioVuelveDTO dto = await Componer(envio, marca, sinCambios).ConfigureAwait(false);
            dto.Mensaje = ReglasVuelve.MensajeMarcado(dto);
            return ResultadoVuelve.Correcto(dto);
        }

        public async Task<ResultadoVuelve> DesmarcarAsync(int id, string usuario)
        {
            if (!datos.Vuelven.TablaDisponible())
            {
                return ResultadoVuelve.SinTabla();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoVuelve.NoEncontrado(id);
            }
            RegistroVuelve anterior = await datos.Vuelven.LeerAsync(id).ConfigureAwait(false);
            bool quitada = anterior != null
                && await datos.Vuelven.DesmarcarAsync(id, usuario, ReglasVuelve.HistoriaDesmarcar(anterior)).ConfigureAwait(false);
            EnvioVuelveDTO dto = await Componer(envio, null, !quitada).ConfigureAwait(false);
            dto.Mensaje = ReglasVuelve.MensajeDesmarcado(dto);
            return ResultadoVuelve.Correcto(dto);
        }

        private async Task<EnvioVuelveDTO> Componer(EnviosAgencia envio, RegistroVuelve marca, bool sinCambios)
        {
            RegistroReenvioEnvio decision = null;
            try
            {
                decision = datos.Reenvios.TablaDisponible() ? await datos.Reenvios.LeerAsync(envio.Numero).ConfigureAwait(false) : null;
            }
            catch (Exception)
            {
                // La decisión solo adorna la respuesta: si no se puede leer, se dice SinDecidir.
            }
            return new EnvioVuelveDTO
            {
                Envio = envio.Numero,
                Pedido = envio.Pedido,
                Estado = envio.Estado,
                Vuelve = marca != null,
                FechaVuelve = marca?.Fecha,
                UsuarioVuelve = marca?.Usuario?.Trim(),
                SinCambios = sinCambios,
                Decision = decision?.Decision?.Trim() ?? DecisionesReenvio.SIN_DECIDIR,
                EnvioNuevo = decision?.EnvioNuevo
            };
        }
    }
}
