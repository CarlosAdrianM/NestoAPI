using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    // NestoAPI#917 corte 2, el correo diario de la sombra (Carlos 03/12/26: «Correo diario de momento»): las diferencias de la pasada de las
    // 6:40 para que Enrique las compare con su subida manual. LO PURO aquí (modelo, HTML y CSV); lo manda ServicioCorreoStockAmazonSombra.

    /// <summary>Una fila del correo (diferencia o SKU con sufijo).</summary>
    public class FilaCorreoStockAmazon
    {
        public string Sku { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public int? CantidadAmazon { get; set; }
        public int? CantidadCalculada { get; set; }
        /// <summary>Calculada − Amazon (sin dato = 0).</summary>
        public int Diferencia { get; set; }
        /// <summary>El motivo en palabras («Cuadra» en el bloque de sufijos si coincide).</summary>
        public string Motivo { get; set; }
    }

    public class CorreoStockAmazonSombra
    {
        public string Asunto { get; set; }
        public DateTime Calculado { get; set; }
        public int Listados { get; set; }
        public int Fba { get; set; }
        public int ConDiferencia { get; set; }
        /// <summary>Todas las diferencias, de mayor a menor diferencia (en valor absoluto).</summary>
        public List<FilaCorreoStockAmazon> Diferencias { get; set; } = new List<FilaCorreoStockAmazon>();
        /// <summary>Todos los SKU con sufijo «/N», cuadren o no.</summary>
        public List<FilaCorreoStockAmazon> ConSufijo { get; set; } = new List<FilaCorreoStockAmazon>();
        /// <summary>¿Alguno de los dos bloques pasa del tope? Entonces va el CSV con todo.</summary>
        public bool ConAdjunto { get; set; }
        /// <summary>Lo que ha hecho la subida automática (corte 3); null = apagada, y el correo es el de siempre.</summary>
        public InformeSubidaStockAmazon Subida { get; set; }
    }

    /// <summary>LA REGLA (pura) del correo diario de la sombra: destinatarios, motivos legibles, orden, tope y CSV.</summary>
    public static class ReglaCorreoStockAmazonSombra
    {
        /// <summary>ParametrosUsuario «(defecto)»: direcciones separadas por punto y coma. Sin fila o vacía = no se manda.</summary>
        public const string PARAMETRO_DESTINATARIOS = "CanalesExternos.Amazon.StockSombraCorreo";
        public const int TOPE_FILAS = 200;
        public const string NOMBRE_CSV_PREFIJO = "StockAmazonSombra_";

        /// <summary>Las direcciones válidas (separadas por «;» o «,»), sin repetir. Vacía = apagado.</summary>
        public static List<string> Destinatarios(string valor)
        {
            var resultado = new List<string>();
            foreach (string trozo in (valor ?? string.Empty).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string limpio = trozo.Trim();
                if (limpio.Length == 0)
                {
                    continue;
                }
                try
                {
                    string direccion = new MailAddress(limpio).Address;
                    if (!resultado.Contains(direccion, StringComparer.OrdinalIgnoreCase))
                    {
                        resultado.Add(direccion);
                    }
                }
                catch (FormatException)
                {
                    // Una dirección mal escrita no tumba las demás.
                }
            }
            return resultado;
        }

        public static string MotivoLegible(string motivo)
        {
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return "Cuadra";
            }
            if (!Enum.TryParse(motivo.Trim(), true, out MotivoDiferenciaStockAmazon m))
            {
                return motivo;
            }
            switch (m)
            {
                case MotivoDiferenciaStockAmazon.SkuNoReconocido: return "No se sabe de qué producto es el SKU";
                case MotivoDiferenciaStockAmazon.ProductoNoExiste: return "El producto no existe en Nesto y Amazon tiene cantidad";
                case MotivoDiferenciaStockAmazon.SufijoSinActualizar: return "Duplicado «/N» o pack «xN» con otra cantidad";
                case MotivoDiferenciaStockAmazon.ACeroConStock: return "A cero en Amazon y hay stock";
                case MotivoDiferenciaStockAmazon.MasEnAmazonQueEnAlmacen: return "Amazon tiene más de lo que hay";
                case MotivoDiferenciaStockAmazon.MenosEnAmazonQueEnAlmacen: return "Amazon tiene menos de lo que hay";
                default: return motivo;
            }
        }

        /// <summary>
        /// El motivo y, si lo calculado cuenta unidades de dentro de kits ya montados, cuántas y de qué kits (29/12/26): sin eso, un 681 con
        /// 51 sueltas en la estantería parecería un error.
        /// </summary>
        public static string MotivoLegible(DiferenciaStockAmazonDTO d)
        {
            string motivo = MotivoLegible(d.Motivo);
            return d.UnidadesEnKits > 0
                ? $"{motivo} (se cuentan {d.UnidadesEnKits} unidades dentro de kits ya montados: {string.Join(", ", d.KitsDesmontables ?? new List<string>())})"
                : motivo;
        }

        internal static FilaCorreoStockAmazon Fila(DiferenciaStockAmazonDTO d) => new FilaCorreoStockAmazon
        {
            Sku = d.Sku,
            Producto = d.Producto,
            Nombre = d.Nombre,
            CantidadAmazon = d.CantidadAmazon,
            CantidadCalculada = d.CantidadCalculada,
            Diferencia = (d.CantidadCalculada ?? 0) - (d.CantidadAmazon ?? 0),
            Motivo = MotivoLegible(d)
        };

        public static CorreoStockAmazonSombra Modelo(ResultadoStockAmazonSombra r)
        {
            ResumenStockAmazonDTO s = r?.Resumen ?? new ResumenStockAmazonDTO();
            List<FilaCorreoStockAmazon> diferencias = (r?.Diferencias ?? new List<DiferenciaStockAmazonDTO>())
                .Select(Fila)
                .OrderByDescending(f => Math.Abs(f.Diferencia))
                .ThenBy(f => f.Sku, StringComparer.OrdinalIgnoreCase)
                .ToList();
            List<FilaCorreoStockAmazon> conSufijo = (r?.ConSufijo ?? new List<DiferenciaStockAmazonDTO>())
                .Select(Fila)
                .OrderBy(f => f.Sku, StringComparer.OrdinalIgnoreCase)
                .ToList();
            DateTime calculado = r?.Calculado ?? DateTime.MinValue;
            return new CorreoStockAmazonSombra
            {
                Asunto = $"Stock de Amazon en sombra {calculado:dd/MM/yyyy}: {diferencias.Count} con diferencia de {s.EnvioPropio} listados",
                Calculado = calculado,
                Listados = s.EnvioPropio,
                Fba = s.Fba,
                ConDiferencia = diferencias.Count,
                Diferencias = diferencias,
                ConSufijo = conSufijo,
                ConAdjunto = diferencias.Count > TOPE_FILAS || conSufijo.Count > TOPE_FILAS,
                Subida = r?.Subida
            };
        }

        /// <summary>El CSV con todo (punto y coma y BOM, para que Excel lo abra con tildes). Columna «Bloque»: Diferencia o Sufijo.</summary>
        public static byte[] Csv(CorreoStockAmazonSombra modelo)
        {
            var sb = new StringBuilder();
            sb.Append("Bloque;SKU;Producto;Nombre;Amazon;Calculado;Diferencia;Motivo\r\n");
            foreach (FilaCorreoStockAmazon f in modelo.Diferencias)
            {
                LineaCsv(sb, "Diferencia", f);
            }
            foreach (FilaCorreoStockAmazon f in modelo.ConSufijo)
            {
                LineaCsv(sb, "Sufijo", f);
            }
            byte[] bom = Encoding.UTF8.GetPreamble();
            byte[] cuerpo = Encoding.UTF8.GetBytes(sb.ToString());
            return bom.Concat(cuerpo).ToArray();
        }

        public static string NombreCsv(CorreoStockAmazonSombra modelo)
            => NOMBRE_CSV_PREFIJO + modelo.Calculado.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv";

        private static void LineaCsv(StringBuilder sb, string bloque, FilaCorreoStockAmazon f)
        {
            sb.Append(string.Join(";", new[]
            {
                bloque, Campo(f.Sku), Campo(f.Producto), Campo(f.Nombre), f.CantidadAmazon?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                f.CantidadCalculada?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, f.Diferencia.ToString(CultureInfo.InvariantCulture), Campo(f.Motivo)
            })).Append("\r\n");
        }

        private static string Campo(string valor)
        {
            string v = (valor ?? string.Empty).Trim();
            return v.IndexOfAny(new[] { ';', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        // ------------------------------------------------------------------ HTML (tablas y estilos en línea: Outlook)

        public static string Html(CorreoStockAmazonSombra m)
        {
            var s = new StringBuilder();
            s.Append("<!DOCTYPE html><html lang=\"es\"><head><meta charset=\"utf-8\"><title>").Append(E(m.Asunto)).Append("</title></head>");
            s.Append("<body style=\"margin:0;padding:16px;font-family:Arial,Helvetica,sans-serif;font-size:14px;color:#222222;\">");
            s.Append(P("Buenos días:"));
            if (m.Subida != null)
            {
                s.Append(BloqueSubidaStockAmazon.Html(m.Subida));
                s.Append("<h3 style=\"margin:20px 0 8px 0;font-family:Arial,Helvetica,sans-serif;font-size:16px;color:#222222;\">Cálculo de todos los listados</h3>");
            }
            s.Append(P(m.Subida != null && !m.Subida.EsEnsayo
                ? "Lo que sigue es la comparación de <strong>todos</strong> los listados, hecha antes de la subida automática. Salvo los SKU de la subida " +
                    "automática, <strong>no se sube nada a Amazon</strong>. Si alguna diferencia no le cuadra, conteste a Carlos indicándola."
                : "Este es el cálculo <strong>en sombra</strong> del stock de Amazon: <strong>no sube nada a Amazon</strong>. Compara el stock de " +
                "ahora con lo que hay en Amazon (su última subida). Si alguna diferencia no le cuadra, conteste a Carlos indicándola."));
            s.Append(P($"Calculado el {m.Calculado:dd/MM/yyyy HH:mm}: <strong>{m.Listados} listados de envío propio, {m.ConDiferencia} con diferencia</strong>" +
                (m.Fba > 0 ? $" (los {m.Fba} de FBA no se tocan)." : ".")));

            s.Append(H("Diferencias", m.Diferencias.Count));
            if (m.Diferencias.Count == 0)
            {
                s.Append(P("No hay ninguna: todos los listados cuadran."));
            }
            else
            {
                Tabla(s, m.Diferencias.Take(TOPE_FILAS), conMotivo: true);
                if (m.Diferencias.Count > TOPE_FILAS)
                {
                    s.Append(P($"Se muestran las {TOPE_FILAS} primeras de {m.Diferencias.Count}; todas van en el CSV adjunto."));
                }
            }

            s.Append(H("Listados con sufijo (/2, /3…)", m.ConSufijo.Count));
            s.Append(P("Salen todos, cuadren o no, porque su stock se pone a mano."));
            if (m.ConSufijo.Count == 0)
            {
                s.Append(P("No hay ningún listado de envío propio con sufijo."));
            }
            else
            {
                Tabla(s, m.ConSufijo.Take(TOPE_FILAS), conMotivo: true);
                if (m.ConSufijo.Count > TOPE_FILAS)
                {
                    s.Append(P($"Se muestran los {TOPE_FILAS} primeros de {m.ConSufijo.Count}; todos van en el CSV adjunto."));
                }
            }
            s.Append("<p style=\"margin:18px 0 0 0;font-size:11px;color:#888888;\">NestoAPI#917, corte 2 (en sombra). Correo automático de los días laborables.</p>");
            s.Append("</body></html>");
            return s.ToString();
        }

        private static void Tabla(StringBuilder s, IEnumerable<FilaCorreoStockAmazon> filas, bool conMotivo)
        {
            const string th = "padding:4px 8px;border:1px solid #cccccc;background-color:#eeeeee;text-align:left;font-size:13px;";
            const string td = "padding:4px 8px;border:1px solid #dddddd;font-size:13px;";
            s.Append("<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border-collapse:collapse;\">");
            s.Append($"<tr><th style=\"{th}\">SKU</th><th style=\"{th}\">Producto</th><th style=\"{th}\">Nombre</th><th style=\"{th}text-align:right;\">Amazon</th>" +
                $"<th style=\"{th}text-align:right;\">Calculado</th><th style=\"{th}text-align:right;\">Diferencia</th>");
            if (conMotivo)
            {
                s.Append($"<th style=\"{th}\">Motivo</th>");
            }
            s.Append("</tr>");
            foreach (FilaCorreoStockAmazon f in filas)
            {
                string signo = f.Diferencia > 0 ? "+" : string.Empty;
                s.Append($"<tr><td style=\"{td}\">{E(f.Sku)}</td><td style=\"{td}\">{E(f.Producto)}</td><td style=\"{td}\">{E(f.Nombre)}</td>" +
                    $"<td style=\"{td}text-align:right;\">{(f.CantidadAmazon?.ToString(CultureInfo.InvariantCulture) ?? "-")}</td>" +
                    $"<td style=\"{td}text-align:right;\">{(f.CantidadCalculada?.ToString(CultureInfo.InvariantCulture) ?? "-")}</td>" +
                    $"<td style=\"{td}text-align:right;\">{signo}{f.Diferencia.ToString(CultureInfo.InvariantCulture)}</td>");
                if (conMotivo)
                {
                    s.Append($"<td style=\"{td}\">{E(f.Motivo)}</td>");
                }
                s.Append("</tr>");
            }
            s.Append("</table>");
        }

        private static string H(string titulo, int n)
            => $"<h3 style=\"margin:20px 0 8px 0;font-family:Arial,Helvetica,sans-serif;font-size:16px;color:#222222;\">{E(titulo)} ({n})</h3>";

        internal static string P(string html)
            => $"<p style=\"margin:0 0 10px 0;font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:20px;color:#222222;\">{html}</p>";

        private static string E(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }

    /// <summary>Dónde se apunta que el correo de un día ya se mandó: dbo.Modificaciones (como el correo semanal de calidad).</summary>
    public interface IRegistroCorreoStockAmazonSombra
    {
        DateTime? EnviadoEl(DateTime dia);
        void Apuntar(DateTime dia, IEnumerable<string> destinatarios, string asunto, string usuario);
    }

    public class RegistroCorreoStockAmazonSombraSql : IRegistroCorreoStockAmazonSombra
    {
        public const string TABLA = "StockAmazonSombraCorreo";
        internal const int TIMEOUT_SEGUNDOS = 30;

        internal const string SQL_ENVIADO = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT TOP 1 m.Fecha FROM Modificaciones m WITH (NOLOCK)
WHERE m.Tabla = @Tabla AND m.Fecha >= @Desde AND m.Anterior = @Clave
ORDER BY m.Fecha;";

        internal const string SQL_APUNTAR = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Clave, @Nuevo, @Usuario);";

        private readonly string cadenaConexion;

        public RegistroCorreoStockAmazonSombraSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static RegistroCorreoStockAmazonSombraSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RegistroCorreoStockAmazonSombraSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = "NestoAPI (correo del stock de Amazon en sombra #917)"
            }.ConnectionString);
        }

        /// <summary>«Día 2026-12-03»: lo que va en Modificaciones.Anterior.</summary>
        public static string Clave(DateTime dia) => "Día " + dia.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public DateTime? EnviadoEl(DateTime dia)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_ENVIADO, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = TABLA;
                _ = comando.Parameters.Add("@Desde", SqlDbType.DateTime).Value = dia.Date;
                _ = comando.Parameters.Add("@Clave", SqlDbType.NVarChar, 100).Value = Clave(dia);
                conexion.Open();
                object fecha = comando.ExecuteScalar();
                return fecha == null || fecha == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(fecha);
            }
        }

        public void Apuntar(DateTime dia, IEnumerable<string> destinatarios, string asunto, string usuario)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_APUNTAR, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                string u = string.IsNullOrWhiteSpace(usuario) ? ServicioCorreoStockAmazonSombra.USUARIO : usuario.Trim();
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = TABLA;
                _ = comando.Parameters.Add("@Clave", SqlDbType.NVarChar, 100).Value = Clave(dia);
                _ = comando.Parameters.Add("@Nuevo", SqlDbType.NVarChar, -1).Value =
                    Newtonsoft.Json.JsonConvert.SerializeObject(new { Destinatarios = destinatarios?.ToList(), Asunto = asunto });
                _ = comando.Parameters.Add("@Usuario", SqlDbType.NVarChar, 50).Value = u.Length > 50 ? u.Substring(0, 50) : u;
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }
    }

    public enum EstadoCorreoStockAmazonSombra
    {
        Enviado,
        /// <summary>Sin fila o vacía en ParametrosUsuario «(defecto)» CanalesExternos.Amazon.StockSombraCorreo: apagado.</summary>
        SinDestinatarios,
        NoLaborable,
        YaEnviado,
        /// <summary>No hay pasada (falló o no se hizo): no se manda.</summary>
        SinPasada,
        Fallo
    }

    public class RespuestaCorreoStockAmazonSombraDTO
    {
        public string Estado { get; set; }
        public string Mensaje { get; set; }
        public bool Enviado { get; set; }
        public List<string> Destinatarios { get; set; } = new List<string>();
        public string Asunto { get; set; }
        public int ConDiferencia { get; set; }
        public int ConSufijo { get; set; }
        public bool ConAdjunto { get; set; }
        /// <summary>Solo en el ensayo.</summary>
        public string Html { get; set; }
    }

    /// <summary>
    /// Manda el correo diario de la sombra (lo llama el job de Hangfire de las 6:40 tras su pasada, nunca una petición) o el ensayo (a una
    /// sola dirección de la casa y sin apuntar el día).
    /// </summary>
    public class ServicioCorreoStockAmazonSombra
    {
        public const string USUARIO = "StockAmazonSombraCorreo";
        public const string REMITENTE = "nesto@nuevavision.es";
        public const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        public const string PREFIJO = "[Stock Amazon en sombra]";

        private readonly ILectorParametrosUsuario parametros;
        private readonly Func<IRegistroCorreoStockAmazonSombra> registro;
        private readonly IServicioCorreoElectronico correo;
        private readonly Func<DateTime, bool> esFestivo;

        public ServicioCorreoStockAmazonSombra(ILectorParametrosUsuario parametros = null, Func<IRegistroCorreoStockAmazonSombra> registro = null,
            IServicioCorreoElectronico correo = null, Func<DateTime, bool> esFestivo = null)
        {
            this.parametros = parametros ?? new LectorParametrosUsuario();
            this.registro = registro ?? (() => RegistroCorreoStockAmazonSombraSql.DesdeConfiguracion());
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.esFestivo = esFestivo ?? JobsFestivos.EsFestivoAlgete;
        }

        public List<string> Destinatarios()
            => ReglaCorreoStockAmazonSombra.Destinatarios(parametros.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, ReglaCorreoStockAmazonSombra.PARAMETRO_DESTINATARIOS));

        /// <summary>El correo del día: solo laborables, solo con destinatarios en el parámetro, uno al día (Modificaciones).</summary>
        public RespuestaCorreoStockAmazonSombraDTO EnviarDiario(ResultadoStockAmazonSombra resultado, DateTime ahora)
        {
            var r = new RespuestaCorreoStockAmazonSombraDTO();
            if (resultado == null)
            {
                return Con(r, EstadoCorreoStockAmazonSombra.SinPasada, "No hay pasada de hoy: no se manda el correo.");
            }
            if (!JobsFestivos.EsLaborable(ahora.Date, esFestivo))
            {
                return Con(r, EstadoCorreoStockAmazonSombra.NoLaborable, "Hoy no es laborable: no se manda el correo.");
            }
            r.Destinatarios = Destinatarios();
            if (r.Destinatarios.Count == 0)
            {
                return Con(r, EstadoCorreoStockAmazonSombra.SinDestinatarios,
                    $"Apagado: no hay direcciones en ParametrosUsuario «(defecto)» {ReglaCorreoStockAmazonSombra.PARAMETRO_DESTINATARIOS}.");
            }
            DateTime? ya = registro().EnviadoEl(ahora.Date);
            if (ya.HasValue)
            {
                return Con(r, EstadoCorreoStockAmazonSombra.YaEnviado, $"El correo de hoy ya se mandó el {ya.Value:dd/MM/yyyy HH:mm}.");
            }
            CorreoStockAmazonSombra modelo = ReglaCorreoStockAmazonSombra.Modelo(resultado);
            Rellenar(r, modelo);
            if (!Mandar(modelo, r.Destinatarios))
            {
                return Con(r, EstadoCorreoStockAmazonSombra.Fallo, "El servidor de correo no lo ha aceptado (el motivo está en ELMAH).");
            }
            registro().Apuntar(ahora.Date, r.Destinatarios, modelo.Asunto, USUARIO);
            r.Enviado = true;
            return Con(r, EstadoCorreoStockAmazonSombra.Enviado, "Mandado a " + string.Join("; ", r.Destinatarios) + ".");
        }

        /// <summary>
        /// El ensayo: devuelve el HTML y, con <paramref name="destinatario"/> (ya validado por el controlador), lo manda SOLO a esa dirección con
        /// «[ENSAYO]» en el asunto. No mira el día ni apunta nada: el correo del día sale igual.
        /// </summary>
        public RespuestaCorreoStockAmazonSombraDTO Ensayo(ResultadoStockAmazonSombra resultado, string destinatario)
        {
            var r = new RespuestaCorreoStockAmazonSombraDTO();
            CorreoStockAmazonSombra modelo = ReglaCorreoStockAmazonSombra.Modelo(resultado);
            modelo.Asunto = "[ENSAYO] " + modelo.Asunto;
            Rellenar(r, modelo);
            r.Html = ReglaCorreoStockAmazonSombra.Html(modelo);
            if (string.IsNullOrWhiteSpace(destinatario))
            {
                return Con(r, EstadoCorreoStockAmazonSombra.SinDestinatarios, "Ensayo sin destinatario: solo el HTML, no se manda nada.");
            }
            r.Destinatarios = new List<string> { destinatario.Trim() };
            if (!Mandar(modelo, r.Destinatarios))
            {
                return Con(r, EstadoCorreoStockAmazonSombra.Fallo, "El servidor de correo no lo ha aceptado (el motivo está en ELMAH).");
            }
            r.Enviado = true;
            return Con(r, EstadoCorreoStockAmazonSombra.Enviado, $"Ensayo mandado solo a {destinatario.Trim()} (el día no queda marcado).");
        }

        private bool Mandar(CorreoStockAmazonSombra modelo, List<string> destinatarios)
        {
            using (var mail = new MailMessage())
            {
                mail.From = new MailAddress(REMITENTE, NOMBRE_REMITENTE);
                foreach (string d in destinatarios)
                {
                    mail.To.Add(new MailAddress(d));
                }
                mail.Subject = modelo.Asunto;
                mail.SubjectEncoding = Encoding.UTF8;
                mail.Body = ReglaCorreoStockAmazonSombra.Html(modelo);
                mail.BodyEncoding = Encoding.UTF8;
                mail.IsBodyHtml = true;
                if (modelo.ConAdjunto)
                {
                    mail.Attachments.Add(new Attachment(new MemoryStream(ReglaCorreoStockAmazonSombra.Csv(modelo)),
                        ReglaCorreoStockAmazonSombra.NombreCsv(modelo), "text/csv"));
                }
                return correo.EnviarCorreoSMTP(mail);
            }
        }

        private static void Rellenar(RespuestaCorreoStockAmazonSombraDTO r, CorreoStockAmazonSombra modelo)
        {
            r.Asunto = modelo.Asunto;
            r.ConDiferencia = modelo.ConDiferencia;
            r.ConSufijo = modelo.ConSufijo.Count;
            r.ConAdjunto = modelo.ConAdjunto;
        }

        private static RespuestaCorreoStockAmazonSombraDTO Con(RespuestaCorreoStockAmazonSombraDTO r, EstadoCorreoStockAmazonSombra estado, string mensaje)
        {
            r.Estado = estado.ToString();
            r.Mensaje = mensaje;
            return r;
        }
    }
}
