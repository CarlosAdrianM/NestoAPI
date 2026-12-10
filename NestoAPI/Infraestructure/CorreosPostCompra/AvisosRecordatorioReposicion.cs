using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.CorreosPostCompra
{
    // ------------------------------------------------------------------------------------------------------------------
    // Carlos (10/12/26): el recordatorio de reposición avisa SOLO cuando hay algo que contar: que el veredicto de la conversión
    // pase a tendencia positiva, mejora clara, contraproducente o sin efecto, o que ya haya datos para un modelo propio. Un correo
    // aparte, corto, a los destinatarios del resumen. Va dentro del job de los jueves (recordatorio-reposicion-semanal), después
    // del resumen: no hace falta otro job. Sin repetir: cada cambio de estado deja una fila en dbo.Modificaciones (Tabla
    // «RecordatorioReposicionAviso»), como «ClubAviso» o el correo semanal de calidad.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Una fila del rastro de avisos (dbo.Modificaciones): Anterior = la clave del estado, Nuevo = si se avisó.</summary>
    public class ApunteAvisoReposicion
    {
        public DateTime Fecha { get; set; }
        /// <summary>«Veredicto TendenciaPositiva», «DatosModelo Si»...</summary>
        public string Clave { get; set; }
        /// <summary>«Avisado: asunto» o «Sin aviso: motivo».</summary>
        public string Nuevo { get; set; }
    }

    /// <summary>Qué hacer con un estado (veredicto o datos para el modelo) esta semana.</summary>
    public class DecisionAvisoReposicionDTO
    {
        public string Clave { get; set; }
        /// <summary>El estado ha cambiado desde el último apunte (o no hay ninguno): se apunta.</summary>
        public bool Apuntar { get; set; }
        /// <summary>Además, se manda el correo aparte.</summary>
        public bool Avisar { get; set; }
        /// <summary>Por qué no se avisa (si no se avisa).</summary>
        public string Motivo { get; set; }
    }

    public interface IRastroAvisosRecordatorioReposicion
    {
        /// <summary>Los apuntes de <see cref="ReglaAvisosRecordatorioReposicion.TABLA_RASTRO"/> desde esa fecha.</summary>
        Task<List<ApunteAvisoReposicion>> Leer(DateTime desde);
        Task Apuntar(string clave, string nuevo);
    }

    /// <summary>El rastro en dbo.Modificaciones (nada nuevo que crear en la BD).</summary>
    public class RastroAvisosRecordatorioReposicionSql : IRastroAvisosRecordatorioReposicion
    {
        public const string USUARIO = "RecordatorioReposicion (avisos)";

        internal const string SQL_LEER = @"
SELECT m.Fecha, m.Anterior AS Clave, m.Nuevo
FROM dbo.Modificaciones m WITH (NOLOCK)
WHERE m.Tabla = @Tabla AND m.Fecha >= @Desde";

        internal const string SQL_APUNTAR = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Clave, @Nuevo, @Usuario)";

        private readonly NVEntities db;

        public RastroAvisosRecordatorioReposicionSql(NVEntities db)
        {
            this.db = db;
        }

        public async Task<List<ApunteAvisoReposicion>> Leer(DateTime desde)
            => await db.Database.SqlQuery<ApunteAvisoReposicion>(SQL_LEER,
                    new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = ReglaAvisosRecordatorioReposicion.TABLA_RASTRO },
                    new SqlParameter("@Desde", SqlDbType.DateTime) { Value = desde })
                .ToListAsync().ConfigureAwait(false);

        public async Task Apuntar(string clave, string nuevo)
            => _ = await db.Database.ExecuteSqlCommandAsync(SQL_APUNTAR,
                    new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = ReglaAvisosRecordatorioReposicion.TABLA_RASTRO },
                    new SqlParameter("@Clave", SqlDbType.NVarChar, -1) { Value = clave },
                    new SqlParameter("@Nuevo", SqlDbType.NVarChar, -1) { Value = (object)nuevo ?? DBNull.Value },
                    new SqlParameter("@Usuario", SqlDbType.NVarChar, 50) { Value = USUARIO })
                .ConfigureAwait(false);
    }

    /// <summary>
    /// Carlos 10/12/26: cuándo avisar. Pura. Se apunta cada CAMBIO de estado (avisable o no), así se sabe si el estado ha vuelto
    /// atrás. Se avisa al llegar a un estado avisable, salvo que ya se avisara de ese mismo estado hace menos de
    /// <see cref="DIAS_SIN_REPETIR"/> días (si oscila semana a semana en el borde de un umbral, no se repite cada vez).
    /// </summary>
    public static class ReglaAvisosRecordatorioReposicion
    {
        public const string TABLA_RASTRO = "RecordatorioReposicionAviso";
        public const string PREFIJO_VEREDICTO = "Veredicto ";
        public const string PREFIJO_MODELO = "DatosModelo ";
        public const string MODELO_SI = "Si";
        public const string MODELO_NO = "No";
        public const string NUEVO_AVISADO = "Avisado: ";
        public const string NUEVO_SIN_AVISO = "Sin aviso: ";
        /// <summary>Si vuelve al mismo estado antes de estos días desde el último aviso de ese estado, no se repite.</summary>
        public const int DIAS_SIN_REPETIR = 30;
        /// <summary>Lo que se lee del rastro. Un estado que no cambie en dos años se volvería a apuntar (y a avisar, una vez).</summary>
        public const int DIAS_RASTRO = 730;

        public static string ClaveVeredicto(string estado) => PREFIJO_VEREDICTO + estado;
        public static string ClaveModelo(bool hayDatos) => PREFIJO_MODELO + (hayDatos ? MODELO_SI : MODELO_NO);

        public static DecisionAvisoReposicionDTO DecidirVeredicto(string estado, IEnumerable<ApunteAvisoReposicion> rastro, DateTime hoy)
            => Decidir(PREFIJO_VEREDICTO, ClaveVeredicto(estado), EstadosVeredictoReposicion.EsAvisable(estado), rastro, hoy);

        public static DecisionAvisoReposicionDTO DecidirModelo(bool hayDatos, IEnumerable<ApunteAvisoReposicion> rastro, DateTime hoy)
            => Decidir(PREFIJO_MODELO, ClaveModelo(hayDatos), hayDatos, rastro, hoy);

        internal static DecisionAvisoReposicionDTO Decidir(string prefijo, string clave, bool avisable, IEnumerable<ApunteAvisoReposicion> rastro,
            DateTime hoy)
        {
            List<ApunteAvisoReposicion> delTipo = (rastro ?? Enumerable.Empty<ApunteAvisoReposicion>())
                .Where(a => a?.Clave != null && a.Clave.Trim().StartsWith(prefijo, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.Fecha)
                .ToList();
            var decision = new DecisionAvisoReposicionDTO { Clave = clave };
            ApunteAvisoReposicion ultimo = delTipo.FirstOrDefault();
            if (ultimo != null && string.Equals(ultimo.Clave.Trim(), clave, StringComparison.OrdinalIgnoreCase))
            {
                decision.Motivo = "Sigue igual que en el último apunte.";
                return decision;
            }
            decision.Apuntar = true;
            if (!avisable)
            {
                decision.Motivo = "No es un estado del que avisar.";
                return decision;
            }
            ApunteAvisoReposicion avisoReciente = delTipo.FirstOrDefault(a => string.Equals(a.Clave.Trim(), clave, StringComparison.OrdinalIgnoreCase)
                && EsAvisado(a) && a.Fecha.Date > hoy.Date.AddDays(-DIAS_SIN_REPETIR));
            if (avisoReciente != null)
            {
                decision.Motivo = $"Ya se avisó de esto el {avisoReciente.Fecha:dd/MM/yyyy} (menos de {DIAS_SIN_REPETIR} días).";
                return decision;
            }
            decision.Avisar = true;
            return decision;
        }

        public static bool EsAvisado(ApunteAvisoReposicion apunte)
            => apunte?.Nuevo != null && apunte.Nuevo.StartsWith(NUEVO_AVISADO.Trim(), StringComparison.OrdinalIgnoreCase);

        public static string AsuntoVeredicto(string estado)
        {
            switch (estado)
            {
                case EstadosVeredictoReposicion.TENDENCIA_POSITIVA:
                    return "Recordatorio de reposición: ya se ve una tendencia positiva";
                case EstadosVeredictoReposicion.MEJORA_CLARA:
                    return "Recordatorio de reposición: el correo funciona (mejora clara)";
                case EstadosVeredictoReposicion.CONTRAPRODUCENTE:
                    return "Recordatorio de reposición: el correo parece contraproducente";
                case EstadosVeredictoReposicion.SIN_EFECTO:
                    return "Recordatorio de reposición: el correo no parece hacer nada";
                default:
                    return "Recordatorio de reposición: cambio en la conversión";
            }
        }

        public const string ASUNTO_MODELO = "Recordatorio de reposición: ya hay datos para entrenar un modelo propio";

        public static string QueSignificaVeredicto(string estado)
        {
            switch (estado)
            {
                case EstadosVeredictoReposicion.TENDENCIA_POSITIVA:
                    return "Es el indicio que usted pidió para poder defenderlo ante los vendedores y abrirlo a tres más: va en la buena " +
                        "dirección, pero todavía no está demostrado. Se sigue midiendo y se le avisará si pasa a mejora clara o si se deshace.";
                case EstadosVeredictoReposicion.MEJORA_CLARA:
                    return "Hay base para abrirlo a más vendedores: los clientes a los que se escribe reponen más que los que no.";
                case EstadosVeredictoReposicion.CONTRAPRODUCENTE:
                    return "Conviene pararlo o revisar el correo antes de seguir: los clientes a los que se escribe reponen menos que los " +
                        "del grupo de control.";
                case EstadosVeredictoReposicion.SIN_EFECTO:
                    return "Tal como está, abrirlo a más vendedores no compensaría: habría que cambiar el planteamiento (qué productos, en " +
                        "qué momento o con qué texto) antes de ampliarlo.";
                default:
                    return string.Empty;
            }
        }

        public const string QUE_SIGNIFICA_MODELO = "Ya se puede entrenar un modelo propio de respuesta al recordatorio, aunque sea solo para " +
            "medir cuándo supera a la regla de ahora (ritmo de compra). Faltaría encargarlo: no se ha puesto nada en marcha.";
    }

    /// <summary>Carlos 10/12/26: manda (si toca) los avisos aparte del recordatorio de reposición y los apunta.</summary>
    public static class AvisosRecordatorioReposicion
    {
        /// <summary>
        /// Lee el rastro, decide y manda. Devuelve los asuntos de lo que ha salido. Un aviso que no sale no se apunta (se intenta
        /// la semana siguiente). Nunca lanza: cualquier fallo, a <paramref name="registrarError"/>.
        /// </summary>
        public static async Task<List<string>> Avisar(InformeConversionReposicionDTO informe, IRastroAvisosRecordatorioReposicion rastro,
            IServicioCorreoElectronico correo, string destinatarios, DateTime hoy, Action<Exception> registrarError)
        {
            var enviados = new List<string>();
            if (informe?.Veredicto == null || informe.DatosModelo == null || rastro == null || correo == null)
            {
                return enviados;
            }
            try
            {
                List<ApunteAvisoReposicion> apuntes = await rastro.Leer(hoy.Date.AddDays(-ReglaAvisosRecordatorioReposicion.DIAS_RASTRO))
                    .ConfigureAwait(false) ?? new List<ApunteAvisoReposicion>();

                VeredictoRecordatorioReposicionDTO v = informe.Veredicto;
                DecisionAvisoReposicionDTO veredicto = ReglaAvisosRecordatorioReposicion.DecidirVeredicto(v.Estado, apuntes, hoy);
                await Resolver(veredicto, ReglaAvisosRecordatorioReposicion.AsuntoVeredicto(v.Estado),
                    () => CuerpoHtml(ReglaAvisosRecordatorioReposicion.AsuntoVeredicto(v.Estado), v.Explicacion,
                        ReglaAvisosRecordatorioReposicion.QueSignificaVeredicto(v.Estado), informe),
                    rastro, correo, destinatarios, enviados, registrarError).ConfigureAwait(false);

                DecisionAvisoReposicionDTO modelo = ReglaAvisosRecordatorioReposicion.DecidirModelo(informe.DatosModelo.HayDatos, apuntes, hoy);
                await Resolver(modelo, ReglaAvisosRecordatorioReposicion.ASUNTO_MODELO,
                    () => CuerpoHtml(ReglaAvisosRecordatorioReposicion.ASUNTO_MODELO, informe.DatosModelo.Explicacion,
                        ReglaAvisosRecordatorioReposicion.QUE_SIGNIFICA_MODELO, informe),
                    rastro, correo, destinatarios, enviados, registrarError).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrarError?.Invoke(new Exception("[Recordatorio reposición] No se han podido revisar los avisos del veredicto: " + ex.Message, ex));
            }
            return enviados;
        }

        private static async Task Resolver(DecisionAvisoReposicionDTO decision, string asunto, Func<string> cuerpo,
            IRastroAvisosRecordatorioReposicion rastro, IServicioCorreoElectronico correo, string destinatarios, List<string> enviados,
            Action<Exception> registrarError)
        {
            if (!decision.Apuntar)
            {
                return;
            }
            string nuevo;
            if (decision.Avisar)
            {
                bool salido;
                try
                {
                    using (MailMessage mail = ConstruirCorreo(asunto, cuerpo(), destinatarios))
                    {
                        salido = correo.EnviarCorreoSMTP(mail);
                    }
                }
                catch (Exception ex)
                {
                    registrarError?.Invoke(new Exception($"[Recordatorio reposición] Error al mandar «{asunto}»: {ex.Message}", ex));
                    salido = false;
                }
                if (!salido)
                {
                    registrarError?.Invoke(new Exception($"[Recordatorio reposición] No ha salido «{asunto}»: se intentará la semana que viene."));
                    return;
                }
                enviados.Add(asunto);
                nuevo = ReglaAvisosRecordatorioReposicion.NUEVO_AVISADO + asunto;
            }
            else
            {
                nuevo = ReglaAvisosRecordatorioReposicion.NUEVO_SIN_AVISO + decision.Motivo;
            }
            await rastro.Apuntar(decision.Clave, nuevo).ConfigureAwait(false);
        }

        internal static MailMessage ConstruirCorreo(string asunto, string cuerpo, string destinatarios)
        {
            var mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es", "Nesto - Nueva Visión"),
                Subject = asunto,
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8,
                Body = cuerpo
            };
            foreach (string destinatario in (destinatarios ?? Constantes.Correos.INFORMATICA)
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                mail.To.Add(destinatario);
            }
            if (mail.To.Count == 0)
            {
                mail.To.Add(Constantes.Correos.INFORMATICA);
            }
            return mail;
        }

        internal static string CuerpoHtml(string asunto, string explicacion, string queSignifica, InformeConversionReposicionDTO informe)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            sb.AppendLine($"<h2>{WebUtility.HtmlEncode(asunto)}</h2>");
            sb.AppendLine($"<p>{WebUtility.HtmlEncode(explicacion)}</p>");
            if (!string.IsNullOrWhiteSpace(queSignifica))
            {
                sb.AppendLine($"<p><b>Qué significa:</b> {WebUtility.HtmlEncode(queSignifica)}</p>");
            }
            RecordatorioReposicionJobsService.AppendTablaVeredicto(sb, informe);
            sb.AppendLine($"<p style='color: #888; font-size: 11px; margin-top: 20px;'>Recompra del producto recordado en {informe.DiasVentana} días, " +
                $"envíos desde el {informe.Desde:dd/MM/yyyy} con la ventana cerrada. Este aviso sale una sola vez por cambio de estado " +
                $"(rastro en Modificaciones, Tabla {ReglaAvisosRecordatorioReposicion.TABLA_RASTRO}); el estado de cada semana va en el resumen " +
                "de los jueves y en GET api/CorreosPostCompra/Reposicion/Conversion.</p>");
            sb.AppendLine("</body></html>");
            return sb.ToString();
        }
    }
}
