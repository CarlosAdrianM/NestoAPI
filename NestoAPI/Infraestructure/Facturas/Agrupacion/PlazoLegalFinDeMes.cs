using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>Carlos 01/12/26: en la vista previa, cuántos grupos superan el plazo legal de pago y cuáles (sus claves).</summary>
    public class ResumenPlazoLegalFinDeMes
    {
        public int Cantidad { get; set; }
        public IList<string> Claves { get; set; } = new List<string>();
        public int DiasMaximos { get; set; } = ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES;
    }

    /// <summary>Carlos 01/12/26: lo que hace falta leer de la BD para los vencimientos previstos de TODOS los grupos (lecturas agrupadas).</summary>
    public class DatosPlazoLegalFinDeMes
    {
        /// <summary>Plazos de pago de la empresa por número (recortado).</summary>
        public Dictionary<string, DatosPlazosPago> Plazos { get; set; } = new Dictionary<string, DatosPlazosPago>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Días de pago por «cliente|contacto» (recortados).</summary>
        public Dictionary<string, List<int>> DiasPago { get; set; } = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Efectos puestos a mano por pedido (EfectosPedidoVenta).</summary>
        public Dictionary<int, List<EfectoPrevisto>> Efectos { get; set; } = new Dictionary<int, List<EfectoPrevisto>>();

        public static string ClaveDiasPago(string cliente, string contacto) => $"{(cliente ?? string.Empty).Trim()}|{(contacto ?? string.Empty).Trim()}";
    }

    public interface ILectorPlazoLegalFinDeMes
    {
        DatosPlazoLegalFinDeMes Leer(string empresa, ICollection<string> clientes, ICollection<int> pedidos);
    }

    /// <summary>Tres consultas por fin de mes (plazos de pago de la empresa, días de pago de los clientes, efectos a mano de los pedidos).</summary>
    public class LectorPlazoLegalFinDeMesEf : ILectorPlazoLegalFinDeMes
    {
        private const int TROZO = 500;
        private readonly NVEntities db;

        public LectorPlazoLegalFinDeMesEf(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public DatosPlazoLegalFinDeMes Leer(string empresa, ICollection<string> clientes, ICollection<int> pedidos)
        {
            var datos = new DatosPlazoLegalFinDeMes();
            string emp = (empresa ?? string.Empty).Trim();
            foreach (PlazoPago plazo in db.PlazosPago.AsNoTracking().Where(p => p.Empresa == emp).ToList())
            {
                DatosPlazosPago d = DatosPlazosPago.De(plazo);
                if (!string.IsNullOrEmpty(d?.Numero) && !datos.Plazos.ContainsKey(d.Numero))
                {
                    datos.Plazos.Add(d.Numero, d);
                }
            }

            List<string> listaClientes = (clientes ?? new List<string>()).Select(c => (c ?? string.Empty).Trim()).Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (List<string> trozo in Trozos(listaClientes))
            {
                foreach (DíasPagoClientes dia in db.DíasPagoClientes.AsNoTracking().Where(d => d.Empresa == emp && trozo.Contains(d.Cliente)).ToList())
                {
                    string clave = DatosPlazoLegalFinDeMes.ClaveDiasPago(dia.Cliente, dia.Contacto);
                    if (!datos.DiasPago.TryGetValue(clave, out List<int> dias))
                    {
                        dias = new List<int>();
                        datos.DiasPago.Add(clave, dias);
                    }
                    dias.Add(dia.Número);
                }
            }

            List<int> listaPedidos = (pedidos ?? new List<int>()).Distinct().ToList();
            foreach (List<int> trozo in Trozos(listaPedidos))
            {
                foreach (EfectoPedidoVenta efecto in db.EfectosPedidosVentas.AsNoTracking().Where(e => e.Empresa == emp && trozo.Contains(e.Pedido)).ToList())
                {
                    if (!datos.Efectos.TryGetValue(efecto.Pedido, out List<EfectoPrevisto> lista))
                    {
                        lista = new List<EfectoPrevisto>();
                        datos.Efectos.Add(efecto.Pedido, lista);
                    }
                    lista.Add(new EfectoPrevisto { Vencimiento = efecto.FechaVencimiento, Importe = efecto.Importe });
                }
            }
            return datos;
        }

        private static IEnumerable<List<T>> Trozos<T>(List<T> lista)
        {
            for (int i = 0; i < lista.Count; i += TROZO)
            {
                yield return lista.Skip(i).Take(TROZO).ToList();
            }
        }
    }

    /// <summary>Carlos 01/12/26: una factura del fin de mes por encima del plazo legal, para el aviso a Administración.</summary>
    public class FilaAvisoPlazoLegal
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Factura { get; set; }
        public int? AlbaranMasAntiguo { get; set; }
        public DateTime? FechaEntregaMasAntigua { get; set; }
        public DateTime? UltimoVencimiento { get; set; }
        public int Dias { get; set; }
        public int DiasDeExceso { get; set; }
        public string PlazosPago { get; set; }
        public string FormaPago { get; set; }
        /// <summary>true = lo aceptó el usuario en la vista previa; false = facturado sin confirmación (Nesto anterior).</summary>
        public bool Confirmado { get; set; }
        public string AceptadoPor { get; set; }
        public DateTime AceptadoEl { get; set; }
    }

    /// <summary>Carlos 01/12/26: el aviso resumen (UNO por fin de mes) a Administración. Viaja a Hangfire como argumento (JSON).</summary>
    public class AvisoPlazoLegalFinDeMes
    {
        public string Empresa { get; set; }
        public DateTime FechaCorte { get; set; }
        public string Usuario { get; set; }
        public List<FilaAvisoPlazoLegal> Facturas { get; set; } = new List<FilaAvisoPlazoLegal>();
    }

    /// <summary>
    /// Carlos 01/12/26: avisa a Administración de las facturas del fin de mes por encima del plazo legal de pago (60 días desde la
    /// entrega, Ley 3/2004): UN correo a <see cref="Constantes.Correos.CORREO_ADMON"/> con la tabla y UNA notificación en la campana de
    /// Nesto (buzón + SignalR) a cada miembro directo del grupo Administración del dominio. Se encola con Hangfire desde el fin de mes;
    /// nunca lanza (ELMAH y sigue).
    /// </summary>
    public class AvisadorPlazoLegalFinDeMes
    {
        internal const string TIPO_NOTIFICACION = "FinDeMesPlazoLegal";
        internal const string REMITENTE = "nesto@nuevavision.es";
        internal const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        private const string DOMINIO = "NUEVAVISION\\";

        private readonly IServicioCorreoElectronico correo;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly Func<List<string>> usuariosAdministracion;

        public AvisadorPlazoLegalFinDeMes() : this(null, null, null)
        {
        }

        internal AvisadorPlazoLegalFinDeMes(IServicioCorreoElectronico correo, IServicioNotificacionesPush notificaciones,
            Func<List<string>> usuariosAdministracion)
        {
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.usuariosAdministracion = usuariosAdministracion ?? (() => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento mandaría el correo dos veces.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static Task Enviar(AvisoPlazoLegalFinDeMes aviso) => new AvisadorPlazoLegalFinDeMes().Avisar(aviso);

        public async Task Avisar(AvisoPlazoLegalFinDeMes aviso)
        {
            if (aviso?.Facturas == null || !aviso.Facturas.Any())
            {
                return;
            }
            try
            {
                using (MailMessage mail = ConstruirCorreo(aviso))
                {
                    if (!correo.EnviarCorreoSMTP(mail))
                    {
                        ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se ha podido mandar a Administración el correo de {aviso.Facturas.Count} facturas por encima de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días."));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] Error al mandar el correo a Administración: {ex.Message}", ex));
            }

            try
            {
                NotificacionPushDTO notificacion = CrearNotificacion(aviso);
                foreach (string usuario in Destinatarios())
                {
                    try
                    {
                        await notificaciones.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, notificacion).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se ha podido avisar en la campana a {usuario}: {ex.Message}", ex));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] Error al avisar en la campana a Administración: {ex.Message}", ex));
            }
        }

        internal List<string> Destinatarios()
        {
            return (usuariosAdministracion() ?? new List<string>())
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static string Asunto(AvisoPlazoLegalFinDeMes aviso)
        {
            int n = aviso.Facturas.Count;
            return $"Fin de mes: {n} {(n == 1 ? "factura" : "facturas")} por encima del plazo legal de pago ({ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días)";
        }

        internal static NotificacionPushDTO CrearNotificacion(AvisoPlazoLegalFinDeMes aviso)
        {
            int n = aviso.Facturas.Count;
            return new NotificacionPushDTO
            {
                Titulo = "Fin de mes: plazo legal de pago",
                Cuerpo = $"{(n == 1 ? "Se ha facturado 1 factura" : $"Se han facturado {n} facturas")} con vencimiento a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días " +
                    "de la entrega (Ley 3/2004): estamos financiando por encima del límite legal. El detalle va en el correo a administración.",
                Tipo = TIPO_NOTIFICACION,
                Datos = new Dictionary<string, string>
                {
                    ["tipo"] = TIPO_NOTIFICACION,
                    ["cantidad"] = n.ToString(),
                    ["empresa"] = aviso.Empresa ?? string.Empty
                }
            };
        }

        internal static MailMessage ConstruirCorreo(AvisoPlazoLegalFinDeMes aviso)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(REMITENTE, NOMBRE_REMITENTE),
                Subject = Asunto(aviso),
                Body = GenerarHtml(aviso),
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            mail.To.Add(Constantes.Correos.CORREO_ADMON);
            return mail;
        }

        internal static string GenerarHtml(AvisoPlazoLegalFinDeMes aviso)
        {
            var sb = new StringBuilder();
            _ = sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<h2>{H(Asunto(aviso))}</h2>");
            _ = sb.AppendLine($"<p>En el fin de mes de la empresa {H(aviso.Empresa)} (corte {ReglaPlazoLegalPago.Fecha(aviso.FechaCorte)}, lanzado por {H(aviso.Usuario)}) " +
                $"se han facturado estas facturas cuyo último vencimiento cae a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días naturales de la entrega más antigua. " +
                "La Ley 3/2004 de morosidad (art. 4) no permite pasar de 60 días desde la entrega, ni por acuerdo: estamos financiando a estos clientes por encima del límite legal.</p>");
            _ = sb.AppendLine("<p>Criterio: desde el albarán más antiguo de la factura hasta su último vencimiento.</p>");
            _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
            _ = sb.AppendLine("<tr style='background:#eee;'><th>Cliente/contacto</th><th>Nombre</th><th>Factura</th><th>Albarán más antiguo</th><th>Fecha</th>" +
                "<th>Último vencimiento</th><th>Días</th><th>Exceso</th><th>Plazos de pago</th><th>Aceptado por</th><th>Cuándo</th></tr>");
            foreach (FilaAvisoPlazoLegal f in aviso.Facturas.OrderByDescending(f => f.DiasDeExceso).ThenBy(f => f.Cliente))
            {
                string aceptado = f.Confirmado ? H(f.AceptadoPor) : $"{H(f.AceptadoPor)} (facturado sin confirmación: versión de Nesto anterior)";
                _ = sb.AppendLine("<tr>" +
                    $"<td>{H(f.Cliente)}/{H(f.Contacto)}</td><td>{H(f.Nombre)}</td><td>{H(f.Factura)}</td>" +
                    $"<td>{f.AlbaranMasAntiguo?.ToString() ?? string.Empty}</td>" +
                    $"<td>{(f.FechaEntregaMasAntigua.HasValue ? ReglaPlazoLegalPago.Fecha(f.FechaEntregaMasAntigua.Value) : string.Empty)}</td>" +
                    $"<td>{(f.UltimoVencimiento.HasValue ? ReglaPlazoLegalPago.Fecha(f.UltimoVencimiento.Value) : string.Empty)}</td>" +
                    $"<td style='text-align:right;'>{f.Dias}</td><td style='text-align:right;'>{f.DiasDeExceso}</td>" +
                    $"<td>{H(f.PlazosPago)}{(string.IsNullOrWhiteSpace(f.FormaPago) ? string.Empty : $" ({H(f.FormaPago)})")}</td>" +
                    $"<td>{aceptado}</td><td>{f.AceptadoEl:dd/MM/yyyy HH:mm}</td></tr>");
            }
            _ = sb.AppendLine("</table></body></html>");
            return sb.ToString();
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
