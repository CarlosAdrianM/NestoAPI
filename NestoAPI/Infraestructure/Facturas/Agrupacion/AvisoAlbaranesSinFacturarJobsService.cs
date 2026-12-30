using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>Carlos 01/12/26: qué ha hecho el aviso de un día (para los tests y el rastro).</summary>
    public class ResultadoAvisoAlbaranesSinFacturar
    {
        public bool Avisado { get; set; }
        /// <summary>Por qué no ha avisado (fuera de los días 8-15, festivo, ya avisado hoy, nada pendiente).</summary>
        public string Motivo { get; set; }
        public InformeAlbaranesSinFacturar Informe { get; set; }
        public IList<string> CorreosA { get; set; } = new List<string>();
        public IList<string> CampanaA { get; set; } = new List<string>();
    }

    /// <summary>
    /// Carlos 01/12/26 (RD 1619/2012, art. 11: lo entregado a un profesional se factura antes del día 16 del mes siguiente): job
    /// recurrente <see cref="JOB_ID"/>, diario a las 8:00, que SOLO actúa los laborables (calendario de festivos #779, Algete) del 8 al
    /// 15. Busca los albaranes del MES ANTERIOR que siguen sin facturar (empresas 1 y 3) y avisa (correo y campana):
    /// <list type="bullet">
    /// <item>a Facturación: correo a administracion@ con copia a Alfredo (no hay buzón de Facturación; Alfredo lanza el fin de mes) y
    /// campana a los miembros de los grupos Facturación y Administración del dominio, con TODO: retenidos (quién y por qué), no
    /// retenidos y, aparte, los albaranes a 0 €;</item>
    /// <item>a cada usuario que retuvo, solo lo suyo (campana y correo a su CorreoDefecto, si lo tiene).</item>
    /// </list>
    /// Novedad 1811 (30/12/26): a Facturación, también los pedidos «Al completar» sin completar (los que quedaron sin decidir y lo que les pasará en el
    /// cierre siguiente), aunque no quede ningún albarán del mes anterior.
    /// Dice cuántos días quedan hasta el 15 (el 15, que es el último). Una vez por día (rastro en Modificaciones). No factura nada. Un
    /// fallo nunca rompe nada (ELMAH).
    /// </summary>
    public class AvisoAlbaranesSinFacturarJobsService
    {
        public const string JOB_ID = "fin-de-mes-albaranes-pendientes";
        /// <summary>Todos los días a las 8:00 (solo actúa los laborables del 8 al 15).</summary>
        public const string CRON = "0 8 * * *";
        public const string TIPO_NOTIFICACION = "FinDeMesAlbaranesPendientes";
        internal const string TABLA_RASTRO = "AvisoAlbaranesSinFacturar";
        internal const string REMITENTE = "nesto@nuevavision.es";
        internal const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly ConsultaAlbaranesSinFacturar consulta;
        private readonly Func<DateTime, bool> esLaborable;
        private readonly Func<DateTime, bool> yaAvisado;
        private readonly Action<DateTime, string> apuntar;
        private readonly IServicioCorreoElectronico correo;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly Func<List<string>> usuariosFacturacion;
        private readonly Func<string, string> correoDeUsuario;
        private readonly Func<DateTime, AvisoAlCompletarFinDeMes> alCompletar;

        internal AvisoAlbaranesSinFacturarJobsService(ConsultaAlbaranesSinFacturar consulta, Func<DateTime, bool> esLaborable,
            Func<DateTime, bool> yaAvisado, Action<DateTime, string> apuntar, IServicioCorreoElectronico correo,
            IServicioNotificacionesPush notificaciones, Func<List<string>> usuariosFacturacion, Func<string, string> correoDeUsuario,
            Func<DateTime, AvisoAlCompletarFinDeMes> alCompletar = null)
        {
            this.consulta = consulta ?? throw new ArgumentNullException(nameof(consulta));
            this.esLaborable = esLaborable ?? RecordatoriosRespuestaNovedades.EsLaborableOficina;
            this.yaAvisado = yaAvisado ?? (_ => false);
            this.apuntar = apuntar ?? ((_, __) => { });
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.usuariosFacturacion = usuariosFacturacion ?? (() => new List<string>());
            this.correoDeUsuario = correoDeUsuario ?? (_ => null);
            this.alCompletar = alCompletar ?? (_ => null);
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento mandaría el correo dos veces.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    _ = await Crear(db).AvisarAsync(DateTime.Today).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] El aviso diario ha fallado: {ex.Message}", ex));
            }
        }

        internal static AvisoAlbaranesSinFacturarJobsService Crear(NVEntities db)
        {
            return new AvisoAlbaranesSinFacturarJobsService(
                new ConsultaAlbaranesSinFacturar(new LectorAlbaranesSinFacturarEf(db), new RepositorioRetencionesFinDeMesSql()),
                RecordatoriosRespuestaNovedades.EsLaborableOficina,
                hoy => YaAvisado(db, hoy),
                (hoy, resumen) =>
                {
                    _ = db.Modificaciones.Add(new Modificacion { Tabla = TABLA_RASTRO, Anterior = Clave(hoy), Nuevo = resumen, Usuario = "NestoAPI" });
                    _ = db.SaveChanges();
                },
                new ServicioCorreoElectronico(),
                new ServicioNotificacionesPush(),
                () => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.FACTURACION)
                    .Concat(MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION)).ToList(),
                usuario =>
                {
                    string sinDominio = ReglaRetencionFinDeMes.SinDominio(usuario);
                    return db.ParametrosUsuario
                        .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == sinDominio && p.Clave == Parametros.Claves.CorreoDefecto)
                        .Select(p => p.Valor).FirstOrDefault()?.Trim();
                },
                mes => new ServicioAlCompletarFinDeMes(db).ParaAviso(ConsultaAlbaranesSinFacturar.EMPRESAS_AVISO, mes));
        }

        /// <summary>
        /// La comprobación de «ya avisado hoy» (solo lectura). Aparte para que la mida la medición de consultas (Carlos 01/12/26).
        /// </summary>
        internal static bool YaAvisado(NVEntities db, DateTime hoy)
        {
            string clave = Clave(hoy);
            DateTime desde = hoy.Date;
            // Fecha >= hoy acota la lectura de Modificaciones (como el resumen semanal de calidad).
            return db.Modificaciones.Any(m => m.Fecha >= desde && m.Tabla == TABLA_RASTRO && m.Anterior == clave);
        }

        internal static string Clave(DateTime hoy) => hoy.ToString("yyyy-MM-dd");

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoAvisoAlbaranesSinFacturar> AvisarAsync(DateTime hoy)
        {
            var resultado = new ResultadoAvisoAlbaranesSinFacturar();
            try
            {
                if (!ReglaRetencionFinDeMes.TocaAvisar(hoy, esLaborable))
                {
                    resultado.Motivo = $"Solo avisa los laborables del {ReglaRetencionFinDeMes.DIA_PRIMER_AVISO} al {ReglaRetencionFinDeMes.DIA_TOPE}.";
                    return resultado;
                }
                if (yaAvisado(hoy.Date))
                {
                    resultado.Motivo = "Ya se ha avisado hoy.";
                    return resultado;
                }
                DateTime mes = ReglaRetencionFinDeMes.MesAnterior(hoy);
                InformeAlbaranesSinFacturar informe = consulta.Informe(ConsultaAlbaranesSinFacturar.EMPRESAS_AVISO, mes, hoy);
                resultado.Informe = informe;
                informe.AlCompletar = LeerAlCompletar(mes);
                if (informe.Albaranes == 0 && informe.AlCompletar == null)
                {
                    resultado.Motivo = "No queda ningún albarán del mes anterior sin facturar.";
                    return resultado;
                }

                // A Facturación, todo.
                Enviar(ConstruirCorreo(informe, null, new[] { Constantes.Correos.CORREO_ADMON }, new[] { Constantes.Correos.JEFE_ALMACEN }), resultado);
                NotificacionPushDTO notificacion = CrearNotificacion(informe, null);
                foreach (string usuario in Normalizar(usuariosFacturacion()))
                {
                    await Campana(usuario, notificacion, resultado).ConfigureAwait(false);
                }

                // A cada uno que retuvo, lo suyo.
                foreach (IGrouping<string, ClienteAlbaranesSinFacturar> porUsuario in informe.Retenidos
                    .GroupBy(c => (c.Usuario ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Key.Length > 0))
                {
                    InformeAlbaranesSinFacturar suyo = SoloDe(informe, porUsuario.ToList());
                    string usuario = porUsuario.Key.Contains("\\") ? porUsuario.Key : DOMINIO + porUsuario.Key;
                    await Campana(usuario, CrearNotificacion(suyo, porUsuario.Key), resultado).ConfigureAwait(false);
                    string suCorreo = null;
                    try
                    {
                        suCorreo = correoDeUsuario(porUsuario.Key);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] No se ha podido leer el correo de {porUsuario.Key}: {ex.Message}", ex));
                    }
                    if (!string.IsNullOrWhiteSpace(suCorreo))
                    {
                        Enviar(ConstruirCorreo(suyo, porUsuario.Key, new[] { suCorreo }, null), resultado);
                    }
                }

                resultado.Avisado = true;
                try
                {
                    apuntar(hoy.Date, $"{informe.Albaranes} albaranes de {ReglaRetencionFinDeMes.NombreMes(mes)} sin facturar ({informe.Retenidos.Count} clientes retenidos, {informe.NoRetenidos.Count} sin retener, {informe.AlbaranesBaseCero.Count} a 0 €); días hasta el tope: {informe.DiasHastaTope}."
                        + (informe.AlCompletar == null ? string.Empty : $" «Al completar» sin completar: {informe.AlCompletar.Resumen()}."));
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] No se ha podido dejar el rastro del aviso: {ex.Message}", ex));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] Error en el aviso: {ex.Message}", ex));
                resultado.Motivo = ex.Message;
            }
            return resultado;
        }

        /// <summary>Null si no hay nada que decir. Si no se puede leer, el aviso de siempre sale igual (ELMAH).</summary>
        private AvisoAlCompletarFinDeMes LeerAlCompletar(DateTime mes)
        {
            try
            {
                AvisoAlCompletarFinDeMes aviso = alCompletar(mes);
                return aviso == null || aviso.Total == 0 ? null : aviso;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] No se han podido leer los pedidos «Al completar» sin completar: {ex.Message}", ex));
                return null;
            }
        }

        private static InformeAlbaranesSinFacturar SoloDe(InformeAlbaranesSinFacturar informe, List<ClienteAlbaranesSinFacturar> retenidos)
        {
            List<AlbaranSinFacturar> albaranes = retenidos.SelectMany(c => c.Albaranes).ToList();
            return new InformeAlbaranesSinFacturar
            {
                Mes = informe.Mes,
                FechaTope = informe.FechaTope,
                DiasHastaTope = informe.DiasHastaTope,
                Texto = informe.Texto,
                Retenidos = retenidos,
                AlbaranesBaseCero = albaranes.Where(a => a.BaseCero).ToList(),
                Albaranes = albaranes.Count,
                Base = albaranes.Sum(a => a.Base)
            };
        }

        private static IEnumerable<string> Normalizar(IEnumerable<string> usuarios)
            => (usuarios ?? Enumerable.Empty<string>())
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase);

        private async Task Campana(string usuario, NotificacionPushDTO notificacion, ResultadoAvisoAlbaranesSinFacturar resultado)
        {
            try
            {
                await notificaciones.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                resultado.CampanaA.Add(usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] No se ha podido avisar en la campana a {usuario}: {ex.Message}", ex));
            }
        }

        private void Enviar(MailMessage mail, ResultadoAvisoAlbaranesSinFacturar resultado)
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
                        ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] No se ha podido mandar el correo a {string.Join(", ", mail.To.Select(a => a.Address))}."));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, albaranes sin facturar] Error al mandar el correo: {ex.Message}", ex));
            }
        }

        internal static string Asunto(InformeAlbaranesSinFacturar informe, string usuarioQueRetuvo)
        {
            if (informe.Albaranes == 0 && informe.AlCompletar != null)
            {
                return $"Pedidos «Al completar el pedido» sin completar: {informe.AlCompletar.Resumen(", ")}";
            }
            string ultimo = informe.DiasHastaTope == 0 ? "ÚLTIMO DÍA: " : string.Empty;
            string quedan = informe.DiasHastaTope > 0 ? $" (quedan {informe.DiasHastaTope} {(informe.DiasHastaTope == 1 ? "día" : "días")})" : string.Empty;
            return usuarioQueRetuvo == null
                ? $"{ultimo}{informe.Albaranes} albaranes de {ReglaRetencionFinDeMes.NombreMes(informe.Mes)} sin facturar: tope el {informe.FechaTope:dd/MM}{quedan}"
                : $"{ultimo}Sus clientes retenidos del fin de mes: tope el {informe.FechaTope:dd/MM}{quedan}";
        }

        internal static NotificacionPushDTO CrearNotificacion(InformeAlbaranesSinFacturar informe, string usuarioQueRetuvo)
        {
            string cuerpo = usuarioQueRetuvo == null
                ? $"Quedan {informe.Albaranes} albaranes de {ReglaRetencionFinDeMes.NombreMes(informe.Mes)} sin facturar ({informe.Retenidos.Count} clientes retenidos y {informe.NoRetenidos.Count} sin retener). {informe.Texto}"
                : $"Tiene retenidos {informe.Retenidos.Count} {(informe.Retenidos.Count == 1 ? "cliente" : "clientes")} con {informe.Albaranes} albaranes de {ReglaRetencionFinDeMes.NombreMes(informe.Mes)} sin facturar. {informe.Texto}";
            if (informe.AlCompletar != null)
            {
                cuerpo = (informe.Albaranes == 0 ? string.Empty : cuerpo + " ") + $"Pedidos «Al completar el pedido» sin completar: {informe.AlCompletar.Resumen()}.";
            }
            return new NotificacionPushDTO
            {
                Titulo = Asunto(informe, usuarioQueRetuvo),
                Cuerpo = cuerpo,
                Tipo = TIPO_NOTIFICACION,
                Datos = new Dictionary<string, string>
                {
                    ["tipo"] = TIPO_NOTIFICACION,
                    ["mes"] = informe.Mes.ToString("yyyy-MM"),
                    ["albaranes"] = informe.Albaranes.ToString(),
                    ["diasHastaTope"] = informe.DiasHastaTope.ToString()
                }
            };
        }

        internal static MailMessage ConstruirCorreo(InformeAlbaranesSinFacturar informe, string usuarioQueRetuvo, IEnumerable<string> para, IEnumerable<string> copia)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(REMITENTE, NOMBRE_REMITENTE),
                Subject = Asunto(informe, usuarioQueRetuvo),
                Body = GenerarHtml(informe, usuarioQueRetuvo),
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            foreach (string a in para ?? Enumerable.Empty<string>())
            {
                mail.To.Add(a);
            }
            foreach (string c in copia ?? Enumerable.Empty<string>())
            {
                mail.CC.Add(c);
            }
            return mail;
        }

        internal static string GenerarHtml(InformeAlbaranesSinFacturar informe, string usuarioQueRetuvo)
        {
            var sb = new StringBuilder();
            _ = sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<h2>{H(Asunto(informe, usuarioQueRetuvo))}</h2>");
            if (informe.Albaranes > 0)
            {
                _ = sb.AppendLine($"<p><b>{H(informe.Texto)}</b></p>");
                _ = sb.AppendLine("<p>Lo entregado a un profesional debe facturarse antes del día 16 del mes siguiente (RD 1619/2012, art. 11) y una factura " +
                    "que agrupa albaranes solo puede juntar los de un mismo mes natural (art. 13). Este aviso no factura nada.</p>");
            }
            if (informe.Retenidos.Any())
            {
                _ = sb.AppendLine($"<h3>Retenidos ({informe.Retenidos.Count})</h3>");
                Tabla(sb, informe.Retenidos, true);
            }
            if (usuarioQueRetuvo == null && informe.NoRetenidos.Any())
            {
                _ = sb.AppendLine($"<h3>Sin retener ({informe.NoRetenidos.Count})</h3>");
                Tabla(sb, informe.NoRetenidos, false);
            }
            if (informe.AlbaranesBaseCero.Any())
            {
                _ = sb.AppendLine($"<h3>Albaranes a 0 € ({informe.AlbaranesBaseCero.Count})</h3>");
                _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
                _ = sb.AppendLine("<tr style='background:#eee;'><th>Empresa</th><th>Cliente</th><th>Albarán</th><th>Fecha</th><th>Pedido</th></tr>");
                foreach (AlbaranSinFacturar a in informe.AlbaranesBaseCero)
                {
                    _ = sb.AppendLine($"<tr><td>{H(a.Empresa)}</td><td>{H(a.Cliente)}</td><td>{a.Numero}</td><td>{a.Fecha:dd/MM/yyyy}</td><td>{a.Pedido}</td></tr>");
                }
                _ = sb.AppendLine("</table>");
            }
            if (informe.AlCompletar != null)
            {
                string siguiente = ReglaRetencionFinDeMes.NombreMes(informe.AlCompletar.Cierre.AddMonths(1));
                TablaAlCompletar(sb, $"«Al completar el pedido» pendientes de decidir ({informe.AlCompletar.PendientesDeDecidir.Count})",
                    "Decida en la vista previa del fin de mes si se quedan otro mes o se factura lo servido. Si nadie lo decide, "
                    + $"en el fin de mes de {siguiente} se facturará lo servido.", informe.AlCompletar.PendientesDeDecidir);
                TablaAlCompletar(sb, $"«Al completar el pedido»: se facturará lo servido en {siguiente} ({informe.AlCompletar.SeFacturanElSiguiente.Count})",
                    "Si no se completan antes, el fin de mes facturará lo servido y lo que falta seguirá en el pedido.", informe.AlCompletar.SeFacturanElSiguiente);
                TablaAlCompletar(sb, $"«Al completar el pedido»: habrá que decidir en {siguiente} ({informe.AlCompletar.HabraQueDecidir.Count})",
                    "Si no se completan antes, el fin de mes preguntará si se quedan otro mes o se factura lo servido.", informe.AlCompletar.HabraQueDecidir);
            }
            _ = sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        private static void TablaAlCompletar(StringBuilder sb, string titulo, string explicacion, IList<PedidoSinCompletarFinDeMes> pedidos)
        {
            if (!pedidos.Any())
            {
                return;
            }
            _ = sb.AppendLine($"<h3>{H(titulo)}</h3><p>{H(explicacion)}</p>");
            _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
            _ = sb.AppendLine("<tr style='background:#eee;'><th>Empresa</th><th>Pedido</th><th>Cliente</th><th>Primer albarán</th><th>Servido sin facturar</th><th>Líneas por servir</th><th>Decidido</th></tr>");
            foreach (PedidoSinCompletarFinDeMes p in pedidos)
            {
                string decidido = p.Decision == null ? string.Empty : $"Se quedó otro mes ({ReglaRetencionFinDeMes.SinDominio(p.Decision.Usuario)}, {p.Decision.Fecha:dd/MM/yyyy})";
                _ = sb.AppendLine($"<tr><td>{H(p.Empresa)}</td><td>{p.Pedido}</td><td>{H(p.Cliente)}/{H(p.Contacto)}</td><td>{p.FechaPrimerAlbaran:dd/MM/yyyy}</td>" +
                    $"<td style='text-align:right;'>{p.TotalServido:N2} €</td><td style='text-align:right;'>{p.LineasPendientes}</td><td>{H(decidido)}</td></tr>");
            }
            _ = sb.AppendLine("</table>");
        }

        private static void Tabla(StringBuilder sb, IEnumerable<ClienteAlbaranesSinFacturar> clientes, bool retenidos)
        {
            _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
            _ = sb.AppendLine("<tr style='background:#eee;'><th>Empresa</th><th>Cliente</th><th>Nombre</th><th>Albaranes</th><th>Base</th>" +
                (retenidos ? "<th>Retenido por</th><th>Motivo</th>" : string.Empty) + "</tr>");
            foreach (ClienteAlbaranesSinFacturar c in clientes)
            {
                string albaranes = string.Join(", ", c.Albaranes.Select(a => $"{a.Numero} ({a.Fecha:dd/MM}{(a.BaseCero ? ", 0 €" : string.Empty)})"));
                _ = sb.AppendLine($"<tr><td>{H(c.Empresa)}</td><td>{H(c.Cliente)}</td><td>{H(c.Nombre)}</td><td>{H(albaranes)}</td>" +
                    $"<td style='text-align:right;'>{c.Base:N2} €</td>" +
                    (retenidos ? $"<td>{H(ReglaRetencionFinDeMes.SinDominio(c.Usuario))}</td><td>{H(c.Motivo)}</td>" : string.Empty) + "</tr>");
            }
            _ = sb.AppendLine("</table>");
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
