using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>A4 (Carlos 11/12/26): qué reservas hay que avisar. Pura.</summary>
    public static class ReglaAvisoCobrosReservados
    {
        /// <summary>Solo recibos girados, todavía «Reservado» (se avisa una vez) y con la fecha límite ya llegada.</summary>
        public static List<CobroReservadoDTO> ParaAvisar(IEnumerable<CobroReservadoDTO> reservas, DateTime hoy)
            => (reservas ?? Enumerable.Empty<CobroReservadoDTO>())
                .Where(r => r != null && string.Equals(r.Estado?.Trim(), ReglasEfectosLiquidados.ESTADO_RESERVADO, StringComparison.OrdinalIgnoreCase)
                    && r.Estrategia?.Trim() == ReglasEfectosLiquidados.ESTRATEGIA_RECIBO_GIRADO
                    && r.FechaLimiteAviso.HasValue && r.FechaLimiteAviso.Value.Date <= hoy.Date)
                .OrderBy(r => r.FechaLimiteAviso).ThenBy(r => r.Id)
                .ToList();

        public static string Asunto(IList<CobroReservadoDTO> reservas)
        {
            decimal total = reservas.Sum(r => r.ImporteCobro);
            return reservas.Count == 1
                ? $"Un cobro reservado de {ReglasEfectosLiquidados.Importe(total)} € sigue esperando una devolución que no llega"
                : $"{reservas.Count} cobros reservados ({ReglasEfectosLiquidados.Importe(total)} €) siguen esperando una devolución que no llega";
        }

        public const string QUE_HACER = "El cliente pagó un recibo que ya estaba girado, esperando que el banco lo devolviera, y la devolución no ha llegado: " +
            "el cliente lo ha pagado dos veces. Compruébelo en el banco y, si no va a venir, devuélvale el dinero o aplíquelo a otra deuda y libere la " +
            "reserva (POST api/Cobros/Reservados/{id}/Liberar). Si llega más tarde, se liquidará sola mientras la reserva siga viva.";
    }

    public class ResultadoAvisoCobrosReservados
    {
        public bool Avisado { get; set; }
        public string Motivo { get; set; }
        public List<CobroReservadoDTO> Avisadas { get; set; } = new List<CobroReservadoDTO>();
        public ResultadoLiquidarReservasDTO Liquidacion { get; set; }
    }

    public partial interface IRepositorioEfectosLiquidados
    {
        /// <summary>Las reservas, de un estado o todas (las vivas primero). Como mucho 500.</summary>
        Task<List<CobroReservadoDTO>> LeerReservas(string estado);

        /// <summary>Pasa a «Avisado» las que siguen «Reservado».</summary>
        Task MarcarAvisadas(IEnumerable<int> ids);

        /// <summary>Pasa a «Liberado» una reserva viva (con quién y por qué en Detalle). False si ya no estaba viva.</summary>
        Task<bool> Liberar(int id, string usuario, string motivo);
    }

    public partial class RepositorioEfectosLiquidadosSql
    {
        internal const string SQL_MARCAR_AVISADAS = "UPDATE dbo.CobrosReservados SET Estado = 'Avisado' WHERE Id = @id AND Estado = 'Reservado'";

        internal const string SQL_LIBERAR = @"
UPDATE dbo.CobrosReservados
SET Estado = 'Liberado', FechaResolucion = GETDATE(), Detalle = LEFT(ISNULL(Detalle, N'') + @mas, 1000)
WHERE Id = @id AND Estado IN ('Reservado', 'Avisado')";

        public Task<List<CobroReservadoDTO>> LeerReservas(string estado)
        {
            string filtro = string.IsNullOrWhiteSpace(estado) ? string.Empty : " WHERE Estado = @estado";
            string sql = SQL_COLUMNAS_RESERVA.Replace("SELECT Id,", "SELECT TOP 500 Id,") + filtro +
                " ORDER BY CASE WHEN Estado IN ('Reservado', 'Avisado') THEN 0 ELSE 1 END, Fecha DESC";
            return db.Database.SqlQuery<CobroReservadoDTO>(sql, new SqlParameter("@estado", estado?.Trim() ?? string.Empty)).ToListAsync();
        }

        public async Task MarcarAvisadas(IEnumerable<int> ids)
        {
            foreach (int id in ids ?? Enumerable.Empty<int>())
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_MARCAR_AVISADAS, new SqlParameter("@id", id)).ConfigureAwait(false);
            }
        }

        public async Task<bool> Liberar(int id, string usuario, string motivo)
        {
            string mas = $" {DateTime.Now:dd/MM/yyyy HH:mm}: liberada por {usuario}" + (string.IsNullOrWhiteSpace(motivo) ? "." : $": {motivo.Trim()}");
            int filas = await db.Database.ExecuteSqlCommandAsync(SQL_LIBERAR, new SqlParameter("@mas", mas), new SqlParameter("@id", id)).ConfigureAwait(false);
            return filas == 1;
        }
    }

    public partial class ServicioCobroEfectoLiquidado
    {
        /// <summary>GET api/Cobros/Reservados?estado= (Administración, Dirección e Informática).</summary>
        public async Task<List<CobroReservadoDTO>> Reservas(string estado)
        {
            if (!string.IsNullOrWhiteSpace(estado) && !ReglasEfectosLiquidados.ESTADOS.Contains(estado.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                throw new NestoBusinessException($"El estado «{estado}» no existe: {string.Join(", ", ReglasEfectosLiquidados.ESTADOS)}.");
            }
            await ComprobarTabla().ConfigureAwait(false);
            string normalizado = string.IsNullOrWhiteSpace(estado) ? null
                : ReglasEfectosLiquidados.ESTADOS.First(e => string.Equals(e, estado.Trim(), StringComparison.OrdinalIgnoreCase));
            return await repositorio.LeerReservas(normalizado).ConfigureAwait(false);
        }

        /// <summary>POST api/Cobros/Reservados/{id}/Liberar (ensayo por defecto). El cobro deja de estar reservado: pasa a saldo libre del cliente.</summary>
        public async Task<CobroReservadoDTO> Liberar(int id, bool ensayo, string motivo, string usuario)
        {
            await ComprobarTabla().ConfigureAwait(false);
            CobroReservadoDTO reserva = (await repositorio.LeerReservas(null).ConfigureAwait(false)).FirstOrDefault(r => r.Id == id);
            if (reserva == null)
            {
                throw new NestoBusinessException($"No existe la reserva {id}.") { StatusCode = HttpStatusCode.NotFound };
            }
            if (!ReglasEfectosLiquidados.EsViva(reserva.Estado))
            {
                throw new NestoBusinessException($"La reserva {id} ya no está viva ({reserva.Estado}): no hay nada que liberar.",
                    new ErrorContext { ErrorCode = "RESERVA_NO_VIVA" })
                { StatusCode = HttpStatusCode.Conflict };
            }
            if (ensayo)
            {
                return reserva;
            }
            if (!await repositorio.Liberar(id, usuario, motivo).ConfigureAwait(false))
            {
                throw new NestoBusinessException($"La reserva {id} ha cambiado mientras tanto. Recargue.", new ErrorContext { ErrorCode = "RESERVA_NO_VIVA" })
                { StatusCode = HttpStatusCode.Conflict };
            }
            reserva.Estado = ReglasEfectosLiquidados.ESTADO_LIBERADO;
            return reserva;
        }
    }

    /// <summary>
    /// A4 (Carlos 11/12/26): job recurrente <see cref="JOB_ID"/>, de lunes a viernes a las 8:40 y solo los laborables. Primero liquida lo
    /// que ya se haya devuelto (A3); después avisa a Administración (correo a administracion@ y campana a los del grupo) de los recibos
    /// girados cuya devolución no ha llegado en N días laborables, cada reserva UNA vez (pasa a «Avisado»). Sin la tabla, nada.
    /// </summary>
    public class AvisoCobrosReservadosJobsService
    {
        public const string JOB_ID = "cobros-reservados";
        public const string CRON = "40 8 * * 1-5";
        public const string TIPO_NOTIFICACION = "CobrosReservados";
        internal const string REMITENTE = "nesto@nuevavision.es";
        internal const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly IRepositorioEfectosLiquidados repositorio;
        private readonly Func<DateTime, bool> esLaborable;
        private readonly Func<MailMessage, bool> enviarCorreo;
        private readonly Func<string, NotificacionPushDTO, Task> campana;
        private readonly Func<List<string>> usuariosAdministracion;
        private readonly Action<Exception> registrador;

        internal AvisoCobrosReservadosJobsService(IRepositorioEfectosLiquidados repositorio, Func<DateTime, bool> esLaborable, Func<MailMessage, bool> enviarCorreo,
            Func<string, NotificacionPushDTO, Task> campana, Func<List<string>> usuariosAdministracion, Action<Exception> registrador = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.esLaborable = esLaborable ?? (_ => true);
            this.enviarCorreo = enviarCorreo ?? (_ => false);
            this.campana = campana ?? ((u, n) => Task.CompletedTask);
            this.usuariosAdministracion = usuariosAdministracion ?? (() => new List<string>());
            this.registrador = registrador ?? (e => ElmahHelper.Log(e));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento mandaría el correo dos veces.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    var correo = new ServicioCorreoElectronico();
                    var push = new ServicioNotificacionesPush();
                    var servicio = new AvisoCobrosReservadosJobsService(new RepositorioEfectosLiquidadosSql(db),
                        Novedades.RecordatoriosRespuestaNovedades.EsLaborableOficina,
                        correo.EnviarCorreoSMTP,
                        (u, n) => push.GuardarEnBuzonDeUsuario(u, Constantes.Aplicaciones.NESTO, n),
                        () => Verifactu.MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION));
                    _ = await servicio.EjecutarAsync(DateTime.Now).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} El job diario ha fallado: {ex.Message}", ex));
            }
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoAvisoCobrosReservados> EjecutarAsync(DateTime ahora)
        {
            var resultado = new ResultadoAvisoCobrosReservados();
            try
            {
                if (!esLaborable(ahora.Date))
                {
                    resultado.Motivo = "Hoy no es laborable.";
                    return resultado;
                }
                if (!await repositorio.ExisteTabla().ConfigureAwait(false))
                {
                    resultado.Motivo = "Falta dbo.CobrosReservados.";
                    return resultado;
                }
                resultado.Liquidacion = await new ServicioLiquidarCobrosReservados(repositorio, registrador)
                    .Liquidar(false, ServicioLiquidarCobrosReservados.USUARIO_SISTEMA).ConfigureAwait(false);

                List<CobroReservadoDTO> avisar = ReglaAvisoCobrosReservados.ParaAvisar(
                    await repositorio.LeerReservas(ReglasEfectosLiquidados.ESTADO_RESERVADO).ConfigureAwait(false), ahora);
                if (!avisar.Any())
                {
                    resultado.Motivo = "No hay cobros reservados que avisar.";
                    return resultado;
                }
                using (MailMessage mail = ConstruirCorreo(avisar))
                {
                    if (!enviarCorreo(mail))
                    {
                        // Sin correo no se marca: mañana se vuelve a intentar
                        registrador(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido mandar el aviso de {avisar.Count} cobros reservados."));
                        resultado.Motivo = "No se ha podido mandar el correo.";
                        return resultado;
                    }
                }
                NotificacionPushDTO notificacion = CrearNotificacion(avisar);
                foreach (string usuario in Normalizar(usuariosAdministracion()))
                {
                    try
                    {
                        await campana(usuario, notificacion).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        registrador(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido avisar en la campana a {usuario}: {ex.Message}", ex));
                    }
                }
                await repositorio.MarcarAvisadas(avisar.Select(r => r.Id)).ConfigureAwait(false);
                resultado.Avisado = true;
                resultado.Avisadas = avisar;
            }
            catch (Exception ex)
            {
                registrador(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} Error en el aviso diario: {ex.Message}", ex));
                resultado.Motivo = ex.Message;
            }
            return resultado;
        }

        private static IEnumerable<string> Normalizar(IEnumerable<string> usuarios)
            => (usuarios ?? Enumerable.Empty<string>())
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase);

        internal static NotificacionPushDTO CrearNotificacion(IList<CobroReservadoDTO> reservas) => new NotificacionPushDTO
        {
            Titulo = ReglaAvisoCobrosReservados.Asunto(reservas),
            Cuerpo = $"Clientes {string.Join(", ", reservas.Select(r => r.Cliente).Distinct().Take(10))}. El detalle y qué hacer, en el correo a administración.",
            Tipo = TIPO_NOTIFICACION,
            Datos = new Dictionary<string, string>
            {
                ["tipo"] = TIPO_NOTIFICACION,
                ["reservas"] = string.Join(",", reservas.Select(r => r.Id))
            }
        };

        internal static MailMessage ConstruirCorreo(IList<CobroReservadoDTO> reservas)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(REMITENTE, NOMBRE_REMITENTE),
                Subject = ReglaAvisoCobrosReservados.Asunto(reservas),
                Body = GenerarHtml(reservas),
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            mail.To.Add(Constantes.Correos.CORREO_ADMON);
            return mail;
        }

        internal static string GenerarHtml(IList<CobroReservadoDTO> reservas)
        {
            var sb = new StringBuilder();
            _ = sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<h2>{H(ReglaAvisoCobrosReservados.Asunto(reservas))}</h2>");
            _ = sb.AppendLine($"<p><b>Qué hacer:</b> {H(ReglaAvisoCobrosReservados.QUE_HACER)}</p>");
            _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
            _ = sb.AppendLine("<tr style='background:#eee;'><th>Reserva</th><th>Empresa</th><th>Cliente</th><th>Recibo</th><th>Remesa</th><th>Girado</th>" +
                "<th>Cobrado</th><th>Importe</th><th>Asiento</th><th>Límite</th><th>Quién</th></tr>");
            foreach (CobroReservadoDTO r in reservas)
            {
                _ = sb.AppendLine($"<tr><td>{r.Id}</td><td>{H(r.Empresa)}</td><td>{H(r.Cliente)}/{H(r.Contacto)}</td>" +
                    $"<td>{H(ReglasEfectosLiquidados.Referencia(r.Documento, r.Efecto))}</td><td>{r.Remesa}</td><td>{r.FechaGiro:dd/MM/yyyy}</td>" +
                    $"<td>{r.FechaCobro:dd/MM/yyyy}</td><td style='text-align:right;'>{ReglasEfectosLiquidados.Importe(r.ImporteCobro)} €</td>" +
                    $"<td>{r.Asiento}</td><td>{r.FechaLimiteAviso:dd/MM/yyyy}</td><td>{H(r.Usuario)}</td></tr>");
            }
            _ = sb.AppendLine("</table></body></html>");
            return sb.ToString();
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
