using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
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

    /// <summary>
    /// Carlos 01/12/26: una factura por encima del plazo legal, para el aviso a Administración (la del fin de mes, la de un pedido suelto,
    /// la de Facturar rutas o la de «Facturar lo servido»: <see cref="Origen"/>).
    /// </summary>
    public class FilaAvisoPlazoLegal
    {
        /// <summary>De dónde sale la factura (<see cref="OrigenesPlazoLegal"/>). Null en las del fin de mes anteriores = «Fin de mes».</summary>
        public string Origen { get; set; }
        public int? Pedido { get; set; }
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
        /// <summary>true = lo aceptó el usuario al facturar. En el fin de mes, siempre false desde la novedad 1810 (es solo informativo).</summary>
        public bool Confirmado { get; set; }
        public string AceptadoPor { get; set; }
        public DateTime AceptadoEl { get; set; }
        /// <summary>Carlos 15/12/26: el vendedor del pedido (código), si se sabe. Las filas apuntadas antes no lo traen: lo completa
        /// <see cref="LectorVendedoresPlazoLegalSql"/> al mandar el correo.</summary>
        public string Vendedor { get; set; }
        /// <summary>Carlos 15/12/26: el nombre del vendedor; solo se rellena al mandar el correo (lectura corta por clave).</summary>
        public string NombreVendedor { get; set; }
    }

    /// <summary>
    /// Carlos 15/12/26: el vendedor (código y nombre) de los pedidos del aviso del plazo legal. UNA lectura corta por clave (empresa y
    /// pedido) justo antes de mandar el correo; si falla, el correo sale igual sin vendedor (quien llama lo registra en ELMAH).
    /// </summary>
    public static class LectorVendedoresPlazoLegalSql
    {
        internal const int TIMEOUT_SEGUNDOS = 10;
        private const int TROZO = 500;

        public static void Completar(List<FilaAvisoPlazoLegal> filas)
        {
            List<FilaAvisoPlazoLegal> conPedido = (filas ?? new List<FilaAvisoPlazoLegal>())
                .Where(f => f != null && f.Pedido.HasValue && !string.IsNullOrWhiteSpace(f.Empresa)).ToList();
            if (!conPedido.Any())
            {
                return;
            }
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            var leidos = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
            List<Tuple<string, int>> claves = conPedido.Select(f => Tuple.Create(f.Empresa.Trim(), f.Pedido.Value)).Distinct().ToList();
            using (var conexion = new SqlConnection(origen.ConnectionString))
            {
                conexion.Open();
                for (int i = 0; i < claves.Count; i += TROZO)
                {
                    List<Tuple<string, int>> trozo = claves.Skip(i).Take(TROZO).ToList();
                    using (var comando = new SqlCommand { Connection = conexion, CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        var valores = new List<string>();
                        for (int j = 0; j < trozo.Count; j++)
                        {
                            valores.Add($"(@e{j}, @p{j})");
                            _ = comando.Parameters.Add($"@e{j}", SqlDbType.Char, 3).Value = trozo[j].Item1;
                            _ = comando.Parameters.Add($"@p{j}", SqlDbType.Int).Value = trozo[j].Item2;
                        }
                        comando.CommandText = "SELECT c.Empresa, c.[Número], c.Vendedor, v.[Descripción] FROM dbo.CabPedidoVta c WITH (NOLOCK) " +
                            $"INNER JOIN (VALUES {string.Join(", ", valores)}) k(Empresa, Numero) ON c.Empresa = k.Empresa AND c.[Número] = k.Numero " +
                            "LEFT JOIN dbo.Vendedores v WITH (NOLOCK) ON v.Empresa = c.Empresa AND v.[Número] = c.Vendedor;";
                        using (SqlDataReader lector = comando.ExecuteReader())
                        {
                            while (lector.Read())
                            {
                                leidos[Clave(lector.GetString(0), lector.GetInt32(1))] = Tuple.Create(
                                    lector.IsDBNull(2) ? null : lector.GetString(2), lector.IsDBNull(3) ? null : lector.GetString(3));
                            }
                        }
                    }
                }
            }
            Aplicar(conPedido, leidos);
        }

        internal static string Clave(string empresa, int pedido) => $"{(empresa ?? string.Empty).Trim()}|{pedido}";

        /// <summary>Pura: pone el código (si la fila no lo traía) y el nombre del vendedor leídos.</summary>
        internal static void Aplicar(IEnumerable<FilaAvisoPlazoLegal> filas, IDictionary<string, Tuple<string, string>> leidos)
        {
            foreach (FilaAvisoPlazoLegal f in filas ?? Enumerable.Empty<FilaAvisoPlazoLegal>())
            {
                if (f?.Pedido == null || !leidos.TryGetValue(Clave(f.Empresa, f.Pedido.Value), out Tuple<string, string> v))
                {
                    continue;
                }
                if (string.IsNullOrWhiteSpace(f.Vendedor))
                {
                    f.Vendedor = v.Item1?.Trim();
                }
                if (string.Equals(f.Vendedor?.Trim(), v.Item1?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    f.NombreVendedor = v.Item2?.Trim();
                }
            }
        }
    }

    /// <summary>
    /// Carlos 01/12/26: el aviso resumen a Administración: UNO por fin de mes (inmediato, viaja a Hangfire como argumento JSON) o UNO por
    /// día con las facturas fuera del fin de mes (<see cref="ResumenDelDia"/>; job de las 19:00). El nombre se queda «FinDeMes» para no
    /// romper los trabajos ya encolados en Hangfire.
    /// </summary>
    public class AvisoPlazoLegalFinDeMes
    {
        /// <summary>Null = el aviso del fin de mes. Con fecha = el resumen del día (pedidos sueltos, rutas y «Facturar lo servido»).</summary>
        public DateTime? ResumenDelDia { get; set; }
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
        private readonly Action<List<FilaAvisoPlazoLegal>> completarVendedores;

        public AvisadorPlazoLegalFinDeMes() : this(null, null, null, LectorVendedoresPlazoLegalSql.Completar)
        {
        }

        /// <param name="completarVendedores">Carlos 15/12/26: pone el vendedor de cada pedido antes del correo. Null = no se lee (tests).</param>
        internal AvisadorPlazoLegalFinDeMes(IServicioCorreoElectronico correo, IServicioNotificacionesPush notificaciones,
            Func<List<string>> usuariosAdministracion, Action<List<FilaAvisoPlazoLegal>> completarVendedores = null)
        {
            this.completarVendedores = completarVendedores ?? (_ => { });
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.usuariosAdministracion = usuariosAdministracion ?? (() => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION));
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: un reintento mandaría el correo dos veces.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static Task Enviar(AvisoPlazoLegalFinDeMes aviso) => new AvisadorPlazoLegalFinDeMes().Avisar(aviso);

        /// <returns>true si el correo ha salido (la campana es aparte: un fallo en ella no cambia el resultado).</returns>
        public async Task<bool> Avisar(AvisoPlazoLegalFinDeMes aviso)
        {
            if (aviso?.Facturas == null || !aviso.Facturas.Any())
            {
                return false;
            }
            bool enviado = false;
            try
            {
                completarVendedores(aviso.Facturas);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Plazo legal] No se ha podido leer el vendedor de los pedidos; el correo sale sin él: {ex.Message}", ex));
            }
            try
            {
                using (MailMessage mail = ConstruirCorreo(aviso))
                {
                    enviado = correo.EnviarCorreoSMTP(mail);
                    if (!enviado)
                    {
                        ElmahHelper.Log(new Exception($"[Plazo legal] No se ha podido mandar a Administración el correo de {aviso.Facturas.Count} facturas por encima de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días."));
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
            return enviado;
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

        /// <summary>
        /// Carlos 15/12/26: el correo es SOLO informativo. Asunto y primera frase lo dicen: no hay que hacer nada; son facturas hechas
        /// con los plazos de pago que tenía el pedido y, con ellos, el último cobro cae a más de 60 días de la entrega (el límite legal).
        /// </summary>
        internal static string Asunto(AvisoPlazoLegalFinDeMes aviso)
        {
            int n = aviso.Facturas.Count;
            string facturas = $"{n} {(n == 1 ? "factura" : "facturas")} con el último cobro a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días de la entrega";
            return aviso.ResumenDelDia.HasValue
                ? $"Solo informativo, resumen del {ReglaPlazoLegalPago.Fecha(aviso.ResumenDelDia.Value)}: {facturas}"
                : $"Solo informativo, fin de mes: {facturas}";
        }

        internal const string NO_HAY_QUE_HACER_NADA = "Este correo es solo informativo: no tiene que hacer nada.";
        internal const string NI_BLOQUEADAS_NI_CAMBIADAS = "Las facturas se han hecho como siempre: no se han hecho por pasar de 60 días ni se ha cambiado ningún plazo de pago.";

        internal static NotificacionPushDTO CrearNotificacion(AvisoPlazoLegalFinDeMes aviso)
        {
            int n = aviso.Facturas.Count;
            var datos = new Dictionary<string, string>
            {
                ["tipo"] = TIPO_NOTIFICACION,
                ["cantidad"] = n.ToString(),
                ["empresa"] = aviso.Empresa ?? string.Empty
            };
            if (aviso.ResumenDelDia.HasValue)
            {
                datos["resumenDelDia"] = aviso.ResumenDelDia.Value.ToString("yyyy-MM-dd");
            }
            string cuales = n == 1 ? "Se ha hecho 1 factura" : $"Se han hecho {n} facturas";
            return new NotificacionPushDTO
            {
                Titulo = aviso.ResumenDelDia.HasValue
                    ? $"Facturas a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días: resumen del día (informativo)"
                    : $"Fin de mes: facturas a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días (informativo)",
                Cuerpo = "Solo informativo: no tiene que hacer nada. " +
                    $"{cuales} con los plazos de pago que tenía el pedido. Con ellos, el último cobro cae a más de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días " +
                    "de la entrega, el límite legal. No se ha cambiado ningún plazo. El detalle va en el correo a Administración.",
                Tipo = TIPO_NOTIFICACION,
                Datos = datos
            };
        }

        /// <summary>El origen que se enseña (las filas del fin de mes no lo traían).</summary>
        internal static string OrigenDe(FilaAvisoPlazoLegal f) => string.IsNullOrWhiteSpace(f.Origen) ? OrigenesPlazoLegal.FIN_DE_MES : f.Origen;

        /// <summary>
        /// Carlos 15/12/26: la columna «Facturado por». Si lo aceptó al facturar, se dice; si no, por qué no se le preguntó (en «Facturar
        /// rutas» el programa no pregunta).
        /// </summary>
        internal static string FacturadoPor(FilaAvisoPlazoLegal f)
        {
            string usuario = string.IsNullOrWhiteSpace(f.AceptadoPor) ? "(sin usuario)" : f.AceptadoPor.Trim();
            string origen = OrigenDe(f);
            if (origen == OrigenesPlazoLegal.FIN_DE_MES)
            {
                return usuario; // novedad 1810 (30/12/26): en el fin de mes es solo informativo, nadie lo acepta
            }
            if (f.Confirmado)
            {
                return $"{usuario} (lo aceptó al facturar)";
            }
            if (origen == OrigenesPlazoLegal.RUTAS)
            {
                return $"{usuario} (en «Facturar rutas» el programa no pregunta)";
            }
            return $"{usuario} (el programa no le preguntó)";
        }

        /// <summary>Carlos 15/12/26: «código - nombre» del vendedor del pedido, o vacío si no se sabe.</summary>
        internal static string VendedorDe(FilaAvisoPlazoLegal f)
        {
            string codigo = f.Vendedor?.Trim();
            string nombre = f.NombreVendedor?.Trim();
            if (string.IsNullOrEmpty(codigo))
            {
                return string.Empty;
            }
            return string.IsNullOrEmpty(nombre) ? codigo : $"{codigo} - {nombre}";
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
            int dias = ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES;
            var sb = new StringBuilder();
            _ = sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
            _ = sb.AppendLine($"<h2>{H(Asunto(aviso))}</h2>");
            _ = sb.AppendLine($"<p><strong>{H(NO_HAY_QUE_HACER_NADA)}</strong></p>");
            string cuales = aviso.ResumenDelDia.HasValue
                ? "Son las facturas de hoy hechas fuera del fin de mes (pedidos sueltos, «Facturar rutas» y «Facturar lo servido»)"
                : $"Son las facturas del fin de mes de la empresa {H(aviso.Empresa)} (corte del {ReglaPlazoLegalPago.Fecha(aviso.FechaCorte)}, lanzado por {H(aviso.Usuario)})";
            _ = sb.AppendLine($"<p>{cuales}. Se han hecho con los plazos de pago que tenía el pedido. " +
                $"Con esos plazos, el último cobro cae más de {dias} días después de la entrega. Ese es el límite legal (Ley 3/2004 de morosidad).</p>");
            _ = sb.AppendLine($"<p>{H(NI_BLOQUEADAS_NI_CAMBIADAS)}</p>");
            _ = sb.AppendLine("<p>Los días se cuentan desde la entrega más antigua de la factura (su albarán más antiguo) hasta su último vencimiento.</p>");
            _ = sb.AppendLine("<table border='1' cellpadding='4' cellspacing='0' style='border-collapse: collapse; font-size: 12px;'>");
            _ = sb.AppendLine("<tr style='background:#eee;'><th>Cliente/contacto</th><th>Nombre</th><th>Factura</th><th>Origen</th><th>Vendedor</th>" +
                "<th>Albarán más antiguo</th><th>Fecha de entrega</th><th>Último vencimiento</th>" +
                $"<th>Días desde la entrega hasta el último cobro</th><th>Días por encima de {dias}</th><th>Plazos de pago</th>" +
                "<th>Facturado por</th><th>Facturada el</th></tr>");
            foreach (FilaAvisoPlazoLegal f in aviso.Facturas.OrderByDescending(f => f.DiasDeExceso).ThenBy(f => f.Cliente))
            {
                string origen = OrigenDe(f);
                string origenConPedido = f.Pedido.HasValue ? $"{origen} (pedido {f.Pedido})" : origen;
                _ = sb.AppendLine("<tr>" +
                    $"<td>{H(f.Cliente)}/{H(f.Contacto)}</td><td>{H(f.Nombre)}</td><td>{H(f.Factura)}</td><td>{H(origenConPedido)}</td>" +
                    $"<td>{H(VendedorDe(f))}</td>" +
                    $"<td>{f.AlbaranMasAntiguo?.ToString() ?? string.Empty}</td>" +
                    $"<td>{(f.FechaEntregaMasAntigua.HasValue ? ReglaPlazoLegalPago.Fecha(f.FechaEntregaMasAntigua.Value) : string.Empty)}</td>" +
                    $"<td>{(f.UltimoVencimiento.HasValue ? ReglaPlazoLegalPago.Fecha(f.UltimoVencimiento.Value) : string.Empty)}</td>" +
                    $"<td style='text-align:right;'>{f.Dias}</td><td style='text-align:right;'>{f.DiasDeExceso}</td>" +
                    $"<td>{H(f.PlazosPago)}{(string.IsNullOrWhiteSpace(f.FormaPago) ? string.Empty : $" ({H(f.FormaPago)})")}</td>" +
                    $"<td>{H(FacturadoPor(f))}</td><td>{f.AceptadoEl:dd/MM/yyyy HH:mm}</td></tr>");
            }
            _ = sb.AppendLine("</table></body></html>");
            return sb.ToString();
        }

        private static string H(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);
    }
}
