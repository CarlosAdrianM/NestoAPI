using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>Medida 2 de los prepagos (Carlos 01/12/26): un prepago sin facturar que se ha quedado sin pedido donde aplicarse.</summary>
    public class PrepagoHuerfanoDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string Concepto { get; set; }
        public DateTime? FechaCobro { get; set; }
        public DateTime FechaModificacion { get; set; }
        public string Usuario { get; set; }
        /// <summary><see cref="ReglaPrepagosHuerfanos.CASO_SIN_LINEAS"/>, <see cref="ReglaPrepagosHuerfanos.CASO_PEDIDO_NO_EXISTE"/> o <see cref="ReglaPrepagosHuerfanos.CASO_PEDIDO_FACTURADO"/>.</summary>
        public string Caso { get; set; }
        /// <summary>Solo en el caso «pedido facturado»: la última factura de sus líneas.</summary>
        public string FacturaDelPedido { get; set; }
        /// <summary>Pista barata de adónde se fueron las líneas: pedidos del mismo cliente con líneas vivas (los copiados de este, primero).</summary>
        public List<int> PosiblesDestinos { get; set; } = new List<int>();
        public string QueHacer { get; set; }
    }

    /// <summary>La fila que lee el vigilante: el prepago con lo justo de su pedido (cabecera y recuento de líneas por estado).</summary>
    public class FilaPrepagoVigilado
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string ConceptoAdicional { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaModificacion { get; set; }
        public DateTime? FechaCobro { get; set; }
        public string Cliente { get; set; }
        public bool PedidoExiste { get; set; }
        public int LineasVivas { get; set; }
        public int LineasFacturadas { get; set; }
        public int LineasPresupuesto { get; set; }
        public string UltimaFactura { get; set; }
    }

    /// <summary>
    /// Medida 2 de los prepagos (Carlos, Dirección, 01/12/26). LA REGLA (pura) de qué prepago es huérfano: sin facturar, con importe, de
    /// desde el 01/11/2026 (por FechaModificacion o FechaCobro: lo anterior lo cuadra el banco hasta el 31/10 y lo limpia el script del
    /// 01/12/26) y cuyo pedido no existe o no tiene ninguna línea viva (−1 a 2). Tres casos, dichos aparte:
    /// <list type="bullet">
    /// <item>SinLineas: el pedido existe pero sus líneas se fueron (o se borraron): el dinero está en una cabecera muerta;</item>
    /// <item>PedidoNoExiste: se borró la cabecera (Nesto viejo, un script) con el prepago dentro;</item>
    /// <item>PedidoFacturado: el pedido está facturado (todas sus líneas) y este prepago NO se aplicó en la factura.</item>
    /// </list>
    /// No cuentan: un pedido con solo presupuesto (−3), que puede convertirse, ni un prepago tocado en las últimas <see cref="HORAS_MARGEN"/>
    /// horas (el POST guarda líneas y prepago juntos, así que no hay hueco real; es solo prudencia).
    /// </summary>
    public static class ReglaPrepagosHuerfanos
    {
        public static readonly DateTime DESDE = new DateTime(2026, 11, 1);
        public const int HORAS_MARGEN = 2;

        public const string CASO_SIN_LINEAS = "SinLineas";
        public const string CASO_PEDIDO_NO_EXISTE = "PedidoNoExiste";
        public const string CASO_PEDIDO_FACTURADO = "PedidoFacturado";

        /// <summary>El caso, o null si no es huérfano.</summary>
        public static string Clasificar(FilaPrepagoVigilado fila, DateTime ahora)
        {
            if (fila == null || fila.Importe == 0)
            {
                return null;
            }
            if (fila.FechaModificacion < DESDE && (!fila.FechaCobro.HasValue || fila.FechaCobro.Value < DESDE))
            {
                return null;
            }
            if (fila.FechaModificacion > ahora.AddHours(-HORAS_MARGEN))
            {
                return null;
            }
            if (!fila.PedidoExiste)
            {
                return CASO_PEDIDO_NO_EXISTE;
            }
            if (fila.LineasVivas > 0 || fila.LineasPresupuesto > 0)
            {
                return null;
            }
            return fila.LineasFacturadas > 0 ? CASO_PEDIDO_FACTURADO : CASO_SIN_LINEAS;
        }

        public static string QueHacer(string caso)
        {
            switch (caso)
            {
                case CASO_PEDIDO_FACTURADO:
                    return "El pedido está facturado y este prepago no se aplicó: el dinero sigue en la cuenta del prepago, sin cruzar con el " +
                        "cliente. Compruebe la factura y, si no se cobró de otra forma, aplique el cobro en el extracto del cliente y avise a Informática " +
                        "para cerrar el prepago (que no se aplique dos veces).";
                case CASO_PEDIDO_NO_EXISTE:
                    return "El pedido ya no existe. Busque adónde fue lo que se cobró (otro pedido o una factura del cliente) y pase allí el " +
                        "prepago, o apunte el cobro a mano en el extracto del cliente.";
                default:
                    return "El pedido se ha quedado sin líneas. Pase el prepago al pedido donde acabaron las líneas (mire los posibles destinos) " +
                        "antes de que se facture; si ya se facturó, apunte el cobro a mano en el extracto del cliente.";
            }
        }

        public static string NombreCaso(string caso)
        {
            switch (caso)
            {
                case CASO_PEDIDO_FACTURADO: return "Pedido facturado y prepago sin aplicar";
                case CASO_PEDIDO_NO_EXISTE: return "El pedido no existe";
                default: return "Pedido sin líneas";
            }
        }

        public static PrepagoHuerfanoDTO Construir(FilaPrepagoVigilado fila, string caso, IEnumerable<int> posiblesDestinos) => new PrepagoHuerfanoDTO
        {
            Id = fila.Id,
            Empresa = fila.Empresa?.Trim(),
            Pedido = fila.Pedido,
            Cliente = fila.Cliente?.Trim(),
            Importe = fila.Importe,
            CuentaContable = fila.CuentaContable?.Trim(),
            Concepto = fila.ConceptoAdicional?.Trim(),
            FechaCobro = fila.FechaCobro,
            FechaModificacion = fila.FechaModificacion,
            Usuario = fila.Usuario?.Trim(),
            Caso = caso,
            FacturaDelPedido = caso == CASO_PEDIDO_FACTURADO ? fila.UltimaFactura?.Trim() : null,
            PosiblesDestinos = (posiblesDestinos ?? Enumerable.Empty<int>()).ToList(),
            QueHacer = QueHacer(caso)
        };
    }

    public interface ILectorPrepagosHuerfanos
    {
        /// <summary>Los prepagos sin facturar con importe tocados o cobrados desde <paramref name="desde"/>, con lo justo de su pedido.</summary>
        List<FilaPrepagoVigilado> Leer(DateTime desde);
        /// <summary>Hasta 3 pedidos del cliente con líneas vivas, los copiados del pedido (PedidoOrigen) primero y luego los más cercanos.</summary>
        List<int> PosiblesDestinos(string empresa, string cliente, int pedido);
    }

    /// <summary>
    /// Medida 2: la lectura, barata. Parte de los prepagos sin facturar (pocos) y mira las líneas de CADA pedido por su clave (Empresa,
    /// Número: el principio de la clave primaria de LinPedidoVta), sin recorrer LinPedidoVta. FechaCobro (#860) está fuera del EDMX: sin
    /// la columna, solo por FechaModificacion.
    /// </summary>
    public class LectorPrepagosHuerfanosSql : ILectorPrepagosHuerfanos
    {
        internal const string SQL_LEER_PLANTILLA = @"SELECT p.Id, p.Empresa, p.Pedido, p.Importe, p.CuentaContable, p.ConceptoAdicional, p.Usuario, p.FechaModificacion,
       {0} AS FechaCobro,
       c.[Nº Cliente] AS Cliente,
       CAST(CASE WHEN c.Número IS NULL THEN 0 ELSE 1 END AS bit) AS PedidoExiste,
       ISNULL(l.LineasVivas, 0) AS LineasVivas,
       ISNULL(l.LineasFacturadas, 0) AS LineasFacturadas,
       ISNULL(l.LineasPresupuesto, 0) AS LineasPresupuesto,
       l.UltimaFactura
FROM dbo.Prepagos p
LEFT JOIN dbo.CabPedidoVta c ON c.Empresa = p.Empresa AND c.Número = p.Pedido
OUTER APPLY (
    SELECT SUM(CASE WHEN x.Estado BETWEEN -1 AND 2 THEN 1 ELSE 0 END) AS LineasVivas,
           SUM(CASE WHEN x.Estado >= 4 THEN 1 ELSE 0 END) AS LineasFacturadas,
           SUM(CASE WHEN x.Estado = -3 THEN 1 ELSE 0 END) AS LineasPresupuesto,
           MAX(x.[Nº Factura]) AS UltimaFactura
    FROM dbo.LinPedidoVta x
    WHERE x.Empresa = p.Empresa AND x.Número = p.Pedido
) l
WHERE p.Factura IS NULL AND p.Importe <> 0
  AND ({1})";

        internal static string SqlLeer(bool conFechaCobro) => string.Format(SQL_LEER_PLANTILLA,
            conFechaCobro ? "p.FechaCobro" : "CAST(NULL AS date)",
            conFechaCobro ? "p.FechaModificacion >= @desde OR p.FechaCobro >= @desde" : "p.FechaModificacion >= @desde");

        internal const string SQL_POSIBLES_DESTINOS = @"SELECT TOP 3 c.Número
FROM dbo.CabPedidoVta c
WHERE c.Empresa = @empresa AND c.[Nº Cliente] = @cliente AND c.Número <> @pedido
  AND EXISTS (SELECT 1 FROM dbo.LinPedidoVta x WHERE x.Empresa = c.Empresa AND x.Número = c.Número AND x.Estado BETWEEN -1 AND 2)
ORDER BY CASE WHEN c.PedidoOrigen = @pedido THEN 0 ELSE 1 END, ABS(c.Número - @pedido)";

        private readonly NVEntities db;

        public LectorPrepagosHuerfanosSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public List<FilaPrepagoVigilado> Leer(DateTime desde)
        {
            bool conFechaCobro = ColumnasOpcionales.Existen(db, "Prepagos", "FechaCobro");
            return db.Database.SqlQuery<FilaPrepagoVigilado>(SqlLeer(conFechaCobro), new SqlParameter("@desde", desde)).ToList();
        }

        public List<int> PosiblesDestinos(string empresa, string cliente, int pedido)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente))
            {
                return new List<int>();
            }
            return db.Database.SqlQuery<int>(SQL_POSIBLES_DESTINOS,
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@cliente", cliente),
                    new SqlParameter("@pedido", pedido))
                .ToList();
        }
    }

    /// <summary>Medida 2: la consulta (para el endpoint y el job).</summary>
    public class ConsultaPrepagosHuerfanos
    {
        private readonly ILectorPrepagosHuerfanos lector;

        public ConsultaPrepagosHuerfanos(ILectorPrepagosHuerfanos lector)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
        }

        public List<PrepagoHuerfanoDTO> Huerfanos(DateTime ahora)
        {
            var resultado = new List<PrepagoHuerfanoDTO>();
            foreach (FilaPrepagoVigilado fila in lector.Leer(ReglaPrepagosHuerfanos.DESDE))
            {
                string caso = ReglaPrepagosHuerfanos.Clasificar(fila, ahora);
                if (caso == null)
                {
                    continue;
                }
                List<int> destinos = new List<int>();
                if (caso != ReglaPrepagosHuerfanos.CASO_PEDIDO_FACTURADO)
                {
                    try
                    {
                        destinos = lector.PosiblesDestinos(fila.Empresa?.Trim(), fila.Cliente?.Trim(), fila.Pedido);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Prepagos huérfanos] No se han podido buscar los posibles destinos del prepago {fila.Id}: {ex.Message}", ex));
                    }
                }
                resultado.Add(ReglaPrepagosHuerfanos.Construir(fila, caso, destinos));
            }
            return resultado.OrderBy(h => h.Caso).ThenBy(h => h.Empresa).ThenBy(h => h.Pedido).ToList();
        }
    }

    /// <summary>Qué ha hecho el vigilante un día (para los tests y el rastro).</summary>
    public class ResultadoVigilantePrepagos
    {
        public bool Avisado { get; set; }
        public string Motivo { get; set; }
        public List<PrepagoHuerfanoDTO> Nuevos { get; set; } = new List<PrepagoHuerfanoDTO>();
        public IList<string> CorreosA { get; set; } = new List<string>();
        public IList<string> CampanaA { get; set; } = new List<string>();
    }

    /// <summary>
    /// Medida 2 de los prepagos (Carlos, Dirección, 01/12/26): job recurrente <see cref="JOB_ID"/>, de lunes a viernes a las 7:20 y solo los
    /// laborables (calendario de festivos #779, Algete). Busca los prepagos huérfanos (<see cref="ReglaPrepagosHuerfanos"/>) y avisa a
    /// Administración (correo a administracion@ y campana a los miembros del grupo Administración) de los que no se hayan avisado ya: cada
    /// prepago se avisa UNA vez (rastro por prepago en Modificaciones, Tabla <see cref="TABLA_RASTRO"/>, Anterior «Id:n»). Si no hay
    /// ninguno nuevo, no manda nada. A demanda: GET api/Prepagos/Huerfanos. Un fallo nunca rompe nada (ELMAH).
    /// </summary>
    public class VigilantePrepagosHuerfanosJobsService
    {
        public const string JOB_ID = "prepagos-huerfanos";
        /// <summary>De lunes a viernes a las 7:20 (y solo si es laborable).</summary>
        public const string CRON = "20 7 * * 1-5";
        public const string TIPO_NOTIFICACION = "PrepagosHuerfanos";
        internal const string TABLA_RASTRO = "PrepagosHuerfanos";
        internal const string REMITENTE = "nesto@nuevavision.es";
        internal const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly ConsultaPrepagosHuerfanos consulta;
        private readonly Func<DateTime, bool> esLaborable;
        private readonly Func<HashSet<int>> yaAvisados;
        private readonly Action<IEnumerable<PrepagoHuerfanoDTO>> apuntar;
        private readonly IServicioCorreoElectronico correo;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly Func<List<string>> usuariosAdministracion;

        internal VigilantePrepagosHuerfanosJobsService(ConsultaPrepagosHuerfanos consulta, Func<DateTime, bool> esLaborable,
            Func<HashSet<int>> yaAvisados, Action<IEnumerable<PrepagoHuerfanoDTO>> apuntar, IServicioCorreoElectronico correo,
            IServicioNotificacionesPush notificaciones, Func<List<string>> usuariosAdministracion)
        {
            this.consulta = consulta ?? throw new ArgumentNullException(nameof(consulta));
            this.esLaborable = esLaborable ?? RecordatoriosRespuestaNovedades.EsLaborableOficina;
            this.yaAvisados = yaAvisados ?? (() => new HashSet<int>());
            this.apuntar = apuntar ?? (_ => { });
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.usuariosAdministracion = usuariosAdministracion ?? (() => new List<string>());
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento mandaría el correo dos veces.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    _ = await Crear(db).AvisarAsync(DateTime.Now).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos huérfanos] El vigilante diario ha fallado: {ex.Message}", ex));
            }
        }

        internal static VigilantePrepagosHuerfanosJobsService Crear(NVEntities db)
        {
            return new VigilantePrepagosHuerfanosJobsService(
                new ConsultaPrepagosHuerfanos(new LectorPrepagosHuerfanosSql(db)),
                RecordatoriosRespuestaNovedades.EsLaborableOficina,
                () =>
                {
                    DateTime desde = ReglaPrepagosHuerfanos.DESDE;
                    // Fecha >= DESDE acota la lectura de Modificaciones.
                    return new HashSet<int>(db.Modificaciones
                        .Where(m => m.Fecha >= desde && m.Tabla == TABLA_RASTRO)
                        .Select(m => m.Anterior)
                        .ToList()
                        .Select(IdDeClave)
                        .Where(id => id.HasValue)
                        .Select(id => id.Value));
                },
                avisados =>
                {
                    foreach (PrepagoHuerfanoDTO h in avisados)
                    {
                        _ = db.Modificaciones.Add(new Modificacion
                        {
                            Tabla = TABLA_RASTRO,
                            Anterior = Clave(h.Id),
                            Nuevo = $"{ReglaPrepagosHuerfanos.NombreCaso(h.Caso)}: pedido {h.Pedido} ({h.Empresa}), cliente {h.Cliente}, {h.Importe:N2} €, «{h.Concepto}»",
                            Usuario = "NestoAPI"
                        });
                    }
                    _ = db.SaveChanges();
                },
                new ServicioCorreoElectronico(),
                new ServicioNotificacionesPush(),
                () => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION));
        }

        internal static string Clave(int id) => "Id:" + id;

        internal static int? IdDeClave(string clave)
        {
            if (clave == null || !clave.StartsWith("Id:", StringComparison.Ordinal))
            {
                return null;
            }
            return int.TryParse(clave.Substring(3), out int id) ? id : (int?)null;
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoVigilantePrepagos> AvisarAsync(DateTime ahora)
        {
            var resultado = new ResultadoVigilantePrepagos();
            try
            {
                if (!esLaborable(ahora.Date))
                {
                    resultado.Motivo = "Hoy no es laborable.";
                    return resultado;
                }
                HashSet<int> avisados = yaAvisados() ?? new HashSet<int>();
                List<PrepagoHuerfanoDTO> nuevos = consulta.Huerfanos(ahora).Where(h => !avisados.Contains(h.Id)).ToList();
                resultado.Nuevos = nuevos;
                if (!nuevos.Any())
                {
                    resultado.Motivo = "No hay prepagos huérfanos nuevos.";
                    return resultado;
                }

                Enviar(ConstruirCorreo(nuevos), resultado);
                NotificacionPushDTO notificacion = CrearNotificacion(nuevos);
                foreach (string usuario in Normalizar(usuariosAdministracion()))
                {
                    await Campana(usuario, notificacion, resultado).ConfigureAwait(false);
                }
                resultado.Avisado = true;
                try
                {
                    apuntar(nuevos);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Prepagos huérfanos] No se ha podido dejar el rastro del aviso: {ex.Message}", ex));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos huérfanos] Error en el vigilante: {ex.Message}", ex));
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

        private async Task Campana(string usuario, NotificacionPushDTO notificacion, ResultadoVigilantePrepagos resultado)
        {
            try
            {
                await notificaciones.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                resultado.CampanaA.Add(usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos huérfanos] No se ha podido avisar en la campana a {usuario}: {ex.Message}", ex));
            }
        }

        private void Enviar(MailMessage mail, ResultadoVigilantePrepagos resultado)
        {
            try
            {
                using (mail)
                {
                    if (correo.EnviarCorreoSMTP(mail))
                    {
                        foreach (MailAddress a in mail.To)
                        {
                            resultado.CorreosA.Add(a.Address);
                        }
                    }
                    else
                    {
                        ElmahHelper.Log(new Exception($"[Prepagos huérfanos] No se ha podido mandar el correo a {string.Join(", ", mail.To.Select(a => a.Address))}."));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Prepagos huérfanos] Error al mandar el correo: {ex.Message}", ex));
            }
        }

        internal static string Asunto(IList<PrepagoHuerfanoDTO> huerfanos)
        {
            decimal total = huerfanos.Sum(h => h.Importe);
            return huerfanos.Count == 1
                ? $"Un prepago de {total:N2} € se ha quedado sin pedido donde aplicarse"
                : $"{huerfanos.Count} prepagos ({total:N2} €) se han quedado sin pedido donde aplicarse";
        }

        internal static NotificacionPushDTO CrearNotificacion(IList<PrepagoHuerfanoDTO> huerfanos)
        {
            string pedidos = string.Join(", ", huerfanos.Select(h => h.Pedido).Distinct().Take(10));
            return new NotificacionPushDTO
            {
                Titulo = Asunto(huerfanos),
                Cuerpo = $"Pedidos {pedidos}{(huerfanos.Select(h => h.Pedido).Distinct().Count() > 10 ? "…" : string.Empty)}. Es dinero ya cobrado que no se " +
                    "contabilizará si nadie lo pasa a su pedido. El detalle y qué hacer, en el correo a administración.",
                Tipo = TIPO_NOTIFICACION,
                Datos = new Dictionary<string, string>
                {
                    ["tipo"] = TIPO_NOTIFICACION,
                    ["prepagos"] = huerfanos.Count.ToString(),
                    ["pedidos"] = string.Join(",", huerfanos.Select(h => h.Pedido).Distinct())
                }
            };
        }

        internal static MailMessage ConstruirCorreo(IList<PrepagoHuerfanoDTO> huerfanos)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(REMITENTE, NOMBRE_REMITENTE),
                Subject = Asunto(huerfanos),
                Body = GenerarHtml(huerfanos),
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            mail.To.Add(Constantes.Correos.CORREO_ADMON);
            return mail;
        }

        internal static string GenerarHtml(IList<PrepagoHuerfanoDTO> huerfanos)
        {
            var sb = new StringBuilder();
            _ = sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<h2>{H(Asunto(huerfanos))}</h2>");
            _ = sb.AppendLine("<p>Un prepago es dinero ya cobrado (tarjeta, la app, Amazon, la tienda online, una financiera, una transferencia…) que se " +
                "contabiliza cuando se factura su pedido. Estos se han quedado en un pedido donde ya no se van a aplicar. Cada prepago se avisa una sola vez; " +
                "la lista completa, en cualquier momento, en Nesto (api/Prepagos/Huerfanos).</p>");
            foreach (IGrouping<string, PrepagoHuerfanoDTO> grupo in huerfanos.GroupBy(h => h.Caso))
            {
                _ = sb.AppendLine($"<h3>{H(ReglaPrepagosHuerfanos.NombreCaso(grupo.Key))} ({grupo.Count()})</h3>");
                _ = sb.AppendLine($"<p><b>Qué hacer:</b> {H(ReglaPrepagosHuerfanos.QueHacer(grupo.Key))}</p>");
                _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
                _ = sb.AppendLine("<tr style='background:#eee;'><th>Empresa</th><th>Pedido</th><th>Cliente</th><th>Importe</th><th>Cuenta</th><th>Concepto</th>" +
                    "<th>Fecha de cobro</th><th>Factura del pedido</th><th>Posibles destinos</th></tr>");
                foreach (PrepagoHuerfanoDTO h in grupo)
                {
                    string fecha = (h.FechaCobro ?? h.FechaModificacion).ToString("dd/MM/yyyy") + (h.FechaCobro.HasValue ? string.Empty : " (apunte)");
                    _ = sb.AppendLine($"<tr><td>{H(h.Empresa)}</td><td>{h.Pedido}</td><td>{H(h.Cliente)}</td><td style='text-align:right;'>{h.Importe:N2} €</td>" +
                        $"<td>{H(h.CuentaContable)}</td><td>{H(h.Concepto)}</td><td>{fecha}</td><td>{H(h.FacturaDelPedido)}</td>" +
                        $"<td>{H(string.Join(", ", h.PosiblesDestinos))}</td></tr>");
                }
                _ = sb.AppendLine("</table>");
            }
            _ = sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
