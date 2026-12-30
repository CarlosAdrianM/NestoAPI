using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;

namespace NestoAPI.Infraestructure.Facturas.CambioAnio
{
    // Carlos 30/12/26: el 1 de enero se lanzaba a mano «update series set [factura inicial] = '2700000'» para que las facturas del año nuevo
    // empezaran por su número. Ahora lo hace la API por Hangfire. Ver docs/claude/facturacion-contabilidad.md.

    public class SerieFacturaFila
    {
        public string Empresa { get; set; }
        public string Serie { get; set; }
        public string Descripcion { get; set; }
        public string FacturaInicial { get; set; }
        public string Contador { get; set; }
    }

    public class CambioSerieDTO
    {
        public string Empresa { get; set; }
        public string Serie { get; set; }
        public string Descripcion { get; set; }
        public string FacturaInicialAnterior { get; set; }
        public string FacturaInicialNueva { get; set; }
        public string ContadorAnterior { get; set; }
        /// <summary>Lo pone el disparador de la tabla. Null en ensayo.</summary>
        public string ContadorNuevo { get; set; }
    }

    public class ResultadoCambioAnioSeriesDTO
    {
        public bool Ensayo { get; set; }
        public int Anio { get; set; }
        public string FacturaInicial { get; set; }
        /// <summary>Si la cuenta de la API puede escribir en dbo.Series. Sin él, el 1 de enero no se haría.</summary>
        public bool TienePermiso { get; set; }
        /// <summary>El interruptor del trabajo automático.</summary>
        public bool Automatico { get; set; }
        public int SeriesAlDia { get; set; }
        public List<CambioSerieDTO> Cambios { get; set; } = new List<CambioSerieDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>Qué series cambian y a qué número. Pura.</summary>
    public static class ReglaCambioAnioSeries
    {
        public const int LONGITUD = 7;

        /// <summary>Los dos últimos dígitos del año y cinco ceros: 2027 → 2700000.</summary>
        public static string FacturaInicial(int anio) => (anio % 100).ToString("00", CultureInfo.InvariantCulture) + "00000";

        /// <summary>
        /// Solo las que están por debajo del número del año: nunca se baja un valor. Una serie sin [Factura Inicial] también se pone (como hacía el UPDATE a
        /// mano); una que no sea un número de siete cifras como mucho no se toca y se avisa.
        /// </summary>
        public static ResultadoCambioAnioSeriesDTO Planificar(IEnumerable<SerieFacturaFila> series, int anio)
        {
            var plan = new ResultadoCambioAnioSeriesDTO { Anio = anio, FacturaInicial = FacturaInicial(anio) };
            int nueva = int.Parse(plan.FacturaInicial, CultureInfo.InvariantCulture);
            foreach (SerieFacturaFila s in series ?? Enumerable.Empty<SerieFacturaFila>())
            {
                string actual = s.FacturaInicial?.Trim() ?? string.Empty;
                if (actual.Length > LONGITUD || actual.Any(c => c < '0' || c > '9'))
                {
                    plan.Avisos.Add($"La serie {s.Serie?.Trim()} de la empresa {s.Empresa?.Trim()} tiene «{actual}» como factura inicial, que no es un número de {LONGITUD} cifras: no se toca. Revísela.");
                    continue;
                }
                if (actual.Length > 0 && int.Parse(actual, CultureInfo.InvariantCulture) >= nueva)
                {
                    plan.SeriesAlDia++;
                    continue;
                }
                plan.Cambios.Add(new CambioSerieDTO
                {
                    Empresa = s.Empresa?.Trim(),
                    Serie = s.Serie?.Trim(),
                    Descripcion = s.Descripcion?.Trim(),
                    FacturaInicialAnterior = actual,
                    FacturaInicialNueva = plan.FacturaInicial,
                    ContadorAnterior = s.Contador?.Trim()
                });
            }
            return plan;
        }

        /// <summary>Encendido salvo que se apague a propósito.</summary>
        public static bool Encendido(string valor)
        {
            string v = valor?.Trim().ToUpperInvariant();
            return v != "0" && v != "APAGADO" && v != "NO";
        }
    }

    /// <summary>El correo a Dirección e Informática: lo que se ha cambiado, o que no se ha podido y cómo hacerlo a mano.</summary>
    public static class CorreoCambioAnioSeries
    {
        public static MailMessage Hecho(ResultadoCambioAnioSeriesDTO r)
        {
            var sb = new StringBuilder($"<p>Se ha puesto la factura inicial {H(r.FacturaInicial)} en {r.Cambios.Count} series, para que las facturas de {r.Anio} empiecen por su número. No tiene que hacer nada.</p>");
            _ = sb.Append("<table border='1' cellpadding='4' style='border-collapse: collapse'><tr><th>Empresa</th><th>Serie</th><th>Descripción</th><th>Factura inicial antes</th><th>Ahora</th><th>Contador antes</th><th>Ahora</th></tr>");
            foreach (CambioSerieDTO c in r.Cambios)
            {
                _ = sb.Append($"<tr><td>{H(c.Empresa)}</td><td>{H(c.Serie)}</td><td>{H(c.Descripcion)}</td><td>{H(c.FacturaInicialAnterior)}</td><td>{H(c.FacturaInicialNueva)}</td><td>{H(c.ContadorAnterior)}</td><td>{H(c.ContadorNuevo)}</td></tr>");
            }
            _ = sb.Append("</table>");
            foreach (string aviso in r.Avisos)
            {
                _ = sb.Append($"<p><b>Atención:</b> {H(aviso)}</p>");
            }
            return Componer($"Series de facturas: cambio de año a {r.Anio} hecho", sb.ToString());
        }

        public static MailMessage Fallo(int anio, string error) => Componer($"ATENCIÓN: no se han podido cambiar las series de facturas a {anio}",
            $"<p>El cambio de año de las series de facturas ha fallado: {H(error)}</p>" +
            $"<p>Hasta que se haga, las facturas de {anio} seguirán con la numeración del año anterior. Hágalo a mano <b>antes de la primera factura</b>:</p>" +
            $"<pre>update series set [factura inicial] = '{ReglaCambioAnioSeries.FacturaInicial(anio)}'</pre>" +
            "<p>En enero se vuelve a intentar cada día a las 6:00.</p>");

        private static MailMessage Componer(string asunto, string cuerpo)
        {
            var mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es", "Nesto"),
                Subject = asunto,
                Body = "<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>" + cuerpo + "</body></html>",
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            mail.To.Add(Models.Constantes.Correos.CORREO_DIRECCION);
            mail.To.Add(Models.Constantes.Correos.INFORMATICA);
            return mail;
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
